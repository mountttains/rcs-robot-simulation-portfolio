using RobotSim.Core.Map;

namespace RobotSim.Core.Traffic;

/// <summary>
/// 为候选完整路径分配格-时间槽，低优先级车辆通过延后出发避免与高优先级车辆交叉。
/// </summary>
/// <remarks>
/// 规划顺序固定为等待更久者优先；每台车在已有占用表中寻找最早无冲突时间。
/// 格占用和相向边均被检查。车辆先安装路径，再在分配的开始 tick 获得行驶许可。
/// 这样后规划车辆不会形成阻塞高优先级车辆的等待边。
/// </remarks>
public sealed class TimeSlotTrafficScheduler
    : ITrafficScheduler,
      ITrafficSchedulerIdentity
{
    private const int SearchLimitTicks = 2_000;
    private const int ReservationSpanCells = 4;
    private readonly Dictionary<string, ScheduledPlan> _plans =
        new(StringComparer.Ordinal);

    public string PolicyId => nameof(TimeSlotTrafficScheduler);

    public bool AllocatesRoutes => true;

    public long PlannedCount { get; private set; }

    public long DelayedPlanCount { get; private set; }

    public TrafficSchedulingPlan Schedule(
        TrafficSchedulingRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        Prune(request);

        var reservations = new Dictionary<
            GridPosition,
            List<(long Start, long End, string RobotId)>>();
        foreach (TrafficSchedulingRobotContext robot in request.Robots)
        {
            foreach (GridPosition cell in robot.HeldCells)
            {
                AddReservation(
                    reservations,
                    cell,
                    request.Tick,
                    request.Tick
                    + Math.Max(1, robot.EstimatedTicksPerCell)
                    * ReservationSpanCells,
                    robot.RobotId);
            }
        }

        TrafficSchedulingRobotContext[] ordered = request.Robots
            .Where(robot =>
                robot.IsTrafficDecisionCandidate
                && (robot.HasActivePath
                    || robot.RouteCandidates.Count > 0))
            .OrderByDescending(robot =>
                WaitAge(request.Tick, robot))
            .ThenByDescending(robot => robot.TaskPriority)
            .ThenBy(robot => robot.RobotId, StringComparer.Ordinal)
            .ToArray();

        foreach (TrafficSchedulingRobotContext robot in ordered)
        {
            if (robot.HasActivePath
                && _plans.TryGetValue(
                    robot.RobotId,
                    out ScheduledPlan? existing)
                && IsContinuation(
                    existing.Cells,
                    robot.RemainingPathCells)
                && !IsExpired(existing, robot, request.Tick))
            {
                ReserveRemaining(
                    reservations,
                    existing,
                    robot.CurrentCell,
                    request.Tick);
                continue;
            }

            IReadOnlyList<IReadOnlyList<GridPosition>> paths =
                PathOptions(robot);
            int selectedIndex = -1;
            ScheduledPlan? best = null;
            int bestRouteIndex = -1;
            for (int index = 0; index < paths.Count; index++)
            {
                ScheduledPlan? candidate = FindEarliest(
                    robot.RobotId,
                    paths[index],
                    Math.Max(1, robot.EstimatedTicksPerCell),
                    request.Tick,
                    reservations);
                if (candidate is null)
                {
                    continue;
                }
                if (best is null
                    || candidate.StartTick < best.StartTick
                    || candidate.StartTick == best.StartTick
                       && candidate.Cells.Count < best.Cells.Count)
                {
                    best = candidate;
                    bestRouteIndex = robot.HasActivePath ? -1 : index;
                }
            }

            if (best is null)
            {
                _plans.Remove(robot.RobotId);
                continue;
            }

            selectedIndex = bestRouteIndex;
            _plans[robot.RobotId] = best;
            Reserve(reservations, best);
            PlannedCount++;
            if (best.StartTick > request.Tick)
            {
                DelayedPlanCount++;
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

            if (!_plans.TryGetValue(
                    robot.RobotId,
                    out ScheduledPlan? plan))
            {
                decisions.Add(new TrafficSchedulingDecision(
                    robot.RobotId,
                    TrafficSchedulingAction.DeferReservation,
                    robot.RouteCandidates.Count > 0
                        ? "time-slot-unavailable"
                        : "time-slot-path-not-ready",
                    robot.RouteCandidates.Count > 0 ? 0 : -1));
                continue;
            }

            bool ready = IsReady(robot, plan, request.Tick);
            int selectedRouteIndex =
                !robot.HasActivePath
                && robot.RouteCandidates.Count > 0
                    ? FindRouteIndex(
                        robot.RouteCandidates,
                        plan.Cells)
                    : -1;
            decisions.Add(new TrafficSchedulingDecision(
                robot.RobotId,
                ready
                    ? TrafficSchedulingAction.Proceed
                    : TrafficSchedulingAction.DeferReservation,
                ready
                    ? "time-slot-ready"
                    : "time-slot-wait",
                selectedRouteIndex));
        }

        return new TrafficSchedulingPlan(decisions);
    }

    private ScheduledPlan? FindEarliest(
        string robotId,
        IReadOnlyList<GridPosition> source,
        int ticksPerCell,
        long earliestTick,
        IReadOnlyDictionary<
            GridPosition,
            List<(long Start, long End, string RobotId)>> reservations)
    {
        GridPosition[] cells = source.ToArray();
        if (cells.Length == 0)
        {
            return null;
        }

        long limit = Math.Min(
            long.MaxValue,
            earliestTick + SearchLimitTicks);
        for (long start = earliestTick; start <= limit; start++)
        {
            bool available = true;
            for (int index = 0; index < cells.Length; index++)
            {
                long cellStart = SaturatingAdd(
                    start,
                    (long)index * ticksPerCell);
                long cellEnd = cellStart
                    + ticksPerCell * ReservationSpanCells;
                if (HasConflict(
                        reservations,
                        cells[index],
                        Math.Max(earliestTick, cellStart),
                        cellEnd,
                        robotId))
                {
                    available = false;
                    break;
                }

                if (index == 0)
                {
                    continue;
                }
                GridPosition previous = cells[index - 1];
                long previousStart = SaturatingAdd(
                    start,
                    (long)(index - 1) * ticksPerCell);
                long previousEnd = previousStart
                    + ticksPerCell * ReservationSpanCells;
                if (HasOppositeConflict(
                        reservations,
                        cells[index],
                        previous,
                        Math.Max(earliestTick, cellStart),
                        cellEnd,
                        robotId))
                {
                    available = false;
                    break;
                }
            }

            if (!available)
            {
                continue;
            }

            long[] actionTicks = new long[cells.Length];
            for (int index = 0; index < cells.Length; index++)
            {
                actionTicks[index] = SaturatingAdd(
                    start,
                    (long)index * ticksPerCell);
            }
            return new ScheduledPlan(
                robotId,
                Array.AsReadOnly(cells),
                Array.AsReadOnly(actionTicks),
                ticksPerCell,
                start);
        }
        return null;
    }

    private static bool HasConflict(
        IReadOnlyDictionary<
            GridPosition,
            List<(long Start, long End, string RobotId)>> reservations,
        GridPosition cell,
        long start,
        long end,
        string robotId)
    {
        return reservations.TryGetValue(
                cell,
                out List<(long Start, long End, string RobotId)>? intervals)
            && intervals.Any(interval =>
                !string.Equals(
                    interval.RobotId,
                    robotId,
                    StringComparison.Ordinal)
                && Overlaps(start, end, interval.Start, interval.End));
    }

    private static bool HasOppositeConflict(
        IReadOnlyDictionary<
            GridPosition,
            List<(long Start, long End, string RobotId)>> reservations,
        GridPosition from,
        GridPosition to,
        long start,
        long end,
        string robotId)
    {
        return HasConflict(
            reservations,
            to,
            start,
            end,
            robotId)
            || HasConflict(
                reservations,
                from,
                start,
                end,
                robotId);
    }

    private static bool Overlaps(
        long leftStart,
        long leftEnd,
        long rightStart,
        long rightEnd) =>
        leftStart < rightEnd && rightStart < leftEnd;

    private static void Reserve(
        Dictionary<
            GridPosition,
            List<(long Start, long End, string RobotId)>> reservations,
        ScheduledPlan plan)
    {
        for (int index = 0; index < plan.Cells.Count; index++)
        {
            long start = plan.ActionTicks[index];
            AddReservation(
                reservations,
                plan.Cells[index],
                start,
                start + plan.TicksPerCell * ReservationSpanCells,
                plan.RobotId);
        }
    }

    private static void ReserveRemaining(
        Dictionary<
            GridPosition,
            List<(long Start, long End, string RobotId)>> reservations,
        ScheduledPlan plan,
        GridPosition current,
        long tick)
    {
        int currentIndex = FindCellIndex(plan.Cells, current);
        if (currentIndex < 0)
        {
            return;
        }
        for (int index = currentIndex;
             index < plan.Cells.Count;
             index++)
        {
            long start = Math.Max(tick, plan.ActionTicks[index]);
            AddReservation(
                reservations,
                plan.Cells[index],
                start,
                start + plan.TicksPerCell * ReservationSpanCells,
                plan.RobotId);
        }
    }

    private static void AddReservation(
        Dictionary<
            GridPosition,
            List<(long Start, long End, string RobotId)>> reservations,
        GridPosition cell,
        long start,
        long end,
        string robotId)
    {
        if (!reservations.TryGetValue(
                cell,
                out List<(long Start, long End, string RobotId)>? intervals))
        {
            intervals = new List<
                (long Start, long End, string RobotId)>();
            reservations[cell] = intervals;
        }
        intervals.Add((start, end, robotId));
    }

    private static bool IsReady(
        TrafficSchedulingRobotContext robot,
        ScheduledPlan plan,
        long tick)
    {
        GridPosition current = robot.RemainingPathCells.Count > 0
            ? robot.RemainingPathCells[0]
            : robot.CurrentCell;
        int index = FindCellIndex(plan.Cells, current);
        if (index < 0)
        {
            return false;
        }
        int next = Math.Min(index + 1, plan.ActionTicks.Count - 1);
        return tick >= plan.ActionTicks[next];
    }

    private void Prune(TrafficSchedulingRequest request)
    {
        var present = request.Robots.ToDictionary(
            robot => robot.RobotId,
            StringComparer.Ordinal);
        foreach (string robotId in _plans.Keys.ToArray())
        {
            if (!present.TryGetValue(
                    robotId,
                    out TrafficSchedulingRobotContext? robot)
                || !robot.HasActivePath
                   && robot.RouteCandidates.Count == 0)
            {
                _plans.Remove(robotId);
            }
        }
    }

    private static IReadOnlyList<IReadOnlyList<GridPosition>>
        PathOptions(TrafficSchedulingRobotContext robot)
    {
        if (robot.HasActivePath
            && robot.RemainingPathCells.Count > 0)
        {
            return new[] { robot.RemainingPathCells };
        }
        return robot.RouteCandidates
            .OrderBy(candidate =>
                candidate.EstimatedTravelSeconds
                ?? candidate.Cells.Count)
            .Select(candidate => candidate.Cells)
            .ToArray();
    }

    private static int FindRouteIndex(
        IReadOnlyList<TrafficRouteCandidate> candidates,
        IReadOnlyList<GridPosition> path)
    {
        for (int index = 0; index < candidates.Count; index++)
        {
            if (candidates[index].Cells.SequenceEqual(path))
            {
                return index;
            }
        }
        return candidates.Count > 0 ? 0 : -1;
    }

    private static int FindCellIndex(
        IReadOnlyList<GridPosition> cells,
        GridPosition cell)
    {
        for (int index = 0; index < cells.Count; index++)
        {
            if (cells[index] == cell)
            {
                return index;
            }
        }
        return -1;
    }

    private static bool IsContinuation(
        IReadOnlyList<GridPosition> planned,
        IReadOnlyList<GridPosition> remaining)
    {
        if (remaining.Count == 0)
        {
            return true;
        }
        for (int start = 0; start < planned.Count; start++)
        {
            if (planned[start] != remaining[0]
                || planned.Count - start != remaining.Count)
            {
                continue;
            }
            bool matches = true;
            for (int offset = 0; offset < remaining.Count; offset++)
            {
                if (planned[start + offset] != remaining[offset])
                {
                    matches = false;
                    break;
                }
            }
            if (matches)
            {
                return true;
            }
        }
        return false;
    }

    private static bool IsExpired(
        ScheduledPlan plan,
        TrafficSchedulingRobotContext robot,
        long tick)
    {
        int currentIndex = FindCellIndex(
            plan.Cells,
            robot.CurrentCell);
        if (currentIndex < 0)
        {
            return true;
        }
        int nextIndex = Math.Min(
            currentIndex + 1,
            plan.ActionTicks.Count - 1);
        return tick > plan.ActionTicks[nextIndex];
    }

    private static long SaturatingAdd(long value, long increment) =>
        increment > 0 && value > long.MaxValue - increment
            ? long.MaxValue
            : value + increment;

    private static long WaitAge(
        long tick,
        TrafficSchedulingRobotContext robot) =>
        robot.SchedulingWaitSinceTick >= 0
            ? tick - robot.SchedulingWaitSinceTick
            : 0;

    private sealed record ScheduledPlan(
        string RobotId,
        IReadOnlyList<GridPosition> Cells,
        IReadOnlyList<long> ActionTicks,
        int TicksPerCell,
        long StartTick);
}
