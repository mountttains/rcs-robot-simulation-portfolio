using RobotSim.Core.Dispatch;
using RobotSim.Core.Metrics;

namespace RobotSim.Core.Persistence;

/// <summary>实验记录持久化端口。STAT 生成内容，ADPT 决定保存介质。</summary>
public interface IExperimentRecordStore
{
    Task SaveAsync(
        string destination,
        ExperimentManifest manifest,
        SortingRuntimeSnapshot snapshot,
        CancellationToken cancellationToken = default);
}

/// <summary>JSON 文件适配器。先写同目录临时文件，再原子替换目标。</summary>
public sealed class JsonExperimentRecordStore : IExperimentRecordStore
{
    public async Task SaveAsync(
        string destination,
        ExperimentManifest manifest,
        SortingRuntimeSnapshot snapshot,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destination);
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(snapshot);
        await AtomicTextFileWriter.WriteAllTextAsync(
            destination,
            ExperimentRecordExporter.Serialize(manifest, snapshot),
            ExperimentRecordReader.MaxDocumentBytes,
            "实验记录",
            cancellationToken);
    }
}
