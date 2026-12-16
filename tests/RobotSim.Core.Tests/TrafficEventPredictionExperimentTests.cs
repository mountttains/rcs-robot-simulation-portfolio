using RobotSim.Core.Dispatch;
using RobotSim.Core.Map;
using RobotSim.Core.Pathfinding;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;
using RobotSim.Core.Sites;
using RobotSim.Core.Tasks;
using RobotSim.Core.Traffic;
using Xunit.Abstractions;

namespace RobotSim.Core.Tests;

/// <summary>EXP-0048：等待发生前交通事件预测观测与评估。</summary>
public sealed class TrafficEventPredictionExperimentTests(
    ITestOutputHelper output)
{
    private const double StepSeconds = 0.05;
    private const int TickLimit = 4000;

    [Fact]
    public void Observer_SamplesEveryThirtyTicksAndLabelsWaitingOnset()
    {
        GridPosition[] path =
        [
            new(5, 2),
            new(5, 3),
            new(5, 4),
        ];
        var observer = CreateObserver("waiting");

        observer.Observe(
            [CreateContext(0, path, 0, DispatchState.Executing)],
            CreateSnapshot(0, path, 0, DispatchState.Executing),
            NoEventReplans());
        observer.Observe(
            [CreateContext(29, path, 0, DispatchState.Executing)],
            CreateSnapshot(29, path, 0, DispatchState.Executing),
            NoEventReplans());
        observer.Observe(
            [CreateContext(30, path, 0, DispatchState.Executing)],
            CreateSnapshot(30, path, 0, DispatchState.Executing),
            NoEventReplans());
        observer.Observe(
            [
                CreateContext(
                    31,
                    path,
                    0,
                    DispatchState.Waiting,
                    waitingSinceTick: 31,
                    blockedCell: path[1]),
            ],
            CreateSnapshot(
                31,
                path,
                0,
                DispatchState.Waiting,
                waitingSinceTick: 31,
                blockedCell: path[1]),
            NoEventReplans());
        TrafficEventPredictionRunSummary summary = observer.Complete(
            completedTaskCount: 0,
            conflictCount: 0,
            CreateMetrics(31));

        Assert.Equal(
            [0L, 30L],
            summary.Checkpoints
                .Select(checkpoint => checkpoint.PredictionTick)
                .ToArray());
        TrafficEventPredictionOnset waiting = Assert.Single(
            summary.Events,
            item => item.EventType ==
                TrafficEventPredictionEventType.Waiting);
        Assert.Equal(31, waiting.EventTick);

        TrafficEventPredictionCheckpoint checkpoint = summary.Checkpoints
            .Single(item => item.PredictionTick == 30);
        TrafficEventPredictionLabelResult label = checkpoint.Labels.Single(
            item =>
                item.EventType ==
                    TrafficEventPredictionEventType.Waiting &&
                item.HorizonTicks == 60);
        Assert.Equal(TrafficEventPredictionLabel.Positive, label.Label);
        Assert.Equal(31, label.EventTick);
    }

    [Fact]
    public void Observer_DoesNotUseWaitingOrBlockedFieldsAsFeatures()
    {
        GridPosition[] path =
        [
            new(5, 2),
            new(5, 3),
            new(5, 4),
        ];
        var observer = CreateObserver("no-leakage");
        observer.Observe(
            [
                CreateContext(
                    0,
                    path,
                    1,
                    DispatchState.Executing,
                    waitingSinceTick: 999,
                    blockedCell: path[2]),
            ],
            CreateSnapshot(
                0,
                path,
                1,
                DispatchState.Executing,
                waitingSinceTick: 999,
                blockedCell: path[2]),
            NoEventReplans());

        TrafficEventPredictionRunSummary summary = observer.Complete(
            0,
            0,
            CreateMetrics(0));
        TrafficEventPredictionFeatures features = Assert.Single(
            summary.Checkpoints).Features;
        Assert.DoesNotContain(
            typeof(TrafficEventPredictionFeatures).GetProperties(),
            property =>
                property.Name.Contains(
                    "WaitingSince",
                    StringComparison.Ordinal) ||
                property.Name.Contains(
                    "Blocked",
                    StringComparison.Ordinal) ||
                property.Name.Contains(
                    "Retreat",
                    StringComparison.Ordinal));
        Assert.Equal(1, features.RemainingPathCells);
    }

    [Fact]
    public void Observer_DistinguishesGoalCellWaitAndRetreat()
    {
        GridPosition[] path =
        [
            new(5, 2),
            new(5, 3),
            new(5, 4),
        ];
        var observer = CreateObserver("goal-retreat");
        observer.Observe(
            [CreateContext(0, path, 0, DispatchState.Executing)],
            CreateSnapshot(0, path, 0, DispatchState.Executing),
            NoEventReplans());
        observer.Observe(
            [
                CreateContext(
                    1,
                    path,
                    0,
                    DispatchState.Waiting,
                    waitingSinceTick: 1,
                    blockedCell: path[^1]),
            ],
            CreateSnapshot(
                1,
                path,
                0,
                DispatchState.Waiting,
                waitingSinceTick: 1,
                blockedCell: path[^1]),
            NoEventReplans());
        observer.Observe(
            [
                CreateContext(
                    2,
                    path,
                    0,
                    DispatchState.Recovering,
                    hasRetreat: true),
            ],
            CreateSnapshot(
                2,
                path,
                0,
                DispatchState.Recovering,
                retreatTarget: path[0]),
            NoEventReplans());
        TrafficEventPredictionRunSummary summary = observer.Complete(
            0,
            0,
            CreateMetrics(2));

        Assert.Single(
            summary.Events,
            item => item.EventType ==
                TrafficEventPredictionEventType.GoalCellWaiting);
        Assert.Single(
            summary.Events,
            item => item.EventType ==
                TrafficEventPredictionEventType.Retreat);
    }

    [Fact]
    public void Observer_ConflictReplanRequiresInstalledPathRevisionChange()
    {
        GridPosition[] firstPath =
        [
            new(5, 2),
            new(5, 3),
            new(5, 4),
        ];
        GridPosition[] secondPath =
        [
            new(5, 3),
            new(6, 3),
            new(6, 4),
        ];
        var observer = CreateObserver("conflict-replan");
        observer.Observe(
            [
                CreateContext(
                    0,
                    firstPath,
                    0,
                    DispatchState.Executing,
                    pathRevision: 1),
            ],
            CreateSnapshot(0, firstPath, 0, DispatchState.Executing),
            NoEventReplans());
        observer.Observe(
            [
                CreateContext(
                    1,
                    secondPath,
                    0,
                    DispatchState.AwaitingReservation,
                    pathRevision: 2),
            ],
            CreateSnapshot(1, secondPath, 0, DispatchState.AwaitingReservation),
            new Dictionary<string, EventReplanObservation>
            {
                ["R01"] = new(
                    Count: 1,
                    LastEventReplanTick: 1),
            });
        TrafficEventPredictionRunSummary summary = observer.Complete(
            0,
            0,
            CreateMetrics(1));

        TrafficEventPredictionOnset replan = Assert.Single(
            summary.Events,
            item => item.EventType ==
                TrafficEventPredictionEventType.ConflictReplan);
        Assert.Equal(1, replan.PathRevision);
        Assert.Equal(1, replan.EventTick);

        TrafficEventPredictionCheckpoint oldCheckpoint =
            summary.Checkpoints.Single(checkpoint =>
                checkpoint.PathRevision == 1);
        Assert.Equal(
            TrafficEventPredictionLabel.Positive,
            oldCheckpoint.Labels.Single(label =>
                label.EventType ==
                    TrafficEventPredictionEventType.ConflictReplan &&
                label.HorizonTicks == 60).Label);
        Assert.Equal(
            TrafficEventPredictionCensorReason.PathRevisionChanged,
            oldCheckpoint.Labels.Single(label =>
                label.EventType ==
                    TrafficEventPredictionEventType.Waiting &&
                label.HorizonTicks == 60).CensorReason);
    }

    [Fact]
    public void Observer_CensorsPathRevisionChangeWithoutConflictEvent()
    {
        GridPosition[] firstPath =
        [
            new(5, 2),
            new(5, 3),
            new(5, 4),
        ];
        GridPosition[] secondPath =
        [
            new(5, 3),
            new(6, 3),
        ];
        var observer = CreateObserver("censor-revision");
        observer.Observe(
            [
                CreateContext(
                    0,
                    firstPath,
                    0,
                    DispatchState.Executing,
                    pathRevision: 1),
            ],
            CreateSnapshot(0, firstPath, 0, DispatchState.Executing),
            NoEventReplans());
        observer.Observe(
            [
                CreateContext(
                    1,
                    secondPath,
                    0,
                    DispatchState.Executing,
                    pathRevision: 2),
            ],
            CreateSnapshot(1, secondPath, 0, DispatchState.Executing),
            NoEventReplans());
        TrafficEventPredictionRunSummary summary = observer.Complete(
            0,
            0,
            CreateMetrics(1));

        TrafficEventPredictionCheckpoint oldCheckpoint =
            summary.Checkpoints.Single(checkpoint =>
                checkpoint.PathRevision == 1);
        Assert.All(
            oldCheckpoint.Labels,
            label =>
            {
                Assert.Equal(
                    TrafficEventPredictionLabel.Censored,
                    label.Label);
                Assert.Equal(
                    TrafficEventPredictionCensorReason
                        .PathRevisionChanged,
                    label.CensorReason);
            });
    }

    [Fact]
    public void Evaluator_UsesSeedHoldoutAndEventLevelWarnings()
    {
        TrafficEventPredictionRunSummary[] runs =
        [
            CreateSyntheticRun(seed: 1),
            CreateSyntheticRun(seed: 2),
            CreateSyntheticRun(seed: 3),
        ];

        TrafficEventPredictionAnalysis analysis =
            TrafficEventPredictionEvaluator.Analyze(
                TrafficEventPredictionArm.ProductionDefault,
                runs);
        TrafficEventModelEvaluation evaluation = analysis.Evaluations.Single(
            item =>
                item.Model ==
                    TrafficEventPredictionModel.StructuralPressure &&
                item.EventType ==
                    TrafficEventPredictionEventType.Waiting &&
                item.HorizonTicks == 120);

        Assert.True(evaluation.IsVerifiable);
        Assert.Equal(30, evaluation.EventCount);
        Assert.Equal(30, evaluation.TruePositiveCount);
        Assert.Equal(0, evaluation.FalsePositiveCount);
        Assert.Equal(0, evaluation.FalseNegativeCount);
        Assert.Equal(1.0, evaluation.Precision);
        Assert.Equal(1.0, evaluation.Recall);
        Assert.Equal(60.0, evaluation.MedianLeadTimeTicks);
        Assert.True(evaluation.BrierScore < 0.01);
        Assert.Equal(10, evaluation.ReliabilityBuckets.Count);
    }

    [Fact]
    public void EventReplanObservation_UsesActualBookkeepingTick()
    {
        ShowcaseVenue venue = Assert.Single(
            ShowcaseVenue.All,
            item => item.Id == "generated-20261201");
        TrafficEventPredictionRunSummary run = Run(
            TrafficEventPredictionArm.EventReplanPersistentBlock60,
            venue,
            robotCount: 20,
            taskCount: 40,
            taskFlow: "dense",
            seed: 20261201,
            output);

        int conflictEvents = run.Events.Count(item =>
            item.EventType ==
                TrafficEventPredictionEventType.ConflictReplan);
        output.WriteLine(
            $"EXP0048-DIAG-TOTAL,attempts={run.EventReplanAttemptCount}," +
            $"installs={run.EventReplanInstalledCount}," +
            $"conflictEvents={conflictEvents}");
        Assert.True(conflictEvents > 0);
        Assert.True(
            conflictEvents <= run.EventReplanInstalledCount);
    }

    [Fact]
    public void AllVenues_RunProductionAndEventReplanArms()
    {
        int[] robotCounts = [2, 5, 8, 20];
        int[] seeds = [20261201, 20261202, 20261203];
        var runs = new List<TrafficEventPredictionRunSummary>();

        foreach (TrafficEventPredictionArm arm in Enum
                     .GetValues<TrafficEventPredictionArm>())
        {
            foreach (ShowcaseVenue venue in ShowcaseVenue.All)
            {
                foreach (int robotCount in robotCounts)
                {
                    int lightTaskCount = Math.Min(8, robotCount * 2);
                    int denseTaskCount = Math.Max(8, robotCount * 2);
                    foreach ((int taskCount, string taskFlow) in new[]
                             {
                                 (lightTaskCount, "light"),
                                 (denseTaskCount, "dense"),
                             })
                    {
                        foreach (int seed in seeds)
                        {
                            TrafficEventPredictionRunSummary run = Run(
                                arm,
                                venue,
                                robotCount,
                                taskCount,
                                taskFlow,
                                seed,
                                output);
                            runs.Add(run);
                            output.WriteLine(
                                $"EXP0048-RUN,{arm},{venue.Id}," +
                                $"{robotCount},{taskFlow},{seed}," +
                                $"checkpoints={run.Checkpoints.Count}," +
                                $"events={run.Events.Count}," +
                                $"tasks={run.CompletedTaskCount}," +
                                $"eventAttempts={run.EventReplanAttemptCount}," +
                                $"eventInstalls={run.EventReplanInstalledCount}," +
                                $"conflicts={run.ConflictCount}");
                        }
                    }
                }
            }
        }

        int expectedRunsPerArm =
            ShowcaseVenue.All.Count *
            robotCounts.Length *
            2 *
            seeds.Length;
        Assert.Equal(expectedRunsPerArm * 2, runs.Count);
        Assert.Equal(
            expectedRunsPerArm,
            runs.Count(run =>
                run.Request.Arm ==
                    TrafficEventPredictionArm.ProductionDefault));
        Assert.Equal(
            expectedRunsPerArm,
            runs.Count(run =>
                run.Request.Arm ==
                    TrafficEventPredictionArm
                        .EventReplanPersistentBlock60));
        Assert.All(runs, run => Assert.Equal(0, run.ConflictCount));
        int baseConflictReplans = runs
            .Where(run => run.Request.Arm ==
                TrafficEventPredictionArm.ProductionDefault)
            .SelectMany(run => run.Events)
            .Count(item => item.EventType ==
                TrafficEventPredictionEventType.ConflictReplan);
        Assert.Equal(0, baseConflictReplans);

        foreach (TrafficEventPredictionArm arm in Enum
                     .GetValues<TrafficEventPredictionArm>())
        {
            TrafficEventPredictionAnalysis analysis =
                TrafficEventPredictionEvaluator.Analyze(arm, runs);
            foreach (TrafficEventModelEvaluation evaluation in
                     analysis.Evaluations
                         .OrderBy(item => item.EventType)
                         .ThenBy(item => item.HorizonTicks)
                         .ThenBy(item => item.Model))
            {
                output.WriteLine(FormatEvaluation(evaluation));
                if (evaluation.HorizonTicks == 120 &&
                    IsRequiredEventForArm(
                        arm,
                        evaluation.EventType))
                {
                    bool precisionGate =
                        evaluation.IsVerifiable &&
                        evaluation.Precision >= 0.90;
                    bool recallGate =
                        evaluation.IsVerifiable &&
                        evaluation.Recall >= 0.70;
                    bool leadGate =
                        evaluation.IsVerifiable &&
                        evaluation.MedianLeadTimeTicks >= 60.0;
                    output.WriteLine(
                        $"EXP0048-GATE,{arm},{evaluation.Model}," +
                        $"{evaluation.EventType}," +
                        $"verifiable={evaluation.IsVerifiable}," +
                        $"precision={precisionGate}," +
                        $"recall={recallGate}," +
                        $"lead={leadGate}," +
                        $"pass={precisionGate && recallGate && leadGate}");
                    foreach (TrafficEventReliabilityBucket bucket in
                             evaluation.ReliabilityBuckets)
                    {
                        output.WriteLine(
                            $"EXP0048-RELIABILITY,{arm}," +
                            $"{evaluation.Model},{evaluation.EventType}," +
                            $"bucket={bucket.Index}," +
                            $"samples={bucket.SampleCount}," +
                            $"pred={Format(bucket.MeanPredictedProbability)}," +
                            $"observed={Format(bucket.ObservedPositiveRate)}");
                    }
                }
            }

            output.WriteLine(
                $"EXP0048-TOTAL,{arm}," +
                $"runs={analysis.Runs.Count}," +
                $"checkpoints={analysis.Runs.Sum(run =>
                    run.Checkpoints.Count)}," +
                $"events={analysis.Runs.Sum(run => run.Events.Count)}," +
                $"tasks={analysis.Runs.Sum(run =>
                    run.CompletedTaskCount)}," +
                $"eventAttempts={analysis.Runs.Sum(run =>
                    run.EventReplanAttemptCount)}," +
                $"eventInstalls={analysis.Runs.Sum(run =>
                    run.EventReplanInstalledCount)}," +
                $"eventNoChange={analysis.Runs.Sum(run =>
                    run.EventReplanSkippedUnchangedCount)}," +
                $"eventQualityRejected={analysis.Runs.Sum(run =>
                    run.EventReplanQualityRejectedCount)}," +
                $"conflicts={analysis.Runs.Sum(run =>
                    run.ConflictCount)}");
        }

        foreach (var group in runs
                     .GroupBy(run => new
                     {
                         run.Request.Arm,
                         run.Request.VenueId,
                         run.Request.RobotCount,
                         run.Request.TaskFlow,
                     })
                     .OrderBy(group => group.Key.Arm)
                     .ThenBy(group => group.Key.VenueId, StringComparer.Ordinal)
                     .ThenBy(group => group.Key.RobotCount)
                     .ThenBy(group => group.Key.TaskFlow, StringComparer.Ordinal))
        {
            int waiting = group.Sum(run => run.Events.Count(item =>
                item.EventType == TrafficEventPredictionEventType.Waiting));
            int goalWaiting = group.Sum(run => run.Events.Count(item =>
                item.EventType ==
                    TrafficEventPredictionEventType.GoalCellWaiting));
            int conflictReplan = group.Sum(run => run.Events.Count(item =>
                item.EventType ==
                    TrafficEventPredictionEventType.ConflictReplan));
            int retreat = group.Sum(run => run.Events.Count(item =>
                item.EventType == TrafficEventPredictionEventType.Retreat));
            output.WriteLine(
                $"EXP0048-GROUP,{group.Key.Arm}," +
                $"{group.Key.VenueId},{group.Key.RobotCount}," +
                $"{group.Key.TaskFlow}," +
                $"runs={group.Count()}," +
                $"tasks={group.Sum(run => run.CompletedTaskCount)}," +
                $"waiting={waiting}," +
                $"goalWaiting={goalWaiting}," +
                $"conflictReplan={conflictReplan}," +
                $"retreat={retreat}," +
                $"replans={group.Sum(run => run.EventReplanInstalledCount)}");
        }
    }

    private static bool IsRequiredEventForArm(
        TrafficEventPredictionArm arm,
        TrafficEventPredictionEventType eventType) =>
        arm switch
        {
            TrafficEventPredictionArm.ProductionDefault =>
                eventType is
                    TrafficEventPredictionEventType.Waiting or
                    TrafficEventPredictionEventType.GoalCellWaiting or
                    TrafficEventPredictionEventType.Retreat,
            TrafficEventPredictionArm.EventReplanPersistentBlock60 =>
                eventType ==
                    TrafficEventPredictionEventType.ConflictReplan,
            _ => false,
        };

    private static TrafficEventPredictionRunSummary Run(
        TrafficEventPredictionArm arm,
        ShowcaseVenue venue,
        int robotCount,
        int taskCount,
        string taskFlow,
        int seed,
        ITestOutputHelper output)
    {
        FleetTuningOptions tuning =
            FleetTuningOptions.EfficiencyFirst with
            {
                PostRetreatBarrierTicks = 0,
                EventDrivenReplanning =
                    arm ==
                    TrafficEventPredictionArm
                        .EventReplanPersistentBlock60,
                EventReplanTrigger =
                    EventReplanTrigger.PersistentBlock,
                EventReplanBlockedTicks = 60,
                EventReplanReplacementPolicy =
                    EventReplanReplacementPolicy.AlwaysReplace,
                EventReplanQualityPolicy =
                    EventReplanQualityPolicy.AcceptAny,
            };
        var fleet = new FleetSimulation(
            venue.Map,
            new IntersectionMap(venue.Map),
            StepSeconds,
            tuning);
        var occupied = new HashSet<GridPosition>();
        for (int index = 0; index < robotCount; index++)
        {
            GridPosition cell = index < venue.StandbyCells.Count
                ? venue.StandbyCells[index]
                : FindNextFree(venue.Map, occupied);
            occupied.Add(cell);
            WorldPosition center = venue.Map.GetCellCenter(cell);
            fleet.AddRobot(new AgvRobot(
                $"R{index + 1:00}",
                new Pose2D(center.XMeters, center.YMeters, 0.0),
                RobotDefaults.MaxSpeedMps,
                2.0,
                90.0));
        }

        var dispatcher = new SortingDispatcher(
            fleet,
            venue.Map,
            venue.Stations,
            new DispatchOptions(
                MaxTasksPerRobot: 1,
                NoProgressTimeoutSeconds: 120.0,
                StandbyCells: venue.StandbyCells,
                RelayAfterDrop: false));
        IReadOnlyList<Station> pickups =
            venue.Stations.GetByKind(StationKind.Pickup);
        IReadOnlyList<Station> drops =
            venue.Stations.GetByKind(StationKind.Drop);
        var random = new Random(seed);
        var tasks = new List<SortingTask>(taskCount);
        for (int index = 0; index < taskCount; index++)
        {
            tasks.Add(dispatcher.CreateTask(
                pickups[random.Next(pickups.Count)].Id,
                drops[random.Next(drops.Count)].Id,
                nowSeconds: 0.0));
        }

        var request = new TrafficEventPredictionRequest(
            $"{arm}-{venue.Id}-{robotCount}-{taskFlow}-{seed}",
            $"{arm}-v1",
            arm,
            venue.Id,
            GridMapFingerprint.Compute(venue.Map),
            robotCount,
            taskFlow,
            seed);
        var observer = new TrafficEventPredictionObserver(
            request,
            new IntersectionMap(venue.Map));
        var supervisor = new InvariantSupervisor();
        var diagnosticEventCounts =
            new Dictionary<string, int>(StringComparer.Ordinal);
        var diagnosticRevisions =
            new Dictionary<string, long>(StringComparer.Ordinal);
        bool diagnosticCaptured = false;
        int conflicts = 0;
        for (int tick = 0; tick < TickLimit; tick++)
        {
            fleet.Step();
            IReadOnlyList<FleetArrivalPredictionContext> contexts =
                fleet.CaptureArrivalPredictionContexts();
            FleetSnapshot snapshot = fleet.GetSnapshot();
            IReadOnlyDictionary<string, EventReplanObservation>
                eventReplans = fleet.CaptureEventReplanObservations();
            if (arm ==
                    TrafficEventPredictionArm
                        .EventReplanPersistentBlock60 &&
                !diagnosticCaptured)
            {
                foreach (FleetArrivalPredictionContext context in contexts)
                {
                    eventReplans.TryGetValue(
                        context.RobotId,
                        out EventReplanObservation observation);
                    diagnosticEventCounts.TryGetValue(
                        context.RobotId,
                        out int previousCount);
                    diagnosticRevisions.TryGetValue(
                        context.RobotId,
                        out long previousRevision);
                    if (observation.Count > previousCount)
                    {
                        output.WriteLine(
                            $"EXP0048-DIAG,tick={snapshot.TickCount}," +
                            $"robot={context.RobotId}," +
                            $"eventCount={previousCount}->{observation.Count}," +
                            $"last={observation.LastEventReplanTick}," +
                            $"revision={previousRevision}->{context.PathRevision}," +
                            $"state={context.DispatchState}");
                        diagnosticCaptured = true;
                    }

                    diagnosticEventCounts[context.RobotId] =
                        observation.Count;
                    diagnosticRevisions[context.RobotId] =
                        context.PathRevision;
                }
            }
            observer.Observe(
                contexts,
                snapshot,
                eventReplans);
            dispatcher.Step(
                snapshot.Robots,
                StepSeconds,
                snapshot.SimulatedSeconds);
            conflicts += supervisor.Check(snapshot).Count;
            if (tasks.All(task => task.IsTerminal))
            {
                break;
            }
        }

        Assert.Equal(0, conflicts);
        return observer.Complete(
            tasks.Count(task => task.IsTerminal),
            conflicts,
            fleet.GetRuntimeMetrics());
    }

    private static TrafficEventPredictionRunSummary CreateSyntheticRun(
        int seed)
    {
        var request = new TrafficEventPredictionRequest(
            $"synthetic-{seed}",
            "synthetic-v1",
            TrafficEventPredictionArm.ProductionDefault,
            "synthetic",
            "synthetic-map",
            RobotCount: 1,
            TaskFlow: "synthetic",
            Seed: seed);
        var checkpoints =
            new List<TrafficEventPredictionCheckpoint>();
        var events = new List<TrafficEventPredictionOnset>();
        for (int index = 0; index < 20; index++)
        {
            bool high = index < 10;
            long tick = index * 30L;
            long revision = index + 1L;
            var features = new TrafficEventPredictionFeatures(
                OverlapCells: high ? 10 : 0,
                OccupiedRouteCells: high ? 5 : 0,
                OccupiedIntersectionCells: high ? 2 : 0,
                RouteQueueRobots: high ? 4 : 0,
                RecentWaitRobotTicks: high ? 120 : 0,
                RemainingPathCells: 20,
                RobotCount: 4,
                ImmediateNextCellOccupied: high);
            var labels = new List<TrafficEventPredictionLabelResult>();
            foreach (TrafficEventPredictionEventType eventType in Enum
                         .GetValues<TrafficEventPredictionEventType>())
            {
                foreach (int horizon in
                         TrafficEventPredictionObserver.Horizons)
                {
                    bool target =
                        eventType ==
                            TrafficEventPredictionEventType.Waiting &&
                        horizon == 120;
                    TrafficEventPredictionLabel label = target
                        ? high
                            ? TrafficEventPredictionLabel.Positive
                            : TrafficEventPredictionLabel.Negative
                        : TrafficEventPredictionLabel.Censored;
                    labels.Add(new TrafficEventPredictionLabelResult(
                        eventType,
                        horizon,
                        label,
                        target && high ? tick + 60 : null,
                        target
                            ? TrafficEventPredictionCensorReason.None
                            : TrafficEventPredictionCensorReason
                                .PathEnded));
                }
            }

            checkpoints.Add(new TrafficEventPredictionCheckpoint(
                request,
                "R01",
                new GridPosition(5, 5),
                $"path-{revision}",
                revision,
                tick,
                features,
                labels));
            if (high)
            {
                events.Add(new TrafficEventPredictionOnset(
                    request,
                    "R01",
                    $"path-{revision}",
                    revision,
                    TrafficEventPredictionEventType.Waiting,
                    tick + 60));
            }
        }

        return new TrafficEventPredictionRunSummary(
            request,
            checkpoints,
            events,
            CompletedTaskCount: 0,
            ConflictCount: 0,
            EventReplanAttemptCount: 0,
            EventReplanInstalledCount: 0,
            EventReplanSkippedUnchangedCount: 0,
            EventReplanQualityRejectedCount: 0);
    }

    private static TrafficEventPredictionObserver CreateObserver(
        string suffix) =>
        new(
            new TrafficEventPredictionRequest(
                $"unit-{suffix}",
                "unit-arm",
                TrafficEventPredictionArm.ProductionDefault,
                "unit",
                "unit-map",
                RobotCount: 1,
                TaskFlow: "unit",
                Seed: 1),
            new IntersectionMap(CreateOpenMap()));

    private static GridMap CreateOpenMap() =>
        new(10, 10, 0.55, Array.Empty<GridPosition>());

    private static FleetArrivalPredictionContext CreateContext(
        long tick,
        IReadOnlyList<GridPosition> path,
        int pathIndex,
        DispatchState state,
        long pathRevision = 1,
        long waitingSinceTick = -1,
        GridPosition? blockedCell = null,
        bool hasRetreat = false)
    {
        GridPosition current = path[pathIndex];
        return new(
            tick,
            tick * StepSeconds,
            StepSeconds,
            "R01",
            new Pose2D(
                current.Column * 0.55,
                current.Row * 0.55,
                0.0),
            current,
            state,
            path[^1],
            ExecutionOutcome: null,
            pathRevision,
            pathIndex,
            path,
            PathExecutionSegmentPhase.Moving,
            hasRetreat,
            hasRetreat ? path[0] : null,
            waitingSinceTick,
            state == DispatchState.Waiting ? "R02" : null,
            blockedCell,
            new PathMotionParameters(1.5, 2.0, 90.0));
    }

    private static FleetSnapshot CreateSnapshot(
        long tick,
        IReadOnlyList<GridPosition> path,
        int pathIndex,
        DispatchState state,
        long waitingSinceTick = -1,
        GridPosition? blockedCell = null,
        GridPosition? retreatTarget = null)
    {
        GridPosition current = path[pathIndex];
        GridPosition[] remaining = path.Skip(pathIndex).ToArray();
        return new FleetSnapshot(
        [
            new AgvSnapshot(
                "R01",
                new Pose2D(
                    current.Column * 0.55,
                    current.Row * 0.55,
                    0.0),
                state,
                current,
                SpeedMps: 0.0,
                GoalCell: path[^1],
                WaitingForRobotId:
                    state == DispatchState.Waiting ? "R02" : null,
                RemainingPath: remaining,
                ReservedPath: [current],
                WaitingSinceTick: waitingSinceTick,
                BlockedCell: blockedCell,
                BlockedSinceTick:
                    blockedCell is null ? -1 : tick,
                DeadlockRetreatTarget: retreatTarget),
        ],
        tick,
        tick * StepSeconds,
        Array.Empty<string>());
    }

    private static IReadOnlyDictionary<string, EventReplanObservation>
        NoEventReplans() =>
        new Dictionary<string, EventReplanObservation>
        {
            ["R01"] = new(
                Count: 0,
                LastEventReplanTick: -1),
        };

    private static FleetRuntimeMetrics CreateMetrics(long tick) =>
        new(
            TickCount: tick,
            SimulatedSeconds: tick * StepSeconds,
            TotalDrivingDistanceMeters: 0.0,
            TotalTurnDegrees: 0.0,
            WaitingRobotTicks: 0,
            ReservationRejectionCount: 0,
            PathPlanningCount: 0,
            TotalPathPlanningMilliseconds: 0.0,
            DeadlockRecoveryCount: 0,
            DeadlockAutoRetryCount: 0);

    private static string FormatEvaluation(
        TrafficEventModelEvaluation evaluation) =>
        string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"EXP0048-EVAL,{evaluation.Arm}," +
            $"{evaluation.Model},{evaluation.EventType}," +
            $"h={evaluation.HorizonTicks}," +
            $"labels={evaluation.LabelSampleCount}," +
            $"pos={evaluation.PositiveLabelCount}," +
            $"neg={evaluation.NegativeLabelCount}," +
            $"censored={evaluation.CensoredLabelCount}," +
            $"positiveRate={Format(evaluation.PositiveRate)}," +
            $"brier={Format(evaluation.BrierScore)}," +
            $"events={evaluation.EventCount}," +
            $"tp={evaluation.TruePositiveCount}," +
            $"fp={evaluation.FalsePositiveCount}," +
            $"wn={evaluation.FalseNegativeCount}," +
            $"warningCensored={evaluation.CensoredWarningCount}," +
            $"precision={Format(evaluation.Precision)}," +
            $"precision95={Format(evaluation.PrecisionLower95)}-{Format(evaluation.PrecisionUpper95)}," +
            $"recall={Format(evaluation.Recall)}," +
            $"recall95={Format(evaluation.RecallLower95)}-{Format(evaluation.RecallUpper95)}," +
            $"f1={Format(evaluation.F1)}," +
            $"medianLead={Format(evaluation.MedianLeadTimeTicks)}," +
            $"maxCalibrated={Format(evaluation.ReliabilityBuckets
                .Select(bucket => bucket.MeanPredictedProbability)
                .DefaultIfEmpty(double.NaN)
                .Max())}," +
            $"verifiable={evaluation.IsVerifiable}");

    private static string Format(double value) =>
        double.IsFinite(value)
            ? value.ToString("0.###")
            : "NA";

    private static GridPosition FindNextFree(
        GridMap map,
        HashSet<GridPosition> occupied)
    {
        for (int row = 0; row < map.Rows; row++)
        {
            for (int column = 0; column < map.Columns; column++)
            {
                var cell = new GridPosition(row, column);
                if (map.IsWalkable(cell) && !occupied.Contains(cell))
                {
                    return cell;
                }
            }
        }

        throw new InvalidOperationException("地图没有足够空闲格。");
    }
}
