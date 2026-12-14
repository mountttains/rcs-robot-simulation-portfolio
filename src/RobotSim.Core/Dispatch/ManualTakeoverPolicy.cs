using RobotSim.Core.Tasks;

namespace RobotSim.Core.Dispatch;

/// <summary>
/// 人工接管是否被未终结任务阻止。
/// </summary>
/// <param name="IsAllowed">没有任何活动任务占用目标车辆时为 true。</param>
/// <param name="BlockingRobotId">阻止接管的任务所绑定的机器人编号。</param>
/// <param name="BlockingTaskId">阻止接管的任务编号。</param>
/// <param name="BlockingTaskState">阻止接管的任务状态。</param>
public readonly record struct ManualTakeoverDecision
{
    public ManualTakeoverDecision(
        bool isAllowed,
        string? blockingRobotId,
        string? blockingTaskId,
        TaskState? blockingTaskState)
    {
        if (isAllowed)
        {
            if (blockingRobotId is not null
                || blockingTaskId is not null
                || blockingTaskState is not null)
            {
                throw new ArgumentException(
                    "允许接管的决策不得携带阻塞任务。");
            }
        }
        else if (string.IsNullOrWhiteSpace(blockingRobotId)
                 || string.IsNullOrWhiteSpace(blockingTaskId)
                 || blockingTaskState is not { } state
                 || !Enum.IsDefined(state)
                 || state is
                    TaskState.Completed
                    or TaskState.Failed
                    or TaskState.Cancelled)
        {
            throw new ArgumentException(
                "拒绝接管的决策必须携带有效非终态阻塞任务。");
        }

        if (!isAllowed)
        {
            blockingRobotId = ManualResultMetadata.OptionalIdentifier(
                blockingRobotId,
                nameof(blockingRobotId));
            blockingTaskId = ManualResultMetadata.OptionalIdentifier(
                blockingTaskId,
                nameof(blockingTaskId));
        }

        IsAllowed = isAllowed;
        BlockingRobotId = blockingRobotId;
        BlockingTaskId = blockingTaskId;
        BlockingTaskState = blockingTaskState;
    }

    public bool IsAllowed { get; }

    public string? BlockingRobotId { get; }

    public string? BlockingTaskId { get; }

    public TaskState? BlockingTaskState { get; }

    public static ManualTakeoverDecision Allowed { get; } = new(true, null, null, null);
}

/// <summary>
/// 人工接管与任务执行之间的只读判定规则。
/// </summary>
/// <remarks>
/// 任务绑定是 TASK 状态；人工接管是应用层命令。这里只回答问题，
/// 不修改任务、路径、预约或机器人状态。
/// </remarks>
public static class ManualTakeoverPolicy
{
    /// <summary>判断指定机器人是否被未终结任务占用。</summary>
    public static ManualTakeoverDecision Evaluate(
        string robotId,
        IEnumerable<SortingTask> tasks)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        ArgumentNullException.ThrowIfNull(tasks);

        foreach (SortingTask task in tasks)
        {
            if (task is null)
            {
                throw new ArgumentException(
                    "任务集合不得包含 null 元素。",
                    nameof(tasks));
            }

            if (task.IsTerminal ||
                !string.Equals(task.AssignedRobotId, robotId, StringComparison.Ordinal))
            {
                continue;
            }

            return Reject(task);
        }

        return ManualTakeoverDecision.Allowed;
    }

    /// <summary>基于任务快照判断指定机器人是否允许被人工接管。</summary>
    public static ManualTakeoverDecision Evaluate(
        string robotId,
        IEnumerable<SortingTaskSnapshot> tasks)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        ArgumentNullException.ThrowIfNull(tasks);

        foreach (SortingTaskSnapshot task in tasks)
        {
            if (task.IsTerminal ||
                !string.Equals(task.AssignedRobotId, robotId, StringComparison.Ordinal))
            {
                continue;
            }

            return new ManualTakeoverDecision(
                false,
                task.AssignedRobotId,
                task.TaskId,
                task.State);
        }

        return ManualTakeoverDecision.Allowed;
    }

    /// <summary>判断是否存在任何未终结且已绑定机器人的任务。</summary>
    public static ManualTakeoverDecision EvaluateAny(IEnumerable<SortingTask> tasks)
    {
        ArgumentNullException.ThrowIfNull(tasks);

        foreach (SortingTask task in tasks)
        {
            if (task is null)
            {
                throw new ArgumentException(
                    "任务集合不得包含 null 元素。",
                    nameof(tasks));
            }

            if (!task.IsTerminal && task.AssignedRobotId is not null)
            {
                return Reject(task);
            }
        }

        return ManualTakeoverDecision.Allowed;
    }

    private static ManualTakeoverDecision Reject(SortingTask task) =>
        new(false, task.AssignedRobotId, task.TaskId, task.State);
}
