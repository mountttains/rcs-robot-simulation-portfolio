using RobotSim.Core.Map;
using RobotSim.Core.Pathfinding;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Tests;

public class PathExecutionPlannerTests
{
    [Fact]
    public void PlanSegment_StopsAtDirectionChangeAndHonorsWindow()
    {
        var planner = new DefaultPathExecutionPlanner();
        GridPosition[] route =
        {
            new(5, 5),
            new(5, 6),
            new(5, 7),
            new(5, 8),
            new(5, 9),
            new(6, 9),
        };

        ExecutionSegmentPlan full = planner.PlanSegment(route, 0);
        ExecutionSegmentPlan window = planner.PlanSegment(route, 0, reservationWindowCells: 1);

        Assert.Equal(4, full.EndIndex);
        Assert.Equal(new GridPosition(5, 9), full.DestinationCell);
        Assert.Equal(1, window.EndIndex);
        Assert.Equal(new[] { new GridPosition(5, 5), new GridPosition(5, 6) }, window.Cells);
    }

    [Fact]
    public void PlanSegment_WindowOneStopsBeforeDistantProtectedZone()
    {
        var planner = new DefaultPathExecutionPlanner();
        GridPosition[] route =
        {
            new(5, 0),
            new(5, 1),
            new(5, 2),
            new(5, 3),
            new(5, 4),
            new(5, 5),
            new(5, 6),
        };

        ExecutionSegmentPlan segment = planner.PlanSegment(
            route,
            startIndex: 0,
            reservationWindowCells: 1,
            protectedCells: new HashSet<GridPosition> { route[4] });

        Assert.Equal(1, segment.EndIndex);
        Assert.Equal(1, segment.EffectiveReservationEndIndex);
        Assert.Equal(new[] { route[0], route[1] }, segment.Cells);
    }

    [Fact]
    public void PlanSegment_IntersectionZoneIsReservedAtomically()
    {
        var planner = new DefaultPathExecutionPlanner();
        GridPosition[] route =
        {
            new(5, 0),
            new(5, 1),
            new(5, 2),
            new(5, 3),
            new(5, 4),
            new(5, 5),
            new(5, 6),
        };

        ExecutionSegmentPlan segment = planner.PlanSegment(
            route,
            startIndex: 0,
            reservationWindowCells: 4,
            protectedCells: new HashSet<GridPosition> { route[4] });

        Assert.Equal(5, segment.EndIndex);
        Assert.Equal(5, segment.EffectiveReservationEndIndex);
        Assert.Equal(route[5], segment.DestinationCell);
        Assert.Equal(route[5], segment.ReservationDestinationCell);
        Assert.Equal(route[..6], segment.Cells);
    }

    [Fact]
    public void PlanSegment_TurnZoneReservesExitButMoveStopsAtCorner()
    {
        var planner = new DefaultPathExecutionPlanner();
        GridPosition[] route =
        {
            new(5, 0),
            new(5, 1),
            new(5, 2),
            new(5, 3),
            new(5, 4),
            new(5, 5),
            new(5, 6),
            new(6, 6),
        };

        ExecutionSegmentPlan segment = planner.PlanSegment(
            route,
            startIndex: 0,
            reservationWindowCells: 5);

        Assert.Equal(6, segment.EndIndex);
        Assert.Equal(7, segment.EffectiveReservationEndIndex);
        Assert.Equal(route[6], segment.DestinationCell);
        Assert.Equal(route[7], segment.ReservationDestinationCell);
        Assert.Equal(route, segment.Cells);
    }

    [Fact]
    public void PlanSegment_MaxReservationCellsLimitsStraightCorridor()
    {
        var planner = new DefaultPathExecutionPlanner();
        GridPosition[] route = Enumerable.Range(0, 10)
            .Select(column => new GridPosition(5, column))
            .ToArray();

        ExecutionSegmentPlan segment = planner.PlanSegment(
            route,
            startIndex: 0,
            reservationWindowCells: 8,
            maxReservationCells: 3);

        Assert.Equal(2, segment.EndIndex);
        Assert.Equal(2, segment.EffectiveReservationEndIndex);
        Assert.Equal(route[..3], segment.Cells);
    }

    [Fact]
    public void PlanSegment_MaxReservationCellsStopsBeforeAtomicProtection()
    {
        var planner = new DefaultPathExecutionPlanner();
        GridPosition[] route = Enumerable.Range(0, 10)
            .Select(column => new GridPosition(5, column))
            .ToArray();

        ExecutionSegmentPlan segment = planner.PlanSegment(
            route,
            startIndex: 0,
            reservationWindowCells: 8,
            protectedCells: new HashSet<GridPosition> { route[4] },
            maxReservationCells: 3);

        Assert.Equal(2, segment.EndIndex);
        Assert.Equal(2, segment.EffectiveReservationEndIndex);
        Assert.Equal(route[..3], segment.Cells);
    }

    [Fact]
    public void PlanSegment_LimitOverridesOversizedAtomicProtectionAtHardBoundary()
    {
        var planner = new DefaultPathExecutionPlanner();
        GridPosition[] route = Enumerable.Range(0, 10)
            .Select(column => new GridPosition(5, column))
            .ToArray();

        ExecutionSegmentPlan segment = planner.PlanSegment(
            route,
            startIndex: 3,
            reservationWindowCells: 8,
            protectedCells: new HashSet<GridPosition> { route[4] },
            maxReservationCells: 2);

        Assert.Equal(4, segment.EndIndex);
        Assert.Equal(4, segment.EffectiveReservationEndIndex);
        Assert.Equal(route[3..5], segment.Cells);
    }

    [Fact]
    public void PlanSegment_RetainedCellOverridesRollingWindowHardLimit()
    {
        var planner = new DefaultPathExecutionPlanner();
        GridPosition[] route = Enumerable.Range(0, 7)
            .Select(column => new GridPosition(5, column))
            .ToArray();

        ExecutionSegmentPlan segment = planner.PlanSegment(
            route,
            startIndex: 0,
            reservationWindowCells: 1,
            protectedCells: new HashSet<GridPosition> { route[2] },
            maxReservationCells: 2,
            retainedReservationCells:
                new HashSet<GridPosition> { route[5] });

        Assert.Equal(5, segment.EndIndex);
        Assert.Equal(5, segment.EffectiveReservationEndIndex);
        Assert.Equal(route[..6], segment.Cells);
        Assert.Equal(route[5], segment.ReservationDestinationCell);
    }

    [Fact]
    public void PlanNextCommand_AlignedHeadingProducesAxialMove()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        GridPosition start = new(5, 5);
        GridPosition end = new(5, 8);
        WorldPosition center = map.GetCellCenter(start);
        var planner = new DefaultPathExecutionPlanner();

        ExecutionCommandPlan command = planner.PlanNextCommand(
            map,
            new Pose2D(center.XMeters, center.YMeters, 0.0),
            new[] { start, new GridPosition(5, 6), new GridPosition(5, 7), end },
            startIndex: 0,
            endIndex: 3);

        Assert.False(command.NeedsTurn);
        Assert.True(command.SegmentMoving);
        RobotCommand.Move move = Assert.IsType<RobotCommand.Move>(command.Command);
        Assert.Equal(map.CellSizeMeters * 3, move.DistanceMeters, precision: 6);
    }

    [Fact]
    public void PlanNextCommand_TurningAndMovingRemainSeparateSteps()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        GridPosition start = new(5, 5);
        WorldPosition center = map.GetCellCenter(start);
        var planner = new DefaultPathExecutionPlanner();

        ExecutionCommandPlan command = planner.PlanNextCommand(
            map,
            new Pose2D(center.XMeters, center.YMeters, 0.0),
            new[] { start, new GridPosition(6, 5) },
            startIndex: 0,
            endIndex: 1);

        Assert.True(command.NeedsTurn);
        Assert.False(command.SegmentMoving);
        RobotCommand.Turn turn = Assert.IsType<RobotCommand.Turn>(command.Command);
        Assert.Equal(90.0, Math.Abs(turn.AngleDegrees), precision: 6);
    }

    [Fact]
    public void FleetSimulation_UsesInjectedExecutionPlanner()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        var planner = new CountingExecutionPlanner();
        var fleet = new FleetSimulation(
            map,
            new IntersectionMap(map),
            0.05,
            executionPlanner: planner);
        GridPosition start = new(5, 5);
        WorldPosition center = map.GetCellCenter(start);
        fleet.AddRobot(new AgvRobot(
            "R01",
            new Pose2D(center.XMeters, center.YMeters, 0.0),
            1.5,
            2.0,
            90.0));
        fleet.SetGoal("R01", new GridPosition(5, 7));

        for (int i = 0; i < 20 && planner.CommandPlans == 0; i++)
        {
            fleet.Step();
        }

        Assert.True(planner.SegmentPlans > 0);
        Assert.True(planner.CommandPlans > 0);
        Assert.Same(planner, fleet.ExecutionPlanner);
    }

    private sealed class CountingExecutionPlanner : IPathExecutionPlanner
    {
        private readonly DefaultPathExecutionPlanner _inner = new();

        public int SegmentPlans { get; private set; }

        public int CommandPlans { get; private set; }

        public ExecutionSegmentPlan PlanSegment(
            IReadOnlyList<GridPosition> route,
            int startIndex,
            int reservationWindowCells = 0,
            IReadOnlySet<GridPosition>? protectedCells = null,
            int maxReservationCells = 0,
            IReadOnlySet<GridPosition>? retainedReservationCells = null,
            int maxExecutionCells = 0)
        {
            SegmentPlans++;
            return _inner.PlanSegment(
                route,
                startIndex,
                reservationWindowCells,
                protectedCells,
                maxReservationCells,
                retainedReservationCells,
                maxExecutionCells);
        }

        public ExecutionCommandPlan PlanNextCommand(
            GridMap map,
            Pose2D pose,
            IReadOnlyList<GridPosition> route,
            int startIndex,
            int endIndex)
        {
            CommandPlans++;
            return _inner.PlanNextCommand(map, pose, route, startIndex, endIndex);
        }
    }
}
