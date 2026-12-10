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

    public T? Get(Guid id) => _items.GetValueOrDefault(id);

    public void Save(T entity) => _items[entity.Id] = entity;

    public void Delete(Guid id) => _items.TryRemove(id, out _);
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

/// <summary>Erzeugt eine <see cref="IncludisData"/> mit einer Speicherart.</summary>
public static class IncludisDataFactory
{
    public static IncludisData InMemory() => new(
        new InMemoryRepository<Plant>(),
        new InMemoryRepository<Machine>(),
        new InMemoryRepository<Tool>(),
        new InMemoryRepository<Article>(),
        new InMemoryRepository<DowntimeReason>(),
        new InMemoryRepository<ScrapReason>(),
        new InMemoryRepository<Calendar.CalendarDefinition>(),
        new InMemoryRepository<ProductionOrder>(),
        new InMemoryRepository<OrderEvent>(),
        new InMemoryRepository<ScrapBooking>(),
        new InMemoryRepository<DowntimeAssignment>(),
        new InMemoryRepository<Core.Security.User>(),
        new InMemoryRepository<Core.Security.Role>(),
        new InMemoryRepository<Core.Security.RoleAssignment>(),
        new InMemoryRepository<SystemSettings>(),
        new InMemorySignalStore());

    public static IncludisData Files(string directory) => new(
        new JsonFileRepository<Plant>(directory),
        new JsonFileRepository<Machine>(directory),
        new JsonFileRepository<Tool>(directory),
        new JsonFileRepository<Article>(directory),
        new JsonFileRepository<DowntimeReason>(directory),
        new JsonFileRepository<ScrapReason>(directory),
        new JsonFileRepository<Calendar.CalendarDefinition>(directory),
        new JsonFileRepository<ProductionOrder>(directory),
        new JsonFileRepository<OrderEvent>(directory),
        new JsonFileRepository<ScrapBooking>(directory),
        new JsonFileRepository<DowntimeAssignment>(directory),
        new JsonFileRepository<Core.Security.User>(directory),
        new JsonFileRepository<Core.Security.Role>(directory),
        new JsonFileRepository<Core.Security.RoleAssignment>(directory),
        new JsonFileRepository<SystemSettings>(directory),
        new FileSignalStore(directory));
}
