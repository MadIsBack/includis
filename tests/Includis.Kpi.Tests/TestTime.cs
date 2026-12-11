using Includis.Core.Time;

namespace Includis.Kpi.Tests;

/// <summary>Hilfen für lesbare Testzeiten an einem festen Tag (UTC).</summary>
internal static class TestTime
{
    private static readonly DateTimeOffset Day = new(2026, 12, 10, 0, 0, 0, TimeSpan.Zero);

    public static DateTimeOffset At(double hour) => Day.AddHours(hour);

    public static TimeInterval Hours(double from, double to) => new(At(from), At(to));
}
