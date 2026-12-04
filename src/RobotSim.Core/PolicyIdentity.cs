namespace RobotSim.Core;

/// <summary>可替换决策实现的可选稳定身份。</summary>
public interface IPolicyIdentity
{
    string PolicyId { get; }
}

/// <summary>策略身份的共享文本边界与兼容回退。</summary>
public static class PolicyIdentityText
{
    public const int MaxPolicyIdLength = 256;

    public static string Describe(object policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        return policy is IPolicyIdentity identified
            ? Normalize(identified.PolicyId, nameof(policy))
            : Normalize(policy.GetType().Name, nameof(policy));
    }

    public static string Normalize(
        string? value,
        string parameterName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, parameterName);
        if (value.Any(char.IsControl))
        {
            throw new ArgumentException(
                "策略标识不得包含控制字符。",
                parameterName);
        }

        string normalized = value.Trim();
        if (normalized.Length > MaxPolicyIdLength)
        {
            throw new ArgumentException(
                $"策略标识不得超过 {MaxPolicyIdLength} 个字符。",
                parameterName);
        }

        return normalized;
    }
}
