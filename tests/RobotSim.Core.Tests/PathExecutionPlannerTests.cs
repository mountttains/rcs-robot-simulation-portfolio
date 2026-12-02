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
            new(6, 7),
        };

        ExecutionSegmentPlan full = planner.PlanSegment(route, 0);
        ExecutionSegmentPlan window = planner.PlanSegment(route, 0, reservationWindowCells: 1);

        Assert.Equal(2, full.EndIndex);
        Assert.Equal(new GridPosition(5, 7), full.DestinationCell);
        Assert.Equal(1, window.EndIndex);
        Assert.Equal(new[] { new GridPosition(5, 5), new GridPosition(5, 6) }, window.Cells);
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
            int reservationWindowCells = 0)
        {
            SegmentPlans++;
            return _inner.PlanSegment(route, startIndex, reservationWindowCells);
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
