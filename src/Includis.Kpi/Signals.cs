using Includis.Core.Time;

namespace Includis.Kpi;

/// <summary>Flanke des Signals „Maschine läuft“ (1/0), wie die Datenerfassung sie entschieden hat.</summary>
public sealed record RunningSignal(DateTimeOffset Timestamp, bool IsRunning);

/// <summary>Erkannter Stillstand; Kurzstillstände liegen unter der Schwelle der Maschine.</summary>
public sealed record DetectedStop(TimeInterval Interval, bool IsShortStop);

public static class SignalTimeline
{
    /// <summary>
    /// Baut aus den Flanken die Laufzeit-Intervalle im Zeitraum. Der Zustand vor der ersten
    /// Flanke wird über <paramref name="initiallyRunning"/> vorgegeben.
    /// </summary>
    public static IReadOnlyList<TimeInterval> BuildRunningIntervals(
        IEnumerable<RunningSignal> signals,
        TimeInterval period,
        bool initiallyRunning = false)
    {
        var result = new List<TimeInterval>();
        var running = initiallyRunning;
        var since = period.Start;

        foreach (var signal in signals.OrderBy(s => s.Timestamp))
        {
            var at = signal.Timestamp < period.Start ? period.Start : signal.Timestamp > period.End ? period.End : signal.Timestamp;
            if (signal.IsRunning == running)
            {
                continue;
            }

            if (running && at > since)
            {
                result.Add(new TimeInterval(since, at));
            }

            running = signal.IsRunning;
            since = at;
        }

        if (running && period.End > since)
        {
            result.Add(new TimeInterval(since, period.End));
        }

        return IntervalSet.Normalize(result);
    }

    /// <summary>Stillstände innerhalb der Plankapazität, eingeteilt nach der Kurzstillstand-Schwelle.</summary>
    public static IReadOnlyList<DetectedStop> DetectStops(
        IEnumerable<TimeInterval> running,
        IEnumerable<TimeInterval> planned,
        TimeSpan shortStopThreshold) =>
        IntervalSet.Subtract(planned, running)
            .Select(i => new DetectedStop(i, i.Duration < shortStopThreshold))
            .ToList();
}
