using Includis.Calendar;
using Includis.Core.Time;
using static Includis.Kpi.Tests.TestTime;

namespace Includis.Kpi.Tests;

public class SignalTimelineTests
{
    [Fact]
    public void Laufzeit_aus_Flanken()
    {
        var running = SignalTimeline.BuildRunningIntervals(
            [
                new RunningSignal(At(6), true),
                new RunningSignal(At(8), false),
                new RunningSignal(At(8.5), true),
                new RunningSignal(At(8.5), true),
                new RunningSignal(At(13), false),
            ],
            Hours(6, 14));

        Assert.Equal(2, running.Count);
        Assert.Equal(TimeSpan.FromHours(6.5), IntervalSet.TotalDuration(running));
    }

    [Fact]
    public void Kurzstillstand_unter_Schwelle()
    {
        var stops = SignalTimeline.DetectStops(
            [Hours(6, 7), Hours(7.01, 14)],
            [Hours(6, 14)],
            TimeSpan.FromSeconds(60));

        var stop = Assert.Single(stops);
        Assert.True(stop.IsShortStop);
    }
}

public class ProductionCalendarTests
{
    private static readonly TimeZoneInfo Berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");

    private static DateTimeOffset Local(int year, int month, int day, int hour) =>
        new(new DateTime(year, month, day, hour, 0, 0), Berlin.GetUtcOffset(new DateTime(year, month, day, hour, 0, 0)));

    [Fact]
    public void Standardmodell_hat_drei_Schichten_je_Produktionstag()
    {
        var calendar = new ProductionCalendar(ShiftModel.Standard, Berlin);
        var day = new TimeInterval(Local(2026, 12, 10, 6), Local(2026, 12, 11, 6));

        var shifts = calendar.GetShifts(day);

        Assert.Equal(3, shifts.Count);
        Assert.Equal(TimeSpan.FromHours(24), IntervalSet.TotalDuration(calendar.GetPlannedIntervals(day)));
        Assert.All(shifts, s => Assert.Equal(new DateOnly(2026, 12, 10), s.ProductionDay));
    }

    [Fact]
    public void Nachts_um_drei_gehoert_zum_Vortag()
    {
        var calendar = new ProductionCalendar(ShiftModel.Standard, Berlin);

        Assert.Equal(new DateOnly(2026, 12, 10), calendar.GetProductionDay(Local(2026, 12, 11, 3)));
        Assert.Equal(new DateOnly(2026, 12, 11), calendar.GetProductionDay(Local(2026, 12, 11, 6)));
    }

    [Fact]
    public void Nachtschicht_bei_Zeitumstellung_im_Fruehjahr_dauert_sieben_Stunden()
    {
        var calendar = new ProductionCalendar(ShiftModel.Standard, Berlin);
        var period = new TimeInterval(Local(2027, 3, 27, 6), Local(2027, 3, 28, 6));

        var night = Assert.Single(calendar.GetShifts(period), s => s.ShiftName.Contains("Nacht"));

        Assert.Equal(TimeSpan.FromHours(7), night.Interval.Duration);
    }

    [Fact]
    public void Pausen_werden_abgezogen()
    {
        var model = ShiftModel.Standard with
        {
            Shifts =
            [
                new ShiftDefinition("Früh", new TimeOnly(6, 0), new TimeOnly(14, 0))
                {
                    Breaks = [new BreakDefinition(new TimeOnly(9, 0), TimeSpan.FromMinutes(30))],
                },
                new ShiftDefinition("Nacht", new TimeOnly(22, 0), new TimeOnly(6, 0))
                {
                    Breaks = [new BreakDefinition(new TimeOnly(2, 0), TimeSpan.FromMinutes(30))],
                },
            ],
        };
        var calendar = new ProductionCalendar(model, Berlin);
        var day = new TimeInterval(Local(2026, 12, 10, 6), Local(2026, 12, 11, 6));

        Assert.Equal(TimeSpan.FromHours(15), IntervalSet.TotalDuration(calendar.GetPlannedIntervals(day)));
    }

    [Fact]
    public void Feiertag_und_freie_Schicht()
    {
        var calendar = new ProductionCalendar(
            ShiftModel.Standard,
            Berlin,
            [
                new CalendarException(new DateOnly(2026, 12, 25), null, IsOff: true),
                new CalendarException(new DateOnly(2026, 12, 24), "Schicht 3 (Nacht)", IsOff: true),
            ]);

        var christmas = new TimeInterval(Local(2026, 12, 25, 6), Local(2026, 12, 26, 6));
        var eve = new TimeInterval(Local(2026, 12, 24, 6), Local(2026, 12, 25, 6));

        Assert.Empty(calendar.GetShifts(christmas));
        Assert.Equal(TimeSpan.FromHours(16), IntervalSet.TotalDuration(calendar.GetPlannedIntervals(eve)));
    }

    [Fact]
    public void Arbeitstage_einschraenken()
    {
        var model = ShiftModel.Standard with
        {
            WorkingDays = new HashSet<DayOfWeek> { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday },
        };
        var calendar = new ProductionCalendar(model, Berlin);

        // 12.12.2026 ist ein Samstag.
        var saturday = new TimeInterval(Local(2026, 12, 12, 6), Local(2026, 12, 13, 6));

        Assert.Empty(calendar.GetShifts(saturday));
    }
}

public class IntervalSetTests
{
    [Fact]
    public void Normalisieren_verschmilzt_Ueberlappungen()
    {
        var result = IntervalSet.Normalize([Hours(8, 10), Hours(6, 8), Hours(9, 11), Hours(12, 12)]);

        var single = Assert.Single(result);
        Assert.Equal(Hours(6, 11), single);
    }

    [Fact]
    public void Abziehen_schneidet_Loecher()
    {
        var result = IntervalSet.Subtract([Hours(6, 14)], [Hours(8, 9), Hours(12, 15)]);

        Assert.Equal(2, result.Count);
        Assert.Equal(Hours(6, 8), result[0]);
        Assert.Equal(Hours(9, 12), result[1]);
    }
}

public class WeekdayShiftTests
{
    [Fact]
    public void Freitag_nur_eine_Schicht_bis_18_Uhr_und_Wochenende_frei()
    {
        // Mo–Do Früh 06–14 und Spät 14–22; Freitag Früh 06–14 und Spät nur bis 18:00; Sa/So frei.
        var workdays = new[] { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday };
        var definition = new CalendarDefinition(Guid.NewGuid(), Guid.NewGuid(), "2-Schicht")
        {
            WorkingDays = [.. workdays, DayOfWeek.Friday],
            Shifts =
            [
                new ShiftEntry("Früh", new TimeOnly(6, 0), new TimeOnly(14, 0)) { Breaks = [new BreakEntry(new TimeOnly(9, 0), 15)] },
                new ShiftEntry("Spät", new TimeOnly(14, 0), new TimeOnly(22, 0))
                {
                    Days = [.. workdays.Select(d => new ShiftDayEntry(d)), new ShiftDayEntry(DayOfWeek.Friday, End: new TimeOnly(18, 0))],
                },
            ],
        };
        var calendar = definition.ToCalendar(TimeZoneInfo.Utc);
        var monday = new DateTimeOffset(2026, 12, 7, 0, 0, 0, TimeSpan.Zero); // Montag
        var week = new TimeInterval(monday, monday.AddDays(7));

        var shifts = calendar.GetShifts(week);
        Assert.Equal(10, shifts.Count); // 5 × Früh, 4 × Spät voll, 1 × Spät freitags
        var fridayLate = shifts.Single(s => s.ProductionDay.DayOfWeek == DayOfWeek.Friday && s.ShiftName == "Spät");
        Assert.Equal(TimeSpan.FromHours(4), fridayLate.Interval.Duration);
        var planned = IntervalSet.TotalDuration(calendar.GetPlannedIntervals(week));
        Assert.Equal(TimeSpan.FromHours(5 * 8 - 5 * 0.25 + 4 * 8 + 4), planned);
    }
}
