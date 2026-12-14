using System.Globalization;

namespace Includis.Simulator;

/// <summary>Bereiche im Tageslog.</summary>
public enum LogArea
{
    Start,
    Auftrag,
    Abweichung,
    Signal,
    Stillstand,
    Vergleich,
    Zusammenfassung,
}

/// <summary>
/// Tageslog (eine Datei je Tag) und Konsole. Abweichungen zwischen den Zielen stehen unter „Abweichung“.
/// </summary>
public sealed class SimLog(string? directory, ILogger? logger = null, TimeProvider? time = null)
{
    private readonly Lock _lock = new();
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <summary>Für Tests: alle Einträge im Speicher.</summary>
    public List<(LogArea Area, string Text)> Entries { get; } = [];

    public int Deviations { get; private set; }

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

            if (area == LogArea.Abweichung)
            {
                Deviations++;
            }

            if (directory is not null)
            {
                Directory.CreateDirectory(directory);
                var file = Path.Combine(directory, $"inclsim-{now:yyyyMMdd}.log");
                File.AppendAllText(file, string.Create(CultureInfo.InvariantCulture, $"{now:HH:mm:ss.fff} [{area}] {text}{Environment.NewLine}"));
            }
        }

        if (area == LogArea.Abweichung)
        {
            logger?.LogWarning("[{Area}] {Text}", area, text);
        }
        else
        {
            logger?.LogInformation("[{Area}] {Text}", area, text);
        }
    }
}
