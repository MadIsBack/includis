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

    /// <summary>
    /// Gefilterte Abfrage. Bei einer Datenbank läuft der Filter in der Datenbank, deshalb nur übersetzbare
    /// Ausdrücke verwenden (Vergleiche, &&, ||, Contains auf Listen) – keine eigenen Methoden.
    /// Für große Tabellen (Ereignisse, Buchungen) immer statt <see cref="All"/> verwenden.
    /// </summary>
    IReadOnlyList<T> Where(System.Linq.Expressions.Expression<Func<T, bool>> predicate);

    /// <summary>Beliebige Abfrage (Sortieren, Begrenzen, Gruppieren); bei einer Datenbank dort ausgeführt.</summary>
    IReadOnlyList<TResult> Query<TResult>(Func<IQueryable<T>, IQueryable<TResult>> query);

    T? Get(Guid id);

    void Save(T entity);

    void Delete(Guid id);

    /// <summary>Löscht alle passenden Einträge (bei einer Datenbank in einem Befehl). Gibt die Anzahl zurück.</summary>
    int DeleteWhere(System.Linq.Expressions.Expression<Func<T, bool>> predicate);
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

    /// <summary>Nur Signale einer Art (z. B. „läuft“), bei einer Datenbank dort gefiltert.</summary>
    IReadOnlyList<SignalRecord> Read(Guid machineId, SignalKind kind, TimeInterval period) =>
        [.. Read(machineId, period).Where(s => s.Kind == kind)];

    /// <summary>Summe der Werte einer Art (z. B. Hübe), bei einer Datenbank dort gerechnet.</summary>
    double Sum(Guid machineId, SignalKind kind, TimeInterval period) =>
        Read(machineId, period).Where(s => s.Kind == kind).Sum(s => s.Value);

    /// <summary>Erste und letzte Schussnummer im Zeitraum; <c>null</c>, wenn die Ablage keine Schüsse nummeriert.</summary>
    Core.Domain.ShotRange? ShotRange(Guid machineId, DateTimeOffset from, DateTimeOffset to) => null;
}

/// <summary>Anhang einer E-Mail.</summary>
public sealed record MailAttachment(string FileName, string ContentType, byte[] Content);

/// <summary>E-Mail mit Text, optional HTML und Anhängen.</summary>
public sealed record MailMessageData(IReadOnlyList<string> To, string Subject, string TextBody)
{
    public string? HtmlBody { get; init; }

    public IReadOnlyList<MailAttachment> Attachments { get; init; } = [];
}

/// <summary>Versendet E-Mails (SMTP). Wirft bei Fehlern, damit der Aufrufer protokollieren kann.</summary>
public interface IMailSender
{
    bool IsConfigured { get; }

    Task SendAsync(MailMessageData message, CancellationToken cancellationToken);
}
