using RobotSim.Core.Simulation;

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
public sealed record MetricDefinition(
    string MetricId,
    string DisplayName,
    string Unit,
    MetricTimeBasis TimeBasis,
    MetricAggregation Aggregation,
    MetricSource Source,
    MetricMaturity Maturity,
    string? Numerator,
    string? Denominator,
    string Description);

/// <summary>指标定义与某一拍观测值的组合。</summary>
public readonly record struct MetricSample(
    MetricDefinition Definition,
    double? Value,
    long SampleCount);

/// <summary>计算分时产能所需的终态事实；不依赖 TASK 的可变对象。</summary>
public readonly record struct CompletedTaskMetricFact(
    string TaskId,
    double FinishedSimTime);

public sealed record ThroughputBucketSnapshot(
    double BucketStartSimTime,
    double WidthSeconds,
    int CompletedTasks);

/// <summary>版本化、不可变的统一指标快照。</summary>
public sealed record MetricsSnapshot(
    string SchemaVersion,
    long SampleSequence,
    long SampleTick,
    double SampleSimTime,
    IReadOnlyList<MetricSample> Metrics,
    IReadOnlyList<ThroughputBucketSnapshot> ThroughputBuckets)
{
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
    public const string SchemaVersion = "rcs-metrics-v1";
    public const double DefaultThroughputBucketSeconds = 30.0;
    public const int DefaultThroughputBucketCount = 12;

    public const string CompletedTasksId = "STAT-TASK-COMPLETED-001";
    public const string FailedTasksId = "STAT-TASK-FAILED-001";
    public const string CancelledTasksId = "STAT-TASK-CANCELLED-001";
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
        double throughputBucketSeconds = DefaultThroughputBucketSeconds,
        int throughputBucketCount = DefaultThroughputBucketCount)
    {
        if (sequence < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(sequence));
        }

        var samples = new[]
        {
            Sample(CompletedTasksId, throughput.CompletedTasks, throughput.CompletedTasks),
            Sample(FailedTasksId, throughput.FailedTasks, throughput.FailedTasks),
            Sample(CancelledTasksId, throughput.CancelledTasks, throughput.CancelledTasks),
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
        };

        return new MetricsSnapshot(
            SchemaVersion,
            sequence,
            runtime.TickCount,
            runtime.SimulatedSeconds,
            Array.AsReadOnly(samples),
            BuildThroughputBuckets(
                completedTaskFacts ?? Array.Empty<CompletedTaskMetricFact>(),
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

        CompletedTaskMetricFact[] unique = facts
            .GroupBy(fact => fact.TaskId, StringComparer.Ordinal)
            .Select(group => group.First())
            .ToArray();
        int currentBucket = (int)Math.Floor(sampleSimTime / bucketSeconds);
        var buckets = new List<ThroughputBucketSnapshot>(bucketCount);
        for (int index = currentBucket - bucketCount + 1;
             index <= currentBucket;
             index++)
        {
            if (index < 0)
            {
                continue;
            }

            double start = index * bucketSeconds;
            double end = start + bucketSeconds;
            int completed = unique.Count(fact =>
                fact.FinishedSimTime >= start
                && fact.FinishedSimTime < end);
            buckets.Add(new ThroughputBucketSnapshot(start, bucketSeconds, completed));
        }

        return Array.AsReadOnly(buckets.ToArray());
    }
}
