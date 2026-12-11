using Includis.Application;
using Includis.Calendar;
using Includis.Core.Domain;
using Includis.Infrastructure;

namespace Includis.Application.Tests;

/// <summary>Einstellbare Uhr für Tests.</summary>
internal sealed class ManualTime(DateTimeOffset start) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = start;

    public override DateTimeOffset GetUtcNow() => Now.ToUniversalTime();

    public void Advance(TimeSpan by) => Now += by;
}

internal sealed class FakeLabelTransport : ILabelTransport
{
    public List<(LabelPrinter Printer, string Content)> Sent { get; } = [];

    public Task SendAsync(LabelPrinter printer, string content, CancellationToken cancellationToken)
    {
        Sent.Add((printer, content));
        return Task.CompletedTask;
    }
}

internal sealed class MemoryDocumentStore : IDocumentStore
{
    private readonly Dictionary<Guid, byte[]> _files = [];

    public async Task SaveAsync(Guid id, Stream content, CancellationToken cancellationToken)
    {
        using var ms = new MemoryStream();
        await content.CopyToAsync(ms, cancellationToken);
        _files[id] = ms.ToArray();
    }

    public Stream? Open(Guid id) => _files.TryGetValue(id, out var b) ? new MemoryStream(b) : null;

    public void Delete(Guid id) => _files.Remove(id);
}

/// <summary>Sammelt Benachrichtigungen (als E-Mail-Versandweg) und E-Mails (Berichte).</summary>
internal sealed class CollectingSender : INotificationTransport, IMailSender
{
    public List<string> Subjects { get; } = [];

    public List<(string Address, Notification Notification)> Notifications { get; } = [];

    public List<MailMessageData> Mails { get; } = [];

    public NotificationChannelKind Kind => NotificationChannelKind.Email;

    public bool IsConfigured => true;

    public Task SendAsync(NotificationChannel channel, string address, Notification notification, CancellationToken cancellationToken)
    {
        Subjects.Add(notification.Subject);
        Notifications.Add((address, notification));
        return Task.CompletedTask;
    }

    public Task SendAsync(MailMessageData message, CancellationToken cancellationToken)
    {
        Mails.Add(message);
        return Task.CompletedTask;
    }
}

/// <summary>
/// Testaufbau: ein Werk in UTC mit Standard-Schichtmodell, eine Maschine, ein Werkzeug, ein Auftrag.
/// Die Uhr startet am 10.12.2026 um 06:00 UTC (Beginn der Frühschicht).
/// </summary>
internal sealed class Fixture
{
    public Fixture()
    {
        Time = new ManualTime(new DateTimeOffset(2026, 12, 10, 6, 0, 0, TimeSpan.Zero));
        Data = TestDatabase.Create(Time) ?? IncludisDataFactory.InMemory();
        Sender = new CollectingSender();
        Seed.EnsureBaseData(Data, "geheim", demo: false);

        var plant = new Plant(Guid.NewGuid(), "T", "Testwerk", "UTC");
        Data.Plants.Save(plant);
        Data.Calendars.Save(CalendarDefinition.Standard(Guid.NewGuid(), plant.Id));
        Machine = new Machine(Guid.NewGuid(), plant.Id, "T01", "Testpresse");
        Data.Machines.Save(Machine);
        Tool = new Tool(Guid.NewGuid(), plant.Id, "WZ", "Werkzeug", 2) { ToolLifeStrokes = 100 };
        Data.Tools.Save(Tool);
        Article = new Article(Guid.NewGuid(), plant.Id, "A1", "Artikel", TimeSpan.FromSeconds(12));
        Data.Articles.Save(Article);
        Order = new ProductionOrder(Guid.NewGuid(), plant.Id, "FA-1", Article.Id, Machine.Id, 1000, TimeSpan.FromSeconds(12), 2) { ToolId = Tool.Id };
        Data.Orders.Save(Order);
        var mail = new NotificationChannel(Guid.NewGuid(), "E-Mail", NotificationChannelKind.Email);
        Data.NotificationChannels.Save(mail);
        Data.NotificationRules.Save(new NotificationRule(Guid.NewGuid(), "Leitung")
        {
            Events = [.. NotificationService.AllEvents],
            Targets = [new NotificationTarget(mail.Id, "leitung@example.com")],
        });

        Groups = new GroupService(Data);
        Specs = new SpecService(Data, Groups);
        Reasons = new ReasonService(Data, Groups);
        Notifications = new NotificationService(Data, Groups, [Sender], Time);
        Orders = new OrderService(Data, Time);
        Kpis = new KpiService(Data, Orders, Time);
        Alerts = new AlertService(Data, Notifications, Time);
        Tasks = new TaskService(Data, Time);
        Monitoring = new MonitoringService(Data, Tasks, Alerts, Orders, Specs);
        Ingest = new SignalIngestService(Data, Orders, Alerts, Monitoring);
        Maintenance = new MaintenanceService(Data, Tasks, Alerts, Orders, Time);
        Energy = new EnergyService(Data, Kpis, Orders);
        Schedule = new ScheduleService(Data, Orders, Kpis, Time);
        Feedback = new ErpFeedbackService(Data, Kpis, Orders, Time);
        LabelTransport = new FakeLabelTransport();
        Labels = new LabelService(Data, LabelTransport, Time);
        Documents = new DocumentService(Data, new MemoryDocumentStore(), Time);
        Import = new MasterDataImportService(Data);
        Downtimes = new DowntimeService(Data, Orders, Time);
        Insights = new InsightService(Data, Kpis, Downtimes);
        Status = new MachineStatusService(Data, Orders, Kpis, new ToolLifeService(Data), Time);
        Reports = new ReportService(Data, Groups, Kpis, Downtimes, Energy, Orders, Sender, Time);
    }

    public GroupService Groups { get; }

    public SpecService Specs { get; }

    public ReasonService Reasons { get; }

    public NotificationService Notifications { get; }

    public ReportService Reports { get; }

    public IncludisData Data { get; }

    public ManualTime Time { get; }

    public CollectingSender Sender { get; }

    public Machine Machine { get; }

    public Tool Tool { get; }

    public Article Article { get; }

    public ProductionOrder Order { get; }

    public OrderService Orders { get; }

    public KpiService Kpis { get; }

    public AlertService Alerts { get; }

    public SignalIngestService Ingest { get; }

    public TaskService Tasks { get; }

    public MonitoringService Monitoring { get; }

    public MaintenanceService Maintenance { get; }

    public EnergyService Energy { get; }

    public ScheduleService Schedule { get; }

    public ErpFeedbackService Feedback { get; }

    public FakeLabelTransport LabelTransport { get; }

    public LabelService Labels { get; }

    public DocumentService Documents { get; }

    public MasterDataImportService Import { get; }

    public InsightService Insights { get; }

    public DowntimeService Downtimes { get; }

    public MachineStatusService Status { get; }

    public DateTimeOffset At(double hour) => new DateTimeOffset(2026, 12, 10, 0, 0, 0, TimeSpan.Zero).AddHours(hour);

    public DowntimeReason Reason(string code) => Data.DowntimeReasons.All().Single(r => r.Code == code);

    /// <summary>Simuliert einen Lauf: „läuft“ an, alle <paramref name="cycleSeconds"/> ein Hub, am Ende „läuft“ aus.</summary>
    public void Run(DateTimeOffset from, DateTimeOffset to, double cycleSeconds = 12)
    {
        var signals = new List<SignalRecord> { new(Machine.Id, from, SignalKind.Running, 1) };
        for (var t = from.AddSeconds(cycleSeconds); t <= to; t = t.AddSeconds(cycleSeconds))
        {
            // Der Takt endet kurz vor dem Rasterzeitpunkt, damit Statuswechsel genau auf dem Raster liegen können.
            var end = t.AddMilliseconds(-1);
            signals.Add(new SignalRecord(Machine.Id, end, SignalKind.CycleTime, cycleSeconds));
            signals.Add(new SignalRecord(Machine.Id, end, SignalKind.Stroke, 1));
        }

        signals.Add(new SignalRecord(Machine.Id, to, SignalKind.Running, 0));
        Ingest.Ingest(Machine.Id, signals);
    }
}
