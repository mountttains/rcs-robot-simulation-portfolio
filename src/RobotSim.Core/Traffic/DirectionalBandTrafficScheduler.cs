using RobotSim.Core.Map;

namespace RobotSim.Core.Traffic;

public enum BandTrafficDirection
{
    Unknown = 0,
    Increasing = 1,
    Decreasing = 2,
}

public enum BandTrafficAxis
{
    Row = 0,
    Column = 1,
}

/// <summary>
/// 对多列组成的交通带按行方向实施共享方向令牌和在途配额。
/// </summary>
/// <remarks>
/// 与单列令牌不同，同一行方向的车辆可以并行使用带内多列，避免把一个四列
/// 通道错误地压成单车道。仅纵向行变化进入硬方向约束；带内纯横向移动不建立方向。
/// </remarks>
public sealed class DirectionalBandTrafficScheduler
    : ITrafficScheduler,
      ITrafficSchedulerIdentity
{
    private readonly HashSet<GridPosition> _controlCells;
    private BandTrafficDirection _activeDirection;

    public DirectionalBandTrafficScheduler(
        IReadOnlyCollection<GridPosition> controlCells,
        int maxVehiclesInside,
        BandTrafficAxis axis = BandTrafficAxis.Row)
    {
        ArgumentNullException.ThrowIfNull(controlCells);
        if (controlCells.Count == 0)
        {
            throw new ArgumentException(
                "方向交通带不能为空。",
                nameof(controlCells));
        }
        if (maxVehiclesInside < 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxVehiclesInside),
                "交通带在途配额必须为正整数。");
        }
        if (!Enum.IsDefined(axis))
        {
            throw new ArgumentOutOfRangeException(
                nameof(axis),
                "交通带方向轴必须是行轴或列轴。");
        }

        GridPosition[] snapshot = controlCells.ToArray();
        if (snapshot.Any(cell => cell.Row < 0 || cell.Column < 0)
            || snapshot.Distinct().Count() != snapshot.Length)
        {
            throw new ArgumentException(
                "方向交通带不得包含负坐标或重复格。",
                nameof(controlCells));
        }

        _controlCells = snapshot.ToHashSet();
        ControlCells = Array.AsReadOnly(
            snapshot.OrderBy(cell => cell.Row)
                .ThenBy(cell => cell.Column)
                .ToArray());
        MaxVehiclesInside = maxVehiclesInside;
        Axis = axis;
    }

    public string PolicyId =>
        nameof(DirectionalBandTrafficScheduler);

    public IReadOnlyList<GridPosition> ControlCells { get; }

    public int MaxVehiclesInside { get; }

    public BandTrafficAxis Axis { get; }

    public BandTrafficDirection ActiveDirection => _activeDirection;

    public TrafficSchedulingPlan Schedule(
        TrafficSchedulingRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        TrafficSchedulingRobotContext[] inside = request.Robots
            .Where(IsInside)
            .ToArray();
        if (inside.Length == 0)
        {
            _activeDirection = BandTrafficDirection.Unknown;
        }
        else if (_activeDirection == BandTrafficDirection.Unknown)
        {
            _activeDirection = inside
                .Select(DirectionOf)
                .FirstOrDefault(direction =>
                    direction != BandTrafficDirection.Unknown);
        }

        var decisions = new List<TrafficSchedulingDecision>(
            request.Robots.Count);
        var decided = new HashSet<string>(StringComparer.Ordinal);
        int occupiedCount = inside.Length;

        foreach (TrafficSchedulingRobotContext robot in inside
                     .OrderBy(robot => robot.RobotId, StringComparer.Ordinal))
        {
            decisions.Add(new TrafficSchedulingDecision(
                robot.RobotId,
                TrafficSchedulingAction.Proceed,
                "band-existing-occupant",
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
                     .ThenBy(robot => robot.RobotId, StringComparer.Ordinal))
        {
            if (!EntersBand(robot))
            {
                decisions.Add(Proceed(
                    robot,
                    "outside-direction-band"));
                decided.Add(robot.RobotId);
                continue;
            }

            if (occupiedCount >= MaxVehiclesInside)
            {
                decisions.Add(Defer(robot, "band-capacity-full"));
                decided.Add(robot.RobotId);
                continue;
            }

            BandTrafficDirection direction = DirectionOf(robot);
            if (direction != BandTrafficDirection.Unknown
                && _activeDirection != BandTrafficDirection.Unknown
                && direction != _activeDirection)
            {
                decisions.Add(Defer(robot, "band-opposite-direction"));
                decided.Add(robot.RobotId);
                continue;
            }

            if (direction != BandTrafficDirection.Unknown)
            {
                _activeDirection = direction;
            }
            decisions.Add(Proceed(robot, "band-direction-admitted"));
            occupiedCount++;
            decided.Add(robot.RobotId);
        }

        foreach (TrafficSchedulingRobotContext robot in request.Robots
                     .Where(robot => !decided.Contains(robot.RobotId))
                     .OrderBy(robot => robot.RobotId, StringComparer.Ordinal))
        {
            decisions.Add(Proceed(
                robot,
                robot.IsTrafficDecisionCandidate
                    ? "band-non-reservation-step"
                    : "outside-global-traffic-scheduling"));
        }

        return new TrafficSchedulingPlan(decisions);
    }

    private bool IsInside(TrafficSchedulingRobotContext robot) =>
        _controlCells.Contains(robot.CurrentCell)
        || robot.HeldCells.Any(_controlCells.Contains);

    private bool EntersBand(TrafficSchedulingRobotContext robot) =>
        robot.RequestedSegment?.Any(_controlCells.Contains) == true
        || robot.RemainingPathCells.Any(_controlCells.Contains);

    private BandTrafficDirection DirectionOf(
        TrafficSchedulingRobotContext robot)
    {
        IEnumerable<GridPosition> path =
            robot.RemainingPathCells.Count > 0
                ? robot.RemainingPathCells
                : robot.RequestedSegment
                    ?? Array.Empty<GridPosition>();
        int? first = null;
        int? last = null;
        foreach (GridPosition cell in path)
        {
            if (!_controlCells.Contains(cell))
            {
                continue;
            }

            int coordinate =
                Axis == BandTrafficAxis.Row
                    ? cell.Row
                    : cell.Column;
            first ??= coordinate;
            last = coordinate;
        }

        if (first is null || last == first)
        {
            return BandTrafficDirection.Unknown;
        }
        return last > first
            ? BandTrafficDirection.Increasing
            : BandTrafficDirection.Decreasing;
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
