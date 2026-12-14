using System.Globalization;
using RobotSim.Core.Tasks;

namespace RobotSim.Core.Dispatch;

/// <summary>一次任务优先级选择请求；任务集合由调用方提供为只读快照。</summary>
public sealed record TaskPriorityRequest
{
    private IReadOnlyList<SortingTask> _eligibleTasks =
        Array.Empty<SortingTask>();

    public TaskPriorityRequest(
        IReadOnlyList<SortingTask> EligibleTasks,
        double NowSeconds)
    {
        this.EligibleTasks = EligibleTasks;
        this.NowSeconds = NowSeconds;
    }

    public IReadOnlyList<SortingTask> EligibleTasks
    {
        get => _eligibleTasks;
        init => _eligibleTasks = value is null
            ? throw new ArgumentNullException(nameof(value))
            : Array.AsReadOnly(value.ToArray());
    }

    public double NowSeconds { get; init; }

    public void Deconstruct(
        out IReadOnlyList<SortingTask> EligibleTasks,
        out double NowSeconds)
    {
        EligibleTasks = this.EligibleTasks;
        NowSeconds = this.NowSeconds;
    }
}

/// <summary>任务优先级策略端口。只选择下一项任务，不修改任务或机器人状态。</summary>
public interface ITaskPriorityPolicy
{
    /// <summary>返回下一项可分配任务；空集合时返回 null。</summary>
    SortingTask? SelectNextTask(TaskPriorityRequest request);
}

/// <summary>默认 FIFO 策略：创建时刻最早者优先，同刻按任务编号稳定排序。</summary>
public sealed class FifoTaskPriorityPolicy
    : ITaskPriorityPolicy,
      ITaskPolicyIdentity
{
    public string PolicyId => nameof(FifoTaskPriorityPolicy);

    public SortingTask? SelectNextTask(TaskPriorityRequest request)
    {
        TaskPriorityRequestValidation.Validate(request);
        return request.EligibleTasks
            .OrderBy(task => task.CreatedSeconds)
            .ThenBy(task => task.TaskId, StringComparer.Ordinal)
            .FirstOrDefault();
    }
}

/// <summary>
/// 候选策略：高优先级优先，同优先级再按 FIFO。
/// </summary>
/// <remarks>
/// 该策略不是当前默认策略；EXP-0011/0022 的有限实验仍存在吞吐回退，尚未证明抢占或长期公平性收益。
/// </remarks>
public sealed class HighestPriorityThenFifoTaskPriorityPolicy
    : ITaskPriorityPolicy,
      ITaskPolicyIdentity
{
    public string PolicyId => nameof(HighestPriorityThenFifoTaskPriorityPolicy);

    public SortingTask? SelectNextTask(TaskPriorityRequest request)
    {
        TaskPriorityRequestValidation.Validate(request);
        return request.EligibleTasks
            .OrderByDescending(task => task.Priority)
            .ThenBy(task => task.CreatedSeconds)
            .ThenBy(task => task.TaskId, StringComparer.Ordinal)
            .FirstOrDefault();
    }
}

/// <summary>
/// 候选策略：基础优先级按等待秒数老化，抑制持续高优先级任务造成的饥饿。
/// </summary>
/// <remarks>
/// 仅用于有限实验，不改变默认 FIFO。老化率使用每秒增加的等效优先级点数；
/// 平手继续按创建时刻和任务编号稳定排序。
/// </remarks>
public sealed class AgingPriorityTaskPriorityPolicy(
    double priorityPointsPerSecond)
    : ITaskPriorityPolicy,
      ITaskPolicyIdentity
{
    public double PriorityPointsPerSecond { get; } =
        double.IsFinite(priorityPointsPerSecond) &&
        priorityPointsPerSecond > 0.0
            ? priorityPointsPerSecond
            : throw new ArgumentOutOfRangeException(
                nameof(priorityPointsPerSecond),
                "优先级老化率必须为有限正数。");

    public string PolicyId =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"{nameof(AgingPriorityTaskPriorityPolicy)}" +
            $"(priorityPointsPerSecond={PriorityPointsPerSecond.ToString("0.###", CultureInfo.InvariantCulture)})");

    public SortingTask? SelectNextTask(TaskPriorityRequest request)
    {
        TaskPriorityRequestValidation.Validate(request);
        return request.EligibleTasks
            .OrderByDescending(task =>
                Score(task, request.NowSeconds))
            .ThenBy(task => task.CreatedSeconds)
            .ThenBy(task => task.TaskId, StringComparer.Ordinal)
            .FirstOrDefault();
    }

    private double Score(SortingTask task, double nowSeconds)
    {
        double waitSeconds = Math.Max(
            0.0,
            nowSeconds - task.CreatedSeconds);
        double agedPriority = waitSeconds * PriorityPointsPerSecond;
        if (!double.IsFinite(agedPriority) ||
            agedPriority > double.MaxValue - task.Priority)
        {
            return double.MaxValue;
        }

        return task.Priority + agedPriority;
    }
}

internal static class TaskPriorityRequestValidation
{
    public static void Validate(TaskPriorityRequest? request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.EligibleTasks);
        if (!double.IsFinite(request.NowSeconds)
            || request.NowSeconds < 0.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(request),
                request.NowSeconds,
                "任务优先级选择时刻必须是非负有限数值。");
        }

        var taskIds = new HashSet<string>(StringComparer.Ordinal);
        for (int index = 0; index < request.EligibleTasks.Count; index++)
        {
            SortingTask? task = request.EligibleTasks[index];
            if (task is null)
            {
                throw new ArgumentException(
                    $"候选任务[{index}]为 null。",
                    nameof(request));
            }

            if (!TaskPolicyRequestValidation.IsIdentifier(task.TaskId)
                || !TaskPolicyRequestValidation.IsIdentifier(
                    task.PickupStationId)
                || !TaskPolicyRequestValidation.IsIdentifier(
                    task.DropStationId))
            {
                throw new ArgumentException(
                    $"候选任务[{index}] {task.TaskId} 缺少有效任务号或站点。",
                    nameof(request));
            }

            if (task.State is not (
                    TaskState.Created or
                    TaskState.AwaitingReassignment))
            {
                throw new ArgumentException(
                    $"候选任务[{index}] {task.TaskId} 处于不可分配状态 " +
                    $"{task.State}。",
                    nameof(request));
            }

            if (!double.IsFinite(task.CreatedSeconds)
                || task.CreatedSeconds < 0.0
                || task.CreatedSeconds > request.NowSeconds)
            {
                throw new ArgumentException(
                    $"候选任务[{index}] {task.TaskId} 创建时刻 " +
                    $"{task.CreatedSeconds:R} 不在 " +
                    $"[0, {request.NowSeconds:R}] 内。",
                    nameof(request));
            }

            if (!taskIds.Add(task.TaskId))
            {
                throw new ArgumentException(
                    $"候选任务编号 {task.TaskId} 重复。",
                    nameof(request));
            }
        }
    }
}
