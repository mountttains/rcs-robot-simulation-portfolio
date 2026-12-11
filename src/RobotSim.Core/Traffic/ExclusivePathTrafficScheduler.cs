using RobotSim.Core.Map;

namespace RobotSim.Core.Traffic;

/// <summary>
/// 只允许完整路线彼此不相交的车辆并行执行；冲突路线按等待老化顺序轮换。
/// </summary>
/// <remarks>
/// 活动路径从当前游标到目标全程占用。新路径除自身当前格和持有格外，
/// 不得穿越其他车辆当前持有格，也不得与任何在途剩余路径相交。
/// 因此本次计划不会新增跨车未来路径交叉，也不会由这些路径形成等待环。
/// 共用走廊吞吐由有限并行路线数换取可证明的进展。
/// </remarks>
public sealed class ExclusivePathTrafficScheduler
    : ITrafficScheduler,
      ITrafficSchedulerIdentity,
      IFleetPlanContentOwnershipPolicy
{
    public string PolicyId =>
        nameof(ExclusivePathTrafficScheduler);

    public bool AllocatesRoutes => true;

    public TrafficSchedulingPlan Schedule(
        TrafficSchedulingRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var reservedCells = new HashSet<GridPosition>();
        foreach (TrafficSchedulingRobotContext robot in request.Robots)
        {
            reservedCells.UnionWith(robot.HeldCells);
            if (robot.HasActivePath)
            {
                reservedCells.UnionWith(robot.RemainingPathCells);
            }
        }

        TrafficSchedulingRobotContext[] routeRobots = request.Robots
            .Where(robot =>
                robot.IsTrafficDecisionCandidate
                && !robot.HasActivePath
                && !robot.HasPreparedPath
                && robot.RouteCandidates.Count > 0)
            .OrderByDescending(robot => WaitAge(request.Tick, robot))
            .ThenByDescending(robot => robot.TaskPriority)
            .ThenBy(robot => robot.RemainingPathCellCount)
            .ThenBy(robot => robot.RobotId, StringComparer.Ordinal)
            .ToArray();

        var selected = new Dictionary<string, int>(
            StringComparer.Ordinal);
        foreach (TrafficSchedulingRobotContext robot in routeRobots)
        {
            HashSet<GridPosition> occupiedByOthers = request.Robots
                .Where(other => !string.Equals(
                    other.RobotId,
                    robot.RobotId,
                    StringComparison.Ordinal))
                .SelectMany(other => other.HeldCells)
                .ToHashSet();
            int[] orderedCandidates = Enumerable
                .Range(0, robot.RouteCandidates.Count)
                .OrderBy(index => EffectiveTravelSeconds(
                    robot.RouteCandidates[index]))
                .ThenBy(index =>
                    robot.RouteCandidates[index].Cells.Count)
                .ThenBy(index =>
                    robot.RouteCandidates[index].TurnCount)
                .ThenBy(index => index)
                .ToArray();

            foreach (int index in orderedCandidates)
            {
                GridPosition[] futureCells = robot.RouteCandidates[index]
                    .Cells
                    .Skip(1)
                    .ToArray();
                bool conflicts = futureCells.Any(cell =>
                    reservedCells.Contains(cell)
                    || occupiedByOthers.Contains(cell));
                if (conflicts)
                {
                    continue;
                }

                selected[robot.RobotId] = index;
                reservedCells.UnionWith(
                    robot.RouteCandidates[index].Cells);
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
                continue;
            }

            if (selected.TryGetValue(
                    robot.RobotId,
                    out int selectedIndex))
            {
                decisions.Add(new TrafficSchedulingDecision(
                    robot.RobotId,
                    TrafficSchedulingAction.Proceed,
                    "exclusive-path-admitted",
                    selectedIndex));
                continue;
            }

            if (robot.HasActivePath || robot.HasPreparedPath)
            {
                decisions.Add(new TrafficSchedulingDecision(
                    robot.RobotId,
                    TrafficSchedulingAction.Proceed,
                    "exclusive-active-path",
                    -1));
                continue;
            }

            decisions.Add(new TrafficSchedulingDecision(
                robot.RobotId,
                TrafficSchedulingAction.DeferReservation,
                robot.RouteCandidates.Count > 0
                    ? "exclusive-path-conflict"
                    : "exclusive-path-not-ready",
                robot.RouteCandidates.Count > 0 ? 0 : -1));
        }

        return new TrafficSchedulingPlan(decisions);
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
