using Includis.Calendar;
using Includis.Core.Domain;
using Includis.Core.Time;
using Includis.Kpi;

namespace Includis.Application;

/// <summary>Kennzahlen eines Zeitabschnitts mit Bezeichnung (Schicht, Tag, Woche, Monat).</summary>
public sealed record KpiRow(string Label, TimeInterval Period, MachineKpiResult Result);

/// <summary>Kennzahlen eines Auftrags.</summary>
public sealed record OrderKpi(ProductionOrder Order, QuantityResult Quantities, MachineKpiResult? Times)
{
    /// <summary>Davon beim Optimieren produziert.</summary>
    public long OptimizationParts { get; init; }

    /// <summary>Musterteile zu diesem Auftrag (nicht in den Mengen enthalten).</summary>
    public long SamplingParts { get; init; }
}

/// <summary>Baut aus Rohdaten, Kalender und Buchungen die Eingaben der Kennzahlen-Bibliothek.</summary>
public sealed class KpiService
{
    private readonly IncludisData data;
    private readonly OrderService orders;
    private readonly TimeProvider time;
    private readonly KpiCache cache;

    public KpiService(IncludisData data, OrderService orders, TimeProvider time)
    {
        this.data = data;
        this.orders = orders;
        this.time = time;
        cache = new KpiCache(data, time);

        // Mehrstufigkeit: Gutmenge des vorherigen Arbeitsgangs prüfen bzw. übernehmen.
        orders.GoodQuantity ??= o => ForOrder(o.Id).Quantities.Good;
    }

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
        return cache.Calculate(Machine(machineId), clamped, orderFilter, slice =>
        {
            var (input, extras) = Build(machineId, slice, orderFilter);
            return KpiCalculator.Calculate(input) with
            {
                OptimizationTime = extras.OptimizationTime,
                OptimizationParts = extras.OptimizationParts,
                SamplingTime = extras.SamplingTime,
                SamplingParts = extras.SamplingParts,
            };
        });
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
            var production = default(Count);
            var setup = default(Count);
            foreach (var s in segments)
            {
                var sampling = orders.Modes.Overlapping(s.MachineId, s.Interval)
                    .Where(m => m.Kind == MachineModeKind.Sampling)
                    .Select(m => orders.Modes.Clip(m, s.Interval)).OfType<TimeInterval>().ToList();
                foreach (var piece in IntervalSet.Subtract([s.Interval], sampling))
                {
                    var count = CountIn(s.MachineId, order, piece);
                    if (s.Status == OrderStatus.Production)
                    {
                        production += count;
                    }
                    else if (s.Status == OrderStatus.Setup)
                    {
                        setup += count;
                    }
                }
            }

            quantities = new OrderQuantities(production.Strokes, order.Multiplier, order.TargetCycle, order.TargetQuantity)
            {
                BookedScrap = data.ScrapBookings.Where(b => b.OrderId == orderId).Sum(b => b.Quantity),
                ReportedGood = order.ReportedGood,
                SetupStrokes = setup.Strokes,
                ProducedParts = production.Parts,
                SetupParts = setup.Parts,
                TransferredSetupParts = Math.Min(order.TransferredSetupParts, setup.Parts),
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

        return new OrderKpi(order, q, times)
        {
            OptimizationParts = times?.OptimizationParts ?? 0,
            SamplingParts = times?.SamplingParts ?? 0,
        };
    }

    /// <summary>Eingaben für die Kennzahlen-Bibliothek. Mit <paramref name="orderFilter"/> zählt nur dieser Auftrag.</summary>
    public MachineKpiInput BuildInput(Guid machineId, TimeInterval period, Guid? orderFilter) => Build(machineId, period, orderFilter).Input;

    /// <summary>Teile und Zeiten der Betriebsarten Optimieren und Mustern im Zeitraum.</summary>
    private sealed record PhaseExtras(TimeSpan OptimizationTime, long OptimizationParts, TimeSpan SamplingTime, long SamplingParts);

    private (MachineKpiInput Input, PhaseExtras Extras) Build(Guid machineId, TimeInterval period, Guid? orderFilter)
    {
        var machine = Machine(machineId);
        period = UpToNow(period) ?? new TimeInterval(period.Start, period.Start);
        IReadOnlyList<TimeInterval> planned = data.CalendarOf(machine).GetPlannedIntervals(period);

        var signals = data.Signals.Read(machineId, period);
        var running = orders.RunningIntervals(machine, period);
        var manual = machine.Kind == WorkplaceKind.Manual;
        var bookings = manual
            ? data.ProductionBookings.Where(b => b.MachineId == machineId && b.Timestamp >= period.Start && b.Timestamp < period.End).ToList()
            : [];

        var reasons = data.DowntimeReasons.All().ToDictionary(r => r.Id);
        var segments = orders.SegmentsOnMachine(machineId, period);
        var setups = manual ? [] : orders.Setups.Overlapping(machineId, period);
        var modes = orders.Modes.Overlapping(machineId, period)
            .Select(m => (Mode: m, Interval: orders.Modes.Clip(m, period)))
            .Where(x => x.Interval is not null)
            .Select(x => (x.Mode, Interval: x.Interval!.Value))
            .ToList();
        var sampling = modes.Where(m => m.Mode.Kind == MachineModeKind.Sampling).ToList();
        var samplingIntervals = sampling.Select(m => m.Interval).ToList();
        var phases = orders.PhaseBookings(machineId, period);

        if (data.Settings.SamplingInOee)
        {
            // Mustern zählt negativ: Stillstände beim Mustern senken die Verfügbarkeit.
            foreach (var id in phases.Where(p => p.Phase == MachinePhase.Sampling).Select(p => p.ReasonId).Distinct())
            {
                if (reasons.TryGetValue(id, out var r))
                {
                    reasons[id] = r with { Status = DowntimeStatus.Unplanned, IsOrderShortage = false };
                }
            }
        }
        else if (samplingIntervals.Count > 0)
        {
            // Musterzeit ist aus Plankapazität und Laufzeit herausgerechnet.
            planned = IntervalSet.Subtract(planned, samplingIntervals);
            running = IntervalSet.Subtract(running, samplingIntervals);
        }

        var assignments = data.DowntimeAssignments.Where(a => a.MachineId == machineId && a.Start < period.End && a.End > period.Start)
            .Select(a => (new TimeInterval(a.Start, a.End), a.ReasonId));
        var downtimes = OrderService.Layer(assignments, phases)
            .Select(b => new DowntimeBooking(b.Interval, b.ReasonId))
            .ToList();

        var optimizationParts = 0L;
        var samplingParts = 0L;
        foreach (var (mode, interval) in sampling.Where(m => orderFilter is null || m.Mode.OrderId == orderFilter))
        {
            samplingParts += SamplingParts(machineId, mode, interval, signals, setups);
        }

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

            var made = default(Count);
            var setup = default(Count);
            var optimizing = modes.Where(m => m.Mode.Kind == MachineModeKind.Optimization && m.Mode.OrderId == order.Id).Select(m => m.Interval).ToList();
            foreach (var seg in group)
            {
                // Beim Mustern entstehen keine Auftragsteile.
                foreach (var piece in IntervalSet.Subtract([seg.Interval], samplingIntervals))
                {
                    if (seg.Status == OrderStatus.Production)
                    {
                        made += CountIn(machineId, order, piece, signals, setups);
                        foreach (var opt in IntervalSet.Intersect([piece], optimizing))
                        {
                            optimizationParts += CountIn(machineId, order, opt, signals, setups).Parts;
                        }
                    }
                    else if (seg.Status == OrderStatus.Setup)
                    {
                        setup += CountIn(machineId, order, piece, signals, setups);
                    }
                }
            }

            production.Add(new ProductionSlice(new OrderQuantities(made.Strokes, order.Multiplier, order.TargetCycle, order.TargetQuantity)
            {
                BookedScrap = scrap,
                SetupStrokes = setup.Strokes,
                ProducedParts = made.Parts,
                SetupParts = setup.Parts,
            })
            {
                Theoretical = TimeSpan.FromTicks((long)made.TheoreticalTicks),
            });
        }

        var extras = new PhaseExtras(
            IntervalSet.TotalDuration(modes.Where(m => m.Mode.Kind == MachineModeKind.Optimization && (orderFilter is null || m.Mode.OrderId == orderFilter)).Select(m => m.Interval)),
            optimizationParts,
            IntervalSet.TotalDuration(sampling.Where(m => orderFilter is null || m.Mode.OrderId == orderFilter).Select(m => m.Interval)),
            samplingParts);

        // Im Zeitraum ist nur gebuchter Ausschuss bekannt; „Produziert − gemeldete Gutmenge“ gilt auftragsbezogen (ForOrder).
        return (new MachineKpiInput(period, planned, running, downtimes, reasons, production, ScrapMode.Booked), extras);
    }

    /// <summary>Musterteile: Hübe × Teile je Hub (Angabe beim Mustern, sonst Rüstzustand, sonst 1).</summary>
    private long SamplingParts(Guid machineId, MachineMode mode, TimeInterval interval, IReadOnlyList<SignalRecord>? preloaded, IReadOnlyList<MachineSetup> setups)
    {
        var total = 0L;
        var cursor = interval.Start;
        foreach (var su in setups.Where(x => x.ValidFrom < interval.End && (x.ValidTo ?? DateTimeOffset.MaxValue) > interval.Start).OrderBy(x => x.ValidFrom))
        {
            var from = su.ValidFrom > cursor ? su.ValidFrom : cursor;
            var to = su.ValidTo is { } vt && vt < interval.End ? vt : interval.End;
            if (from > cursor)
            {
                total += StrokesIn(machineId, new TimeInterval(cursor, from), preloaded) * (mode.Cavities ?? 1);
            }

            if (to > from)
            {
                var perStroke = mode.Cavities ?? (mode.OrderId is { } o && su.CavitiesFor(o) > 0 ? su.CavitiesFor(o) : Math.Max(1, su.TotalCavities));
                total += StrokesIn(machineId, new TimeInterval(from, to), preloaded) * perStroke;
                cursor = to;
            }
        }

        if (cursor < interval.End)
        {
            total += StrokesIn(machineId, new TimeInterval(cursor, interval.End), preloaded) * (mode.Cavities ?? 1);
        }

        return total;
    }

    /// <summary>Hübe, Teile und theoretische Laufzeit eines Auftrags im Abschnitt, geteilt an jedem Wechsel der Kavitäten.</summary>
    private Count CountIn(Guid machineId, ProductionOrder order, TimeInterval interval, IReadOnlyList<SignalRecord>? preloaded = null, IReadOnlyList<MachineSetup>? setups = null)
    {
        var total = default(Count);
        foreach (var piece in orders.Setups.Pieces(machineId, order, interval, setups))
        {
            var strokes = StrokesIn(machineId, piece.Interval, preloaded);
            // Parallele Aufträge teilen sich die Hübe: jeder bekommt seinen Anteil an der Soll-Zeit.
            total += new Count(strokes, strokes * piece.Cavities, (double)strokes * order.TargetCycle.Ticks * piece.Cavities / piece.TotalCavities);
        }

        return total;
    }

    private readonly record struct Count(long Strokes, long Parts, double TheoreticalTicks)
    {
        public static Count operator +(Count a, Count b) => new(a.Strokes + b.Strokes, a.Parts + b.Parts, a.TheoreticalTicks + b.TheoreticalTicks);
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
