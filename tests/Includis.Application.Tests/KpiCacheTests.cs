using Includis.Core.Domain;
using Includis.Core.Time;
using Includis.Kpi;

namespace Includis.Application.Tests;

public class KpiCacheTests
{
    /// <summary>Ein Tag mit Auftrag, Lauf über zwei Schichten und einem Stillstand; danach ist der Tag „abgeschlossen“.</summary>
    private static (Fixture F, TimeInterval Day) Scenario()
    {
        var f = new Fixture();
        f.Orders.Transition(f.Order.Id, OrderStatus.Production, null);
        f.Run(f.At(6), f.At(9));
        f.Time.Now = f.At(10);
        f.Run(f.At(10), f.At(16));
        f.Time.Now = f.At(40);
        return (f, new TimeInterval(f.At(6), f.At(30)));
    }

    private static MachineKpiResult Live(Fixture f, TimeInterval period) =>
        KpiAggregate.Combine([.. new KpiCache(f.Data, f.Time).Slices(f.Machine, period)
            .Select(s => KpiCalculator.Calculate(f.Kpis.BuildInput(f.Machine.Id, s.Interval, null)))]);

    [Fact]
    public void Abgeschlossene_Schichten_kommen_aus_dem_Speicher_und_stimmen()
    {
        var (f, day) = Scenario();

        var first = f.Kpis.Calculate(f.Machine.Id, day);
        var stored = f.Data.KpiSlices.All().Count;
        var second = f.Kpis.Calculate(f.Machine.Id, day);

        Assert.True(stored >= 3);
        Assert.Equal(first, second);
        Assert.Equal(Live(f, day), second);
    }

    [Fact]
    public void Nachtraegliche_Stillstandsbuchung_verwirft_den_Speicher()
    {
        var (f, day) = Scenario();
        var before = f.Kpis.Calculate(f.Machine.Id, day);

        f.Downtimes.Assign(f.Machine.Id, new TimeInterval(f.At(9), f.At(10)), f.Reason("STO").Id, null);
        var after = f.Kpis.Calculate(f.Machine.Id, day);

        Assert.Equal(Live(f, day), after);
        Assert.NotEqual(before.UnbookedDowntime, after.UnbookedDowntime);
    }

    [Fact]
    public void Spaet_uebertragene_Signale_verwerfen_den_Speicher()
    {
        var (f, day) = Scenario();
        var before = f.Kpis.Calculate(f.Machine.Id, day);

        // Edge-Collector war offline und liefert den Lauf von 17 bis 18 Uhr nach.
        f.Run(f.At(17), f.At(18));
        var after = f.Kpis.Calculate(f.Machine.Id, day);

        Assert.Equal(Live(f, day), after);
        Assert.True(after.ActualRunTime > before.ActualRunTime);
    }

    [Fact]
    public void Kalenderaenderung_leert_den_Speicher()
    {
        var (f, day) = Scenario();
        f.Kpis.Calculate(f.Machine.Id, day);
        Assert.NotEmpty(f.Data.KpiSlices.All());

        f.Data.Machines.Save(f.Machine with { Name = "umbenannt" });

        Assert.Empty(f.Data.KpiSlices.All());
    }
}
