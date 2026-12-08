using System.Text.Json;
using System.Text.Json.Nodes;
using RobotSim.Core.Algorithms;
using RobotSim.Core.Dispatch;
using RobotSim.Core.Map;
using RobotSim.Core.Persistence;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;
using RobotSim.Core.Tasks;

namespace RobotSim.Core.Tests;

public class SimulationFaultEvidenceExporterTests
{
    [Fact]
    public void Serialize_ProducesVersionedDeterministicEvidence()
    {
        SimulationFaultEvidence evidence = CreateEvidence();

        string first = SimulationFaultEvidenceExporter.Serialize(evidence);
        string second = SimulationFaultEvidenceExporter.Serialize(evidence);

        Assert.Equal(first, second);
        using JsonDocument json = JsonDocument.Parse(first);
        JsonElement root = json.RootElement;
        Assert.Equal(
            "rcs-fault-evidence-v1",
            root.GetProperty("schemaVersion").GetString());
        Assert.Equal(
            "InvariantViolation",
            root.GetProperty("source").GetString());
        Assert.Equal("INV-S8", root.GetProperty("code").GetString());
        Assert.Equal(
            2,
            root.GetProperty("invariantViolations").GetArrayLength());
        Assert.Equal(
            "INV-S8",
            root.GetProperty("invariantViolations")[0]
                .GetProperty("code")
                .GetString());
        Assert.Equal(
            InvariantSupervisor.ReservedCellOwnershipCode,
            root.GetProperty("invariantViolations")[1]
                .GetProperty("code")
                .GetString());
        Assert.Equal(7, root.GetProperty("tickCount").GetInt64());
        Assert.Equal(
            2,
            root.GetProperty("faultTransitionSequence").GetInt64());
        Assert.Equal(
            3,
            root.GetProperty("resetTransitionSequence").GetInt64());
        Assert.True(root.GetProperty("isManuallyReset").GetBoolean());
        Assert.Equal(
            "sorting-center",
            root.GetProperty("replayContext")
                .GetProperty("scenarioId")
                .GetString());
        Assert.Equal(
            AlgorithmProfile.Default.ProfileId,
            root.GetProperty("replayContext")
                .GetProperty("algorithmProfileId")
                .GetString());
        Assert.Equal(
            new string('a', 64),
            root.GetProperty("replayContext")
                .GetProperty("mapFingerprint")
                .GetString());
        Assert.Equal(
            "FifoTaskPriorityPolicy",
            root.GetProperty("replayContext")
                .GetProperty("taskPolicies")
                .GetProperty("priorityPolicy")
                .GetString());
        Assert.Equal(
            "WES-1",
            root.GetProperty("replayContext")
                .GetProperty("externalTasks")[0]
                .GetProperty("externalTaskId")
                .GetString());
        Assert.Equal(
            "R01",
            root.GetProperty("replayContext")
                .GetProperty("robots")[0]
                .GetProperty("robotId")
                .GetString());
        Assert.Equal(
            "T0001",
            root.GetProperty("replayContext")
                .GetProperty("activeTasks")[0]
                .GetProperty("taskId")
                .GetString());
        Assert.Equal(
            new[] { "R01", "R02" },
            root.GetProperty("robotIds")
                .EnumerateArray()
                .Select(value => value.GetString())
                .ToArray());
        JsonElement snapshot = root.GetProperty("snapshot");
        Assert.Equal(7, snapshot.GetProperty("tickCount").GetInt64());
        Assert.Equal(
            "R01",
            snapshot.GetProperty("robots")[0]
                .GetProperty("robotId")
                .GetString());
        Assert.Equal(
            "Failed",
            snapshot.GetProperty("robots")[0]
                .GetProperty("executionOutcomeKind")
                .GetString());
    }

    [Fact]
    public async Task SaveAsync_WritesAtomicallyAndRemovesTemporaryFile()
    {
        string directory = Path.Combine(
            Path.GetTempPath(),
            "rcs-fault-evidence-tests",
            Guid.NewGuid().ToString("N"));
        string path = Path.Combine(directory, "fault.json");
        try
        {
            var store = new JsonSimulationFaultEvidenceStore();

            await store.SaveAsync(path, CreateEvidence());

            Assert.True(File.Exists(path));
            Assert.False(File.Exists(path + ".tmp"));
            Assert.Contains(
                SimulationFaultEvidenceFormat.CurrentVersion,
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

    [Fact]
    public async Task ReadAsync_AcceptsVersionedExportedEvidence()
    {
        string directory = Path.Combine(
            Path.GetTempPath(),
            "rcs-fault-evidence-tests",
            Guid.NewGuid().ToString("N"));
        string path = Path.Combine(directory, "fault.json");
        try
        {
            var store = new JsonSimulationFaultEvidenceStore();
            await store.SaveAsync(path, CreateEvidence());

            SimulationFaultEvidenceReadResult result =
                await SimulationFaultEvidenceReader.ReadAsync(path);

            Assert.True(
                result.Success,
                string.Join(" | ", result.Errors));
            Assert.Empty(result.Errors);
            SimulationFaultEvidenceDocument document =
                Assert.IsType<SimulationFaultEvidenceDocument>(
                    result.Document);
            Assert.Equal(
                SimulationFaultEvidenceFormat.CurrentVersion,
                document.SchemaVersion);
            Assert.Equal("INV-S8", document.Code);
            Assert.Equal(7, document.Snapshot!.TickCount);
            Assert.Equal(2, document.FaultTransitionSequence);
            Assert.Equal(3, document.ResetTransitionSequence);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public void Validate_RejectsUnsupportedVersionAndBrokenResetLink()
    {
        SimulationFaultEvidenceDocument original =
            SimulationFaultEvidenceExporter.CreateDocument(CreateEvidence());
        SimulationFaultEvidenceDocument invalid = original with
        {
            SchemaVersion = "rcs-fault-evidence-v999",
            ResetTransitionSequence = original.FaultTransitionSequence,
            IsManuallyReset = false,
            ReplayContext = original.ReplayContext! with
            {
                WalkableCellCount = 1,
            },
        };

        SimulationFaultEvidenceReadResult result =
            SimulationFaultEvidenceReader.Validate(invalid);

        Assert.False(result.Success);
        Assert.Contains(
            result.Errors,
            error => error.Contains("不支持的 schemaVersion"));
        Assert.Contains(
            result.Errors,
            error => error.Contains("必须晚于故障迁移"));
        Assert.Contains(
            result.Errors,
            error => error.Contains("isManuallyReset"));
        Assert.Contains(
            result.Errors,
            error => error.Contains("walkableCellCount"));
    }

    [Fact]
    public void Validate_RejectsMissingTaskPolicyIdentity()
    {
        SimulationFaultEvidenceDocument original =
            SimulationFaultEvidenceExporter.CreateDocument(CreateEvidence());
        SimulationFaultEvidenceDocument invalid = original with
        {
            ReplayContext = original.ReplayContext! with
            {
                TaskPolicies = null!,
            },
        };

        SimulationFaultEvidenceReadResult result =
            SimulationFaultEvidenceReader.Validate(invalid);

        Assert.False(result.Success);
        Assert.Contains(
            result.Errors,
            error => error.Contains("replayContext.taskPolicies"));
    }

    [Fact]
    public async Task ReadAsync_AcceptsLegacyEvidenceWithoutViolationArray()
    {
        string json = SimulationFaultEvidenceExporter.Serialize(CreateEvidence());
        JsonObject root = JsonNode.Parse(json)!.AsObject();
        Assert.True(root.Remove("invariantViolations"));
        string path = Path.Combine(
            Path.GetTempPath(),
            $"rcs-legacy-fault-{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(path, root.ToJsonString());
        try
        {
            SimulationFaultEvidenceReadResult result =
                await SimulationFaultEvidenceReader.ReadAsync(path);
            Assert.True(result.Success);
            Assert.Empty(result.Document!.InvariantViolations);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Validate_RejectsOversizedTaskEventTrace()
    {
        SimulationFaultEvidenceDocument original =
            SimulationFaultEvidenceExporter.CreateDocument(CreateEvidence());
        SimulationFaultTaskEventDocument template =
            original.ReplayContext!.TaskEvents[0];
        SimulationFaultTaskEventDocument[] oversized = Enumerable
            .Range(1, TaskEventTrace.DefaultCapacity + 1)
            .Select(sequence => template with
            {
                Sequence = sequence,
                TickCount = sequence,
                SimulatedSeconds = sequence * 0.05,
            })
            .ToArray();
        SimulationFaultEvidenceDocument invalid = original with
        {
            ReplayContext = original.ReplayContext with
            {
                TaskEvents = oversized,
            },
        };

        SimulationFaultEvidenceReadResult result =
            SimulationFaultEvidenceReader.Validate(invalid);

        Assert.False(result.Success);
        Assert.Contains(
            result.Errors,
            error => error.Contains("超过容量 512"));
    }

    [Fact]
    public void Validate_RejectsNonMonotonicTaskEventTimeline()
    {
        SimulationFaultEvidenceDocument original =
            SimulationFaultEvidenceExporter.CreateDocument(CreateEvidence());
        SimulationFaultTaskEventDocument[] events =
            original.ReplayContext!.TaskEvents.ToArray();
        events[1] = events[1] with
        {
            Sequence = events[0].Sequence,
            TickCount = -1,
            SimulatedSeconds = -0.1,
        };
        SimulationFaultEvidenceDocument invalid = original with
        {
            ReplayContext = original.ReplayContext with
            {
                TaskEvents = events,
            },
        };

        SimulationFaultEvidenceReadResult result =
            SimulationFaultEvidenceReader.Validate(invalid);

        Assert.False(result.Success);
        Assert.Contains(
            result.Errors,
            error => error.Contains("sequence 必须严格递增"));
        Assert.Contains(
            result.Errors,
            error => error.Contains("tick/仿真时间不得倒退"));
        Assert.Contains(
            result.Errors,
            error => error.Contains("含非法 tick 或仿真时间"));
    }

    [Fact]
    public void Validate_RejectsInvalidTaskEventEnumsReferencesAndFailureCode()
    {
        SimulationFaultEvidenceDocument original =
            SimulationFaultEvidenceExporter.CreateDocument(CreateEvidence());
        SimulationFaultTaskEventDocument template =
            original.ReplayContext!.TaskEvents[0];
        SimulationFaultTaskEventDocument[] events =
        {
            template,
            template with
            {
                Sequence = 2,
                TickCount = 1,
                SimulatedSeconds = 0.05,
                Kind = nameof(TaskEventKind.ExecutionFailure),
                RobotId = "R99",
                ToState = "99",
                Code = null,
            },
            template with
            {
                Sequence = 3,
                TickCount = 2,
                SimulatedSeconds = 0.10,
                Kind = "99",
                RobotId = "R99",
                FromState = "NotAState",
                ToState = "99",
            },
        };
        SimulationFaultEvidenceDocument invalid = original with
        {
            ReplayContext = original.ReplayContext with
            {
                TaskEvents = events,
            },
        };

        SimulationFaultEvidenceReadResult result =
            SimulationFaultEvidenceReader.Validate(invalid);

        Assert.False(result.Success);
        Assert.Contains(
            result.Errors,
            error => error.Contains("事件类型无效"));
        Assert.Contains(
            result.Errors,
            error => error.Contains("replayContext.taskEvents[].code"));
        Assert.Contains(
            result.Errors,
            error => error.Contains("机器人 R99 不在重放机器人清单中"));
        Assert.Contains(
            result.Errors,
            error => error.Contains("fromState 无效"));
        Assert.Contains(
            result.Errors,
            error => error.Contains("toState 无效"));
    }

    [Fact]
    public void ReplayCompatibility_AcceptsSameConfiguration()
    {
        SimulationFaultEvidenceDocument document =
            SimulationFaultEvidenceExporter.CreateDocument(CreateEvidence());

        SimulationFaultReplayCompatibilityResult result =
            SimulationFaultReplayCompatibility.Compare(
                document.ReplayContext!,
                CreateReplayContext(document.ReplayContext!));

        Assert.True(result.IsCompatible);
        Assert.Empty(result.Differences);
    }

    [Fact]
    public void ReplayPlanner_ProducesReadOnlyOrderedPlanWhenCompatible()
    {
        SimulationFaultEvidenceDocument document =
            SimulationFaultEvidenceExporter.CreateDocument(CreateEvidence());

        SimulationFaultReplayPlanResult plan = SimulationFaultReplayPlanner.Create(
            document,
            CreateReplayContext(document.ReplayContext!));

        Assert.Equal(SimulationFaultReplayPrecheckStatus.Ready, plan.Status);
        Assert.True(plan.IsReady);
        Assert.Empty(plan.Errors);
        Assert.Equal(
            new[]
            {
                "RECREATE_SCENARIO",
                "RESTORE_ROBOTS",
                "RESTORE_ACTIVE_TASKS",
                "RESTORE_TASK_EVENTS",
                "SET_SIMULATION_CLOCK",
                "REPLAY_EXECUTION_TO_FAULT",
            },
            plan.Steps.Select(step => step.Code));
        Assert.Equal(Enumerable.Range(1, 6), plan.Steps.Select(step => step.Order));
    }

    [Fact]
    public void ReplayPlanner_BlocksInvalidEvidence()
    {
        SimulationFaultEvidenceDocument original =
            SimulationFaultEvidenceExporter.CreateDocument(CreateEvidence());
        SimulationFaultEvidenceDocument invalid = original with
        {
            ReplayContext = original.ReplayContext! with
            {
                TaskPolicies = null!,
            },
        };

        SimulationFaultReplayPlanResult plan = SimulationFaultReplayPlanner.Create(
            invalid,
            CreateReplayContext(original.ReplayContext!));

        Assert.Equal(
            SimulationFaultReplayPrecheckStatus.InvalidEvidence,
            plan.Status);
        Assert.False(plan.IsReady);
        Assert.Empty(plan.Steps);
        Assert.Contains(
            plan.Errors,
            error => error.Contains("replayContext.taskPolicies"));
    }

    [Fact]
    public void ReplayPlanner_BlocksMissingReplayContext()
    {
        SimulationFaultEvidenceDocument original =
            SimulationFaultEvidenceExporter.CreateDocument(CreateEvidence());
        SimulationFaultEvidenceDocument withoutContext = original with
        {
            ReplayContext = null,
        };

        SimulationFaultReplayPlanResult plan = SimulationFaultReplayPlanner.Create(
            withoutContext,
            CreateReplayContext(original.ReplayContext!));

        Assert.Equal(
            SimulationFaultReplayPrecheckStatus.MissingReplayContext,
            plan.Status);
        Assert.False(plan.IsReady);
        Assert.Empty(plan.Steps);
    }

    [Fact]
    public void ReplayPlanner_BlocksConfigurationMismatch()
    {
        SimulationFaultEvidenceDocument document =
            SimulationFaultEvidenceExporter.CreateDocument(CreateEvidence());
        SimulationFaultReplayContext current =
            CreateReplayContext(document.ReplayContext!) with
            {
                PathPlanner = "Dijkstra",
            };

        SimulationFaultReplayPlanResult plan = SimulationFaultReplayPlanner.Create(
            document,
            current);

        Assert.Equal(
            SimulationFaultReplayPrecheckStatus.ConfigurationMismatch,
            plan.Status);
        Assert.False(plan.IsReady);
        Assert.Empty(plan.Steps);
        Assert.Contains(
            plan.Differences,
            difference =>
                difference.Code == "PATH_PLANNER" &&
                difference.Severity ==
                SimulationFaultReplayDifferenceSeverity.Critical);
    }

    [Fact]
    public void InspectionFormatter_IncludesAllViolationsAndReplayPlan()
    {
        SimulationFaultEvidenceDocument document =
            SimulationFaultEvidenceExporter.CreateDocument(CreateEvidence());
        var replayPlan = new SimulationFaultReplayPlanResult(
            SimulationFaultReplayPrecheckStatus.Ready,
            IsReady: true,
            Array.Empty<string>(),
            Array.Empty<SimulationFaultReplayDifference>(),
            new[]
            {
                new SimulationFaultReplayPlanStep(
                    1,
                    "RECREATE_SCENARIO",
                    "重建场景。"),
                new SimulationFaultReplayPlanStep(
                    6,
                    "REPLAY_EXECUTION_TO_FAULT",
                    "推进到故障。"),
            });

        string text = SimulationFaultEvidenceInspectionFormatter.Format(
            document,
            replayPlan);

        Assert.Contains("不变量明细：2", text);
        Assert.Contains(InvariantSupervisor.SameCellConflictCode, text);
        Assert.Contains(InvariantSupervisor.ReservedCellOwnershipCode, text);
        Assert.Contains("重放预检：可生成计划", text);
        Assert.Contains("1. RECREATE_SCENARIO", text);
        Assert.Contains("6. REPLAY_EXECUTION_TO_FAULT", text);
    }

    [Fact]
    public void ReplayCompatibility_RejectsCriticalMapAndAlgorithmChanges()
    {
        SimulationFaultEvidenceDocument document =
            SimulationFaultEvidenceExporter.CreateDocument(CreateEvidence());
        SimulationFaultReplayContext baseline =
            CreateReplayContext(document.ReplayContext!);
        SimulationFaultReplayContext current =
            baseline with
            {
                MapFingerprint = new string('c', 64),
                RobotCount = 8,
                PathPlanner = "Dijkstra",
                AlgorithmProfileId = "algorithm-profile-v1-incompatible",
                TaskPolicies = new TaskPolicyProfile(
                    baseline.TaskPolicies.AssignmentPolicy,
                    baseline.TaskPolicies.ReturnPolicy,
                    "HighestPriorityThenFifoTaskPriorityPolicy",
                    baseline.TaskPolicies.PreemptionPolicy,
                    baseline.TaskPolicies.ExecutionFailurePolicy),
                NoProgressTimeoutSeconds = 60.0,
                Robots = new[]
                {
                    baseline.Robots[0] with { MaxSpeedMps = 2.0 },
                    baseline.Robots[1],
                },
            };

        SimulationFaultReplayCompatibilityResult result =
            SimulationFaultReplayCompatibility.Compare(
                document.ReplayContext!,
                current);

        Assert.False(result.IsCompatible);
        Assert.True(result.HasWarnings);
        Assert.Contains(
            result.Differences,
            difference => difference.Code == "MAP_FINGERPRINT");
        Assert.Contains(
            result.Differences,
            difference => difference.Code == "ROBOT_COUNT");
        Assert.Contains(
            result.Differences,
            difference => difference.Code == "PATH_PLANNER");
        Assert.Contains(
            result.Differences,
            difference => difference.Code == "ALGORITHM_PROFILE");
        Assert.Contains(
            result.Differences,
            difference => difference.Code == "TASK_PRIORITY_POLICY");
        Assert.Contains(
            result.Differences,
            difference => difference.Code == "ROBOT_MOTION:R01");
        Assert.Contains(
            result.Differences,
            difference => difference.Code == "NO_PROGRESS_TIMEOUT" &&
                          difference.Severity ==
                          SimulationFaultReplayDifferenceSeverity.Warning);
    }

    private static SimulationFaultReplayContext CreateReplayContext(
        SimulationFaultReplayContextDocument document) =>
        new(
            document.ScenarioId,
            document.ScenarioName,
            document.GenerationSeed,
            document.MapFingerprintAlgorithm,
            document.MapFingerprint,
            document.MapRows,
            document.MapColumns,
            document.CellSizeMeters,
            document.ObstacleCount,
            document.WalkableCellCount,
            document.RobotCount,
            document.StepSeconds,
            document.PathPlanner,
            document.TrafficPolicy,
            document.AlgorithmProfileId,
            new TaskPolicyProfile(
                document.TaskPolicies.AssignmentPolicy,
                document.TaskPolicies.ReturnPolicy,
                document.TaskPolicies.PriorityPolicy,
                document.TaskPolicies.PreemptionPolicy,
                document.TaskPolicies.ExecutionFailurePolicy),
            document.NoProgressTimeoutSeconds,
            document.RelayAfterDrop,
            document.ActiveTaskIds,
            Array.Empty<SimulationFaultExternalTaskReference>(),
            document.Robots.Select(robot =>
                new SimulationFaultRobotConfiguration(
                    robot.RobotId,
                    robot.MaxSpeedMps,
                    robot.AccelerationMps2,
                    robot.AngularSpeedDegPerSec))
                .ToArray(),
            document.ActiveTasks.Select(task =>
                new SimulationFaultTaskState(
                    task.TaskId,
                    task.PickupStationId,
                    task.DropStationId,
                    task.State,
                    task.AssignedRobotId,
                    task.Priority,
                    task.CreatedSeconds,
                    task.StartedSeconds,
                    task.FinishedSeconds,
                    task.FailureCode,
                    task.FailureDetail,
                    task.ExecutionFailureCode,
                    task.ExecutionFailureDetail))
                .ToArray(),
            document.TaskEvents.Select(taskEvent =>
                new TaskEvent(
                    taskEvent.Sequence,
                    taskEvent.TickCount,
                    taskEvent.SimulatedSeconds,
                    Enum.Parse<TaskEventKind>(taskEvent.Kind),
                    taskEvent.TaskId,
                    taskEvent.RobotId,
                    taskEvent.FromState is null
                        ? null
                        : Enum.Parse<TaskState>(taskEvent.FromState),
                    taskEvent.ToState is null
                        ? null
                        : Enum.Parse<TaskState>(taskEvent.ToState),
                    taskEvent.Code,
                    taskEvent.Detail))
                .ToArray(),
            FleetTuning: document.FleetTuning);

    private static SimulationFaultEvidence CreateEvidence()
    {
        var cell = new GridPosition(5, 5);
        var outcome = new PathExecutionOutcome(
            PathExecutionOutcomeKind.Failed,
            cell,
            "设备断开",
            sequence: 4,
            code: "DEVICE_DISCONNECTED");
        var robot = new AgvSnapshot(
            "R01",
            new Pose2D(2.75, 2.75, 0.5),
            DispatchState.ExecutionFailed,
            cell,
            SpeedMps: 0.0,
            GoalCell: new GridPosition(5, 8),
            WaitingForRobotId: "R02",
            RemainingPath: new[]
            {
                new GridPosition(5, 5),
                new GridPosition(5, 6),
            },
            RecoveryAttempts: 1,
            ReservedPath: new[] { cell },
            ExecutionOutcome: outcome,
            ExecutionRetryCount: 2);
        var snapshot = new FleetSnapshot(
            new[]
            {
                robot,
                robot with
                {
                    RobotId = "R02",
                    WaitingForRobotId = null,
                    WaitingSinceTick = -1,
                    BlockedCell = null,
                    BlockedSinceTick = -1,
                },
            },
            TickCount: 7,
            SimulatedSeconds: 0.35,
            DeadlockCycle: new[] { "R01", "R02" });
        return new SimulationFaultEvidence(
            SimulationFaultSource.InvariantViolation,
            "INV-S8",
            "格 (5, 5) 同时存在机器人 R01, R02。",
            TickCount: 7,
            SimulatedSeconds: 0.35,
            RobotIds: new[] { "R01", "R02" },
            Snapshot: snapshot,
            FaultTransitionSequence: 2,
            ResetTransitionSequence: 3,
            ReplayContext: new SimulationFaultReplayContext(
                ScenarioId: "sorting-center",
                ScenarioName: "分拣中心",
                GenerationSeed: 20261203,
                MapFingerprintAlgorithm: "SHA-256",
                MapFingerprint: new string('a', 64),
                MapRows: 30,
                MapColumns: 30,
                CellSizeMeters: 0.55,
                ObstacleCount: 400,
                WalkableCellCount: 500,
                RobotCount: 2,
                StepSeconds: 0.05,
                PathPlanner: "AStar",
                TrafficPolicy: "TrafficController",
                AlgorithmProfileId: AlgorithmProfile.Default.ProfileId,
                TaskPolicies: new TaskPolicyProfile(
                    "NearestIdleRobotAssignmentPolicy",
                    "DefaultTaskReturnPolicy",
                    "FifoTaskPriorityPolicy",
                    "NeverPreemptTaskPreemptionPolicy",
                    "PreserveTaskExecutionFailurePolicy"),
                NoProgressTimeoutSeconds: 120.0,
                RelayAfterDrop: false,
                ActiveTaskIds: new[] { "T0001", "T0002" },
                ExternalTasks: new[]
                {
                    new SimulationFaultExternalTaskReference(
                        "T0001",
                        "WES-1"),
                    new SimulationFaultExternalTaskReference(
                        "T0002",
                        "WES-2"),
                },
                Robots: new[]
                {
                    new SimulationFaultRobotConfiguration(
                        "R01",
                        1.5,
                        2.0,
                        90.0),
                    new SimulationFaultRobotConfiguration(
                        "R02",
                        1.5,
                        2.0,
                        90.0),
                },
                ActiveTasks: new[]
                {
                    new SimulationFaultTaskState(
                        "T0001",
                        "P1",
                        "D1",
                        nameof(TaskState.ToPickup),
                        "R01",
                        10,
                        0.0,
                        0.0,
                        null,
                        null,
                        null,
                        null,
                        null),
                    new SimulationFaultTaskState(
                        "T0002",
                        "P1",
                        "D1",
                        nameof(TaskState.Created),
                        null,
                        0,
                        0.0,
                        null,
                        null,
                        null,
                        null,
                        null,
                        null),
                },
                TaskEvents: new[]
                {
                    new TaskEvent(
                        1,
                        0,
                        0.0,
                        TaskEventKind.Created,
                        "T0001",
                        null,
                        null,
                        TaskState.Created,
                        null,
                        null),
                    new TaskEvent(
                        2,
                        0,
                        0.0,
                        TaskEventKind.Assigned,
                        "T0001",
                        "R01",
                        TaskState.Created,
                        TaskState.Created,
                        null,
                        null),
                },
                FleetTuning: new FleetTuningOptions(
                    EventDrivenReplanning: true,
                    EventReplanCooldownTicks: 60,
                    MaxEventReplansPerGoal: 2,
                    EventReplanTrigger:
                        EventReplanTrigger.TargetGoalCellCleared,
                    EventReplanReplacementPolicy:
                        EventReplanReplacementPolicy.SkipUnchanged,
                    EventReplanQualityPolicy:
                        EventReplanQualityPolicy.RequireLowerObjectiveCost)),
            InvariantViolations: new[]
            {
                new InvariantViolation(
                    InvariantSupervisor.SameCellConflictCode,
                    "格 (5, 5) 同时存在机器人 R01, R02。",
                    TickCount: 7,
                    SimulatedSeconds: 0.35,
                    RobotIds: new[] { "R01", "R02" }),
                new InvariantViolation(
                    InvariantSupervisor.ReservedCellOwnershipCode,
                    "格 (5, 5) 被多个机器人同时预约：R01, R02。",
                    TickCount: 7,
                    SimulatedSeconds: 0.35,
                    RobotIds: new[] { "R01", "R02" }),
            });
    }
}
