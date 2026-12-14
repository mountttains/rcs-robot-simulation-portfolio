using RobotSim.Core.Map;
using RobotSim.Core.Pathfinding;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Tests;

public sealed class PathSmootherTests
{
    private sealed class FixedPathPlanner(
        IReadOnlyList<GridPosition> cells) : IPathPlanner
    {
        public string AlgorithmId => "fixed-smoother-test";

        public PathResult Plan(PathPlanningRequest request) =>
            PathResult.CreateSuccess(
                cells,
                expandedNodes: cells.Count,
                elapsedMs: 0.0,
                objectiveCost:
                    PathCostModel.EvaluatePathCost(request, cells));
    }

    private static int CountTurns(IReadOnlyList<GridPosition> cells)
    {
        int turns = 0;
        for (int index = 1; index + 1 < cells.Count; index++)
        {
            int firstRow = cells[index].Row - cells[index - 1].Row;
            int firstColumn = cells[index].Column - cells[index - 1].Column;
            int secondRow = cells[index + 1].Row - cells[index].Row;
            int secondColumn =
                cells[index + 1].Column - cells[index].Column;
            if (firstRow != secondRow ||
                firstColumn != secondColumn)
            {
                turns++;
            }
        }

        return turns;
    }

    [Fact]
    public void Simplify_CollapsesStaircaseIntoMinimalTurnPath()
    {
        var map = new GridMap(5, 5, 0.55);
        GridPosition[] staircase =
        [
            new(0, 0),
            new(0, 1),
            new(1, 1),
            new(1, 2),
            new(2, 2),
        ];

        IReadOnlyList<GridPosition> simplified =
            PathSmoother.Simplify(
                map,
                staircase,
                hardBlocked: null);

        Assert.Equal(staircase[0], simplified[0]);
        Assert.Equal(staircase[^1], simplified[^1]);
        Assert.True(CountTurns(simplified) < CountTurns(staircase));
        Assert.Equal(1, CountTurns(simplified));
    }

    [Fact]
    public void Simplify_DoesNotCutThroughMapObstacles()
    {
        var verticalWall = new[]
        {
            new GridPosition(0, 2),
            new GridPosition(1, 2),
            new GridPosition(2, 2),
            new GridPosition(3, 2),
        };
        var map = new GridMap(5, 5, 0.55, verticalWall);
        GridPosition[] detour =
        [
            new(0, 0),
            new(0, 1),
            new(1, 1),
            new(2, 1),
            new(3, 1),
            new(4, 1),
            new(4, 2),
            new(4, 3),
            new(4, 4),
        ];

        IReadOnlyList<GridPosition> simplified =
            PathSmoother.Simplify(
                map,
                detour,
                hardBlocked: null);

        Assert.Equal(detour[0], simplified[0]);
        Assert.Equal(detour[^1], simplified[^1]);
        Assert.All(simplified, cell => Assert.True(map.IsWalkable(cell)));
        Assert.DoesNotContain(simplified, verticalWall.Contains);
    }

    [Fact]
    public void Simplify_DoesNotCutThroughHardBlockedCells()
    {
        var map = new GridMap(5, 5, 0.55);
        var hardBlocked = new HashSet<GridPosition>
        {
            new(0, 2),
            new(0, 3),
        };
        GridPosition[] detour =
        [
            new(0, 0),
            new(0, 1),
            new(1, 1),
            new(2, 1),
            new(2, 2),
            new(3, 2),
            new(4, 2),
            new(4, 3),
            new(4, 4),
        ];

        IReadOnlyList<GridPosition> simplified =
            PathSmoother.Simplify(
                map,
                detour,
                hardBlocked);

        Assert.Equal(detour[0], simplified[0]);
        Assert.Equal(detour[^1], simplified[^1]);
        Assert.DoesNotContain(
            simplified,
            cell => hardBlocked.Contains(cell));
    }

    [Fact]
    public void SimplifyWithoutObjectiveRegression_AcceptsLowerObjectivePath()
    {
        var map = new GridMap(5, 5, 0.55);
        GridPosition[] staircase =
        [
            new(0, 0),
            new(0, 1),
            new(1, 1),
            new(1, 2),
            new(2, 2),
        ];
        var request = new PathPlanningRequest(
            map,
            staircase[0],
            staircase[^1]);

        IReadOnlyList<GridPosition> result =
            PathSmoother.SimplifyWithoutObjectiveRegression(
                request,
                staircase);

        Assert.True(CountTurns(result) < CountTurns(staircase));
        Assert.True(
            PathCostModel.EvaluatePathCost(request, result) <=
            PathCostModel.EvaluatePathCost(request, staircase));
    }

    [Fact]
    public void SimplifyWithoutObjectiveRegression_RejectsShorterTurnPathThroughCongestion()
    {
        var map = new GridMap(5, 5, 0.55);
        GridPosition[] staircase =
        [
            new(0, 0),
            new(1, 0),
            new(1, 1),
            new(2, 1),
            new(2, 2),
        ];
        var request = new PathPlanningRequest(
            map,
            staircase[0],
            staircase[^1],
            CellPenalties: new Dictionary<GridPosition, int>
            {
                [new GridPosition(0, 1)] = 3 * PathCostModel.StepWeight,
            });

        IReadOnlyList<GridPosition> result =
            PathSmoother.SimplifyWithoutObjectiveRegression(
                request,
                staircase);

        Assert.Equal(staircase, result);
    }

    [Fact]
    public void SimplifyWithTrafficSafety_RejectsShortcutThatAddsModerateCongestion()
    {
        var map = new GridMap(5, 5, 0.55);
        GridPosition[] staircase =
        [
            new(0, 0),
            new(1, 0),
            new(1, 1),
            new(2, 1),
            new(2, 2),
        ];
        var request = new PathPlanningRequest(
            map,
            staircase[0],
            staircase[^1],
            CellPenalties: new Dictionary<GridPosition, int>
            {
                [new GridPosition(0, 1)] =
                    PathCostModel.StepWeight / 10,
            });

        IReadOnlyList<GridPosition> objectiveOnly =
            PathSmoother.SimplifyWithoutObjectiveRegression(
                request,
                staircase);
        IReadOnlyList<GridPosition> trafficSafe =
            PathSmoother.SimplifyWithTrafficSafety(
                request,
                staircase);

        Assert.NotEqual(staircase, objectiveOnly);
        Assert.Contains(new GridPosition(0, 1), objectiveOnly);
        Assert.Equal(staircase, trafficSafe);
    }

    [Fact]
    public void Fleet_SmoothsPathPortResultBeforeExecution()
    {
        var map = new GridMap(5, 5, 0.55);
        GridPosition[] staircase =
        [
            new(0, 0),
            new(0, 1),
            new(1, 1),
            new(1, 2),
            new(2, 2),
        ];
        var planner = new FixedPathPlanner(staircase);
        using var fleet = new FleetSimulation(
            map,
            new IntersectionMap(map),
            stepSeconds: 0.05,
            pathPlanner: planner);
        WorldPosition center = map.GetCellCenter(staircase[0]);
        fleet.AddRobot(new AgvRobot(
            "R01",
            new Pose2D(center.XMeters, center.YMeters, 0.0),
            maxSpeedMps: 1.5,
            accelerationMps2: 2.0,
            angularSpeedDegPerSec: 180.0));

        fleet.SetGoal("R01", staircase[^1]);
        fleet.Step();

        AgvSnapshot snapshot = Assert.Single(
            fleet.GetSnapshot().Robots);
        Assert.True(
            CountTurns(snapshot.RemainingPath) <
            CountTurns(staircase));
    }
}
