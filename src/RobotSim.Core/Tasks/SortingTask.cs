using RobotSim.Core.Map;

namespace RobotSim.Core.Tasks;

/// <summary>任务状态。与 v2 设计文档 5.3.2 的状态机一致，去掉本期不建模的分支。</summary>
/// <remarks>
/// <see cref="Returning"/> 的数值是 9 而不是插在 6：既有的六个流转态与三个终态
/// 已经对外可见（测试、界面、日志都按名字比对），插值会让所有后续编号整体移位。
/// 枚举顺序不影响迁移合法性——迁移只看 <see cref="TaskStateMachine.IsAllowed"/>。
/// </remarks>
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

    /// <summary>
    /// 正在返回待命点。**非终态**：到达待命点后才进入 Completed。
    /// 无可用待命点时不会进入本状态，卸货结束直接 Completed（原地转 Idle）。
    /// </summary>
    Returning = 9,

    /// <summary>取货前执行失败，任务已释放原机器人并等待改派。**非终态**。</summary>
    AwaitingReassignment = 10,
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
    private const int MaxIdentifierCharacters = 128;

    public SortingTask(
        string taskId,
        string pickupStationId,
        string dropStationId,
        double createdSeconds,
        int priority = 0)
    {
        ValidateIdentifier(taskId, nameof(taskId));
        ValidateIdentifier(pickupStationId, nameof(pickupStationId));
        ValidateIdentifier(dropStationId, nameof(dropStationId));

        if (!double.IsFinite(createdSeconds) || createdSeconds < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(createdSeconds), createdSeconds, "创建时刻必须是非负有限数值。");
        }

        TaskId = taskId;
        PickupStationId = pickupStationId;
        DropStationId = dropStationId;
        Priority = priority;
        CreatedSeconds = createdSeconds;
        ProgressSeconds = createdSeconds;
        State = TaskState.Created;
    }

    public string TaskId { get; }

    public string PickupStationId { get; }

    public string DropStationId { get; }

    /// <summary>业务优先级；默认值为 0，具体范围、抢占和老化规则尚未决策。</summary>
    public int Priority { get; }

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

    /// <summary>
    /// 回流目标站点编号。进入 <see cref="TaskState.Returning"/> 时确定。
    /// null 表示目标来自固定待命格（待命格不是站点），或没有可用待命点。
    /// </summary>
    public string? ReturnStationId { get; internal set; }

    /// <summary>
    /// 回流目标格。进入 <see cref="TaskState.Returning"/> 时确定，是所有回流形态的统一载体——
    /// 待命格与站点都落到一个格上。null 表示没有可用待命点，任务已在卸货点就地收尾。
    /// </summary>
    public GridPosition? ReturnCell { get; internal set; }

    /// <summary>
    /// 最近一次可观察进展的仿真时刻，单位秒。超时判据以它为基准，
    /// 不用墙钟——墙钟在暂停/快进/掉帧时会给出与现场无关的结论。
    /// </summary>
    public double ProgressSeconds { get; internal set; }

    /// <summary>最近一次观察到的机器人所在格。仅用于判定「机器人是否有进展」。</summary>
    public GridPosition? LastSeenCell { get; internal set; }

    /// <summary>TASK 最近消费的 EXEC 执行结果序号；0 表示尚未消费。</summary>
    public long LastConsumedExecutionOutcomeSequence { get; internal set; }

    /// <summary>
    /// 最近消费到达结果的机器人编号。
    /// </summary>
    /// <remarks>
    /// EXEC 结果序号按机器人控制器分别递增，不是全局序号。任务改派后必须同时比较机器人编号，
    /// 否则新机器人的较小序号会被旧机器人的消费游标误判为重复结果。
    /// </remarks>
    public string? LastConsumedExecutionOutcomeRobotId { get; internal set; }

    /// <summary>最近一次任务失败或拒绝的稳定原因码。</summary>
    public string? LastFailureCode { get; internal set; }

    /// <summary>最近一次失败的可读补充信息。</summary>
    public string? LastFailureDetail { get; internal set; }

    /// <summary>最近一次已处理的 EXEC 失败码；任务不因此自动进入 Failed。</summary>
    public string? LastExecutionFailureCode { get; internal set; }

    /// <summary>最近一次已处理的 EXEC 失败详情。</summary>
    public string? LastExecutionFailureDetail { get; internal set; }

    /// <summary>已处理执行失败的机器人编号；与序号共同避免重复处置。</summary>
    public string? LastHandledExecutionFailureRobotId { get; internal set; }

    /// <summary>最近一次已处理的执行结果序号。</summary>
    public long LastHandledExecutionFailureSequence { get; internal set; }

    /// <summary>卸货动作完成的仿真时刻；一旦写入不随后续回流或取消清除。</summary>
    public double? DropCompletedSeconds { get; internal set; }

    /// <summary>取货前因执行失败而释放并等待改派的次数。</summary>
    public int ExecutionReassignmentCount { get; internal set; }

    /// <summary>是否为终态。终态任务不再接受任何推进。</summary>
    public bool IsTerminal => State is TaskState.Completed or TaskState.Failed or TaskState.Cancelled;

    /// <summary>任务周期时长（秒）。未完成时为 null。</summary>
    public double? CycleSeconds => FinishedSeconds is { } finished ? finished - CreatedSeconds : null;

    public override string ToString() =>
        $"{TaskId}:{State}({PickupStationId}→{DropStationId})";

    private static void ValidateIdentifier(
        string? value,
        string parameterName)
    {
        if (string.IsNullOrWhiteSpace(value) ||
            value.Length > MaxIdentifierCharacters ||
            value.Any(char.IsControl) ||
            !string.Equals(
                value,
                value.Trim(),
                StringComparison.Ordinal))
        {
            throw new ArgumentException(
                $"任务标识不得超过 {MaxIdentifierCharacters} 字符、包含控制字符或首尾空白。",
                parameterName);
        }
    }
}
