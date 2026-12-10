using System.Runtime.CompilerServices;
using Microsoft.Extensions.Options;

namespace Includis.EdgeCollector.Signals;

public sealed class SimulatorOptions
{
    // Bewusst leer: die Konfigurationsbindung hängt an vorhandene Listen an statt sie zu ersetzen.
    public List<string> Machines { get; set; } = [];

    public double TargetCycleSeconds { get; set; } = 12;

    /// <summary>Wahrscheinlichkeit je Takt, dass die Maschine in einen Stillstand geht.</summary>
    public double StopProbability { get; set; } = 0.02;

    public double MaxStopSeconds { get; set; } = 180;

    /// <summary>Zeitraffer: 10 bedeutet zehnmal schneller als Echtzeit.</summary>
    public double TimeFactor { get; set; } = 1;

    public int? Seed { get; set; }
}

/// <summary>
/// Simuliert Maschinen mit den drei Signalen „Maschine läuft“, „Taktzeit“, „Stückzahl“.
/// Für Entwicklung, Tests und Vorführungen ohne echte Anlage.
/// </summary>
public sealed class SimulatedSignalSource(IOptions<SimulatorOptions> options, TimeProvider timeProvider) : ISignalSource
{
    public string Name => "Simulator";

    public async IAsyncEnumerable<MachineSignal> ReadAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var o = options.Value;
        var random = o.Seed is { } seed ? new Random(seed) : new Random();
        var machines = o.Machines.Count > 0 ? o.Machines.Distinct() : ["M01"];
        var states = machines.ToDictionary(m => m, _ => new MachineState());

        while (!cancellationToken.IsCancellationRequested)
        {
            var now = timeProvider.GetUtcNow();
            foreach (var (machine, state) in states)
            {
                if (state.StoppedUntil is { } until)
                {
                    if (now < until)
                    {
                        continue;
                    }

                    state.StoppedUntil = null;
                    state.LastCycleEnd = now;
                    yield return new MachineSignal(machine, now, SignalKind.Running, 1);
                    continue;
                }

                if (state.LastCycleEnd is null)
                {
                    state.LastCycleEnd = now;
                    yield return new MachineSignal(machine, now, SignalKind.Running, 1);
                    continue;
                }

                var cycle = o.TargetCycleSeconds * (0.95 + random.NextDouble() * 0.15);
                if ((now - state.LastCycleEnd.Value).TotalSeconds * o.TimeFactor < cycle)
                {
                    continue;
                }

                state.LastCycleEnd = now;
                yield return new MachineSignal(machine, now, SignalKind.CycleTime, Math.Round(cycle, 2));
                yield return new MachineSignal(machine, now, SignalKind.Stroke, 1);

                if (random.NextDouble() < o.StopProbability)
                {
                    var stop = TimeSpan.FromSeconds(random.NextDouble() * o.MaxStopSeconds / o.TimeFactor);
                    state.StoppedUntil = now + stop;
                    yield return new MachineSignal(machine, now, SignalKind.Running, 0);
                }
            }

            await Task.Delay(TimeSpan.FromMilliseconds(200), timeProvider, cancellationToken)
                .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    private sealed class MachineState
    {
        public DateTimeOffset? LastCycleEnd { get; set; }

        public DateTimeOffset? StoppedUntil { get; set; }
    }
}
