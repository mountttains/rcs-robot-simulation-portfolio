using RobotSim.Core.Map;

namespace RobotSim.Core.Traffic;

public sealed record ControlledBottleneckRuntimeSnapshot(
    BottleneckAppointmentOptions Options,
    int PendingCount,
    int ScheduledCount,
    long PermittedCount,
    long ExpiredCount,
    long DirectionSwitchCount,
    long MaxWaitTicksObserved,
    long MaxEntryPermissionDelayTicks);

/// <summary>
/// 在现有方向令牌调度器外增加受控等待位和粗粒度时段准入。内层或预约表任一
/// 拒绝都不得放行；本类不写格所有权，最终仍由 TRAF 原子预约。
/// </summary>
public sealed class ControlledBottleneckTrafficScheduler
    : ITrafficScheduler,
      ITrafficSchedulerIdentity,
      ITrafficSchedulerReset,
      ITrafficSchedulingRouteHoldPolicy,
      ITrafficSchedulingStagingPolicy
{
    private readonly CorridorAdmissionTrafficScheduler _inner;
    private readonly Dictionary<GridPosition, BottleneckAppointmentDirection>
        _holdingDirections;
    private readonly HashSet<GridPosition> _holdingCells;
    private readonly Dictionary<GridPosition, int> _controlOrder;
    private readonly ControlledBottleneckAppointmentTable _appointments;
    private readonly HashSet<string> _wasInside =
        new(StringComparer.Ordinal);
    private readonly HashSet<string> _permittedOutstanding =
        new(StringComparer.Ordinal);
    private BottleneckAppointmentDirection? _permittedDirection;

    public ControlledBottleneckTrafficScheduler(
        CorridorAdmissionTrafficScheduler inner,
        IReadOnlyDictionary<
            GridPosition,
            BottleneckAppointmentDirection> holdingDirections,
        BottleneckAppointmentOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(inner);
        ArgumentNullException.ThrowIfNull(holdingDirections);
        if (holdingDirections.Count == 0)
        {
            throw new ArgumentException(
                "受控瓶颈至少需要一个等待位。",
                nameof(holdingDirections));
        }
        _inner = inner;
        _holdingDirections = new Dictionary<
            GridPosition,
            BottleneckAppointmentDirection>(holdingDirections);
        _holdingCells = holdingDirections.Keys.ToHashSet();
        _controlOrder = inner.ControlCells
            .Select((cell, index) => (cell, index))
            .ToDictionary(item => item.cell, item => item.index);
        _appointments =
            new ControlledBottleneckAppointmentTable(options);
        foreach ((GridPosition holding, BottleneckAppointmentDirection direction) in
                 _holdingDirections)
        {
            if (_controlOrder.ContainsKey(holding))
            {
                throw new ArgumentException(
                    "等待位不能位于瓶颈控制域内部。",
                    nameof(holdingDirections));
            }
            GridPosition endpoint = direction
                == BottleneckAppointmentDirection.Forward
                ? inner.ControlCells[0]
                : inner.ControlCells[^1];
            if (Math.Abs(holding.Row - endpoint.Row)
                + Math.Abs(holding.Column - endpoint.Column) != 1)
            {
                throw new ArgumentException(
                    "等待位必须与控制域对应方向的入口相邻。",
                    nameof(holdingDirections));
            }
        }
    }

    public ControlledBottleneckTrafficScheduler(
        CorridorAdmissionTrafficScheduler inner,
        IReadOnlySet<GridPosition> holdingCells,
        BottleneckAppointmentOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(inner);
        ArgumentNullException.ThrowIfNull(holdingCells);
        if (holdingCells.Count == 0
            || holdingCells.Any(inner.ControlCells.Contains))
        {
            throw new ArgumentException(
                "自然等待位集合必须非空且位于瓶颈控制域外。",
                nameof(holdingCells));
        }
        _inner = inner;
        _holdingDirections =
            new Dictionary<GridPosition, BottleneckAppointmentDirection>();
        _holdingCells = holdingCells.ToHashSet();
        _controlOrder = inner.ControlCells
            .Select((cell, index) => (cell, index))
            .ToDictionary(item => item.cell, item => item.index);
        _appointments =
            new ControlledBottleneckAppointmentTable(options);
    }

    public string PolicyId =>
        $"{nameof(ControlledBottleneckTrafficScheduler)}" +
        $"(slot{_appointments.Options.SlotTicks}" +
        $";batch{_appointments.Options.SlotsPerDirectionTurn})";

    public bool AllocatesRoutes => false;

    public BottleneckAppointmentOptions Options =>
        _appointments.Options;

    public bool ShouldHoldRouteAt(
        string robotId,
        GridPosition currentCell) =>
        _holdingCells.Contains(currentCell)
        && _appointments.IsAwaitingEntry(robotId);

    public bool TryGetStagingStop(
        string robotId,
        GridPosition currentCell,
        GridPosition finalGoal,
        IReadOnlyList<GridPosition> plannedCells,
        out GridPosition stagingCell)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        ArgumentNullException.ThrowIfNull(plannedCells);
        stagingCell = default;
        for (int index = 1;
             index < plannedCells.Count - 1;
             index++)
        {
            if (!_holdingCells.Contains(plannedCells[index]))
            {
                continue;
            }
            int first = -1;
            int last = -1;
            for (int scan = index + 1;
                 scan < plannedCells.Count;
                 scan++)
            {
                if (!_controlOrder.TryGetValue(
                        plannedCells[scan],
                        out int order))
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
                continue;
            }
            BottleneckAppointmentDirection actual =
                last > first
                    ? BottleneckAppointmentDirection.Forward
                    : BottleneckAppointmentDirection.Reverse;
            if (_holdingDirections.TryGetValue(
                    plannedCells[index],
                    out BottleneckAppointmentDirection required)
                && actual != required)
            {
                continue;
            }
            stagingCell = plannedCells[index];
            return true;
        }
        return false;
    }

    public long MaxEntryPermissionDelayTicks { get; private set; }

    public ControlledBottleneckRuntimeSnapshot CaptureSnapshot() =>
        new(
            Options,
            _appointments.PendingCount,
            _appointments.ScheduledCount,
            _appointments.PermittedCount,
            _appointments.ExpiredCount,
            _appointments.DirectionSwitchCount,
            _appointments.MaxWaitTicksObserved,
            MaxEntryPermissionDelayTicks);

    public TrafficSchedulingPlan Schedule(
        TrafficSchedulingRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        TrafficSchedulingPlan innerPlan = _inner.Schedule(request);
        innerPlan.ValidateFor(request);
        Dictionary<string, TrafficSchedulingDecision> inner =
            innerPlan.Decisions.ToDictionary(
                decision => decision.RobotId,
                StringComparer.Ordinal);

        foreach (TrafficSchedulingRobotContext robot in request.Robots)
        {
            bool inside =
                _controlOrder.ContainsKey(robot.CurrentCell);
            if (_wasInside.Contains(robot.RobotId) && !inside)
            {
                if (_appointments.CompleteEntry(
                        robot.RobotId,
                        request.Tick))
                {
                    _permittedOutstanding.Remove(robot.RobotId);
                    if (_permittedOutstanding.Count == 0)
                    {
                        _permittedDirection = null;
                    }
                }
                _wasInside.Remove(robot.RobotId);
            }
            if (inside)
            {
                _wasInside.Add(robot.RobotId);
            }
        }

        var decisions =
            new Dictionary<string, TrafficSchedulingDecision>(
                StringComparer.Ordinal);
        foreach (TrafficSchedulingRobotContext robot in request.Robots)
        {
            TrafficSchedulingDecision delegated =
                inner[robot.RobotId];
            if (!robot.IsTrafficDecisionCandidate
                || !_holdingCells.Contains(
                    robot.CurrentCell)
                || _controlOrder.ContainsKey(robot.CurrentCell))
            {
                decisions.Add(robot.RobotId, delegated);
                continue;
            }
            if (robot.HeldCells.Count != 1
                || robot.HeldCells[0] != robot.CurrentCell)
            {
                decisions.Add(
                    robot.RobotId,
                    Defer(
                        robot,
                        "bottleneck-holding-not-clear"));
                continue;
            }
            if (!TryReadDirection(
                    robot,
                    out BottleneckAppointmentDirection direction))
            {
                decisions.Add(
                    robot.RobotId,
                    Defer(
                        robot,
                        "bottleneck-appointment-direction-unknown"));
                continue;
            }
            if (delegated.Action
                != TrafficSchedulingAction.Proceed)
            {
                _appointments.Advance(request.Tick);
                decisions.Add(robot.RobotId, delegated);
                continue;
            }
            if (_permittedOutstanding.Count > 0
                && _permittedDirection != direction)
            {
                decisions.Add(
                    robot.RobotId,
                    Defer(
                        robot,
                        "bottleneck-permitted-direction-busy"));
                continue;
            }

            BottleneckAppointmentResult result =
                _appointments.Request(
                    robot.RobotId,
                    direction,
                    request.Tick);
            TrafficSchedulingDecision decision =
                ApplyAppointment(robot, result, request.Tick);
            decisions.Add(robot.RobotId, decision);
        }

        return new TrafficSchedulingPlan(
            request.Robots
                .Select(robot => decisions[robot.RobotId])
                .ToArray());
    }

    public void Reset()
    {
        _appointments.Reset();
        _wasInside.Clear();
        _permittedOutstanding.Clear();
        _permittedDirection = null;
        MaxEntryPermissionDelayTicks = 0;
    }

    private TrafficSchedulingDecision ApplyAppointment(
        TrafficSchedulingRobotContext robot,
        BottleneckAppointmentResult result,
        long tick)
    {
        switch (result.Status)
        {
            case BottleneckAppointmentStatus.Scheduled
                when result.Slot is { } slot
                     && tick >= slot.StartTick:
            {
                BottleneckAppointmentResult entered =
                    _appointments.TryEnter(
                        robot.RobotId,
                        tick);
                if (entered.Status
                    == BottleneckAppointmentStatus.Permitted)
                {
                    _permittedOutstanding.Add(robot.RobotId);
                    _permittedDirection =
                        entered.Slot!.Direction;
                    MaxEntryPermissionDelayTicks = Math.Max(
                        MaxEntryPermissionDelayTicks,
                        tick - slot.StartTick);
                    return Proceed(
                        robot,
                        "bottleneck-appointment-permitted");
                }
                return Defer(
                    robot,
                    entered.Status
                        == BottleneckAppointmentStatus.Early
                            ? "bottleneck-appointment-early"
                            : "bottleneck-appointment-not-ready");
            }
            case BottleneckAppointmentStatus.Scheduled:
            case BottleneckAppointmentStatus.Queued:
                return Defer(
                    robot,
                    "bottleneck-appointment-wait");
            case BottleneckAppointmentStatus.AlreadyConsumed:
                return Proceed(
                    robot,
                    "bottleneck-appointment-consumed");
            case BottleneckAppointmentStatus.Cooldown:
                return Defer(
                    robot,
                    "bottleneck-appointment-miss-cooldown");
            case BottleneckAppointmentStatus.QueueFull:
                return Defer(
                    robot,
                    "bottleneck-appointment-queue-full");
            default:
                return Defer(
                    robot,
                    "bottleneck-appointment-denied");
        }
    }

    private bool TryReadDirection(
        TrafficSchedulingRobotContext robot,
        out BottleneckAppointmentDirection direction)
    {
        direction = default;
        IEnumerable<GridPosition> path =
            robot.RemainingPathCells.Count > 0
                ? robot.RemainingPathCells
                : robot.RequestedSegment
                    ?? Array.Empty<GridPosition>();
        int first = -1;
        int last = -1;
        GridPosition firstCell = default;
        foreach (GridPosition cell in path)
        {
            if (!_controlOrder.TryGetValue(cell, out int order))
            {
                continue;
            }
            if (first < 0)
            {
                first = order;
                firstCell = cell;
            }
            last = order;
        }
        if (first < 0
            || last == first
            || Math.Abs(firstCell.Row - robot.CurrentCell.Row)
                + Math.Abs(
                    firstCell.Column - robot.CurrentCell.Column) != 1)
        {
            return false;
        }
        BottleneckAppointmentDirection actual =
            last > first
                ? BottleneckAppointmentDirection.Forward
                : BottleneckAppointmentDirection.Reverse;
        if (_holdingDirections.TryGetValue(
                robot.CurrentCell,
                out BottleneckAppointmentDirection required)
            && required != actual)
        {
            return false;
        }
        direction = actual;
        return true;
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
}
