using RobotSim.Core.Map;

namespace RobotSim.Core.Traffic;

/// <summary>
/// 在稳定顺序队列上增加等待环预检：会使等待图闭合成环的申请本拍暂缓。
/// </summary>
/// <remarks>
/// 不分配路线，不改变 PLAN 的路径算法。已执行动作继续完成；新增预约按等待时长、
/// 任务优先级、剩余路径和编号排序。对当前持有者冲突构造候选等待边，若某条边
/// 会让已有等待链回到申请者，则只暂缓该申请，其他申请仍按原行为进入 TRAF。
/// </remarks>
public sealed class WaitAcyclicBottleneckTrafficScheduler
    : ITrafficScheduler,
      ITrafficSchedulerIdentity
{
    public string PolicyId =>
        nameof(WaitAcyclicBottleneckTrafficScheduler);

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

        var projectedWaits =
            new Dictionary<string, HashSet<string>>(
                StringComparer.Ordinal);
        foreach (TrafficSchedulingRobotContext robot in request.Robots)
        {
            if (robot.WaitForRobotIds.Count > 0)
            {
                projectedWaits[robot.RobotId] =
                    new HashSet<string>(
                        robot.WaitForRobotIds,
                        StringComparer.Ordinal);
            }
        }

        var decisions = new List<TrafficSchedulingDecision>(
            request.Robots.Count);
        var decided = new HashSet<string>(StringComparer.Ordinal);
        foreach (TrafficSchedulingRobotContext robot in request.Robots
                     .Where(item =>
                         !item.IsTrafficDecisionCandidate
                         || !item.NeedsReservationRequest)
                     .OrderBy(item => item.RobotId, StringComparer.Ordinal))
        {
            decisions.Add(new TrafficSchedulingDecision(
                robot.RobotId,
                TrafficSchedulingAction.Proceed,
                robot.IsTrafficDecisionCandidate
                    ? "wait-acyclic-existing-execution"
                    : "outside-global-traffic-scheduling",
                -1));
            decided.Add(robot.RobotId);
        }

        var claimedCells = new HashSet<GridPosition>();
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
            bool sameBatchOverlap = segment
                .Skip(1)
                .Any(claimedCells.Contains);
            bool cycle = blockers.Count > 0
                && CreatesCycle(
                    projectedWaits,
                    robot.RobotId,
                    blockers);
            if (sameBatchOverlap || blockers.Count > 0)
            {
                if (cycle)
                {
                    CyclePreventionCount++;
                }
                decisions.Add(new TrafficSchedulingDecision(
                    robot.RobotId,
                    TrafficSchedulingAction.DeferReservation,
                    cycle
                        ? "wait-cycle-prevented"
                        : blockers.Count > 0
                            ? "wait-blocker-deferred"
                            : "higher-priority-claim-overlap",
                    -1));
            }
            else
            {
                projectedWaits[robot.RobotId] = blockers;
                claimedCells.UnionWith(segment.Skip(1));
                decisions.Add(new TrafficSchedulingDecision(
                    robot.RobotId,
                    TrafficSchedulingAction.Proceed,
                    blockers.Count == 0
                        ? "wait-acyclic-claim-selected"
                        : "wait-acyclic-edge-allowed",
                    -1));
            }
            decided.Add(robot.RobotId);
        }

        foreach (TrafficSchedulingRobotContext robot in request.Robots
                     .Where(item => !decided.Contains(item.RobotId))
                     .OrderBy(item => item.RobotId, StringComparer.Ordinal))
        {
            decisions.Add(new TrafficSchedulingDecision(
                robot.RobotId,
                TrafficSchedulingAction.Proceed,
                "wait-acyclic-fallback",
                -1));
        }

        return new TrafficSchedulingPlan(decisions);
    }

    private static bool CreatesCycle(
        IReadOnlyDictionary<string, HashSet<string>> waits,
        string waiter,
        IEnumerable<string> blockers)
    {
        var stack = new Stack<string>(blockers);
        var visited = new HashSet<string>(StringComparer.Ordinal);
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

    private static long WaitAge(
        long tick,
        TrafficSchedulingRobotContext robot) =>
        robot.SchedulingWaitSinceTick >= 0
            ? tick - robot.SchedulingWaitSinceTick
            : 0;
}
