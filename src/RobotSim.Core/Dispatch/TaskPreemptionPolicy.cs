using System.Globalization;
using RobotSim.Core.Tasks;

namespace RobotSim.Core.Dispatch;

/// <summary>一次任务抢占准入请求；两个任务均保持只读。</summary>
public sealed record TaskPreemptionRequest(
    SortingTask ActiveTask,
    SortingTask PendingTask,
    double NowSeconds,
    int RobotPreemptionCount = 0,
    double? RobotLastPreemptionSeconds = null);

/// <summary>一次任务抢占准入结果。</summary>
public readonly record struct TaskPreemptionDecision
{
    public TaskPreemptionDecision(bool allowed, string code)
    {
        TaskPreemptionDecisionValidation.ValidateCode(code);
        IsInitialized = true;
        Allowed = allowed;
        Code = code;
    }

    /// <summary>
    /// 显式构造结果才为 true。值类型的 default 不携带已校验决策码，
    /// 消费端必须拒绝，不能把它当成一次合法拒绝。
    /// </summary>
    public bool IsInitialized { get; }

    public bool Allowed { get; }

    public string Code { get; }

    public static TaskPreemptionDecision Reject(string code)
        => new(false, code);

    public static TaskPreemptionDecision Allow(string code = "ELIGIBLE")
        => new(true, code);
}

/// <summary>TASK 内部的任务抢占准入端口；只决策，不修改任务或机器人。</summary>
public interface ITaskPreemptionPolicy
{
    TaskPreemptionDecision Evaluate(TaskPreemptionRequest request);
}

/// <summary>默认策略：绝不抢占。</summary>
public sealed class NeverPreemptTaskPreemptionPolicy
    : ITaskPreemptionPolicy,
      ITaskPolicyIdentity
{
    public string PolicyId => nameof(NeverPreemptTaskPreemptionPolicy);

    public TaskPreemptionDecision Evaluate(TaskPreemptionRequest request)
    {
        TaskPreemptionRequestValidation.Validate(request);
        return TaskPreemptionDecision.Reject("PREEMPTION_DISABLED");
    }
}

/// <summary>
/// 候选策略：仅允许等待更高优先级任务时，抢占尚未取货且已经进入 ToPickup 的任务。
/// </summary>
public sealed class BeforePickupHigherPriorityTaskPreemptionPolicy(
    int minimumPriorityGap = 1)
    : ITaskPreemptionPolicy,
      ITaskPolicyIdentity
{
    public int MinimumPriorityGap { get; } =
        minimumPriorityGap >= 0
            ? minimumPriorityGap
            : throw new ArgumentOutOfRangeException(
                nameof(minimumPriorityGap),
                "最小优先级差不能为负数。");

    public string PolicyId =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"{nameof(BeforePickupHigherPriorityTaskPreemptionPolicy)}" +
            $"(minimumPriorityGap={MinimumPriorityGap})");

    public TaskPreemptionDecision Evaluate(TaskPreemptionRequest request)
    {
        TaskPreemptionRequestValidation.Validate(request);
        if (request.ActiveTask.State != TaskState.ToPickup)
        {
            return TaskPreemptionDecision.Reject("ACTIVE_NOT_BEFORE_PICKUP");
        }

        if (request.PendingTask.State is not (
            TaskState.Created or
            TaskState.AwaitingReassignment))
        {
            return TaskPreemptionDecision.Reject("PENDING_NOT_ASSIGNABLE");
        }

        if ((long)request.PendingTask.Priority -
                request.ActiveTask.Priority <
            MinimumPriorityGap)
        {
            return TaskPreemptionDecision.Reject("PRIORITY_GAP_TOO_SMALL");
        }

        return TaskPreemptionDecision.Allow("BEFORE_PICKUP_HIGHER_PRIORITY");
    }
}

/// <summary>
/// 候选策略：在取货前高优先级规则外增加每车预算、冷却和非瞬时任务约束。
/// </summary>
public sealed class BoundedBeforePickupHigherPriorityTaskPreemptionPolicy(
    int maximumPreemptionsPerRobot,
    double cooldownSeconds,
    double minimumActiveSeconds,
    int minimumPriorityGap = 1)
    : ITaskPreemptionPolicy,
      ITaskPolicyIdentity
{
    public int MaximumPreemptionsPerRobot { get; } =
        maximumPreemptionsPerRobot > 0
            ? maximumPreemptionsPerRobot
            : throw new ArgumentOutOfRangeException(
                nameof(maximumPreemptionsPerRobot),
                "每车抢占预算必须为正数。");

    public double CooldownSeconds { get; } =
        double.IsFinite(cooldownSeconds) && cooldownSeconds >= 0.0
            ? cooldownSeconds
            : throw new ArgumentOutOfRangeException(
                nameof(cooldownSeconds),
                "抢占冷却必须是非负有限数值。");

    public double MinimumActiveSeconds { get; } =
        double.IsFinite(minimumActiveSeconds) && minimumActiveSeconds >= 0.0
            ? minimumActiveSeconds
            : throw new ArgumentOutOfRangeException(
                nameof(minimumActiveSeconds),
                "最小执行时间必须是非负有限数值。");

    public int MinimumPriorityGap { get; } =
        minimumPriorityGap >= 0
            ? minimumPriorityGap
            : throw new ArgumentOutOfRangeException(
                nameof(minimumPriorityGap),
                "最小优先级差不能为负数。");

    public string PolicyId =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"{nameof(BoundedBeforePickupHigherPriorityTaskPreemptionPolicy)}" +
            $"(maximumPreemptionsPerRobot={MaximumPreemptionsPerRobot}," +
            $"cooldownSeconds={CooldownSeconds.ToString("0.###", CultureInfo.InvariantCulture)}," +
            $"minimumActiveSeconds={MinimumActiveSeconds.ToString("0.###", CultureInfo.InvariantCulture)}," +
            $"minimumPriorityGap={MinimumPriorityGap})");

    public TaskPreemptionDecision Evaluate(TaskPreemptionRequest request)
    {
        TaskPreemptionRequestValidation.Validate(request);
        if (request.RobotPreemptionCount >= MaximumPreemptionsPerRobot)
        {
            return TaskPreemptionDecision.Reject("PREEMPTION_BUDGET_EXHAUSTED");
        }

        if (request.RobotLastPreemptionSeconds is { } last &&
            request.NowSeconds - last < CooldownSeconds)
        {
            return TaskPreemptionDecision.Reject("PREEMPTION_COOLDOWN");
        }

        double activeSeconds =
            request.NowSeconds -
            (request.ActiveTask.StartedSeconds ?? request.NowSeconds);
        if (activeSeconds < MinimumActiveSeconds)
        {
            return TaskPreemptionDecision.Reject("ACTIVE_TASK_TOO_RECENT");
        }

        if (request.ActiveTask.State != TaskState.ToPickup)
        {
            return TaskPreemptionDecision.Reject("ACTIVE_NOT_BEFORE_PICKUP");
        }

        if (request.PendingTask.State is not (
            TaskState.Created or
            TaskState.AwaitingReassignment))
        {
            return TaskPreemptionDecision.Reject("PENDING_NOT_ASSIGNABLE");
        }

        if ((long)request.PendingTask.Priority -
                request.ActiveTask.Priority <
            MinimumPriorityGap)
        {
            return TaskPreemptionDecision.Reject("PRIORITY_GAP_TOO_SMALL");
        }

        return TaskPreemptionDecision.Allow("BOUNDED_BEFORE_PICKUP");
    }
}

internal static class TaskPreemptionDecisionValidation
{
    public static void ValidateCode(string? code)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        if (code.Length > 128 ||
            code.Any(char.IsControl) ||
            !string.Equals(code, code.Trim(), StringComparison.Ordinal))
        {
            throw new ArgumentException(
                "任务抢占决策码必须规范化为最多 128 个字符，且不得包含控制字符或首尾空白。",
                nameof(code));
        }
    }
}

internal static class TaskPreemptionRequestValidation
{
    public static void Validate(TaskPreemptionRequest? request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.ActiveTask);
        ArgumentNullException.ThrowIfNull(request.PendingTask);
        if (!TaskPolicyRequestValidation.IsIdentifier(
                request.ActiveTask.TaskId)
            || !TaskPolicyRequestValidation.IsIdentifier(
                request.PendingTask.TaskId)
            || string.Equals(
                request.ActiveTask.TaskId,
                request.PendingTask.TaskId,
                StringComparison.Ordinal)
            || !TaskPolicyRequestValidation.IsIdentifier(
                request.ActiveTask.PickupStationId)
            || !TaskPolicyRequestValidation.IsIdentifier(
                request.ActiveTask.DropStationId)
            || !TaskPolicyRequestValidation.IsIdentifier(
                request.PendingTask.PickupStationId)
            || !TaskPolicyRequestValidation.IsIdentifier(
                request.PendingTask.DropStationId))
        {
            throw new ArgumentException(
                "任务抢占请求包含无效、重复任务或站点标识。",
                nameof(request));
        }

        if (!double.IsFinite(request.NowSeconds)
            || request.NowSeconds < 0.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(request),
                request.NowSeconds,
                "抢占决策时刻必须是非负有限数值。");
        }

        if (request.RobotPreemptionCount < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(request),
                request.RobotPreemptionCount,
                "机器人抢占计数不能为负数。");
        }

        if (!double.IsFinite(request.ActiveTask.CreatedSeconds)
            || request.ActiveTask.CreatedSeconds < 0.0
            || request.ActiveTask.CreatedSeconds > request.NowSeconds
            || !double.IsFinite(request.PendingTask.CreatedSeconds)
            || request.PendingTask.CreatedSeconds < 0.0
            || request.PendingTask.CreatedSeconds > request.NowSeconds)
        {
            throw new ArgumentException(
                "抢占请求中的活动/待分配任务创建时刻必须在 0..当前时刻内。",
                nameof(request));
        }

        if (request.RobotLastPreemptionSeconds is { } lastPreemption &&
            (!double.IsFinite(lastPreemption)
             || lastPreemption < 0.0
             || lastPreemption > request.NowSeconds))
        {
            throw new ArgumentOutOfRangeException(
                nameof(request),
                lastPreemption,
                "最近抢占时刻必须是 0..当前时刻内的有限数值。");
        }

        if (request.ActiveTask.StartedSeconds is { } startedSeconds &&
            (!double.IsFinite(startedSeconds)
             || startedSeconds < request.ActiveTask.CreatedSeconds
             || startedSeconds > request.NowSeconds))
        {
            throw new ArgumentOutOfRangeException(
                nameof(request),
                startedSeconds,
                "活动任务开始时刻必须是 0..当前时刻内的有限数值。");
        }

        if (request.PendingTask.StartedSeconds is { } pendingStarted &&
            (!double.IsFinite(pendingStarted)
             || pendingStarted < request.PendingTask.CreatedSeconds
             || pendingStarted > request.NowSeconds))
        {
            throw new ArgumentOutOfRangeException(
                nameof(request),
                pendingStarted,
                "待分配任务历史开始时刻必须是创建到当前时刻之间的有限数值。");
        }
    }
}
