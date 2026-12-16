using RobotSim.Core.Adapters.Devices;
using RobotSim.Core.Dispatch;
using RobotSim.Core.Map;
using RobotSim.Core.Pathfinding;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;
using RobotSim.Core.Sites;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Algorithms;

/// <summary>算法切换时由装配根返回的结果；失败不会产生新场景。</summary>
public sealed record ScenarioCompositionResult(
    SortingScenario? Scenario,
    string? RejectionReason)
{
    public bool Success => Scenario is not null;
}

/// <summary>
/// 仿真场景的统一装配入口。MainForm 与快速预检通过同一路径由 Profile
/// 创建路径规划器，避免在调用点硬编码具体实现。
/// </summary>
public static class ScenarioCompositionRoot
{
    public static IPathPlanner CreatePathPlanner(
        AlgorithmProfile? profile,
        AlgorithmCatalog? catalog)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(catalog);
        return catalog.CreatePathPlanner(profile);
    }

    public static IPathPlanner CreatePathPlanner(
        AlgorithmProfile? profile) =>
        CreatePathPlanner(profile, AlgorithmCatalog.Default);

    public static SortingScenario CreateSortingScenario(
        ShowcaseVenue? venue,
        int robotCount,
        double accelerationMps2,
        double angularSpeedDegPerSec,
        AlgorithmProfile? profile,
        AlgorithmCatalog? catalog,
        Func<AgvRobot, IRobotDevicePort>? devicePortFactory = null,
        IReadOnlyList<RobotPlacement>? robotPlacements = null,
        InitialRobotPlacementOptions? initialPlacementOptions = null,
        ITaskAssignmentPolicy? assignmentPolicy = null,
        ITaskReturnPolicy? returnPolicy = null,
        ITaskExecutionFailurePolicy? executionFailurePolicy = null,
        FleetTuningOptions? fleetTuning = null,
        ITrafficScheduler? trafficScheduler = null,
        int? maxOpenTasks = null,
        ScenarioTuningOptions? scenarioTuning = null,
        ITrafficBatchProgressionShadowObserver?
            trafficBatchShadowObserver = null)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(catalog);
        ShowcaseVenue resolvedVenue = venue ?? ShowcaseVenue.Default;
        var intersections = new IntersectionMap(resolvedVenue.Map);
        IPathPlanner pathPlanner = CreatePathPlanner(profile, catalog);
        ITrafficPolicy trafficPolicy = catalog.CreateTrafficPolicy(
            profile.Traffic,
            intersections);
        DynamicTrafficBatchProgressionOptions? dynamicBatchOptions =
            scenarioTuning?.DynamicTrafficBatchProgression;
        bool requestedDynamicBatch =
            dynamicBatchOptions?.Enabled == true;
        if (requestedDynamicBatch)
        {
            dynamicBatchOptions!.Validate();
        }
        bool enableDynamicBatch =
            requestedDynamicBatch
            && dynamicBatchOptions!.AppliesTo(
                resolvedVenue.Id,
                robotCount);
        IReadOnlyList<DynamicTrafficBatchProgressionOptions>?
            compositeBatchOptions =
                scenarioTuning?
                    .CompositeDynamicTrafficBatchProgression;
        if (compositeBatchOptions is not null)
        {
            if (compositeBatchOptions.Count < 2
                || compositeBatchOptions.Any(options =>
                    options is null || !options.Enabled))
            {
                throw new ArgumentException(
                    "组合动态批次至少需要两个已启用控制域。");
            }
            foreach (DynamicTrafficBatchProgressionOptions options
                     in compositeBatchOptions)
            {
                options.Validate();
            }
        }
        if (requestedDynamicBatch
            && compositeBatchOptions is not null)
        {
            throw new ArgumentException(
                "单域与组合动态批次不能同时配置。");
        }
        bool enableCompositeBatch =
            compositeBatchOptions is not null
            && compositeBatchOptions.All(options =>
                options.AppliesTo(
                    resolvedVenue.Id,
                    robotCount));
        if ((enableDynamicBatch || enableCompositeBatch)
            && (scenarioTuning?.EnableTimeWindowLease == true
                || scenarioTuning?.EnableFixedLaneTraffic == true))
        {
            throw new InvalidOperationException(
                "动态批次候选必须单因素启用，不能同时显式开启租约或固定车道。");
        }
        if (enableCompositeBatch)
        {
            trafficPolicy =
                new CompositeDynamicTrafficBatchProgressionTrafficPolicy(
                    trafficPolicy,
                    compositeBatchOptions!);
        }
        else if (enableDynamicBatch)
        {
            DynamicTrafficBatchProgressionTrafficPolicy? dynamicPolicy = null;
            if (scenarioTuning?
                    .EnableBlockedRequesterTailShrink == true)
            {
                trafficPolicy =
                    new BlockedRequesterTailShrinkTrafficPolicy(
                        trafficPolicy,
                        dynamicBatchOptions!
                            .PreserveApprovedSegmentDuringBlockedRequesterTailShrink
                            ? robotId =>
                                dynamicPolicy?.HasApprovedSegment(robotId)
                                    == true
                            : null,
                        routeAwareTailOnly:
                            dynamicBatchOptions!
                                .RouteAwareBlockedRequesterTailTrim,
                        leafWaiterOnly:
                            dynamicBatchOptions!
                                .BlockedRequesterTailShrinkOnlyForLeafWaiter,
                        blockerNotWaitingOnly:
                            dynamicBatchOptions!
                                .BlockedRequesterTailShrinkOnlyWhenBlockerNotWaiting,
                        allowReciprocalBlockerOnly:
                            dynamicBatchOptions!
                                .BlockedRequesterTailShrinkAllowReciprocalBlocker);
            }
            dynamicPolicy =
                new DynamicTrafficBatchProgressionTrafficPolicy(
                    trafficPolicy,
                    new DynamicTrafficBatchProgressionContract(
                        dynamicBatchOptions!.BatchId,
                        dynamicBatchOptions.OrderedProgressionCells!,
                        dynamicBatchOptions.EntryCells!,
                        dynamicBatchOptions.Exits!,
                        dynamicBatchOptions.PreserveDirectionWhileMultipleMembers,
                        dynamicBatchOptions.DeferDirectionFlipUntilEntryDrain),
                    dynamicBatchOptions.OrderedProgressionCells!,
                    dynamicBatchOptions.EntryCells!,
                    dynamicBatchOptions.RevokeBlockedPreEntryOnDirectionChange,
                    dynamicBatchOptions.LimitPreEntryReservationToOutsidePrefix,
                    dynamicBatchOptions.RegisterPreEntryDirectionClaim,
                    dynamicBatchOptions.PrioritizeEntryDirectionClaims,
                    dynamicBatchOptions.ReleaseOutsideCorridorPrefixOnObservation,
                    dynamicBatchOptions.ReleaseOutsideCorridorPrefixOnExitOnly,
                    dynamicBatchOptions.ReleaseOutsideCorridorPrefixOnlyWithoutWaitEdges,
                    dynamicBatchOptions.AllowObservedFrontHandoff,
                    dynamicBatchOptions.ReleaseOutsideCorridorPrefixOnlySingleton,
                    dynamicBatchOptions.ReleaseOutsideCorridorPrefixOnlyExitingMember);
            trafficPolicy = dynamicPolicy;
        }
        ITrafficScheduler resolvedTrafficScheduler =
            trafficScheduler
            ?? catalog.CreateTrafficScheduler(profile.Traffic);
        bool explicitlyEnablesLease =
            scenarioTuning?.EnableTimeWindowLease == true;
        MapTrafficLayout? automaticFixedLayout =
            explicitlyEnablesLease
                || trafficScheduler is not null
                || resolvedTrafficScheduler is not
                    AcyclicTrafficScheduler
                ? null
                : TrafficLayoutPresetCatalog
                    .ResolveAutomaticLayout(
                    resolvedVenue,
                    robotCount);
        IReadOnlyList<ManualTrafficLaneDirection>? manualLanes =
            scenarioTuning?.ManualTrafficLaneDirections;
        bool hasManualLanes =
            manualLanes?.Any(item =>
                item.Direction != 0) == true;
        bool useFixedLaneTraffic =
            enableDynamicBatch || enableCompositeBatch
                ? false
                : scenarioTuning?.EnableFixedLaneTraffic == false
                ? false
                : hasManualLanes
                    || scenarioTuning?.EnableFixedLaneTraffic == true
                    || automaticFixedLayout is not null;
        FixedLaneExemptionOptions? fixedLaneExemption =
            scenarioTuning?.FixedLaneExemption;
        if (fixedLaneExemption?.Enabled == true
            && (trafficScheduler is not null
                || !useFixedLaneTraffic
                || explicitlyEnablesLease))
        {
            throw new InvalidOperationException(
                "固定车道有限反向豁免只能由固定车道组合装配，" +
                "不能与外部调度器覆盖、关闭固定车道或时间窗租约同时启用。");
        }
        if (trafficScheduler is null
            && useFixedLaneTraffic)
        {
            if (resolvedTrafficScheduler is not
                AcyclicTrafficScheduler)
            {
                throw new InvalidOperationException(
                    "固定车道约束要求内层为 Acyclic 全局交通调度器。");
            }
            MapTrafficLayout? layout =
                hasManualLanes
                    ? CreateManualTrafficLayout(
                        resolvedVenue.Map,
                        manualLanes!)
                : automaticFixedLayout is not null
                    ? automaticFixedLayout
                : scenarioTuning?.EnableFixedLaneTraffic == true
                    ? resolvedVenue.TrafficLayout
                        ?? TrafficLayoutPresetCatalog
                            .CreateExplicitLayout(
                                resolvedVenue)
                    : null;
            resolvedTrafficScheduler =
                new FixedLaneTrafficScheduler(
                    resolvedTrafficScheduler,
                    layout
                    ?? throw new InvalidOperationException(
                        "没有适用于当前场地和车数的固定交通布局预设。"),
                    exemptionOptions: fixedLaneExemption);
        }
        IDeadlockVictimPolicy deadlockVictimPolicy =
            catalog.CreateDeadlockVictimPolicy(profile.Deadlock);
        IPathExecutionPlanner executionPlanner =
            catalog.CreateExecutionPlanner(profile.Execution);
        IExecutionPreparationFrontierPolicy preparationFrontierPolicy =
            catalog.CreateExecutionPreparationFrontierPolicy(
                profile.Execution);
        ScenarioTuningOptions resolvedScenarioTuning =
            scenarioTuning ?? ScenarioTuningOptions.Default;
        var fairnessAssignmentOptions =
            new FairnessBoundedTrafficAwareAssignmentOptions(
                resolvedScenarioTuning
                    .AssignmentFairnessMaxAssignmentCountLead,
                resolvedScenarioTuning
                    .AssignmentMinimumEtaSavingSeconds);
        ITaskAssignmentPolicy resolvedAssignmentPolicy =
            assignmentPolicy
            ?? TaskAssignmentPolicyFactory.CreateById(
                profile.Task.AssignmentPolicyId,
                fairnessAssignmentOptions);
        ITaskReturnPolicy resolvedReturnPolicy =
            returnPolicy
            ?? TaskReturnPolicyFactory.CreateById(
                profile.Task.ReturnPolicyId);
        ITaskExecutionFailurePolicy resolvedExecutionFailurePolicy =
            executionFailurePolicy
            ?? TaskExecutionFailurePolicyFactory.CreateById(
                profile.Task.ExecutionFailurePolicyId);
        return new SortingScenario(
            resolvedVenue,
            robotCount,
            accelerationMps2,
            angularSpeedDegPerSec,
            pathPlanner: pathPlanner,
            trafficPolicy: trafficPolicy,
            trafficScheduler: resolvedTrafficScheduler,
            executionPlanner: executionPlanner,
            deadlockVictimPolicy: deadlockVictimPolicy,
            executionPreparationFrontierPolicy: preparationFrontierPolicy,
            algorithmProfileId: profile.ProfileId,
            devicePortFactory: devicePortFactory,
            robotPlacements: robotPlacements,
            initialPlacementOptions:
                initialPlacementOptions
                ?? InitialRobotPlacementOptions.NearStandby,
            assignmentPolicy: resolvedAssignmentPolicy,
            returnPolicy: resolvedReturnPolicy,
            executionFailurePolicy: resolvedExecutionFailurePolicy,
            fleetTuning: fleetTuning,
            maxOpenTasks: maxOpenTasks,
            scenarioTuning: scenarioTuning,
            trafficBatchShadowObserver: trafficBatchShadowObserver);
    }

    public static SortingScenario CreateSortingScenario(
        ShowcaseVenue? venue,
        int robotCount,
        double accelerationMps2,
        double angularSpeedDegPerSec,
        AlgorithmProfile? profile,
        Func<AgvRobot, IRobotDevicePort>? devicePortFactory = null,
        IReadOnlyList<RobotPlacement>? robotPlacements = null,
        InitialRobotPlacementOptions? initialPlacementOptions = null,
        ITaskAssignmentPolicy? assignmentPolicy = null,
        ITaskReturnPolicy? returnPolicy = null,
        ITaskExecutionFailurePolicy? executionFailurePolicy = null,
        FleetTuningOptions? fleetTuning = null,
        ITrafficScheduler? trafficScheduler = null,
        int? maxOpenTasks = null,
        ScenarioTuningOptions? scenarioTuning = null,
        ITrafficBatchProgressionShadowObserver?
            trafficBatchShadowObserver = null) =>
        CreateSortingScenario(
            venue,
            robotCount,
            accelerationMps2,
            angularSpeedDegPerSec,
            profile,
            AlgorithmCatalog.Default,
            devicePortFactory,
            robotPlacements,
            initialPlacementOptions,
            assignmentPolicy,
            returnPolicy,
            executionFailurePolicy,
            fleetTuning,
            trafficScheduler,
            maxOpenTasks,
            scenarioTuning,
            trafficBatchShadowObserver);

    /// <summary>
    /// 只允许在 Stopped 状态按 Profile 重建场景。运行、暂停、单步、停止中或故障
    /// 状态均显式拒绝，不执行热切换。
    /// </summary>
    public static ScenarioCompositionResult CreateForAlgorithmSelection(
        SimulationRunState runState,
        ShowcaseVenue? venue,
        int robotCount,
        double accelerationMps2,
        double angularSpeedDegPerSec,
        AlgorithmProfile? profile,
        AlgorithmCatalog? catalog = null,
        Func<AgvRobot, IRobotDevicePort>? devicePortFactory = null,
        IReadOnlyList<RobotPlacement>? robotPlacements = null,
        InitialRobotPlacementOptions? initialPlacementOptions = null,
        ITaskAssignmentPolicy? assignmentPolicy = null,
        ITaskReturnPolicy? returnPolicy = null,
        ITaskExecutionFailurePolicy? executionFailurePolicy = null,
        FleetTuningOptions? fleetTuning = null,
        ITrafficScheduler? trafficScheduler = null,
        int? maxOpenTasks = null,
        ScenarioTuningOptions? scenarioTuning = null)
    {
        if (ValidateAlgorithmSelectionState(runState) is { } rejection)
        {
            return new ScenarioCompositionResult(
                null,
                rejection);
        }

        ArgumentNullException.ThrowIfNull(profile);
        catalog ??= AlgorithmCatalog.Default;
        return new ScenarioCompositionResult(
            CreateSortingScenario(
                venue,
                robotCount,
                accelerationMps2,
                angularSpeedDegPerSec,
                profile,
                catalog,
                devicePortFactory,
                robotPlacements,
                initialPlacementOptions,
                assignmentPolicy,
                returnPolicy,
                executionFailurePolicy,
                fleetTuning,
                trafficScheduler,
                maxOpenTasks,
                scenarioTuning),
            RejectionReason: null);
    }

    public static string? ValidateAlgorithmSelectionState(
        SimulationRunState runState) =>
        runState == SimulationRunState.Stopped
            ? null
            : $"路径算法只能在 Stopped 状态切换，当前状态为 {runState}。";

    private static MapTrafficLayout CreateManualTrafficLayout(
        GridMap map,
        IReadOnlyList<ManualTrafficLaneDirection> directions)
    {
        var lanes = new List<FixedTrafficLane>();
        foreach (ManualTrafficLaneDirection direction in
                 directions.Where(item =>
                     item.Direction != 0))
        {
            int limit = direction.Axis ==
                    FixedTrafficLaneAxis.Column
                ? map.Columns
                : map.Rows;
            if (direction.Coordinate < 0
                || direction.Coordinate >= limit)
            {
                throw new InvalidOperationException(
                    $"人工固定车道序号 {direction.Coordinate} 超出当前地图。");
            }
            int length = direction.Axis ==
                    FixedTrafficLaneAxis.Column
                ? map.Rows
                : map.Columns;
            var walkable = Enumerable.Range(0, length)
                .Where(offset => direction.Axis ==
                        FixedTrafficLaneAxis.Column
                    ? map.IsWalkable(
                        offset,
                        direction.Coordinate)
                    : map.IsWalkable(
                        direction.Coordinate,
                        offset))
                .ToArray();
            if (walkable.Length == 0
                || walkable[^1] - walkable[0] + 1 !=
                    walkable.Length)
            {
                throw new InvalidOperationException(
                    $"人工固定的{(direction.Axis == FixedTrafficLaneAxis.Column ? "列" : "行")} " +
                    $"{direction.Coordinate} 不是连续可通行通道，不能整条设为单向。");
            }
            lanes.Add(new FixedTrafficLane(
                $"manual-{direction.Axis.ToString().ToLowerInvariant()}-{direction.Coordinate}",
                direction.Axis,
                direction.Coordinate,
                walkable[0],
                walkable[^1],
                direction.Direction));
        }
        return new MapTrafficLayout(
            map,
            lanes,
            Array.Empty<TrafficCrossingResource>());
    }
}
