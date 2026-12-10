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
    int Multiplier)
{
    public Guid? ToolId { get; init; }

    public OrderSource Source { get; init; } = OrderSource.Manual;

    public OrderStatus Status { get; init; } = OrderStatus.Created;
}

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
