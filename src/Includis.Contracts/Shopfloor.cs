namespace Includis.Contracts;

/// <summary>Gruppe für Auswahllisten, als Baum eingerückt.</summary>
public sealed record GroupOption(Guid Id, string Name, int Depth, string Path);

/// <summary>Arbeitsplatz für Auswahllisten.</summary>
public sealed record WorkplaceOption(Guid Id, string Number, string Name, bool Manual, string? Group);

/// <summary>Inhalt der Auswahl „Alle / Gruppe / Arbeitsplatz“.</summary>
public sealed record SelectionOptions(IReadOnlyList<GroupOption> Groups, IReadOnlyList<WorkplaceOption> Workplaces);

/// <summary>Eine Zeile der Maschinenübersicht.</summary>
public sealed record OverviewRow(
    Guid MachineId,
    string Number,
    string Name,
    bool Manual,
    string Group,
    bool Running,
    Level StateLevel,
    string StateText,
    string? Since,
    string? OrderNumber,
    string? ArticleNumber,
    IReadOnlyList<string> AlsoOn,
    long? TargetQuantity,
    long Good,
    double? LastCycleSeconds,
    double? TargetCycleSeconds,
    double? Oee,
    double? Availability,
    double? Performance,
    long PartsShift,
    string? Worker,
    IReadOnlyList<IssueDto> Issues)
{
    public Level Level => Issues.Select(i => i.Level).Append(StateLevel).Max();

    public double? Progress => TargetQuantity is > 0 ? (double)Good / TargetQuantity.Value : null;
}

/// <summary>Zeitraum der Laufzeit-Ansicht.</summary>
public enum RuntimeWindow
{
    Shift,
    Today,
    Last24Hours,
    Yesterday,

    /// <summary>Die letzten 7 Produktionstage bis jetzt.</summary>
    Week,

    /// <summary>Die letzten 30 Produktionstage bis jetzt.</summary>
    Month,
}

/// <summary>Stillstand im Zeitstrahl.</summary>
public sealed record StopDto(
    DateTimeOffset Start,
    DateTimeOffset End,
    bool IsShortStop,
    Guid? ReasonId,
    string? ReasonName,
    bool Unbooked,
    bool Planned)
{
    public TimeSpan Duration => End - Start;
}

/// <summary>Zeile der Laufzeit-Ansicht: ein Arbeitsplatz.</summary>
public sealed record RuntimeRow(
    Guid MachineId,
    string Number,
    string Name,
    bool Manual,
    IReadOnlyList<SpanDto> Running,
    IReadOnlyList<StopDto> Stops,
    IReadOnlyList<SpanDto> OffPlan,
    double? RunShare,
    int Unbooked);

/// <summary>Laufzeiten aller gewählten Arbeitsplätze. <see cref="TimeZone"/> ist die Zeitzone des Werks.</summary>
public sealed record RuntimeBoard(DateTimeOffset From, DateTimeOffset To, DateTimeOffset Now, string TimeZone, IReadOnlyList<RuntimeRow> Rows);

/// <summary>Stillstandsgrund, wie er zur Auswahl angeboten wird.</summary>
public sealed record DowntimeReasonDto(Guid Id, string Code, string Name, string? Category, bool Planned);

/// <summary>Verweis auf einen Stillstand.</summary>
public sealed record StopRef(Guid MachineId, DateTimeOffset Start, DateTimeOffset End);

/// <summary>Mehrere Stillstände mit einem Grund buchen.</summary>
public sealed record BookStopsRequest(Guid ReasonId, IReadOnlyList<StopRef> Stops);

/// <summary>Ergebnis einer Buchung.</summary>
public sealed record BookStopsResult(int Booked, string Message);

/// <summary>Leitstand, Übersicht und Laufzeiten.</summary>
public interface IShopfloorApi
{
    Task<SelectionOptions> SelectionAsync(CancellationToken ct = default);

    Task<IReadOnlyList<OverviewRow>> OverviewAsync(string selection = Selection.All, CancellationToken ct = default);

    Task<RuntimeBoard> RuntimeAsync(string selection = Selection.All, RuntimeWindow window = RuntimeWindow.Last24Hours, CancellationToken ct = default);

    /// <summary>Stillstandsgründe, die an allen genannten Arbeitsplätzen gelten.</summary>
    Task<IReadOnlyList<DowntimeReasonDto>> DowntimeReasonsAsync(IReadOnlyList<Guid> machineIds, CancellationToken ct = default);

    Task<BookStopsResult> BookStopsAsync(BookStopsRequest request, CancellationToken ct = default);
}

/// <summary>Pfade der API, gemeinsam für Server und Client.</summary>
public static class ApiRoutes
{
    public const string Login = "/api/auth/login";
    public const string TerminalLogin = "/api/auth/terminal";
    public const string Refresh = "/api/auth/refresh";
    public const string Me = "/api/auth/me";
    public const string TerminalInfo = "/api/auth/terminal-info";

    public const string Selection = "/api/selection";
    public const string Overview = "/api/overview";
    public const string Runtime = "/api/runtime";
    public const string DowntimeReasons = "/api/downtime-reasons/common";
    public const string BookStops = "/api/stops/book";

    public const string Deliveries = "/api/material/deliveries";
    public const string Lots = "/api/material/lots";

    public static string LotStatus(string lot) => $"/api/material/lots/{Uri.EscapeDataString(lot)}/status";
}
