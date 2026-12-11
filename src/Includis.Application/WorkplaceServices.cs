using System.Globalization;
using Includis.Calendar;
using Includis.Core.Domain;
using Includis.Core.Security;

namespace Includis.Application;

/// <summary>Überträgt fertige Etikettendaten an einen Drucker.</summary>
public interface ILabelTransport
{
    Task SendAsync(LabelPrinter printer, string content, CancellationToken cancellationToken);
}

/// <summary>Ablage der Dateien von Dokumenten (Zeichnungen, Anweisungen).</summary>
public interface IDocumentStore
{
    Task SaveAsync(Guid id, Stream content, CancellationToken cancellationToken);

    Stream? Open(Guid id);

    void Delete(Guid id);
}

/// <summary>Etikettendruck am Arbeitsplatz mit Platzhaltern.</summary>
public sealed class LabelService(IncludisData data, ILabelTransport transport, TimeProvider time)
{
    public static readonly IReadOnlyList<string> Placeholders =
        ["{Auftrag}", "{Arbeitsgang}", "{Artikel}", "{Artikelname}", "{Menge}", "{Behaelter}", "{Datum}", "{Uhrzeit}", "{Maschine}", "{Werker}"];

    public const string ExampleZpl = "^XA\n^CF0,40\n^FO40,40^FDAuftrag {Auftrag}/{Arbeitsgang}^FS\n^FO40,100^FDArtikel {Artikel}^FS\n^CF0,30\n^FO40,150^FD{Artikelname}^FS\n^FO40,200^FDMenge {Menge}  Behaelter {Behaelter}^FS\n^FO40,250^FD{Datum} {Uhrzeit}  {Maschine}  {Werker}^FS\n^BY3,2,80\n^FO40,300^BCN,80,Y,N,N^FD{Auftrag}-{Behaelter}^FS\n^XZ";

    public string Render(LabelTemplate template, ProductionOrder order, long quantity, int container, User? user)
    {
        var machine = data.Machines.Get(order.MachineId);
        var article = data.Articles.Get(order.ArticleId);
        var tz = machine is null ? TimeZoneInfo.Utc : data.TimeZoneOf(machine);
        var now = TimeZoneInfo.ConvertTime(time.GetUtcNow(), tz);
        var de = CultureInfo.GetCultureInfo("de-DE");
        return template.Content
            .Replace("{Auftrag}", Clean(order.Number))
            .Replace("{Arbeitsgang}", Clean(order.Operation ?? string.Empty))
            .Replace("{Artikel}", Clean(article?.Number ?? string.Empty))
            .Replace("{Artikelname}", Clean(article?.Name ?? string.Empty))
            .Replace("{Menge}", quantity.ToString(de))
            .Replace("{Behaelter}", container.ToString(de))
            .Replace("{Datum}", now.ToString("dd.MM.yyyy", de))
            .Replace("{Uhrzeit}", now.ToString("HH:mm", de))
            .Replace("{Maschine}", Clean(machine?.Number ?? string.Empty))
            .Replace("{Werker}", Clean(user?.DisplayName ?? string.Empty));
    }

    public async Task PrintAsync(Guid templateId, Guid printerId, Guid orderId, long quantity, int copies, User? user, CancellationToken ct)
    {
        var template = data.LabelTemplates.Get(templateId) ?? throw new IncludisException("Die Etikettenvorlage gibt es nicht.");
        var printer = data.LabelPrinters.Get(printerId) ?? throw new IncludisException("Den Drucker gibt es nicht.");
        var order = data.Orders.Get(orderId) ?? throw new IncludisException("Den Auftrag gibt es nicht.");
        if (copies is < 1 or > 100)
        {
            throw new IncludisException("Es können 1 bis 100 Etiketten auf einmal gedruckt werden.");
        }

        var content = string.Concat(Enumerable.Range(1, copies).Select(i => Render(template, order, quantity, i, user)));
        try
        {
            await transport.SendAsync(printer, content, ct);
        }
        catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException or TimeoutException)
        {
            throw new IncludisException($"Drucker {printer.Name} nicht erreichbar: {ex.Message}");
        }
    }

    /// <summary>ZPL-Steuerzeichen aus Daten entfernen, damit Inhalte das Etikett nicht verändern.</summary>
    private static string Clean(string value) => value.Replace("^", string.Empty).Replace("~", string.Empty);
}

/// <summary>Zeichnungen und Arbeitsanweisungen am Arbeitsplatz.</summary>
public sealed class DocumentService(IncludisData data, IDocumentStore store, TimeProvider time)
{
    private static readonly string[] AllowedTypes = ["application/pdf", "image/png", "image/jpeg", "image/gif", "image/webp", "image/svg+xml"];

    public async Task<WorkDocument> UploadAsync(Guid? articleId, string name, string fileName, string contentType, Stream content, CancellationToken ct)
    {
        if (!AllowedTypes.Contains(contentType))
        {
            throw new IncludisException("Erlaubt sind PDF und Bilder (PNG, JPEG, GIF, WebP, SVG).");
        }

        var doc = new WorkDocument(Guid.NewGuid(), articleId, name, Path.GetFileName(fileName), contentType) { UploadedAt = time.GetUtcNow() };
        await store.SaveAsync(doc.Id, content, ct);
        data.Documents.Save(doc);
        return doc;
    }

    public IReadOnlyList<WorkDocument> ForArticle(Guid articleId) =>
        [.. data.Documents.All().Where(d => d.ArticleId == articleId).OrderBy(d => d.Name)];

    public (WorkDocument Document, Stream Content)? Open(Guid id) =>
        data.Documents.Get(id) is { } doc && store.Open(id) is { } stream ? (doc, stream) : null;

    public void Delete(Guid id)
    {
        store.Delete(id);
        data.Documents.Delete(id);
    }
}

/// <summary>Ergebnis eines Stammdaten-Imports.</summary>
public sealed record MasterDataImportResult(int Created, int Updated, IReadOnlyList<string> Errors);

/// <summary>Was importiert wird.</summary>
public enum MasterDataKind
{
    Machines,
    Tools,
    Articles,
    DowntimeReasons,
    Users,
}

/// <summary>
/// Stammdaten-Import aus CSV, z. B. für die Übernahme aus INCLUDIS 8.5. Vorhandene Einträge werden über
/// die Nummer erkannt und aktualisiert.
/// </summary>
public sealed class MasterDataImportService(IncludisData data)
{
    public static string Template(MasterDataKind kind) => kind switch
    {
        MasterDataKind.Machines => "Nummer;Name;Gruppe;Kurzstillstand_s",
        MasterDataKind.Tools => "Nummer;Name;Multiplikator;Standmenge",
        MasterDataKind.Articles => "Nummer;Name;Solltakt_s",
        MasterDataKind.DowntimeReasons => "Kuerzel;Name;Geplant;Kategorie",
        MasterDataKind.Users => "Login;Name;Personalnummer;RFID;Rolle",
        _ => string.Empty,
    };

    public MasterDataImportResult Import(MasterDataKind kind, string csv, Guid plantId)
    {
        var lines = csv.Replace("\r", string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length < 2)
        {
            return new MasterDataImportResult(0, 0, ["Die Datei enthält keine Daten."]);
        }

        var separator = lines[0].Contains(';') ? ';' : ',';
        var header = lines[0].Split(separator).Select(h => h.Trim().Trim('"').ToLowerInvariant()).ToList();
        int created = 0, updated = 0;
        var errors = new List<string>();

        for (var i = 1; i < lines.Length; i++)
        {
            var cells = lines[i].Split(separator).Select(c => c.Trim().Trim('"')).ToArray();
            string Get(string name) => header.IndexOf(name) is var idx and >= 0 && idx < cells.Length ? cells[idx] : string.Empty;
            double Number(string name) => double.TryParse(Get(name).Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0;
            try
            {
                var isNew = kind switch
                {
                    MasterDataKind.Machines => ImportMachine(Get("nummer"), Get("name"), Get("gruppe"), Number("kurzstillstand_s"), plantId),
                    MasterDataKind.Tools => ImportTool(Get("nummer"), Get("name"), (int)Math.Max(1, Number("multiplikator")), (long)Number("standmenge"), plantId),
                    MasterDataKind.Articles => ImportArticle(Get("nummer"), Get("name"), Number("solltakt_s"), plantId),
                    MasterDataKind.DowntimeReasons => ImportReason(Get("kuerzel"), Get("name"), Get("geplant"), Get("kategorie")),
                    MasterDataKind.Users => ImportUser(Get("login"), Get("name"), Get("personalnummer"), Get("rfid"), Get("rolle")),
                    _ => throw new IncludisException("Unbekannte Art."),
                };
                if (isNew)
                {
                    created++;
                }
                else
                {
                    updated++;
                }
            }
            catch (IncludisException ex)
            {
                errors.Add($"Zeile {i + 1}: {ex.Message}");
            }
        }

        return new MasterDataImportResult(created, updated, errors);
    }

    private static void Require(string value, string field)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new IncludisException($"{field} fehlt.");
        }
    }

    private bool ImportMachine(string number, string name, string group, double shortStop, Guid plantId)
    {
        Require(number, "Nummer");
        var existing = data.MachineByNumber(number);
        data.Machines.Save((existing ?? new Machine(Guid.NewGuid(), plantId, number, name)) with
        {
            Name = string.IsNullOrEmpty(name) ? existing?.Name ?? number : name,
            ShortStopThreshold = shortStop > 0 ? TimeSpan.FromSeconds(shortStop) : existing?.ShortStopThreshold ?? TimeSpan.FromSeconds(60),
        });
        if (!string.IsNullOrWhiteSpace(group))
        {
            // Gruppe über ihren Namen (bei Bedarf anlegen) und Maschine zuordnen.
            var machine = data.MachineByNumber(number)!;
            var g = data.Groups.All().FirstOrDefault(x => string.Equals(x.Name, group.Trim(), StringComparison.CurrentCultureIgnoreCase))
                ?? new MachineGroup(Guid.NewGuid(), plantId, group.Trim());
            if (!g.MachineIds.Contains(machine.Id))
            {
                data.Groups.Save(g with { MachineIds = [.. g.MachineIds, machine.Id] });
            }
        }

        return existing is null;
    }

    private bool ImportTool(string number, string name, int multiplier, long life, Guid plantId)
    {
        Require(number, "Nummer");
        var existing = data.Tools.All().FirstOrDefault(t => t.Number == number && t.PlantId == plantId);
        data.Tools.Save((existing ?? new Tool(Guid.NewGuid(), plantId, number, name, multiplier)) with
        {
            Name = string.IsNullOrEmpty(name) ? existing?.Name ?? number : name,
            Multiplier = multiplier,
            ToolLifeStrokes = life > 0 ? life : existing?.ToolLifeStrokes,
        });
        return existing is null;
    }

    private bool ImportArticle(string number, string name, double cycle, Guid plantId)
    {
        Require(number, "Nummer");
        var existing = data.Articles.All().FirstOrDefault(a => a.Number == number && a.PlantId == plantId);
        data.Articles.Save(new Article(existing?.Id ?? Guid.NewGuid(), plantId, number, string.IsNullOrEmpty(name) ? existing?.Name ?? number : name,
            cycle > 0 ? TimeSpan.FromSeconds(cycle) : existing?.TargetCycle)
        {
            Materials = existing?.Materials ?? [],
        });
        return existing is null;
    }

    private bool ImportReason(string code, string name, string planned, string category)
    {
        Require(code, "Kürzel");
        var existing = data.DowntimeReasons.All().FirstOrDefault(r => r.Code == code);
        var isPlanned = planned.Trim().ToLowerInvariant() is "ja" or "j" or "1" or "x" or "true" or "geplant";
        data.DowntimeReasons.Save((existing ?? new DowntimeReason(Guid.NewGuid(), code, name, DowntimeStatus.Unplanned)) with
        {
            Name = string.IsNullOrEmpty(name) ? existing?.Name ?? code : name,
            Status = isPlanned ? DowntimeStatus.Planned : DowntimeStatus.Unplanned,
            Category = string.IsNullOrEmpty(category) ? existing?.Category : category,
        });
        return existing is null;
    }

    private bool ImportUser(string login, string name, string personnel, string rfid, string role)
    {
        Require(login, "Login");
        var existing = data.Users.All().FirstOrDefault(u => string.Equals(u.Login, login, StringComparison.OrdinalIgnoreCase));
        var user = (existing ?? new User(Guid.NewGuid(), login, name)) with
        {
            DisplayName = string.IsNullOrEmpty(name) ? existing?.DisplayName ?? login : name,
            PersonnelNumber = string.IsNullOrEmpty(personnel) ? existing?.PersonnelNumber : personnel,
            RfidCode = string.IsNullOrEmpty(rfid) ? existing?.RfidCode : rfid,
        };
        data.Users.Save(user);
        if (!string.IsNullOrEmpty(role))
        {
            var r = data.Roles.All().FirstOrDefault(x => string.Equals(x.Name, role, StringComparison.OrdinalIgnoreCase))
                ?? throw new IncludisException($"Rolle „{role}“ unbekannt.");
            if (!data.RoleAssignments.All().Any(a => a.UserId == user.Id && a.RoleId == r.Id))
            {
                data.RoleAssignments.Save(new RoleAssignment(Guid.NewGuid(), user.Id, r.Id, []));
            }
        }

        return existing is null;
    }
}
