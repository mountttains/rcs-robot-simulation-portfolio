using RobotSim.Core.Dispatch;
using RobotSim.Core.Map;
using RobotSim.Core.Tasks;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Simulation;

/// <summary>系统级故障的来源分类。</summary>
public enum SimulationFaultSource
{
    InvariantViolation,
    HostException,
}

/// <summary>故障现场中 RCS 任务与外部任务标识的只读关联。</summary>
public readonly record struct SimulationFaultExternalTaskReference(
    string RcsTaskId,
    string ExternalTaskId);

public readonly record struct SimulationFaultRobotConfiguration(
    string RobotId,
    double MaxSpeedMps,
    double AccelerationMps2,
    double AngularSpeedDegPerSec);

public sealed record SimulationFaultTaskState(
    string TaskId,
    string PickupStationId,
    string DropStationId,
    string State,
    string? AssignedRobotId,
    int Priority,
    double CreatedSeconds,
    double? StartedSeconds,
    double? FinishedSeconds,
    string? FailureCode,
    string? FailureDetail,
    string? ExecutionFailureCode,
    string? ExecutionFailureDetail,
    double? DropCompletedSeconds = null);

/// <summary>故障证据指向的已落盘重放审计身份。</summary>
public sealed record SimulationFaultReplayAuditReference(
    string AuditId,
    string SchemaVersion,
    string Status,
    long SavedAtUtcTicks,
    string ObservedSource,
    string ObservedCode,
    long ObservedTick,
    long ObservedFaultTransitionSequence);

/// <summary>故障现场对应的可重建配置摘要。</summary>
public sealed record SimulationFaultReplayContext(
    string ScenarioId,
    string ScenarioName,
    int? GenerationSeed,
    string MapFingerprintAlgorithm,
    string MapFingerprint,
    int MapRows,
    int MapColumns,
    double CellSizeMeters,
    int ObstacleCount,
    int WalkableCellCount,
    int RobotCount,
    double StepSeconds,
    string PathPlanner,
    string TrafficPolicy,
    string AlgorithmProfileId,
    TaskPolicyProfile TaskPolicies,
    double? NoProgressTimeoutSeconds,
    bool RelayAfterDrop,
    IReadOnlyList<string> ActiveTaskIds,
    IReadOnlyList<SimulationFaultExternalTaskReference> ExternalTasks,
    IReadOnlyList<SimulationFaultRobotConfiguration> Robots,
    IReadOnlyList<SimulationFaultTaskState> ActiveTasks,
    IReadOnlyList<TaskEvent> TaskEvents,
    long DroppedTaskEventCount = 0,
    string? ExecutionPlanner = null,
    string? DeadlockVictimPolicy = null,
    string? ExecutionPreparationFrontierPolicy = null,
    FleetTuningOptions? FleetTuning = null,
    FleetExecutionCheckpoint? ExecutionCheckpoint = null,
    string? ExecutionCheckpointError = null,
    int MaxTasksPerRobot = 1,
    IReadOnlyList<GridPosition>? StandbyCells = null,
    TaskRepositoryState? TaskRepositoryState = null,
    string? TaskRepositoryStateError = null,
    string? TrafficSchedulerPolicy = null,
    bool EnableIdleEvacuation = true,
    int IdleEvacuationDelayTicks = 100,
    int IdleEvacuationBufferRadiusCells = 12,
    bool TimeWindowLeaseEnabled = false,
    TimeWindowLeaseOptions? TimeWindowLease = null);

/// <summary>
/// 一次系统级故障及人工复位过程的不可变审计证据。
/// </summary>
/// <remarks>
/// <see cref="Snapshot"/> 是故障触发时的只读快照；宿主异常时优先采集异常发生后的
/// 当前 Fleet 现场，采集失败才回退最近一次成功发布的快照。
/// 采集失败或降级时无法保留具有有效机器人集合的快照，此时 <see cref="Snapshot"/> 为
/// <see langword="null"/>，并通过 <see cref="SnapshotCapturedLive"/> 和
/// <see cref="SnapshotCaptureError"/> 保留采集状态与原因。
/// <see cref="TickCount"/> 与 <see cref="SimulatedSeconds"/> 是证据头部，
/// 取 Fleet、快照和 TASK 事件中的最大值，因此可晚于回退快照。
/// 运行状态迁移通过 <see cref="FaultTransitionSequence"/> 与
/// <see cref="ResetTransitionSequence"/> 对应到 <see cref="SimulationRunControl.GetTransitions"/>。
/// </remarks>
public sealed record SimulationFaultEvidence(
    SimulationFaultSource Source,
    string Code,
    string Message,
    long TickCount,
    double SimulatedSeconds,
    IReadOnlyList<string> RobotIds,
    FleetSnapshot? Snapshot,
    long FaultTransitionSequence,
    long? ResetTransitionSequence = null,
    SimulationFaultReplayContext? ReplayContext = null,
    string? ReplayContextError = null,
    IReadOnlyList<InvariantViolation>? InvariantViolations = null,
    string? EvidenceCaptureError = null,
    IReadOnlyList<SimulationTaskBindingSnapshot>? TaskBindings = null,
    IReadOnlyList<SimulationTaskEventSnapshot>? TaskEvents = null,
    bool SnapshotCapturedLive = true,
    string? SnapshotCaptureError = null,
    SimulationFaultReplayAuditReference? ReplayAuditReference = null,
    SimulationHostInputTrace? HostInputTrace = null,
    string? HostInputTraceError = null)
{
    public bool IsManuallyReset => ResetTransitionSequence is not null;
}
