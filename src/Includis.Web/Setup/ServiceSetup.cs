using System.Security.Claims;
using System.Text.Json.Serialization;
using Includis.Application;
using Includis.Core.Security;
using Includis.Infrastructure;
using Includis.Web.Localization;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;

namespace Includis.Web.Setup;

/// <summary>Einstellungen aus appsettings.json, Abschnitt „Includis“.</summary>
public sealed class IncludisOptions
{
    /// <summary>Ordner der Dateiablage (bis zur Umstellung auf EF Core).</summary>
    public string DataDirectory { get; set; } = "data";

    /// <summary>Startkennwort für „admin“ beim ersten Start; leer = zufällig, wird ins Log geschrieben.</summary>
    public string? AdminPassword { get; set; }

    /// <summary>Beispieldaten anlegen (zwei Maschinen, Auftrag, Werker mit RFID 0001).</summary>
    public bool DemoData { get; set; }

    /// <summary>Schlüssel für Edge-Collector, ERP und KI-Assistenten (Header X-Api-Key oder Bearer).</summary>
    public List<string> ApiKeys { get; set; } = [];

    public SmtpOptions Smtp { get; set; } = new();
}

public static class ServiceSetup
{
    public static WebApplicationBuilder AddIncludis(this WebApplicationBuilder builder)
    {
        var options = builder.Configuration.GetSection("Includis").Get<IncludisOptions>() ?? new IncludisOptions();
        var dataDirectory = Path.IsPathRooted(options.DataDirectory)
            ? options.DataDirectory
            : Path.Combine(builder.Environment.ContentRootPath, options.DataDirectory);

        builder.Services.AddSingleton(options);
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton(_ => IncludisDataFactory.Files(dataDirectory));
        builder.Services.AddSingleton<INotificationSender>(_ => new SmtpNotificationSender(options.Smtp));
        builder.Services.AddSingleton<OrderService>();
        builder.Services.AddSingleton<KpiService>();
        builder.Services.AddSingleton<DowntimeService>();
        builder.Services.AddSingleton<ToolLifeService>();
        builder.Services.AddSingleton<AlertService>();
        builder.Services.AddSingleton<SignalIngestService>();
        builder.Services.AddSingleton<MachineStatusService>();
        builder.Services.AddSingleton<AccessService>();
        builder.Services.AddSingleton<Texts>();
        builder.Services.AddHostedService<AlertWorker>();

        builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));

        builder.Services
            .AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
            .AddCookie(o =>
            {
                o.LoginPath = "/anmelden";
                o.AccessDeniedPath = "/anmelden";
                o.ExpireTimeSpan = TimeSpan.FromHours(12);
                o.SlidingExpiration = true;
            });
        builder.Services.AddAuthorization(o =>
        {
            foreach (var activity in Activities.All)
            {
                o.AddPolicy(activity, p => p.RequireClaim(ClaimNames.Activity, activity));
            }
        });
        builder.Services.AddCascadingAuthenticationState();
        return builder;
    }

    /// <summary>Grunddaten anlegen; ein erzeugtes Startkennwort wird einmalig geloggt.</summary>
    public static void SeedIncludis(this WebApplication app)
    {
        var options = app.Services.GetRequiredService<IncludisOptions>();
        var data = app.Services.GetRequiredService<IncludisData>();
        var password = Seed.EnsureBaseData(data, options.AdminPassword, options.DemoData);
        if (password is not null && string.IsNullOrWhiteSpace(options.AdminPassword))
        {
            app.Logger.LogWarning("Benutzer „admin“ angelegt. Startkennwort: {Password} – bitte nach der ersten Anmeldung ändern.", password);
        }
    }

    /// <summary>Anmeldung per Formular (Kennwort) und Abmeldung.</summary>
    public static void MapAccountEndpoints(this WebApplication app)
    {
        app.MapPost("/konto/anmelden", async (HttpContext http, AccessService access) =>
        {
            var form = await http.Request.ReadFormAsync();
            var user = access.Login(form["login"].ToString(), form["password"].ToString());
            var returnUrl = form["returnUrl"].ToString();
            if (user is null)
            {
                return Results.Redirect("/anmelden?fehler=1");
            }

            await http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, PrincipalFor(user, access));
            return Results.Redirect(Uri.IsWellFormedUriString(returnUrl, UriKind.Relative) && returnUrl.StartsWith('/') ? returnUrl : "/");
        }).DisableAntiforgery();

        app.MapPost("/konto/abmelden", async (HttpContext http) =>
        {
            await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return Results.Redirect("/anmelden");
        }).DisableAntiforgery();
    }

    public static ClaimsPrincipal PrincipalFor(User user, AccessService access)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new(ClaimTypes.Name, user.DisplayName),
            new(ClaimNames.Language, user.Language),
        };
        claims.AddRange(access.ActivitiesOf(user.Id).Select(a => new Claim(ClaimNames.Activity, a)));
        return new ClaimsPrincipal(new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme));
    }
}

public static class ClaimNames
{
    public const string Activity = "includis:activity";
    public const string Language = "includis:language";
}

/// <summary>Prüft regelmäßig auf lange ungebuchte Stillstände.</summary>
public sealed class AlertWorker(AlertService alerts, DowntimeService downtimes, ILogger<AlertWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                alerts.CheckUnbookedDowntimes(downtimes);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Alarmprüfung fehlgeschlagen");
            }
        }
    }
}
