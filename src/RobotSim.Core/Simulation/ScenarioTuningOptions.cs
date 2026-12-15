using RobotSim.Core.Map;
using RobotSim.Core.Pathfinding;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Simulation;

/// <summary>
/// 场景级效率参数。null 表示沿用地图或场景默认值。
/// </summary>
public sealed record ScenarioTuningOptions(
    int? PickupServiceCapacity = null,
    int? DropServiceCapacity = null,
    int TaskQueueDepthPerRobot =
        SortingScenario.QueueDepthPerRobot,
    int AssignmentFairnessMaxAssignmentCountLead = 1,
    double AssignmentMinimumEtaSavingSeconds = 5.0,
    bool? TrafficAwarePlanning = null,
    bool? UseHardTrafficBlockers = null,
    bool? RetreatIntoPeersPath = null,
    bool? AvoidDeadlockReentry = null,
    bool? CooperativeEvacuation = null,
    bool? ResetRecoveryBudgetAfterFailure = null,
    bool? EnablePathSmoothing = null,
    PathSmoothingMode? PathSmoothingMode = null,
    bool? RelayAfterDrop = null,
    bool EnableGoalReleaseReplanning = false,
    bool EnableIdleEvacuation = true,
    int IdleEvacuationDelayTicks = 100,
    int IdleEvacuationBufferRadiusCells = 12,
    bool EnableRoutePlanningCache = false,
    int RoutePlanningCacheCapacity = 512,
    bool EnableFleetScaleStrategyPreset = false,
    int DenseFleetThreshold = 30,
    int? RecommendedTimeWindowLeaseMaxRobotCount = null,
    RealtimeEtaShadowOptions? RealtimeEtaShadow = null,
    bool? EnableTimeWindowLease = null,
    TimeWindowLeaseOptions? TimeWindowLease = null,
    bool? EnableFixedLaneTraffic = null,
    IReadOnlyList<ManualTrafficLaneDirection>?
        ManualTrafficLaneDirections = null,
    bool EnableBlockedEventReplanning = false)
{
    /// <summary>
    /// 排序应用默认配置。显式构造 <see cref="ScenarioTuningOptions"/> 且未指定
    /// <see cref="EnableBlockedEventReplanning"/> 时仍保持 false，避免改变既有实验
    /// 调参基线；应用入口通过本属性默认启用首次受阻受控改道。
    /// </summary>
    public static ScenarioTuningOptions Default { get; } =
        new(EnableBlockedEventReplanning: true);

    internal void Validate()
    {
        ValidateCapacity(PickupServiceCapacity, nameof(PickupServiceCapacity));
        ValidateCapacity(DropServiceCapacity, nameof(DropServiceCapacity));
        if (TaskQueueDepthPerRobot < 1 ||
            TaskQueueDepthPerRobot > 100)
        {
            throw new ArgumentOutOfRangeException(
                nameof(TaskQueueDepthPerRobot),
                TaskQueueDepthPerRobot,
                "每车任务队列深度必须在 1..100 内。");
        }
        if (AssignmentFairnessMaxAssignmentCountLead is < 0 or > 10)
        {
            throw new ArgumentOutOfRangeException(
                nameof(AssignmentFairnessMaxAssignmentCountLead),
                AssignmentFairnessMaxAssignmentCountLead,
                "任务分配允许的累计派单次数领先量必须在 0..10 内。");
        }
        if (!double.IsFinite(AssignmentMinimumEtaSavingSeconds) ||
            AssignmentMinimumEtaSavingSeconds is < 0.0 or > 10_000.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(AssignmentMinimumEtaSavingSeconds),
                AssignmentMinimumEtaSavingSeconds,
                "ETA 追赶阈值必须为 0..10000 内的有限秒数。");
        }

        if (IdleEvacuationDelayTicks is < 0 or > 600)
        {
            throw new ArgumentOutOfRangeException(
                nameof(IdleEvacuationDelayTicks),
                IdleEvacuationDelayTicks,
                "空闲车离场等待必须在 0..600 tick 内。");
        }
        if (IdleEvacuationBufferRadiusCells is < 1 or > 100)
        {
            throw new ArgumentOutOfRangeException(
                nameof(IdleEvacuationBufferRadiusCells),
                IdleEvacuationBufferRadiusCells,
                "空闲车低冲突缓冲格半径必须在 1..100 内。");
        }

        if (RoutePlanningCacheCapacity is < 0 or > 100_000)
        {
            throw new ArgumentOutOfRangeException(
                nameof(RoutePlanningCacheCapacity),
                RoutePlanningCacheCapacity,
                "路径缓存容量必须在 0..100000 内；0 表示不缓存。");
        }

        if (DenseFleetThreshold is < 1 or > 10_000)
        {
            throw new ArgumentOutOfRangeException(
                nameof(DenseFleetThreshold),
                DenseFleetThreshold,
                "密集车队规模阈值必须在 1..10000 内。");
        }
        if (RecommendedTimeWindowLeaseMaxRobotCount is < 0 or > 10_000)
        {
            throw new ArgumentOutOfRangeException(
                nameof(RecommendedTimeWindowLeaseMaxRobotCount),
                RecommendedTimeWindowLeaseMaxRobotCount,
                "租约推荐车队上限必须在 0..10000 内；0 表示关闭推荐。");
        }

        TimeWindowLease?.Validate();
        if (ManualTrafficLaneDirections?.Any(item =>
                item is null) == true
            || ManualTrafficLaneDirections
                ?.GroupBy(item =>
                    (item.Axis, item.Coordinate))
                .Any(group => group.Count() > 1) == true)
        {
            throw new ArgumentException(
                "人工固定车道方向不得包含 null 或重复的行/列。",
                nameof(ManualTrafficLaneDirections));
        }

        if (EnablePathSmoothing is { } enabled &&
            PathSmoothingMode is { } mode &&
            enabled != (mode !=
                RobotSim.Core.Pathfinding.PathSmoothingMode.Off))
        {
            throw new ArgumentException(
                "EnablePathSmoothing 与 PathSmoothingMode 的开关语义冲突。",
                nameof(PathSmoothingMode));
        }

        if (EnableGoalReleaseReplanning &&
            EnableBlockedEventReplanning)
        {
            throw new ArgumentException(
                "目标释放回切与首次受阻受控改道不能同时启用。");
        }
    }

    private static void ValidateCapacity(
        int? capacity,
        string parameterName)
    {
        if (capacity is { } value &&
            (value < 1 || value > 10_000))
        {
            throw new ArgumentOutOfRangeException(
                parameterName,
                value,
                "站点服务容量必须在 1..10000 内。");
        }
    }
}
