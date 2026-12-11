namespace Includis.Contracts;

/// <summary>Anmeldung im Büro mit Benutzername und Kennwort.</summary>
public sealed record LoginRequest(string Login, string Password);

/// <summary>
/// Anmeldung am Werkstatt-Terminal nach der zentral eingestellten Art: Personalnummer, Ausweiscode
/// oder Benutzername (dann mit Kennwort). Bei „ohne Anmeldung“ ist keine Anmeldung nötig.
/// </summary>
public sealed record TerminalLoginRequest(string Identifier, string? Password = null);

/// <summary>Erneuern mit dem Erneuerungs-Token aus der Anmeldung.</summary>
public sealed record RefreshRequest(string RefreshToken);

/// <summary>Antwort der Anmeldung (Format von ASP.NET Core „BearerToken“).</summary>
public sealed record TokenResponse(string TokenType, string AccessToken, long ExpiresIn, string RefreshToken);

/// <summary>Angemeldeter Benutzer mit seinen Tätigkeiten (Rechten).</summary>
public sealed record CurrentUser(Guid Id, string Login, string DisplayName, IReadOnlyList<string> Activities, bool Terminal)
{
    public bool Can(string activity) => Activities.Contains(activity);
}

/// <summary>Zentral eingestellte Anmeldeart am Werkstatt-Terminal.</summary>
public enum TerminalLoginKind
{
    PersonnelNumber,
    Badge,
    Password,
    None,
}

/// <summary>Was ein Terminal vor der Anmeldung wissen muss.</summary>
public sealed record TerminalInfo(TerminalLoginKind Login, string DefaultLanguage);

/// <summary>Anmeldung und Benutzer.</summary>
public interface IAuthApi
{
    Task<TokenResponse> LoginAsync(LoginRequest request, CancellationToken ct = default);

    Task<TokenResponse> TerminalLoginAsync(TerminalLoginRequest request, CancellationToken ct = default);

    Task<TokenResponse> RefreshAsync(RefreshRequest request, CancellationToken ct = default);

    Task<CurrentUser> MeAsync(CancellationToken ct = default);

    Task<TerminalInfo> TerminalInfoAsync(CancellationToken ct = default);
}

/// <summary>Claim-Namen im Anmeldestand (Cookie und Token).</summary>
public static class IncludisClaims
{
    public const string Activity = "includis:activity";
    public const string Language = "includis:language";
    public const string Terminal = "includis:terminal";
}

/// <summary>Namen der Tätigkeiten (Rechte), wie sie in <see cref="CurrentUser.Activities"/> und im Claim stehen.</summary>
public static class Permissions
{
    public const string OrderSetup = "auftrag.ruesten";
    public const string OrderStart = "auftrag.starten";
    public const string OrderInterrupt = "auftrag.unterbrechen";
    public const string OrderFinish = "auftrag.beenden";
    public const string OrderEdit = "auftrag.bearbeiten";
    public const string OrderImport = "auftrag.importieren";
    public const string ScrapBook = "ausschuss.buchen";
    public const string DowntimeBook = "stillstand.buchen";
    public const string MasterDataEdit = "stammdaten.bearbeiten";
    public const string CalendarEdit = "kalender.bearbeiten";
    public const string ReportsView = "auswertungen.ansehen";
    public const string UsersManage = "benutzer.verwalten";
    public const string SettingsEdit = "einstellungen.bearbeiten";
    public const string ToolReset = "werkzeug.zuruecksetzen";
    public const string MaterialReceive = "material.vereinnahmen";
    public const string MaterialRelease = "material.freigeben";
}
