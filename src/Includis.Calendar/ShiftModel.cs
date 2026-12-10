namespace Includis.Calendar;

/// <summary>Pause innerhalb einer Schicht (lokale Uhrzeit).</summary>
public sealed record BreakDefinition(TimeOnly Start, TimeSpan Duration);

/// <summary>
/// Schicht mit lokaler Start- und Endzeit. Ist das Ende kleiner oder gleich dem Start,
/// endet die Schicht am Folgetag (z. B. Nacht 22:00–06:00).
/// </summary>
public sealed record ShiftDefinition(string Name, TimeOnly Start, TimeOnly End)
{
    public IReadOnlyList<BreakDefinition> Breaks { get; init; } = [];

    public TimeSpan Length => End > Start ? End - Start : TimeSpan.FromDays(1) - (Start - End);
}

/// <summary>
/// Schichtmodell: Beginn des Produktionstags, Schichten und Arbeitstage.
/// Kunden können eigene Modelle anlegen; <see cref="Standard"/> ist die Vorgabe.
/// </summary>
public sealed record ShiftModel(string Name, TimeOnly ProductionDayStart, IReadOnlyList<ShiftDefinition> Shifts)
{
    /// <summary>Wochentage (des Produktionstags), an denen gearbeitet wird.</summary>
    public IReadOnlySet<DayOfWeek> WorkingDays { get; init; } = new HashSet<DayOfWeek>(Enum.GetValues<DayOfWeek>());

    /// <summary>
    /// Standard-Schichtmodell: Produktionstag 06:00 bis 06:00 Uhr des Folgetags,
    /// Früh 06–14, Spät 14–22, Nacht 22–06. Pausen und Arbeitstage legt der Kunde fest.
    /// </summary>
    public static ShiftModel Standard { get; } = new(
        "Standard 3-Schicht",
        new TimeOnly(6, 0),
        [
            new ShiftDefinition("Schicht 1 (Früh)", new TimeOnly(6, 0), new TimeOnly(14, 0)),
            new ShiftDefinition("Schicht 2 (Spät)", new TimeOnly(14, 0), new TimeOnly(22, 0)),
            new ShiftDefinition("Schicht 3 (Nacht)", new TimeOnly(22, 0), new TimeOnly(6, 0)),
        ]);
}

/// <summary>
/// Ausnahme im Werkskalender für einen Produktionstag, z. B. Feiertag oder Betriebsruhe.
/// <c>ShiftName</c> = <c>null</c> betrifft den ganzen Tag.
/// </summary>
public sealed record CalendarException(DateOnly ProductionDay, string? ShiftName, bool IsOff);
