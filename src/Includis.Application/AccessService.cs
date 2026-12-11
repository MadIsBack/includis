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
    /// Anmeldung am Terminal mit der zentral eingestellten Art. Gibt den Benutzer zurück oder <c>null</c>.
    /// </summary>
    public User? TerminalLogin(string identifier, string? password = null) =>
        data.Settings.TerminalLogin switch
        {
            TerminalLoginMode.Badge => ByRfid(identifier),
            TerminalLoginMode.Password => Login(identifier, password ?? string.Empty),
            TerminalLoginMode.PersonnelNumber => ByPersonnelNumber(identifier),
            _ => null,
        };

    /// <summary>
    /// Berechtigung am Terminal: angemeldeter Benutzer nach seinen Rollen; ohne Anmeldung nur Werkstatt-Tätigkeiten
    /// und nur, wenn der Betrieb ohne Anmeldung erlaubt ist.
    /// </summary>
    public bool CanOnTerminal(User? user, string activity, Guid plantId) =>
        user is not null
            ? Can(user.Id, activity, plantId)
            : data.Settings.TerminalLogin == TerminalLoginMode.None && TerminalActivities.Contains(activity);

    public bool Can(Guid userId, string activity, Guid plantId) =>
        Authorization.IsAllowed(userId, activity, plantId, data.RoleAssignments.All(), data.Roles.All().ToDictionary(r => r.Id));

    public IReadOnlyList<string> ActivitiesOf(Guid userId)
    {
        var roleIds = data.RoleAssignments.All().Where(a => a.UserId == userId).Select(a => a.RoleId).ToHashSet();
        return [.. data.Roles.All().Where(r => roleIds.Contains(r.Id)).SelectMany(r => r.Activities).Distinct()];
    }
}



/// <summary>Legt beim ersten Start die Grunddaten an.</summary>
public static class Seed
{
    /// <summary>Grunddaten und Administrator. Gibt das Startkennwort zurück, wenn ein Administrator angelegt wurde.</summary>
    public static string? EnsureBaseData(IncludisData data, string? adminPassword, bool demo, string? servicePassword = null)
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

        // Gründe für die Betriebsarten (auch in bestehenden Installationen ergänzt).
        var existingCodes = data.DowntimeReasons.All().Select(r => r.Code).ToHashSet();
        void Phase(string code, string name, DowntimeStatus status, MachinePhase phase)
        {
            if (!existingCodes.Contains(code))
            {
                data.DowntimeReasons.Save(new DowntimeReason(Guid.NewGuid(), code, name, status) { Category = "Betriebsart", Phase = phase });
            }
        }

        Phase("RFW", "Rüsten Farbwechsel", DowntimeStatus.Planned, MachinePhase.Setup);
        Phase("RWW", "Rüsten Werkzeugwechsel", DowntimeStatus.Planned, MachinePhase.Setup);
        Phase("ABR", "Abrüsten", DowntimeStatus.Planned, MachinePhase.Teardown);
        Phase("OPT", "Optimieren", DowntimeStatus.Unplanned, MachinePhase.Optimization);
        Phase("MUS", "Mustern", DowntimeStatus.Planned, MachinePhase.Sampling);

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

        // Neue Tätigkeiten aus Updates bekommt die Rolle „Administrator“ automatisch.
        if (data.Roles.All().FirstOrDefault(r => r.Name == "Administrator") is { } adminRoleNow && Activities.All.Except(adminRoleNow.Activities).Any())
        {
            data.Roles.Save(adminRoleNow with { Activities = [.. adminRoleNow.Activities.Union(Activities.All)] });
        }

        if (data.Users.All().Count == 0)
        {
            createdPassword = string.IsNullOrWhiteSpace(adminPassword) ? Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(9)) : adminPassword;
            var admin = new User(Guid.NewGuid(), "admin", "Administrator") { PasswordHash = PasswordHasher.Hash(createdPassword) };
            data.Users.Save(admin);
            var adminRole = data.Roles.All().First(r => r.Name == "Administrator");
            data.RoleAssignments.Save(new RoleAssignment(Guid.NewGuid(), admin.Id, adminRole.Id, []));
        }

        // Anbieter-Zugang: Rolle „Anbieter“ (alle Tätigkeiten und Einrichtung), Benutzer „service“ nur mit Kennwort aus der Konfiguration.
        var vendorRole = data.Roles.All().FirstOrDefault(r => r.Name == "Anbieter");
        if (vendorRole is null || Activities.AllWithVendor.Except(vendorRole.Activities).Any())
        {
            vendorRole = new Role(vendorRole?.Id ?? Guid.NewGuid(), "Anbieter", [.. Activities.AllWithVendor]);
            data.Roles.Save(vendorRole);
        }

        if (!string.IsNullOrWhiteSpace(servicePassword))
        {
            var service = data.Users.All().FirstOrDefault(u => u.Login == "service");
            if (service is null)
            {
                service = new User(Guid.NewGuid(), "service", "Service (Anbieter)") { PasswordHash = PasswordHasher.Hash(servicePassword) };
                data.Users.Save(service);
                data.RoleAssignments.Save(new RoleAssignment(Guid.NewGuid(), service.Id, vendorRole.Id, []));
            }
            else if (!PasswordHasher.Verify(servicePassword, service.PasswordHash ?? string.Empty))
            {
                data.Users.Save(service with { PasswordHash = PasswordHasher.Hash(servicePassword) });
            }
        }

        if (demo && data.Machines.All().Count == 0)
        {
            Demo(data, data.Plants.All()[0]);
        }

        return createdPassword;
    }

    /// <summary>
    /// Vorführdaten: 8 Maschinen und 2 Handarbeitsplätze in einer Gruppenhierarchie, Fertigungsdaten,
    /// maschinenspezifische Gründe, Werker, Benachrichtigung und Berichtsabo.
    /// </summary>
    private static void Demo(IncludisData data, Plant plant)
    {
        Machine M(string no, string name, WorkplaceKind kind = WorkplaceKind.Machine, int shortStop = 60)
        {
            var m = new Machine(Guid.NewGuid(), plant.Id, no, name) { Kind = kind, ShortStopThreshold = TimeSpan.FromSeconds(shortStop) };
            data.Machines.Save(m);
            return m;
        }

        var m01 = M("M01", "Presse 1 (Bruderer 60 t)");
        var m02 = M("M02", "Presse 2 (Bruderer 60 t)");
        var m03 = M("M03", "Presse 3 (Schuler 160 t)");
        var m04 = M("M04", "Presse 4 (Schuler 250 t)");
        var m05 = M("M05", "Stanze 1 (Trumpf TruPunch)");
        var m06 = M("M06", "Stanze 2 (Trumpf TruPunch)");
        var m07 = M("M07", "Spritzguss 1 (Arburg 470)", shortStop: 120);
        var m08 = M("M08", "Spritzguss 2 (Engel victory 200)", shortStop: 120);
        var h01 = M("H01", "Montageplatz 1", WorkplaceKind.Manual);
        var h02 = M("H02", "Montageplatz 2", WorkplaceKind.Manual);

        MachineGroup G(string name, Guid? parent, int order, params Machine[] machines)
        {
            var g = new MachineGroup(Guid.NewGuid(), plant.Id, name) { ParentId = parent, SortOrder = order, MachineIds = [.. machines.Select(m => m.Id)] };
            data.Groups.Save(g);
            return g;
        }

        var werk = G("Werk 1", null, 0);
        var halle1 = G("Halle 1 Umformen", werk.Id, 1);
        var pressen = G("Pressen", halle1.Id, 1, m01, m02, m03, m04);
        var stanzen = G("Stanzen", halle1.Id, 2, m05, m06);
        var halle2 = G("Halle 2 Kunststoff, Montage", werk.Id, 2);
        var spritzguss = G("Spritzguss", halle2.Id, 1, m07, m08);
        var montage = G("Montage", halle2.Id, 2, h01, h02);
        G("Engpassmaschinen", null, 9, m02, m07);

        Tool T(string no, string name, int mult, long life, long strokes)
        {
            var t = new Tool(Guid.NewGuid(), plant.Id, no, name, mult) { ToolLifeStrokes = life, StrokesSinceReset = strokes };
            data.Tools.Save(t);
            return t;
        }

        var wz100 = T("WZ-100", "Folgeverbund Halter links", 2, 50_000, 46_200);
        var wz101 = T("WZ-101", "Folgeverbund Halter rechts", 2, 50_000, 18_400);
        T("WZ-140", "Stanzwerkzeug Lasche", 1, 120_000, 61_000);
        var wz210 = T("WZ-210", "4-fach-Form Deckel", 4, 250_000, 102_000);
        T("WZ-220", "2-fach-Form Gehäuse", 2, 200_000, 40_000);

        Article A(string no, string name, double cycle)
        {
            var a = new Article(Guid.NewGuid(), plant.Id, no, name, TimeSpan.FromSeconds(cycle));
            data.Articles.Save(a);
            return a;
        }

        var a1 = A("4711-01", "Halter links", 12);
        A("4711-02", "Halter rechts", 12);
        A("4800-05", "Lasche verzinkt", 8);
        var a4 = A("5200-10", "Deckel PA6 GF30", 30);
        A("5300-02", "Gehäuse PC/ABS", 42);
        A("6100-01", "Baugruppe Halter komplett", 90);

        // Fertigungsdaten: gleiche Teile, andere Maschine bzw. Werkzeug = andere Werte.
        data.Specs.Save(new ProductionSpec(Guid.NewGuid()) { ArticleId = a1.Id, ToolId = wz100.Id, MachineId = m03.Id, TargetCycle = TimeSpan.FromSeconds(10), Note = "Schuler läuft schneller" });
        data.Specs.Save(new ProductionSpec(Guid.NewGuid()) { ArticleId = a1.Id, MachineId = m01.Id, SetupMinutes = 35 });
        data.Specs.Save(new ProductionSpec(Guid.NewGuid()) { ArticleId = a4.Id, ToolId = wz210.Id, TargetCycle = TimeSpan.FromSeconds(28), Multiplier = 4, SetupMinutes = 60, ProcessLimits = [new ProcessLimit("Temperatur", 260, 280) { Target = 270 }] });
        data.Specs.Save(new ProductionSpec(Guid.NewGuid()) { GroupId = spritzguss.Id, ProcessLimits = [new ProcessLimit("Temperatur", 250, 290) { Target = 270 }] });
        data.Specs.Save(new ProductionSpec(Guid.NewGuid()) { ToolId = wz101.Id, SetupMinutes = 40 });

        // Maschinenspezifische Gründe.
        data.DowntimeReasons.Save(new DowntimeReason(Guid.NewGuid(), "WBR", "Werkzeugbruch", DowntimeStatus.Unplanned) { Category = "Technik", GroupIds = [pressen.Id, stanzen.Id] });
        data.DowntimeReasons.Save(new DowntimeReason(Guid.NewGuid(), "BAND", "Bandende / Coilwechsel", DowntimeStatus.Unplanned) { Category = "Material", GroupIds = [pressen.Id] });
        data.DowntimeReasons.Save(new DowntimeReason(Guid.NewGuid(), "GRAN", "Granulat fehlt", DowntimeStatus.Unplanned) { Category = "Material", GroupIds = [spritzguss.Id] });
        data.DowntimeReasons.Save(new DowntimeReason(Guid.NewGuid(), "TEIL", "Teile fehlen", DowntimeStatus.Unplanned) { Category = "Material", GroupIds = [montage.Id] });
        data.ScrapReasons.Save(new ScrapReason(Guid.NewGuid(), "GRAT", "Grat") { GroupIds = [pressen.Id, stanzen.Id] });
        data.ScrapReasons.Save(new ScrapReason(Guid.NewGuid(), "EINF", "Einfallstellen") { GroupIds = [spritzguss.Id] });
        data.ScrapReasons.Save(new ScrapReason(Guid.NewGuid(), "MONT", "Montagefehler") { GroupIds = [montage.Id] });

        foreach (var m in new[] { m01, m02, m03, m04, m05, m06, m07, m08 })
        {
            var molding = m == m07 || m == m08;
            data.Channels.Save(new ProcessChannel(Guid.NewGuid(), m.Id, "Temperatur", "°C", ChannelKind.Process) { Min = molding ? 250 : 180, Max = molding ? 290 : 225 });
            data.Channels.Save(new ProcessChannel(Guid.NewGuid(), m.Id, "Energie", "kWh", ChannelKind.EnergyCounter));
            data.MaintenancePlans.Save(new MaintenancePlan(Guid.NewGuid(), m.Id, molding ? "Düse reinigen" : "Schmierung", MaintenanceBasis.RunHours, molding ? 80 : 40) { LastDoneAt = DateTimeOffset.UtcNow });
        }

        data.Orders.Save(new ProductionOrder(Guid.NewGuid(), plant.Id, "FA-1001", a1.Id, m01.Id, 5000, TimeSpan.FromSeconds(12), 2) { ToolId = wz100.Id, Operation = "10" });
        data.Orders.Save(new ProductionOrder(Guid.NewGuid(), plant.Id, "FA-1002", a1.Id, m02.Id, 3000, TimeSpan.FromSeconds(12), 2) { Operation = "10" });

        data.LabelTemplates.Save(new LabelTemplate(Guid.NewGuid(), "Behälteretikett", LabelService.ExampleZpl));
        data.LabelPrinters.Save(new LabelPrinter(Guid.NewGuid(), "Drucker Halle 1", "192.168.0.50", 9100));

        var werkerRole = data.Roles.All().First(r => r.Name == "Werker").Id;
        foreach (var (login, name, rfid, pnr) in new[] { ("werker", "Max Werker", "0001", "1001"), ("abecker", "Anna Becker", "0002", "1002"), ("jnowak", "Jan Nowak", "0003", "1003") })
        {
            var u = new User(Guid.NewGuid(), login, name) { RfidCode = rfid, PersonnelNumber = pnr, PasswordHash = PasswordHasher.Hash("werker") };
            data.Users.Save(u);
            data.RoleAssignments.Save(new RoleAssignment(Guid.NewGuid(), u.Id, werkerRole, []));
        }

        var mail = new NotificationChannel(Guid.NewGuid(), "E-Mail", NotificationChannelKind.Email);
        data.NotificationChannels.Save(mail);
        data.NotificationChannels.Save(new NotificationChannel(Guid.NewGuid(), "Teams Kanal Instandhaltung", NotificationChannelKind.Teams) { Url = "https://example.invalid/webhook", Enabled = false });
        data.NotificationRules.Save(new NotificationRule(Guid.NewGuid(), "Schichtleitung Halle 1")
        {
            Events = [NotificationEvent.UnbookedDowntime, NotificationEvent.ProcessLimit, NotificationEvent.ToolLifeExceeded],
            GroupIds = [halle1.Id],
            Targets = [new NotificationTarget(mail.Id, "schichtleitung@example.com")],
        });
        data.Reports.Save(new ReportSubscription(Guid.NewGuid(), "Tagesbericht Werk 1")
        {
            Kinds = [ReportKind.Oee, ReportKind.Downtimes, ReportKind.Orders],
            Recipients = ["produktionsleitung@example.com"],
            LastSentAt = DateTimeOffset.UtcNow,
        });
    }
}
