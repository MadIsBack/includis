using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Includis.Contracts;
using Includis.Core.Domain;

namespace Includis.Simulator;

/// <summary>Signalart wie in der INCLUDIS-API (<c>POST /api/signals</c>).</summary>
public enum SignalKind
{
    Running,
    CycleTime,
    Stroke,
    Process,
}

/// <summary>Ein Maschinensignal mit Zeitstempel; wird in alle Ziele mit demselben Zeitstempel geschrieben.</summary>
public sealed record SimSignal(DateTimeOffset Timestamp, SignalKind Kind, double Value, string? Channel = null);

/// <summary>Erkannter Stillstand, wie ihn der Server meldet.</summary>
public sealed record StopDto(StopInterval Interval, bool IsShortStop, DowntimeReason? Reason)
{
    public DateTimeOffset Start => Interval.Start;

    public DateTimeOffset End => Interval.End;
}

public sealed record StopInterval(DateTimeOffset Start, DateTimeOffset End);

/// <summary>Ergebnis einer Auftragsaktion in einem Ziel.</summary>
public sealed record ActionResult(bool Ok, string Message, OrderStatus? StatusAfter = null);

/// <summary>Zugriff auf einen INCLUDIS-Server; im Test durch eine Nachbildung ersetzt.</summary>
public interface ITarget
{
    string Name { get; }

    Task<IReadOnlyList<Machine>> MachinesAsync(CancellationToken ct);

    Task<IReadOnlyList<ProductionOrder>> OrdersAsync(string? machine, OrderStatus? status, CancellationToken ct);

    Task<IReadOnlyList<Tool>> ToolsAsync(CancellationToken ct);

    Task<IReadOnlyList<Article>> ArticlesAsync(CancellationToken ct);

    Task<IReadOnlyList<DowntimeReason>> ReasonsAsync(CancellationToken ct);

    Task<IReadOnlyList<StopDto>> StopsAsync(string machine, DateTimeOffset from, DateTimeOffset to, CancellationToken ct);

    Task<MachineSetup?> SetupAsync(string machine, CancellationToken ct);

    Task<IReadOnlyList<MachineSetup>> SetupsAsync(string machine, DateTimeOffset from, DateTimeOffset to, CancellationToken ct);

    /// <summary>Live-Status: Auftragsnummer, Auftragsstatus, läuft.</summary>
    Task<JsonObject?> StatusAsync(string machine, CancellationToken ct);

    /// <summary>Kennzahlen eines Auftrags (Mengen, Zeiten) als JSON.</summary>
    Task<JsonObject?> OrderKpiAsync(Guid orderId, CancellationToken ct);

    Task<bool> SendSignalsAsync(string machine, IReadOnlyList<SimSignal> signals, CancellationToken ct);

    Task<ActionResult> CreateOrderAsync(ProductionOrder order, CancellationToken ct);

    Task<ActionResult> TransitionAsync(Guid orderId, OrderStatus status, Guid? reasonId, string? personnelNumber, CancellationToken ct);

    Task<ActionResult> AssignStopAsync(string machine, DateTimeOffset start, DateTimeOffset end, Guid reasonId, string? personnelNumber, CancellationToken ct);

    /// <summary>Kennzahlen je Schicht als JSON (für den Vergleich).</summary>
    Task<JsonArray> ShiftKpisAsync(string machine, DateTimeOffset from, DateTimeOffset to, CancellationToken ct);
}

/// <summary>INCLUDIS-Server über die REST-API mit API-Schlüssel.</summary>
public sealed class ApiTarget : ITarget, IDisposable
{
    private static readonly JsonSerializerOptions Json = IncludisJson.Options;
    private readonly HttpClient _http;

    public ApiTarget(SimTarget target, TimeSpan timeout, HttpMessageHandler? handler = null)
    {
        Name = target.Name;
        _http = handler is null ? new HttpClient() : new HttpClient(handler);
        _http.BaseAddress = new Uri(target.Url.TrimEnd('/') + "/");
        _http.Timeout = timeout;
        _http.DefaultRequestHeaders.Add("X-Api-Key", target.ApiKey);
    }

    public string Name { get; }

    public async Task<IReadOnlyList<Machine>> MachinesAsync(CancellationToken ct) => await GetAsync<List<Machine>>("api/machines", ct) ?? [];

    public async Task<IReadOnlyList<ProductionOrder>> OrdersAsync(string? machine, OrderStatus? status, CancellationToken ct)
    {
        var query = new List<string>();
        if (machine is not null)
        {
            query.Add("machine=" + Uri.EscapeDataString(machine));
        }

        if (status is not null)
        {
            query.Add("status=" + status);
        }

        return await GetAsync<List<ProductionOrder>>("api/orders" + (query.Count > 0 ? "?" + string.Join('&', query) : string.Empty), ct) ?? [];
    }

    public async Task<IReadOnlyList<Tool>> ToolsAsync(CancellationToken ct)
    {
        var list = await GetAsync<List<ToolStatusDto>>("api/tools", ct) ?? [];
        return [.. list.Select(t => t.Tool)];
    }

    public async Task<IReadOnlyList<Article>> ArticlesAsync(CancellationToken ct) => await GetAsync<List<Article>>("api/articles", ct) ?? [];

    public async Task<IReadOnlyList<DowntimeReason>> ReasonsAsync(CancellationToken ct) => await GetAsync<List<DowntimeReason>>("api/downtime-reasons", ct) ?? [];

    public async Task<IReadOnlyList<StopDto>> StopsAsync(string machine, DateTimeOffset from, DateTimeOffset to, CancellationToken ct) =>
        await GetAsync<List<StopDto>>($"api/machines/{Esc(machine)}/stops?from={Time(from)}&to={Time(to)}", ct) ?? [];

    public Task<MachineSetup?> SetupAsync(string machine, CancellationToken ct) => GetAsync<MachineSetup>($"api/machines/{Esc(machine)}/setup", ct);

    public async Task<IReadOnlyList<MachineSetup>> SetupsAsync(string machine, DateTimeOffset from, DateTimeOffset to, CancellationToken ct) =>
        await GetAsync<List<MachineSetup>>($"api/machines/{Esc(machine)}/setups?from={Time(from)}&to={Time(to)}", ct) ?? [];

    public Task<JsonObject?> StatusAsync(string machine, CancellationToken ct) => GetAsync<JsonObject>($"api/machines/{Esc(machine)}/status", ct);

    public Task<JsonObject?> OrderKpiAsync(Guid orderId, CancellationToken ct) => GetAsync<JsonObject>($"api/orders/{orderId}/kpi", ct);

    public async Task<bool> SendSignalsAsync(string machine, IReadOnlyList<SimSignal> signals, CancellationToken ct)
    {
        var body = new { machine, signals = signals.Select(s => new { s.Timestamp, s.Kind, s.Value, s.Channel }) };
        using var response = await _http.PostAsJsonAsync("api/signals", body, Json, ct);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            throw new InvalidOperationException($"Maschine {machine} ist in {Name} nicht angelegt.");
        }

        response.EnsureSuccessStatusCode();
        return true;
    }

    public async Task<ActionResult> CreateOrderAsync(ProductionOrder order, CancellationToken ct)
    {
        using var response = await _http.PostAsJsonAsync("api/orders", order, Json, ct);
        return await ResultAsync(response, ct);
    }

    public async Task<ActionResult> TransitionAsync(Guid orderId, OrderStatus status, Guid? reasonId, string? personnelNumber, CancellationToken ct)
    {
        var body = new { status, rfid = (string?)null, reasonId, personnelNumber };
        using var response = await _http.PostAsJsonAsync($"api/orders/{orderId}/transition", body, Json, ct);
        var result = await ResultAsync(response, ct);
        if (!result.Ok)
        {
            return result;
        }

        return result with { StatusAfter = await StatusOfAsync(orderId, ct) };
    }

    public async Task<ActionResult> AssignStopAsync(string machine, DateTimeOffset start, DateTimeOffset end, Guid reasonId, string? personnelNumber, CancellationToken ct)
    {
        var body = new { start, end, reasonId, rfid = (string?)null, personnelNumber };
        using var response = await _http.PostAsJsonAsync($"api/machines/{Esc(machine)}/stops", body, Json, ct);
        return await ResultAsync(response, ct);
    }

    public async Task<JsonArray> ShiftKpisAsync(string machine, DateTimeOffset from, DateTimeOffset to, CancellationToken ct) =>
        await GetAsync<JsonArray>($"api/machines/{Esc(machine)}/kpi/shifts?from={Time(from)}&to={Time(to)}", ct) ?? [];

    private async Task<OrderStatus?> StatusOfAsync(Guid orderId, CancellationToken ct)
    {
        var all = await GetAsync<List<ProductionOrder>>("api/orders", ct);
        return all?.FirstOrDefault(o => o.Id == orderId)?.Status;
    }

    private async Task<T?> GetAsync<T>(string path, CancellationToken ct)
        where T : class
    {
        using var response = await _http.GetAsync(path, ct);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength == 0)
        {
            return null;
        }

        var text = await response.Content.ReadAsStringAsync(ct);
        return string.IsNullOrWhiteSpace(text) || text == "null" ? null : JsonSerializer.Deserialize<T>(text, Json);
    }

    private static async Task<ActionResult> ResultAsync(HttpResponseMessage response, CancellationToken ct)
    {
        var text = await response.Content.ReadAsStringAsync(ct);
        if (response.IsSuccessStatusCode)
        {
            return new ActionResult(true, "ok");
        }

        string message;
        try
        {
            message = JsonNode.Parse(text)?["error"]?.GetValue<string>() ?? text;
        }
        catch (JsonException)
        {
            message = text;
        }

        return new ActionResult(false, $"{(int)response.StatusCode}: {(string.IsNullOrWhiteSpace(message) ? response.ReasonPhrase : message)}");
    }

    private static string Esc(string s) => Uri.EscapeDataString(s);

    private static string Time(DateTimeOffset t) => Uri.EscapeDataString(t.ToString("O"));

    public void Dispose() => _http.Dispose();

    private sealed record ToolStatusDto(Tool Tool);
}
