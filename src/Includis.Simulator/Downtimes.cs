using Includis.Core.Domain;

namespace Includis.Simulator;

/// <summary>Stillstandsstatistik je Maschine aus der eigenen Vergangenheit (führendes Ziel).</summary>
public static class StopStatistics
{
    /// <summary>
    /// Stillstände der letzten 30 Tage ohne Rüsten/Betriebsarten, ohne Stillstände über 8 h und nur beendete:
    /// Stillstände pro Tag = Anzahl / 30, typische Dauer = Median. Weniger als 3: 12 je Tag, Median 8 min.
    /// </summary>
    public static StopProfile Profile(IEnumerable<StopDto> stops, DateTimeOffset now, DowntimeOptions o)
    {
        var from = now.AddDays(-o.StatisticDays);
        var durations = stops
            .Where(s => s.Start >= from && s.End < now.AddSeconds(-1))
            .Where(s => s.Reason?.EffectivePhase is null)
            .Select(s => (s.End - s.Start).TotalMinutes)
            .Where(d => d > 0 && d <= o.MaxStatisticStopMinutes)
            .Order()
            .ToList();
        if (durations.Count < o.MinStatisticStops)
        {
            return new StopProfile(o.DefaultStopsPerDay, o.DefaultMedianMinutes, durations.Count, false);
        }

        var mid = durations.Count / 2;
        var median = durations.Count % 2 == 1 ? durations[mid] : (durations[mid - 1] + durations[mid]) / 2;
        return new StopProfile(durations.Count / (double)o.StatisticDays, median, durations.Count, true);
    }

    /// <summary>Häufigkeit je Maschine einmalig leicht verändern (normalverteilt, ±15 %, mindestens 30 % des Werts).</summary>
    public static StopProfile Vary(StopProfile p, SimRandom random, DowntimeOptions o) =>
        p with { StopsPerDay = p.StopsPerDay * Math.Max(0.3, 1 + o.FrequencySpread * random.Gaussian()) };
}

/// <summary>
/// Werker buchen später den Grund eines Stillstands nach. Gewählt wird ein beendeter, ungebuchter Stillstand im Zeitfenster;
/// der Grund folgt der Häufigkeit, mit der Gründe in den letzten 90 Tagen gebucht wurden.
/// </summary>
public sealed class ReasonBooker(SimContext sim)
{
    private readonly Dictionary<string, double> _weights = new(StringComparer.OrdinalIgnoreCase);

    private ReasonOptions O => sim.Options.Reasons;

    /// <summary>Gebuchte Gründe aus der Vergangenheit zählen (Code → Anzahl).</summary>
    public void Learn(IEnumerable<StopDto> history, DateTimeOffset now)
    {
        foreach (var stop in history.Where(s => s.Start >= now.AddDays(-O.WeightDays) && s.Reason is not null))
        {
            if (Bookable(stop.Reason!))
            {
                _weights[stop.Reason!.Code] = _weights.GetValueOrDefault(stop.Reason!.Code) + 1;
            }
        }
    }

    public IReadOnlyDictionary<string, double> Weights => _weights;

    /// <summary>Nie gewählt: Standardgrund „nicht gebucht“, Rüsten und Betriebsarten, eingestellte Ausnahmen.</summary>
    public bool Bookable(DowntimeReason r) =>
        !r.IsUnbookedDefault && r.EffectivePhase is null && !O.ExcludedCodes.Contains(r.Code, StringComparer.OrdinalIgnoreCase);

    public DowntimeReason? PickReason(Machine machine)
    {
        var candidates = sim.Primary.Reasons
            .Where(Bookable)
            .Where(r => (r.MachineIds.Count == 0 && r.GroupIds.Count == 0) || r.MachineIds.Contains(machine.Id) || _weights.ContainsKey(r.Code))
            .ToList();
        if (candidates.Count == 0)
        {
            return null;
        }

        var weighted = candidates.Select(r => (r, _weights.GetValueOrDefault(r.Code))).ToList();
        return weighted.Any(w => w.Item2 > 0) ? sim.Random.Weighted(weighted) : candidates[sim.Random.Index(candidates.Count)];
    }

    /// <summary>Einen Stillstand der Maschine nachbuchen (in allen Zielen oder in keinem).</summary>
    public async Task BookAsync(string machine, CancellationToken ct)
    {
        var now = sim.Now;
        if (!sim.Primary.Machines.TryGetValue(machine, out var m))
        {
            return;
        }

        var from = now.AddDays(-O.WindowMaxDays);
        var to = now.AddDays(-O.WindowMinDays);
        var stops = (await sim.Primary.Api.StopsAsync(machine, from, now, ct))
            .Where(s => !s.IsShortStop && s.Start <= to && s.End < now.AddSeconds(-5))
            .Where(s => O.OnlyUnbooked ? s.Reason is null || s.Reason.IsUnbookedDefault : s.Reason?.EffectivePhase is null)
            .ToList();
        if (stops.Count == 0)
        {
            return;
        }

        var stop = stops[sim.Random.Index(stops.Count)];
        var reason = PickReason(m);
        if (reason is null)
        {
            return;
        }

        // Die Zeile wird in jedem Ziel getrennt gesucht: gleiche Maschine, Beginn innerhalb der Toleranz, die nächstliegende.
        var matches = new List<(TargetContext Target, StopDto Stop, DowntimeReason Reason)>();
        foreach (var target in sim.Targets)
        {
            var found = target == sim.Primary ? stop : (await target.Api.StopsAsync(machine, stop.Start.AddSeconds(-O.ToleranceSeconds), stop.End.AddSeconds(O.ToleranceSeconds), ct))
                .Where(s => Math.Abs((s.Start - stop.Start).TotalSeconds) <= O.ToleranceSeconds)
                .MinBy(s => Math.Abs((s.Start - stop.Start).TotalSeconds));
            var targetReason = target.ReasonByCode(reason.Code);
            if (found is null || targetReason is null)
            {
                sim.Log.Write(LogArea.Abweichung, $"{machine}: Stillstand {stop.Start.ToLocalTime():dd.MM. HH:mm:ss} {(found is null ? "fehlt" : $"Grund {reason.Code} fehlt")} in {target.Name}; es wird in keinem Ziel gebucht");
                return;
            }

            matches.Add((target, found, targetReason));
        }

        var results = sim.Options.DryRun
            ? [.. matches.Select(_ => new ActionResult(true, "nur protokolliert"))]
            : await Task.WhenAll(matches.Select(x => x.Target.Api.AssignStopAsync(machine, x.Stop.Start, x.Stop.End, x.Reason.Id, sim.Options.PersonnelNumber, ct)));
        Interlocked.Increment(ref sim.ReasonsBooked);
        sim.Log.Write(LogArea.Stillstand, $"{machine}: Stillstand {stop.Start.ToLocalTime():dd.MM. HH:mm:ss}–{stop.End.ToLocalTime():HH:mm:ss} ({(stop.End - stop.Start).TotalMinutes:0.#} min) Grund {reason.Code} „{reason.Name}“: {Targets.Describe(sim, results)}");
        Targets.CheckSame(sim, $"{machine}: Grund nachbuchen", results);
    }
}
