using RobotSim.Core.Map;
using RobotSim.Core.Pathfinding;

namespace RobotSim.Core.Traffic;

public enum TrafficDirectionalLaneAxis
{
    Column = 1,
    Row = 2,
}

/// <summary>指定纵向车道允许的行驶方向。</summary>
public sealed record TrafficDirectionalLane
{
    public TrafficDirectionalLane(
        string laneId,
        int coordinate,
        int minimum,
        int maximum,
        int direction,
        TrafficDirectionalLaneAxis axis =
            TrafficDirectionalLaneAxis.Column,
        bool enforceDirection = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(laneId);
        if (!Enum.IsDefined(axis)
            || coordinate < 0
            || minimum < 0
            || maximum < minimum
            || direction is not (-1 or 1))
        {
            throw new ArgumentException(
                "车道必须具有非负范围、已定义轴和 -1/1 方向。");
        }

        LaneId = laneId;
        Axis = axis;
        Coordinate = coordinate;
        Minimum = minimum;
        Maximum = maximum;
        Direction = direction;
        EnforceDirection = enforceDirection;
    }

    public string LaneId { get; }

    public TrafficDirectionalLaneAxis Axis { get; }

    public int Coordinate { get; }

    public int Minimum { get; }

    public int Maximum { get; }

    public int Direction { get; }

    public bool EnforceDirection { get; }

    public bool Contains(GridPosition cell) =>
        (Axis == TrafficDirectionalLaneAxis.Column
            ? cell.Column == Coordinate
              && cell.Row >= Minimum
              && cell.Row <= Maximum
            : cell.Row == Coordinate
              && cell.Column >= Minimum
              && cell.Column <= Maximum);
}

/// <summary>
/// 用显式分车道方向组织双向主干，并选择符合方向约束的路线候选。
/// </summary>
/// <remarks>
/// 控制只作用于每条纵向车道，不把整条主干锁成同一方向。路径规划先获得
/// 反向车道软代价；调度器再拒绝仍包含反向纵向移动的候选。不同车道和横向
/// 工作带可并行，最终原子预约仍由 TRAF 裁决。
/// </remarks>
public sealed class DirectionalLaneTrafficScheduler
    : ITrafficScheduler,
      ITrafficSchedulerIdentity,
      ITrafficSchedulingRouteGuidance,
      IFleetPlanContentOwnershipPolicy,
      IFleetPlanContentConstraintPolicy
{
    private readonly IReadOnlyList<TrafficDirectionalLane> _lanes;
    private readonly List<string> _rejectionSamples = new();

    public DirectionalLaneTrafficScheduler(
        IReadOnlyList<TrafficDirectionalLane> lanes,
        int reverseDirectionPenalty = PathCostModel.StepWeight * 12)
    {
        ArgumentNullException.ThrowIfNull(lanes);
        TrafficDirectionalLane[] snapshot = lanes.ToArray();
        if (snapshot.Length == 0
            || snapshot.Any(lane => lane is null)
            || snapshot
                .GroupBy(lane => (lane.Axis, lane.Coordinate))
                .Any(group => group.Count() > 1)
            || reverseDirectionPenalty < 1)
        {
            throw new ArgumentException(
                "方向车道必须非空、每列唯一且反向代价为正。");
        }

        _lanes = Array.AsReadOnly(snapshot);
        ReverseDirectionPenalty = reverseDirectionPenalty;
    }

    public string PolicyId =>
        nameof(DirectionalLaneTrafficScheduler);

    public bool AllocatesRoutes => true;

    public bool RequiresDisjointActivePaths => false;

    public int ReverseDirectionPenalty { get; }

    public IReadOnlyList<TrafficDirectionalLane> Lanes => _lanes;

    public long ReverseRejectionCount { get; private set; }

    public long HeadOnRejectionCount { get; private set; }

    public long RouteUnavailableCount { get; private set; }

    public IReadOnlyList<string> RejectionSamples =>
        _rejectionSamples.AsReadOnly();

    public FleetPlanContentValidation Validate(
        FleetPlanContentSnapshot candidate)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        var issues = new List<FleetPlanContentIssue>();
        foreach (FleetPlanRobotContent robot in candidate.Robots)
        {
            int reverse = CountReverseMovements(robot.Cells);
            if (reverse > 0)
            {
                ReverseRejectionCount++;
                AddSample(
                    $"reverse:{robot.RobotId}:{reverse}:" +
                    $"{CellText(robot.Cells)}");
                issues.Add(new(
                    "directional-lane-reverse",
                    $"机器人 {robot.RobotId} 的活动路径包含 " +
                    $"{reverse} 段反向车道移动。"));
            }
        }

        FleetPlanRobotContent[] robots = candidate.Robots
            .OrderBy(robot => robot.RobotId, StringComparer.Ordinal)
            .ToArray();
        for (int left = 0; left < robots.Length; left++)
        {
            HashSet<(GridPosition From, GridPosition To)> edges =
                DirectedEdges(robots[left].Cells);
            for (int right = left + 1;
                 right < robots.Length;
                 right++)
            {
                bool headOn = robots[right].Cells
                    .Zip(
                        robots[right].Cells.Skip(1),
                        (from, to) => (From: to, To: from))
                    .Any(edges.Contains);
                if (headOn)
                {
                    HeadOnRejectionCount++;
                    AddSample(
                        $"head-on:{robots[left].RobotId}:" +
                        $"{robots[right].RobotId}");
                    issues.Add(new(
                        "directional-lane-head-on",
                        $"机器人 {robots[left].RobotId} 与 " +
                        $"{robots[right].RobotId} 的活动路径含有" +
                        "相向同边移动。"));
                }
            }
        }

        return new FleetPlanContentValidation(
            Array.AsReadOnly(issues
                .Distinct()
                .OrderBy(issue => issue.Code, StringComparer.Ordinal)
                .ThenBy(issue => issue.Detail, StringComparer.Ordinal)
                .ToArray()));
    }

    public IReadOnlyDictionary<GridPosition, int> CreatePathCellPenalties(
        GridPosition start,
        GridPosition goal)
    {
        var penalties = new Dictionary<GridPosition, int>();
        foreach (TrafficDirectionalLane lane in _lanes)
        {
            int desiredStep = lane.Axis ==
                    TrafficDirectionalLaneAxis.Column
                ? Math.Sign(goal.Row - start.Row)
                : Math.Sign(goal.Column - start.Column);
            if (desiredStep == 0 || lane.Direction == desiredStep)
            {
                continue;
            }

            for (int offset = lane.Minimum;
                 offset <= lane.Maximum;
                 offset++)
            {
                GridPosition cell = lane.Axis ==
                        TrafficDirectionalLaneAxis.Column
                    ? new GridPosition(offset, lane.Coordinate)
                    : new GridPosition(lane.Coordinate, offset);
                penalties[cell] = ReverseDirectionPenalty;
            }
        }

        return penalties;
    }

    public TrafficSchedulingPlan Schedule(
        TrafficSchedulingRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var decisions = new List<TrafficSchedulingDecision>(
            request.Robots.Count);
        foreach (TrafficSchedulingRobotContext robot in request.Robots
                     .OrderBy(item => item.RobotId, StringComparer.Ordinal))
        {
            if (!robot.IsTrafficDecisionCandidate)
            {
                decisions.Add(new TrafficSchedulingDecision(
                    robot.RobotId,
                    TrafficSchedulingAction.Proceed,
                    "outside-global-traffic-scheduling",
                    -1));
                continue;
            }

            if (robot.HasActivePath || robot.HasPreparedPath)
            {
                decisions.Add(new TrafficSchedulingDecision(
                    robot.RobotId,
                    TrafficSchedulingAction.Proceed,
                    robot.HasActivePath
                        ? "directional-lane-active"
                        : "directional-lane-prepared",
                    -1));
                continue;
            }

            int? selected = robot.RouteCandidates
                .Select((candidate, index) => (
                    Index: index,
                    Violations: CountReverseMovements(candidate.Cells),
                    Seconds: EffectiveTravelSeconds(candidate),
                    Cells: candidate.Cells.Count))
                .Where(item => item.Violations == 0)
                .OrderBy(item => item.Seconds)
                .ThenBy(item => item.Cells)
                .ThenBy(item => item.Index)
                .Select(item => (int?)item.Index)
                .FirstOrDefault();
            if (selected is { } index)
            {
                decisions.Add(new TrafficSchedulingDecision(
                    robot.RobotId,
                    TrafficSchedulingAction.Proceed,
                    "directional-lane-route-selected",
                    index));
            }
            else
            {
                RouteUnavailableCount++;
                decisions.Add(new TrafficSchedulingDecision(
                    robot.RobotId,
                    TrafficSchedulingAction.DeferReservation,
                    robot.RouteCandidates.Count > 0
                        ? "directional-lane-route-unavailable"
                        : "directional-lane-path-not-ready",
                    robot.RouteCandidates.Count > 0 ? 0 : -1));
            }
        }

        return new TrafficSchedulingPlan(decisions);
    }

    private int CountReverseMovements(
        IReadOnlyList<GridPosition> path)
    {
        int violations = 0;
        for (int index = 1; index < path.Count; index++)
        {
            GridPosition previous = path[index - 1];
            GridPosition current = path[index];
            int rowStep = Math.Sign(current.Row - previous.Row);
            int columnStep = Math.Sign(
                current.Column - previous.Column);
            TrafficDirectionalLane? lane = _lanes.FirstOrDefault(
                candidate =>
                    candidate.Axis ==
                        TrafficDirectionalLaneAxis.Column
                        && columnStep == 0
                        && candidate.Contains(current)
                    || candidate.Axis ==
                        TrafficDirectionalLaneAxis.Row
                        && rowStep == 0
                        && candidate.Contains(current));
            if (lane is null || !lane.EnforceDirection)
            {
                continue;
            }

            int actualStep = lane.Axis ==
                    TrafficDirectionalLaneAxis.Column
                ? rowStep
                : columnStep;
            if (lane.Direction != actualStep)
            {
                violations++;
            }
        }
        return violations;
    }

    private static double EffectiveTravelSeconds(
        TrafficRouteCandidate candidate) =>
        candidate.EstimatedTravelSeconds
        ?? Math.Max(0, candidate.Cells.Count - 1)
           + candidate.TurnCount * 0.5;

    private void AddSample(string sample)
    {
        if (_rejectionSamples.Count < 20)
        {
            _rejectionSamples.Add(sample);
        }
    }

    private static string CellText(
        IReadOnlyList<GridPosition> path) =>
        string.Join(
            ">",
            path.Take(8).Select(cell => $"{cell.Row},{cell.Column}"));

    private static HashSet<(GridPosition From, GridPosition To)>
        DirectedEdges(IReadOnlyList<GridPosition> path)
    {
        var edges =
            new HashSet<(GridPosition From, GridPosition To)>();
        for (int index = 1; index < path.Count; index++)
        {
            edges.Add((path[index - 1], path[index]));
        }
        return edges;
    }
}
