using RobotSim.Core.Map;

namespace RobotSim.Core.Traffic;

/// <summary>
/// 以全局轮次屏障选择完整不相交路线；上一轮全部路径清空后才开始下一轮。
/// </summary>
/// <remarks>
/// 轮内完整路线彼此不相交，且不穿越未参与车辆当前持有格；轮外车辆不得开始新路径。
/// 这消除了轮次交接时旧路径、新路径和任务接力混在一起形成的等待环。
/// 代价是共用主干必须等功能性等价路径批次完成，吞吐由可用并行路线宽度决定。
/// </remarks>
public sealed class RoundBarrierTrafficScheduler
    : ITrafficScheduler,
      ITrafficSchedulerIdentity,
      IFleetPlanContentOwnershipPolicy
{
    private readonly HashSet<string> _roundMembers =
        new(StringComparer.Ordinal);
    private readonly HashSet<string> _completedMembers =
        new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _roundRouteIndexes =
        new(StringComparer.Ordinal);

    public string PolicyId =>
        nameof(RoundBarrierTrafficScheduler);

    public bool AllocatesRoutes => true;

    public int RoundStartCount { get; private set; }

    public TrafficSchedulingPlan Schedule(
        TrafficSchedulingRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var present = request.Robots.ToDictionary(
            robot => robot.RobotId,
            StringComparer.Ordinal);
        _roundMembers.RemoveWhere(id => !present.ContainsKey(id));
        _completedMembers.RemoveWhere(id => !present.ContainsKey(id));

        if (_roundMembers.Count > 0)
        {
            foreach (string robotId in _roundMembers)
            {
                TrafficSchedulingRobotContext robot = present[robotId];
                if (!robot.HasActivePath
                    && !robot.HasPreparedPath
                    && !robot.NeedsReservationRequest)
                {
                    _completedMembers.Add(robotId);
                }
            }
        }

        if (_roundMembers.Count == 0
            || _completedMembers.Count == _roundMembers.Count)
        {
            _roundMembers.Clear();
            _completedMembers.Clear();
            _roundRouteIndexes.Clear();
            SelectRound(request);
            RoundStartCount++;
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
            else if (_roundMembers.Contains(robot.RobotId))
            {
                bool needsRoute =
                    robot.RouteCandidates.Count > 0
                    && !robot.HasActivePath
                    && !robot.HasPreparedPath
                    && !robot.NeedsReservationRequest;
                int selectedRouteIndex = needsRoute
                    && _roundRouteIndexes.TryGetValue(
                        robot.RobotId,
                        out int storedIndex)
                    && storedIndex >= 0
                    && storedIndex < robot.RouteCandidates.Count
                        ? storedIndex
                        : needsRoute
                            ? 0
                        : -1;
                decisions.Add(new TrafficSchedulingDecision(
                    robot.RobotId,
                    TrafficSchedulingAction.Proceed,
                    needsRoute
                        ? "round-barrier-route-admitted"
                        : "round-barrier-active-member",
                    selectedRouteIndex));
            }
            else
            {
                decisions.Add(new TrafficSchedulingDecision(
                    robot.RobotId,
                    TrafficSchedulingAction.DeferReservation,
                    "waiting-next-round-barrier",
                    robot.RouteCandidates.Count > 0 ? 0 : -1));
            }
        }
        return new TrafficSchedulingPlan(decisions);
    }

    private void SelectRound(TrafficSchedulingRequest request)
    {
        var reserved = new HashSet<GridPosition>(
            request.Robots.SelectMany(robot => robot.HeldCells));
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
            foreach ((TrafficRouteCandidate Candidate, int Index) in
                     robot.RouteCandidates
                         .Select((candidate, index) =>
                             (candidate, index))
                         .OrderBy(item =>
                             EffectiveTravelSeconds(item.candidate))
                         .ThenBy(item => item.candidate.Cells.Count)
                         .ThenBy(item => item.index))
            {
                GridPosition[] future = Candidate.Cells
                    .Skip(1)
                    .ToArray();
                if (future.Any(reserved.Contains))
                {
                    continue;
                }
                _roundMembers.Add(robot.RobotId);
                _roundRouteIndexes[robot.RobotId] = Index;
                reserved.UnionWith(Candidate.Cells);
                break;
            }
        }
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
