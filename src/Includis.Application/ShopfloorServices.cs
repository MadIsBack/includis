using Includis.Core.Domain;
using Includis.Core.Time;
using Includis.Kpi;

namespace Includis.Application;

/// <summary>Erkannter Stillstand mit zugeordnetem Grund (falls vorhanden).</summary>
public sealed record StopInfo(Guid MachineId, TimeInterval Interval, bool IsShortStop, DowntimeReason? Reason);

/// <summary>Aktueller Zustand einer Maschine für Leitstand und Terminal.</summary>
public sealed record MachineStatus(
    Machine Machine,
    bool IsRunning,
    DateTimeOffset? Since,
    ProductionOrder? ActiveOrder,
    double? LastCycleSeconds,
    bool? LastCycleWithinTolerance,
    MachineKpiResult? CurrentShift,
    string? CurrentShiftName,
    ToolLifeStatus? Tool);

/// <summary>Standzeit eines Werkzeugs.</summary>
public sealed record ToolLifeStatus(Tool Tool, long Strokes, long? Life, double? Share, bool Warning, bool Exceeded);

/// <summary>Stillstände erkennen und begründen.</summary>
public sealed class DowntimeService(IncludisData data, OrderService orders, TimeProvider time)
{
    public IReadOnlyList<StopInfo> Stops(Guid machineId, TimeInterval period)
    {
        var machine = data.Machines.Get(machineId) ?? throw new IncludisException("Die Maschine gibt es nicht.");
        var planned = data.CalendarOf(machine).GetPlannedIntervals(period);
        var signals = data.Signals.Read(machineId, period).Where(s => s.Kind == SignalKind.Running);
        var initial = data.Signals.LastBefore(machineId, SignalKind.Running, period.Start)?.Value > 0.5;
        var running = SignalTimeline.BuildRunningIntervals(signals.Select(s => new RunningSignal(s.Timestamp, s.Value > 0.5)), period, initial);
        var assignments = data.DowntimeAssignments.All()
            .Where(a => a.MachineId == machineId)
            .Select(a => (Interval: new TimeInterval(a.Start, a.End), a.ReasonId))
            .ToList();

        // Rüsten und begründete Unterbrechungen am Terminal gelten als gebucht.
        var setupReason = data.DowntimeReasons.All().FirstOrDefault(r => r.IsSetup);
        foreach (var segment in orders.SegmentsOnMachine(machineId, period))
        {
            if (segment.Status == Core.Domain.OrderStatus.Interrupted && segment.ReasonId is { } reasonId)
            {
                assignments.Add((segment.Interval, reasonId));
            }
            else if (segment.Status == Core.Domain.OrderStatus.Setup && setupReason is not null)
            {
                assignments.Add((segment.Interval, setupReason.Id));
            }
        }

        var defaultReason = data.Settings.UnbookedDowntimeMode == UnbookedDowntimeMode.StandardReason
            ? data.DowntimeReasons.All().FirstOrDefault(r => r.IsUnbookedDefault)
            : null;

        return [.. SignalTimeline.DetectStops(running, planned, machine.ShortStopThreshold)
            .Select(stop =>
            {
                var assigned = assignments
                    .Where(a => a.Interval.Start < stop.Interval.End && a.Interval.End > stop.Interval.Start)
                    .Select(a => (Guid?)a.ReasonId)
                    .LastOrDefault();
                var reason = assigned is { } id ? data.DowntimeReasons.Get(id) : null;
                return new StopInfo(machineId, stop.Interval, stop.IsShortStop, reason ?? (stop.IsShortStop ? null : defaultReason));
            })];
    }

    /// <summary>Stillstände der letzten Stunden ohne echten Grund (offen am Terminal).</summary>
    public IReadOnlyList<StopInfo> OpenStops(Guid machineId, TimeSpan lookBack)
    {
        var now = time.GetUtcNow();
        return [.. Stops(machineId, new TimeInterval(now - lookBack, now))
            .Where(s => !s.IsShortStop && (s.Reason is null || s.Reason.IsUnbookedDefault))];
    }

    /// <summary>Ordnet einem Stillstand einen Grund zu; eine vorhandene Zuordnung wird ersetzt.</summary>
    public DowntimeAssignment Assign(Guid machineId, TimeInterval stop, Guid reasonId, Guid? userId)
    {
        if (data.DowntimeReasons.Get(reasonId) is null)
        {
            throw new IncludisException("Den Stillstandsgrund gibt es nicht.");
        }

        foreach (var old in data.DowntimeAssignments.All()
                     .Where(a => a.MachineId == machineId && a.Start < stop.End && a.End > stop.Start))
        {
            data.DowntimeAssignments.Delete(old.Id);
        }

        var assignment = new DowntimeAssignment(Guid.NewGuid(), machineId, stop.Start, stop.End, reasonId, userId);
        data.DowntimeAssignments.Save(assignment);
        return assignment;
    }
}

/// <summary>Werkzeugstandzeiten.</summary>
public sealed class ToolLifeService(IncludisData data)
{
    public ToolLifeStatus Status(Tool tool)
    {
        double? share = tool.ToolLifeStrokes is > 0 ? (double)tool.StrokesSinceReset / tool.ToolLifeStrokes.Value : null;
        return new ToolLifeStatus(tool, tool.StrokesSinceReset, tool.ToolLifeStrokes, share,
            share >= tool.ToolLifeWarningShare, share >= 1);
    }

    public IReadOnlyList<ToolLifeStatus> All() => [.. data.Tools.All().Select(Status).OrderByDescending(s => s.Share ?? 0)];

    public void Reset(Guid toolId)
    {
        var tool = data.Tools.Get(toolId) ?? throw new IncludisException("Das Werkzeug gibt es nicht.");
        data.Tools.Save(tool with { StrokesSinceReset = 0 });
    }
}

/// <summary>Nimmt Maschinensignale an, speichert sie und zählt Werkzeughübe.</summary>
public sealed class SignalIngestService(IncludisData data, OrderService orders, AlertService alerts, MonitoringService monitoring)
{
    public int Ingest(Guid machineId, IReadOnlyCollection<SignalRecord> signals)
    {
        var machine = data.Machines.Get(machineId) ?? throw new IncludisException("Die Maschine gibt es nicht.");
        var valid = signals.Where(s => s.MachineId == machineId).ToList();
        data.Signals.Append(valid);
        monitoring.OnSignals(machine, valid);

        var strokes = (long)valid.Where(s => s.Kind == SignalKind.Stroke).Sum(s => s.Value);
        if (strokes > 0 && orders.ActiveOrder(machineId) is { ToolId: { } toolId } && data.Tools.Get(toolId) is { } tool)
        {
            var updated = tool with { StrokesSinceReset = tool.StrokesSinceReset + strokes };
            data.Tools.Save(updated);
            alerts.OnToolStrokes(tool, updated);
        }

        return valid.Count;
    }
}

/// <summary>Live-Zustand der Maschinen.</summary>
public sealed class MachineStatusService(IncludisData data, OrderService orders, KpiService kpis, ToolLifeService tools, TimeProvider time)
{
    public MachineStatus Status(Guid machineId)
    {
        var machine = data.Machines.Get(machineId) ?? throw new IncludisException("Die Maschine gibt es nicht.");
        var now = time.GetUtcNow();
        var lastRun = data.Signals.LastBefore(machineId, SignalKind.Running, now.AddTicks(1));
        var lastCycle = data.Signals.LastBefore(machineId, SignalKind.CycleTime, now.AddTicks(1));
        var order = orders.ActiveOrder(machineId);

        bool? withinTolerance = null;
        if (lastCycle is not null && order is not null && order.TargetCycle > TimeSpan.Zero)
        {
            var target = order.TargetCycle.TotalSeconds;
            withinTolerance = lastCycle.Value >= target * (1 - machine.CycleToleranceMinusPercent / 100)
                && lastCycle.Value <= target * (1 + machine.CycleTolerancePlusPercent / 100);
        }

        var calendar = data.CalendarOf(machine);
        var shift = calendar.GetShifts(new TimeInterval(now.AddHours(-24), now.AddTicks(1))).LastOrDefault(s => s.Interval.Contains(now));
        MachineKpiResult? current = shift is null
            ? null
            : kpis.Calculate(machineId, new TimeInterval(shift.Interval.Start, now));

        var tool = order?.ToolId is { } toolId && data.Tools.Get(toolId) is { } t ? tools.Status(t) : null;

        return new MachineStatus(machine, lastRun?.Value > 0.5, lastRun?.Timestamp, order, lastCycle?.Value,
            withinTolerance, current, shift?.ShiftName, tool);
    }

    public IReadOnlyList<MachineStatus> All() =>
        [.. data.Machines.All().OrderBy(m => m.Number).Select(m => Status(m.Id))];
}
