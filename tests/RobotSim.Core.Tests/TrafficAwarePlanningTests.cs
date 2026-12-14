using RobotSim.Core.Map;
using RobotSim.Core.Pathfinding;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Tests;

/// <summary>
/// 首次路径规划对动态交通上下文的接入判据。
/// </summary>
/// <remarks>
/// 这些用例只覆盖“首次规划是否看到其他车辆”，不把交通感知规划当成已经验证更优的算法。
/// 性能与死锁改善仍须通过多机对比实验判断。
/// </remarks>
public sealed class TrafficAwarePlanningTests
{
    private const double StepSeconds = 0.05;

    private sealed class RecordingPlanner : IPathPlanner
    {
        public string AlgorithmId => nameof(PathfindingAlgorithm.AStar);

        public List<PathPlanningRequest> Requests { get; } = new();

        public PathResult Plan(PathPlanningRequest request)
        {
            Requests.Add(request);
            return Pathfinder.FindPath(request, PathfindingAlgorithm.AStar);
        }
    }

    private static FleetSimulation CreateFleet(
        GridMap map,
        FleetTuningOptions tuning,
        RecordingPlanner planner,
        params (string Id, GridPosition Start)[] robots)
    {
        var fleet = new FleetSimulation(
            map,
            new IntersectionMap(map),
            StepSeconds,
            tuning,
            planner);

        foreach ((string id, GridPosition start) in robots)
        {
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

    private static GridMap CreateSingleCellCorridor()
    {
        var open = new HashSet<GridPosition>
        {
            new(2, 1),
            new(2, 2),
            new(2, 3),
            new(2, 4),
            new(2, 5),
        };

        var blocked = new List<GridPosition>();
        for (int row = 0; row < 5; row++)
        {
            for (int column = 0; column < 7; column++)
            {
                var cell = new GridPosition(row, column);
                if (!open.Contains(cell))
                {
                    blocked.Add(cell);
                }
            }
        }

        return new GridMap(5, 7, 0.55, blocked);
    }

    [Fact]
    public void EfficiencyFirst_EnablesTrafficAwarePlanning()
    {
        Assert.True(FleetTuningOptions.EfficiencyFirst.TrafficAwarePlanning);
        Assert.True(FleetTuningOptions.EfficiencyFirst.PlannedRouteCellPenalty > 0);
    }

    [Fact]
    public void DefaultTuning_DoesNotChangePlannerRequest()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        var planner = new RecordingPlanner();
        FleetSimulation fleet = CreateFleet(
            map,
            FleetTuningOptions.Default,
            planner,
            ("R01", new GridPosition(5, 2)),
            ("R02", new GridPosition(5, 6)));

        fleet.SetGoal("R01", new GridPosition(5, 9));
        fleet.Step();

        PathPlanningRequest request = Assert.Single(planner.Requests);
        Assert.Null(request.BlockedCells);
        Assert.Null(request.CellPenalties);
        Assert.Equal(0, fleet.GetRuntimeMetrics().TrafficAwarePlanningCount);
    }

    [Fact]
    public void TrafficAwarePlanning_AvoidsCurrentReservedCells()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        var planner = new RecordingPlanner();
        var tuning = FleetTuningOptions.Default with { TrafficAwarePlanning = true };
        FleetSimulation fleet = CreateFleet(
            map,
            tuning,
            planner,
            ("R01", new GridPosition(5, 2)),
            ("R02", new GridPosition(5, 5)));

        fleet.SetGoal("R01", new GridPosition(5, 8));
        fleet.Step();

        PathPlanningRequest request = Assert.Single(planner.Requests);
        Assert.NotNull(request.BlockedCells);
        Assert.Contains(new GridPosition(5, 5), request.BlockedCells);
        Assert.NotNull(request.CellPenalties);
        Assert.Contains(new GridPosition(5, 5), request.CellPenalties.Keys);

        AgvSnapshot r01 = fleet.GetSnapshot().Robots.Single(r => r.RobotId == "R01");
        Assert.DoesNotContain(new GridPosition(5, 5), r01.RemainingPath);
        Assert.Equal(1, fleet.GetRuntimeMetrics().TrafficAwarePlanningCount);
    }

    [Fact]
    public void TrafficAwarePlanning_PenalizesPeerRemainingRoute()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        var planner = new RecordingPlanner();
        var tuning = FleetTuningOptions.Default with { TrafficAwarePlanning = true };
        FleetSimulation fleet = CreateFleet(
            map,
            tuning,
            planner,
            ("R01", new GridPosition(5, 2)),
            ("R02", new GridPosition(5, 8)));

        fleet.SetGoal("R02", new GridPosition(5, 12));
        fleet.Step();

        fleet.SetGoal("R01", new GridPosition(5, 4));
        fleet.Step();

        Assert.True(planner.Requests.Count >= 2);
        PathPlanningRequest requestForR01 = planner.Requests[^1];
        AgvSnapshot r02 = fleet.GetSnapshot().Robots.Single(r => r.RobotId == "R02");

        Assert.NotNull(requestForR01.CellPenalties);
        Assert.Contains(
            r02.RemainingPath,
            cell => requestForR01.CellPenalties.ContainsKey(cell));
    }

    [Fact]
    public void TrafficAwarePlanning_HonorsConfiguredPeerRouteHorizon()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        var planner = new RecordingPlanner();
        var tuning = FleetTuningOptions.Default with
        {
            TrafficAwarePlanning = true,
            PlannedRoutePenaltyHorizonCells = 2,
            SegmentReservationCells = 1,
        };
        FleetSimulation fleet = CreateFleet(
            map,
            tuning,
            planner,
            ("R01", new GridPosition(10, 2)),
            ("R02", new GridPosition(5, 2)));

        fleet.SetGoal("R02", new GridPosition(5, 12));
        fleet.Step();
        fleet.SetGoal("R01", new GridPosition(10, 4));
        fleet.Step();

        AgvSnapshot r02 = fleet.GetSnapshot().Robots
            .Single(robot => robot.RobotId == "R02");
        Assert.True(r02.RemainingPath.Count > 6);
        PathPlanningRequest requestForR01 = planner.Requests[^1];

        Assert.NotNull(requestForR01.CellPenalties);
        Assert.Contains(
            r02.RemainingPath[1],
            requestForR01.CellPenalties.Keys);
        Assert.DoesNotContain(
            r02.RemainingPath[5],
            requestForR01.CellPenalties.Keys);
    }

    [Fact]
    public void TrafficAwarePlanning_FallsBackWhenHardBlockersSealOnlyRoute()
    {
        GridMap map = CreateSingleCellCorridor();
        var planner = new RecordingPlanner();
        var tuning = FleetTuningOptions.Default with { TrafficAwarePlanning = true };
        FleetSimulation fleet = CreateFleet(
            map,
            tuning,
            planner,
            ("R01", new GridPosition(2, 1)),
            ("R02", new GridPosition(2, 3)));

        fleet.SetGoal("R01", new GridPosition(2, 5));
        fleet.Step();

        Assert.Equal(2, planner.Requests.Count);
        IReadOnlySet<GridPosition>? hardBlocked = planner.Requests[0].BlockedCells;
        Assert.NotNull(hardBlocked);
        Assert.Contains(new GridPosition(2, 3), hardBlocked);
        Assert.Null(planner.Requests[1].BlockedCells);
        IReadOnlyDictionary<GridPosition, int>? fallbackPenalties = planner.Requests[1].CellPenalties;
        Assert.NotNull(fallbackPenalties);
        Assert.Contains(new GridPosition(2, 3), fallbackPenalties.Keys);

        FleetRuntimeMetrics metrics = fleet.GetRuntimeMetrics();
        Assert.Equal(1, metrics.TrafficAwarePlanningCount);
        Assert.Equal(1, metrics.TrafficAwarePlanningFallbackCount);

        AgvSnapshot r01 = fleet.GetSnapshot().Robots.Single(r => r.RobotId == "R01");
        Assert.Contains(new GridPosition(2, 3), r01.RemainingPath);
    }
}
