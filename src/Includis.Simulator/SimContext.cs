using System.Collections.Concurrent;
using System.Text.Json;
using Includis.Core.Domain;

namespace Includis.Simulator;

/// <summary>Gemeinsamer Zustand des Simulators: Einstellungen, Zufall, Ziele, Maschinen, Zähler.</summary>
public sealed class SimContext(SimOptions options, IReadOnlyList<ITarget> targets, SimLog log, TimeProvider time)
{
    public SimOptions Options { get; } = options;

    public SimRandom Random { get; } = new(options.Seed);

    public SimLog Log { get; } = log;

    public TimeProvider Time { get; } = time;

    public IReadOnlyList<TargetContext> Targets { get; } = [.. targets.Select(t => new TargetContext(t, time))];

    /// <summary>Führendes Ziel: Stammdaten, Statistik und Auftragsauswahl kommen von hier.</summary>
    public TargetContext Primary => Targets[0];

    public ConcurrentDictionary<string, MachineSim> Machines { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Aufträge, deren Rüsten gescheitert ist; werden in diesem Lauf nicht mehr gewählt.</summary>
    public ConcurrentDictionary<string, byte> SkippedOrders { get; } = new();

    /// <summary>Aufträge, die der Simulator in diesem Lauf angefasst hat (für den Vergleich): Maschine → Schlüssel.</summary>
    public ConcurrentDictionary<string, (string Machine, string Number, string? Operation)> TouchedOrders { get; } = new();

    public DateTimeOffset SimStart { get; set; }

    public StateStore State { get; } = new(options.StateFile);

    public long Setups;
    public long Starts;
    public long Finishes;
    public long Created;
    public long ReasonsBooked;

    public DateTimeOffset Now => Time.GetUtcNow();

    /// <summary>Werkzeugnummern, die der Simulator selbst gerade belegt (Maschine → Werkzeuge der aktiven Aufträge).</summary>
    public ConcurrentDictionary<string, string[]> SimTools { get; } = new(StringComparer.OrdinalIgnoreCase);

    public void Touch(string machine, ProductionOrder order) =>
        TouchedOrders[$"{machine}|{order.Number}|{order.Operation}"] = (machine, order.Number, order.Operation);
}

/// <summary>Merkt geplante Enden und Rüstzeiten je Maschine; nach einem Neustart gelten sie weiter, solange derselbe Auftrag läuft.</summary>
public sealed class StateStore(string? file)
{
    private readonly Lock _lock = new();
    private Dictionary<string, MachineState> _states = new(StringComparer.OrdinalIgnoreCase);

    public sealed record MachineState(string OrderKey, DateTimeOffset? ProductionStart, DateTimeOffset? PlannedEnd, DateTimeOffset? SetupUntil);

    public void Load()
    {
        if (file is null || !File.Exists(file))
        {
            return;
        }

        try
        {
            var loaded = JsonSerializer.Deserialize<Dictionary<string, MachineState>>(File.ReadAllText(file));
            _states = new Dictionary<string, MachineState>(loaded ?? [], StringComparer.OrdinalIgnoreCase);
        }
        catch (JsonException)
        {
            // Defekte Datei: neu beginnen.
        }
    }

    public MachineState? Get(string machine, string orderKey)
    {
        lock (_lock)
        {
            return _states.TryGetValue(machine, out var s) && s.OrderKey == orderKey ? s : null;
        }
    }

    public void Set(string machine, MachineState? state)
    {
        lock (_lock)
        {
            if (state is null)
            {
                _states.Remove(machine);
            }
            else
            {
                _states[machine] = state;
            }

            if (file is not null)
            {
                var dir = Path.GetDirectoryName(Path.GetFullPath(file));
                if (dir is not null)
                {
                    Directory.CreateDirectory(dir);
                }

                File.WriteAllText(file, JsonSerializer.Serialize(_states, new JsonSerializerOptions { WriteIndented = true }));
            }
        }
    }
}
