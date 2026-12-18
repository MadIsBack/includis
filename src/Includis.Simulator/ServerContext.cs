using Includis.Core.Domain;

namespace Includis.Simulator;

/// <summary>Der Server mit zwischengespeicherten Stammdaten, Aufträgen und Rüstzuständen.</summary>
public sealed class ServerContext(ITarget api, TimeProvider time)
{
    private readonly Dictionary<string, (DateTimeOffset Loaded, List<ProductionOrder> Orders)> _orders = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (DateTimeOffset Loaded, MachineSetup? Setup)> _setups = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _lock = new();

    public ITarget Api { get; } = api;

    public Dictionary<string, Machine> Machines { get; private set; } = new(StringComparer.OrdinalIgnoreCase);

    public List<Tool> Tools { get; private set; } = [];

    public Dictionary<Guid, Article> Articles { get; private set; } = [];

    public List<DowntimeReason> Reasons { get; private set; } = [];

    /// <summary>Signale, die noch nicht gesendet werden konnten (je Maschine, in Reihenfolge).</summary>
    public Dictionary<string, List<SimSignal>> Queue { get; } = new(StringComparer.OrdinalIgnoreCase);

    public bool Reachable { get; set; } = true;

    /// <summary>Schreibende Aktion am Server mit Zeitlimit; im Modus „nur protokollieren“ wird nichts gesendet.</summary>
    public async Task<ActionResult> RunAsync(SimContext sim, Func<Task<ActionResult>> action)
    {
        if (sim.Options.DryRun)
        {
            return new ActionResult(true, "nur protokolliert");
        }

        var timeout = TimeSpan.FromSeconds(sim.Options.Orders.ActionTimeoutSeconds);
        try
        {
            return await action().WaitAsync(timeout);
        }
        catch (TimeoutException)
        {
            return new ActionResult(false, $"Zeitlimit {timeout.TotalSeconds:0} s");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException or System.Text.Json.JsonException)
        {
            return new ActionResult(false, ex.Message);
        }
    }

    public async Task LoadMasterDataAsync(CancellationToken ct)
    {
        Machines = (await Api.MachinesAsync(ct)).ToDictionary(m => m.Number, StringComparer.OrdinalIgnoreCase);
        await LoadToolsAsync(ct);
        Articles = (await Api.ArticlesAsync(ct)).ToDictionary(a => a.Id);
        Reasons = [.. await Api.ReasonsAsync(ct)];
    }

    public async Task LoadToolsAsync(CancellationToken ct) => Tools = [.. await Api.ToolsAsync(ct)];

    public Tool? ToolById(Guid? id) => id is null ? null : Tools.FirstOrDefault(t => t.Id == id);

    public Tool? ToolByNumber(Guid plantId, string number) => Tools.FirstOrDefault(t => t.PlantId == plantId && t.Number == number);

    public Article? ArticleByNumber(Guid plantId, string number) => Articles.Values.FirstOrDefault(a => a.PlantId == plantId && a.Number == number);

    public DowntimeReason? ReasonByCode(string code) => Reasons.FirstOrDefault(r => string.Equals(r.Code, code, StringComparison.OrdinalIgnoreCase));

    /// <summary>Aufträge einer Maschine (zwischengespeichert, höchstens <paramref name="maxAgeSeconds"/> alt).</summary>
    public async Task<List<ProductionOrder>> OrdersAsync(string machine, CancellationToken ct, double maxAgeSeconds = 60)
    {
        var now = time.GetUtcNow();
        lock (_lock)
        {
            if (_orders.TryGetValue(machine, out var cached) && (now - cached.Loaded).TotalSeconds < maxAgeSeconds)
            {
                return cached.Orders;
            }
        }

        var list = (await Api.OrdersAsync(machine, null, ct)).ToList();
        lock (_lock)
        {
            _orders[machine] = (now, list);
        }

        return list;
    }

    public void InvalidateOrders(string machine)
    {
        lock (_lock)
        {
            _orders.Remove(machine);
        }
    }

    public async Task<ProductionOrder?> FindOrderAsync(string machine, string number, string? operation, CancellationToken ct, bool fresh = false)
    {
        var list = await OrdersAsync(machine, ct, fresh ? 0 : 60);
        var hit = list.FirstOrDefault(o => o.Number == number && o.Operation == operation);
        if (hit is null && !fresh)
        {
            list = await OrdersAsync(machine, ct, 0);
            hit = list.FirstOrDefault(o => o.Number == number && o.Operation == operation);
        }

        return hit;
    }

    /// <summary>Aktueller Rüstzustand einer Maschine (zwischengespeichert, höchstens 30 s alt).</summary>
    public async Task<MachineSetup?> SetupAsync(string machine, CancellationToken ct, double maxAgeSeconds = 30)
    {
        var now = time.GetUtcNow();
        lock (_lock)
        {
            if (_setups.TryGetValue(machine, out var cached) && (now - cached.Loaded).TotalSeconds < maxAgeSeconds)
            {
                return cached.Setup;
            }
        }

        var setup = await Api.SetupAsync(machine, ct);
        lock (_lock)
        {
            _setups[machine] = (now, setup);
        }

        return setup;
    }

    public void InvalidateSetup(string machine)
    {
        lock (_lock)
        {
            _setups.Remove(machine);
        }
    }

    /// <summary>Werkzeugnummern, die gerade auf einer Maschine montiert sind (Maschinennummer → Werkzeugnummern).</summary>
    public async Task<Dictionary<string, HashSet<string>>> MountedToolsAsync(CancellationToken ct)
    {
        var result = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var machine in Machines.Values.Where(m => m.Kind == WorkplaceKind.Machine))
        {
            var setup = await SetupAsync(machine.Number, ct);
            if (setup is null || setup.ValidTo is not null)
            {
                continue;
            }

            foreach (var tool in setup.ToolIds.Select(id => ToolById(id)).OfType<Tool>())
            {
                if (!result.TryGetValue(tool.Number, out var on))
                {
                    result[tool.Number] = on = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                }

                on.Add(machine.Number);
            }
        }

        return result;
    }
}
