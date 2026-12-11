namespace Includis.Core.Domain;

/// <summary>
/// Maschinengruppe. Gruppen sind frei zusammenstellbar (eine Maschine kann in mehreren Gruppen sein)
/// und bilden über <see cref="ParentId"/> eine Hierarchie, z. B. Werk 1 → Halle 2 → Pressen.
/// </summary>
public sealed record MachineGroup(Guid Id, Guid PlantId, string Name) : IEntity
{
    /// <summary>Übergeordnete Gruppe; <c>null</c> = oberste Ebene.</summary>
    public Guid? ParentId { get; init; }

    /// <summary>Direkt zugeordnete Maschinen (ohne die der Untergruppen).</summary>
    public IReadOnlyList<Guid> MachineIds { get; init; } = [];

    /// <summary>Reihenfolge unter Geschwistern.</summary>
    public int SortOrder { get; init; }
}

/// <summary>Prozessvorgabe für einen Messkanal, z. B. Temperatur 180–225 °C.</summary>
public sealed record ProcessLimit(string Channel, double? Min, double? Max)
{
    /// <summary>Sollwert (nur Anzeige).</summary>
    public double? Target { get; init; }
}

/// <summary>
/// Fertigungsdaten für eine Kombination aus Artikel, Werkzeug und Maschine (oder Maschinengruppe).
/// Leere Felder bedeuten „gilt für alle“. Es gewinnt je Wert die spezifischste passende Vorgabe:
/// Artikel vor Werkzeug vor Maschine vor Gruppe. Ohne passende Vorgabe gelten Artikel-Soll-Takt,
/// Werkzeug-Multiplikator und die Grenzen des Messkanals.
/// </summary>
public sealed record ProductionSpec(Guid Id) : IEntity
{
    public Guid? ArticleId { get; init; }

    public Guid? ToolId { get; init; }

    public Guid? MachineId { get; init; }

    public Guid? GroupId { get; init; }

    /// <summary>Soll-Takt je Hub (an Handarbeitsplätzen: Sollzeit je Stück).</summary>
    public TimeSpan? TargetCycle { get; init; }

    /// <summary>Kavität bzw. Teile je Hub.</summary>
    public int? Multiplier { get; init; }

    /// <summary>Geplante Rüstzeit in Minuten.</summary>
    public int? SetupMinutes { get; init; }

    /// <summary>Prozessvorgaben je Messkanal für diese Kombination.</summary>
    public IReadOnlyList<ProcessLimit> ProcessLimits { get; init; } = [];

    public string? Note { get; init; }
}

/// <summary>Mengenmeldung, vor allem an Handarbeitsplätzen (dort gibt es keine Hubzählung).</summary>
public sealed record ProductionBooking(
    Guid Id,
    Guid OrderId,
    Guid MachineId,
    DateTimeOffset Timestamp,
    long Quantity,
    Guid? UserId) : IEntity;
