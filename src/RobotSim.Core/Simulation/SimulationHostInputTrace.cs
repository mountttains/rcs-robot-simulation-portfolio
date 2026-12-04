namespace RobotSim.Core.Simulation;

/// <summary>宿主输入轨迹中的单个事件类别。</summary>
public enum SimulationHostTraceEntryKind
{
    Lifecycle = 1,
    PumpStarted = 2,
    PumpCompleted = 3,
    CommandStarted = 4,
    CommandCompleted = 5,
    CommandFailed = 6,
    StateChanged = 7,
    Exception = 8,
}

/// <summary>宿主异常发生时正在执行的阶段。</summary>
public enum SimulationHostFailurePhase
{
    Lifecycle = 1,
    DrainCommands = 2,
    AdvanceClock = 3,
    FleetStep = 4,
    Snapshot = 5,
    StepObserver = 6,
    TaskBindings = 7,
    TaskEvents = 8,
    InvariantSupervisor = 9,
    PublishSnapshot = 10,
    Other = 11,
}

/// <summary>不拥有运行对象的单条宿主输入记录。</summary>
public sealed record SimulationHostTraceEntry
{
    public const int MaxDetailCharacters = 4_096;

    public SimulationHostTraceEntry(
        long sequence,
        SimulationHostTraceEntryKind kind,
        long tickCount,
        double simulatedSeconds,
        long? commandId,
        string detail)
    {
        if (sequence <= 0
            || !Enum.IsDefined(kind)
            || tickCount < 0
            || !double.IsFinite(simulatedSeconds)
            || simulatedSeconds < 0.0
            || commandId is < 0
            || !IsDetail(detail))
        {
            throw new ArgumentException(
                "宿主输入轨迹条目包含非法序号、时间、命令号或文本。");
        }

        Sequence = sequence;
        Kind = kind;
        TickCount = tickCount;
        SimulatedSeconds = simulatedSeconds;
        CommandId = commandId;
        Detail = detail;
    }

    public long Sequence { get; }

    public SimulationHostTraceEntryKind Kind { get; }

    public long TickCount { get; }

    public double SimulatedSeconds { get; }

    public long? CommandId { get; }

    public string Detail { get; }

    private static bool IsDetail(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Length <= MaxDetailCharacters
        && value.All(character => !char.IsControl(character))
        && string.Equals(
            value,
            value.Trim(),
            StringComparison.Ordinal);
}

/// <summary>
/// 宿主异常邻近的有界输入轨迹。它用于解释故障发生前后的输入与推进阶段，
/// 不单独构成可重放命令序列。
/// </summary>
public sealed record SimulationHostInputTrace
{
    public const int Capacity = 128;

    public SimulationHostInputTrace(
        SimulationHostFailurePhase failurePhase,
        SimulationRunState runStateAtFailure,
        long faultTickCount,
        double faultSimulatedSeconds,
        IReadOnlyList<SimulationHostTraceEntry> entries,
        long droppedEntryCount)
    {
        ArgumentNullException.ThrowIfNull(entries);
        SimulationHostTraceEntry[] snapshot = entries.ToArray();
        if (!Enum.IsDefined(failurePhase)
            || !Enum.IsDefined(runStateAtFailure)
            || faultTickCount < 0
            || !double.IsFinite(faultSimulatedSeconds)
            || faultSimulatedSeconds < 0.0
            || snapshot.Length > Capacity
            || snapshot.Any(entry => entry is null)
            || droppedEntryCount < 0)
        {
            throw new ArgumentException(
                "宿主输入轨迹包含非法失败阶段、入口数量或时间。");
        }

        for (int index = 1; index < snapshot.Length; index++)
        {
            if (snapshot[index].Sequence !=
                snapshot[index - 1].Sequence + 1)
            {
                throw new ArgumentException(
                    "宿主输入轨迹的保留序号必须连续。");
            }
        }

        FailurePhase = failurePhase;
        RunStateAtFailure = runStateAtFailure;
        FaultTickCount = faultTickCount;
        FaultSimulatedSeconds = faultSimulatedSeconds;
        Entries = Array.AsReadOnly(snapshot);
        DroppedEntryCount = droppedEntryCount;
    }

    public SimulationHostFailurePhase FailurePhase { get; }

    public SimulationRunState RunStateAtFailure { get; }

    public long FaultTickCount { get; }

    public double FaultSimulatedSeconds { get; }

    public IReadOnlyList<SimulationHostTraceEntry> Entries { get; }

    public long DroppedEntryCount { get; }
}
