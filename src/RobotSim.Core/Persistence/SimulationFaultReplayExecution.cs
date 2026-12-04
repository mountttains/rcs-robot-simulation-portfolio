using RobotSim.Core.Simulation;

namespace RobotSim.Core.Persistence;

public enum SimulationFaultReplayExecutionStatus
{
    Running = 1,
    Succeeded = 2,
    DifferentFault = 3,
    TimedOut = 4,
    Stopped = 5,
    HostFaultWithoutEvidence = 6,
    ObservationFailed = 7,
}

/// <summary>
/// 一次从候选场景推进到目标故障码的受限重放观察。
/// </summary>
/// <remarks>
/// 本类型只观察运行状态、tick 和故障证据，不推进仿真，也不持有场景状态。
/// 调用方必须显式启动候选场景；达到 tick 上限或出现不同结果时由调用方停止推进。
/// </remarks>
public sealed record SimulationFaultReplayExecution
{
    public const long DefaultMaxAdditionalTicks = 10_000;

    private SimulationFaultReplayExecution(
        string source,
        string expectedCode,
        long startTick,
        long maximumAdditionalTicks,
        SimulationFaultReplayExecutionStatus status,
        string? observedSource,
        string? observedCode,
        long? observedTick,
        string? failureReason)
    {
        if (!IsIdentifier(source)
            || !IsIdentifier(expectedCode)
            || startTick < 0
            || maximumAdditionalTicks < 1
            || startTick > long.MaxValue - maximumAdditionalTicks
            || !Enum.IsDefined(status)
            || observedSource is not null && !IsIdentifier(observedSource)
            || observedCode is not null && !IsIdentifier(observedCode)
            || (observedSource is null) != (observedCode is null)
            || observedTick is < 0
            || observedTick is { } observed && observed < startTick
            || failureReason is not null && !IsMessage(failureReason)
            || (status == SimulationFaultReplayExecutionStatus.ObservationFailed)
                != (failureReason is not null))
        {
            throw new ArgumentException(
                "故障重放观察包含非法来源、故障码、时间边界或状态。");
        }

        Source = source;
        ExpectedCode = expectedCode;
        StartTick = startTick;
        MaximumAdditionalTicks = maximumAdditionalTicks;
        DeadlineTick = startTick + maximumAdditionalTicks;
        Status = status;
        ObservedSource = observedSource;
        ObservedCode = observedCode;
        ObservedTick = observedTick;
        FailureReason = failureReason;
    }

    public string Source { get; }

    public string ExpectedCode { get; }

    public long StartTick { get; }

    public long MaximumAdditionalTicks { get; }

    public long DeadlineTick { get; }

    public SimulationFaultReplayExecutionStatus Status { get; }

    public string? ObservedSource { get; }

    public string? ObservedCode { get; }

    public long? ObservedTick { get; }

    public string? FailureReason { get; }

    public bool IsTerminal =>
        Status != SimulationFaultReplayExecutionStatus.Running;

    public bool IsSuccessful =>
        Status == SimulationFaultReplayExecutionStatus.Succeeded;

    public string Summary => Status switch
    {
        SimulationFaultReplayExecutionStatus.Running =>
            $"正在重放到 {ExpectedCode} · tick {StartTick}..{DeadlineTick}",
        SimulationFaultReplayExecutionStatus.Succeeded =>
            $"已重放到目标故障 {ExpectedCode} · tick {ObservedTick}",
        SimulationFaultReplayExecutionStatus.DifferentFault =>
            $"重放命中不同故障 {ObservedSource}/{ObservedCode} · " +
            $"目标 {Source}/{ExpectedCode}" +
            $" · tick {ObservedTick}",
        SimulationFaultReplayExecutionStatus.TimedOut =>
            $"重放达到 tick 上限 {DeadlineTick}，未命中目标故障 {ExpectedCode}",
        SimulationFaultReplayExecutionStatus.Stopped =>
            $"重放在 tick {ObservedTick ?? StartTick} 停止，未确认目标故障",
        SimulationFaultReplayExecutionStatus.ObservationFailed =>
            $"重放观察失败 · {FailureReason}",
        _ => $"重放宿主故障未携带可比较证据 · 目标 {ExpectedCode}",
    };

    public static SimulationFaultReplayExecution Start(
        string source,
        string expectedCode,
        long startTick,
        long maximumAdditionalTicks = DefaultMaxAdditionalTicks)
    {
        string normalizedSource =
            NormalizeIdentifier(source, "故障来源");
        if (!IsReplayableSource(normalizedSource))
        {
            throw new ArgumentException(
                "只有不变量故障证据可由当前执行器自动重放。",
                nameof(source));
        }

        return new(
            normalizedSource,
            NormalizeIdentifier(expectedCode, "目标故障码"),
            startTick,
            maximumAdditionalTicks,
            SimulationFaultReplayExecutionStatus.Running,
            observedSource: null,
            observedCode: null,
            observedTick: null,
            failureReason: null);
    }

    public static bool IsReplayableSource(string? source) =>
        string.Equals(
            source,
            nameof(SimulationFaultSource.InvariantViolation),
            StringComparison.Ordinal);

    public SimulationFaultReplayExecution Observe(
        SimulationRunState runState,
        long currentTick,
        SimulationFaultEvidence? evidence)
    {
        if (IsTerminal)
        {
            return this;
        }

        if (!Enum.IsDefined(runState)
            || currentTick < StartTick)
        {
            throw new ArgumentException(
                "故障重放观察包含非法运行状态或回退 tick。");
        }

        string? observedSource = evidence?.Source.ToString();
        string? observedCode = evidence?.Code;
        long? observedTick = evidence?.TickCount;
        if (observedCode is not null
            && string.Equals(
                observedSource,
                Source,
                StringComparison.Ordinal)
            && string.Equals(
                observedCode,
                ExpectedCode,
                StringComparison.Ordinal))
        {
            return Transition(
                SimulationFaultReplayExecutionStatus.Succeeded,
                observedSource,
                observedCode,
                observedTick);
        }

        if (runState == SimulationRunState.Faulted)
        {
            return Transition(
                observedCode is null
                    ? SimulationFaultReplayExecutionStatus.HostFaultWithoutEvidence
                    : SimulationFaultReplayExecutionStatus.DifferentFault,
                observedSource,
                observedCode,
                observedTick);
        }

        if (runState == SimulationRunState.Stopped)
        {
            return Transition(
                SimulationFaultReplayExecutionStatus.Stopped,
                observedSource,
                observedCode,
                observedTick ?? currentTick);
        }

        if (currentTick >= DeadlineTick)
        {
            return Transition(
                SimulationFaultReplayExecutionStatus.TimedOut,
                observedSource,
                observedCode,
                observedTick ?? currentTick);
        }

        return this;
    }

    public SimulationFaultReplayExecution FailObservation(string detail)
    {
        if (IsTerminal)
        {
            return this;
        }

        return new(
            Source,
            ExpectedCode,
            StartTick,
            MaximumAdditionalTicks,
            SimulationFaultReplayExecutionStatus.ObservationFailed,
            observedSource: null,
            observedCode: null,
            observedTick: null,
            failureReason: NormalizeMessage(detail));
    }

    private SimulationFaultReplayExecution Transition(
        SimulationFaultReplayExecutionStatus status,
        string? observedSource,
        string? observedCode,
        long? observedTick) =>
        new(
            Source,
            ExpectedCode,
            StartTick,
            MaximumAdditionalTicks,
            status,
            observedSource,
            observedCode,
            observedTick,
            failureReason: null);

    private static string NormalizeIdentifier(
        string? value,
        string field)
    {
        if (!IsIdentifier(value))
        {
            throw new ArgumentException(
                $"{field}必须为非空、最多 128 字符且无控制字符的规范文本。",
                nameof(value));
        }

        return value!;
    }

    private static bool IsIdentifier(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Length <= 128
        && value.All(character => !char.IsControl(character))
        && string.Equals(
            value,
            value.Trim(),
            StringComparison.Ordinal);

    private static string NormalizeMessage(string? value)
    {
        const int maxLength = 4_096;
        string source = string.IsNullOrWhiteSpace(value)
            ? "重放观察发生未知异常。"
            : value.Trim();
        var builder = new System.Text.StringBuilder(
            Math.Min(source.Length, maxLength));
        foreach (char character in source)
        {
            if (builder.Length == maxLength - 1)
            {
                builder.Append('…');
                break;
            }

            builder.Append(char.IsControl(character) ? ' ' : character);
        }

        string normalized = builder.ToString().Trim();
        return normalized.Length == 0
            ? "重放观察发生未知异常。"
            : normalized;
    }

    private static bool IsMessage(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Length <= 4_096
        && value.All(character => !char.IsControl(character))
        && string.Equals(
            value,
            value.Trim(),
            StringComparison.Ordinal);
}
