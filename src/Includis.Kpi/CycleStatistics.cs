namespace Includis.Kpi;

/// <summary>Taktzeit-Größen nach INCLUDIS-Definition.</summary>
public sealed record CycleStatistics(
    TimeSpan TargetCycle,
    TimeSpan? LastCycle,
    TimeSpan? AverageCycle,
    double TargetStrokesPerMinute,
    double? ActualStrokesPerMinute,
    double TargetOutputPerHour,
    double? ActualOutputPerHour,
    bool? LastCycleWithinTolerance)
{
    /// <summary>
    /// Soll-/Ist-Takt [Hub/min] = 60 / Takt [s]; Ausstoß [Teile/h] = 3600 / Takt [s] × Multiplikator.
    /// Ø Takt = arithmetisches Mittel der gemessenen Takte. Toleranzband in Prozent vom Soll-Takt.
    /// </summary>
    public static CycleStatistics From(
        IReadOnlyList<TimeSpan> measuredCycles,
        TimeSpan targetCycle,
        int multiplier,
        double toleranceMinusPercent,
        double tolerancePlusPercent)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(targetCycle, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThan(multiplier, 1);

        TimeSpan? last = measuredCycles.Count > 0 ? measuredCycles[^1] : null;
        TimeSpan? average = measuredCycles.Count > 0
            ? TimeSpan.FromTicks((long)measuredCycles.Average(c => c.Ticks))
            : null;

        bool? withinTolerance = null;
        if (last is { } l)
        {
            var min = targetCycle.TotalSeconds * (1 - toleranceMinusPercent / 100);
            var max = targetCycle.TotalSeconds * (1 + tolerancePlusPercent / 100);
            withinTolerance = l.TotalSeconds >= min && l.TotalSeconds <= max;
        }

        return new CycleStatistics(
            targetCycle,
            last,
            average,
            StrokesPerMinute(targetCycle),
            average is { } a && a > TimeSpan.Zero ? StrokesPerMinute(a) : null,
            OutputPerHour(targetCycle, multiplier),
            average is { } b && b > TimeSpan.Zero ? OutputPerHour(b, multiplier) : null,
            withinTolerance);
    }

    public static double StrokesPerMinute(TimeSpan cycle) => 60 / cycle.TotalSeconds;

    public static double OutputPerHour(TimeSpan cycle, int multiplier) => 3600 / cycle.TotalSeconds * multiplier;
}
