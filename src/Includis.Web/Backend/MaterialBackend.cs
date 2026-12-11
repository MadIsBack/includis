using Includis.Application;
using Includis.Contracts;
using Includis.Core.Domain;
using Includis.Core.Security;

namespace Includis.Web.Backend;

/// <summary>Materiallieferungen und Chargen für Oberfläche und Fremdsysteme (ERP, Übersetzer z. B. SAP → INCLUDIS).</summary>
public sealed class MaterialBackend(IncludisData data, MaterialService material, Caller caller) : IMaterialApi
{
    public async Task<DeliveryResult> RecordDeliveryAsync(DeliveryRequest request, CancellationToken ct = default)
    {
        var plantId = PlantId(request.Plant);
        await caller.RequireAsync(Activities.MaterialReceive, plantId);
        var input = new DeliveryInput(request.Supplier ?? string.Empty, [.. (request.Items ?? []).Select(i => new DeliveryLine(i.Material, i.Quantity)
        {
            MaterialName = i.MaterialName,
            Unit = i.Unit,
            SupplierLot = i.SupplierLot,
            Lot = i.Lot,
            Location = i.Location,
            Status = i.Status is { } s ? (LotStatus)(int)s : null,
            BestBefore = i.BestBefore,
        })])
        {
            ExternalId = request.ExternalId,
            DeliveryNote = request.DeliveryNote,
            ReceivedAt = request.ReceivedAt,
            Plant = request.Plant,
            Source = request.Source,
        };
        var (created, delivery, lots) = material.Record(input, await caller.UserIdAsync());
        return new DeliveryResult(created, Dto(delivery, lots));
    }

    public Task<IReadOnlyList<DeliveryDto>> DeliveriesAsync(DateTimeOffset? from = null, DateTimeOffset? to = null, CancellationToken ct = default)
    {
        IReadOnlyList<DeliveryDto> result = [.. data.Deliveries.All()
            .Where(d => (from is null || d.ReceivedAt >= from) && (to is null || d.ReceivedAt < to))
            .OrderByDescending(d => d.ReceivedAt)
            .Take(500)
            .Select(d => Dto(d, material.LotsOf(d.Id)))];
        return Task.FromResult(result);
    }

    public Task<IReadOnlyList<LotDto>> LotsAsync(string? materialNumber = null, LotState? status = null, CancellationToken ct = default)
    {
        IReadOnlyList<LotDto> result = [.. data.Lots.All()
            .Where(l => materialNumber is null || data.Materials.Get(l.MaterialId)?.Number == materialNumber)
            .Where(l => status is null || (int)l.Status == (int)status)
            .OrderByDescending(l => l.ReceivedAt)
            .Take(1000)
            .Select(Dto)];
        return Task.FromResult(result);
    }

    public async Task<LotDto> SetLotStatusAsync(string lot, LotStatusRequest request, CancellationToken ct = default)
    {
        var existing = data.Lots.All().FirstOrDefault(l => l.Number == lot) ?? throw new IncludisException($"Charge {lot} gibt es nicht.");
        await caller.RequireAsync(Activities.MaterialRelease, existing.PlantId);
        return Dto(material.SetStatus(lot, (LotStatus)(int)request.Status));
    }

    private Guid PlantId(string? code)
    {
        var plants = data.Plants.All();
        return (string.IsNullOrWhiteSpace(code)
            ? plants.Count == 1 ? plants[0] : null
            : plants.FirstOrDefault(p => string.Equals(p.Code, code.Trim(), StringComparison.OrdinalIgnoreCase)))?.Id
            ?? throw new IncludisException(string.IsNullOrWhiteSpace(code) ? "Bitte das Werk angeben." : $"Werk {code} gibt es nicht.");
    }

    private DeliveryDto Dto(MaterialDelivery d, IReadOnlyList<MaterialLot> lots) =>
        new(d.Id, d.Supplier, d.DeliveryNote, d.ExternalId, d.Source, d.ReceivedAt, [.. lots.Select(Dto)]);

    private LotDto Dto(MaterialLot l)
    {
        var m = data.Materials.Get(l.MaterialId);
        return new LotDto(l.Id, l.Number, m?.Number ?? "?", m?.Name ?? "?", l.SupplierLot, l.Quantity, m?.Unit ?? string.Empty,
            (LotState)(int)l.Status, l.Location, l.ReceivedAt, l.BestBefore);
    }
}
