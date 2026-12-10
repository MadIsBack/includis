using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;
using Includis.Application;
using Includis.Core.Domain;
using Includis.Core.Time;

namespace Includis.Infrastructure;

/// <summary>JSON-Einstellungen für die Dateiablage.</summary>
public static class StorageJson
{
    public static JsonSerializerOptions Options { get; } = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
        Converters = { new JsonStringEnumConverter() },
    };
}

/// <summary>
/// Übergangsablage: eine JSON-Datei je Entitätstyp, vollständig im Speicher gehalten.
/// Ausreichend für Entwicklung und Pilot; wird durch EF Core ersetzt.
/// </summary>
public sealed class JsonFileRepository<T> : IRepository<T>
    where T : class, IEntity
{
    private readonly string _path;
    private readonly Lock _lock = new();
    private readonly Dictionary<Guid, T> _items;

    public JsonFileRepository(string directory)
    {
        Directory.CreateDirectory(directory);
        _path = Path.Combine(directory, typeof(T).Name + ".json");
        _items = File.Exists(_path)
            ? (JsonSerializer.Deserialize<List<T>>(File.ReadAllText(_path), StorageJson.Options) ?? []).ToDictionary(i => i.Id)
            : [];
    }

    public IReadOnlyList<T> All()
    {
        lock (_lock)
        {
            return [.. _items.Values];
        }
    }

    public T? Get(Guid id)
    {
        lock (_lock)
        {
            return _items.GetValueOrDefault(id);
        }
    }

    public void Save(T entity)
    {
        lock (_lock)
        {
            _items[entity.Id] = entity;
            Flush();
        }
    }

    public void Delete(Guid id)
    {
        lock (_lock)
        {
            if (_items.Remove(id))
            {
                Flush();
            }
        }
    }

    private void Flush()
    {
        var temp = _path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(_items.Values.ToList(), StorageJson.Options));
        File.Move(temp, _path, overwrite: true);
    }
}

/// <summary>
/// Rohsignale als JSON-Lines: eine Datei je Maschine und UTC-Tag. Tagesdateien werden im Speicher gepuffert.
/// </summary>
public sealed class FileSignalStore(string directory) : ISignalStore
{
    private const int MaxCachedDays = 4000;
    private readonly ConcurrentDictionary<(Guid, DateOnly), List<SignalRecord>> _cache = new();
    private readonly Lock _writeLock = new();

    public void Append(IReadOnlyCollection<SignalRecord> signals)
    {
        lock (_writeLock)
        {
            foreach (var group in signals.OrderBy(s => s.Timestamp).GroupBy(s => (s.MachineId, Day(s.Timestamp))))
            {
                var path = PathOf(group.Key.MachineId, group.Key.Item2);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.AppendAllLines(path, group.Select(s => JsonSerializer.Serialize(s, StorageJson.Options)));
                if (_cache.TryGetValue(group.Key, out var cached))
                {
                    lock (cached)
                    {
                        cached.AddRange(group);
                        cached.Sort((a, b) => a.Timestamp.CompareTo(b.Timestamp));
                    }
                }
            }
        }
    }

    public IReadOnlyList<SignalRecord> Read(Guid machineId, TimeInterval period)
    {
        var result = new List<SignalRecord>();
        for (var day = Day(period.Start); day <= Day(period.End); day = day.AddDays(1))
        {
            var list = Load(machineId, day);
            lock (list)
            {
                result.AddRange(list.Where(s => s.Timestamp >= period.Start && s.Timestamp < period.End));
            }
        }

        return result;
    }

    public SignalRecord? LastBefore(Guid machineId, SignalKind kind, DateTimeOffset instant)
    {
        for (var day = Day(instant); day >= Day(instant).AddDays(-31); day = day.AddDays(-1))
        {
            var list = Load(machineId, day);
            lock (list)
            {
                var hit = list.LastOrDefault(s => s.Kind == kind && s.Timestamp < instant);
                if (hit is not null)
                {
                    return hit;
                }
            }
        }

        return null;
    }

    private List<SignalRecord> Load(Guid machineId, DateOnly day)
    {
        if (_cache.Count > MaxCachedDays)
        {
            _cache.Clear();
        }

        return _cache.GetOrAdd((machineId, day), key =>
        {
            var path = PathOf(key.Item1, key.Item2);
            if (!File.Exists(path))
            {
                return [];
            }

            lock (_writeLock)
            {
                return [.. File.ReadLines(path)
                    .Where(l => l.Length > 0)
                    .Select(l => JsonSerializer.Deserialize<SignalRecord>(l, StorageJson.Options)!)
                    .OrderBy(s => s.Timestamp)];
            }
        });
    }

    private string PathOf(Guid machineId, DateOnly day) =>
        Path.Combine(directory, "signals", machineId.ToString("N"), $"{day:yyyy-MM-dd}.jsonl");

    private static DateOnly Day(DateTimeOffset t) => DateOnly.FromDateTime(t.UtcDateTime);
}

/// <summary>E-Mail-Versand über SMTP (System.Net.Mail).</summary>
public sealed class SmtpNotificationSender(SmtpOptions options) : INotificationSender
{
    public async Task SendAsync(IReadOnlyCollection<string> recipients, string subject, string body, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(options.Host) || recipients.Count == 0)
        {
            return;
        }

        using var client = new System.Net.Mail.SmtpClient(options.Host, options.Port) { EnableSsl = options.EnableSsl };
        if (!string.IsNullOrEmpty(options.User))
        {
            client.Credentials = new System.Net.NetworkCredential(options.User, options.Password);
        }

        using var message = new System.Net.Mail.MailMessage { From = new System.Net.Mail.MailAddress(options.From), Subject = subject, Body = body };
        foreach (var r in recipients)
        {
            message.To.Add(r);
        }

        try
        {
            await client.SendMailAsync(message, cancellationToken);
        }
        catch (Exception ex) when (ex is System.Net.Mail.SmtpException or InvalidOperationException or IOException)
        {
            // Alarme dürfen die Erfassung nie stören; Fehler landen im Log des Dienstes.
            Console.Error.WriteLine($"E-Mail-Versand fehlgeschlagen: {ex.Message}");
        }
    }
}

public sealed class SmtpOptions
{
    public string? Host { get; set; }

    public int Port { get; set; } = 587;

    public bool EnableSsl { get; set; } = true;

    public string? User { get; set; }

    public string? Password { get; set; }

    public string From { get; set; } = "includis@localhost";
}
