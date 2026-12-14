namespace Includis.Simulator;

/// <summary>Phase einer simulierten Maschine: Kein Auftrag → Rüsten → Produktion → Pause → Rüsten → …</summary>
public enum Phase
{
    NoOrder,
    Setup,
    Production,
    Pause,
}

/// <summary>Auftrag, wie ihn der Simulator kennt (über die Nummer in allen Zielen gleich).</summary>
public sealed record SimOrder(string Number, string? Operation, long TargetQuantity, double TargetCycleSeconds, int Cavities)
{
    public string Key => Operation is null ? Number : $"{Number} AG {Operation}";
}

/// <summary>Stillstandsverhalten einer Maschine, aus ihrer eigenen Vergangenheit abgeleitet.</summary>
public sealed record StopProfile(double StopsPerDay, double MedianMinutes, int Samples, bool FromHistory)
{
    /// <summary>Mittelwert der log-normalen Stillstandsdauer: Median × e^(σ²/2).</summary>
    public double MeanStopSeconds(double sigma) => MedianMinutes * 60 * Math.Exp(sigma * sigma / 2);

    /// <summary>Mittlere Laufzeit zwischen zwei Stillständen, so dass im Schnitt <see cref="StopsPerDay"/> herauskommen.</summary>
    public double MeanRunSeconds(DowntimeOptions o) =>
        Math.Max(o.MinMeanRunMinutes * 60, 86_400 / Math.Max(0.01, StopsPerDay) - MeanStopSeconds(o.DurationSigma));
}

/// <summary>
/// Zustand und Signale einer Maschine. Rein rechnerisch, ohne Netz: entscheidet Lauf/Stillstand und Takte und sammelt die
/// Signale mit exaktem Zeitstempel. Der Simulator sendet sie anschließend unverändert an alle Ziele.
/// </summary>
public sealed class MachineSim(string number, SimRandom random, SimOptions options)
{
    public string Number { get; } = number;

    public Phase Phase { get; set; } = Phase.NoOrder;

    /// <summary>Ende von Rüsten bzw. Pause, nächste Suche oder nächster Versuch einer Aktion.</summary>
    public DateTimeOffset PhaseUntil { get; set; }

    public SimOrder? Order { get; set; }

    public DateTimeOffset? ProductionStart { get; set; }

    public DateTimeOffset? PlannedEnd { get; set; }

    /// <summary>Eine Auftragsaktion läuft gerade (Rüsten, Starten, Beenden).</summary>
    public bool Busy { get; set; }

    /// <summary>Beenden ist fällig, aber im letzten Versuch gescheitert.</summary>
    public DateTimeOffset? FinishRetryAt { get; set; }

    public bool Running { get; private set; }

    public DateTimeOffset NextToggle { get; private set; }

    /// <summary>Gezählte Hübe seit dem Start; <c>null</c> bis zum ersten Hub (unbekannt).</summary>
    public long? Strokes { get; private set; }

    public StopProfile Profile { get; set; } = new(12, 8, 0, false);

    public List<SimSignal> Pending { get; } = [];

    // Zähler für die Zusammenfassung
    public long TotalStrokes { get; private set; }

    public long Toggles { get; private set; }

    private DateTimeOffset _cycleStart;
    private double _cycleSeconds;
    private DateTimeOffset _lastProcess = DateTimeOffset.MinValue;
    private double _temperature = 180;
    private double _energy;

    /// <summary>Maschine steht ab <paramref name="at"/> (Rüsten, Pause, Beenden). Meldet „steht“, wenn sie lief.</summary>
    public void Halt(DateTimeOffset at)
    {
        if (Running)
        {
            Running = false;
            Toggles++;
            Pending.Add(new SimSignal(at, SignalKind.Running, 0));
        }

        NextToggle = DateTimeOffset.MaxValue;
    }

    /// <summary>
    /// Auftrag gestartet: Stückzahl unbekannt bis zum ersten Hub, Anlauf-Stillstand von 120 … 280 s, geplantes Ende in 2 … 3 Tagen.
    /// </summary>
    public void BeginProduction(DateTimeOffset at, SimOrder order, DateTimeOffset? plannedEnd = null)
    {
        var o = options.Orders;
        Order = order;
        Phase = Phase.Production;
        ProductionStart = at;
        PlannedEnd = plannedEnd ?? at.AddDays(random.Uniform(o.MinDays, o.MaxDays));
        Strokes = null;
        FinishRetryAt = null;
        var wasRunning = Running;
        Halt(at);
        if (!wasRunning)
        {
            Pending.Add(new SimSignal(at, SignalKind.Running, 0));
        }

        NextToggle = at.AddSeconds(o.StartStopSeconds + random.Uniform(0, o.StartStopExtraSeconds));
    }

    /// <summary>Beim Programmstart läuft ein Auftrag schon: Maschine läuft zunächst.</summary>
    public void ResumeProduction(DateTimeOffset at, SimOrder order, DateTimeOffset productionStart, DateTimeOffset plannedEnd, long strokes)
    {
        Order = order;
        Phase = Phase.Production;
        ProductionStart = productionStart;
        PlannedEnd = plannedEnd;
        Strokes = strokes;
        Running = true;
        Toggles++;
        Pending.Add(new SimSignal(at, SignalKind.Running, 1));
        StartCycle(at);
        NextToggle = at.AddSeconds(RunDuration());
    }

    /// <summary>
    /// Lauf/Stillstand und Takte bis <paramref name="now"/> fortschreiben. Ereignisse bekommen ihren exakten Zeitpunkt,
    /// auch wenn der Simulator hinterherhängt.
    /// </summary>
    public void Advance(DateTimeOffset now)
    {
        if (options.ProcessData)
        {
            Process(now);
        }

        if (Phase != Phase.Production || Order is null)
        {
            return;
        }

        var emitted = 0;
        long aggregated = 0;
        double lastCycle = 0;
        DateTimeOffset lastEnd = default;
        while (true)
        {
            if (Running)
            {
                var stopAt = NextToggle;
                var until = stopAt < now ? stopAt : now;
                while (_cycleStart.AddSeconds(_cycleSeconds) <= until)
                {
                    var end = _cycleStart.AddSeconds(_cycleSeconds);
                    Strokes = (Strokes ?? 0) + 1;
                    TotalStrokes++;
                    if (emitted < options.Cycle.MaxStrokesPerTick)
                    {
                        Pending.Add(new SimSignal(end, SignalKind.CycleTime, Math.Round(_cycleSeconds, 3)));
                        Pending.Add(new SimSignal(end, SignalKind.Stroke, 1));
                        emitted++;
                    }
                    else
                    {
                        aggregated++;
                        lastCycle = _cycleSeconds;
                        lastEnd = end;
                    }

                    StartCycle(end);
                }

                if (stopAt <= now)
                {
                    // Stillstand mitten im Zyklus: dieser Zyklus ist verloren.
                    Running = false;
                    Toggles++;
                    Pending.Add(new SimSignal(stopAt, SignalKind.Running, 0));
                    NextToggle = stopAt.AddSeconds(StopDuration());
                    continue;
                }

                break;
            }

            if (NextToggle <= now)
            {
                Running = true;
                Toggles++;
                Pending.Add(new SimSignal(NextToggle, SignalKind.Running, 1));
                StartCycle(NextToggle);
                NextToggle = NextToggle.AddSeconds(RunDuration());
                continue;
            }

            break;
        }

        if (aggregated > 0)
        {
            Pending.Add(new SimSignal(lastEnd, SignalKind.CycleTime, Math.Round(lastCycle, 3)));
            Pending.Add(new SimSignal(lastEnd, SignalKind.Stroke, aggregated));
        }
    }

    /// <summary>Ende erreicht: geplantes Ende oder Teile ≥ Sollmenge × 1,1, aber frühestens 30 min nach dem Start.</summary>
    public bool FinishDue(DateTimeOffset now)
    {
        if (Phase != Phase.Production || Order is null || ProductionStart is null)
        {
            return false;
        }

        if (FinishRetryAt is { } retry && now < retry)
        {
            return false;
        }

        if (PlannedEnd is { } end && now >= end)
        {
            return true;
        }

        var parts = (Strokes ?? 0) * Math.Max(1, Order.Cavities);
        return Order.TargetQuantity > 0
            && parts >= Order.TargetQuantity * options.Orders.EndQuantityFactor
            && now >= ProductionStart.Value.AddMinutes(options.Orders.MinRunMinutes);
    }

    /// <summary>Laufzeit bis zum nächsten Stillstand: exponentialverteilt, mindestens 120 s.</summary>
    public double RunDuration() =>
        Math.Max(options.Downtime.MinRunSeconds, random.Exponential(Profile.MeanRunSeconds(options.Downtime)));

    /// <summary>Stillstandsdauer: log-normal um den Median der Maschine, 120 s … 240 min.</summary>
    public double StopDuration()
    {
        var d = options.Downtime;
        return Math.Clamp(random.LogNormal(Profile.MedianMinutes * 60, d.DurationSigma), d.MinStopSeconds, d.MaxStopMinutes * 60);
    }

    /// <summary>Dauer eines Zyklus: Solltakt × (1 + Abweichung), normalverteilt 3 %, höchstens ±10 %, mindestens 0,5 s.</summary>
    public double CycleDuration(double target)
    {
        var c = options.Cycle;
        var deviation = Math.Clamp(c.Spread * random.Gaussian(), -c.MaxDeviation, c.MaxDeviation);
        return Math.Max(c.MinSeconds, target * (1 + deviation));
    }

    private void StartCycle(DateTimeOffset at)
    {
        _cycleStart = at;
        var target = Order?.TargetCycleSeconds is > 0 and var t ? t : options.Cycle.DefaultSeconds;
        _cycleSeconds = CycleDuration(target);
    }

    private void Process(DateTimeOffset now)
    {
        if ((now - _lastProcess).TotalSeconds < 10)
        {
            return;
        }

        _lastProcess = now;
        _temperature = Math.Clamp(_temperature + (Running ? 0.4 : -0.6) + random.Uniform(-0.5, 0.5), 150, 240);
        _energy += Running ? 0.05 : 0.008;
        Pending.Add(new SimSignal(now, SignalKind.Process, Math.Round(_temperature, 1), "Temperatur"));
        Pending.Add(new SimSignal(now, SignalKind.Process, Math.Round(_energy, 3), "Energie"));
    }
}
