using System.Text;
using System.Text.Json;
using RobotSim.Core.Dispatch;
using RobotSim.Core.Metrics;
using RobotSim.Core.Simulation;
using RobotSim.Core.Tasks;

namespace RobotSim.Core.Persistence;

/// <summary>读取并校验 STAT 导出的实验记录 JSON。</summary>
public static class ExperimentRecordReader
{
    public const int MaxDocumentBytes = 16 * 1024 * 1024;
    public const int MaxLinkedAdrIds = 64;
    public const int MaxTasks = 200_000;
    public const int MaxRobots = 10_000;
    public const int MaxMetricSamples = 512;
    public const int MaxThroughputBuckets = 1_024;
    private const int MaxIdentifierCharacters = 128;
    private const int MaxMessageCharacters = 4_096;
    private const int MaxCollectionElements = 250_000;

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        AllowDuplicateProperties = false,
    };

    public static ExperimentRecord Read(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);
        if (Encoding.UTF8.GetByteCount(json) > MaxDocumentBytes)
        {
            throw new InvalidDataException(
                $"实验记录超过 {MaxDocumentBytes} 字节上限。");
        }

        ExperimentRecord? record;
        try
        {
            using JsonDocument shapeDocument = JsonDocument.Parse(json);
            ValidateJsonCollectionBudgets(shapeDocument.RootElement);
            record = JsonSerializer.Deserialize<ExperimentRecord>(json, Options);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("实验记录不是有效的 JSON 格式。", ex);
        }
        catch (ArgumentException ex)
        {
            throw new InvalidDataException("实验记录包含无效编号或配置。", ex);
        }

        if (record is null)
        {
            throw new InvalidDataException("实验记录根对象为空。");
        }

        if (record.Manifest is null
            || record.Snapshot is null
            || record.Manifest.LinkedAdrIds is null
            || record.Manifest.Execution is null
            || record.Manifest.Execution.Map is null
            || record.Manifest.Execution.FleetTuning is null
            || record.Manifest.Execution.Task is null
            || record.Manifest.Execution.TaskPolicies is null
            || record.Manifest.Environment is null
            || record.Snapshot.ExecutionProfile is null
            || record.Snapshot.ExecutionProfile.Map is null
            || record.Snapshot.ExecutionProfile.FleetTuning is null
            || record.Snapshot.ExecutionProfile.Task is null
            || record.Snapshot.ExecutionProfile.TaskPolicies is null
            || record.Snapshot.Fleet is null
            || record.Snapshot.Fleet.Robots is null
            || record.Snapshot.Fleet.DeadlockCycle is null
            || record.Snapshot.Tasks is null
            || record.Snapshot.Metrics is null
            || record.Snapshot.Metrics.Metrics is null
            || record.Snapshot.Metrics.ThroughputBuckets is null
            || record.Snapshot.Metrics.Metrics.Any(
                sample => sample.Definition is null)
            || record.Snapshot.Metrics.ThroughputBuckets.Any(
                bucket => bucket is null)
            || record.Snapshot.Fleet.DeadlockCycle.Any(
                string.IsNullOrWhiteSpace))
        {
            throw new InvalidDataException(
                "实验记录缺少清单、快照、执行配置或包含空集合元素。");
        }

        if (record.Manifest.LinkedAdrIds.Count > MaxLinkedAdrIds
            || record.Snapshot.Tasks.Count > MaxTasks
            || record.Snapshot.Fleet.Robots.Count > MaxRobots
            || record.Snapshot.Metrics.Metrics.Count > MaxMetricSamples
            || record.Snapshot.Metrics.ThroughputBuckets.Count
                > MaxThroughputBuckets)
        {
            throw new InvalidDataException("实验记录集合数量超过读取上限。");
        }

        if (!ExperimentRecordFormat.IsSupported(
                record.Manifest.FormatVersion))
        {
            throw new InvalidDataException(
                $"不支持的实验记录格式 {record.Manifest.FormatVersion}；" +
                $"支持 {ExperimentRecordFormat.CurrentVersion} 或 " +
                $"{ExperimentRecordFormat.LegacyV2Version}。");
        }

        RequireIdentifier(
            record.Manifest.Environment.CoreAssemblyVersion,
            "manifest.environment.coreAssemblyVersion");
        RequireIdentifier(
            record.Manifest.Environment.RuntimeVersion,
            "manifest.environment.runtimeVersion");
        RequireMessage(
            record.Manifest.Environment.OperatingSystem,
            "manifest.environment.operatingSystem");
        RequireIdentifier(
            record.Manifest.Environment.ProcessArchitecture,
            "manifest.environment.processArchitecture");

        if (!string.Equals(
                record.Snapshot.Metrics.SchemaVersion,
                MetricRegistry.SchemaVersion,
                StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                $"不支持的指标格式 {record.Snapshot.Metrics.SchemaVersion}；" +
                $"期望 {MetricRegistry.SchemaVersion}。");
        }

        ValidateExecutionProfile(
            record.Manifest.Execution);
        if (!Equals(record.Manifest.Execution, record.Snapshot.ExecutionProfile))
        {
            throw new InvalidDataException(
                "实验清单配置与拍末快照中的实际执行配置不一致。");
        }

        ValidateStatistics(record);

        SimulationTaskBindingSnapshot[] taskBindings =
            record.Snapshot.Tasks
                .Select(task => new SimulationTaskBindingSnapshot(
                    task.TaskId,
                    task.State.ToString(),
                    task.IsTerminal,
                    task.AssignedRobotId))
                .ToArray();
        IReadOnlyList<InvariantViolation> violations =
            new InvariantSupervisor().Check(
                record.Snapshot.Fleet,
                taskBindings);
        if (violations.Count > 0)
        {
            InvariantViolation first = violations[0];
            throw new InvalidDataException(
                $"实验快照违反系统不变量 {first.Code}: {first.Message}");
        }

        return record;
    }

    private static void ValidateJsonCollectionBudgets(JsonElement root)
    {
        var budget = new CollectionBudget();
        foreach (JsonElement manifest in EnumeratePropertyValues(
                     root,
                     "manifest"))
        {
            AddJsonCollection(
                manifest,
                "linkedAdrIds",
                "manifest.linkedAdrIds",
                MaxLinkedAdrIds,
                budget);
        }

        foreach (JsonElement snapshot in EnumeratePropertyValues(
                     root,
                     "snapshot"))
        {
            AddJsonCollection(
                snapshot,
                "tasks",
                "snapshot.tasks",
                MaxTasks,
                budget);
            foreach (JsonElement fleet in EnumeratePropertyValues(
                         snapshot,
                         "fleet"))
            {
                AddJsonCollection(
                    fleet,
                    "robots",
                    "snapshot.fleet.robots",
                    MaxRobots,
                    budget);
                AddJsonCollection(
                    fleet,
                    "deadlockCycle",
                    "snapshot.fleet.deadlockCycle",
                    MaxRobots,
                    budget);
            }

            foreach (JsonElement metrics in EnumeratePropertyValues(
                         snapshot,
                         "metrics"))
            {
                AddJsonCollection(
                    metrics,
                    "metrics",
                    "snapshot.metrics.metrics",
                    MaxMetricSamples,
                    budget);
                AddJsonCollection(
                    metrics,
                    "throughputBuckets",
                    "snapshot.metrics.throughputBuckets",
                    MaxThroughputBuckets,
                    budget);
            }
        }

        List<string> errors = budget.ToErrors();
        if (errors.Count > 0)
        {
            throw new InvalidDataException(
                "实验记录集合数量超过上限：" +
                string.Join("；", errors));
        }
    }

    internal static void ValidateCollectionBudgets(ExperimentRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        var budget = new CollectionBudget();
        budget.Add(
            "manifest.linkedAdrIds",
            record.Manifest?.LinkedAdrIds?.Count ?? 0,
            MaxLinkedAdrIds);
        budget.Add(
            "snapshot.tasks",
            record.Snapshot?.Tasks?.Count ?? 0,
            MaxTasks);
        budget.Add(
            "snapshot.fleet.robots",
            record.Snapshot?.Fleet?.Robots?.Count ?? 0,
            MaxRobots);
        budget.Add(
            "snapshot.fleet.deadlockCycle",
            record.Snapshot?.Fleet?.DeadlockCycle?.Count ?? 0,
            MaxRobots);
        budget.Add(
            "snapshot.metrics.metrics",
            record.Snapshot?.Metrics?.Metrics?.Count ?? 0,
            MaxMetricSamples);
        budget.Add(
            "snapshot.metrics.throughputBuckets",
            record.Snapshot?.Metrics?.ThroughputBuckets?.Count ?? 0,
            MaxThroughputBuckets);

        List<string> errors = budget.ToErrors();
        if (errors.Count > 0)
        {
            throw new InvalidDataException(
                "实验记录集合数量超过读取上限：" +
                string.Join("；", errors));
        }
    }

    private static void AddJsonCollection(
        JsonElement parent,
        string propertyName,
        string field,
        int maximum,
        CollectionBudget budget)
    {
        foreach (JsonElement value in EnumeratePropertyValues(
                     parent,
                     propertyName))
        {
            if (value.ValueKind == JsonValueKind.Array)
            {
                budget.Add(field, value.GetArrayLength(), maximum);
            }
        }
    }

    private static IEnumerable<JsonElement> EnumeratePropertyValues(
        JsonElement element,
        string propertyName)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            yield break;
        }

        foreach (JsonProperty property in element.EnumerateObject())
        {
            if (string.Equals(
                    property.Name,
                    propertyName,
                    StringComparison.OrdinalIgnoreCase))
            {
                yield return property.Value;
            }
        }
    }

    private static void ValidateExecutionProfile(
        ExperimentExecutionProfile profile)
    {
        try
        {
            profile.ValidatePolicyIdentities();
            profile.FleetTuning.Validate();
            profile.Task.Validate();
        }
        catch (ArgumentException exception)
        {
            throw new InvalidDataException(
                "实验执行配置包含无效策略标识或车队恢复阈值。",
                exception);
        }

        RequireIdentifier(
            profile.ScenarioId,
            "execution.scenarioId");
        RequireMessage(
            profile.ScenarioName,
            "execution.scenarioName");
        bool hasMapFamilyId = profile.MapFamilyId is not null;
        bool hasMapFamilyName = profile.MapFamilyName is not null;
        bool hasMapVariantLabel = profile.MapVariantLabel is not null;
        bool hasMapVariantNumber = profile.MapVariantNumber is not null;
        if (hasMapFamilyId
            != hasMapFamilyName
            || hasMapFamilyId != hasMapVariantLabel
            || hasMapFamilyId != hasMapVariantNumber)
        {
            throw new InvalidDataException(
                "实验执行配置的地图族与版本元数据不完整。");
        }

        if (profile.MapFamilyId is { } mapFamilyId)
        {
            RequireIdentifier(
                mapFamilyId,
                "execution.mapFamilyId");
            RequireMessage(
                profile.MapFamilyName,
                "execution.mapFamilyName");
            RequireIdentifier(
                profile.MapVariantLabel,
                "execution.mapVariantLabel");
            if (profile.MapVariantNumber is not >= 0)
            {
                throw new InvalidDataException(
                    "实验执行配置的 mapVariantNumber 必须是非负整数。");
            }

            if (profile.SourceMapVariantId is { } sourceMapVariantId)
            {
                RequireIdentifier(
                    sourceMapVariantId,
                    "execution.sourceMapVariantId");
            }
        }
        else if (profile.SourceMapVariantId is not null)
        {
            throw new InvalidDataException(
                "实验执行配置缺少地图族元数据但仍声明了来源版本。");
        }

        if (!string.Equals(
                profile.MapFingerprintAlgorithm,
                "SHA-256",
                StringComparison.Ordinal)
            || profile.MapFingerprint is not { Length: 64 } ||
            !profile.MapFingerprint.All(char.IsAsciiHexDigit))
        {
            throw new InvalidDataException(
                "实验执行配置包含无效地图指纹算法或 SHA-256 指纹。");
        }
        if (profile.TrafficLayoutFingerprint is { } layoutFingerprint
            && (layoutFingerprint.Length != 64
                || !layoutFingerprint.All(
                    char.IsAsciiHexDigit)))
        {
            throw new InvalidDataException(
                "实验执行配置包含无效的固定交通布局 SHA-256 指纹。");
        }

        long totalCells =
            (long)profile.Map.Rows * profile.Map.Columns;
        if (profile.Map.Rows <= 0
            || profile.Map.Columns <= 0
            || !IsPositiveFinite(profile.Map.CellSizeMeters)
            || profile.Map.ObstacleCount < 0
            || profile.Map.ObstacleCount > totalCells
            || profile.Map.WalkableCellCount
                != totalCells - profile.Map.ObstacleCount
            || profile.Map.StationCount < 0
            || profile.Map.ZoneCount < 0
            || profile.RobotCount <= 0)
        {
            throw new InvalidDataException(
                "实验执行配置包含无效地图规模、格数、站点/区域数或车辆数。");
        }

        if (profile.Task.MaxTasksPerRobot < 1
            || (profile.Task.NoProgressTimeoutSeconds is { } timeout
                && !IsPositiveFinite(timeout))
            || profile.Task.StandbyCellCount < 0
            || (profile.Task.MinimumPickupServiceCapacity is not null) !=
                (profile.Task.MaximumPickupServiceCapacity is not null)
            || profile.Task.MinimumPickupServiceCapacity is { } minimumCapacity &&
                (minimumCapacity < 1 ||
                 profile.Task.MaximumPickupServiceCapacity is not { } maximumCapacity ||
                 maximumCapacity < minimumCapacity ||
                 maximumCapacity > 10_000)
            || (profile.Task.MinimumPickupQueueCellCount is not null) !=
                (profile.Task.MaximumPickupQueueCellCount is not null)
            || profile.Task.MinimumPickupQueueCellCount is { } minimumQueueCount &&
                (minimumQueueCount < 0 ||
                 profile.Task.MaximumPickupQueueCellCount is not { } maximumQueueCount ||
                 maximumQueueCount < minimumQueueCount ||
                 maximumQueueCount > 10_000)
            || (profile.Task.MinimumDropServiceCapacity is not null) !=
                (profile.Task.MaximumDropServiceCapacity is not null)
            || profile.Task.MinimumDropServiceCapacity is { } minimumDropCapacity &&
                (minimumDropCapacity < 1 ||
                 profile.Task.MaximumDropServiceCapacity is not { } maximumDropCapacity ||
                 maximumDropCapacity < minimumDropCapacity ||
                 maximumDropCapacity > 10_000)
            || (profile.Task.MinimumDropQueueCellCount is not null) !=
                (profile.Task.MaximumDropQueueCellCount is not null)
            || profile.Task.MinimumDropQueueCellCount is { } minimumDropQueueCount &&
                (minimumDropQueueCount < 0 ||
                 profile.Task.MaximumDropQueueCellCount is not { } maximumDropQueueCount ||
                 maximumDropQueueCount < minimumDropQueueCount ||
                 maximumDropQueueCount > 10_000)
            || profile.Task.TaskQueueDepthPerRobot is <= 0
            || !IsPositiveFinite(profile.MaxSpeedMps)
            || !IsPositiveFinite(profile.AccelerationMps2)
            || !IsPositiveFinite(profile.AngularSpeedDegPerSec))
        {
            throw new InvalidDataException(
                "实验执行配置包含无效任务参数、速度、加速度或角速度。");
        }
    }

    private static void ValidateStatistics(ExperimentRecord record)
    {
        SortingRuntimeSnapshot snapshot = record.Snapshot;
        bool requireDropCompletion =
            string.Equals(
                record.Manifest.FormatVersion,
                ExperimentRecordFormat.CurrentVersion,
                StringComparison.Ordinal);
        foreach (SortingTaskSnapshot task in snapshot.Tasks)
        {
            try
            {
                task.Validate(
                    snapshot.Fleet.SimulatedSeconds,
                    requireDropCompletionForReturning:
                        requireDropCompletion);
            }
            catch (ArgumentException exception)
            {
                throw new InvalidDataException(
                    exception.Message,
                    exception);
            }
        }

        if (snapshot.Version < 0
            || snapshot.ExecutionProfile.RobotCount
                != snapshot.Fleet.Robots.Count
            || snapshot.Fleet.TickCount != snapshot.RuntimeMetrics.TickCount
            || Math.Abs(
                snapshot.Fleet.SimulatedSeconds -
                snapshot.RuntimeMetrics.SimulatedSeconds) > 1e-9
            || snapshot.DeadlockRecoveryCount
                != snapshot.RuntimeMetrics.DeadlockRecoveryCount
            || snapshot.TaskPreemptionCount < 0)
        {
            throw new InvalidDataException(
                "实验快照的版本、车辆数、tick、仿真时间或累计计数不一致。");
        }

        int completedTasks = snapshot.Tasks.Count(task =>
            task.State == TaskState.Completed);
        int failedTasks = snapshot.Tasks.Count(task =>
            task.State == TaskState.Failed);
        int cancelledTasks = snapshot.Tasks.Count(task =>
            task.State == TaskState.Cancelled);
        if (snapshot.Throughput.CompletedTasks != completedTasks
            || snapshot.Throughput.FailedTasks != failedTasks
            || snapshot.Throughput.CancelledTasks != cancelledTasks)
        {
            throw new InvalidDataException(
                "产能快照的任务终态计数与任务投影不一致。");
        }

        CompletedTaskMetricFact[] facts = snapshot.Tasks
            .Where(task => task.State == TaskState.Completed)
            .Select(task => task.FinishedSeconds is { } finished
                ? new CompletedTaskMetricFact(task.TaskId, finished)
                : throw new InvalidDataException(
                    $"完成任务 {task.TaskId} 缺少完成时间。"))
            .ToArray();

        MetricsSnapshot expected;
        try
        {
            expected = MetricRegistry.CreateSnapshot(
                snapshot.Version,
                snapshot.Throughput,
                snapshot.RuntimeMetrics,
                facts,
                snapshot.TaskPreemptionCount);
        }
        catch (ArgumentException exception)
        {
            throw new InvalidDataException(
                "实验快照的统计字段无法重建统一指标快照。",
                exception);
        }

        if (!MetricsEquivalent(snapshot.Metrics, expected))
        {
            throw new InvalidDataException(
                "实验快照的 rcs-metrics-v1 与原始统计事实不一致。");
        }
    }

    private static bool MetricsEquivalent(
        MetricsSnapshot actual,
        MetricsSnapshot expected) =>
        string.Equals(
            actual.SchemaVersion,
            expected.SchemaVersion,
            StringComparison.Ordinal)
        && actual.SampleSequence == expected.SampleSequence
        && actual.SampleTick == expected.SampleTick
        && Math.Abs(actual.SampleSimTime - expected.SampleSimTime) <= 1e-9
        && actual.Metrics.SequenceEqual(expected.Metrics)
        && actual.ThroughputBuckets.SequenceEqual(
            expected.ThroughputBuckets);

    private static bool IsPositiveFinite(double value) =>
        double.IsFinite(value) && value > 0.0;

    private static void RequireIdentifier(string? value, string field)
    {
        if (string.IsNullOrWhiteSpace(value) ||
            value.Length > MaxIdentifierCharacters ||
            value.Any(char.IsControl) ||
            !string.Equals(value, value.Trim(), StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                $"{field} 不得为空、超过 {MaxIdentifierCharacters} 字符、包含控制字符或有首尾空白。");
        }
    }

    private static void RequireMessage(string? value, string field)
    {
        if (string.IsNullOrWhiteSpace(value) ||
            value.Length > MaxMessageCharacters ||
            value.Any(char.IsControl))
        {
            throw new InvalidDataException(
                $"{field} 不得为空、超过 {MaxMessageCharacters} 字符或包含控制字符。");
        }
    }

    public static async Task<ExperimentRecord> ReadAsync(
        string path,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string json = await BoundedTextFileReader.ReadAllTextAsync(
            path,
            MaxDocumentBytes,
            "实验记录",
            cancellationToken);
        return Read(json);
    }

    private sealed class CollectionBudget
    {
        private readonly List<string> _errors = new();
        private long _totalElements;
        private bool _totalReported;

        public void Add(string field, int count, int maximum)
        {
            if (count > maximum)
            {
                _errors.Add($"{field} 不能超过 {maximum} 项。");
            }

            _totalElements = SaturatingAdd(_totalElements, count);
            if (_totalElements > MaxCollectionElements && !_totalReported)
            {
                _errors.Add(
                    "实验记录已知嵌套集合元素合计不能超过 " +
                    $"{MaxCollectionElements} 项。");
                _totalReported = true;
            }
        }

        public List<string> ToErrors() => _errors;

        private static long SaturatingAdd(long left, long right) =>
            right > long.MaxValue - left
                ? long.MaxValue
                : left + right;
    }
}
