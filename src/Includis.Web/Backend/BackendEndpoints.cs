using System.Security.Claims;
using Includis.Application;
using Includis.Contracts;
using Includis.Web.Api;
using Includis.Web.Setup;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.BearerToken;
using Microsoft.Extensions.Options;

namespace Includis.Web.Backend;

/// <summary>
/// Anmeldung per Token und die Endpunkte, über die alle Oberflächen arbeiten (Web, App, Fremdsysteme).
/// Pfade stehen in <see cref="ApiRoutes"/>, Datenobjekte in Includis.Contracts.
/// </summary>
public static class BackendEndpoints
{
    /// <summary>Name des Token-Verfahrens (ASP.NET Core „BearerToken“, ohne NuGet).</summary>
    public const string TokenScheme = "Token";

    /// <summary>Wählt je Aufruf Cookie (Blazor-Server-Seiten) oder Token (API, WebAssembly, App).</summary>
    public const string SmartScheme = "Includis";

    public static void MapBackend(this WebApplication app)
    {
        // Anmeldung: ohne vorherige Anmeldung erreichbar.
        var auth = app.MapGroup(string.Empty).DisableAntiforgery();
        auth.MapPost(ApiRoutes.Login, (LoginRequest req, AccessService access) =>
        {
            var user = access.Login(req.Login, req.Password);
            return user is null
                ? Results.Json(new ApiError("Benutzername oder Kennwort falsch."), statusCode: StatusCodes.Status401Unauthorized)
                : Results.SignIn(Principal(user, access, terminal: false), authenticationScheme: TokenScheme);
        });
        auth.MapPost(ApiRoutes.TerminalLogin, (TerminalLoginRequest req, AccessService access, IncludisData data) =>
        {
            if (data.Settings.TerminalLogin == TerminalLoginMode.None)
            {
                return Results.Json(new ApiError("Am Werkstatt-Terminal ist keine Anmeldung eingestellt."), statusCode: StatusCodes.Status400BadRequest);
            }

            var user = access.TerminalLogin(req.Identifier, req.Password);
            return user is null
                ? Results.Json(new ApiError("Anmeldung nicht erkannt."), statusCode: StatusCodes.Status401Unauthorized)
                : Results.SignIn(Principal(user, access, terminal: true), authenticationScheme: TokenScheme);
        });
        auth.MapPost(ApiRoutes.Refresh, (RefreshRequest req, IOptionsMonitor<BearerTokenOptions> options, IncludisData data, AccessService access, TimeProvider time) =>
        {
            var ticket = options.Get(TokenScheme).RefreshTokenProtector.Unprotect(req.RefreshToken);
            if (ticket?.Properties.ExpiresUtc is not { } expires || time.GetUtcNow() >= expires
                || !Guid.TryParse(ticket.Principal.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var id)
                || data.Users.Get(id) is not { IsActive: true } user)
            {
                return Results.Json(new ApiError("Bitte neu anmelden."), statusCode: StatusCodes.Status401Unauthorized);
            }

            // Rechte neu lesen: Änderungen an Rollen gelten spätestens mit dem nächsten Erneuern.
            return Results.SignIn(Principal(user, access, ticket.Principal.HasClaim(ClaimNames.Terminal, "true")), authenticationScheme: TokenScheme);
        });
        auth.MapGet(ApiRoutes.TerminalInfo, (IncludisData data) =>
            new TerminalInfo(Enum.Parse<TerminalLoginKind>(data.Settings.TerminalLogin.ToString()), data.Settings.DefaultLanguage));

        var api = app.MapGroup(string.Empty).AddEndpointFilter(ApiEndpoints.RequireUserOrApiKey).DisableAntiforgery();
        api.MapGet(ApiRoutes.Me, (Caller caller) => caller.CurrentAsync());

        // Leitstand, Übersicht, Laufzeiten
        api.MapGet(ApiRoutes.Selection, (IShopfloorApi s, CancellationToken ct) => s.SelectionAsync(ct));
        api.MapGet(ApiRoutes.Overview, (string? selection, IShopfloorApi s, CancellationToken ct) => s.OverviewAsync(selection ?? Selection.All, ct));
        api.MapGet(ApiRoutes.Runtime, (string? selection, RuntimeWindow? window, IShopfloorApi s, CancellationToken ct) =>
            s.RuntimeAsync(selection ?? Selection.All, window ?? RuntimeWindow.Last24Hours, ct));
        api.MapGet(ApiRoutes.DowntimeReasons, (string? machines, IShopfloorApi s, CancellationToken ct) =>
            s.DowntimeReasonsAsync([.. (machines ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries).Select(Guid.Parse)], ct));
        api.MapPost(ApiRoutes.BookStops, (BookStopsRequest req, IShopfloorApi s, CancellationToken ct) => s.BookStopsAsync(req, ct));

        // Material: Lieferungen per Hand oder von außen (ERP, Übersetzer), Chargen
        api.MapPost(ApiRoutes.Deliveries, async (DeliveryRequest req, IMaterialApi m, CancellationToken ct) =>
        {
            var result = await m.RecordDeliveryAsync(req, ct);
            return result.Created ? Results.Created($"{ApiRoutes.Deliveries}/{result.Delivery.Id}", result) : Results.Ok(result);
        });
        api.MapGet(ApiRoutes.Deliveries, (DateTimeOffset? from, DateTimeOffset? to, IMaterialApi m, CancellationToken ct) => m.DeliveriesAsync(from, to, ct));
        api.MapGet(ApiRoutes.Lots, (string? material, LotState? status, IMaterialApi m, CancellationToken ct) => m.LotsAsync(material, status, ct));
        api.MapPost("/api/material/lots/{lot}/status", (string lot, LotStatusRequest req, IMaterialApi m, CancellationToken ct) => m.SetLotStatusAsync(lot, req, ct));
    }

    public static ClaimsPrincipal Principal(Core.Security.User user, AccessService access, bool terminal)
    {
        var principal = ServiceSetup.PrincipalFor(user, access);
        var identity = new ClaimsIdentity(principal.Claims, TokenScheme);
        if (terminal)
        {
            identity.AddClaim(new Claim(ClaimNames.Terminal, "true"));
        }

        return new ClaimsPrincipal(identity);
    }
}
