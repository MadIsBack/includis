namespace Includis.Core.Domain;

/// <summary>Versandweg einer Benachrichtigung.</summary>
public enum NotificationChannelKind
{
    /// <summary>E-Mail über den SMTP-Server der Installation.</summary>
    Email,

    /// <summary>SMS über ein HTTP-Gateway (z. B. sipgate, Twilio, LINK Mobility, Vonage).</summary>
    Sms,

    /// <summary>WhatsApp Business Cloud API (Meta). Außerhalb eines 24-h-Gesprächs nur mit freigegebener Vorlage.</summary>
    WhatsApp,

    /// <summary>Microsoft Teams über einen Workflow-Webhook („Bei Eingang einer Webhook-Anforderung posten“).</summary>
    Teams,

    /// <summary>Telegram-Bot.</summary>
    Telegram,

    /// <summary>Push aufs Handy über ntfy (selbst gehostet oder ntfy.sh).</summary>
    Push,

    /// <summary>Beliebiger HTTP-Endpunkt (JSON), z. B. für Andon-Leuchten, Leitsysteme, Rufanlagen, Slack.</summary>
    Webhook,
}

/// <summary>Anlass einer Benachrichtigung.</summary>
public enum NotificationEvent
{
    UnbookedDowntime,
    ToolLifeWarning,
    ToolLifeExceeded,
    ProcessLimit,
    CycleTolerance,
    MaintenanceDue,
    ManualTask,
    OrderFinished,
    ErpFeedbackFailed,
}

/// <summary>Eingerichteter Versandweg mit Zugangsdaten.</summary>
public sealed record NotificationChannel(Guid Id, string Name, NotificationChannelKind Kind) : IEntity
{
    /// <summary>Adresse des Dienstes: Gateway-URL, Webhook-URL, ntfy-Server, WhatsApp-Telefonnummern-Id.</summary>
    public string? Url { get; init; }

    /// <summary>API-Schlüssel bzw. Bot-Token.</summary>
    public string? Token { get; init; }

    /// <summary>Absender (SMS-Absenderkennung, WhatsApp-Vorlagenname).</summary>
    public string? Sender { get; init; }

    public bool Enabled { get; init; } = true;
}

/// <summary>Empfänger in einer Regel: Versandweg plus Adresse (E-Mail, Telefonnummer, Chat-Id, Topic).</summary>
public sealed record NotificationTarget(Guid ChannelId, string Address);

/// <summary>Wer bei welchem Anlass an welchen Maschinen benachrichtigt wird.</summary>
public sealed record NotificationRule(Guid Id, string Name) : IEntity
{
    public IReadOnlyList<NotificationEvent> Events { get; init; } = [];

    /// <summary>Nur diese Maschinen (leer und <see cref="GroupIds"/> leer = alle).</summary>
    public IReadOnlyList<Guid> MachineIds { get; init; } = [];

    public IReadOnlyList<Guid> GroupIds { get; init; } = [];

    public IReadOnlyList<NotificationTarget> Targets { get; init; } = [];

    public bool Enabled { get; init; } = true;
}

/// <summary>Protokoll jedes Versands.</summary>
public sealed record NotificationLogEntry(Guid Id, DateTimeOffset Timestamp, string Channel, string Address, string Subject, bool Success) : IEntity
{
    public string? Error { get; init; }
}

/// <summary>Inhalt eines Berichts.</summary>
public enum ReportKind
{
    Oee,
    Downtimes,
    Orders,
    Scrap,
    Energy,
}

/// <summary>Berichtszeitraum, immer der zuletzt abgeschlossene.</summary>
public enum ReportPeriod
{
    LastShift,
    Yesterday,
    LastWeek,
    LastMonth,
}

/// <summary>Versandrhythmus.</summary>
public enum ReportSchedule
{
    /// <summary>Nach jedem Schichtende.</summary>
    AfterShift,

    Daily,

    Weekly,

    Monthly,
}

/// <summary>Berichtsabo: welcher Bericht wann an wen per E-Mail geht.</summary>
public sealed record ReportSubscription(Guid Id, string Name) : IEntity
{
    public IReadOnlyList<ReportKind> Kinds { get; init; } = [ReportKind.Oee, ReportKind.Downtimes];

    public ReportPeriod Period { get; init; } = ReportPeriod.Yesterday;

    public ReportSchedule Schedule { get; init; } = ReportSchedule.Daily;

    /// <summary>Uhrzeit (Ortszeit des Werks) für tägliche, wöchentliche und monatliche Berichte.</summary>
    public TimeOnly SendAt { get; init; } = new(6, 30);

    /// <summary>Wochentag für wöchentliche Berichte.</summary>
    public DayOfWeek WeekDay { get; init; } = DayOfWeek.Monday;

    public IReadOnlyList<Guid> MachineIds { get; init; } = [];

    public IReadOnlyList<Guid> GroupIds { get; init; } = [];

    public IReadOnlyList<string> Recipients { get; init; } = [];

    /// <summary>Tabellen zusätzlich als CSV-Anhang für Excel.</summary>
    public bool AttachCsv { get; init; } = true;

    public bool Enabled { get; init; } = true;

    /// <summary>Zeitpunkt des letzten Versands; verhindert doppelten Versand.</summary>
    public DateTimeOffset? LastSentAt { get; init; }
}
