using Includis.Calendar;
using Includis.Core.Domain;
using Includis.Core.Security;

namespace Includis.Application;

/// <summary>Anmeldung und Prüfung von Tätigkeits-Berechtigungen.</summary>
public sealed class AccessService(IncludisData data)
{
    public User? Login(string login, string password)
    {
        var user = data.Users.All().FirstOrDefault(u => u.IsActive && string.Equals(u.Login, login, StringComparison.OrdinalIgnoreCase));
        return user is not null && PasswordHasher.Verify(password, user.PasswordHash) ? user : null;
    }

    public User? ByRfid(string code) =>
        string.IsNullOrWhiteSpace(code)
            ? null
            : data.Users.All().FirstOrDefault(u => u.IsActive && u.RfidCode == code.Trim());

    public User? ByPersonnelNumber(string number) =>
        string.IsNullOrWhiteSpace(number)
            ? null
            : data.Users.All().FirstOrDefault(u => u.IsActive && u.PersonnelNumber == number.Trim());

    /// <summary>Tätigkeiten, die am Werkstatt-Terminal ohne Anmeldung möglich sind, wenn das erlaubt ist.</summary>
    public static IReadOnlyList<string> TerminalActivities { get; } =
        [Activities.OrderSetup, Activities.OrderStart, Activities.OrderInterrupt, Activities.OrderFinish, Activities.ScrapBook, Activities.DowntimeBook];

    /// <summary>
    /// Anmeldung am Terminal je nach erlaubter Art. Gibt den Benutzer zurück oder <c>null</c>.
    /// </summary>
    public User? TerminalLogin(TerminalLoginMethod method, string identifier, string? password = null)
    {
        var options = data.Settings.TerminalLogin;
        return method switch
        {
            TerminalLoginMethod.Badge when options.Badge => ByRfid(identifier),
            TerminalLoginMethod.Password when options.Password => Login(identifier, password ?? string.Empty),
            TerminalLoginMethod.PersonnelNumber when options.PersonnelNumber => ByPersonnelNumber(identifier),
            _ => null,
        };
    }

    /// <summary>
    /// Berechtigung am Terminal: angemeldeter Benutzer nach seinen Rollen; ohne Anmeldung nur Werkstatt-Tätigkeiten
    /// und nur, wenn der Betrieb ohne Anmeldung erlaubt ist.
    /// </summary>
    public bool CanOnTerminal(User? user, string activity, Guid plantId) =>
        user is not null
            ? Can(user.Id, activity, plantId)
            : data.Settings.TerminalLogin.Anonymous && TerminalActivities.Contains(activity);

    public bool Can(Guid userId, string activity, Guid plantId) =>
        Authorization.IsAllowed(userId, activity, plantId, data.RoleAssignments.All(), data.Roles.All().ToDictionary(r => r.Id));

    public IReadOnlyList<string> ActivitiesOf(Guid userId)
    {
        var roleIds = data.RoleAssignments.All().Where(a => a.UserId == userId).Select(a => a.RoleId).ToHashSet();
        return [.. data.Roles.All().Where(r => roleIds.Contains(r.Id)).SelectMany(r => r.Activities).Distinct()];
    }
}

public enum TerminalLoginMethod
{
    Badge,
    Password,
    PersonnelNumber,
}

/// <summary>Legt beim ersten Start die Grunddaten an.</summary>
public static class Seed
{
    /// <summary>Grunddaten und Administrator. Gibt das Startkennwort zurück, wenn ein Administrator angelegt wurde.</summary>
    public static string? EnsureBaseData(IncludisData data, string? adminPassword, bool demo)
    {
        string? createdPassword = null;
        if (data.Plants.All().Count == 0)
        {
            var plant = new Plant(Guid.NewGuid(), "W1", "Werk 1", "Europe/Berlin");
            data.Plants.Save(plant);
            data.Calendars.Save(CalendarDefinition.Standard(Guid.NewGuid(), plant.Id));
        }

        if (data.DowntimeReasons.All().Count == 0)
        {
            data.DowntimeReasons.Save(new DowntimeReason(Guid.NewGuid(), "UNG", "Ungebucht", DowntimeStatus.Unplanned) { IsUnbookedDefault = true });
            data.DowntimeReasons.Save(new DowntimeReason(Guid.NewGuid(), "RUE", "Rüsten", DowntimeStatus.Planned) { Category = "Organisation", IsSetup = true });
            data.DowntimeReasons.Save(new DowntimeReason(Guid.NewGuid(), "WAR", "Geplante Wartung", DowntimeStatus.Planned) { Category = "Technik" });
            data.DowntimeReasons.Save(new DowntimeReason(Guid.NewGuid(), "STO", "Störung Maschine", DowntimeStatus.Unplanned) { Category = "Technik" });
            data.DowntimeReasons.Save(new DowntimeReason(Guid.NewGuid(), "WKZ", "Störung Werkzeug", DowntimeStatus.Unplanned) { Category = "Technik" });
            data.DowntimeReasons.Save(new DowntimeReason(Guid.NewGuid(), "MAT", "Material fehlt", DowntimeStatus.Unplanned) { Category = "Organisation" });
            data.DowntimeReasons.Save(new DowntimeReason(Guid.NewGuid(), "PER", "Kein Personal", DowntimeStatus.Unplanned) { Category = "Organisation" });
            data.DowntimeReasons.Save(new DowntimeReason(Guid.NewGuid(), "AM", "Auftragsmangel", DowntimeStatus.Unplanned) { IsOrderShortage = true, Category = "Organisation" });
        }

        if (data.ScrapReasons.All().Count == 0)
        {
            data.ScrapReasons.Save(new ScrapReason(Guid.NewGuid(), "MASS", "Maßabweichung"));
            data.ScrapReasons.Save(new ScrapReason(Guid.NewGuid(), "OBER", "Oberflächenfehler"));
            data.ScrapReasons.Save(new ScrapReason(Guid.NewGuid(), "MAT", "Materialfehler"));
        }

        if (data.Roles.All().Count == 0)
        {
            data.Roles.Save(new Role(Guid.NewGuid(), "Administrator", [.. Activities.All]));
            data.Roles.Save(new Role(Guid.NewGuid(), "Werker",
                [Activities.OrderSetup, Activities.OrderStart, Activities.OrderInterrupt, Activities.OrderFinish, Activities.ScrapBook, Activities.DowntimeBook]));
            data.Roles.Save(new Role(Guid.NewGuid(), "Schichtleiter",
                [Activities.OrderSetup, Activities.OrderStart, Activities.OrderInterrupt, Activities.OrderFinish, Activities.ScrapBook,
                 Activities.DowntimeBook, Activities.OrderEdit, Activities.ReportsView, Activities.ToolReset]));
            data.Roles.Save(new Role(Guid.NewGuid(), "Auswertung", [Activities.ReportsView]));
        }

        if (data.Users.All().Count == 0)
        {
            createdPassword = string.IsNullOrWhiteSpace(adminPassword) ? Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(9)) : adminPassword;
            var admin = new User(Guid.NewGuid(), "admin", "Administrator") { PasswordHash = PasswordHasher.Hash(createdPassword) };
            data.Users.Save(admin);
            var adminRole = data.Roles.All().First(r => r.Name == "Administrator");
            data.RoleAssignments.Save(new RoleAssignment(Guid.NewGuid(), admin.Id, adminRole.Id, []));
        }

        if (demo && data.Machines.All().Count == 0)
        {
            var plant = data.Plants.All()[0];
            var m1 = new Machine(Guid.NewGuid(), plant.Id, "M01", "Presse 1") { Group = "Pressen" };
            var m2 = new Machine(Guid.NewGuid(), plant.Id, "M02", "Presse 2") { Group = "Pressen" };
            data.Machines.Save(m1);
            data.Machines.Save(m2);
            var tool = new Tool(Guid.NewGuid(), plant.Id, "WZ-100", "Folgeverbundwerkzeug Halter", 2) { ToolLifeStrokes = 50_000 };
            data.Tools.Save(tool);
            var article = new Article(Guid.NewGuid(), plant.Id, "4711-01", "Halter links", TimeSpan.FromSeconds(12));
            data.Articles.Save(article);
            data.Orders.Save(new ProductionOrder(Guid.NewGuid(), plant.Id, "FA-1001", article.Id, m1.Id, 5000, TimeSpan.FromSeconds(12), 2) { ToolId = tool.Id, Operation = "10" });
            data.Orders.Save(new ProductionOrder(Guid.NewGuid(), plant.Id, "FA-1002", article.Id, m2.Id, 3000, TimeSpan.FromSeconds(12), 2) { Operation = "10" });

            foreach (var m in new[] { m1, m2 })
            {
                data.Channels.Save(new ProcessChannel(Guid.NewGuid(), m.Id, "Temperatur", "°C", ChannelKind.Process) { Min = 180, Max = 225 });
                data.Channels.Save(new ProcessChannel(Guid.NewGuid(), m.Id, "Energie", "kWh", ChannelKind.EnergyCounter));
                data.MaintenancePlans.Save(new MaintenancePlan(Guid.NewGuid(), m.Id, "Schmierung", MaintenanceBasis.RunHours, 40) { LastDoneAt = DateTimeOffset.UtcNow });
            }

            data.LabelTemplates.Save(new LabelTemplate(Guid.NewGuid(), "Behälteretikett", LabelService.ExampleZpl));
            data.LabelPrinters.Save(new LabelPrinter(Guid.NewGuid(), "Drucker Halle 1", "192.168.0.50", 9100));

            var werker = new User(Guid.NewGuid(), "werker", "Max Werker") { RfidCode = "0001", PersonnelNumber = "1001", PasswordHash = PasswordHasher.Hash("werker") };
            data.Users.Save(werker);
            data.RoleAssignments.Save(new RoleAssignment(Guid.NewGuid(), werker.Id, data.Roles.All().First(r => r.Name == "Werker").Id, []));
        }

        return createdPassword;
    }
}
