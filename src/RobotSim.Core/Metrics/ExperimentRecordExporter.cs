using System.Runtime.InteropServices;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using RobotSim.Core.Dispatch;
using RobotSim.Core.Persistence;
using RobotSim.Core.Simulation;

namespace RobotSim.Core.Metrics;

/// <summary>
/// 实验记录格式版本。v2 增加实验编号、关联 ADR、实际运行配置和采样点。
/// </summary>
/// <remarks>
/// v1 是 2026-12-02 的内部候选格式，只有场景、机器人数量与算法名称，无法证明记录来自哪次实验。
/// v2 保持 JSON 根对象与快照兼容，但新增字段语义；当前仍属<strong>暂定格式</strong>，
/// 在实验结论真正用于 ADR 前仍需人工评审字段集合与留存策略。
/// </remarks>
public static class ExperimentRecordFormat
{
    public const string CurrentVersion = "rcs-experiment-v2";
}

/// <summary>
/// 实验编号与 ADR 编号的格式规则。
/// </summary>
/// <remarks>
/// 实验编号必须先登记在 <c>docs/04-validation/算法实验/README.md</c>。
/// 本类型只能校验编号形状，无法判断编号是否已登记；运行时仍由导出对话框要求操作者填写。
/// <c>EXP-0001</c> 是模板编号，不允许作为一次实际导出的实验编号。
/// </remarks>
public static class ExperimentIdentifier
{
    public static string NormalizeExperimentId(string experimentId)
    {
        string normalized = Normalize(experimentId, "EXP-", nameof(experimentId));
        if (normalized == "EXP-0001")
        {
            throw new ArgumentException("EXP-0001 是模板编号，不能用于实际实验导出。", nameof(experimentId));
        }

        return normalized;
    }

    public static string NormalizeAdrId(string adrId) =>
        Normalize(adrId, "ADR-", nameof(adrId));

    public static IReadOnlyList<string> NormalizeAdrIds(IEnumerable<string> adrIds)
    {
        ArgumentNullException.ThrowIfNull(adrIds);

        string[] normalized = adrIds
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Select(NormalizeAdrId)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();

        if (normalized.Length == 0)
        {
            throw new ArgumentException("实验记录必须关联至少一个 ADR。", nameof(adrIds));
        }

        return Array.AsReadOnly(normalized);
    }

    private static string Normalize(string value, string prefix, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException($"编号不能为空，格式必须为 {prefix}NNNN。", parameterName);
        }

        string normalized = value.Trim().ToUpperInvariant();
        if (normalized.Length != prefix.Length + 4
            || !normalized.StartsWith(prefix, StringComparison.Ordinal)
            || !ContainsOnlyAsciiDigits(normalized.AsSpan(prefix.Length)))
        {
            throw new ArgumentException($"编号格式必须为 {prefix}NNNN，实际为 {value}。", parameterName);
        }

        return normalized;
    }

    private static bool ContainsOnlyAsciiDigits(ReadOnlySpan<char> value)
    {
        foreach (char character in value)
        {
            if (character is < '0' or > '9')
            {
                return false;
            }
        }

        return value.Length > 0;
    }
}

/// <summary>地图的稳定摘要，不复制障碍或站点集合。</summary>
public sealed record ExperimentMapSummary(
    int Rows,
    int Columns,
    double CellSizeMeters,
    int ObstacleCount,
    int WalkableCellCount,
    int StationCount,
    int ZoneCount);

/// <summary>任务层实验参数。</summary>
public sealed record ExperimentTaskProfile(
    int MaxTasksPerRobot,
    double? NoProgressTimeoutSeconds,
    int StandbyCellCount,
    bool RelayAfterDrop,
    bool AutoIssueEnabled);

/// <summary>
/// 一次运行实际生效的配置。由场景所有者在拍末或命令完成后采集，不在 UI 侧拼接。
/// </summary>
public sealed record ExperimentExecutionProfile(
    string ScenarioId,
    string ScenarioName,
    int? GenerationSeed,
    ExperimentMapSummary Map,
    int RobotCount,
    string PathPlanner,
    string TrafficPolicy,
    FleetTuningOptions FleetTuning,
    ExperimentTaskProfile Task,
    double MaxSpeedMps,
    double AccelerationMps2,
    double AngularSpeedDegPerSec);

/// <summary>导出环境的可追溯元数据。</summary>
public sealed record ExperimentEnvironment(
    string CoreAssemblyVersion,
    string RuntimeVersion,
    string OperatingSystem,
    string ProcessArchitecture);

/// <summary>
/// 实验记录的元数据清单。记录内容来自 <see cref="ExperimentExecutionProfile"/> 与拍末快照。
/// </summary>
public sealed record ExperimentManifest
{
    public ExperimentManifest(
        string formatVersion,
        string experimentId,
        DateTimeOffset recordedAtUtc,
        IReadOnlyList<string> linkedAdrIds,
        ExperimentExecutionProfile execution,
        ExperimentEnvironment environment,
        string? notes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(formatVersion);
        ArgumentNullException.ThrowIfNull(execution);
        ArgumentNullException.ThrowIfNull(environment);

        FormatVersion = formatVersion;
        ExperimentId = ExperimentIdentifier.NormalizeExperimentId(experimentId);
        RecordedAtUtc = recordedAtUtc;
        LinkedAdrIds = ExperimentIdentifier.NormalizeAdrIds(linkedAdrIds);
        Execution = execution;
        Environment = environment;
        Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
    }

    public string FormatVersion { get; }

    public string ExperimentId { get; }

    public DateTimeOffset RecordedAtUtc { get; }

    public IReadOnlyList<string> LinkedAdrIds { get; }

    public ExperimentExecutionProfile Execution { get; }

    public ExperimentEnvironment Environment { get; }

    public string? Notes { get; }
}

/// <summary>实验记录根对象。</summary>
public sealed record ExperimentRecord(
    ExperimentManifest Manifest,
    SortingRuntimeSnapshot Snapshot);

/// <summary>把当前不可变场景快照导出为 JSON 实验记录。</summary>
public static class ExperimentRecordExporter
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly ExperimentEnvironment CurrentEnvironment = new(
        typeof(ExperimentRecordFormat).Assembly.GetName().Version?.ToString() ?? "unknown",
        Environment.Version.ToString(),
        RuntimeInformation.OSDescription,
        RuntimeInformation.ProcessArchitecture.ToString());

    /// <summary>
    /// 从场景拍末快照构建清单。实验编号与 ADR 编号均由调用方明确提供并在此校验。
    /// </summary>
    public static ExperimentManifest CreateManifest(
        SortingRuntimeSnapshot snapshot,
        string experimentId,
        IEnumerable<string> linkedAdrIds,
        string? notes = null,
        DateTimeOffset? recordedAtUtc = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        return new ExperimentManifest(
            ExperimentRecordFormat.CurrentVersion,
            experimentId,
            recordedAtUtc ?? DateTimeOffset.UtcNow,
            ExperimentIdentifier.NormalizeAdrIds(linkedAdrIds),
            snapshot.ExecutionProfile,
            CurrentEnvironment,
            notes);
    }

    public static string Serialize(
        ExperimentManifest manifest,
        SortingRuntimeSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(snapshot);

        return JsonSerializer.Serialize(new ExperimentRecord(manifest, snapshot), Options);
    }

    /// <summary>原子写入：先写临时文件，再替换目标文件；失败时尽力清理临时文件。</summary>
    public static async Task SaveAsync(
        string path,
        ExperimentManifest manifest,
        SortingRuntimeSnapshot snapshot,
        CancellationToken cancellationToken = default)
    {
        var store = new JsonExperimentRecordStore();
        await store.SaveAsync(path, manifest, snapshot, cancellationToken);
    }
}
