using RobotSim.Core.Dispatch;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Persistence;

/// <summary>从故障重放上下文和故障快照构造可复用任务仓库文档。</summary>
public static class SimulationFaultReplayTaskRepositoryFactory
{
    public static TaskRepositoryDocument CreateDocument(
        SimulationFaultReplayContextDocument context,
        SimulationFaultSnapshotDocument snapshot)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(snapshot);
        if (context.ExecutionCheckpoint is { } checkpoint)
        {
            return CreateDocument(
                context,
                snapshot,
                checkpoint.TickCount,
                checkpoint.SimulatedSeconds);
        }

        return CreateDocument(
            context,
            snapshot,
            snapshot.TickCount,
            snapshot.SimulatedSeconds);
    }

    public static TaskRepositoryDocument CreateDocument(
        SimulationFaultReplayContextDocument context,
        SimulationFaultSnapshotDocument snapshot,
        long tickCount,
        double simulatedSeconds)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(snapshot);
        TaskRepositoryState state = context.TaskRepositoryState
            ?? throw new InvalidDataException(
                "故障重放上下文未包含完整 TASK 仓库状态。");
        SimulationFaultTaskPolicyProfileDocument taskPolicyDocument =
            context.TaskPolicies ??
            throw new InvalidDataException(
                "故障重放上下文缺少 TASK 策略。");
        if (context.StandbyCells is null)
        {
            throw new InvalidDataException(
                "故障重放上下文缺少待命格。");
        }

        Dictionary<string, SimulationFaultRobotConfigurationDocument>
            motionById = BuildUniqueMap(
                context.Robots,
                robot => robot.RobotId,
                "replayContext.robots");
        Dictionary<string, SimulationFaultRobotDocument> snapshotById =
            BuildUniqueMap(
                snapshot.Robots,
                robot => robot.RobotId,
                "snapshot.robots");
        if (motionById.Count != snapshotById.Count
            || !motionById.Keys.ToHashSet(StringComparer.Ordinal)
                .SetEquals(snapshotById.Keys))
        {
            throw new InvalidDataException(
                "故障快照机器人与重放机器人配置不一致。");
        }

        TaskRepositoryRobotConfiguration[] robots = snapshotById.Values
            .OrderBy(robot => robot.RobotId, StringComparer.Ordinal)
            .Select(robot =>
            {
                SimulationFaultRobotConfigurationDocument motion =
                    motionById[robot.RobotId];
                return new TaskRepositoryRobotConfiguration(
                    robot.RobotId,
                    new TaskRepositoryPose(
                        robot.XMeters,
                        robot.YMeters,
                        robot.HeadingRadians),
                    new TaskRepositoryCell(robot.Row, robot.Column),
                    motion.MaxSpeedMps,
                    motion.AccelerationMps2,
                    motion.AngularSpeedDegPerSec);
            })
            .ToArray();
        TaskRepositoryCell[] standbyCells = context.StandbyCells
            .Select(cell => new TaskRepositoryCell(
                cell.Row,
                cell.Column))
            .ToArray();
        var dispatchOptions = new TaskRepositoryDispatchOptions(
            context.MaxTasksPerRobot,
            context.NoProgressTimeoutSeconds is { } timeout
                && double.IsFinite(timeout)
                    ? timeout
                    : null,
            Array.AsReadOnly(standbyCells),
            context.RelayAfterDrop,
            EnableIdleEvacuation:
                context.EnableIdleEvacuation,
            IdleEvacuationDelayTicks:
                context.IdleEvacuationDelayTicks,
            IdleEvacuationBufferRadiusCells:
                context.IdleEvacuationBufferRadiusCells);
        var fleetPolicies = new TaskRepositoryFleetPolicyProfile(
            RequirePolicy(
                context.PathPlanner,
                "replayContext.pathPlanner"),
            RequirePolicy(
                context.TrafficPolicy,
                "replayContext.trafficPolicy"),
            RequirePolicy(
                context.TrafficSchedulerPolicy ??
                    nameof(SequentialTrafficScheduler),
                "replayContext.trafficSchedulerPolicy"),
            RequirePolicy(
                context.ExecutionPlanner,
                "replayContext.executionPlanner"),
            RequirePolicy(
                context.DeadlockVictimPolicy,
                "replayContext.deadlockVictimPolicy"),
            RequirePolicy(
                context.ExecutionPreparationFrontierPolicy,
                "replayContext.executionPreparationFrontierPolicy"),
            RequirePolicy(
                context.AlgorithmProfileId,
                "replayContext.algorithmProfileId"));
        var taskPolicies = new TaskPolicyProfile(
            taskPolicyDocument.AssignmentPolicy,
            taskPolicyDocument.ReturnPolicy,
            taskPolicyDocument.PriorityPolicy,
            taskPolicyDocument.PreemptionPolicy,
            taskPolicyDocument.ExecutionFailurePolicy);
        string? executionCheckpointError =
            context.ExecutionCheckpoint is null
                ? context.ExecutionCheckpointError ??
                    "故障重放未提供执行检查点。"
                : null;
        var document = new TaskRepositoryDocument(
            TaskRepositoryDocument.CurrentSchemaVersion,
            0,
            context.ScenarioId,
            context.MapFingerprint,
            context.MapRows,
            context.MapColumns,
            context.CellSizeMeters,
            context.ObstacleCount,
            context.WalkableCellCount,
            tickCount,
            simulatedSeconds,
            taskPolicies,
            fleetPolicies,
            Array.AsReadOnly(robots),
            dispatchOptions,
            state,
            context.ExecutionCheckpoint,
            executionCheckpointError);
        TaskRepositoryDocumentReader.Validate(document);
        return document;
    }

    private static Dictionary<string, T> BuildUniqueMap<T>(
        IReadOnlyList<T>? values,
        Func<T, string> idSelector,
        string field)
        where T : notnull
    {
        if (values is null)
        {
            throw new InvalidDataException($"{field} 缺失。");
        }

        var result = new Dictionary<string, T>(StringComparer.Ordinal);
        foreach (T value in values)
        {
            if (value is null
                || !result.TryAdd(idSelector(value), value))
            {
                throw new InvalidDataException(
                    $"{field} 包含 null 或重复项。");
            }
        }

        return result;
    }

    private static string RequirePolicy(
        string? value,
        string field) =>
        !string.IsNullOrWhiteSpace(value)
            ? value
            : throw new InvalidDataException($"{field} 缺失。");
}
