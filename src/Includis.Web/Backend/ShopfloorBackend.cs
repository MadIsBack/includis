using Includis.Application;
using Includis.Calendar;
using Includis.Contracts;
using Includis.Core.Domain;
using Includis.Core.Security;
using Includis.Core.Time;
using Includis.Web.Components.Shared;

namespace Includis.Web.Backend;

/// <summary>
/// Fachseite von Leitstand, Maschinenübersicht und Laufzeiten. Die API reicht Aufrufe hierher durch;
/// Oberflächen sprechen nur über <see cref="IShopfloorApi"/> (im Browser über den HTTP-Client).
/// </summary>
public sealed class ShopfloorBackend(
    IncludisData data,
    MachineStatusService statuses,
    MachineViewBuilder views,
    GroupService groups,
    OrderService orders,
    KpiService kpis,
    DowntimeService downtimes,
    ReasonService reasons,
    TimeProvider time,
    Caller caller) : IShopfloorApi
{
    public Task<SelectionOptions> SelectionAsync(CancellationToken ct = default)
    {
        var tree = groups.Tree();
        var groupOf = tree.Where(n => n.Group.MachineIds.Count > 0)
            .SelectMany(n => n.Group.MachineIds.Select(m => (m, n.Group.Name)))
            .GroupBy(x => x.m)
            .ToDictionary(g => g.Key, g => g.First().Name);
        return Task.FromResult(new SelectionOptions(
            [.. tree.Select(n => new GroupOption(n.Group.Id, n.Group.Name, n.Depth, n.Path))],
            [.. data.Machines.All().OrderBy(m => m.Number).Select(m =>
                new WorkplaceOption(m.Id, m.Number, m.Name, m.Kind == WorkplaceKind.Manual, groupOf.GetValueOrDefault(m.Id)))]));
    }

    public Task<IReadOnlyList<OverviewRow>> OverviewAsync(string selection = Selection.All, CancellationToken ct = default)
    {
        var ids = Resolve(selection).Select(m => m.Id).ToHashSet();
        var tree = groups.Tree();
        var since = time.GetUtcNow().AddDays(-14);
        var lastWorker = data.OrderEvents.Where(e => e.UserId != null && e.Timestamp >= since)
            .GroupBy(e => e.MachineId)
            .ToDictionary(g => g.Key, g => g.MaxBy(e => e.Timestamp)!);
        IReadOnlyList<OverviewRow> rows = [.. views.All(statuses.All().Where(s => ids.Contains(s.Machine.Id))).Select(v =>
        {
            var s = v.Status;
            var o = s.ActiveOrder;
            long good = 0;
            if (o is not null)
            {
                try
                {
                    good = kpis.ForOrder(o.Id).Quantities.Good;
                }
                catch (IncludisException)
                {
                }
            }

            var last = lastWorker.GetValueOrDefault(s.Machine.Id);
            var worker = last?.UserId is { } u && o is not null && last.OrderId == o.Id ? data.Users.Get(u)?.DisplayName : null;
            var others = o is null
                ? []
                : orders.ActiveWorkplaces(o.Id).Where(w => w != s.Machine.Id).Select(w => data.Machines.Get(w)?.Number).OfType<string>().ToList();
            var group = tree.FirstOrDefault(n => n.Group.MachineIds.Contains(s.Machine.Id))?.Group.Name ?? string.Empty;
            return new OverviewRow(
                s.Machine.Id,
                s.Machine.Number,
                s.Machine.Name,
                s.Machine.Kind == WorkplaceKind.Manual,
                group,
                s.IsRunning,
                v.StateLevel,
                v.StateText,
                v.Since,
                o?.Number,
                o is null ? null : data.Articles.Get(o.ArticleId)?.Number,
                others,
                o?.TargetQuantity,
                good,
                s.LastCycleSeconds,
                o?.TargetCycle.TotalSeconds,
                s.CurrentShift?.Oee,
                s.CurrentShift?.EffectiveAvailability,
                s.CurrentShift?.Performance,
                s.CurrentShift?.Produced ?? 0,
                worker,
                [.. v.Issues.Select(i => new IssueDto(i.Level, i.Text))]);
        })];
        return Task.FromResult(rows);
    }

    public Task<RuntimeBoard> RuntimeAsync(string selection = Selection.All, RuntimeWindow window = RuntimeWindow.Last24Hours, CancellationToken ct = default)
    {
        var now = time.GetUtcNow();
        var machines = Resolve(selection);
        var first = machines.FirstOrDefault() ?? data.Machines.All().FirstOrDefault();
        if (first is null)
        {
            return Task.FromResult(new RuntimeBoard(now.AddHours(-24), now, now, TimeZoneInfo.Local.Id, []));
        }

        var tz = data.TimeZoneOf(first);
        var calendar = data.CalendarOf(first);
        var today = calendar.GetProductionDay(now);
        var dayStart = calendar.Model.ProductionDayStart;
        DateTimeOffset At(DateOnly d)
        {
            var local = d.ToDateTime(dayStart);
            return new DateTimeOffset(local, tz.GetUtcOffset(local));
        }

        var (from, to) = window switch
        {
            RuntimeWindow.Shift => calendar.GetShifts(new TimeInterval(now.AddHours(-24), now.AddHours(1))).FirstOrDefault(s => s.Interval.Contains(now)) is { } s
                ? (s.Interval.Start, s.Interval.End)
                : (now.AddHours(-8), now),
            RuntimeWindow.Today => (At(today), At(today.AddDays(1))),
            RuntimeWindow.Yesterday => (At(today.AddDays(-1)), At(today)),
            RuntimeWindow.Week => (At(today.AddDays(-6)), At(today.AddDays(1))),
            RuntimeWindow.Month => (At(today.AddDays(-29)), At(today.AddDays(1))),
            _ => (now.AddHours(-24), now),
        };

        var shown = new TimeInterval(from, to < now ? to : now);
        IReadOnlyList<RuntimeRow> rows = [.. machines.Select(m =>
        {
            var running = orders.RunningIntervals(m, shown);
            var stops = m.Kind == WorkplaceKind.Manual ? [] : downtimes.Stops(m.Id, shown);
            var planned = data.CalendarOf(m).GetPlannedIntervals(shown);
            var off = IntervalSet.Subtract([shown], planned);
            var plannedTime = IntervalSet.TotalDuration(planned);
            var share = plannedTime > TimeSpan.Zero ? IntervalSet.TotalDuration(IntervalSet.Intersect(running, planned)) / plannedTime : (double?)null;
            var stopDtos = stops.Select(Stop).ToList();
            return new RuntimeRow(
                m.Id,
                m.Number,
                m.Name,
                m.Kind == WorkplaceKind.Manual,
                [.. running.Select(Span)],
                stopDtos,
                [.. off.Select(Span)],
                share,
                stopDtos.Count(x => !x.IsShortStop && x.Unbooked));
        })];
        return Task.FromResult(new RuntimeBoard(from, to, now, tz.Id, rows));
    }

    public Task<IReadOnlyList<DowntimeReasonDto>> DowntimeReasonsAsync(IReadOnlyList<Guid> machineIds, CancellationToken ct = default)
    {
        IEnumerable<DowntimeReason>? common = null;
        foreach (var id in machineIds.Distinct())
        {
            var list = reasons.DowntimeReasonsFor(id);
            common = common is null ? list : common.Where(r => list.Any(x => x.Id == r.Id)).ToList();
        }

        IReadOnlyList<DowntimeReasonDto> result = [.. (common ?? []).Select(Reason)];
        return Task.FromResult(result);
    }

    public async Task<BookStopsResult> BookStopsAsync(BookStopsRequest request, CancellationToken ct = default)
    {
        if (request.Stops.Count == 0)
        {
            throw new IncludisException("Keine Stillstände ausgewählt.");
        }

        var reason = data.DowntimeReasons.Get(request.ReasonId) ?? throw new IncludisException("Den Stillstandsgrund gibt es nicht.");
        var machines = request.Stops.Select(s => s.MachineId).Distinct()
            .Select(id => data.Machines.Get(id) ?? throw new IncludisException("Den Arbeitsplatz gibt es nicht."))
            .ToList();
        foreach (var m in machines)
        {
            await caller.RequireAsync(Activities.DowntimeBook, m.PlantId);
            if (!reasons.DowntimeReasonsFor(m.Id).Any(r => r.Id == reason.Id))
            {
                throw new IncludisException($"Der Grund „{reason.Name}“ gilt nicht für {m.Number}.");
            }
        }

        var userId = await caller.UserIdAsync();
        foreach (var s in request.Stops)
        {
            downtimes.Assign(s.MachineId, new TimeInterval(s.Start, s.End), reason.Id, userId);
        }

        var n = request.Stops.Count;
        return new BookStopsResult(n, $"{n} Stillstand{(n == 1 ? string.Empty : "e")} gebucht: {reason.Name}.");
    }

    /// <summary>Auswahl „*“, „group:{id}“ oder Arbeitsplatznummer in Arbeitsplätze auflösen.</summary>
    public List<Machine> Resolve(string? selection) => selection switch
    {
        null or "" or Selection.All => [.. data.Machines.All().OrderBy(m => m.Number)],
        var s when s.StartsWith("group:", StringComparison.Ordinal) && Guid.TryParse(s[6..], out var g) => [.. groups.MachinesOf(g).OrderBy(m => m.Number)],
        var s => [.. data.Machines.All().Where(m => m.Number == s)],
    };

    private static SpanDto Span(TimeInterval i) => new(i.Start, i.End);

    private static StopDto Stop(StopInfo s) => new(
        s.Interval.Start,
        s.Interval.End,
        s.IsShortStop,
        s.Reason is { IsUnbookedDefault: false } r ? r.Id : null,
        s.Reason is { IsUnbookedDefault: false } r2 ? r2.Name : null,
        s.Reason is null || s.Reason.IsUnbookedDefault,
        s.Reason is { IsUnbookedDefault: false, Status: DowntimeStatus.Planned });

    private static DowntimeReasonDto Reason(DowntimeReason r) => new(r.Id, r.Code, r.Name, r.Category, r.Status == DowntimeStatus.Planned);
}
