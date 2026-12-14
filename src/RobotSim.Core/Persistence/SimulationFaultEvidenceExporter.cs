using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using RobotSim.Core.Dispatch;
using RobotSim.Core.Map;
using RobotSim.Core.Simulation;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Persistence;

/// <summary>故障证据文件格式版本。</summary>
/// <remarks>
/// v1 只允许保持旧记录语义的可选加法字段。缺失即无效的字段、
/// 或旧 reader 必须理解的新字段，必须提升 schemaVersion；
/// reader 对未知字段保持拒绝。
/// </remarks>
public static class SimulationFaultEvidenceFormat
{
    public const string CurrentVersion = "rcs-fault-evidence-v1";
}

/// <summary>版本化、协议无关的故障证据文档。</summary>
public sealed record SimulationFaultEvidenceDocument(
    string SchemaVersion,
    string Source,
    string Code,
    string Message,
    long TickCount,
    double SimulatedSeconds,
    IReadOnlyList<string> RobotIds,
    SimulationFaultSnapshotDocument? Snapshot,
    long FaultTransitionSequence,
    long? ResetTransitionSequence,
    bool IsManuallyReset,
    SimulationFaultReplayContextDocument? ReplayContext,
    string? ReplayContextError)
{
    public IReadOnlyList<SimulationFaultInvariantViolationDocument>
        InvariantViolations { get; init; } =
        Array.Empty<SimulationFaultInvariantViolationDocument>();

    public string? EvidenceCaptureError { get; init; }

    public IReadOnlyList<SimulationFaultTaskBindingDocument> TaskBindings
        { get; init; } = Array.Empty<SimulationFaultTaskBindingDocument>();

    public IReadOnlyList<SimulationFaultTaskRuntimeEventDocument> TaskEvents
        { get; init; } = Array.Empty<SimulationFaultTaskRuntimeEventDocument>();

    public bool TaskBindingsIncluded { get; init; }

    public bool TaskEventsIncluded { get; init; }

    public bool? SnapshotCapturedLive { get; init; }

    public string? SnapshotCaptureError { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SimulationFaultReplayAuditReferenceDocument?
        ReplayAuditReference { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SimulationHostInputTraceDocument? HostInputTrace { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? HostInputTraceError { get; init; }
}

public sealed record SimulationFaultReplayAuditReferenceDocument(
    [property: JsonRequired] string AuditId,
    [property: JsonRequired] string SchemaVersion,
    [property: JsonRequired] string Status,
    [property: JsonRequired] long SavedAtUtcTicks,
    [property: JsonRequired] string ObservedSource,
    [property: JsonRequired] string ObservedCode,
    [property: JsonRequired] long ObservedTick,
    [property: JsonRequired] long ObservedFaultTransitionSequence);

public sealed record SimulationFaultTaskBindingDocument(
    string TaskId,
    string State,
    bool IsTerminal,
    string? AssignedRobotId,
    SimulationFaultCellDocument? ExpectedGoalCell = null);

public sealed record SimulationFaultTaskRuntimeEventDocument(
    long Sequence,
    long TickCount,
    double SimulatedSeconds,
    string TaskId,
    string? ToState,
    bool IsTerminalState,
    double? DropCompletedSeconds,
    string? Code = null,
    string? Detail = null);

public sealed record SimulationFaultInvariantViolationDocument(
    string Code,
    string Message,
    long TickCount,
    double SimulatedSeconds,
    IReadOnlyList<string> RobotIds);

public sealed record SimulationHostTraceEntryDocument(
    long Sequence,
    string Kind,
    long TickCount,
    double SimulatedSeconds,
    long? CommandId,
    string Detail);

public sealed record SimulationHostInputTraceDocument(
    string FailurePhase,
    string RunStateAtFailure,
    long FaultTickCount,
    double FaultSimulatedSeconds,
    IReadOnlyList<SimulationHostTraceEntryDocument> Entries,
    long DroppedEntryCount);

public sealed record SimulationFaultReplayContextDocument(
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
    SimulationFaultTaskPolicyProfileDocument TaskPolicies,
    double? NoProgressTimeoutSeconds,
    bool RelayAfterDrop,
    IReadOnlyList<string> ActiveTaskIds,
    IReadOnlyList<SimulationFaultExternalTaskReferenceDocument> ExternalTasks,
    IReadOnlyList<SimulationFaultRobotConfigurationDocument> Robots,
    IReadOnlyList<SimulationFaultTaskStateDocument> ActiveTasks,
    IReadOnlyList<SimulationFaultTaskEventDocument> TaskEvents,
    long? DroppedTaskEventCount = null,
    string? ExecutionPlanner = null,
    string? DeadlockVictimPolicy = null,
    string? ExecutionPreparationFrontierPolicy = null,
    FleetTuningOptions? FleetTuning = null,
    TaskRepositoryExecutionCheckpoint? ExecutionCheckpoint = null,
    string? ExecutionCheckpointError = null,
    int MaxTasksPerRobot = 1,
    IReadOnlyList<SimulationFaultCellDocument>? StandbyCells = null,
    TaskRepositoryState? TaskRepositoryState = null,
    string? TaskRepositoryStateError = null,
    string? TrafficSchedulerPolicy = null,
    bool EnableIdleEvacuation = true,
    int IdleEvacuationDelayTicks = 100,
    int IdleEvacuationBufferRadiusCells = 12,
    bool TimeWindowLeaseEnabled = false,
    TimeWindowLeaseOptions? TimeWindowLease = null);

public sealed record SimulationFaultTaskPolicyProfileDocument(
    string AssignmentPolicy,
    string ReturnPolicy,
    string PriorityPolicy,
    string PreemptionPolicy,
    string ExecutionFailurePolicy);

public readonly record struct SimulationFaultExternalTaskReferenceDocument(
    string RcsTaskId,
    string ExternalTaskId);

public readonly record struct SimulationFaultRobotConfigurationDocument(
    string RobotId,
    double MaxSpeedMps,
    double AccelerationMps2,
    double AngularSpeedDegPerSec);

public sealed record SimulationFaultTaskStateDocument(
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

public readonly record struct SimulationFaultTaskEventDocument(
    long Sequence,
    long TickCount,
    double SimulatedSeconds,
    string Kind,
    string TaskId,
    string? RobotId,
    string? FromState,
    string? ToState,
    string? Code,
    string? Detail,
    double? DropCompletedSeconds = null);

public sealed record SimulationFaultSnapshotDocument(
    long TickCount,
    double SimulatedSeconds,
    IReadOnlyList<string> DeadlockCycle,
    IReadOnlyList<SimulationFaultRobotDocument> Robots);

public sealed record SimulationFaultRobotDocument(
    string RobotId,
    double XMeters,
    double YMeters,
    double HeadingRadians,
    int Row,
    int Column,
    string State,
    double SpeedMps,
    SimulationFaultCellDocument? GoalCell,
    string? WaitingForRobotId,
    IReadOnlyList<SimulationFaultCellDocument> RemainingPath,
    IReadOnlyList<SimulationFaultCellDocument> ReservedPath,
    int RecoveryAttempts,
    int ExecutionRetryCount,
    string? ExecutionOutcomeKind,
    string? ExecutionOutcomeCode,
    long? ExecutionOutcomeSequence,
    bool? HasValidCell = null,
    long? WaitingSinceTick = null,
    SimulationFaultCellDocument? BlockedCell = null,
    long? BlockedSinceTick = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? ExecutionOutcomeReason = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    SimulationFaultCellDocument? ExecutionOutcomeCell = null,
    bool ExecutionRetryExhausted = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    SimulationFaultCellDocument? DeadlockRetreatTarget = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    SimulationFaultCellDocument? DeadlockRetreatStep = null,
    bool DeadlockRetreatRequiresReplan = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? DeadlockVictimReason = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    SimulationFaultWorldPositionDocument? ManualDirectTarget = null,
    bool HasManualForwardLookahead = false);

public readonly record struct SimulationFaultWorldPositionDocument(
    double XMeters,
    double YMeters);

public readonly record struct SimulationFaultCellDocument(
    int Row,
    int Column);

/// <summary>把内部故障证据投影为稳定的 JSON DTO。</summary>
public static class SimulationFaultEvidenceExporter
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static SimulationFaultEvidenceDocument CreateDocument(
        SimulationFaultEvidence evidence)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        return new SimulationFaultEvidenceDocument(
            SimulationFaultEvidenceFormat.CurrentVersion,
            evidence.Source.ToString(),
            evidence.Code,
            evidence.Message,
            evidence.TickCount,
            evidence.SimulatedSeconds,
            Array.AsReadOnly(evidence.RobotIds.ToArray()),
            evidence.Snapshot is { } snapshot
                ? CreateSnapshotDocument(snapshot)
                : null,
            evidence.FaultTransitionSequence,
            evidence.ResetTransitionSequence,
            evidence.IsManuallyReset,
            evidence.ReplayContext is { } replay
                ? CreateReplayContextDocument(replay, evidence)
                : null,
            evidence.ReplayContextError)
        {
            InvariantViolations = Array.AsReadOnly(
                (evidence.InvariantViolations ??
                 Array.Empty<InvariantViolation>())
                .Select(violation => new SimulationFaultInvariantViolationDocument(
                    violation.Code,
                    violation.Message,
                    violation.TickCount,
                    violation.SimulatedSeconds,
                    Array.AsReadOnly(violation.RobotIds
                        .Order(StringComparer.Ordinal)
                        .ToArray())))
                .ToArray()),
            EvidenceCaptureError = evidence.EvidenceCaptureError,
            TaskBindings = Array.AsReadOnly(
                (evidence.TaskBindings ??
                 Array.Empty<SimulationTaskBindingSnapshot>())
                .OrderBy(task => task.TaskId, StringComparer.Ordinal)
                .Select(task => new SimulationFaultTaskBindingDocument(
                    task.TaskId,
                    task.State,
                    task.IsTerminal,
                    task.AssignedRobotId,
                    task.ExpectedGoalCell is { } expectedGoal
                        ? ToCell(expectedGoal)
                        : null))
                .ToArray()),
            TaskEvents = Array.AsReadOnly(
                (evidence.TaskEvents ??
                 Array.Empty<SimulationTaskEventSnapshot>())
                .OrderBy(taskEvent => taskEvent.Sequence)
                .Select(taskEvent => new SimulationFaultTaskRuntimeEventDocument(
                    taskEvent.Sequence,
                    taskEvent.TickCount,
                    taskEvent.SimulatedSeconds,
                    taskEvent.TaskId,
                    taskEvent.ToState,
                    taskEvent.IsTerminalState,
                    taskEvent.DropCompletedSeconds,
                    taskEvent.Code,
                    taskEvent.Detail))
                .ToArray()),
            TaskBindingsIncluded = evidence.TaskBindings is not null,
            TaskEventsIncluded = evidence.TaskEvents is not null,
            SnapshotCapturedLive = evidence.SnapshotCapturedLive,
            SnapshotCaptureError = evidence.SnapshotCaptureError,
            ReplayAuditReference = evidence.ReplayAuditReference is { } audit
                ? new SimulationFaultReplayAuditReferenceDocument(
                    audit.AuditId,
                    audit.SchemaVersion,
                    audit.Status,
                    audit.SavedAtUtcTicks,
                    audit.ObservedSource,
                    audit.ObservedCode,
                    audit.ObservedTick,
                    audit.ObservedFaultTransitionSequence)
                : null,
            HostInputTrace = evidence.HostInputTrace is { } hostTrace
                ? CreateHostInputTraceDocument(hostTrace)
                : null,
            HostInputTraceError = evidence.HostInputTraceError,
        };
    }

    public static string Serialize(SimulationFaultEvidence evidence)
    {
        SimulationFaultEvidenceDocument document =
            CreateDocument(evidence);
        SimulationFaultEvidenceReadResult validation =
            SimulationFaultEvidenceReader.Validate(document);
        if (!validation.Success)
        {
            throw new InvalidDataException(
                "故障证据导出前未通过独立校验：" +
                string.Join("；", validation.Errors));
        }

        return JsonSerializer.Serialize(document, Options);
    }

    private static SimulationFaultSnapshotDocument CreateSnapshotDocument(
        FleetSnapshot snapshot) =>
        new(
            snapshot.TickCount,
            snapshot.SimulatedSeconds,
            Array.AsReadOnly(snapshot.DeadlockCycle.ToArray()),
            Array.AsReadOnly(snapshot.Robots
                .OrderBy(robot => robot.RobotId, StringComparer.Ordinal)
                .Select(CreateRobotDocument)
                .ToArray()));

    private static SimulationFaultRobotDocument CreateRobotDocument(
        AgvSnapshot robot) =>
        new(
            robot.RobotId,
            robot.Pose.XMeters,
            robot.Pose.YMeters,
            robot.Pose.ThetaRadians,
            robot.Cell.Row,
            robot.Cell.Column,
            robot.State.ToString(),
            robot.SpeedMps,
            robot.GoalCell is { } goal ? ToCell(goal) : null,
            robot.WaitingForRobotId,
            ToCells(robot.RemainingPath),
            ToCells(robot.ReservedPath ?? Array.Empty<GridPosition>()),
            robot.RecoveryAttempts,
            robot.ExecutionRetryCount,
            robot.ExecutionOutcome?.Kind.ToString(),
            robot.ExecutionOutcome?.Code,
            robot.ExecutionOutcome?.Sequence,
            robot.HasValidCell,
            robot.WaitingSinceTick >= 0
                ? robot.WaitingSinceTick
                : null,
            robot.BlockedCell is { } blocked ? ToCell(blocked) : null,
            robot.BlockedSinceTick >= 0
                ? robot.BlockedSinceTick
                : null,
            robot.ExecutionOutcome?.Reason,
            robot.ExecutionOutcome?.Cell is { } outcomeCell
                ? ToCell(outcomeCell)
                : null,
            robot.ExecutionRetryExhausted,
            robot.DeadlockRetreatTarget is { } retreatTarget
                ? ToCell(retreatTarget)
                : null,
            robot.DeadlockRetreatStep is { } retreatStep
                ? ToCell(retreatStep)
                : null,
            robot.DeadlockRetreatRequiresReplan,
            robot.DeadlockVictimReason,
            robot.ManualDirectTarget is { } manualTarget
                ? new SimulationFaultWorldPositionDocument(
                    manualTarget.XMeters,
                    manualTarget.YMeters)
                : null,
            robot.HasManualForwardLookahead);

    private static SimulationFaultReplayContextDocument
        CreateReplayContextDocument(
            SimulationFaultReplayContext context,
            SimulationFaultEvidence evidence)
    {
        ValidateReplayPolicyIdentities(context);
        if (context.ExecutionCheckpoint is not null
            && context.ExecutionCheckpointError is not null)
        {
            throw new ArgumentException(
                "故障重放上下文不得同时声明执行检查点与排除原因。");
        }

        if (context.TaskRepositoryState is not null
            && context.TaskRepositoryStateError is not null)
        {
            throw new ArgumentException(
                "故障重放上下文不得同时声明任务仓库状态与排除原因。");
        }

        if (context.TaskRepositoryState is not null
            && (context.MaxTasksPerRobot < 1
                || context.StandbyCells is null))
        {
            throw new ArgumentException(
                "故障重放上下文的任务队列参数或待命格缺失。");
        }

        var document = new SimulationFaultReplayContextDocument(
            context.ScenarioId,
            context.ScenarioName,
            context.GenerationSeed,
            context.MapFingerprintAlgorithm,
            context.MapFingerprint,
            context.MapRows,
            context.MapColumns,
            context.CellSizeMeters,
            context.ObstacleCount,
            context.WalkableCellCount,
            context.RobotCount,
            context.StepSeconds,
            context.PathPlanner,
            context.TrafficPolicy,
            context.AlgorithmProfileId,
            new SimulationFaultTaskPolicyProfileDocument(
                context.TaskPolicies.AssignmentPolicy,
                context.TaskPolicies.ReturnPolicy,
                context.TaskPolicies.PriorityPolicy,
                context.TaskPolicies.PreemptionPolicy,
                context.TaskPolicies.ExecutionFailurePolicy),
            context.NoProgressTimeoutSeconds,
            context.RelayAfterDrop,
            Array.AsReadOnly(context.ActiveTaskIds.ToArray()),
            Array.AsReadOnly(context.ExternalTasks
                .OrderBy(reference => reference.RcsTaskId, StringComparer.Ordinal)
                .ThenBy(reference => reference.ExternalTaskId, StringComparer.Ordinal)
                .Select(reference =>
                    new SimulationFaultExternalTaskReferenceDocument(
                        reference.RcsTaskId,
                        reference.ExternalTaskId))
                .ToArray()),
            Array.AsReadOnly(context.Robots
                .OrderBy(robot => robot.RobotId, StringComparer.Ordinal)
                .Select(robot =>
                    new SimulationFaultRobotConfigurationDocument(
                        robot.RobotId,
                        robot.MaxSpeedMps,
                        robot.AccelerationMps2,
                        robot.AngularSpeedDegPerSec))
                .ToArray()),
            Array.AsReadOnly(context.ActiveTasks
                .OrderBy(task => task.TaskId, StringComparer.Ordinal)
                .Select(task => new SimulationFaultTaskStateDocument(
                    task.TaskId,
                    task.PickupStationId,
                    task.DropStationId,
                    task.State,
                    task.AssignedRobotId,
                    task.Priority,
                    task.CreatedSeconds,
                    task.StartedSeconds,
                    task.FinishedSeconds,
                    task.FailureCode,
                    task.FailureDetail,
                    task.ExecutionFailureCode,
                    task.ExecutionFailureDetail,
                    task.DropCompletedSeconds))
                .ToArray()),
            Array.AsReadOnly(context.TaskEvents
                .OrderBy(taskEvent => taskEvent.Sequence)
                .Select(taskEvent =>
                    new SimulationFaultTaskEventDocument(
                        taskEvent.Sequence,
                        taskEvent.TickCount,
                        taskEvent.SimulatedSeconds,
                        taskEvent.Kind.ToString(),
                        taskEvent.TaskId,
                        taskEvent.RobotId,
                        taskEvent.FromState?.ToString(),
                        taskEvent.ToState?.ToString(),
                        taskEvent.Code,
                        taskEvent.Detail,
                        taskEvent.DropCompletedSeconds))
                .ToArray()),
            context.DroppedTaskEventCount,
            ExecutionPlanner: context.ExecutionPlanner,
            DeadlockVictimPolicy: context.DeadlockVictimPolicy,
            ExecutionPreparationFrontierPolicy:
                context.ExecutionPreparationFrontierPolicy,
            FleetTuning: context.FleetTuning,
            ExecutionCheckpoint: context.ExecutionCheckpoint is null
                ? null
                : TaskRepositoryExecutionCheckpoint.Capture(
                    context.ExecutionCheckpoint),
            ExecutionCheckpointError:
                context.ExecutionCheckpointError,
            MaxTasksPerRobot: context.MaxTasksPerRobot,
            StandbyCells: context.StandbyCells is null
                ? null
                : Array.AsReadOnly(context.StandbyCells
                    .Select(ToCell)
                    .ToArray()),
            TaskRepositoryState: context.TaskRepositoryState,
            TaskRepositoryStateError:
                context.TaskRepositoryStateError,
            TrafficSchedulerPolicy:
                context.TrafficSchedulerPolicy,
            EnableIdleEvacuation:
                context.EnableIdleEvacuation,
            IdleEvacuationDelayTicks:
                context.IdleEvacuationDelayTicks,
            IdleEvacuationBufferRadiusCells:
                context.IdleEvacuationBufferRadiusCells,
            TimeWindowLeaseEnabled:
                context.TimeWindowLeaseEnabled,
            TimeWindowLease:
                context.TimeWindowLease);
        if (document.TaskRepositoryState is not null)
        {
            if (evidence.SnapshotCapturedLive is not true
                || evidence.Snapshot is null)
            {
                document = document with
                {
                    TaskRepositoryState = null,
                    TaskRepositoryStateError =
                        "故障快照非实时，未写入完整任务仓库状态。",
                };
            }
            else
            {
                try
                {
                    _ = SimulationFaultReplayTaskRepositoryFactory
                        .CreateDocument(
                            document,
                            CreateSnapshotDocument(evidence.Snapshot));
                }
                catch (Exception exception) when (
                    exception is ArgumentException
                        or InvalidDataException)
                {
                    document = document with
                    {
                        TaskRepositoryState = null,
                        TaskRepositoryStateError =
                            "完整任务仓库状态无法与故障快照对齐，已排除。",
                    };
                }
            }
        }

        return document;
    }

    private static SimulationHostInputTraceDocument
        CreateHostInputTraceDocument(
            SimulationHostInputTrace trace) =>
        new(
            trace.FailurePhase.ToString(),
            trace.RunStateAtFailure.ToString(),
            trace.FaultTickCount,
            trace.FaultSimulatedSeconds,
            Array.AsReadOnly(trace.Entries
                .Select(entry => new SimulationHostTraceEntryDocument(
                    entry.Sequence,
                    entry.Kind.ToString(),
                    entry.TickCount,
                    entry.SimulatedSeconds,
                    entry.CommandId,
                    entry.Detail))
                .ToArray()),
            trace.DroppedEntryCount);

    private static void ValidateReplayPolicyIdentities(
        SimulationFaultReplayContext context)
    {
        PolicyIdentityText.Normalize(
            context.PathPlanner,
            nameof(context.PathPlanner));
        PolicyIdentityText.Normalize(
            context.TrafficPolicy,
            nameof(context.TrafficPolicy));
        if (context.TrafficSchedulerPolicy is { } schedulerPolicy)
        {
            PolicyIdentityText.Normalize(
                schedulerPolicy,
                nameof(context.TrafficSchedulerPolicy));
        }

        PolicyIdentityText.Normalize(
            context.AlgorithmProfileId,
            nameof(context.AlgorithmProfileId));
        if (context.ExecutionPlanner is { } executionPlanner)
        {
            PolicyIdentityText.Normalize(
                executionPlanner,
                nameof(context.ExecutionPlanner));
        }

        if (context.DeadlockVictimPolicy is { } deadlockVictimPolicy)
        {
            PolicyIdentityText.Normalize(
                deadlockVictimPolicy,
                nameof(context.DeadlockVictimPolicy));
        }

        if (context.ExecutionPreparationFrontierPolicy
            is { } preparationFrontierPolicy)
        {
            PolicyIdentityText.Normalize(
                preparationFrontierPolicy,
                nameof(context.ExecutionPreparationFrontierPolicy));
        }
    }

    private static IReadOnlyList<SimulationFaultCellDocument> ToCells(
        IReadOnlyList<GridPosition> cells) =>
        Array.AsReadOnly(cells.Select(ToCell).ToArray());

    private static SimulationFaultCellDocument ToCell(GridPosition cell) =>
        new(cell.Row, cell.Column);
}

/// <summary>故障证据文件保存端口。</summary>
public interface ISimulationFaultEvidenceStore
{
    Task SaveAsync(
        string destination,
        SimulationFaultEvidence evidence,
        CancellationToken cancellationToken = default);
}

/// <summary>先写同目录临时文件，再原子替换目标。</summary>
public sealed class JsonSimulationFaultEvidenceStore :
    ISimulationFaultEvidenceStore
{
    public async Task SaveAsync(
        string destination,
        SimulationFaultEvidence evidence,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destination);
        ArgumentNullException.ThrowIfNull(evidence);
        await AtomicTextFileWriter.WriteAllTextAsync(
            destination,
            SimulationFaultEvidenceExporter.Serialize(evidence),
            SimulationFaultEvidenceReader.MaxFileBytes,
            "故障证据文件",
            cancellationToken);
    }
}
