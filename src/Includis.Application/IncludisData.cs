using Includis.Calendar;
using Includis.Core.Domain;
using Includis.Core.Security;

namespace Includis.Application;

/// <summary>Wie ungebuchte Stillstände geführt werden.</summary>
public enum UnbookedDowntimeMode
{
    /// <summary>Ein eigener Standardgrund wird automatisch gebucht (wie in 8.5).</summary>
    StandardReason,

    /// <summary>Der Stillstand bleibt ohne Grund.</summary>
    NoReason,
}

/// <summary>Systemeinstellungen einer Installation.</summary>
public sealed record SystemSettings(Guid Id) : IEntity
{
    public static readonly Guid SingletonId = new("00000000-0000-0000-0000-000000000001");

    public Kpi.ScrapMode ScrapMode { get; init; } = Kpi.ScrapMode.Booked;

    public UnbookedDowntimeMode UnbookedDowntimeMode { get; init; } = UnbookedDowntimeMode.StandardReason;

    /// <summary>
    /// Mustern geht negativ in die OEE ein: Stillstände beim Mustern senken die Verfügbarkeit, die Laufzeit zählt ohne
    /// Produktion. Aus (Standard): Musterzeit ist aus Plankapazität und Laufzeit herausgerechnet.
    /// </summary>
    public bool SamplingInOee { get; init; }

    /// <summary>Benachrichtigung, wenn ein Stillstand länger als so viele Minuten ungebucht bleibt; 0 = aus.</summary>
    public int UnbookedDowntimeAlertMinutes { get; init; } = 30;

    public string DefaultLanguage { get; init; } = "de";

    /// <summary>Anmeldung am Werkstatt-Terminal, zentral für alle Terminals festgelegt.</summary>
    public TerminalLoginMode TerminalLogin { get; init; } = TerminalLoginMode.PersonnelNumber;

    /// <summary>Erwartete Leistung für die Plantafel (0,85 = 85 % des Soll-Takts).</summary>
    public double PlanningPerformance { get; init; } = 0.85;

    /// <summary>Nach so vielen Takten außerhalb der Toleranz in Folge entsteht eine Aufgabe; 0 = aus.</summary>
    public int CycleToleranceTaskCount { get; init; } = 5;

    public ErpFeedbackMode ErpFeedbackMode { get; init; } = ErpFeedbackMode.Off;

    /// <summary>Ordner (Modus Datei) oder Adresse (Modus Webhook) für ERP-Rückmeldungen.</summary>
    public string? ErpFeedbackTarget { get; init; }

    /// <summary>KI-Assistenten dürfen über MCP schreiben (nur mit Schreib-Schlüssel und Bestätigung).</summary>
    public bool AiWriteEnabled { get; init; }
}

public enum ErpFeedbackMode
{
    Off,
    File,
    Webhook,
}

/// <summary>
/// Anmeldung am Werkstatt-Terminal. Wird zentral für die Installation festgelegt; der Bediener wählt nicht.
/// </summary>
public enum TerminalLoginMode
{
    /// <summary>Nur Personalnummer.</summary>
    PersonnelNumber,

    /// <summary>Ausweis (RFID-Code vom Leser).</summary>
    Badge,

    /// <summary>Benutzername und Kennwort.</summary>
    Password,

    /// <summary>Ohne Anmeldung: Buchungen ohne Person, alle Werkstatt-Tätigkeiten erlaubt.</summary>
    None,
}

/// <summary>Liefert den Speicher je Entitätstyp (Dateien, Arbeitsspeicher, später EF Core).</summary>
public interface IRepositoryFactory
{
    IRepository<T> For<T>()
        where T : class, IEntity;
}

/// <summary>Bündelt alle Speicher einer Installation.</summary>
public sealed class IncludisData(IRepositoryFactory repositories, ISignalStore signals, DataChanges changes)
{
    public IncludisData(IRepositoryFactory repositories, ISignalStore signals)
        : this(repositories, signals, new DataChanges())
    {
    }

    /// <summary>Meldet jede Änderung (für Zwischenspeicher wie die Schichtkennzahlen).</summary>
    public DataChanges Changes { get; } = changes;

    private readonly IRepository<SystemSettings> settings = changes.Observe(repositories.For<SystemSettings>());

    public IRepository<Plant> Plants { get; } = changes.Observe(repositories.For<Plant>());

    public IRepository<Machine> Machines { get; } = changes.Observe(repositories.For<Machine>());

    public IRepository<Tool> Tools { get; } = changes.Observe(repositories.For<Tool>());

    public IRepository<ToolReset> ToolResets { get; } = changes.Observe(repositories.For<ToolReset>());

    public IRepository<Article> Articles { get; } = changes.Observe(repositories.For<Article>());

    public IRepository<DowntimeReason> DowntimeReasons { get; } = changes.Observe(repositories.For<DowntimeReason>());

    public IRepository<ScrapReason> ScrapReasons { get; } = changes.Observe(repositories.For<ScrapReason>());

    public IRepository<CalendarDefinition> Calendars { get; } = changes.Observe(repositories.For<CalendarDefinition>());

    public IRepository<ProductionOrder> Orders { get; } = changes.Observe(repositories.For<ProductionOrder>());

    public IRepository<MachineSetup> Setups { get; } = changes.Observe(repositories.For<MachineSetup>());

    public IRepository<MachineMode> Modes { get; } = changes.Observe(repositories.For<MachineMode>());

    public IRepository<OrderEvent> OrderEvents { get; } = changes.Observe(repositories.For<OrderEvent>());

    public IRepository<ScrapBooking> ScrapBookings { get; } = changes.Observe(repositories.For<ScrapBooking>());

    public IRepository<DowntimeAssignment> DowntimeAssignments { get; } = changes.Observe(repositories.For<DowntimeAssignment>());

    public IRepository<User> Users { get; } = changes.Observe(repositories.For<User>());

    public IRepository<Role> Roles { get; } = changes.Observe(repositories.For<Role>());

    public IRepository<RoleAssignment> RoleAssignments { get; } = changes.Observe(repositories.For<RoleAssignment>());

    public IRepository<ProcessChannel> Channels { get; } = changes.Observe(repositories.For<ProcessChannel>());

    public IRepository<ShopfloorTask> Tasks { get; } = changes.Observe(repositories.For<ShopfloorTask>());

    public IRepository<MaintenancePlan> MaintenancePlans { get; } = changes.Observe(repositories.For<MaintenancePlan>());

    public IRepository<LabelTemplate> LabelTemplates { get; } = changes.Observe(repositories.For<LabelTemplate>());

    public IRepository<MachineGroup> Groups { get; } = changes.Observe(repositories.For<MachineGroup>());

    public IRepository<ProductionSpec> Specs { get; } = changes.Observe(repositories.For<ProductionSpec>());

    public IRepository<ProductionBooking> ProductionBookings { get; } = changes.Observe(repositories.For<ProductionBooking>());

    public IRepository<NotificationChannel> NotificationChannels { get; } = changes.Observe(repositories.For<NotificationChannel>());

    public IRepository<NotificationRule> NotificationRules { get; } = changes.Observe(repositories.For<NotificationRule>());

    public IRepository<NotificationLogEntry> NotificationLog { get; } = changes.Observe(repositories.For<NotificationLogEntry>());

    public IRepository<ReportSubscription> Reports { get; } = changes.Observe(repositories.For<ReportSubscription>());

    public IRepository<LabelPrinter> LabelPrinters { get; } = changes.Observe(repositories.For<LabelPrinter>());

    public IRepository<WorkDocument> Documents { get; } = changes.Observe(repositories.For<WorkDocument>());

    public IRepository<ErpFeedback> ErpFeedbacks { get; } = changes.Observe(repositories.For<ErpFeedback>());

    public IRepository<Material> Materials { get; } = changes.Observe(repositories.For<Material>());

    public IRepository<MaterialDelivery> Deliveries { get; } = changes.Observe(repositories.For<MaterialDelivery>());

    public IRepository<MaterialLot> Lots { get; } = changes.Observe(repositories.For<MaterialLot>());

    public ISignalStore Signals { get; } = changes.Observe(signals);

    public IRepository<FeedPoint> FeedPoints { get; } = changes.Observe(repositories.For<FeedPoint>());

    public IRepository<LotFilling> LotFillings { get; } = changes.Observe(repositories.For<LotFilling>());

    public IRepository<MaterialState> MaterialStates { get; } = changes.Observe(repositories.For<MaterialState>());

    public IRepository<Container> Containers { get; } = changes.Observe(repositories.For<Container>());

    public IRepository<KpiSlice> KpiSlices { get; } = changes.Observe(repositories.For<KpiSlice>());

    public SystemSettings Settings => settings.Get(SystemSettings.SingletonId) ?? new SystemSettings(SystemSettings.SingletonId);

    public void SaveSettings(SystemSettings value) => settings.Save(value with { Id = SystemSettings.SingletonId });

    public Machine? MachineByNumber(string number) =>
        Machines.All().FirstOrDefault(m => string.Equals(m.Number, number, StringComparison.OrdinalIgnoreCase));

    public TimeZoneInfo TimeZoneOf(Machine machine)
    {
        var plant = Plants.Get(machine.PlantId);
        return plant is null ? TimeZoneInfo.Utc : TimeZoneInfo.FindSystemTimeZoneById(plant.TimeZoneId);
    }

    /// <summary>Kalender der Maschine: eigener Kalender, sonst der erste Kalender des Werks, sonst Standard.</summary>
    public ProductionCalendar CalendarOf(Machine machine)
    {
        var definition = (machine.CalendarId is { } id ? Calendars.Get(id) : null)
            ?? Calendars.All().FirstOrDefault(c => c.PlantId == machine.PlantId)
            ?? CalendarDefinition.Standard(Guid.Empty, machine.PlantId);
        return definition.ToCalendar(TimeZoneOf(machine));
    }
}
