using RobotSim.Core.Algorithms;
using RobotSim.Core.Dispatch;
using RobotSim.Core.Map;
using RobotSim.Core.Simulation;
using RobotSim.Core.Sites;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Tests;

public sealed class JointRouteSelectionTrafficSchedulerTests
{
    [Fact]
    public void Scheduler_SelectsAlternativeThatAvoidsSameStepConflict()
    {
        var scheduler = new JointRouteSelectionTrafficScheduler(
            horizonCells: 8);
        var request = Request(
            ActiveRobot(
                "R01",
                new GridPosition(0, 0),
                new[]
                {
                    new GridPosition(0, 0),
                    new GridPosition(0, 1),
                    new GridPosition(0, 2),
                    new GridPosition(0, 3),
                }),
            CandidateRobot(
                "R02",
                new GridPosition(1, 1),
                new[]
                {
                    new TrafficRouteCandidate(
                        "plain",
                        "test",
                        new[]
                        {
                            new GridPosition(1, 1),
                            new GridPosition(0, 1),
                            new GridPosition(0, 2),
                            new GridPosition(0, 3),
                        },
                        turnCount: 2,
                        estimatedTravelSeconds: 4.0),
                    new TrafficRouteCandidate(
                        "alternate",
                        "test",
                        new[]
                        {
                            new GridPosition(1, 1),
                            new GridPosition(1, 2),
                            new GridPosition(1, 3),
                            new GridPosition(1, 4),
                            new GridPosition(0, 4),
                        },
                        turnCount: 2,
                        estimatedTravelSeconds: 5.0),
                }));

        TrafficSchedulingPlan plan = scheduler.Schedule(request);
        TrafficSchedulingDecision decision = plan.Decisions.Single(item =>
            item.RobotId == "R02");

        Assert.Equal(TrafficSchedulingAction.Proceed, decision.Action);
        Assert.Equal(1, decision.SelectedRouteIndex);
    }

    [Fact]
    public void Scheduler_DefersRouteWhenSafetyGateRejectsEveryCombination()
    {
        var scheduler = new JointRouteSelectionTrafficScheduler();
        var request = Request(
            ActiveRobot(
                "R01",
                new GridPosition(0, 0),
                new[]
                {
                    new GridPosition(0, 0),
                    new GridPosition(0, 1),
                    new GridPosition(0, 2),
                }),
            CandidateRobot(
                "R02",
                new GridPosition(1, 1),
                new[]
                {
                    new TrafficRouteCandidate(
                        "plain",
                        "test",
                        new[]
                        {
                            new GridPosition(1, 1),
                            new GridPosition(0, 1),
                            new GridPosition(0, 2),
                        },
                        turnCount: 1,
                        estimatedTravelSeconds: 2.0),
                }));

        TrafficSchedulingPlan plan = scheduler.Schedule(request);
        TrafficSchedulingDecision decision = plan.Decisions.Single(item =>
            item.RobotId == "R02");

        Assert.Equal(
            TrafficSchedulingAction.DeferReservation,
            decision.Action);
    }

    [Fact]
    public void Scheduler_DefersNewRouteWhenCurrentWaitGraphHasCycle()
    {
        var scheduler = new JointRouteSelectionTrafficScheduler();
        var request = Request(
            ActiveRobot(
                "R01",
                new GridPosition(0, 0),
                new[] { new GridPosition(0, 0) },
                waitFor: "R02"),
            ActiveRobot(
                "R02",
                new GridPosition(2, 0),
                new[] { new GridPosition(2, 0) },
                waitFor: "R01"),
            CandidateRobot(
                "R03",
                new GridPosition(4, 0),
                new[]
                {
                    new TrafficRouteCandidate(
                        "plain",
                        "test",
                        new[]
                        {
                            new GridPosition(4, 0),
                            new GridPosition(4, 1),
                        },
                        turnCount: 0,
                        estimatedTravelSeconds: 1.0),
                }));

        TrafficSchedulingDecision decision = scheduler
            .Schedule(request)
            .Decisions
            .Single(item => item.RobotId == "R03");

        Assert.Equal(
            TrafficSchedulingAction.DeferReservation,
            decision.Action);
    }

    [Fact]
    public void TrafficRequest_PreservesPlanningVersions()
    {
        TrafficSchedulingRequest request = Request(
            ActiveRobot(
                "R01",
                new GridPosition(0, 0),
                new[] { new GridPosition(0, 0) }));

        Assert.Equal("map-v7", request.MapFingerprint);
        Assert.Equal(11, request.TrafficRevision);
    }

    [Fact]
    public void AlgorithmFactory_RegistersJointRouteSelectionAsCandidate()
    {
        ITrafficScheduler scheduler =
            TrafficSchedulerAlgorithmFactory.Default.Create(
                TrafficSchedulerAlgorithmFactory
                    .JointRouteSelectionPolicyId);

        Assert.IsType<JointRouteSelectionTrafficScheduler>(scheduler);
    }

    [Fact]
    public void ThirtyRobotScenario_JointRouteSelectionMaintainsSafetyAndProgress()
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
                    new JointRouteSelectionTrafficScheduler(),
                maxOpenTasks: 30);
        var supervisor = new InvariantSupervisor();

        for (int tick = 0; tick < 300; tick++)
        {
            scenario.Step();
            FleetSnapshot snapshot = scenario.Fleet.GetSnapshot();
            IReadOnlyList<InvariantViolation> violations =
                supervisor.Check(snapshot);
            Assert.True(
                violations.Count == 0,
                $"tick={snapshot.TickCount} " +
                string.Join(
                    " | ",
                    violations.Select(violation =>
                        $"{violation.Code}: {violation.Message}")));
        }

        Assert.True(
            scenario.RuntimeMetrics.TotalDrivingDistanceMeters > 0.0,
            "联合路线选择候选在 30 车烟测中没有产生任何实际位移。");
    }

    private static TrafficSchedulingRobotContext ActiveRobot(
        string robotId,
        GridPosition current,
        IReadOnlyList<GridPosition> remainingPath,
        string? waitFor = null) =>
        new(
            robotId,
            current,
            isTrafficDecisionCandidate: true,
            hasActivePath: true,
            needsReservationRequest: false,
            requestedSegment: null,
            heldCells: new[] { current },
            schedulingWaitSinceTick: -1,
            taskPriority: 0,
            remainingPathCellCount: remainingPath.Count - 1,
            remainingPathCells: remainingPath,
            estimatedTicksPerCell: 2,
            waitForRobotId: waitFor);

    private static TrafficSchedulingRobotContext CandidateRobot(
        string robotId,
        GridPosition current,
        IReadOnlyList<TrafficRouteCandidate> candidates) =>
        new(
            robotId,
            current,
            isTrafficDecisionCandidate: true,
            hasActivePath: false,
            needsReservationRequest: false,
            requestedSegment: null,
            heldCells: new[] { current },
            schedulingWaitSinceTick: 0,
            taskPriority: 0,
            remainingPathCellCount: candidates[0].Cells.Count - 1,
            routeCandidates: candidates,
            estimatedTicksPerCell: 2);

    private static TrafficSchedulingRequest Request(
        params TrafficSchedulingRobotContext[] robots) =>
        new(
            tick: 50,
            robots,
            mapFingerprint: "map-v7",
            trafficRevision: 11);
}
