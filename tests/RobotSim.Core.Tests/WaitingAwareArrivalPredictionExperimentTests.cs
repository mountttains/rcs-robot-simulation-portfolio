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

/// <summary>EXP-0047：等待/退让感知固定路径到达预测。</summary>
public sealed class WaitingAwareArrivalPredictionExperimentTests(
    ITestOutputHelper output)
{
    private const double StepSeconds = 0.05;
    private const int TickLimit = 4000;

    [Fact]
    public void Observer_UsesOnlyObservedDelayForRollingForecasts()
    {
        GridMap map = CreateOpenMap();
        var motion = new PathMotionParameters(1.5, 2.0, 90.0);
        GridPosition[] path =
        [
            new(5, 2),
            new(5, 3),
            new(5, 4),
            new(5, 5),
        ];
        Assert.True(ArrivalPredictionTimeModel.TryPredict(
            map,
            path,
            0,
            0.0,
            motion,
            predictionTick: 1,
            StepSeconds,
            out IReadOnlyList<ArrivalPredictionCellTiming> initialTimings));
        long idealFirstEntry = initialTimings
            .Single(timing => timing.PathIndex == 1)
            .PredictedEnterTick;
        const long observedDelay = 41;
        long firstEntryTick = idealFirstEntry + observedDelay;
        var observer = new WaitingAwareArrivalPredictionExperimentObserver(
            CreateRun("rolling-delay"),
            map,
            motion);

        observer.Observe(
        [
            CreateContext(
                tick: 1,
                currentCell: path[0],
                path: path,
                pathIndex: 0,
                goal: path[^1]),
        ]);
        observer.Observe(
        [
            CreateContext(
                tick: firstEntryTick,
                currentCell: path[1],
                path: path,
                pathIndex: 1,
                goal: path[^1]),
        ]);
        observer.Observe(
        [
            CreateContext(
                tick: firstEntryTick + 12,
                currentCell: path[2],
                path: path,
                pathIndex: 2,
                goal: path[^1]),
        ]);
        WaitingAwareArrivalPredictionExperimentSummary summary =
            observer.Complete();

        FixedPathArrivalPredictionSample[] targetSamples = summary.Samples
            .Where(sample =>
                sample.Scope ==
                    FixedPathArrivalForecastScope.NextCell &&
                sample.TargetCellIndex == 2)
            .ToArray();
        Assert.Equal(4, targetSamples.Length);
        FixedPathArrivalPredictionSample ideal = Assert.Single(
            targetSamples,
            sample =>
                sample.Predictor == FixedPathArrivalPredictor.Ideal);
        FixedPathArrivalPredictionSample carry = Assert.Single(
            targetSamples,
            sample =>
                sample.Predictor == FixedPathArrivalPredictor.CarryDelay);
        FixedPathArrivalPredictionSample bounded = Assert.Single(
            targetSamples,
            sample =>
                sample.Predictor ==
                    FixedPathArrivalPredictor.BoundedDecayDelay);
        FixedPathArrivalPredictionSample envelope = Assert.Single(
            targetSamples,
            sample =>
                sample.Predictor ==
                    FixedPathArrivalPredictor.UncertaintyEnvelope);

        Assert.Equal(ideal.IdealEnterTick, ideal.PredictedEnterTick);
        Assert.Equal(
            observedDelay,
            carry.PredictedEnterTick - carry.IdealEnterTick);
        Assert.Equal(
            37,
            bounded.PredictedEnterTick - bounded.IdealEnterTick);
        Assert.Equal(
            envelope.PredictionTick,
            envelope.LowerEnterTick);
        Assert.Equal(
            observedDelay +
                WaitingAwareArrivalPredictionExperimentObserver
                    .WaitingEnvelopeSlackTicks,
            envelope.UpperEnterTick - envelope.IdealEnterTick);
    }

    [Fact]
    public void Observer_InvalidatesForecastsWhenPathRevisionChanges()
    {
        GridMap map = CreateOpenMap();
        var motion = new PathMotionParameters(1.5, 2.0, 90.0);
        var observer = new WaitingAwareArrivalPredictionExperimentObserver(
            CreateRun("replan"),
            map,
            motion);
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

        observer.Observe(
        [
            CreateContext(
                tick: 1,
                currentCell: firstPath[0],
                path: firstPath,
                pathIndex: 0,
                pathRevision: 1,
                goal: firstPath[^1]),
        ]);
        observer.Observe(
        [
            CreateContext(
                tick: 2,
                currentCell: secondPath[0],
                path: secondPath,
                pathIndex: 0,
                pathRevision: 2,
                goal: secondPath[^1]),
        ]);
        WaitingAwareArrivalPredictionExperimentSummary summary =
            observer.Complete();

        Assert.Equal(1, summary.ReplannedPathCount);
        Assert.Equal(1, summary.TickLimitPathCount);
        Assert.DoesNotContain(
            summary.Samples,
            sample => sample.PathRevision == 1);
        Assert.All(
            summary.Models,
            model => Assert.True(
                model.InvalidatedPredictionCount > 0));
    }

    [Fact]
    public void Observer_DoesNotTreatIncompletePathAsAccurate()
    {
        GridMap map = CreateOpenMap();
        var motion = new PathMotionParameters(1.5, 2.0, 90.0);
        var observer = new WaitingAwareArrivalPredictionExperimentObserver(
            CreateRun("incomplete"),
            map,
            motion);
        GridPosition[] path =
        [
            new(5, 2),
            new(5, 3),
            new(5, 4),
        ];

        observer.Observe(
        [
            CreateContext(
                tick: 1,
                currentCell: path[0],
                path: path,
                pathIndex: 0,
                goal: path[^1]),
        ]);
        WaitingAwareArrivalPredictionExperimentSummary summary =
            observer.Complete();

        Assert.Equal(1, summary.TickLimitPathCount);
        Assert.Equal(0, summary.ArrivedPathCount);
        Assert.Equal(2, summary.UnobservedCellCount);
        Assert.Empty(summary.Samples);
        Assert.All(
            summary.Models,
            model =>
            {
                Assert.Equal(0, model.CellMetrics.SampleCount);
                Assert.True(double.IsNaN(
                    model.CellMetrics.P95AbsoluteErrorTicks));
            });
    }

    [Fact]
    public void Observer_CountsArrivalWithoutPathEventIdentity()
    {
        GridMap map = CreateOpenMap();
        var motion = new PathMotionParameters(1.5, 2.0, 90.0);
        var observer = new WaitingAwareArrivalPredictionExperimentObserver(
            CreateRun("missing-identity"),
            map,
            motion);
        GridPosition[] path =
        [
            new(5, 2),
            new(5, 3),
        ];

        observer.Observe(
        [
            CreateContext(
                tick: 1,
                currentCell: path[0],
                path: path,
                pathIndex: 0,
                goal: path[^1]),
        ]);
        observer.Observe(
        [
            CreateContext(
                tick: 20,
                currentCell: path[^1],
                path: Array.Empty<GridPosition>(),
                pathIndex: -1,
                goal: path[^1],
                state: DispatchState.Arrived,
                outcome: new PathExecutionOutcome(
                    PathExecutionOutcomeKind.Arrived,
                    path[^1])),
        ]);
        WaitingAwareArrivalPredictionExperimentSummary summary =
            observer.Complete();

        Assert.Equal(1, summary.ArrivedPathCount);
        Assert.Equal(1, summary.MissingOutcomeIdentityCount);
    }

    [Fact]
    public void Observer_ClassifiesWaitingAndRetreatCohorts()
    {
        GridMap map = CreateOpenMap();
        var motion = new PathMotionParameters(1.5, 2.0, 90.0);
        var observer = new WaitingAwareArrivalPredictionExperimentObserver(
            CreateRun("cohorts"),
            map,
            motion);
        GridPosition[] path =
        [
            new(5, 2),
            new(5, 3),
            new(5, 4),
            new(5, 5),
        ];

        observer.Observe(
        [
            CreateContext(
                tick: 1,
                currentCell: path[0],
                path: path,
                pathIndex: 0,
                goal: path[^1]),
        ]);
        observer.Observe(
        [
            CreateContext(
                tick: 2,
                currentCell: path[0],
                path: path,
                pathIndex: 0,
                goal: path[^1],
                state: DispatchState.Waiting),
        ]);
        observer.Observe(
        [
            CreateContext(
                tick: 3,
                currentCell: path[0],
                path: path,
                pathIndex: 0,
                goal: path[^1],
                state: DispatchState.Waiting),
        ]);
        observer.Observe(
        [
            CreateContext(
                tick: 4,
                currentCell: path[1],
                path: path,
                pathIndex: 1,
                goal: path[^1]),
        ]);
        observer.Observe(
        [
            CreateContext(
                tick: 5,
                currentCell: path[1],
                path: path,
                pathIndex: 1,
                goal: path[^1],
                state: DispatchState.Recovering,
                hasRetreat: true),
        ]);
        observer.Observe(
        [
            CreateContext(
                tick: 6,
                currentCell: path[2],
                path: path,
                pathIndex: 2,
                goal: path[^1]),
        ]);
        WaitingAwareArrivalPredictionExperimentSummary summary =
            observer.Complete();

        FixedPathArrivalModelSummary ideal = Assert.Single(
            summary.Models,
            model =>
                model.Predictor == FixedPathArrivalPredictor.Ideal);
        Assert.Equal(
            1,
            Assert.Single(
                ideal.CellCohorts,
                cohort => cohort.CohortId == "waiting-no-retreat")
                .Metrics.SampleCount);
        Assert.Equal(
            1,
            Assert.Single(
                ideal.CellCohorts,
                cohort => cohort.CohortId == "retreat")
                .Metrics.SampleCount);
    }

    [Fact]
    public void IntervalSample_ReportsLowerAndUpperMisses()
    {
        FixedPathArrivalPredictionSample inside = CreateSample(
            predicted: 20,
            lower: 10,
            upper: 30,
            actual: 20);
        FixedPathArrivalPredictionSample lowerMiss = CreateSample(
            predicted: 20,
            lower: 10,
            upper: 30,
            actual: 9);
        FixedPathArrivalPredictionSample upperMiss = CreateSample(
            predicted: 20,
            lower: 10,
            upper: 30,
            actual: 31);

        Assert.True(inside.IsInsideInterval);
        Assert.False(lowerMiss.IsInsideInterval);
        Assert.False(upperMiss.IsInsideInterval);
        Assert.Equal(20, inside.IntervalWidthTicks);
    }

    [Fact]
    public void AllVenues_CompareWaitingAwareFixedPathPrediction()
    {
        int[] robotCounts = [2, 5, 8, 20];
        int[] seeds = [20261201, 20261202, 20261203];
        var summaries =
            new List<WaitingAwareArrivalPredictionExperimentSummary>();
        int completedTaskTotal = 0;
        int conflictTotal = 0;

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
                        RunResult result = Run(
                            venue,
                            robotCount,
                            taskCount,
                            taskFlow,
                            seed);
                        summaries.Add(result.WaitingAware);
                        completedTaskTotal += result.CompletedTaskCount;
                        conflictTotal += result.ConflictCount;
                        output.WriteLine(
                            $"EXP0047-RUN,{venue.Id},{robotCount}," +
                            $"{taskFlow},{seed}," +
                            $"paths={result.WaitingAware.PredictedPathCount}," +
                            $"arrived={result.WaitingAware.ArrivedPathCount}," +
                            $"failed={result.WaitingAware.FailedPathCount}," +
                            $"tasks={result.CompletedTaskCount}," +
                            $"conflicts={result.ConflictCount}");
                    }
                }
            }
        }

        int expectedRunCount =
            ShowcaseVenue.All.Count *
            robotCounts.Length *
            2 *
            seeds.Length;
        Assert.Equal(expectedRunCount, summaries.Count);
        Assert.Equal(0, summaries.Sum(summary =>
            summary.PredictionUnavailableCount));
        Assert.All(
            summaries,
            summary =>
            {
                Assert.True(summary.PredictedPathCount > 0);
                Assert.Equal(
                    summary.PredictedPathCount,
                    summary.ArrivedPathCount +
                    summary.ReplannedPathCount +
                    summary.CancelledPathCount +
                    summary.FailedPathCount +
                    summary.ClearedPathCount +
                    summary.TickLimitPathCount);
                Assert.Equal(
                    summary.ArrivedPathCount,
                    summary.Paths.Count(path =>
                        path.Termination ==
                            ArrivalPredictionPathTermination.Arrived));
            });

        var aggregates =
            new Dictionary<
                FixedPathArrivalPredictor,
                FixedPathArrivalModelSummary>();
        foreach (FixedPathArrivalPredictor predictor in Enum
                     .GetValues<FixedPathArrivalPredictor>())
        {
            FixedPathArrivalPredictionSample[] cellSamples = summaries
                .SelectMany(summary => summary.Samples)
                .Where(sample =>
                    sample.Predictor == predictor &&
                    sample.Scope ==
                        FixedPathArrivalForecastScope.NextCell)
                .ToArray();
            FixedPathArrivalPredictionSample[] finalSamples = summaries
                .SelectMany(summary => summary.Samples)
                .Where(sample =>
                    sample.Predictor == predictor &&
                    sample.Scope ==
                        FixedPathArrivalForecastScope.FinalArrival)
                .ToArray();
            aggregates[predictor] =
                AggregateModel(predictor, cellSamples, finalSamples);
        }

        FixedPathArrivalModelSummary idealAggregate =
            aggregates[FixedPathArrivalPredictor.Ideal];
        FixedPathArrivalErrorMetrics idealWaiting =
            Cohort(idealAggregate, "waiting-no-retreat").Metrics;
        FixedPathArrivalErrorMetrics idealRetreat =
            Cohort(idealAggregate, "retreat").Metrics;
        foreach (FixedPathArrivalPredictor predictor in Enum
                     .GetValues<FixedPathArrivalPredictor>())
        {
            FixedPathArrivalModelSummary aggregate = aggregates[predictor];
            output.WriteLine(FormatModel(aggregate));
            foreach (FixedPathArrivalCohortSummary cohort in
                     aggregate.CellCohorts)
            {
                output.WriteLine(FormatCohort(
                    aggregate.ModelId,
                    cohort));
            }

            FixedPathArrivalErrorMetrics waiting =
                Cohort(aggregate, "waiting-no-retreat").Metrics;
            FixedPathArrivalErrorMetrics retreat =
                Cohort(aggregate, "retreat").Metrics;
            double waitingImprovement = idealWaiting
                .P95AbsoluteErrorTicks <= 0.0
                    ? double.NaN
                    : 1.0 -
                      waiting.P95AbsoluteErrorTicks /
                      idealWaiting.P95AbsoluteErrorTicks;
            bool cellGate =
                aggregate.CellMetrics.P95AbsoluteErrorTicks <= 100.0;
            bool waitingGate =
                waiting.P95AbsoluteErrorTicks <= 60.0 &&
                waitingImprovement >= 0.50;
            bool retreatGate =
                retreat.P95AbsoluteErrorTicks <= 180.0;
            bool finalGate =
                aggregate.FinalMetrics.P95AbsoluteErrorTicks <= 120.0;
            bool intervalGate =
                predictor !=
                    FixedPathArrivalPredictor.UncertaintyEnvelope ||
                aggregate.IntervalMetrics.CoverageRate >= 0.95;
            output.WriteLine(
                $"EXP0047-GATE,{aggregate.ModelId}," +
                $"cell={cellGate}," +
                $"waiting={waitingGate}," +
                $"waitingImprovement={Format(waitingImprovement)}," +
                $"retreat={retreatGate}," +
                $"final={finalGate}," +
                $"interval={intervalGate}");
        }

        foreach (var group in summaries
                     .GroupBy(summary => (
                         summary.Run.VenueId,
                         summary.Run.RobotCount,
                         summary.Run.TaskFlow))
                     .OrderBy(group => group.Key.VenueId, StringComparer.Ordinal)
                     .ThenBy(group => group.Key.RobotCount)
                     .ThenBy(group => group.Key.TaskFlow, StringComparer.Ordinal))
        {
            foreach (FixedPathArrivalPredictor predictor in Enum
                         .GetValues<FixedPathArrivalPredictor>())
            {
                FixedPathArrivalPredictionSample[] cellSamples = group
                    .SelectMany(summary => summary.Samples)
                    .Where(sample =>
                        sample.Predictor == predictor &&
                        sample.Scope ==
                            FixedPathArrivalForecastScope.NextCell)
                    .ToArray();
                FixedPathArrivalPredictionSample[] finalSamples = group
                    .SelectMany(summary => summary.Samples)
                    .Where(sample =>
                        sample.Predictor == predictor &&
                        sample.Scope ==
                            FixedPathArrivalForecastScope.FinalArrival)
                    .ToArray();
                FixedPathArrivalErrorMetrics cellMetrics =
                    CalculateMetrics(cellSamples);
                FixedPathArrivalErrorMetrics finalMetrics =
                    CalculateMetrics(finalSamples);
                output.WriteLine(
                    $"EXP0047-GROUP,{ModelId(predictor)}," +
                    $"{group.Key.VenueId},{group.Key.RobotCount}," +
                    $"{group.Key.TaskFlow}," +
                    $"cells={cellMetrics.SampleCount}," +
                    $"cellP95={Format(cellMetrics.P95AbsoluteErrorTicks)}," +
                    $"cellMax={Format(cellMetrics.MaxAbsoluteErrorTicks)}," +
                    $"final={finalMetrics.SampleCount}," +
                    $"finalP95={Format(finalMetrics.P95AbsoluteErrorTicks)}");
            }
        }

        output.WriteLine(
            $"EXP0047-TOTAL,runs={summaries.Count}," +
            $"paths={summaries.Sum(summary => summary.PredictedPathCount)}," +
            $"arrived={summaries.Sum(summary => summary.ArrivedPathCount)}," +
            $"replanned={summaries.Sum(summary => summary.ReplannedPathCount)}," +
            $"failed={summaries.Sum(summary => summary.FailedPathCount)}," +
            $"cleared={summaries.Sum(summary => summary.ClearedPathCount)}," +
            $"tickLimit={summaries.Sum(summary => summary.TickLimitPathCount)}," +
            $"missingIdentity={summaries.Sum(summary => summary.MissingOutcomeIdentityCount)}," +
            $"tasks={completedTaskTotal}," +
            $"conflicts={conflictTotal}," +
            $"predictionMs={Format(summaries.Sum(summary =>
                summary.PredictionElapsedMilliseconds))}");

        foreach (FixedPathArrivalPredictor predictor in Enum
                     .GetValues<FixedPathArrivalPredictor>())
        {
            FixedPathArrivalPredictionSample[] samples = summaries
                .SelectMany(summary => summary.Samples)
                .Where(sample => sample.Predictor == predictor)
                .ToArray();
            foreach (FixedPathArrivalPredictionSample sample in samples
                         .OrderByDescending(sample =>
                             sample.AbsoluteErrorTicks)
                         .ThenBy(sample => sample.Scope)
                         .ThenBy(sample => sample.Run.VenueId, StringComparer.Ordinal)
                         .ThenBy(sample => sample.Run.RobotCount)
                         .ThenBy(sample => sample.Run.TaskFlow, StringComparer.Ordinal)
                         .ThenBy(sample => sample.Run.Seed)
                         .ThenBy(sample => sample.RobotId, StringComparer.Ordinal)
                         .ThenBy(sample => sample.PathRevision)
                         .ThenBy(sample => sample.TargetCellIndex)
                         .Take(8))
            {
                output.WriteLine(FormatWorst(sample));
            }

            foreach (FixedPathArrivalPredictionSample sample in samples
                         .Where(sample =>
                             sample.Scope ==
                                 FixedPathArrivalForecastScope.NextCell &&
                             sample.RetreatTicks > 0)
                         .OrderByDescending(sample =>
                             sample.AbsoluteErrorTicks)
                         .ThenBy(sample => sample.Run.VenueId, StringComparer.Ordinal)
                         .ThenBy(sample => sample.Run.RobotCount)
                         .ThenBy(sample => sample.Run.TaskFlow, StringComparer.Ordinal)
                         .ThenBy(sample => sample.Run.Seed)
                         .Take(4))
            {
                output.WriteLine(
                    FormatWorst(sample).Replace(
                        "EXP0047-WORST,",
                        "EXP0047-RETREAT-WORST,",
                        StringComparison.Ordinal));
            }
        }

        foreach (FixedPathArrivalPredictionSample sample in summaries
                     .SelectMany(summary => summary.WorstSamples)
                     .OrderByDescending(sample => sample.AbsoluteErrorTicks)
                     .ThenBy(sample => sample.Predictor)
                     .ThenBy(sample => sample.Run.VenueId, StringComparer.Ordinal)
                     .ThenBy(sample => sample.Run.RobotCount)
                     .ThenBy(sample => sample.Run.TaskFlow, StringComparer.Ordinal)
                     .ThenBy(sample => sample.Run.Seed)
                     .ThenBy(sample => sample.RobotId, StringComparer.Ordinal)
                     .ThenBy(sample => sample.PathRevision)
                     .ThenBy(sample => sample.TargetCellIndex)
                     .Take(32))
        {
            output.WriteLine(FormatWorst(sample));
        }

        foreach (WaitingAwareArrivalPredictionExperimentSummary summary in
                 summaries.Where(summary =>
                     summary.ReplannedPathCount > 0)
                     .Take(12))
        {
            output.WriteLine(
                $"EXP0047-REPLAN,{summary.Run.VenueId}," +
                $"{summary.Run.RobotCount},{summary.Run.TaskFlow}," +
                $"{summary.Run.Seed}," +
                $"paths={summary.ReplannedPathCount}," +
                $"invalidated={string.Join(
                    '/',
                    summary.Models.Select(model =>
                        model.InvalidatedPredictionCount))}");
        }
    }

    private static RunResult Run(
        ShowcaseVenue venue,
        int robotCount,
        int taskCount,
        string taskFlow,
        int seed)
    {
        FleetTuningOptions tuning =
            FleetTuningOptions.EfficiencyFirst with
            {
                PostRetreatBarrierTicks = 0,
            };
        var fleet = new FleetSimulation(
            venue.Map,
            new IntersectionMap(venue.Map),
            StepSeconds,
            tuning);
        var occupied = new HashSet<GridPosition>();
        for (int i = 0; i < robotCount; i++)
        {
            GridPosition cell = i < venue.StandbyCells.Count
                ? venue.StandbyCells[i]
                : FindNextFree(venue.Map, occupied);
            occupied.Add(cell);
            WorldPosition center = venue.Map.GetCellCenter(cell);
            fleet.AddRobot(new AgvRobot(
                $"R{i + 1:00}",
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
        for (int i = 0; i < taskCount; i++)
        {
            tasks.Add(dispatcher.CreateTask(
                pickups[random.Next(pickups.Count)].Id,
                drops[random.Next(drops.Count)].Id,
                nowSeconds: 0.0));
        }

        var run = new ArrivalPredictionExperimentRequest(
            $"{venue.Id}-{robotCount}-{taskFlow}-{seed}",
            venue.Id,
            GridMapFingerprint.Compute(venue.Map),
            robotCount,
            taskFlow,
            seed);
        var motion = new PathMotionParameters(
            RobotDefaults.MaxSpeedMps,
            2.0,
            90.0);
        var control = new ArrivalPredictionExperimentObserver(
            run,
            venue.Map,
            motion);
        var candidate =
            new WaitingAwareArrivalPredictionExperimentObserver(
                run,
                venue.Map,
                motion);
        var supervisor = new InvariantSupervisor();
        int conflicts = 0;
        for (int tick = 0; tick < TickLimit; tick++)
        {
            fleet.Step();
            IReadOnlyList<FleetArrivalPredictionContext> contexts =
                fleet.CaptureArrivalPredictionContexts();
            control.Observe(contexts);
            candidate.Observe(contexts);
            FleetSnapshot snapshot = fleet.GetSnapshot();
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

        ArrivalPredictionExperimentSummary controlSummary =
            control.Complete();
        WaitingAwareArrivalPredictionExperimentSummary candidateSummary =
            candidate.Complete();
        Assert.Equal(controlSummary.ArrivedPathCount, candidateSummary.ArrivedPathCount);
        Assert.Equal(controlSummary.ReplannedPathCount, candidateSummary.ReplannedPathCount);
        Assert.Equal(controlSummary.CancelledPathCount, candidateSummary.CancelledPathCount);
        Assert.Equal(controlSummary.FailedPathCount, candidateSummary.FailedPathCount);
        Assert.Equal(controlSummary.ClearedPathCount, candidateSummary.ClearedPathCount);
        Assert.Equal(controlSummary.TickLimitPathCount, candidateSummary.TickLimitPathCount);
        Assert.Equal(0, conflicts);
        return new RunResult(
            candidateSummary,
            tasks.Count(task => task.IsTerminal),
            conflicts);
    }

    private static FixedPathArrivalModelSummary AggregateModel(
        FixedPathArrivalPredictor predictor,
        FixedPathArrivalPredictionSample[] cellSamples,
        FixedPathArrivalPredictionSample[] finalSamples) =>
        new(
            predictor,
            ModelId(predictor),
            CalculateMetrics(cellSamples),
            CalculateMetrics(finalSamples),
            BuildCohorts(cellSamples),
            predictor == FixedPathArrivalPredictor.UncertaintyEnvelope
                ? CalculateIntervals(cellSamples.Concat(finalSamples))
                : FixedPathArrivalIntervalMetrics.Empty,
            0);

    private static FixedPathArrivalCohortSummary Cohort(
        FixedPathArrivalModelSummary model,
        string cohortId) =>
        Assert.Single(
            model.CellCohorts,
            cohort => cohort.CohortId == cohortId);

    private static IReadOnlyList<FixedPathArrivalCohortSummary>
        BuildCohorts(
            IReadOnlyList<FixedPathArrivalPredictionSample> samples) =>
    [
        new(
            "no-wait-no-retreat",
            CalculateMetrics(samples.Where(sample =>
                sample.WaitingTicks == 0 &&
                sample.RetreatTicks == 0))),
        new(
            "waiting-no-retreat",
            CalculateMetrics(samples.Where(sample =>
                sample.WaitingTicks > 0 &&
                sample.RetreatTicks == 0))),
        new(
            "retreat",
            CalculateMetrics(samples.Where(sample =>
                sample.RetreatTicks > 0))),
        new(
            "termination=Arrived",
            CalculateMetrics(samples.Where(sample =>
                sample.PathTermination ==
                    ArrivalPredictionPathTermination.Arrived))),
        new(
            "termination=Replanned",
            CalculateMetrics(samples.Where(sample =>
                sample.PathTermination ==
                    ArrivalPredictionPathTermination.Replanned))),
        new(
            "termination=Cancelled",
            CalculateMetrics(samples.Where(sample =>
                sample.PathTermination ==
                    ArrivalPredictionPathTermination.Cancelled))),
        new(
            "termination=Failed",
            CalculateMetrics(samples.Where(sample =>
                sample.PathTermination ==
                    ArrivalPredictionPathTermination.Failed))),
        new(
            "termination=Cleared",
            CalculateMetrics(samples.Where(sample =>
                sample.PathTermination ==
                    ArrivalPredictionPathTermination.Cleared))),
        new(
            "termination=TickLimit",
            CalculateMetrics(samples.Where(sample =>
                sample.PathTermination ==
                    ArrivalPredictionPathTermination.TickLimit))),
    ];

    private static FixedPathArrivalErrorMetrics CalculateMetrics(
        IEnumerable<FixedPathArrivalPredictionSample> source)
    {
        FixedPathArrivalPredictionSample[] samples = source.ToArray();
        if (samples.Length == 0)
        {
            return FixedPathArrivalErrorMetrics.Empty;
        }

        double[] signed = samples
            .Select(sample => (double)sample.SignedErrorTicks)
            .ToArray();
        double[] absolute = signed.Select(Math.Abs).ToArray();
        return new FixedPathArrivalErrorMetrics(
            samples.Length,
            signed.Average(),
            absolute.Average(),
            Percentile(absolute, 0.50),
            Percentile(absolute, 0.95),
            absolute.Max());
    }

    private static FixedPathArrivalIntervalMetrics CalculateIntervals(
        IEnumerable<FixedPathArrivalPredictionSample> source)
    {
        FixedPathArrivalPredictionSample[] samples = source.ToArray();
        if (samples.Length == 0)
        {
            return FixedPathArrivalIntervalMetrics.Empty;
        }

        long[] widths = samples
            .Select(sample => sample.IntervalWidthTicks)
            .ToArray();
        return new FixedPathArrivalIntervalMetrics(
            samples.Length,
            (double)samples.Count(sample => sample.IsInsideInterval) /
            samples.Length,
            samples.Count(sample =>
                sample.ActualEnterTick < sample.LowerEnterTick),
            samples.Count(sample =>
                sample.ActualEnterTick > sample.UpperEnterTick),
            widths.Average(),
            widths.Max());
    }

    private static FixedPathArrivalPredictionSample CreateSample(
        long predicted,
        long lower,
        long upper,
        long actual) =>
        new(
            CreateRun("interval"),
            "R01",
            new GridPosition(5, 5),
            "path",
            PathRevision: 1,
            FixedPathArrivalPredictor.UncertaintyEnvelope,
            FixedPathArrivalForecastScope.NextCell,
            PredictionTick: 1,
            ForecastStartIndex: 0,
            TargetCellIndex: 1,
            new GridPosition(5, 3),
            IdealEnterTick: predicted,
            PredictedEnterTick: predicted,
            LowerEnterTick: lower,
            UpperEnterTick: upper,
            ActualEnterTick: actual,
            WaitingTicks: 0,
            TurningTicks: 0,
            RetreatTicks: 0,
            ArrivalPredictionPathTermination.TickLimit);

    private static FleetArrivalPredictionContext CreateContext(
        long tick,
        GridPosition currentCell,
        IReadOnlyList<GridPosition> path,
        int pathIndex,
        GridPosition goal,
        long pathRevision = 1,
        DispatchState state = DispatchState.Executing,
        PathExecutionSegmentPhase segmentPhase =
            PathExecutionSegmentPhase.Moving,
        bool hasRetreat = false,
        PathExecutionOutcome? outcome = null) =>
        new(
            tick,
            tick * StepSeconds,
            StepSeconds,
            "R01",
            new Pose2D(
                currentCell.Column * 0.55,
                currentCell.Row * 0.55,
                0.0),
            currentCell,
            state,
            goal,
            outcome,
            pathRevision,
            pathIndex,
            path,
            segmentPhase,
            hasRetreat,
            hasRetreat ? path[^1] : null,
            state == DispatchState.Waiting ? tick : -1,
            state == DispatchState.Waiting ? "R02" : null,
            state == DispatchState.Waiting ? path[^1] : null,
            new PathMotionParameters(1.5, 2.0, 90.0));

    private static ArrivalPredictionExperimentRequest CreateRun(
        string suffix) =>
        new(
            $"unit-{suffix}",
            "unit-map",
            GridMapFingerprint.Compute(CreateOpenMap()),
            robotCount: 1,
            taskFlow: "unit",
            seed: 1);

    private static GridMap CreateOpenMap() =>
        new(10, 10, 0.55, Array.Empty<GridPosition>());

    private static string FormatModel(
        FixedPathArrivalModelSummary model) =>
        string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"EXP0047-MODEL,{model.ModelId}," +
            $"cells={model.CellMetrics.SampleCount}," +
            $"cellBias={Format(model.CellMetrics.MeanSignedErrorTicks)}," +
            $"cellMae={Format(model.CellMetrics.MeanAbsoluteErrorTicks)}," +
            $"cellP50={Format(model.CellMetrics.P50AbsoluteErrorTicks)}," +
            $"cellP95={Format(model.CellMetrics.P95AbsoluteErrorTicks)}," +
            $"cellMax={Format(model.CellMetrics.MaxAbsoluteErrorTicks)}," +
            $"final={model.FinalMetrics.SampleCount}," +
            $"finalMae={Format(model.FinalMetrics.MeanAbsoluteErrorTicks)}," +
            $"finalP95={Format(model.FinalMetrics.P95AbsoluteErrorTicks)}," +
            $"finalMax={Format(model.FinalMetrics.MaxAbsoluteErrorTicks)}," +
            $"coverage={Format(model.IntervalMetrics.CoverageRate)}," +
            $"meanWidth={Format(model.IntervalMetrics.MeanWidthTicks)}," +
            $"maxWidth={model.IntervalMetrics.MaxWidthTicks}," +
            $"lowerMiss={model.IntervalMetrics.LowerMissCount}," +
            $"upperMiss={model.IntervalMetrics.UpperMissCount}");

    private static string FormatCohort(
        string modelId,
        FixedPathArrivalCohortSummary cohort) =>
        string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"EXP0047-COHORT,{modelId},{cohort.CohortId}," +
            $"samples={cohort.Metrics.SampleCount}," +
            $"bias={Format(cohort.Metrics.MeanSignedErrorTicks)}," +
            $"mae={Format(cohort.Metrics.MeanAbsoluteErrorTicks)}," +
            $"p95={Format(cohort.Metrics.P95AbsoluteErrorTicks)}," +
            $"max={Format(cohort.Metrics.MaxAbsoluteErrorTicks)}");

    private static string FormatWorst(
        FixedPathArrivalPredictionSample sample) =>
        string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"EXP0047-WORST,{ModelId(sample.Predictor)}," +
            $"{sample.Run.VenueId},{sample.Run.RobotCount}," +
            $"{sample.Run.TaskFlow},{sample.Run.Seed},{sample.RobotId}," +
            $"{sample.GoalCell.Row},{sample.GoalCell.Column}," +
            $"{sample.PathHash[..12]},{sample.PathRevision}," +
            $"{sample.Scope},{sample.ForecastStartIndex}," +
            $"{sample.TargetCellIndex},{sample.Cell.Row},{sample.Cell.Column}," +
            $"{sample.PredictionTick},{sample.IdealEnterTick}," +
            $"{sample.PredictedEnterTick},{sample.LowerEnterTick}," +
            $"{sample.UpperEnterTick},{sample.ActualEnterTick}," +
            $"{sample.SignedErrorTicks},{sample.AbsoluteErrorTicks}," +
            $"{sample.WaitingTicks},{sample.TurningTicks}," +
            $"{sample.RetreatTicks},{sample.PathTermination}");

    private static string ModelId(
        FixedPathArrivalPredictor predictor) => predictor switch
        {
            FixedPathArrivalPredictor.Ideal =>
                "cell-entry-ideal-path-start-v1",
            FixedPathArrivalPredictor.CarryDelay =>
                "cell-entry-wait-carry-v1",
            FixedPathArrivalPredictor.BoundedDecayDelay =>
                "cell-entry-wait-bounded-decay-v1",
            FixedPathArrivalPredictor.UncertaintyEnvelope =>
                "cell-entry-wait-envelope-v1",
            _ => predictor.ToString(),
        };

    private static string Format(double value) =>
        double.IsFinite(value)
            ? value.ToString("0.###")
            : "NA";

    private static double Percentile(
        IReadOnlyList<double> values,
        double percentile)
    {
        if (values.Count == 0)
        {
            return double.NaN;
        }

        double[] sorted = values.Order().ToArray();
        int index = (int)Math.Ceiling(
            percentile * sorted.Length) - 1;
        return sorted[Math.Clamp(index, 0, sorted.Length - 1)];
    }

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

    private sealed record RunResult(
        WaitingAwareArrivalPredictionExperimentSummary WaitingAware,
        int CompletedTaskCount,
        int ConflictCount);
}
