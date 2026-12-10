namespace Includis.Core.Time;

/// <summary>
/// Mengenoperationen auf Listen von Zeitintervallen. Ergebnisse sind immer sortiert,
/// überschneidungsfrei und ohne leere Intervalle.
/// </summary>
public static class IntervalSet
{
    /// <summary>Sortiert und verschmilzt überlappende oder aneinandergrenzende Intervalle.</summary>
    public static IReadOnlyList<TimeInterval> Normalize(IEnumerable<TimeInterval> intervals)
    {
        var sorted = intervals.Where(i => !i.IsEmpty).OrderBy(i => i.Start).ToList();
        var result = new List<TimeInterval>(sorted.Count);

        foreach (var interval in sorted)
        {
            if (result.Count > 0 && interval.Start <= result[^1].End)
            {
                var last = result[^1];
                if (interval.End > last.End)
                {
                    result[^1] = new TimeInterval(last.Start, interval.End);
                }
            }
            else
            {
                result.Add(interval);
            }
        }

        return result;
    }

    /// <summary>Schnittmenge zweier Intervallmengen.</summary>
    public static IReadOnlyList<TimeInterval> Intersect(IEnumerable<TimeInterval> a, IEnumerable<TimeInterval> b)
    {
        var left = Normalize(a);
        var right = Normalize(b);
        var result = new List<TimeInterval>();
        int i = 0, j = 0;

        while (i < left.Count && j < right.Count)
        {
            var overlap = left[i].Intersect(right[j]);
            if (overlap is { } o)
            {
                result.Add(o);
            }

            if (left[i].End < right[j].End)
            {
                i++;
            }
            else
            {
                j++;
            }
        }

        return result;
    }

    /// <summary>Schnittmenge einer Intervallmenge mit einem einzelnen Intervall.</summary>
    public static IReadOnlyList<TimeInterval> Intersect(IEnumerable<TimeInterval> a, TimeInterval window) =>
        Intersect(a, [window]);

    /// <summary>Alle Zeit aus <paramref name="a"/>, die nicht in <paramref name="b"/> liegt.</summary>
    public static IReadOnlyList<TimeInterval> Subtract(IEnumerable<TimeInterval> a, IEnumerable<TimeInterval> b)
    {
        var left = Normalize(a);
        var right = Normalize(b);
        var result = new List<TimeInterval>();

        foreach (var interval in left)
        {
            var cursor = interval.Start;
            foreach (var cut in right)
            {
                if (cut.End <= cursor || cut.Start >= interval.End)
                {
                    continue;
                }

                if (cut.Start > cursor)
                {
                    result.Add(new TimeInterval(cursor, cut.Start));
                }

                if (cut.End > cursor)
                {
                    cursor = cut.End;
                }

                if (cursor >= interval.End)
                {
                    break;
                }
            }

            if (cursor < interval.End)
            {
                result.Add(new TimeInterval(cursor, interval.End));
            }
        }

        return result;
    }

    /// <summary>Gesamtdauer; überlappende Intervalle werden nur einmal gezählt.</summary>
    public static TimeSpan TotalDuration(IEnumerable<TimeInterval> intervals) =>
        Normalize(intervals).Aggregate(TimeSpan.Zero, (sum, i) => sum + i.Duration);
}
