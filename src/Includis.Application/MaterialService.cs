using Includis.Core.Domain;

namespace Includis.Application;

/// <summary>Eingangsdaten einer Lieferposition (unabhängig von der API).</summary>
public sealed record DeliveryLine(string Material, decimal Quantity)
{
    public string? MaterialName { get; init; }

    public string? Unit { get; init; }

    public string? SupplierLot { get; init; }

    public string? Lot { get; init; }

    public string? Location { get; init; }

    public LotStatus? Status { get; init; }

    public DateOnly? BestBefore { get; init; }
}

/// <summary>Eingangsdaten einer Lieferung.</summary>
public sealed record DeliveryInput(string Supplier, IReadOnlyList<DeliveryLine> Lines)
{
    public string? ExternalId { get; init; }

    public string? DeliveryNote { get; init; }

    public DateTimeOffset? ReceivedAt { get; init; }

    public string? Plant { get; init; }

    public string? Source { get; init; }
}

/// <summary>
/// Materiallieferungen und Chargen. Eine Lieferung legt je Position eine Charge an; die interne Chargennummer
/// vergibt INCLUDIS (CH-JJMMTT-0001), wenn keine mitkommt. Doppelte Meldungen mit derselben externen Kennung
/// legen nichts neu an.
/// </summary>
public sealed class MaterialService(IncludisData data, TimeProvider time)
{
    private readonly Lock gate = new();

    public (bool Created, MaterialDelivery Delivery, IReadOnlyList<MaterialLot> Lots) Record(DeliveryInput input, Guid? userId)
    {
        if (string.IsNullOrWhiteSpace(input.Supplier))
        {
            throw new IncludisException("Lieferant fehlt.");
        }

        if (input.Lines.Count == 0)
        {
            throw new IncludisException("Die Lieferung hat keine Positionen.");
        }

        var plant = ResolvePlant(input.Plant);
        lock (gate)
        {
            if (!string.IsNullOrWhiteSpace(input.ExternalId)
                && data.Deliveries.All().FirstOrDefault(d => d.PlantId == plant.Id && d.ExternalId == input.ExternalId.Trim()) is { } existing)
            {
                return (false, existing, LotsOf(existing.Id));
            }

            // Erst alles prüfen, dann speichern: eine fehlerhafte Position legt keine halbe Lieferung an.
            var materials = new List<Material>();
            var newMaterials = new List<Material>();
            foreach (var (line, i) in input.Lines.Select((l, i) => (l, i + 1)))
            {
                if (line.Quantity <= 0)
                {
                    throw new IncludisException($"Position {i}: Menge muss größer als 0 sein.");
                }

                var number = line.Material?.Trim() ?? string.Empty;
                if (number.Length == 0)
                {
                    throw new IncludisException($"Position {i}: Materialnummer fehlt.");
                }

                var material = data.Materials.All().FirstOrDefault(m => string.Equals(m.Number, number, StringComparison.OrdinalIgnoreCase))
                    ?? newMaterials.FirstOrDefault(m => string.Equals(m.Number, number, StringComparison.OrdinalIgnoreCase));
                if (material is null)
                {
                    if (string.IsNullOrWhiteSpace(line.MaterialName))
                    {
                        throw new IncludisException($"Position {i}: Material {number} ist unbekannt. Mit Materialname wird es angelegt.");
                    }

                    material = new Material(Guid.NewGuid(), number, line.MaterialName.Trim(), string.IsNullOrWhiteSpace(line.Unit) ? "kg" : line.Unit.Trim());
                    newMaterials.Add(material);
                }
                else if (!string.IsNullOrWhiteSpace(line.Unit) && !string.Equals(line.Unit.Trim(), material.Unit, StringComparison.OrdinalIgnoreCase))
                {
                    throw new IncludisException($"Position {i}: Material {number} wird in {material.Unit} geführt, gemeldet ist {line.Unit}.");
                }

                if (!string.IsNullOrWhiteSpace(line.Lot) && data.Lots.All().Any(l => l.PlantId == plant.Id && l.Number == line.Lot.Trim()))
                {
                    throw new IncludisException($"Position {i}: Charge {line.Lot} gibt es schon.");
                }

                materials.Add(material);
            }

            var receivedAt = input.ReceivedAt ?? time.GetUtcNow();
            var delivery = new MaterialDelivery(Guid.NewGuid(), plant.Id, input.Supplier.Trim(), receivedAt)
            {
                DeliveryNote = Blank(input.DeliveryNote),
                ExternalId = Blank(input.ExternalId),
                Source = Blank(input.Source),
                UserId = userId,
            };

            foreach (var m in newMaterials)
            {
                data.Materials.Save(m);
            }

            data.Deliveries.Save(delivery);
            var lots = new List<MaterialLot>();
            foreach (var (line, material) in input.Lines.Zip(materials))
            {
                var lot = new MaterialLot(Guid.NewGuid(), Blank(line.Lot) ?? NextLotNumber(plant.Id, receivedAt), material.Id, plant.Id, line.Quantity, receivedAt)
                {
                    DeliveryId = delivery.Id,
                    SupplierLot = Blank(line.SupplierLot),
                    Location = Blank(line.Location),
                    Status = line.Status ?? LotStatus.Blocked,
                    BestBefore = line.BestBefore,
                };
                data.Lots.Save(lot);
                lots.Add(lot);
            }

            return (true, delivery, lots);
        }
    }

    public IReadOnlyList<MaterialLot> LotsOf(Guid deliveryId) =>
        [.. data.Lots.All().Where(l => l.DeliveryId == deliveryId).OrderBy(l => l.Number)];

    public MaterialLot SetStatus(string lotNumber, LotStatus status)
    {
        var lot = data.Lots.All().FirstOrDefault(l => l.Number == lotNumber) ?? throw new IncludisException($"Charge {lotNumber} gibt es nicht.");
        var changed = lot with { Status = status };
        data.Lots.Save(changed);
        return changed;
    }

    private Plant ResolvePlant(string? code)
    {
        var plants = data.Plants.All();
        if (string.IsNullOrWhiteSpace(code))
        {
            return plants.Count == 1 ? plants[0] : throw new IncludisException("Bitte das Werk angeben.");
        }

        return plants.FirstOrDefault(p => string.Equals(p.Code, code.Trim(), StringComparison.OrdinalIgnoreCase))
            ?? throw new IncludisException($"Werk {code} gibt es nicht.");
    }

    private string NextLotNumber(Guid plantId, DateTimeOffset at)
    {
        var prefix = $"CH-{at:yyMMdd}-";
        var last = data.Lots.All()
            .Where(l => l.PlantId == plantId && l.Number.StartsWith(prefix, StringComparison.Ordinal))
            .Select(l => int.TryParse(l.Number[prefix.Length..], out var n) ? n : 0)
            .DefaultIfEmpty(0)
            .Max();
        return $"{prefix}{last + 1:0000}";
    }

    private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
