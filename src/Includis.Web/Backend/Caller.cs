using System.Security.Claims;
using Includis.Application;
using Includis.Contracts;
using Microsoft.AspNetCore.Components.Authorization;

namespace Includis.Web.Backend;

/// <summary>
/// Wer ruft die Fachfunktion auf: Benutzer per Token oder Cookie, ein Werker am Terminal, oder ein
/// Fremdsystem mit API-Schlüssel. Funktioniert in API-Aufrufen und, solange es die Blazor-Server-Seiten
/// noch gibt, auch in deren Verbindung.
/// </summary>
public sealed class Caller(IHttpContextAccessor http, IServiceProvider services, AccessService access, IncludisData data)
{
    public const string ApiKeyMarker = "includis:api-key";

    private ClaimsPrincipal? principal;

    public async Task<ClaimsPrincipal> PrincipalAsync()
    {
        if (principal is not null)
        {
            return principal;
        }

        // In einer Blazor-Server-Verbindung gibt es keinen verlässlichen HttpContext; dort gilt der Anmeldestand der Verbindung.
        if (services.GetService<AuthenticationStateProvider>() is { } provider)
        {
            try
            {
                principal = (await provider.GetAuthenticationStateAsync()).User;
                if (principal.Identity?.IsAuthenticated == true)
                {
                    return principal;
                }
            }
            catch (InvalidOperationException)
            {
                // Kein Blazor-Aufruf: weiter mit dem HTTP-Aufruf.
            }
        }

        principal = http.HttpContext?.User ?? new ClaimsPrincipal(new ClaimsIdentity());
        return principal;
    }

    public bool IsApiKey => http.HttpContext?.Items.ContainsKey(ApiKeyMarker) == true;

    public async Task<Guid?> UserIdAsync() =>
        Guid.TryParse((await PrincipalAsync()).FindFirst(ClaimTypes.NameIdentifier)?.Value, out var id) ? id : null;

    /// <summary>Prüft die Tätigkeit im Werk; ein reiner API-Schlüssel darf alles (Integration).</summary>
    public async Task<bool> CanAsync(string activity, Guid plantId)
    {
        var id = await UserIdAsync();
        return id is { } u ? access.Can(u, activity, plantId) : IsApiKey;
    }

    /// <summary>Wie <see cref="CanAsync"/>, wirft sonst eine Meldung mit dem Namen der Tätigkeit (HTTP 403).</summary>
    public async Task RequireAsync(string activity, Guid plantId)
    {
        if (!await CanAsync(activity, plantId))
        {
            throw new ForbiddenException($"Dafür fehlt die Berechtigung „{Core.Security.Activities.DisplayName(activity)}“.");
        }
    }

    public async Task<CurrentUser> CurrentAsync()
    {
        var p = await PrincipalAsync();
        var id = await UserIdAsync() ?? throw new ForbiddenException("Nicht angemeldet.");
        var user = data.Users.Get(id);
        return new CurrentUser(
            id,
            user?.Login ?? string.Empty,
            user?.DisplayName ?? p.Identity?.Name ?? string.Empty,
            [.. p.FindAll(Setup.ClaimNames.Activity).Select(c => c.Value)],
            p.HasClaim(Setup.ClaimNames.Terminal, "true"));
    }
}

/// <summary>Fehlende Berechtigung; die API antwortet mit 403 und der Meldung.</summary>
public sealed class ForbiddenException(string message) : Exception(message);
