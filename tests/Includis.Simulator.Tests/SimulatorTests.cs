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
        Assert.All(stops, d => Assert.InRange(d, 20, 240 * 60));
        Assert.All(runs, d => Assert.True(d >= 60));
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

    private static (SimEngine Engine, FakeTarget Server, ManualTime Time) Create(Action<SimOptions>? configure = null, int machines = 2, int tools = 1)
    {
        var time = new ManualTime(T0);
        var server = new FakeTarget(time, machines, tools);
        var options = new SimOptions { LogDirectory = null!, StateFile = null!, SummaryMinutes = 100_000, ProcessData = false };
        options.Reasons.Enabled = false;
        configure?.Invoke(options);
        var log = new SimLog(null, null, time);
        return (new SimEngine(new SimContext(options, server, log, time)), server, time);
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
    public async Task Auftrag_wird_geruestet_gestartet_beendet_danach_folgt_ein_SIM_Auftrag()
    {
        var (engine, server, time) = Create(o =>
        {
            o.Orders.MinDays = 0.05;
            o.Orders.MaxDays = 0.05;
        }, machines: 1);
        server.AddOrder("FA-1", "M01");

        await engine.InitializeAsync(CancellationToken.None);
        Assert.DoesNotContain("H01", engine.Context.Machines.Keys);
        await Run(engine, time, TimeSpan.FromHours(2.7));

        Assert.Equal([("FA-1", OrderStatus.Setup), ("FA-1", OrderStatus.Production), ("FA-1", OrderStatus.Finished)], server.Transitions.Take(3));
        var sims = server.OrderList.Where(o => o.Number.StartsWith("SIM", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(sims);
        Assert.Contains(server.Transitions, t => t.Number == sims[0].Number && t.Status == OrderStatus.Production);
        Assert.Equal(0, engine.Context.Log.Warnings);

        // Hübe nur zwischen Start und Ende eines Auftrags, Zeitstempel aufsteigend je Maschine.
        var strokes = server.Signals.Where(s => s.Signal.Kind == SignalKind.Stroke).ToList();
        Assert.NotEmpty(strokes);
        Assert.Equal(strokes.Select(s => s.Signal.Timestamp).Order(), strokes.Select(s => s.Signal.Timestamp));
    }

    [Fact]
    public async Task Werkzeug_ist_nur_auf_einer_Maschine()
    {
        var (engine, server, time) = Create(machines: 2, tools: 1);
        server.AddOrder("FA-1", "M01");
        server.AddOrder("FA-2", "M02");

        await engine.InitializeAsync(CancellationToken.None);
        await Run(engine, time, TimeSpan.FromMinutes(5));

        Assert.Single(server.Setups);
        Assert.Equal(1, server.Transitions.Count(t => t.Status == OrderStatus.Setup));
        Assert.Equal(0, engine.Context.Log.Warnings);
    }

    [Fact]
    public async Task Nur_protokollieren_schreibt_nichts()
    {
        var (engine, server, time) = Create(o => o.DryRun = true, machines: 1);
        server.AddOrder("FA-1", "M01");

        await engine.InitializeAsync(CancellationToken.None);
        await Run(engine, time, TimeSpan.FromMinutes(90));

        Assert.Empty(server.Signals);
        Assert.Empty(server.Transitions);
        Assert.Contains(engine.Context.Log.Entries, e => e.Area == LogArea.Signal);
        Assert.Contains(engine.Context.Log.Entries, e => e.Area == LogArea.Auftrag && e.Text.Contains("Starten FA-1", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SIM_Auftrag_wechselt_den_Artikel_und_uebernimmt_dessen_Werte()
    {
        var (engine, server, _) = Create(machines: 1);
        var first = server.AddOrder("FA-1", "M01", "A-1") with { Status = OrderStatus.Finished };
        var second = server.AddOrder("FA-2", "M01", "A-2", quantity: 777) with { Status = OrderStatus.Finished, TargetCycle = TimeSpan.FromSeconds(40) };
        server.OrderList.Clear();
        server.OrderList.AddRange([first, second]);
        server.SetupHistory.Add(new MachineSetup(Guid.NewGuid(), server.M("M01").Id, T0.AddDays(-2)) { Outputs = [new SetupOutput(second.Id, null, 2)] });
        server.SetupHistory.Add(new MachineSetup(Guid.NewGuid(), server.M("M01").Id, T0.AddDays(-1)) { Outputs = [new SetupOutput(first.Id, null, 2)] });

        await engine.InitializeAsync(CancellationToken.None);
        var created = await engine.Planner.CreateSimOrderAsync("M01", [], CancellationToken.None);

        Assert.NotNull(created);
        Assert.Equal(server.ArticleList.Single(x => x.Number == "A-2").Id, created.ArticleId);
        Assert.Equal(777, created.TargetQuantity);
        Assert.Equal(TimeSpan.FromSeconds(40), created.TargetCycle);
        Assert.Contains(server.OrderList, o => o.Number == created.Number && o.MachineId == server.M("M01").Id);
    }

    [Fact]
    public async Task Grund_wird_fuer_einen_ungebuchten_Stillstand_nachgebucht()
    {
        var (engine, server, _) = Create(machines: 1);
        var booked = new StopDto(new StopInterval(T0.AddHours(-4), T0.AddHours(-4).AddMinutes(5)), false, server.ReasonList[2]);
        var open = new StopDto(new StopInterval(T0.AddHours(-3), T0.AddHours(-3).AddMinutes(9)), false, null);
        var shortStop = new StopDto(new StopInterval(T0.AddHours(-2), T0.AddHours(-2).AddSeconds(30)), true, null);
        server.Stops["M01"] = [booked, open, shortStop];

        await engine.InitializeAsync(CancellationToken.None);
        await engine.Booker.BookAsync("M01", CancellationToken.None);

        var assignment = Assert.Single(server.Assignments);
        Assert.Equal(open.Start, assignment.Start);
        Assert.Contains(server.ReasonList.Single(r => r.Id == assignment.Reason).Code, new[] { "ST", "MA" });
    }

    [Fact]
    public async Task Gruende_Ruesten_und_Standardgrund_werden_nie_gewaehlt()
    {
        var (engine, server, _) = Create();
        await engine.Context.Server.LoadMasterDataAsync(CancellationToken.None);
        var picks = Enumerable.Range(0, 200).Select(_ => engine.Booker.PickReason(server.M("M01"))!.Code).ToHashSet();

        Assert.Equal(new HashSet<string> { "ST", "MA" }, picks);
    }
}
