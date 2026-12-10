using System.Reflection;
using System.Text.Json;

namespace Includis.Web.Localization;

/// <summary>
/// Oberflächentexte je Sprache aus eingebetteten JSON-Dateien (texts.de.json, texts.en.json, …).
/// Fehlt ein Text, gilt Deutsch. Neue Sprachen: Datei kopieren und übersetzen.
/// Hinweis: pl, cs, sv und zh sind maschinell übersetzt und müssen von Muttersprachlern geprüft werden.
/// </summary>
public sealed class Texts
{
    public static readonly IReadOnlyList<(string Code, string Name)> Languages =
    [
        ("de", "Deutsch"), ("en", "English"), ("pl", "Polski"), ("cs", "Čeština"), ("sv", "Svenska"), ("zh", "中文"),
    ];

    private readonly Dictionary<string, Dictionary<string, string>> _texts = [];

    public Texts()
    {
        var assembly = Assembly.GetExecutingAssembly();
        foreach (var (code, _) in Languages)
        {
            using var stream = assembly.GetManifestResourceStream($"Includis.Web.Localization.texts.{code}.json");
            if (stream is not null)
            {
                _texts[code] = JsonSerializer.Deserialize<Dictionary<string, string>>(stream) ?? [];
            }
        }
    }

    public string Get(string language, string key) =>
        _texts.TryGetValue(language, out var t) && t.TryGetValue(key, out var v) ? v
        : _texts.TryGetValue("de", out var de) && de.TryGetValue(key, out var d) ? d
        : key;
}
