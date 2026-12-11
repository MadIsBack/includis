namespace Includis.Core.Domain;

/// <summary>Alles, was über eine Id gespeichert wird.</summary>
public interface IEntity
{
    Guid Id { get; }
}

/// <summary>Werk. Jede Installation kann mehrere Werke enthalten; Daten und Rechte hängen am Werk.</summary>
public sealed record Plant(Guid Id, string Code, string Name, string TimeZoneId) : IEntity;

/// <summary>Art des Arbeitsplatzes.</summary>
public enum WorkplaceKind
{
    /// <summary>Maschine mit Signalen (läuft, Takt, Stückzahl).</summary>
    Machine,

    /// <summary>
    /// Handarbeitsplatz ohne Maschinensignale: Laufzeit = Zeit in Produktion, Mengen per Meldung.
    /// Ein Auftrag kann auf mehreren Handarbeitsplätzen zugleich gefertigt werden.
    /// </summary>
    Manual,
}

/// <summary>Maschine oder Handarbeitsplatz mit Erfassungs- und Toleranzeinstellungen.</summary>
public sealed record Machine(
    Guid Id,
    Guid PlantId,
    string Number,
    string Name) : IEntity
{
    /// <summary>Maschine oder Handarbeitsplatz.</summary>
    public WorkplaceKind Kind { get; init; } = WorkplaceKind.Machine;

    /// <summary>Eigener Kalender; <c>null</c> = Kalender des Werks.</summary>
    public Guid? CalendarId { get; init; }

    /// <summary>Adresse der Datenquelle, z. B. „modbus://10.0.0.5:502?unit=1“.</summary>
    public string? SignalSource { get; init; }

    /// <summary>Stillstände kürzer als diese Schwelle gelten als Kurzstillstand und verlangen keinen Grund.</summary>
    public TimeSpan ShortStopThreshold { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>Taktzeittoleranz nach unten in Prozent vom Soll-Takt.</summary>
    public double CycleToleranceMinusPercent { get; init; } = 10;

    /// <summary>Taktzeittoleranz nach oben in Prozent vom Soll-Takt.</summary>
    public double CycleTolerancePlusPercent { get; init; } = 10;
}

/// <summary>
/// Werkzeug. <see cref="Multiplier"/> = aktuell laufende Kavitäten (Teile je Hub), <see cref="MaxMultiplier"/> = physikalisch
/// mögliche. Liefert ein Werkzeug verschiedene Artikel (z. B. links/rechts), stehen die Kavitäten je Artikel in <see cref="Cavities"/>.
/// </summary>
public sealed record Tool(Guid Id, Guid PlantId, string Number, string Name, int Multiplier) : IEntity
{
    /// <summary>Physikalisch mögliche Kavitäten; <c>null</c> = wie <see cref="Multiplier"/>.</summary>
    public int? MaxMultiplier { get; init; }

    /// <summary>Auf wie vielen Maschinen das Werkzeug gleichzeitig laufen darf (normal 1).</summary>
    public int MaxParallelUse { get; init; } = 1;

    /// <summary>Kavitäten je Artikel bei Werkzeugen mit mehreren Artikeln; leer = alle Kavitäten für einen Artikel.</summary>
    public IReadOnlyList<ToolCavity> Cavities { get; init; } = [];

    public int MaxCavities => MaxMultiplier ?? Multiplier;

    /// <summary>Höchstzahl Kavitäten für einen Artikel.</summary>
    public int MaxFor(Guid articleId) =>
        Cavities.Count == 0 ? MaxCavities : Cavities.Where(c => c.ArticleId == articleId).Sum(c => c.MaxCavities);

    /// <summary>Aktuelle Kavitäten für einen Artikel.</summary>
    public int ActiveFor(Guid articleId) =>
        Cavities.Count == 0 ? Multiplier : Cavities.Where(c => c.ArticleId == articleId).Sum(c => c.ActiveCavities);

    /// <summary>Geplante Standmenge in Hüben; <c>null</c>, wenn keine Standzeit überwacht wird.</summary>
    public long? ToolLifeStrokes { get; init; }

    /// <summary>Warnung ab diesem Anteil der Standmenge (0,9 = 90 %).</summary>
    public double ToolLifeWarningShare { get; init; } = 0.9;

    /// <summary>Hübe seit dem letzten Werkzeugwechsel bzw. der letzten Instandsetzung.</summary>
    public long StrokesSinceReset { get; init; }
}

/// <summary>Zurücksetzen der Standmenge eines Werkzeugs (z. B. nach Reparatur oder Überholung) mit Grund.</summary>
public sealed record ToolReset(Guid Id, Guid ToolId, DateTimeOffset Timestamp, long StrokesBefore, string Reason) : IEntity
{
    public Guid? UserId { get; init; }
}

/// <summary>Kavitäten eines Werkzeugs für einen Artikel: möglich und aktuell laufend (aktuell ≤ möglich).</summary>
public sealed record ToolCavity(Guid ArticleId, int MaxCavities, int ActiveCavities);

/// <summary>Material einer Stückliste: Menge je Teil oder für den ganzen Auftrag.</summary>
public sealed record MaterialLine(Guid MaterialId, decimal Quantity, bool PerPart);

/// <summary>
/// Arbeitsgang im Arbeitsplan eines Artikels (Mehrstufigkeit: AG 10, AG 20 …). <see cref="StartAfterPercent"/>: wie viel vom
/// vorherigen Arbeitsgang fertig (gut) sein muss, bevor dieser beginnen darf (0–100 %). <see cref="TakeGoodFromPrevious"/>:
/// Sollmenge = Gutmenge des vorherigen Arbeitsgangs.
/// </summary>
public sealed record ArticleOperation(string Operation, Guid? MachineId, int StartAfterPercent, bool TakeGoodFromPrevious)
{
    public string? Name { get; init; }
}

/// <summary>Artikel mit seinem Soll-Takt je Hub, der Material-Vorlage und dem Arbeitsplan für neue Aufträge.</summary>
public sealed record Article(Guid Id, Guid PlantId, string Number, string Name, TimeSpan? TargetCycle) : IEntity
{
    public IReadOnlyList<MaterialLine> Materials { get; init; } = [];

    /// <summary>Arbeitsgänge in Reihenfolge; leer = einstufig.</summary>
    public IReadOnlyList<ArticleOperation> Operations { get; init; } = [];

    /// <summary>Fertigteile kommen in Gebinde mit eigener Nummer und Etikett.</summary>
    public bool UsesContainers { get; init; }

    /// <summary>Standardmenge je Gebinde.</summary>
    public long? ContainerQuantity { get; init; }
}

/// <summary>Einordnung eines Stillstandsgrundes für die Verfügbarkeit.</summary>
public enum DowntimeStatus
{
    /// <summary>Geht negativ in die Verfügbarkeit ein.</summary>
    Unplanned,

    /// <summary>Geplant: wird aus der Soll-Laufzeit herausgerechnet.</summary>
    Planned,
}

/// <summary>Gründe, die nur für bestimmte Maschinen oder Gruppen gelten. Beide Listen leer = alle Maschinen.</summary>
public interface IScopedReason : IEntity
{
    IReadOnlyList<Guid> MachineIds { get; }

    IReadOnlyList<Guid> GroupIds { get; }
}

/// <summary>
/// Stillstandsgrund. Der Status (geplant/ungeplant) gilt pauschal für alle Maschinen; zur Auswahl
/// steht der Grund an den Maschinen und Gruppen, denen er zugeordnet ist.
/// </summary>
public sealed record DowntimeReason(Guid Id, string Code, string Name, DowntimeStatus Status) : IScopedReason
{
    /// <summary>Nur an diesen Maschinen wählbar (leer und <see cref="GroupIds"/> leer = alle).</summary>
    public IReadOnlyList<Guid> MachineIds { get; init; } = [];

    /// <summary>Nur an Maschinen dieser Gruppen (inklusive Untergruppen) wählbar.</summary>
    public IReadOnlyList<Guid> GroupIds { get; init; } = [];

    /// <summary>Kennung „Auftragsmangel“: geht in die Auslastung ein.</summary>
    public bool IsOrderShortage { get; init; }

    /// <summary>Standardgrund für ungebuchte Stillstände (wenn per Einstellung aktiv).</summary>
    public bool IsUnbookedDefault { get; init; }

    /// <summary>Grund für den Auftragsstatus „Rüsten“: Rüstzeit wird automatisch mit diesem Grund gebucht.</summary>
    public bool IsSetup { get; init; }

    /// <summary>
    /// Betriebsart, für die der Grund gilt (Rüsten Farbwechsel, Rüsten Werkzeugwechsel, Abrüsten, Optimieren, Mustern).
    /// Stillstände in dieser Betriebsart werden automatisch mit dem gewählten Grund gebucht.
    /// </summary>
    public MachinePhase? Phase { get; init; }

    /// <summary>Betriebsart des Grundes; ältere Rüstgründe (<see cref="IsSetup"/>) zählen als Rüsten.</summary>
    public MachinePhase? EffectivePhase => Phase ?? (IsSetup ? MachinePhase.Setup : null);

    /// <summary>Gruppe für Auswertungen und Auswahl am Terminal, z. B. „Technik“, „Organisation“.</summary>
    public string? Category { get; init; }
}

/// <summary>Betriebsarten neben der normalen Produktion; Teile und Zeiten werden je Betriebsart getrennt ausgewertet.</summary>
public enum MachinePhase
{
    /// <summary>Rüsten vor oder zwischen Aufträgen (Grund wählbar, z. B. Farbwechsel, Werkzeugwechsel).</summary>
    Setup,

    /// <summary>Abrüsten eines fertig produzierten Auftrags.</summary>
    Teardown,

    /// <summary>Optimieren der Maschine während der Fertigung.</summary>
    Optimization,

    /// <summary>Mustern: Teile werden bemustert, mit oder ohne Auftrag.</summary>
    Sampling,
}

/// <summary>Ausschussgrund.</summary>
public sealed record ScrapReason(Guid Id, string Code, string Name) : IScopedReason
{
    /// <summary>Nur an diesen Maschinen wählbar (leer und <see cref="GroupIds"/> leer = alle).</summary>
    public IReadOnlyList<Guid> MachineIds { get; init; } = [];

    /// <summary>Nur an Maschinen dieser Gruppen (inklusive Untergruppen) wählbar.</summary>
    public IReadOnlyList<Guid> GroupIds { get; init; } = [];
}
