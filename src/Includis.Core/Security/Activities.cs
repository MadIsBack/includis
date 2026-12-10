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
}

/// <summary>Rolle mit einer Menge von Tätigkeiten.</summary>
public sealed record Role(Guid Id, string Name, IReadOnlySet<string> Activities);

/// <summary>Zuweisung einer Rolle an einen Benutzer; <c>PlantIds</c> leer bedeutet: alle Werke.</summary>
public sealed record RoleAssignment(Guid UserId, Guid RoleId, IReadOnlySet<Guid> PlantIds);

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
