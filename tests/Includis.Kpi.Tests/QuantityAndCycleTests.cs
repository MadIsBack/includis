namespace Includis.Kpi.Tests;

public class QuantityAndCycleTests
{
    [Fact]
    public void Produziert_ist_Takte_mal_Multiplikator()
    {
        var q = QuantityCalculator.Calculate(new OrderQuantities(500, 4, TimeSpan.FromSeconds(10), 3000), ScrapMode.Booked);

        Assert.Equal(2000, q.Produced);
    }

    [Fact]
    public void Ausschuss_gebucht_und_Gut_ohne_Meldung()
    {
        var q = QuantityCalculator.Calculate(
            new OrderQuantities(500, 4, TimeSpan.FromSeconds(10), 3000) { BookedScrap = 50, WorkInProgress = 150 },
            ScrapMode.Booked);

        Assert.Equal(50, q.Scrap);
        Assert.Equal(150, q.WorkInProgress);
        Assert.Equal(1800, q.Good);
        Assert.Equal(1200, q.Remaining);
        Assert.Equal(0.025, q.ScrapRate!.Value, 6);
    }

    [Fact]
    public void Ausschuss_berechnet_aus_gemeldeter_Gutmenge()
    {
        var q = QuantityCalculator.Calculate(
            new OrderQuantities(500, 4, TimeSpan.FromSeconds(10), 3000) { ReportedGood = 1900 },
            ScrapMode.ProducedMinusReportedGood);

        Assert.Equal(100, q.Scrap);
        Assert.Equal(1900, q.Good);
        Assert.Equal(0, q.WorkInProgress);
    }

    [Fact]
    public void Umlauf_bei_gemeldeter_Gutmenge_und_gebuchtem_Ausschuss()
    {
        var q = QuantityCalculator.Calculate(
            new OrderQuantities(500, 4, TimeSpan.FromSeconds(10), 3000) { ReportedGood = 1700, BookedScrap = 100 },
            ScrapMode.Booked);

        Assert.Equal(200, q.WorkInProgress);
    }

    [Fact]
    public void Anfahrausschuss_aus_Takten_im_Ruesten()
    {
        var q = QuantityCalculator.Calculate(
            new OrderQuantities(500, 4, TimeSpan.FromSeconds(10), 3000) { SetupStrokes = 5 },
            ScrapMode.Booked);

        Assert.Equal(20, q.StartupScrap);
        Assert.Equal(2000, q.Produced);
    }

    [Fact]
    public void Gute_Anfahrteile_in_die_Produktion_uebernehmen()
    {
        var q = QuantityCalculator.Calculate(
            new OrderQuantities(500, 4, TimeSpan.FromSeconds(10), 3000) { SetupStrokes = 5, TransferredSetupParts = 12, BookedScrap = 50 },
            ScrapMode.Booked);

        Assert.Equal(8, q.StartupScrap);
        Assert.Equal(2012, q.Produced);
        Assert.Equal(1962, q.Good);
    }

    [Fact]
    public void Mehr_Anfahrteile_uebernehmen_als_gezaehlt_ist_ein_Fehler()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => QuantityCalculator.Calculate(
            new OrderQuantities(500, 4, TimeSpan.FromSeconds(10), 3000) { SetupStrokes = 5, TransferredSetupParts = 21 },
            ScrapMode.Booked));
    }

    [Fact]
    public void Solllaufzeit()
    {
        // 6.000 Teile × 12 s / Multiplikator 2 = 36.000 s = 600 min
        var t = QuantityCalculator.TargetRunTime(6000, TimeSpan.FromSeconds(12), 2);

        Assert.Equal(TimeSpan.FromMinutes(600), t);
    }

    [Fact]
    public void Taktzeit_Groessen()
    {
        var stats = CycleStatistics.From(
            [TimeSpan.FromSeconds(11), TimeSpan.FromSeconds(13), TimeSpan.FromSeconds(15)],
            TimeSpan.FromSeconds(12),
            multiplier: 2,
            toleranceMinusPercent: 10,
            tolerancePlusPercent: 10);

        Assert.Equal(TimeSpan.FromSeconds(13), stats.AverageCycle);
        Assert.Equal(TimeSpan.FromSeconds(15), stats.LastCycle);
        Assert.Equal(5.0, stats.TargetStrokesPerMinute, 6);
        Assert.Equal(600.0, stats.TargetOutputPerHour, 6);
        Assert.Equal(3600.0 / 13 * 2, stats.ActualOutputPerHour!.Value, 6);
        Assert.False(stats.LastCycleWithinTolerance);
    }
}
