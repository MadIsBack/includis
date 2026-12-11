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

    /// <summary>Auftrag in den Rüstzustand aufnehmen (neuer Zustand, oder parallel zu den laufenden Aufträgen).</summary>
    public MachineSetup AddOrder(Guid machineId, ProductionOrder order, bool parallel, Guid? userId, IReadOnlyList<ProductionOrder>? alongside = null)
    {
        var current = Current(machineId);
        if (parallel && current is null && alongside is { Count: > 0 })
        {
            // Laufende Aufträge ohne Rüstzustand (z. B. aus der Übernahme) kommen mit in den neuen Zustand.
            current = new MachineSetup(Guid.Empty, machineId, time.GetUtcNow())
            {
                ToolIds = [.. alongside.Select(o => o.ToolId).OfType<Guid>().Distinct()],
                Outputs = [.. alongside.Select(o => new SetupOutput(o.Id, o.ToolId, DefaultCavities(o, o.ToolId is { } t ? data.Tools.Get(t) : null)))],
            };
        }

        if (current?.Outputs.Any(o => o.OrderId == order.Id) == true)
        {
            return current;
        }

        var tool = order.ToolId is { } tid ? data.Tools.Get(tid) : null;
        var output = new SetupOutput(order.Id, tool?.Id, DefaultCavities(order, tool));
        if (parallel && current is not null)
        {
            var tools = tool is null || current.ToolIds.Contains(tool.Id) ? current.ToolIds : [.. current.ToolIds, tool.Id];
            return Configure(machineId, tools, [.. current.Outputs, output], userId);
        }

        return Configure(machineId, tool is null ? [] : [tool.Id], [output], userId);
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
