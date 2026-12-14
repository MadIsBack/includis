namespace Includis.Simulator;

/// <summary>
/// Zufallsgenerator mit festem Startwert. Gleicher Seed ergibt dieselbe Zahlenfolge; weil die Zeitpunkte nie exakt gleich
/// sind, ist ein zweiter Lauf ähnlich, nicht identisch. Entscheidend ist, dass alle Ziele dieselben Werte bekommen.
/// </summary>
public sealed class SimRandom(int seed)
{
    private readonly Random _random = new(seed);
    private readonly Lock _lock = new();

    public double Next()
    {
        lock (_lock)
        {
            return _random.NextDouble();
        }
    }

    /// <summary>Gleichverteilt zwischen <paramref name="min"/> und <paramref name="max"/>.</summary>
    public double Uniform(double min, double max) => max <= min ? min : min + Next() * (max - min);

    public int Index(int count) => Math.Min(count - 1, (int)(Next() * count));

    /// <summary>Standardnormalverteilt (Box-Muller).</summary>
    public double Gaussian()
    {
        var u1 = 1 - Next();
        var u2 = Next();
        return Math.Sqrt(-2 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2);
    }

    /// <summary>Exponentialverteilt mit Mittelwert <paramref name="mean"/> (zufällige, unabhängige Störungen).</summary>
    public double Exponential(double mean) => -mean * Math.Log(1 - Next());

    /// <summary>Log-normal um den Median: etwa zwei Drittel der Werte liegen bei σ = 0,8 zwischen halbem und doppeltem Median.</summary>
    public double LogNormal(double median, double sigma) => median * Math.Exp(sigma * Gaussian());

    /// <summary>Ereignis mit Rate „x pro Tag“, geprüft je Schritt von <paramref name="stepSeconds"/>.</summary>
    public bool Chance(double perDay, double stepSeconds) => perDay > 0 && Next() < perDay * stepSeconds / 86_400;

    /// <summary>Gewichtete Auswahl; Gewichte ≤ 0 werden nie gewählt.</summary>
    public T Weighted<T>(IReadOnlyList<(T Item, double Weight)> items)
    {
        var total = items.Sum(i => Math.Max(0, i.Weight));
        if (total <= 0)
        {
            return items[Index(items.Count)].Item;
        }

        var x = Next() * total;
        foreach (var (item, weight) in items)
        {
            if (weight <= 0)
            {
                continue;
            }

            x -= weight;
            if (x < 0)
            {
                return item;
            }
        }

        return items.Last(i => i.Weight > 0).Item;
    }
}
