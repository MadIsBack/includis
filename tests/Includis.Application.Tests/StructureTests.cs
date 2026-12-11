using System.Net;
using System.Text.Json.Nodes;
using Includis.Core.Domain;
using Includis.Core.Time;
using Includis.Infrastructure;

namespace Includis.Application.Tests;

public class GroupTests
{
    [Fact]
    public void Gruppen_sind_hierarchisch_und_frei_zusammengestellt()
    {
        var f = new Fixture();
        var plant = f.Machine.PlantId;
        var m2 = new Machine(Guid.NewGuid(), plant, "T02", "Zweite");
        f.Data.Machines.Save(m2);
        var halle = f.Groups.Save(new MachineGroup(Guid.NewGuid(), plant, "Halle"));
        var pressen = f.Groups.Save(new MachineGroup(Guid.NewGuid(), plant, "Pressen") { ParentId = halle.Id, MachineIds = [f.Machine.Id] });
        var engpass = f.Groups.Save(new MachineGroup(Guid.NewGuid(), plant, "Engpass") { MachineIds = [f.Machine.Id, m2.Id] });

        Assert.Equal(["T01"], f.Groups.MachinesOf(halle.Id).Select(m => m.Number));
        Assert.Equal(["T01", "T02"], f.Groups.MachinesOf(engpass.Id).Select(m => m.Number));
        Assert.True(f.Groups.GroupsOf(f.Machine.Id).SetEquals([halle.Id, pressen.Id, engpass.Id]));
        Assert.Equal("Halle › Pressen", f.Groups.Path(pressen.Id));
        Assert.True(f.Groups.InScope(f.Machine.Id, [], [halle.Id]));
        Assert.False(f.Groups.InScope(m2.Id, [], [halle.Id]));
    }

    [Fact]
    public void Kreis_in_der_Hierarchie_wird_abgelehnt_und_Loeschen_hebt_Kinder_an()
    {
        var f = new Fixture();
        var plant = f.Machine.PlantId;
        var a = f.Groups.Save(new MachineGroup(Guid.NewGuid(), plant, "A"));
        var b = f.Groups.Save(new MachineGroup(Guid.NewGuid(), plant, "B") { ParentId = a.Id });
        var c = f.Groups.Save(new MachineGroup(Guid.NewGuid(), plant, "C") { ParentId = b.Id });

        Assert.Throws<IncludisException>(() => f.Groups.Save(a with { ParentId = c.Id }));

        f.Groups.Delete(b.Id);
        Assert.Equal(a.Id, f.Data.Groups.Get(c.Id)!.ParentId);
    }
}

public class SpecTests
{
    [Fact]
    public void Spezifischste_Vorgabe_gewinnt_je_Wert()
    {
        var f = new Fixture();
        var group = f.Groups.Save(new MachineGroup(Guid.NewGuid(), f.Machine.PlantId, "G") { MachineIds = [f.Machine.Id] });
        f.Data.Specs.Save(new ProductionSpec(Guid.NewGuid()) { GroupId = group.Id, TargetCycle = TimeSpan.FromSeconds(20), SetupMinutes = 30 });
        f.Data.Specs.Save(new ProductionSpec(Guid.NewGuid()) { ArticleId = f.Article.Id, MachineId = f.Machine.Id, TargetCycle = TimeSpan.FromSeconds(9) });
        f.Data.Specs.Save(new ProductionSpec(Guid.NewGuid()) { ToolId = f.Tool.Id, Multiplier = 4 });

        var r = f.Specs.Resolve(f.Article.Id, f.Tool.Id, f.Machine.Id);

        Assert.Equal(TimeSpan.FromSeconds(9), r.TargetCycle);
        Assert.Equal(4, r.Multiplier);
        Assert.Equal(30, r.SetupMinutes);

        // Ohne Vorgaben: Artikel-Takt und Werkzeug-Multiplikator.
        var other = f.Specs.Resolve(f.Article.Id, null, Guid.NewGuid());
        Assert.Equal(TimeSpan.FromSeconds(12), other.TargetCycle);
        Assert.Equal(1, other.Multiplier);
    }

    [Fact]
    public void Neuer_Auftrag_uebernimmt_Fertigungsdaten()
    {
        var f = new Fixture();
        f.Data.Specs.Save(new ProductionSpec(Guid.NewGuid()) { ArticleId = f.Article.Id, ToolId = f.Tool.Id, TargetCycle = TimeSpan.FromSeconds(10), Multiplier = 3, SetupMinutes = 25 });

        var order = f.Orders.Create(new ProductionOrder(Guid.NewGuid(), f.Machine.PlantId, "FA-9", f.Article.Id, f.Machine.Id, 500, TimeSpan.Zero, 0) { ToolId = f.Tool.Id }, f.Specs);

        Assert.Equal(TimeSpan.FromSeconds(10), order.TargetCycle);
        Assert.Equal(3, order.Multiplier);
        Assert.Equal(25, order.PlannedSetupMinutes);
    }

    [Fact]
    public void Prozessgrenzen_der_Kombination_gelten_in_der_Ueberwachung()
    {
        var f = new Fixture();
        f.Data.Channels.Save(new ProcessChannel(Guid.NewGuid(), f.Machine.Id, "Temperatur", "°C", ChannelKind.Process) { Min = 180, Max = 225 });
        f.Data.Specs.Save(new ProductionSpec(Guid.NewGuid()) { ArticleId = f.Article.Id, ProcessLimits = [new ProcessLimit("Temperatur", 200, 210)] });

        // Ohne laufenden Auftrag gelten die Kanalgrenzen: 215 ist in Ordnung.
        f.Ingest.Ingest(f.Machine.Id, [new SignalRecord(f.Machine.Id, f.At(6.1), SignalKind.Process, 215) { Channel = "Temperatur" }]);
        Assert.Empty(f.Tasks.Open());

        // Mit Auftrag für den Artikel gilt 200–210: 215 ist eine Verletzung.
        f.Orders.Transition(f.Order.Id, OrderStatus.Production, null);
        f.Ingest.Ingest(f.Machine.Id, [new SignalRecord(f.Machine.Id, f.At(6.2), SignalKind.Process, 215) { Channel = "Temperatur" }]);
        Assert.Single(f.Tasks.Open(), t => t.Kind == TaskKind.ProcessLimit);
    }
}

public class ReasonScopeTests
{
    [Fact]
    public void Gruende_gelten_nur_fuer_zugeordnete_Maschinen_und_Gruppen()
    {
        var f = new Fixture();
        var other = new Machine(Guid.NewGuid(), f.Machine.PlantId, "T02", "Andere");
        f.Data.Machines.Save(other);
        var group = f.Groups.Save(new MachineGroup(Guid.NewGuid(), f.Machine.PlantId, "Pressen") { MachineIds = [f.Machine.Id] });
        f.Data.DowntimeReasons.Save(new DowntimeReason(Guid.NewGuid(), "WBR", "Werkzeugbruch", DowntimeStatus.Unplanned) { GroupIds = [group.Id] });
        f.Data.ScrapReasons.Save(new ScrapReason(Guid.NewGuid(), "GRAT", "Grat") { MachineIds = [other.Id] });

        Assert.Contains(f.Reasons.DowntimeReasonsFor(f.Machine.Id), r => r.Code == "WBR");
        Assert.DoesNotContain(f.Reasons.DowntimeReasonsFor(other.Id), r => r.Code == "WBR");
        Assert.Contains(f.Reasons.ScrapReasonsFor(other.Id), r => r.Code == "GRAT");
        Assert.DoesNotContain(f.Reasons.ScrapReasonsFor(f.Machine.Id), r => r.Code == "GRAT");

        // Allgemeine Gründe (ohne Zuordnung) gelten überall; Rüsten und „ungebucht“ sind nicht wählbar.
        Assert.Contains(f.Reasons.DowntimeReasonsFor(other.Id), r => r.Code == "STO");
        Assert.DoesNotContain(f.Reasons.DowntimeReasonsFor(other.Id), r => r.IsSetup || r.IsUnbookedDefault);
    }
}

public class ManualWorkplaceTests
{
    private static (Fixture F, Machine H1, Machine H2, ProductionOrder Order) Setup()
    {
        var f = new Fixture();
        var h1 = new Machine(Guid.NewGuid(), f.Machine.PlantId, "H01", "Montage 1") { Kind = WorkplaceKind.Manual };
        var h2 = new Machine(Guid.NewGuid(), f.Machine.PlantId, "H02", "Montage 2") { Kind = WorkplaceKind.Manual };
        f.Data.Machines.Save(h1);
        f.Data.Machines.Save(h2);
        var order = new ProductionOrder(Guid.NewGuid(), f.Machine.PlantId, "FA-M", f.Article.Id, h1.Id, 200, TimeSpan.FromSeconds(60), 1);
        f.Data.Orders.Save(order);
        return (f, h1, h2, order);
    }

    [Fact]
    public void Auftrag_laeuft_auf_mehreren_Handarbeitsplaetzen_zugleich()
    {
        var (f, h1, h2, order) = Setup();

        f.Orders.Transition(order.Id, OrderStatus.Production, null, machineId: h1.Id);
        Assert.Contains(f.Orders.OpenOrders(h2.Id), o => o.Id == order.Id);
        f.Orders.Transition(order.Id, OrderStatus.Production, null, machineId: h2.Id);

        Assert.Equal(order.Id, f.Orders.ActiveOrder(h1.Id)!.Id);
        Assert.Equal(order.Id, f.Orders.ActiveOrder(h2.Id)!.Id);
        Assert.Equal(2, f.Orders.ActiveWorkplaces(order.Id).Count);

        // Beenden an H01 meldet nur diesen Platz ab; der Auftrag läuft an H02 weiter.
        f.Time.Now = f.At(7);
        f.Orders.Transition(order.Id, OrderStatus.Finished, null, machineId: h1.Id);
        Assert.Equal(OrderStatus.Production, f.Data.Orders.Get(order.Id)!.Status);
        Assert.Null(f.Orders.ActiveOrder(h1.Id));

        f.Orders.Transition(order.Id, OrderStatus.Finished, null, machineId: h2.Id);
        Assert.Equal(OrderStatus.Finished, f.Data.Orders.Get(order.Id)!.Status);
    }

    [Fact]
    public void Auftragsmengen_zaehlen_ueber_alle_Handarbeitsplaetze()
    {
        var (f, h1, h2, order) = Setup();
        f.Orders.Transition(order.Id, OrderStatus.Production, null, machineId: h1.Id);
        f.Orders.Transition(order.Id, OrderStatus.Production, null, machineId: h2.Id);
        f.Time.Now = f.At(7);
        f.Orders.BookQuantity(order.Id, h1.Id, 30, null);
        f.Orders.BookQuantity(order.Id, h2.Id, 20, null);

        var k = f.Kpis.ForOrder(order.Id);

        Assert.Equal(50, k.Quantities.Good);
        Assert.Equal(TimeSpan.FromHours(2), k.Times!.ActualRunTime);
    }

    [Fact]
    public void Maschinen_koennen_nicht_mitfertigen()
    {
        var (f, _, _, order) = Setup();
        f.Orders.Transition(order.Id, OrderStatus.Production, null);

        Assert.Throws<IncludisException>(() => f.Orders.Transition(order.Id, OrderStatus.Production, null, machineId: f.Machine.Id));
    }

    [Fact]
    public void Kennzahlen_am_Handarbeitsplatz_aus_Produktionszeit_und_Mengenmeldung()
    {
        var (f, h1, _, order) = Setup();
        f.Orders.Transition(order.Id, OrderStatus.Production, null, machineId: h1.Id);
        f.Time.Now = f.At(7);
        f.Orders.BookQuantity(order.Id, h1.Id, 50, null);
        f.Time.Now = f.At(8);

        var k = f.Kpis.Calculate(h1.Id, new TimeInterval(f.At(6), f.At(8)));

        Assert.Equal(TimeSpan.FromHours(2), k.ActualRunTime);
        Assert.Equal(50, k.Produced);
        Assert.Equal(50.0 * 60 / 7200, k.Performance!.Value, 6);
        Assert.True(f.Orders.RunningState(h1).Running);
    }
}

public class NotificationTests
{
    [Fact]
    public void Regeln_filtern_nach_Anlass_und_Gruppe()
    {
        var f = new Fixture();
        var other = new Machine(Guid.NewGuid(), f.Machine.PlantId, "T02", "Andere");
        f.Data.Machines.Save(other);
        var group = f.Groups.Save(new MachineGroup(Guid.NewGuid(), f.Machine.PlantId, "Pressen") { MachineIds = [f.Machine.Id] });
        foreach (var r in f.Data.NotificationRules.All())
        {
            f.Data.NotificationRules.Delete(r.Id);
        }

        var channel = f.Data.NotificationChannels.All()[0];
        f.Data.NotificationRules.Save(new NotificationRule(Guid.NewGuid(), "Pressen")
        {
            Events = [NotificationEvent.ProcessLimit],
            GroupIds = [group.Id],
            Targets = [new NotificationTarget(channel.Id, "pressen@example.com")],
        });

        f.Notifications.Publish("a", new Notification(NotificationEvent.ProcessLimit, f.Machine.Id, "Temperatur", "x"));
        f.Notifications.Publish("b", new Notification(NotificationEvent.ProcessLimit, other.Id, "Temperatur", "x"));
        f.Notifications.Publish("c", new Notification(NotificationEvent.UnbookedDowntime, f.Machine.Id, "Stillstand", "x"));
        f.Notifications.Publish("a", new Notification(NotificationEvent.ProcessLimit, f.Machine.Id, "Temperatur", "x"));

        var sent = Assert.Single(f.Sender.Notifications);
        Assert.Equal("pressen@example.com", sent.Address);
        Assert.Equal("T01: Temperatur", sent.Notification.Subject);
        Assert.Single(f.Notifications.Log(), e => e.Success);
    }

    [Fact]
    public async Task Teams_und_WhatsApp_senden_das_erwartete_Format()
    {
        var handler = new CapturingHandler();
        var http = new NotifyHttp(new HttpClient(handler));
        var n = new Notification(NotificationEvent.UnbookedDowntime, null, "M01: Stillstand", "seit 10:00");

        await new TeamsTransport(http).SendAsync(new NotificationChannel(Guid.NewGuid(), "Teams", NotificationChannelKind.Teams) { Url = "https://teams.example/hook" }, string.Empty, n, CancellationToken.None);
        var teams = JsonNode.Parse(handler.Bodies[^1])!;
        Assert.Equal("AdaptiveCard", teams["attachments"]![0]!["content"]!["type"]!.GetValue<string>());
        Assert.Equal("https://teams.example/hook", handler.Urls[^1]);

        await new WhatsAppTransport(http).SendAsync(new NotificationChannel(Guid.NewGuid(), "WA", NotificationChannelKind.WhatsApp) { Url = "123", Token = "t", Sender = "includis_alarm" }, "+49 170 1234567", n, CancellationToken.None);
        var wa = JsonNode.Parse(handler.Bodies[^1])!;
        Assert.Equal("https://graph.facebook.com/v21.0/123/messages", handler.Urls[^1]);
        Assert.Equal("491701234567", wa["to"]!.GetValue<string>());
        Assert.Equal("includis_alarm", wa["template"]!["name"]!.GetValue<string>());

        await new SmsTransport(http).SendAsync(new NotificationChannel(Guid.NewGuid(), "SMS", NotificationChannelKind.Sms) { Url = "https://sms.example/send?to={to}&msg={text}" }, "+4917012", n, CancellationToken.None);
        Assert.StartsWith("https://sms.example/send?to=%2B4917012&msg=M01", handler.Urls[^1]);

        handler.Status = HttpStatusCode.Unauthorized;
        await Assert.ThrowsAsync<IncludisException>(() => new PushTransport(http).SendAsync(new NotificationChannel(Guid.NewGuid(), "Push", NotificationChannelKind.Push), "includis", n, CancellationToken.None));
    }

    private sealed class CapturingHandler : HttpMessageHandler
    {
        public List<string> Urls { get; } = [];

        public List<string> Bodies { get; } = [];

        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Urls.Add(request.RequestUri!.ToString());
            Bodies.Add(request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken));
            return new HttpResponseMessage(Status) { Content = new StringContent("{}") };
        }
    }
}

public class ReportTests
{
    [Fact]
    public async Task Bericht_mit_Tabellen_und_CSV_wird_nach_Zeitplan_versendet()
    {
        var f = new Fixture();
        f.Orders.Transition(f.Order.Id, OrderStatus.Production, null);
        f.Run(f.At(6), f.At(13));
        f.Time.Now = f.At(30.6); // nächster Tag 06:36 UTC

        var sub = new ReportSubscription(Guid.NewGuid(), "Tagesbericht")
        {
            Kinds = [ReportKind.Oee, ReportKind.Downtimes, ReportKind.Orders],
            Period = ReportPeriod.Yesterday,
            Schedule = ReportSchedule.Daily,
            SendAt = new TimeOnly(6, 30),
            Recipients = ["leitung@example.com"],
            LastSentAt = f.At(6),
        };
        f.Data.Reports.Save(sub);

        var period = f.Reports.PeriodFor(sub, f.Time.GetUtcNow());
        Assert.Equal(new TimeInterval(f.At(6), f.At(30)), period);

        var report = f.Reports.Build(sub, period);
        Assert.Contains("T01", report.Html);
        Assert.Contains("FA-1", report.Html);
        Assert.Equal(3, report.Attachments.Count);
        Assert.StartsWith("Maschine;Name;Plankapazität h", System.Text.Encoding.UTF8.GetString(report.Attachments[0].Content).TrimStart('﻿'));

        Assert.Equal(1, await f.Reports.SendDueAsync(CancellationToken.None));
        Assert.Equal(0, await f.Reports.SendDueAsync(CancellationToken.None));
        var mail = Assert.Single(f.Sender.Mails);
        Assert.Equal(["leitung@example.com"], mail.To);
        Assert.NotNull(mail.HtmlBody);
    }
}
