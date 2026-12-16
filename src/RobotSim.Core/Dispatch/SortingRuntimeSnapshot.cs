using System.Text.Json.Serialization;
using RobotSim.Core.Metrics;
using RobotSim.Core.Simulation;
using RobotSim.Core.Tasks;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Dispatch;

/// <summary>任务在某一拍末的不可变投影。</summary>
public readonly record struct SortingTaskSnapshot(
    string TaskId,
    string PickupStationId,
    string DropStationId,
    TaskState State,
    string? AssignedRobotId,
    double CreatedSeconds,
    double? FinishedSeconds,
    double? CycleSeconds,
    int Priority = 0,
    string? FailureCode = null,
    string? FailureDetail = null,
    string? ExecutionFailureCode = null,
    string? ExecutionFailureDetail = null,
    int ExecutionReassignmentCount = 0,
    double? DropCompletedSeconds = null)
{
    private const int MaxIdentifierCharacters = 128;
    private const int MaxDetailCharacters = 4_096;

    public bool IsTerminal =>
        State is TaskState.Completed or TaskState.Failed or TaskState.Cancelled;

    public void Validate(
        double sampleSimTime,
        bool requireDropCompletionForReturning = false)
    {
        if (!double.IsFinite(sampleSimTime) || sampleSimTime < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(sampleSimTime));
        }

        bool hasFailureCode = !string.IsNullOrWhiteSpace(FailureCode);
        bool hasFailureDetail = !string.IsNullOrWhiteSpace(FailureDetail);
        bool hasExecutionFailureCode =
            !string.IsNullOrWhiteSpace(ExecutionFailureCode);
        bool hasExecutionFailureDetail =
            !string.IsNullOrWhiteSpace(ExecutionFailureDetail);
        bool mustBeUnbound =
            IsTerminal ||
            State is (TaskState.Created or TaskState.AwaitingReassignment);
        if (!Enum.IsDefined(State)
            || !IsValidIdentifier(TaskId)
            || !IsValidIdentifier(PickupStationId)
            || !IsValidIdentifier(DropStationId)
            || AssignedRobotId is { } robotId &&
                !IsValidIdentifier(robotId)
            || !double.IsFinite(CreatedSeconds)
            || CreatedSeconds < 0.0
            || CreatedSeconds > sampleSimTime + 1e-9
            || (FinishedSeconds is not null) != IsTerminal
            || FinishedSeconds is { } finished
                && (!double.IsFinite(finished)
                    || finished < CreatedSeconds
                    || finished > sampleSimTime + 1e-9)
            || CycleSeconds is { } cycle
                && (!double.IsFinite(cycle)
                    || cycle < 0.0
                    || FinishedSeconds is not { } cycleFinished
                    || Math.Abs(
                        cycle -
                        (cycleFinished - CreatedSeconds)) > 1e-9)
            || FinishedSeconds is not null && CycleSeconds is null
            || DropCompletedSeconds is { } dropped
                && (!double.IsFinite(dropped)
                    || dropped < CreatedSeconds
                    || dropped > sampleSimTime + 1e-9
                    || FinishedSeconds is { } taskFinished
                        && dropped > taskFinished + 1e-9)
            || DropCompletedSeconds is not null
                && State is not (
                    TaskState.Returning
                    or TaskState.Completed
                    or TaskState.Failed
                    or TaskState.Cancelled)
            || (requireDropCompletionForReturning
                && (State is TaskState.Returning or TaskState.Completed)
                && DropCompletedSeconds is null)
            || mustBeUnbound && AssignedRobotId is not null
            || !mustBeUnbound && AssignedRobotId is null
            || (State is TaskState.Failed or TaskState.Cancelled)
                && !hasFailureCode
            || hasFailureCode != hasFailureDetail
            || hasFailureCode &&
                (!IsValidIdentifier(FailureCode) ||
                 !IsValidDetail(FailureDetail))
            || hasExecutionFailureCode != hasExecutionFailureDetail
            || hasExecutionFailureCode &&
                (!IsValidIdentifier(ExecutionFailureCode) ||
                 !IsValidDetail(ExecutionFailureDetail))
            || ExecutionReassignmentCount < 0)
        {
            throw new ArgumentException(
                $"任务 {TaskId} 的标识、时间、绑定、周期或失败事实不合法。" +
                $" state={State}, robot={AssignedRobotId ?? "<null>"}, " +
                $"created={CreatedSeconds:0.######}, sample={sampleSimTime:0.######}, " +
                $"finished={FinishedSeconds?.ToString("0.######") ?? "<null>"}, " +
                $"cycle={CycleSeconds?.ToString("0.######") ?? "<null>"}, " +
                $"dropCompleted={DropCompletedSeconds?.ToString("0.######") ?? "<null>"}, " +
                $"failure={FailureCode ?? "<null>"}, " +
                $"executionFailure={ExecutionFailureCode ?? "<null>"}。",
                nameof(sampleSimTime));
        }
    }

    private static bool IsValidIdentifier(string? value) =>
        !string.IsNullOrWhiteSpace(value) &&
        value.Length <= MaxIdentifierCharacters &&
        value.All(character => !char.IsControl(character)) &&
        string.Equals(
            value,
            value.Trim(),
            StringComparison.Ordinal);

    private static bool IsValidDetail(string? value) =>
        value is not null &&
        value.Length <= MaxDetailCharacters &&
        !value.Any(char.IsControl) &&
        string.Equals(
            value,
            value.Trim(),
            StringComparison.Ordinal);
}

/// <summary>
/// 分拣场景在某拍末的完整只读结果。
/// </summary>
/// <param name="Version">单调发布版本；UI 可用它丢弃旧帧。</param>
/// <param name="Fleet">机器人、路径和交通占用快照。</param>
/// <param name="Tasks">任务投影，按创建顺序。</param>
/// <param name="Throughput">产能统计。</param>
/// <param name="RuntimeMetrics">舰队累计运行指标。</param>
/// <param name="DeadlockRecoveryCount">累计死锁恢复次数。</param>
/// <param name="TaskPreemptionCount">累计 TASK 抢占次数。</param>
/// <param name="AutoIssueEnabled">采集时的自动补单策略状态。</param>
/// <param name="ExecutionProfile">采集时实际生效的场景、算法、交通与运动参数。</param>
/// <param name="Metrics">由 STAT 注册表生成的版本化统一指标快照。</param>
public sealed record SortingRuntimeSnapshot
{
    [JsonConstructor]
    public SortingRuntimeSnapshot(
        long Version,
        FleetSnapshot Fleet,
        IReadOnlyList<SortingTaskSnapshot> Tasks,
        ThroughputSnapshot Throughput,
        FleetRuntimeMetrics RuntimeMetrics,
        int DeadlockRecoveryCount,
        int TaskPreemptionCount,
        bool AutoIssueEnabled,
        ExperimentExecutionProfile ExecutionProfile,
        MetricsSnapshot Metrics,
        TimeWindowLeaseRuntimeSnapshot? TimeWindowLeases = null,
        ObservedEtaDelayDiagnostics? ObservedEtaDelays = null,
        FixedLaneExemptionRuntimeSnapshot? FixedLaneExemptions = null)
    {
        ArgumentNullException.ThrowIfNull(Fleet);
        ArgumentNullException.ThrowIfNull(Tasks);
        ArgumentNullException.ThrowIfNull(ExecutionProfile);
        ArgumentNullException.ThrowIfNull(Metrics);
        if (Version < 0
            || DeadlockRecoveryCount < 0
            || TaskPreemptionCount < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(Version),
                "运行快照版本和累计计数不能为负。");
        }

        this.Version = Version;
        this.Fleet = Fleet;
        this.Tasks = Array.AsReadOnly(Tasks.ToArray());
        this.Throughput = Throughput;
        this.RuntimeMetrics = RuntimeMetrics;
        this.DeadlockRecoveryCount = DeadlockRecoveryCount;
        this.TaskPreemptionCount = TaskPreemptionCount;
        this.AutoIssueEnabled = AutoIssueEnabled;
        this.ExecutionProfile = ExecutionProfile;
        this.Metrics = Metrics;
        this.TimeWindowLeases = TimeWindowLeases;
        this.ObservedEtaDelays = ObservedEtaDelays;
        this.FixedLaneExemptions = FixedLaneExemptions;
    }

    public long Version { get; }

    public FleetSnapshot Fleet { get; }

    public IReadOnlyList<SortingTaskSnapshot> Tasks { get; }

    [JsonRequired]
    public ThroughputSnapshot Throughput { get; init; }

    [JsonRequired]
    public FleetRuntimeMetrics RuntimeMetrics { get; init; }

    public int DeadlockRecoveryCount { get; }

    public int TaskPreemptionCount { get; }

    public bool AutoIssueEnabled { get; }

    public ExperimentExecutionProfile ExecutionProfile { get; }

    /// <summary>本次快照实际使用的路径规划实现稳定 ID。</summary>
    public string PathPlannerId => ExecutionProfile.PathPlanner;

    /// <summary>本次快照实际使用的组合算法 Profile 稳定 ID。</summary>
    public string AlgorithmProfileId => ExecutionProfile.AlgorithmProfileId;

    public MetricsSnapshot Metrics { get; }

    public TimeWindowLeaseRuntimeSnapshot? TimeWindowLeases { get; }

    public ObservedEtaDelayDiagnostics? ObservedEtaDelays { get; }

    public FixedLaneExemptionRuntimeSnapshot? FixedLaneExemptions { get; }

    /// <summary>
    /// 在仿真所有者线程上采集一份完整场景投影。
    /// </summary>
    public static SortingRuntimeSnapshot Capture(
        long version,
        FleetSimulation fleet,
        SortingDispatcher dispatcher,
        bool autoIssueEnabled,
        ExperimentExecutionProfile executionProfile,
        PersistentTimeWindowTrafficScheduler?
            timeWindowLeaseScheduler = null,
        FixedLaneTrafficScheduler?
            fixedLaneExemptionScheduler = null)
    {
        ArgumentNullException.ThrowIfNull(fleet);
        ArgumentNullException.ThrowIfNull(dispatcher);
        ArgumentNullException.ThrowIfNull(executionProfile);

        FleetSnapshot fleetSnapshot = fleet.GetSnapshot();
        var tasks = new List<SortingTaskSnapshot>(dispatcher.Tasks.Count);
        foreach (SortingTask task in dispatcher.Tasks)
        {
            var taskSnapshot = new SortingTaskSnapshot(
                task.TaskId,
                task.PickupStationId,
                task.DropStationId,
                task.State,
                task.AssignedRobotId,
                task.CreatedSeconds,
                task.FinishedSeconds,
                task.CycleSeconds,
                task.Priority,
                task.LastFailureCode,
                task.LastFailureDetail,
                task.LastExecutionFailureCode,
                task.LastExecutionFailureDetail,
                task.ExecutionReassignmentCount,
                task.DropCompletedSeconds);
            taskSnapshot.Validate(
                fleetSnapshot.SimulatedSeconds,
                requireDropCompletionForReturning: true);
            tasks.Add(taskSnapshot);
        }

        ThroughputSnapshot throughput =
            dispatcher.CaptureThroughputSnapshot(
                fleetSnapshot.SimulatedSeconds);
        FleetRuntimeMetrics runtime = fleet.GetRuntimeMetrics();
        CompletedTaskMetricFact[] completedFacts = tasks
            .Where(task =>
                task.State == TaskState.Completed
                && task.FinishedSeconds is not null)
            .Select(task => new CompletedTaskMetricFact(
                task.TaskId,
                task.FinishedSeconds!.Value))
            .ToArray();

        return new SortingRuntimeSnapshot(
            version,
            fleetSnapshot,
            tasks.AsReadOnly(),
            throughput,
            runtime,
            fleet.DeadlockRecoveryCount,
            dispatcher.PreemptionCount,
            autoIssueEnabled,
            executionProfile,
            MetricRegistry.CreateSnapshot(
                version,
                throughput,
                runtime,
                completedFacts,
                taskPreemptionCount: dispatcher.PreemptionCount),
            timeWindowLeaseScheduler?.CaptureRuntimeSnapshot(),
            fleet.CaptureObservedEtaDelayDiagnostics(),
            fixedLaneExemptionScheduler?
                .CaptureExemptionRuntimeSnapshot());
    }
}
