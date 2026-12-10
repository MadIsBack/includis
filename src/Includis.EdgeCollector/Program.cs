using Includis.EdgeCollector;
using Includis.EdgeCollector.Signals;

var builder = Host.CreateApplicationBuilder(args);

// Läuft als Windows-Dienst, als systemd-Dienst unter Linux oder im Container.
builder.Services.Configure<SimulatorOptions>(builder.Configuration.GetSection("Simulator"));
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<ISignalSource, SimulatedSignalSource>();
builder.Services.AddSingleton<ISignalSink, LoggingSignalSink>();
builder.Services.AddHostedService<CollectorWorker>();

builder.Build().Run();
