using System.Linq.Expressions;
using Includis.Core.Domain;
using Includis.Core.Time;

namespace Includis.Application;

/// <summary>
/// Meldet Änderungen an den Speichern und neue Signale. Zwischenspeicher (Schichtkennzahlen) verwerfen damit
/// betroffene Einträge, damit nachträgliche Buchungen und spät übertragene Signale immer berücksichtigt werden.
/// </summary>
public sealed class DataChanges
{
    /// <summary>Ein Eintrag wurde gespeichert oder gelöscht (bei Löschen der alte Stand).</summary>
    public event Action<IEntity>? Changed;

    /// <summary>Viele Einträge eines Typs wurden auf einmal gelöscht.</summary>
    public event Action<Type>? BulkDeleted;

    /// <summary>Signale eines Arbeitsplatzes ab diesem Zeitpunkt sind neu.</summary>
    public event Action<Guid, DateTimeOffset>? SignalsAppended;

    public IRepository<T> Observe<T>(IRepository<T> inner)
        where T : class, IEntity => new ObservedRepository<T>(inner, this);

    public ISignalStore Observe(ISignalStore inner) => new ObservedSignals(inner, this);

    private sealed class ObservedRepository<T>(IRepository<T> inner, DataChanges changes) : IRepository<T>
        where T : class, IEntity
    {
        public IReadOnlyList<T> All() => inner.All();

        public IReadOnlyList<T> Where(Expression<Func<T, bool>> predicate) => inner.Where(predicate);

        public IReadOnlyList<TResult> Query<TResult>(Func<IQueryable<T>, IQueryable<TResult>> query) => inner.Query(query);

        public T? Get(Guid id) => inner.Get(id);

        public void Save(T entity)
        {
            inner.Save(entity);
            changes.Changed?.Invoke(entity);
        }

        public void Delete(Guid id)
        {
            var old = changes.Changed is null ? null : inner.Get(id);
            inner.Delete(id);
            if (old is not null)
            {
                changes.Changed?.Invoke(old);
            }
        }

        public int DeleteWhere(Expression<Func<T, bool>> predicate)
        {
            var count = inner.DeleteWhere(predicate);
            if (count > 0)
            {
                changes.BulkDeleted?.Invoke(typeof(T));
            }

            return count;
        }
    }

    private sealed class ObservedSignals(ISignalStore inner, DataChanges changes) : ISignalStore
    {
        public void Append(IReadOnlyCollection<SignalRecord> signals)
        {
            inner.Append(signals);
            foreach (var g in signals.GroupBy(s => s.MachineId))
            {
                changes.SignalsAppended?.Invoke(g.Key, g.Min(s => s.Timestamp));
            }
        }

        public IReadOnlyList<SignalRecord> Read(Guid machineId, TimeInterval period) => inner.Read(machineId, period);

        public SignalRecord? LastBefore(Guid machineId, SignalKind kind, DateTimeOffset instant) => inner.LastBefore(machineId, kind, instant);

        public IReadOnlyList<SignalRecord> Read(Guid machineId, SignalKind kind, TimeInterval period) => inner.Read(machineId, kind, period);

        public double Sum(Guid machineId, SignalKind kind, TimeInterval period) => inner.Sum(machineId, kind, period);

        public Core.Domain.ShotRange? ShotRange(Guid machineId, DateTimeOffset from, DateTimeOffset to) => inner.ShotRange(machineId, from, to);
    }
}
