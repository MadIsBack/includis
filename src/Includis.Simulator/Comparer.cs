using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace Includis.Simulator;

/// <summary>
/// Vergleicht die Ziele untereinander, nur lesend: Kennzahlen je Schicht, Stillstände, Aufträge des Simulators und
/// Live-Status je Maschine. Gemeldet werden nur echte Unterschiede: nur stabile Werte, fehlende Zeilen erst beim zweiten Mal,
/// Toleranzen für Zeitpunkte und Zahlen, jede Abweichung einmal.
/// </summary>
public sealed class Comparer(SimContext sim)
{
    private readonly Dictionary<string, string?[]> _last = [];
    private readonly Dictionary<string, int> _missing = [];
    private readonly Dictionary<string, string> _active = [];

    private CompareOptions O => sim.Options.Compare;

    /// <summary>Aktuelle Abweichungen (Schlüssel → Beschreibung).</summary>
    public IReadOnlyDictionary<string, string> Active => _active;

    /// <summary>Ein Vergleichsdurchlauf; liefert die Zahl neuer Abweichungen.</summary>
    public async Task<int> RunAsync(CancellationToken ct)
    {
        if (sim.Targets.Count < 2 || !O.Enabled)
        {
            return 0;
        }

        var now = sim.Now;
        var current = new Dictionary<string, string>();
        var newOnes = 0;
        foreach (var machine in sim.Machines.Keys.Order(StringComparer.OrdinalIgnoreCase))
        {
            foreach (var (table, load) in Tables(machine, now, ct))
            {
                var perTarget = new List<Dictionary<string, Dictionary<string, string?>>>();
                foreach (var target in sim.Targets)
                {
                    try
                    {
                        perTarget.Add(await load(target));
                    }
                    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
                    {
                        sim.Log.Write(LogArea.Vergleich, $"{table} {machine}: {target.Name} nicht lesbar ({ex.Message})");
                        perTarget.Clear();
                        break;
                    }
                }

                if (perTarget.Count == sim.Targets.Count)
                {
                    Compare($"{table}|{machine}", perTarget, current);
                }
            }
        }

        foreach (var (key, text) in current)
        {
            if (!_active.ContainsKey(key))
            {
                if (newOnes < O.MaxNewPerRun)
                {
                    sim.Log.Write(LogArea.Abweichung, text);
                }

                newOnes++;
            }
        }

        if (newOnes > O.MaxNewPerRun)
        {
            sim.Log.Write(LogArea.Vergleich, $"{newOnes - O.MaxNewPerRun} weitere neue Abweichungen, siehe CSV");
        }

        _active.Clear();
        foreach (var (k, v) in current)
        {
            _active[k] = v;
        }

        WriteCsv();
        sim.Log.Write(LogArea.Vergleich, $"Vergleich: {current.Count} Abweichungen, davon {newOnes} neu");
        return newOnes;
    }

    private IEnumerable<(string Table, Func<TargetContext, Task<Dictionary<string, Dictionary<string, string?>>>> Load)> Tables(string machine, DateTimeOffset now, CancellationToken ct)
    {
        var dayStart = new DateTimeOffset(sim.SimStart.ToLocalTime().Date, sim.SimStart.ToLocalTime().Offset);
        yield return ("Schicht", async t =>
        {
            var rows = await t.Api.ShiftKpisAsync(machine, dayStart, now, ct);
            return Numbered(rows.OfType<JsonObject>().Select(r => ($"{r["label"]} {r["period"]?["start"]}", Flatten(r))));
        });
        yield return ("Stillstand", async t =>
        {
            var stops = await t.Api.StopsAsync(machine, sim.SimStart, now, ct);
            return Numbered(stops.Select(s => (s.Start.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture), new Dictionary<string, string?>
            {
                ["ende"] = s.End.ToString("O"),
                ["kurz"] = s.IsShortStop.ToString(),
                ["grund"] = s.Reason?.Code,
            })));
        });
        yield return ("Auftrag", async t =>
        {
            var result = new Dictionary<string, Dictionary<string, string?>>();
            foreach (var (m, number, operation) in sim.TouchedOrders.Values.Where(x => string.Equals(x.Machine, machine, StringComparison.OrdinalIgnoreCase)))
            {
                var order = await t.FindOrderAsync(m, number, operation, ct, fresh: true);
                if (order is null)
                {
                    continue;
                }

                var fields = new Dictionary<string, string?>
                {
                    ["status"] = order.Status.ToString(),
                    ["soll"] = order.TargetQuantity.ToString(CultureInfo.InvariantCulture),
                    ["takt"] = order.TargetCycle.TotalSeconds.ToString(CultureInfo.InvariantCulture),
                    ["kavitaeten"] = order.Multiplier.ToString(CultureInfo.InvariantCulture),
                };
                if (await t.Api.OrderKpiAsync(order.Id, ct) is { } kpi)
                {
                    kpi.Remove("order");
                    foreach (var (k, v) in Flatten(kpi))
                    {
                        fields[k] = v;
                    }
                }

                result[operation is null ? number : $"{number} AG {operation}"] = fields;
            }

            return result;
        });
        yield return ("Maschine", async t =>
        {
            var status = await t.Api.StatusAsync(machine, ct);
            return status is null ? [] : new() { [machine] = Flatten(status) };
        });
    }

    private void Compare(string prefix, List<Dictionary<string, Dictionary<string, string?>>> perTarget, Dictionary<string, string> current)
    {
        var rows = perTarget.SelectMany(t => t.Keys).Distinct().Order(StringComparer.Ordinal).ToList();
        foreach (var row in rows)
        {
            var rowKey = $"{prefix}|{row}";
            var presence = perTarget.Select(t => t.ContainsKey(row)).ToList();
            if (presence.Any(p => !p))
            {
                var count = _missing[rowKey] = _missing.GetValueOrDefault(rowKey) + 1;
                if (count >= 2)
                {
                    var only = string.Join(", ", sim.Targets.Where((_, i) => presence[i]).Select(t => t.Name));
                    current[rowKey] = $"{Pretty(prefix)} {row}: Zeile nur in {only}";
                }

                continue;
            }

            _missing.Remove(rowKey);
            var fields = perTarget.SelectMany(t => t[row].Keys).Distinct().Where(f => !Ignored(f));
            foreach (var field in fields)
            {
                var key = $"{rowKey}|{field}";
                var values = perTarget.Select(t => t[row].GetValueOrDefault(field)).ToArray();
                var stable = !O.OnlyStable || (_last.TryGetValue(key, out var before) && before.SequenceEqual(values));
                _last[key] = values;
                if (!stable || values.Skip(1).All(v => Same(values[0], v)))
                {
                    continue;
                }

                var shown = string.Join(", ", sim.Targets.Select((t, i) => $"{t.Name}={values[i] ?? "–"}"));
                current[key] = $"{Pretty(prefix)} {row} {field}: {shown}";
            }
        }
    }

    private bool Ignored(string field)
    {
        var last = field[(field.LastIndexOf('.') + 1)..];
        return O.IgnoredFields.Any(f => string.Equals(f, last, StringComparison.OrdinalIgnoreCase));
    }

    private bool Same(string? a, string? b)
    {
        if (a == b)
        {
            return true;
        }

        if (a is null || b is null)
        {
            return false;
        }

        if (double.TryParse(a, NumberStyles.Float, CultureInfo.InvariantCulture, out var x) && double.TryParse(b, NumberStyles.Float, CultureInfo.InvariantCulture, out var y))
        {
            return Math.Abs(x - y) <= Math.Max(Math.Abs(x), Math.Abs(y)) * O.NumberTolerancePercent / 100 + 1e-9;
        }

        if (a.Contains('T') && DateTimeOffset.TryParse(a, CultureInfo.InvariantCulture, DateTimeStyles.None, out var s)
            && DateTimeOffset.TryParse(b, CultureInfo.InvariantCulture, DateTimeStyles.None, out var t))
        {
            return Math.Abs((s - t).TotalSeconds) <= O.TimeToleranceSeconds;
        }

        if (TimeSpan.TryParse(a, CultureInfo.InvariantCulture, out var u) && TimeSpan.TryParse(b, CultureInfo.InvariantCulture, out var v))
        {
            // Dauern: Auftragswechsel stempelt jeder Server mit seiner eigenen Uhr, daher dieselbe Toleranz wie bei Zeitpunkten.
            return Math.Abs((u - v).TotalSeconds) <= O.TimeToleranceSeconds;
        }

        return false;
    }

    /// <summary>Kommt ein Schlüssel mehrfach vor, werden die Zeilen in Reihenfolge durchnummeriert.</summary>
    public static Dictionary<string, Dictionary<string, string?>> Numbered(IEnumerable<(string Key, Dictionary<string, string?> Fields)> rows)
    {
        var result = new Dictionary<string, Dictionary<string, string?>>(StringComparer.Ordinal);
        foreach (var (key, fields) in rows)
        {
            var k = key;
            for (var i = 2; result.ContainsKey(k); i++)
            {
                k = $"{key} #{i}";
            }

            result[k] = fields;
        }

        return result;
    }

    private static string Pretty(string prefix) => prefix.Replace('|', ' ');

    /// <summary>JSON in Pfad → Wert auflösen (a.b.c), Listen mit Index.</summary>
    public static Dictionary<string, string?> Flatten(JsonNode? node)
    {
        var result = new Dictionary<string, string?>(StringComparer.Ordinal);
        Walk(node, string.Empty, result);
        return result;
    }

    private static void Walk(JsonNode? node, string path, Dictionary<string, string?> result)
    {
        switch (node)
        {
            case JsonObject o:
                foreach (var (k, v) in o)
                {
                    Walk(v, path.Length == 0 ? k : $"{path}.{k}", result);
                }

                break;
            case JsonArray a:
                for (var i = 0; i < a.Count; i++)
                {
                    Walk(a[i], $"{path}[{i}]", result);
                }

                break;
            case JsonValue v:
                result[path] = v.ToJsonString().Trim('"');
                break;
            default:
                result[path] = null;
                break;
        }
    }

    private void WriteCsv()
    {
        var dir = sim.Options.LogDirectory;
        if (string.IsNullOrEmpty(dir))
        {
            return;
        }

        Directory.CreateDirectory(dir);
        var sb = new StringBuilder("Schluessel;Abweichung\n");
        foreach (var (k, v) in _active.OrderBy(x => x.Key, StringComparer.Ordinal))
        {
            sb.Append(Csv(k)).Append(';').Append(Csv(v)).Append('\n');
        }

        File.WriteAllText(Path.Combine(dir, "inclsim-abweichungen.csv"), sb.ToString(), Encoding.UTF8);
    }

    private static string Csv(string s) => "\"" + s.Replace("\"", "\"\"") + "\"";
}
