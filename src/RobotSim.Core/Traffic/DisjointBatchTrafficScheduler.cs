using RobotSim.Core.Map;

namespace RobotSim.Core.Traffic;

/// <summary>
/// 选择一组成员路线完全不相交、且不穿越未参与车辆当前格的路线批次。
/// </summary>
/// <remarks>
/// 批次内车辆可同时执行完整路线；批次完成前，其他待规划车辆保持等待。
/// 这是保守的事前通行计划，用吞吐换取无路径交叉和进展可证明。
/// </remarks>
public sealed class DisjointBatchTrafficScheduler
    : ITrafficScheduler,
      ITrafficSchedulerIdentity,
      IFleetPlanContentOwnershipPolicy
{
    private readonly HashSet<string> _activeBatch =
        new(StringComparer.Ordinal);

    public string PolicyId =>
        nameof(DisjointBatchTrafficScheduler);

    public bool AllocatesRoutes => true;

    public IReadOnlySet<string> ActiveBatch => _activeBatch;

    public TrafficSchedulingPlan Schedule(
        TrafficSchedulingRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var present = request.Robots.ToDictionary(
            robot => robot.RobotId,
            StringComparer.Ordinal);
        _activeBatch.RemoveWhere(robotId =>
            !present.TryGetValue(
                robotId,
                out TrafficSchedulingRobotContext? robot)
            || !robot.IsTrafficDecisionCandidate);

        if (_activeBatch.Count == 0)
        {
            SelectBatch(request);
        }

        var decisions = new List<TrafficSchedulingDecision>(
            request.Robots.Count);
        foreach (TrafficSchedulingRobotContext robot in request.Robots
                     .OrderBy(robot => robot.RobotId, StringComparer.Ordinal))
        {
            if (_activeBatch.Contains(robot.RobotId))
            {
                decisions.Add(new TrafficSchedulingDecision(
                    robot.RobotId,
                    TrafficSchedulingAction.Proceed,
                    robot.RouteCandidates.Count > 0
                        ? "disjoint-batch-admitted"
                        : "disjoint-batch-member",
                    robot.RouteCandidates.Count > 0 ? 0 : -1));
            }
            else if (robot.IsTrafficDecisionCandidate
                     && robot.RouteCandidates.Count > 0)
            {
                decisions.Add(new TrafficSchedulingDecision(
                    robot.RobotId,
                    TrafficSchedulingAction.DeferReservation,
                    "waiting-next-disjoint-batch",
                    0));
            }
            else
            {
                decisions.Add(new TrafficSchedulingDecision(
                    robot.RobotId,
                    TrafficSchedulingAction.Proceed,
                    robot.IsTrafficDecisionCandidate
                        ? "outside-disjoint-batch-planning"
                        : "outside-global-traffic-scheduling",
                    -1));
            }
        }

        return new TrafficSchedulingPlan(decisions);
    }

    private void SelectBatch(TrafficSchedulingRequest request)
    {
        TrafficSchedulingRobotContext[] candidates = request.Robots
            .Where(robot =>
                robot.IsTrafficDecisionCandidate
                && robot.RouteCandidates.Count > 0)
            .OrderByDescending(robot =>
                robot.SchedulingWaitSinceTick >= 0
                    ? request.Tick - robot.SchedulingWaitSinceTick
                    : 0)
            .ThenByDescending(robot => robot.TaskPriority)
            .ThenBy(robot => robot.RobotId, StringComparer.Ordinal)
            .ToArray();
        var selected = new Dictionary<string, int>(
            StringComparer.Ordinal);
        var selectedCells = new HashSet<GridPosition>();

        foreach (TrafficSchedulingRobotContext robot in candidates)
        {
            HashSet<GridPosition> stationary = request.Robots
                .Where(other =>
                    !selected.ContainsKey(other.RobotId)
                    && other.RobotId != robot.RobotId)
                .SelectMany(other => other.HeldCells)
                .ToHashSet();
            for (int index = 0;
                 index < robot.RouteCandidates.Count;
                 index++)
            {
                GridPosition[] path =
                    robot.RouteCandidates[index].Cells.ToArray();
                bool crossesStationary = path
                    .Skip(1)
                    .Any(stationary.Contains);
                bool overlapsBatch = path.Any(selectedCells.Contains);
                if (crossesStationary || overlapsBatch)
                {
                    continue;
                }

                selected[robot.RobotId] = index;
                selectedCells.UnionWith(path);
                break;
            }
        }

        _activeBatch.Clear();
        _activeBatch.UnionWith(selected.Keys);
    }
}
