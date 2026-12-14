using RobotSim.Core.Algorithms;
using RobotSim.Core.Map;
using RobotSim.Core.Simulation;
using RobotSim.Core.Sites;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Tests;

public sealed class DisjointBatchTrafficSchedulerTests
{
    [Fact]
    public void DisjointRoutes_AreAdmittedAsOneBatch()
    {
        var scheduler = new DisjointBatchTrafficScheduler();
        TrafficSchedulingPlan plan = scheduler.Schedule(
            Request(
                Candidate(
                    "R01",
                    new[] { new GridPosition(0, 0), new GridPosition(0, 1) }),
                Candidate(
                    "R02",
                    new[] { new GridPosition(1, 0), new GridPosition(1, 1) })));

        Assert.All(
            plan.Decisions,
            decision => Assert.Equal(
                TrafficSchedulingAction.Proceed,
                decision.Action));
        Assert.Equal(
            new[] { "R01", "R02" },
            scheduler.ActiveBatch.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void RouteCrossingParkedVehicle_IsDeferred()
    {
        var scheduler = new DisjointBatchTrafficScheduler();
        TrafficSchedulingPlan plan = scheduler.Schedule(
            Request(
                Candidate(
                    "R01",
                    new[] { new GridPosition(0, 0), new GridPosition(0, 1) }),
                Stationary("R02", 0, 1)));
        Dictionary<string, TrafficSchedulingDecision> decisions =
            plan.Decisions.ToDictionary(
                decision => decision.RobotId,
                StringComparer.Ordinal);

        Assert.Equal(
            TrafficSchedulingAction.DeferReservation,
            decisions["R01"].Action);
        Assert.Empty(scheduler.ActiveBatch);
    }

    [Fact]
    public void ThirtyRobotScenario_MaintainsSafetyWithBatchPlanning()
    {
        using SortingScenario scenario =
            ScenarioCompositionRoot.CreateSortingScenario(
                ShowcaseVenue.Default,
                30,
                SortingScenario.DefaultAccelerationMps2,
                SortingScenario.DefaultAngularSpeedDegPerSec,
                AlgorithmProfile.SortingApplicationDefault,
                initialPlacementOptions:
                    InitialRobotPlacementOptions.StratifiedByWorkArea,
                trafficScheduler:
                    new DisjointBatchTrafficScheduler(),
                maxOpenTasks: 20);
        var supervisor = new InvariantSupervisor();

        for (int tick = 0; tick < 200; tick++)
        {
            scenario.Step();
            Assert.Empty(supervisor.Check(
                scenario.Fleet.GetSnapshot()));
        }

        Assert.True(
            scenario.RuntimeMetrics.TotalDrivingDistanceMeters > 0.0,
            "30 车批次策略烟测应产生真实位移。");
    }

    private static TrafficSchedulingRequest Request(
        params TrafficSchedulingRobotContext[] robots) =>
        new(10, robots, "map", 1);

    private static TrafficSchedulingRobotContext Candidate(
        string id,
        IReadOnlyList<GridPosition> path) =>
        new(
            id,
            path[0],
            true,
            false,
            false,
            null,
            new[] { path[0] },
            0,
            0,
            path.Count - 1,
            routeCandidates: new[]
            {
                new TrafficRouteCandidate(
                    "plain",
                    "test",
                    path,
                    turnCount: 0,
                    estimatedTravelSeconds: path.Count - 1),
            },
            estimatedTicksPerCell: 1);

    private static TrafficSchedulingRobotContext Stationary(
        string id,
        int row,
        int column) =>
        new(
            id,
            new GridPosition(row, column),
            true,
            false,
            false,
            null,
            new[] { new GridPosition(row, column) },
            0,
            0,
            remainingPathCellCount: 0,
            estimatedTicksPerCell: 1);
}
