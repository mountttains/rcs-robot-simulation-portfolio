using System.Text.Json.Nodes;
using RobotSim.Core.Dispatch;
using RobotSim.Core.Map;
using RobotSim.Core.Metrics;
using RobotSim.Core.Persistence;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;
using RobotSim.Core.Tasks;

namespace RobotSim.Core.Tests;

public class ExperimentComparisonTests
{
    [Fact]
    public void Compare_CompatibleRecordsPreservesContextAndReportsImprovement()
    {
        ExperimentRecord baseline = CreateRecord(
            completedTasks: 8,
            scenarioId: "sorting-center",
            seed: 20261201,
            priorityPolicy: "FifoTaskPriorityPolicy");
        ExperimentRecord variant = CreateRecord(
            completedTasks: 9,
            scenarioId: "sorting-center",
            seed: 20261201,
            priorityPolicy: "HighestPriorityThenFifoTaskPriorityPolicy");

        ExperimentComparisonReport report =
            ExperimentComparisonEvaluator.Compare(baseline, variant);

        Assert.Equal(ExperimentComparisonStatus.Comparable, report.Status);
        Assert.Equal("EXP-0011", report.ExperimentId);
        Assert.Equal(new[] { "ADR-0007" }, report.LinkedAdrIds);
        Assert.Equal("sorting-center", report.ScenarioId);
        Assert.Equal(20261201, report.GenerationSeed);
        Assert.Equal(4, report.RobotCount);
        Assert.Equal(10, report.TaskCount);
        Assert.Equal("FifoTaskPriorityPolicy", report.BaselineTaskPolicies.PriorityPolicy);
        Assert.Equal(
            "HighestPriorityThenFifoTaskPriorityPolicy",
            report.VariantTaskPolicies.PriorityPolicy);
        Assert.Equal(8, report.BaselineCompletedTasks);
        Assert.Equal(9, report.VariantCompletedTasks);
        Assert.Equal(1, report.DeltaCompletedTasks);
        Assert.Equal(
            ExperimentCompletionDirection.Improved,
            report.CompletionDirection);
        ExperimentComparisonDifference changed = Assert.Single(
            report.ConfigurationDifferences);
        Assert.Equal("taskPolicies", changed.Field);
        Assert.Empty(report.BlockingDifferences);
        Assert.True(report.RequiresAdditionalRuns);
        Assert.False(report.CanSupportDecision);
    }

    [Fact]
    public void Compare_CompatibleRecordsReportsCompletionRegression()
    {
        ExperimentRecord baseline = CreateRecord(completedTasks: 7);
        ExperimentRecord variant = CreateRecord(completedTasks: 5);

        ExperimentComparisonReport report =
            ExperimentComparisonEvaluator.Compare(baseline, variant);

        Assert.Equal(ExperimentComparisonStatus.Comparable, report.Status);
        Assert.Equal(-2, report.DeltaCompletedTasks);
        Assert.Equal(
            ExperimentCompletionDirection.Regressed,
            report.CompletionDirection);
    }

    [Fact]
    public void Compare_DifferentSeedBlocksCompletionComparison()
    {
        ExperimentRecord baseline = CreateRecord(seed: 20261201);
        ExperimentRecord variant = CreateRecord(seed: 20261202);

        ExperimentComparisonReport report =
            ExperimentComparisonEvaluator.Compare(baseline, variant);

        Assert.Equal(ExperimentComparisonStatus.Incompatible, report.Status);
        Assert.Null(report.BaselineCompletedTasks);
        Assert.Null(report.VariantCompletedTasks);
        Assert.Null(report.CompletionDirection);
        Assert.Contains(
            report.BlockingDifferences,
            difference => difference.Field == "generationSeed");
    }

    [Fact]
    public void Compare_DifferentTaskInputsBlocksCompletionComparison()
    {
        ExperimentRecord baseline = CreateRecord(completedTasks: 1, taskCount: 1);
        ExperimentRecord variant = CreateRecord(completedTasks: 1, taskCount: 2);

        ExperimentComparisonReport report =
            ExperimentComparisonEvaluator.Compare(baseline, variant);

        Assert.Equal(ExperimentComparisonStatus.Incompatible, report.Status);
        Assert.Null(report.CompletionDirection);
        Assert.Contains(
            report.BlockingDifferences,
            difference => difference.Field == "taskInputs");
    }

    [Fact]
    public void Compare_DifferentMapFingerprintBlocksCompletionComparison()
    {
        ExperimentRecord baseline = CreateRecord(
            mapFingerprint: new string('a', 64));
        ExperimentRecord variant = CreateRecord(
            mapFingerprint: new string('b', 64));

        ExperimentComparisonReport report =
            ExperimentComparisonEvaluator.Compare(baseline, variant);

        Assert.Equal(ExperimentComparisonStatus.Incompatible, report.Status);
        Assert.Contains(
            report.BlockingDifferences,
            difference => difference.Field == "mapFingerprint");

        Assert.Throws<ArgumentException>(() =>
            CreateRecord(mapFingerprint: string.Empty));
    }

    [Theory]
    [InlineData("format")]
    [InlineData("manifestExecution")]
    public void Compare_UnsupportedOrTamperedEvidenceBlocksComparison(string defect)
    {
        ExperimentRecord baseline = CreateRecord();
        ExperimentRecord variant = CreateRecord();
        if (defect == "format")
        {
            baseline = baseline with
            {
                Manifest = new ExperimentManifest(
                    "rcs-experiment-v1",
                    baseline.Manifest.ExperimentId,
                    baseline.Manifest.RecordedAtUtc,
                    baseline.Manifest.LinkedAdrIds,
                    baseline.Manifest.Execution,
                    baseline.Manifest.Environment,
                    baseline.Manifest.Notes),
            };
        }
        else
        {
            baseline = baseline with
            {
                Snapshot = CreateSnapshotWithPathPlanner(
                    baseline.Snapshot,
                    "AStar"),
            };
        }

        ExperimentComparisonReport report =
            ExperimentComparisonEvaluator.Compare(baseline, variant);

        Assert.Equal(ExperimentComparisonStatus.Incompatible, report.Status);
        Assert.Null(report.CompletionDirection);
        Assert.NotEmpty(report.BlockingDifferences);
    }

    [Fact]
    public void ExportedRecord_RoundTripsAndRemainsComparable()
    {
        ExperimentRecord baseline = CreateRecord(completedTasks: 6);
        ExperimentRecord variant = CreateRecord(completedTasks: 8);
        string json = ExperimentRecordExporter.Serialize(
            baseline.Manifest,
            baseline.Snapshot);

        ExperimentRecord read = ExperimentRecordReader.Read(json);
        ExperimentComparisonReport report =
            ExperimentComparisonEvaluator.Compare(read, variant);

        Assert.Equal(ExperimentComparisonStatus.Comparable, report.Status);
        Assert.Equal(6, report.BaselineCompletedTasks);
        Assert.Equal(8, report.VariantCompletedTasks);
    }

    [Fact]
    public async Task ExportedFile_CanBeReadAndCompared()
    {
        string directory = Path.Combine(
            Path.GetTempPath(),
            "RcsRobotSimulation",
            Guid.NewGuid().ToString("N"));
        string path = Path.Combine(directory, "baseline.json");
        ExperimentRecord baseline = CreateRecord(completedTasks: 6);
        ExperimentRecord variant = CreateRecord(completedTasks: 8);

        try
        {
            await ExperimentRecordExporter.SaveAsync(
                path,
                baseline.Manifest,
                baseline.Snapshot);
            ExperimentRecord read = await ExperimentRecordReader.ReadAsync(path);
            ExperimentComparisonReport report =
                ExperimentComparisonEvaluator.Compare(read, variant);

            Assert.Equal(ExperimentComparisonStatus.Comparable, report.Status);
            Assert.Equal(6, report.BaselineCompletedTasks);
            Assert.Equal(2, report.DeltaCompletedTasks);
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
    [InlineData("format")]
    [InlineData("metricsSchema")]
    [InlineData("manifestExecution")]
    public void Reader_RejectsUnsupportedOrTamperedExport(string defect)
    {
        ExperimentRecord record = CreateRecord();
        string json = ExperimentRecordExporter.Serialize(
            record.Manifest,
            record.Snapshot);
        JsonObject root = JsonNode.Parse(json)?.AsObject()
            ?? throw new InvalidDataException("实验记录 JSON 根对象缺失。");
        if (defect == "format")
        {
            root["manifest"]!["formatVersion"] = "rcs-experiment-v1";
        }
        else if (defect == "metricsSchema")
        {
            root["snapshot"]!["metrics"]!["schemaVersion"] =
                "rcs-metrics-v0";
        }
        else
        {
            root["manifest"]!["execution"]!["pathPlanner"] = "AStar";
        }

        json = root.ToJsonString();
        Assert.Throws<InvalidDataException>(() => ExperimentRecordReader.Read(json));
    }

    [Fact]
    public void BatchSummary_CountsImprovementsRegressionsAndTiesWithoutDecisionClaim()
    {
        ExperimentComparisonReport[] reports =
        {
            ExperimentComparisonEvaluator.Compare(
                CreateRecord(completedTasks: 4, scenarioId: "alpha", seed: 1),
                CreateRecord(completedTasks: 5, scenarioId: "alpha", seed: 1)),
            ExperimentComparisonEvaluator.Compare(
                CreateRecord(completedTasks: 6, scenarioId: "beta", seed: 2),
                CreateRecord(completedTasks: 5, scenarioId: "beta", seed: 2)),
            ExperimentComparisonEvaluator.Compare(
                CreateRecord(completedTasks: 7, scenarioId: "gamma", seed: 3),
                CreateRecord(completedTasks: 7, scenarioId: "gamma", seed: 3)),
        };

        ExperimentComparisonSummary summary =
            ExperimentComparisonBatchEvaluator.Summarize(reports);

        Assert.Equal(ExperimentComparisonScope.MultipleObservations, summary.Scope);
        Assert.Equal(3, summary.ComparisonCount);
        Assert.Equal(1, summary.ImprovedCount);
        Assert.Equal(1, summary.RegressedCount);
        Assert.Equal(1, summary.TiedCount);
        Assert.Equal(new[] { "alpha", "beta", "gamma" }, summary.ScenarioIds);
        Assert.Equal(new[] { 1, 2, 3 }, summary.Seeds);
        Assert.True(summary.HasMixedCompletionOutcomes);
        Assert.False(summary.CanSupportDecision);
    }

    [Fact]
    public void ComparisonJson_RetainsCandidatePoliciesAndEvidenceLimitations()
    {
        ExperimentComparisonReport report = ExperimentComparisonEvaluator.Compare(
            CreateRecord(
                completedTasks: 8,
                priorityPolicy: "FifoTaskPriorityPolicy"),
            CreateRecord(
                completedTasks: 9,
                priorityPolicy: "HighestPriorityThenFifoTaskPriorityPolicy"));

        string json = ExperimentComparisonExporter.Serialize(report);

        Assert.Contains("\"formatVersion\": \"rcs-experiment-comparison-v1\"", json);
        Assert.Contains("\"status\": \"comparable\"", json);
        Assert.Contains("\"completionDirection\": \"improved\"", json);
        Assert.Contains("\"experimentId\": \"EXP-0011\"", json);
        Assert.Contains("\"linkedAdrIds\": [", json);
        Assert.Contains("\"ADR-0007\"", json);
        Assert.Contains("\"generationSeed\": 20261201", json);
        Assert.Contains("\"mapFingerprintAlgorithm\": \"SHA-256\"", json);
        Assert.Contains($"\"mapFingerprint\": \"{new string('a', 64)}\"", json);
        Assert.Contains("\"robotCount\": 4", json);
        Assert.Contains("\"taskCount\": 10", json);
        Assert.Contains("\"baselineTaskPolicies\"", json);
        Assert.Contains("\"variantTaskPolicies\"", json);
        Assert.Contains("\"baselineCompletedTasks\": 8", json);
        Assert.Contains("\"variantCompletedTasks\": 9", json);
        Assert.Contains("\"canSupportDecision\": false", json);
    }

    [Fact]
    public void InspectionFormatter_ShowsTraceableImprovementAndDecisionLimit()
    {
        ExperimentComparisonReport report = ExperimentComparisonEvaluator.Compare(
            CreateRecord(completedTasks: 8),
            CreateRecord(
                completedTasks: 9,
                priorityPolicy: "HighestPriorityThenFifoTaskPriorityPolicy"));
        ExperimentComparisonSummary summary =
            ExperimentComparisonBatchEvaluator.Summarize(new[] { report });

        string text = ExperimentComparisonInspectionFormatter.Format(report, summary);

        Assert.Contains("实验比较：EXP-0011 · 固定上下文可比", text);
        Assert.Contains("ADR-0007", text);
        Assert.Contains("sorting-center", text);
        Assert.Contains("seed 20261201 · 4 车 · 10 个输入任务", text);
        Assert.Contains("完成任务数：8 → 9 · 变化 +1 · 改善", text);
        Assert.Contains("FifoTaskPriorityPolicy", text);
        Assert.Contains("HighestPriorityThenFifoTaskPriorityPolicy", text);
        Assert.Contains("改善 1 · 回退 0 · 持平 0", text);
        Assert.Contains("不可据此自动支持 ADR 选型", text);
    }

    [Fact]
    public void InspectionFormatter_ShowsBlockingDifferenceInsteadOfCompletionClaim()
    {
        ExperimentComparisonReport report = ExperimentComparisonEvaluator.Compare(
            CreateRecord(seed: 1),
            CreateRecord(seed: 2));

        string text = ExperimentComparisonInspectionFormatter.Format(report);

        Assert.Contains("固定上下文不可比", text);
        Assert.Contains("完成任务数：不可比较", text);
        Assert.Contains("阻断差异：1", text);
        Assert.Contains("generationSeed：1 → 2", text);
    }

    private static ExperimentRecord CreateRecord(
        int completedTasks = 4,
        string scenarioId = "sorting-center",
        int seed = 20261201,
        string priorityPolicy = "FifoTaskPriorityPolicy",
        int? taskCount = null,
        string? mapFingerprint = null)
    {
        const double simulatedSeconds = 120.0;
        int actualTaskCount = taskCount ?? Math.Max(10, completedTasks);
        SortingTaskSnapshot[] tasks = Enumerable.Range(1, actualTaskCount)
            .Select(index => new SortingTaskSnapshot(
                TaskId: $"T{index:000}",
                PickupStationId: "P01",
                DropStationId: "D01",
                State: index <= completedTasks
                    ? TaskState.Completed
                    : TaskState.Created,
                AssignedRobotId: null,
                CreatedSeconds: index,
                FinishedSeconds: index <= completedTasks ? index + 10 : null,
                CycleSeconds: index <= completedTasks ? 10 : null,
                DropCompletedSeconds:
                    index <= completedTasks ? index + 9 : null))
            .ToArray();
        var throughput = new ThroughputSnapshot(
            completedTasks,
            FailedTasks: 0,
            CancelledTasks: 0,
            ThroughputPerMinute: completedTasks / (simulatedSeconds / 60.0),
            AverageCycleSeconds: null);
        var runtime = new FleetRuntimeMetrics(
            TickCount: 2400,
            SimulatedSeconds: simulatedSeconds,
            TotalDrivingDistanceMeters: 0.0,
            TotalTurnDegrees: 0.0,
            WaitingRobotTicks: 0,
            ReservationRejectionCount: 0,
            PathPlanningCount: 0,
            TotalPathPlanningMilliseconds: 0.0,
            DeadlockRecoveryCount: 0,
            DeadlockAutoRetryCount: 0);
        AgvSnapshot[] robots = Enumerable.Range(1, 4)
            .Select(index =>
            {
                var cell = new GridPosition(0, index - 1);
                return new AgvSnapshot(
                    $"R{index:00}",
                    new Pose2D(
                        (cell.Column + 0.5) * 0.55,
                        (cell.Row + 0.5) * 0.55,
                        0.0),
                    DispatchState.Idle,
                    cell,
                    SpeedMps: 0.0,
                    GoalCell: null,
                    WaitingForRobotId: null,
                    RemainingPath: Array.Empty<GridPosition>(),
                    ReservedPath: new[] { cell },
                    ExecutionOutcome: null);
            })
            .ToArray();
        var fleet = new FleetSnapshot(
            robots,
            TickCount: 2400,
            SimulatedSeconds: simulatedSeconds,
            DeadlockCycle: Array.Empty<string>());
        var profile = CreateProfile(
            scenarioId,
            seed,
            priorityPolicy,
            mapFingerprint ?? new string('a', 64));
        CompletedTaskMetricFact[] completedTaskFacts = tasks
            .Where(task => task.State == TaskState.Completed)
            .Select(task => new CompletedTaskMetricFact(
                task.TaskId,
                task.FinishedSeconds!.Value))
            .ToArray();
        var metrics = MetricRegistry.CreateSnapshot(
            sequence: 12,
            throughput,
            runtime,
            completedTaskFacts,
            taskPreemptionCount: 0);
        var snapshot = new SortingRuntimeSnapshot(
            Version: 12,
            fleet,
            Tasks: tasks,
            throughput,
            runtime,
            DeadlockRecoveryCount: 0,
            TaskPreemptionCount: 0,
            AutoIssueEnabled: false,
            ExecutionProfile: profile,
            metrics);
        var manifest = new ExperimentManifest(
            ExperimentRecordFormat.CurrentVersion,
            "EXP-0011",
            DateTimeOffset.Parse("2026-12-03T00:00:00Z"),
            new[] { "ADR-0007" },
            profile,
            new ExperimentEnvironment(
                "test",
                ".NET 11",
                "Windows",
                "X64"),
            "comparison-test");
        return new ExperimentRecord(manifest, snapshot);
    }

    private static ExperimentExecutionProfile CreateProfile(
        string scenarioId,
        int? seed,
        string priorityPolicy,
        string mapFingerprint) =>
        new(
            ScenarioId: scenarioId,
            ScenarioName: scenarioId,
            GenerationSeed: seed,
            Map: new ExperimentMapSummary(
                Rows: 30,
                Columns: 30,
                CellSizeMeters: 0.55,
                ObstacleCount: 72,
                WalkableCellCount: 828,
                StationCount: 12,
                ZoneCount: 2),
            MapFingerprintAlgorithm: "SHA-256",
            MapFingerprint: mapFingerprint,
            RobotCount: 4,
            PathPlanner: "Dijkstra",
            TrafficPolicy: "TrafficController",
            FleetTuning: FleetTuningOptions.Default,
            Task: new ExperimentTaskProfile(
                MaxTasksPerRobot: 2,
                NoProgressTimeoutSeconds: 120.0,
                StandbyCellCount: 4,
                RelayAfterDrop: false,
                AutoIssueEnabled: false),
            TaskPolicies: new TaskPolicyProfile(
                assignmentPolicy: "NearestIdleRobotAssignmentPolicy",
                returnPolicy: "DefaultTaskReturnPolicy",
                priorityPolicy: priorityPolicy,
                preemptionPolicy: "NeverPreemptTaskPreemptionPolicy",
                executionFailurePolicy: "PreserveTaskExecutionFailurePolicy"),
            MaxSpeedMps: 1.5,
            AccelerationMps2: 2.0,
            AngularSpeedDegPerSec: 90.0);

    private static SortingRuntimeSnapshot CreateSnapshotWithPathPlanner(
        SortingRuntimeSnapshot snapshot,
        string pathPlanner) =>
        new(
            snapshot.Version,
            snapshot.Fleet,
            snapshot.Tasks,
            snapshot.Throughput,
            snapshot.RuntimeMetrics,
            snapshot.DeadlockRecoveryCount,
            snapshot.TaskPreemptionCount,
            snapshot.AutoIssueEnabled,
            CreateProfileWithPathPlanner(
                snapshot.ExecutionProfile,
                pathPlanner),
            snapshot.Metrics);

    private static ExperimentExecutionProfile CreateProfileWithPathPlanner(
        ExperimentExecutionProfile profile,
        string pathPlanner) =>
        new(
            profile.ScenarioId,
            profile.ScenarioName,
            profile.GenerationSeed,
            profile.Map,
            profile.MapFingerprintAlgorithm,
            profile.MapFingerprint,
            profile.RobotCount,
            pathPlanner,
            profile.TrafficPolicy,
            profile.FleetTuning,
            profile.Task,
            profile.TaskPolicies,
            profile.MaxSpeedMps,
            profile.AccelerationMps2,
            profile.AngularSpeedDegPerSec,
            profile.ExecutionPlanner,
            profile.DeadlockVictimPolicy,
            profile.ExecutionPreparationFrontierPolicy);
}
