using System.Globalization;

namespace Includis.Simulator;

/// <summary>Bereiche im Tageslog.</summary>
public enum LogArea
{
    Start,
    Auftrag,
    Warnung,
    Signal,
    Stillstand,
    Zusammenfassung,
}

/// <summary>
/// Tageslog (eine Datei je Tag) und Konsole. Fehlgeschlagene Aktionen und Verbindungsprobleme stehen unter „Warnung“.
/// </summary>
public sealed class SimLog(string? directory, ILogger? logger = null, TimeProvider? time = null)
{
    private readonly Lock _lock = new();
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <summary>Für Tests: alle Einträge im Speicher.</summary>
    public List<(LogArea Area, string Text)> Entries { get; } = [];

    public int Warnings { get; private set; }

    public void Write(LogArea area, string text)
    {
        var now = _time.GetLocalNow();
        lock (_lock)
        {
            Entries.Add((area, text));
            if (Entries.Count > 10_000)
            {
                Entries.RemoveRange(0, 5_000);
            }

            if (area == LogArea.Warnung)
            {
                Warnings++;
            }

            if (directory is not null)
            {
                Directory.CreateDirectory(directory);
                var file = Path.Combine(directory, $"inclsim-{now:yyyyMMdd}.log");
                File.AppendAllText(file, string.Create(CultureInfo.InvariantCulture, $"{now:HH:mm:ss.fff} [{area}] {text}{Environment.NewLine}"));
            }
        }

        if (area == LogArea.Warnung)
        {
            logger?.LogWarning("[{Area}] {Text}", area, text);
        }
        else
        {
            logger?.LogInformation("[{Area}] {Text}", area, text);
        }
    }
}
