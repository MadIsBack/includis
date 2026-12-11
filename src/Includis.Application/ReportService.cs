using System.Globalization;
using System.Net;
using System.Text;
using Includis.Core.Domain;
using Includis.Core.Time;
using Includis.Kpi;

namespace Includis.Application;

/// <summary>Fertiger Bericht: Betreff, HTML für die Mail, Text-Fassung und CSV-Anhänge.</summary>
public sealed record ReportContent(string Subject, string Html, string Text, IReadOnlyList<MailAttachment> Attachments, TimeInterval Period);

/// <summary>
/// Berichte (OEE, Stillstände, Aufträge, Ausschuss, Energie) für einen Zeitraum, als HTML-Mail mit CSV-Anhängen.
/// Berichtsabos werden nach Zeitplan versandt (nach jeder Schicht, täglich, wöchentlich, monatlich).
/// </summary>
public sealed class ReportService(
    IncludisData data,
    GroupService groups,
    KpiService kpis,
    DowntimeService downtimes,
    EnergyService energy,
    OrderService orders,
    IMailSender mail,
    TimeProvider time)
{
    private static readonly CultureInfo De = CultureInfo.GetCultureInfo("de-DE");

    public static string KindName(ReportKind k) => k switch
    {
        ReportKind.Oee => "OEE und Kennzahlen",
        ReportKind.Downtimes => "Stillstände",
        ReportKind.Orders => "Aufträge",
        ReportKind.Scrap => "Ausschuss",
        _ => "Energie",
    };

    public static string PeriodName(ReportPeriod p) => p switch
    {
        ReportPeriod.LastShift => "letzte Schicht",
        ReportPeriod.Yesterday => "gestern",
        ReportPeriod.LastWeek => "letzte Woche",
        _ => "letzter Monat",
    };

    public static string ScheduleName(ReportSchedule s) => s switch
    {
        ReportSchedule.AfterShift => "nach jeder Schicht",
        ReportSchedule.Daily => "täglich",
        ReportSchedule.Weekly => "wöchentlich",
        _ => "monatlich",
    };

    /// <summary>Zuletzt abgeschlossener Berichtszeitraum (nach Kalender der ersten Maschine bzw. des Werks).</summary>
    public TimeInterval PeriodFor(ReportSubscription sub, DateTimeOffset now)
    {
        var machine = groups.Resolve(sub.MachineIds, sub.GroupIds).FirstOrDefault() ?? data.Machines.All().FirstOrDefault()
            ?? throw new IncludisException("Es gibt noch keine Maschinen.");
        var calendar = data.CalendarOf(machine);
        var today = calendar.GetProductionDay(now);
        TimeInterval Days(DateOnly from, DateOnly toExclusive) => new(DayStart(machine, from), DayStart(machine, toExclusive));

        return sub.Period switch
        {
            ReportPeriod.LastShift => calendar.GetShifts(new TimeInterval(now.AddDays(-3), now))
                .Where(s => s.Interval.End <= now).Select(s => s.Interval).LastOrDefault() is { } last && last.Duration > TimeSpan.Zero
                    ? last
                    : Days(today.AddDays(-1), today),
            ReportPeriod.Yesterday => Days(today.AddDays(-1), today),
            ReportPeriod.LastWeek => Days(Monday(today).AddDays(-7), Monday(today)),
            _ => Days(new DateOnly(today.Year, today.Month, 1).AddMonths(-1), new DateOnly(today.Year, today.Month, 1)),
        };
    }

    /// <summary>Letzter planmäßiger Versandzeitpunkt bis jetzt.</summary>
    public DateTimeOffset LastScheduled(ReportSubscription sub, DateTimeOffset now)
    {
        var machine = groups.Resolve(sub.MachineIds, sub.GroupIds).FirstOrDefault() ?? data.Machines.All().First();
        var tz = data.TimeZoneOf(machine);
        var local = TimeZoneInfo.ConvertTime(now, tz);
        var date = DateOnly.FromDateTime(local.DateTime);
        DateTimeOffset At(DateOnly d)
        {
            var dt = d.ToDateTime(sub.SendAt);
            return new DateTimeOffset(dt, tz.GetUtcOffset(dt));
        }

        switch (sub.Schedule)
        {
            case ReportSchedule.AfterShift:
                var shiftEnd = data.CalendarOf(machine).GetShifts(new TimeInterval(now.AddDays(-2), now))
                    .Select(s => s.Interval.End).Where(e => e.AddMinutes(5) <= now).DefaultIfEmpty(now.AddYears(-1)).Max();
                return shiftEnd.AddMinutes(5);
            case ReportSchedule.Weekly:
                var back = ((int)date.DayOfWeek - (int)sub.WeekDay + 7) % 7;
                var weekly = At(date.AddDays(-back));
                return weekly <= now ? weekly : At(date.AddDays(-back - 7));
            case ReportSchedule.Monthly:
                var monthly = At(new DateOnly(date.Year, date.Month, 1));
                return monthly <= now ? monthly : At(new DateOnly(date.Year, date.Month, 1).AddMonths(-1));
            default:
                var daily = At(date);
                return daily <= now ? daily : At(date.AddDays(-1));
        }
    }

    public bool IsDue(ReportSubscription sub, DateTimeOffset now) =>
        sub.Enabled && sub.Recipients.Count > 0 && (sub.LastSentAt ?? DateTimeOffset.MinValue) < LastScheduled(sub, now);

    /// <summary>Versendet alle fälligen Abos. Wird jede Minute aufgerufen.</summary>
    public async Task<int> SendDueAsync(CancellationToken cancellationToken)
    {
        if (!mail.IsConfigured)
        {
            return 0;
        }

        var now = time.GetUtcNow();
        var sent = 0;
        foreach (var sub in data.Reports.All().Where(s => IsDue(s, now)).ToList())
        {
            if (await SendAsync(sub, cancellationToken))
            {
                sent++;
            }
        }

        return sent;
    }

    /// <summary>Versendet ein Abo sofort (Schaltfläche „Jetzt senden“).</summary>
    public async Task<bool> SendAsync(ReportSubscription sub, CancellationToken cancellationToken)
    {
        string? error = null;
        try
        {
            if (!mail.IsConfigured)
            {
                throw new IncludisException("Kein SMTP-Server eingerichtet (Includis:Smtp in appsettings.json).");
            }

            if (sub.Recipients.Count == 0)
            {
                throw new IncludisException("Das Abo hat keine Empfänger.");
            }

            var report = Build(sub, PeriodFor(sub, time.GetUtcNow()));
            await mail.SendAsync(new MailMessageData(sub.Recipients, report.Subject, report.Text)
            {
                HtmlBody = report.Html,
                Attachments = sub.AttachCsv ? report.Attachments : [],
            }, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            error = ex.Message;
        }

        data.Reports.Save(sub with { LastSentAt = time.GetUtcNow() });
        data.NotificationLog.Save(new NotificationLogEntry(Guid.NewGuid(), time.GetUtcNow(), $"Bericht „{sub.Name}“ (E-Mail)",
            string.Join(", ", sub.Recipients), sub.Name, error is null) { Error = error });
        return error is null;
    }

    /// <summary>Baut den Bericht für einen Zeitraum.</summary>
    public ReportContent Build(ReportSubscription sub, TimeInterval period)
    {
        var machines = groups.Resolve(sub.MachineIds, sub.GroupIds);
        var tz = machines.Count > 0 ? data.TimeZoneOf(machines[0]) : TimeZoneInfo.Local;
        var from = TimeZoneInfo.ConvertTime(period.Start, tz);
        var to = TimeZoneInfo.ConvertTime(period.End, tz);
        var scope = sub.MachineIds.Count == 0 && sub.GroupIds.Count == 0
            ? "alle Maschinen"
            : string.Join(", ", sub.GroupIds.Select(groups.Path).Concat(sub.MachineIds.Select(m => data.Machines.Get(m)?.Number ?? "?")));
        var subject = $"INCLUDIS {sub.Name}: {from:dd.MM.yyyy HH:mm} – {to:dd.MM.yyyy HH:mm}";

        var html = new StringBuilder();
        var text = new StringBuilder();
        var attachments = new List<MailAttachment>();
        html.Append("<div style=\"font-family:Segoe UI,Arial,sans-serif;font-size:14px;color:#242424;max-width:900px\">");
        html.Append($"<h1 style=\"font-size:22px;margin:0 0 4px\">{E(sub.Name)}</h1>");
        html.Append($"<p style=\"color:#616161;margin:0 0 16px\">{from:dd.MM.yyyy HH:mm} bis {to:dd.MM.yyyy HH:mm} · {E(scope)} · {machines.Count} Arbeitsplätze</p>");
        text.AppendLine(subject).AppendLine(scope).AppendLine();

        foreach (var kind in sub.Kinds.Distinct())
        {
            var (headers, rows, numeric, summary) = Table(kind, machines, period, tz);
            html.Append($"<h2 style=\"font-size:17px;margin:24px 0 8px\">{E(KindName(kind))}</h2>");
            if (summary is not null)
            {
                html.Append($"<p style=\"margin:0 0 8px\">{E(summary)}</p>");
                text.AppendLine($"{KindName(kind)}: {summary}");
            }

            html.Append(HtmlTable(headers, rows, numeric));
            attachments.Add(new MailAttachment($"{FileName(kind)}_{from:yyyy-MM-dd}.csv", "text/csv",
                Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(Csv(headers, rows))).ToArray()));
        }

        html.Append("<p style=\"color:#707070;font-size:12px;margin-top:24px\">Automatisch erzeugt von INCLUDIS 10.1. Kennzahlen nach INCLUDIS-Definition; Details in den CSV-Anhängen.</p></div>");
        return new ReportContent(subject, html.ToString(), text.ToString(), attachments, period);
    }

    private (string[] Headers, List<string[]> Rows, bool[] Numeric, string? Summary) Table(ReportKind kind, IReadOnlyList<Machine> machines, TimeInterval period, TimeZoneInfo tz)
    {
        switch (kind)
        {
            case ReportKind.Oee:
            {
                var results = machines.Select(m => (m, r: kpis.Calculate(m.Id, period))).ToList();
                var total = KpiAggregate.Combine([.. results.Select(x => x.r)]);
                var rows = results.Select(x => new[]
                {
                    x.m.Number, x.m.Name, H(x.r.PlannedCapacity), H(x.r.ActualRunTime), H(x.r.UnbookedDowntime),
                    P(x.r.EffectiveAvailability), P(x.r.Performance), P(x.r.Quality), P(x.r.Oee), N(x.r.Good), N(x.r.Scrap),
                }).ToList();
                rows.Add(["Summe", string.Empty, H(total.PlannedCapacity), H(total.ActualRunTime), H(total.UnbookedDowntime),
                    P(total.EffectiveAvailability), P(total.Performance), P(total.Quality), P(total.Oee), N(total.Good), N(total.Scrap)]);
                return (["Maschine", "Name", "Plankapazität h", "Laufzeit h", "Ungebucht h", "Verfügbarkeit", "Leistung", "Qualität", "OEE", "Gut", "Ausschuss"],
                    rows, [false, false, true, true, true, true, true, true, true, true, true],
                    $"OEE {P(total.Oee)} (Verfügbarkeit {P(total.EffectiveAvailability)}, Leistung {P(total.Performance)}, Qualität {P(total.Quality)}), {N(total.Good)} Gutteile.");
            }

            case ReportKind.Downtimes:
            {
                var stops = machines.SelectMany(m => downtimes.Stops(m.Id, period).Where(s => !s.IsShortStop).Select(s => (m, s))).ToList();
                var byReason = stops.GroupBy(x => x.s.Reason?.Name ?? "ohne Grund")
                    .Select(g => (Reason: g.Key, Count: g.Count(), Hours: g.Sum(x => x.s.Interval.Duration.TotalHours),
                        Machines: string.Join(", ", g.Select(x => x.m.Number).Distinct().Order())))
                    .OrderByDescending(x => x.Hours)
                    .ToList();
                var total = byReason.Sum(x => x.Hours);
                var rows = byReason.Select(x => new[] { x.Reason, x.Count.ToString(De), x.Hours.ToString("N1", De), P(total > 0 ? x.Hours / total : null), x.Machines }).ToList();
                var top = byReason.FirstOrDefault();
                return (["Grund", "Anzahl", "Stunden", "Anteil", "Maschinen"], rows, [false, true, true, true, false],
                    top.Reason is null ? "Keine Stillstände über der Kurzstillstand-Schwelle." : $"{total.ToString("N1", De)} h Stillstand, größter Anteil: {top.Reason} ({top.Hours.ToString("N1", De)} h).");
            }

            case ReportKind.Orders:
            {
                var ids = machines.Select(m => m.Id).ToHashSet();
                var touched = data.OrderEvents.Where(e => ids.Contains(e.MachineId) && e.Timestamp >= period.Start && e.Timestamp < period.End)
                    .Select(e => e.OrderId).Distinct()
                    .Select(id => data.Orders.Get(id)).OfType<ProductionOrder>()
                    .OrderBy(o => o.Number).ToList();
                var rows = touched.Select(o =>
                {
                    var k = kpis.ForOrder(o.Id);
                    var seg = orders.Segments(o.Id);
                    return new[]
                    {
                        o.Number, data.Articles.Get(o.ArticleId)?.Number ?? "?", string.Join(", ", seg.Select(s => data.Machines.Get(s.MachineId)?.Number).Distinct()),
                        StatusName(o.Status), N(o.TargetQuantity), N(k.Quantities.Good), N(k.Quantities.Scrap),
                        seg.Count > 0 ? L(seg.Min(s => s.Interval.Start), tz) : string.Empty,
                        o.Status == OrderStatus.Finished && seg.Count > 0 ? L(seg.Max(s => s.Interval.End), tz) : string.Empty,
                    };
                }).ToList();
                return (["Auftrag", "Artikel", "Arbeitsplätze", "Status", "Soll", "Gut", "Ausschuss", "Beginn", "Ende"], rows,
                    [false, false, false, false, true, true, true, false, false],
                    $"{touched.Count} Aufträge bearbeitet, davon {touched.Count(o => o.Status == OrderStatus.Finished)} beendet.");
            }

            case ReportKind.Scrap:
            {
                var ids = machines.Select(m => m.Id).ToHashSet();
                var bookings = data.ScrapBookings.Where(b => ids.Contains(b.MachineId) && b.Timestamp >= period.Start && b.Timestamp < period.End).ToList();
                var rows = bookings.GroupBy(b => (b.ReasonId, b.MachineId))
                    .Select(g => new[] { g.Key.ReasonId is { } r ? data.ScrapReasons.Get(r)?.Name ?? "?" : "ohne Grund", data.Machines.Get(g.Key.MachineId)?.Number ?? "?", N(g.Sum(b => b.Quantity)) })
                    .OrderByDescending(r => long.Parse(r[2].Replace(".", string.Empty, StringComparison.Ordinal), De))
                    .ToList();
                return (["Grund", "Maschine", "Teile"], rows, [false, false, true], $"{N(bookings.Sum(b => b.Quantity))} Teile Ausschuss gebucht.");
            }

            default:
            {
                var results = machines.Select(m => (m, r: energy.Consumption(m.Id, period))).Where(x => x.r.TotalKwh > 0).ToList();
                var total = energy.Combine(results.Select(x => x.r));
                var rows = results.Select(x => new[]
                {
                    x.m.Number, x.r.TotalKwh.ToString("N1", De), x.r.ProductiveKwh.ToString("N1", De), x.r.StandbyKwh.ToString("N1", De),
                    x.r.KwhPerGoodPart is { } k ? (k * 1000).ToString("N1", De) : "–",
                }).ToList();
                return (["Maschine", "Gesamt kWh", "Produktion kWh", "Stillstand kWh", "Wh je Gutteil"], rows, [false, true, true, true, true],
                    $"{total.TotalKwh.ToString("N0", De)} kWh, davon {total.StandbyKwh.ToString("N0", De)} kWh im Stillstand.");
            }
        }
    }

    private static string HtmlTable(string[] headers, List<string[]> rows, bool[] numeric)
    {
        if (rows.Count == 0)
        {
            return "<p style=\"color:#616161\">Keine Daten im Zeitraum.</p>";
        }

        var sb = new StringBuilder("<table style=\"border-collapse:collapse;width:100%;font-size:13px\"><thead><tr>");
        for (var i = 0; i < headers.Length; i++)
        {
            sb.Append($"<th style=\"text-align:{(numeric[i] ? "right" : "left")};padding:6px 8px;border-bottom:1px solid #d1d1d1;color:#424242;font-weight:600\">{E(headers[i])}</th>");
        }

        sb.Append("</tr></thead><tbody>");
        foreach (var row in rows)
        {
            var isTotal = row[0] == "Summe";
            sb.Append(isTotal ? "<tr style=\"font-weight:600;background:#f5f5f5\">" : "<tr>");
            for (var i = 0; i < row.Length; i++)
            {
                sb.Append($"<td style=\"text-align:{(numeric[i] ? "right" : "left")};padding:6px 8px;border-bottom:1px solid #ebebeb\">{E(row[i])}</td>");
            }

            sb.Append("</tr>");
        }

        return sb.Append("</tbody></table>").ToString();
    }

    private static string Csv(string[] headers, List<string[]> rows)
    {
        static string Q(string v) => v.Contains(';') || v.Contains('"') ? $"\"{v.Replace("\"", "\"\"")}\"" : v;
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(';', headers.Select(Q)));
        foreach (var r in rows)
        {
            sb.AppendLine(string.Join(';', r.Select(Q)));
        }

        return sb.ToString();
    }

    private static string FileName(ReportKind k) => k switch
    {
        ReportKind.Oee => "kennzahlen",
        ReportKind.Downtimes => "stillstaende",
        ReportKind.Orders => "auftraege",
        ReportKind.Scrap => "ausschuss",
        _ => "energie",
    };

    private static string StatusName(OrderStatus s) => s switch
    {
        OrderStatus.Created => "angelegt",
        OrderStatus.Setup => "Rüsten",
        OrderStatus.Production => "Produktion",
        OrderStatus.Interrupted => "unterbrochen",
        OrderStatus.Teardown => "Abrüsten",
        _ => "beendet",
    };

    private DateTimeOffset DayStart(Machine machine, DateOnly day)
    {
        var tz = data.TimeZoneOf(machine);
        var local = day.ToDateTime(data.CalendarOf(machine).Model.ProductionDayStart);
        return new DateTimeOffset(local, tz.GetUtcOffset(local));
    }

    private static DateOnly Monday(DateOnly d) => d.AddDays(-(((int)d.DayOfWeek + 6) % 7));

    private static string E(string s) => WebUtility.HtmlEncode(s);

    private static string H(TimeSpan t) => t.TotalHours.ToString("N1", De);

    private static string P(double? v) => v is { } x ? (x * 100).ToString("N1", De) + " %" : "–";

    private static string N(long v) => v.ToString("N0", De);

    private static string L(DateTimeOffset t, TimeZoneInfo tz) => TimeZoneInfo.ConvertTime(t, tz).ToString("dd.MM. HH:mm", De);
}
