using System.Collections.Concurrent;
using Includis.Core.Domain;

namespace Includis.Application;

/// <summary>
/// Alarme per E-Mail: Werkzeug erreicht Warnschwelle bzw. Standmenge, Stillstand bleibt zu lange ungebucht.
/// Jeder Anlass wird nur einmal gemeldet.
/// </summary>
public sealed class AlertService(IncludisData data, INotificationSender sender, TimeProvider time)
{
    private readonly ConcurrentDictionary<string, DateTimeOffset> _sent = new();

    public void OnToolStrokes(Tool before, Tool after)
    {
        if (after.ToolLifeStrokes is not > 0)
        {
            return;
        }

        var life = after.ToolLifeStrokes.Value;
        var warnAt = (long)(life * after.ToolLifeWarningShare);
        if (before.StrokesSinceReset < life && after.StrokesSinceReset >= life)
        {
            Notify($"tool-exceeded-{after.Id}-{life}", $"Werkzeug {after.Number}: Standmenge erreicht",
                $"Werkzeug {after.Number} ({after.Name}) hat {after.StrokesSinceReset} von {life} Hüben erreicht.");
        }
        else if (before.StrokesSinceReset < warnAt && after.StrokesSinceReset >= warnAt)
        {
            Notify($"tool-warning-{after.Id}-{warnAt}", $"Werkzeug {after.Number}: Standmenge bald erreicht",
                $"Werkzeug {after.Number} ({after.Name}) steht bei {after.StrokesSinceReset} von {life} Hüben.");
        }
    }

    /// <summary>Prüft alle Maschinen auf lange ungebuchte Stillstände. Wird regelmäßig aufgerufen.</summary>
    public void CheckUnbookedDowntimes(DowntimeService downtimes)
    {
        var minutes = data.Settings.UnbookedDowntimeAlertMinutes;
        if (minutes <= 0)
        {
            return;
        }

        var now = time.GetUtcNow();
        foreach (var machine in data.Machines.All())
        {
            foreach (var stop in downtimes.OpenStops(machine.Id, TimeSpan.FromHours(8)))
            {
                if (stop.Interval.Duration >= TimeSpan.FromMinutes(minutes) && stop.Interval.End >= now.AddMinutes(-2))
                {
                    Notify($"unbooked-{machine.Id}-{stop.Interval.Start:O}", $"Maschine {machine.Number}: Stillstand ohne Grund",
                        $"Maschine {machine.Number} steht seit {stop.Interval.Start.ToLocalTime():HH:mm} Uhr ({(int)stop.Interval.Duration.TotalMinutes} min) ohne gebuchten Grund.");
                }
            }
        }
    }

    /// <summary>Meldet eine neue Aufgabe (Prozessgrenze, Taktzeit, Wartung) per E-Mail.</summary>
    public void NotifyTask(ShopfloorTask task) => Notify($"task-{task.Id}", task.Title, task.Details ?? task.Title);

    private void Notify(string key, string subject, string body)
    {
        var recipients = data.Settings.AlertRecipients;
        if (recipients.Count == 0 || !_sent.TryAdd(key, time.GetUtcNow()))
        {
            return;
        }

        _ = sender.SendAsync(recipients, subject, body, CancellationToken.None);
    }
}
