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

/// <summary>Bündelt alle Speicher einer Installation.</summary>
public sealed class IncludisData(
    IRepository<Plant> plants,
    IRepository<Machine> machines,
    IRepository<Tool> tools,
    IRepository<Article> articles,
    IRepository<DowntimeReason> downtimeReasons,
    IRepository<ScrapReason> scrapReasons,
    IRepository<CalendarDefinition> calendars,
    IRepository<ProductionOrder> orders,
    IRepository<OrderEvent> orderEvents,
    IRepository<ScrapBooking> scrapBookings,
    IRepository<DowntimeAssignment> downtimeAssignments,
    IRepository<User> users,
    IRepository<Role> roles,
    IRepository<RoleAssignment> roleAssignments,
    IRepository<SystemSettings> settings,
    ISignalStore signals)
{
    public IRepository<Plant> Plants { get; } = plants;

    public IRepository<Machine> Machines { get; } = machines;

    public IRepository<Tool> Tools { get; } = tools;

    public IRepository<Article> Articles { get; } = articles;

    public IRepository<DowntimeReason> DowntimeReasons { get; } = downtimeReasons;

    public IRepository<ScrapReason> ScrapReasons { get; } = scrapReasons;

    public IRepository<CalendarDefinition> Calendars { get; } = calendars;

    public IRepository<ProductionOrder> Orders { get; } = orders;

    public IRepository<OrderEvent> OrderEvents { get; } = orderEvents;

    public IRepository<ScrapBooking> ScrapBookings { get; } = scrapBookings;

    public IRepository<DowntimeAssignment> DowntimeAssignments { get; } = downtimeAssignments;

    public IRepository<User> Users { get; } = users;

    public IRepository<Role> Roles { get; } = roles;

    public IRepository<RoleAssignment> RoleAssignments { get; } = roleAssignments;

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
