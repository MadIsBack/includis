using Includis.Core.Domain;
using Includis.Core.Time;

namespace Includis.Application;

/// <summary>Charge in einem Zeitraum an einem Arbeitsplatz (Ergebnis der Rückverfolgung).</summary>
public sealed record LotUse(MaterialLot Lot, Material? Material, Machine Machine, TimeInterval Interval, bool Certain);

/// <summary>Auftrag bzw. Gebinde, in dem eine Charge stecken kann.</summary>
public sealed record LotTarget(ProductionOrder Order, Machine Machine, TimeInterval Interval, bool Certain, IReadOnlyList<Container> Containers);

/// <summary>
/// Rückverfolgung über Materialstände: Befüllungen der Zuführstellen (Silo → Trockner → Trichter → Maschine) ergeben je
/// Arbeitsplatz Zeiträume mit den Chargen, die im Teil stecken können („sicher“ oder „möglich“). Jeder Schuss verweist
/// auf seinen Materialstand. Gebinde schließen und Nummern vergeben.
/// </summary>
public sealed class TraceService(IncludisData data, OrderService orders, TimeProvider time)
{
    /// <summary>Charge in eine Zuführstelle füllen; die Materialstände der versorgten Arbeitsplätze werden neu gebildet.</summary>
    public LotFilling Fill(Guid lotId, Guid feedPointId, decimal quantity, Guid? userId, DateTimeOffset? at = null)
    {
        var lot = data.Lots.Get(lotId) ?? throw new IncludisException("Die Charge gibt es nicht.");
        if (lot.Status == LotStatus.Blocked)
        {
            throw new IncludisException($"Charge {lot.Number} ist gesperrt und darf nicht verarbeitet werden.");
        }

        var point = data.FeedPoints.Get(feedPointId) ?? throw new IncludisException("Die Zuführstelle gibt es nicht.");
        var filling = new LotFilling(Guid.NewGuid(), lot.Id, point.Id, at ?? time.GetUtcNow(), quantity) { UserId = userId };
        data.LotFillings.Save(filling);
        foreach (var machineId in MachinesFedBy(point.Id))
        {
            Rebuild(machineId, filling.Timestamp);
        }

        return filling;
    }

    /// <summary>Arbeitsplätze, die eine Zuführstelle (direkt oder über nachfolgende Stellen) versorgt.</summary>
    public IReadOnlyList<Guid> MachinesFedBy(Guid feedPointId)
    {
        var points = data.FeedPoints.All().ToDictionary(p => p.Id);
        var result = new HashSet<Guid>();
        var seen = new HashSet<Guid>();
        var current = points.GetValueOrDefault(feedPointId);
        while (current is not null && seen.Add(current.Id))
        {
            if (current.MachineId is { } m)
            {
                result.Add(m);
            }

            current = current.FeedsId is { } next ? points.GetValueOrDefault(next) : null;
        }

        // Verzweigungen: weitere Stellen, die von derselben Stelle versorgt werden.
        foreach (var p in points.Values.Where(p => p.FeedsId == feedPointId && p.Id != feedPointId))
        {
            result.UnionWith(MachinesFedBy(p.Id));
        }

        return [.. result];
    }

    /// <summary>Zuführstellen eines Arbeitsplatzes mit der Gesamtzeit bis zur Maschine (Summe der Mindest-Durchlaufzeiten).</summary>
    private List<(FeedPoint Point, TimeSpan Transit)> ChainsOf(Guid machineId)
    {
        var points = data.FeedPoints.All();
        var result = new List<(FeedPoint, TimeSpan)>();
        foreach (var last in points.Where(p => p.MachineId == machineId))
        {
            var transit = TimeSpan.Zero;
            var current = last;
            var seen = new HashSet<Guid>();
            while (current is not null && seen.Add(current.Id))
            {
                transit += current.MinTransit;
                result.Add((current, transit));
                current = points.FirstOrDefault(p => p.FeedsId == current.Id);
            }
        }

        return result;
    }

    /// <summary>Chargen, die zu einem Zeitpunkt an der Maschine im Material sein können.</summary>
    public IReadOnlyList<MaterialStateLot> LotsAt(Guid machineId, DateTimeOffset t)
    {
        var lots = new List<MaterialStateLot>();
        foreach (var (point, transit) in ChainsOf(machineId))
        {
            var fills = data.LotFillings.Where(f => f.FeedPointId == point.Id).OrderBy(f => f.Timestamp).ToList();
            var arrived = fills.Where(f => f.Timestamp + transit <= t).ToList();
            if (arrived.Count == 0)
            {
                continue;
            }

            var current = arrived[^1];
            var inside = new List<LotFilling> { current };
            for (var i = arrived.Count - 2; i >= 0; i--)
            {
                // Die vorherige Charge kann noch drin sein, solange die Vermischungsdauer nach der folgenden Befüllung läuft.
                if (arrived[i + 1].Timestamp + transit + point.MixDuration > t)
                {
                    inside.Add(arrived[i]);
                }
                else
                {
                    break;
                }
            }

            var distinct = inside.Select(f => f.LotId).Distinct().ToList();
            lots.AddRange(distinct.Select(id => new MaterialStateLot(id, point.Component, distinct.Count == 1)));
        }

        return [.. lots.GroupBy(l => l.LotId).Select(g => g.First() with { Certain = g.All(x => x.Certain) })];
    }

    /// <summary>Materialstände eines Arbeitsplatzes ab einem Zeitpunkt neu bilden (nach Befüllung oder Korrektur).</summary>
    public void Rebuild(Guid machineId, DateTimeOffset from)
    {
        var chains = ChainsOf(machineId);
        var now = time.GetUtcNow();
        var cuts = new SortedSet<DateTimeOffset> { from };
        foreach (var (point, transit) in chains)
        {
            var fills = data.LotFillings.Where(f => f.FeedPointId == point.Id).OrderBy(f => f.Timestamp).ToList();
            foreach (var f in fills)
            {
                foreach (var c in new[] { f.Timestamp + transit, f.Timestamp + transit + point.MixDuration })
                {
                    if (c > from && c <= now)
                    {
                        cuts.Add(c);
                    }
                }
            }
        }

        // Bisherige Stände ab „from“ verwerfen bzw. kürzen.
        foreach (var old in data.MaterialStates.Where(s => s.MachineId == machineId && (s.ValidTo == null || s.ValidTo > from)).Where(s => s.ValidTo is null || s.ValidTo > s.ValidFrom))
        {
            // Nicht löschen: Schüsse verweisen darauf. Ein Stand ohne Dauer gilt für keinen Schuss mehr.
            data.MaterialStates.Save(old with { ValidTo = old.ValidFrom >= from ? old.ValidFrom : from });
        }

        var points = cuts.ToList();
        MaterialState? open = null;
        for (var i = 0; i < points.Count; i++)
        {
            var lots = LotsAt(machineId, points[i]);
            var same = open is not null && open.Lots.Count == lots.Count && open.Lots.All(l => lots.Contains(l));
            if (same)
            {
                continue;
            }

            if (open is not null)
            {
                data.MaterialStates.Save(open with { ValidTo = points[i] });
            }

            open = lots.Count == 0 ? null : new MaterialState(Guid.NewGuid(), machineId, points[i]) { Lots = lots };
            if (open is not null)
            {
                data.MaterialStates.Save(open);
            }
        }
    }

    /// <summary>Rückwärts: welche Chargen können in einem Auftrag stecken (je Arbeitsplatz und Zeitraum)?</summary>
    public IReadOnlyList<LotUse> LotsOfOrder(Guid orderId)
    {
        var result = new List<LotUse>();
        foreach (var seg in orders.Segments(orderId).Where(s => s.Status == OrderStatus.Production))
        {
            var machine = data.Machines.Get(seg.MachineId);
            if (machine is null)
            {
                continue;
            }

            var (start, end) = (seg.Interval.Start, seg.Interval.End);
            foreach (var state in data.MaterialStates.Where(s => s.MachineId == seg.MachineId && s.ValidFrom < end && (s.ValidTo == null || s.ValidTo > start)))
            {
                var overlap = new TimeInterval(state.ValidFrom > start ? state.ValidFrom : start, state.ValidTo is { } vt && vt < end ? vt : end);
                foreach (var l in state.Lots)
                {
                    if (data.Lots.Get(l.LotId) is { } lot)
                    {
                        result.Add(new LotUse(lot, data.Materials.Get(lot.MaterialId), machine, overlap, l.Certain));
                    }
                }
            }
        }

        return result;
    }

    /// <summary>Vorwärts: in welchen Aufträgen und Gebinden kann eine Charge stecken?</summary>
    public IReadOnlyList<LotTarget> WhereUsed(Guid lotId)
    {
        var result = new List<LotTarget>();
        var states = data.MaterialStates.All().Where(s => s.Lots.Any(l => l.LotId == lotId)).ToList();
        foreach (var state in states)
        {
            var machine = data.Machines.Get(state.MachineId);
            if (machine is null)
            {
                continue;
            }

            var period = new TimeInterval(state.ValidFrom, state.ValidTo ?? time.GetUtcNow());
            var certain = state.Lots.First(l => l.LotId == lotId).Certain;
            foreach (var seg in orders.SegmentsOnMachine(machine.Id, period).Where(s => s.Status == OrderStatus.Production))
            {
                if (data.Orders.Get(seg.OrderId) is not { } order)
                {
                    continue;
                }

                var containers = data.Containers.Where(c => c.OrderId == order.Id)
                    .Where(c => (c.OpenedAt ?? DateTimeOffset.MinValue) < seg.Interval.End && c.ClosedAt > seg.Interval.Start)
                    .ToList();
                result.Add(new LotTarget(order, machine, seg.Interval, certain, containers));
            }
        }

        return [.. result.OrderBy(r => r.Interval.Start)];
    }

    /// <summary>
    /// Gebinde abschließen: eindeutige Nummer, Menge, Zeitraum seit dem letzten Gebinde des Auftrags an diesem Arbeitsplatz.
    /// Die Schussnummern ergänzt die Datenhaltung, wenn sie Schüsse zählt.
    /// </summary>
    public Container CloseContainer(Guid orderId, Guid machineId, long quantity, Guid? userId)
    {
        if (quantity <= 0)
        {
            throw new IncludisException("Die Menge im Gebinde muss größer als 0 sein.");
        }

        var order = data.Orders.Get(orderId) ?? throw new IncludisException("Den Auftrag gibt es nicht.");
        var now = time.GetUtcNow();
        var previous = data.Containers.Where(c => c.OrderId == orderId && c.MachineId == machineId).MaxBy(c => c.ClosedAt);
        var opened = previous?.ClosedAt
            ?? orders.Segments(orderId).Where(s => s.MachineId == machineId).Select(s => (DateTimeOffset?)s.Interval.Start).Min()
            ?? now;
        var shots = data.Signals.ShotRange(machineId, opened, now) is { } r ? new[] { r } : [];
        var container = new Container(Guid.NewGuid(), NextNumber(order.PlantId, now), order.Id, order.ArticleId, quantity, now)
        {
            MachineId = machineId,
            OpenedAt = opened,
            Shots = shots,
            UserId = userId,
        };
        data.Containers.Save(container);
        return container;
    }

    /// <summary>Gebindenummer: Werkskürzel, Datum, laufende Nummer (bis die GS1-SSCC mit Basisnummer des Kunden kommt).</summary>
    private string NextNumber(Guid plantId, DateTimeOffset at)
    {
        var plant = data.Plants.Get(plantId)?.Code ?? "W";
        var prefix = $"{plant}-{at:yyMMdd}-";
        var last = data.Containers.All()
            .Where(c => c.Number.StartsWith(prefix, StringComparison.Ordinal))
            .Select(c => int.TryParse(c.Number[prefix.Length..], out var n) ? n : 0)
            .DefaultIfEmpty(0)
            .Max();
        return $"{prefix}{last + 1:00000}";
    }
}
