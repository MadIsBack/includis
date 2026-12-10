using Includis.Core.Domain;
using static Includis.Kpi.Tests.TestTime;

namespace Includis.Kpi.Tests;

public class KpiCalculatorTests
{
    private static readonly DowntimeReason Setup = new(Guid.NewGuid(), "RUE", "Rüsten", DowntimeStatus.Planned);
    private static readonly DowntimeReason Failure = new(Guid.NewGuid(), "STOE", "Störung", DowntimeStatus.Unplanned);
    private static readonly DowntimeReason OrderShortage = new(Guid.NewGuid(), "AM", "Auftragsmangel", DowntimeStatus.Unplanned) { IsOrderShortage = true };
    private static readonly DowntimeReason Unbooked = new(Guid.NewGuid(), "UNG", "Ungebucht", DowntimeStatus.Unplanned) { IsUnbookedDefault = true };

    private static readonly Dictionary<Guid, DowntimeReason> Reasons = new[] { Setup, Failure, OrderShortage, Unbooked }.ToDictionary(r => r.Id);

    private static MachineKpiInput Shift(
        IReadOnlyList<Core.Time.TimeInterval> running,
        IReadOnlyList<DowntimeBooking> downtimes,
        params ProductionSlice[] production) =>
        new(Hours(6, 14), [Hours(6, 14)], running, downtimes, Reasons, production);

    [Fact]
    public void Beispiel_aus_der_Definition_Verfuegbarkeit()
    {
        // Schicht 8 h, Laufzeit 4 h, Stillstand 4 h (davon 2 h geplantes Rüsten, 2 h ungeplant).
        var result = KpiCalculator.Calculate(Shift(
            [Hours(6, 10)],
            [new DowntimeBooking(Hours(10, 12), Setup.Id), new DowntimeBooking(Hours(12, 14), Failure.Id)]));

        Assert.Equal(0.5, result.MachineAvailability!.Value, 6);
        Assert.Equal(4.0 / 6.0, result.EffectiveAvailability!.Value, 6);
        Assert.Equal(TimeSpan.FromHours(6), result.TargetRunTime);
        Assert.Equal(TimeSpan.FromHours(2), result.PlannedDowntime);
    }

    [Fact]
    public void Ungebuchter_Stillstand_senkt_die_Verfuegbarkeit()
    {
        var result = KpiCalculator.Calculate(Shift([Hours(6, 12)], []));

        Assert.Equal(TimeSpan.FromHours(2), result.UnbookedDowntime);
        Assert.Equal(0.75, result.EffectiveAvailability!.Value, 6);
    }

    [Fact]
    public void Standardgrund_fuer_ungebuchte_Stillstaende_zaehlt_als_ungebucht()
    {
        var result = KpiCalculator.Calculate(Shift([Hours(6, 12)], [new DowntimeBooking(Hours(12, 14), Unbooked.Id)]));

        Assert.Equal(TimeSpan.FromHours(2), result.UnbookedDowntime);
        Assert.Equal(0.75, result.EffectiveAvailability!.Value, 6);
    }

    [Fact]
    public void Leistung_rechnet_mit_Soll_Takt_und_Multiplikator()
    {
        // 4 h Laufzeit, 1.000 Takte × 2 = 2.000 Teile, Soll-Takt 12 s je Takt
        // => theoretische Laufzeit 2.000 × 12 s / 2 = 12.000 s = 3 h 20 min => Leistung 83,3 %.
        var result = KpiCalculator.Calculate(Shift(
            [Hours(6, 10)],
            [new DowntimeBooking(Hours(10, 14), Setup.Id)],
            new ProductionSlice(new OrderQuantities(1000, 2, TimeSpan.FromSeconds(12), 5000))));

        Assert.Equal(2000, result.Produced);
        Assert.Equal(TimeSpan.FromSeconds(12000), result.TheoreticalRunTime);
        Assert.Equal(12000.0 / 14400.0, result.Performance!.Value, 6);
    }

    [Fact]
    public void Stillstaende_beeinflussen_die_Leistung_nicht()
    {
        var slice = new ProductionSlice(new OrderQuantities(1000, 2, TimeSpan.FromSeconds(12), 5000));
        var ohneStillstand = KpiCalculator.Calculate(Shift([Hours(6, 10)], [new DowntimeBooking(Hours(10, 14), Setup.Id)], slice));
        var mitStillstand = KpiCalculator.Calculate(Shift([Hours(6, 8), Hours(9, 11)], [new DowntimeBooking(Hours(11, 14), Failure.Id)], slice));

        Assert.Equal(ohneStillstand.Performance!.Value, mitStillstand.Performance!.Value, 9);
        Assert.True(mitStillstand.EffectiveAvailability < ohneStillstand.EffectiveAvailability);
    }

    [Fact]
    public void Qualitaet_und_OEE()
    {
        var result = KpiCalculator.Calculate(Shift(
            [Hours(6, 10)],
            [new DowntimeBooking(Hours(10, 12), Setup.Id), new DowntimeBooking(Hours(12, 14), Failure.Id)],
            new ProductionSlice(new OrderQuantities(1000, 2, TimeSpan.FromSeconds(12), 5000) { BookedScrap = 40 })));

        Assert.Equal(1960, result.Good);
        Assert.Equal(0.98, result.Quality!.Value, 6);
        Assert.Equal(0.02, result.ScrapRate!.Value, 6);
        var expected = (4.0 / 6.0) * (12000.0 / 14400.0) * 0.98;
        Assert.Equal(expected, result.Oee!.Value, 6);
    }

    [Fact]
    public void Auslastung_ueber_Auftragsmangel()
    {
        var result = KpiCalculator.Calculate(Shift([Hours(6, 13)], [new DowntimeBooking(Hours(13, 14), OrderShortage.Id)]));

        Assert.Equal(TimeSpan.FromHours(1), result.OrderShortage);
        Assert.Equal(7.0 / 8.0, result.Utilization!.Value, 6);
    }

    [Fact]
    public void Buchung_waehrend_die_Maschine_laeuft_ist_kein_Stillstand()
    {
        // Rüsten gebucht 9–11, aber die Maschine lief bis 10: nur 10–11 ist geplanter Stillstand.
        var result = KpiCalculator.Calculate(Shift([Hours(6, 10), Hours(11, 14)], [new DowntimeBooking(Hours(9, 11), Setup.Id)]));

        Assert.Equal(TimeSpan.FromHours(1), result.PlannedDowntime);
        Assert.Equal(1.0, result.EffectiveAvailability!.Value, 6);
    }

    [Fact]
    public void Ohne_Plankapazitaet_und_ohne_Laufzeit_keine_effektive_Verfuegbarkeit()
    {
        var input = new MachineKpiInput(Hours(6, 14), [], [], [], Reasons, []);
        var result = KpiCalculator.Calculate(input);

        Assert.Null(result.EffectiveAvailability);
        Assert.Equal(0.0, result.MachineAvailability!.Value, 6);
        Assert.Null(result.Oee);
    }

    [Fact]
    public void Laufzeit_ausserhalb_der_Schicht_erweitert_die_Plankapazitaet()
    {
        // Schicht 6–14, die Maschine läuft 12–16 (2 h Überstunde ohne Kalendereintrag).
        var input = new MachineKpiInput(Hours(6, 18), [Hours(6, 14)], [Hours(6, 10), Hours(12, 16)], [], Reasons, []);
        var result = KpiCalculator.Calculate(input);

        Assert.Equal(TimeSpan.FromHours(10), result.PlannedCapacity);
        Assert.Equal(TimeSpan.FromHours(2), result.RunTimeOutsideCalendar);
        Assert.Equal(TimeSpan.FromHours(8), result.ActualRunTime);
        Assert.Equal(0.8, result.EffectiveAvailability!.Value, 6);
        Assert.Equal(TimeSpan.FromHours(2), result.UnbookedDowntime);
    }
}
