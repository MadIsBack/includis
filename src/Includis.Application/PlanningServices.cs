using System.Text.Json;
using Includis.Core.Domain;
using Includis.Core.Time;

namespace Includis.Application;

/// <summary>Geplanter Abschnitt eines Auftrags auf der Plantafel.</summary>
public sealed record PlannedSlot(ProductionOrder Order, Machine Machine, DateTimeOffset Start, DateTimeOffset End, long RemainingQuantity, bool Late);

/// <summary>
/// Feinplanung: Reihenfolge je Maschine, Termine aus Werkskalender und Solllaufzeit
/// (Restmenge × Soll-Takt / Multiplikator / erwartete Leistung, plus Rüstzeit).
/// </summary>
public sealed class ScheduleService(IncludisData data, OrderService orders, KpiService kpis, TimeProvider time)
{
    private static readonly TimeSpan Horizon = TimeSpan.FromDays(90);

    public IReadOnlyList<ProductionOrder> Queue(Guid machineId) =>
        [.. orders.OpenOrders(machineId)
            .OrderBy(o => o.Status == OrderStatus.Created ? 1 : 0)
            .ThenBy(o => o.Sequence ?? int.MaxValue)
            .ThenBy(o => o.DueDate ?? DateTimeOffset.MaxValue)
            .ThenBy(o => o.Number)];

    public IReadOnlyList<PlannedSlot> Plan(Guid machineId) => Plan(machineId, []);

    private IReadOnlyList<PlannedSlot> Plan(Guid machineId, HashSet<Guid> visiting)
    {
        if (!visiting.Add(machineId))
        {
            return []; // Arbeitsgänge im Kreis über Maschinen: Abhängigkeit hier nicht weiter verfolgen
        }

        var machine = data.Machines.Get(machineId) ?? throw new IncludisException("Die Maschine gibt es nicht.");
        var now = time.GetUtcNow();
        var free = new Queue<TimeInterval>(data.CalendarOf(machine).GetPlannedIntervals(new TimeInterval(now, now + Horizon)));
        var performance = Math.Clamp(data.Settings.PlanningPerformance, 0.1, 1.5);
        var cursor = now;
        var result = new List<PlannedSlot>();

        foreach (var order in Queue(machineId))
        {
            var produced = order.Status == OrderStatus.Created ? 0 : kpis.ForOrder(order.Id).Quantities.Produced;
            var remaining = Math.Max(0, order.TargetQuantity - produced);
            var work = TimeSpan.FromTicks((long)(order.TargetCycle.Ticks * (double)remaining / order.Multiplier / performance));
            if (order.Status is OrderStatus.Created or OrderStatus.Setup)
            {
                work += TimeSpan.FromMinutes(order.PlannedSetupMinutes);
            }

            // Mehrstufigkeit: frühestens, wenn der vorherige Arbeitsgang laut Arbeitsplan weit genug ist.
            if (order.Status == OrderStatus.Created && Routing.Predecessor(data, order) is { Status: not OrderStatus.Finished } previous
                && Routing.Rule(data, order) is { } rule)
            {
                var previousSlot = Plan(previous.MachineId, [.. visiting]).FirstOrDefault(p => p.Order.Id == previous.Id);
                if (previousSlot is not null)
                {
                    var earliest = previousSlot.Start + (previousSlot.End - previousSlot.Start) * (Math.Clamp(rule.StartAfterPercent, 0, 100) / 100.0);
                    if (earliest > cursor)
                    {
                        cursor = earliest;
                    }
                }
            }

            var start = (DateTimeOffset?)null;
            while (work > TimeSpan.Zero && free.Count > 0)
            {
                var slot = free.Peek();
                var begin = slot.Start > cursor ? slot.Start : cursor;
                if (begin >= slot.End)
                {
                    free.Dequeue();
                    continue;
                }

                start ??= begin;
                var available = slot.End - begin;
                if (available > work)
                {
                    cursor = begin + work;
                    work = TimeSpan.Zero;
                }
                else
                {
                    work -= available;
                    cursor = slot.End;
                    free.Dequeue();
                }
            }

            var end = work > TimeSpan.Zero ? cursor + work : cursor;
            start ??= cursor;
            result.Add(new PlannedSlot(order, machine, start.Value, end, remaining, order.DueDate is { } due && end > due));
        }

        return result;
    }

    /// <summary>Verschiebt einen Auftrag an eine Position, auch auf eine andere Maschine (nur wenn noch nicht begonnen).</summary>
    public void Move(Guid orderId, Guid targetMachineId, int position)
    {
        var order = data.Orders.Get(orderId) ?? throw new IncludisException("Den Auftrag gibt es nicht.");
        if (order.MachineId != targetMachineId)
        {
            if (order.Status != OrderStatus.Created)
            {
                throw new IncludisException("Ein begonnener Auftrag kann nicht auf eine andere Maschine verschoben werden.");
            }

            if (data.Machines.Get(targetMachineId) is null)
            {
                throw new IncludisException("Die Maschine gibt es nicht.");
            }

            order = order with { MachineId = targetMachineId };
            data.Orders.Save(order);
        }

        var queue = Queue(targetMachineId).Where(o => o.Id != orderId && o.Status == OrderStatus.Created).ToList();
        queue.Insert(Math.Clamp(position, 0, queue.Count), order);
        for (var i = 0; i < queue.Count; i++)
        {
            data.Orders.Save((data.Orders.Get(queue[i].Id) ?? queue[i]) with { Sequence = (i + 1) * 10 });
        }
    }
}

/// <summary>Rückmeldung abgeschlossener Aufträge an das ERP über eine Ausgangswarteschlange.</summary>
public sealed class ErpFeedbackService
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = false };
    private readonly IncludisData _data;
    private readonly KpiService _kpis;
    private readonly OrderService _orders;
    private readonly TimeProvider _time;

    public ErpFeedbackService(IncludisData data, KpiService kpis, OrderService orders, TimeProvider time)
    {
        _data = data;
        _kpis = kpis;
        _orders = orders;
        _time = time;
        orders.Finished += order => Enqueue(order.Id);
    }

    public ErpFeedback? Enqueue(Guid orderId)
    {
        if (_data.Settings.ErpFeedbackMode == ErpFeedbackMode.Off)
        {
            return null;
        }

        var k = _kpis.ForOrder(orderId);
        var o = k.Order;
        var segments = _orders.Segments(orderId);
        var payload = JsonSerializer.Serialize(new
        {
            order = o.Number,
            operation = o.Operation,
            article = _data.Articles.Get(o.ArticleId)?.Number,
            machine = _data.Machines.Get(o.MachineId)?.Number,
            status = o.Status.ToString(),
            targetQuantity = o.TargetQuantity,
            produced = k.Quantities.Produced,
            good = k.Quantities.Good,
            scrap = k.Quantities.Scrap,
            startupScrap = k.Quantities.StartupScrap,
            start = segments.Count > 0 ? segments.Min(s => s.Interval.Start) : (DateTimeOffset?)null,
            end = segments.Count > 0 ? segments.Max(s => s.Interval.End) : (DateTimeOffset?)null,
            runHours = k.Times is null ? 0 : Math.Round(k.Times.ActualRunTime.TotalHours, 3),
            setupHours = Math.Round(segments.Where(s => s.Status == OrderStatus.Setup).Sum(s => s.Interval.Duration.TotalHours), 3),
            interruptedHours = Math.Round(segments.Where(s => s.Status == OrderStatus.Interrupted).Sum(s => s.Interval.Duration.TotalHours), 3),
        }, Json);
        var feedback = new ErpFeedback(Guid.NewGuid(), orderId, _time.GetUtcNow(), payload);
        _data.ErpFeedbacks.Save(feedback);
        return feedback;
    }

    public IReadOnlyList<ErpFeedback> Pending() =>
        [.. _data.ErpFeedbacks.All().Where(f => f.State != FeedbackState.Sent && f.Attempts < 20).OrderBy(f => f.CreatedAt)];

    public void MarkSent(ErpFeedback f) => _data.ErpFeedbacks.Save(f with { State = FeedbackState.Sent, SentAt = _time.GetUtcNow(), LastError = null });

    /// <summary>Wird bei einer fehlgeschlagenen Rückmeldung ausgelöst (für Benachrichtigungen).</summary>
    public event Action<ErpFeedback, string>? Failed;

    public void MarkFailed(ErpFeedback f, string error)
    {
        _data.ErpFeedbacks.Save(f with { State = FeedbackState.Failed, Attempts = f.Attempts + 1, LastError = error });
        Failed?.Invoke(f, error);
    }
}
