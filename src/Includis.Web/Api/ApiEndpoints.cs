using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Includis.Application;
using Includis.Calendar;
using Includis.Core.Domain;
using Includis.Core.Security;
using Includis.Core.Time;
using Includis.Kpi;
using Includis.Web.Setup;

namespace Includis.Web.Api;

public sealed record SignalDto(DateTimeOffset Timestamp, SignalKind Kind, double Value, string? Channel = null);

public sealed record SignalBatch(string Machine, List<SignalDto> Signals);

public sealed record QuantityRequest(string Machine, long Quantity, string? Rfid = null, string? PersonnelNumber = null);

public sealed record TransitionRequest(OrderStatus Status, string? Rfid, Guid? ReasonId, string? PersonnelNumber = null, string? Machine = null);

/// <summary>Rüstzustand setzen: montierte Werkzeuge (Nummern) und je Auftrag/Werkzeug die laufenden Kavitäten.</summary>
public sealed record SetupRequest(IReadOnlyList<string> Tools, IReadOnlyList<SetupOutputRequest> Outputs, string? Rfid = null, string? PersonnelNumber = null);

public sealed record SetupOutputRequest(string Order, string? Tool, int Cavities);

/// <summary>Betriebsart starten: Optimieren (Auftrag Pflicht) oder Mustern (Auftrag optional).</summary>
public sealed record ModeRequest(MachineModeKind Kind, string? Order = null, Guid? ReasonId = null, int? Cavities = null, string? Note = null, string? Rfid = null, string? PersonnelNumber = null);

public sealed record AssignStopRequest(DateTimeOffset Start, DateTimeOffset End, Guid ReasonId, string? Rfid, string? PersonnelNumber = null);

public sealed record CreateTaskRequest(string Machine, string Title, string? Details);

public sealed record CompleteTaskRequest(string? Note);

public sealed record MoveRequest(string Machine, int Position);

public sealed record ScrapRequest(long Quantity, Guid? ReasonId, string? Rfid, string? PersonnelNumber = null);

/// <summary>
/// REST-API für Edge-Collector, ERP, Kunden-Dashboards und Partner. Zugriff mit angemeldetem Benutzer
/// oder mit API-Schlüssel (Header „X-Api-Key“ oder „Authorization: Bearer …“).
/// </summary>
public static class ApiEndpoints
{
    public static void MapIncludisApi(this WebApplication app)
    {
        var api = app.MapGroup("/api").AddEndpointFilter(RequireUserOrApiKey).DisableAntiforgery();

        // Maschinen und Live-Status
        api.MapGet("/machines", (IncludisData d) => d.Machines.All().OrderBy(m => m.Number));
        api.MapGet("/status", (MachineStatusService s) => s.All().Select(StatusDto));
        api.MapGet("/machines/{number}/status", (string number, IncludisData d, MachineStatusService s) =>
            d.MachineByNumber(number) is { } m ? Results.Ok(StatusDto(s.Status(m.Id))) : Results.NotFound());

        // Signale vom Edge-Collector
        api.MapPost("/signals", (SignalBatch batch, IncludisData d, SignalIngestService ingest) =>
        {
            var machine = d.MachineByNumber(batch.Machine);
            if (machine is null)
            {
                return Results.NotFound(new { error = $"Maschine {batch.Machine} unbekannt" });
            }

            var count = ingest.Ingest(machine.Id, [.. batch.Signals.Select(s => new SignalRecord(machine.Id, s.Timestamp, s.Kind, s.Value) { Channel = s.Channel })]);
            return Results.Ok(new { accepted = count });
        });

        // Kennzahlen
        api.MapGet("/machines/{number}/kpi", (string number, DateTimeOffset? from, DateTimeOffset? to, IncludisData d, KpiService k, TimeProvider t) =>
            d.MachineByNumber(number) is { } m ? Results.Ok(k.Calculate(m.Id, Window(d, m, from, to, t))) : Results.NotFound());
        api.MapGet("/machines/{number}/kpi/shifts", (string number, DateTimeOffset? from, DateTimeOffset? to, IncludisData d, KpiService k, TimeProvider t) =>
            d.MachineByNumber(number) is { } m ? Results.Ok(k.ByShift(m.Id, Window(d, m, from, to, t))) : Results.NotFound());
        api.MapGet("/kpi", (string? machines, string? group, Granularity? granularity, DateTimeOffset? from, DateTimeOffset? to, IncludisData d, KpiService k, TimeProvider t) =>
        {
            var selected = SelectMachines(d, machines, group);
            if (selected.Count == 0)
            {
                return Results.NotFound();
            }

            return Results.Ok(k.ByPeriod([.. selected.Select(m => m.Id)], Window(d, selected[0], from, to, t), granularity ?? Granularity.Day));
        });

        // Stillstände
        api.MapGet("/machines/{number}/stops", (string number, DateTimeOffset? from, DateTimeOffset? to, IncludisData d, DowntimeService s, TimeProvider t) =>
            d.MachineByNumber(number) is { } m ? Results.Ok(s.Stops(m.Id, Window(d, m, from, to, t))) : Results.NotFound());
        api.MapPost("/machines/{number}/stops", (string number, AssignStopRequest req, HttpContext http, IncludisData d, DowntimeService s, AccessService a) =>
        {
            var m = d.MachineByNumber(number);
            if (m is null)
            {
                return Results.NotFound();
            }

            var user = Actor(http, a, req.Rfid, req.PersonnelNumber);
            if (!Allowed(http, a, user, Activities.DowntimeBook, m.PlantId))
            {
                return Results.Forbid();
            }

            return Results.Ok(s.Assign(m.Id, new TimeInterval(req.Start, req.End), req.ReasonId, user?.Id));
        });

        // Aufträge
        api.MapGet("/orders", (string? machine, OrderStatus? status, IncludisData d) =>
            d.Orders.All()
                .Where(o => machine is null || d.Machines.Get(o.MachineId)?.Number == machine)
                .Where(o => status is null || o.Status == status)
                .OrderBy(o => o.Number));
        api.MapPost("/orders", (ProductionOrder order, OrderService s, SpecService specs) => s.Create(order with { Id = order.Id == Guid.Empty ? Guid.NewGuid() : order.Id }, specs));
        api.MapGet("/orders/{id:guid}/kpi", (Guid id, KpiService k) => k.ForOrder(id));
        api.MapPost("/orders/{id:guid}/transition", (Guid id, TransitionRequest req, HttpContext http, IncludisData d, OrderService s, AccessService a) =>
        {
            var order = d.Orders.Get(id);
            if (order is null)
            {
                return Results.NotFound();
            }

            var user = Actor(http, a, req.Rfid, req.PersonnelNumber);
            var activity = req.Status switch
            {
                OrderStatus.Setup => Activities.OrderSetup,
                OrderStatus.Production => Activities.OrderStart,
                OrderStatus.Interrupted => Activities.OrderInterrupt,
                _ => Activities.OrderFinish,
            };
            return Allowed(http, a, user, activity, order.PlantId)
                ? Results.Ok(s.Transition(id, req.Status, user?.Id, req.ReasonId, req.Machine is { } mn ? d.MachineByNumber(mn)?.Id : null))
                : Results.Forbid();
        });
        api.MapGet("/machines/{number}/setup", (string number, IncludisData d, OrderService s) =>
            d.MachineByNumber(number) is { } m ? Results.Ok(s.Setups.Current(m.Id)) : Results.NotFound());
        api.MapGet("/machines/{number}/setups", (string number, DateTimeOffset from, DateTimeOffset to, IncludisData d, OrderService s) =>
            d.MachineByNumber(number) is { } m ? Results.Ok(s.Setups.Overlapping(m.Id, new TimeInterval(from, to))) : Results.NotFound());
        api.MapGet("/machines/{number}/mode", (string number, IncludisData d, OrderService s) =>
            d.MachineByNumber(number) is { } m ? Results.Ok(s.Modes.Current(m.Id)) : Results.NotFound());
        api.MapPost("/machines/{number}/mode", (string number, ModeRequest req, HttpContext http, IncludisData d, OrderService s, AccessService a) =>
        {
            if (d.MachineByNumber(number) is not { } m)
            {
                return Results.NotFound();
            }

            var user = Actor(http, a, req.Rfid, req.PersonnelNumber);
            if (!Allowed(http, a, user, Activities.OrderSetup, m.PlantId))
            {
                return Results.Forbid();
            }

            var orderId = req.Order is { } no
                ? d.Orders.All().FirstOrDefault(o => o.Number == no && o.PlantId == m.PlantId)?.Id ?? throw new IncludisException($"Auftrag {no} gibt es nicht.")
                : req.Kind == MachineModeKind.Optimization ? s.ActiveOrder(m.Id)?.Id : null;
            return Results.Ok(s.Modes.Start(m.Id, req.Kind, orderId, req.ReasonId, user?.Id, req.Cavities, req.Note));
        });
        api.MapDelete("/machines/{number}/mode", (string number, HttpContext http, IncludisData d, OrderService s, AccessService a) =>
        {
            if (d.MachineByNumber(number) is not { } m)
            {
                return Results.NotFound();
            }

            var user = Actor(http, a, null, null);
            return Allowed(http, a, user, Activities.OrderSetup, m.PlantId) ? Results.Ok(s.Modes.End(m.Id, user?.Id)) : Results.Forbid();
        });
        api.MapPut("/machines/{number}/setup", (string number, SetupRequest req, HttpContext http, IncludisData d, OrderService s, AccessService a) =>
        {
            if (d.MachineByNumber(number) is not { } m)
            {
                return Results.NotFound();
            }

            var user = Actor(http, a, req.Rfid, req.PersonnelNumber);
            if (!Allowed(http, a, user, Activities.OrderSetup, m.PlantId))
            {
                return Results.Forbid();
            }

            Guid ToolId(string no) => d.Tools.All().FirstOrDefault(t => t.Number == no && t.PlantId == m.PlantId)?.Id
                ?? throw new IncludisException($"Werkzeug {no} gibt es nicht.");
            Guid OrderId(string no) => d.Orders.All().FirstOrDefault(o => o.Number == no && o.PlantId == m.PlantId)?.Id
                ?? throw new IncludisException($"Auftrag {no} gibt es nicht.");
            var outputs = req.Outputs.Select(o => new SetupOutput(OrderId(o.Order), o.Tool is { } t ? ToolId(t) : null, o.Cavities)).ToList();
            return Results.Ok(s.Setups.Configure(m.Id, [.. req.Tools.Select(ToolId)], outputs, user?.Id));
        });
        api.MapPost("/orders/{id:guid}/scrap", (Guid id, ScrapRequest req, HttpContext http, IncludisData d, OrderService s, AccessService a) =>
        {
            var order = d.Orders.Get(id);
            var user = Actor(http, a, req.Rfid, req.PersonnelNumber);
            return order is null ? Results.NotFound()
                : Allowed(http, a, user, Activities.ScrapBook, order.PlantId) ? Results.Ok(s.BookScrap(id, req.Quantity, req.ReasonId, user?.Id))
                : Results.Forbid();
        });
        api.MapPost("/orders/{id:guid}/quantity", (Guid id, QuantityRequest req, HttpContext http, IncludisData d, OrderService s, AccessService a) =>
        {
            var order = d.Orders.Get(id);
            var machine = d.MachineByNumber(req.Machine);
            var user = Actor(http, a, req.Rfid, req.PersonnelNumber);
            return order is null || machine is null ? Results.NotFound()
                : Allowed(http, a, user, Activities.ScrapBook, order.PlantId) ? Results.Ok(s.BookQuantity(id, machine.Id, req.Quantity, user?.Id))
                : Results.Forbid();
        });
        api.MapPost("/orders/import", async (HttpRequest request, Guid? plant, IncludisData d, OrderService s, SpecService specs) =>
        {
            using var reader = new StreamReader(request.Body, Encoding.UTF8);
            var csv = await reader.ReadToEndAsync();
            var plantId = plant ?? d.Plants.All().First().Id;
            return Results.Ok(s.ImportCsv(csv, plantId, specs));
        });

        // Aufgaben (BDA-Jobs) und Wartung
        api.MapGet("/tasks", (string? machine, IncludisData d, TaskService s) =>
            s.Open(machine is null ? null : d.MachineByNumber(machine)?.Id ?? Guid.Empty));
        api.MapPost("/tasks", (CreateTaskRequest req, IncludisData d, TaskService s) =>
            d.MachineByNumber(req.Machine) is { } m ? Results.Ok(s.Create(m.Id, TaskKind.Manual, req.Title, req.Details).Task) : Results.NotFound());
        api.MapPost("/tasks/{id:guid}/complete", (Guid id, CompleteTaskRequest req, HttpContext http, TaskService s) =>
            s.Complete(id, Fmt(http), req.Note));
        api.MapGet("/maintenance", (MaintenanceService s) => s.All().Select(x => new { machine = x.Machine.Number, plan = x.Plan, x.Used, x.Share, x.Warning, x.Due }));
        api.MapPost("/maintenance/{id:guid}/done", (Guid id, HttpContext http, MaintenanceService s) =>
        {
            s.Done(id, Fmt(http));
            return Results.Ok();
        });

        // Prozessdaten, Energie, Plantafel, Ursachenhinweise
        api.MapGet("/machines/{number}/process", (string number, string? channel, DateTimeOffset? from, DateTimeOffset? to, IncludisData d, TimeProvider t) =>
            d.MachineByNumber(number) is { } m
                ? Results.Ok(d.Signals.Read(m.Id, Window(d, m, from, to, t))
                    .Where(s => s.Kind == SignalKind.Process && (channel is null || string.Equals(s.Channel, channel, StringComparison.OrdinalIgnoreCase)))
                    .Select(s => new { s.Timestamp, s.Channel, s.Value }))
                : Results.NotFound());
        api.MapGet("/energy", (string? machines, string? group, Granularity? granularity, DateTimeOffset? from, DateTimeOffset? to, IncludisData d, EnergyService e, TimeProvider t) =>
        {
            var selected = SelectMachines(d, machines, group);
            return selected.Count == 0 ? Results.NotFound()
                : Results.Ok(e.ByPeriod([.. selected.Select(m => m.Id)], Window(d, selected[0], from, to, t), granularity ?? Granularity.Day));
        });
        api.MapGet("/machines/{number}/schedule", (string number, IncludisData d, ScheduleService s) =>
            d.MachineByNumber(number) is { } m
                ? Results.Ok(s.Plan(m.Id).Select(p => new { order = p.Order.Number, p.Order.Id, p.Order.Status, p.Start, p.End, p.RemainingQuantity, p.Order.DueDate, p.Late }))
                : Results.NotFound());
        api.MapPost("/orders/{id:guid}/move", (Guid id, MoveRequest req, IncludisData d, ScheduleService s) =>
        {
            var m = d.MachineByNumber(req.Machine);
            if (m is null)
            {
                return Results.NotFound();
            }

            s.Move(id, m.Id, req.Position);
            return Results.Ok();
        });
        api.MapGet("/insights", (string? machines, string? group, DateTimeOffset? from, DateTimeOffset? to, IncludisData d, InsightService s, TimeProvider t) =>
        {
            var selected = SelectMachines(d, machines, group);
            return selected.Count == 0 ? Results.NotFound()
                : Results.Ok(s.Analyze([.. selected.Select(m => m.Id)], Window(d, selected[0], from, to, t)));
        });

        // Stammdaten (lesen); Pflege über die Oberfläche
        api.MapGet("/plants", (IncludisData d) => d.Plants.All());
        api.MapGet("/tools", (ToolLifeService s) => s.All());
        api.MapGet("/articles", (IncludisData d) => d.Articles.All());
        api.MapGet("/downtime-reasons", (IncludisData d) => d.DowntimeReasons.All());
        api.MapGet("/scrap-reasons", (IncludisData d) => d.ScrapReasons.All());
        api.MapGet("/calendars", (IncludisData d) => d.Calendars.All());

        // Export als CSV (Excel-tauglich: Semikolon, UTF-8 mit BOM)
        api.MapGet("/export/kpi.csv", (string? machines, string? group, Granularity? granularity, DateTimeOffset? from, DateTimeOffset? to, IncludisData d, KpiService k, TimeProvider t) =>
        {
            var selected = SelectMachines(d, machines, group);
            if (selected.Count == 0)
            {
                return Results.NotFound();
            }

            var rows = k.ByPeriod([.. selected.Select(m => m.Id)], Window(d, selected[0], from, to, t), granularity ?? Granularity.Day);
            return Results.File(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(KpiCsv(rows))).ToArray(), "text/csv", "kennzahlen.csv");
        });
    }

    private static Guid? Fmt(HttpContext http) =>
        Guid.TryParse(http.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value, out var id) ? id : null;

    public static object StatusDto(MachineStatus s) => new
    {
        machine = s.Machine.Number,
        name = s.Machine.Name,
        running = s.IsRunning,
        since = s.Since,
        order = s.ActiveOrder?.Number,
        orderStatus = s.ActiveOrder?.Status,
        lastCycleSeconds = s.LastCycleSeconds,
        lastCycleWithinTolerance = s.LastCycleWithinTolerance,
        shift = s.CurrentShiftName,
        oee = s.CurrentShift?.Oee,
        availability = s.CurrentShift?.EffectiveAvailability,
        performance = s.CurrentShift?.Performance,
        quality = s.CurrentShift?.Quality,
        tool = s.Tool is null ? null : new { s.Tool.Tool.Number, s.Tool.Strokes, s.Tool.Life, s.Tool.Warning, s.Tool.Exceeded },
    };

    public static string KpiCsv(IEnumerable<KpiRow> rows)
    {
        var de = CultureInfo.GetCultureInfo("de-DE");
        var sb = new StringBuilder("Zeitraum;Plankapazität h;Ist-Laufzeit h;Geplante Stillstände h;Ungebucht h;Produziert;Gut;Ausschuss;Maschinenverfügbarkeit %;Effektive Verfügbarkeit %;Leistung %;Qualität %;OEE %;Auslastung %\n");
        foreach (var r in rows)
        {
            var x = r.Result;
            string H(TimeSpan v) => v.TotalHours.ToString("0.00", de);
            string P(double? v) => v is { } p ? (p * 100).ToString("0.0", de) : string.Empty;
            sb.AppendLine(string.Join(';', r.Label, H(x.PlannedCapacity), H(x.ActualRunTime), H(x.PlannedDowntime), H(x.UnbookedDowntime),
                x.Produced, x.Good, x.Scrap, P(x.MachineAvailability), P(x.EffectiveAvailability), P(x.Performance), P(x.Quality), P(x.Oee), P(x.Utilization)));
        }

        return sb.ToString();
    }

    public static List<Machine> SelectMachines(IncludisData d, string? machines, string? group)
    {
        var all = d.Machines.All().OrderBy(m => m.Number).ToList();
        if (!string.IsNullOrWhiteSpace(machines))
        {
            var numbers = machines.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            return [.. all.Where(m => numbers.Contains(m.Number, StringComparer.OrdinalIgnoreCase))];
        }

        if (string.IsNullOrWhiteSpace(group))
        {
            return all;
        }

        // Gruppe über Namen (inklusive Untergruppen); gleiche Namen in mehreren Zweigen werden zusammengefasst.
        var groups = new GroupService(d);
        var ids = d.Groups.All().Where(g => string.Equals(g.Name, group.Trim(), StringComparison.OrdinalIgnoreCase))
            .SelectMany(g => groups.MachinesOf(g.Id)).Select(m => m.Id).ToHashSet();
        return [.. all.Where(m => ids.Contains(m.Id))];
    }

    /// <summary>Zeitraum aus der Anfrage; ohne Angabe der laufende Produktionstag bis jetzt.</summary>
    public static TimeInterval Window(IncludisData d, Machine m, DateTimeOffset? from, DateTimeOffset? to, TimeProvider t)
    {
        var now = t.GetUtcNow();
        var end = to ?? now;
        if (from is { } f)
        {
            return new TimeInterval(f, end > f ? end : f);
        }

        var calendar = d.CalendarOf(m);
        var start = calendar.GetShifts(new TimeInterval(end.AddDays(-1), end))
            .Where(s => s.ProductionDay == calendar.GetProductionDay(end))
            .Select(s => s.Interval.Start)
            .DefaultIfEmpty(end.AddHours(-24))
            .Min();
        return new TimeInterval(start, end);
    }

    private static User? Actor(HttpContext http, AccessService access, string? rfid, string? personnelNumber = null) =>
        rfid is not null ? access.ByRfid(rfid)
        : personnelNumber is not null ? access.ByPersonnelNumber(personnelNumber)
        : Guid.TryParse(http.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value, out var id) ? new User(id, string.Empty, string.Empty)
        : null;

    /// <summary>Werker per RFID bzw. angemeldeter Benutzer braucht die Tätigkeit; reine API-Schlüssel dürfen alles (Integration).</summary>
    private static bool Allowed(HttpContext http, AccessService access, User? user, string activity, Guid plantId) =>
        user is not null ? access.Can(user.Id, activity, plantId) : http.Items.ContainsKey(ApiKeyMarker);

    private const string ApiKeyMarker = Backend.Caller.ApiKeyMarker;

    public static async ValueTask<object?> RequireUserOrApiKey(EndpointFilterInvocationContext ctx, EndpointFilterDelegate next)
    {
        var http = ctx.HttpContext;
        if (http.User.Identity?.IsAuthenticated == true)
        {
            return await next(ctx);
        }

        var options = http.RequestServices.GetRequiredService<IncludisOptions>();
        if (IsValidKey(http.Request, options))
        {
            http.Items[ApiKeyMarker] = true;
            return await next(ctx);
        }

        return Results.Unauthorized();
    }

    public static bool IsValidKey(HttpRequest request, IncludisOptions options) => IsValidKey(request, [.. options.ApiKeys, .. options.WriteApiKeys]);

    public static bool IsValidKey(HttpRequest request, IReadOnlyCollection<string> keys)
    {
        var key = request.Headers["X-Api-Key"].ToString();
        var auth = request.Headers.Authorization.ToString();
        if (string.IsNullOrEmpty(key) && auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            key = auth["Bearer ".Length..].Trim();
        }

        if (string.IsNullOrEmpty(key))
        {
            return false;
        }

        var given = Encoding.UTF8.GetBytes(key);
        return keys.Any(k => k.Length > 0 && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(k), given));
    }
}
