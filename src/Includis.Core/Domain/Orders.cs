namespace Includis.Core.Domain;

/// <summary>Zustände eines Fertigungsauftrags an der Maschine.</summary>
public enum OrderStatus
{
    Created,
    Setup,
    Production,
    Interrupted,
    Finished,
}

/// <summary>Herkunft eines Auftrags.</summary>
public enum OrderSource
{
    Manual,
    Erp,
}

/// <summary>Fertigungsauftrag (Arbeitsgang) für eine Maschine.</summary>
public sealed record ProductionOrder(
    Guid Id,
    Guid PlantId,
    string Number,
    Guid ArticleId,
    Guid MachineId,
    long TargetQuantity,
    TimeSpan TargetCycle,
    int Multiplier) : IEntity
{
    public Guid? ToolId { get; init; }

    public OrderSource Source { get; init; } = OrderSource.Manual;

    public OrderStatus Status { get; init; } = OrderStatus.Created;

    /// <summary>Arbeitsgang bzw. Position aus dem ERP.</summary>
    public string? Operation { get; init; }

    public DateTimeOffset? DueDate { get; init; }

    /// <summary>Gemeldete Gutmenge (manuell oder aus dem ERP).</summary>
    public long? ReportedGood { get; init; }

    /// <summary>In die Produktion übernommene Anfahrteile.</summary>
    public long TransferredSetupParts { get; init; }

    /// <summary>Position in der Reihenfolge der Maschine (Plantafel); kleiner = früher.</summary>
    public int? Sequence { get; init; }

    /// <summary>Geplante Rüstzeit in Minuten für die Plantafel.</summary>
    public int PlannedSetupMinutes { get; init; }
}

/// <summary>Statuswechsel eines Auftrags am Terminal (Rüsten, Starten, Unterbrechen, Beenden).</summary>
public sealed record OrderEvent(
    Guid Id,
    Guid OrderId,
    Guid MachineId,
    DateTimeOffset Timestamp,
    OrderStatus Status,
    Guid? UserId,
    Guid? ReasonId) : IEntity;

/// <summary>Gebuchte Ausschussmenge.</summary>
public sealed record ScrapBooking(
    Guid Id,
    Guid OrderId,
    Guid MachineId,
    DateTimeOffset Timestamp,
    long Quantity,
    Guid? ReasonId,
    Guid? UserId) : IEntity;

/// <summary>Stillstandsgrund, den ein Werker einem erkannten Stillstand zugeordnet hat.</summary>
public sealed record DowntimeAssignment(
    Guid Id,
    Guid MachineId,
    DateTimeOffset Start,
    DateTimeOffset End,
    Guid ReasonId,
    Guid? UserId) : IEntity;

/// <summary>
/// Erlaubte Statuswechsel am Werkstatt-Terminal: Rüsten, Starten, Unterbrechen, Beenden.
/// </summary>
public static class OrderTransitions
{
    public static bool IsAllowed(OrderStatus from, OrderStatus to) => (from, to) switch
    {
        (OrderStatus.Created, OrderStatus.Setup) => true,
        (OrderStatus.Created, OrderStatus.Production) => true,
        (OrderStatus.Setup, OrderStatus.Production) => true,
        (OrderStatus.Setup, OrderStatus.Interrupted) => true,
        (OrderStatus.Production, OrderStatus.Interrupted) => true,
        (OrderStatus.Interrupted, OrderStatus.Setup) => true,
        (OrderStatus.Interrupted, OrderStatus.Production) => true,
        (OrderStatus.Setup, OrderStatus.Finished) => true,
        (OrderStatus.Production, OrderStatus.Finished) => true,
        (OrderStatus.Interrupted, OrderStatus.Finished) => true,
        _ => false,
    };
}
