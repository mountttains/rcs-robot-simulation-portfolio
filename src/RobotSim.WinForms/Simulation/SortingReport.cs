using RobotSim.Core.Metrics;
using RobotSim.Core.Tasks;

namespace RobotSim.WinForms.Simulation;

/// <summary>
/// 任务的只读投影。界面**只能**拿到这个，不持有 Core 的可变 <c>SortingTask</c>。
/// </summary>
/// <param name="TaskId">任务编号。</param>
/// <param name="PickupStationId">上货站编号。</param>
/// <param name="DropStationId">卸货站编号。</param>
/// <param name="State">当前状态。</param>
/// <param name="AssignedRobotId">执行该任务的机器人编号，未分配时为 null。</param>
/// <param name="CycleSeconds">任务周期，未结束时为 null。</param>
/// <remarks>
/// 存在的理由是线程安全而不是好看：<c>SortingTask</c> 是 class，属性 setter 由仿真线程
/// 在状态迁移时改写。界面若持着它读 <c>State</c>，读到的是「某一瞬间」的字段，
/// 而这个瞬间可能落在两次相关字段之间（例如 State 已是 Completed 而 FinishedSeconds 还没写）。
/// 投影在仿真线程上一次成型，之后不再变化，界面怎么读都一致。
/// </remarks>
public readonly record struct TaskView(
    string TaskId,
    string PickupStationId,
    string DropStationId,
    TaskState State,
    string? AssignedRobotId,
    double? CycleSeconds);

/// <summary>
/// 分拣侧的一帧完整结果：任务投影 + 产能统计。
/// </summary>
/// <param name="Tasks">全部任务，按创建顺序。</param>
/// <param name="Metrics">产能统计快照。<b>唯一</b>的产能数据来源。</param>
public sealed record SortingReport(
    IReadOnlyList<TaskView> Tasks,
    ThroughputSnapshot Metrics);

/// <summary>要写进事件流的一条留痕。由仿真线程产生，由 UI 线程消费。</summary>
public readonly record struct SortingLogEntry(string Category, string Message);

/// <summary>任务状态的中文显示名。放界面侧，因为 Core 的枚举不该背展示措辞。</summary>
public static class TaskStateText
{
    public static string Describe(TaskState state) => state switch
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
}
