using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;
using Includis.Application;
using Includis.Core.Domain;
using Includis.Core.Time;

namespace Includis.Infrastructure;

/// <summary>JSON-Einstellungen für die Dateiablage.</summary>
public static class StorageJson
{
    public static JsonSerializerOptions Options { get; } = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
        Converters = { new JsonStringEnumConverter() },
    };
}

/// <summary>
/// Übergangsablage: eine JSON-Datei je Entitätstyp, vollständig im Speicher gehalten.
/// Ausreichend für Entwicklung und Pilot; wird durch EF Core ersetzt.
/// </summary>
public sealed class JsonFileRepository<T> : IRepository<T>
    where T : class, IEntity
{
    private readonly string _path;
    private readonly Lock _lock = new();
    private readonly Dictionary<Guid, T> _items;

    public JsonFileRepository(string directory)
    {
        Directory.CreateDirectory(directory);
        _path = Path.Combine(directory, typeof(T).Name + ".json");
        _items = File.Exists(_path)
            ? (JsonSerializer.Deserialize<List<T>>(File.ReadAllText(_path), StorageJson.Options) ?? []).ToDictionary(i => i.Id)
            : [];
    }

    public IReadOnlyList<T> All()
    {
        lock (_lock)
        {
            return [.. _items.Values];
        }
    }

    public IReadOnlyList<T> Where(System.Linq.Expressions.Expression<Func<T, bool>> predicate)
    {
        var test = predicate.Compile();
        lock (_lock)
        {
            return [.. _items.Values.Where(test)];
        }
    }

    public IReadOnlyList<TResult> Query<TResult>(Func<IQueryable<T>, IQueryable<TResult>> query) => [.. query(All().AsQueryable())];

    public T? Get(Guid id)
    {
        lock (_lock)
        {
            return _items.GetValueOrDefault(id);
        }
    }

    public void Save(T entity)
    {
        lock (_lock)
        {
            _items[entity.Id] = entity;
            Flush();
        }
    }

    public void Delete(Guid id)
    {
        lock (_lock)
        {
            if (_items.Remove(id))
            {
                Flush();
            }
        }
    }

    public int DeleteWhere(System.Linq.Expressions.Expression<Func<T, bool>> predicate)
    {
        var test = predicate.Compile();
        lock (_lock)
        {
            var gone = _items.Values.Where(test).Select(e => e.Id).ToList();
            foreach (var id in gone)
            {
                _items.Remove(id);
            }

            if (gone.Count > 0)
            {
                Flush();
            }

            return gone.Count;
        }
    }

    private void Flush()
    {
        var temp = _path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(_items.Values.ToList(), StorageJson.Options));
        File.Move(temp, _path, overwrite: true);
    }
}

/// <summary>
/// Rohsignale als JSON-Lines: eine Datei je Maschine und UTC-Tag. Tagesdateien werden im Speicher gepuffert.
/// </summary>
public sealed class FileSignalStore(string directory) : ISignalStore
{
    private const int MaxCachedDays = 4000;
    private readonly ConcurrentDictionary<(Guid, DateOnly), List<SignalRecord>> _cache = new();
    private readonly Lock _writeLock = new();

    public void Append(IReadOnlyCollection<SignalRecord> signals)
    {
        lock (_writeLock)
        {
            foreach (var group in signals.OrderBy(s => s.Timestamp).GroupBy(s => (s.MachineId, Day(s.Timestamp))))
            {
                var path = PathOf(group.Key.MachineId, group.Key.Item2);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.AppendAllLines(path, group.Select(s => JsonSerializer.Serialize(s, StorageJson.Options)));
                if (_cache.TryGetValue(group.Key, out var cached))
                {
                    lock (cached)
                    {
                        cached.AddRange(group);
                        cached.Sort((a, b) => a.Timestamp.CompareTo(b.Timestamp));
                    }
                }
            }
        }
    }

    public IReadOnlyList<SignalRecord> Read(Guid machineId, TimeInterval period)
    {
        var result = new List<SignalRecord>();
        for (var day = Day(period.Start); day <= Day(period.End); day = day.AddDays(1))
        {
            var list = Load(machineId, day);
            lock (list)
            {
                result.AddRange(list.Where(s => s.Timestamp >= period.Start && s.Timestamp < period.End));
            }
        }

        return result;
    }

    public SignalRecord? LastBefore(Guid machineId, SignalKind kind, DateTimeOffset instant)
    {
        for (var day = Day(instant); day >= Day(instant).AddDays(-31); day = day.AddDays(-1))
        {
            var list = Load(machineId, day);
            lock (list)
            {
                var hit = list.LastOrDefault(s => s.Kind == kind && s.Timestamp < instant);
                if (hit is not null)
                {
                    return hit;
                }
            }
        }

        return null;
    }

    private List<SignalRecord> Load(Guid machineId, DateOnly day)
    {
        if (_cache.Count > MaxCachedDays)
        {
            _cache.Clear();
        }

        return _cache.GetOrAdd((machineId, day), key =>
        {
            var path = PathOf(key.Item1, key.Item2);
            if (!File.Exists(path))
            {
                return [];
            }

            lock (_writeLock)
            {
                return [.. File.ReadLines(path)
                    .Where(l => l.Length > 0)
                    .Select(l => JsonSerializer.Deserialize<SignalRecord>(l, StorageJson.Options)!)
                    .OrderBy(s => s.Timestamp)];
            }
        });
    }

    private string PathOf(Guid machineId, DateOnly day) =>
        Path.Combine(directory, "signals", machineId.ToString("N"), $"{day:yyyy-MM-dd}.jsonl");

    private static DateOnly Day(DateTimeOffset t) => DateOnly.FromDateTime(t.UtcDateTime);
}

/// <summary>E-Mail-Versand über SMTP (System.Net.Mail).</summary>
/// <summary>E-Mail über SMTP (System.Net.Mail): Text, HTML und Anhänge.</summary>
public sealed class SmtpMailSender(SmtpOptions options) : IMailSender
{
    public bool IsConfigured => !string.IsNullOrWhiteSpace(options.Host);

    public async Task SendAsync(MailMessageData message, CancellationToken cancellationToken)
    {
        if (!IsConfigured)
        {
            throw new IncludisException("Kein SMTP-Server eingerichtet (Includis:Smtp in appsettings.json).");
        }

        using var client = new System.Net.Mail.SmtpClient(options.Host, options.Port) { EnableSsl = options.EnableSsl };
        if (!string.IsNullOrEmpty(options.User))
        {
            client.Credentials = new System.Net.NetworkCredential(options.User, options.Password);
        }

        using var mail = new System.Net.Mail.MailMessage
        {
            From = new System.Net.Mail.MailAddress(options.From),
            Subject = message.Subject,
            Body = message.TextBody,
            BodyEncoding = System.Text.Encoding.UTF8,
            SubjectEncoding = System.Text.Encoding.UTF8,
        };
        foreach (var r in message.To)
        {
            mail.To.Add(r);
        }

        if (message.HtmlBody is { } html)
        {
            mail.AlternateViews.Add(System.Net.Mail.AlternateView.CreateAlternateViewFromString(html, System.Text.Encoding.UTF8, "text/html"));
        }

        var streams = new List<MemoryStream>();
        try
        {
            foreach (var a in message.Attachments)
            {
                var ms = new MemoryStream(a.Content);
                streams.Add(ms);
                mail.Attachments.Add(new System.Net.Mail.Attachment(ms, a.FileName, a.ContentType));
            }

            await client.SendMailAsync(mail, cancellationToken);
        }
        finally
        {
            foreach (var ms in streams)
            {
                await ms.DisposeAsync();
            }
        }
    }
}

public sealed class SmtpOptions
{
    public string? Host { get; set; }

    public int Port { get; set; } = 587;

    public bool EnableSsl { get; set; } = true;

    public string? User { get; set; }

    public string? Password { get; set; }

    public string From { get; set; } = "includis@localhost";
}

/// <summary>Dokumente als Dateien im Datenordner.</summary>
public sealed class FileDocumentStore(string directory) : IDocumentStore
{
    private string PathOf(Guid id) => Path.Combine(directory, "documents", id.ToString("N"));

    public async Task SaveAsync(Guid id, Stream content, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.Combine(directory, "documents"));
        await using var file = File.Create(PathOf(id));
        await content.CopyToAsync(file, cancellationToken);
    }

    public Stream? Open(Guid id) => File.Exists(PathOf(id)) ? File.OpenRead(PathOf(id)) : null;

    public void Delete(Guid id)
    {
        if (File.Exists(PathOf(id)))
        {
            File.Delete(PathOf(id));
        }
    }
}

/// <summary>Raw-Druck über TCP (ZPL an Port 9100).</summary>
public sealed class TcpLabelTransport : ILabelTransport
{
    public async Task SendAsync(LabelPrinter printer, string content, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        using var client = new System.Net.Sockets.TcpClient();
        await client.ConnectAsync(printer.Host, printer.Port, timeout.Token);
        await using var stream = client.GetStream();
        await stream.WriteAsync(System.Text.Encoding.UTF8.GetBytes(content), timeout.Token);
        await stream.FlushAsync(timeout.Token);
    }
}

/// <summary>Sendet ERP-Rückmeldungen als Datei (JSON und CSV) oder per Webhook (HTTP POST).</summary>
public sealed class ErpFeedbackSender(IncludisData data, ErpFeedbackService feedback, HttpClient http)
{
    public async Task<int> SendPendingAsync(CancellationToken ct)
    {
        var settings = data.Settings;
        if (settings.ErpFeedbackMode == ErpFeedbackMode.Off || string.IsNullOrWhiteSpace(settings.ErpFeedbackTarget))
        {
            return 0;
        }

        var sent = 0;
        foreach (var f in feedback.Pending())
        {
            try
            {
                if (settings.ErpFeedbackMode == ErpFeedbackMode.File)
                {
                    Directory.CreateDirectory(settings.ErpFeedbackTarget);
                    var file = Path.Combine(settings.ErpFeedbackTarget, $"rueckmeldung_{f.CreatedAt:yyyyMMdd_HHmmss}_{f.Id:N}.json");
                    await File.WriteAllTextAsync(file + ".tmp", f.Payload, ct);
                    File.Move(file + ".tmp", file, overwrite: true);
                }
                else
                {
                    using var content = new StringContent(f.Payload, System.Text.Encoding.UTF8, "application/json");
                    using var response = await http.PostAsync(settings.ErpFeedbackTarget, content, ct);
                    response.EnsureSuccessStatusCode();
                }

                feedback.MarkSent(f);
                sent++;
            }
            catch (Exception ex) when (ex is IOException or HttpRequestException or UnauthorizedAccessException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                feedback.MarkFailed(f, ex.Message);
            }
        }

        return sent;
    }
}
