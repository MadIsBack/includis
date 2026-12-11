using Includis.Core.Domain;

namespace Includis.Calendar;

/// <summary>Pause in einer gespeicherten Schichtdefinition.</summary>
public sealed record BreakEntry(TimeOnly Start, int Minutes);

/// <summary>
/// Schicht an einem Wochentag: läuft an diesem Tag, optional mit abweichenden Zeiten
/// (z. B. Spätschicht freitags nur bis 18:00).
/// </summary>
public sealed record ShiftDayEntry(DayOfWeek Day, TimeOnly? Start = null, TimeOnly? End = null);

/// <summary>Schicht in einer gespeicherten Kalenderdefinition.</summary>
public sealed record ShiftEntry(string Name, TimeOnly Start, TimeOnly End)
{
    public List<BreakEntry> Breaks { get; init; } = [];

    /// <summary>Wochentage, an denen die Schicht läuft; leer = an allen Arbeitstagen mit den Standardzeiten.</summary>
    public List<ShiftDayEntry> Days { get; init; } = [];
}

/// <summary>
/// Vom Anwender gepflegter Werkskalender (speicherbar). Gilt für ein Werk;
/// Maschinen können einen eigenen Kalender zugewiesen bekommen.
/// </summary>
public sealed record CalendarDefinition(Guid Id, Guid PlantId, string Name) : IEntity
{
    public TimeOnly ProductionDayStart { get; init; } = new(6, 0);

    public List<ShiftEntry> Shifts { get; init; } = [];

    public List<DayOfWeek> WorkingDays { get; init; } = [.. Enum.GetValues<DayOfWeek>()];

    public List<CalendarException> Exceptions { get; init; } = [];

    /// <summary>Standardkalender eines Werks: Produktionstag 06:00–06:00, drei Schichten.</summary>
    public static CalendarDefinition Standard(Guid id, Guid plantId) => new(id, plantId, ShiftModel.Standard.Name)
    {
        ProductionDayStart = ShiftModel.Standard.ProductionDayStart,
        Shifts = [.. ShiftModel.Standard.Shifts.Select(s => new ShiftEntry(s.Name, s.Start, s.End))],
    };

    public ShiftModel ToShiftModel() => new(
        Name,
        ProductionDayStart,
        [.. Shifts.Select(s => new ShiftDefinition(s.Name, s.Start, s.End)
        {
            Breaks = [.. s.Breaks.Select(b => new BreakDefinition(b.Start, TimeSpan.FromMinutes(b.Minutes)))],
            Days = s.Days.Count == 0 ? null : s.Days.ToDictionary(d => d.Day, d => (d.Start ?? s.Start, d.End ?? s.End)),
        })])
    {
        WorkingDays = new HashSet<DayOfWeek>(WorkingDays),
    };

    public ProductionCalendar ToCalendar(TimeZoneInfo timeZone) => new(ToShiftModel(), timeZone, Exceptions);
}
