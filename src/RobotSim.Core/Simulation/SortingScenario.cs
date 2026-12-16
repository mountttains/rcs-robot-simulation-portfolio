using RobotSim.Core.Adapters.Devices;
using RobotSim.Core.Dispatch;
using RobotSim.Core.Map;
using RobotSim.Core.Metrics;
using RobotSim.Core.Pathfinding;
using RobotSim.Core.Persistence;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;
using RobotSim.Core.Sites;
using RobotSim.Core.Tasks;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Simulation;

/// <summary>
/// 分拣演示场景：把一个 <see cref="ShowcaseVenue"/> 装成可推进的仿真。
/// </summary>
/// <remarks>
/// <para>
/// **为什么单独一层而不写在表单里**：装配顺序有硬约束（站点必须与地图相容、
/// 待命格必须可通行、机器人初始位姿不能压在障碍上），写在 <c>MainForm</c> 里
/// 就只能在启动瞬间才被检验。独立出来后可以脱离窗口单独构造，便于将来加自动化判据。
/// </para>
/// <para>
/// 本类**不做**时间推进调度以外的决策，也不碰 UI：它只负责把 Core 的零件按正确顺序装好。
/// 换场地时重建整个对象，而不是在原对象上就地改——场馆里的机器人、任务、预约表
/// 都绑定在旧地图的格坐标上，就地改会留下一批指向不存在的格的状态。
/// </para>
/// </remarks>
public sealed class SortingScenario : IDisposable
{
    private readonly object _disposeGate = new();
    private bool _disposed;
    /// <summary>默认车辆数。</summary>
    /// <remarks>
    /// 20 台是为了把「多机」跑成真问题：4 台时四台各停各位、路线几乎不交叉，
    /// 交通层几乎没有机会被触发，调度与防撞的行为都看不出来。
    /// 代价是场地可能坐不下：起始格不够时构造会抛异常，这比默默减车好——
    /// 偷偷少放几台会让「为什么只有 15 台」这种问题查很久。
    /// </remarks>
    public const int DefaultRobotCount = 20;

    /// <summary>默认加速度，单位 m/s²。设计方案把默认加速度列为待确认项，此处显式声明为场景参数。</summary>
    public const double DefaultAccelerationMps2 = 2.0;

    /// <summary>默认角速度，单位 度/秒。转向按匀速处理，不设角加速度。</summary>
    public const double DefaultAngularSpeedDegPerSec = 180.0;

    /// <summary>
    /// 自动补单的最小间隔，单位秒（仿真时间）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 这一版从 6 秒降到 1 秒，并改成「一次补到空闲车数量」。原因见
    /// <see cref="TryIssueTask"/>：间隔 6 秒 + 每轮只补 1 单，在 20 台车的场地上
    /// 等于让 95% 的车长期无活可干，用户看到的现象就是「派发不是同时的，
    /// 别的车要等很久才出发」。
    /// </para>
    /// <para>
    /// 仍然保留间隔而不是每 tick 都补：补单本身要抛站点、建任务，
    /// 每 tick 都跑属于纯浪费；1 秒足够跟上车辆周转，又不会让待分配队列被瞬间灌满。
    /// </para>
    /// </remarks>
    public const double TaskIssueIntervalSeconds = 1.0;

    /// <summary>
    /// 未完成任务数下限。实际上限取 <see cref="MaxOpenTasksFor"/>(车辆数)，保证每台车都能持一单。
    /// </summary>
    /// <remarks>
    /// 早前这里是硬上限 12，而默认车队 20 台。后果是无论车有多少，
    /// 同时最多只有 12 台能接活，剩下 8 台永远闲置——这与「效率为主」直接冲突。
    /// 现在 12 只作为低车数时的下限，避免 1 台车时也允许 12 单堆积。
    /// </remarks>
    public const int MaxOpenTasks = 12;

    /// <summary>
    /// 每台车预留的待分配任务数（队列深度）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// **不能只按「空闲车数」补单**：车全在忙时没有空闲车，补单量为 0，
    /// 于是「卸货完成那一刻队列里一个待分配任务都没有」成为稳态。
    /// 结果是每台车卸完货都必须空驶回待命格，再等下一 tick 才能接单——
    /// 在示例场地上这趟回程约 28 格，跟一单的有效行程同量级。
    /// </para>
    /// <para>
    /// 取 2 而不是更大：20 台车开局同时出发、也会同时完工，
    /// 缓冲区至少得满一台车一个备选，否则第一波就会有一半的车还是得回流。
    /// 再放大没有额外收益（每个机器人只需要「离卸货口最近的一单」），
    /// 却会让任务创建到开工的等待变长——`平均周期` 是从创建时刻算的，
    /// 队列越深这个指标越虚高。
    /// </para>
    /// </remarks>
    public const int QueueDepthPerRobot = 2;

    private readonly SortingDispatcher _dispatcher;
    private readonly ManualControlCommandService _manualControl;
    private readonly SortingCommandService _commands;
    private readonly InitialRobotPlacementOptions _initialPlacementOptions;
    private readonly GridPosition[] _standbyCells;
    private readonly IReadOnlyList<GridPosition> _standbyCellsView;
    private readonly DispatchOptions _dispatchOptions;
    private readonly string _mapFingerprint;
    private readonly string _algorithmProfileId;
    private readonly int? _maxOpenTasksOverride;
    private readonly int _taskQueueDepthPerRobot;
    private readonly bool _usesGlobalTrafficPlanning;
    private readonly InvariantSupervisor
        _dynamicTrafficBatchInvariantSupervisor = new();

    private double _maxSpeedMps;
    private double _angularSpeedDegPerSec;
    private double _nextIssueSeconds;

    internal SortingScenario(
        ShowcaseVenue? venue,
        int robotCount,
        double accelerationMps2,
        double angularSpeedDegPerSec,
        IPathPlanner pathPlanner,
        ITrafficPolicy trafficPolicy,
        IPathExecutionPlanner executionPlanner,
        IDeadlockVictimPolicy deadlockVictimPolicy,
        IExecutionPreparationFrontierPolicy executionPreparationFrontierPolicy,
        string algorithmProfileId,
        Func<AgvRobot, IRobotDevicePort>? devicePortFactory = null,
        IReadOnlyList<RobotPlacement>? robotPlacements = null,
        InitialRobotPlacementOptions? initialPlacementOptions = null,
        ITaskAssignmentPolicy? assignmentPolicy = null,
        ITrafficScheduler? trafficScheduler = null,
        ITaskReturnPolicy? returnPolicy = null,
        ITaskExecutionFailurePolicy? executionFailurePolicy = null,
        FleetTuningOptions? fleetTuning = null,
        int? maxOpenTasks = null,
        ScenarioTuningOptions? scenarioTuning = null,
        ITrafficBatchProgressionShadowObserver?
            trafficBatchShadowObserver = null)
    {
        ArgumentNullException.ThrowIfNull(pathPlanner);
        ArgumentNullException.ThrowIfNull(trafficPolicy);
        ArgumentNullException.ThrowIfNull(executionPlanner);
        ArgumentNullException.ThrowIfNull(deadlockVictimPolicy);
        ArgumentNullException.ThrowIfNull(
            executionPreparationFrontierPolicy);
        if (robotCount < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(robotCount), robotCount, "车辆数至少为 1。");
        }
        if (maxOpenTasks is <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxOpenTasks),
                maxOpenTasks,
                "任务开工上限必须为正整数或 null。");
        }

        Venue = venue ?? ShowcaseVenue.Default;
        Map = Venue.Map;
        _mapFingerprint = GridMapFingerprint.Compute(Map);
        ScenarioTuningOptions resolvedTuning =
            scenarioTuning ?? ScenarioTuningOptions.Default;
        resolvedTuning.Validate();
        if (resolvedTuning.EnableBlockedRequesterTailShrink
            && trafficPolicy is not
                DynamicTrafficBatchProgressionTrafficPolicy
            && trafficPolicy is not
                BlockedRequesterTailShrinkTrafficPolicy)
        {
            trafficPolicy =
                new BlockedRequesterTailShrinkTrafficPolicy(
                    trafficPolicy,
                    leafWaiterOnly:
                        resolvedTuning
                            .BlockedRequesterTailShrinkOnlyForLeafWaiter);
        }
        RealtimeEtaShadow = new RealtimeEtaShadowTracker(
            Map,
            resolvedTuning.RealtimeEtaShadow ??
            RealtimeEtaShadowOptions.Default);
        StationMap stations = Venue.Stations;
        if (resolvedTuning.PickupServiceCapacity is { } pickupCapacity)
        {
            stations = stations.WithServiceCapacity(
                StationKind.Pickup,
                pickupCapacity);
        }

        if (resolvedTuning.DropServiceCapacity is { } dropCapacity)
        {
            stations = stations.WithServiceCapacity(
                StationKind.Drop,
                dropCapacity);
        }

        Stations = stations;
        _taskQueueDepthPerRobot =
            resolvedTuning.TaskQueueDepthPerRobot;

        _standbyCells = Venue.StandbyCells.ToArray();
        _standbyCellsView = Array.AsReadOnly(_standbyCells);
        _initialPlacementOptions =
            robotPlacements is not null
                ? InitialRobotPlacementOptions.Explicit
                : initialPlacementOptions
                    ?? InitialRobotPlacementOptions.NearStandby;
        _maxSpeedMps = RobotDefaults.MaxSpeedMps;
        _angularSpeedDegPerSec = angularSpeedDegPerSec;
        _maxOpenTasksOverride = maxOpenTasks;
        _usesGlobalTrafficPlanning =
            UsesAcyclicTrafficScheduler(trafficScheduler);
        ITrafficScheduler resolvedTrafficScheduler =
            trafficScheduler ?? new SequentialTrafficScheduler();
        bool enableTimeWindowLease =
            resolvedTuning.EnableTimeWindowLease ??
            FleetScaleStrategyPresets.RecommendsTimeWindowLease(
                Venue,
                robotCount,
                resolvedTuning.RecommendedTimeWindowLeaseMaxRobotCount ??
                Venue.RecommendedTimeWindowLeaseMaxRobotCount) &&
            UsesAcyclicTrafficScheduler(
                resolvedTrafficScheduler);
        if (enableTimeWindowLease &&
            resolvedTrafficScheduler is not
                PersistentTimeWindowTrafficScheduler)
        {
            resolvedTrafficScheduler =
                new PersistentTimeWindowTrafficScheduler(
                    resolvedTrafficScheduler,
                    resolvedTuning.TimeWindowLease ??
                    TimeWindowLeaseOptions.Recommended);
        }
        TimeWindowLeaseScheduler =
            resolvedTrafficScheduler as
                PersistentTimeWindowTrafficScheduler;
        FixedLaneExemptionScheduler =
            resolvedTrafficScheduler as
                FixedLaneTrafficScheduler;
        DynamicTrafficBatchPolicy =
            trafficPolicy as
                DynamicTrafficBatchProgressionTrafficPolicy;
        CompositeDynamicTrafficBatchPolicy =
            trafficPolicy as
                CompositeDynamicTrafficBatchProgressionTrafficPolicy;
        _algorithmProfileId = PolicyIdentityText.Normalize(
            algorithmProfileId,
            nameof(algorithmProfileId));

        // 交通层用「路口保护区下的受阻回退预约」候选，不用历史默认值。
        //
        // 历史默认（整段独占 + 80 tick 退让冷却 + 严格退让判据）在 20 台车的场地上
        // 表现为「一冲突就双方静止，几十秒后才判停」。效率优先组做三件事：
        // ① 退让冷却从 80 tick 降到 20 tick（1 秒），互锁能在几 tick 内解开；
        // ② 退让允许落到对方还没走到的格；
        // ③ 失败态 3 秒后自动重试，而不是永久报废。
        // 旧视窗 3/5/8 格在分拣中心实测为负优化，因为它会在转弯和路口形成半段持有。
        // 新候选首选整段预约；整段被阻后先推进到阻塞格前一格，只有下一格真的被占时
        // 才停止，并立即尝试一次质量更优的换路；无更优路径时原地等待。
        // 转弯/路口仍扩展为入口、控制点、出口的原子保护区。
        // 以上仍是暂定候选，数据与限制见 FleetTuningOptions 和 ADR-0022。
        SortingDispatcher? dispatcher = null;
        bool eventReplanEnabled =
            resolvedTuning.EnableGoalReleaseReplanning ||
            resolvedTuning.EnableBlockedEventReplanning;
        FleetTuningOptions resolvedFleetTuning =
            fleetTuning
            ?? (_usesGlobalTrafficPlanning
                ? FleetTuningOptions.IntersectionAwareFallback with
                {
                    EventDrivenReplanning =
                        eventReplanEnabled,
                    MaxEventReplansPerGoal =
                        eventReplanEnabled ? 1 : 0,
                    EventReplanTrigger =
                        resolvedTuning.EnableBlockedEventReplanning
                            ? EventReplanTrigger.Blocked
                            : EventReplanTrigger.TargetGoalCellCleared,
                }
                : FleetTuningOptions.IntersectionAwareFallback);
        FleetScaleStrategyResolution strategyPreset =
            FleetScaleStrategyPresets.Resolve(
                Venue,
                robotCount,
                resolvedFleetTuning,
                resolvedTuning.EnableFleetScaleStrategyPreset,
                resolvedTuning.DenseFleetThreshold);
        resolvedFleetTuning = strategyPreset.Tuning;
        if (resolvedTuning.TrafficAwarePlanning is { } trafficAware)
        {
            resolvedFleetTuning =
                resolvedFleetTuning with { TrafficAwarePlanning = trafficAware };
        }

        if (resolvedTuning.UseHardTrafficBlockers is { } hardTrafficBlockers)
        {
            resolvedFleetTuning =
                resolvedFleetTuning with
                {
                    UseHardTrafficBlockers = hardTrafficBlockers,
                };
        }

        if (resolvedTuning.RetreatIntoPeersPath is { } retreatIntoPeersPath)
        {
            resolvedFleetTuning =
                resolvedFleetTuning with
                {
                    RetreatIntoPeersPath = retreatIntoPeersPath,
                };
        }

        if (resolvedTuning.AvoidDeadlockReentry is { } avoidDeadlockReentry)
        {
            resolvedFleetTuning =
                resolvedFleetTuning with
                {
                    AvoidDeadlockReentry = avoidDeadlockReentry,
                };
        }

        if (resolvedTuning.CooperativeEvacuation is { } cooperativeEvacuation)
        {
            resolvedFleetTuning =
                resolvedFleetTuning with
                {
                    CooperativeEvacuation = cooperativeEvacuation,
                };
        }

        if (resolvedTuning.ResetRecoveryBudgetAfterFailure is
            { } resetRecoveryBudget)
        {
            resolvedFleetTuning =
                resolvedFleetTuning with
                {
                    ResetRecoveryBudgetAfterFailure = resetRecoveryBudget,
                };
        }

        resolvedFleetTuning = resolvedFleetTuning with
        {
            EnableRoutePlanningCache =
                resolvedTuning.EnableRoutePlanningCache,
            RoutePlanningCacheCapacity =
                resolvedTuning.RoutePlanningCacheCapacity,
        };
        if (resolvedTuning.TrafficAwarePlanning is not null)
        {
            FleetScaleStrategyPresetId =
                FleetScaleStrategyPresets.ExplicitOverridePresetId;
            FleetScaleStrategyPresetExplanation =
                "显式交通感知开关覆盖了车队规模预设。";
        }
        else
        {
            FleetScaleStrategyPresetId = strategyPreset.PresetId;
            FleetScaleStrategyPresetExplanation =
                strategyPreset.Explanation;
        }

        TaskRouteDemandCommitmentRegistry?
            taskRouteDemandCommitments =
                resolvedTuning.EnableTaskRouteDemandCommitments
                    ? new TaskRouteDemandCommitmentRegistry()
                    : null;
        Fleet = new FleetSimulation(
            Map,
            new IntersectionMap(Map),
            RobotDefaults.SimulationStepSeconds,
            resolvedFleetTuning,
            pathPlanner,
            trafficPolicy,
            executionPlanner,
            robotTaskPriority: robotId =>
                dispatcher?.GetAssignedTaskPriority(robotId) ?? 0,
            robotTaskPresence: robotId =>
                dispatcher?.HasAssignedTask(robotId) ?? false,
            deadlockVictimPolicy: deadlockVictimPolicy,
            devicePortFactory: devicePortFactory,
            executionPreparationFrontierPolicy:
                executionPreparationFrontierPolicy,
            trafficScheduler: resolvedTrafficScheduler,
            pathSmoothingMode:
                resolvedTuning.PathSmoothingMode ??
                (resolvedTuning.EnablePathSmoothing == false
                    ? PathSmoothingMode.Off
                    : PathSmoothingMode.ObjectiveOnly),
            realtimeEtaOptions: RealtimeEtaShadow.Options,
            trafficBatchShadowObserver: trafficBatchShadowObserver,
            taskRouteDemandCommitments:
                taskRouteDemandCommitments);

        AdmitRobots(
            robotCount,
            accelerationMps2,
            angularSpeedDegPerSec,
            robotPlacements,
            _initialPlacementOptions);

        _dispatchOptions = new DispatchOptions(
            MaxTasksPerRobot: 1,
            NoProgressTimeoutSeconds: 120.0,
            StandbyCells: _standbyCells,

            // **接力当前不默认启用**。`RelayThroughputProbe` 实测（20 车 / 24 单 / 12000 tick）：
            // 关闭接力完成 21 单、每单 43.3 m；开启接力完成 20 单、每单 39.2 m。
            // 「少跑」与「多完成」在本场景不是同一个目标，没有足够依据把它设为默认，
            // 因此先回到关闭（每单完成后经回流再到下一单），代码能力保留为候选。
            RelayAfterDrop: resolvedTuning.RelayAfterDrop ?? false,
            EnableIdleEvacuation: resolvedTuning.EnableIdleEvacuation,
            IdleEvacuationDelayTicks:
                resolvedTuning.IdleEvacuationDelayTicks,
            IdleEvacuationBufferRadiusCells:
                resolvedTuning.IdleEvacuationBufferRadiusCells);

        FixedLaneExemptionPendingDispatchQueue? pendingQueue = null;
        FixedLaneExemptionPendingBindingTransaction?
            pendingTransaction = null;
        FixedLaneExemptionPendingRouteResolver?
            pendingRouteResolver = null;
        FixedLaneExemptionPendingInstallationLedger?
            pendingLedger = null;
        if (resolvedTrafficScheduler is FixedLaneTrafficScheduler
                fixedLane
            && fixedLane.ExemptionGate is { } exemptionGate
            && fixedLane.ExemptionOptions.Enabled
            && fixedLane.ExemptionOptions.IndependentPendingDispatch)
        {
            pendingQueue =
                new FixedLaneExemptionPendingDispatchQueue();
            pendingRouteResolver =
                new FixedLaneExemptionPendingRouteResolver(
                    fixedLane.Layout,
                    pathPlanner,
                    fixedLane.ExemptionOptions.MaxConsecutiveReverseCells);
            pendingLedger =
                new FixedLaneExemptionPendingInstallationLedger();
            pendingTransaction =
                new FixedLaneExemptionPendingBindingTransaction(
                    exemptionGate,
                    fixedLane.Layout,
                    robotId => Fleet.GetSnapshot().Robots
                        .FirstOrDefault(robot => string.Equals(
                            robot.RobotId,
                            robotId,
                            StringComparison.Ordinal))
                        .ValidCell,
                    (demand, robotId) =>
                    {
                        GridPosition? current = Fleet.GetSnapshot().Robots
                            .FirstOrDefault(robot => string.Equals(
                                robot.RobotId,
                                robotId,
                                StringComparison.Ordinal))
                            .ValidCell;
                        return current is { } cell
                            ? pendingRouteResolver.Resolve(
                                demand,
                                robotId,
                                cell)
                            : Array.Empty<
                                IReadOnlyList<GridPosition>>();
                    },
                    laneId =>
                    {
                        FixedTrafficLane lane = fixedLane.Layout.Lanes
                            .Single(item => string.Equals(
                                item.LaneId,
                                laneId,
                                StringComparison.Ordinal));
                        return Fleet.GetSnapshot().Robots
                            .Where(robot =>
                                lane.Contains(robot.Cell)
                                || (robot.ReservedPath ?? [])
                                    .Any(lane.Contains)
                                || (fixedLane.ExemptionOptions
                                        .YieldToExistingNormalDemand
                                    && robot.RemainingPath.Any(
                                        lane.Contains)))
                            .Select(robot => robot.RobotId)
                            .ToArray();
                    },
                    pendingLedger,
                    new FleetFixedLaneExemptionPendingPathCommitPort(
                        Fleet,
                        Map));
        }
        FixedLaneExemptionPendingQueue = pendingQueue;
        FixedLaneExemptionPendingLedger = pendingLedger;

        dispatcher = new SortingDispatcher(
            Fleet,
            Map,
            Stations,
            _dispatchOptions,
            assignmentPolicy,
            returnPolicy: returnPolicy,
            executionFailurePolicy: executionFailurePolicy,
            fixedLaneExemptionPendingQueue: pendingQueue,
            fixedLaneExemptionPendingTransaction: pendingTransaction,
            fixedLaneExemptionRouteResolver: pendingRouteResolver,
            taskRouteDemandCommitments:
                taskRouteDemandCommitments,
            commitmentPathPlanner: pathPlanner,
            commitmentForbiddenTransitions:
                (resolvedTrafficScheduler as
                    FixedLaneTrafficScheduler)?
                    .Layout.ForbiddenTransitions);
        _dispatcher = dispatcher;
        _manualControl = new ManualControlCommandService(Fleet, () => _dispatcher.Tasks);
        _commands = new SortingCommandService(Fleet, Stations, _dispatcher);
    }

    /// <summary>当前场地。</summary>
    public ShowcaseVenue Venue { get; }

    public string FleetScaleStrategyPresetId { get; }

    public string FleetScaleStrategyPresetExplanation { get; }

    /// <summary>启用的跨拍时间窗租约调度器；未启用时为 null。</summary>
    public PersistentTimeWindowTrafficScheduler?
        TimeWindowLeaseScheduler { get; }

    /// <summary>固定车道调度器；是否启用反向豁免以运行快照中的 Enabled 为准。</summary>
    public FixedLaneTrafficScheduler? FixedLaneExemptionScheduler { get; }

    public FixedLaneExemptionPendingDispatchQueue?
        FixedLaneExemptionPendingQueue { get; }

    public FixedLaneExemptionPendingInstallationLedger?
        FixedLaneExemptionPendingLedger { get; }

    /// <summary>显式启用的动态批次策略；默认场景为null。</summary>
    public DynamicTrafficBatchProgressionTrafficPolicy?
        DynamicTrafficBatchPolicy { get; }

    /// <summary>显式启用的多域动态批次；默认场景为null。</summary>
    public CompositeDynamicTrafficBatchProgressionTrafficPolicy?
        CompositeDynamicTrafficBatchPolicy { get; }

    /// <summary>
    /// 运行时回退到原有TRAF基线：保留全部真实持有与等待关系，只停止批次门禁。
    /// 返回 false 表示场景没有启用候选或已经回退。
    /// </summary>
    public bool DisableDynamicTrafficBatch() =>
        DynamicTrafficBatchPolicy?.TryDisableForRollback() == true
        || CompositeDynamicTrafficBatchPolicy?
            .TryDisableForRollback() == true;

    /// <summary>只读实时 ETA 影子层；不参与授权、预约或任务控制。</summary>
    public RealtimeEtaShadowTracker RealtimeEtaShadow { get; }

    /// <summary>场地地图。与画布的 <c>Map</c> 是同一个实例。</summary>
    public GridMap Map { get; }

    /// <summary>场地站点表。</summary>
    public StationMap Stations { get; }

    /// <summary>多机引擎。</summary>
    internal FleetSimulation Fleet { get; }

    public void Dispose()
    {
        lock (_disposeGate)
        {
            if (_disposed)
            {
                return;
            }

            Fleet.Dispose();
            _disposed = true;
        }
    }

    /// <summary>分拣任务调度器，同时持有产能统计。</summary>
    public SortingDispatcher Dispatcher => _dispatcher;

    /// <summary>业务区域表。当前只承载结构，不含调度语义。</summary>
    public ZoneMap Zones => Venue.Zones;

    /// <summary>待命格（充电位所在格）。回流目标从这里挑。</summary>
    public IReadOnlyList<GridPosition> StandbyCells => _standbyCellsView;

    /// <summary>是否启用自动补单。关闭后只跑已在队列里的任务。</summary>
    public bool AutoIssueEnabled { get; private set; } = true;

    /// <summary>配置自动补单策略。</summary>
    public SortingCommandResult ConfigureAutoIssue(bool enabled)
    {
        AutoIssueEnabled = enabled;
        return SortingCommandResult.Accepted;
    }

    /// <summary>加速度当前取值。</summary>
    public double AccelerationMps2 { get; private set; } = DefaultAccelerationMps2;

    /// <summary>已推进的仿真时间，单位秒。</summary>
    public double SimulatedSeconds => Fleet.GetSnapshot().SimulatedSeconds;

    /// <summary>当前场景的累计运行指标，供统计页与实验导出读取。</summary>
    public FleetRuntimeMetrics RuntimeMetrics => Fleet.GetRuntimeMetrics();

    /// <summary>采集故障导出使用的场景与算法配置摘要。</summary>
    public SimulationFaultReplayContext CreateFaultReplayContext()
    {
        string[] activeTaskIds = _dispatcher.Tasks
            .Where(task => !task.IsTerminal)
            .Select(task => task.TaskId)
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToArray();
        SimulationFaultRobotConfiguration[] robots =
            Fleet.CaptureRobotMotionConfigurations()
            .Select(robot => new SimulationFaultRobotConfiguration(
                robot.RobotId,
                robot.MaxSpeedMps,
                robot.AccelerationMps2,
                robot.AngularSpeedDegPerSec))
            .ToArray();
        SimulationFaultTaskState[] activeTasks = _dispatcher.Tasks
            .Where(task => !task.IsTerminal)
            .OrderBy(task => task.TaskId, StringComparer.Ordinal)
            .Select(task => new SimulationFaultTaskState(
                task.TaskId,
                task.PickupStationId,
                task.DropStationId,
                task.State.ToString(),
                task.AssignedRobotId,
                task.Priority,
                task.CreatedSeconds,
                task.StartedSeconds,
                task.FinishedSeconds,
                task.LastFailureCode,
                task.LastFailureDetail,
                task.LastExecutionFailureCode,
                task.LastExecutionFailureDetail,
                task.DropCompletedSeconds))
            .ToArray();
        FleetExecutionCheckpoint? executionCheckpoint = null;
        string? executionCheckpointError = null;
        try
        {
            executionCheckpoint = Fleet.CaptureExecutionCheckpoint();
        }
        catch (Exception ex) when (
            ex is ArgumentException or InvalidOperationException)
        {
            executionCheckpointError =
                NormalizeCheckpointError(ex.Message);
        }

        TaskRepositoryState? repositoryState = null;
        string? repositoryStateError = null;
        try
        {
            repositoryState =
                _dispatcher.CaptureTaskRepositoryState();
        }
        catch (Exception ex) when (
            ex is ArgumentException or InvalidOperationException)
        {
            repositoryStateError =
                NormalizeCheckpointError(ex.Message);
        }

        return new SimulationFaultReplayContext(
            Venue.Id,
            Venue.Name,
            Venue.GenerationSeed,
            GridMapFingerprint.Algorithm,
            GridMapFingerprint.Compute(Map),
            Map.Rows,
            Map.Columns,
            Map.CellSizeMeters,
            Map.ObstacleCount,
            (Map.Rows * Map.Columns) - Map.ObstacleCount,
            Fleet.RobotCount,
            Fleet.StepSeconds,
            Fleet.PathPlannerId,
            Fleet.TrafficPolicyId,
            _algorithmProfileId,
            CaptureTaskPolicyProfile(),
            _dispatchOptions.NoProgressTimeoutSeconds,
            _dispatchOptions.RelayAfterDrop,
            Array.AsReadOnly(activeTaskIds),
            Array.Empty<SimulationFaultExternalTaskReference>(),
            Array.AsReadOnly(robots),
            Array.AsReadOnly(activeTasks),
            Array.AsReadOnly(_dispatcher.GetTaskEvents().ToArray()),
            _dispatcher.DroppedTaskEventCount,
            ExecutionPlanner: Fleet.ExecutionPlannerPolicyId,
            DeadlockVictimPolicy: Fleet.DeadlockVictimPolicyId,
            ExecutionPreparationFrontierPolicy:
                Fleet.ExecutionPreparationFrontierPolicyId,
            TrafficSchedulerPolicy: Fleet.TrafficSchedulerPolicyId,
            FleetTuning: Fleet.Tuning,
            ExecutionCheckpoint: executionCheckpoint,
            ExecutionCheckpointError: executionCheckpointError,
            MaxTasksPerRobot: _dispatchOptions.MaxTasksPerRobot,
            StandbyCells: Array.AsReadOnly(
                _dispatchOptions.StandbyCells?.ToArray()
                ?? Array.Empty<GridPosition>()),
            TaskRepositoryState: repositoryState,
            TaskRepositoryStateError: repositoryStateError,
            EnableIdleEvacuation:
                _dispatchOptions.EnableIdleEvacuation,
            IdleEvacuationDelayTicks:
                _dispatchOptions.IdleEvacuationDelayTicks,
            IdleEvacuationBufferRadiusCells:
                _dispatchOptions.IdleEvacuationBufferRadiusCells,
            TimeWindowLeaseEnabled:
                TimeWindowLeaseScheduler is not null,
            TimeWindowLease:
                TimeWindowLeaseScheduler?.Options);
    }

    /// <summary>采集当前 TASK 任务与有界事件轨迹的持久化快照。</summary>
    public TaskFlowSnapshot CaptureTaskFlowSnapshot(long version) =>
        TaskFlowSnapshot.Capture(
            CaptureRuntimeSnapshot(version),
            _dispatcher);

    /// <summary>采集包含完整 TASK 可变状态的持久仓库文档。</summary>
    public TaskRepositoryDocument CaptureTaskRepositoryDocument(
        long version)
    {
        FleetSnapshot fleet = Fleet.GetSnapshot();
        Dictionary<string, RobotMotionConfigurationSnapshot> motions =
            Fleet.CaptureRobotMotionConfigurations()
                .ToDictionary(
                    robot => robot.RobotId,
                    StringComparer.Ordinal);
        TaskRepositoryRobotConfiguration[] robots = fleet.Robots
            .OrderBy(robot => robot.RobotId, StringComparer.Ordinal)
            .Select(robot =>
            {
                RobotMotionConfigurationSnapshot motion =
                    motions[robot.RobotId];
                GridPosition cell = robot.ValidCell
                    ?? throw new InvalidOperationException(
                        $"机器人 {robot.RobotId} 的位姿不能映射到有效地图格。");
                return new TaskRepositoryRobotConfiguration(
                    robot.RobotId,
                    new TaskRepositoryPose(
                        robot.Pose.XMeters,
                        robot.Pose.YMeters,
                        robot.Pose.ThetaRadians),
                    new TaskRepositoryCell(cell.Row, cell.Column),
                    motion.MaxSpeedMps,
                    motion.AccelerationMps2,
                    motion.AngularSpeedDegPerSec);
            })
            .ToArray();
        TaskRepositoryState repositoryState =
            _dispatcher.CaptureTaskRepositoryState();
        TaskRepositoryExecutionCheckpoint? executionCheckpoint = null;
        string? executionCheckpointError;
        try
        {
            FleetExecutionCheckpoint fleetExecution =
                Fleet.CaptureExecutionCheckpoint();
            if (!ExecutionCheckpointMatchesTaskState(
                    fleetExecution,
                    repositoryState))
            {
                executionCheckpointError =
                    "活动任务目标与执行现场不一致，任务仓库按重新规划恢复。";
            }
            else
            {
                executionCheckpoint =
                    TaskRepositoryExecutionCheckpoint.Capture(
                        fleetExecution);
                executionCheckpointError = null;
            }
        }
        catch (Exception ex) when (
            ex is ArgumentException or InvalidOperationException)
        {
            executionCheckpointError =
                NormalizeCheckpointError(ex.Message);
        }

        return new TaskRepositoryDocument(
            TaskRepositoryDocument.CurrentSchemaVersion,
            version,
            Venue.Id,
            _mapFingerprint,
            Map.Rows,
            Map.Columns,
            Map.CellSizeMeters,
            Map.ObstacleCount,
            (Map.Rows * Map.Columns) - Map.ObstacleCount,
            fleet.TickCount,
            fleet.SimulatedSeconds,
            _dispatcher.TaskPolicies,
            new TaskRepositoryFleetPolicyProfile(
                Fleet.PathPlannerId,
                Fleet.TrafficPolicyId,
                Fleet.TrafficSchedulerPolicyId,
                Fleet.ExecutionPlannerPolicyId,
                Fleet.DeadlockVictimPolicyId,
                Fleet.ExecutionPreparationFrontierPolicyId,
                _algorithmProfileId),
            Array.AsReadOnly(robots),
            new TaskRepositoryDispatchOptions(
                _dispatchOptions.MaxTasksPerRobot,
                _dispatchOptions.NoProgressTimeoutSeconds is { } timeout
                    && double.IsFinite(timeout)
                        ? timeout
                        : null,
                Array.AsReadOnly(
                    _dispatchOptions.StandbyCells?
                        .Select(cell => new TaskRepositoryCell(
                            cell.Row,
                            cell.Column))
                        .ToArray()
                    ?? Array.Empty<TaskRepositoryCell>()),
                _dispatchOptions.RelayAfterDrop),
            repositoryState,
            executionCheckpoint,
            executionCheckpointError);
    }

    /// <summary>把持久任务仓库恢复到当前空任务场景。</summary>
    public TaskRepositoryRestoreResult RestoreTaskRepository(
        TaskRepositoryDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        try
        {
            TaskRepositoryDocumentReader.Validate(document);
        }
        catch (Exception ex) when (
            ex is ArgumentException or InvalidDataException)
        {
            return TaskRepositoryRestoreResult.Reject(
                $"任务仓库校验失败：{ex.Message}");
        }

        if (!string.Equals(
                document.ScenarioId,
                Venue.Id,
                StringComparison.Ordinal))
        {
            return TaskRepositoryRestoreResult.Reject(
                $"场景不一致：文件 {document.ScenarioId}，当前 {Venue.Id}。");
        }

        if (document.MapRows != Map.Rows
            || document.MapColumns != Map.Columns
            || !string.Equals(
                document.MapFingerprint,
                _mapFingerprint,
                StringComparison.Ordinal)
            || Math.Abs(
                document.CellSizeMeters - Map.CellSizeMeters)
                > 1e-9
            || document.ObstacleCount != Map.ObstacleCount
            || document.WalkableCellCount
                != (Map.Rows * Map.Columns) - Map.ObstacleCount)
        {
            return TaskRepositoryRestoreResult.Reject(
                "地图规模、格尺寸或障碍摘要与当前场景不一致。");
        }

        if (document.TaskPolicies != _dispatcher.TaskPolicies)
        {
            return TaskRepositoryRestoreResult.Reject(
                "任务策略身份与当前场景不一致。");
        }

        var currentFleetPolicies =
            new TaskRepositoryFleetPolicyProfile(
                Fleet.PathPlannerId,
                Fleet.TrafficPolicyId,
                Fleet.TrafficSchedulerPolicyId,
                Fleet.ExecutionPlannerPolicyId,
                Fleet.DeadlockVictimPolicyId,
                Fleet.ExecutionPreparationFrontierPolicyId,
                _algorithmProfileId);
        if (document.FleetPolicies != currentFleetPolicies)
        {
            return TaskRepositoryRestoreResult.Reject(
                "路径、交通、执行或死锁策略身份与当前场景不一致。");
        }

        FleetSnapshot currentFleet = Fleet.GetSnapshot();
        Dictionary<string, RobotMotionConfigurationSnapshot> currentMotions =
            Fleet.CaptureRobotMotionConfigurations()
                .ToDictionary(
                    robot => robot.RobotId,
                    StringComparer.Ordinal);
        TaskRepositoryRobotConfiguration[] currentRobots = currentFleet.Robots
            .OrderBy(robot => robot.RobotId, StringComparer.Ordinal)
            .Select(robot =>
            {
                GridPosition cell = robot.ValidCell
                    ?? throw new InvalidOperationException(
                        $"机器人 {robot.RobotId} 的位姿不能映射到有效地图格。");
                RobotMotionConfigurationSnapshot motion =
                    currentMotions[robot.RobotId];
                return new TaskRepositoryRobotConfiguration(
                    robot.RobotId,
                    new TaskRepositoryPose(
                        robot.Pose.XMeters,
                        robot.Pose.YMeters,
                        robot.Pose.ThetaRadians),
                    new TaskRepositoryCell(cell.Row, cell.Column),
                    motion.MaxSpeedMps,
                    motion.AccelerationMps2,
                    motion.AngularSpeedDegPerSec);
            })
            .ToArray();
        if (currentRobots.Length != document.Robots.Count
            || currentRobots
                .Zip(document.Robots)
                .Any(pair => pair.First != pair.Second))
        {
            return TaskRepositoryRestoreResult.Reject(
                "机器人编号或运动配置与当前场景不一致。");
        }

        double? currentTimeout =
            _dispatchOptions.NoProgressTimeoutSeconds is { } timeout
                && double.IsFinite(timeout)
                    ? timeout
                    : null;
        GridPosition[] currentStandbyCells =
            _dispatchOptions.StandbyCells?.ToArray()
            ?? Array.Empty<GridPosition>();
        if (document.DispatchOptions.MaxTasksPerRobot
                != _dispatchOptions.MaxTasksPerRobot
            || document.DispatchOptions.NoProgressTimeoutSeconds
                != currentTimeout
            || document.DispatchOptions.RelayAfterDrop
                != _dispatchOptions.RelayAfterDrop
            || document.DispatchOptions.EnableIdleEvacuation
                != _dispatchOptions.EnableIdleEvacuation
            || document.DispatchOptions.IdleEvacuationDelayTicks
                != _dispatchOptions.IdleEvacuationDelayTicks
            || document.DispatchOptions.IdleEvacuationBufferRadiusCells
                != _dispatchOptions.IdleEvacuationBufferRadiusCells
            || document.DispatchOptions.StandbyCells.Count
                != currentStandbyCells.Length
            || document.DispatchOptions.StandbyCells
                .Zip(currentStandbyCells)
                .Any(pair =>
                    pair.First.Row != pair.Second.Row
                    || pair.First.Column != pair.Second.Column))
        {
            return TaskRepositoryRestoreResult.Reject(
                "任务调度参数或待命格与当前场景不一致。");
        }

        double expectedSeconds =
            document.TickCount * Fleet.StepSeconds;
        if (!double.IsFinite(expectedSeconds)
            || Math.Abs(
                expectedSeconds - document.SimulatedSeconds)
                > 1e-6)
        {
            return TaskRepositoryRestoreResult.Reject(
                "任务仓库 tick 与仿真时间不符合当前固定步长。");
        }

        try
        {
            _dispatcher.RestoreTaskRepositoryState(
                document.State,
                document.TickCount,
                document.SimulatedSeconds);
            if (document.ExecutionCheckpoint is not null)
            {
                Fleet.RestoreExecutionCheckpoint(
                    document.ExecutionCheckpoint.RestoreRuntime());
            }

            return TaskRepositoryRestoreResult.Accepted;
        }
        catch (Exception ex) when (
            ex is ArgumentException
                or InvalidOperationException
                or IOException)
        {
            return TaskRepositoryRestoreResult.Reject(
                $"任务仓库恢复失败：{ex.Message}");
        }
    }

    private static string NormalizeCheckpointError(string message)
    {
        var builder = new System.Text.StringBuilder(
            Math.Min(message.Length, 4_096));
        foreach (char character in message)
        {
            if (builder.Length == 4_095)
            {
                builder.Append('…');
                break;
            }

            builder.Append(char.IsControl(character) ? ' ' : character);
        }

        string normalized = builder.ToString().Trim();
        return normalized.Length == 0
            ? "该现场不是可安全序列化的执行检查点。"
            : normalized;
    }

    private bool ExecutionCheckpointMatchesTaskState(
        FleetExecutionCheckpoint checkpoint,
        TaskRepositoryState repositoryState)
    {
        var expectedGoals =
            new Dictionary<string, GridPosition?>(StringComparer.Ordinal);
        var dwellCells =
            new Dictionary<string, GridPosition>(StringComparer.Ordinal);
        var emergencyHeld = repositoryState.EmergencyHeldRobotIds
            .ToHashSet(StringComparer.Ordinal);
        foreach (SortingTask task in _dispatcher.Tasks)
        {
            if (task.AssignedRobotId is not { } robotId)
            {
                continue;
            }

            if (task.State == TaskState.Assigned)
            {
                return false;
            }

            if (task.State is TaskState.Picking or TaskState.Dropping)
            {
                if (ExpectedBindingGoal(task) is not { } dwellCell)
                {
                    return false;
                }

                dwellCells[robotId] = dwellCell;
            }

            expectedGoals[robotId] =
                emergencyHeld.Contains(robotId)
                    ? null
                    : ExpectedBindingGoal(task);
        }

        foreach (RobotExecutionCheckpoint robot in checkpoint.Robots)
        {
            GridPosition? expected = expectedGoals.TryGetValue(
                robot.RobotId,
                out GridPosition? goal)
                ? goal
                : null;
            if (robot.Execution.GoalCell != expected)
            {
                return false;
            }

            if (dwellCells.TryGetValue(
                    robot.RobotId,
                    out GridPosition dwellCell)
                && (robot.CurrentCell != dwellCell
                    || robot.DispatchState != DispatchState.Arrived
                    || robot.Execution.LastOutcome is not
                    {
                        Kind: PathExecutionOutcomeKind.Arrived,
                        Cell: { } outcomeCell,
                    }
                    || outcomeCell != dwellCell
                    || robot.Physical is not
                    {
                        ActiveMotion: ActiveMotion.None,
                        HasPendingCommand: false,
                    }))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>采集 TASK 绑定只读投影，供 SIM 不变量监督消费。</summary>
    public IReadOnlyList<SimulationTaskBindingSnapshot> CaptureTaskBindings() =>
        Array.AsReadOnly(_dispatcher.Tasks
            .OrderBy(task => task.TaskId, StringComparer.Ordinal)
            .Select(task => new SimulationTaskBindingSnapshot(
                task.TaskId,
                task.State.ToString(),
                task.IsTerminal,
                task.AssignedRobotId,
                ExpectedBindingGoal(task)))
            .ToArray());

    private GridPosition? ExpectedBindingGoal(SortingTask task)
    {
        return task.State switch
        {
            TaskState.ToPickup or TaskState.Picking =>
                ResolveServiceCell(task.PickupStationId),
            TaskState.ToDrop or TaskState.Dropping =>
                ResolveServiceCell(task.DropStationId),
            TaskState.Returning => task.ReturnCell,
            _ => null,
        };
    }

    private GridPosition? ResolveServiceCell(string stationId)
    {
        Station? station = Stations.FindById(stationId);
        return station is null
            ? null
            : StationServiceCell.Resolve(Map, station);
    }

    /// <summary>采集 TASK 有界事件轨迹的只读投影，供 SIM 不变量监督消费。</summary>
    public IReadOnlyList<SimulationTaskEventSnapshot> CaptureTaskEvents() =>
        Array.AsReadOnly(_dispatcher.GetTaskEvents()
            .Select(taskEvent => new SimulationTaskEventSnapshot(
                taskEvent.Sequence,
                taskEvent.TickCount,
                taskEvent.SimulatedSeconds,
                taskEvent.TaskId,
                taskEvent.ToState?.ToString(),
                taskEvent.ToState is
                    TaskState.Completed or
                    TaskState.Failed or
                    TaskState.Cancelled,
                taskEvent.DropCompletedSeconds,
                taskEvent.Code,
                taskEvent.Detail))
            .ToArray());

    /// <summary>
    /// 把一台车加入车队：自动分配下一个可用编号，并在空闲待命格（无空位时退到全图空可通行格）上放下。
    /// </summary>
    /// <returns>新车的机器人编号。</returns>
    /// <remarks>
    /// <para>
    /// 起始格选择必须避开占用表。旧实现用 <c>index % length</c> 取待命格，
    /// 车数超过待命格数时直接撞格，而 <see cref="FleetSimulation.AddRobot"/> 会抛异常，
    /// 报错信息却是「起始格已被占用」——与真正的起因（待命格不够）脱节。
    /// </para>
    /// <para>
    /// 空位搜索顺序：待命格（充电位）→ 其余可通行格。优先待命格是为了让新车回流的默认位置合理；
    /// 待命格全满时允许占用普通通道格，否则「加第 5 台车」在只有 4 个充电位的场地上永远失败。
    /// </para>
    /// </remarks>
    public bool TryAddRobot(out string? robotId, out string? failureReason)
    {
        GridPosition? startCell = FindFreeStartCell();
        if (startCell is not { } cell)
        {
            robotId = null;
            failureReason = "场地已无可用的空闲格，无法再加入车辆。";
            return false;
        }

        robotId = NextRobotId();
        WorldPosition center = Map.GetCellCenter(cell);

        var robot = new AgvRobot(
            robotId,
            new Pose2D(center.XMeters, center.YMeters, 0.0),
            RobotDefaults.MaxSpeedMps,
            AccelerationMps2,
            _angularSpeedDegPerSec);

        try
        {
            Fleet.AddRobot(robot);
        }
        catch (Exception ex) when (
            ex is ArgumentException or InvalidOperationException)
        {
            robotId = null;
            failureReason = $"机器人加入车队失败：{ex.Message}";
            return false;
        }

        failureReason = null;
        return true;
    }

    /// <summary>兼容直接调用者：失败时抛异常，界面应使用 <see cref="TryAddRobot"/>。</summary>
    public string AddRobot()
    {
        if (!TryAddRobot(out string? robotId, out string? failureReason))
        {
            throw new InvalidOperationException(failureReason);
        }

        return robotId!;
    }

    /// <summary>下一个可用机器人编号。已占用编号不重复使用，避免界面上的历史引用指向新车。</summary>
    private string NextRobotId()
    {
        var used = new HashSet<string>(
            Fleet.CaptureRobotIds(),
            StringComparer.Ordinal);

        for (int i = 1; ; i++)
        {
            string candidate = $"R{i:00}";
            if (!used.Contains(candidate))
            {
                return candidate;
            }
        }
    }

    /// <summary>
    /// 找一个没被任何机器人占用的可通行格。待命格优先，其次按「到最近待命格的距离」由近及远。
    /// </summary>
    /// <remarks>
    /// <para>
    /// **不能按 (0,0) 起逐行扫描**：车数超过待命格数时（默认 20 台而充电位只有 4 个），
    /// 逐行扫描会把 15 台车整整齐齐码在左上角，既不真实也挡住上料口。
    /// 按距离排序后，多出来的车会自然围着待命区散开，视觉与业务都合理。
    /// </para>
    /// <para>
    /// 距离用曼哈顿距离而不是直线距离：网格上两者的排序差异很小，
    /// 而曼哈顿距离不需要开平方，标量开销更低。
    /// </para>
    /// </remarks>
    private GridPosition? FindFreeStartCell()
    {
        foreach (GridPosition cell in _standbyCells)
        {
            if (Map.IsWalkable(cell) && !Fleet.IsCellOccupied(cell))
            {
                return cell;
            }
        }

        // 待命格全满：按到最近待命格的曼哈顿距离由近及远挑第一个空格。
        // 待命格本身可能全部被占，此时它们仍是合理的「几何中心」参照点。
        GridPosition? best = null;
        long bestDistance = long.MaxValue;

        for (int row = 0; row < Map.Rows; row++)
        {
            for (int column = 0; column < Map.Columns; column++)
            {
                var cell = new GridPosition(row, column);

                if (!Map.IsWalkable(cell) || Fleet.IsCellOccupied(cell))
                {
                    continue;
                }

                long distance = MinManhattanToStandby(cell);
                if (distance >= bestDistance)
                {
                    continue;
                }

                bestDistance = distance;
                best = cell;
            }
        }

        return best;
    }

    /// <summary>到最近的待命格的曼哈顿距离。待命格为空时退化为到地图中心。</summary>
    private long MinManhattanToStandby(GridPosition cell)
    {
        if (_standbyCells.Length == 0)
        {
            return
                Math.Abs((long)cell.Row - (Map.Rows / 2)) +
                Math.Abs((long)cell.Column - (Map.Columns / 2));
        }

        long best = long.MaxValue;

        foreach (GridPosition standby in _standbyCells)
        {
            long distance =
                Math.Abs((long)cell.Row - standby.Row) +
                Math.Abs((long)cell.Column - standby.Column);
            if (distance < best)
            {
                best = distance;
            }
        }

        return best;
    }

    /// <summary>
    /// 按工作带分层抽取初始格，避免所有机器人围绕少数待命格聚集。
    /// </summary>
    /// <remarks>
    /// 站点服务格和站点队列格不参与投放，防止开局车辆占住业务服务位置。
    /// 同一工作带内使用固定种子洗牌；机器人再在多组之间轮转选取，
    /// 因此纯随机偶然形成的局部扎堆不会决定整批初始布局。
    /// </remarks>
    private GridPosition[] CreateStratifiedInitialCells(
        int robotCount,
        int seed)
    {
        var reserved = new HashSet<GridPosition>();
        foreach (Station station in Stations.Stations)
        {
            reserved.Add(StationServiceCell.Resolve(Map, station));
            foreach (GridPosition queueCell in
                     Stations.GetQueueCells(station.Id))
            {
                reserved.Add(queueCell);
            }
        }

        GridPosition reachableOrigin = Stations.Stations
            .Select(station =>
                StationServiceCell.Resolve(Map, station))
            .First();
        HashSet<GridPosition> reachable =
            CaptureReachableCells(reachableOrigin);
        var remaining = new HashSet<GridPosition>();
        for (int row = 0; row < Map.Rows; row++)
        {
            for (int column = 0; column < Map.Columns; column++)
            {
                var cell = new GridPosition(row, column);
                if (reachable.Contains(cell)
                    && !reserved.Contains(cell))
                {
                    remaining.Add(cell);
                }
            }
        }

        if (remaining.Count < robotCount)
        {
            throw new InvalidOperationException(
                $"场地只有 {remaining.Count} 个非站点可通行格，"
                + $"无法按分层方式安置 {robotCount} 台车。");
        }

        var groups = new List<List<GridPosition>>();
        foreach (ZoneRect workArea in Venue.Lanes)
        {
            List<GridPosition> group = workArea
                .Expand()
                .Where(remaining.Contains)
                .Distinct()
                .OrderBy(cell => cell.Row)
                .ThenBy(cell => cell.Column)
                .ToList();
            if (group.Count == 0)
            {
                continue;
            }

            groups.Add(group);
            remaining.ExceptWith(group);
        }

        if (remaining.Count > 0)
        {
            groups.Add(remaining
                .OrderBy(cell => cell.Row)
                .ThenBy(cell => cell.Column)
                .ToList());
        }

        if (groups.Count == 0)
        {
            throw new InvalidOperationException(
                "场地没有可用的机器人初始投放工作区。");
        }

        var random = new Random(seed);
        foreach (List<GridPosition> group in groups)
        {
            for (int index = group.Count - 1; index > 0; index--)
            {
                int swapIndex = random.Next(index + 1);
                (group[index], group[swapIndex]) =
                    (group[swapIndex], group[index]);
            }
        }

        var result = new List<GridPosition>(robotCount);
        while (result.Count < robotCount)
        {
            bool added = false;
            foreach (List<GridPosition> group in groups)
            {
                if (group.Count == 0)
                {
                    continue;
                }

                result.Add(group[^1]);
                group.RemoveAt(group.Count - 1);
                added = true;
                if (result.Count == robotCount)
                {
                    break;
                }
            }

            if (!added)
            {
                break;
            }
        }

        if (result.Count != robotCount)
        {
            throw new InvalidOperationException(
                $"分层初始投放只生成 {result.Count} 个位置，"
                + $"少于所需 {robotCount} 个。");
        }

        return result.ToArray();
    }

    private HashSet<GridPosition> CaptureReachableCells(
        GridPosition origin)
    {
        var visited = new HashSet<GridPosition> { origin };
        var pending = new Queue<GridPosition>();
        pending.Enqueue(origin);
        while (pending.Count > 0)
        {
            GridPosition current = pending.Dequeue();
            foreach (GridPosition next in new[]
                     {
                         new GridPosition(
                             current.Row - 1,
                             current.Column),
                         new GridPosition(
                             current.Row,
                             current.Column + 1),
                         new GridPosition(
                             current.Row + 1,
                             current.Column),
                         new GridPosition(
                             current.Row,
                             current.Column - 1),
                     })
            {
                if (Map.IsWalkable(next) && visited.Add(next))
                {
                    pending.Enqueue(next);
                }
            }
        }

        return visited;
    }

    /// <summary>
    /// 车间初始位置：取各待命格。多台车各占一格，不会开局就叠在一起。
    /// </summary>
    /// <remarks>
    /// 车数超过待命格数时不能再用取模——那样两台车会拿到同一格，<see cref="FleetSimulation.AddRobot"/>
    /// 现在会直接抛异常。改为「按顺序取空闲待命格，取完退到全图空可通行格」。
    /// </remarks>
    private GridPosition StartCellFor(int index)
    {
        if (index < _standbyCells.Length && !Fleet.IsCellOccupied(_standbyCells[index]))
        {
            return _standbyCells[index];
        }

        return FindFreeStartCell()
            ?? throw new InvalidOperationException($"场地已无空闲格可安置第 {index + 1} 台车。");
    }

    private void AdmitRobots(
        int robotCount,
        double accelerationMps2,
        double angularSpeedDegPerSec,
        IReadOnlyList<RobotPlacement>? robotPlacements,
        InitialRobotPlacementOptions initialPlacementOptions)
    {
        if (robotPlacements is not null)
        {
            if (robotPlacements.Count != robotCount
                || robotPlacements.Any(placement => placement is null))
            {
                throw new ArgumentException(
                    "机器人初始位置数量必须与车辆数一致且不得包含 null。",
                    nameof(robotPlacements));
            }

            RobotPlacement first = robotPlacements[0];
            if (robotPlacements.Any(placement =>
                    placement.MaxSpeedMps != first.MaxSpeedMps
                    || placement.AccelerationMps2
                        != first.AccelerationMps2
                    || placement.AngularSpeedDegPerSec
                        != first.AngularSpeedDegPerSec))
            {
                throw new ArgumentException(
                    "当前场景要求全部机器人使用相同运动参数。",
                    nameof(robotPlacements));
            }

            _maxSpeedMps = first.MaxSpeedMps;
            _angularSpeedDegPerSec = first.AngularSpeedDegPerSec;
            AccelerationMps2 = first.AccelerationMps2;
            foreach (RobotPlacement placement in robotPlacements)
            {
                var robot = new AgvRobot(
                    placement.RobotId,
                    placement.Pose,
                    placement.MaxSpeedMps,
                    placement.AccelerationMps2,
                    placement.AngularSpeedDegPerSec);
                Fleet.AddRobot(robot);
            }

            return;
        }

        AccelerationMps2 = accelerationMps2;
        IReadOnlyList<GridPosition>? stratifiedCells =
            initialPlacementOptions.Mode
                == InitialRobotPlacementMode.StratifiedByWorkArea
            ? CreateStratifiedInitialCells(
                robotCount,
                initialPlacementOptions.Seed!.Value)
            : null;

        for (int i = 0; i < robotCount; i++)
        {
            GridPosition startCell = stratifiedCells?[i]
                ?? StartCellFor(i);
            WorldPosition center = Map.GetCellCenter(startCell);

            // 朝向取正东（θ=0），与地图 +X 一致，开局不需要先转 90°。
            var robot = new AgvRobot(
                $"R{i + 1:00}",
                new Pose2D(center.XMeters, center.YMeters, 0.0),
                RobotDefaults.MaxSpeedMps,
                accelerationMps2,
                angularSpeedDegPerSec);

            Fleet.AddRobot(robot);
        }
    }

    /// <summary>
    /// 推进一帧：先让引擎走一步，再把新快照交给调度器推进任务与补单。
    /// </summary>
    /// <remarks>
    /// 顺序不能反：调度器要做的事是「看机器人现在在哪，然后决定下一步去哪」。
    /// 若先调调度器，它读到的是上一帧的位置，任务状态与实际位置会错开一帧，
    /// 表现为「任务说已到站，但车还在半路」。
    /// </remarks>
    public void Step()
    {
        Fleet.Step();
        FleetSnapshot snapshot = Fleet.GetSnapshot();
        GuardDynamicTrafficBatch(snapshot);
        AdvanceBusiness(
            snapshot,
            RobotDefaults.SimulationStepSeconds);
    }

    internal bool GuardDynamicTrafficBatch(FleetSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (DynamicTrafficBatchPolicy?.IsEnabled != true
            && CompositeDynamicTrafficBatchPolicy?.IsEnabled != true)
        {
            return false;
        }
        InvariantViolation? violation =
            _dynamicTrafficBatchInvariantSupervisor
                .Check(snapshot)
                .FirstOrDefault();
        if (violation is null)
        {
            return false;
        }
        string reason = $"gray-auto-rollback:{violation.Code}";
        return DynamicTrafficBatchPolicy?.TryDisableForRollback(reason)
            ?? CompositeDynamicTrafficBatchPolicy?
                .TryDisableForRollback(reason)
            ?? false;
    }

    /// <summary>
    /// 在车队已经推进后推进自动补单与任务调度。仅供场景宿主或直接测试调用。
    /// </summary>
    public void AdvanceBusiness(FleetSnapshot snapshot) =>
        AdvanceBusiness(
            snapshot,
            RobotDefaults.SimulationStepSeconds);

    /// <summary>
    /// 按本批实际推进的仿真时长推进自动补单与任务调度。
    /// </summary>
    public void AdvanceBusiness(
        FleetSnapshot snapshot,
        double deltaSeconds)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (!double.IsFinite(deltaSeconds) ||
            deltaSeconds < 0.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(deltaSeconds),
                deltaSeconds,
                "业务推进时长必须是有限非负数。");
        }

        if (AutoIssueEnabled)
        {
            TryIssueTask(snapshot, snapshot.SimulatedSeconds);
        }

        if (deltaSeconds == 0.0)
        {
            return;
        }

        _dispatcher.Step(
            snapshot.Robots,
            deltaSeconds,
            snapshot.SimulatedSeconds);
        ObserveRealtimeEta();
    }

    private void ObserveRealtimeEta()
    {
        var phases = new Dictionary<string, string>(
            StringComparer.Ordinal);
        foreach (SortingTask task in _dispatcher.Tasks)
        {
            if (!task.IsTerminal &&
                task.AssignedRobotId is { } robotId)
            {
                phases[robotId] = task.State.ToString();
            }
        }

        RealtimeEtaShadow.Observe(
            Fleet.CaptureArrivalPredictionContexts(),
            Fleet.CurrentTrafficRevision,
            Fleet.CurrentPlanRevision,
            phases);
    }

    /// <summary>采集当前场景的完整不可变投影。必须在场景所有者线程调用。</summary>
    public SortingRuntimeSnapshot CaptureRuntimeSnapshot(long version) =>
        SortingRuntimeSnapshot.Capture(
            version,
            Fleet,
            _dispatcher,
            AutoIssueEnabled,
            CaptureExecutionProfile(),
            TimeWindowLeaseScheduler,
            FixedLaneExemptionScheduler);

    /// <summary>采集当前实际生效的配置，供实验记录与后续实验比较使用。</summary>
    private ExperimentExecutionProfile CaptureExecutionProfile()
    {
        var mapSummary = new ExperimentMapSummary(
            Map.Rows,
            Map.Columns,
            Map.CellSizeMeters,
            Map.ObstacleCount,
            (Map.Rows * Map.Columns) - Map.ObstacleCount,
            Stations.Count,
            Zones.Count);

        int[] pickupCapacities = Stations.GetByKind(StationKind.Pickup)
            .Select(station => station.ServiceCapacity)
            .ToArray();
        int[] pickupQueueCellCounts = Stations.GetByKind(StationKind.Pickup)
            .Select(station => Stations.GetQueueCells(station.Id).Count)
            .ToArray();
        int[] dropCapacities = Stations.GetByKind(StationKind.Drop)
            .Select(station => station.ServiceCapacity)
            .ToArray();
        int[] dropQueueCellCounts = Stations.GetByKind(StationKind.Drop)
            .Select(station => Stations.GetQueueCells(station.Id).Count)
            .ToArray();
        var taskProfile = new ExperimentTaskProfile(
            _dispatchOptions.MaxTasksPerRobot,
            _dispatchOptions.NoProgressTimeoutSeconds is { } timeout && double.IsFinite(timeout)
                ? timeout
                : null,
            _standbyCells.Length,
            _dispatchOptions.RelayAfterDrop,
            AutoIssueEnabled,
            pickupCapacities.Length == 0 ? null : pickupCapacities.Min(),
            pickupCapacities.Length == 0 ? null : pickupCapacities.Max(),
            pickupQueueCellCounts.Length == 0
                ? null
                : pickupQueueCellCounts.Min(),
            pickupQueueCellCounts.Length == 0
                ? null
                : pickupQueueCellCounts.Max(),
            MinimumDropServiceCapacity:
                dropCapacities.Length == 0 ? null : dropCapacities.Min(),
            MaximumDropServiceCapacity:
                dropCapacities.Length == 0 ? null : dropCapacities.Max(),
            MinimumDropQueueCellCount:
                dropQueueCellCounts.Length == 0
                    ? null
                    : dropQueueCellCounts.Min(),
            MaximumDropQueueCellCount:
                dropQueueCellCounts.Length == 0
                    ? null
                    : dropQueueCellCounts.Max(),
            InitialRobotPlacementPolicy:
                _initialPlacementOptions.PolicyId,
            InitialRobotPlacementSeed:
                _initialPlacementOptions.Seed,
            MaxOpenTasks:
                MaxOpenTasksFor(Fleet.RobotCount),
            TaskQueueDepthPerRobot:
                _taskQueueDepthPerRobot,
            IdleEvacuationEnabled:
                _dispatchOptions.EnableIdleEvacuation,
            IdleEvacuationDelayTicks:
                _dispatchOptions.IdleEvacuationDelayTicks,
            IdleEvacuationBufferRadiusCells:
                _dispatchOptions.IdleEvacuationBufferRadiusCells,
            RealtimeEtaShadow:
                RealtimeEtaShadow.Options,
            TimeWindowLeaseEnabled:
                TimeWindowLeaseScheduler is not null,
            TimeWindowLease:
                TimeWindowLeaseScheduler?.Options);
        TaskPolicyProfile taskPolicies = CaptureTaskPolicyProfile();

        return new ExperimentExecutionProfile(
            Venue.Id,
            Venue.Name,
            Venue.GenerationSeed,
            mapSummary,
            GridMapFingerprint.Algorithm,
            _mapFingerprint,
            Fleet.RobotCount,
            Fleet.PathPlannerId,
            Fleet.TrafficPolicyId,
            _algorithmProfileId,
            Fleet.Tuning,
            taskProfile,
            taskPolicies,
            _maxSpeedMps,
            AccelerationMps2,
            _angularSpeedDegPerSec,
            ExecutionPlanner: Fleet.ExecutionPlannerPolicyId,
            DeadlockVictimPolicy: Fleet.DeadlockVictimPolicyId,
            ExecutionPreparationFrontierPolicy:
                Fleet.ExecutionPreparationFrontierPolicyId,
            MapFamilyId: Venue.MapFamilyId,
            MapFamilyName: Venue.MapFamilyName,
            MapVariantLabel: Venue.MapVariantLabel,
            MapVariantNumber: Venue.MapVariantNumber,
            SourceMapVariantId: Venue.SourceVariantId,
            FleetScaleStrategyPresetId:
                FleetScaleStrategyPresetId,
            TrafficLayoutFingerprint:
                Fleet.TrafficLayoutFingerprint);
    }

    private TaskPolicyProfile CaptureTaskPolicyProfile() =>
        _dispatcher.TaskPolicies;

    /// <summary>
    /// 按固定间隔补单：轮流配对（上料 Pi → 格口 Dj），不随机。
    /// </summary>
    /// <remarks>
    /// 用轮转而不用随机：演示要可复现，同一时刻按同一按钮必须得到同一组任务。
    /// 配对时错开序号，使路线交叉而不是全平行——平行路线永远不会产生拥堵，
    /// 交通管控是否起作用就看不出来。
    /// </remarks>
    private void TryIssueTask(FleetSnapshot snapshot, double nowSeconds)
    {
        if (nowSeconds + 1e-9 < _nextIssueSeconds)
        {
            return;
        }

        _nextIssueSeconds = nowSeconds + TaskIssueIntervalSeconds;

        int openTasks = 0;
        foreach (var task in _dispatcher.Tasks)
        {
            if (!task.IsTerminal)
            {
                openTasks++;
            }
        }

        // 按缺口补齐到队列深度，与「现在有几台车空着」无关。
        //
        // 早前每轮固定 1 单（间隔 6 秒），第 20 台车要等到第 114 秒才有活；
        // 后来又改成「补到空闲车数」，仍留下一个稳态缺口：车全在忙时补单量为 0，
        // 于是任何一台卸完货那一刻队列都是空的，只能空驶回待命格。
        // 现在按「车辆数 × 队列深度」补，保证卸货完成时队列里一定有候选可接力。
        int issueCount = Math.Max(
            MaxOpenTasksFor(snapshot.Robots.Count) - openTasks,
            0);
        for (int i = 0; i < issueCount; i++)
        {
            if (!TryIssueNextTask(nowSeconds))
            {
                break;
            }
        }
    }

    /// <summary>
    /// 未完成任务数的实际上限：至少 <see cref="MaxOpenTasks"/>，且不低于「车辆数 × 队列深度」。
    /// </summary>
    /// <remarks>
    /// 上限的意义是「别让队列无限增长」，而不是「限制有多少车能干活」。
    /// 下限保证小车队不会让队列无限堆积，上限保证大车队每台车都有备选单可接。
    /// 全局交通调度器不改变该补单口径；实验只能通过显式
    /// <c>maxOpenTasks</c> 参数施加任务背压。
    /// </remarks>
    private int MaxOpenTasksFor(int robotCount) =>
        _maxOpenTasksOverride
        ?? Math.Max(
            MaxOpenTasks,
            robotCount * _taskQueueDepthPerRobot);

    /// <summary>
    /// 补一单；站点表为空等构造性错误时返回 false 而不是抛出，避免打断仿真帧。
    /// </summary>
    private bool TryIssueNextTask(double nowSeconds)
    {
        return _commands.TryIssueTask(nowSeconds, out _).IsAccepted;
    }

    /// <summary>人工补一单，返回受理结果与创建出的任务编号。</summary>
    public SortingCommandResult TryIssueManualTask(out string? taskId) =>
        _commands.TryIssueTask(Fleet.GetSnapshot().SimulatedSeconds, out taskId);

    /// <summary>按外部指定的上料站/格口创建任务；不改变外部系统的身份与幂等语义。</summary>
    public SortingCommandResult TryIssueTask(
        string pickupStationId,
        string dropStationId,
        out string? taskId)
    {
        taskId = null;
        Station? pickup = Stations.FindById(pickupStationId);
        Station? drop = Stations.FindById(dropStationId);
        if (pickup?.Kind != StationKind.Pickup || drop?.Kind != StationKind.Drop)
        {
            return SortingCommandResult.Reject(
                SortingCommandFailure.MissingStations,
                "上料站或卸货站不存在或类型不符。");
        }

        double nowSeconds = Fleet.GetSnapshot().SimulatedSeconds;
        if (!double.IsFinite(nowSeconds) || nowSeconds < 0.0)
        {
            return SortingCommandResult.Reject(
                SortingCommandFailure.InvalidParameter,
                $"任务创建时刻必须是非负有限数，当前值为 {nowSeconds}。");
        }

        try
        {
            taskId = _dispatcher.CreateTask(
                pickup.Id,
                drop.Id,
                nowSeconds).TaskId;
            return SortingCommandResult.Accepted;
        }
        catch (Exception ex) when (
            ex is ArgumentException or InvalidOperationException)
        {
            taskId = null;
            return SortingCommandResult.Reject(
                SortingCommandFailure.Rejected,
                $"任务创建失败：{ex.Message}");
        }
    }

    /// <summary>兼容直接调用者：失败时抛异常，界面应使用 <see cref="TryIssueManualTask"/>。</summary>
    public string IssueManualTask()
    {
        SortingCommandResult result = TryIssueManualTask(out string? taskId);
        if (!result.IsAccepted)
        {
            throw new InvalidOperationException(result.Reason);
        }

        return taskId!;
    }

    /// <summary>
    /// 查这台车手上是否有未终结的任务。权威判定规则位于 <see cref="ManualTakeoverPolicy"/>。
    /// </summary>
    /// <param name="robotId">机器人编号。</param>
    /// <param name="activeTask">找到的非终态任务；没有时为 null。</param>
    /// <param name="reason">拒绝人工接管时给人看的一句话，形如「T0003 去卸货」；没有任务时为 null。</param>
    /// <returns>确实持有未终结任务返回 true。</returns>
    /// <remarks>
    /// <para>
    /// **为什么需要这条判定**：手动转向、手动前进、人工直连都会清掉 Fleet 的目标与路径
    ///（见 <c>FleetSimulation.ClearPlanForManualTakeover</c>），但任务层仍认为这台车在执行任务。
    /// 结果是任务停在原地等无进展超时，操作者只看到「车不动了，任务也没失败」。
    /// </para>
    /// <para>
    /// 判据是「任务未终结且绑定这台车」，与调度器的「空闲且不持有任务才可分配」是同一口径的两面。
    /// 取消任务会立刻让本查询返回 false，因此「先取消任务、再人工接管」这条路径天然成立。
    /// </para>
    /// </remarks>
    public bool TryFindActiveTaskForRobot(
        string robotId,
        out SortingTask? activeTask,
        out string? reason)
    {
        ManualTakeoverDecision decision =
            ManualTakeoverPolicy.Evaluate(robotId, _dispatcher.Tasks);
        if (decision.IsAllowed)
        {
            activeTask = null;
            reason = null;
            return false;
        }

        activeTask = _dispatcher.Tasks.First(task => task.TaskId == decision.BlockingTaskId);
        reason =
            $"{activeTask.TaskId} {DescribeTaskState(activeTask.State)}";
        return true;
    }

    private static string DescribeTaskState(TaskState state) => state switch
    {
        TaskState.Created => "待分配",
        TaskState.Assigned => "已分配",
        TaskState.ToPickup => "去上货",
        TaskState.Picking => "上货中",
        TaskState.ToDrop => "去卸货",
        TaskState.Dropping => "卸货中",
        TaskState.Completed => "已完成",
        TaskState.Failed => "已失败",
        TaskState.Cancelled => "已取消",
        TaskState.Returning => "回流中",
        TaskState.AwaitingReassignment => "等待改派",
        _ => state.ToString(),
    };

    /// <summary>查询指定机器人是否允许被人工接管。</summary>
    public ManualTakeoverDecision EvaluateManualTakeover(string robotId) =>
        _manualControl.EvaluateManualTakeover(robotId);

    /// <summary>设置人工路径目标；任务车在命令进入 Fleet 前被拒绝。</summary>
    public bool TrySetManualGoal(
        string robotId,
        GridPosition goal,
        out ManualTakeoverDecision takeover)
    {
        return _manualControl.TrySetManualGoal(robotId, goal, out takeover);
    }

    /// <summary>执行 VIEW 形成的带模式目的地命令。</summary>
    public ManualDestinationCommandResult TryApplyManualDestinationCommand(
        SetManualDestinationCommand command) =>
        _manualControl.TryApply(command);

    /// <summary>启动人工直连；任务车在命令进入 Fleet 前被拒绝。</summary>
    public bool TryStartManualDirectMove(
        string robotId,
        GridPosition targetCell,
        out ManualTakeoverDecision takeover,
        out string? blockedReason)
    {
        return _manualControl.TryStartManualDirectMove(
            robotId,
            targetCell,
            out takeover,
            out blockedReason);
    }

    /// <summary>下发人工硬件指令；任务车在命令进入 Fleet 前被拒绝。</summary>
    public bool TryPutManualCommand(
        string robotId,
        RobotCommand command,
        out ManualTakeoverDecision takeover,
        out string? blockingRobotId)
    {
        return _manualControl.TryPutManualCommand(
            robotId,
            command,
            out takeover,
            out blockingRobotId);
    }

    /// <summary>执行 Move/Turn 并返回稳定结果。</summary>
    public ManualCommandExecutionResult TryPutManualCommandDetailed(
        string robotId,
        RobotCommand command,
        out ManualTakeoverDecision takeover)
    {
        return _manualControl.TryPutManualCommand(
            robotId,
            command,
            out takeover);
    }

    /// <summary>启动人工前进；任务车在命令进入 Fleet 前被拒绝。</summary>
    public bool TryPutManualForwardRun(
        string robotId,
        double maxDistanceMeters,
        out ManualTakeoverDecision takeover,
        out double grantedMeters)
    {
        return _manualControl.TryPutManualForwardRun(
            robotId,
            maxDistanceMeters,
            out takeover,
            out grantedMeters);
    }

    /// <summary>手动前进并返回稳定结果。</summary>
    public ManualForwardRunExecutionResult TryPutManualForwardRunDetailed(
        string robotId,
        double maxDistanceMeters,
        out ManualTakeoverDecision takeover)
    {
        return _manualControl.TryPutManualForwardRun(
            robotId,
            maxDistanceMeters,
            out takeover);
    }

    /// <summary>开始真实键盘长按前进并返回稳定结果。</summary>
    public ManualCommandExecutionResult TryBeginManualForwardHoldDetailed(
        string robotId,
        out ManualTakeoverDecision takeover)
    {
        return _manualControl.TryBeginManualForwardHold(
            robotId,
            out takeover);
    }

    /// <summary>启动持续人工转向；任务车在命令进入 Fleet 前被拒绝。</summary>
    public bool TryBeginManualTurn(
        string robotId,
        int direction,
        out ManualTakeoverDecision takeover)
    {
        return _manualControl.TryBeginManualTurn(robotId, direction, out takeover);
    }

    /// <summary>启动持续转向并返回稳定结果。</summary>
    public ManualCommandExecutionResult TryBeginManualTurnDetailed(
        string robotId,
        int direction,
        out ManualTakeoverDecision takeover)
    {
        return _manualControl.TryBeginManualTurnDetailed(
            robotId,
            direction,
            out takeover);
    }

    /// <summary>结束持续转向并返回稳定结果。</summary>
    public ManualCommandExecutionResult TryEndManualTurnDetailed(
        string robotId,
        out double turnedDegrees)
    {
        return Fleet.TryEndManualTurn(robotId, out turnedDegrees);
    }

    /// <summary>输入模式切换时断开该机器人已承诺的手动动作。</summary>
    public void StopRobotForManualInputChange(string robotId)
    {
        Fleet.StopRobot(robotId);
    }

    /// <summary>为已开始的手动前进投递零值制动，并撤销前视续约。</summary>
    public bool RequestManualForwardBrake(string robotId) =>
        Fleet.RequestManualForwardBrake(robotId);

#if DEBUG
    /// <summary>仅用于 Debug 不变量故障烟测，令两台机器人共享跟踪位姿。</summary>
    public void CollapseTrackedPosesForDebug() =>
        Fleet.CollapseTrackedPosesForDebug();
#endif

    /// <summary>停止全部人工目的地；任一活动任务存在时整条命令被拒绝。</summary>
    public bool TryStopAllForManualTakeover(out ManualTakeoverDecision takeover)
    {
        return _manualControl.TryStopAll(out takeover);
    }

    /// <summary>消费 VIEW 形成的取消全部目的地命令。</summary>
    public bool TryStopAllForManualTakeover(
        CancelManualDestinationsCommand command,
        out ManualTakeoverDecision takeover)
    {
        return _manualControl.TryStopAll(command, out takeover);
    }

    /// <summary>取消任务并返回稳定结果；已终态或不存在时包含原因。</summary>
    public SortingCommandResult TryCancelTask(string taskId)
    {
        FleetSnapshot snapshot = Fleet.GetSnapshot();
        return _commands.TryCancelTask(
            taskId,
            snapshot.SimulatedSeconds,
            snapshot.Robots);
    }

    /// <summary>兼容布尔调用方。</summary>
    public bool CancelTask(string taskId) => TryCancelTask(taskId).IsAccepted;

    /// <summary>
    /// 移除一台机器人：先让调度器释放它手上的任务，再把它从车队中删掉。
    /// </summary>
    /// <returns>确实移除返回 true；编号不存在返回 false。</returns>
    /// <remarks>
    /// <para>
    /// **顺序不能反**：先删车再释放任务，调度器会拿着一个不存在的机器人编号去推进任务，
    /// 表现为那个任务永远停在「已派车」——既不会失败也不会重派。
    /// </para>
    /// <para>
    /// 直接移除正在执行任务的车，任务会被标为失败而不是静默丢弃：
    /// 产能统计要能看出「这一单是被人为撤车弄丢的」，而不是凭空少一单。
    /// </para>
    /// </remarks>
    public bool TryRemoveRobot(string robotId, out string? failureReason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);

        if (!Fleet.ContainsRobot(robotId))
        {
            failureReason = $"机器人 {robotId} 不存在。";
            return false;
        }

        FleetSnapshot snapshot = Fleet.GetSnapshot();
        bool hadAssignedTask = _dispatcher.HasAssignedTask(robotId);
        if (hadAssignedTask &&
            !_dispatcher.ReleaseRobotByForce(
                robotId,
                snapshot.SimulatedSeconds))
        {
            failureReason =
                $"机器人 {robotId} 的任务绑定无法安全释放，已取消撤车。";
            return false;
        }

        if (!_dispatcher.TryForgetUnassignedRobot(
                robotId,
                out failureReason))
        {
            return false;
        }

        bool removed = Fleet.RemoveRobot(robotId);
        failureReason = removed ? null : $"机器人 {robotId} 无法移除。";
        return removed;
    }

    /// <summary>兼容布尔调用方。</summary>
    public bool RemoveRobot(string robotId) =>
        TryRemoveRobot(robotId, out _);

    /// <summary>全部停车并清空目标。</summary>
    public void StopAll() => Fleet.StopAll();

    /// <summary>
    /// 单车急停或解除急停。急停期间该车不接新任务，已有任务暂停推进。
    /// </summary>
    public SortingCommandResult TrySetRobotEmergencyStopped(
        string robotId,
        bool stopped)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        if (!Fleet.ContainsRobot(robotId))
        {
            return SortingCommandResult.Reject(
                SortingCommandFailure.Rejected,
                $"机器人 {robotId} 不存在。");
        }

        if (!stopped)
        {
            return _dispatcher.TryReleaseRobotEmergencyHold(
                robotId,
                out string? releaseFailure)
                ? SortingCommandResult.Accepted
                : SortingCommandResult.Reject(
                    SortingCommandFailure.Rejected,
                    releaseFailure ?? "解除单车急停失败。");
        }

        _dispatcher.HoldRobotForEmergency(robotId);
        try
        {
            Fleet.StopRobot(robotId);
            return SortingCommandResult.Accepted;
        }
        catch (Exception ex) when (
            ex is ArgumentException or InvalidOperationException)
        {
            _dispatcher.ClearRobotEmergencyHold(robotId);
            return SortingCommandResult.Reject(
                SortingCommandFailure.Rejected,
                $"机器人 {robotId} 急停失败：{ex.Message}");
        }
    }

    /// <summary>把速度/加速度命令应用到全部在册机器人，保留已走距离与当前速度。</summary>
    public SortingCommandResult TryConfigureMotion(
        double maxSpeedMps,
        double accelerationMps2)
    {
        SortingCommandResult result =
            _commands.TryConfigureMotion(maxSpeedMps, accelerationMps2);
        if (!result.IsAccepted)
        {
            return result;
        }

        _maxSpeedMps = maxSpeedMps;
        AccelerationMps2 = accelerationMps2;
        return result;
    }

    /// <summary>一次应用速度、加速度与角速度，避免部分成功。</summary>
    public SortingCommandResult TryConfigureMotion(
        double maxSpeedMps,
        double accelerationMps2,
        double angularSpeedDegPerSec)
    {
        SortingCommandResult result =
            _commands.TryConfigureMotion(
                maxSpeedMps,
                accelerationMps2,
                angularSpeedDegPerSec);
        if (!result.IsAccepted)
        {
            return result;
        }

        _maxSpeedMps = maxSpeedMps;
        AccelerationMps2 = accelerationMps2;
        _angularSpeedDegPerSec = angularSpeedDegPerSec;
        return result;
    }

    /// <summary>兼容直接调用者：失败时抛异常。</summary>
    public void ReconfigureMotion(double maxSpeedMps, double accelerationMps2)
    {
        SortingCommandResult result =
            TryConfigureMotion(maxSpeedMps, accelerationMps2);
        if (!result.IsAccepted)
        {
            throw new ArgumentOutOfRangeException(nameof(maxSpeedMps), result.Reason);
        }
    }

    /// <summary>把角速度命令应用到全部机器人。</summary>
    public SortingCommandResult TryConfigureRotation(double angularSpeedDegPerSec)
    {
        SortingCommandResult result =
            _commands.TryConfigureRotation(angularSpeedDegPerSec);
        if (!result.IsAccepted)
        {
            return result;
        }

        _angularSpeedDegPerSec = angularSpeedDegPerSec;
        return result;
    }

    /// <summary>兼容直接调用者：失败时抛异常。</summary>
    public void ReconfigureRotation(double angularSpeedDegPerSec)
    {
        SortingCommandResult result = TryConfigureRotation(angularSpeedDegPerSec);
        if (!result.IsAccepted)
        {
            throw new ArgumentOutOfRangeException(
                nameof(angularSpeedDegPerSec),
                result.Reason);
        }
    }

    private static bool UsesAcyclicTrafficScheduler(
        ITrafficScheduler? scheduler) =>
        scheduler switch
        {
            AcyclicTrafficScheduler => true,
            FixedLaneTrafficScheduler fixedLane =>
                UsesAcyclicTrafficScheduler(
                    fixedLane.InnerScheduler),
            PersistentTimeWindowTrafficScheduler lease =>
                UsesAcyclicTrafficScheduler(
                    lease.InnerScheduler),
            _ => false,
        };
}
