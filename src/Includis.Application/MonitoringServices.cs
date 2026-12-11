using System.Collections.Concurrent;
using Includis.Core.Domain;
using Includis.Core.Time;
using Includis.Kpi;

namespace Includis.Application;

internal static class Culture
{
    public static readonly System.Globalization.CultureInfo De = System.Globalization.CultureInfo.GetCultureInfo("de-DE");
}

/// <summary>Aufgaben (BDA-Jobs): anlegen, ohne Dubletten; erledigen.</summary>
public sealed class TaskService(IncludisData data, TimeProvider time)
{
    /// <summary>Legt eine Aufgabe an. Gibt es zum selben Anlass schon eine offene, wird diese zurückgegeben.</summary>
    public (ShopfloorTask Task, bool Created) Create(Guid machineId, TaskKind kind, string title, string? details = null, string? sourceKey = null)
    {
        if (sourceKey is not null && data.Tasks.All().FirstOrDefault(t => t.State == TaskState.Open && t.SourceKey == sourceKey) is { } existing)
        {
            return (existing, false);
        }

        var task = new ShopfloorTask(Guid.NewGuid(), machineId, time.GetUtcNow(), kind, title) { Details = details, SourceKey = sourceKey };
        data.Tasks.Save(task);
        return (task, true);
    }

    public ShopfloorTask Complete(Guid taskId, Guid? userId, string? note)
    {
        var task = data.Tasks.Get(taskId) ?? throw new IncludisException("Die Aufgabe gibt es nicht.");
        var done = task with { State = TaskState.Done, DoneAt = time.GetUtcNow(), DoneBy = userId, DoneNote = note };
        data.Tasks.Save(done);
        return done;
    }

    public IReadOnlyList<ShopfloorTask> Open(Guid? machineId = null) =>
        [.. data.Tasks.All()
            .Where(t => t.State == TaskState.Open && (machineId is null || t.MachineId == machineId))
            .OrderBy(t => t.CreatedAt)];
}

/// <summary>
/// Überwacht eingehende Signale: Prozesswerte gegen Toleranzgrenzen, Taktzeiten gegen das Toleranzband.
/// Bei Abweichung entsteht eine Aufgabe und ein Alarm.
/// </summary>
public sealed class MonitoringService(IncludisData data, TaskService tasks, AlertService alerts, OrderService orders, SpecService specs)
{
    private readonly ConcurrentDictionary<Guid, bool> _channelViolation = new();
    private readonly ConcurrentDictionary<Guid, int> _cycleOutOfTolerance = new();

    public void OnSignals(Machine machine, IReadOnlyCollection<SignalRecord> signals)
    {
        // Grenzen aus den Fertigungsdaten des laufenden Auftrags (Artikel/Werkzeug/Maschine), sonst vom Messkanal.
        var limits = specs.CurrentLimits(machine.Id, orders.ActiveOrder(machine.Id));
        var channels = data.Channels.All()
            .Where(c => c.MachineId == machine.Id && c.Kind == ChannelKind.Process)
            .Select(c => limits.TryGetValue(c.Name, out var l) ? c with { Min = l.Min, Max = l.Max } : c)
            .ToDictionary(c => c.Name, StringComparer.OrdinalIgnoreCase);
        foreach (var s in signals.OrderBy(s => s.Timestamp))
        {
            if (s.Kind == SignalKind.Process && s.Channel is { } name && channels.TryGetValue(name, out var channel))
            {
                CheckProcess(machine, channel, s);
            }
            else if (s.Kind == SignalKind.CycleTime)
            {
                CheckCycle(machine, s);
            }
        }
    }

    public static bool IsViolation(ProcessChannel channel, double value) =>
        (channel.Min is { } min && value < min) || (channel.Max is { } max && value > max);

    private void CheckProcess(Machine machine, ProcessChannel channel, SignalRecord s)
    {
        var violation = IsViolation(channel, s.Value);
        var was = _channelViolation.GetValueOrDefault(channel.Id);
        _channelViolation[channel.Id] = violation;
        if (!violation || was)
        {
            return;
        }

        var (task, created) = tasks.Create(machine.Id, TaskKind.ProcessLimit,
            $"{machine.Number}: {channel.Name} außerhalb der Toleranz ({s.Value.ToString("0.##", Culture.De)} {channel.Unit})",
            $"Grenzen {channel.Min?.ToString("0.##", Culture.De) ?? "–"} bis {channel.Max?.ToString("0.##", Culture.De) ?? "–"} {channel.Unit}, gemessen {TimeZoneInfo.ConvertTime(s.Timestamp, data.TimeZoneOf(machine)):dd.MM.yyyy HH:mm:ss}",
            $"process-{channel.Id}");
        if (created)
        {
            alerts.NotifyTask(task);
        }
    }

    private void CheckCycle(Machine machine, SignalRecord s)
    {
        var limit = data.Settings.CycleToleranceTaskCount;
        var order = orders.ActiveOrder(machine.Id);
        if (limit <= 0 || order is null || order.TargetCycle <= TimeSpan.Zero)
        {
            return;
        }

        var target = order.TargetCycle.TotalSeconds;
        var outside = s.Value < target * (1 - machine.CycleToleranceMinusPercent / 100)
            || s.Value > target * (1 + machine.CycleTolerancePlusPercent / 100);
        var count = outside ? _cycleOutOfTolerance.AddOrUpdate(machine.Id, 1, (_, c) => c + 1) : 0;
        _cycleOutOfTolerance[machine.Id] = count;
        if (count != limit)
        {
            return;
        }

        var (task, created) = tasks.Create(machine.Id, TaskKind.CycleTolerance,
            $"{machine.Number}: Taktzeit außerhalb der Toleranz",
            $"{limit} Takte in Folge außerhalb von −{machine.CycleToleranceMinusPercent:0.#} % / +{machine.CycleTolerancePlusPercent:0.#} % um den Soll-Takt {target:0.##} s (Auftrag {order.Number}); zuletzt {s.Value:0.##} s.",
            $"cycle-{machine.Id}-{order.Id}");
        if (created)
        {
            alerts.NotifyTask(task);
        }
    }
}

/// <summary>Stand eines Wartungsplans.</summary>
public sealed record MaintenanceStatus(MaintenancePlan Plan, Machine Machine, double Used, double Share, bool Warning, bool Due);

/// <summary>Wartungspläne nach Laufstunden, Hüben oder Tagen (Condition Monitoring über Zähler).</summary>
public sealed class MaintenanceService(IncludisData data, TaskService tasks, AlertService alerts, OrderService orders, TimeProvider time)
{
    public MaintenanceStatus Status(MaintenancePlan plan)
    {
        var machine = data.Machines.Get(plan.MachineId) ?? throw new IncludisException("Die Maschine gibt es nicht.");
        var now = time.GetUtcNow();
        var since = new TimeInterval(plan.LastDoneAt < now ? plan.LastDoneAt : now, now);
        var used = plan.Basis switch
        {
            MaintenanceBasis.Days => since.Duration.TotalDays,
            MaintenanceBasis.Strokes => data.Signals.Read(machine.Id, since).Where(s => s.Kind == SignalKind.Stroke).Sum(s => s.Value),
            MaintenanceBasis.RunHours => RunHours(machine.Id, since),
            _ => 0,
        };
        var share = plan.Interval > 0 ? used / plan.Interval : 0;
        return new MaintenanceStatus(plan, machine, used, share, share >= plan.WarningShare, share >= 1);
    }

    public IReadOnlyList<MaintenanceStatus> All() =>
        [.. data.MaintenancePlans.All().Where(p => data.Machines.Get(p.MachineId) is not null).Select(Status).OrderByDescending(s => s.Share)];

    /// <summary>Legt für fällige Wartungen Aufgaben an und meldet sie. Wird regelmäßig aufgerufen.</summary>
    public void CheckDue()
    {
        foreach (var s in All().Where(s => s.Due))
        {
            var (task, created) = tasks.Create(s.Machine.Id, TaskKind.Maintenance, $"{s.Machine.Number}: Wartung fällig – {s.Plan.Name}",
                $"Intervall {s.Plan.Interval.ToString("0.##", Culture.De)} {Unit(s.Plan.Basis)}, erreicht {s.Used.ToString("0.#", Culture.De)} {Unit(s.Plan.Basis)}.",
                $"maintenance-{s.Plan.Id}-{s.Plan.LastDoneAt.UtcTicks}");
            if (created)
            {
                alerts.NotifyTask(task);
            }
        }
    }

    /// <summary>Wartung erledigt: Zähler beginnt neu, zugehörige offene Aufgabe wird geschlossen.</summary>
    public void Done(Guid planId, Guid? userId)
    {
        var plan = data.MaintenancePlans.Get(planId) ?? throw new IncludisException("Den Wartungsplan gibt es nicht.");
        foreach (var t in tasks.Open(plan.MachineId).Where(t => t.SourceKey == $"maintenance-{plan.Id}-{plan.LastDoneAt.UtcTicks}"))
        {
            tasks.Complete(t.Id, userId, "Wartung erledigt");
        }

        data.MaintenancePlans.Save(plan with { LastDoneAt = time.GetUtcNow() });
    }

    public static string Unit(MaintenanceBasis basis) => basis switch
    {
        MaintenanceBasis.RunHours => "Laufstunden",
        MaintenanceBasis.Strokes => "Hübe",
        _ => "Tage",
    };

    private double RunHours(Guid machineId, TimeInterval period)
    {
        var machine = data.Machines.Get(machineId);
        return machine is null ? 0 : IntervalSet.TotalDuration(orders.RunningIntervals(machine, period)).TotalHours;
    }
}

/// <summary>Energieverbrauch eines Zeitraums.</summary>
public sealed record EnergyResult(double TotalKwh, double ProductiveKwh, double StandbyKwh, long Good, double? KwhPerGoodPart);

/// <summary>Energieverbrauch einer Zeile (Tag, Woche, Auftrag).</summary>
public sealed record EnergyRow(string Label, TimeInterval Period, EnergyResult Result);

/// <summary>
/// Energiemanagement: Verbrauch aus Zählerständen (kWh), aufgeteilt in Produktion und Stillstand,
/// mit spezifischem Verbrauch je Gutteil. Zähler-Überläufe bzw. -Rücksetzungen werden erkannt.
/// </summary>
public sealed class EnergyService(IncludisData data, KpiService kpis, OrderService orders)
{
    public EnergyResult Consumption(Guid machineId, TimeInterval period, Guid? orderFilter = null)
    {
        var meters = data.Channels.All().Where(c => c.MachineId == machineId && c.Kind == ChannelKind.EnergyCounter).Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (meters.Count == 0)
        {
            return new EnergyResult(0, 0, 0, 0, null);
        }

        // Ein Tag Vorlauf, um den Zählerstand vor Beginn des Zeitraums zu kennen.
        var readings = data.Signals.Read(machineId, new TimeInterval(period.Start.AddDays(-1), period.End))
            .Where(s => s.Kind == SignalKind.Process && s.Channel is not null && meters.Contains(s.Channel))
            .GroupBy(s => s.Channel!, StringComparer.OrdinalIgnoreCase);

        var input = kpis.BuildInput(machineId, period, orderFilter);
        var running = input.RunningIntervals;
        var active = orderFilter is { } id ? orders.Segments(id).Select(s => s.Interval).ToList() : null;

        double total = 0, standby = 0;
        foreach (var meter in readings)
        {
            var list = meter.OrderBy(s => s.Timestamp).ToList();
            for (var i = 1; i < list.Count; i++)
            {
                var at = list[i].Timestamp;
                if (!period.Contains(at) || (active is not null && !active.Any(a => a.Contains(at))))
                {
                    continue;
                }

                var delta = list[i].Value - list[i - 1].Value;
                if (delta < 0)
                {
                    delta = list[i].Value;
                }

                total += delta;
                if (!running.Any(r => r.Contains(at)))
                {
                    standby += delta;
                }
            }
        }

        var good = KpiCalculator.Calculate(input).Good;
        return new EnergyResult(Math.Round(total, 3), Math.Round(total - standby, 3), Math.Round(standby, 3), good,
            good > 0 ? Math.Round(total / good, 5) : null);
    }

    public EnergyResult Combine(IEnumerable<EnergyResult> results)
    {
        var list = results.ToList();
        var total = list.Sum(r => r.TotalKwh);
        var good = list.Sum(r => r.Good);
        return new EnergyResult(Math.Round(total, 3), Math.Round(list.Sum(r => r.ProductiveKwh), 3), Math.Round(list.Sum(r => r.StandbyKwh), 3), good,
            good > 0 ? Math.Round(total / good, 5) : null);
    }

    public IReadOnlyList<EnergyRow> ByPeriod(IReadOnlyCollection<Guid> machineIds, TimeInterval period, Granularity granularity) =>
        [.. kpis.ByPeriod(machineIds, period, granularity)
            .Select(r => new EnergyRow(r.Label, r.Period, Combine(machineIds.Select(id => Consumption(id, r.Period)))))];
}
