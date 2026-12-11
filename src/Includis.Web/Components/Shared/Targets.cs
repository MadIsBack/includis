namespace Includis.Web.Components.Shared;

/// <summary>
/// Zielwerte für Anzeigen (Zielmarken, Ziellinien). Vorerst fest; später je Werk bzw. Maschinengruppe einstellbar,
/// weil ein einheitliches OEE-Ziel für alle Anlagen selten passt.
/// </summary>
public static class Targets
{
    public const double Oee = 0.85;
    public const double Availability = 0.90;
    public const double Performance = 0.95;
    public const double Quality = 0.99;
}
