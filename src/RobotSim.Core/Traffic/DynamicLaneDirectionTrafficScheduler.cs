using RobotSim.Core.Map;

namespace RobotSim.Core.Traffic;

/// <summary>
/// 每条纵向控制列独立采用当前在途方向，并用路径级方向与相向边门禁协调新车。
/// </summary>
/// <remarks>
/// 首次进入空列的方向由先获准路线决定；同列后续路线必须同向，其他列可独立选择。
/// 不要求四列同向，也不修改地图。列内同向车可形成车队，反向车等待或选择其他列。
/// </remarks>
public sealed class DynamicLaneDirectionTrafficScheduler
    : ITrafficScheduler,
      ITrafficSchedulerIdentity,
      IFleetPlanContentOwnershipPolicy,
      IFleetPlanContentConstraintPolicy
{
    private readonly IReadOnlySet<int> _controlledColumns;

    public DynamicLaneDirectionTrafficScheduler(
        IEnumerable<int> controlledColumns)
    {
        ArgumentNullException.ThrowIfNull(controlledColumns);
        int[] columns = controlledColumns
            .Distinct()
            .Order()
            .ToArray();
        if (columns.Length == 0 || columns.Any(column => column < 0))
        {
            throw new ArgumentException(
                "动态方向列必须非空且坐标非负。");
        }

        _controlledColumns = columns.ToHashSet();
        Columns = Array.AsReadOnly(columns);
    }

    public string PolicyId =>
        nameof(DynamicLaneDirectionTrafficScheduler);

    public bool AllocatesRoutes => true;

    public bool RequiresDisjointActivePaths => false;

    public IReadOnlyList<int> Columns { get; }

    public long OppositeLaneRejectionCount { get; private set; }

    public long HeadOnRejectionCount { get; private set; }

    public TrafficSchedulingPlan Schedule(
        TrafficSchedulingRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var laneDirections = new Dictionary<int, int>();
        var activePaths = new List<IReadOnlyList<GridPosition>>();
        foreach (TrafficSchedulingRobotContext robot in request.Robots)
        {
            if (!robot.HasActivePath || robot.RemainingPathCells.Count == 0)
            {
                continue;
            }
            activePaths.Add(robot.RemainingPathCells);
            MergeLaneDirections(
                laneDirections,
                robot.RemainingPathCells);
        }

        var selected = new Dictionary<string, int>(
            StringComparer.Ordinal);
        foreach (TrafficSchedulingRobotContext robot in request.Robots
                     .Where(item =>
                         item.IsTrafficDecisionCandidate
                         && !item.HasActivePath
                         && !item.HasPreparedPath
                         && item.RouteCandidates.Count > 0)
                     .OrderByDescending(item =>
                         WaitAge(request.Tick, item))
                     .ThenByDescending(item => item.TaskPriority)
                     .ThenBy(item => item.RobotId, StringComparer.Ordinal))
        {
            int[] ordered = Enumerable
                .Range(0, robot.RouteCandidates.Count)
                .OrderBy(index => EffectiveTravelSeconds(
                    robot.RouteCandidates[index]))
                .ThenBy(index =>
                    robot.RouteCandidates[index].Cells.Count)
                .ThenBy(index => index)
                .ToArray();
            foreach (int index in ordered)
            {
                IReadOnlyList<GridPosition> path =
                    robot.RouteCandidates[index].Cells;
                var candidateDirections =
                    new Dictionary<int, int>(laneDirections);
                bool laneConflict = !TryMergeLaneDirections(
                    candidateDirections,
                    path);
                bool headOnConflict = activePaths.Any(existing =>
                    HasOppositeEdge(existing, path));
                if (laneConflict || headOnConflict)
                {
                    continue;
                }

                selected[robot.RobotId] = index;
                laneDirections.Clear();
                foreach ((int column, int direction) in
                         candidateDirections)
                {
                    laneDirections[column] = direction;
                }
                activePaths.Add(path);
                break;
            }
        }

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
            }
            else if (selected.TryGetValue(
                         robot.RobotId,
                         out int index))
            {
                decisions.Add(new TrafficSchedulingDecision(
                    robot.RobotId,
                    TrafficSchedulingAction.Proceed,
                    "dynamic-lane-route-selected",
                    index));
            }
            else if (robot.HasActivePath || robot.HasPreparedPath)
            {
                decisions.Add(new TrafficSchedulingDecision(
                    robot.RobotId,
                    TrafficSchedulingAction.Proceed,
                    "dynamic-lane-active-path",
                    -1));
            }
            else
            {
                if (robot.RouteCandidates.Count > 0)
                {
                    OppositeLaneRejectionCount++;
                }
                decisions.Add(new TrafficSchedulingDecision(
                    robot.RobotId,
                    TrafficSchedulingAction.DeferReservation,
                    robot.RouteCandidates.Count > 0
                        ? "dynamic-lane-direction-conflict"
                        : "dynamic-lane-path-not-ready",
                    robot.RouteCandidates.Count > 0 ? 0 : -1));
            }
        }
        return new TrafficSchedulingPlan(decisions);
    }

    public FleetPlanContentValidation Validate(
        FleetPlanContentSnapshot candidate)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        var issues = new List<FleetPlanContentIssue>();
        var laneDirections = new Dictionary<int, int>();
        foreach (FleetPlanRobotContent robot in candidate.Robots)
        {
            var robotDirections = new Dictionary<int, int>();
            if (!TryMergeLaneDirections(
                    robotDirections,
                    robot.Cells))
            {
                OppositeLaneRejectionCount++;
                issues.Add(new(
                    "dynamic-lane-reverse-within-path",
                    $"机器人 {robot.RobotId} 在同一控制列内反向移动。"));
            }
            if (!TryMergeLaneDirections(
                    laneDirections,
                    robot.Cells))
            {
                OppositeLaneRejectionCount++;
                issues.Add(new(
                    "dynamic-lane-opposite-flow",
                    $"机器人 {robot.RobotId} 与在途计划在同一列反向行驶。"));
            }
        }

        FleetPlanRobotContent[] robots = candidate.Robots
            .OrderBy(robot => robot.RobotId, StringComparer.Ordinal)
            .ToArray();
        for (int left = 0; left < robots.Length; left++)
        {
            for (int right = left + 1;
                 right < robots.Length;
                 right++)
            {
                if (!HasOppositeEdge(
                        robots[left].Cells,
                        robots[right].Cells))
                {
                    continue;
                }
                HeadOnRejectionCount++;
                issues.Add(new(
                    "dynamic-lane-head-on",
                    $"机器人 {robots[left].RobotId} 与 " +
                    $"{robots[right].RobotId} 含有相向同边移动。"));
            }
        }

        return new FleetPlanContentValidation(
            Array.AsReadOnly(issues
                .Distinct()
                .OrderBy(issue => issue.Code, StringComparer.Ordinal)
                .ThenBy(issue => issue.Detail, StringComparer.Ordinal)
                .ToArray()));
    }

    private void MergeLaneDirections(
        Dictionary<int, int> directions,
        IReadOnlyList<GridPosition> path)
    {
        TryMergeLaneDirections(directions, path);
    }

    private bool TryMergeLaneDirections(
        Dictionary<int, int> directions,
        IReadOnlyList<GridPosition> path)
    {
        var local = new Dictionary<int, int>();
        if (!TryDescribeLaneDirections(local, path))
        {
            return false;
        }
        foreach ((int column, int direction) in local)
        {
            if (directions.TryGetValue(
                    column,
                    out int existing)
                && existing != direction)
            {
                return false;
            }
            directions[column] = direction;
        }
        return true;
    }

    private bool TryDescribeLaneDirections(
        Dictionary<int, int> directions,
        IReadOnlyList<GridPosition> path)
    {
        for (int index = 1; index < path.Count; index++)
        {
            GridPosition previous = path[index - 1];
            GridPosition current = path[index];
            if (previous.Column != current.Column
                || !_controlledColumns.Contains(current.Column))
            {
                continue;
            }

            int direction = Math.Sign(current.Row - previous.Row);
            if (direction == 0)
            {
                continue;
            }
            if (directions.TryGetValue(
                    current.Column,
                    out int existing)
                && existing != direction)
            {
                return false;
            }
            directions[current.Column] = direction;
        }
        return true;
    }

    private static bool HasOppositeEdge(
        IReadOnlyList<GridPosition> left,
        IReadOnlyList<GridPosition> right)
    {
        HashSet<(GridPosition From, GridPosition To)> leftEdges =
            DirectedEdges(left);
        for (int index = 1; index < right.Count; index++)
        {
            if (leftEdges.Contains((
                    right[index],
                    right[index - 1])))
            {
                return true;
            }
        }
        return false;
    }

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

    private static double EffectiveTravelSeconds(
        TrafficRouteCandidate candidate) =>
        candidate.EstimatedTravelSeconds
        ?? Math.Max(0, candidate.Cells.Count - 1)
           + candidate.TurnCount * 0.5;

    private static long WaitAge(
        long tick,
        TrafficSchedulingRobotContext robot) =>
        robot.SchedulingWaitSinceTick >= 0
            ? tick - robot.SchedulingWaitSinceTick
            : 0;
}
