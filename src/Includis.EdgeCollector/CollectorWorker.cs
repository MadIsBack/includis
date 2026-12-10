using Includis.EdgeCollector.Signals;

namespace Includis.EdgeCollector;

/// <summary>Liest Signale aus allen konfigurierten Quellen und gibt sie an das Ziel weiter.</summary>
public sealed class CollectorWorker(
    IEnumerable<ISignalSource> sources,
    ISignalSink sink,
    ILogger<CollectorWorker> logger) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.WhenAll(sources.Select(source => RunSourceAsync(source, stoppingToken)));

    private async Task RunSourceAsync(ISignalSource source, CancellationToken stoppingToken)
    {
        logger.LogInformation("Signalquelle {Source} gestartet", source.Name);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await foreach (var signal in source.ReadAsync(stoppingToken))
                {
                    await sink.WriteAsync(signal, stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Signalquelle {Source} ausgefallen, neuer Versuch in 5 s", source.Name);
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
    }
}
