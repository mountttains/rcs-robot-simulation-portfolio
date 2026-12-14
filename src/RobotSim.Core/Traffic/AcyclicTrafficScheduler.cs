using RobotSim.Core.Map;

namespace RobotSim.Core.Traffic;

/// <summary>
/// 在预约前预测等待图，拒绝会把等待关系闭合为环的新申请。
/// </summary>
/// <remarks>
/// 已执行车辆继续完成动作；待执行车辆先选择未来重叠更少的路线。
/// 对新增预约，调度器根据当前持有者构造候选等待边；若加入后出现有向环，
/// 只暂缓该申请，不写入等待边。无环申请仍交给 TRAF 做原子预约。
/// </remarks>
public sealed class AcyclicTrafficScheduler
    : ITrafficScheduler,
      ITrafficSchedulerIdentity,
      IFleetPlanContentOwnershipPolicy
{
    private readonly int _headOnHorizonCells;

    public AcyclicTrafficScheduler(int headOnHorizonCells = 16)
    {
        if (headOnHorizonCells < 2)
        {
            throw new ArgumentOutOfRangeException(
                nameof(headOnHorizonCells),
                "相向边检查视窗至少为 2 格。");
        }
        _headOnHorizonCells = headOnHorizonCells;
    }

    public string PolicyId => nameof(AcyclicTrafficScheduler);

    public bool AllocatesRoutes => true;

    public bool RequiresDisjointActivePaths => false;

    public long CyclePreventionCount { get; private set; }

    public TrafficSchedulingPlan Schedule(
        TrafficSchedulingRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var owners = new Dictionary<GridPosition, string>();
        foreach (TrafficSchedulingRobotContext robot in request.Robots)
        {
            foreach (GridPosition cell in robot.HeldCells)
            {
                owners.TryAdd(cell, robot.RobotId);
            }
        }

        var waits = new Dictionary<string, HashSet<string>>(
            StringComparer.Ordinal);
        foreach (TrafficSchedulingRobotContext robot in request.Robots)
        {
            if (robot.WaitForRobotIds.Count > 0)
            {
                waits[robot.RobotId] = new HashSet<string>(
                    robot.WaitForRobotIds,
                    StringComparer.Ordinal);
            }
        }

        RouteSelection routeSelection =
            SelectRoutes(request);
        IReadOnlyDictionary<string, int> selectedRoutes =
            routeSelection.SelectedRoutes;
        var claimedCells = new HashSet<GridPosition>();
        var decisions = new List<TrafficSchedulingDecision>(
            request.Robots.Count);

        foreach (TrafficSchedulingRobotContext robot in request.Robots
                     .Where(item =>
                         item.IsTrafficDecisionCandidate
                         && item.NeedsReservationRequest)
                     .OrderByDescending(item =>
                         WaitAge(request.Tick, item))
                     .ThenByDescending(item => item.TaskPriority)
                     .ThenBy(item => item.RemainingPathCellCount)
                     .ThenBy(item => item.RobotId, StringComparer.Ordinal))
        {
            IReadOnlyList<GridPosition> segment =
                robot.RequestedSegment
                ?? throw new InvalidOperationException(
                    "交通调度申请缺少待申请段。");
            HashSet<string> blockers = segment
                .Select(cell => owners.GetValueOrDefault(cell))
                .Where(owner =>
                    owner is not null
                    && !string.Equals(
                        owner,
                        robot.RobotId,
                        StringComparison.Ordinal))
                .Select(owner => owner!)
                .ToHashSet(StringComparer.Ordinal);
            bool sameBatchConflict = segment.Any(claimedCells.Contains);
            bool createsCycle = blockers.Count > 0
                && CreatesCycle(waits, robot.RobotId, blockers);
            if (sameBatchConflict || createsCycle)
            {
                if (createsCycle)
                {
                    CyclePreventionCount++;
                }
                decisions.Add(new TrafficSchedulingDecision(
                    robot.RobotId,
                    TrafficSchedulingAction.DeferReservation,
                    createsCycle
                        ? "acyclic-wait-edge-rejected"
                        : "acyclic-claim-overlap",
                    robot.RouteCandidates.Count > 0 ? 0 : -1,
                    blockers
                        .OrderBy(blocker => blocker, StringComparer.Ordinal)
                        .ToArray()));
                continue;
            }

            waits[robot.RobotId] = blockers;
            claimedCells.UnionWith(segment.Skip(1));
            decisions.Add(new TrafficSchedulingDecision(
                robot.RobotId,
                TrafficSchedulingAction.Proceed,
                blockers.Count == 0
                    ? "acyclic-claim-selected"
                    : "acyclic-wait-edge-allowed",
                robot.RouteCandidates.Count > 0 ? 0 : -1));
        }

        var decided = decisions
            .Select(decision => decision.RobotId)
            .ToHashSet(StringComparer.Ordinal);
        foreach (TrafficSchedulingRobotContext robot in request.Robots
                     .OrderBy(item => item.RobotId, StringComparer.Ordinal))
        {
            if (decided.Contains(robot.RobotId))
            {
                continue;
            }

            if (!robot.IsTrafficDecisionCandidate)
            {
                decisions.Add(new TrafficSchedulingDecision(
                    robot.RobotId,
                    TrafficSchedulingAction.Proceed,
                    "outside-global-traffic-scheduling",
                    -1));
            }
            else if (selectedRoutes.TryGetValue(
                         robot.RobotId,
                         out int selectedIndex))
            {
                IReadOnlyList<string> routeBlockers =
                    routeSelection.BlockingRobotIdsByRobot
                        .GetValueOrDefault(
                            robot.RobotId,
                            Array.Empty<string>());
                if (routeBlockers.Count > 0)
                {
                    decisions.Add(new TrafficSchedulingDecision(
                        robot.RobotId,
                        TrafficSchedulingAction.DeferReservation,
                        "acyclic-route-head-on",
                        selectedIndex,
                        routeBlockers));
                    continue;
                }

                decisions.Add(new TrafficSchedulingDecision(
                    robot.RobotId,
                    TrafficSchedulingAction.Proceed,
                    "acyclic-route-selected",
                    selectedIndex));
            }
            else if (robot.HasActivePath || robot.HasPreparedPath)
            {
                decisions.Add(new TrafficSchedulingDecision(
                    robot.RobotId,
                    TrafficSchedulingAction.Proceed,
                    "acyclic-existing-path",
                    -1));
            }
            else
            {
                decisions.Add(new TrafficSchedulingDecision(
                    robot.RobotId,
                    TrafficSchedulingAction.DeferReservation,
                    robot.RouteCandidates.Count > 0
                        ? "acyclic-route-unavailable"
                        : "acyclic-path-not-ready",
                    robot.RouteCandidates.Count > 0 ? 0 : -1));
            }
        }

        return new TrafficSchedulingPlan(decisions);
    }

    private RouteSelection SelectRoutes(
        TrafficSchedulingRequest request)
    {
        var selected = new Dictionary<string, int>(
            StringComparer.Ordinal);
        var blockersByRobot =
            new Dictionary<string, IReadOnlyList<string>>(
                StringComparer.Ordinal);
        var futurePressure = new Dictionary<GridPosition, int>();
        var adoptedPaths =
            new SortedDictionary<string, IReadOnlyList<GridPosition>>(
                StringComparer.Ordinal);
        foreach (TrafficSchedulingRobotContext robot in request.Robots)
        {
            if (robot.HasActivePath)
            {
                AddPressure(futurePressure, robot.RemainingPathCells);
                if (robot.RemainingPathCells.Count > 1)
                {
                    adoptedPaths[robot.RobotId] =
                        robot.RemainingPathCells;
                }
            }
        }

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
            int bestIndex = 0;
            int bestHeadOnConflicts = int.MaxValue;
            string[] bestRouteBlockers = Array.Empty<string>();
            double bestScore = double.PositiveInfinity;
            for (int index = 0;
                 index < robot.RouteCandidates.Count;
                 index++)
            {
                TrafficRouteCandidate candidate =
                    robot.RouteCandidates[index];
                string[] routeBlockers = adoptedPaths
                    .Where(pair =>
                        HasOpposingHeadOn(
                            candidate.Cells,
                            pair.Value,
                            _headOnHorizonCells))
                    .Select(pair => pair.Key)
                    .ToArray();
                int headOnConflicts = routeBlockers.Length;
                int overlap = candidate.Cells
                    .Skip(1)
                    .Sum(cell =>
                        futurePressure.GetValueOrDefault(cell));
                double score =
                    EffectiveTravelSeconds(candidate)
                    + overlap * 1.5;
                if (headOnConflicts < bestHeadOnConflicts ||
                    headOnConflicts == bestHeadOnConflicts &&
                    score < bestScore)
                {
                    bestHeadOnConflicts = headOnConflicts;
                    bestRouteBlockers = routeBlockers;
                    bestScore = score;
                    bestIndex = index;
                }
            }

            selected[robot.RobotId] = bestIndex;
            if (bestRouteBlockers.Length > 0)
            {
                blockersByRobot[robot.RobotId] =
                    Array.AsReadOnly(bestRouteBlockers);
            }
            if (robot.RouteCandidates[bestIndex].Cells.Count > 1)
            {
                adoptedPaths[robot.RobotId] =
                    robot.RouteCandidates[bestIndex].Cells;
            }
            AddPressure(
                futurePressure,
                robot.RouteCandidates[bestIndex].Cells.Skip(1).ToArray());
        }

        return new RouteSelection(
            selected,
            blockersByRobot);
    }

    private static bool HasOpposingHeadOn(
        IReadOnlyList<GridPosition> candidate,
        IReadOnlyList<GridPosition> existing,
        int horizonCells)
    {
        HashSet<(GridPosition From, GridPosition To)> edges =
            DirectedEdges(
                candidate
                    .Take(horizonCells)
                    .ToArray());
        return existing
            .Take(horizonCells)
            .Zip(
                existing
                    .Skip(1)
                    .Take(horizonCells),
                (from, to) => (From: to, To: from))
            .Any(edges.Contains);
    }

    private static void AddPressure(
        Dictionary<GridPosition, int> pressure,
        IReadOnlyList<GridPosition> cells)
    {
        foreach (GridPosition cell in cells)
        {
            pressure[cell] = pressure.GetValueOrDefault(cell) + 1;
        }
    }

    private static bool CreatesCycle(
        IReadOnlyDictionary<string, HashSet<string>> waits,
        string waiter,
        IEnumerable<string> blockers)
    {
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var stack = new Stack<string>(blockers);
        while (stack.TryPop(out string? current))
        {
            if (string.Equals(current, waiter, StringComparison.Ordinal))
            {
                return true;
            }
            if (!visited.Add(current)
                || !waits.TryGetValue(
                    current,
                    out HashSet<string>? next))
            {
                continue;
            }
            foreach (string blocker in next)
            {
                stack.Push(blocker);
            }
        }
        return false;
    }

    private static double EffectiveTravelSeconds(
        TrafficRouteCandidate candidate) =>
        candidate.EstimatedTravelSeconds
        ?? Math.Max(0, candidate.Cells.Count - 1)
           + candidate.TurnCount * 0.5;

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

    private static long WaitAge(
        long tick,
        TrafficSchedulingRobotContext robot) =>
        robot.SchedulingWaitSinceTick >= 0
            ? tick - robot.SchedulingWaitSinceTick
            : 0;

    private sealed record RouteSelection(
        IReadOnlyDictionary<string, int> SelectedRoutes,
        IReadOnlyDictionary<string, IReadOnlyList<string>>
            BlockingRobotIdsByRobot);
}
