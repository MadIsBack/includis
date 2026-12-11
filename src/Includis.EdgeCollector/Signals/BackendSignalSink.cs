using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Channels;
using Microsoft.Extensions.Options;

namespace Includis.EdgeCollector.Signals;

public sealed class BackendOptions
{
    /// <summary>Adresse des INCLUDIS-Servers, z. B. https://mes.firma.local.</summary>
    public string Url { get; set; } = "http://localhost:5298";

    public string ApiKey { get; set; } = string.Empty;

    /// <summary>Ordner für den Puffer bei Netzausfall.</summary>
    public string BufferDirectory { get; set; } = "edge-buffer";

    public int BatchMilliseconds { get; set; } = 1000;
}

/// <summary>
/// Sendet Signale gebündelt an den Server (POST /api/signals). Ist der Server nicht erreichbar,
/// landen die Signale in einer Pufferdatei und werden in der richtigen Reihenfolge nachgeliefert.
/// </summary>
public sealed class BackendSignalSink : ISignalSink, IHostedService, IDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private readonly Channel<MachineSignal> _channel = Channel.CreateUnbounded<MachineSignal>();
    private readonly HttpClient _http;
    private readonly BackendOptions _options;
    private readonly ILogger<BackendSignalSink> _logger;
    private readonly string _bufferFile;
    private readonly CancellationTokenSource _stop = new();
    private Task? _loop;

    public BackendSignalSink(IOptions<BackendOptions> options, ILogger<BackendSignalSink> logger)
    {
        _options = options.Value;
        _logger = logger;
        _http = new HttpClient { BaseAddress = new Uri(_options.Url), Timeout = TimeSpan.FromSeconds(10) };
        _http.DefaultRequestHeaders.Add("X-Api-Key", _options.ApiKey);
        Directory.CreateDirectory(_options.BufferDirectory);
        _bufferFile = Path.Combine(_options.BufferDirectory, "pending.jsonl");
    }

    public ValueTask WriteAsync(MachineSignal signal, CancellationToken cancellationToken) =>
        _channel.Writer.WriteAsync(signal, cancellationToken);

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _loop = Task.Run(() => LoopAsync(_stop.Token), CancellationToken.None);
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        await _stop.CancelAsync();
        if (_loop is not null)
        {
            await _loop.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }

        // Was noch in der Warteschlange liegt, wird gepuffert und beim nächsten Start gesendet.
        var rest = new List<MachineSignal>();
        while (_channel.Reader.TryRead(out var s))
        {
            rest.Add(s);
        }

        Buffer(rest);
    }

    private async Task LoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            await Task.Delay(_options.BatchMilliseconds, ct).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            var batch = new List<MachineSignal>();
            while (_channel.Reader.TryRead(out var s))
            {
                batch.Add(s);
            }

            if (File.Exists(_bufferFile))
            {
                if (!await FlushBufferAsync(ct))
                {
                    Buffer(batch);
                    continue;
                }
            }

            if (batch.Count > 0 && !await SendAsync(batch, ct))
            {
                Buffer(batch);
            }
        }
    }

    private async Task<bool> FlushBufferAsync(CancellationToken ct)
    {
        var pending = File.ReadAllLines(_bufferFile)
            .Where(l => l.Length > 0)
            .Select(l => JsonSerializer.Deserialize<MachineSignal>(l, Json)!)
            .ToList();
        foreach (var chunk in pending.Chunk(5000))
        {
            if (!await SendAsync(chunk, ct))
            {
                return false;
            }
        }

        File.Delete(_bufferFile);
        _logger.LogInformation("{Count} gepufferte Signale nachgeliefert", pending.Count);
        return true;
    }

    private async Task<bool> SendAsync(IReadOnlyCollection<MachineSignal> signals, CancellationToken ct)
    {
        try
        {
            foreach (var group in signals.GroupBy(s => s.MachineNumber))
            {
                var body = new { machine = group.Key, signals = group.Select(s => new { s.Timestamp, s.Kind, s.Value, s.Channel }) };
                var response = await _http.PostAsJsonAsync("api/signals", body, Json, ct);
                if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
                {
                    _logger.LogError("Maschine {Machine} ist im Server nicht angelegt; Signale werden verworfen", group.Key);
                    continue;
                }

                response.EnsureSuccessStatusCode();
            }

            return true;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            _logger.LogWarning("Server nicht erreichbar ({Message}); Signale werden gepuffert", ex.Message);
            return false;
        }
    }

    private void Buffer(IReadOnlyCollection<MachineSignal> signals)
    {
        if (signals.Count > 0)
        {
            File.AppendAllLines(_bufferFile, signals.Select(s => JsonSerializer.Serialize(s, Json)));
        }
    }

    public void Dispose()
    {
        _http.Dispose();
        _stop.Dispose();
    }
}
