using RobotSim.Core.Algorithms;
using RobotSim.Core.Dispatch;
using RobotSim.Core.Map;
using RobotSim.Core.Pathfinding;
using RobotSim.Core.Persistence;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;
using RobotSim.Core.Sites;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Tests;

public sealed class TimeWindowLeaseTests
{
    [Fact]
    public void LeaseTable_RejectsOverlapButAllowsDisjointWindow()
    {
        var table = new TimeWindowLeaseTable();
        TimeWindowLeaseResult first = table.ReplaceRobotLeases(
            "R01",
            pathRevision: 1,
            Window(new GridPosition(5, 5), 10, 20),
            currentTick: 0,
            validUntilTick: 50);
        TimeWindowLeaseResult overlap = table.ReplaceRobotLeases(
            "R02",
            pathRevision: 1,
            Window(new GridPosition(5, 5), 15, 25),
            currentTick: 0,
            validUntilTick: 50);
        TimeWindowLeaseResult disjoint = table.ReplaceRobotLeases(
            "R02",
            pathRevision: 1,
            Window(new GridPosition(5, 5), 20, 25),
            currentTick: 0,
            validUntilTick: 50);

        Assert.True(first.Granted);
        Assert.False(overlap.Granted);
        Assert.Equal("R01", overlap.BlockingRobotId);
        Assert.True(disjoint.Granted);
        Assert.True(table.TryUse("R01", new GridPosition(5, 5), 12));
        Assert.False(table.TryUse("R02", new GridPosition(5, 5), 12));
        Assert.Equal(
            1,
            table.TryConsume(
                "R01",
                new GridPosition(5, 5),
                12));
        Assert.False(table.TryUse("R01", new GridPosition(5, 5), 12));
        Assert.Equal(
            1,
            table.CaptureDiagnostics().ConsumedCount);
    }

    [Fact]
    public void LeaseTable_RenewsVersionAndExpiresPastValidity()
    {
        var table = new TimeWindowLeaseTable();
        TimeWindowLease origin = Assert.Single(
            table.ReplaceRobotLeases(
                "R01",
                pathRevision: 1,
                Window(new GridPosition(5, 5), 10, 20),
                currentTick: 0,
                validUntilTick: 8).Leases!);

        bool renewed = table.TryRenew(
            origin.Token,
            pathRevision: 2,
            origin.Cell,
            startTick: 12,
            endTick: 24,
            currentTick: 5,
            validUntilTick: 12,
            out TimeWindowLease updated,
            out string? blockingRobotId);

        Assert.True(renewed);
        Assert.Null(blockingRobotId);
        Assert.Equal(origin.Token, updated.Token);
        Assert.Equal(2, updated.Version);
        Assert.Equal(2, updated.PathRevision);
        Assert.Equal(24, updated.EndTick);
        Assert.Equal(1, table.Expire(13));
        Assert.Empty(table.CaptureLeases());
    }

    [Fact]
    public void LeaseTable_PathRevisionChangeRevokesObsoleteCells()
    {
        var table = new TimeWindowLeaseTable();
        table.ReplaceRobotLeases(
            "R01",
            pathRevision: 1,
            new[]
            {
                new TimeWindowLeaseWindow(
                    new GridPosition(5, 5),
                    10,
                    20),
                new TimeWindowLeaseWindow(
                    new GridPosition(5, 6),
                    20,
                    30),
            },
            currentTick: 0,
            validUntilTick: 50);

        int revoked = table.RevokeRobotExceptPath(
            "R01",
            pathRevision: 2,
            new HashSet<GridPosition>
            {
                new(5, 6),
            },
            currentTick: 1);

        Assert.Equal(2, revoked);
        Assert.Empty(table.CaptureLeases());
    }

    [Fact]
    public void Scheduler_DefersLowerPriorityRobotOnFutureOverlap()
    {
        var scheduler = new PersistentTimeWindowTrafficScheduler(
            new SequentialTrafficScheduler(),
            new TimeWindowLeaseOptions(
                HorizonCells: 2,
                SafetyBufferTicks: 0,
                ValidityTicks: 5));
        TrafficSchedulingRobotContext high = Context(
            "R01",
            new GridPosition(0, 0),
            new GridPosition(1, 0),
            taskPriority: 9);
        TrafficSchedulingRobotContext low = Context(
            "R02",
            new GridPosition(0, 1),
            new GridPosition(1, 0),
            taskPriority: 1);
        TrafficSchedulingRequest request = Request(
            tick: 0,
            high,
            low);

        TrafficSchedulingPlan plan = scheduler.Schedule(request);

        Assert.Equal(
            TrafficSchedulingAction.Proceed,
            Decision(plan, "R01").Action);
        Assert.Equal(
            TrafficSchedulingAction.DeferReservation,
            Decision(plan, "R02").Action);
        Assert.Equal(
            "time-window-lease-conflict",
            Decision(plan, "R02").Reason);
        Assert.Equal(1, scheduler.DeferredConflictCount);
        Assert.NotEmpty(scheduler.LeaseTable.CaptureLeases());
        TimeWindowLeaseRuntimeSnapshot runtime =
            scheduler.CaptureRuntimeSnapshot();
        RobotTimeWindowLeaseRuntimeSnapshot deferred =
            Assert.Single(
                runtime.Robots,
                robot => robot.RobotId == "R02");
        Assert.Equal(1, deferred.DeferredConflictCount);
        Assert.Equal(0, deferred.DeferredSinceTick);
        Assert.Equal(0, deferred.CurrentDeferralTicks);
        scheduler.Schedule(Request(tick: 1, high, low));
        deferred = Assert.Single(
            scheduler.CaptureRuntimeSnapshot().Robots,
            robot => robot.RobotId == "R02");
        Assert.Equal(1, deferred.CurrentDeferralTicks);
    }

    [Fact]
    public void Scheduler_RecoveryCircuitBreakerBypassesAndHolds()
    {
        var scheduler = new PersistentTimeWindowTrafficScheduler(
            new SequentialTrafficScheduler(),
            new TimeWindowLeaseOptions(
                HorizonCells: 2,
                SafetyBufferTicks: 0,
                ValidityTicks: 100,
                EnableRecoveryCircuitBreaker: true,
                RecoveryCircuitBreakerAttemptThreshold: 2,
                RecoveryCircuitBreakerHoldTicks: 10));
        GridPosition current = new(0, 0);
        GridPosition next = new(1, 0);

        TrafficSchedulingPlan initial = scheduler.Schedule(
            Request(
                tick: 0,
                Context(
                    "R01",
                    current,
                    next,
                    recoveryAttempts: 1)));
        Assert.Equal(
            TrafficSchedulingAction.Proceed,
            Decision(initial, "R01").Action);
        Assert.NotEmpty(scheduler.LeaseTable.CaptureLeases());
        Assert.False(scheduler.IsRecoveryCircuitBreakerActive);

        TrafficSchedulingPlan tripped = scheduler.Schedule(
            Request(
                tick: 1,
                Context(
                    "R01",
                    current,
                    next,
                    recoveryAttempts: 2)));
        Assert.Equal(
            TrafficSchedulingAction.Proceed,
            Decision(tripped, "R01").Action);
        Assert.Empty(scheduler.LeaseTable.CaptureLeases());
        Assert.True(scheduler.IsRecoveryCircuitBreakerActive);
        Assert.Equal(1, scheduler.RecoveryCircuitBreakerActivationCount);

        scheduler.Schedule(
            Request(
                tick: 2,
                Context(
                    "R01",
                    current,
                    next)));
        Assert.True(scheduler.IsRecoveryCircuitBreakerActive);
        Assert.Empty(scheduler.LeaseTable.CaptureLeases());

        scheduler.Schedule(
            Request(
                tick: 11,
                Context(
                    "R01",
                    current,
                    next)));
        Assert.False(scheduler.IsRecoveryCircuitBreakerActive);
        Assert.NotEmpty(scheduler.LeaseTable.CaptureLeases());
        Assert.Equal(1, scheduler.RecoveryCircuitBreakerActivationCount);
    }

    [Fact]
    public void WaitingAge_PromotesLowPriorityRobotAndPreventsStarvation()
    {
        var scheduler = new PersistentTimeWindowTrafficScheduler(
            new SequentialTrafficScheduler(),
            new TimeWindowLeaseOptions(
                HorizonCells: 1,
                SafetyBufferTicks: 0,
                ValidityTicks: 20));
        TrafficSchedulingRobotContext high = Context(
            "R01",
            new GridPosition(0, 0),
            new GridPosition(1, 0),
            taskPriority: 9);
        TrafficSchedulingRobotContext low = Context(
            "R02",
            new GridPosition(0, 1),
            new GridPosition(1, 0),
            taskPriority: 1);
        scheduler.Schedule(Request(tick: 0, high, low));

        TrafficSchedulingRobotContext waitingLow = Context(
            "R02",
            new GridPosition(0, 1),
            new GridPosition(1, 0),
            taskPriority: 1,
            schedulingWaitSinceTick: 0);
        TrafficSchedulingPlan promoted = scheduler.Schedule(
            Request(tick: 1, high, waitingLow));

        Assert.Equal(
            TrafficSchedulingAction.Proceed,
            Decision(promoted, "R02").Action);
        Assert.Equal(
            TrafficSchedulingAction.DeferReservation,
            Decision(promoted, "R01").Action);
    }

    [Fact]
    public void Scheduler_RenewsStablePathAcrossTicks()
    {
        var scheduler = new PersistentTimeWindowTrafficScheduler(
            new SequentialTrafficScheduler(),
            new TimeWindowLeaseOptions(
                HorizonCells: 2,
                ValidityTicks: 5));
        TrafficSchedulingRobotContext context = Context(
            "R01",
            new GridPosition(0, 0),
            new GridPosition(1, 0));

        scheduler.Schedule(Request(tick: 0, context));
        TimeWindowLease first = Assert.Single(
            scheduler.LeaseTable.CaptureLeases());
        scheduler.Schedule(Request(tick: 1, context));
        TimeWindowLease renewed = Assert.Single(
            scheduler.LeaseTable.CaptureLeases());

        Assert.Equal(first.Token, renewed.Token);
        Assert.True(renewed.Version > first.Version);
        Assert.Equal(6, renewed.ValidUntilTick);
        Assert.True(
            scheduler.LeaseTable.CaptureDiagnostics()
                .RenewedCount > 0);
    }

    [Fact]
    public void Scheduler_TruncatesAtFarConflictAndAdmitsImmediateSegment()
    {
        var scheduler = new PersistentTimeWindowTrafficScheduler(
            new SequentialTrafficScheduler(),
            new TimeWindowLeaseOptions(
                HorizonCells: 3,
                SafetyBufferTicks: 0,
                ValidityTicks: 100,
                EnableFarConflictPrefixAdmission: true));
        GridPosition[] path =
        {
            new(0, 0),
            new(0, 1),
            new(0, 2),
            new(0, 3),
        };
        Assert.True(
            scheduler.LeaseTable.ReplaceRobotLeases(
                "R02",
                pathRevision: 1,
                Window(path[3], 0, 100),
                currentTick: 0,
                validUntilTick: 100).Granted);
        var robot = new TrafficSchedulingRobotContext(
            "R01",
            currentCell: path[0],
            isTrafficDecisionCandidate: true,
            hasActivePath: true,
            needsReservationRequest: true,
            requestedSegment: new[] { path[0], path[1] },
            heldCells: new[] { path[0] },
            schedulingWaitSinceTick: -1,
            taskPriority: 1,
            remainingPathCellCount: 3,
            remainingPathCells: path,
            estimatedTicksPerCell: 5,
            pathRevision: 1);

        TrafficSchedulingPlan plan =
            scheduler.Schedule(Request(tick: 0, robot));

        Assert.Equal(
            TrafficSchedulingAction.Proceed,
            Decision(plan, "R01").Action);
        Assert.Equal(
            new[] { path[1], path[2] },
            scheduler.LeaseTable.CaptureLeases()
                .Where(lease => lease.RobotId == "R01")
                .Select(lease => lease.Cell)
                .OrderBy(cell => cell.Column)
                .ToArray());
        Assert.Contains(
            scheduler.LeaseTable.CaptureLeases(),
            lease =>
                lease.RobotId == "R02" &&
                lease.Cell == path[3]);
        Assert.Equal(1, scheduler.ConflictPrefixTruncationCount);
        Assert.Equal(
            1,
            scheduler.CaptureRuntimeSnapshot()
                .ConflictPrefixTruncationCount);
    }

    [Fact]
    public void Scheduler_SelectivelyPreemptsOnlyConflictingLowPriorityLeases()
    {
        var scheduler = new PersistentTimeWindowTrafficScheduler(
            new SequentialTrafficScheduler(),
            new TimeWindowLeaseOptions(
                HorizonCells: 2,
                SafetyBufferTicks: 0,
                ValidityTicks: 100,
                EnableSelectivePriorityPreemption: true));
        GridPosition[] highPath =
        {
            new(0, 0),
            new(0, 1),
            new(0, 2),
        };
        GridPosition lowNear = new(1, 1);
        Assert.True(
            scheduler.LeaseTable.ReplaceRobotLeases(
                "R02",
                pathRevision: 1,
                new[]
                {
                    new TimeWindowLeaseWindow(lowNear, 0, 100),
                    new TimeWindowLeaseWindow(highPath[2], 0, 100),
                },
                currentTick: 0,
                validUntilTick: 100).Granted);
        scheduler.Schedule(Request(tick: 0));
        var high = new TrafficSchedulingRobotContext(
            "R01",
            highPath[0],
            isTrafficDecisionCandidate: true,
            hasActivePath: true,
            needsReservationRequest: true,
            requestedSegment: new[] { highPath[0], highPath[1] },
            heldCells: new[] { highPath[0] },
            schedulingWaitSinceTick: -1,
            taskPriority: 9,
            remainingPathCellCount: 2,
            remainingPathCells: highPath,
            estimatedTicksPerCell: 5,
            pathRevision: 1);

        TrafficSchedulingDecision decision =
            scheduler.AdmitInstalledPath(
                high,
                tick: 0,
                new Dictionary<string, int>
                {
                    ["R01"] = 0,
                    ["R02"] = 1,
                });

        Assert.Equal(
            TrafficSchedulingAction.Proceed,
            decision.Action);
        TimeWindowLease[] remaining = scheduler.LeaseTable
            .CaptureLeases()
            .ToArray();
        Assert.Contains(
            remaining,
            lease =>
                lease.RobotId == "R01" &&
                lease.Cell == highPath[2]);
        Assert.Contains(
            remaining,
            lease =>
                lease.RobotId == "R02" &&
                lease.Cell == lowNear);
        Assert.DoesNotContain(
            remaining,
            lease =>
                lease.RobotId == "R02" &&
                lease.Cell == highPath[2]);
        Assert.Equal(1, scheduler.SelectivePriorityPreemptionCount);
    }

    [Fact]
    public void AdaptiveConflictResolution_UsesSelectiveAndWholePreemptionByWaitState()
    {
        GridPosition[] highPath =
        {
            new(0, 0),
            new(0, 1),
            new(0, 2),
        };
        GridPosition lowNear = new(1, 1);
        var priority = new Dictionary<string, int>
        {
            ["R01"] = 0,
            ["R02"] = 1,
        };

        var selective = CreateAdaptiveLeaseScheduler();
        SeedNearConflict(selective, highPath[1], lowNear);
        selective.Schedule(Request(tick: 0));
        selective.AdmitInstalledPath(
            HighPriorityContext(highPath),
            tick: 0,
            priority);

        Assert.Equal(1, selective.SelectivePriorityPreemptionCount);
        Assert.Contains(
            selective.LeaseTable.CaptureLeases(),
            lease =>
                lease.RobotId == "R02" &&
                lease.Cell == lowNear);

        var aggressive = CreateAdaptiveLeaseScheduler();
        SeedNearConflict(aggressive, highPath[1], lowNear);
        aggressive.Schedule(Request(tick: 0));
        aggressive.AdmitInstalledPath(
            HighPriorityContext(
                highPath,
                schedulingWaitSinceTick: 0),
            tick: 0,
            priority);

        Assert.Equal(0, aggressive.SelectivePriorityPreemptionCount);
        Assert.DoesNotContain(
            aggressive.LeaseTable.CaptureLeases(),
            lease => lease.RobotId == "R02");
    }

    [Fact]
    public void Scheduler_ExposesAndClearsReadOnlyLeaseConflictSignal()
    {
        var scheduler = new PersistentTimeWindowTrafficScheduler(
            new SequentialTrafficScheduler(),
            new TimeWindowLeaseOptions(
                HorizonCells: 1,
                SafetyBufferTicks: 0,
                ValidityTicks: 100,
                EnableConflictAwareRerouting: true,
                MaxConflictReroutesPerGoal: 2));
        GridPosition current = new(0, 0);
        GridPosition next = new(0, 1);
        Assert.True(
            scheduler.LeaseTable.ReplaceRobotLeases(
                "R02",
                pathRevision: 1,
                Window(next, 0, 100),
                currentTick: 0,
                validUntilTick: 100).Granted);

        TrafficSchedulingPlan plan = scheduler.Schedule(
            Request(
                tick: 0,
                Context("R01", current, next)));

        Assert.Equal(
            TrafficSchedulingAction.DeferReservation,
            Decision(plan, "R01").Action);
        Assert.True(
            scheduler.TryGetActiveConflict(
                "R01",
                out TimeWindowLeaseConflictObservation conflict));
        Assert.Equal(next, conflict.Cell);
        Assert.Equal("R02", conflict.BlockingRobotId);
        Assert.Equal(0, conflict.SinceTick);
        Assert.Equal(0, conflict.ObservedTick);
        Assert.Equal(
            next,
            Assert.Single(
                scheduler.CaptureRuntimeSnapshot().Robots,
                robot => robot.RobotId == "R01")
                .ActiveConflict?.Cell);
        Assert.Single(
            scheduler.CaptureActiveLeases(
                excludedRobotId: "R01",
                tick: 0));
        Assert.Equal(2, scheduler.MaxConflictReroutesPerGoal);

        scheduler.LeaseTable.RevokeRobot("R02");
        TrafficSchedulingPlan admitted = scheduler.Schedule(
            Request(
                tick: 1,
                Context("R01", current, next)));

        Assert.Equal(
            TrafficSchedulingAction.Proceed,
            Decision(admitted, "R01").Action);
        Assert.False(
            scheduler.TryGetActiveConflict("R01", out _));
    }

    [Fact]
    public void Scheduler_SelectsEqualLengthCandidateWithFewerLeaseConflicts()
    {
        var scheduler = new PersistentTimeWindowTrafficScheduler(
            new SequentialTrafficScheduler(),
            new TimeWindowLeaseOptions(
                HorizonCells: 2,
                ValidityTicks: 100,
                EnableInitialLeaseAwareRouteSelection: true));
        GridPosition current = new(0, 0);
        GridPosition blockedNext = new(0, 1);
        Assert.True(
            scheduler.LeaseTable.ReplaceRobotLeases(
                "R02",
                pathRevision: 1,
                Window(blockedNext, 0, 100),
                currentTick: 0,
                validUntilTick: 100).Granted);
        var plain = new TrafficRouteCandidate(
            "plain",
            "test",
            new[]
            {
                current,
                blockedNext,
                new GridPosition(0, 2),
            },
            turnCount: 0,
            estimatedTravelSeconds: 1.0);
        var alternative = new TrafficRouteCandidate(
            "alternative",
            "test",
            new[]
            {
                current,
                new GridPosition(1, 0),
                new GridPosition(1, 1),
            },
            turnCount: 1,
            estimatedTravelSeconds: 1.0);
        var context = new TrafficSchedulingRobotContext(
            "R01",
            current,
            isTrafficDecisionCandidate: true,
            hasActivePath: false,
            needsReservationRequest: false,
            requestedSegment: null,
            heldCells: new[] { current },
            schedulingWaitSinceTick: -1,
            taskPriority: 1,
            remainingPathCellCount: 0,
            routeCandidates: new[] { plain, alternative },
            pathRevision: 0);

        TrafficSchedulingDecision decision = Decision(
            scheduler.Schedule(Request(tick: 0, context)),
            "R01");

        Assert.Equal(
            TrafficSchedulingAction.Proceed,
            decision.Action);
        Assert.Equal(1, decision.SelectedRouteIndex);
        Assert.Equal(
            "time-window-lease-route-admitted",
            decision.Reason);
        Assert.Equal(1, scheduler.LeaseAwareRouteSelectionCount);
    }

    [Fact]
    public void Scheduler_SelectsJointCombinationWithoutIncreasingTotalCells()
    {
        var scheduler = new PersistentTimeWindowTrafficScheduler(
            new SequentialTrafficScheduler(),
            new TimeWindowLeaseOptions(
                HorizonCells: 2,
                ValidityTicks: 100,
                EnableJointLeaseAwareRouteSelection: true,
                MaxJointLeaseRouteRobots: 6));
        GridPosition aCurrent = new(0, 0);
        GridPosition aBlocked = new(0, 1);
        Assert.True(
            scheduler.LeaseTable.ReplaceRobotLeases(
                "R03",
                pathRevision: 1,
                Window(aBlocked, 0, 100),
                currentTick: 0,
                validUntilTick: 100).Granted);
        var a0 = new TrafficRouteCandidate(
            "a0",
            "test",
            new[]
            {
                aCurrent,
                aBlocked,
                new GridPosition(0, 2),
            },
            turnCount: 0,
            estimatedTravelSeconds: 1.0);
        var a1 = new TrafficRouteCandidate(
            "lease-avoiding",
            "test",
            new[]
            {
                aCurrent,
                new GridPosition(1, 0),
                new GridPosition(1, 1),
                new GridPosition(1, 2),
            },
            turnCount: 1,
            estimatedTravelSeconds: 1.5);
        var noise = new TrafficRouteCandidate(
            "noise",
            "test",
            a0.Cells,
            turnCount: 0,
            estimatedTravelSeconds: 1.0);
        GridPosition bCurrent = new(2, 3);
        var b0 = new TrafficRouteCandidate(
            "b0",
            "test",
            new[]
            {
                bCurrent,
                new GridPosition(2, 2),
                new GridPosition(2, 1),
                new GridPosition(2, 0),
            },
            turnCount: 0,
            estimatedTravelSeconds: 2.0);
        var b1 = new TrafficRouteCandidate(
            "b1",
            "test",
            new[]
            {
                bCurrent,
                new GridPosition(3, 3),
                new GridPosition(3, 2),
            },
            turnCount: 1,
            estimatedTravelSeconds: 1.5);
        var contextA = new TrafficSchedulingRobotContext(
            "R01",
            aCurrent,
            isTrafficDecisionCandidate: true,
            hasActivePath: false,
            needsReservationRequest: false,
            requestedSegment: null,
            heldCells: new[] { aCurrent },
            schedulingWaitSinceTick: -1,
            taskPriority: 2,
            remainingPathCellCount: 0,
            routeCandidates: new[] { a0, noise },
            pathRevision: 0);
        var contextB = new TrafficSchedulingRobotContext(
            "R02",
            bCurrent,
            isTrafficDecisionCandidate: true,
            hasActivePath: false,
            needsReservationRequest: false,
            requestedSegment: null,
            heldCells: new[] { bCurrent },
            schedulingWaitSinceTick: -1,
            taskPriority: 1,
            remainingPathCellCount: 0,
            routeCandidates: new[] { b0 },
            pathRevision: 0);

        TrafficSchedulingRequest request =
            Request(tick: 0, contextA, contextB);
        TrafficSchedulingPlan basePlan =
            scheduler.Schedule(request);
        Assert.Equal(0, Decision(basePlan, "R01").SelectedRouteIndex);
        Assert.Equal(0, Decision(basePlan, "R02").SelectedRouteIndex);

        IReadOnlyDictionary<string, int> overrides =
            scheduler.SelectRouteOverrides(
                request,
                basePlan,
                new Dictionary<
                    string,
                    IReadOnlyList<TrafficRouteCandidate>>
                {
                    ["R01"] = new[] { a1 },
                    ["R02"] = new[] { b1 },
                });

        Assert.Equal(2, overrides["R01"]);
        Assert.Equal(1, overrides["R02"]);
        Assert.Equal(2, scheduler.JointLeaseAwareRouteSelectionCount);
        Assert.Empty(
            scheduler.SelectRouteOverrides(
                request,
                basePlan,
                new Dictionary<
                    string,
                    IReadOnlyList<TrafficRouteCandidate>>
                {
                    ["R01"] = new[] { a1 },
                }));
    }

    [Fact]
    public void Scheduler_UsesDynamicEtaAsLeaseStart()
    {
        var scheduler = new PersistentTimeWindowTrafficScheduler(
            new SequentialTrafficScheduler(),
            new TimeWindowLeaseOptions(
                HorizonCells: 2,
                ValidityTicks: 100));
        TrafficSchedulingRobotContext context = Context(
            "R01",
            new GridPosition(0, 0),
            new GridPosition(1, 0),
            timeEstimates: new[]
            {
                new TrafficCellTimeEstimate(
                    new GridPosition(1, 0),
                    PredictedEntryTick: 50,
                    PathOffset: 1,
                    P95UpperEntryTick: 73),
            });

        scheduler.Schedule(Request(tick: 0, context));

        TimeWindowLease lease = Assert.Single(
            scheduler.LeaseTable.CaptureLeases());
        Assert.Equal(50, lease.StartTick);
        Assert.Equal(73, lease.EndTick);
    }

    [Fact]
    public void Scheduler_ShrinksHorizonUnderContentionAndRestoresIt()
    {
        var scheduler = new PersistentTimeWindowTrafficScheduler(
            new SequentialTrafficScheduler(),
            new TimeWindowLeaseOptions(
                HorizonCells: 4,
                SafetyBufferTicks: 0,
                ValidityTicks: 100,
                EnableContentionAdaptiveHorizon: true,
                ContendedHorizonCells: 1));
        GridPosition current = new(0, 0);
        GridPosition next = new(0, 1);
        TrafficSchedulingRobotContext context =
            Context("R01", current, next);
        Assert.True(
            scheduler.LeaseTable.ReplaceRobotLeases(
                "R02",
                pathRevision: 1,
                Window(next, 0, 100),
                currentTick: 0,
                validUntilTick: 100).Granted);

        TrafficSchedulingPlan first =
            scheduler.Schedule(Request(tick: 0, context));
        Assert.Equal(
            TrafficSchedulingAction.DeferReservation,
            Decision(first, "R01").Action);
        Assert.Equal(4, scheduler.CurrentEffectiveHorizonCells);

        TrafficSchedulingPlan contended =
            scheduler.Schedule(Request(tick: 1, context));
        Assert.Equal(
            TrafficSchedulingAction.DeferReservation,
            Decision(contended, "R01").Action);
        Assert.Equal(1, scheduler.CurrentEffectiveHorizonCells);
        Assert.Equal(1, scheduler.ContendedHorizonTickCount);

        scheduler.LeaseTable.RevokeRobot("R02");
        TrafficSchedulingPlan recovering =
            scheduler.Schedule(Request(tick: 2, context));
        Assert.Equal(
            TrafficSchedulingAction.Proceed,
            Decision(recovering, "R01").Action);
        Assert.Equal(1, scheduler.CurrentEffectiveHorizonCells);
        Assert.Equal(2, scheduler.ContendedHorizonTickCount);

        scheduler.Schedule(Request(tick: 3, context));
        Assert.Equal(4, scheduler.CurrentEffectiveHorizonCells);
        Assert.Equal(
            4,
            scheduler.CaptureRuntimeSnapshot()
                .CurrentEffectiveHorizonCells);
    }

    [Fact]
    public void Scheduler_ContentionHorizonBudgetForcesRestoreUntilConflictClears()
    {
        var scheduler = new PersistentTimeWindowTrafficScheduler(
            new SequentialTrafficScheduler(),
            new TimeWindowLeaseOptions(
                HorizonCells: 4,
                SafetyBufferTicks: 0,
                ValidityTicks: 100,
                EnableContentionAdaptiveHorizon: true,
                ContendedHorizonCells: 1,
                MaxContendedHorizonTicks: 2));
        GridPosition current = new(0, 0);
        GridPosition next = new(0, 1);
        TrafficSchedulingRobotContext context =
            Context("R01", current, next);
        Assert.True(
            scheduler.LeaseTable.ReplaceRobotLeases(
                "R02",
                pathRevision: 1,
                Window(next, 0, 100),
                currentTick: 0,
                validUntilTick: 100).Granted);

        scheduler.Schedule(Request(tick: 0, context));
        scheduler.Schedule(Request(tick: 1, context));
        Assert.Equal(1, scheduler.CurrentEffectiveHorizonCells);
        Assert.Equal(1, scheduler.CurrentContendedHorizonStreakTicks);
        Assert.False(scheduler.ContendedHorizonBudgetExhausted);

        scheduler.Schedule(Request(tick: 2, context));
        Assert.Equal(1, scheduler.CurrentEffectiveHorizonCells);
        Assert.Equal(2, scheduler.CurrentContendedHorizonStreakTicks);
        Assert.True(scheduler.ContendedHorizonBudgetExhausted);

        scheduler.Schedule(Request(tick: 3, context));
        Assert.Equal(4, scheduler.CurrentEffectiveHorizonCells);
        Assert.True(scheduler.ContendedHorizonBudgetExhausted);

        scheduler.LeaseTable.RevokeRobot("R02");
        TrafficSchedulingPlan admitted =
            scheduler.Schedule(Request(tick: 4, context));
        Assert.Equal(
            TrafficSchedulingAction.Proceed,
            Decision(admitted, "R01").Action);
        Assert.Equal(4, scheduler.CurrentEffectiveHorizonCells);

        scheduler.Schedule(Request(tick: 5, context));
        Assert.Equal(4, scheduler.CurrentEffectiveHorizonCells);
        Assert.Equal(0, scheduler.CurrentContendedHorizonStreakTicks);
        Assert.False(scheduler.ContendedHorizonBudgetExhausted);
    }

    [Fact]
    public void Scheduler_ContentionHorizonCooldownBlocksRepeatedShrink()
    {
        var scheduler = new PersistentTimeWindowTrafficScheduler(
            new SequentialTrafficScheduler(),
            new TimeWindowLeaseOptions(
                HorizonCells: 4,
                SafetyBufferTicks: 0,
                ValidityTicks: 100,
                EnableContentionAdaptiveHorizon: true,
                ContendedHorizonCells: 1,
                ContendedHorizonCooldownTicks: 3));
        GridPosition current = new(0, 0);
        GridPosition next = new(0, 1);
        TrafficSchedulingRobotContext context =
            Context("R01", current, next);
        Assert.True(
            scheduler.LeaseTable.ReplaceRobotLeases(
                "R02",
                pathRevision: 1,
                Window(next, 0, 100),
                currentTick: 0,
                validUntilTick: 100).Granted);
        scheduler.Schedule(Request(tick: 0, context));
        scheduler.Schedule(Request(tick: 1, context));
        Assert.Equal(1, scheduler.CurrentEffectiveHorizonCells);
        Assert.Equal(1, scheduler.ContendedHorizonTickCount);

        scheduler.LeaseTable.RevokeRobot("R02");
        scheduler.Schedule(Request(tick: 2, context));
        Assert.Equal(1, scheduler.CurrentEffectiveHorizonCells);
        scheduler.Schedule(Request(tick: 3, context));
        Assert.Equal(4, scheduler.CurrentEffectiveHorizonCells);
        Assert.Equal(3, scheduler.CurrentContendedHorizonCooldownTicks);

        scheduler.LeaseTable.RevokeRobot("R01");
        Assert.True(
            scheduler.LeaseTable.ReplaceRobotLeases(
                "R02",
                pathRevision: 1,
                Window(next, 4, 100),
                currentTick: 4,
                validUntilTick: 100).Granted);
        for (int tick = 4; tick <= 6; tick++)
        {
            scheduler.Schedule(Request(tick, context));
            Assert.Equal(4, scheduler.CurrentEffectiveHorizonCells);
        }
        Assert.Equal(0, scheduler.CurrentContendedHorizonCooldownTicks);
        Assert.Equal(
            2,
            scheduler.ContendedHorizonCooldownBlockedTickCount);

        scheduler.Schedule(Request(tick: 7, context));
        Assert.Equal(1, scheduler.CurrentEffectiveHorizonCells);
        Assert.Equal(3, scheduler.ContendedHorizonTickCount);
    }

    [Fact]
    public void Scheduler_ShrinksOnlyForStalledRobotWithActiveConflict()
    {
        var scheduler = new PersistentTimeWindowTrafficScheduler(
            new SequentialTrafficScheduler(),
            new TimeWindowLeaseOptions(
                HorizonCells: 4,
                SafetyBufferTicks: 0,
                ValidityTicks: 100,
                ContendedHorizonCells: 1,
                EnableProgressDrivenHorizon: true,
                MinProgressStalledConflictRobots: 1));
        GridPosition current = new(0, 0);
        GridPosition next = new(0, 1);
        TrafficSchedulingRobotContext context =
            Context("R01", current, next);
        Assert.True(
            scheduler.LeaseTable.ReplaceRobotLeases(
                "R02",
                pathRevision: 1,
                Window(next, 0, 100),
                currentTick: 0,
                validUntilTick: 100).Granted);

        scheduler.Schedule(Request(tick: 0, context));
        Assert.Equal(4, scheduler.CurrentEffectiveHorizonCells);
        scheduler.Schedule(Request(
            tick: 1,
            Context(
                "R01",
                current,
                next,
                schedulingWaitSinceTick: 0)));
        Assert.Equal(1, scheduler.CurrentEffectiveHorizonCells);
        Assert.Equal(1, scheduler.ProgressDrivenHorizonShrinkCount);

        scheduler.LeaseTable.RevokeRobot("R02");
        scheduler.Schedule(Request(
            tick: 2,
            Context("R01", next, new GridPosition(0, 2))));
        Assert.Equal(4, scheduler.CurrentEffectiveHorizonCells);
        Assert.Equal(1, scheduler.ProgressDrivenHorizonShrinkCount);
    }

    [Fact]
    public void Scheduler_ProgressHorizonRequiresConfiguredConflictDensity()
    {
        var scheduler = new PersistentTimeWindowTrafficScheduler(
            new SequentialTrafficScheduler(),
            new TimeWindowLeaseOptions(
                HorizonCells: 4,
                ValidityTicks: 100,
                ContendedHorizonCells: 1,
                EnableProgressDrivenHorizon: true,
                MinProgressStalledConflictRobots: 2));
        GridPosition aCurrent = new(0, 0);
        GridPosition aNext = new(0, 1);
        GridPosition bCurrent = new(2, 0);
        GridPosition bNext = new(2, 1);
        Assert.True(
            scheduler.LeaseTable.ReplaceRobotLeases(
                "R02",
                pathRevision: 1,
                Window(aNext, 0, 100),
                currentTick: 0,
                validUntilTick: 100).Granted);
        Assert.True(
            scheduler.LeaseTable.ReplaceRobotLeases(
                "R04",
                pathRevision: 1,
                Window(bNext, 0, 100),
                currentTick: 0,
                validUntilTick: 100).Granted);

        scheduler.Schedule(Request(
            tick: 0,
            Context("R01", aCurrent, aNext),
            Context("R03", bCurrent, bNext)));
        Assert.Equal(4, scheduler.CurrentEffectiveHorizonCells);
        Assert.Equal(0, scheduler.ProgressDrivenHorizonShrinkCount);

        scheduler.Schedule(Request(
            tick: 1,
            Context(
                "R01",
                aCurrent,
                aNext,
                schedulingWaitSinceTick: 0),
            Context(
                "R03",
                bCurrent,
                bNext,
                schedulingWaitSinceTick: 0)));
        Assert.Equal(1, scheduler.CurrentEffectiveHorizonCells);
        Assert.Equal(2, scheduler.ProgressDrivenHorizonShrinkCount);
        Assert.Equal(
            2,
            scheduler.MaxProgressStalledConflictRobotsObserved);
    }

    [Fact]
    public void Scheduler_PressureSuspendsLeaseThenReentersWithBoundedWindow()
    {
        var scheduler = new PersistentTimeWindowTrafficScheduler(
            new SequentialTrafficScheduler(),
            new TimeWindowLeaseOptions(
                HorizonCells: 4,
                SafetyBufferTicks: 0,
                ValidityTicks: 100,
                EnablePressureDrivenLeaseSuspension: true,
                MinPressureLeaseDeferredRobots: 1,
                MinPressureLeaseDeferredTicks: 1,
                PressureLeaseSuspensionTicks: 3));
        GridPosition current = new(0, 0);
        GridPosition next = new(0, 1);
        Assert.True(
            scheduler.LeaseTable.ReplaceRobotLeases(
                "R02",
                pathRevision: 1,
                Window(next, 0, 100),
                currentTick: 0,
                validUntilTick: 100).Granted);

        scheduler.Schedule(Request(
            tick: 0,
            Context("R01", current, next)));
        Assert.Equal(0, scheduler.LeaseSuspensionActivationCount);

        scheduler.Schedule(Request(
            tick: 1,
            Context(
                "R01",
                current,
                next,
                schedulingWaitSinceTick: 0)));
        Assert.Equal(1, scheduler.LeaseSuspensionActivationCount);
        Assert.Equal(1, scheduler.CurrentLeaseSuspendedRobotCount);
        Assert.DoesNotContain(
            scheduler.LeaseTable.CaptureLeases(),
            lease => lease.RobotId == "R01");
        Assert.True(scheduler.TryValidateReservation(
            "R01",
            current,
            new[] { current, next },
            pathRevision: 0,
            tick: 1,
            out IReadOnlyList<string> leaseTokens));
        Assert.Empty(leaseTokens);
        Assert.Equal(
            1,
            scheduler.LeaseSuspensionAdmissionBypassCount);
        TimeWindowLeaseRuntimeSnapshot snapshot =
            scheduler.CaptureRuntimeSnapshot();
        Assert.Equal(1, snapshot.CurrentLeaseSuspendedRobotCount);
        Assert.Equal(
            1,
            snapshot.CurrentPressureLeaseDeferredRobotCount);
        Assert.Contains(
            snapshot.Robots,
            robot =>
                robot.RobotId == "R01" &&
                robot.LeaseSuspendedUntilTick == 4);

        scheduler.LeaseTable.RevokeRobot("R02");
        scheduler.Schedule(Request(
            tick: 4,
            Context("R01", current, next)));
        Assert.Equal(1, scheduler.LeaseSuspensionReentryCount);
        Assert.Equal(0, scheduler.CurrentLeaseSuspendedRobotCount);
        Assert.Contains(
            scheduler.LeaseTable.CaptureLeases(),
            lease => lease.RobotId == "R01");
    }

    [Fact]
    public void Scheduler_PressureSuspensionRequiresConfiguredDensity()
    {
        var scheduler = new PersistentTimeWindowTrafficScheduler(
            new SequentialTrafficScheduler(),
            new TimeWindowLeaseOptions(
                HorizonCells: 4,
                SafetyBufferTicks: 0,
                ValidityTicks: 100,
                EnablePressureDrivenLeaseSuspension: true,
                MinPressureLeaseDeferredRobots: 3,
                MinPressureLeaseDeferredTicks: 1,
                PressureLeaseSuspensionTicks: 10));
        GridPosition aCurrent = new(0, 0);
        GridPosition aNext = new(0, 1);
        GridPosition bCurrent = new(2, 0);
        GridPosition bNext = new(2, 1);
        Assert.True(scheduler.LeaseTable.ReplaceRobotLeases(
            "R02",
            pathRevision: 1,
            Window(aNext, 0, 100),
            currentTick: 0,
            validUntilTick: 100).Granted);
        Assert.True(scheduler.LeaseTable.ReplaceRobotLeases(
            "R04",
            pathRevision: 1,
            Window(bNext, 0, 100),
            currentTick: 0,
            validUntilTick: 100).Granted);

        scheduler.Schedule(Request(
            tick: 0,
            Context("R01", aCurrent, aNext),
            Context("R03", bCurrent, bNext)));
        scheduler.Schedule(Request(
            tick: 1,
            Context(
                "R01",
                aCurrent,
                aNext,
                schedulingWaitSinceTick: 0),
            Context(
                "R03",
                bCurrent,
                bNext,
                schedulingWaitSinceTick: 0)));

        Assert.Equal(0, scheduler.LeaseSuspensionActivationCount);
        Assert.Equal(
            2,
            scheduler.MaxPressureLeaseDeferredRobotsObserved);
    }

    [Fact]
    public void Scheduler_PressureSuspensionRollsBackAfterNoProgress()
    {
        var scheduler = new PersistentTimeWindowTrafficScheduler(
            new SequentialTrafficScheduler(),
            new TimeWindowLeaseOptions(
                HorizonCells: 4,
                SafetyBufferTicks: 0,
                ValidityTicks: 100,
                EnablePressureDrivenLeaseSuspension: true,
                MinPressureLeaseDeferredRobots: 1,
                MinPressureLeaseDeferredTicks: 1,
                PressureLeaseSuspensionTicks: 10,
                PressureLeaseSuspensionProbeTicks: 2));
        GridPosition current = new(0, 0);
        GridPosition next = new(0, 1);
        Assert.True(scheduler.LeaseTable.ReplaceRobotLeases(
            "R02",
            pathRevision: 1,
            Window(next, 0, 100),
            currentTick: 0,
            validUntilTick: 100).Granted);

        scheduler.Schedule(Request(
            tick: 0,
            Context("R01", current, next)));
        scheduler.Schedule(Request(
            tick: 1,
            Context(
                "R01",
                current,
                next,
                schedulingWaitSinceTick: 0)));
        Assert.Equal(1, scheduler.CurrentLeaseSuspendedRobotCount);

        scheduler.Schedule(Request(
            tick: 2,
            Context(
                "R01",
                current,
                next,
                schedulingWaitSinceTick: 0)));
        Assert.Equal(1, scheduler.CurrentLeaseSuspendedRobotCount);
        Assert.Equal(0, scheduler.LeaseSuspensionEarlyReentryCount);

        scheduler.Schedule(Request(
            tick: 3,
            Context(
                "R01",
                current,
                next,
                schedulingWaitSinceTick: 0)));
        Assert.Equal(0, scheduler.CurrentLeaseSuspendedRobotCount);
        Assert.Equal(1, scheduler.LeaseSuspensionEarlyReentryCount);
        Assert.Equal(1, scheduler.LeaseSuspensionReentryCount);
        Assert.Equal(
            1,
            scheduler.CaptureRuntimeSnapshot()
                .LeaseSuspensionEarlyReentryCount);
    }

    [Fact]
    public void Scheduler_AdmitsPathInstalledAfterMainScheduleInSameTick()
    {
        GridPosition[] route =
        {
            new(0, 0),
            new(0, 1),
        };
        var scheduler = new PersistentTimeWindowTrafficScheduler(
            new SequentialTrafficScheduler(),
            new TimeWindowLeaseOptions(
                HorizonCells: 1,
                SafetyBufferTicks: 0,
                ValidityTicks: 10));
        var beforeInstall = new TrafficSchedulingRobotContext(
            "R01",
            route[0],
            isTrafficDecisionCandidate: true,
            hasActivePath: false,
            needsReservationRequest: false,
            requestedSegment: null,
            heldCells: new[] { route[0] },
            schedulingWaitSinceTick: -1,
            taskPriority: 1,
            remainingPathCellCount: 0,
            pathRevision: 0);
        scheduler.Schedule(Request(tick: 0, beforeInstall));
        Assert.Empty(scheduler.LeaseTable.CaptureLeases());

        TrafficSchedulingDecision decision =
            scheduler.AdmitInstalledPath(
                Context("R01", route[0], route[1]),
                tick: 0,
                new Dictionary<string, int>
                {
                    ["R01"] = 0,
                });

        Assert.Equal(
            TrafficSchedulingAction.Proceed,
            decision.Action);
        Assert.Equal(
            "time-window-lease-admitted",
            decision.Reason);
        TimeWindowLease lease = Assert.Single(
            scheduler.LeaseTable.CaptureLeases());
        Assert.Equal(route[1], lease.Cell);
        Assert.Equal(1, lease.PathRevision);
    }

    [Fact]
    public void WaitingAge_ExtendsAdaptiveTailOfLeaseWindow()
    {
        var scheduler = new PersistentTimeWindowTrafficScheduler(
            new SequentialTrafficScheduler(),
            new TimeWindowLeaseOptions(
                HorizonCells: 1,
                SafetyBufferTicks: 0,
                ValidityTicks: 100,
                AdaptiveTailDivisor: 2,
                MaxAdaptiveTailTicks: 120));
        TrafficSchedulingRobotContext context = Context(
            "R01",
            new GridPosition(0, 0),
            new GridPosition(1, 0),
            schedulingWaitSinceTick: 1);

        scheduler.Schedule(Request(tick: 101, context));

        TimeWindowLease lease = Assert.Single(
            scheduler.LeaseTable.CaptureLeases());
        // start=106, base=5, adaptive waiting tail=min(120, 100/2)=50
        Assert.Equal(161, lease.EndTick);
    }

    [Fact]
    public void AutomaticReservation_WithoutLeaseIsRejectedBeforeTrafficMutation()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        var scheduler = new PersistentTimeWindowTrafficScheduler(
            new SequentialTrafficScheduler(),
            new TimeWindowLeaseOptions(
                HorizonCells: 1,
                SafetyBufferTicks: 0,
                ValidityTicks: 10));
        var controller = new PathExecutionController(
            map,
            new DefaultPathExecutionPlanner(),
            timeWindowLeaseValidator: scheduler);
        var traffic = new TrafficController(new IntersectionMap(map));
        GridPosition[] route =
        {
            new(5, 5),
            new(5, 6),
        };
        controller.State.Accept(route);
        long trafficRevision = traffic.Revision;

        SegmentReservationAttempt attempt =
            controller.TryReserveNextSegment(
                "R01",
                traffic,
                reservationWindowCells: 0,
                tick: 0);

        Assert.False(attempt.IsGranted);
        Assert.Equal(
            ReservationOutcome.RejectedByTimeWindowLease,
            attempt.Result.Outcome);
        Assert.Empty(traffic.GetHeldCells("R01"));
        Assert.Equal(trafficRevision, traffic.Revision);
        Assert.Equal(
            PathExecutionSegmentPhase.Unrequested,
            controller.State.SegmentPhase);
        Assert.False(controller.TryGetWaiting(out _));
        Assert.False(controller.TryGetBlockedCell(out _));
        Assert.Equal(1, scheduler.ReservationGateRejectionCount);
        Assert.Equal(
            1,
            scheduler.CaptureRuntimeSnapshot()
                .ReservationGateRejectionCount);
    }

    [Fact]
    public void AutomaticReservation_BindsMatchedLeaseTokenToTrafficGrant()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        var scheduler = new PersistentTimeWindowTrafficScheduler(
            new SequentialTrafficScheduler(),
            new TimeWindowLeaseOptions(
                HorizonCells: 1,
                SafetyBufferTicks: 0,
                ValidityTicks: 20));
        var controller = new PathExecutionController(
            map,
            new DefaultPathExecutionPlanner(),
            timeWindowLeaseValidator: scheduler);
        var traffic = new TrafficController(new IntersectionMap(map));
        GridPosition[] route =
        {
            new(5, 5),
            new(5, 6),
        };
        scheduler.Schedule(Request(
            tick: 0,
            Context("R01", route[0], route[1])));
        TimeWindowLease lease = Assert.Single(
            scheduler.LeaseTable.CaptureLeases());
        controller.State.Accept(route);

        SegmentReservationAttempt attempt =
            controller.TryReserveNextSegment(
                "R01",
                traffic,
                reservationWindowCells: 0,
                tick: 0);

        Assert.True(attempt.IsGranted);
        Assert.Equal(
            lease.Token,
            Assert.Single(attempt.Result.LeaseTokens!));
        Assert.Equal(route, traffic.GetHeldCells("R01"));
        Assert.Equal(0, scheduler.ReservationGateRejectionCount);
    }

    [Fact]
    public void AutomaticReservation_RejectsExpiredOrConsumedLease()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        var scheduler = new PersistentTimeWindowTrafficScheduler(
            new SequentialTrafficScheduler());
        var controller = new PathExecutionController(
            map,
            new DefaultPathExecutionPlanner(),
            timeWindowLeaseValidator: scheduler);
        var traffic = new TrafficController(new IntersectionMap(map));
        GridPosition[] route =
        {
            new(5, 5),
            new(5, 6),
        };
        Assert.True(
            scheduler.LeaseTable.ReplaceRobotLeases(
                "R01",
                pathRevision: 1,
                Window(route[1], 1, 5),
                currentTick: 0,
                validUntilTick: 2).Granted);
        controller.State.Accept(route);

        SegmentReservationAttempt attempt =
            controller.TryReserveNextSegment(
                "R01",
                traffic,
                reservationWindowCells: 0,
                tick: 3);

        Assert.Equal(
            ReservationOutcome.RejectedByTimeWindowLease,
            attempt.Result.Outcome);
        Assert.Empty(traffic.GetHeldCells("R01"));

        var consumedScheduler = new PersistentTimeWindowTrafficScheduler(
            new SequentialTrafficScheduler());
        var consumedController = new PathExecutionController(
            map,
            new DefaultPathExecutionPlanner(),
            timeWindowLeaseValidator: consumedScheduler);
        var consumedTraffic =
            new TrafficController(new IntersectionMap(map));
        Assert.True(
            consumedScheduler.LeaseTable.ReplaceRobotLeases(
                "R01",
                pathRevision: 1,
                Window(route[1], 0, 10),
                currentTick: 0,
                validUntilTick: 10).Granted);
        Assert.Equal(
            1,
            consumedScheduler.LeaseTable.TryConsume(
                "R01",
                route[1],
                tick: 0));
        consumedController.State.Accept(route);

        SegmentReservationAttempt consumedAttempt =
            consumedController.TryReserveNextSegment(
                "R01",
                consumedTraffic,
                reservationWindowCells: 0,
                tick: 0);

        Assert.Equal(
            ReservationOutcome.RejectedByTimeWindowLease,
            consumedAttempt.Result.Outcome);
        Assert.Empty(consumedTraffic.GetHeldCells("R01"));
    }

    [Fact]
    public void AutomaticReservation_RejectsLeaseFromOldPathRevision()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        var scheduler = new PersistentTimeWindowTrafficScheduler(
            new SequentialTrafficScheduler());
        var controller = new PathExecutionController(
            map,
            new DefaultPathExecutionPlanner(),
            timeWindowLeaseValidator: scheduler);
        var traffic = new TrafficController(new IntersectionMap(map));
        GridPosition[] route =
        {
            new(5, 5),
            new(5, 6),
        };
        Assert.True(
            scheduler.LeaseTable.ReplaceRobotLeases(
                "R01",
                pathRevision: 1,
                Window(route[1], 1, 10),
                currentTick: 0,
                validUntilTick: 10).Granted);
        controller.State.Accept(route);
        controller.State.Accept(route);

        SegmentReservationAttempt attempt =
            controller.TryReserveNextSegment(
                "R01",
                traffic,
                reservationWindowCells: 0,
                tick: 0);

        Assert.Equal(
            ReservationOutcome.RejectedByTimeWindowLease,
            attempt.Result.Outcome);
        Assert.Empty(traffic.GetHeldCells("R01"));
    }

    [Fact]
    public void ManualStep_DoesNotRequireAutomaticTimeWindowLease()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        var scheduler = new PersistentTimeWindowTrafficScheduler(
            new SequentialTrafficScheduler());
        var controller = new PathExecutionController(
            map,
            new DefaultPathExecutionPlanner(),
            timeWindowLeaseValidator: scheduler);
        var traffic = new TrafficController(new IntersectionMap(map));
        var current = new GridPosition(5, 5);
        var next = new GridPosition(5, 6);
        WorldPosition center = map.GetCellCenter(current);
        var pose = new Pose2D(center.XMeters, center.YMeters, 0.0);
        Assert.True(
            traffic.TryReserve("R01", new[] { current }).IsGranted);

        bool accepted = controller.TryReserveManualStep(
            "R01",
            pose,
            current,
            distanceMeters: map.CellSizeMeters,
            traffic,
            out string? blockingRobotId);

        Assert.True(accepted);
        Assert.Null(blockingRobotId);
        Assert.Equal(
            new[] { current, next },
            traffic.GetHeldCells("R01").ToArray());
        Assert.Equal(0, scheduler.ReservationGateRejectionCount);
    }

    [Fact]
    public void SortingScenario_CanEnableLeaseSchedulerAndRunTasks()
    {
        using SortingScenario scenario =
            ScenarioCompositionRoot.CreateSortingScenario(
                ShowcaseVenue.Default,
                robotCount: 4,
                SortingScenario.DefaultAccelerationMps2,
                SortingScenario.DefaultAngularSpeedDegPerSec,
                AlgorithmProfile.SortingApplicationDefault,
                scenarioTuning: new ScenarioTuningOptions(
                    EnableTimeWindowLease: true,
                    TimeWindowLease: new TimeWindowLeaseOptions(
                        HorizonCells: 3,
                        ValidityTicks: 5)));
        scenario.ConfigureAutoIssue(false);
        scenario.Dispatcher.CreateTask(
            scenario.Stations.GetByKind(StationKind.Pickup)[0].Id,
            scenario.Stations.GetByKind(StationKind.Drop)[0].Id,
            0.0);

        for (int tick = 0; tick < 120; tick++)
        {
            scenario.Step();
        }

        Assert.NotNull(scenario.TimeWindowLeaseScheduler);
        Assert.NotEmpty(
            scenario.TimeWindowLeaseScheduler!.LeaseTable
                .CaptureLeases());
        SortingRuntimeSnapshot runtime =
            scenario.CaptureRuntimeSnapshot(version: 1);
        Assert.True(runtime.TimeWindowLeases?.Enabled);
        Assert.True(runtime.TimeWindowLeases?.ActiveLeaseCount > 0);
        Assert.True(runtime.TimeWindowLeases?.ConsumedCount > 0);
        Assert.NotNull(runtime.ObservedEtaDelays);
        Assert.Contains(
            runtime.ObservedEtaDelays!.Robots,
            robot => robot.SampleCount > 0);
        Assert.True(
            scenario.Dispatcher.Tasks[0].State is
                RobotSim.Core.Tasks.TaskState.ToPickup or
                RobotSim.Core.Tasks.TaskState.Picking or
                RobotSim.Core.Tasks.TaskState.ToDrop);
    }

    [Fact]
    public void VenueRecommendation_DefaultsOffAndRequiresExplicitOverride()
    {
        using SortingScenario scenario =
            ScenarioCompositionRoot.CreateSortingScenario(
                ShowcaseVenue.Default,
                robotCount: 30,
                SortingScenario.DefaultAccelerationMps2,
                SortingScenario.DefaultAngularSpeedDegPerSec,
                AlgorithmProfile.SortingApplicationDefault);

        Assert.Null(scenario.TimeWindowLeaseScheduler);
        ShowcaseVenue warehouseA = ShowcaseVenue.Selectable.Single(
            venue => venue.Id == "warehouse-a");
        ShowcaseVenue warehouseB = ShowcaseVenue.Selectable.Single(
            venue => venue.Id == "warehouse-b");
        ShowcaseVenue warehouseC = ShowcaseVenue.Selectable.Single(
            venue => venue.Id == "warehouse-c");
        Assert.False(warehouseA.RecommendsTimeWindowLease);
        Assert.False(warehouseB.RecommendsTimeWindowLease);
        Assert.False(warehouseC.RecommendsTimeWindowLease);
        using SortingScenario explicitlyEnabled =
            ScenarioCompositionRoot.CreateSortingScenario(
                ShowcaseVenue.Default,
                robotCount: 30,
                SortingScenario.DefaultAccelerationMps2,
                SortingScenario.DefaultAngularSpeedDegPerSec,
                AlgorithmProfile.SortingApplicationDefault,
                scenarioTuning: new ScenarioTuningOptions(
                    EnableTimeWindowLease: true));
        Assert.NotNull(explicitlyEnabled.TimeWindowLeaseScheduler);
        Assert.True(
            explicitlyEnabled.TimeWindowLeaseScheduler!.Options
                .EnableProgressDrivenHorizon);
        Assert.Equal(
            3,
            explicitlyEnabled.TimeWindowLeaseScheduler.Options
                .MinProgressStalledConflictRobots);
        Assert.True(
            explicitlyEnabled.TimeWindowLeaseScheduler.Options
                .EnableRecoveryCircuitBreaker);
        Assert.Equal(
            2,
            explicitlyEnabled.TimeWindowLeaseScheduler.Options
                .RecoveryCircuitBreakerAttemptThreshold);
        Assert.Equal(
            480,
            explicitlyEnabled.TimeWindowLeaseScheduler.Options
                .RecoveryCircuitBreakerHoldTicks);
        using SortingScenario explicitlyDisabled =
            ScenarioCompositionRoot.CreateSortingScenario(
                ShowcaseVenue.Default,
                robotCount: 30,
                SortingScenario.DefaultAccelerationMps2,
                SortingScenario.DefaultAngularSpeedDegPerSec,
                AlgorithmProfile.SortingApplicationDefault,
                scenarioTuning: new ScenarioTuningOptions(
                    EnableTimeWindowLease: false));
        Assert.Null(explicitlyDisabled.TimeWindowLeaseScheduler);
        using SortingScenario warehouseDefault =
            ScenarioCompositionRoot.CreateSortingScenario(
                warehouseC,
                robotCount: 4,
                SortingScenario.DefaultAccelerationMps2,
                SortingScenario.DefaultAngularSpeedDegPerSec,
                AlgorithmProfile.SortingApplicationDefault);
        Assert.Null(warehouseDefault.TimeWindowLeaseScheduler);
        using SortingScenario warehouseOverride =
            ScenarioCompositionRoot.CreateSortingScenario(
                warehouseC,
                robotCount: 4,
                SortingScenario.DefaultAccelerationMps2,
                SortingScenario.DefaultAngularSpeedDegPerSec,
                AlgorithmProfile.SortingApplicationDefault,
                scenarioTuning: new ScenarioTuningOptions(
                    EnableTimeWindowLease: true));
        Assert.NotNull(warehouseOverride.TimeWindowLeaseScheduler);
        Assert.False(
            TimeWindowLeaseOptions.Default
                .EnableFarConflictPrefixAdmission);
        Assert.False(
            TimeWindowLeaseOptions.Default
                .EnableSelectivePriorityPreemption);
        Assert.False(
            TimeWindowLeaseOptions.Default
                .EnableAdaptiveLeaseConflictResolution);
        Assert.False(
            TimeWindowLeaseOptions.Default
                .EnableConflictAwareRerouting);
        Assert.Equal(
            1,
            TimeWindowLeaseOptions.Default
                .MaxConflictReroutesPerGoal);
        Assert.False(
            TimeWindowLeaseOptions.Default
                .EnableInitialLeaseAwareRouteSelection);
        Assert.False(
            TimeWindowLeaseOptions.Default
                .EnableJointLeaseAwareRouteSelection);
        Assert.Equal(
            6,
            TimeWindowLeaseOptions.Default
                .MaxJointLeaseRouteRobots);
        Assert.False(
            TimeWindowLeaseOptions.Default
                .EnableContentionAdaptiveHorizon);
        Assert.Equal(
            1,
            TimeWindowLeaseOptions.Default
                .ContendedHorizonCells);
        Assert.Equal(
            0,
            TimeWindowLeaseOptions.Default
                .MaxContendedHorizonTicks);
        Assert.Equal(
            0,
            TimeWindowLeaseOptions.Default
                .ContendedHorizonCooldownTicks);
        Assert.False(
            TimeWindowLeaseOptions.Default
                .EnableProgressDrivenHorizon);
        Assert.Equal(
            3,
            TimeWindowLeaseOptions.Default
                .MinProgressStalledConflictRobots);
        Assert.False(
            TimeWindowLeaseOptions.Default
                .EnablePressureDrivenLeaseSuspension);
        Assert.Equal(
            3,
            TimeWindowLeaseOptions.Default
                .MinPressureLeaseDeferredRobots);
        Assert.Equal(
            1,
            TimeWindowLeaseOptions.Default
                .MinPressureLeaseDeferredTicks);
        Assert.Equal(
            100,
            TimeWindowLeaseOptions.Default
                .PressureLeaseSuspensionTicks);
        Assert.Equal(
            0,
            TimeWindowLeaseOptions.Default
                .PressureLeaseSuspensionProbeTicks);
        Assert.True(
            TimeWindowLeaseOptions.Recommended
                .EnableProgressDrivenHorizon);
        Assert.Equal(
            3,
            TimeWindowLeaseOptions.Recommended
                .MinProgressStalledConflictRobots);
        Assert.True(
            TimeWindowLeaseOptions.Recommended
                .EnableRecoveryCircuitBreaker);
        Assert.Equal(
            2,
            TimeWindowLeaseOptions.Recommended
                .RecoveryCircuitBreakerAttemptThreshold);
        Assert.Equal(
            480,
            TimeWindowLeaseOptions.Recommended
                .RecoveryCircuitBreakerHoldTicks);
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new TimeWindowLeaseOptions(HorizonCells: 0).Validate());
    }

    [Fact]
    public void FleetScaleRecommendation_DefaultsOffAndExplicitOverrideWins()
    {
        using SortingScenario recommendedRange =
            ScenarioCompositionRoot.CreateSortingScenario(
                ShowcaseVenue.Default,
                robotCount: 30,
                SortingScenario.DefaultAccelerationMps2,
                SortingScenario.DefaultAngularSpeedDegPerSec,
                AlgorithmProfile.SortingApplicationDefault);
        using SortingScenario aboveRecommendedRange =
            ScenarioCompositionRoot.CreateSortingScenario(
                ShowcaseVenue.Default,
                robotCount: 40,
                SortingScenario.DefaultAccelerationMps2,
                SortingScenario.DefaultAngularSpeedDegPerSec,
                AlgorithmProfile.SortingApplicationDefault);
        using SortingScenario explicitEnable =
            ScenarioCompositionRoot.CreateSortingScenario(
                ShowcaseVenue.Default,
                robotCount: 40,
                SortingScenario.DefaultAccelerationMps2,
                SortingScenario.DefaultAngularSpeedDegPerSec,
                AlgorithmProfile.SortingApplicationDefault,
                scenarioTuning: new ScenarioTuningOptions(
                    EnableTimeWindowLease: true));
        using SortingScenario raisedRecommendationLimit =
            ScenarioCompositionRoot.CreateSortingScenario(
                ShowcaseVenue.Default,
                robotCount: 40,
                SortingScenario.DefaultAccelerationMps2,
                SortingScenario.DefaultAngularSpeedDegPerSec,
                AlgorithmProfile.SortingApplicationDefault,
                scenarioTuning: new ScenarioTuningOptions(
                    RecommendedTimeWindowLeaseMaxRobotCount: 40));
        using SortingScenario disabledRecommendation =
            ScenarioCompositionRoot.CreateSortingScenario(
                ShowcaseVenue.Default,
                robotCount: 20,
                SortingScenario.DefaultAccelerationMps2,
                SortingScenario.DefaultAngularSpeedDegPerSec,
                AlgorithmProfile.SortingApplicationDefault,
                scenarioTuning: new ScenarioTuningOptions(
                    RecommendedTimeWindowLeaseMaxRobotCount: 0));

        Assert.Null(recommendedRange.TimeWindowLeaseScheduler);
        Assert.Null(aboveRecommendedRange.TimeWindowLeaseScheduler);
        Assert.NotNull(explicitEnable.TimeWindowLeaseScheduler);
        Assert.Null(raisedRecommendationLimit.TimeWindowLeaseScheduler);
        Assert.Null(disabledRecommendation.TimeWindowLeaseScheduler);
    }

    [Fact]
    public void SortingScenario_ExplicitLeaseEnableUsesRecommendedProfile()
    {
        using SortingScenario scenario =
            ScenarioCompositionRoot.CreateSortingScenario(
                ShowcaseVenue.Default,
                robotCount: 4,
                SortingScenario.DefaultAccelerationMps2,
                SortingScenario.DefaultAngularSpeedDegPerSec,
                AlgorithmProfile.SortingApplicationDefault,
                scenarioTuning: new ScenarioTuningOptions(
                    EnableTimeWindowLease: true));

        Assert.NotNull(scenario.TimeWindowLeaseScheduler);
        Assert.True(
            scenario.TimeWindowLeaseScheduler!.Options
                .EnableProgressDrivenHorizon);
        Assert.Equal(
            3,
            scenario.TimeWindowLeaseScheduler.Options
                .MinProgressStalledConflictRobots);
    }

    [Fact]
    public void ExecutionCheckpoint_RestoresLeaseTokensAndVersions()
    {
        using SortingScenario scenario =
            ScenarioCompositionRoot.CreateSortingScenario(
                ShowcaseVenue.Default,
                robotCount: 4,
                SortingScenario.DefaultAccelerationMps2,
                SortingScenario.DefaultAngularSpeedDegPerSec,
                AlgorithmProfile.SortingApplicationDefault,
                scenarioTuning: new ScenarioTuningOptions(
                    EnableTimeWindowLease: true));
        scenario.ConfigureAutoIssue(false);
        scenario.Dispatcher.CreateTask(
            scenario.Stations.GetByKind(StationKind.Pickup)[0].Id,
            scenario.Stations.GetByKind(StationKind.Drop)[0].Id,
            0.0);
        for (int tick = 0; tick < 100; tick++)
        {
            scenario.Step();
        }

        FleetExecutionCheckpoint checkpoint =
            scenario.Fleet.CaptureExecutionCheckpoint();
        TimeWindowLease[] expected = Assert.IsType<
                TimeWindowLeaseCheckpoint>(
                checkpoint.TimeWindowLeases)
            .Leases.ToArray();
        Assert.NotEmpty(expected);
        TaskRepositoryExecutionCheckpoint document =
            TaskRepositoryExecutionCheckpoint.Capture(checkpoint);
        FleetExecutionCheckpoint restored =
            document.RestoreRuntime();
        scenario.TimeWindowLeaseScheduler!.RestoreCheckpoint(
            restored.TimeWindowLeases!);

        TimeWindowLease[] actual =
            scenario.TimeWindowLeaseScheduler.LeaseTable
                .CaptureLeases()
                .ToArray();
        Assert.Equal(expected.Length, actual.Length);
        Assert.All(
            expected,
            lease => Assert.Contains(
                actual,
                candidate =>
                    candidate.Token == lease.Token &&
                    candidate.Version == lease.Version &&
                    candidate.PathRevision == lease.PathRevision));
    }

    private static IReadOnlyList<TimeWindowLeaseWindow> Window(
        GridPosition cell,
        long start,
        long end) =>
        new[] { new TimeWindowLeaseWindow(cell, start, end) };

    private static PersistentTimeWindowTrafficScheduler
        CreateAdaptiveLeaseScheduler() =>
        new(
            new SequentialTrafficScheduler(),
            new TimeWindowLeaseOptions(
                HorizonCells: 2,
                SafetyBufferTicks: 0,
                ValidityTicks: 100,
                EnableAdaptiveLeaseConflictResolution: true));

    private static void SeedNearConflict(
        PersistentTimeWindowTrafficScheduler scheduler,
        GridPosition conflictCell,
        GridPosition nonConflictCell)
    {
        Assert.True(
            scheduler.LeaseTable.ReplaceRobotLeases(
                "R02",
                pathRevision: 1,
                new[]
                {
                    new TimeWindowLeaseWindow(
                        nonConflictCell,
                        0,
                        100),
                    new TimeWindowLeaseWindow(
                        conflictCell,
                        0,
                        100),
                },
                currentTick: 0,
                validUntilTick: 100).Granted);
    }

    private static TrafficSchedulingRobotContext
        HighPriorityContext(
            GridPosition[] path,
            long schedulingWaitSinceTick = -1) =>
        new(
            "R01",
            path[0],
            isTrafficDecisionCandidate: true,
            hasActivePath: true,
            needsReservationRequest: true,
            requestedSegment: new[] { path[0], path[1] },
            heldCells: new[] { path[0] },
            schedulingWaitSinceTick,
            taskPriority: 9,
            remainingPathCellCount: path.Length - 1,
            remainingPathCells: path,
            estimatedTicksPerCell: 5,
            pathRevision: 1);

    private static TrafficSchedulingRequest Request(
        long tick,
        params TrafficSchedulingRobotContext[] robots) =>
        new(tick, robots, "test-map", trafficRevision: tick);

    private static TrafficSchedulingRobotContext Context(
        string robotId,
        GridPosition current,
        GridPosition next,
        int taskPriority = 1,
        IReadOnlyList<TrafficCellTimeEstimate>? timeEstimates = null,
        long schedulingWaitSinceTick = -1,
        int recoveryAttempts = 0) =>
        new(
            robotId,
            current,
            isTrafficDecisionCandidate: true,
            hasActivePath: true,
            needsReservationRequest: true,
            requestedSegment: new[] { current, next },
            heldCells: new[] { current },
            schedulingWaitSinceTick,
            taskPriority,
            remainingPathCellCount: 1,
            remainingPathCells: new[] { current, next },
            estimatedTicksPerCell: 5,
            pathRevision: 1,
            cellTimeEstimates: timeEstimates,
            recoveryAttempts: recoveryAttempts);

    private static TrafficSchedulingDecision Decision(
        TrafficSchedulingPlan plan,
        string robotId) =>
        plan.Decisions.Single(decision =>
            decision.RobotId == robotId);
}
