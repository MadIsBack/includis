using Includis.Application;
using Includis.Core.Domain;

namespace Includis.Application.Tests;

public class MaterialTests
{
    private static DeliveryInput Delivery(string? externalId = null, params DeliveryLine[] lines) =>
        new("Covestro", lines.Length > 0 ? lines : [new DeliveryLine("PC-2805", 1250) { MaterialName = "Makrolon 2805", SupplierLot = "L-07" }])
        {
            ExternalId = externalId,
            Plant = "T",
        };

    [Fact]
    public void Lieferung_legt_Material_und_gesperrte_Charge_an()
    {
        var f = new Fixture();
        var service = new MaterialService(f.Data, f.Time);

        var (created, delivery, lots) = service.Record(Delivery(), null);

        Assert.True(created);
        var lot = Assert.Single(lots);
        Assert.Equal(LotStatus.Blocked, lot.Status);
        Assert.Equal("L-07", lot.SupplierLot);
        Assert.StartsWith("CH-", lot.Number);
        Assert.Equal(delivery.Id, lot.DeliveryId);
        Assert.Equal("kg", f.Data.Materials.Get(lot.MaterialId)!.Unit);
    }

    [Fact]
    public void Gleiche_externe_Kennung_legt_nichts_doppelt_an()
    {
        var f = new Fixture();
        var service = new MaterialService(f.Data, f.Time);

        var first = service.Record(Delivery("SAP-1"), null);
        var second = service.Record(Delivery("SAP-1"), null);

        Assert.False(second.Created);
        Assert.Equal(first.Delivery.Id, second.Delivery.Id);
        Assert.Single(f.Data.Lots.All());
    }

    [Fact]
    public void Chargennummern_laufen_hoch()
    {
        var f = new Fixture();
        var service = new MaterialService(f.Data, f.Time);

        var (_, _, lots) = service.Record(Delivery(null,
            new DeliveryLine("PC-2805", 100) { MaterialName = "PC" },
            new DeliveryLine("MB-1", 5) { MaterialName = "Masterbatch" }), null);

        Assert.EndsWith("-0001", lots[0].Number);
        Assert.EndsWith("-0002", lots[1].Number);
    }

    [Fact]
    public void Fehlerhafte_Position_speichert_nichts()
    {
        var f = new Fixture();
        var service = new MaterialService(f.Data, f.Time);

        var ex = Assert.Throws<IncludisException>(() => service.Record(Delivery(null,
            new DeliveryLine("PC-2805", 100) { MaterialName = "PC" },
            new DeliveryLine("UNBEKANNT", 5)), null));

        Assert.Contains("Position 2", ex.Message);
        Assert.Empty(f.Data.Deliveries.All());
        Assert.Empty(f.Data.Lots.All());
        Assert.Empty(f.Data.Materials.All());
    }

    [Fact]
    public void Ohne_Werk_bei_mehreren_Werken_Fehler()
    {
        var f = new Fixture();
        var service = new MaterialService(f.Data, f.Time);

        var ex = Assert.Throws<IncludisException>(() => service.Record(Delivery() with { Plant = null }, null));

        Assert.Contains("Werk", ex.Message);
    }

    [Fact]
    public void Charge_freigeben()
    {
        var f = new Fixture();
        var service = new MaterialService(f.Data, f.Time);
        var (_, _, lots) = service.Record(Delivery(), null);

        var released = service.SetStatus(lots[0].Number, LotStatus.Released);

        Assert.Equal(LotStatus.Released, released.Status);
        Assert.Equal(LotStatus.Released, f.Data.Lots.Get(lots[0].Id)!.Status);
    }
}
