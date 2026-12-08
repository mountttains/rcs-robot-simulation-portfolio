using RobotSim.Core.Map;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Simulation;

/// <summary>EXP-0048 预测的交通冲突事件。</summary>
public enum TrafficEventPredictionEventType
{
    Waiting = 0,
    GoalCellWaiting = 1,
    ConflictReplan = 2,
    Retreat = 3,
}

/// <summary>EXP-0048 的实验配置臂。</summary>
public enum TrafficEventPredictionArm
{
    ProductionDefault = 0,
    EventReplanPersistentBlock60 = 1,
}

/// <summary>EXP-0048 的固定评分候选。</summary>
public enum TrafficEventPredictionModel
{
    OverlapBaseline = 0,
    StructuralPressure = 1,
    StructuralTrend = 2,
}

/// <summary>单次预测 horizon 的标签状态。</summary>
public enum TrafficEventPredictionLabel
{
    Pending = 0,
    Positive = 1,
    Negative = 2,
    Censored = 3,
}

/// <summary>删失原因。</summary>
public enum TrafficEventPredictionCensorReason
{
    None = 0,
    PathRevisionChanged = 1,
    PathEnded = 2,
    ExperimentEnded = 3,
}

/// <summary>一次实验运行的固定元信息。</summary>
public sealed record TrafficEventPredictionRequest(
    string RunId,
    string ArmId,
    TrafficEventPredictionArm Arm,
    string VenueId,
    string MapFingerprint,
    int RobotCount,
    string TaskFlow,
    int Seed);

/// <summary>预测检查点可用的安全特征，不包含事件发生后的等待或阻塞事实。</summary>
public sealed record TrafficEventPredictionFeatures(
    int OverlapCells,
    int OccupiedRouteCells,
    int OccupiedIntersectionCells,
    int RouteQueueRobots,
    int RecentWaitRobotTicks,
    int RemainingPathCells,
    int RobotCount,
    bool ImmediateNextCellOccupied);

/// <summary>一个检查点在一个 horizon/事件类型上的完成标签。</summary>
public sealed record TrafficEventPredictionLabelResult(
    TrafficEventPredictionEventType EventType,
    int HorizonTicks,
    TrafficEventPredictionLabel Label,
    long? EventTick,
    TrafficEventPredictionCensorReason CensorReason);

/// <summary>一个预测检查点及其多标签结果。</summary>
public sealed record TrafficEventPredictionCheckpoint(
    TrafficEventPredictionRequest Run,
    string RobotId,
    GridPosition GoalCell,
    string PathHash,
    long PathRevision,
    long PredictionTick,
    TrafficEventPredictionFeatures Features,
    IReadOnlyList<TrafficEventPredictionLabelResult> Labels);

/// <summary>一次交通冲突事件起点。</summary>
public sealed record TrafficEventPredictionOnset(
    TrafficEventPredictionRequest Run,
    string RobotId,
    string PathHash,
    long PathRevision,
    TrafficEventPredictionEventType EventType,
    long EventTick);

/// <summary>EXP-0048 单次运行的观察结果。</summary>
public sealed record TrafficEventPredictionRunSummary(
    TrafficEventPredictionRequest Request,
    IReadOnlyList<TrafficEventPredictionCheckpoint> Checkpoints,
    IReadOnlyList<TrafficEventPredictionOnset> Events,
    int CompletedTaskCount,
    int ConflictCount,
    int EventReplanAttemptCount,
    int EventReplanInstalledCount,
    int EventReplanSkippedUnchangedCount,
    int EventReplanQualityRejectedCount)
{
    public int PathRevisionChangeCount => Checkpoints
        .GroupBy(checkpoint => new
        {
            checkpoint.RobotId,
            checkpoint.PathRevision,
        })
        .Count();
}

/// <summary>
/// EXP-0048 固定检查点事件观察器。
/// </summary>
/// <remarks>
/// 预测特征只从检查点之前或当前 tick 的安全快照读取。等待起点、阻塞格、
/// 退让原因和未来事件只写入标签及事后指标，不参与特征评分。
/// </remarks>
public sealed class TrafficEventPredictionObserver
{
    public const int CheckpointIntervalTicks = 30;
    public const int MaxCheckpoints = 1_000_000;
    public static IReadOnlyList<int> Horizons { get; } = [60, 120, 300];

    private static readonly TrafficEventPredictionEventType[] EventTypes =
    [
        TrafficEventPredictionEventType.Waiting,
        TrafficEventPredictionEventType.GoalCellWaiting,
        TrafficEventPredictionEventType.ConflictReplan,
        TrafficEventPredictionEventType.Retreat,
    ];

    private readonly TrafficEventPredictionRequest _request;
    private readonly IntersectionMap _intersections;
    private readonly Dictionary<string, PathTrack> _tracks =
        new(StringComparer.Ordinal);
    private readonly Dictionary<string, DispatchState> _previousStates =
        new(StringComparer.Ordinal);
    private readonly Dictionary<string, bool> _previousRetreat =
        new(StringComparer.Ordinal);
    private readonly Dictionary<string, bool> _previousGoalCellWaiting =
        new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _previousEventReplanCounts =
        new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _previousPathRevisions =
        new(StringComparer.Ordinal);
    private readonly SortedDictionary<long, int> _waitingRobotCounts = [];
    private readonly HashSet<EventIdentity> _recordedEvents = [];
    private readonly List<TrafficEventPredictionCheckpoint> _checkpoints = [];
    private readonly List<TrafficEventPredictionOnset> _events = [];
    private bool _completed;

    public TrafficEventPredictionObserver(
        TrafficEventPredictionRequest request,
        IntersectionMap intersections)
    {
        _request = request ?? throw new ArgumentNullException(nameof(request));
        _intersections = intersections ??
            throw new ArgumentNullException(nameof(intersections));
    }

    /// <summary>读取当前已完成检查点。</summary>
    public IReadOnlyList<TrafficEventPredictionCheckpoint> Checkpoints =>
        _checkpoints.AsReadOnly();

    /// <summary>读取当前已识别事件。</summary>
    public IReadOnlyList<TrafficEventPredictionOnset> Events =>
        _events.AsReadOnly();

    /// <summary>消费同一拍上下文、只读快照和逐车事件重规划观察。</summary>
    public void Observe(
        IReadOnlyList<FleetArrivalPredictionContext> contexts,
        FleetSnapshot snapshot,
        IReadOnlyDictionary<string, EventReplanObservation> eventReplans)
    {
        ArgumentNullException.ThrowIfNull(contexts);
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(eventReplans);
        if (_completed)
        {
            throw new InvalidOperationException(
                "交通事件预测观察器已经完成。");
        }
        if (snapshot.TickCount < 0 ||
            contexts.Any(context => context.TickCount != snapshot.TickCount))
        {
            throw new ArgumentException(
                "车快照、上下文和交通事件预测 tick 必须一致。",
                nameof(contexts));
        }

        long tick = snapshot.TickCount;
        UpdateWaitingHistory(tick, snapshot);
        Dictionary<string, AgvSnapshot> snapshots = snapshot.Robots
            .ToDictionary(robot => robot.RobotId, StringComparer.Ordinal);

        foreach (FleetArrivalPredictionContext context in contexts
                     .OrderBy(item => item.RobotId, StringComparer.Ordinal))
        {
            if (!snapshots.TryGetValue(
                    context.RobotId,
                    out AgvSnapshot robotSnapshot))
            {
                throw new ArgumentException(
                    $"缺少机器人 {context.RobotId} 的同步快照。",
                    nameof(snapshot));
            }
            eventReplans.TryGetValue(
                context.RobotId,
                out EventReplanObservation eventReplan);

            DetectEvents(
                context,
                robotSnapshot,
                eventReplan,
                tick);
            UpdatePathTrack(
                context,
                robotSnapshot,
                contexts,
                snapshots,
                tick);
            _previousStates[context.RobotId] =
                context.DispatchState;
            _previousRetreat[context.RobotId] =
                HasRetreat(context, robotSnapshot);
            _previousGoalCellWaiting[context.RobotId] =
                IsGoalCellWaiting(context, robotSnapshot);
            _previousEventReplanCounts[context.RobotId] =
                eventReplan.Count;
            _previousPathRevisions[context.RobotId] =
                context.PathRevision;
        }

        foreach (string robotId in _tracks.Keys
                     .Except(
                         contexts.Select(context => context.RobotId),
                         StringComparer.Ordinal)
                     .ToArray())
        {
            FinalizeTrack(
                robotId,
                TrafficEventPredictionCensorReason.PathEnded,
                tick);
        }
    }

    /// <summary>结束观察；尚未到期的标签记为实验结束删失。</summary>
    public TrafficEventPredictionRunSummary Complete(
        int completedTaskCount,
        int conflictCount,
        FleetRuntimeMetrics metrics)
    {
        if (_completed)
        {
            throw new InvalidOperationException(
                "交通事件预测观察器只能完成一次。");
        }

        foreach (string robotId in _tracks.Keys
                     .Order(StringComparer.Ordinal)
                     .ToArray())
        {
            FinalizeTrack(
                robotId,
                TrafficEventPredictionCensorReason.ExperimentEnded,
                metrics.TickCount);
        }

        _completed = true;
        return new TrafficEventPredictionRunSummary(
            _request,
            _checkpoints.AsReadOnly(),
            _events.AsReadOnly(),
            completedTaskCount,
            conflictCount,
            metrics.EventReplanAttemptCount,
            metrics.EventReplanInstalledCount,
            metrics.EventReplanSkippedUnchangedCount,
            metrics.EventReplanQualityRejectedCount);
    }

    private void UpdatePathTrack(
        FleetArrivalPredictionContext context,
        AgvSnapshot snapshot,
        IReadOnlyList<FleetArrivalPredictionContext> contexts,
        IReadOnlyDictionary<string, AgvSnapshot> snapshots,
        long tick)
    {
        bool hasPath = context.ActivePath.Count > 0;
        _tracks.TryGetValue(context.RobotId, out PathTrack? track);
        if (!hasPath)
        {
            if (track is not null)
            {
                FinalizeTrack(
                    context.RobotId,
                    TrafficEventPredictionCensorReason.PathEnded,
                    tick);
            }

            return;
        }

        if (track is not null &&
            track.PathRevision != context.PathRevision)
        {
            FinalizeTrack(
                context.RobotId,
                TrafficEventPredictionCensorReason.PathRevisionChanged,
                tick);
            track = null;
        }

        if (track is null)
        {
            track = new PathTrack(
                context.PathRevision,
                context.ActivePath.ToArray(),
                context.GoalCell ?? context.ActivePath[^1],
                StablePathHash.Compute(
                    context.GoalCell ?? context.ActivePath[^1],
                    context.ActivePath),
                tick);
            _tracks[context.RobotId] = track;
        }

        track.ExpireLabels(
            tick,
            checkpoint => CompleteCheckpoint(
                context.RobotId,
                track,
                checkpoint));

        if (tick >= track.NextCheckpointTick &&
            IsPredictionState(context, snapshot))
        {
            TrafficEventPredictionFeatures features =
                BuildFeatures(context, contexts, snapshots);
            track.AddCheckpoint(
                CreatePendingCheckpoint(
                    context,
                    track,
                    features,
                    tick));
            track.NextCheckpointTick =
                SaturatingAdd(tick, CheckpointIntervalTicks);
        }
    }

    private void DetectEvents(
        FleetArrivalPredictionContext context,
        AgvSnapshot snapshot,
        EventReplanObservation eventReplan,
        long tick)
    {
        bool previousKnown = _previousStates.TryGetValue(
            context.RobotId,
            out DispatchState previousState);
        bool previousRetreat = _previousRetreat.TryGetValue(
            context.RobotId,
            out bool wasRetreating) && wasRetreating;
        bool retreat = HasRetreat(context, snapshot);
        if (previousKnown &&
            previousState != DispatchState.Waiting &&
            context.DispatchState == DispatchState.Waiting)
        {
            RecordEvent(
                context,
                TrafficEventPredictionEventType.Waiting,
                context.PathRevision,
                tick);
        }

        bool goalWait =
            IsGoalCellWaiting(context, snapshot);
        bool wasGoalWait =
            _previousGoalCellWaiting.TryGetValue(
                context.RobotId,
                out bool previousGoalWait) &&
            previousGoalWait;
        if (goalWait && !wasGoalWait)
        {
            RecordEvent(
                context,
                TrafficEventPredictionEventType.GoalCellWaiting,
                context.PathRevision,
                tick);
        }

        if (retreat && !previousRetreat)
        {
            RecordEvent(
                context,
                TrafficEventPredictionEventType.Retreat,
                context.PathRevision,
                tick);
        }

        bool previousEventCountKnown =
            _previousEventReplanCounts.TryGetValue(
                context.RobotId,
                out int previousEventCount);
        bool previousRevisionKnown =
            _previousPathRevisions.TryGetValue(
                context.RobotId,
                out long previousRevision);
        bool installedReplan =
            previousEventCountKnown &&
            previousRevisionKnown &&
            eventReplan.Count > previousEventCount &&
            eventReplan.LastEventReplanTick >= 0 &&
            eventReplan.LastEventReplanTick <= tick &&
            context.PathRevision > previousRevision;
        if (installedReplan)
        {
            RecordEvent(
                context,
                TrafficEventPredictionEventType.ConflictReplan,
                previousRevision,
                eventReplan.LastEventReplanTick);
        }
    }

    private void RecordEvent(
        FleetArrivalPredictionContext context,
        TrafficEventPredictionEventType eventType,
        long pathRevision,
        long tick)
    {
        var identity = new EventIdentity(
            context.RobotId,
            pathRevision,
            eventType);
        if (!_recordedEvents.Add(identity))
        {
            return;
        }

        PathTrack? track = _tracks.GetValueOrDefault(context.RobotId);
        track?.LabelEvent(
            eventType,
            tick,
            checkpoint => CompleteCheckpoint(
                context.RobotId,
                track,
                checkpoint));
        _events.Add(new TrafficEventPredictionOnset(
            _request,
            context.RobotId,
            track?.PathHash ?? string.Empty,
            pathRevision,
            eventType,
            tick));
    }

    private PendingCheckpoint CreatePendingCheckpoint(
        FleetArrivalPredictionContext context,
        PathTrack track,
        TrafficEventPredictionFeatures features,
        long tick)
    {
        if (_checkpoints.Count + _tracks.Values.Sum(
                item => item.PendingCheckpointCount) >=
            MaxCheckpoints)
        {
            throw new InvalidOperationException(
                $"实验检查点数超过上限 {MaxCheckpoints}。");
        }

        var labels = new List<PendingLabel>(
            EventTypes.Length * Horizons.Count);
        foreach (TrafficEventPredictionEventType eventType in EventTypes)
        {
            foreach (int horizon in Horizons)
            {
                labels.Add(new PendingLabel(
                    eventType,
                    horizon,
                    SaturatingAdd(tick, horizon)));
            }
        }

        return new PendingCheckpoint(
            context.RobotId,
            track.Goal,
            track.PathHash,
            track.PathRevision,
            tick,
            features,
            labels);
    }

    private void CompleteCheckpoint(
        string robotId,
        PathTrack track,
        PendingCheckpoint checkpoint)
    {
        if (checkpoint.Completed)
        {
            return;
        }

        checkpoint.Completed = true;
        _checkpoints.Add(new TrafficEventPredictionCheckpoint(
            _request,
            robotId,
            track.Goal,
            track.PathHash,
            track.PathRevision,
            checkpoint.PredictionTick,
            checkpoint.Features,
            checkpoint.Labels
                .Select(label => label.ToResult())
                .ToArray()));
    }

    private void FinalizeTrack(
        string robotId,
        TrafficEventPredictionCensorReason reason,
        long tick)
    {
        if (!_tracks.Remove(robotId, out PathTrack? track))
        {
            return;
        }

        foreach (PendingCheckpoint checkpoint in
                 track.FinalizeAll(reason, tick))
        {
            CompleteCheckpoint(robotId, track, checkpoint);
        }

        _previousPathRevisions.Remove(robotId);
    }

    private TrafficEventPredictionFeatures BuildFeatures(
        FleetArrivalPredictionContext context,
        IReadOnlyList<FleetArrivalPredictionContext> contexts,
        IReadOnlyDictionary<string, AgvSnapshot> snapshots)
    {
        GridPosition[] remaining = context.ActivePath
            .Skip(context.PathIndex + 1)
            .ToArray();
        var remainingSet = remaining.ToHashSet();
        var otherRemaining =
            new Dictionary<string, HashSet<GridPosition>>(
                StringComparer.Ordinal);
        var occupiedByOthers = new HashSet<GridPosition>();
        var waitingNextCells = new HashSet<GridPosition>();
        foreach (FleetArrivalPredictionContext other in contexts)
        {
            if (string.Equals(
                    other.RobotId,
                    context.RobotId,
                    StringComparison.Ordinal))
            {
                continue;
            }

            otherRemaining[other.RobotId] = other.ActivePath
                .Skip(other.PathIndex + 1)
                .ToHashSet();
            if (snapshots.TryGetValue(
                    other.RobotId,
                    out AgvSnapshot otherSnapshot))
            {
                foreach (GridPosition cell in
                         otherSnapshot.ReservedPath ??
                         Array.Empty<GridPosition>())
                {
                    occupiedByOthers.Add(cell);
                }

                if (other.DispatchState == DispatchState.Waiting)
                {
                    foreach (GridPosition cell in
                             other.ActivePath
                                 .Skip(other.PathIndex)
                                 .Take(2))
                    {
                        waitingNextCells.Add(cell);
                    }
                }
            }
        }

        int overlapCells = remainingSet.Count(cell =>
            otherRemaining.Values.Any(path => path.Contains(cell)));
        int occupiedRouteCells = remaining.Count(
            occupiedByOthers.Contains);
        int occupiedIntersectionCells = remaining.Count(cell =>
            _intersections.IsIntersection(cell) &&
            occupiedByOthers.Contains(cell));
        int routeQueueRobots = waitingNextCells.Count(
            remainingSet.Contains);
        bool immediateNextOccupied =
            remaining.Length > 0 &&
            occupiedByOthers.Contains(remaining[0]);
        return new TrafficEventPredictionFeatures(
            overlapCells,
            occupiedRouteCells,
            occupiedIntersectionCells,
            routeQueueRobots,
            RecentWaitRobotTicks(context.TickCount),
            remaining.Length,
            contexts.Count,
            immediateNextOccupied);
    }

    private void UpdateWaitingHistory(
        long tick,
        FleetSnapshot snapshot)
    {
        _waitingRobotCounts[tick] = snapshot.Robots.Count(robot =>
            robot.State == DispatchState.Waiting);
        long earliest = Math.Max(0, tick - 119);
        foreach (long expired in _waitingRobotCounts.Keys
                     .Where(candidate => candidate < earliest)
                     .ToArray())
        {
            _waitingRobotCounts.Remove(expired);
        }
    }

    private int RecentWaitRobotTicks(long tick)
    {
        long earliest = Math.Max(0, tick - 119);
        int total = 0;
        foreach ((long candidate, int waiting) in _waitingRobotCounts)
        {
            if (candidate < earliest)
            {
                continue;
            }

            total = SaturatingIntAdd(total, waiting);
        }

        return total;
    }

    private static bool IsPredictionState(
        FleetArrivalPredictionContext context,
        AgvSnapshot snapshot) =>
        context.ActivePath.Count > 0 &&
        context.DispatchState is
            DispatchState.AwaitingReservation or DispatchState.Executing &&
        !HasRetreat(context, snapshot);

    private static bool HasRetreat(
        FleetArrivalPredictionContext context,
        AgvSnapshot snapshot) =>
        context.HasDeadlockRetreat ||
        context.DispatchState == DispatchState.Recovering ||
        snapshot.DeadlockRetreatTarget is not null;

    private static bool IsGoalCellWaiting(
        FleetArrivalPredictionContext context,
        AgvSnapshot snapshot) =>
        context.DispatchState == DispatchState.Waiting &&
        snapshot.GoalCell is { } goal &&
        snapshot.BlockedCell == goal;

    private static long SaturatingAdd(long left, long right) =>
        left > long.MaxValue - right
            ? long.MaxValue
            : left + right;

    private static int SaturatingIntAdd(int left, int right) =>
        left > int.MaxValue - right
            ? int.MaxValue
            : left + right;

    private sealed record EventIdentity(
        string RobotId,
        long PathRevision,
        TrafficEventPredictionEventType EventType);

    private sealed class PathTrack(
        long pathRevision,
        IReadOnlyList<GridPosition> path,
        GridPosition goal,
        string pathHash,
        long firstTick)
    {
        private readonly List<PendingCheckpoint> _pending = [];

        public long PathRevision { get; } = pathRevision;

        public IReadOnlyList<GridPosition> Path { get; } = path;

        public GridPosition Goal { get; } = goal;

        public string PathHash { get; } = pathHash;

        public long NextCheckpointTick { get; set; } = firstTick;

        public int PendingCheckpointCount => _pending.Count;

        public void AddCheckpoint(PendingCheckpoint checkpoint) =>
            _pending.Add(checkpoint);

        public void ExpireLabels(
            long tick,
            Action<PendingCheckpoint> complete)
        {
            for (int index = _pending.Count - 1; index >= 0; index--)
            {
                PendingCheckpoint checkpoint = _pending[index];
                checkpoint.CompleteExpiredLabels(tick);
                if (!checkpoint.HasPendingLabels)
                {
                    _pending.RemoveAt(index);
                    complete(checkpoint);
                }
            }
        }

        public void LabelEvent(
            TrafficEventPredictionEventType eventType,
            long eventTick,
            Action<PendingCheckpoint> complete)
        {
            for (int index = _pending.Count - 1; index >= 0; index--)
            {
                PendingCheckpoint checkpoint = _pending[index];
                checkpoint.LabelEvent(eventType, eventTick);
                if (!checkpoint.HasPendingLabels)
                {
                    _pending.RemoveAt(index);
                    complete(checkpoint);
                }
            }
        }

        public IReadOnlyList<PendingCheckpoint> FinalizeAll(
            TrafficEventPredictionCensorReason reason,
            long tick)
        {
            PendingCheckpoint[] pending = _pending.ToArray();
            foreach (PendingCheckpoint checkpoint in pending)
            {
                checkpoint.CensorPending(reason, tick);
            }

            _pending.Clear();
            return pending;
        }
    }

    private sealed class PendingCheckpoint(
        string robotId,
        GridPosition goal,
        string pathHash,
        long pathRevision,
        long predictionTick,
        TrafficEventPredictionFeatures features,
        IReadOnlyList<PendingLabel> labels)
    {
        public string RobotId { get; } = robotId;

        public GridPosition Goal { get; } = goal;

        public string PathHash { get; } = pathHash;

        public long PathRevision { get; } = pathRevision;

        public long PredictionTick { get; } = predictionTick;

        public TrafficEventPredictionFeatures Features { get; } = features;

        public IReadOnlyList<PendingLabel> Labels { get; } = labels;

        public bool Completed { get; set; }

        public bool HasPendingLabels =>
            Labels.Any(label =>
                label.Label == TrafficEventPredictionLabel.Pending);

        public void CompleteExpiredLabels(long tick)
        {
            foreach (PendingLabel label in Labels)
            {
                if (label.Label == TrafficEventPredictionLabel.Pending &&
                    tick >= label.HorizonEndTick)
                {
                    label.CompleteNegative();
                }
            }
        }

        public void LabelEvent(
            TrafficEventPredictionEventType eventType,
            long eventTick)
        {
            foreach (PendingLabel label in Labels)
            {
                if (label.EventType == eventType &&
                    label.Label == TrafficEventPredictionLabel.Pending &&
                    eventTick > PredictionTick &&
                    eventTick <= label.HorizonEndTick)
                {
                    label.CompletePositive(eventTick);
                }
            }
        }

        public void CensorPending(
            TrafficEventPredictionCensorReason reason,
            long tick)
        {
            foreach (PendingLabel label in Labels)
            {
                if (label.Label == TrafficEventPredictionLabel.Pending)
                {
                    label.Censor(reason);
                }
            }
        }
    }

    private sealed class PendingLabel(
        TrafficEventPredictionEventType eventType,
        int horizonTicks,
        long horizonEndTick)
    {
        public TrafficEventPredictionEventType EventType { get; } =
            eventType;

        public int HorizonTicks { get; } = horizonTicks;

        public long HorizonEndTick { get; } = horizonEndTick;

        public TrafficEventPredictionLabel Label { get; private set; } =
            TrafficEventPredictionLabel.Pending;

        public long? EventTick { get; private set; }

        public TrafficEventPredictionCensorReason CensorReason
        {
            get;
            private set;
        }

        public void CompletePositive(long eventTick)
        {
            Label = TrafficEventPredictionLabel.Positive;
            EventTick = eventTick;
        }

        public void CompleteNegative()
        {
            Label = TrafficEventPredictionLabel.Negative;
        }

        public void Censor(TrafficEventPredictionCensorReason reason)
        {
            Label = TrafficEventPredictionLabel.Censored;
            CensorReason = reason;
        }

        public TrafficEventPredictionLabelResult ToResult() =>
            new(
                EventType,
                HorizonTicks,
                Label,
                EventTick,
                CensorReason);
    }
}

/// <summary>一个测试折上的概率预测。</summary>
public sealed record TrafficEventProbabilityPrediction(
    TrafficEventPredictionCheckpoint Checkpoint,
    TrafficEventPredictionEventType EventType,
    int HorizonTicks,
    TrafficEventPredictionModel Model,
    double Probability,
    TrafficEventPredictionLabel Label,
    long? EventTick,
    TrafficEventPredictionCensorReason CensorReason);

/// <summary>可靠性校准桶。</summary>
public sealed record TrafficEventReliabilityBucket(
    int Index,
    int SampleCount,
    double MeanPredictedProbability,
    double ObservedPositiveRate);

/// <summary>一个模型、事件类型和 horizon 的事件级评估。</summary>
public sealed record TrafficEventModelEvaluation(
    TrafficEventPredictionArm Arm,
    TrafficEventPredictionEventType EventType,
    int HorizonTicks,
    TrafficEventPredictionModel Model,
    int LabelSampleCount,
    int PositiveLabelCount,
    int NegativeLabelCount,
    int CensoredLabelCount,
    double PositiveRate,
    double BrierScore,
    int EventCount,
    int TruePositiveCount,
    int FalsePositiveCount,
    int CensoredWarningCount,
    int FalseNegativeCount,
    double Precision,
    double Recall,
    double F1,
    double PrecisionLower95,
    double PrecisionUpper95,
    double RecallLower95,
    double RecallUpper95,
    double MedianLeadTimeTicks,
    bool IsVerifiable,
    IReadOnlyList<TrafficEventReliabilityBucket> ReliabilityBuckets);

/// <summary>两臂分别输出的完整分析。</summary>
public sealed record TrafficEventPredictionAnalysis(
    TrafficEventPredictionArm Arm,
    IReadOnlyList<TrafficEventModelEvaluation> Evaluations,
    IReadOnlyList<TrafficEventPredictionRunSummary> Runs);

/// <summary>EXP-0048 固定评分与留一 seed 校准分析。</summary>
public static class TrafficEventPredictionEvaluator
{
    public const double HighConfidenceThreshold = 0.90;
    public const int MinimumVerifiableEvents = 30;

    public static long Score(
        TrafficEventPredictionFeatures features,
        TrafficEventPredictionModel model)
    {
        long structural =
            (4L * features.OverlapCells) +
            (6L * features.OccupiedRouteCells) +
            (8L * features.OccupiedIntersectionCells) +
            (3L * features.RouteQueueRobots) +
            (5L * (features.ImmediateNextCellOccupied ? 1 : 0));
        return model switch
        {
            TrafficEventPredictionModel.OverlapBaseline =>
                features.OverlapCells,
            TrafficEventPredictionModel.StructuralPressure =>
                structural,
            TrafficEventPredictionModel.StructuralTrend =>
                structural +
                (features.RecentWaitRobotTicks /
                 Math.Max(1, features.RobotCount * 30)),
            _ => throw new ArgumentOutOfRangeException(nameof(model)),
        };
    }

    public static TrafficEventPredictionAnalysis Analyze(
        TrafficEventPredictionArm arm,
        IReadOnlyList<TrafficEventPredictionRunSummary> runs)
    {
        ArgumentNullException.ThrowIfNull(runs);
        TrafficEventPredictionRunSummary[] armRuns = runs
            .Where(run => run.Request.Arm == arm)
            .ToArray();
        int[] seeds = armRuns
            .Select(run => run.Request.Seed)
            .Distinct()
            .Order()
            .ToArray();
        var evaluations = new List<TrafficEventModelEvaluation>();
        foreach (TrafficEventPredictionModel model in Enum
                     .GetValues<TrafficEventPredictionModel>())
        {
            foreach (TrafficEventPredictionEventType eventType in Enum
                         .GetValues<TrafficEventPredictionEventType>())
            {
                foreach (int horizon in
                         TrafficEventPredictionObserver.Horizons)
                {
                    TrafficEventProbabilityPrediction[] predictions =
                        PredictBySeed(
                            armRuns,
                            seeds,
                            model,
                            eventType,
                            horizon);
                    evaluations.Add(Evaluate(
                        arm,
                        armRuns,
                        eventType,
                        horizon,
                        model,
                        predictions));
                }
            }
        }

        return new TrafficEventPredictionAnalysis(
            arm,
            evaluations.AsReadOnly(),
            armRuns);
    }

    private static TrafficEventProbabilityPrediction[] PredictBySeed(
        IReadOnlyList<TrafficEventPredictionRunSummary> runs,
        IReadOnlyList<int> seeds,
        TrafficEventPredictionModel model,
        TrafficEventPredictionEventType eventType,
        int horizon)
    {
        var predictions =
            new List<TrafficEventProbabilityPrediction>();
        foreach (int testSeed in seeds)
        {
            CalibrationTable calibration = CalibrationTable.Create(
                runs.Where(run => run.Request.Seed != testSeed),
                model,
                eventType,
                horizon);
            foreach (TrafficEventPredictionCheckpoint checkpoint in runs
                         .Where(run => run.Request.Seed == testSeed)
                         .SelectMany(run => run.Checkpoints))
            {
                TrafficEventPredictionLabelResult label =
                    checkpoint.Labels.Single(item =>
                        item.EventType == eventType &&
                        item.HorizonTicks == horizon);
                long score = Score(checkpoint.Features, model);
                predictions.Add(new TrafficEventProbabilityPrediction(
                    checkpoint,
                    eventType,
                    horizon,
                    model,
                    calibration.ProbabilityFor(score),
                    label.Label,
                    label.EventTick,
                    label.CensorReason));
            }
        }

        return predictions
            .OrderBy(prediction =>
                prediction.Checkpoint.Run.Seed)
            .ThenBy(prediction =>
                prediction.Checkpoint.Run.VenueId,
                StringComparer.Ordinal)
            .ThenBy(prediction =>
                prediction.Checkpoint.Run.RobotCount)
            .ThenBy(prediction =>
                prediction.Checkpoint.Run.TaskFlow,
                StringComparer.Ordinal)
            .ThenBy(prediction =>
                prediction.Checkpoint.RobotId,
                StringComparer.Ordinal)
            .ThenBy(prediction =>
                prediction.Checkpoint.PathRevision)
            .ThenBy(prediction =>
                prediction.Checkpoint.PredictionTick)
            .ToArray();
    }

    private static TrafficEventModelEvaluation Evaluate(
        TrafficEventPredictionArm arm,
        IReadOnlyList<TrafficEventPredictionRunSummary> runs,
        TrafficEventPredictionEventType eventType,
        int horizon,
        TrafficEventPredictionModel model,
        IReadOnlyList<TrafficEventProbabilityPrediction> predictions)
    {
        TrafficEventProbabilityPrediction[] scored =
            predictions.Where(prediction =>
                prediction.Label is
                    TrafficEventPredictionLabel.Positive or
                    TrafficEventPredictionLabel.Negative)
                .ToArray();
        int positives = scored.Count(prediction =>
            prediction.Label == TrafficEventPredictionLabel.Positive);
        int negatives = scored.Length - positives;
        double brier = scored.Length == 0
            ? double.NaN
            : scored.Average(prediction =>
            {
                double actual =
                    prediction.Label ==
                    TrafficEventPredictionLabel.Positive
                        ? 1.0
                        : 0.0;
                double delta =
                    prediction.Probability - actual;
                return delta * delta;
            });
        IReadOnlyList<TrafficEventReliabilityBucket> reliability =
            BuildReliability(scored);

        TrafficEventPredictionOnset[] events = runs
            .SelectMany(run => run.Events)
            .Where(item => item.EventType == eventType)
            .ToArray();
        WarningEvaluation warnings = EvaluateWarnings(
            predictions,
            events);
        double precision = Ratio(
            warnings.TruePositiveCount,
            warnings.TruePositiveCount +
            warnings.FalsePositiveCount);
        double recall = Ratio(
            warnings.TruePositiveCount,
            events.Length);
        double f1 = precision + recall <= 0.0
            ? 0.0
            : 2.0 * precision * recall /
              (precision + recall);
        (double precisionLower, double precisionUpper) =
            WilsonInterval(
                warnings.TruePositiveCount,
                warnings.TruePositiveCount +
                warnings.FalsePositiveCount);
        (double recallLower, double recallUpper) =
            WilsonInterval(
                warnings.TruePositiveCount,
                events.Length);
        return new TrafficEventModelEvaluation(
            arm,
            eventType,
            horizon,
            model,
            predictions.Count,
            positives,
            negatives,
            predictions.Count(prediction =>
                prediction.Label ==
                TrafficEventPredictionLabel.Censored),
            scored.Length == 0
                ? double.NaN
                : (double)positives / scored.Length,
            brier,
            events.Length,
            warnings.TruePositiveCount,
            warnings.FalsePositiveCount,
            warnings.CensoredWarningCount,
            Math.Max(0, events.Length - warnings.TruePositiveCount),
            precision,
            recall,
            f1,
            precisionLower,
            precisionUpper,
            recallLower,
            recallUpper,
            Median(warnings.LeadTimes),
            events.Length >= MinimumVerifiableEvents,
            reliability);
    }

    private static WarningEvaluation EvaluateWarnings(
        IReadOnlyList<TrafficEventProbabilityPrediction> predictions,
        IReadOnlyList<TrafficEventPredictionOnset> events)
    {
        int truePositives = 0;
        int falsePositives = 0;
        int censored = 0;
        var leadTimes = new List<double>();
        foreach (var group in predictions
                     .GroupBy(prediction => (
                         prediction.Checkpoint.Run.Seed,
                         prediction.Checkpoint.Run.VenueId,
                         prediction.Checkpoint.Run.RobotCount,
                         prediction.Checkpoint.Run.TaskFlow,
                         prediction.Checkpoint.RobotId,
                         prediction.Checkpoint.PathRevision)))
        {
            TrafficEventProbabilityPrediction[] ordered = group
                .OrderBy(prediction =>
                    prediction.Checkpoint.PredictionTick)
                .ToArray();
            long activeUntil = -1;
            foreach (TrafficEventProbabilityPrediction prediction in ordered)
            {
                if (prediction.Probability <
                        HighConfidenceThreshold ||
                    prediction.Checkpoint.PredictionTick <= activeUntil)
                {
                    continue;
                }

                activeUntil =
                    prediction.Checkpoint.PredictionTick +
                    prediction.HorizonTicks;
                switch (prediction.Label)
                {
                    case TrafficEventPredictionLabel.Positive:
                        truePositives++;
                        if (prediction.EventTick is { } eventTick)
                        {
                            leadTimes.Add(
                                eventTick -
                                prediction.Checkpoint.PredictionTick);
                        }

                        break;
                    case TrafficEventPredictionLabel.Negative:
                        falsePositives++;
                        break;
                    case TrafficEventPredictionLabel.Censored:
                        censored++;
                        break;
                }
            }
        }

        return new WarningEvaluation(
            truePositives,
            falsePositives,
            censored,
            leadTimes);
    }

    private static IReadOnlyList<TrafficEventReliabilityBucket>
        BuildReliability(
            IReadOnlyList<TrafficEventProbabilityPrediction> predictions)
    {
        if (predictions.Count == 0)
        {
            return Array.Empty<TrafficEventReliabilityBucket>();
        }

        TrafficEventProbabilityPrediction[] ordered = predictions
            .OrderBy(prediction => prediction.Probability)
            .ThenBy(prediction =>
                prediction.Checkpoint.Run.Seed)
            .ThenBy(prediction =>
                prediction.Checkpoint.Run.VenueId,
                StringComparer.Ordinal)
            .ThenBy(prediction =>
                prediction.Checkpoint.Run.RobotCount)
            .ThenBy(prediction =>
                prediction.Checkpoint.Run.TaskFlow,
                StringComparer.Ordinal)
            .ThenBy(prediction =>
                prediction.Checkpoint.RobotId,
                StringComparer.Ordinal)
            .ThenBy(prediction =>
                prediction.Checkpoint.PathRevision)
            .ThenBy(prediction =>
                prediction.Checkpoint.PredictionTick)
            .ToArray();
        int bucketCount = Math.Min(10, ordered.Length);
        var buckets =
            new List<TrafficEventReliabilityBucket>(bucketCount);
        for (int index = 0; index < bucketCount; index++)
        {
            int start = index * ordered.Length / bucketCount;
            int end = (index + 1) * ordered.Length / bucketCount;
            TrafficEventProbabilityPrediction[] bucket =
                ordered[start..end];
            buckets.Add(new TrafficEventReliabilityBucket(
                index,
                bucket.Length,
                bucket.Average(item => item.Probability),
                bucket.Average(item =>
                    item.Label == TrafficEventPredictionLabel.Positive
                        ? 1.0
                        : 0.0)));
        }

        return buckets.AsReadOnly();
    }

    private static (double Lower, double Upper) WilsonInterval(
        int successes,
        int total)
    {
        if (total == 0)
        {
            return (double.NaN, double.NaN);
        }

        const double z = 1.96;
        double p = (double)successes / total;
        double denominator = 1.0 + (z * z / total);
        double center =
            (p + (z * z / (2.0 * total))) / denominator;
        double margin = z * Math.Sqrt(
            (p * (1.0 - p) / total) +
            (z * z / (4.0 * total * total))) /
            denominator;
        return (
            Math.Max(0.0, center - margin),
            Math.Min(1.0, center + margin));
    }

    private static double Ratio(int numerator, int denominator) =>
        denominator == 0
            ? double.NaN
            : (double)numerator / denominator;

    private static double Median(IReadOnlyList<double> values)
    {
        if (values.Count == 0)
        {
            return double.NaN;
        }

        double[] sorted = values.Order().ToArray();
        int midpoint = sorted.Length / 2;
        return sorted.Length % 2 == 0
            ? (sorted[midpoint - 1] + sorted[midpoint]) / 2.0
            : sorted[midpoint];
    }

    private sealed record WarningEvaluation(
        int TruePositiveCount,
        int FalsePositiveCount,
        int CensoredWarningCount,
        IReadOnlyList<double> LeadTimes);

    private sealed class CalibrationTable
    {
        private readonly SortedDictionary<long, double> _probabilities;
        private readonly double _fallback;

        private CalibrationTable(
            SortedDictionary<long, double> probabilities,
            double fallback)
        {
            _probabilities = probabilities;
            _fallback = fallback;
        }

        public static CalibrationTable Create(
            IEnumerable<TrafficEventPredictionRunSummary> trainingRuns,
            TrafficEventPredictionModel model,
            TrafficEventPredictionEventType eventType,
            int horizon)
        {
            var counts =
                new SortedDictionary<long, (int Positive, int Negative)>();
            int allPositive = 0;
            int allNegative = 0;
            foreach (TrafficEventPredictionCheckpoint checkpoint in
                     trainingRuns.SelectMany(run => run.Checkpoints))
            {
                TrafficEventPredictionLabelResult label =
                    checkpoint.Labels.Single(item =>
                        item.EventType == eventType &&
                        item.HorizonTicks == horizon);
                if (label.Label is not (
                    TrafficEventPredictionLabel.Positive or
                    TrafficEventPredictionLabel.Negative))
                {
                    continue;
                }

                long score = Score(checkpoint.Features, model);
                counts.TryGetValue(
                    score,
                    out (int Positive, int Negative) count);
                if (label.Label ==
                    TrafficEventPredictionLabel.Positive)
                {
                    counts[score] = (count.Positive + 1, count.Negative);
                    allPositive++;
                }
                else
                {
                    counts[score] = (count.Positive, count.Negative + 1);
                    allNegative++;
                }
            }

            var probabilities = new SortedDictionary<long, double>();
            foreach ((long score, (int positive, int negative)) in counts)
            {
                probabilities[score] =
                    (positive + 1.0) / (positive + negative + 2.0);
            }

            double fallback =
                (allPositive + 1.0) /
                (allPositive + allNegative + 2.0);
            return new CalibrationTable(
                probabilities,
                fallback);
        }

        public double ProbabilityFor(long score)
        {
            if (_probabilities.TryGetValue(score, out double exact))
            {
                return exact;
            }

            KeyValuePair<long, double>? lower = null;
            foreach (KeyValuePair<long, double> item in _probabilities)
            {
                if (item.Key <= score)
                {
                    lower = item;
                    continue;
                }

                return lower?.Value ?? item.Value;
            }

            return lower?.Value ?? _fallback;
        }
    }
}
