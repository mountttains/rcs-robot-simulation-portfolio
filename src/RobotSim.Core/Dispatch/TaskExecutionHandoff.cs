using System.Collections.Frozen;
using RobotSim.Core.Map;
using RobotSim.Core.Simulation;
using RobotSim.Core.Tasks;

namespace RobotSim.Core.Dispatch;

/// <summary>TASK 向执行层提交的阶段目标。</summary>
public enum TaskExecutionPhase
{
    ToPickup = 0,
    ToDrop = 1,
    Return = 2,
    Park = 3,
}

/// <summary>执行 handoff 时的完整路径准备策略。</summary>
public enum TaskPathPreparationMode
{
    None,
    AllRobots,
    AllRobotsPointValidated,
    AllRobotsPointSafe,
    LeadingRobotOnly,
}

/// <summary>确认路径安装时的交通版本准入方式。</summary>
public enum ConfirmedPathAdmissionMode
{
    /// <summary>交通版本必须与准备时完全一致。</summary>
    StrictRevision = 0,

    /// <summary>允许版本推进，但安装前要求整条路径逐格无他人持有。</summary>
    RebindIfClear = 1,

    /// <summary>允许版本推进，但安装前要求路径起点后的指定格数无他人持有。</summary>
    RebindIfPrefixClear = 2,
}

/// <summary>
/// TASK 到 EXEC 的不可变目标移交。
/// </summary>
/// <remarks>
/// TASK 进行业务阶段和目标移交；默认执行适配器可在同一 handoff 中准备完整路径，
/// 并由 EXEC 在后续拍内提交阶段按交通版本决定采用或回退重规划。
/// TASK 可携带已确认的不可变路径，但不持有活动路径或路径游标。
/// </remarks>
public sealed record TaskExecutionHandoff(
    string TaskId,
    string RobotId,
    GridPosition GoalCell,
    TaskExecutionPhase Phase,
    PreparedPathPlan? ConfirmedPath = null,
    IReadOnlyDictionary<GridPosition, int>? CellPenalties = null)
{
    public IReadOnlyDictionary<GridPosition, int> CellPenalties { get; } =
        CellPenalties is null
            ? FrozenDictionary<GridPosition, int>.Empty
            : CellPenalties.ToFrozenDictionary();
}

/// <summary>执行层对一次目标 handoff 的显式受理结果。</summary>
public readonly record struct TaskExecutionHandoffResult(
    bool IsAccepted,
    string Code,
    string? Detail,
    bool PathPrepared = false,
    long PlanningRevision = 0)
{
    public static TaskExecutionHandoffResult Accepted { get; } =
        new(true, "ACCEPTED", null);

    public static TaskExecutionHandoffResult Rejected(string code, string? detail = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        if (!TaskEventTrace.IsValidCode(code) ||
            !string.Equals(
                code,
                code.Trim(),
                StringComparison.Ordinal) ||
            string.IsNullOrWhiteSpace(detail) ||
            !TaskEventTrace.IsValidDetail(detail))
        {
            throw new ArgumentException(
                "拒绝结果必须包含规范化稳定码和有界可读详情。",
                nameof(code));
        }

        return new(false, code, detail);
    }

    public static TaskExecutionHandoffResult AcceptedWithPath(
        long planningRevision)
    {
        if (planningRevision < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(planningRevision),
                planningRevision,
                "带路径 handoff 的交通版本不得为负。");
        }

        return new(true, "ACCEPTED", null, true, planningRevision);
    }
}

/// <summary>TASK 向执行层提交目标的端口。</summary>
public interface ITaskExecutionCommandPort
{
    TaskExecutionHandoffResult Handoff(TaskExecutionHandoff handoff);
}

/// <summary>释放 TASK 已改派任务在旧机器人上的执行目标。</summary>
public interface ITaskExecutionGoalReleasePort
{
    TaskExecutionHandoffResult ReleaseGoal(string taskId, string robotId);
}

/// <summary>任务已终结后，向执行层提交不携带业务任务关系的停车目标。</summary>
public interface ITaskExecutionParkingPort
{
    TaskExecutionHandoffResult ParkRobot(
        string robotId,
        GridPosition goalCell,
        string code);
}

/// <summary>支持在一拍内收集并提交多次目标 handoff 的执行端口。</summary>
public interface ITaskExecutionBatchCommandPort
    : ITaskExecutionCommandPort,
      ITaskExecutionBatchInspectionPort
{
    /// <summary>开始收集本拍 handoff；不得嵌套。</summary>
    void BeginBatch();

    /// <summary>提交本拍收集的全部 handoff，并丢弃空批次。</summary>
    void CommitBatch();

    /// <summary>丢弃尚未提交的批次；不得撤销已经生效的目标。</summary>
    void AbortBatch();
}

/// <summary>只读展开尚未提交的批量 handoff，供 TASK 在提交前核对业务绑定。</summary>
public interface ITaskExecutionBatchInspectionPort
{
    IReadOnlyList<TaskExecutionHandoff> GetPendingHandoffs();
}

/// <summary>在目标 handoff 前准备一条候选完整路径，不改变目标、活动路径或预约。</summary>
public interface ITaskExecutionPathPreparationPort
{
    /// <summary>
    /// 尝试为机器人到目标格准备路径。返回 null 表示当前不应准备或规划失败，
    /// 调用方仍须通过目标-only handoff 保持原执行时序。
    /// </summary>
    PreparedPathPlan? TryPrepare(
        string robotId,
        GridPosition goal,
        IReadOnlyDictionary<GridPosition, int>? cellPenalties = null);
}

/// <summary>
/// 把 TASK 的目标 handoff 转换为携带确认路径的 handoff。
/// </summary>
/// <remarks>
/// 内层端口应只设置目标，不自行准备路径；这样路径准备与失配回退保持单一入口。
/// 若路径源返回 null，本适配器原样转发目标 handoff。
/// </remarks>
public sealed class ConfirmedPathTaskExecutionPort(
    ITaskExecutionCommandPort inner,
    ITaskExecutionPathPreparationPort pathPreparation)
    : ITaskExecutionCommandPort,
      ITaskExecutionGoalReleasePort,
      ITaskExecutionParkingPort
{
    private readonly ITaskExecutionCommandPort _inner =
        inner ?? throw new ArgumentNullException(nameof(inner));
    private readonly ITaskExecutionPathPreparationPort _pathPreparation =
        pathPreparation ?? throw new ArgumentNullException(nameof(pathPreparation));

    public TaskExecutionHandoffResult Handoff(TaskExecutionHandoff handoff)
    {
        ArgumentNullException.ThrowIfNull(handoff);
        if (TaskExecutionHandoffValidation.RejectMalformed(handoff)
            is { } malformed)
        {
            return malformed;
        }

        if (handoff.ConfirmedPath is not null)
        {
            return _inner.Handoff(handoff);
        }

        PreparedPathPlan? confirmedPath = _pathPreparation.TryPrepare(
            handoff.RobotId,
            handoff.GoalCell,
            handoff.CellPenalties);
        return _inner.Handoff(confirmedPath is null
            ? handoff
            : handoff with { ConfirmedPath = confirmedPath });
    }

    public TaskExecutionHandoffResult ReleaseGoal(
        string taskId,
        string robotId)
    {
        return _inner is ITaskExecutionGoalReleasePort releasePort
            ? releasePort.ReleaseGoal(taskId, robotId)
            : TaskExecutionHandoffResult.Rejected(
                "TASK_REASSIGN_RELEASE_UNSUPPORTED",
                "当前执行端口不支持释放旧机器人目标。");
    }

    public TaskExecutionHandoffResult ParkRobot(
        string robotId,
        GridPosition goalCell,
        string code) =>
        _inner is ITaskExecutionParkingPort parkingPort
            ? parkingPort.ParkRobot(robotId, goalCell, code)
            : TaskExecutionHandoffResult.Rejected(
                "TASK_IDLE_EVACUATION_UNSUPPORTED",
                "当前执行端口不支持空闲车离场。");
}

internal static class TaskExecutionHandoffValidation
{
    private const int MaxIdentifierCharacters = 128;

    public static TaskExecutionHandoffResult? RejectMalformed(
        TaskExecutionHandoff handoff)
    {
        if (!IsValidIdentifier(handoff.TaskId)
            || !IsValidIdentifier(handoff.RobotId)
            || !Enum.IsDefined(handoff.Phase)
            || handoff.CellPenalties.Any(pair =>
                pair.Key.Row < 0
                || pair.Key.Column < 0
                || pair.Value < 0))
        {
            return TaskExecutionHandoffResult.Rejected(
                "INVALID_HANDOFF",
                "handoff 缺少有效任务号、机器人号、目标格、阶段或路径代价。");
        }

        return null;
    }

    private static bool IsValidIdentifier(string? value) =>
        !string.IsNullOrWhiteSpace(value) &&
        value.Length <= MaxIdentifierCharacters &&
        value.All(character => !char.IsControl(character)) &&
        string.Equals(
            value,
            value.Trim(),
            StringComparison.Ordinal);

    public static TaskPathPreparationMode ValidatePreparationMode(
        TaskPathPreparationMode mode)
    {
        if (!Enum.IsDefined(mode))
        {
            throw new ArgumentOutOfRangeException(
                nameof(mode),
                mode,
                "未定义的完整路径准备模式。");
        }

        return mode;
    }
}

/// <summary>
/// 先收集一拍内的目标 handoff，再应用整批目标并在同一交通版本下准备全部路径。
/// </summary>
/// <remarks>
/// 该端口用于验证全机器人确认路径。批次外的 handoff 仍走同步目标-only 路径，
/// 不改变取消、故障处置等拍外命令的即时语义。
/// </remarks>
public sealed class BatchedConfirmedPathTaskExecutionPort(
    FleetSimulation fleet,
    BatchPathPreparationScope preparationScope =
        BatchPathPreparationScope.AllRobots)
    : ITaskExecutionBatchCommandPort,
      ITaskExecutionGoalReleasePort
{
    private readonly FleetSimulation _fleet =
        fleet ?? throw new ArgumentNullException(nameof(fleet));
    private readonly BatchPathPreparationScope _preparationScope =
        Enum.IsDefined(preparationScope)
            ? preparationScope
            : throw new ArgumentOutOfRangeException(
                nameof(preparationScope),
                preparationScope,
                "批量路径准备范围未定义。");
    private readonly FleetTaskExecutionPort _immediate =
        new(fleet, TaskPathPreparationMode.None);
    private readonly List<PendingBatchHandoff> _pending = new();
    private readonly HashSet<string> _pendingRobotIds =
        new(StringComparer.Ordinal);
    private bool _collecting;

    private sealed record PendingBatchHandoff(
        TaskExecutionHandoff Handoff,
        BatchHandoffRobotContext Context);

    public void BeginBatch()
    {
        if (_collecting)
        {
            throw new InvalidOperationException("handoff 批次已经开始。");
        }

        if (_pending.Count > 0 || _pendingRobotIds.Count > 0)
        {
            throw new InvalidOperationException(
                "上一批 handoff 尚未提交或 Abort，不能开始新批次。");
        }

        _fleet.EnsureBatchPathGoalsCanBeApplied();
        _collecting = true;
    }

    public TaskExecutionHandoffResult Handoff(TaskExecutionHandoff handoff)
    {
        ArgumentNullException.ThrowIfNull(handoff);
        if (TaskExecutionHandoffValidation.RejectMalformed(handoff)
            is { } malformed)
        {
            return malformed;
        }

        if (!_collecting)
        {
            return _immediate.Handoff(handoff);
        }

        if (handoff.ConfirmedPath is not null)
        {
            return TaskExecutionHandoffResult.Rejected(
                "BATCH_CONFIRMED_PATH_UNSUPPORTED",
                "批量准备端口不接受已由调用方准备的确认路径。");
        }

        if (!_fleet.TryGetTrackedPose(handoff.RobotId, out _))
        {
            return TaskExecutionHandoffResult.Rejected(
                "ROBOT_NOT_FOUND",
                $"执行层找不到机器人 {handoff.RobotId}。");
        }

        if (!_fleet.TryValidateHandoffGoal(
                handoff.RobotId,
                handoff.GoalCell,
                out string? rejection))
        {
            return TaskExecutionHandoffResult.Rejected(
                "INVALID_HANDOFF_GOAL",
                rejection);
        }

        if (!_fleet.TryCaptureBatchHandoffContext(
                handoff.RobotId,
                out BatchHandoffRobotContext handoffContext))
        {
            return TaskExecutionHandoffResult.Rejected(
                "ROBOT_CONTEXT_UNAVAILABLE",
                $"无法读取机器人 {handoff.RobotId} 的批量 handoff 上下文。");
        }

        if (!_pendingRobotIds.Add(handoff.RobotId))
        {
            return TaskExecutionHandoffResult.Rejected(
                "DUPLICATE_ROBOT_HANDOFF",
                $"同一批次重复移交机器人 {handoff.RobotId}。");
        }

        bool parkGoalConflict = handoff.Phase == TaskExecutionPhase.Park
            ? _pending.Any(existing =>
                existing.Handoff.GoalCell == handoff.GoalCell)
            : _pending.Any(existing =>
                existing.Handoff.Phase == TaskExecutionPhase.Park &&
                existing.Handoff.GoalCell == handoff.GoalCell);
        if (parkGoalConflict)
        {
            _pendingRobotIds.Remove(handoff.RobotId);
            return TaskExecutionHandoffResult.Rejected(
                "DUPLICATE_PARK_GOAL",
                $"同一批次驻车格与其它目标冲突 " +
                $"({handoff.GoalCell.Row}, {handoff.GoalCell.Column})。");
        }

        _pending.Add(new PendingBatchHandoff(handoff, handoffContext));
        return TaskExecutionHandoffResult.Accepted;
    }

    public void CommitBatch()
    {
        if (!_collecting)
        {
            throw new InvalidOperationException("handoff 批次尚未开始。");
        }

        _collecting = false;
        if (_pending.Count == 0)
        {
            return;
        }

        int uniqueRobotCount = _pending
            .Select(pending => pending.Handoff.RobotId)
            .Distinct(StringComparer.Ordinal)
            .Count();
        if (uniqueRobotCount != _pending.Count ||
            uniqueRobotCount != _pendingRobotIds.Count)
        {
            throw new InvalidOperationException(
                "handoff 批次 pending 与机器人唯一集合不一致。");
        }

        foreach (PendingBatchHandoff pending in _pending)
        {
            if (!_fleet.TryCaptureBatchHandoffContext(
                    pending.Handoff.RobotId,
                    out BatchHandoffRobotContext current) ||
                current != pending.Context)
            {
                throw new InvalidOperationException(
                    "BATCH_HANDOFF_CONTEXT_CHANGED: " +
                    $"机器人 {pending.Handoff.RobotId} 的当前格、目标、" +
                    "调度状态、交通版本、活动路径或待提交路径在批量 " +
                    "handoff 提交前发生变化。");
            }
        }

        BatchPathGoal[] goals = _pending
            .Select(pending => new BatchPathGoal(
                pending.Handoff.RobotId,
                pending.Handoff.GoalCell,
                pending.Handoff.Phase == TaskExecutionPhase.Park,
                pending.Handoff.CellPenalties))
            .ToArray();
        _fleet.ApplyBatchPathGoals(goals, _preparationScope);
        _pending.Clear();
        _pendingRobotIds.Clear();
    }

    public void AbortBatch()
    {
        _collecting = false;
        _pending.Clear();
        _pendingRobotIds.Clear();
    }

    public IReadOnlyList<TaskExecutionHandoff> GetPendingHandoffs() =>
        Array.AsReadOnly(_pending
            .Select(pending => pending.Handoff)
            .ToArray());

    public TaskExecutionHandoffResult ReleaseGoal(
        string taskId,
        string robotId)
    {
        if (_collecting)
        {
            return TaskExecutionHandoffResult.Rejected(
                "BATCH_GOAL_RELEASE_UNSUPPORTED",
                "批量路径事务期间不能释放旧机器人目标。");
        }

        return _immediate.ReleaseGoal(taskId, robotId);
    }
}

/// <summary>
/// 收集一拍 handoff，稳定选择一个确认路径前沿，再按原 handoff 顺序应用目标。
/// </summary>
public sealed class OrderedConfirmedPathTaskExecutionPort(
    FleetSimulation fleet,
    bool deferSelectedHandoffToEnd = true,
    ConfirmedPathAdmissionMode confirmedPathAdmissionMode =
        ConfirmedPathAdmissionMode.StrictRevision,
    int confirmedPathRebindClearCells = 8)
    : ITaskExecutionBatchCommandPort,
      ITaskExecutionGoalReleasePort
{
    private readonly FleetSimulation _fleet =
        fleet ?? throw new ArgumentNullException(nameof(fleet));
    private readonly FleetTaskExecutionPort _immediate =
        new(
            fleet,
            TaskPathPreparationMode.None,
            confirmedPathAdmissionMode,
            confirmedPathRebindClearCells);
    private readonly FleetTaskExecutionPathPreparationPort _preparation =
        new(fleet, TaskPathPreparationMode.AllRobots);
    private readonly bool _deferSelectedHandoffToEnd =
        deferSelectedHandoffToEnd;
    private readonly List<PendingHandoff> _pending = new();
    private readonly HashSet<string> _pendingRobotIds =
        new(StringComparer.Ordinal);
    private bool _collecting;

    private sealed record PendingHandoff(
        TaskExecutionHandoff Handoff,
        BatchHandoffRobotContext Context);

    public void BeginBatch()
    {
        if (_collecting)
        {
            throw new InvalidOperationException("handoff 批次已经开始。");
        }

        if (_pending.Count > 0 || _pendingRobotIds.Count > 0)
        {
            throw new InvalidOperationException(
                "上一批 handoff 尚未提交或 Abort，不能开始新批次。");
        }

        _collecting = true;
    }

    public TaskExecutionHandoffResult Handoff(TaskExecutionHandoff handoff)
    {
        ArgumentNullException.ThrowIfNull(handoff);
        if (TaskExecutionHandoffValidation.RejectMalformed(handoff)
            is { } malformed)
        {
            return malformed;
        }

        if (!_collecting)
        {
            return _immediate.Handoff(handoff);
        }

        if (handoff.ConfirmedPath is not null)
        {
            return TaskExecutionHandoffResult.Rejected(
                "ORDERED_CONFIRMED_PATH_UNSUPPORTED",
                "有序前沿端口不接受调用方预先准备的确认路径。");
        }

        if (!_fleet.TryCaptureBatchHandoffContext(
                handoff.RobotId,
                out BatchHandoffRobotContext context))
        {
            return TaskExecutionHandoffResult.Rejected(
                "ROBOT_CONTEXT_UNAVAILABLE",
                $"无法读取机器人 {handoff.RobotId} 的 handoff 上下文。");
        }

        if (!_pendingRobotIds.Add(handoff.RobotId))
        {
            return TaskExecutionHandoffResult.Rejected(
                "DUPLICATE_ROBOT_HANDOFF",
                $"同一批次重复移交机器人 {handoff.RobotId}。");
        }

        _pending.Add(new PendingHandoff(handoff, context));
        return TaskExecutionHandoffResult.Accepted;
    }

    public void CommitBatch()
    {
        if (!_collecting)
        {
            throw new InvalidOperationException("handoff 批次尚未开始。");
        }

        _collecting = false;
        if (_pending.Count == 0)
        {
            return;
        }

        foreach (PendingHandoff pending in _pending)
        {
            if (!_fleet.TryCaptureBatchHandoffContext(
                    pending.Handoff.RobotId,
                    out BatchHandoffRobotContext current) ||
                current != pending.Context)
            {
                throw new InvalidOperationException(
                    "ORDERED_HANDOFF_CONTEXT_CHANGED: " +
                    $"机器人 {pending.Handoff.RobotId} 的 handoff " +
                    "上下文在提交前发生变化。");
            }

            if (!_fleet.TryValidateHandoffGoal(
                    pending.Handoff.RobotId,
                    pending.Handoff.GoalCell,
                    out string? rejection))
            {
                throw new InvalidOperationException(
                    $"机器人 {pending.Handoff.RobotId} 的目标在提交前失效：" +
                    rejection);
            }
        }

        BatchPathGoal[] goals = _pending
            .Select(pending => new BatchPathGoal(
                pending.Handoff.RobotId,
                pending.Handoff.GoalCell,
                pending.Handoff.Phase == TaskExecutionPhase.Park,
                pending.Handoff.CellPenalties))
            .ToArray();
        string? selectedRobotId =
            _fleet.SelectExecutionPreparationFrontier(goals);

        IEnumerable<PendingHandoff> orderedHandoffs =
            !_deferSelectedHandoffToEnd || selectedRobotId is null
                ? _pending
                : _pending
                    .Where(pending =>
                        !string.Equals(
                            pending.Handoff.RobotId,
                            selectedRobotId,
                            StringComparison.Ordinal))
                    .Concat(_pending.Where(pending =>
                        string.Equals(
                            pending.Handoff.RobotId,
                            selectedRobotId,
                            StringComparison.Ordinal)));
        foreach (PendingHandoff pending in orderedHandoffs)
        {
            TaskExecutionHandoff handoff = pending.Handoff;
            if (string.Equals(
                    pending.Handoff.RobotId,
                    selectedRobotId,
                    StringComparison.Ordinal))
            {
                PreparedPathPlan? confirmedPath =
                    _preparation.TryPrepare(
                        pending.Handoff.RobotId,
                        pending.Handoff.GoalCell,
                        pending.Handoff.CellPenalties);
                if (confirmedPath is not null)
                {
                    handoff = handoff with
                    {
                        ConfirmedPath = confirmedPath,
                    };
                }
            }

            TaskExecutionHandoffResult result = _immediate.Handoff(handoff);
            if (!result.IsAccepted)
            {
                throw new InvalidOperationException(
                    $"有序 handoff 提交被拒绝：{result.Code} " +
                    $"{result.Detail}");
            }
        }

        _pending.Clear();
        _pendingRobotIds.Clear();
    }

    public void AbortBatch()
    {
        _collecting = false;
        _pending.Clear();
        _pendingRobotIds.Clear();
    }

    public IReadOnlyList<TaskExecutionHandoff> GetPendingHandoffs() =>
        Array.AsReadOnly(
            _pending.Select(pending => pending.Handoff).ToArray());

    public TaskExecutionHandoffResult ReleaseGoal(
        string taskId,
        string robotId)
    {
        if (_collecting)
        {
            return TaskExecutionHandoffResult.Rejected(
                "ORDERED_GOAL_RELEASE_UNSUPPORTED",
                "有序前沿事务期间不能释放旧机器人目标。");
        }

        return _immediate.ReleaseGoal(taskId, robotId);
    }
}

/// <summary>
/// 通过 Fleet 设置目标，并尝试准备一条带交通版本的完整路径。
/// </summary>
public sealed class FleetTaskExecutionPort
    : ITaskExecutionCommandPort,
      ITaskExecutionGoalReleasePort,
      ITaskExecutionParkingPort
{
    private readonly FleetSimulation _fleet;
    private readonly TaskPathPreparationMode _pathPreparationMode;
    private readonly ConfirmedPathAdmissionMode _confirmedPathAdmissionMode;
    private readonly int _confirmedPathRebindClearCells;

    public FleetTaskExecutionPort(
        FleetSimulation fleet,
        bool prepareFullPath = true,
        ConfirmedPathAdmissionMode confirmedPathAdmissionMode =
            ConfirmedPathAdmissionMode.StrictRevision,
        int confirmedPathRebindClearCells = 8)
        : this(
            fleet,
            prepareFullPath
                ? TaskPathPreparationMode.AllRobots
                : TaskPathPreparationMode.None,
            confirmedPathAdmissionMode,
            confirmedPathRebindClearCells)
    {
    }

    public FleetTaskExecutionPort(
        FleetSimulation fleet,
        TaskPathPreparationMode pathPreparationMode,
        ConfirmedPathAdmissionMode confirmedPathAdmissionMode =
            ConfirmedPathAdmissionMode.StrictRevision,
        int confirmedPathRebindClearCells = 8)
    {
        ArgumentNullException.ThrowIfNull(fleet);
        _fleet = fleet;
        _pathPreparationMode =
            TaskExecutionHandoffValidation.ValidatePreparationMode(
                pathPreparationMode);
        _confirmedPathAdmissionMode =
            Enum.IsDefined(confirmedPathAdmissionMode)
                ? confirmedPathAdmissionMode
                : throw new ArgumentOutOfRangeException(
                    nameof(confirmedPathAdmissionMode),
                    confirmedPathAdmissionMode,
                    "确认路径交通版本准入方式未定义。");
        if (confirmedPathRebindClearCells < 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(confirmedPathRebindClearCells),
                confirmedPathRebindClearCells,
                "确认路径重绑定前置清除格数必须为正。");
        }

        _confirmedPathRebindClearCells =
            confirmedPathRebindClearCells;
    }

    public TaskExecutionHandoffResult Handoff(TaskExecutionHandoff handoff)
    {
        ArgumentNullException.ThrowIfNull(handoff);
        if (TaskExecutionHandoffValidation.RejectMalformed(handoff)
            is { } malformed)
        {
            return malformed;
        }

        if (!_fleet.TryGetTrackedPose(handoff.RobotId, out _))
        {
            return TaskExecutionHandoffResult.Rejected(
                "ROBOT_NOT_FOUND",
                $"执行层找不到机器人 {handoff.RobotId}。");
        }

        if (handoff.ConfirmedPath is { } confirmedPath)
        {
            if (confirmedPath.GoalCell != handoff.GoalCell)
            {
                return TaskExecutionHandoffResult.Rejected(
                    "EXEC_PATH_GOAL_MISMATCH",
                    "确认路径目标与 handoff 目标不一致。");
            }

            bool accepted;
            string? rejection;
            switch (_confirmedPathAdmissionMode)
            {
                case ConfirmedPathAdmissionMode.RebindIfClear:
                    accepted = _fleet.TrySetGoalWithRebindableConfirmedPath(
                        handoff.RobotId,
                        confirmedPath,
                        out rejection,
                        clearBlockedCellObservation:
                            handoff.Phase == TaskExecutionPhase.Park);
                    break;

                case ConfirmedPathAdmissionMode.RebindIfPrefixClear:
                    accepted =
                        _fleet.TrySetGoalWithPrefixRebindableConfirmedPath(
                            handoff.RobotId,
                            confirmedPath,
                            _confirmedPathRebindClearCells,
                            out rejection,
                            clearBlockedCellObservation:
                                handoff.Phase == TaskExecutionPhase.Park);
                    break;

                default:
                    accepted = _fleet.TrySetGoalWithConfirmedPath(
                        handoff.RobotId,
                        confirmedPath,
                        out rejection,
                        clearBlockedCellObservation:
                            handoff.Phase == TaskExecutionPhase.Park);
                    break;
            }
            if (!accepted)
            {
                return TaskExecutionHandoffResult.Rejected(
                    "EXEC_PATH_INVALID",
                    rejection);
            }

            _fleet.SetAutomaticGoalCellPenalties(
                handoff.RobotId,
                handoff.CellPenalties);
            return TaskExecutionHandoffResult.AcceptedWithPath(
                confirmedPath.TrafficRevision);
        }

        if (!_fleet.TryValidateHandoffGoal(
                handoff.RobotId,
                handoff.GoalCell,
                out string? goalRejection))
        {
            return TaskExecutionHandoffResult.Rejected(
                "INVALID_HANDOFF_GOAL",
                goalRejection);
        }

        bool shouldPrepare = _pathPreparationMode switch
        {
            TaskPathPreparationMode.AllRobots => true,
            TaskPathPreparationMode.AllRobotsPointValidated => true,
            TaskPathPreparationMode.AllRobotsPointSafe => true,
            TaskPathPreparationMode.LeadingRobotOnly =>
                _fleet.IsSelectedForExecutionPreparation(handoff.RobotId),
            _ => false,
        };
        bool requireTrafficRevision =
            _pathPreparationMode is not (
                TaskPathPreparationMode.AllRobotsPointValidated or
                TaskPathPreparationMode.AllRobotsPointSafe);
        bool requireClearPath =
            _pathPreparationMode == TaskPathPreparationMode.AllRobotsPointSafe;
        PreparedPathPlan? prepared = shouldPrepare
            ? _fleet.SetGoalWithPreparedPath(
                handoff.RobotId,
                handoff.GoalCell,
                requireTrafficRevision,
                requireClearPath,
                clearBlockedCellObservation:
                    handoff.Phase == TaskExecutionPhase.Park,
                cellPenalties: handoff.CellPenalties)
            : SetGoalWithoutPreparation(handoff);
        return prepared is null
            ? TaskExecutionHandoffResult.Accepted
            : TaskExecutionHandoffResult.AcceptedWithPath(
                prepared.TrafficRevision);
    }

    public TaskExecutionHandoffResult ReleaseGoal(
        string taskId,
        string robotId)
    {
        if (!TaskPolicyRequestValidation.IsIdentifier(taskId)
            || !TaskPolicyRequestValidation.IsIdentifier(robotId))
        {
            return TaskExecutionHandoffResult.Rejected(
                "INVALID_TASK_GOAL_RELEASE",
                "释放目标缺少有效任务号或机器人号。");
        }

        return _fleet.ReleaseTaskExecutionGoal(robotId)
            ? TaskExecutionHandoffResult.Accepted
            : TaskExecutionHandoffResult.Rejected(
                "EXEC_TASK_GOAL_RELEASE_REJECTED",
                $"机器人 {robotId} 未处于已停稳的失败态，无法释放任务目标。");
    }

    public TaskExecutionHandoffResult ParkRobot(
        string robotId,
        GridPosition goalCell,
        string code)
    {
        if (!TaskPolicyRequestValidation.IsIdentifier(robotId) ||
            !TaskEventTrace.IsValidCode(code))
        {
            return TaskExecutionHandoffResult.Rejected(
                "INVALID_IDLE_EVACUATION",
                "空闲车离场请求缺少有效机器人号或稳定事件码。");
        }

        if (!_fleet.TryValidateHandoffGoal(
                robotId,
                goalCell,
                out string? rejection))
        {
            return TaskExecutionHandoffResult.Rejected(
                "INVALID_IDLE_EVACUATION_GOAL",
                rejection);
        }

        _fleet.SetGoal(
            robotId,
            goalCell,
            clearBlockedCellObservation: true);
        return TaskExecutionHandoffResult.Accepted;
    }

    private PreparedPathPlan? SetGoalWithoutPreparation(
        TaskExecutionHandoff handoff)
    {
        _fleet.SetGoal(
            handoff.RobotId,
            handoff.GoalCell,
            clearBlockedCellObservation:
                handoff.Phase == TaskExecutionPhase.Park,
            cellPenalties: handoff.CellPenalties);
        return null;
    }
}

/// <summary>
/// 从 Fleet 准备 handoff 候选路径，不改变目标或执行状态，但记录规划指标。
/// </summary>
public sealed class FleetTaskExecutionPathPreparationPort(
    FleetSimulation fleet,
    TaskPathPreparationMode pathPreparationMode) : ITaskExecutionPathPreparationPort
{
    private readonly FleetSimulation _fleet =
        fleet ?? throw new ArgumentNullException(nameof(fleet));
    private readonly TaskPathPreparationMode _pathPreparationMode =
        TaskExecutionHandoffValidation.ValidatePreparationMode(
            pathPreparationMode);

    public PreparedPathPlan? TryPrepare(
        string robotId,
        GridPosition goal,
        IReadOnlyDictionary<GridPosition, int>? cellPenalties = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        if (goal.Row < 0 || goal.Column < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(goal),
                goal,
                "路径准备目标格坐标不能为负。");
        }

        bool shouldPrepare = _pathPreparationMode switch
        {
            TaskPathPreparationMode.None => false,
            TaskPathPreparationMode.AllRobots => true,
            TaskPathPreparationMode.LeadingRobotOnly =>
                _fleet.IsSelectedForExecutionPreparation(robotId),
            _ => throw new NotSupportedException(
                $"确认路径 handoff 不支持准备模式 {_pathPreparationMode}。"),
        };
        return shouldPrepare
            ? _fleet.TryPrepareHandoffPath(
                robotId,
                goal,
                cellPenalties)
            : null;
    }
}
