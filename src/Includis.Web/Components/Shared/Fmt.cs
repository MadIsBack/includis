using System.Globalization;
using System.Security.Claims;
using Includis.Core.Domain;

namespace Includis.Web.Components.Shared;

/// <summary>Einheitliche Formatierung in der Oberfläche.</summary>
public static class Fmt
{
    private static readonly CultureInfo De = CultureInfo.GetCultureInfo("de-DE");

    public static string Percent(double? value) => value is { } v ? (v * 100).ToString("0.0", De) + " %" : "–";

    public static string Hours(TimeSpan value) => value.TotalHours.ToString("0.00", De) + " h";

    public static string Minutes(TimeSpan value) => value.TotalMinutes.ToString("0", De) + " min";

    public static string Number(long value) => value.ToString("N0", De);

    /// <summary>Dezimalzahl in deutscher Schreibweise, z. B. <c>Dec(1234.5, "N1")</c> = „1.234,5“.</summary>
    public static string Dec(double value, string format = "0.##") => value.ToString(format, De);

    public static string Local(DateTimeOffset? value, TimeZoneInfo? tz = null) =>
        value is { } v ? TimeZoneInfo.ConvertTime(v, tz ?? TimeZoneInfo.Local).ToString("dd.MM. HH:mm", De) : "–";

    public static string Status(OrderStatus status) => status switch
    {
        OrderStatus.Created => "Angelegt",
        OrderStatus.Setup => "Rüsten",
        OrderStatus.Production => "Produktion",
        OrderStatus.Interrupted => "Unterbrochen",
        OrderStatus.Finished => "Beendet",
        _ => status.ToString(),
    };

    /// <summary>Ampelfarbe für OEE und Verfügbarkeit.</summary>
    public static string Traffic(double? value) => value switch
    {
        null => "secondary",
        >= 0.85 => "success",
        >= 0.65 => "warning",
        _ => "danger",
    };

    public static Guid? UserId(ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var id) ? id : null;

    public static double ParseDouble(string? text) =>
        double.TryParse((text ?? string.Empty).Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0;
}
