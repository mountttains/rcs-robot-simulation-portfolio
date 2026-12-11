using System.Text.Json.Nodes;
using RobotSim.Core.Algorithms;
using RobotSim.Core.Dispatch;
using RobotSim.Core.Map;
using RobotSim.Core.Metrics;
using RobotSim.Core.Persistence;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;
using RobotSim.Core.Tasks;
using RobotSim.Core.Traffic;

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
    public void Compare_TaskPolicyCombinationChangeBlocksSinglePolicyAttribution()
    {
        ExperimentRecord baseline = CreateRecord(
            completedTasks: 8,
            priorityPolicy: "FifoTaskPriorityPolicy",
            preemptionPolicy: "NeverPreemptTaskPreemptionPolicy");
        ExperimentRecord variant = CreateRecord(
            completedTasks: 9,
            priorityPolicy: "HighestPriorityThenFifoTaskPriorityPolicy",
            preemptionPolicy:
                "BeforePickupHigherPriorityTaskPreemptionPolicy(minimumPriorityGap=1)");

        ExperimentComparisonReport report =
            ExperimentComparisonEvaluator.Compare(baseline, variant);

        ExperimentComparisonDifference changed = Assert.Single(
            report.ConfigurationDifferences);
        Assert.Equal("taskPolicies", changed.Field);
        Assert.Contains(
            report.Limitations,
            limitation =>
                limitation.Contains("TASK 策略组合同时改变 2 个维度", StringComparison.Ordinal)
                && limitation.Contains("优先级", StringComparison.Ordinal)
                && limitation.Contains("抢占", StringComparison.Ordinal)
                && limitation.Contains("不能把完成数差异归因于其中单一策略", StringComparison.Ordinal));
        Assert.False(report.CanSupportDecision);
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
    public void Compare_DifferentPickupCapacityReportsTaskProfileDifference()
    {
        ExperimentRecord baseline = CreateRecord(pickupCapacity: 1);
        ExperimentRecord variant = CreateRecord(pickupCapacity: 2);

        ExperimentComparisonReport report =
            ExperimentComparisonEvaluator.Compare(baseline, variant);

        Assert.Equal(ExperimentComparisonStatus.Comparable, report.Status);
        Assert.Contains(
            report.ConfigurationDifferences,
            difference => difference.Field == "pickupServiceCapacity");
    }

    [Fact]
    public void Compare_DifferentPickupQueueLayoutReportsQueueDifference()
    {
        ExperimentRecord baseline = CreateRecord(pickupQueueCellCount: 0);
        ExperimentRecord variant = CreateRecord(pickupQueueCellCount: 1);

        ExperimentComparisonReport report =
            ExperimentComparisonEvaluator.Compare(baseline, variant);

        Assert.Equal(ExperimentComparisonStatus.Comparable, report.Status);
        Assert.Contains(
            report.ConfigurationDifferences,
            difference => difference.Field == "pickupQueueCellCount");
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
        Assert.Contains("规划耗时 0 ms", text);
        Assert.Contains("不可据此自动支持 ADR 选型", text);
    }

    [Fact]
    public void ComparisonDocument_RejectsNegativePlanningMilliseconds()
    {
        ExperimentComparisonReport report = ExperimentComparisonEvaluator.Compare(
            CreateRecord(totalPathPlanningMilliseconds: 5),
            CreateRecord(totalPathPlanningMilliseconds: 7));
        ExperimentComparisonSummary summary =
            ExperimentComparisonBatchEvaluator.Summarize(new[] { report });
        string json = ExperimentComparisonExporter.Serialize(
            new[] { report },
            summary);
        JsonObject root = JsonNode.Parse(json)?.AsObject()
            ?? throw new InvalidDataException("比较结果 JSON 根对象缺失。");
        root["reports"]![0]!["variantMetrics"]![
            "totalPathPlanningMilliseconds"] = -1;

        Assert.Throws<InvalidDataException>(() =>
            ExperimentComparisonDocumentReader.Read(root.ToJsonString()));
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

    [Fact]
    public void OverviewFormatter_GroupsCandidatesAndShowsComparableDeltas()
    {
        const string comparisonGroup = "task-priority";
        ExperimentRecord baselineRecord = CreateRecord(
            completedTasks: 8,
            comparison: new ExperimentComparisonMetadata(
                comparisonGroup,
                "fifo",
                ExperimentRunRole.Baseline),
            waitingRobotTicks: 1200,
            distanceMeters: 100,
            pathPlanningCount: 20,
            totalPathPlanningMilliseconds: 10);
        ExperimentComparisonReport priority = ExperimentComparisonEvaluator.Compare(
            baselineRecord,
            CreateRecord(
                completedTasks: 10,
                priorityPolicy: "HighestPriorityThenFifoTaskPriorityPolicy",
                comparison: new ExperimentComparisonMetadata(
                    comparisonGroup,
                    "priority",
                    ExperimentRunRole.Variant),
                waitingRobotTicks: 900,
                distanceMeters: 110,
                pathPlanningCount: 24,
                totalPathPlanningMilliseconds: 30));
        ExperimentComparisonReport aging = ExperimentComparisonEvaluator.Compare(
            baselineRecord,
            CreateRecord(
                completedTasks: 7,
                priorityPolicy: "AgingPriorityTaskPriorityPolicy(priorityPointsPerSecond=2.5)",
                comparison: new ExperimentComparisonMetadata(
                    comparisonGroup,
                    "aging",
                    ExperimentRunRole.Variant),
                waitingRobotTicks: 1500,
                distanceMeters: 105,
                pathPlanningCount: 22,
                totalPathPlanningMilliseconds: 20));

        string text = ExperimentComparisonOverviewFormatter.Format(
            new[] { priority, aging });

        Assert.Contains("算法/策略候选对比总览", text);
        Assert.Contains("fifo → priority", text);
        Assert.Contains("fifo → aging", text);
        Assert.Contains("1/0/0", text);
        Assert.Contains("+2.000", text);
        Assert.Contains("-300.000", text);
        Assert.Contains("+10.000", text);
        Assert.Contains("+4.000", text);
        Assert.Contains("Δ规划耗时(ms)", text);
        Assert.Contains("+20.000", text);
        Assert.Contains("不自动判定算法优越", text);
    }

    [Fact]
    public void OverviewFormatter_WithholdsAggregateForIncomparableCandidateGroup()
    {
        const string comparisonGroup = "seed-blocked";
        ExperimentComparisonReport report = ExperimentComparisonEvaluator.Compare(
            CreateRecord(
                seed: 1,
                comparison: new ExperimentComparisonMetadata(
                    comparisonGroup,
                    "base",
                    ExperimentRunRole.Baseline)),
            CreateRecord(
                seed: 2,
                comparison: new ExperimentComparisonMetadata(
                    comparisonGroup,
                    "candidate",
                    ExperimentRunRole.Variant)));

        string text = ExperimentComparisonOverviewFormatter.Format(
            new[] { report });

        Assert.Contains("base → candidate", text);
        Assert.Contains("不可比 1/1", text);
        Assert.Contains("| — | — | — | — |", text);
    }

    [Fact]
    public void MapVariantComparison_AllowsStationLayoutVersionWithinSameMapFamily()
    {
        const string comparisonGroup = "map-layout";
        ExperimentComparisonReport report = ExperimentComparisonEvaluator.Compare(
            CreateRecord(
                scenarioName: "分拣中心",
                mapFamilyId: "sorting-center",
                mapFamilyName: "分拣中心",
                mapVariantLabel: "基准",
                mapVariantNumber: 0,
                comparison: new ExperimentComparisonMetadata(
                    comparisonGroup,
                    "base",
                    ExperimentRunRole.Baseline)),
            CreateRecord(
                scenarioId: "sorting-center-v1",
                scenarioName: "分拣中心 · v1",
                mapFamilyId: "sorting-center",
                mapFamilyName: "分拣中心",
                mapVariantLabel: "v1",
                mapVariantNumber: 1,
                stationCount: 13,
                comparison: new ExperimentComparisonMetadata(
                    comparisonGroup,
                    "v1",
                    ExperimentRunRole.Variant)));

        Assert.Equal(ExperimentComparisonStatus.Comparable, report.Status);
        Assert.True(report.IsMapVariantComparison);
        Assert.Contains(
            report.ConfigurationDifferences,
            difference => difference.Field == "mapVariant");
        Assert.Contains(
            report.ConfigurationDifferences,
            difference => difference.Field == "stationCount");

        string text = ExperimentComparisonOverviewFormatter.Format(
            new[] { report });
        Assert.Contains("地图族：分拣中心", text);
        Assert.Contains("基线版本 | 候选版本", text);
        Assert.Contains("基准 | v1", text);
    }

    private static ExperimentRecord CreateRecord(
        int completedTasks = 4,
        string scenarioId = "sorting-center",
        string? scenarioName = null,
        int seed = 20261201,
        string priorityPolicy = "FifoTaskPriorityPolicy",
        string preemptionPolicy = "NeverPreemptTaskPreemptionPolicy",
        int? taskCount = null,
        string? mapFingerprint = null,
        int pickupCapacity = 1,
        int pickupQueueCellCount = 0,
        int stationCount = 12,
        string? mapFamilyId = null,
        string? mapFamilyName = null,
        string? mapVariantLabel = null,
        int? mapVariantNumber = null,
        ExperimentComparisonMetadata? comparison = null,
        long waitingRobotTicks = 0,
        double distanceMeters = 0.0,
        int pathPlanningCount = 0,
        double totalPathPlanningMilliseconds = 0.0)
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
            TotalDrivingDistanceMeters: distanceMeters,
            TotalTurnDegrees: 0.0,
            WaitingRobotTicks: waitingRobotTicks,
            ReservationRejectionCount: 0,
            PathPlanningCount: pathPlanningCount,
            TotalPathPlanningMilliseconds: totalPathPlanningMilliseconds,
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
            scenarioName,
            seed,
            priorityPolicy,
            mapFingerprint ?? new string('a', 64),
            pickupCapacity,
            pickupQueueCellCount,
            preemptionPolicy,
            stationCount,
            mapFamilyId,
            mapFamilyName,
            mapVariantLabel,
            mapVariantNumber);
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
            "comparison-test",
            comparison);
        return new ExperimentRecord(manifest, snapshot);
    }

    private static ExperimentExecutionProfile CreateProfile(
        string scenarioId,
        string? scenarioName,
        int? seed,
        string priorityPolicy,
        string mapFingerprint,
        int pickupCapacity,
        int pickupQueueCellCount,
        string preemptionPolicy,
        int stationCount,
        string? mapFamilyId,
        string? mapFamilyName,
        string? mapVariantLabel,
        int? mapVariantNumber) =>
        new(
            ScenarioId: scenarioId,
            ScenarioName: scenarioName ?? scenarioId,
            GenerationSeed: seed,
            Map: new ExperimentMapSummary(
                Rows: 30,
                Columns: 30,
                CellSizeMeters: 0.55,
                ObstacleCount: 72,
                WalkableCellCount: 828,
                StationCount: stationCount,
                ZoneCount: 2),
            MapFingerprintAlgorithm: "SHA-256",
            MapFingerprint: mapFingerprint,
            RobotCount: 4,
            PathPlanner: "Dijkstra",
            TrafficPolicy: "TrafficController",
            AlgorithmProfileId: CreateAlgorithmProfileId(
                "Dijkstra",
                "TrafficController",
                "DefaultPathExecutionPlanner",
                "FirstAwaitingExecutionFrontierPolicy",
                "ConfiguredDeadlockVictimPolicy",
                priorityPolicy),
            FleetTuning: FleetTuningOptions.Default,
            Task: new ExperimentTaskProfile(
                MaxTasksPerRobot: 2,
                NoProgressTimeoutSeconds: 120.0,
                StandbyCellCount: 4,
                RelayAfterDrop: false,
                AutoIssueEnabled: false,
                MinimumPickupServiceCapacity: pickupCapacity,
                MaximumPickupServiceCapacity: pickupCapacity,
                MinimumPickupQueueCellCount: pickupQueueCellCount,
                MaximumPickupQueueCellCount: pickupQueueCellCount),
            TaskPolicies: new TaskPolicyProfile(
                assignmentPolicy: "NearestIdleRobotAssignmentPolicy",
                returnPolicy: "DefaultTaskReturnPolicy",
                priorityPolicy: priorityPolicy,
                preemptionPolicy: preemptionPolicy,
                executionFailurePolicy: "PreserveTaskExecutionFailurePolicy"),
            MaxSpeedMps: 1.5,
            AccelerationMps2: 2.0,
            AngularSpeedDegPerSec: 90.0,
            MapFamilyId: mapFamilyId,
            MapFamilyName: mapFamilyName,
            MapVariantLabel: mapVariantLabel,
            MapVariantNumber: mapVariantNumber);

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
            CreateAlgorithmProfileId(
                pathPlanner,
                profile.TrafficPolicy,
                profile.ExecutionPlanner ??
                    nameof(DefaultPathExecutionPlanner),
                profile.ExecutionPreparationFrontierPolicy ??
                    nameof(FirstAwaitingExecutionFrontierPolicy),
                profile.DeadlockVictimPolicy ??
                    nameof(ConfiguredDeadlockVictimPolicy),
                profile.TaskPolicies.PriorityPolicy),
            profile.FleetTuning,
            profile.Task,
            profile.TaskPolicies,
            profile.MaxSpeedMps,
            profile.AccelerationMps2,
            profile.AngularSpeedDegPerSec,
            profile.ExecutionPlanner,
            profile.DeadlockVictimPolicy,
            profile.ExecutionPreparationFrontierPolicy);

    private static string CreateAlgorithmProfileId(
        string pathPlanner,
        string trafficPolicy,
        string executionPlanner,
        string frontierPolicy,
        string deadlockPolicy,
        string priorityPolicy) =>
        new AlgorithmProfile(
            pathPlanner,
            new TrafficAlgorithmProfile(trafficPolicy),
            new ExecutionAlgorithmProfile(
                executionPlanner,
                frontierPolicy),
            new DeadlockAlgorithmProfile(deadlockPolicy),
            new TaskAlgorithmProfile(
                nameof(NearestIdleRobotAssignmentPolicy),
                nameof(DefaultTaskReturnPolicy),
                priorityPolicy,
                nameof(NeverPreemptTaskPreemptionPolicy),
                nameof(PreserveTaskExecutionFailurePolicy)))
        .ProfileId;
}
