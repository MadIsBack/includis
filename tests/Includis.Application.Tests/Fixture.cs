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

internal sealed class CollectingSender : INotificationSender
{
    public List<string> Subjects { get; } = [];

    public Task SendAsync(IReadOnlyCollection<string> recipients, string subject, string body, CancellationToken cancellationToken)
    {
        Subjects.Add(subject);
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
        Data = IncludisDataFactory.InMemory();
        Time = new ManualTime(new DateTimeOffset(2026, 12, 10, 6, 0, 0, TimeSpan.Zero));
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
        Data.SaveSettings(Data.Settings with { AlertRecipients = ["leitung@example.com"] });

        Orders = new OrderService(Data, Time);
        Kpis = new KpiService(Data, Orders);
        Alerts = new AlertService(Data, Sender, Time);
        Ingest = new SignalIngestService(Data, Orders, Alerts);
        Downtimes = new DowntimeService(Data, Orders, Time);
        Status = new MachineStatusService(Data, Orders, Kpis, new ToolLifeService(Data), Time);
    }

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
