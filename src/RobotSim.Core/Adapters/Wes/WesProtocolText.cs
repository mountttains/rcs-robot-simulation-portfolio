using System.Globalization;

namespace RobotSim.Core.Adapters.Wes;

internal static class WesProtocolText
{
    public const int MaxIdentifierLength = 128;
    public const int MaxMessageLength = 4_096;

    public static string RequireIdentifier(
        string? value,
        string parameterName)
    {
        string? normalized = value?.Trim();
        if (!IsIdentifier(normalized))
        {
            throw new ArgumentException(
                "WES 协议标识不能为空、超过 128 字符或包含控制字符。",
                parameterName);
        }

        return normalized!;
    }

    public static string? NormalizeOptionalIdentifier(
        string? value,
        string parameterName)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return RequireIdentifier(value, parameterName);
    }

    public static (int Major, int Minor) RequireVersion(
        string? value,
        string parameterName)
    {
        string version = RequireIdentifier(value, parameterName);
        string[] parts = version.Split('.');
        if (parts.Length != 2
            || !int.TryParse(
                parts[0],
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out int major)
            || !int.TryParse(
                parts[1],
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out int minor)
            || major < 1)
        {
            throw new ArgumentException(
                "协议版本必须使用 major.minor 格式，major 至少为 1，minor 非负。",
                parameterName);
        }

        return (major, minor);
    }

    public static string RequireMessage(
        string? value,
        string parameterName)
    {
        if (!IsMessage(value))
        {
            throw new ArgumentException(
                "WES 响应消息不能为空、超过 4096 字符或包含控制字符。",
                parameterName);
        }

        return value!.Trim();
    }

    public static string NormalizeDiagnostic(
        string? value,
        string fallback)
    {
        string source = string.IsNullOrWhiteSpace(value)
            ? fallback
            : value;
        var builder = new System.Text.StringBuilder(
            Math.Min(source.Length, MaxMessageLength));
        foreach (char character in source)
        {
            if (builder.Length == MaxMessageLength - 1)
            {
                builder.Append('…');
                break;
            }

            builder.Append(char.IsControl(character) ? ' ' : character);
        }

        string normalized = builder.ToString().Trim();
        return normalized.Length == 0 ? fallback : normalized;
    }

    public static bool IsIdentifier(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Length <= MaxIdentifierLength
        && value.All(character => !char.IsControl(character))
        && string.Equals(
            value,
            value.Trim(),
            StringComparison.Ordinal);

    public static bool IsMessage(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Length <= MaxMessageLength
        && value.All(character => !char.IsControl(character));
}
