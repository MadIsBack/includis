using Includis.Core.Domain;
using Includis.Core.Time;
using Includis.Kpi;

namespace Includis.Application;

public enum InsightLevel
{
    High,
    Medium,
    Info,
}

/// <summary>Hinweis auf eine Ursache oder Auffälligkeit, mit Zahlen begründet.</summary>
public sealed record Insight(InsightLevel Level, string Title, string Detail, Guid? MachineId = null);

/// <summary>
/// Automatische Ursachenhinweise: vergleicht einen Zeitraum mit den vier gleich langen Zeiträumen davor und
/// nennt, was sich verschlechtert hat und woran es liegt. Regelbasiert und nachvollziehbar, ohne KI-Dienst.
/// </summary>
public sealed class InsightService(IncludisData data, KpiService kpis, DowntimeService downtimes)
{
    public IReadOnlyList<Insight> Analyze(IReadOnlyCollection<Guid> machineIds, TimeInterval period, int referencePeriods = 4)
    {
        var result = new List<Insight>();
        var current = kpis.Calculate(machineIds, period);
        // Nur Vergleichszeiträume mit genug Daten (mindestens ein Viertel der aktuellen Laufzeit), sonst verzerren
        // Zeiträume vor der Inbetriebnahme oder mit Betriebsruhe den Durchschnitt.
        var minimum = current.ActualRunTime / 4;
        var usable = Enumerable.Range(1, referencePeriods)
            .Select(i => new TimeInterval(period.Start - period.Duration * i, period.End - period.Duration * i))
            .Select(r => (Interval: r, Result: kpis.Calculate(machineIds, r)))
            .Where(r => r.Result.ActualRunTime > TimeSpan.Zero && r.Result.ActualRunTime >= minimum)
            .ToList();
        var references = usable.Select(r => r.Interval).ToList();
        var refResults = usable.Select(r => r.Result).ToList();
        var name = machineIds.Count == 1 ? data.Machines.Get(machineIds.First())?.Number ?? "Maschine" : $"{machineIds.Count} Maschinen";

        if (refResults.Count == 0)
        {
            result.Add(new Insight(InsightLevel.Info, "Keine Vergleichsdaten", $"Für {name} gibt es in den {referencePeriods} gleich langen Zeiträumen davor zu wenig Laufzeit; Vergleiche sind noch nicht möglich."));
        }
        else
        {
            var reference = KpiAggregate.Combine(refResults);
            CompareOee(result, name, current, reference);
            CompareReasons(result, name, machineIds, period, references, refResults.Count);
            CompareScrap(result, name, machineIds, period, current, reference);
        }

        CheckUnbooked(result, name, current, machineIds, period);
        CheckCycle(result, machineIds, period);
        CheckTasks(result, machineIds, period);

        return [.. result.OrderBy(i => i.Level)];
    }

    private static void CompareOee(List<Insight> result, string name, MachineKpiResult cur, MachineKpiResult reference)
    {
        if (cur.Oee is not { } oee || reference.Oee is not { } refOee)
        {
            return;
        }

        var delta = oee - refOee;
        if (Math.Abs(delta) < 0.05)
        {
            return;
        }

        var factors = new (string Name, double Delta)[]
        {
            ("Verfügbarkeit", (cur.EffectiveAvailability ?? 0) - (reference.EffectiveAvailability ?? 0)),
            ("Leistung", (cur.Performance ?? 0) - (reference.Performance ?? 0)),
            ("Qualität", (cur.Quality ?? 0) - (reference.Quality ?? 0)),
        };

        if (delta < 0)
        {
            var main = factors.OrderBy(f => f.Delta).First();
            result.Add(new Insight(InsightLevel.High, $"{name}: OEE gesunken von {refOee:P1} auf {oee:P1}",
                $"Größter Einfluss: {main.Name} ({main.Delta * 100:+0.0;-0.0} Prozentpunkte). " +
                string.Join(", ", factors.Select(f => $"{f.Name} {f.Delta * 100:+0.0;-0.0} Pp"))));
        }
        else
        {
            var main = factors.OrderByDescending(f => f.Delta).First();
            result.Add(new Insight(InsightLevel.Info, $"{name}: OEE gestiegen von {refOee:P1} auf {oee:P1}",
                $"Größter Beitrag: {main.Name} ({main.Delta * 100:+0.0;-0.0} Prozentpunkte)."));
        }
    }

    private void CompareReasons(List<Insight> result, string name, IReadOnlyCollection<Guid> machineIds, TimeInterval period, List<TimeInterval> references, int refCount)
    {
        Dictionary<string, (double Minutes, int Count)> Minutes(TimeInterval p) => machineIds
            .SelectMany(id => downtimes.Stops(id, p))
            .Where(s => !s.IsShortStop)
            .GroupBy(s => s.Reason?.Name ?? "ohne Grund")
            .ToDictionary(g => g.Key, g => (g.Sum(s => s.Interval.Duration.TotalMinutes), g.Count()));

        var cur = Minutes(period);
        var refs = references.Select(Minutes).ToList();
        foreach (var (reason, (minutes, count)) in cur.OrderByDescending(c => c.Value.Minutes))
        {
            var refAvg = refs.Sum(r => r.GetValueOrDefault(reason).Minutes) / Math.Max(1, refCount);
            if (minutes < 30)
            {
                continue;
            }

            if (refAvg < 1)
            {
                result.Add(new Insight(InsightLevel.Medium, $"{name}: neuer Stillstandsgrund „{reason}“",
                    $"{minutes:0} min in {count} Stillständen; in den Vergleichszeiträumen kam der Grund nicht vor."));
            }
            else if (minutes >= refAvg * 1.5)
            {
                result.Add(new Insight(minutes - refAvg >= 120 ? InsightLevel.High : InsightLevel.Medium,
                    $"{name}: „{reason}“ deutlich länger",
                    $"{minutes:0} min statt durchschnittlich {refAvg:0} min ({(minutes / refAvg - 1) * 100:+0} %), {count} Stillstände."));
            }
        }

        var shortNow = machineIds.Sum(id => downtimes.Stops(id, period).Count(s => s.IsShortStop));
        var shortRef = references.Sum(r => machineIds.Sum(id => downtimes.Stops(id, r).Count(s => s.IsShortStop))) / (double)Math.Max(1, refCount);
        if (shortNow >= 10 && shortNow >= shortRef * 1.5)
        {
            result.Add(new Insight(InsightLevel.Medium, $"{name}: mehr Kurzstillstände",
                $"{shortNow} Kurzstillstände statt durchschnittlich {shortRef:0}. Häufige Ursachen: Materialzufuhr, Sensorik, Teilestau."));
        }
    }

    private void CompareScrap(List<Insight> result, string name, IReadOnlyCollection<Guid> machineIds, TimeInterval period, MachineKpiResult cur, MachineKpiResult reference)
    {
        if (cur.ScrapRate is not { } rate || (rate - (reference.ScrapRate ?? 0)) < 0.01)
        {
            return;
        }

        var top = data.ScrapBookings.Where(b => machineIds.Contains(b.MachineId) && b.Timestamp >= period.Start && b.Timestamp < period.End)
            .GroupBy(b => b.ReasonId is { } id ? data.ScrapReasons.Get(id)?.Name ?? "ohne Grund" : "ohne Grund")
            .Select(g => (Reason: g.Key, Quantity: g.Sum(b => b.Quantity)))
            .OrderByDescending(x => x.Quantity)
            .FirstOrDefault();
        result.Add(new Insight(InsightLevel.Medium, $"{name}: Ausschussquote gestiegen auf {rate:P1}",
            $"Vorher {reference.ScrapRate ?? 0:P1}." + (top.Reason is null ? string.Empty : $" Häufigster Grund: {top.Reason} ({top.Quantity} Teile).")));
    }

    private static void CheckUnbooked(List<Insight> result, string name, MachineKpiResult cur, IReadOnlyCollection<Guid> machineIds, TimeInterval period)
    {
        var stopped = cur.PlannedCapacity - cur.ActualRunTime;
        if (stopped > TimeSpan.Zero && cur.UnbookedDowntime >= TimeSpan.FromMinutes(30) && cur.UnbookedDowntime / stopped >= 0.2)
        {
            result.Add(new Insight(InsightLevel.Medium, $"{name}: viele Stillstände ohne Grund",
                $"{cur.UnbookedDowntime.TotalHours:0.0} h ungebucht ({cur.UnbookedDowntime / stopped:P0} der Stillstandszeit). Ohne Gründe lassen sich Ursachen nicht auswerten."));
        }
    }

    private void CheckCycle(List<Insight> result, IReadOnlyCollection<Guid> machineIds, TimeInterval period)
    {
        foreach (var id in machineIds)
        {
            var machine = data.Machines.Get(id);
            var input = kpis.BuildInput(id, period, null);
            var cycles = data.Signals.Read(id, period).Where(s => s.Kind == SignalKind.CycleTime).Select(s => s.Value).ToList();
            var theoreticalPerStroke = input.Production.Where(p => p.Quantities.Strokes > 0).ToList();
            if (machine is null || cycles.Count < 20 || theoreticalPerStroke.Count == 0)
            {
                continue;
            }

            var strokes = theoreticalPerStroke.Sum(p => p.Quantities.Strokes);
            var target = theoreticalPerStroke.Sum(p => p.Quantities.TargetCycle.TotalSeconds * p.Quantities.Strokes) / strokes;
            var actual = cycles.Average();
            if (target > 0 && actual > target * 1.05)
            {
                result.Add(new Insight(InsightLevel.Medium, $"{machine.Number}: Taktzeit {(actual / target - 1) * 100:0} % über Soll",
                    $"Ø {actual:0.0} s statt {target:0.0} s. Das senkt die Leistung, nicht die Verfügbarkeit."));
            }
        }
    }

    private void CheckTasks(List<Insight> result, IReadOnlyCollection<Guid> machineIds, TimeInterval period)
    {
        var tasks = data.Tasks.All().Where(t => machineIds.Contains(t.MachineId)).ToList();
        var process = tasks.Count(t => t.Kind == TaskKind.ProcessLimit && period.Contains(t.CreatedAt));
        if (process > 0)
        {
            result.Add(new Insight(InsightLevel.Medium, $"{process} Prozessgrenzen-Verletzungen im Zeitraum", "Siehe Aufgaben und Prozessdaten."));
        }

        var maintenance = tasks.Count(t => t.Kind == TaskKind.Maintenance && t.State == TaskState.Open);
        if (maintenance > 0)
        {
            result.Add(new Insight(InsightLevel.Info, $"{maintenance} fällige Wartungen offen", "Überfällige Wartung erhöht das Risiko ungeplanter Stillstände."));
        }
    }
}
