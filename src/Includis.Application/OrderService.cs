using System.Globalization;
using Includis.Core.Domain;
using Includis.Core.Time;

namespace Includis.Application;

/// <summary>Zeitabschnitt eines Auftrags in einem Status.</summary>
public sealed record OrderSegment(Guid OrderId, Guid MachineId, OrderStatus Status, TimeInterval Interval, Guid? ReasonId);

/// <summary>Fachlicher Fehler, der dem Anwender angezeigt wird.</summary>
public sealed class IncludisException(string message) : Exception(message);

/// <summary>Ergebnis eines Auftragsimports.</summary>
public sealed record ImportResult(int Created, int Updated, IReadOnlyList<string> Errors);

/// <summary>Auftragsverwaltung und Buchungen am Werkstatt-Terminal.</summary>
public sealed class OrderService(IncludisData data, TimeProvider time)
{
    private static readonly OrderStatus[] ActiveStates = [OrderStatus.Setup, OrderStatus.Production, OrderStatus.Interrupted];

    /// <summary>Wird nach dem Beenden eines Auftrags ausgelöst (z. B. für die ERP-Rückmeldung).</summary>
    public event Action<ProductionOrder>? Finished;

    public ProductionOrder Create(ProductionOrder order)
    {
        if (order.Multiplier < 1)
        {
            throw new IncludisException("Der Multiplikator muss mindestens 1 sein.");
        }

        if (data.Machines.Get(order.MachineId) is null)
        {
            throw new IncludisException("Die Maschine gibt es nicht.");
        }

        data.Orders.Save(order);
        return order;
    }

    /// <summary>Aktiver Auftrag an einer Maschine (Rüsten, Produktion oder Unterbrochen).</summary>
    public ProductionOrder? ActiveOrder(Guid machineId) =>
        data.Orders.All().FirstOrDefault(o => o.MachineId == machineId && ActiveStates.Contains(o.Status));

    /// <summary>Offene Aufträge einer Maschine, die gestartet werden können.</summary>
    public IReadOnlyList<ProductionOrder> OpenOrders(Guid machineId) =>
        [.. data.Orders.All()
            .Where(o => o.MachineId == machineId && o.Status != OrderStatus.Finished)
            .OrderBy(o => o.DueDate ?? DateTimeOffset.MaxValue)
            .ThenBy(o => o.Number)];

    /// <summary>Statuswechsel am Terminal. Je Maschine ist nur ein Auftrag gleichzeitig aktiv.</summary>
    public OrderEvent Transition(Guid orderId, OrderStatus target, Guid? userId, Guid? reasonId = null)
    {
        var order = data.Orders.Get(orderId) ?? throw new IncludisException("Den Auftrag gibt es nicht.");
        if (!OrderTransitions.IsAllowed(order.Status, target))
        {
            throw new IncludisException($"Wechsel von {order.Status} nach {target} ist nicht erlaubt.");
        }

        if (target is OrderStatus.Setup or OrderStatus.Production)
        {
            var other = ActiveOrder(order.MachineId);
            if (other is not null && other.Id != order.Id)
            {
                throw new IncludisException($"An der Maschine ist bereits Auftrag {other.Number} aktiv.");
            }
        }

        if (reasonId is { } r && data.DowntimeReasons.Get(r) is null)
        {
            throw new IncludisException("Den Unterbrechungsgrund gibt es nicht.");
        }

        var ev = new OrderEvent(Guid.NewGuid(), order.Id, order.MachineId, time.GetUtcNow(), target, userId,
            target == OrderStatus.Interrupted ? reasonId : null);
        data.OrderEvents.Save(ev);
        var updated = order with { Status = target };
        data.Orders.Save(updated);
        if (target == OrderStatus.Finished)
        {
            Finished?.Invoke(updated);
        }

        return ev;
    }

    public ScrapBooking BookScrap(Guid orderId, long quantity, Guid? reasonId, Guid? userId)
    {
        if (quantity <= 0)
        {
            throw new IncludisException("Die Ausschussmenge muss größer als 0 sein.");
        }

        var order = data.Orders.Get(orderId) ?? throw new IncludisException("Den Auftrag gibt es nicht.");
        var booking = new ScrapBooking(Guid.NewGuid(), order.Id, order.MachineId, time.GetUtcNow(), quantity, reasonId, userId);
        data.ScrapBookings.Save(booking);
        return booking;
    }

    public void ReportGood(Guid orderId, long quantity)
    {
        var order = data.Orders.Get(orderId) ?? throw new IncludisException("Den Auftrag gibt es nicht.");
        data.Orders.Save(order with { ReportedGood = quantity });
    }

    public void TransferSetupParts(Guid orderId, long quantity)
    {
        var order = data.Orders.Get(orderId) ?? throw new IncludisException("Den Auftrag gibt es nicht.");
        data.Orders.Save(order with { TransferredSetupParts = quantity });
    }

    /// <summary>Statusabschnitte eines Auftrags; der letzte offene Abschnitt endet „jetzt“.</summary>
    public IReadOnlyList<OrderSegment> Segments(Guid orderId)
    {
        var now = time.GetUtcNow();
        var events = data.OrderEvents.All().Where(e => e.OrderId == orderId).OrderBy(e => e.Timestamp).ToList();
        var result = new List<OrderSegment>();
        for (var i = 0; i < events.Count; i++)
        {
            var ev = events[i];
            if (ev.Status is OrderStatus.Finished or OrderStatus.Created)
            {
                continue;
            }

            var end = i + 1 < events.Count ? events[i + 1].Timestamp : now;
            if (end > ev.Timestamp)
            {
                result.Add(new OrderSegment(orderId, ev.MachineId, ev.Status, new TimeInterval(ev.Timestamp, end), ev.ReasonId));
            }
        }

        return result;
    }

    /// <summary>Alle Auftragsabschnitte an einer Maschine, die den Zeitraum berühren.</summary>
    public IReadOnlyList<OrderSegment> SegmentsOnMachine(Guid machineId, TimeInterval period)
    {
        var orderIds = data.OrderEvents.All()
            .Where(e => e.MachineId == machineId && e.Timestamp < period.End)
            .Select(e => e.OrderId)
            .Distinct();

        return [.. orderIds
            .SelectMany(Segments)
            .Select(s => s.Interval.Intersect(period) is { } clipped ? s with { Interval = clipped } : null)
            .OfType<OrderSegment>()];
    }

    /// <summary>
    /// Importiert Aufträge aus CSV (ERP-Export). Erste Zeile: Spaltennamen. Pflicht: Auftrag, Artikel, Maschine,
    /// Sollmenge, Solltakt (Sekunden je Takt). Optional: Arbeitsgang, Multiplikator, Werkzeug, Termin.
    /// Trennzeichen Semikolon oder Komma; Zahlen mit Komma oder Punkt.
    /// </summary>
    public ImportResult ImportCsv(string csv, Guid plantId)
    {
        var lines = csv.Replace("\r", string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length < 2)
        {
            return new ImportResult(0, 0, ["Die Datei enthält keine Aufträge."]);
        }

        var separator = lines[0].Contains(';') ? ';' : ',';
        var header = lines[0].Split(separator).Select(h => h.Trim().Trim('"').ToLowerInvariant()).ToList();
        int Col(params string[] names) => header.FindIndex(h => names.Contains(h));

        var cOrder = Col("auftrag", "auftragsnummer", "order");
        var cOperation = Col("arbeitsgang", "ag", "operation");
        var cArticle = Col("artikel", "artikelnummer", "article");
        var cMachine = Col("maschine", "maschinennummer", "arbeitsplatz", "machine");
        var cQuantity = Col("sollmenge", "menge", "quantity");
        var cCycle = Col("solltakt", "takt", "taktzeit", "cycle");
        var cMultiplier = Col("multiplikator", "kavitaet", "kavität", "multiplier");
        var cTool = Col("werkzeug", "tool");
        var cDue = Col("termin", "liefertermin", "due");

        var errors = new List<string>();
        if (cOrder < 0 || cArticle < 0 || cMachine < 0 || cQuantity < 0 || cCycle < 0)
        {
            return new ImportResult(0, 0, ["Pflichtspalten fehlen: Auftrag, Artikel, Maschine, Sollmenge, Solltakt."]);
        }

        int created = 0, updated = 0;
        for (var i = 1; i < lines.Length; i++)
        {
            var cells = lines[i].Split(separator).Select(c => c.Trim().Trim('"')).ToArray();
            string Cell(int c) => c >= 0 && c < cells.Length ? cells[c] : string.Empty;
            try
            {
                var machine = data.MachineByNumber(Cell(cMachine))
                    ?? throw new IncludisException($"Maschine „{Cell(cMachine)}“ unbekannt.");
                var article = data.Articles.All().FirstOrDefault(a => a.Number == Cell(cArticle) && a.PlantId == plantId)
                    ?? SaveAndReturn(new Article(Guid.NewGuid(), plantId, Cell(cArticle), Cell(cArticle), null));
                var tool = cTool >= 0 && Cell(cTool).Length > 0
                    ? data.Tools.All().FirstOrDefault(t => t.Number == Cell(cTool) && t.PlantId == plantId)
                    : null;
                var multiplier = cMultiplier >= 0 && Cell(cMultiplier).Length > 0
                    ? int.Parse(Cell(cMultiplier), CultureInfo.InvariantCulture)
                    : tool?.Multiplier ?? 1;
                var quantity = (long)ParseNumber(Cell(cQuantity));
                var cycle = TimeSpan.FromSeconds(ParseNumber(Cell(cCycle)));
                DateTimeOffset? due = cDue >= 0 && DateTimeOffset.TryParse(Cell(cDue), CultureInfo.GetCultureInfo("de-DE"), DateTimeStyles.AssumeLocal, out var d) ? d : null;
                var operation = cOperation >= 0 ? Cell(cOperation) : null;

                var existing = data.Orders.All().FirstOrDefault(o => o.PlantId == plantId && o.Number == Cell(cOrder) && o.Operation == operation);
                if (existing is { Status: not OrderStatus.Created })
                {
                    errors.Add($"Zeile {i + 1}: Auftrag {Cell(cOrder)} läuft bereits und wurde nicht geändert.");
                    continue;
                }

                var order = new ProductionOrder(existing?.Id ?? Guid.NewGuid(), plantId, Cell(cOrder), article.Id, machine.Id, quantity, cycle, multiplier)
                {
                    ToolId = tool?.Id,
                    Operation = operation,
                    DueDate = due,
                    Source = OrderSource.Erp,
                };
                Create(order);
                if (existing is null)
                {
                    created++;
                }
                else
                {
                    updated++;
                }
            }
            catch (Exception ex) when (ex is IncludisException or FormatException or OverflowException)
            {
                errors.Add($"Zeile {i + 1}: {ex.Message}");
            }
        }

        return new ImportResult(created, updated, errors);

        Article SaveAndReturn(Article a)
        {
            data.Articles.Save(a);
            return a;
        }
    }

    private static double ParseNumber(string text) =>
        double.Parse(text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture);
}
