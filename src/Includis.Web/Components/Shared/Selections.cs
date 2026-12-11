using Includis.Application;
using Includis.Core.Domain;

namespace Includis.Web.Components.Shared;

/// <summary>Auswahl „*“, „group:{id}“ oder Arbeitsplatznummer in Arbeitsplätze auflösen (Server-Seiten).</summary>
public static class Selections
{
    public static List<Machine> Resolve(string selection, IncludisData data, GroupService groups) => selection switch
    {
        "*" or "" => [.. data.Machines.All().OrderBy(m => m.Number)],
        var s when s.StartsWith("group:", StringComparison.Ordinal) && Guid.TryParse(s[6..], out var g) => [.. groups.MachinesOf(g)],
        var s => [.. data.Machines.All().Where(m => m.Number == s)],
    };

    /// <summary>Anzeigetext eines Auftragsstatus.</summary>
    public static string Text(this OrderStatus status) => status switch
    {
        OrderStatus.Created => "Angelegt",
        OrderStatus.Setup => "Rüsten",
        OrderStatus.Production => "Produktion",
        OrderStatus.Interrupted => "Unterbrochen",
        OrderStatus.Finished => "Beendet",
        OrderStatus.Teardown => "Abrüsten",
        _ => status.ToString(),
    };
}
