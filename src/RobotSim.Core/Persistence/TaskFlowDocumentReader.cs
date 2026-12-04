using System.Text;
using System.Text.Json;

namespace RobotSim.Core.Persistence;

/// <summary>独立读取并校验版本化任务流快照。</summary>
public static class TaskFlowDocumentReader
{
    public const int MaxDocumentBytes = 16 * 1024 * 1024;

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        AllowDuplicateProperties = false,
    };

    public static TaskFlowSnapshot Read(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);
        if (Encoding.UTF8.GetByteCount(json) > MaxDocumentBytes)
        {
            throw new InvalidDataException(
                $"任务流快照超过 {MaxDocumentBytes} 字节上限。");
        }

        TaskFlowSnapshot? snapshot;
        try
        {
            snapshot = JsonSerializer.Deserialize<TaskFlowSnapshot>(
                json,
                Options);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException(
                "任务流快照不是有效的 JSON 或字段结构。",
                ex);
        }
        catch (ArgumentException ex)
        {
            throw new InvalidDataException(
                "任务流快照包含无效字段值。",
                ex);
        }

        return snapshot
            ?? throw new InvalidDataException("任务流快照根对象为空。");
    }

    public static async Task<TaskFlowSnapshot> ReadAsync(
        string path,
        CancellationToken cancellationToken = default)
    {
        string json = await BoundedTextFileReader.ReadAllTextAsync(
            path,
            MaxDocumentBytes,
            "任务流快照",
            cancellationToken);
        return Read(json);
    }
}

