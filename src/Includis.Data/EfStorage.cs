using Includis.Calendar;
using System.Linq.Expressions;
using Includis.Application;
using Includis.Core.Domain;
using Includis.Core.Time;
using Microsoft.EntityFrameworkCore;

namespace Includis.Data;

/// <summary>Speicher auf der Datenbank. Jeder Aufruf nutzt einen eigenen, kurzen DbContext (Dienste sind Singletons).</summary>
public sealed class EfRepository<T>(IDbContextFactory<IncludisDbContext> contexts) : IRepository<T>
    where T : class, IEntity
{
    private static readonly bool HasChildren = ChildTables.Of(typeof(T)).Any();

    public IReadOnlyList<T> All()
    {
        using var db = contexts.CreateDbContext();
        return Filled(db, db.Set<T>().AsNoTracking().ToList());
    }

    public IReadOnlyList<T> Where(Expression<Func<T, bool>> predicate)
    {
        using var db = contexts.CreateDbContext();
        return Filled(db, db.Set<T>().AsNoTracking().Where(predicate).ToList());
    }

    public IReadOnlyList<TResult> Query<TResult>(Func<IQueryable<T>, IQueryable<TResult>> query)
    {
        using var db = contexts.CreateDbContext();
        var result = query(db.Set<T>().AsNoTracking()).ToList();
        if (HasChildren && result is List<T> owners)
        {
            ChildTables.Fill(db, owners);
        }

        return result;
    }

    public T? Get(Guid id)
    {
        using var db = contexts.CreateDbContext();
        var item = db.Set<T>().AsNoTracking().FirstOrDefault(e => e.Id == id);
        return item is null ? null : Filled(db, [item])[0];
    }

    public void Save(T entity)
    {
        using var db = contexts.CreateDbContext();
        var exists = db.Set<T>().Any(e => e.Id == entity.Id);
        if (exists)
        {
            db.Set<T>().Update(entity);
        }
        else
        {
            db.Set<T>().Add(entity);
        }

        ChildTables.Replace(db, entity, isNew: !exists);
        db.SaveChanges();
    }

    /// <summary>Viele neue Datensätze auf einmal (Übernahme), mit Kindtabellen.</summary>
    public void AddRange(IReadOnlyCollection<T> entities)
    {
        using var db = contexts.CreateDbContext();
        db.ChangeTracker.AutoDetectChangesEnabled = false;
        db.Set<T>().AddRange(entities);
        foreach (var e in entities)
        {
            ChildTables.Replace(db, e, isNew: true);
        }

        db.SaveChanges();
    }

    public void Delete(Guid id)
    {
        using var db = contexts.CreateDbContext();
        db.Set<T>().Where(e => e.Id == id).ExecuteDelete();
    }

    public int DeleteWhere(Expression<Func<T, bool>> predicate)
    {
        using var db = contexts.CreateDbContext();
        return db.Set<T>().Where(predicate).ExecuteDelete();
    }

    private static List<T> Filled(DbContext db, List<T> items)
    {
        if (HasChildren)
        {
            ChildTables.Fill(db, items);
        }

        return items;
    }
}

/// <summary>
/// Zwischenspeicher für kleine Stammdaten-Tabellen (Maschinen, Gründe, Kalender, Benutzer …): liest die Tabelle
/// einmal, schreibt sofort durch und liest spätestens nach <see cref="MaxAge"/> neu, damit Änderungen anderer
/// Server-Instanzen ankommen.
/// </summary>
public sealed class CachedRepository<T>(IRepository<T> inner, TimeProvider time) : IRepository<T>
    where T : class, IEntity
{
    public static TimeSpan MaxAge { get; set; } = TimeSpan.FromSeconds(30);

    private readonly Lock gate = new();
    private Dictionary<Guid, T>? items;
    private DateTimeOffset loadedAt;

    public IReadOnlyList<T> All() => [.. Items().Values];

    public IReadOnlyList<T> Where(Expression<Func<T, bool>> predicate) => [.. Items().Values.Where(predicate.Compile())];

    public IReadOnlyList<TResult> Query<TResult>(Func<IQueryable<T>, IQueryable<TResult>> query) => [.. query(Items().Values.ToList().AsQueryable())];

    public T? Get(Guid id) => Items().GetValueOrDefault(id);

    public void Save(T entity)
    {
        inner.Save(entity);
        lock (gate)
        {
            items?[entity.Id] = entity;
        }
    }

    public void Delete(Guid id)
    {
        inner.Delete(id);
        lock (gate)
        {
            items?.Remove(id);
        }
    }

    public int DeleteWhere(Expression<Func<T, bool>> predicate)
    {
        var count = inner.DeleteWhere(predicate);
        lock (gate)
        {
            items = null;
        }

        return count;
    }

    private Dictionary<Guid, T> Items()
    {
        lock (gate)
        {
            if (items is null || time.GetUtcNow() - loadedAt > MaxAge)
            {
                items = inner.All().ToDictionary(e => e.Id);
                loadedAt = time.GetUtcNow();
            }

            return items;
        }
    }
}

/// <summary>
/// Rohdaten (Ebene 1) in den Tabellen Shot, ProcessValue, MachineState und EnergyReading. Nach außen bleibt es die
/// Signal-Schnittstelle: Taktzeit und Hub mit gleichem Zeitstempel werden ein Schuss, Prozesswerte zum Zeitpunkt
/// eines Schusses bekommen dessen Kennung. Jeder Schuss trägt Auftrag, Werkzeug und laufende Nummer des Arbeitsplatzes;
/// wird ein Auftragsereignis später gebucht, ordnet <see cref="Relink"/> die Schüsse neu zu.
/// </summary>
public sealed class EfSignalStore(IDbContextFactory<IncludisDbContext> contexts) : ISignalStore
{
    private static readonly OrderStatus[] Active = [OrderStatus.Setup, OrderStatus.Production, OrderStatus.Interrupted, OrderStatus.Teardown];

    public void Append(IReadOnlyCollection<SignalRecord> signals)
    {
        foreach (var batch in signals.GroupBy(s => s.MachineId))
        {
            AppendMachine(batch.Key, [.. batch.OrderBy(s => s.Timestamp)]);
        }
    }

    private void AppendMachine(Guid machineId, IReadOnlyList<SignalRecord> signals)
    {
        using var db = contexts.CreateDbContext();
        db.ChangeTracker.AutoDetectChangesEnabled = false;

        db.MachineStates.AddRange(signals.Where(s => s.Kind == SignalKind.Running)
            .Select(s => new MachineStateRow { MachineId = machineId, Timestamp = s.Timestamp, Running = s.Value > 0.5 }));

        // Schüsse: Taktzeit und Hübe mit gleichem Zeitstempel zusammen.
        var shots = new Dictionary<DateTimeOffset, ShotRow>();
        foreach (var s in signals.Where(s => s.Kind is SignalKind.CycleTime or SignalKind.Stroke))
        {
            if (!shots.TryGetValue(s.Timestamp, out var shot))
            {
                shots[s.Timestamp] = shot = new ShotRow { MachineId = machineId, Timestamp = s.Timestamp };
            }

            if (s.Kind == SignalKind.CycleTime)
            {
                shot.CycleTimeSec = s.Value;
            }
            else
            {
                shot.Strokes += (int)s.Value;
            }
        }

        if (shots.Count > 0)
        {
            var number = db.Shots.Where(x => x.MachineId == machineId).Max(x => (long?)x.ShotNumber) ?? 0;
            var setups = SetupsIn(db, machineId, shots.Keys.Min(), shots.Keys.Max());
            var states = StatesIn(db, machineId, shots.Keys.Min(), shots.Keys.Max());
            foreach (var shot in shots.Values.OrderBy(x => x.Timestamp))
            {
                shot.ShotNumber = ++number;
                shot.SetupId = setups.LastOrDefault(su => su.Covers(shot.Timestamp))?.Id;
                shot.MaterialStateId = states.LastOrDefault(st => st.ValidFrom <= shot.Timestamp && (st.ValidTo == null || shot.Timestamp < st.ValidTo))?.Id;
            }

            db.Shots.AddRange(shots.Values);
            db.SaveChanges();
        }

        var energy = db.Set<ProcessChannel>().Where(c => c.MachineId == machineId && c.Kind == ChannelKind.EnergyCounter).Select(c => c.Name).ToHashSet();
        foreach (var s in signals.Where(s => s.Kind == SignalKind.Process))
        {
            var channel = s.Channel ?? string.Empty;
            if (energy.Contains(channel))
            {
                db.EnergyReadings.Add(new EnergyReadingRow { MachineId = machineId, Channel = channel, Timestamp = s.Timestamp, Value = s.Value });
            }
            else
            {
                db.ProcessValues.Add(new ProcessValueRow
                {
                    MachineId = machineId,
                    Channel = channel,
                    Timestamp = s.Timestamp,
                    Value = s.Value,
                    ShotId = shots.TryGetValue(s.Timestamp, out var shot) ? shot.Id : null,
                });
            }
        }

        db.SaveChanges();

        if (shots.Count > 0)
        {
            Summarize(db, machineId, shots.Keys.Min(), shots.Keys.Max());
        }
    }

    private static List<MaterialState> StatesIn(IncludisDbContext db, Guid machineId, DateTimeOffset from, DateTimeOffset to) =>
        [.. db.Set<MaterialState>().AsNoTracking()
            .Where(st => st.MachineId == machineId && st.ValidFrom <= to && (st.ValidTo == null || st.ValidTo > from))
            .OrderBy(st => st.ValidFrom)];

    /// <summary>Schüsse ab einem Zeitpunkt ihrem Materialstand zuordnen (nach Befüllung oder Korrektur).</summary>
    public void RelinkMaterial(Guid machineId, DateTimeOffset from)
    {
        using var db = contexts.CreateDbContext();
        db.Shots.Where(x => x.MachineId == machineId && x.Timestamp >= from && x.MaterialStateId != null)
            .ExecuteUpdate(u => u.SetProperty(x => x.MaterialStateId, (Guid?)null));
        foreach (var st in StatesIn(db, machineId, from, DateTimeOffset.MaxValue))
        {
            var start = st.ValidFrom > from ? st.ValidFrom : from;
            var end = st.ValidTo ?? DateTimeOffset.MaxValue;
            var id = st.Id;
            db.Shots.Where(x => x.MachineId == machineId && x.Timestamp >= start && x.Timestamp < end)
                .ExecuteUpdate(u => u.SetProperty(x => x.MaterialStateId, (Guid?)id));
        }
    }

    private static List<MachineSetup> SetupsIn(IncludisDbContext db, Guid machineId, DateTimeOffset from, DateTimeOffset to) =>
        [.. db.Set<MachineSetup>().AsNoTracking()
            .Where(su => su.MachineId == machineId && su.ValidFrom <= to && (su.ValidTo == null || su.ValidTo > from))
            .OrderBy(su => su.ValidFrom)];

    /// <summary>
    /// Nach einer Änderung am Rüstzustand oder an Auftragsereignissen: Schüsse ab <paramref name="from"/> dem richtigen
    /// Rüstzustand zuordnen und die Verdichtung neu bilden.
    /// </summary>
    public void Relink(Guid machineId, DateTimeOffset from)
    {
        using (var db = contexts.CreateDbContext())
        {
            var last = db.Shots.Where(x => x.MachineId == machineId).Max(x => (DateTimeOffset?)x.Timestamp);
            if (last is not { } to || to < from)
            {
                return;
            }

            var setups = SetupsIn(db, machineId, from, to);
            var cursor = from;
            foreach (var su in setups)
            {
                var start = su.ValidFrom > from ? su.ValidFrom : from;
                var end = su.ValidTo ?? DateTimeOffset.MaxValue;
                if (start > cursor)
                {
                    SetSetup(db, machineId, cursor, start, null);
                }

                SetSetup(db, machineId, start, end, su.Id);
                cursor = end;
            }

            if (cursor <= to)
            {
                SetSetup(db, machineId, cursor, DateTimeOffset.MaxValue, null);
            }

            Summarize(db, machineId, from, to);
        }
    }

    private static void SetSetup(IncludisDbContext db, Guid machineId, DateTimeOffset from, DateTimeOffset to, Guid? setupId) =>
        db.Shots.Where(x => x.MachineId == machineId && x.Timestamp >= from && x.Timestamp < to && x.SetupId != setupId)
            .ExecuteUpdate(u => u.SetProperty(x => x.SetupId, setupId));

    private static readonly TimeSpan Bucket = TimeSpan.FromMinutes(15);

    private static DateTimeOffset Floor(DateTimeOffset t) => new(t.UtcTicks - t.UtcTicks % Bucket.Ticks, TimeSpan.Zero);

    /// <summary>
    /// Verdichtung (Ebene 2) für den Zeitraum neu bilden. Abschnitte enden an jeder Viertelstunde, jedem Auftrags- oder
    /// Rüstwechsel, jedem Wechsel der Betriebsart und jeder Schichtgrenze des Kalenders (auch wenn die Schichten nicht im
    /// Viertelstundenraster liegen). Je Abschnitt und Auftrag: Hübe, Teile, Kavitäten, Taktzeiten.
    /// </summary>
    private static void Summarize(IncludisDbContext db, Guid machineId, DateTimeOffset from, DateTimeOffset to)
    {
        var start = Floor(from);
        var end = Floor(to) + Bucket;
        db.ProductionSummaries.Where(x => x.MachineId == machineId && x.PeriodStart >= start && x.PeriodStart < end).ExecuteDelete();

        var shots = db.Shots.AsNoTracking()
            .Where(x => x.MachineId == machineId && x.Timestamp >= start && x.Timestamp < end)
            .OrderBy(x => x.Timestamp)
            .Select(x => new { x.Timestamp, x.Strokes, x.CycleTimeSec, x.SetupId })
            .ToList();
        if (shots.Count == 0)
        {
            return;
        }

        var events = db.Set<OrderEvent>().AsNoTracking()
            .Where(e => e.MachineId == machineId && e.Timestamp < end && e.Timestamp >= start)
            .ToList();
        events.AddRange(db.Set<OrderEvent>().AsNoTracking()
            .Where(e => e.MachineId == machineId && e.Timestamp < start)
            .OrderByDescending(e => e.Timestamp).Take(50));
        var timelines = events.GroupBy(e => e.OrderId).ToDictionary(g => g.Key, g => g.OrderBy(e => e.Timestamp).ToList());
        var ids = timelines.Keys.ToList();
        var multipliers = db.Set<ProductionOrder>().AsNoTracking().Where(o => ids.Contains(o.Id)).ToDictionary(o => o.Id, o => o.Multiplier);
        var setups = SetupsIn(db, machineId, start, end).ToDictionary(su => su.Id);
        var setupIds = setups.Keys.ToList();
        var outputs = db.Set<Dictionary<string, object>>("SetupOutput").AsNoTracking()
            .Where(r => setupIds.Contains(EF.Property<Guid>(r, "SetupId")))
            .ToList()
            .GroupBy(r => (Guid)r["SetupId"])
            .ToDictionary(g => g.Key, g => g.GroupBy(r => (Guid)r["OrderId"]).ToDictionary(o => o.Key, o => o.Sum(r => (int)r["Cavities"])));
        var modes = db.Set<MachineMode>().AsNoTracking()
            .Where(m => m.MachineId == machineId && m.From < end && (m.To == null || m.To > start))
            .ToList();

        // Schnittpunkte: Viertelstunden, Auftragsereignisse, Rüstzustände, Betriebsarten, Schichtgrenzen.
        var cuts = new SortedSet<DateTimeOffset>();
        for (var t = start; t <= end; t += Bucket)
        {
            cuts.Add(t);
        }

        void Cut(DateTimeOffset? t)
        {
            if (t is { } v && v > start && v < end)
            {
                cuts.Add(v);
            }
        }

        foreach (var e in events)
        {
            Cut(e.Timestamp);
        }

        foreach (var su in setups.Values)
        {
            Cut(su.ValidFrom);
            Cut(su.ValidTo);
        }

        foreach (var m in modes)
        {
            Cut(m.From);
            Cut(m.To);
        }

        foreach (var shift in Shifts(db, machineId, new TimeInterval(start, end)))
        {
            Cut(shift.Start);
            Cut(shift.End);
        }

        var points = cuts.Select(c => c.UtcTicks).ToArray();
        var rows = new Dictionary<(int Piece, Guid? Order, Guid? Setup, SummaryKind Kind), ProductionSummaryRow>();
        foreach (var shot in shots)
        {
            var index = Array.BinarySearch(points, shot.Timestamp.UtcTicks);
            var piece = index >= 0 ? index : ~index - 1;
            var setup = shot.SetupId is { } sid ? setups.GetValueOrDefault(sid) : null;
            var perOrder = shot.SetupId is { } so ? outputs.GetValueOrDefault(so) : null;
            var mode = modes.LastOrDefault(m => m.From <= shot.Timestamp && (m.To == null || shot.Timestamp < m.To));

            if (mode?.Kind == MachineModeKind.Sampling)
            {
                var perStroke = mode.Cavities ?? (mode.OrderId is { } mo && perOrder?.GetValueOrDefault(mo) is > 0 and var c ? c : Math.Max(1, perOrder?.Values.Sum() ?? 1));
                Add(piece, mode.OrderId, shot.SetupId, SummaryKind.Sampling, perStroke, shot.Strokes, shot.CycleTimeSec);
                continue;
            }

            var any = false;
            foreach (var (orderId, timeline) in timelines)
            {
                var status = timeline.LastOrDefault(e => e.Timestamp <= shot.Timestamp)?.Status;
                if (status is not { } st || !Active.Contains(st))
                {
                    continue;
                }

                int cavities;
                if (perOrder is not null)
                {
                    if (!perOrder.TryGetValue(orderId, out cavities))
                    {
                        continue; // Auftrag gehört nicht zu diesem Rüstzustand
                    }
                }
                else
                {
                    cavities = multipliers.GetValueOrDefault(orderId, 1);
                }

                var kind = st switch
                {
                    OrderStatus.Setup => SummaryKind.Setup,
                    OrderStatus.Interrupted => SummaryKind.Interrupted,
                    OrderStatus.Teardown => SummaryKind.Teardown,
                    _ => mode?.Kind == MachineModeKind.Optimization && (mode.OrderId is null || mode.OrderId == orderId) ? SummaryKind.Optimization : SummaryKind.Production,
                };
                Add(piece, orderId, shot.SetupId, kind, cavities, shot.Strokes, shot.CycleTimeSec);
                any = true;
            }

            if (!any)
            {
                Add(piece, null, shot.SetupId, SummaryKind.NoOrder, Math.Max(1, setup?.TotalCavities ?? 1), shot.Strokes, shot.CycleTimeSec);
            }
        }

        db.ProductionSummaries.AddRange(rows.Values);
        db.SaveChanges();

        void Add(int piece, Guid? orderId, Guid? setupId, SummaryKind kind, int cavities, int strokes, double? cycle)
        {
            var key = (piece, orderId, setupId, kind);
            if (!rows.TryGetValue(key, out var row))
            {
                rows[key] = row = new ProductionSummaryRow
                {
                    MachineId = machineId,
                    OrderId = orderId,
                    SetupId = setupId,
                    Kind = kind,
                    PeriodStart = new DateTimeOffset(points[piece], TimeSpan.Zero),
                    PeriodEnd = new DateTimeOffset(points[Math.Min(piece + 1, points.Length - 1)], TimeSpan.Zero),
                    Cavities = cavities,
                };
            }

            row.Strokes += strokes;
            row.Parts += (long)strokes * cavities;
            if (cycle is { } c)
            {
                var n = row.CycleCount++;
                row.CycleTimeAvgSec = ((row.CycleTimeAvgSec ?? 0) * n + c) / (n + 1);
                row.CycleTimeMinSec = row.CycleTimeMinSec is { } mn ? Math.Min(mn, c) : c;
                row.CycleTimeMaxSec = row.CycleTimeMaxSec is { } mx ? Math.Max(mx, c) : c;
            }
        }
    }

    /// <summary>Schichten der Maschine laut Kalender (wie IncludisData.CalendarOf).</summary>
    private static IEnumerable<TimeInterval> Shifts(IncludisDbContext db, Guid machineId, TimeInterval period)
    {
        var machine = db.Set<Machine>().AsNoTracking().FirstOrDefault(m => m.Id == machineId);
        if (machine is null)
        {
            return [];
        }

        var calendar = (machine.CalendarId is { } cid ? db.Set<CalendarDefinition>().AsNoTracking().FirstOrDefault(c => c.Id == cid) : null)
            ?? db.Set<CalendarDefinition>().AsNoTracking().FirstOrDefault(c => c.PlantId == machine.PlantId)
            ?? CalendarDefinition.Standard(Guid.Empty, machine.PlantId);
        var plant = db.Set<Plant>().AsNoTracking().FirstOrDefault(p => p.Id == machine.PlantId);
        var tz = plant is null ? TimeZoneInfo.Utc : TimeZoneInfo.FindSystemTimeZoneById(plant.TimeZoneId);
        return calendar.ToCalendar(tz).GetShifts(period).Select(s => s.Interval);
    }

    public ShotRange? ShotRange(Guid machineId, DateTimeOffset from, DateTimeOffset to)
    {
        using var db = contexts.CreateDbContext();
        var shots = db.Shots.Where(x => x.MachineId == machineId && x.Timestamp >= from && x.Timestamp < to);
        var first = shots.Min(x => (long?)x.ShotNumber);
        var last = shots.Max(x => (long?)x.ShotNumber);
        return first is { } f && last is { } l ? new ShotRange(machineId, f, l) : null;
    }

    public IReadOnlyList<SignalRecord> Read(Guid machineId, TimeInterval period)
    {
        using var db = contexts.CreateDbContext();
        return [.. States(db, machineId, period).Concat(Shots(db, machineId, period)).Concat(Process(db, machineId, period))
            .OrderBy(s => s.Timestamp)];
    }

    public IReadOnlyList<SignalRecord> Read(Guid machineId, SignalKind kind, TimeInterval period)
    {
        using var db = contexts.CreateDbContext();
        return kind switch
        {
            SignalKind.Running => [.. States(db, machineId, period)],
            SignalKind.Process => [.. Process(db, machineId, period).OrderBy(s => s.Timestamp)],
            _ => [.. Shots(db, machineId, period).Where(s => s.Kind == kind)],
        };
    }

    public double Sum(Guid machineId, SignalKind kind, TimeInterval period)
    {
        var (start, end) = (period.Start, period.End);
        using var db = contexts.CreateDbContext();
        var shots = db.Shots.Where(s => s.MachineId == machineId && s.Timestamp >= start && s.Timestamp < end);
        return kind switch
        {
            SignalKind.Stroke => shots.Sum(s => (long?)s.Strokes) ?? 0,
            SignalKind.CycleTime => shots.Sum(s => s.CycleTimeSec) ?? 0,
            _ => Read(machineId, kind, period).Sum(s => s.Value),
        };
    }

    public SignalRecord? LastBefore(Guid machineId, SignalKind kind, DateTimeOffset instant)
    {
        using var db = contexts.CreateDbContext();
        switch (kind)
        {
            case SignalKind.Running:
                return db.MachineStates.AsNoTracking()
                    .Where(s => s.MachineId == machineId && s.Timestamp < instant)
                    .OrderByDescending(s => s.Timestamp).ThenByDescending(s => s.Id)
                    .Select(s => new SignalRecord(s.MachineId, s.Timestamp, SignalKind.Running, s.Running ? 1 : 0))
                    .FirstOrDefault();
            case SignalKind.CycleTime:
                return db.Shots.AsNoTracking()
                    .Where(s => s.MachineId == machineId && s.Timestamp < instant && s.CycleTimeSec != null)
                    .OrderByDescending(s => s.Timestamp).ThenByDescending(s => s.Id)
                    .Select(s => new SignalRecord(s.MachineId, s.Timestamp, SignalKind.CycleTime, s.CycleTimeSec!.Value))
                    .FirstOrDefault();
            case SignalKind.Stroke:
                return db.Shots.AsNoTracking()
                    .Where(s => s.MachineId == machineId && s.Timestamp < instant && s.Strokes > 0)
                    .OrderByDescending(s => s.Timestamp).ThenByDescending(s => s.Id)
                    .Select(s => new SignalRecord(s.MachineId, s.Timestamp, SignalKind.Stroke, s.Strokes))
                    .FirstOrDefault();
            default:
                var process = db.ProcessValues.AsNoTracking()
                    .Where(s => s.MachineId == machineId && s.Timestamp < instant)
                    .OrderByDescending(s => s.Timestamp).ThenByDescending(s => s.Id)
                    .Select(s => new SignalRecord(s.MachineId, s.Timestamp, SignalKind.Process, s.Value) { Channel = s.Channel })
                    .FirstOrDefault();
                var energy = db.EnergyReadings.AsNoTracking()
                    .Where(s => s.MachineId == machineId && s.Timestamp < instant)
                    .OrderByDescending(s => s.Timestamp).ThenByDescending(s => s.Id)
                    .Select(s => new SignalRecord(s.MachineId, s.Timestamp, SignalKind.Process, s.Value) { Channel = s.Channel })
                    .FirstOrDefault();
                return energy is null || (process is not null && process.Timestamp >= energy.Timestamp) ? process : energy;
        }
    }

    private static IEnumerable<SignalRecord> States(IncludisDbContext db, Guid machineId, TimeInterval period)
    {
        var (start, end) = (period.Start, period.End);
        return db.MachineStates.AsNoTracking()
            .Where(s => s.MachineId == machineId && s.Timestamp >= start && s.Timestamp < end)
            .OrderBy(s => s.Timestamp).ThenBy(s => s.Id)
            .Select(s => new SignalRecord(s.MachineId, s.Timestamp, SignalKind.Running, s.Running ? 1 : 0))
            .ToList();
    }

    private static IEnumerable<SignalRecord> Shots(IncludisDbContext db, Guid machineId, TimeInterval period)
    {
        var (start, end) = (period.Start, period.End);
        var rows = db.Shots.AsNoTracking()
            .Where(s => s.MachineId == machineId && s.Timestamp >= start && s.Timestamp < end)
            .OrderBy(s => s.Timestamp).ThenBy(s => s.Id)
            .Select(s => new { s.Timestamp, s.CycleTimeSec, s.Strokes })
            .ToList();
        foreach (var r in rows)
        {
            if (r.CycleTimeSec is { } c)
            {
                yield return new SignalRecord(machineId, r.Timestamp, SignalKind.CycleTime, c);
            }

            if (r.Strokes > 0)
            {
                yield return new SignalRecord(machineId, r.Timestamp, SignalKind.Stroke, r.Strokes);
            }
        }
    }

    private static IEnumerable<SignalRecord> Process(IncludisDbContext db, Guid machineId, TimeInterval period)
    {
        var (start, end) = (period.Start, period.End);
        var process = db.ProcessValues.AsNoTracking()
            .Where(s => s.MachineId == machineId && s.Timestamp >= start && s.Timestamp < end)
            .Select(s => new SignalRecord(s.MachineId, s.Timestamp, SignalKind.Process, s.Value) { Channel = s.Channel })
            .ToList();
        var energy = db.EnergyReadings.AsNoTracking()
            .Where(s => s.MachineId == machineId && s.Timestamp >= start && s.Timestamp < end)
            .Select(s => new SignalRecord(s.MachineId, s.Timestamp, SignalKind.Process, s.Value) { Channel = s.Channel })
            .ToList();
        return process.Concat(energy);
    }
}

/// <summary>
/// Liefert die Speicher: große Tabellen (Ereignisse, Buchungen, Protokoll) direkt auf der Datenbank,
/// alle übrigen mit Zwischenspeicher.
/// </summary>
public sealed class EfRepositoryFactory(IDbContextFactory<IncludisDbContext> contexts, TimeProvider time) : IRepositoryFactory
{
    /// <summary>Tabellen, die wachsen und nie ganz geladen werden.</summary>
    public static IReadOnlySet<Type> Large { get; } = new HashSet<Type>
    {
        typeof(OrderEvent), typeof(ScrapBooking), typeof(DowntimeAssignment), typeof(ProductionBooking), typeof(NotificationLogEntry), typeof(KpiSlice), typeof(MachineSetup), typeof(MachineMode), typeof(MaterialState), typeof(LotFilling), typeof(Container),
    };

    private readonly System.Collections.Concurrent.ConcurrentDictionary<Type, object> repositories = new();

    public IRepository<T> For<T>()
        where T : class, IEntity =>
        (IRepository<T>)repositories.GetOrAdd(typeof(T), _ => Large.Contains(typeof(T))
            ? new EfRepository<T>(contexts)
            : new CachedRepository<T>(new EfRepository<T>(contexts), time));
}
