namespace RobotSim.Core;

/// <summary>人工命令结果中的稳定码、说明和标识边界。</summary>
internal static class ManualResultMetadata
{
    public const int MaxCodeCharacters = 128;
    public const int MaxDetailCharacters = 4_096;
    public const int MaxIdentifierCharacters = 128;

    public static string RequireCode(string code, string parameterName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code, parameterName);
        if (code.Length > MaxCodeCharacters ||
            code.Any(char.IsControl) ||
            !string.Equals(code, code.Trim(), StringComparison.Ordinal))
        {
            throw new ArgumentException(
                $"稳定码必须规范化、最多 {MaxCodeCharacters} 字符且不含控制字符。",
                parameterName);
        }

        return code;
    }

    public static string RequireDetail(string detail, string parameterName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(detail, parameterName);
        if (detail.Length > MaxDetailCharacters ||
            detail.Any(char.IsControl) ||
            !string.Equals(detail, detail.Trim(), StringComparison.Ordinal))
        {
            throw new ArgumentException(
                $"说明必须规范化、最多 {MaxDetailCharacters} 字符且不含控制字符。",
                parameterName);
        }

        return detail;
    }

    public static string? OptionalIdentifier(
        string? identifier,
        string parameterName)
    {
        if (identifier is null)
        {
            return null;
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(identifier, parameterName);
        if (identifier.Length > MaxIdentifierCharacters ||
            identifier.Any(char.IsControl) ||
            !string.Equals(
                identifier,
                identifier.Trim(),
                StringComparison.Ordinal))
        {
            throw new ArgumentException(
                $"标识必须规范化、最多 {MaxIdentifierCharacters} 字符且不含控制字符。",
                parameterName);
        }

        return identifier;
    }
}
