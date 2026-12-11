namespace Includis.Kpi;

public static class KpiAggregate
{
    /// <summary>
    /// Fasst Ergebnisse mehrerer Maschinen oder Zeiträume zusammen. Zeiten und Mengen werden
    /// summiert, Quoten aus den Summen neu berechnet (nicht gemittelt).
    /// </summary>
    public static MachineKpiResult Combine(IReadOnlyCollection<MachineKpiResult> results)
    {
        TimeSpan Sum(Func<MachineKpiResult, TimeSpan> f) => results.Aggregate(TimeSpan.Zero, (s, r) => s + f(r));
        long Count(Func<MachineKpiResult, long> f) => results.Sum(f);
        static double? Ratio(TimeSpan a, TimeSpan b) => b > TimeSpan.Zero ? a / b : null;

        var total = Sum(r => r.TotalTime);
        var plan = Sum(r => r.PlannedCapacity);
        var plannedDowntime = Sum(r => r.PlannedDowntime);
        var target = Sum(r => r.TargetRunTime);
        var run = Sum(r => r.ActualRunTime);
        var outside = Sum(r => r.RunTimeOutsideCalendar);
        var unbooked = Sum(r => r.UnbookedDowntime);
        var shortage = Sum(r => r.OrderShortage);
        var theoretical = Sum(r => r.TheoreticalRunTime);
        var produced = Count(r => r.Produced);
        var scrap = Count(r => r.Scrap);
        var good = Count(r => r.Good);

        var effective = Ratio(run, target);
        var performance = Ratio(theoretical, run);
        double? quality = produced > 0 ? (double)good / produced : null;

        return new MachineKpiResult(
            total,
            plan,
            plannedDowntime,
            target,
            run,
            outside,
            unbooked,
            shortage,
            theoretical,
            produced,
            scrap,
            good,
            Ratio(run, total),
            effective,
            performance,
            quality,
            effective * performance * quality,
            Ratio(plan - shortage, plan),
            produced > 0 ? (double)scrap / produced : null)
        {
            OptimizationTime = Sum(r => r.OptimizationTime),
            OptimizationParts = Count(r => r.OptimizationParts),
            SamplingTime = Sum(r => r.SamplingTime),
            SamplingParts = Count(r => r.SamplingParts),
        };
    }
}
