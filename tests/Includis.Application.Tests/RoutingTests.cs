using Includis.Core.Domain;

namespace Includis.Application.Tests;

/// <summary>Mehrstufigkeit: AG 20 beginnt erst, wenn genug von AG 10 fertig ist; Gutmenge wird Sollmenge.</summary>
public class RoutingTests
{
    private static (Fixture F, ProductionOrder Ag10, ProductionOrder Ag20) TwoSteps(int percent, bool takeGood)
    {
        var f = new Fixture();
        var second = new Machine(Guid.NewGuid(), f.Machine.PlantId, "T02", "Nacharbeit");
        f.Data.Machines.Save(second);
        f.Data.Articles.Save(f.Article with
        {
            Operations = [new ArticleOperation("10", f.Machine.Id, 0, false), new ArticleOperation("20", second.Id, percent, takeGood)],
        });
        var created = f.Orders.CreateWithRouting(new ProductionOrder(Guid.NewGuid(), f.Machine.PlantId, "FA-MS", f.Article.Id, f.Machine.Id, 1000, TimeSpan.FromSeconds(12), 2) { ToolId = f.Tool.Id });
        return (f, created[0], created[1]);
    }

    [Fact]
    public void Arbeitsgaenge_aus_dem_Arbeitsplan()
    {
        var (f, ag10, ag20) = TwoSteps(50, true);
        Assert.Equal("10", ag10.Operation);
        Assert.Equal("20", ag20.Operation);
        Assert.Equal(f.Machine.Id, ag10.MachineId);
        Assert.NotEqual(f.Machine.Id, ag20.MachineId);
        Assert.Equal(ag10.Id, Routing.Predecessor(f.Data, ag20)!.Id);
    }

    [Fact]
    public void Folge_AG_erst_nach_Prozentsatz_des_vorherigen()
    {
        var (f, ag10, ag20) = TwoSteps(50, false);
        f.Orders.Transition(ag10.Id, OrderStatus.Production, null);
        f.Run(f.At(6), f.At(7)); // 300 Hübe × 2 = 600 von 1000, Ausschuss 0
        f.Time.Now = f.At(6.5);  // bis hier erst 300 Teile
        f.Time.Now = f.At(7);

        // 600 ≥ 50 % von 1000: AG 20 darf beginnen
        f.Orders.Transition(ag20.Id, OrderStatus.Production, null);
        Assert.Equal(OrderStatus.Production, f.Orders.WorkplaceStatus(ag20.Id, ag20.MachineId));
    }

    [Fact]
    public void Folge_AG_zu_frueh_wird_abgelehnt()
    {
        var (f, ag10, ag20) = TwoSteps(80, false);
        f.Orders.Transition(ag10.Id, OrderStatus.Production, null);
        f.Run(f.At(6), f.At(7));
        f.Time.Now = f.At(7);

        var ex = Assert.Throws<IncludisException>(() => f.Orders.Transition(ag20.Id, OrderStatus.Production, null));
        Assert.Contains("80 %", ex.Message);
    }

    [Fact]
    public void Gutmenge_wird_Sollmenge_des_Folge_AG()
    {
        var (f, ag10, ag20) = TwoSteps(0, true);
        f.Orders.Transition(ag10.Id, OrderStatus.Production, null);
        f.Run(f.At(6), f.At(7));
        f.Time.Now = f.At(7);
        f.Orders.BookScrap(ag10.Id, 40, null, null);
        f.Orders.Transition(ag10.Id, OrderStatus.Finished, null);

        Assert.Equal(560, f.Data.Orders.Get(ag20.Id)!.TargetQuantity);
    }
}
