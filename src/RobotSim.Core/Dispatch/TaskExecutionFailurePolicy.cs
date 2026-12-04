using RobotSim.Core.Simulation;
using RobotSim.Core.Tasks;

namespace RobotSim.Core.Dispatch;

/// <summary>已分配机器人的执行结果所对应的任务处置。</summary>
public enum TaskExecutionFailureDisposition
{
    // Keep zero outside the enum so a missing policy result cannot silently
    // become the legacy "wait for timeout" decision.
    WaitForTimeout = 1,
    FailTask = 2,
    ReassignBeforePickup = 3,
}

/// <summary>一次执行失败处置请求。</summary>
public sealed record TaskExecutionFailureContext
{
    public TaskExecutionFailureContext(
        SortingTask task,
        AgvSnapshot robot,
        PathExecutionOutcome failure)
    {
        Task = task ?? throw new ArgumentNullException(nameof(task));
        Robot = robot with
        {
            RemainingPath = robot.RemainingPath is null
                ? null!
                : Array.AsReadOnly(robot.RemainingPath.ToArray()),
            ReservedPath = robot.ReservedPath is null
                ? null
                : Array.AsReadOnly(robot.ReservedPath.ToArray()),
        };
        Failure = failure ?? throw new ArgumentNullException(nameof(failure));
    }

    public SortingTask Task { get; }

    public AgvSnapshot Robot { get; }

    public PathExecutionOutcome Failure { get; }
}

/// <summary>把 EXEC 失败事实映射为 TASK 处置；策略不得直接修改任务或机器人。</summary>
public interface ITaskExecutionFailurePolicy
{
    TaskExecutionFailureDisposition Decide(
        TaskExecutionFailureContext context);
}

/// <summary>默认策略：保留既有行为，由无进展超时决定任务终态。</summary>
public sealed class PreserveTaskExecutionFailurePolicy
    : ITaskExecutionFailurePolicy,
      ITaskPolicyIdentity
{
    public string PolicyId => nameof(PreserveTaskExecutionFailurePolicy);

    public TaskExecutionFailureDisposition Decide(
        TaskExecutionFailureContext context)
    {
        TaskExecutionFailureContextValidation.Validate(context);
        return TaskExecutionFailureDisposition.WaitForTimeout;
    }
}

/// <summary>
/// 候选策略：机器人尚未取货时释放任务并等待改派；取货后保持等待。
/// </summary>
/// <remarks>
/// 该策略不自动改派已取货任务，因为货物仍位于失败机器人上，
/// 不能仅凭任务状态把同一货物交给另一台空车。
/// </remarks>
public sealed class ReassignBeforePickupExecutionFailurePolicy
    : ITaskExecutionFailurePolicy,
      ITaskPolicyIdentity
{
    public string PolicyId => nameof(ReassignBeforePickupExecutionFailurePolicy);

    public TaskExecutionFailureDisposition Decide(
        TaskExecutionFailureContext context)
    {
        TaskExecutionFailureContextValidation.Validate(context);
        return context.Task.State == TaskState.ToPickup
            ? TaskExecutionFailureDisposition.ReassignBeforePickup
            : TaskExecutionFailureDisposition.WaitForTimeout;
    }
}

internal static class TaskExecutionFailureContextValidation
{
    public static void Validate(TaskExecutionFailureContext? context)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(context.Task);
        ArgumentNullException.ThrowIfNull(context.Failure);
        if (!TaskPolicyRequestValidation.IsIdentifier(
                context.Task.TaskId)
            || !TaskPolicyRequestValidation.IsIdentifier(
                context.Task.PickupStationId)
            || !TaskPolicyRequestValidation.IsIdentifier(
                context.Task.DropStationId)
            || context.Task.IsTerminal
            || context.Task.AssignedRobotId is not { } assignedRobotId
            || !TaskPolicyRequestValidation.IsIdentifier(assignedRobotId)
            || !TaskPolicyRequestValidation.IsIdentifier(
                context.Robot.RobotId)
            || context.Robot.RemainingPath is null
            || !string.Equals(
                assignedRobotId,
                context.Robot.RobotId,
                StringComparison.Ordinal))
        {
            throw new ArgumentException(
                "执行失败上下文必须绑定同一台机器人的非终态任务。",
                nameof(context));
        }

        PathExecutionOutcome failure = context.Failure;
        if (failure.Kind != PathExecutionOutcomeKind.Failed
            || failure.Sequence <= 0
            || !TaskEventTrace.IsValidCode(failure.Code)
            || string.IsNullOrWhiteSpace(failure.Code)
            || !TaskEventTrace.IsValidDetail(failure.Reason)
            || string.IsNullOrWhiteSpace(failure.Reason)
            || (failure.Cell is { } cell
                && (cell.Row < 0 || cell.Column < 0))
            || (!context.Robot.HasValidCell
                && failure.Cell is not null))
        {
            throw new ArgumentException(
                "执行失败上下文缺少有效失败结果。",
                nameof(context));
        }

        if (context.Robot.ExecutionOutcome is not { } robotOutcome ||
            !robotOutcome.Equals(failure) ||
            failure.Cell is { } failureCell &&
            (context.Robot.ValidCell is not { } robotCell ||
             failureCell != robotCell))
        {
            throw new ArgumentException(
                "执行失败结果必须与机器人快照中的失败事实及当前格一致。",
                nameof(context));
        }
    }
}
