using Includis.Core.Domain;

namespace Includis.Application;

/// <summary>Knoten im Gruppenbaum.</summary>
public sealed record GroupNode(MachineGroup Group, int Depth, string Path);

/// <summary>
/// Maschinengruppen: frei zusammengestellt (eine Maschine kann in mehreren Gruppen sein) und hierarchisch.
/// Eine Gruppe umfasst ihre direkt zugeordneten Maschinen und die aller Untergruppen.
/// </summary>
public sealed class GroupService(IncludisData data)
{
    /// <summary>Alle Gruppen in Baumreihenfolge (Eltern vor Kindern, Geschwister nach Sortierung und Name).</summary>
    public IReadOnlyList<GroupNode> Tree()
    {
        var all = data.Groups.All().ToList();
        var byParent = all.ToLookup(g => g.ParentId is { } p && all.Any(x => x.Id == p) ? p : (Guid?)null);
        var result = new List<GroupNode>();
        void Walk(Guid? parent, int depth, string prefix)
        {
            foreach (var g in byParent[parent].OrderBy(g => g.SortOrder).ThenBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                var path = prefix.Length == 0 ? g.Name : $"{prefix} › {g.Name}";
                result.Add(new GroupNode(g, depth, path));
                if (depth < 20)
                {
                    Walk(g.Id, depth + 1, path);
                }
            }
        }

        Walk(null, 0, string.Empty);
        return result;
    }

    /// <summary>Die Gruppe und alle Untergruppen.</summary>
    public IReadOnlySet<Guid> WithDescendants(Guid groupId)
    {
        var all = data.Groups.All().ToList();
        var result = new HashSet<Guid> { groupId };
        var added = true;
        while (added)
        {
            added = false;
            foreach (var g in all.Where(g => g.ParentId is { } p && result.Contains(p) && !result.Contains(g.Id)))
            {
                result.Add(g.Id);
                added = true;
            }
        }

        return result;
    }

    /// <summary>Maschinen einer Gruppe einschließlich aller Untergruppen.</summary>
    public IReadOnlyList<Machine> MachinesOf(Guid groupId)
    {
        var groups = WithDescendants(groupId);
        var ids = data.Groups.All().Where(g => groups.Contains(g.Id)).SelectMany(g => g.MachineIds).ToHashSet();
        return [.. data.Machines.All().Where(m => ids.Contains(m.Id)).OrderBy(m => m.Number)];
    }

    /// <summary>Gruppen, zu denen eine Maschine gehört, direkt oder über Untergruppen.</summary>
    public IReadOnlySet<Guid> GroupsOf(Guid machineId)
    {
        var all = data.Groups.All().ToDictionary(g => g.Id);
        var result = new HashSet<Guid>();
        foreach (var g in all.Values.Where(g => g.MachineIds.Contains(machineId)))
        {
            var current = g;
            var guard = 0;
            while (current is not null && result.Add(current.Id) && guard++ < 50)
            {
                current = current.ParentId is { } p ? all.GetValueOrDefault(p) : null;
            }
        }

        return result;
    }

    /// <summary>Gruppe, unter der eine Maschine in Übersichten erscheint: die erste direkte Gruppe in Baumreihenfolge.</summary>
    public GroupNode? DisplayGroupOf(Guid machineId) =>
        Tree().FirstOrDefault(n => n.Group.MachineIds.Contains(machineId));

    /// <summary>Gilt eine Auswahl (Maschinen und Gruppen) für diese Maschine? Beide leer = alle.</summary>
    public bool InScope(Guid machineId, IReadOnlyList<Guid> machineIds, IReadOnlyList<Guid> groupIds)
    {
        if (machineIds.Count == 0 && groupIds.Count == 0)
        {
            return true;
        }

        return machineIds.Contains(machineId) || (groupIds.Count > 0 && GroupsOf(machineId).Overlaps(groupIds));
    }

    /// <summary>Maschinen einer Auswahl (leer = alle).</summary>
    public IReadOnlyList<Machine> Resolve(IReadOnlyList<Guid> machineIds, IReadOnlyList<Guid> groupIds)
    {
        if (machineIds.Count == 0 && groupIds.Count == 0)
        {
            return [.. data.Machines.All().OrderBy(m => m.Number)];
        }

        var ids = machineIds.ToHashSet();
        foreach (var g in groupIds)
        {
            ids.UnionWith(MachinesOf(g).Select(m => m.Id));
        }

        return [.. data.Machines.All().Where(m => ids.Contains(m.Id)).OrderBy(m => m.Number)];
    }

    public string Path(Guid groupId) => Tree().FirstOrDefault(n => n.Group.Id == groupId)?.Path ?? "?";

    /// <summary>Speichert eine Gruppe; verhindert Kreise in der Hierarchie.</summary>
    public MachineGroup Save(MachineGroup group)
    {
        if (string.IsNullOrWhiteSpace(group.Name))
        {
            throw new IncludisException("Die Gruppe braucht einen Namen.");
        }

        if (group.ParentId is { } parent && (parent == group.Id || WithDescendants(group.Id).Contains(parent)))
        {
            throw new IncludisException("Eine Gruppe kann nicht unter sich selbst oder einer eigenen Untergruppe hängen.");
        }

        var cleaned = group with { MachineIds = [.. group.MachineIds.Distinct()] };
        data.Groups.Save(cleaned);
        return cleaned;
    }

    /// <summary>Löscht eine Gruppe; Untergruppen rücken eine Ebene nach oben.</summary>
    public void Delete(Guid groupId)
    {
        var group = data.Groups.Get(groupId);
        if (group is null)
        {
            return;
        }

        foreach (var child in data.Groups.All().Where(g => g.ParentId == groupId).ToList())
        {
            data.Groups.Save(child with { ParentId = group.ParentId });
        }

        data.Groups.Delete(groupId);
    }
}

/// <summary>Aufgelöste Fertigungsdaten mit Herkunft jedes Werts.</summary>
public sealed record ResolvedSpec(
    TimeSpan? TargetCycle,
    int Multiplier,
    int? SetupMinutes,
    IReadOnlyDictionary<string, ProcessLimit> ProcessLimits,
    IReadOnlyDictionary<string, string> Sources);

/// <summary>
/// Fertigungsdaten je Kombination aus Artikel, Werkzeug, Maschine bzw. Gruppe. Je Wert gewinnt die
/// spezifischste passende Vorgabe; ohne Vorgabe gelten Artikel, Werkzeug und Messkanal.
/// </summary>
public sealed class SpecService(IncludisData data, GroupService groups)
{
    /// <summary>Passt die Vorgabe zur Kombination? Leere Felder passen immer.</summary>
    public bool Matches(ProductionSpec s, Guid? articleId, Guid? toolId, Guid machineId, IReadOnlySet<Guid> machineGroups) =>
        (s.ArticleId is null || s.ArticleId == articleId)
        && (s.ToolId is null || s.ToolId == toolId)
        && (s.MachineId is null || s.MachineId == machineId)
        && (s.GroupId is null || machineGroups.Contains(s.GroupId.Value));

    /// <summary>Gewicht: Artikel 8, Werkzeug 4, Maschine 2, Gruppe 1. Höher = spezifischer.</summary>
    public static int Weight(ProductionSpec s) =>
        (s.ArticleId is null ? 0 : 8) + (s.ToolId is null ? 0 : 4) + (s.MachineId is null ? 0 : 2) + (s.GroupId is null ? 0 : 1);

    public ResolvedSpec Resolve(Guid? articleId, Guid? toolId, Guid machineId)
    {
        var machineGroups = groups.GroupsOf(machineId);
        var candidates = data.Specs.All()
            .Where(s => Matches(s, articleId, toolId, machineId, machineGroups))
            .OrderByDescending(Weight)
            .ToList();
        var sources = new Dictionary<string, string>();

        var article = articleId is { } a ? data.Articles.Get(a) : null;
        var tool = toolId is { } t ? data.Tools.Get(t) : null;

        var cycleSpec = candidates.FirstOrDefault(s => s.TargetCycle is not null);
        var cycle = cycleSpec?.TargetCycle ?? article?.TargetCycle;
        sources["Takt"] = cycleSpec is not null ? Describe(cycleSpec) : article?.TargetCycle is not null ? "Artikel" : "–";

        var multSpec = candidates.FirstOrDefault(s => s.Multiplier is not null);
        var multiplier = multSpec?.Multiplier ?? tool?.Multiplier ?? 1;
        sources["Multiplikator"] = multSpec is not null ? Describe(multSpec) : tool is not null ? "Werkzeug" : "Standard";

        var setupSpec = candidates.FirstOrDefault(s => s.SetupMinutes is not null);
        sources["Rüstzeit"] = setupSpec is not null ? Describe(setupSpec) : "–";

        var limits = new Dictionary<string, ProcessLimit>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in data.Channels.All().Where(c => c.MachineId == machineId && c.Kind == ChannelKind.Process))
        {
            limits[c.Name] = new ProcessLimit(c.Name, c.Min, c.Max);
            sources[$"Grenze {c.Name}"] = "Messkanal";
        }

        // Von unspezifisch nach spezifisch überschreiben, damit die spezifischste Vorgabe gewinnt.
        foreach (var s in Enumerable.Reverse(candidates))
        {
            foreach (var l in s.ProcessLimits)
            {
                limits[l.Channel] = l;
                sources[$"Grenze {l.Channel}"] = Describe(s);
            }
        }

        return new ResolvedSpec(cycle, Math.Max(1, multiplier), setupSpec?.SetupMinutes, limits, sources);
    }

    /// <summary>Prozessgrenzen, die jetzt an der Maschine gelten (für den laufenden Auftrag).</summary>
    public IReadOnlyDictionary<string, ProcessLimit> CurrentLimits(Guid machineId, ProductionOrder? activeOrder) =>
        Resolve(activeOrder?.ArticleId, activeOrder?.ToolId, machineId).ProcessLimits;

    /// <summary>Kurzbeschreibung einer Vorgabe, z. B. „4711-01 · WZ-100 · M01“.</summary>
    public string Describe(ProductionSpec s)
    {
        var parts = new List<string>();
        if (s.ArticleId is { } a)
        {
            parts.Add(data.Articles.Get(a)?.Number ?? "?");
        }

        if (s.ToolId is { } t)
        {
            parts.Add(data.Tools.Get(t)?.Number ?? "?");
        }

        if (s.MachineId is { } m)
        {
            parts.Add(data.Machines.Get(m)?.Number ?? "?");
        }

        if (s.GroupId is { } g)
        {
            parts.Add("Gruppe " + (data.Groups.Get(g)?.Name ?? "?"));
        }

        return parts.Count == 0 ? "alle" : string.Join(" · ", parts);
    }
}

/// <summary>Welche Stillstands- und Ausschussgründe an einer Maschine wählbar sind.</summary>
public sealed class ReasonService(IncludisData data, GroupService groups)
{
    public IReadOnlyList<DowntimeReason> DowntimeReasonsFor(Guid machineId) =>
        [.. data.DowntimeReasons.All()
            .Where(r => !r.IsUnbookedDefault && r.EffectivePhase is null && groups.InScope(machineId, r.MachineIds, r.GroupIds))
            .OrderBy(r => r.Category).ThenBy(r => r.Name)];

    public IReadOnlyList<ScrapReason> ScrapReasonsFor(Guid machineId) =>
        [.. data.ScrapReasons.All().Where(r => groups.InScope(machineId, r.MachineIds, r.GroupIds)).OrderBy(r => r.Name)];

    /// <summary>Beschreibt, wo ein Grund gilt („alle Maschinen“ oder die Liste).</summary>
    public string ScopeText(IScopedReason r)
    {
        if (r.MachineIds.Count == 0 && r.GroupIds.Count == 0)
        {
            return "alle Maschinen";
        }

        return string.Join(", ",
            r.GroupIds.Select(g => "Gruppe " + (data.Groups.Get(g)?.Name ?? "?"))
                .Concat(r.MachineIds.Select(m => data.Machines.Get(m)?.Number ?? "?")));
    }
}
