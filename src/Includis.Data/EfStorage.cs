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
    public IReadOnlyList<T> All()
    {
        using var db = contexts.CreateDbContext();
        return db.Set<T>().AsNoTracking().ToList();
    }

    public IReadOnlyList<T> Where(Expression<Func<T, bool>> predicate)
    {
        using var db = contexts.CreateDbContext();
        return db.Set<T>().AsNoTracking().Where(predicate).ToList();
    }

    public IReadOnlyList<TResult> Query<TResult>(Func<IQueryable<T>, IQueryable<TResult>> query)
    {
        using var db = contexts.CreateDbContext();
        return query(db.Set<T>().AsNoTracking()).ToList();
    }

    public T? Get(Guid id)
    {
        using var db = contexts.CreateDbContext();
        return db.Set<T>().AsNoTracking().FirstOrDefault(e => e.Id == id);
    }

    public void Save(T entity)
    {
        using var db = contexts.CreateDbContext();
        if (db.Set<T>().Any(e => e.Id == entity.Id))
        {
            db.Set<T>().Update(entity);
        }
        else
        {
            db.Set<T>().Add(entity);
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

/// <summary>Rohsignale in der Tabelle „Signal“, gelesen immer nur für einen Arbeitsplatz und Zeitraum.</summary>
public sealed class EfSignalStore(IDbContextFactory<IncludisDbContext> contexts) : ISignalStore
{
    public void Append(IReadOnlyCollection<SignalRecord> signals)
    {
        if (signals.Count == 0)
        {
            return;
        }

        using var db = contexts.CreateDbContext();
        db.ChangeTracker.AutoDetectChangesEnabled = false;
        db.Signals.AddRange(signals.Select(s => new SignalRow
        {
            MachineId = s.MachineId,
            Timestamp = s.Timestamp,
            Kind = s.Kind,
            Value = s.Value,
            Channel = s.Channel,
        }));
        db.SaveChanges();
    }

    public IReadOnlyList<SignalRecord> Read(Guid machineId, TimeInterval period)
    {
        var (start, end) = (period.Start, period.End);
        using var db = contexts.CreateDbContext();
        return db.Signals.AsNoTracking()
            .Where(s => s.MachineId == machineId && s.Timestamp >= start && s.Timestamp < end)
            .OrderBy(s => s.Timestamp).ThenBy(s => s.Id)
            .Select(s => new SignalRecord(s.MachineId, s.Timestamp, s.Kind, s.Value) { Channel = s.Channel })
            .ToList();
    }

    public IReadOnlyList<SignalRecord> Read(Guid machineId, SignalKind kind, TimeInterval period)
    {
        var (start, end) = (period.Start, period.End);
        using var db = contexts.CreateDbContext();
        return db.Signals.AsNoTracking()
            .Where(s => s.MachineId == machineId && s.Kind == kind && s.Timestamp >= start && s.Timestamp < end)
            .OrderBy(s => s.Timestamp).ThenBy(s => s.Id)
            .Select(s => new SignalRecord(s.MachineId, s.Timestamp, s.Kind, s.Value) { Channel = s.Channel })
            .ToList();
    }

    public double Sum(Guid machineId, SignalKind kind, TimeInterval period)
    {
        var (start, end) = (period.Start, period.End);
        using var db = contexts.CreateDbContext();
        return db.Signals.Where(s => s.MachineId == machineId && s.Kind == kind && s.Timestamp >= start && s.Timestamp < end).Sum(s => (double?)s.Value) ?? 0;
    }

    public SignalRecord? LastBefore(Guid machineId, SignalKind kind, DateTimeOffset instant)
    {
        using var db = contexts.CreateDbContext();
        return db.Signals.AsNoTracking()
            .Where(s => s.MachineId == machineId && s.Kind == kind && s.Timestamp < instant)
            .OrderByDescending(s => s.Timestamp).ThenByDescending(s => s.Id)
            .Select(s => new SignalRecord(s.MachineId, s.Timestamp, s.Kind, s.Value) { Channel = s.Channel })
            .FirstOrDefault();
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
