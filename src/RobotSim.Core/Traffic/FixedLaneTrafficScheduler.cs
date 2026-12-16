using RobotSim.Core.Map;
using RobotSim.Core.Pathfinding;

namespace RobotSim.Core.Traffic;

public sealed record FixedLanePendingExemptionObservation(
    string RobotId,
    GridPosition TargetCell,
    IReadOnlyList<GridPosition> Route,
    string Reason);

public interface ITrafficSchedulingPendingExemptionSignal
{
    bool TryTakePendingExemption(
        string robotId,
        out FixedLanePendingExemptionObservation? observation);
}

/// <summary>
/// 在内层调度决定上叠加地图固定车道和交叉资源约束。内层已拒绝的申请不会被
/// 外层重新放行，最终空间所有权仍由 <see cref="ITrafficPolicy"/> 裁决。
/// </summary>
public sealed class FixedLaneTrafficScheduler
    : ITrafficScheduler,
      ITrafficSchedulerIdentity,
      ITrafficLayoutIdentity,
      ITrafficSchedulingRouteGuidance,
      ITrafficSchedulingTransitionGuidance,
      ITrafficSchedulerReset,
      IFleetPlanContentConstraintPolicy,
      ITrafficSchedulingPendingExemptionSignal
{
    private readonly ITrafficScheduler _inner;
    private readonly MapTrafficLayout _layout;
    private Dictionary<string, int> _laneVehicleCounts =
        new(StringComparer.Ordinal);
    private readonly List<string> _reverseRequestSamples = new();
    private readonly List<string> _clearanceSamples = new();
    private readonly Dictionary<string, long> _exemptionSuppressedUntil =
        new(StringComparer.Ordinal);
    private readonly HashSet<string> _revokedBeforeEntryThisTick =
        new(StringComparer.Ordinal);
    private readonly Dictionary<string, FixedLanePendingExemptionObservation>
        _pendingExemptionSignals = new(StringComparer.Ordinal);

    public FixedLaneTrafficScheduler(
        ITrafficScheduler inner,
        MapTrafficLayout layout,
        int reverseDirectionPenalty =
            PathCostModel.StepWeight * 12,
        int laneCongestionPenalty =
            0,
        FixedLaneExemptionOptions? exemptionOptions = null)
    {
        ArgumentNullException.ThrowIfNull(inner);
        ArgumentNullException.ThrowIfNull(layout);
        if (reverseDirectionPenalty < 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(reverseDirectionPenalty),
                reverseDirectionPenalty,
                "固定车道反向代价必须为正。");
        }
        if (laneCongestionPenalty < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(laneCongestionPenalty),
                laneCongestionPenalty,
                "固定车道拥挤代价不能为负。");
        }

        _inner = inner;
        _layout = layout;
        ReverseDirectionPenalty = reverseDirectionPenalty;
        LaneCongestionPenalty = laneCongestionPenalty;
        ExemptionOptions =
            exemptionOptions ?? FixedLaneExemptionOptions.Disabled;
        if (ExemptionOptions.MaxConsecutiveReverseCells is < 1 or > 16)
        {
            throw new ArgumentOutOfRangeException(
                nameof(exemptionOptions),
                ExemptionOptions.MaxConsecutiveReverseCells,
                "固定车道豁免距离必须在 1..16 格内。");
        }
        if (ExemptionOptions.ActivationFailureCooldownTicks
            is < 0 or > 1000)
        {
            throw new ArgumentOutOfRangeException(
                nameof(exemptionOptions),
                ExemptionOptions.ActivationFailureCooldownTicks,
                "豁免激活失败冷却必须在 0..1000 tick 内。");
        }
        ExemptionGate = ExemptionOptions.Enabled
            ? new FixedLaneExemptionGate(
                layout,
                ExemptionOptions.MaxConsecutiveReverseCells,
                ExemptionOptions.BlockLaneBeforeEntry)
            : null;
    }

    public string PolicyId =>
        ExemptionOptions.Enabled
            ? $"{nameof(FixedLaneTrafficScheduler)}" +
              $"(exemption=max{ExemptionOptions.MaxConsecutiveReverseCells}" +
              $";cooldown{ExemptionOptions.ActivationFailureCooldownTicks})" +
              (ExemptionOptions.RevokeBeforeEntryOnNormalDemand
                  ? ";revokeBeforeEntry1"
                  : string.Empty) +
              (ExemptionOptions.GrantOnlyOnEntryReservation
                  ? ";entryReservationOnly"
                  : string.Empty)
              + (ExemptionOptions.DeferUntilPreEntryProof
                  ? ";preEntryProof"
                  : string.Empty)
              + (ExemptionOptions.IndependentPendingDispatch
                  ? ";independentPendingDispatch"
                  : string.Empty)
            : nameof(FixedLaneTrafficScheduler);

    public bool AllocatesRoutes => _inner.AllocatesRoutes;

    public ITrafficScheduler InnerScheduler => _inner;

    public string? TrafficLayoutFingerprint =>
        _layout.LayoutFingerprint;

    public int ReverseDirectionPenalty { get; }

    public int LaneCongestionPenalty { get; }

    public FixedLaneExemptionOptions ExemptionOptions { get; }

    public FixedLaneExemptionGate? ExemptionGate { get; }

    public MapTrafficLayout Layout => _layout;

    public long ReverseDeferralCount { get; private set; }

    public long ReversePlanValidationCount { get; private set; }

    public long ReverseRequestDeferralCount { get; private set; }

    public long ReverseRouteDeferralCount { get; private set; }

    public IReadOnlyList<string> ReverseRequestSamples =>
        _reverseRequestSamples.AsReadOnly();

    public long CrossingDeferralCount { get; private set; }

    public long CrossingAdmissionCount { get; private set; }

    public long LaneClearanceDeferralCount { get; private set; }

    public long LaneCapacityDeferralCount { get; private set; }

    public long ExemptionDeferralCount { get; private set; }

    public long ExemptionExistingPathDeferralCount { get; private set; }

    public long ExemptionActivationDeferralCount { get; private set; }

    public long ExemptionExistingPathDirectionDeniedCount { get; private set; }

    public long ExemptionExistingPathReservedDeniedCount { get; private set; }

    public long ExemptionPlannedCount { get; private set; }

    public long ExemptionActivationAttemptCount { get; private set; }

    public long ExemptionPreEntryProofDeferralCount { get; private set; }

    public long ExemptionActiveGrantRobotTicks { get; private set; }

    public long ExemptionUnenteredGrantRobotTicks { get; private set; }

    public long ExemptionMaximumObservedGrantAgeTicks { get; private set; }

    public void Reset()
    {
        ExemptionGate?.Reset();
        _exemptionSuppressedUntil.Clear();
        _revokedBeforeEntryThisTick.Clear();
        _pendingExemptionSignals.Clear();
        _laneVehicleCounts.Clear();
        _reverseRequestSamples.Clear();
        _clearanceSamples.Clear();
        ReverseDeferralCount = 0;
        ReversePlanValidationCount = 0;
        ReverseRequestDeferralCount = 0;
        ReverseRouteDeferralCount = 0;
        CrossingDeferralCount = 0;
        CrossingAdmissionCount = 0;
        LaneClearanceDeferralCount = 0;
        LaneCapacityDeferralCount = 0;
        ExemptionDeferralCount = 0;
        ExemptionExistingPathDeferralCount = 0;
        ExemptionActivationDeferralCount = 0;
        ExemptionExistingPathDirectionDeniedCount = 0;
        ExemptionExistingPathReservedDeniedCount = 0;
        ExemptionPlannedCount = 0;
        ExemptionActivationAttemptCount = 0;
        ExemptionPreEntryProofDeferralCount = 0;
        ExemptionActiveGrantRobotTicks = 0;
        ExemptionUnenteredGrantRobotTicks = 0;
        ExemptionMaximumObservedGrantAgeTicks = 0;
    }

    public FixedLaneExemptionRuntimeSnapshot
        CaptureExemptionRuntimeSnapshot()
    {
        if (ExemptionGate is null)
        {
            return FixedLaneExemptionRuntimeSnapshot.Disabled;
        }
        return new FixedLaneExemptionRuntimeSnapshot(
            Enabled: true,
            ExemptionOptions.MaxConsecutiveReverseCells,
            ExemptionOptions.ActivationFailureCooldownTicks,
            ExemptionPlannedCount,
            ExemptionActivationAttemptCount,
            ExemptionGate.GrantedCount,
            ExemptionGate.DeniedGrantCount,
            ExemptionGate.ReleasedGrantCount,
            ExemptionGate.RevokedBeforeEntryCount,
            ExemptionDeferralCount,
            ExemptionExistingPathDeferralCount,
            ExemptionActivationDeferralCount,
            ExemptionGate.ActiveGrantCount,
            ExemptionGate.CaptureGrants(),
            ExemptionPreEntryProofDeferralCount,
            ExemptionActiveGrantRobotTicks,
            ExemptionUnenteredGrantRobotTicks,
            ExemptionMaximumObservedGrantAgeTicks);
    }

    public bool TryTakePendingExemption(
        string robotId,
        out FixedLanePendingExemptionObservation? observation)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        return _pendingExemptionSignals.Remove(
            robotId,
            out observation);
    }

    public IReadOnlyDictionary<GridPosition, int>
        CreatePathCellPenalties(
            GridPosition start,
            GridPosition goal)
    {
        var penalties = new Dictionary<GridPosition, int>();
        foreach (FixedTrafficLane lane in _layout.Lanes)
        {
            int desiredStep = lane.Axis ==
                    FixedTrafficLaneAxis.Column
                ? Math.Sign(goal.Row - start.Row)
                : Math.Sign(goal.Column - start.Column);
            if (desiredStep == 0
                || lane.Direction == desiredStep)
            {
                int congestedPenalty = Math.Min(
                    int.MaxValue / 255,
                    _laneVehicleCounts.GetValueOrDefault(
                        lane.LaneId) *
                    LaneCongestionPenalty);
                if (congestedPenalty == 0)
                {
                    continue;
                }
                for (int offset = lane.Minimum;
                     offset <= lane.Maximum;
                     offset++)
                {
                    penalties[lane.CellAt(offset)] =
                        congestedPenalty;
                }
                continue;
            }

            for (int offset = lane.Minimum;
                 offset <= lane.Maximum;
                 offset++)
            {
                penalties[lane.CellAt(offset)] =
                    ReverseDirectionPenalty;
            }
        }
        return penalties;
    }

    public IReadOnlySet<(
        GridPosition From,
        GridPosition To)> CreateForbiddenTransitions() =>
        _layout.ForbiddenTransitions;

    public TrafficSchedulingPlan Schedule(
        TrafficSchedulingRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!string.Equals(
                request.TrafficLayoutFingerprint,
                _layout.LayoutFingerprint,
                StringComparison.Ordinal)
            || !string.Equals(
                request.MapFingerprint,
                _layout.MapFingerprint,
                StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                "交通调度请求的地图或固定布局身份缺失，或与调度器布局不一致。");
        }
        _revokedBeforeEntryThisTick.Clear();
        ReconcileExemptionGrants(request);
        ExemptionGate?.ObserveThroughTraversals(
            request.Robots.Select(robot =>
                (robot.RobotId, robot.CurrentCell)));
        TrafficSchedulingPlan innerPlan = _inner.Schedule(request);
        innerPlan.ValidateFor(request);
        Dictionary<string, TrafficSchedulingDecision>
            innerDecisions = innerPlan.Decisions.ToDictionary(
                decision => decision.RobotId,
                StringComparer.Ordinal);
        Dictionary<
            string,
            HashSet<string>> crossingOccupants =
                BuildCrossingOccupants(request);
        Dictionary<GridPosition, string> cellOwners =
            BuildCellOwners(request);
        Dictionary<string, HashSet<string>> laneOccupants =
            BuildLaneOccupants(request);
        RevokeBeforeEntryGrantsForNormalDemand(request);
        if (ExemptionGate is not null)
        {
            foreach (FixedLaneExemptionGrantSnapshot snapshot in
                     ExemptionGate.CaptureGrants())
            {
                TrafficSchedulingRobotContext? holder =
                    request.Robots.FirstOrDefault(robot =>
                        string.Equals(
                            robot.RobotId,
                            snapshot.RobotId,
                            StringComparison.Ordinal));
                if (holder is not null)
                {
                    GridPosition next = holder.CurrentCell;
                    if (snapshot.PlannedRouteCells is { Count: > 0 } route)
                    {
                        int index = -1;
                        for (int candidate = 0;
                             candidate < route.Count;
                             candidate++)
                        {
                            if (route[candidate] == holder.CurrentCell)
                            {
                                index = candidate;
                                break;
                            }
                        }
                        if (index >= 0 && index < route.Count - 1)
                        {
                            next = route[index + 1];
                        }
                    }
                    ExemptionGate.ObserveHeldCells(
                        snapshot.RobotId,
                        holder.HeldCells,
                        holder.RequestedSegment?.Contains(
                            next) == true);
                }
            }
            foreach (FixedLaneExemptionGrantSnapshot grant in
                     ExemptionGate.CaptureGrants())
            {
                long age = Math.Max(
                    0,
                    request.Tick - grant.GrantedTick);
                ExemptionActiveGrantRobotTicks++;
                if (!grant.HasEnteredLane)
                {
                    ExemptionUnenteredGrantRobotTicks++;
                }
                ExemptionMaximumObservedGrantAgeTicks = Math.Max(
                    ExemptionMaximumObservedGrantAgeTicks,
                    age);
            }
        }
        Dictionary<string, HashSet<string>> projectedLaneOccupants =
            ExemptionGate is null
                ? laneOccupants
                : CloneLaneOccupants(laneOccupants);
        if (ExemptionGate is not null
            && ExemptionOptions.YieldToExistingNormalDemand)
        {
            foreach (TrafficSchedulingRobotContext robot in request.Robots)
            {
                IEnumerable<IReadOnlyList<GridPosition>> routes =
                    new IReadOnlyList<GridPosition>[]
                    {
                        robot.RequestedSegment
                            ?? Array.Empty<GridPosition>(),
                        robot.RemainingPathCells,
                    };
                foreach (FixedTrafficLane lane in _layout.Lanes)
                {
                    bool demandsLane = routes.Any(route =>
                        Enumerable.Range(1, Math.Max(0, route.Count - 1))
                            .Any(index =>
                                (lane.Contains(route[index - 1])
                                    || lane.Contains(route[index]))
                                && _layout.IsTransitionAllowed(
                                    route[index - 1],
                                    route[index])));
                    if (demandsLane)
                    {
                        if (!projectedLaneOccupants.TryGetValue(
                                lane.LaneId,
                                out HashSet<string>? projected))
                        {
                            projected = new HashSet<string>(
                                StringComparer.Ordinal);
                            projectedLaneOccupants.Add(
                                lane.LaneId,
                                projected);
                        }
                        projected.Add(robot.RobotId);
                    }
                }
            }
        }
        _laneVehicleCounts = laneOccupants.ToDictionary(
            pair => pair.Key,
            pair => pair.Value.Count,
            StringComparer.Ordinal);
        var decisions =
            new Dictionary<string, TrafficSchedulingDecision>(
                StringComparer.Ordinal);

        foreach (TrafficSchedulingRobotContext robot in
                 request.Robots
                     .OrderByDescending(item =>
                         WaitAge(request.Tick, item))
                     .ThenByDescending(item =>
                         item.TaskPriority)
                     .ThenBy(
                         item => item.RobotId,
                         StringComparer.Ordinal))
        {
            TrafficSchedulingDecision innerDecision =
                innerDecisions[robot.RobotId];
            if (innerDecision.Action ==
                    TrafficSchedulingAction.DeferReservation
                || !robot.IsTrafficDecisionCandidate)
            {
                decisions.Add(robot.RobotId, innerDecision);
                continue;
            }

            if (robot.HasActivePath
                || robot.HasPreparedPath)
            {
                TrafficSchedulingDecision? existingDecision =
                    ExemptionGate is not null
                    && robot.HasActivePath
                    && !HasSuspendedExemptionGrant(
                        robot.RobotId)
                        ? TryActivateExemptionIfNeeded(
                            robot,
                            projectedLaneOccupants,
                            request.Tick)
                        : null;
                if (existingDecision is null
                    && ExemptionGate is not null
                    && robot.NeedsReservationRequest
                    && !HasSuspendedExemptionGrant(
                        robot.RobotId)
                    && robot.RequestedSegment is { Count: > 0 } segment)
                {
                    existingDecision =
                        AuthorizeExistingPathWithExemption(
                            robot,
                            segment);
                }
                existingDecision ??= DecideExistingPath(
                        robot,
                        innerDecision,
                        crossingOccupants,
                        cellOwners,
                        laneOccupants);
                decisions.Add(
                    robot.RobotId,
                    existingDecision);
                if (existingDecision.Action
                        == TrafficSchedulingAction.Proceed
                    && ExemptionGate is not null
                    && robot.NeedsReservationRequest
                    && robot.RequestedSegment is { } requested)
                {
                    RecordProjectedLaneEntrants(
                        robot.RobotId,
                        requested,
                        projectedLaneOccupants);
                }
                continue;
            }

            TrafficSchedulingDecision routeDecision = OverlayRoute(
                robot,
                innerDecision,
                projectedLaneOccupants,
                request.Tick,
                request.AdmissionTransaction);
            decisions.Add(robot.RobotId, routeDecision);
            if (routeDecision.Action
                    == TrafficSchedulingAction.Proceed
                && ExemptionGate is not null
                && routeDecision.SelectedRouteIndex >= 0
                && routeDecision.SelectedRouteIndex
                    < robot.RouteCandidates.Count)
            {
                RecordProjectedLaneEntrants(
                    robot.RobotId,
                    robot.RouteCandidates[
                        routeDecision.SelectedRouteIndex].Cells,
                    projectedLaneOccupants);
            }
        }

        return new TrafficSchedulingPlan(
            request.Robots
                .Select(robot => decisions[robot.RobotId])
                .ToArray());
    }

    public FleetPlanContentValidation Validate(
        FleetPlanContentSnapshot candidate)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        var issues = new List<FleetPlanContentIssue>();
        foreach (FleetPlanRobotContent robot in candidate.Robots)
        {
            if (_layout.IsRouteAllowed(robot.Cells))
            {
                continue;
            }
            if (ExemptionGate is not null
                && robot.Source == FleetPathInstallSource.Scheduler
                && (ExemptionGate.EvaluateRoute(
                        robot.RobotId,
                        robot.Cells).Allowed
                    || ExemptionGate.EvaluatePlannedRouteEligibility(
                        robot.RobotId,
                        robot.Cells)
                    == FixedLaneExemptionGrantStatus.Granted))
            {
                continue;
            }

            ReverseDeferralCount++;
            ReversePlanValidationCount++;
            issues.Add(new FleetPlanContentIssue(
                "fixed-lane-reverse",
                $"机器人 {robot.RobotId} 的计划包含固定车道反向移动。"));
        }
        return new FleetPlanContentValidation(
            Array.AsReadOnly(issues
                .OrderBy(
                    issue => issue.Code,
                    StringComparer.Ordinal)
                .ThenBy(
                    issue => issue.Detail,
                    StringComparer.Ordinal)
                .ToArray()));
    }

    private TrafficSchedulingDecision DecideExistingPath(
        TrafficSchedulingRobotContext robot,
        TrafficSchedulingDecision innerDecision,
        Dictionary<string, HashSet<string>> crossingOccupants,
        Dictionary<GridPosition, string> cellOwners,
        Dictionary<string, HashSet<string>> laneOccupants)
    {
        if (!robot.NeedsReservationRequest)
        {
            return innerDecision;
        }

        if (TryFindLaneClearanceBlocker(
                robot,
                cellOwners,
                out GridPosition blockedCell,
                out string? blockingRobotId))
        {
            LaneClearanceDeferralCount++;
            if (_clearanceSamples.Count < 12)
            {
                _clearanceSamples.Add(
                    $"{robot.RobotId}:{blockedCell}:{blockingRobotId}");
            }
            return new TrafficSchedulingDecision(
                robot.RobotId,
                TrafficSchedulingAction.DeferReservation,
                $"fixed-lane-ahead-blocked:{blockedCell}",
                -1,
                new[] { blockingRobotId! });
        }

        if (!TryAdmitLaneCapacity(
                robot,
                laneOccupants,
                out string? laneReason,
                out IReadOnlyList<string> laneBlockers))
        {
            return new TrafficSchedulingDecision(
                robot.RobotId,
                TrafficSchedulingAction.DeferReservation,
                laneReason!,
                -1,
                laneBlockers);
        }

        if (!TryAdmitCrossings(
                robot,
                crossingOccupants,
                cellOwners,
                out int admittedCrossingCount,
                out string? reason,
                out IReadOnlyList<string> blockers))
        {
            return new TrafficSchedulingDecision(
                robot.RobotId,
                TrafficSchedulingAction.DeferReservation,
                reason!,
                -1,
                blockers);
        }

        if (admittedCrossingCount > 0)
        {
            CrossingAdmissionCount++;
            return new TrafficSchedulingDecision(
                robot.RobotId,
                TrafficSchedulingAction.Proceed,
                "fixed-lane-crossing-admitted",
                innerDecision.SelectedRouteIndex);
        }
        return innerDecision;
    }

    private bool TryRegisterAtomicThroughTraversal(
        TrafficSchedulingRobotContext robot,
        TrafficRouteCandidate selected,
        ITrafficSchedulingAdmissionTransaction? admissionTransaction)
    {
        if (ExemptionGate is null
            || ExemptionOptions.BlockLaneBeforeEntry
            || admissionTransaction is null
            || selected.Cells.Count < 3)
        {
            return false;
        }
        FixedLaneExemptionGrantSnapshot[] unentered =
            ExemptionGate.CaptureGrants()
                .Where(grant =>
                    !grant.HasEnteredLane
                    && !string.Equals(
                        grant.RobotId,
                        robot.RobotId,
                        StringComparison.Ordinal))
                .ToArray();
        if (unentered.Length == 0)
        {
            return false;
        }
        foreach (FixedTrafficLane lane in _layout.Lanes)
        {
            if (!unentered.Any(grant => string.Equals(
                    grant.LaneId,
                    lane.LaneId,
                    StringComparison.Ordinal)))
            {
                continue;
            }
            int first = -1;
            for (int index = 0;
                 index < selected.Cells.Count;
                 index++)
            {
                if (lane.Contains(selected.Cells[index]))
                {
                    first = index;
                    break;
                }
            }
            if (first < 0)
            {
                continue;
            }
            int last = first;
            while (last + 1 < selected.Cells.Count
                   && lane.Contains(selected.Cells[last + 1]))
            {
                last++;
            }
            if (last + 1 >= selected.Cells.Count
                || selected.Cells.Skip(last + 1).Any(lane.Contains)
                || !_layout.IsTransitionAllowed(
                    selected.Cells[last],
                    selected.Cells[last + 1])
                || first > 0
                    && !_layout.IsTransitionAllowed(
                        selected.Cells[first - 1],
                        selected.Cells[first]))
            {
                continue;
            }
            if (!admissionTransaction.TryReserve(
                    robot.RobotId,
                    selected.Cells))
            {
                continue;
            }
            ExemptionGate.RegisterThroughTraversal(
                robot.RobotId,
                lane.LaneId,
                selected.Cells);
            return true;
        }
        return false;
    }

    private TrafficSchedulingDecision OverlayRoute(
        TrafficSchedulingRobotContext robot,
        TrafficSchedulingDecision innerDecision,
        Dictionary<string, HashSet<string>> projectedLaneOccupants,
        long tick,
        ITrafficSchedulingAdmissionTransaction? admissionTransaction)
    {
        if (_revokedBeforeEntryThisTick.Contains(robot.RobotId))
        {
            return new TrafficSchedulingDecision(
                robot.RobotId,
                TrafficSchedulingAction.DeferReservation,
                "fixed-lane-exemption-revoked-before-entry",
                innerDecision.SelectedRouteIndex,
                RequiresRouteReplan: true);
        }
        if (innerDecision.SelectedRouteIndex < 0
            || innerDecision.SelectedRouteIndex >=
                robot.RouteCandidates.Count)
        {
            return innerDecision;
        }

        TrafficRouteCandidate selected =
            robot.RouteCandidates[
                innerDecision.SelectedRouteIndex];
        FixedLaneExemptionGrantSnapshot[] grants =
            ExemptionGate is null
                ? Array.Empty<
                    FixedLaneExemptionGrantSnapshot>()
                : ExemptionGate.CaptureGrants()
                    .Where(grant => string.Equals(
                        grant.RobotId,
                        robot.RobotId,
                        StringComparison.Ordinal))
                    .ToArray();
        bool hasActiveGrant = grants.Any(grant =>
            !grant.Suspended);
        bool hasSuspendedGrant = grants.Any(grant =>
            grant.Suspended);
        if (ExemptionOptions.IndependentPendingDispatch
            && hasActiveGrant
            && ExemptionGate!.TryGetGrantRoute(
                robot.RobotId,
                out _,
                out IReadOnlyList<GridPosition>? grantedRoute)
            && grantedRoute is { Count: > 1 })
        {
            int grantedRouteIndex = robot.RouteCandidates
                .Select((candidate, index) =>
                    (candidate, index))
                .Where(item =>
                    item.candidate.Cells.SequenceEqual(grantedRoute))
                .Select(item => item.index)
                .FirstOrDefault(-1);
            return grantedRouteIndex >= 0
                ? new TrafficSchedulingDecision(
                    robot.RobotId,
                    TrafficSchedulingAction.Proceed,
                    "fixed-lane-exemption-route-token",
                    grantedRouteIndex)
                : new TrafficSchedulingDecision(
                    robot.RobotId,
                    TrafficSchedulingAction.DeferReservation,
                    "fixed-lane-exemption-route-token-required",
                    robot.RouteCandidates.Count > 0 ? 0 : -1,
                    RequiresRouteReplan: false);
        }
        if (TryRegisterAtomicThroughTraversal(
                robot,
                selected,
                admissionTransaction))
        {
            return new TrafficSchedulingDecision(
                robot.RobotId,
                TrafficSchedulingAction.Proceed,
                "fixed-lane-atomic-through-traversal",
                innerDecision.SelectedRouteIndex);
        }
        int configuredExemptionIndex = -1;
        if (ExemptionGate is not null
            && !hasActiveGrant
            && !hasSuspendedGrant)
        {
            for (int index = 0;
                 index < robot.RouteCandidates.Count;
                 index++)
            {
                if (string.Equals(
                        robot.RouteCandidates[index].CandidateId,
                        FixedLaneExemptionSuffixes.CandidateId,
                        StringComparison.Ordinal))
                {
                    configuredExemptionIndex = index;
                    break;
                }
            }
            if (configuredExemptionIndex >= 0
                && !IsExemptionSuppressed(
                    robot.RobotId,
                    tick))
            {
                TrafficRouteCandidate configured =
                    robot.RouteCandidates[
                        configuredExemptionIndex];
                FixedTrafficLane? immediateLane =
                    FindImmediateExemptionLane(
                        robot,
                        configured.Cells);
                FixedLaneExemptionDecision? candidateGrant =
                    immediateLane is null
                        || ExemptionOptions.GrantOnlyOnEntryReservation
                        ? null
                        : TryGrantExemptionCandidate(
                            robot,
                            configured.Cells,
                            immediateLane,
                            projectedLaneOccupants,
                            tick);
                if (candidateGrant is
                    {
                        Status: FixedLaneExemptionGrantStatus.Granted,
                    })
                {
                    return new TrafficSchedulingDecision(
                        robot.RobotId,
                        TrafficSchedulingAction.Proceed,
                        "fixed-lane-exemption-granted",
                        configuredExemptionIndex);
                }
                if ((ExemptionOptions.DeferUntilPreEntryProof
                        || ExemptionOptions.IndependentPendingDispatch)
                    && candidateGrant is
                    {
                        Status:
                            FixedLaneExemptionGrantStatus.LaneOccupied
                            or FixedLaneExemptionGrantStatus
                                .ConflictingGrant,
                    })
                {
                    // 入口真实不可执行时不安装无许可逆行路径，也不退回硬单向
                    // 永久丢弃本拍豁免机会；任务保持待分发，下一拍重新证明。
                    ExemptionPreEntryProofDeferralCount++;
                    if (ExemptionOptions.IndependentPendingDispatch)
                    {
                        _pendingExemptionSignals[robot.RobotId] =
                            new FixedLanePendingExemptionObservation(
                                robot.RobotId,
                                configured.Cells[^1],
                                Array.AsReadOnly(
                                    configured.Cells.ToArray()),
                                candidateGrant.Status.ToString());
                    }
                    return DeferExemptionGrant(
                        robot.RobotId,
                        candidateGrant,
                        configuredExemptionIndex,
                        requiresRouteReplan: false);
                }
                if (candidateGrant is null
                    && !ExemptionOptions.DeferUntilPreEntryProof
                    && ExemptionGate.EvaluatePlannedRouteEligibility(
                        robot.RobotId,
                        configured.Cells)
                    == FixedLaneExemptionGrantStatus.Granted)
                {
                    ExemptionPlannedCount++;
                    return new TrafficSchedulingDecision(
                        robot.RobotId,
                        TrafficSchedulingAction.Proceed,
                        "fixed-lane-exemption-planned",
                        configuredExemptionIndex);
                }
                if (innerDecision.SelectedRouteIndex
                        == configuredExemptionIndex
                    && candidateGrant is not null)
                {
                    return DeferExemptionGrant(
                        robot.RobotId,
                        candidateGrant,
                        configuredExemptionIndex);
                }
            }
        }
        if (configuredExemptionIndex >= 0
            && IsExemptionSuppressed(
                robot.RobotId,
                tick)
            && innerDecision.SelectedRouteIndex
                == configuredExemptionIndex)
        {
            for (int fallbackIndex = 0;
                 fallbackIndex < robot.RouteCandidates.Count;
                 fallbackIndex++)
            {
                if (fallbackIndex == configuredExemptionIndex
                    || !_layout.IsRouteAllowed(
                        robot.RouteCandidates[
                            fallbackIndex].Cells))
                {
                    continue;
                }
                return new TrafficSchedulingDecision(
                    robot.RobotId,
                    TrafficSchedulingAction.Proceed,
                    "fixed-lane-exemption-suppressed",
                    fallbackIndex);
            }
        }
        if (_layout.IsRouteAllowed(selected.Cells))
        {
            if (hasSuspendedGrant)
            {
                return innerDecision;
            }
            FixedLaneTransitionAdmission? admission =
                ExemptionGate?.EvaluateRoute(
                    robot.RobotId,
                    selected.Cells);
            if (admission is { Allowed: false })
            {
                return DeferExemption(
                    robot.RobotId,
                    admission,
                    innerDecision.SelectedRouteIndex);
            }
            return innerDecision;
        }

        if (ExemptionGate is not null && hasActiveGrant)
        {
            FixedLaneTransitionAdmission admission =
                ExemptionGate.EvaluateRoute(
                    robot.RobotId,
                    selected.Cells);
            if (admission.Allowed)
            {
                return new TrafficSchedulingDecision(
                    robot.RobotId,
                    TrafficSchedulingAction.Proceed,
                    "fixed-lane-exemption-route-authorized",
                    innerDecision.SelectedRouteIndex);
            }
            return DeferExemption(
                robot.RobotId,
                admission,
                innerDecision.SelectedRouteIndex);
        }

        if (ExemptionGate is not null)
        {
            FixedLaneExemptionDecision? grant =
                ExemptionOptions.GrantOnlyOnEntryReservation
                    ? null
                    : GrantExemptionCandidate(
                        robot,
                        selected,
                        projectedLaneOccupants,
                        tick);
            if (grant is not null)
            {
                if (grant.Status
                    == FixedLaneExemptionGrantStatus.Granted)
                {
                    return new TrafficSchedulingDecision(
                        robot.RobotId,
                        TrafficSchedulingAction.Proceed,
                        "fixed-lane-exemption-granted",
                        innerDecision.SelectedRouteIndex);
                }
                if (grant.Status
                    == FixedLaneExemptionGrantStatus.AlreadyGranted)
                {
                    return new TrafficSchedulingDecision(
                        robot.RobotId,
                        TrafficSchedulingAction.Proceed,
                        "fixed-lane-exemption-route-authorized",
                        innerDecision.SelectedRouteIndex);
                }
                return DeferExemptionGrant(
                    robot.RobotId,
                    grant,
                    innerDecision.SelectedRouteIndex);
            }
            if (ExemptionOptions.GrantOnlyOnEntryReservation
                && ExemptionGate.EvaluatePlannedRouteEligibility(
                    robot.RobotId,
                    selected.Cells)
                    == FixedLaneExemptionGrantStatus.Granted)
            {
                ExemptionPlannedCount++;
                return new TrafficSchedulingDecision(
                    robot.RobotId,
                    TrafficSchedulingAction.Proceed,
                    "fixed-lane-exemption-planned",
                    innerDecision.SelectedRouteIndex);
            }
        }

        ReverseDeferralCount++;
        ReverseRouteDeferralCount++;
        return new TrafficSchedulingDecision(
            robot.RobotId,
            TrafficSchedulingAction.DeferReservation,
            "fixed-lane-route-unavailable",
            innerDecision.SelectedRouteIndex);
    }

    private FixedLaneExemptionDecision? GrantExemptionCandidate(
        TrafficSchedulingRobotContext robot,
        TrafficRouteCandidate candidate,
        Dictionary<string, HashSet<string>> projectedLaneOccupants,
        long tick)
    {
        if (ExemptionGate is null)
        {
            return null;
        }
        FixedTrafficLane? lane =
            FindSingleExemptionLane(candidate.Cells);
        if (lane is null)
        {
            return null;
        }
        return TryGrantExemptionCandidate(
            robot,
            candidate.Cells,
            lane,
            projectedLaneOccupants,
            tick);
    }

    private FixedLaneExemptionDecision?
        TryGrantExemptionCandidate(
            TrafficSchedulingRobotContext robot,
            IReadOnlyList<GridPosition> route,
            FixedTrafficLane lane,
            Dictionary<string, HashSet<string>> projectedLaneOccupants,
            long tick,
            int maxApproachCells = 0)
    {
        if (robot.HeldCells.Any(lane.Contains)
            || lane.Contains(robot.CurrentCell))
        {
            return new FixedLaneExemptionDecision(
                FixedLaneExemptionGrantStatus.LaneAlreadyHeldByRobot,
                null,
                null);
        }
        string[] occupants =
            projectedLaneOccupants.TryGetValue(
                lane.LaneId,
                out HashSet<string>? projected)
                ? projected
                    .Where(id => !string.Equals(
                        id,
                        robot.RobotId,
                        StringComparison.Ordinal))
                    .OrderBy(
                        id => id,
                        StringComparer.Ordinal)
                    .ToArray()
                : Array.Empty<string>();
        return ExemptionGate!.TryGrant(
            new FixedLaneExemptionRequest(
                robot.RobotId,
                lane.LaneId,
                robot.CurrentCell,
                route),
            occupants,
            tick,
            maxApproachCells);
    }

    private FixedTrafficLane? FindImmediateExemptionLane(
        TrafficSchedulingRobotContext robot,
        IReadOnlyList<GridPosition> route,
        int maxApproachCells = 0)
    {
        if (ExemptionGate is null || route.Count == 0)
        {
            return null;
        }
        foreach (FixedTrafficLane lane in _layout.Lanes)
        {
            if (!route.Any(lane.Contains)
                || ExemptionGate.EvaluateRouteEligibility(
                    new FixedLaneExemptionRequest(
                        robot.RobotId,
                        lane.LaneId,
                        robot.CurrentCell,
                        route),
                    maxApproachCells)
                != FixedLaneExemptionGrantStatus.Granted)
            {
                continue;
            }
            return lane;
        }
        return null;
    }

    private void ReconcileExemptionGrants(
        TrafficSchedulingRequest request)
    {
        if (ExemptionGate is null)
        {
            return;
        }
        foreach (FixedLaneExemptionGrantSnapshot grant in
                 ExemptionGate.CaptureGrants())
        {
            TrafficSchedulingRobotContext? robot =
                request.Robots.FirstOrDefault(candidate =>
                    string.Equals(
                        candidate.RobotId,
                        grant.RobotId,
                        StringComparison.Ordinal));
            if (robot is null)
            {
                throw new InvalidOperationException(
                    $"固定车道豁免持证机器人 {grant.RobotId} " +
                    "缺少本拍交通上下文；不得静默释放许可。");
            }
            if (grant.Suspended
                || !robot.IsTrafficDecisionCandidate
                || robot.IsRecovering)
            {
                ExemptionGate.ObserveOutsideExemptionAuthority(
                    grant.RobotId,
                    robot.CurrentCell);
                continue;
            }
            if (robot.CurrentCell == grant.CurrentCell)
            {
                continue;
            }

            FixedLaneTransitionAdmission admission =
                ExemptionGate.TryCommitMove(
                    grant.RobotId,
                    grant.CurrentCell,
                    robot.CurrentCell,
                    request.Tick);
            if (!admission.Allowed)
            {
                throw new InvalidOperationException(
                    $"固定车道豁免持证机器人 {grant.RobotId} " +
                    $"从 {grant.CurrentCell} 移动到 " +
                    $"{robot.CurrentCell} 未通过提交门禁：" +
                    admission.Status);
            }
        }
    }

    private void RevokeBeforeEntryGrantsForNormalDemand(
        TrafficSchedulingRequest request)
    {
        if (ExemptionGate is null
            || !ExemptionOptions.RevokeBeforeEntryOnNormalDemand)
        {
            return;
        }
        foreach (FixedLaneExemptionGrantSnapshot grant in
                 ExemptionGate.CaptureGrants())
        {
            if (grant.HasEnteredLane || grant.Suspended)
            {
                continue;
            }
            FixedTrafficLane? lane = _layout.Lanes.FirstOrDefault(candidate =>
                string.Equals(
                    candidate.LaneId,
                    grant.LaneId,
                    StringComparison.Ordinal));
            if (lane is null)
            {
                continue;
            }
            bool normalDemand = request.Robots.Any(robot =>
                !string.Equals(
                    robot.RobotId,
                    grant.RobotId,
                    StringComparison.Ordinal)
                && robot.IsTrafficDecisionCandidate
                && !robot.IsRecovering
                && HasNormalLaneDemand(robot, lane));
            if (normalDemand
                && ExemptionGate.TryRevokeBeforeEntry(
                    grant.RobotId,
                    grant.CurrentCell))
            {
                _revokedBeforeEntryThisTick.Add(grant.RobotId);
            }
        }
    }

    private bool HasNormalLaneDemand(
        TrafficSchedulingRobotContext robot,
        FixedTrafficLane lane)
    {
        IEnumerable<IReadOnlyList<GridPosition>> routes =
            new IReadOnlyList<GridPosition>[]
            {
                robot.RequestedSegment ?? Array.Empty<GridPosition>(),
                robot.RemainingPathCells,
            }.Concat(robot.RouteCandidates.Select(candidate => candidate.Cells));
        foreach (IReadOnlyList<GridPosition> route in routes)
        {
            for (int index = 1; index < route.Count; index++)
            {
                GridPosition from = route[index - 1];
                GridPosition to = route[index];
                if ((lane.Contains(from) || lane.Contains(to))
                    && _layout.IsTransitionAllowed(from, to))
                {
                    return true;
                }
            }
        }
        return false;
    }

    private TrafficSchedulingDecision?
        TryActivateExemptionIfNeeded(
            TrafficSchedulingRobotContext robot,
            Dictionary<string, HashSet<string>> projectedLaneOccupants,
            long tick)
    {
        if (ExemptionOptions.GrantOnlyOnEntryReservation
            && (!robot.NeedsReservationRequest
                || robot.RequestedSegment is not { Count: > 0 }))
        {
            return null;
        }
        bool hasActiveGrant = ExemptionGate!.CaptureGrants().Any(grant =>
            string.Equals(
                grant.RobotId,
                robot.RobotId,
                StringComparison.Ordinal));
        IReadOnlyList<GridPosition> remainingRoute =
            robot.RemainingPathCells.Count == 0
                ? Array.Empty<GridPosition>()
                : robot.RemainingPathCells[0] == robot.CurrentCell
                    ? robot.RemainingPathCells
                    : new[] { robot.CurrentCell }
                        .Concat(robot.RemainingPathCells)
                        .ToArray();
        if (!hasActiveGrant
            && remainingRoute.Count > 0)
        {
            FixedTrafficLane? immediateLane =
                FindImmediateExemptionLane(
                    robot,
                    remainingRoute,
                    maxApproachCells:
                        ExemptionOptions.GrantOnlyOnEntryReservation
                            ? 0
                            : 1);
            if (immediateLane is not null)
            {
                ExemptionActivationAttemptCount++;
                FixedLaneExemptionDecision grant =
                    TryGrantExemptionCandidate(
                        robot,
                        remainingRoute,
                        immediateLane,
                        projectedLaneOccupants,
                        tick,
                        maxApproachCells: 1)!;
                if (grant.Status
                    == FixedLaneExemptionGrantStatus.Granted)
                {
                    return null;
                }
                if (grant.Status
                    != FixedLaneExemptionGrantStatus.AlreadyGranted)
                {
                    bool fallbackRequired =
                        grant.Status is
                            FixedLaneExemptionGrantStatus.LaneOccupied
                            or FixedLaneExemptionGrantStatus
                                .ConflictingGrant
                            or FixedLaneExemptionGrantStatus
                                .LaneAlreadyHeldByRobot;
                    if (fallbackRequired)
                    {
                        SuppressExemption(
                            robot.RobotId,
                            tick);
                    }
                    ExemptionActivationDeferralCount++;
                    return DeferExemptionGrant(
                        robot.RobotId,
                        grant,
                        requiresRouteReplan: fallbackRequired);
                }
            }
        }

        return null;
    }

    private TrafficSchedulingDecision?
        AuthorizeExistingPathWithExemption(
            TrafficSchedulingRobotContext robot,
            IReadOnlyList<GridPosition> requestedSegment)
    {
        FixedLaneTransitionAdmission admission =
            ExemptionGate!.EvaluateRoute(
                robot.RobotId,
                requestedSegment);
        if (admission.Allowed)
        {
            return null;
        }
        if (_revokedBeforeEntryThisTick.Contains(robot.RobotId))
        {
            ExemptionExistingPathDeferralCount++;
            ExemptionDeferralCount++;
            return new TrafficSchedulingDecision(
                robot.RobotId,
                TrafficSchedulingAction.DeferReservation,
                "fixed-lane-exemption-revoked-before-entry",
                -1,
                null,
                RequiresRouteReplan: true);
        }
        if (admission.Status
            == FixedLaneTransitionAdmissionStatus
                .DeniedFixedLaneDirection)
        {
            ExemptionExistingPathDirectionDeniedCount++;
        }
        else if (admission.Status
                 == FixedLaneTransitionAdmissionStatus
                     .DeniedLaneReservedForExemption)
        {
            ExemptionExistingPathReservedDeniedCount++;
        }
        ExemptionExistingPathDeferralCount++;
        return DeferExemption(robot.RobotId, admission);
    }

    private TrafficSchedulingDecision DeferExemption(
        string robotId,
        FixedLaneTransitionAdmission admission,
        int selectedRouteIndex = -1)
    {
        ExemptionDeferralCount++;
        return admission.Status switch
        {
            FixedLaneTransitionAdmissionStatus
                .DeniedLaneReservedForExemption =>
                new TrafficSchedulingDecision(
                    robotId,
                    TrafficSchedulingAction.DeferReservation,
                    "fixed-lane-reserved-for-exemption",
                    selectedRouteIndex,
                    admission.BlockingRobotId is { } blocker
                        ? new[] { blocker }
                        : null),
            FixedLaneTransitionAdmissionStatus
                .DeniedFixedLaneDirection =>
                new TrafficSchedulingDecision(
                    robotId,
                    TrafficSchedulingAction.DeferReservation,
                    "fixed-lane-exemption-required",
                    selectedRouteIndex),
            FixedLaneTransitionAdmissionStatus
                .DeniedAgainstExemptionDirection =>
                new TrafficSchedulingDecision(
                    robotId,
                    TrafficSchedulingAction.DeferReservation,
                    "fixed-lane-exemption-direction",
                    selectedRouteIndex),
            FixedLaneTransitionAdmissionStatus
                .DeniedExemptionDistanceExceeded =>
                new TrafficSchedulingDecision(
                    robotId,
                    TrafficSchedulingAction.DeferReservation,
                    "fixed-lane-exemption-distance",
                    selectedRouteIndex),
            FixedLaneTransitionAdmissionStatus
                .DeniedUnexpectedEntry =>
                new TrafficSchedulingDecision(
                    robotId,
                    TrafficSchedulingAction.DeferReservation,
                    "fixed-lane-exemption-entry",
                    selectedRouteIndex),
            FixedLaneTransitionAdmissionStatus
                .DeniedGrantSuspended =>
                new TrafficSchedulingDecision(
                    robotId,
                    TrafficSchedulingAction.DeferReservation,
                    "fixed-lane-exemption-suspended",
                    selectedRouteIndex,
                    null,
                    RequiresRouteReplan: true),
            _ => throw new InvalidOperationException(
                $"固定车道豁免路线包含不可恢复的内部状态：" +
                admission.Status),
        };
    }

    private TrafficSchedulingDecision DeferExemptionGrant(
        string robotId,
        FixedLaneExemptionDecision grantDecision,
        int selectedRouteIndex = -1,
        bool requiresRouteReplan = false)
    {
        ExemptionDeferralCount++;
        string reason = grantDecision.Status switch
        {
            FixedLaneExemptionGrantStatus.LaneOccupied =>
                "fixed-lane-exemption-lane-occupied",
            FixedLaneExemptionGrantStatus.ConflictingGrant =>
                "fixed-lane-exemption-conflict",
            FixedLaneExemptionGrantStatus.ReverseDistanceExceeded =>
                "fixed-lane-exemption-distance",
            FixedLaneExemptionGrantStatus.RouteContainsNormalDirection =>
                "fixed-lane-exemption-direction",
            _ => "fixed-lane-exemption-request-rejected",
        };
        return new TrafficSchedulingDecision(
            robotId,
            TrafficSchedulingAction.DeferReservation,
            reason,
            selectedRouteIndex,
            grantDecision.BlockingRobotId is { } blocker
                ? new[] { blocker }
                : null,
            requiresRouteReplan);
    }

    private bool IsExemptionSuppressed(
        string robotId,
        long tick)
    {
        if (!_exemptionSuppressedUntil.TryGetValue(
                robotId,
                out long untilTick))
        {
            return false;
        }
        if (tick < untilTick)
        {
            return true;
        }
        _exemptionSuppressedUntil.Remove(robotId);
        return false;
    }

    private bool HasSuspendedExemptionGrant(
        string robotId) =>
        ExemptionGate?.CaptureGrants().Any(grant =>
            grant.Suspended
            && string.Equals(
                grant.RobotId,
                robotId,
                StringComparison.Ordinal)) == true;

    private void SuppressExemption(
        string robotId,
        long tick)
    {
        if (ExemptionOptions.ActivationFailureCooldownTicks == 0)
        {
            return;
        }
        long untilTick;
        try
        {
            untilTick = checked(
                tick +
                ExemptionOptions.ActivationFailureCooldownTicks);
        }
        catch (OverflowException)
        {
            untilTick = long.MaxValue;
        }
        _exemptionSuppressedUntil[robotId] =
            untilTick;
    }

    private FixedTrafficLane? FindSingleExemptionLane(
        IReadOnlyList<GridPosition> cells)
    {
        FixedTrafficLane? found = null;
        for (int index = 1; index < cells.Count; index++)
        {
            GridPosition from = cells[index - 1];
            GridPosition to = cells[index];
            if (!_layout.TryGetLaneForTransition(
                    from,
                    to,
                    out FixedTrafficLane? lane)
                || lane is null
                || _layout.IsTransitionAllowed(from, to))
            {
                continue;
            }
            if (found is not null
                && !string.Equals(
                    found.LaneId,
                    lane.LaneId,
                    StringComparison.Ordinal))
            {
                return null;
            }
            found = lane;
        }
        return found;
    }

    private void RecordProjectedLaneEntrants(
        string robotId,
        IReadOnlyList<GridPosition> cells,
        Dictionary<string, HashSet<string>> projectedLaneOccupants)
    {
        foreach (FixedTrafficLane lane in _layout.Lanes)
        {
            if (!cells.Any(lane.Contains))
            {
                continue;
            }
            if (!projectedLaneOccupants.TryGetValue(
                    lane.LaneId,
                    out HashSet<string>? occupants))
            {
                occupants = new HashSet<string>(
                    StringComparer.Ordinal);
                projectedLaneOccupants.Add(
                    lane.LaneId,
                    occupants);
            }
            occupants.Add(robotId);
        }
    }

    private static Dictionary<string, HashSet<string>>
        CloneLaneOccupants(
            Dictionary<string, HashSet<string>> source) =>
        source.ToDictionary(
            pair => pair.Key,
            pair => new HashSet<string>(
                pair.Value,
                StringComparer.Ordinal),
            StringComparer.Ordinal);

    private Dictionary<string, HashSet<string>>
        BuildCrossingOccupants(
            TrafficSchedulingRequest request)
    {
        var occupants =
            new Dictionary<string, HashSet<string>>(
                StringComparer.Ordinal);
        foreach (TrafficSchedulingRobotContext robot in
                 request.Robots)
        {
            foreach (GridPosition cell in robot.HeldCells)
            {
                if (!_layout.TryGetCrossing(
                        cell,
                        out TrafficCrossingResource? crossing))
                {
                    continue;
                }
                AddOccupant(
                    occupants,
                    crossing!.CrossingId,
                    robot.RobotId);
            }
        }
        return occupants;
    }

    private Dictionary<string, HashSet<string>>
        BuildLaneOccupants(
            TrafficSchedulingRequest request)
    {
        var occupants =
            new Dictionary<string, HashSet<string>>(
                StringComparer.Ordinal);
        foreach (TrafficSchedulingRobotContext robot in
                 request.Robots)
        {
            foreach (FixedTrafficLane lane in
                     _layout.Lanes)
            {
                if (!robot.HeldCells.Any(lane.Contains))
                {
                    continue;
                }
                AddOccupant(
                    occupants,
                    lane.LaneId,
                    robot.RobotId);
            }
        }
        return occupants;
    }

    private bool TryAdmitLaneCapacity(
        TrafficSchedulingRobotContext robot,
        Dictionary<string, HashSet<string>> laneOccupants,
        out string? reason,
        out IReadOnlyList<string> blockers)
    {
        FixedTrafficLane[] entered = _layout.Lanes
            .Where(lane =>
                lane.MaxVehicles < int.MaxValue
                && robot.RequestedSegment!.Any(
                    lane.Contains)
                && !robot.HeldCells.Any(lane.Contains))
            .OrderBy(lane => lane.LaneId, StringComparer.Ordinal)
            .ToArray();
        foreach (FixedTrafficLane lane in entered)
        {
            if (!laneOccupants.TryGetValue(
                    lane.LaneId,
                    out HashSet<string>? occupants))
            {
                continue;
            }
            string[] ordered = occupants
                .Where(id => !string.Equals(
                    id,
                    robot.RobotId,
                    StringComparison.Ordinal))
                .OrderBy(id => id, StringComparer.Ordinal)
                .ToArray();
            if (ordered.Length < lane.MaxVehicles)
            {
                continue;
            }
            LaneCapacityDeferralCount++;
            reason =
                $"fixed-lane-capacity-full:{lane.LaneId}";
            blockers = Array.AsReadOnly(ordered);
            return false;
        }
        foreach (FixedTrafficLane lane in entered)
        {
            AddOccupant(
                laneOccupants,
                lane.LaneId,
                robot.RobotId);
        }
        reason = null;
        blockers = Array.Empty<string>();
        return true;
    }

    private static Dictionary<GridPosition, string>
        BuildCellOwners(
            TrafficSchedulingRequest request)
    {
        var owners =
            new Dictionary<GridPosition, string>();
        foreach (TrafficSchedulingRobotContext robot in
                 request.Robots)
        {
            foreach (GridPosition cell in robot.HeldCells)
            {
                owners[cell] = robot.RobotId;
            }
        }
        return owners;
    }

    private bool TryFindLaneClearanceBlocker(
        TrafficSchedulingRobotContext robot,
        IReadOnlyDictionary<GridPosition, string> cellOwners,
        out GridPosition blockedCell,
        out string? blockingRobotId)
    {
        blockedCell = default;
        blockingRobotId = null;
        IReadOnlyList<GridPosition> remaining =
            robot.RemainingPathCells;
        if (remaining.Count < 2
            || robot.RequestedSegment is not { Count: > 0 })
        {
            return false;
        }
        GridPosition requestedLast =
            robot.RequestedSegment[^1];
        int index = -1;
        for (int candidate = 0;
             candidate < remaining.Count;
             candidate++)
        {
            if (remaining[candidate] == requestedLast)
            {
                index = candidate;
                break;
            }
        }
        if (index < 0 || index + 1 >= remaining.Count
            || !_layout.TryGetLaneForTransition(
                remaining[index],
                remaining[index + 1],
                out FixedTrafficLane? lane)
            || lane is null)
        {
            return false;
        }
        int last =
            Math.Min(
                remaining.Count - 1,
                index + lane.ClearAheadCells);
        for (int lookaheadIndex = index + 1;
             lookaheadIndex <= last;
             lookaheadIndex++)
        {
            if (lookaheadIndex > index + 1
                && (!_layout.TryGetLaneForTransition(
                        remaining[lookaheadIndex - 1],
                        remaining[lookaheadIndex],
                        out FixedTrafficLane? nextLane)
                    || !string.Equals(
                        nextLane?.LaneId,
                        lane.LaneId,
                        StringComparison.Ordinal)))
            {
                break;
            }
            GridPosition lookahead =
                remaining[lookaheadIndex];
            if (!cellOwners.TryGetValue(
                    lookahead,
                    out string? owner)
                || string.Equals(
                    owner,
                    robot.RobotId,
                    StringComparison.Ordinal))
            {
                continue;
            }
            blockedCell = lookahead;
            blockingRobotId = owner;
            return true;
        }
        return false;
    }

    private bool TryAdmitCrossings(
        TrafficSchedulingRobotContext robot,
        Dictionary<string, HashSet<string>> crossingOccupants,
        IReadOnlyDictionary<GridPosition, string> cellOwners,
        out int admittedCrossingCount,
        out string? reason,
        out IReadOnlyList<string> blockers)
    {
        TrafficCrossingResource[] entered = robot
            .RequestedSegment!
            .Select(cell =>
                _layout.TryGetCrossing(
                    cell,
                    out TrafficCrossingResource? crossing)
                    ? crossing
                    : null)
            .Where(crossing => crossing is not null)
            .Distinct()
            .Where(crossing => !robot.HeldCells.Any(
                crossing!.Contains))
            .Cast<TrafficCrossingResource>()
            .OrderBy(
                crossing => crossing.CrossingId,
                StringComparer.Ordinal)
            .ToArray();
        foreach (TrafficCrossingResource crossing in entered)
        {
            GridPosition? exitCell =
                FindCrossingExitCell(robot, crossing);
            if (exitCell is { } exit
                && cellOwners.TryGetValue(
                    exit,
                    out string? exitOwner)
                && !string.Equals(
                    exitOwner,
                    robot.RobotId,
                    StringComparison.Ordinal))
            {
                CrossingDeferralCount++;
                admittedCrossingCount = 0;
                reason =
                    $"fixed-crossing-exit-blocked:{crossing.CrossingId}:{exit}";
                blockers = new[] { exitOwner };
                return false;
            }
            if (!crossingOccupants.TryGetValue(
                    crossing.CrossingId,
                    out HashSet<string>? occupants))
            {
                continue;
            }

            string[] orderedBlockers = occupants
                .Where(id => !string.Equals(
                    id,
                    robot.RobotId,
                    StringComparison.Ordinal))
                .OrderBy(id => id, StringComparer.Ordinal)
                .ToArray();
            if (orderedBlockers.Length <
                crossing.Capacity)
            {
                continue;
            }

            CrossingDeferralCount++;
            admittedCrossingCount = 0;
            reason =
                $"fixed-crossing-capacity-full:{crossing.CrossingId}";
            blockers = Array.AsReadOnly(orderedBlockers);
            return false;
        }

        foreach (TrafficCrossingResource crossing in entered)
        {
            AddOccupant(
                crossingOccupants,
                crossing.CrossingId,
                robot.RobotId);
        }
        admittedCrossingCount = entered.Length;
        reason = null;
        blockers = Array.Empty<string>();
        return true;
    }

    private static GridPosition? FindCrossingExitCell(
        TrafficSchedulingRobotContext robot,
        TrafficCrossingResource crossing)
    {
        IReadOnlyList<GridPosition> remaining =
            robot.RemainingPathCells;
        if (remaining.Count == 0)
        {
            return null;
        }
        for (int index = remaining.Count - 1;
             index >= 0;
             index--)
        {
            if (!crossing.Contains(remaining[index]))
            {
                continue;
            }
            for (int next = index + 1;
                 next < remaining.Count;
                 next++)
            {
                if (!crossing.Contains(remaining[next]))
                {
                    return remaining[next];
                }
            }
            return null;
        }
        return null;
    }

    private static void AddOccupant(
        Dictionary<string, HashSet<string>> occupants,
        string crossingId,
        string robotId)
    {
        if (!occupants.TryGetValue(
                crossingId,
                out HashSet<string>? ids))
        {
            ids = new HashSet<string>(
                StringComparer.Ordinal);
            occupants.Add(crossingId, ids);
        }
        ids.Add(robotId);
    }

    private static int WaitAge(
        long tick,
        TrafficSchedulingRobotContext robot) =>
        robot.SchedulingWaitSinceTick < 0
            ? 0
            : (int)Math.Clamp(
                tick - robot.SchedulingWaitSinceTick,
                0,
                int.MaxValue);

}
