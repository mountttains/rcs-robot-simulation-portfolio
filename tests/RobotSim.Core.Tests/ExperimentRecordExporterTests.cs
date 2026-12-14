using RobotSim.Core.Algorithms;
using RobotSim.Core.Dispatch;
using RobotSim.Core.Map;
using RobotSim.Core.Metrics;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;

namespace RobotSim.Core.Tests;

public class ExperimentRecordExporterTests
{
    [Fact]
    public void CreateManifest_UsesExperimentIdentityAdrAndActualExecutionProfile()
    {
        SortingRuntimeSnapshot snapshot = CreateSnapshot();
        var recordedAt = DateTimeOffset.Parse("2026-12-02T08:30:00Z");

        ExperimentManifest manifest = ExperimentRecordExporter.CreateManifest(
            snapshot,
            " exp-0002 ",
            new[] { "adr-0003", "ADR-0002", "ADR-0002" },
            "单元测试",
            recordedAt);

        Assert.Equal(ExperimentRecordFormat.CurrentVersion, manifest.FormatVersion);
        Assert.Equal("EXP-0002", manifest.ExperimentId);
        Assert.Equal(recordedAt, manifest.RecordedAtUtc);
        Assert.Equal(new[] { "ADR-0002", "ADR-0003" }, manifest.LinkedAdrIds);
        Assert.Same(snapshot.ExecutionProfile, manifest.Execution);
        Assert.Equal("单元测试", manifest.Notes);
    }

    [Fact]
    public void Serialize_ContainsTraceableConfigurationAndSamplePoint()
    {
        ExperimentManifest manifest = CreateManifest();
        SortingRuntimeSnapshot snapshot = CreateSnapshot();

        string json = ExperimentRecordExporter.Serialize(manifest, snapshot);

        Assert.Contains(ExperimentRecordFormat.CurrentVersion, json);
        Assert.Contains("\"experimentId\": \"EXP-0002\"", json);
        Assert.Contains("\"linkedAdrIds\": [", json);
        Assert.Contains("\"ADR-0002\"", json);
        Assert.Contains("\"scenarioName\": \"分拣中心\"", json);
        Assert.Contains("\"generationSeed\": 20261201", json);
        Assert.Contains("\"pathPlanner\": \"Dijkstra\"", json);
        Assert.Contains("\"trafficPolicy\": \"TrafficController\"", json);
        Assert.Contains("\"taskPolicies\"", json);
        Assert.Contains(
            "\"assignmentPolicy\": \"NearestIdleRobotAssignmentPolicy\"",
            json);
        Assert.Contains(
            "\"returnPolicy\": \"DefaultTaskReturnPolicy\"",
            json);
        Assert.Contains("\"priorityPolicy\": \"FifoTaskPriorityPolicy\"", json);
        Assert.Contains("\"preemptionPolicy\": \"NeverPreemptTaskPreemptionPolicy\"", json);
        Assert.Contains(
            "\"executionFailurePolicy\": \"PreserveTaskExecutionFailurePolicy\"",
            json);
        Assert.Contains("\"minimumPickupServiceCapacity\": 1", json);
        Assert.Contains("\"maximumPickupServiceCapacity\": 1", json);
        Assert.Contains("\"minimumPickupQueueCellCount\": 0", json);
        Assert.Contains("\"maximumPickupQueueCellCount\": 0", json);
        Assert.Contains("\"trafficAwarePlanning\": true", json);
        Assert.Contains("\"tickCount\": 42", json);
        Assert.Contains("\"simulatedSeconds\": 2.1", json);
        Assert.Contains("\"version\": 9", json);
        Assert.Contains("\"completedTasks\": 0", json);
        Assert.Contains("\"schemaVersion\": \"rcs-metrics-v1\"", json);
        Assert.Contains(
            "\"metricId\": \"STAT-TASK-COMPLETED-001\"",
            json);
    }

    [Fact]
    public async Task SaveAsync_WritesCompleteFileWithoutTempRemainder()
    {
        string directory = Path.Combine(
            Path.GetTempPath(),
            "RcsRobotSimulation",
            Guid.NewGuid().ToString("N"));
        string path = Path.Combine(directory, "experiment.json");

        try
        {
            await ExperimentRecordExporter.SaveAsync(
                path,
                CreateManifest(),
                CreateSnapshot());

            Assert.True(File.Exists(path));
            Assert.False(File.Exists(path + ".tmp"));
            Assert.Contains(
                ExperimentRecordFormat.CurrentVersion,
                await File.ReadAllTextAsync(path));
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("EXP-1")]
    [InlineData("EXP-00001")]
    [InlineData("TEST-0002")]
    [InlineData("EXP-0001")]
    public void ExperimentIdentifier_RejectsTemplateOrMalformedIds(string experimentId)
    {
        Assert.Throws<ArgumentException>(
            () => ExperimentIdentifier.NormalizeExperimentId(experimentId));
    }

    [Fact]
    public void ExperimentIdentifier_RequiresAtLeastOneAdr()
    {
        Assert.Throws<ArgumentException>(
            () => ExperimentIdentifier.NormalizeAdrIds(Array.Empty<string>()));
    }

    [Fact]
    public void ExecutionProfile_RejectsIncompleteOrInvertedPickupCapacityRange()
    {
        Assert.Throws<ArgumentException>(() =>
            CreateProfile(new ExperimentTaskProfile(
                MaxTasksPerRobot: 1,
                NoProgressTimeoutSeconds: 120.0,
                StandbyCellCount: 4,
                RelayAfterDrop: false,
                AutoIssueEnabled: false,
                MinimumPickupServiceCapacity: 1,
                MaximumPickupServiceCapacity: null)));
        Assert.Throws<ArgumentException>(() =>
            CreateProfile(new ExperimentTaskProfile(
                MaxTasksPerRobot: 1,
                NoProgressTimeoutSeconds: 120.0,
                StandbyCellCount: 4,
                RelayAfterDrop: false,
                AutoIssueEnabled: false,
                MinimumPickupServiceCapacity: 3,
                MaximumPickupServiceCapacity: 2)));
        Assert.Throws<ArgumentException>(() =>
            CreateProfile(new ExperimentTaskProfile(
                MaxTasksPerRobot: 1,
                NoProgressTimeoutSeconds: 120.0,
                StandbyCellCount: 4,
                RelayAfterDrop: false,
                AutoIssueEnabled: false,
                MinimumPickupServiceCapacity: 1,
                MaximumPickupServiceCapacity: 1,
                MinimumPickupQueueCellCount: 0,
                MaximumPickupQueueCellCount: null)));
    }

    private static ExperimentManifest CreateManifest()
    {
        return ExperimentRecordExporter.CreateManifest(
            CreateSnapshot(),
            "EXP-0002",
            new[] { "ADR-0002" },
            "unit-test",
            DateTimeOffset.Parse("2026-12-02T00:00:00Z"));
    }

    private static SortingRuntimeSnapshot CreateSnapshot()
    {
        var robot = new AgvSnapshot(
            "R01",
            new Pose2D(0.275, 0.275, 0.0),
            DispatchState.Idle,
            new GridPosition(0, 0),
            SpeedMps: 0.0,
            GoalCell: null,
            WaitingForRobotId: null,
            RemainingPath: Array.Empty<GridPosition>(),
            ReservedPath: new[] { new GridPosition(0, 0) },
            ExecutionOutcome: null);
        var fleet = new FleetSnapshot(
            new[] { robot },
            TickCount: 42,
            SimulatedSeconds: 2.1,
            DeadlockCycle: Array.Empty<string>());
        var throughput = new ThroughputSnapshot(0, 0, 0, 0.0, null);
        var runtimeMetrics = new FleetRuntimeMetrics(
            TickCount: 42,
            SimulatedSeconds: 2.1,
            TotalDrivingDistanceMeters: 0.0,
            TotalTurnDegrees: 0.0,
            WaitingRobotTicks: 0,
            ReservationRejectionCount: 0,
            PathPlanningCount: 0,
            TotalPathPlanningMilliseconds: 0.0,
            DeadlockRecoveryCount: 0,
            DeadlockAutoRetryCount: 0);
        return new SortingRuntimeSnapshot(
            Version: 9,
            Fleet: fleet,
            Tasks: Array.Empty<SortingTaskSnapshot>(),
            Throughput: throughput,
            RuntimeMetrics: runtimeMetrics,
            DeadlockRecoveryCount: 0,
            TaskPreemptionCount: 0,
            AutoIssueEnabled: false,
            ExecutionProfile: CreateProfile(),
            Metrics: MetricRegistry.CreateSnapshot(9, throughput, runtimeMetrics));
    }

    internal static ExperimentExecutionProfile CreateProfile(
        ExperimentTaskProfile? task = null) =>
        new(
            "sorting-center",
            "分拣中心",
            20261201,
            new ExperimentMapSummary(
                Rows: 30,
                Columns: 30,
                CellSizeMeters: 0.55,
                ObstacleCount: 72,
                WalkableCellCount: 828,
                StationCount: 12,
                ZoneCount: 2),
            MapFingerprintAlgorithm: "SHA-256",
            MapFingerprint: new string('a', 64),
            RobotCount: 1,
            PathPlanner: "Dijkstra",
            TrafficPolicy: "TrafficController",
            AlgorithmProfileId:
                new AlgorithmProfile("Dijkstra").ProfileId,
            FleetTuning: FleetTuningOptions.EfficiencyFirst,
            Task: task ?? new ExperimentTaskProfile(
                MaxTasksPerRobot: 1,
                NoProgressTimeoutSeconds: 120.0,
                StandbyCellCount: 4,
                RelayAfterDrop: false,
                AutoIssueEnabled: false,
                MinimumPickupServiceCapacity: 1,
                MaximumPickupServiceCapacity: 1,
                MinimumPickupQueueCellCount: 0,
                MaximumPickupQueueCellCount: 0),
            TaskPolicies: new TaskPolicyProfile(
                assignmentPolicy: "NearestIdleRobotAssignmentPolicy",
                returnPolicy: "DefaultTaskReturnPolicy",
                priorityPolicy: "FifoTaskPriorityPolicy",
                preemptionPolicy: "NeverPreemptTaskPreemptionPolicy",
                executionFailurePolicy: "PreserveTaskExecutionFailurePolicy"),
            MaxSpeedMps: 1.5,
            AccelerationMps2: 2.0,
            AngularSpeedDegPerSec: 90.0);
}
