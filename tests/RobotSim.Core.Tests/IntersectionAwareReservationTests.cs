using RobotSim.Core.Map;
using RobotSim.Core.Pathfinding;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Tests;

/// <summary>
/// 路口保护区滚动预约的最小回归场景。
/// </summary>
/// <remarks>
/// 这组测试只证明新候选修正了“前方仍在同一长直段就整体停车”，并保留同格安全；
/// 多场地吞吐、死锁率和恢复代价仍须由 ADR-0022 的多场景实验给出。
/// </remarks>
public sealed class IntersectionAwareReservationTests
{
    private static GridMap CreateSingleCorridor()
    {
        var open = new HashSet<GridPosition>();
        for (int column = 1; column <= 28; column++)
        {
            open.Add(new GridPosition(10, column));
        }

        var blocked = new List<GridPosition>();
        for (int row = 0; row < PathfindingTestMaps.Rows; row++)
        {
            for (int column = 0;
                 column < PathfindingTestMaps.Columns;
                 column++)
            {
                var cell = new GridPosition(row, column);
                if (!open.Contains(cell))
                {
                    blocked.Add(cell);
                }
            }
        }

        return new GridMap(
            PathfindingTestMaps.Rows,
            PathfindingTestMaps.Columns,
            PathfindingTestMaps.CellSizeMeters,
            blocked);
    }

    private static FleetSimulation CreateFleet(
        GridMap map,
        FleetTuningOptions tuning)
    {
        var fleet = new FleetSimulation(
            map,
            new IntersectionMap(map),
            stepSeconds: 0.05,
            tuning);

        foreach ((string id, int column) in new[]
                 {
                     ("R01", 12),
                     ("R02", 2),
                 })
        {
            GridPosition start = new(10, column);
            WorldPosition center = map.GetCellCenter(start);
            fleet.AddRobot(new AgvRobot(
                id,
                new Pose2D(center.XMeters, center.YMeters, 0.0),
                maxSpeedMps: 3.0,
                accelerationMps2: 6.0,
                angularSpeedDegPerSec: 360.0));
        }

        return fleet;
    }

    private static int FirstFollowerMovementTick(
        FleetTuningOptions tuning,
        int maxTicks)
    {
        GridMap map = CreateSingleCorridor();
        FleetSimulation fleet = CreateFleet(map, tuning);
        fleet.SetGoal("R01", new GridPosition(10, 24));
        fleet.SetGoal("R02", new GridPosition(10, 22));

        var occupied = new HashSet<GridPosition>();
        int firstMovementTick = maxTicks;
        for (int tick = 0; tick < maxTicks; tick++)
        {
            fleet.Step();
            FleetSnapshot snapshot = fleet.GetSnapshot();
            foreach (AgvSnapshot robot in snapshot.Robots)
            {
                Assert.True(
                    occupied.Add(robot.Cell),
                    $"tick {tick} 出现两车同格 {robot.Cell}。");
            }

            occupied.Clear();
            AgvSnapshot follower = snapshot.Robots.Single(
                robot => robot.RobotId == "R02");
            if (follower.Cell.Column > 2)
            {
                firstMovementTick = tick;
                break;
            }
        }

        return firstMovementTick;
    }

    [Fact]
    public void RollingWindow_GrantsNextCellWhenLeaderOwnsDistantStraightSegment()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        var traffic = new TrafficController(new IntersectionMap(map));
        Assert.True(traffic.TryReserve(
            "R01",
            Enumerable.Range(12, 13)
                .Select(column => new GridPosition(10, column))
                .ToArray()).IsGranted);
        Assert.True(traffic.TryReserve(
            "R02",
            new[] { new GridPosition(10, 2) }).IsGranted);

        GridPosition[] followerRoute = Enumerable.Range(2, 21)
            .Select(column => new GridPosition(10, column))
            .ToArray();
        var rolling = new PathExecutionController(
            map,
            new DefaultPathExecutionPlanner());
        rolling.State.Accept(followerRoute);

        SegmentReservationAttempt rollingAttempt =
            rolling.TryReserveNextSegment(
                "R02",
                traffic,
                reservationWindowCells: 1,
                tick: 0);

        Assert.True(rollingAttempt.IsGranted);
        Assert.Equal(new GridPosition(10, 3), rollingAttempt.Segment.DestinationCell);

        var legacyTraffic = new TrafficController(new IntersectionMap(map));
        Assert.True(legacyTraffic.TryReserve(
            "R01",
            Enumerable.Range(12, 13)
                .Select(column => new GridPosition(10, column))
                .ToArray()).IsGranted);
        Assert.True(legacyTraffic.TryReserve(
            "R02",
            new[] { new GridPosition(10, 2) }).IsGranted);
        var legacy = new PathExecutionController(
            map,
            new DefaultPathExecutionPlanner());
        legacy.State.Accept(followerRoute);
        SegmentReservationAttempt legacyAttempt =
            legacy.TryReserveNextSegment(
                "R02",
                legacyTraffic,
                reservationWindowCells: 0,
                tick: 0);

        Assert.False(legacyAttempt.IsGranted);

        var fallbackTraffic = new TrafficController(new IntersectionMap(map));
        Assert.True(fallbackTraffic.TryReserve(
            "R01",
            Enumerable.Range(12, 13)
                .Select(column => new GridPosition(10, column))
                .ToArray()).IsGranted);
        Assert.True(fallbackTraffic.TryReserve(
            "R02",
            new[] { new GridPosition(10, 2) }).IsGranted);
        var fallback = new PathExecutionController(
            map,
            new DefaultPathExecutionPlanner());
        fallback.State.Accept(followerRoute);

        SegmentReservationAttempt fallbackAttempt =
            fallback.TryReserveNextSegment(
                "R02",
                fallbackTraffic,
                reservationWindowCells: 0,
                tick: 0,
                blockedSegmentFallbackCells:
                    FleetTuningOptions.BlockedSegmentFallbackToBlocker,
                blockedSegmentFallbackMinDistanceCells: 2);

        Assert.True(fallbackAttempt.IsGranted);
        Assert.Equal(
            new GridPosition(10, 11),
            fallbackAttempt.Segment.DestinationCell);
        Assert.True(
            fallbackAttempt.Segment.EffectiveReservationEndIndex <
            followerRoute.Length - 1);
    }

    [Fact]
    public void BlockedFallback_DoesNotEngageForNearBlocker()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        var traffic = new TrafficController(new IntersectionMap(map));
        Assert.True(traffic.TryReserve(
            "R01",
            new[] { new GridPosition(10, 3) }).IsGranted);
        Assert.True(traffic.TryReserve(
            "R02",
            new[] { new GridPosition(10, 2) }).IsGranted);

        GridPosition[] followerRoute = Enumerable.Range(2, 21)
            .Select(column => new GridPosition(10, column))
            .ToArray();
        var controller = new PathExecutionController(
            map,
            new DefaultPathExecutionPlanner());
        controller.State.Accept(followerRoute);

        SegmentReservationAttempt attempt =
            controller.TryReserveNextSegment(
                "R02",
                traffic,
                reservationWindowCells: 0,
                tick: 0,
                blockedSegmentFallbackCells:
                    FleetTuningOptions.BlockedSegmentFallbackToBlocker,
                blockedSegmentFallbackMinDistanceCells: 2);

        Assert.False(attempt.IsGranted);
        Assert.Equal(new GridPosition(10, 3), attempt.Result.BlockingCell);
    }

    [Fact]
    public void ProtectedIntersections_ExcludeOpenAreaInterior()
    {
        GridMap openMap = PathfindingTestMaps.CreateEmpty();
        var openIntersections = new IntersectionMap(openMap);
        GridPosition openInterior = new(15, 15);

        Assert.True(openIntersections.IsIntersection(openInterior));
        Assert.False(openIntersections.IsProtectedIntersection(openInterior));

        var openCells = new HashSet<GridPosition>
        {
            new(3, 1),
            new(3, 2),
            new(3, 3),
            new(3, 4),
            new(3, 5),
            new(1, 3),
            new(2, 3),
            new(4, 3),
            new(5, 3),
        };
        var blocked = new List<GridPosition>();
        for (int row = 0; row < 7; row++)
        {
            for (int column = 0; column < 7; column++)
            {
                var cell = new GridPosition(row, column);
                if (!openCells.Contains(cell))
                {
                    blocked.Add(cell);
                }
            }
        }

        var corridorIntersections = new IntersectionMap(
            new GridMap(7, 7, 0.55, blocked));
        Assert.True(corridorIntersections.IsProtectedIntersection(
            new GridPosition(3, 3)));
    }

    [Fact]
    public void RollingWindow_AllowsFollowerToAdvanceTenCellsBehindLeader()
    {
        Assert.Equal(
            FleetTuningOptions.BlockedSegmentFallbackToBlocker,
            FleetTuningOptions.IntersectionAwareFallback
                .BlockedSegmentFallbackCells);
        Assert.Equal(
            2,
            FleetTuningOptions.IntersectionAwareFallback
                .BlockedSegmentFallbackMinDistanceCells);
        Assert.True(
            FleetTuningOptions.IntersectionAwareFallback
                .EventDrivenReplanning);
        Assert.Equal(
            EventReplanTrigger.Blocked,
            FleetTuningOptions.IntersectionAwareFallback
                .EventReplanTrigger);
        Assert.Equal(
            2,
            FleetTuningOptions.IntersectionAwareFallback
                .MaxEventReplansPerGoal);
        Assert.True(
            FleetTuningOptions.IntersectionAwareFallback
                .AllowBoundedEventReplanDetour);
        Assert.Equal(
            EventReplanQualityPolicy.RequireLowerObjectiveCost,
            FleetTuningOptions.IntersectionAwareFallback
                .EventReplanQualityPolicy);
        int legacyMovementTick = FirstFollowerMovementTick(
            FleetTuningOptions.EfficiencyFirst,
            maxTicks: 120);
        int rollingMovementTick = FirstFollowerMovementTick(
            FleetTuningOptions.IntersectionAwareFallback,
            maxTicks: 120);

        Assert.True(
            rollingMovementTick < legacyMovementTick,
            "滚动预约应让后车更早推进；" +
            $"整段模式首次移动 tick={legacyMovementTick}，" +
            $"滚动模式首次移动 tick={rollingMovementTick}。");
    }
}
