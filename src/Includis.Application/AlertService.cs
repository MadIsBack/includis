using Includis.Core.Domain;

namespace Includis.Application;

/// <summary>
/// Erkennt Anlässe für Benachrichtigungen (Werkzeug, ungebuchter Stillstand, Aufgaben, Auftragsende) und gibt sie
/// an den <see cref="NotificationService"/> weiter, der nach Regeln per E-Mail, SMS, WhatsApp usw. verteilt.
/// Jeder Anlass wird nur einmal gemeldet.
/// </summary>
public sealed class AlertService(IncludisData data, NotificationService notifications, TimeProvider time)
{
    public void OnToolStrokes(Tool before, Tool after, Guid? machineId = null)
    {
        if (after.ToolLifeStrokes is not > 0)
        {
            return;
        }

        var life = after.ToolLifeStrokes.Value;
        var warnAt = (long)(life * after.ToolLifeWarningShare);
        if (before.StrokesSinceReset < life && after.StrokesSinceReset >= life)
        {
            Notify($"tool-exceeded-{after.Id}-{life}", NotificationEvent.ToolLifeExceeded, machineId, $"Werkzeug {after.Number}: Standmenge erreicht",
                $"Werkzeug {after.Number} ({after.Name}) hat {after.StrokesSinceReset} von {life} Hüben erreicht.");
        }
        else if (before.StrokesSinceReset < warnAt && after.StrokesSinceReset >= warnAt)
        {
            Notify($"tool-warning-{after.Id}-{warnAt}", NotificationEvent.ToolLifeWarning, machineId, $"Werkzeug {after.Number}: Standmenge bald erreicht",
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
                    var since = TimeZoneInfo.ConvertTime(stop.Interval.Start, data.TimeZoneOf(machine));
                    Notify($"unbooked-{machine.Id}-{stop.Interval.Start:O}", NotificationEvent.UnbookedDowntime, machine.Id, $"{machine.Number}: Stillstand ohne Grund",
                        $"{machine.Number} ({machine.Name}) steht seit {since:HH:mm} Uhr ({(int)stop.Interval.Duration.TotalMinutes} min) ohne gebuchten Grund.");
                }
            }
        }
    }

    /// <summary>Meldet eine neue Aufgabe (Prozessgrenze, Taktzeit, Wartung, manuell).</summary>
    public void NotifyTask(ShopfloorTask task)
    {
        var ev = task.Kind switch
        {
            TaskKind.ProcessLimit => NotificationEvent.ProcessLimit,
            TaskKind.CycleTolerance => NotificationEvent.CycleTolerance,
            TaskKind.Maintenance => NotificationEvent.MaintenanceDue,
            TaskKind.ToolLife => NotificationEvent.ToolLifeWarning,
            _ => NotificationEvent.ManualTask,
        };
        Notify($"task-{task.Id}", ev, task.MachineId, task.Title, task.Details ?? task.Title);
    }

    /// <summary>Meldet das Ende eines Auftrags.</summary>
    public void OnOrderFinished(ProductionOrder order)
    {
        var article = data.Articles.Get(order.ArticleId);
        Notify($"order-finished-{order.Id}", NotificationEvent.OrderFinished, order.MachineId, $"Auftrag {order.Number} beendet",
            $"Auftrag {order.Number} ({article?.Number} {article?.Name}) ist beendet. Sollmenge {order.TargetQuantity:N0}.");
    }

    /// <summary>Meldet eine fehlgeschlagene ERP-Rückmeldung.</summary>
    public void OnErpFeedbackFailed(ErpFeedback feedback, string error)
    {
        var order = data.Orders.Get(feedback.OrderId);
        Notify($"erp-failed-{feedback.Id}", NotificationEvent.ErpFeedbackFailed, order?.MachineId, $"ERP-Rückmeldung Auftrag {order?.Number} fehlgeschlagen", error);
    }

    private void Notify(string key, NotificationEvent ev, Guid? machineId, string subject, string body) =>
        notifications.Publish(key, new Notification(ev, machineId, subject, body));
}
