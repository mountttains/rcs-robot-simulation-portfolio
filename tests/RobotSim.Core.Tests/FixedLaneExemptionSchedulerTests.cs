using RobotSim.Core.Map;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Tests;

public sealed class FixedLaneExemptionSchedulerTests
{
    [Fact]
    public void DisabledOption_PreservesHardOneWayDecision()
    {
        MapTrafficLayout layout = CreateLayout();
        var scheduler = new FixedLaneTrafficScheduler(
            new SequentialTrafficScheduler(),
            layout);
        TrafficSchedulingPlan plan = scheduler.Schedule(
            Request(
                layout,
                tick: 10,
                RouteRobot(
                    "R01",
                    ReverseRoute())));

        TrafficSchedulingDecision decision =
            Assert.Single(plan.Decisions);
        Assert.Null(scheduler.ExemptionGate);
        Assert.Equal(
            TrafficSchedulingAction.DeferReservation,
            decision.Action);
        Assert.Equal(
            "fixed-lane-route-unavailable",
            decision.Reason);
    }

    [Fact]
    public void EnabledCandidate_GrantsReverseRouteAtSerializedDecisionPoint()
    {
        MapTrafficLayout layout = CreateLayout();
        FixedLaneTrafficScheduler scheduler = CreateScheduler(layout);

        TrafficSchedulingPlan plan = scheduler.Schedule(
            Request(
                layout,
                tick: 10,
                RouteRobot(
                    "R01",
                    ReverseRoute())));

        TrafficSchedulingDecision decision =
            Assert.Single(plan.Decisions);
        Assert.Equal(
            TrafficSchedulingAction.Proceed,
            decision.Action);
        Assert.Equal(
            "fixed-lane-exemption-granted",
            decision.Reason);
        Assert.Equal(0, decision.SelectedRouteIndex);
        FixedLaneExemptionGrantSnapshot grant =
            Assert.Single(scheduler.ExemptionGate!.CaptureGrants());
        Assert.Equal("R01", grant.RobotId);
        Assert.Equal("main", grant.LaneId);
        Assert.Equal(-1, grant.ExemptDirection);
        Assert.False(grant.HasEnteredLane);
    }

    [Fact]
    public void PlanContentGate_AllowsOnlySchedulerOwnedGrantedRoute()
    {
        MapTrafficLayout layout = CreateLayout();
        FixedLaneTrafficScheduler scheduler = CreateScheduler(layout);
        IReadOnlyList<GridPosition> route = ReverseRoute();
        Assert.Equal(
            TrafficSchedulingAction.Proceed,
            scheduler.Schedule(
                Request(
                    layout,
                    tick: 10,
                    RouteRobot("R01", route)))
                .Decisions
                .Single()
                .Action);

        FleetPlanContentValidation scheduled =
            scheduler.Validate(
                Candidate(
                    route,
                    FleetPathInstallSource.Scheduler));
        FleetPlanContentValidation automatic =
            scheduler.Validate(
                Candidate(
                    route,
                    FleetPathInstallSource.AutomaticPlanning));

        Assert.True(scheduled.IsValid);
        Assert.False(automatic.IsValid);
        Assert.Equal(
            "fixed-lane-reverse",
            Assert.Single(automatic.Issues).Code);
    }

    [Fact]
    public void SameTickGrant_BlocksLaterNormalEntrant()
    {
        MapTrafficLayout layout = CreateLayout();
        FixedLaneTrafficScheduler scheduler = CreateScheduler(layout);
        TrafficSchedulingPlan plan = scheduler.Schedule(
            Request(
                layout,
                tick: 10,
                RouteRobot(
                    "R01",
                    ReverseRoute()),
                RouteRobot(
                    "R02",
                    new[]
                    {
                        new GridPosition(3, 3),
                        new GridPosition(3, 2),
                        new GridPosition(4, 2),
                        new GridPosition(4, 1),
                    })));
        Dictionary<string, TrafficSchedulingDecision> decisions =
            plan.Decisions.ToDictionary(
                decision => decision.RobotId,
                StringComparer.Ordinal);

        Assert.Equal(
            TrafficSchedulingAction.Proceed,
            decisions["R01"].Action);
        Assert.Equal(
            TrafficSchedulingAction.DeferReservation,
            decisions["R02"].Action);
        Assert.Equal(
            "fixed-lane-reserved-for-exemption",
            decisions["R02"].Reason);
        Assert.Equal(
            new[] { "R01" },
            decisions["R02"].BlockingRobotIds);
        Assert.Equal(1, scheduler.ExemptionDeferralCount);
    }

    [Fact]
    public void ConfiguredExemptionCandidate_OverridesNormalSelectionWhenGranted()
    {
        MapTrafficLayout layout = CreateLayout();
        FixedLaneTrafficScheduler scheduler = CreateScheduler(layout);
        GridPosition[] normalRoute =
        {
            new GridPosition(3, 1),
            new GridPosition(2, 1),
            new GridPosition(1, 1),
            new GridPosition(0, 1),
        };
        GridPosition[] exemptionRoute = ReverseRoute()
            .Append(new GridPosition(0, 1))
            .ToArray();
        var robot = new TrafficSchedulingRobotContext(
            "R01",
            new GridPosition(3, 1),
            isTrafficDecisionCandidate: true,
            hasActivePath: false,
            needsReservationRequest: false,
            requestedSegment: null,
            heldCells: new[] { new GridPosition(3, 1) },
            schedulingWaitSinceTick: -1,
            taskPriority: 0,
            remainingPathCellCount: exemptionRoute.Length - 1,
            remainingPathCells: exemptionRoute,
            routeCandidates: new[]
            {
                new TrafficRouteCandidate(
                    "plain",
                    "test",
                    normalRoute,
                    turnCount: 0,
                    estimatedTravelSeconds: 3),
                new TrafficRouteCandidate(
                    FixedLaneExemptionSuffixes.CandidateId,
                    FixedLaneExemptionSuffixes.CandidateSource,
                    exemptionRoute,
                    turnCount: 4,
                    estimatedTravelSeconds: 5),
            },
            estimatedTicksPerCell: 1);

        TrafficSchedulingDecision decision = Assert.Single(
            scheduler.Schedule(
                Request(layout, tick: 10, robot))
            .Decisions);

        Assert.Equal(
            TrafficSchedulingAction.Proceed,
            decision.Action);
        Assert.Equal(
            "fixed-lane-exemption-granted",
            decision.Reason);
        Assert.Equal(1, decision.SelectedRouteIndex);
        Assert.Single(scheduler.ExemptionGate!.CaptureGrants());
    }

    [Fact]
    public void FarCandidate_InstallsWithoutGrantThenActivatesAtPreEntry()
    {
        MapTrafficLayout layout = CreateLayout();
        FixedLaneTrafficScheduler scheduler = CreateScheduler(layout);
        GridPosition[] normalRoute =
        {
            new GridPosition(5, 1),
            new GridPosition(4, 1),
            new GridPosition(3, 1),
            new GridPosition(2, 1),
            new GridPosition(1, 1),
            new GridPosition(0, 1),
        };
        GridPosition[] exemptionRoute =
        {
            new GridPosition(5, 1),
            new GridPosition(4, 1),
            new GridPosition(3, 1),
            new GridPosition(3, 2),
            new GridPosition(2, 2),
            new GridPosition(1, 2),
            new GridPosition(1, 1),
            new GridPosition(0, 1),
        };
        var robot = new TrafficSchedulingRobotContext(
            "R01",
            new GridPosition(5, 1),
            isTrafficDecisionCandidate: true,
            hasActivePath: false,
            needsReservationRequest: false,
            requestedSegment: null,
            heldCells: new[] { new GridPosition(5, 1) },
            schedulingWaitSinceTick: -1,
            taskPriority: 0,
            remainingPathCellCount: exemptionRoute.Length - 1,
            remainingPathCells: exemptionRoute,
            routeCandidates: new[]
            {
                new TrafficRouteCandidate(
                    "plain",
                    "test",
                    normalRoute,
                    turnCount: 1,
                    estimatedTravelSeconds: 5),
                new TrafficRouteCandidate(
                    FixedLaneExemptionSuffixes.CandidateId,
                    FixedLaneExemptionSuffixes.CandidateSource,
                    exemptionRoute,
                    turnCount: 4,
                    estimatedTravelSeconds: 7),
            },
            estimatedTicksPerCell: 1);

        TrafficSchedulingDecision planned = Assert.Single(
            scheduler.Schedule(
                Request(layout, tick: 1, robot))
            .Decisions);

        Assert.Equal(
            TrafficSchedulingAction.Proceed,
            planned.Action);
        Assert.Equal(
            "fixed-lane-exemption-planned",
            planned.Reason);
        Assert.Equal(1, planned.SelectedRouteIndex);
        Assert.Equal(0, scheduler.ExemptionGate!.ActiveGrantCount);
        Assert.Equal(0, scheduler.ExemptionGate.GrantedCount);
        Assert.True(
            scheduler.Validate(
                Candidate(
                    exemptionRoute,
                    FleetPathInstallSource.Scheduler))
            .IsValid);

        GridPosition[] remaining =
        {
            new GridPosition(3, 1),
            new GridPosition(3, 2),
            new GridPosition(2, 2),
            new GridPosition(1, 2),
            new GridPosition(1, 1),
            new GridPosition(0, 1),
        };
        var atPreEntry = new TrafficSchedulingRobotContext(
            "R01",
            new GridPosition(3, 1),
            isTrafficDecisionCandidate: true,
            hasActivePath: true,
            needsReservationRequest: true,
            requestedSegment: new[]
            {
                new GridPosition(3, 1),
                new GridPosition(3, 2),
            },
            heldCells: new[] { new GridPosition(3, 1) },
            schedulingWaitSinceTick: -1,
            taskPriority: 0,
            remainingPathCellCount: remaining.Length - 1,
            remainingPathCells: remaining,
            estimatedTicksPerCell: 1);
        TrafficSchedulingDecision activated = Assert.Single(
            scheduler.Schedule(
                Request(layout, tick: 10, atPreEntry))
            .Decisions);

        Assert.Equal(
            TrafficSchedulingAction.Proceed,
            activated.Action);
        Assert.Equal(1, scheduler.ExemptionGate.GrantedCount);
        Assert.Equal(1, scheduler.ExemptionGate.ActiveGrantCount);
    }

    [Fact]
    public void EarlierNormalEntrant_PreventsLaterExemptionGrant()
    {
        MapTrafficLayout layout = CreateLayout();
        FixedLaneTrafficScheduler scheduler = CreateScheduler(layout);
        GridPosition[] reverseRoute = new[]
        {
            new GridPosition(5, 3),
            new GridPosition(5, 2),
            new GridPosition(4, 2),
            new GridPosition(4, 3),
        };
        TrafficSchedulingPlan plan = scheduler.Schedule(
            Request(
                layout,
                tick: 10,
                RouteRobot(
                    "R01",
                    new[]
                    {
                        new GridPosition(3, 3),
                        new GridPosition(3, 2),
                        new GridPosition(4, 2),
                        new GridPosition(4, 1),
                    }),
                RouteRobot("R02", reverseRoute)));
        Dictionary<string, TrafficSchedulingDecision> decisions =
            plan.Decisions.ToDictionary(
                decision => decision.RobotId,
                StringComparer.Ordinal);

        Assert.Equal(
            TrafficSchedulingAction.Proceed,
            decisions["R01"].Action);
        Assert.Equal(
            TrafficSchedulingAction.DeferReservation,
            decisions["R02"].Action);
        Assert.Equal(
            "fixed-lane-exemption-lane-occupied",
            decisions["R02"].Reason);
        Assert.Equal(
            new[] { "R01" },
            decisions["R02"].BlockingRobotIds);
        Assert.Equal(0, scheduler.ExemptionGate!.ActiveGrantCount);
    }

    [Fact]
    public void ActiveGrant_TracksActualCellsAndReleasesAfterExit()
    {
        MapTrafficLayout layout = CreateLayout();
        FixedLaneTrafficScheduler scheduler = CreateScheduler(layout);
        Assert.Equal(
            TrafficSchedulingAction.Proceed,
            scheduler.Schedule(
                Request(
                    layout,
                    tick: 10,
                    RouteRobot("R01", ReverseRoute())))
                .Decisions
                .Single()
                .Action);

        AssertProceedAndSnapshot(
            scheduler,
            layout,
            tick: 11,
            ActiveRobot(
                "R01",
                new GridPosition(3, 2),
                new GridPosition(2, 2)),
            hasEntered: true,
            usedReverseCells: 0);
        AssertProceedAndSnapshot(
            scheduler,
            layout,
            tick: 12,
            ActiveRobot(
                "R01",
                new GridPosition(2, 2),
                new GridPosition(1, 2)),
            hasEntered: true,
            usedReverseCells: 1);
        AssertProceedAndSnapshot(
            scheduler,
            layout,
            tick: 13,
            ActiveRobot(
                "R01",
                new GridPosition(1, 2),
                new GridPosition(1, 1)),
            hasEntered: true,
            usedReverseCells: 2);

        TrafficSchedulingPlan exited = scheduler.Schedule(
            Request(
                layout,
                tick: 14,
                ActiveRobotWithoutRequest(
                    "R01",
                    new GridPosition(1, 1))));

        Assert.Equal(
            TrafficSchedulingAction.Proceed,
            Assert.Single(exited.Decisions).Action);
        Assert.Equal(0, scheduler.ExemptionGate!.ActiveGrantCount);
        Assert.Equal(1, scheduler.ExemptionGate.ReleasedGrantCount);
        Assert.Empty(scheduler.ExemptionGate.CaptureGrants());
    }

    [Fact]
    public void OccupiedActivation_RequestsRouteReplacementWithoutWaiting()
    {
        MapTrafficLayout layout = CreateLayout();
        FixedLaneTrafficScheduler scheduler = CreateScheduler(layout);
        TrafficSchedulingRobotContext occupant =
            ActiveRobotWithoutRequest(
                "R00",
                new GridPosition(3, 2));
        TrafficSchedulingRobotContext entrant =
            ActiveRobot(
                "R01",
                new GridPosition(3, 1),
                new GridPosition(3, 2));
        var withRemainingSuffix = new TrafficSchedulingRobotContext(
            entrant.RobotId,
            entrant.CurrentCell,
            entrant.IsTrafficDecisionCandidate,
            entrant.HasActivePath,
            entrant.NeedsReservationRequest,
            entrant.RequestedSegment,
            entrant.HeldCells,
            entrant.SchedulingWaitSinceTick,
            entrant.TaskPriority,
            remainingPathCellCount: 4,
            remainingPathCells: new[]
            {
                new GridPosition(3, 1),
                new GridPosition(3, 2),
                new GridPosition(2, 2),
                new GridPosition(1, 2),
                new GridPosition(1, 1),
            },
            estimatedTicksPerCell: 1);

        TrafficSchedulingPlan plan = scheduler.Schedule(
            Request(
                layout,
                tick: 20,
                occupant,
                withRemainingSuffix));
        TrafficSchedulingDecision decision =
            plan.Decisions.Single(item =>
                item.RobotId == "R01");

        Assert.Equal(
            TrafficSchedulingAction.DeferReservation,
            decision.Action);
        Assert.True(decision.RequiresRouteReplan);
        Assert.Equal(
            "fixed-lane-exemption-lane-occupied",
            decision.Reason);
        Assert.Equal(1, scheduler.ExemptionActivationAttemptCount);
        Assert.Equal(0, scheduler.ExemptionGate!.ActiveGrantCount);
        Assert.Equal(1, scheduler.ExemptionGate.DeniedGrantCount);
    }

    [Fact]
    public void Reset_ClearsActiveGrantCountersAndSuppression()
    {
        MapTrafficLayout layout = CreateLayout();
        FixedLaneTrafficScheduler scheduler = CreateScheduler(layout);
        Assert.Equal(
            TrafficSchedulingAction.Proceed,
            scheduler.Schedule(
                Request(
                    layout,
                    tick: 10,
                    RouteRobot("R01", ReverseRoute())))
                .Decisions
                .Single()
                .Action);
        Assert.Equal(1, scheduler.ExemptionGate!.ActiveGrantCount);

        scheduler.Reset();

        FixedLaneExemptionRuntimeSnapshot snapshot =
            scheduler.CaptureExemptionRuntimeSnapshot();
        Assert.True(snapshot.Enabled);
        Assert.Equal(0, snapshot.ActiveGrantCount);
        Assert.Equal(0, snapshot.GrantedCount);
        Assert.Equal(0, snapshot.DeniedGrantCount);
        Assert.Equal(0, snapshot.ReleasedGrantCount);
        Assert.Equal(0, snapshot.PlannedCount);
        Assert.Equal(0, snapshot.ActivationAttemptCount);
        Assert.Empty(snapshot.ActiveGrants);
        Assert.Equal(
            nameof(FixedLaneTrafficScheduler) +
            "(exemption=max2;cooldown20)",
            scheduler.PolicyId);
    }

    [Fact]
    public void SelfHeldLane_ReplansWithoutReportingSelfAsBlocker()
    {
        MapTrafficLayout layout = CreateLayout();
        FixedLaneTrafficScheduler scheduler = CreateScheduler(layout);
        var robot = new TrafficSchedulingRobotContext(
            "R01",
            new GridPosition(3, 1),
            isTrafficDecisionCandidate: true,
            hasActivePath: true,
            needsReservationRequest: true,
            requestedSegment: new[]
            {
                new GridPosition(3, 1),
                new GridPosition(3, 2),
            },
            heldCells: new[]
            {
                new GridPosition(3, 1),
                new GridPosition(3, 2),
            },
            schedulingWaitSinceTick: -1,
            taskPriority: 0,
            remainingPathCellCount: 4,
            remainingPathCells: new[]
            {
                new GridPosition(3, 1),
                new GridPosition(3, 2),
                new GridPosition(2, 2),
                new GridPosition(1, 2),
                new GridPosition(1, 1),
            },
            estimatedTicksPerCell: 1);

        TrafficSchedulingDecision decision = Assert.Single(
            scheduler.Schedule(
                Request(layout, tick: 30, robot))
            .Decisions);

        Assert.Equal(
            TrafficSchedulingAction.DeferReservation,
            decision.Action);
        Assert.True(decision.RequiresRouteReplan);
        Assert.Empty(decision.BlockingRobotIds);
        Assert.Equal(0, scheduler.ExemptionGate!.ActiveGrantCount);
    }

    private static void AssertProceedAndSnapshot(
        FixedLaneTrafficScheduler scheduler,
        MapTrafficLayout layout,
        long tick,
        TrafficSchedulingRobotContext context,
        bool hasEntered,
        int usedReverseCells)
    {
        TrafficSchedulingDecision decision = Assert.Single(
            scheduler.Schedule(Request(layout, tick, context))
                .Decisions);

        Assert.Equal(
            TrafficSchedulingAction.Proceed,
            decision.Action);
        FixedLaneExemptionGrantSnapshot grant =
            Assert.Single(scheduler.ExemptionGate!.CaptureGrants());
        Assert.Equal(hasEntered, grant.HasEnteredLane);
        Assert.Equal(usedReverseCells, grant.UsedReverseCells);
    }

    private static FixedLaneTrafficScheduler CreateScheduler(
        MapTrafficLayout layout) =>
        new(
            new SequentialTrafficScheduler(),
            layout,
            exemptionOptions:
                FixedLaneExemptionOptions.Candidate);

    private static FleetPlanContentSnapshot Candidate(
        IReadOnlyList<GridPosition> cells,
        FleetPathInstallSource source) =>
        new(
            "PLAN-EXEMPTION",
            1,
            1,
            10,
            new[]
            {
                new FleetPlanRobotContent(
                    "R01",
                    source,
                    cells),
            });

    private static MapTrafficLayout CreateLayout() =>
        new(
            new GridMap(10, 6, 1.0),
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
            Array.Empty<TrafficCrossingResource>());

    private static TrafficSchedulingRequest Request(
        MapTrafficLayout layout,
        long tick,
        params TrafficSchedulingRobotContext[] robots) =>
        new(
            tick,
            robots,
            mapFingerprint: layout.MapFingerprint,
            trafficLayoutFingerprint:
                layout.LayoutFingerprint);

    private static GridPosition[] ReverseRoute() =>
        new[]
        {
            new GridPosition(3, 1),
            new GridPosition(3, 2),
            new GridPosition(2, 2),
            new GridPosition(1, 2),
            new GridPosition(1, 1),
        };

    private static TrafficSchedulingRobotContext RouteRobot(
        string robotId,
        IReadOnlyList<GridPosition> cells) =>
        new(
            robotId,
            cells[0],
            isTrafficDecisionCandidate: true,
            hasActivePath: false,
            needsReservationRequest: false,
            requestedSegment: null,
            heldCells: new[] { cells[0] },
            schedulingWaitSinceTick: -1,
            taskPriority: 0,
            remainingPathCellCount: cells.Count - 1,
            remainingPathCells: cells,
            routeCandidates: new[]
            {
                new TrafficRouteCandidate(
                    "exemption-candidate",
                    "test",
                    cells,
                    turnCount: 0,
                    estimatedTravelSeconds: cells.Count - 1),
            },
            estimatedTicksPerCell: 1);

    private static TrafficSchedulingRobotContext ActiveRobot(
        string robotId,
        GridPosition current,
        GridPosition next) =>
        new(
            robotId,
            current,
            isTrafficDecisionCandidate: true,
            hasActivePath: true,
            needsReservationRequest: true,
            requestedSegment: new[] { current, next },
            heldCells: new[] { current },
            schedulingWaitSinceTick: -1,
            taskPriority: 0,
            remainingPathCellCount: 1,
            remainingPathCells: new[] { current, next },
            estimatedTicksPerCell: 1);

    private static TrafficSchedulingRobotContext
        ActiveRobotWithoutRequest(
            string robotId,
            GridPosition current) =>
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
            remainingPathCellCount: 0,
            remainingPathCells: new[] { current },
            estimatedTicksPerCell: 1);
}
