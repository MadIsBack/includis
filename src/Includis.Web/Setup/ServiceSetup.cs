using System.Security.Claims;
using System.Text.Json.Serialization;
using Includis.Application;
using Includis.Core.Security;
using Includis.Infrastructure;
using Includis.Web.Localization;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;

namespace Includis.Web.Setup;

/// <summary>Einstellungen aus appsettings.json, Abschnitt „Includis“.</summary>
public sealed class IncludisOptions
{
    /// <summary>Ordner der Dateiablage (bis zur Umstellung auf EF Core).</summary>
    public string DataDirectory { get; set; } = "data";

    /// <summary>Startkennwort für „admin“ beim ersten Start; leer = zufällig, wird ins Log geschrieben.</summary>
    public string? AdminPassword { get; set; }

    /// <summary>Kennwort des Anbieter-Benutzers „service“ (Einrichtung: Arbeitsplätze, Kanäle, Import). Leer = kein Anbieter-Zugang.</summary>
    public string? ServicePassword { get; set; }

    /// <summary>Beispieldaten anlegen (zwei Maschinen, Auftrag, Werker mit RFID 0001).</summary>
    public bool DemoData { get; set; }

    /// <summary>Schlüssel für Edge-Collector, ERP und KI-Assistenten (Header X-Api-Key oder Bearer).</summary>
    public List<string> ApiKeys { get; set; } = [];

    /// <summary>Schlüssel, mit denen KI-Assistenten über MCP auch schreiben dürfen (zusätzlich Einstellung „KI darf schreiben“).</summary>
    public List<string> WriteApiKeys { get; set; } = [];

    public SmtpOptions Smtp { get; set; } = new();

    public AiOptions Ai { get; set; } = new();

    /// <summary>Datenbank: Provider „SqlServer“, „PostgreSql“ oder „Files“ (Übergang) und Verbindung.</summary>
    public Data.DatabaseOptions Database { get; set; } = new();
}

/// <summary>Anbindung des KI-Chats (Claude-API von Anthropic).</summary>
public sealed class AiOptions
{
    public string? ApiKey { get; set; }

    public string Model { get; set; } = "claude-sonnet-5-5";

    public string BaseUrl { get; set; } = "https://api.anthropic.com/";

    public int MaxTokens { get; set; } = 2000;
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
        if (options.Database.UsesDatabase)
        {
            var contexts = Data.IncludisDatabase.Factory(options.Database.Kind,
                options.Database.ConnectionString ?? throw new InvalidOperationException("Includis:Database:ConnectionString fehlt."));
            builder.Services.AddSingleton(contexts);
            builder.Services.AddSingleton(sp =>
            {
                Data.IncludisDatabase.EnsureCreated(contexts);
                return Data.IncludisDatabase.Data(contexts, sp.GetRequiredService<TimeProvider>());
            });
        }
        else
        {
            builder.Services.AddSingleton(_ => IncludisDataFactory.Files(dataDirectory));
        }
        builder.Services.AddSingleton<IMailSender>(_ => new SmtpMailSender(options.Smtp));
        builder.Services.AddSingleton(_ => new NotifyHttp(new HttpClient()));
        builder.Services.AddSingleton<INotificationTransport, EmailTransport>();
        builder.Services.AddSingleton<INotificationTransport, SmsTransport>();
        builder.Services.AddSingleton<INotificationTransport, WhatsAppTransport>();
        builder.Services.AddSingleton<INotificationTransport, TeamsTransport>();
        builder.Services.AddSingleton<INotificationTransport, TelegramTransport>();
        builder.Services.AddSingleton<INotificationTransport, PushTransport>();
        builder.Services.AddSingleton<INotificationTransport, WebhookTransport>();
        builder.Services.AddSingleton<NotificationService>();
        builder.Services.AddSingleton<ReportService>();
        builder.Services.AddSingleton<GroupService>();
        builder.Services.AddSingleton<SpecService>();
        builder.Services.AddSingleton<ReasonService>();
        builder.Services.AddSingleton<OrderService>();
        builder.Services.AddSingleton<KpiService>();
        builder.Services.AddSingleton<Components.Shared.MachineViewBuilder>();
        builder.Services.AddSingleton<DowntimeService>();
        builder.Services.AddSingleton<TraceService>();
        builder.Services.AddSingleton<ToolLifeService>();
        builder.Services.AddSingleton<AlertService>();
        builder.Services.AddSingleton<SignalIngestService>();
        builder.Services.AddSingleton<MachineStatusService>();
        builder.Services.AddSingleton<AccessService>();
        builder.Services.AddSingleton<Texts>();
        builder.Services.AddSingleton<TaskService>();
        builder.Services.AddSingleton<MonitoringService>();
        builder.Services.AddSingleton<MaintenanceService>();
        builder.Services.AddSingleton<EnergyService>();
        builder.Services.AddSingleton<ScheduleService>();
        builder.Services.AddSingleton<ErpFeedbackService>();
        builder.Services.AddSingleton<ILabelTransport, TcpLabelTransport>();
        builder.Services.AddSingleton<LabelService>();
        builder.Services.AddSingleton<IDocumentStore>(_ => new FileDocumentStore(dataDirectory));
        builder.Services.AddSingleton<DocumentService>();
        builder.Services.AddSingleton<MasterDataImportService>();
        builder.Services.AddSingleton<InsightService>();
        builder.Services.AddSingleton(options.Ai);
        builder.Services.AddHttpClient();
        builder.Services.AddSingleton(sp => new ErpFeedbackSender(
            sp.GetRequiredService<IncludisData>(), sp.GetRequiredService<ErpFeedbackService>(), sp.GetRequiredService<IHttpClientFactory>().CreateClient("erp")));
        builder.Services.AddSingleton<Ai.IAiClient>(sp => new Ai.AnthropicClient(sp.GetRequiredService<IHttpClientFactory>().CreateClient("ai"), options.Ai));
        builder.Services.AddSingleton<Ai.AiAssistant>();
        builder.Services.AddSingleton<Api.DocumentLinks>();
        builder.Services.AddDataProtection()
            .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(dataDirectory, "keys")));
        builder.Services.AddHostedService<AlertWorker>();

        builder.Services.ConfigureHttpJsonOptions(o => Contracts.IncludisJson.Configure(o.SerializerOptions));

        // Backend für alle Oberflächen; die Blazor-Server-Seiten rufen es direkt, WebAssembly und App über HTTP.
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddScoped<Backend.Caller>();
        builder.Services.AddScoped<Backend.ShopfloorBackend>();
        builder.Services.AddScoped<Contracts.IShopfloorApi>(sp => sp.GetRequiredService<Backend.ShopfloorBackend>());
        builder.Services.AddSingleton<MaterialService>();
        builder.Services.AddScoped<Contracts.IMaterialApi, Backend.MaterialBackend>();

        // Cookie für die Blazor-Server-Seiten, Token für API, WebAssembly und App; API-Schlüssel prüft der API-Filter.
        builder.Services
            .AddAuthentication(o =>
            {
                o.DefaultScheme = Backend.BackendEndpoints.SmartScheme;
                o.DefaultChallengeScheme = Backend.BackendEndpoints.SmartScheme;
            })
            .AddPolicyScheme(Backend.BackendEndpoints.SmartScheme, "Cookie oder Token", o => o.ForwardDefaultSelector = ctx =>
                ctx.Request.Headers.Authorization.ToString().StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
                    && !Api.ApiEndpoints.IsValidKey(ctx.Request, options)
                    ? Backend.BackendEndpoints.TokenScheme
                    : CookieAuthenticationDefaults.AuthenticationScheme)
            .AddCookie(o =>
            {
                o.LoginPath = "/anmelden";
                o.AccessDeniedPath = "/anmelden";
                o.ExpireTimeSpan = TimeSpan.FromHours(12);
                o.SlidingExpiration = true;

                // Die API antwortet mit 401/403 statt auf die Anmeldeseite umzuleiten.
                o.Events.OnRedirectToLogin = ctx => ApiOrRedirect(ctx, StatusCodes.Status401Unauthorized);
                o.Events.OnRedirectToAccessDenied = ctx => ApiOrRedirect(ctx, StatusCodes.Status403Forbidden);
            })
            .AddBearerToken(Backend.BackendEndpoints.TokenScheme, o =>
            {
                o.BearerTokenExpiration = TimeSpan.FromHours(1);
                o.RefreshTokenExpiration = TimeSpan.FromDays(14);
            });
        builder.Services.AddAuthorization(o =>
        {
            foreach (var activity in Activities.AllWithVendor)
            {
                o.AddPolicy(activity, p => p.RequireClaim(ClaimNames.Activity, activity));
            }
        });
        builder.Services.AddCascadingAuthenticationState();
        return builder;
    }

    private static Task ApiOrRedirect(Microsoft.AspNetCore.Authentication.RedirectContext<CookieAuthenticationOptions> ctx, int status)
    {
        if (ctx.Request.Path.StartsWithSegments("/api"))
        {
            ctx.Response.StatusCode = status;
        }
        else
        {
            ctx.Response.Redirect(ctx.RedirectUri);
        }

        return Task.CompletedTask;
    }

    /// <summary>Grunddaten anlegen; ein erzeugtes Startkennwort wird einmalig geloggt.</summary>
    public static void SeedIncludis(this WebApplication app)
    {
        var options = app.Services.GetRequiredService<IncludisOptions>();
        var data = app.Services.GetRequiredService<IncludisData>();
        var password = Seed.EnsureBaseData(data, options.AdminPassword, options.DemoData, options.ServicePassword);

        // Beim Start verdrahten: beendete Aufträge ans ERP melden und benachrichtigen, ERP-Fehler melden.
        var erp = app.Services.GetRequiredService<ErpFeedbackService>();
        var alerts = app.Services.GetRequiredService<AlertService>();
        app.Services.GetRequiredService<OrderService>().Finished += alerts.OnOrderFinished;
        erp.Failed += alerts.OnErpFeedbackFailed;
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
                return Results.Redirect(Local(http, "/anmelden?fehler=1"));
            }

            await http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, PrincipalFor(user, access));
            return Results.Redirect(Uri.IsWellFormedUriString(returnUrl, UriKind.Relative) && returnUrl.StartsWith('/') && !returnUrl.StartsWith("//") ? Local(http, returnUrl) : Local(http, "/"));
        }).DisableAntiforgery();

        app.MapPost("/konto/abmelden", async (HttpContext http) =>
        {
            await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return Results.Redirect(Local(http, "/anmelden"));
        }).DisableAntiforgery();
    }

    /// <summary>Lokale Adresse mit PathBase (IIS-Unteranwendung, z. B. /mdc10); bereits enthaltenen PathBase nicht doppeln.</summary>
    private static string Local(HttpContext http, string path)
    {
        var pathBase = http.Request.PathBase;
        return !pathBase.HasValue || path.StartsWith(pathBase.Value + "/", StringComparison.OrdinalIgnoreCase) || string.Equals(path, pathBase.Value, StringComparison.OrdinalIgnoreCase)
            ? path
            : pathBase.Value + path;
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
    public const string Activity = Contracts.IncludisClaims.Activity;
    public const string Language = Contracts.IncludisClaims.Language;

    /// <summary>Anmeldung am Werkstatt-Terminal (Personalnummer, Ausweis oder Terminal-Kennwort).</summary>
    public const string Terminal = Contracts.IncludisClaims.Terminal;
}

/// <summary>Jede Minute: ungebuchte Stillstände, fällige Wartung, ERP-Rückmeldungen, fällige Berichte.</summary>
public sealed class AlertWorker(
    AlertService alerts,
    DowntimeService downtimes,
    MaintenanceService maintenance,
    ErpFeedbackSender erp,
    ReportService reports,
    IServiceProvider services,
    ILogger<AlertWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                // ErpFeedbackService muss erzeugt sein, damit er das Beenden von Aufträgen mitbekommt.
                services.GetRequiredService<ErpFeedbackService>();
                alerts.CheckUnbookedDowntimes(downtimes);
                maintenance.CheckDue();
                await erp.SendPendingAsync(stoppingToken);
                await reports.SendDueAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Alarmprüfung fehlgeschlagen");
            }
        }
    }
}
