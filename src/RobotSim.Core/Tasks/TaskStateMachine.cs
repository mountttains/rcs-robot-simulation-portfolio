using RobotSim.Core.Sites;

namespace RobotSim.Core.Tasks;

/// <summary>状态迁移结果。</summary>
/// <param name="Accepted">是否发生了迁移。false 表示本次调用未改变状态（正常情况，如仍在等待）。</param>
/// <param name="Message">可读说明，用于事件流。</param>
public readonly record struct TaskTransition(bool Accepted, string Message);

/// <summary>
/// 任务状态机的迁移规则。
/// </summary>
/// <remarks>
/// <para>
/// **为什么单独抽出来**：状态机的错误（重复推进、跳过状态、回流重复计产能）
/// 是分拣逻辑里最难靠肉眼发现的一类。抽成纯函数后可以逐条断言，
/// 而不需要跑真实仿真。
/// </para>
/// <para>
/// **允许的迁移**（除此之外一律拒绝）：
/// <code>
/// Created   → Assigned | Cancelled | Failed
/// Assigned  → ToPickup | Cancelled | Failed
/// ToPickup  → Picking  | Failed
/// ToPickup  → AwaitingReassignment | Failed
/// AwaitingReassignment → Assigned | Failed
/// Picking   → ToDrop   | Failed
/// ToDrop    → Dropping | Failed
/// Dropping  → Returning| Completed | Failed
/// Returning → Completed| Failed
/// </code>
/// 终态不接受任何迁移。
/// `Dropping → Completed` 只留给「没有任何可用待命点」的退化路径：
/// 有充电位或等待区时必须先回 <see cref="TaskState.Returning"/>，
/// 否则机器人会一直占着卸货格口，任务一多就把卸货区堵死。
/// </para>
/// </remarks>
public static class TaskStateMachine
{
    private const double TimeToleranceSeconds = 1e-9;

    /// <summary>
    /// 尝试把任务推进到 <paramref name="target"/>。
    /// </summary>
    /// <param name="task">要推进的任务。</param>
    /// <param name="target">目标状态。</param>
    /// <param name="nowSeconds">当前仿真时刻，单位秒。</param>
    /// <returns>迁移是否被接受。</returns>
    public static TaskTransition TryTransition(SortingTask task, TaskState target, double nowSeconds)
    {
        ArgumentNullException.ThrowIfNull(task);

        if (!double.IsFinite(nowSeconds) || nowSeconds < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(nowSeconds), nowSeconds, "时刻必须是非负有限数值。");
        }

        if (!double.IsFinite(task.ProgressSeconds) ||
            task.ProgressSeconds < task.CreatedSeconds)
        {
            throw new InvalidOperationException(
                $"任务 {task.TaskId} 的最近进展时刻无效。");
        }

        if (nowSeconds + TimeToleranceSeconds < task.ProgressSeconds)
        {
            throw new ArgumentOutOfRangeException(
                nameof(nowSeconds),
                nowSeconds,
                $"迁移时刻不得早于任务最近进展时刻 {task.ProgressSeconds}。");
        }

        if (task.IsTerminal)
        {
            // 终态必须绝对稳定：一旦 Completed 又被改回 Dropping，产能就会重复计数。
            return new TaskTransition(false, $"任务 {task.TaskId} 已处于终态 {task.State}，拒绝迁移到 {target}。");
        }

        if (!IsAllowed(task.State, target))
        {
            return new TaskTransition(false, $"任务 {task.TaskId} 不允许从 {task.State} 迁移到 {target}。");
        }

        TaskState from = task.State;

        if (from == TaskState.Created && target == TaskState.Assigned)
        {
            task.StartedSeconds = nowSeconds;
        }

        if (from == TaskState.Dropping &&
            target is TaskState.Returning or TaskState.Completed)
        {
            task.DropCompletedSeconds = nowSeconds;
        }

        if (target is TaskState.Completed or TaskState.Failed or TaskState.Cancelled)
        {
            task.FinishedSeconds = nowSeconds;
            task.RemainingDwellSeconds = 0.0;
        }

        // 状态变化本身就是进展，必须刷新进展基准：否则一个刚刚推进过状态的任务
        // 会被上一个状态的陈旧时刻误判为超时。
        task.ProgressSeconds = nowSeconds;

        task.State = target;
        return new TaskTransition(true, $"任务 {task.TaskId}：{from} → {target}");
    }

    /// <summary>
    /// 进入装货/卸货状态时设置停留计时。从 <paramref name="station"/> 读取停留时长。
    /// </summary>
    /// <remarks>
    /// 停留时长取站点配置而非任务配置：同一类格口在不同场地可能有不同节拍，
    /// 挂在站点上更贴近现场，且任务不需要知道这些细节。
    /// </remarks>
    public static TaskTransition TryBeginDwell(SortingTask task, Station station, double nowSeconds)
    {
        ArgumentNullException.ThrowIfNull(task);
        ArgumentNullException.ThrowIfNull(station);

        TaskState target = station.Kind switch
        {
            StationKind.Pickup => TaskState.Picking,
            StationKind.Drop => TaskState.Dropping,
            _ => throw new ArgumentException($"站点 {station.Id} 的类型 {station.Kind} 不支持装/卸货停留。", nameof(station)),
        };

        TaskTransition transition = TryTransition(task, target, nowSeconds);
        if (transition.Accepted)
        {
            task.RemainingDwellSeconds = station.DwellSeconds;
        }

        return transition;
    }

    /// <summary>
    /// 推进停留计时。停留归零时返回 true，表示可以继续迁移到下一状态。
    /// </summary>
    /// <returns>停留是否刚刚结束。未在停留中或仍在停留时返回 false。</returns>
    public static bool AdvanceDwell(SortingTask task, double deltaSeconds)
    {
        ArgumentNullException.ThrowIfNull(task);

        if (!double.IsFinite(deltaSeconds) || deltaSeconds < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(deltaSeconds), deltaSeconds, "时间步长必须是非负有限数值。");
        }

        if (task.State is not (TaskState.Picking or TaskState.Dropping))
        {
            return false;
        }

        task.RemainingDwellSeconds = Math.Max(0.0, task.RemainingDwellSeconds - deltaSeconds);
        return task.RemainingDwellSeconds <= 0.0;
    }

    /// <summary>判断一次迁移是否在允许边上。</summary>
    /// <remarks>
    /// **取消与失败必须能从任意非终态进入。** 只允许从 Created/Assigned 取消是错的：
    /// 操作员在任务执行中发现异常（选错货、要紧急让路）时必须能中止，
    /// 否则唯一出路是等它跑完，那在现场等于不可用。
    /// 这两条边不违反「不得跨状态推进」——它们通往终态，不参与正常流转。
    /// </remarks>
    public static bool IsAllowed(TaskState from, TaskState to) => (from, to) switch
    {
        // 正常流转
        (TaskState.Created, TaskState.Assigned) => true,
        (TaskState.Assigned, TaskState.ToPickup) => true,
        (TaskState.ToPickup, TaskState.Picking) => true,
        (TaskState.ToPickup, TaskState.AwaitingReassignment) => true,
        (TaskState.AwaitingReassignment, TaskState.Assigned) => true,
        (TaskState.Picking, TaskState.ToDrop) => true,
        (TaskState.ToDrop, TaskState.Dropping) => true,
        (TaskState.Dropping, TaskState.Returning) => true,
        (TaskState.Dropping, TaskState.Completed) => true,
        (TaskState.Returning, TaskState.Completed) => true,

        // 异常收场：任意非终态都可进入 Failed / Cancelled
        (_, TaskState.Failed) => !IsTerminal(from),
        (_, TaskState.Cancelled) => !IsTerminal(from),

        _ => false,
    };

    private static bool IsTerminal(TaskState state) =>
        state is TaskState.Completed or TaskState.Failed or TaskState.Cancelled;
}
