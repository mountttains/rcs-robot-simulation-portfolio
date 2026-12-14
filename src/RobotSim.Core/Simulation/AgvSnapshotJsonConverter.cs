using System.Text.Json;
using System.Text.Json.Serialization;
using RobotSim.Core.Map;
using RobotSim.Core.Robots;

namespace RobotSim.Core.Simulation;

/// <summary>
/// 机器人快照 JSON 兼容边界。
/// </summary>
/// <remarks>
/// 新记录以 <c>cell: null, hasValidCell: false</c> 表示无法映射的位姿；
/// 读取端继续兼容旧记录中的 <c>cell: { row: 0, column: 0 }</c> 占位。
/// 公共 <see cref="AgvSnapshot"/> 的非空兼容字段保持到调用方全部迁移完成。
/// </remarks>
public sealed class AgvSnapshotJsonConverter : JsonConverter<AgvSnapshot>
{
    public override AgvSnapshot Read(
        ref Utf8JsonReader reader,
        Type typeToConvert,
        JsonSerializerOptions options)
    {
        AgvSnapshotDocument document =
            JsonSerializer.Deserialize<AgvSnapshotDocument>(
                ref reader,
                options)
            ?? throw new JsonException("机器人快照根对象为空。");

        GridPosition cell;
        if (document.HasValidCell)
        {
            if (document.Cell is not { } validCell ||
                validCell.Row < 0 ||
                validCell.Column < 0)
            {
                throw new JsonException(
                    "有效机器人位姿必须携带非负 cell。");
            }

            cell = validCell;
        }
        else
        {
            if (document.Cell is { } placeholder &&
                placeholder != default)
            {
                throw new JsonException(
                    "无效机器人位姿只能省略 cell 或使用旧版 (0,0) 占位。");
            }

            cell = default;
        }

        if (document.RemainingPath is null)
        {
            throw new JsonException("机器人快照缺少 remainingPath。");
        }

        string robotId = ValidateRobotId(document.RobotId);
        ValidateCells(document.RemainingPath, "remainingPath");
        if (document.ReservedPath is not null)
        {
            ValidateCells(document.ReservedPath, "reservedPath");
        }

        ValidateNegativeCell(document.GoalCell, "goalCell");
        ValidateWorldPosition(
            document.ManualDirectTarget,
            "manualDirectTarget");
        PathExecutionOutcome? executionOutcome =
            ValidateExecutionOutcome(document.ExecutionOutcome);
        ValidateNumericState(
            document.Pose,
            document.SpeedMps,
            document.State,
            document.RecoveryAttempts,
            document.ExecutionRetryCount,
            executionOutcome);
        ValidateWaitMetadata(
            document.WaitingForRobotId,
            document.WaitingSinceTick,
            document.BlockedCell,
            document.BlockedSinceTick);
        ValidateRetreatMetadata(
            document.State,
            document.DeadlockRetreatTarget,
            document.DeadlockRetreatStep,
            document.DeadlockRetreatRequiresReplan,
            document.DeadlockVictimReason);
        if (document.ExecutionRetryExhausted
            && document.State != DispatchState.ExecutionFailed)
        {
            throw new JsonException(
                "执行重试耗尽只允许出现在 ExecutionFailed 状态。");
        }

        return new AgvSnapshot(
            robotId,
            document.Pose,
            document.State,
            cell,
            document.SpeedMps,
            document.GoalCell,
            document.WaitingForRobotId,
            Array.AsReadOnly(document.RemainingPath.ToArray()),
            document.RecoveryAttempts,
            document.ReservedPath is null
                ? null
                : Array.AsReadOnly(document.ReservedPath.ToArray()),
            document.ManualDirectTarget,
            document.HasManualForwardLookahead,
            executionOutcome,
            document.ExecutionRetryCount,
            document.HasValidCell,
            document.WaitingSinceTick,
            document.BlockedCell,
            document.BlockedSinceTick,
            document.ExecutionRetryExhausted,
            document.DeadlockRetreatTarget,
            document.DeadlockRetreatStep,
            document.DeadlockRetreatRequiresReplan,
            document.DeadlockVictimReason);
    }

    public override void Write(
        Utf8JsonWriter writer,
        AgvSnapshot value,
        JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        _ = ValidateRobotId(value.RobotId);

        if (value.RemainingPath is null)
        {
            throw new JsonException(
                "机器人快照缺少 remainingPath，拒绝序列化。");
        }

        GridPosition? validCell = value.ValidCell;
        if (value.HasValidCell != (validCell is not null))
        {
            throw new JsonException(
                "机器人快照的 HasValidCell/Cell 组合不一致，拒绝序列化。");
        }

        ValidateCells(value.RemainingPath, "remainingPath");
        if (value.ReservedPath is not null)
        {
            ValidateCells(value.ReservedPath, "reservedPath");
        }

        ValidateNegativeCell(value.GoalCell, "goalCell");
        ValidateWorldPosition(
            value.ManualDirectTarget,
            "manualDirectTarget");
        PathExecutionOutcome? executionOutcome =
            ValidateExecutionOutcome(value.ExecutionOutcome);
        ValidateNumericState(
            value.Pose,
            value.SpeedMps,
            value.State,
            value.RecoveryAttempts,
            value.ExecutionRetryCount,
            executionOutcome);
        ValidateWaitMetadata(
            value.WaitingForRobotId,
            value.WaitingSinceTick,
            value.BlockedCell,
            value.BlockedSinceTick);
        ValidateRetreatMetadata(
            value.State,
            value.DeadlockRetreatTarget,
            value.DeadlockRetreatStep,
            value.DeadlockRetreatRequiresReplan,
            value.DeadlockVictimReason);
        if (value.ExecutionRetryExhausted
            && value.State != DispatchState.ExecutionFailed)
        {
            throw new JsonException(
                "执行重试耗尽只允许出现在 ExecutionFailed 状态。");
        }

        var document = new AgvSnapshotDocument
        {
            RobotId = value.RobotId,
            Pose = value.Pose,
            State = value.State,
            Cell = validCell,
            SpeedMps = value.SpeedMps,
            GoalCell = value.GoalCell,
            WaitingForRobotId = value.WaitingForRobotId,
            RemainingPath = value.RemainingPath.ToArray(),
            RecoveryAttempts = value.RecoveryAttempts,
            ReservedPath = value.ReservedPath?.ToArray(),
            ManualDirectTarget = value.ManualDirectTarget,
            HasManualForwardLookahead =
                value.HasManualForwardLookahead,
            ExecutionOutcome = executionOutcome,
            ExecutionRetryCount = value.ExecutionRetryCount,
            HasValidCell = validCell is not null,
            WaitingSinceTick = value.WaitingSinceTick,
            BlockedCell = value.BlockedCell,
            BlockedSinceTick = value.BlockedSinceTick,
            ExecutionRetryExhausted = value.ExecutionRetryExhausted,
            DeadlockRetreatTarget = value.DeadlockRetreatTarget,
            DeadlockRetreatStep = value.DeadlockRetreatStep,
            DeadlockRetreatRequiresReplan =
                value.DeadlockRetreatRequiresReplan,
            DeadlockVictimReason = value.DeadlockVictimReason,
        };

        var documentOptions = new JsonSerializerOptions(options)
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        };
        JsonSerializer.Serialize(writer, document, documentOptions);
    }

    private static void ValidateWaitMetadata(
        string? waitingForRobotId,
        long waitingSinceTick,
        GridPosition? blockedCell,
        long blockedSinceTick)
    {
        if (waitingForRobotId is not null &&
            (string.IsNullOrWhiteSpace(waitingForRobotId) ||
             waitingForRobotId.Length > 128 ||
             waitingForRobotId.Any(char.IsControl) ||
             !string.Equals(
                 waitingForRobotId,
                 waitingForRobotId.Trim(),
                 StringComparison.Ordinal)))
        {
            throw new JsonException(
                "机器人快照的等待机器人编号必须非空白、最多 128 字符且不含控制字符。");
        }

        if (waitingSinceTick < -1 ||
            blockedSinceTick < -1 ||
            blockedCell is { Row: < 0 } or { Column: < 0 } ||
            (blockedCell is null) != (blockedSinceTick < 0) ||
            waitingSinceTick >= 0 &&
            (blockedCell is null || blockedSinceTick < waitingSinceTick))
        {
            throw new JsonException(
                "机器人快照的等待/阻塞 tick 或阻塞格配对关系非法。");
        }
    }

    private static void ValidateRetreatMetadata(
        DispatchState state,
        GridPosition? target,
        GridPosition? step,
        bool requiresReplan,
        string? victimReason)
    {
        if (target is { } targetCell
            && (targetCell.Row < 0 || targetCell.Column < 0)
            || step is { } stepCell
            && (stepCell.Row < 0 || stepCell.Column < 0)
            || target is null && (step is not null || requiresReplan)
            || target is not null && state != DispatchState.Recovering
            || victimReason is not null
                && (target is null
                    || string.IsNullOrWhiteSpace(victimReason)
                    || victimReason.Length > 512
                    || victimReason.Any(char.IsControl)
                    || !string.Equals(
                        victimReason,
                        victimReason.Trim(),
                        StringComparison.Ordinal)))
        {
            throw new JsonException(
                "机器人快照的死锁退让目标、下一步、重规划标志或选择原因不一致。");
        }
    }

    private static string ValidateRobotId(string? robotId)
    {
        if (string.IsNullOrWhiteSpace(robotId)
            || robotId.Length > 128
            || robotId.Any(char.IsControl)
            || !string.Equals(
                robotId,
                robotId.Trim(),
                StringComparison.Ordinal))
        {
            throw new JsonException(
                "机器人快照的 robotId 必须非空白、最多 128 字符、不含控制字符且没有首尾空白。");
        }

        return robotId;
    }

    private static void ValidateCells(
        IReadOnlyList<GridPosition> cells,
        string field)
    {
        ArgumentNullException.ThrowIfNull(cells);
        if (cells.Any(cell => cell.Row < 0 || cell.Column < 0))
        {
            throw new JsonException(
                $"机器人快照的 {field} 不能包含负格坐标。");
        }
    }

    private static void ValidateNegativeCell(
        GridPosition? cell,
        string field)
    {
        if (cell is { Row: < 0 } or { Column: < 0 })
        {
            throw new JsonException(
                $"机器人快照的 {field} 不能为负格坐标。");
        }
    }

    private static void ValidateWorldPosition(
        WorldPosition? position,
        string field)
    {
        if (position is { } value &&
            (!double.IsFinite(value.XMeters) ||
             !double.IsFinite(value.YMeters)))
        {
            throw new JsonException(
                $"机器人快照的 {field} 必须是有限坐标。");
        }
    }

    private static void ValidateNumericState(
        Pose2D pose,
        double speedMps,
        DispatchState state,
        int recoveryAttempts,
        int executionRetryCount,
        PathExecutionOutcome? outcome)
    {
        if (!double.IsFinite(pose.XMeters)
            || !double.IsFinite(pose.YMeters)
            || !double.IsFinite(pose.ThetaRadians)
            || !double.IsFinite(speedMps)
            || speedMps < 0.0
            || !Enum.IsDefined(state)
            || recoveryAttempts < 0
            || executionRetryCount < 0
            || outcome is { } result &&
                (!Enum.IsDefined(result.Kind)
                 || result.Cell is { Row: < 0 } or { Column: < 0 }))
        {
            throw new JsonException(
                "机器人快照包含非有限位姿、负速度/计数、未定义状态或负结果格。");
        }
    }

    private static PathExecutionOutcome? ValidateExecutionOutcome(
        PathExecutionOutcome? outcome)
    {
        if (outcome is null)
        {
            return null;
        }

        if (outcome.Sequence <= 0)
        {
            throw new JsonException(
                "机器人执行结果序号必须为正。");
        }

        try
        {
            return new PathExecutionOutcome(
                outcome.Kind,
                outcome.Cell,
                outcome.Reason,
                outcome.Sequence,
                outcome.Code,
                outcome.PathRevision,
                outcome.EventTick);
        }
        catch (ArgumentException exception)
        {
            throw new JsonException(
                "机器人执行结果的分类、格、原因、序号或稳定码不一致。",
                exception);
        }
    }

    private sealed class AgvSnapshotDocument
    {
        public string? RobotId { get; init; }

        [JsonRequired]
        public Pose2D Pose { get; init; }

        [JsonRequired]
        public DispatchState State { get; init; }

        public GridPosition? Cell { get; init; }

        [JsonRequired]
        public double SpeedMps { get; init; }

        public GridPosition? GoalCell { get; init; }

        public string? WaitingForRobotId { get; init; }

        public GridPosition[]? RemainingPath { get; init; }

        public int RecoveryAttempts { get; init; }

        public GridPosition[]? ReservedPath { get; init; }

        public WorldPosition? ManualDirectTarget { get; init; }

        public bool HasManualForwardLookahead { get; init; }

        public PathExecutionOutcome? ExecutionOutcome { get; init; }

        public int ExecutionRetryCount { get; init; }

        public bool HasValidCell { get; init; } = true;

        public long WaitingSinceTick { get; init; } = -1;

        public GridPosition? BlockedCell { get; init; }

        public long BlockedSinceTick { get; init; } = -1;

        public bool ExecutionRetryExhausted { get; init; }

        public GridPosition? DeadlockRetreatTarget { get; init; }

        public GridPosition? DeadlockRetreatStep { get; init; }

        public bool DeadlockRetreatRequiresReplan { get; init; }

        public string? DeadlockVictimReason { get; init; }
    }
}
