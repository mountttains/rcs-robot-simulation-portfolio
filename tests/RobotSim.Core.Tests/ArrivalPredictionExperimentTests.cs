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

/// <summary>EXP-0008：到达时刻预测观测模型与固定矩阵。</summary>
public sealed class ArrivalPredictionExperimentTests(
    ITestOutputHelper output)
{
    private const double StepSeconds = 0.05;
    private const int TickLimit = 4000;

    [Fact]
    public void IdealModel_ProducesMonotonicCellEntryTicksBeforeCenterArrival()
    {
        GridMap map = CreateOpenMap();
        GridPosition[] path =
        [
            new(5, 2),
            new(5, 3),
            new(5, 4),
            new(6, 4),
        ];
        var motion = new PathMotionParameters(1.5, 2.0, 90.0);

        bool predicted = ArrivalPredictionTimeModel.TryPredict(
            map,
            path,
            0,
            initialHeadingRadians: 0.0,
            motion,
            predictionTick: 12,
            StepSeconds,
            out IReadOnlyList<ArrivalPredictionCellTiming> timings);

        Assert.True(predicted);
        Assert.Equal(path.Length, timings.Count);
        Assert.Equal(12, timings[0].PredictedEnterTick);
        Assert.All(
            timings.Zip(timings.Skip(1)),
            pair => Assert.True(
                pair.Second.PredictedEnterTick >=
                pair.First.PredictedEnterTick));
        double? expectedSeconds = PathExecutionEstimator.Estimate(
            map,
            path,
            initialHeadingRadians: 0.0,
            motion);
        Assert.NotNull(expectedSeconds);
        Assert.True(
            timings[^1].PredictedElapsedSeconds <
            expectedSeconds.Value);
        Assert.True(
            timings[^1].PredictedElapsedSeconds >
            timings[^2].PredictedElapsedSeconds);
    }

    [Fact]
    public void Observer_InvalidatesOldPredictionWhenPathRevisionChanges()
    {
        GridMap map = CreateOpenMap();
        var motion = new PathMotionParameters(1.5, 2.0, 90.0);
        var observer = new ArrivalPredictionExperimentObserver(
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
                currentCell: firstPath[1],
                path: firstPath,
                pathIndex: 1,
                pathRevision: 1,
                goal: firstPath[^1]),
        ]);
        observer.Observe(
        [
            CreateContext(
                tick: 3,
                currentCell: secondPath[0],
                path: secondPath,
                pathIndex: 0,
                pathRevision: 2,
                goal: secondPath[^1]),
        ]);

        ArrivalPredictionExperimentSummary summary =
            observer.Complete();

        ArrivalPredictionPathObservation oldPath = Assert.Single(
            summary.Paths,
            path => path.PathRevision == 1);
        Assert.Equal(
            ArrivalPredictionPathTermination.Replanned,
            oldPath.Termination);
        Assert.Equal(1, summary.ReplannedPathCount);
        Assert.Equal(1, summary.TickLimitPathCount);
        Assert.Single(summary.CellSamples);
    }

    [Fact]
    public void Observer_DoesNotTreatIncompletePathAsAccurateZeroError()
    {
        GridMap map = CreateOpenMap();
        var motion = new PathMotionParameters(1.5, 2.0, 90.0);
        var observer = new ArrivalPredictionExperimentObserver(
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
                pathRevision: 1,
                goal: path[^1]),
        ]);
        ArrivalPredictionExperimentSummary summary =
            observer.Complete();

        Assert.Equal(1, summary.TickLimitPathCount);
        Assert.Equal(0, summary.ArrivedPathCount);
        Assert.Equal(0, summary.CellSampleCount);
        Assert.True(double.IsNaN(summary.MeanAbsoluteErrorTicks));
        Assert.True(double.IsNaN(summary.P95AbsoluteErrorTicks));
        Assert.Equal(2, summary.UnobservedCellCount);
    }

    [Theory]
    [InlineData(
        PathExecutionOutcomeKind.Cancelled,
        ArrivalPredictionPathTermination.Cancelled)]
    [InlineData(
        PathExecutionOutcomeKind.Failed,
        ArrivalPredictionPathTermination.Failed)]
    public void Observer_ClassifiesCancelledAndFailedPaths(
        PathExecutionOutcomeKind outcomeKind,
        ArrivalPredictionPathTermination expectedTermination)
    {
        GridMap map = CreateOpenMap();
        var motion = new PathMotionParameters(1.5, 2.0, 90.0);
        var observer = new ArrivalPredictionExperimentObserver(
            CreateRun($"terminal-{outcomeKind}"),
            map,
            motion);
        GridPosition[] path =
        [
            new(5, 2),
            new(5, 3),
            new(5, 4),
        ];
        PathExecutionOutcome outcome = outcomeKind ==
            PathExecutionOutcomeKind.Cancelled
                ? new PathExecutionOutcome(
                    PathExecutionOutcomeKind.Cancelled,
                    path[1],
                    "cancelled")
                : new PathExecutionOutcome(
                    PathExecutionOutcomeKind.Failed,
                    path[1],
                    "failed",
                    code: "EXEC_FAILED");
        DispatchState state = outcomeKind ==
            PathExecutionOutcomeKind.Cancelled
                ? DispatchState.Idle
                : DispatchState.ExecutionFailed;

        observer.Observe(
        [
            CreateContext(
                tick: 1,
                currentCell: path[0],
                path: path,
                pathIndex: 0,
                pathRevision: 1,
                goal: path[^1]),
        ]);
        observer.Observe(
        [
            CreateContext(
                tick: 2,
                currentCell: path[1],
                path: Array.Empty<GridPosition>(),
                pathIndex: -1,
                pathRevision: 1,
                goal: path[^1],
                state: state,
                outcome: outcome),
        ]);

        ArrivalPredictionExperimentSummary summary =
            observer.Complete();

        ArrivalPredictionPathObservation pathObservation =
            Assert.Single(summary.Paths);
        Assert.Equal(expectedTermination, pathObservation.Termination);
        Assert.Equal(outcome.Code, pathObservation.OutcomeCode);
    }

    [Fact]
    public void Observer_PreservesArrivedPathWhoseTerminalCellDoesNotMatchGoal()
    {
        GridMap map = CreateOpenMap();
        var motion = new PathMotionParameters(1.5, 2.0, 90.0);
        var observer = new ArrivalPredictionExperimentObserver(
            CreateRun("terminal-mismatch"),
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
                pathRevision: 1,
                goal: path[^1]),
        ]);
        observer.Observe(
        [
            CreateContext(
                tick: 2,
                currentCell: path[1],
                path: Array.Empty<GridPosition>(),
                pathIndex: -1,
                pathRevision: 1,
                goal: path[^1],
                state: DispatchState.Arrived,
                outcome: new PathExecutionOutcome(
                    PathExecutionOutcomeKind.Arrived,
                    path[^1])),
        ]);

        ArrivalPredictionExperimentSummary summary =
            observer.Complete();

        ArrivalPredictionPathObservation pathObservation =
            Assert.Single(summary.Paths);
        Assert.Equal(
            ArrivalPredictionPathTermination.Arrived,
            pathObservation.Termination);
        Assert.Equal(
            ArrivalFinalSampleIssue.TerminalCellDoesNotMatchGoal,
            pathObservation.FinalSampleIssue);
        Assert.Equal(0, summary.FinalArrivalSampleCount);
        Assert.Equal(1, summary.ArrivedWithoutFinalSampleCount);
    }

    [Fact]
    public void Observer_UsesOutcomePathIdentityAcrossTaskGoalTransition()
    {
        GridMap map = CreateOpenMap();
        var motion = new PathMotionParameters(1.5, 2.0, 90.0);
        var observer = new ArrivalPredictionExperimentObserver(
            CreateRun("terminal-identity"),
            map,
            motion);
        GridPosition[] path =
        [
            new(5, 2),
            new(5, 3),
            new(5, 4),
        ];
        var nextTaskGoal = new GridPosition(1, 1);

        observer.Observe(
        [
            CreateContext(
                tick: 1,
                currentCell: path[0],
                path: path,
                pathIndex: 0,
                pathRevision: 1,
                goal: path[^1]),
        ]);
        observer.Observe(
        [
            CreateContext(
                tick: 20,
                currentCell: path[1],
                path: Array.Empty<GridPosition>(),
                pathIndex: -1,
                pathRevision: 1,
                goal: nextTaskGoal,
                state: DispatchState.Arrived,
                outcome: new PathExecutionOutcome(
                    PathExecutionOutcomeKind.Arrived,
                    path[^1],
                    sequence: 1,
                    pathRevision: 1,
                    eventTick: 10)),
        ]);

        ArrivalPredictionExperimentSummary summary =
            observer.Complete();

        ArrivalPredictionPathObservation pathObservation =
            Assert.Single(summary.Paths);
        Assert.Equal(
            ArrivalPredictionPathTermination.Arrived,
            pathObservation.Termination);
        Assert.Equal(
            ArrivalFinalSampleIssue.None,
            pathObservation.FinalSampleIssue);
        Assert.Equal(10, pathObservation.ActualFinalArrivalTick);
        Assert.Equal(1, summary.FinalArrivalSampleCount);
        Assert.Equal(0, summary.ArrivedWithoutFinalSampleCount);
    }

    [Fact]
    public void Observer_RecordsWaitTurnRetreatAndArrivalWithoutLosingClassification()
    {
        GridMap map = CreateOpenMap();
        var motion = new PathMotionParameters(1.5, 2.0, 90.0);
        var observer = new ArrivalPredictionExperimentObserver(
            CreateRun("arrival"),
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
                pathRevision: 1,
                goal: path[^1],
                state: DispatchState.Waiting,
                segmentPhase: PathExecutionSegmentPhase.Turning,
                hasRetreat: true),
        ]);
        observer.Observe(
        [
            CreateContext(
                tick: 2,
                currentCell: path[1],
                path: path,
                pathIndex: 1,
                pathRevision: 1,
                goal: path[^1]),
        ]);
        observer.Observe(
        [
            CreateContext(
                tick: 9,
                currentCell: path[^1],
                path: Array.Empty<GridPosition>(),
                pathIndex: -1,
                pathRevision: 1,
                goal: path[^1],
                state: DispatchState.Arrived,
                outcome: new PathExecutionOutcome(
                    PathExecutionOutcomeKind.Arrived,
                    path[^1])),
        ]);

        ArrivalPredictionExperimentSummary summary =
            observer.Complete();

        Assert.Equal(1, summary.ArrivedPathCount);
        Assert.Equal(2, summary.CellSampleCount);
        Assert.Equal(1, summary.PathCountBy(
            ArrivalPredictionPathTermination.Arrived));
        ArrivalPredictionPathObservation pathObservation =
            Assert.Single(summary.Paths);
        Assert.Equal(1, pathObservation.WaitingTicks);
        Assert.Equal(1, pathObservation.TurningTicks);
        Assert.Equal(1, pathObservation.RetreatTicks);
        Assert.Equal(9, pathObservation.ActualFinalArrivalTick);
    }

    [Fact]
    public void IsolatedProfiles_AttributeNonTrafficPredictionDrift()
    {
        foreach ((string id, GridPosition goal) in new[]
                 {
                     ("straight", new GridPosition(5, 19)),
                     ("turn", new GridPosition(15, 15)),
                 })
        {
            ArrivalPredictionExperimentSummary summary =
                RunSingleRobotProfile(id, goal);
            Assert.Equal(1, summary.ArrivedPathCount);
            Assert.True(summary.CellSampleCount > 0);
            output.WriteLine(
                $"EXP0008-ISOLATED-RUN,{id},goal={goal.Row},{goal.Column}," +
                $"cells={summary.CellSampleCount}," +
                $"mae={Format(summary.MeanAbsoluteErrorTicks)}," +
                $"p95={Format(summary.P95AbsoluteErrorTicks)}," +
                $"max={Format(summary.MaxAbsoluteErrorTicks)}," +
                $"finalMae={Format(summary.MeanAbsoluteFinalArrivalErrorTicks)}");
            foreach (ArrivalPredictionCellSample sample in
                     summary.CellSamples.Take(20))
            {
                output.WriteLine(
                    $"EXP0008-ISOLATED-CELL,{id},{sample.CellIndex}," +
                    $"{sample.Cell.Row},{sample.Cell.Column}," +
                    $"pred={sample.PredictedEnterTick}," +
                    $"actual={sample.ActualEnterTick}," +
                    $"error={sample.SignedErrorTicks}," +
                    $"wait={sample.WaitingTicks}," +
                    $"turn={sample.TurningTicks}," +
                    $"retreat={sample.RetreatTicks}");
            }
        }
    }

    [Fact]
    public void AllVenues_CaptureArrivalPredictionBaseline()
    {
        int[] robotCounts = [2, 5, 8, 20];
        int[] seeds = [20261201, 20261202, 20261203];
        var runSummaries =
            new List<ArrivalPredictionExperimentSummary>();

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
                        ArrivalPredictionExperimentSummary summary =
                            Run(venue, robotCount, taskCount, taskFlow, seed);
                        runSummaries.Add(summary);
                        output.WriteLine(FormatRun(summary));
                    }
                }
            }
        }

        Assert.Equal(
            ShowcaseVenue.All.Count * robotCounts.Length * 2 * seeds.Length,
            runSummaries.Count);
        Assert.All(
            runSummaries,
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
                    summary.FinalArrivalSampleCount +
                    summary.ArrivedWithoutFinalSampleCount);
            });

        foreach (var group in runSummaries
                     .GroupBy(summary => (
                         summary.Run.VenueId,
                         summary.Run.RobotCount,
                         summary.Run.TaskFlow))
                     .OrderBy(group => group.Key.VenueId, StringComparer.Ordinal)
                     .ThenBy(group => group.Key.RobotCount)
                     .ThenBy(group => group.Key.TaskFlow, StringComparer.Ordinal))
        {
            ArrivalPredictionExperimentSummary[] runs = group.ToArray();
            output.WriteLine(FormatGroup(group.Key, runs));
        }

        double[] allCellErrors = runSummaries
            .SelectMany(summary => summary.CellSamples)
            .Select(sample => (double)sample.AbsoluteErrorTicks)
            .ToArray();
        double[] allFinalErrors = runSummaries
            .SelectMany(summary => summary.Paths)
            .Where(path =>
                path.Termination ==
                    ArrivalPredictionPathTermination.Arrived &&
                path.PredictedFinalArrivalTick is not null &&
                path.ActualFinalArrivalTick is not null)
            .Select(path => Math.Abs(
                (double)path.ActualFinalArrivalTick!.Value -
                path.PredictedFinalArrivalTick!.Value))
            .ToArray();
        ArrivalPredictionCellSample[] allCellSamples = runSummaries
            .SelectMany(summary => summary.CellSamples)
            .ToArray();
        output.WriteLine(
            string.Create(
                System.Globalization.CultureInfo.InvariantCulture,
                $"EXP0008-TOTAL,runs={runSummaries.Count}," +
                $"paths={runSummaries.Sum(summary => summary.PredictedPathCount)}," +
                $"unavailable={runSummaries.Sum(summary => summary.PredictionUnavailableCount)}," +
                $"arrived={runSummaries.Sum(summary => summary.ArrivedPathCount)}," +
                $"replanned={runSummaries.Sum(summary => summary.ReplannedPathCount)}," +
                $"cancelled={runSummaries.Sum(summary => summary.CancelledPathCount)}," +
                $"failed={runSummaries.Sum(summary => summary.FailedPathCount)}," +
                $"cleared={runSummaries.Sum(summary => summary.ClearedPathCount)}," +
                $"tickLimit={runSummaries.Sum(summary => summary.TickLimitPathCount)}," +
                $"cells={allCellErrors.Length}," +
                $"missing={runSummaries.Sum(summary => summary.UnobservedCellCount)}," +
                $"mae={Format(allCellErrors.Average())}," +
                $"p50={Format(Percentile(allCellErrors, 0.50))}," +
                $"p95={Format(Percentile(allCellErrors, 0.95))}," +
                $"max={Format(allCellErrors.Max())}," +
                $"finalSamples={allFinalErrors.Length}," +
                $"finalMissing={runSummaries.Sum(summary => summary.ArrivedWithoutFinalSampleCount)}," +
                $"finalMae={Format(allFinalErrors.Average())}," +
                $"finalP95={Format(Percentile(allFinalErrors, 0.95))}," +
                $"finalMax={Format(allFinalErrors.Max())}"));
        foreach (ArrivalFinalSampleIssue issue in Enum
                     .GetValues<ArrivalFinalSampleIssue>()
                     .Where(value => value != ArrivalFinalSampleIssue.None))
        {
            output.WriteLine(
                $"EXP0008-FINAL-ISSUE,{issue}," +
                $"count={runSummaries.Sum(summary =>
                    summary.Paths.Count(path =>
                        path.FinalSampleIssue == issue))}");
        }
        foreach (ArrivalPredictionPathObservation path in runSummaries
                     .SelectMany(summary => summary.Paths)
                     .Where(path =>
                         path.FinalSampleIssue ==
                         ArrivalFinalSampleIssue
                             .TerminalCellDoesNotMatchGoal)
                     .OrderBy(path => path.Run.VenueId, StringComparer.Ordinal)
                     .ThenBy(path => path.Run.RobotCount)
                     .ThenBy(path => path.Run.TaskFlow, StringComparer.Ordinal)
                     .ThenBy(path => path.Run.Seed)
                     .ThenBy(path => path.RobotId, StringComparer.Ordinal)
                     .ThenBy(path => path.PathRevision))
        {
            output.WriteLine(
                $"EXP0008-TERMINAL-MISMATCH," +
                $"{path.Run.VenueId},{path.Run.RobotCount}," +
                $"{path.Run.TaskFlow},{path.Run.Seed},{path.RobotId}," +
                $"{path.PathHash[..12]},{path.PathRevision}," +
                $"goal={path.GoalCell.Row},{path.GoalCell.Column}," +
                $"terminalCell={path.TerminalCurrentCell?.Row ?? -1}," +
                $"{path.TerminalCurrentCell?.Column ?? -1}," +
                $"terminalGoal={path.TerminalGoalCell?.Row ?? -1}," +
                $"{path.TerminalGoalCell?.Column ?? -1}," +
                $"outcome={path.OutcomeCode ?? "NA"}," +
                $"startState={path.StartDispatchState}," +
                $"terminalState={path.TerminalDispatchState}");
        }

        output.WriteLine(FormatCohort(
            "wait>0",
            allCellSamples.Where(sample => sample.WaitingTicks > 0)));
        output.WriteLine(FormatCohort(
            "wait=0",
            allCellSamples.Where(sample => sample.WaitingTicks == 0)));
        output.WriteLine(FormatCohort(
            "turn>0",
            allCellSamples.Where(sample => sample.TurningTicks > 0)));
        output.WriteLine(FormatCohort(
            "retreat>0",
            allCellSamples.Where(sample => sample.RetreatTicks > 0)));
        output.WriteLine(FormatCohort(
            "no-wait-no-turn-no-retreat",
            allCellSamples.Where(sample =>
                sample.WaitingTicks == 0 &&
                sample.TurningTicks == 0 &&
                sample.RetreatTicks == 0)));
        output.WriteLine(FormatCohort(
            "cell-index<=5",
            allCellSamples.Where(sample => sample.CellIndex <= 5)));
        output.WriteLine(FormatCohort(
            "cell-index=6..20",
            allCellSamples.Where(sample =>
                sample.CellIndex is >= 6 and <= 20)));
        output.WriteLine(FormatCohort(
            "cell-index=21..50",
            allCellSamples.Where(sample =>
                sample.CellIndex is >= 21 and <= 50)));
        output.WriteLine(FormatCohort(
            "cell-index>50",
            allCellSamples.Where(sample => sample.CellIndex > 50)));
        foreach (ArrivalPredictionPathTermination termination in Enum
                     .GetValues<ArrivalPredictionPathTermination>())
        {
            output.WriteLine(FormatCohort(
                $"termination={termination}",
                allCellSamples.Where(sample =>
                    sample.PathTermination == termination)));
        }

        var incrementSamples = allCellSamples
            .GroupBy(sample => (
                sample.Run.RunId,
                sample.RobotId,
                sample.PathHash,
                sample.PathRevision))
            .SelectMany(group =>
            {
                ArrivalPredictionCellSample[] ordered = group
                    .OrderBy(sample => sample.CellIndex)
                    .ToArray();
                long previousActual = ordered.Length == 0
                    ? 0
                    : ordered[0].PredictionTick;
                long previousPredicted = previousActual;
                var result = new List<(
                    ArrivalPredictionCellSample Sample,
                    long SignedIncrementError)>(ordered.Length);
                foreach (ArrivalPredictionCellSample sample in ordered)
                {
                    long actualIncrement =
                        sample.ActualEnterTick - previousActual;
                    long predictedIncrement =
                        sample.PredictedEnterTick - previousPredicted;
                    result.Add((
                        sample,
                        actualIncrement - predictedIncrement));
                    previousActual = sample.ActualEnterTick;
                    previousPredicted = sample.PredictedEnterTick;
                }

                return result;
            })
            .ToArray();
        output.WriteLine(FormatIncrementCohort(
            "all",
            incrementSamples));
        output.WriteLine(FormatIncrementCohort(
            "wait>0",
            incrementSamples.Where(item =>
                item.Sample.WaitingTicks > 0)));
        output.WriteLine(FormatIncrementCohort(
            "wait=0",
            incrementSamples.Where(item =>
                item.Sample.WaitingTicks == 0)));
        output.WriteLine(FormatIncrementCohort(
            "retreat>0",
            incrementSamples.Where(item =>
                item.Sample.RetreatTicks > 0)));

        foreach (ArrivalPredictionCellSample sample in runSummaries
                     .SelectMany(summary => summary.WorstCellSamples)
                     .OrderByDescending(sample => sample.AbsoluteErrorTicks)
                     .ThenBy(sample => sample.Run.VenueId, StringComparer.Ordinal)
                     .ThenBy(sample => sample.Run.RobotCount)
                     .ThenBy(sample => sample.Run.TaskFlow, StringComparer.Ordinal)
                     .ThenBy(sample => sample.Run.Seed)
                     .ThenBy(sample => sample.RobotId, StringComparer.Ordinal)
                     .ThenBy(sample => sample.PathRevision)
                     .ThenBy(sample => sample.CellIndex)
                     .Take(24))
        {
            output.WriteLine(FormatWorst(sample));
        }

        foreach (ArrivalPredictionCellSample sample in allCellSamples
                     .Where(sample =>
                         sample.WaitingTicks == 0 &&
                         sample.TurningTicks == 0 &&
                         sample.RetreatTicks == 0)
                     .OrderByDescending(sample => sample.AbsoluteErrorTicks)
                     .ThenBy(sample => sample.Run.VenueId, StringComparer.Ordinal)
                     .ThenBy(sample => sample.Run.RobotCount)
                     .ThenBy(sample => sample.Run.TaskFlow, StringComparer.Ordinal)
                     .ThenBy(sample => sample.Run.Seed)
                     .ThenBy(sample => sample.RobotId, StringComparer.Ordinal)
                     .ThenBy(sample => sample.PathRevision)
                     .ThenBy(sample => sample.CellIndex)
                     .Take(16))
        {
            output.WriteLine(
                FormatWorst(sample).Replace(
                    "EXP0008-WORST,",
                    "EXP0008-NOWAIT-WORST,",
                    StringComparison.Ordinal));
        }

        foreach (ArrivalPredictionPathObservation path in runSummaries
                     .SelectMany(summary => summary.Paths)
                     .Where(path =>
                         path.Termination ==
                         ArrivalPredictionPathTermination.Replanned)
                     .OrderByDescending(path =>
                         path.ExpectedCellCount - path.ObservedCellCount)
                     .ThenBy(path => path.Run.VenueId, StringComparer.Ordinal)
                     .ThenBy(path => path.Run.RobotCount)
                     .ThenBy(path => path.Run.TaskFlow, StringComparer.Ordinal)
                     .ThenBy(path => path.Run.Seed)
                     .ThenBy(path => path.RobotId, StringComparer.Ordinal)
                     .ThenBy(path => path.PathRevision)
                     .Take(24))
        {
            output.WriteLine(FormatReplanned(path));
        }
    }

    private static ArrivalPredictionExperimentSummary Run(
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
        var observer = new ArrivalPredictionExperimentObserver(
            run,
            venue.Map,
            new PathMotionParameters(
                RobotDefaults.MaxSpeedMps,
                2.0,
                90.0));
        var supervisor = new InvariantSupervisor();
        int conflicts = 0;
        for (int tick = 0; tick < TickLimit; tick++)
        {
            fleet.Step();
            observer.Observe(
                fleet.CaptureArrivalPredictionContexts());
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

        ArrivalPredictionExperimentSummary summary =
            observer.Complete();
        Assert.Equal(0, conflicts);
        Assert.All(
            summary.CellSamples,
            sample =>
            {
                Assert.False(string.IsNullOrWhiteSpace(sample.PathHash));
                Assert.True(sample.PathRevision > 0);
                Assert.True(sample.ActualEnterTick >= sample.PredictionTick);
            });
        return summary;
    }

    private static ArrivalPredictionExperimentSummary
        RunSingleRobotProfile(string id, GridPosition goal)
    {
        GridMap map = new(20, 20, 0.55, Array.Empty<GridPosition>());
        var fleet = new FleetSimulation(
            map,
            new IntersectionMap(map),
            StepSeconds);
        var start = new GridPosition(5, 5);
        WorldPosition center = map.GetCellCenter(start);
        fleet.AddRobot(new AgvRobot(
            "R01",
            new Pose2D(center.XMeters, center.YMeters, 0.0),
            RobotDefaults.MaxSpeedMps,
            2.0,
            90.0));
        var observer = new ArrivalPredictionExperimentObserver(
            new ArrivalPredictionExperimentRequest(
                $"isolated-{id}",
                "open-20x20",
                GridMapFingerprint.Compute(map),
                robotCount: 1,
                taskFlow: id,
                seed: 1),
            map,
            new PathMotionParameters(
                RobotDefaults.MaxSpeedMps,
                2.0,
                90.0));
        fleet.SetGoal("R01", goal);
        for (int tick = 0; tick < 2000; tick++)
        {
            fleet.Step();
            observer.Observe(
                fleet.CaptureArrivalPredictionContexts());
            if (fleet.GetSnapshot().Robots[0].State ==
                DispatchState.Arrived)
            {
                break;
            }
        }

        return observer.Complete();
    }

    private static FleetArrivalPredictionContext CreateContext(
        long tick,
        GridPosition currentCell,
        IReadOnlyList<GridPosition> path,
        int pathIndex,
        long pathRevision,
        GridPosition goal,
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

    private static ArrivalPredictionExperimentRequest CreateRun(string suffix) =>
        new(
            $"unit-{suffix}",
            "unit-map",
            GridMapFingerprint.Compute(CreateOpenMap()),
            robotCount: 1,
            taskFlow: "unit",
            seed: 1);

    private static GridMap CreateOpenMap() =>
        new(10, 10, 0.55, Array.Empty<GridPosition>());

    private static string FormatRun(
        ArrivalPredictionExperimentSummary summary) =>
        string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"EXP0008-RUN,{summary.Run.VenueId},{summary.Run.RobotCount}," +
            $"{summary.Run.TaskFlow},{summary.Run.Seed}," +
            $"paths={summary.PredictedPathCount}," +
            $"unavailable={summary.PredictionUnavailableCount}," +
            $"arrived={summary.ArrivedPathCount}," +
            $"replanned={summary.ReplannedPathCount}," +
            $"cancelled={summary.CancelledPathCount}," +
            $"failed={summary.FailedPathCount}," +
            $"cleared={summary.ClearedPathCount}," +
            $"tickLimit={summary.TickLimitPathCount}," +
            $"cells={summary.CellSampleCount}," +
            $"missing={summary.UnobservedCellCount}," +
            $"bias={Format(summary.MeanSignedErrorTicks)}," +
            $"mae={Format(summary.MeanAbsoluteErrorTicks)}," +
            $"p50={Format(summary.P50AbsoluteErrorTicks)}," +
            $"p95={Format(summary.P95AbsoluteErrorTicks)}," +
            $"max={Format(summary.MaxAbsoluteErrorTicks)}," +
            $"finalSamples={summary.FinalArrivalSampleCount}," +
            $"finalMissing={summary.ArrivedWithoutFinalSampleCount}," +
            $"finalMae={Format(summary.MeanAbsoluteFinalArrivalErrorTicks)}," +
            $"finalP95={Format(summary.P95AbsoluteFinalArrivalErrorTicks)}," +
            $"finalMax={Format(summary.MaxAbsoluteFinalArrivalErrorTicks)}");

    private static string FormatGroup(
        (string VenueId, int RobotCount, string TaskFlow) key,
        IReadOnlyList<ArrivalPredictionExperimentSummary> runs)
    {
        double[] errors = runs
            .SelectMany(summary => summary.CellSamples)
            .Select(sample => (double)sample.AbsoluteErrorTicks)
            .ToArray();
        double[] finalErrors = runs
            .SelectMany(summary => summary.Paths)
            .Where(path =>
                path.Termination ==
                    ArrivalPredictionPathTermination.Arrived &&
                path.PredictedFinalArrivalTick is not null &&
                path.ActualFinalArrivalTick is not null)
            .Select(path => Math.Abs(
                (double)path.ActualFinalArrivalTick!.Value -
                path.PredictedFinalArrivalTick!.Value))
            .ToArray();
        return string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"EXP0008-GROUP,{key.VenueId},{key.RobotCount},{key.TaskFlow}," +
            $"runs={runs.Count}," +
            $"paths={runs.Sum(summary => summary.PredictedPathCount)}," +
            $"arrived={runs.Sum(summary => summary.ArrivedPathCount)}," +
            $"replanned={runs.Sum(summary => summary.ReplannedPathCount)}," +
            $"cancelled={runs.Sum(summary => summary.CancelledPathCount)}," +
            $"failed={runs.Sum(summary => summary.FailedPathCount)}," +
            $"cleared={runs.Sum(summary => summary.ClearedPathCount)}," +
            $"tickLimit={runs.Sum(summary => summary.TickLimitPathCount)}," +
            $"cells={errors.Length}," +
            $"missing={runs.Sum(summary => summary.UnobservedCellCount)}," +
            $"mae={Format(errors.Length == 0 ? double.NaN : errors.Average())}," +
            $"p50={Format(Percentile(errors, 0.50))}," +
            $"p95={Format(Percentile(errors, 0.95))}," +
            $"max={Format(errors.Length == 0 ? double.NaN : errors.Max())}," +
            $"finalSamples={finalErrors.Length}," +
            $"finalMissing={runs.Sum(summary =>
                summary.ArrivedWithoutFinalSampleCount)}," +
            $"finalP95={Format(Percentile(finalErrors, 0.95))}");
    }

    private static string FormatCohort(
        string id,
        IEnumerable<ArrivalPredictionCellSample> source)
    {
        double[] errors = source
            .Select(sample => (double)sample.AbsoluteErrorTicks)
            .ToArray();
        return string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"EXP0008-COHORT,{id},samples={errors.Length}," +
            $"mae={Format(errors.Length == 0 ? double.NaN : errors.Average())}," +
            $"p95={Format(Percentile(errors, 0.95))}," +
            $"max={Format(errors.Length == 0 ? double.NaN : errors.Max())}");
    }

    private static string FormatIncrementCohort(
        string id,
        IEnumerable<(
            ArrivalPredictionCellSample Sample,
            long SignedIncrementError)> source)
    {
        double[] errors = source
            .Select(item =>
                (double)Math.Abs(item.SignedIncrementError))
            .ToArray();
        return string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"EXP0008-INCREMENT-COHORT,{id},samples={errors.Length}," +
            $"mae={Format(errors.Length == 0 ? double.NaN : errors.Average())}," +
            $"p95={Format(Percentile(errors, 0.95))}," +
            $"max={Format(errors.Length == 0 ? double.NaN : errors.Max())}");
    }

    private static string FormatWorst(
        ArrivalPredictionCellSample sample) =>
        string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"EXP0008-WORST,{sample.Run.VenueId},{sample.Run.RobotCount}," +
            $"{sample.Run.TaskFlow},{sample.Run.Seed},{sample.RobotId}," +
            $"{sample.GoalCell.Row},{sample.GoalCell.Column}," +
            $"{sample.PathHash[..12]},{sample.PathRevision}," +
            $"{sample.CellIndex},{sample.Cell.Row},{sample.Cell.Column}," +
            $"{sample.PredictedEnterTick},{sample.ActualEnterTick}," +
            $"{sample.SignedErrorTicks},{sample.AbsoluteErrorTicks}," +
            $"{sample.WaitingTicks},{sample.TurningTicks}," +
            $"{sample.RetreatTicks},{sample.PathTermination}," +
            $"{sample.StartDispatchState},{sample.TerminalDispatchState}");

    private static string FormatReplanned(
        ArrivalPredictionPathObservation path) =>
        string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"EXP0008-REPLAN,{path.Run.VenueId},{path.Run.RobotCount}," +
            $"{path.Run.TaskFlow},{path.Run.Seed},{path.RobotId}," +
            $"{path.GoalCell.Row},{path.GoalCell.Column}," +
            $"{path.PathHash[..12]},{path.PathRevision}," +
            $"{path.PredictionTick},{path.ExpectedCellCount}," +
            $"{path.ObservedCellCount}," +
            $"{path.ExpectedCellCount - path.ObservedCellCount}," +
            $"{path.WaitingTicks},{path.TurningTicks},{path.RetreatTicks}," +
            $"{path.StartDispatchState},{path.TerminalDispatchState}," +
            $"{path.TerminalCurrentCell?.Row ?? -1}," +
            $"{path.TerminalCurrentCell?.Column ?? -1}," +
            $"{path.TerminalGoalCell?.Row ?? -1}," +
            $"{path.TerminalGoalCell?.Column ?? -1}");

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
}

internal static class ArrivalPredictionSummaryAssertions
{
    public static int PathCountBy(
        this ArrivalPredictionExperimentSummary summary,
        ArrivalPredictionPathTermination termination) =>
        termination switch
        {
            ArrivalPredictionPathTermination.Arrived =>
                summary.ArrivedPathCount,
            ArrivalPredictionPathTermination.Replanned =>
                summary.ReplannedPathCount,
            ArrivalPredictionPathTermination.Cancelled =>
                summary.CancelledPathCount,
            ArrivalPredictionPathTermination.Failed =>
                summary.FailedPathCount,
            ArrivalPredictionPathTermination.Cleared =>
                summary.ClearedPathCount,
            ArrivalPredictionPathTermination.TickLimit =>
                summary.TickLimitPathCount,
            _ => summary.Paths.Count(path =>
                path.Termination == termination),
        };
}
