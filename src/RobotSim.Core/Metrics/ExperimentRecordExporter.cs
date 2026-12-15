using System.Runtime.InteropServices;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using RobotSim.Core.Dispatch;
using RobotSim.Core.Persistence;
using RobotSim.Core.Simulation;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Metrics;

/// <summary>
/// 实验记录格式版本。v3 允许机器人快照的无效 cell 以 null 表示。
/// </summary>
/// <remarks>
/// v1 是 2026-12-02 的内部候选格式，只有场景、机器人数量与算法名称，无法证明记录来自哪次实验。
/// v2 增加实验编号、关联 ADR、实际运行配置和采样点，并以 `(0,0)` 表示无效机器人格。
/// v3 保持根对象兼容，但无效机器人格写为 null；读取端兼容 v2。
/// 当前仍属<strong>暂定格式</strong>，
/// 在实验结论真正用于 ADR 前仍需人工评审字段集合与留存策略。
/// </remarks>
public static class ExperimentRecordFormat
{
    public const string CurrentVersion = "rcs-experiment-v3";
    public const string LegacyV2Version = "rcs-experiment-v2";

    public static bool IsSupported(string? version) =>
        string.Equals(version, CurrentVersion, StringComparison.Ordinal)
        || string.Equals(version, LegacyV2Version, StringComparison.Ordinal);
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
    bool AutoIssueEnabled,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    int? MinimumPickupServiceCapacity = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    int? MaximumPickupServiceCapacity = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    int? MinimumPickupQueueCellCount = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    int? MaximumPickupQueueCellCount = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    int? MinimumDropServiceCapacity = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    int? MaximumDropServiceCapacity = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    int? MinimumDropQueueCellCount = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    int? MaximumDropQueueCellCount = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? InitialRobotPlacementPolicy = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    int? InitialRobotPlacementSeed = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    int? MaxOpenTasks = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    int? TaskQueueDepthPerRobot = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    bool? IdleEvacuationEnabled = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    int? IdleEvacuationDelayTicks = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    int? IdleEvacuationBufferRadiusCells = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    RealtimeEtaShadowOptions? RealtimeEtaShadow = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    bool? TimeWindowLeaseEnabled = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    TimeWindowLeaseOptions? TimeWindowLease = null)
{
    internal void Validate()
    {
        if (IdleEvacuationDelayTicks is { } delay &&
            delay is < 0 or > 600)
        {
            throw new ArgumentOutOfRangeException(
                nameof(IdleEvacuationDelayTicks));
        }
        if (IdleEvacuationBufferRadiusCells is { } radius &&
            radius is < 1 or > 100)
        {
            throw new ArgumentOutOfRangeException(
                nameof(IdleEvacuationBufferRadiusCells));
        }

        RealtimeEtaShadow?.Validate();
        TimeWindowLease?.Validate();
    }
}

/// <summary>
/// 一次运行实际生效的配置。由场景所有者在拍末或命令完成后采集，不在 UI 侧拼接。
/// </summary>
public sealed record ExperimentExecutionProfile
{
    [JsonConstructor]
    public ExperimentExecutionProfile(
        string ScenarioId,
        string ScenarioName,
        int? GenerationSeed,
        ExperimentMapSummary Map,
        string MapFingerprintAlgorithm,
        string MapFingerprint,
        int RobotCount,
        string PathPlanner,
        string TrafficPolicy,
        string AlgorithmProfileId,
        FleetTuningOptions FleetTuning,
        ExperimentTaskProfile Task,
        TaskPolicyProfile TaskPolicies,
        double MaxSpeedMps,
        double AccelerationMps2,
        double AngularSpeedDegPerSec,
        string? ExecutionPlanner = null,
        string? DeadlockVictimPolicy = null,
        string? ExecutionPreparationFrontierPolicy = null,
        string? MapFamilyId = null,
        string? MapFamilyName = null,
        string? MapVariantLabel = null,
        int? MapVariantNumber = null,
        string? SourceMapVariantId = null,
        string? FleetScaleStrategyPresetId = null,
        string? TrafficLayoutFingerprint = null)
    {
        ArgumentNullException.ThrowIfNull(Map);
        ArgumentNullException.ThrowIfNull(FleetTuning);
        ArgumentNullException.ThrowIfNull(Task);
        ArgumentNullException.ThrowIfNull(TaskPolicies);
        Task.Validate();
        if (!IsIdentifier(ScenarioId)
            || !IsMessage(ScenarioName)
            || !string.Equals(
                MapFingerprintAlgorithm,
                "SHA-256",
                StringComparison.Ordinal)
            || MapFingerprint is not { Length: 64 }
            || !MapFingerprint.All(char.IsAsciiHexDigit))
        {
            throw new ArgumentException(
                "实验执行配置包含无效场景标识、名称或地图指纹。");
        }

        long totalCells = (long)Map.Rows * Map.Columns;
        if (Map.Rows <= 0
            || Map.Columns <= 0
            || !IsPositiveFinite(Map.CellSizeMeters)
            || Map.ObstacleCount < 0
            || Map.ObstacleCount > totalCells
            || Map.WalkableCellCount != totalCells - Map.ObstacleCount
            || Map.StationCount < 0
            || Map.ZoneCount < 0
            || RobotCount <= 0
            || Task.MaxTasksPerRobot < 1
            || Task.MaxOpenTasks is <= 0
            || (Task.NoProgressTimeoutSeconds is { } timeout
                && !IsPositiveFinite(timeout))
            || Task.StandbyCellCount < 0
            || (Task.MinimumPickupServiceCapacity is not null) !=
                (Task.MaximumPickupServiceCapacity is not null)
            || Task.MinimumPickupServiceCapacity is { } minimumCapacity &&
                (minimumCapacity < 1 ||
                 Task.MaximumPickupServiceCapacity is not { } maximumCapacity ||
                 maximumCapacity < minimumCapacity ||
                 maximumCapacity > 10_000)
            || (Task.MinimumPickupQueueCellCount is not null) !=
                (Task.MaximumPickupQueueCellCount is not null)
            || Task.MinimumPickupQueueCellCount is { } minimumQueueCount &&
                (minimumQueueCount < 0 ||
                 Task.MaximumPickupQueueCellCount is not { } maximumQueueCount ||
                 maximumQueueCount < minimumQueueCount ||
                 maximumQueueCount > 10_000)
            || (Task.MinimumDropServiceCapacity is not null) !=
                (Task.MaximumDropServiceCapacity is not null)
            || Task.MinimumDropServiceCapacity is { } minimumDropCapacity &&
                (minimumDropCapacity < 1 ||
                 Task.MaximumDropServiceCapacity is not { } maximumDropCapacity ||
                 maximumDropCapacity < minimumDropCapacity ||
                 maximumDropCapacity > 10_000)
            || (Task.MinimumDropQueueCellCount is not null) !=
                (Task.MaximumDropQueueCellCount is not null)
            || Task.MinimumDropQueueCellCount is { } minimumDropQueueCount &&
                (minimumDropQueueCount < 0 ||
                 Task.MaximumDropQueueCellCount is not { } maximumDropQueueCount ||
                 maximumDropQueueCount < minimumDropQueueCount ||
                 maximumDropQueueCount > 10_000)
            || Task.TaskQueueDepthPerRobot is <= 0
            || Task.InitialRobotPlacementPolicy is { } placementPolicy &&
                !IsIdentifier(placementPolicy)
            || Task.InitialRobotPlacementSeed is { } placementSeed &&
                (Task.InitialRobotPlacementPolicy is null
                 || placementSeed < 0)
            || Task.IdleEvacuationDelayTicks is { } idleDelay &&
                idleDelay is < 0 or > 600
            || !IsPositiveFinite(MaxSpeedMps)
            || !IsPositiveFinite(AccelerationMps2)
            || !IsPositiveFinite(AngularSpeedDegPerSec))
        {
            throw new ArgumentException(
                "实验执行配置包含无效地图规模、车辆数、任务参数或运动参数。");
        }

        this.ScenarioId = ScenarioId;
        this.ScenarioName = ScenarioName;
        this.GenerationSeed = GenerationSeed;
        this.Map = Map;
        this.MapFingerprintAlgorithm = MapFingerprintAlgorithm;
        this.MapFingerprint = MapFingerprint;
        this.RobotCount = RobotCount;
        this.PathPlanner = PathPlanner;
        this.TrafficPolicy = TrafficPolicy;
        this.AlgorithmProfileId = AlgorithmProfileId;
        this.FleetTuning = FleetTuning;
        this.Task = Task;
        this.TaskPolicies = TaskPolicies;
        this.MaxSpeedMps = MaxSpeedMps;
        this.AccelerationMps2 = AccelerationMps2;
        this.AngularSpeedDegPerSec = AngularSpeedDegPerSec;
        this.ExecutionPlanner = ExecutionPlanner;
        this.DeadlockVictimPolicy = DeadlockVictimPolicy;
        this.ExecutionPreparationFrontierPolicy =
            ExecutionPreparationFrontierPolicy;
        FleetScaleStrategyPresetId =
            FleetScaleStrategyPresetId is null
                ? null
                : IsIdentifier(FleetScaleStrategyPresetId)
                    ? FleetScaleStrategyPresetId
                    : throw new ArgumentException(
                        "车队规模策略预设标识无效。",
                        nameof(FleetScaleStrategyPresetId));
        Task.RealtimeEtaShadow?.Validate();
        bool hasMapFamilyId = MapFamilyId is not null;
        bool hasMapFamilyName = MapFamilyName is not null;
        bool hasMapVariantLabel = MapVariantLabel is not null;
        bool hasMapVariantNumber = MapVariantNumber is not null;
        if (hasMapFamilyId
            != hasMapFamilyName
            || hasMapFamilyId != hasMapVariantLabel
            || hasMapFamilyId != hasMapVariantNumber)
        {
            throw new ArgumentException(
                "地图族与版本元数据必须同时提供或同时省略。");
        }

        if (hasMapFamilyId)
        {
            if (!IsIdentifier(MapFamilyId)
                || !IsMessage(MapFamilyName)
                || !IsIdentifier(MapVariantLabel)
                || MapVariantNumber is < 0)
            {
                throw new ArgumentException(
                    "实验执行配置包含无效的地图族或版本元数据。");
            }

            if (SourceMapVariantId is { } sourceMapVariantId
                && !IsIdentifier(sourceMapVariantId))
            {
                throw new ArgumentException(
                    "实验执行配置包含无效的地图来源版本标识。");
            }
        }
        else if (SourceMapVariantId is not null)
        {
            throw new ArgumentException(
                "地图来源版本需要同时提供地图族与版本元数据。");
        }

        this.MapFamilyId = MapFamilyId;
        this.MapFamilyName = MapFamilyName;
        this.MapVariantLabel = MapVariantLabel;
        this.MapVariantNumber = MapVariantNumber;
        this.SourceMapVariantId = SourceMapVariantId;
        this.FleetScaleStrategyPresetId =
            FleetScaleStrategyPresetId;
        if (TrafficLayoutFingerprint is not null
            && (TrafficLayoutFingerprint.Length != 64
                || !TrafficLayoutFingerprint.All(
                    char.IsAsciiHexDigit)))
        {
            throw new ArgumentException(
                "固定交通布局指纹必须是 SHA-256 十六进制文本。",
                nameof(TrafficLayoutFingerprint));
        }
        this.TrafficLayoutFingerprint =
            TrafficLayoutFingerprint;

        ValidatePolicyIdentities();
        FleetTuning.Validate();
    }

    public string ScenarioId { get; }

    public string ScenarioName { get; }

    public int? GenerationSeed { get; }

    public ExperimentMapSummary Map { get; }

    public string MapFingerprintAlgorithm { get; }

    public string MapFingerprint { get; }

    public int RobotCount { get; }

    public string PathPlanner { get; }

    public string TrafficPolicy { get; }

    public string AlgorithmProfileId { get; }

    public FleetTuningOptions FleetTuning { get; }

    public ExperimentTaskProfile Task { get; }

    public TaskPolicyProfile TaskPolicies { get; }

    public double MaxSpeedMps { get; }

    public double AccelerationMps2 { get; }

    public double AngularSpeedDegPerSec { get; }

    public string? ExecutionPlanner { get; }

    public string? DeadlockVictimPolicy { get; }

    public string? ExecutionPreparationFrontierPolicy { get; }

    public string? MapFamilyId { get; }

    public string? MapFamilyName { get; }

    public string? MapVariantLabel { get; }

    public int? MapVariantNumber { get; }

    public string? SourceMapVariantId { get; }

    public string? FleetScaleStrategyPresetId { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TrafficLayoutFingerprint { get; }

    internal void ValidatePolicyIdentities()
    {
        PolicyIdentityText.Normalize(PathPlanner, nameof(PathPlanner));
        PolicyIdentityText.Normalize(TrafficPolicy, nameof(TrafficPolicy));
        PolicyIdentityText.Normalize(
            AlgorithmProfileId,
            nameof(AlgorithmProfileId));
        if (ExecutionPlanner is { } executionPlanner)
        {
            PolicyIdentityText.Normalize(
                executionPlanner,
                nameof(ExecutionPlanner));
        }

        if (DeadlockVictimPolicy is { } deadlockVictimPolicy)
        {
            PolicyIdentityText.Normalize(
                deadlockVictimPolicy,
                nameof(DeadlockVictimPolicy));
        }

        if (ExecutionPreparationFrontierPolicy
            is { } preparationFrontierPolicy)
        {
            PolicyIdentityText.Normalize(
                preparationFrontierPolicy,
                nameof(ExecutionPreparationFrontierPolicy));
        }
    }

    private static bool IsIdentifier(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Length <= 128
        && value.All(character => !char.IsControl(character))
        && string.Equals(
            value,
            value.Trim(),
            StringComparison.Ordinal);

    private static bool IsMessage(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Length <= 4_096
        && value.All(character => !char.IsControl(character));

    private static bool IsPositiveFinite(double value) =>
        double.IsFinite(value) && value > 0.0;
}

/// <summary>导出环境的可追溯元数据。</summary>
public sealed record ExperimentEnvironment(
    string CoreAssemblyVersion,
    string RuntimeVersion,
    string OperatingSystem,
    string ProcessArchitecture);

/// <summary>实验记录在一次比较中的角色。</summary>
public enum ExperimentRunRole
{
    Baseline = 0,
    Variant = 1,
}

/// <summary>
/// 可选的比较身份。同一 group + repetition 应包含一个基线及一个或多个候选。
/// </summary>
public sealed record ExperimentComparisonMetadata
{
    public ExperimentComparisonMetadata(
        string comparisonGroupId,
        string candidateId,
        ExperimentRunRole role,
        int repetitionIndex = 0)
    {
        ComparisonGroupId = NormalizeIdentifier(
            comparisonGroupId,
            nameof(comparisonGroupId));
        CandidateId = NormalizeIdentifier(candidateId, nameof(candidateId));
        if (!Enum.IsDefined(role))
        {
            throw new ArgumentOutOfRangeException(
                nameof(role),
                role,
                "未定义的比较角色。");
        }

        Role = role;
        RepetitionIndex = repetitionIndex >= 0
            ? repetitionIndex
            : throw new ArgumentOutOfRangeException(
                nameof(repetitionIndex),
                repetitionIndex,
                "重复序号不能为负。");
    }

    public string ComparisonGroupId { get; }

    public string CandidateId { get; }

    public ExperimentRunRole Role { get; }

    public int RepetitionIndex { get; }

    private static string NormalizeIdentifier(
        string value,
        string parameterName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, parameterName);
        string normalized = value.Trim();
        if (normalized.Length > 128 ||
            normalized.Any(char.IsControl))
        {
            throw new ArgumentException(
                "比较身份字段不能超过 128 个字符或包含控制字符。",
                parameterName);
        }

        return normalized;
    }
}

/// <summary>操作者对实验证据是否足以支持 ADR 的人工判断。</summary>
public enum ExperimentEvidenceStatus
{
    Undetermined = 0,
    Insufficient = 1,
    Conditional = 2,
    SupportsAdr = 3,
}

/// <summary>实验适用范围、局限和人工证据判断。</summary>
public sealed record ExperimentAssessment
{
    public ExperimentAssessment(
        string scope,
        IEnumerable<string> limitations,
        ExperimentEvidenceStatus evidenceStatus,
        string? decisionNote = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scope);
        ArgumentNullException.ThrowIfNull(limitations);

        string normalizedScope = scope.Trim();
        if (normalizedScope.Length > 2048 ||
            normalizedScope.Any(char.IsControl))
        {
            throw new ArgumentException(
                "实验适用范围不能超过 2048 个字符或包含控制字符。",
                nameof(scope));
        }

        string[] normalizedLimitations = limitations
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (normalizedLimitations.Length == 0)
        {
            throw new ArgumentException(
                "实验结论至少需要一条局限性。",
                nameof(limitations));
        }

        if (normalizedLimitations.Length > 100)
        {
            throw new ArgumentException(
                "实验局限性不能超过 100 条。",
                nameof(limitations));
        }

        if (normalizedLimitations.Any(value =>
                value.Length > 2048 ||
                value.Any(char.IsControl)))
        {
            throw new ArgumentException(
                "单条实验局限性不能超过 2048 个字符或包含控制字符。",
                nameof(limitations));
        }

        if (!Enum.IsDefined(evidenceStatus))
        {
            throw new ArgumentOutOfRangeException(
                nameof(evidenceStatus),
                evidenceStatus,
                "未定义的实验证据状态。");
        }

        Scope = normalizedScope;
        Limitations = Array.AsReadOnly(normalizedLimitations);
        EvidenceStatus = evidenceStatus;
        string? normalizedNote = string.IsNullOrWhiteSpace(decisionNote)
            ? null
            : decisionNote.Trim();
        if (normalizedNote is { } note &&
            (note.Length > 4096 ||
             note.Any(char.IsControl)))
        {
            throw new ArgumentException(
                "ADR 判断说明不能超过 4096 个字符或包含控制字符。",
                nameof(decisionNote));
        }

        DecisionNote = normalizedNote;
    }

    public string Scope { get; }

    public IReadOnlyList<string> Limitations { get; }

    public ExperimentEvidenceStatus EvidenceStatus { get; }

    public string? DecisionNote { get; }
}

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
        string? notes,
        ExperimentComparisonMetadata? comparison = null,
        ExperimentAssessment? assessment = null)
    {
        if (string.IsNullOrWhiteSpace(formatVersion) ||
            formatVersion.Length > 128 ||
            formatVersion.Any(char.IsControl))
        {
            throw new ArgumentException(
                "实验格式版本不能为空、超过 128 字符或包含控制字符。",
                nameof(formatVersion));
        }
        ArgumentNullException.ThrowIfNull(execution);
        ArgumentNullException.ThrowIfNull(environment);
        if (recordedAtUtc == default)
        {
            throw new ArgumentException(
                "实验记录时间不能是默认值。",
                nameof(recordedAtUtc));
        }

        FormatVersion = formatVersion;
        ExperimentId = ExperimentIdentifier.NormalizeExperimentId(experimentId);
        RecordedAtUtc = recordedAtUtc;
        LinkedAdrIds = ExperimentIdentifier.NormalizeAdrIds(linkedAdrIds);
        Execution = execution;
        Environment = environment;
        string? normalizedNotes = string.IsNullOrWhiteSpace(notes)
            ? null
            : notes.Trim();
        if (normalizedNotes is { } note &&
            (note.Length > 4096 ||
             note.Any(char.IsControl)))
        {
            throw new ArgumentException(
                "实验备注不能超过 4096 个字符或包含控制字符。",
                nameof(notes));
        }

        Notes = normalizedNotes;
        Comparison = comparison;
        Assessment = assessment;
    }

    public string FormatVersion { get; }

    public string ExperimentId { get; }

    public DateTimeOffset RecordedAtUtc { get; }

    public IReadOnlyList<string> LinkedAdrIds { get; }

    public ExperimentExecutionProfile Execution { get; }

    public ExperimentEnvironment Environment { get; }

    public string? Notes { get; }

    public ExperimentComparisonMetadata? Comparison { get; }

    public ExperimentAssessment? Assessment { get; }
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
        DateTimeOffset? recordedAtUtc = null,
        ExperimentComparisonMetadata? comparison = null,
        ExperimentAssessment? assessment = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        snapshot.ExecutionProfile.ValidatePolicyIdentities();

        return new ExperimentManifest(
            ExperimentRecordFormat.CurrentVersion,
            experimentId,
            recordedAtUtc ?? DateTimeOffset.UtcNow,
            ExperimentIdentifier.NormalizeAdrIds(linkedAdrIds),
            snapshot.ExecutionProfile,
            CurrentEnvironment,
            notes,
            comparison,
            assessment);
    }

    public static string Serialize(
        ExperimentManifest manifest,
        SortingRuntimeSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(manifest.Execution);
        ArgumentNullException.ThrowIfNull(snapshot.ExecutionProfile);
        manifest.Execution.ValidatePolicyIdentities();
        snapshot.ExecutionProfile.ValidatePolicyIdentities();

        var record = new ExperimentRecord(manifest, snapshot);
        ExperimentRecordReader.ValidateCollectionBudgets(record);
        string json = JsonSerializer.Serialize(
            record,
            Options);
        _ = ExperimentRecordReader.Read(json);
        return json;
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
