namespace Includis.EdgeCollector.Signals;

/// <summary>Art des Maschinensignals.</summary>
public enum SignalKind
{
    /// <summary>„Maschine läuft“: Wert 1 oder 0, aus der SPS.</summary>
    Running,

    /// <summary>„Taktzeit“: Zeitwert des abgeschlossenen Takts in Sekunden.</summary>
    CycleTime,

    /// <summary>„Stückzahl“: ein Impuls je Hub; Teile = Hübe × Multiplikator des Werkzeugs.</summary>
    Stroke,

    /// <summary>Messwert eines Kanals: Prozesswert (z. B. Temperatur) oder Zählerstand (kWh).</summary>
    Process,
}

/// <summary>Ein erfasstes Signal einer Maschine.</summary>
public sealed record MachineSignal(string MachineNumber, DateTimeOffset Timestamp, SignalKind Kind, double Value, string? Channel = null);

/// <summary>Quelle für Maschinensignale (OPC UA, Siemens S7, digitale E/A oder Simulator).</summary>
public interface ISignalSource
{
    string Name { get; }

    IAsyncEnumerable<MachineSignal> ReadAsync(CancellationToken cancellationToken);
}

/// <summary>Ziel für erfasste Signale; puffert bei Netzausfall lokal.</summary>
public interface ISignalSink
{
    ValueTask WriteAsync(MachineSignal signal, CancellationToken cancellationToken);
}
