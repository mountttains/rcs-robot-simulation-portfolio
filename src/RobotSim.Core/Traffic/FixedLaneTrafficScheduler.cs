using RobotSim.Core.Map;
using RobotSim.Core.Pathfinding;

namespace RobotSim.Core.Traffic;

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
      IFleetPlanContentConstraintPolicy
{
    private readonly ITrafficScheduler _inner;
    private readonly MapTrafficLayout _layout;
    private Dictionary<string, int> _laneVehicleCounts =
        new(StringComparer.Ordinal);
    private readonly List<string> _reverseRequestSamples = new();
    private readonly List<string> _clearanceSamples = new();

    public FixedLaneTrafficScheduler(
        ITrafficScheduler inner,
        MapTrafficLayout layout,
        int reverseDirectionPenalty =
            PathCostModel.StepWeight * 12,
        int laneCongestionPenalty =
            0)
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
    }

    public string PolicyId =>
        nameof(FixedLaneTrafficScheduler);

    public bool AllocatesRoutes => _inner.AllocatesRoutes;

    public ITrafficScheduler InnerScheduler => _inner;

    public string? TrafficLayoutFingerprint =>
        _layout.LayoutFingerprint;

    public int ReverseDirectionPenalty { get; }

    public int LaneCongestionPenalty { get; }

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
                decisions.Add(
                    robot.RobotId,
                    DecideExistingPath(
                        robot,
                        innerDecision,
                        crossingOccupants,
                        cellOwners,
                        laneOccupants));
                continue;
            }

            decisions.Add(
                robot.RobotId,
                OverlayRoute(robot, innerDecision));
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

    private TrafficSchedulingDecision OverlayRoute(
        TrafficSchedulingRobotContext robot,
        TrafficSchedulingDecision innerDecision)
    {
        if (innerDecision.SelectedRouteIndex < 0
            || innerDecision.SelectedRouteIndex >=
                robot.RouteCandidates.Count)
        {
            return innerDecision;
        }

        TrafficRouteCandidate selected =
            robot.RouteCandidates[
                innerDecision.SelectedRouteIndex];
        if (_layout.IsRouteAllowed(selected.Cells))
        {
            return innerDecision;
        }

        ReverseDeferralCount++;
        ReverseRouteDeferralCount++;
        return new TrafficSchedulingDecision(
            robot.RobotId,
            TrafficSchedulingAction.DeferReservation,
            "fixed-lane-route-unavailable",
            innerDecision.SelectedRouteIndex);
    }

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
