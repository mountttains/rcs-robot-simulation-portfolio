using RobotSim.Core.Metrics;
using RobotSim.Core.Simulation;
using RobotSim.Core.Tasks;

namespace RobotSim.Core.Dispatch;

/// <summary>任务在某一拍末的不可变投影。</summary>
public readonly record struct SortingTaskSnapshot(
    string TaskId,
    string PickupStationId,
    string DropStationId,
    TaskState State,
    string? AssignedRobotId,
    double CreatedSeconds,
    double? FinishedSeconds,
    double? CycleSeconds)
{
    public bool IsTerminal =>
        State is TaskState.Completed or TaskState.Failed or TaskState.Cancelled;
}

/// <summary>
/// 分拣场景在某拍末的完整只读结果。
/// </summary>
/// <param name="Version">单调发布版本；UI 可用它丢弃旧帧。</param>
/// <param name="Fleet">机器人、路径和交通占用快照。</param>
/// <param name="Tasks">任务投影，按创建顺序。</param>
/// <param name="Throughput">产能统计。</param>
/// <param name="RuntimeMetrics">舰队累计运行指标。</param>
/// <param name="DeadlockRecoveryCount">累计死锁恢复次数。</param>
/// <param name="AutoIssueEnabled">采集时的自动补单策略状态。</param>
/// <param name="ExecutionProfile">采集时实际生效的场景、算法、交通与运动参数。</param>
/// <param name="Metrics">由 STAT 注册表生成的版本化统一指标快照。</param>
public sealed record SortingRuntimeSnapshot(
    long Version,
    FleetSnapshot Fleet,
    IReadOnlyList<SortingTaskSnapshot> Tasks,
    ThroughputSnapshot Throughput,
    FleetRuntimeMetrics RuntimeMetrics,
    int DeadlockRecoveryCount,
    bool AutoIssueEnabled,
    ExperimentExecutionProfile ExecutionProfile,
    MetricsSnapshot Metrics)
{
    /// <summary>
    /// 在仿真所有者线程上采集一份完整场景投影。
    /// </summary>
    public static SortingRuntimeSnapshot Capture(
        long version,
        FleetSimulation fleet,
        SortingDispatcher dispatcher,
        bool autoIssueEnabled,
        ExperimentExecutionProfile executionProfile)
    {
        ArgumentNullException.ThrowIfNull(fleet);
        ArgumentNullException.ThrowIfNull(dispatcher);
        ArgumentNullException.ThrowIfNull(executionProfile);

        FleetSnapshot fleetSnapshot = fleet.GetSnapshot();
        var tasks = new List<SortingTaskSnapshot>(dispatcher.Tasks.Count);
        foreach (SortingTask task in dispatcher.Tasks)
        {
            tasks.Add(new SortingTaskSnapshot(
                task.TaskId,
                task.PickupStationId,
                task.DropStationId,
                task.State,
                task.AssignedRobotId,
                task.CreatedSeconds,
                task.FinishedSeconds,
                task.CycleSeconds));
        }

        ThroughputSnapshot throughput =
            dispatcher.Metrics.GetSnapshot(fleetSnapshot.SimulatedSeconds);
        FleetRuntimeMetrics runtime = fleet.GetRuntimeMetrics();
        CompletedTaskMetricFact[] completedFacts = tasks
            .Where(task =>
                task.State == TaskState.Completed
                && task.FinishedSeconds is not null)
            .Select(task => new CompletedTaskMetricFact(
                task.TaskId,
                task.FinishedSeconds!.Value))
            .ToArray();

        return new SortingRuntimeSnapshot(
            version,
            fleetSnapshot,
            tasks.AsReadOnly(),
            throughput,
            runtime,
            fleet.DeadlockRecoveryCount,
            autoIssueEnabled,
            executionProfile,
            MetricRegistry.CreateSnapshot(
                version,
                throughput,
                runtime,
                completedFacts));
    }
}
