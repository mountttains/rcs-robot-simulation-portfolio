using RobotSim.Core.Map;
using RobotSim.Core.Algorithms;
using RobotSim.Core.Dispatch;
using RobotSim.Core.Simulation;
using RobotSim.Core.Sites;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Tests;

public sealed class CorridorAdmissionTrafficSchedulerTests
{
    private static readonly GridPosition[] Corridor =
    {
        new(0, 5),
        new(1, 5),
        new(2, 5),
        new(3, 5),
    };

    [Fact]
    public void Scheduler_RejectsOppositeDirectionButLeavesOtherLanesOpen()
    {
        var scheduler = new CorridorAdmissionTrafficScheduler(
            Corridor,
            maxVehiclesInside: 2);
        var request = new TrafficSchedulingRequest(
            tick: 20,
            new[]
            {
                Robot(
                    "R01",
                    new GridPosition(0, 5),
                    needsReservation: false,
                    remainingPath: Corridor),
                Robot(
                    "R02",
                    new GridPosition(4, 5),
                    needsReservation: true,
                    remainingPath: new[]
                    {
                        new GridPosition(4, 5),
                        new GridPosition(3, 5),
                        new GridPosition(2, 5),
                    }),
                Robot(
                    "R03",
                    new GridPosition(5, 1),
                    needsReservation: true,
                    remainingPath: new[]
                    {
                        new GridPosition(5, 1),
                        new GridPosition(5, 2),
                    }),
            });

        TrafficSchedulingPlan plan = scheduler.Schedule(request);
        Dictionary<string, TrafficSchedulingDecision> decisions =
            plan.Decisions.ToDictionary(
                decision => decision.RobotId,
                StringComparer.Ordinal);

        Assert.Equal(
            CorridorAdmissionDirection.Forward,
            scheduler.ActiveDirection);
        Assert.Equal(
            TrafficSchedulingAction.Proceed,
            decisions["R01"].Action);
        Assert.Equal(
            TrafficSchedulingAction.DeferReservation,
            decisions["R02"].Action);
        Assert.Equal(
            TrafficSchedulingAction.Proceed,
            decisions["R03"].Action);
    }

    [Fact]
    public void Scheduler_ReleasesDirectionTokenWhenCorridorBecomesEmpty()
    {
        var scheduler = new CorridorAdmissionTrafficScheduler(
            Corridor,
            maxVehiclesInside: 2);
        scheduler.Schedule(new TrafficSchedulingRequest(
            tick: 1,
            new[]
            {
                Robot(
                    "R01",
                    new GridPosition(0, 5),
                    needsReservation: false,
                    remainingPath: Corridor),
            }));

        TrafficSchedulingPlan reverse = scheduler.Schedule(
            new TrafficSchedulingRequest(
                tick: 20,
                new[]
                {
                    Robot(
                        "R02",
                        new GridPosition(4, 5),
                        needsReservation: true,
                        remainingPath: new[]
                        {
                            new GridPosition(4, 5),
                            new GridPosition(3, 5),
                            new GridPosition(2, 5),
                        }),
                }));

        Assert.Equal(
            CorridorAdmissionDirection.Reverse,
            scheduler.ActiveDirection);
        Assert.Equal(
            TrafficSchedulingAction.Proceed,
            Assert.Single(reverse.Decisions).Action);
    }

    [Fact]
    public void Scheduler_EnforcesInFlightQuotaAcrossSameTickClaims()
    {
        var scheduler = new CorridorAdmissionTrafficScheduler(
            Corridor,
            maxVehiclesInside: 1);
        var request = new TrafficSchedulingRequest(
            tick: 20,
            new[]
            {
                Robot(
                    "R01",
                    new GridPosition(4, 5),
                    needsReservation: true,
                    remainingPath: new[]
                    {
                        new GridPosition(4, 5),
                        new GridPosition(3, 5),
                        new GridPosition(2, 5),
                    }),
                Robot(
                    "R02",
                    new GridPosition(4, 6),
                    needsReservation: true,
                    remainingPath: new[]
                    {
                        new GridPosition(4, 6),
                        new GridPosition(3, 5),
                        new GridPosition(2, 5),
                    }),
            });

        TrafficSchedulingPlan plan = scheduler.Schedule(request);

        Assert.Equal(
            TrafficSchedulingAction.Proceed,
            plan.Decisions[0].Action);
        Assert.Equal(
            TrafficSchedulingAction.DeferReservation,
            plan.Decisions[1].Action);
    }

    [Fact]
    public void ThirtyRobotScenario_WithAdmissionAndBackpressure_MaintainsSafety()
    {
        GridPosition[] leftLane = Enumerable.Range(2, 27)
            .Select(row => new GridPosition(row, 3))
            .ToArray();
        var scheduler = new CorridorAdmissionTrafficScheduler(
            leftLane,
            maxVehiclesInside: 4);
        using SortingScenario scenario =
            ScenarioCompositionRoot.CreateSortingScenario(
                ShowcaseVenue.Default,
                30,
                SortingScenario.DefaultAccelerationMps2,
                SortingScenario.DefaultAngularSpeedDegPerSec,
                AlgorithmProfile.SortingApplicationDefault,
                initialPlacementOptions:
                    InitialRobotPlacementOptions.StratifiedByWorkArea,
                trafficScheduler: scheduler,
                maxOpenTasks: 30);
        var supervisor = new InvariantSupervisor();

        for (int tick = 0; tick < 300; tick++)
        {
            scenario.Step();
            SortingRuntimeSnapshot snapshot =
                scenario.CaptureRuntimeSnapshot(tick);
            Assert.True(
                scenario.Dispatcher.Tasks.Count(task => !task.IsTerminal)
                <= 30);
            IReadOnlyList<InvariantViolation> violations =
                supervisor.Check(snapshot.Fleet);
            Assert.True(
                violations.Count == 0,
                $"tick={snapshot.Fleet.TickCount} " +
                string.Join(
                    " | ",
                    violations.Select(violation =>
                        $"{violation.Code}: {violation.Message}")));
        }
    }

    private static TrafficSchedulingRobotContext Robot(
        string robotId,
        GridPosition current,
        bool needsReservation,
        IReadOnlyList<GridPosition> remainingPath) =>
        new(
            robotId,
            current,
            isTrafficDecisionCandidate: true,
            hasActivePath: !needsReservation,
            needsReservationRequest: needsReservation,
            requestedSegment: needsReservation
                ? remainingPath
                : null,
            heldCells: new[] { current },
            schedulingWaitSinceTick: 0,
            taskPriority: 0,
            remainingPathCellCount: remainingPath.Count - 1,
            hasPreparedPath: false,
            remainingPathCells: remainingPath,
            routeCandidates: null,
            estimatedTicksPerCell: 1);
}
