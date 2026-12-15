using RobotSim.Core.Map;
using RobotSim.Core.Pathfinding;

namespace RobotSim.Core.Simulation;

/// <summary>实时 ETA 影子预测的配置；所有数值均由场景显式提供。</summary>
public sealed record RealtimeEtaShadowOptions(
    bool Enabled = true,
    int HorizonCells = 4,
    int ValidityTicks = 5,
    int SafetyBufferTicks = 2,
    int BaseUncertaintyTicks = 4,
    int WaitingUncertaintyDivisor = 2,
    int BlockedOrRecoveryUncertaintyTicks = 20,
    int MaxUncertaintyTicks = 120,
    int ObservedDelayGainPercent = 0,
    int ObservedDelayLowGainPercent = 0,
    int ObservedDelayAdaptiveThresholdTicks = 10,
    int ObservedDelayDecayPercent = 25,
    int MaxObservedDelayTicks = 120,
    bool UseObservedDelayInIdealEta = false,
    bool UseObservedDelayInWaitDecision = false)
{
    public static RealtimeEtaShadowOptions Default { get; } = new();

    internal void Validate()
    {
        if (HorizonCells is < 1 or > 64)
        {
            throw new ArgumentOutOfRangeException(
                nameof(HorizonCells),
                HorizonCells,
                "ETA 短视窗格数必须在 1..64 内。");
        }
        if (ValidityTicks is < 1 or > 600)
        {
            throw new ArgumentOutOfRangeException(
                nameof(ValidityTicks),
                ValidityTicks,
                "ETA 预测有效期必须在 1..600 tick 内。");
        }
        if (SafetyBufferTicks is < 0 or > 600)
        {
            throw new ArgumentOutOfRangeException(
                nameof(SafetyBufferTicks),
                SafetyBufferTicks,
                "ETA 安全缓冲必须在 0..600 tick 内。");
        }
        if (BaseUncertaintyTicks is < 0 or > 10_000 ||
            BlockedOrRecoveryUncertaintyTicks is < 0 or > 10_000 ||
            MaxUncertaintyTicks is < 0 or > 10_000)
        {
            throw new ArgumentOutOfRangeException(
                nameof(BaseUncertaintyTicks),
                "ETA 不确定性参数必须在 0..10000 tick 内。");
        }
        if (WaitingUncertaintyDivisor is < 0 or > 100)
        {
            throw new ArgumentOutOfRangeException(
                nameof(WaitingUncertaintyDivisor),
                WaitingUncertaintyDivisor,
                "等待误差折算除数必须在 0..100 内；0 表示不计等待历史。");
        }
        if (ObservedDelayGainPercent is < 0 or > 100 ||
            ObservedDelayLowGainPercent is < 0 or > 100 ||
            ObservedDelayDecayPercent is < 0 or > 100)
        {
            throw new ArgumentOutOfRangeException(
                nameof(ObservedDelayGainPercent),
                "实测延迟增益和衰减百分比必须在 0..100 内。");
        }
        if (ObservedDelayLowGainPercent >
            ObservedDelayGainPercent)
        {
            throw new ArgumentOutOfRangeException(
                nameof(ObservedDelayLowGainPercent),
                "小延迟增益不得高于长尾增益。");
        }
        if (ObservedDelayAdaptiveThresholdTicks is < 0 or > 10_000)
        {
            throw new ArgumentOutOfRangeException(
                nameof(ObservedDelayAdaptiveThresholdTicks),
                "自适应延迟阈值必须在 0..10000 tick 内。");
        }
        if (MaxObservedDelayTicks is < 0 or > 10_000)
        {
            throw new ArgumentOutOfRangeException(
                nameof(MaxObservedDelayTicks),
                MaxObservedDelayTicks,
                "实测延迟结转上限必须在 0..10000 tick 内。");
        }
    }
}

public enum RealtimeEtaInvalidationReason
{
    None = 0,
    Initial = 1,
    Expired = 2,
    PositionChanged = 3,
    GoalChanged = 4,
    PathChanged = 5,
    MotionChanged = 6,
    WaitingDependencyChanged = 7,
    TaskPhaseChanged = 8,
    TrafficRevisionChanged = 9,
    NoActivePath = 10,
}

public enum RealtimeEtaPredictionStatus
{
    Valid = 0,
    Expired = 1,
}

/// <summary>
/// 一份不可变的实时 ETA 影子快照。它只是诊断信号，不拥有格、机器人或任务。
/// </summary>
public sealed record RealtimeEtaPrediction(
    string RobotId,
    long PredictionVersion,
    long BasedOnTrafficRevision,
    long BasedOnPlanRevision,
    long BasedOnPathRevision,
    long GeneratedTick,
    long ValidUntilTick,
    GridPosition TargetCell,
    int HorizonCells,
    int RemainingCells,
    double IdealEtaSeconds,
    long IdealEtaTicks,
    long LowerBoundTicks,
    long P95UpperBoundTicks,
    long SafetyBufferTicks,
    long ObservedWaitingTicks,
    long ObservedDelayBiasTicks,
    string? BlockedByRobotId,
    GridPosition? BlockedCell,
    string? TaskPhase,
    RealtimeEtaInvalidationReason RefreshReason)
{
    public RealtimeEtaPredictionStatus GetStatus(long currentTick) =>
        currentTick <= ValidUntilTick
            ? RealtimeEtaPredictionStatus.Valid
            : RealtimeEtaPredictionStatus.Expired;

    public bool IsUsableAt(long currentTick) =>
        GetStatus(currentTick) == RealtimeEtaPredictionStatus.Valid;
}

public sealed record RealtimeEtaShadowDiagnostics(
    int RefreshCount,
    int StableObservationCount,
    int ExpiredRefreshCount,
    int UnavailableCount,
    int InvalidationCount,
    IReadOnlyDictionary<RealtimeEtaInvalidationReason, int>
        InvalidationCounts);

/// <summary>实时 ETA 与时空租约共用的尾部上界估算。</summary>
internal static class RealtimeEtaUncertaintyModel
{
    public static long EstimateUpperDeltaTicks(
        RealtimeEtaShadowOptions options,
        long waitingTicks,
        bool blockedOrRecovery)
    {
        ArgumentNullException.ThrowIfNull(options);
        long waitingUncertainty =
            options.WaitingUncertaintyDivisor == 0
                ? 0
                : Math.Max(0, waitingTicks) /
                    options.WaitingUncertaintyDivisor;
        long blockedUncertainty = blockedOrRecovery
            ? options.BlockedOrRecoveryUncertaintyTicks
            : 0;
        long uncertainty = Math.Min(
            options.MaxUncertaintyTicks,
            SaturatingAdd(
                options.BaseUncertaintyTicks,
                SaturatingAdd(
                    waitingUncertainty,
                    blockedUncertainty)));
        return SaturatingAdd(
            options.SafetyBufferTicks,
            uncertainty);
    }

    private static long SaturatingAdd(long left, long right) =>
        left > long.MaxValue - right ? long.MaxValue : left + right;
}

/// <summary>
/// 实时 ETA 只读影子层：刷新带版本、有效期和 P95 上界的短视窗预测。
/// </summary>
/// <remarks>
/// 本类型不持有 Fleet、TRAFFIC 或 TASK 的写接口。它只消费拍末只读上下文，
/// 输出可拒绝旧版本的预测；实际进入资源前仍必须经过 TRAF 原子预约。
/// 当前 P95 上界是显式经验式，尚未作为时间窗授权依据。
/// </remarks>
public sealed class RealtimeEtaShadowTracker
{
    private readonly GridMap _map;
    private readonly RealtimeEtaShadowOptions _options;
    private readonly ObservedEtaDelayTracker _observedEtaDelayTracker;
    private readonly Dictionary<string, TrackedRobot> _tracked =
        new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _latestVersions =
        new(StringComparer.Ordinal);
    private readonly Dictionary<RealtimeEtaInvalidationReason, int>
        _invalidationCounts = new();
    private int _refreshCount;
    private int _stableObservationCount;
    private int _expiredRefreshCount;
    private int _unavailableCount;
    private int _invalidationCount;

    public RealtimeEtaShadowTracker(
        GridMap map,
        RealtimeEtaShadowOptions? options = null)
    {
        _map = map ?? throw new ArgumentNullException(nameof(map));
        _options = options ?? RealtimeEtaShadowOptions.Default;
        _options.Validate();
        _observedEtaDelayTracker =
            new ObservedEtaDelayTracker(_options);
    }

    public bool Enabled => _options.Enabled;

    public RealtimeEtaShadowOptions Options => _options;

    public bool TryGetUsable(
        string robotId,
        long currentTick,
        out RealtimeEtaPrediction prediction)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        if (_tracked.TryGetValue(robotId, out TrackedRobot? tracked) &&
            tracked.Prediction.IsUsableAt(currentTick))
        {
            prediction = tracked.Prediction;
            return true;
        }

        prediction = null!;
        return false;
    }

    public IReadOnlyDictionary<string, RealtimeEtaPrediction>
        CaptureCurrent() =>
        _tracked.ToDictionary(
            pair => pair.Key,
            pair => pair.Value.Prediction,
            StringComparer.Ordinal);

    public RealtimeEtaShadowDiagnostics CaptureDiagnostics() =>
        new(
            _refreshCount,
            _stableObservationCount,
            _expiredRefreshCount,
            _unavailableCount,
            _invalidationCount,
            new Dictionary<RealtimeEtaInvalidationReason, int>(
                _invalidationCounts));

    /// <summary>消费同一拍上下文；任何输入变化只影响本影子层。</summary>
    public void Observe(
        IReadOnlyList<FleetArrivalPredictionContext> contexts,
        long trafficRevision,
        long planRevision,
        IReadOnlyDictionary<string, string>? taskPhases = null)
    {
        ArgumentNullException.ThrowIfNull(contexts);
        if (trafficRevision < 0 || planRevision < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(trafficRevision),
                "ETA 观测版本不得为负。");
        }
        if (!_options.Enabled)
        {
            _tracked.Clear();
            return;
        }

        foreach (FleetArrivalPredictionContext context in contexts
                     .OrderBy(item => item.RobotId, StringComparer.Ordinal))
        {
            string? phase = taskPhases is not null &&
                            taskPhases.TryGetValue(
                                context.RobotId,
                                out string? taskPhase)
                ? taskPhase
                : null;
            if (!_tracked.TryGetValue(
                    context.RobotId,
                    out TrackedRobot? existing))
            {
                if (TryCreate(
                        context,
                        phase,
                        trafficRevision,
                        planRevision,
                        RealtimeEtaInvalidationReason.Initial,
                        previous: null,
                        out RealtimeEtaPrediction? initial))
                {
                    Track(
                        context,
                        phase,
                        trafficRevision,
                        planRevision,
                        initial!);
                }
                else
                {
                    _unavailableCount =
                        SaturatingIncrement(_unavailableCount);
                }
                continue;
            }

            RealtimeEtaInvalidationReason reason =
                ClassifyChange(
                    existing,
                    context,
                    phase,
                    trafficRevision,
                    planRevision);
            if (reason == RealtimeEtaInvalidationReason.None)
            {
                if (context.TickCount <= existing.Prediction.ValidUntilTick)
                {
                    _stableObservationCount =
                        SaturatingIncrement(_stableObservationCount);
                    continue;
                }
                reason = RealtimeEtaInvalidationReason.Expired;
            }

            if (reason == RealtimeEtaInvalidationReason.NoActivePath ||
                !TryCreate(
                    context,
                    phase,
                    trafficRevision,
                    planRevision,
                    reason,
                    existing,
                    out RealtimeEtaPrediction? refreshed))
            {
                _tracked.Remove(context.RobotId);
                _unavailableCount =
                    SaturatingIncrement(_unavailableCount);
                RecordInvalidation(
                    reason == RealtimeEtaInvalidationReason.None
                        ? RealtimeEtaInvalidationReason.NoActivePath
                        : reason);
                continue;
            }

            if (reason == RealtimeEtaInvalidationReason.Expired)
            {
                _expiredRefreshCount =
                    SaturatingIncrement(_expiredRefreshCount);
            }
            else
            {
                RecordInvalidation(reason);
            }
            Track(
                context,
                phase,
                trafficRevision,
                planRevision,
                refreshed!);
        }

        foreach (string removedId in _tracked.Keys
                     .Except(
                         contexts.Select(context => context.RobotId),
                         StringComparer.Ordinal)
                     .ToArray())
        {
            _tracked.Remove(removedId);
        }
    }

    private void Track(
        FleetArrivalPredictionContext context,
        string? phase,
        long trafficRevision,
        long planRevision,
        RealtimeEtaPrediction prediction)
    {
        _tracked[context.RobotId] = new TrackedRobot(
            Observation.From(
                context,
                phase,
                trafficRevision,
                planRevision),
            prediction);
        _refreshCount = SaturatingIncrement(_refreshCount);
        _latestVersions[context.RobotId] = prediction.PredictionVersion;
    }

    private bool TryCreate(
        FleetArrivalPredictionContext context,
        string? phase,
        long trafficRevision,
        long planRevision,
        RealtimeEtaInvalidationReason reason,
        TrackedRobot? previous,
        out RealtimeEtaPrediction prediction)
    {
        prediction = null!;
        if (context.GoalCell is not { } goal ||
            context.ActivePath.Count == 0 ||
            context.PathIndex < 0 ||
            context.PathIndex >= context.ActivePath.Count ||
            context.Motion is null)
        {
            return false;
        }

        int remaining = context.ActivePath.Count - context.PathIndex;
        int horizon = Math.Min(
            _options.HorizonCells,
            Math.Max(0, remaining - 1));
        GridPosition[] bounded = context.ActivePath
            .Skip(context.PathIndex)
            .Take(horizon + 1)
            .ToArray();
        long pathRevision = Math.Max(0, context.PathRevision);
        _observedEtaDelayTracker.Observe(
            context.RobotId,
            bounded[0],
            context.TickCount,
            pathRevision);
        if (bounded.Length == 0 ||
            !ArrivalPredictionTimeModel.TryPredict(
                _map,
                bounded,
                startIndex: 0,
                context.Pose.ThetaRadians,
                context.Motion,
                context.TickCount,
                context.StepSeconds,
                out IReadOnlyList<ArrivalPredictionCellTiming> timings) ||
            timings.Count == 0)
        {
            return false;
        }

        if (bounded.Length > 1)
        {
            _observedEtaDelayTracker.RegisterPrediction(
                context.RobotId,
                bounded[1],
                timings[1].PredictedEnterTick,
                pathRevision);
        }
        ArrivalPredictionCellTiming last = timings[^1];
        long observedDelayBiasTicks =
            _observedEtaDelayTracker.GetDelayBiasTicks(
                context.RobotId);
        long idealTicks = Math.Max(
            0,
            last.PredictedEnterTick +
            (_options.UseObservedDelayInIdealEta
                ? observedDelayBiasTicks
                : 0) -
            context.TickCount);
        long waitingTicks = context.WaitingSinceTick >= 0
            ? Math.Max(0, context.TickCount - context.WaitingSinceTick)
            : 0;
        bool blockedOrRecovery =
            context.WaitingForRobotId is not null ||
            context.BlockedCell is not null ||
            context.DispatchState is
                DispatchState.Waiting or DispatchState.Recovering;
        long upperDelta =
            RealtimeEtaUncertaintyModel.EstimateUpperDeltaTicks(
                _options,
                waitingTicks,
                blockedOrRecovery);
        long version = _latestVersions.GetValueOrDefault(context.RobotId) + 1;
        long validUntil = SaturatingAdd(
            context.TickCount,
            _options.ValidityTicks);

        prediction = new RealtimeEtaPrediction(
            context.RobotId,
            version,
            trafficRevision,
            planRevision,
            context.PathRevision,
            context.TickCount,
            validUntil,
            last.Cell,
            horizon,
            remaining,
            last.PredictedElapsedSeconds +
                (_options.UseObservedDelayInIdealEta
                    ? observedDelayBiasTicks *
                        context.StepSeconds
                    : 0.0),
            idealTicks,
            idealTicks,
            SaturatingAdd(
                idealTicks,
                SaturatingAdd(
                    upperDelta,
                    _options.UseObservedDelayInIdealEta
                        ? 0
                        : observedDelayBiasTicks)),
            _options.SafetyBufferTicks,
            waitingTicks,
            observedDelayBiasTicks,
            context.WaitingForRobotId,
            context.BlockedCell,
            phase,
            reason);
        return true;
    }

    private static RealtimeEtaInvalidationReason ClassifyChange(
        TrackedRobot previous,
        FleetArrivalPredictionContext current,
        string? phase,
        long trafficRevision,
        long planRevision)
    {
        Observation old = previous.Observation;
        if (current.ActivePath.Count == 0 ||
            current.GoalCell is null)
        {
            return RealtimeEtaInvalidationReason.NoActivePath;
        }
        if (old.GoalCell != current.GoalCell)
        {
            return RealtimeEtaInvalidationReason.GoalChanged;
        }
        if (old.PathRevision != current.PathRevision ||
            !old.ActivePath.SequenceEqual(current.ActivePath))
        {
            return RealtimeEtaInvalidationReason.PathChanged;
        }
        if (old.CurrentCell != current.CurrentCell)
        {
            return RealtimeEtaInvalidationReason.PositionChanged;
        }
        if (old.Motion != current.Motion)
        {
            return RealtimeEtaInvalidationReason.MotionChanged;
        }
        if (old.DispatchState != current.DispatchState ||
            !string.Equals(
                old.WaitingForRobotId,
                current.WaitingForRobotId,
                StringComparison.Ordinal) ||
            old.BlockedCell != current.BlockedCell)
        {
            return RealtimeEtaInvalidationReason.WaitingDependencyChanged;
        }
        if (!string.Equals(old.TaskPhase, phase, StringComparison.Ordinal))
        {
            return RealtimeEtaInvalidationReason.TaskPhaseChanged;
        }
        if (old.TrafficRevision != trafficRevision ||
            old.PlanRevision != planRevision)
        {
            return RealtimeEtaInvalidationReason.TrafficRevisionChanged;
        }

        return RealtimeEtaInvalidationReason.None;
    }

    private void RecordInvalidation(
        RealtimeEtaInvalidationReason reason)
    {
        _invalidationCount = SaturatingIncrement(_invalidationCount);
        _invalidationCounts[reason] =
            SaturatingIncrement(
                _invalidationCounts.GetValueOrDefault(reason));
    }

    private static int SaturatingIncrement(int value) =>
        value == int.MaxValue ? int.MaxValue : value + 1;

    private static long SaturatingAdd(long left, long right) =>
        left > long.MaxValue - right ? long.MaxValue : left + right;

    private sealed record Observation(
        GridPosition? CurrentCell,
        GridPosition? GoalCell,
        long PathRevision,
        IReadOnlyList<GridPosition> ActivePath,
        DispatchState DispatchState,
        PathMotionParameters? Motion,
        string? WaitingForRobotId,
        GridPosition? BlockedCell,
        string? TaskPhase,
        long TrafficRevision,
        long PlanRevision)
    {
        public static Observation From(
            FleetArrivalPredictionContext context,
            string? phase,
            long trafficRevision,
            long planRevision) =>
            new(
                context.CurrentCell,
                context.GoalCell,
                context.PathRevision,
                context.ActivePath.ToArray(),
                context.DispatchState,
                context.Motion,
                context.WaitingForRobotId,
                context.BlockedCell,
                phase,
                trafficRevision,
                planRevision);
    }

    private sealed record TrackedRobot(
        Observation Observation,
        RealtimeEtaPrediction Prediction);
}
