namespace Includis.Core.Domain;

/// <summary>Zustände eines Fertigungsauftrags an der Maschine.</summary>
public enum OrderStatus
{
    Created,
    Setup,
    Production,
    Interrupted,
    Finished,

    /// <summary>Abrüsten nach dem Produzieren; mit „Beenden“ ist der Auftrag von der Maschine.</summary>
    Teardown,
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

    /// <summary>
    /// Fertigungsverbund aus der Planung: Aufträge mit gleichem Verbund an derselben Maschine laufen zusammen aus einem
    /// Rüstzustand (z. B. linkes und rechtes Teil aus einem Werkzeug). Rüsten, Starten und Unterbrechen gelten für alle.
    /// </summary>
    public string? RunGroup { get; init; }

    /// <summary>Weitere Werkzeuge, die zusammen mit <see cref="ToolId"/> für diesen Auftrag laufen (ein Artikel aus mehreren Werkzeugen).</summary>
    public IReadOnlyList<Guid> ExtraToolIds { get; init; } = [];

    /// <summary>Alle Werkzeuge des Auftrags.</summary>
    public IReadOnlyList<Guid> AllToolIds => ToolId is { } t ? [t, .. ExtraToolIds.Where(x => x != t)] : ExtraToolIds;

    /// <summary>Materialien des Auftrags (aus der Vorlage des Artikels oder dem ERP).</summary>
    public IReadOnlyList<MaterialLine> Materials { get; init; } = [];
}

/// <summary>Was je Hub für einen Auftrag herausfällt: aus welchem Werkzeug mit wie vielen Kavitäten.</summary>
public sealed record SetupOutput(Guid OrderId, Guid? ToolId, int Cavities);

/// <summary>
/// Rüstzustand einer Maschine von <see cref="ValidFrom"/> bis <see cref="ValidTo"/>: montierte Werkzeuge und je Auftrag die
/// Kavitäten. Jede Änderung (Kavität defekt, Werkzeug dazu, Auftrag fertig) beendet den Zustand und beginnt einen neuen.
/// Fälle: ein Werkzeug/ein Artikel, ein Werkzeug/mehrere Artikel (parallele Aufträge), mehrere Werkzeuge/mehrere Aufträge,
/// mehrere Werkzeuge/ein Artikel.
/// </summary>
public sealed record MachineSetup(Guid Id, Guid MachineId, DateTimeOffset ValidFrom) : IEntity
{
    public DateTimeOffset? ValidTo { get; init; }

    public IReadOnlyList<Guid> ToolIds { get; init; } = [];

    public IReadOnlyList<SetupOutput> Outputs { get; init; } = [];

    public Guid? UserId { get; init; }

    /// <summary>Teile je Hub für einen Auftrag (Summe über seine Werkzeuge).</summary>
    public int CavitiesFor(Guid orderId) => Outputs.Where(o => o.OrderId == orderId).Sum(o => o.Cavities);

    public int TotalCavities => Outputs.Sum(o => o.Cavities);

    public bool Covers(DateTimeOffset t) => ValidFrom <= t && (ValidTo is null || t < ValidTo);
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
        (OrderStatus.Setup, OrderStatus.Teardown) => true,
        (OrderStatus.Production, OrderStatus.Teardown) => true,
        (OrderStatus.Interrupted, OrderStatus.Teardown) => true,
        (OrderStatus.Teardown, OrderStatus.Finished) => true,
        _ => false,
    };
}

/// <summary>Betriebsart über dem Auftragsstatus: Optimieren (während der Fertigung) oder Mustern (mit oder ohne Auftrag).</summary>
public enum MachineModeKind
{
    Optimization,
    Sampling,
}

/// <summary>
/// Zeitraum einer Betriebsart an einer Maschine. Stillstände darin werden automatisch mit dem Grund der Betriebsart
/// gebucht; Teile und Zeiten werden getrennt ausgewertet.
/// </summary>
public sealed record MachineMode(Guid Id, Guid MachineId, MachineModeKind Kind, DateTimeOffset From) : IEntity
{
    public DateTimeOffset? To { get; init; }

    /// <summary>Auftrag (beim Optimieren der laufende Auftrag, beim Mustern optional).</summary>
    public Guid? OrderId { get; init; }

    public Guid? ReasonId { get; init; }

    /// <summary>Teile je Hub beim Mustern ohne Rüstzustand; sonst aus dem Rüstzustand.</summary>
    public int? Cavities { get; init; }

    public Guid? UserId { get; init; }

    public string? Note { get; init; }

    public MachinePhase Phase => Kind == MachineModeKind.Optimization ? MachinePhase.Optimization : MachinePhase.Sampling;
}
