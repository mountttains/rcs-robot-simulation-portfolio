using RobotSim.Core.Metrics;

namespace RobotSim.Core.Persistence;

/// <summary>派生实验比较结果的持久化端口。</summary>
public interface IExperimentComparisonStore
{
    Task SaveAsync(
        string destination,
        IReadOnlyList<ExperimentComparisonReport> reports,
        ExperimentComparisonSummary summary,
        CancellationToken cancellationToken = default);
}

/// <summary>JSON 文件适配器：同目录临时文件成功后原子替换。</summary>
public sealed class JsonExperimentComparisonStore : IExperimentComparisonStore
{
    public async Task SaveAsync(
        string destination,
        IReadOnlyList<ExperimentComparisonReport> reports,
        ExperimentComparisonSummary summary,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destination);
        ArgumentNullException.ThrowIfNull(reports);
        ArgumentNullException.ThrowIfNull(summary);
        await AtomicTextFileWriter.WriteAllTextAsync(
            destination,
            ExperimentComparisonExporter.Serialize(reports, summary),
            ExperimentComparisonDocumentReader.MaxDocumentBytes,
            "比较结果",
            cancellationToken);
    }
}
