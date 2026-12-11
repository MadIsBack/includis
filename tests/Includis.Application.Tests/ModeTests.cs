using Includis.Core.Domain;
using Includis.Core.Time;

namespace Includis.Application.Tests;

/// <summary>Betriebsarten: Rüsten mit Grund, Abrüsten, Optimieren, Mustern.</summary>
public class ModeTests
{
    private static DowntimeReason Reason(Fixture f, string code) => f.Reason(code);

    [Fact]
    public void Ruesten_mit_gewaehltem_Grund_bucht_den_Stillstand_damit()
    {
        var f = new Fixture();
        f.Orders.Transition(f.Order.Id, OrderStatus.Setup, null, Reason(f, "RFW").Id);
        f.Time.Now = f.At(7);
        f.Orders.Transition(f.Order.Id, OrderStatus.Production, null);
        f.Run(f.At(7), f.At(8));
        f.Time.Now = f.At(8);

        var stops = f.Downtimes.Stops(f.Machine.Id, new TimeInterval(f.At(6), f.At(8)));
        Assert.Contains(stops, s => s.Reason?.Code == "RFW" && s.Interval.Start == f.At(6));

        var r = f.Kpis.Calculate(f.Machine.Id, new TimeInterval(f.At(6), f.At(8)));
        Assert.Equal(TimeSpan.FromHours(1), r.PlannedDowntime); // Rüsten Farbwechsel ist geplant
        Assert.Equal(TimeSpan.Zero, r.UnbookedDowntime);
    }

    [Fact]
    public void Falscher_Grund_beim_Ruesten_wird_abgelehnt()
    {
        var f = new Fixture();
        var ex = Assert.Throws<IncludisException>(() => f.Orders.Transition(f.Order.Id, OrderStatus.Setup, null, Reason(f, "STO").Id));
        Assert.Contains("kein Grund für Rüsten", ex.Message);
    }

    [Fact]
    public void Abruesten_nach_der_Fertigung_dann_ist_die_Maschine_frei()
    {
        var f = new Fixture();
        f.Orders.Transition(f.Order.Id, OrderStatus.Production, null);
        f.Run(f.At(6), f.At(7));
        f.Time.Now = f.At(7);
        f.Orders.Transition(f.Order.Id, OrderStatus.Teardown, null);
        f.Time.Now = f.At(7.5);
        Assert.Equal(OrderStatus.Teardown, f.Orders.WorkplaceStatus(f.Order.Id, f.Machine.Id));
        Assert.NotNull(f.Orders.Setups.Current(f.Machine.Id));
        f.Orders.Transition(f.Order.Id, OrderStatus.Finished, null);

        Assert.Null(f.Orders.Setups.Current(f.Machine.Id));
        var stops = f.Downtimes.Stops(f.Machine.Id, new TimeInterval(f.At(6), f.At(7.5)));
        Assert.Contains(stops, s => s.Reason?.Code == "ABR");
        Assert.Equal(600, f.Kpis.ForOrder(f.Order.Id).Quantities.Produced);
    }

    [Fact]
    public void Optimieren_Teile_zaehlen_zum_Auftrag_Stillstaende_als_Optimieren()
    {
        var f = new Fixture();
        f.Orders.Transition(f.Order.Id, OrderStatus.Production, null);
        f.Time.Now = f.At(7);
        f.Orders.Modes.Start(f.Machine.Id, MachineModeKind.Optimization, f.Order.Id, null, null);
        f.Time.Now = f.At(8);
        f.Orders.Modes.End(f.Machine.Id, null);
        f.Time.Now = f.At(9);
        // 06–07 läuft, 07–07:30 steht (Optimieren), 07:30–09 läuft
        f.Run(f.At(6), f.At(7));
        f.Run(f.At(7.5), f.At(9));

        var r = f.Kpis.Calculate(f.Machine.Id, new TimeInterval(f.At(6), f.At(9)));
        Assert.Equal(TimeSpan.FromHours(1), r.OptimizationTime);
        Assert.Equal(150 * 2, r.OptimizationParts); // 07:30–08:00, 2 Kavitäten
        Assert.Equal((300 + 450) * 2, r.Produced);    // Optimierteile zählen zum Auftrag
        Assert.Equal(TimeSpan.Zero, r.UnbookedDowntime);

        var stop = f.Downtimes.Stops(f.Machine.Id, new TimeInterval(f.At(6), f.At(9))).Single(s => !s.IsShortStop);
        Assert.Equal("OPT", stop.Reason?.Code);
    }

    [Fact]
    public void Optimieren_ohne_Auftrag_geht_nicht()
    {
        var f = new Fixture();
        Assert.Throws<IncludisException>(() => f.Orders.Modes.Start(f.Machine.Id, MachineModeKind.Optimization, null, null, null));
    }

    [Fact]
    public void Mustern_ohne_Auftrag_ausserhalb_der_OEE()
    {
        var f = new Fixture();
        f.Orders.Modes.Start(f.Machine.Id, MachineModeKind.Sampling, null, null, null, cavities: 1);
        f.Time.Now = f.At(8);
        f.Orders.Modes.End(f.Machine.Id, null);
        f.Run(f.At(6), f.At(6.5)); // 150 Hübe, dann 1,5 h Stillstand beim Mustern

        var r = f.Kpis.Calculate(f.Machine.Id, new TimeInterval(f.At(6), f.At(8)));
        Assert.Equal(150, r.SamplingParts);
        Assert.Equal(0, r.Produced);
        Assert.Equal(TimeSpan.FromHours(2), r.SamplingTime);
        Assert.Equal(TimeSpan.Zero, r.PlannedCapacity); // Musterzeit herausgerechnet
        Assert.Equal(TimeSpan.Zero, r.UnbookedDowntime);

        var stop = f.Downtimes.Stops(f.Machine.Id, new TimeInterval(f.At(6), f.At(8))).Single(s => !s.IsShortStop);
        Assert.Equal("MUS", stop.Reason?.Code);
    }

    [Fact]
    public void Mustern_negativ_in_der_OEE_wenn_eingestellt()
    {
        var f = new Fixture();
        f.Data.SaveSettings(f.Data.Settings with { SamplingInOee = true });
        f.Orders.Modes.Start(f.Machine.Id, MachineModeKind.Sampling, null, null, null);
        f.Time.Now = f.At(8);
        f.Orders.Modes.End(f.Machine.Id, null);
        f.Run(f.At(6), f.At(6.5));

        var r = f.Kpis.Calculate(f.Machine.Id, new TimeInterval(f.At(6), f.At(8)));
        Assert.Equal(TimeSpan.FromHours(2), r.PlannedCapacity);
        Assert.Equal(TimeSpan.Zero, r.PlannedDowntime);
        Assert.Equal(0.25, r.EffectiveAvailability!.Value, 6);
        Assert.Equal(150, r.SamplingParts);
    }

    [Fact]
    public void Mustern_mit_Auftrag_unterbricht_die_Auftragsmenge()
    {
        var f = new Fixture();
        f.Orders.Transition(f.Order.Id, OrderStatus.Production, null);
        f.Time.Now = f.At(7);
        f.Orders.Modes.Start(f.Machine.Id, MachineModeKind.Sampling, f.Order.Id, null, null);
        f.Time.Now = f.At(7.5);
        f.Orders.Modes.End(f.Machine.Id, null);
        f.Time.Now = f.At(8);
        f.Run(f.At(6), f.At(8)); // 600 Hübe, davon 150 beim Mustern

        var k = f.Kpis.ForOrder(f.Order.Id);
        Assert.Equal(450 * 2, k.Quantities.Produced);
        Assert.Equal(150 * 2, k.SamplingParts);
    }
}

public class ToolResetTests
{
    [Fact]
    public void Standmenge_zuruecksetzen_nur_mit_Grund_und_wird_protokolliert()
    {
        var f = new Fixture();
        f.Data.Tools.Save(f.Tool with { StrokesSinceReset = 1234 });
        var service = new ToolLifeService(f.Data, f.Time);

        Assert.Throws<IncludisException>(() => service.Reset(f.Tool.Id, " ", null));
        var entry = service.Reset(f.Tool.Id, "Reparatur nach Werkzeugbruch", null);

        Assert.Equal(0, f.Data.Tools.Get(f.Tool.Id)!.StrokesSinceReset);
        Assert.Equal(1234, entry.StrokesBefore);
        Assert.Single(service.Resets(f.Tool.Id));
    }
}
