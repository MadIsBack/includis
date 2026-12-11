using System.Globalization;
using Includis.Core.Domain;

namespace Includis.Application;

/// <summary>
/// Mehrstufige Fertigung: Arbeitsgänge (AG 10, AG 20 …) eines Auftrags sind Aufträge mit gleicher Nummer und eigenem
/// Arbeitsgang. Der Arbeitsplan am Artikel legt fest, wie viel vom vorherigen Arbeitsgang fertig sein muss und ob dessen
/// Gutmenge die Sollmenge des Folge-Arbeitsgangs ist.
/// </summary>
public static class Routing
{
    /// <summary>Sortierschlüssel eines Arbeitsgangs: numerisch, wenn möglich (10 vor 100).</summary>
    public static (int, string) Key(string? operation) =>
        int.TryParse(operation, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? (n, string.Empty) : (int.MaxValue, operation ?? string.Empty);

    /// <summary>Alle Arbeitsgänge eines Auftrags in Reihenfolge.</summary>
    public static IReadOnlyList<ProductionOrder> Steps(IncludisData data, ProductionOrder order) =>
        [.. data.Orders.Where(o => o.PlantId == order.PlantId && o.Number == order.Number).OrderBy(o => Key(o.Operation))];

    public static ProductionOrder? Predecessor(IncludisData data, ProductionOrder order)
    {
        var steps = Steps(data, order);
        var i = steps.ToList().FindIndex(o => o.Id == order.Id);
        return i > 0 ? steps[i - 1] : null;
    }

    public static ProductionOrder? Successor(IncludisData data, ProductionOrder order)
    {
        var steps = Steps(data, order);
        var i = steps.ToList().FindIndex(o => o.Id == order.Id);
        return i >= 0 && i + 1 < steps.Count ? steps[i + 1] : null;
    }

    /// <summary>Regel aus dem Arbeitsplan des Artikels für diesen Arbeitsgang (ohne Eintrag: ohne Vorgabe).</summary>
    public static ArticleOperation? Rule(IncludisData data, ProductionOrder order) =>
        data.Articles.Get(order.ArticleId)?.Operations.FirstOrDefault(o => o.Operation == order.Operation);
}
