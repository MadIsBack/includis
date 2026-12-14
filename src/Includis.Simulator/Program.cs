using Includis.Simulator;
using Microsoft.Extensions.Options;

// INCLSim für INCLUDIS 10.1: ersetzt Maschinen und Werker. Aufruf:
//   inclsim                 Simulation (Einstellungen in appsettings.json, Abschnitt „Simulator“)
//   inclsim pruefen         nur lesend: Verbindungen, Stammdaten, Maschinen, Statistik
// Einstellungen lassen sich auch auf der Kommandozeile setzen, z. B. --Simulator:DryRun=false.
var check = args.Length > 0 && (args[0] is "pruefen" or "prüfen" or "check");
var builder = Host.CreateApplicationBuilder(check ? args[1..] : args);
builder.Services.Configure<SimOptions>(builder.Configuration.GetSection("Simulator"));
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton(sp =>
{
    var options = sp.GetRequiredService<IOptions<SimOptions>>().Value;
    if (options.Targets.Count == 0)
    {
        options.Targets.Add(new SimTarget());
    }

    var time = sp.GetRequiredService<TimeProvider>();
    var log = new SimLog(options.LogDirectory, sp.GetRequiredService<ILoggerFactory>().CreateLogger("INCLSim"), time);
    var timeout = TimeSpan.FromSeconds(options.Orders.ActionTimeoutSeconds);
    var targets = options.Targets.Select(t => (ITarget)new ApiTarget(t, timeout)).ToList();
    return new SimEngine(new SimContext(options, targets, log, time));
});

if (check)
{
    using var host = builder.Build();
    await host.Services.GetRequiredService<SimEngine>().CheckAsync(CancellationToken.None);
    return;
}

builder.Services.AddHostedService<SimWorker>();
builder.Build().Run();

/// <summary>Lässt die Simulation als Dienst laufen (Konsole, Windows-Dienst oder systemd).</summary>
internal sealed class SimWorker(SimEngine engine, IHostApplicationLifetime lifetime) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await engine.RunAsync(stoppingToken);
        }
        catch (HttpRequestException ex)
        {
            engine.Context.Log.Write(LogArea.Abweichung, $"Start abgebrochen, Server nicht erreichbar: {ex.Message}");
            lifetime.StopApplication();
        }
    }
}
