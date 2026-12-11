using System.Security.Cryptography;
using System.Text;
using Includis.Calendar;
using Includis.Core.Domain;
using Includis.Core.Time;
using Includis.Kpi;

namespace Includis.Application;

/// <summary>
/// Gespeicherte Kennzahlen eines abgeschlossenen Abschnitts (Schicht oder Lücke zwischen Schichten) je
/// Arbeitsplatz, wahlweise nur für einen Auftrag. Ebene 3 der Datenhaltung.
/// </summary>
public sealed record KpiSlice(Guid Id, Guid MachineId, Guid? OrderId, DateTimeOffset Start, DateTimeOffset End, MachineKpiResult Result) : IEntity
{
    // Für die Datenbank: das Ergebnis wird als eigene Spalten geladen, nicht über den Konstruktor.
    private KpiSlice()
        : this(default, default, null, default, default, null!)
    {
    }

    public DateTimeOffset ComputedAt { get; init; }

    public static Guid KeyOf(Guid machineId, Guid? orderId, DateTimeOffset start, DateTimeOffset end) =>
        new(MD5.HashData(Encoding.UTF8.GetBytes($"{machineId:N}|{orderId:N}|{start.UtcTicks}|{end.UtcTicks}")));
}

/// <summary>
/// Kennzahlen über lange Zeiträume aus gespeicherten Abschnitten statt aus allen Rohsignalen.
/// Ein Zeitraum wird an den Schichtgrenzen des Kalenders geteilt; abgeschlossene Abschnitte (älter als
/// <see cref="Settle"/>) werden einmal gerechnet und gespeichert, Ränder und die laufende Schicht immer neu.
/// Jede Änderung, die einen Abschnitt betrifft (Buchung, Auftragsereignis, spät übertragenes Signal,
/// Kalender, Gründe, Einstellungen), verwirft die betroffenen Abschnitte.
/// </summary>
public sealed class KpiCache
{
    /// <summary>So lange nach Abschnittsende wird nicht gespeichert (späte Signale, Nachbuchungen am Terminal).</summary>
    public static TimeSpan Settle { get; set; } = TimeSpan.FromMinutes(15);

    private readonly IncludisData data;
    private readonly TimeProvider time;

    public KpiCache(IncludisData data, TimeProvider time)
    {
        this.data = data;
        this.time = time;
        data.Changes.Changed += OnChanged;
        data.Changes.BulkDeleted += type =>
        {
            if (Global.Contains(type))
            {
                Clear();
            }
        };
        data.Changes.SignalsAppended += (machineId, from) =>
        {
            if (from < time.GetUtcNow() - Settle)
            {
                Invalidate(machineId, from);
            }
        };
    }

    /// <summary>Änderungen an diesen Typen betreffen alle Kennzahlen.</summary>
    private static readonly HashSet<Type> Global =
        [typeof(Machine), typeof(CalendarDefinition), typeof(DowntimeReason), typeof(Plant), typeof(SystemSettings)];

    public MachineKpiResult Calculate(Machine machine, TimeInterval period, Guid? orderFilter, Func<TimeInterval, MachineKpiResult> live)
    {
        var slices = Slices(machine, period);
        if (slices.Count <= 1)
        {
            return live(period);
        }

        var settled = time.GetUtcNow() - Settle;
        var stored = data.KpiSlices
            .Where(k => k.MachineId == machine.Id && k.OrderId == orderFilter && k.Start >= period.Start && k.End <= period.End)
            .GroupBy(k => (k.Start.UtcTicks, k.End.UtcTicks))
            .ToDictionary(g => g.Key, g => g.First().Result);
        var results = new List<MachineKpiResult>(slices.Count);
        foreach (var (slice, whole) in slices)
        {
            if (!whole || slice.End > settled)
            {
                results.Add(live(slice));
                continue;
            }

            if (!stored.TryGetValue((slice.Start.UtcTicks, slice.End.UtcTicks), out var result))
            {
                result = live(slice);
                data.KpiSlices.Save(new KpiSlice(KpiSlice.KeyOf(machine.Id, orderFilter, slice.Start, slice.End), machine.Id, orderFilter, slice.Start, slice.End, result)
                {
                    ComputedAt = time.GetUtcNow(),
                });
            }

            results.Add(result);
        }

        return KpiAggregate.Combine(results);
    }

    /// <summary>Zeitraum an Schichtgrenzen geteilt; <c>Whole</c> = Abschnitt liegt ganz im Zeitraum.</summary>
    public IReadOnlyList<(TimeInterval Interval, bool Whole)> Slices(Machine machine, TimeInterval period)
    {
        if (period.End <= period.Start)
        {
            return [(period, false)];
        }

        var shifts = data.CalendarOf(machine).GetShifts(new TimeInterval(period.Start.AddDays(-1), period.End.AddDays(1)));
        var bounds = shifts.SelectMany(s => new[] { s.Interval.Start, s.Interval.End })
            .Where(b => b > period.Start && b < period.End)
            .Distinct()
            .Order()
            .ToList();
        var known = shifts.SelectMany(s => new[] { s.Interval.Start, s.Interval.End }).ToHashSet();
        var result = new List<(TimeInterval, bool)>();
        var cursor = period.Start;
        foreach (var b in bounds.Append(period.End))
        {
            if (b > cursor)
            {
                result.Add((new TimeInterval(cursor, b), known.Contains(cursor) && known.Contains(b)));
            }

            cursor = b;
        }

        return result;
    }

    private void OnChanged(IEntity entity)
    {
        switch (entity)
        {
            case KpiSlice:
                return;
            case OrderEvent e:
                Invalidate(e.MachineId, e.Timestamp);
                break;
            case DowntimeAssignment a:
                Invalidate(a.MachineId, a.Start);
                break;
            case ScrapBooking b:
                Invalidate(b.MachineId, b.Timestamp);
                break;
            case ProductionBooking b:
                Invalidate(b.MachineId, b.Timestamp);
                break;
            case MachineSetup su:
                Invalidate(su.MachineId, su.ValidFrom);
                break;
            case ProductionOrder o:
                foreach (var g in data.OrderEvents.Where(e => e.OrderId == o.Id).GroupBy(e => e.MachineId))
                {
                    Invalidate(g.Key, g.Min(e => e.Timestamp));
                }

                break;
            default:
                if (Global.Contains(entity.GetType()))
                {
                    Clear();
                }

                break;
        }
    }

    private void Invalidate(Guid machineId, DateTimeOffset from) =>
        data.KpiSlices.DeleteWhere(k => k.MachineId == machineId && k.End > from);

    public void Clear() => data.KpiSlices.DeleteWhere(k => true);
}
