namespace Includis.Core.Domain;

/// <summary>Art eines Messkanals.</summary>
public enum ChannelKind
{
    /// <summary>Prozesswert, z. B. Temperatur oder Druck, mit optionalen Toleranzgrenzen.</summary>
    Process,

    /// <summary>Energiezähler mit fortlaufendem Zählerstand in kWh.</summary>
    EnergyCounter,
}

/// <summary>Messkanal einer Maschine (Prozessdaten oder Energiezähler).</summary>
public sealed record ProcessChannel(Guid Id, Guid MachineId, string Name, string Unit, ChannelKind Kind) : IEntity
{
    /// <summary>Untere Toleranzgrenze; <c>null</c> = keine.</summary>
    public double? Min { get; init; }

    /// <summary>Obere Toleranzgrenze; <c>null</c> = keine.</summary>
    public double? Max { get; init; }
}

/// <summary>Art einer Aufgabe.</summary>
public enum TaskKind
{
    Manual,
    CycleTolerance,
    ProcessLimit,
    Maintenance,
    ToolLife,
}

public enum TaskState
{
    Open,
    Done,
}

/// <summary>
/// Aufgabe (BDA-Job), die bei einer Abweichung entsteht oder manuell angelegt wird und erledigt werden muss.
/// </summary>
public sealed record ShopfloorTask(Guid Id, Guid MachineId, DateTimeOffset CreatedAt, TaskKind Kind, string Title) : IEntity
{
    public string? Details { get; init; }

    public TaskState State { get; init; } = TaskState.Open;

    public DateTimeOffset? DoneAt { get; init; }

    public Guid? DoneBy { get; init; }

    public string? DoneNote { get; init; }

    /// <summary>Schlüssel gegen doppelte Aufgaben zum selben Anlass, solange eine offen ist.</summary>
    public string? SourceKey { get; init; }
}

/// <summary>Bezugsgröße eines Wartungsintervalls.</summary>
public enum MaintenanceBasis
{
    RunHours,
    Strokes,
    Days,
}

/// <summary>Wartungsplan einer Maschine (Condition Monitoring über Zähler).</summary>
public sealed record MaintenancePlan(Guid Id, Guid MachineId, string Name, MaintenanceBasis Basis, double Interval) : IEntity
{
    public DateTimeOffset LastDoneAt { get; init; }

    /// <summary>Warnung ab diesem Anteil des Intervalls.</summary>
    public double WarningShare { get; init; } = 0.9;
}
