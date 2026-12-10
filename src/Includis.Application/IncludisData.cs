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

    /// <summary>E-Mail-Alarm, wenn ein Stillstand länger als so viele Minuten ungebucht bleibt; 0 = aus.</summary>
    public int UnbookedDowntimeAlertMinutes { get; init; } = 30;

    public List<string> AlertRecipients { get; init; } = [];

    public string DefaultLanguage { get; init; } = "de";

    public TerminalLoginOptions TerminalLogin { get; init; } = new();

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

/// <summary>Welche Anmeldearten am Werkstatt-Terminal erlaubt sind.</summary>
public sealed record TerminalLoginOptions
{
    public bool Badge { get; init; } = true;

    public bool Password { get; init; } = true;

    /// <summary>Nur Personalnummer, ohne Kennwort.</summary>
    public bool PersonnelNumber { get; init; } = true;

    /// <summary>Terminal ohne Anmeldung: Buchungen ohne Person, alle Werkstatt-Tätigkeiten erlaubt.</summary>
    public bool Anonymous { get; init; }
}

/// <summary>Liefert den Speicher je Entitätstyp (Dateien, Arbeitsspeicher, später EF Core).</summary>
public interface IRepositoryFactory
{
    IRepository<T> For<T>()
        where T : class, IEntity;
}

/// <summary>Bündelt alle Speicher einer Installation.</summary>
public sealed class IncludisData(IRepositoryFactory repositories, ISignalStore signals)
{
    private readonly IRepository<SystemSettings> settings = repositories.For<SystemSettings>();

    public IRepository<Plant> Plants { get; } = repositories.For<Plant>();

    public IRepository<Machine> Machines { get; } = repositories.For<Machine>();

    public IRepository<Tool> Tools { get; } = repositories.For<Tool>();

    public IRepository<Article> Articles { get; } = repositories.For<Article>();

    public IRepository<DowntimeReason> DowntimeReasons { get; } = repositories.For<DowntimeReason>();

    public IRepository<ScrapReason> ScrapReasons { get; } = repositories.For<ScrapReason>();

    public IRepository<CalendarDefinition> Calendars { get; } = repositories.For<CalendarDefinition>();

    public IRepository<ProductionOrder> Orders { get; } = repositories.For<ProductionOrder>();

    public IRepository<OrderEvent> OrderEvents { get; } = repositories.For<OrderEvent>();

    public IRepository<ScrapBooking> ScrapBookings { get; } = repositories.For<ScrapBooking>();

    public IRepository<DowntimeAssignment> DowntimeAssignments { get; } = repositories.For<DowntimeAssignment>();

    public IRepository<User> Users { get; } = repositories.For<User>();

    public IRepository<Role> Roles { get; } = repositories.For<Role>();

    public IRepository<RoleAssignment> RoleAssignments { get; } = repositories.For<RoleAssignment>();

    public IRepository<ProcessChannel> Channels { get; } = repositories.For<ProcessChannel>();

    public IRepository<ShopfloorTask> Tasks { get; } = repositories.For<ShopfloorTask>();

    public IRepository<MaintenancePlan> MaintenancePlans { get; } = repositories.For<MaintenancePlan>();

    public IRepository<LabelTemplate> LabelTemplates { get; } = repositories.For<LabelTemplate>();

    public IRepository<LabelPrinter> LabelPrinters { get; } = repositories.For<LabelPrinter>();

    public IRepository<WorkDocument> Documents { get; } = repositories.For<WorkDocument>();

    public IRepository<ErpFeedback> ErpFeedbacks { get; } = repositories.For<ErpFeedback>();

    public ISignalStore Signals { get; } = signals;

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
