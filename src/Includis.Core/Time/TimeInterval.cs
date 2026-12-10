namespace Includis.Core.Time;

/// <summary>
/// Halboffenes Zeitintervall [Start, End). Alle Zeitpunkte tragen ihren UTC-Offset,
/// damit Sommer-/Winterzeit und Standorte in verschiedenen Zeitzonen eindeutig sind.
/// </summary>
public readonly record struct TimeInterval
{
    public TimeInterval(DateTimeOffset start, DateTimeOffset end)
    {
        if (end < start)
        {
            throw new ArgumentException("Das Ende liegt vor dem Beginn.", nameof(end));
        }

        Start = start;
        End = end;
    }

    public DateTimeOffset Start { get; }

    public DateTimeOffset End { get; }

    public TimeSpan Duration => End - Start;

    public bool IsEmpty => End <= Start;

    public bool Contains(DateTimeOffset instant) => instant >= Start && instant < End;

    /// <summary>Schnittmenge zweier Intervalle oder <c>null</c>, wenn sie sich nicht überlappen.</summary>
    public TimeInterval? Intersect(TimeInterval other)
    {
        var start = Start > other.Start ? Start : other.Start;
        var end = End < other.End ? End : other.End;
        return end > start ? new TimeInterval(start, end) : null;
    }

    public override string ToString() => $"[{Start:O} – {End:O})";
}
