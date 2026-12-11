using Includis.Core.Domain;
using Includis.Core.Time;

namespace Includis.Kpi;

/// <summary>Gebuchter Stillstand; <c>ReasonId</c> = <c>null</c> heißt ungebucht.</summary>
public sealed record DowntimeBooking(TimeInterval Interval, Guid? ReasonId);

/// <summary>
/// Produktionsleistung eines Auftrags im Betrachtungszeitraum. <see cref="Theoretical"/> = theoretische Laufzeit, wenn sie
/// nicht aus Produziert × Soll-Takt / Multiplikator folgt (wechselnde Kavitäten, parallele Aufträge teilen sich die Hübe).
/// </summary>
public sealed record ProductionSlice(OrderQuantities Quantities)
{
    public TimeSpan? Theoretical { get; init; }
}

/// <summary>Alle Eingangsdaten einer Maschine für einen Betrachtungszeitraum.</summary>
/// <param name="Period">Betrachtungszeitraum (Gesamtzeit), z. B. eine Schicht oder ein Produktionstag.</param>
/// <param name="PlannedIntervals">Plankapazität aus dem Werkskalender.</param>
/// <param name="RunningIntervals">Zeiten mit Signal „Maschine läuft“ = 1.</param>
public sealed record MachineKpiInput(
    TimeInterval Period,
    IReadOnlyList<TimeInterval> PlannedIntervals,
    IReadOnlyList<TimeInterval> RunningIntervals,
    IReadOnlyList<DowntimeBooking> Downtimes,
    IReadOnlyDictionary<Guid, DowntimeReason> Reasons,
    IReadOnlyList<ProductionSlice> Production,
    ScrapMode ScrapMode = ScrapMode.Booked);

/// <summary>Zeiten, Mengen und Kennzahlen. Quoten sind Anteile (0,5 = 50 %); <c>null</c> bei Nenner 0.</summary>
public sealed record MachineKpiResult(
    TimeSpan TotalTime,
    TimeSpan PlannedCapacity,
    TimeSpan PlannedDowntime,
    TimeSpan TargetRunTime,
    TimeSpan ActualRunTime,
    TimeSpan RunTimeOutsideCalendar,
    TimeSpan UnbookedDowntime,
    TimeSpan OrderShortage,
    TimeSpan TheoreticalRunTime,
    long Produced,
    long Scrap,
    long Good,
    double? MachineAvailability,
    double? EffectiveAvailability,
    double? Performance,
    double? Quality,
    double? Oee,
    double? Utilization,
    double? ScrapRate)
{
    /// <summary>Zeit in der Betriebsart Optimieren (läuft und steht).</summary>
    public TimeSpan OptimizationTime { get; init; }

    /// <summary>Davon beim Optimieren produzierte Teile (zählen zum Auftrag, hier separat ausgewiesen).</summary>
    public long OptimizationParts { get; init; }

    /// <summary>Zeit in der Betriebsart Mustern.</summary>
    public TimeSpan SamplingTime { get; init; }

    /// <summary>Musterteile; zählen nicht als Produktion.</summary>
    public long SamplingParts { get; init; }
}

/// <summary>
/// Berechnet die Kennzahlen nach INCLUDIS-Definition:
/// <list type="bullet">
/// <item>Maschinenverfügbarkeit = Ist-Laufzeit / Gesamtzeit</item>
/// <item>Effektive Verfügbarkeit = Ist-Laufzeit / (Plankapazität − geplante Stillstände) = Ist-Laufzeit / Soll-Laufzeit</item>
/// <item>Leistung = Σ (Produziert × Soll-Takt / Multiplikator) / Ist-Laufzeit</item>
/// <item>Qualität = Gut / Produziert</item>
/// <item>OEE = effektive Verfügbarkeit × Leistung × Qualität</item>
/// <item>Auslastung = (Plankapazität − Auftragsmangel) / Plankapazität</item>
/// </list>
/// Stillstände senken nie die Leistung, nur die Verfügbarkeit. Ungebuchte Stillstände
/// senken immer die Verfügbarkeit. Laufzeit außerhalb der Schichtzeit erweitert die Plankapazität.
/// </summary>
public static class KpiCalculator
{
    public static MachineKpiResult Calculate(MachineKpiInput input)
    {
        var period = input.Period;
        var calendarPlan = IntervalSet.Intersect(input.PlannedIntervals, period);
        var running = IntervalSet.Intersect(input.RunningIntervals, period);

        // Läuft die Maschine außerhalb der Schichtzeit, erweitert diese Laufzeit die Plankapazität.
        var runningOutsideCalendar = IntervalSet.Subtract(running, calendarPlan);
        var plan = IntervalSet.Normalize(calendarPlan.Concat(runningOutsideCalendar));
        var runningInPlan = running;

        // Stillstand ist nur, wo die Maschine nicht läuft.
        var stoppedInPlan = IntervalSet.Subtract(plan, running);

        var plannedDowntime = IntervalSet.Intersect(
            stoppedInPlan,
            BookingsWhere(input, r => r.Status == DowntimeStatus.Planned));

        var orderShortage = IntervalSet.Intersect(
            stoppedInPlan,
            BookingsWhere(input, r => r.IsOrderShortage));

        var bookedWithReason = input.Downtimes
            .Where(d => d.ReasonId is { } id && input.Reasons.ContainsKey(id) && !input.Reasons[id].IsUnbookedDefault)
            .Select(d => d.Interval);
        var unbooked = IntervalSet.Subtract(stoppedInPlan, bookedWithReason);

        var totalTime = period.Duration;
        var plannedCapacity = IntervalSet.TotalDuration(plan);
        var plannedDowntimeDuration = IntervalSet.TotalDuration(plannedDowntime);
        var targetRunTime = plannedCapacity - plannedDowntimeDuration;
        var actualRunTime = IntervalSet.TotalDuration(running);
        var actualRunTimeInPlan = IntervalSet.TotalDuration(runningInPlan);
        var outsideCalendar = IntervalSet.TotalDuration(runningOutsideCalendar);
        var orderShortageDuration = IntervalSet.TotalDuration(orderShortage);

        long produced = 0, scrap = 0, good = 0;
        var theoreticalTicks = 0L;
        foreach (var slice in input.Production)
        {
            var q = QuantityCalculator.Calculate(slice.Quantities, input.ScrapMode);
            produced += q.Produced;
            scrap += q.Scrap;
            good += q.Good;
            theoreticalTicks += slice.Theoretical?.Ticks ?? q.Produced * slice.Quantities.TargetCycle.Ticks / slice.Quantities.Multiplier;
        }

        var theoretical = TimeSpan.FromTicks(theoreticalTicks);

        var machineAvailability = Ratio(actualRunTime, totalTime);
        var effectiveAvailability = Ratio(actualRunTimeInPlan, targetRunTime);
        var performance = Ratio(theoretical, actualRunTime);
        double? quality = produced > 0 ? (double)good / produced : null;
        double? oee = effectiveAvailability * performance * quality;
        var utilization = Ratio(plannedCapacity - orderShortageDuration, plannedCapacity);
        double? scrapRate = produced > 0 ? (double)scrap / produced : null;

        return new MachineKpiResult(
            totalTime,
            plannedCapacity,
            plannedDowntimeDuration,
            targetRunTime,
            actualRunTime,
            outsideCalendar,
            IntervalSet.TotalDuration(unbooked),
            orderShortageDuration,
            theoretical,
            produced,
            scrap,
            good,
            machineAvailability,
            effectiveAvailability,
            performance,
            quality,
            oee,
            utilization,
            scrapRate);
    }

    private static IEnumerable<TimeInterval> BookingsWhere(MachineKpiInput input, Func<DowntimeReason, bool> predicate) =>
        input.Downtimes
            .Where(d => d.ReasonId is { } id && input.Reasons.TryGetValue(id, out var reason) && predicate(reason))
            .Select(d => d.Interval);

    private static double? Ratio(TimeSpan numerator, TimeSpan denominator) =>
        denominator > TimeSpan.Zero ? numerator / denominator : null;
}
