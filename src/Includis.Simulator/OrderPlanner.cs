using System.Globalization;
using Includis.Core.Domain;

namespace Includis.Simulator;

/// <summary>
/// Wählt den nächsten Auftrag einer Maschine oder legt einen SIM-Auftrag an, damit die Simulation tagelang laufen kann,
/// ohne dass die Planung leerläuft. Regel: ein Werkzeug ist nur auf einer Maschine gleichzeitig.
/// </summary>
public sealed class OrderPlanner(SimContext sim)
{
    private SimOptions O => sim.Options;

    /// <summary>
    /// Geplante Aufträge der Maschine, die in allen Zielen existieren, nicht zu einem Fertigungsverbund gehören und deren
    /// Werkzeuge frei sind. Gibt es keinen, wird ein SIM-Auftrag angelegt.
    /// </summary>
    public async Task<ProductionOrder?> NextOrderAsync(string machine, CancellationToken ct)
    {
        var busy = await BusyToolsAsync(machine, ct);
        var candidates = new List<ProductionOrder>();
        foreach (var order in (await sim.Primary.OrdersAsync(machine, ct, 0)).Where(o => o.Status == OrderStatus.Created))
        {
            if (!string.IsNullOrWhiteSpace(order.RunGroup) || sim.SkippedOrders.ContainsKey(Key(machine, order)))
            {
                continue;
            }

            if (!await ExistsEverywhereAsync(machine, order, ct))
            {
                continue;
            }

            var tools = ToolNumbers(order);
            if (tools.Any(busy.Contains))
            {
                if (IsSim(order) && await ReplaceToolAsync(machine, order, busy, ct) is { } fixedOrder)
                {
                    candidates.Add(fixedOrder);
                }

                continue;
            }

            candidates.Add(order);
        }

        if (candidates.Count > 0)
        {
            return O.Orders.PickRandom
                ? candidates[sim.Random.Index(candidates.Count)]
                : candidates.OrderBy(o => o.Sequence ?? int.MaxValue).ThenBy(o => o.Number, StringComparer.Ordinal).First();
        }

        return O.Orders.CreateOrders ? await CreateSimOrderAsync(machine, busy, ct) : null;
    }

    public static string Key(string machine, ProductionOrder order) => $"{machine}|{order.Number}|{order.Operation}";

    /// <summary>Werkzeugnummern, die auf einer anderen Maschine stecken (in irgendeinem Ziel oder in der Simulation).</summary>
    public async Task<HashSet<string>> BusyToolsAsync(string machine, CancellationToken ct)
    {
        var busy = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var target in sim.Targets)
        {
            foreach (var (tool, machines) in await target.MountedToolsAsync(ct))
            {
                if (machines.Any(m => !string.Equals(m, machine, StringComparison.OrdinalIgnoreCase)))
                {
                    busy.Add(tool);
                }
            }
        }

        foreach (var (other, tools) in sim.SimTools)
        {
            if (!string.Equals(other, machine, StringComparison.OrdinalIgnoreCase))
            {
                busy.UnionWith(tools);
            }
        }

        return busy;
    }

    public IReadOnlyList<string> ToolNumbers(ProductionOrder order) =>
        [.. order.AllToolIds.Select(id => sim.Primary.ToolById(id)?.Number).OfType<string>()];

    private bool IsSim(ProductionOrder order) => order.Number.StartsWith(O.Orders.Prefix, StringComparison.OrdinalIgnoreCase);

    private async Task<bool> ExistsEverywhereAsync(string machine, ProductionOrder order, CancellationToken ct)
    {
        foreach (var target in sim.Targets.Skip(1))
        {
            if (await target.FindOrderAsync(machine, order.Number, order.Operation, ct) is null)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Neuer Auftrag nach dem Vorbild des letzten Auftrags der Maschine, mit einem anderen Artikel, der hier schon gelaufen ist.
    /// Sollmenge, Solltakt, Kavitäten, Werkzeug und Rüstzeit kommen vom letzten Auftrag mit diesem Artikel.
    /// </summary>
    public async Task<ProductionOrder?> CreateSimOrderAsync(string machine, HashSet<string> busy, CancellationToken ct)
    {
        var primary = sim.Primary;
        if (!primary.Machines.TryGetValue(machine, out var m))
        {
            return null;
        }

        var now = sim.Now;
        var own = await primary.OrdersAsync(machine, ct);
        var byId = own.ToDictionary(o => o.Id);

        // Verlauf aus den Rüstzuständen: welche Aufträge in welcher Reihenfolge hier liefen.
        var setups = await primary.Api.SetupsAsync(machine, now.AddDays(-O.Orders.HistoryDays), now, ct);
        var history = setups.OrderBy(s => s.ValidFrom)
            .SelectMany(s => s.Outputs.Select(x => x.OrderId))
            .Select(id => byId.GetValueOrDefault(id))
            .OfType<ProductionOrder>()
            .ToList();
        var finished = own.Where(o => o.Status == OrderStatus.Finished).OrderBy(o => o.Number, StringComparer.Ordinal).ToList();
        var ran = history.Concat(finished).ToList();

        var template = history.LastOrDefault() ?? own.OrderBy(o => o.Number, StringComparer.Ordinal).LastOrDefault();
        var articles = ran.Select(o => o.ArticleId).Distinct().Where(primary.Articles.ContainsKey).ToList();
        if (template is null || articles.Count == 0)
        {
            // Maschine ohne Vergangenheit: irgendein Auftrag des Werks als Gerüst.
            var any = (await primary.Api.OrdersAsync(null, null, ct)).Where(o => o.PlantId == m.PlantId && primary.Articles.ContainsKey(o.ArticleId)).ToList();
            template ??= any.LastOrDefault();
            if (articles.Count == 0 && template is not null)
            {
                articles = [template.ArticleId];
                ran = [template];
            }
        }

        if (template is null)
        {
            sim.Log.Write(LogArea.Auftrag, $"{machine}: kein Auftrag als Vorlage gefunden, es wird kein SIM-Auftrag angelegt");
            return null;
        }

        var articleId = template.ArticleId;
        if (O.Orders.ChangeArticle && articles.Count > 0)
        {
            var others = articles.Where(a => a != template.ArticleId).ToList();
            var pool = others.Count > 0 ? others : articles;
            articleId = pool[sim.Random.Index(pool.Count)];
        }

        var source = ran.LastOrDefault(o => o.ArticleId == articleId) ?? template;
        var article = primary.Articles[articleId];

        // Werkzeug: das der Vorlage, sonst ein freies, das den Artikel kann (bevorzugt eines, das ihn schon hatte).
        var tool = primary.ToolById(source.ToolId);
        var multiplier = source.Multiplier;
        if (tool is not null && busy.Contains(tool.Number))
        {
            var previous = ran.Where(o => o.ArticleId == articleId).Select(o => o.ToolId).OfType<Guid>().ToHashSet();
            tool = FreeTools(m.PlantId, articleId, busy).OrderByDescending(t => previous.Contains(t.Id)).FirstOrDefault();
            if (tool is null)
            {
                sim.Log.Write(LogArea.Auftrag, $"{machine}: kein freies Werkzeug für Artikel {article.Number}, es wird kein SIM-Auftrag angelegt");
                return null;
            }

            multiplier = Math.Max(1, tool.ActiveFor(articleId));
            sim.Log.Write(LogArea.Auftrag, $"{machine}: Werkzeug der Vorlage belegt, nehme freies Werkzeug {tool.Number}");
        }

        var number = $"{O.Orders.Prefix}{sim.Time.GetLocalNow().ToString("yyMMddHHmm", CultureInfo.InvariantCulture)}-{machine}";
        for (var i = 2; await NumberTakenAsync(machine, number, ct); i++)
        {
            number = $"{O.Orders.Prefix}{sim.Time.GetLocalNow().ToString("yyMMddHHmm", CultureInfo.InvariantCulture)}-{machine}-{i}";
        }

        var id = Guid.NewGuid();
        var model = new ProductionOrder(id, m.PlantId, number, articleId, m.Id, Math.Max(1, source.TargetQuantity), source.TargetCycle, Math.Max(1, multiplier))
        {
            ToolId = tool?.Id,
            Status = OrderStatus.Created,
            Source = OrderSource.Manual,
            PlannedSetupMinutes = source.PlannedSetupMinutes > 0 ? source.PlannedSetupMinutes : template.PlannedSetupMinutes,
        };

        var results = await sim.Targets.ForAllAsync(sim, async t =>
        {
            var mapped = Map(t, model, machine, article, tool);
            return mapped is null ? new ActionResult(false, "Stammdaten fehlen (Maschine, Artikel oder Werkzeug)") : await t.Api.CreateOrderAsync(mapped, ct);
        });
        sim.Log.Write(LogArea.Auftrag, $"{machine}: SIM-Auftrag {number} angelegt, Artikel {article.Number}, Soll {model.TargetQuantity}, Takt {model.TargetCycle.TotalSeconds:0.##} s, Werkzeug {tool?.Number ?? "-"}: {Targets.Describe(sim, results)}");
        Targets.CheckSame(sim, $"{machine}: Anlegen {number}", results);
        foreach (var t in sim.Targets)
        {
            t.InvalidateOrders(machine);
        }

        if (!results[0].Ok)
        {
            return null;
        }

        Interlocked.Increment(ref sim.Created);
        return model;
    }

    /// <summary>Werkzeuge, die frei sind, eine eindeutige Nummer haben, in allen Zielen existieren und den Artikel können.</summary>
    public IEnumerable<Tool> FreeTools(Guid plantId, Guid articleId, HashSet<string> busy)
    {
        var primary = sim.Primary;
        var duplicates = primary.Tools.GroupBy(t => (t.PlantId, t.Number)).Where(g => g.Count() > 1).Select(g => g.Key.Number).ToHashSet();
        return primary.Tools
            .Where(t => t.PlantId == plantId && !duplicates.Contains(t.Number) && !busy.Contains(t.Number))
            .Where(t => t.MaxFor(articleId) > 0)
            .Where(t => sim.Targets.Skip(1).All(x => x.Tools.Count(y => y.Number == t.Number) == 1))
            .OrderBy(t => t.Number, StringComparer.Ordinal);
    }

    /// <summary>SIM-Auftrag, dessen Werkzeug gerade woanders steckt, bekommt vor dem Rüsten ein freies Werkzeug.</summary>
    private async Task<ProductionOrder?> ReplaceToolAsync(string machine, ProductionOrder order, HashSet<string> busy, CancellationToken ct)
    {
        var tool = FreeTools(order.PlantId, order.ArticleId, busy).FirstOrDefault();
        var article = sim.Primary.Articles.GetValueOrDefault(order.ArticleId);
        if (tool is null || article is null)
        {
            return null;
        }

        var updated = order with { ToolId = tool.Id, ExtraToolIds = [], Multiplier = Math.Max(1, tool.ActiveFor(order.ArticleId)) };
        var results = await sim.Targets.ForAllAsync(sim, async t =>
        {
            var existing = await t.FindOrderAsync(machine, order.Number, order.Operation, ct);
            var mapped = existing is null ? null : Map(t, updated, machine, article, tool);
            return mapped is null ? new ActionResult(false, "Auftrag oder Stammdaten fehlen") : await t.Api.CreateOrderAsync(mapped with { Id = existing!.Id }, ct);
        });
        sim.Log.Write(LogArea.Auftrag, $"{machine}: {order.Number} Werkzeug nachgetragen: {tool.Number}: {Targets.Describe(sim, results)}");
        foreach (var t in sim.Targets)
        {
            t.InvalidateOrders(machine);
        }

        return results[0].Ok ? updated : null;
    }

    private async Task<bool> NumberTakenAsync(string machine, string number, CancellationToken ct)
    {
        foreach (var t in sim.Targets)
        {
            if ((await t.OrdersAsync(machine, ct, 0)).Any(o => o.Number == number))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Auftrag mit den Ids des Ziels (Zuordnung über Nummern).</summary>
    private static ProductionOrder? Map(TargetContext t, ProductionOrder model, string machine, Article article, Tool? tool)
    {
        if (!t.Machines.TryGetValue(machine, out var m) || t.ArticleByNumber(m.PlantId, article.Number) is not { } a)
        {
            return null;
        }

        Guid? toolId = null;
        if (tool is not null)
        {
            if (t.ToolByNumber(m.PlantId, tool.Number) is not { } tt)
            {
                return null;
            }

            toolId = tt.Id;
        }

        return model with { PlantId = m.PlantId, MachineId = m.Id, ArticleId = a.Id, ToolId = toolId, ExtraToolIds = [] };
    }
}

/// <summary>Aktionen auf allen Zielen gleichzeitig; im Modus „nur protokollieren“ wird nichts gesendet.</summary>
public static class Targets
{
    public static async Task<IReadOnlyList<ActionResult>> ForAllAsync(this IReadOnlyList<TargetContext> targets, SimContext sim, Func<TargetContext, Task<ActionResult>> action)
    {
        if (sim.Options.DryRun)
        {
            return [.. targets.Select(_ => new ActionResult(true, "nur protokolliert"))];
        }

        var timeout = TimeSpan.FromSeconds(sim.Options.Orders.ActionTimeoutSeconds);
        var tasks = targets.Select(async t =>
        {
            try
            {
                return await action(t).WaitAsync(timeout);
            }
            catch (TimeoutException)
            {
                return new ActionResult(false, $"Zeitlimit {timeout.TotalSeconds:0} s");
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException or System.Text.Json.JsonException)
            {
                return new ActionResult(false, ex.Message);
            }
        });
        return await Task.WhenAll(tasks);
    }

    public static string Describe(SimContext sim, IReadOnlyList<ActionResult> results) =>
        string.Join(", ", results.Select((r, i) => $"{sim.Targets[i].Name} {(r.Ok ? "ok" : "Fehler")}{(r.StatusAfter is { } s ? $" ({s})" : string.Empty)}{(r.Ok ? string.Empty : $" „{r.Message}“")}"));

    /// <summary>Unterschiedliche Ergebnisse in den Zielen → Abweichung im Log.</summary>
    public static void CheckSame(SimContext sim, string what, IReadOnlyList<ActionResult> results)
    {
        if (results.Count > 1 && results.Any(r => r.Ok != results[0].Ok || r.StatusAfter != results[0].StatusAfter))
        {
            sim.Log.Write(LogArea.Abweichung, $"{what}: {Describe(sim, results)}");
        }
    }
}
