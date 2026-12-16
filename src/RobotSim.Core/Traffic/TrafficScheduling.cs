using RobotSim.Core.Map;

namespace RobotSim.Core.Traffic;

/// <summary>
/// 全局交通调度可选的稳定身份，供实验、快照和故障证据追溯实际策略。
/// </summary>
public interface ITrafficSchedulerIdentity : IPolicyIdentity
{
}

/// <summary>
/// 调度策略消费的静态交通布局身份。外层包装器必须透传内层身份，
/// 使 Fleet 的请求、实验记录与实际车道布局绑定。
/// </summary>
public interface ITrafficLayoutIdentity
{
    string? TrafficLayoutFingerprint { get; }
}

/// <summary>
/// 一次全局交通调度对单台机器人的处理决定。
/// </summary>
public enum TrafficSchedulingAction
{
    /// <summary>允许本拍继续现有执行流程；需要时申请下一段通行权。</summary>
    Proceed = 1,

    /// <summary>允许完成已有动作和路径准备，但本拍不得新增交通预约。</summary>
    DeferReservation = 2,
}

/// <summary>
/// 由现有路径规划器生成、供全局交通调度选择的一条候选路线。
/// </summary>
public sealed record TrafficRouteCandidate
{
    public TrafficRouteCandidate(
        string candidateId,
        string source,
        IReadOnlyList<GridPosition> cells,
        int turnCount,
        double? estimatedTravelSeconds)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(candidateId);
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        ArgumentNullException.ThrowIfNull(cells);
        if (candidateId.Length > 128
            || source.Length > 128
            || candidateId.Any(char.IsControl)
            || source.Any(char.IsControl))
        {
            throw new ArgumentException(
                "路线候选标识和来源必须是有界、无控制字符的文本。");
        }

        if (cells.Count == 0
            || cells.Any(cell => cell.Row < 0 || cell.Column < 0))
        {
            throw new ArgumentException(
                "路线候选必须包含非空、非负坐标格。",
                nameof(cells));
        }

        if (turnCount < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(turnCount),
                "路线候选转向数不能为负。");
        }

        if (estimatedTravelSeconds is { } estimate
            && (!double.IsFinite(estimate) || estimate < 0.0))
        {
            throw new ArgumentOutOfRangeException(
                nameof(estimatedTravelSeconds),
                "路线候选预计时间必须为有限非负数或 null。");
        }

        CandidateId = candidateId;
        Source = source;
        Cells = Array.AsReadOnly(cells.ToArray());
        TurnCount = turnCount;
        EstimatedTravelSeconds = estimatedTravelSeconds;
    }

    public string CandidateId { get; }

    public string Source { get; }

    public IReadOnlyList<GridPosition> Cells { get; }

    public int TurnCount { get; }

    public double? EstimatedTravelSeconds { get; }
}

/// <summary>动态 ETA 模型为未来路径格提供的预计进入时刻。</summary>
public readonly record struct TrafficCellTimeEstimate(
    GridPosition Cell,
    long PredictedEntryTick,
    int PathOffset,
    long? P95UpperEntryTick = null);

/// <summary>需要 Fleet 提供动态未来格 ETA 的调度器端口。</summary>
public interface ITrafficCellEstimateConsumer
{
    int RequiredCellEstimateHorizon { get; }
}

/// <summary>
/// 全局交通调度所需的单台机器人只读上下文。
/// </summary>
public sealed record TrafficSchedulingRobotContext
{
    public TrafficSchedulingRobotContext(
        string robotId,
        GridPosition currentCell,
        bool isTrafficDecisionCandidate,
        bool hasActivePath,
        bool needsReservationRequest,
        IReadOnlyList<GridPosition>? requestedSegment,
        IReadOnlyList<GridPosition> heldCells,
        long schedulingWaitSinceTick,
        int taskPriority,
        int remainingPathCellCount,
        bool hasPreparedPath = false,
        IReadOnlyList<GridPosition>? remainingPathCells = null,
        IReadOnlyList<TrafficRouteCandidate>? routeCandidates = null,
        int estimatedTicksPerCell = 0,
        string? waitForRobotId = null,
        IReadOnlyList<string>? waitForRobotIds = null,
        long pathRevision = -1,
        IReadOnlyList<TrafficCellTimeEstimate>? cellTimeEstimates = null,
        int recoveryAttempts = 0,
        bool isRecovering = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        if (robotId.Length > 128
            || robotId.Any(char.IsControl)
            || !string.Equals(
                robotId,
                robotId.Trim(),
                StringComparison.Ordinal))
        {
            throw new ArgumentException(
                "机器人标识必须非空、不超过 128 个字符、不含控制字符且无首尾空白。",
                nameof(robotId));
        }

        if (currentCell.Row < 0 || currentCell.Column < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(currentCell),
                "交通调度上下文不能包含负格坐标。");
        }

        if (!needsReservationRequest && requestedSegment is not null)
        {
            throw new ArgumentException(
                "不需要申请预约的机器人不得携带待申请段。",
                nameof(requestedSegment));
        }

        if (needsReservationRequest
            && (requestedSegment is null || requestedSegment.Count == 0))
        {
            throw new ArgumentException(
                "需要申请预约的机器人必须提供非空待申请段。",
                nameof(requestedSegment));
        }

        ArgumentNullException.ThrowIfNull(heldCells);
        if (heldCells.Count == 0 || !heldCells.Contains(currentCell))
        {
            throw new ArgumentException(
                "交通调度上下文必须包含机器人当前格，且至少持有一格。",
                nameof(heldCells));
        }

        if (heldCells.Any(cell => cell.Row < 0 || cell.Column < 0)
            || heldCells.Distinct().Count() != heldCells.Count)
        {
            throw new ArgumentException(
                "交通调度持有格不得重复或包含负坐标。",
                nameof(heldCells));
        }

        if (schedulingWaitSinceTick < -1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(schedulingWaitSinceTick),
                "交通调度等待起点只能为 -1 或非负 tick。");
        }

        if (taskPriority < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(taskPriority),
                "交通调度任务优先级不能为负。");
        }

        if (remainingPathCellCount < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(remainingPathCellCount),
                "剩余路径格数不能为负。");
        }

        if (estimatedTicksPerCell < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(estimatedTicksPerCell),
                "单格预计 tick 数不能为负。");
        }
        if (pathRevision < -1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(pathRevision),
                pathRevision,
                "交通调度路径版本只能为 -1 或非负整数。");
        }
        if (recoveryAttempts < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(recoveryAttempts),
                "交通调度恢复尝试次数不能为负。");
        }
        TrafficCellTimeEstimate[]? estimateSnapshot =
            cellTimeEstimates?.ToArray();
        if (estimateSnapshot is not null &&
            estimateSnapshot.Any(estimate =>
                estimate.Cell.Row < 0 ||
                estimate.Cell.Column < 0 ||
                estimate.PredictedEntryTick < 0 ||
                estimate.PathOffset < 1 ||
                estimate.P95UpperEntryTick is { } upper &&
                upper < estimate.PredictedEntryTick) ||
            estimateSnapshot
                ?.GroupBy(estimate => estimate.PathOffset)
                .Any(group => group.Count() > 1) == true)
        {
            throw new ArgumentException(
                "动态格 ETA 必须包含非负格、非负 Tick 和唯一正整数路径偏移。",
                nameof(cellTimeEstimates));
        }

        if (waitForRobotId is { } blocker
            && (string.IsNullOrWhiteSpace(blocker)
                || blocker.Length > 128
                || blocker.Any(char.IsControl)
                || !string.Equals(
                    blocker,
                    blocker.Trim(),
                    StringComparison.Ordinal)))
        {
            throw new ArgumentException(
                "交通调度被等待机器人标识必须规范且不超过 128 个字符。",
                nameof(waitForRobotId));
        }

        string[]? blockerSnapshot = waitForRobotIds?.ToArray();
        if (blockerSnapshot is not null
            && (blockerSnapshot.Any(blocker =>
                    string.IsNullOrWhiteSpace(blocker)
                    || blocker.Length > 128
                    || blocker.Any(char.IsControl)
                    || !string.Equals(
                        blocker,
                        blocker.Trim(),
                        StringComparison.Ordinal))
                || blockerSnapshot
                    .GroupBy(blocker => blocker, StringComparer.Ordinal)
                    .Any(group => group.Count() > 1)))
        {
            throw new ArgumentException(
                "交通调度等待集合必须由唯一、规范的机器人标识组成。",
                nameof(waitForRobotIds));
        }
        if (waitForRobotId is not null
            && blockerSnapshot is not null
            && !blockerSnapshot.Contains(
                waitForRobotId,
                StringComparer.Ordinal))
        {
            throw new ArgumentException(
                "直接等待机器人必须包含在完整等待集合中。",
                nameof(waitForRobotIds));
        }

        if (routeCandidates is not null)
        {
            if (routeCandidates.Count == 0)
            {
                throw new ArgumentException(
                    "路线候选集合若存在则不能为空。",
                    nameof(routeCandidates));
            }

            TrafficRouteCandidate[] candidates =
                routeCandidates.ToArray();
            if (candidates.Any(candidate => candidate is null)
                || candidates
                    .GroupBy(
                        candidate => candidate.CandidateId,
                        StringComparer.Ordinal)
                    .Any(group => group.Count() > 1)
                || candidates.Any(candidate =>
                    candidate.Cells[0] != currentCell))
            {
                throw new ArgumentException(
                    "路线候选必须具有唯一 ID、从当前格开始且不得包含 null。",
                    nameof(routeCandidates));
            }

            RouteCandidates = Array.AsReadOnly(candidates);
        }
        else
        {
            RouteCandidates = Array.Empty<TrafficRouteCandidate>();
        }

        RobotId = robotId;
        CurrentCell = currentCell;
        IsTrafficDecisionCandidate = isTrafficDecisionCandidate;
        HasActivePath = hasActivePath;
        NeedsReservationRequest = needsReservationRequest;
        RequestedSegment = requestedSegment is null
            ? null
            : Array.AsReadOnly(requestedSegment.ToArray());
        HeldCells = Array.AsReadOnly(heldCells.ToArray());
        SchedulingWaitSinceTick = schedulingWaitSinceTick;
        TaskPriority = taskPriority;
        RemainingPathCellCount = remainingPathCellCount;
        HasPreparedPath = hasPreparedPath;
        RemainingPathCells = remainingPathCells is null
            ? Array.Empty<GridPosition>()
            : Array.AsReadOnly(remainingPathCells.ToArray());
        EstimatedTicksPerCell = estimatedTicksPerCell;
        WaitForRobotId = waitForRobotId;
        WaitForRobotIds = blockerSnapshot is not null
            ? Array.AsReadOnly(blockerSnapshot)
            : waitForRobotId is not null
                ? Array.AsReadOnly(new[] { waitForRobotId })
                : Array.Empty<string>();
        PathRevision = pathRevision;
        RecoveryAttempts = recoveryAttempts;
        IsRecovering = isRecovering;
        CellTimeEstimates = estimateSnapshot is null
            ? Array.Empty<TrafficCellTimeEstimate>()
            : Array.AsReadOnly(estimateSnapshot);
    }

    public string RobotId { get; }

    public GridPosition CurrentCell { get; }

    /// <summary>
    /// 是否属于本轮全局交通调度需要考虑的自动路径机器人。
    /// 人工通道、退让、失败和空闲车辆为 false。
    /// </summary>
    public bool IsTrafficDecisionCandidate { get; }

    public bool HasActivePath { get; }

    public bool NeedsReservationRequest { get; }

    public IReadOnlyList<GridPosition>? RequestedSegment { get; }

    public IReadOnlyList<GridPosition> HeldCells { get; }

    public long SchedulingWaitSinceTick { get; }

    public int TaskPriority { get; }

    public int RemainingPathCellCount { get; }

    public bool HasPreparedPath { get; }

    /// <summary>
    /// 已接受活动路径从当前游标开始的剩余格；供联合路线选择的未来冲突估算。
    /// </summary>
    public IReadOnlyList<GridPosition> RemainingPathCells { get; }

    /// <summary>按当前速度估算的每格 tick 数；0 表示调用方未提供。</summary>
    public int EstimatedTicksPerCell { get; }

    /// <summary>当前自动等待的直接阻塞方；无自动等待时为 null。</summary>
    public string? WaitForRobotId { get; }

    /// <summary>
    /// 当前交通等待图中的全部直接阻塞方；用于在预约前检测多边等待环。
    /// </summary>
    public IReadOnlyList<string> WaitForRobotIds { get; }

    /// <summary>当前活动路径版本；-1 表示调用方未提供。</summary>
    public long PathRevision { get; }

    /// <summary>
    /// 当前目标路径上下文的连续死锁恢复尝试次数。取得真实路径进展或更换路径
    /// 上下文后由恢复状态机重置；用于让预测性租约在恢复受阻时主动退让。
    /// </summary>
    public int RecoveryAttempts { get; }

    /// <summary>当前是否处于死锁恢复、退让或协作侧让。</summary>
    public bool IsRecovering { get; }

    /// <summary>当前拍动态预测的未来格进入时刻；为空表示未提供。</summary>
    public IReadOnlyList<TrafficCellTimeEstimate> CellTimeEstimates { get; }

    /// <summary>
    /// 当前尚无活动路径时，由现有规划器生成、等待全局交通调度选择的路线。
    /// </summary>
    public IReadOnlyList<TrafficRouteCandidate> RouteCandidates { get; }
}

/// <summary>
/// 一次完整车队的只读交通调度请求。
/// </summary>
public sealed record TrafficSchedulingRequest
{
    public TrafficSchedulingRequest(
        long tick,
        IReadOnlyList<TrafficSchedulingRobotContext> robots,
        string mapFingerprint = "unknown-map",
        long trafficRevision = 0,
        string? trafficLayoutFingerprint = null,
        ITrafficSchedulingAdmissionTransaction?
            admissionTransaction = null)
    {
        if (tick < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(tick),
                "交通调度 tick 不能为负。");
        }
        ArgumentException.ThrowIfNullOrWhiteSpace(mapFingerprint);
        if (trafficLayoutFingerprint is { } layoutFingerprint
            && (string.IsNullOrWhiteSpace(layoutFingerprint)
                || layoutFingerprint.Length > 256
                || layoutFingerprint.Any(char.IsControl)
                || !string.Equals(
                    layoutFingerprint,
                    layoutFingerprint.Trim(),
                    StringComparison.Ordinal)))
        {
            throw new ArgumentException(
                "交通布局指纹必须是非空、无控制字符且无首尾空白的规范文本。",
                nameof(trafficLayoutFingerprint));
        }
        if (trafficRevision < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(trafficRevision),
                "交通调度版本不能为负。");
        }

        ArgumentNullException.ThrowIfNull(robots);
        TrafficSchedulingRobotContext[] snapshot = robots.ToArray();
        if (snapshot.Any(robot => robot is null))
        {
            throw new ArgumentException(
                "交通调度请求不能包含 null 机器人上下文。",
                nameof(robots));
        }

        if (snapshot
            .GroupBy(robot => robot.RobotId, StringComparer.Ordinal)
            .Any(group => group.Count() > 1))
        {
            throw new ArgumentException(
                "交通调度请求不能包含重复机器人。",
                nameof(robots));
        }

        var owners = new Dictionary<GridPosition, string>();
        foreach (TrafficSchedulingRobotContext robot in snapshot)
        {
            foreach (GridPosition cell in robot.HeldCells)
            {
                if (!owners.TryAdd(cell, robot.RobotId))
                {
                    throw new ArgumentException(
                        "交通调度请求中同一持有格不能属于多台机器人。",
                        nameof(robots));
                }
            }

            if (robot.SchedulingWaitSinceTick > tick)
            {
                throw new ArgumentException(
                    "交通调度等待起点不能晚于当前 tick。",
                    nameof(robots));
            }
        }

        Tick = tick;
        Robots = Array.AsReadOnly(snapshot);
        MapFingerprint = mapFingerprint;
        TrafficRevision = trafficRevision;
        TrafficLayoutFingerprint = trafficLayoutFingerprint;
        AdmissionTransaction = admissionTransaction;
    }

    public long Tick { get; }

    public IReadOnlyList<TrafficSchedulingRobotContext> Robots { get; }

    public string MapFingerprint { get; }

    public long TrafficRevision { get; }

    public string? TrafficLayoutFingerprint { get; }

    public ITrafficSchedulingAdmissionTransaction?
        AdmissionTransaction { get; }
}

/// <summary>
/// 单台机器人的全局交通调度结果。
/// </summary>
public sealed record TrafficSchedulingDecision(
    string RobotId,
    TrafficSchedulingAction Action,
    string Reason,
    int SelectedRouteIndex = -1,
    IReadOnlyList<string>? BlockingRobotIds = null,
    bool RequiresRouteReplan = false)
{
    public IReadOnlyList<string> BlockingRobotIds { get; } =
        BlockingRobotIds is null
            ? Array.Empty<string>()
            : Array.AsReadOnly(BlockingRobotIds.ToArray());

    internal void Validate()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(RobotId);
        if (!Enum.IsDefined(Action))
        {
            throw new ArgumentOutOfRangeException(
                nameof(Action),
                "交通调度动作必须是已定义值。");
        }
        if (RequiresRouteReplan
            && Action != TrafficSchedulingAction.DeferReservation)
        {
            throw new ArgumentException(
                "只有暂缓本次预约的交通决定可以要求撤销路线并重规划。");
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(Reason);
        if (Reason.Length > 512
            || Reason.Any(char.IsControl)
            || !string.Equals(
                Reason,
                Reason.Trim(),
                StringComparison.Ordinal))
        {
            throw new ArgumentException(
                "交通调度原因必须非空、不超过 512 个字符、不含控制字符且无首尾空白。",
                nameof(Reason));
        }

        if (SelectedRouteIndex < -1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(SelectedRouteIndex),
                "路线选择索引只能为 -1 或非负值。");
        }

        string[] blockers = BlockingRobotIds.ToArray();
        if (blockers.Any(blocker =>
                string.IsNullOrWhiteSpace(blocker)
                || blocker.Length > 128
                || blocker.Any(char.IsControl)
                || !string.Equals(
                    blocker,
                    blocker.Trim(),
                    StringComparison.Ordinal))
            || blockers
                .GroupBy(blocker => blocker, StringComparer.Ordinal)
                .Any(group => group.Count() > 1)
            || blockers.Contains(RobotId, StringComparer.Ordinal))
        {
            throw new ArgumentException(
                "交通调度阻塞机器人集合必须由唯一、规范且不等于申请者的机器人标识组成。",
                nameof(BlockingRobotIds));
        }
    }
}

/// <summary>
/// 一个 tick 内按处理顺序排列的全局交通调度结果。
/// </summary>
public sealed record TrafficSchedulingPlan
{
    public TrafficSchedulingPlan(
        IReadOnlyList<TrafficSchedulingDecision> decisions)
    {
        ArgumentNullException.ThrowIfNull(decisions);
        TrafficSchedulingDecision[] snapshot = decisions.ToArray();
        foreach (TrafficSchedulingDecision decision in snapshot)
        {
            if (decision is null)
            {
                throw new ArgumentException(
                    "交通调度结果不能包含 null 决定。",
                    nameof(decisions));
            }

            decision.Validate();
        }

        if (snapshot
            .GroupBy(decision => decision.RobotId, StringComparer.Ordinal)
            .Any(group => group.Count() > 1))
        {
            throw new ArgumentException(
                "交通调度结果不能包含重复机器人决定。",
                nameof(decisions));
        }

        Decisions = Array.AsReadOnly(snapshot);
    }

    /// <summary>决定顺序就是 Fleet 本拍尝试推进的顺序。</summary>
    public IReadOnlyList<TrafficSchedulingDecision> Decisions { get; }

    internal void ValidateFor(TrafficSchedulingRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (Decisions.Count != request.Robots.Count)
        {
            throw new InvalidOperationException(
                "交通调度结果必须为请求中的每台机器人恰好返回一个决定。");
        }

        var requested = request.Robots.ToDictionary(
            robot => robot.RobotId,
            StringComparer.Ordinal);
        foreach (TrafficSchedulingDecision decision in Decisions)
        {
            if (!requested.TryGetValue(
                    decision.RobotId,
                    out TrafficSchedulingRobotContext? robot))
            {
                throw new InvalidOperationException(
                    $"交通调度结果为未知机器人 {decision.RobotId} 返回了决定。");
            }

            if (!robot.IsTrafficDecisionCandidate
                && decision.Action != TrafficSchedulingAction.Proceed)
            {
                throw new InvalidOperationException(
                    $"交通调度器不得暂缓非候选机器人 {robot.RobotId}。");
            }

            foreach (string blockerId in decision.BlockingRobotIds)
            {
                if (!requested.ContainsKey(blockerId))
                {
                    throw new InvalidOperationException(
                        $"机器人 {robot.RobotId} 的交通调度结果引用了未知阻塞方 {blockerId}。");
                }
            }

            if (robot.RouteCandidates.Count == 0)
            {
                if (decision.SelectedRouteIndex != -1)
                {
                    throw new InvalidOperationException(
                        $"机器人 {robot.RobotId} 没有路线候选，调度器不得返回选择索引。");
                }
            }
            else if (decision.SelectedRouteIndex < 0
                     || decision.SelectedRouteIndex >=
                     robot.RouteCandidates.Count)
            {
                throw new InvalidOperationException(
                    $"机器人 {robot.RobotId} 的路线选择索引越界或缺失。");
            }
        }
    }
}

/// <summary>
/// 全局交通调度端口。负责跨车处理顺序与是否允许新增预约，
/// 不拥有格子、不修改机器人状态，也不替代 <see cref="ITrafficPolicy"/>。
/// </summary>
public interface ITrafficScheduler
{
    /// <summary>是否需要 Fleet 在调度前准备并提交候选路线。</summary>
    bool AllocatesRoutes => false;

    TrafficSchedulingPlan Schedule(TrafficSchedulingRequest request);
}

/// <summary>从一组已生成候选路线中选择交通上下文更优的一条。</summary>
public interface ITrafficRouteSelector
{
    int SelectRoute(
        TrafficSchedulingRequest request,
        string robotId);
}

/// <summary>
/// 交通调度器向路径规划提供区域方向代价，使路线候选与全局通行方向一致。
/// </summary>
public interface ITrafficSchedulingRouteGuidance
{
    IReadOnlyDictionary<GridPosition, int> CreatePathCellPenalties(
        GridPosition start,
        GridPosition goal);
}

/// <summary>
/// 供路径规划器使用的硬有向边约束；规划器不得生成集合中的相邻转移。
/// </summary>
public interface ITrafficSchedulingTransitionGuidance
{
    IReadOnlySet<(
        GridPosition From,
        GridPosition To)> CreateForbiddenTransitions();
}

/// <summary>
/// 可选入口持有承诺：调度器在受控等待位等待时段时，Fleet 不得通过路径准备、
/// 事件绕行或改派把车辆带离该位置。只约束外层路线管理，不改变空间所有权。
/// </summary>
public interface ITrafficSchedulingRouteHoldPolicy
{
    bool ShouldHoldRouteAt(
        string robotId,
        GridPosition currentCell);
}

/// <summary>
/// 可选阶段目标提交：自然规划路线经过受控等待位时，先只提交到该等待位的
/// 路径前缀并暂存最终目标，待节奏许可后再恢复最终目标。
/// </summary>
public interface ITrafficSchedulingStagingPolicy
{
    bool TryGetStagingStop(
        string robotId,
        GridPosition currentCell,
        GridPosition finalGoal,
        IReadOnlyList<GridPosition> plannedCells,
        out GridPosition stagingCell);
}

/// <summary>
/// 调度期间同步提交空间预约的事务端口。返回 true 才表示这些格已由当前交通策略
/// 实际预留；调度器不得用预测或本地集合模拟成功。
/// </summary>
public interface ITrafficSchedulingAdmissionTransaction
{
    bool TryReserve(
        string robotId,
        IReadOnlyList<GridPosition> cells);

}

/// <summary>
/// Fleet 在自身执行提交边界成功收缩空间预约并保留等待格后，通知调度器移除
/// 尚未实际进入的批次成员。调度器不得在 Schedule 内自行释放。
/// </summary>
public interface ITrafficSchedulingAdmissionReleaseConfirmation
{
    void ConfirmAdmissionReleased(
        string robotId,
        GridPosition retainedCell);
}

/// <summary>
/// 已获准成员在执行期间必须持续由 TRAF 持有的格。Fleet 把该格交给执行层，
/// 由执行窗口申请时保持“当前位置到强制保留格”的连续预约，不能自行伪造所有权。
/// </summary>
public interface ITrafficSchedulingReservationRetentionPolicy
{
    bool TryGetRetainedReservationCell(
        string robotId,
        IReadOnlyList<GridPosition> route,
        int pathIndex,
        out GridPosition retainedCell);
}

internal static class TrafficTransitionRules
{
    public static bool IsAllowed(
        ITrafficScheduler? scheduler,
        GridPosition from,
        GridPosition to) =>
        scheduler is not ITrafficSchedulingTransitionGuidance guidance
        || !guidance.CreateForbiddenTransitions()
            .Contains((from, to));

    public static bool IsHistoricalRetreatAllowed(
        ITrafficScheduler? scheduler,
        IReadOnlyList<GridPosition> route,
        int routeIndex,
        int targetIndex)
    {
        for (int index = routeIndex;
             index > targetIndex;
             index--)
        {
            if (!IsAllowed(
                    scheduler,
                    route[index],
                    route[index - 1]))
            {
                return false;
            }
        }
        return true;
    }
}

/// <summary>
/// 保留逐车编号顺序的对照基线：所有候选每拍都允许申请。
/// </summary>
public sealed class SequentialTrafficScheduler
    : ITrafficScheduler,
      ITrafficSchedulerIdentity
{
    public string PolicyId => nameof(SequentialTrafficScheduler);

    public TrafficSchedulingPlan Schedule(TrafficSchedulingRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        TrafficSchedulingDecision[] decisions = request.Robots
            .OrderBy(robot => robot.RobotId, StringComparer.Ordinal)
            .Select(robot => new TrafficSchedulingDecision(
                robot.RobotId,
                TrafficSchedulingAction.Proceed,
                "sequential-baseline",
                robot.RouteCandidates.Count > 0 ? 0 : -1))
            .ToArray();
        return new TrafficSchedulingPlan(decisions);
    }
}

/// <summary>
/// 只改变申请顺序、不对冲突申请额外暂缓的全局调度候选。
/// </summary>
/// <remarks>
/// 它在每拍读取完整车队上下文，但允许所有已形成段申请的车辆依次进入交通仲裁。
/// 适合作为“仅全局排序”与“排序加准入暂缓”之间的消融基线。
/// </remarks>
public sealed class PriorityOrderTrafficScheduler
    : ITrafficScheduler,
      ITrafficSchedulerIdentity
{
    public string PolicyId => nameof(PriorityOrderTrafficScheduler);

    public TrafficSchedulingPlan Schedule(TrafficSchedulingRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        TrafficSchedulingDecision[] active = request.Robots
            .Where(robot =>
                !robot.IsTrafficDecisionCandidate ||
                robot.IsTrafficDecisionCandidate &&
                !robot.NeedsReservationRequest &&
                (robot.HasActivePath || robot.HasPreparedPath))
            .OrderBy(robot => robot.RobotId, StringComparer.Ordinal)
            .Select(robot => new TrafficSchedulingDecision(
                robot.RobotId,
                TrafficSchedulingAction.Proceed,
                robot.IsTrafficDecisionCandidate
                    ? "execution-already-admitted"
                    : "outside-global-traffic-scheduling",
                -1))
            .ToArray();
        TrafficSchedulingDecision[] claims = request.Robots
            .Where(robot =>
                robot.IsTrafficDecisionCandidate &&
                robot.NeedsReservationRequest)
            .OrderByDescending(robot =>
                SchedulingWaitAge(request.Tick, robot))
            .ThenByDescending(robot => robot.TaskPriority)
            .ThenBy(robot => robot.RemainingPathCellCount)
            .ThenBy(robot => robot.RobotId, StringComparer.Ordinal)
            .Select(robot => new TrafficSchedulingDecision(
                robot.RobotId,
                TrafficSchedulingAction.Proceed,
                "priority-order-only",
                robot.RouteCandidates.Count > 0 ? 0 : -1))
            .ToArray();
        TrafficSchedulingDecision[] preparing = request.Robots
            .Where(robot =>
                robot.IsTrafficDecisionCandidate &&
                !robot.NeedsReservationRequest &&
                !robot.HasActivePath &&
                !robot.HasPreparedPath)
            .OrderBy(robot => robot.RobotId, StringComparer.Ordinal)
            .Select(robot => new TrafficSchedulingDecision(
                robot.RobotId,
                robot.RouteCandidates.Count > 0
                    ? TrafficSchedulingAction.Proceed
                    : TrafficSchedulingAction.DeferReservation,
                robot.RouteCandidates.Count > 0
                    ? "route-candidate-first"
                    : "path-not-ready",
                robot.RouteCandidates.Count > 0 ? 0 : -1))
            .ToArray();
        return new TrafficSchedulingPlan(
            active.Concat(claims).Concat(preparing).ToArray());
    }

    private static long SchedulingWaitAge(
        long tick,
        TrafficSchedulingRobotContext robot) =>
        robot.SchedulingWaitSinceTick >= 0
            ? tick - robot.SchedulingWaitSinceTick
            : 0;
}

/// <summary>
/// 局部短时窗交通准入：用最近若干格的预计到达 tick 检测未来冲突。
/// </summary>
/// <remarks>
/// 本策略只决定本拍谁可以新增预约，不改变 <see cref="TrafficController"/> 的格子独占。
/// 查看已执行车辆的短前向路径并在同一局部时间轴上占用槽位；新增申请若与更高优先级
/// 车辆的预计进入时间重叠，则本拍暂缓。它不会允许两车同时拥有同一格。
/// </remarks>
public sealed class TemporalWindowTrafficScheduler
    : ITrafficScheduler,
      ITrafficSchedulerIdentity
{
    public const int DefaultHorizonCells = 2;

    private readonly List<TemporalClaim> _claims = new();

    public TemporalWindowTrafficScheduler(
        int horizonCells = DefaultHorizonCells)
    {
        if (horizonCells < 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(horizonCells),
                horizonCells,
                "局部时空窗口至少为 1 格。");
        }

        HorizonCells = horizonCells;
    }

    public string PolicyId => nameof(TemporalWindowTrafficScheduler);

    public int HorizonCells { get; }

    public TrafficSchedulingPlan Schedule(TrafficSchedulingRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        _claims.Clear();

        var decisions = new List<TrafficSchedulingDecision>(
            request.Robots.Count);
        var decided = new HashSet<string>(StringComparer.Ordinal);

        foreach (TrafficSchedulingRobotContext robot in request.Robots
                     .Where(robot =>
                         !robot.IsTrafficDecisionCandidate ||
                         !robot.NeedsReservationRequest)
                     .OrderBy(robot => robot.RobotId, StringComparer.Ordinal))
        {
            TryAddPathClaims(
                robot,
                robot.RemainingPathCells
                    .Skip(1)
                    .Take(HorizonCells)
                    .ToArray(),
                request.Tick);
            decisions.Add(new TrafficSchedulingDecision(
                robot.RobotId,
                TrafficSchedulingAction.Proceed,
                robot.IsTrafficDecisionCandidate
                    ? "existing-time-window-admitted"
                    : "outside-global-traffic-scheduling",
                robot.RouteCandidates.Count > 0 ? 0 : -1));
            decided.Add(robot.RobotId);
        }

        foreach (TrafficSchedulingRobotContext robot in request.Robots
                     .Where(robot =>
                         robot.IsTrafficDecisionCandidate &&
                         robot.NeedsReservationRequest)
                     .OrderByDescending(robot =>
                         robot.SchedulingWaitSinceTick >= 0
                             ? request.Tick -
                               robot.SchedulingWaitSinceTick
                             : 0)
                     .ThenByDescending(robot => robot.TaskPriority)
                     .ThenBy(robot => robot.RemainingPathCellCount)
                     .ThenBy(robot => robot.RobotId, StringComparer.Ordinal))
        {
            IReadOnlyList<GridPosition> segment =
                robot.RequestedSegment
                ?? throw new InvalidOperationException(
                    "交通调度申请缺少待申请段。");
            bool conflicts = HasTemporalConflict(
                robot,
                segment.Skip(1).Take(HorizonCells).ToArray(),
                request.Tick);
            if (conflicts)
            {
                decisions.Add(new TrafficSchedulingDecision(
                    robot.RobotId,
                    TrafficSchedulingAction.DeferReservation,
                    "local-time-window-overlap",
                    robot.RouteCandidates.Count > 0 ? 0 : -1));
            }
            else
            {
                TryAddPathClaims(
                    robot,
                    segment.Skip(1).Take(HorizonCells).ToArray(),
                    request.Tick);
                decisions.Add(new TrafficSchedulingDecision(
                    robot.RobotId,
                    TrafficSchedulingAction.Proceed,
                    "local-time-window-clear",
                    robot.RouteCandidates.Count > 0 ? 0 : -1));
            }

            decided.Add(robot.RobotId);
        }

        foreach (TrafficSchedulingRobotContext robot in request.Robots
                     .Where(robot => !decided.Contains(robot.RobotId))
                     .OrderBy(robot => robot.RobotId, StringComparer.Ordinal))
        {
            decisions.Add(new TrafficSchedulingDecision(
                robot.RobotId,
                TrafficSchedulingAction.Proceed,
                "no-time-window-conflict",
                robot.RouteCandidates.Count > 0 ? 0 : -1));
        }

        return new TrafficSchedulingPlan(decisions);
    }

    private bool HasTemporalConflict(
        TrafficSchedulingRobotContext robot,
        IReadOnlyList<GridPosition> cells,
        long tick)
    {
        int ticksPerCell = Math.Max(1, robot.EstimatedTicksPerCell);
        for (int index = 0; index < cells.Count; index++)
        {
            long start = SaturatingAdd(
                tick,
                (long)index * ticksPerCell);
            long end = SaturatingAdd(start, ticksPerCell);
            foreach (TemporalClaim claim in _claims)
            {
                if (claim.Cell != cells[index] ||
                    string.Equals(
                        claim.RobotId,
                        robot.RobotId,
                        StringComparison.Ordinal))
                {
                    continue;
                }

                if (start < claim.EndTick &&
                    end > claim.StartTick)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private void TryAddPathClaims(
        TrafficSchedulingRobotContext robot,
        IReadOnlyList<GridPosition> cells,
        long tick)
    {
        int ticksPerCell = Math.Max(1, robot.EstimatedTicksPerCell);
        for (int index = 0; index < cells.Count; index++)
        {
            long start = SaturatingAdd(
                tick,
                (long)index * ticksPerCell);
            long end = SaturatingAdd(start, ticksPerCell);
            _claims.Add(new TemporalClaim(
                robot.RobotId,
                cells[index],
                start,
                end));
        }
    }

    private static long SaturatingAdd(long value, long increment) =>
        increment > long.MaxValue - value
            ? long.MaxValue
            : value + increment;

    private readonly record struct TemporalClaim(
        string RobotId,
        GridPosition Cell,
        long StartTick,
        long EndTick);
}

internal static class TrafficRouteSelection
{
    private const int ConflictHorizonCells = 8;

    public static IReadOnlyDictionary<string, int> Select(
        TrafficSchedulingRequest request,
        double conflictPenaltySecondsPerOverlapCell,
        double maximumDetourSeconds,
        int minimumOverlapReductionCells)
    {
        var selectedCellCounts = new Dictionary<GridPosition, int>();
        foreach (TrafficSchedulingRobotContext robot in request.Robots)
        {
            if (!robot.IsTrafficDecisionCandidate ||
                robot.RouteCandidates.Count > 0)
            {
                continue;
            }

            AddCells(
                selectedCellCounts,
                robot.RemainingPathCells
                    .Take(ConflictHorizonCells)
                    .ToArray());
        }

        var selected = new Dictionary<string, int>(
            StringComparer.Ordinal);
        foreach (TrafficSchedulingRobotContext robot in request.Robots
                     .Where(robot => robot.RouteCandidates.Count > 0)
                     .OrderByDescending(robot =>
                         robot.SchedulingWaitSinceTick >= 0
                             ? request.Tick -
                               robot.SchedulingWaitSinceTick
                             : 0)
                     .ThenByDescending(robot => robot.TaskPriority)
                     .ThenBy(robot => robot.RobotId, StringComparer.Ordinal))
        {
            int bestIndex = 0;
            double bestScore = double.PositiveInfinity;
            int bestSteps = int.MaxValue;
            int bestTurns = int.MaxValue;
            TrafficRouteCandidate plain = robot.RouteCandidates[0];
            double plainSeconds = EffectiveTravelSeconds(plain);
            int plainOverlap = plain.Cells
                .Skip(1)
                .Take(ConflictHorizonCells)
                .Sum(cell =>
                selectedCellCounts.GetValueOrDefault(cell));
            for (int index = 0;
                 index < robot.RouteCandidates.Count;
                 index++)
            {
                TrafficRouteCandidate candidate =
                    robot.RouteCandidates[index];
                int overlap = candidate.Cells
                    .Skip(1)
                    .Take(ConflictHorizonCells)
                    .Sum(cell =>
                        selectedCellCounts.GetValueOrDefault(cell));
                double travelSeconds =
                    EffectiveTravelSeconds(candidate);
                if (index > 0
                    && (plainOverlap - overlap <
                            minimumOverlapReductionCells
                        || travelSeconds - plainSeconds >
                            maximumDetourSeconds))
                {
                    continue;
                }

                double score =
                    travelSeconds +
                    overlap * conflictPenaltySecondsPerOverlapCell;
                if (score < bestScore - 1e-9
                    || Math.Abs(score - bestScore) <= 1e-9
                       && (candidate.Cells.Count < bestSteps
                           || candidate.Cells.Count == bestSteps
                           && candidate.TurnCount < bestTurns))
                {
                    bestScore = score;
                    bestSteps = candidate.Cells.Count;
                    bestTurns = candidate.TurnCount;
                    bestIndex = index;
                }
            }

            selected[robot.RobotId] = bestIndex;
            AddCells(
                selectedCellCounts,
                robot.RouteCandidates[bestIndex].Cells
                    .Skip(1)
                    .Take(ConflictHorizonCells)
                    .ToArray());
        }

        return selected;
    }

    private static double EffectiveTravelSeconds(
        TrafficRouteCandidate candidate) =>
        candidate.EstimatedTravelSeconds ??
        Math.Max(0, candidate.Cells.Count - 1) +
        candidate.TurnCount * 0.5;

    private static void AddCells(
        Dictionary<GridPosition, int> counts,
        IReadOnlyList<GridPosition> cells)
    {
        foreach (GridPosition cell in cells)
        {
            counts[cell] = counts.GetValueOrDefault(cell) + 1;
        }
    }
}

/// <summary>
/// 使用全局交通上下文分配候选路线，但不暂缓正常的新增预约。
/// </summary>
/// <remarks>
/// 本策略先用已接受活动路径形成未来占用压力，再按预计行驶时间与新增路线重叠
/// 对各机器人候选路线做确定性贪心选择。它不替换路径规划器，也不改变预约安全规则。
/// </remarks>
public sealed class LoadBalancedTrafficScheduler
    : ITrafficScheduler,
      ITrafficSchedulerIdentity,
      ITrafficRouteSelector
{
    public LoadBalancedTrafficScheduler(
        double conflictPenaltySecondsPerOverlapCell = 3.0,
        double maximumDetourSeconds = 1.0,
        int minimumOverlapReductionCells = 5)
    {
        if (!double.IsFinite(conflictPenaltySecondsPerOverlapCell)
            || conflictPenaltySecondsPerOverlapCell <= 0.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(conflictPenaltySecondsPerOverlapCell),
                "路线重叠惩罚必须是有限正数。");
        }

        ConflictPenaltySecondsPerOverlapCell =
            conflictPenaltySecondsPerOverlapCell;
        if (!double.IsFinite(maximumDetourSeconds)
            || maximumDetourSeconds < 0.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maximumDetourSeconds),
                "路线最大允许绕行时间必须为有限非负数。");
        }

        if (minimumOverlapReductionCells < 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(minimumOverlapReductionCells),
                "路线重叠减少门限必须为正整数。");
        }

        MaximumDetourSeconds = maximumDetourSeconds;
        MinimumOverlapReductionCells = minimumOverlapReductionCells;
    }

    public string PolicyId => nameof(LoadBalancedTrafficScheduler);

    public bool AllocatesRoutes => false;

    public double ConflictPenaltySecondsPerOverlapCell { get; }

    public double MaximumDetourSeconds { get; }

    public int MinimumOverlapReductionCells { get; }

    public int SelectRoute(
        TrafficSchedulingRequest request,
        string robotId)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        IReadOnlyDictionary<string, int> selected =
            TrafficRouteSelection.Select(
                request,
                ConflictPenaltySecondsPerOverlapCell,
                MaximumDetourSeconds,
                MinimumOverlapReductionCells);
        return selected.TryGetValue(robotId, out int index)
            ? index
            : -1;
    }

    public TrafficSchedulingPlan Schedule(TrafficSchedulingRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        IReadOnlyDictionary<string, int> selectedRoutes =
            TrafficRouteSelection.Select(
                request,
                ConflictPenaltySecondsPerOverlapCell,
                MaximumDetourSeconds,
                MinimumOverlapReductionCells);
        var ordered = new List<TrafficSchedulingDecision>(
            request.Robots.Count);

        foreach (TrafficSchedulingRobotContext robot in request.Robots
                     .Where(robot =>
                         !robot.IsTrafficDecisionCandidate ||
                         robot.IsTrafficDecisionCandidate &&
                         !robot.NeedsReservationRequest &&
                         (robot.HasActivePath || robot.HasPreparedPath))
                     .OrderBy(robot => robot.RobotId, StringComparer.Ordinal))
        {
            ordered.Add(new TrafficSchedulingDecision(
                robot.RobotId,
                TrafficSchedulingAction.Proceed,
                robot.IsTrafficDecisionCandidate
                    ? "execution-already-admitted"
                    : "outside-global-traffic-scheduling",
                -1));
        }

        foreach (TrafficSchedulingRobotContext robot in request.Robots
                     .Where(robot =>
                         robot.IsTrafficDecisionCandidate &&
                         !robot.HasActivePath &&
                         !robot.HasPreparedPath)
                     .OrderBy(robot => robot.RobotId, StringComparer.Ordinal))
        {
            bool hasRoute = robot.RouteCandidates.Count > 0;
            ordered.Add(new TrafficSchedulingDecision(
                robot.RobotId,
                TrafficSchedulingAction.Proceed,
                hasRoute
                    ? "load-balanced-route"
                    : "existing-path-planner",
                hasRoute ? selectedRoutes[robot.RobotId] : -1));
        }

        foreach (TrafficSchedulingRobotContext robot in request.Robots
                     .Where(robot =>
                         robot.IsTrafficDecisionCandidate &&
                         robot.NeedsReservationRequest)
                     .OrderBy(robot => robot.RobotId, StringComparer.Ordinal))
        {
            ordered.Add(new TrafficSchedulingDecision(
                robot.RobotId,
                TrafficSchedulingAction.Proceed,
                "reservation-order-preserved",
                -1));
        }

        return new TrafficSchedulingPlan(ordered.AsReadOnly());
    }
}

/// <summary>
/// 第一版全局交通调度：优先放行已经开始的动作，再对新增预约段做确定性批决策。
/// </summary>
/// <remarks>
/// 当前只解决「同一拍多个新增预约争用同一格」和处理顺序问题，不在本类内部规划路径。
/// 冲突组按累计调度等待、任务优先级、剩余路径长度和编号依次裁决；一旦高优先级
/// 申请获得某格，本拍后续与其重合的申请被暂缓。暂缓不会改变预约，也不会移动机器人。
/// 这是暂定候选，效率和跨场地稳定性仍需实验确认。
/// </remarks>
public sealed class BottleneckAwareTrafficScheduler
    : ITrafficScheduler,
      ITrafficSchedulerIdentity
{
    public string PolicyId => nameof(BottleneckAwareTrafficScheduler);

    public TrafficSchedulingPlan Schedule(TrafficSchedulingRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var ordered = new List<TrafficSchedulingDecision>(
            request.Robots.Count);
        var decisions =
            new Dictionary<string, TrafficSchedulingDecision>(
                StringComparer.Ordinal);
        var currentOwners =
            new Dictionary<GridPosition, string>();
        foreach (TrafficSchedulingRobotContext robot in request.Robots)
        {
            foreach (GridPosition cell in robot.HeldCells)
            {
                currentOwners[cell] = robot.RobotId;
            }
        }

        foreach (TrafficSchedulingRobotContext robot in request.Robots
                     .Where(robot =>
                         !robot.IsTrafficDecisionCandidate ||
                         robot.IsTrafficDecisionCandidate &&
                         !robot.NeedsReservationRequest &&
                         (robot.HasActivePath || robot.HasPreparedPath))
                     .OrderBy(robot => robot.RobotId, StringComparer.Ordinal))
        {
            var decision = new TrafficSchedulingDecision(
                robot.RobotId,
                TrafficSchedulingAction.Proceed,
                    robot.IsTrafficDecisionCandidate
                        ? "execution-already-admitted"
                        : "outside-global-traffic-scheduling",
                    -1);
            decisions[robot.RobotId] = decision;
            ordered.Add(decision);
        }

        TrafficSchedulingRobotContext[] claims = request.Robots
            .Where(robot =>
                robot.IsTrafficDecisionCandidate &&
                robot.NeedsReservationRequest)
            .OrderByDescending(robot =>
                SchedulingWaitAge(request.Tick, robot))
            .ThenByDescending(robot => robot.TaskPriority)
            .ThenBy(robot => robot.RemainingPathCellCount)
            .ThenBy(robot => robot.RobotId, StringComparer.Ordinal)
            .ToArray();

        var claimedCells = new HashSet<GridPosition>();
        foreach (TrafficSchedulingRobotContext robot in claims)
        {
            IReadOnlyList<GridPosition> segment =
                robot.RequestedSegment
                ?? throw new InvalidOperationException(
                    "交通调度申请缺少待申请段。");
            bool blockedByCurrentReservation = segment.Any(cell =>
                currentOwners.TryGetValue(
                    cell,
                    out string? owner) &&
                !string.Equals(
                    owner,
                    robot.RobotId,
                    StringComparison.Ordinal));
            if (blockedByCurrentReservation)
            {
                var blocked = new TrafficSchedulingDecision(
                    robot.RobotId,
                    TrafficSchedulingAction.Proceed,
                    "existing-reservation-blocker",
                    -1);
                decisions[robot.RobotId] = blocked;
                ordered.Add(blocked);
                continue;
            }

            if (segment.Any(claimedCells.Contains))
            {
                var decision = new TrafficSchedulingDecision(
                    robot.RobotId,
                    TrafficSchedulingAction.DeferReservation,
                    "higher-priority-claim-overlap",
                    -1);
                decisions[robot.RobotId] = decision;
                ordered.Add(decision);
                continue;
            }

            var selected = new TrafficSchedulingDecision(
                robot.RobotId,
                TrafficSchedulingAction.Proceed,
                "claim-selected",
                -1);
            decisions[robot.RobotId] = selected;
            ordered.Add(selected);
            claimedCells.UnionWith(segment);
        }

        foreach (TrafficSchedulingRobotContext robot in request.Robots
                     .Where(robot =>
                         robot.IsTrafficDecisionCandidate &&
                         !robot.NeedsReservationRequest &&
                !robot.HasActivePath &&
                !robot.HasPreparedPath)
                     .OrderBy(robot => robot.RobotId, StringComparer.Ordinal))
        {
            var decision = new TrafficSchedulingDecision(
                robot.RobotId,
                robot.RouteCandidates.Count > 0
                    ? TrafficSchedulingAction.Proceed
                    : TrafficSchedulingAction.DeferReservation,
                robot.RouteCandidates.Count > 0
                    ? "route-candidate-first"
                    : "path-not-ready",
                robot.RouteCandidates.Count > 0 ? 0 : -1);
            decisions[robot.RobotId] = decision;
            ordered.Add(decision);
        }

        return new TrafficSchedulingPlan(ordered.AsReadOnly());
    }

    private static long SchedulingWaitAge(
        long tick,
        TrafficSchedulingRobotContext robot) =>
        robot.SchedulingWaitSinceTick >= 0
            ? tick - robot.SchedulingWaitSinceTick
            : 0;
}
