namespace RobotSim.Core.Dispatch;

/// <summary>可选的稳定任务策略身份；外部实现应提供可追溯且包含关键参数的标识。</summary>
public interface ITaskPolicyIdentity : IPolicyIdentity
{
}

/// <summary>为实验记录生成稳定、可用于比较的任务策略标识。</summary>
public static class TaskPolicyIdentity
{
    public const int MaxPolicyIdLength =
        PolicyIdentityText.MaxPolicyIdLength;

    public static string Describe(object policy)
        => PolicyIdentityText.Describe(policy);

    internal static string NormalizePolicyId(
        string? value,
        string parameterName) =>
        PolicyIdentityText.Normalize(value, parameterName);
}

internal static class TaskPolicyRequestValidation
{
    internal const int MaxIdentifierCharacters = 128;

    internal static bool IsIdentifier(string? value) =>
        !string.IsNullOrWhiteSpace(value) &&
        value.Length <= MaxIdentifierCharacters &&
        value.All(character => !char.IsControl(character)) &&
        string.Equals(
            value,
            value.Trim(),
            StringComparison.Ordinal);
}

/// <summary>一次运行实际生效的五类任务策略标识。</summary>
public sealed record TaskPolicyProfile
{
    public TaskPolicyProfile(
        string assignmentPolicy,
        string returnPolicy,
        string priorityPolicy,
        string preemptionPolicy,
        string executionFailurePolicy)
    {
        AssignmentPolicy = TaskPolicyIdentity.NormalizePolicyId(
            assignmentPolicy,
            nameof(assignmentPolicy));
        ReturnPolicy = TaskPolicyIdentity.NormalizePolicyId(
            returnPolicy,
            nameof(returnPolicy));
        PriorityPolicy = TaskPolicyIdentity.NormalizePolicyId(
            priorityPolicy,
            nameof(priorityPolicy));
        PreemptionPolicy = TaskPolicyIdentity.NormalizePolicyId(
            preemptionPolicy,
            nameof(preemptionPolicy));
        ExecutionFailurePolicy = TaskPolicyIdentity.NormalizePolicyId(
            executionFailurePolicy,
            nameof(executionFailurePolicy));
    }

    public string AssignmentPolicy { get; }

    public string ReturnPolicy { get; }

    public string PriorityPolicy { get; }

    public string PreemptionPolicy { get; }

    public string ExecutionFailurePolicy { get; }

}
