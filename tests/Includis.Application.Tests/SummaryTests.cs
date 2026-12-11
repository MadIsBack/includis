using Includis.Calendar;
using Includis.Core.Domain;
using Includis.Data;

namespace Includis.Application.Tests;

/// <summary>Verdichtung (Ebene 2) in der Datenbank; läuft nur mit INCLUDIS_TEST_DB.</summary>
public class SummaryTests
{
    [Fact]
    public void Abschnitte_enden_an_Auftragswechsel_Betriebsart_und_Schichtgrenze_ausserhalb_des_Rasters()
    {
        var f = new Fixture();
        if (TestDatabase.ContextsOf(f.Data) is not { } contexts)
        {
            return; // nur gegen eine echte Datenbank
        }

        // Kalender des Kunden: Frühschicht 06:10–14:10 (nicht im Viertelstundenraster).
        var calendar = f.Data.Calendars.All().Single(c => c.PlantId == f.Machine.PlantId);
        f.Data.Calendars.Save(calendar with
        {
            Shifts = [new ShiftEntry("Früh", new TimeOnly(6, 10), new TimeOnly(14, 10)), new ShiftEntry("Spät", new TimeOnly(14, 10), new TimeOnly(22, 10)), new ShiftEntry("Nacht", new TimeOnly(22, 10), new TimeOnly(6, 10))],
        });

        f.Time.Now = f.At(13.5);
        f.Orders.Transition(f.Order.Id, OrderStatus.Production, null); // 13:30
        f.Time.Now = f.At(13.75);
        f.Orders.Modes.Start(f.Machine.Id, MachineModeKind.Optimization, f.Order.Id, null, null); // 13:45
        f.Time.Now = f.At(13).AddMinutes(52);
        f.Orders.Modes.End(f.Machine.Id, null); // 13:52
        f.Time.Now = f.At(14.5);
        f.Run(f.At(13.25), f.At(14.5)); // Hübe ab 13:15, also auch ohne Auftrag

        using var db = contexts.CreateDbContext();
        var rows = db.ProductionSummaries.OrderBy(r => r.PeriodStart).ToList();
        var starts = rows.Select(r => r.PeriodStart.ToUniversalTime().ToString("HH:mm")).Distinct().ToList();

        Assert.Contains("13:52", starts); // Ende Optimieren
        Assert.Contains("14:10", starts); // Schichtgrenze außerhalb des Rasters
        Assert.Contains(rows, r => r.Kind == SummaryKind.NoOrder && r.PeriodStart == f.At(13.25));
        Assert.Contains(rows, r => r.Kind == SummaryKind.Optimization && r.PeriodStart == f.At(13.75) && r.PeriodEnd == f.At(13).AddMinutes(52));
        Assert.All(rows, r => Assert.True(r.PeriodEnd > r.PeriodStart));
        Assert.DoesNotContain(rows, r => r.PeriodStart < f.At(14).AddMinutes(10) && r.PeriodEnd > f.At(14).AddMinutes(10));

        // Teile je Auftrag aus der Verdichtung = Kennzahlen.
        var parts = rows.Where(r => r.OrderId == f.Order.Id && r.Kind is SummaryKind.Production or SummaryKind.Optimization).Sum(r => r.Parts);
        Assert.Equal(f.Kpis.ForOrder(f.Order.Id).Quantities.Produced, parts);
    }
}
