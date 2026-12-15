using RobotSim.Core.Map;
using RobotSim.Core.Pathfinding;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Tests;

public sealed class FixedLaneTrafficSchedulerTests
{
    [Fact]
    public void Layout_IsValidatedAndSnapshotsCallerInput()
    {
        var map = new GridMap(5, 5, 1.0);
        var lanes = new List<FixedTrafficLane>
        {
            new(
                "north-2",
                FixedTrafficLaneAxis.Column,
                coordinate: 2,
                minimum: 0,
                maximum: 4,
                direction: 1),
        };
        var crossings = new List<TrafficCrossingResource>
        {
            new(
                "crossing-1",
                new[]
                {
                    new GridPosition(2, 2),
                },
                capacity: 1),
        };

        var layout = new MapTrafficLayout(
            map,
            lanes,
            crossings);
        lanes.Clear();
        crossings.Clear();

        Assert.Single(layout.Lanes);
        Assert.Single(layout.Crossings);
        Assert.Throws<ArgumentException>(() =>
            new MapTrafficLayout(
                new GridMap(
                    5,
                    5,
                    1.0,
                    new[] { new GridPosition(2, 2) }),
                new[]
                {
                    new FixedTrafficLane(
                        "blocked-lane",
                        FixedTrafficLaneAxis.Column,
                        2,
                        0,
                        4,
                        1),
                },
                Array.Empty<TrafficCrossingResource>()));
        Assert.Throws<ArgumentException>(() =>
            new MapTrafficLayout(
                map,
                layout.Lanes,
                new[]
                {
                    new TrafficCrossingResource(
                        "a",
                        new[] { new GridPosition(1, 1) },
                        1),
                    new TrafficCrossingResource(
                        "b",
                        new[] { new GridPosition(1, 1) },
                        1),
                }));
    }

    [Fact]
    public void LayoutFingerprint_BindsStaticLayoutAndChangesWithSemantics()
    {
        MapTrafficLayout first = CreateLayout(capacity: 1);
        MapTrafficLayout same = new(
            first.Map,
            first.Lanes.Reverse(),
            first.Crossings.Reverse());
        MapTrafficLayout capacityChanged =
            CreateLayout(capacity: 2);

        Assert.Equal(
            GridMapFingerprint.Compute(first.Map),
            first.MapFingerprint);
        Assert.Equal("SHA-256", MapTrafficLayout.FingerprintAlgorithm);
        Assert.Equal(
            first.LayoutFingerprint,
            same.LayoutFingerprint);
        Assert.NotEqual(
            first.LayoutFingerprint,
            capacityChanged.LayoutFingerprint);
    }

    [Fact]
    public void Schedule_RequiresMatchingLayoutIdentity()
    {
        MapTrafficLayout layout = CreateLayout();
        var scheduler = CreateScheduler(layout);

        InvalidOperationException exception =
            Assert.Throws<InvalidOperationException>(() =>
                scheduler.Schedule(
                    new TrafficSchedulingRequest(
                        tick: 0,
                        Array.Empty<
                            TrafficSchedulingRobotContext>())));

        Assert.Contains(
            "布局身份",
            exception.Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public void RouteSelection_RejectsFixedLaneReverseMovement()
    {
        MapTrafficLayout layout = CreateLayout();
        var scheduler = CreateScheduler(layout);
        TrafficSchedulingPlan plan = scheduler.Schedule(
            new TrafficSchedulingRequest(
                tick: 10,
                new[]
                {
                    RouteRobot(
                        "R01",
                        new GridPosition(1, 2),
                        new GridPosition(1, 2),
                        new GridPosition(0, 2)),
                },
                mapFingerprint: layout.MapFingerprint,
                trafficLayoutFingerprint:
                    layout.LayoutFingerprint));

        TrafficSchedulingDecision decision =
            Assert.Single(plan.Decisions);
        Assert.Equal(
            TrafficSchedulingAction.DeferReservation,
            decision.Action);
        Assert.Equal(
            "fixed-lane-route-unavailable",
            decision.Reason);
        Assert.Equal(1, scheduler.ReverseDeferralCount);
    }

    [Fact]
    public void RouteSelection_PreservesInnerDecision()
    {
        MapTrafficLayout layout = CreateLayout();
        var scheduler = CreateScheduler(layout);
        TrafficSchedulingPlan plan = scheduler.Schedule(
            new TrafficSchedulingRequest(
                tick: 10,
                new[]
                {
                    RouteRobot(
                        "R01",
                        new GridPosition(1, 2),
                        new GridPosition(1, 2),
                        new GridPosition(2, 2)),
                },
                mapFingerprint: layout.MapFingerprint,
                trafficLayoutFingerprint:
                    layout.LayoutFingerprint));

        TrafficSchedulingDecision decision =
            Assert.Single(plan.Decisions);
        Assert.Equal(
            TrafficSchedulingAction.Proceed,
            decision.Action);
        Assert.Equal(0, decision.SelectedRouteIndex);
        Assert.Equal("sequential-baseline", decision.Reason);
    }

    [Fact]
    public void InnerDeferral_IsNotOverriddenByFixedLaneAdmission()
    {
        MapTrafficLayout layout = CreateLayout();
        var scheduler = new FixedLaneTrafficScheduler(
            new RejectingInnerScheduler(),
            layout);
        TrafficSchedulingPlan plan = scheduler.Schedule(
            new TrafficSchedulingRequest(
                tick: 20,
                new[]
                {
                    Entrant(
                        "R01",
                        new GridPosition(1, 2),
                        new GridPosition(2, 2),
                        waitSinceTick: 0),
                },
                mapFingerprint: layout.MapFingerprint,
                trafficLayoutFingerprint:
                    layout.LayoutFingerprint));

        TrafficSchedulingDecision decision =
            Assert.Single(plan.Decisions);
        Assert.Equal(
            TrafficSchedulingAction.DeferReservation,
            decision.Action);
        Assert.Equal("inner-denied", decision.Reason);
        Assert.Equal(0, scheduler.CrossingAdmissionCount);
    }

    [Fact]
    public void ExistingPathRequest_IsNotRecheckedByDirectionGate()
    {
        MapTrafficLayout layout = CreateLayout();
        var scheduler = CreateScheduler(layout);
        TrafficSchedulingPlan plan = scheduler.Schedule(
            new TrafficSchedulingRequest(
                tick: 20,
                new[]
                {
                    Entrant(
                        "R01",
                        new GridPosition(2, 2),
                        new GridPosition(2, 1),
                        waitSinceTick: 0),
                },
                mapFingerprint: layout.MapFingerprint,
                trafficLayoutFingerprint:
                    layout.LayoutFingerprint));

        Assert.Equal(
            TrafficSchedulingAction.Proceed,
            Assert.Single(plan.Decisions).Action);
        Assert.Equal(0, scheduler.ReverseRequestDeferralCount);
    }

    [Fact]
    public void FixedLaneAdmission_RequiresClearSpaceAhead()
    {
        var layout = new MapTrafficLayout(
            new GridMap(5, 5, 1.0),
            new[]
            {
                new FixedTrafficLane(
                    "south-2",
                    FixedTrafficLaneAxis.Column,
                    coordinate: 2,
                    minimum: 0,
                    maximum: 4,
                    direction: 1),
            },
            Array.Empty<TrafficCrossingResource>());
        var scheduler = CreateScheduler(layout);
        var blocker = new TrafficSchedulingRobotContext(
            "R02",
            new GridPosition(2, 2),
            isTrafficDecisionCandidate: false,
            hasActivePath: false,
            needsReservationRequest: false,
            requestedSegment: null,
            heldCells: new[]
            {
                new GridPosition(2, 2),
            },
            schedulingWaitSinceTick: -1,
            taskPriority: 0,
            remainingPathCellCount: 0);
        var mover = new TrafficSchedulingRobotContext(
            "R01",
            new GridPosition(0, 2),
            isTrafficDecisionCandidate: true,
            hasActivePath: true,
            needsReservationRequest: true,
            requestedSegment: new[]
            {
                new GridPosition(0, 2),
                new GridPosition(1, 2),
            },
            heldCells: new[]
            {
                new GridPosition(0, 2),
            },
            schedulingWaitSinceTick: -1,
            taskPriority: 0,
            remainingPathCellCount: 2,
            remainingPathCells: new[]
            {
                new GridPosition(0, 2),
                new GridPosition(1, 2),
                new GridPosition(2, 2),
            },
            estimatedTicksPerCell: 1);

        TrafficSchedulingPlan plan = scheduler.Schedule(
            new TrafficSchedulingRequest(
                tick: 10,
                new[] { mover, blocker },
                mapFingerprint: layout.MapFingerprint,
                trafficLayoutFingerprint:
                    layout.LayoutFingerprint));
        TrafficSchedulingDecision decision =
            plan.Decisions.Single(item =>
                item.RobotId == "R01");

        Assert.Equal(
            TrafficSchedulingAction.DeferReservation,
            decision.Action);
        Assert.Contains(
            "fixed-lane-ahead-blocked",
            decision.Reason,
            StringComparison.Ordinal);
        Assert.Equal(
            new[] { "R02" },
            decision.BlockingRobotIds);
        Assert.Equal(1, scheduler.LaneClearanceDeferralCount);
    }

    [Fact]
    public void DeadlockRetreat_CannotUseReverseFixedLaneTransition()
    {
        var layout = new MapTrafficLayout(
            new GridMap(5, 5, 1.0),
            new[]
            {
                new FixedTrafficLane(
                    "south-2",
                    FixedTrafficLaneAxis.Column,
                    coordinate: 2,
                    minimum: 0,
                    maximum: 4,
                    direction: 1),
            },
            Array.Empty<TrafficCrossingResource>());
        var scheduler = CreateScheduler(layout);
        GridPosition[] historicalRoute =
        {
            new(0, 2),
            new(1, 2),
            new(2, 2),
        };

        Assert.True(TrafficTransitionRules.IsAllowed(
            scheduler,
            new GridPosition(1, 2),
            new GridPosition(2, 2)));
        Assert.False(TrafficTransitionRules.IsAllowed(
            scheduler,
            new GridPosition(2, 2),
            new GridPosition(1, 2)));
        Assert.False(
            TrafficTransitionRules.IsHistoricalRetreatAllowed(
                scheduler,
                historicalRoute,
                routeIndex: 2,
                targetIndex: 1));
        Assert.False(
            TrafficTransitionRules.IsHistoricalRetreatAllowed(
                scheduler,
                historicalRoute,
                routeIndex: 2,
                targetIndex: 0));
        Assert.True(TrafficTransitionRules.IsAllowed(
            scheduler,
            new GridPosition(2, 2),
            new GridPosition(2, 3)));
    }

    [Fact]
    public void FixedLaneCapacity_AdmitsOnlyConfiguredVehiclesPerTick()
    {
        var layout = new MapTrafficLayout(
            new GridMap(5, 5, 1.0),
            new[]
            {
                new FixedTrafficLane(
                    "south-2",
                    FixedTrafficLaneAxis.Column,
                    coordinate: 2,
                    minimum: 0,
                    maximum: 4,
                    direction: 1,
                    maxVehicles: 1),
            },
            Array.Empty<TrafficCrossingResource>());
        var scheduler = CreateScheduler(layout);
        TrafficSchedulingPlan plan = scheduler.Schedule(
            new TrafficSchedulingRequest(
                tick: 10,
                new[]
                {
                    Entrant(
                        "R01",
                        new GridPosition(0, 2),
                        new GridPosition(1, 2),
                        waitSinceTick: 0),
                    Entrant(
                        "R02",
                        new GridPosition(1, 1),
                        new GridPosition(1, 2),
                        waitSinceTick: 10),
                },
                mapFingerprint: layout.MapFingerprint,
                trafficLayoutFingerprint:
                    layout.LayoutFingerprint));
        Dictionary<string, TrafficSchedulingDecision> decisions =
            plan.Decisions.ToDictionary(
                item => item.RobotId,
                StringComparer.Ordinal);

        Assert.Equal(
            TrafficSchedulingAction.Proceed,
            decisions["R01"].Action);
        Assert.Equal(
            TrafficSchedulingAction.DeferReservation,
            decisions["R02"].Action);
        Assert.Contains(
            "fixed-lane-capacity-full:south-2",
            decisions["R02"].Reason,
            StringComparison.Ordinal);
        Assert.Equal(1, scheduler.LaneCapacityDeferralCount);
    }

    [Fact]
    public void RuntimeTrafficAdmission_RejectsReverseFixedEdge()
    {
        var map = new GridMap(5, 5, 1.0);
        var layout = new MapTrafficLayout(
            map,
            new[]
            {
                new FixedTrafficLane(
                    "south-2",
                    FixedTrafficLaneAxis.Column,
                    coordinate: 2,
                    minimum: 0,
                    maximum: 4,
                    direction: 1),
            },
            Array.Empty<TrafficCrossingResource>());
        var scheduler = CreateScheduler(layout);
        using var fleet = new FleetSimulation(
            map,
            new IntersectionMap(map),
            trafficScheduler: scheduler);
        WorldPosition center = map.GetCellCenter(
            new GridPosition(1, 2));
        fleet.AddRobot(new AgvRobot(
            "R01",
            new Pose2D(
                center.XMeters,
                center.YMeters,
                0.0),
            1.5,
            2.0,
            90.0));

        ReservationResult result = fleet.TryReserveTraffic(
            "R01",
            new[]
            {
                new GridPosition(1, 2),
                new GridPosition(0, 2),
            });

        Assert.Equal(
            ReservationOutcome.RejectedByFixedLaneDirection,
            result.Outcome);
        Assert.Equal(
            1,
            fleet.FixedLaneDirectionRejectionCount);
    }

    [Fact]
    public void CrossingAdmission_CountsSameTickClaimAsOccupancy()
    {
        MapTrafficLayout layout = CreateLayout();
        var scheduler = CreateScheduler(layout);
        GridPosition crossing = new(2, 2);
        TrafficSchedulingPlan plan = scheduler.Schedule(
            new TrafficSchedulingRequest(
                tick: 20,
                new[]
                {
                    Entrant(
                        "R01",
                        new GridPosition(1, 2),
                        crossing,
                        waitSinceTick: 0),
                    Entrant(
                        "R02",
                        new GridPosition(2, 1),
                        crossing,
                        waitSinceTick: 10),
                },
                mapFingerprint: layout.MapFingerprint,
                trafficLayoutFingerprint:
                    layout.LayoutFingerprint));
        Dictionary<string, TrafficSchedulingDecision> decisions =
            plan.Decisions.ToDictionary(
                decision => decision.RobotId,
                StringComparer.Ordinal);

        Assert.Equal(
            TrafficSchedulingAction.Proceed,
            decisions["R01"].Action);
        Assert.Equal(
            "fixed-lane-crossing-admitted",
            decisions["R01"].Reason);
        Assert.Equal(
            TrafficSchedulingAction.DeferReservation,
            decisions["R02"].Action);
        Assert.Equal(
            "fixed-crossing-capacity-full:crossing-1",
            decisions["R02"].Reason);
        Assert.Equal(
            new[] { "R01" },
            decisions["R02"].BlockingRobotIds);
        Assert.Equal(1, scheduler.CrossingAdmissionCount);
        Assert.Equal(1, scheduler.CrossingDeferralCount);
    }

    [Fact]
    public void CrossingCapacity_TwoAllowsBothAdmissions()
    {
        MapTrafficLayout layout = CreateLayout(
            capacity: 2);
        var scheduler = CreateScheduler(layout);
        GridPosition crossing = new(2, 2);
        TrafficSchedulingPlan plan = scheduler.Schedule(
            new TrafficSchedulingRequest(
                tick: 20,
                new[]
                {
                    Entrant(
                        "R01",
                        new GridPosition(1, 2),
                        crossing,
                        waitSinceTick: 0),
                    Entrant(
                        "R02",
                        new GridPosition(2, 1),
                        crossing,
                        waitSinceTick: 10),
                },
                mapFingerprint: layout.MapFingerprint,
                trafficLayoutFingerprint:
                    layout.LayoutFingerprint));

        Assert.All(
            plan.Decisions,
            decision => Assert.Equal(
                TrafficSchedulingAction.Proceed,
                decision.Action));
        Assert.Equal(2, scheduler.CrossingAdmissionCount);
        Assert.Equal(0, scheduler.CrossingDeferralCount);
    }

    [Fact]
    public void Occupant_CanContinueWithoutConsumingSecondCapacity()
    {
        MapTrafficLayout layout = CreateLayout();
        var scheduler = CreateScheduler(layout);
        var occupant = new TrafficSchedulingRobotContext(
            "R01",
            new GridPosition(2, 2),
            isTrafficDecisionCandidate: true,
            hasActivePath: true,
            needsReservationRequest: true,
            requestedSegment: new[]
            {
                new GridPosition(2, 2),
                new GridPosition(2, 3),
            },
            heldCells: new[]
            {
                new GridPosition(2, 2),
            },
            schedulingWaitSinceTick: -1,
            taskPriority: 0,
            remainingPathCellCount: 2,
            remainingPathCells: new[]
            {
                new GridPosition(2, 2),
                new GridPosition(2, 3),
            },
            estimatedTicksPerCell: 1);

        TrafficSchedulingDecision decision = Assert.Single(
            scheduler.Schedule(new TrafficSchedulingRequest(
                tick: 20,
                new[] { occupant },
                mapFingerprint: layout.MapFingerprint,
                trafficLayoutFingerprint:
                    layout.LayoutFingerprint)).Decisions);

        Assert.Equal(
            TrafficSchedulingAction.Proceed,
            decision.Action);
        Assert.Equal(0, scheduler.CrossingAdmissionCount);
        Assert.Equal(0, scheduler.CrossingDeferralCount);
    }

    [Fact]
    public void FleetPlanConstraint_RejectsWrongWayPath()
    {
        MapTrafficLayout layout = CreateLayout();
        var scheduler = CreateScheduler(layout);
        var candidate = new FleetPlanContentSnapshot(
            "PLAN-1",
            1,
            1,
            10,
            new[]
            {
                new FleetPlanRobotContent(
                    "R01",
                    FleetPathInstallSource.Scheduler,
                    new[]
                    {
                        new GridPosition(1, 2),
                        new GridPosition(0, 2),
                    }),
            });

        FleetPlanContentValidation validation =
            scheduler.Validate(candidate);

        FleetPlanContentIssue issue =
            Assert.Single(validation.Issues);
        Assert.Equal("fixed-lane-reverse", issue.Code);
    }

    private static MapTrafficLayout CreateLayout(
        int capacity = 1) =>
        new(
            new GridMap(5, 5, 1.0),
            new[]
            {
                new FixedTrafficLane(
                    "north-2",
                    FixedTrafficLaneAxis.Column,
                    coordinate: 2,
                    minimum: 0,
                    maximum: 4,
                    direction: 1),
                new FixedTrafficLane(
                    "east-2",
                    FixedTrafficLaneAxis.Row,
                    coordinate: 2,
                    minimum: 0,
                    maximum: 4,
                    direction: 1),
            },
            new[]
            {
                new TrafficCrossingResource(
                    "crossing-1",
                    capacity == 1
                        ? new[]
                        {
                            new GridPosition(2, 2),
                        }
                        : new[]
                        {
                            new GridPosition(2, 2),
                            new GridPosition(2, 3),
                        },
                    capacity),
            });

    private static FixedLaneTrafficScheduler CreateScheduler(
        MapTrafficLayout layout) =>
        new(
            new SequentialTrafficScheduler(),
            layout);

    private static TrafficSchedulingRobotContext RouteRobot(
        string robotId,
        GridPosition current,
        params GridPosition[] cells) =>
        new(
            robotId,
            current,
            isTrafficDecisionCandidate: true,
            hasActivePath: false,
            needsReservationRequest: false,
            requestedSegment: null,
            heldCells: new[] { current },
            schedulingWaitSinceTick: -1,
            taskPriority: 0,
            remainingPathCellCount: cells.Length - 1,
            remainingPathCells: cells,
            routeCandidates: new[]
            {
                new TrafficRouteCandidate(
                    "only",
                    "test",
                    cells,
                    turnCount: 0,
                    estimatedTravelSeconds: cells.Length - 1),
            },
            estimatedTicksPerCell: 1);

    private static TrafficSchedulingRobotContext Entrant(
        string robotId,
        GridPosition current,
        GridPosition crossing,
        long waitSinceTick) =>
        new(
            robotId,
            current,
            isTrafficDecisionCandidate: true,
            hasActivePath: true,
            needsReservationRequest: true,
            requestedSegment: new[]
            {
                current,
                crossing,
            },
            heldCells: new[] { current },
            schedulingWaitSinceTick: waitSinceTick,
            taskPriority: 0,
            remainingPathCellCount: 1,
            remainingPathCells: new[]
            {
                current,
                crossing,
            },
            estimatedTicksPerCell: 1);

    private sealed class RejectingInnerScheduler
        : ITrafficScheduler
    {
        public TrafficSchedulingPlan Schedule(
            TrafficSchedulingRequest request) =>
            new(request.Robots.Select(robot =>
                new TrafficSchedulingDecision(
                    robot.RobotId,
                    TrafficSchedulingAction.DeferReservation,
                    "inner-denied")).ToArray());
    }
}
