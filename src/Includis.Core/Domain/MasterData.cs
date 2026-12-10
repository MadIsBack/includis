namespace Includis.Core.Domain;

/// <summary>Werk. Jede Installation kann mehrere Werke enthalten; Daten und Rechte hängen am Werk.</summary>
public sealed record Plant(Guid Id, string Code, string Name, string TimeZoneId);

/// <summary>Maschine mit ihren Erfassungs- und Toleranzeinstellungen.</summary>
public sealed record Machine(
    Guid Id,
    Guid PlantId,
    string Number,
    string Name)
{
    /// <summary>Stillstände kürzer als diese Schwelle gelten als Kurzstillstand und verlangen keinen Grund.</summary>
    public TimeSpan ShortStopThreshold { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>Taktzeittoleranz nach unten in Prozent vom Soll-Takt.</summary>
    public double CycleToleranceMinusPercent { get; init; } = 10;

    /// <summary>Taktzeittoleranz nach oben in Prozent vom Soll-Takt.</summary>
    public double CycleTolerancePlusPercent { get; init; } = 10;
}

/// <summary>Werkzeug. Der Multiplikator (Kavität) gibt die Teile je Produktionszyklus an.</summary>
public sealed record Tool(Guid Id, Guid PlantId, string Number, string Name, int Multiplier)
{
    /// <summary>Geplante Standmenge in Hüben; <c>null</c>, wenn keine Standzeit überwacht wird.</summary>
    public long? ToolLifeStrokes { get; init; }
}

/// <summary>Artikel mit seinem Soll-Takt je Hub.</summary>
public sealed record Article(Guid Id, Guid PlantId, string Number, string Name, TimeSpan? TargetCycle);

/// <summary>Einordnung eines Stillstandsgrundes für die Verfügbarkeit.</summary>
public enum DowntimeStatus
{
    /// <summary>Geht negativ in die Verfügbarkeit ein.</summary>
    Unplanned,

    /// <summary>Geplant: wird aus der Soll-Laufzeit herausgerechnet.</summary>
    Planned,
}

/// <summary>
/// Stillstandsgrund. Der Status gilt pauschal für alle Maschinen.
/// </summary>
public sealed record DowntimeReason(Guid Id, string Code, string Name, DowntimeStatus Status)
{
    /// <summary>Kennung „Auftragsmangel“: geht in die Auslastung ein.</summary>
    public bool IsOrderShortage { get; init; }

    /// <summary>Standardgrund für ungebuchte Stillstände (wenn per Einstellung aktiv).</summary>
    public bool IsUnbookedDefault { get; init; }
}
