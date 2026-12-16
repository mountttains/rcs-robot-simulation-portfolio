using RobotSim.Core.Map;

namespace RobotSim.Core.Traffic;

/// <summary>固定车道有限反向豁免的申请结果。</summary>
public enum FixedLaneExemptionGrantStatus
{
    Granted,
    AlreadyGranted,
    UnknownLane,
    CurrentCellInsideLane,
    RouteDoesNotStartAtCurrentCell,
    RouteDoesNotEnterLaneImmediately,
    RouteApproachExceedsLimit,
    RouteMustExitLane,
    RouteReentersLane,
    RouteContainsInvalidTransition,
    RouteContainsUnwalkableCell,
    ReverseMoveRequired,
    ReverseDistanceExceeded,
    RouteContainsNormalDirection,
    OtherFixedLaneViolation,
    PlannedRouteHasNoValidExemptionSuffix,
    LaneOccupied,
    LaneAlreadyHeldByRobot,
    ConflictingGrant,
}

/// <summary>一次相邻移动在固定车道方向门禁下的许可结果。</summary>
public enum FixedLaneTransitionAdmissionStatus
{
    Allowed,
    AllowedByExemption,
    AllowedByRegisteredThroughTraversal,
    DeniedFixedLaneDirection,
    DeniedLaneReservedForExemption,
    DeniedAgainstExemptionDirection,
    DeniedExemptionDistanceExceeded,
    DeniedUnexpectedEntry,
    DeniedStalePosition,
    DeniedGrantSuspended,
    InvalidTransition,
}

/// <summary>固定车道有限反向豁免的显式候选开关；默认不启用。</summary>
public sealed record FixedLaneExemptionOptions(
    bool Enabled = false,
    int MaxConsecutiveReverseCells = 2,
    int ActivationFailureCooldownTicks = 20,
    bool RevokeBeforeEntryOnNormalDemand = false,
    bool GrantOnlyOnEntryReservation = false,
    bool DeferUntilPreEntryProof = false,
    bool IndependentPendingDispatch = false,
    bool BlockLaneBeforeEntry = true,
    bool YieldToExistingNormalDemand = false)
{
    public static FixedLaneExemptionOptions Disabled { get; } =
        new();

    public static FixedLaneExemptionOptions Candidate { get; } =
        new(Enabled: true);
}

/// <summary>
/// 进入固定车道前的有限反向豁免申请。路线从车辆当前格开始，必须立即进入目标车道，
/// 包含至少一次反向移动并以驶出该车道结束。
/// </summary>
public sealed class FixedLaneExemptionRequest
{
    public FixedLaneExemptionRequest(
        string robotId,
        string laneId,
        GridPosition currentCell,
        IEnumerable<GridPosition> plannedRouteCells)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        ArgumentException.ThrowIfNullOrWhiteSpace(laneId);
        ArgumentNullException.ThrowIfNull(plannedRouteCells);
        if (robotId.Length > 128
            || robotId.Any(char.IsControl)
            || !string.Equals(
                robotId,
                robotId.Trim(),
                StringComparison.Ordinal))
        {
            throw new ArgumentException(
                "机器人标识必须规范、非空、无控制字符且不超过 128 个字符。",
                nameof(robotId));
        }
        if (laneId.Length > 128
            || laneId.Any(char.IsControl)
            || !string.Equals(
                laneId,
                laneId.Trim(),
                StringComparison.Ordinal))
        {
            throw new ArgumentException(
                "车道标识必须规范、非空、无控制字符且不超过 128 个字符。",
                nameof(laneId));
        }
        if (currentCell.Row < 0 || currentCell.Column < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(currentCell),
                currentCell,
                "当前格不能为负。");
        }

        GridPosition[] route = plannedRouteCells.ToArray();
        if (route.Length == 0)
        {
            throw new ArgumentException(
                "豁免申请路线不能为空。",
                nameof(plannedRouteCells));
        }

        RobotId = robotId;
        LaneId = laneId;
        CurrentCell = currentCell;
        PlannedRouteCells = Array.AsReadOnly(route);
    }

    public string RobotId { get; }

    public string LaneId { get; }

    public GridPosition CurrentCell { get; }

    public IReadOnlyList<GridPosition> PlannedRouteCells { get; }
}

/// <summary>当前仍占用的反向豁免许可快照。</summary>
public sealed record FixedLaneExemptionGrantSnapshot(
    long Token,
    string RobotId,
    string LaneId,
    int ExemptDirection,
    long GrantedTick,
    int MaxReverseCells,
    int UsedReverseCells,
    bool HasEnteredLane,
    bool Suspended,
    GridPosition CurrentCell,
    IReadOnlyList<GridPosition>? PlannedRouteCells = null);

/// <summary>申请决定；只有 Granted 会产生新的许可。</summary>
public sealed record FixedLaneExemptionDecision(
    FixedLaneExemptionGrantStatus Status,
    FixedLaneExemptionGrantSnapshot? Grant,
    string? BlockingRobotId);

/// <summary>固定车道有限反向豁免的只读运行快照。</summary>
public sealed record FixedLaneExemptionRuntimeSnapshot(
    bool Enabled,
    int MaxReverseCells,
    int ActivationFailureCooldownTicks,
    long PlannedCount,
    long ActivationAttemptCount,
    long GrantedCount,
    long DeniedGrantCount,
    long ReleasedGrantCount,
    long RevokedBeforeEntryCount,
    long DeferralCount,
    long ExistingPathDeferralCount,
    long ActivationDeferralCount,
    int ActiveGrantCount,
    IReadOnlyList<FixedLaneExemptionGrantSnapshot> ActiveGrants,
    long PreEntryProofDeferralCount = 0,
    long ActiveGrantRobotTicks = 0,
    long UnenteredGrantRobotTicks = 0,
    long MaximumObservedGrantAgeTicks = 0)
{
    public static FixedLaneExemptionRuntimeSnapshot Disabled { get; } =
        new(
            Enabled: false,
            MaxReverseCells: 2,
            ActivationFailureCooldownTicks: 20,
            PlannedCount: 0,
            ActivationAttemptCount: 0,
            GrantedCount: 0,
            DeniedGrantCount: 0,
            ReleasedGrantCount: 0,
            RevokedBeforeEntryCount: 0,
            DeferralCount: 0,
            ExistingPathDeferralCount: 0,
            ActivationDeferralCount: 0,
            ActiveGrantCount: 0,
            Array.Empty<FixedLaneExemptionGrantSnapshot>());
}

/// <summary>相邻移动的门禁决定；EvaluateTransition 不释放许可，提交实际移动后才释放。</summary>
public sealed record FixedLaneTransitionAdmission(
    bool Allowed,
    FixedLaneTransitionAdmissionStatus Status,
    long? GrantToken = null,
    string? BlockingRobotId = null,
    bool ReleasedGrant = false);

/// <summary>
/// 固定单向车道的隔离许可门禁：只批准单车、进入前申请、有限反向距离且能驶出的
/// 例外。它不写 <see cref="GridReservationTable"/>，也不改变既有空间安全裁决。
/// </summary>
public sealed class FixedLaneExemptionGate
{
    private readonly MapTrafficLayout _layout;
    private readonly Dictionary<string, FixedTrafficLane> _lanesById;
    private readonly Dictionary<string, GrantState> _grants =
        new(StringComparer.Ordinal);
    private readonly Dictionary<string, ThroughTraversalState>
        _throughTraversals = new(StringComparer.Ordinal);
    private long _nextToken = 1;

    public FixedLaneExemptionGate(
        MapTrafficLayout layout,
        int maxConsecutiveReverseCells = 2,
        bool blockLaneBeforeEntry = true)
    {
        ArgumentNullException.ThrowIfNull(layout);
        if (maxConsecutiveReverseCells is < 1 or > 16)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxConsecutiveReverseCells),
                maxConsecutiveReverseCells,
                "固定车道豁免距离必须在 1..16 格内。");
        }

        _layout = layout;
        _lanesById = layout.Lanes.ToDictionary(
            lane => lane.LaneId,
            StringComparer.Ordinal);
        MaxConsecutiveReverseCells = maxConsecutiveReverseCells;
        BlockLaneBeforeEntry = blockLaneBeforeEntry;
    }

    public int MaxConsecutiveReverseCells { get; }

    public bool BlockLaneBeforeEntry { get; }

    public int ActiveGrantCount => _grants.Count;

    public long GrantedCount { get; private set; }

    public long DeniedGrantCount { get; private set; }

    public long ReleasedGrantCount { get; private set; }

    public long RevokedBeforeEntryCount { get; private set; }

    public IReadOnlyList<FixedLaneExemptionGrantSnapshot>
        CaptureGrants() =>
        Array.AsReadOnly(_grants.Values
            .OrderBy(grant => grant.Token)
            .Select(grant => grant.ToSnapshot())
            .ToArray());

    public bool TryGetGrantRoute(
        string robotId,
        out long token,
        out IReadOnlyList<GridPosition>? route)
    {
        ValidateRobotId(robotId);
        if (_grants.TryGetValue(robotId, out GrantState? grant))
        {
            token = grant.Token;
            route = grant.PlannedRouteCells;
            return true;
        }
        token = 0;
        route = null;
        return false;
    }

    public bool TryGetRemainingGrantRoute(
        string robotId,
        GridPosition currentCell,
        out long token,
        out IReadOnlyList<GridPosition>? remainingRoute)
    {
        if (!TryGetGrantRoute(
                robotId,
                out token,
                out IReadOnlyList<GridPosition>? route)
            || route is null)
        {
            remainingRoute = null;
            return false;
        }
        int index = -1;
        for (int candidate = 0; candidate < route.Count; candidate++)
        {
            if (route[candidate] == currentCell)
            {
                index = candidate;
                break;
            }
        }
        if (index < 0 || index >= route.Count - 1)
        {
            remainingRoute = null;
            return false;
        }
        remainingRoute = Array.AsReadOnly(
            route.Skip(index).ToArray());
        return true;
    }

    public void ObserveHeldCells(
        string robotId,
        IReadOnlyCollection<GridPosition> heldCells,
        bool requestsEntryReservation = false)
    {
        ArgumentNullException.ThrowIfNull(heldCells);
        if (_grants.TryGetValue(robotId, out GrantState? grant)
            && !grant.HasEnteredLane)
        {
            grant.HasEntryReservation =
                heldCells.Contains(grant.EntryCell)
                || requestsEntryReservation;
        }
    }

    public void RegisterThroughTraversal(
        string robotId,
        string laneId,
        IReadOnlyList<GridPosition> route)
    {
        ValidateRobotId(robotId);
        ArgumentException.ThrowIfNullOrWhiteSpace(laneId);
        ArgumentNullException.ThrowIfNull(route);
        if (route.Count < 3
            || !_lanesById.ContainsKey(laneId))
        {
            throw new ArgumentException(
                "原子穿行路线必须包含车道内外连续格。",
                nameof(route));
        }
        _throughTraversals[robotId] =
            new ThroughTraversalState(laneId, route.ToArray());
    }

    public void ObserveThroughTraversals(
        IEnumerable<(string RobotId, GridPosition CurrentCell)> robots)
    {
        foreach ((string robotId, GridPosition current) in robots)
        {
            if (!_throughTraversals.TryGetValue(
                    robotId,
                    out ThroughTraversalState? state))
            {
                continue;
            }
            int index = Array.IndexOf(state.Route, current);
            FixedTrafficLane lane = _lanesById[state.LaneId];
            if (index < 0
                || !lane.Contains(current)
                    && index >= state.Route.Length - 1)
            {
                _throughTraversals.Remove(robotId);
                continue;
            }
            state.Index = index;
        }
    }

    /// <summary>
    /// 只检查申请路线是否满足车道、方向和距离边界，不检查占道与竞争许可，
    /// 供规划阶段筛选候选；实际授予仍必须走 <see cref="TryGrant"/>。
    /// </summary>
    public FixedLaneExemptionGrantStatus EvaluateRouteEligibility(
        FixedLaneExemptionRequest request,
        int maxApproachCells = 0)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (maxApproachCells is < 0 or > 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxApproachCells),
                maxApproachCells,
                "豁免申请最多允许进入前接近一格。");
        }
        if (!_lanesById.TryGetValue(
                request.LaneId,
                out FixedTrafficLane? lane)
            || lane is null)
        {
            return FixedLaneExemptionGrantStatus.UnknownLane;
        }
        if (lane.Contains(request.CurrentCell))
        {
            return FixedLaneExemptionGrantStatus
                .CurrentCellInsideLane;
        }
        return ValidateRouteCore(
            request,
            lane,
            out _,
            maxApproachCells);
    }

    /// <summary>
    /// 检查一条从远处开始的完整计划：入口前前缀必须保持硬单向，之后恰有一段
    /// 满足即时申请规则的局部豁免尾段，剩余尾路也保持硬单向。此检查不授权乘行。
    /// </summary>
    public FixedLaneExemptionGrantStatus
        EvaluatePlannedRouteEligibility(
            string robotId,
            IReadOnlyList<GridPosition> route)
    {
        ValidateRobotId(robotId);
        ArgumentNullException.ThrowIfNull(route);
        if (route.Count < 2)
        {
            return FixedLaneExemptionGrantStatus
                .PlannedRouteHasNoValidExemptionSuffix;
        }
        for (int index = 1; index < route.Count; index++)
        {
            if (!IsValidTransition(
                    route[index - 1],
                    route[index]))
            {
                return FixedLaneExemptionGrantStatus
                    .RouteContainsInvalidTransition;
            }
        }

        bool found = false;
        for (int index = 0; index < route.Count; index++)
        {
            bool prefixAllowed = true;
            for (int step = 1; step <= index; step++)
            {
                if (!_layout.IsTransitionAllowed(
                        route[step - 1],
                        route[step]))
                {
                    prefixAllowed = false;
                    break;
                }
            }
            if (!prefixAllowed)
            {
                continue;
            }

            foreach (FixedLaneExemptionSuffix suffix in
                     FixedLaneExemptionSuffixes.Enumerate(
                         _layout,
                         route[index],
                         MaxConsecutiveReverseCells))
            {
                if (index + suffix.Cells.Count > route.Count)
                {
                    continue;
                }
                bool matches = true;
                for (int offset = 0;
                     offset < suffix.Cells.Count;
                     offset++)
                {
                    if (route[index + offset]
                        != suffix.Cells[offset])
                    {
                        matches = false;
                        break;
                    }
                }
                if (!matches)
                {
                    continue;
                }

                GridPosition[] remaining = route
                    .Skip(index)
                    .ToArray();
                FixedLaneExemptionGrantStatus eligibility =
                    EvaluateRouteEligibility(
                        new FixedLaneExemptionRequest(
                            robotId,
                            suffix.LaneId,
                            remaining[0],
                            remaining));
                if (eligibility
                    != FixedLaneExemptionGrantStatus.Granted)
                {
                    continue;
                }
                if (found)
                {
                    return FixedLaneExemptionGrantStatus
                        .OtherFixedLaneViolation;
                }
                found = true;
            }
        }
        return found
            ? FixedLaneExemptionGrantStatus.Granted
            : FixedLaneExemptionGrantStatus
                .PlannedRouteHasNoValidExemptionSuffix;
    }

    public FixedLaneExemptionDecision TryGrant(
        FixedLaneExemptionRequest request,
        IReadOnlyCollection<string> laneOccupantRobotIds,
        long tick,
        int maxApproachCells = 0)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(laneOccupantRobotIds);
        if (maxApproachCells is < 0 or > 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxApproachCells),
                maxApproachCells,
                "豁免申请最多允许进入前接近一格。");
        }
        if (tick < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(tick),
                tick,
                "许可授予拍不能为负。");
        }
        string[] occupants = laneOccupantRobotIds
            .Select(id =>
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(id);
                return id;
            })
            .Distinct(StringComparer.Ordinal)
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToArray();

        if (!_lanesById.TryGetValue(
                request.LaneId,
                out FixedTrafficLane? lane)
            || lane is null)
        {
            return Deny(FixedLaneExemptionGrantStatus.UnknownLane);
        }
        if (lane.Contains(request.CurrentCell))
        {
            return Deny(
                FixedLaneExemptionGrantStatus.CurrentCellInsideLane);
        }
        if (_grants.TryGetValue(
                request.RobotId,
                out GrantState? existingForRobot))
        {
            return new FixedLaneExemptionDecision(
                FixedLaneExemptionGrantStatus.AlreadyGranted,
                existingForRobot.ToSnapshot(),
                null);
        }

        GrantState? conflictingGrant = _grants.Values
            .FirstOrDefault(grant =>
                string.Equals(
                    grant.LaneId,
                    lane.LaneId,
                    StringComparison.Ordinal));
        if (conflictingGrant is not null)
        {
            return Deny(
                FixedLaneExemptionGrantStatus.ConflictingGrant,
                conflictingGrant.RobotId);
        }
        if (occupants.Length > 0)
        {
            return Deny(
                FixedLaneExemptionGrantStatus.LaneOccupied,
                occupants[0]);
        }

        FixedLaneExemptionGrantStatus routeStatus =
            ValidateRouteCore(
                request,
                lane,
                out int reverseCellCount,
                maxApproachCells);
        if (routeStatus != FixedLaneExemptionGrantStatus.Granted)
        {
            return Deny(routeStatus);
        }

        long token = _nextToken;
        if (_nextToken == long.MaxValue)
        {
            throw new InvalidOperationException(
                "固定车道豁免令牌已耗尽，不能继续发放。");
        }
        _nextToken++;
        int firstInLane = 0;
        while (firstInLane < request.PlannedRouteCells.Count
               && !lane.Contains(
                   request.PlannedRouteCells[firstInLane]))
        {
            firstInLane++;
        }
        GridPosition[] approachCells = request.PlannedRouteCells
            .Skip(1)
            .Take(Math.Max(0, firstInLane - 1))
            .ToArray();
        var state = new GrantState(
            token,
            request.RobotId,
            lane.LaneId,
            -lane.Direction,
            tick,
            MaxConsecutiveReverseCells,
            usedReverseCells: 0,
            request.CurrentCell,
            request.PlannedRouteCells[firstInLane],
            approachCells,
            request.PlannedRouteCells);
        _grants.Add(request.RobotId, state);
        GrantedCount++;
        return new FixedLaneExemptionDecision(
            FixedLaneExemptionGrantStatus.Granted,
            state.ToSnapshot(),
            null);
    }

    /// <summary>
    /// 判断一次相邻移动能否提交。此方法不推进车辆位置，也不释放已批准许可。
    /// </summary>
    public FixedLaneTransitionAdmission EvaluateTransition(
        string robotId,
        GridPosition from,
        GridPosition to)
    {
        ValidateRobotId(robotId);
        if (!IsValidTransition(from, to))
        {
            return Denied(
                FixedLaneTransitionAdmissionStatus.InvalidTransition);
        }

        GrantState? ownGrant = _grants.TryGetValue(
            robotId,
            out GrantState? active)
            ? active
            : null;
        return EvaluateTransitionCore(
            robotId,
            from,
            to,
            ownGrant);
    }

    /// <summary>
    /// 在实际位移完成后提交门禁判断。只有获准移动才更新持证位置和反向格数；
    /// 车辆实际离开完整受限车道后释放许可。
    /// </summary>
    public FixedLaneTransitionAdmission TryCommitMove(
        string robotId,
        GridPosition from,
        GridPosition to,
        long tick)
    {
        if (tick < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(tick),
                tick,
                "移动提交拍不能为负。");
        }
        FixedLaneTransitionAdmission admission =
            EvaluateTransition(robotId, from, to);
        if (!admission.Allowed
            || admission.Status
                != FixedLaneTransitionAdmissionStatus.AllowedByExemption)
        {
            return admission;
        }

        GrantState grant = _grants[robotId];
        FixedTrafficLane lane = _lanesById[grant.LaneId];
        bool axialLaneStep = TryGetAxialLaneStep(
            lane,
            from,
            to,
            out _);
        if (!grant.HasEnteredLane)
        {
            if (grant.ApproachIndex
                < grant.ApproachCells.Count)
            {
                grant.ApproachIndex++;
                grant.CurrentCell = to;
                return admission;
            }
            grant.HasEnteredLane = true;
            if (axialLaneStep)
            {
                grant.UsedReverseCells++;
            }
            grant.CurrentCell = to;
            return admission;
        }

        if (axialLaneStep)
        {
            grant.UsedReverseCells++;
        }
        grant.CurrentCell = to;
        if (!lane.Contains(to))
        {
            _grants.Remove(robotId);
            ReleasedGrantCount++;
            return admission with { ReleasedGrant = true };
        }
        return admission;
    }

    /// <summary>
    /// 在不提交任何移动的前提下检查整段路线，并沿路线累计已经使用的反向格数。
    /// 获批车辆可在一次申请中连续提交多格时提前发现第二格起超出许可上限。
    /// </summary>
    public FixedLaneTransitionAdmission EvaluateRoute(
        string robotId,
        IReadOnlyList<GridPosition> route)
    {
        ValidateRobotId(robotId);
        ArgumentNullException.ThrowIfNull(route);
        if (route.Count == 0)
        {
            return new FixedLaneTransitionAdmission(
                true,
                FixedLaneTransitionAdmissionStatus.Allowed);
        }

        GrantState? simulatedGrant =
            _grants.TryGetValue(robotId, out GrantState? ownGrant)
                ? ownGrant.Clone()
                : null;
        bool usedExemption = false;
        for (int index = 1; index < route.Count; index++)
        {
            GridPosition from = route[index - 1];
            GridPosition to = route[index];
            if (!IsValidTransition(from, to))
            {
                return Denied(
                    FixedLaneTransitionAdmissionStatus
                        .InvalidTransition);
            }
            FixedLaneTransitionAdmission admission =
                EvaluateTransitionCore(
                    robotId,
                    from,
                    to,
                    simulatedGrant);
            if (!admission.Allowed)
            {
                return admission;
            }
            if (admission.Status
                != FixedLaneTransitionAdmissionStatus.AllowedByExemption)
            {
                continue;
            }

            usedExemption = true;
            simulatedGrant = AdvanceSimulatedGrant(
                simulatedGrant!,
                from,
                to);
        }
        return new FixedLaneTransitionAdmission(
            true,
            usedExemption
                ? FixedLaneTransitionAdmissionStatus.AllowedByExemption
                : FixedLaneTransitionAdmissionStatus.Allowed);
    }

    /// <summary>仅用于场景重置；正常释放必须由 TryCommitMove 证明实际驶出。</summary>
    public void Clear() => _grants.Clear();

    /// <summary>清空许可并重置运行计数，供场景恢复后重新开始确定性仿真。</summary>
    public void Reset()
    {
        _grants.Clear();
        _throughTraversals.Clear();
        _nextToken = 1;
        GrantedCount = 0;
        DeniedGrantCount = 0;
        ReleasedGrantCount = 0;
        RevokedBeforeEntryCount = 0;
    }

    /// <summary>
    /// 人工或恢复流程接管后只观察真实位置，不授权乘行。仍在车道时暂停原许可并
    /// 继续阻挡他车；确认实际驶出后释放。
    /// </summary>
    public bool ObserveOutsideExemptionAuthority(
        string robotId,
        GridPosition actualCell)
    {
        ValidateRobotId(robotId);
        if (!_grants.TryGetValue(
                robotId,
                out GrantState? grant))
        {
            return false;
        }
        FixedTrafficLane lane = _lanesById[grant.LaneId];
        if (!lane.Contains(actualCell))
        {
            _grants.Remove(robotId);
            ReleasedGrantCount++;
            return true;
        }
        grant.CurrentCell = actualCell;
        grant.Suspended = true;
        return false;
    }

    /// <summary>
    /// 只为尚未签入车道且真实位置仍在车道外的许可提供正常交通优先回收。
    /// 已进入者不能通过此入口撤销，仍须沿授权方向实际驶出。
    /// </summary>
    public bool TryRevokeBeforeEntry(
        string robotId,
        GridPosition actualCell)
    {
        ValidateRobotId(robotId);
        if (!_grants.TryGetValue(
                robotId,
                out GrantState? grant))
        {
            return false;
        }
        FixedTrafficLane lane = _lanesById[grant.LaneId];
        if (grant.HasEnteredLane
            || lane.Contains(actualCell)
            || actualCell != grant.CurrentCell)
        {
            return false;
        }
        _grants.Remove(robotId);
        RevokedBeforeEntryCount++;
        return true;
    }

    private FixedLaneTransitionAdmission EvaluateForGrantHolder(
        GrantState grant,
        GridPosition from,
        GridPosition to)
    {
        if (from != grant.CurrentCell)
        {
            return Denied(
                FixedLaneTransitionAdmissionStatus.DeniedStalePosition,
                grant.RobotId,
                grant.Token);
        }
        if (grant.Suspended)
        {
            return Denied(
                FixedLaneTransitionAdmissionStatus.DeniedGrantSuspended,
                grant.RobotId,
                grant.Token);
        }

        FixedTrafficLane lane = _lanesById[grant.LaneId];
        if (!grant.HasEnteredLane)
        {
            GridPosition expected = grant.ApproachIndex
                    < grant.ApproachCells.Count
                ? grant.ApproachCells[grant.ApproachIndex]
                : grant.EntryCell;
            if (to != expected)
            {
                return Denied(
                    FixedLaneTransitionAdmissionStatus.DeniedUnexpectedEntry,
                    grant.RobotId,
                    grant.Token);
            }
            return new FixedLaneTransitionAdmission(
                true,
                FixedLaneTransitionAdmissionStatus.AllowedByExemption,
                grant.Token);
        }

        bool axialLaneStep = TryGetAxialLaneStep(
            lane,
            from,
            to,
            out int step);
        if (lane.Contains(to))
        {
            if (!axialLaneStep
                || step != grant.ExemptDirection)
            {
                return Denied(
                    FixedLaneTransitionAdmissionStatus
                        .DeniedAgainstExemptionDirection,
                    grant.RobotId,
                    grant.Token);
            }
            return grant.UsedReverseCells >=
                    MaxConsecutiveReverseCells
                ? Denied(
                    FixedLaneTransitionAdmissionStatus
                        .DeniedExemptionDistanceExceeded,
                    grant.RobotId,
                    grant.Token)
                : new FixedLaneTransitionAdmission(
                    true,
                    FixedLaneTransitionAdmissionStatus
                        .AllowedByExemption,
                    grant.Token);
        }

        if (!axialLaneStep)
        {
            return new FixedLaneTransitionAdmission(
                true,
                FixedLaneTransitionAdmissionStatus.AllowedByExemption,
                grant.Token);
        }
        if (step != grant.ExemptDirection)
        {
            return Denied(
                FixedLaneTransitionAdmissionStatus
                    .DeniedAgainstExemptionDirection,
                grant.RobotId,
                grant.Token);
        }
        return grant.UsedReverseCells >=
                MaxConsecutiveReverseCells
            ? Denied(
                FixedLaneTransitionAdmissionStatus
                    .DeniedExemptionDistanceExceeded,
                grant.RobotId,
                grant.Token)
            : new FixedLaneTransitionAdmission(
                true,
                FixedLaneTransitionAdmissionStatus
                    .AllowedByExemption,
                grant.Token);
    }

    private FixedLaneTransitionAdmission EvaluateTransitionCore(
        string robotId,
        GridPosition from,
        GridPosition to,
        GrantState? ownGrant)
    {
        if (ownGrant is not null)
        {
            return EvaluateForGrantHolder(ownGrant, from, to);
        }

        if (_throughTraversals.TryGetValue(
                robotId,
                out ThroughTraversalState? through)
            && through.Index >= 0
            && through.Index < through.Route.Length - 1
            && through.Route[through.Index] == from
            && through.Route[through.Index + 1] == to)
        {
            return new FixedLaneTransitionAdmission(
                true,
                FixedLaneTransitionAdmissionStatus
                    .AllowedByRegisteredThroughTraversal,
                ReleasedGrant: false);
        }

        foreach (GrantState activeGrant in _grants.Values
                     .Where(grant => !string.Equals(
                         grant.RobotId,
                         robotId,
                         StringComparison.Ordinal))
                     .OrderBy(grant => grant.Token))
        {
            FixedTrafficLane lane =
                _lanesById[activeGrant.LaneId];
            if (lane.Contains(from) || lane.Contains(to))
            {
                return Denied(
                    FixedLaneTransitionAdmissionStatus
                        .DeniedLaneReservedForExemption,
                    activeGrant.RobotId);
            }
        }

        foreach (FixedTrafficLane lane in _layout.Lanes)
        {
            if (TryGetAxialLaneStep(
                    lane,
                    from,
                    to,
                    out int direction)
                && direction != lane.Direction)
            {
                return Denied(
                    FixedLaneTransitionAdmissionStatus
                        .DeniedFixedLaneDirection);
            }
        }

        return _layout.IsTransitionAllowed(from, to)
            ? new FixedLaneTransitionAdmission(
                true,
                FixedLaneTransitionAdmissionStatus.Allowed)
            : Denied(
                FixedLaneTransitionAdmissionStatus
                    .DeniedFixedLaneDirection);
    }

    private GrantState? AdvanceSimulatedGrant(
        GrantState grant,
        GridPosition from,
        GridPosition to)
    {
        FixedTrafficLane lane = _lanesById[grant.LaneId];
        bool axialLaneStep = TryGetAxialLaneStep(
            lane,
            from,
            to,
            out _);
        if (!grant.HasEnteredLane)
        {
            if (grant.ApproachIndex
                < grant.ApproachCells.Count)
            {
                grant.ApproachIndex++;
                grant.CurrentCell = to;
                return grant;
            }
            grant.HasEnteredLane = true;
            if (axialLaneStep)
            {
                grant.UsedReverseCells++;
            }
            grant.CurrentCell = to;
            return grant;
        }

        if (axialLaneStep)
        {
            grant.UsedReverseCells++;
        }
        grant.CurrentCell = to;
        return lane.Contains(to) ? grant : null;
    }

    private FixedLaneExemptionGrantStatus ValidateRouteCore(
        FixedLaneExemptionRequest request,
        FixedTrafficLane lane,
        out int reverseCellCount,
        int maxApproachCells = 0)
    {
        reverseCellCount = 0;
        IReadOnlyList<GridPosition> route =
            request.PlannedRouteCells;
        if (route[0] != request.CurrentCell)
        {
            return FixedLaneExemptionGrantStatus
                .RouteDoesNotStartAtCurrentCell;
        }
        for (int index = 0; index < route.Count; index++)
        {
            if (!_layout.Map.IsWalkable(route[index]))
            {
                return FixedLaneExemptionGrantStatus
                    .RouteContainsUnwalkableCell;
            }
            if (index > 0
                && !IsAdjacent(
                    route[index - 1],
                    route[index]))
            {
                return FixedLaneExemptionGrantStatus
                    .RouteContainsInvalidTransition;
            }
        }

        int firstInLane = -1;
        int lastInLane = -1;
        for (int index = 0; index < route.Count; index++)
        {
            if (!lane.Contains(route[index]))
            {
                continue;
            }
            if (firstInLane < 0)
            {
                firstInLane = index;
            }
            lastInLane = index;
        }
        if (firstInLane < 0)
        {
            return FixedLaneExemptionGrantStatus
                .RouteDoesNotEnterLaneImmediately;
        }
        if (firstInLane - 1 > maxApproachCells)
        {
            return FixedLaneExemptionGrantStatus
                .RouteApproachExceedsLimit;
        }
        for (int index = 0; index < route.Count; index++)
        {
            bool inLane = lane.Contains(route[index]);
            if (inLane
                && (index < firstInLane || index > lastInLane))
            {
                return FixedLaneExemptionGrantStatus
                    .RouteReentersLane;
            }
        }
        for (int index = firstInLane;
             index <= lastInLane;
             index++)
        {
            if (!lane.Contains(route[index]))
            {
                return FixedLaneExemptionGrantStatus
                    .RouteReentersLane;
            }
        }
        if (lastInLane == route.Count - 1)
        {
            return FixedLaneExemptionGrantStatus.RouteMustExitLane;
        }

        int exemptDirection = -lane.Direction;
        for (int index = 1; index < route.Count; index++)
        {
            GridPosition from = route[index - 1];
            GridPosition to = route[index];
            bool touchesTargetLane = lane.Contains(from)
                || lane.Contains(to);
            bool axialLaneStep = TryGetAxialLaneStep(
                lane,
                from,
                to,
                out int step);
            if (!_layout.IsTransitionAllowed(from, to)
                && !(touchesTargetLane
                     && axialLaneStep
                     && step == exemptDirection))
            {
                return FixedLaneExemptionGrantStatus
                    .OtherFixedLaneViolation;
            }
            if (!axialLaneStep)
            {
                continue;
            }
            if (step != exemptDirection)
            {
                return FixedLaneExemptionGrantStatus
                    .RouteContainsNormalDirection;
            }
            reverseCellCount++;
            if (reverseCellCount >
                MaxConsecutiveReverseCells)
            {
                return FixedLaneExemptionGrantStatus
                    .ReverseDistanceExceeded;
            }
        }
        return reverseCellCount == 0
            ? FixedLaneExemptionGrantStatus.ReverseMoveRequired
            : FixedLaneExemptionGrantStatus.Granted;
    }

    private static bool TryGetAxialLaneStep(
        FixedTrafficLane lane,
        GridPosition from,
        GridPosition to,
        out int direction)
    {
        direction = 0;
        if (!lane.Contains(from) && !lane.Contains(to))
        {
            return false;
        }
        if (lane.Axis == FixedTrafficLaneAxis.Column)
        {
            if (from.Column != lane.Coordinate
                || to.Column != lane.Coordinate
                || Math.Abs(to.Row - from.Row) != 1)
            {
                return false;
            }
            direction = Math.Sign(to.Row - from.Row);
            return true;
        }
        if (from.Row != lane.Coordinate
            || to.Row != lane.Coordinate
            || Math.Abs(to.Column - from.Column) != 1)
        {
            return false;
        }
        direction = Math.Sign(to.Column - from.Column);
        return true;
    }

    private bool IsValidTransition(
        GridPosition from,
        GridPosition to) =>
        IsAdjacent(from, to)
        && _layout.Map.IsWalkable(from)
        && _layout.Map.IsWalkable(to);

    private static bool IsAdjacent(
        GridPosition from,
        GridPosition to) =>
        Math.Abs(to.Row - from.Row)
        + Math.Abs(to.Column - from.Column) == 1;

    private FixedLaneExemptionDecision Deny(
        FixedLaneExemptionGrantStatus status,
        string? blockingRobotId = null)
    {
        DeniedGrantCount++;
        return new FixedLaneExemptionDecision(
            status,
            null,
            blockingRobotId);
    }

    private static FixedLaneTransitionAdmission Denied(
        FixedLaneTransitionAdmissionStatus status,
        string? blockingRobotId = null,
        long? grantToken = null) =>
        new(
            false,
            status,
            grantToken,
            blockingRobotId);

    private static void ValidateRobotId(string robotId)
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
                "机器人标识必须规范、非空、无控制字符且不超过 128 个字符。",
                nameof(robotId));
        }
    }

    private sealed class GrantState
    {
        public GrantState(
            long token,
            string robotId,
            string laneId,
            int exemptDirection,
            long grantedTick,
            int maxReverseCells,
            int usedReverseCells,
            GridPosition currentCell,
            GridPosition entryCell,
            IReadOnlyList<GridPosition> approachCells,
            IReadOnlyList<GridPosition> plannedRouteCells)
        {
            Token = token;
            RobotId = robotId;
            LaneId = laneId;
            ExemptDirection = exemptDirection;
            GrantedTick = grantedTick;
            MaxReverseCells = maxReverseCells;
            UsedReverseCells = usedReverseCells;
            CurrentCell = currentCell;
            EntryCell = entryCell;
            ApproachCells = Array.AsReadOnly(
                approachCells.ToArray());
            PlannedRouteCells = Array.AsReadOnly(
                plannedRouteCells.ToArray());
        }

        public long Token { get; }

        public string RobotId { get; }

        public string LaneId { get; }

        public int ExemptDirection { get; }

        public long GrantedTick { get; }

        public int MaxReverseCells { get; }

        public int UsedReverseCells { get; set; }

        public GridPosition EntryCell { get; }

        public IReadOnlyList<GridPosition> ApproachCells { get; }

        public IReadOnlyList<GridPosition> PlannedRouteCells { get; }

        public int ApproachIndex { get; set; }

        public GridPosition CurrentCell { get; set; }

        public bool HasEnteredLane { get; set; }

        public bool HasEntryReservation { get; set; }

        public bool Suspended { get; set; }

        public GrantState Clone()
        {
            var clone = new GrantState(
                Token,
                RobotId,
                LaneId,
                ExemptDirection,
                GrantedTick,
                MaxReverseCells,
                UsedReverseCells,
                CurrentCell,
                EntryCell,
                ApproachCells,
                PlannedRouteCells)
            {
                HasEnteredLane = HasEnteredLane,
                HasEntryReservation = HasEntryReservation,
                Suspended = Suspended,
                ApproachIndex = ApproachIndex,
            };
            return clone;
        }

        public FixedLaneExemptionGrantSnapshot ToSnapshot() =>
            new(
                Token,
                RobotId,
                LaneId,
                ExemptDirection,
                GrantedTick,
                MaxReverseCells,
                UsedReverseCells,
                HasEnteredLane,
                Suspended,
                CurrentCell,
                PlannedRouteCells);
    }

    private sealed class ThroughTraversalState(
        string laneId,
        GridPosition[] route)
    {
        public string LaneId { get; } = laneId;
        public GridPosition[] Route { get; } = route;
        public int Index { get; set; }
    }
}
