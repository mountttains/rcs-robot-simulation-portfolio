using System.Globalization;
using System.Text;

namespace RobotSim.Core.Adapters.Wes;

/// <summary>
/// 为进程内已受理缓存生成无碰撞歧义的命令身份。
/// </summary>
/// <remarks>
/// 该身份只用于同一请求号的重放比较，不是持久化哈希，也不替代
/// 可靠存储层的请求哈希。所有字段采用长度前缀编码，避免分隔符碰撞。
/// </remarks>
public static class WesCommandExecutionIdentity
{
    public static string Create(WesOutboxCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(command.Metadata);

        var builder = new StringBuilder();
        Append(builder, "v1");
        Append(builder, command.PrincipalId);
        Append(builder, ((int)command.Operation).ToString(
            CultureInfo.InvariantCulture));
        Append(builder, command.RequestId);
        Append(builder, command.ExternalTaskId);
        Append(builder, command.PickupStationId);
        Append(builder, command.DropStationId);
        Append(builder, command.Priority.ToString(
            CultureInfo.InvariantCulture));
        Append(builder, command.Deadline?.ToString(
            "O",
            CultureInfo.InvariantCulture));
        Append(builder, command.RequestedAt.ToString(
            "O",
            CultureInfo.InvariantCulture));
        Append(builder, command.Metadata.Count.ToString(
            CultureInfo.InvariantCulture));
        foreach ((string key, string value) in command.Metadata
                     .OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            Append(builder, key);
            Append(builder, value);
        }

        return builder.ToString();
    }

    private static void Append(StringBuilder builder, string? value)
    {
        if (value is null)
        {
            builder.Append("-1:");
            return;
        }

        builder
            .Append(value.Length.ToString(CultureInfo.InvariantCulture))
            .Append(':')
            .Append(value);
    }
}
