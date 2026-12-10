using Includis.Core.Domain;
using Includis.Core.Time;

namespace Includis.Application;

/// <summary>
/// Speicher für Entitäten. Heute als JSON-Dateien umgesetzt, später mit EF Core
/// (SQL Server, Oracle, PostgreSQL). Die Fachlogik hängt nur an dieser Schnittstelle.
/// </summary>
public interface IRepository<T>
    where T : class, IEntity
{
    IReadOnlyList<T> All();

    T? Get(Guid id);

    void Save(T entity);

    void Delete(Guid id);
}

/// <summary>Art eines Maschinensignals.</summary>
public enum SignalKind
{
    /// <summary>„Maschine läuft“ 1/0; den Zustand entscheidet die Datenerfassung.</summary>
    Running,

    /// <summary>„Taktzeit“: Zeitwert des abgeschlossenen Takts in Sekunden.</summary>
    CycleTime,

    /// <summary>„Stückzahl“: Anzahl Hübe (meist 1 je Impuls).</summary>
    Stroke,

    /// <summary>Messwert eines Kanals (Prozesswert oder Zählerstand); Kanalname in <see cref="SignalRecord.Channel"/>.</summary>
    Process,
}

/// <summary>Gespeichertes Maschinensignal (Rohdaten, unveränderlich).</summary>
public sealed record SignalRecord(Guid MachineId, DateTimeOffset Timestamp, SignalKind Kind, double Value)
{
    /// <summary>Kanalname bei Prozess- und Energiewerten.</summary>
    public string? Channel { get; init; }
}

/// <summary>Ablage der Rohsignale je Maschine.</summary>
public interface ISignalStore
{
    void Append(IReadOnlyCollection<SignalRecord> signals);

    IReadOnlyList<SignalRecord> Read(Guid machineId, TimeInterval period);

    /// <summary>Letztes Signal der Art vor dem Zeitpunkt (für den Anfangszustand eines Zeitraums).</summary>
    SignalRecord? LastBefore(Guid machineId, SignalKind kind, DateTimeOffset instant);
}

/// <summary>Versand von Benachrichtigungen (z. B. E-Mail).</summary>
public interface INotificationSender
{
    Task SendAsync(IReadOnlyCollection<string> recipients, string subject, string body, CancellationToken cancellationToken);
}
