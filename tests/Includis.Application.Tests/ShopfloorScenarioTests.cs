using Includis.Core.Domain;
using Includis.Core.Time;
using Includis.Infrastructure;

namespace Includis.Application.Tests;

public class ShopfloorScenarioTests
{
    /// <summary>
    /// Frühschicht 06–14 Uhr: 06:00 Rüsten, 06:30 Start, Lauf bis 10:30, Störung bis 11:00, Lauf bis 14:00, 40 Teile Ausschuss.
    /// </summary>
    private static Fixture ShiftWithOneOrder()
    {
        var f = new Fixture();
        f.Orders.Transition(f.Order.Id, OrderStatus.Setup, null);
        f.Time.Now = f.At(6.5);
        f.Orders.Transition(f.Order.Id, OrderStatus.Production, null);
        f.Run(f.At(6.5), f.At(10.5));
        f.Time.Now = f.At(10.5);
        f.Orders.Transition(f.Order.Id, OrderStatus.Interrupted, null, f.Reason("STO").Id);
        f.Time.Now = f.At(11);
        f.Orders.Transition(f.Order.Id, OrderStatus.Production, null);
        f.Run(f.At(11), f.At(14));
        f.Time.Now = f.At(13.9);
        f.Orders.BookScrap(f.Order.Id, 40, null, null);
        f.Time.Now = f.At(14);
        f.Orders.Transition(f.Order.Id, OrderStatus.Finished, null);
        return f;
    }

    [Fact]
    public void Schichtkennzahlen_aus_Signalen_und_Buchungen()
    {
        var f = ShiftWithOneOrder();

        var r = f.Kpis.Calculate(f.Machine.Id, new TimeInterval(f.At(6), f.At(14)));

        Assert.Equal(TimeSpan.FromHours(8), r.PlannedCapacity);
        Assert.Equal(TimeSpan.FromHours(7), r.ActualRunTime);
        Assert.Equal(TimeSpan.FromMinutes(30), r.PlannedDowntime);
        Assert.Equal(7.0 / 7.5, r.EffectiveAvailability!.Value, 6);
        Assert.Equal(4200, r.Produced);
        Assert.Equal(1.0, r.Performance!.Value, 6);
        Assert.Equal(4160.0 / 4200.0, r.Quality!.Value, 6);
        Assert.Equal(TimeSpan.Zero, r.UnbookedDowntime);
    }

    [Fact]
    public void Auftragskennzahlen_mit_gemeldeter_Gutmenge_und_Anfahrteilen()
    {
        var f = ShiftWithOneOrder();
        f.Orders.ReportGood(f.Order.Id, 4100);

        var k = f.Kpis.ForOrder(f.Order.Id);

        Assert.Equal(4200, k.Quantities.Produced);
        Assert.Equal(4100, k.Quantities.Good);
        Assert.Equal(60, k.Quantities.WorkInProgress);
        Assert.NotNull(k.Times);
    }

    [Fact]
    public void Nur_ein_aktiver_Auftrag_je_Maschine()
    {
        var f = new Fixture();
        var second = f.Order with { Id = Guid.NewGuid(), Number = "FA-2", Status = OrderStatus.Created };
        f.Data.Orders.Save(second);
        f.Orders.Transition(f.Order.Id, OrderStatus.Production, null);

        var ex = Assert.Throws<IncludisException>(() => f.Orders.Transition(second.Id, OrderStatus.Setup, null));
        Assert.Contains("FA-1", ex.Message);
    }

    [Fact]
    public void Unerlaubter_Statuswechsel_wird_abgelehnt()
    {
        var f = new Fixture();

        Assert.Throws<IncludisException>(() => f.Orders.Transition(f.Order.Id, OrderStatus.Interrupted, null));
    }

    [Fact]
    public void Ungebuchter_Stillstand_ist_offen_bis_ein_Grund_gebucht_ist()
    {
        var f = new Fixture();
        f.Orders.Transition(f.Order.Id, OrderStatus.Production, null);
        f.Run(f.At(6), f.At(8));
        f.Run(f.At(8.5), f.At(10));
        f.Time.Now = f.At(10);

        var open = Assert.Single(f.Downtimes.OpenStops(f.Machine.Id, TimeSpan.FromHours(4)));
        Assert.Equal(TimeSpan.FromMinutes(30), open.Interval.Duration);
        Assert.True(open.Reason?.IsUnbookedDefault);

        f.Downtimes.Assign(f.Machine.Id, open.Interval, f.Reason("MAT").Id, null);

        Assert.Empty(f.Downtimes.OpenStops(f.Machine.Id, TimeSpan.FromHours(4)));
        var r = f.Kpis.Calculate(f.Machine.Id, new TimeInterval(f.At(6), f.At(10)));
        Assert.Equal(TimeSpan.Zero, r.UnbookedDowntime);
    }

    [Fact]
    public void Werkzeughuebe_werden_gezaehlt_und_Standmenge_meldet_Alarm()
    {
        var f = new Fixture();
        f.Orders.Transition(f.Order.Id, OrderStatus.Production, null);
        f.Run(f.At(6), f.At(6).AddSeconds(12 * 95));

        Assert.Equal(95, f.Data.Tools.Get(f.Tool.Id)!.StrokesSinceReset);
        Assert.Single(f.Sender.Subjects, s => s.Contains("bald erreicht"));

        f.Run(f.At(7), f.At(7).AddSeconds(12 * 10));

        Assert.Single(f.Sender.Subjects, s => s.Contains("Standmenge erreicht"));
    }

    [Fact]
    public void Langer_ungebuchter_Stillstand_meldet_Alarm()
    {
        var f = new Fixture();
        f.Run(f.At(6), f.At(7));
        f.Time.Now = f.At(7.75);

        f.Alerts.CheckUnbookedDowntimes(f.Downtimes);
        f.Alerts.CheckUnbookedDowntimes(f.Downtimes);

        Assert.Single(f.Sender.Subjects, s => s.Contains("Stillstand ohne Grund"));
    }

    [Fact]
    public void Live_Status_der_Maschine()
    {
        var f = new Fixture();
        f.Orders.Transition(f.Order.Id, OrderStatus.Production, null);
        f.Run(f.At(6), f.At(7), cycleSeconds: 15);
        f.Data.Signals.Append([new SignalRecord(f.Machine.Id, f.At(7).AddSeconds(1), SignalKind.Running, 1)]);
        f.Time.Now = f.At(7.5);

        var status = f.Status.Status(f.Machine.Id);

        Assert.True(status.IsRunning);
        Assert.Equal(f.Order.Id, status.ActiveOrder!.Id);
        Assert.Equal(15, status.LastCycleSeconds!.Value, 6);
        Assert.False(status.LastCycleWithinTolerance);
        Assert.NotNull(status.CurrentShift);
    }
}

public class ImportAndStorageTests
{
    [Fact]
    public void Auftraege_aus_CSV_importieren()
    {
        var f = new Fixture();
        var csv = """
            Auftrag;Arbeitsgang;Artikel;Maschine;Sollmenge;Solltakt;Werkzeug;Termin
            FA-2001;10;A1;T01;2000;12,5;WZ;20.12.2026
            FA-2002;10;NEU-1;T01;500;8;;
            FA-2003;10;A1;XX;100;10;;
            """;

        var result = f.Orders.ImportCsv(csv, f.Machine.PlantId);

        Assert.Equal(2, result.Created);
        Assert.Single(result.Errors);
        var imported = f.Data.Orders.All().Single(o => o.Number == "FA-2001");
        Assert.Equal(TimeSpan.FromSeconds(12.5), imported.TargetCycle);
        Assert.Equal(2, imported.Multiplier);
        Assert.Equal(f.Tool.Id, imported.ToolId);
        Assert.Contains(f.Data.Articles.All(), a => a.Number == "NEU-1");
    }

    [Fact]
    public void Dateiablage_ueberlebt_Neustart()
    {
        var dir = Path.Combine(Path.GetTempPath(), "includis-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var data = IncludisDataFactory.Files(dir);
            Seed.EnsureBaseData(data, "geheim", demo: true);
            var machine = data.Machines.All().First();
            var t = new DateTimeOffset(2026, 12, 10, 8, 0, 0, TimeSpan.Zero);
            data.Signals.Append([new SignalRecord(machine.Id, t, SignalKind.Running, 1), new SignalRecord(machine.Id, t.AddSeconds(12), SignalKind.Stroke, 1)]);

            var reloaded = IncludisDataFactory.Files(dir);

            Assert.Equal(10, reloaded.Machines.All().Count);
            Assert.Equal(8, reloaded.Groups.All().Count);
            Assert.Equal(2, reloaded.Signals.Read(machine.Id, new TimeInterval(t, t.AddHours(1))).Count);
            Assert.Equal(SignalKind.Running, reloaded.Signals.LastBefore(machine.Id, SignalKind.Running, t.AddDays(3))!.Kind);
            Assert.NotNull(new AccessService(reloaded).Login("admin", "geheim"));
            Assert.Null(new AccessService(reloaded).Login("admin", "falsch"));
            Assert.NotNull(new AccessService(reloaded).ByRfid("0001"));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Berechtigung_nach_Taetigkeit()
    {
        var f = new Fixture();
        var admin = f.Data.Users.All().Single(u => u.Login == "admin");

        var access = new AccessService(f.Data);

        Assert.True(access.Can(admin.Id, Core.Security.Activities.UsersManage, f.Machine.PlantId));
        Assert.False(access.Can(Guid.NewGuid(), Core.Security.Activities.OrderStart, f.Machine.PlantId));
    }
}

public class TerminalLoginTests
{
    private static (Fixture F, AccessService Access, Core.Security.User Werker) Setup()
    {
        var f = new Fixture();
        var werker = new Core.Security.User(Guid.NewGuid(), "mmuster", "Max Muster")
        {
            RfidCode = "A1B2", PersonnelNumber = "4711", PasswordHash = Core.Security.PasswordHasher.Hash("geheim123"),
        };
        f.Data.Users.Save(werker);
        var role = f.Data.Roles.All().Single(r => r.Name == "Werker");
        f.Data.RoleAssignments.Save(new Core.Security.RoleAssignment(Guid.NewGuid(), werker.Id, role.Id, []));
        return (f, new AccessService(f.Data), werker);
    }

    [Fact]
    public void Anmeldung_nur_mit_der_zentral_eingestellten_Art()
    {
        var (f, access, werker) = Setup();

        f.Data.SaveSettings(f.Data.Settings with { TerminalLogin = TerminalLoginMode.PersonnelNumber });
        Assert.Equal(werker.Id, access.TerminalLogin(" 4711 ")!.Id);
        Assert.Null(access.TerminalLogin("A1B2"));
        Assert.Null(access.TerminalLogin("9999"));

        f.Data.SaveSettings(f.Data.Settings with { TerminalLogin = TerminalLoginMode.Badge });
        Assert.Equal(werker.Id, access.TerminalLogin("A1B2")!.Id);
        Assert.Null(access.TerminalLogin("4711"));

        f.Data.SaveSettings(f.Data.Settings with { TerminalLogin = TerminalLoginMode.Password });
        Assert.Equal(werker.Id, access.TerminalLogin("mmuster", "geheim123")!.Id);
        Assert.Null(access.TerminalLogin("mmuster", "falsch"));

        f.Data.SaveSettings(f.Data.Settings with { TerminalLogin = TerminalLoginMode.None });
        Assert.Null(access.TerminalLogin("4711"));
    }

    [Fact]
    public void Ohne_Anmeldung_nur_Werkstatt_Taetigkeiten_und_nur_wenn_eingestellt()
    {
        var (f, access, werker) = Setup();
        var plant = f.Machine.PlantId;

        Assert.False(access.CanOnTerminal(null, Core.Security.Activities.OrderStart, plant));

        f.Data.SaveSettings(f.Data.Settings with { TerminalLogin = TerminalLoginMode.None });

        Assert.True(access.CanOnTerminal(null, Core.Security.Activities.OrderStart, plant));
        Assert.True(access.CanOnTerminal(null, Core.Security.Activities.ScrapBook, plant));
        Assert.False(access.CanOnTerminal(null, Core.Security.Activities.MasterDataEdit, plant));
        Assert.True(access.CanOnTerminal(werker, Core.Security.Activities.OrderStart, plant));
        Assert.False(access.CanOnTerminal(werker, Core.Security.Activities.UsersManage, plant));
    }
}
