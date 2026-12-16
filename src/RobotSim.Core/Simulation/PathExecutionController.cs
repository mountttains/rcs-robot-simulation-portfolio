using RobotSim.Core.Adapters.Devices;
using RobotSim.Core.Map;
using RobotSim.Core.Pathfinding;
using RobotSim.Core.Robots;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Simulation;

/// <summary>在交通版本下准备、但尚未安装的完整路径。</summary>
public sealed record PreparedPathPlan(
    GridPosition StartCell,
    GridPosition GoalCell,
    long TrafficRevision,
    IReadOnlyList<GridPosition> Cells,
    bool RequireTrafficRevision = true,
    bool RequireClearPath = false,
    int RequireClearPrefixCells = 0,
    long FixedLaneExemptionGrantToken = 0);

public enum PreparedPathTakeStatus
{
    None,
    Accepted,
    Rejected,
}

public readonly record struct PreparedPathTakeResult(
    PreparedPathTakeStatus Status,
    PreparedPathPlan? Path);

/// <summary>一次下一段通行申请及其段规划结果。</summary>
public readonly record struct SegmentReservationAttempt(
    ExecutionSegmentPlan Segment,
    ReservationResult Result)
{
    public bool IsGranted => Result.IsGranted;
}

public enum ExecutionPathStepStatus
{
    NoActivePath,
    Waiting,
    Deferred,
    TimeWindowLeaseDeferred,
    Executing,
    PrefixReached,
    Arrived,
    DeviceRejected,
    PathInconsistent,
    TurnStateInconsistent,
}

public readonly record struct ExecutionPathStepResult(
    ExecutionPathStepStatus Status,
    DeviceCommandResult? DeviceResult = null,
    string? Reason = null,
    string? FailureCode = null);

/// <summary>EXEC 对当前等待阻塞格的观察结果。</summary>
public readonly record struct BlockedCellObservation(
    bool HasBlockedCell,
    GridPosition Cell,
    long SinceTick);

/// <summary>EXEC 当前等待归因与起始 tick 的只读投影。</summary>
public readonly record struct ExecutionWaitObservation(
    string? BlockingRobotId,
    long SinceTick);

/// <summary>EXEC 连续执行重试次数与最早重试 tick 的只读投影。</summary>
public readonly record struct ExecutionRetryObservation(
    int Count,
    long NotBeforeTick);

/// <summary>EXEC 事件重规划计数和最近一次记账 tick 的只读投影。</summary>
public readonly record struct EventReplanObservation(
    int Count,
    long LastEventReplanTick);

/// <summary>
/// 单台机器人的路径执行控制器。
/// </summary>
/// <remarks>
/// 控制器组合执行状态与执行规划端口，负责把当前位姿和已授予的同向段映射为下一动作，
/// 申请下一段通行权，向设备端口投递动作，并在设备受理成功后推进段阶段。
/// 设备拒绝后的执行状态与预约清理由 <see cref="FailExecution"/> 完成；
/// 停机、运行状态映射、失败计数、重试冷却和任务业务处置仍由调用方决定。
/// </remarks>
public sealed class PathExecutionController
{
    public const string InvalidPoseFailureCode = "EXEC_POSE_OUT_OF_MAP";
    public const string PathStateFailureCode = "EXEC_PATH_STATE_INCONSISTENT";
    public const string TurnStateFailureCode = "EXEC_TURN_STATE_INCONSISTENT";

    private const double BoundaryToleranceMeters = 1e-9;
    private const double TurnCompletionToleranceRadians = Math.PI / 180.0;
    private const int MaxManualDirectCells = 40;
    private readonly GridMap _map;
    private readonly IPathExecutionPlanner _planner;
    private readonly IRobotDevicePort? _devicePort;
    private readonly ITimeWindowLeaseReservationValidator?
        _timeWindowLeaseValidator;
    private readonly ManualRunScanner _manualRunScanner = new();
    private PreparedPathPlan? _preparedPath;

    public PathExecutionController(
        GridMap map,
        IPathExecutionPlanner planner,
        IRobotDevicePort? devicePort = null,
        ITimeWindowLeaseReservationValidator?
            timeWindowLeaseValidator = null)
    {
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(planner);
        _map = map;
        _planner = planner;
        _devicePort = devicePort;
        _timeWindowLeaseValidator = timeWindowLeaseValidator;
    }

    /// <summary>该机器人唯一的活动执行状态；只允许 Core 内部访问。</summary>
    internal PathExecutionState State { get; } = new();

    /// <summary>
    /// 本机器人唯一的设备提交端口；未组合端口时为 null。
    /// </summary>
    internal IRobotDevicePort? DevicePort => _devicePort;

    /// <summary>保存一条待提交路径；新目标或取消会覆盖。</summary>
    public void StagePath(PreparedPathPlan prepared)
    {
        ArgumentNullException.ThrowIfNull(prepared);
        ArgumentNullException.ThrowIfNull(prepared.Cells);
        GridPosition[] cells = prepared.Cells.ToArray();
        ValidateExecutablePath(cells, nameof(prepared));
        if (cells[0] != prepared.StartCell
            || cells[^1] != prepared.GoalCell)
        {
            throw new ArgumentException(
                "候选路径首尾必须与清单起点和目标一致。",
                nameof(prepared));
        }

        if (prepared.TrafficRevision < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(prepared),
                "交通版本号不能为负。");
        }

        if (prepared.RequireClearPrefixCells < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(prepared),
                "待安装路径的清除前置格数不能为负。");
        }

        _preparedPath = prepared with
        {
            Cells = Array.AsReadOnly(cells),
        };
    }

    /// <summary>仅在目标、起点和交通版本仍匹配时取走候选路径。</summary>
    public PreparedPathPlan? TakeStagedPath(
        GridPosition goal,
        GridPosition start,
        long trafficRevision) =>
        ConsumeStagedPath(goal, start, trafficRevision).Path;

    /// <summary>读取待提交路径但不消费，供批量提交先原子检查全部候选。</summary>
    public PreparedPathPlan? PeekStagedPath() => _preparedPath;

    /// <summary>消费候选并区分“无候选”和“候选因上下文失配被拒绝”。</summary>
    public PreparedPathTakeResult ConsumeStagedPath(
        GridPosition goal,
        GridPosition start,
        long trafficRevision,
        Func<GridPosition, bool>? isPathCellAvailable = null)
    {
        PreparedPathPlan? prepared = _preparedPath;
        _preparedPath = null;
        if (prepared is null)
        {
            return new PreparedPathTakeResult(
                PreparedPathTakeStatus.None,
                null);
        }

        bool endpointMatches =
            prepared.GoalCell == goal &&
            prepared.StartCell == start;
        bool matches =
            endpointMatches &&
            (!prepared.RequireTrafficRevision ||
             prepared.TrafficRevision == trafficRevision) &&
            (!prepared.RequireClearPath ||
             (isPathCellAvailable is not null &&
              prepared.Cells.Skip(1).All(isPathCellAvailable))) &&
            (prepared.RequireClearPrefixCells == 0 ||
             (isPathCellAvailable is not null &&
              prepared.Cells
                  .Skip(1)
                  .Take(prepared.RequireClearPrefixCells)
                  .All(isPathCellAvailable)));
        return new PreparedPathTakeResult(
            matches
                ? PreparedPathTakeStatus.Accepted
                : PreparedPathTakeStatus.Rejected,
            matches ? prepared : null);
    }

    public void ClearStagedPath()
    {
        _preparedPath = null;
    }

    public ExecutionSegmentPlan PlanSegment(
        IReadOnlyList<GridPosition> route,
        int startIndex,
        int reservationWindowCells,
        IReadOnlySet<GridPosition>? protectedCells = null,
        int maxReservationCells = 0,
        IReadOnlySet<GridPosition>? retainedReservationCells = null,
        int maxExecutionCells = 0)
    {
        ArgumentNullException.ThrowIfNull(route);
        if (reservationWindowCells < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(reservationWindowCells));
        }

        if (maxReservationCells < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxReservationCells),
                maxReservationCells,
                "单次预约格数上限不能为负；0 表示不限制。");
        }

        if (route.Count == 0)
        {
            throw new ArgumentException("路径不能为空。", nameof(route));
        }

        if (startIndex < 0 || startIndex >= route.Count)
        {
            throw new ArgumentOutOfRangeException(
                nameof(startIndex),
                startIndex,
                $"路径索引必须在 0..{route.Count - 1} 内。");
        }

        ExecutionSegmentPlan segment = _planner.PlanSegment(
            route,
            startIndex,
            reservationWindowCells,
            protectedCells,
            maxReservationCells,
            retainedReservationCells,
            maxExecutionCells)
            ?? throw new InvalidOperationException(
                "执行规划器返回了 null 路径段。");
        if (segment.Cells is null)
        {
            throw new InvalidOperationException(
                "执行规划器返回的路径段缺少格集合。");
        }

        ExecutionSegmentPlan snapshot = segment with
        {
            Cells = Array.AsReadOnly(segment.Cells.ToArray()),
        };
        ValidateSegmentPlan(snapshot, route, startIndex);
        return snapshot;
    }

    /// <summary>
    /// 从当前游标规划下一同向段并向 TRAF 申请；被拒时同步记录等待归因。
    /// </summary>
    /// <remarks>
    /// 本方法只做执行侧的段生命周期与 TRAF 结果消费，不移动机器人，也不决定 DispatchState。
    /// 调用方仍负责把拒绝映射为运行状态和指标，并在授予后下发设备动作。
    /// </remarks>
    public SegmentReservationAttempt TryReserveNextSegment(
        string robotId,
        ITrafficPolicy traffic,
        int reservationWindowCells,
        long tick,
        IReadOnlySet<GridPosition>? protectedCells = null,
        int blockedSegmentFallbackCells = 0,
        int blockedSegmentFallbackMinDistanceCells = 0,
        int maxReservationCells = 0,
        IReadOnlySet<GridPosition>? retainedReservationCells = null,
        int maxExecutionCells = 0)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        ArgumentNullException.ThrowIfNull(traffic);
        if (tick < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(tick));
        }

        if (blockedSegmentFallbackCells < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(blockedSegmentFallbackCells));
        }

        if (blockedSegmentFallbackMinDistanceCells < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(blockedSegmentFallbackMinDistanceCells));
        }

        IReadOnlyList<GridPosition> route =
            State.ActivePath ??
            throw new InvalidOperationException(
                "Cannot reserve a segment without an active path.");
        if (State.SegmentPhase != PathExecutionSegmentPhase.Unrequested)
        {
            throw new InvalidOperationException(
                "只有未登记段的执行状态才能申请下一段。");
        }

        ExecutionSegmentPlan segment = PlanSegment(
            route,
            State.PathIndex,
            reservationWindowCells,
            protectedCells,
            maxReservationCells,
            retainedReservationCells,
            maxExecutionCells);
        ValidateSegmentPlan(segment, route, State.PathIndex);
        ReservationResult reservation = ReserveAutomaticTraffic(
            traffic,
            robotId,
            segment.Cells,
            tick);

        // 整段成功时保持原有一次性锁段；只有确实被阻时才尝试较小窗口。
        // 这样无冲突车流不承担持续换约成本，远距阻塞仍可先推进到保护区之前。
        int initialBlockingOffset =
            reservation.BlockingCell is { } initialBlockingCell
                ? FindCellOffset(segment.Cells, initialBlockingCell)
                : -1;
        bool blockingCellIsDistantEnough =
            initialBlockingOffset < 0 ||
            blockedSegmentFallbackMinDistanceCells == 0 ||
            initialBlockingOffset >=
                blockedSegmentFallbackMinDistanceCells;
        if (!reservation.IsGranted &&
            blockedSegmentFallbackCells > 0 &&
            blockingCellIsDistantEnough &&
            reservation.BlockingCell is not null)
        {
            int fallbackWindowCells =
                blockedSegmentFallbackCells ==
                    FleetTuningOptions.BlockedSegmentFallbackToBlocker
                    ? Math.Max(0, initialBlockingOffset - 1)
                    : blockedSegmentFallbackCells;
            ExecutionSegmentPlan fallback = PlanSegment(
                route,
                State.PathIndex,
                fallbackWindowCells,
                protectedCells,
                maxReservationCells,
                retainedReservationCells,
                maxExecutionCells);
            ValidateSegmentPlan(fallback, route, State.PathIndex);
            if (fallback.EffectiveReservationEndIndex <
                segment.EffectiveReservationEndIndex)
            {
                ReservationResult fallbackReservation =
                    ReserveAutomaticTraffic(
                        traffic,
                        robotId,
                        fallback.Cells,
                        tick);
                segment = fallback;
                reservation = fallbackReservation;
            }
        }

        if (!reservation.IsGranted)
        {
            if (reservation.Outcome is
                ReservationOutcome.RejectedByTimeWindowLease
                    or ReservationOutcome.RejectedByTrafficBatchProgression)
            {
                // 租约缺失是条件准入暂缓，不是已经观测到某台车占用；
                // 不能伪造等待归因或阻塞格，否则会破坏等待元数据不变量。
                State.ClearWaiting();
                State.ClearBlockedCell();
            }
            else
            {
                State.BeginWaiting(tick);
                State.RecordWaitingFor(reservation.BlockingRobotId);
                State.ObserveBlockedCell(reservation.BlockingCell, tick);
            }
            return new SegmentReservationAttempt(segment, reservation);
        }

        if (reservation.GrantedCells is { } grantedCells)
        {
            if (grantedCells.Count > segment.Cells.Count
                || grantedCells
                    .Where((cell, index) =>
                        index >= segment.Cells.Count
                        || segment.Cells[index] != cell)
                    .Any())
            {
                throw new InvalidOperationException(
                    "交通策略返回的实际授予段不是本次申请段的连续前缀。");
            }
            int grantedEndIndex =
                segment.StartIndex + grantedCells.Count - 1;
            segment = segment with
            {
                EndIndex = grantedEndIndex,
                Cells = Array.AsReadOnly(grantedCells.ToArray()),
                ReservationEndIndex = grantedEndIndex,
            };
        }

        State.ClearWaiting();
        State.ClearBlockedCell();
        if (segment.EndIndex <= segment.StartIndex)
        {
            return new SegmentReservationAttempt(
                segment,
                reservation);
        }
        State.BeginSegment(segment.EndIndex);
        if (traffic is IReclaimableReservationWindowRegistry registry)
        {
            registry.TrySetMandatoryPrefix(
                robotId,
                segment.Cells
                    .Take(segment.EndIndex - segment.StartIndex + 1)
                    .ToArray());
        }
        return new SegmentReservationAttempt(segment, reservation);
    }

    /// <summary>
    /// 在车辆仍连续移动时延长当前段预约与运动目标，避免在滚动预约窗口末端无谓刹停。
    /// </summary>
    /// <remarks>
    /// 只有当前预约终点已经进入刹车触发距离时才尝试续约。续约从实际当前格开始，
    /// 因此替换后的持有集合仍包含脚下格；被拒时不建立等待边，车辆继续沿现有目标
    /// 自然减速并在停稳后走正常等待流程。
    /// </remarks>
    public bool TryExtendMovingSegment(
        Pose2D pose,
        string robotId,
        ITrafficPolicy traffic,
        int reservationWindowCells,
        long tick,
        IReadOnlySet<GridPosition>? protectedCells,
        double triggerRemainingMeters,
        out double additionalDistanceMeters)
    {
        return TryExtendMovingSegment(
            pose,
            robotId,
            traffic,
            reservationWindowCells,
            tick,
            protectedCells,
            triggerRemainingMeters,
            maxReservationCells: 0,
            out additionalDistanceMeters);
    }

    public bool TryExtendMovingSegment(
        Pose2D pose,
        string robotId,
        ITrafficPolicy traffic,
        int reservationWindowCells,
        long tick,
        IReadOnlySet<GridPosition>? protectedCells,
        double triggerRemainingMeters,
        int maxReservationCells,
        out double additionalDistanceMeters)
    {
        return TryExtendMovingSegment(
            pose,
            robotId,
            traffic,
            reservationWindowCells,
            tick,
            protectedCells,
            triggerRemainingMeters,
            maxReservationCells,
            retainedReservationCells: null,
            out additionalDistanceMeters);
    }

    public bool TryExtendMovingSegment(
        Pose2D pose,
        string robotId,
        ITrafficPolicy traffic,
        int reservationWindowCells,
        long tick,
        IReadOnlySet<GridPosition>? protectedCells,
        double triggerRemainingMeters,
        int maxReservationCells,
        IReadOnlySet<GridPosition>? retainedReservationCells,
        out double additionalDistanceMeters)
    {
        return TryExtendMovingSegment(
            pose,
            robotId,
            traffic,
            reservationWindowCells,
            tick,
            protectedCells,
            triggerRemainingMeters,
            maxReservationCells,
            retainedReservationCells,
            maxExecutionCells: 0,
            out additionalDistanceMeters);
    }

    public bool TryExtendMovingSegment(
        Pose2D pose,
        string robotId,
        ITrafficPolicy traffic,
        int reservationWindowCells,
        long tick,
        IReadOnlySet<GridPosition>? protectedCells,
        double triggerRemainingMeters,
        int maxReservationCells,
        IReadOnlySet<GridPosition>? retainedReservationCells,
        int maxExecutionCells,
        out double additionalDistanceMeters)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        ArgumentNullException.ThrowIfNull(traffic);
        ValidatePose(pose, nameof(pose));
        if (reservationWindowCells < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(reservationWindowCells));
        }

        if (tick < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(tick));
        }

        if (!double.IsFinite(triggerRemainingMeters) ||
            triggerRemainingMeters < 0.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(triggerRemainingMeters));
        }

        if (maxReservationCells < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxReservationCells),
                maxReservationCells,
                "单次预约格数上限不能为负；0 表示不限制。");
        }

        additionalDistanceMeters = 0.0;
        if (State.SegmentPhase != PathExecutionSegmentPhase.Moving ||
            State.ActivePath is not { Count: > 0 } route ||
            State.SegmentEndIndex >= route.Count - 1 ||
            !_map.TryGetCell(
                new WorldPosition(pose.XMeters, pose.YMeters),
                out GridPosition currentCell))
        {
            return false;
        }

        int currentIndex = FindCellIndexAtOrAfter(
            route,
            currentCell,
            State.PathIndex);
        if (currentIndex < 0)
        {
            return false;
        }

        int previousEndIndex = State.SegmentEndIndex;
        if (currentIndex > previousEndIndex)
        {
            return false;
        }

        WorldPosition previousEndCenter =
            _map.GetCellCenter(route[previousEndIndex]);
        double remainingMeters = Math.Sqrt(
            Square(previousEndCenter.XMeters - pose.XMeters) +
            Square(previousEndCenter.YMeters - pose.YMeters));
        if (remainingMeters > triggerRemainingMeters)
        {
            return false;
        }

        ExecutionSegmentPlan continuation = PlanSegment(
            route,
            currentIndex,
            reservationWindowCells,
            protectedCells,
            maxReservationCells,
            retainedReservationCells,
            maxExecutionCells);
        ExecutionSegmentPlan currentStraight = PlanSegment(
            route,
            State.PathIndex,
            reservationWindowCells: 0);
        if (continuation.EndIndex <= previousEndIndex ||
            continuation.EndIndex > currentStraight.EndIndex)
        {
            return false;
        }

        ReservationResult reservation = ReserveAutomaticTraffic(
            traffic,
            robotId,
            continuation.Cells,
            tick,
            recordWaitRelation: false);
        if (!reservation.IsGranted
            || reservation.GrantedCells is { } grantedExtension
                && !grantedExtension.SequenceEqual(
                    continuation.Cells)
            ||
            !State.TryExtendMovingSegment(
                continuation.EndIndex))
        {
            return false;
        }
        if (traffic is IReclaimableReservationWindowRegistry registry)
        {
            registry.TrySetMandatoryPrefix(
                robotId,
                continuation.Cells
                    .Take(
                        continuation.EndIndex
                        - continuation.StartIndex
                        + 1)
                    .ToArray());
        }

        WorldPosition previous = previousEndCenter;
        for (int index = previousEndIndex + 1;
             index <= continuation.EndIndex;
             index++)
        {
            WorldPosition next =
                _map.GetCellCenter(route[index]);
            additionalDistanceMeters += Math.Sqrt(
                Square(next.XMeters - previous.XMeters) +
                Square(next.YMeters - previous.YMeters));
            previous = next;
        }

        return additionalDistanceMeters > 0.0;
    }

    /// <summary>
    /// 到达或人工动作收尾后，把交通预约收缩到当前落脚单格。
    /// </summary>
    /// <returns>本次完成了收缩返回 true；已收缩或申请失败返回 false。</returns>
    public bool TryShrinkReservationToCurrentCell(
        string robotId,
        ITrafficPolicy traffic,
        GridPosition currentCell)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        ArgumentNullException.ThrowIfNull(traffic);
        ValidateMapCell(currentCell, nameof(currentCell));
        if (State.ReservationShrunk)
        {
            return false;
        }

        ReservationResult reservation = ReserveTraffic(
            traffic,
            robotId,
            new[] { currentCell });

        if (!reservation.IsGranted)
        {
            return false;
        }

        State.MarkReservationShrunk();
        return true;
    }

    /// <summary>
    /// 要求交通预约已收缩到当前落脚单格；已收缩或收缩成功时返回。
    /// </summary>
    /// <remarks>
    /// 到达发布和自动执行收尾必须经过本门禁。等待另一方让路时仍持有当前格，
    /// 收缩失败意味着旧走廊没有被可靠释放，此时不能把动作标记为已经完成。
    /// </remarks>
    public void RequireReservationShrunkToCurrentCell(
        string robotId,
        ITrafficPolicy traffic,
        GridPosition currentCell)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        ArgumentNullException.ThrowIfNull(traffic);
        ValidateMapCell(currentCell, nameof(currentCell));
        if (State.ReservationShrunk)
        {
            return;
        }

        if (!TryShrinkReservationToCurrentCell(
                robotId,
                traffic,
                currentCell))
        {
            throw new InvalidOperationException(
                $"机器人 {robotId} 到达收尾时无法把预约收缩到当前格 " +
                $"({currentCell.Row}, {currentCell.Column})。");
        }
    }

    /// <summary>
    /// 完成人工直连：清除直连目标、释放走廊预约、保留落点格并发布到达结果。
    /// </summary>
    /// <returns>落点格存在并已发布到达结果时返回 true。</returns>
    public bool CompleteManualDirectArrival(
        string robotId,
        ITrafficPolicy traffic,
        GridPosition? landedCell,
        long? eventTick = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        ArgumentNullException.ThrowIfNull(traffic);
        if (landedCell is not { } arrivalCell)
        {
            ReleaseTraffic(traffic, robotId, "人工直连到达缺少落点");
            State.ClearManualDirectTarget();
            State.ClearWaiting();
            State.ClearBlockedCell();
            return false;
        }

        ValidateMapCell(arrivalCell, nameof(landedCell));
        State.EnsureCanPublishOutcome();
        ReservationResult reservation = ReserveTraffic(
            traffic,
            robotId,
            new[] { arrivalCell },
            recordWaitRelation: false);
        if (!reservation.IsGranted)
        {
            return false;
        }

        State.ClearManualDirectTarget();
        State.MarkReservationShrunk();
        State.PublishArrival(arrivalCell, eventTick);
        State.ClearWaiting();
        State.ClearBlockedCell();
        return true;
    }

    /// <summary>开始人工直连，写入当前目标；停机与运行状态由调用方决定。</summary>
    public void BeginManualDirect(WorldPosition target)
    {
        State.SetManualDirectTarget(target);
    }

    /// <summary>
    /// 为一次手动前进申请当前格与前方一格；不足一格时只续约当前格。
    /// </summary>
    public bool TryReserveManualStep(
        string robotId,
        Pose2D pose,
        GridPosition currentCell,
        double distanceMeters,
        ITrafficPolicy traffic,
        out string? blockingRobotId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        ArgumentNullException.ThrowIfNull(traffic);
        blockingRobotId = null;
        ValidatePose(pose, nameof(pose));
        ValidateMapCell(currentCell, nameof(currentCell));
        if (!double.IsFinite(distanceMeters) || distanceMeters < 0.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(distanceMeters),
                distanceMeters,
                "手动前进距离必须是非负有限数。");
        }

        if (distanceMeters < _map.CellSizeMeters)
        {
            ResetReservationToCurrentCell(
                robotId,
                currentCell,
                traffic,
                "手动前进缩短行程");
            return true;
        }

        (double dirX, double dirY) = pose.Direction;
        WorldPosition ahead = new(
            pose.XMeters + (dirX * _map.CellSizeMeters),
            pose.YMeters + (dirY * _map.CellSizeMeters));
        if (!_map.TryGetCell(ahead, out GridPosition nextCell) ||
            !_map.IsWalkable(nextCell))
        {
            ResetReservationToCurrentCell(
                robotId,
                currentCell,
                traffic,
                "手动前进前方不可通行");
            return false;
        }

        ReservationResult reservation = ReserveTraffic(
            traffic,
            robotId,
            new[] { currentCell, nextCell },
            recordWaitRelation: false);
        if (reservation.IsGranted)
        {
            return true;
        }

        ReservationResult recovery = ReserveTraffic(
            traffic,
            robotId,
            new[] { currentCell },
            recordWaitRelation: false);
        if (!recovery.IsGranted)
        {
            throw new InvalidOperationException(
                "手动前进被拒后无法恢复当前格预约。");
        }

        blockingRobotId = reservation.BlockingRobotId;
        return false;
    }

    private void ResetReservationToCurrentCell(
        string robotId,
        GridPosition currentCell,
        ITrafficPolicy traffic,
        string operation)
    {
        RequireLandingCellReservation(
            traffic,
            robotId,
            currentCell,
            operation);
    }

    /// <summary>
    /// 校验并预约一条人工直连的完整走廊。
    /// </summary>
    /// <remarks>
    /// 成功后只返回目标点并保留交通预约；调用方负责结束旧计划、写入直连目标并映射运行状态。
    /// 失败时不修改既有执行目标。
    /// </remarks>
    public bool TryReserveManualDirectMove(
        string robotId,
        Pose2D pose,
        GridPosition targetCell,
        ITrafficPolicy traffic,
        out WorldPosition target,
        out string? blockedReason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        ArgumentNullException.ThrowIfNull(traffic);
        target = default;
        blockedReason = null;
        ValidatePose(pose, nameof(pose));
        ValidateMapCell(targetCell, nameof(targetCell));

        if (!_map.IsWalkable(targetCell))
        {
            blockedReason =
                $"目标格 {targetCell.Row}行{targetCell.Column}列 不可通行";
            return false;
        }

        WorldPosition origin = new(pose.XMeters, pose.YMeters);
        if (!_map.TryGetCell(origin, out GridPosition currentCell))
        {
            blockedReason = "当前位姿在地图范围之外";
            return false;
        }

        if (currentCell == targetCell)
        {
            blockedReason = "目标即当前所在格";
            return false;
        }

        target = _map.GetCellCenter(targetCell);
        double dx = target.XMeters - pose.XMeters;
        double dy = target.YMeters - pose.YMeters;
        double distance = Math.Sqrt((dx * dx) + (dy * dy));
        if (distance < 1e-9)
        {
            blockedReason = "目标即当前位姿";
            return false;
        }

        ManualSweptRun run = _manualRunScanner.TraceRun(
            _map,
            traffic,
            origin,
            (dx / distance, dy / distance),
            distance,
            robotId);
        if (run.BlockingReason is { } reason)
        {
            blockedReason = reason;
            return false;
        }

        if (run.ReachableMeters < distance - BoundaryToleranceMeters)
        {
            blockedReason = "直线超出地图范围";
            return false;
        }

        if (run.Cells.Count > MaxManualDirectCells)
        {
            blockedReason =
                $"直线经过约 {run.Cells.Count} 格，超出直连上限 " +
                $"{MaxManualDirectCells} 格";
            return false;
        }

        ReservationResult reservation = ReserveTraffic(
            traffic,
            robotId,
            run.Cells,
            recordWaitRelation: false);
        if (reservation.IsGranted)
        {
            return true;
        }

        blockedReason = reservation.BlockingRobotId is { } blocker
            ? $"直线经过 {blocker} 占用的格"
            : "沿线通行申请被拒绝";
        return false;
    }

    internal ManualSweptRun TraceManualRun(
        WorldPosition origin,
        (double X, double Y) unitDirection,
        double maxDistanceMeters,
        string robotId,
        ITrafficPolicy traffic) =>
        TraceManualRunCore(
            origin,
            unitDirection,
            maxDistanceMeters,
            robotId,
            traffic);

    private ManualSweptRun TraceManualRunCore(
        WorldPosition origin,
        (double X, double Y) unitDirection,
        double maxDistanceMeters,
        string robotId,
        ITrafficPolicy traffic)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        ArgumentNullException.ThrowIfNull(traffic);
        if (!double.IsFinite(origin.XMeters)
            || !double.IsFinite(origin.YMeters)
            || !double.IsFinite(unitDirection.X)
            || !double.IsFinite(unitDirection.Y)
            || unitDirection is { X: 0.0, Y: 0.0 }
            || !double.IsFinite(maxDistanceMeters)
            || maxDistanceMeters < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(origin));
        }

        return _manualRunScanner.TraceRun(
            _map,
            traffic,
            origin,
            unitDirection,
            maxDistanceMeters,
            robotId);
    }

    public ExecutionCommandPlan PlanNextCommand(
        Pose2D pose,
        IReadOnlyList<GridPosition> route,
        int startIndex,
        int endIndex) =>
        _planner.PlanNextCommand(
            _map,
            pose,
            route,
            startIndex,
            endIndex);

    /// <summary>
    /// 以实际所在格同步路径游标，随后结算已完成的位移段。
    /// </summary>
    /// <returns>当前段确实处于位移阶段并完成结算时返回 true。</returns>
    public bool CompleteMovingSegment(GridPosition? actualCell)
    {
        if (!State.SegmentMoving)
        {
            return false;
        }

        if (actualCell is not { } cell ||
            State.ActivePath is not { } route ||
            State.SegmentEndIndex < State.PathIndex ||
            State.SegmentEndIndex >= route.Count ||
            route[State.SegmentEndIndex] != cell)
        {
            return false;
        }

        State.AdvanceTo(State.SegmentEndIndex);
        State.CompleteSegment();
        return true;
    }

    /// <summary>若当前段正在等待完成转向，则结算转向阶段。</summary>
    /// <returns>本次完成了转向结算时返回 true。</returns>
    public bool CompleteTurnIfNeeded()
    {
        if (!State.NeedsTurn)
        {
            return false;
        }

        State.CompleteTurn();
        return true;
    }

    /// <summary>
    /// 推进已安装活动路径的一个 SIM 拍次，完成到达、阶段结算、预约与设备提交。
    /// </summary>
    /// <remarks>
    /// 调用方只负责选择何时调用，并映射结果到运行状态、指标和业务处置。
    /// </remarks>
    public ExecutionPathStepResult AdvanceReservedPath(
        Pose2D pose,
        bool isRobotIdle,
        string robotId,
        ITrafficPolicy traffic,
        int reservationWindowCells,
        long tick,
        IReadOnlySet<GridPosition>? protectedCells = null,
        int blockedSegmentFallbackCells = 0,
        int blockedSegmentFallbackMinDistanceCells = 0,
        bool allowTrafficRequest = true,
        int maxReservationCells = 0,
        IReadOnlySet<GridPosition>? retainedReservationCells = null,
        int maxExecutionCells = 0)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        ArgumentNullException.ThrowIfNull(traffic);
        ValidatePose(pose, nameof(pose));
        if (reservationWindowCells < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(reservationWindowCells));
        }

        if (tick < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(tick));
        }

        if (blockedSegmentFallbackCells < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(blockedSegmentFallbackCells));
        }

        if (blockedSegmentFallbackMinDistanceCells < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(blockedSegmentFallbackMinDistanceCells));
        }

        if (maxReservationCells < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxReservationCells),
                maxReservationCells,
                "单次预约格数上限不能为负；0 表示不限制。");
        }

        if (State.ActivePath is not { Count: > 0 } route)
        {
            return new ExecutionPathStepResult(
                ExecutionPathStepStatus.NoActivePath);
        }

        if (!_map.TryGetCell(
                new WorldPosition(pose.XMeters, pose.YMeters),
                out GridPosition currentCell))
        {
            throw new InvalidOperationException(
                $"机器人 {robotId} 的当前位姿不在活动地图内。");
        }

        if (isRobotIdle &&
            State.PathIndex >= route.Count - 1 &&
            !State.SegmentMoving &&
            !State.NeedsTurn)
        {
            if (currentCell != route[^1])
            {
                return PathStateInconsistent(
                    $"机器人 {robotId} 的路径游标已到终点，但实际格 " +
                    $"({currentCell.Row}, {currentCell.Column}) 不是路径终点 " +
                    $"({route[^1].Row}, {route[^1].Column})。");
            }

            return CompletePathEnd(
                robotId,
                traffic,
                currentCell,
                route,
                tick);
        }

        if (!isRobotIdle)
        {
            return new ExecutionPathStepResult(
                ExecutionPathStepStatus.Executing);
        }

        bool wasMoving = State.SegmentMoving;
        if (wasMoving && !CompleteMovingSegment(currentCell))
        {
            string segmentEndDescription =
                State.SegmentEndIndex >= 0 &&
                State.SegmentEndIndex < route.Count
                    ? $"({route[State.SegmentEndIndex].Row}, " +
                      $"{route[State.SegmentEndIndex].Column})"
                    : $"无效索引 {State.SegmentEndIndex}";
            return PathStateInconsistent(
                $"机器人 {robotId} 的移动段尚未到达段终点 " +
                $"{segmentEndDescription}，实际格为 " +
                $"({currentCell.Row}, {currentCell.Column})。");
        }

        bool turnJustFinished = false;
        if (State.NeedsTurn)
        {
            if (!TryValidateCompletedTurn(
                    pose,
                    currentCell,
                    route,
                    robotId,
                    out string? turnFailureReason))
            {
                return new ExecutionPathStepResult(
                    ExecutionPathStepStatus.TurnStateInconsistent,
                    Reason: turnFailureReason,
                    FailureCode: TurnStateFailureCode);
            }

            turnJustFinished = CompleteTurnIfNeeded();
        }

        if (State.PathIndex >= route.Count - 1)
        {
            if (currentCell != route[^1])
            {
                return PathStateInconsistent(
                    $"机器人 {robotId} 的路径游标已到终点，但实际格 " +
                    $"({currentCell.Row}, {currentCell.Column}) 不是路径终点 " +
                    $"({route[^1].Row}, {route[^1].Column})。");
            }

            return CompletePathEnd(
                robotId,
                traffic,
                currentCell,
                route,
                tick);
        }

        if (!turnJustFinished)
        {
            if (!allowTrafficRequest)
            {
                return new ExecutionPathStepResult(
                    ExecutionPathStepStatus.Deferred);
            }

            SegmentReservationAttempt reservation =
                TryReserveNextSegment(
                    robotId,
                    traffic,
                    reservationWindowCells,
                    tick,
                    protectedCells,
                    blockedSegmentFallbackCells,
                    blockedSegmentFallbackMinDistanceCells,
                    maxReservationCells,
                    retainedReservationCells,
                    maxExecutionCells);
            if (!reservation.IsGranted)
            {
                return new ExecutionPathStepResult(
                    reservation.Result.Outcome switch
                    {
                        ReservationOutcome.RejectedByTimeWindowLease =>
                            ExecutionPathStepStatus
                                .TimeWindowLeaseDeferred,
                        ReservationOutcome
                            .RejectedByTrafficBatchProgression =>
                            ExecutionPathStepStatus.Deferred,
                        _ => ExecutionPathStepStatus.Waiting,
                    });
            }
        }

        if (State.SegmentPhase ==
            PathExecutionSegmentPhase.Unrequested)
        {
            return new ExecutionPathStepResult(
                ExecutionPathStepStatus.Deferred);
        }
        ExecutionCommandPlan command = PlanNextCommand(
            pose,
            route,
            State.PathIndex,
            State.SegmentEndIndex);
        DeviceCommandResult result = SubmitCommand(command);
        return result.IsAccepted
            ? new ExecutionPathStepResult(
                ExecutionPathStepStatus.Executing)
            : new ExecutionPathStepResult(
                ExecutionPathStepStatus.DeviceRejected,
                result);
    }

    /// <summary>
    /// 安装 PLAN 结果；失败时清除目标并保留分类失败原因。
    /// </summary>
    /// <returns>成功安装活动路径时返回 true。</returns>
    public bool InstallPlannedPath(PathResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (State.HasActivePath)
        {
            throw new InvalidOperationException(
                "Cannot install an initial path while an active path already exists.");
        }

        if (result.Success)
        {
            InstallExecutablePath(result.Cells);
            return true;
        }

        State.RecordFailureReason(result.FailureReason);
        ClearStagedPath();
        State.ClearGoal();
        return false;
    }

    /// <summary>安装一条可执行路径，并重置该路径对应的预约收缩状态。</summary>
    public void InstallExecutablePath(IReadOnlyList<GridPosition> cells)
    {
        ArgumentNullException.ThrowIfNull(cells);
        GridPosition[] snapshot = cells.ToArray();
        ValidateExecutablePath(snapshot, nameof(cells));
        State.Accept(snapshot);
        ClearStagedPath();
        State.ResetReservationShrink();
    }

    /// <summary>记录一次仍处于执行中的仿真拍，并清除执行重试计数。</summary>
    public void MarkExecutionTickStarted()
    {
        State.ResetExecutionRetryCount();
    }

    /// <summary>
    /// 观察阻塞格计时；非等待或无阻塞格时清除，换格时重新计时。
    /// </summary>
    public BlockedCellObservation ObserveWaitForBlockedCell(
        bool isWaiting,
        long tick)
    {
        if (tick < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(tick));
        }

        if (!isWaiting)
        {
            // 等待计时与阻塞格是一对提交事实。状态已离开 Waiting 时只清
            // BlockedCell、保留 WaitingFor/WaitingSince 会形成非法半状态。
            State.ClearWaiting();
            State.ClearBlockedCell();
            return default;
        }
        if (State.BlockedCell is not { } blockedCell)
        {
            State.ClearWaiting();
            State.ClearBlockedCell();
            return default;
        }

        State.ObserveBlockedCell(blockedCell, tick);
        return new BlockedCellObservation(
            HasBlockedCell: true,
            blockedCell,
            State.BlockedSinceTick);
    }

    /// <summary>清除当前阻塞格计时。</summary>
    public void ClearBlockedCellObservation()
    {
        State.ClearBlockedCell();
    }

    /// <summary>检查事件驱动重规划是否满足冷却。</summary>
    public bool CanEventReplan(long tick, int cooldownTicks) =>
        State.CanEventReplan(tick, cooldownTicks);

    internal bool CanEventReplan(
        long tick,
        int cooldownTicks,
        int maxEventReplansPerGoal) =>
        State.CanEventReplan(
            tick,
            cooldownTicks,
            maxEventReplansPerGoal);

    /// <summary>记录一次事件驱动重规划。</summary>
    public void MarkEventReplan(long tick) =>
        State.MarkEventReplan(tick);

    internal void MarkEventReplanEvaluation(long tick) =>
        State.MarkEventReplanEvaluation(tick);

    /// <summary>开始一次自动执行重试，清除旧结果/阻塞观察并增加重试计数。</summary>
    public void BeginAutomaticExecutionRetry()
    {
        State.ClearOutcome();
        State.ClearWaiting();
        State.ClearBlockedCell();
        State.IncrementExecutionRetryCount();
    }

    /// <summary>
    /// 开始一次死锁恢复失败后的新重试周期。
    /// </summary>
    /// <remarks>
    /// 调度状态会从失败态回到申请预约，旧 <c>Failed</c> 结果不再描述当前执行意图。
    /// 若只改调度状态而保留旧结果，不变量监督器会正确报告
    /// <c>INV-SIM-DISPATCH-EXEC-CONSISTENCY</c>。
    /// </remarks>
    public void BeginAutomaticDeadlockRetry()
    {
        State.ClearOutcome();
        State.ClearWaiting();
        State.ClearBlockedCell();
    }

    /// <summary>
    /// 按冷却与次数门禁开始一次自动执行重试。
    /// </summary>
    /// <returns>
    /// 冷却被禁用、达到重试上限或尚未到达最早重试 tick 时返回 false，
    /// 且不修改结果、阻塞观察或重试计数。
    /// </returns>
    public bool TryBeginAutomaticExecutionRetry(
        long currentTick,
        int cooldownTicks,
        int maxAttempts)
    {
        if (currentTick < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(currentTick),
                currentTick,
                "当前 tick 不能为负。");
        }

        if (maxAttempts < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxAttempts),
                maxAttempts,
                "执行重试上限不能为负。");
        }

        if (cooldownTicks <= 0
            || State.ExecutionRetryCount >= maxAttempts
            || currentTick < State.ExecutionRetryNotBeforeTick)
        {
            return false;
        }

        BeginAutomaticExecutionRetry();
        return true;
    }

    /// <summary>记录最近一次执行失败分类，不改变重试计数、路径或结果。</summary>
    public void RecordFailureReason(PathFailureReason reason)
    {
        State.RecordFailureReason(reason);
    }

    /// <summary>
    /// 完成一次手动前进续约：更新已预约远端并清除预约收缩标记。
    /// </summary>
    public void CompleteManualForwardRenewal(ManualForwardRunState run)
    {
        State.UpdateManualForwardRun(run);
        State.ClearWaiting();
        State.ResetReservationShrink();
    }

    /// <summary>
    /// 记录手动前进被挡的直接阻塞方，但不启动自动等待计时。
    /// </summary>
    public void RecordManualForwardBlocked(string? blockingRobotId)
    {
        State.RecordWaitingFor(blockingRobotId);
    }

    /// <summary>开始一条手动前进运行描述。</summary>
    public void BeginManualForwardRun(ManualForwardRunState run)
    {
        State.BeginManualForwardRun(run);
    }

    /// <summary>把活动手动前进描述的远端重定位到新的起点格。</summary>
    public bool RebaseManualForwardRun(GridPosition endCell)
    {
        if (State.ManualForwardRun is not { } run)
        {
            return false;
        }

        State.UpdateManualForwardRun(run with { EndCell = endCell });
        return true;
    }

    /// <summary>清除活动手动前进运行描述。</summary>
    public bool ClearManualForwardRun()
    {
        if (State.ManualForwardRun is null)
        {
            return false;
        }

        State.ClearManualForwardRun();
        return true;
    }

    public void TrackManualTurnStart(double startRadians)
    {
        State.TrackManualTurnStart(startRadians);
    }

    public bool TryGetManualTurnStart(out double startRadians)
    {
        return State.TryGetManualTurnStart(out startRadians);
    }

    public void ClearManualTurnStart()
    {
        State.ClearManualTurnStart();
    }

    /// <summary>
    /// 捕获自动路径执行检查点；物理运动进度由同一机器人现场另行保存。
    /// </summary>
    /// <remarks>
    /// 人工直连、安全的手动前进窗口、死锁退让和活动手动转向均可保存。
    /// 活动手动转向没有可跨进程恢复的按键保持语义，恢复方必须安全停车。
    /// </remarks>
    public PathExecutionCheckpoint CaptureCheckpoint(
        GridPosition currentCell)
    {
        ValidateMapCell(currentCell, nameof(currentCell));
        PathExecutionCheckpoint checkpoint =
            State.CaptureCheckpoint();
        ValidateCheckpointPath(checkpoint, currentCell);
        return checkpoint;
    }

    /// <summary>
    /// 把执行检查点恢复到当前空执行控制器。
    /// </summary>
    /// <remarks>
    /// 调用方必须先把机器人物理状态和交通预约恢复到候选场景；恢复后
    /// 首个推进拍继续消费已恢复的段阶段或受控重新申请下一段。
    /// </remarks>
    internal void RestoreCheckpoint(
        PathExecutionCheckpoint checkpoint,
        GridPosition currentCell,
        long currentTick)
    {
        ValidateCheckpointRestore(
            checkpoint,
            currentCell,
            currentTick);
        State.RestoreCheckpoint(checkpoint);
    }

    internal void ValidateCheckpointRestore(
        PathExecutionCheckpoint checkpoint,
        GridPosition currentCell,
        long currentTick)
    {
        ArgumentNullException.ThrowIfNull(checkpoint);
        ValidateMapCell(currentCell, nameof(currentCell));
        if (currentTick < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(currentTick),
                "当前 tick 不能为负。");
        }

        PathExecutionCheckpoint current =
            State.CaptureCheckpoint();
        if (_preparedPath is not null
            || current.HasActivePath
            || current.GoalCell != checkpoint.GoalCell
            || current.ManualForwardRun is not null
            || current.ManualDirectTarget is not null
            || current.ManualTurnStartRadians is not null
            || current.DeadlockRetreat is not null
            || current.LastOutcome is not null
            || current.OutcomeSequence != 0
            || checkpoint.WaitingSinceTick > currentTick
            || checkpoint.BlockedSinceTick > currentTick
            || checkpoint.GoalCell is { } goal
                && !_map.IsWalkable(goal)
            || checkpoint.BlockedCell is { } blocked
                && !_map.IsWalkable(blocked)
            || checkpoint.ManualDirectTarget is { } directTarget
                && (!_map.TryGetCell(directTarget, out GridPosition directCell)
                    || !_map.IsWalkable(directCell))
            || checkpoint.ManualForwardRun is { } manualForward
                && !_map.IsWalkable(manualForward.EndCell)
            || checkpoint.DeadlockRetreat is { } retreat
                && (!_map.IsWalkable(retreat.Target)
                    || retreat.Step is { } retreatStep
                        && !_map.IsWalkable(retreatStep))
            || checkpoint.LastOutcome?.Cell is { } outcomeCell
                && !_map.IsWalkable(outcomeCell))
        {
            throw new InvalidOperationException(
                "目标执行控制器不是空现场，或执行检查点包含非空候选执行器/越界现场。");
        }

        ValidateCheckpointPath(checkpoint, currentCell);
    }

    private void ValidateCheckpointPath(
        PathExecutionCheckpoint checkpoint,
        GridPosition currentCell)
    {
        if (!checkpoint.HasActivePath)
        {
            return;
        }

        ValidateExecutablePath(
            checkpoint.ActivePath,
            nameof(checkpoint));
        if (checkpoint.ActivePath[checkpoint.PathIndex] == currentCell)
        {
            return;
        }

        if (checkpoint.SegmentPhase !=
                PathExecutionSegmentPhase.Moving
            || checkpoint.SegmentEndIndex
                <= checkpoint.PathIndex
            || checkpoint.SegmentEndIndex >=
                checkpoint.ActivePath.Count)
        {
            throw new InvalidOperationException(
                "执行检查点的路径游标与机器人当前格不一致。");
        }

        bool withinMovingSegment = false;
        for (int index = checkpoint.PathIndex + 1;
             index <= checkpoint.SegmentEndIndex;
             index++)
        {
            if (checkpoint.ActivePath[index] == currentCell)
            {
                withinMovingSegment = true;
                break;
            }
        }

        if (!withinMovingSegment)
        {
            throw new InvalidOperationException(
                "执行检查点的机器人当前格不在正在执行的位移段内。");
        }
    }

    /// <summary>记录全局交通调度开始暂缓新增预约的 tick。</summary>
    public void MarkTrafficSchedulingDeferred(long tick) =>
        State.MarkTrafficSchedulingDeferred(tick);

    /// <summary>清除全局交通调度暂缓计时。</summary>
    public void ClearTrafficSchedulingDefer() =>
        State.ClearTrafficSchedulingDefer();

    /// <summary>全局交通调度连续暂缓新增预约的起始 tick；−1 表示未被暂缓。</summary>
    public long TrafficSchedulingDeferSinceTick =>
        State.TrafficSchedulingDeferSinceTick;

    /// <summary>记录手动前进已经发出零值停止命令。</summary>
    public bool MarkManualForwardStopRequested()
    {
        if (State.ManualForwardRun is not { } run || run.StopRequested)
        {
            return false;
        }

        State.UpdateManualForwardRun(run with { StopRequested = true });
        return true;
    }

    /// <summary>更新仍存在的手动前进运行描述。</summary>
    public bool UpdateManualForwardRun(ManualForwardRunState run)
    {
        if (State.ManualForwardRun is null)
        {
            return false;
        }

        State.UpdateManualForwardRun(run);
        return true;
    }

    /// <summary>记录操作者已经松开手动前进键。</summary>
    public bool MarkManualForwardReleaseRequested()
    {
        if (State.ManualForwardRun is not { } run || run.ReleaseRequested)
        {
            return false;
        }

        State.UpdateManualForwardRun(run with
        {
            ReleaseRequested = true,
            StopRequested = true,
        });
        return true;
    }

    /// <summary>
    /// 在机器人空闲、无活动路径且已到目标时发布到达结果。
    /// </summary>
    public bool TryPublishArrivalAtGoal(
        GridPosition currentCell,
        bool robotIsIdle,
        long? eventTick = null)
    {
        ValidateMapCell(currentCell, nameof(currentCell));
        if (!robotIsIdle ||
            State.HasActivePath ||
            State.GoalCell != currentCell)
        {
            return false;
        }

        if (!HasPublishedArrivalAt(currentCell))
        {
            State.EnsureCanPublishOutcome();
            State.PublishArrival(currentCell, eventTick);
        }

        State.ClearWaiting();
        State.ClearBlockedCell();
        return true;
    }

    /// <summary>当前是否存在自动执行目标。</summary>
    public bool HasGoal =>
        State.GoalCell is not null;

    /// <summary>读取当前自动执行目标。</summary>
    public bool TryGetGoal(out GridPosition goal)
    {
        if (State.GoalCell is { } currentGoal)
        {
            goal = currentGoal;
            return true;
        }

        goal = default;
        return false;
    }

    /// <summary>当前是否存在可执行的活动路径。</summary>
    public bool HasActivePath =>
        State.HasActivePath;

    /// <summary>活动路径单调版本；没有活动路径时保留最近版本。</summary>
    internal long PathRevision =>
        State.PathRevision;

    /// <summary>当前同向段生命周期阶段，供只读实验观测使用。</summary>
    internal PathExecutionSegmentPhase SegmentPhase =>
        State.SegmentPhase;

    /// <summary>读取活动路径及其当前游标。</summary>
    public bool TryGetActivePath(
        out IReadOnlyList<GridPosition> path,
        out int pathIndex)
    {
        if (State.ActivePath is { Count: > 0 } activePath)
        {
            path = activePath;
            pathIndex = State.PathIndex;
            return true;
        }

        path = Array.Empty<GridPosition>();
        pathIndex = -1;
        return false;
    }

    /// <summary>从当前游标到路径末端仍需经过的格数。</summary>
    public int RemainingPathCellCount
    {
        get
        {
            if (!TryGetActivePath(out IReadOnlyList<GridPosition> path, out int index))
            {
                return 0;
            }

            int current = Math.Clamp(index, 0, path.Count - 1);
            return Math.Max(0, path.Count - 1 - current);
        }
    }

    /// <summary>复制当前游标起的剩余路径，供快照和诊断使用。</summary>
    public IReadOnlyList<GridPosition> GetRemainingPathCopy()
    {
        if (!TryGetActivePath(out IReadOnlyList<GridPosition> path, out int index) ||
            index >= path.Count - 1)
        {
            return Array.Empty<GridPosition>();
        }

        int start = Math.Clamp(index, 0, path.Count - 1);
        var remaining = new GridPosition[path.Count - start];
        for (int i = start; i < path.Count; i++)
        {
            remaining[i - start] = path[i];
        }

        return Array.AsReadOnly(remaining);
    }

    /// <summary>读取当前等待归因；只有阻塞方或计时存在时返回 true。</summary>
    /// <remarks>
    /// 手动被挡可以只记录阻塞方而不启动自动等待计时，此时 <see cref="ExecutionWaitObservation.SinceTick"/> 为 -1。
    /// </remarks>
    public bool TryGetWaiting(out ExecutionWaitObservation observation)
    {
        if (State.WaitingForRobotId is null &&
            State.WaitingSinceTick < 0)
        {
            observation = default;
            return false;
        }

        observation = new ExecutionWaitObservation(
            State.WaitingForRobotId,
            State.WaitingSinceTick);
        return true;
    }

    /// <summary>读取当前持续阻塞格与起始 tick；未记录阻塞格时返回 false。</summary>
    public bool TryGetBlockedCell(out BlockedCellObservation observation)
    {
        if (State.BlockedCell is not { } blockedCell ||
            State.BlockedSinceTick < 0)
        {
            observation = default;
            return false;
        }

        observation = new BlockedCellObservation(
            HasBlockedCell: true,
            blockedCell,
            State.BlockedSinceTick);
        return true;
    }

    /// <summary>
    /// 确认一次被挡申请仍是当前活动路径的等待前缀，供物理后交接判断请求是否过期。
    /// 本方法只读取执行状态，不授予或修改任何交通预约。
    /// </summary>
    public bool IsCurrentWaitingTrafficRequest(
        string blockingRobotId,
        GridPosition blockingCell,
        IReadOnlyList<GridPosition> segment)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(blockingRobotId);
        ArgumentNullException.ThrowIfNull(segment);
        if (segment.Count == 0
            || State.ActivePath is not { } route
            || !string.Equals(
                State.WaitingForRobotId,
                blockingRobotId,
                StringComparison.Ordinal)
            || State.BlockedCell != blockingCell
            || State.PathIndex < 0
            || State.PathIndex + segment.Count > route.Count)
        {
            return false;
        }
        for (int offset = 0; offset < segment.Count; offset++)
        {
            if (route[State.PathIndex + offset] != segment[offset])
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>读取人工直连目标；当前不是直连状态时返回 false。</summary>
    public bool TryGetManualDirectTarget(out WorldPosition target)
    {
        if (State.ManualDirectTarget is { } currentTarget)
        {
            target = currentTarget;
            return true;
        }

        target = default;
        return false;
    }

    /// <summary>读取当前执行重试次数与最早重试 tick。</summary>
    public ExecutionRetryObservation RetryObservation =>
        new(
            State.ExecutionRetryCount,
            State.ExecutionRetryNotBeforeTick);

    /// <summary>读取事件重规划计数与最近一次记账 tick。</summary>
    public EventReplanObservation EventReplanObservation =>
        new(
            State.EventReplanCount,
            State.LastEventReplanTick);

    /// <summary>读取最近一次已发布的执行结果；尚无结果时返回 false。</summary>
    public bool TryGetExecutionOutcome(out PathExecutionOutcome? outcome)
    {
        if (State.LastOutcome is { } currentOutcome)
        {
            outcome = currentOutcome;
            return true;
        }

        outcome = null;
        return false;
    }

    /// <summary>当前是否存在手动前进运行描述。</summary>
    public bool HasManualForwardRun =>
        State.ManualForwardRun is not null;

    /// <summary>当前是否存在仍在请求续约的正前视窗口。</summary>
    public bool HasManualForwardLookahead =>
        State.ManualForwardRun is { LookaheadMeters: > 0.0 };

    /// <summary>读取当前手动前进运行描述。</summary>
    public bool TryGetManualForwardRun(out ManualForwardRunState run)
    {
        run = State.ManualForwardRun ?? default;
        return State.ManualForwardRun is not null;
    }

    /// <summary>当前是否存在活动死锁退让。</summary>
    public bool HasDeadlockRetreat =>
        State.DeadlockRetreat is not null;

    /// <summary>读取当前死锁退让。</summary>
    public bool TryGetDeadlockRetreat(out DeadlockRetreatState retreat)
    {
        retreat = State.DeadlockRetreat ?? default;
        return State.DeadlockRetreat is not null;
    }

    /// <summary>到达收尾后是否已将预约收缩到当前格。</summary>
    public bool IsReservationShrunk =>
        State.ReservationShrunk;

    /// <summary>更新活动手动前视窗口；没有活动运行时返回 false。</summary>
    public bool SetManualForwardLookahead(double lookaheadMeters)
    {
        if (!double.IsFinite(lookaheadMeters) || lookaheadMeters < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(lookaheadMeters));
        }

        if (State.ManualForwardRun is not { } run)
        {
            return false;
        }

        State.UpdateManualForwardRun(
            run with { LookaheadMeters = lookaheadMeters });
        return true;
    }

    /// <summary>释放正前视窗口，仅停止后续续约。</summary>
    public bool ReleaseManualForwardLookahead()
    {
        if (State.ManualForwardRun is not { LookaheadMeters: > 0.0 } run)
        {
            return false;
        }

        State.UpdateManualForwardRun(
            run with { LookaheadMeters = 0.0 });
        return true;
    }

    /// <summary>清除任意现有前视窗口，包括已经为零的窗口。</summary>
    public bool ClearManualForwardLookahead()
    {
        if (State.ManualForwardRun is not { } run)
        {
            return false;
        }

        State.UpdateManualForwardRun(
            run with { LookaheadMeters = 0.0 });
        return true;
    }

    /// <summary>
    /// 在机器人已经停稳或待执行位移被取消后，完成手动前进释放收尾。
    /// </summary>
    /// <returns>手动运行存在、预约已收缩到当前格且运行描述已清除时返回 true。</returns>
    /// <remarks>
    /// 预约收缩失败时不提前清除窗口或运行描述，让调用方保留可重试状态并显式报告失败。
    /// 本方法不发布到达或取消结果：释放按键可能发生在动作自然完成前后，二者都只表示
    /// 手动前进意图结束，不应伪造任务级执行终态。
    /// </remarks>
    public bool CompleteManualForwardRelease(
        string robotId,
        ITrafficPolicy traffic,
        GridPosition? currentCell)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        ArgumentNullException.ThrowIfNull(traffic);
        if (State.ManualForwardRun is null)
        {
            return false;
        }

        if (!State.ReservationShrunk)
        {
            if (currentCell is not { } parkedCell)
            {
                return false;
            }

            ValidateMapCell(parkedCell, nameof(currentCell));
            ReservationResult reservation = ReserveTraffic(
                traffic,
                robotId,
                new[] { parkedCell },
                recordWaitRelation: false);
            if (!reservation.IsGranted)
            {
                return false;
            }

            State.MarkReservationShrunk();
        }

        State.ClearWaiting();
        State.ClearManualForwardRun();
        return true;
    }

    private ExecutionPathStepResult CompleteArrival(
        string robotId,
        ITrafficPolicy traffic,
        GridPosition currentCell,
        long? eventTick)
    {
        State.EnsureCanPublishOutcome();
        RequireReservationShrunkToCurrentCell(
            robotId,
            traffic,
            currentCell);
        if (!HasPublishedArrivalAt(currentCell))
        {
            State.PublishArrival(currentCell, eventTick);
        }

        State.ClearWaiting();
        State.ClearBlockedCell();
        State.Clear();
        return new ExecutionPathStepResult(
            ExecutionPathStepStatus.Arrived);
    }

    private ExecutionPathStepResult CompletePathEnd(
        string robotId,
        ITrafficPolicy traffic,
        GridPosition currentCell,
        IReadOnlyList<GridPosition> route,
        long tick)
    {
        if (State.GoalCell is { } goal && route[^1] != goal)
        {
            RequireReservationShrunkToCurrentCell(
                robotId,
                traffic,
                currentCell);
            State.Clear();
            return new ExecutionPathStepResult(
                ExecutionPathStepStatus.PrefixReached);
        }

        return CompleteArrival(
            robotId,
            traffic,
            currentCell,
            tick);
    }

    private static ExecutionPathStepResult PathStateInconsistent(string reason) =>
        new(
            ExecutionPathStepStatus.PathInconsistent,
            Reason: reason,
            FailureCode: PathStateFailureCode);

    private bool TryValidateCompletedTurn(
        Pose2D pose,
        GridPosition currentCell,
        IReadOnlyList<GridPosition> route,
        string robotId,
        out string? reason)
    {
        int nextIndex = State.PathIndex + 1;
        if (State.SegmentEndIndex <= State.PathIndex ||
            nextIndex >= route.Count)
        {
            reason =
                $"机器人 {robotId} 的转向段没有可校验的后续路径格。";
            return false;
        }

        if (route[State.PathIndex] != currentCell)
        {
            reason =
                $"机器人 {robotId} 的转向段起点 " +
                $"({route[State.PathIndex].Row}, " +
                $"{route[State.PathIndex].Column}) 与实际格 " +
                $"({currentCell.Row}, {currentCell.Column}) 不一致。";
            return false;
        }

        WorldPosition from = _map.GetCellCenter(route[State.PathIndex]);
        WorldPosition to = _map.GetCellCenter(route[nextIndex]);
        double desiredHeading = Math.Atan2(
            to.YMeters - from.YMeters,
            to.XMeters - from.XMeters);
        double headingError = Math.Abs(
            Pose2D.ShortestDeltaRadians(
                pose.ThetaRadians,
                desiredHeading));
        if (headingError > TurnCompletionToleranceRadians)
        {
            reason =
                $"机器人 {robotId} 的转向完成后实际朝向 " +
                $"{Pose2D.ToNormalizedDegrees(pose.ThetaRadians):0.0}° " +
                $"与路径方向 {Pose2D.ToNormalizedDegrees(desiredHeading):0.0}° " +
                $"相差 {headingError * 180.0 / Math.PI:0.0}°。";
            return false;
        }

        reason = null;
        return true;
    }

    private bool HasPublishedArrivalAt(GridPosition cell) =>
        State.LastOutcome is
        {
            Kind: PathExecutionOutcomeKind.Arrived,
            Cell: { } outcomeCell,
        } &&
        outcomeCell == cell;

    internal static void ValidateFailureOutcome(
        string code,
        string? detail) =>
        PathExecutionState.ValidateFailureOutcome(code, detail);

    /// <summary>向本机器人设备端口提交一条底层命令。</summary>
    public DeviceCommandResult SubmitCommand(RobotCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        IRobotDevicePort devicePort = _devicePort ??
            throw new InvalidOperationException(
                "This execution controller has no device port.");
        try
        {
            DeviceCommandResult result = devicePort.TrySubmit(command);
            if (!Enum.IsDefined(result.Acceptance))
            {
                return new DeviceCommandResult(
                    DeviceCommandAcceptance.Unresponsive,
                    $"设备端口返回未定义结果 {(int)result.Acceptance}。");
            }

            return new DeviceCommandResult(
                result.Acceptance,
                DeviceResultNormalization.NormalizeReason(result.Reason));
        }
        catch (Exception ex)
        {
            return new DeviceCommandResult(
                DeviceCommandAcceptance.Unresponsive,
                DeviceResultNormalization.NormalizeReason(
                    $"设备端口执行失败：{ex.GetType().Name}: {ex.Message}"));
        }
    }

    /// <summary>
    /// 提交规划动作；设备接受后在同一调用内推进段阶段，拒绝时保持段阶段不变。
    /// </summary>
    public DeviceCommandResult SubmitCommand(ExecutionCommandPlan command)
    {
        ValidateCommandPlan(command);
        ValidateAcceptedCommandTransition(command);
        DeviceCommandResult result = SubmitCommand(command.Command);
        if (result.IsAccepted)
        {
            ApplyAcceptedCommand(command);
        }

        return result;
    }

    /// <summary>
    /// 收敛一次执行失败：释放路径预约，仅保留当前落脚格，并发布稳定失败结果。
    /// </summary>
    /// <remarks>
    /// 调用方负责安全停机、运行状态、失败计数和业务处置。停机前应已通过同一单格
    /// 换约保证落脚格；本方法会再次幂等确认，交通失败时不发布失败结果或清理执行状态。
    /// </remarks>
    public void FailExecution(
        string robotId,
        ITrafficPolicy traffic,
        GridPosition? currentCell,
        string code,
        string? detail,
        long retryNotBeforeTick,
        long? eventTick = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        ArgumentNullException.ThrowIfNull(traffic);
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        if (retryNotBeforeTick < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(retryNotBeforeTick));
        }

        PathExecutionState.ValidateFailureOutcome(code, detail);
        State.EnsureCanPublishOutcome();
        if (currentCell is { } failureCell)
        {
            ValidateMapCell(failureCell, nameof(currentCell));
        }

        if (currentCell is { } parked)
        {
            RequireLandingCellReservation(
                traffic,
                robotId,
                parked,
                "执行失败收尾");
        }
        else
        {
            ReleaseTraffic(traffic, robotId, "执行失败收尾");
        }

        State.ClearWaiting();
        State.ClearBlockedCell();
        State.Clear();
        ClearStagedPath();
        State.ClearDeadlockRetreat();
        State.PublishFailure(
            code,
            detail ?? code,
            currentCell,
            eventTick);
        State.ResetReservationShrink();
        State.ClearManualForwardRun();
        State.ClearManualDirectTarget();
        State.ClearManualTurnStart();
        State.DeferExecutionRetryUntil(retryNotBeforeTick);
    }

    /// <summary>
    /// 收敛普通手动命令拒绝：清除手动/等待/路径意图并发布可观测拒绝结果。
    /// </summary>
    /// <remarks>
    /// 调用方负责停机、稳定码映射和交通预约重占；本方法不改变运行状态。
    /// </remarks>
    public void RejectManualCommand(
        string code,
        string? detail,
        GridPosition? cell,
        long? eventTick = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        if (cell is { } rejectionCell)
        {
            ValidateMapCell(rejectionCell, nameof(cell));
        }

        string rejectionDetail = detail ?? "设备拒绝手动指令。";
        PathExecutionState.ValidateFailureOutcome(code, rejectionDetail);
        State.EnsureCanPublishOutcome();
        ClearStagedPath();
        State.ClearDeadlockRetreat();
        State.ClearManualForwardRun();
        State.ClearManualDirectTarget();
        State.ClearManualTurnStart();
        State.ClearWaiting();
        State.ClearBlockedCell();
        State.Clear();
        State.PublishRejection(
            code,
            rejectionDetail,
            cell,
            eventTick);
        State.ResetReservationShrink();
    }

    /// <summary>
    /// 收敛死锁恢复失败：作废旧路径与退让/等待/人工意图并发布失败结果。
    /// </summary>
    /// <remarks>
    /// 调用方负责停机、交通预约重占、运行状态与死锁重试冷却。
    /// 阻塞格计时保持原语义，由后续监督阶段清除。
    /// </remarks>
    public void FailDeadlockRecovery(
        string code,
        string? detail,
        GridPosition? cell,
        long? eventTick = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        if (cell is { } failureCell)
        {
            ValidateMapCell(failureCell, nameof(cell));
        }

        PathExecutionState.ValidateFailureOutcome(code, detail);
        State.EnsureCanPublishOutcome();
        ClearStagedPath();
        State.ClearDeadlockRetreat();
        State.ClearWaiting();
        State.Clear();
        State.PublishFailure(
            code,
            detail ?? code,
            cell,
            eventTick);
        State.ResetReservationShrink();
        State.ClearManualForwardRun();
        State.ClearManualDirectTarget();
        State.ClearManualTurnStart();
    }

    /// <summary>
    /// 完成一次死锁退让：清除退让/等待/段状态，并按是否需要重规划决定保留或作废路径。
    /// </summary>
    /// <remarks>
    /// 交通预约收缩、死锁冷却和运行状态仍由 Fleet 决定。
    /// </remarks>
    public void CompleteDeadlockRetreat(DeadlockRetreatState retreat)
    {
        ValidateMapCell(retreat.Target, nameof(retreat));
        if (retreat.Step is { } step)
        {
            ValidateMapCell(step, nameof(retreat));
        }

        if (State.DeadlockRetreat is not { } activeRetreat ||
            activeRetreat != retreat)
        {
            throw new InvalidOperationException(
                "退让完成提交与当前活动退让不一致。");
        }

        int targetIndex = -1;
        IReadOnlyList<GridPosition>? route = null;
        if (!retreat.RequiresReplan)
        {
            route = State.ActivePath ??
                throw new InvalidOperationException(
                    "无需重规划的死锁退让完成要求存在活动路径。");
            targetIndex = FindCellIndex(route, retreat.Target);
            if (targetIndex < 0)
            {
                throw new InvalidOperationException(
                    $"死锁退让目标 ({retreat.Target.Row}, {retreat.Target.Column}) " +
                    "不在当前活动路径中。");
            }

            if (targetIndex > State.PathIndex)
            {
                throw new InvalidOperationException(
                    "死锁退让目标不能位于当前路径游标前方。");
            }
        }

        State.ClearDeadlockRetreat();
        State.ResetSegment();
        State.ClearWaiting();
        State.ClearBlockedCell();

        if (retreat.RequiresReplan)
        {
            ClearStagedPath();
            State.Clear();
            State.ResetReservationShrink();
            return;
        }

        State.RewindTo(targetIndex);
    }

    private static int FindCellIndex(
        IReadOnlyList<GridPosition> route,
        GridPosition target)
    {
        for (int index = 0; index < route.Count; index++)
        {
            if (route[index] == target)
            {
                return index;
            }
        }

        return -1;
    }

    /// <summary>放弃当前死锁退让意图，保留路径和等待状态供下一拍重新决策。</summary>
    public void AbortDeadlockRetreat()
    {
        State.ClearDeadlockRetreat();
    }

    /// <summary>
    /// 放弃退让时按实际落点重新对齐路径，避免部分退让后仍从旧游标申请通行。
    /// </summary>
    public void AbortDeadlockRetreat(GridPosition currentCell)
    {
        ValidateMapCell(currentCell, nameof(currentCell));
        State.ClearDeadlockRetreat();
        if (State.ActivePath is { } route)
        {
            int currentIndex = FindCellIndex(route, currentCell);
            if (currentIndex >= 0 && currentIndex <= State.PathIndex)
            {
                State.RewindTo(currentIndex);
                State.ResetSegment();
            }
            else
            {
                ClearStagedPath();
                State.Clear();
                State.ResetReservationShrink();
            }
        }

        State.ClearWaiting();
        State.ClearBlockedCell();
    }

    /// <summary>
    /// 开始一次死锁退让；已有活动退让时拒绝重复开始，并保留原意图。
    /// </summary>
    public bool TryBeginDeadlockRetreat(DeadlockRetreatState retreat)
    {
        if (State.DeadlockRetreat is not null)
        {
            return false;
        }

        ValidateMapCell(retreat.Target, nameof(retreat));
        if (retreat.Step is { } step)
        {
            ValidateMapCell(step, nameof(retreat));
        }

        State.BeginDeadlockRetreat(retreat);
        // 受害者一旦进入主动退让，原等待关系已由退让决策终结；
        // 原因由 retreat.SelectionReason 保留，不能继续沿用等待/阻塞计时。
        State.ClearWaiting();
        State.ClearBlockedCell();
        return true;
    }

    /// <summary>
    /// 解析当前退让及其下一步；显式首步优先，否则从活动路径推导前一格。
    /// </summary>
    public bool TryResolveDeadlockRetreatStep(
        GridPosition currentCell,
        out DeadlockRetreatState retreat,
        out GridPosition step)
    {
        retreat = default;
        step = default;
        ValidateMapCell(currentCell, nameof(currentCell));
        if (State.DeadlockRetreat is not { } activeRetreat)
        {
            return false;
        }

        retreat = activeRetreat;
        if (currentCell == activeRetreat.Target)
        {
            step = currentCell;
            return true;
        }

        if (State.ActivePath is not { } route)
        {
            retreat = default;
            return false;
        }

        step = activeRetreat.Step is { } explicitStep &&
               currentCell != explicitStep
            ? explicitStep
            : FindPreviousCellOnRoute(route, currentCell) ??
              activeRetreat.Target;
        long distance =
            Math.Abs((long)currentCell.Row - step.Row) +
            Math.Abs((long)currentCell.Column - step.Column);
        if (!_map.IsWithinBounds(step) ||
            !_map.IsWalkable(step) ||
            distance != 1)
        {
            retreat = default;
            step = default;
            return false;
        }

        return true;
    }

    private static GridPosition? FindPreviousCellOnRoute(
        IReadOnlyList<GridPosition> route,
        GridPosition cell)
    {
        for (int i = 1; i < route.Count; i++)
        {
            if (route[i] == cell)
            {
                return route[i - 1];
            }
        }

        return null;
    }

    /// <summary>设备接受动作后，按规划结果推进同一段的显式阶段。</summary>
    public void ApplyAcceptedCommand(ExecutionCommandPlan command)
    {
        ValidateCommandPlan(command);
        ValidateAcceptedCommandTransition(command);
        if (command.NeedsTurn)
        {
            State.MarkTurning();
            return;
        }

        if (command.SegmentMoving)
        {
            State.MarkMoving();
        }
    }

    private void ValidateAcceptedCommandTransition(
        ExecutionCommandPlan command)
    {
        if (State.SegmentPhase != PathExecutionSegmentPhase.Granted)
        {
            throw new InvalidOperationException(
                command.NeedsTurn
                    ? "执行转向要求当前段处于 Granted 阶段。"
                    : "执行位移要求当前段处于 Granted 阶段。");
        }
    }

    private static void ValidateCommandPlan(ExecutionCommandPlan command)
    {
        if (command.Command is null
            || command.NeedsTurn == command.SegmentMoving)
        {
            throw new ArgumentException(
                "执行命令计划必须且只能标记转向或位移之一。",
                nameof(command));
        }

        bool commandMatchesPhase =
            command.Command is RobotCommand.Turn && command.NeedsTurn
            || command.Command is RobotCommand.Move && command.SegmentMoving;
        if (!commandMatchesPhase)
        {
            throw new ArgumentException(
                "执行命令类型与计划阶段不匹配。",
                nameof(command));
        }

        bool commandAdvancesSegment = command.Command switch
        {
            RobotCommand.Turn { AngleDegrees: 0.0 } => false,
            RobotCommand.Turn => true,
            RobotCommand.Move { DistanceMeters: > 0.0 } => true,
            _ => false,
        };
        if (!commandAdvancesSegment)
        {
            throw new ArgumentException(
                "执行计划不能把零值停止命令当作段推进动作。",
                nameof(command));
        }
    }

    /// <summary>
    /// 为新的自动目标清理旧执行意图，保留交通预留给调用方判定。
    /// </summary>
    /// <remarks>
    /// 阻塞格计时保持原语义：若下一拍不再等待，由阻塞看门狗清除。
    /// </remarks>
    public void ResetForAutomaticGoal(GridPosition goal)
    {
        ClearStagedPath();
        State.AssignGoal(goal);
        State.Clear();
        State.ClearOutcome();
        State.ClearWaiting();
        State.ResetExecutionRetryCount();
        State.ClearExecutionRetryDeferral();
        State.ClearDeadlockRetreat();
        State.ResetReservationShrink();
        State.ClearManualForwardRun();
        State.ClearManualDirectTarget();
        State.ClearManualTurnStart();
    }

    /// <summary>
    /// TASK 已改派时释放旧自动目标；保留失败状态与最近失败结果，
    /// 不改变交通预约、机器人动作或运行状态。
    /// </summary>
    public void ReleaseGoalForTaskReassignment()
    {
        ClearStagedPath();
        State.ClearGoal();
        State.Clear();
        State.ClearWaiting();
        State.ClearBlockedCell();
        State.ClearDeadlockRetreat();
        State.ResetReservationShrink();
        State.ClearManualForwardRun();
        State.ClearManualDirectTarget();
        State.ClearManualTurnStart();
    }

    /// <summary>
    /// 丢弃自动/人工执行意图，供人工接管前使用。
    /// </summary>
    /// <remarks>
    /// 不发布取消结果，也不改动交通预约、机器人位姿或运行状态。
    /// </remarks>
    public void ResetForManualTakeover()
    {
        ClearStagedPath();
        State.ClearGoal();
        State.Clear();
        State.ClearOutcome();
        State.ClearWaiting();
        State.ClearBlockedCell();
        State.ResetExecutionRetryCount();
        State.ClearExecutionRetryDeferral();
        State.ClearDeadlockRetreat();
        State.ResetReservationShrink();
        State.ClearManualForwardRun();
        State.ClearManualDirectTarget();
        State.ClearManualTurnStart();
    }

    /// <summary>
    /// 取消并清理单台机器人执行意图，同时清除阻塞格计时。
    /// </summary>
    public void CancelForRobotStop(
        string robotId,
        ITrafficPolicy traffic,
        string reason,
        GridPosition? cell,
        long? eventTick = null)
    {
        CancelAndReleaseReservation(
            robotId,
            traffic,
            reason,
            cell,
            clearBlockedCell: true,
            eventTick: eventTick);
    }

    /// <summary>
    /// 取消并清理全队停止时的执行意图，保留既有阻塞格计时语义。
    /// </summary>
    public void CancelForFleetStop(
        string robotId,
        ITrafficPolicy traffic,
        string reason,
        GridPosition? cell,
        long? eventTick = null)
    {
        CancelAndReleaseReservation(
            robotId,
            traffic,
            reason,
            cell,
            clearBlockedCell: false,
            eventTick: eventTick);
    }

    private void ValidateExecutablePath(
        IReadOnlyList<GridPosition> cells,
        string parameterName)
    {
        ArgumentNullException.ThrowIfNull(cells);
        if (cells.Count == 0)
        {
            throw new ArgumentException("可执行路径不能为空。", parameterName);
        }

        for (int index = 0; index < cells.Count; index++)
        {
            GridPosition cell = cells[index];
            if (!_map.IsWithinBounds(cell) || !_map.IsWalkable(cell))
            {
                throw new ArgumentException(
                    $"路径格 ({cell.Row}, {cell.Column}) 越界或不可通行。",
                    parameterName);
            }

            if (index == 0)
            {
                continue;
            }

            GridPosition previous = cells[index - 1];
            long distance =
                Math.Abs((long)previous.Row - cell.Row) +
                Math.Abs((long)previous.Column - cell.Column);
            if (distance != 1)
            {
                throw new ArgumentException(
                    "可执行路径必须由四邻接连续格组成。",
                    parameterName);
            }
        }
    }

    private static void ValidateSegmentPlan(
        ExecutionSegmentPlan segment,
        IReadOnlyList<GridPosition> route,
        int expectedStartIndex)
    {
        if (segment.Cells is null
            || segment.StartIndex != expectedStartIndex
            || segment.EndIndex < segment.StartIndex
            || segment.EndIndex >= route.Count
            || segment.EffectiveReservationEndIndex < segment.EndIndex
            || segment.EffectiveReservationEndIndex >= route.Count)
        {
            throw new InvalidOperationException(
                "执行规划器返回了与当前游标不匹配的路径段。");
        }

        int expectedCellCount =
            segment.EffectiveReservationEndIndex -
            segment.StartIndex + 1;
        if (segment.Cells.Count != expectedCellCount)
        {
            throw new InvalidOperationException(
                "执行规划器返回的段格数与起止索引不一致。");
        }

        for (int offset = 0; offset < expectedCellCount; offset++)
        {
            if (segment.Cells[offset]
                != route[segment.StartIndex + offset])
            {
                throw new InvalidOperationException(
                    "执行规划器返回的路径段不属于当前活动路径。");
            }
        }
    }

    private static int FindCellOffset(
        IReadOnlyList<GridPosition> cells,
        GridPosition target)
    {
        for (int offset = 0; offset < cells.Count; offset++)
        {
            if (cells[offset] == target)
            {
                return offset;
            }
        }

        return -1;
    }

    private static int FindCellIndexAtOrAfter(
        IReadOnlyList<GridPosition> cells,
        GridPosition target,
        int startIndex)
    {
        for (int index = Math.Max(0, startIndex);
             index < cells.Count;
             index++)
        {
            if (cells[index] == target)
            {
                return index;
            }
        }

        return -1;
    }

    private static double Square(double value) =>
        value * value;

    private ReservationResult ReserveTraffic(
        ITrafficPolicy traffic,
        string robotId,
        IReadOnlyList<GridPosition> segment,
        bool recordWaitRelation = true) =>
        ReserveTrafficCore(
            traffic,
            robotId,
            segment,
            recordWaitRelation,
            Array.Empty<string>());

    /// <summary>
    /// 自动段进入 TRAF 的硬门禁；人工、退让、恢复和当前格收缩继续走
    /// <see cref="ReserveTraffic"/>，不要求伪造自动租约。
    /// </summary>
    private ReservationResult ReserveAutomaticTraffic(
        ITrafficPolicy traffic,
        string robotId,
        IReadOnlyList<GridPosition> segment,
        long tick,
        bool recordWaitRelation = true)
    {
        if (tick < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(tick));
        }
        ArgumentNullException.ThrowIfNull(segment);
        if (segment.Count == 0)
        {
            throw new ArgumentException(
                "自动预约段不能为空。",
                nameof(segment));
        }

        IReadOnlyList<string> leaseTokens =
            Array.Empty<string>();
        if (_timeWindowLeaseValidator is { } leaseValidator &&
            !leaseValidator.TryValidateReservation(
                robotId,
                segment[0],
                segment,
                State.PathRevision,
                tick,
                out leaseTokens))
        {
            return new ReservationResult(
                ReservationOutcome.RejectedByTimeWindowLease);
        }
        if (leaseTokens is null)
        {
            throw new InvalidOperationException(
                "时间窗租约校验器通过后返回了 null 令牌集合。");
        }
        if (leaseTokens.Count > 0)
        {
            new ReservationResult(
                ReservationOutcome.Granted,
                LeaseTokens: leaseTokens)
                .ValidateFor(robotId, nameof(leaseTokens));
        }

        return ReserveTrafficCore(
            traffic,
            robotId,
            segment,
            recordWaitRelation,
            leaseTokens);
    }

    private ReservationResult ReserveTrafficCore(
        ITrafficPolicy traffic,
        string robotId,
        IReadOnlyList<GridPosition> segment,
        bool recordWaitRelation,
        IReadOnlyList<string> leaseTokens)
    {
        ReservationResult reservation = traffic.TryReserve(
            robotId,
            segment,
            recordWaitRelation);
        if (reservation.IsGranted && leaseTokens.Count > 0)
        {
            reservation = reservation with
            {
                LeaseTokens = leaseTokens,
            };
        }
        reservation.ValidateFor(robotId, nameof(reservation));
        if (reservation.BlockingCell is { } blockingCell)
        {
            ValidateMapCell(blockingCell, nameof(reservation));
            if (!string.Equals(
                    traffic.Table.GetOwner(blockingCell),
                    reservation.BlockingRobotId,
                    StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    "交通策略返回的阻塞机器人与阻塞格主人不一致。");
            }
        }

        return reservation;
    }

    private static void ReleaseTraffic(
        ITrafficPolicy traffic,
        string robotId,
        string operation)
    {
        if (!traffic.Release(robotId))
        {
            throw new InvalidOperationException(
                $"交通策略在{operation}时未能释放机器人 {robotId} 的预约。");
        }
    }

    private void ValidateMapCell(GridPosition cell, string parameterName)
    {
        if (!_map.IsWithinBounds(cell) || !_map.IsWalkable(cell))
        {
            throw new ArgumentOutOfRangeException(
                parameterName,
                cell,
                "格必须在地图范围内且可通行。");
        }
    }

    private static void ValidatePose(Pose2D pose, string parameterName)
    {
        if (!double.IsFinite(pose.XMeters)
            || !double.IsFinite(pose.YMeters)
            || !double.IsFinite(pose.ThetaRadians))
        {
            throw new ArgumentException(
                "机器人位姿必须由有限数值组成。",
                parameterName);
        }
    }

    private void CancelAndReleaseReservation(
        string robotId,
        ITrafficPolicy traffic,
        string reason,
        GridPosition? cell,
        bool clearBlockedCell,
        long? eventTick)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        ArgumentNullException.ThrowIfNull(traffic);
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        if (cell is { } parked)
        {
            ValidateMapCell(parked, nameof(cell));
        }

        PathExecutionState.ValidateCancellationReason(reason);
        State.EnsureCanPublishOutcome();
        if (cell is { } parkedCell)
        {
            RequireLandingCellReservation(
                traffic,
                robotId,
                parkedCell,
                "停止收尾");
        }
        else
        {
            ReleaseTraffic(traffic, robotId, "停止收尾");
        }

        Cancel(reason, cell, clearBlockedCell, eventTick);
    }

    private void RequireLandingCellReservation(
        ITrafficPolicy traffic,
        string robotId,
        GridPosition cell,
        string operation)
    {
        ValidateMapCell(cell, nameof(cell));
        IReadOnlyList<GridPosition> held =
            traffic.GetHeldCellsCopy(robotId) ??
            throw new InvalidOperationException(
                $"交通策略为机器人 {robotId} 返回了 null 持有格副本。");
        if (held.Count == 1 &&
            held[0] == cell &&
            string.Equals(
                traffic.Table.GetOwner(cell),
                robotId,
                StringComparison.Ordinal))
        {
            return;
        }

        ReservationResult reservation = ReserveTraffic(
            traffic,
            robotId,
            new[] { cell },
            recordWaitRelation: false);
        if (!reservation.IsGranted)
        {
            throw new InvalidOperationException(
                $"机器人 {robotId} {operation}后无法重占当前格 ({cell.Row}, {cell.Column})。");
        }
    }

    private void Cancel(
        string reason,
        GridPosition? cell,
        bool clearBlockedCell,
        long? eventTick)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        PathExecutionState.ValidateCancellationReason(reason);
        State.EnsureCanPublishOutcome();
        if (cell is { } cancellationCell)
        {
            ValidateMapCell(cancellationCell, nameof(cell));
        }

        State.ClearGoal();
        State.Clear();
        ClearStagedPath();
        State.PublishCancellation(reason, cell, eventTick);
        State.ClearWaiting();
        if (clearBlockedCell)
        {
            State.ClearBlockedCell();
        }

        State.ResetExecutionRetryCount();
        State.ClearExecutionRetryDeferral();
        State.ClearDeadlockRetreat();
        State.ResetReservationShrink();
        State.ClearManualDirectTarget();
        State.ClearManualForwardRun();
        State.ClearManualTurnStart();
    }
}
