using RobotSim.Core.Map;

namespace RobotSim.Core.Traffic;

/// <summary>跨拍时间窗租约的可配置边界。</summary>
public sealed record TimeWindowLeaseOptions(
    int HorizonCells = 4,
    int SafetyBufferTicks = 2,
    int ValidityTicks = 5,
    int ActivationOffsetTicks = 0,
    int AdaptiveTailDivisor = 2,
    int MaxAdaptiveTailTicks = 120,
    bool UseDynamicEta = true,
    int MaxActiveLeases = 10_000,
    bool EnableFarConflictPrefixAdmission = false,
    bool EnableSelectivePriorityPreemption = false,
    bool EnableAdaptiveLeaseConflictResolution = false,
    bool EnableConflictAwareRerouting = false,
    int MaxConflictReroutesPerGoal = 1,
    bool EnableInitialLeaseAwareRouteSelection = false,
    bool EnableJointLeaseAwareRouteSelection = false,
    int MaxJointLeaseRouteRobots = 6,
    bool EnableContentionAdaptiveHorizon = false,
    int ContendedHorizonCells = 1,
    int MaxContendedHorizonTicks = 0,
    int ContendedHorizonCooldownTicks = 0,
    bool EnableProgressDrivenHorizon = false,
    int MinProgressStalledConflictRobots = 3,
    bool EnablePressureDrivenLeaseSuspension = false,
    int MinPressureLeaseDeferredRobots = 3,
    int MinPressureLeaseDeferredTicks = 1,
    int PressureLeaseSuspensionTicks = 100,
    int PressureLeaseSuspensionProbeTicks = 0,
    bool EnableRecoveryCircuitBreaker = false,
    int RecoveryCircuitBreakerAttemptThreshold = 2,
    int RecoveryCircuitBreakerHoldTicks = 0)
{
    public static TimeWindowLeaseOptions Default { get; } = new();

    /// <summary>
    /// 租约被显式启用且未覆盖参数时使用的候选配置：并发无进展冲突车达到 3 时
    /// 才对该车启用拥塞短窗。同一机器人连续恢复两次后，租约让位纯空间调度并
    /// 至少保持 480 tick，避免预测性准入继续扰动已经反复退让的交通上下文。
    /// 该配置本身不启用租约；是否装配由场地/车队推荐或显式开关决定。
    /// 压力驱动退场保持默认关闭。
    /// </summary>
    public static TimeWindowLeaseOptions Recommended { get; } =
        Default with
        {
            EnableProgressDrivenHorizon = true,
            EnableRecoveryCircuitBreaker = true,
            RecoveryCircuitBreakerAttemptThreshold = 2,
            RecoveryCircuitBreakerHoldTicks = 480
        };

    public void Validate()
    {
        if (HorizonCells is < 1 or > 64)
        {
            throw new ArgumentOutOfRangeException(
                nameof(HorizonCells),
                HorizonCells,
                "时间窗租约前视格数必须在 1..64 内。");
        }
        if (SafetyBufferTicks is < 0 or > 600)
        {
            throw new ArgumentOutOfRangeException(
                nameof(SafetyBufferTicks),
                SafetyBufferTicks,
                "时间窗安全缓冲必须在 0..600 tick 内。");
        }
        if (ValidityTicks is < 1 or > 600)
        {
            throw new ArgumentOutOfRangeException(
                nameof(ValidityTicks),
                ValidityTicks,
                "时间窗租约有效期必须在 1..600 tick 内。");
        }
        if (ActivationOffsetTicks is < 0 or > 600)
        {
            throw new ArgumentOutOfRangeException(
                nameof(ActivationOffsetTicks),
                ActivationOffsetTicks,
                "时间窗激活偏移必须在 0..600 tick 内。");
        }
        if (AdaptiveTailDivisor is < 0 or > 100)
        {
            throw new ArgumentOutOfRangeException(
                nameof(AdaptiveTailDivisor),
                AdaptiveTailDivisor,
                "等待龄尾部折算除数必须在 0..100 内；0 表示关闭。");
        }
        if (MaxAdaptiveTailTicks is < 0 or > 10_000)
        {
            throw new ArgumentOutOfRangeException(
                nameof(MaxAdaptiveTailTicks),
                MaxAdaptiveTailTicks,
                "自适应尾部缓冲上限必须在 0..10000 tick 内。");
        }
        if (MaxActiveLeases is < 1 or > 1_000_000)
        {
            throw new ArgumentOutOfRangeException(
                nameof(MaxActiveLeases),
                MaxActiveLeases,
                "时间窗租约容量必须在 1..1000000 内。");
        }
        if (MaxConflictReroutesPerGoal is < 0 or > 100)
        {
            throw new ArgumentOutOfRangeException(
                nameof(MaxConflictReroutesPerGoal),
                MaxConflictReroutesPerGoal,
                "每目标租约冲突重规划次数必须在 0..100 内。");
        }
        if (MaxJointLeaseRouteRobots is < 0 or > 32)
        {
            throw new ArgumentOutOfRangeException(
                nameof(MaxJointLeaseRouteRobots),
                MaxJointLeaseRouteRobots,
                "联合租约选路参与的车辆数上限必须在 0..32 内。");
        }
        if (ContendedHorizonCells < 1 ||
            ContendedHorizonCells > HorizonCells)
        {
            throw new ArgumentOutOfRangeException(
                nameof(ContendedHorizonCells),
                ContendedHorizonCells,
                "拥塞前视格数必须在 1..HorizonCells 内。");
        }
        if (MaxContendedHorizonTicks is < 0 or > 10_000)
        {
            throw new ArgumentOutOfRangeException(
                nameof(MaxContendedHorizonTicks),
                MaxContendedHorizonTicks,
                "连续拥塞前视上限必须在 0..10000 tick 内；0 表示不限。");
        }
        if (ContendedHorizonCooldownTicks is < 0 or > 10_000)
        {
            throw new ArgumentOutOfRangeException(
                nameof(ContendedHorizonCooldownTicks),
                ContendedHorizonCooldownTicks,
                "拥塞前视冷却必须在 0..10000 tick 内；0 表示不冷却。");
        }
        if (MinProgressStalledConflictRobots is < 1 or > 100)
        {
            throw new ArgumentOutOfRangeException(
                nameof(MinProgressStalledConflictRobots),
                MinProgressStalledConflictRobots,
                "进展收缩所需的最小并发冲突车辆数必须在 1..100 内。");
        }
        if (MinPressureLeaseDeferredRobots is < 1 or > 1_000)
        {
            throw new ArgumentOutOfRangeException(
                nameof(MinPressureLeaseDeferredRobots),
                MinPressureLeaseDeferredRobots,
                "压力退场所需的最小并发租约暂缓车辆数必须在 1..1000 内。");
        }
        if (MinPressureLeaseDeferredTicks is < 1 or > 10_000)
        {
            throw new ArgumentOutOfRangeException(
                nameof(MinPressureLeaseDeferredTicks),
                MinPressureLeaseDeferredTicks,
                "压力退场前的最小连续暂缓拍数必须在 1..10000 内。");
        }
        if (PressureLeaseSuspensionTicks is < 1 or > 100_000)
        {
            throw new ArgumentOutOfRangeException(
                nameof(PressureLeaseSuspensionTicks),
                PressureLeaseSuspensionTicks,
                "压力触发租约退场的持续拍数必须在 1..100000 内。");
        }
        if (PressureLeaseSuspensionProbeTicks is < 0 or > 100_000)
        {
            throw new ArgumentOutOfRangeException(
                nameof(PressureLeaseSuspensionProbeTicks),
                PressureLeaseSuspensionProbeTicks,
                "压力退场无进展回滚拍数必须在 0..100000 内；0 表示关闭。");
        }
        if (RecoveryCircuitBreakerAttemptThreshold is < 1 or > 100)
        {
            throw new ArgumentOutOfRangeException(
                nameof(RecoveryCircuitBreakerAttemptThreshold),
                RecoveryCircuitBreakerAttemptThreshold,
                "恢复熔断开启所需的连续恢复尝试次数必须在 1..100 内。");
        }
        if (RecoveryCircuitBreakerHoldTicks is < 0 or > 10_000)
        {
            throw new ArgumentOutOfRangeException(
                nameof(RecoveryCircuitBreakerHoldTicks),
                RecoveryCircuitBreakerHoldTicks,
                "恢复熔断最短保持拍数必须在 0..10000 内。");
        }
    }
}

public readonly record struct TimeWindowLeaseWindow(
    GridPosition Cell,
    long StartTick,
    long EndTick);

public sealed record TimeWindowLeaseGateRejection(
    string RobotId,
    long Tick,
    GridPosition Cell,
    long PathRevision);

public sealed record TimeWindowLeaseConflictObservation(
    string RobotId,
    string? BlockingRobotId,
    GridPosition Cell,
    long SinceTick,
    long ObservedTick);

/// <summary>
/// 在自动执行段进入 TRAF 前校验其未来格是否都持有当前路径版本的有效租约。
/// </summary>
public interface ITimeWindowLeaseReservationValidator
{
    /// <summary>
    /// 校验整段预约并把本次实际匹配的租约令牌写入 <paramref name="leaseTokens"/>。
    /// </summary>
    /// <remarks>
    /// 首格是机器人当前格，只由 TRAF 的连续换约语义检查；其后每个未来格都必须有
    /// 同一机器人、同一路径版本、尚未过期且结束时刻晚于当前拍的活动租约。
    /// </remarks>
    bool TryValidateReservation(
        string robotId,
        GridPosition currentCell,
        IReadOnlyList<GridPosition> reservedSegment,
        long pathRevision,
        long tick,
        out IReadOnlyList<string> leaseTokens);
}

/// <summary>
/// 在路径刚刚安装、下一拍调度尚未执行时，为当前机器人补齐本拍租约准入。
/// </summary>
public interface ITimeWindowLeasePathAdmissionPort
{
    /// <summary>
    /// 对一条已经安装的新路径立即计算短视窗租约，并按优先级解决冲突。
    /// </summary>
    TrafficSchedulingDecision AdmitInstalledPath(
        TrafficSchedulingRobotContext robot,
        long tick,
        IReadOnlyDictionary<string, int> priorityRanks);
}

/// <summary>在内层调度器完成原选路后，评估只属于租约层的旁路候选覆盖。</summary>
public interface ITimeWindowLeaseRouteRefinementPolicy
{
    /// <summary>返回需要替换的机器人路线索引；索引相对“原候选 + 覆盖候选”。</summary>
    IReadOnlyDictionary<string, int> SelectRouteOverrides(
        TrafficSchedulingRequest request,
        TrafficSchedulingPlan selectedPlan,
        IReadOnlyDictionary<string, IReadOnlyList<TrafficRouteCandidate>>
            overlayCandidates);
}

/// <summary>向路径层提供只读租约冲突信号，不直接触发或安装路径。</summary>
public interface ITimeWindowLeaseRoutingSignal
{
    bool ConflictAwareReroutingEnabled { get; }

    bool LeaseAwareRouteCandidateGenerationEnabled { get; }

    int RoutingHorizonCells { get; }

    int MaxConflictReroutesPerGoal { get; }

    bool TryGetActiveConflict(
        string robotId,
        out TimeWindowLeaseConflictObservation conflict);

    IReadOnlyList<TimeWindowLease> CaptureActiveLeases(
        string excludedRobotId,
        long tick);
}

public sealed record TimeWindowLease(
    string Token,
    string RobotId,
    GridPosition Cell,
    long StartTick,
    long EndTick,
    long IssuedTick,
    long ValidUntilTick,
    long PathRevision,
    long Version);

public readonly record struct TimeWindowLeaseResult(
    bool Granted,
    string Code,
    string? BlockingRobotId = null,
    GridPosition? BlockingCell = null,
    IReadOnlyList<TimeWindowLease>? Leases = null)
{
    public static TimeWindowLeaseResult Rejected(
        string code,
        string? blockingRobotId = null,
        GridPosition? blockingCell = null) =>
        new(false, code, blockingRobotId, blockingCell);
}

public sealed record TimeWindowLeaseDiagnostics(
    int ActiveLeaseCount,
    int IssuedCount,
    int RenewedCount,
    int RevokedCount,
    int ExpiredCount,
    int ConflictRejectionCount,
    int ConsumedCount = 0);

public sealed record TimeWindowLeaseRuntimeSnapshot(
    bool Enabled,
    int ActiveLeaseCount,
    int IssuedCount,
    int RenewedCount,
    int RevokedCount,
    int ExpiredCount,
    int ConsumedCount,
    int ConflictRejectionCount,
    int DeferredConflictCount,
    long? EarliestWindowStartTick,
    long? LatestP95EndTick,
    long? NextExpiryTick,
    long MaximumLeaseVersion,
    int MaximumDeferralTicks,
    IReadOnlyList<RobotTimeWindowLeaseRuntimeSnapshot> Robots)
{
    /// <summary>自动预约因未匹配到有效租约而被准入端口拒绝的累计次数。</summary>
    public int ReservationGateRejectionCount { get; init; }

    /// <summary>最近一次自动预约租约门禁拒绝的定位信息。</summary>
    public TimeWindowLeaseGateRejection?
        LastReservationGateRejection { get; init; }

    /// <summary>因远期格冲突而保留近端租约前缀的累计截断次数。</summary>
    public int ConflictPrefixTruncationCount { get; init; }

    /// <summary>只撤销真正冲突的低优先级租约的累计次数。</summary>
    public int SelectivePriorityPreemptionCount { get; init; }

    /// <summary>首次多候选选路因租约冲突更少而替换原选择结果的累计次数。</summary>
    public int LeaseAwareRouteSelectionCount { get; init; }

    /// <summary>联合选路中被组合方案替换候选的机器人累计次数。</summary>
    public int JointLeaseAwareRouteSelectionCount { get; init; }

    /// <summary>联合选路单次实际参与枚举的最大候选车辆数。</summary>
    public int MaxJointLeaseRouteRobotsEvaluated { get; init; }

    /// <summary>联合选路累计求值的候选组合数量。</summary>
    public long JointLeaseRouteCombinationEvaluationCount { get; init; }

    /// <summary>当前交通调度拍正在使用的最小前视格数。</summary>
    public int CurrentEffectiveHorizonCells { get; init; }

    /// <summary>因检测到租约冲突而收缩前视的累计调度拍数。</summary>
    public long ContendedHorizonTickCount { get; init; }

    /// <summary>当前连续收缩前视的拍数；冲突清除后归零。</summary>
    public int CurrentContendedHorizonStreakTicks { get; init; }

    /// <summary>连续收缩预算耗尽后是否已强制恢复正常前视。</summary>
    public bool ContendedHorizonBudgetExhausted { get; init; }

    /// <summary>当前仍需保持正常前视的冷却拍数。</summary>
    public int CurrentContendedHorizonCooldownTicks { get; init; }

    /// <summary>因冷却而未再次收缩前视的累计拍数。</summary>
    public long ContendedHorizonCooldownBlockedTickCount { get; init; }

    /// <summary>因本车无进展且仍有租约冲突而收缩前视的累计车·拍数。</summary>
    public long ProgressDrivenHorizonShrinkCount { get; init; }

    /// <summary>当前同时满足无进展且带租约冲突的候选车辆数。</summary>
    public int CurrentStalledConflictRobotCount { get; init; }

    /// <summary>进展驱动前视运行中观察到的最大并发无进展冲突车辆数。</summary>
    public int MaxProgressStalledConflictRobotsObserved { get; init; }

    /// <summary>当前因持续租约冲突压力而暂时退出租约准入的车辆数。</summary>
    public int CurrentLeaseSuspendedRobotCount { get; init; }

    /// <summary>累计触发的车辆租约退场次数。</summary>
    public long LeaseSuspensionActivationCount { get; init; }

    /// <summary>累计租约退场到期后重新恢复租约准入的次数。</summary>
    public long LeaseSuspensionReentryCount { get; init; }

    /// <summary>因退场内持续无进展而被进展探针提前恢复租约准入的次数。</summary>
    public long LeaseSuspensionEarlyReentryCount { get; init; }

    /// <summary>租约退场期间自动预约通过硬门禁时未使用租约令牌的累计次数。</summary>
    public long LeaseSuspensionAdmissionBypassCount { get; init; }

    /// <summary>观察到的最大并发“无进展、带租约冲突且持续暂缓”车辆数。</summary>
    public int MaxPressureLeaseDeferredRobotsObserved { get; init; }

    /// <summary>当前拍满足压力退场条件、尚未退场的候选车辆数。</summary>
    public int CurrentPressureLeaseDeferredRobotCount { get; init; }

    public static TimeWindowLeaseRuntimeSnapshot Disabled { get; } =
        new(
            false,
            0,
            0,
            0,
            0,
            0,
            0,
            0,
            0,
            null,
            null,
            null,
            0,
            0,
            Array.Empty<RobotTimeWindowLeaseRuntimeSnapshot>());
}

public sealed record RobotTimeWindowLeaseRuntimeSnapshot(
    string RobotId,
    int ActiveLeaseCount,
    long? EarliestWindowStartTick,
    long? LatestP95EndTick,
    long? NextExpiryTick,
    long MaximumLeaseVersion,
    int DeferredConflictCount,
    long? DeferredSinceTick,
    int CurrentDeferralTicks)
{
    /// <summary>该车当前活动租约冲突；无冲突或已准入时为 null。</summary>
    public TimeWindowLeaseConflictObservation? ActiveConflict { get; init; }

    /// <summary>该车因压力退场时允许绕过租约门禁的截止拍；未退场为 null。</summary>
    public long? LeaseSuspendedUntilTick { get; init; }
}

public sealed record TimeWindowLeaseCheckpoint
{
    public static TimeWindowLeaseCheckpoint Empty { get; } =
        new(Array.Empty<TimeWindowLease>());

    public TimeWindowLeaseCheckpoint(
        IReadOnlyList<TimeWindowLease> Leases)
    {
        ArgumentNullException.ThrowIfNull(Leases);
        TimeWindowLease[] leases = Leases.ToArray();
        if (leases.Any(lease =>
                lease is null ||
                string.IsNullOrWhiteSpace(lease.Token) ||
                string.IsNullOrWhiteSpace(lease.RobotId) ||
                lease.StartTick < 0 ||
                lease.EndTick <= lease.StartTick ||
                lease.IssuedTick < 0 ||
                lease.ValidUntilTick < lease.IssuedTick ||
                lease.PathRevision < 0 ||
                lease.Version < 1 ||
                lease.Cell.Row < 0 ||
                lease.Cell.Column < 0) ||
            leases.GroupBy(
                    lease => lease.Token,
                    StringComparer.Ordinal)
                .Any(group => group.Count() > 1))
        {
            throw new ArgumentException(
                "时间窗租约检查点包含非法或重复租约。",
                nameof(Leases));
        }

        for (int left = 0; left < leases.Length; left++)
        {
            for (int right = left + 1; right < leases.Length; right++)
            {
                if (leases[left].Cell == leases[right].Cell &&
                    !string.Equals(
                        leases[left].RobotId,
                        leases[right].RobotId,
                        StringComparison.Ordinal) &&
                    Overlap(
                        leases[left].StartTick,
                        leases[left].EndTick,
                        leases[right].StartTick,
                        leases[right].EndTick))
                {
                    throw new ArgumentException(
                        "时间窗租约检查点包含跨机器人重叠窗口。",
                        nameof(Leases));
                }
            }
        }

        this.Leases = Array.AsReadOnly(leases);
    }

    public IReadOnlyList<TimeWindowLease> Leases { get; }

    private static bool Overlap(
        long firstStart,
        long firstEnd,
        long secondStart,
        long secondEnd) =>
        firstStart < secondEnd && firstEnd > secondStart;
}

/// <summary>
/// 跨拍、带令牌和版本的未来格时间窗租约表。
/// </summary>
/// <remarks>
/// 租约只负责未来 `(格, 时间区间)` 的互斥准入；车辆真正进入格时仍必须通过
/// TRAF 的原子空间预约。租约过期、路线版本变化或显式撤销后不能继续放行。
/// </remarks>
public sealed class TimeWindowLeaseTable
{
    private readonly Dictionary<string, TimeWindowLease> _leases =
        new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<string>> _tokensByRobot =
        new(StringComparer.Ordinal);
    private readonly int _maxActiveLeases;
    private long _nextTokenSequence;
    private int _issuedCount;
    private int _renewedCount;
    private int _revokedCount;
    private int _expiredCount;
    private int _consumedCount;
    private int _conflictRejectionCount;

    public TimeWindowLeaseTable(int maxActiveLeases = 10_000)
    {
        if (maxActiveLeases < 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxActiveLeases));
        }

        _maxActiveLeases = maxActiveLeases;
    }

    public IReadOnlyList<TimeWindowLease> CaptureLeases() =>
        Array.AsReadOnly(_leases.Values
            .OrderBy(lease => lease.StartTick)
            .ThenBy(lease => lease.Cell.Row)
            .ThenBy(lease => lease.Cell.Column)
            .ThenBy(lease => lease.RobotId, StringComparer.Ordinal)
            .ToArray());

    public TimeWindowLeaseDiagnostics CaptureDiagnostics() =>
        new(
            _leases.Count,
            _issuedCount,
            _renewedCount,
            _revokedCount,
            _expiredCount,
            _conflictRejectionCount,
            _consumedCount);

    public TimeWindowLeaseCheckpoint CaptureCheckpoint() =>
        new(Array.AsReadOnly(CaptureLeases().ToArray()));

    public void RestoreCheckpoint(TimeWindowLeaseCheckpoint checkpoint)
    {
        ArgumentNullException.ThrowIfNull(checkpoint);
        ArgumentNullException.ThrowIfNull(checkpoint.Leases);
        if (checkpoint.Leases.Count > _maxActiveLeases)
        {
            throw new InvalidDataException(
                "时间窗租约检查点超过当前容量。");
        }

        TimeWindowLease[] leases = checkpoint.Leases.ToArray();
        if (leases.Any(lease =>
                lease is null ||
                string.IsNullOrWhiteSpace(lease.Token) ||
                string.IsNullOrWhiteSpace(lease.RobotId) ||
                lease.StartTick < 0 ||
                lease.EndTick <= lease.StartTick ||
                lease.IssuedTick < 0 ||
                lease.ValidUntilTick < lease.IssuedTick ||
                lease.PathRevision < 0 ||
                lease.Version < 1 ||
                lease.Cell.Row < 0 ||
                lease.Cell.Column < 0) ||
            leases.GroupBy(
                    lease => lease.Token,
                    StringComparer.Ordinal)
                .Any(group => group.Count() > 1))
        {
            throw new InvalidDataException(
                "时间窗租约检查点包含非法或重复租约。");
        }

        for (int left = 0; left < leases.Length; left++)
        {
            for (int right = left + 1; right < leases.Length; right++)
            {
                if (leases[left].Cell == leases[right].Cell &&
                    !string.Equals(
                        leases[left].RobotId,
                        leases[right].RobotId,
                        StringComparison.Ordinal) &&
                    Overlaps(
                        leases[left].StartTick,
                        leases[left].EndTick,
                        leases[right].StartTick,
                        leases[right].EndTick))
                {
                    throw new InvalidDataException(
                        "时间窗租约检查点包含跨机器人重叠窗口。");
                }
            }
        }

        _leases.Clear();
        _tokensByRobot.Clear();
        foreach (TimeWindowLease lease in leases)
        {
            _leases[lease.Token] = lease;
            if (!_tokensByRobot.TryGetValue(
                    lease.RobotId,
                    out HashSet<string>? tokens))
            {
                tokens = new HashSet<string>(StringComparer.Ordinal);
                _tokensByRobot[lease.RobotId] = tokens;
            }
            tokens.Add(lease.Token);
        }
    }

    /// <summary>原子替换某机器人当前路径对应的全部租约。</summary>
    public TimeWindowLeaseResult ReplaceRobotLeases(
        string robotId,
        long pathRevision,
        IReadOnlyList<TimeWindowLeaseWindow> windows,
        long currentTick,
        long validUntilTick)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        ArgumentNullException.ThrowIfNull(windows);
        if (pathRevision < 0 ||
            currentTick < 0 ||
            validUntilTick < currentTick)
        {
            throw new ArgumentOutOfRangeException(nameof(pathRevision));
        }
        TimeWindowLeaseWindow[] requested = windows.ToArray();
        if (requested.Any(window =>
                window.Cell.Row < 0 ||
                window.Cell.Column < 0 ||
                window.StartTick < currentTick ||
                window.EndTick <= window.StartTick))
        {
            throw new ArgumentException(
                "时间窗必须包含非负格、起点不早于当前拍且结束晚于开始。",
                nameof(windows));
        }

        Expire(currentTick);
        var replacement = new List<TimeWindowLease>(
            requested.Length);
        var availableForRenewal = _tokensByRobot.TryGetValue(
                robotId,
                out HashSet<string>? existingTokens)
            ? existingTokens
                .Select(token => _leases[token])
                .OrderBy(lease => lease.StartTick)
                .ThenBy(lease => lease.Cell.Row)
                .ThenBy(lease => lease.Cell.Column)
                .ToList()
            : new List<TimeWindowLease>();
        var otherLeases = _leases.Values
            .Where(lease => !string.Equals(
                lease.RobotId,
                robotId,
                StringComparison.Ordinal))
            .ToArray();

        foreach (TimeWindowLeaseWindow window in requested)
        {
            TimeWindowLease? blocking = otherLeases
                .Where(lease =>
                    lease.Cell == window.Cell &&
                    Overlaps(
                        window.StartTick,
                        window.EndTick,
                        lease.StartTick,
                        lease.EndTick))
                .OrderBy(lease => lease.StartTick)
                .ThenBy(lease => lease.RobotId, StringComparer.Ordinal)
                .FirstOrDefault();
            if (blocking is not null)
            {
                _conflictRejectionCount =
                    SaturatingIncrement(_conflictRejectionCount);
                return TimeWindowLeaseResult.Rejected(
                    "TIME_WINDOW_CONFLICT",
                    blocking.RobotId,
                    blocking.Cell);
            }

            TimeWindowLease? renewal = availableForRenewal
                .FirstOrDefault(lease =>
                    lease.Cell == window.Cell &&
                    Overlaps(
                        window.StartTick,
                        window.EndTick,
                        lease.StartTick,
                        lease.EndTick));
            if (renewal is null)
            {
                renewal = new TimeWindowLease(
                    CreateToken(),
                    robotId,
                    window.Cell,
                    window.StartTick,
                    window.EndTick,
                    currentTick,
                    validUntilTick,
                    pathRevision,
                    Version: 1);
            }
            else
            {
                availableForRenewal.Remove(renewal);
                long nextVersion = renewal.Version == long.MaxValue
                    ? throw new InvalidOperationException(
                        "时间窗租约版本已达到可表示上限。")
                    : renewal.Version + 1;
                renewal = renewal with
                {
                    PathRevision = pathRevision,
                    ValidUntilTick = validUntilTick,
                    Version = nextVersion,
                };
            }

            replacement.Add(renewal);
        }

        if (_leases.Count - (existingTokens?.Count ?? 0) +
            replacement.Count > _maxActiveLeases)
        {
            return TimeWindowLeaseResult.Rejected(
                "TIME_WINDOW_CAPACITY_EXCEEDED");
        }

        HashSet<string> renewingTokens = replacement
            .Where(lease => _leases.ContainsKey(lease.Token))
            .Select(lease => lease.Token)
            .ToHashSet(StringComparer.Ordinal);
        HashSet<string> oldTokens = _tokensByRobot.TryGetValue(
                robotId,
                out HashSet<string>? currentTokens)
            ? new HashSet<string>(
                currentTokens,
                StringComparer.Ordinal)
            : new HashSet<string>(StringComparer.Ordinal);
        int obsoleteTokens = oldTokens.Count(token =>
            !renewingTokens.Contains(token));
        foreach (string token in oldTokens)
        {
            _leases.Remove(token);
        }
        _tokensByRobot.Remove(robotId);
        _revokedCount = obsoleteTokens >
            int.MaxValue - _revokedCount
                ? int.MaxValue
                : _revokedCount + obsoleteTokens;
        foreach (TimeWindowLease lease in replacement)
        {
            _leases[lease.Token] = lease;
            if (!_tokensByRobot.TryGetValue(
                    robotId,
                    out HashSet<string>? tokens))
            {
                tokens = new HashSet<string>(StringComparer.Ordinal);
                _tokensByRobot[robotId] = tokens;
            }
            tokens.Add(lease.Token);
            if (renewingTokens.Contains(lease.Token))
            {
                _renewedCount = SaturatingIncrement(_renewedCount);
            }
            else
            {
                _issuedCount = SaturatingIncrement(_issuedCount);
            }
        }

        return new TimeWindowLeaseResult(
            true,
            replacement.Count == 0
                ? "TIME_WINDOW_EMPTY"
                : "TIME_WINDOW_GRANTED",
            Leases: Array.AsReadOnly(replacement.ToArray()));
    }

    public bool TryRenew(
        string token,
        long pathRevision,
        GridPosition cell,
        long startTick,
        long endTick,
        long currentTick,
        long validUntilTick,
        out TimeWindowLease renewed,
        out string? blockingRobotId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(token);
        blockingRobotId = null;
        renewed = null!;
        if (!_leases.TryGetValue(token, out TimeWindowLease? existing) ||
            currentTick > existing.ValidUntilTick ||
            pathRevision < existing.PathRevision ||
            cell != existing.Cell ||
            startTick < currentTick ||
            endTick <= startTick ||
            validUntilTick < currentTick)
        {
            return false;
        }

        TimeWindowLease? blocking = _leases.Values
            .Where(lease =>
                !string.Equals(
                    lease.Token,
                    token,
                    StringComparison.Ordinal) &&
                lease.Cell == cell &&
                Overlaps(
                    startTick,
                    endTick,
                    lease.StartTick,
                    lease.EndTick))
            .OrderBy(lease => lease.StartTick)
            .FirstOrDefault();
        if (blocking is not null)
        {
            blockingRobotId = blocking.RobotId;
            return false;
        }

        long version = existing.Version == long.MaxValue
            ? throw new InvalidOperationException(
                "时间窗租约版本已达到可表示上限。")
            : existing.Version + 1;
        renewed = existing with
        {
            PathRevision = pathRevision,
            StartTick = startTick,
            EndTick = endTick,
            IssuedTick = currentTick,
            ValidUntilTick = validUntilTick,
            Version = version,
        };
        _leases[token] = renewed;
        _renewedCount = SaturatingIncrement(_renewedCount);
        return true;
    }

    public bool TryUse(
        string robotId,
        GridPosition cell,
        long tick)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        return _leases.Values.Any(lease =>
            string.Equals(
                lease.RobotId,
                robotId,
                StringComparison.Ordinal) &&
            lease.Cell == cell &&
            tick >= lease.StartTick &&
            tick < lease.EndTick &&
            tick <= lease.ValidUntilTick);
    }

    /// <summary>
    /// 查找可授权一次 TRAF 预占的租约。
    /// </summary>
    /// <remarks>
    /// 这与车辆真正进入格时的 <see cref="TryUse"/> 不同：TRAF 可以在预测进入窗口
    /// 开始之前预占未来格，因此只要租约已发放、路径版本匹配、尚未过期且窗口尚未
    /// 结束，就足以作为预约准入凭证。租约开始时刻仍用于判断车辆是否已到实际可进入
    /// 时间窗。
    /// </remarks>
    internal TimeWindowLease[] CaptureAdmissibleLeases(
        string robotId,
        GridPosition cell,
        long pathRevision,
        long tick)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        if (cell.Row < 0 || cell.Column < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(cell));
        }
        if (pathRevision < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(pathRevision));
        }
        if (tick < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(tick));
        }
        if (!_tokensByRobot.TryGetValue(
                robotId,
                out HashSet<string>? tokens))
        {
            return Array.Empty<TimeWindowLease>();
        }

        return tokens
            .Select(token => _leases[token])
            .Where(lease =>
                lease.Cell == cell &&
                lease.PathRevision == pathRevision &&
                tick >= lease.IssuedTick &&
                tick < lease.EndTick &&
                tick <= lease.ValidUntilTick)
            .OrderBy(lease => lease.StartTick)
            .ThenBy(lease => lease.Version)
            .ThenBy(lease => lease.Token, StringComparer.Ordinal)
            .ToArray();
    }

    public int TryConsume(
        string robotId,
        GridPosition cell,
        long tick)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        if (tick < 0 ||
            !_tokensByRobot.TryGetValue(
                robotId,
                out HashSet<string>? tokens))
        {
            return 0;
        }

        string? consumed = tokens
            .Where(token =>
            {
                TimeWindowLease lease = _leases[token];
                return lease.Cell == cell &&
                    tick < lease.EndTick &&
                    tick <= lease.ValidUntilTick;
            })
            .OrderBy(token => _leases[token].StartTick)
            .ThenBy(token => token, StringComparer.Ordinal)
            .FirstOrDefault();
        if (consumed is not null)
        {
            _leases.Remove(consumed);
            RemoveTokenIndex(robotId, consumed);
            _consumedCount = SaturatingIncrement(_consumedCount);
            return 1;
        }
        return 0;
    }

    public bool Revoke(string token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(token);
        if (!_leases.Remove(token, out TimeWindowLease? lease))
        {
            return false;
        }
        RemoveTokenIndex(lease.RobotId, token);
        _revokedCount = SaturatingIncrement(_revokedCount);
        return true;
    }

    public int RevokeRobot(string robotId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        if (!_tokensByRobot.Remove(
                robotId,
                out HashSet<string>? tokens))
        {
            return 0;
        }
        foreach (string token in tokens)
        {
            _leases.Remove(token);
        }
        _revokedCount = tokens.Count > int.MaxValue - _revokedCount
            ? int.MaxValue
            : _revokedCount + tokens.Count;
        return tokens.Count;
    }

    /// <summary>
    /// 只撤销与申请窗口真正重叠、且允许被抢占的低优先级租约。
    /// </summary>
    /// <remarks>
    /// 先收集完整冲突集合并验证每个阻塞方都可抢占；任一阻塞方不可抢占时保持原表
    /// 不变。原子性约束的是“是否允许撤销”，不是只保留第一条冲突。
    /// </remarks>
    public TimeWindowLeaseResult RevokeConflictingLeases(
        string requestingRobotId,
        IReadOnlyList<TimeWindowLeaseWindow> windows,
        long currentTick,
        Func<string, bool> canPreemptRobot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(requestingRobotId);
        ArgumentNullException.ThrowIfNull(windows);
        ArgumentNullException.ThrowIfNull(canPreemptRobot);
        if (currentTick < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(currentTick));
        }

        Expire(currentTick);
        TimeWindowLeaseWindow[] requested = windows.ToArray();
        TimeWindowLease[] conflicts = _leases.Values
            .Where(lease =>
                !string.Equals(
                    lease.RobotId,
                    requestingRobotId,
                    StringComparison.Ordinal) &&
                requested.Any(window =>
                    lease.Cell == window.Cell &&
                    Overlaps(
                        window.StartTick,
                        window.EndTick,
                        lease.StartTick,
                        lease.EndTick)))
            .OrderBy(lease => lease.Cell.Row)
            .ThenBy(lease => lease.Cell.Column)
            .ThenBy(lease => lease.RobotId, StringComparer.Ordinal)
            .ThenBy(lease => lease.StartTick)
            .ThenBy(lease => lease.Token, StringComparer.Ordinal)
            .ToArray();
        if (conflicts.Length == 0)
        {
            return new TimeWindowLeaseResult(
                true,
                "TIME_WINDOW_NO_CONFLICT",
                Leases: Array.Empty<TimeWindowLease>());
        }

        TimeWindowLease? denied = conflicts.FirstOrDefault(lease =>
            !canPreemptRobot(lease.RobotId));
        if (denied is not null)
        {
            return TimeWindowLeaseResult.Rejected(
                "TIME_WINDOW_PREEMPTION_DENIED",
                denied.RobotId,
                denied.Cell);
        }

        foreach (TimeWindowLease lease in conflicts)
        {
            Revoke(lease.Token);
        }
        return new TimeWindowLeaseResult(
            true,
            "TIME_WINDOW_PREEMPTED",
            Leases: Array.AsReadOnly(conflicts));
    }

    public int Expire(long currentTick)
    {
        if (currentTick < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(currentTick));
        }
        string[] expired = _leases
            .Where(pair => currentTick > pair.Value.ValidUntilTick)
            .Select(pair => pair.Key)
            .ToArray();
        foreach (string token in expired)
        {
            TimeWindowLease lease = _leases[token];
            _leases.Remove(token);
            RemoveTokenIndex(lease.RobotId, token);
        }
        if (expired.Length > 0)
        {
            _expiredCount += expired.Length;
        }
        return expired.Length;
    }

    public int RevokeRobotExceptPath(
        string robotId,
        long pathRevision,
        IReadOnlySet<GridPosition> desiredCells,
        long currentTick)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        ArgumentNullException.ThrowIfNull(desiredCells);
        Expire(currentTick);
        if (!_tokensByRobot.TryGetValue(
                robotId,
                out HashSet<string>? tokens))
        {
            return 0;
        }
        string[] obsolete = tokens
            .Where(token =>
            {
                TimeWindowLease lease = _leases[token];
                return lease.PathRevision != pathRevision ||
                    !desiredCells.Contains(lease.Cell);
            })
            .ToArray();
        foreach (string token in obsolete)
        {
            Revoke(token);
        }
        return obsolete.Length;
    }

    public void Clear()
    {
        _leases.Clear();
        _tokensByRobot.Clear();
        _nextTokenSequence = 0;
        _issuedCount = 0;
        _renewedCount = 0;
        _revokedCount = 0;
        _expiredCount = 0;
        _consumedCount = 0;
        _conflictRejectionCount = 0;
    }

    private void RemoveTokenIndex(string robotId, string token)
    {
        if (!_tokensByRobot.TryGetValue(
                robotId,
                out HashSet<string>? tokens))
        {
            return;
        }
        tokens.Remove(token);
        if (tokens.Count == 0)
        {
            _tokensByRobot.Remove(robotId);
        }
    }

    private string CreateToken()
    {
        if (_nextTokenSequence == long.MaxValue)
        {
            throw new InvalidOperationException(
                "时间窗租约令牌序列已达到上限。");
        }
        string token;
        do
        {
            _nextTokenSequence++;
            token = $"lease-{_nextTokenSequence:D12}";
        }
        while (_leases.ContainsKey(token));
        return token;
    }

    private static bool Overlaps(
        long firstStart,
        long firstEnd,
        long secondStart,
        long secondEnd) =>
        firstStart < secondEnd && firstEnd > secondStart;

    private static int SaturatingIncrement(int value) =>
        value == int.MaxValue ? int.MaxValue : value + 1;
}

/// <summary>
/// 在原有全局调度结果上增加跨拍时间窗租约准入。
/// </summary>
/// <remarks>
/// 仅用于自动路径机器人。人工键控、退让和失败恢复不属于本调度候选；
/// 自动车辆必须取得未来短视窗的全部租约后才能提交当前段预约。
/// </remarks>
public sealed class PersistentTimeWindowTrafficScheduler
    : ITrafficScheduler,
      ITrafficSchedulerIdentity,
      ITrafficLayoutIdentity,
      ITrafficCellEstimateConsumer,
      ITrafficSchedulingRouteGuidance,
      ITrafficSchedulingTransitionGuidance,
      IFleetPlanContentOwnershipPolicy,
      ITrafficSchedulerReset,
      ITimeWindowLeaseCheckpointPort,
      ITimeWindowLeaseReservationValidator,
      ITimeWindowLeasePathAdmissionPort,
      ITimeWindowLeaseRouteRefinementPolicy,
      ITimeWindowLeaseRoutingSignal
{
    private readonly ITrafficScheduler _inner;
    private readonly TimeWindowLeaseTable _leaseTable;
    private int _deferredConflictCount;
    private int _reservationGateRejectionCount;
    private int _conflictPrefixTruncationCount;
    private int _selectivePriorityPreemptionCount;
    private int _leaseAwareRouteSelectionCount;
    private int _jointLeaseAwareRouteSelectionCount;
    private int _maxJointLeaseRouteRobotsEvaluated;
    private long _jointLeaseRouteCombinationEvaluationCount;
    private int _effectiveHorizonCells;
    private long _contendedHorizonTickCount;
    private int _contendedHorizonStreakTicks;
    private bool _contendedHorizonBudgetExhausted;
    private int _contendedHorizonCooldownRemaining;
    private long _contendedHorizonCooldownBlockedTickCount;
    private long _progressDrivenHorizonShrinkCount;
    private int _effectiveProgressStalledConflictRobotCount;
    private bool _progressDrivenHorizonActive;
    private int _maxProgressStalledConflictRobotsObserved;
    private long _leaseSuspensionActivationCount;
    private long _leaseSuspensionReentryCount;
    private long _leaseSuspensionEarlyReentryCount;
    private long _leaseSuspensionAdmissionBypassCount;
    private bool _recoveryCircuitBreakerActive;
    private long _recoveryCircuitBreakerActivationCount;
    private long _recoveryCircuitBreakerTickCount;
    private long _recoveryCircuitBreakerHoldUntilTick;
    private int _maxPressureLeaseDeferredRobotsObserved;
    private int _currentPressureLeaseDeferredRobotCount;
    private TimeWindowLeaseGateRejection?
        _lastReservationGateRejection;
    private readonly Dictionary<string, int> _deferredCountByRobot =
        new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _deferralSinceByRobot =
        new(StringComparer.Ordinal);
    private readonly Dictionary<string, TimeWindowLeaseConflictObservation>
        _leaseConflictByRobot = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (
        GridPosition Cell,
        int RemainingCells,
        long PathRevision)> _horizonProgress =
        new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _leaseSuspendedUntilByRobot =
        new(StringComparer.Ordinal);
    private readonly Dictionary<string, (
        GridPosition Cell,
        int RemainingCells)> _leaseSuspensionProgressBaselineByRobot =
        new(StringComparer.Ordinal);
    private readonly Dictionary<string, long>
        _leaseSuspensionProgressObservedAtByRobot =
            new(StringComparer.Ordinal);
    private readonly HashSet<string> _progressStalledRobots =
        new(StringComparer.Ordinal);
    private long _lastScheduleTick;

    public PersistentTimeWindowTrafficScheduler(
        ITrafficScheduler inner,
        TimeWindowLeaseOptions? options = null)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        Options = options ?? TimeWindowLeaseOptions.Default;
        Options.Validate();
        _effectiveHorizonCells = Options.HorizonCells;
        _leaseTable = new TimeWindowLeaseTable(
            Options.MaxActiveLeases);
    }

    public string PolicyId =>
        nameof(PersistentTimeWindowTrafficScheduler);

    public bool AllocatesRoutes => _inner.AllocatesRoutes;

    public ITrafficScheduler InnerScheduler => _inner;

    public string? TrafficLayoutFingerprint =>
        (_inner as ITrafficLayoutIdentity)?
            .TrafficLayoutFingerprint;

    /// <summary>
    /// 将内层约束（例如固定车道反向代价）透传给路径规划；租约本身不生成路线代价。
    /// </summary>
    public IReadOnlyDictionary<GridPosition, int>
        CreatePathCellPenalties(
            GridPosition start,
            GridPosition goal) =>
        _inner is ITrafficSchedulingRouteGuidance guidance
            ? guidance.CreatePathCellPenalties(start, goal)
            : new Dictionary<GridPosition, int>();

    public IReadOnlySet<(
        GridPosition From,
        GridPosition To)> CreateForbiddenTransitions() =>
        _inner is ITrafficSchedulingTransitionGuidance guidance
            ? guidance.CreateForbiddenTransitions()
            : new HashSet<(
                GridPosition From,
                GridPosition To)>();

    public int RequiredCellEstimateHorizon =>
        Options.UseDynamicEta
            ? Options.HorizonCells
            : 0;

    public bool RequiresDisjointActivePaths =>
        _inner is IFleetPlanContentOwnershipPolicy policy &&
        policy.RequiresDisjointActivePaths;

    public TimeWindowLeaseOptions Options { get; }

    public TimeWindowLeaseTable LeaseTable => _leaseTable;

    public int DeferredConflictCount => _deferredConflictCount;

    public int ReservationGateRejectionCount =>
        _reservationGateRejectionCount;

    public int ConflictPrefixTruncationCount =>
        _conflictPrefixTruncationCount;

    public int SelectivePriorityPreemptionCount =>
        _selectivePriorityPreemptionCount;

    public int LeaseAwareRouteSelectionCount =>
        _leaseAwareRouteSelectionCount;

    public int JointLeaseAwareRouteSelectionCount =>
        _jointLeaseAwareRouteSelectionCount;

    public int MaxJointLeaseRouteRobotsEvaluated =>
        _maxJointLeaseRouteRobotsEvaluated;

    public long JointLeaseRouteCombinationEvaluationCount =>
        _jointLeaseRouteCombinationEvaluationCount;

    public bool ConflictAwareReroutingEnabled =>
        Options.EnableConflictAwareRerouting;

    public bool LeaseAwareRouteCandidateGenerationEnabled =>
        Options.EnableJointLeaseAwareRouteSelection;

    public int RoutingHorizonCells =>
        _effectiveHorizonCells;

    public int CurrentEffectiveHorizonCells =>
        _effectiveHorizonCells;

    public long ContendedHorizonTickCount =>
        _contendedHorizonTickCount;

    public int CurrentContendedHorizonStreakTicks =>
        _contendedHorizonStreakTicks;

    public bool ContendedHorizonBudgetExhausted =>
        _contendedHorizonBudgetExhausted;

    public int CurrentContendedHorizonCooldownTicks =>
        _contendedHorizonCooldownRemaining;

    public long ContendedHorizonCooldownBlockedTickCount =>
        _contendedHorizonCooldownBlockedTickCount;

    public long ProgressDrivenHorizonShrinkCount =>
        _progressDrivenHorizonShrinkCount;

    public int CurrentStalledConflictRobotCount =>
        _effectiveProgressStalledConflictRobotCount;

    public int MaxProgressStalledConflictRobotsObserved =>
        _maxProgressStalledConflictRobotsObserved;

    public int CurrentLeaseSuspendedRobotCount =>
        _leaseSuspendedUntilByRobot.Count(pair =>
            pair.Value > _lastScheduleTick);

    public long LeaseSuspensionActivationCount =>
        _leaseSuspensionActivationCount;

    public long LeaseSuspensionReentryCount =>
        _leaseSuspensionReentryCount;

    public long LeaseSuspensionEarlyReentryCount =>
        _leaseSuspensionEarlyReentryCount;

    public long LeaseSuspensionAdmissionBypassCount =>
        _leaseSuspensionAdmissionBypassCount;

    public bool IsRecoveryCircuitBreakerActive =>
        _recoveryCircuitBreakerActive;

    public long RecoveryCircuitBreakerActivationCount =>
        _recoveryCircuitBreakerActivationCount;

    public long RecoveryCircuitBreakerTickCount =>
        _recoveryCircuitBreakerTickCount;

    public int MaxPressureLeaseDeferredRobotsObserved =>
        _maxPressureLeaseDeferredRobotsObserved;

    public int CurrentPressureLeaseDeferredRobotCount =>
        _currentPressureLeaseDeferredRobotCount;

    public int MaxConflictReroutesPerGoal =>
        Options.MaxConflictReroutesPerGoal;

    public bool TryGetActiveConflict(
        string robotId,
        out TimeWindowLeaseConflictObservation conflict)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        if (_leaseConflictByRobot.TryGetValue(
                robotId,
                out conflict!))
        {
            return true;
        }

        conflict = default!;
        return false;
    }

    public IReadOnlyList<TimeWindowLease> CaptureActiveLeases(
        string excludedRobotId,
        long tick)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(excludedRobotId);
        if (tick < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(tick));
        }

        return Array.AsReadOnly(
            _leaseTable.CaptureLeases()
                .Where(lease =>
                    !string.Equals(
                        lease.RobotId,
                        excludedRobotId,
                        StringComparison.Ordinal) &&
                    lease.EndTick > tick &&
                    lease.ValidUntilTick >= tick)
                .ToArray());
    }

    public TimeWindowLeaseGateRejection?
        LastReservationGateRejection =>
            _lastReservationGateRejection;

    public TimeWindowLeaseRuntimeSnapshot CaptureRuntimeSnapshot()
    {
        TimeWindowLeaseDiagnostics diagnostics =
            _leaseTable.CaptureDiagnostics();
        TimeWindowLease[] leases = _leaseTable.CaptureLeases().ToArray();
        RobotTimeWindowLeaseRuntimeSnapshot[] robots = leases
            .GroupBy(lease => lease.RobotId, StringComparer.Ordinal)
            .Select(group =>
            {
                string robotId = group.Key;
                long? deferredSince =
                    _deferralSinceByRobot.TryGetValue(
                        robotId,
                        out long since)
                        ? since
                        : null;
                return new RobotTimeWindowLeaseRuntimeSnapshot(
                    robotId,
                    group.Count(),
                    group.Min(lease => lease.StartTick),
                    group.Max(lease => lease.EndTick),
                    group.Min(lease => lease.ValidUntilTick),
                    group.Max(lease => lease.Version),
                    _deferredCountByRobot.GetValueOrDefault(robotId),
                    deferredSince,
                    deferredSince is { } start
                        ? (int)Math.Clamp(
                            _lastScheduleTick - start,
                            0,
                            int.MaxValue)
                        : 0)
                {
                    ActiveConflict =
                        _leaseConflictByRobot.GetValueOrDefault(
                            robotId),
                    LeaseSuspendedUntilTick =
                        _leaseSuspendedUntilByRobot.TryGetValue(
                            robotId,
                            out long suspendedUntil)
                            ? suspendedUntil
                            : null,
                };
            })
            .Concat(_deferredCountByRobot
                .Where(pair =>
                    pair.Value > 0 &&
                    !leases.Any(lease =>
                        string.Equals(
                            lease.RobotId,
                            pair.Key,
                            StringComparison.Ordinal)))
                .Select(pair =>
                {
                    long? deferredSince =
                        _deferralSinceByRobot.TryGetValue(
                            pair.Key,
                            out long since)
                            ? since
                            : null;
                    return new RobotTimeWindowLeaseRuntimeSnapshot(
                        pair.Key,
                        0,
                        null,
                        null,
                        null,
                        0,
                        pair.Value,
                        deferredSince,
                        deferredSince is { } start
                            ? (int)Math.Clamp(
                                _lastScheduleTick - start,
                                0,
                                int.MaxValue)
                            : 0)
                    {
                        ActiveConflict =
                            _leaseConflictByRobot.GetValueOrDefault(
                                pair.Key),
                        LeaseSuspendedUntilTick =
                            _leaseSuspendedUntilByRobot.TryGetValue(
                                pair.Key,
                                out long suspendedUntil)
                                ? suspendedUntil
                                : null,
                    };
                }))
            .Concat(_leaseSuspendedUntilByRobot
                .Where(pair =>
                    pair.Value > _lastScheduleTick &&
                    (_deferredCountByRobot.GetValueOrDefault(
                        pair.Key) == 0) &&
                    !leases.Any(lease =>
                        string.Equals(
                            lease.RobotId,
                            pair.Key,
                            StringComparison.Ordinal)))
                .Select(pair =>
                    new RobotTimeWindowLeaseRuntimeSnapshot(
                        pair.Key,
                        0,
                        null,
                        null,
                        null,
                        0,
                        0,
                        null,
                        0)
                    {
                        LeaseSuspendedUntilTick = pair.Value,
                    }))
            .OrderBy(robot => robot.RobotId, StringComparer.Ordinal)
            .ToArray();
        return new TimeWindowLeaseRuntimeSnapshot(
            Enabled: true,
            diagnostics.ActiveLeaseCount,
            diagnostics.IssuedCount,
            diagnostics.RenewedCount,
            diagnostics.RevokedCount,
            diagnostics.ExpiredCount,
            diagnostics.ConsumedCount,
            diagnostics.ConflictRejectionCount,
            _deferredConflictCount,
            leases.Length == 0
                ? null
                : leases.Min(lease => lease.StartTick),
            leases.Length == 0
                ? null
                : leases.Max(lease => lease.EndTick),
            leases.Length == 0
                ? null
                : leases.Min(lease => lease.ValidUntilTick),
            leases.Length == 0
                ? 0
                : leases.Max(lease => lease.Version),
            robots.Length == 0
                ? 0
                : robots.Max(robot => robot.CurrentDeferralTicks),
            Array.AsReadOnly(robots))
        {
            ReservationGateRejectionCount =
                _reservationGateRejectionCount,
            LastReservationGateRejection =
                _lastReservationGateRejection,
            ConflictPrefixTruncationCount =
                _conflictPrefixTruncationCount,
            SelectivePriorityPreemptionCount =
                _selectivePriorityPreemptionCount,
            LeaseAwareRouteSelectionCount =
                _leaseAwareRouteSelectionCount,
            JointLeaseAwareRouteSelectionCount =
                _jointLeaseAwareRouteSelectionCount,
            MaxJointLeaseRouteRobotsEvaluated =
                _maxJointLeaseRouteRobotsEvaluated,
            JointLeaseRouteCombinationEvaluationCount =
                _jointLeaseRouteCombinationEvaluationCount,
            CurrentEffectiveHorizonCells =
                _effectiveHorizonCells,
            ContendedHorizonTickCount =
                _contendedHorizonTickCount,
            CurrentContendedHorizonStreakTicks =
                _contendedHorizonStreakTicks,
            ContendedHorizonBudgetExhausted =
                _contendedHorizonBudgetExhausted,
            CurrentContendedHorizonCooldownTicks =
                _contendedHorizonCooldownRemaining,
            ContendedHorizonCooldownBlockedTickCount =
                _contendedHorizonCooldownBlockedTickCount,
            ProgressDrivenHorizonShrinkCount =
                _progressDrivenHorizonShrinkCount,
            CurrentStalledConflictRobotCount =
                _effectiveProgressStalledConflictRobotCount,
            MaxProgressStalledConflictRobotsObserved =
                _maxProgressStalledConflictRobotsObserved,
            CurrentLeaseSuspendedRobotCount =
                CurrentLeaseSuspendedRobotCount,
            LeaseSuspensionActivationCount =
                _leaseSuspensionActivationCount,
            LeaseSuspensionReentryCount =
                _leaseSuspensionReentryCount,
            LeaseSuspensionEarlyReentryCount =
                _leaseSuspensionEarlyReentryCount,
            LeaseSuspensionAdmissionBypassCount =
                _leaseSuspensionAdmissionBypassCount,
            MaxPressureLeaseDeferredRobotsObserved =
                _maxPressureLeaseDeferredRobotsObserved,
            CurrentPressureLeaseDeferredRobotCount =
                _currentPressureLeaseDeferredRobotCount,
        };
    }

    public bool TryValidateReservation(
        string robotId,
        GridPosition currentCell,
        IReadOnlyList<GridPosition> reservedSegment,
        long pathRevision,
        long tick,
        out IReadOnlyList<string> leaseTokens)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        ArgumentNullException.ThrowIfNull(reservedSegment);
        if (currentCell.Row < 0 || currentCell.Column < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(currentCell));
        }
        if (reservedSegment.Count == 0 ||
            reservedSegment[0] != currentCell)
        {
            throw new ArgumentException(
                "自动预约段必须非空且以机器人当前格开始。",
                nameof(reservedSegment));
        }
        if (pathRevision < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(pathRevision));
        }
        if (tick < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(tick));
        }
        if (_recoveryCircuitBreakerActive)
        {
            leaseTokens = Array.Empty<string>();
            return true;
        }
        if (IsLeaseSuspended(robotId, tick))
        {
            _leaseSuspensionAdmissionBypassCount = SaturatingAdd(
                _leaseSuspensionAdmissionBypassCount,
                1);
            leaseTokens = Array.Empty<string>();
            return true;
        }

        var matchedTokens = new List<string>(
            Math.Max(0, reservedSegment.Count - 1));
        var checkedCells = new HashSet<GridPosition>();
        for (int index = 1; index < reservedSegment.Count; index++)
        {
            GridPosition cell = reservedSegment[index];
            if (cell.Row < 0 || cell.Column < 0)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(reservedSegment));
            }
            if (!checkedCells.Add(cell))
            {
                continue;
            }

            TimeWindowLease[] leases =
                _leaseTable.CaptureAdmissibleLeases(
                    robotId,
                    cell,
                    pathRevision,
                    tick);
            if (leases.Length == 0)
            {
                _reservationGateRejectionCount =
                    SaturatingIncrement(_reservationGateRejectionCount);
                _lastReservationGateRejection =
                    new TimeWindowLeaseGateRejection(
                        robotId,
                        tick,
                        cell,
                        pathRevision);
                leaseTokens = Array.Empty<string>();
                return false;
            }

            matchedTokens.Add(leases[0].Token);
        }

        leaseTokens = matchedTokens.Count == 0
            ? Array.Empty<string>()
            : Array.AsReadOnly(matchedTokens.ToArray());
        return true;
    }

    private bool IsLeaseSuspended(string robotId, long tick) =>
        _leaseSuspendedUntilByRobot.TryGetValue(
            robotId,
            out long suspendedUntilTick) &&
        suspendedUntilTick > tick;

    private void ExpireLeaseSuspensions(long tick)
    {
        foreach ((string robotId, long suspendedUntilTick) in
                 _leaseSuspendedUntilByRobot.ToArray())
        {
            if (suspendedUntilTick > tick)
            {
                continue;
            }

            _leaseSuspendedUntilByRobot.Remove(robotId);
            _leaseSuspensionProgressBaselineByRobot.Remove(robotId);
            _leaseSuspensionProgressObservedAtByRobot.Remove(robotId);
            _leaseSuspensionReentryCount = SaturatingAdd(
                _leaseSuspensionReentryCount,
                1);
        }
    }

    private void UpdatePressureDrivenLeaseSuspensions(long tick)
    {
        if (!Options.EnablePressureDrivenLeaseSuspension)
        {
            return;
        }

        string[] candidates = _progressStalledRobots
            .Where(robotId =>
                _leaseConflictByRobot.ContainsKey(robotId) &&
                _deferralSinceByRobot.TryGetValue(
                    robotId,
                    out long deferredSinceTick) &&
                tick - deferredSinceTick >=
                    Options.MinPressureLeaseDeferredTicks &&
                !IsLeaseSuspended(robotId, tick))
            .OrderBy(robotId => robotId, StringComparer.Ordinal)
            .ToArray();
        _maxPressureLeaseDeferredRobotsObserved = Math.Max(
            _maxPressureLeaseDeferredRobotsObserved,
            candidates.Length);
        _currentPressureLeaseDeferredRobotCount = candidates.Length;
        if (candidates.Length <
            Options.MinPressureLeaseDeferredRobots)
        {
            return;
        }

        long suspendedUntilTick = SaturatingAdd(
            tick,
            Options.PressureLeaseSuspensionTicks);
        foreach (string robotId in candidates)
        {
            _leaseSuspendedUntilByRobot[robotId] =
                suspendedUntilTick;
            (
                GridPosition Cell,
                int RemainingCells,
                long PathRevision) progress =
                _horizonProgress[robotId];
            _leaseSuspensionProgressBaselineByRobot[robotId] =
                (progress.Cell, progress.RemainingCells);
            _leaseSuspensionProgressObservedAtByRobot[robotId] =
                tick;
            _leaseSuspensionActivationCount = SaturatingAdd(
                _leaseSuspensionActivationCount,
                1);
            _leaseTable.RevokeRobot(robotId);
            _leaseConflictByRobot.Remove(robotId);
            _deferralSinceByRobot.Remove(robotId);
        }
    }

    private void UpdateLeaseSuspensionProgress(long tick)
    {
        if (Options.PressureLeaseSuspensionProbeTicks <= 0 ||
            _leaseSuspendedUntilByRobot.Count == 0)
        {
            return;
        }

        foreach (string robotId in
                 _leaseSuspendedUntilByRobot.Keys.ToArray())
        {
            if (!_horizonProgress.TryGetValue(
                    robotId,
                    out (
                        GridPosition Cell,
                        int RemainingCells,
                        long PathRevision) current))
            {
                RestoreLeaseSuspensionEarly(robotId);
                continue;
            }

            if (!_leaseSuspensionProgressBaselineByRobot.TryGetValue(
                    robotId,
                    out (
                        GridPosition Cell,
                        int RemainingCells) baseline) ||
                !_leaseSuspensionProgressObservedAtByRobot.TryGetValue(
                    robotId,
                    out long observedAt))
            {
                _leaseSuspensionProgressBaselineByRobot[robotId] =
                    (current.Cell, current.RemainingCells);
                _leaseSuspensionProgressObservedAtByRobot[robotId] =
                    tick;
                continue;
            }

            bool progressed =
                current.Cell != baseline.Cell ||
                current.RemainingCells < baseline.RemainingCells;
            if (progressed)
            {
                _leaseSuspensionProgressBaselineByRobot[robotId] =
                    (current.Cell, current.RemainingCells);
                _leaseSuspensionProgressObservedAtByRobot[robotId] =
                    tick;
                continue;
            }

            if (tick - observedAt <
                Options.PressureLeaseSuspensionProbeTicks)
            {
                continue;
            }

            RestoreLeaseSuspensionEarly(robotId);
        }
    }

    private void RestoreLeaseSuspensionEarly(string robotId)
    {
        _leaseSuspendedUntilByRobot.Remove(robotId);
        _leaseSuspensionProgressBaselineByRobot.Remove(robotId);
        _leaseSuspensionProgressObservedAtByRobot.Remove(robotId);
        _leaseSuspensionReentryCount = SaturatingAdd(
            _leaseSuspensionReentryCount,
            1);
        _leaseSuspensionEarlyReentryCount = SaturatingAdd(
            _leaseSuspensionEarlyReentryCount,
            1);
    }

    private void UpdateProgressDrivenHorizonState(
        TrafficSchedulingRequest request,
        IReadOnlySet<string> presentRobotIds,
        bool applyHorizonShrink)
    {
        foreach (string robotId in _horizonProgress.Keys
                     .Where(robotId =>
                         !presentRobotIds.Contains(robotId))
                     .ToArray())
        {
            _horizonProgress.Remove(robotId);
        }

        _progressStalledRobots.Clear();
        foreach (TrafficSchedulingRobotContext robot in request.Robots
                     .Where(robot =>
                         robot.IsTrafficDecisionCandidate))
        {
            (GridPosition Cell, int RemainingCells, long PathRevision)
                current = (
                    robot.CurrentCell,
                    robot.RemainingPathCellCount,
                    Math.Max(0, robot.PathRevision));
            if (_horizonProgress.TryGetValue(
                    robot.RobotId,
                    out (GridPosition Cell, int RemainingCells,
                        long PathRevision) previous) &&
                current.Cell == previous.Cell &&
                current.RemainingCells >= previous.RemainingCells &&
                current.PathRevision == previous.PathRevision &&
                robot.SchedulingWaitSinceTick >= 0)
            {
                _progressStalledRobots.Add(robot.RobotId);
            }
            _horizonProgress[robot.RobotId] = current;
        }

        int stalledConflicts = _progressStalledRobots.Count(robotId =>
            _leaseConflictByRobot.ContainsKey(robotId));
        _maxProgressStalledConflictRobotsObserved = Math.Max(
            _maxProgressStalledConflictRobotsObserved,
            stalledConflicts);
        if (!applyHorizonShrink)
        {
            _progressDrivenHorizonActive = false;
            _effectiveProgressStalledConflictRobotCount = 0;
            _effectiveHorizonCells = Options.HorizonCells;
            return;
        }

        _progressDrivenHorizonActive =
            stalledConflicts >=
                Options.MinProgressStalledConflictRobots;
        _effectiveProgressStalledConflictRobotCount =
            _progressDrivenHorizonActive ? stalledConflicts : 0;
        if (_progressDrivenHorizonActive)
        {
            _progressDrivenHorizonShrinkCount = SaturatingAdd(
                _progressDrivenHorizonShrinkCount,
                stalledConflicts);
        }
        _effectiveHorizonCells = _progressDrivenHorizonActive
            ? Math.Min(
                Options.HorizonCells,
                Options.ContendedHorizonCells)
            : Options.HorizonCells;
    }

    private int EffectiveHorizonCellsFor(
        TrafficSchedulingRobotContext robot) =>
        Options.EnableProgressDrivenHorizon
            ? _progressDrivenHorizonActive &&
              _progressStalledRobots.Contains(robot.RobotId) &&
              _leaseConflictByRobot.ContainsKey(robot.RobotId)
                ? Math.Min(
                    Options.HorizonCells,
                    Options.ContendedHorizonCells)
                : Options.HorizonCells
            : _effectiveHorizonCells;

    public TrafficSchedulingPlan Schedule(TrafficSchedulingRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        _lastScheduleTick = request.Tick;
        UpdateRecoveryCircuitBreaker(request);
        HashSet<string> presentRobotIds = request.Robots
            .Select(robot => robot.RobotId)
            .ToHashSet(StringComparer.Ordinal);
        foreach (string robotId in _leaseSuspendedUntilByRobot.Keys
                     .Where(robotId =>
                         !presentRobotIds.Contains(robotId))
                     .ToArray())
        {
            _leaseSuspendedUntilByRobot.Remove(robotId);
            _leaseSuspensionProgressBaselineByRobot.Remove(robotId);
            _leaseSuspensionProgressObservedAtByRobot.Remove(robotId);
        }
        ExpireLeaseSuspensions(request.Tick);
        foreach (string robotId in _deferralSinceByRobot.Keys
                     .Where(robotId =>
                         !presentRobotIds.Contains(robotId))
                     .ToArray())
        {
            _deferralSinceByRobot.Remove(robotId);
        }
        foreach (string robotId in _leaseConflictByRobot.Keys
                     .Where(robotId =>
                         !presentRobotIds.Contains(robotId))
                     .ToArray())
        {
            _leaseConflictByRobot.Remove(robotId);
        }
        if (Options.EnableProgressDrivenHorizon ||
            Options.EnablePressureDrivenLeaseSuspension)
        {
            UpdateProgressDrivenHorizonState(
                request,
                presentRobotIds,
                Options.EnableProgressDrivenHorizon);
            if (Options.EnableProgressDrivenHorizon)
            {
                _contendedHorizonStreakTicks = 0;
                _contendedHorizonBudgetExhausted = false;
                _contendedHorizonCooldownRemaining = 0;
            }
        }
        else
        {
            _progressStalledRobots.Clear();
            _horizonProgress.Clear();
            _effectiveProgressStalledConflictRobotCount = 0;
            _progressDrivenHorizonActive = false;
        }
        if (!Options.EnableProgressDrivenHorizon)
        {
            bool hasActiveConflict =
                Options.EnableContentionAdaptiveHorizon &&
                _leaseConflictByRobot.Count > 0;
            bool cooling =
                _contendedHorizonCooldownRemaining > 0;
            if (!hasActiveConflict)
            {
                if (_contendedHorizonStreakTicks > 0)
                {
                    _contendedHorizonCooldownRemaining =
                        Options.ContendedHorizonCooldownTicks;
                }
                _contendedHorizonStreakTicks = 0;
                _contendedHorizonBudgetExhausted = false;
                _effectiveHorizonCells = Options.HorizonCells;
            }
            else if (_contendedHorizonBudgetExhausted || cooling)
            {
                _effectiveHorizonCells = Options.HorizonCells;
                if (cooling)
                {
                    _contendedHorizonCooldownBlockedTickCount =
                        SaturatingAdd(
                            _contendedHorizonCooldownBlockedTickCount,
                            1);
                }
            }
            else
            {
                _effectiveHorizonCells = Math.Min(
                    Options.HorizonCells,
                    Options.ContendedHorizonCells);
                _contendedHorizonTickCount = SaturatingAdd(
                    _contendedHorizonTickCount,
                    1);
                if (_contendedHorizonStreakTicks < int.MaxValue)
                {
                    _contendedHorizonStreakTicks++;
                }
                if (Options.MaxContendedHorizonTicks > 0 &&
                    _contendedHorizonStreakTicks >=
                        Options.MaxContendedHorizonTicks)
                {
                    _contendedHorizonBudgetExhausted = true;
                }
            }
            if (cooling && _contendedHorizonCooldownRemaining > 0)
            {
                _contendedHorizonCooldownRemaining--;
            }
        }
        UpdateLeaseSuspensionProgress(request.Tick);
        UpdatePressureDrivenLeaseSuspensions(request.Tick);
        TrafficSchedulingPlan innerPlan =
            _inner.Schedule(request);
        innerPlan.ValidateFor(request);
        _leaseTable.Expire(request.Tick);
        if (_recoveryCircuitBreakerActive)
        {
            _deferredCountByRobot.Clear();
            _deferralSinceByRobot.Clear();
            _leaseConflictByRobot.Clear();
            _progressStalledRobots.Clear();
            _horizonProgress.Clear();
            return innerPlan;
        }
        Dictionary<string, int> priority = BuildPriority(request);
        var decisions = innerPlan.Decisions.ToDictionary(
            decision => decision.RobotId,
            StringComparer.Ordinal);
        foreach (TrafficSchedulingRobotContext robot in request.Robots
                     .Where(robot =>
                         robot.IsTrafficDecisionCandidate)
                     .OrderBy(robot => priority[robot.RobotId])
                     .ThenBy(robot => robot.RobotId, StringComparer.Ordinal))
        {
            TrafficSchedulingDecision innerDecision =
                decisions[robot.RobotId];
            if (!Options.EnableJointLeaseAwareRouteSelection)
            {
                innerDecision = SelectInitialLeaseAwareRoute(
                    robot,
                    innerDecision,
                    request.Tick);
            }
            decisions[robot.RobotId] = AdmitRobotLeases(
                robot,
                request.Tick,
                priority,
                innerDecision);
        }

        return new TrafficSchedulingPlan(
            request.Robots
                .OrderBy(robot => robot.RobotId, StringComparer.Ordinal)
                .Select(robot => decisions[robot.RobotId])
                .ToArray());
    }

    private void UpdateRecoveryCircuitBreaker(
        TrafficSchedulingRequest request)
    {
        bool triggered =
            Options.EnableRecoveryCircuitBreaker &&
            request.Robots.Any(robot =>
                robot.RecoveryAttempts >=
                Options.RecoveryCircuitBreakerAttemptThreshold);
        if (triggered)
        {
            _recoveryCircuitBreakerHoldUntilTick = Math.Max(
                _recoveryCircuitBreakerHoldUntilTick,
                SaturatingAdd(
                    request.Tick,
                    Options.RecoveryCircuitBreakerHoldTicks));
        }
        bool active =
            Options.EnableRecoveryCircuitBreaker &&
            (triggered ||
             request.Tick < _recoveryCircuitBreakerHoldUntilTick);
        if (active)
        {
            _recoveryCircuitBreakerTickCount =
                SaturatingAdd(
                    _recoveryCircuitBreakerTickCount,
                    1);
            if (!_recoveryCircuitBreakerActive)
            {
                _recoveryCircuitBreakerActivationCount =
                    SaturatingAdd(
                        _recoveryCircuitBreakerActivationCount,
                        1);
                foreach (TrafficSchedulingRobotContext robot in
                         request.Robots)
                {
                    _leaseTable.RevokeRobot(robot.RobotId);
                }
            }
        }
        _recoveryCircuitBreakerActive = active;
    }

    private TrafficSchedulingDecision SelectInitialLeaseAwareRoute(
        TrafficSchedulingRobotContext robot,
        TrafficSchedulingDecision innerDecision,
        long tick)
    {
        if (IsLeaseSuspended(robot.RobotId, tick) ||
            !Options.EnableInitialLeaseAwareRouteSelection ||
            innerDecision.Action !=
                TrafficSchedulingAction.Proceed ||
            robot.HasActivePath ||
            innerDecision.SelectedRouteIndex < 0 ||
            innerDecision.SelectedRouteIndex >=
                robot.RouteCandidates.Count)
        {
            return innerDecision;
        }

        TrafficRouteCandidate baseline =
            robot.RouteCandidates[innerDecision.SelectedRouteIndex];
        HashSet<GridPosition> leasedCells = _leaseTable
            .CaptureLeases()
            .Where(lease =>
                !string.Equals(
                    lease.RobotId,
                    robot.RobotId,
                    StringComparison.Ordinal) &&
                lease.EndTick > tick &&
                lease.ValidUntilTick >= tick)
            .Select(lease => lease.Cell)
            .ToHashSet();
        int baselineConflicts = CountLeaseConflicts(
            baseline.Cells,
            leasedCells);
        if (baselineConflicts == 0)
        {
            return innerDecision;
        }

        int bestIndex = innerDecision.SelectedRouteIndex;
        int bestConflicts = baselineConflicts;
        int bestCells = baseline.Cells.Count;
        double baselineSeconds =
            baseline.EstimatedTravelSeconds ??
            double.PositiveInfinity;
        double bestSeconds = baselineSeconds;
        int bestTurns = baseline.TurnCount;
        for (int index = 0;
             index < robot.RouteCandidates.Count;
             index++)
        {
            if (index == innerDecision.SelectedRouteIndex)
            {
                continue;
            }
            TrafficRouteCandidate candidate =
                robot.RouteCandidates[index];
            if (candidate.Cells.Count > baseline.Cells.Count)
            {
                continue;
            }
            double seconds =
                candidate.EstimatedTravelSeconds ??
                double.PositiveInfinity;
            if (seconds > baselineSeconds)
            {
                continue;
            }

            int conflicts = CountLeaseConflicts(
                candidate.Cells,
                leasedCells);
            bool better =
                conflicts < bestConflicts ||
                conflicts == bestConflicts &&
                (candidate.Cells.Count < bestCells ||
                 candidate.Cells.Count == bestCells &&
                 (seconds < bestSeconds ||
                  seconds == bestSeconds &&
                  (candidate.TurnCount < bestTurns ||
                   candidate.TurnCount == bestTurns &&
                   index < bestIndex)));
            if (!better)
            {
                continue;
            }

            bestIndex = index;
            bestConflicts = conflicts;
            bestCells = candidate.Cells.Count;
            bestSeconds = seconds;
            bestTurns = candidate.TurnCount;
        }

        if (bestIndex == innerDecision.SelectedRouteIndex ||
            bestConflicts >= baselineConflicts)
        {
            return innerDecision;
        }

        _leaseAwareRouteSelectionCount =
            SaturatingIncrement(_leaseAwareRouteSelectionCount);
        return innerDecision with
        {
            SelectedRouteIndex = bestIndex,
            Reason = "time-window-lease-route-selected",
        };
    }

    private int CountLeaseConflicts(
        IReadOnlyList<GridPosition> path,
        IReadOnlySet<GridPosition> leasedCells) =>
        path.Skip(1)
            .Take(_effectiveHorizonCells)
            .Distinct()
            .Count(leasedCells.Contains);

    public IReadOnlyDictionary<string, int> SelectRouteOverrides(
        TrafficSchedulingRequest request,
        TrafficSchedulingPlan selectedPlan,
        IReadOnlyDictionary<string, IReadOnlyList<TrafficRouteCandidate>>
            overlayCandidates)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(selectedPlan);
        ArgumentNullException.ThrowIfNull(overlayCandidates);
        if (!Options.EnableJointLeaseAwareRouteSelection ||
            Options.MaxJointLeaseRouteRobots == 0)
        {
            return new Dictionary<string, int>(
                StringComparer.Ordinal);
        }

        selectedPlan.ValidateFor(request);
        var combinedCandidates =
            new Dictionary<string, IReadOnlyList<TrafficRouteCandidate>>(
                StringComparer.Ordinal);
        foreach (TrafficSchedulingRobotContext robot in request.Robots)
        {
            IReadOnlyList<TrafficRouteCandidate> overlays =
                overlayCandidates.TryGetValue(
                    robot.RobotId,
                    out IReadOnlyList<TrafficRouteCandidate>? found)
                    ? found
                    : Array.Empty<TrafficRouteCandidate>();
            combinedCandidates[robot.RobotId] =
                Array.AsReadOnly(
                    robot.RouteCandidates
                        .Concat(overlays)
                        .ToArray());
        }

        var decisions = selectedPlan.Decisions.ToDictionary(
            decision => decision.RobotId,
            StringComparer.Ordinal);
        SelectJointLeaseAwareRoutes(
            request,
            decisions,
            request.Tick,
            BuildPriority(request),
            combinedCandidates);
        return decisions
            .Where(pair =>
                pair.Value.SelectedRouteIndex !=
                selectedPlan.Decisions.Single(decision =>
                    string.Equals(
                        decision.RobotId,
                        pair.Key,
                        StringComparison.Ordinal))
                    .SelectedRouteIndex)
            .ToDictionary(
                pair => pair.Key,
                pair => pair.Value.SelectedRouteIndex,
                StringComparer.Ordinal);
    }

    private void SelectJointLeaseAwareRoutes(
        TrafficSchedulingRequest request,
        Dictionary<string, TrafficSchedulingDecision> decisions,
        long tick,
        IReadOnlyDictionary<string, int> priority,
        IReadOnlyDictionary<string, IReadOnlyList<TrafficRouteCandidate>>
            candidatesById)
    {
        if (!Options.EnableJointLeaseAwareRouteSelection ||
            Options.MaxJointLeaseRouteRobots == 0)
        {
            return;
        }

        var routeRobots = new List<(
            TrafficSchedulingRobotContext Robot,
            int SelectedIndex)>();
        var variableRobots = new List<(
            TrafficSchedulingRobotContext Robot,
            int SelectedIndex,
            int AlternativeIndex)>();
        foreach (TrafficSchedulingRobotContext robot in request.Robots
                     .Where(robot =>
                         !robot.HasActivePath &&
                         !IsLeaseSuspended(robot.RobotId, tick))
                     .OrderBy(robot => priority[robot.RobotId])
                     .ThenBy(robot => robot.RobotId, StringComparer.Ordinal))
        {
            IReadOnlyList<TrafficRouteCandidate> candidates =
                candidatesById[robot.RobotId];
            if (candidates.Count <= 1)
            {
                continue;
            }
            TrafficSchedulingDecision decision =
                decisions[robot.RobotId];
            if (decision.Action !=
                    TrafficSchedulingAction.Proceed ||
                decision.SelectedRouteIndex < 0 ||
                decision.SelectedRouteIndex >=
                    candidates.Count)
            {
                continue;
            }

            routeRobots.Add((
                robot,
                decision.SelectedRouteIndex));
            int alternativeIndex = -1;
            for (int index = 0;
                 index < candidates.Count;
                 index++)
            {
                if (index != decision.SelectedRouteIndex &&
                    string.Equals(
                        candidates[index].CandidateId,
                        "lease-avoiding",
                        StringComparison.Ordinal))
                {
                    alternativeIndex = index;
                    break;
                }
            }
            if (alternativeIndex < 0)
            {
                alternativeIndex = Enumerable
                    .Range(0, candidates.Count)
                    .FirstOrDefault(index =>
                        index != decision.SelectedRouteIndex,
                        defaultValue: -1);
            }
            if (alternativeIndex >= 0 &&
                variableRobots.Count <
                    Math.Min(
                        Options.MaxJointLeaseRouteRobots,
                        16))
            {
                variableRobots.Add((
                    robot,
                    decision.SelectedRouteIndex,
                    alternativeIndex));
            }
        }
        if (variableRobots.Count == 0 || routeRobots.Count == 0)
        {
            return;
        }
        _maxJointLeaseRouteRobotsEvaluated = Math.Max(
            _maxJointLeaseRouteRobotsEvaluated,
            variableRobots.Count);
        if (variableRobots.Count < 2)
        {
            return;
        }

        TimeWindowLease[] activeLeases = _leaseTable
            .CaptureLeases()
            .Where(lease =>
                lease.EndTick > tick &&
                lease.ValidUntilTick >= tick)
            .ToArray();
        var variablePositions = variableRobots
            .Select((entry, index) => (entry.Robot.RobotId, index))
            .ToDictionary(
                pair => pair.RobotId,
                pair => pair.index,
                StringComparer.Ordinal);
        var choices = new int[variableRobots.Count];
        for (int index = 0;
             index < variableRobots.Count;
             index++)
        {
            choices[index] =
                variableRobots[index].SelectedIndex;
        }
        JointRouteMetrics baseline = EvaluateJointRouteSelection(
            routeRobots,
            variablePositions,
            choices,
            activeLeases,
            tick,
            candidatesById);
        if (baseline.LeaseConflicts == 0)
        {
            return;
        }

        JointRouteMetrics best = baseline;
        int[]? bestChoices = null;
        int combinationCount = 1 << variableRobots.Count;
        _jointLeaseRouteCombinationEvaluationCount =
            SaturatingAdd(
                _jointLeaseRouteCombinationEvaluationCount,
                combinationCount);
        for (int mask = 1; mask < combinationCount; mask++)
        {
            int changedRobots = 0;
            for (int index = 0;
                 index < variableRobots.Count;
                 index++)
            {
                choices[index] = (mask & (1 << index)) == 0
                    ? variableRobots[index].SelectedIndex
                    : variableRobots[index].AlternativeIndex;
                if (choices[index] !=
                    variableRobots[index].SelectedIndex)
                {
                    changedRobots++;
                }
            }

            JointRouteMetrics candidate = EvaluateJointRouteSelection(
                routeRobots,
                variablePositions,
                choices,
                activeLeases,
                tick,
                candidatesById);
            bool acceptable =
                changedRobots >= 2 &&
                candidate.LeaseConflicts <
                    baseline.LeaseConflicts &&
                candidate.PairConflicts <=
                    baseline.PairConflicts &&
                candidate.Cells <= baseline.Cells &&
                candidate.Seconds <= baseline.Seconds + 1e-9 &&
                IsBetterJointRouteMetrics(candidate, best);
            if (!acceptable)
            {
                continue;
            }

            best = candidate;
            bestChoices = choices.ToArray();
        }
        if (bestChoices is null)
        {
            return;
        }

        for (int index = 0;
             index < variableRobots.Count;
             index++)
        {
            TrafficSchedulingRobotContext robot =
                variableRobots[index].Robot;
            int selectedIndex = bestChoices[index];
            if (selectedIndex ==
                decisions[robot.RobotId].SelectedRouteIndex)
            {
                continue;
            }

            decisions[robot.RobotId] =
                decisions[robot.RobotId] with
                {
                    SelectedRouteIndex = selectedIndex,
                    Reason = "time-window-joint-lease-route-selected",
                };
            _jointLeaseAwareRouteSelectionCount =
                SaturatingIncrement(
                    _jointLeaseAwareRouteSelectionCount);
        }
    }

    private JointRouteMetrics EvaluateJointRouteSelection(
        IReadOnlyList<(
            TrafficSchedulingRobotContext Robot,
            int SelectedIndex)> routeRobots,
        IReadOnlyDictionary<string, int> variablePositions,
        IReadOnlyList<int> choices,
        IReadOnlyList<TimeWindowLease> activeLeases,
        long tick,
        IReadOnlyDictionary<string, IReadOnlyList<TrafficRouteCandidate>>
            candidatesById)
    {
        int leaseConflicts = 0;
        int cells = 0;
        double seconds = 0.0;
        int turns = 0;
        var selectedPaths =
            new List<IReadOnlyList<GridPosition>>(routeRobots.Count);
        foreach ((TrafficSchedulingRobotContext robot,
                 int selectedIndex) in routeRobots)
        {
            int index = variablePositions.TryGetValue(
                    robot.RobotId,
                    out int variablePosition)
                ? choices[variablePosition]
                : selectedIndex;
            TrafficRouteCandidate candidate =
                candidatesById[robot.RobotId][index];
            HashSet<GridPosition> leasedCells = activeLeases
                .Where(lease =>
                    !string.Equals(
                        lease.RobotId,
                        robot.RobotId,
                        StringComparison.Ordinal))
                .Select(lease => lease.Cell)
                .ToHashSet();
            leaseConflicts += CountLeaseConflicts(
                candidate.Cells,
                leasedCells);
            cells += candidate.Cells.Count;
            seconds += candidate.EstimatedTravelSeconds ??
                double.PositiveInfinity;
            turns += candidate.TurnCount;
            selectedPaths.Add(candidate.Cells);
        }

        int pairConflicts = 0;
        for (int left = 0; left < selectedPaths.Count; left++)
        {
            HashSet<GridPosition> leftCells = selectedPaths[left]
                .Skip(1)
                .Take(_effectiveHorizonCells)
                .ToHashSet();
            for (int right = left + 1;
                 right < selectedPaths.Count;
                 right++)
            {
                pairConflicts += selectedPaths[right]
                    .Skip(1)
                    .Take(_effectiveHorizonCells)
                    .Distinct()
                    .Count(leftCells.Contains);
            }
        }

        return new JointRouteMetrics(
            leaseConflicts,
            pairConflicts,
            cells,
            seconds,
            turns);
    }

    private static bool IsBetterJointRouteMetrics(
        JointRouteMetrics candidate,
        JointRouteMetrics current) =>
        candidate.LeaseConflicts < current.LeaseConflicts ||
        candidate.LeaseConflicts == current.LeaseConflicts &&
        (candidate.PairConflicts < current.PairConflicts ||
         candidate.PairConflicts == current.PairConflicts &&
         (candidate.Cells < current.Cells ||
          candidate.Cells == current.Cells &&
          (candidate.Seconds < current.Seconds ||
           candidate.Seconds == current.Seconds &&
           candidate.Turns < current.Turns)));

    private readonly record struct JointRouteMetrics(
        int LeaseConflicts,
        int PairConflicts,
        int Cells,
        double Seconds,
        int Turns);

    public TrafficSchedulingDecision AdmitInstalledPath(
        TrafficSchedulingRobotContext robot,
        long tick,
        IReadOnlyDictionary<string, int> priorityRanks)
    {
        ArgumentNullException.ThrowIfNull(robot);
        ArgumentNullException.ThrowIfNull(priorityRanks);
        if (!robot.IsTrafficDecisionCandidate)
        {
            throw new ArgumentException(
                "只有自动交通候选机器人可以在路径安装后申请租约。",
                nameof(robot));
        }
        if (tick != _lastScheduleTick)
        {
            throw new ArgumentOutOfRangeException(
                nameof(tick),
                "路径安装后的租约补齐必须与最近一次交通调度处于同一拍。");
        }

        _lastScheduleTick = tick;
        _leaseTable.Expire(tick);
        return AdmitRobotLeases(
            robot,
            tick,
            priorityRanks,
            new TrafficSchedulingDecision(
                robot.RobotId,
                TrafficSchedulingAction.Proceed,
                "installed-path-lease-request",
                SelectedRouteIndex: -1));
    }

    private TrafficSchedulingDecision AdmitRobotLeases(
        TrafficSchedulingRobotContext robot,
        long tick,
        IReadOnlyDictionary<string, int> priority,
        TrafficSchedulingDecision innerDecision)
    {
        if (_recoveryCircuitBreakerActive)
        {
            _leaseTable.RevokeRobot(robot.RobotId);
            _deferralSinceByRobot.Remove(robot.RobotId);
            _leaseConflictByRobot.Remove(robot.RobotId);
            return innerDecision;
        }
        if (IsLeaseSuspended(robot.RobotId, tick))
        {
            _leaseTable.RevokeRobot(robot.RobotId);
            _deferralSinceByRobot.Remove(robot.RobotId);
            _leaseConflictByRobot.Remove(robot.RobotId);
            return innerDecision;
        }

        _leaseTable.TryConsume(
            robot.RobotId,
            robot.CurrentCell,
            tick);
        IReadOnlyList<TimeWindowLeaseWindow> windows =
            BuildWindows(robot, tick);
        var desiredCells = windows
            .Select(window => window.Cell)
            .ToHashSet();
        _leaseTable.RevokeRobotExceptPath(
            robot.RobotId,
            Math.Max(0, robot.PathRevision),
            desiredCells,
            tick);
        TimeWindowLeaseResult leaseResult =
            _leaseTable.ReplaceRobotLeases(
                robot.RobotId,
                Math.Max(0, robot.PathRevision),
                windows,
                tick,
                SaturatingAdd(tick, Options.ValidityTicks));
        if (!leaseResult.Granted &&
            leaseResult.BlockingRobotId is { } blocker &&
            priority.TryGetValue(blocker, out int blockerPriority) &&
            priority.TryGetValue(robot.RobotId, out int robotPriority) &&
            blockerPriority > robotPriority)
        {
            bool preempted = true;
            bool adaptive =
                Options.EnableAdaptiveLeaseConflictResolution;
            bool useSelectivePreemption =
                Options.EnableSelectivePriorityPreemption ||
                adaptive && robot.SchedulingWaitSinceTick < 0;
            if (useSelectivePreemption)
            {
                TimeWindowLeaseResult preemption =
                    _leaseTable.RevokeConflictingLeases(
                        robot.RobotId,
                        windows,
                        tick,
                        candidateRobotId =>
                            priority.TryGetValue(
                                candidateRobotId,
                                out int candidatePriority) &&
                            candidatePriority > robotPriority);
                preempted = preemption.Granted;
                if (preempted &&
                    preemption.Leases is { Count: > 0 })
                {
                    _selectivePriorityPreemptionCount =
                        SaturatingIncrement(
                            _selectivePriorityPreemptionCount);
                }
            }
            else
            {
                _leaseTable.RevokeRobot(blocker);
            }

            if (preempted)
            {
                leaseResult = _leaseTable.ReplaceRobotLeases(
                    robot.RobotId,
                    Math.Max(0, robot.PathRevision),
                    windows,
                    tick,
                    SaturatingAdd(tick, Options.ValidityTicks));
            }
        }
        TimeWindowLeaseResult conflictEvidence = leaseResult;
        if ((Options.EnableFarConflictPrefixAdmission ||
             Options.EnableAdaptiveLeaseConflictResolution) &&
            !leaseResult.Granted &&
            leaseResult.Code == "TIME_WINDOW_CONFLICT" &&
            leaseResult.BlockingCell is { } conflictCell)
        {
            int conflictIndex = -1;
            for (int index = 0; index < windows.Count; index++)
            {
                if (windows[index].Cell == conflictCell)
                {
                    conflictIndex = index;
                    break;
                }
            }
            if (conflictIndex > 0)
            {
                TimeWindowLeaseWindow[] prefix = windows
                    .Take(conflictIndex)
                    .ToArray();
                TimeWindowLeaseResult prefixResult =
                    _leaseTable.ReplaceRobotLeases(
                        robot.RobotId,
                        Math.Max(0, robot.PathRevision),
                        prefix,
                        tick,
                        SaturatingAdd(tick, Options.ValidityTicks));
                if (prefixResult.Granted &&
                    prefixResult.Leases is { Count: > 0 })
                {
                    leaseResult = prefixResult;
                    _conflictPrefixTruncationCount =
                        SaturatingIncrement(
                            _conflictPrefixTruncationCount);
                }
            }
        }

        if (innerDecision.Action ==
                TrafficSchedulingAction.DeferReservation &&
            innerDecision.Reason !=
                "local-time-window-overlap")
        {
            _deferralSinceByRobot.Remove(robot.RobotId);
            _leaseConflictByRobot.Remove(robot.RobotId);
            return innerDecision;
        }

        bool requestedCoverageMissing =
            robot.NeedsReservationRequest &&
            !RequestedSegmentIsCovered(robot, leaseResult);
        if (!leaseResult.Granted || requestedCoverageMissing)
        {
            if (!robot.NeedsReservationRequest)
            {
                return innerDecision;
            }

            _deferredConflictCount =
                SaturatingIncrement(_deferredConflictCount);
            _deferredCountByRobot[robot.RobotId] =
                SaturatingIncrement(
                    _deferredCountByRobot.GetValueOrDefault(
                        robot.RobotId));
            _deferralSinceByRobot.TryAdd(robot.RobotId, tick);
            GridPosition deferredConflictCell =
                conflictEvidence.BlockingCell ??
                FindMissingRequestedCell(robot, leaseResult) ??
                robot.CurrentCell;
            ObserveLeaseConflict(
                robot.RobotId,
                conflictEvidence.BlockingRobotId,
                deferredConflictCell,
                tick);
            return new TrafficSchedulingDecision(
                robot.RobotId,
                TrafficSchedulingAction.DeferReservation,
                leaseResult.Granted
                    ? "time-window-lease-coverage"
                    : "time-window-lease-conflict",
                innerDecision.SelectedRouteIndex);
        }

        _deferralSinceByRobot.Remove(robot.RobotId);
        _leaseConflictByRobot.Remove(robot.RobotId);
        return new TrafficSchedulingDecision(
            robot.RobotId,
            innerDecision.Action,
            innerDecision.Action ==
                TrafficSchedulingAction.Proceed
                ? innerDecision.Reason switch
                {
                    "time-window-lease-route-selected" =>
                        "time-window-lease-route-admitted",
                    "time-window-joint-lease-route-selected" =>
                        "time-window-joint-lease-route-admitted",
                    _ => "time-window-lease-admitted",
                }
                : innerDecision.Reason,
            innerDecision.SelectedRouteIndex);
    }

    private void ObserveLeaseConflict(
        string robotId,
        string? blockingRobotId,
        GridPosition cell,
        long tick)
    {
        if (!_leaseConflictByRobot.TryGetValue(
                robotId,
                out TimeWindowLeaseConflictObservation? existing) ||
            existing.Cell != cell ||
            !string.Equals(
                existing.BlockingRobotId,
                blockingRobotId,
                StringComparison.Ordinal))
        {
            _leaseConflictByRobot[robotId] =
                new TimeWindowLeaseConflictObservation(
                    robotId,
                    blockingRobotId,
                    cell,
                    tick,
                    tick);
            return;
        }

        _leaseConflictByRobot[robotId] = existing with
        {
            ObservedTick = tick,
        };
    }

    private static GridPosition? FindMissingRequestedCell(
        TrafficSchedulingRobotContext robot,
        TimeWindowLeaseResult leaseResult)
    {
        if (!robot.NeedsReservationRequest ||
            robot.RequestedSegment is not { Count: > 1 }
                requested)
        {
            return null;
        }
        var leasedCells = leaseResult.Leases?
            .Select(lease => lease.Cell)
            .ToHashSet()
            ?? new HashSet<GridPosition>();
        foreach (GridPosition cell in requested.Skip(1))
        {
            if (!leasedCells.Contains(cell))
            {
                return cell;
            }
        }
        return null;
    }

    private static bool RequestedSegmentIsCovered(
        TrafficSchedulingRobotContext robot,
        TimeWindowLeaseResult leaseResult)
    {
        IReadOnlyList<GridPosition>? requested =
            robot.RequestedSegment;
        if (requested is null || requested.Count <= 1)
        {
            return true;
        }
        IReadOnlyList<TimeWindowLease>? leases = leaseResult.Leases;
        if (leases is null || leases.Count == 0)
        {
            return false;
        }

        var leasedCells = leases
            .Select(lease => lease.Cell)
            .ToHashSet();
        return requested
            .Skip(1)
            .All(leasedCells.Contains);
    }

    public void Reset()
    {
        _leaseTable.Clear();
        _deferredConflictCount = 0;
        _reservationGateRejectionCount = 0;
        _conflictPrefixTruncationCount = 0;
        _selectivePriorityPreemptionCount = 0;
        _leaseAwareRouteSelectionCount = 0;
        _jointLeaseAwareRouteSelectionCount = 0;
        _maxJointLeaseRouteRobotsEvaluated = 0;
        _jointLeaseRouteCombinationEvaluationCount = 0;
        _effectiveHorizonCells = Options.HorizonCells;
        _contendedHorizonTickCount = 0;
        _contendedHorizonStreakTicks = 0;
        _contendedHorizonBudgetExhausted = false;
        _contendedHorizonCooldownRemaining = 0;
        _contendedHorizonCooldownBlockedTickCount = 0;
        _progressDrivenHorizonShrinkCount = 0;
        _effectiveProgressStalledConflictRobotCount = 0;
        _progressDrivenHorizonActive = false;
        _maxProgressStalledConflictRobotsObserved = 0;
        _leaseSuspensionActivationCount = 0;
        _leaseSuspensionReentryCount = 0;
        _leaseSuspensionEarlyReentryCount = 0;
        _leaseSuspensionAdmissionBypassCount = 0;
        _recoveryCircuitBreakerActive = false;
        _recoveryCircuitBreakerActivationCount = 0;
        _recoveryCircuitBreakerTickCount = 0;
        _recoveryCircuitBreakerHoldUntilTick = 0;
        _maxPressureLeaseDeferredRobotsObserved = 0;
        _currentPressureLeaseDeferredRobotCount = 0;
        _horizonProgress.Clear();
        _progressStalledRobots.Clear();
        _leaseSuspendedUntilByRobot.Clear();
        _leaseSuspensionProgressBaselineByRobot.Clear();
        _leaseSuspensionProgressObservedAtByRobot.Clear();
        _lastReservationGateRejection = null;
        _deferredCountByRobot.Clear();
        _deferralSinceByRobot.Clear();
        _leaseConflictByRobot.Clear();
        _lastScheduleTick = 0;
    }

    public TimeWindowLeaseCheckpoint CaptureCheckpoint() =>
        _leaseTable.CaptureCheckpoint();

    public void RestoreCheckpoint(TimeWindowLeaseCheckpoint checkpoint)
    {
        _leaseTable.RestoreCheckpoint(checkpoint);
    }

    private IReadOnlyList<TimeWindowLeaseWindow> BuildWindows(
        TrafficSchedulingRobotContext robot,
        long tick)
    {
        int ticksPerCell =
            Math.Max(1, robot.EstimatedTicksPerCell);
        long waitingTicks =
            robot.SchedulingWaitSinceTick >= 0
                ? Math.Max(
                    0,
                    tick - robot.SchedulingWaitSinceTick)
                : 0;
        long adaptiveTailTicks =
            Options.AdaptiveTailDivisor == 0
                ? 0
                : Math.Min(
                    Options.MaxAdaptiveTailTicks,
                    waitingTicks / Options.AdaptiveTailDivisor);
        IReadOnlyList<GridPosition> cells =
            robot.RemainingPathCells.Skip(1)
                .Take(EffectiveHorizonCellsFor(robot))
                .ToArray();
        var windows =
            new List<TimeWindowLeaseWindow>(cells.Count);
        for (int index = 0; index < cells.Count; index++)
        {
            TrafficCellTimeEstimate? estimate =
                robot.CellTimeEstimates
                    .Where(candidate =>
                        candidate.PathOffset == index + 1 &&
                        candidate.Cell == cells[index])
                    .Select(candidate =>
                        (TrafficCellTimeEstimate?)candidate)
                    .FirstOrDefault();
            long start = estimate is { } predicted
                ? Math.Max(tick, predicted.PredictedEntryTick)
                : SaturatingAdd(
                    tick,
                    (long)(index + 1) * ticksPerCell);
            start = SaturatingAdd(
                start,
                Options.ActivationOffsetTicks);
            long end = estimate is { P95UpperEntryTick: { } p95 }
                ? Math.Max(start + 1, p95)
                : SaturatingAdd(
                    start,
                    ticksPerCell +
                    Options.SafetyBufferTicks +
                    adaptiveTailTicks);
            windows.Add(new TimeWindowLeaseWindow(
                cells[index],
                start,
                end));
        }
        return windows.AsReadOnly();
    }

    private static Dictionary<string, int> BuildPriority(
        TrafficSchedulingRequest request)
    {
        TrafficSchedulingRobotContext[] ordered = request.Robots
            .OrderByDescending(robot =>
                robot.SchedulingWaitSinceTick >= 0
                    ? request.Tick - robot.SchedulingWaitSinceTick
                    : 0)
            .ThenByDescending(robot => robot.TaskPriority)
            .ThenBy(robot => robot.RemainingPathCellCount)
            .ThenBy(robot => robot.RobotId, StringComparer.Ordinal)
            .ToArray();
        return ordered
            .Select((robot, index) => (robot.RobotId, index))
            .ToDictionary(
                pair => pair.RobotId,
                pair => pair.index,
                StringComparer.Ordinal);
    }

    private static long SaturatingAdd(long left, long right) =>
        left > long.MaxValue - right ? long.MaxValue : left + right;

    private static int SaturatingIncrement(int value) =>
        value == int.MaxValue ? int.MaxValue : value + 1;
}

/// <summary>可复位调度器端口，用于执行检查点恢复。</summary>
public interface ITrafficSchedulerReset
{
    void Reset();
}

/// <summary>跨拍时间窗租约状态的检查点端口。</summary>
public interface ITimeWindowLeaseCheckpointPort
{
    TimeWindowLeaseCheckpoint CaptureCheckpoint();

    void RestoreCheckpoint(TimeWindowLeaseCheckpoint checkpoint);
}
