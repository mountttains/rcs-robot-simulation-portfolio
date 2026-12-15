using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using RobotSim.Core.Dispatch;
using RobotSim.Core.Map;
using RobotSim.Core.Metrics;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;
using RobotSim.Core.Tasks;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Persistence;

public sealed record TaskRepositoryPose(
    [property: JsonRequired] double X,
    [property: JsonRequired] double Y,
    [property: JsonRequired] double Theta);

public sealed record TaskRepositoryCell(
    [property: JsonRequired] int Row,
    [property: JsonRequired] int Column);

public sealed record TaskRepositoryRobotConfiguration(
    [property: JsonRequired] string RobotId,
    [property: JsonRequired] TaskRepositoryPose Pose,
    [property: JsonRequired] TaskRepositoryCell Cell,
    [property: JsonRequired] double MaxSpeedMps,
    [property: JsonRequired] double AccelerationMps2,
    [property: JsonRequired] double AngularSpeedDegPerSec);

public sealed record TaskRepositoryDispatchOptions(
    [property: JsonRequired] int MaxTasksPerRobot,
    double? NoProgressTimeoutSeconds,
    [property: JsonRequired]
        IReadOnlyList<TaskRepositoryCell> StandbyCells,
    [property: JsonRequired] bool RelayAfterDrop,
    bool EnableIdleEvacuation = true,
    int IdleEvacuationDelayTicks = 100,
    int IdleEvacuationBufferRadiusCells = 12);

public sealed record TaskRepositoryFleetPolicyProfile(
    [property: JsonRequired] string PathPlanner,
    [property: JsonRequired] string TrafficPolicy,
    [property: JsonRequired] string TrafficSchedulerPolicy,
    [property: JsonRequired] string ExecutionPlanner,
    [property: JsonRequired] string DeadlockVictimPolicy,
    [property: JsonRequired]
        string ExecutionPreparationFrontierPolicy,
    [property: JsonRequired] string AlgorithmProfileId);

public sealed record TaskRepositoryDocument
{
    public const string CurrentSchemaVersion = "rcs-task-repository-v6";
    public const int MaxTasks = 200_000;
    public const int MaxRobots = 10_000;

    [JsonConstructor]
    public TaskRepositoryDocument(
        string SchemaVersion,
        long SnapshotVersion,
        string ScenarioId,
        string MapFingerprint,
        int MapRows,
        int MapColumns,
        double CellSizeMeters,
        int ObstacleCount,
        int WalkableCellCount,
        long TickCount,
        double SimulatedSeconds,
        TaskPolicyProfile TaskPolicies,
        TaskRepositoryFleetPolicyProfile FleetPolicies,
        IReadOnlyList<TaskRepositoryRobotConfiguration> Robots,
        TaskRepositoryDispatchOptions DispatchOptions,
        TaskRepositoryState State,
        TaskRepositoryExecutionCheckpoint? ExecutionCheckpoint,
        string? ExecutionCheckpointError)
    {
        ArgumentNullException.ThrowIfNull(TaskPolicies);
        ArgumentNullException.ThrowIfNull(FleetPolicies);
        ArgumentNullException.ThrowIfNull(Robots);
        ArgumentNullException.ThrowIfNull(DispatchOptions);
        ArgumentNullException.ThrowIfNull(DispatchOptions.StandbyCells);
        ArgumentNullException.ThrowIfNull(State);
        if (!string.Equals(
                SchemaVersion,
                CurrentSchemaVersion,
                StringComparison.Ordinal)
            || !IsIdentifier(ScenarioId)
            || !IsSha256Hex(MapFingerprint)
            || !IsPolicyText(FleetPolicies.PathPlanner)
            || !IsPolicyText(FleetPolicies.TrafficPolicy)
            || !IsPolicyText(FleetPolicies.TrafficSchedulerPolicy)
            || !IsPolicyText(FleetPolicies.ExecutionPlanner)
            || !IsPolicyText(FleetPolicies.DeadlockVictimPolicy)
            || !IsPolicyText(
                FleetPolicies.ExecutionPreparationFrontierPolicy)
            || !IsPolicyText(FleetPolicies.AlgorithmProfileId)
            || SnapshotVersion < 0
            || MapRows <= 0
            || MapColumns <= 0
            || !double.IsFinite(CellSizeMeters)
            || CellSizeMeters <= 0.0
            || ObstacleCount < 0
            || (long)ObstacleCount > (long)MapRows * MapColumns
            || WalkableCellCount !=
                (long)MapRows * MapColumns - ObstacleCount
            || TickCount < 0
            || !double.IsFinite(SimulatedSeconds)
            || SimulatedSeconds < 0.0
            || State.Tasks.Count > MaxTasks
            || Robots.Count == 0
            || Robots.Count > MaxRobots
            || DispatchOptions.MaxTasksPerRobot < 1
            || DispatchOptions.NoProgressTimeoutSeconds is { } timeout
                && (!double.IsFinite(timeout) || timeout < 0.0)
            || ExecutionCheckpoint is null
                && !IsPlanText(ExecutionCheckpointError)
            || ExecutionCheckpoint is not null
                && ExecutionCheckpointError is not null)
        {
            throw new ArgumentException(
                "任务仓库包含非法版本、场景、时间或集合边界。");
        }

        TaskRepositoryRobotConfiguration[] robots = Robots.ToArray();
        var robotIds = new HashSet<string>(StringComparer.Ordinal);
        var robotCells = new HashSet<TaskRepositoryCell>();
        foreach (TaskRepositoryRobotConfiguration robot in robots)
        {
            if (robot is null
                || robot.Pose is null
                || robot.Cell is null
                || !IsIdentifier(robot.RobotId)
                || !robotIds.Add(robot.RobotId)
                || !double.IsFinite(robot.Pose.X)
                || !double.IsFinite(robot.Pose.Y)
                || !double.IsFinite(robot.Pose.Theta)
                || robot.Cell.Row < 0
                || robot.Cell.Column < 0
                || robot.Cell.Row >= MapRows
                || robot.Cell.Column >= MapColumns
                || !robotCells.Add(robot.Cell)
                || DeriveCell(
                    robot.Pose,
                    CellSizeMeters,
                    MapRows,
                    MapColumns) !=
                    new GridPosition(robot.Cell.Row, robot.Cell.Column)
                || !(robot.MaxSpeedMps > 0.0)
                || !double.IsFinite(robot.MaxSpeedMps)
                || !(robot.AccelerationMps2 > 0.0)
                || !double.IsFinite(robot.AccelerationMps2)
                || !(robot.AngularSpeedDegPerSec > 0.0)
                || !double.IsFinite(robot.AngularSpeedDegPerSec))
            {
                throw new ArgumentException(
                    "任务仓库机器人配置包含非法、重复或非正数项。");
            }
        }

        TaskRepositoryCell[] standbyCells =
            DispatchOptions.StandbyCells.ToArray();
        var standbyCellSet = new HashSet<GridPosition>();
        if (standbyCells.Any(cell =>
                cell is null
                || cell.Row < 0
                || cell.Column < 0
                || !standbyCellSet.Add(new GridPosition(
                    cell.Row,
                    cell.Column))))
        {
            throw new ArgumentException(
                "任务仓库待命格包含负坐标或重复格。");
        }

        if (ExecutionCheckpoint is not null)
        {
            FleetExecutionCheckpoint runtime =
                ExecutionCheckpoint.RestoreRuntime();
            string[] checkpointRobotIds = runtime.Robots
                .Select(robot => robot.RobotId)
                .Order(StringComparer.Ordinal)
                .ToArray();
            string[] documentRobotIds = robotIds
                .Order(StringComparer.Ordinal)
                .ToArray();
            Dictionary<string, GridPosition> robotCellsById =
                robots.ToDictionary(
                    robot => robot.RobotId,
                    robot => new GridPosition(
                        robot.Cell.Row,
                        robot.Cell.Column),
                    StringComparer.Ordinal);
            Dictionary<string, TaskRepositoryRobotConfiguration>
                robotConfigurationById = robots.ToDictionary(
                    robot => robot.RobotId,
                    StringComparer.Ordinal);
            if (runtime.TickCount != TickCount
                || Math.Abs(
                    runtime.SimulatedSeconds - SimulatedSeconds)
                    > 1e-9
                || !checkpointRobotIds.SequenceEqual(
                    documentRobotIds,
                    StringComparer.Ordinal))
            {
                throw new ArgumentException(
                    "执行检查点的时间或机器人集合与任务仓库不一致。");
            }

            Dictionary<string, TrafficReservationHold> trafficHolds =
                runtime.Traffic.Holds.ToDictionary(
                    hold => hold.RobotId,
                    StringComparer.Ordinal);
            if (runtime.Traffic.Holds.Any(hold =>
                    hold.Cells.Any(cell =>
                        cell.Row >= MapRows
                        || cell.Column >= MapColumns))
                || runtime.Robots.Any(robot =>
                    !trafficHolds.TryGetValue(
                        robot.RobotId,
                        out TrafficReservationHold? hold)
                    || !hold.Cells.Contains(
                        robotCellsById[robot.RobotId])))
            {
                throw new ArgumentException(
                    "执行检查点的交通持有格超出地图或未包含机器人当前格。");
            }

            foreach (RobotExecutionCheckpoint robot in runtime.Robots)
            {
                PathExecutionCheckpoint execution = robot.Execution;
                GridPosition[] path = execution.ActivePath
                    .ToArray();
                bool invalidCell = robot.CurrentCell.Row >= MapRows
                    || robot.CurrentCell.Column >= MapColumns
                    || path.Any(cell =>
                        cell.Row >= MapRows
                        || cell.Column >= MapColumns)
                    || execution.GoalCell is { } goal
                        && (goal.Row >= MapRows
                            || goal.Column >= MapColumns)
                    || execution.BlockedCell is { } blocked
                        && (blocked.Row >= MapRows
                            || blocked.Column >= MapColumns)
                    || execution.ManualDirectTarget is { } directTarget
                        && (directTarget.XMeters < 0.0
                            || directTarget.YMeters < 0.0
                            || directTarget.XMeters >=
                                MapColumns * CellSizeMeters
                            || directTarget.YMeters >=
                                MapRows * CellSizeMeters)
                    || execution.ManualForwardRun is { } manualForward
                        && (manualForward.EndCell.Row >= MapRows
                            || manualForward.EndCell.Column >= MapColumns)
                    || execution.DeadlockRetreat is { } retreat
                        && (retreat.Target.Row >= MapRows
                            || retreat.Target.Column >= MapColumns
                            || retreat.Step is { } retreatStep
                                && (retreatStep.Row >= MapRows
                                    || retreatStep.Column >= MapColumns))
                    || execution.LastOutcome?.Cell is { } outcomeCell
                        && (outcomeCell.Row >= MapRows
                            || outcomeCell.Column >= MapColumns);
                bool discontinuous = path
                    .Zip(path.Skip(1))
                    .Any(pair =>
                        Math.Abs(
                            (long)pair.First.Row -
                            pair.Second.Row)
                        + Math.Abs(
                            (long)pair.First.Column -
                            pair.Second.Column) != 1);
                bool cursorMismatch = path.Length > 0
                    && !IsCheckpointCursorCell(
                        path,
                        execution.PathIndex,
                        execution.SegmentPhase,
                        execution.SegmentEndIndex,
                        robotCellsById[robot.RobotId]);
                bool currentCellMismatch =
                    robot.CurrentCell !=
                    robotCellsById[robot.RobotId];
                TaskRepositoryRobotConfiguration configuration =
                    robotConfigurationById[robot.RobotId];
                bool physicalMismatch = false;
                if (robot.Physical is { } physical)
                {
                    int physicalRow = (int)Math.Floor(
                        physical.Pose.YMeters / CellSizeMeters);
                    int physicalColumn = (int)Math.Floor(
                        physical.Pose.XMeters / CellSizeMeters);
                    physicalMismatch =
                        Math.Abs(
                            physical.Pose.XMeters -
                            configuration.Pose.X) > 1e-9
                        || Math.Abs(
                            physical.Pose.YMeters -
                            configuration.Pose.Y) > 1e-9
                        || Math.Abs(
                            Pose2D.ShortestDeltaRadians(
                                physical.Pose.ThetaRadians,
                                configuration.Pose.Theta)) > 1e-9
                        || physicalRow != robot.CurrentCell.Row
                        || physicalColumn != robot.CurrentCell.Column
                        || Math.Abs(
                            physical.LinearMotion.MaxSpeedMps -
                            configuration.MaxSpeedMps) > 1e-9
                        || Math.Abs(
                            physical.LinearMotion.AccelerationMps2 -
                            configuration.AccelerationMps2) > 1e-9
                        || Math.Abs(
                            physical.Rotation.AngularSpeedDegPerSec -
                            configuration.AngularSpeedDegPerSec) > 1e-9;
                }

                if (invalidCell
                    || discontinuous
                    || cursorMismatch
                    || currentCellMismatch
                    || physicalMismatch)
                {
                    throw new ArgumentException(
                        $"执行检查点机器人 {robot.RobotId} 的路径或格与地图不一致。");
                }
            }
        }

        this.SchemaVersion = SchemaVersion;
        this.SnapshotVersion = SnapshotVersion;
        this.ScenarioId = ScenarioId;
        this.MapFingerprint = MapFingerprint;
        this.MapRows = MapRows;
        this.MapColumns = MapColumns;
        this.CellSizeMeters = CellSizeMeters;
        this.ObstacleCount = ObstacleCount;
        this.WalkableCellCount = WalkableCellCount;
        this.TickCount = TickCount;
        this.SimulatedSeconds = SimulatedSeconds;
        this.TaskPolicies = TaskPolicies;
        this.FleetPolicies = FleetPolicies;
        this.Robots = Array.AsReadOnly(robots);
        this.DispatchOptions = new TaskRepositoryDispatchOptions(
            DispatchOptions.MaxTasksPerRobot,
            DispatchOptions.NoProgressTimeoutSeconds,
            Array.AsReadOnly(standbyCells),
            DispatchOptions.RelayAfterDrop,
            DispatchOptions.EnableIdleEvacuation,
            DispatchOptions.IdleEvacuationDelayTicks,
            DispatchOptions.IdleEvacuationBufferRadiusCells);
        this.State = State;
        this.ExecutionCheckpoint = ExecutionCheckpoint;
        this.ExecutionCheckpointError = ExecutionCheckpointError;
    }

    [JsonRequired]
    public string SchemaVersion { get; init; }

    [JsonRequired]
    public long SnapshotVersion { get; init; }

    [JsonRequired]
    public string ScenarioId { get; init; }

    [JsonRequired]
    public string MapFingerprint { get; init; }

    [JsonRequired]
    public int MapRows { get; init; }

    [JsonRequired]
    public int MapColumns { get; init; }

    [JsonRequired]
    public double CellSizeMeters { get; init; }

    [JsonRequired]
    public int ObstacleCount { get; init; }

    [JsonRequired]
    public int WalkableCellCount { get; init; }

    [JsonRequired]
    public long TickCount { get; init; }

    [JsonRequired]
    public double SimulatedSeconds { get; init; }

    [JsonRequired]
    public TaskPolicyProfile TaskPolicies { get; init; }

    [JsonRequired]
    public TaskRepositoryFleetPolicyProfile FleetPolicies { get; init; }

    [JsonRequired]
    public IReadOnlyList<TaskRepositoryRobotConfiguration> Robots { get; init; }

    [JsonRequired]
    public TaskRepositoryDispatchOptions DispatchOptions { get; init; }

    [JsonRequired]
    public TaskRepositoryState State { get; init; }

    [JsonRequired]
    public TaskRepositoryExecutionCheckpoint? ExecutionCheckpoint { get; init; }

    [JsonRequired]
    public string? ExecutionCheckpointError { get; init; }

    private static bool IsIdentifier(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Length <= 128
        && value.All(character => !char.IsControl(character))
        && string.Equals(
            value,
            value.Trim(),
            StringComparison.Ordinal);

    private static bool IsCheckpointCursorCell(
        IReadOnlyList<GridPosition> path,
        int pathIndex,
        PathExecutionSegmentPhase segmentPhase,
        int segmentEndIndex,
        GridPosition currentCell)
    {
        if (pathIndex < 0
            || pathIndex >= path.Count
            || path[pathIndex] == currentCell)
        {
            return pathIndex >= 0
                && pathIndex < path.Count;
        }

        if (segmentPhase != PathExecutionSegmentPhase.Moving
            || segmentEndIndex <= pathIndex
            || segmentEndIndex >= path.Count)
        {
            return false;
        }

        for (int index = pathIndex + 1;
             index <= segmentEndIndex;
             index++)
        {
            if (path[index] == currentCell)
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsSha256Hex(string? value) =>
        value is { Length: 64 }
        && value.All(character =>
            character is >= '0' and <= '9'
                or >= 'a' and <= 'f'
                or >= 'A' and <= 'F');

    private static bool IsPolicyText(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Length <= 256
        && value.All(character => !char.IsControl(character))
        && string.Equals(
            value,
            value.Trim(),
            StringComparison.Ordinal);

    internal static bool IsPlanText(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Length <= 4_096
        && value.All(character => !char.IsControl(character))
        && string.Equals(
            value,
            value.Trim(),
            StringComparison.Ordinal);

    private static GridPosition? DeriveCell(
        TaskRepositoryPose pose,
        double cellSizeMeters,
        int rows,
        int columns)
    {
        if (!double.IsFinite(pose.X)
            || !double.IsFinite(pose.Y)
            || pose.X < 0.0
            || pose.Y < 0.0)
        {
            return null;
        }

        double rowValue = Math.Floor(pose.Y / cellSizeMeters);
        double columnValue = Math.Floor(pose.X / cellSizeMeters);
        if (rowValue < 0.0
            || columnValue < 0.0
            || rowValue >= rows
            || columnValue >= columns)
        {
            return null;
        }

        return new GridPosition((int)rowValue, (int)columnValue);
    }
}

public static class TaskRepositoryDocumentReader
{
    public const int MaxDocumentBytes = 32 * 1024 * 1024;
    public const int MaxTasks = 200_000;

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    public static TaskRepositoryDocument Read(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);
        if (Encoding.UTF8.GetByteCount(json) > MaxDocumentBytes)
        {
            throw new InvalidDataException(
                $"任务仓库超过 {MaxDocumentBytes} 字节上限。");
        }

        TaskRepositoryDocument? document;
        try
        {
            document = JsonSerializer.Deserialize<TaskRepositoryDocument>(
                json,
                Options);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException(
                "任务仓库不是有效的 JSON 或字段结构。",
                ex);
        }
        catch (ArgumentException ex)
        {
            throw new InvalidDataException(
                "任务仓库包含无效字段值。",
                ex);
        }

        if (document is null)
        {
            throw new InvalidDataException("任务仓库根对象为空。");
        }

        Validate(document);
        return document;
    }

    public static async Task<TaskRepositoryDocument> ReadAsync(
        string path,
        CancellationToken cancellationToken = default)
    {
        string json = await BoundedTextFileReader.ReadAllTextAsync(
            path,
            MaxDocumentBytes,
            "任务仓库",
            cancellationToken);
        return Read(json);
    }

    public static void Validate(TaskRepositoryDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(document.State);
        ArgumentNullException.ThrowIfNull(document.TaskPolicies);
        ArgumentNullException.ThrowIfNull(document.FleetPolicies);
        ArgumentNullException.ThrowIfNull(document.Robots);
        ArgumentNullException.ThrowIfNull(document.DispatchOptions);
        ArgumentNullException.ThrowIfNull(document.DispatchOptions.StandbyCells);
        TaskRepositoryState state = document.State;
        ArgumentNullException.ThrowIfNull(state.TaskEvents);
        ArgumentNullException.ThrowIfNull(state.Throughput);
        if (document.ExecutionCheckpoint is null)
        {
            if (!TaskRepositoryDocument.IsPlanText(
                    document.ExecutionCheckpointError))
            {
                throw new InvalidDataException(
                    "任务仓库缺少执行检查点或排除原因。");
            }
        }
        else
        {
            if (document.ExecutionCheckpointError is not null)
            {
                throw new InvalidDataException(
                    "包含执行检查点时不得同时携带排除原因。");
            }

            FleetExecutionCheckpoint runtime =
                document.ExecutionCheckpoint.RestoreRuntime();
            if (runtime.TickCount != document.TickCount
                || Math.Abs(
                    runtime.SimulatedSeconds -
                    document.SimulatedSeconds) > 1e-9
                || runtime.Robots.Count != document.Robots.Count
                || !runtime.Robots
                    .Select(robot => robot.RobotId)
                    .Order(StringComparer.Ordinal)
                    .SequenceEqual(
                        document.Robots
                            .Select(robot => robot.RobotId)
                            .Order(StringComparer.Ordinal),
                        StringComparer.Ordinal))
            {
                throw new InvalidDataException(
                    "任务仓库执行检查点的时间或机器人集合不一致。");
            }
        }

        if (state.Tasks.Count > MaxTasks
            || state.PreemptionCount < 0
            || state.NextTaskSequence < 0)
        {
            throw new InvalidDataException(
                "任务仓库任务数、抢占计数或下一任务序号越界。");
        }

        var taskById = new Dictionary<string, SortingTaskSnapshot>(
            StringComparer.Ordinal);
        long maxTaskSequence = 0;
        foreach (TaskRepositoryTaskState taskState in state.Tasks)
        {
            ArgumentNullException.ThrowIfNull(taskState);
            SortingTaskSnapshot task = taskState.Task;
            task.Validate(
                document.SimulatedSeconds,
                requireDropCompletionForReturning: true);
            if (taskState.StartedSeconds is { } started
                && (!double.IsFinite(started)
                    || started < task.CreatedSeconds
                    || started > document.SimulatedSeconds + 1e-9)
                || !double.IsFinite(
                    taskState.RemainingDwellSeconds)
                || taskState.RemainingDwellSeconds < 0.0
                || taskState.ReturnStationId is { } returnStationId
                    && !IsIdentifier(returnStationId)
                || taskState.ReturnCell is { } returnCell
                    && (returnCell.Row < 0 || returnCell.Column < 0)
                || !double.IsFinite(taskState.ProgressSeconds)
                || taskState.ProgressSeconds < task.CreatedSeconds
                || taskState.ProgressSeconds >
                    document.SimulatedSeconds + 1e-9
                || taskState.LastSeenCell is { } lastSeen
                    && (lastSeen.Row < 0 || lastSeen.Column < 0)
                || taskState.LastConsumedExecutionOutcomeSequence < 0
                || (taskState.LastConsumedExecutionOutcomeRobotId
                        is null)
                    != (taskState.LastConsumedExecutionOutcomeSequence
                        == 0)
                || taskState.LastConsumedExecutionOutcomeRobotId
                    is { } consumedRobot
                    && !IsIdentifier(consumedRobot)
                || taskState.LastHandledExecutionFailureSequence < 0
                || (taskState.LastHandledExecutionFailureRobotId
                        is null)
                    != (taskState.LastHandledExecutionFailureSequence
                        == 0)
                || taskState.LastHandledExecutionFailureRobotId
                    is { } handledRobot
                    && !IsIdentifier(handledRobot)
                || task.State == TaskState.Created
                    && taskState.StartedSeconds is not null
                || RequiresStartedBeforeTerminal(task.State)
                    && taskState.StartedSeconds is null)
            {
                throw new InvalidDataException(
                    "任务仓库补充执行字段无效。");
            }

            if (!taskById.TryAdd(task.TaskId, task))
            {
                throw new InvalidDataException(
                    "任务仓库包含重复任务编号。");
            }

            if (TaskRepositoryIdentity.TryParseTaskSequence(
                    task.TaskId,
                    out long sequence))
            {
                maxTaskSequence = Math.Max(
                    maxTaskSequence,
                    sequence);
            }
            else
            {
                throw new InvalidDataException(
                    $"任务编号 {task.TaskId} 不符合 Tnnnn 格式。");
            }
        }

        if (state.NextTaskSequence < maxTaskSequence)
        {
            throw new InvalidDataException(
                "任务仓库下一任务序号小于现有任务序号。");
        }

        var traceState = new TaskEventTraceState(
            state.TaskEvents.Events ??
                throw new InvalidDataException(
                    "任务仓库事件数组缺失。"),
            state.TaskEvents.Sequence,
            state.TaskEvents.DroppedEventCount);
        new TaskEventTrace().ValidateState(traceState);
        _ = new TaskFlowSnapshot(
            TaskFlowSnapshot.CurrentSchemaVersion,
            document.SnapshotVersion,
            document.TickCount,
            document.SimulatedSeconds,
            document.ScenarioId,
            document.TaskPolicies,
            taskById.Values.ToArray(),
            traceState.Events,
            traceState.DroppedEventCount);
        foreach (TaskEvent taskEvent in traceState.Events)
        {
            if (!taskById.ContainsKey(taskEvent.TaskId)
                || taskEvent.TickCount > document.TickCount
                || taskEvent.SimulatedSeconds >
                    document.SimulatedSeconds + 1e-9)
            {
                throw new InvalidDataException(
                    "任务仓库事件引用了未知任务或未来时刻。");
            }
        }

        var robotTaskIds = new HashSet<string>(
            StringComparer.Ordinal);
        var configuredRobotIds = document.Robots
            .Select(robot => robot.RobotId)
            .ToHashSet(StringComparer.Ordinal);
        var taskIds = new HashSet<string>(
            taskById.Keys,
            StringComparer.Ordinal);
        foreach (TaskRepositoryRobotTaskBinding binding in
                 state.RobotToTask)
        {
            if (!IsIdentifier(binding.RobotId)
                || !configuredRobotIds.Contains(binding.RobotId)
                || !taskIds.Contains(binding.TaskId)
                || !robotTaskIds.Add(binding.RobotId))
            {
                throw new InvalidDataException(
                    "任务仓库机器人绑定包含非法、重复或未知任务。");
            }
        }

        foreach (SortingTaskSnapshot task in taskById.Values)
        {
            bool hasBinding = state.RobotToTask.Any(binding =>
                string.Equals(
                    binding.TaskId,
                    task.TaskId,
                    StringComparison.Ordinal));
            bool shouldHaveBinding =
                task.AssignedRobotId is not null;
            if (hasBinding != shouldHaveBinding
                || task.AssignedRobotId is { } assignedRobotId
                    && !configuredRobotIds.Contains(assignedRobotId))
            {
                throw new InvalidDataException(
                    $"任务 {task.TaskId} 的机器人绑定与映射不一致。");
            }

            if (shouldHaveBinding
                && !state.RobotToTask.Any(binding =>
                    string.Equals(
                        binding.RobotId,
                        task.AssignedRobotId,
                        StringComparison.Ordinal)
                    && string.Equals(
                        binding.TaskId,
                        task.TaskId,
                        StringComparison.Ordinal)))
            {
                throw new InvalidDataException(
                    $"任务 {task.TaskId} 的机器人映射不匹配。");
            }
        }

        ValidateRobotCounters(state.RobotPreemptionCounts);
        ValidateRobotCounters(state.RobotLastPreemptionTimes);
        ValidateRobotPreemptionState(
            state,
            document.SimulatedSeconds,
            configuredRobotIds);
        var emergencyHeldRobotIds = new HashSet<string>(
            StringComparer.Ordinal);
        foreach (string robotId in state.EmergencyHeldRobotIds)
        {
            if (!IsIdentifier(robotId)
                || !configuredRobotIds.Contains(robotId)
                || !emergencyHeldRobotIds.Add(robotId))
            {
                throw new InvalidDataException(
                    "任务仓库急停保持机器人包含非法或重复编号。");
            }
        }

        if (state.LastAssignedRobotId is { } lastAssignedRobotId
            && (!IsIdentifier(lastAssignedRobotId)
                || !configuredRobotIds.Contains(lastAssignedRobotId)))
        {
            throw new InvalidDataException(
                "任务仓库公平派发游标引用了非法或未知机器人。");
        }

        var assignmentCountRobotIds = new HashSet<string>(
            StringComparer.Ordinal);
        foreach (TaskRepositoryRobotAssignmentCount count in
                 state.RobotAssignmentCounts)
        {
            if (!IsIdentifier(count.RobotId)
                || !configuredRobotIds.Contains(count.RobotId)
                || count.Count < 0
                || !assignmentCountRobotIds.Add(count.RobotId))
            {
                throw new InvalidDataException(
                    "任务仓库公平派单计数包含非法、未知或重复机器人。");
            }
        }

        if (document.DispatchOptions.StandbyCells.Any(cell =>
                cell is null
                || cell.Row >= document.MapRows
                || cell.Column >= document.MapColumns))
        {
            throw new InvalidDataException(
                "任务仓库待命格超出地图边界。");
        }

        TaskRepositoryThroughputState throughput = state.Throughput;
        ThroughputMetrics.ValidateState(
            new ThroughputMetricsState(
                throughput.CountedTaskIds ??
                    throw new InvalidDataException(
                        "任务仓库产能样本缺失。"),
                throughput.CycleSampleCount,
                throughput.CycleMeanSeconds,
                throughput.CompletedTasks,
                throughput.FailedTasks,
                throughput.CancelledTasks));
        string[] terminalTaskIds = taskById.Values
            .Where(task => task.IsTerminal)
            .Select(task => task.TaskId)
            .Order(StringComparer.Ordinal)
            .ToArray();
        string[] countedTaskIds = throughput.CountedTaskIds
            .Order(StringComparer.Ordinal)
            .ToArray();
        if (!terminalTaskIds.SequenceEqual(
                countedTaskIds,
                StringComparer.Ordinal)
            || throughput.CompletedTasks != taskById.Values.Count(task =>
                task.State == TaskState.Completed)
            || throughput.FailedTasks != taskById.Values.Count(task =>
                task.State == TaskState.Failed)
            || throughput.CancelledTasks != taskById.Values.Count(task =>
                task.State == TaskState.Cancelled))
        {
            throw new InvalidDataException(
                "任务仓库产能状态与终态任务不一致。");
        }
    }

    private static void ValidateRobotCounters<T>(
        IReadOnlyList<T> counters)
        where T : struct
    {
        ArgumentNullException.ThrowIfNull(counters);
        var robotIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (T item in counters)
        {
            string? robotId = item switch
            {
                TaskRepositoryRobotPreemptionCount count =>
                    count.RobotId,
                TaskRepositoryRobotPreemptionTime time =>
                    time.RobotId,
                _ => null,
            };
            if (!IsIdentifier(robotId)
                || !robotIds.Add(robotId!))
            {
                throw new InvalidDataException(
                    "任务仓库机器人抢占计数包含非法或重复编号。");
            }

            bool invalid = item switch
            {
                TaskRepositoryRobotPreemptionCount count =>
                    count.Count <= 0,
                TaskRepositoryRobotPreemptionTime time =>
                    !double.IsFinite(time.SimulatedSeconds)
                    || time.SimulatedSeconds < 0.0,
                _ => true,
            };
            if (invalid)
            {
                throw new InvalidDataException(
                    "任务仓库机器人抢占计数或时刻无效。");
            }
        }
    }

    private static void ValidateRobotPreemptionState(
        TaskRepositoryState state,
        double simulatedSeconds,
        IReadOnlySet<string> configuredRobotIds)
    {
        var counts = state.RobotPreemptionCounts.ToDictionary(
            count => count.RobotId,
            count => count.Count,
            StringComparer.Ordinal);
        var times = state.RobotLastPreemptionTimes.ToDictionary(
            time => time.RobotId,
            time => time.SimulatedSeconds,
            StringComparer.Ordinal);
        long totalPerRobot = counts.Values.Sum(value => (long)value);
        if (!counts.Keys.ToHashSet(StringComparer.Ordinal).SetEquals(times.Keys)
            || counts.Keys.Any(robotId =>
                !configuredRobotIds.Contains(robotId))
            || times.Values.Any(time =>
                time > simulatedSeconds + 1e-9)
            || state.PreemptionCount != int.MaxValue
                && totalPerRobot > state.PreemptionCount)
        {
            throw new InvalidDataException(
                "任务仓库机器人抢占计数、最近时刻与全局计数不一致。");
        }
    }

    private static bool RequiresStartedBeforeTerminal(
        TaskState state) =>
        state is TaskState.Assigned
            or TaskState.ToPickup
            or TaskState.Picking
            or TaskState.ToDrop
            or TaskState.Dropping
            or TaskState.Returning
            or TaskState.AwaitingReassignment
            or TaskState.Completed;

    private static bool IsIdentifier(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Length <= 128
        && value.All(character => !char.IsControl(character))
        && string.Equals(
            value,
            value.Trim(),
            StringComparison.Ordinal);
}

public interface ITaskRepositoryStore
{
    Task SaveAsync(
        string destination,
        TaskRepositoryDocument document,
        CancellationToken cancellationToken = default);

    Task<TaskRepositoryDocument> ReadAsync(
        string source,
        CancellationToken cancellationToken = default);
}

public sealed class JsonTaskRepositoryStore : ITaskRepositoryStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public async Task SaveAsync(
        string destination,
        TaskRepositoryDocument document,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destination);
        ArgumentNullException.ThrowIfNull(document);

        TaskRepositoryDocumentReader.Validate(document);
        string json = JsonSerializer.Serialize(document, Options);
        _ = TaskRepositoryDocumentReader.Read(json);
        await AtomicTextFileWriter.WriteAllTextAsync(
            destination,
            json,
            TaskRepositoryDocumentReader.MaxDocumentBytes,
            "任务仓库",
            cancellationToken);
    }

    public Task<TaskRepositoryDocument> ReadAsync(
        string source,
        CancellationToken cancellationToken = default) =>
        TaskRepositoryDocumentReader.ReadAsync(
            source,
            cancellationToken);
}

