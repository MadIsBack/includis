using Includis.EdgeCollector;
using Includis.EdgeCollector.Signals;

var builder = Host.CreateApplicationBuilder(args);

// Läuft als Windows-Dienst, als systemd-Dienst unter Linux oder im Container.
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.Configure<SimulatorOptions>(builder.Configuration.GetSection("Simulator"));
builder.Services.Configure<ModbusOptions>(builder.Configuration.GetSection("Modbus"));
builder.Services.Configure<BackendOptions>(builder.Configuration.GetSection("Backend"));

// Quellen: „Simulator“, „Modbus“. OPC UA und Siemens S7 folgen, sobald die Bibliotheken (NuGet) verfügbar sind.
var sources = builder.Configuration.GetSection("Sources").Get<string[]>() ?? ["Simulator"];
if (sources.Contains("Simulator", StringComparer.OrdinalIgnoreCase))
{
    builder.Services.AddSingleton<ISignalSource, SimulatedSignalSource>();
}

if (sources.Contains("Modbus", StringComparer.OrdinalIgnoreCase))
{
    builder.Services.AddSingleton<ISignalSource, ModbusSignalSource>();
}

// Ziel: „Backend“ sendet an den INCLUDIS-Server (mit Puffer), „Log“ schreibt nur ins Protokoll.
if (string.Equals(builder.Configuration["Sink"], "Backend", StringComparison.OrdinalIgnoreCase))
{
    builder.Services.AddSingleton<BackendSignalSink>();
    builder.Services.AddSingleton<ISignalSink>(sp => sp.GetRequiredService<BackendSignalSink>());
    builder.Services.AddHostedService(sp => sp.GetRequiredService<BackendSignalSink>());
}
else
{
    builder.Services.AddSingleton<ISignalSink, LoggingSignalSink>();
}

builder.Services.AddHostedService<CollectorWorker>();

builder.Build().Run();
