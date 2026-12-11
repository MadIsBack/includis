using System.Text.Json;
using System.Text.Json.Serialization;

namespace Includis.Contracts;

/// <summary>Stufen nach ISA-101: Farbe nur ab Warnung, immer mit Form und Text.</summary>
public enum Level
{
    Normal,
    Info,
    Warning,
    Alarm,
}

/// <summary>Auffälligkeit an einem Arbeitsplatz, fertig formuliert.</summary>
public sealed record IssueDto(Level Level, string Text);

/// <summary>Zeitabschnitt.</summary>
public sealed record SpanDto(DateTimeOffset Start, DateTimeOffset End)
{
    [JsonIgnore]
    public TimeSpan Duration => End - Start;
}

/// <summary>Fehlerantwort der API (HTTP 400, 403, 404).</summary>
public sealed record ApiError(string Error);

/// <summary>Fehler aus der API, mit der Meldung des Servers.</summary>
public sealed class ApiException(int status, string message) : Exception(message)
{
    public int Status { get; } = status;
}

/// <summary>JSON-Einstellungen für Server und Client: Web-Standard, Aufzählungen als Text.</summary>
public static class IncludisJson
{
    public static JsonSerializerOptions Options { get; } = Create();

    public static void Configure(JsonSerializerOptions o)
    {
        o.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
        o.PropertyNameCaseInsensitive = true;
        o.NumberHandling = JsonNumberHandling.AllowReadingFromString;
        if (!o.Converters.Any(c => c is JsonStringEnumConverter))
        {
            o.Converters.Add(new JsonStringEnumConverter());
        }
    }

    private static JsonSerializerOptions Create()
    {
        var o = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        Configure(o);
        return o;
    }
}

/// <summary>
/// Auswahl von Arbeitsplätzen als Text: "*" = alle, "group:{id}" = Gruppe mit Untergruppen, sonst Arbeitsplatznummer.
/// </summary>
public static class Selection
{
    public const string All = "*";

    public static string Group(Guid id) => $"group:{id}";
}
