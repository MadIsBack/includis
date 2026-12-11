using Includis.Application;
using Includis.Core.Domain;
using Includis.Core.Time;

namespace Includis.Web.Components.Shared;

/// <summary>Stufen nach ISA-101: Farbe nur ab Warnung, immer mit Form und Text.</summary>
public enum Level
{
    Normal,
    Info,
    Warning,
    Alarm,
}

/// <summary>Auffälligkeit an einer Maschine.</summary>
public sealed record Issue(Level Level, string Text);

/// <summary>Abschnitt im Zeitstrahl der Schicht.</summary>
public sealed record TimelineSegment(TimeInterval Interval, string Kind, string Title);

/// <summary>Aufbereiteter Zustand einer Maschine für Leitstand und Terminal.</summary>
public sealed record MachineView(
    MachineStatus Status,
    Level StateLevel,
    string StateText,
    string? Since,
    IReadOnlyList<Issue> Issues,
    TimeInterval? Shift,
    IReadOnlyList<TimelineSegment> Timeline)
{
    public Level Level => Issues.Select(i => i.Level).Append(StateLevel).Max();

    public static string Css(Level level) => level switch
    {
        Level.Alarm => "alarm",
        Level.Warning => "warning",
        Level.Info => "info",
        _ => "normal",
    };
}

/// <summary>Baut <see cref="MachineView"/> aus Status, Stillständen und Aufgaben.</summary>
public sealed class MachineViewBuilder(IncludisData data, DowntimeService downtimes, TaskService tasks, TimeProvider time)
{
    public IReadOnlyList<MachineView> All(IEnumerable<MachineStatus> statuses)
    {
        var openTasks = tasks.Open().GroupBy(t => t.MachineId).ToDictionary(g => g.Key, g => g.Count());
        return [.. statuses.Select(s => Build(s, openTasks.GetValueOrDefault(s.Machine.Id)))];
    }

    public MachineView Build(MachineStatus s, int openTasks)
    {
        var now = time.GetUtcNow();
        var tz = data.TimeZoneOf(s.Machine);
        var shift = data.CalendarOf(s.Machine).GetShifts(new TimeInterval(now.AddHours(-24), now.AddHours(24)))
            .Select(x => x.Interval)
            .Cast<TimeInterval?>()
            .FirstOrDefault(i => i!.Value.Start <= now && now < i.Value.End);
        var window = shift is { } sh ? new TimeInterval(sh.Start, now) : new TimeInterval(now.AddHours(-8), now);
        var stops = downtimes.Stops(s.Machine.Id, window);
        var settings = data.Settings;

        var (level, text) = State(s, stops, now, settings);
        var issues = new List<Issue>();
        if (s.LastCycleWithinTolerance == false && s.LastCycleSeconds is { } c && s.ActiveOrder is { } o)
        {
            issues.Add(new Issue(Level.Warning, $"Takt {Fmt.Dec(c, "0.0")} s statt {Fmt.Dec(o.TargetCycle.TotalSeconds, "0.0")} s"));
        }

        if (s.Tool is { } t)
        {
            if (t.Exceeded)
            {
                issues.Add(new Issue(Level.Alarm, $"Werkzeug {t.Tool.Number}: Standmenge überschritten"));
            }
            else if (t.Warning)
            {
                issues.Add(new Issue(Level.Warning, $"Werkzeug {t.Tool.Number} bei {Fmt.Percent(t.Share)} der Standmenge"));
            }
        }

        if (openTasks > 0)
        {
            issues.Add(new Issue(Level.Info, openTasks == 1 ? "1 offene Aufgabe" : $"{openTasks} offene Aufgaben"));
        }

        var since = s.Since is { } since0
            ? $"seit {TimeZoneInfo.ConvertTime(since0, tz):HH:mm} · {Duration(now - since0)}"
            : null;

        return new MachineView(s, level, text, since, issues, shift, Timeline(window, stops));
    }

    private (Level, string) State(MachineStatus s, IReadOnlyList<StopInfo> stops, DateTimeOffset now, SystemSettings settings)
    {
        var order = s.ActiveOrder;
        if (s.IsRunning)
        {
            return order switch
            {
                null => (Level.Info, "Läuft ohne Auftrag"),
                { Status: OrderStatus.Setup } => (Level.Info, "Rüsten"),
                _ => (Level.Normal, "Läuft"),
            };
        }

        if (order is null)
        {
            return (Level.Info, "Kein Auftrag");
        }

        if (order.Status == OrderStatus.Setup)
        {
            return (Level.Info, "Rüsten");
        }

        var current = stops.LastOrDefault(x => x.Interval.End >= now.AddSeconds(-5));
        var duration = s.Since is { } since ? now - since : TimeSpan.Zero;
        if (current?.Reason is { IsUnbookedDefault: false } reason)
        {
            return reason.Status == DowntimeStatus.Planned ? (Level.Info, reason.Name) : (Level.Warning, reason.Name);
        }

        if (duration < s.Machine.ShortStopThreshold)
        {
            return (Level.Normal, "Kurzstopp");
        }

        return settings.UnbookedDowntimeAlertMinutes > 0 && duration.TotalMinutes >= settings.UnbookedDowntimeAlertMinutes
            ? (Level.Alarm, "Steht ohne Grund")
            : (Level.Warning, "Steht ohne Grund");
    }

    private static IReadOnlyList<TimelineSegment> Timeline(TimeInterval window, IReadOnlyList<StopInfo> stops)
    {
        var result = new List<TimelineSegment>();
        var cursor = window.Start;
        foreach (var stop in stops.OrderBy(x => x.Interval.Start))
        {
            if (stop.Interval.Start > cursor)
            {
                result.Add(new TimelineSegment(new TimeInterval(cursor, stop.Interval.Start), "run", "läuft"));
            }

            var kind = stop.IsShortStop ? "stop"
                : stop.Reason is null || stop.Reason.IsUnbookedDefault ? "unbooked"
                : stop.Reason.Status == DowntimeStatus.Planned ? "planned"
                : "stop";
            var title = stop.IsShortStop ? "Kurzstopp" : stop.Reason?.Name ?? "ohne Grund";
            result.Add(new TimelineSegment(stop.Interval, kind, $"{title}, {Duration(stop.Interval.Duration)}"));
            cursor = stop.Interval.End > cursor ? stop.Interval.End : cursor;
        }

        if (cursor < window.End)
        {
            result.Add(new TimelineSegment(new TimeInterval(cursor, window.End), "run", "läuft"));
        }

        return result;
    }

    public static string Duration(TimeSpan d) =>
        d.TotalMinutes < 1 ? $"{(int)d.TotalSeconds} s"
        : d.TotalHours < 1 ? $"{(int)d.TotalMinutes} min"
        : $"{(int)d.TotalHours} h {d.Minutes:00} min";
}
