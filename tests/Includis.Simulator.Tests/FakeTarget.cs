using System.Text.Json.Nodes;
using Includis.Core.Domain;

namespace Includis.Simulator.Tests;

/// <summary>Uhr, die der Test vorstellt.</summary>
public sealed class ManualTime(DateTimeOffset start) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = start;

    public override DateTimeOffset GetUtcNow() => Now;

    public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;

    public void Advance(TimeSpan by) => Now += by;
}

/// <summary>
/// Nachbildung eines INCLUDIS-Servers im Speicher, mit eigenen Ids. Bildet die Regeln ab, die der Simulator kennen muss:
/// Statuswechsel, Rüstzustand mit Werkzeug-Sperre, Stillstandszuordnung.
/// </summary>
public sealed class FakeTarget : ITarget
{
    private readonly TimeProvider _time;
    private readonly Lock _gate = new();

    public FakeTarget(string name, TimeProvider time, int machines = 2, int tools = 1)
    {
        Name = name;
        _time = time;
        Plant = Guid.NewGuid();
        for (var i = 1; i <= machines; i++)
        {
            MachineList.Add(new Machine(Guid.NewGuid(), Plant, $"M{i:00}", $"Maschine {i}"));
        }

        MachineList.Add(new Machine(Guid.NewGuid(), Plant, "H01", "Handarbeit") { Kind = WorkplaceKind.Manual });
        for (var i = 1; i <= tools; i++)
        {
            ToolList.Add(new Tool(Guid.NewGuid(), Plant, $"WZ-{i}", $"Werkzeug {i}", 2));
        }

        ArticleList.Add(new Article(Guid.NewGuid(), Plant, "A-1", "Artikel 1", TimeSpan.FromSeconds(20)));
        ArticleList.Add(new Article(Guid.NewGuid(), Plant, "A-2", "Artikel 2", TimeSpan.FromSeconds(40)));
        ReasonList.Add(new DowntimeReason(Guid.NewGuid(), "NG", "nicht gebucht", DowntimeStatus.Unplanned) { IsUnbookedDefault = true });
        ReasonList.Add(new DowntimeReason(Guid.NewGuid(), "RU", "Rüsten", DowntimeStatus.Planned) { IsSetup = true });
        ReasonList.Add(new DowntimeReason(Guid.NewGuid(), "ST", "Störung", DowntimeStatus.Unplanned));
        ReasonList.Add(new DowntimeReason(Guid.NewGuid(), "MA", "Material", DowntimeStatus.Unplanned));
    }

    public string Name { get; }

    public Guid Plant { get; }

    public List<Machine> MachineList { get; } = [];

    public List<Tool> ToolList { get; } = [];

    public List<Article> ArticleList { get; } = [];

    public List<DowntimeReason> ReasonList { get; } = [];

    public List<ProductionOrder> OrderList { get; } = [];

    public Dictionary<string, MachineSetup> Setups { get; } = [];

    public List<MachineSetup> SetupHistory { get; } = [];

    public List<(string Machine, SimSignal Signal)> Signals { get; } = [];

    public Dictionary<string, List<StopDto>> Stops { get; } = [];

    public List<(string Machine, DateTimeOffset Start, Guid Reason)> Assignments { get; } = [];

    public List<(string Number, OrderStatus Status)> Transitions { get; } = [];

    private Task<T> Locked<T>(Func<T> f)
    {
        lock (_gate)
        {
            return Task.FromResult(f());
        }
    }

    public Machine M(string number) => MachineList.Single(m => m.Number == number);

    public ProductionOrder AddOrder(string number, string machine, string article = "A-1", string? tool = "WZ-1", long quantity = 100)
    {
        var order = new ProductionOrder(Guid.NewGuid(), Plant, number, ArticleList.Single(a => a.Number == article).Id, M(machine).Id, quantity, TimeSpan.FromSeconds(20), 2)
        {
            ToolId = tool is null ? null : ToolList.Single(t => t.Number == tool).Id,
            PlannedSetupMinutes = 30,
        };
        OrderList.Add(order);
        return order;
    }

    public Task<IReadOnlyList<Machine>> MachinesAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<Machine>>(MachineList);

    public Task<IReadOnlyList<ProductionOrder>> OrdersAsync(string? machine, OrderStatus? status, CancellationToken ct) =>
        Locked(() => (IReadOnlyList<ProductionOrder>)[.. OrderList.Where(o => machine is null || o.MachineId == M(machine).Id).Where(o => status is null || o.Status == status)]);

    public Task<IReadOnlyList<Tool>> ToolsAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<Tool>>(ToolList);

    public Task<IReadOnlyList<Article>> ArticlesAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<Article>>(ArticleList);

    public Task<IReadOnlyList<DowntimeReason>> ReasonsAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<DowntimeReason>>(ReasonList);

    public Task<IReadOnlyList<StopDto>> StopsAsync(string machine, DateTimeOffset from, DateTimeOffset to, CancellationToken ct) =>
        Locked(() => (IReadOnlyList<StopDto>)[.. Stops.GetValueOrDefault(machine, []).Where(s => s.End > from && s.Start < to)]);

    public Task<MachineSetup?> SetupAsync(string machine, CancellationToken ct) => Locked(() => Setups.GetValueOrDefault(machine));

    public Task<IReadOnlyList<MachineSetup>> SetupsAsync(string machine, DateTimeOffset from, DateTimeOffset to, CancellationToken ct) =>
        Locked(() => (IReadOnlyList<MachineSetup>)[.. SetupHistory.Where(s => s.MachineId == M(machine).Id)]);

    public Task<JsonObject?> StatusAsync(string machine, CancellationToken ct)
    {
        lock (_gate)
        {
            var active = OrderList.FirstOrDefault(o => o.MachineId == M(machine).Id && o.Status is OrderStatus.Setup or OrderStatus.Production);
            var running = Signals.Where(s => s.Machine == machine && s.Signal.Kind == SignalKind.Running).Select(s => s.Signal.Value).LastOrDefault() > 0.5;
            return Task.FromResult<JsonObject?>(new JsonObject { ["order"] = active?.Number, ["orderStatus"] = active?.Status.ToString(), ["running"] = running });
        }
    }

    public Task<JsonObject?> OrderKpiAsync(Guid orderId, CancellationToken ct)
    {
        lock (_gate)
        {
            var order = OrderList.Single(o => o.Id == orderId);
            var machine = MachineList.Single(m => m.Id == order.MachineId).Number;
            var strokes = Signals.Where(s => s.Machine == machine && s.Signal.Kind == SignalKind.Stroke).Sum(s => s.Signal.Value);
            return Task.FromResult<JsonObject?>(new JsonObject { ["quantities"] = new JsonObject { ["produced"] = (long)strokes * order.Multiplier } });
        }
    }

    public Task<bool> SendSignalsAsync(string machine, IReadOnlyList<SimSignal> signals, CancellationToken ct)
    {
        lock (_gate)
        {
            Signals.AddRange(signals.Select(s => (machine, s)));
            return Task.FromResult(true);
        }
    }

    public Task<ActionResult> CreateOrderAsync(ProductionOrder order, CancellationToken ct)
    {
        lock (_gate)
        {
            OrderList.RemoveAll(o => o.Id == order.Id);
            OrderList.Add(order);
            return Task.FromResult(new ActionResult(true, "ok"));
        }
    }

    public Task<ActionResult> TransitionAsync(Guid orderId, OrderStatus status, Guid? reasonId, string? personnelNumber, CancellationToken ct)
    {
        lock (_gate)
        {
            var order = OrderList.Single(o => o.Id == orderId);
            var machine = MachineList.Single(m => m.Id == order.MachineId).Number;
            if (!OrderTransitions.IsAllowed(order.Status, status))
            {
                return Task.FromResult(new ActionResult(false, $"Wechsel von {order.Status} nach {status} ist nicht erlaubt."));
            }

            if (status == OrderStatus.Setup && order.ToolId is { } tool
                && Setups.Any(s => s.Key != machine && s.Value.ToolIds.Contains(tool)))
            {
                return Task.FromResult(new ActionResult(false, "Werkzeug ist schon gerüstet."));
            }

            if (status == OrderStatus.Setup)
            {
                var setup = new MachineSetup(Guid.NewGuid(), order.MachineId, _time.GetUtcNow())
                {
                    ToolIds = order.ToolId is { } t ? [t] : [],
                    Outputs = [new SetupOutput(order.Id, order.ToolId, order.Multiplier)],
                };
                Setups[machine] = setup;
                SetupHistory.Add(setup);
            }

            if (status == OrderStatus.Finished)
            {
                Setups.Remove(machine);
            }

            var index = OrderList.FindIndex(o => o.Id == orderId);
            OrderList[index] = order with { Status = status };
            Transitions.Add((order.Number, status));
            return Task.FromResult(new ActionResult(true, "ok"));
        }
    }

    public Task<ActionResult> AssignStopAsync(string machine, DateTimeOffset start, DateTimeOffset end, Guid reasonId, string? personnelNumber, CancellationToken ct)
    {
        lock (_gate)
        {
            Assignments.Add((machine, start, reasonId));
            var list = Stops[machine];
            var i = list.FindIndex(s => s.Start == start);
            list[i] = list[i] with { Reason = ReasonList.Single(r => r.Id == reasonId) };
            return Task.FromResult(new ActionResult(true, "ok"));
        }
    }

    public Task<JsonArray> ShiftKpisAsync(string machine, DateTimeOffset from, DateTimeOffset to, CancellationToken ct) =>
        Task.FromResult(new JsonArray());
}
