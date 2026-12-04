using RobotSim.Core.Map;
using RobotSim.Core.Tasks;

namespace RobotSim.Core.Simulation;

/// <summary>一次只读不变量检查发现的问题。</summary>
public sealed record InvariantViolation(
    string Code,
    string Message,
    long TickCount,
    double SimulatedSeconds,
    IReadOnlyList<string> RobotIds);

/// <summary>不变量监督所需的 TASK 绑定只读投影。</summary>
public sealed record SimulationTaskBindingSnapshot(
    string TaskId,
    string State,
    bool IsTerminal,
    string? AssignedRobotId,
    GridPosition? ExpectedGoalCell = null);

/// <summary>不变量监督所需的 TASK 事件只读投影。</summary>
public sealed record SimulationTaskEventSnapshot(
    long Sequence,
    long TickCount,
    double SimulatedSeconds,
    string TaskId,
    string? ToState,
    bool IsTerminalState,
    double? DropCompletedSeconds = null,
    string? Code = null,
    string? Detail = null);

/// <summary>
/// 系统级仿真不变量监督器。
/// </summary>
/// <remarks>
/// <para>
/// 本组件只接收不可变快照，只返回违反项。它不持有 Fleet、任务、交通表或运行状态，
/// 也不提供任何写方法。处置由 <see cref="SimulationHost"/> 调用运行状态机完成。
/// </para>
/// <para>
/// 单台机器人进入 <see cref="DispatchState.DeadlockRecoveryFailed"/> 或
/// <see cref="DispatchState.ExecutionFailed"/> 属于局部失败，不在本监督器中升级；
/// 只有快照自身违反系统级性质才产生 `<c>INV-S8</c>`。
/// </para>
/// </remarks>
public sealed class InvariantSupervisor
{
    public const string DuplicateRobotIdCode = "INV-SIM-ROBOT-ID-UNIQUE";
    public const string SameCellConflictCode = "INV-S8";
    public const string CurrentCellReservationCode = "INV-SIM-CURRENT-CELL-RESERVED";
    public const string ReservedCellOwnershipCode = "INV-SIM-RESERVED-CELL-UNIQUE";
    public const string DeadlockCycleCode = "INV-SIM-DEADLOCK-CYCLE";
    public const string TaskRobotExistsCode = "INV-SIM-TASK-ROBOT-EXISTS";
    public const string TaskRobotUniqueCode = "INV-SIM-TASK-ROBOT-UNIQUE";
    public const string TaskStageBindingCode = "INV-SIM-TASK-STAGE-BINDING";
    public const string TaskEventTimeCode = "INV-SIM-TASK-EVENT-TIME";
    public const string TaskEventTerminalTailCode =
        "INV-SIM-TASK-EVENT-AFTER-TERMINAL";
    public const string TaskEventStateCode = "INV-SIM-TASK-EVENT-STATE";
    public const string DispatchExecutionConsistencyCode =
        "INV-SIM-DISPATCH-EXEC-CONSISTENCY";
    public const string WaitingRobotReferenceCode =
        "INV-SIM-WAITING-ROBOT-EXISTS";
    public const string WaitingMetadataCode =
        "INV-SIM-WAITING-METADATA";
    public const string ExecutionOutcomeMetadataCode =
        "INV-SIM-EXEC-OUTCOME-METADATA";
    public const string RobotNumericStateCode =
        "INV-SIM-ROBOT-NUMERIC-STATE";
    public const string SnapshotNumericStateCode =
        "INV-SIM-SNAPSHOT-NUMERIC-STATE";
    public const string RobotCollectionCode =
        "INV-SIM-ROBOT-COLLECTION";
    public const string RobotIdValueCode =
        "INV-SIM-ROBOT-ID-VALID";
    public const string TaskIdentityCode =
        "INV-SIM-TASK-ID-VALID";
    public const string TaskEventMetadataCode =
        "INV-SIM-TASK-EVENT-METADATA";

    private static readonly HashSet<string> KnownTaskStates =
        new(Enum.GetNames<TaskState>(), StringComparer.Ordinal);

    private static readonly HashSet<string> TerminalTaskStates =
        new(
            new[]
            {
                nameof(TaskState.Completed),
                nameof(TaskState.Failed),
                nameof(TaskState.Cancelled),
            },
            StringComparer.Ordinal);

    /// <summary>检查一份完整拍末快照，返回全部违反项。</summary>
    public IReadOnlyList<InvariantViolation> Check(
        FleetSnapshot snapshot,
        IReadOnlyList<SimulationTaskBindingSnapshot>? taskBindings = null,
        IReadOnlyList<SimulationTaskEventSnapshot>? taskEvents = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        var violations = new List<InvariantViolation>();
        if (snapshot.Robots is null)
        {
            violations.Add(CreateViolation(
                snapshot,
                SnapshotNumericStateCode,
                "舰队快照缺少机器人集合。",
                Array.Empty<string>()));
            return Array.AsReadOnly(violations.ToArray());
        }

        if (snapshot.TickCount < 0
            || !double.IsFinite(snapshot.SimulatedSeconds)
            || snapshot.SimulatedSeconds < 0.0)
        {
            violations.Add(CreateViolation(
                snapshot,
                SnapshotNumericStateCode,
                "舰队快照的 tick 或仿真时间非法。",
                Array.Empty<string>()));
        }

        foreach (AgvSnapshot robot in snapshot.Robots
                     .Where(robot =>
                         string.IsNullOrWhiteSpace(robot.RobotId)
                         || robot.RobotId.Length > 128
                         || robot.RobotId.Any(char.IsControl)
                         || !string.Equals(
                             robot.RobotId,
                             robot.RobotId.Trim(),
                             StringComparison.Ordinal))
                     .OrderBy(robot => robot.RobotId, StringComparer.Ordinal))
        {
            violations.Add(CreateViolation(
                snapshot,
                RobotIdValueCode,
                "机器人快照包含空、过长、带控制字符或有首尾空白的编号。",
                string.IsNullOrWhiteSpace(robot.RobotId)
                    ? Array.Empty<string>()
                    : new[] { robot.RobotId }));
        }

        HashSet<string> knownRobotIds = snapshot.Robots
            .Select(robot => robot.RobotId)
            .ToHashSet(StringComparer.Ordinal);

        IReadOnlyList<string>? deadlockCycle = snapshot.DeadlockCycle;
        if (deadlockCycle is null)
        {
            violations.Add(CreateViolation(
                snapshot,
                DeadlockCycleCode,
                "舰队快照缺少死锁环集合。",
                Array.Empty<string>()));
        }
        else
        {
            string[] cycleIds = deadlockCycle.ToArray();
            string[] invalidCycleIds = cycleIds
                .Where(id => !IsBoundedIdentifier(id))
                .Select(id => id ?? "<null>")
                .ToArray();
            string[] unknownCycleIds = cycleIds
                .Where(id =>
                    id is { } validId &&
                    IsBoundedIdentifier(validId) &&
                    !knownRobotIds.Contains(validId))
                .Select(id => id!)
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal)
                .ToArray();
            string[] duplicateCycleIds = cycleIds
                .Where(id => id is { } validId && IsBoundedIdentifier(validId))
                .Select(id => id!)
                .GroupBy(id => id, StringComparer.Ordinal)
                .Where(group => group.Count() > 1)
                .Select(group => group.Key)
                .Order(StringComparer.Ordinal)
                .ToArray();
            if (cycleIds.Length == 1 ||
                invalidCycleIds.Length > 0 ||
                unknownCycleIds.Length > 0 ||
                duplicateCycleIds.Length > 0)
            {
                violations.Add(CreateViolation(
                    snapshot,
                    DeadlockCycleCode,
                    "舰队快照的死锁环必须包含至少两台唯一、有效且存在的机器人。",
                    Array.AsReadOnly(
                        invalidCycleIds
                            .Concat(unknownCycleIds)
                            .Concat(duplicateCycleIds)
                            .Distinct(StringComparer.Ordinal)
                            .Order(StringComparer.Ordinal)
                            .ToArray())));
            }
        }

        foreach (IGrouping<string, AgvSnapshot> duplicateId in snapshot.Robots
                     .GroupBy(robot => robot.RobotId, StringComparer.Ordinal)
                     .Where(group => group.Count() > 1)
                     .OrderBy(group => group.Key, StringComparer.Ordinal))
        {
            string[] ids = duplicateId
                .Select(robot => robot.RobotId)
                .Order(StringComparer.Ordinal)
                .ToArray();
            violations.Add(CreateViolation(
                snapshot,
                DuplicateRobotIdCode,
                $"机器人编号 {duplicateId.Key} 在快照中出现 {ids.Length} 次。",
                ids));
        }

        foreach (IGrouping<(int Row, int Column), AgvSnapshot> conflict in snapshot.Robots
                     .Where(robot => robot.HasValidCell)
                     .GroupBy(robot => (robot.Cell.Row, robot.Cell.Column))
                     .Where(group => group.Count() > 1)
                     .OrderBy(group => group.Key.Row)
                     .ThenBy(group => group.Key.Column))
        {
            string[] ids = conflict
                .Select(robot => robot.RobotId)
                .Order(StringComparer.Ordinal)
                .ToArray();
            violations.Add(CreateViolation(
                snapshot,
                SameCellConflictCode,
                $"格 ({conflict.Key.Row}, {conflict.Key.Column}) 同时存在机器人 {string.Join(", ", ids)}。",
                ids));
        }

        // 物理位置与交通预约必须始终一致。只检查“当前格包含在自己持有的格中”：
        // 占用表由 Fleet 单线程维护，监督器只消费快照，不反向读取或修改 Fleet。
        foreach (AgvSnapshot robot in snapshot.Robots
                     .OrderBy(robot => robot.RobotId, StringComparer.Ordinal))
        {
            if (robot.ValidCell is not { } currentCell)
            {
                continue;
            }

            if (robot.ReservedPath?.Contains(currentCell) == true)
            {
                continue;
            }

            string held = robot.ReservedPath is { Count: > 0 } reserved
                ? string.Join(
                    ", ",
                    reserved.Select(cell => $"({cell.Row}, {cell.Column})"))
                : "无";
            violations.Add(CreateViolation(
                snapshot,
                CurrentCellReservationCode,
                $"机器人 {robot.RobotId} 位于格 ({currentCell.Row}, {currentCell.Column})，" +
                $"但未持有该格；当前持有格：{held}。",
                new[] { robot.RobotId }));
        }

        foreach (AgvSnapshot robot in snapshot.Robots
                     .OrderBy(robot => robot.RobotId, StringComparer.Ordinal))
        {
            bool isManualDirect = robot.State == DispatchState.ManualDirect;
            if (isManualDirect != (robot.ManualDirectTarget is not null))
            {
                violations.Add(CreateViolation(
                    snapshot,
                    DispatchExecutionConsistencyCode,
                    $"机器人 {robot.RobotId} 的调度状态 {robot.State} " +
                    $"与人工直连目标存在性不一致。",
                    new[] { robot.RobotId }));
            }

            if (robot.State == DispatchState.Arrived)
            {
                if (!robot.HasValidCell ||
                    robot.ExecutionOutcome?.Kind
                        != PathExecutionOutcomeKind.Arrived)
                {
                    violations.Add(CreateViolation(
                        snapshot,
                        DispatchExecutionConsistencyCode,
                        $"机器人 {robot.RobotId} 处于 Arrived，" +
                        "但缺少有效到达结果或位姿无效。",
                        new[] { robot.RobotId }));
                }
            }
            else if (robot.State is
                     DispatchState.ExecutionFailed or
                     DispatchState.DeadlockRecoveryFailed)
            {
                if (robot.ExecutionOutcome?.Kind
                    != PathExecutionOutcomeKind.Failed)
                {
                    violations.Add(CreateViolation(
                        snapshot,
                        DispatchExecutionConsistencyCode,
                        $"机器人 {robot.RobotId} 处于局部失败态 {robot.State}，" +
                        "但执行结果不是 Failed。",
                        new[] { robot.RobotId }));
                }
            }
            else if (robot.ExecutionOutcome?.Kind
                     == PathExecutionOutcomeKind.Failed)
            {
                violations.Add(CreateViolation(
                    snapshot,
                    DispatchExecutionConsistencyCode,
                    $"机器人 {robot.RobotId} 保留 " +
                    $"{robot.ExecutionOutcome.Kind} 执行结果，" +
                    $"但当前调度状态为 {robot.State}。",
                    new[] { robot.RobotId }));
            }
            else if (robot.ExecutionOutcome?.Kind
                         == PathExecutionOutcomeKind.Arrived &&
                     robot.State != DispatchState.Idle)
            {
                violations.Add(CreateViolation(
                    snapshot,
                    DispatchExecutionConsistencyCode,
                    $"机器人 {robot.RobotId} 保留 Arrived 执行结果，" +
                    $"但当前调度状态为 {robot.State}；" +
                    "自动到达应为 Arrived，人工直连完成后可回 Idle。",
                    new[] { robot.RobotId }));
            }
            else if ((robot.ExecutionOutcome?.Kind is
                          PathExecutionOutcomeKind.Cancelled
                          or PathExecutionOutcomeKind.Rejected) &&
                     robot.State != DispatchState.Idle)
            {
                violations.Add(CreateViolation(
                    snapshot,
                    DispatchExecutionConsistencyCode,
                    $"机器人 {robot.RobotId} 保留 " +
                    $"{robot.ExecutionOutcome.Kind} 执行结果，" +
                    $"但当前调度状态为 {robot.State}，期望 Idle。",
                    new[] { robot.RobotId }));
            }

            if (robot.ExecutionOutcome?.Cell is { } outcomeCell &&
                robot.ValidCell is { } currentCell &&
                outcomeCell != currentCell)
            {
                violations.Add(CreateViolation(
                    snapshot,
                    DispatchExecutionConsistencyCode,
                    $"机器人 {robot.RobotId} 的执行结果格 " +
                    $"({outcomeCell.Row}, {outcomeCell.Column}) 与当前格 " +
                    $"({currentCell.Row}, {currentCell.Column}) 不一致。",
                    new[] { robot.RobotId }));
            }
        }

        foreach (AgvSnapshot robot in snapshot.Robots
                     .OrderBy(robot => robot.RobotId, StringComparer.Ordinal))
        {
            bool blockedCellInvalid = robot.BlockedCell is { } blocked &&
                (blocked.Row < 0 || blocked.Column < 0);
            bool blockedPairInvalid =
                (robot.BlockedCell is null) !=
                (robot.BlockedSinceTick < 0);
            if (robot.WaitingSinceTick < -1 ||
                robot.BlockedSinceTick < -1 ||
                robot.WaitingSinceTick > snapshot.TickCount ||
                robot.BlockedSinceTick > snapshot.TickCount ||
                blockedCellInvalid ||
                blockedPairInvalid ||
                robot.State == DispatchState.Arrived &&
                (robot.WaitingForRobotId is not null ||
                 robot.WaitingSinceTick >= 0 ||
                 robot.BlockedCell is not null ||
                 robot.BlockedSinceTick >= 0) ||
                robot.WaitingSinceTick >= 0 &&
                (robot.BlockedCell is null ||
                 robot.BlockedSinceTick < robot.WaitingSinceTick))
            {
                violations.Add(CreateViolation(
                    snapshot,
                    WaitingMetadataCode,
                    $"机器人 {robot.RobotId} 处于 {robot.State}，等待归因 " +
                    $"{robot.WaitingForRobotId ?? "无"}、等待起点 " +
                    $"{robot.WaitingSinceTick}、阻塞格 " +
                    $"{(robot.BlockedCell is { } blockedMetadata ? $"({blockedMetadata.Row},{blockedMetadata.Column})" : "无")}、" +
                    $"阻塞起点 {robot.BlockedSinceTick}，配对关系非法。",
                    new[] { robot.RobotId }));
            }
        }

        foreach (AgvSnapshot robot in snapshot.Robots
                     .Where(robot => robot.WaitingForRobotId is not null)
                     .OrderBy(robot => robot.RobotId, StringComparer.Ordinal))
        {
            string blockingRobotId = robot.WaitingForRobotId!;
            if (string.IsNullOrWhiteSpace(blockingRobotId) ||
                blockingRobotId.Length > 128 ||
                blockingRobotId.Any(char.IsControl) ||
                !string.Equals(
                    blockingRobotId,
                    blockingRobotId.Trim(),
                    StringComparison.Ordinal))
            {
                violations.Add(CreateViolation(
                    snapshot,
                    WaitingMetadataCode,
                    $"机器人 {robot.RobotId} 的等待归因机器人编号必须非空白、" +
                    "最多 128 字符且不含控制字符。",
                    new[] { robot.RobotId }));
            }
            else if (string.Equals(
                    robot.RobotId,
                    blockingRobotId,
                    StringComparison.Ordinal))
            {
                violations.Add(CreateViolation(
                    snapshot,
                    WaitingRobotReferenceCode,
                    $"机器人 {robot.RobotId} 的等待归因指向自身。",
                    new[] { robot.RobotId }));
            }
            else if (!knownRobotIds.Contains(blockingRobotId))
            {
                violations.Add(CreateViolation(
                    snapshot,
                    WaitingRobotReferenceCode,
                    $"机器人 {robot.RobotId} 等待不存在的机器人 " +
                    $"{blockingRobotId}。",
                    new[] { robot.RobotId, blockingRobotId }));
            }
        }

        foreach (AgvSnapshot robot in snapshot.Robots
                     .Where(robot => robot.ExecutionOutcome is not null)
                     .OrderBy(robot => robot.RobotId, StringComparer.Ordinal))
        {
            PathExecutionOutcome outcome = robot.ExecutionOutcome!;
            if (!Enum.IsDefined(typeof(PathExecutionOutcomeKind), outcome.Kind))
            {
                violations.Add(CreateViolation(
                    snapshot,
                    ExecutionOutcomeMetadataCode,
                    $"机器人 {robot.RobotId} 的执行结果分类未定义。",
                    new[] { robot.RobotId }));
            }

            if (outcome.Sequence <= 0)
            {
                violations.Add(CreateViolation(
                    snapshot,
                    ExecutionOutcomeMetadataCode,
                    $"机器人 {robot.RobotId} 的执行结果序号必须为正。",
                    new[] { robot.RobotId }));
            }

            bool requiresCode =
                outcome.Kind is
                    PathExecutionOutcomeKind.Rejected
                    or PathExecutionOutcomeKind.Failed;
            bool requiresReason =
                outcome.Kind is
                    PathExecutionOutcomeKind.Cancelled
                    or PathExecutionOutcomeKind.Rejected
                    or PathExecutionOutcomeKind.Failed;
            bool forbidsCode =
                outcome.Kind is
                    PathExecutionOutcomeKind.Arrived
                    or PathExecutionOutcomeKind.Cancelled;
            bool forbidsReason =
                outcome.Kind == PathExecutionOutcomeKind.Arrived;
            if (requiresCode &&
                (string.IsNullOrWhiteSpace(outcome.Code) ||
                 outcome.Code.Length > 128 ||
                 outcome.Code.Any(char.IsControl) ||
                 !string.Equals(
                     outcome.Code,
                     outcome.Code.Trim(),
                     StringComparison.Ordinal)))
            {
                violations.Add(CreateViolation(
                    snapshot,
                    ExecutionOutcomeMetadataCode,
                    $"机器人 {robot.RobotId} 的拒绝或失败结果码必须非空、规范化、最多 128 字符且不含控制字符。",
                    new[] { robot.RobotId }));
            }

            if (requiresReason &&
                (string.IsNullOrWhiteSpace(outcome.Reason) ||
                 outcome.Reason.Length > 4_096 ||
                 outcome.Reason.Any(char.IsControl)))
            {
                violations.Add(CreateViolation(
                    snapshot,
                    ExecutionOutcomeMetadataCode,
                    $"机器人 {robot.RobotId} 的取消、拒绝或失败结果缺少有效原因。",
                    new[] { robot.RobotId }));
            }

            if (forbidsCode && outcome.Code is not null)
            {
                violations.Add(CreateViolation(
                    snapshot,
                    ExecutionOutcomeMetadataCode,
                    $"机器人 {robot.RobotId} 的 {outcome.Kind} 执行结果不得携带稳定码。",
                    new[] { robot.RobotId }));
            }

            if (forbidsReason && outcome.Reason is not null)
            {
                violations.Add(CreateViolation(
                    snapshot,
                    ExecutionOutcomeMetadataCode,
                    $"机器人 {robot.RobotId} 的到达执行结果不得携带原因。",
                    new[] { robot.RobotId }));
            }

            if (outcome.Cell is null &&
                (outcome.Kind == PathExecutionOutcomeKind.Arrived ||
                 robot.HasValidCell))
            {
                violations.Add(CreateViolation(
                    snapshot,
                    ExecutionOutcomeMetadataCode,
                    $"机器人 {robot.RobotId} 的执行结果缺少格；" +
                    "到达结果和有效位姿下的取消、失败、拒绝都必须记录发生位置。",
                    new[] { robot.RobotId }));
            }

            if (outcome.Cell is { } outcomeCell
                && (outcomeCell.Row < 0 || outcomeCell.Column < 0))
            {
                violations.Add(CreateViolation(
                    snapshot,
                    ExecutionOutcomeMetadataCode,
                    $"机器人 {robot.RobotId} 的执行结果包含负格坐标。",
                    new[] { robot.RobotId }));
            }

            if (!robot.HasValidCell && outcome.Cell is not null)
            {
                violations.Add(CreateViolation(
                    snapshot,
                    ExecutionOutcomeMetadataCode,
                    $"机器人 {robot.RobotId} 的位姿无效，" +
                    "但执行结果携带了格坐标。",
                    new[] { robot.RobotId }));
            }
        }

        foreach (AgvSnapshot robot in snapshot.Robots
                     .OrderBy(robot => robot.RobotId, StringComparer.Ordinal))
        {
            if (!double.IsFinite(robot.Pose.XMeters)
                || !double.IsFinite(robot.Pose.YMeters)
                || !double.IsFinite(robot.Pose.ThetaRadians)
                || !double.IsFinite(robot.SpeedMps)
                || robot.SpeedMps < 0.0
                || robot.SpeedMps > 1e-9 &&
                    robot.State is not (
                        DispatchState.Executing or
                        DispatchState.ManualDirect or
                        DispatchState.Recovering)
                || robot.RecoveryAttempts < 0
                || robot.ExecutionRetryCount < 0
                || robot.ExecutionRetryExhausted
                    && robot.State != DispatchState.ExecutionFailed
                || !Enum.IsDefined(typeof(DispatchState), robot.State)
                || robot.HasValidCell
                    && (robot.Cell.Row < 0 || robot.Cell.Column < 0)
                || !robot.HasValidCell && robot.Cell != default
                || !robot.HasValidCell
                    && robot.State is not (
                        DispatchState.ExecutionFailed or
                        DispatchState.DeadlockRecoveryFailed)
                || robot.GoalCell is { } goal
                    && (goal.Row < 0 || goal.Column < 0)
                || robot.DeadlockRetreatTarget is { } retreatTarget
                    && (retreatTarget.Row < 0 || retreatTarget.Column < 0)
                || robot.DeadlockRetreatStep is { } retreatStep
                    && (retreatStep.Row < 0 || retreatStep.Column < 0)
                || robot.DeadlockRetreatTarget is not null
                    && robot.State != DispatchState.Recovering
                || robot.DeadlockRetreatTarget is null
                    && (robot.DeadlockRetreatStep is not null ||
                        robot.DeadlockRetreatRequiresReplan ||
                        robot.DeadlockVictimReason is not null)
                || robot.DeadlockVictimReason is { } victimReason
                    && (string.IsNullOrWhiteSpace(victimReason) ||
                        victimReason.Length > 512 ||
                        victimReason.Any(char.IsControl) ||
                        !string.Equals(
                            victimReason,
                            victimReason.Trim(),
                            StringComparison.Ordinal))
                || robot.RemainingPath is null
                || robot.RemainingPath?.Any(IsNegativeCell) == true
                || robot.ReservedPath?.Any(IsNegativeCell) == true
                || robot.ManualDirectTarget is { } target
                    && (!double.IsFinite(target.XMeters)
                        || !double.IsFinite(target.YMeters)))
            {
                violations.Add(CreateViolation(
                    snapshot,
                    RobotNumericStateCode,
                    $"机器人 {robot.RobotId} 包含非法数值状态。",
                    new[] { robot.RobotId }));
            }
        }

        var ownersByReservedCell =
            new Dictionary<GridPosition, HashSet<string>>();
        foreach (AgvSnapshot robot in snapshot.Robots
                     .OrderBy(robot => robot.RobotId, StringComparer.Ordinal))
        {
            foreach (GridPosition cell in
                     (robot.ReservedPath ?? Array.Empty<GridPosition>())
                     .Distinct())
            {
                if (!ownersByReservedCell.TryGetValue(
                        cell,
                        out HashSet<string>? owners))
                {
                    owners = new HashSet<string>(StringComparer.Ordinal);
                    ownersByReservedCell.Add(cell, owners);
                }

                owners.Add(robot.RobotId);
            }
        }

        foreach ((GridPosition cell, HashSet<string> owners) in
                 ownersByReservedCell
                     .Where(pair => pair.Value.Count > 1)
                     .OrderBy(pair => pair.Key.Row)
                     .ThenBy(pair => pair.Key.Column))
        {
            string[] ids = owners
                .Order(StringComparer.Ordinal)
                .ToArray();
            violations.Add(CreateViolation(
                snapshot,
                ReservedCellOwnershipCode,
                $"格 ({cell.Row}, {cell.Column}) 被多个机器人同时预约：" +
                $"{string.Join(", ", ids)}。",
                ids));
        }

        CheckTaskBindings(snapshot, taskBindings, violations);
        CheckTaskEvents(snapshot, taskBindings, taskEvents, violations);
        return Array.AsReadOnly(violations.ToArray());
    }

    private static void CheckTaskEvents(
        FleetSnapshot snapshot,
        IReadOnlyList<SimulationTaskBindingSnapshot>? taskBindings,
        IReadOnlyList<SimulationTaskEventSnapshot>? taskEvents,
        List<InvariantViolation> violations)
    {
        if (taskEvents is null)
        {
            return;
        }

        if (taskEvents.Any(taskEvent => taskEvent is null))
        {
            violations.Add(CreateViolation(
                snapshot,
                TaskEventMetadataCode,
                "TASK 事件投影包含 null 元素。",
                Array.Empty<string>()));
        }

        SimulationTaskEventSnapshot[] validEvents = taskEvents
            .OfType<SimulationTaskEventSnapshot>()
            .ToArray();
        foreach (SimulationTaskEventSnapshot taskEvent in validEvents)
        {
            bool knownState = taskEvent.ToState is { } state &&
                KnownTaskStates.Contains(state);
            bool terminalFlagMatches =
                taskEvent.ToState is { } terminalState &&
                taskEvent.IsTerminalState ==
                    TerminalTaskStates.Contains(terminalState);
            bool dropFactValid = taskEvent.DropCompletedSeconds is not { } dropped
                || double.IsFinite(dropped)
                    && dropped >= 0.0
                    && dropped <= taskEvent.SimulatedSeconds + 1e-9;
            if (!IsBoundedIdentifier(taskEvent.TaskId)
                || taskEvent.Sequence <= 0
                || taskEvent.TickCount < 0
                || !double.IsFinite(taskEvent.SimulatedSeconds)
                || taskEvent.SimulatedSeconds < 0.0
                || !knownState
                || !terminalFlagMatches
                || !dropFactValid)
            {
                violations.Add(CreateViolation(
                    snapshot,
                    TaskEventMetadataCode,
                    $"TASK 事件 {taskEvent.TaskId ?? "<null>"}#{taskEvent.Sequence} " +
                    "包含无效 ID、序号、时间、状态或终态标记。",
                    Array.Empty<string>()));
            }
        }

        SimulationTaskEventSnapshot[] usableEvents = validEvents
            .Where(taskEvent =>
                IsBoundedIdentifier(taskEvent.TaskId)
                && taskEvent.Sequence > 0
                && taskEvent.TickCount >= 0
                && double.IsFinite(taskEvent.SimulatedSeconds)
                && taskEvent.SimulatedSeconds >= 0.0
                && taskEvent.ToState is { } state
                && KnownTaskStates.Contains(state)
                && taskEvent.IsTerminalState
                    == TerminalTaskStates.Contains(state)
                && (taskEvent.DropCompletedSeconds is not { } dropTime
                    || double.IsFinite(dropTime)
                        && dropTime >= 0.0
                        && dropTime <= taskEvent.SimulatedSeconds + 1e-9))
            .ToArray();

        foreach (IGrouping<long, SimulationTaskEventSnapshot> duplicateSequence
                 in usableEvents
                     .GroupBy(taskEvent => taskEvent.Sequence)
                     .Where(group => group.Count() > 1)
                     .OrderBy(group => group.Key))
        {
            string[] taskIds = duplicateSequence
                .Select(taskEvent => taskEvent.TaskId)
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal)
                .ToArray();
            violations.Add(CreateViolation(
                snapshot,
                TaskEventMetadataCode,
                $"TASK 全局事件序号 {duplicateSequence.Key} 重复出现，" +
                $"任务：{string.Join(", ", taskIds)}。",
                Array.Empty<string>()));
        }

        SimulationTaskEventSnapshot[] sequenceOrderedEvents = usableEvents
            .OrderBy(taskEvent => taskEvent.Sequence)
            .ToArray();
        for (int index = 1; index < sequenceOrderedEvents.Length; index++)
        {
            SimulationTaskEventSnapshot previous =
                sequenceOrderedEvents[index - 1];
            SimulationTaskEventSnapshot current =
                sequenceOrderedEvents[index];
            if (current.TickCount < previous.TickCount ||
                current.SimulatedSeconds + 1e-9 <
                    previous.SimulatedSeconds)
            {
                violations.Add(CreateViolation(
                    snapshot,
                    TaskEventTimeCode,
                    $"TASK 全局事件 #{previous.Sequence}→#{current.Sequence} " +
                    "按序号排序后出现 tick 或仿真时间回退。",
                    Array.Empty<string>()));
            }

            if (previous.Sequence == long.MaxValue ||
                current.Sequence != previous.Sequence + 1)
            {
                violations.Add(CreateViolation(
                    snapshot,
                    TaskEventMetadataCode,
                    $"TASK 保留事件窗口在 #{previous.Sequence}→" +
                    $"#{current.Sequence} 之间存在缺号。",
                    Array.Empty<string>()));
            }
        }

        Dictionary<string, SimulationTaskBindingSnapshot> tasksById =
            taskBindings is null
                ? new Dictionary<string, SimulationTaskBindingSnapshot>(
                    StringComparer.Ordinal)
                : taskBindings
                    .OfType<SimulationTaskBindingSnapshot>()
                    .Where(task =>
                        IsBoundedIdentifier(task.TaskId)
                        && KnownTaskStates.Contains(task.State)
                        && task.IsTerminal
                            == TerminalTaskStates.Contains(task.State))
                    .GroupBy(task => task.TaskId, StringComparer.Ordinal)
                    .ToDictionary(
                        group => group.Key,
                        group => group.First(),
                        StringComparer.Ordinal);
        foreach (IGrouping<string, SimulationTaskEventSnapshot> taskGroup in
                 usableEvents
                     .GroupBy(taskEvent => taskEvent.TaskId, StringComparer.Ordinal)
                     .OrderBy(group => group.Key, StringComparer.Ordinal))
        {
            SimulationTaskEventSnapshot[] ordered = taskGroup
                .OrderBy(taskEvent => taskEvent.Sequence)
                .ToArray();
            if (ordered.Any(taskEvent =>
                    taskEvent.TickCount > snapshot.TickCount ||
                    taskEvent.SimulatedSeconds > snapshot.SimulatedSeconds + 1e-9))
            {
                violations.Add(CreateViolation(
                    snapshot,
                    TaskEventTimeCode,
                    $"任务 {taskGroup.Key} 的事件时间晚于当前快照。",
                    Array.Empty<string>()));
            }

            int terminalIndex = Array.FindIndex(
                ordered,
                taskEvent => taskEvent.IsTerminalState);
            if (terminalIndex >= 0 && terminalIndex < ordered.Length - 1)
            {
                violations.Add(CreateViolation(
                    snapshot,
                    TaskEventTerminalTailCode,
                    $"任务 {taskGroup.Key} 进入终态后仍有 " +
                    $"{ordered.Length - terminalIndex - 1} 条后续事件。",
                    Array.Empty<string>()));
            }

            if (!tasksById.TryGetValue(
                    taskGroup.Key,
                    out SimulationTaskBindingSnapshot? task) ||
                task is null)
            {
                continue;
            }

            string? lastState = ordered[^1].ToState;
            if (lastState is not null &&
                !string.Equals(lastState, task.State, StringComparison.Ordinal))
            {
                violations.Add(CreateViolation(
                    snapshot,
                    TaskEventStateCode,
                    $"任务 {taskGroup.Key} 当前状态 {task.State} " +
                    $"与最后事件状态 {lastState} 不一致。",
                    Array.Empty<string>()));
            }
        }
    }

    private static void CheckTaskBindings(
        FleetSnapshot snapshot,
        IReadOnlyList<SimulationTaskBindingSnapshot>? taskBindings,
        List<InvariantViolation> violations)
    {
        if (taskBindings is null)
        {
            return;
        }

        if (taskBindings.Any(task => task is null))
        {
            violations.Add(CreateViolation(
                snapshot,
                TaskIdentityCode,
                "TASK 绑定投影包含 null 元素。",
                Array.Empty<string>()));
        }

        SimulationTaskBindingSnapshot[] validBindings = taskBindings
            .OfType<SimulationTaskBindingSnapshot>()
            .ToArray();
        foreach (SimulationTaskBindingSnapshot task in validBindings)
        {
            if (!IsBoundedIdentifier(task.TaskId)
                || task.AssignedRobotId is { } robotId &&
                    !IsBoundedIdentifier(robotId)
                || !KnownTaskStates.Contains(task.State)
                || task.IsTerminal != TerminalTaskStates.Contains(task.State))
            {
                violations.Add(CreateViolation(
                    snapshot,
                    TaskIdentityCode,
                    $"TASK 绑定 {task.TaskId ?? "<null>"} 缺少有效 ID、状态或终态标记。",
                    task.AssignedRobotId is null
                        ? Array.Empty<string>()
                        : new[] { task.AssignedRobotId }));
            }
        }

        foreach (IGrouping<string, SimulationTaskBindingSnapshot> duplicateTask
                 in validBindings
                     .Where(task => IsBoundedIdentifier(task.TaskId))
                     .GroupBy(task => task.TaskId, StringComparer.Ordinal)
                     .Where(group => group.Count() > 1)
                     .OrderBy(group => group.Key, StringComparer.Ordinal))
        {
            violations.Add(CreateViolation(
                snapshot,
                TaskIdentityCode,
                $"TASK 绑定中出现重复任务 ID {duplicateTask.Key}。",
                Array.Empty<string>()));
        }

        SimulationTaskBindingSnapshot[] usableBindings = validBindings
            .Where(task =>
                IsBoundedIdentifier(task.TaskId)
                && (task.AssignedRobotId is not { } robotId ||
                    IsBoundedIdentifier(robotId))
                && KnownTaskStates.Contains(task.State)
                && task.IsTerminal == TerminalTaskStates.Contains(task.State))
            .GroupBy(task => task.TaskId, StringComparer.Ordinal)
            .Select(group => group.First())
            .ToArray();
        var robotIds = snapshot.Robots
            .Select(robot => robot.RobotId)
            .ToHashSet(StringComparer.Ordinal);
        var tasksByRobot = new Dictionary<string, List<string>>(
            StringComparer.Ordinal);
        foreach (SimulationTaskBindingSnapshot task in usableBindings
                     .Where(task => !task.IsTerminal)
                     .OrderBy(task => task.TaskId, StringComparer.Ordinal))
        {
            bool mustBeUnbound = task.State is
                "Created" or
                "AwaitingReassignment";
            bool mustBeBound = task.State is
                "Assigned" or
                "ToPickup" or
                "Picking" or
                "ToDrop" or
                "Dropping" or
                "Returning";
            if ((mustBeUnbound && task.AssignedRobotId is not null) ||
                (mustBeBound && string.IsNullOrWhiteSpace(task.AssignedRobotId)))
            {
                violations.Add(CreateViolation(
                    snapshot,
                    TaskStageBindingCode,
                    $"任务 {task.TaskId} 状态 {task.State} " +
                    $"与机器人绑定 {task.AssignedRobotId ?? "<null>"} 不一致。",
                    task.AssignedRobotId is null
                        ? Array.Empty<string>()
                        : new[] { task.AssignedRobotId }));
            }

            if (string.IsNullOrWhiteSpace(task.AssignedRobotId))
            {
                continue;
            }

            if (!robotIds.Contains(task.AssignedRobotId))
            {
                violations.Add(CreateViolation(
                    snapshot,
                    TaskRobotExistsCode,
                    $"活动任务 {task.TaskId} 绑定不存在的机器人 {task.AssignedRobotId}。",
                    new[] { task.AssignedRobotId }));
                continue;
            }

            if (!tasksByRobot.TryGetValue(
                    task.AssignedRobotId,
                    out List<string>? taskIds))
            {
                taskIds = new List<string>();
                tasksByRobot.Add(task.AssignedRobotId, taskIds);
            }

            taskIds.Add(task.TaskId);
        }

        foreach ((string robotId, List<string> taskIds) in
                 tasksByRobot
                     .Where(pair => pair.Value.Count > 1)
                     .OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            violations.Add(CreateViolation(
                snapshot,
                TaskRobotUniqueCode,
                $"机器人 {robotId} 同时绑定多个活动任务：{string.Join(", ", taskIds)}。",
                new[] { robotId }));
        }
    }

    private static bool IsNegativeCell(GridPosition cell) =>
        cell.Row < 0 || cell.Column < 0;

    private static bool IsBoundedIdentifier(string? value) =>
        !string.IsNullOrWhiteSpace(value) &&
        value.Length <= 128 &&
        value.All(character => !char.IsControl(character)) &&
        string.Equals(
            value,
            value.Trim(),
            StringComparison.Ordinal);

    private static InvariantViolation CreateViolation(
        FleetSnapshot snapshot,
        string code,
        string message,
        IReadOnlyList<string> robotIds) =>
        new(
            code,
            message,
            snapshot.TickCount,
            snapshot.SimulatedSeconds,
            Array.AsReadOnly(robotIds.ToArray()));
}
