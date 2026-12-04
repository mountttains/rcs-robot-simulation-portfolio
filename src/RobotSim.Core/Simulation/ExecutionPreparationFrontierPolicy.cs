namespace RobotSim.Core.Simulation;

/// <summary>等待执行的机器人候选；只用于选择哪一个机器人获得完整候选路径。</summary>
public readonly record struct ExecutionPreparationCandidate(
    string RobotId,
    int DispatchOrder,
    long WaitingSinceTick,
    int TaskPriority);

/// <summary>路径准备前沿选择端口；不得修改机器人、任务或交通状态。</summary>
public interface IExecutionPreparationFrontierPolicy
{
    ExecutionPreparationCandidate SelectFrontier(
        IReadOnlyList<ExecutionPreparationCandidate> candidates);
}

/// <summary>路径准备前沿策略的可选稳定身份。</summary>
public interface IExecutionPreparationFrontierPolicyIdentity : IPolicyIdentity
{
}

/// <summary>默认策略：按稳定车队调度顺序选择。</summary>
public sealed class FirstAwaitingExecutionFrontierPolicy
    : IExecutionPreparationFrontierPolicy,
      IExecutionPreparationFrontierPolicyIdentity
{
    public string PolicyId => nameof(FirstAwaitingExecutionFrontierPolicy);

    public ExecutionPreparationCandidate SelectFrontier(
        IReadOnlyList<ExecutionPreparationCandidate> candidates)
    {
        ExecutionPreparationFrontierRequestValidation.Validate(candidates);
        return candidates
            .OrderBy(candidate => candidate.DispatchOrder)
            .ThenBy(candidate => candidate.RobotId, StringComparer.Ordinal)
            .First();
    }
}

/// <summary>候选策略：长等待优先，平手按车队顺序。</summary>
public sealed class LongestWaitingExecutionFrontierPolicy
    : IExecutionPreparationFrontierPolicy,
      IExecutionPreparationFrontierPolicyIdentity
{
    public string PolicyId => nameof(LongestWaitingExecutionFrontierPolicy);

    public ExecutionPreparationCandidate SelectFrontier(
        IReadOnlyList<ExecutionPreparationCandidate> candidates)
    {
        ExecutionPreparationFrontierRequestValidation.Validate(candidates);
        return candidates
            .OrderBy(candidate => candidate.WaitingSinceTick)
            .ThenBy(candidate => candidate.DispatchOrder)
            .ThenBy(candidate => candidate.RobotId, StringComparer.Ordinal)
            .First();
    }
}

/// <summary>候选策略：当前任务优先级最高者获得准备，平手按车队顺序。</summary>
public sealed class HighestTaskPriorityExecutionFrontierPolicy
    : IExecutionPreparationFrontierPolicy,
      IExecutionPreparationFrontierPolicyIdentity
{
    public string PolicyId => nameof(HighestTaskPriorityExecutionFrontierPolicy);

    public ExecutionPreparationCandidate SelectFrontier(
        IReadOnlyList<ExecutionPreparationCandidate> candidates)
    {
        ExecutionPreparationFrontierRequestValidation.Validate(candidates);
        return candidates
            .OrderByDescending(candidate => candidate.TaskPriority)
            .ThenBy(candidate => candidate.DispatchOrder)
            .ThenBy(candidate => candidate.RobotId, StringComparer.Ordinal)
            .First();
    }
}

internal static class ExecutionPreparationFrontierRequestValidation
{
    public static void Validate(
        IReadOnlyList<ExecutionPreparationCandidate>? candidates)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        if (candidates.Count == 0)
        {
            throw new InvalidOperationException(
                "没有可选的路径准备前沿。");
        }

        var robotIds = new HashSet<string>(StringComparer.Ordinal);
        for (int index = 0; index < candidates.Count; index++)
        {
            ExecutionPreparationCandidate candidate = candidates[index];
            if (string.IsNullOrWhiteSpace(candidate.RobotId) ||
                candidate.RobotId.Length > 128 ||
                candidate.RobotId.Any(char.IsControl) ||
                candidate.DispatchOrder < 0 ||
                candidate.WaitingSinceTick < 0 ||
                !robotIds.Add(candidate.RobotId))
            {
                throw new ArgumentException(
                    $"路径准备候选[{index}]缺少有效机器人编号、非负调度序/等待 tick，或包含重复机器人。",
                    nameof(candidates));
            }
        }
    }
}
