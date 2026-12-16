using RobotSim.Core.Map;

namespace RobotSim.Core.Traffic;

public sealed record EpochBottleneckOptions(
    int EpochTicks = 20,
    int MaxVehiclesPerEpoch = 4,
    int UnenteredAdmissionTimeoutTicks = 20)
{
    public static EpochBottleneckOptions Default { get; } = new();

    internal void Validate()
    {
        if (EpochTicks is < 1 or > 1000
            || MaxVehiclesPerEpoch is < 1 or > 16
            || UnenteredAdmissionTimeoutTicks is < 1 or > 1000)
        {
            throw new ArgumentOutOfRangeException(
                nameof(EpochTicks),
                "方向时段参数超出有界范围。");
        }
    }
}

public sealed record EpochBottleneckSnapshot(
    EpochBottleneckOptions Options,
    BottleneckAppointmentDirection? CurrentDirection,
    long EpochEndTick,
    int AdmittedAwaitingEntry,
    int AdmittedInside,
    long EpochsOpened,
    long AdmittedCount,
    long CompletedCount,
    long DeniedOppositeCount,
    long DeniedCapacityCount,
    long DeniedDrainingCount,
    long DirectionSwitchCount,
    long MaxHoldingWaitTicks);

/// <summary>
/// 单个时段批次同时拥有方向、容量与有效期，替代“时段表再叠方向令牌”的双层结构。
/// 它只决定入口准入；实际格所有权仍由 TRAF 独占预约保证。
/// </summary>
public sealed class EpochBottleneckTrafficScheduler
    : ITrafficScheduler,
      ITrafficSchedulerIdentity,
      ITrafficSchedulerReset,
      ITrafficSchedulingRouteHoldPolicy,
      ITrafficSchedulingStagingPolicy
{
    private readonly Dictionary<GridPosition, int> _controlOrder;
    private readonly HashSet<GridPosition> _holdingCells;
    private readonly EpochBottleneckOptions _options;
    private readonly HashSet<string> _admitted =
        new(StringComparer.Ordinal);
    private readonly HashSet<string> _entered =
        new(StringComparer.Ordinal);
    private readonly HashSet<string> _holding =
        new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _holdingSince =
        new(StringComparer.Ordinal);
    private BottleneckAppointmentDirection? _direction;
    private long _epochStart;
    private long _epochEnd;
    private int _epochAdmitted;

    public EpochBottleneckTrafficScheduler(
        IReadOnlyList<GridPosition> controlCells,
        IReadOnlySet<GridPosition> holdingCells,
        EpochBottleneckOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(controlCells);
        ArgumentNullException.ThrowIfNull(holdingCells);
        if (controlCells.Count < 2
            || controlCells.Any(cell =>
                cell.Row < 0 || cell.Column < 0)
            || holdingCells.Count == 0)
        {
            throw new ArgumentException(
                "方向时段瓶颈需要至少两个有序控制格和非空等待位。",
                nameof(controlCells));
        }
        _controlOrder = new Dictionary<GridPosition, int>();
        for (int index = 0; index < controlCells.Count; index++)
        {
            if (!_controlOrder.TryAdd(controlCells[index], index))
            {
                throw new ArgumentException(
                    "方向时段控制域不能包含重复格。",
                    nameof(controlCells));
            }
        }
        if (holdingCells.Any(_controlOrder.ContainsKey))
        {
            throw new ArgumentException(
                "等待位不能位于方向时段控制域内。",
                nameof(holdingCells));
        }
        _holdingCells = holdingCells.ToHashSet();
        _options = options ?? EpochBottleneckOptions.Default;
        _options.Validate();
    }

    public string PolicyId =>
        $"{nameof(EpochBottleneckTrafficScheduler)}" +
        $"(ticks{_options.EpochTicks};cap{_options.MaxVehiclesPerEpoch})";

    public bool AllocatesRoutes => false;

    public EpochBottleneckOptions Options => _options;

    public bool ShouldHoldRouteAt(string robotId, GridPosition currentCell) =>
        _holdingCells.Contains(currentCell)
        && _holding.Contains(robotId)
        && !_admitted.Contains(robotId);

    public bool TryGetStagingStop(
        string robotId,
        GridPosition currentCell,
        GridPosition finalGoal,
        IReadOnlyList<GridPosition> plannedCells,
        out GridPosition stagingCell)
    {
        ArgumentNullException.ThrowIfNull(plannedCells);
        stagingCell = default;
        for (int index = 1; index < plannedCells.Count - 1; index++)
        {
            if (!_holdingCells.Contains(plannedCells[index])
                || !TryDirectionOf(
                    plannedCells.Skip(index).ToArray(),
                    out _)
                || !plannedCells.Skip(index + 1)
                    .Any(_controlOrder.ContainsKey))
            {
                continue;
            }
            stagingCell = plannedCells[index];
            return true;
        }
        return false;
    }

    public EpochBottleneckSnapshot CaptureSnapshot() =>
        new(
            _options,
            _direction,
            _epochEnd,
            _admitted.Count(id => !_entered.Contains(id)),
            _admitted.Count(_entered.Contains),
            EpochsOpened,
            AdmittedCount,
            CompletedCount,
            DeniedOppositeCount,
            DeniedCapacityCount,
            DeniedDrainingCount,
            DirectionSwitchCount,
            MaxHoldingWaitTicks);

    public long EpochsOpened { get; private set; }
    public long AdmittedCount { get; private set; }
    public long CompletedCount { get; private set; }
    public long DeniedOppositeCount { get; private set; }
    public long DeniedCapacityCount { get; private set; }
    public long DeniedDrainingCount { get; private set; }
    public long DirectionSwitchCount { get; private set; }
    public long MaxHoldingWaitTicks { get; private set; }

    public TrafficSchedulingPlan Schedule(
        TrafficSchedulingRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        UpdateAdmissions(request);
        _holding.Clear();
        var waitingByDirection = new Dictionary<
            BottleneckAppointmentDirection,
            List<(TrafficSchedulingRobotContext Robot, long Since)>>();
        foreach (TrafficSchedulingRobotContext robot in request.Robots)
        {
            if (!robot.IsTrafficDecisionCandidate
                || !_holdingCells.Contains(robot.CurrentCell)
                || !TryDirection(
                    robot,
                    out BottleneckAppointmentDirection direction))
            {
                continue;
            }
            _holding.Add(robot.RobotId);
            long since = _holdingSince.TryGetValue(
                robot.RobotId,
                out long known)
                    ? known
                    : request.Tick;
            _holdingSince[robot.RobotId] = since;
            MaxHoldingWaitTicks = Math.Max(
                MaxHoldingWaitTicks,
                request.Tick - since);
            if (!waitingByDirection.TryGetValue(
                    direction,
                    out List<(TrafficSchedulingRobotContext, long)>? list))
            {
                list = new List<(TrafficSchedulingRobotContext, long)>();
                waitingByDirection.Add(direction, list);
            }
            list.Add((robot, since));
        }

        TryOpenEpoch(request.Tick, waitingByDirection);
        var decisions = new List<TrafficSchedulingDecision>(
            request.Robots.Count);
        foreach (TrafficSchedulingRobotContext robot in request.Robots)
        {
            if (_controlOrder.ContainsKey(robot.CurrentCell)
                || _admitted.Contains(robot.RobotId))
            {
                decisions.Add(Proceed(robot, "epoch-admitted"));
                continue;
            }
            if (!_holding.Contains(robot.RobotId))
            {
                decisions.Add(
                    robot.IsTrafficDecisionCandidate
                    && TryDirection(robot, out _)
                        ? Defer(robot, "epoch-entry-without-staging")
                        : Proceed(robot, "outside-epoch-bottleneck"));
                continue;
            }
            if (!TryDirection(
                    robot,
                    out BottleneckAppointmentDirection direction))
            {
                decisions.Add(Defer(robot, "epoch-direction-unknown"));
                continue;
            }
            if (_direction is not null
                && direction != _direction)
            {
                DeniedOppositeCount++;
                decisions.Add(Defer(robot, "epoch-opposite-direction"));
                continue;
            }
            if (_admitted.Count > 0
                && request.Tick >= _epochEnd)
            {
                DeniedDrainingCount++;
                decisions.Add(Defer(robot, "epoch-draining"));
                continue;
            }
            if (_epochAdmitted >= _options.MaxVehiclesPerEpoch)
            {
                DeniedCapacityCount++;
                decisions.Add(Defer(robot, "epoch-capacity-full"));
                continue;
            }
            if (TryAdmit(robot.RobotId, direction, request.Tick))
            {
                decisions.Add(Proceed(robot, "epoch-admitted"));
            }
            else
            {
                DeniedDrainingCount++;
                decisions.Add(Defer(robot, "epoch-draining"));
            }
        }
        return new TrafficSchedulingPlan(
            Array.AsReadOnly(decisions.ToArray()));
    }

    public void Reset()
    {
        _admitted.Clear();
        _entered.Clear();
        _holding.Clear();
        _holdingSince.Clear();
        _direction = null;
        _epochStart = 0;
        _epochEnd = 0;
        _epochAdmitted = 0;
        EpochsOpened = 0;
        AdmittedCount = 0;
        CompletedCount = 0;
        DeniedOppositeCount = 0;
        DeniedCapacityCount = 0;
        DeniedDrainingCount = 0;
        DirectionSwitchCount = 0;
        MaxHoldingWaitTicks = 0;
    }

    private void UpdateAdmissions(TrafficSchedulingRequest request)
    {
        foreach (TrafficSchedulingRobotContext robot in request.Robots)
        {
            if (!_admitted.Contains(robot.RobotId))
            {
                continue;
            }
            bool inside = _controlOrder.ContainsKey(robot.CurrentCell);
            if (inside)
            {
                _entered.Add(robot.RobotId);
            }
            else if (_entered.Contains(robot.RobotId))
            {
                _admitted.Remove(robot.RobotId);
                _entered.Remove(robot.RobotId);
                _holdingSince.Remove(robot.RobotId);
                CompletedCount++;
            }
        }
    }

    private void TryOpenEpoch(
        long tick,
        Dictionary<
            BottleneckAppointmentDirection,
            List<(TrafficSchedulingRobotContext Robot, long Since)>>
            waiting)
    {
        if (_admitted.Count > 0
            || waiting.Count == 0)
        {
            return;
        }
        (BottleneckAppointmentDirection Direction, long Since,
            string RobotId)? selected = null;
        foreach ((BottleneckAppointmentDirection direction, var list) in waiting)
        {
            (TrafficSchedulingRobotContext Robot, long Since) first =
                list.OrderBy(item => item.Since)
                    .ThenBy(item => item.Robot.RobotId, StringComparer.Ordinal)
                    .First();
            if (selected is null
                || first.Since < selected.Value.Since
                || first.Since == selected.Value.Since
                    && string.CompareOrdinal(
                        first.Robot.RobotId,
                        selected.Value.RobotId) < 0)
            {
                selected = (direction, first.Since, first.Robot.RobotId);
            }
        }
        if (_direction is not null
            && _direction != selected!.Value.Direction)
        {
            DirectionSwitchCount++;
        }
        _direction = selected!.Value.Direction;
        _epochStart = tick;
        _epochEnd = checked(tick + _options.EpochTicks);
        _epochAdmitted = 0;
        EpochsOpened++;
    }

    private bool TryAdmit(
        string robotId,
        BottleneckAppointmentDirection direction,
        long tick)
    {
        if (_direction != direction
            || tick >= _epochEnd
            || _epochAdmitted >= _options.MaxVehiclesPerEpoch)
        {
            return false;
        }
        _admitted.Add(robotId);
        _epochAdmitted++;
        AdmittedCount++;
        return true;
    }

    private bool TryDirection(
        TrafficSchedulingRobotContext robot,
        out BottleneckAppointmentDirection direction)
    {
        IEnumerable<GridPosition> path =
            robot.RemainingPathCells.Count > 0
                ? robot.RemainingPathCells
                : robot.RequestedSegment
                    ?? Array.Empty<GridPosition>();
        return TryDirectionOf(path.ToArray(), out direction);
    }

    private bool TryDirectionOf(
        IReadOnlyList<GridPosition> path,
        out BottleneckAppointmentDirection direction)
    {
        int first = -1;
        int last = -1;
        foreach (GridPosition cell in path)
        {
            if (!_controlOrder.TryGetValue(cell, out int order))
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
            direction = default;
            return false;
        }
        direction = last > first
            ? BottleneckAppointmentDirection.Forward
            : BottleneckAppointmentDirection.Reverse;
        return true;
    }

    private static TrafficSchedulingDecision Proceed(
        TrafficSchedulingRobotContext robot,
        string reason) =>
        new(robot.RobotId, TrafficSchedulingAction.Proceed,
            reason, robot.RouteCandidates.Count > 0 ? 0 : -1);

    private static TrafficSchedulingDecision Defer(
        TrafficSchedulingRobotContext robot,
        string reason) =>
        new(robot.RobotId, TrafficSchedulingAction.DeferReservation,
            reason, robot.RouteCandidates.Count > 0 ? 0 : -1);
}
