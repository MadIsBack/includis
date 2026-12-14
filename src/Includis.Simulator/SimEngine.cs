using System.Collections.Concurrent;
using System.Text;
using Includis.Core.Domain;

namespace Includis.Simulator;

/// <summary>
/// Ablaufsteuerung: Takt von 1 s, je Maschine Lebenszyklus (kein Auftrag → Rüsten → Produktion → Pause → …), Signale an
/// alle Ziele, Gründe nachbuchen, Zusammenfassung und Vergleich. Der Simulator rechnet nichts aus, was INCLUDIS rechnen soll
/// (keine Stillstandserkennung, keine Kennzahlen); er liefert nur Rohdaten und Werkerbuchungen.
/// </summary>
public sealed class SimEngine(SimContext sim)
{
    private static readonly OrderStatus[] Active = [OrderStatus.Setup, OrderStatus.Production, OrderStatus.Interrupted, OrderStatus.Teardown];

    private readonly OrderPlanner _planner = new(sim);
    private readonly ReasonBooker _booker = new(sim);
    private readonly Comparer _comparer = new(sim);
    private readonly ConcurrentDictionary<string, Task> _actions = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, Task> _bookings = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, SemaphoreSlim> _send = [];
    private readonly ConcurrentDictionary<string, Lock> _locks = new(StringComparer.OrdinalIgnoreCase);

    // Auftragsauswahl und Rüsten nacheinander: zwei Maschinen dürfen nicht gleichzeitig dasselbe freie Werkzeug wählen.
    private readonly SemaphoreSlim _selectGate = new(1, 1);
    private DateTimeOffset _nextSummary;
    private Task? _summary;

    private SimOptions O => sim.Options;

    public SimContext Context => sim;

    public OrderPlanner Planner => _planner;

    public ReasonBooker Booker => _booker;

    public Comparer Comparer => _comparer;

    /// <summary>Stammdaten laden, Maschinen wählen, Statistik bilden, Zustand beim Programmstart übernehmen.</summary>
    public async Task InitializeAsync(CancellationToken ct)
    {
        var now = sim.Now;
        sim.SimStart = now;
        _nextSummary = now.AddMinutes(O.SummaryMinutes);
        foreach (var t in sim.Targets)
        {
            await t.LoadMasterDataAsync(ct);
            _send[t.Name] = new SemaphoreSlim(1, 1);
        }

        sim.State.Load();
        sim.Log.Write(LogArea.Start, $"Ziele: {string.Join(", ", sim.Targets.Select(t => $"{t.Name} ({t.Machines.Count} Arbeitsplätze, {t.Tools.Count} Werkzeuge, {t.Articles.Count} Artikel)"))}; Seed {O.Seed}{(O.DryRun ? "; NUR PROTOKOLLIEREN" : string.Empty)}");

        foreach (var number in SelectMachines())
        {
            var machine = new MachineSim(number, sim.Random, O);
            sim.Machines[number] = machine;
            var history = await sim.Primary.Api.StopsAsync(number, now.AddDays(-Math.Max(O.Downtime.StatisticDays, O.Reasons.WeightDays)), now, ct);
            machine.Profile = StopStatistics.Vary(StopStatistics.Profile(history, now, O.Downtime), sim.Random, O.Downtime);
            _booker.Learn(history, now);
            await InitMachineAsync(machine, ct);
        }

        sim.Log.Write(LogArea.Start, $"{sim.Machines.Count} Maschinen simuliert: {string.Join(", ", sim.Machines.Values.OrderBy(m => m.Number, StringComparer.OrdinalIgnoreCase).Select(m => $"{m.Number} {m.Phase}{(m.Order is null ? string.Empty : " " + m.Order.Key)}"))}");
    }

    /// <summary>Nur Maschinen (keine Handarbeitsplätze), ohne echte Signalquelle, in allen Zielen vorhanden; optional feste Liste.</summary>
    public IReadOnlyList<string> SelectMachines()
    {
        var result = new List<string>();
        foreach (var m in sim.Primary.Machines.Values.OrderBy(m => m.Number, StringComparer.OrdinalIgnoreCase))
        {
            if (O.Machines.Count > 0 && !O.Machines.Contains(m.Number, StringComparer.OrdinalIgnoreCase))
            {
                continue;
            }

            string? skip = m.Kind != WorkplaceKind.Machine ? "Handarbeitsplatz"
                : O.SkipMachinesWithSignalSource && !string.IsNullOrWhiteSpace(m.SignalSource) && !m.SignalSource.StartsWith("sim", StringComparison.OrdinalIgnoreCase) ? $"echte Signalquelle {m.SignalSource}"
                : sim.Targets.FirstOrDefault(t => !t.Machines.ContainsKey(m.Number)) is { } missing ? $"fehlt in {missing.Name}"
                : null;
            if (skip is null)
            {
                result.Add(m.Number);
            }
            else if (O.Machines.Count > 0 || skip.StartsWith("fehlt", StringComparison.Ordinal))
            {
                sim.Log.Write(skip.StartsWith("fehlt", StringComparison.Ordinal) ? LogArea.Abweichung : LogArea.Start, $"{m.Number} wird nicht simuliert: {skip}");
            }
        }

        return result;
    }

    private async Task InitMachineAsync(MachineSim m, CancellationToken ct)
    {
        var now = sim.Now;
        var status = await sim.Primary.Api.StatusAsync(m.Number, ct);
        var number = status?["order"]?.GetValue<string>();
        foreach (var other in sim.Targets.Skip(1))
        {
            var theirs = (await other.Api.StatusAsync(m.Number, ct))?["order"]?.GetValue<string>();
            if (theirs != number)
            {
                sim.Log.Write(LogArea.Abweichung, $"{m.Number}: beim Start aktiver Auftrag {sim.Primary.Name}={number ?? "–"}, {other.Name}={theirs ?? "–"}");
            }
        }

        var order = number is null ? null
            : (await sim.Primary.OrdersAsync(m.Number, ct, 0)).Where(o => o.Number == number && Active.Contains(o.Status)).OrderBy(o => o.Operation).FirstOrDefault();
        if (order is null)
        {
            m.Phase = Phase.NoOrder;
            m.PhaseUntil = now.AddSeconds(sim.Random.Uniform(O.Orders.InitialSearchMinSeconds, O.Orders.InitialSearchMaxSeconds));
            lock (Sync(m))
            {
                m.Halt(now);
            }

            return;
        }

        var setup = await sim.Primary.SetupAsync(m.Number, ct, 0);
        var simOrder = ToSim(order, setup);
        var state = sim.State.Get(m.Number, simOrder.Key);
        sim.SimTools[m.Number] = [.. _planner.ToolNumbers(order)];
        sim.Touch(m.Number, order);
        switch (order.Status)
        {
            case OrderStatus.Production:
                var start = state?.ProductionStart ?? setup?.ValidFrom ?? now;
                var planned = state?.PlannedEnd ?? start.AddDays(sim.Random.Uniform(O.Orders.MinDays, O.Orders.MaxDays));
                if (planned < now.AddMinutes(O.Orders.StartupEndMinMinutes))
                {
                    planned = now.AddMinutes(sim.Random.Uniform(O.Orders.StartupEndMinMinutes, O.Orders.StartupEndMaxMinutes));
                }

                long strokes = 0;
                if ((await sim.Primary.Api.OrderKpiAsync(order.Id, ct))?["quantities"]?["produced"]?.GetValue<long>() is { } produced)
                {
                    strokes = produced / Math.Max(1, simOrder.Cavities);
                }

                lock (Sync(m))
                {
                    m.ResumeProduction(now, simOrder, start, planned, strokes);
                }

                sim.State.Set(m.Number, new StateStore.MachineState(simOrder.Key, start, planned, null));
                break;
            case OrderStatus.Teardown:
                // Abrüsten wird nicht simuliert: Auftrag gleich beenden.
                m.Order = simOrder;
                m.Phase = Phase.Production;
                m.ProductionStart = now.AddMinutes(-O.Orders.MinRunMinutes);
                m.PlannedEnd = now;
                lock (Sync(m))
                {
                    m.Halt(now);
                }

                break;
            default:
                // Rüsten oder Unterbrochen: Rüstdauer (neu gezogen oder gemerkt), dann Starten.
                m.Order = simOrder;
                m.Phase = Phase.Setup;
                m.PhaseUntil = state?.SetupUntil ?? now.Add(SetupDuration(order));
                lock (Sync(m))
                {
                    m.Halt(now);
                }

                sim.State.Set(m.Number, new StateStore.MachineState(simOrder.Key, null, null, m.PhaseUntil));
                break;
        }
    }

    /// <summary>Simulation laufen lassen: wartet bis zum Startzeitpunkt, dann Takt für Takt.</summary>
    public async Task RunAsync(CancellationToken ct)
    {
        if (O.StartAt is { } startAt && startAt > sim.Now)
        {
            sim.Log.Write(LogArea.Start, $"Warte bis {startAt.ToLocalTime():dd.MM.yyyy HH:mm:ss}");
            await Task.Delay(startAt - sim.Now, sim.Time, ct);
        }

        await InitializeAsync(ct);
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(O.TickSeconds), sim.Time);
        try
        {
            do
            {
                await StepAsync(ct);
            }
            while (await timer.WaitForNextTickAsync(ct));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Ende: ausstehende Signale noch senden.
            await FlushAsync(null, CancellationToken.None);
        }
    }

    /// <summary>Ein Simulationstakt: je Maschine prüfen, was fällig ist; danach Signale senden.</summary>
    public async Task StepAsync(CancellationToken ct)
    {
        var now = sim.Now;
        foreach (var m in sim.Machines.Values)
        {
            if (O.Reasons.Enabled && !_bookings.ContainsKey(m.Number) && sim.Random.Chance(O.Reasons.RatePerDay, O.TickSeconds))
            {
                Launch(_bookings, m.Number, () => _booker.BookAsync(m.Number, ct));
            }

            if (m.Busy)
            {
                continue;
            }

            switch (m.Phase)
            {
                case Phase.Production:
                    bool finish;
                    lock (Sync(m))
                    {
                        m.Advance(now);
                        finish = m.FinishDue(now);
                        if (finish)
                        {
                            m.Halt(now);
                        }
                    }

                    if (finish)
                    {
                        StartAction(m, () => FinishAsync(m, ct));
                    }

                    break;
                case Phase.Setup when now >= m.PhaseUntil:
                    StartAction(m, () => StartOrderAsync(m, ct));
                    break;
                case Phase.NoOrder or Phase.Pause when now >= m.PhaseUntil:
                    StartAction(m, () => SetupNextAsync(m, ct));
                    break;
                default:
                    if (O.ProcessData)
                    {
                        lock (Sync(m))
                        {
                            m.Advance(now);
                        }
                    }

                    break;
            }
        }

        await FlushAsync(null, ct);

        if (now >= _nextSummary && (_summary is null || _summary.IsCompleted))
        {
            _nextSummary = now.AddMinutes(O.SummaryMinutes);
            _summary = Task.Run(() => SummaryAsync(ct), ct);
        }
    }

    /// <summary>Für Tests: warten, bis alle Auftragsaktionen und Buchungen fertig sind.</summary>
    public async Task WhenIdleAsync()
    {
        await Task.WhenAll(_actions.Values.Concat(_bookings.Values).Append(_summary ?? Task.CompletedTask));
    }

    private void StartAction(MachineSim m, Func<Task> action)
    {
        m.Busy = true;
        Launch(_actions, m.Number, async () =>
        {
            try
            {
                await action();
            }
            finally
            {
                m.Busy = false;
            }
        });
    }

    private void Launch(ConcurrentDictionary<string, Task> tasks, string key, Func<Task> work)
    {
        tasks[key] = Task.Run(async () =>
        {
            try
            {
                await work();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                sim.Log.Write(LogArea.Auftrag, $"{key}: Fehler {ex.GetType().Name}: {ex.Message}");
            }
            finally
            {
                tasks.TryRemove(key, out _);
            }
        });
    }

    // ── Auftragsaktionen ────────────────────────────────────────────────

    /// <summary>Nächsten Auftrag wählen (oder anlegen) und rüsten.</summary>
    private async Task SetupNextAsync(MachineSim m, CancellationToken ct)
    {
        await _selectGate.WaitAsync(ct);
        try
        {
            await SetupNextLockedAsync(m, ct);
        }
        finally
        {
            _selectGate.Release();
        }
    }

    private async Task SetupNextLockedAsync(MachineSim m, CancellationToken ct)
    {
        var order = await _planner.NextOrderAsync(m.Number, ct);
        var now = sim.Now;
        if (order is null)
        {
            m.Phase = Phase.NoOrder;
            m.PhaseUntil = now.AddMinutes(O.Orders.RetrySearchMinutes);
            sim.Log.Write(LogArea.Auftrag, $"{m.Number}: kein Auftrag, neuer Versuch um {m.PhaseUntil.ToLocalTime():HH:mm}");
            return;
        }

        await FlushAsync(m.Number, ct);
        var results = await Transition(m.Number, order, OrderStatus.Setup, O.Orders.SetupReasonCode, ct);
        sim.Log.Write(LogArea.Auftrag, $"{m.Number}: Rüsten {Key(order)}: {Targets.Describe(sim, results)}");
        Targets.CheckSame(sim, $"{m.Number}: Rüsten {Key(order)}", results);
        Invalidate(m.Number);
        now = sim.Now;
        if (!results[0].Ok)
        {
            sim.SkippedOrders[OrderPlanner.Key(m.Number, order)] = 0;
            m.Phase = Phase.NoOrder;
            m.PhaseUntil = now.AddMinutes(O.Orders.RetrySearchMinutes);
            return;
        }

        Interlocked.Increment(ref sim.Setups);
        sim.Touch(m.Number, order);
        sim.SimTools[m.Number] = [.. _planner.ToolNumbers(order)];
        var setup = O.DryRun ? null : await sim.Primary.SetupAsync(m.Number, ct, 0);
        m.Order = ToSim(order, setup);
        m.Phase = Phase.Setup;
        var duration = SetupDuration(order);
        m.PhaseUntil = now.Add(duration);
        sim.State.Set(m.Number, new StateStore.MachineState(m.Order.Key, null, null, m.PhaseUntil));
        sim.Log.Write(LogArea.Auftrag, $"{m.Number}: Rüstdauer {duration.TotalMinutes:0.#} min, Start um {m.PhaseUntil.ToLocalTime():HH:mm:ss}");
    }

    /// <summary>Nach der Rüstdauer starten; die Maschine steht danach noch 120 … 280 s (Anlauf).</summary>
    private async Task StartOrderAsync(MachineSim m, CancellationToken ct)
    {
        var order = m.Order!;
        await FlushAsync(m.Number, ct);
        var results = await Transition(m.Number, order, OrderStatus.Production, null, ct);
        sim.Log.Write(LogArea.Auftrag, $"{m.Number}: Starten {order.Key}: {Targets.Describe(sim, results)}");
        Targets.CheckSame(sim, $"{m.Number}: Starten {order.Key}", results);
        Invalidate(m.Number);
        var now = sim.Now;
        if (!results[0].Ok)
        {
            m.PhaseUntil = now.AddMinutes(O.Orders.RetryStartMinutes);
            return;
        }

        Interlocked.Increment(ref sim.Starts);
        lock (Sync(m))
        {
            m.BeginProduction(now, order);
        }

        sim.State.Set(m.Number, new StateStore.MachineState(order.Key, now, m.PlannedEnd, null));
        await FlushAsync(m.Number, ct);
    }

    /// <summary>Beenden: geplantes Ende oder Sollmenge + 10 % erreicht. Danach 1 … 15 min Pause.</summary>
    private async Task FinishAsync(MachineSim m, CancellationToken ct)
    {
        var order = m.Order!;
        await FlushAsync(m.Number, ct);
        var results = await Transition(m.Number, order, OrderStatus.Finished, null, ct);
        sim.Log.Write(LogArea.Auftrag, $"{m.Number}: Beenden {order.Key} nach {m.Strokes ?? 0} Hüben ({(m.Strokes ?? 0) * order.Cavities} Teile, Soll {order.TargetQuantity}): {Targets.Describe(sim, results)}");
        Targets.CheckSame(sim, $"{m.Number}: Beenden {order.Key}", results);
        Invalidate(m.Number);
        var now = sim.Now;
        if (!results[0].Ok)
        {
            m.FinishRetryAt = now.AddMinutes(O.Orders.RetryFinishMinutes);
            return;
        }

        Interlocked.Increment(ref sim.Finishes);
        m.Phase = Phase.Pause;
        m.Order = null;
        m.PhaseUntil = now.AddMinutes(sim.Random.Uniform(O.Orders.PauseMinMinutes, O.Orders.PauseMaxMinutes));
        sim.SimTools.TryRemove(m.Number, out _);
        sim.State.Set(m.Number, null);
    }

    private Task<IReadOnlyList<ActionResult>> Transition(string machine, ProductionOrder order, OrderStatus status, string? reasonCode, CancellationToken ct) =>
        Transition(machine, order.Number, order.Operation, status, reasonCode, ct);

    private Task<IReadOnlyList<ActionResult>> Transition(string machine, SimOrder order, OrderStatus status, string? reasonCode, CancellationToken ct) =>
        Transition(machine, order.Number, order.Operation, status, reasonCode, ct);

    /// <summary>Derselbe Befehl gleichzeitig an alle Ziele; jedes antwortet mit Ergebnis und Auftragsstatus danach.</summary>
    private Task<IReadOnlyList<ActionResult>> Transition(string machine, string number, string? operation, OrderStatus status, string? reasonCode, CancellationToken ct) =>
        sim.Targets.ForAllAsync(sim, async t =>
        {
            var order = await t.FindOrderAsync(machine, number, operation, ct, fresh: true);
            if (order is null)
            {
                return new ActionResult(false, "Auftrag fehlt");
            }

            Guid? reason = reasonCode is null ? null : t.ReasonByCode(reasonCode)?.Id;
            return await t.Api.TransitionAsync(order.Id, status, reason, O.PersonnelNumber, ct);
        });

    private void Invalidate(string machine)
    {
        foreach (var t in sim.Targets)
        {
            t.InvalidateOrders(machine);
            t.InvalidateSetup(machine);
        }
    }

    /// <summary>Rüstdauer = Sollrüstzeit × 0,8 … 1,5; ohne Sollrüstzeit 30 min.</summary>
    private TimeSpan SetupDuration(ProductionOrder order)
    {
        var minutes = order.PlannedSetupMinutes > 0 ? order.PlannedSetupMinutes : O.Orders.DefaultSetupMinutes;
        return TimeSpan.FromMinutes(minutes * sim.Random.Uniform(O.Orders.SetupFactorMin, O.Orders.SetupFactorMax));
    }

    private SimOrder ToSim(ProductionOrder order, MachineSetup? setup)
    {
        var cavities = setup?.CavitiesFor(order.Id) is > 0 and var c ? c : Math.Max(1, order.Multiplier);
        var cycle = order.TargetCycle > TimeSpan.Zero ? order.TargetCycle.TotalSeconds : O.Cycle.DefaultSeconds;
        return new SimOrder(order.Number, order.Operation, order.TargetQuantity, cycle, cavities);
    }

    private static string Key(ProductionOrder o) => o.Operation is null ? o.Number : $"{o.Number} AG {o.Operation}";

    private Lock Sync(MachineSim m) => _locks.GetOrAdd(m.Number, _ => new Lock());

    // ── Signale ─────────────────────────────────────────────────────────

    /// <summary>
    /// Gesammelte Signale an alle Ziele senden (alle oder nur eine Maschine). Ist ein Ziel nicht erreichbar, bleiben die
    /// Signale in dessen Warteschlange und werden in Reihenfolge nachgeliefert.
    /// </summary>
    public async Task FlushAsync(string? onlyMachine, CancellationToken ct)
    {
        foreach (var m in sim.Machines.Values)
        {
            if (onlyMachine is not null && !string.Equals(m.Number, onlyMachine, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            List<SimSignal> batch;
            lock (Sync(m))
            {
                if (m.Pending.Count == 0)
                {
                    continue;
                }

                batch = [.. m.Pending.OrderBy(s => s.Timestamp)];
                m.Pending.Clear();
            }

            if (O.DryRun)
            {
                LogDry(m.Number, batch);
                continue;
            }

            foreach (var t in sim.Targets)
            {
                lock (t.Queue)
                {
                    if (!t.Queue.TryGetValue(m.Number, out var q))
                    {
                        t.Queue[m.Number] = q = [];
                    }

                    q.AddRange(batch);
                }
            }
        }

        if (O.DryRun)
        {
            return;
        }

        await Task.WhenAll(sim.Targets.Select(t => SendAsync(t, onlyMachine, ct)));
    }

    private async Task SendAsync(TargetContext t, string? onlyMachine, CancellationToken ct)
    {
        var gate = _send[t.Name];
        await gate.WaitAsync(ct);
        try
        {
            List<(string Machine, List<SimSignal> Signals)> work;
            lock (t.Queue)
            {
                work = [.. t.Queue.Where(q => q.Value.Count > 0 && (onlyMachine is null || string.Equals(q.Key, onlyMachine, StringComparison.OrdinalIgnoreCase)))
                    .Select(q => (q.Key, q.Value.ToList()))];
            }

            foreach (var (machine, signals) in work)
            {
                try
                {
                    foreach (var chunk in signals.Chunk(5000))
                    {
                        await t.Api.SendSignalsAsync(machine, chunk, ct);
                    }

                    lock (t.Queue)
                    {
                        t.Queue[machine].RemoveRange(0, signals.Count);
                    }

                    if (!t.Reachable)
                    {
                        t.Reachable = true;
                        sim.Log.Write(LogArea.Signal, $"{t.Name} wieder erreichbar, gepufferte Signale nachgeliefert");
                    }
                }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
                {
                    if (t.Reachable)
                    {
                        t.Reachable = false;
                        sim.Log.Write(LogArea.Abweichung, $"{t.Name} nicht erreichbar ({ex.Message}); Signale werden gepuffert");
                    }

                    return;
                }
                catch (InvalidOperationException ex)
                {
                    sim.Log.Write(LogArea.Abweichung, ex.Message);
                    lock (t.Queue)
                    {
                        t.Queue[machine].Clear();
                    }
                }
            }
        }
        finally
        {
            gate.Release();
        }
    }

    private void LogDry(string machine, List<SimSignal> batch)
    {
        foreach (var s in batch.Where(s => s.Kind == SignalKind.Running))
        {
            sim.Log.Write(LogArea.Signal, $"{machine}: läuft = {s.Value} um {s.Timestamp.ToLocalTime():HH:mm:ss.fff}");
        }

        var strokes = batch.Where(s => s.Kind == SignalKind.Stroke).Sum(s => s.Value);
        if (strokes > 0)
        {
            sim.Log.Write(LogArea.Signal, $"{machine}: {strokes} Hübe, letzter Takt {batch.Last(s => s.Kind == SignalKind.CycleTime).Value:0.###} s");
        }
    }

    // ── Zusammenfassung und Vergleich ───────────────────────────────────

    public async Task SummaryAsync(CancellationToken ct)
    {
        var phases = sim.Machines.Values.GroupBy(m => m.Phase).OrderBy(g => g.Key).Select(g => $"{g.Key} {g.Count()}");
        var text = new StringBuilder();
        text.Append($"seit {sim.SimStart.ToLocalTime():dd.MM. HH:mm}: {sim.Machines.Values.Sum(m => m.TotalStrokes)} Hübe, {sim.Machines.Values.Sum(m => m.Toggles)} Läuft-Wechsel, ");
        text.Append($"gerüstet {sim.Setups}, gestartet {sim.Starts}, beendet {sim.Finishes}, angelegt {sim.Created}, Gründe {sim.ReasonsBooked}, Abweichungen {sim.Log.Deviations}; ");
        text.Append($"Phasen: {string.Join(", ", phases)}");
        sim.Log.Write(LogArea.Zusammenfassung, text.ToString());

        if (O.DryRun)
        {
            return;
        }

        var counts = new List<(string Target, int Running, int WithOrder, int Stops)>();
        foreach (var t in sim.Targets)
        {
            int running = 0, withOrder = 0, stops = 0;
            try
            {
                foreach (var machine in sim.Machines.Keys)
                {
                    var status = await t.Api.StatusAsync(machine, ct);
                    running += status?["running"]?.GetValue<bool>() == true ? 1 : 0;
                    withOrder += status?["order"] is not null ? 1 : 0;
                    stops += (await t.Api.StopsAsync(machine, sim.SimStart, sim.Now, ct)).Count;
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                sim.Log.Write(LogArea.Zusammenfassung, $"{t.Name} nicht lesbar: {ex.Message}");
                continue;
            }

            counts.Add((t.Name, running, withOrder, stops));
            sim.Log.Write(LogArea.Zusammenfassung, $"{t.Name}: {running} laufen, {withOrder} mit Auftrag, {stops} Stillstände seit Simulationsbeginn");
        }

        if (counts.Count > 1 && counts.Any(c => c.WithOrder != counts[0].WithOrder || c.Stops != counts[0].Stops))
        {
            sim.Log.Write(LogArea.Abweichung, $"Zusammenfassung: {string.Join(", ", counts.Select(c => $"{c.Target} {c.WithOrder} mit Auftrag/{c.Stops} Stillstände"))}");
        }

        await _comparer.RunAsync(ct);
    }

    // ── Prüfen (nur lesend) ─────────────────────────────────────────────

    /// <summary>Verbindungen, Stammdaten je Ziel, gewählte Maschinen, Signale, Stillstandsstatistik und Gründe – ohne zu schreiben.</summary>
    public async Task CheckAsync(CancellationToken ct)
    {
        var now = sim.Now;
        foreach (var t in sim.Targets)
        {
            try
            {
                await t.LoadMasterDataAsync(ct);
                var orders = await t.Api.OrdersAsync(null, null, ct);
                sim.Log.Write(LogArea.Start, $"{t.Name}: erreichbar; {t.Machines.Count} Arbeitsplätze ({t.Machines.Values.Count(m => m.Kind == WorkplaceKind.Machine)} Maschinen), {t.Tools.Count} Werkzeuge, {t.Articles.Count} Artikel, {t.Reasons.Count} Stillstandsgründe, {orders.Count} Aufträge ({orders.Count(o => o.Status == OrderStatus.Created)} geplant, {orders.Count(o => Active.Contains(o.Status))} aktiv)");
                var duplicates = t.Tools.GroupBy(x => (x.PlantId, x.Number)).Where(g => g.Count() > 1).Select(g => g.Key.Number).ToList();
                if (duplicates.Count > 0)
                {
                    sim.Log.Write(LogArea.Start, $"{t.Name}: doppelte Werkzeugnummern (werden nicht gewählt): {string.Join(", ", duplicates)}");
                }

                if (t.Reasons.FirstOrDefault(r => r.IsUnbookedDefault) is null)
                {
                    sim.Log.Write(LogArea.Start, $"{t.Name}: kein Standardgrund für ungebuchte Stillstände; nachgebucht werden Stillstände ohne Grund");
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
            {
                sim.Log.Write(LogArea.Abweichung, $"{t.Name}: nicht erreichbar oder Fehler: {ex.Message}");
                return;
            }
        }

        if (sim.Targets.Count > 1)
        {
            var a = sim.Primary;
            foreach (var b in sim.Targets.Skip(1))
            {
                var onlyA = a.Machines.Keys.Except(b.Machines.Keys, StringComparer.OrdinalIgnoreCase).ToList();
                var onlyB = b.Machines.Keys.Except(a.Machines.Keys, StringComparer.OrdinalIgnoreCase).ToList();
                if (onlyA.Count + onlyB.Count > 0 || a.Tools.Count != b.Tools.Count || a.Articles.Count != b.Articles.Count)
                {
                    sim.Log.Write(LogArea.Abweichung, $"Stammdaten {a.Name}/{b.Name} verschieden: Maschinen nur in {a.Name}: {string.Join(",", onlyA)}; nur in {b.Name}: {string.Join(",", onlyB)}; Werkzeuge {a.Tools.Count}/{b.Tools.Count}; Artikel {a.Articles.Count}/{b.Articles.Count}");
                }
                else
                {
                    sim.Log.Write(LogArea.Start, $"Stammdaten {a.Name}/{b.Name}: gleiche Anzahl Maschinen, Werkzeuge, Artikel");
                }
            }
        }

        var machines = SelectMachines();
        sim.Log.Write(LogArea.Start, $"{machines.Count} Maschinen würden simuliert");
        foreach (var number in machines)
        {
            var history = await sim.Primary.Api.StopsAsync(number, now.AddDays(-Math.Max(O.Downtime.StatisticDays, O.Reasons.WeightDays)), now, ct);
            _booker.Learn(history, now);
            var p = StopStatistics.Profile(history, now, O.Downtime);
            var status = await sim.Primary.Api.StatusAsync(number, ct);
            var planned = (await sim.Primary.OrdersAsync(number, ct)).Count(o => o.Status == OrderStatus.Created);
            var lastSignal = status?["since"]?.ToString();
            sim.Log.Write(LogArea.Start,
                $"{number}: {(p.FromHistory ? $"{p.Samples} Stillstände in {O.Downtime.StatisticDays} Tagen → {p.StopsPerDay:0.#}/Tag, Median {p.MedianMinutes:0.#} min" : $"zu wenige Stillstände ({p.Samples}) → Standard {p.StopsPerDay}/Tag, {p.MedianMinutes} min")}; " +
                $"mittlere Laufzeit {p.MeanRunSeconds(O.Downtime) / 60:0} min; Auftrag {status?["order"] ?? "–"} ({status?["orderStatus"] ?? "–"}); {planned} geplant; letzter Läuft-Wechsel {lastSignal ?? "nie"}");
        }

        var weights = _booker.Weights.OrderByDescending(w => w.Value).Take(8).Select(w => $"{w.Key} {w.Value:0}");
        sim.Log.Write(LogArea.Start, $"Gründe nach Häufigkeit ({O.Reasons.WeightDays} Tage): {(_booker.Weights.Count == 0 ? "keine Buchungen, Auswahl gleichverteilt" : string.Join(", ", weights))}");
    }
}
