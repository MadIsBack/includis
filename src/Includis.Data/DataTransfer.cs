using System.Reflection;
using Includis.Application;
using Includis.Core.Time;
using Microsoft.EntityFrameworkCore;

namespace Includis.Data;

/// <summary>
/// Übernimmt eine bestehende Ablage (z. B. die JSON-Dateien aus Entwicklung und Pilot) in die Datenbank:
/// alle Tabellen in der Reihenfolge ihrer Fremdschlüssel und die Rohdaten. Die Zieldatenbank muss leer sein.
/// </summary>
public static class DataTransfer
{
    public static void Copy(IncludisData source, IDbContextFactory<IncludisDbContext> target, TimeInterval signals, Action<string> log)
    {
        IncludisDatabase.Migrate(target);
        using (var db = target.CreateDbContext())
        {
            if (db.Set<Core.Domain.Plant>().Any())
            {
                throw new InvalidOperationException("Die Zieldatenbank enthält schon Daten.");
            }
        }

        var repositories = typeof(IncludisData).GetProperties()
            .Where(p => p.PropertyType.IsGenericType && p.PropertyType.GetGenericTypeDefinition() == typeof(IRepository<>))
            .ToDictionary(p => p.PropertyType.GetGenericArguments()[0]);
        var copy = typeof(DataTransfer).GetMethod(nameof(CopyTable), BindingFlags.NonPublic | BindingFlags.Static)!;
        foreach (var type in InDependencyOrder(target, repositories.Keys))
        {
            var count = (int)copy.MakeGenericMethod(type).Invoke(null, [repositories[type].GetValue(source), target])!;
            log($"{type.Name}: {count}");
        }

        using (var db = target.CreateDbContext())
        {
            db.Add(source.Settings);
            db.SaveChanges();
        }

        // Rohdaten je Arbeitsplatz und Woche; Schüsse bekommen dabei Auftrag, Werkzeug und Nummer.
        var store = new EfSignalStore(target);
        long total = 0;
        foreach (var machine in source.Machines.All())
        {
            for (var start = signals.Start; start < signals.End; start = start.AddDays(7))
            {
                var end = start.AddDays(7) < signals.End ? start.AddDays(7) : signals.End;
                var chunk = source.Signals.Read(machine.Id, new TimeInterval(start, end));
                foreach (var block in chunk.Chunk(20_000))
                {
                    store.Append(block);
                    total += block.Length;
                }
            }

            log($"Signale bis {machine.Number}: {total:N0}");
        }
    }

    /// <summary>Tabellen so sortiert, dass jede nach den Tabellen kommt, auf die sie verweist.</summary>
    private static List<Type> InDependencyOrder(IDbContextFactory<IncludisDbContext> target, IEnumerable<Type> types)
    {
        using var db = target.CreateDbContext();
        var pending = types.ToList();
        var done = new List<Type>();
        while (pending.Count > 0)
        {
            var next = pending.First(t => db.Model.FindEntityType(t)!.GetForeignKeys()
                .Select(fk => fk.PrincipalEntityType.ClrType)
                .Concat(ChildTables.All.Where(c => c.Owner == t).SelectMany(c => c.References.Values))
                .All(p => p == t || done.Contains(p) || !pending.Contains(p)));
            done.Add(next);
            pending.Remove(next);
        }

        return done;
    }

    private static int CopyTable<T>(IRepository<T> source, IDbContextFactory<IncludisDbContext> target)
        where T : class, Core.Domain.IEntity
    {
        var items = source.All();

        // Selbstbezüge (Gruppe in Gruppe, Silo vor Trockner): Eltern zuerst.
        var ordered = new List<T>();
        var parentProperty = typeof(T).GetProperties().FirstOrDefault(p => p.PropertyType == typeof(Guid?) && p.Name is "ParentId" or "FeedsId");
        if (parentProperty is null)
        {
            ordered.AddRange(items);
        }
        else
        {
            var left = items.ToList();
            while (left.Count > 0)
            {
                var ready = left.Where(i => parentProperty.GetValue(i) is not Guid p || ordered.Any(o => o.Id == p) || left.All(l => l.Id != p)).ToList();
                ordered.AddRange(ready);
                left.RemoveAll(ready.Contains);
            }
        }

        var repository = new EfRepository<T>(target);
        foreach (var block in ordered.Chunk(5_000))
        {
            repository.AddRange(block);
        }

        return items.Count;
    }
}
