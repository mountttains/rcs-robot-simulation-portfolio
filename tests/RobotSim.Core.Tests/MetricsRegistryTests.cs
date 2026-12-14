using RobotSim.Core.Metrics;
using RobotSim.Core.Simulation;

namespace RobotSim.Core.Tests;

public class MetricsRegistryTests
{
    [Fact]
    public void Definitions_HaveUniqueIdsAndCompleteMetadata()
    {
        Assert.NotEmpty(MetricRegistry.Definitions);
        Assert.Equal(
            MetricRegistry.Definitions.Count,
            MetricRegistry.Definitions.Select(value => value.MetricId)
                .Distinct(StringComparer.Ordinal)
                .Count());

        foreach (MetricDefinition definition in MetricRegistry.Definitions)
        {
            Assert.StartsWith("STAT-", definition.MetricId);
            Assert.False(string.IsNullOrWhiteSpace(definition.DisplayName));
            Assert.False(string.IsNullOrWhiteSpace(definition.Unit));
            Assert.Equal(MetricMaturity.Implemented, definition.Maturity);
        }
    }

    [Fact]
    public void Snapshot_MapsTaskAndFleetFactsWithSampleMetadata()
    {
        var throughput = new ThroughputSnapshot(
            CompletedTasks: 2,
            FailedTasks: 1,
            CancelledTasks: 0,
            ThroughputPerMinute: 4.0,
            AverageCycleSeconds: 15.0,
            AverageCycleSampleCount: 2);
        var runtime = new FleetRuntimeMetrics(
            TickCount: 120,
            SimulatedSeconds: 30.0,
            TotalDrivingDistanceMeters: 12.5,
            TotalTurnDegrees: 180.0,
            WaitingRobotTicks: 9,
            ReservationRejectionCount: 3,
            PathPlanningCount: 9,
            TotalPathPlanningMilliseconds: 4.5,
            DeadlockRecoveryCount: 1,
            DeadlockAutoRetryCount: 4,
            ExecutionFailureCount: 6,
            ExecutionRetryCount: 2,
            PreparedPathCount: 9,
            PreparedPathAcceptedCount: 6,
            PreparedPathRejectedCount: 3,
            FrontierPathPlanningCount: 7,
            FrontierPathAcceptedCount: 6,
            MaximumReservedPathCells: 11,
            DeadlockRecoveryEpisodes: new(
                StartedCount: 5,
                CompletedCount: 3,
                AbortedCount: 1,
                FailedCount: 1,
                DurationP50Ticks: 10,
                DurationP95Ticks: 20,
                DurationMaxTicks: 25,
                ReentryCount: 1,
                ReentryRatePercent: 20));

        MetricsSnapshot snapshot = MetricRegistry.CreateSnapshot(
            sequence: 7,
            throughput,
            runtime,
            taskPreemptionCount: 5);

        Assert.Equal(MetricRegistry.SchemaVersion, snapshot.SchemaVersion);
        Assert.Equal(7, snapshot.SampleSequence);
        Assert.Equal(120, snapshot.SampleTick);
        Assert.Equal(30.0, snapshot.SampleSimTime, precision: 9);
        Assert.Equal(2.0, snapshot.GetRequiredValue("STAT-TASK-COMPLETED-001"));
        Assert.Equal(4.0, snapshot.GetRequiredValue("STAT-TASK-THROUGHPUT-001"));
        Assert.Equal(15.0, snapshot.GetRequiredValue("STAT-TASK-CYCLE-AVG-001"));
        Assert.Equal(
            2,
            snapshot.GetRequiredSample("STAT-TASK-CYCLE-AVG-001").SampleCount);
        Assert.Equal(12.5, snapshot.GetRequiredValue("STAT-FLEET-DISTANCE-001"));
        Assert.Equal(4.5, snapshot.GetRequiredValue("STAT-PLAN-ELAPSED-WALL-001"));
        Assert.Equal(6, snapshot.GetRequiredValue("STAT-EXEC-FAILURE-001"));
        Assert.Equal(2, snapshot.GetRequiredValue("STAT-EXEC-RETRY-001"));
        Assert.Equal(9, snapshot.GetRequiredValue("STAT-EXEC-PATH-PREPARED-001"));
        Assert.Equal(6, snapshot.GetRequiredValue("STAT-EXEC-PATH-ACCEPTED-001"));
        Assert.Equal(3, snapshot.GetRequiredValue("STAT-EXEC-PATH-REJECTED-001"));
        Assert.Equal(7, snapshot.GetRequiredValue("STAT-PLAN-FRONTIER-001"));
        Assert.Equal(6, snapshot.GetRequiredValue("STAT-EXEC-FRONTIER-ACCEPTED-001"));
        Assert.Equal(
            11,
            snapshot.GetRequiredValue(
                MetricRegistry.MaximumReservedPathCellsId));
        Assert.Equal(
            MetricAggregation.Maximum,
            snapshot.GetRequiredSample(
                MetricRegistry.MaximumReservedPathCellsId)
                .Definition.Aggregation);
        Assert.Equal(
            5,
            snapshot.GetRequiredValue(MetricRegistry.RecoveryEpisodeId));
        Assert.Equal(
            10,
            snapshot.GetRequiredValue(MetricRegistry.RecoveryDurationP50Id));
        Assert.Equal(
            20,
            snapshot.GetRequiredValue(MetricRegistry.RecoveryDurationP95Id));
        Assert.Equal(
            20,
            snapshot.GetRequiredValue(MetricRegistry.RecoveryReentryRateId));
        Assert.Equal(
            MetricAggregation.Percentile,
            snapshot.GetRequiredSample(MetricRegistry.RecoveryDurationP50Id)
                .Definition.Aggregation);
        Assert.Equal(5, snapshot.GetRequiredValue("STAT-TASK-PREEMPTION-001"));
        Assert.Equal(
            MetricTimeBasis.WallClock,
            snapshot.GetRequiredSample("STAT-PLAN-ELAPSED-WALL-001")
                .Definition.TimeBasis);
    }

    [Fact]
    public void MissingCycleAverage_RemainsNullWithZeroSamples()
    {
        var throughput = new ThroughputSnapshot(0, 0, 0, 0.0, null);
        var runtime = new FleetRuntimeMetrics();

        MetricsSnapshot snapshot = MetricRegistry.CreateSnapshot(
            sequence: 1,
            throughput,
            runtime);
        MetricSample cycle = snapshot.GetRequiredSample("STAT-TASK-CYCLE-AVG-001");

        Assert.Null(cycle.Value);
        Assert.Equal(0, cycle.SampleCount);
        MetricSample recoveryP50 = snapshot.GetRequiredSample(
            MetricRegistry.RecoveryDurationP50Id);
        Assert.Null(recoveryP50.Value);
        Assert.Equal(0, recoveryP50.SampleCount);
    }

    [Fact]
    public void Snapshot_ExposesReadOnlyIndependentCollection()
    {
        MetricsSnapshot snapshot = MetricRegistry.CreateSnapshot(
            sequence: 1,
            new ThroughputSnapshot(0, 0, 0, 0.0, null),
            new FleetRuntimeMetrics());

        Assert.Throws<NotSupportedException>(() =>
        {
            ((IList<MetricSample>)snapshot.Metrics)[0] =
                snapshot.Metrics[1];
        });
    }

    [Fact]
    public void ThroughputBuckets_AreDeduplicatedAndUseSimulationTime()
    {
        var runtime = new FleetRuntimeMetrics(
            TickCount: 1300,
            SimulatedSeconds: 65.0,
            TotalDrivingDistanceMeters: 0.0,
            TotalTurnDegrees: 0.0,
            WaitingRobotTicks: 0,
            ReservationRejectionCount: 0,
            PathPlanningCount: 0,
            TotalPathPlanningMilliseconds: 0.0,
            DeadlockRecoveryCount: 0,
            DeadlockAutoRetryCount: 0);
        CompletedTaskMetricFact[] facts =
        {
            new("T1", 61.0),
            new("T1", 61.0),
            new("T2", 31.0),
            new("T3", 32.0),
            new("T4", 2.0),
        };

        MetricsSnapshot snapshot = MetricRegistry.CreateSnapshot(
            sequence: 3,
            new ThroughputSnapshot(4, 0, 0, 4.0 / (65.0 / 60.0), null),
            runtime,
            facts,
            throughputBucketSeconds: 30.0,
            throughputBucketCount: 3);

        Assert.Equal(
            new[]
            {
                new ThroughputBucketSnapshot(0.0, 30.0, 1),
                new ThroughputBucketSnapshot(30.0, 30.0, 2),
                new ThroughputBucketSnapshot(60.0, 30.0, 1),
            },
            snapshot.ThroughputBuckets);
    }
}
