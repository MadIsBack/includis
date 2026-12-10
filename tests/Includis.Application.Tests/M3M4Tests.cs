using Includis.Core.Domain;
using Includis.Core.Time;

namespace Includis.Application.Tests;

public class MonitoringTests
{
    private static SignalRecord Process(Fixture f, double hour, string channel, double value) =>
        new(f.Machine.Id, f.At(hour), SignalKind.Process, value) { Channel = channel };

    [Fact]
    public void Prozesswert_ausserhalb_der_Grenzen_erzeugt_eine_Aufgabe_und_einen_Alarm()
    {
        var f = new Fixture();
        f.Data.Channels.Save(new ProcessChannel(Guid.NewGuid(), f.Machine.Id, "Temperatur", "°C", ChannelKind.Process) { Min = 180, Max = 220 });

        f.Ingest.Ingest(f.Machine.Id, [Process(f, 6.1, "Temperatur", 200), Process(f, 6.2, "Temperatur", 231), Process(f, 6.3, "Temperatur", 235)]);
        f.Ingest.Ingest(f.Machine.Id, [Process(f, 6.4, "Temperatur", 210), Process(f, 6.5, "Temperatur", 175)]);

        var task = Assert.Single(f.Tasks.Open(f.Machine.Id));
        Assert.Equal(TaskKind.ProcessLimit, task.Kind);
        Assert.Contains("231", task.Title);
        Assert.Single(f.Sender.Subjects, s => s.Contains("Temperatur"));
    }

    [Fact]
    public void Taktzeit_mehrfach_ausserhalb_der_Toleranz_erzeugt_eine_Aufgabe()
    {
        var f = new Fixture();
        f.Orders.Transition(f.Order.Id, OrderStatus.Production, null);

        f.Run(f.At(6), f.At(6).AddSeconds(15 * 4), cycleSeconds: 15);
        Assert.Empty(f.Tasks.Open());

        f.Run(f.At(7), f.At(7).AddSeconds(15 * 3), cycleSeconds: 15);
        var task = Assert.Single(f.Tasks.Open());
        Assert.Equal(TaskKind.CycleTolerance, task.Kind);

        f.Tasks.Complete(task.Id, null, "Werkzeug gereinigt");
        Assert.Empty(f.Tasks.Open());
    }

    [Fact]
    public void Wartung_nach_Laufstunden_und_Huebe()
    {
        var f = new Fixture();
        f.Data.MaintenancePlans.Save(new MaintenancePlan(Guid.NewGuid(), f.Machine.Id, "Schmierung", MaintenanceBasis.RunHours, 2) { LastDoneAt = f.At(0) });
        var strokes = new MaintenancePlan(Guid.NewGuid(), f.Machine.Id, "Werkzeugprüfung", MaintenanceBasis.Strokes, 1000) { LastDoneAt = f.At(0) };
        f.Data.MaintenancePlans.Save(strokes);
        f.Run(f.At(6), f.At(7.5));
        f.Time.Now = f.At(8);

        var status = f.Maintenance.All();
        var hours = status.Single(s => s.Plan.Name == "Schmierung");
        Assert.Equal(1.5, hours.Used, 3);
        Assert.False(hours.Due);
        Assert.Equal(450, status.Single(s => s.Plan.Name == "Werkzeugprüfung").Used, 3);

        f.Run(f.At(8), f.At(9));
        f.Time.Now = f.At(9.5);
        f.Maintenance.CheckDue();
        var task = Assert.Single(f.Tasks.Open(), t => t.Kind == TaskKind.Maintenance);
        Assert.Contains("Schmierung", task.Title);

        f.Maintenance.Done(hours.Plan.Id, null);
        Assert.DoesNotContain(f.Tasks.Open(), t => t.Kind == TaskKind.Maintenance);
        Assert.Equal(0, f.Maintenance.All().Single(s => s.Plan.Name == "Schmierung").Used, 3);
    }
}

public class EnergyTests
{
    [Fact]
    public void Verbrauch_aus_Zaehlerstaenden_mit_Stillstand_und_Zaehlerueberlauf()
    {
        var f = new Fixture();
        f.Data.Channels.Save(new ProcessChannel(Guid.NewGuid(), f.Machine.Id, "Zaehler", "kWh", ChannelKind.EnergyCounter));
        f.Orders.Transition(f.Order.Id, OrderStatus.Production, null);
        f.Run(f.At(6), f.At(8));
        SignalRecord Meter(double hour, double kwh) => new(f.Machine.Id, f.At(hour), SignalKind.Process, kwh) { Channel = "Zaehler" };
        // 5.9 h: Stand vor Beginn; Lauf 6–8 h: +20 kWh; Stillstand 8–9 h: +2 kWh; danach Überlauf auf 3.
        f.Ingest.Ingest(f.Machine.Id, [Meter(5.9, 1000), Meter(7, 1010), Meter(7.9, 1020), Meter(8.5, 1021), Meter(9, 1022), Meter(9.5, 3)]);

        f.Time.Now = f.At(10);
        var r = f.Energy.Consumption(f.Machine.Id, new TimeInterval(f.At(6), f.At(10)));

        Assert.Equal(25, r.TotalKwh, 3);
        Assert.Equal(20, r.ProductiveKwh, 3);
        Assert.Equal(5, r.StandbyKwh, 3);
        Assert.Equal(1200, r.Good);
        Assert.Equal(25.0 / 1200, r.KwhPerGoodPart!.Value, 5);
    }
}

public class PlanningTests
{
    [Fact]
    public void Plantafel_rechnet_Termine_im_Schichtkalender_und_erkennt_Verspaetung()
    {
        var f = new Fixture();
        f.Data.SaveSettings(f.Data.Settings with { PlanningPerformance = 1.0 });
        // FA-1: 1000 Teile × 12 s / 2 = 6.000 s = 1 h 40 min ab 06:00.
        var second = new ProductionOrder(Guid.NewGuid(), f.Machine.PlantId, "FA-2", f.Article.Id, f.Machine.Id, 2400, TimeSpan.FromSeconds(12), 1)
        {
            PlannedSetupMinutes = 20,
            DueDate = f.At(9),
        };
        f.Data.Orders.Save(second);

        var plan = f.Schedule.Plan(f.Machine.Id);

        // FA-2 hat den früheren Termin und kommt zuerst: 20 min Rüsten + 2.400 × 12 s = 8 h 20 min.
        Assert.Equal(2, plan.Count);
        Assert.Equal("FA-2", plan[0].Order.Number);
        Assert.Equal(f.At(6), plan[0].Start);
        Assert.Equal(f.At(6) + TimeSpan.FromMinutes(500), plan[0].End);
        Assert.True(plan[0].Late);
        Assert.Equal(plan[0].End + TimeSpan.FromSeconds(6000), plan[1].End);

        f.Schedule.Move(f.Order.Id, f.Machine.Id, 0);
        Assert.Equal("FA-1", f.Schedule.Queue(f.Machine.Id)[0].Number);
        Assert.False(f.Schedule.Plan(f.Machine.Id).Single(p => p.Order.Number == "FA-1").Late);
    }

    [Fact]
    public void Begonnener_Auftrag_bleibt_auf_seiner_Maschine()
    {
        var f = new Fixture();
        var other = new Machine(Guid.NewGuid(), f.Machine.PlantId, "T02", "Zweite");
        f.Data.Machines.Save(other);
        f.Orders.Transition(f.Order.Id, OrderStatus.Setup, null);

        Assert.Throws<IncludisException>(() => f.Schedule.Move(f.Order.Id, other.Id, 0));
    }
}

public class WorkplaceTests
{
    [Fact]
    public void ERP_Rueckmeldung_beim_Beenden()
    {
        var f = new Fixture();
        f.Data.SaveSettings(f.Data.Settings with { ErpFeedbackMode = ErpFeedbackMode.File, ErpFeedbackTarget = "/tmp/x" });
        f.Orders.Transition(f.Order.Id, OrderStatus.Production, null);
        f.Run(f.At(6), f.At(7));
        f.Time.Now = f.At(7);
        f.Orders.Transition(f.Order.Id, OrderStatus.Finished, null);

        var feedback = Assert.Single(f.Feedback.Pending());
        Assert.Contains("\"order\":\"FA-1\"", feedback.Payload);
        Assert.Contains("\"produced\":600", feedback.Payload);
    }

    [Fact]
    public async Task Etikett_mit_Platzhaltern_drucken()
    {
        var f = new Fixture();
        var template = new LabelTemplate(Guid.NewGuid(), "Behälter", "^XA^FD{Auftrag} {Artikel} {Menge} {Behaelter}^FS^XZ");
        var printer = new LabelPrinter(Guid.NewGuid(), "Halle 1", "10.0.0.9", 9100);
        f.Data.LabelTemplates.Save(template);
        f.Data.LabelPrinters.Save(printer);

        await f.Labels.PrintAsync(template.Id, printer.Id, f.Order.Id, 250, 2, null, CancellationToken.None);

        var sent = Assert.Single(f.LabelTransport.Sent);
        Assert.Equal("^XA^FDFA-1 A1 250 1^FS^XZ^XA^FDFA-1 A1 250 2^FS^XZ", sent.Content);
    }

    [Fact]
    public async Task Zeichnung_hochladen_und_oeffnen()
    {
        var f = new Fixture();
        var doc = await f.Documents.UploadAsync(f.Article.Id, "Zeichnung A1", "a1.pdf", "application/pdf", new MemoryStream([1, 2, 3]), CancellationToken.None);

        Assert.Single(f.Documents.ForArticle(f.Article.Id));
        var opened = f.Documents.Open(doc.Id);
        Assert.NotNull(opened);
        await Assert.ThrowsAsync<IncludisException>(() => f.Documents.UploadAsync(null, "x", "x.exe", "application/octet-stream", new MemoryStream([1]), CancellationToken.None));
    }

    [Fact]
    public void Stammdaten_aus_CSV_importieren()
    {
        var f = new Fixture();

        var machines = f.Import.Import(MasterDataKind.Machines, "Nummer;Name;Gruppe;Kurzstillstand_s\nT01;Neu benannt;Pressen;90\nT05;Fünfte;Pressen;", f.Machine.PlantId);
        var users = f.Import.Import(MasterDataKind.Users, "Login;Name;Personalnummer;RFID;Rolle\nkm;Karl M;2001;AB12;Werker\nxx;X;;;Gibtsnicht", f.Machine.PlantId);

        Assert.Equal(1, machines.Created);
        Assert.Equal(1, machines.Updated);
        Assert.Equal(TimeSpan.FromSeconds(90), f.Data.MachineByNumber("T01")!.ShortStopThreshold);
        Assert.Equal(1, users.Created);
        Assert.Single(users.Errors);
        Assert.NotNull(new AccessService(f.Data).ByPersonnelNumber("2001"));
    }
}

public class InsightTests
{
    [Fact]
    public void Hinweise_nennen_gesunkene_OEE_und_neuen_Stillstandsgrund()
    {
        var f = new Fixture();
        f.Time.Now = f.At(6 - 4 * 24);
        f.Orders.Transition(f.Order.Id, OrderStatus.Production, null);
        // Vier Vergleichstage: 06–14 Uhr durchgehend gelaufen.
        for (var d = -4; d < 0; d++)
        {
            f.Run(f.At(6 + d * 24), f.At(14 + d * 24));
        }

        // Heute: nur bis 10 Uhr gelaufen, dann 4 h „Material fehlt“.
        f.Run(f.At(6), f.At(10));
        f.Downtimes.Assign(f.Machine.Id, new TimeInterval(f.At(10), f.At(14)), f.Reason("MAT").Id, null);
        f.Time.Now = f.At(14);

        var insights = f.Insights.Analyze([f.Machine.Id], new TimeInterval(f.At(6), f.At(14)), 4);

        var first = insights[0];
        Assert.Equal(InsightLevel.High, first.Level);
        Assert.Contains("OEE gesunken", first.Title);
        Assert.Contains("Verfügbarkeit", first.Detail);
        Assert.Contains(insights, i => i.Title.Contains("Material fehlt"));
    }
}
