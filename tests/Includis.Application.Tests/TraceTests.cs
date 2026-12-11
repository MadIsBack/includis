using Includis.Core.Domain;

namespace Includis.Application.Tests;

/// <summary>Rückverfolgung: Befüllung → Materialstand → Auftrag und Gebinde.</summary>
public class TraceTests
{
    private static (Fixture F, TraceService Trace, MaterialLot A, MaterialLot B, FeedPoint Hopper) Setup()
    {
        var f = new Fixture();
        var trace = new TraceService(f.Data, f.Orders, f.Time);
        var pp = new Material(Guid.NewGuid(), "PP-1", "Polypropylen", "kg");
        f.Data.Materials.Save(pp);
        var a = new MaterialLot(Guid.NewGuid(), "CH-A", pp.Id, f.Machine.PlantId, 500, f.At(5)) { Status = LotStatus.Released };
        var b = new MaterialLot(Guid.NewGuid(), "CH-B", pp.Id, f.Machine.PlantId, 500, f.At(5)) { Status = LotStatus.Released };
        f.Data.Lots.Save(a);
        f.Data.Lots.Save(b);
        var hopper = new FeedPoint(Guid.NewGuid(), f.Machine.PlantId, "Trichter T01", FeedPointKind.Hopper) { MachineId = f.Machine.Id, MixDuration = TimeSpan.FromHours(1) };
        f.Data.FeedPoints.Save(hopper);
        return (f, trace, a, b, hopper);
    }

    [Fact]
    public void Chargen_sicher_und_moeglich_nach_Befuellung()
    {
        var (f, trace, a, b, hopper) = Setup();
        trace.Fill(a.Id, hopper.Id, 100, null, f.At(6));
        trace.Fill(b.Id, hopper.Id, 100, null, f.At(8));
        f.Time.Now = f.At(10);
        trace.Rebuild(f.Machine.Id, f.At(5));

        Assert.Equal([a.Id], trace.LotsAt(f.Machine.Id, f.At(7)).Select(l => l.LotId));
        Assert.True(trace.LotsAt(f.Machine.Id, f.At(7)).Single().Certain);
        var mixed = trace.LotsAt(f.Machine.Id, f.At(8.5));
        Assert.Equal(2, mixed.Count);
        Assert.All(mixed, l => Assert.False(l.Certain));
        Assert.Equal([b.Id], trace.LotsAt(f.Machine.Id, f.At(9.5)).Select(l => l.LotId));

        var states = f.Data.MaterialStates.Where(s => s.MachineId == f.Machine.Id).Where(s => s.ValidTo is null || s.ValidTo > s.ValidFrom).OrderBy(s => s.ValidFrom).ToList();
        Assert.Equal(3, states.Count); // A, A+B, B
    }

    [Fact]
    public void Gesperrte_Charge_darf_nicht_befuellt_werden()
    {
        var (f, trace, a, _, hopper) = Setup();
        f.Data.Lots.Save(a with { Status = LotStatus.Blocked });
        Assert.Throws<IncludisException>(() => trace.Fill(a.Id, hopper.Id, 10, null));
    }

    [Fact]
    public void Auftrag_rueckwaerts_und_Charge_vorwaerts_mit_Gebinde()
    {
        var (f, trace, a, b, hopper) = Setup();
        f.Orders.Transition(f.Order.Id, OrderStatus.Production, null); // 06:00
        trace.Fill(a.Id, hopper.Id, 100, null, f.At(6));
        trace.Fill(b.Id, hopper.Id, 100, null, f.At(8));
        f.Time.Now = f.At(8.5);
        var first = trace.CloseContainer(f.Order.Id, f.Machine.Id, 500, null);
        f.Time.Now = f.At(10);
        var second = trace.CloseContainer(f.Order.Id, f.Machine.Id, 400, null);
        trace.Rebuild(f.Machine.Id, f.At(5));

        var lots = trace.LotsOfOrder(f.Order.Id);
        Assert.Contains(lots, l => l.Lot.Id == a.Id && l.Certain);
        Assert.Contains(lots, l => l.Lot.Id == b.Id);

        var usedB = trace.WhereUsed(b.Id);
        Assert.Contains(usedB, u => u.Order.Id == f.Order.Id);
        Assert.Contains(usedB.SelectMany(u => u.Containers), c => c.Id == second.Id);
        Assert.NotEqual(first.Number, second.Number);
        Assert.Equal(first.ClosedAt, second.OpenedAt);
    }
}
