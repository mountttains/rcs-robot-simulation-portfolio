using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RobotSim.Core.Persistence;

public interface ITaskFlowStore
{
    Task SaveAsync(
        string destination,
        TaskFlowSnapshot snapshot,
        CancellationToken cancellationToken = default);

    Task<TaskFlowSnapshot> ReadAsync(
        string source,
        CancellationToken cancellationToken = default);
}

/// <summary>任务流 JSON 文件适配器；写入前回读，落盘使用原子替换。</summary>
public sealed class JsonTaskFlowStore : ITaskFlowStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public async Task SaveAsync(
        string destination,
        TaskFlowSnapshot snapshot,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destination);
        ArgumentNullException.ThrowIfNull(snapshot);

        string json = JsonSerializer.Serialize(snapshot, Options);
        _ = TaskFlowDocumentReader.Read(json);
        await AtomicTextFileWriter.WriteAllTextAsync(
            destination,
            json,
            TaskFlowDocumentReader.MaxDocumentBytes,
            "任务流快照",
            cancellationToken);
    }

    public Task<TaskFlowSnapshot> ReadAsync(
        string source,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        return TaskFlowDocumentReader.ReadAsync(
            source,
            cancellationToken);
    }
}

