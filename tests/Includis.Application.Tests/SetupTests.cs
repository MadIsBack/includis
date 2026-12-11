using Includis.Core.Domain;
using Includis.Core.Time;

namespace Includis.Application.Tests;

/// <summary>Rüstzustände: Kavitäten ändern sich im Auftrag, parallele Aufträge, Werkzeugverbund, Werkzeug-Sperre.</summary>
public class SetupTests
{
    private static ProductionOrder NewOrder(Fixture f, string number, Article article, int multiplier, Guid? toolId, string? group = null, IReadOnlyList<Guid>? extraTools = null)
    {
        var o = new ProductionOrder(Guid.NewGuid(), f.Machine.PlantId, number, article.Id, f.Machine.Id, 10_000, TimeSpan.FromSeconds(12), multiplier)
        {
            ToolId = toolId,
            RunGroup = group,
            ExtraToolIds = extraTools ?? [],
        };
        f.Data.Orders.Save(o);
        return o;
    }

    private static Tool NewTool(Fixture f, string number, int active, int? max = null, IReadOnlyList<ToolCavity>? cavities = null, int parallel = 1)
    {
        var t = new Tool(Guid.NewGuid(), f.Machine.PlantId, number, number, active)
        {
            MaxMultiplier = max,
            Cavities = cavities ?? [],
            MaxParallelUse = parallel,
        };
        f.Data.Tools.Save(t);
        return t;
    }

    [Fact]
    public void Kavitaet_faellt_im_Auftrag_aus_Teile_mit_jeweiliger_Kavitaet()
    {
        var f = new Fixture();
        var tool = NewTool(f, "WZ8", 8);
        var order = NewOrder(f, "FA-8", f.Article, 8, tool.Id);
        f.Orders.Transition(order.Id, OrderStatus.Production, null);
        f.Time.Now = f.At(7);
        f.Orders.Setups.SetCavities(f.Machine.Id, order.Id, tool.Id, 7, null);
        f.Time.Now = f.At(8);
        f.Run(f.At(6), f.At(8)); // 300 Hübe × 8, dann 300 Hübe × 7

        var k = f.Kpis.ForOrder(order.Id);
        Assert.Equal(300 * 8 + 300 * 7, k.Quantities.Produced);

        var shift = f.Kpis.Calculate(f.Machine.Id, new TimeInterval(f.At(6), f.At(8)));
        Assert.Equal(4500, shift.Produced);
        Assert.Equal(1.0, shift.Performance!.Value, 6); // Leistung je Hub, nicht je Teil
        Assert.Equal(2, f.Data.Setups.Where(s => s.MachineId == f.Machine.Id).Count);
    }

    [Fact]
    public void Kavitaeten_nicht_ueber_das_physikalisch_Moegliche()
    {
        var f = new Fixture();
        var tool = NewTool(f, "WZ8", 7, max: 8);
        var order = NewOrder(f, "FA-8", f.Article, 7, tool.Id);
        f.Orders.Transition(order.Id, OrderStatus.Production, null);

        f.Orders.Setups.SetCavities(f.Machine.Id, order.Id, tool.Id, 8, null);
        var ex = Assert.Throws<IncludisException>(() => f.Orders.Setups.SetCavities(f.Machine.Id, order.Id, tool.Id, 9, null));
        Assert.Contains("höchstens 8", ex.Message);
    }

    [Fact]
    public void Ein_Werkzeug_zwei_Artikel_parallele_Auftraege()
    {
        var f = new Fixture();
        var right = new Article(Guid.NewGuid(), f.Machine.PlantId, "A1-R", "rechts", TimeSpan.FromSeconds(12));
        f.Data.Articles.Save(right);
        var tool = NewTool(f, "WZ-LR", 8, cavities: [new ToolCavity(f.Article.Id, 4, 4), new ToolCavity(right.Id, 4, 4)]);
        var left = NewOrder(f, "FA-L", f.Article, 4, tool.Id, "VB-LR");
        var rightOrder = NewOrder(f, "FA-R", right, 4, tool.Id, "VB-LR");
        var stranger = NewOrder(f, "FA-X", f.Article, 4, tool.Id);

        // Der Verbund kommt aus der Planung: ein Start startet beide, ein fremder Auftrag kommt nicht dazu.
        f.Orders.Transition(left.Id, OrderStatus.Production, null);
        Assert.Equal(OrderStatus.Production, f.Orders.WorkplaceStatus(rightOrder.Id, f.Machine.Id));
        Assert.Throws<IncludisException>(() => f.Orders.Transition(stranger.Id, OrderStatus.Production, null));
        f.Run(f.At(6), f.At(7)); // 300 Hübe
        f.Time.Now = f.At(7);

        Assert.Equal(2, f.Orders.ActiveOrders(f.Machine.Id).Count);
        Assert.Equal(1200, f.Kpis.ForOrder(left.Id).Quantities.Produced);
        Assert.Equal(1200, f.Kpis.ForOrder(rightOrder.Id).Quantities.Produced);

        var r = f.Kpis.Calculate(f.Machine.Id, new TimeInterval(f.At(6), f.At(7)));
        Assert.Equal(2400, r.Produced);
        Assert.Equal(1.0, r.Performance!.Value, 6); // Hübe werden nicht doppelt gezählt

        Assert.Equal(300, f.Data.Tools.Get(tool.Id)!.StrokesSinceReset);
    }

    [Fact]
    public void Parallel_zu_einem_Auftrag_ohne_Ruestzustand_nimmt_beide_auf()
    {
        var f = new Fixture();
        var other = new Article(Guid.NewGuid(), f.Machine.PlantId, "B1", "Deckel", TimeSpan.FromSeconds(12));
        f.Data.Articles.Save(other);
        f.Data.Orders.Save(f.Order with { RunGroup = "VB-1" });
        f.Orders.Transition(f.Order.Id, OrderStatus.Production, null);
        f.Data.Setups.DeleteWhere(s => true); // wie nach der Übernahme aus Altdaten
        var b = NewOrder(f, "FA-B", other, 2, f.Tool.Id, "VB-1");

        f.Orders.Transition(b.Id, OrderStatus.Production, null);

        var setup = f.Orders.Setups.Current(f.Machine.Id)!;
        Assert.Equal(new[] { f.Order.Id, b.Id }.Order(), setup.Outputs.Select(o => o.OrderId).Order());
    }

    [Fact]
    public void Zwei_Werkzeuge_ein_Artikel_beide_zaehlen_Schuesse()
    {
        var f = new Fixture();
        var wz1 = NewTool(f, "WZ1", 4);
        var wz2 = NewTool(f, "WZ2", 4);
        var order = NewOrder(f, "FA-V", f.Article, 8, wz1.Id, extraTools: [wz2.Id]);
        f.Orders.Transition(order.Id, OrderStatus.Production, null);
        f.Run(f.At(6), f.At(7));
        f.Time.Now = f.At(7);

        Assert.Equal(300 * 8, f.Kpis.ForOrder(order.Id).Quantities.Produced);
        Assert.Equal(300, f.Data.Tools.Get(wz1.Id)!.StrokesSinceReset);
        Assert.Equal(300, f.Data.Tools.Get(wz2.Id)!.StrokesSinceReset);
    }

    [Fact]
    public void Zwei_Werkzeuge_zwei_Auftraege()
    {
        var f = new Fixture();
        var other = new Article(Guid.NewGuid(), f.Machine.PlantId, "B1", "Deckel", TimeSpan.FromSeconds(12));
        f.Data.Articles.Save(other);
        var wz1 = NewTool(f, "WZ1", 2);
        var wz2 = NewTool(f, "WZ2", 4);
        var a = NewOrder(f, "FA-A", f.Article, 2, wz1.Id, "VB-2");
        var b = NewOrder(f, "FA-B", other, 4, wz2.Id, "VB-2");
        f.Orders.Transition(a.Id, OrderStatus.Production, null);
        f.Run(f.At(6), f.At(7));
        f.Time.Now = f.At(7);

        var setup = f.Orders.Setups.Current(f.Machine.Id)!;
        Assert.Equal(new[] { wz1.Id, wz2.Id }.Order(), setup.ToolIds.Order());
        Assert.Equal(600, f.Kpis.ForOrder(a.Id).Quantities.Produced);
        Assert.Equal(1200, f.Kpis.ForOrder(b.Id).Quantities.Produced);

        // Auftrag A fertig: B läuft allein weiter, nur noch seine Kavitäten.
        f.Orders.Transition(a.Id, OrderStatus.Finished, null);
        Assert.Equal([b.Id], f.Orders.Setups.Current(f.Machine.Id)!.Outputs.Select(o => o.OrderId));
    }

    [Fact]
    public void Werkzeug_nur_auf_einer_Maschine_ausser_mehrfach_erlaubt()
    {
        var f = new Fixture();
        var second = new Machine(Guid.NewGuid(), f.Machine.PlantId, "T02", "Zweite");
        f.Data.Machines.Save(second);
        var tool = NewTool(f, "WZ-X", 2);
        var a = NewOrder(f, "FA-1X", f.Article, 2, tool.Id);
        var b = new ProductionOrder(Guid.NewGuid(), f.Machine.PlantId, "FA-2X", f.Article.Id, second.Id, 100, TimeSpan.FromSeconds(12), 2) { ToolId = tool.Id };
        f.Data.Orders.Save(b);

        f.Orders.Transition(a.Id, OrderStatus.Setup, null);
        var ex = Assert.Throws<IncludisException>(() => f.Orders.Transition(b.Id, OrderStatus.Setup, null));
        Assert.Contains("schon auf T01", ex.Message);

        f.Data.Tools.Save(f.Data.Tools.Get(tool.Id)! with { MaxParallelUse = 2 });
        f.Orders.Transition(b.Id, OrderStatus.Setup, null);
        Assert.Equal(OrderStatus.Setup, f.Orders.WorkplaceStatus(b.Id, second.Id));
    }

    [Fact]
    public void Auftrag_uebernimmt_Materialien_vom_Artikel()
    {
        var f = new Fixture();
        var pp = new Material(Guid.NewGuid(), "PP-1", "Polypropylen", "kg");
        var mb = new Material(Guid.NewGuid(), "MB-1", "Masterbatch", "kg");
        f.Data.Materials.Save(pp);
        f.Data.Materials.Save(mb);
        var article = f.Article with { Materials = [new MaterialLine(pp.Id, 0.012m, true), new MaterialLine(mb.Id, 0.0004m, true)] };
        f.Data.Articles.Save(article);

        var order = f.Orders.Create(new ProductionOrder(Guid.NewGuid(), f.Machine.PlantId, "FA-M", article.Id, f.Machine.Id, 100, TimeSpan.FromSeconds(12), 2));

        Assert.Equal(2, f.Data.Orders.Get(order.Id)!.Materials.Count);
        Assert.Equal(0.012m, f.Data.Orders.Get(order.Id)!.Materials.Single(m => m.MaterialId == pp.Id).Quantity);
    }
}
