using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Includis.Contracts;

namespace Includis.Client;

/// <summary>Ablage der Tokens: im Browser später localStorage, in der App sicherer Speicher, in Werkzeugen im Speicher.</summary>
public interface ITokenStore
{
    ValueTask<TokenResponse?> GetAsync();

    ValueTask SetAsync(TokenResponse? token);
}

public sealed class MemoryTokenStore : ITokenStore
{
    private TokenResponse? token;

    public ValueTask<TokenResponse?> GetAsync() => ValueTask.FromResult(token);

    public ValueTask SetAsync(TokenResponse? value)
    {
        token = value;
        return ValueTask.CompletedTask;
    }
}

/// <summary>
/// Setzt das Token an jeden Aufruf und erneuert es einmal, wenn der Server 401 meldet.
/// Für Integrationen ohne Benutzer: <see cref="ApiKey"/> setzen, dann wird der Schlüssel gesendet.
/// </summary>
public sealed class TokenHandler(ITokenStore store) : DelegatingHandler
{
    public string? ApiKey { get; set; }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        if (ApiKey is { Length: > 0 })
        {
            request.Headers.Add("X-Api-Key", ApiKey);
            return await base.SendAsync(request, ct);
        }

        var token = await store.GetAsync();
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.AccessToken);
        }

        var response = await base.SendAsync(request, ct);
        if (response.StatusCode != HttpStatusCode.Unauthorized || token is null || request.RequestUri?.AbsolutePath.EndsWith(ApiRoutes.Refresh, StringComparison.Ordinal) == true)
        {
            return response;
        }

        // Abgelaufen: einmal erneuern und wiederholen.
        using var refresh = new HttpRequestMessage(HttpMethod.Post, new Uri(request.RequestUri!, ApiBase(request.RequestUri!) + ApiRoutes.Refresh))
        {
            Content = JsonContent.Create(new RefreshRequest(token.RefreshToken), options: IncludisJson.Options),
        };
        using var refreshed = await base.SendAsync(refresh, ct);
        if (!refreshed.IsSuccessStatusCode)
        {
            await store.SetAsync(null);
            return response;
        }

        var fresh = await refreshed.Content.ReadFromJsonAsync<TokenResponse>(IncludisJson.Options, ct);
        await store.SetAsync(fresh);
        response.Dispose();
        using var retry = await Clone(request);
        retry.Headers.Authorization = new AuthenticationHeaderValue("Bearer", fresh!.AccessToken);
        return await base.SendAsync(retry, ct);
    }

    /// <summary>Pfad vor „/api/“, z. B. „/mdc10“ bei einer IIS-Unteranwendung, sonst leer.</summary>
    private static string ApiBase(Uri requestUri)
    {
        var path = requestUri.AbsolutePath;
        var index = path.IndexOf("/api/", StringComparison.Ordinal);
        return index > 0 ? path[..index] : "";
    }

    private static async Task<HttpRequestMessage> Clone(HttpRequestMessage request)
    {
        var clone = new HttpRequestMessage(request.Method, request.RequestUri);
        if (request.Content is not null)
        {
            var bytes = await request.Content.ReadAsByteArrayAsync();
            clone.Content = new ByteArrayContent(bytes);
            foreach (var h in request.Content.Headers)
            {
                clone.Content.Headers.TryAddWithoutValidation(h.Key, h.Value);
            }
        }

        foreach (var h in request.Headers.Where(h => h.Key != "Authorization"))
        {
            clone.Headers.TryAddWithoutValidation(h.Key, h.Value);
        }

        return clone;
    }
}

/// <summary>
/// INCLUDIS-API in C#: dieselben Schnittstellen, die das Backend im Server erfüllt. Blazor WebAssembly,
/// die spätere App und Werkzeuge registrieren diesen Client statt des Backends.
/// </summary>
public sealed class IncludisClient(HttpClient http, ITokenStore tokens) : IAuthApi, IShopfloorApi, IMaterialApi
{
    /// <summary>Client für eine Server-Adresse, Tokens im Speicher.</summary>
    public static IncludisClient Create(Uri baseAddress, ITokenStore? store = null, string? apiKey = null)
    {
        store ??= new MemoryTokenStore();
        var handler = new TokenHandler(store) { ApiKey = apiKey, InnerHandler = new HttpClientHandler() };
        return new IncludisClient(new HttpClient(handler) { BaseAddress = WithSlash(baseAddress) }, store);
    }

    // Anmeldung

    public async Task<TokenResponse> LoginAsync(LoginRequest request, CancellationToken ct = default) =>
        await Store(await Post<TokenResponse>(ApiRoutes.Login, request, ct));

    public async Task<TokenResponse> TerminalLoginAsync(TerminalLoginRequest request, CancellationToken ct = default) =>
        await Store(await Post<TokenResponse>(ApiRoutes.TerminalLogin, request, ct));

    public async Task<TokenResponse> RefreshAsync(RefreshRequest request, CancellationToken ct = default) =>
        await Store(await Post<TokenResponse>(ApiRoutes.Refresh, request, ct));

    public Task<CurrentUser> MeAsync(CancellationToken ct = default) => Get<CurrentUser>(ApiRoutes.Me, ct);

    public Task<TerminalInfo> TerminalInfoAsync(CancellationToken ct = default) => Get<TerminalInfo>(ApiRoutes.TerminalInfo, ct);

    public ValueTask LogoutAsync() => tokens.SetAsync(null);

    // Leitstand, Übersicht, Laufzeiten

    public Task<SelectionOptions> SelectionAsync(CancellationToken ct = default) => Get<SelectionOptions>(ApiRoutes.Selection, ct);

    public async Task<IReadOnlyList<OverviewRow>> OverviewAsync(string selection = Selection.All, CancellationToken ct = default) =>
        await Get<List<OverviewRow>>($"{ApiRoutes.Overview}?selection={Uri.EscapeDataString(selection)}", ct);

    public Task<RuntimeBoard> RuntimeAsync(string selection = Selection.All, RuntimeWindow window = RuntimeWindow.Last24Hours, CancellationToken ct = default) =>
        Get<RuntimeBoard>($"{ApiRoutes.Runtime}?selection={Uri.EscapeDataString(selection)}&window={window}", ct);

    public async Task<IReadOnlyList<DowntimeReasonDto>> DowntimeReasonsAsync(IReadOnlyList<Guid> machineIds, CancellationToken ct = default) =>
        await Get<List<DowntimeReasonDto>>($"{ApiRoutes.DowntimeReasons}?machines={string.Join(',', machineIds)}", ct);

    public Task<BookStopsResult> BookStopsAsync(BookStopsRequest request, CancellationToken ct = default) =>
        Post<BookStopsResult>(ApiRoutes.BookStops, request, ct);

    // Material

    public Task<DeliveryResult> RecordDeliveryAsync(DeliveryRequest request, CancellationToken ct = default) =>
        Post<DeliveryResult>(ApiRoutes.Deliveries, request, ct);

    public async Task<IReadOnlyList<DeliveryDto>> DeliveriesAsync(DateTimeOffset? from = null, DateTimeOffset? to = null, CancellationToken ct = default) =>
        await Get<List<DeliveryDto>>($"{ApiRoutes.Deliveries}?{Query(("from", from?.ToString("o")), ("to", to?.ToString("o")))}", ct);

    public async Task<IReadOnlyList<LotDto>> LotsAsync(string? material = null, LotState? status = null, CancellationToken ct = default) =>
        await Get<List<LotDto>>($"{ApiRoutes.Lots}?{Query(("material", material), ("status", status?.ToString()))}", ct);

    public Task<LotDto> SetLotStatusAsync(string lot, LotStatusRequest request, CancellationToken ct = default) =>
        Post<LotDto>(ApiRoutes.LotStatus(lot), request, ct);

    // Hilfen

    private static string Query(params (string Key, string? Value)[] items) =>
        string.Join('&', items.Where(i => i.Value is not null).Select(i => $"{i.Key}={Uri.EscapeDataString(i.Value!)}"));

    private async Task<TokenResponse> Store(TokenResponse token)
    {
        await tokens.SetAsync(token);
        return token;
    }

    // Server-Adresse mit abschließendem „/“, damit ein Unterpfad (z. B. https://server/mdc10) erhalten bleibt.
    private static Uri WithSlash(Uri baseAddress) =>
        baseAddress.AbsoluteUri.EndsWith('/') ? baseAddress : new Uri(baseAddress.AbsoluteUri + "/");

    // API-Pfade relativ zur Server-Adresse auflösen: „/api/runtime“ unter https://server/mdc10/ wird
    // https://server/mdc10/api/runtime (IIS-Unteranwendung), nicht https://server/api/runtime.
    private static string Relative(string path) => path.TrimStart('/');

    private async Task<T> Get<T>(string path, CancellationToken ct)
    {
        using var response = await http.GetAsync(Relative(path), ct);
        return await Read<T>(response, ct);
    }

    private async Task<T> Post<T>(string path, object body, CancellationToken ct)
    {
        using var response = await http.PostAsJsonAsync(Relative(path), body, IncludisJson.Options, ct);
        return await Read<T>(response, ct);
    }

    private static async Task<T> Read<T>(HttpResponseMessage response, CancellationToken ct)
    {
        if (!response.IsSuccessStatusCode)
        {
            string message;
            try
            {
                message = (await response.Content.ReadFromJsonAsync<ApiError>(IncludisJson.Options, ct))?.Error ?? response.ReasonPhrase ?? "Fehler";
            }
            catch (Exception ex) when (ex is System.Text.Json.JsonException or NotSupportedException)
            {
                message = response.StatusCode == HttpStatusCode.Unauthorized ? "Bitte anmelden." : $"Fehler {(int)response.StatusCode}";
            }

            throw new ApiException((int)response.StatusCode, message);
        }

        return (await response.Content.ReadFromJsonAsync<T>(IncludisJson.Options, ct))!;
    }
}
