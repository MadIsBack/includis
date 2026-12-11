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
