namespace Includis.Core.Domain;

/// <summary>Material (Granulat, Masterbatch, Regranulat, Einlegeteil …) mit Mengeneinheit.</summary>
public sealed record Material(Guid Id, string Number, string Name, string Unit) : IEntity
{
    public string? Category { get; init; }
}

/// <summary>Prüfstatus einer Charge.</summary>
public enum LotStatus
{
    Blocked,
    Released,
    Consumed,
}

/// <summary>Materiallieferung. <see cref="ExternalId"/> ist die Kennung im liefernden System (ERP), für doppelte Meldungen.</summary>
public sealed record MaterialDelivery(Guid Id, Guid PlantId, string Supplier, DateTimeOffset ReceivedAt) : IEntity
{
    public string? DeliveryNote { get; init; }

    public string? ExternalId { get; init; }

    public string? Source { get; init; }

    public Guid? UserId { get; init; }
}

/// <summary>Charge: interne Nummer, dazu die Charge des Lieferanten.</summary>
public sealed record MaterialLot(Guid Id, string Number, Guid MaterialId, Guid PlantId, decimal Quantity, DateTimeOffset ReceivedAt) : IEntity
{
    public Guid? DeliveryId { get; init; }

    public string? SupplierLot { get; init; }

    public LotStatus Status { get; init; } = LotStatus.Blocked;

    public string? Location { get; init; }

    public DateOnly? BestBefore { get; init; }
}

/// <summary>Art einer Zuführstelle.</summary>
public enum FeedPointKind
{
    Silo,
    Dryer,
    Hopper,
    Doser,
}

/// <summary>Bestandteil des Materials im Teil.</summary>
public enum MaterialComponent
{
    Virgin,
    Masterbatch,
    Regrind,
    Additive,
    Insert,
}

/// <summary>
/// Zuführstelle: Silo, Trockner, Trichter oder Dosiergerät. <see cref="FeedsId"/> = nächste Stelle in Richtung
/// Maschine (Silo → Trockner → Trichter); am Ende steht <see cref="MachineId"/>.
/// </summary>
public sealed record FeedPoint(Guid Id, Guid PlantId, string Name, FeedPointKind Kind) : IEntity
{
    public Guid? FeedsId { get; init; }

    public Guid? MachineId { get; init; }

    public MaterialComponent Component { get; init; } = MaterialComponent.Virgin;

    /// <summary>Mindestzeit, bis Material von hier an der Maschine ankommt.</summary>
    public TimeSpan MinTransit { get; init; }

    /// <summary>
    /// Vermischung: so lange nach dem Befüllen mit einer neuen Charge kann die vorherige noch im Material sein
    /// (Silo: eher Tage, Trichter: eher Stunden). Rückverfolgung bewusst großzügig.
    /// </summary>
    public TimeSpan MixDuration { get; init; }
}

/// <summary>Befüllung: Charge zu einem Zeitpunkt in eine Zuführstelle gefüllt.</summary>
public sealed record LotFilling(Guid Id, Guid LotId, Guid FeedPointId, DateTimeOffset Timestamp, decimal Quantity) : IEntity
{
    public Guid? UserId { get; init; }
}

/// <summary>Charge in einem Materialstand: sicher enthalten oder möglicherweise (Vermischung im Silo).</summary>
public sealed record MaterialStateLot(Guid LotId, MaterialComponent Component, bool Certain);

/// <summary>
/// Materialstand eines Arbeitsplatzes von <see cref="ValidFrom"/> bis <see cref="ValidTo"/>: welche Chargen im Teil
/// sein können. Jeder Schuss verweist auf genau einen Materialstand.
/// </summary>
public sealed record MaterialState(Guid Id, Guid MachineId, DateTimeOffset ValidFrom) : IEntity
{
    public DateTimeOffset? ValidTo { get; init; }

    public IReadOnlyList<MaterialStateLot> Lots { get; init; } = [];
}

/// <summary>Schüsse eines Arbeitsplatzes, die in ein Gebinde gingen.</summary>
public sealed record ShotRange(Guid MachineId, long FirstShot, long LastShot);

/// <summary>Gebinde mit Fertigteilen und eindeutiger Nummer (z. B. GS1-SSCC).</summary>
public sealed record Container(Guid Id, string Number, Guid OrderId, Guid ArticleId, long Quantity, DateTimeOffset ClosedAt) : IEntity
{
    public IReadOnlyList<ShotRange> Shots { get; init; } = [];

    public Guid? UserId { get; init; }

    /// <summary>Arbeitsplatz, an dem das Gebinde gefüllt wurde.</summary>
    public Guid? MachineId { get; init; }

    /// <summary>Beginn der Füllung (Abschluss des vorherigen Gebindes bzw. Auftragsbeginn).</summary>
    public DateTimeOffset? OpenedAt { get; init; }
}
