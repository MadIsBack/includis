using System.Text.Json;
using System.Text.Json.Nodes;
using Includis.Application;
using Includis.Core.Domain;
using Includis.Core.Time;
using Includis.Web.Setup;

namespace Includis.Web.Api;

/// <summary>
/// MCP-Server (Model Context Protocol, Transport „Streamable HTTP“, nur JSON-Antworten) unter /mcp.
/// KI-Assistenten wie Claude, ChatGPT oder Copilot können damit Produktionsdaten lesend abfragen.
/// Zugriff nur mit API-Schlüssel. Ohne NuGet umgesetzt; später kann das offizielle C#-SDK übernehmen.
/// </summary>
public static class McpEndpoint
{
    private const string ServerVersion = "10.1.0-alpha";
    private static readonly string[] SupportedVersions = ["2025-06-18", "2025-03-26", "2024-11-05"];

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter(), new HoursConverter() },
    };

    /// <summary>Zeitdauern für KI-Assistenten als Stunden (Zahl) statt „1.03:39:39“.</summary>
    private sealed class HoursConverter : System.Text.Json.Serialization.JsonConverter<TimeSpan>
    {
        public override TimeSpan Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            TimeSpan.FromHours(reader.GetDouble());

        public override void Write(Utf8JsonWriter writer, TimeSpan value, JsonSerializerOptions options) =>
            writer.WriteNumberValue(Math.Round(value.TotalHours, 3));
    }

    public static void MapMcp(this WebApplication app)
    {
        app.MapGet("/mcp", () => Results.StatusCode(StatusCodes.Status405MethodNotAllowed));
        app.MapPost("/mcp", HandleAsync).DisableAntiforgery();
    }

    private static async Task<IResult> HandleAsync(HttpContext http, IncludisOptions options, IServiceProvider services)
    {
        if (!ApiEndpoints.IsValidKey(http.Request, options))
        {
            return Results.Json(new { error = "API-Schlüssel fehlt oder ist ungültig." }, statusCode: StatusCodes.Status401Unauthorized);
        }

        var canWrite = ApiEndpoints.IsValidKey(http.Request, options.WriteApiKeys) && services.GetRequiredService<IncludisData>().Settings.AiWriteEnabled;

        JsonNode? body;
        try
        {
            body = await JsonNode.ParseAsync(http.Request.Body);
        }
        catch (JsonException)
        {
            return Results.Json(Error(null, -32700, "Parse error"));
        }

        if (body is JsonArray batch)
        {
            var responses = new JsonArray();
            foreach (var item in batch)
            {
                if (Handle(item as JsonObject, services, canWrite) is { } r)
                {
                    responses.Add(r);
                }
            }

            return responses.Count == 0 ? Results.Accepted() : Results.Content(responses.ToJsonString(), "application/json");
        }

        var response = Handle(body as JsonObject, services, canWrite);
        return response is null ? Results.Accepted() : Results.Content(response.ToJsonString(), "application/json");
    }

    /// <summary>Eine JSON-RPC-Nachricht. Benachrichtigungen (ohne id) bekommen keine Antwort.</summary>
    public static JsonObject? Handle(JsonObject? request, IServiceProvider services, bool canWrite = false)
    {
        if (request is null)
        {
            return Error(null, -32600, "Invalid Request");
        }

        var id = request["id"]?.DeepClone();
        var method = request["method"]?.GetValue<string>();
        if (id is null)
        {
            return null;
        }

        try
        {
            return method switch
            {
                "initialize" => Result(id, Initialize(request["params"] as JsonObject)),
                "ping" => Result(id, new JsonObject()),
                "tools/list" => Result(id, new JsonObject { ["tools"] = McpTools.Definitions(canWrite) }),
                "tools/call" => Result(id, CallTool(request["params"] as JsonObject, services, canWrite)),
                _ => Error(id, -32601, $"Method not found: {method}"),
            };
        }
        catch (Exception ex) when (ex is IncludisException or ArgumentException or FormatException or KeyNotFoundException)
        {
            return Result(id, ToolError(ex.Message));
        }
    }

    private static JsonObject Initialize(JsonObject? parameters)
    {
        var requested = parameters?["protocolVersion"]?.GetValue<string>();
        return new JsonObject
        {
            ["protocolVersion"] = SupportedVersions.Contains(requested) ? requested : SupportedVersions[0],
            ["capabilities"] = new JsonObject { ["tools"] = new JsonObject { ["listChanged"] = false } },
            ["serverInfo"] = new JsonObject { ["name"] = "includis-mes", ["title"] = "INCLUDIS MES", ["version"] = ServerVersion },
            ["instructions"] = "INCLUDIS MES: Maschinenstatus, Kennzahlen (OEE, Verfügbarkeit, Leistung, Qualität nach INCLUDIS-Definition), Stillstände, Ursachenhinweise, Prozessdaten, Energie, Plantafel, Aufgaben, Wartung, Aufträge und Werkzeugstandzeiten. Zeitpunkte in ISO 8601, Dauern in Stunden, Quoten als Anteil (0,85 = 85 %). Summen über mehrere Maschinen sind Maschinenstunden.",
        };
    }

    public static string Serialize(object value) => JsonSerializer.Serialize(value, Json);

    private static JsonObject CallTool(JsonObject? parameters, IServiceProvider services, bool canWrite)
    {
        var name = parameters?["name"]?.GetValue<string>() ?? throw new ArgumentException("Werkzeugname fehlt.");
        var args = parameters?["arguments"] as JsonObject ?? [];
        var result = McpTools.Call(name, args, services, canWrite);
        var text = JsonSerializer.Serialize(result, Json);
        return new JsonObject
        {
            ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }),
            ["structuredContent"] = JsonNode.Parse(JsonSerializer.Serialize(new { result }, Json)),
            ["isError"] = false,
        };
    }

    private static JsonObject ToolError(string message) => new()
    {
        ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = message }),
        ["isError"] = true,
    };

    private static JsonObject Result(JsonNode id, JsonNode result) => new() { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result };

    private static JsonObject Error(JsonNode? id, int code, string message) =>
        new() { ["jsonrpc"] = "2.0", ["id"] = id, ["error"] = new JsonObject { ["code"] = code, ["message"] = message } };
}

/// <summary>Werkzeuge (Tools) des MCP-Servers. Lesend; schreibende nur mit Schreibschlüssel und Freigabe in den Einstellungen.</summary>
public static class McpTools
{
    public static JsonArray Definitions(bool write = false)
    {
        var tools = ReadDefinitions();
        if (write)
        {
            foreach (var t in WriteDefinitions())
            {
                tools.Add(t!.DeepClone());
            }
        }

        return tools;
    }

    private static readonly string[] WriteTools = ["assign_downtime_reason", "book_scrap", "create_task", "complete_task"];

    private static JsonArray ReadDefinitions() =>
    [
        Tool("list_machines", "Alle Maschinen mit Nummer, Name, Gruppe und Werk.", new JsonObject()),
        Tool("machine_status", "Live-Status: läuft/steht, aktiver Auftrag, letzte Taktzeit, Kennzahlen der laufenden Schicht, Werkzeugstandzeit. Ohne Maschine: alle.",
            Props(("machine", "string", "Maschinennummer, z. B. M01 (optional)"))),
        Tool("kpi", "Kennzahlen (OEE, effektive und Maschinenverfügbarkeit, Leistung, Qualität, Auslastung, Zeiten, Mengen) für Maschinen in einem Zeitraum, aufgeteilt nach Tag, Woche oder Monat.",
            Props(("machines", "string", "Maschinennummern, kommagetrennt (optional)"), ("group", "string", "Maschinengruppe (optional)"),
                  ("from", "string", "Beginn, ISO 8601 (optional, Standard: Beginn des Produktionstags)"), ("to", "string", "Ende, ISO 8601 (optional, Standard: jetzt)"),
                  ("granularity", "string", "Day, Week oder Month (Standard: Day)"))),
        Tool("kpi_by_shift", "Kennzahlen einer Maschine je Schicht.",
            Props(("machine", "string", "Maschinennummer"), ("from", "string", "Beginn, ISO 8601 (optional)"), ("to", "string", "Ende, ISO 8601 (optional)")), "machine"),
        Tool("downtimes", "Stillstände einer Maschine mit Gründen und eine Rangliste der Gründe nach Dauer.",
            Props(("machine", "string", "Maschinennummer"), ("from", "string", "Beginn, ISO 8601 (optional)"), ("to", "string", "Ende, ISO 8601 (optional)")), "machine"),
        Tool("orders", "Aufträge, optional gefiltert nach Maschine und Status (Created, Setup, Production, Interrupted, Finished).",
            Props(("machine", "string", "Maschinennummer (optional)"), ("status", "string", "Status (optional)"))),
        Tool("order_kpi", "Mengen und Kennzahlen eines Auftrags über seine Laufzeit.", Props(("order", "string", "Auftragsnummer")), "order"),
        Tool("tool_life", "Werkzeugstandzeiten: Hübe seit Wechsel, Standmenge, Anteil, Warnung.", new JsonObject()),
        Tool("insights", "Automatische Ursachenhinweise: Vergleich mit den vier gleich langen Zeiträumen davor (OEE-Veränderung und Ursache, neue oder längere Stillstandsgründe, Kurzstillstände, Ausschuss, Taktzeit, Prozessgrenzen, Wartung).",
            Props(("machines", "string", "Maschinennummern, kommagetrennt (optional)"), ("group", "string", "Maschinengruppe (optional)"),
                  ("from", "string", "Beginn, ISO 8601 (optional, Standard: Beginn des Produktionstags)"), ("to", "string", "Ende, ISO 8601 (optional)"))),
        Tool("process_data", "Prozessdaten einer Maschine: je Kanal Minimum, Maximum, Mittelwert, letzter Wert, Grenzen und Anzahl Grenzverletzungen.",
            Props(("machine", "string", "Maschinennummer"), ("channel", "string", "Kanalname (optional)"), ("from", "string", "Beginn, ISO 8601 (optional)"), ("to", "string", "Ende, ISO 8601 (optional)")), "machine"),
        Tool("energy", "Energieverbrauch in kWh je Zeitraum: gesamt, in Produktion, im Stillstand, kWh je Gutteil.",
            Props(("machines", "string", "Maschinennummern, kommagetrennt (optional)"), ("group", "string", "Maschinengruppe (optional)"),
                  ("from", "string", "Beginn, ISO 8601 (optional)"), ("to", "string", "Ende, ISO 8601 (optional)"), ("granularity", "string", "Day, Week oder Month"))),
        Tool("schedule", "Plantafel einer Maschine: Reihenfolge der Aufträge mit geplantem Beginn und Ende, Restmenge, Verspätung gegenüber dem Termin.",
            Props(("machine", "string", "Maschinennummer")), "machine"),
        Tool("tasks", "Offene Aufgaben (BDA-Jobs): Taktzeit außerhalb Toleranz, Prozessgrenzen, Wartung, manuell.",
            Props(("machine", "string", "Maschinennummer (optional)"))),
        Tool("maintenance", "Wartungspläne mit Stand (verbraucht, Anteil, Warnung, fällig).", new JsonObject()),
    ];

    private static JsonArray WriteDefinitions() =>
    [
        WriteTool("assign_downtime_reason", "Ordnet einem Stillstand einen Grund zu. Nur nach ausdrücklicher Bestätigung durch den Menschen (confirm = true).",
            Props(("machine", "string", "Maschinennummer"), ("start", "string", "Beginn des Stillstands, ISO 8601, wie von downtimes geliefert"),
                  ("reason_code", "string", "Kürzel des Stillstandsgrunds"), ("confirm", "boolean", "true, wenn der Mensch die Änderung bestätigt hat")), "machine", "start", "reason_code", "confirm"),
        WriteTool("book_scrap", "Bucht Ausschuss auf einen Auftrag. Nur nach Bestätigung (confirm = true).",
            Props(("order", "string", "Auftragsnummer"), ("quantity", "integer", "Menge"), ("reason_code", "string", "Kürzel des Ausschussgrunds (optional)"),
                  ("confirm", "boolean", "true, wenn der Mensch die Änderung bestätigt hat")), "order", "quantity", "confirm"),
        WriteTool("create_task", "Legt eine Aufgabe für eine Maschine an. Nur nach Bestätigung (confirm = true).",
            Props(("machine", "string", "Maschinennummer"), ("title", "string", "Titel"), ("details", "string", "Beschreibung (optional)"),
                  ("confirm", "boolean", "true, wenn der Mensch die Änderung bestätigt hat")), "machine", "title", "confirm"),
        WriteTool("complete_task", "Schließt eine Aufgabe. Nur nach Bestätigung (confirm = true).",
            Props(("task_id", "string", "Id der Aufgabe"), ("note", "string", "Notiz (optional)"), ("confirm", "boolean", "true, wenn der Mensch die Änderung bestätigt hat")), "task_id", "confirm"),
    ];

    private static JsonObject WriteTool(string name, string description, JsonObject properties, params string[] required)
    {
        var tool = Tool(name, description, properties, required);
        tool["annotations"] = new JsonObject { ["readOnlyHint"] = false, ["destructiveHint"] = false };
        return tool;
    }

    public static object Call(string name, JsonObject args, IServiceProvider services, bool canWrite = false)
    {
        if (WriteTools.Contains(name))
        {
            return Write(name, args, services, canWrite);
        }

        var data = services.GetRequiredService<IncludisData>();
        var time = services.GetRequiredService<TimeProvider>();
        string? Arg(string key) => args[key]?.GetValue<string>();
        DateTimeOffset? Date(string key) => Arg(key) is { Length: > 0 } s ? DateTimeOffset.Parse(s, System.Globalization.CultureInfo.InvariantCulture) : null;
        Machine MachineArg() => data.MachineByNumber(Arg("machine") ?? throw new ArgumentException("Maschine fehlt."))
            ?? throw new IncludisException($"Maschine {Arg("machine")} unbekannt.");

        switch (name)
        {
            case "list_machines":
            {
                var groups = services.GetRequiredService<GroupService>();
                var tree = groups.Tree();
                return data.Machines.All().OrderBy(m => m.Number)
                    .Select(m => new
                    {
                        m.Number,
                        m.Name,
                        kind = m.Kind == WorkplaceKind.Manual ? "Handarbeitsplatz" : "Maschine",
                        groups = tree.Where(n => n.Group.MachineIds.Contains(m.Id)).Select(n => n.Path).ToList(),
                        plant = data.Plants.Get(m.PlantId)?.Name,
                    });
            }
            case "machine_status":
            {
                var status = services.GetRequiredService<MachineStatusService>();
                return Arg("machine") is null
                    ? status.All().Select(ApiEndpoints.StatusDto)
                    : ApiEndpoints.StatusDto(status.Status(MachineArg().Id));
            }

            case "kpi":
            {
                var selected = ApiEndpoints.SelectMachines(data, Arg("machines"), Arg("group"));
                if (selected.Count == 0)
                {
                    throw new IncludisException("Keine passende Maschine gefunden.");
                }

                var granularity = Enum.TryParse<Granularity>(Arg("granularity"), true, out var g) ? g : Granularity.Day;
                var window = ApiEndpoints.Window(data, selected[0], Date("from"), Date("to"), time);
                var rows = services.GetRequiredService<KpiService>().ByPeriod([.. selected.Select(m => m.Id)], window, granularity);
                return new { machines = selected.Select(m => m.Number), from = window.Start, to = window.End, rows = rows.Select(r => new { r.Label, r.Result }) };
            }

            case "kpi_by_shift":
            {
                var m = MachineArg();
                var window = ApiEndpoints.Window(data, m, Date("from"), Date("to"), time);
                return services.GetRequiredService<KpiService>().ByShift(m.Id, window).Select(r => new { r.Label, r.Result });
            }

            case "downtimes":
            {
                var m = MachineArg();
                var window = ApiEndpoints.Window(data, m, Date("from"), Date("to"), time);
                var stops = services.GetRequiredService<DowntimeService>().Stops(m.Id, window);
                return new
                {
                    machine = m.Number,
                    from = window.Start,
                    to = window.End,
                    ranking = stops.Where(s => !s.IsShortStop)
                        .GroupBy(s => s.Reason?.Name ?? "ohne Grund")
                        .Select(g => new { reason = g.Key, count = g.Count(), minutes = Math.Round(g.Sum(s => s.Interval.Duration.TotalMinutes), 1) })
                        .OrderByDescending(x => x.minutes),
                    shortStops = new { count = stops.Count(s => s.IsShortStop), minutes = Math.Round(stops.Where(s => s.IsShortStop).Sum(s => s.Interval.Duration.TotalMinutes), 1) },
                    stops = stops.Where(s => !s.IsShortStop).Select(s => new { start = s.Interval.Start, end = s.Interval.End, minutes = Math.Round(s.Interval.Duration.TotalMinutes, 1), reason = s.Reason?.Name, planned = s.Reason?.Status == DowntimeStatus.Planned }),
                };
            }

            case "orders":
            {
                var status = Enum.TryParse<OrderStatus>(Arg("status"), true, out var st) ? st : (OrderStatus?)null;
                var machineNumber = Arg("machine");
                return data.Orders.All()
                    .Where(o => machineNumber is null || data.Machines.Get(o.MachineId)?.Number == machineNumber)
                    .Where(o => status is null || o.Status == status)
                    .OrderBy(o => o.Number)
                    .Select(o => new { o.Number, o.Operation, article = data.Articles.Get(o.ArticleId)?.Number, machine = data.Machines.Get(o.MachineId)?.Number, o.Status, o.TargetQuantity, targetCycleSeconds = o.TargetCycle.TotalSeconds, o.Multiplier, o.DueDate });
            }

            case "order_kpi":
            {
                var number = Arg("order") ?? throw new ArgumentException("Auftrag fehlt.");
                var order = data.Orders.All().FirstOrDefault(o => o.Number == number) ?? throw new IncludisException($"Auftrag {number} unbekannt.");
                var k = services.GetRequiredService<KpiService>().ForOrder(order.Id);
                return new { order = order.Number, order.Status, quantities = k.Quantities, times = k.Times };
            }

            case "tool_life":
                return services.GetRequiredService<ToolLifeService>().All()
                    .Select(t => new { t.Tool.Number, t.Tool.Name, t.Strokes, t.Life, t.Share, t.Warning, t.Exceeded });
            case "insights":
            {
                var selected = ApiEndpoints.SelectMachines(data, Arg("machines"), Arg("group"));
                if (selected.Count == 0)
                {
                    throw new IncludisException("Keine passende Maschine gefunden.");
                }

                var window = ApiEndpoints.Window(data, selected[0], Date("from"), Date("to"), time);
                return services.GetRequiredService<InsightService>().Analyze([.. selected.Select(m => m.Id)], window)
                    .Select(i => new { level = i.Level.ToString(), i.Title, i.Detail });
            }

            case "process_data":
            {
                var m = MachineArg();
                var window = ApiEndpoints.Window(data, m, Date("from"), Date("to"), time);
                var channel = Arg("channel");
                var signals = data.Signals.Read(m.Id, window).Where(s => s.Kind == SignalKind.Process && s.Channel is not null).ToList();
                return data.Channels.All()
                    .Where(c => c.MachineId == m.Id && c.Kind == ChannelKind.Process && (channel is null || string.Equals(c.Name, channel, StringComparison.OrdinalIgnoreCase)))
                    .Select(c =>
                    {
                        var values = signals.Where(s => string.Equals(s.Channel, c.Name, StringComparison.OrdinalIgnoreCase)).ToList();
                        return new
                        {
                            channel = c.Name, c.Unit, lowerLimit = c.Min, upperLimit = c.Max, count = values.Count,
                            min = values.Count > 0 ? values.Min(v => v.Value) : (double?)null,
                            max = values.Count > 0 ? values.Max(v => v.Value) : (double?)null,
                            avg = values.Count > 0 ? Math.Round(values.Average(v => v.Value), 3) : (double?)null,
                            last = values.LastOrDefault()?.Value,
                            violations = values.Count(v => MonitoringService.IsViolation(c, v.Value)),
                        };
                    });
            }

            case "energy":
            {
                var selected = ApiEndpoints.SelectMachines(data, Arg("machines"), Arg("group"));
                if (selected.Count == 0)
                {
                    throw new IncludisException("Keine passende Maschine gefunden.");
                }

                var granularity = Enum.TryParse<Granularity>(Arg("granularity"), true, out var g) ? g : Granularity.Day;
                var window = ApiEndpoints.Window(data, selected[0], Date("from"), Date("to"), time);
                return services.GetRequiredService<EnergyService>().ByPeriod([.. selected.Select(m => m.Id)], window, granularity)
                    .Select(r => new { r.Label, r.Result });
            }

            case "schedule":
                return services.GetRequiredService<ScheduleService>().Plan(MachineArg().Id)
                    .Select(p => new { order = p.Order.Number, p.Order.Status, p.Start, p.End, p.RemainingQuantity, dueDate = p.Order.DueDate, p.Late });
            case "tasks":
            {
                var machineNumber = Arg("machine");
                var machineId = machineNumber is null ? (Guid?)null : MachineArg().Id;
                return services.GetRequiredService<TaskService>().Open(machineId)
                    .Select(t => new { id = t.Id, machine = data.Machines.Get(t.MachineId)?.Number, kind = t.Kind.ToString(), t.Title, t.Details, t.CreatedAt });
            }

            case "maintenance":
                return services.GetRequiredService<MaintenanceService>().All()
                    .Select(s => new { machine = s.Machine.Number, plan = s.Plan.Name, basis = s.Plan.Basis.ToString(), s.Plan.Interval, used = Math.Round(s.Used, 2), share = Math.Round(s.Share, 3), s.Warning, s.Due });
            default:
                throw new ArgumentException($"Unbekanntes Werkzeug: {name}");
        }
    }

    private static object Write(string name, JsonObject args, IServiceProvider services, bool canWrite)
    {
        if (!canWrite)
        {
            throw new IncludisException("Schreiben ist für diesen Schlüssel nicht freigegeben.");
        }

        if (args["confirm"]?.GetValue<bool>() != true)
        {
            return new { done = false, message = "Nicht ausgeführt: Bitte die Änderung dem Menschen vorlegen und mit confirm = true erneut aufrufen." };
        }

        var data = services.GetRequiredService<IncludisData>();
        string Arg(string key) => args[key]?.GetValue<string>() ?? throw new ArgumentException($"{key} fehlt.");
        Machine MachineArg() => data.MachineByNumber(Arg("machine")) ?? throw new IncludisException($"Maschine {Arg("machine")} unbekannt.");

        switch (name)
        {
            case "assign_downtime_reason":
            {
                var m = MachineArg();
                var start = DateTimeOffset.Parse(Arg("start"), System.Globalization.CultureInfo.InvariantCulture);
                var reason = data.DowntimeReasons.All().FirstOrDefault(r => string.Equals(r.Code, Arg("reason_code"), StringComparison.OrdinalIgnoreCase))
                    ?? throw new IncludisException($"Stillstandsgrund {Arg("reason_code")} unbekannt.");
                var stop = services.GetRequiredService<DowntimeService>()
                    .Stops(m.Id, new TimeInterval(start.AddMinutes(-1), start.AddDays(1)))
                    .FirstOrDefault(s => Math.Abs((s.Interval.Start - start).TotalSeconds) < 60)
                    ?? throw new IncludisException("Zu diesem Beginn gibt es keinen Stillstand.");
                services.GetRequiredService<DowntimeService>().Assign(m.Id, stop.Interval, reason.Id, null);
                return new { done = true, machine = m.Number, stop.Interval.Start, stop.Interval.End, reason = reason.Name };
            }

            case "book_scrap":
            {
                var order = data.Orders.All().FirstOrDefault(o => o.Number == Arg("order")) ?? throw new IncludisException($"Auftrag {Arg("order")} unbekannt.");
                var quantity = args["quantity"]?.GetValue<long>() ?? throw new ArgumentException("quantity fehlt.");
                var code = args["reason_code"]?.GetValue<string>();
                var reason = code is null ? null : data.ScrapReasons.All().FirstOrDefault(r => string.Equals(r.Code, code, StringComparison.OrdinalIgnoreCase))
                    ?? throw new IncludisException($"Ausschussgrund {code} unbekannt.");
                services.GetRequiredService<OrderService>().BookScrap(order.Id, quantity, reason?.Id, null);
                return new { done = true, order = order.Number, quantity, reason = reason?.Name };
            }

            case "create_task":
            {
                var m = MachineArg();
                var (task, _) = services.GetRequiredService<TaskService>().Create(m.Id, TaskKind.Manual, Arg("title"), args["details"]?.GetValue<string>());
                return new { done = true, id = task.Id, machine = m.Number, task.Title };
            }

            case "complete_task":
            {
                var task = services.GetRequiredService<TaskService>().Complete(Guid.Parse(Arg("task_id")), null, args["note"]?.GetValue<string>() ?? "per KI-Assistent");
                return new { done = true, id = task.Id, task.Title };
            }

            default:
                throw new ArgumentException($"Unbekanntes Werkzeug: {name}");
        }
    }

    private static JsonObject Tool(string name, string description, JsonObject properties, params string[] required) => new()
    {
        ["name"] = name,
        ["description"] = description,
        ["inputSchema"] = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = properties,
            ["required"] = new JsonArray([.. required.Select(r => (JsonNode)r)]),
        },
        ["annotations"] = new JsonObject { ["readOnlyHint"] = true },
    };

    private static JsonObject Props(params (string Name, string Type, string Description)[] props)
    {
        var o = new JsonObject();
        foreach (var (n, t, d) in props)
        {
            o[n] = new JsonObject { ["type"] = t, ["description"] = d };
        }

        return o;
    }
}
