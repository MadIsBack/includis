using Includis.Core.Domain;

namespace Includis.Simulator.Tests;

public class MachineSimTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 14, 6, 0, 0, TimeSpan.Zero);

    private static (MachineSim Machine, SimOptions Options) Producing(double stopsPerDay = 12, double median = 5, double cycle = 30)
    {
        var options = new SimOptions();
        var machine = new MachineSim("M01", new SimRandom(1), options) { Profile = new StopProfile(stopsPerDay, median, 100, true) };
        machine.BeginProduction(T0, new SimOrder("FA-1", null, 1_000_000, cycle, 2), T0.AddDays(30));
        return (machine, options);
    }

    private static void RunFor(MachineSim m, TimeSpan duration, TimeSpan step)
    {
        for (var t = T0; t <= T0 + duration; t += step)
        {
            m.Advance(t);
        }
    }

    [Fact]
    public void Stillstaende_folgen_der_Statistik_und_halten_die_Mindestdauern()
    {
        var (m, _) = Producing(stopsPerDay: 12, median: 5);
        RunFor(m, TimeSpan.FromDays(10), TimeSpan.FromSeconds(1));

        var running = m.Pending.Where(s => s.Kind == SignalKind.Running).ToList();
        var stops = new List<double>();
        var runs = new List<double>();
        for (var i = 1; i < running.Count; i++)
        {
            var d = (running[i].Timestamp - running[i - 1].Timestamp).TotalSeconds;
            (running[i - 1].Value > 0.5 ? runs : stops).Add(d);
            Assert.NotEqual(running[i - 1].Value, running[i].Value);
        }

        // 12 Stillstände/Tag über 10 Tage, plus der Anlauf-Stillstand.
        Assert.InRange(stops.Count, 95, 150);
        Assert.All(stops, d => Assert.InRange(d, 120, 240 * 60));
        Assert.All(runs, d => Assert.True(d >= 120));
        var median = stops.Skip(1).Order().ElementAt(stops.Count / 2);
        Assert.InRange(median / 60, 3.5, 7);
    }

    [Fact]
    public void Takte_streuen_hoechstens_zehn_Prozent_und_zaehlen_nur_im_Lauf()
    {
        var (m, _) = Producing(cycle: 30);
        RunFor(m, TimeSpan.FromHours(12), TimeSpan.FromSeconds(1));

        var cycles = m.Pending.Where(s => s.Kind == SignalKind.CycleTime).Select(s => s.Value).ToList();
        Assert.NotEmpty(cycles);
        Assert.All(cycles, c => Assert.InRange(c, 27, 33));
        Assert.Equal(m.Strokes, (long)m.Pending.Where(s => s.Kind == SignalKind.Stroke).Sum(s => s.Value));

        // Kein Hub, während die Maschine steht.
        var running = false;
        foreach (var s in m.Pending.OrderBy(s => s.Timestamp).ThenBy(s => s.Kind == SignalKind.Running ? 0 : 1))
        {
            if (s.Kind == SignalKind.Running)
            {
                running = s.Value > 0.5;
            }
            else if (s.Kind == SignalKind.Stroke)
            {
                Assert.True(running || m.Pending.Any(r => r.Kind == SignalKind.Running && r.Value == 0 && r.Timestamp == s.Timestamp));
            }
        }
    }

    [Fact]
    public void Anlauf_nach_dem_Start_steht_120_bis_280_Sekunden()
    {
        var (m, _) = Producing();
        Assert.False(m.Running);
        Assert.InRange((m.NextToggle - T0).TotalSeconds, 120, 280);
        Assert.Null(m.Strokes);
    }

    [Fact]
    public void Ende_bei_Sollmenge_frühestens_nach_30_Minuten()
    {
        var options = new SimOptions();
        var m = new MachineSim("M01", new SimRandom(3), options) { Profile = new StopProfile(0.01, 5, 10, true) };
        m.BeginProduction(T0, new SimOrder("FA-1", null, 10, 1, 2), T0.AddDays(3));

        m.Advance(T0.AddMinutes(20));
        Assert.True(m.Strokes * 2 >= 11);
        Assert.False(m.FinishDue(T0.AddMinutes(20)));
        Assert.True(m.FinishDue(T0.AddMinutes(30)));
    }

    [Fact]
    public void Haenger_wird_mit_exakten_Zeitstempeln_nachgezogen()
    {
        var (a, _) = Producing();
        var (b, _) = Producing();
        RunFor(a, TimeSpan.FromHours(2), TimeSpan.FromSeconds(1));
        b.Advance(T0.AddHours(2));

        Assert.Equal(a.Pending.Where(s => s.Kind == SignalKind.Running), b.Pending.Where(s => s.Kind == SignalKind.Running));
        Assert.Equal(a.Strokes, b.Strokes);
    }

    [Fact]
    public void Profil_ohne_Ruesten_und_lange_Stillstaende()
    {
        var now = T0.AddDays(30);
        var setup = new DowntimeReason(Guid.NewGuid(), "RU", "Rüsten", DowntimeStatus.Planned) { IsSetup = true };
        StopDto Stop(double startDays, double minutes, DowntimeReason? r = null) =>
            new(new StopInterval(T0.AddDays(startDays), T0.AddDays(startDays).AddMinutes(minutes)), false, r);
        var stops = new List<StopDto> { Stop(1, 4), Stop(2, 6), Stop(3, 10), Stop(4, 20, setup), Stop(5, 600) };

        var p = StopStatistics.Profile(stops, now, new DowntimeOptions());

        Assert.True(p.FromHistory);
        Assert.Equal(3, p.Samples);
        Assert.Equal(6, p.MedianMinutes);
        Assert.Equal(0.1, p.StopsPerDay, 6);

        var none = StopStatistics.Profile(stops.Take(2), now, new DowntimeOptions());
        Assert.False(none.FromHistory);
        Assert.Equal(12, none.StopsPerDay);
        Assert.Equal(8, none.MedianMinutes);
    }

    [Fact]
    public void Mittlere_Laufzeit_wie_im_Beispiel()
    {
        // Median 5 min, 12 Stillstände/Tag → mittlere Stillstandsdauer ca. 6,9 min, mittlere Laufzeit ca. 113 min.
        var p = new StopProfile(12, 5, 50, true);
        Assert.Equal(6.9, p.MeanStopSeconds(0.8) / 60, 1);
        Assert.Equal(113, p.MeanRunSeconds(new DowntimeOptions()) / 60, 0);
    }
}

public class EngineTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 14, 6, 0, 0, TimeSpan.Zero);

    private static (SimEngine Engine, FakeTarget A, FakeTarget B, ManualTime Time) Create(Action<SimOptions>? configure = null, int machines = 2, int tools = 1)
    {
        var time = new ManualTime(T0);
        var a = new FakeTarget("A", time, machines, tools);
        var b = new FakeTarget("B", time, machines, tools);
        var options = new SimOptions { LogDirectory = null!, StateFile = null!, SummaryMinutes = 100_000 };
        options.Reasons.Enabled = false;
        configure?.Invoke(options);
        var log = new SimLog(null, null, time);
        return (new SimEngine(new SimContext(options, [a, b], log, time)), a, b, time);
    }

    private static async Task Run(SimEngine engine, ManualTime time, TimeSpan duration)
    {
        var end = time.Now + duration;
        while (time.Now < end)
        {
            await engine.StepAsync(CancellationToken.None);
            await engine.WhenIdleAsync();
            time.Advance(TimeSpan.FromSeconds(1));
        }
    }

    [Fact]
    public async Task Auftrag_wird_gleich_in_beiden_Zielen_geruestet_gestartet_und_beendet()
    {
        var (engine, a, b, time) = Create(o =>
        {
            o.Orders.MinDays = 0.05;
            o.Orders.MaxDays = 0.05;
        }, machines: 1);
        a.AddOrder("FA-1", "M01");
        b.AddOrder("FA-1", "M01");

        await engine.InitializeAsync(CancellationToken.None);
        Assert.DoesNotContain("H01", engine.Context.Machines.Keys);
        await Run(engine, time, TimeSpan.FromHours(2.7));

        Assert.Equal(a.Transitions.Take(3), b.Transitions.Take(3));
        Assert.Equal([("FA-1", OrderStatus.Setup), ("FA-1", OrderStatus.Production), ("FA-1", OrderStatus.Finished)], a.Transitions.Take(3));

        // Danach SIM-Auftrag mit derselben Nummer in beiden Zielen.
        var sims = a.OrderList.Where(o => o.Number.StartsWith("SIM", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(sims);
        Assert.All(sims, sim => Assert.Contains(b.OrderList, o => o.Number == sim.Number && o.Id == sim.Id && o.Status == sim.Status));
        Assert.Equal(0, engine.Context.Log.Deviations);

        // Signale identisch, mit denselben Zeitstempeln.
        Assert.NotEmpty(a.Signals);
        Assert.Equal(a.Signals, b.Signals);
    }

    [Fact]
    public async Task Werkzeug_ist_nur_auf_einer_Maschine()
    {
        var (engine, a, b, time) = Create(machines: 2, tools: 1);
        foreach (var t in new[] { a, b })
        {
            t.AddOrder("FA-1", "M01");
            t.AddOrder("FA-2", "M02");
        }

        await engine.InitializeAsync(CancellationToken.None);
        await Run(engine, time, TimeSpan.FromMinutes(5));

        Assert.Single(a.Setups);
        Assert.Contains(a.Transitions, t => t.Status == OrderStatus.Setup);
        Assert.Equal(1, a.Transitions.Count(t => t.Status == OrderStatus.Setup));
        Assert.Equal(0, engine.Context.Log.Deviations);
    }

    [Fact]
    public async Task Nur_protokollieren_schreibt_nichts()
    {
        var (engine, a, b, time) = Create(o => o.DryRun = true, machines: 1);
        a.AddOrder("FA-1", "M01");
        b.AddOrder("FA-1", "M01");

        await engine.InitializeAsync(CancellationToken.None);
        await Run(engine, time, TimeSpan.FromMinutes(90));

        Assert.Empty(a.Signals);
        Assert.Empty(a.Transitions);
        Assert.Empty(b.Transitions);
        Assert.Contains(engine.Context.Log.Entries, e => e.Area == LogArea.Signal);
        Assert.Contains(engine.Context.Log.Entries, e => e.Area == LogArea.Auftrag && e.Text.Contains("Starten FA-1", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SIM_Auftrag_wechselt_den_Artikel_und_uebernimmt_dessen_Werte()
    {
        var (engine, a, b, time) = Create(machines: 1);
        foreach (var t in new[] { a, b })
        {
            var first = t.AddOrder("FA-1", "M01", "A-1") with { Status = OrderStatus.Finished };
            var second = t.AddOrder("FA-2", "M01", "A-2", quantity: 777) with { Status = OrderStatus.Finished, TargetCycle = TimeSpan.FromSeconds(40) };
            t.OrderList.Clear();
            t.OrderList.AddRange([first, second]);
            t.SetupHistory.Add(new MachineSetup(Guid.NewGuid(), t.M("M01").Id, T0.AddDays(-2)) { Outputs = [new SetupOutput(second.Id, null, 2)] });
            t.SetupHistory.Add(new MachineSetup(Guid.NewGuid(), t.M("M01").Id, T0.AddDays(-1)) { Outputs = [new SetupOutput(first.Id, null, 2)] });
        }

        await engine.InitializeAsync(CancellationToken.None);
        var created = await engine.Planner.CreateSimOrderAsync("M01", [], CancellationToken.None);

        Assert.NotNull(created);
        Assert.Equal(a.ArticleList.Single(x => x.Number == "A-2").Id, created.ArticleId);
        Assert.Equal(777, created.TargetQuantity);
        Assert.Equal(TimeSpan.FromSeconds(40), created.TargetCycle);
        var inB = b.OrderList.Single(o => o.Number == created.Number);
        Assert.Equal(b.ArticleList.Single(x => x.Number == "A-2").Id, inB.ArticleId);
        Assert.Equal(b.M("M01").Id, inB.MachineId);
    }

    [Fact]
    public async Task Grund_wird_in_beiden_Zielen_oder_in_keinem_gebucht()
    {
        var (engine, a, b, time) = Create(machines: 1);
        var stop = new StopDto(new StopInterval(T0.AddHours(-3), T0.AddHours(-3).AddMinutes(9)), false, null);
        a.Stops["M01"] = [stop];
        b.Stops["M01"] = [stop with { Interval = new StopInterval(stop.Start.AddSeconds(40), stop.End.AddSeconds(30)) }];
        a.Stops["M02"] = [];

        await engine.InitializeAsync(CancellationToken.None);
        await engine.Booker.BookAsync("M01", CancellationToken.None);

        Assert.Single(a.Assignments);
        Assert.Single(b.Assignments);
        Assert.Equal(b.Stops["M01"][0].Start, b.Assignments[0].Start);
        var code = a.ReasonList.Single(r => r.Id == a.Assignments[0].Reason).Code;
        Assert.Contains(code, new[] { "ST", "MA" });
        Assert.Equal(code, b.ReasonList.Single(r => r.Id == b.Assignments[0].Reason).Code);

        // Fehlt die Zeile in B, wird nirgends gebucht.
        a.Stops["M01"].Add(new StopDto(new StopInterval(T0.AddHours(-2), T0.AddHours(-2).AddMinutes(5)), false, null));
        a.Stops["M01"][0] = a.Stops["M01"][0] with { Reason = a.ReasonList[2] };
        await engine.Booker.BookAsync("M01", CancellationToken.None);
        Assert.Single(a.Assignments);
        Assert.Equal(1, engine.Context.Log.Deviations);
    }

    [Fact]
    public async Task Gruende_Ruesten_und_Standardgrund_werden_nie_gewaehlt()
    {
        var (engine, a, _, _) = Create();
        await engine.Context.Primary.LoadMasterDataAsync(CancellationToken.None);
        var picks = Enumerable.Range(0, 200).Select(_ => engine.Booker.PickReason(a.M("M01"))!.Code).ToHashSet();

        Assert.Equal(new HashSet<string> { "ST", "MA" }, picks);
    }
}

public class ComparerTests
{
    [Fact]
    public void Flatten_loest_verschachtelte_Werte_auf()
    {
        var node = System.Text.Json.Nodes.JsonNode.Parse("""{"a":{"b":1,"c":[true,"x"]},"d":null}""");
        var flat = Comparer.Flatten(node);

        Assert.Equal("1", flat["a.b"]);
        Assert.Equal("true", flat["a.c[0]"]);
        Assert.Equal("x", flat["a.c[1]"]);
        Assert.Null(flat["d"]);
    }

    [Fact]
    public void Doppelte_Schluessel_werden_durchnummeriert()
    {
        var rows = Comparer.Numbered([("x", []), ("x", []), ("y", [])]);
        Assert.Equal(["x", "x #2", "y"], rows.Keys);
    }
}
