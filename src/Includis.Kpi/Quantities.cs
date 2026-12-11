namespace Includis.Kpi;

/// <summary>Systemeinstellung: Woher kommt die Ausschussmenge?</summary>
public enum ScrapMode
{
    /// <summary>Ausschuss = manuell gebuchte Ausschussmenge.</summary>
    Booked,

    /// <summary>Ausschuss = Produziert − gemeldete Gutmenge.</summary>
    ProducedMinusReportedGood,
}

/// <summary>Erfasste Mengen eines Auftrags (bzw. Auftragsabschnitts) an einer Maschine.</summary>
/// <param name="Strokes">Gezählte Takte (Zählerstand der Steuerung) im Zustand Produktion.</param>
/// <param name="Multiplier">Auftragsmultiplikator (Kavität): Teile je Takt.</param>
/// <param name="TargetCycle">Soll-Takt je Takt aus Auftrag/Artikel.</param>
/// <param name="TargetQuantity">Sollmenge des Auftrags.</param>
public sealed record OrderQuantities(long Strokes, int Multiplier, TimeSpan TargetCycle, long TargetQuantity)
{
    /// <summary>Gemeldete Gutmenge (automatisch, manuell oder aus dem ERP); <c>null</c>, wenn noch nicht gemeldet.</summary>
    public long? ReportedGood { get; init; }

    /// <summary>Manuell gebuchte Ausschussmenge.</summary>
    public long BookedScrap { get; init; }

    /// <summary>Takte, die im Zustand „Rüsten“ gezählt wurden (Anfahren, Materialverbrauch).</summary>
    public long SetupStrokes { get; init; }

    /// <summary>
    /// Teile aus dem Anfahren, die sich als gut erwiesen haben und in die Produktion übernommen werden.
    /// Sie zählen dann zu Produziert und Gut und nicht mehr zum Anfahrausschuss.
    /// </summary>
    public long TransferredSetupParts { get; init; }

    /// <summary>
    /// Produzierte Teile, wenn sich die Kavitäten im Zeitraum geändert haben (Σ Hübe × jeweilige Kavitäten);
    /// <c>null</c> = <see cref="Strokes"/> × <see cref="Multiplier"/>.
    /// </summary>
    public long? ProducedParts { get; init; }

    /// <summary>Teile aus dem Rüsten bei wechselnden Kavitäten; <c>null</c> = <see cref="SetupStrokes"/> × <see cref="Multiplier"/>.</summary>
    public long? SetupParts { get; init; }

    /// <summary>
    /// Umlauf(bestand): produzierte Menge, die noch nicht als Gut oder Ausschuss verbucht ist.
    /// Wird nur verwendet, solange keine Gutmenge gemeldet ist.
    /// </summary>
    public long WorkInProgress { get; init; }
}

/// <summary>Mengenbegriffe nach INCLUDIS-Definition.</summary>
public sealed record QuantityResult(
    long Produced,
    long Scrap,
    long Good,
    long WorkInProgress,
    long StartupScrap,
    long Remaining,
    double? ScrapRate);

public static class QuantityCalculator
{
    /// <summary>
    /// Produziert = Σ Takte × Auftragsmultiplikator.
    /// Ausschuss je nach <see cref="ScrapMode"/>.
    /// Gut = gemeldete Gutmenge bzw. (ohne Meldung) Produziert − Ausschuss − Umlauf.
    /// Umlauf = Produziert − Gut − Ausschuss bei gemeldeter Gutmenge, sonst der übergebene Umlauf.
    /// Anfahrausschuss = im Zustand Rüsten gezählte Stückzahl; Materialverbrauch, getrennt ausgewiesen.
    /// Übernommene Anfahrteile zählen zu Produziert und Gut und mindern den Anfahrausschuss.
    /// Restmenge = Soll − Gut. Ausschussquote = Ausschuss / Produziert.
    /// </summary>
    public static QuantityResult Calculate(OrderQuantities q, ScrapMode mode)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(q.Multiplier, 1);

        var setupParts = q.SetupParts ?? q.SetupStrokes * q.Multiplier;
        if (q.TransferredSetupParts < 0 || q.TransferredSetupParts > setupParts)
        {
            throw new ArgumentOutOfRangeException(
                nameof(q),
                "Es können nur so viele Anfahrteile übernommen werden, wie im Rüsten gezählt wurden.");
        }

        var produced = q.ProducedParts ?? q.Strokes * q.Multiplier;
        var scrap = mode switch
        {
            ScrapMode.Booked => q.BookedScrap,
            ScrapMode.ProducedMinusReportedGood => Math.Max(0, produced - (q.ReportedGood ?? produced)),
            _ => throw new ArgumentOutOfRangeException(nameof(mode)),
        };

        long good, wip;
        if (q.ReportedGood is { } reported)
        {
            good = reported;
            wip = Math.Max(0, produced - good - scrap);
        }
        else
        {
            wip = Math.Max(0, q.WorkInProgress);
            good = Math.Max(0, produced - scrap - wip);
        }

        // Übernommene Anfahrteile: gut produziert, kein Anfahrausschuss mehr.
        produced += q.TransferredSetupParts;
        good += q.TransferredSetupParts;
        var startupScrap = setupParts - q.TransferredSetupParts;
        var remaining = Math.Max(0, q.TargetQuantity - good);
        double? scrapRate = produced > 0 ? (double)scrap / produced : null;

        return new QuantityResult(produced, scrap, good, wip, startupScrap, remaining, scrapRate);
    }

    /// <summary>Solllaufzeit = Sollmenge × Soll-Takt / Multiplikator.</summary>
    public static TimeSpan TargetRunTime(long targetQuantity, TimeSpan targetCycle, int multiplier)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(multiplier, 1);
        return TimeSpan.FromTicks(targetCycle.Ticks * targetQuantity / multiplier);
    }
}
