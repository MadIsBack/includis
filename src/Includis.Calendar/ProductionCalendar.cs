using Includis.Core.Time;

namespace Includis.Calendar;

/// <summary>Konkrete Schicht an einem Produktionstag.</summary>
public sealed record ShiftInstance(
    DateOnly ProductionDay,
    string ShiftName,
    TimeInterval Interval,
    IReadOnlyList<TimeInterval> PlannedIntervals);

/// <summary>
/// Werkskalender: verbindet ein Schichtmodell mit Ausnahmen und der Zeitzone des Werks.
/// Liefert die Plankapazität als Liste von Zeitintervallen.
/// </summary>
public sealed class ProductionCalendar
{
    private readonly IReadOnlyList<CalendarException> _exceptions;

    public ProductionCalendar(ShiftModel model, TimeZoneInfo timeZone, IEnumerable<CalendarException>? exceptions = null)
    {
        Model = model;
        TimeZone = timeZone;
        _exceptions = exceptions?.ToList() ?? [];
    }

    public ShiftModel Model { get; }

    public TimeZoneInfo TimeZone { get; }

    /// <summary>Produktionstag eines Zeitpunkts (vor Beginn des Produktionstags zählt zum Vortag).</summary>
    public DateOnly GetProductionDay(DateTimeOffset instant)
    {
        var local = TimeZoneInfo.ConvertTime(instant, TimeZone).DateTime;
        var day = DateOnly.FromDateTime(local);
        return TimeOnly.FromDateTime(local) < Model.ProductionDayStart ? day.AddDays(-1) : day;
    }

    /// <summary>Alle Schichten, die den Zeitraum berühren, auf den Zeitraum zugeschnitten.</summary>
    public IReadOnlyList<ShiftInstance> GetShifts(TimeInterval period)
    {
        var result = new List<ShiftInstance>();
        var firstDay = GetProductionDay(period.Start).AddDays(-1);
        var lastDay = GetProductionDay(period.End);

        for (var day = firstDay; day <= lastDay; day = day.AddDays(1))
        {
            if (!Model.WorkingDays.Contains(day.DayOfWeek) || IsOff(day, null))
            {
                continue;
            }

            foreach (var shift in Model.Shifts)
            {
                if (IsOff(day, shift.Name) || shift.On(day.DayOfWeek) is not { } times)
                {
                    continue;
                }

                var startLocal = LocalStart(day, times.Start);
                var endLocal = startLocal + ShiftDefinition.LengthOf(times.Start, times.End);
                var shiftInterval = new TimeInterval(ToOffset(startLocal), ToOffset(endLocal));
                var clipped = shiftInterval.Intersect(period);
                if (clipped is not { } visible)
                {
                    continue;
                }

                var breaks = shift.Breaks.Select(b =>
                {
                    var breakStart = startLocal.Date + b.Start.ToTimeSpan();
                    if (breakStart < startLocal)
                    {
                        breakStart = breakStart.AddDays(1);
                    }

                    return new TimeInterval(ToOffset(breakStart), ToOffset(breakStart + b.Duration));
                });

                var planned = IntervalSet.Subtract([visible], breaks);
                result.Add(new ShiftInstance(day, shift.Name, visible, planned));
            }
        }

        return result;
    }

    /// <summary>Plankapazität im Zeitraum: Schichtzeiten abzüglich Pausen und Ausnahmen.</summary>
    public IReadOnlyList<TimeInterval> GetPlannedIntervals(TimeInterval period) =>
        IntervalSet.Normalize(GetShifts(period).SelectMany(s => s.PlannedIntervals));

    private bool IsOff(DateOnly day, string? shiftName) =>
        _exceptions.Any(e => e.ProductionDay == day && e.IsOff && e.ShiftName == shiftName);

    private DateTime LocalStart(DateOnly productionDay, TimeOnly shiftStart)
    {
        // Schichten, die vor dem Beginn des Produktionstags starten, liegen kalendarisch am Folgetag.
        var date = shiftStart < Model.ProductionDayStart ? productionDay.AddDays(1) : productionDay;
        return date.ToDateTime(shiftStart, DateTimeKind.Unspecified);
    }

    private DateTimeOffset ToOffset(DateTime local)
    {
        // In der Umstellungsstunde im Frühjahr gibt es die lokale Zeit nicht: auf die nächste gültige Zeit schieben.
        while (TimeZone.IsInvalidTime(local))
        {
            local = local.AddMinutes(30);
        }

        return new DateTimeOffset(local, TimeZone.GetUtcOffset(local));
    }
}
