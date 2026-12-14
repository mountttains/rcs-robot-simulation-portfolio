using RobotSim.Core.Algorithms;
using RobotSim.Core.Map;
using RobotSim.Core.Pathfinding;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;
using RobotSim.Core.Sites;

namespace RobotSim.Core.Tests;

public sealed class RealtimeEtaShadowTests
{
    [Fact]
    public void Observe_CreatesBoundedVersionedPredictionWithP95UpperBound()
    {
        var map = new GridMap(30, 30, 0.55);
        var tracker = new RealtimeEtaShadowTracker(
            map,
            new RealtimeEtaShadowOptions(
                HorizonCells: 4,
                ValidityTicks: 5,
                SafetyBufferTicks: 2,
                BaseUncertaintyTicks: 0,
                WaitingUncertaintyDivisor: 0,
                BlockedOrRecoveryUncertaintyTicks: 0,
                MaxUncertaintyTicks: 20));

        tracker.Observe(
            new[] { CreateContext(map, tick: 10) },
            trafficRevision: 3,
            planRevision: 7);

        Assert.True(tracker.TryGetUsable(
            "R01",
            currentTick: 12,
            out RealtimeEtaPrediction prediction));
        Assert.Equal(1, prediction.PredictionVersion);
        Assert.Equal(3, prediction.BasedOnTrafficRevision);
        Assert.Equal(7, prediction.BasedOnPlanRevision);
        Assert.Equal(new GridPosition(5, 9), prediction.TargetCell);
        Assert.Equal(4, prediction.HorizonCells);
        Assert.Equal(6, prediction.RemainingCells);
        Assert.True(prediction.IdealEtaTicks > 0);
        Assert.Equal(prediction.IdealEtaTicks, prediction.LowerBoundTicks);
        Assert.Equal(
            prediction.IdealEtaTicks + 2,
            prediction.P95UpperBoundTicks);
        Assert.Equal(15, prediction.ValidUntilTick);
        Assert.Equal(
            RealtimeEtaPredictionStatus.Valid,
            prediction.GetStatus(12));
        Assert.Equal(
            RealtimeEtaPredictionStatus.Expired,
            prediction.GetStatus(16));
    }

    [Fact]
    public void UnchangedObservationWithinValidity_DoesNotIncrementVersion()
    {
        var map = new GridMap(30, 30, 0.55);
        var tracker = new RealtimeEtaShadowTracker(map);
        FleetArrivalPredictionContext context = CreateContext(map, tick: 10);

        tracker.Observe(new[] { context }, 3, 7);
        tracker.Observe(new[] { context }, 3, 7);

        RealtimeEtaPrediction prediction =
            tracker.CaptureCurrent()["R01"];
        RealtimeEtaShadowDiagnostics diagnostics =
            tracker.CaptureDiagnostics();
        Assert.Equal(1, prediction.PredictionVersion);
        Assert.Equal(1, diagnostics.RefreshCount);
        Assert.Equal(1, diagnostics.StableObservationCount);
    }

    [Fact]
    public void ExpiredAndPathChanged_RefreshIncrementsVersionWithReason()
    {
        var map = new GridMap(30, 30, 0.55);
        var tracker = new RealtimeEtaShadowTracker(
            map,
            new RealtimeEtaShadowOptions(ValidityTicks: 5));
        FleetArrivalPredictionContext first = CreateContext(map, tick: 10);
        tracker.Observe(new[] { first }, 3, 7);

        tracker.Observe(
            new[] { CreateContext(map, tick: 16) },
            3,
            7);
        RealtimeEtaPrediction expired = tracker.CaptureCurrent()["R01"];

        Assert.Equal(2, expired.PredictionVersion);
        Assert.Equal(
            RealtimeEtaInvalidationReason.Expired,
            expired.RefreshReason);

        FleetArrivalPredictionContext changed = CreateContext(
            map,
            tick: 17,
            pathRevision: 2);
        tracker.Observe(new[] { changed }, 3, 7);
        RealtimeEtaPrediction replanned = tracker.CaptureCurrent()["R01"];

        Assert.Equal(3, replanned.PredictionVersion);
        Assert.Equal(
            RealtimeEtaInvalidationReason.PathChanged,
            replanned.RefreshReason);
    }

    [Fact]
    public void WaitingAndTrafficRevision_InvalidateAndWidenUncertainty()
    {
        var map = new GridMap(30, 30, 0.55);
        var tracker = new RealtimeEtaShadowTracker(
            map,
            new RealtimeEtaShadowOptions(
                BaseUncertaintyTicks: 0,
                WaitingUncertaintyDivisor: 2,
                BlockedOrRecoveryUncertaintyTicks: 0,
                MaxUncertaintyTicks: 100));
        FleetArrivalPredictionContext moving = CreateContext(map, tick: 100);
        tracker.Observe(new[] { moving }, 3, 7);
        long narrowUpper = tracker.CaptureCurrent()["R01"]
            .P95UpperBoundTicks;

        FleetArrivalPredictionContext waiting = CreateContext(
            map,
            tick: 101,
            waitingSinceTick: 1,
            waitingForRobotId: "R02",
            blockedCell: new GridPosition(5, 6),
            state: DispatchState.Waiting);
        tracker.Observe(new[] { waiting }, 3, 7);
        RealtimeEtaPrediction waitingPrediction =
            tracker.CaptureCurrent()["R01"];
        Assert.Equal(
            RealtimeEtaInvalidationReason.WaitingDependencyChanged,
            waitingPrediction.RefreshReason);
        Assert.True(
            waitingPrediction.P95UpperBoundTicks >= narrowUpper);

        tracker.Observe(new[] { waiting }, 4, 7);
        RealtimeEtaPrediction trafficChanged =
            tracker.CaptureCurrent()["R01"];
        Assert.Equal(
            RealtimeEtaInvalidationReason.TrafficRevisionChanged,
            trafficChanged.RefreshReason);
        Assert.Equal(4, trafficChanged.BasedOnTrafficRevision);
    }

    [Fact]
    public void Observe_DoesNotMutateFleetOrTrafficState()
    {
        using SortingScenario scenario =
            ScenarioCompositionRoot.CreateSortingScenario(
                ShowcaseVenue.Default,
                robotCount: 4,
                SortingScenario.DefaultAccelerationMps2,
                SortingScenario.DefaultAngularSpeedDegPerSec,
                AlgorithmProfile.SortingApplicationDefault);
        scenario.Dispatcher.CreateTask(
            scenario.Stations.GetByKind(StationKind.Pickup)[0].Id,
            scenario.Stations.GetByKind(StationKind.Drop)[0].Id,
            0.0);
        for (int tick = 0; tick < 40; tick++)
        {
            scenario.Step();
        }

        FleetSnapshot before = scenario.Fleet.GetSnapshot();
        FleetRuntimeMetrics metricsBefore =
            scenario.Fleet.GetRuntimeMetrics();
        long trafficRevision = scenario.Fleet.CurrentTrafficRevision;
        long planRevision = scenario.Fleet.CurrentPlanRevision;
        IReadOnlyList<FleetArrivalPredictionContext> contexts =
            scenario.Fleet.CaptureArrivalPredictionContexts();
        Assert.Contains(
            contexts,
            context => context.ActivePath.Count > 0);
        var readOnlyTracker = new RealtimeEtaShadowTracker(
            scenario.Map);

        readOnlyTracker.Observe(
            contexts,
            trafficRevision,
            planRevision);

        FleetSnapshot after = scenario.Fleet.GetSnapshot();
        Assert.Equal(trafficRevision, scenario.Fleet.CurrentTrafficRevision);
        Assert.Equal(planRevision, scenario.Fleet.CurrentPlanRevision);
        Assert.Equal(metricsBefore, scenario.Fleet.GetRuntimeMetrics());
        Assert.Equal(before.TickCount, after.TickCount);
        Assert.Equal(
            before.Robots.Select(robot => robot.Cell),
            after.Robots.Select(robot => robot.Cell));
        Assert.NotEmpty(readOnlyTracker.CaptureCurrent());
    }

    [Fact]
    public void ObservedDelayTracker_IsPerRobotBoundedAndDecays()
    {
        var options = new RealtimeEtaShadowOptions(
            ObservedDelayGainPercent: 100,
            ObservedDelayDecayPercent: 25,
            MaxObservedDelayTicks: 10);
        var tracker = new ObservedEtaDelayTracker(options);
        var cell = new GridPosition(5, 6);
        tracker.RegisterPrediction(
            "R01",
            cell,
            predictedEntryTick: 10,
            pathRevision: 1);
        tracker.Observe(
            "R01",
            cell,
            currentTick: 50,
            pathRevision: 1);
        Assert.Equal(10, tracker.GetDelayBiasTicks("R01"));
        Assert.Equal(0, tracker.GetDelayBiasTicks("R02"));

        tracker.RegisterPrediction(
            "R01",
            new GridPosition(5, 7),
            predictedEntryTick: 60,
            pathRevision: 1);
        tracker.Observe(
            "R01",
            new GridPosition(5, 7),
            currentTick: 60,
            pathRevision: 1);

        Assert.Equal(7, tracker.GetDelayBiasTicks("R01"));
    }

    [Fact]
    public void ObservedDelayTracker_IgnoresPredictionFromOldPathRevision()
    {
        var tracker = new ObservedEtaDelayTracker(
            RealtimeEtaShadowOptions.Default);
        var cell = new GridPosition(5, 6);
        tracker.RegisterPrediction(
            "R01",
            cell,
            predictedEntryTick: 10,
            pathRevision: 1);

        tracker.Observe(
            "R01",
            cell,
            currentTick: 50,
            pathRevision: 2);

        Assert.Equal(0, tracker.GetDelayBiasTicks("R01"));
    }

    [Fact]
    public void ObservedDelayTracker_AppliesGainOnlyToLongTail()
    {
        var tracker = new ObservedEtaDelayTracker(
            new RealtimeEtaShadowOptions(
                ObservedDelayGainPercent: 100,
                ObservedDelayLowGainPercent: 0,
                ObservedDelayAdaptiveThresholdTicks: 10,
                MaxObservedDelayTicks: 20));
        var first = new GridPosition(5, 6);
        tracker.RegisterPrediction("R01", first, 10, 1);
        tracker.Observe("R01", first, 15, 1);

        Assert.Equal(0, tracker.GetDelayBiasTicks("R01"));

        var second = new GridPosition(5, 7);
        tracker.RegisterPrediction("R01", second, 20, 1);
        tracker.Observe("R01", second, 35, 1);

        Assert.Equal(15, tracker.GetDelayBiasTicks("R01"));
    }

    [Fact]
    public void ObservedDelayByDefaultExpandsOnlyP95UpperBound()
    {
        RealtimeEtaPrediction upperOnly = PredictWithObservedDelay(
            useObservedDelayInIdeal: false);
        RealtimeEtaPrediction idealShifted = PredictWithObservedDelay(
            useObservedDelayInIdeal: true);

        Assert.Equal(100, upperOnly.ObservedDelayBiasTicks);
        Assert.Equal(
            100,
            upperOnly.P95UpperBoundTicks -
            upperOnly.IdealEtaTicks);
        Assert.Equal(
            upperOnly.IdealEtaTicks + 100,
            idealShifted.IdealEtaTicks);
        Assert.Equal(
            idealShifted.IdealEtaTicks,
            idealShifted.P95UpperBoundTicks);
    }

    private static FleetArrivalPredictionContext CreateContext(
        GridMap map,
        long tick,
        long pathRevision = 1,
        long waitingSinceTick = -1,
        string? waitingForRobotId = null,
        GridPosition? blockedCell = null,
        DispatchState state = DispatchState.Executing)
    {
        GridPosition[] path =
        [
            new(5, 5),
            new(5, 6),
            new(5, 7),
            new(5, 8),
            new(5, 9),
            new(5, 10),
        ];
        WorldPosition start = map.GetCellCenter(path[0]);
        return new FleetArrivalPredictionContext(
            tick,
            tick * 0.05,
            0.05,
            "R01",
            new Pose2D(start.XMeters, start.YMeters, 0.0),
            path[0],
            state,
            path[^1],
            ExecutionOutcome: null,
            pathRevision,
            PathIndex: 0,
            path,
            PathExecutionSegmentPhase.Moving,
            HasDeadlockRetreat: false,
            DeadlockRetreatTarget: null,
            waitingSinceTick,
            waitingForRobotId,
            blockedCell,
            new PathMotionParameters(3.0, 2.0, 360.0));
    }

    private static RealtimeEtaPrediction PredictWithObservedDelay(
        bool useObservedDelayInIdeal)
    {
        var map = new GridMap(30, 30, 0.55);
        var tracker = new RealtimeEtaShadowTracker(
            map,
            new RealtimeEtaShadowOptions(
                ValidityTicks: 600,
                SafetyBufferTicks: 0,
                BaseUncertaintyTicks: 0,
                WaitingUncertaintyDivisor: 0,
                BlockedOrRecoveryUncertaintyTicks: 0,
                MaxUncertaintyTicks: 0,
                ObservedDelayGainPercent: 100,
                ObservedDelayAdaptiveThresholdTicks: 0,
                MaxObservedDelayTicks: 100,
                UseObservedDelayInIdealEta:
                    useObservedDelayInIdeal));
        FleetArrivalPredictionContext first =
            CreateContext(map, tick: 10);
        tracker.Observe(new[] { first }, 1, 1);

        GridPosition[] nextPath =
        [
            new(5, 6),
            new(5, 7),
            new(5, 8),
            new(5, 9),
            new(5, 10),
        ];
        WorldPosition nextStart = map.GetCellCenter(nextPath[0]);
        FleetArrivalPredictionContext second = first with
        {
            TickCount = 200,
            SimulatedSeconds = 10.0,
            Pose = new Pose2D(
                nextStart.XMeters,
                nextStart.YMeters,
                0.0),
            CurrentCell = nextPath[0],
            ActivePath = nextPath,
            PathIndex = 0,
        };
        tracker.Observe(new[] { second }, 1, 1);
        return tracker.CaptureCurrent()["R01"];
    }
}
