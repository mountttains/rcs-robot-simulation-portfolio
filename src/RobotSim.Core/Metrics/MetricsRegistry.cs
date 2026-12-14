using System.Text.Json.Serialization;
using RobotSim.Core.Simulation;
using RobotSim.Core.Tasks;

namespace RobotSim.Core.Metrics;

public enum MetricTimeBasis
{
    Count = 0,
    Simulation = 1,
    WallClock = 2,
}

public enum MetricAggregation
{
    Cumulative = 0,
    Average = 1,
    Maximum = 2,
    Percentile = 3,
}

public enum MetricSource
{
    Task = 0,
    Fleet = 1,
    Traffic = 2,
    Planning = 3,
    Simulation = 4,
}

public enum MetricMaturity
{
    Implemented = 0,
    Partial = 1,
    Target = 2,
}

/// <summary>一个指标的稳定定义。</summary>
public sealed record MetricDefinition
{
    [JsonConstructor]
    public MetricDefinition(
        string MetricId,
        string DisplayName,
        string Unit,
        MetricTimeBasis TimeBasis,
        MetricAggregation Aggregation,
        MetricSource Source,
        MetricMaturity Maturity,
        string? Numerator,
        string? Denominator,
        string Description)
    {
        if (!IsIdentifier(MetricId, 128)
            || !IsMessage(DisplayName, 256)
            || !IsMessage(Unit, 64)
            || !Enum.IsDefined(TimeBasis)
            || !Enum.IsDefined(Aggregation)
            || !Enum.IsDefined(Source)
            || !Enum.IsDefined(Maturity)
            || (Numerator is not null && !IsMessage(Numerator, 512))
            || (Denominator is not null && !IsMessage(Denominator, 512))
            || !IsMessage(Description, 4_096))
        {
            throw new ArgumentException(
                "指标定义包含无效标识、枚举、文本或分子/分母。");
        }

        this.MetricId = MetricId;
        this.DisplayName = DisplayName;
        this.Unit = Unit;
        this.TimeBasis = TimeBasis;
        this.Aggregation = Aggregation;
        this.Source = Source;
        this.Maturity = Maturity;
        this.Numerator = Numerator;
        this.Denominator = Denominator;
        this.Description = Description;
    }

    [JsonRequired]
    public string MetricId { get; init; }

    [JsonRequired]
    public string DisplayName { get; init; }

    [JsonRequired]
    public string Unit { get; init; }

    [JsonRequired]
    public MetricTimeBasis TimeBasis { get; init; }

    [JsonRequired]
    public MetricAggregation Aggregation { get; init; }

    [JsonRequired]
    public MetricSource Source { get; init; }

    [JsonRequired]
    public MetricMaturity Maturity { get; init; }

    [JsonRequired]
    public string? Numerator { get; init; }

    [JsonRequired]
    public string? Denominator { get; init; }

    [JsonRequired]
    public string Description { get; init; }

    private static bool IsIdentifier(string? value, int maxLength) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Length <= maxLength
        && value.All(character => !char.IsControl(character))
        && string.Equals(
            value,
            value.Trim(),
            StringComparison.Ordinal);

    private static bool IsMessage(string? value, int maxLength) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Length <= maxLength
        && value.All(character => !char.IsControl(character));
}

/// <summary>指标定义与某一拍观测值的组合。</summary>
public readonly record struct MetricSample
{
    [JsonConstructor]
    public MetricSample(
        MetricDefinition Definition,
        double? Value,
        long SampleCount)
    {
        if (Definition is null
            || (Value is { } value && !double.IsFinite(value))
            || SampleCount < 0)
        {
            throw new ArgumentException(
                "指标样本必须包含定义、有限值和非负样本数。");
        }

        this.Definition = Definition;
        this.Value = Value;
        this.SampleCount = SampleCount;
    }

    [JsonRequired]
    public MetricDefinition Definition { get; init; }

    [JsonRequired]
    public double? Value { get; init; }

    [JsonRequired]
    public long SampleCount { get; init; }
}

/// <summary>计算分时产能所需的终态事实；不依赖 TASK 的可变对象。</summary>
public readonly record struct CompletedTaskMetricFact(
    string TaskId,
    double FinishedSimTime);

public sealed record ThroughputBucketSnapshot
{
    public ThroughputBucketSnapshot(
        double bucketStartSimTime,
        double widthSeconds,
        int completedTasks)
    {
        if (!double.IsFinite(bucketStartSimTime)
            || bucketStartSimTime < 0.0
            || !double.IsFinite(widthSeconds)
            || widthSeconds <= 0.0
            || !double.IsFinite(bucketStartSimTime + widthSeconds)
            || completedTasks < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(bucketStartSimTime),
                "产能分时桶包含非法起点、宽度或完成数。");
        }

        BucketStartSimTime = bucketStartSimTime;
        WidthSeconds = widthSeconds;
        CompletedTasks = completedTasks;
    }

    public double BucketStartSimTime { get; }

    public double WidthSeconds { get; }

    public int CompletedTasks { get; }
}

/// <summary>版本化、不可变的统一指标快照。</summary>
public sealed record MetricsSnapshot
{
    [JsonConstructor]
    public MetricsSnapshot(
        string SchemaVersion,
        long SampleSequence,
        long SampleTick,
        double SampleSimTime,
        IReadOnlyList<MetricSample> Metrics,
        IReadOnlyList<ThroughputBucketSnapshot> ThroughputBuckets)
    {
        ArgumentNullException.ThrowIfNull(Metrics);
        ArgumentNullException.ThrowIfNull(ThroughputBuckets);
        if (!string.Equals(
                SchemaVersion,
                MetricRegistry.SchemaVersion,
                StringComparison.Ordinal)
            || SampleSequence < 0
            || SampleTick < 0
            || !double.IsFinite(SampleSimTime)
            || SampleSimTime < 0.0
            || Metrics.Count == 0
            || Metrics.Count > 4_096
            || ThroughputBuckets.Count >
                MetricRegistry.MaxThroughputBucketCount
            || Metrics.Any(sample => !IsValidSample(sample))
            || !AreValidBuckets(ThroughputBuckets, SampleSimTime)
            || Metrics
                .Select(sample => sample.Definition.MetricId)
                .Distinct(StringComparer.Ordinal)
                .Count() != Metrics.Count)
        {
            throw new ArgumentException(
                "指标快照包含非法版本、序号、时间或集合边界。");
        }

        this.SchemaVersion = SchemaVersion;
        this.SampleSequence = SampleSequence;
        this.SampleTick = SampleTick;
        this.SampleSimTime = SampleSimTime;
        this.Metrics = Array.AsReadOnly(Metrics.ToArray());
        this.ThroughputBuckets =
            Array.AsReadOnly(ThroughputBuckets.ToArray());
    }

    [JsonRequired]
    public string SchemaVersion { get; init; }

    [JsonRequired]
    public long SampleSequence { get; init; }

    [JsonRequired]
    public long SampleTick { get; init; }

    [JsonRequired]
    public double SampleSimTime { get; init; }

    [JsonRequired]
    public IReadOnlyList<MetricSample> Metrics { get; init; }

    [JsonRequired]
    public IReadOnlyList<ThroughputBucketSnapshot> ThroughputBuckets { get; init; }

    private static bool IsValidSample(MetricSample sample)
    {
        MetricDefinition? definition = sample.Definition;
        return definition is not null
            && IsIdentifier(definition.MetricId, 128)
            && IsMessage(definition.DisplayName, 256)
            && IsMessage(definition.Unit, 64)
            && Enum.IsDefined(definition.TimeBasis)
            && Enum.IsDefined(definition.Aggregation)
            && Enum.IsDefined(definition.Source)
            && Enum.IsDefined(definition.Maturity)
            && (definition.Numerator is null
                || IsMessage(definition.Numerator, 512))
            && (definition.Denominator is null
                || IsMessage(definition.Denominator, 512))
            && IsMessage(definition.Description, 4_096)
            && (sample.Value is not { } value || double.IsFinite(value))
            && sample.SampleCount >= 0;
    }

    private static bool AreValidBuckets(
        IReadOnlyList<ThroughputBucketSnapshot> buckets,
        double sampleSimTime)
    {
        const double toleranceSeconds = 1e-9;
        double? previousEnd = null;
        foreach (ThroughputBucketSnapshot bucket in buckets)
        {
            if (bucket is null
                || bucket.BucketStartSimTime >
                    sampleSimTime + toleranceSeconds
                || (previousEnd is { } end &&
                    bucket.BucketStartSimTime < end - toleranceSeconds))
            {
                return false;
            }

            previousEnd =
                bucket.BucketStartSimTime + bucket.WidthSeconds;
        }

        return true;
    }

    private static bool IsIdentifier(string? value, int maxLength) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Length <= maxLength
        && value.All(character => !char.IsControl(character))
        && string.Equals(
            value,
            value.Trim(),
            StringComparison.Ordinal);

    private static bool IsMessage(string? value, int maxLength) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Length <= maxLength
        && value.All(character => !char.IsControl(character));

    public MetricSample GetRequiredSample(string metricId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(metricId);
        foreach (MetricSample sample in Metrics)
        {
            if (string.Equals(
                    sample.Definition.MetricId,
                    metricId,
                    StringComparison.Ordinal))
            {
                return sample;
            }
        }

        throw new KeyNotFoundException($"指标 {metricId} 未在当前快照中注册。");
    }

    public double GetRequiredValue(string metricId)
    {
        MetricSample sample = GetRequiredSample(metricId);
        return sample.Value
            ?? throw new InvalidOperationException($"指标 {metricId} 当前没有可用样本。");
    }
}

/// <summary>
/// STAT 指标定义与快照构建入口。注册表只描述已实现指标，不提供写回决策的入口。
/// </summary>
public static class MetricRegistry
{
    private const double TimeToleranceSeconds = 1e-9;

    public const string SchemaVersion = "rcs-metrics-v1";
    public const double DefaultThroughputBucketSeconds = 30.0;
    public const int DefaultThroughputBucketCount = 12;
    public const int MaxThroughputBucketCount = 1_024;

    public const string CompletedTasksId = "STAT-TASK-COMPLETED-001";
    public const string FailedTasksId = "STAT-TASK-FAILED-001";
    public const string CancelledTasksId = "STAT-TASK-CANCELLED-001";
    public const string TaskPreemptionId = "STAT-TASK-PREEMPTION-001";
    public const string ThroughputId = "STAT-TASK-THROUGHPUT-001";
    public const string AverageCycleId = "STAT-TASK-CYCLE-AVG-001";
    public const string DistanceId = "STAT-FLEET-DISTANCE-001";
    public const string TurnId = "STAT-FLEET-TURN-001";
    public const string WaitingId = "STAT-FLEET-WAITING-001";
    public const string ReservationRejectionId = "STAT-TRAF-REJECTION-001";
    public const string PlanningCountId = "STAT-PLAN-COUNT-001";
    public const string PlanningWallClockId = "STAT-PLAN-ELAPSED-WALL-001";
    public const string DeadlockRecoveryId = "STAT-TRAF-DEADLOCK-RECOVERY-001";
    public const string DeadlockRetryId = "STAT-TRAF-DEADLOCK-RETRY-001";
    public const string RecoveryEpisodeId =
        "STAT-TRAF-RECOVERY-EPISODE-001";
    public const string RecoveryDurationP50Id =
        "STAT-TRAF-RECOVERY-DURATION-P50-001";
    public const string RecoveryDurationP95Id =
        "STAT-TRAF-RECOVERY-DURATION-P95-001";
    public const string RecoveryReentryRateId =
        "STAT-TRAF-RECOVERY-REENTRY-RATE-001";
    public const string ExecutionFailureId = "STAT-EXEC-FAILURE-001";
    public const string ExecutionRetryId = "STAT-EXEC-RETRY-001";
    public const string PreparedPathId = "STAT-EXEC-PATH-PREPARED-001";
    public const string PreparedPathAcceptedId = "STAT-EXEC-PATH-ACCEPTED-001";
    public const string PreparedPathRejectedId = "STAT-EXEC-PATH-REJECTED-001";
    public const string FrontierPathPlanningId = "STAT-PLAN-FRONTIER-001";
    public const string FrontierPathAcceptedId = "STAT-EXEC-FRONTIER-ACCEPTED-001";
    public const string MaximumReservedPathCellsId =
        "STAT-TRAF-RESERVED-MAX-001";

    private static readonly MetricDefinition[] DefinitionsArray =
    {
        new(
            CompletedTasksId,
            "完成任务数",
            "单",
            MetricTimeBasis.Count,
            MetricAggregation.Cumulative,
            MetricSource.Task,
            MetricMaturity.Implemented,
            null,
            null,
            "按唯一任务号去重后进入 Completed 终态的任务数。"),
        new(
            FailedTasksId,
            "失败任务数",
            "单",
            MetricTimeBasis.Count,
            MetricAggregation.Cumulative,
            MetricSource.Task,
            MetricMaturity.Implemented,
            null,
            null,
            "按唯一任务号去重后进入 Failed 终态的任务数。"),
        new(
            CancelledTasksId,
            "取消任务数",
            "单",
            MetricTimeBasis.Count,
            MetricAggregation.Cumulative,
            MetricSource.Task,
            MetricMaturity.Implemented,
            null,
            null,
            "按唯一任务号去重后进入 Cancelled 终态的任务数。"),
        new(
            TaskPreemptionId,
            "任务抢占次数",
            "次",
            MetricTimeBasis.Count,
            MetricAggregation.Cumulative,
            MetricSource.Task,
            MetricMaturity.Implemented,
            null,
            null,
            "实际通过 TASK 抢占准入并完成停驻、解绑和重派的累计次数。"),
        new(
            ThroughputId,
            "吞吐量",
            "单/min",
            MetricTimeBasis.Simulation,
            MetricAggregation.Average,
            MetricSource.Task,
            MetricMaturity.Implemented,
            "完成任务数",
            "累计仿真时长 / 60",
            "完成任务数除以累计仿真分钟数；仿真时长为 0 时值为 0。"),
        new(
            AverageCycleId,
            "平均任务周期",
            "s",
            MetricTimeBasis.Simulation,
            MetricAggregation.Average,
            MetricSource.Task,
            MetricMaturity.Implemented,
            "有效周期样本之和",
            "有效周期样本数",
            "有效完成周期样本的算术平均；无样本时为 null。"),
        new(
            DistanceId,
            "累计里程",
            "m",
            MetricTimeBasis.Simulation,
            MetricAggregation.Cumulative,
            MetricSource.Fleet,
            MetricMaturity.Implemented,
            null,
            null,
            "全部机器人实际推进距离之和。"),
        new(
            TurnId,
            "累计转向",
            "deg",
            MetricTimeBasis.Simulation,
            MetricAggregation.Cumulative,
            MetricSource.Fleet,
            MetricMaturity.Implemented,
            null,
            null,
            "全部机器人实际旋转角度绝对值之和。"),
        new(
            WaitingId,
            "等待车·tick",
            "车·tick",
            MetricTimeBasis.Simulation,
            MetricAggregation.Cumulative,
            MetricSource.Traffic,
            MetricMaturity.Implemented,
            null,
            null,
            "各机器人处于等待通行状态拍数之和。"),
        new(
            ReservationRejectionId,
            "预约拒绝次数",
            "次",
            MetricTimeBasis.Count,
            MetricAggregation.Cumulative,
            MetricSource.Traffic,
            MetricMaturity.Implemented,
            null,
            null,
            "交通预约请求被拒绝的累计次数。"),
        new(
            PlanningCountId,
            "路径规划次数",
            "次",
            MetricTimeBasis.Count,
            MetricAggregation.Cumulative,
            MetricSource.Planning,
            MetricMaturity.Implemented,
            null,
            null,
            "已执行的路径规划请求累计次数。"),
        new(
            PlanningWallClockId,
            "累计规划耗时",
            "ms",
            MetricTimeBasis.WallClock,
            MetricAggregation.Cumulative,
            MetricSource.Planning,
            MetricMaturity.Implemented,
            null,
            null,
            "路径搜索函数内部真实耗时累计值。"),
        new(
            DeadlockRecoveryId,
            "死锁恢复次数",
            "次",
            MetricTimeBasis.Count,
            MetricAggregation.Cumulative,
            MetricSource.Traffic,
            MetricMaturity.Implemented,
            null,
            null,
            "实际执行退让恢复的累计次数。"),
        new(
            DeadlockRetryId,
            "死锁自动重试次数",
            "次",
            MetricTimeBasis.Count,
            MetricAggregation.Cumulative,
            MetricSource.Traffic,
            MetricMaturity.Implemented,
            null,
            null,
            "失败态按冷却策略自动重试的累计次数。"),
        new(
            RecoveryEpisodeId,
            "死锁恢复 episode 数",
            "次",
            MetricTimeBasis.Count,
            MetricAggregation.Cumulative,
            MetricSource.Traffic,
            MetricMaturity.Implemented,
            null,
            null,
            "受害者成功进入退让的恢复 episode 累计数；包含后续完成、放弃和失败。"),
        new(
            RecoveryDurationP50Id,
            "死锁恢复时长 P50",
            "tick",
            MetricTimeBasis.Simulation,
            MetricAggregation.Percentile,
            MetricSource.Traffic,
            MetricMaturity.Implemented,
            null,
            "已结束恢复 episode 数",
            "从受害者开始退让到退让完成、放弃或恢复失败的仿真 tick 中位数；无样本时为 null。"),
        new(
            RecoveryDurationP95Id,
            "死锁恢复时长 P95",
            "tick",
            MetricTimeBasis.Simulation,
            MetricAggregation.Percentile,
            MetricSource.Traffic,
            MetricMaturity.Implemented,
            null,
            "已结束恢复 episode 数",
            "恢复 episode 时长的 95 分位；无样本时为 null。"),
        new(
            RecoveryReentryRateId,
            "死锁恢复同环重入率",
            "%",
            MetricTimeBasis.Count,
            MetricAggregation.Average,
            MetricSource.Traffic,
            MetricMaturity.Implemented,
            "同恢复上下文重入次数",
            "恢复 episode 开始次数",
            "路径取得实质进展前再次成为受害者的比例；用于识别同一未解恢复上下文内的重复退让，不等同于完整等待环字符串相等。"),
        new(
            ExecutionFailureId,
            "执行失败次数",
            "次",
            MetricTimeBasis.Count,
            MetricAggregation.Cumulative,
            MetricSource.Simulation,
            MetricMaturity.Implemented,
            null,
            null,
            "设备拒绝、超时、断连或无响应触发执行失败收口的累计次数。"),
        new(
            ExecutionRetryId,
            "执行失败重试次数",
            "次",
            MetricTimeBasis.Count,
            MetricAggregation.Cumulative,
            MetricSource.Simulation,
            MetricMaturity.Implemented,
            null,
            null,
            "带自动目标的执行失败在冷却到期后实际开始重试的累计次数。"),
        new(
            PreparedPathId,
            "执行路径准备次数",
            "次",
            MetricTimeBasis.Count,
            MetricAggregation.Cumulative,
            MetricSource.Simulation,
            MetricMaturity.Implemented,
            null,
            null,
            "handoff 阶段成功准备并保存完整候选路径的次数。"),
        new(
            PreparedPathAcceptedId,
            "执行路径采用次数",
            "次",
            MetricTimeBasis.Count,
            MetricAggregation.Cumulative,
            MetricSource.Simulation,
            MetricMaturity.Implemented,
            null,
            null,
            "候选路径因目标、起点和交通版本仍匹配而在拍内被采用的次数。"),
        new(
            PreparedPathRejectedId,
            "执行路径回退次数",
            "次",
            MetricTimeBasis.Count,
            MetricAggregation.Cumulative,
            MetricSource.Simulation,
            MetricMaturity.Implemented,
            null,
            null,
            "候选路径因目标、起点或交通版本失配而被拒绝并回退重规划的次数。"),
        new(
            FrontierPathPlanningId,
            "执行前沿路径规划次数",
            "次",
            MetricTimeBasis.Count,
            MetricAggregation.Cumulative,
            MetricSource.Planning,
            MetricMaturity.Implemented,
            null,
            null,
            "机器人在逐车执行阶段、尚无活动路径时即时发起路径规划的次数。"),
        new(
            FrontierPathAcceptedId,
            "执行前沿路径采用次数",
            "次",
            MetricTimeBasis.Count,
            MetricAggregation.Cumulative,
            MetricSource.Planning,
            MetricMaturity.Implemented,
            null,
            null,
            "机器人在逐车执行阶段即时规划成功并形成活动路径的次数。"),
        new(
            MaximumReservedPathCellsId,
            "最大预约路径格数",
            "格",
            MetricTimeBasis.Simulation,
            MetricAggregation.Maximum,
            MetricSource.Traffic,
            MetricMaturity.Implemented,
            null,
            null,
            "运行期间单台机器人实际持有的最大交通预约格数，含当前格；用于识别绕行保护或转弯扩展造成的长预约。"),
    };

    private static readonly IReadOnlyDictionary<string, MetricDefinition> ById =
        DefinitionsArray.ToDictionary(value => value.MetricId, StringComparer.Ordinal);

    public static IReadOnlyList<MetricDefinition> Definitions { get; } =
        Array.AsReadOnly(DefinitionsArray);

    public static MetricsSnapshot CreateSnapshot(
        long sequence,
        ThroughputSnapshot throughput,
        FleetRuntimeMetrics runtime,
        IReadOnlyList<CompletedTaskMetricFact>? completedTaskFacts = null,
        int taskPreemptionCount = 0,
        double throughputBucketSeconds = DefaultThroughputBucketSeconds,
        int throughputBucketCount = DefaultThroughputBucketCount)
    {
        if (sequence < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(sequence));
        }

        if (throughputBucketCount is < 1 or > MaxThroughputBucketCount)
        {
            throw new ArgumentOutOfRangeException(
                nameof(throughputBucketCount),
                throughputBucketCount,
                $"吞吐分时桶数量必须在 1..{MaxThroughputBucketCount} 内。");
        }

        ValidateRuntimeMetrics(runtime);
        ValidateThroughput(throughput, runtime.SimulatedSeconds);
        if (taskPreemptionCount < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(taskPreemptionCount));
        }

        var completedTaskTimes =
            new Dictionary<string, double>(StringComparer.Ordinal);
        IReadOnlyList<CompletedTaskMetricFact> normalizedCompletedTaskFacts =
            Array.Empty<CompletedTaskMetricFact>();
        if (completedTaskFacts is not null)
        {
            foreach (CompletedTaskMetricFact fact in completedTaskFacts)
            {
                if (string.IsNullOrWhiteSpace(fact.TaskId)
                    || fact.TaskId.Length
                        > TaskEventTrace.MaxIdentifierCharacters
                    || fact.TaskId.Any(char.IsControl)
                    || !string.Equals(
                        fact.TaskId,
                        fact.TaskId.Trim(),
                        StringComparison.Ordinal)
                    || !double.IsFinite(fact.FinishedSimTime)
                    || fact.FinishedSimTime < 0.0
                    || fact.FinishedSimTime
                        > runtime.SimulatedSeconds + TimeToleranceSeconds)
                {
                    throw new ArgumentException(
                        "完成任务事实包含非法任务号、非法时间或未来完成时间。",
                        nameof(completedTaskFacts));
                }

                if (completedTaskTimes.TryGetValue(
                        fact.TaskId,
                        out double knownFinishedTime) &&
                    Math.Abs(knownFinishedTime - fact.FinishedSimTime) >
                    TimeToleranceSeconds)
                {
                    throw new ArgumentException(
                        $"完成任务 {fact.TaskId} 包含冲突的完成时间。",
                        nameof(completedTaskFacts));
                }

                completedTaskTimes[fact.TaskId] = fact.FinishedSimTime;
            }

            if (completedTaskTimes.Count != throughput.CompletedTasks)
            {
                throw new ArgumentException(
                    "完成任务事实数量与产能完成计数不一致。",
                    nameof(completedTaskFacts));
            }

            normalizedCompletedTaskFacts = Array.AsReadOnly(
                completedTaskTimes
                    .OrderBy(
                        pair => pair.Key,
                        StringComparer.Ordinal)
                    .Select(pair => new CompletedTaskMetricFact(
                        pair.Key,
                        pair.Value))
                    .ToArray());
        }

        var samples = new[]
        {
            Sample(CompletedTasksId, throughput.CompletedTasks, throughput.CompletedTasks),
            Sample(FailedTasksId, throughput.FailedTasks, throughput.FailedTasks),
            Sample(CancelledTasksId, throughput.CancelledTasks, throughput.CancelledTasks),
            Sample(TaskPreemptionId, taskPreemptionCount, 1),
            Sample(ThroughputId, throughput.ThroughputPerMinute, throughput.CompletedTasks),
            Sample(
                AverageCycleId,
                throughput.AverageCycleSeconds,
                throughput.AverageCycleSampleCount),
            Sample(DistanceId, runtime.TotalDrivingDistanceMeters, 1),
            Sample(TurnId, runtime.TotalTurnDegrees, 1),
            Sample(WaitingId, runtime.WaitingRobotTicks, 1),
            Sample(ReservationRejectionId, runtime.ReservationRejectionCount, 1),
            Sample(PlanningCountId, runtime.PathPlanningCount, 1),
            Sample(PlanningWallClockId, runtime.TotalPathPlanningMilliseconds, 1),
            Sample(DeadlockRecoveryId, runtime.DeadlockRecoveryCount, 1),
            Sample(DeadlockRetryId, runtime.DeadlockAutoRetryCount, 1),
            Sample(
                RecoveryEpisodeId,
                runtime.DeadlockRecoveryEpisodes.StartedCount,
                1),
            Sample(
                RecoveryDurationP50Id,
                runtime.DeadlockRecoveryEpisodes.DurationP50Ticks,
                runtime.DeadlockRecoveryEpisodes.TerminalCount),
            Sample(
                RecoveryDurationP95Id,
                runtime.DeadlockRecoveryEpisodes.DurationP95Ticks,
                runtime.DeadlockRecoveryEpisodes.TerminalCount),
            Sample(
                RecoveryReentryRateId,
                runtime.DeadlockRecoveryEpisodes.ReentryRatePercent,
                runtime.DeadlockRecoveryEpisodes.StartedCount),
            Sample(ExecutionFailureId, runtime.ExecutionFailureCount, 1),
            Sample(ExecutionRetryId, runtime.ExecutionRetryCount, 1),
            Sample(PreparedPathId, runtime.PreparedPathCount, 1),
            Sample(PreparedPathAcceptedId, runtime.PreparedPathAcceptedCount, 1),
            Sample(PreparedPathRejectedId, runtime.PreparedPathRejectedCount, 1),
            Sample(FrontierPathPlanningId, runtime.FrontierPathPlanningCount, 1),
            Sample(FrontierPathAcceptedId, runtime.FrontierPathAcceptedCount, 1),
            Sample(
                MaximumReservedPathCellsId,
                runtime.MaximumReservedPathCells,
                1),
        };

        return new MetricsSnapshot(
            SchemaVersion,
            sequence,
            runtime.TickCount,
            runtime.SimulatedSeconds,
            Array.AsReadOnly(samples),
            BuildThroughputBuckets(
                normalizedCompletedTaskFacts,
                runtime.SimulatedSeconds,
                throughputBucketSeconds,
                throughputBucketCount));
    }

    private static MetricSample Sample(
        string metricId,
        double? value,
        long sampleCount)
    {
        if (sampleCount < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(sampleCount));
        }

        return new MetricSample(ById[metricId], value, sampleCount);
    }

    private static void ValidateThroughput(
        ThroughputSnapshot throughput,
        double simulatedSeconds)
    {
        if (throughput.CompletedTasks < 0
            || throughput.FailedTasks < 0
            || throughput.CancelledTasks < 0
            || !double.IsFinite(throughput.ThroughputPerMinute)
            || throughput.ThroughputPerMinute < 0.0
            || throughput.AverageCycleSampleCount < 0
            || throughput.AverageCycleSampleCount > throughput.CompletedTasks
            || (throughput.AverageCycleSampleCount == 0)
                != (throughput.AverageCycleSeconds is null)
            || throughput.AverageCycleSeconds is { } averageCycle
                && (!double.IsFinite(averageCycle) || averageCycle < 0.0))
        {
            throw new ArgumentOutOfRangeException(
                nameof(throughput),
                "产能快照包含负计数、非法吞吐或非法周期。");
        }

        double expectedThroughput = simulatedSeconds > 0.0
            ? throughput.CompletedTasks / (simulatedSeconds / 60.0)
            : 0.0;
        if (!double.IsFinite(expectedThroughput))
        {
            expectedThroughput = double.MaxValue;
        }

        double tolerance =
            Math.Max(1.0, Math.Abs(expectedThroughput)) * 1e-9;
        if (Math.Abs(throughput.ThroughputPerMinute - expectedThroughput)
            > tolerance)
        {
            throw new ArgumentOutOfRangeException(
                nameof(throughput),
                "吞吐量与完成计数或仿真时长不一致。");
        }
    }

    private static void ValidateRuntimeMetrics(FleetRuntimeMetrics runtime)
    {
        if (runtime.TickCount < 0
            || !double.IsFinite(runtime.SimulatedSeconds)
            || runtime.SimulatedSeconds < 0.0
            || !double.IsFinite(runtime.TotalDrivingDistanceMeters)
            || runtime.TotalDrivingDistanceMeters < 0.0
            || !double.IsFinite(runtime.TotalTurnDegrees)
            || runtime.TotalTurnDegrees < 0.0
            || runtime.WaitingRobotTicks < 0
            || runtime.ReservationRejectionCount < 0
            || runtime.PathPlanningCount < 0
            || !double.IsFinite(runtime.TotalPathPlanningMilliseconds)
            || runtime.TotalPathPlanningMilliseconds < 0.0
            || runtime.DeadlockRecoveryCount < 0
            || runtime.DeadlockAutoRetryCount < 0
            || runtime.TrafficAwarePlanningCount < 0
            || runtime.TrafficAwarePlanningFallbackCount < 0
            || runtime.TrafficAwarePlanningCount
                > runtime.PathPlanningCount
            || runtime.TrafficAwarePlanningFallbackCount
                > runtime.TrafficAwarePlanningCount
            || runtime.ExecutionFailureCount < 0
            || runtime.ExecutionRetryCount < 0
            || runtime.PreparedPathCount < 0
            || runtime.PreparedPathAcceptedCount < 0
            || runtime.PreparedPathRejectedCount < 0
            || runtime.PreparedPathAcceptedCount
                > runtime.PreparedPathCount
            || runtime.PreparedPathRejectedCount
                > runtime.PreparedPathCount
            || (runtime.PreparedPathCount != int.MaxValue &&
                (long)runtime.PreparedPathAcceptedCount +
                runtime.PreparedPathRejectedCount >
                runtime.PreparedPathCount)
            || runtime.FrontierPathPlanningCount < 0
            || runtime.FrontierPathAcceptedCount < 0
            || runtime.FrontierPathPlanningCount
                > runtime.PathPlanningCount
            || runtime.FrontierPathAcceptedCount
                > runtime.FrontierPathPlanningCount
            || runtime.MaximumReservedPathCells < 0
            || !IsValidDeadlockRecoveryEpisodes(
                runtime.DeadlockRecoveryEpisodes)
            || runtime.EventReplanAttemptCount < 0
            || runtime.EventReplanAttemptCount
                > runtime.PathPlanningCount
            || runtime.EventReplanSkippedUnchangedCount < 0
            || runtime.EventReplanSkippedUnchangedCount
                > runtime.EventReplanAttemptCount
            || runtime.EventReplanInstalledCount < 0
            || runtime.EventReplanInstalledCount
                > runtime.EventReplanAttemptCount
            || runtime.EventReplanQualityRejectedCount < 0
            || runtime.EventReplanQualityRejectedCount
                > runtime.EventReplanAttemptCount
            || (long)runtime.EventReplanSkippedUnchangedCount +
                runtime.EventReplanInstalledCount +
                runtime.EventReplanQualityRejectedCount >
                runtime.EventReplanAttemptCount)
        {
            throw new ArgumentOutOfRangeException(
                nameof(runtime),
                "运行累计指标包含负值、非有限数值或不可能的包含关系。");
        }
    }

    private static bool IsValidDeadlockRecoveryEpisodes(
        DeadlockRecoveryEpisodeMetrics metrics)
    {
        int terminalCount = metrics.TerminalCount;
        if (metrics.StartedCount < 0
            || metrics.CompletedCount < 0
            || metrics.AbortedCount < 0
            || metrics.FailedCount < 0
            || terminalCount < 0
            || terminalCount > metrics.StartedCount
            || metrics.ReentryCount < 0
            || metrics.ReentryCount > metrics.StartedCount
            || metrics.DurationMaxTicks < 0)
        {
            return false;
        }

        if ((metrics.StartedCount == 0)
            != (metrics.ReentryRatePercent is null))
        {
            return false;
        }

        if (metrics.ReentryRatePercent is { } reentryRate
            && (!double.IsFinite(reentryRate)
                || reentryRate < 0.0
                || reentryRate > 100.0))
        {
            return false;
        }

        if (terminalCount == 0)
        {
            return metrics.DurationP50Ticks is null
                && metrics.DurationP95Ticks is null;
        }

        if (metrics.DurationP50Ticks is not { } p50
            || metrics.DurationP95Ticks is not { } p95
            || !double.IsFinite(p50)
            || !double.IsFinite(p95)
            || p50 < 0.0
            || p95 < 0.0
            || p50 > p95
            || p95 > metrics.DurationMaxTicks)
        {
            return false;
        }

        return true;
    }

    private static IReadOnlyList<ThroughputBucketSnapshot> BuildThroughputBuckets(
        IReadOnlyList<CompletedTaskMetricFact> facts,
        double sampleSimTime,
        double bucketSeconds,
        int bucketCount)
    {
        if (!double.IsFinite(bucketSeconds) || bucketSeconds <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(bucketSeconds));
        }

        if (bucketCount < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(bucketCount));
        }

        CompletedTaskMetricFact[] unique = facts.ToArray();
        double currentBucket =
            Math.Floor(sampleSimTime / bucketSeconds);
        if (!double.IsFinite(currentBucket))
        {
            throw new ArgumentOutOfRangeException(
                nameof(bucketSeconds),
                "产能分时桶无法由当前仿真时间确定。");
        }

        var buckets = new List<ThroughputBucketSnapshot>(bucketCount);
        for (int offset = bucketCount - 1; offset >= 0; offset--)
        {
            double index = currentBucket - offset;
            if (index < 0)
            {
                continue;
            }

            double start = index * bucketSeconds;
            double end = start + bucketSeconds;
            if (start > sampleSimTime + 1e-9)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(bucketSeconds),
                    "产能分时桶起点晚于采样时间。");
            }

            int completed = unique.Count(fact =>
                fact.FinishedSimTime >= start
                && fact.FinishedSimTime < end);
            buckets.Add(new ThroughputBucketSnapshot(start, bucketSeconds, completed));
        }

        return Array.AsReadOnly(buckets.ToArray());
    }
}
