using System.Collections.Concurrent;
using Includis.Application;
using Includis.Core.Domain;
using Includis.Core.Time;

namespace Includis.Infrastructure;

/// <summary>Speicher nur im Arbeitsspeicher, für Tests und Vorführungen.</summary>
public sealed class InMemoryRepository<T> : IRepository<T>
    where T : class, IEntity
{
    private readonly ConcurrentDictionary<Guid, T> _items = new();

    public IReadOnlyList<T> All() => [.. _items.Values];

    public IReadOnlyList<T> Where(System.Linq.Expressions.Expression<Func<T, bool>> predicate) => [.. _items.Values.Where(predicate.Compile())];

    public IReadOnlyList<TResult> Query<TResult>(Func<IQueryable<T>, IQueryable<TResult>> query) => [.. query(_items.Values.ToList().AsQueryable())];

    public T? Get(Guid id) => _items.GetValueOrDefault(id);

    public void Save(T entity) => _items[entity.Id] = entity;

    public void Delete(Guid id) => _items.TryRemove(id, out _);

    public int DeleteWhere(System.Linq.Expressions.Expression<Func<T, bool>> predicate)
    {
        var test = predicate.Compile();
        return _items.Values.Where(test).ToList().Count(e => _items.TryRemove(e.Id, out _));
    }
}

/// <summary>Signalablage im Arbeitsspeicher.</summary>
public sealed class InMemorySignalStore : ISignalStore
{
    private readonly List<SignalRecord> _signals = [];
    private readonly Lock _lock = new();

    public void Append(IReadOnlyCollection<SignalRecord> signals)
    {
        lock (_lock)
        {
            _signals.AddRange(signals);
            _signals.Sort((a, b) => a.Timestamp.CompareTo(b.Timestamp));
        }
    }

    public IReadOnlyList<SignalRecord> Read(Guid machineId, TimeInterval period)
    {
        lock (_lock)
        {
            return [.. _signals.Where(s => s.MachineId == machineId && s.Timestamp >= period.Start && s.Timestamp < period.End)];
        }
    }

    public SignalRecord? LastBefore(Guid machineId, SignalKind kind, DateTimeOffset instant)
    {
        lock (_lock)
        {
            return _signals.LastOrDefault(s => s.MachineId == machineId && s.Kind == kind && s.Timestamp < instant);
        }
    }
}

public sealed class InMemoryRepositoryFactory : IRepositoryFactory
{
    private readonly ConcurrentDictionary<Type, object> _repositories = new();

    public IRepository<T> For<T>()
        where T : class, IEntity =>
        (IRepository<T>)_repositories.GetOrAdd(typeof(T), _ => new InMemoryRepository<T>());
}

public sealed class JsonFileRepositoryFactory(string directory) : IRepositoryFactory
{
    private readonly ConcurrentDictionary<Type, object> _repositories = new();

    public IRepository<T> For<T>()
        where T : class, IEntity =>
        (IRepository<T>)_repositories.GetOrAdd(typeof(T), _ => new JsonFileRepository<T>(directory));
}

/// <summary>Erzeugt eine <see cref="IncludisData"/> mit einer Speicherart.</summary>
public static class IncludisDataFactory
{
    public static IncludisData InMemory() => new(new InMemoryRepositoryFactory(), new InMemorySignalStore());

    public static IncludisData Files(string directory) => new(new JsonFileRepositoryFactory(directory), new FileSignalStore(directory));
}
