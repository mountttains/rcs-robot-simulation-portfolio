using System.Collections.Frozen;
using System.Text.Json.Serialization;
using RobotSim.Core.Adapters.Devices;
using RobotSim.Core.Dispatch;
using RobotSim.Core.Map;
using RobotSim.Core.Pathfinding;
using RobotSim.Core.Robots;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Simulation;

/// <summary>单台机器人的调度状态。</summary>
public enum DispatchState
{
    /// <summary>空闲，等待任务。</summary>
    Idle = 0,

    /// <summary>已规划路径，正在逐格申请预约。</summary>
    AwaitingReservation = 1,

    /// <summary>已拿到预约，正在执行指令。</summary>
    Executing = 2,

    /// <summary>预约被他人占用，等待中。</summary>
    Waiting = 3,

    /// <summary>已完成目标。</summary>
    Arrived = 4,

    /// <summary>死锁恢复中：正在退回上一安全格。</summary>
    Recovering = 5,

    /// <summary>
    /// 人工直连导航中：沿当前朝向直线开向人工指定的世界坐标点。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 这是**唯一的非逐格运动通道**，专用于人工快速复位（例如某台车卡住、
    /// 或需要把它迅速摆到另一处）。自动调度永远不走这个状态。
    /// </para>
    /// <para>
    /// **与自动调度的隔离**：处在此状态的车不参与 <see cref="TryAdvanceDispatch"/> 的
    /// 逐格预约，也不写等待关系与死锁等待图。它只做两件事：沿直线推进寻、到达后交还。
    /// 因此它不可能把死锁算法弄乱。
    /// </para>
    /// </remarks>
    ManualDirect = 7,

    /// <summary>
    /// 死锁恢复失败：连续多次退让仍无法解开，机器人已停机并释放预约。
    /// 这是一个**显式失败态**，不参与后续调度，以免静默卡住而无法察觉。
    /// </summary>
    DeadlockRecoveryFailed = 6,

    /// <summary>
    /// 执行指令被设备端口拒绝、超时或断连：机器人已停机并发布执行失败，
    /// 等待重新下达目标或人工处置。该状态只影响当前机器人。
    /// </summary>
    ExecutionFailed = 8,
}

/// <summary>汇报给 UI 的单机快照。</summary>
/// <param name="RobotId">机器人编号。</param>
/// <param name="Pose">当前位姿。</param>
/// <param name="State">调度状态。</param>
/// <param name="Cell">当前所在格。</param>
/// <param name="SpeedMps">当前速度。</param>
/// <param name="GoalCell">当前目标格，无目标时为 null。</param>
/// <param name="WaitingForRobotId">若在等待，阻塞方编号。</param>
/// <param name="RemainingPath">本任务的**既定**完整路径，已走过的格不含在内；无目标时为空。</param>
/// <param name="RecoveryAttempts">
/// 连续死锁退让次数。成功走完一段或到达目标后归零。
/// 该值大于 <see cref="FleetSimulation.MaxRecoveryAttempts"/> 时机器人转入
/// <see cref="DispatchState.DeadlockRecoveryFailed"/>。
/// </param>
/// <param name="ReservedPath">
/// 当前**已拿到预约**的格段（含脚下那一格），无预约时为空。
/// <para>
/// 与 <see cref="RemainingPath"/> 的区别是「承诺强度」：<c>RemainingPath</c> 是引擎计划要走的
/// 整条路线，<c>ReservedPath</c> 是交通层已经授予、其他车不可能抢走的那些格。
/// 界面应当只画后者——把整条计划都画出来，等于向操作者承诺一段尚未被仲裁的行程，
/// 而真机指令是单条覆盖、不排队的（纪要 32:40），中途随时可能被让行改写。
/// </para>
/// </param>
/// <param name="ManualDirectTarget">
/// 人工直连的世界坐标目标，非直连时为 null。界面必须据此绘制真实直线路径，
/// 不能把 <paramref name="ReservedPath"/> 当作运动轨迹；后者还包含斜穿时用于
/// 车体足迹保护、但并不实际经过的侧格。
/// </param>
/// <param name="ExecutionOutcome">最近一次到达、取消或失败的不可变执行结果；接收新路径后清除。</param>
/// <param name="ExecutionRetryCount">当前连续执行失败后已自动重试的次数。</param>
/// <param name="HasValidCell">位姿是否可映射到地图格；false 时 <paramref name="Cell"/> 仅为兼容占位。</param>
/// <param name="WaitingSinceTick">自动等待起始 tick；-1 表示未启动自动等待计时。</param>
/// <param name="BlockedCell">当前持续阻塞格；无阻塞观察时为 null。</param>
/// <param name="BlockedSinceTick">当前阻塞格持续计时的起始 tick；-1 表示未计时。</param>
/// <param name="ExecutionRetryExhausted">
/// 当前局部执行失败是否已无自动重试机会；仅在 ExecutionFailed 时可能为 true。
/// </param>
/// <param name="DeadlockRetreatTarget">活动死锁退让目标格；无退让时为 null。</param>
/// <param name="DeadlockRetreatStep">下一步退让格；可直接前进到目标或尚未解析时为 null。</param>
/// <param name="DeadlockRetreatRequiresReplan">完成退让后是否需要重规划。</param>
/// <param name="DeadlockVictimReason">稳定记录为何选择该退让机器人。</param>
[JsonConverter(typeof(AgvSnapshotJsonConverter))]
public readonly record struct AgvSnapshot(
    string RobotId,
    Pose2D Pose,
    DispatchState State,
    GridPosition Cell,
    double SpeedMps,
    GridPosition? GoalCell,
    string? WaitingForRobotId,
    IReadOnlyList<GridPosition> RemainingPath,
    int RecoveryAttempts = 0,
    IReadOnlyList<GridPosition>? ReservedPath = null,
    WorldPosition? ManualDirectTarget = null,
    bool HasManualForwardLookahead = false,
    PathExecutionOutcome? ExecutionOutcome = null,
    int ExecutionRetryCount = 0,
    bool HasValidCell = true,
    long WaitingSinceTick = -1,
    GridPosition? BlockedCell = null,
    long BlockedSinceTick = -1,
    bool ExecutionRetryExhausted = false,
    GridPosition? DeadlockRetreatTarget = null,
    GridPosition? DeadlockRetreatStep = null,
    bool DeadlockRetreatRequiresReplan = false,
    string? DeadlockVictimReason = null)
{
    /// <summary>可映射的非负真实地图格；无法映射或畸形负格时为 null。</summary>
    [JsonIgnore]
    public GridPosition? ValidCell =>
        HasValidCell && Cell.Row >= 0 && Cell.Column >= 0
            ? Cell
            : null;
}

/// <summary>多机仿真快照。</summary>
/// <param name="Robots">全部机器人快照，按编号升序。</param>
/// <param name="TickCount">已推进的仿真步数。</param>
/// <param name="SimulatedSeconds">仿真时间。</param>
/// <param name="DeadlockCycle">检测到的死锁环，无则为空。</param>
public sealed record FleetSnapshot
{
    [JsonConstructor]
    public FleetSnapshot(
        IReadOnlyList<AgvSnapshot> Robots,
        long TickCount,
        double SimulatedSeconds,
        IReadOnlyList<string> DeadlockCycle)
    {
        ArgumentNullException.ThrowIfNull(Robots);
        ArgumentNullException.ThrowIfNull(DeadlockCycle);
        AgvSnapshot[] robots = Robots.ToArray();
        string[] deadlockCycle = DeadlockCycle.ToArray();
        if (deadlockCycle.Any(string.IsNullOrWhiteSpace))
        {
            throw new ArgumentException(
                "车队快照不能包含空白死锁环成员。");
        }

        this.Robots = Array.AsReadOnly(robots);
        this.TickCount = TickCount;
        this.SimulatedSeconds = SimulatedSeconds;
        this.DeadlockCycle = Array.AsReadOnly(deadlockCycle);
    }

    [JsonRequired]
    public IReadOnlyList<AgvSnapshot> Robots { get; init; }

    [JsonRequired]
    public long TickCount { get; init; }

    [JsonRequired]
    public double SimulatedSeconds { get; init; }

    [JsonRequired]
    public IReadOnlyList<string> DeadlockCycle { get; init; }

    /// <summary>
    /// 已进入明确失败态（死锁恢复无解）的机器人编号，按编号升序。
    /// </summary>
    /// <remarks>
    /// 与 <see cref="AgvSnapshot.State"/> 是同一事实的两种读法：
    /// 单机看状态，整体看这张表。不放进主构造参数，避免破坏既有构造调用。
    /// </remarks>
    public IReadOnlyList<string> StuckRobotIds => Array.AsReadOnly(
        Robots
            .Where(r => r.State == DispatchState.DeadlockRecoveryFailed)
            .Select(r => r.RobotId)
            .ToArray());
}

/// <summary>
/// 多机运行累计指标。用于比较路径规划、交通控制和调度策略，不参与控制决策。
/// </summary>
public readonly record struct FleetRuntimeMetrics(
    long TickCount,
    double SimulatedSeconds,
    double TotalDrivingDistanceMeters,
    double TotalTurnDegrees,
    long WaitingRobotTicks,
    int ReservationRejectionCount,
    int PathPlanningCount,
    double TotalPathPlanningMilliseconds,
    int DeadlockRecoveryCount,
    int DeadlockAutoRetryCount,
    int TrafficAwarePlanningCount = 0,
    int TrafficAwarePlanningFallbackCount = 0,
    int ExecutionFailureCount = 0,
    int ExecutionRetryCount = 0,
    int PreparedPathCount = 0,
    int PreparedPathAcceptedCount = 0,
    int PreparedPathRejectedCount = 0,
    int FrontierPathPlanningCount = 0,
    int FrontierPathAcceptedCount = 0,
    int EventReplanAttemptCount = 0,
    int EventReplanSkippedUnchangedCount = 0,
    int EventReplanInstalledCount = 0,
    int EventReplanQualityRejectedCount = 0,
    int TrafficSchedulingDeferredCount = 0,
    long TrafficSchedulingDeferredRobotTicks = 0,
    int TrafficRouteCandidatePlanningCount = 0,
    int TrafficRouteAllocatedCount = 0,
    int TrafficRouteLoadBalancedCount = 0,
    int MaximumReservedPathCells = 0,
    DeadlockRecoveryEpisodeMetrics DeadlockRecoveryEpisodes = default,
    int PathPlannerInvocationCount = 0,
    int PathCacheHitCount = 0,
    int PathCacheMissCount = 0,
    int PathCacheInvalidatedEntryCount = 0,
    int UnchangedPathInstallSkippedCount = 0,
    int PathCacheEntryCount = 0,
    int ObservedDelayInformedWaitDecisionCount = 0,
    long ObservedDelayInformedWaitTicks = 0,
    long FixedLaneExemptionPlannedCount = 0,
    long FixedLaneExemptionActivationAttemptCount = 0,
    long FixedLaneExemptionGrantedCount = 0,
    long FixedLaneExemptionDeniedGrantCount = 0,
    long FixedLaneExemptionReleasedGrantCount = 0,
    long FixedLaneExemptionDeferralCount = 0,
    int FixedLaneExemptionActiveGrantCount = 0,
    long FixedLaneExemptionMacroPlanningCount = 0,
    long FixedLaneExemptionEligibilityRejectedCount = 0,
    long FixedLaneExemptionCostRejectedCount = 0,
    long FixedLaneExemptionCandidateAcceptedCount = 0,
    long AdaptiveReservationWindowResolvedCount = 0,
    long AdaptiveReservationWindowExtendedCount = 0,
    int AdaptiveReservationWindowMaxObservedCells = 0,
    long RollingReservationExtensionAttemptCount = 0,
    long RollingReservationExtensionGrantedCount = 0,
    long DemandAwareReservationWindowResolvedCount = 0,
    long DemandAwareReservationWindowExtendedCount = 0,
    int DemandAwareReservationWindowMaxObservedCells = 0,
    int DynamicTrafficBatchMemberCount = 0,
    int DynamicTrafficBatchApprovedSegmentCount = 0,
    long DynamicTrafficBatchDeferralCount = 0,
    long DynamicTrafficBatchConfirmedProgressCount = 0,
    int DynamicTrafficBatchRecoveryBypassCount = 0,
    bool DynamicTrafficBatchEnabled = false,
    string? DynamicTrafficBatchLastDeferralReason = null,
    bool DynamicTrafficBatchRollbackApplied = false,
    string? DynamicTrafficBatchLastLifecycleReason = null,
    long ReclaimableWindowAttemptCount = 0,
    long ReclaimableWindowGrantedCount = 0,
    long ReclaimableWindowReleasedCellCount = 0,
    string? ReclaimableWindowLastReason = null,
    long ReclaimableWindowResolvedCount = 0,
    long ReclaimableWindowExtendedCount = 0,
    int ReclaimableWindowMaxObservedCells = 0,
    long PostPhysicalHandoffDeferredCount = 0,
    long PostPhysicalHandoffAttemptCount = 0,
    long PostPhysicalHandoffGrantedCount = 0,
    long PostPhysicalHandoffReleasedLeaderCells = 0,
    string? PostPhysicalHandoffLastOutcome = null,
    long PostPhysicalPrefixReleaseCount = 0,
    long PostPhysicalPrefixReleasedCellCount = 0,
    string? PostPhysicalPrefixReleaseLastOutcome = null,
    long ObservedPrefixCandidateCount = 0,
    long ObservedPrefixReclaimAttemptCount = 0,
    long ObservedPrefixReclaimGrantedCount = 0,
    long ObservedPrefixReclaimReleasedCellCount = 0,
    string? ObservedPrefixReclaimLastOutcome = null,
    int BlockerFirstDispatchReorderedDecisionCount = 0,
    int DynamicTrafficBatchEntryClaimCount = 0,
    long DynamicTrafficBatchReleasedOutsideCorridorPrefixCount = 0,
    long DynamicTrafficBatchReleasedOutsideCorridorCellCount = 0,
    long DynamicTrafficBatchFrontHandoffAttemptCount = 0,
    long DynamicTrafficBatchFrontHandoffGrantedCount = 0,
    long BlockedRequesterTailShrinkAttemptCount = 0,
    long BlockedRequesterTailShrunkCount = 0,
    long BlockedRequesterReleasedTailCellCount = 0,
    long BlockedRequesterTailShrinkSuppressedCount = 0,
    int TrafficDemandCommitmentRobotCount = 0,
    int TrafficDemandCommitmentCellCount = 0,
    int TaskRouteDemandPendingTaskCount = 0,
    int TaskRouteDemandPlannedRouteCount = 0,
    int TaskRouteDemandCellCount = 0,
    bool TaskRouteDemandCommitmentComplete = false,
    bool TaskRouteDemandCommitmentUsable = false)
{
    public double AveragePathPlanningMilliseconds =>
        PathPlanningCount > 0
            ? TotalPathPlanningMilliseconds / PathPlanningCount
            : 0.0;
}

/// <summary>机器人运动参数的只读外部投影。</summary>
public readonly record struct RobotMotionConfigurationSnapshot(
    string RobotId,
    double MaxSpeedMps,
    double AccelerationMps2,
    double AngularSpeedDegPerSec);

public sealed record DeadlockCycleRobotRecoveryObservation(
    string RobotId,
    GridPosition CurrentCell,
    GridPosition? GoalCell,
    IReadOnlyList<GridPosition> RemainingPath,
    bool RemainingPathTruncated);

public sealed record DeadlockCycleRecoveryObservation(
    long Tick,
    IReadOnlyList<string> RobotIds,
    string? VictimRobotId,
    IReadOnlyList<DeadlockCycleRobotRecoveryObservation> Robots);

/// <summary>批量 handoff 中一个机器人的目标。</summary>
public readonly record struct BatchPathGoal(
    string RobotId,
    GridPosition GoalCell,
    bool ClearBlockedCellObservation = false,
    IReadOnlyDictionary<GridPosition, int>? CellPenalties = null);

/// <summary>批量应用目标后准备哪些机器人路径。</summary>
public enum BatchPathPreparationScope
{
    /// <summary>为批次内所有可准备机器人生成候选路径。</summary>
    AllRobots = 0,

    /// <summary>在当前完整批次候选上只选择一个稳定前沿机器人。</summary>
    SelectedFrontier = 1,
}

/// <summary>批量 handoff 收集与提交之间必须保持不变的机器人上下文。</summary>
public readonly record struct BatchHandoffRobotContext(
    GridPosition CurrentCell,
    GridPosition? GoalCell,
    DispatchState State,
    long TrafficRevision,
    bool HasActivePath,
    int PathIndex,
    bool HasStagedPath);

/// <summary>
/// 多机调度引擎：路径规划 + 逐格预约 + 指令下发 + 死锁检测。
/// </summary>
/// <remarks>
/// <para>
/// 这是设计方案 v3 第 6 章「重中之重」的落地。核心循环每一 tick 做四件事：
/// <list type="number">
///   <item>对空闲且有目标的机器人规划路径；</item>
///   <item>按预约规则推进每台车的下一步（拿到预约才下发指令）；</item>
///   <item>推进一步机器人物理；</item>
///   <item>检测死锁并记录。</item>
/// </list>
/// </para>
/// <para>
/// **为什么每格都要预约**：真机的指令是单条覆盖、不排队，因此上层必须逐条下发。
/// 若一次性把整条路径塞进去，只有最后一条会生效（其余被覆盖），
/// 而且绕过了「进入某格前确认无人占用」这道安全前提——那正是多机碰撞的根源。
/// 逐格预约不是为了好看，是为了让「无同格冲突」成为可证明的性质。
/// </para>
/// <para>
/// **不变量**（由固定种子跑指定 tick 验证）：同一 tick 内任意两机器人不占同一格。
/// 这条由预约表强制：一格同时只有一个拥有者。
/// </para>
/// <para>
/// **死锁自动恢复**：整段独占 + 换约仍会在「互相都拿不到下一段」时形成等待环。
/// 恢复动作只在快照之外多出一个步骤——选一台受害车退回它已经走过的一格，
/// 把前方预约让给阻塞方。交通控制依旧只授予/释放资源，位移由本类下发指令完成，
/// 机器人位姿始终由 <see cref="AgvRobot.Advance"/> 推进，不存在瞬移。
/// </para>
/// </remarks>
public sealed class FleetSimulation : IDisposable
{
    /// <summary>
    /// 单台车允许的连续死锁退让次数的**默认值**。实际生效值取自 <see cref="FleetTuningOptions"/>。
    /// </summary>
    /// <remarks>
    /// 保留这个常量是为了不破坏既有引用（测试与文档都直接引用它）；
    /// 但运行期判定已改用实例字段，否则 EXP-0007 的阈值扫描无从下手。
    /// </remarks>
    public const int MaxRecoveryAttempts = FleetTuningOptions.DefaultMaxRecoveryAttempts;

    /// <summary>
    /// 退让后冷却 tick 数的**默认值**。实际生效值取自 <see cref="FleetTuningOptions"/>。
    /// </summary>
    public const int RetreatCooldownTicks = FleetTuningOptions.DefaultRetreatCooldownTicks;

    /// <summary>
    /// 死锁环停滞判定阈值（tick）的**默认值**。实际生效值取自 <see cref="FleetTuningOptions"/>。
    /// </summary>
    public const int DeadlockStallTicks = FleetTuningOptions.DefaultDeadlockStallTicks;

    /// <summary>
    /// 非环阻塞判定阈值（tick）：同一个阻塞方格不动超过这么久，判定永久受阻，
    /// 转入 <see cref="DispatchState.DeadlockRecoveryFailed"/>。
    /// </summary>
    /// <remarks>
    /// <para>
    /// **为什么需要这条**：<see cref="TrafficController.FindDeadlockCycle"/> 找的是等待环。
    /// 「A 等 B、B 不等任何人」不构成环，于是
    /// <see cref="EnforceCycleStallWatchdog"/> 不会跑、
    /// <see cref="PlanDeadlockRecovery"/> 也一早就 return。结果是等待方**永远**停在
    /// <see cref="DispatchState.Waiting"/>，界面上那句「等待让行」再也不变，
    /// 任务只能靠调度层的无进展超时兜底（默认 120 秒），产能为 0。
    /// </para>
    /// <para>
    /// 判据取「阻塞方格一直没变」而不是「等得久」：正常排队时阻塞方格会随前车前进而换掉，
    /// 计时随之清零；只有前车真的纹丝不动，计时才会累加到这个阈值。
    /// 因此它对繁忙但仍在流动的路口零误伤，不需要靠调大阈值来避让干扰。
    /// </para>
    /// <para>
    /// 阈值取得比 <see cref="DeadlockStallTicks"/> 大一倍：这条路径上没有退让动作，
    /// 一触发就是「停车退出服务」，宁可多等一会儿也不要误杀正在被慢慢疏解的车。
    /// </para>
    /// </remarks>
    /// <summary>
    /// 非环阻塞判定阈值（tick）的**默认值**。实际生效值取自 <see cref="FleetTuningOptions"/>。
    /// </summary>
    public const int BlockedStallTicks = FleetTuningOptions.DefaultBlockedStallTicks;

    private readonly GridMap _map;
    private readonly string _mapFingerprint;
    private readonly IntersectionMap _intersections;
    private readonly ITrafficPolicy _traffic;
    private readonly TaskRouteDemandCommitmentRegistry?
        _taskRouteDemandCommitments;
    private readonly ITrafficSchedulingAdmissionTransaction
        _trafficAdmissionTransaction;
    private readonly ITrafficScheduler _trafficScheduler;
    private readonly ITrafficBatchProgressionShadowObserver?
        _trafficBatchShadowObserver;
    private readonly ITimeWindowLeaseReservationValidator?
        _timeWindowLeaseValidator;
    private readonly ITimeWindowLeaseRoutingSignal? _leaseRoutingSignal;
    private readonly FleetPlanOwnership _planOwnership;
    private readonly bool _enforcePlanContentOwnership;
    private readonly IDeadlockVictimPolicy _deadlockVictimPolicy;
    private readonly RobotTaskPriorityLookup _robotTaskPriority;
    private readonly RobotTaskPresenceLookup _robotTaskPresence;
    private readonly IExecutionPreparationFrontierPolicy?
        _executionPreparationFrontierPolicy;
    private readonly DeadlockRecoveryEpisodeTracker
        _deadlockRecoveryEpisodes = new();
    private readonly FleetTuningOptions _tuning;
    private readonly RealtimeEtaShadowOptions _realtimeEtaOptions;
    private readonly ObservedEtaDelayTracker _observedEtaDelayTracker;
    private readonly IPathPlanner _pathPlanner;
    private IReadOnlyDictionary<
        GridPosition,
        IReadOnlyList<PathMacroTransition>>? _fixedLaneExemptionMacros;
    private long _fixedLaneExemptionMacroPlanningCount;
    private long _fixedLaneExemptionEligibilityRejectedCount;
    private long _fixedLaneExemptionCostRejectedCount;
    private long _fixedLaneExemptionCandidateAcceptedCount;
    private long _adaptiveReservationWindowResolvedCount;
    private long _adaptiveReservationWindowExtendedCount;
    private int _adaptiveReservationWindowMaxObservedCells;
    private long _demandAwareReservationWindowResolvedCount;
    private long _demandAwareReservationWindowExtendedCount;
    private int _demandAwareReservationWindowMaxObservedCells;
    private long _reclaimableReservationWindowResolvedCount;
    private long _reclaimableReservationWindowExtendedCount;
    private int _reclaimableReservationWindowMaxObservedCells;
    private long _rollingReservationExtensionAttemptCount;
    private long _rollingReservationExtensionGrantedCount;
    private long _trafficBatchShadowObserverFailureCount;
    private readonly Dictionary<string, GridPosition>
        _bottleneckStagedFinalGoals = new(StringComparer.Ordinal);
    private readonly HashSet<string> _skipBottleneckStaging =
        new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _fixedLaneExemptionRouteTokens =
        new(StringComparer.Ordinal);
    private readonly string _pathPlannerAlgorithmId;
    private readonly PathSmoothingMode _pathSmoothingMode;
    private readonly RoutePlanningCache _routePlanningCache;
    private readonly string _executionPlannerPolicyId;
    private readonly string _deadlockVictimPolicyId;
    private readonly string _executionPreparationFrontierPolicyId;
    private readonly string _trafficSchedulerPolicyId;
    private readonly IPathExecutionPlanner _executionPlanner;
    private readonly Func<AgvRobot, IRobotDevicePort> _devicePortFactory;
    private static readonly IEqualityComparer<IRobotDevicePort>
        DevicePortReferenceComparer = ReferenceEqualityComparer.Instance;
    private readonly object _lifecycleGate = new();
    private readonly HashSet<IRobotDevicePort> _releasedDevicePorts =
        new(DevicePortReferenceComparer);
    private readonly List<(string RobotId, IRobotDevicePort Port)>
        _pendingDevicePortReleases = new();
    private bool _disposed;
    private bool _disposeInProgress;
    private readonly List<AgvRobot> _robots = new();
    private readonly IReadOnlyList<AgvRobot> _robotsView;
    private readonly Dictionary<string, RobotTrack> _tracks = new(StringComparer.Ordinal);
    private readonly Dictionary<string, RobotPlan> _plans = new();
    private readonly Dictionary<string, IReadOnlyList<TrafficRouteCandidate>>
        _trafficRouteCandidates = new(StringComparer.Ordinal);
    private IReadOnlyDictionary<string, HashSet<GridPosition>>
        _trafficDemandCommitments =
            new Dictionary<string, HashSet<GridPosition>>(
                StringComparer.Ordinal);
    private long _trafficDemandCommitmentTick = -1;
    private readonly HashSet<string> _trafficDetourRobotIds =
        new(StringComparer.Ordinal);
    private readonly HashSet<string> _trafficDetourGoalBlockedRobotIds =
        new(StringComparer.Ordinal);
    private readonly HashSet<string> _trafficDetourRestoreCheckedRobotIds =
        new(StringComparer.Ordinal);
    private readonly Dictionary<string, IReadOnlyList<string>>
        _schedulerObservedBlockers = new(StringComparer.Ordinal);
    private readonly SortedSet<string> _pendingBatchPathRobotIds =
        new(StringComparer.Ordinal);
    private readonly List<BatchPathGoal> _pendingBatchPathGoals = new();
    private BatchPathPreparationScope _pendingBatchPathPreparationScope =
        BatchPathPreparationScope.AllRobots;
    private Dictionary<string, IReadOnlyList<GridPosition>>? _batchPlanningShadow;
    private Dictionary<GridPosition, string>? _batchPlanningSegmentOwners;
    private long _tickCount;
    private long _fixedLaneDirectionRejectionCount;
    private double _simulatedSeconds;
    private int _deadlockRecoveryCount;
    private int _blockerFirstDispatchReorderedDecisionCount;
    private int _deadlockAutoRetryCount;
    private int _executionFailureCount;
    private int _executionRetryCount;
    private int _preparedPathCount;
    private int _preparedPathAcceptedCount;
    private int _preparedPathRejectedCount;
    private int _frontierPathPlanningCount;
    private int _frontierPathAcceptedCount;
    private int _eventReplanAttemptCount;
    private int _eventReplanSkippedUnchangedCount;
    private int _eventReplanInstalledCount;
    private int _eventReplanQualityRejectedCount;
    private double _totalDrivingDistanceMeters;
    private double _totalTurnDegrees;
    private long _waitingRobotTicks;
    private int _reservationRejectionCount;
    private int _pathPlanningCount;
    private int _pathPlannerInvocationCount;
    private int _pathCacheHitCount;
    private int _pathCacheMissCount;
    private int _pathCacheInvalidatedEntryCount;
    private int _unchangedPathInstallSkippedCount;
    private int _observedDelayInformedWaitDecisionCount;
    private long _observedDelayInformedWaitTicks;
    private readonly List<DeadlockCycleRecoveryObservation>
        _deadlockCycleRecoveryObservations = new();
    private double _totalPathPlanningMilliseconds;
    private int _trafficAwarePlanningCount;
    private int _trafficAwarePlanningFallbackCount;
    private int _trafficSchedulingDeferredCount;
    private long _trafficSchedulingDeferredRobotTicks;
    private int _trafficRouteCandidatePlanningCount;
    private int _trafficRouteAllocatedCount;
    private int _trafficRouteLoadBalancedCount;
    private int _planContentCommitRejectedCount;
    private int _maximumReservedPathCells;
    private DeadlockVictimRule _victimRule =
        DeadlockVictimRule.LongestWaiting;

    public FleetSimulation(
        GridMap map,
        IntersectionMap intersections,
        double stepSeconds = 0.05,
        FleetTuningOptions? tuning = null,
        IPathPlanner? pathPlanner = null,
        ITrafficPolicy? trafficPolicy = null,
        IPathExecutionPlanner? executionPlanner = null,
        Func<AgvRobot, IRobotDevicePort>? devicePortFactory = null,
        IDeadlockVictimPolicy? deadlockVictimPolicy = null,
        RobotTaskPriorityLookup? robotTaskPriority = null,
        RobotTaskPresenceLookup? robotTaskPresence = null,
        IExecutionPreparationFrontierPolicy? executionPreparationFrontierPolicy = null,
        ITrafficScheduler? trafficScheduler = null,
        PathSmoothingMode pathSmoothingMode =
            PathSmoothingMode.ObjectiveOnly,
        RealtimeEtaShadowOptions? realtimeEtaOptions = null,
        ITrafficBatchProgressionShadowObserver?
            trafficBatchShadowObserver = null,
        TaskRouteDemandCommitmentRegistry?
            taskRouteDemandCommitments = null)
    {
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(intersections);
        _robotsView = _robots.AsReadOnly();

        if (!(stepSeconds > 0.0) || !double.IsFinite(stepSeconds))
        {
            throw new ArgumentOutOfRangeException(nameof(stepSeconds), stepSeconds, "步长必须是有限正数。");
        }

        _tuning = tuning ?? FleetTuningOptions.Default;
        _tuning.Validate();
        _realtimeEtaOptions =
            realtimeEtaOptions ?? RealtimeEtaShadowOptions.Default;
        _realtimeEtaOptions.Validate();
        _observedEtaDelayTracker =
            new ObservedEtaDelayTracker(_realtimeEtaOptions);

        _map = map;
        _mapFingerprint = GridMapFingerprint.Compute(map);
        _intersections = intersections;
        ITrafficPolicy baseTraffic =
            trafficPolicy ?? new TrafficController(intersections);
        _traffic = _tuning.ReclaimableReservationWindow
            ? new ReclaimableReservationWindowTrafficPolicy(baseTraffic)
            : baseTraffic;
        if (_tuning.ShrinkBlockedRequesterTail)
        {
            _traffic =
                new BlockedRequesterTailShrinkTrafficPolicy(
                    _traffic);
        }
        _taskRouteDemandCommitments =
            taskRouteDemandCommitments;
        if (_tuning.PostPhysicalHandoff)
        {
            IReadOnlyList<FixedTrafficLane> declaredLanes =
                trafficScheduler is FixedLaneTrafficScheduler
                    fixedLaneScheduler
                    ? fixedLaneScheduler.Layout.Lanes
                    : Array.Empty<FixedTrafficLane>();
            _traffic = new PostPhysicalHandoffTrafficPolicy(
                _traffic,
                _intersections.ProtectedIntersectionCells,
                declaredLanes);
        }
        else if (_tuning.PostPhysicalPrefixRelease)
        {
            bool taskBacked =
                _taskRouteDemandCommitments is not null;
            _traffic =
                new PostPhysicalPrefixReleaseTrafficPolicy(
                    _traffic,
                    taskBacked
                        ? null
                        : _intersections.ProtectedIntersectionCells,
                    zoneCellsAreExcluded: !taskBacked,
                    requireNoWaitEdges: !taskBacked);
        }
        else if (_tuning.ObservedPrefixReclaim)
        {
            _traffic =
                new ObservedPrefixReclaimTrafficPolicy(
                    _traffic);
        }
        _trafficAdmissionTransaction =
            new TrafficAdmissionTransaction(_traffic);
        _trafficScheduler =
            trafficScheduler ?? new SequentialTrafficScheduler();
        _trafficBatchShadowObserver = trafficBatchShadowObserver;
        _timeWindowLeaseValidator =
            _trafficScheduler as
                ITimeWindowLeaseReservationValidator;
        _leaseRoutingSignal =
            _trafficScheduler as ITimeWindowLeaseRoutingSignal;
        bool requiresDisjointActivePaths =
            _trafficScheduler is not
                IFleetPlanContentOwnershipPolicy ownershipPolicy
            || ownershipPolicy.RequiresDisjointActivePaths;
        _planOwnership = new FleetPlanOwnership(
            requiresDisjointActivePaths);
        _enforcePlanContentOwnership =
            _trafficScheduler is IFleetPlanContentOwnershipPolicy;
        _trafficSchedulerPolicyId =
            PolicyIdentityText.Describe(_trafficScheduler);
        _pathPlanner = pathPlanner ?? new AStarPathPlanner();
        string? pathPlannerAlgorithmId = _pathPlanner.AlgorithmId;
        ArgumentException.ThrowIfNullOrWhiteSpace(
            pathPlannerAlgorithmId,
            nameof(pathPlanner));
        if (pathPlannerAlgorithmId.Length > 256 ||
            pathPlannerAlgorithmId.Any(char.IsControl))
        {
            throw new ArgumentException(
                "路径规划端口的 AlgorithmId 不得超过 256 个字符且不得包含控制字符。",
                nameof(pathPlanner));
        }

        _pathPlannerAlgorithmId = pathPlannerAlgorithmId.Trim();
        if (!Enum.IsDefined(pathSmoothingMode))
        {
            throw new ArgumentOutOfRangeException(
                nameof(pathSmoothingMode),
                pathSmoothingMode,
                "路径平滑策略未定义。");
        }

        _pathSmoothingMode = pathSmoothingMode;
        _routePlanningCache = new RoutePlanningCache(
            _tuning.EnableRoutePlanningCache
                ? _tuning.RoutePlanningCacheCapacity
                : 0);

        _executionPlanner = executionPlanner ?? new DefaultPathExecutionPlanner();
        _executionPlannerPolicyId =
            PolicyIdentityText.Describe(_executionPlanner);
        _devicePortFactory = devicePortFactory ?? (robot => new SimulationDeviceAdapter(robot));
        _deadlockVictimPolicy =
            deadlockVictimPolicy ?? new ConfiguredDeadlockVictimPolicy();
        _deadlockVictimPolicyId =
            PolicyIdentityText.Describe(_deadlockVictimPolicy);
        _robotTaskPriority = robotTaskPriority ?? (_ => 0);
        _robotTaskPresence = robotTaskPresence ?? (_ => false);
        _executionPreparationFrontierPolicy = executionPreparationFrontierPolicy;
        _executionPreparationFrontierPolicyId =
            _executionPreparationFrontierPolicy is null
                ? nameof(FirstAwaitingExecutionFrontierPolicy)
                : PolicyIdentityText.Describe(
                    _executionPreparationFrontierPolicy);
        StepSeconds = stepSeconds;
    }

    /// <summary>当前生效的调度阈值。参数化后便于做阈值扫描与 A/B 对比。</summary>
    public FleetTuningOptions Tuning => _tuning;

    internal int PostRetreatBarrierStartCount { get; private set; }

    internal long TrafficBatchShadowObserverFailureCount =>
        _trafficBatchShadowObserverFailureCount;

    /// <summary>当前路径规划端口。替换它即可切换候选算法，无需修改仿真推进主循环。</summary>
    internal IPathPlanner PathPlanner => _pathPlanner;

    /// <summary>当前路径规划算法稳定标识。</summary>
    public string PathPlannerId => _pathPlanner.AlgorithmId;

    public bool EnablePathSmoothing =>
        _pathSmoothingMode != PathSmoothingMode.Off;

    public PathSmoothingMode PathSmoothingMode => _pathSmoothingMode;

    /// <summary>当前只读交通版本；可用于给外部影子预测绑定事实版本。</summary>
    public long CurrentTrafficRevision => _traffic.Revision;

    /// <summary>当前只读车队计划版本；安装计划后递增。</summary>
    public long CurrentPlanRevision => _planOwnership.PlanRevision;

    /// <summary>当前路径执行规划端口。替换它即可改变段拆分与动作生成，无需改推进主循环。</summary>
    internal IPathExecutionPlanner ExecutionPlanner => _executionPlanner;

    /// <summary>当前路径执行规划实现的稳定追溯标识。</summary>
    public string ExecutionPlannerPolicyId => _executionPlannerPolicyId;

    /// <summary>当前死锁受害者策略的稳定追溯标识。</summary>
    public string DeadlockVictimPolicyId =>
        _deadlockVictimPolicy is ConfiguredDeadlockVictimPolicy
            ? $"{_deadlockVictimPolicyId}(rule={VictimRule})"
            : _deadlockVictimPolicyId;

    /// <summary>当前路径准备前沿策略的稳定追溯标识。</summary>
    public string ExecutionPreparationFrontierPolicyId =>
        _executionPreparationFrontierPolicyId;

    /// <summary>仿真步长，单位秒。</summary>
    public double StepSeconds { get; }

    /// <summary>已推进步数。</summary>
    public long TickCount => _tickCount;

    /// <summary>累计仿真时间，单位秒。</summary>
    public double SimulatedSeconds => _simulatedSeconds;

    /// <summary>
    /// 仅在新建且尚未推进的车队上恢复任务仓库逻辑时钟与任务目标。
    /// </summary>
    /// <remarks>
    /// 所有机器人、执行意图和交通预约先完成只读校验，任何一项不满足都会在
    /// 修改时钟、目标或执行状态前拒绝。通过校验后只应用执行侧清理和目标安装，
    /// 不再调用可失败的交通换约。
    /// </remarks>
    internal void RestoreTaskRepositoryClockAndGoals(
        long tickCount,
        double simulatedSeconds,
        IReadOnlyList<(string RobotId, GridPosition Goal)> goals)
    {
        ArgumentNullException.ThrowIfNull(goals);
        if (_tickCount != 0 || _simulatedSeconds != 0.0)
        {
            throw new InvalidOperationException(
                "只能在尚未推进的新建车队上恢复任务仓库。");
        }

        if (tickCount < 0
            || !double.IsFinite(simulatedSeconds)
            || simulatedSeconds < 0.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(tickCount),
                "任务仓库恢复逻辑时钟包含非法值。");
        }

        var robotsById = _robots.ToDictionary(
            robot => robot.RobotId,
            StringComparer.Ordinal);
        var applications =
            new List<(RobotPlan Plan, AgvRobot Robot, GridPosition Goal)>(
                goals.Count);
        var targetedRobots = new HashSet<string>(StringComparer.Ordinal);
        foreach ((string robotId, GridPosition goal) in goals)
        {
            if (!IsValidRobotId(robotId)
                || !targetedRobots.Add(robotId)
                || !_map.IsWithinBounds(goal)
                || !_map.IsWalkable(goal)
                || !robotsById.TryGetValue(robotId, out AgvRobot? robot)
                || !_plans.TryGetValue(robotId, out RobotPlan? plan))
            {
                throw new ArgumentException(
                    "任务仓库包含未知、重复或不可通行的机器人恢复目标。",
                    nameof(goals));
            }

            applications.Add((
                plan,
                robot,
                goal));
        }

        foreach (AgvRobot robot in _robots)
        {
            RobotPlan plan = _plans[robot.RobotId];
            GridPosition currentCell = CellOf(TrackedPoseOf(robot))
                ?? throw new InvalidOperationException(
                    $"机器人 {robot.RobotId} 的位姿不能映射到有效地图格。");
            IReadOnlyList<GridPosition> held =
                _traffic.GetHeldCellsCopy(robot.RobotId)
                ?? throw new InvalidOperationException(
                    $"交通策略为机器人 {robot.RobotId} 返回了 null 持有格副本。");
            if (!robot.IsIdle
                || plan.State != DispatchState.Idle
                || plan.Execution.HasGoal
                || plan.Execution.HasActivePath
                || plan.Execution.HasManualForwardRun
                || plan.Execution.HasDeadlockRetreat
                || plan.Execution.TryGetExecutionOutcome(out _)
                || plan.Execution.TryGetWaiting(out _)
                || plan.Execution.TryGetBlockedCell(out _)
                || plan.Execution.TryGetManualDirectTarget(out _)
                || held.Count != 1
                || held[0] != currentCell
                || !string.Equals(
                    _traffic.Table.GetOwner(currentCell),
                    robot.RobotId,
                    StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"机器人 {robot.RobotId} 存在未结束的执行意图或非当前格预约，" +
                    "当前车队不是可恢复任务仓库的空现场。");
            }
        }

        foreach (var application in applications)
        {
            ApplyAutomaticGoalSideEffects(
                application.Plan,
                application.Robot,
                application.Goal,
                clearBlockedCellObservation: false);
        }

        _tickCount = tickCount;
        _fixedLaneDirectionRejectionCount = 0;
        _simulatedSeconds = simulatedSeconds;
    }

    /// <summary>
    /// 采集交通、自动/人工执行逻辑与仿真执行器现场。
    /// </summary>
    public FleetExecutionCheckpoint CaptureExecutionCheckpoint()
    {
        FleetSnapshot snapshot = GetSnapshot();
        var robots = new List<RobotExecutionCheckpoint>(
            snapshot.Robots.Count);
        foreach (AgvSnapshot robotSnapshot in snapshot.Robots
                     .OrderBy(robot => robot.RobotId, StringComparer.Ordinal))
        {
            AgvRobot robot = FindRobot(robotSnapshot.RobotId)
                ?? throw new InvalidOperationException(
                    $"未找到机器人 {robotSnapshot.RobotId}。");
            RobotPlan plan = _plans[robot.RobotId];
            GridPosition currentCell = robotSnapshot.ValidCell
                ?? throw new InvalidOperationException(
                    $"机器人 {robot.RobotId} 的位姿不能映射到有效地图格。");
            if (!IsRestorableExecutionState(plan.State))
            {
                throw new InvalidOperationException(
                    $"机器人 {robot.RobotId} 处于不可恢复的调度状态。");
            }

            PathExecutionCheckpoint execution =
                plan.Execution.CaptureCheckpoint(
                    currentCell);
            DeadlockRecoveryCheckpoint deadlock =
                plan.Deadlock.CaptureCheckpoint();
            RobotPhysicalCheckpoint physical =
                robot.CapturePhysicalCheckpoint();
            Pose2D trackedPose = TrackedPoseOf(robot);
            if (!PosesEqual(physical.Pose, trackedPose)
                || (physical.ActiveMotion != ActiveMotion.None
                    || physical.HasPendingCommand)
                    && !execution.HasActivePath
                    && execution.ManualDirectTarget is null
                    && execution.ManualForwardRun is null
                    && execution.DeadlockRetreat is null
                    && execution.ManualTurnStartRadians is null)
            {
                throw new InvalidOperationException(
                    $"机器人 {robot.RobotId} 的物理动作没有对应的可恢复执行意图。");
            }

            IRobotDevicePort port = plan.Execution.DevicePort
                ?? throw new InvalidOperationException(
                    $"机器人 {robot.RobotId} 没有设备端口。");
            if (port is not IRobotDevicePortCheckpoint checkpointPort)
            {
                throw new InvalidOperationException(
                    $"机器人 {robot.RobotId} 的设备端口不支持执行现场检查点。");
            }

            RobotDevicePortCheckpoint deviceCheckpoint =
                checkpointPort.CaptureCheckpoint();
            if (execution.WaitingSinceTick > snapshot.TickCount
                || execution.BlockedSinceTick > snapshot.TickCount
                || deadlock.DeadlockSinceTick > snapshot.TickCount)
            {
                throw new InvalidOperationException(
                    $"机器人 {robot.RobotId} 的等待或死锁计时晚于当前 tick。");
            }

            robots.Add(new RobotExecutionCheckpoint(
                robot.RobotId,
                currentCell,
                plan.State,
                deadlock,
                execution,
                physical,
                deviceCheckpoint));
        }

        if (_traffic is
            CompositeDynamicTrafficBatchProgressionTrafficPolicy
                compositeTraffic)
        {
            CompositeDynamicTrafficBatchProgressionPolicyCheckpoint
                compositeCheckpoint =
                    compositeTraffic.CaptureCompositeCheckpoint();
            return new FleetExecutionCheckpoint(
                snapshot.TickCount,
                snapshot.SimulatedSeconds,
                compositeCheckpoint.Traffic,
                Array.AsReadOnly(robots.ToArray()),
                (_trafficScheduler as ITimeWindowLeaseCheckpointPort)?
                    .CaptureCheckpoint(),
                CompositeDynamicTrafficBatchProgression:
                    compositeCheckpoint);
        }
        if (_traffic is not ITrafficPolicyCheckpoint checkpointTraffic)
        {
            throw new InvalidOperationException(
                $"交通策略 {TrafficPolicyId} 未实现检查点端口。");
        }

        return new FleetExecutionCheckpoint(
            snapshot.TickCount,
            snapshot.SimulatedSeconds,
            checkpointTraffic.CaptureCheckpoint(),
            Array.AsReadOnly(robots.ToArray()),
            (_trafficScheduler as ITimeWindowLeaseCheckpointPort)?
                .CaptureCheckpoint(),
            (_traffic as DynamicTrafficBatchProgressionTrafficPolicy)?
                .CaptureProgressionCheckpoint());
    }

    /// <summary>
    /// 在已恢复 TASK、机器人布局与逻辑时钟的新车队上应用执行检查点。
    /// </summary>
    /// <remarks>
    /// 所有机器人初始只持当前格。先原子恢复交通与机器人物理现场，再安装 EXEC
    /// 状态；候选现场的位姿、设备端口或手动/退让意图任一不一致时整批拒绝。
    /// </remarks>
    public void RestoreExecutionCheckpoint(
        FleetExecutionCheckpoint checkpoint)
    {
        ArgumentNullException.ThrowIfNull(checkpoint);
        if (checkpoint.TickCount != _tickCount
            || Math.Abs(
                checkpoint.SimulatedSeconds - _simulatedSeconds)
                > 1e-9
            || checkpoint.Robots.Count != _robots.Count)
        {
            throw new InvalidOperationException(
                "执行检查点的时间或机器人数与当前车队不一致。");
        }

        CompositeDynamicTrafficBatchProgressionTrafficPolicy?
            compositePolicy =
                _traffic as
                    CompositeDynamicTrafficBatchProgressionTrafficPolicy;
        ITrafficPolicyCheckpoint? checkpointTraffic =
            _traffic as ITrafficPolicyCheckpoint;
        if (compositePolicy is null
            && checkpointTraffic is null)
        {
            throw new InvalidOperationException(
                $"交通策略 {TrafficPolicyId} 未实现检查点端口。");
        }
        DynamicTrafficBatchProgressionTrafficPolicy? progressionPolicy =
            _traffic as DynamicTrafficBatchProgressionTrafficPolicy;
        bool hasComposite =
            checkpoint.CompositeDynamicTrafficBatchProgression
                is not null;
        if (hasComposite != (compositePolicy is not null)
            || !hasComposite
                && (checkpoint.DynamicTrafficBatchProgression is not null)
                    != (progressionPolicy is not null))
        {
            throw new InvalidOperationException(
                "执行检查点的动态批次策略现场与当前交通策略不匹配。");
        }

        var checkpointByRobot = checkpoint.Robots.ToDictionary(
            robot => robot.RobotId,
            StringComparer.Ordinal);
        Dictionary<string, TrafficReservationHold> trafficHoldByRobot =
            checkpoint.Traffic.Holds.ToDictionary(
                hold => hold.RobotId,
                StringComparer.Ordinal);
        Dictionary<string, TrafficWaitDependency> trafficWaitByRobot =
            checkpoint.Traffic.WaitFor.ToDictionary(
                dependency => dependency.WaitingRobotId,
                StringComparer.Ordinal);
        if (trafficHoldByRobot.Count != _robots.Count)
        {
            throw new InvalidOperationException(
                "交通检查点持有机器人数与当前车队不一致。");
        }

        foreach (AgvRobot robot in _robots)
        {
            if (!checkpointByRobot.TryGetValue(
                    robot.RobotId,
                    out RobotExecutionCheckpoint? checkpointRobot)
                || checkpointRobot is null
                || !IsRestorableExecutionState(
                    checkpointRobot.DispatchState))
            {
                throw new InvalidOperationException(
                    $"执行检查点缺少机器人 {robot.RobotId} 或包含不可恢复调度状态。");
            }

            RobotPlan plan = _plans[robot.RobotId];
            GridPosition currentCell = CellOf(TrackedPoseOf(robot))
                ?? throw new InvalidOperationException(
                    $"机器人 {robot.RobotId} 的位姿不能映射到有效地图格。");
            bool physicalMatches =
                checkpointRobot.Physical is null
                    ? checkpointRobot.Execution.SegmentPhase ==
                        PathExecutionSegmentPhase.Unrequested
                    : checkpointRobot.DevicePort is not null
                        && PosesEqual(
                            checkpointRobot.Physical.Pose,
                            TrackedPoseOf(robot))
                        && CellOf(checkpointRobot.Physical.Pose)
                            == checkpointRobot.CurrentCell
                        && string.Equals(
                            checkpointRobot.DevicePort.RobotId,
                            robot.RobotId,
                            StringComparison.Ordinal);
            if (!robot.IsIdle
                || !IsRestorableExecutionState(plan.State)
                || !IsHeldOnlyCell(robot.RobotId, currentCell)
                || checkpointRobot.CurrentCell != currentCell
                || !physicalMatches
                || !trafficHoldByRobot.TryGetValue(
                    robot.RobotId,
                    out TrafficReservationHold? trafficHold)
                || !trafficHold.Cells.Contains(currentCell))
            {
                throw new InvalidOperationException(
                    $"机器人 {robot.RobotId} 的当前现场不允许整批执行检查点恢复。");
            }

            bool hasTrafficWait =
                trafficWaitByRobot.TryGetValue(
                    robot.RobotId,
                    out TrafficWaitDependency? trafficWait);
            if (checkpointRobot.DispatchState == DispatchState.Waiting !=
                hasTrafficWait)
            {
                throw new InvalidOperationException(
                    $"机器人 {robot.RobotId} 的调度等待与交通等待边不一致。");
            }

            if (hasTrafficWait
                && checkpointRobot.Execution.WaitingForRobotId is { }
                    waitingFor
                && !trafficWait!.BlockingRobotIds.Contains(
                    waitingFor,
                    StringComparer.Ordinal))
            {
                throw new InvalidOperationException(
                    $"机器人 {robot.RobotId} 的等待归因不在交通等待边中。");
            }

            DeadlockRecoveryState.ValidateCheckpoint(
                checkpointRobot.DeadlockRecovery);
            if (checkpointRobot.DeadlockRecovery.DeadlockSinceTick
                > _tickCount)
            {
                throw new InvalidOperationException(
                    $"机器人 {robot.RobotId} 的死锁开始 tick 晚于当前 tick。");
            }

            plan.Execution.ValidateCheckpointRestore(
                checkpointRobot.Execution,
                currentCell,
                _tickCount);
        }

        if (compositePolicy is not null)
        {
            compositePolicy.RestoreCompositeCheckpoint(
                checkpoint.CompositeDynamicTrafficBatchProgression!);
        }
        else
        {
            DynamicTrafficBatchProgressionPolicyCheckpoint?
                progressionBeforeRestore =
                progressionPolicy?.CaptureProgressionCheckpoint();
            if (progressionPolicy is not null
                && checkpoint.DynamicTrafficBatchProgression
                    is { } progression)
            {
                // 批次策略可独立校验，且其Revision允许失败时恢复原现场；
                // TRAF Revision单调，不能先恢复TRAF后降级回滚。
                progressionPolicy.RestoreProgressionCheckpoint(
                    progression);
            }
            try
            {
                checkpointTraffic!.RestoreCheckpoint(
                    checkpoint.Traffic);
            }
            catch
            {
                if (progressionPolicy is not null
                    && progressionBeforeRestore is not null)
                {
                    progressionPolicy.RestoreProgressionCheckpoint(
                        progressionBeforeRestore);
                }
                throw;
            }
        }
        _observedEtaDelayTracker.Reset();
        _deadlockCycleRecoveryObservations.Clear();
        if (checkpoint.TimeWindowLeases is { } leaseCheckpoint)
        {
            if (_trafficScheduler is not
                ITimeWindowLeaseCheckpointPort leaseCheckpointPort)
            {
                throw new InvalidOperationException(
                    "执行检查点包含时间窗租约，但当前调度器不支持租约恢复。");
            }
            leaseCheckpointPort.RestoreCheckpoint(leaseCheckpoint);
        }
        else if (_trafficScheduler is ITrafficSchedulerReset resettable)
        {
            resettable.Reset();
        }
        foreach (AgvRobot robot in _robots)
        {
            RobotExecutionCheckpoint checkpointRobot =
                checkpointByRobot[robot.RobotId];
            RobotPlan plan = _plans[robot.RobotId];
            bool stopManualTurn =
                checkpointRobot.Execution.ManualTurnStartRadians is not null;
            if (checkpointRobot.Physical is { } physical
                && checkpointRobot.DevicePort is { } deviceCheckpoint)
            {
                if (stopManualTurn)
                {
                    robot.Stop();
                }
                else
                {
                    robot.RestorePhysicalCheckpoint(physical);
                }

                IRobotDevicePort port = plan.Execution.DevicePort
                    ?? throw new InvalidOperationException(
                        $"机器人 {robot.RobotId} 在恢复时缺少设备端口。");
                if (port is not IRobotDevicePortCheckpoint checkpointPort)
                {
                    throw new InvalidOperationException(
                        $"机器人 {robot.RobotId} 的设备端口不支持执行现场检查点。");
                }

                checkpointPort.RestoreCheckpoint(deviceCheckpoint);
            }

            GridPosition currentCell = CellOf(TrackedPoseOf(robot))
                ?? throw new InvalidOperationException(
                    $"机器人 {robot.RobotId} 的位姿不能映射到有效地图格。");
            plan.Execution.RestoreCheckpoint(
                checkpointRobot.Execution,
                currentCell,
                _tickCount);
            if (stopManualTurn)
            {
                plan.Execution.ClearManualTurnStart();
            }

            plan.Deadlock.RestoreCheckpoint(
                checkpointRobot.DeadlockRecovery);
            plan.SetDispatchState(
                stopManualTurn
                    ? DispatchState.Idle
                    : checkpointRobot.DispatchState);
        }
    }

    /// <summary>累计执行过的死锁退让动作次数，用于诊断与验收。</summary>
    public int DeadlockRecoveryCount => _deadlockRecoveryCount;

    /// <summary>
    /// 失败态被自动清除、重新投入调度的次数。
    /// </summary>
    /// <remarks>
    /// 与 <see cref="DeadlockRecoveryCount"/> 分开计：那个是「主动退让让路」，
    /// 这个是「自己卡死后重试」。混在一起看不出是哪条机制在起作用。
    /// 该值持续偏高说明阈值或退让判据仍有问题，值得单独排查。
    /// </remarks>
    public int DeadlockAutoRetryCount => _deadlockAutoRetryCount;

    /// <summary>累计进入执行失败收口的次数。</summary>
    public int ExecutionFailureCount => _executionFailureCount;

    /// <summary>累计消耗的执行失败自动重试次数。</summary>
    public int ExecutionRetryCount => _executionRetryCount;


    public int PreparedPathCount => _preparedPathCount;

    public int PreparedPathAcceptedCount => _preparedPathAcceptedCount;

    public int PreparedPathRejectedCount => _preparedPathRejectedCount;

    public int PlanContentCommitRejectedCount =>
        _planContentCommitRejectedCount;

    public int FrontierPathPlanningCount => _frontierPathPlanningCount;

    public int FrontierPathAcceptedCount => _frontierPathAcceptedCount;

    /// <summary>指定机器人是否被准备前沿策略选中。</summary>
    public bool IsSelectedForExecutionPreparation(string robotId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        if (FindRobot(robotId) is null)
        {
            return false;
        }

        if (_executionPreparationFrontierPolicy is null)
        {
            return _robots.Count > 0 &&
                   string.Equals(
                       _robots[0].RobotId,
                       robotId,
                       StringComparison.Ordinal);
        }

        var candidates = new List<ExecutionPreparationCandidate>();
        foreach (AgvRobot robot in _robots)
        {
            RobotPlan plan = _plans[robot.RobotId];
            bool isCandidate = !plan.Execution.HasActivePath &&
                               plan.Execution.HasGoal;
            if (!isCandidate &&
                !string.Equals(
                    robot.RobotId,
                    robotId,
                    StringComparison.Ordinal))
            {
                continue;
            }

            long waitingSince = plan.Execution.TryGetWaiting(
                out ExecutionWaitObservation waitingObservation)
                && waitingObservation.SinceTick >= 0
                ? waitingObservation.SinceTick
                : -1;
            candidates.Add(new ExecutionPreparationCandidate(
                robot.RobotId,
                Math.Max(0, _robots.FindIndex(candidate =>
                    string.Equals(
                        candidate.RobotId,
                        robot.RobotId,
                        StringComparison.Ordinal))),
                waitingSince >= 0 ? waitingSince : long.MaxValue,
                _robotTaskPriority(robot.RobotId)));
        }

        IReadOnlyList<ExecutionPreparationCandidate> candidateSnapshot =
            Array.AsReadOnly(candidates.ToArray());
        ExecutionPreparationFrontierRequestValidation.Validate(
            candidateSnapshot);
        ExecutionPreparationCandidate selected =
            _executionPreparationFrontierPolicy.SelectFrontier(
                candidateSnapshot);
        if (!candidateSnapshot.Contains(selected))
        {
            throw new InvalidOperationException(
                "路径准备前沿策略返回了请求候选之外的机器人。");
        }

        return string.Equals(
            selected.RobotId,
            robotId,
            StringComparison.Ordinal);
    }

    public IReadOnlyList<DeadlockCycleRecoveryObservation>
        CaptureDeadlockCycleRecoveryObservations() =>
        Array.AsReadOnly(
            _deadlockCycleRecoveryObservations.ToArray());

    public ObservedEtaDelayDiagnostics CaptureObservedEtaDelayDiagnostics() =>
        _observedEtaDelayTracker.CaptureDiagnostics();

    public bool TryTakeFixedLaneExemptionPending(
        string robotId,
        out FixedLanePendingExemptionObservation? observation)
    {
        if (_trafficScheduler is
            ITrafficSchedulingPendingExemptionSignal signals)
        {
            return signals.TryTakePendingExemption(
                robotId,
                out observation);
        }
        observation = null;
        return false;
    }

    /// <summary>读取累计运行指标。</summary>
    public FleetRuntimeMetrics GetRuntimeMetrics()
    {
        FixedLaneExemptionRuntimeSnapshot exemption =
            (_trafficScheduler as FixedLaneTrafficScheduler)
                ?.CaptureExemptionRuntimeSnapshot()
            ?? FixedLaneExemptionRuntimeSnapshot.Disabled;
        DynamicTrafficBatchProgressionTrafficPolicy? dynamicBatch =
            _traffic as DynamicTrafficBatchProgressionTrafficPolicy;
        CompositeDynamicTrafficBatchProgressionTrafficPolicy?
            compositeDynamicBatch =
                _traffic as
                    CompositeDynamicTrafficBatchProgressionTrafficPolicy;
        ReclaimableReservationWindowTrafficPolicy? reclaimable =
            _traffic as ReclaimableReservationWindowTrafficPolicy;
        PostPhysicalHandoffTrafficPolicy? handoff =
            _traffic as PostPhysicalHandoffTrafficPolicy;
        PostPhysicalPrefixReleaseTrafficPolicy? prefixRelease =
            _traffic as PostPhysicalPrefixReleaseTrafficPolicy;
        ObservedPrefixReclaimTrafficPolicy? observedReclaim =
            _traffic as ObservedPrefixReclaimTrafficPolicy;
        BlockedRequesterTailShrinkTrafficPolicy? blockedShrink =
            _traffic as BlockedRequesterTailShrinkTrafficPolicy
            ?? (dynamicBatch?.InnerPolicy as
                BlockedRequesterTailShrinkTrafficPolicy);
        return new(
            _tickCount,
            _simulatedSeconds,
            _totalDrivingDistanceMeters,
            _totalTurnDegrees,
            _waitingRobotTicks,
            _reservationRejectionCount,
            _pathPlanningCount,
            _totalPathPlanningMilliseconds,
            _deadlockRecoveryCount,
            _deadlockAutoRetryCount,
            _trafficAwarePlanningCount,
            _trafficAwarePlanningFallbackCount,
            _executionFailureCount,
            _executionRetryCount,
            _preparedPathCount,
            _preparedPathAcceptedCount,
            _preparedPathRejectedCount,
            _frontierPathPlanningCount,
            _frontierPathAcceptedCount,
            _eventReplanAttemptCount,
            _eventReplanSkippedUnchangedCount,
            _eventReplanInstalledCount,
            _eventReplanQualityRejectedCount,
            _trafficSchedulingDeferredCount,
            _trafficSchedulingDeferredRobotTicks,
            _trafficRouteCandidatePlanningCount,
            _trafficRouteAllocatedCount,
            _trafficRouteLoadBalancedCount,
            _maximumReservedPathCells,
            _deadlockRecoveryEpisodes.Capture(),
            _pathPlannerInvocationCount,
            _pathCacheHitCount,
            _pathCacheMissCount,
            _pathCacheInvalidatedEntryCount,
            _unchangedPathInstallSkippedCount,
            _routePlanningCache.Count,
            _observedDelayInformedWaitDecisionCount,
            _observedDelayInformedWaitTicks,
            exemption.PlannedCount,
            exemption.ActivationAttemptCount,
            exemption.GrantedCount,
            exemption.DeniedGrantCount,
            exemption.ReleasedGrantCount,
            exemption.DeferralCount,
            exemption.ActiveGrantCount,
            _fixedLaneExemptionMacroPlanningCount,
            _fixedLaneExemptionEligibilityRejectedCount,
            _fixedLaneExemptionCostRejectedCount,
            _fixedLaneExemptionCandidateAcceptedCount,
            _adaptiveReservationWindowResolvedCount,
            _adaptiveReservationWindowExtendedCount,
            _adaptiveReservationWindowMaxObservedCells,
            _rollingReservationExtensionAttemptCount,
            _rollingReservationExtensionGrantedCount,
            _demandAwareReservationWindowResolvedCount,
            _demandAwareReservationWindowExtendedCount,
            _demandAwareReservationWindowMaxObservedCells,
            dynamicBatch?.Contract.MemberCount
                ?? compositeDynamicBatch?.DomainMemberCount
                ?? 0,
            dynamicBatch?.ApprovedSegmentCount
                ?? compositeDynamicBatch?.ApprovedSegmentCount
                ?? 0,
            dynamicBatch?.BatchDeferralCount
                ?? compositeDynamicBatch?.BatchDeferralCount
                ?? 0,
            dynamicBatch?.ConfirmedProgressCount
                ?? compositeDynamicBatch?.ConfirmedProgressCount
                ?? 0,
            dynamicBatch?.RecoveryBypassCount
                ?? compositeDynamicBatch?.RecoveryBypassCount
                ?? 0,
            dynamicBatch?.IsEnabled
                ?? compositeDynamicBatch?.IsEnabled
                ?? false,
            dynamicBatch?.LastBatchDeferralReason
                ?? compositeDynamicBatch?.LastBatchDeferralReason,
            dynamicBatch?.RollbackApplied
                ?? compositeDynamicBatch?.RollbackApplied
                ?? false,
            dynamicBatch?.LastLifecycleReason
                ?? compositeDynamicBatch?.LastLifecycleReason,
            reclaimable?.ReclaimAttemptCount ?? 0,
            reclaimable?.ReclaimGrantedCount ?? 0,
            reclaimable?.ReclaimedCellCount ?? 0,
            reclaimable?.LastReclaimReason,
            _reclaimableReservationWindowResolvedCount,
            _reclaimableReservationWindowExtendedCount,
            _reclaimableReservationWindowMaxObservedCells,
            handoff?.DeferredRequestCount ?? 0,
            handoff?.CommitAttemptCount ?? 0,
            handoff?.CommitGrantedCount ?? 0,
            handoff?.ReleasedLeaderCellCount ?? 0,
            handoff?.LastOutcome,
            prefixRelease?.ReleasedPrefixCount ?? 0,
            prefixRelease?.ReleasedCellCount ?? 0,
            prefixRelease?.LastOutcome,
            observedReclaim?.ObservedPrefixCount ?? 0,
            observedReclaim?.CommitAttemptCount ?? 0,
            observedReclaim?.CommitGrantedCount ?? 0,
            observedReclaim?.ReleasedCellCount ?? 0,
            observedReclaim?.LastOutcome,
            _blockerFirstDispatchReorderedDecisionCount,
            dynamicBatch?.Contract.EntryClaimCount
                ?? compositeDynamicBatch?.EntryClaimCount
                ?? 0,
            dynamicBatch?.ReleasedOutsideCorridorPrefixCount
                ?? compositeDynamicBatch?
                    .ReleasedOutsideCorridorPrefixCount
                ?? 0,
            dynamicBatch?.ReleasedOutsideCorridorCellCount
                ?? compositeDynamicBatch?
                    .ReleasedOutsideCorridorCellCount
                ?? 0,
            dynamicBatch?.FrontHandoffAttemptCount
                ?? compositeDynamicBatch?.FrontHandoffAttemptCount
                ?? 0,
            dynamicBatch?.FrontHandoffGrantedCount
                ?? compositeDynamicBatch?.FrontHandoffGrantedCount
                ?? 0,
            blockedShrink?.ShrinkAttemptCount
                ?? compositeDynamicBatch?
                    .BlockedRequesterTailShrinkAttemptCount
                ?? 0,
            blockedShrink?.ShrinkGrantedCount
                ?? compositeDynamicBatch?
                    .BlockedRequesterTailShrunkCount
                ?? 0,
            blockedShrink?.ReleasedTailCellCount
                ?? compositeDynamicBatch?
                    .BlockedRequesterReleasedTailCellCount
                ?? 0,
            blockedShrink?.ShrinkSuppressedByEligibilityCount
                ?? compositeDynamicBatch?
                    .BlockedRequesterTailShrinkSuppressedCount
                ?? 0,
            _trafficDemandCommitments.Count,
            _trafficDemandCommitments.Values
                .SelectMany(cells => cells)
                .Distinct()
                .Count(),
            _taskRouteDemandCommitments?.PendingTaskCount ?? 0,
            _taskRouteDemandCommitments?.PlannedRouteCount ?? 0,
            _taskRouteDemandCommitments?.Cells.Count ?? 0,
            _taskRouteDemandCommitments?.IsComplete ?? false,
            _taskRouteDemandCommitments?.IsUsableAt(_tickCount) ?? false);
    }

    /// <summary>
    /// 死锁受害者选择规则。默认 <see cref="DeadlockVictimRule.LongestWaiting"/>。
    /// </summary>
    /// <remarks>
    /// 可写是为了做反向实验：换成 <see cref="DeadlockVictimRule.Random"/> 后，
    /// 同一场景的恢复结果不再可复现，单测里的确定性判据应当 FAIL。
    /// </remarks>
    public DeadlockVictimRule VictimRule
    {
        get => _victimRule;
        set
        {
            if (!Enum.IsDefined(value))
            {
                throw new ArgumentOutOfRangeException(
                    nameof(VictimRule),
                    value,
                    "未定义的死锁受害者选择规则。");
            }

            _victimRule = value;
        }
    }

    /// <summary>
    /// 随机源。仅在 <see cref="VictimRule"/> 为 <see cref="DeadlockVictimRule.Random"/> 时使用。
    /// </summary>
    /// <remarks>
    /// 必须由调用方按种子构造；不给就用确定性选择，绝不隐式引入不可复现行为。
    /// </remarks>
    internal Random? VictimRandom { get; set; }

    /// <summary>交通控制器，供测试与诊断读取。</summary>
    internal ITrafficPolicy Traffic => _traffic;

    /// <summary>当前交通策略稳定标识。</summary>
    public string TrafficPolicyId => TrafficPolicyIdentity.Describe(_traffic);

    /// <summary>当前全局交通调度策略稳定标识。</summary>
    public string TrafficSchedulerPolicyId => _trafficSchedulerPolicyId;

    public string? TrafficLayoutFingerprint =>
        (_trafficScheduler as ITrafficLayoutIdentity)?
            .TrafficLayoutFingerprint;

    public long FixedLaneDirectionRejectionCount =>
        _fixedLaneDirectionRejectionCount;

    /// <summary>当前死锁受害者选择策略。</summary>
    internal IDeadlockVictimPolicy DeadlockVictimPolicy =>
        _deadlockVictimPolicy;

    /// <summary>
    /// 当前全部机器人的只读列表。
    /// </summary>
    /// <remarks>
    /// 仅供**直接下发硬件指令**的入口使用（键盘控制、测试）。
    /// 正常调度不应绕过 <see cref="SetGoal"/> 自己碰机器人，否则预约就不成立。
    /// </remarks>
    internal IReadOnlyList<AgvRobot> Robots => _robotsView;

    /// <summary>当前车队规模。</summary>
    public int RobotCount => _robots.Count;

    /// <summary>判断机器人编号是否属于当前车队。</summary>
    public bool ContainsRobot(string robotId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        return _robots.Any(robot =>
            string.Equals(robot.RobotId, robotId, StringComparison.Ordinal));
    }

    /// <summary>复制按编号排序的机器人标识快照。</summary>
    public IReadOnlyList<string> CaptureRobotIds() =>
        Array.AsReadOnly(_robots
            .Select(robot => robot.RobotId)
            .Order(StringComparer.Ordinal)
            .ToArray());

    /// <summary>复制按编号排序的机器人运动配置快照。</summary>
    public IReadOnlyList<RobotMotionConfigurationSnapshot>
        CaptureRobotMotionConfigurations() =>
        Array.AsReadOnly(_robots
            .OrderBy(robot => robot.RobotId, StringComparer.Ordinal)
            .Select(robot => new RobotMotionConfigurationSnapshot(
                robot.RobotId,
                robot.LinearMotion.MaxSpeedMps,
                robot.LinearMotion.AccelerationMps2,
                robot.Rotation.AngularSpeedDegPerSec))
            .ToArray());

    /// <summary>操作层机器人注册表。编号与推算位姿以本表为准。</summary>
    internal IReadOnlyCollection<RobotTrack> Tracks => _tracks.Values;

    /// <summary>读取指定机器人的设备端口；当前生产实现为仿真适配器。</summary>
    internal IRobotDevicePort GetDevicePort(string robotId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        if (_plans.TryGetValue(robotId, out RobotPlan? plan) &&
            plan.Execution.DevicePort is { } port)
        {
            return port;
        }

        throw new ArgumentException($"未找到机器人 {robotId}。", nameof(robotId));
    }

    /// <summary>读取某机器人的操作层推算位姿。</summary>
    public Pose2D GetTrackedPose(string robotId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        return _tracks.TryGetValue(robotId, out RobotTrack? track)
            ? track.TrackedPose
            : throw new ArgumentException($"未找到机器人 {robotId}。", nameof(robotId));
    }

#if DEBUG
    /// <summary>仅用于 Debug 不变量故障烟测，令两台机器人共享跟踪位姿。</summary>
    public void CollapseTrackedPosesForDebug()
    {
        RobotTrack[] tracks = _tracks.Values
            .OrderBy(track => track.RobotId, StringComparer.Ordinal)
            .Take(2)
            .ToArray();
        if (tracks.Length == 2)
        {
            tracks[1].SetTrackedPoseForDebug(tracks[0].TrackedPose);
        }
    }
#endif

    /// <summary>尝试读取操作层推算位姿，找不到机器人时返回 false。</summary>
    public bool TryGetTrackedPose(string robotId, out Pose2D pose)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);

        if (_tracks.TryGetValue(robotId, out RobotTrack? track))
        {
            pose = track.TrackedPose;
            return true;
        }

        pose = default;
        return false;
    }

    /// <summary>
    /// 只读估算空闲机器人到目标格的交通感知行驶时间，供 TASK 分配策略比较候选车辆。
    /// </summary>
    /// <remarks>
    /// 估算只生成候选路线，不安装路径、不预约交通格、不推进指标，也不改变机器人状态。
    /// 无可达路径时返回正无穷，分配策略应把该候选排到最后。
    /// </remarks>
    public double EstimateTrafficAwareTravelSeconds(
        string robotId,
        GridPosition goal)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        if (!_map.IsWalkable(goal))
        {
            return double.PositiveInfinity;
        }

        AgvRobot? robot = FindRobot(robotId);
        if (robot is null ||
            CellOf(TrackedPoseOf(robot)) is not { } start)
        {
            return double.PositiveInfinity;
        }

        var request = new PathPlanningRequest(
            _map,
            start,
            goal,
            InitialHeadingRadians:
                TrackedPoseOf(robot).ThetaRadians,
            CellPenalties:
                CreateTrafficRouteGuidancePenalties(start, goal),
            Motion: new PathMotionParameters(
                robot.LinearMotion.MaxSpeedMps,
                robot.LinearMotion.AccelerationMps2,
                robot.Rotation.AngularSpeedDegPerSec),
            ForbiddenTransitions:
                (_trafficScheduler as
                    ITrafficSchedulingTransitionGuidance)?
                    .CreateForbiddenTransitions());
        if (!_tuning.TrafficAwarePlanning)
        {
            PathResult plain = PlanWithPathPort(request);
            return plain.Success
                ? plain.EstimatedTravelSeconds ??
                    double.PositiveInfinity
                : double.PositiveInfinity;
        }

        TrafficPlanningContext context =
            CollectTrafficPlanningContext(robotId);
        bool useHardBlockers =
            _tuning.UseHardTrafficBlockers &&
            context.BlockedCells.Count <=
                _tuning.MaxHardTrafficBlockerCells;
        PathPlanningRequest awareRequest = request with
        {
            BlockedCells = useHardBlockers
                ? context.BlockedCells.ToFrozenSet()
                : null,
            CellPenalties =
                context.CellPenalties.ToFrozenDictionary(),
        };
        PathResult result = PlanWithPathPort(awareRequest);
        if (!result.Success &&
            useHardBlockers &&
            context.BlockedCells.Count > 0)
        {
            result = PlanWithPathPort(
                awareRequest with { BlockedCells = null });
        }

        return result.Success
            ? result.EstimatedTravelSeconds ??
                double.PositiveInfinity
            : double.PositiveInfinity;
    }

    private Pose2D TrackedPoseOf(AgvRobot robot) =>
        _tracks[robot.RobotId].TrackedPose;

    /// <summary>立即停止全部机器人：清空指令槽并丢弃目标。</summary>
    public void StopAll()
    {
        InvalidateRoutePlanningCache();
        if (_trafficScheduler is ITrafficSchedulerReset resetScheduler)
        {
            resetScheduler.Reset();
        }
        _deadlockCycleRecoveryObservations.Clear();
        _observedEtaDelayTracker.Reset();
        foreach (AgvRobot robot in _robots)
        {
            RobotPlan plan = _plans[robot.RobotId];
            _deadlockRecoveryEpisodes.Abort(
                robot.RobotId,
                _tickCount);
            plan.Execution.CancelForFleetStop(
                robot.RobotId,
                _traffic,
                "stop-all",
                CellOf(TrackedPoseOf(robot)),
                _tickCount);
            robot.Stop();
            plan.SetDispatchState(DispatchState.Idle);
            plan.Deadlock.ResetForNewContext();
        }
    }

    /// <summary>
    /// 下发一条**手动**硬件指令（键盘控制等），但必须经过交通仲裁。
    /// </summary>
    /// <param name="robotId">目标机器人。</param>
    /// <param name="command">硬件指令。</param>
    /// <returns>是否真的下发。<c>false</c> 表示被交通层挡下，机器人原地不动。</returns>
    /// <remarks>
    /// <para>
    /// **为什么不能直接调 <see cref="AgvRobot.PutCommand"/>**：那条路径没有任何仲裁，
    /// 命令会原样落到机器人身上。实测两车相距一格时连按两次前进，
    /// 中心距从 1.10 m 一路压到 0.248 m 并判定为同一格 ——
    /// 界面上就是一台车从另一台上碾过去。
    /// </para>
    /// <para>
    /// 仲裁口径与自动调度**完全一致**，不允许手动通道另立一套：先算出这一步会进入哪一格，
    /// 再把「脚下格 + 目标格」作为一段向 <see cref="TrafficController.TryReserve"/> 申请。
    /// 目标格被别人占着就拒绝，与自动调度时「等下一格空出来」是同一个判定，
    /// 只是手动模式下没有重试循环，直接把拒绝返回给调用方。
    /// </para>
    /// <para>
    /// 转向不需要仲裁：原地转向不改变占据的格。但转向会清掉调度计划里的段状态，
    /// 因此手动介入后必须把计划重置为「无目标」，否则调度器会拿旧路径继续下发指令，
    /// 与手动操作互相覆盖。
    /// </para>
    /// </remarks>
    public bool PutManualCommand(string robotId, RobotCommand command) =>
        TryPutManualCommand(robotId, command).IsAccepted;

    /// <summary>
    /// 下发一条**手动**硬件指令，并返回被谁挡住。
    /// </summary>
    /// <param name="blockingRobotId">被挡时给出阻挡者编号；通过或不是位移指令时为 null。</param>
    /// <remarks>
    /// 手动通道需要知道「被谁挡住」才能给用户一句有意义的提示。
    /// 但不能把这条信息存进调度状态机——否则看门狗会把它当成永久阻塞。详见下方注解。
    /// </remarks>
    public bool PutManualCommand(string robotId, RobotCommand command, out string? blockingRobotId)
    {
        ManualCommandExecutionResult result =
            TryPutManualCommand(robotId, command);
        blockingRobotId = result.BlockingRobotId;
        return result.IsAccepted;
    }

    /// <summary>下发 Move/Turn 并返回稳定受理或拒绝结果。</summary>
    public ManualCommandExecutionResult TryPutManualCommand(
        string robotId,
        RobotCommand command)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        ArgumentNullException.ThrowIfNull(command);
        if (command is not (RobotCommand.Move or RobotCommand.Turn))
        {
            throw new ArgumentException(
                "手动通道只接受 Move 或 Turn 指令。",
                nameof(command));
        }

        InvalidateRoutePlanningCache();
        AgvRobot robot = FindRobot(robotId)
            ?? throw new ArgumentException($"未找到机器人 {robotId}。", nameof(robotId));

        RobotPlan plan = _plans[robotId];

        // 失败态的车不参与调度，也不接受手动指令：它已经停机并只占着脚下这一格，
        // 让它动起来会让「已判停」这个状态名不副实。
        if (plan.State is
            DispatchState.DeadlockRecoveryFailed or
            DispatchState.ExecutionFailed)
        {
            return ManualCommandExecutionResult.Rejected(
                "MANUAL_ROBOT_UNAVAILABLE",
                $"机器人 {robotId} 当前处于 {plan.State}，不接受手动命令。");
        }

        if (CellOf(TrackedPoseOf(robot)) is not { } currentCell)
        {
            return ManualCommandExecutionResult.Rejected(
                "MANUAL_POSE_INVALID",
                $"机器人 {robotId} 当前位姿不在有效地图格内。");
        }

        // 手动接管：放弃原目标与路径，避免调度器与手动操作各下发一半。
        ClearPlanForManualTakeover(robot.RobotId, plan);

        if (command is RobotCommand.Move move)
        {
            if (!plan.Execution.TryReserveManualStep(
                    robot.RobotId,
                    TrackedPoseOf(robot),
                    currentCell,
                    move.DistanceMeters,
                    _traffic,
                    out string? blocker))
            {
                // 被挡时只把「谁挡住」写进 EXEC 的等待归因供界面一行提示，
                // 但**不**写 EXEC 的 BlockedCell / BlockedSinceTick。两类记录区别很具体：
                //
                //   WaitingFor  —— 一次性事实，给人和日志看；
                //   BlockedCell —— 看门狗计时的锤点。写下它，1200 tick 后同一格仍未变，
                //                   车就被判为「永久故障」停机，而用户只是按了一下被挡的键。
                //
                // 等待关系（Wait-For 边）也不写：手动通道没有重试循环，
                // 「正在等」这个状态不存在，写进去会让死锁环把人工操作当成一环。
                plan.Execution.RecordManualForwardBlocked(blocker);
                plan.SetDispatchState(DispatchState.Waiting);
                return ManualCommandExecutionResult.Rejected(
                    blocker is null
                        ? "MANUAL_PATH_BLOCKED"
                        : "MANUAL_BLOCKED_BY_ROBOT",
                    blocker is null
                        ? "前方格不可通行或已被占用。"
                        : $"前方格被机器人 {blocker} 占用。",
                    blocker);
            }

            DeviceCommandResult result = plan.Execution.SubmitCommand(command);
            if (!result.IsAccepted)
            {
                RejectManualCommand(robot, plan, result);
                string code = DeviceFailureCodes.From(result.Acceptance);
                return ManualCommandExecutionResult.Rejected(
                    code,
                    string.IsNullOrWhiteSpace(result.Reason)
                        ? code
                        : result.Reason);
            }

            plan.SetDispatchState(DispatchState.Executing);
            return ManualCommandExecutionResult.Accepted;
        }

        // 转向：只保留脚下这一格。
        RequireCurrentCellReservation(
            robotId,
            currentCell,
            "手动转向");
        DeviceCommandResult turnResult = plan.Execution.SubmitCommand(command);
        if (!turnResult.IsAccepted)
        {
            RejectManualCommand(robot, plan, turnResult);
            string code = DeviceFailureCodes.From(turnResult.Acceptance);
            return ManualCommandExecutionResult.Rejected(
                code,
                string.IsNullOrWhiteSpace(turnResult.Reason)
                    ? code
                    : turnResult.Reason);
        }

        plan.SetDispatchState(DispatchState.Idle);
        return ManualCommandExecutionResult.Accepted;
    }

    /// <summary>
    /// 手动接管时清空调度计划里的一切「意图」：目标、路径、路径游标、等待、退让、人工直连目标。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 提成一处是因为此前有九处各写一遍，字段清单一旦分叉就会漏。已经漏过一次：
    /// <see cref="PathExecutionState.ManualDirectTarget"/> 在手动接管时没被清，
    /// 于是「先人工直连、再按 W」会留下一个过期的直连目标，
    /// 切换目的地后车会朝那个旧点开过去。
    /// </para>
    /// <para>
    /// 只清意图，不动预约、不动位姿、不动机器人：这三项由调用方按自己的语义处置
    ///（手动转向要保留脚下格、手动前进要重新扫格、切换自动要释放旧路线）。
    /// </para>
    /// </remarks>
    private void ClearPlanForManualTakeover(
        string robotId,
        RobotPlan plan)
    {
        (_traffic as IDynamicTrafficBatchProgressionRecoveryPort)
            ?.SuspendForRecovery(robotId);
        plan.Execution.ResetForManualTakeover();
        _planOwnership.ClearRobot(robotId);
        _deadlockRecoveryEpisodes.Abort(robotId, _tickCount);
        plan.Deadlock.ResetForNewContext();
    }

    /// <summary>
    /// 加入一台机器人。编号重复、起始位姿在地图外、起始格已被占均抛异常。
    /// </summary>
    /// <remarks>
    /// **起始格冲突必须显式失败**。旧实现丢弃了 <see cref="TrafficController.TryReserve"/> 的返回值，
    /// 于是「加车到别人脚下」会静默成功，两台车同格且无任何报错——运行期加车时这几乎必然发生，
    /// 因为界面选格是独立于占用表做的。
    /// </remarks>
    public void AddRobot(AgvRobot robot)
    {
        ArgumentNullException.ThrowIfNull(robot);

        if (_robots.Any(r => r.RobotId == robot.RobotId))
        {
            throw new ArgumentException($"机器人编号 {robot.RobotId} 已存在。", nameof(robot));
        }

        GridPosition? startCell = CellOf(robot.Pose);
        if (startCell is not { } cell)
        {
            throw new ArgumentException(
                $"机器人 {robot.RobotId} 的起始位姿在地图范围之外（{robot.Pose.XMeters:0.###}, {robot.Pose.YMeters:0.###}）。",
                nameof(robot));
        }

        if (!_map.IsWalkable(cell))
        {
            throw new ArgumentException(
                $"机器人 {robot.RobotId} 的起始格 " +
                $"{cell.Row}行{cell.Column}列 不可通行。",
                nameof(robot));
        }

        if (!_traffic.Table.IsFree(cell))
        {
            throw new ArgumentException(
                $"机器人 {robot.RobotId} 的起始格 {cell.Row}行{cell.Column}列 已被 {_traffic.Table.GetOwner(cell)} 占用。",
                nameof(robot));
        }

        IRobotDevicePort? devicePort = null;
        bool reservationAcquired = false;
        try
        {
            devicePort = _devicePortFactory(robot)
                ?? throw new InvalidOperationException(
                    $"机器人 {robot.RobotId} 的设备端口工厂返回 null。");
            if (!string.Equals(
                    devicePort.RobotId,
                    robot.RobotId,
                    StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"设备端口编号 {devicePort.RobotId} 与机器人 {robot.RobotId} 不一致。");
            }

            var track = new RobotTrack(robot.RobotId, robot, robot.Pose);
            var plan = new RobotPlan(
                _map,
                _executionPlanner,
                devicePort,
                _timeWindowLeaseValidator);

            // 初始格立即占住：否则开局那一瞬间别的车可以「合法」挤进同一格。
            RequireCurrentCellReservation(
                robot.RobotId,
                cell,
                "新增机器人");
            reservationAcquired = true;

            _robots.Add(robot);
            _tracks[robot.RobotId] = track;
            _plans[robot.RobotId] = plan;
        }
        catch (Exception failure)
        {
            var cleanupFailures = new List<Exception>();
            _robots.Remove(robot);
            _tracks.Remove(robot.RobotId);
            _plans.Remove(robot.RobotId);
            if (reservationAcquired)
            {
                try
                {
                    if (!_traffic.Release(robot.RobotId))
                    {
                        cleanupFailures.Add(new InvalidOperationException(
                            $"交通策略未能释放在回滚中移除的机器人 " +
                            $"{robot.RobotId} 的预约。"));
                    }
                }
                catch (Exception cleanupFailure)
                {
                    cleanupFailures.Add(cleanupFailure);
                }
            }

            TryReleaseDevicePort(
                devicePort,
                robot.RobotId,
                "新增机器人回滚时",
                cleanupFailures);

            if (cleanupFailures.Count > 0)
            {
                throw new AggregateException(
                    "新增机器人提交失败且清理未完全成功。",
                    new[] { failure }.Concat(cleanupFailures));
            }

            throw;
        }
    }

    /// <summary>某格当前是否有机器人占着。供界面选空位加车使用。</summary>
    public bool IsCellOccupied(GridPosition cell) => !_traffic.Table.IsFree(cell);

    /// <summary>
    /// 人工直连导航：让车沿当前朝向直接开向目标点，**不走逐格路径**。
    /// </summary>
    /// <param name="robotId">目标机器人。</param>
    /// <param name="targetCell">人工指定的目的格。实际开向该格的格心。</param>
    /// <param name="blockedReason">被拒绝时给出原因；成功时为空。</param>
    /// <returns>成功开始直连返回 true。</returns>
    /// <remarks>
    /// <para>
    /// **用途只有一个：人工快速复位。** 典型场景是某台车卡在路中间、或需要迅速把它
    /// 摆到另一处让出通道。自动调度**从不**调用这个方法，它仍然逐格走 A* 路径。
    /// </para>
    /// <para>
    /// **为什么不做完整几何碰撞检测，而是要求全程通畅**：本仿真的占用粒度只有「格」，
    /// 没有车体半径与足迹。斜向长距离直连会从格与格的缝隙里穿过去，
    /// 若沿途有别的车或障碍，「碰撞」就无从判定。因此这里的规则是：
    /// **从当前位置到目标点的直线所扫过的所有格，必须全部可通行且无人占用**，
    /// 否则整条直连被拒绝。宁可拒绝，也不要造出一条看着像穿模的运动。
    /// </para>
    /// <para>
    /// **沿途格会被独占预约**：不只检查、还要预约，否则另一台车能在本车穿越途中
    /// 开进被扫过的格，检查时成立的前提在行驶中失效（TOCTOU）。
    /// 到达后预约自动收缩到落点那一格，交还给普通调度。
    /// </para>
    /// <para>
    /// **与死锁检测隔离**：不写等待关系（<c>recordWaitRelation: false</c>），
    /// 被拒也不进等待图——人工通道没有重试循环，写进去会让死锁环把人工操作当成一环。
    /// </para>
    /// </remarks>
    public bool StartManualDirectMove(
        string robotId,
        GridPosition targetCell,
        out string? blockedReason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        blockedReason = null;

        AgvRobot robot = FindRobot(robotId)
            ?? throw new ArgumentException($"未找到机器人 {robotId}。", nameof(robotId));

        RobotPlan plan = _plans[robotId];

        if (!_map.IsWalkable(targetCell))
        {
            blockedReason = $"目标格 {targetCell.Row}行{targetCell.Column}列 不可通行";
            return false;
        }

        (_traffic as IDynamicTrafficBatchProgressionRecoveryPort)
            ?.SuspendForRecovery(robotId);

        // 自动调度或已有直连中的车都可以改派。先从当前真实位姿扫描并原子换约；
        // 只有新目标确实可执行时才停车并替换旧计划。拒绝命令不得无故打断旧运动。
        if (!plan.Execution.TryReserveManualDirectMove(
                robotId,
                TrackedPoseOf(robot),
                targetCell,
                _traffic,
                out WorldPosition target,
                out blockedReason))
        {
            return false;
        }

        if (!robot.IsIdle)
        {
            robot.Stop();
        }

        // 放弃自动调度与人工计划的一切：目标、路径、等待关系、退让状态、旧的直连目标。
        // 不清的话调度器会拿旧路径继续下发，与直连指令互相覆盖。
        ClearPlanForManualTakeover(robot.RobotId, plan);

        plan.SetDispatchState(DispatchState.ManualDirect);
        plan.Execution.BeginManualDirect(target);

        return true;
    }

    /// <summary>
    /// 推进人工直连导航：朝目标点转向、直线推进、到达后交还调度。
    /// </summary>
    /// <param name="robot">机器人。</param>
    /// <param name="plan">调度计划。</param>
    /// <returns>仍在直连中返回 true（本 tick 已占用，不再进自动调度）。</returns>
    /// <remarks>
    /// <para>
    /// **推进方式**：先转到目标方向，再按剩余距离下发一条位移。若目标方向与当前朝向
    /// 差异很大，位移量按**朝向轴上的投影**取——与自动段同一口径，
    /// 避免"车头没对准却硬走一条斜边"造成超程。
    /// </para>
    /// <para>
    /// **到达判定**：剩余距离小于半格即视为到达。不要求精确落到格心：
    /// 直连的语义就是「开到这附近」，落到格心反而会多走一段。
    /// 到达后把预约收缩到落点那格，状态交还给 Idle，下一 tick 由自动调度接手。
    /// </para>
    /// </remarks>
    private bool AdvanceManualDirect(AgvRobot robot, RobotPlan plan)
    {
        if (!plan.Execution.TryGetManualDirectTarget(out WorldPosition target))
        {
            // 目标丢失（例如被 StopAll 清过）：直接退出直连。
            plan.SetDispatchState(DispatchState.Idle);
            return false;
        }

        Pose2D trackedPose = TrackedPoseOf(robot);
        if (CellOf(trackedPose) is null)
        {
            FailExecution(
                robot,
                plan,
                PathExecutionController.InvalidPoseFailureCode,
                $"机器人 {robot.RobotId} 的人工直连位姿无法映射到有效地图格。");
            return false;
        }

        double offsetX = target.XMeters - trackedPose.XMeters;
        double offsetY = target.YMeters - trackedPose.YMeters;
        double remaining = Math.Sqrt((offsetX * offsetX) + (offsetY * offsetY));

        // 到达：半格以内就算到了。见方法注释。
        if (remaining <= _map.CellSizeMeters * 0.5)
        {
            ArriveFromManualDirect(robot, plan);
            return false;
        }

        // 指令还在执行：什么都不做，等它完成。与自动调度同一纪律。
        if (!robot.IsIdle)
        {
            return true;
        }

        double desired = Math.Atan2(offsetY, offsetX);
        double turnDegrees = Pose2D.ShortestDeltaRadians(
            trackedPose.ThetaRadians,
            desired) * 180.0 / Math.PI;

        // 朝向未对准：先转。这一步不移动，所以下一 tick 会重新进来。
        if (Math.Abs(turnDegrees) > 1.0)
        {
            return TrySubmitExecutionCommand(
                robot,
                plan,
                new RobotCommand.Turn(turnDegrees));
        }

        // 朝向已对准：位移取朝向轴上的投影。
        (double dirX, double dirY) = trackedPose.Direction;
        double distance = Math.Max(0.0, (offsetX * dirX) + (offsetY * dirY));

        if (distance <= 1e-6)
        {
            // 投影为零：说明朝向虽已"对准"但实际垂直（浮点边界情形）。
            // 直接按到达处理，避免原地空转。
            ArriveFromManualDirect(robot, plan);
            return false;
        }

        return TrySubmitExecutionCommand(
            robot,
            plan,
            new RobotCommand.Move(distance));
    }

    /// <summary>直连到达：把预约收缩到落点格，状态交还给普通调度。</summary>
    private void ArriveFromManualDirect(AgvRobot robot, RobotPlan plan)
    {
        if (plan.Execution.CompleteManualDirectArrival(
                robot.RobotId,
                _traffic,
                CellOf(TrackedPoseOf(robot)),
                _tickCount))
        {
            plan.SetDispatchState(DispatchState.Idle);
        }
    }

    /// <summary>
    /// 判断当前朝向能否手动前进，并给出「车头落在格方向的偏差角」供界面提示。
    /// </summary>
    /// <param name="robotId">目标机器人。</param>
    /// <param name="suggestedTurnDegrees">
    /// 车头偏离最近格方向的角度，单位度，正值为顺时针。已对齐时为 0。
    /// </param>
    /// <returns>朝向已在 8 个格方向之一（容差约 1.2°）内返回 true。</returns>
    /// <remarks>
    /// <para>
    /// **它不再决定「能不能前进」**：手动前进沿任意朝向都成立（见 <see cref="PutManualForwardRun(string,double,out double)"/>）。
    /// 保留它只为一件事：界面可以在车头悬在 22° 这种角度时提示「再转 22° 可走正交路径」，
    /// 因为正交朝向在栅格地图上仍然更好读、更容易预判会经过哪些格。
    /// </para>
    /// <para>
    /// 这也是「45°/15° 只是输入策略、不是机器人能力上限」在 API 层的体现：
    /// 对齐是一个**建议**，而不是一道门禁。
    /// </para>
    /// </remarks>
    public bool IsManualHeadingAligned(string robotId, out double suggestedTurnDegrees)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        suggestedTurnDegrees = 0.0;

        AgvRobot robot = FindRobot(robotId)
            ?? throw new ArgumentException($"未找到机器人 {robotId}。", nameof(robotId));

        (double dirX, double dirY) = TrackedPoseOf(robot).Direction;

        if (TryResolveStep(dirX, dirY, out _, out _, out _))
        {
            return true;
        }

        // 找最近的 45° 倍数，返回带符号的最短差值。
        double degrees = Math.Atan2(dirY, dirX) * 180.0 / Math.PI;
        double snapped = Math.Round(degrees / 45.0) * 45.0;

        suggestedTurnDegrees = Pose2D.ShortestDeltaRadians(
            degrees * Math.PI / 180.0,
            snapped * Math.PI / 180.0) * 180.0 / Math.PI;

        return false;
    }

    /// <summary>
    /// 移除一台机器人：停机、释放预约、从车队与计划表里删除。
    /// </summary>
    /// <returns>确实移除了返回 true；编号不存在返回 false。</returns>
    /// <remarks>
    /// <para>
    /// **不要用「停机后留着」代替移除**：留下的车仍占着脚下那一格，而调度器仍把它
    /// 当成可派车的对象，表现为「已撤走的车还在接活」。
    /// </para>
    /// <para>
    /// 业务层（任务）必须先放手再调用这里：本类不知道任务的存在，删掉一台仍在执行任务的
    /// 车会让那个任务永远停在「已派车」状态。这条约束由
    /// <see cref="Dispatch.SortingDispatcher.ReleaseRobot"/> 侧保证。
    /// </para>
    /// <para>
    /// 资源型设备端口在核心登记删除后释放。若释放失败，机器人已确实移除，
    /// 端口引用进入待释放队列，异常会明确说明这一点，供宿主进入可观察故障
    /// 并在后续整场景释放时重试，而不是把半清理说成成功或丢失端口所有权。
    /// </para>
    /// </remarks>
    public bool RemoveRobot(string robotId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);

        AgvRobot? robot = FindRobot(robotId);
        if (robot is null)
        {
            return false;
        }

        robot.Stop();
        _deadlockRecoveryEpisodes.Abort(robotId, _tickCount);
        ReleaseTraffic(robotId, "移除机器人");

        IRobotDevicePort? devicePort = _plans[robotId].Execution.DevicePort;
        _robots.Remove(robot);
        _tracks.Remove(robotId);
        _plans.Remove(robotId);
        _planOwnership.ClearRobot(robotId);
        var releaseFailures = new List<Exception>();
        TryReleaseDevicePort(
            devicePort,
            robotId,
            "从车队移除后",
            releaseFailures);
        if (releaseFailures.Count > 0)
        {
            throw new InvalidOperationException(
                "DEVICE_PORT_RELEASE_FAILED: 机器人 " +
                $"{robotId} 已从车队移除，但设备端口释放失败。",
                releaseFailures.Count == 1
                    ? releaseFailures[0]
                    : new AggregateException(releaseFailures));
        }

        return true;
    }

    private static void DisposeDevicePort(IRobotDevicePort? devicePort)
    {
        if (devicePort is IDisposable disposable)
        {
            disposable.Dispose();
        }
    }

    /// <summary>
    /// 撤销车队中全部剩余机器人端口。成功后的重复调用无副作用；
    /// 部分端口释放失败时抛出聚合异常，并允许后续调用再次收敛。
    /// </summary>
    public void Dispose()
    {
        (string RobotId, IRobotDevicePort Port)[] ports;
        lock (_lifecycleGate)
        {
            while (_disposeInProgress)
            {
                Monitor.Wait(_lifecycleGate);
            }

            if (_disposed)
            {
                return;
            }

            _disposeInProgress = true;
            try
            {
                ports = _plans
                    .Select(pair => (
                        RobotId: pair.Key,
                        Port: pair.Value.Execution.DevicePort))
                    .Where(item => item.Port is not null)
                    .Select(item => (
                        RobotId: item.RobotId,
                        Port: item.Port!))
                    .Concat(_pendingDevicePortReleases)
                    .Where(item => !_releasedDevicePorts.Contains(item.Port))
                    .DistinctBy(
                        item => item.Port,
                        DevicePortReferenceComparer)
                    .ToArray();
            }
            catch
            {
                _disposeInProgress = false;
                Monitor.PulseAll(_lifecycleGate);
                throw;
            }
        }

        var failures = new List<Exception>();
        try
        {
            foreach ((string robotId, IRobotDevicePort port) in ports)
            {
                TryReleaseDevicePort(
                    port,
                    robotId,
                    "整场景释放时",
                    failures);
            }
        }
        finally
        {
            lock (_lifecycleGate)
            {
                _disposed = failures.Count == 0;
                _disposeInProgress = false;
                Monitor.PulseAll(_lifecycleGate);
            }
        }

        if (failures.Count > 0)
        {
            throw new AggregateException(
                "车队释放时有设备端口撤销失败。",
                failures);
        }
    }

    private void TryReleaseDevicePort(
        IRobotDevicePort? devicePort,
        string robotId,
        string operation,
        List<Exception> failures)
    {
        if (devicePort is null)
        {
            return;
        }

        lock (_lifecycleGate)
        {
            if (_releasedDevicePorts.Contains(devicePort))
            {
                return;
            }
        }

        try
        {
            DisposeDevicePort(devicePort);
        }
        catch (Exception exception)
        {
            lock (_lifecycleGate)
            {
                if (!_pendingDevicePortReleases.Any(item =>
                        ReferenceEquals(item.Port, devicePort)))
                {
                    _pendingDevicePortReleases.Add((robotId, devicePort));
                }
            }

            failures.Add(new InvalidOperationException(
                "DEVICE_PORT_RELEASE_FAILED: " +
                $"{operation}无法释放机器人 {robotId} 的设备端口。",
                exception));
            return;
        }

        lock (_lifecycleGate)
        {
            _releasedDevicePorts.Add(devicePort);
            _pendingDevicePortReleases.RemoveAll(item =>
                ReferenceEquals(item.Port, devicePort));
        }
    }

    /// <summary>
    /// 手动直行：沿当前朝向往前，把连续空闲格整段预约并一次性下发一条位移指令。
    /// </summary>
    /// <param name="robotId">目标机器人。</param>
    /// <param name="maxDistanceMeters">本次最多走多远（由按压时长或速度上限决定）。</param>
    /// <param name="grantedMeters">实际下发的位移长度；被挡时为 0。</param>
    /// <returns>是否下发了指令。</returns>
    /// <remarks>
    /// <para>
    /// 不传前视窗口即「点按」语义：只走 <paramref name="maxDistanceMeters"/> 内的一小段，
    /// 走完自然停下。长按请用带 <c>lookaheadMeters</c> 的重载。
    /// </para>
    /// <para>
    /// **为什么不用「一格一条 Move」实现长按**：覆盖语义下每次下发都会
    /// <see cref="AgvRobot.PutCommand"/> 里的 <c>LinearMotion.Reset()</c> 把速度清零，
    /// 于是每格都要从 0 重新加速、到格心刹到 0，长按前进会变成一顿一顿的。
    /// 整段一次下发让梯形曲线在整段内只做一次加速—匀速—减速，手感才是「按住就走」。
    /// </para>
    /// <para>
    /// **为什么可以整段下发而不违反逐格确认**：这里的「整段」是沿**单一朝向**逐格扫描出来的
    /// 连续空闲格，扫描时就逐格问过占用表，且落表是原子的（任一格被占则整段缩短到它前面）。
    /// 与自动调度「整段独占」是同一个不变量，不是绕过。
    /// </para>
    /// <para>
    /// 与 <see cref="PutManualCommand"/> 的分工：那个是「一步一格」的严格语义（测试与单步键控都用它），
    /// 被挡就整体拒绝；这个负责长按时的连续行进，被挡就把行程缩短，不整体失败。
    /// </para>
    /// </remarks>
    public bool PutManualForwardRun(
        string robotId,
        double maxDistanceMeters,
        out double grantedMeters) =>
        PutManualForwardRun(robotId, maxDistanceMeters, lookaheadMeters: 0.0, out grantedMeters);

    /// <summary>
    /// 手动直行，并可登记「滚动前视」窗口：按住期间由仿真 tick 自动续约。
    /// </summary>
    /// <param name="robotId">目标机器人。</param>
    /// <param name="maxDistanceMeters">本次最多走多远；被挡时缩短到障碍前。</param>
    /// <param name="lookaheadMeters">
    /// 前方希望保持的已预约行程，单位米。<c>0</c> 表示只走这一段的点按语义。
    /// </param>
    /// <param name="grantedMeters">实际下发的位移长度；被挡时为 0。</param>
    /// <returns>是否下发了指令。</returns>
    /// <remarks>
    /// 视窗写进计划而不是由界面每帧喂进来：一旦界面掉帧或一帧推进多个 tick，
    /// 按帧续约就会漏拍，车走完视窗在格心停住，速度又归零。
    /// 松键时调 <see cref="ReleaseManualForwardLookahead"/> 把窗口清零即可，
    /// 已预约的部分照常走完并沿刹车曲线自然减速。
    /// </remarks>
    public bool PutManualForwardRun(
        string robotId,
        double maxDistanceMeters,
        double lookaheadMeters,
        out double grantedMeters)
    {
        ManualForwardRunExecutionResult result =
            TryPutManualForwardRun(
                robotId,
                maxDistanceMeters,
                lookaheadMeters);
        grantedMeters = result.GrantedMeters;
        return result.IsAccepted;
    }

    /// <summary>
    /// 开始一次真实键盘长按前进：底盘只收到一条长行程 Move，松键时收到 Move(0)。
    /// </summary>
    /// <remarks>
    /// 本次调用只预约为刹停和下一格确认所需的安全窗口，不把整张地图锁给长按。
    /// 仿真 tick 会在窗口内续约；窗口末端接近制动距离时，主动向设备发送零值命令。
    /// </remarks>
    public ManualCommandExecutionResult TryBeginManualForwardHold(string robotId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);

        AgvRobot robot = FindRobot(robotId)
            ?? throw new ArgumentException($"未找到机器人 {robotId}。", nameof(robotId));

        RobotPlan plan = _plans[robotId];
        if (plan.State is
            DispatchState.DeadlockRecoveryFailed or
            DispatchState.ExecutionFailed)
        {
            return ManualCommandExecutionResult.Rejected(
                "MANUAL_ROBOT_UNAVAILABLE",
                $"机器人 {robotId} 当前处于 {plan.State}，不接受手动前进。");
        }

        if (plan.State == DispatchState.ManualDirect && !robot.IsIdle)
        {
            return ManualCommandExecutionResult.Rejected(
                "MANUAL_DIRECT_ACTIVE",
                "人工直连尚未停稳，不能切换为手动前进。");
        }

        Pose2D trackedPose = TrackedPoseOf(robot);
        if (CellOf(trackedPose) is not { } currentCell)
        {
            return ManualCommandExecutionResult.Rejected(
                "MANUAL_POSE_INVALID",
                $"机器人 {robotId} 当前位姿不在有效地图格内。");
        }

        ClearPlanForManualTakeover(robot.RobotId, plan);

        (double dirX, double dirY) = trackedPose.Direction;
        double lookaheadMeters = ManualForwardSafetyWindow(robot);
        ManualSweptRun run = plan.Execution.TraceManualRun(
            new WorldPosition(trackedPose.XMeters, trackedPose.YMeters),
            (dirX, dirY),
            lookaheadMeters,
            robotId,
            _traffic);

        if (run.EndCell == currentCell || run.ReachableMeters <= 1e-6)
        {
            RequireCurrentCellReservation(
                robotId,
                currentCell,
                "手动前进未启动");
            plan.SetDispatchState(DispatchState.Idle);
            plan.Execution.RecordManualForwardBlocked(run.BlockingRobotId);
            return ManualCommandExecutionResult.Rejected(
                run.BlockingRobotId is null
                    ? "MANUAL_PATH_BLOCKED"
                    : "MANUAL_BLOCKED_BY_ROBOT",
                run.BlockingRobotId is null
                    ? "前方格不可通行或已被占用。"
                    : $"前方格被机器人 {run.BlockingRobotId} 占用。",
                run.BlockingRobotId);
        }

        ReservationResult reservation = TryReserveTraffic(
            robotId,
            run.Cells,
            recordWaitRelation: false);
        if (!reservation.IsGranted)
        {
            RequireCurrentCellReservation(
                robotId,
                currentCell,
                "手动前进被抢");
            plan.SetDispatchState(DispatchState.Idle);
            plan.Execution.RecordManualForwardBlocked(
                reservation.BlockingRobotId);
            return ManualCommandExecutionResult.Rejected(
                reservation.BlockingRobotId is null
                    ? "MANUAL_PATH_BLOCKED"
                    : "MANUAL_BLOCKED_BY_ROBOT",
                reservation.BlockingRobotId is null
                    ? "前方格不可通行或已被占用。"
                    : $"前方格被机器人 {reservation.BlockingRobotId} 占用。",
                reservation.BlockingRobotId);
        }

        DeviceCommandResult result = plan.Execution.SubmitCommand(
            ManualMotionCommandPolicy.CreateForwardHold());
        if (!result.IsAccepted)
        {
            RejectManualCommand(robot, plan, result);
            string code = DeviceFailureCodes.From(result.Acceptance);
            return ManualCommandExecutionResult.Rejected(
                code,
                string.IsNullOrWhiteSpace(result.Reason)
                    ? code
                    : result.Reason);
        }

        plan.Execution.BeginManualForwardRun(new ManualForwardRunState(
            Math.Sign(dirY),
            Math.Sign(dirX),
            (dirX, dirY),
            run.EndCell,
            lookaheadMeters,
            IsHoldCommand: true));
        plan.SetDispatchState(DispatchState.Executing);
        return ManualCommandExecutionResult.Accepted;
    }

    /// <summary>手动前进并返回稳定受理或拒绝结果。</summary>
    public ManualForwardRunExecutionResult TryPutManualForwardRun(
        string robotId,
        double maxDistanceMeters,
        double lookaheadMeters = 0.0)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);

        if (!(maxDistanceMeters > 0.0) || !double.IsFinite(maxDistanceMeters))
        {
            return ManualForwardRunExecutionResult.Rejected(
                "MANUAL_DISTANCE_INVALID",
                "手动前进距离必须是正有限数。");
        }

        if (lookaheadMeters < 0.0 || !double.IsFinite(lookaheadMeters))
        {
            throw new ArgumentOutOfRangeException(
                nameof(lookaheadMeters),
                lookaheadMeters,
                "前视距离必须是非负有限数。");
        }

        AgvRobot robot = FindRobot(robotId)
            ?? throw new ArgumentException($"未找到机器人 {robotId}。", nameof(robotId));

        RobotPlan plan = _plans[robotId];

        // 失败态的车不接受手动前进：它已停机并只占着一格，让它动起来会让「已判停」名不副实。
        if (plan.State == DispatchState.DeadlockRecoveryFailed)
        {
            return ManualForwardRunExecutionResult.Rejected(
                "MANUAL_ROBOT_UNAVAILABLE",
                $"机器人 {robotId} 当前处于 {plan.State}，不接受手动前进。");
        }

        // 正在人工直连中的车不能按 W 接管：它正沿另一条直线开，
        // 中途改方向会从当前位置突然拐走，原来承诺的沿线格还占着没人认领。
        // 这与「自动调度中可按 W 接管」不同——自动段本来就允许被打断。
        if (plan.State == DispatchState.ManualDirect && !robot.IsIdle)
        {
            return ManualForwardRunExecutionResult.Rejected(
                "MANUAL_DIRECT_ACTIVE",
                "人工直连尚未停稳，不能切换为手动前进。");
        }

        // 自动段或手动转向中按 W：先硬停，再按当前位置扫格。
        // 不先停会让覆盖指令带着旧速度走，转向也永远不会被打断。
        if (!robot.IsIdle)
        {
            robot.Stop();
        }

        Pose2D trackedPose = TrackedPoseOf(robot);
        if (CellOf(trackedPose) is not { } currentCell)
        {
            return ManualForwardRunExecutionResult.Rejected(
                "MANUAL_POSE_INVALID",
                $"机器人 {robotId} 当前位姿不在有效地图格内。");
        }

        // 手动接管：放弃原目标与路径。与 PutManualCommand 同口径。
        ClearPlanForManualTakeover(robot.RobotId, plan);

        // 沿**当前真实朝向**扫一段：不要求朝向落在 0°/45°/90° 上。
        // 机器人是连续位姿，能停在任意角度；禁止非八方向前进等于给能力加了一条
        // 机器人本身并不存在的限制。
        (double dirX, double dirY) = trackedPose.Direction;

        // 长按时首段就直接铺满前视窗口：起步那一条 Move 已经覆盖整窗，
        // 不必等下一 tick 才扩张，否则起步瞬间仍在按「一格」的刹车曲线走。
        double requestMeters = Math.Max(maxDistanceMeters, lookaheadMeters);

        ManualSweptRun run = plan.Execution.TraceManualRun(
            new WorldPosition(trackedPose.XMeters, trackedPose.YMeters),
            (dirX, dirY),
            requestMeters,
            robotId,
            _traffic);

        // 一格都进不去：仍占住脚下格，保持「不占位的车不存在」这个不变量。
        // 不在这里清手动前进窗口：这条不是「手动前进自然结束」，
        // 而是「本次没动成」——前视窗口可能还在（用户仍按着），手动通道的意图依然有效。
        if (run.EndCell == currentCell || run.ReachableMeters <= 1e-6)
        {
            RequireCurrentCellReservation(
                robotId,
                currentCell,
                "手动前进未启动");

            plan.SetDispatchState(DispatchState.Idle);
            plan.Execution.RecordManualForwardBlocked(run.BlockingRobotId);
            return ManualForwardRunExecutionResult.Rejected(
                run.BlockingRobotId is null
                    ? "MANUAL_PATH_BLOCKED"
                    : "MANUAL_BLOCKED_BY_ROBOT",
                run.BlockingRobotId is null
                    ? "前方格不可通行或已被占用。"
                    : $"前方格被机器人 {run.BlockingRobotId} 占用。",
                run.BlockingRobotId);
        }

        ReservationResult reservation = TryReserveTraffic(
            robotId,
            run.Cells,
            recordWaitRelation: false);
        if (!reservation.IsGranted)
        {
            // 扫描时是空的，落表时被别人抢先：把行程缩到脚下这一格。
            RequireCurrentCellReservation(
                robotId,
                currentCell,
                "手动前进被抢");

            plan.SetDispatchState(DispatchState.Idle);
            plan.Execution.RecordManualForwardBlocked(
                reservation.BlockingRobotId);
            return ManualForwardRunExecutionResult.Rejected(
                reservation.BlockingRobotId is null
                    ? "MANUAL_PATH_BLOCKED"
                    : "MANUAL_BLOCKED_BY_ROBOT",
                reservation.BlockingRobotId is null
                    ? "前方格不可通行或已被占用。"
                    : $"前方格被机器人 {reservation.BlockingRobotId} 占用。",
                reservation.BlockingRobotId);
        }

        DeviceCommandResult result = plan.Execution.SubmitCommand(
            new RobotCommand.Move(run.ReachableMeters));
        if (!result.IsAccepted)
        {
            RejectManualCommand(robot, plan, result);
            string code = DeviceFailureCodes.From(result.Acceptance);
            return ManualForwardRunExecutionResult.Rejected(
                code,
                string.IsNullOrWhiteSpace(result.Reason)
                    ? code
                    : result.Reason);
        }

        plan.SetDispatchState(DispatchState.Executing);
        plan.Execution.BeginManualForwardRun(new ManualForwardRunState(
            Math.Sign(dirY),
            Math.Sign(dirX),
            (dirX, dirY),
            run.EndCell,
            lookaheadMeters));
        return ManualForwardRunExecutionResult.Accepted(
            run.ReachableMeters);
    }

    private void RejectManualCommand(
        AgvRobot robot,
        RobotPlan plan,
        DeviceCommandResult result)
    {
        string code = DeviceFailureCodes.From(result.Acceptance);
        string detail = string.IsNullOrWhiteSpace(result.Reason)
            ? "设备拒绝手动指令。"
            : result.Reason;
        PathExecutionController.ValidateFailureOutcome(code, detail);
        GridPosition cell = CellOf(TrackedPoseOf(robot))
            ?? throw new InvalidOperationException(
                $"机器人 {robot.RobotId} 设备拒绝后位姿不在有效地图格内。");
        RequireCurrentCellReservation(
            robot.RobotId,
            cell,
            "普通手动拒绝");
        robot.Stop();
        plan.SetDispatchState(DispatchState.Idle);
        plan.Execution.RejectManualCommand(
            code,
            detail,
            cell,
            _tickCount);
    }

    /// <summary>
    /// 设置手动前进的滚动前视窗口，并立刻尝试补齐一次。
    /// </summary>
    /// <param name="robotId">目标机器人。</param>
    /// <param name="lookaheadMeters">希望保持的前方已预约行程，单位米。</param>
    /// <param name="grantedAdditionalMeters">本次实际追加的距离，单位米。</param>
    /// <returns>确实追加了行程返回 true。</returns>
    /// <remarks>
    /// <para>
    /// 只负责「登记窗口 + 补一次」，持续续约由 <see cref="Step"/> 每 tick 自动完成。
    /// 界面按住期间只需在按下时登记一次，不必也不应该按帧调用：
    /// 一帧可能推进多个 tick，也可能掉帧，按帧续约会漏拍。
    /// </para>
    /// <para>
    /// 之前界面要等上一条一格的 <see cref="PutManualForwardRun"/> 完全停稳后才追加下一条，
    /// 每次都会让 <see cref="AgvRobot.PutCommand"/> 把速度清零。本方法沿当前朝向继续
    /// 申请空闲格，并延长**同一条**位移目标，因此速度曲线可以跨格连续。
    /// </para>
    /// <para>
    /// 视窗有界：松键后车只会走完当前已预约的一小段并自然减速，不会一路滑到场地尽头。
    /// 新增格仍沿用八方向与 corner-cut 规则，且整段换约是原子的。
    /// </para>
    /// </remarks>
    public bool MaintainManualForwardLookahead(
        string robotId,
        double lookaheadMeters,
        out double grantedAdditionalMeters)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        grantedAdditionalMeters = 0.0;

        if (!(lookaheadMeters > 0.0) || !double.IsFinite(lookaheadMeters))
        {
            throw new ArgumentOutOfRangeException(
                nameof(lookaheadMeters),
                lookaheadMeters,
                "前视距离必须是有限正数。");
        }

        AgvRobot robot = FindRobot(robotId)
            ?? throw new ArgumentException($"未找到机器人 {robotId}。", nameof(robotId));

        RobotPlan plan = _plans[robotId];
        if ((plan.State is
                 DispatchState.DeadlockRecoveryFailed or
                 DispatchState.ExecutionFailed) ||
            !plan.Execution.TryGetManualForwardRun(out ManualForwardRunState run))
        {
            return false;
        }

        // 登记窗口：即使这一次补不上（前方已到障碍），后续 tick 仍会继续尝试，
        // 障碍让开后不必等用户重新按键。
        if (!plan.Execution.SetManualForwardLookahead(lookaheadMeters))
        {
            return false;
        }

        if (robot.IsIdle)
        {
            return false;
        }

        return TryExtendManualForward(robot, plan, lookaheadMeters, out grantedAdditionalMeters);
    }

    /// <summary>
    /// 撤销滚动前视窗口：松键时调用。已预约的那一小段照常走完并自然减速。
    /// </summary>
    /// <returns>确实有窗口被撤销返回 true。</returns>
    public bool ReleaseManualForwardLookahead(string robotId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);

        if (!_plans.TryGetValue(robotId, out RobotPlan? plan))
        {
            return false;
        }

        return plan.Execution.ReleaseManualForwardLookahead();
    }

    /// <summary>
    /// 键盘松键：向设备端口发送前进零值停止命令，并撤销前视续约。
    /// </summary>
    /// <returns>确实存在手动前进运行并完成制动或提前取消时返回 true。</returns>
    /// <remarks>
    /// 与 <see cref="ReleaseManualForwardLookahead"/> 的区别：后者只停止续约，
    /// 本方法形成一条真实 `Move(0)` 命令。设备按自身减速度停车；停稳后预约收缩到当前格。
    /// </remarks>
    public bool RequestManualForwardBrake(string robotId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);

        AgvRobot robot = FindRobot(robotId)
            ?? throw new ArgumentException($"未找到机器人 {robotId}。", nameof(robotId));

        if (!_plans.TryGetValue(robotId, out RobotPlan? plan) ||
            !plan.Execution.TryGetManualForwardRun(out _))
        {
            return false;
        }

        if (!SubmitManualForwardStop(robot, plan, clearLookahead: true))
        {
            return false;
        }

        plan.Execution.MarkManualForwardReleaseRequested();
        if (!robot.IsIdle)
        {
            return true;
        }

        if (!plan.Execution.CompleteManualForwardRelease(
                robot.RobotId,
                _traffic,
                CellOf(TrackedPoseOf(robot))))
        {
            return false;
        }

        plan.SetDispatchState(DispatchState.Idle);
        return true;
    }

    /// <summary>当前是否登记着滚动前视窗口（即「键还按着」）。</summary>
    /// <remarks>
    /// 界面用它区分两种停稳：窗口仍在 = 被挡或正在等障碍让开，不要再下发新指令；
    /// 窗口已撤销 = 这是点按走完的那个停稳，可以重新起步。
    /// </remarks>
    public bool HasManualForwardLookahead(string robotId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);

        return _plans.TryGetValue(robotId, out RobotPlan? plan) &&
               plan.Execution.HasManualForwardLookahead;
    }

    /// <summary>每 tick 的续约：把前视窗口内尚缺的空闲格补进当前这条位移。</summary>
    /// <remarks>
    /// 放在调度决策之后、物理推进之前调用：预约与目标延长基于本 tick 的最新位姿，
    /// 延长后当 tick 的位移就按新目标准确积分，不会滞后一 tick。
    /// </remarks>
    private void RenewManualForwardLookahead(AgvRobot robot, RobotPlan plan)
    {
        if (!plan.Execution.TryGetManualForwardRun(
                out ManualForwardRunState run) ||
            (plan.State is
                 DispatchState.DeadlockRecoveryFailed or
                 DispatchState.ExecutionFailed))
        {
            return;
        }

        if (run.IsHoldCommand)
        {
            MaintainManualForwardHold(robot, plan, run);
            return;
        }

        if (run.LookaheadMeters <= 0.0 || robot.IsIdle)
        {
            return;
        }

        TryExtendManualForward(robot, plan, run.LookaheadMeters, out _);
    }

    /// <summary>维护长按前进的预约窗口，并在窗口末端前发送零值停止命令。</summary>
    private void MaintainManualForwardHold(
        AgvRobot robot,
        RobotPlan plan,
        ManualForwardRunState run)
    {
        if (run.ReleaseRequested || run.StopRequested || robot.IsIdle)
        {
            return;
        }

        if (run.LookaheadMeters > 0.0)
        {
            TryExtendManualForward(robot, plan, run.LookaheadMeters, out _);
        }

        if (!plan.Execution.TryGetManualForwardRun(out run))
        {
            return;
        }

        double distanceToWindowEnd = AxialProjection(
            TrackedPoseOf(robot),
            _map.GetCellCenter(run.EndCell));
        double brakingDistance =
            (robot.SpeedMps * robot.SpeedMps) /
            (2.0 * robot.LinearMotion.AccelerationMps2);
        double commandMargin =
            Math.Max(_map.CellSizeMeters * 0.25, robot.LinearMotion.MaxSpeedMps * StepSeconds * 2.0);

        if (distanceToWindowEnd <= brakingDistance + commandMargin)
        {
            SubmitManualForwardStop(robot, plan, clearLookahead: false);
        }
    }

    /// <summary>向设备端口发送前进零值停止命令。</summary>
    private bool SubmitManualForwardStop(
        AgvRobot robot,
        RobotPlan plan,
        bool clearLookahead)
    {
        DeviceCommandResult result = plan.Execution.SubmitCommand(
            ManualMotionCommandPolicy.CreateForwardStop());
        if (!result.IsAccepted)
        {
            RejectManualCommand(robot, plan, result);
            return false;
        }

        if (clearLookahead)
        {
            plan.Execution.ClearManualForwardLookahead();
        }

        plan.Execution.MarkManualForwardStopRequested();
        plan.SetDispatchState(
            robot.IsIdle
                ? DispatchState.Idle
                : DispatchState.Executing);
        return true;
    }

    /// <summary>长按前进所需的安全预约窗口：覆盖加速到上限并完成刹停。</summary>
    private double ManualForwardSafetyWindow(AgvRobot robot)
    {
        double maxSpeed = robot.LinearMotion.MaxSpeedMps;
        double stoppingDistance =
            (maxSpeed * maxSpeed) /
            (2.0 * robot.LinearMotion.AccelerationMps2);
        return Math.Max(
            _map.CellSizeMeters * 3.0,
            (maxSpeed * 1.0) + stoppingDistance + _map.CellSizeMeters);
    }

    /// <summary>前方重新可通行时，用同一条长行程命令重启长按动作。</summary>
    private bool TryResumeManualForwardHold(
        AgvRobot robot,
        RobotPlan plan,
        ManualForwardRunState run)
    {
        Pose2D trackedPose = TrackedPoseOf(robot);
        if (CellOf(trackedPose) is not { } currentCell)
        {
            return false;
        }

        (double dirX, double dirY) = run.Direction;
        double lookahead = Math.Max(
            run.LookaheadMeters,
            ManualForwardSafetyWindow(robot));
        ManualSweptRun next = plan.Execution.TraceManualRun(
            new WorldPosition(trackedPose.XMeters, trackedPose.YMeters),
            (dirX, dirY),
            lookahead,
            robot.RobotId,
            _traffic);
        if (next.EndCell == currentCell || next.ReachableMeters <= 1e-6)
        {
            plan.Execution.RecordManualForwardBlocked(next.BlockingRobotId);
            return false;
        }

        ReservationResult reservation = TryReserveTraffic(
            robot.RobotId,
            next.Cells,
            recordWaitRelation: false);
        if (!reservation.IsGranted)
        {
            plan.Execution.RecordManualForwardBlocked(
                reservation.BlockingRobotId);
            return false;
        }

        DeviceCommandResult result = plan.Execution.SubmitCommand(
            ManualMotionCommandPolicy.CreateForwardHold());
        if (!result.IsAccepted)
        {
            RejectManualCommand(robot, plan, result);
            return false;
        }

        plan.Execution.UpdateManualForwardRun(run with
        {
            EndCell = next.EndCell,
            LookaheadMeters = lookahead,
            StopRequested = false,
            ReleaseRequested = false,
        });
        plan.SetDispatchState(DispatchState.Executing);
        return true;
    }

    /// <summary>推进键盘长按前进通道，处理松键收尾和前方恢复通行后的重新起步。</summary>
    private bool AdvanceManualForwardHold(
        AgvRobot robot,
        RobotPlan plan,
        ManualForwardRunState run)
    {
        if (CellOf(TrackedPoseOf(robot)) is null)
        {
            FailExecution(
                robot,
                plan,
                PathExecutionController.InvalidPoseFailureCode,
                $"机器人 {robot.RobotId} 的手动前进位姿无法映射到有效地图格。");
            return false;
        }

        if (!robot.IsIdle)
        {
            plan.SetDispatchState(DispatchState.Executing);
            return true;
        }

        if (run.ReleaseRequested)
        {
            ShrinkReservationToCurrentCell(robot, plan);
            if (!plan.Execution.CompleteManualForwardRelease(
                    robot.RobotId,
                    _traffic,
                    CellOf(TrackedPoseOf(robot))))
            {
                throw new InvalidOperationException(
                    $"机器人 {robot.RobotId} 松键停稳后无法收缩手动前进预约。");
            }

            plan.SetDispatchState(DispatchState.Idle);
            return true;
        }

        if (TryResumeManualForwardHold(robot, plan, run))
        {
            return true;
        }

        // 前方仍不可通行：保留长按意图，下一 tick 继续尝试。
        plan.SetDispatchState(DispatchState.Executing);
        return true;
    }

    /// <summary>
    /// 沿当前朝向把窗口内缺失的空闲格补进预约。
    /// </summary>
    /// <returns>确实扩展了安全窗口返回 true。</returns>
    /// <remarks>
    /// 延长的距离取「新扫到终点相对当前位姿在朝向轴上的投影」，不取「新增格数 × 步长」：
    /// 任意角度下格步长不再是常量（同一段行程跨过的行、列格数不同），按格数算会超程或欠程。
    /// </remarks>
    /// <summary>按当前速度与固定直道边界解析滚动窗口后推进执行。</summary>
    private ExecutionPathStepResult AdvanceReservedPathWithWindow(
        AgvRobot robot,
        RobotPlan plan,
        Pose2D pose,
        bool isRobotIdle,
        string robotId,
        ITrafficPolicy traffic,
        long tick,
        IReadOnlySet<GridPosition>? protectedCells,
        int blockedSegmentFallbackCells,
        int blockedSegmentFallbackMinDistanceCells,
        bool allowTrafficRequest)
    {
        RollingReservationWindow window =
            ResolveRollingReservationWindow(robot, plan);
        IReadOnlySet<GridPosition>? retainedReservationCells =
            ResolveRetainedReservationCells(robot, plan);
        return plan.Execution.AdvanceReservedPath(
            pose,
            isRobotIdle,
            robotId,
            traffic,
            window.WindowCells,
            tick,
            protectedCells,
            blockedSegmentFallbackCells,
            blockedSegmentFallbackMinDistanceCells,
            allowTrafficRequest,
            window.MaxReservationCells,
            retainedReservationCells,
            window.ExecutionCells);
    }

    private IReadOnlySet<GridPosition>?
        ResolveRetainedReservationCells(
            AgvRobot robot,
            RobotPlan plan)
    {
        if (_trafficScheduler is not
                ITrafficSchedulingReservationRetentionPolicy retentionPolicy
            || !plan.Execution.TryGetActivePath(
                out IReadOnlyList<GridPosition> route,
                out int pathIndex)
            || !retentionPolicy.TryGetRetainedReservationCell(
                robot.RobotId,
                route,
                pathIndex,
                out GridPosition retainedCell))
        {
            return null;
        }
        return new HashSet<GridPosition> { retainedCell };
    }

    private RollingReservationWindow ResolveRollingReservationWindow(
        AgvRobot robot,
        RobotPlan plan)
    {
        bool reclaimable =
            _tuning.ReclaimableReservationWindow;
        if ((_tuning.DemandAwareReservationWindow || reclaimable)
            && _trafficScheduler is FixedLaneTrafficScheduler
            && plan.Execution.TryGetActivePath(
                out IReadOnlyList<GridPosition> demandAwareRoute,
                out int demandAwarePathIndex)
            && CellOf(TrackedPoseOf(robot)) is { } demandAwareCell)
        {
            int demandStartIndex = demandAwarePathIndex;
            while (demandStartIndex < demandAwareRoute.Count
                   && demandAwareRoute[demandStartIndex] != demandAwareCell)
            {
                demandStartIndex++;
            }
            RollingReservationWindow demandAware =
                DemandAwareReservationWindowPolicy.Resolve(
                    enabled: true,
                    _tuning.SegmentReservationCells,
                    _tuning.MaxReservationCells,
                    demandAwareRoute,
                    demandStartIndex,
                    _intersections.ProtectedIntersectionCells,
                    reclaimable
                        ? new HashSet<GridPosition>()
                        : CaptureOtherRouteDemand(robot.RobotId));
            if (reclaimable)
            {
                demandAware = demandAware with
                {
                    ExecutionCells =
                        _tuning.SegmentReservationCells + 1,
                };
                _reclaimableReservationWindowResolvedCount =
                    SaturatingIncrement(
                        _reclaimableReservationWindowResolvedCount);
                if (demandAware.WindowCells
                    > _tuning.SegmentReservationCells)
                {
                    _reclaimableReservationWindowExtendedCount =
                        SaturatingIncrement(
                            _reclaimableReservationWindowExtendedCount);
                }
                _reclaimableReservationWindowMaxObservedCells = Math.Max(
                    _reclaimableReservationWindowMaxObservedCells,
                    demandAware.WindowCells + 1);
            }
            _demandAwareReservationWindowResolvedCount =
                SaturatingIncrement(
                    _demandAwareReservationWindowResolvedCount);
            if (demandAware.WindowCells
                > _tuning.SegmentReservationCells)
            {
                _demandAwareReservationWindowExtendedCount =
                    SaturatingIncrement(
                        _demandAwareReservationWindowExtendedCount);
            }
            _demandAwareReservationWindowMaxObservedCells = Math.Max(
                _demandAwareReservationWindowMaxObservedCells,
                demandAware.WindowCells + 1);
            return demandAware;
        }

        if (!_tuning.AdaptiveReservationWindow
            || _trafficScheduler is not FixedLaneTrafficScheduler
                fixedLane
            || !plan.Execution.TryGetActivePath(
                out IReadOnlyList<GridPosition> route,
                out int pathIndex)
            || CellOf(TrackedPoseOf(robot)) is not { } currentCell)
        {
            return new RollingReservationWindow(
                _tuning.SegmentReservationCells,
                _tuning.MaxReservationCells);
        }
        int startIndex = pathIndex;
        while (startIndex < route.Count
               && route[startIndex] != currentCell)
        {
            startIndex++;
        }
        RollingReservationWindow resolved =
            AdaptiveReservationWindowPolicy.Resolve(
            enabled: true,
            _tuning.SegmentReservationCells,
            _tuning.MaxReservationCells,
            _tuning.AdaptiveReservationMaxCells,
            _tuning.AdaptiveReservationBufferCells,
            robot.SpeedMps,
            robot.LinearMotion.AccelerationMps2,
            _map.CellSizeMeters,
            route,
            startIndex,
            _intersections.ProtectedIntersectionCells,
            fixedLane.Layout);
        if (_tuning.AdaptiveReservationWindow)
        {
            _adaptiveReservationWindowResolvedCount =
                SaturatingIncrement(
                    _adaptiveReservationWindowResolvedCount);
            if (resolved.WindowCells
                > _tuning.SegmentReservationCells)
            {
                _adaptiveReservationWindowExtendedCount =
                    SaturatingIncrement(
                        _adaptiveReservationWindowExtendedCount);
            }
            _adaptiveReservationWindowMaxObservedCells = Math.Max(
                _adaptiveReservationWindowMaxObservedCells,
                resolved.WindowCells + 1);
        }
        return resolved;
    }

    private IReadOnlySet<GridPosition> CaptureOtherRouteDemand(
        string robotId)
    {
        var demand = new HashSet<GridPosition>();
        foreach (AgvRobot other in _robots)
        {
            if (string.Equals(
                    other.RobotId,
                    robotId,
                    StringComparison.Ordinal))
            {
                continue;
            }
            if (CellOf(TrackedPoseOf(other)) is { } cell)
            {
                demand.Add(cell);
            }
            if (_plans[other.RobotId].Execution.TryGetActivePath(
                    out IReadOnlyList<GridPosition> route,
                    out int pathIndex))
            {
                for (int index = Math.Max(0, pathIndex);
                     index < route.Count;
                     index++)
                {
                    demand.Add(route[index]);
                }
            }
        }
        return demand;
    }

    private bool TryCreateBottleneckStagingPrefix(
        ITrafficSchedulingStagingPolicy policy,
        string robotId,
        GridPosition currentCell,
        GridPosition finalGoal,
        IReadOnlyList<GridPosition> plannedCells,
        out GridPosition stagingGoal,
        out IReadOnlyList<GridPosition> prefix)
    {
        stagingGoal = default;
        prefix = plannedCells;
        if (_skipBottleneckStaging.Remove(robotId)
            || !policy.TryGetStagingStop(
                robotId,
                currentCell,
                finalGoal,
                plannedCells,
                out stagingGoal))
        {
            return false;
        }
        int stagingIndex = -1;
        for (int index = 1; index < plannedCells.Count; index++)
        {
            if (plannedCells[index] == stagingGoal)
            {
                stagingIndex = index;
                break;
            }
        }
        if (stagingIndex <= 0
            || stagingIndex >= plannedCells.Count - 1)
        {
            return false;
        }
        prefix = Array.AsReadOnly(
            plannedCells.Take(stagingIndex + 1).ToArray());
        return true;
    }

    /// <summary>
    /// 在滚动预约窗口末端前续约，并把续约距离接到当前同一条 Move 指令上。
    /// </summary>
    /// <remarks>
    /// 窗口限制的是交通持有范围，不是必须停车的位置。只有续约失败时才让车辆
    /// 沿现有目标自然减速；成功时不新增设备命令，因此速度曲线保持连续。
    /// </remarks>
    private bool TryExtendRollingSegment(
        AgvRobot robot,
        RobotPlan plan)
    {
        if (_tuning.SegmentReservationCells <= 0 ||
            !robot.CanExtendCurrentMove)
        {
            return false;
        }

        double speed = robot.SpeedMps;
        double acceleration = robot.LinearMotion.AccelerationMps2;
        double brakingDistance =
            speed * speed / (2.0 * acceleration);
        double responseMargin = Math.Max(
            _map.CellSizeMeters * 0.25,
            (speed * StepSeconds * 2.0) +
            (acceleration * StepSeconds * StepSeconds * 2.0));
        double triggerDistance =
            brakingDistance + responseMargin;
        RollingReservationWindow window =
            ResolveRollingReservationWindow(robot, plan);
        IReadOnlySet<GridPosition>? retainedReservationCells =
            ResolveRetainedReservationCells(robot, plan);
        _rollingReservationExtensionAttemptCount =
            SaturatingIncrement(
                _rollingReservationExtensionAttemptCount);
        if (!plan.Execution.TryExtendMovingSegment(
                TrackedPoseOf(robot),
                robot.RobotId,
                _traffic,
                window.WindowCells,
                _tickCount,
                _intersections.ProtectedIntersectionCells,
                triggerDistance,
                window.MaxReservationCells,
                retainedReservationCells,
                window.ExecutionCells,
                out double additionalDistanceMeters))
        {
            return false;
        }
        _rollingReservationExtensionGrantedCount =
            SaturatingIncrement(
                _rollingReservationExtensionGrantedCount);

        return robot.ExtendCurrentMove(
            additionalDistanceMeters);
    }

    private bool TryExtendManualForward(
        AgvRobot robot,
        RobotPlan plan,
        double lookaheadMeters,
        out double grantedAdditionalMeters)
    {
        grantedAdditionalMeters = 0.0;

        if (!plan.Execution.TryGetManualForwardRun(out ManualForwardRunState run))
        {
            return false;
        }

        Pose2D trackedPose = TrackedPoseOf(robot);
        WorldPosition endCenter = _map.GetCellCenter(run.EndCell);
        double reservedAhead = AxialProjection(trackedPose, endCenter);
        double lookaheadRemaining = lookaheadMeters - reservedAhead;
        if (lookaheadRemaining <= 1e-9)
        {
            return false;
        }

        // **从已预约远端的格心继续往前扫，而不是从当前位姿重新扫一遍视窗。**
        // 从当前位姿扫的话窗口天然只覆盖「到远端为止」，于是「新可得距离 − 已预约距离」
        // 恒为 0，续约永远失败：车被刹车曲线一路压到格心停住，长按变成一格一停。
        // 起点取格心也让链式扫描严格沿同一条直线，不因车体横向偏移而逐格漂移。
        // 至少准备两格：视窗余量不足一格时仍要能补进下一格（与旧实现「至少补一格」同义）。
        WorldPosition scanOrigin = endCenter;
        double scanDistance = Math.Max(_map.CellSizeMeters * 2.0, lookaheadRemaining + _map.CellSizeMeters);

        ManualSweptRun next = plan.Execution.TraceManualRun(
            scanOrigin,
            run.Direction,
            scanDistance,
            robot.RobotId,
            _traffic);
        if (next.Cells.Count <= 1)
        {
            plan.Execution.RecordManualForwardBlocked(next.BlockingRobotId);
            return false;
        }

        double newReachable = ProjectOnto(
            new WorldPosition(trackedPose.XMeters, trackedPose.YMeters),
            run.Direction,
            _map.GetCellCenter(next.EndCell));

        if (newReachable <= reservedAhead + 1e-9)
        {
            return false;
        }
        if (next.EndCell == run.EndCell || next.ReachableMeters <= 1e-9)
        {
            return false;
        }

        var previousHold = new List<GridPosition>(
            ReadHeldCells(robot.RobotId));
        if (previousHold.Count == 0
            || CellOf(trackedPose) is not { } currentCell
            || !previousHold.Contains(currentCell))
        {
            throw new InvalidOperationException(
                $"机器人 {robot.RobotId} 手动续约前没有有效的当前格预约。");
        }

        var extendedHold = new List<GridPosition>(previousHold);
        foreach (GridPosition cell in next.Cells)
        {
            if (!extendedHold.Contains(cell))
            {
                extendedHold.Add(cell);
            }
        }

        ReservationResult reservation = TryReserveTraffic(
            robot.RobotId,
            extendedHold,
            recordWaitRelation: false);
        if (!reservation.IsGranted)
        {
            plan.Execution.RecordManualForwardBlocked(
                reservation.BlockingRobotId);
            return false;
        }

        if (run.IsHoldCommand)
        {
            plan.Execution.CompleteManualForwardRenewal(
                run with { EndCell = next.EndCell });
            plan.SetDispatchState(DispatchState.Executing);
            return true;
        }

        double additionalDistance = newReachable - reservedAhead;
        if (!(additionalDistance > 1e-9) || !robot.ExtendCurrentMove(additionalDistance))
        {
            // 同一线程内正常情况下不会走到这里；若机器人状态已变，
            // 把刚扩展的预约恢复成延长前版本，避免多锁前方格。
            ReservationResult rollback = TryReserveTraffic(
                robot.RobotId,
                previousHold,
                recordWaitRelation: false);
            if (!rollback.IsGranted)
            {
                throw new InvalidOperationException(
                    $"机器人 {robot.RobotId} 手动续约回滚失败，无法恢复原预约。");
            }

            return false;
        }

        plan.Execution.CompleteManualForwardRenewal(
            run with { EndCell = next.EndCell });
        plan.SetDispatchState(DispatchState.Executing);
        grantedAdditionalMeters = additionalDistance;
        return true;
    }

    /// <summary>
    /// 把朝向吸附到 8 个格方向之一，得到一步的行列增量。
    /// </summary>
    /// <param name="isDiagonal">这一步是否为对角（需要 corner-cut 侧格检查）。</param>
    /// <returns>朝向与任何一个格方向的夹角超过约 1.2° 时返回 false。</returns>
    /// <remarks>
    /// <para>
    /// **只用于「对齐建议」与诊断，不再作为手动前进的前提。** 手动前进走
    /// 由 EXEC 的 <see cref="ManualRunScanner"/> 沿真实朝向扫格，任意角度都成立。
    /// </para>
    /// <para>
    /// 容差取 0.03（分量差）而不是更宽的值：这里不是「就近取整」而是「必须真的朝向那个方向」，
    /// 否则界面会在车头偏 5° 时就报「已对齐」，误导操作者。
    /// </para>
    /// </remarks>
    private static bool TryResolveStep(
        double dirX,
        double dirY,
        out int stepRow,
        out int stepColumn,
        out bool isDiagonal)
    {
        stepRow = 0;
        stepColumn = 0;
        isDiagonal = false;

        const double componentTolerance = 0.03;

        double absX = Math.Abs(dirX);
        double absY = Math.Abs(dirY);

        // 纯竖直或纯水平：另一分量接近 0。
        if (absX <= componentTolerance)
        {
            stepRow = Math.Sign(dirY);
            return stepRow != 0;
        }

        if (absY <= componentTolerance)
        {
            stepColumn = Math.Sign(dirX);
            return stepColumn != 0;
        }

        // 对角：两分量绝对值相等。
        if (Math.Abs(absX - absY) <= componentTolerance)
        {
            stepRow = Math.Sign(dirY);
            stepColumn = Math.Sign(dirX);
            isDiagonal = true;
            return true;
        }

        return false;
    }

    /// <summary>
    /// 立即停止单台机器人：清空指令槽、速度归零、释放预约，但**保留位姿并继续占住脚下格**。
    /// </summary>
    /// <remarks>
    /// 与 <see cref="StopAll"/> 的区别是范围为单台，且重占脚下格。手动键控的「松开即停」走这里：
    /// 松开键时必须立刻断掉正在执行的转向，否则车会按指令把剩下的角度转完。
    /// 与 <see cref="PutManualCommand"/> 一致，本方法不写任何等待/死锁记账。
    /// </remarks>
    public void StopRobot(string robotId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        InvalidateRoutePlanningCache();

        AgvRobot robot = FindRobot(robotId)
            ?? throw new ArgumentException($"未找到机器人 {robotId}。", nameof(robotId));

        RobotPlan plan = _plans[robotId];

        _deadlockRecoveryEpisodes.Abort(robotId, _tickCount);
        plan.Execution.CancelForRobotStop(
            robot.RobotId,
            _traffic,
            "robot-stop",
            CellOf(TrackedPoseOf(robot)),
            _tickCount);
        robot.Stop();
        plan.Deadlock.ResetForNewContext();
        plan.SetDispatchState(DispatchState.Idle);
    }

    /// <summary>
    /// 给机器人下达目标格。已在执行任务时直接覆盖（与真机覆盖语义一致）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// **从当前位置重新规划，不做任何位姿吸附。** 机器人可能停在格内任意位置、任意角度
    ///（手动键控允许这样停），此时「当前格」由 <c>floor(pose / cellSize)</c> 反算得到，
    /// 路径从这一格起算，但车本身留在原地。执行器会先转向第一段的方向，
    /// 再沿轴向投影前进，偏移量与角差都由后续位移自然吸收——不会瞬移，也不该瞬移。
    /// </para>
    /// <para>
    /// **必须停掉仍在执行的手动动作。** 手动前进的位移指令是「还能走多远」，
    /// 切换到自动路径时若不停，车会先把手动那一段走完，期间调度器以为它在执行自动段，
    /// 两边的预约互相对不上。
    /// </para>
    /// <para>
    /// **换目标要用一次交通换约把预约原子收缩到脚下这一格。** 先 Release 再重占会制造
    /// 「短暂不占位」或释放成功、重占失败时的中间态；交通策略拒绝时必须保持原目标、
    /// 原执行状态和原预约不变。
    /// </para>
    /// </remarks>
    public void SetGoal(
        string robotId,
        GridPosition goal,
        bool clearBlockedCellObservation = false,
        IReadOnlyDictionary<GridPosition, int>? cellPenalties = null,
        long preserveFixedLaneExemptionGrantToken = 0)
    {
        RobotPlan plan = GetPlanOrThrow(robotId);
        if (!_map.IsWithinBounds(goal) || !_map.IsWalkable(goal))
        {
            throw new ArgumentOutOfRangeException(
                nameof(goal),
                goal,
                "自动目标必须位于地图内且可通行。");
        }
        _bottleneckStagedFinalGoals.Remove(robotId);
        _skipBottleneckStaging.Remove(robotId);

        AgvRobot? robot = FindRobot(robotId);
        GridPosition? ownCell = robot is null
            ? null
            : CellOf(TrackedPoseOf(robot));

        if (_trafficScheduler is FixedLaneTrafficScheduler fixedLane
            && fixedLane.ExemptionGate is { } gate
            && gate.TryGetGrantRoute(
                robotId,
                out long activeGrantToken,
                out _))
        {
            bool preserveGrant =
                preserveFixedLaneExemptionGrantToken > 0
                && activeGrantToken
                    == preserveFixedLaneExemptionGrantToken
                && _fixedLaneExemptionRouteTokens.TryGetValue(
                    robotId,
                    out long expectedToken)
                && expectedToken == activeGrantToken;
            if (!preserveGrant
                && (ownCell is not { } retainedCell
                    || !gate.TryRevokeBeforeEntry(
                        robotId,
                        retainedCell)))
            {
                // 已进入许可不可抢占：保持原目标和原路径，不安装另一条路线。
                return;
            }
            if (!preserveGrant)
            {
                _fixedLaneExemptionRouteTokens.Remove(robotId);
            }
        }

        // 交通换约先完成：失败时目标、执行状态、机器人动作和旧预约都保持不变。
        if (ownCell is { } reclaimed)
        {
            RequireCurrentCellReservation(
                robotId,
                reclaimed,
                "自动换目标");
        }
        else
        {
            ReleaseTraffic(robotId, "自动换目标");
        }

        ApplyAutomaticGoalSideEffects(
            plan,
            robot,
            goal,
            clearBlockedCellObservation,
            cellPenalties);
        if (ownCell is { } recoveredCell)
        {
            (_traffic as IDynamicTrafficBatchProgressionRecoveryPort)
                ?.ResumeAfterRecovery(robotId, recoveredCell);
        }
    }

    /// <summary>
    /// 更新自动目标的附加规划代价；已安装路径保持不变，供后续重规划继续使用。
    /// </summary>
    public void SetAutomaticGoalCellPenalties(
        string robotId,
        IReadOnlyDictionary<GridPosition, int>? cellPenalties)
    {
        RobotPlan plan = GetPlanOrThrow(robotId);
        plan.SetAutomaticCellPenalties(
            NormalizeAutomaticCellPenalties(cellPenalties));
    }

    /// <summary>
    /// 释放已失败机器人的旧任务目标，保留其执行失败状态与结果。
    /// </summary>
    /// <remarks>
    /// 用于 TASK 改派：旧机器人不得继续驶向已改派任务的站点，也不得因
    /// 目标切换被伪装成健康空闲车。本操作不改变交通预约和运行状态。
    /// </remarks>
    public bool ReleaseTaskExecutionGoal(string robotId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        RobotPlan plan = GetPlanOrThrow(robotId);
        AgvRobot robot = FindRobot(robotId)
            ?? throw new ArgumentException(
                $"未找到机器人 {robotId}。",
                nameof(robotId));
        if (!robot.IsIdle)
        {
            return false;
        }

        if (plan.State is not (
                DispatchState.ExecutionFailed or
                DispatchState.DeadlockRecoveryFailed))
        {
            return false;
        }

        plan.Execution.ReleaseGoalForTaskReassignment();
        return true;
    }

    /// <summary>
    /// 在交通预约已可靠收缩到当前格后，应用目标切换的执行副作用。
    /// </summary>
    private void ApplyAutomaticGoalSideEffects(
        RobotPlan plan,
        AgvRobot? robot,
        GridPosition goal,
        bool clearBlockedCellObservation,
        IReadOnlyDictionary<GridPosition, int>? cellPenalties = null)
    {
        // 换目标会清空活动路径并释放旧预约，因此必须先停掉仍在执行的位移。
        // 旧实现只停手动动作，自动段继续跑但已丢掉路径与预约，车会进入
        // “物理位置移动、交通表只锁旧格”的脱节状态，最终可能穿过等待车辆。
        // 自动段中途改目标也先停车；随后从实际位置重新规划，是此处唯一安全语义。
        if (robot is { } currentRobot)
        {
            if (!currentRobot.IsIdle)
            {
                currentRobot.Stop();
            }

            _deadlockRecoveryEpisodes.Abort(
                currentRobot.RobotId,
                _tickCount);
        }

        plan.Execution.ResetForAutomaticGoal(goal);
        plan.SetAutomaticCellPenalties(
            NormalizeAutomaticCellPenalties(cellPenalties));
        if (clearBlockedCellObservation)
        {
            plan.Execution.ClearBlockedCellObservation();
        }

        plan.SetDispatchState(DispatchState.Idle);
        plan.Deadlock.ResetForNewContext();
    }

    /// <summary>
    /// 设置目标并准备一条带当前交通版本的完整路径。
    /// </summary>
    /// <remarks>
    /// 路径只进入 EXEC 的待提交槽；真正的活动路径安装仍发生在下一次 SIM 调度遍历中。
    /// 若目标等于当前格或规划失败，返回 null，但目标仍由原 Fleet 时序处理。
    /// </remarks>
    public PreparedPathPlan? SetGoalWithPreparedPath(
        string robotId,
        GridPosition goal,
        bool requireTrafficRevision = true,
        bool requireClearPath = false,
        bool clearBlockedCellObservation = false,
        IReadOnlyDictionary<GridPosition, int>? cellPenalties = null)
    {
        SetGoal(
            robotId,
            goal,
            clearBlockedCellObservation,
            cellPenalties);

        AgvRobot robot = FindRobot(robotId)
            ?? throw new ArgumentException($"未找到机器人 {robotId}。", nameof(robotId));
        if (CellOf(TrackedPoseOf(robot)) is not { } start || start == goal)
        {
            return null;
        }

        PathResult path = PlanPath(robot, start, goal);
        _pathPlanningCount = SaturatingIncrement(_pathPlanningCount);
        if (!path.Success)
        {
            return null;
        }

        var prepared = new PreparedPathPlan(
            start,
            goal,
            _traffic.Revision,
            Array.AsReadOnly(path.Cells.ToArray()),
            requireTrafficRevision,
            requireClearPath);
        _plans[robotId].Execution.StagePath(prepared);
        _preparedPathCount = SaturatingIncrement(_preparedPathCount);
        return prepared;
    }

    /// <summary>
    /// 在不改变目标、活动路径或交通预约的情况下，为 handoff 准备候选路径。
    /// </summary>
    /// <remarks>
    /// 只对已停止的机器人尝试准备。移动中的机器人必须先由目标 handoff 停车，
    /// 再从实际停止位置规划；否则候选起点可能在提交前失效。
    /// </remarks>
    public PreparedPathPlan? TryPrepareHandoffPath(
        string robotId,
        GridPosition goal,
        IReadOnlyDictionary<GridPosition, int>? cellPenalties = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        AgvRobot? robot = FindRobot(robotId);
        if (robot is null ||
            !robot.IsIdle ||
            CellOf(TrackedPoseOf(robot)) is not { } start ||
            start == goal)
        {
            return null;
        }

        PathResult path = PlanPath(
            robot,
            start,
            goal,
            automaticCellPenalties: cellPenalties);
        _pathPlanningCount = SaturatingIncrement(_pathPlanningCount);
        if (!path.Success)
        {
            return null;
        }

        return new PreparedPathPlan(
            start,
            goal,
            _traffic.Revision,
            Array.AsReadOnly(path.Cells.ToArray()));
    }

    /// <summary>只读校验目标 handoff 是否可受理。</summary>
    public bool TryValidateHandoffGoal(
        string robotId,
        GridPosition goal,
        out string? rejection)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        rejection = null;
        AgvRobot? robot = FindRobot(robotId);
        if (robot is null)
        {
            rejection = $"执行层找不到机器人 {robotId}。";
            return false;
        }

        if (!_map.IsWalkable(goal))
        {
            rejection = $"目标格 {goal} 不可通行。";
            return false;
        }

        if (CellOf(TrackedPoseOf(robot)) is not { } currentCell)
        {
            rejection =
                $"机器人 {robotId} 的当前位姿不在有效地图格内。";
            return false;
        }

        if (_traffic.Table.GetOwner(currentCell) is { } owner &&
            !string.Equals(owner, robotId, StringComparison.Ordinal))
        {
            rejection =
                $"机器人 {robotId} 的当前格由 {owner} 持有。";
            return false;
        }

        return true;
    }

    /// <summary>读取批量 handoff 的机器人上下文快照，不修改执行或交通状态。</summary>
    public bool TryCaptureBatchHandoffContext(
        string robotId,
        out BatchHandoffRobotContext context)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        context = default;
        if (!_plans.TryGetValue(robotId, out RobotPlan? plan))
        {
            return false;
        }

        AgvRobot? robot = FindRobot(robotId);
        if (robot is null ||
            CellOf(TrackedPoseOf(robot)) is not { } currentCell)
        {
            return false;
        }

        plan.Execution.TryGetGoal(out GridPosition goal);
        bool hasActivePath = plan.Execution.TryGetActivePath(
            out _,
            out int pathIndex);
        context = new BatchHandoffRobotContext(
            currentCell,
            plan.Execution.HasGoal ? goal : null,
            plan.State,
            _traffic.Revision,
            hasActivePath,
            pathIndex,
            plan.Execution.PeekStagedPath() is not null);
        return true;
    }

    /// <summary>
    /// 先应用整批目标；候选路径在下一拍死锁恢复完成后统一准备。
    /// </summary>
    /// <remarks>
    /// 路径仍处于 staging；下一拍逐车预约前由
    /// <see cref="InstallPendingBatchPaths"/> 一次性安装。
    /// </remarks>
    public void ApplyBatchPathGoals(
        IReadOnlyList<BatchPathGoal> goals,
        BatchPathPreparationScope preparationScope =
            BatchPathPreparationScope.AllRobots)
    {
        ArgumentNullException.ThrowIfNull(goals);
        if (!Enum.IsDefined(preparationScope))
        {
            throw new ArgumentOutOfRangeException(
                nameof(preparationScope),
                preparationScope,
                "批量路径准备范围未定义。");
        }

        EnsureBatchPathGoalsCanBeApplied();

        BatchPathGoal[] snapshot = goals.ToArray();
        var robotIds = new HashSet<string>(StringComparer.Ordinal);
        var applications =
            new List<(BatchPathGoal Goal, RobotPlan Plan, AgvRobot Robot)>(
                snapshot.Length);
        foreach (BatchPathGoal goal in snapshot)
        {
            if (!robotIds.Add(goal.RobotId))
            {
                throw new ArgumentException(
                    $"同一批次重复移交机器人 {goal.RobotId}。",
                    nameof(goals));
            }

            if (!TryValidateHandoffGoal(
                    goal.RobotId,
                    goal.GoalCell,
                    out string? rejection))
            {
                throw new ArgumentException(rejection, nameof(goals));
            }

            AgvRobot robot = FindRobot(goal.RobotId)
                ?? throw new ArgumentException(
                    $"执行层找不到机器人 {goal.RobotId}。",
                    nameof(goals));
            if (CellOf(TrackedPoseOf(robot)) is null)
            {
                throw new ArgumentException(
                    $"机器人 {goal.RobotId} 的当前位姿不在有效地图格内。",
                    nameof(goals));
            }

            applications.Add((
                goal,
                GetPlanOrThrow(goal.RobotId),
                robot));
        }

        foreach (BatchPathGoal parkGoal in snapshot.Where(goal =>
                     goal.ClearBlockedCellObservation))
        {
            if (snapshot.Any(goal =>
                    !string.Equals(
                        goal.RobotId,
                        parkGoal.RobotId,
                        StringComparison.Ordinal) &&
                    goal.GoalCell == parkGoal.GoalCell))
            {
                throw new ArgumentException(
                    $"机器人 {parkGoal.RobotId} 的驻车格 " +
                    $"({parkGoal.GoalCell.Row}, {parkGoal.GoalCell.Column}) " +
                    "与同一批次其它目标冲突。",
                    nameof(goals));
            }
        }

        (BatchPathGoal Goal, RobotPlan Plan, AgvRobot Robot)[] ordered =
            applications
                .OrderBy(application => _robots.FindIndex(robot =>
                    string.Equals(
                        robot.RobotId,
                        application.Goal.RobotId,
                        StringComparison.Ordinal)))
                .ThenBy(
                    application => application.Goal.RobotId,
                    StringComparer.Ordinal)
                .ToArray();

        if (ordered.Length > 0)
        {
            var requests = new List<TrafficReservationRequest>(
                ordered.Length);
            foreach (var application in ordered)
            {
                BatchPathGoal goal = application.Goal;
                GridPosition currentCell = CellOf(application.Robot.Pose)
                    ?? throw new ArgumentException(
                        $"机器人 {goal.RobotId} 的当前位姿不在有效地图格内。",
                        nameof(goals));
                IReadOnlyList<GridPosition> held =
                    _traffic.GetHeldCellsCopy(goal.RobotId);
                if (held is null)
                {
                    throw new InvalidOperationException(
                        $"交通策略为机器人 {goal.RobotId} 返回了 null 持有格副本。");
                }

                if (held.Count == 1 &&
                    held[0] == currentCell &&
                    string.Equals(
                        _traffic.Table.GetOwner(currentCell),
                        goal.RobotId,
                        StringComparison.Ordinal))
                {
                    continue;
                }

                requests.Add(new TrafficReservationRequest(
                    goal.RobotId,
                    new[] { currentCell }));
            }

            if (requests.Count > 0)
            {
                if (_traffic is not ITrafficPolicyBatchReservation transactional)
                {
                    throw new InvalidOperationException(
                        "当前交通策略不支持批量目标所需的原子预约提交，批次已在产生执行副作用前拒绝。");
                }

                (string RobotId, GridPosition[] Cells)[] heldBefore =
                    CaptureBatchHeldCells(requests);
                IReadOnlyDictionary<string, string[]> waitBefore =
                    CaptureWaitEdges();
                long revisionBeforeBatch = _traffic.Revision;
                TrafficBatchReservationResult reservation =
                    transactional.TryReserveBatch(requests);
                reservation.ValidateFor(requests, nameof(reservation));
                if (!reservation.IsGranted)
                {
                    if (_traffic.Revision != revisionBeforeBatch)
                    {
                        throw new InvalidOperationException(
                            "批量交通预约拒绝后不得改变交通版本。");
                    }

                    EnsureBatchHeldCellsUnchanged(heldBefore);
                    EnsureWaitEdgesUnchanged(waitBefore);
                    string failedRobotId =
                        requests[reservation.FailedRequestIndex].RobotId;
                    throw new InvalidOperationException(
                        $"批量目标无法把 {failedRobotId} 的交通预约原子收缩到当前格，" +
                        "全部目标和执行状态保持不变。");
                }

                if (revisionBeforeBatch == long.MaxValue ||
                    _traffic.Revision != revisionBeforeBatch + 1)
                {
                    throw new InvalidOperationException(
                        "成功的批量交通预约必须恰好推进一次交通版本。");
                }

                foreach (TrafficReservationRequest request in requests)
                {
                    IReadOnlyList<GridPosition> heldAfter =
                        _traffic.GetHeldCellsCopy(request.RobotId) ??
                        throw new InvalidOperationException(
                            $"交通策略在批量成功后返回了 null 持有格副本：{request.RobotId}。");
                    if (!new HashSet<GridPosition>(heldAfter)
                            .SetEquals(request.Cells))
                    {
                        throw new InvalidOperationException(
                            $"交通策略批量成功后未把机器人 {request.RobotId} " +
                            "的持有格收敛到请求集合。");
                    }
                }

                IReadOnlyDictionary<string, string[]> waitAfter =
                    CaptureWaitEdges();
                foreach (TrafficReservationRequest request in requests)
                {
                    if (waitAfter.ContainsKey(request.RobotId))
                    {
                        throw new InvalidOperationException(
                            $"交通策略批量成功后仍保留机器人 " +
                            $"{request.RobotId} 的等待边。");
                    }
                }
            }
        }

        // 交通事务成功后，执行状态更新不再调用外部策略。
        for (int index = 0; index < ordered.Length; index++)
        {
            var application = ordered[index];
            try
            {
                ApplyAutomaticGoalSideEffects(
                    application.Plan,
                    application.Robot,
                    application.Goal.GoalCell,
                    application.Goal.ClearBlockedCellObservation,
                    application.Goal.CellPenalties);
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException(
                    "BATCH_GOAL_SIDE_EFFECT_FAILED: 交通事务已提交，" +
                    $"机器人 {application.Goal.RobotId} 在批次第 " +
                    $"{index + 1}/{ordered.Length} 项应用目标副作用时失败；" +
                    $"此前已应用 {index} 项。",
                    ex);
            }
        }

        _pendingBatchPathGoals.Clear();
        _pendingBatchPathGoals.AddRange(
            ordered.Select(application => application.Goal));
        _pendingBatchPathPreparationScope = preparationScope;
    }

    private (string RobotId, GridPosition[] Cells)[] CaptureBatchHeldCells(
        IReadOnlyList<TrafficReservationRequest> requests) =>
        requests.Select(request =>
        {
            IReadOnlyList<GridPosition> held =
                _traffic.GetHeldCellsCopy(request.RobotId) ??
                throw new InvalidOperationException(
                    $"交通策略返回了 null 持有格副本：{request.RobotId}。");
            return (request.RobotId, held.ToArray());
        }).ToArray();

    private void EnsureBatchHeldCellsUnchanged(
        IReadOnlyList<(string RobotId, GridPosition[] Cells)> before)
    {
        foreach ((string robotId, GridPosition[] expected) in before)
        {
            IReadOnlyList<GridPosition> actual =
                _traffic.GetHeldCellsCopy(robotId) ??
                throw new InvalidOperationException(
                    $"交通策略在批量拒绝后返回了 null 持有格副本：{robotId}。");
            if (!new HashSet<GridPosition>(actual).SetEquals(expected))
            {
                throw new InvalidOperationException(
                    $"交通策略拒绝批量预约后改变了机器人 {robotId} 的持有格。");
            }
        }
    }

    private void EnsureWaitEdgesUnchanged(
        IReadOnlyDictionary<string, string[]> expected)
    {
        IReadOnlyDictionary<string, string[]> actual = CaptureWaitEdges();
        if (actual.Count != expected.Count ||
            !actual.Keys.ToHashSet(StringComparer.Ordinal).SetEquals(expected.Keys))
        {
            throw new InvalidOperationException(
                "交通策略拒绝批量预约后改变了等待边集合。");
        }

        foreach ((string robotId, IReadOnlyList<string> blockers) in expected)
        {
            if (actual[robotId] is not { } actualBlockers ||
                !new HashSet<string>(actualBlockers, StringComparer.Ordinal)
                    .SetEquals(blockers))
            {
                throw new InvalidOperationException(
                    $"交通策略拒绝批量预约后改变了机器人 {robotId} 的等待边。");
            }
        }
    }

    private IReadOnlyDictionary<string, string[]> CaptureWaitEdges()
    {
        IReadOnlyDictionary<string, IReadOnlyList<string>> raw =
            _traffic.GetWaitForEdgesCopy() ??
            throw new InvalidOperationException(
                "交通策略返回了 null 等待边副本。");
        return raw.ToDictionary(
            pair => pair.Key,
            pair => pair.Value?.ToArray() ??
                throw new InvalidOperationException(
                    $"交通策略为等待者 {pair.Key} 返回了 null 阻塞方列表。"),
            StringComparer.Ordinal);
    }

    internal void EnsureBatchPathGoalsCanBeApplied()
    {
        if (_pendingBatchPathRobotIds.Count > 0 ||
            _pendingBatchPathGoals.Count > 0)
        {
            throw new InvalidOperationException(
                "上一批候选路径尚未被下一拍消费。");
        }
    }

    /// <summary>在下一拍死锁恢复后、逐车预约前统一准备候选路径。</summary>
    private void PreparePendingBatchPaths()
    {
        if (_pendingBatchPathGoals.Count == 0)
        {
            return;
        }

        _batchPlanningShadow =
            new Dictionary<string, IReadOnlyList<GridPosition>>(
                StringComparer.Ordinal);
        _batchPlanningSegmentOwners =
            new Dictionary<GridPosition, string>();
        try
        {
            string? selectedFrontierRobotId = null;
            if (_pendingBatchPathPreparationScope ==
                BatchPathPreparationScope.SelectedFrontier)
            {
                selectedFrontierRobotId = SelectPendingBatchFrontier();
                if (selectedFrontierRobotId is null)
                {
                    return;
                }
            }

            foreach (BatchPathGoal goal in _pendingBatchPathGoals)
            {
                if (selectedFrontierRobotId is { } selected &&
                    !string.Equals(
                        goal.RobotId,
                        selected,
                        StringComparison.Ordinal))
                {
                    continue;
                }

                AgvRobot robot = FindRobot(goal.RobotId)
                    ?? throw new InvalidOperationException(
                        $"批量 handoff 后找不到机器人 {goal.RobotId}。");
                if (!robot.IsIdle ||
                    CellOf(TrackedPoseOf(robot)) is not { } start ||
                    start == goal.GoalCell)
                {
                    continue;
                }

                bool isSelectedFrontier =
                    selectedFrontierRobotId is not null;
                if (isSelectedFrontier)
                {
                    _frontierPathPlanningCount = SaturatingIncrement(
                        _frontierPathPlanningCount);
                }

                PathResult path = PlanPath(robot, start, goal.GoalCell);
                _pathPlanningCount = SaturatingIncrement(_pathPlanningCount);
                if (!path.Success)
                {
                    continue;
                }

                IReadOnlyList<GridPosition> immutablePath =
                    Array.AsReadOnly(path.Cells.ToArray());
                var prepared = new PreparedPathPlan(
                    start,
                    goal.GoalCell,
                    _traffic.Revision,
                    immutablePath);
                PathExecutionController execution =
                    _plans[goal.RobotId].Execution;
                ExecutionSegmentPlan firstSegment = execution.PlanSegment(
                    immutablePath,
                    0,
                    _tuning.SegmentReservationCells,
                    _intersections.ProtectedIntersectionCells,
                    _tuning.MaxReservationCells);
                execution.StagePath(prepared);
                _batchPlanningShadow[goal.RobotId] = immutablePath;
                bool canReserveFirstSegment = firstSegment.Cells.All(cell =>
                    _traffic.Table.GetOwner(cell) is not { } trafficOwner ||
                    string.Equals(
                        trafficOwner,
                        goal.RobotId,
                        StringComparison.Ordinal));
                canReserveFirstSegment &= firstSegment.Cells.All(cell =>
                    !_batchPlanningSegmentOwners.TryGetValue(
                        cell,
                        out string? batchOwner) ||
                    string.Equals(
                        batchOwner,
                        goal.RobotId,
                        StringComparison.Ordinal));
                if (canReserveFirstSegment)
                {
                    foreach (GridPosition cell in firstSegment.Cells)
                    {
                        _batchPlanningSegmentOwners[cell] = goal.RobotId;
                    }
                }

                _pendingBatchPathRobotIds.Add(goal.RobotId);
                _preparedPathCount = SaturatingIncrement(_preparedPathCount);
                if (isSelectedFrontier)
                {
                    _frontierPathAcceptedCount = SaturatingIncrement(
                        _frontierPathAcceptedCount);
                }
            }
        }
        finally
        {
            _pendingBatchPathGoals.Clear();
            _pendingBatchPathPreparationScope =
                BatchPathPreparationScope.AllRobots;
            _batchPlanningShadow = null;
            _batchPlanningSegmentOwners = null;
        }
    }

    private string? SelectPendingBatchFrontier()
        => SelectExecutionPreparationFrontier(_pendingBatchPathGoals);

    internal string? SelectExecutionPreparationFrontier(
        IReadOnlyList<BatchPathGoal> goals)
    {
        var candidates = new List<ExecutionPreparationCandidate>(
            goals.Count);
        foreach (BatchPathGoal goal in goals)
        {
            AgvRobot? robot = FindRobot(goal.RobotId);
            if (robot is not { IsIdle: true } ||
                CellOf(TrackedPoseOf(robot)) is not { } start ||
                start == goal.GoalCell ||
                !_plans.TryGetValue(goal.RobotId, out RobotPlan? plan))
            {
                continue;
            }

            long waitingSince = plan.Execution.TryGetWaiting(
                out ExecutionWaitObservation waitingObservation) &&
                waitingObservation.SinceTick >= 0
                    ? waitingObservation.SinceTick
                    : long.MaxValue;
            candidates.Add(new ExecutionPreparationCandidate(
                goal.RobotId,
                Math.Max(0, _robots.FindIndex(candidate =>
                    string.Equals(
                        candidate.RobotId,
                        goal.RobotId,
                        StringComparison.Ordinal))),
                waitingSince,
                _robotTaskPriority(goal.RobotId)));
        }

        if (candidates.Count == 0)
        {
            return null;
        }

        IReadOnlyList<ExecutionPreparationCandidate> snapshot =
            Array.AsReadOnly(candidates.ToArray());
        ExecutionPreparationFrontierRequestValidation.Validate(snapshot);
        if (_executionPreparationFrontierPolicy is null)
        {
            return snapshot
                .OrderBy(candidate => candidate.DispatchOrder)
                .ThenBy(candidate => candidate.RobotId, StringComparer.Ordinal)
                .First()
                .RobotId;
        }

        ExecutionPreparationCandidate selected =
            _executionPreparationFrontierPolicy.SelectFrontier(snapshot);
        if (!snapshot.Contains(selected))
        {
            throw new InvalidOperationException(
                "路径准备前沿策略返回了批量请求之外的机器人。");
        }

        return selected.RobotId;
    }

    /// <summary>在逐车预约前一次性安装同一批候选路径。</summary>
    private void InstallPendingBatchPaths()
    {
        if (_pendingBatchPathRobotIds.Count == 0)
        {
            return;
        }

        var candidates = new List<(
            string RobotId,
            RobotPlan Plan,
            PreparedPathPlan Path)>(
            _pendingBatchPathRobotIds.Count);
        bool allCompatible = true;
        foreach (string robotId in _pendingBatchPathRobotIds)
        {
            RobotPlan plan = _plans[robotId];
            PreparedPathPlan? prepared = plan.Execution.PeekStagedPath();
            AgvRobot? robot = FindRobot(robotId);
            GridPosition? currentCell = robot is null
                ? null
                : CellOf(TrackedPoseOf(robot));
            bool compatible =
                prepared is not null &&
                plan.Execution.TryGetGoal(out GridPosition currentGoal) &&
                currentGoal == prepared.GoalCell &&
                currentCell == prepared.StartCell &&
                prepared.RequireTrafficRevision &&
                prepared.TrafficRevision == _traffic.Revision;
            if (!compatible)
            {
                allCompatible = false;
            }

            if (prepared is not null)
            {
                candidates.Add((robotId, plan, prepared));
            }
        }

        if (allCompatible)
        {
            foreach ((
                         string robotId,
                         RobotPlan plan,
                         PreparedPathPlan path) in candidates)
            {
                InstallFleetExecutablePath(
                    robotId,
                    plan,
                    path.Cells,
                    FleetPathInstallSource.BatchPlanning);
                plan.Execution.ClearStagedPath();
            }

            _preparedPathAcceptedCount = SaturatingAdd(
                _preparedPathAcceptedCount,
                candidates.Count);
        }
        else
        {
            foreach ((
                         _,
                         RobotPlan plan,
                         _) in candidates)
            {
                plan.Execution.ClearStagedPath();
            }

            _preparedPathRejectedCount = SaturatingAdd(
                _preparedPathRejectedCount,
                candidates.Count);
        }

        _pendingBatchPathRobotIds.Clear();
    }

    /// <summary>
    /// 安装调用方已确认的完整路径，不发起新的路径搜索。
    /// </summary>
    public bool TrySetGoalWithConfirmedPath(
        string robotId,
        PreparedPathPlan path,
        out string? rejection,
        bool clearBlockedCellObservation = false) =>
        TrySetGoalWithConfirmedPathCore(
            robotId,
            path,
            out rejection,
            clearBlockedCellObservation,
            requireTrafficRevision: true,
            requireClearPath: false,
            requireClearPrefixCells: 0);

    /// <summary>
    /// 安装确认路径；允许交通版本推进，但安装前要求整条路径逐格无他人持有。
    /// </summary>
    public bool TrySetGoalWithRebindableConfirmedPath(
        string robotId,
        PreparedPathPlan path,
        out string? rejection,
        bool clearBlockedCellObservation = false) =>
        TrySetGoalWithConfirmedPathCore(
            robotId,
            path,
            out rejection,
            clearBlockedCellObservation,
            requireTrafficRevision: false,
            requireClearPath: true,
            requireClearPrefixCells: 0);

    /// <summary>
    /// 安装确认路径；允许交通版本推进，但要求起点后的指定格数当前无他人持有。
    /// </summary>
    public bool TrySetGoalWithPrefixRebindableConfirmedPath(
        string robotId,
        PreparedPathPlan path,
        int clearPrefixCells,
        out string? rejection,
        bool clearBlockedCellObservation = false)
    {
        if (clearPrefixCells < 1)
        {
            rejection = "确认路径重绑定的前置清除格数无效。";
            return false;
        }

        int effectiveClearPrefixCells = Math.Min(
            clearPrefixCells,
            Math.Max(0, path.Cells.Count - 1));

        return TrySetGoalWithConfirmedPathCore(
            robotId,
            path,
            out rejection,
            clearBlockedCellObservation,
            requireTrafficRevision: false,
            requireClearPath: false,
            requireClearPrefixCells: effectiveClearPrefixCells);
    }

    private bool TrySetGoalWithConfirmedPathCore(
        string robotId,
        PreparedPathPlan path,
        out string? rejection,
        bool clearBlockedCellObservation,
        bool requireTrafficRevision,
        bool requireClearPath,
        int requireClearPrefixCells)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        ArgumentNullException.ThrowIfNull(path);
        rejection = null;

        AgvRobot robot = FindRobot(robotId)
            ?? throw new ArgumentException($"未找到机器人 {robotId}。", nameof(robotId));
        if (CellOf(TrackedPoseOf(robot)) is not { } currentCell)
        {
            rejection = "当前位姿在地图范围之外。";
            return false;
        }

        if (path.StartCell != currentCell)
        {
            rejection =
                $"确认路径起点 {path.StartCell} 与当前格 {currentCell} 不一致。";
            return false;
        }

        if (path.Cells is null ||
            path.Cells.Count == 0 ||
            path.Cells[0] != path.StartCell ||
            path.Cells[^1] != path.GoalCell)
        {
            rejection = "确认路径的首尾格与起点或目标不一致。";
            return false;
        }

        if (path.TrafficRevision < 0)
        {
            rejection = "确认路径的交通版本不能为负。";
            return false;
        }

        if (path.Cells.Any(cell => !_map.IsWalkable(cell)))
        {
            rejection = "确认路径包含不可通行格。";
            return false;
        }

        for (int i = 1; i < path.Cells.Count; i++)
        {
            GridPosition previous = path.Cells[i - 1];
            GridPosition current = path.Cells[i];
            if (Math.Abs((long)previous.Row - current.Row) +
                Math.Abs((long)previous.Column - current.Column) != 1)
            {
                rejection = "确认路径不是四邻接连续格序列。";
                return false;
            }
        }

        if (path.FixedLaneExemptionGrantToken > 0)
        {
            _fixedLaneExemptionRouteTokens[robotId] =
                path.FixedLaneExemptionGrantToken;
        }
        SetGoal(
            robotId,
            path.GoalCell,
            clearBlockedCellObservation,
            preserveFixedLaneExemptionGrantToken:
                path.FixedLaneExemptionGrantToken);
        _plans[robotId].Execution.StagePath(path with
        {
            RequireTrafficRevision = requireTrafficRevision,
            RequireClearPath = requireClearPath,
            RequireClearPrefixCells = requireClearPrefixCells,
        });
        if (path.FixedLaneExemptionGrantToken > 0)
        {
            _fixedLaneExemptionRouteTokens[robotId] =
                path.FixedLaneExemptionGrantToken;
        }
        _preparedPathCount = SaturatingIncrement(_preparedPathCount);
        return true;
    }

    /// <summary>
    /// 开始一次手动长按转向：按下发送长转角，松开发送零值停止。
    /// </summary>
    /// <param name="robotId">目标机器人。</param>
    /// <param name="direction">+1 顺时针（右转），−1 逆时针（左转）。</param>
    /// <returns>确实开始旋转返回 true。</returns>
    /// <remarks>
    /// 按下时向设备端口发送一条很大的有符号转角；松开时再发送 Turn(0)。
    /// 命令仍属于 <see cref="RobotCommand.Turn"/>，不绕过设备边界。
    /// <para>
    /// 转向不改变占据的格，所以不需要申请新格；但仍要把旧段原子收缩到脚下这一格：
    /// 否则一条已经不再需要的走廊会被这台车锁着。
    /// </para>
    /// </remarks>
    public bool BeginManualTurn(string robotId, int direction) =>
        TryBeginManualTurn(robotId, direction).IsAccepted;

    /// <summary>开始手动长按转向并返回稳定受理或拒绝结果。</summary>
    public ManualCommandExecutionResult TryBeginManualTurn(
        string robotId,
        int direction)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);

        if (direction is not (1 or -1))
        {
            throw new ArgumentOutOfRangeException(nameof(direction), direction, "转向方向只能是 1 或 -1。");
        }

        AgvRobot robot = FindRobot(robotId)
            ?? throw new ArgumentException($"未找到机器人 {robotId}。", nameof(robotId));

        RobotPlan plan = _plans[robotId];
        if (plan.State is
            DispatchState.DeadlockRecoveryFailed or
            DispatchState.ExecutionFailed)
        {
            return ManualCommandExecutionResult.Rejected(
                "MANUAL_ROBOT_UNAVAILABLE",
                $"机器人 {robotId} 当前处于 {plan.State}，不接受手动转向。");
        }

        if (CellOf(TrackedPoseOf(robot)) is not { } currentCell)
        {
            return ManualCommandExecutionResult.Rejected(
                "MANUAL_POSE_INVALID",
                $"机器人 {robotId} 当前位姿不在有效地图格内。");
        }

        ReservationResult reservation = TryReserveTraffic(
            robotId,
            new[] { currentCell },
            recordWaitRelation: false);
        if (!reservation.IsGranted)
        {
            return ManualCommandExecutionResult.Rejected(
                "MANUAL_RESERVATION_FAILED",
                reservation.BlockingRobotId is null
                    ? "无法保留机器人当前格。"
                    : $"当前格被机器人 {reservation.BlockingRobotId} 占用。",
                reservation.BlockingRobotId);
        }

        bool hadManualTurnStart =
            plan.Execution.TryGetManualTurnStart(out double manualTurnStart);
        ClearPlanForManualTakeover(robot.RobotId, plan);
        if (hadManualTurnStart)
        {
            plan.Execution.TrackManualTurnStart(manualTurnStart);
        }
        else
        {
            plan.Execution.TrackManualTurnStart(
                TrackedPoseOf(robot).ThetaRadians);
        }

        // 持续转向期间不能报空闲：快照会被界面当成「没在做事」，
        // 而调度器也把 Idle 当成可分配任务的车，会在人正在转车头时派一单下来。
        DeviceCommandResult result = plan.Execution.SubmitCommand(
            ManualMotionCommandPolicy.CreateTurnHold(direction));
        if (!result.IsAccepted)
        {
            RejectManualCommand(robot, plan, result);
            string code = DeviceFailureCodes.From(result.Acceptance);
            return ManualCommandExecutionResult.Rejected(
                code,
                string.IsNullOrWhiteSpace(result.Reason)
                    ? code
                    : result.Reason);
        }

        plan.SetDispatchState(DispatchState.Executing);
        return ManualCommandExecutionResult.Accepted;
    }

    /// <summary>
    /// 结束手动长按转向：发送 Turn(0)，停在当前真实角度。
    /// </summary>
    /// <param name="robotId">目标机器人。</param>
    /// <param name="turnedDegrees">本次实际转过的角度，单位度，带符号（正为顺时针）。</param>
    /// <returns>确实打断了一次持续旋转返回 true。</returns>
    public bool EndManualTurn(string robotId, out double turnedDegrees)
    {
        return TryEndManualTurn(robotId, out turnedDegrees).IsAccepted;
    }

    /// <summary>结束手动长按转向并返回稳定结果。</summary>
    public ManualCommandExecutionResult TryEndManualTurn(
        string robotId,
        out double turnedDegrees)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        turnedDegrees = 0.0;

        AgvRobot robot = FindRobot(robotId)
            ?? throw new ArgumentException($"未找到机器人 {robotId}。", nameof(robotId));
        RobotPlan plan = _plans[robotId];

        if (!robot.Rotation.IsRotating ||
            robot.ActiveMotion != ActiveMotion.Turning)
        {
            return ManualCommandExecutionResult.Rejected(
                "MANUAL_TURN_NOT_ACTIVE",
                "机器人当前没有进行手动转向。");
        }

        double startRadians =
            plan.Execution.TryGetManualTurnStart(out double trackedStart)
                ? trackedStart
                : robot.Rotation.StartRadians;
        turnedDegrees = Pose2D.ShortestDeltaRadians(
            startRadians,
            TrackedPoseOf(robot).ThetaRadians) * 180.0 / Math.PI;

        DeviceCommandResult result = plan.Execution.SubmitCommand(
            ManualMotionCommandPolicy.CreateTurnStop());
        if (!result.IsAccepted)
        {
            RejectManualCommand(robot, plan, result);
            string code = DeviceFailureCodes.From(result.Acceptance);
            return ManualCommandExecutionResult.Rejected(
                code,
                string.IsNullOrWhiteSpace(result.Reason)
                    ? code
                    : result.Reason);
        }

        plan.Execution.ClearManualTurnStart();
        plan.SetDispatchState(DispatchState.Idle);
        return ManualCommandExecutionResult.Accepted;
    }

    /// <summary>推进一步：死锁恢复 → 规划 → 预约 → 下发 → 推进物理。</summary>
    public void Step()
    {
        if (_tickCount == long.MaxValue ||
            !double.IsFinite(_simulatedSeconds) ||
            _simulatedSeconds > double.MaxValue - StepSeconds)
        {
            throw new InvalidOperationException(
                "仿真 tick 或仿真时间已达到可表示上限。");
        }

        _planOwnership.BeginScheduling(
            _enforcePlanContentOwnership
                ? "FLEET-OWNED"
                : $"FLEET-{_tickCount}",
            _traffic.Revision,
            _tickCount);

        // 非环阻塞的兜底必须放在最前：PlanDeadlockRecovery 在「没有环」时会立刻 return，
        // 而恰恰是这种情况下等待方会被无声地永久挂住。
        EnforceBlockedStallWatchdog();

        // 死锁恢复要在调度循环之前决定：本 tick 的退让动作必须优先于新的前进申请，
        // 否则被阻塞方会在受害者释放格之前又白白失败一次。
        PlanDeadlockRecovery();

        // 同一批候选必须在任何机器人开始新增预约前一起安装；
        // 否则先执行的车会推进交通版本，使后执行车的候选全部失配。
        PreparePendingBatchPaths();
        InstallPendingBatchPaths();

        // 跨拍租约依赖真实剩余路径。上一拍完成的移动段若等到执行阶段才结算，
        // 调度器看到的是旧游标和已经走过的格，会为错误的前视窗口发租约。
        SynchronizeCompletedSegmentsForLeaseScheduling();

        // 先由全局调度器决定所有车辆本拍的处理顺序与是否允许新增预约，
        // 再按该顺序提交到交通仲裁。调度器不直接占格，TrafficController 仍是安全真值。
        PrepareTrafficRouteCandidates();
        AdvanceTrafficDispatch();

        // 滚动前视在这里续约而不是靠界面按帧调用：一帧可能推进多个 tick，
        // 界面也可能掉帧。续约必须在每个 tick 的推进之前完成，
        // 当 tick 的位移才会按延长后的目标积分，速度曲线不出现断点。
        foreach (AgvRobot robot in _robots)
        {
            RenewManualForwardLookahead(robot, _plans[robot.RobotId]);
        }

        foreach (AgvRobot robot in _robots)
        {
            if (_plans[robot.RobotId].State == DispatchState.Waiting)
            {
                _waitingRobotTicks =
                    SaturatingIncrement(_waitingRobotTicks);
            }
        }

        foreach (AgvRobot robot in _robots)
        {
            Pose2D before = TrackedPoseOf(robot);
            RobotMotionDelta delta = robot.AdvanceMotion(StepSeconds);
            _tracks[robot.RobotId].ApplyMotionDelta(delta);
            robot.ApplyMotionDelta(delta);
            Pose2D after = _tracks[robot.RobotId].TrackedPose;

            _totalDrivingDistanceMeters = SaturatingAdd(
                _totalDrivingDistanceMeters,
                before.DistanceTo(after));
            _totalTurnDegrees = SaturatingAdd(
                _totalTurnDegrees,
                Math.Abs(
                    Pose2D.ShortestDeltaRadians(
                        before.ThetaRadians,
                        after.ThetaRadians)) *
                180.0 / Math.PI);
        }

        ObservePostPhysicalHandoff();
        ObservePostPhysicalPrefixRelease();
        ObserveReservationWidth();
        CommitObservedPlanContentIfRequired();
        _tickCount++;
        _simulatedSeconds += StepSeconds;
        ObserveDynamicTrafficBatchProgression();
        ObserveTrafficBatchProgressionShadow();
    }

    private void ObserveDynamicTrafficBatchProgression()
    {
        if (_traffic is not IDynamicTrafficBatchProgressionTickObserver
                observer)
        {
            return;
        }
        var robots = new List<TrafficBatchObservedRobot>(_robots.Count);
        foreach (AgvRobot robot in _robots.OrderBy(
                     item => item.RobotId,
                     StringComparer.Ordinal))
        {
            GridPosition? cell = CellOf(TrackedPoseOf(robot));
            robots.Add(new TrafficBatchObservedRobot(
                robot.RobotId,
                cell ?? default,
                cell is { } known
                    ? _traffic.Table.GetOwner(known)
                    : null,
                cell is not null));
        }
        observer.ObservePositions(
            _tickCount,
            Array.AsReadOnly(robots.ToArray()));
    }

    private void ObservePostPhysicalHandoff()
    {
        if (_traffic is not IPostPhysicalHandoffObserver observer)
        {
            return;
        }
        var robots = new List<TrafficBatchObservedRobot>(_robots.Count);
        foreach (AgvRobot robot in _robots.OrderBy(
                     item => item.RobotId,
                     StringComparer.Ordinal))
        {
            GridPosition? cell = CellOf(TrackedPoseOf(robot));
            robots.Add(new TrafficBatchObservedRobot(
                robot.RobotId,
                cell ?? default,
                cell is { } known
                    ? _traffic.Table.GetOwner(known)
                    : null,
                cell is not null));
        }
        observer.ObservePhysicalPositions(
            _tickCount,
            Array.AsReadOnly(robots.ToArray()),
            request =>
                _plans.TryGetValue(
                    request.FollowerRobotId,
                    out RobotPlan? plan)
                && plan.Execution.TrafficSchedulingDeferSinceTick
                    != _tickCount
                && plan.Execution.IsCurrentWaitingTrafficRequest(
                    request.LeaderRobotId,
                    request.BlockingCell,
                    request.Segment));
    }

    private void ObservePostPhysicalPrefixRelease()
    {
        if (_traffic is not IPostPhysicalPrefixReleaseObserver observer)
        {
            return;
        }
        var robots = new List<TrafficBatchObservedRobot>(
            _robots.Count);
        foreach (AgvRobot robot in _robots.OrderBy(
                     item => item.RobotId,
                     StringComparer.Ordinal))
        {
            GridPosition? cell = CellOf(TrackedPoseOf(robot));
            robots.Add(new TrafficBatchObservedRobot(
                robot.RobotId,
                cell ?? default,
                cell is { } known
                    ? _traffic.Table.GetOwner(known)
                    : null,
                cell is not null));
        }
        observer.ObservePhysicalPositions(
            Array.AsReadOnly(robots.ToArray()),
            IsCellNeededByOtherActiveRoute);
    }

    private void CaptureTrafficDemandCommitments(
        TrafficSchedulingRequest request)
    {
        var snapshot =
            new Dictionary<string, HashSet<GridPosition>>(
                StringComparer.Ordinal);
        foreach (TrafficSchedulingRobotContext robot in request.Robots)
        {
            var cells = new HashSet<GridPosition>();
            cells.UnionWith(robot.RemainingPathCells);
            if (robot.RequestedSegment is { } requested)
            {
                cells.UnionWith(requested);
            }
            foreach (TrafficRouteCandidate candidate in
                     robot.RouteCandidates)
            {
                cells.UnionWith(candidate.Cells);
            }
            snapshot[robot.RobotId] = cells;
        }
        foreach ((string robotId, RobotPlan plan) in _plans)
        {
            if (!snapshot.TryGetValue(
                    robotId,
                    out HashSet<GridPosition>? cells))
            {
                cells = new HashSet<GridPosition>();
                snapshot[robotId] = cells;
            }
            if (plan.Execution.PeekStagedPath() is { } staged)
            {
                cells.UnionWith(staged.Cells);
            }
            if (plan.Execution.TryGetActivePath(
                    out IReadOnlyList<GridPosition> route,
                    out int pathIndex))
            {
                for (int index = Math.Max(0, pathIndex);
                     index < route.Count;
                     index++)
                {
                    cells.Add(route[index]);
                }
            }
        }
        _trafficDemandCommitments = snapshot;
        _trafficDemandCommitmentTick = _tickCount;
    }

    private bool IsCellNeededByOtherActiveRoute(
        string ownerRobotId,
        GridPosition cell)
    {
        if (_taskRouteDemandCommitments is { } tasks)
        {
            if (!tasks.IsUsableAt(_tickCount)
                || tasks.Cells.Contains(cell))
            {
                return true;
            }
        }
        if (_trafficDemandCommitmentTick != _tickCount)
        {
            return true;
        }
        foreach ((string robotId, HashSet<GridPosition> committed) in
                 _trafficDemandCommitments)
        {
            if (!string.Equals(
                    robotId,
                    ownerRobotId,
                    StringComparison.Ordinal)
                && committed.Contains(cell))
            {
                return true;
            }
        }
        return false;
    }

    private void ObserveTrafficBatchProgressionShadow()
    {
        if (_trafficBatchShadowObserver is null)
        {
            return;
        }
        try
        {
            TrafficBatchObservedRobot[] robots = _robots
                .OrderBy(item => item.RobotId, StringComparer.Ordinal)
                .Select(robot =>
                {
                    GridPosition? cell = CellOf(TrackedPoseOf(robot));
                    return new TrafficBatchObservedRobot(
                        robot.RobotId,
                        cell ?? default,
                        cell is { } known
                            ? _traffic.Table.GetOwner(known)
                            : null,
                        cell is not null);
                })
                .ToArray();
            _trafficBatchShadowObserver.Observe(
                new TrafficBatchShadowTick(
                    _tickCount,
                    Array.AsReadOnly(robots)));
        }
        catch
        {
            // 影子观察不是生产推进条件：故障只计数，不改变本拍任何运行状态。
            _trafficBatchShadowObserverFailureCount =
                SaturatingIncrement(
                    _trafficBatchShadowObserverFailureCount);
        }
    }

    private void SynchronizeCompletedSegmentsForLeaseScheduling()
    {
        if (_timeWindowLeaseValidator is null)
        {
            return;
        }

        foreach (AgvRobot robot in _robots)
        {
            RobotPlan plan = _plans[robot.RobotId];
            if (!robot.IsIdle ||
                !plan.Execution.State.SegmentMoving)
            {
                continue;
            }

            plan.Execution.CompleteMovingSegment(
                CellOf(TrackedPoseOf(robot)));
        }
    }

    private void CommitObservedPlanContentIfRequired()
    {
        if (!_enforcePlanContentOwnership)
        {
            return;
        }

        var robots = new List<FleetPlanRobotContent>();
        foreach (AgvRobot robot in _robots
                     .OrderBy(item => item.RobotId, StringComparer.Ordinal))
        {
            RobotPlan plan = _plans[robot.RobotId];
            bool hasActivePath = plan.Execution.TryGetActivePath(
                out _,
                out _);

            IReadOnlyList<GridPosition> path;
            if (hasActivePath)
            {
                path = plan.Execution.GetRemainingPathCopy();
            }
            else
            {
                GridPosition? current =
                    CellOf(TrackedPoseOf(robot))
                    ?? ReadHeldCells(robot.RobotId).FirstOrDefault();
                if (current is null)
                {
                    continue;
                }
                path = new[] { current.Value };
            }

            FleetPathInstallSource source =
                _planOwnership.GetGrant(robot.RobotId)?.Source
                ?? (hasActivePath
                    ? FleetPathInstallSource.AutomaticPlanning
                    : FleetPathInstallSource.EventReplan);
            string? waitForRobotId = null;
            if (plan.Execution.TryGetWaiting(
                    out ExecutionWaitObservation waiting)
                && waiting.SinceTick >= 0)
            {
                waitForRobotId = waiting.BlockingRobotId;
            }
            robots.Add(new FleetPlanRobotContent(
                robot.RobotId,
                source,
                path,
                waitForRobotId));
        }

        FleetPlanContentSnapshot? previous =
            _planOwnership.CommittedSnapshot;
        var exited = previous is null
            ? Array.Empty<string>()
            : previous.Robots
                .Select(robot => robot.RobotId)
                .Except(
                    robots.Select(robot => robot.RobotId),
                    StringComparer.Ordinal)
                .ToArray();
        var next = new FleetPlanContentSnapshot(
            "FLEET-OWNED",
            _planOwnership.PlanRevision,
            _traffic.Revision,
            _tickCount,
            Array.AsReadOnly(robots.ToArray()));
        if (_trafficScheduler is
            IFleetPlanContentConstraintPolicy constraintPolicy)
        {
            FleetPlanContentValidation constrained =
                constraintPolicy.Validate(next);
            if (!constrained.IsValid)
            {
                _planContentCommitRejectedCount =
                    SaturatingIncrement(
                        _planContentCommitRejectedCount);
                return;
            }
        }
        if (!_planOwnership.TryReplaceSnapshot(
                next,
                exited,
                out FleetPlanContentValidation validation))
        {
            _planContentCommitRejectedCount =
                SaturatingIncrement(_planContentCommitRejectedCount);
            return;
        }
    }

    private void ObserveReservationWidth()
    {
        foreach (AgvRobot robot in _robots)
        {
            IReadOnlyList<GridPosition>? held =
                _traffic.GetHeldCells(robot.RobotId);
            if (held is null)
            {
                throw new InvalidOperationException(
                    $"交通策略为机器人 {robot.RobotId} 返回了 null 持有格视图。");
            }

            _maximumReservedPathCells = Math.Max(
                _maximumReservedPathCells,
                held.Count);
        }
    }

    private void PrepareTrafficRouteCandidates()
    {
        _trafficRouteCandidates.Clear();
        if (!_trafficScheduler.AllocatesRoutes)
        {
            return;
        }

        var demand = new Dictionary<GridPosition, int>();
        foreach (RobotPlan plan in _plans.Values)
        {
            AddRouteDemand(
                demand,
                plan.Execution.GetRemainingPathCopy());
        }

        var pending = new List<(
            AgvRobot Robot,
            GridPosition CurrentCell,
            GridPosition Goal,
            PathPlanningRequest Request,
            PathPlanningRequest EffectiveRequest,
            TrafficRouteCandidate Plain)>();
        foreach (AgvRobot robot in _robots
                     .OrderBy(item => item.RobotId, StringComparer.Ordinal))
        {
            RobotPlan plan = _plans[robot.RobotId];
            if (!plan.Execution.TryGetGoal(out GridPosition goal)
                || plan.Execution.HasActivePath
                || plan.Execution.PeekStagedPath() is not null
                || plan.Execution.HasManualForwardRun
                || plan.Execution.HasDeadlockRetreat
                || plan.Execution.TryGetManualDirectTarget(out _)
                || plan.State is
                    DispatchState.DeadlockRecoveryFailed or
                    DispatchState.ExecutionFailed
                || CellOf(TrackedPoseOf(robot)) is not { } currentCell)
            {
                continue;
            }

            PathPlanningRequest request =
                CreatePathPlanningRequest(robot, currentCell, goal);
            (PathResult plain, PathPlanningRequest effectiveRequest) =
                PlanPathWithContext(robot, currentCell, goal);
            _pathPlanningCount =
                SaturatingIncrement(_pathPlanningCount);
            _trafficRouteCandidatePlanningCount = SaturatingIncrement(
                _trafficRouteCandidatePlanningCount);
            if (!plain.Success)
            {
                continue;
            }

            TrafficRouteCandidate plainCandidate =
                CreateTrafficRouteCandidate(
                    "plain",
                    "existing-traffic-aware-route",
                    plain);
            pending.Add((
                robot,
                currentCell,
                goal,
                request,
                effectiveRequest,
                plainCandidate));
            AddRouteDemand(demand, plainCandidate.Cells);
        }

        const int demandPenalty =
            PathCostModel.StepWeight / 4;
        foreach (var entry in pending)
        {
            var penalties = new Dictionary<GridPosition, int>(
                CreateTrafficRouteGuidancePenalties(
                    entry.CurrentCell,
                    entry.Goal)
                ?? new Dictionary<GridPosition, int>());
            foreach ((GridPosition cell, int count) in demand)
            {
                if (count > 1)
                {
                    AddTrafficRoutePenalty(
                        penalties,
                        cell,
                        (long)(count - 1) * demandPenalty);
                }
            }

            foreach (AgvRobot other in _robots)
            {
                if (string.Equals(
                        other.RobotId,
                        entry.Robot.RobotId,
                        StringComparison.Ordinal))
                {
                    continue;
                }

                foreach (GridPosition cell in
                         ReadHeldCells(other.RobotId))
                {
                    AddTrafficRoutePenalty(
                        penalties,
                        cell,
                        demandPenalty);
                }
            }

            TrafficPlanningContext traffic =
                CollectTrafficPlanningContext(entry.Robot.RobotId);
            bool useHardBlockers =
                _tuning.UseHardTrafficBlockers &&
                traffic.BlockedCells.Count <=
                    _tuning.MaxHardTrafficBlockerCells;
            foreach ((GridPosition cell, int penalty) in
                     traffic.CellPenalties)
            {
                AddTrafficRoutePenalty(
                    penalties,
                    cell,
                    penalty);
            }

            PathPlanningRequest balancedRequest = entry.Request with
            {
                BlockedCells = useHardBlockers
                    ? traffic.BlockedCells.ToFrozenSet()
                    : null,
                CellPenalties = penalties.ToFrozenDictionary(),
            };
            PathResult balanced =
                PlanWithPathPort(balancedRequest);
            if (!balanced.Success
                && useHardBlockers
                && traffic.BlockedCells.Count > 0
                && balanced.FailureReason ==
                    PathFailureReason.Unreachable)
            {
                balanced = PlanWithPathPort(
                    balancedRequest with { BlockedCells = null });
            }

            _trafficRouteCandidatePlanningCount = SaturatingIncrement(
                _trafficRouteCandidatePlanningCount);

            var candidates = new List<TrafficRouteCandidate>
            {
                entry.Plain,
            };
            if (balanced.Success
                && !balanced.Cells.SequenceEqual(entry.Plain.Cells))
            {
                candidates.Add(CreateTrafficRouteCandidate(
                    "load-balanced",
                    "traffic-route-load-balancing",
                    balanced));
            }
            TrafficRouteCandidate? exemptionCandidate =
                TryCreateFixedLaneExemptionCandidate(
                    entry.Robot.RobotId,
                    entry.EffectiveRequest,
                    entry.Plain);
            if (exemptionCandidate is not null)
            {
                candidates.Add(exemptionCandidate);
            }
            _trafficRouteCandidates[entry.Robot.RobotId] =
                Array.AsReadOnly(candidates.ToArray());
        }
    }

    private TrafficRouteCandidate?
        TryCreateFixedLaneExemptionCandidate(
            string robotId,
            PathPlanningRequest request,
            TrafficRouteCandidate baseline)
    {
        if (_trafficScheduler is not FixedLaneTrafficScheduler
            {
                ExemptionGate: { } gate,
            } fixedLane)
        {
            return null;
        }

        _fixedLaneExemptionMacros ??=
            FixedLaneExemptionSuffixes.BuildMacroTransitions(
                fixedLane.Layout,
                gate.MaxConsecutiveReverseCells);
        if (_fixedLaneExemptionMacros.Count == 0)
        {
            return null;
        }


        int baselineCost = PathCostModel.EvaluatePathCost(
            request,
            baseline.Cells);
        PathResult candidate = PlanWithPathPort(
            request with
            {
                MacroTransitions = _fixedLaneExemptionMacros,
            });
        _fixedLaneExemptionMacroPlanningCount =
            SaturatingIncrement(
                _fixedLaneExemptionMacroPlanningCount);
        _trafficRouteCandidatePlanningCount =
            SaturatingIncrement(
                _trafficRouteCandidatePlanningCount);
        if (!candidate.Success
            || candidate.Cells.SequenceEqual(baseline.Cells))
        {
            return null;
        }
        if (gate.EvaluatePlannedRouteEligibility(
                robotId,
                candidate.Cells)
            != FixedLaneExemptionGrantStatus.Granted)
        {
            _fixedLaneExemptionEligibilityRejectedCount =
                SaturatingIncrement(
                    _fixedLaneExemptionEligibilityRejectedCount);
            return null;
        }
        int candidateCost = PathCostModel.EvaluatePathCost(
            request,
            candidate.Cells);
        if (candidateCost >= baselineCost)
        {
            _fixedLaneExemptionCostRejectedCount =
                SaturatingIncrement(
                    _fixedLaneExemptionCostRejectedCount);
            return null;
        }
        _fixedLaneExemptionCandidateAcceptedCount =
            SaturatingIncrement(
                _fixedLaneExemptionCandidateAcceptedCount);
        return CreateTrafficRouteCandidate(
                FixedLaneExemptionSuffixes.CandidateId,
                FixedLaneExemptionSuffixes.CandidateSource,
                candidate);
    }

    private PathPlanningRequest CreatePathPlanningRequest(
        AgvRobot robot,
        GridPosition start,
        GridPosition goal)
    {
        return new PathPlanningRequest(
            _map,
            start,
            goal,
            InitialHeadingRadians: TrackedPoseOf(robot).ThetaRadians,
            CellPenalties: MergeTrafficPenalties(
                CreateTrafficRouteGuidancePenalties(start, goal),
                _plans.TryGetValue(
                    robot.RobotId,
                    out RobotPlan? plan)
                    ? plan.AutomaticCellPenalties
                    : null),
            Motion: new PathMotionParameters(
                robot.LinearMotion.MaxSpeedMps,
                robot.LinearMotion.AccelerationMps2,
                robot.Rotation.AngularSpeedDegPerSec),
            ForbiddenTransitions:
                (_trafficScheduler as
                    ITrafficSchedulingTransitionGuidance)?
                    .CreateForbiddenTransitions());
    }

    private IReadOnlyDictionary<GridPosition, int>?
        CreateTrafficRouteGuidancePenalties(
            GridPosition start,
            GridPosition goal)
    {
        if (_trafficScheduler is not
            ITrafficSchedulingRouteGuidance guidance)
        {
            return null;
        }

        IReadOnlyDictionary<GridPosition, int> penalties =
            guidance.CreatePathCellPenalties(start, goal);
        return penalties.Count == 0
            ? null
            : penalties.ToFrozenDictionary();
    }

    private static IReadOnlyDictionary<GridPosition, int>?
        MergeTrafficPenalties(
            IReadOnlyDictionary<GridPosition, int>? first,
            IReadOnlyDictionary<GridPosition, int>? second)
    {
        if (first is null || first.Count == 0)
        {
            return second is null || second.Count == 0
                ? null
                : second.ToFrozenDictionary();
        }
        if (second is null || second.Count == 0)
        {
            return first.ToFrozenDictionary();
        }

        var merged = new Dictionary<GridPosition, int>(first);
        foreach ((GridPosition cell, int penalty) in second)
        {
            merged[cell] = merged.TryGetValue(
                    cell,
                    out int existing) &&
                existing > int.MaxValue - penalty
                    ? int.MaxValue
                    : existing + penalty;
        }
        return merged.ToFrozenDictionary();
    }

    private static IReadOnlyDictionary<GridPosition, int>
        NormalizeAutomaticCellPenalties(
            IReadOnlyDictionary<GridPosition, int>? penalties)
    {
        if (penalties is null || penalties.Count == 0)
        {
            return FrozenDictionary<GridPosition, int>.Empty;
        }

        foreach ((GridPosition cell, int penalty) in penalties)
        {
            if (cell.Row < 0 || cell.Column < 0 || penalty < 0)
            {
                throw new ArgumentException(
                    "自动目标路径代价必须使用非负格坐标和非负惩罚值。",
                    nameof(penalties));
            }
        }

        return penalties.ToFrozenDictionary();
    }

    private static TrafficRouteCandidate CreateTrafficRouteCandidate(
        string candidateId,
        string source,
        PathResult path) =>
        new(
            candidateId,
            source,
            path.Cells,
            path.TurnCount,
            path.EstimatedTravelSeconds);

    private static void AddRouteDemand(
        Dictionary<GridPosition, int> demand,
        IReadOnlyList<GridPosition> cells)
    {
        foreach (GridPosition cell in cells)
        {
            demand[cell] = demand.GetValueOrDefault(cell) == int.MaxValue
                ? int.MaxValue
                : demand.GetValueOrDefault(cell) + 1;
        }
    }

    private static void AddTrafficRoutePenalty(
        Dictionary<GridPosition, int> penalties,
        GridPosition cell,
        long additionalPenalty)
    {
        long total = penalties.GetValueOrDefault(cell) + additionalPenalty;
        penalties[cell] = total >= int.MaxValue
            ? int.MaxValue
            : (int)total;
    }

    private void AdvanceTrafficDispatch()
    {
        TrafficSchedulingRequest request =
            CaptureTrafficSchedulingRequest();
        CaptureTrafficDemandCommitments(request);
        TrafficSchedulingPlan schedulingPlan =
            _trafficScheduler.Schedule(request)
            ?? throw new InvalidOperationException(
                $"全局交通调度策略 {_trafficSchedulerPolicyId} 返回了 null。");
        schedulingPlan.ValidateFor(request);
        if (_tuning.BlockerFirstTrafficDispatch)
        {
            TrafficSchedulingPlan ordered =
                OrderProceedBlockersFirst(
                request,
                schedulingPlan);
            _blockerFirstDispatchReorderedDecisionCount =
                SaturatingAdd(
                    _blockerFirstDispatchReorderedDecisionCount,
                    schedulingPlan.Decisions
                        .Zip(ordered.Decisions)
                        .Count(pair =>
                            !string.Equals(
                                pair.First.RobotId,
                                pair.Second.RobotId,
                                StringComparison.Ordinal)));
            schedulingPlan = ordered;
        }
        schedulingPlan = RefineInitialRoutesWithLeaseOverlays(
            request,
            schedulingPlan);
        ObserveSchedulerBlockingRelations(schedulingPlan);

        var robotsById = _robots.ToDictionary(
            robot => robot.RobotId,
            StringComparer.Ordinal);
        foreach (TrafficSchedulingDecision decision in
                 schedulingPlan.Decisions)
        {
            AgvRobot robot = robotsById[decision.RobotId];
            RobotPlan plan = _plans[decision.RobotId];
            bool installRejected = false;
            bool installedScheduledRoute = false;
            bool holdForFixedLaneRouteToken =
                string.Equals(
                    decision.Reason,
                    "fixed-lane-exemption-route-token-required",
                    StringComparison.Ordinal);
            if (decision.SelectedRouteIndex >= 0
                && !holdForFixedLaneRouteToken)
            {
                if (!_trafficRouteCandidates.TryGetValue(
                        decision.RobotId,
                        out IReadOnlyList<TrafficRouteCandidate>?
                            candidates)
                    || decision.SelectedRouteIndex >= candidates.Count)
                {
                    throw new InvalidOperationException(
                        $"机器人 {decision.RobotId} 的交通调度路线选择不存在。");
                }

                int[] candidateOrder = candidates.Count == 0
                    ? Array.Empty<int>()
                    : new[] { decision.SelectedRouteIndex }
                        .Concat(Enumerable.Range(0, candidates.Count)
                            .Where(index =>
                                index != decision.SelectedRouteIndex))
                        .ToArray();
                bool installedAny = false;
                TrafficRouteCandidate? selected = null;
                foreach (int candidateIndex in candidateOrder)
                {
                    TrafficRouteCandidate candidate =
                        candidates[candidateIndex];
                    IReadOnlyList<GridPosition> installedCells =
                        candidate.Cells;
                    if (_trafficScheduler is
                        IJointRouteCommitPolicy commitPolicy)
                    {
                        int committedCount = Math.Min(
                            commitPolicy.CommittedPrefixCells,
                            candidate.Cells.Count);
                        if (committedCount < candidate.Cells.Count)
                        {
                            installedCells = candidate.Cells
                                .Take(committedCount)
                                .ToArray();
                        }
                    }

                    if (!InstallFleetExecutablePath(
                            robot.RobotId,
                            plan,
                            installedCells,
                            FleetPathInstallSource.Scheduler,
                            isTrafficDetour: string.Equals(
                                candidate.CandidateId,
                                "load-balanced",
                                StringComparison.Ordinal)))
                    {
                        continue;
                    }

                    selected = candidate;
                    installedAny = true;
                    break;
                }

                if (!installedAny || selected is null)
                {
                    installRejected = true;
                }
                else
                {
                    installedScheduledRoute = true;
                    _trafficRouteAllocatedCount = SaturatingIncrement(
                        _trafficRouteAllocatedCount);
                    if (string.Equals(
                            selected.CandidateId,
                            "load-balanced",
                            StringComparison.Ordinal))
                    {
                        _trafficRouteLoadBalancedCount =
                            SaturatingIncrement(
                                _trafficRouteLoadBalancedCount);
                    }
                }
            }

            if (decision.RequiresRouteReplan
                && plan.Execution.TryGetGoal(out GridPosition
                    retainedGoal))
            {
                if (_trafficScheduler is
                        ITrafficSchedulingAdmissionReleaseConfirmation
                            releaseConfirmation
                    && CellOf(TrackedPoseOf(robot)) is { } retainedCell)
                {
                    // 先由执行提交边界把真实预约收缩到当前等待格，再重置执行
                    // 上下文。只有两步都成功后，调度器才可移除尚未进入的成员。
                    if (_bottleneckStagedFinalGoals.ContainsKey(
                            robot.RobotId))
                    {
                        RequireCurrentCellReservation(
                            robot.RobotId,
                            retainedCell,
                            "瓶颈准入释放");
                        ApplyAutomaticGoalSideEffects(
                            plan,
                            robot,
                            retainedGoal,
                            clearBlockedCellObservation: false);
                    }
                    else
                    {
                        SetGoal(robot.RobotId, retainedGoal);
                    }

                    releaseConfirmation.ConfirmAdmissionReleased(
                        robot.RobotId,
                        retainedCell);
                }
                else
                {
                    SetGoal(
                        robot.RobotId,
                        retainedGoal);
                }
                plan.SetDispatchState(
                    DispatchState.AwaitingReservation);
                TryAdvanceDispatch(
                    robot,
                    plan,
                    allowTrafficRequest: false);
                continue;
            }

            bool allowTrafficRequest =
                decision.Action == TrafficSchedulingAction.Proceed
                && !installRejected;
            if (allowTrafficRequest)
            {
                plan.Execution.ClearTrafficSchedulingDefer();
            }
            else
            {
                plan.Execution.MarkTrafficSchedulingDeferred(
                    _tickCount);
                _trafficSchedulingDeferredCount =
                    SaturatingIncrement(_trafficSchedulingDeferredCount);
                _trafficSchedulingDeferredRobotTicks =
                    SaturatingIncrement(
                        _trafficSchedulingDeferredRobotTicks);
            }
            if (installedScheduledRoute)
            {
                allowTrafficRequest = AdmitInstalledPathLease(
                    robot,
                    allowTrafficRequest);
            }

            TryAdvanceDispatch(
                robot,
                plan,
                allowTrafficRequest);
        }

        _trafficRouteCandidates.Clear();
    }

    private static TrafficSchedulingPlan OrderProceedBlockersFirst(
        TrafficSchedulingRequest request,
        TrafficSchedulingPlan plan)
    {
        Dictionary<string, TrafficSchedulingDecision> decisions =
            plan.Decisions.ToDictionary(
                decision => decision.RobotId,
                StringComparer.Ordinal);
        Dictionary<string, TrafficSchedulingRobotContext> contexts =
            request.Robots.ToDictionary(
                robot => robot.RobotId,
                StringComparer.Ordinal);
        var dependencies =
            new Dictionary<string, HashSet<string>>(
                StringComparer.Ordinal);
        foreach (TrafficSchedulingRobotContext robot in request.Robots)
        {
            if (!decisions.TryGetValue(
                    robot.RobotId,
                    out TrafficSchedulingDecision? waiter)
                || waiter.Action != TrafficSchedulingAction.Proceed)
            {
                continue;
            }
            var required =
                new HashSet<string>(StringComparer.Ordinal);
            foreach (string blockerId in robot.WaitForRobotIds)
            {
                if (decisions.TryGetValue(
                        blockerId,
                        out TrafficSchedulingDecision? blocker)
                    && blocker.Action ==
                        TrafficSchedulingAction.Proceed
                    && robot.RequestedSegment is { } requested
                    && contexts.TryGetValue(
                        blockerId,
                        out TrafficSchedulingRobotContext?
                            blockerContext)
                    && blockerContext.RequestedSegment is { } retained
                    && blockerContext.HeldCells.Count >
                        retained.Count
                    && blockerContext.HeldCells.Any(cell =>
                        !retained.Contains(cell)
                        && requested.Contains(cell)))
                {
                    required.Add(blockerId);
                }
            }
            if (required.Count > 0)
            {
                dependencies[robot.RobotId] = required;
            }
        }
        if (dependencies.Count == 0)
        {
            return plan;
        }

        var pending = plan.Decisions.ToList();
        var ordered =
            new List<TrafficSchedulingDecision>(
                plan.Decisions.Count);
        while (pending.Count > 0)
        {
            int readyIndex = pending.FindIndex(decision =>
                !dependencies.TryGetValue(
                    decision.RobotId,
                    out HashSet<string>? required)
                || required.All(blockerId =>
                    !pending.Any(item =>
                        string.Equals(
                            item.RobotId,
                            blockerId,
                            StringComparison.Ordinal))));
            if (readyIndex < 0)
            {
                // A scheduler may deliberately return a cyclic Proceed set;
                // stable order is the conservative fallback for that cycle.
                readyIndex = 0;
            }
            TrafficSchedulingDecision selected = pending[readyIndex];
            pending.RemoveAt(readyIndex);
            ordered.Add(selected);
        }
        return new TrafficSchedulingPlan(ordered);
    }

    private TrafficSchedulingPlan RefineInitialRoutesWithLeaseOverlays(
        TrafficSchedulingRequest request,
        TrafficSchedulingPlan selectedPlan)
    {
        if (_trafficScheduler is not
                ITimeWindowLeaseRouteRefinementPolicy refinementPolicy ||
            _leaseRoutingSignal is not
                {
                    LeaseAwareRouteCandidateGenerationEnabled: true,
                } leaseSignal)
        {
            return selectedPlan;
        }

        var overlays =
            new Dictionary<string, IReadOnlyList<TrafficRouteCandidate>>(
                StringComparer.Ordinal);
        foreach (TrafficSchedulingDecision decision in
                 selectedPlan.Decisions)
        {
            if (decision.SelectedRouteIndex < 0)
            {
                continue;
            }
            TrafficSchedulingRobotContext? context = request.Robots
                .FirstOrDefault(robot =>
                    string.Equals(
                        robot.RobotId,
                        decision.RobotId,
                        StringComparison.Ordinal));
            if (context is null ||
                context.HasActivePath ||
                !_trafficRouteCandidates.TryGetValue(
                    decision.RobotId,
                    out IReadOnlyList<TrafficRouteCandidate>?
                        baseCandidates) ||
                !_plans.TryGetValue(
                    decision.RobotId,
                    out RobotPlan? plan) ||
                FindRobot(decision.RobotId) is not { } robot ||
                !plan.Execution.TryGetGoal(out GridPosition goal))
            {
                continue;
            }

            GridPosition[] leasedCells = leaseSignal
                .CaptureActiveLeases(
                    decision.RobotId,
                    _tickCount)
                .Select(lease => lease.Cell)
                .Distinct()
                .ToArray();
            if (leasedCells.Length == 0)
            {
                continue;
            }

            int leasePenalty = (int)Math.Min(
                int.MaxValue / 4L,
                (long)PathCostModel.StepWeight *
                    (leaseSignal.RoutingHorizonCells + 1));
            var leasePenalties = leasedCells.ToDictionary(
                cell => cell,
                _ => leasePenalty);
            PathResult leaseAvoiding = PlanPath(
                robot,
                context.CurrentCell,
                goal,
                leaseSignal.RoutingHorizonCells,
                leasePenalties);
            _trafficRouteCandidatePlanningCount =
                SaturatingIncrement(
                    _trafficRouteCandidatePlanningCount);
            if (!leaseAvoiding.Success ||
                baseCandidates.Any(candidate =>
                    candidate.Cells.SequenceEqual(
                        leaseAvoiding.Cells)))
            {
                continue;
            }

            overlays[decision.RobotId] = new[]
            {
                CreateTrafficRouteCandidate(
                    "lease-avoiding",
                    "time-window-lease-avoiding",
                    leaseAvoiding),
            };
        }
        if (overlays.Count == 0)
        {
            return selectedPlan;
        }

        IReadOnlyDictionary<string, int> overrides =
            refinementPolicy.SelectRouteOverrides(
                request,
                selectedPlan,
                overlays);
        if (overrides.Count == 0)
        {
            return selectedPlan;
        }

        foreach ((string robotId, IReadOnlyList<TrafficRouteCandidate>
                     robotOverlays) in overlays)
        {
            if (!overrides.ContainsKey(robotId))
            {
                continue;
            }
            IReadOnlyList<TrafficRouteCandidate> baseCandidates =
                _trafficRouteCandidates[robotId];
            _trafficRouteCandidates[robotId] = Array.AsReadOnly(
                baseCandidates
                    .Concat(robotOverlays)
                    .ToArray());
        }
        return new TrafficSchedulingPlan(
            selectedPlan.Decisions
                .Select(decision =>
                    overrides.TryGetValue(
                        decision.RobotId,
                        out int selectedIndex)
                        ? decision with
                        {
                            SelectedRouteIndex = selectedIndex,
                            Reason =
                                "time-window-joint-lease-route-selected",
                        }
                        : decision)
                .ToArray());
    }

    private bool InstallFleetExecutablePath(
        string robotId,
        RobotPlan plan,
        IReadOnlyList<GridPosition> cells,
        FleetPathInstallSource source,
        bool isTrafficDetour = false)
    {
        if (!ValidateFixedLaneGrantForPathInstall(
                robotId,
                cells))
        {
            return false;
        }
        if (plan.Execution.HasActivePath)
        {
            IReadOnlyList<GridPosition> remaining =
                plan.Execution.GetRemainingPathCopy();
            if (remaining.Count == cells.Count &&
                remaining.SequenceEqual(cells))
            {
                _unchangedPathInstallSkippedCount =
                    SaturatingIncrement(
                        _unchangedPathInstallSkippedCount);
                return true;
            }
        }

        if (_enforcePlanContentOwnership &&
            !ValidateProjectedPlanContent(
                robotId,
                cells,
                source,
                out FleetPlanContentValidation validation))
        {
            return false;
        }

        if (!_planOwnership.TryAuthorizeInstall(
                robotId,
                source,
                _traffic.Revision,
                cells,
                out FleetPathInstallGrant? grant)
            || grant is null)
        {
            throw new InvalidOperationException(
                $"机器人 {robotId} 的路径安装未获得当前车队计划授权。");
        }

        plan.Execution.InstallExecutablePath(cells);
        if (isTrafficDetour)
        {
            _trafficDetourRobotIds.Add(robotId);
            _trafficDetourGoalBlockedRobotIds.Remove(robotId);
            _trafficDetourRestoreCheckedRobotIds.Remove(robotId);
        }
        else
        {
            _trafficDetourRobotIds.Remove(robotId);
            _trafficDetourGoalBlockedRobotIds.Remove(robotId);
            _trafficDetourRestoreCheckedRobotIds.Remove(robotId);
        }

        return true;
    }

    private bool ValidateFixedLaneGrantForPathInstall(
        string robotId,
        IReadOnlyList<GridPosition> cells)
    {
        if (_trafficScheduler is not FixedLaneTrafficScheduler fixedLane
            || !fixedLane.ExemptionOptions.IndependentPendingDispatch
            || fixedLane.ExemptionGate is not { } gate)
        {
            return true;
        }
        FixedLaneExemptionGrantSnapshot? grant =
            gate.CaptureGrants().FirstOrDefault(item =>
                string.Equals(
                    item.RobotId,
                    robotId,
                    StringComparison.Ordinal));
        if (grant is null || grant.Suspended)
        {
            return true;
        }
        if (!grant.HasEnteredLane)
        {
            if (grant.PlannedRouteCells is { } granted
                && cells.SequenceEqual(granted))
            {
                return true;
            }
            if (CellOf(TrackedPoseOf(FindRobot(robotId)
                    ?? throw new InvalidOperationException(
                        $"未找到许可机器人 {robotId}。"))) is not
                { } currentCell
                || !gate.TryRevokeBeforeEntry(robotId, currentCell))
            {
                return false;
            }
            _fixedLaneExemptionRouteTokens.Remove(robotId);
            return true;
        }

        GridPosition current = CellOf(TrackedPoseOf(
            FindRobot(robotId)
                ?? throw new InvalidOperationException(
                    $"未找到许可机器人 {robotId}。")))
            ?? throw new InvalidOperationException(
                $"许可机器人 {robotId} 当前位姿无法映射到有效格。");
        return gate.TryGetRemainingGrantRoute(
                robotId,
                current,
                out _,
                out IReadOnlyList<GridPosition>? remaining)
            && remaining is { Count: > 0 }
            && cells.SequenceEqual(remaining);
    }

    private bool ValidateProjectedPlanContent(
        string robotId,
        IReadOnlyList<GridPosition> cells,
        FleetPathInstallSource source,
        out FleetPlanContentValidation validation)
    {
        FleetPlanContentSnapshot? committed =
            _planOwnership.CommittedSnapshot;
        var projected = committed?.Robots.ToDictionary(
            robot => robot.RobotId,
            StringComparer.Ordinal)
            ?? new Dictionary<string, FleetPlanRobotContent>(
                StringComparer.Ordinal);
        FleetPlanContentSnapshot? installedThisTick =
            _planOwnership.CaptureSnapshot();
        if (installedThisTick is not null)
        {
            foreach (FleetPlanRobotContent robot in
                     installedThisTick.Robots)
            {
                projected[robot.RobotId] = robot;
            }
        }
        projected[robotId] = new FleetPlanRobotContent(
            robotId,
            source,
            Array.AsReadOnly(cells.ToArray()),
            CurrentWaitFor(robotId));
        FleetPlanContentSnapshot baseline = committed
            ?? new FleetPlanContentSnapshot(
                "FLEET-OWNED",
                0,
                _traffic.Revision,
                _tickCount,
                Array.Empty<FleetPlanRobotContent>());
        string[] exited = baseline.Robots
            .Select(robot => robot.RobotId)
            .Where(id => !projected.ContainsKey(id))
            .ToArray();
        var candidate = new FleetPlanContentSnapshot(
            "FLEET-OWNED",
            _planOwnership.PlanRevision,
            _traffic.Revision,
            _tickCount,
            Array.AsReadOnly(projected.Values
                .OrderBy(robot => robot.RobotId, StringComparer.Ordinal)
                .ToArray()));
        validation = FleetPlanContentGate.Validate(
            baseline,
            candidate,
            exited,
            _planOwnership.RequiresDisjointActivePaths);
        if (!validation.IsValid)
        {
            return false;
        }

        if (_trafficScheduler is
            IFleetPlanContentConstraintPolicy constraintPolicy)
        {
            validation = constraintPolicy.Validate(candidate);
            return validation.IsValid;
        }

        return true;
    }

    private string? CurrentWaitFor(string robotId)
    {
        if (_plans.TryGetValue(robotId, out RobotPlan? plan)
            && plan.Execution.TryGetWaiting(
                out ExecutionWaitObservation waiting)
            && waiting.SinceTick >= 0)
        {
            return waiting.BlockingRobotId;
        }
        return null;
    }

    private TrafficSchedulingRequest CaptureTrafficSchedulingRequest()
    {
        IReadOnlyDictionary<string, IReadOnlyList<string>>
            trafficWaitEdges =
                _traffic.GetWaitForEdgesCopy()
                ?? new Dictionary<
                    string,
                    IReadOnlyList<string>>(
                    StringComparer.Ordinal);
        var robots = new List<TrafficSchedulingRobotContext>(
            _robots.Count);
        foreach (AgvRobot robot in _robots
                     .OrderBy(item => item.RobotId, StringComparer.Ordinal))
        {
            robots.Add(CaptureTrafficSchedulingRobotContext(
                robot,
                trafficWaitEdges));
        }

        return new TrafficSchedulingRequest(
            _tickCount,
            robots.AsReadOnly(),
            _mapFingerprint,
            _traffic.Revision,
            trafficLayoutFingerprint:
                (_trafficScheduler as ITrafficLayoutIdentity)?
                    .TrafficLayoutFingerprint,
            admissionTransaction: _trafficAdmissionTransaction);
    }

    private TrafficSchedulingRobotContext
        CaptureTrafficSchedulingRobotContext(
            AgvRobot robot,
            IReadOnlyDictionary<string, IReadOnlyList<string>>
                trafficWaitEdges)
    {
        RobotPlan plan = _plans[robot.RobotId];
        IReadOnlyList<GridPosition> held =
            ReadHeldCells(robot.RobotId);
        GridPosition currentCell =
            CellOf(TrackedPoseOf(robot)) ??
            held[0];
        bool hasActivePath = plan.Execution.TryGetActivePath(
            out IReadOnlyList<GridPosition> activePath,
            out int pathIndex);
        int schedulingPathIndex = hasActivePath
            ? FindPathIndexAtOrAfter(
                activePath,
                currentCell,
                pathIndex)
            : pathIndex;
        if (schedulingPathIndex < 0)
        {
            schedulingPathIndex = pathIndex;
        }
        bool hasPreparedPath =
            plan.Execution.PeekStagedPath() is not null;
        IReadOnlyList<GridPosition> remainingPathCells =
            hasActivePath
                ? SlicePathFrom(activePath, schedulingPathIndex)
                : Array.Empty<GridPosition>();
        int estimateHorizon =
            (_trafficScheduler as ITrafficCellEstimateConsumer)?
                .RequiredCellEstimateHorizon ?? 0;
        IReadOnlyList<TrafficCellTimeEstimate> cellTimeEstimates =
            estimateHorizon > 0 && hasActivePath
                ? CreateDynamicCellTimeEstimates(
                    robot,
                    activePath,
                    schedulingPathIndex,
                    estimateHorizon,
                    plan.Execution.PathRevision,
                    plan.Execution.TryGetWaiting(
                        out ExecutionWaitObservation estimateWait) &&
                    estimateWait.SinceTick >= 0
                        ? Math.Max(
                            0,
                            _tickCount - estimateWait.SinceTick)
                        : 0,
                    plan.State is
                        DispatchState.Waiting or
                        DispatchState.Recovering)
                : Array.Empty<TrafficCellTimeEstimate>();
        bool hasManualIntent =
            plan.Execution.HasManualForwardRun ||
            plan.Execution.HasDeadlockRetreat ||
            plan.Execution.TryGetManualDirectTarget(out _);
        bool isCandidate =
            plan.Execution.HasGoal &&
            !hasManualIntent &&
            plan.State is not
                DispatchState.DeadlockRecoveryFailed and not
                DispatchState.ExecutionFailed;
        bool needsReservation =
            isCandidate &&
            hasActivePath &&
            schedulingPathIndex < activePath.Count - 1 &&
            plan.Execution.SegmentPhase ==
                PathExecutionSegmentPhase.Unrequested;
        IReadOnlyList<GridPosition>? requestedSegment = null;
        if (needsReservation)
        {
            requestedSegment = plan.Execution.PlanSegment(
                activePath,
                schedulingPathIndex,
                _tuning.SegmentReservationCells,
                _intersections.ProtectedIntersectionCells,
                _tuning.MaxReservationCells).Cells;
        }

        long schedulingWaitSinceTick = -1;
        string? waitForRobotId = null;
        if (plan.Execution.TryGetWaiting(
                out ExecutionWaitObservation waiting) &&
            waiting.SinceTick >= 0)
        {
            schedulingWaitSinceTick = waiting.SinceTick;
            waitForRobotId = waiting.BlockingRobotId;
        }

        if (plan.Execution.TrafficSchedulingDeferSinceTick is
                { } deferredSince &&
            (schedulingWaitSinceTick < 0 ||
             deferredSince < schedulingWaitSinceTick))
        {
            schedulingWaitSinceTick = deferredSince;
        }
        IReadOnlyList<string>? trafficWaiters =
            trafficWaitEdges.TryGetValue(
                robot.RobotId,
                out IReadOnlyList<string>? waitEdges)
                ? waitEdges
                : null;
        if (waitForRobotId is not null
            && trafficWaiters is not null
            && !trafficWaiters.Contains(
                waitForRobotId,
                StringComparer.Ordinal))
        {
            // 执行层阻塞归因可能晚于TRAF等待边重算。调度上下文只能把
            // 当前真实等待集合中的机器人作为直接阻塞方，避免把已释放的旧边
            // 带入环路判断；等待时长仍保留用于调度年龄。
            waitForRobotId = null;
        }

        int remaining = hasActivePath
            ? Math.Max(
                0,
                activePath.Count - schedulingPathIndex - 1)
            : 0;
        _trafficRouteCandidates.TryGetValue(
            robot.RobotId,
            out IReadOnlyList<TrafficRouteCandidate>? routeCandidates);
        return new TrafficSchedulingRobotContext(
            robot.RobotId,
            currentCell,
            isCandidate,
            hasActivePath,
            needsReservation,
            requestedSegment,
            held,
            schedulingWaitSinceTick,
            EffectiveTrafficTaskPriority(robot.RobotId),
            remaining,
            hasPreparedPath,
            remainingPathCells,
            routeCandidates,
            estimatedTicksPerCell:
                EstimatedTicksPerCell(robot),
            waitForRobotId: waitForRobotId,
            waitForRobotIds: trafficWaiters,
            pathRevision:
                plan.Execution.PathRevision,
            cellTimeEstimates: cellTimeEstimates,
            recoveryAttempts: plan.Deadlock.RecoveryAttempts,
            isRecovering:
                plan.State == DispatchState.Recovering
                || plan.Execution.HasDeadlockRetreat);
    }

    private int EstimatedTicksPerCell(AgvRobot robot)
    {
        double secondsPerCell =
            _map.CellSizeMeters / robot.LinearMotion.MaxSpeedMps;
        return Math.Max(
            1,
            (int)Math.Ceiling(secondsPerCell / StepSeconds));
    }

    private static int FindPathIndexAtOrAfter(
        IReadOnlyList<GridPosition> path,
        GridPosition target,
        int startIndex)
    {
        for (int index = Math.Max(0, startIndex);
             index < path.Count;
             index++)
        {
            if (path[index] == target)
            {
                return index;
            }
        }

        return -1;
    }

    private static IReadOnlyList<GridPosition>
        SlicePathFrom(
            IReadOnlyList<GridPosition> path,
            int startIndex)
    {
        int start = Math.Clamp(
            startIndex,
            0,
            path.Count - 1);
        return Array.AsReadOnly(path.Skip(start).ToArray());
    }

    /// <summary>
    /// 路径在全局调度之后才安装或重规划时，立即向同一租约调度器补齐本拍准入。
    /// </summary>
    private bool AdmitInstalledPathLease(
        AgvRobot robot,
        bool allowTrafficRequest)
    {
        if (!allowTrafficRequest ||
            _trafficScheduler is not
                ITimeWindowLeasePathAdmissionPort admissionPort)
        {
            return allowTrafficRequest;
        }

        IReadOnlyDictionary<string, IReadOnlyList<string>> waitEdges =
            _traffic.GetWaitForEdgesCopy()
            ?? new Dictionary<string, IReadOnlyList<string>>(
                StringComparer.Ordinal);
        TrafficSchedulingRobotContext context =
            CaptureTrafficSchedulingRobotContext(robot, waitEdges);
        if (!context.IsTrafficDecisionCandidate ||
            !context.NeedsReservationRequest)
        {
            return allowTrafficRequest;
        }

        TrafficSchedulingDecision decision =
            admissionPort.AdmitInstalledPath(
                context,
                _tickCount,
                BuildTrafficSchedulingPriorityRanks());
        if (decision.Action == TrafficSchedulingAction.Proceed)
        {
            return true;
        }

        _plans[robot.RobotId].Execution
            .MarkTrafficSchedulingDeferred(_tickCount);
        _trafficSchedulingDeferredCount =
            SaturatingIncrement(_trafficSchedulingDeferredCount);
        _trafficSchedulingDeferredRobotTicks =
            SaturatingIncrement(_trafficSchedulingDeferredRobotTicks);
        return false;
    }

    private Dictionary<string, int>
        BuildTrafficSchedulingPriorityRanks()
    {
        return _robots
            .Select(robot =>
            {
                RobotPlan plan = _plans[robot.RobotId];
                long waitSince = -1;
                if (plan.Execution.TryGetWaiting(
                        out ExecutionWaitObservation waiting) &&
                    waiting.SinceTick >= 0)
                {
                    waitSince = waiting.SinceTick;
                }
                if (plan.Execution.TrafficSchedulingDeferSinceTick is
                        { } deferredSince &&
                    (waitSince < 0 || deferredSince < waitSince))
                {
                    waitSince = deferredSince;
                }
                return new
                {
                    robot.RobotId,
                    WaitingTicks = waitSince >= 0
                        ? Math.Max(0, _tickCount - waitSince)
                        : 0,
                    TaskPriority =
                        EffectiveTrafficTaskPriority(robot.RobotId),
                    Remaining =
                        plan.Execution.RemainingPathCellCount,
                };
            })
            .OrderByDescending(item => item.WaitingTicks)
            .ThenByDescending(item => item.TaskPriority)
            .ThenByDescending(item => item.Remaining)
            .ThenBy(item => item.RobotId, StringComparer.Ordinal)
            .Select((item, index) => (item.RobotId, index))
            .ToDictionary(
                pair => pair.RobotId,
                pair => pair.index,
                StringComparer.Ordinal);
    }

    private int EffectiveTrafficTaskPriority(string robotId)
    {
        int priority = Math.Max(0, _robotTaskPriority(robotId));
        return _tuning.PrioritizeEntryDirectionClaims
            && _traffic is IDynamicTrafficBatchPrioritySignal signal
            && signal.HasCommittedEntryClaim(robotId)
            ? int.MaxValue
            : priority;
    }

    private IReadOnlyList<TrafficCellTimeEstimate>
        CreateDynamicCellTimeEstimates(
            AgvRobot robot,
            IReadOnlyList<GridPosition> activePath,
            int pathIndex,
            int horizonCells,
            long pathRevision,
            long waitingTicks,
            bool blockedOrRecovery)
    {
        if (pathIndex < 0 ||
            pathIndex >= activePath.Count ||
            horizonCells < 1)
        {
            return Array.Empty<TrafficCellTimeEstimate>();
        }

        GridPosition[] bounded = activePath
            .Skip(pathIndex)
            .Take(horizonCells + 1)
            .ToArray();
        long normalizedPathRevision = Math.Max(0, pathRevision);
        _observedEtaDelayTracker.Observe(
            robot.RobotId,
            bounded[0],
            _tickCount,
            normalizedPathRevision);
        if (!ArrivalPredictionTimeModel.TryPredict(
                _map,
                bounded,
                startIndex: 0,
                TrackedPoseOf(robot).ThetaRadians,
                new PathMotionParameters(
                    robot.LinearMotion.MaxSpeedMps,
                    robot.LinearMotion.AccelerationMps2,
                    robot.Rotation.AngularSpeedDegPerSec),
                _tickCount,
                StepSeconds,
                out IReadOnlyList<ArrivalPredictionCellTiming> timings))
        {
            return Array.Empty<TrafficCellTimeEstimate>();
        }

        if (bounded.Length > 1)
        {
            _observedEtaDelayTracker.RegisterPrediction(
                robot.RobotId,
                bounded[1],
                timings[1].PredictedEnterTick,
                normalizedPathRevision);
        }
        long observedDelayBiasTicks =
            _observedEtaDelayTracker.GetDelayBiasTicks(
                robot.RobotId);
        return Array.AsReadOnly(timings
            .Skip(1)
            .Select(timing =>
            {
                long upperDelta =
                    RealtimeEtaUncertaintyModel
                        .EstimateUpperDeltaTicks(
                            _realtimeEtaOptions,
                            waitingTicks,
                            blockedOrRecovery);
                return new TrafficCellTimeEstimate(
                    timing.Cell,
                    timing.PredictedEnterTick +
                        (_realtimeEtaOptions
                            .UseObservedDelayInIdealEta
                            ? observedDelayBiasTicks
                            : 0),
                    timing.PathIndex,
                    P95UpperEntryTick:
                        timing.PredictedEnterTick +
                        observedDelayBiasTicks +
                        upperDelta);
            })
            .ToArray());
    }

    /// <summary>
    /// 检出死锁环后安排一次退让。只做决定，不动机器人——位移由 <see cref="TryAdvanceRetreat"/> 下发。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 一次只安排一台受害者：环里的车同一 tick 内互相退让会互相抵消，谁都退不成。
    /// </para>
    /// <para>
    /// **受害者选择规则（假设，待与导师确认）**：等待时间最长者优先退让；
    /// 平手时剩余路径最短者优先；再平手按编号升序。
    /// 依据：等得最久的车本来就在饿着，继续让它等下去会把队头阻塞放大；
    /// 而剩余路径短的车少走一格占总里程的比例更小，让它退让对总量的影响最小。
    /// 编号升序只为保证同一场景每次选同一台，让恢复过程可复现。
    /// </para>
    /// </remarks>
    private void PlanDeadlockRecovery()
    {
        if (_tuning.CooperativeEvacuation &&
            TryEvacuateStationaryBlocker())
        {
            return;
        }

        IReadOnlyList<string> cycle = ReadDeadlockCycle();

        if (cycle.Count == 0)
        {
            foreach (RobotPlan plan in _plans.Values)
            {
                plan.Deadlock.ClearCycle();
                plan.ResetDeadlockRetreatWait();
            }

            return;
        }

        EnforceCycleStallWatchdog(cycle);
        if (ShouldWaitForQuickBlockerRelease(cycle))
        {
            return;
        }

        // 已有一台在退让：等它退完再谈下一个环。
        if (_plans.Values.Any(p => p.Execution.HasDeadlockRetreat))
        {
            return;
        }

        var candidateList = new List<RecoveryCandidate>(cycle.Count);

        foreach (string id in cycle.OrderBy(x => x, StringComparer.Ordinal))
        {
            if (!_plans.TryGetValue(id, out RobotPlan? plan))
            {
                continue;
            }

            if (plan.State is
                DispatchState.DeadlockRecoveryFailed or
                DispatchState.ExecutionFailed or
                DispatchState.Arrived)
            {
                continue;
            }

            // 冷却期间的受害者不重复退让：退完先让一步，给阻塞方时间开过去。
            if (plan.Deadlock.IsRetreatCoolingDown(_tickCount))
            {
                continue;
            }

            AgvRobot? robot = FindRobot(id);
            if (robot is not { IsIdle: true })
            {
                // 还没停稳的车不能退：仓促反向会让它带着旧速度撞回去。
                continue;
            }

            if (!TryFindRetreatTarget(
                    robot,
                    plan,
                    id,
                    cycle,
                    out DeadlockRetreatState retreat,
                    out RetreatRiskMetrics retreatRisk))
            {
                continue;
            }

            long waitingSince = plan.Execution.TryGetWaiting(
                out ExecutionWaitObservation waitingObservation)
                && waitingObservation.SinceTick >= 0
                ? waitingObservation.SinceTick
                : _tickCount;
            int remaining = plan.Execution.RemainingPathCellCount;
            PostRetreatPathMetrics postRetreat =
                _deadlockVictimPolicy
                    is IPostRetreatRiskAwareDeadlockVictimPolicy
                    ? EstimatePostRetreatPath(robot, plan, retreat, id, cycle)
                    : default;
            candidateList.Add(new RecoveryCandidate(
                id,
                waitingSince,
                remaining,
                retreat.Target,
                retreat.Step ?? retreat.Target,
                retreat.RequiresReplan,
                retreatRisk.EndpointOverlapCells,
                retreatRisk.PathOverlapCells,
                retreatRisk.ReentryPressure,
                postRetreat.Cost,
                postRetreat.OverlapCells,
                postRetreat.ReentryPressure,
                postRetreat.PlanningFailed,
                _robotTaskPriority(id),
                Math.Max(0, _robots.FindIndex(robot =>
                    string.Equals(
                        robot.RobotId,
                        id,
                        StringComparison.Ordinal))),
                ReadHeldCells(id).Count));
        }

        RecoveryCandidate[] candidateSnapshot = candidateList.ToArray();
        var request = new DeadlockVictimSelectionRequest(
            Array.AsReadOnly(candidateSnapshot),
            VictimRule,
            VictimRandom,
            _tickCount,
            Array.AsReadOnly(cycle.ToArray()));
        DeadlockRecoveryPolicy.ValidateSelectionRequest(request);

        RecoveryCandidate? picked = _deadlockVictimPolicy.SelectVictim(request);
        if (picked is not { } victim)
        {
            // 本 tick 无人可退（没走过路、退让无益、或还在冷却）。保持现状等下一 tick，
            // 兜底交给 <see cref="EnforceCycleStallWatchdog"/>，不允许静默卡住。
            return;
        }

        if (Array.IndexOf(candidateSnapshot, victim) < 0)
        {
            throw new InvalidOperationException(
                $"死锁受害者策略返回了请求之外的候选 {victim.RobotId}。");
        }

        RobotPlan victimPlan = _plans[victim.RobotId];
        if (victimPlan.Deadlock.RecoveryAttempts == int.MaxValue)
        {
            FailRobot(victim.RobotId, victimPlan);
            return;
        }

        if (!victimPlan.Execution.TryBeginDeadlockRetreat(
                new DeadlockRetreatState(
                    victim.SafeTarget,
                    victim.FirstStep,
                    victim.RequiresReplan,
                    DescribeDeadlockVictimSelection(victim))))
        {
            return;
        }
        (_traffic as IDynamicTrafficBatchProgressionRecoveryPort)
            ?.SuspendForRecovery(victim.RobotId);

        _deadlockRecoveryEpisodes.Begin(
            victim.RobotId,
            _tickCount,
            isRecoveryContextRetry:
                victimPlan.Deadlock.RecoveryAttempts > 0);
        BeginPostRetreatBarrier(victim.RobotId, victimPlan);
        if (_tuning.AvoidDeadlockReentry &&
            victimPlan.Deadlock.RecoveryAttempts > 0)
        {
            var reentryCells = new HashSet<GridPosition>(
                CollectCycleRemainingCells(
                    victim.RobotId,
                    cycle));
            foreach (string memberId in cycle)
            {
                if (!string.Equals(
                        memberId,
                        victim.RobotId,
                        StringComparison.Ordinal))
                {
                    reentryCells.UnionWith(ReadHeldCells(memberId));
                }
            }

            victimPlan.Deadlock.BeginRetreatReentryAvoidance(
                reentryCells,
                _tickCount,
                Math.Max(
                    _tuning.RetreatCooldownTicks,
                    _tuning.PostRetreatBarrierTicks));
        }

        victimPlan.SetDispatchState(DispatchState.Recovering);
        RecordDeadlockCycleRecoveryObservation(
            cycle,
            victim.RobotId);
        victimPlan.Deadlock.RecordAttempt(
            victimPlan.Execution.State.PathIndex);

        // 连续退让无效果：判定恢复无解，转入可观测失败态，不再无限重试。
        if (victimPlan.Deadlock.RecoveryAttempts >= _tuning.MaxRecoveryAttempts)
        {
            FailRobot(victim.RobotId, victimPlan);
        }
    }

    private void RecordDeadlockCycleRecoveryObservation(
        IReadOnlyList<string> cycle,
        string? victimRobotId)
    {
        const int maxObservations = 2_048;
        if (_deadlockCycleRecoveryObservations.Count >=
            maxObservations)
        {
            _deadlockCycleRecoveryObservations.RemoveAt(0);
        }
        _deadlockCycleRecoveryObservations.Add(
            new DeadlockCycleRecoveryObservation(
                _tickCount,
                Array.AsReadOnly(cycle.ToArray()),
                victimRobotId,
                Array.AsReadOnly(cycle
                    .OrderBy(robotId => robotId, StringComparer.Ordinal)
                    .Select(robotId =>
                    {
                        RobotPlan plan = _plans[robotId];
                        AgvRobot robot = FindRobot(robotId)
                            ?? throw new InvalidOperationException(
                                $"恢复环机器人 {robotId} 不存在。");
                        GridPosition currentCell =
                            CellOf(TrackedPoseOf(robot))
                            ?? throw new InvalidOperationException(
                                $"恢复环机器人 {robotId} 无有效格。");
                        IReadOnlyList<GridPosition> remaining =
                            plan.Execution.GetRemainingPathCopy();
                        const int maxDiagnosticCells = 256;
                        return new DeadlockCycleRobotRecoveryObservation(
                            robotId,
                            currentCell,
                            plan.Execution.TryGetGoal(out GridPosition goal)
                                ? goal
                                : null,
                            Array.AsReadOnly(remaining
                                .Take(maxDiagnosticCells)
                                .ToArray()),
                            RemainingPathTruncated:
                                remaining.Count > maxDiagnosticCells);
                    })
                    .ToArray())));
    }

    /// <summary>
    /// 前车预计在退让冷却窗内离开时，先保持等待，不启动逐格退让。
    /// </summary>
    /// <remarks>
    /// 普通策略最多复用退让冷却窗；固定车道恢复需要尽快释放单列，观察窗最多
    /// 4 tick（0.2秒）。窗口耗尽后仍按原死锁策略选受害者，不会无限等待。
    /// </remarks>
    private bool ShouldWaitForQuickBlockerRelease(
        IReadOnlyList<string> cycle)
    {
        int quickReleaseWaitTicks =
            _trafficScheduler is
                ITrafficSchedulingTransitionGuidance
                ? Math.Min(
                    _tuning.RetreatCooldownTicks,
                    4)
                : _tuning.RetreatCooldownTicks;
        double maximumReleaseSeconds =
            quickReleaseWaitTicks * StepSeconds;
        foreach (string robotId in cycle)
        {
            RobotPlan plan = _plans[robotId];
            bool hasWaiting = plan.Execution.TryGetWaiting(
                out ExecutionWaitObservation waiting);
            bool hasBlockedCell = plan.Execution.TryGetBlockedCell(
                out BlockedCellObservation blockedCell);
            if (!hasWaiting ||
                waiting.BlockingRobotId is not { } blockerId ||
                !hasBlockedCell ||
                !TryEstimateBlockerReleaseSeconds(
                    blockerId,
                    blockedCell.Cell,
                    out double releaseSeconds) ||
                releaseSeconds > maximumReleaseSeconds)
            {
                continue;
            }

            if (plan.DeadlockRetreatWaitSinceTick < 0)
            {
                plan.BeginDeadlockRetreatWait(_tickCount);
            }
            if (_tickCount - plan.DeadlockRetreatWaitSinceTick <
                quickReleaseWaitTicks)
            {
                return true;
            }

            plan.ResetDeadlockRetreatWait();
        }

        return false;
    }

    /// <summary>
    /// 等待链中存在“无任务且静止”的阻塞车时，先把该车挪到相邻空闲格。
    /// </summary>
    /// <remarks>
    /// 环检测只能看到“谁在等谁”；一个已经完成任务、只占着走廊格的车不等待任何人，
    /// 因此不会出现在环里，但实际挡住了整条通路。这里只移动当前无任务、已停稳且
    /// 没有人工/退让意图的车辆，不改动它的业务目标；下一次任务会从新位置规划。
    /// </remarks>
    private bool TryEvacuateStationaryBlocker()
    {
        var routePressure = new Dictionary<GridPosition, int>();
        foreach (RobotPlan plan in _plans.Values)
        {
            foreach (GridPosition cell in
                     plan.Execution.GetRemainingPathCopy())
            {
                routePressure[cell] =
                    routePressure.GetValueOrDefault(cell) + 1;
            }
        }

        foreach (KeyValuePair<string, RobotPlan> entry in
                 _plans.OrderBy(item => item.Key, StringComparer.Ordinal))
        {
            RobotPlan waitingPlan = entry.Value;
            if (waitingPlan.State != DispatchState.Waiting ||
                !waitingPlan.Execution.TryGetWaiting(
                    out ExecutionWaitObservation waiting) ||
                waiting.BlockingRobotId is not { } blockerId ||
                string.Equals(
                    blockerId,
                    entry.Key,
                    StringComparison.Ordinal) ||
                _robotTaskPresence(blockerId) ||
                !_plans.TryGetValue(blockerId, out RobotPlan? blockerPlan) ||
                blockerPlan.State is not (
                    DispatchState.Idle or DispatchState.Arrived) ||
                blockerPlan.Execution.HasDeadlockRetreat ||
                blockerPlan.Execution.HasManualForwardRun ||
                blockerPlan.Execution.TryGetManualDirectTarget(out _))
            {
                continue;
            }

            AgvRobot? blocker = FindRobot(blockerId);
            if (blocker is not { IsIdle: true } ||
                CellOf(TrackedPoseOf(blocker)) is not { } blockerCell)
            {
                continue;
            }

            Span<GridPosition> neighbors =
                stackalloc GridPosition[GridNeighbors.MaxNeighborCount];
            int count = GridNeighbors.WriteWalkableNeighbors(
                _map,
                blockerCell,
                neighbors);
            GridPosition? selected = null;
            int selectedPressure = int.MaxValue;
            for (int index = 0; index < count; index++)
            {
                GridPosition candidate = neighbors[index];
                if (!IsRetreatCellFree(candidate, blockerId))
                {
                    continue;
                }

                int pressure =
                    routePressure.GetValueOrDefault(candidate);

                if (selected is null ||
                    pressure < selectedPressure ||
                    pressure == selectedPressure &&
                    (candidate.Row < selected.Value.Row ||
                     candidate.Row == selected.Value.Row &&
                     candidate.Column < selected.Value.Column))
                {
                    selected = candidate;
                    selectedPressure = pressure;
                }
            }

            if (selected is not { } target)
            {
                continue;
            }

            SetGoal(blockerId, target);
            return true;
        }

        return false;
    }

    private void BeginPostRetreatBarrier(
        string victimRobotId,
        RobotPlan plan)
    {
        if (_tuning.PostRetreatBarrierTicks == 0)
        {
            plan.Deadlock.ClearPostRetreatBarrier();
            return;
        }

        GridPosition? blockingCell = null;
        string? blockingRobotId = null;
        if (plan.Execution.TryGetBlockedCell(
                out BlockedCellObservation blockedCell))
        {
            blockingCell = blockedCell.Cell;
            blockingRobotId =
                _traffic.Table.GetOwner(blockedCell.Cell);
        }

        if (plan.Execution.TryGetWaiting(
                out ExecutionWaitObservation waiting) &&
            waiting.BlockingRobotId is { } waitingFor)
        {
            blockingRobotId ??= waitingFor;
            if (blockingCell is null)
            {
                foreach (GridPosition cell in
                         plan.Execution.GetRemainingPathCopy())
                {
                    if (string.Equals(
                            _traffic.Table.GetOwner(cell),
                            waitingFor,
                            StringComparison.Ordinal))
                    {
                        blockingCell = cell;
                        break;
                    }
                }
            }
        }

        if (blockingCell is null)
        {
            IReadOnlyDictionary<string, IReadOnlyList<string>>
                waitEdges = _traffic.GetWaitForEdgesCopy();
            string? trafficBlockingRobot =
                waitEdges.TryGetValue(
                    victimRobotId,
                    out IReadOnlyList<string>? blockers)
                    ? blockers
                        .Order(StringComparer.Ordinal)
                        .FirstOrDefault()
                    : null;
            if (trafficBlockingRobot is not null)
            {
                blockingRobotId ??= trafficBlockingRobot;
                foreach (GridPosition cell in
                         plan.Execution.GetRemainingPathCopy())
                {
                    if (string.Equals(
                            _traffic.Table.GetOwner(cell),
                            trafficBlockingRobot,
                            StringComparison.Ordinal))
                    {
                        blockingCell = cell;
                        break;
                    }
                }
            }
        }

        if (blockingCell is not { } barrierCell ||
            blockingRobotId is null)
        {
            plan.Deadlock.ClearPostRetreatBarrier();
            return;
        }

        plan.Deadlock.BeginPostRetreatBarrier(
            barrierCell,
            blockingRobotId,
            _tickCount,
            _tuning.PostRetreatBarrierTicks);
        PostRetreatBarrierStartCount = SaturatingIncrement(
            PostRetreatBarrierStartCount);
    }

    private string DescribeDeadlockVictimSelection(
        RecoveryCandidate victim) =>
        string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"{DeadlockVictimPolicyId};waitSince={victim.WaitingSinceTick};" +
            $"remaining={victim.RemainingPathCells};order={victim.DispatchOrder};" +
            $"held={victim.HeldReservationCells}");

    /// <summary>
    /// 找出一格可以退的**安全格**，并给出下一小步的落点。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 安全格的定义：**当前无他人预约**，且**不在环内其它车还没走完的路径上**。
    /// </para>
    /// <para>
    /// 后半句是关键：同一条走廊上退一格并不解开死锁——退到的位置依然在对方的必经之路上，
    /// 对方还是过不去，两车只会在原地来回推。只有退到对方路径之外，让让才真正变成「让对方过去」。
    /// 找不到这样的格就不让，交给看门狗报失败，而不是做一个无效动作假装恢复。
    /// </para>
    /// <para>
    /// 两档优先级：先退已经在既定路径上走过的格（路径不用换，代价最小）；
    /// 都不行才退到路径外的相邻格，并标记需要重新规划。
    /// </para>
    /// </remarks>
    private bool TryFindRetreatTarget(
        AgvRobot robot,
        RobotPlan plan,
        string selfId,
        IReadOnlyList<string> cycle,
        out DeadlockRetreatState intent,
        out RetreatRiskMetrics risk)
    {
        intent = default;
        risk = default;

        if (CellOf(TrackedPoseOf(robot)) is not { } currentCell)
        {
            return false;
        }

        var blocked = CollectCycleRemainingCells(selfId, cycle);

        plan.Execution.TryGetActivePath(
            out IReadOnlyList<GridPosition> route,
            out int routeIndex);
        (DeadlockRetreatState Intent, RetreatRiskMetrics Risk)?
            TryFind(bool allowPeerPaths)
        {
            bool IsCandidate(GridPosition cell) =>
                _map.IsWalkable(cell) &&
                IsRetreatCellFree(cell, selfId) &&
                (allowPeerPaths || !blocked.Contains(cell));

            // 第一档：退到既定路径上**已经走过**的格，路径一字不改，代价最小。
            if (routeIndex >= 1)
            {
                GridPosition first = route[routeIndex - 1];
                if (IsAdjacent(currentCell, first) &&
                    TrafficTransitionRules.IsAllowed(
                        _trafficScheduler,
                        currentCell,
                        first) &&
                    IsCandidate(first))
                {
                    for (int i = routeIndex - 1; i >= 0; i--)
                    {
                        if (!TrafficTransitionRules
                                .IsHistoricalRetreatAllowed(
                                    _trafficScheduler,
                                    route,
                                    routeIndex,
                                    i))
                        {
                            continue;
                        }
                        GridPosition cell = route[i];
                        if (!IsCandidate(cell))
                        {
                            continue;
                        }

                        var foundIntent = new DeadlockRetreatState(
                            cell,
                            first,
                            RequiresReplan: false);
                        return (
                            foundIntent,
                            MeasureRetreatRisk(
                                selfId,
                                cycle,
                                route,
                                foundIntent));
                    }
                }
            }

            // 第二档：退到路径外的相邻安全格，退完后重新规划。
            // 这一步给「身后没有历史格」的车保留出口。
            Span<GridPosition> neighbors = stackalloc GridPosition[4];
            neighbors[0] = new GridPosition(
                currentCell.Row - 1,
                currentCell.Column);
            neighbors[1] = new GridPosition(
                currentCell.Row,
                currentCell.Column + 1);
            neighbors[2] = new GridPosition(
                currentCell.Row + 1,
                currentCell.Column);
            neighbors[3] = new GridPosition(
                currentCell.Row,
                currentCell.Column - 1);

            foreach (GridPosition neighbor in neighbors)
            {
                if (!TrafficTransitionRules.IsAllowed(
                        _trafficScheduler,
                        currentCell,
                        neighbor) ||
                    !IsCandidate(neighbor) ||
                    IsOnRouteAhead(route, routeIndex, neighbor))
                {
                    continue;
                }

                var foundIntent = new DeadlockRetreatState(
                    neighbor,
                    neighbor,
                    RequiresReplan: true);
                return (
                    foundIntent,
                    MeasureRetreatRisk(
                        selfId,
                        cycle,
                        route,
                        foundIntent));
            }

            return null;
        }

        if (!_tuning.AvoidDeadlockReentry)
        {
            if (TryFind(_tuning.RetreatIntoPeersPath) is
                { } historicalRetreat)
            {
                intent = historicalRetreat.Intent;
                risk = historicalRetreat.Risk;
                return true;
            }

            return false;
        }

        // 防重入候选先找完全避开环内同伴路径的落点。只有确实没有安全落点时才
        // 使用配置放宽条件，避免把放宽当成首选。
        if (TryFind(allowPeerPaths: false) is
            { } safeRetreat)
        {
            intent = safeRetreat.Intent;
            risk = safeRetreat.Risk;
            return true;
        }

        if (TryFind(allowPeerPaths: true) is
            { } relaxedRetreat)
        {
            intent = relaxedRetreat.Intent;
            risk = relaxedRetreat.Risk;
            return true;
        }

        return false;
    }

    /// <summary>
    /// 某格是否因为落在对方剩余路径上而被排除。
    /// </summary>
    /// <remarks>
    /// <see cref="FleetTuningOptions.RetreatIntoPeersPath"/> 为 true 时直接放行：
    /// 允许退到「对方还没走到」的格。这是解开一格宽走廊互锁的**唯一**出路——
    /// 严格判据下走廊里没有任何一格是安全的。
    /// 代价是两车短暂共用一条走廊，但环在几 tick 内就解开，
    /// 比起「双方干等 30 秒后被一起判停」这个代价可以接受。
    /// </remarks>
    private RetreatRiskMetrics MeasureRetreatRisk(
        string selfId,
        IReadOnlyList<string> cycle,
        IReadOnlyList<GridPosition>? ownRoute,
        DeadlockRetreatState retreat)
    {
        var retreatCells = new HashSet<GridPosition>();
        if (!retreat.RequiresReplan &&
            ownRoute is { Count: > 0 })
        {
            int targetIndex = IndexOf(ownRoute, retreat.Target);
            int stepIndex = retreat.Step is { } step
                ? IndexOf(ownRoute, step)
                : -1;
            if (targetIndex >= 0 && stepIndex >= 0)
            {
                int from = Math.Min(targetIndex, stepIndex);
                int to = Math.Max(targetIndex, stepIndex);
                for (int i = from; i <= to; i++)
                {
                    retreatCells.Add(ownRoute[i]);
                }
            }
        }

        retreatCells.Add(retreat.Target);
        if (retreat.Step is { } firstStep)
        {
            retreatCells.Add(firstStep);
        }

        bool targetOnPeerRoute = false;
        bool firstStepOnPeerRoute = false;
        int pathOverlap = 0;
        int reentryPressure = 0;
        foreach (string otherId in cycle)
        {
            if (string.Equals(otherId, selfId, StringComparison.Ordinal) ||
                !_plans.TryGetValue(otherId, out RobotPlan? other) ||
                !other.Execution.TryGetActivePath(
                    out IReadOnlyList<GridPosition> otherRoute,
                    out int otherPathIndex))
            {
                continue;
            }

            int from = Math.Clamp(
                otherPathIndex,
                0,
                otherRoute.Count - 1);
            for (int i = from; i < otherRoute.Count; i++)
            {
                GridPosition cell = otherRoute[i];
                if (cell == retreat.Target)
                {
                    targetOnPeerRoute = true;
                }
                if (retreat.Step is { } step && cell == step)
                {
                    firstStepOnPeerRoute = true;
                }
                if (!retreatCells.Contains(cell))
                {
                    continue;
                }

                pathOverlap++;
                reentryPressure += otherRoute.Count - i;
            }
        }

        int endpointOverlap =
            (targetOnPeerRoute ? 1 : 0) +
            (retreat.Step is { } first &&
             first != retreat.Target &&
             firstStepOnPeerRoute ? 1 : 0);
        return new RetreatRiskMetrics(
            endpointOverlap,
            pathOverlap,
            reentryPressure);
    }

    private static int IndexOf(
        IReadOnlyList<GridPosition> cells,
        GridPosition target)
    {
        for (int i = 0; i < cells.Count; i++)
        {
            if (cells[i] == target)
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>估算退让位置重新规划回原目标的路径风险。</summary>
    private PostRetreatPathMetrics EstimatePostRetreatPath(
        AgvRobot robot,
        RobotPlan plan,
        DeadlockRetreatState retreat,
        string selfId,
        IReadOnlyList<string> cycle)
    {
        if (!plan.Execution.TryGetGoal(out GridPosition goal) ||
            goal == retreat.Target)
        {
            return new PostRetreatPathMetrics(0, 0, 0, false);
        }

        var request = new PathPlanningRequest(
            _map,
            retreat.Target,
            goal,
            InitialHeadingRadians: TrackedPoseOf(robot).ThetaRadians,
            CellPenalties:
                CreateTrafficRouteGuidancePenalties(
                    retreat.Target,
                    goal),
            Motion: new PathMotionParameters(
                robot.LinearMotion.MaxSpeedMps,
                robot.LinearMotion.AccelerationMps2,
                robot.Rotation.AngularSpeedDegPerSec),
            ForbiddenTransitions:
                (_trafficScheduler as
                    ITrafficSchedulingTransitionGuidance)?
                    .CreateForbiddenTransitions());
        PathResult result = PlanWithPathPort(request);

        if (_tuning.TrafficAwarePlanning)
        {
            TrafficPlanningContext context =
                CollectTrafficPlanningContext(selfId);
            result = PlanWithPathPort(request with
            {
                BlockedCells = context.BlockedCells.ToFrozenSet(),
                CellPenalties = MergeTrafficPenalties(
                    request.CellPenalties,
                    context.CellPenalties),
            });
            if (!result.Success &&
                context.BlockedCells.Count > 0 &&
                result.FailureReason == PathFailureReason.Unreachable)
            {
                result = PlanWithPathPort(
                    request with { BlockedCells = null });
            }
        }

        if (!result.Success)
        {
            return new PostRetreatPathMetrics(
                Cost: int.MaxValue,
                OverlapCells: 0,
                ReentryPressure: 0,
                PlanningFailed: true);
        }

        (int overlapCells, int pressure) =
            MeasurePathOverlap(selfId, cycle, result.Cells);
        return new PostRetreatPathMetrics(
            Math.Max(0, result.Cells.Count - 1),
            overlapCells,
            pressure,
            PlanningFailed: false);
    }

    private (int OverlapCells, int ReentryPressure) MeasurePathOverlap(
        string selfId,
        IReadOnlyList<string> cycle,
        IReadOnlyList<GridPosition> path)
    {
        var pathCells = new HashSet<GridPosition>(path);
        int overlap = 0;
        int pressure = 0;
        foreach (string otherId in cycle)
        {
            if (string.Equals(otherId, selfId, StringComparison.Ordinal) ||
                !_plans.TryGetValue(otherId, out RobotPlan? other) ||
                !other.Execution.TryGetActivePath(
                    out IReadOnlyList<GridPosition> otherRoute,
                    out int otherPathIndex))
            {
                continue;
            }

            int from = Math.Clamp(
                otherPathIndex,
                0,
                otherRoute.Count - 1);
            for (int i = from; i < otherRoute.Count; i++)
            {
                if (!pathCells.Contains(otherRoute[i]))
                {
                    continue;
                }

                overlap++;
                pressure += otherRoute.Count - i;
            }
        }

        return (overlap, pressure);
    }

    /// <summary>两格是否四邻接相邻。用曼哈顿距离判定，与网格邻接口径一致。</summary>
    private static bool IsAdjacent(GridPosition a, GridPosition b) =>
        Math.Abs((long)a.Row - b.Row) +
        Math.Abs((long)a.Column - b.Column) == 1;

    /// <summary>环内其它车剩余路径的并集。退让落点必须落在它之外。</summary>
    private HashSet<GridPosition> CollectCycleRemainingCells(string selfId, IReadOnlyList<string> cycle)
    {
        var blocked = new HashSet<GridPosition>();

        foreach (string otherId in cycle)
        {
            if (string.Equals(otherId, selfId, StringComparison.Ordinal))
            {
                continue;
            }

            if (_plans.TryGetValue(otherId, out RobotPlan? other) &&
                other.Execution.TryGetActivePath(
                    out IReadOnlyList<GridPosition> otherRoute,
                    out int otherPathIndex))
            {
                int from = Math.Clamp(
                    otherPathIndex,
                    0,
                    otherRoute.Count - 1);
                for (int i = from; i < otherRoute.Count; i++)
                {
                    blocked.Add(otherRoute[i]);
                }
            }
        }

        return blocked;
    }

    /// <summary>某格是否可以被自己退过去：空闲或本来就自己持有。</summary>
    private bool IsRetreatCellFree(GridPosition cell, string selfId)
    {
        string? owner = _traffic.Table.GetOwner(cell);
        return owner is null || string.Equals(owner, selfId, StringComparison.Ordinal);
    }

    /// <summary>某格是否在自己路径的当前位置或前方。</summary>
    private static bool IsOnRouteAhead(IReadOnlyList<GridPosition> route, int pathIndex, GridPosition cell)
    {
        for (int i = Math.Max(0, pathIndex); i < route.Count; i++)
        {
            if (route[i] == cell)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 执行退让：保留「所在格 + 下一小步」、释放前方整段，再下发后退指令。
    /// </summary>
    /// <remarks>
    /// 顺序不能反。先退后释放的话，机器人一边往后走一边仍占着前方整段，
    /// 阻塞方拿不到任何资源，环根本没被解开；而退让目标格若没有先锁住，
    /// 别人可能在这一 tick 抢走它，机器人退过去就撞在别人的预约格上。
    /// </remarks>
    private bool TryAdvanceRetreat(AgvRobot robot, RobotPlan plan)
    {
        plan.SetDispatchState(DispatchState.Recovering);
        if (!robot.IsIdle)
        {
            return false;
        }

        Pose2D trackedPose = TrackedPoseOf(robot);
        if (CellOf(trackedPose) is not { } currentCell)
        {
            FailExecution(
                robot,
                plan,
                PathExecutionController.InvalidPoseFailureCode,
                $"机器人 {robot.RobotId} 的退让位姿无法映射到有效地图格。");
            return false;
        }

        if (!plan.Execution.TryResolveDeadlockRetreatStep(
                currentCell,
                out DeadlockRetreatState retreat,
                out GridPosition step))
        {
            AbortRetreat(
                robot.RobotId,
                plan,
                currentCell);
            return false;
        }

        if (currentCell == retreat.Target)
        {
            CompleteRetreat(robot, plan, retreat);
            return false;
        }

        if (!TrafficTransitionRules.IsAllowed(
                _trafficScheduler,
                currentCell,
                step))
        {
            AbortRetreat(
                robot.RobotId,
                plan,
                currentCell);
            return false;
        }

        // 退让是逐格后退，不是一次跳好几格：每一格都要重新申请、都要真实跑完。
        ReservationResult reservation = TryReserveTraffic(
            robot.RobotId,
            new[] { currentCell, step });
        if (!reservation.IsGranted)
        {
            // 目标已被抢走：本次退让作废，下一 tick 重新选受害者。
            // 先把预约收回到脚下这一格再放弃：Turn 分支会带着「脚下+目标」两格的预约
            // 停在原地等下一 tick 掉头，若此刻直接 Abort，车会以 Waiting 状态占着
            // 两格不放，阻塞方照样拿不到资源，环还解不开。
            RequireCurrentCellReservation(
                robot.RobotId,
                currentCell,
                "退让放弃收尾");
            AbortRetreat(
                robot.RobotId,
                plan,
                currentCell);
            return false;
        }

        WorldPosition center = _map.GetCellCenter(step);
        double desired = Math.Atan2(
            center.YMeters - trackedPose.YMeters,
            center.XMeters - trackedPose.XMeters);

        double deltaDegrees = Pose2D.ShortestDeltaRadians(
            trackedPose.ThetaRadians,
            desired) * 180.0 / Math.PI;

        if (Math.Abs(deltaDegrees) <= 1.0)
        {
            // 车头已对准退让格：前进，距离取沿轴的投影（正）。
            bool submitted = TrySubmitExecutionCommand(
                robot,
                plan,
                new RobotCommand.Move(
                    Math.Max(0.0, AxialProjection(trackedPose, center))));
            if (!submitted)
            {
                return false;
            }
        }
        else
        {
            // 其余角度一律**原地转向**，下一 tick 再下发位移。
            // 这包括「退让格在正后方」——本阶段机器人不支持倒车（见 RobotCommand.Move），
            // 要回到身后的格必须先掉头。掉头比倒车多花一次转向，但它与真机能力一致，
            // 也让「车头永远指向即将行进的方向」成为可依赖的视觉不变量。
            _ = TrySubmitExecutionCommand(
                robot,
                plan,
                new RobotCommand.Turn(deltaDegrees));
            return false;
        }

        if (retreat.SelectionReason?.StartsWith(
                "cooperative-sidestep;",
                StringComparison.Ordinal) != true)
        {
            _deadlockRecoveryCount =
                SaturatingIncrement(_deadlockRecoveryCount);
        }

        return false;
    }

    /// <summary>退让到位后的收尾：把路径索引退回去、预约收缩到脚下这一格、进入让行冷却。</summary>
    private void CompleteRetreat(
        AgvRobot robot,
        RobotPlan plan,
        DeadlockRetreatState retreat)
    {
        plan.Execution.CompleteDeadlockRetreat(retreat);

        // 只留脚下这一格：前方全放给阻塞方，否则环还在。
        RequireCurrentCellReservation(
            robot.RobotId,
            retreat.Target,
            "死锁退让到达");
        (_traffic as IDynamicTrafficBatchProgressionRecoveryPort)
            ?.ResumeAfterRecovery(robot.RobotId, retreat.Target);

        plan.Deadlock.BeginRetreatCooldown(
            _tickCount,
            _tuning.RetreatCooldownTicks);
        plan.SetDispatchState(DispatchState.Recovering);
        _deadlockRecoveryEpisodes.Complete(
            robot.RobotId,
            _tickCount);
    }

    /// <summary>退让放弃：收回标志，让这台车下一 tick 还能被重新选中。</summary>
    private void AbortRetreat(
        string robotId,
        RobotPlan plan,
        GridPosition currentCell)
    {
        plan.Execution.AbortDeadlockRetreat(currentCell);
        (_traffic as IDynamicTrafficBatchProgressionRecoveryPort)
            ?.ResumeAfterRecovery(robotId, currentCell);
        plan.Deadlock.ClearPostRetreatBarrier();
        _deadlockRecoveryEpisodes.Abort(robotId, _tickCount);
        plan.SetDispatchState(
            plan.Execution.HasGoal
                ? DispatchState.AwaitingReservation
                : DispatchState.Idle);
    }

    /// <summary>
    /// 到达后把整段预约收缩到脚下这一格。
    /// </summary>
    /// <remarks>
    /// 不收缩的话，最后一段的预约会永久占着整条走廊——包括后面根本不会再去的格。
    /// 他人无法通行，环也永远解不开。到达后车只在原地停着，占住脚下这一格就够。
    /// </remarks>
    private void ShrinkReservationToCurrentCell(AgvRobot robot, RobotPlan plan)
    {
        if (plan.Execution.IsReservationShrunk)
        {
            return;
        }

        GridPosition cell = CellOf(TrackedPoseOf(robot))
            ?? throw new InvalidOperationException(
                $"机器人 {robot.RobotId} 到达收尾时位姿不在有效地图格内。");
        plan.Execution.RequireReservationShrunkToCurrentCell(
            robot.RobotId,
            _traffic,
            cell);
    }

    /// <summary>把某台车转入明确的失败态：停机、释放预约、只保留当前格。</summary>
    /// <remarks>
    /// <para>
    /// 失败态是**可观测**的局部状态，不自动升级全局故障：在冷却启用且
    /// <see cref="FleetTuningOptions.MaxExecutionRetryAttempts"/> 尚有余量时，
    /// <see cref="TryAdvanceDispatch"/> 会清除失败态并从当前位置重新规划；预算耗尽后
    /// 保持 <see cref="DispatchState.ExecutionFailed"/>，由 TASK 无进展超时或注入的
    /// 执行失败处置策略收敛。
    /// </para>
    /// <para>
    /// **为什么必须能自动清**：早前失败态是永久的——车停下、仍在调度里但被
    /// <see cref="TryAdvanceDispatch"/> 第一行直接跳过，任务靠无进展超时（120 秒）兜底，
    /// 表现为「这台车从此再也不动了」。若它恰好停在一格宽的走廊里，那条通路就此永久关闭，
    /// 后面的车全部堵死。对一台演示用的仿真来说，「停下来想一想再重试」
    /// 远优于「永久报废」。
    /// </para>
    /// <para>
    /// 自动重试开始时**清掉路径保留目标**：车已经停在失败位置，旧路径的 PathIndex
    /// 不再可信，必须从当前位置重新规划，否则会朝一个已经走不到的方向继续下发指令。
    /// </para>
    /// </remarks>
    private void FailRobot(string robotId, RobotPlan plan)
    {
        _deadlockRecoveryEpisodes.Fail(robotId, _tickCount);
        AgvRobot? robot = FindRobot(robotId);
        GridPosition? cell =
            robot is null ? null : CellOf(TrackedPoseOf(robot));

        // 车还停在原地，这一格必须继续占住，否则别人会「合法」地开进来。
        if (cell is { } parked)
        {
            RequireCurrentCellReservation(
                robotId,
                parked,
                "死锁恢复失败收尾");
        }
        else
        {
            ReleaseTraffic(robotId, "死锁恢复失败收尾");
        }

        robot?.Stop();
        plan.SetDispatchState(DispatchState.DeadlockRecoveryFailed);
        plan.Execution.FailDeadlockRecovery(
            "DEADLOCK_RECOVERY_FAILED",
            "deadlock-recovery-failed",
            cell,
            _tickCount);

        plan.Deadlock.DeferRetryUntil(
            SaturatingTickAdd(
                _tickCount,
                _tuning.FailedRetryCooldownTicks));
    }

    /// <summary>
    /// 收敛一次底层执行失败：停止当前机器人、释放多余预约并发布稳定执行结果。
    /// </summary>
    /// <remarks>
    /// 该失败不升级为全局 SIM Faulted，也不自动解释为任务失败。任务层如何重派、
    /// 隔离或等待人工处置仍属待决策略；本方法只保证执行事实不会静默丢失。
    /// </remarks>
    private void FailExecution(
        AgvRobot robot,
        RobotPlan plan,
        string code,
        string? detail)
    {
        PathExecutionController.ValidateFailureOutcome(code, detail);
        GridPosition? cell = CellOf(TrackedPoseOf(robot));
        if (cell is { } parked)
        {
            try
            {
                RequireCurrentCellReservation(
                    robot.RobotId,
                    parked,
                    "执行失败收尾");
            }
            catch (InvalidOperationException exception)
            {
                throw new InvalidOperationException(
                    $"{exception.Message} 原始执行失败 {code}: " +
                    $"{detail ?? "无详情"}",
                    exception);
            }
        }
        else
        {
            ReleaseTraffic(robot.RobotId, "执行失败收尾");
        }

        robot.Stop();
        plan.Execution.FailExecution(
            robot.RobotId,
            _traffic,
            cell,
            code,
            detail,
            SaturatingTickAdd(
                _tickCount,
                _tuning.FailedRetryCooldownTicks),
            _tickCount);
        plan.SetDispatchState(DispatchState.ExecutionFailed);
        _executionFailureCount = SaturatingIncrement(_executionFailureCount);
    }

    private bool TrySubmitExecutionCommand(
        AgvRobot robot,
        RobotPlan plan,
        RobotCommand command)
    {
        DeviceCommandResult result = plan.Execution.SubmitCommand(command);
        if (result.IsAccepted)
        {
            return true;
        }

        FailExecution(
            robot,
            plan,
            DeviceFailureCodes.From(result.Acceptance),
            result.Reason);
        return false;
    }

    /// <summary>
    /// 非环阻塞看门狗：等待方持续等**同一个方格**超过 <see cref="BlockedStallTicks"/>，
    /// 判定永久受阻，转入 <see cref="DispatchState.DeadlockRecoveryFailed"/>。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 与 <see cref="EnforceCycleStallWatchdog"/> 的分工：那个管成环的死锁（能抓出环、
    /// 能选受害车退让）；这个管**不成环**的单向永久阻塞——阻塞方占着一格停那儿不动，
    /// 等待方等它，而它不等任何人。等待环算法看不见这种形状，必须单独兜底。
    /// </para>
    /// <para>
    /// 计时锚在**阻塞方格**上而不是「等了多久」：正常排队时前车开走、阻塞方格随即改变，
    /// 计时自动清零；只有前车真的不动，格子才会一直是同一个。
    /// </para>
    /// <para>
    /// 阈值到达后转 <see cref="DispatchState.DeadlockRecoveryFailed"/>。
    /// 不在这里尝试绕行重规划：实测（2026-11-30）在「同一格卡满 60 秒」时才重算，
    /// 对用户感知的死锁时长毫无帮助（该响的时候已经不响了），反而把最坏静止
    /// 从 119 秒抬高到 459 秒——绕出去的路更长，静默时间被拖长。
    /// 要缩短死锁时长必须靠退让判据与冷却，不是靠最后一刻换路。
    /// </para>
    /// </remarks>
    private void EnforceBlockedStallWatchdog()
    {
        foreach (KeyValuePair<string, RobotPlan> entry in _plans)
        {
            RobotPlan plan = entry.Value;

            // 退让中、已失败、已到达都不计：它们本来就不该被这条规则判停。
            BlockedCellObservation observation =
                plan.Execution.ObserveWaitForBlockedCell(
                    isWaiting: plan.State == DispatchState.Waiting,
                    _tickCount);
            if (!observation.HasBlockedCell)
            {
                continue;
            }

            if (_tickCount - observation.SinceTick < _tuning.BlockedStallTicks)
            {
                continue;
            }

            FailRobot(entry.Key, plan);

            // 记账：把这次判停写进最后失败原因，界面与日志能看出是「被同一格卡住」
            // 而不是规划失败——两者的处置完全不同，混在一起就没法诊断。
            plan.Execution.RecordFailureReason(PathFailureReason.Unreachable);
        }
    }

    /// <remarks>
    /// 与 <see cref="MaxRecoveryAttempts"/> 互补：那个管「退了 N 次都没用」，
    /// 这个管「连一次都退不了」（无安全格可退），两者都不允许静默卡住。
    /// </remarks>
    private void EnforceCycleStallWatchdog(IReadOnlyList<string> cycle)
    {
        var nowInCycle = new HashSet<string>(cycle, StringComparer.Ordinal);

        foreach (KeyValuePair<string, RobotPlan> entry in _plans)
        {
            RobotPlan plan = entry.Value;

            if (!nowInCycle.Contains(entry.Key))
            {
                plan.Deadlock.ClearCycle();
                continue;
            }

            if (plan.Deadlock.DeadlockSinceTick < 0)
            {
                plan.Deadlock.BeginCycleIfNeeded(_tickCount);
                continue;
            }

            if (plan.State == DispatchState.DeadlockRecoveryFailed)
            {
                continue;
            }

            if (plan.Deadlock.CycleAge(_tickCount) >= _tuning.DeadlockStallTicks)
            {
                FailRobot(entry.Key, plan);
            }
        }
    }

    internal ReservationResult TryReserveTraffic(
        string robotId,
        IReadOnlyList<GridPosition> segment,
        bool recordWaitRelation = true)
    {
        if (_trafficScheduler is
                ITrafficSchedulingTransitionGuidance guidance)
        {
            IReadOnlySet<(
                GridPosition From,
                GridPosition To)> forbidden =
                    guidance.CreateForbiddenTransitions();
            for (int index = 1;
                 index < segment.Count;
                 index++)
            {
                if (forbidden.Contains(
                        (segment[index - 1],
                         segment[index])))
                {
                    _fixedLaneDirectionRejectionCount =
                        SaturatingIncrement(
                            _fixedLaneDirectionRejectionCount);
                    return new ReservationResult(
                        ReservationOutcome
                            .RejectedByFixedLaneDirection);
                }
            }
        }
        ReservationResult result = _traffic.TryReserve(
            robotId,
            segment,
            recordWaitRelation);
        result.ValidateFor(robotId, nameof(result));
        if (result.BlockingCell is { } blockingCell &&
            (!_map.IsWithinBounds(blockingCell) ||
             !_map.IsWalkable(blockingCell)))
        {
            throw new InvalidOperationException(
                $"交通策略为机器人 {robotId} 返回了越界或不可通行阻塞格 " +
                $"({blockingCell.Row}, {blockingCell.Column})。");
        }

        if (result.BlockingRobotId is { } blockingRobotId &&
            !_plans.ContainsKey(blockingRobotId))
        {
            throw new InvalidOperationException(
                $"交通策略为机器人 {robotId} 返回了不存在的阻塞机器人 " +
                $"{blockingRobotId}。");
        }

        if (result.BlockingCell is { } blocked &&
            result.BlockingRobotId is { } blocker &&
            !string.Equals(
                _traffic.Table.GetOwner(blocked),
                blocker,
                StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"交通策略返回的阻塞机器人 {blocker} 与阻塞格 " +
                $"({blocked.Row}, {blocked.Column}) 的主人不一致。");
        }

        return result;
    }

    private void ReleaseTraffic(string robotId, string operation)
    {
        if (!_traffic.Release(robotId))
        {
            throw new InvalidOperationException(
                $"交通策略在{operation}时未能释放机器人 {robotId} 的预约。");
        }
    }

    private static int SaturatingIncrement(int value) =>
        value == int.MaxValue ? int.MaxValue : value + 1;

    private static bool IsRestorableExecutionState(
        DispatchState state) =>
        state is DispatchState.Idle
            or DispatchState.AwaitingReservation
            or DispatchState.Executing
            or DispatchState.Waiting
            or DispatchState.Recovering
            or DispatchState.Arrived
            or DispatchState.ManualDirect
            or DispatchState.ExecutionFailed
            or DispatchState.DeadlockRecoveryFailed;

    private static bool IsValidRobotId(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Length <= 128
        && value.All(character => !char.IsControl(character))
        && string.Equals(
            value,
            value.Trim(),
            StringComparison.Ordinal);

    private bool IsHeldOnlyCell(
        string robotId,
        GridPosition currentCell)
    {
        IReadOnlyList<GridPosition> held =
            _traffic.GetHeldCellsCopy(robotId)
            ?? throw new InvalidOperationException(
                $"交通策略为机器人 {robotId} 返回了 null 持有格副本。");
        return held.Count == 1
            && held[0] == currentCell
            && string.Equals(
                _traffic.Table.GetOwner(currentCell),
                robotId,
                StringComparison.Ordinal);
    }

    private static int SaturatingAdd(int value, int delta) =>
        delta > int.MaxValue - value
            ? int.MaxValue
            : value + delta;

    private static long SaturatingIncrement(long value) =>
        value == long.MaxValue ? long.MaxValue : value + 1;

    private static double SaturatingAdd(double current, double delta)
    {
        if (!double.IsFinite(current) ||
            current < 0.0 ||
            !double.IsFinite(delta) ||
            delta < 0.0)
        {
            throw new InvalidOperationException(
                "累计运行指标必须由非负有限值累加。");
        }

        return current > double.MaxValue - delta
            ? double.MaxValue
            : current + delta;
    }

    private static long SaturatingTickAdd(long tick, long duration)
    {
        if (tick < 0 || duration < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(duration),
                "tick 与增量必须非负。");
        }

        return tick > long.MaxValue - duration
            ? long.MaxValue
            : tick + duration;
    }

    private void RequireCurrentCellReservation(
        string robotId,
        GridPosition currentCell,
        string operation)
    {
        IReadOnlyList<GridPosition> held = _traffic.GetHeldCellsCopy(robotId);
        if (held is null)
        {
            throw new InvalidOperationException(
                $"交通策略为机器人 {robotId} 返回了 null 持有格副本。");
        }

        if (held.Count == 1 &&
            held[0] == currentCell &&
            string.Equals(
                _traffic.Table.GetOwner(currentCell),
                robotId,
                StringComparison.Ordinal))
        {
            return;
        }

        ReservationResult result = TryReserveTraffic(
            robotId,
            new[] { currentCell },
            recordWaitRelation: false);
        if (!result.IsGranted)
        {
            string owner =
                _traffic.Table.GetOwner(currentCell) ?? "无";
            string heldText = string.Join(
                ", ",
                _traffic.GetHeldCells(robotId)
                    .Select(cell => $"({cell.Row},{cell.Column})"));
            throw new InvalidOperationException(
                $"机器人 {robotId} {operation}后无法重占当前格 " +
                $"({currentCell.Row}, {currentCell.Column})；" +
                $"当前格所有者 {owner}，持有格 " +
                $"{(heldText.Length == 0 ? "无" : heldText)}。");
        }
    }

    private AgvRobot? FindRobot(string robotId) =>
        _robots.FirstOrDefault(r => string.Equals(r.RobotId, robotId, StringComparison.Ordinal));

    internal bool TryGetPostRetreatBarrier(
        string robotId,
        out PostRetreatBarrier barrier)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        if (_plans.TryGetValue(robotId, out RobotPlan? plan) &&
            plan.Deadlock.TryGetPostRetreatBarrier(out barrier))
        {
            return true;
        }

        barrier = default;
        return false;
    }

    internal bool TryGetRetreatReentryCells(
        string robotId,
        out IReadOnlyList<GridPosition> cells)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        if (_plans.TryGetValue(robotId, out RobotPlan? plan))
        {
            return plan.Deadlock.TryGetRetreatReentryCells(
                _tickCount,
                out cells);
        }

        cells = Array.Empty<GridPosition>();
        return false;
    }

    /// <summary>退让后等待原阻塞方离开原阻塞格；等待有界，超时后恢复普通调度。</summary>
    private bool TryHoldForPostRetreatBarrier(RobotPlan plan)
    {
        if (!plan.Deadlock.TryGetPostRetreatBarrier(out PostRetreatBarrier barrier))
        {
            return false;
        }

        AgvRobot? blockingRobot = FindRobot(barrier.BlockingRobotId);
        string? owner = _traffic.Table.GetOwner(barrier.BlockingCell);
        bool blockerUnavailable =
            blockingRobot is null ||
            _plans.TryGetValue(
                barrier.BlockingRobotId,
                out RobotPlan? blockingPlan) &&
            blockingPlan.State is
                DispatchState.DeadlockRecoveryFailed or
                DispatchState.ExecutionFailed;
        bool released =
            _tickCount >= barrier.UntilTick ||
            blockerUnavailable ||
            !string.Equals(
                owner,
                barrier.BlockingRobotId,
                StringComparison.Ordinal);
        if (!released && blockingRobot is { } availableBlocker)
        {
            released =
                CellOf(TrackedPoseOf(availableBlocker)) !=
                barrier.BlockingCell;
        }
        if (released)
        {
            plan.Deadlock.ClearPostRetreatBarrier();
            return false;
        }

        plan.SetDispatchState(DispatchState.Recovering);
        return true;
    }

    /// <summary>
    /// 推进某台车的调度决策。返回 true 表示本 tick 允许它运动。
    /// </summary>
    private bool TryAdvanceDispatch(
        AgvRobot robot,
        RobotPlan plan,
        bool allowTrafficRequest)
    {
        if (!ValidateFixedLaneExemptionRouteToken(
                robot.RobotId,
                plan))
        {
            plan.Execution.MarkTrafficSchedulingDeferred(_tickCount);
            if (robot.IsIdle)
            {
                plan.SetDispatchState(DispatchState.AwaitingReservation);
            }
            return false;
        }

        // 已进入失败态的车：配置了自动重试冷却时到点恢复调度，否则永久退出。
        //
        // 永久退出的后果是这台车所在格被永久占住，若它停在一格宽走廊里，
        // 整条通路就此关闭——这才是「死锁之后一直不动」的收尾原因。
        // 冷却为 0（默认）时保持历史行为，既有的判停断言不受影响。
        if (plan.State == DispatchState.DeadlockRecoveryFailed)
        {
            if (!plan.Deadlock.TryBeginAutomaticRetry(
                    _tickCount,
                    _tuning.FailedRetryCooldownTicks,
                    _tuning.MaxRecoveryAttempts,
                    resetRecoveryBudget:
                        _tuning.ResetRecoveryBudgetAfterFailure))
            {
                return false;
            }

            plan.Execution.BeginAutomaticDeadlockRetry();
            plan.SetDispatchState(
                plan.Execution.HasGoal
                    ? DispatchState.AwaitingReservation
                    : DispatchState.Idle);
            _deadlockAutoRetryCount =
                SaturatingIncrement(_deadlockAutoRetryCount);
        }

        if (plan.State == DispatchState.ExecutionFailed)
        {
            if (!plan.Execution.TryBeginAutomaticExecutionRetry(
                    _tickCount,
                    _tuning.FailedRetryCooldownTicks,
                    _tuning.MaxExecutionRetryAttempts))
            {
                return false;
            }

            // 自动目标仍保留时，冷却结束后从当前位置重新规划并重试。
            // 人工直连在失败收口时已清目标，因此不会自动重放人员动作。
            _executionRetryCount =
                SaturatingIncrement(_executionRetryCount);
            plan.SetDispatchState(
                plan.Execution.HasGoal
                    ? DispatchState.AwaitingReservation
                    : DispatchState.Idle);
        }

        // 人工直连中：走独立通道，**完全不进**逐格预约与死锁逻辑。
        // 这是自动调度与人工操作的唯一隔离点，删掉这一行就会让直连的车
        // 被调度器当成"有目标但没有路径"而重新规划。
        if (plan.State == DispatchState.ManualDirect)
        {
            return AdvanceManualDirect(robot, plan);
        }

        if (plan.Execution.TryGetManualForwardRun(
                out ManualForwardRunState holdRun) &&
            holdRun.IsHoldCommand)
        {
            return AdvanceManualForwardHold(robot, plan, holdRun);
        }

        // 死锁退让中的车走另一条路径，不与正常前进抢预约。
        if (plan.Execution.HasDeadlockRetreat)
        {
            return TryAdvanceRetreat(robot, plan);
        }

        // 手动前进是独立的手动通道：动作未完成时保持 Executing；
        // 一旦停稳，只占脚下格并交还空闲状态，不能让前视预约永久锁住走廊。
        if (plan.Execution.TryGetManualForwardRun(
                out ManualForwardRunState forwardRun))
        {
            if (CellOf(TrackedPoseOf(robot)) is null)
            {
                FailExecution(
                    robot,
                    plan,
                    PathExecutionController.InvalidPoseFailureCode,
                    $"机器人 {robot.RobotId} 的手动前进位姿无法映射到有效地图格。");
                return false;
            }

            if (!robot.IsIdle)
            {
                plan.SetDispatchState(DispatchState.Executing);
                return true;
            }

            // 停稳但窗口还在（用户仍按着，只是前方被占或被障碍挡住）：
            // 车已经完全静止，无法靠 ExtendCurrentMove 续上，只能重新起步。
            // 这里速度本来就是 0，重新下发不构成速度跳变。
            if (forwardRun.LookaheadMeters > 0.0)
            {
                ShrinkReservationToCurrentCell(robot, plan);

                if (PutManualForwardRun(
                    robot.RobotId,
                    _map.CellSizeMeters,
                    forwardRun.LookaheadMeters,
                    out _))
                {
                    return true;
                }

                // 前方仍被占：**保留窗口**等下一 tick 重试。
                // 清掉窗口等于偷偷把用户按着的手指松开——障碍让开后车就不会再走了。
                // EndCell 改到脚下格，续约从当前位置重新扫起。
                if (CellOf(TrackedPoseOf(robot)) is { } stillHere)
                {
                    plan.Execution.RebaseManualForwardRun(stillHere);
                }

                return true;
            }

            ShrinkReservationToCurrentCell(robot, plan);
            plan.Execution.ClearManualForwardRun();
            plan.SetDispatchState(DispatchState.Idle);
            return true;
        }

        if (TryHoldForPostRetreatBarrier(plan))
        {
            return false;
        }

        if (!plan.Execution.TryGetGoal(out GridPosition goal))
        {
            // 无自动目标不等于空闲：一次性手动 Move/Turn 可能尚未开始或仍在执行，
            // 手动长转角也始终属于执行状态。只有动作槽为空且执行器停稳时才回到 Idle。
            plan.SetDispatchState(
                !robot.IsIdle
                    ? DispatchState.Executing
                    : DispatchState.Idle);
            return true;
        }

        if (CellOf(TrackedPoseOf(robot)) is not { } currentCell)
        {
            FailExecution(
                robot,
                plan,
                PathExecutionController.InvalidPoseFailureCode,
                $"机器人 {robot.RobotId} 的位姿无法映射到有效地图格。");
            return false;
        }

        bool heldAtBottleneck =
            _trafficScheduler is
                ITrafficSchedulingRouteHoldPolicy holdPolicy
            && holdPolicy.ShouldHoldRouteAt(
                robot.RobotId,
                currentCell);
        if (_bottleneckStagedFinalGoals.TryGetValue(
                robot.RobotId,
                out GridPosition stagedFinalGoal)
            && currentCell == goal
            && !heldAtBottleneck)
        {
            _bottleneckStagedFinalGoals.Remove(robot.RobotId);
            _skipBottleneckStaging.Add(robot.RobotId);
            RequireCurrentCellReservation(
                robot.RobotId,
                currentCell,
                "瓶颈阶段目标完成");
            ApplyAutomaticGoalSideEffects(
                plan,
                robot,
                stagedFinalGoal,
                clearBlockedCellObservation: false);
            goal = stagedFinalGoal;
            plan.Execution.ClearTrafficSchedulingDefer();
        }

        if (!allowTrafficRequest
            && heldAtBottleneck)
        {
            plan.SetDispatchState(
                !robot.IsIdle
                    ? DispatchState.Executing
                    : DispatchState.AwaitingReservation);
            return false;
        }

        if (allowTrafficRequest &&
            !robot.IsIdle &&
            plan.Execution.State.SegmentMoving)
        {
            TryExtendRollingSegment(robot, plan);
        }

        // 已到达目标格且动作完成 → 完成。
        if (plan.Execution.TryPublishArrivalAtGoal(
                currentCell,
                robot.IsIdle,
                _tickCount))
        {
            plan.SetDispatchState(DispatchState.Arrived);
            return true;
        }

        bool preserveWaitingOnDefer =
            plan.State == DispatchState.Waiting;
        long pathRevisionBeforeReplan =
            plan.Execution.PathRevision;
        TryPreflightReplan(
            robot,
            plan,
            currentCell,
            goal);
        TryRestoreTrafficDetourWhenGoalAvailable(
            robot,
            plan,
            currentCell,
            goal);
        TryReplanOnEvent(
            robot,
            plan,
            currentCell,
            goal);
        if (plan.Execution.PathRevision !=
            pathRevisionBeforeReplan)
        {
            allowTrafficRequest = AdmitInstalledPathLease(
                robot,
                allowTrafficRequest);
        }

        // 尚未规划路径：规划一次。
        if (!plan.Execution.HasActivePath)
        {
            PreparedPathTakeResult preparedResult =
                plan.Execution.ConsumeStagedPath(
                    goal,
                    currentCell,
                    _traffic.Revision,
                    cell =>
                        _traffic.Table.GetOwner(cell) is not { } owner ||
                        string.Equals(
                            owner,
                            robot.RobotId,
                            StringComparison.Ordinal));
            PreparedPathPlan? prepared = preparedResult.Path;
            if (preparedResult.Status == PreparedPathTakeStatus.Accepted)
            {
                _preparedPathAcceptedCount =
                    SaturatingIncrement(_preparedPathAcceptedCount);
            }
            else if (preparedResult.Status == PreparedPathTakeStatus.Rejected)
            {
                _preparedPathRejectedCount =
                    SaturatingIncrement(_preparedPathRejectedCount);
            }
            if (prepared is null)
            {
                PathResult path = PlanPath(robot, currentCell, goal);
                _pathPlanningCount =
                    SaturatingIncrement(_pathPlanningCount);
                _frontierPathPlanningCount =
                    SaturatingIncrement(_frontierPathPlanningCount);
                if (!path.Success)
                {
                    plan.Execution.InstallPlannedPath(path);
                    plan.SetDispatchState(DispatchState.Idle);
                    return true;
                }

                IReadOnlyList<GridPosition> executableCells =
                    path.Cells;
                if (_trafficScheduler is
                        ITrafficSchedulingStagingPolicy stagingPolicy
                    && TryCreateBottleneckStagingPrefix(
                        stagingPolicy,
                        robot.RobotId,
                        currentCell,
                        goal,
                        path.Cells,
                        out GridPosition stagingGoal,
                        out IReadOnlyList<GridPosition> prefix))
                {
                    _bottleneckStagedFinalGoals[robot.RobotId] =
                        goal;
                    plan.Execution.ResetForAutomaticGoal(
                        stagingGoal);
                    plan.SetDispatchState(DispatchState.Idle);
                    executableCells = prefix;
                }

                if (!InstallFleetExecutablePath(
                        robot.RobotId,
                        plan,
                        executableCells,
                        FleetPathInstallSource.AutomaticPlanning))
                {
                    plan.SetDispatchState(
                        DispatchState.AwaitingReservation);
                    return false;
                }
                _frontierPathAcceptedCount =
                    SaturatingIncrement(_frontierPathAcceptedCount);
                allowTrafficRequest = AdmitInstalledPathLease(
                    robot,
                    allowTrafficRequest);
            }
            else
            {
                if (!InstallFleetExecutablePath(
                        robot.RobotId,
                        plan,
                        prepared.Cells,
                        FleetPathInstallSource.PreparedPath))
                {
                    plan.SetDispatchState(
                        DispatchState.AwaitingReservation);
                    return false;
                }
                allowTrafficRequest = AdmitInstalledPathLease(
                    robot,
                    allowTrafficRequest);
            }

            plan.SetDispatchState(DispatchState.AwaitingReservation);
        }

        if (!allowTrafficRequest &&
            robot.IsIdle &&
            TryInstallLeaseConflictReroute(
                robot,
                plan,
                currentCell,
                goal))
        {
            allowTrafficRequest = AdmitInstalledPathLease(
                robot,
                allowTrafficRequest: true);
        }

        ExecutionPathStepResult executionStep =
            AdvanceReservedPathWithWindow(
                robot,
                plan,
                TrackedPoseOf(robot),
                robot.IsIdle,
                robot.RobotId,
                _traffic,
                _tickCount,
                _intersections.ProtectedIntersectionCells,
                _tuning.BlockedSegmentFallbackCells,
                _tuning.BlockedSegmentFallbackMinDistanceCells,
                allowTrafficRequest);
        plan.Deadlock.ObservePathProgress(
            plan.Execution.State.PathIndex);
        switch (executionStep.Status)
        {
            case ExecutionPathStepStatus.Arrived:
                plan.SetDispatchState(DispatchState.Arrived);
                return true;

            case ExecutionPathStepStatus.PrefixReached:
                plan.SetDispatchState(
                    plan.Execution.HasGoal
                        ? DispatchState.AwaitingReservation
                        : DispatchState.Idle);
                return false;

            case ExecutionPathStepStatus.Waiting:
                _reservationRejectionCount =
                    SaturatingIncrement(_reservationRejectionCount);
                plan.SetDispatchState(DispatchState.Waiting);
                return false;

            case ExecutionPathStepStatus.Deferred:
                if (preserveWaitingOnDefer)
                {
                    plan.SetDispatchState(DispatchState.Waiting);
                }
                else
                {
                    plan.SetDispatchState(
                        plan.Execution.HasGoal
                            ? DispatchState.AwaitingReservation
                            : DispatchState.Idle);
                }
                return false;

            case ExecutionPathStepStatus.TimeWindowLeaseDeferred:
                plan.SetDispatchState(
                    plan.Execution.HasGoal
                        ? DispatchState.AwaitingReservation
                        : DispatchState.Idle);
                return false;

            case ExecutionPathStepStatus.PathInconsistent:
                FailExecution(
                    robot,
                    plan,
                    executionStep.FailureCode ??
                        PathExecutionController.PathStateFailureCode,
                    executionStep.Reason ?? "执行路径游标与实际位置不一致。");
                return false;

            case ExecutionPathStepStatus.TurnStateInconsistent:
                FailExecution(
                    robot,
                    plan,
                    executionStep.FailureCode ??
                        PathExecutionController.TurnStateFailureCode,
                    executionStep.Reason ?? "转向完成后的实际朝向与路径方向不一致。");
                return false;

            case ExecutionPathStepStatus.DeviceRejected:
                DeviceCommandResult deviceResult =
                    executionStep.DeviceResult ??
                    throw new InvalidOperationException(
                        "Device rejection result is missing.");
                FailExecution(
                    robot,
                    plan,
                    DeviceFailureCodes.From(deviceResult.Acceptance),
                    deviceResult.Reason);
                return false;

            case ExecutionPathStepStatus.Executing:
                plan.SetDispatchState(DispatchState.Executing);
                plan.Execution.MarkExecutionTickStarted();
                return true;

            default:
                throw new InvalidOperationException(
                    $"Unexpected execution step status {executionStep.Status}.");
        }
    }

    /// <summary>
    /// 生成一次任务路径。交通感知模式只在首次规划时读取当前交通快照，不参与后续逐段执行。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 其他车当前持有的整段资源作为硬障碍，避免一开始就选一条必然等待的路线；
    /// 其尚未走完的既定路线作为软代价，让后规划的车在等价或近似等价的路线中主动分流。
    /// </para>
    /// <para>
    /// **硬障碍必须有回退**：其他车的占用是临时的，若当前快照把地图切成不可达，
    /// 直接清空目标会把正常的交通等待误判成规划失败。此时退回“只保留软代价”的请求，
    /// 由交通层继续仲裁；规划结果仍不授予任何新预约。
    /// </para>
    /// <para>
    /// 这里不做运行中连续重规划。Q15 的真实重规划准入与串行化必须先有实验依据；
    /// 本方法只在 <see cref="PathExecutionState.ActivePath"/> 为空时调用。
    /// </para>
    /// </remarks>
    private bool ValidateFixedLaneExemptionRouteToken(
        string robotId,
        RobotPlan plan)
    {
        if (!_fixedLaneExemptionRouteTokens.TryGetValue(
                robotId,
                out long expectedToken))
        {
            return true;
        }
        if (_trafficScheduler is not FixedLaneTrafficScheduler fixedLane
            || fixedLane.ExemptionGate is null
            || !fixedLane.ExemptionGate.TryGetGrantRoute(
                robotId,
                out long activeToken,
                out IReadOnlyList<GridPosition>? grantedRoute))
        {
            _fixedLaneExemptionRouteTokens.Remove(robotId);
            return true;
        }
        if (activeToken != expectedToken
            || grantedRoute is not { Count: > 1 })
        {
            return false;
        }
        if (plan.Execution.TryGetActivePath(
                out IReadOnlyList<GridPosition> activeRoute,
                out _))
        {
            return activeRoute.SequenceEqual(grantedRoute);
        }
        return plan.Execution.PeekStagedPath() is { } staged
            && staged.FixedLaneExemptionGrantToken == expectedToken
            && staged.Cells.SequenceEqual(grantedRoute);
    }

    private (PathResult Result, bool SelectedGlobally)
        SelectTrafficReplanRoute(
            AgvRobot robot,
            GridPosition currentCell,
            GridPosition goal,
            PathResult baseline)
    {
        if (!baseline.Success
            || _trafficScheduler is not ITrafficRouteSelector selector)
        {
            return (baseline, false);
        }

        var demand = new Dictionary<GridPosition, int>();
        foreach (RobotPlan plan in _plans.Values)
        {
            AddRouteDemand(
                demand,
                plan.Execution.GetRemainingPathCopy());
        }

        const int demandPenalty =
            PathCostModel.StepWeight / 4;
        var penalties = new Dictionary<GridPosition, int>();
        foreach ((GridPosition cell, int count) in demand)
        {
            if (count > 1)
            {
                AddTrafficRoutePenalty(
                    penalties,
                    cell,
                    (long)(count - 1) * demandPenalty);
            }
        }

        foreach (AgvRobot other in _robots)
        {
            if (string.Equals(
                    other.RobotId,
                    robot.RobotId,
                    StringComparison.Ordinal))
            {
                continue;
            }

            foreach (GridPosition cell in ReadHeldCells(other.RobotId))
            {
                AddTrafficRoutePenalty(
                    penalties,
                    cell,
                    demandPenalty);
            }
        }

        PathPlanningRequest request = CreatePathPlanningRequest(
            robot,
            currentCell,
            goal);
        TrafficPlanningContext traffic =
            CollectTrafficPlanningContext(robot.RobotId);
        bool useHardBlockers =
            _tuning.UseHardTrafficBlockers &&
            traffic.BlockedCells.Count <=
                _tuning.MaxHardTrafficBlockerCells;
        foreach ((GridPosition cell, int penalty) in
                 traffic.CellPenalties)
        {
            AddTrafficRoutePenalty(
                penalties,
                cell,
                penalty);
        }

        PathPlanningRequest balancedRequest = request with
        {
            BlockedCells = useHardBlockers
                ? traffic.BlockedCells.ToFrozenSet()
                : null,
            CellPenalties = penalties.ToFrozenDictionary(),
        };
        PathResult balanced = PlanWithPathPort(balancedRequest);
        _trafficRouteCandidatePlanningCount = SaturatingIncrement(
            _trafficRouteCandidatePlanningCount);
        if (!balanced.Success
            && useHardBlockers
            && traffic.BlockedCells.Count > 0
            && balanced.FailureReason ==
                PathFailureReason.Unreachable)
        {
            balanced = PlanWithPathPort(
                balancedRequest with { BlockedCells = null });
            _trafficRouteCandidatePlanningCount = SaturatingIncrement(
                _trafficRouteCandidatePlanningCount);
        }

        if (!balanced.Success
            || balanced.Cells.SequenceEqual(baseline.Cells))
        {
            return (baseline, false);
        }

        var candidates = new List<TrafficRouteCandidate>
        {
            CreateTrafficRouteCandidate(
                "plain",
                "existing-traffic-aware-route",
                baseline),
            CreateTrafficRouteCandidate(
                "load-balanced",
                "traffic-replan-load-balancing",
                balanced),
        };
        bool hadPrevious = _trafficRouteCandidates.TryGetValue(
            robot.RobotId,
            out IReadOnlyList<TrafficRouteCandidate>? previous);
        _trafficRouteCandidates[robot.RobotId] =
            Array.AsReadOnly(candidates.ToArray());
        int selectedIndex;
        try
        {
            TrafficSchedulingRequest schedulingRequest =
                CaptureTrafficSchedulingRequest();
            selectedIndex = selector.SelectRoute(
                schedulingRequest,
                robot.RobotId);
        }
        finally
        {
            if (hadPrevious)
            {
                _trafficRouteCandidates[robot.RobotId] = previous!;
            }
            else
            {
                _trafficRouteCandidates.Remove(robot.RobotId);
            }
        }

        if (selectedIndex != 1)
        {
            return (baseline, false);
        }

        _trafficRouteAllocatedCount = SaturatingIncrement(
            _trafficRouteAllocatedCount);
        _trafficRouteLoadBalancedCount = SaturatingIncrement(
            _trafficRouteLoadBalancedCount);
        return (balanced, true);
    }

    private PathResult PlanPath(
        AgvRobot robot,
        GridPosition start,
        GridPosition goal,
        int? maxExtraPathCells = null,
        IReadOnlyDictionary<GridPosition, int>? automaticCellPenalties = null) =>
        PlanPathWithContext(
            robot,
            start,
            goal,
            maxExtraPathCells,
            automaticCellPenalties).Result;

    private (PathResult Result, PathPlanningRequest EffectiveRequest)
        PlanPathWithContext(
        AgvRobot robot,
        GridPosition start,
        GridPosition goal,
        int? maxExtraPathCells = null,
        IReadOnlyDictionary<GridPosition, int>? automaticCellPenalties = null)
    {
        if (maxExtraPathCells < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxExtraPathCells));
        }

        var request = new PathPlanningRequest(
            _map,
            start,
            goal,
            InitialHeadingRadians: TrackedPoseOf(robot).ThetaRadians,
            CellPenalties: MergeTrafficPenalties(
                CreateTrafficRouteGuidancePenalties(start, goal),
                automaticCellPenalties ??
                (_plans.TryGetValue(
                    robot.RobotId,
                    out RobotPlan? existingPlan)
                    ? existingPlan.AutomaticCellPenalties
                    : null)),
            Motion: new PathMotionParameters(
                robot.LinearMotion.MaxSpeedMps,
                robot.LinearMotion.AccelerationMps2,
                robot.Rotation.AngularSpeedDegPerSec),
            ForbiddenTransitions:
                (_trafficScheduler as
                    ITrafficSchedulingTransitionGuidance)?
                    .CreateForbiddenTransitions());
        PathResult? shortestBaseline = null;
        if (maxExtraPathCells is not null)
        {
            shortestBaseline = PlanWithPathPort(request);
            _totalPathPlanningMilliseconds = SaturatingAdd(
                _totalPathPlanningMilliseconds,
                shortestBaseline.ElapsedMs);
        }

        var reentryPenalties = new Dictionary<GridPosition, int>();
        if (_plans.TryGetValue(robot.RobotId, out RobotPlan? plan) &&
            plan.Deadlock.TryGetRetreatReentryCells(
                _tickCount,
                out IReadOnlyList<GridPosition> reentryCells))
        {
            foreach (GridPosition cell in reentryCells)
            {
                AddReentryPenalty(reentryPenalties, cell);
            }
        }

        PathPlanningRequest guardedRequest =
            reentryPenalties.Count == 0
                ? request
                : request with
                {
                    CellPenalties = MergeTrafficPenalties(
                        request.CellPenalties,
                        reentryPenalties),
                };

        if (!_tuning.TrafficAwarePlanning)
        {
            PathResult plain = PlanWithPathPort(guardedRequest);
            _totalPathPlanningMilliseconds = SaturatingAdd(
                _totalPathPlanningMilliseconds,
                plain.ElapsedMs);
            return (
                ApplyDetourLimit(
                    plain,
                    shortestBaseline,
                    maxExtraPathCells),
                guardedRequest);
        }

        TrafficPlanningContext context = CollectTrafficPlanningContext(robot.RobotId);
        bool useHardBlockers =
            _tuning.UseHardTrafficBlockers &&
            context.BlockedCells.Count <=
            _tuning.MaxHardTrafficBlockerCells;
        var combinedPenalties =
            new Dictionary<GridPosition, int>(
                request.CellPenalties
                ?? new Dictionary<GridPosition, int>());
        foreach ((GridPosition cell, int penalty) in
                 context.CellPenalties)
        {
            combinedPenalties[cell] =
                combinedPenalties.TryGetValue(
                    cell,
                    out int existing) &&
                existing > int.MaxValue - penalty
                    ? int.MaxValue
                    : existing + penalty;
        }
        foreach ((GridPosition cell, int penalty) in
                 reentryPenalties)
        {
            combinedPenalties[cell] =
                combinedPenalties.TryGetValue(
                    cell,
                    out int existing) &&
                existing > int.MaxValue - penalty
                    ? int.MaxValue
                    : existing + penalty;
        }

        var awareRequest = request with
        {
            BlockedCells = useHardBlockers
                ? context.BlockedCells.ToFrozenSet()
                : null,
            CellPenalties = combinedPenalties.ToFrozenDictionary(),
        };

        _trafficAwarePlanningCount =
            SaturatingIncrement(_trafficAwarePlanningCount);
        PathResult aware = PlanWithPathPort(awareRequest);
        _totalPathPlanningMilliseconds = SaturatingAdd(
            _totalPathPlanningMilliseconds,
            aware.ElapsedMs);

        PathResult selected = aware;
        PathPlanningRequest selectedRequest = awareRequest;
        if (useHardBlockers &&
            !aware.Success &&
            context.BlockedCells.Count > 0 &&
            aware.FailureReason ==
                PathFailureReason.Unreachable)
        {
            _trafficAwarePlanningFallbackCount =
                SaturatingIncrement(
                    _trafficAwarePlanningFallbackCount);
            selectedRequest = awareRequest with
            {
                BlockedCells = null,
            };
            selected = PlanWithPathPort(
                selectedRequest);
            _totalPathPlanningMilliseconds = SaturatingAdd(
                _totalPathPlanningMilliseconds,
                selected.ElapsedMs);
        }

        return (
            ApplyDetourLimit(
                selected,
                shortestBaseline,
                maxExtraPathCells),
            selectedRequest);
    }

    private static PathResult ApplyDetourLimit(
        PathResult candidate,
        PathResult? shortestBaseline,
        int? maxExtraPathCells)
    {
        if (maxExtraPathCells is not { } limit ||
            shortestBaseline is not { Success: true } baseline)
        {
            return candidate;
        }

        if (!candidate.Success)
        {
            return baseline;
        }

        int extraCells =
            candidate.Cells.Count - baseline.Cells.Count;
        return extraCells <= limit
            ? candidate
            : baseline;
    }

    private void AddReentryPenalty(
        Dictionary<GridPosition, int> penalties,
        GridPosition cell)
    {
        const int reentryPenaltySteps = 2;
        int penalty = checked(
            PathCostModel.StepWeight * reentryPenaltySteps);
        penalties[cell] =
            penalties.TryGetValue(cell, out int existing) &&
            existing > int.MaxValue - penalty
                ? int.MaxValue
                : existing + penalty;
    }

    /// <summary>
    /// 目标格已被释放时，允许交通避让路线有界地恢复为当前更短路线。
    /// </summary>
    /// <remarks>
    /// 只处理全局交通选路主动安装的 load-balanced 绕行。重新规划仍要求
    /// 同一动态上下文下目标代价严格下降；每个绕行最多检查一次目标格从被占用到
    /// 释放的变化，防止目标空闲后在多条等价路线之间持续振荡。
    /// </remarks>
    private void TryRestoreTrafficDetourWhenGoalAvailable(
        AgvRobot robot,
        RobotPlan plan,
        GridPosition currentCell,
        GridPosition goal)
    {
        if (!_tuning.EventDrivenReplanning ||
            _tuning.EventReplanTrigger !=
                EventReplanTrigger.TargetGoalCellCleared ||
            _tuning.MaxEventReplansPerGoal < 1 ||
            !_trafficDetourRobotIds.Contains(robot.RobotId) ||
            _trafficDetourRestoreCheckedRobotIds.Contains(robot.RobotId))
        {
            return;
        }

        string? goalOwner = _traffic.Table.GetOwner(goal);
        if (goalOwner is not null &&
            !string.Equals(
                goalOwner,
                robot.RobotId,
                StringComparison.Ordinal))
        {
            _trafficDetourGoalBlockedRobotIds.Add(robot.RobotId);
            return;
        }

        if (!_trafficDetourGoalBlockedRobotIds.Contains(robot.RobotId) ||
            !robot.IsIdle ||
            (plan.State is not (DispatchState.Waiting or
                 DispatchState.AwaitingReservation) &&
             !(plan.State == DispatchState.Executing &&
               !plan.Execution.State.SegmentMoving)) ||
            !plan.Execution.TryGetActivePath(
                out IReadOnlyList<GridPosition> activePath,
                out int pathIndex) ||
            pathIndex >= activePath.Count - 1)
        {
            return;
        }

        IReadOnlyList<GridPosition> currentRemaining =
            plan.Execution.GetRemainingPathCopy();
        if (currentRemaining.Count == 0 ||
            currentRemaining[0] != currentCell ||
            currentRemaining[^1] != goal)
        {
            return;
        }

        _trafficDetourRestoreCheckedRobotIds.Add(robot.RobotId);
        _eventReplanAttemptCount =
            SaturatingIncrement(_eventReplanAttemptCount);
        PathResult restored = PlanPath(
            robot,
            currentCell,
            goal);
        _pathPlanningCount = SaturatingIncrement(_pathPlanningCount);
        if (!restored.Success ||
            currentRemaining.SequenceEqual(restored.Cells) ||
            !HasLowerObjectiveCost(
                robot,
                currentCell,
                goal,
                currentRemaining,
                restored))
        {
            _eventReplanQualityRejectedCount = SaturatingIncrement(
                _eventReplanQualityRejectedCount);
            plan.Execution.MarkEventReplanEvaluation(_tickCount);
            return;
        }

        if (!InstallFleetExecutablePath(
                robot.RobotId,
                plan,
                restored.Cells,
                FleetPathInstallSource.EventReplan))
        {
            _eventReplanQualityRejectedCount = SaturatingIncrement(
                _eventReplanQualityRejectedCount);
            plan.Execution.MarkEventReplanEvaluation(_tickCount);
            return;
        }

        plan.Deadlock.ResetForNewPathContext(
            plan.Execution.State.PathIndex);
        _eventReplanInstalledCount = SaturatingIncrement(
            _eventReplanInstalledCount);
        plan.Execution.MarkEventReplan(_tickCount);
        plan.SetDispatchState(DispatchState.AwaitingReservation);
    }

    /// <summary>
    /// 按配置的准入事件重算一次剩余路径。
    /// </summary>
    private void TryReplanOnEvent(
        AgvRobot robot,
        RobotPlan plan,
        GridPosition currentCell,
        GridPosition goal)
    {
        if (!_tuning.EventDrivenReplanning ||
            plan.State != DispatchState.Waiting ||
            !plan.Execution.CanEventReplan(
                _tickCount,
                _tuning.EventReplanCooldownTicks,
                _tuning.MaxEventReplansPerGoal))
        {
            return;
        }

        if (!plan.Execution.TryGetBlockedCell(
                out BlockedCellObservation blockedCell) ||
            !plan.Execution.TryGetWaiting(
                out ExecutionWaitObservation waiting))
        {
            return;
        }

        string? currentOwner =
            _traffic.Table.GetOwner(blockedCell.Cell);
        AgvRobot? originalBlocker = waiting.BlockingRobotId is { } blockerId
            ? FindRobot(blockerId)
            : null;
        bool originalRelationStillExists =
            waiting.BlockingRobotId is { } blocker &&
            string.Equals(
                currentOwner,
                blocker,
                StringComparison.Ordinal) &&
            originalBlocker is not null &&
            CellOf(TrackedPoseOf(originalBlocker)) == blockedCell.Cell;
        if (!IsEventReplanTriggered(
                _tuning.EventReplanTrigger,
                originalRelationStillExists,
                blockedCell.Cell,
                goal,
                blockedCell.SinceTick,
                _tickCount,
                _tuning.EventReplanBlockedTicks))
        {
            return;
        }

        TryInstallBoundedReplan(
            robot,
            plan,
            currentCell,
            goal,
            waiting.BlockingRobotId,
            blockedCell.Cell);
    }

    /// <summary>
    /// 在下一段正式申请前检查前方短视窗内是否已有其它车辆持有格。
    /// 命中时提前尝试一次受控绕行，而不是先让车辆进入瓶颈后再等待。
    /// </summary>
    private void TryPreflightReplan(
        AgvRobot robot,
        RobotPlan plan,
        GridPosition currentCell,
        GridPosition goal)
    {
        if (!_tuning.EventDrivenReplanning ||
            !_tuning.AllowBoundedEventReplanDetour ||
            plan.State != DispatchState.AwaitingReservation ||
            !robot.IsIdle ||
            !plan.Execution.CanEventReplan(
                _tickCount,
                _tuning.EventReplanCooldownTicks,
                _tuning.MaxEventReplansPerGoal))
        {
            return;
        }

        string? blockerId = FindNearTermHeldCellBlocker(
            robot.RobotId,
            plan,
            currentCell,
            out GridPosition blockedCell);
        if (blockerId is null)
        {
            return;
        }

        if (TryArrangeCooperativeSidestep(
                robot,
                blockerId,
                currentCell))
        {
            return;
        }

        TryInstallBoundedReplan(
            robot,
            plan,
            currentCell,
            goal,
            blockerId,
            blockedCell);
    }

    private string? FindNearTermHeldCellBlocker(
        string selfId,
        RobotPlan plan,
        GridPosition currentCell,
        out GridPosition blockedCell)
    {
        blockedCell = default;
        const int preflightHorizonCells = 5;
        if (!plan.Execution.TryGetActivePath(
                out IReadOnlyList<GridPosition> route,
                out int pathIndex))
        {
            return null;
        }

        int from = Math.Max(pathIndex + 1, 0);
        int to = Math.Min(
            route.Count,
            from + preflightHorizonCells);
        var ahead = route
            .Skip(from)
            .Take(Math.Max(0, to - from))
            .Where(cell => cell != currentCell)
            .ToArray();
        if (ahead.Length == 0)
        {
            return null;
        }

        foreach (AgvRobot other in _robots)
        {
            if (string.Equals(
                    other.RobotId,
                    selfId,
                    StringComparison.Ordinal))
            {
                continue;
            }

            foreach (GridPosition cell in ahead)
            {
                if (ReadHeldCells(other.RobotId).Contains(cell))
                {
                    blockedCell = cell;
                    return other.RobotId;
                }
            }
        }

        return null;
    }

    private bool TryArrangeCooperativeSidestep(
        AgvRobot requester,
        string blockerId,
        GridPosition requesterCell)
    {
        if (!_robotTaskPresence(blockerId) ||
            _robotTaskPriority(blockerId) >
                _robotTaskPriority(requester.RobotId) ||
            !_plans.TryGetValue(blockerId, out RobotPlan? blockerPlan) ||
            blockerPlan.Execution.HasDeadlockRetreat ||
            blockerPlan.Execution.HasManualForwardRun ||
            blockerPlan.Execution.TryGetManualDirectTarget(out _) ||
            blockerPlan.State is
                DispatchState.DeadlockRecoveryFailed or
                DispatchState.ExecutionFailed or
                DispatchState.Arrived ||
            !blockerPlan.Execution.HasActivePath)
        {
            return false;
        }

        AgvRobot? blocker = FindRobot(blockerId);
        if (blocker is not { IsIdle: true } ||
            CellOf(TrackedPoseOf(blocker)) is not { } blockerCell)
        {
            return false;
        }

        IReadOnlyList<GridPosition> requesterRemaining =
            _plans[requester.RobotId]
                .Execution.GetRemainingPathCopy();
        var requesterPath = new HashSet<GridPosition>(
            requesterRemaining);
        var routePressure = new Dictionary<GridPosition, int>();
        foreach (RobotPlan candidatePlan in _plans.Values)
        {
            foreach (GridPosition cell in
                     candidatePlan.Execution.GetRemainingPathCopy())
            {
                routePressure[cell] =
                    routePressure.GetValueOrDefault(cell) + 1;
            }
        }

        Span<GridPosition> neighbors =
            stackalloc GridPosition[GridNeighbors.MaxNeighborCount];
        int neighborCount = GridNeighbors.WriteWalkableNeighbors(
            _map,
            blockerCell,
            neighbors);
        GridPosition? selected = null;
        int selectedPressure = int.MaxValue;
        for (int index = 0; index < neighborCount; index++)
        {
            GridPosition candidate = neighbors[index];
            if (candidate == requesterCell ||
                requesterPath.Contains(candidate) ||
                !IsRetreatCellFree(candidate, blockerId))
            {
                continue;
            }

            int pressure = routePressure.GetValueOrDefault(candidate);
            if (selected is null ||
                pressure < selectedPressure ||
                pressure == selectedPressure &&
                (candidate.Row < selected.Value.Row ||
                 candidate.Row == selected.Value.Row &&
                 candidate.Column < selected.Value.Column))
            {
                selected = candidate;
                selectedPressure = pressure;
            }
        }

        if (selected is not { } target ||
            !blockerPlan.Execution.TryBeginDeadlockRetreat(
                new DeadlockRetreatState(
                    target,
                    target,
                    RequiresReplan: true,
                    $"cooperative-sidestep;requester=" +
                    requester.RobotId)))
        {
            return false;
        }

        blockerPlan.Deadlock.BeginPostRetreatBarrier(
            requesterCell,
            requester.RobotId,
            _tickCount,
            _tuning.PostRetreatBarrierTicks);
        blockerPlan.SetDispatchState(DispatchState.Recovering);
        return true;
    }

    private void TryInstallBoundedReplan(
        AgvRobot robot,
        RobotPlan plan,
        GridPosition currentCell,
        GridPosition goal,
        string? blockerId,
        GridPosition blockedCell)
    {
        IReadOnlyList<GridPosition> currentRemaining =
            plan.Execution.GetRemainingPathCopy();
        if (currentRemaining.Count == 0 ||
            currentRemaining[^1] != goal)
        {
            // 联合规划只安装有界前缀；前缀末端不是任务目标，不能与完整目标路径
            // 做“谁的终点代价更低”比较。前缀执行完后会重新生成候选并重新验证。
            plan.Execution.MarkEventReplan(_tickCount);
            return;
        }

        _eventReplanAttemptCount =
            SaturatingIncrement(_eventReplanAttemptCount);
        int? maxExtraPathCells =
            _tuning.AllowBoundedEventReplanDetour
                ? BoundedDetourExtraCells(
                    plan.Execution.State.EventReplanCount)
                : null;
        PathResult baseline = PlanPath(
            robot,
            currentCell,
            goal,
            maxExtraPathCells);
        (PathResult replanned, bool routeSelectedGlobally) =
            SelectTrafficReplanRoute(
                robot,
                currentCell,
                goal,
                baseline);
        _pathPlanningCount = SaturatingIncrement(_pathPlanningCount);
        if (!replanned.Success)
        {
            plan.Execution.MarkEventReplan(_tickCount);
            return;
        }

        if (!ShouldReplaceEventReplanPath(
                _tuning.EventReplanReplacementPolicy,
                currentRemaining,
                replanned.Cells))
        {
            _eventReplanSkippedUnchangedCount = SaturatingIncrement(
                _eventReplanSkippedUnchangedCount);
            plan.Execution.MarkEventReplan(_tickCount);
            return;
        }

        if (ShouldWaitForBlocker(
                robot,
                currentCell,
                goal,
                currentRemaining,
                replanned.Cells,
                blockerId,
                blockedCell))
        {
            plan.Execution.MarkEventReplanEvaluation(_tickCount);
            return;
        }

        if (!routeSelectedGlobally
            && !IsEventReplanQualityAccepted(
                robot,
                currentCell,
                goal,
                currentRemaining,
                replanned))
        {
            _eventReplanQualityRejectedCount = SaturatingIncrement(
                _eventReplanQualityRejectedCount);
            plan.Execution.MarkEventReplan(_tickCount);
            return;
        }

        if (!InstallFleetExecutablePath(
                robot.RobotId,
                plan,
                replanned.Cells,
                FleetPathInstallSource.EventReplan,
                isTrafficDetour: routeSelectedGlobally))
        {
            _eventReplanQualityRejectedCount = SaturatingIncrement(
                _eventReplanQualityRejectedCount);
            plan.Execution.MarkEventReplan(_tickCount);
            return;
        }
        plan.Deadlock.ResetForNewPathContext(
            plan.Execution.State.PathIndex);
        _eventReplanInstalledCount = SaturatingIncrement(
            _eventReplanInstalledCount);
        plan.Execution.MarkEventReplan(_tickCount);
        plan.SetDispatchState(DispatchState.AwaitingReservation);
    }

    /// <summary>
    /// 当自动车辆只因租约冲突停稳时，尝试一次绕开其他车辆活动租约的有界改路。
    /// </summary>
    /// <remarks>
    /// 本方法只生成和安装候选，不授予 TRAF 权限。候选必须实际避开当前冲突格、
    /// 不增加超过既有有界绕行预算，并减少短视窗内的租约冲突数量；安装成功后仍由
    /// 租约调度器和硬门禁重新准入。
    /// </remarks>
    private bool TryInstallLeaseConflictReroute(
        AgvRobot robot,
        RobotPlan plan,
        GridPosition currentCell,
        GridPosition goal)
    {
        if (_leaseRoutingSignal is not
                {
                    ConflictAwareReroutingEnabled: true,
                } signal ||
            plan.State is not (
                DispatchState.AwaitingReservation or
                DispatchState.Waiting) ||
            !signal.TryGetActiveConflict(
                robot.RobotId,
                out TimeWindowLeaseConflictObservation conflict) ||
            !plan.Execution.CanEventReplan(
                _tickCount,
                _tuning.EventReplanCooldownTicks,
                signal.MaxConflictReroutesPerGoal))
        {
            return false;
        }

        IReadOnlyList<GridPosition> currentRemaining =
            plan.Execution.GetRemainingPathCopy();
        if (currentRemaining.Count == 0 ||
            currentRemaining[0] != currentCell ||
            currentRemaining[^1] != goal)
        {
            return false;
        }

        HashSet<GridPosition> leasedCells =
            signal.CaptureActiveLeases(robot.RobotId, _tickCount)
                .Select(lease => lease.Cell)
                .ToHashSet();
        if (!leasedCells.Contains(conflict.Cell))
        {
            plan.Execution.MarkEventReplanEvaluation(_tickCount);
            return false;
        }

        int horizon = Math.Max(1, signal.RoutingHorizonCells);
        int leasePenalty = (int)Math.Min(
            int.MaxValue / 4L,
            (long)PathCostModel.StepWeight *
                (horizon + 1));
        var penalties = leasedCells.ToDictionary(
            cell => cell,
            _ => leasePenalty);

        _eventReplanAttemptCount =
            SaturatingIncrement(_eventReplanAttemptCount);
        PathResult candidate = PlanPath(
            robot,
            currentCell,
            goal,
            maxExtraPathCells: null,
            penalties);
        _pathPlanningCount = SaturatingIncrement(_pathPlanningCount);
        if (!candidate.Success ||
            candidate.Cells.SequenceEqual(currentRemaining) ||
            candidate.Cells.Count == 0 ||
            candidate.Cells[0] != currentCell ||
            candidate.Cells[^1] != goal ||
            candidate.Cells.Count > currentRemaining.Count ||
            candidate.Cells.Contains(conflict.Cell))
        {
            _eventReplanQualityRejectedCount =
                SaturatingIncrement(
                    _eventReplanQualityRejectedCount);
            plan.Execution.MarkEventReplan(_tickCount);
            return false;
        }

        int currentConflicts = CountLeaseConflicts(
            currentRemaining,
            leasedCells,
            horizon);
        int candidateConflicts = CountLeaseConflicts(
            candidate.Cells,
            leasedCells,
            horizon);
        if (candidateConflicts >= currentConflicts)
        {
            _eventReplanQualityRejectedCount =
                SaturatingIncrement(
                    _eventReplanQualityRejectedCount);
            plan.Execution.MarkEventReplan(_tickCount);
            return false;
        }

        if (!InstallFleetExecutablePath(
                robot.RobotId,
                plan,
                candidate.Cells,
                FleetPathInstallSource.EventReplan,
                isTrafficDetour: true))
        {
            _eventReplanQualityRejectedCount =
                SaturatingIncrement(
                    _eventReplanQualityRejectedCount);
            plan.Execution.MarkEventReplan(_tickCount);
            return false;
        }

        plan.Deadlock.ResetForNewPathContext(
            plan.Execution.State.PathIndex);
        _eventReplanInstalledCount =
            SaturatingIncrement(_eventReplanInstalledCount);
        plan.Execution.MarkEventReplan(_tickCount);
        plan.SetDispatchState(DispatchState.AwaitingReservation);
        return true;
    }

    private static int CountLeaseConflicts(
        IReadOnlyList<GridPosition> path,
        IReadOnlySet<GridPosition> leasedCells,
        int horizonCells) =>
        path.Skip(1)
            .Take(horizonCells)
            .Distinct()
            .Count(leasedCells.Contains);

    private bool ShouldWaitForBlocker(
        AgvRobot robot,
        GridPosition currentCell,
        GridPosition goal,
        IReadOnlyList<GridPosition> currentRemaining,
        IReadOnlyList<GridPosition> candidate,
        string? blockerId,
        GridPosition blockedCell)
    {
        if (!_tuning.WaitForShortBlockerBeforeDetour ||
            string.IsNullOrWhiteSpace(blockerId) ||
            !TryEstimateBlockerReleaseSeconds(
                blockerId,
                blockedCell,
                out double releaseSeconds))
        {
            return false;
        }

        var motion = new PathMotionParameters(
            robot.LinearMotion.MaxSpeedMps,
            robot.LinearMotion.AccelerationMps2,
            robot.Rotation.AngularSpeedDegPerSec);
        double? currentSeconds = PathExecutionEstimator.Estimate(
            _map,
            currentRemaining,
            TrackedPoseOf(robot).ThetaRadians,
            motion);
        double? candidateSeconds = PathExecutionEstimator.Estimate(
            _map,
            candidate,
            TrackedPoseOf(robot).ThetaRadians,
            motion);
        if (currentSeconds is null || candidateSeconds is null)
        {
            return false;
        }

        double detourExtraSeconds = Math.Max(
            0.0,
            candidateSeconds.Value - currentSeconds.Value);
        return ShouldPreferWaitForBlocker(
            detourExtraSeconds,
            releaseSeconds,
            _tuning.WaitBeforeDetourMarginTicks * StepSeconds);
    }

    internal static bool ShouldPreferWaitForBlocker(
        double detourExtraSeconds,
        double releaseSeconds,
        double safetySeconds)
    {
        if (!double.IsFinite(detourExtraSeconds)
            || !double.IsFinite(releaseSeconds)
            || !double.IsFinite(safetySeconds)
            || detourExtraSeconds < 0.0
            || releaseSeconds < 0.0
            || safetySeconds < 0.0)
        {
            return false;
        }

        return detourExtraSeconds >= releaseSeconds + safetySeconds;
    }

    private bool TryEstimateBlockerReleaseSeconds(
        string blockerId,
        GridPosition blockedCell,
        out double releaseSeconds)
    {
        releaseSeconds = double.PositiveInfinity;
        if (!_plans.TryGetValue(blockerId, out RobotPlan? blockerPlan) ||
            FindRobot(blockerId) is not { } blocker ||
            !blockerPlan.Execution.TryGetActivePath(
                out IReadOnlyList<GridPosition> route,
                out int pathIndex))
        {
            return false;
        }

        int blockedIndex = -1;
        for (int index = pathIndex; index < route.Count; index++)
        {
            if (route[index] == blockedCell)
            {
                blockedIndex = index;
                break;
            }
        }

        if (blockedIndex < 0 || blockedIndex + 1 >= route.Count)
        {
            return false;
        }

        var motion = new PathMotionParameters(
            blocker.LinearMotion.MaxSpeedMps,
            blocker.LinearMotion.AccelerationMps2,
            blocker.Rotation.AngularSpeedDegPerSec);
        if (!ArrivalPredictionTimeModel.TryPredict(
                _map,
                route,
                pathIndex,
                TrackedPoseOf(blocker).ThetaRadians,
                motion,
                _tickCount,
                StepSeconds,
                out IReadOnlyList<ArrivalPredictionCellTiming> timings))
        {
            return false;
        }

        ArrivalPredictionCellTiming release =
            timings.FirstOrDefault(timing =>
                timing.PathIndex == blockedIndex + 1);
        if (release.PredictedEnterTick < _tickCount)
        {
            return false;
        }

        long observedDelayBiasTicks =
            _realtimeEtaOptions.UseObservedDelayInWaitDecision
                ? _observedEtaDelayTracker.GetDelayBiasTicks(
                    blockerId)
                : 0;
        releaseSeconds =
            (release.PredictedEnterTick - _tickCount) * StepSeconds;
        if (observedDelayBiasTicks > 0)
        {
            releaseSeconds +=
                observedDelayBiasTicks * StepSeconds;
            _observedDelayInformedWaitDecisionCount =
                SaturatingIncrement(
                    _observedDelayInformedWaitDecisionCount);
            _observedDelayInformedWaitTicks =
                observedDelayBiasTicks >
                long.MaxValue - _observedDelayInformedWaitTicks
                    ? long.MaxValue
                    : _observedDelayInformedWaitTicks +
                        observedDelayBiasTicks;
        }
        return double.IsFinite(releaseSeconds) && releaseSeconds >= 0.0;
    }

    internal static bool IsEventReplanTriggered(
        EventReplanTrigger trigger,
        bool originalRelationStillExists,
        GridPosition blockedCell,
        GridPosition goal,
        long blockedSinceTick,
        long tick,
        int persistentBlockTicks) =>
        trigger switch
        {
            EventReplanTrigger.AnyWaitCleared =>
                !originalRelationStillExists,
            EventReplanTrigger.TargetGoalCellCleared =>
                !originalRelationStillExists &&
                blockedCell == goal,
            EventReplanTrigger.PersistentBlock =>
                IsPersistentBlock(
                    originalRelationStillExists,
                    blockedSinceTick,
                    tick,
                    persistentBlockTicks),
            EventReplanTrigger.WaitClearedOrPersistentBlock =>
                !originalRelationStillExists ||
                IsPersistentBlock(
                    originalRelationStillExists,
                    blockedSinceTick,
                    tick,
                    persistentBlockTicks),
            EventReplanTrigger.Blocked =>
                originalRelationStillExists,
            _ => throw new ArgumentOutOfRangeException(
                nameof(trigger),
                trigger,
                "事件重规划触发规则未定义。"),
        };

    private static bool IsPersistentBlock(
        bool originalRelationStillExists,
        long blockedSinceTick,
        long tick,
        int persistentBlockTicks) =>
        originalRelationStillExists &&
        blockedSinceTick >= 0 &&
        tick >= blockedSinceTick &&
        tick - blockedSinceTick >= persistentBlockTicks;

    internal static bool ShouldReplaceEventReplanPath(
        EventReplanReplacementPolicy policy,
        IReadOnlyList<GridPosition> currentRemainingPath,
        IReadOnlyList<GridPosition> replannedPath) =>
        policy switch
        {
            EventReplanReplacementPolicy.AlwaysReplace => true,
            EventReplanReplacementPolicy.SkipUnchanged =>
                !currentRemainingPath.SequenceEqual(replannedPath),
            _ => throw new ArgumentOutOfRangeException(
                nameof(policy),
                policy,
                "事件重规划路径替换规则未定义。"),
        };

    internal static bool IsEventReplanQualityAccepted(
        EventReplanQualityPolicy policy,
        int currentObjectiveCost,
        int replannedObjectiveCost)
    {
        if (currentObjectiveCost < 0 || replannedObjectiveCost < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(currentObjectiveCost),
                "事件重规划路径目标代价不能为负。");
        }

        return policy switch
        {
            EventReplanQualityPolicy.AcceptAny => true,
            EventReplanQualityPolicy.RequireLowerObjectiveCost =>
                replannedObjectiveCost < currentObjectiveCost,
            _ => throw new ArgumentOutOfRangeException(
                nameof(policy),
                policy,
                "事件重规划路径质量规则未定义。"),
        };
    }

    internal static bool IsPeerPathPressureLower(
        int currentOverlapCells,
        int currentPressure,
        int replannedOverlapCells,
        int replannedPressure)
    {
        if (currentOverlapCells < 0 ||
            currentPressure < 0 ||
            replannedOverlapCells < 0 ||
            replannedPressure < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(currentOverlapCells),
                "同伴路径重合指标不能为负。");
        }

        return replannedPressure < currentPressure ||
            replannedPressure == currentPressure &&
            replannedOverlapCells < currentOverlapCells;
    }

    private bool IsEventReplanQualityAccepted(
        AgvRobot robot,
        GridPosition currentCell,
        GridPosition goal,
        IReadOnlyList<GridPosition> currentRemaining,
        PathResult replanned)
    {
        if (_tuning.AllowBoundedEventReplanDetour)
        {
            int maxExtraCells = BoundedDetourExtraCells(
                _plans[robot.RobotId]
                    .Execution.State.EventReplanCount);
            if (replanned.Cells.Count -
                    currentRemaining.Count <=
                maxExtraCells)
            {
                return true;
            }
        }

        switch (_tuning.EventReplanQualityPolicy)
        {
            case EventReplanQualityPolicy.AcceptAny:
                return true;

            case EventReplanQualityPolicy.RequireLowerObjectiveCost:
                return HasLowerObjectiveCost(
                    robot,
                    currentCell,
                    goal,
                    currentRemaining,
                    replanned);

            case EventReplanQualityPolicy.RequireLowerPeerPathPressure:
                return HasLowerPeerPathPressure(
                    robot.RobotId,
                    currentRemaining,
                    replanned.Cells);

            case EventReplanQualityPolicy
                .RequireLowerObjectiveCostOrPeerPathPressure:
                return HasLowerObjectiveCost(
                        robot,
                        currentCell,
                        goal,
                        currentRemaining,
                        replanned) ||
                    HasLowerPeerPathPressure(
                        robot.RobotId,
                        currentRemaining,
                        replanned.Cells);

            default:
                throw new ArgumentOutOfRangeException(
                    nameof(_tuning.EventReplanQualityPolicy),
                    _tuning.EventReplanQualityPolicy,
                    "事件重规划路径质量规则未定义。");
        }
    }

    internal static int BoundedDetourExtraCells(
        int completedAttempts) =>
        completedAttempts switch
        {
            <= 0 => 2,
            1 => 4,
            _ => 6,
        };

    private bool HasLowerObjectiveCost(
        AgvRobot robot,
        GridPosition currentCell,
        GridPosition goal,
        IReadOnlyList<GridPosition> currentRemaining,
        PathResult replanned)
    {
        IReadOnlyDictionary<GridPosition, int>? penalties = null;
        if (_tuning.TrafficAwarePlanning)
        {
            penalties = CollectTrafficPlanningContext(robot.RobotId)
                .CellPenalties
                .ToFrozenDictionary();
        }

        var request = new PathPlanningRequest(
            _map,
            currentCell,
            goal,
            InitialHeadingRadians: TrackedPoseOf(robot).ThetaRadians,
            CellPenalties: MergeTrafficPenalties(
                CreateTrafficRouteGuidancePenalties(
                    currentCell,
                    goal),
                penalties),
            Motion: new PathMotionParameters(
                robot.LinearMotion.MaxSpeedMps,
                robot.LinearMotion.AccelerationMps2,
                robot.Rotation.AngularSpeedDegPerSec),
            ForbiddenTransitions:
                (_trafficScheduler as
                    ITrafficSchedulingTransitionGuidance)?
                    .CreateForbiddenTransitions());
        int currentCost = PathCostModel.EvaluatePathCost(
            request,
            currentRemaining);
        int replannedCost = PathCostModel.EvaluatePathCost(
            request,
            replanned.Cells);
        return IsEventReplanQualityAccepted(
            EventReplanQualityPolicy.RequireLowerObjectiveCost,
            currentCost,
            replannedCost);
    }

    private bool HasLowerPeerPathPressure(
        string selfId,
        IReadOnlyList<GridPosition> currentRemaining,
        IReadOnlyList<GridPosition> replannedPath)
    {
        (int currentOverlap, int currentPressure) =
            MeasurePeerPathPressure(selfId, currentRemaining);
        (int replannedOverlap, int replannedPressure) =
            MeasurePeerPathPressure(selfId, replannedPath);
        return IsPeerPathPressureLower(
            currentOverlap,
            currentPressure,
            replannedOverlap,
            replannedPressure);
    }

    private (int OverlapCells, int Pressure) MeasurePeerPathPressure(
        string selfId,
        IReadOnlyList<GridPosition> path)
    {
        var pathCells = path.Skip(1).ToHashSet();
        int overlap = 0;
        int pressure = 0;
        foreach (AgvRobot other in _robots)
        {
            if (string.Equals(
                    other.RobotId,
                    selfId,
                    StringComparison.Ordinal) ||
                !_plans.TryGetValue(other.RobotId, out RobotPlan? otherPlan))
            {
                continue;
            }

            IReadOnlyList<GridPosition> otherRemaining =
                otherPlan.Execution.GetRemainingPathCopy();
            for (int index = 0; index < otherRemaining.Count; index++)
            {
                if (!pathCells.Contains(otherRemaining[index]))
                {
                    continue;
                }

                overlap++;
                pressure += otherRemaining.Count - index;
            }
        }

        return (overlap, pressure);
    }

    private PathResult PlanWithPathPort(PathPlanningRequest request)
    {
        int invalidated = _routePlanningCache.InvalidateIfVersionChanged(
            _traffic.Revision,
            _planOwnership.PlanRevision);
        if (invalidated > 0)
        {
            _pathCacheInvalidatedEntryCount = SaturatingAdd(
                _pathCacheInvalidatedEntryCount,
                invalidated);
        }

        bool cacheEnabled =
            _tuning.EnableRoutePlanningCache &&
            _tuning.RoutePlanningCacheCapacity > 0;
        RoutePlanningCacheKey cacheKey = RoutePlanningCacheKey.Create(
            _pathPlannerAlgorithmId,
            _mapFingerprint,
            _pathSmoothingMode,
            _traffic.Revision,
            _planOwnership.PlanRevision,
            request);
        if (cacheEnabled &&
            _routePlanningCache.TryGet(cacheKey, out PathResult cached))
        {
            _pathCacheHitCount = SaturatingIncrement(_pathCacheHitCount);
            return cached;
        }

        if (cacheEnabled)
        {
            _pathCacheMissCount =
                SaturatingIncrement(_pathCacheMissCount);
        }
        _pathPlannerInvocationCount =
            SaturatingIncrement(_pathPlannerInvocationCount);
        PathResult result = _pathPlanner.Plan(request)
            ?? throw new InvalidOperationException(
                $"路径规划端口 {_pathPlannerAlgorithmId} 返回了 null 结果。");
        if (result.Success)
        {
            ValidatePathPlannerSuccess(request, result);
            if (_pathSmoothingMode == PathSmoothingMode.Off)
            {
                return result;
            }

            IReadOnlyList<GridPosition> smoothed =
                _pathSmoothingMode == PathSmoothingMode.TrafficSafe
                    ? PathSmoother.SimplifyWithTrafficSafety(
                        request,
                        result.Cells)
                    : PathSmoother.SimplifyWithoutObjectiveRegression(
                        request,
                        result.Cells);
            if (!smoothed.SequenceEqual(result.Cells))
            {
                (int turnCount, int edgeCellCount) =
                    GridNeighbors.AnalyzePath(
                        request.Map,
                        smoothed,
                        GridNeighbors.ResolveInitialDirection(
                            request.InitialHeadingRadians));
                result = PathResult.Succeeded(
                    smoothed,
                    result.ExpandedNodes,
                    result.ElapsedMs,
                    objectiveCost:
                        PathCostModel.EvaluatePathCost(
                            request,
                            smoothed),
                    turnCount: turnCount,
                    edgeCellCount: edgeCellCount,
                    estimatedTravelSeconds:
                        PathExecutionEstimator.Estimate(
                            request.Map,
                            smoothed,
                            request.InitialHeadingRadians,
                            request.Motion));
            }
        }

        if (cacheEnabled)
        {
            _routePlanningCache.Set(cacheKey, result);
        }
        return result;
    }

    private void InvalidateRoutePlanningCache()
    {
        int removed = _routePlanningCache.Clear();
        if (removed > 0)
        {
            _pathCacheInvalidatedEntryCount = SaturatingAdd(
                _pathCacheInvalidatedEntryCount,
                removed);
        }
    }

    private static void ValidatePathPlannerSuccess(
        PathPlanningRequest request,
        PathResult result)
    {
        IReadOnlyList<GridPosition> cells = result.Cells;
        if (cells.Count == 0 ||
            cells[0] != request.Start ||
            cells[^1] != request.Goal)
        {
            throw new InvalidOperationException(
                "路径规划端口返回的成功路径必须从请求起点开始，并在请求终点结束。");
        }

        for (int index = 0; index < cells.Count; index++)
        {
            GridPosition cell = cells[index];
            bool blockedInteriorCell =
                index > 0
                && index < cells.Count - 1
                && request.BlockedCells?.Contains(cell) == true;
            if (!request.Map.IsWithinBounds(cell) ||
                !request.Map.IsWalkable(cell) ||
                blockedInteriorCell)
            {
                throw new InvalidOperationException(
                    $"路径规划端口返回了不可执行格 ({cell.Row}, {cell.Column})。");
            }

            if (index == 0)
            {
                continue;
            }

            GridPosition previous = cells[index - 1];
            long distance =
                Math.Abs((long)previous.Row - cell.Row) +
                Math.Abs((long)previous.Column - cell.Column);
            if (distance != 1)
            {
                throw new InvalidOperationException(
                    "路径规划端口返回的成功路径必须由四邻接连续格组成。");
            }
        }
    }

    /// <summary>
    /// 收集一次首次规划所需的动态交通上下文。
    /// </summary>
    /// <remarks>
    /// 集合只在当前仿真线程内使用，并随本次调用结束丢弃。交通控制器仍是资源真值：
    /// 规划时读到的占用只影响候选路线，不能替代执行前的 <c>TryReserve</c>。
    /// </remarks>
    private TrafficPlanningContext CollectTrafficPlanningContext(string selfId)
    {
        int softPenaltyHorizonCells =
            _tuning.PlannedRoutePenaltyHorizonCells;
        var blockedCells = new HashSet<GridPosition>();
        var cellPenalties = new Dictionary<GridPosition, int>();
        if (_batchPlanningSegmentOwners is { Count: > 0 })
        {
            foreach ((GridPosition cell, string ownerId) in
                     _batchPlanningSegmentOwners)
            {
                if (!string.Equals(
                        ownerId,
                        selfId,
                        StringComparison.Ordinal))
                {
                    blockedCells.Add(cell);
                }
            }
        }

        foreach (AgvRobot other in _robots)
        {
            if (string.Equals(other.RobotId, selfId, StringComparison.Ordinal))
            {
                continue;
            }

            // 当前持有格是已承诺给他人的资源。即使机器人尚未驶入整段，
            // 后续申请也会被拒绝，因此首次规划阶段将其视为硬障碍更接近真实代价。
            foreach (GridPosition cell in ReadHeldCells(other.RobotId))
            {
                blockedCells.Add(cell);
                AddPlanningPenalty(cellPenalties, cell);
            }

            IReadOnlyList<GridPosition>? otherRoute = null;
            int from = 0;
            if (_plans.TryGetValue(other.RobotId, out RobotPlan? otherPlan) &&
                otherPlan.Execution.TryGetActivePath(
                    out IReadOnlyList<GridPosition> activeRoute,
                    out int activePathIndex))
            {
                otherRoute = activeRoute;
                from = Math.Clamp(activePathIndex, 0, otherRoute.Count - 1);
            }

            if (otherRoute is null)
            {
                if (_batchPlanningShadow is null ||
                    !_batchPlanningShadow.TryGetValue(
                        other.RobotId,
                        out IReadOnlyList<GridPosition>? shadowRoute) ||
                    shadowRoute.Count == 0)
                {
                    continue;
                }

                otherRoute = shadowRoute;
            }

            int penaltyEnd = Math.Min(
                otherRoute.Count,
                from + softPenaltyHorizonCells);
            for (int i = from; i < penaltyEnd; i++)
            {
                AddPlanningPenalty(cellPenalties, otherRoute[i]);
            }
        }

        return new TrafficPlanningContext(blockedCells, cellPenalties);
    }

    /// <summary>
    /// 同一格只记一次拥堵代价，避免多台车路线重叠时把整数代价无界放大。
    /// </summary>
    private void AddPlanningPenalty(Dictionary<GridPosition, int> penalties, GridPosition cell)
    {
        if (_tuning.PlannedRouteCellPenalty <= 0)
        {
            return;
        }

        penalties.TryAdd(cell, _tuning.PlannedRouteCellPenalty);
    }

    /// <summary>
    /// 两点差在朝向轴上的**带符号**投影：正为车头前方，负为正后方。
    /// </summary>
    /// <remarks>
    /// 保留符号而不夹成非负：调用方需要靠正负判断「目标在前还是身后」。
    /// 身后时正确处置是**原地掉头**（本阶段不支持倒车），而不是传负距给 <see cref="RobotCommand.Move"/>——
    /// 负数在那里会被构造处直接拒绝。
    /// </remarks>
    private static double AxialProjection(Pose2D pose, WorldPosition target)
    {
        (double dirX, double dirY) = pose.Direction;
        double offsetX = target.XMeters - pose.XMeters;
        double offsetY = target.YMeters - pose.YMeters;
        return (offsetX * dirX) + (offsetY * dirY);
    }

    /// <summary>
    /// 任意方向向量上的带符号投影：正为沿 <paramref name="direction"/> 方向，负为反向。
    /// </summary>
    /// <remarks>
    /// 与 <see cref="AxialProjection"/> 的区别只有一点：方向向量来自参数而不是位姿。
    /// 手动前进在**扫描时定下的那条直线**上算距离，不能用当前位姿做轴——
    /// 车在行进中位置在变，而这条直线不变。
    /// </remarks>
    private static double ProjectOnto(
        WorldPosition origin,
        (double X, double Y) direction,
        WorldPosition target)
    {
        double scale = Math.Max(
            Math.Abs(direction.X),
            Math.Abs(direction.Y));
        if (!double.IsFinite(scale) || !(scale > 0.0))
        {
            return 0.0;
        }

        double scaledX = direction.X / scale;
        double scaledY = direction.Y / scale;
        double length = Math.Sqrt(
            (scaledX * scaledX) + (scaledY * scaledY));
        if (!double.IsFinite(length) || !(length > 0.0))
        {
            return 0.0;
        }

        double offsetX = target.XMeters - origin.XMeters;
        double offsetY = target.YMeters - origin.YMeters;
        return (offsetX * (scaledX / length)) +
               (offsetY * (scaledY / length));
    }

    /// <summary>当前位姿到某格中心的直线距离，单位米。</summary>
    /// <remarks>
    /// 不用 <c>格数 × 格边长</c> 代替：连续位姿下机器人可以停在格内任意位置，
    /// 两者之差正是偏移量，而偏移量必须靠下一次位移自然吸收掉。
    /// </remarks>
    private static double DistanceToCellCenter(Pose2D pose, WorldPosition cellCenter)
    {
        double dx = cellCenter.XMeters - pose.XMeters;
        double dy = cellCenter.YMeters - pose.YMeters;
        return Math.Sqrt((dx * dx) + (dy * dy));
    }

    /// <summary>
    /// 采集 EXP-0008 所需的拍末只读预测上下文。
    /// </summary>
    /// <remarks>
    /// 该方法不推进仿真、不规划路径、不申请预约，也不改变任何默认策略。
    /// 调用方应在 <see cref="Step"/> 完成后读取，再交给实验观测器。
    /// </remarks>
    public IReadOnlyList<FleetArrivalPredictionContext>
        CaptureArrivalPredictionContexts()
    {
        var contexts = new List<FleetArrivalPredictionContext>(
            _robots.Count);
        foreach (AgvRobot robot in _robots
                     .OrderBy(item => item.RobotId, StringComparer.Ordinal))
        {
            RobotPlan plan = _plans[robot.RobotId];
            IReadOnlyList<GridPosition> activePath =
                plan.Execution.TryGetActivePath(
                    out IReadOnlyList<GridPosition> path,
                    out int pathIndex)
                    ? path
                    : Array.Empty<GridPosition>();
            GridPosition? goal =
                plan.Execution.TryGetGoal(out GridPosition currentGoal)
                    ? currentGoal
                    : null;
            PathExecutionOutcome? outcome =
                plan.Execution.TryGetExecutionOutcome(
                    out PathExecutionOutcome? currentOutcome)
                    ? currentOutcome
                    : null;
            bool hasWaiting = plan.Execution.TryGetWaiting(
                out ExecutionWaitObservation waiting);
            bool hasBlockedCell = plan.Execution.TryGetBlockedCell(
                out BlockedCellObservation blockedCell);
            bool hasRetreat = plan.Execution.TryGetDeadlockRetreat(
                out DeadlockRetreatState retreat);

            contexts.Add(new FleetArrivalPredictionContext(
                _tickCount,
                _simulatedSeconds,
                StepSeconds,
                robot.RobotId,
                _tracks[robot.RobotId].TrackedPose,
                CellOf(_tracks[robot.RobotId].TrackedPose),
                plan.State,
                goal,
                outcome,
                plan.Execution.PathRevision,
                pathIndex,
                activePath,
                plan.Execution.SegmentPhase,
                hasRetreat,
                hasRetreat ? retreat.Target : null,
                hasWaiting ? waiting.SinceTick : -1,
                hasWaiting ? waiting.BlockingRobotId : null,
                hasBlockedCell ? blockedCell.Cell : null,
                new PathMotionParameters(
                    robot.LinearMotion.MaxSpeedMps,
                    robot.LinearMotion.AccelerationMps2,
                    robot.Rotation.AngularSpeedDegPerSec)));
        }

        return contexts.AsReadOnly();
    }

    /// <summary>
    /// 采集 EXP-0048 所需的逐机器人事件重规划只读观察；不改变任何运行状态。
    /// </summary>
    public IReadOnlyDictionary<string, EventReplanObservation>
        CaptureEventReplanObservations()
    {
        var observations =
            new SortedDictionary<string, EventReplanObservation>(
                StringComparer.Ordinal);
        foreach (AgvRobot robot in _robots
                     .OrderBy(item => item.RobotId, StringComparer.Ordinal))
        {
            RobotPlan plan = _plans[robot.RobotId];
            observations[robot.RobotId] =
                plan.Execution.EventReplanObservation;
        }

        return observations;
    }

    /// <summary>读取全部机器人快照与死锁状态。</summary>
    public FleetSnapshot GetSnapshot()
    {
        var snapshots = new List<AgvSnapshot>(_robots.Count);

        foreach (AgvRobot robot in _robots.OrderBy(r => r.RobotId, StringComparer.Ordinal))
        {
            RobotPlan plan = _plans[robot.RobotId];
            Pose2D trackedPose = _tracks[robot.RobotId].TrackedPose;
            GridPosition? trackedCell = CellOf(trackedPose);
            bool hasWaiting = plan.Execution.TryGetWaiting(
                out ExecutionWaitObservation waiting);
            bool hasBlockedCell = plan.Execution.TryGetBlockedCell(
                out BlockedCellObservation blockedCell);
            ExecutionRetryObservation retry =
                plan.Execution.RetryObservation;
            bool hasRetreat =
                plan.Execution.TryGetDeadlockRetreat(
                    out DeadlockRetreatState retreat);
            bool retryExhausted =
                plan.State == DispatchState.ExecutionFailed &&
                (_tuning.FailedRetryCooldownTicks <= 0 ||
                 retry.Count >= _tuning.MaxExecutionRetryAttempts);

            snapshots.Add(new AgvSnapshot(
                robot.RobotId,
                trackedPose,
                plan.State,
                trackedCell ?? default,
                robot.SpeedMps,
                plan.Execution.TryGetGoal(out GridPosition goal) ? goal : null,
                hasWaiting
                    ? waiting.BlockingRobotId
                    : null,
                BuildRemainingPath(plan),
                plan.Deadlock.RecoveryAttempts,
                ReadHeldCells(robot.RobotId, copy: true),
                plan.Execution.TryGetManualDirectTarget(out WorldPosition directTarget)
                    ? directTarget
                    : null,
                plan.Execution.HasManualForwardLookahead,
                plan.Execution.TryGetExecutionOutcome(out PathExecutionOutcome? outcome)
                    ? outcome
                    : null,
                retry.Count,
                trackedCell is not null,
                hasWaiting ? waiting.SinceTick : -1,
                hasBlockedCell ? blockedCell.Cell : null,
                hasBlockedCell ? blockedCell.SinceTick : -1,
                retryExhausted,
                hasRetreat ? retreat.Target : null,
                hasRetreat ? retreat.Step : null,
                hasRetreat && retreat.RequiresReplan,
                hasRetreat ? retreat.SelectionReason : null));
        }

        return new FleetSnapshot(
            snapshots,
            _tickCount,
            _simulatedSeconds,
            ReadDeadlockCycle());
    }

    private IReadOnlyList<string> ReadDeadlockCycle()
    {
        IReadOnlyList<string> cycle =
            _traffic.FindDeadlockCycle()
            ?? throw new InvalidOperationException(
                "交通策略返回了 null 死锁环。");
        if (_schedulerObservedBlockers.Count > 0)
        {
            IReadOnlyDictionary<string, IReadOnlyList<string>>
                waitEdges = _traffic.GetWaitForEdgesCopy()
                ?? throw new InvalidOperationException(
                    "交通策略返回了 null 等待图。");
            cycle = FindCycleWithObservedBlockers(waitEdges);
        }
        if (cycle.Count == 0)
        {
            return Array.Empty<string>();
        }

        string[] snapshot = cycle.ToArray();
        var robotIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (string robotId in snapshot)
        {
            if (string.IsNullOrWhiteSpace(robotId) ||
                !robotIds.Add(robotId) ||
                !_plans.ContainsKey(robotId))
            {
                throw new InvalidOperationException(
                    "交通策略返回了空白、重复或未知机器人的死锁环。");
            }
        }

        return Array.AsReadOnly(snapshot);
    }

    private void ObserveSchedulerBlockingRelations(
        TrafficSchedulingPlan schedulingPlan)
    {
        _schedulerObservedBlockers.Clear();
        foreach (TrafficSchedulingDecision decision in
                 schedulingPlan.Decisions)
        {
            if (decision.Action !=
                    TrafficSchedulingAction.DeferReservation ||
                decision.BlockingRobotIds.Count == 0)
            {
                continue;
            }

            _schedulerObservedBlockers[decision.RobotId] =
                decision.BlockingRobotIds;
        }
    }

    private IReadOnlyList<string> FindCycleWithObservedBlockers(
        IReadOnlyDictionary<string, IReadOnlyList<string>> waitEdges)
    {
        var graph =
            new SortedDictionary<string, SortedSet<string>>(
                StringComparer.Ordinal);
        foreach ((string waiter, IReadOnlyList<string> blockers) in
                 waitEdges)
        {
            if (!graph.TryGetValue(waiter, out SortedSet<string>? edges))
            {
                edges = new SortedSet<string>(StringComparer.Ordinal);
                graph[waiter] = edges;
            }
            edges.UnionWith(blockers);
        }
        foreach ((string waiter, IReadOnlyList<string> blockers) in
                 _schedulerObservedBlockers)
        {
            if (!graph.TryGetValue(waiter, out SortedSet<string>? edges))
            {
                edges = new SortedSet<string>(StringComparer.Ordinal);
                graph[waiter] = edges;
            }
            edges.UnionWith(blockers);
        }

        var state = new Dictionary<string, VisitState>(
            StringComparer.Ordinal);
        var path = new List<string>();
        foreach (string start in graph.Keys)
        {
            List<string>? cycle = WalkForObservedCycle(
                start,
                graph,
                state,
                path);
            if (cycle is not null)
            {
                return Array.AsReadOnly(cycle.ToArray());
            }
        }

        return Array.Empty<string>();
    }

    private static List<string>? WalkForObservedCycle(
        string start,
        IReadOnlyDictionary<string, SortedSet<string>> graph,
        Dictionary<string, VisitState> state,
        List<string> path)
    {
        state[start] = VisitState.Visiting;
        path.Add(start);

        if (graph.TryGetValue(start, out SortedSet<string>? nextRobots))
        {
            foreach (string next in nextRobots)
            {
                VisitState nextState = state.TryGetValue(
                    next,
                    out VisitState known)
                    ? known
                    : VisitState.Unvisited;
                if (nextState == VisitState.Visiting)
                {
                    int index = path.IndexOf(next);
                    return index >= 0
                        ? path.Skip(index).ToList()
                        : null;
                }
                if (nextState == VisitState.Visited)
                {
                    continue;
                }

                List<string>? cycle = WalkForObservedCycle(
                    next,
                    graph,
                    state,
                    path);
                if (cycle is not null)
                {
                    return cycle;
                }
            }
        }

        state[start] = VisitState.Visited;
        path.RemoveAt(path.Count - 1);
        return null;
    }

    private IReadOnlyList<GridPosition> ReadHeldCells(
        string robotId,
        bool copy = false)
    {
        IReadOnlyList<GridPosition> cells = copy
            ? _traffic.GetHeldCellsCopy(robotId)
            : _traffic.GetHeldCells(robotId);
        if (cells is null)
        {
            throw new InvalidOperationException(
                $"交通策略为机器人 {robotId} 返回了 null 持有格视图。");
        }

        var seen = new HashSet<GridPosition>();
        foreach (GridPosition cell in cells)
        {
            if (!_map.IsWithinBounds(cell) ||
                !_map.IsWalkable(cell))
            {
                throw new InvalidOperationException(
                    $"交通策略为机器人 {robotId} 返回了越界或不可通行格 " +
                    $"({cell.Row}, {cell.Column})。");
            }

            if (!seen.Add(cell))
            {
                throw new InvalidOperationException(
                    $"交通策略为机器人 {robotId} 返回了重复持有格 " +
                    $"({cell.Row}, {cell.Column})。");
            }
        }

        return copy
            ? Array.AsReadOnly(cells.ToArray())
            : cells;
    }

    /// <summary>
    /// 截取「尚未走过」的那部分既定路径，供界面绘制。
    /// </summary>
    /// <remarks>
    /// 必须返回**引擎自己规划的那份**路径，不能让界面每次拿当前格重算：
    /// 机器人位置是连续的，每帧反算出的所在格会在两格之间来回跳，
    /// 重算出的路径于是每帧换一条，画面上就是「路线一直在变」。
    /// 真机也只有一条既定路径，不存在边走边重新规划的行为。
    /// </remarks>
    private static IReadOnlyList<GridPosition> BuildRemainingPath(RobotPlan plan)
    {
        return plan.Execution.GetRemainingPathCopy();
    }

    /// <summary>把世界坐标换算成网格坐标，越界返回 null。</summary>
    private GridPosition? CellOf(Pose2D pose) =>
        _map.TryGetCell(new WorldPosition(pose.XMeters, pose.YMeters), out GridPosition cell)
            ? cell
            : null;

    private static bool PosesEqual(Pose2D left, Pose2D right)
    {
        double dx = left.XMeters - right.XMeters;
        double dy = left.YMeters - right.YMeters;
        return (dx * dx) + (dy * dy) <= 1e-18
            && Math.Abs(Pose2D.ShortestDeltaRadians(
                left.ThetaRadians,
                right.ThetaRadians)) <= 1e-12;
    }

    private RobotPlan GetPlanOrThrow(string robotId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);

        return _plans.TryGetValue(robotId, out RobotPlan? plan)
            ? plan
            : throw new ArgumentException($"未找到机器人 {robotId}。", nameof(robotId));
    }

    /// <summary>
    /// 一次首次路径规划使用的其他车辆快照。
    /// </summary>
    /// <param name="BlockedCells">其他车辆当前已持有的资源，作为硬障碍尝试避让。</param>
    /// <param name="CellPenalties">当前占用与其他车辆既定未来路线形成的软拥堵代价。</param>
    private readonly record struct TrafficPlanningContext(
        HashSet<GridPosition> BlockedCells,
        Dictionary<GridPosition, int> CellPenalties);

    /// <summary>等待图深度优先遍历状态。</summary>
    private enum VisitState
    {
        Unvisited = 0,
        Visiting = 1,
        Visited = 2,
    }

    /// <summary>退让位置与环内同伴未来路径的重叠风险。</summary>
    private readonly record struct RetreatRiskMetrics(
        int EndpointOverlapCells,
        int PathOverlapCells,
        int ReentryPressure);

    /// <summary>从退让位置重新规划回原目标的估算风险。</summary>
    private readonly record struct PostRetreatPathMetrics(
        int Cost,
        int OverlapCells,
        int ReentryPressure,
        bool PlanningFailed);

    /// <summary>
    /// 一次直线扫格的结果。
    /// </summary>
    /// <param name="Cells">扫过并确认可通行、无他人占用的格（含起点格）。</param>
    /// <param name="EndCell">最后一个安全格。</param>
    /// <param name="ReachableMeters">从起点出发可以安全行驶的距离，单位米。</param>
    /// <param name="BlockingReason">被挡原因，未被挡时为 null。</param>
    /// <param name="BlockingRobotId">阻挡的机器人编号，被障碍或地图边界挡住时为 null。</param>
    /// <remarks>
    /// 手动前进与人工直连共用这一个结果类型：两条通道对「扫过哪些格、能走多远」的口径
    /// 必须完全一致，否则同一段直线会在两条通道上得到不同的落点。
    /// </remarks>
    /// <summary>单台机器人的调度计划。</summary>
    private sealed class RobotPlan
    {
        public RobotPlan(
            GridMap map,
            IPathExecutionPlanner planner,
            IRobotDevicePort devicePort,
            ITimeWindowLeaseReservationValidator?
                timeWindowLeaseValidator)
        {
            Execution = new PathExecutionController(
                map,
                planner,
                devicePort,
                timeWindowLeaseValidator);
        }

        public DispatchState State { get; private set; } = DispatchState.Idle;

        /// <summary>
        /// 由 Fleet 运行编排提交已定义的调度状态，避免任意属性写入把未定义
        /// 枚举带进快照、监督器或 UI。
        /// </summary>
        public void SetDispatchState(DispatchState state)
        {
            if (!Enum.IsDefined(state))
            {
                throw new ArgumentOutOfRangeException(
                    nameof(state),
                    state,
                    "调度状态必须是已定义值。");
            }

            State = state;
        }

        /// <summary>EXEC 持有的不可变活动路径与路径游标。</summary>
        public PathExecutionController Execution { get; }

        /// <summary>Fleet/TRAF 持有的死锁恢复策略状态。</summary>
        public DeadlockRecoveryState Deadlock { get; } = new();

        public IReadOnlyDictionary<GridPosition, int>
            AutomaticCellPenalties { get; private set; } =
                FrozenDictionary<GridPosition, int>.Empty;

        public void SetAutomaticCellPenalties(
            IReadOnlyDictionary<GridPosition, int> penalties) =>
            AutomaticCellPenalties = penalties;

        public long DeadlockRetreatWaitSinceTick { get; private set; } = -1;

        public void BeginDeadlockRetreatWait(long tick)
        {
            if (tick < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(tick));
            }
            DeadlockRetreatWaitSinceTick = tick;
        }

        public void ResetDeadlockRetreatWait() =>
            DeadlockRetreatWaitSinceTick = -1;
    }

    private sealed class TrafficAdmissionTransaction(
        ITrafficPolicy traffic)
        : ITrafficSchedulingAdmissionTransaction
    {
        public bool TryReserve(
            string robotId,
            IReadOnlyList<GridPosition> cells)
        {
            ReservationResult result = traffic.TryReserve(
                robotId,
                cells,
                recordWaitRelation: false);
            result.ValidateFor(robotId, nameof(result));
            return result.IsGranted;
        }

    }
}
