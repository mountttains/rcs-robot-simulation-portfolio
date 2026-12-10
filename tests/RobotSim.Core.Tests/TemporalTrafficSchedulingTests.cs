using RobotSim.Core.Map;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Tests;

public sealed class TemporalTrafficSchedulingTests
{
    [Fact]
    public void DefaultScheduler_UsesDocumentedTwoCellHorizon()
    {
        var scheduler = new TemporalWindowTrafficScheduler();

        Assert.Equal(2, scheduler.HorizonCells);
    }

    [Fact]
    public void MovingRobotClaimsItsNextCellBeforeNewReservation()
    {
        var moving = CreateRobot(
            "R01",
            current: new GridPosition(0, 0),
            path: [new GridPosition(0, 0), new GridPosition(0, 1)],
            needsReservation: false,
            waitsSinceTick: 0);
        var requesting = CreateRobot(
            "R02",
            current: new GridPosition(0, 2),
            path:
            [
                new GridPosition(0, 2),
                new GridPosition(0, 1),
                new GridPosition(0, 0),
            ],
            needsReservation: true,
            waitsSinceTick: 100);
        var scheduler = new TemporalWindowTrafficScheduler();

        TrafficSchedulingPlan plan = scheduler.Schedule(
            new TrafficSchedulingRequest(
                100,
                [moving, requesting]));

        Assert.Equal(
            TrafficSchedulingAction.Proceed,
            plan.Decisions.Single(d => d.RobotId == "R01").Action);
        Assert.Equal(
            TrafficSchedulingAction.DeferReservation,
            plan.Decisions.Single(d => d.RobotId == "R02").Action);
    }

    [Fact]
    public void OverlappingClaims_UseWaitAgeThenRobotIdDeterministically()
    {
        var older = CreateRobot(
            "R02",
            current: new GridPosition(0, 0),
            path:
            [
                new GridPosition(0, 0),
                new GridPosition(0, 1),
            ],
            needsReservation: true,
            waitsSinceTick: 90);
        var newer = CreateRobot(
            "R01",
            current: new GridPosition(0, 2),
            path:
            [
                new GridPosition(0, 2),
                new GridPosition(0, 1),
            ],
            needsReservation: true,
            waitsSinceTick: 95);
        var scheduler = new TemporalWindowTrafficScheduler();

        TrafficSchedulingPlan plan = scheduler.Schedule(
            new TrafficSchedulingRequest(100, [older, newer]));

        Assert.Equal(
            TrafficSchedulingAction.Proceed,
            plan.Decisions.Single(d => d.RobotId == "R02").Action);
        Assert.Equal(
            TrafficSchedulingAction.DeferReservation,
            plan.Decisions.Single(d => d.RobotId == "R01").Action);
    }

    [Fact]
    public void NonOverlappingClaims_Proceed()
    {
        var left = CreateRobot(
            "R01",
            current: new GridPosition(0, 0),
            path:
            [
                new GridPosition(0, 0),
                new GridPosition(0, 1),
            ],
            needsReservation: true,
            waitsSinceTick: 0);
        var right = CreateRobot(
            "R02",
            current: new GridPosition(1, 0),
            path:
            [
                new GridPosition(1, 0),
                new GridPosition(1, 1),
            ],
            needsReservation: true,
            waitsSinceTick: 0);
        var scheduler = new TemporalWindowTrafficScheduler();

        TrafficSchedulingPlan plan = scheduler.Schedule(
            new TrafficSchedulingRequest(100, [left, right]));

        Assert.All(
            plan.Decisions,
            decision => Assert.Equal(
                TrafficSchedulingAction.Proceed,
                decision.Action));
    }

    private static TrafficSchedulingRobotContext CreateRobot(
        string robotId,
        GridPosition current,
        IReadOnlyList<GridPosition> path,
        bool needsReservation,
        long waitsSinceTick) =>
        new(
            robotId,
            current,
            isTrafficDecisionCandidate: true,
            hasActivePath: !needsReservation,
            needsReservationRequest: needsReservation,
            requestedSegment: needsReservation ? path : null,
            heldCells: [current],
            schedulingWaitSinceTick: waitsSinceTick,
            taskPriority: 0,
            remainingPathCellCount: Math.Max(0, path.Count - 1),
            remainingPathCells: needsReservation ? null : path,
            estimatedTicksPerCell: 4);
}
