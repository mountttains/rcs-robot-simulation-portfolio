using System.Globalization;
using System.Text;
using RobotSim.Core.Algorithms;
using RobotSim.Core.Dispatch;
using RobotSim.Core.Map;
using RobotSim.Core.Metrics;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;
using RobotSim.Core.Tasks;

if (args.Length != 1)
{
    Console.Error.WriteLine(
        "Usage: RobotSim.StatFixtureGenerator <output-directory>");
    return 2;
}

string outputDirectory = Path.GetFullPath(args[0]);
Directory.CreateDirectory(outputDirectory);

WriteFixture(
    outputDirectory,
    "baseline.json",
    completedTasks: 8,
    priorityPolicy: "FifoTaskPriorityPolicy",
    seed: 20261201,
    mapFingerprint: new string('a', 64));
WriteFixture(
    outputDirectory,
    "variant.json",
    completedTasks: 9,
    priorityPolicy: "HighestPriorityThenFifoTaskPriorityPolicy",
    seed: 20261201,
    mapFingerprint: new string('a', 64));
WriteFixture(
    outputDirectory,
    "blocked.json",
    completedTasks: 9,
    priorityPolicy: "HighestPriorityThenFifoTaskPriorityPolicy",
    seed: 20261202,
    mapFingerprint: new string('a', 64));
WriteFixture(
    outputDirectory,
    "map-mismatch.json",
    completedTasks: 9,
    priorityPolicy: "HighestPriorityThenFifoTaskPriorityPolicy",
    seed: 20261201,
    mapFingerprint: new string('b', 64));

return 0;

static void WriteFixture(
    string outputDirectory,
    string fileName,
    int completedTasks,
    string priorityPolicy,
    int seed,
    string mapFingerprint)
{
    const int taskCount = 10;
    const long tickCount = 2400;
    const double simulatedSeconds = 120.0;
    const double cycleSeconds = 10.0;

    SortingTaskSnapshot[] tasks = Enumerable
        .Range(1, taskCount)
        .Select(index =>
        {
            bool completed = index <= completedTasks;
            return new SortingTaskSnapshot(
                TaskId: $"T{index:000}",
                PickupStationId: "P01",
                DropStationId: "D01",
                State: completed
                    ? TaskState.Completed
                    : TaskState.Created,
                AssignedRobotId: null,
                CreatedSeconds: index,
                FinishedSeconds: completed ? index + cycleSeconds : null,
                CycleSeconds: completed ? cycleSeconds : null,
                Priority: 0,
                DropCompletedSeconds: completed
                    ? index + cycleSeconds - 1.0
                    : null);
        })
        .ToArray();

    AgvSnapshot[] robots = Enumerable
        .Range(1, 4)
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

    var throughput = new ThroughputSnapshot(
        completedTasks,
        FailedTasks: 0,
        CancelledTasks: 0,
        ThroughputPerMinute:
            completedTasks / (simulatedSeconds / 60.0),
        AverageCycleSeconds: completedTasks > 0
            ? cycleSeconds
            : null,
        AverageCycleSampleCount: completedTasks);
    var runtimeMetrics = new FleetRuntimeMetrics(
        TickCount: tickCount,
        SimulatedSeconds: simulatedSeconds,
        TotalDrivingDistanceMeters: 0.0,
        TotalTurnDegrees: 0.0,
        WaitingRobotTicks: 0,
        ReservationRejectionCount: 0,
        PathPlanningCount: 0,
        TotalPathPlanningMilliseconds: 0.0,
        DeadlockRecoveryCount: 0,
        DeadlockAutoRetryCount: 0);
    var fleet = new FleetSnapshot(
        robots,
        TickCount: tickCount,
        SimulatedSeconds: simulatedSeconds,
        DeadlockCycle: Array.Empty<string>());
    ExperimentExecutionProfile profile = CreateProfile(
        seed,
        priorityPolicy,
        mapFingerprint);
    CompletedTaskMetricFact[] completedFacts = tasks
        .Where(task => task.State == TaskState.Completed)
        .Select(task => new CompletedTaskMetricFact(
            task.TaskId,
            task.FinishedSeconds!.Value))
        .ToArray();
    MetricsSnapshot metrics = MetricRegistry.CreateSnapshot(
        sequence: 12,
        throughput,
        runtimeMetrics,
        completedFacts,
        taskPreemptionCount: 0);
    var snapshot = new SortingRuntimeSnapshot(
        Version: 12,
        fleet,
        Tasks: tasks,
        throughput,
        runtimeMetrics,
        DeadlockRecoveryCount: 0,
        TaskPreemptionCount: 0,
        AutoIssueEnabled: false,
        ExecutionProfile: profile,
        Metrics: metrics);
    ExperimentManifest manifest =
        ExperimentRecordExporter.CreateManifest(
            snapshot,
            "EXP-0011",
            new[] { "ADR-0007" },
            notes: "STAT comparison window fixture",
            recordedAtUtc: DateTimeOffset.Parse(
                "2026-12-03T00:00:00Z",
                CultureInfo.InvariantCulture));
    string json = ExperimentRecordExporter.Serialize(
        manifest,
        snapshot);
    File.WriteAllText(
        Path.Combine(outputDirectory, fileName),
        json,
        new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
}

static ExperimentExecutionProfile CreateProfile(
    int seed,
    string priorityPolicy,
    string mapFingerprint) =>
    new(
        ScenarioId: "sorting-center",
        ScenarioName: "分拣中心",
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
        AlgorithmProfileId: CreateAlgorithmProfileId(priorityPolicy),
        FleetTuning: FleetTuningOptions.Default,
        Task: new ExperimentTaskProfile(
            MaxTasksPerRobot: 2,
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
            priorityPolicy: priorityPolicy,
            preemptionPolicy: "NeverPreemptTaskPreemptionPolicy",
            executionFailurePolicy:
                "PreserveTaskExecutionFailurePolicy"),
        MaxSpeedMps: 1.5,
        AccelerationMps2: 2.0,
        AngularSpeedDegPerSec: 90.0);

static string CreateAlgorithmProfileId(string priorityPolicy) =>
    new AlgorithmProfile(
        "Dijkstra",
        new TrafficAlgorithmProfile("TrafficController"),
        new ExecutionAlgorithmProfile(
            "DefaultPathExecutionPlanner",
            "FirstAwaitingExecutionFrontierPolicy"),
        new DeadlockAlgorithmProfile(
            "ConfiguredDeadlockVictimPolicy"),
        new TaskAlgorithmProfile(
            "NearestIdleRobotAssignmentPolicy",
            "DefaultTaskReturnPolicy",
            priorityPolicy,
            "NeverPreemptTaskPreemptionPolicy",
            "PreserveTaskExecutionFailurePolicy"))
    .ProfileId;
