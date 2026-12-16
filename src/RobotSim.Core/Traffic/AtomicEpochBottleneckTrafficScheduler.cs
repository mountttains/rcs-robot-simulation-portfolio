using RobotSim.Core.Map;

namespace RobotSim.Core.Traffic;

public sealed record AtomicEpochClusterSnapshot(
    GridPosition FirstControlCell,
    BottleneckAppointmentDirection? CurrentDirection,
    long AdmittedCount,
    long CompletedCount,
    long HoldingWaitRobotTicks,
    long EpochBusyTicks,
    long CompletedEpochs,
    long ClearTicksTotal,
    long MaxClearTicks,
    long ExtensionCount,
    long DeniedClosedCount,
    long DeniedOppositeCount,
    long DeniedCapacityCount,
    long DeniedSpatialReservationCount,
    long RevokedExpiredUnenteredCount,
    long InsideRobotTicks,
    long CompletedDwellTicksTotal,
    long MaxDwellTicks,
    long CompletedForwardCount,
    long CompletedReverseCount,
    long DeniedExitOccupiedCount,
    long RetainedAdmissionCount);

/// <summary>
/// 以 BottleneckBatchSafetyContract 为唯一成员事实的方向时段候选。准入必须通过
/// TrafficSchedulingRequest 的真实 TRAF 事务预留成功后才生效。
/// </summary>
public sealed class AtomicEpochBottleneckTrafficScheduler
    : ITrafficScheduler,
      ITrafficSchedulerIdentity,
      ITrafficSchedulerReset,
      ITrafficSchedulingRouteHoldPolicy,
      ITrafficSchedulingStagingPolicy,
      ITrafficSchedulingAdmissionReleaseConfirmation,
      ITrafficSchedulingReservationRetentionPolicy
{
    private readonly Dictionary<GridPosition, int> _controlOrder;
    private readonly HashSet<GridPosition> _holdingCells;
    private readonly EpochBottleneckOptions _options;
    private readonly bool _requireExitClearance;
    private readonly bool _retainExitReservation;
    private readonly bool _shareExitByPlatoon;
    private readonly HashSet<string> _holding =
        new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _holdingSince =
        new(StringComparer.Ordinal);
    private readonly HashSet<string> _wasInside =
        new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _authorizationTick =
        new(StringComparer.Ordinal);
    private readonly HashSet<string> _releaseRequested =
        new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _actualEntryTick =
        new(StringComparer.Ordinal);
    private BottleneckBatchSafetyContract? _batch;
    private string? _exitHolderRobotId;
    private long _lastTick;
    private long _epochOpenedTick = -1;
    private long _holdingWaitRobotTicks;
    private long _epochBusyTicks;
    private long _completedEpochs;
    private long _clearTicksTotal;
    private long _maxClearTicks;
    private long _insideRobotTicks;
    private long _completedDwellTicksTotal;
    private long _maxDwellTicks;
    private long _completedForwardCount;
    private long _completedReverseCount;

    public AtomicEpochBottleneckTrafficScheduler(
        IReadOnlyList<GridPosition> controlCells,
        IReadOnlySet<GridPosition> holdingCells,
        EpochBottleneckOptions? options = null,
        bool requireExitClearance = false,
        bool retainExitReservation = false,
        bool shareExitByPlatoon = false)
    {
        ArgumentNullException.ThrowIfNull(controlCells);
        ArgumentNullException.ThrowIfNull(holdingCells);
        _controlOrder = new Dictionary<GridPosition, int>();
        for (int index = 0; index < controlCells.Count; index++)
        {
            if (!_controlOrder.TryAdd(controlCells[index], index))
            {
                throw new ArgumentException(
                    "原子时段控制域不能包含重复格。",
                    nameof(controlCells));
            }
        }
        if (_controlOrder.Count < 2
            || holdingCells.Count == 0
            || holdingCells.Any(_controlOrder.ContainsKey))
        {
            throw new ArgumentException(
                "原子时段需要至少两个控制格和非空域外等待位。");
        }
        ControlCells = Array.AsReadOnly(controlCells.ToArray());
        _holdingCells = holdingCells.ToHashSet();
        _options = options ?? EpochBottleneckOptions.Default;
        _options.Validate();
        _requireExitClearance = requireExitClearance;
        _retainExitReservation = retainExitReservation;
        _shareExitByPlatoon = shareExitByPlatoon;
        if (_shareExitByPlatoon && !_retainExitReservation)
        {
            throw new ArgumentException(
                "批次共享出口要求先启用出口强保留。",
                nameof(shareExitByPlatoon));
        }
    }

    public string PolicyId =>
        $"{nameof(AtomicEpochBottleneckTrafficScheduler)}" +
        $"(ticks{_options.EpochTicks};cap{_options.MaxVehiclesPerEpoch}" +
        $";exit{(_requireExitClearance ? 1 : 0)}" +
        $";retain{(_retainExitReservation ? 1 : 0)}" +
        $";platoon{(_shareExitByPlatoon ? 1 : 0)})";

    public bool AllocatesRoutes => false;

    public IReadOnlyList<GridPosition> ControlCells { get; }

    public long AdmittedCount { get; private set; }
    public long CompletedCount { get; private set; }
    public long DeniedOppositeCount { get; private set; }
    public long DeniedCapacityCount { get; private set; }
    public long DeniedDrainingCount { get; private set; }
    public long DeniedClosedCount { get; private set; }
    public long DeniedSpatialReservationCount { get; private set; }
    public long DeniedTransactionMissingCount { get; private set; }
    public long DeniedNotReadyCount { get; private set; }
    public long DeniedExitOccupiedCount { get; private set; }
    public long RetainedAdmissionCount { get; private set; }
    public long RevokedUnenteredCount { get; private set; }
    public long DirectionSwitchCount { get; private set; }
    public long EpochsOpened { get; private set; }
    public long EpochExtensionCount { get; private set; }
    public long RevokedExpiredUnenteredCount { get; private set; }

    public AtomicEpochClusterSnapshot CaptureClusterSnapshot() =>
        new(
            ControlCells.First(),
            _batch?.Direction,
            AdmittedCount,
            CompletedCount,
            _holdingWaitRobotTicks,
            _epochBusyTicks,
            _completedEpochs,
            _clearTicksTotal,
            _maxClearTicks,
            EpochExtensionCount,
            DeniedClosedCount,
            DeniedOppositeCount,
            DeniedCapacityCount,
            DeniedSpatialReservationCount,
            RevokedExpiredUnenteredCount,
            _insideRobotTicks,
            _completedDwellTicksTotal,
            _maxDwellTicks,
            _completedForwardCount,
            _completedReverseCount,
            DeniedExitOccupiedCount,
            RetainedAdmissionCount);

    public bool ShouldHoldRouteAt(string robotId, GridPosition currentCell) =>
        _holdingCells.Contains(currentCell)
        && _holding.Contains(robotId)
        && !(_batch?.TryGetPhase(
                robotId,
                out BottleneckBatchMemberPhase phase) == true
            && phase == BottleneckBatchMemberPhase.Inside);

    public bool TryGetStagingStop(
        string robotId,
        GridPosition currentCell,
        GridPosition finalGoal,
        IReadOnlyList<GridPosition> plannedCells,
        out GridPosition stagingCell)
    {
        ArgumentNullException.ThrowIfNull(plannedCells);
        stagingCell = default;
        for (int index = 1; index < plannedCells.Count - 1; index++)
        {
            if (!_holdingCells.Contains(plannedCells[index])
                || !plannedCells.Skip(index + 1)
                    .Any(_controlOrder.ContainsKey))
            {
                continue;
            }
            stagingCell = plannedCells[index];
            return true;
        }
        return false;
    }

    public EpochBottleneckSnapshot CaptureSnapshot() =>
        new(
            _options,
            _batch?.Direction,
            _batch?.EpochEndTick ?? 0,
            _batch?.AwaitingEntryCount ?? 0,
            _batch?.InsideCount ?? 0,
            EpochsOpened,
            AdmittedCount,
            CompletedCount,
            DeniedOppositeCount,
            DeniedCapacityCount,
            DeniedDrainingCount,
            DirectionSwitchCount,
            _holdingSince.Count == 0
                ? 0
                : Math.Max(
                    0,
                    _lastTick - _holdingSince.Values.Min()));

    public TrafficSchedulingPlan Schedule(
        TrafficSchedulingRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        _lastTick = request.Tick;
        if (_batch is { MemberCount: > 0 })
        {
            _epochBusyTicks++;
        }
        UpdateMemberLifecycle(request);
        _holding.Clear();
        var waiting = new Dictionary<
            BottleneckAppointmentDirection,
            List<(string RobotId, long Since)>>();
        foreach (TrafficSchedulingRobotContext robot in request.Robots)
        {
            if (!robot.IsTrafficDecisionCandidate
                || !_holdingCells.Contains(robot.CurrentCell)
                || !TryDirection(
                    robot,
                    out BottleneckAppointmentDirection direction))
            {
                continue;
            }
            _holding.Add(robot.RobotId);
            if (!(_batch?.TryGetPhase(
                    robot.RobotId,
                    out BottleneckBatchMemberPhase currentPhase) == true
                && currentPhase == BottleneckBatchMemberPhase.Inside))
            {
                _holdingWaitRobotTicks++;
            }
            if (!_holdingSince.ContainsKey(robot.RobotId))
            {
                _holdingSince[robot.RobotId] = request.Tick;
            }
            if (!waiting.TryGetValue(direction, out var list))
            {
                list = new();
                waiting.Add(direction, list);
            }
            list.Add((robot.RobotId, _holdingSince[robot.RobotId]));
        }
        OpenEpochIfNeeded(request.Tick, waiting);
        if (_batch is not null
            && _batch.MemberCount > 0
            && _batch.MemberCount < _options.MaxVehiclesPerEpoch
            && request.Tick >= _batch.EpochEndTick
            && !waiting.Keys.Any(direction =>
                direction != _batch.Direction))
        {
            long proposedEnd =
                request.Tick > long.MaxValue - _options.EpochTicks
                    ? long.MaxValue
                    : request.Tick + _options.EpochTicks;
            if (_batch.TryExtendEpoch(proposedEnd))
            {
                EpochExtensionCount++;
            }
        }

        var decisions =
            new Dictionary<string, TrafficSchedulingDecision>(
                StringComparer.Ordinal);
        foreach (TrafficSchedulingRobotContext robot in request.Robots)
        {
            decisions.Add(
                robot.RobotId,
                Decide(robot, request));
        }
        return new TrafficSchedulingPlan(
            request.Robots.Select(robot => decisions[robot.RobotId]).ToArray());
    }

    public void Reset()
    {
        _batch = null;
        _exitHolderRobotId = null;
        _holding.Clear();
        _holdingSince.Clear();
        _wasInside.Clear();
        _authorizationTick.Clear();
        _releaseRequested.Clear();
        AdmittedCount = 0;
        CompletedCount = 0;
        DeniedOppositeCount = 0;
        DeniedCapacityCount = 0;
        DeniedDrainingCount = 0;
        DeniedClosedCount = 0;
        DeniedSpatialReservationCount = 0;
        DeniedTransactionMissingCount = 0;
        DeniedNotReadyCount = 0;
        DeniedExitOccupiedCount = 0;
        RetainedAdmissionCount = 0;
        RevokedUnenteredCount = 0;
        DirectionSwitchCount = 0;
        EpochsOpened = 0;
        EpochExtensionCount = 0;
        RevokedExpiredUnenteredCount = 0;
        _epochOpenedTick = -1;
        _holdingWaitRobotTicks = 0;
        _epochBusyTicks = 0;
        _completedEpochs = 0;
        _clearTicksTotal = 0;
        _maxClearTicks = 0;
        _actualEntryTick.Clear();
        _insideRobotTicks = 0;
        _completedDwellTicksTotal = 0;
        _maxDwellTicks = 0;
        _completedForwardCount = 0;
        _completedReverseCount = 0;
        _lastTick = 0;
    }

    private void UpdateMemberLifecycle(
        TrafficSchedulingRequest request)
    {
        if (_batch is null)
        {
            return;
        }
        foreach ((string robotId, BottleneckBatchMemberPhase phase) in
                 _batch.CaptureMembers())
        {
            TrafficSchedulingRobotContext? robot =
                request.Robots.FirstOrDefault(item =>
                    string.Equals(
                        item.RobotId,
                        robotId,
                        StringComparison.Ordinal));
            bool inside = robot is not null
                && _controlOrder.ContainsKey(robot.CurrentCell);
            if (phase == BottleneckBatchMemberPhase.Inside && inside)
            {
                _insideRobotTicks++;
                if (_wasInside.Add(robotId))
                {
                    _batch.ConfirmActualInside(robotId);
                    _actualEntryTick[robotId] = request.Tick;
                }
            }
            else if (phase == BottleneckBatchMemberPhase.Inside
                     && _wasInside.Remove(robotId))
            {
                if (_batch.ConfirmExit(robotId))
                {
                    if (string.Equals(
                            _exitHolderRobotId,
                            robotId,
                            StringComparison.Ordinal))
                    {
                        _exitHolderRobotId = null;
                    }
                    CompletedCount++;
                    if (_actualEntryTick.Remove(
                            robotId,
                            out long enteredTick))
                    {
                        long dwell = Math.Max(
                            0,
                            request.Tick - enteredTick);
                        _completedDwellTicksTotal += dwell;
                        _maxDwellTicks = Math.Max(
                            _maxDwellTicks,
                            dwell);
                    }
                    if (_batch.Direction
                        == BottleneckAppointmentDirection.Forward)
                    {
                        _completedForwardCount++;
                    }
                    else
                    {
                        _completedReverseCount++;
                    }
                    _holdingSince.Remove(robotId);
                    _authorizationTick.Remove(robotId);
                }
            }
            else if (phase == BottleneckBatchMemberPhase.Inside
                     && !_wasInside.Contains(robotId)
                     && _authorizationTick.TryGetValue(
                         robotId,
                         out long authorizedTick)
                     && request.Tick - authorizedTick
                         >= _options.UnenteredAdmissionTimeoutTicks)
            {
                // Schedule 阶段只提出释放。Fleet 必须先把 TRAF 预约收缩到等待格并
                // 重置执行上下文，随后才能通过确认回调移除安全契约成员。
                _releaseRequested.Add(robotId);
            }
            else if (phase == BottleneckBatchMemberPhase
                         .AdmittedAwaitingEntry
                     && request.Tick >= _batch.EpochEndTick
                     && !inside
                     && _batch.TryRevokeUnentered(
                         robotId,
                         confirmedOutsideDomain: true))
            {
                RevokedUnenteredCount++;
                _holdingSince.Remove(robotId);
            }
        }
        if (_batch is { MemberCount: 0 }
            && _epochOpenedTick >= 0)
        {
            long clearTicks = Math.Max(
                0,
                request.Tick - _epochOpenedTick);
            _completedEpochs++;
            _clearTicksTotal += clearTicks;
            _maxClearTicks = Math.Max(
                _maxClearTicks,
                clearTicks);
            _epochOpenedTick = -1;
        }
    }

    private void OpenEpochIfNeeded(
        long tick,
        Dictionary<
            BottleneckAppointmentDirection,
            List<(string RobotId, long Since)>> waiting)
    {
        if (_batch is { MemberCount: > 0 }
            || waiting.Count == 0)
        {
            return;
        }
        (BottleneckAppointmentDirection Direction, long Since, string Id)?
            selected = null;
        if (_batch is not null
            && waiting.Count > 1)
        {
            BottleneckAppointmentDirection opposite =
                _batch.Direction == BottleneckAppointmentDirection.Forward
                    ? BottleneckAppointmentDirection.Reverse
                    : BottleneckAppointmentDirection.Forward;
            if (waiting.TryGetValue(
                    opposite,
                    out var oppositeWaiting))
            {
                var first = oppositeWaiting
                    .OrderBy(item => item.Since)
                    .ThenBy(item => item.RobotId, StringComparer.Ordinal)
                    .First();
                selected = (opposite, first.Since, first.RobotId);
            }
        }
        foreach ((BottleneckAppointmentDirection direction, var list) in waiting)
        {
            if (selected is not null)
            {
                break;
            }
            var first = list.OrderBy(item => item.Since)
                .ThenBy(item => item.RobotId, StringComparer.Ordinal)
                .First();
            if (selected is null
                || first.Since < selected.Value.Since
                || first.Since == selected.Value.Since
                    && string.CompareOrdinal(first.RobotId, selected.Value.Id) < 0)
            {
                selected = (direction, first.Since, first.RobotId);
            }
        }
        if (_batch is not null
            && _batch.Direction != selected!.Value.Direction)
        {
            DirectionSwitchCount++;
        }
        _batch = new BottleneckBatchSafetyContract(
            selected!.Value.Direction,
            _options.MaxVehiclesPerEpoch,
            checked(tick + _options.EpochTicks));
        EpochsOpened++;
        _epochOpenedTick = tick;
    }

    private TrafficSchedulingDecision Decide(
        TrafficSchedulingRobotContext robot,
        TrafficSchedulingRequest request)
    {
        if (_batch is null)
        {
            return Proceed(robot, "outside-atomic-epoch");
        }
        if (_releaseRequested.Contains(robot.RobotId))
        {
            return new TrafficSchedulingDecision(
                robot.RobotId,
                TrafficSchedulingAction.DeferReservation,
                "atomic-admission-release-required",
                robot.RouteCandidates.Count > 0 ? 0 : -1,
                RequiresRouteReplan: true);
        }
        if (_batch.TryGetPhase(
                robot.RobotId,
                out BottleneckBatchMemberPhase phase)
            && phase == BottleneckBatchMemberPhase.Inside)
        {
            if (!_shareExitByPlatoon
                || string.Equals(
                    _exitHolderRobotId,
                    robot.RobotId,
                    StringComparison.Ordinal))
            {
                return Proceed(robot, "atomic-epoch-inside");
            }
            if (_exitHolderRobotId is not null)
            {
                return Proceed(robot, "atomic-epoch-inside-follow");
            }
            if (request.AdmissionTransaction is not { } handoffTransaction)
            {
                DeniedTransactionMissingCount++;
                return Defer(
                    robot,
                    "atomic-exit-handoff-transaction-missing");
            }
            if (!TryBuildRetainedAdmissionCells(
                    robot,
                    out IReadOnlyList<GridPosition> handoffCells)
                || !handoffTransaction.TryReserve(
                    robot.RobotId,
                    handoffCells))
            {
                DeniedSpatialReservationCount++;
                return Defer(robot, "atomic-exit-handoff-wait");
            }
            _exitHolderRobotId = robot.RobotId;
            RetainedAdmissionCount++;
            return Proceed(robot, "atomic-exit-handoff-promoted");
        }
        if (!_holding.Contains(robot.RobotId))
        {
            return robot.IsTrafficDecisionCandidate
                && TryDirection(robot, out _)
                    ? Defer(robot, "atomic-epoch-entry-without-staging")
                    : Proceed(robot, "outside-atomic-epoch");
        }
        if (!TryDirection(
                robot,
                out BottleneckAppointmentDirection direction))
        {
            return Defer(robot, "atomic-epoch-direction-unknown");
        }
        bool alreadyAdmitted = _batch.TryGetPhase(
            robot.RobotId,
            out phase)
            && phase == BottleneckBatchMemberPhase
                .AdmittedAwaitingEntry;
        if (_requireExitClearance
            && IsExitOccupied(robot, request))
        {
            DeniedExitOccupiedCount++;
            return Defer(robot, "atomic-exit-occupied");
        }
        if (!alreadyAdmitted)
        {
            BottleneckBatchAdmission admission =
                _batch.TryAdmit(
                    robot.RobotId,
                    direction,
                    request.Tick);
            if (!admission.Admitted)
            {
                if (admission.Reason == "batch-wrong-direction")
                {
                    DeniedOppositeCount++;
                }
                else if (admission.Reason == "batch-capacity-full")
                {
                    DeniedCapacityCount++;
                }
                else
                {
                    if (admission.Reason == "batch-closed")
                    {
                        DeniedClosedCount++;
                    }
                    else
                    {
                        DeniedDrainingCount++;
                    }
                }
                return Defer(
                    robot,
                    "atomic-" + admission.Reason);
            }
        }

        IReadOnlyList<GridPosition> cells =
            robot.RequestedSegment
            ?? robot.RemainingPathCells.Take(2).ToArray();
        bool requiresExit =
            _retainExitReservation
            && (!_shareExitByPlatoon || _exitHolderRobotId is null);
        bool retainsExit = false;
        if (requiresExit)
        {
            if (!TryBuildRetainedAdmissionCells(robot, out cells))
            {
                return Defer(
                    robot,
                    "atomic-retained-exit-path-unavailable");
            }
            retainsExit = true;
        }
        if (cells.Count == 0
            || request.AdmissionTransaction is null)
        {
            DeniedTransactionMissingCount++;
            return Defer(robot, "atomic-spatial-transaction-missing");
        }
        BottleneckBatchEnterResult entered =
            _batch.TryEnterAtomically(
                robot.RobotId,
                isInsideDomain: true,
                tryReserveSpace: () =>
                    request.AdmissionTransaction.TryReserve(
                        robot.RobotId,
                        cells));
        if (!entered.Entered)
        {
            if (entered.Reason == "spatial-reservation-rejected")
            {
                DeniedSpatialReservationCount++;
            }
            else
            {
                DeniedNotReadyCount++;
            }
            return Defer(
                robot,
                "atomic-" + entered.Reason);
        }
        AdmittedCount++;
        if (retainsExit)
        {
            _exitHolderRobotId = robot.RobotId;
            RetainedAdmissionCount++;
        }
        _authorizationTick[robot.RobotId] = request.Tick;
        return Proceed(robot, "atomic-epoch-admitted");
    }

    private bool TryBuildRetainedAdmissionCells(
        TrafficSchedulingRobotContext robot,
        out IReadOnlyList<GridPosition> cells)
    {
        IReadOnlyList<GridPosition> remaining =
            robot.RemainingPathCells;
        int start = -1;
        for (int index = 0; index < remaining.Count; index++)
        {
            if (remaining[index] == robot.CurrentCell)
            {
                start = index;
                break;
            }
        }
        if (start < 0
            || !TryGetExitCell(
                remaining,
                start,
                out int exitIndex,
                out _))
        {
            cells = Array.Empty<GridPosition>();
            return false;
        }
        cells = Array.AsReadOnly(
            remaining
                .Skip(start)
                .Take(exitIndex - start + 1)
                .ToArray());
        return cells.Count >= 2;
    }

    private bool IsExitOccupied(
        TrafficSchedulingRobotContext robot,
        TrafficSchedulingRequest request)
    {
        IReadOnlyList<GridPosition> cells =
            robot.RemainingPathCells.Count > 0
                ? robot.RemainingPathCells
                : robot.RequestedSegment
                    ?? Array.Empty<GridPosition>();
        if (!TryGetExitCell(
                cells,
                startIndex: 0,
                out _,
                out GridPosition exitCell))
        {
            return false;
        }
        return request.Robots.Any(other =>
            !string.Equals(
                other.RobotId,
                robot.RobotId,
                StringComparison.Ordinal)
            && other.HeldCells.Contains(exitCell));
    }

    private bool TryGetExitCell(
        IReadOnlyList<GridPosition> cells,
        int startIndex,
        out int exitIndex,
        out GridPosition exitCell)
    {
        int lastControlIndex = -1;
        for (int index = startIndex;
             index < cells.Count;
             index++)
        {
            if (_controlOrder.ContainsKey(cells[index]))
            {
                lastControlIndex = index;
            }
        }
        if (lastControlIndex < 0
            || lastControlIndex + 1 >= cells.Count)
        {
            exitIndex = -1;
            exitCell = default;
            return false;
        }
        exitIndex = lastControlIndex + 1;
        exitCell = cells[exitIndex];
        return true;
    }

    public bool TryGetRetainedReservationCell(
        string robotId,
        IReadOnlyList<GridPosition> route,
        int pathIndex,
        out GridPosition retainedCell)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        ArgumentNullException.ThrowIfNull(route);
        if (!_retainExitReservation
            || _shareExitByPlatoon
                && !string.Equals(
                    _exitHolderRobotId,
                    robotId,
                    StringComparison.Ordinal)
            || _releaseRequested.Contains(robotId)
            || _batch is null
            || !_batch.TryGetPhase(
                robotId,
                out BottleneckBatchMemberPhase phase)
            || phase != BottleneckBatchMemberPhase.Inside
            || pathIndex < 0
            || pathIndex >= route.Count
            || !TryGetExitCell(
                route,
                pathIndex,
                out _,
                out retainedCell))
        {
            retainedCell = default;
            return false;
        }
        return true;
    }

    public void ConfirmAdmissionReleased(
        string robotId,
        GridPosition retainedCell)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        if (_batch is null
            || !_releaseRequested.Contains(robotId)
            || !_holdingCells.Contains(retainedCell))
        {
            return;
        }
        _releaseRequested.Remove(robotId);

        // 调用发生时 Fleet 已成功把 TRAF 预约收缩到 retainedCell。
        // 这里仍由安全契约复核“未实际进入”，不能仅凭调度器本地状态删成员。
        if (_batch.TryRevokeAuthorizedUnentered(
                robotId,
                () => true))
        {
            if (string.Equals(
                    _exitHolderRobotId,
                    robotId,
                    StringComparison.Ordinal))
            {
                _exitHolderRobotId = null;
            }
            RevokedExpiredUnenteredCount++;
            _authorizationTick.Remove(robotId);
        }
    }

    private bool TryDirection(
        TrafficSchedulingRobotContext robot,
        out BottleneckAppointmentDirection direction)
    {
        IEnumerable<GridPosition> path =
            robot.RemainingPathCells.Count > 0
                ? robot.RemainingPathCells
                : robot.RequestedSegment
                    ?? Array.Empty<GridPosition>();
        int first = -1;
        int last = -1;
        foreach (GridPosition cell in path)
        {
            if (!_controlOrder.TryGetValue(cell, out int order))
            {
                continue;
            }
            if (first < 0)
            {
                first = order;
            }
            last = order;
        }
        if (first < 0 || last == first)
        {
            direction = default;
            return false;
        }
        direction = last > first
            ? BottleneckAppointmentDirection.Forward
            : BottleneckAppointmentDirection.Reverse;
        return true;
    }


    private static TrafficSchedulingDecision Proceed(
        TrafficSchedulingRobotContext robot,
        string reason) =>
        new(robot.RobotId, TrafficSchedulingAction.Proceed,
            reason, robot.RouteCandidates.Count > 0 ? 0 : -1);

    private static TrafficSchedulingDecision Defer(
        TrafficSchedulingRobotContext robot,
        string reason) =>
        new(robot.RobotId, TrafficSchedulingAction.DeferReservation,
            reason, robot.RouteCandidates.Count > 0 ? 0 : -1);
}
