using System.Security.Cryptography;
using System.Text;
using RobotSim.Core.Map;
using RobotSim.Core.Pathfinding;
using RobotSim.Core.Robots;

namespace RobotSim.Core.Simulation;

/// <summary>一次到达时刻预测实验运行的固定元信息。</summary>
public sealed record ArrivalPredictionExperimentRequest
{
    public ArrivalPredictionExperimentRequest(
        string runId,
        string venueId,
        string mapFingerprint,
        int robotCount,
        string taskFlow,
        int seed)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(runId);
        ArgumentException.ThrowIfNullOrWhiteSpace(venueId);
        ArgumentException.ThrowIfNullOrWhiteSpace(mapFingerprint);
        ArgumentException.ThrowIfNullOrWhiteSpace(taskFlow);
        if (robotCount < 1 || seed < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(robotCount),
                "实验运行必须包含至少一台机器人，种子不得为负。");
        }

        RunId = runId.Trim();
        VenueId = venueId.Trim();
        MapFingerprint = mapFingerprint.Trim();
        RobotCount = robotCount;
        TaskFlow = taskFlow.Trim();
        Seed = seed;
    }

    public string RunId { get; }

    public string VenueId { get; }

    public string MapFingerprint { get; }

    public int RobotCount { get; }

    public string TaskFlow { get; }

    public int Seed { get; }
}

/// <summary>
/// 实验观测在拍末读取的单车预测上下文。
/// </summary>
/// <remarks>
/// 该对象只服务于实验记录，不参与规划、交通仲裁、执行推进或任务状态。
/// <see cref="ActivePath"/> 是 EXEC 当前持有路径的只读视图。
/// </remarks>
public sealed record FleetArrivalPredictionContext(
    long TickCount,
    double SimulatedSeconds,
    double StepSeconds,
    string RobotId,
    Pose2D Pose,
    GridPosition? CurrentCell,
    DispatchState DispatchState,
    GridPosition? GoalCell,
    PathExecutionOutcome? ExecutionOutcome,
    long PathRevision,
    int PathIndex,
    IReadOnlyList<GridPosition> ActivePath,
    PathExecutionSegmentPhase SegmentPhase,
    bool HasDeadlockRetreat,
    GridPosition? DeadlockRetreatTarget,
    long WaitingSinceTick,
    string? WaitingForRobotId,
    GridPosition? BlockedCell,
    PathMotionParameters? Motion);

/// <summary>理想格到达时刻预测模型输出的一格时间。</summary>
public readonly record struct ArrivalPredictionCellTiming(
    int PathIndex,
    GridPosition Cell,
    double PredictedElapsedSeconds,
    long PredictedEnterTick);

/// <summary>
/// EXP-0008 的首版理想到达时刻模型。
/// </summary>
/// <remarks>
/// 模型假设：从当前路径游标所在格心出发，同向段使用梯形加减速，
/// 每次折线执行一次停车转向；预测事件是进入目标格的边界时刻，与拍末
/// `ValidCell` 首次变化保持同一定义。它不预测交通等待、重规划或死锁退让，
/// 既用于建立“当前理想估计器与真实执行”的误差基线，也用于候选的阻塞释放 ETA 比较；
/// 它不是未来格子的时间窗所有权，也不能替代交通控制器的实际授权。
/// </remarks>
public static class ArrivalPredictionTimeModel
{
    public const string ModelId = "cell-entry-ideal-v1";

    private const double TickEpsilon = 1e-9;

    public static bool TryPredict(
        GridMap map,
        IReadOnlyList<GridPosition> path,
        int startIndex,
        double initialHeadingRadians,
        PathMotionParameters? motion,
        long predictionTick,
        double stepSeconds,
        out IReadOnlyList<ArrivalPredictionCellTiming> timings)
    {
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(path);
        if (path.Count == 0 ||
            startIndex < 0 ||
            startIndex >= path.Count ||
            !double.IsFinite(initialHeadingRadians) ||
            predictionTick < 0 ||
            !double.IsFinite(stepSeconds) ||
            stepSeconds <= 0.0)
        {
            timings = Array.Empty<ArrivalPredictionCellTiming>();
            return false;
        }

        if (motion is not { } parameters ||
            !(parameters.MaxSpeedMps > 0.0) ||
            !double.IsFinite(parameters.MaxSpeedMps) ||
            !(parameters.AccelerationMps2 > 0.0) ||
            !double.IsFinite(parameters.AccelerationMps2) ||
            !(parameters.AngularSpeedDegPerSec > 0.0) ||
            !double.IsFinite(parameters.AngularSpeedDegPerSec))
        {
            timings = Array.Empty<ArrivalPredictionCellTiming>();
            return false;
        }

        var result = new List<ArrivalPredictionCellTiming>(
            path.Count - startIndex)
        {
            new(
                startIndex,
                path[startIndex],
                PredictedElapsedSeconds: 0.0,
                PredictedEnterTick: predictionTick),
        };
        if (startIndex == path.Count - 1)
        {
            timings = result.AsReadOnly();
            return true;
        }

        if (!GridNeighbors.TryGetDirection(
                path[startIndex],
                path[startIndex + 1],
                out int direction))
        {
            timings = Array.Empty<ArrivalPredictionCellTiming>();
            return false;
        }

        double elapsedSeconds = RadiansToSeconds(
            Math.Abs(Pose2D.ShortestDeltaRadians(
                initialHeadingRadians,
                DirectionRadians(direction))),
            parameters.AngularSpeedDegPerSec);
        if (!double.IsFinite(elapsedSeconds))
        {
            timings = Array.Empty<ArrivalPredictionCellTiming>();
            return false;
        }

        int runStart = startIndex + 1;
        while (runStart < path.Count)
        {
            if (!GridNeighbors.TryGetDirection(
                    path[runStart - 1],
                    path[runStart],
                    out int runDirection))
            {
                timings = Array.Empty<ArrivalPredictionCellTiming>();
                return false;
            }

            int runEnd = runStart;
            while (runEnd + 1 < path.Count &&
                   GridNeighbors.TryGetDirection(
                       path[runEnd],
                       path[runEnd + 1],
                       out int nextDirection) &&
                   nextDirection == runDirection)
            {
                runEnd++;
            }

            int runCells = runEnd - runStart + 1;
            double segmentDistance = runCells * map.CellSizeMeters;
            double segmentSeconds = TrapezoidSeconds(
                segmentDistance,
                parameters.MaxSpeedMps,
                parameters.AccelerationMps2);
            if (!double.IsFinite(segmentSeconds))
            {
                timings = Array.Empty<ArrivalPredictionCellTiming>();
                return false;
            }

            for (int offset = 1; offset <= runCells; offset++)
            {
                int pathIndex = runStart + offset - 1;
                double distanceToCellEntry =
                    (offset - 0.5) * map.CellSizeMeters;
                double elapsedToCell = elapsedSeconds +
                    TimeAtDistanceSeconds(
                        distanceToCellEntry,
                        segmentDistance,
                        segmentSeconds,
                        parameters.MaxSpeedMps,
                        parameters.AccelerationMps2);
                if (!double.IsFinite(elapsedToCell))
                {
                    timings = Array.Empty<ArrivalPredictionCellTiming>();
                    return false;
                }

                result.Add(new ArrivalPredictionCellTiming(
                    pathIndex,
                    path[pathIndex],
                    elapsedToCell,
                    AddTicks(
                        predictionTick,
                        CeilTicks(elapsedToCell, stepSeconds))));
            }

            elapsedSeconds += segmentSeconds;
            runStart = runEnd + 1;
            if (runStart >= path.Count)
            {
                continue;
            }

            if (!GridNeighbors.TryGetDirection(
                    path[runStart - 1],
                    path[runStart],
                    out int followingDirection))
            {
                timings = Array.Empty<ArrivalPredictionCellTiming>();
                return false;
            }

            elapsedSeconds += RadiansToSeconds(
                Math.Abs(Pose2D.ShortestDeltaRadians(
                    DirectionRadians(runDirection),
                    DirectionRadians(followingDirection))),
                parameters.AngularSpeedDegPerSec);
            if (!double.IsFinite(elapsedSeconds))
            {
                timings = Array.Empty<ArrivalPredictionCellTiming>();
                return false;
            }
        }

        timings = result.AsReadOnly();
        return true;
    }

    private static double TimeAtDistanceSeconds(
        double distanceMeters,
        double totalDistanceMeters,
        double totalSeconds,
        double maxSpeedMps,
        double accelerationMps2)
    {
        if (distanceMeters <= 0.0)
        {
            return 0.0;
        }

        double clampedDistance = Math.Min(
            distanceMeters,
            Math.Max(0.0, totalDistanceMeters));
        double accelerationDistance = Math.Min(
            totalDistanceMeters / 2.0,
            maxSpeedMps * maxSpeedMps /
            (2.0 * accelerationMps2));
        if (clampedDistance <= accelerationDistance)
        {
            return Math.Sqrt(
                2.0 * clampedDistance / accelerationMps2);
        }

        double decelerationStart = totalDistanceMeters -
            accelerationDistance;
        if (clampedDistance <= decelerationStart)
        {
            return (maxSpeedMps / accelerationMps2) +
                ((clampedDistance - accelerationDistance) /
                 maxSpeedMps);
        }

        double remainingDistance =
            Math.Max(0.0, totalDistanceMeters - clampedDistance);
        return Math.Max(
            0.0,
            totalSeconds -
            Math.Sqrt(
                2.0 * remainingDistance / accelerationMps2));
    }

    private static double TrapezoidSeconds(
        double distanceMeters,
        double maxSpeedMps,
        double accelerationMps2)
    {
        if (distanceMeters <= 0.0)
        {
            return 0.0;
        }

        double triangularPeak = Math.Sqrt(
            accelerationMps2 * distanceMeters);
        if (triangularPeak <= maxSpeedMps)
        {
            return 2.0 * triangularPeak / accelerationMps2;
        }

        double accelerationDistance =
            maxSpeedMps * maxSpeedMps / accelerationMps2;
        return
            (2.0 * maxSpeedMps / accelerationMps2) +
            (Math.Max(0.0, distanceMeters - accelerationDistance) /
             maxSpeedMps);
    }

    private static double RadiansToSeconds(
        double radians,
        double angularSpeedDegPerSec) =>
        radians / (angularSpeedDegPerSec * Math.PI / 180.0);

    private static double DirectionRadians(int direction) => direction switch
    {
        0 => -Math.PI / 2.0,
        1 => 0.0,
        2 => Math.PI / 2.0,
        3 => Math.PI,
        _ => double.NaN,
    };

    private static long CeilTicks(double seconds, double stepSeconds)
    {
        double ticks = Math.Ceiling(
            (seconds / stepSeconds) - TickEpsilon);
        if (!double.IsFinite(ticks) || ticks < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(seconds));
        }

        return ticks >= long.MaxValue
            ? long.MaxValue
            : (long)ticks;
    }

    private static long AddTicks(long left, long right) =>
        left > long.MaxValue - right
            ? long.MaxValue
            : left + right;
}

/// <summary>预测路径的终止分类。</summary>
public enum ArrivalPredictionPathTermination
{
    Active = 0,
    Arrived = 1,
    Replanned = 2,
    Cancelled = 3,
    Failed = 4,
    Cleared = 5,
    TickLimit = 6,
}

/// <summary>Arrived 路径无法形成最终到达误差样本的原因。</summary>
public enum ArrivalFinalSampleIssue
{
    None = 0,
    NotArrived = 1,
    PredictedFinalMissing = 2,
    TerminalCellDoesNotMatchGoal = 3,
    ActualFinalEntryMissing = 4,
}

/// <summary>一条路径级预测及实际执行结果。</summary>
public sealed record ArrivalPredictionPathObservation(
    ArrivalPredictionExperimentRequest Run,
    string RobotId,
    GridPosition GoalCell,
    string PathHash,
    long PathRevision,
    long PredictionTick,
    int StartPathIndex,
    int ExpectedCellCount,
    int ObservedCellCount,
    int SkippedCellCount,
    int UnexpectedCellCount,
    long WaitingTicks,
    long TurningTicks,
    long RetreatTicks,
    long? PredictedFinalArrivalTick,
    long? ActualFinalArrivalTick,
    ArrivalPredictionPathTermination Termination,
    ArrivalFinalSampleIssue FinalSampleIssue,
    DispatchState StartDispatchState,
    DispatchState TerminalDispatchState,
    GridPosition? TerminalCurrentCell,
    GridPosition? TerminalGoalCell,
    long? TerminationTick,
    string? OutcomeCode,
    string? OutcomeReason);

/// <summary>一格预测与实际进入时刻的成对样本。</summary>
public sealed record ArrivalPredictionCellSample(
    ArrivalPredictionExperimentRequest Run,
    string RobotId,
    GridPosition GoalCell,
    string PathHash,
    long PathRevision,
    long PredictionTick,
    int CellIndex,
    GridPosition Cell,
    long PredictedEnterTick,
    long ActualEnterTick,
    long WaitingTicks,
    long TurningTicks,
    long RetreatTicks,
    ArrivalPredictionPathTermination PathTermination,
    DispatchState StartDispatchState,
    DispatchState TerminalDispatchState,
    bool IsGoalCell)
{
    public long SignedErrorTicks => ActualEnterTick - PredictedEnterTick;

    public long AbsoluteErrorTicks => Math.Abs(SignedErrorTicks);
}

/// <summary>EXP-0008 一次运行的可复算汇总。</summary>
public sealed record ArrivalPredictionExperimentSummary(
    ArrivalPredictionExperimentRequest Run,
    int PredictedPathCount,
    int PredictionUnavailableCount,
    int ArrivedPathCount,
    int ReplannedPathCount,
    int CancelledPathCount,
    int FailedPathCount,
    int ClearedPathCount,
    int TickLimitPathCount,
    int CellSampleCount,
    int UnobservedCellCount,
    double MeanSignedErrorTicks,
    double MeanAbsoluteErrorTicks,
    double P50AbsoluteErrorTicks,
    double P95AbsoluteErrorTicks,
    double MaxAbsoluteErrorTicks,
    int FinalArrivalSampleCount,
    double MeanAbsoluteFinalArrivalErrorTicks,
    double P95AbsoluteFinalArrivalErrorTicks,
    double MaxAbsoluteFinalArrivalErrorTicks,
    IReadOnlyList<ArrivalPredictionPathObservation> Paths,
    IReadOnlyList<ArrivalPredictionCellSample> CellSamples,
    IReadOnlyList<ArrivalPredictionCellSample> WorstCellSamples)
{
    /// <summary>
    /// 已分类为 Arrived、但缺少可比预计/实际最终时刻的路径数。
    /// 这些路径不从 Arrived 计数中删除，也不伪造最终到达误差。
    /// </summary>
    public int ArrivedWithoutFinalSampleCount =>
        Paths.Count(path =>
            path.Termination ==
                ArrivalPredictionPathTermination.Arrived &&
            path.FinalSampleIssue != ArrivalFinalSampleIssue.None);
}

/// <summary>
/// EXP-0008 的拍末观测器。调用方每拍推进 Fleet 后显式调用 <see cref="Observe"/>。
/// </summary>
/// <remarks>
/// 观测器不注入 Fleet，不改变推进顺序和默认策略。数据量有硬上限，
/// 超限时显式抛出而不是静默截断。
/// </remarks>
public sealed class ArrivalPredictionExperimentObserver
{
    public const int MaxTrackedPaths = 100_000;
    public const int MaxCellSamples = 2_000_000;
    public const int WorstSampleLimit = 64;

    private readonly ArrivalPredictionExperimentRequest _run;
    private readonly GridMap _map;
    private readonly PathMotionParameters _motion;
    private readonly Dictionary<string, ActivePrediction> _active =
        new(StringComparer.Ordinal);
    private readonly List<ArrivalPredictionPathObservation> _paths = [];
    private readonly List<ArrivalPredictionCellSample> _cellSamples = [];
    private int _predictionUnavailableCount;
    private bool _completed;

    public ArrivalPredictionExperimentObserver(
        ArrivalPredictionExperimentRequest run,
        GridMap map,
        PathMotionParameters motion)
    {
        _run = run ?? throw new ArgumentNullException(nameof(run));
        _map = map ?? throw new ArgumentNullException(nameof(map));
        _motion = motion;
    }

    /// <summary>读取当前运行累计的已成对格样本，仅供实验汇总。</summary>
    public IReadOnlyList<ArrivalPredictionCellSample> CellSamples =>
        _cellSamples.AsReadOnly();

    /// <summary>消费同一拍全部机器人的只读上下文。</summary>
    public void Observe(
        IReadOnlyList<FleetArrivalPredictionContext> contexts)
    {
        ArgumentNullException.ThrowIfNull(contexts);
        if (_completed)
        {
            throw new InvalidOperationException(
                "到达预测实验观测器已经完成，不能继续采样。");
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

    /// <summary>结束观测并返回汇总；仍在执行的路径记为 TickLimit。</summary>
    public ArrivalPredictionExperimentSummary Complete()
    {
        if (_completed)
        {
            throw new InvalidOperationException(
                "到达预测实验观测器只能完成一次。");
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

        if (_cellSamples.Count >= MaxCellSamples)
        {
            throw new InvalidOperationException(
                $"实验格样本数超过上限 {MaxCellSamples}。");
        }

        if (context.GoalCell is not { } goal ||
            !ArrivalPredictionTimeModel.TryPredict(
                _map,
                context.ActivePath,
                context.PathIndex,
                context.Pose.ThetaRadians,
                context.Motion ?? _motion,
                context.TickCount,
                context.StepSeconds,
                out IReadOnlyList<ArrivalPredictionCellTiming> timings))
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
        ObserveSamePath(active, context);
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
        if (currentIndex == active.NextExpectedIndex &&
            currentIndex < active.Path.Count)
        {
            active.RecordEntry(currentIndex, context.TickCount);
            active.NextExpectedIndex++;
        }
        else if (currentIndex > active.NextExpectedIndex)
        {
            active.SkippedCellCount +=
                currentIndex - active.NextExpectedIndex;
            active.RecordEntry(currentIndex, context.TickCount);
            active.NextExpectedIndex = currentIndex + 1;
        }

        int telemetryIndex = currentIndex >= 0
            ? currentIndex
            : Math.Max(0, Math.Min(
                active.NextExpectedIndex - 1,
                active.Path.Count - 1));
        if (context.DispatchState == DispatchState.Waiting)
        {
            active.WaitingTicks[telemetryIndex]++;
            active.TotalWaitingTicks++;
            active.PendingWaitingTicks++;
        }

        if (context.SegmentPhase ==
            PathExecutionSegmentPhase.Turning)
        {
            active.TurningTicks[telemetryIndex]++;
            active.TotalTurningTicks++;
            active.PendingTurningTicks++;
        }

        if (context.DispatchState == DispatchState.Recovering ||
            context.HasDeadlockRetreat)
        {
            active.RetreatTicks[telemetryIndex]++;
            active.TotalRetreatTicks++;
            active.PendingRetreatTicks++;
        }

        if (currentIndex < 0 &&
            active.Path.All(cell => cell != currentCell))
        {
            active.UnexpectedCellCount++;
        }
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

        if (termination == ArrivalPredictionPathTermination.Arrived)
        {
            int goalIndex = active.Path.Count - 1;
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
                active.RecordEntry(goalIndex, outcomeTick);
            }
            else if (context.CurrentCell == active.Goal && goalIndex >= 0)
            {
                active.RecordEntry(goalIndex, context.TickCount);
            }
        }

        long finalIndex = active.Path.Count - 1;
        ArrivalPredictionCellTiming? predictedFinalTiming = null;
        foreach (ArrivalPredictionCellTiming timing in active.Timings)
        {
            if (timing.PathIndex == finalIndex)
            {
                predictedFinalTiming = timing;
                break;
            }
        }

        long? predictedFinal = predictedFinalTiming is { } finalTiming
            ? finalTiming.PredictedEnterTick
            : null;
        long finalTick = active.ObservedEntryTicks[finalIndex];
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
        int expectedCount = Math.Max(0, active.Path.Count - active.StartIndex - 1);
        if (_cellSamples.Count + observedCount > MaxCellSamples)
        {
            throw new InvalidOperationException(
                $"实验格样本数超过上限 {MaxCellSamples}。");
        }

        if (_paths.Count >= MaxTrackedPaths)
        {
            throw new InvalidOperationException(
                $"实验路径数超过上限 {MaxTrackedPaths}。");
        }

        for (int index = active.StartIndex + 1;
             index < active.Path.Count;
             index++)
        {
            long actualTick = active.ObservedEntryTicks[index];
            if (actualTick < 0)
            {
                continue;
            }

            ArrivalPredictionCellTiming predicted =
                active.Timings.First(item => item.PathIndex == index);
            _cellSamples.Add(new ArrivalPredictionCellSample(
                _run,
                robotId,
                active.Goal,
                active.PathHash,
                active.PathRevision,
                active.PredictionTick,
                index,
                active.Path[index],
                predicted.PredictedEnterTick,
                actualTick,
                active.PreEntryWaitingTicks[index],
                active.PreEntryTurningTicks[index],
                active.PreEntryRetreatTicks[index],
                termination,
                active.StartDispatchState,
                context.DispatchState,
                index == active.Path.Count - 1));
        }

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

    private ArrivalPredictionExperimentSummary BuildSummary()
    {
        double[] signedErrors = _cellSamples
            .Select(sample => (double)sample.SignedErrorTicks)
            .ToArray();
        double[] absoluteErrors = _cellSamples
            .Select(sample => (double)sample.AbsoluteErrorTicks)
            .ToArray();
        double[] finalErrors = _paths
            .Where(path =>
                path.Termination ==
                    ArrivalPredictionPathTermination.Arrived &&
                path.PredictedFinalArrivalTick is not null &&
                path.ActualFinalArrivalTick is not null)
            .Select(path => Math.Abs(
                (double)path.ActualFinalArrivalTick!.Value -
                path.PredictedFinalArrivalTick!.Value))
            .ToArray();

        return new ArrivalPredictionExperimentSummary(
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
            _cellSamples.Count,
            _paths.Sum(path =>
                Math.Max(0, path.ExpectedCellCount - path.ObservedCellCount)),
            signedErrors.Length == 0 ? double.NaN : signedErrors.Average(),
            absoluteErrors.Length == 0
                ? double.NaN
                : absoluteErrors.Average(),
            Percentile(absoluteErrors, 0.50),
            Percentile(absoluteErrors, 0.95),
            absoluteErrors.Length == 0 ? double.NaN : absoluteErrors.Max(),
            finalErrors.Length,
            finalErrors.Length == 0 ? double.NaN : finalErrors.Average(),
            Percentile(finalErrors, 0.95),
            finalErrors.Length == 0 ? double.NaN : finalErrors.Max(),
            _paths.AsReadOnly(),
            _cellSamples.AsReadOnly(),
            _cellSamples
                .OrderByDescending(sample => sample.AbsoluteErrorTicks)
                .ThenBy(sample => sample.RobotId, StringComparer.Ordinal)
                .ThenBy(sample => sample.PathRevision)
                .ThenBy(sample => sample.CellIndex)
                .Take(WorstSampleLimit)
                .ToArray());
    }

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

    private sealed class ActivePrediction
    {
        public ActivePrediction(
            FleetArrivalPredictionContext context,
            GridPosition goal,
            string pathHash,
            IReadOnlyList<ArrivalPredictionCellTiming> timings)
        {
            Path = context.ActivePath.ToArray();
            StartIndex = context.PathIndex;
            Goal = goal;
            PathHash = pathHash;
            PathRevision = context.PathRevision;
            PredictionTick = context.TickCount;
            StartDispatchState = context.DispatchState;
            Timings = timings;
            NextExpectedIndex = Math.Min(
                StartIndex + 1,
                Path.Count);
            ObservedEntryTicks = Enumerable.Repeat(-1L, Path.Count).ToArray();
            WaitingTicks = new long[Path.Count];
            TurningTicks = new long[Path.Count];
            RetreatTicks = new long[Path.Count];
            PreEntryWaitingTicks = new long[Path.Count];
            PreEntryTurningTicks = new long[Path.Count];
            PreEntryRetreatTicks = new long[Path.Count];
            LastContext = context;
        }

        public IReadOnlyList<GridPosition> Path { get; }

        public int StartIndex { get; }

        public GridPosition Goal { get; }

        public string PathHash { get; }

        public long PathRevision { get; }

        public long PredictionTick { get; }

        public DispatchState StartDispatchState { get; }

        public IReadOnlyList<ArrivalPredictionCellTiming> Timings { get; }

        public int NextExpectedIndex { get; set; }

        public int SkippedCellCount { get; set; }

        public int UnexpectedCellCount { get; set; }

        public long[] ObservedEntryTicks { get; }

        public long[] WaitingTicks { get; }

        public long[] TurningTicks { get; }

        public long[] RetreatTicks { get; }

        public long[] PreEntryWaitingTicks { get; }

        public long[] PreEntryTurningTicks { get; }

        public long[] PreEntryRetreatTicks { get; }

        public long TotalWaitingTicks { get; set; }

        public long TotalTurningTicks { get; set; }

        public long TotalRetreatTicks { get; set; }

        public long PendingWaitingTicks { get; set; }

        public long PendingTurningTicks { get; set; }

        public long PendingRetreatTicks { get; set; }

        public FleetArrivalPredictionContext LastContext { get; set; }

        public void RecordEntry(int index, long tick)
        {
            if (ObservedEntryTicks[index] < 0)
            {
                ObservedEntryTicks[index] = tick;
                PreEntryWaitingTicks[index] = PendingWaitingTicks;
                PreEntryTurningTicks[index] = PendingTurningTicks;
                PreEntryRetreatTicks[index] = PendingRetreatTicks;
                PendingWaitingTicks = 0;
                PendingTurningTicks = 0;
                PendingRetreatTicks = 0;
            }
        }
    }
}

internal static class StablePathHash
{
    public static string Compute(
        GridPosition goal,
        IReadOnlyList<GridPosition> path)
    {
        var canonical = new StringBuilder();
        canonical.Append(goal.Row)
            .Append(',')
            .Append(goal.Column)
            .Append('|');
        foreach (GridPosition cell in path)
        {
            canonical.Append(cell.Row)
                .Append(',')
                .Append(cell.Column)
                .Append(';');
        }

        byte[] hash = SHA256.HashData(
            Encoding.UTF8.GetBytes(canonical.ToString()));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
