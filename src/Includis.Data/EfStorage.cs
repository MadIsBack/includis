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
    private static readonly OrderStatus[] Active = [OrderStatus.Setup, OrderStatus.Production, OrderStatus.Interrupted];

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
            var orders = ActiveOrders(db, machineId, shots.Keys.Min(), shots.Keys.Max());
            foreach (var shot in shots.Values.OrderBy(x => x.Timestamp))
            {
                shot.ShotNumber = ++number;
                (shot.OrderId, shot.ToolId, shot.OrderStatus) = orders(shot.Timestamp);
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
    }

    /// <summary>Auftrag und Werkzeug je Zeitpunkt aus den Auftragsereignissen des Arbeitsplatzes.</summary>
    private static Func<DateTimeOffset, (Guid?, Guid?, OrderStatus?)> ActiveOrders(IncludisDbContext db, Guid machineId, DateTimeOffset from, DateTimeOffset to)
    {
        var events = db.Set<OrderEvent>().AsNoTracking()
            .Where(e => e.MachineId == machineId && e.Timestamp <= to && e.Timestamp >= from)
            .ToList();
        events.AddRange(db.Set<OrderEvent>().AsNoTracking()
            .Where(e => e.MachineId == machineId && e.Timestamp < from)
            .OrderByDescending(e => e.Timestamp).Take(1));
        events = [.. events.OrderBy(e => e.Timestamp)];
        var ids = events.Select(e => e.OrderId).Distinct().ToList();
        var tools = db.Set<ProductionOrder>().AsNoTracking().Where(o => ids.Contains(o.Id)).ToDictionary(o => o.Id, o => o.ToolId);
        return t =>
        {
            var last = events.LastOrDefault(e => e.Timestamp <= t);
            return last is not null && Active.Contains(last.Status) ? (last.OrderId, tools.GetValueOrDefault(last.OrderId), last.Status) : (null, null, null);
        };
    }

    /// <summary>Schüsse eines Arbeitsplatzes ab einem Zeitpunkt neu dem Auftrag zuordnen (nach einer Auftragsbuchung).</summary>
    public void Relink(Guid machineId, DateTimeOffset from)
    {
        using var db = contexts.CreateDbContext();
        var events = db.Set<OrderEvent>().AsNoTracking()
            .Where(e => e.MachineId == machineId && e.Timestamp >= from)
            .OrderBy(e => e.Timestamp).ToList();
        var before = db.Set<OrderEvent>().AsNoTracking()
            .Where(e => e.MachineId == machineId && e.Timestamp < from)
            .OrderByDescending(e => e.Timestamp).FirstOrDefault();
        var cuts = new List<(DateTimeOffset Start, OrderEvent? Event)> { (from, before) };
        cuts.AddRange(events.Select(e => (e.Timestamp, (OrderEvent?)e)));
        var ids = cuts.Where(c => c.Event is not null).Select(c => c.Event!.OrderId).Distinct().ToList();
        var tools = db.Set<ProductionOrder>().AsNoTracking().Where(o => ids.Contains(o.Id)).ToDictionary(o => o.Id, o => o.ToolId);
        for (var i = 0; i < cuts.Count; i++)
        {
            var (start, ev) = cuts[i];
            var end = i + 1 < cuts.Count ? cuts[i + 1].Start : DateTimeOffset.MaxValue;
            Guid? order = ev is not null && Active.Contains(ev.Status) ? ev.OrderId : null;
            Guid? tool = order is { } o ? tools.GetValueOrDefault(o) : null;
            OrderStatus? status = order is null ? null : ev!.Status;
            db.Shots.Where(x => x.MachineId == machineId && x.Timestamp >= start && x.Timestamp < end)
                .ExecuteUpdate(u => u.SetProperty(x => x.OrderId, order).SetProperty(x => x.ToolId, tool).SetProperty(x => x.OrderStatus, status));
        }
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
        typeof(OrderEvent), typeof(ScrapBooking), typeof(DowntimeAssignment), typeof(ProductionBooking), typeof(NotificationLogEntry), typeof(KpiSlice),
    };

    private readonly System.Collections.Concurrent.ConcurrentDictionary<Type, object> repositories = new();

    public IRepository<T> For<T>()
        where T : class, IEntity =>
        (IRepository<T>)repositories.GetOrAdd(typeof(T), _ => Large.Contains(typeof(T))
            ? new EfRepository<T>(contexts)
            : new CachedRepository<T>(new EfRepository<T>(contexts), time));
}
