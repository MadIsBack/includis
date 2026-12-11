using Includis.Core.Domain;
using Includis.Core.Time;

namespace Includis.Application;

/// <summary>Zeitabschnitt mit gleichen Kavitäten für einen Auftrag: Teile je Hub und Anteil an allen Teilen je Hub.</summary>
public sealed record CavityPiece(TimeInterval Interval, int Cavities, int TotalCavities, Guid? SetupId);

/// <summary>
/// Rüstzustände der Maschinen: welche Werkzeuge montiert sind und was je Hub für welchen Auftrag herausfällt.
/// Jede Änderung beendet den laufenden Zustand und beginnt einen neuen, damit Mengen und Werkzeughübe für jeden
/// Zeitpunkt nachvollziehbar bleiben.
/// </summary>
public sealed class SetupService(IncludisData data, TimeProvider time)
{
    /// <summary>Laufender Rüstzustand einer Maschine.</summary>
    public MachineSetup? Current(Guid machineId) =>
        data.Setups.Where(s => s.MachineId == machineId && s.ValidTo == null).MaxBy(s => s.ValidFrom);

    /// <summary>Rüstzustände, die den Zeitraum berühren.</summary>
    public IReadOnlyList<MachineSetup> Overlapping(Guid machineId, TimeInterval period)
    {
        var (start, end) = (period.Start, period.End);
        return [.. data.Setups.Where(s => s.MachineId == machineId && s.ValidFrom < end && (s.ValidTo == null || s.ValidTo > start))
            .OrderBy(s => s.ValidFrom)];
    }

    /// <summary>
    /// Kavitäten eines Auftrags im Zeitraum, geteilt an jedem Wechsel des Rüstzustands. Zeiten ohne Rüstzustand
    /// (Altdaten) gelten mit dem Multiplikator des Auftrags.
    /// </summary>
    public IReadOnlyList<CavityPiece> Pieces(Guid machineId, ProductionOrder order, TimeInterval interval, IReadOnlyList<MachineSetup>? setups = null)
    {
        setups ??= Overlapping(machineId, interval);
        var pieces = new List<CavityPiece>();
        var cursor = interval.Start;
        foreach (var s in setups.Where(s => s.ValidFrom < interval.End && (s.ValidTo ?? DateTimeOffset.MaxValue) > interval.Start).OrderBy(s => s.ValidFrom))
        {
            var from = s.ValidFrom > interval.Start ? s.ValidFrom : interval.Start;
            var to = s.ValidTo is { } vt && vt < interval.End ? vt : interval.End;
            if (from > cursor)
            {
                pieces.Add(new CavityPiece(new TimeInterval(cursor, from), order.Multiplier, order.Multiplier, null));
            }

            if (to > from)
            {
                var cav = s.CavitiesFor(order.Id);
                pieces.Add(new CavityPiece(new TimeInterval(from, to), cav, Math.Max(1, s.TotalCavities), s.Id));
            }

            if (to > cursor)
            {
                cursor = to;
            }
        }

        if (cursor < interval.End)
        {
            pieces.Add(new CavityPiece(new TimeInterval(cursor, interval.End), order.Multiplier, order.Multiplier, null));
        }

        return pieces;
    }

    /// <summary>Werkzeuge, die gerade auf der Maschine montiert sind.</summary>
    public IReadOnlyList<Tool> MountedTools(Guid machineId) =>
        Current(machineId) is { } s ? [.. s.ToolIds.Select(data.Tools.Get).OfType<Tool>()] : [];

    /// <summary>Standard-Kavitäten eines Auftrags mit einem Werkzeug: aktuelle Kavitäten des Werkzeugs für den Artikel, sonst Auftragsmultiplikator.</summary>
    public static int DefaultCavities(ProductionOrder order, Tool? tool)
    {
        if (tool is null)
        {
            return order.Multiplier;
        }

        var max = tool.MaxFor(order.ArticleId);
        return max >= 1 ? Math.Min(order.Multiplier, max) : order.Multiplier;
    }

    /// <summary>Ausgänge eines Auftrags: je Werkzeug die Kavitäten (ein Werkzeug: Auftragsmultiplikator, sonst je Werkzeug für den Artikel).</summary>
    public IReadOnlyList<SetupOutput> OutputsFor(ProductionOrder order)
    {
        var tools = order.AllToolIds.Select(data.Tools.Get).OfType<Tool>().ToList();
        if (tools.Count <= 1)
        {
            return [new SetupOutput(order.Id, tools.FirstOrDefault()?.Id, DefaultCavities(order, tools.FirstOrDefault()))];
        }

        return [.. tools.Select(t => new SetupOutput(order.Id, t.Id, Math.Max(1, t.ActiveFor(order.ArticleId))))];
    }

    /// <summary>
    /// Rüstzustand für diese Aufträge (ein Auftrag oder ein Fertigungsverbund aus der Planung). Aufträge, die schon
    /// laufen, behalten ihre eingestellten Kavitäten.
    /// </summary>
    public MachineSetup Mount(Guid machineId, IReadOnlyList<ProductionOrder> orders, Guid? userId)
    {
        var current = Current(machineId);
        if (current is not null && orders.All(o => current.Outputs.Any(x => x.OrderId == o.Id)) && current.Outputs.All(x => orders.Any(o => o.Id == x.OrderId)))
        {
            return current;
        }

        var outputs = new List<SetupOutput>();
        foreach (var order in orders)
        {
            var kept = current?.Outputs.Where(x => x.OrderId == order.Id).ToList() ?? [];
            outputs.AddRange(kept.Count > 0 ? kept : OutputsFor(order));
        }

        var tools = outputs.Select(o => o.ToolId).OfType<Guid>().Distinct().ToList();
        return Configure(machineId, tools, outputs, userId);
    }

    /// <summary>Auftrag aus dem Rüstzustand nehmen (beendet bzw. abgemeldet). Werkzeuge ohne Auftrag bleiben montiert, bis abgerüstet wird.</summary>
    public void RemoveOrder(Guid machineId, Guid orderId, Guid? userId)
    {
        if (Current(machineId) is not { } current || current.Outputs.All(o => o.OrderId != orderId))
        {
            return;
        }

        var outputs = current.Outputs.Where(o => o.OrderId != orderId).ToList();
        var tools = outputs.Count == 0 ? [] : current.ToolIds;
        Configure(machineId, tools, outputs, userId);
    }

    /// <summary>Kavitäten eines Auftrags an einem Werkzeug ändern, z. B. 8 → 7, weil eine Kavität defekt ist.</summary>
    public MachineSetup SetCavities(Guid machineId, Guid orderId, Guid? toolId, int cavities, Guid? userId)
    {
        var current = Current(machineId) ?? throw new IncludisException("An der Maschine ist nichts gerüstet.");
        if (current.Outputs.All(o => o.OrderId != orderId || o.ToolId != toolId))
        {
            throw new IncludisException("Der Auftrag läuft nicht mit diesem Werkzeug.");
        }

        var outputs = current.Outputs.Select(o => o.OrderId == orderId && o.ToolId == toolId ? o with { Cavities = cavities } : o).ToList();
        return Configure(machineId, current.ToolIds, outputs, userId);
    }

    /// <summary>Weiteres Werkzeug für einen Auftrag dazu (mehrere Werkzeuge, ein Artikel) bzw. für einen neuen Auftrag.</summary>
    public MachineSetup AddTool(Guid machineId, Guid orderId, Guid toolId, int cavities, Guid? userId)
    {
        var current = Current(machineId) ?? throw new IncludisException("An der Maschine ist nichts gerüstet.");
        var tools = current.ToolIds.Contains(toolId) ? current.ToolIds : [.. current.ToolIds, toolId];
        var outputs = current.Outputs.Where(o => o.OrderId != orderId || o.ToolId != toolId)
            .Append(new SetupOutput(orderId, toolId, cavities)).ToList();
        return Configure(machineId, tools, outputs, userId);
    }

    /// <summary>
    /// Neuer Rüstzustand ab jetzt. Prüft: Kavitäten ≥ 1 und nicht mehr als das Werkzeug für den Artikel kann, Werkzeug montiert,
    /// Werkzeug nicht öfter gleichzeitig im Einsatz als erlaubt.
    /// </summary>
    public MachineSetup Configure(Guid machineId, IReadOnlyList<Guid> toolIds, IReadOnlyList<SetupOutput> outputs, Guid? userId)
    {
        var now = time.GetUtcNow();
        Validate(machineId, toolIds, outputs);

        var current = Current(machineId);
        if (current is not null)
        {
            data.Setups.Save(current with { ValidTo = now });
        }

        var next = new MachineSetup(Guid.NewGuid(), machineId, now) { ToolIds = toolIds, Outputs = outputs, UserId = userId };
        if (toolIds.Count == 0 && outputs.Count == 0)
        {
            return next; // abgerüstet: kein neuer Zustand
        }

        data.Setups.Save(next);
        return next;
    }

    private void Validate(Guid machineId, IReadOnlyList<Guid> toolIds, IReadOnlyList<SetupOutput> outputs)
    {
        foreach (var o in outputs)
        {
            if (o.Cavities < 1)
            {
                throw new IncludisException("Je Auftrag und Werkzeug muss mindestens eine Kavität laufen.");
            }

            if (o.ToolId is { } t && !toolIds.Contains(t))
            {
                throw new IncludisException("Das Werkzeug ist nicht montiert.");
            }
        }

        foreach (var toolId in toolIds)
        {
            var tool = data.Tools.Get(toolId) ?? throw new IncludisException("Das Werkzeug gibt es nicht.");
            foreach (var perArticle in outputs.Where(o => o.ToolId == toolId).GroupBy(o => data.Orders.Get(o.OrderId)?.ArticleId))
            {
                if (perArticle.Key is not { } articleId)
                {
                    throw new IncludisException("Den Auftrag gibt es nicht.");
                }

                var max = tool.MaxFor(articleId);
                var sum = perArticle.Sum(o => o.Cavities);
                if (sum > max)
                {
                    var article = data.Articles.Get(articleId)?.Number;
                    throw new IncludisException($"Werkzeug {tool.Number} hat für Artikel {article} höchstens {max} Kavitäten, eingestellt sind {sum}.");
                }
            }

            var elsewhere = data.Setups.Where(s => s.ValidTo == null && s.MachineId != machineId)
                .Where(s => s.ToolIds.Contains(toolId))
                .Select(s => s.MachineId).Distinct().ToList();
            if (elsewhere.Count >= tool.MaxParallelUse)
            {
                var on = string.Join(", ", elsewhere.Select(m => data.Machines.Get(m)?.Number));
                throw new IncludisException(tool.MaxParallelUse == 1
                    ? $"Werkzeug {tool.Number} ist schon auf {on} gerüstet."
                    : $"Werkzeug {tool.Number} läuft schon auf {elsewhere.Count} Maschinen ({on}); erlaubt sind {tool.MaxParallelUse}.");
            }
        }
    }
}
