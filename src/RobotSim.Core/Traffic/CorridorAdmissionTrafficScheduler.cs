using RobotSim.Core.Map;

namespace RobotSim.Core.Traffic;

public enum CorridorAdmissionDirection
{
    Unknown = 0,
    Forward = 1,
    Reverse = 2,
}

/// <summary>
/// 对一个显式纵向走廊实施方向令牌和在途配额。
/// </summary>
/// <remarks>
/// 控制域只包含构造时提供的格，不影响域外横向通道。已有执行动作不会被撤销；
/// 调度器只拒绝新增预约。方向令牌在控制域清空后释放，下一次请求重新决定方向。
/// </remarks>
public sealed class CorridorAdmissionTrafficScheduler
    : ITrafficScheduler,
      ITrafficSchedulerIdentity
{
    private readonly Dictionary<GridPosition, int> _cellOrder;
    private CorridorAdmissionDirection _activeDirection;

    public CorridorAdmissionTrafficScheduler(
        IReadOnlyList<GridPosition> controlCells,
        int maxVehiclesInside)
    {
        ArgumentNullException.ThrowIfNull(controlCells);
        if (controlCells.Count < 2)
        {
            throw new ArgumentException(
                "方向控制域至少需要两个有序格。",
                nameof(controlCells));
        }

        if (maxVehiclesInside < 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxVehiclesInside),
                "走廊在途配额必须为正整数。");
        }

        var ordered = new Dictionary<GridPosition, int>();
        for (int index = 0; index < controlCells.Count; index++)
        {
            GridPosition cell = controlCells[index];
            if (cell.Row < 0 || cell.Column < 0)
            {
                throw new ArgumentException(
                    "方向控制域不能包含负坐标格。",
                    nameof(controlCells));
            }

            if (!ordered.TryAdd(cell, index))
            {
                throw new ArgumentException(
                    "方向控制域不能包含重复格。",
                    nameof(controlCells));
            }
        }

        _cellOrder = ordered;
        ControlCells = Array.AsReadOnly(controlCells.ToArray());
        MaxVehiclesInside = maxVehiclesInside;
    }

    public string PolicyId => nameof(CorridorAdmissionTrafficScheduler);

    public IReadOnlyList<GridPosition> ControlCells { get; }

    public int MaxVehiclesInside { get; }

    public CorridorAdmissionDirection ActiveDirection =>
        _activeDirection;

    public TrafficSchedulingPlan Schedule(TrafficSchedulingRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        TrafficSchedulingRobotContext[] inside = request.Robots
            .Where(IsInside)
            .ToArray();
        if (inside.Length == 0)
        {
            _activeDirection = CorridorAdmissionDirection.Unknown;
        }
        else if (_activeDirection == CorridorAdmissionDirection.Unknown)
        {
            _activeDirection = inside
                .Select(DirectionOf)
                .FirstOrDefault(direction =>
                    direction != CorridorAdmissionDirection.Unknown);
        }

        var ordered = new List<TrafficSchedulingDecision>(
            request.Robots.Count);
        var decided = new HashSet<string>(StringComparer.Ordinal);
        int occupiedCount = inside.Length;

        foreach (TrafficSchedulingRobotContext robot in request.Robots
                     .Where(robot => IsInside(robot))
                     .OrderBy(robot => robot.RobotId, StringComparer.Ordinal))
        {
            CorridorAdmissionDirection direction = DirectionOf(robot);
            if (_activeDirection == CorridorAdmissionDirection.Unknown
                && direction != CorridorAdmissionDirection.Unknown)
            {
                _activeDirection = direction;
            }

            ordered.Add(new TrafficSchedulingDecision(
                robot.RobotId,
                TrafficSchedulingAction.Proceed,
                "corridor-existing-occupant",
                robot.RouteCandidates.Count > 0 ? 0 : -1));
            decided.Add(robot.RobotId);
        }

        foreach (TrafficSchedulingRobotContext robot in request.Robots
                     .Where(robot =>
                         !decided.Contains(robot.RobotId)
                         && robot.IsTrafficDecisionCandidate
                         && robot.NeedsReservationRequest)
                     .OrderByDescending(robot =>
                         WaitAge(request.Tick, robot))
                     .ThenByDescending(robot => robot.TaskPriority)
                     .ThenBy(robot => robot.RemainingPathCellCount)
                     .ThenBy(robot => robot.RobotId, StringComparer.Ordinal))
        {
            if (!EntersControlDomain(robot))
            {
                ordered.Add(Proceed(
                    robot,
                    "outside-corridor-control-domain"));
                decided.Add(robot.RobotId);
                continue;
            }

            if (occupiedCount >= MaxVehiclesInside)
            {
                ordered.Add(Defer(robot, "corridor-capacity-full"));
                decided.Add(robot.RobotId);
                continue;
            }

            CorridorAdmissionDirection direction = DirectionOf(robot);
            if (direction == CorridorAdmissionDirection.Unknown)
            {
                ordered.Add(Defer(robot, "corridor-direction-unknown"));
                decided.Add(robot.RobotId);
                continue;
            }

            if (_activeDirection != CorridorAdmissionDirection.Unknown
                && direction != _activeDirection)
            {
                ordered.Add(Defer(robot, "corridor-opposite-direction"));
                decided.Add(robot.RobotId);
                continue;
            }

            _activeDirection = direction;
            ordered.Add(Proceed(robot, "corridor-direction-admitted"));
            occupiedCount++;
            decided.Add(robot.RobotId);
        }

        foreach (TrafficSchedulingRobotContext robot in request.Robots
                     .Where(robot => !decided.Contains(robot.RobotId))
                     .OrderBy(robot => robot.RobotId, StringComparer.Ordinal))
        {
            ordered.Add(Proceed(
                robot,
                robot.IsTrafficDecisionCandidate
                    ? "corridor-non-reservation-step"
                    : "outside-global-traffic-scheduling"));
        }

        return new TrafficSchedulingPlan(ordered.AsReadOnly());
    }

    private bool IsInside(TrafficSchedulingRobotContext robot) =>
        _cellOrder.ContainsKey(robot.CurrentCell)
        || robot.HeldCells.Any(_cellOrder.ContainsKey);

    private bool EntersControlDomain(
        TrafficSchedulingRobotContext robot)
    {
        if (robot.RequestedSegment is not { } segment)
        {
            return false;
        }

        return segment.Any(_cellOrder.ContainsKey)
            || robot.RemainingPathCells.Any(_cellOrder.ContainsKey);
    }

    private CorridorAdmissionDirection DirectionOf(
        TrafficSchedulingRobotContext robot)
    {
        IEnumerable<GridPosition> path =
            robot.RemainingPathCells.Count > 0
                ? robot.RemainingPathCells
                : robot.RequestedSegment
                    ?? Array.Empty<GridPosition>();
        int first = -1;
        int last = -1;
        foreach (GridPosition cell in path)
        {
            if (!_cellOrder.TryGetValue(cell, out int order))
            {
                continue;
            }

            if (first < 0)
            {
                first = order;
            }

            last = order;
        }

        if (first < 0 || last == first)
        {
            return CorridorAdmissionDirection.Unknown;
        }

        return last > first
            ? CorridorAdmissionDirection.Forward
            : CorridorAdmissionDirection.Reverse;
    }

    private static TrafficSchedulingDecision Proceed(
        TrafficSchedulingRobotContext robot,
        string reason) =>
        new(
            robot.RobotId,
            TrafficSchedulingAction.Proceed,
            reason,
            robot.RouteCandidates.Count > 0 ? 0 : -1);

    private static TrafficSchedulingDecision Defer(
        TrafficSchedulingRobotContext robot,
        string reason) =>
        new(
            robot.RobotId,
            TrafficSchedulingAction.DeferReservation,
            reason,
            robot.RouteCandidates.Count > 0 ? 0 : -1);

    private static long WaitAge(
        long tick,
        TrafficSchedulingRobotContext robot) =>
        robot.SchedulingWaitSinceTick >= 0
            ? tick - robot.SchedulingWaitSinceTick
            : 0;
}
