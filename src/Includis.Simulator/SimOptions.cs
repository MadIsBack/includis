namespace Includis.Simulator;

/// <summary>Der INCLUDIS-Server, den der Simulator mit Daten versorgt (Demosystem).</summary>
public sealed class SimServer
{
    public string Url { get; set; } = "http://localhost:5298";

    /// <summary>API-Schlüssel (Includis:ApiKeys bzw. WriteApiKeys des Servers).</summary>
    public string ApiKey { get; set; } = string.Empty;
}

/// <summary>Alle Einstellungen des Simulators (Abschnitt „Simulator“ in appsettings.json).</summary>
public sealed class SimOptions
{
    public SimServer Server { get; set; } = new();

    public int Seed { get; set; } = 20261102;

    public double TickSeconds { get; set; } = 1;

    /// <summary>Nur protokollieren: liest, entscheidet und schreibt ins Log, sendet aber nichts an den Server.</summary>
    public bool DryRun { get; set; }

    /// <summary>Bis zu diesem Zeitpunkt wartet der Simulator.</summary>
    public DateTimeOffset? StartAt { get; set; }

    /// <summary>Feste Liste von Maschinennummern; leer = alle Maschinen (keine Handarbeitsplätze).</summary>
    public List<string> Machines { get; set; } = [];

    /// <summary>
    /// Maschinen mit eingetragener Signalquelle (z. B. „modbus://…“) auslassen, damit echte Signale nicht überlagert werden.
    /// Quellen, die mit „sim“ beginnen, gelten als simuliert.
    /// </summary>
    public bool SkipMachinesWithSignalSource { get; set; } = true;

    /// <summary>Zusammenfassung im Log alle n Minuten.</summary>
    public int SummaryMinutes { get; set; } = 30;

    public string LogDirectory { get; set; } = "logs";

    public string StateFile { get; set; } = "inclsim-state.json";

    /// <summary>Personalnummer, mit der gebucht wird (braucht die Tätigkeiten). Leer = als API-Schlüssel ohne Benutzer.</summary>
    public string? PersonnelNumber { get; set; }

    /// <summary>Prozesswert „Temperatur“ und Energiezähler „Energie“ mitsenden (für Prozessdaten- und Energieseiten).</summary>
    public bool ProcessData { get; set; } = true;

    public DowntimeOptions Downtime { get; set; } = new();

    public CycleOptions Cycle { get; set; } = new();

    public OrderOptions Orders { get; set; } = new();

    public ReasonOptions Reasons { get; set; } = new();

}

/// <summary>Lauf und Stillstand während der Produktion.</summary>
public sealed class DowntimeOptions
{
    public int StatisticDays { get; set; } = 30;

    /// <summary>Längere Stillstände (Wochenende, Betriebsruhe) zählen nicht zur Statistik.</summary>
    public double MaxStatisticStopMinutes { get; set; } = 480;

    /// <summary>Weniger Stillstände in der Statistik: Standardwerte.</summary>
    public int MinStatisticStops { get; set; } = 3;

    public double DefaultStopsPerDay { get; set; } = 12;

    public double DefaultMedianMinutes { get; set; } = 8;

    /// <summary>Streuung der Stillstandsdauer (log-normal, Sigma).</summary>
    public double DurationSigma { get; set; } = 0.8;

    /// <summary>Einmalige Veränderung der Häufigkeit je Maschine (Standardabweichung, Anteil).</summary>
    public double FrequencySpread { get; set; } = 0.15;

    /// <summary>Mindestlaufzeit zwischen zwei Stillständen.</summary>
    public double MinRunSeconds { get; set; } = 60;

    /// <summary>Untergrenze für die mittlere Laufzeit zwischen zwei Stillständen.</summary>
    public double MinMeanRunMinutes { get; set; } = 4;

    /// <summary>Mindeststillstand; unter der Kurzstillstand-Schwelle der Maschine (Standard 60 s) entstehen Kurzstillstände.</summary>
    public double MinStopSeconds { get; set; } = 20;

    public double MaxStopMinutes { get; set; } = 240;
}

/// <summary>Taktzeiten.</summary>
public sealed class CycleOptions
{
    /// <summary>Standardabweichung je Zyklus (Anteil vom Soll-Takt).</summary>
    public double Spread { get; set; } = 0.03;

    /// <summary>Höchste Abweichung je Zyklus (Anteil vom Soll-Takt).</summary>
    public double MaxDeviation { get; set; } = 0.10;

    public double MinSeconds { get; set; } = 0.5;

    public double DefaultSeconds { get; set; } = 30;

    /// <summary>Höchstzahl Hübe, die in einem Schritt nachgezählt werden.</summary>
    public int MaxStrokesPerTick { get; set; } = 1000;
}

/// <summary>Auftragswechsel: Rüsten, Starten, Beenden.</summary>
public sealed class OrderOptions
{
    public double MinDays { get; set; } = 2;

    public double MaxDays { get; set; } = 3;

    /// <summary>Ende bei Teile ≥ Sollmenge × Faktor.</summary>
    public double EndQuantityFactor { get; set; } = 1.1;

    public double MinRunMinutes { get; set; } = 30;

    public double SetupFactorMin { get; set; } = 0.8;

    public double SetupFactorMax { get; set; } = 1.5;

    public double DefaultSetupMinutes { get; set; } = 30;

    public double PauseMinMinutes { get; set; } = 1;

    public double PauseMaxMinutes { get; set; } = 15;

    /// <summary>Anlauf nach dem Start: Mindeststillstand plus 0 … <see cref="StartStopExtraSeconds"/>.</summary>
    public double StartStopSeconds { get; set; } = 120;

    public double StartStopExtraSeconds { get; set; } = 160;

    /// <summary>Beim Programmstart: endet ein laufender Auftrag in weniger als 30 min, endet er zufällig in 30 … 240 min.</summary>
    public double StartupEndMinMinutes { get; set; } = 30;

    public double StartupEndMaxMinutes { get; set; } = 240;

    public double InitialSearchMinSeconds { get; set; } = 10;

    public double InitialSearchMaxSeconds { get; set; } = 120;

    /// <summary>Auswahl: älteste (kleinste Nummer) oder zufällig.</summary>
    public bool PickRandom { get; set; }

    public bool CreateOrders { get; set; } = true;

    public string Prefix { get; set; } = "SIM";

    public bool ChangeArticle { get; set; } = true;

    /// <summary>Wie weit zurück Rüstzustände gelesen werden, um Artikel und Vorlagen der Maschine zu finden.</summary>
    public int HistoryDays { get; set; } = 90;

    public double RetrySearchMinutes { get; set; } = 15;

    public double RetryStartMinutes { get; set; } = 5;

    public double RetryFinishMinutes { get; set; } = 15;

    public double ActionTimeoutSeconds { get; set; } = 120;

    /// <summary>Code des Rüstgrundes, der beim Rüsten mitgegeben wird; leer = ohne Grund.</summary>
    public string? SetupReasonCode { get; set; }
}

/// <summary>Gründe nachbuchen wie ein Werker.</summary>
public sealed class ReasonOptions
{
    public bool Enabled { get; set; } = true;

    public double RatePerDay { get; set; } = 1;

    public double WindowMinDays { get; set; }

    public double WindowMaxDays { get; set; } = 3;

    /// <summary>Nur Stillstände ohne Grund oder mit dem Standardgrund für ungebuchte Stillstände (wie „nicht gebucht“ in 8.5).</summary>
    public bool OnlyUnbooked { get; set; } = true;

    /// <summary>Codes, die nie als Grund gewählt werden. Rüsten, Betriebsarten und der Standardgrund sind immer ausgeschlossen.</summary>
    public List<string> ExcludedCodes { get; set; } = [];

    /// <summary>Gewichtung nach den Gründen der letzten n Tage.</summary>
    public int WeightDays { get; set; } = 90;
}
