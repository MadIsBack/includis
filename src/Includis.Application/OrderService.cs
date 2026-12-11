using System.Globalization;
using Includis.Core.Domain;
using Includis.Core.Time;
using Includis.Kpi;

namespace Includis.Application;

/// <summary>Zeitabschnitt eines Auftrags in einem Status.</summary>
public sealed record OrderSegment(Guid OrderId, Guid MachineId, OrderStatus Status, TimeInterval Interval, Guid? ReasonId);

/// <summary>Fachlicher Fehler, der dem Anwender angezeigt wird.</summary>
public sealed class IncludisException(string message) : Exception(message);

/// <summary>Ergebnis eines Auftragsimports.</summary>
public sealed record ImportResult(int Created, int Updated, IReadOnlyList<string> Errors);

/// <summary>Auftragsverwaltung und Buchungen am Werkstatt-Terminal.</summary>
public sealed class OrderService(IncludisData data, TimeProvider time)
{
    private static readonly OrderStatus[] ActiveStates = [OrderStatus.Setup, OrderStatus.Production, OrderStatus.Interrupted, OrderStatus.Teardown];

    /// <summary>Rüstzustände der Maschinen (Werkzeuge, Kavitäten, parallele Aufträge).</summary>
    public SetupService Setups { get; } = new(data, time);

    /// <summary>Betriebsarten Optimieren und Mustern.</summary>
    public ModeService Modes { get; } = new(data, time);

    /// <summary>Gutmenge eines Auftrags (kommt aus den Kennzahlen; für die Mehrstufigkeit).</summary>
    public Func<ProductionOrder, long>? GoodQuantity { get; set; }

    /// <summary>Wird nach dem Beenden eines Auftrags ausgelöst (z. B. für die ERP-Rückmeldung).</summary>
    public event Action<ProductionOrder>? Finished;

    /// <summary>
    /// Legt einen Auftrag an. Fehlen Soll-Takt (0) oder Multiplikator (0), kommen sie aus den Fertigungsdaten
    /// der Kombination Artikel/Werkzeug/Maschine.
    /// </summary>
    public ProductionOrder Create(ProductionOrder order, SpecService? specs = null)
    {
        if (data.Machines.Get(order.MachineId) is null)
        {
            throw new IncludisException("Die Maschine gibt es nicht.");
        }

        if ((order.TargetCycle <= TimeSpan.Zero || order.Multiplier < 1) && specs is not null)
        {
            var spec = specs.Resolve(order.ArticleId, order.ToolId, order.MachineId);
            order = order with
            {
                TargetCycle = order.TargetCycle > TimeSpan.Zero ? order.TargetCycle : spec.TargetCycle ?? TimeSpan.Zero,
                Multiplier = order.Multiplier >= 1 ? order.Multiplier : spec.Multiplier,
                PlannedSetupMinutes = order.PlannedSetupMinutes > 0 ? order.PlannedSetupMinutes : spec.SetupMinutes ?? 0,
            };
        }

        if (order.Multiplier < 1 && specs is not null)
        {
            order = order with { Multiplier = 1 }; // keine Vorgabe: ein Teil je Takt
        }

        if (order.Multiplier < 1)
        {
            throw new IncludisException("Der Multiplikator muss mindestens 1 sein.");
        }

        if (order.TargetCycle <= TimeSpan.Zero && data.Articles.Get(order.ArticleId)?.TargetCycle is { } articleCycle)
        {
            order = order with { TargetCycle = articleCycle };
        }

        if (order.TargetCycle <= TimeSpan.Zero)
        {
            throw new IncludisException("Für den Auftrag fehlt der Soll-Takt (weder angegeben noch bei Werkzeug-Artikel oder Artikel).");
        }

        if (order.Materials.Count == 0 && data.Articles.Get(order.ArticleId) is { Materials.Count: > 0 } article)
        {
            order = order with { Materials = article.Materials };
        }

        data.Orders.Save(order);
        return order;
    }

    /// <summary>Status eines Auftrags an einem Arbeitsplatz (letzter Statuswechsel dort).</summary>
    public OrderStatus WorkplaceStatus(Guid orderId, Guid machineId) =>
        data.OrderEvents.Where(e => e.OrderId == orderId && e.MachineId == machineId)
            .OrderBy(e => e.Timestamp)
            .Select(e => (OrderStatus?)e.Status)
            .LastOrDefault() ?? OrderStatus.Created;

    /// <summary>Arbeitsplätze, an denen der Auftrag gerade aktiv ist (bei Handarbeitsplätzen mehrere).</summary>
    public IReadOnlyList<Guid> ActiveWorkplaces(Guid orderId) =>
        [.. data.OrderEvents.Where(e => e.OrderId == orderId)
            .GroupBy(e => e.MachineId)
            .Where(g => ActiveStates.Contains(g.OrderBy(e => e.Timestamp).Last().Status))
            .Select(g => g.Key)];

    /// <summary>Aktiver Auftrag an einem Arbeitsplatz (Rüsten, Produktion oder Unterbrochen); bei parallelen Aufträgen der erste.</summary>
    public ProductionOrder? ActiveOrder(Guid machineId) => ActiveOrders(machineId).FirstOrDefault();

    /// <summary>Alle aktiven Aufträge an einem Arbeitsplatz (parallel aus einem Rüstzustand, z. B. linkes und rechtes Teil).</summary>
    public IReadOnlyList<ProductionOrder> ActiveOrders(Guid machineId)
    {
        var active = data.Orders.Where(o => o.Status == OrderStatus.Setup || o.Status == OrderStatus.Production || o.Status == OrderStatus.Interrupted || o.Status == OrderStatus.Teardown)
            .Where(o => ActiveStates.Contains(WorkplaceStatus(o.Id, machineId)))
            .ToList();
        var order = Setups.Current(machineId)?.Outputs.Select(o => o.OrderId).ToList() ?? [];
        return [.. active.OrderBy(o => order.IndexOf(o.Id) is var i && i >= 0 ? i : int.MaxValue).ThenBy(o => o.Number)];
    }

    /// <summary>
    /// Aufträge, die an diesem Arbeitsplatz begonnen werden können: eigene offene Aufträge und – an
    /// Handarbeitsplätzen – Aufträge, die schon auf anderen Handarbeitsplätzen laufen (mitfertigen).
    /// </summary>
    public IReadOnlyList<ProductionOrder> OpenOrders(Guid machineId)
    {
        var machine = data.Machines.Get(machineId);
        var own = data.Orders.All().Where(o => o.MachineId == machineId && o.Status != OrderStatus.Finished);
        var join = machine?.Kind == WorkplaceKind.Manual
            ? data.Orders.All().Where(o => o.MachineId != machineId && ActiveStates.Contains(o.Status)
                && ActiveWorkplaces(o.Id).Any(w => data.Machines.Get(w)?.Kind == WorkplaceKind.Manual && w != machineId))
            : [];
        return [.. own.Concat(join)
            .Where(o => !ActiveStates.Contains(WorkplaceStatus(o.Id, machineId)))
            .DistinctBy(o => o.Id)
            .OrderBy(o => o.DueDate ?? DateTimeOffset.MaxValue)
            .ThenBy(o => o.Number)];
    }

    /// <summary>
    /// Statuswechsel am Terminal. Je Arbeitsplatz ist ein Rüstzustand aktiv; mehrere Aufträge laufen dort nur gemeinsam,
    /// wenn die Planung sie in einen Fertigungsverbund gelegt hat (z. B. ein Werkzeug mit linkem und rechtem Teil). An Handarbeitsplätzen kann ein
    /// Auftrag auf mehreren Plätzen zugleich laufen; „Beenden“ meldet dann nur diesen Platz ab, der Auftrag endet mit
    /// dem letzten Platz.
    /// </summary>
    public OrderEvent Transition(Guid orderId, OrderStatus target, Guid? userId, Guid? reasonId = null, Guid? machineId = null)
    {
        var order = data.Orders.Get(orderId) ?? throw new IncludisException("Den Auftrag gibt es nicht.");
        if (target is not (OrderStatus.Setup or OrderStatus.Production or OrderStatus.Interrupted) || string.IsNullOrWhiteSpace(order.RunGroup))
        {
            return TransitionOne(orderId, target, userId, reasonId, machineId);
        }

        // Fertigungsverbund: Rüsten, Starten und Unterbrechen gelten für alle Aufträge des Verbunds an dieser Maschine.
        var workplaceId = machineId ?? order.MachineId;
        var members = RunGroupOf(order).Where(o => o.Id != order.Id).ToList();
        var ev = TransitionOne(orderId, target, userId, reasonId, machineId);
        foreach (var other in members)
        {
            var current = WorkplaceStatus(other.Id, workplaceId);
            if (current != target && OrderTransitions.IsAllowed(current == OrderStatus.Finished ? OrderStatus.Created : current, target))
            {
                TransitionOne(other.Id, target, userId, reasonId, workplaceId);
            }
        }

        return ev;
    }

    /// <summary>Offene Aufträge desselben Fertigungsverbunds an derselben Maschine (inklusive des Auftrags selbst).</summary>
    public IReadOnlyList<ProductionOrder> RunGroupOf(ProductionOrder order) =>
        string.IsNullOrWhiteSpace(order.RunGroup)
            ? [order]
            : [.. data.Orders.Where(o => o.PlantId == order.PlantId && o.MachineId == order.MachineId && o.RunGroup == order.RunGroup)
                .Where(o => o.Status != OrderStatus.Finished || o.Id == order.Id)
                .OrderBy(o => o.Number)];

    private OrderEvent TransitionOne(Guid orderId, OrderStatus target, Guid? userId, Guid? reasonId, Guid? machineId)
    {
        var order = data.Orders.Get(orderId) ?? throw new IncludisException("Den Auftrag gibt es nicht.");
        if (order.Status == OrderStatus.Finished)
        {
            throw new IncludisException("Der Auftrag ist bereits beendet.");
        }

        var workplaceId = machineId ?? order.MachineId;
        var workplace = data.Machines.Get(workplaceId) ?? throw new IncludisException("Den Arbeitsplatz gibt es nicht.");
        if (workplaceId != order.MachineId && workplace.Kind != WorkplaceKind.Manual)
        {
            throw new IncludisException($"Auftrag {order.Number} ist für einen anderen Arbeitsplatz geplant. Nur Handarbeitsplätze können mitfertigen.");
        }

        var current = WorkplaceStatus(order.Id, workplaceId);
        if (current == OrderStatus.Finished)
        {
            current = OrderStatus.Created; // erneut anmelden
        }

        if (!OrderTransitions.IsAllowed(current, target))
        {
            throw new IncludisException($"Wechsel von {current} nach {target} ist nicht erlaubt.");
        }

        if (target is OrderStatus.Setup or OrderStatus.Production && current == OrderStatus.Created)
        {
            CheckPredecessor(order);
        }

        if (target is OrderStatus.Setup or OrderStatus.Production)
        {
            var group = RunGroupOf(order);
            var others = ActiveOrders(workplaceId).Where(o => o.Id != order.Id).ToList();
            var foreign = others.FirstOrDefault(o => group.All(g => g.Id != o.Id));
            if (foreign is not null)
            {
                throw new IncludisException($"Am Arbeitsplatz {workplace.Number} ist bereits Auftrag {foreign.Number} aktiv.");
            }

            if (workplace.Kind == WorkplaceKind.Machine)
            {
                // Der Rüstzustand umfasst den ganzen Verbund, sobald der erste Auftrag gerüstet wird.
                Setups.Mount(workplaceId, group.Count > 1 ? group : [order], userId);
            }
        }

        if (reasonId is { } r)
        {
            var reason = data.DowntimeReasons.Get(r) ?? throw new IncludisException("Den Grund gibt es nicht.");
            var expected = target switch
            {
                OrderStatus.Setup => MachinePhase.Setup,
                OrderStatus.Teardown => MachinePhase.Teardown,
                _ => (MachinePhase?)null,
            };
            if (target is OrderStatus.Setup or OrderStatus.Teardown && reason.EffectivePhase != expected)
            {
                throw new IncludisException($"„{reason.Name}“ ist kein Grund für {(target == OrderStatus.Setup ? "Rüsten" : "Abrüsten")}.");
            }
        }

        var ev = new OrderEvent(Guid.NewGuid(), order.Id, workplaceId, time.GetUtcNow(), target, userId,
            target is OrderStatus.Interrupted or OrderStatus.Setup or OrderStatus.Teardown ? reasonId : null);
        data.OrderEvents.Save(ev);
        if (target != OrderStatus.Production && Modes.Current(workplaceId) is { Kind: MachineModeKind.Optimization } opt && opt.OrderId == order.Id)
        {
            Modes.End(workplaceId, userId); // Optimieren endet mit der Fertigung
        }

        if (target == OrderStatus.Finished && workplace.Kind == WorkplaceKind.Machine)
        {
            Setups.RemoveOrder(workplaceId, order.Id, userId);
        }

        var states = ActiveWorkplaces(order.Id).Select(w => WorkplaceStatus(order.Id, w)).ToList();
        var overall = states.Contains(OrderStatus.Production) ? OrderStatus.Production
            : states.Contains(OrderStatus.Setup) ? OrderStatus.Setup
            : states.Contains(OrderStatus.Interrupted) ? OrderStatus.Interrupted
            : states.Contains(OrderStatus.Teardown) ? OrderStatus.Teardown
            : OrderStatus.Finished;
        var updated = order with { Status = overall };
        data.Orders.Save(updated);
        if (overall == OrderStatus.Finished)
        {
            PassGoodToSuccessor(updated);
            Finished?.Invoke(updated);
        }

        return ev;
    }

    /// <summary>Folge-Arbeitsgang darf erst beginnen, wenn der vorherige Arbeitsgang weit genug ist (Arbeitsplan des Artikels).</summary>
    private void CheckPredecessor(ProductionOrder order)
    {
        if (Routing.Predecessor(data, order) is not { } previous || previous.Status == OrderStatus.Finished
            || Routing.Rule(data, order) is not { StartAfterPercent: > 0 } rule || GoodQuantity is null)
        {
            return;
        }

        var required = (long)Math.Ceiling(previous.TargetQuantity * Math.Clamp(rule.StartAfterPercent, 0, 100) / 100.0);
        var good = GoodQuantity(previous);
        if (good < required)
        {
            throw new IncludisException($"AG {order.Operation} darf erst beginnen, wenn {rule.StartAfterPercent} % von AG {previous.Operation} fertig sind ({good} von {required} Teilen).");
        }
    }

    /// <summary>Gutmenge als Sollmenge des Folge-Arbeitsgangs übernehmen, wenn der Arbeitsplan es vorsieht.</summary>
    private void PassGoodToSuccessor(ProductionOrder finished)
    {
        if (Routing.Successor(data, finished) is { } next && Routing.Rule(data, next) is { TakeGoodFromPrevious: true } && GoodQuantity is not null
            && next.Status != OrderStatus.Finished)
        {
            data.Orders.Save(next with { TargetQuantity = GoodQuantity(finished) });
        }
    }

    /// <summary>
    /// Auftrag mit allen Arbeitsgängen aus dem Arbeitsplan des Artikels anlegen (je Arbeitsgang ein Auftrag mit gleicher
    /// Nummer). Ohne Arbeitsplan wie <see cref="Create"/>.
    /// </summary>
    public IReadOnlyList<ProductionOrder> CreateWithRouting(ProductionOrder order, SpecService? specs = null)
    {
        var article = data.Articles.Get(order.ArticleId);
        if (article is null || article.Operations.Count == 0 || data.Orders.Get(order.Id) is not null)
        {
            return [Create(order, specs)];
        }

        var created = new List<ProductionOrder>();
        foreach (var op in article.Operations.OrderBy(o => Routing.Key(o.Operation)))
        {
            var first = created.Count == 0;
            created.Add(Create(order with
            {
                Id = first ? order.Id : Guid.NewGuid(),
                Operation = op.Operation,
                MachineId = op.MachineId ?? order.MachineId,
                ToolId = first ? order.ToolId : null,
                // Folge-Arbeitsgänge: Takt aus den Werkzeug-Artikel-Vorgaben, sonst Soll-Takt des Artikels; ein Teil je Takt.
                TargetCycle = first ? order.TargetCycle : specs is not null ? TimeSpan.Zero : article.TargetCycle ?? order.TargetCycle,
                Multiplier = first ? order.Multiplier : specs is not null ? 0 : 1,
            }, specs));
        }

        return created;
    }

    public ScrapBooking BookScrap(Guid orderId, long quantity, Guid? reasonId, Guid? userId, Guid? machineId = null)
    {
        if (quantity <= 0)
        {
            throw new IncludisException("Die Ausschussmenge muss größer als 0 sein.");
        }

        var order = data.Orders.Get(orderId) ?? throw new IncludisException("Den Auftrag gibt es nicht.");
        var booking = new ScrapBooking(Guid.NewGuid(), order.Id, machineId ?? order.MachineId, time.GetUtcNow(), quantity, reasonId, userId);
        data.ScrapBookings.Save(booking);
        return booking;
    }

    /// <summary>Mengenmeldung (gefertigte Teile) an einem Arbeitsplatz, vor allem an Handarbeitsplätzen.</summary>
    public ProductionBooking BookQuantity(Guid orderId, Guid machineId, long quantity, Guid? userId)
    {
        if (quantity <= 0)
        {
            throw new IncludisException("Die Menge muss größer als 0 sein.");
        }

        var order = data.Orders.Get(orderId) ?? throw new IncludisException("Den Auftrag gibt es nicht.");
        if (!ActiveStates.Contains(WorkplaceStatus(order.Id, machineId)))
        {
            throw new IncludisException($"Auftrag {order.Number} ist an diesem Arbeitsplatz nicht angemeldet.");
        }

        var booking = new ProductionBooking(Guid.NewGuid(), order.Id, machineId, time.GetUtcNow(), quantity, userId);
        data.ProductionBookings.Save(booking);
        return booking;
    }

    public void ReportGood(Guid orderId, long quantity)
    {
        var order = data.Orders.Get(orderId) ?? throw new IncludisException("Den Auftrag gibt es nicht.");
        data.Orders.Save(order with { ReportedGood = quantity });
    }

    public void TransferSetupParts(Guid orderId, long quantity)
    {
        var order = data.Orders.Get(orderId) ?? throw new IncludisException("Den Auftrag gibt es nicht.");
        data.Orders.Save(order with { TransferredSetupParts = quantity });
    }

    /// <summary>
    /// Zeiträume, in denen Stillstände automatisch gebucht sind: begründete Unterbrechungen, Rüsten und Abrüsten mit dem
    /// gewählten Grund (sonst dem Standardgrund), Optimieren und Mustern. Spätere Einträge gehen vor (Betriebsarten vor
    /// dem Auftragsstatus).
    /// </summary>
    public IReadOnlyList<PhaseBooking> PhaseBookings(Guid machineId, TimeInterval period)
    {
        var result = new List<PhaseBooking>();
        var setup = Modes.DefaultReason(MachinePhase.Setup)?.Id;
        var teardown = Modes.DefaultReason(MachinePhase.Teardown)?.Id;
        foreach (var s in SegmentsOnMachine(machineId, period))
        {
            var (reason, phase) = s.Status switch
            {
                OrderStatus.Interrupted => (s.ReasonId, (MachinePhase?)null),
                OrderStatus.Setup => (s.ReasonId ?? setup, MachinePhase.Setup),
                OrderStatus.Teardown => (s.ReasonId ?? teardown, MachinePhase.Teardown),
                _ => (null, null),
            };
            if (reason is { } id)
            {
                result.Add(new PhaseBooking(s.Interval, id, phase));
            }
        }

        foreach (var m in Modes.Overlapping(machineId, period))
        {
            if (Modes.Clip(m, period) is { } clipped && (m.ReasonId ?? Modes.DefaultReason(m.Phase)?.Id) is { } id)
            {
                result.Add(new PhaseBooking(clipped, id, m.Phase));
            }
        }

        return result;
    }

    /// <summary>Buchungen übereinanderlegen: jede spätere schneidet die früheren dort aus, wo sie sich überlappen.</summary>
    public static IReadOnlyList<(TimeInterval Interval, Guid ReasonId)> Layer(IEnumerable<(TimeInterval Interval, Guid ReasonId)> lower, IReadOnlyList<PhaseBooking> upper)
    {
        var layers = lower.Select(l => (l.Interval, l.ReasonId)).Concat(upper.Select(u => (u.Interval, u.ReasonId))).ToList();
        var result = new List<(TimeInterval, Guid)>();
        for (var i = 0; i < layers.Count; i++)
        {
            var above = layers.Skip(i + 1).Select(l => l.Interval).ToList();
            foreach (var piece in IntervalSet.Subtract([layers[i].Interval], above))
            {
                result.Add((piece, layers[i].ReasonId));
            }
        }

        return result;
    }

    /// <summary>Statusabschnitte eines Auftrags je Arbeitsplatz; der letzte offene Abschnitt endet „jetzt“.</summary>
    public IReadOnlyList<OrderSegment> Segments(Guid orderId) =>
        [.. BuildSegments(data.OrderEvents.Where(e => e.OrderId == orderId)).OrderBy(s => s.Interval.Start)];

    /// <summary>
    /// Alle Auftragsabschnitte an einem Arbeitsplatz, die den Zeitraum berühren. Liest nur die Ereignisse dieses
    /// Arbeitsplatzes im Zeitraum und die letzten davor (für den Zustand zu Beginn), nie die ganze Historie.
    /// </summary>
    public IReadOnlyList<OrderSegment> SegmentsOnMachine(Guid machineId, TimeInterval period)
    {
        var (start, end) = (period.Start, period.End);
        var inside = data.OrderEvents.Where(e => e.MachineId == machineId && e.Timestamp >= start && e.Timestamp < end);
        var before = data.OrderEvents.Query(q => q
            .Where(e => e.MachineId == machineId && e.Timestamp < start)
            .OrderByDescending(e => e.Timestamp)
            .Take(50));
        return [.. BuildSegments(before.Concat(inside))
            .Select(s => s.Interval.Intersect(period) is { } clipped ? s with { Interval = clipped } : null)
            .OfType<OrderSegment>()
            .OrderBy(s => s.Interval.Start)];
    }

    /// <summary>Abschnitte aus Ereignissen: je Auftrag und Arbeitsplatz von Ereignis zu Ereignis, der letzte bis jetzt.</summary>
    private IEnumerable<OrderSegment> BuildSegments(IEnumerable<OrderEvent> events)
    {
        var now = time.GetUtcNow();
        foreach (var perWorkplace in events.GroupBy(e => (e.OrderId, e.MachineId)))
        {
            var list = perWorkplace.OrderBy(e => e.Timestamp).ToList();
            for (var i = 0; i < list.Count; i++)
            {
                var ev = list[i];
                if (ev.Status is OrderStatus.Finished or OrderStatus.Created)
                {
                    continue;
                }

                var to = i + 1 < list.Count ? list[i + 1].Timestamp : now;
                if (to > ev.Timestamp)
                {
                    yield return new OrderSegment(ev.OrderId, ev.MachineId, ev.Status, new TimeInterval(ev.Timestamp, to), ev.ReasonId);
                }
            }
        }
    }

    /// <summary>
    /// Laufzeit eines Arbeitsplatzes: an Maschinen aus dem Signal „läuft“, an Handarbeitsplätzen die Zeit,
    /// in der ein Auftrag dort in Produktion ist.
    /// </summary>
    public IReadOnlyList<TimeInterval> RunningIntervals(Machine machine, TimeInterval period)
    {
        if (machine.Kind == WorkplaceKind.Manual)
        {
            return IntervalSet.Normalize(SegmentsOnMachine(machine.Id, period)
                .Where(s => s.Status == OrderStatus.Production)
                .Select(s => s.Interval));
        }

        var initial = data.Signals.LastBefore(machine.Id, SignalKind.Running, period.Start)?.Value > 0.5;
        return SignalTimeline.BuildRunningIntervals(
            data.Signals.Read(machine.Id, SignalKind.Running, period).Select(s => new RunningSignal(s.Timestamp, s.Value > 0.5)),
            period,
            initial);
    }

    /// <summary>Läuft der Arbeitsplatz gerade, und seit wann (letzter Wechsel)?</summary>
    public (bool Running, DateTimeOffset? Since) RunningState(Machine machine)
    {
        var now = time.GetUtcNow();
        if (machine.Kind == WorkplaceKind.Manual)
        {
            var last = data.OrderEvents.Where(e => e.MachineId == machine.Id && e.Timestamp <= now).MaxBy(e => e.Timestamp);
            return (last?.Status == OrderStatus.Production, last?.Timestamp);
        }

        var lastRun = data.Signals.LastBefore(machine.Id, SignalKind.Running, now.AddTicks(1));
        return (lastRun?.Value > 0.5, lastRun?.Timestamp);
    }

    /// <summary>
    /// Importiert Aufträge aus CSV (ERP-Export). Erste Zeile: Spaltennamen. Pflicht: Auftrag, Artikel, Maschine,
    /// Sollmenge. Optional: Solltakt (Sekunden je Takt), Arbeitsgang, Multiplikator, Werkzeug, Termin, Verbund (Fertigungsverbund); fehlende
    /// Werte kommen aus den Fertigungsdaten.
    /// Trennzeichen Semikolon oder Komma; Zahlen mit Komma oder Punkt.
    /// </summary>
    public ImportResult ImportCsv(string csv, Guid plantId, SpecService? specs = null)
    {
        var lines = csv.Replace("\r", string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length < 2)
        {
            return new ImportResult(0, 0, ["Die Datei enthält keine Aufträge."]);
        }

        var separator = lines[0].Contains(';') ? ';' : ',';
        var header = lines[0].Split(separator).Select(h => h.Trim().Trim('"').ToLowerInvariant()).ToList();
        int Col(params string[] names) => header.FindIndex(h => names.Contains(h));

        var cOrder = Col("auftrag", "auftragsnummer", "order");
        var cOperation = Col("arbeitsgang", "ag", "operation");
        var cArticle = Col("artikel", "artikelnummer", "article");
        var cMachine = Col("maschine", "maschinennummer", "arbeitsplatz", "machine");
        var cQuantity = Col("sollmenge", "menge", "quantity");
        var cCycle = Col("solltakt", "takt", "taktzeit", "cycle");
        var cMultiplier = Col("multiplikator", "kavitaet", "kavität", "multiplier");
        var cTool = Col("werkzeug", "tool");
        var cDue = Col("termin", "liefertermin", "due");
        var cGroup = Col("verbund", "fertigungsverbund", "rungroup");

        var errors = new List<string>();
        if (cOrder < 0 || cArticle < 0 || cMachine < 0 || cQuantity < 0)
        {
            return new ImportResult(0, 0, ["Pflichtspalten fehlen: Auftrag, Artikel, Maschine, Sollmenge."]);
        }

        int created = 0, updated = 0;
        for (var i = 1; i < lines.Length; i++)
        {
            var cells = lines[i].Split(separator).Select(c => c.Trim().Trim('"')).ToArray();
            string Cell(int c) => c >= 0 && c < cells.Length ? cells[c] : string.Empty;
            try
            {
                var machine = data.MachineByNumber(Cell(cMachine))
                    ?? throw new IncludisException($"Maschine „{Cell(cMachine)}“ unbekannt.");
                var article = data.Articles.All().FirstOrDefault(a => a.Number == Cell(cArticle) && a.PlantId == plantId)
                    ?? SaveAndReturn(new Article(Guid.NewGuid(), plantId, Cell(cArticle), Cell(cArticle), null));
                var tool = cTool >= 0 && Cell(cTool).Length > 0
                    ? data.Tools.All().FirstOrDefault(t => t.Number == Cell(cTool) && t.PlantId == plantId)
                    : null;
                // Fehlende Werte (0) ergänzt Create aus den Fertigungsdaten.
                var multiplier = cMultiplier >= 0 && Cell(cMultiplier).Length > 0
                    ? int.Parse(Cell(cMultiplier), CultureInfo.InvariantCulture)
                    : specs is null ? tool?.Multiplier ?? 1 : 0;
                var quantity = (long)ParseNumber(Cell(cQuantity));
                var cycle = cCycle >= 0 && Cell(cCycle).Length > 0 ? TimeSpan.FromSeconds(ParseNumber(Cell(cCycle))) : TimeSpan.Zero;
                DateTimeOffset? due = cDue >= 0 && DateTimeOffset.TryParse(Cell(cDue), CultureInfo.GetCultureInfo("de-DE"), DateTimeStyles.AssumeLocal, out var d) ? d : null;
                var operation = cOperation >= 0 ? Cell(cOperation) : null;

                var existing = data.Orders.All().FirstOrDefault(o => o.PlantId == plantId && o.Number == Cell(cOrder) && o.Operation == operation);
                if (existing is { Status: not OrderStatus.Created })
                {
                    errors.Add($"Zeile {i + 1}: Auftrag {Cell(cOrder)} läuft bereits und wurde nicht geändert.");
                    continue;
                }

                var order = new ProductionOrder(existing?.Id ?? Guid.NewGuid(), plantId, Cell(cOrder), article.Id, machine.Id, quantity, cycle, multiplier)
                {
                    ToolId = tool?.Id,
                    Operation = operation,
                    DueDate = due,
                    Source = OrderSource.Erp,
                    RunGroup = cGroup >= 0 && Cell(cGroup).Length > 0 ? Cell(cGroup) : null,
                    ExtraToolIds = existing?.ExtraToolIds ?? [],
                };
                Create(order, specs);
                if (existing is null)
                {
                    created++;
                }
                else
                {
                    updated++;
                }
            }
            catch (Exception ex) when (ex is IncludisException or FormatException or OverflowException)
            {
                errors.Add($"Zeile {i + 1}: {ex.Message}");
            }
        }

        return new ImportResult(created, updated, errors);

        Article SaveAndReturn(Article a)
        {
            data.Articles.Save(a);
            return a;
        }
    }

    private static double ParseNumber(string text) =>
        double.Parse(text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture);
}
