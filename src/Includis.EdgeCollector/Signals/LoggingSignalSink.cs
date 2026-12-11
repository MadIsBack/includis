namespace Includis.EdgeCollector.Signals;

/// <summary>
/// Vorläufiges Ziel: schreibt Signale ins Log. Wird ersetzt durch die Übertragung an das
/// Backend (MQTT oder HTTPS) mit lokalem Puffer für Netzausfälle.
/// </summary>
public sealed class LoggingSignalSink(ILogger<LoggingSignalSink> logger) : ISignalSink
{
    public ValueTask WriteAsync(MachineSignal signal, CancellationToken cancellationToken)
    {
        logger.LogInformation(
            "{Machine} {Kind}{Channel} = {Value} @ {Timestamp:O}",
            signal.MachineNumber,
            signal.Kind,
            signal.Channel is null ? string.Empty : $" {signal.Channel}",
            signal.Value,
            signal.Timestamp);
        return ValueTask.CompletedTask;
    }
}
