namespace Includis.Contracts;

/// <summary>Prüfstatus einer Charge (wie im Backend).</summary>
public enum LotState
{
    Blocked,
    Released,
    Consumed,
}

/// <summary>
/// Materiallieferung melden: per Hand in der Oberfläche oder von außen (ERP, Lagerverwaltung, Übersetzer z. B. SAP → INCLUDIS).
/// <para>
/// <see cref="ExternalId"/>: Kennung im liefernden System. Wird dieselbe Kennung noch einmal gemeldet, legt INCLUDIS nichts
/// doppelt an und antwortet mit der vorhandenen Lieferung (<see cref="DeliveryResult.Created"/> = false). So dürfen Fremdsysteme
/// bei Netzfehlern einfach wiederholen.
/// </para>
/// </summary>
public sealed record DeliveryRequest(string Supplier, IReadOnlyList<DeliveryItem> Items)
{
    public string? ExternalId { get; init; }

    public string? DeliveryNote { get; init; }

    public DateTimeOffset? ReceivedAt { get; init; }

    /// <summary>Werk (Kürzel); leer = einziges Werk.</summary>
    public string? Plant { get; init; }

    /// <summary>Name des meldenden Systems, z. B. „SAP“; nur zur Anzeige.</summary>
    public string? Source { get; init; }
}

/// <summary>
/// Position einer Lieferung = eine Charge. <see cref="Material"/> ist die Materialnummer; ist sie unbekannt und
/// <see cref="MaterialName"/> gesetzt, legt INCLUDIS das Material an. <see cref="Lot"/> leer = INCLUDIS vergibt die Nummer.
/// </summary>
public sealed record DeliveryItem(string Material, decimal Quantity)
{
    public string? MaterialName { get; init; }

    public string? Unit { get; init; }

    public string? SupplierLot { get; init; }

    public string? Lot { get; init; }

    public string? Location { get; init; }

    public LotState? Status { get; init; }

    public DateOnly? BestBefore { get; init; }
}

public sealed record LotDto(
    Guid Id,
    string Number,
    string Material,
    string MaterialName,
    string? SupplierLot,
    decimal Quantity,
    string Unit,
    LotState Status,
    string? Location,
    DateTimeOffset ReceivedAt,
    DateOnly? BestBefore);

public sealed record DeliveryDto(
    Guid Id,
    string Supplier,
    string? DeliveryNote,
    string? ExternalId,
    string? Source,
    DateTimeOffset ReceivedAt,
    IReadOnlyList<LotDto> Lots);

/// <summary>Antwort auf eine Meldung: <see cref="Created"/> = false bei bereits bekannter <c>ExternalId</c>.</summary>
public sealed record DeliveryResult(bool Created, DeliveryDto Delivery);

/// <summary>Prüfstatus einer Charge ändern (z. B. nach Wareneingangsprüfung freigeben).</summary>
public sealed record LotStatusRequest(LotState Status);

/// <summary>Material und Lieferungen.</summary>
public interface IMaterialApi
{
    Task<DeliveryResult> RecordDeliveryAsync(DeliveryRequest request, CancellationToken ct = default);

    Task<IReadOnlyList<DeliveryDto>> DeliveriesAsync(DateTimeOffset? from = null, DateTimeOffset? to = null, CancellationToken ct = default);

    Task<IReadOnlyList<LotDto>> LotsAsync(string? material = null, LotState? status = null, CancellationToken ct = default);

    Task<LotDto> SetLotStatusAsync(string lot, LotStatusRequest request, CancellationToken ct = default);
}
