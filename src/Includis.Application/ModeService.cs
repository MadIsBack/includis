using Includis.Core.Domain;
using Includis.Core.Time;

namespace Includis.Application;

/// <summary>Zeitraum, in dem eine Betriebsart Stillstände mit ihrem Grund bucht.</summary>
public sealed record PhaseBooking(TimeInterval Interval, Guid ReasonId, MachinePhase? Phase);

/// <summary>Betriebsarten Optimieren und Mustern: starten, beenden, Zeiträume.</summary>
public sealed class ModeService(IncludisData data, TimeProvider time)
{
    /// <summary>Laufende Betriebsart einer Maschine.</summary>
    public MachineMode? Current(Guid machineId) =>
        data.Modes.Where(m => m.MachineId == machineId && m.To == null).MaxBy(m => m.From);

    public IReadOnlyList<MachineMode> Overlapping(Guid machineId, TimeInterval period)
    {
        var (start, end) = (period.Start, period.End);
        return [.. data.Modes.Where(m => m.MachineId == machineId && m.From < end && (m.To == null || m.To > start)).OrderBy(m => m.From)];
    }

    /// <summary>Zeitraum der Betriebsart, auf den Betrachtungszeitraum und „jetzt“ gekürzt.</summary>
    public TimeInterval? Clip(MachineMode mode, TimeInterval period)
    {
        var end = mode.To ?? time.GetUtcNow();
        return end > mode.From ? new TimeInterval(mode.From, end).Intersect(period) : null;
    }

    /// <summary>Standardgrund einer Betriebsart (erster Grund mit dieser Betriebsart).</summary>
    public DowntimeReason? DefaultReason(MachinePhase phase) =>
        data.DowntimeReasons.All().Where(r => r.EffectivePhase == phase).OrderBy(r => r.Phase is null ? 1 : 0).ThenBy(r => r.Code).FirstOrDefault();

    /// <summary>Gründe, die für eine Betriebsart wählbar sind (z. B. Rüsten Farbwechsel, Rüsten Werkzeugwechsel).</summary>
    public IReadOnlyList<DowntimeReason> ReasonsFor(MachinePhase phase) =>
        [.. data.DowntimeReasons.All().Where(r => r.EffectivePhase == phase).OrderBy(r => r.Name)];

    /// <summary>
    /// Betriebsart starten. Optimieren nur, während ein Auftrag in Produktion ist; Mustern mit oder ohne Auftrag.
    /// Eine laufende andere Betriebsart wird beendet.
    /// </summary>
    public MachineMode Start(Guid machineId, MachineModeKind kind, Guid? orderId, Guid? reasonId, Guid? userId, int? cavities = null, string? note = null)
    {
        var machine = data.Machines.Get(machineId) ?? throw new IncludisException("Die Maschine gibt es nicht.");
        var phase = kind == MachineModeKind.Optimization ? MachinePhase.Optimization : MachinePhase.Sampling;
        if (reasonId is { } r && data.DowntimeReasons.Get(r)?.EffectivePhase != phase)
        {
            throw new IncludisException("Der Grund passt nicht zur Betriebsart.");
        }

        if (orderId is { } o && data.Orders.Get(o) is null)
        {
            throw new IncludisException("Den Auftrag gibt es nicht.");
        }

        if (kind == MachineModeKind.Optimization && orderId is null)
        {
            throw new IncludisException($"Optimieren geht nur während der Fertigung eines Auftrags an {machine.Number}.");
        }

        if (cavities is < 1)
        {
            throw new IncludisException("Je Hub muss mindestens ein Teil entstehen.");
        }

        if (Current(machineId) is { } running)
        {
            if (running.Kind == kind && running.OrderId == orderId)
            {
                return running;
            }

            End(machineId, userId);
        }

        var mode = new MachineMode(Guid.NewGuid(), machineId, kind, time.GetUtcNow())
        {
            OrderId = orderId,
            ReasonId = reasonId ?? DefaultReason(phase)?.Id,
            Cavities = cavities,
            UserId = userId,
            Note = note,
        };
        data.Modes.Save(mode);
        return mode;
    }

    /// <summary>Laufende Betriebsart beenden; zurück in den normalen Betrieb.</summary>
    public MachineMode? End(Guid machineId, Guid? userId)
    {
        if (Current(machineId) is not { } running)
        {
            return null;
        }

        var ended = running with { To = time.GetUtcNow() };
        data.Modes.Save(ended);
        return ended;
    }
}
