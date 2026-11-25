namespace RobotSim.Core.Tasks;

/// <summary>任务状态。与 v2 设计文档 5.3.2 的状态机一致，去掉本期不建模的分支。</summary>
public enum TaskState
{
    /// <summary>已创建，等待分配机器人。</summary>
    Created = 0,

    /// <summary>已分配机器人，尚未开始执行。</summary>
    Assigned = 1,

    /// <summary>正在前往上货格。</summary>
    ToPickup = 2,

    /// <summary>在上货格装货中（原地停留）。</summary>
    Picking = 3,

    /// <summary>正在前往卸货格口。</summary>
    ToDrop = 4,

    /// <summary>在卸货格口卸货中（原地停留）。</summary>
    Dropping = 5,

    /// <summary>已完成。**终态**。</summary>
    Completed = 6,

    /// <summary>已失败。**终态**。例如上货格不可达。</summary>
    Failed = 7,

    /// <summary>被取消。**终态**。</summary>
    Cancelled = 8,
}

/// <summary>
/// 分拣任务：从上货格取货、送到卸货格口。
/// </summary>
/// <remarks>
/// <para>
/// 任务**不持有机器人引用**，只持有机器人编号。持有引用会让任务与实体生命周期绑定，
/// 机器人被移除或替换后任务变成悬挂指针；编号是弱引用，查不到就当任务失败。
/// </para>
/// <para>
/// 任务的进度（处在哪个状态、停留了多久）由 <see cref="TaskStateMachine"/> 推进，
/// 本类只承载数据与不变量。这样状态迁移逻辑可以脱离时间单独测试。
/// </para>
/// </remarks>
public sealed class SortingTask
{
    public SortingTask(
        string taskId,
        string pickupStationId,
        string dropStationId,
        double createdSeconds)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(taskId);
        ArgumentException.ThrowIfNullOrWhiteSpace(pickupStationId);
        ArgumentException.ThrowIfNullOrWhiteSpace(dropStationId);

        if (!double.IsFinite(createdSeconds) || createdSeconds < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(createdSeconds), createdSeconds, "创建时刻必须是非负有限数值。");
        }

        TaskId = taskId;
        PickupStationId = pickupStationId;
        DropStationId = dropStationId;
        CreatedSeconds = createdSeconds;
        State = TaskState.Created;
    }

    public string TaskId { get; }

    public string PickupStationId { get; }

    public string DropStationId { get; }

    /// <summary>创建时刻，单位秒（仿真时间）。</summary>
    public double CreatedSeconds { get; }

    public TaskState State { get; internal set; }

    /// <summary>分配到的机器人编号。未分配时为 null。</summary>
    public string? AssignedRobotId { get; internal set; }

    /// <summary>开始执行时刻，单位秒。未开始为 null。</summary>
    public double? StartedSeconds { get; internal set; }

    /// <summary>进入终态的时刻，单位秒。</summary>
    public double? FinishedSeconds { get; internal set; }

    /// <summary>当前状态内的剩余停留时长，单位秒。非装/卸货状态恒为 0。</summary>
    public double RemainingDwellSeconds { get; internal set; }

    /// <summary>是否为终态。终态任务不再接受任何推进。</summary>
    public bool IsTerminal => State is TaskState.Completed or TaskState.Failed or TaskState.Cancelled;

    /// <summary>任务周期时长（秒）。未完成时为 null。</summary>
    public double? CycleSeconds => FinishedSeconds is { } finished ? finished - CreatedSeconds : null;

    public override string ToString() =>
        $"{TaskId}:{State}({PickupStationId}→{DropStationId})";
}
