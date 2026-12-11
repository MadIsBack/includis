using System.Collections.Concurrent;
using Includis.Core.Domain;

namespace Includis.Application;

/// <summary>Eine Benachrichtigung, unabhängig vom Versandweg.</summary>
public sealed record Notification(NotificationEvent Event, Guid? MachineId, string Subject, string Body);

/// <summary>Ein Versandweg (E-Mail, SMS, WhatsApp, Teams …). Wirft bei Fehlern.</summary>
public interface INotificationTransport
{
    NotificationChannelKind Kind { get; }

    Task SendAsync(NotificationChannel channel, string address, Notification notification, CancellationToken cancellationToken);
}

/// <summary>
/// Verteilt Benachrichtigungen nach Regeln (Anlass, Maschinen/Gruppen) auf die eingerichteten Versandwege
/// und protokolliert jeden Versand. Jeder Anlass (Schlüssel) wird nur einmal gemeldet.
/// </summary>
public sealed class NotificationService(IncludisData data, GroupService groups, IEnumerable<INotificationTransport> transports, TimeProvider time)
{
    private readonly ConcurrentDictionary<string, DateTimeOffset> _sent = new();
    private readonly Dictionary<NotificationChannelKind, INotificationTransport> _transports = transports.ToDictionary(t => t.Kind);

    public static IReadOnlyList<NotificationEvent> AllEvents { get; } = Enum.GetValues<NotificationEvent>();

    public static string EventName(NotificationEvent e) => e switch
    {
        NotificationEvent.UnbookedDowntime => "Stillstand ohne Grund",
        NotificationEvent.ToolLifeWarning => "Werkzeug bald fällig",
        NotificationEvent.ToolLifeExceeded => "Werkzeug Standmenge erreicht",
        NotificationEvent.ProcessLimit => "Prozessgrenze verletzt",
        NotificationEvent.CycleTolerance => "Taktzeit außerhalb Toleranz",
        NotificationEvent.MaintenanceDue => "Wartung fällig",
        NotificationEvent.ManualTask => "Neue Aufgabe",
        NotificationEvent.OrderFinished => "Auftrag beendet",
        NotificationEvent.ErpFeedbackFailed => "ERP-Rückmeldung fehlgeschlagen",
        _ => e.ToString(),
    };

    public static string KindName(NotificationChannelKind k) => k switch
    {
        NotificationChannelKind.Email => "E-Mail",
        NotificationChannelKind.Sms => "SMS",
        NotificationChannelKind.WhatsApp => "WhatsApp",
        NotificationChannelKind.Teams => "Microsoft Teams",
        NotificationChannelKind.Telegram => "Telegram",
        NotificationChannelKind.Push => "Push (ntfy)",
        _ => "Webhook",
    };

    /// <summary>Meldet einen Anlass einmalig; der Versand läuft im Hintergrund.</summary>
    public void Publish(string key, Notification notification)
    {
        if (!_sent.TryAdd(key, time.GetUtcNow()))
        {
            return;
        }

        _ = DispatchAsync(notification, CancellationToken.None);
    }

    /// <summary>Sendet an alle passenden Regeln. Gibt die Zahl erfolgreicher Sendungen zurück.</summary>
    public async Task<int> DispatchAsync(Notification n, CancellationToken cancellationToken)
    {
        var channels = data.NotificationChannels.All().Where(c => c.Enabled).ToDictionary(c => c.Id);
        var targets = data.NotificationRules.All()
            .Where(r => r.Enabled && r.Events.Contains(n.Event) && Matches(r, n.MachineId))
            .SelectMany(r => r.Targets)
            .DistinctBy(t => (t.ChannelId, t.Address.Trim().ToLowerInvariant()))
            .ToList();

        var ok = 0;
        foreach (var target in targets)
        {
            if (channels.TryGetValue(target.ChannelId, out var channel) && await SendAsync(channel, target.Address, n, cancellationToken))
            {
                ok++;
            }
        }

        return ok;
    }

    /// <summary>Testnachricht über einen Versandweg.</summary>
    public Task<bool> SendTestAsync(Guid channelId, string address, CancellationToken cancellationToken)
    {
        var channel = data.NotificationChannels.Get(channelId) ?? throw new IncludisException("Den Versandweg gibt es nicht.");
        return SendAsync(channel, address, new Notification(NotificationEvent.ManualTask, null, "INCLUDIS Testnachricht",
            $"Diese Nachricht bestätigt, dass der Versandweg „{channel.Name}“ funktioniert."), cancellationToken);
    }

    public IReadOnlyList<NotificationLogEntry> Log(int count = 100) =>
        [.. data.NotificationLog.All().OrderByDescending(e => e.Timestamp).Take(count)];

    private bool Matches(NotificationRule rule, Guid? machineId) =>
        machineId is { } m
            ? groups.InScope(m, rule.MachineIds, rule.GroupIds)
            : rule.MachineIds.Count == 0 && rule.GroupIds.Count == 0;

    private async Task<bool> SendAsync(NotificationChannel channel, string address, Notification n, CancellationToken cancellationToken)
    {
        string? error = null;
        try
        {
            if (!_transports.TryGetValue(channel.Kind, out var transport))
            {
                throw new IncludisException($"Für {KindName(channel.Kind)} ist kein Versand eingerichtet.");
            }

            var machine = n.MachineId is { } id ? data.Machines.Get(id) : null;
            var text = machine is null ? n : n with { Subject = n.Subject.StartsWith(machine.Number, StringComparison.Ordinal) ? n.Subject : $"{machine.Number}: {n.Subject}" };
            await transport.SendAsync(channel, address, text, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Benachrichtigungen dürfen die Erfassung nie stören; der Fehler steht im Protokoll.
            error = ex.Message;
        }

        data.NotificationLog.Save(new NotificationLogEntry(Guid.NewGuid(), time.GetUtcNow(), $"{channel.Name} ({KindName(channel.Kind)})", address, n.Subject, error is null) { Error = error });
        TrimLog();
        return error is null;
    }

    private void TrimLog()
    {
        var all = data.NotificationLog.All();
        if (all.Count > 1200)
        {
            foreach (var old in all.OrderByDescending(e => e.Timestamp).Skip(1000).ToList())
            {
                data.NotificationLog.Delete(old.Id);
            }
        }
    }
}

/// <summary>E-Mail als Versandweg für Benachrichtigungen.</summary>
public sealed class EmailTransport(IMailSender mail) : INotificationTransport
{
    public NotificationChannelKind Kind => NotificationChannelKind.Email;

    public Task SendAsync(NotificationChannel channel, string address, Notification notification, CancellationToken cancellationToken)
    {
        if (!mail.IsConfigured)
        {
            throw new IncludisException("Kein SMTP-Server eingerichtet (Includis:Smtp in appsettings.json).");
        }

        return mail.SendAsync(new MailMessageData([address], notification.Subject, notification.Body), cancellationToken);
    }
}
