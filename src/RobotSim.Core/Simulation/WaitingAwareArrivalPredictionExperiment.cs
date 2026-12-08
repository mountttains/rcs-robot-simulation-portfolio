using System.Diagnostics;
using RobotSim.Core.Map;
using RobotSim.Core.Pathfinding;

namespace RobotSim.Core.Simulation;

/// <summary>EXP-0047 比较的固定路径到达预测模型。</summary>
public enum FixedPathArrivalPredictor
{
    Ideal = 0,
    CarryDelay = 1,
    BoundedDecayDelay = 2,
    UncertaintyEnvelope = 3,
}

/// <summary>预测样本用于格入口误差还是整条路径最终到达误差。</summary>
public enum FixedPathArrivalForecastScope
{
    NextCell = 0,
    FinalArrival = 1,
}

/// <summary>一次预测与实际进入时刻的成对样本。</summary>
public sealed record FixedPathArrivalPredictionSample(
    ArrivalPredictionExperimentRequest Run,
    string RobotId,
    GridPosition GoalCell,
    string PathHash,
    long PathRevision,
    FixedPathArrivalPredictor Predictor,
    FixedPathArrivalForecastScope Scope,
    long PredictionTick,
    int ForecastStartIndex,
    int TargetCellIndex,
    GridPosition Cell,
    long IdealEnterTick,
    long PredictedEnterTick,
    long LowerEnterTick,
    long UpperEnterTick,
    long ActualEnterTick,
    long WaitingTicks,
    long TurningTicks,
    long RetreatTicks,
    ArrivalPredictionPathTermination PathTermination)
{
    public long SignedErrorTicks => ActualEnterTick - PredictedEnterTick;

    public long AbsoluteErrorTicks => Math.Abs(SignedErrorTicks);

    public bool IsInsideInterval =>
        ActualEnterTick >= LowerEnterTick &&
        ActualEnterTick <= UpperEnterTick;

    public long IntervalWidthTicks =>
        UpperEnterTick - LowerEnterTick;
}

/// <summary>误差分布的可复算摘要。</summary>
public readonly record struct FixedPathArrivalErrorMetrics(
    int SampleCount,
    double MeanSignedErrorTicks,
    double MeanAbsoluteErrorTicks,
    double P50AbsoluteErrorTicks,
    double P95AbsoluteErrorTicks,
    double MaxAbsoluteErrorTicks)
{
    public static FixedPathArrivalErrorMetrics Empty { get; } =
        new(0, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN);
}

/// <summary>不确定性包络的覆盖率与宽度。</summary>
public readonly record struct FixedPathArrivalIntervalMetrics(
    int SampleCount,
    double CoverageRate,
    int LowerMissCount,
    int UpperMissCount,
    double MeanWidthTicks,
    long MaxWidthTicks)
{
    public static FixedPathArrivalIntervalMetrics Empty { get; } =
        new(0, double.NaN, 0, 0, double.NaN, 0);
}

/// <summary>按进入目标格前是否发生等待或退让划分的误差摘要。</summary>
public sealed record FixedPathArrivalCohortSummary(
    string CohortId,
    FixedPathArrivalErrorMetrics Metrics);

/// <summary>一个预测模型在全部运行上的汇总。</summary>
public sealed record FixedPathArrivalModelSummary(
    FixedPathArrivalPredictor Predictor,
    string ModelId,
    FixedPathArrivalErrorMetrics CellMetrics,
    FixedPathArrivalErrorMetrics FinalMetrics,
    IReadOnlyList<FixedPathArrivalCohortSummary> CellCohorts,
    FixedPathArrivalIntervalMetrics IntervalMetrics,
    int InvalidatedPredictionCount);

/// <summary>EXP-0047 一次运行的可复算汇总。</summary>
public sealed record WaitingAwareArrivalPredictionExperimentSummary(
    ArrivalPredictionExperimentRequest Run,
    int PredictedPathCount,
    int PredictionUnavailableCount,
    int ArrivedPathCount,
    int ReplannedPathCount,
    int CancelledPathCount,
    int FailedPathCount,
    int ClearedPathCount,
    int TickLimitPathCount,
    int UnobservedCellCount,
    int MissingOutcomeIdentityCount,
    double PredictionElapsedMilliseconds,
    IReadOnlyList<FixedPathArrivalModelSummary> Models,
    IReadOnlyList<ArrivalPredictionPathObservation> Paths,
    IReadOnlyList<FixedPathArrivalPredictionSample> Samples,
    IReadOnlyList<FixedPathArrivalPredictionSample> WorstSamples)
{
    public int ArrivedWithoutFinalSampleCount =>
        Paths.Count(path =>
            path.Termination ==
                ArrivalPredictionPathTermination.Arrived &&
            path.FinalSampleIssue != ArrivalFinalSampleIssue.None);
}

/// <summary>
/// EXP-0047 的固定路径等待/退让感知预测观测器。
/// </summary>
/// <remarks>
/// 调用方在每拍推进 Fleet 后显式调用 <see cref="Observe"/>。本类型不注入仿真，
/// 不读取 TRAF 预约对象，也不改变规划、交通、执行或时间推进。
/// </remarks>
public sealed class WaitingAwareArrivalPredictionExperimentObserver
{
    public const int MaxTrackedPaths = 100_000;
    public const int MaxPredictionSamples = 2_000_000;
    public const int WorstSampleLimit = 64;
    public const long MaxCarryDelayTicks = 120;
    public const double CarryDecayFactorPerCell = 0.90;
    public const long WaitingEnvelopeSlackTicks = 366;
    public const long RetreatEnvelopeSlackTicks = 1_071;

    private static readonly FixedPathArrivalPredictor[] PredictorOrder =
    [
        FixedPathArrivalPredictor.Ideal,
        FixedPathArrivalPredictor.CarryDelay,
        FixedPathArrivalPredictor.BoundedDecayDelay,
        FixedPathArrivalPredictor.UncertaintyEnvelope,
    ];

    private readonly ArrivalPredictionExperimentRequest _run;
    private readonly GridMap _map;
    private readonly PathMotionParameters _motion;
    private readonly Dictionary<string, ActivePrediction> _active =
        new(StringComparer.Ordinal);
    private readonly List<ArrivalPredictionPathObservation> _paths = [];
    private readonly List<FixedPathArrivalPredictionSample> _samples = [];
    private readonly Dictionary<FixedPathArrivalPredictor, int>
        _invalidatedPredictionCounts = PredictorOrder.ToDictionary(
            predictor => predictor,
            _ => 0);
    private long _predictionElapsedTicks;
    private int _predictionUnavailableCount;
    private int _missingOutcomeIdentityCount;
    private bool _completed;

    public WaitingAwareArrivalPredictionExperimentObserver(
        ArrivalPredictionExperimentRequest run,
        GridMap map,
        PathMotionParameters motion)
    {
        _run = run ?? throw new ArgumentNullException(nameof(run));
        _map = map ?? throw new ArgumentNullException(nameof(map));
        _motion = motion;
    }

    /// <summary>读取当前运行累计的预测样本，仅供实验汇总。</summary>
    public IReadOnlyList<FixedPathArrivalPredictionSample> Samples =>
        _samples.AsReadOnly();

    /// <summary>消费同一拍全部机器人的只读上下文。</summary>
    public void Observe(
        IReadOnlyList<FleetArrivalPredictionContext> contexts)
    {
        ArgumentNullException.ThrowIfNull(contexts);
        if (_completed)
        {
            throw new InvalidOperationException(
                "等待感知到达预测观测器已完成，不能继续采样。");
        }

        foreach (FleetArrivalPredictionContext context in contexts
                     .OrderBy(item => item.RobotId, StringComparer.Ordinal))
        {
            if (_active.TryGetValue(
                    context.RobotId,
                    out ActivePrediction? active))
            {
                if (context.ActivePath.Count > 0 &&
                    context.PathRevision == active.PathRevision)
                {
                    ObserveSamePath(active, context);
                    continue;
                }

                FinalizeActive(
                    context.RobotId,
                    active,
                    context,
                    terminationOverride: null);
            }

            if (context.ActivePath.Count > 0)
            {
                StartPrediction(context);
            }
        }
    }

    /// <summary>结束观测并生成可复算摘要。</summary>
    public WaitingAwareArrivalPredictionExperimentSummary Complete()
    {
        if (_completed)
        {
            throw new InvalidOperationException(
                "等待感知到达预测观测器只能完成一次。");
        }

        foreach ((string robotId, ActivePrediction active) in
                 _active.OrderBy(
                     pair => pair.Key,
                     StringComparer.Ordinal).ToArray())
        {
            FinalizeActive(
                robotId,
                active,
                active.LastContext,
                ArrivalPredictionPathTermination.TickLimit);
        }

        _active.Clear();
        _completed = true;
        return BuildSummary();
    }

    private void StartPrediction(FleetArrivalPredictionContext context)
    {
        if (_paths.Count >= MaxTrackedPaths)
        {
            throw new InvalidOperationException(
                $"实验路径数超过上限 {MaxTrackedPaths}。");
        }

        if (context.GoalCell is not { } goal)
        {
            _predictionUnavailableCount++;
            return;
        }

        long started = Stopwatch.GetTimestamp();
        bool predicted = ArrivalPredictionTimeModel.TryPredict(
                _map,
                context.ActivePath,
                context.PathIndex,
                context.Pose.ThetaRadians,
                context.Motion ?? _motion,
                context.TickCount,
                context.StepSeconds,
                out IReadOnlyList<ArrivalPredictionCellTiming> timings);
        _predictionElapsedTicks = SaturatingAdd(
            _predictionElapsedTicks,
            Stopwatch.GetTimestamp() - started);
        if (!predicted)
        {
            _predictionUnavailableCount++;
            return;
        }

        ActivePrediction active = new(
            context,
            goal,
            StablePathHash.Compute(goal, context.ActivePath),
            timings);
        _active[context.RobotId] = active;
        active.RecordEntry(context.PathIndex, context.TickCount);
        IssueForecasts(context, active, active.LastEntryTelemetry);
    }

    private void ObserveSamePath(
        ActivePrediction active,
        FleetArrivalPredictionContext context)
    {
        active.LastContext = context;
        if (context.CurrentCell is not { } currentCell)
        {
            return;
        }

        int currentIndex = FindPathIndex(
            active.Path,
            currentCell,
            active.NextExpectedIndex);
        if (currentIndex < 0)
        {
            if (active.Path.All(cell => cell != currentCell))
            {
                active.UnexpectedCellCount++;
            }

            AccumulateTelemetry(active, context);
            return;
        }

        if (active.ObservedEntryTicks[currentIndex] < 0)
        {
            if (currentIndex > active.NextExpectedIndex)
            {
                active.SkippedCellCount +=
                    currentIndex - active.NextExpectedIndex;
                InvalidateOutstandingNextCellForecasts(active);
            }

            EntryTelemetry telemetry =
                active.RecordEntry(currentIndex, context.TickCount);
            ResolveNextCellForecasts(active, currentIndex, telemetry);
            active.CurrentIndex = currentIndex;
            IssueForecasts(context, active, telemetry);
            return;
        }

        AccumulateTelemetry(active, context);
    }

    private static void AccumulateTelemetry(
        ActivePrediction active,
        FleetArrivalPredictionContext context)
    {
        if (context.DispatchState == DispatchState.Waiting)
        {
            active.PendingWaitingTicks++;
            active.TotalWaitingTicks++;
        }

        if (context.SegmentPhase ==
            PathExecutionSegmentPhase.Turning)
        {
            active.PendingTurningTicks++;
            active.TotalTurningTicks++;
        }

        if (context.DispatchState == DispatchState.Recovering ||
            context.HasDeadlockRetreat)
        {
            active.PendingRetreatTicks++;
            active.TotalRetreatTicks++;
            active.RetreatObserved = true;
        }

    }

    private void IssueForecasts(
        FleetArrivalPredictionContext context,
        ActivePrediction active,
        EntryTelemetry entryTelemetry)
    {
        if (active.CurrentIndex + 1 < active.Path.Count)
        {
            active.PendingNextCell = BuildPredictions(
                context,
                active,
                active.CurrentIndex + 1);
        }
        else
        {
            active.PendingNextCell.Clear();
        }

        bool refreshFinal =
            active.CurrentIndex < active.Path.Count - 1 &&
            (active.FinalPredictions.Count == 0 ||
             entryTelemetry.WaitingTicks > 0 ||
             entryTelemetry.RetreatTicks > 0);
        if (refreshFinal)
        {
            active.FinalPredictions = BuildPredictions(
                context,
                active,
                active.Path.Count - 1);
        }
    }

    private Dictionary<FixedPathArrivalPredictor, ForecastPrediction>
        BuildPredictions(
            FleetArrivalPredictionContext context,
            ActivePrediction active,
            int targetIndex)
    {
        var predictions =
            new Dictionary<FixedPathArrivalPredictor, ForecastPrediction>(
                PredictorOrder.Length);
        long started = Stopwatch.GetTimestamp();
        if (targetIndex < 0 ||
            targetIndex >= active.InitialIdealTicks.Length ||
            active.InitialIdealTicks[targetIndex] < 0)
        {
            _predictionElapsedTicks = SaturatingAdd(
                _predictionElapsedTicks,
                Stopwatch.GetTimestamp() - started);
            return predictions;
        }

        long carryDelayTicks = active.CurrentIndex >= 0 &&
            active.CurrentIndex < active.InitialIdealTicks.Length &&
            active.InitialIdealTicks[active.CurrentIndex] >= 0
                ? Math.Max(
                    0,
                    context.TickCount -
                    active.InitialIdealTicks[active.CurrentIndex])
                : 0;
        int remainingCells = Math.Max(
            1,
            targetIndex - active.CurrentIndex);
        long boundedDelay = CeilScaledTicks(
            Math.Min(carryDelayTicks, MaxCarryDelayTicks),
            Math.Pow(
                CarryDecayFactorPerCell,
                remainingCells));
        long carryPrediction = SaturatingAdd(
            active.InitialIdealTicks[targetIndex],
            carryDelayTicks);
        long boundedPrediction = SaturatingAdd(
            active.InitialIdealTicks[targetIndex],
            boundedDelay);
        long idealPrediction = active.InitialIdealTicks[targetIndex];
        // A forecast cannot be observed before its prediction point. Using the
        // prediction tick as the physical lower bound avoids inventing an
        // earlier arrival merely because the stale ideal ETA is in the past.
        long envelopeLower = context.TickCount;
        long envelopeSlack =
            context.HasDeadlockRetreat || active.RetreatObserved
                ? RetreatEnvelopeSlackTicks
                : WaitingEnvelopeSlackTicks;
        long envelopeUpper = SaturatingAdd(
            carryPrediction,
            envelopeSlack);

        predictions[FixedPathArrivalPredictor.Ideal] =
            ForecastPrediction.Create(
                context.TickCount,
                active.CurrentIndex,
                targetIndex,
                active.Path[targetIndex],
                idealPrediction,
                idealPrediction,
                idealPrediction,
                idealPrediction);
        predictions[FixedPathArrivalPredictor.CarryDelay] =
            ForecastPrediction.Create(
                context.TickCount,
                active.CurrentIndex,
                targetIndex,
                active.Path[targetIndex],
                idealPrediction,
                carryPrediction,
                carryPrediction,
                carryPrediction);
        predictions[FixedPathArrivalPredictor.BoundedDecayDelay] =
            ForecastPrediction.Create(
                context.TickCount,
                active.CurrentIndex,
                targetIndex,
                active.Path[targetIndex],
                idealPrediction,
                boundedPrediction,
                boundedPrediction,
                boundedPrediction);
        predictions[FixedPathArrivalPredictor.UncertaintyEnvelope] =
            ForecastPrediction.Create(
                context.TickCount,
                active.CurrentIndex,
                targetIndex,
                active.Path[targetIndex],
                idealPrediction,
                carryPrediction,
                envelopeLower,
                envelopeUpper);

        _predictionElapsedTicks = SaturatingAdd(
            _predictionElapsedTicks,
            Stopwatch.GetTimestamp() - started);
        return predictions;
    }

    private void ResolveNextCellForecasts(
        ActivePrediction active,
        int targetIndex,
        EntryTelemetry telemetry)
    {
        foreach (FixedPathArrivalPredictor predictor in PredictorOrder)
        {
            if (active.PendingNextCell.TryGetValue(
                    predictor,
                    out ForecastPrediction prediction) &&
                prediction.TargetIndex == targetIndex)
            {
                active.ResolvedNextCell[predictor].Add(
                    new ResolvedForecast(
                        prediction,
                        telemetry,
                        active.ObservedEntryTicks[targetIndex]));
            }
        }

        active.PendingNextCell.Clear();
    }

    private void InvalidateOutstandingNextCellForecasts(
        ActivePrediction active)
    {
        foreach (FixedPathArrivalPredictor predictor in PredictorOrder)
        {
            if (active.PendingNextCell.ContainsKey(predictor))
            {
                _invalidatedPredictionCounts[predictor]++;
            }
        }

        active.PendingNextCell.Clear();
    }

    private void FinalizeActive(
        string robotId,
        ActivePrediction active,
        FleetArrivalPredictionContext context,
        ArrivalPredictionPathTermination? terminationOverride)
    {
        _active.Remove(robotId);
        ArrivalPredictionPathTermination termination =
            terminationOverride ?? ClassifyTermination(active, context);
        int goalIndex = active.Path.Count - 1;
        if (termination == ArrivalPredictionPathTermination.Arrived)
        {
            PathExecutionOutcome? outcome = context.ExecutionOutcome;
            if (outcome is
                {
                    Kind: PathExecutionOutcomeKind.Arrived,
                    Cell: { } outcomeCell,
                    EventTick: { } outcomeTick,
                } &&
                outcomeCell == active.Goal &&
                (outcome.PathRevision is null ||
                 outcome.PathRevision == active.PathRevision) &&
                outcomeTick >= active.PredictionTick &&
                goalIndex >= 0)
            {
                if (outcome.PathRevision is null ||
                    outcome.EventTick is null)
                {
                    _missingOutcomeIdentityCount++;
                }

                EntryTelemetry telemetry =
                    active.RecordGoalEntry(goalIndex, outcomeTick);
                ResolveNextCellForecasts(
                    active,
                    goalIndex,
                    telemetry);
            }
            else if (context.CurrentCell == active.Goal &&
                     goalIndex >= 0)
            {
                _missingOutcomeIdentityCount++;

                EntryTelemetry telemetry =
                    active.RecordGoalEntry(goalIndex, context.TickCount);
                ResolveNextCellForecasts(
                    active,
                    goalIndex,
                    telemetry);
            }
        }

        if (termination == ArrivalPredictionPathTermination.Replanned)
        {
            foreach (FixedPathArrivalPredictor predictor in PredictorOrder)
            {
                if (active.PendingNextCell.ContainsKey(predictor))
                {
                    _invalidatedPredictionCounts[predictor]++;
                }
            }
        }

        AppendResolvedSamples(active, termination);
        AppendFinalSamples(
            active,
            termination);

        long? predictedFinal = active.FinalPredictions.TryGetValue(
            FixedPathArrivalPredictor.Ideal,
            out ForecastPrediction idealFinal)
                ? idealFinal.PredictedEnterTick
                : null;
        long finalTick = goalIndex >= 0
            ? active.ObservedEntryTicks[goalIndex]
            : -1;
        long? actualFinal = finalTick >= 0 ? finalTick : null;
        ArrivalFinalSampleIssue finalSampleIssue =
            termination != ArrivalPredictionPathTermination.Arrived
                ? ArrivalFinalSampleIssue.NotArrived
                : predictedFinal is null
                    ? ArrivalFinalSampleIssue.PredictedFinalMissing
                    : actualFinal is not null
                        ? ArrivalFinalSampleIssue.None
                        : context.CurrentCell != active.Goal
                            ? ArrivalFinalSampleIssue
                                .TerminalCellDoesNotMatchGoal
                            : ArrivalFinalSampleIssue
                                .ActualFinalEntryMissing;
        int observedCount = active.ObservedEntryTicks
            .Skip(active.StartIndex + 1)
            .Count(tick => tick >= 0);
        int expectedCount = Math.Max(
            0,
            active.Path.Count - active.StartIndex - 1);

        _paths.Add(new ArrivalPredictionPathObservation(
            _run,
            robotId,
            active.Goal,
            active.PathHash,
            active.PathRevision,
            active.PredictionTick,
            active.StartIndex,
            expectedCount,
            observedCount,
            active.SkippedCellCount,
            active.UnexpectedCellCount,
            active.TotalWaitingTicks,
            active.TotalTurningTicks,
            active.TotalRetreatTicks,
            predictedFinal,
            actualFinal,
            termination,
            finalSampleIssue,
            active.StartDispatchState,
            context.DispatchState,
            context.CurrentCell,
            context.GoalCell,
            context.TickCount,
            context.ExecutionOutcome?.Code,
            context.ExecutionOutcome?.Reason));
    }

    private void AppendResolvedSamples(
        ActivePrediction active,
        ArrivalPredictionPathTermination termination)
    {
        foreach (FixedPathArrivalPredictor predictor in PredictorOrder)
        {
            foreach (ResolvedForecast resolved in
                     active.ResolvedNextCell[predictor])
            {
                AddSample(
                    active,
                    predictor,
                    FixedPathArrivalForecastScope.NextCell,
                    resolved,
                    termination);
            }
        }
    }

    private void AppendFinalSamples(
        ActivePrediction active,
        ArrivalPredictionPathTermination termination)
    {
        if (termination != ArrivalPredictionPathTermination.Arrived)
        {
            return;
        }

        int goalIndex = active.Path.Count - 1;
        long actualTick = active.ObservedEntryTicks[goalIndex];
        if (actualTick < 0)
        {
            return;
        }

        var telemetry = new EntryTelemetry(
            active.PreEntryWaitingTicks[goalIndex],
            active.PreEntryTurningTicks[goalIndex],
            active.PreEntryRetreatTicks[goalIndex]);
        foreach (FixedPathArrivalPredictor predictor in PredictorOrder)
        {
            if (!active.FinalPredictions.TryGetValue(
                    predictor,
                    out ForecastPrediction prediction))
            {
                continue;
            }

            AddSample(
                active,
                predictor,
                FixedPathArrivalForecastScope.FinalArrival,
                new ResolvedForecast(
                    prediction,
                    telemetry with
                    {
                        WaitingTicks = active.TotalWaitingTicks,
                        TurningTicks = active.TotalTurningTicks,
                        RetreatTicks = active.TotalRetreatTicks,
                    },
                    actualTick),
                termination);
        }
    }

    private void AddSample(
        ActivePrediction active,
        FixedPathArrivalPredictor predictor,
        FixedPathArrivalForecastScope scope,
        ResolvedForecast resolved,
        ArrivalPredictionPathTermination termination)
    {
        if (_samples.Count >= MaxPredictionSamples)
        {
            throw new InvalidOperationException(
                $"实验预测样本数超过上限 {MaxPredictionSamples}。");
        }

        _samples.Add(new FixedPathArrivalPredictionSample(
            _run,
            active.RobotId,
            active.Goal,
            active.PathHash,
            active.PathRevision,
            predictor,
            scope,
            resolved.Prediction.PredictionTick,
            resolved.Prediction.ForecastStartIndex,
            resolved.Prediction.TargetIndex,
            resolved.Prediction.Cell,
            resolved.Prediction.IdealEnterTick,
            resolved.Prediction.PredictedEnterTick,
            resolved.Prediction.LowerEnterTick,
            resolved.Prediction.UpperEnterTick,
            resolved.ActualEnterTick,
            resolved.Telemetry.WaitingTicks,
            resolved.Telemetry.TurningTicks,
            resolved.Telemetry.RetreatTicks,
            termination));
    }

    private ArrivalPredictionPathTermination ClassifyTermination(
        ActivePrediction active,
        FleetArrivalPredictionContext context)
    {
        if (context.ExecutionOutcome is { } outcome)
        {
            if (outcome.PathRevision is { } outcomeRevision &&
                outcomeRevision != active.PathRevision)
            {
                return ArrivalPredictionPathTermination.Replanned;
            }

            return outcome.Kind switch
            {
                PathExecutionOutcomeKind.Arrived =>
                    context.CurrentCell == active.Goal ||
                    outcome.Cell == active.Goal
                        ? ArrivalPredictionPathTermination.Arrived
                        : ArrivalPredictionPathTermination.Cleared,
                PathExecutionOutcomeKind.Cancelled =>
                    ArrivalPredictionPathTermination.Cancelled,
                PathExecutionOutcomeKind.Failed or
                    PathExecutionOutcomeKind.Rejected =>
                    ArrivalPredictionPathTermination.Failed,
                _ => ArrivalPredictionPathTermination.Cleared,
            };
        }

        if (context.DispatchState == DispatchState.Arrived &&
            context.CurrentCell == active.Goal)
        {
            return ArrivalPredictionPathTermination.Arrived;
        }

        if (context.ActivePath.Count > 0 &&
            context.PathRevision != active.PathRevision ||
            context.GoalCell is not null)
        {
            return ArrivalPredictionPathTermination.Replanned;
        }

        return ArrivalPredictionPathTermination.Cleared;
    }

    private WaitingAwareArrivalPredictionExperimentSummary BuildSummary()
    {
        var modelSummaries =
            new List<FixedPathArrivalModelSummary>(PredictorOrder.Length);
        foreach (FixedPathArrivalPredictor predictor in PredictorOrder)
        {
            FixedPathArrivalPredictionSample[] cellSamples = _samples
                .Where(sample =>
                    sample.Predictor == predictor &&
                    sample.Scope ==
                        FixedPathArrivalForecastScope.NextCell)
                .ToArray();
            FixedPathArrivalPredictionSample[] finalSamples = _samples
                .Where(sample =>
                    sample.Predictor == predictor &&
                    sample.Scope ==
                        FixedPathArrivalForecastScope.FinalArrival)
                .ToArray();
            modelSummaries.Add(new FixedPathArrivalModelSummary(
                predictor,
                ModelId(predictor),
                CalculateMetrics(cellSamples),
                CalculateMetrics(finalSamples),
                BuildCohorts(cellSamples),
                predictor == FixedPathArrivalPredictor.UncertaintyEnvelope
                    ? CalculateIntervalMetrics(_samples.Where(sample =>
                        sample.Predictor == predictor))
                    : FixedPathArrivalIntervalMetrics.Empty,
                _invalidatedPredictionCounts[predictor]));
        }

        return new WaitingAwareArrivalPredictionExperimentSummary(
            _run,
            _paths.Count,
            _predictionUnavailableCount,
            _paths.Count(path =>
                path.Termination ==
                    ArrivalPredictionPathTermination.Arrived),
            _paths.Count(path =>
                path.Termination ==
                    ArrivalPredictionPathTermination.Replanned),
            _paths.Count(path =>
                path.Termination ==
                    ArrivalPredictionPathTermination.Cancelled),
            _paths.Count(path =>
                path.Termination ==
                    ArrivalPredictionPathTermination.Failed),
            _paths.Count(path =>
                path.Termination ==
                    ArrivalPredictionPathTermination.Cleared),
            _paths.Count(path =>
                path.Termination ==
                    ArrivalPredictionPathTermination.TickLimit),
            _paths.Sum(path =>
                Math.Max(0, path.ExpectedCellCount - path.ObservedCellCount)),
            _missingOutcomeIdentityCount,
            StopwatchTicksToMilliseconds(_predictionElapsedTicks),
            modelSummaries.AsReadOnly(),
            _paths.AsReadOnly(),
            _samples.AsReadOnly(),
            _samples
                .OrderByDescending(sample => sample.AbsoluteErrorTicks)
                .ThenBy(sample => sample.Predictor)
                .ThenBy(sample => sample.RobotId, StringComparer.Ordinal)
                .ThenBy(sample => sample.PathRevision)
                .ThenBy(sample => sample.TargetCellIndex)
                .Take(WorstSampleLimit)
                .ToArray());
    }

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
        double[] absolute = signed
            .Select(Math.Abs)
            .ToArray();
        return new FixedPathArrivalErrorMetrics(
            samples.Length,
            signed.Average(),
            absolute.Average(),
            Percentile(absolute, 0.50),
            Percentile(absolute, 0.95),
            absolute.Max());
    }

    private static FixedPathArrivalIntervalMetrics CalculateIntervalMetrics(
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

    private static int FindPathIndex(
        IReadOnlyList<GridPosition> path,
        GridPosition cell,
        int preferredIndex)
    {
        if (preferredIndex >= 0 &&
            preferredIndex < path.Count &&
            path[preferredIndex] == cell)
        {
            return preferredIndex;
        }

        for (int index = 0; index < path.Count; index++)
        {
            if (path[index] == cell)
            {
                return index;
            }
        }

        return -1;
    }

    private static long CeilScaledTicks(long ticks, double factor)
    {
        if (ticks <= 0 || factor <= 0.0)
        {
            return 0;
        }

        double scaled = Math.Ceiling(ticks * factor);
        return !double.IsFinite(scaled) || scaled <= 0.0
            ? 0
            : scaled >= long.MaxValue
                ? long.MaxValue
                : (long)scaled;
    }

    private static long SaturatingAdd(long left, long right) =>
        left > long.MaxValue - right
            ? long.MaxValue
            : left + right;

    private static double StopwatchTicksToMilliseconds(long ticks) =>
        ticks <= 0
            ? 0.0
            : ticks * 1_000.0 / Stopwatch.Frequency;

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

    private readonly record struct EntryTelemetry(
        long WaitingTicks,
        long TurningTicks,
        long RetreatTicks);

    private readonly record struct ForecastPrediction(
        long PredictionTick,
        int ForecastStartIndex,
        int TargetIndex,
        GridPosition Cell,
        long IdealEnterTick,
        long PredictedEnterTick,
        long LowerEnterTick,
        long UpperEnterTick)
    {
        public static ForecastPrediction Create(
            long predictionTick,
            int forecastStartIndex,
            int targetIndex,
            GridPosition cell,
            long idealTick,
            long predictedTick,
            long lowerTick,
            long upperTick) =>
            new(
                predictionTick,
                forecastStartIndex,
                targetIndex,
                cell,
                idealTick,
                predictedTick,
                Math.Min(lowerTick, predictedTick),
                Math.Max(upperTick, predictedTick));
    }

    private sealed record ResolvedForecast(
        ForecastPrediction Prediction,
        EntryTelemetry Telemetry,
        long ActualEnterTick);

    private sealed class ActivePrediction
    {
        public ActivePrediction(
            FleetArrivalPredictionContext context,
            GridPosition goal,
            string pathHash,
            IReadOnlyList<ArrivalPredictionCellTiming> timings)
        {
            RobotId = context.RobotId;
            Path = context.ActivePath.ToArray();
            StartIndex = context.PathIndex;
            CurrentIndex = StartIndex;
            Goal = goal;
            PathHash = pathHash;
            PathRevision = context.PathRevision;
            PredictionTick = context.TickCount;
            StartDispatchState = context.DispatchState;
            LastContext = context;
            NextExpectedIndex = Math.Min(
                StartIndex + 1,
                Path.Count);
            ObservedEntryTicks = Enumerable.Repeat(-1L, Path.Count).ToArray();
            InitialIdealTicks = Enumerable.Repeat(-1L, Path.Count).ToArray();
            foreach (ArrivalPredictionCellTiming timing in timings)
            {
                InitialIdealTicks[timing.PathIndex] =
                    timing.PredictedEnterTick;
            }

            PreEntryWaitingTicks = new long[Path.Count];
            PreEntryTurningTicks = new long[Path.Count];
            PreEntryRetreatTicks = new long[Path.Count];
            ResolvedNextCell = PredictorOrder.ToDictionary(
                predictor => predictor,
                _ => new List<ResolvedForecast>());
        }

        public string RobotId { get; }

        public IReadOnlyList<GridPosition> Path { get; }

        public int StartIndex { get; }

        public int CurrentIndex { get; set; }

        public GridPosition Goal { get; }

        public string PathHash { get; }

        public long PathRevision { get; }

        public long PredictionTick { get; }

        public DispatchState StartDispatchState { get; }

        public int NextExpectedIndex { get; set; }

        public int SkippedCellCount { get; set; }

        public int UnexpectedCellCount { get; set; }

        public long[] ObservedEntryTicks { get; }

        public long[] InitialIdealTicks { get; }

        public long[] PreEntryWaitingTicks { get; }

        public long[] PreEntryTurningTicks { get; }

        public long[] PreEntryRetreatTicks { get; }

        public long PendingWaitingTicks { get; set; }

        public long PendingTurningTicks { get; set; }

        public long PendingRetreatTicks { get; set; }

        public long TotalWaitingTicks { get; set; }

        public long TotalTurningTicks { get; set; }

        public long TotalRetreatTicks { get; set; }

        public bool RetreatObserved { get; set; }

        public FleetArrivalPredictionContext LastContext { get; set; }

        public Dictionary<
            FixedPathArrivalPredictor,
            ForecastPrediction> PendingNextCell { get; set; } = [];

        public Dictionary<
            FixedPathArrivalPredictor,
            ForecastPrediction> FinalPredictions { get; set; } = [];

        public Dictionary<
            FixedPathArrivalPredictor,
            List<ResolvedForecast>> ResolvedNextCell { get; }

        public EntryTelemetry LastEntryTelemetry { get; private set; }

        public EntryTelemetry RecordEntry(int index, long tick)
        {
            if (index < 0 || index >= Path.Count)
            {
                throw new ArgumentOutOfRangeException(nameof(index));
            }

            if (ObservedEntryTicks[index] < 0)
            {
                ObservedEntryTicks[index] = tick;
                PreEntryWaitingTicks[index] = PendingWaitingTicks;
                PreEntryTurningTicks[index] = PendingTurningTicks;
                PreEntryRetreatTicks[index] = PendingRetreatTicks;
                LastEntryTelemetry = new EntryTelemetry(
                    PendingWaitingTicks,
                    PendingTurningTicks,
                    PendingRetreatTicks);
                PendingWaitingTicks = 0;
                PendingTurningTicks = 0;
                PendingRetreatTicks = 0;
                NextExpectedIndex = index + 1;
            }

            return LastEntryTelemetry;
        }

        public EntryTelemetry RecordGoalEntry(int index, long tick)
        {
            if (ObservedEntryTicks[index] >= 0)
            {
                return LastEntryTelemetry;
            }

            return RecordEntry(index, tick);
        }
    }
}
