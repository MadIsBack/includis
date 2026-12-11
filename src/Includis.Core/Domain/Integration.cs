namespace Includis.Core.Domain;

/// <summary>Etikettenvorlage in ZPL mit Platzhaltern wie {Auftrag}, {Artikel}, {Menge}.</summary>
public sealed record LabelTemplate(Guid Id, string Name, string Content) : IEntity;

/// <summary>Netzwerk-Etikettendrucker (Raw-Druck über TCP, üblich Port 9100).</summary>
public sealed record LabelPrinter(Guid Id, string Name, string Host, int Port) : IEntity;

/// <summary>Dokument am Arbeitsplatz, z. B. Zeichnung oder Arbeitsanweisung zu einem Artikel.</summary>
public sealed record WorkDocument(Guid Id, Guid? ArticleId, string Name, string FileName, string ContentType) : IEntity
{
    public DateTimeOffset UploadedAt { get; init; }
}

public enum FeedbackState
{
    Pending,
    Sent,
    Failed,
}

/// <summary>Rückmeldung eines Auftrags an das ERP (Ausgangswarteschlange).</summary>
public sealed record ErpFeedback(Guid Id, Guid OrderId, DateTimeOffset CreatedAt, string Payload) : IEntity
{
    public FeedbackState State { get; init; } = FeedbackState.Pending;

    public int Attempts { get; init; }

    public string? LastError { get; init; }

    public DateTimeOffset? SentAt { get; init; }
}
