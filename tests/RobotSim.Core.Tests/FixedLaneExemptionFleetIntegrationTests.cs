using RobotSim.Core.Map;
using RobotSim.Core.Pathfinding;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Tests;

public sealed class FixedLaneExemptionFleetIntegrationTests
{
    [Fact]
    public void Fleet_PlansInstallsTraversesAndReleasesExemptionRoute()
    {
        (GridMap map, MapTrafficLayout layout) =
            CreateScenario();
        var scheduler = new FixedLaneTrafficScheduler(
            new AcyclicTrafficScheduler(),
            layout,
            reverseDirectionPenalty: 1,
            exemptionOptions:
                FixedLaneExemptionOptions.Candidate);
        var planner = new RecordingPlanner();
        using var fleet = new FleetSimulation(
            map,
            new IntersectionMap(map),
            pathPlanner: planner,
            robotTaskPresence: _ => true,
            trafficScheduler: scheduler);
        var start = new GridPosition(5, 0);
        WorldPosition startCenter = map.GetCellCenter(start);
        fleet.AddRobot(new AgvRobot(
            "R01",
            new Pose2D(
                startCenter.XMeters,
                startCenter.YMeters,
                ThetaRadians: 0.0),
            3.0,
            6.0,
            360.0));
        var goal = new GridPosition(0, 1);
        fleet.SetGoal("R01", goal);
        var visited = new HashSet<GridPosition>();
        GridPosition previousCell = start;
        bool reverseMoveObserved = false;

        for (int tick = 0; tick < 5000; tick++)
        {
            fleet.Step();
            FleetSnapshot snapshot = fleet.GetSnapshot();
            GridPosition currentCell =
                snapshot.Robots.Single().Cell;
            visited.Add(currentCell);
            if (currentCell != previousCell)
            {
                if (layout.TryGetLaneForTransition(
                        previousCell,
                        currentCell,
                        out FixedTrafficLane? lane)
                    && lane is not null
                    && !layout.IsTransitionAllowed(
                        previousCell,
                        currentCell))
                {
                    reverseMoveObserved = true;
                }
                previousCell = currentCell;
            }
            if (snapshot.Robots.Single().State
                == DispatchState.Arrived)
            {
                break;
            }
        }

        FleetSnapshot final = fleet.GetSnapshot();
        Assert.Equal(DispatchState.Arrived, final.Robots.Single().State);
        Assert.Equal(goal, final.Robots.Single().Cell);
        PathResult? macroRoute = planner.Results.FirstOrDefault(
            result => result.Success
                && result.Cells
                    .Zip(result.Cells.Skip(1))
                    .Any(pair =>
                        layout.TryGetLaneForTransition(
                            pair.First,
                            pair.Second,
                            out FixedTrafficLane? lane)
                        && lane is not null
                        && !layout.IsTransitionAllowed(
                            pair.First,
                            pair.Second)));
        Assert.NotNull(macroRoute);
        Assert.Equal(
            FixedLaneExemptionGrantStatus.Granted,
            scheduler.ExemptionGate!.EvaluatePlannedRouteEligibility(
                "R01",
                macroRoute.Cells));
        Assert.True(
            reverseMoveObserved,
            "实际行驶未使用规划出的固定车道逆向移动。");
        Assert.Equal(1, scheduler.ExemptionPlannedCount);
        Assert.Equal(
            1,
            scheduler.ExemptionActivationAttemptCount);
        Assert.Equal(1, scheduler.ExemptionGate!.GrantedCount);
        Assert.Equal(0, scheduler.ExemptionGate.DeniedGrantCount);
        Assert.Equal(1, scheduler.ExemptionGate.ReleasedGrantCount);
        Assert.Equal(0, scheduler.ExemptionGate.ActiveGrantCount);
        FleetRuntimeMetrics runtime = fleet.GetRuntimeMetrics();
        Assert.Equal(1, runtime.FixedLaneExemptionPlannedCount);
        Assert.Equal(
            1,
            runtime.FixedLaneExemptionActivationAttemptCount);
        Assert.Equal(1, runtime.FixedLaneExemptionGrantedCount);
        Assert.Equal(1, runtime.FixedLaneExemptionReleasedGrantCount);
        Assert.True(
            runtime.FixedLaneExemptionMacroPlanningCount > 0);
        Assert.True(
            runtime.FixedLaneExemptionCandidateAcceptedCount > 0);
        Assert.Contains(
            planner.Requests,
            request => request.MacroTransitions is { Count: > 0 });
        Assert.True(
            reverseMoveObserved,
            "批准路线后未观察到固定车道逆向移动。");
    }

    [Fact]
    public void OccupiedExemptionAtEntry_ReplansHardRouteWithoutGrant()
    {
        (GridMap map, MapTrafficLayout layout) =
            CreateScenario();
        var scheduler = new FixedLaneTrafficScheduler(
            new AcyclicTrafficScheduler(),
            layout,
            reverseDirectionPenalty: 1,
            exemptionOptions:
                FixedLaneExemptionOptions.Candidate);
        using var fleet = new FleetSimulation(
            map,
            new IntersectionMap(map),
            robotTaskPresence: _ => true,
            trafficScheduler: scheduler);
        AddRobot(fleet, map, "R01", new GridPosition(5, 0));
        AddRobot(fleet, map, "R02", new GridPosition(2, 2));
        var goal = new GridPosition(0, 1);
        fleet.SetGoal("R01", goal);

        for (int tick = 0; tick < 5000; tick++)
        {
            fleet.Step();
            if (fleet.GetSnapshot().Robots.Single(robot =>
                    robot.RobotId == "R01").State
                == DispatchState.Arrived)
            {
                break;
            }
        }

        FleetSnapshot final = fleet.GetSnapshot();
        Assert.Equal(
            DispatchState.Arrived,
            final.Robots.Single(robot =>
                robot.RobotId == "R01").State);
        Assert.Equal(
            goal,
            final.Robots.Single(robot =>
                robot.RobotId == "R01").Cell);
        Assert.Equal(1, scheduler.ExemptionPlannedCount);
        Assert.True(scheduler.ExemptionActivationAttemptCount >= 1);
        Assert.True(scheduler.ExemptionGate!.DeniedGrantCount >= 1);
        Assert.Equal(0, scheduler.ExemptionGate.GrantedCount);
        Assert.Equal(0, scheduler.ExemptionGate.ReleasedGrantCount);
        Assert.Equal(0, scheduler.ExemptionGate.ActiveGrantCount);
    }

    private static void AddRobot(
        FleetSimulation fleet,
        GridMap map,
        string robotId,
        GridPosition cell)
    {
        WorldPosition center = map.GetCellCenter(cell);
        fleet.AddRobot(new AgvRobot(
            robotId,
            new Pose2D(
                center.XMeters,
                center.YMeters,
                ThetaRadians: 0.0),
            3.0,
            6.0,
            360.0));
    }

    private static (
        GridMap Map,
        MapTrafficLayout Layout) CreateScenario()
    {
        var obstacles = new List<GridPosition>
        {
            new(2, 1),
            new(3, 0),
            new(2, 3),
        };
        for (int row = 1; row <= 19; row++)
        {
            obstacles.Add(new GridPosition(row, 4));
        }
        var map = new GridMap(23, 7, 1.0, obstacles);
        return (
            map,
            new MapTrafficLayout(
                map,
                new[]
                {
                    new FixedTrafficLane(
                        "main",
                        FixedTrafficLaneAxis.Column,
                        coordinate: 2,
                        minimum: 1,
                        maximum: 8,
                        direction: 1),
                },
                Array.Empty<TrafficCrossingResource>()));
    }

    private sealed class RecordingPlanner : IPathPlanner
    {
        private readonly AStarPathPlanner _inner = new();

        public string AlgorithmId => _inner.AlgorithmId;

        public List<PathPlanningRequest> Requests { get; } = new();

        public List<PathResult> Results { get; } = new();

        public PathResult Plan(PathPlanningRequest request)
        {
            Requests.Add(request);
            PathResult result = _inner.Plan(request);
            Results.Add(result);
            return result;
        }
    }
}
