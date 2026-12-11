using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Microsoft.Extensions.Options;

namespace Includis.EdgeCollector.Signals;

/// <summary>Eine über Modbus TCP angebundene Maschine (z. B. über ein E/A-Gateway).</summary>
public sealed class ModbusMachine
{
    public string Number { get; set; } = string.Empty;

    public string Host { get; set; } = string.Empty;

    public int Port { get; set; } = 502;

    public byte UnitId { get; set; } = 1;

    /// <summary>Digitaler Eingang „Maschine läuft“ (Funktion 02).</summary>
    public ushort RunningInput { get; set; }

    /// <summary>Digitaler Eingang „Stückzahl“: ein Impuls je Hub (steigende Flanke).</summary>
    public ushort StrokeInput { get; set; } = 1;

    /// <summary>
    /// Optional: Eingangsregister mit der Taktzeit in Zehntelsekunden. Ohne Register wird die Taktzeit
    /// als Abstand zwischen zwei Hüben gemessen.
    /// </summary>
    public ushort? CycleTimeRegister { get; set; }

    /// <summary>Faktor für das Taktzeit-Register (Standard: 0,1 s je Einheit).</summary>
    public double CycleTimeScale { get; set; } = 0.1;

    /// <summary>Prozesswerte und Zählerstände aus Eingangsregistern.</summary>
    public List<ModbusChannel> Channels { get; set; } = [];
}

/// <summary>Messkanal aus einem Eingangsregister (16 Bit, optional 32 Bit über zwei Register).</summary>
public sealed class ModbusChannel
{
    public string Name { get; set; } = string.Empty;

    public ushort Register { get; set; }

    public bool ThirtyTwoBit { get; set; }

    public double Scale { get; set; } = 1;

    public double Offset { get; set; }

    public int IntervalSeconds { get; set; } = 10;
}

public sealed class ModbusOptions
{
    public List<ModbusMachine> Machines { get; set; } = [];

    /// <summary>Abfrageintervall; muss deutlich kürzer sein als der kürzeste Hubimpuls.</summary>
    public int PollMilliseconds { get; set; } = 50;
}

/// <summary>
/// Fragt digitale Eingänge zyklisch ab und erzeugt daraus die drei INCLUDIS-Signale.
/// Den Zustand „läuft“ entscheidet die Datenerfassung aus dem Eingang (1/0).
/// </summary>
public sealed class ModbusSignalSource(IOptions<ModbusOptions> options, TimeProvider time, ILogger<ModbusSignalSource> logger) : ISignalSource
{
    public string Name => "Modbus TCP";

    public async IAsyncEnumerable<MachineSignal> ReadAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var channel = Channel.CreateUnbounded<MachineSignal>();
        var tasks = options.Value.Machines.Select(m => PollAsync(m, channel.Writer, cancellationToken)).ToList();
        _ = Task.WhenAll(tasks).ContinueWith(_ => channel.Writer.TryComplete(), TaskScheduler.Default);

        await foreach (var signal in channel.Reader.ReadAllAsync(cancellationToken))
        {
            yield return signal;
        }
    }

    private async Task PollAsync(ModbusMachine m, ChannelWriter<MachineSignal> writer, CancellationToken ct)
    {
        var interval = TimeSpan.FromMilliseconds(Math.Max(10, options.Value.PollMilliseconds));
        bool? running = null;
        var strokeHigh = false;
        DateTimeOffset? lastStroke = null;
        var lastChannelRead = new Dictionary<string, DateTimeOffset>();
        var first = Math.Min(m.RunningInput, m.StrokeInput);
        var count = (ushort)(Math.Max(m.RunningInput, m.StrokeInput) - first + 1);

        while (!ct.IsCancellationRequested)
        {
            await using var client = new ModbusTcpClient(m.Host, m.Port, m.UnitId);
            try
            {
                await client.ConnectAsync(ct);
                logger.LogInformation("Modbus verbunden: {Machine} {Host}:{Port}", m.Number, m.Host, m.Port);
                while (!ct.IsCancellationRequested)
                {
                    var inputs = await client.ReadDiscreteInputsAsync(first, count, ct);
                    var now = time.GetUtcNow();
                    var isRunning = inputs[m.RunningInput - first];
                    var stroke = inputs[m.StrokeInput - first];

                    if (running != isRunning)
                    {
                        running = isRunning;
                        await writer.WriteAsync(new MachineSignal(m.Number, now, SignalKind.Running, isRunning ? 1 : 0), ct);
                    }

                    if (stroke && !strokeHigh)
                    {
                        double? cycle = null;
                        if (m.CycleTimeRegister is { } register)
                        {
                            cycle = (await client.ReadInputRegistersAsync(register, 1, ct))[0] * m.CycleTimeScale;
                        }
                        else if (lastStroke is { } previous)
                        {
                            cycle = (now - previous).TotalSeconds;
                        }

                        lastStroke = now;
                        if (cycle is > 0)
                        {
                            await writer.WriteAsync(new MachineSignal(m.Number, now, SignalKind.CycleTime, Math.Round(cycle.Value, 2)), ct);
                        }

                        await writer.WriteAsync(new MachineSignal(m.Number, now, SignalKind.Stroke, 1), ct);
                    }

                    strokeHigh = stroke;

                    foreach (var channel in m.Channels)
                    {
                        if (lastChannelRead.TryGetValue(channel.Name, out var last) && (now - last).TotalSeconds < channel.IntervalSeconds)
                        {
                            continue;
                        }

                        lastChannelRead[channel.Name] = now;
                        var regs = await client.ReadInputRegistersAsync(channel.Register, (ushort)(channel.ThirtyTwoBit ? 2 : 1), ct);
                        var raw = channel.ThirtyTwoBit ? ((uint)regs[0] << 16) | regs[1] : regs[0];
                        await writer.WriteAsync(new MachineSignal(m.Number, now, SignalKind.Process, Math.Round(raw * channel.Scale + channel.Offset, 4), channel.Name), ct);
                    }
                    await Task.Delay(interval, time, ct);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException or InvalidOperationException)
            {
                // Verbindung verloren: Zustand unbekannt, beim Wiederverbinden wird „läuft“ neu gemeldet.
                running = null;
                lastStroke = null;
                logger.LogWarning("Modbus {Machine}: {Message}. Neuer Versuch in 5 s", m.Number, ex.Message);
                await Task.Delay(TimeSpan.FromSeconds(5), time, ct).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
    }
}
