using System.Reflection;
using Includis.Application;
using Includis.Core.Time;
using Microsoft.EntityFrameworkCore;

namespace Includis.Data;

/// <summary>
/// Übernimmt eine bestehende Ablage (z. B. die JSON-Dateien aus Entwicklung und Pilot) in die Datenbank:
/// alle Tabellen und die Rohsignale. Die Zieldatenbank muss leer sein.
/// </summary>
public static class DataTransfer
{
    public static void Copy(IncludisData source, IDbContextFactory<IncludisDbContext> target, TimeInterval signals, Action<string> log)
    {
        using (var db = target.CreateDbContext())
        {
            db.Database.EnsureCreated();
            if (db.Signals.Any())
            {
                throw new InvalidOperationException("Die Zieldatenbank enthält schon Daten.");
            }
        }

        var copy = typeof(DataTransfer).GetMethod(nameof(CopyTable), BindingFlags.NonPublic | BindingFlags.Static)!;
        foreach (var property in typeof(IncludisData).GetProperties()
                     .Where(p => p.PropertyType.IsGenericType && p.PropertyType.GetGenericTypeDefinition() == typeof(IRepository<>)))
        {
            var type = property.PropertyType.GetGenericArguments()[0];
            var count = (int)copy.MakeGenericMethod(type).Invoke(null, [property.GetValue(source), target])!;
            log($"{type.Name}: {count}");
        }

        using (var db = target.CreateDbContext())
        {
            db.Add(source.Settings);
            db.SaveChanges();
        }

        // Rohsignale je Arbeitsplatz und Woche, in Blöcken.
        long total = 0;
        foreach (var machine in source.Machines.All())
        {
            for (var start = signals.Start; start < signals.End; start = start.AddDays(7))
            {
                var end = start.AddDays(7) < signals.End ? start.AddDays(7) : signals.End;
                var chunk = source.Signals.Read(machine.Id, new TimeInterval(start, end));
                foreach (var block in chunk.Chunk(20_000))
                {
                    using var db = target.CreateDbContext();
                    db.ChangeTracker.AutoDetectChangesEnabled = false;
                    db.Signals.AddRange(block.Select(s => new SignalRow { MachineId = s.MachineId, Timestamp = s.Timestamp, Kind = s.Kind, Value = s.Value, Channel = s.Channel }));
                    db.SaveChanges();
                    total += block.Length;
                }
            }

            log($"Signale bis {machine.Number}: {total:N0}");
        }
    }

    private static int CopyTable<T>(IRepository<T> source, IDbContextFactory<IncludisDbContext> target)
        where T : class, Core.Domain.IEntity
    {
        var items = source.All();
        foreach (var block in items.Chunk(5_000))
        {
            using var db = target.CreateDbContext();
            db.Set<T>().AddRange(block);
            db.SaveChanges();
        }

        return items.Count;
    }
}
