using Includis.Calendar;
using Includis.Core.Domain;
using Includis.Core.Time;
using Includis.Kpi;

namespace Includis.Application;

/// <summary>Kennzahlen eines Zeitabschnitts mit Bezeichnung (Schicht, Tag, Woche, Monat).</summary>
public sealed record KpiRow(string Label, TimeInterval Period, MachineKpiResult Result);

/// <summary>Kennzahlen eines Auftrags.</summary>
public sealed record OrderKpi(ProductionOrder Order, QuantityResult Quantities, MachineKpiResult? Times);

/// <summary>Baut aus Rohdaten, Kalender und Buchungen die Eingaben der Kennzahlen-Bibliothek.</summary>
public sealed class KpiService(IncludisData data, OrderService orders, TimeProvider time)
{
    private readonly KpiCache cache = new(data, time);

    /// <summary>Zeitraum auf „bis jetzt“ kürzen: Zukunft hat weder Laufzeit noch Plankapazität.</summary>
    private TimeInterval? UpToNow(TimeInterval period)
    {
        var now = time.GetUtcNow();
        return period.Start >= now ? null : period.End <= now ? period : new TimeInterval(period.Start, now);
    }

    public MachineKpiResult Calculate(Guid machineId, TimeInterval period) => Calculate(machineId, period, orderFilter: null);

    /// <summary>
    /// Kennzahlen eines Arbeitsplatzes. Längere Zeiträume werden an den Schichtgrenzen geteilt; abgeschlossene
    /// Abschnitte kommen aus dem Zwischenspeicher (<see cref="KpiCache"/>), der Rest wird aus den Rohsignalen gerechnet.
    /// </summary>
    public MachineKpiResult Calculate(Guid machineId, TimeInterval period, Guid? orderFilter)
    {
        var clamped = UpToNow(period) ?? new TimeInterval(period.Start, period.Start);
        return cache.Calculate(Machine(machineId), clamped, orderFilter, slice => KpiCalculator.Calculate(BuildInput(machineId, slice, orderFilter)));
    }

    /// <summary>Mehrere Maschinen zusammengefasst (Maschinengruppe, Werk).</summary>
    public MachineKpiResult Calculate(IEnumerable<Guid> machineIds, TimeInterval period) =>
        KpiAggregate.Combine([.. machineIds.Select(id => Calculate(id, period))]);

    /// <summary>Kennzahlen je Schicht laut Kalender der Maschine.</summary>
    public IReadOnlyList<KpiRow> ByShift(Guid machineId, TimeInterval period)
    {
        var machine = Machine(machineId);
        if (UpToNow(period) is not { } clamped)
        {
            return [];
        }

        period = clamped;
        return [.. data.CalendarOf(machine).GetShifts(period)
            .Select(s => new KpiRow($"{s.ProductionDay:dd.MM.yyyy} {s.ShiftName}", s.Interval, Calculate(machineId, s.Interval)))];
    }

    /// <summary>Kennzahlen je Produktionstag, Woche oder Monat für eine oder mehrere Maschinen.</summary>
    public IReadOnlyList<KpiRow> ByPeriod(IReadOnlyCollection<Guid> machineIds, TimeInterval period, Granularity granularity)
    {
        var first = Machine(machineIds.First());
        if (UpToNow(period) is not { } clamped)
        {
            return [];
        }

        period = clamped;
        var calendar = data.CalendarOf(first);
        var tz = data.TimeZoneOf(first);
        var rows = new List<KpiRow>();
        var day = calendar.GetProductionDay(period.Start);
        var lastDay = calendar.GetProductionDay(period.End.AddTicks(-1));

        while (day <= lastDay)
        {
            var (label, nextDay) = granularity switch
            {
                Granularity.Day => (day.ToString("dd.MM.yyyy"), day.AddDays(1)),
                Granularity.Week => ($"KW {System.Globalization.ISOWeek.GetWeekOfYear(day.ToDateTime(TimeOnly.MinValue))}/{System.Globalization.ISOWeek.GetYear(day.ToDateTime(TimeOnly.MinValue))}",
                    day.AddDays(7 - ((int)day.DayOfWeek + 6) % 7)),
                Granularity.Month => (day.ToString("MM.yyyy"), new DateOnly(day.Year, day.Month, 1).AddMonths(1)),
                _ => throw new ArgumentOutOfRangeException(nameof(granularity)),
            };

            var start = Local(day, calendar.Model.ProductionDayStart, tz);
            var end = Local(nextDay, calendar.Model.ProductionDayStart, tz);
            var window = new TimeInterval(start, end).Intersect(period);
            if (window is { } w)
            {
                rows.Add(new KpiRow(label, w, Calculate(machineIds, w)));
            }

            day = nextDay;
        }

        return rows;
    }

    /// <summary>Kennzahlen eines Auftrags über seine gesamte Laufzeit, mit gemeldeter Gutmenge und übernommenen Anfahrteilen.</summary>
    public OrderKpi ForOrder(Guid orderId)
    {
        var order = data.Orders.Get(orderId) ?? throw new IncludisException("Den Auftrag gibt es nicht.");
        var segments = orders.Segments(orderId);
        var workplaces = segments.Select(s => s.MachineId).Distinct().Select(id => data.Machines.Get(id)).OfType<Machine>().ToList();
        var manual = workplaces.Count > 0 && workplaces.All(m => m.Kind == WorkplaceKind.Manual);
        OrderQuantities quantities;
        if (manual)
        {
            // Handarbeitsplätze: gemeldete Teile aller Plätze, Soll-Zeit je Stück.
            var parts = data.ProductionBookings.Where(b => b.OrderId == orderId).Sum(b => b.Quantity);
            quantities = new OrderQuantities(parts, 1, order.TargetCycle / Math.Max(1, order.Multiplier), order.TargetQuantity)
            {
                BookedScrap = data.ScrapBookings.Where(b => b.OrderId == orderId).Sum(b => b.Quantity),
                ReportedGood = order.ReportedGood,
            };
        }
        else
        {
            var strokes = 0L;
            var setupStrokes = 0L;
            foreach (var s in segments)
            {
                var count = StrokesIn(s.MachineId, s.Interval);
                if (s.Status == OrderStatus.Production)
                {
                    strokes += count;
                }
                else if (s.Status == OrderStatus.Setup)
                {
                    setupStrokes += count;
                }
            }

            quantities = new OrderQuantities(strokes, order.Multiplier, order.TargetCycle, order.TargetQuantity)
            {
                BookedScrap = data.ScrapBookings.Where(b => b.OrderId == orderId).Sum(b => b.Quantity),
                ReportedGood = order.ReportedGood,
                SetupStrokes = setupStrokes,
                TransferredSetupParts = Math.Min(order.TransferredSetupParts, setupStrokes * order.Multiplier),
            };
        }

        var q = QuantityCalculator.Calculate(quantities, data.Settings.ScrapMode);

        MachineKpiResult? times = null;
        if (segments.Count > 0)
        {
            // Über alle Arbeitsplätze, an denen der Auftrag lief (bei Handarbeitsplätzen mehrere).
            times = KpiAggregate.Combine([.. segments.GroupBy(s => s.MachineId).Select(g =>
                Calculate(g.Key, new TimeInterval(g.Min(s => s.Interval.Start), g.Max(s => s.Interval.End)), orderId))]);
        }

        return new OrderKpi(order, q, times);
    }

    /// <summary>Eingaben für die Kennzahlen-Bibliothek. Mit <paramref name="orderFilter"/> zählt nur dieser Auftrag.</summary>
    public MachineKpiInput BuildInput(Guid machineId, TimeInterval period, Guid? orderFilter)
    {
        var machine = Machine(machineId);
        period = UpToNow(period) ?? new TimeInterval(period.Start, period.Start);
        var planned = data.CalendarOf(machine).GetPlannedIntervals(period);

        var signals = data.Signals.Read(machineId, period);
        var running = orders.RunningIntervals(machine, period);
        var manual = machine.Kind == WorkplaceKind.Manual;
        var bookings = manual
            ? data.ProductionBookings.Where(b => b.MachineId == machineId && b.Timestamp >= period.Start && b.Timestamp < period.End).ToList()
            : [];

        var reasons = data.DowntimeReasons.All().ToDictionary(r => r.Id);
        var segments = orders.SegmentsOnMachine(machineId, period);

        var setupReason = reasons.Values.FirstOrDefault(r => r.IsSetup);
        var downtimes = data.DowntimeAssignments.Where(a => a.MachineId == machineId && a.Start < period.End && a.End > period.Start)
            .Select(a => new DowntimeBooking(new TimeInterval(a.Start, a.End), a.ReasonId))
            .Concat(segments
                .Where(s => s.Status == OrderStatus.Interrupted && s.ReasonId is not null)
                .Select(s => new DowntimeBooking(s.Interval, s.ReasonId)))
            .Concat(setupReason is null
                ? []
                : segments.Where(s => s.Status == OrderStatus.Setup).Select(s => new DowntimeBooking(s.Interval, setupReason.Id)))
            .ToList();

        var production = new List<ProductionSlice>();
        foreach (var group in segments.GroupBy(s => s.OrderId))
        {
            if (orderFilter is { } only && group.Key != only)
            {
                continue;
            }

            var order = data.Orders.Get(group.Key);
            if (order is null)
            {
                continue;
            }

            var scrap = data.ScrapBookings.Where(b => b.OrderId == order.Id && b.MachineId == machineId && b.Timestamp >= period.Start && b.Timestamp < period.End)
                .Sum(b => b.Quantity);

            if (manual)
            {
                // Handarbeitsplatz: gemeldete Stückzahl, Soll-Zeit je Stück = Soll-Takt / Multiplikator.
                var parts = bookings.Where(b => b.OrderId == order.Id).Sum(b => b.Quantity);
                production.Add(new ProductionSlice(new OrderQuantities(parts, 1, order.TargetCycle / Math.Max(1, order.Multiplier), order.TargetQuantity)
                {
                    BookedScrap = scrap,
                }));
                continue;
            }

            var strokes = group.Where(s => s.Status == OrderStatus.Production).Sum(s => StrokesIn(machineId, s.Interval, signals));
            var setupStrokes = group.Where(s => s.Status == OrderStatus.Setup).Sum(s => StrokesIn(machineId, s.Interval, signals));

            production.Add(new ProductionSlice(new OrderQuantities(strokes, order.Multiplier, order.TargetCycle, order.TargetQuantity)
            {
                BookedScrap = scrap,
                SetupStrokes = setupStrokes,
            }));
        }

        // Im Zeitraum ist nur gebuchter Ausschuss bekannt; „Produziert − gemeldete Gutmenge“ gilt auftragsbezogen (ForOrder).
        return new MachineKpiInput(period, planned, running, downtimes, reasons, production, ScrapMode.Booked);
    }

    private long StrokesIn(Guid machineId, TimeInterval interval, IReadOnlyList<SignalRecord>? preloaded = null) =>
        preloaded is null
            ? (long)data.Signals.Sum(machineId, SignalKind.Stroke, interval)
            : (long)preloaded.Where(s => s.Kind == SignalKind.Stroke && interval.Contains(s.Timestamp)).Sum(s => s.Value);

    private Machine Machine(Guid id) => data.Machines.Get(id) ?? throw new IncludisException("Die Maschine gibt es nicht.");

    private static DateTimeOffset Local(DateOnly day, TimeOnly time, TimeZoneInfo tz)
    {
        var local = day.ToDateTime(time, DateTimeKind.Unspecified);
        while (tz.IsInvalidTime(local))
        {
            local = local.AddMinutes(30);
        }

        return new DateTimeOffset(local, tz.GetUtcOffset(local));
    }
}

public enum Granularity
{
    Day,
    Week,
    Month,
}
