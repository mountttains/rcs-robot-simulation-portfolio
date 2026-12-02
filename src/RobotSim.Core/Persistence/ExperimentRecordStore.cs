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

        string fullPath = Path.GetFullPath(destination);
        string? directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        string tempPath = fullPath + ".tmp";
        try
        {
            await File.WriteAllTextAsync(
                tempPath,
                ExperimentRecordExporter.Serialize(manifest, snapshot),
                cancellationToken);
            File.Move(tempPath, fullPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try
                {
                    File.Delete(tempPath);
                }
                catch (IOException)
                {
                    // 保留原始写入异常。
                }
                catch (UnauthorizedAccessException)
                {
                    // 保留原始写入异常。
                }
            }
        }
    }
}
