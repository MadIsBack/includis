namespace Includis.Core.Security;

/// <summary>
/// Tätigkeiten, die als Berechtigung vergeben werden. Rollen bündeln Tätigkeiten;
/// eine Rollenzuweisung kann auf einzelne Werke beschränkt sein.
/// </summary>
public static class Activities
{
    public const string OrderSetup = "auftrag.ruesten";
    public const string OrderStart = "auftrag.starten";
    public const string OrderInterrupt = "auftrag.unterbrechen";
    public const string OrderFinish = "auftrag.beenden";
    public const string OrderEdit = "auftrag.bearbeiten";
    public const string ScrapBook = "ausschuss.buchen";
    public const string DowntimeBook = "stillstand.buchen";
    public const string MasterDataEdit = "stammdaten.bearbeiten";
    public const string CalendarEdit = "kalender.bearbeiten";
    public const string ReportsView = "auswertungen.ansehen";
    public const string UsersManage = "benutzer.verwalten";
    public const string SettingsEdit = "einstellungen.bearbeiten";
    public const string ToolReset = "werkzeug.zuruecksetzen";
    public const string OrderImport = "auftrag.importieren";
    public const string MaterialReceive = "material.vereinnahmen";
    public const string MaterialRelease = "material.freigeben";

    /// <summary>
    /// Einrichtung durch den Anbieter: Arbeitsplätze anlegen, Messkanäle, Datenimport. Gehört nicht zu <see cref="All"/>,
    /// damit Kundenrollen (auch „Administrator“) es nicht bekommen.
    /// </summary>
    public const string VendorSetup = "anbieter.einrichtung";

    /// <summary>Anzeigename einer Tätigkeit in der Oberfläche.</summary>
    public static string DisplayName(string activity) => activity switch
    {
        OrderSetup => "Auftrag rüsten",
        OrderStart => "Auftrag starten",
        OrderInterrupt => "Auftrag unterbrechen",
        OrderFinish => "Auftrag beenden",
        OrderEdit => "Aufträge bearbeiten",
        OrderImport => "Aufträge importieren",
        ScrapBook => "Ausschuss und Gutmenge buchen",
        DowntimeBook => "Stillstandsgründe buchen",
        MasterDataEdit => "Stammdaten bearbeiten",
        CalendarEdit => "Kalender bearbeiten",
        ReportsView => "Auswertungen ansehen",
        UsersManage => "Benutzer verwalten",
        SettingsEdit => "Einstellungen bearbeiten",
        ToolReset => "Standmenge von Werkzeugen zurücksetzen",
        VendorSetup => "Einrichtung (Anbieter)",
        MaterialReceive => "Materiallieferungen buchen",
        MaterialRelease => "Chargen sperren und freigeben",
        _ => activity,
    };

    public static IReadOnlyList<string> All { get; } =
    [
        OrderSetup, OrderStart, OrderInterrupt, OrderFinish, OrderEdit, OrderImport, ScrapBook, DowntimeBook,
        MasterDataEdit, CalendarEdit, ReportsView, UsersManage, SettingsEdit, ToolReset, MaterialReceive, MaterialRelease,
    ];

    /// <summary>Alle Tätigkeiten einschließlich der Einrichtung durch den Anbieter.</summary>
    public static IReadOnlyList<string> AllWithVendor { get; } = [.. All, VendorSetup];
}

/// <summary>Rolle mit einer Menge von Tätigkeiten.</summary>
public sealed record Role(Guid Id, string Name, IReadOnlyList<string> Activities) : Domain.IEntity
{
    /// <summary>Für die Datenbank (Tätigkeiten stehen in einer eigenen Tabelle).</summary>
    private Role()
        : this(Guid.Empty, string.Empty, [])
    {
    }
}

/// <summary>Zuweisung einer Rolle an einen Benutzer; <c>PlantIds</c> leer bedeutet: alle Werke.</summary>
public sealed record RoleAssignment(Guid Id, Guid UserId, Guid RoleId, IReadOnlyList<Guid> PlantIds) : Domain.IEntity
{
    /// <summary>Für die Datenbank (Werke stehen in einer eigenen Tabelle).</summary>
    private RoleAssignment()
        : this(Guid.Empty, Guid.Empty, Guid.Empty, [])
    {
    }
}

public static class Authorization
{
    /// <summary>Prüft, ob ein Benutzer eine Tätigkeit in einem Werk ausführen darf.</summary>
    public static bool IsAllowed(
        Guid userId,
        string activity,
        Guid plantId,
        IEnumerable<RoleAssignment> assignments,
        IReadOnlyDictionary<Guid, Role> roles) =>
        assignments.Any(a =>
            a.UserId == userId
            && (a.PlantIds.Count == 0 || a.PlantIds.Contains(plantId))
            && roles.TryGetValue(a.RoleId, out var role)
            && role.Activities.Contains(activity));
}

/// <summary>Benutzer. Am Terminal meldet er sich per RFID-Code an, im Büro mit Kennwort.</summary>
public sealed record User(Guid Id, string Login, string DisplayName) : Domain.IEntity
{
    public string? PasswordHash { get; init; }

    /// <summary>Code, den der RFID-Leser liefert.</summary>
    public string? RfidCode { get; init; }

    /// <summary>Personalnummer; am Terminal kann man sich je nach Einstellung allein damit anmelden.</summary>
    public string? PersonnelNumber { get; init; }

    public string Language { get; init; } = "de";

    public bool IsActive { get; init; } = true;

    public string? Email { get; init; }

    /// <summary>Mobilnummer im internationalen Format (+49…) für SMS und WhatsApp.</summary>
    public string? Phone { get; init; }
}

/// <summary>Kennwort-Hashing mit PBKDF2 (SHA-256, 100.000 Runden, zufälliges Salz).</summary>
public static class PasswordHasher
{
    private const int Iterations = 100_000;

    public static string Hash(string password)
    {
        var salt = System.Security.Cryptography.RandomNumberGenerator.GetBytes(16);
        var hash = System.Security.Cryptography.Rfc2898DeriveBytes.Pbkdf2(
            password, salt, Iterations, System.Security.Cryptography.HashAlgorithmName.SHA256, 32);
        return $"pbkdf2-sha256${Iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}";
    }

    public static bool Verify(string password, string? stored)
    {
        if (stored is null)
        {
            return false;
        }

        var parts = stored.Split('$');
        if (parts.Length != 4 || parts[0] != "pbkdf2-sha256" || !int.TryParse(parts[1], out var iterations))
        {
            return false;
        }

        var salt = Convert.FromBase64String(parts[2]);
        var expected = Convert.FromBase64String(parts[3]);
        var actual = System.Security.Cryptography.Rfc2898DeriveBytes.Pbkdf2(
            password, salt, iterations, System.Security.Cryptography.HashAlgorithmName.SHA256, expected.Length);
        return System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(actual, expected);
    }
}
