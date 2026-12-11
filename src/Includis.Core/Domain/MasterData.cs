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

/// <summary>Werkzeug. Der Multiplikator (Kavität) gibt die Teile je Produktionszyklus an.</summary>
public sealed record Tool(Guid Id, Guid PlantId, string Number, string Name, int Multiplier) : IEntity
{
    /// <summary>Geplante Standmenge in Hüben; <c>null</c>, wenn keine Standzeit überwacht wird.</summary>
    public long? ToolLifeStrokes { get; init; }

    /// <summary>Warnung ab diesem Anteil der Standmenge (0,9 = 90 %).</summary>
    public double ToolLifeWarningShare { get; init; } = 0.9;

    /// <summary>Hübe seit dem letzten Werkzeugwechsel bzw. der letzten Instandsetzung.</summary>
    public long StrokesSinceReset { get; init; }
}

/// <summary>Artikel mit seinem Soll-Takt je Hub.</summary>
public sealed record Article(Guid Id, Guid PlantId, string Number, string Name, TimeSpan? TargetCycle) : IEntity;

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

    /// <summary>Gruppe für Auswertungen und Auswahl am Terminal, z. B. „Technik“, „Organisation“.</summary>
    public string? Category { get; init; }
}

/// <summary>Ausschussgrund.</summary>
public sealed record ScrapReason(Guid Id, string Code, string Name) : IScopedReason
{
    /// <summary>Nur an diesen Maschinen wählbar (leer und <see cref="GroupIds"/> leer = alle).</summary>
    public IReadOnlyList<Guid> MachineIds { get; init; } = [];

    /// <summary>Nur an Maschinen dieser Gruppen (inklusive Untergruppen) wählbar.</summary>
    public IReadOnlyList<Guid> GroupIds { get; init; } = [];
}
