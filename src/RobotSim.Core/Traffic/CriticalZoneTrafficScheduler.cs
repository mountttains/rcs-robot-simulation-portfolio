using System.Collections.Frozen;
using RobotSim.Core.Map;

namespace RobotSim.Core.Traffic;

public sealed record TrafficCriticalZone
{
    public TrafficCriticalZone(
        string zoneId,
        IReadOnlyCollection<GridPosition> cells)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(zoneId);
        ArgumentNullException.ThrowIfNull(cells);
        if (cells.Count == 0)
        {
            throw new ArgumentException(
                "临界区必须至少包含一个格。",
                nameof(cells));
        }

        GridPosition[] snapshot = cells.Distinct().ToArray();
        if (snapshot.Length == 0)
        {
            throw new ArgumentException(
                "临界区格集合不能为空。",
                nameof(cells));
        }

        ZoneId = zoneId;
        Cells = snapshot.ToFrozenSet();
    }

    public string ZoneId { get; }

    public IReadOnlySet<GridPosition> Cells { get; }
}

/// <summary>
/// 对死锁热点临界区实施单占用准入门禁。
/// </summary>
/// <remarks>
/// 已经在临界区内的车辆允许继续退出；尚未进入的车辆必须获得其路径涉及的全部
/// 临界区许可。任一区域已被其他车辆占用时暂缓新增预约。该策略不规划路线，
/// 只降低多个车辆在热点内形成环的概率。
/// </remarks>
public sealed class CriticalZoneTrafficScheduler
    : ITrafficScheduler,
      ITrafficSchedulerIdentity
{
    private readonly IReadOnlyList<TrafficCriticalZone> _zones;

    public CriticalZoneTrafficScheduler(
        IReadOnlyList<TrafficCriticalZone> zones)
    {
        ArgumentNullException.ThrowIfNull(zones);
        TrafficCriticalZone[] snapshot = zones.ToArray();
        if (snapshot.Length == 0 || snapshot.Any(zone => zone is null))
        {
            throw new ArgumentException(
                "临界区调度器至少需要一个非 null 区域。",
                nameof(zones));
        }
        if (snapshot
            .GroupBy(zone => zone.ZoneId, StringComparer.Ordinal)
            .Any(group => group.Count() > 1))
        {
            throw new ArgumentException(
                "临界区标识不能重复。",
                nameof(zones));
        }

        _zones = Array.AsReadOnly(snapshot);
    }

    public string PolicyId =>
        nameof(CriticalZoneTrafficScheduler);

    public IReadOnlyList<TrafficCriticalZone> Zones => _zones;

    public TrafficSchedulingPlan Schedule(
        TrafficSchedulingRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var decisions = new List<TrafficSchedulingDecision>(
            request.Robots.Count);
        var decided = new HashSet<string>(StringComparer.Ordinal);
        var occupiedZones = new HashSet<string>(StringComparer.Ordinal);

        foreach (TrafficSchedulingRobotContext robot in request.Robots
                     .Where(IsInsideAnyZone)
                     .OrderBy(robot => robot.RobotId, StringComparer.Ordinal))
        {
            foreach (TrafficCriticalZone zone in ZonesContaining(
                         robot.CurrentCell,
                         robot.HeldCells))
            {
                occupiedZones.Add(zone.ZoneId);
            }
            decisions.Add(new TrafficSchedulingDecision(
                robot.RobotId,
                TrafficSchedulingAction.Proceed,
                "critical-zone-existing-occupant",
                robot.RouteCandidates.Count > 0 ? 0 : -1));
            decided.Add(robot.RobotId);
        }

        var admittedZones = new HashSet<string>(
            occupiedZones,
            StringComparer.Ordinal);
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
            string[] requiredZones = RequiredEntranceZones(robot);
            if (requiredZones.Length == 0)
            {
                decisions.Add(Proceed(
                    robot,
                    "outside-critical-zones"));
                decided.Add(robot.RobotId);
                continue;
            }

            if (requiredZones.Any(admittedZones.Contains))
            {
                decisions.Add(Defer(
                    robot,
                    "critical-zone-occupied"));
                decided.Add(robot.RobotId);
                continue;
            }

            admittedZones.UnionWith(requiredZones);
            decisions.Add(Proceed(
                robot,
                "critical-zones-admitted"));
            decided.Add(robot.RobotId);
        }

        foreach (TrafficSchedulingRobotContext robot in request.Robots
                     .Where(robot => !decided.Contains(robot.RobotId))
                     .OrderBy(robot => robot.RobotId, StringComparer.Ordinal))
        {
            decisions.Add(Proceed(
                robot,
                robot.IsTrafficDecisionCandidate
                    ? "critical-zone-non-reservation-step"
                    : "outside-global-traffic-scheduling"));
        }

        return new TrafficSchedulingPlan(decisions);
    }

    private bool IsInsideAnyZone(
        TrafficSchedulingRobotContext robot) =>
        ZonesContaining(robot.CurrentCell, robot.HeldCells).Any();

    private IEnumerable<TrafficCriticalZone> ZonesContaining(
        GridPosition current,
        IReadOnlyList<GridPosition> held) =>
        _zones.Where(zone =>
            zone.Cells.Contains(current)
            || held.Any(zone.Cells.Contains));

    private string[] RequiredEntranceZones(
        TrafficSchedulingRobotContext robot)
    {
        IEnumerable<GridPosition> path =
            robot.RequestedSegment
            ?? robot.RemainingPathCells;
        GridPosition[] cells = path.Take(8).ToArray();
        return _zones
            .Where(zone => cells.Any(zone.Cells.Contains))
            .Select(zone => zone.ZoneId)
            .Order(StringComparer.Ordinal)
            .ToArray();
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
