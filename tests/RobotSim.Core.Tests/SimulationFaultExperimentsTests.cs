using System.Diagnostics;
using System.Reflection;
using RobotSim.Core.Algorithms;
using RobotSim.Core.Dispatch;
using RobotSim.Core.Map;
using RobotSim.Core.Pathfinding;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;
using RobotSim.Core.Tasks;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Tests;

public class SimulationFaultExperimentsTests
{
    private const double StepSeconds = 0.05;

    [Fact]
    public void ControlledSameCellConflict_FaultsHostAndPreservesEvidence()
    {
        FleetSimulation fleet = CreateFleet(
            ("R01", new GridPosition(5, 5)),
            ("R02", new GridPosition(5, 6)));
        using var host = new SimulationHost(
            fleet,
            StepSeconds,
            maxStepsPerAdvance: 5,
            faultReplayContextProvider: CreateReplayContext);
        host.Start();
        Assert.True(
            SpinWait.SpinUntil(() => host.Snapshot is not null, TimeSpan.FromSeconds(2)));

        host.Post(CollapseTrackedPosesForTest);

        Assert.True(
            SpinWait.SpinUntil(
                () => host.InvariantViolation is not null ||
                      host.Fault is not null,
                TimeSpan.FromSeconds(2)),
            "测试注入的同格冲突未使宿主进入 Faulted。");
        Assert.Equal(SimulationRunState.Faulted, host.RunState);
        Assert.Null(host.Fault);
        InvariantViolation violation = Assert.IsType<InvariantViolation>(
            host.InvariantViolation);
        Assert.Equal(InvariantSupervisor.SameCellConflictCode, violation.Code);
        Assert.Equal(new[] { "R01", "R02" }, violation.RobotIds);
        Assert.NotNull(host.Snapshot);
        Assert.Equal(host.Snapshot!.Robots[0].Cell, host.Snapshot.Robots[1].Cell);
        SimulationFaultEvidence evidence = Assert.IsType<SimulationFaultEvidence>(
            host.FaultEvidence);
        Assert.Equal(SimulationFaultSource.InvariantViolation, evidence.Source);
        Assert.Equal(InvariantSupervisor.SameCellConflictCode, evidence.Code);
        Assert.Equal(new[] { "R01", "R02" }, evidence.RobotIds);
        Assert.NotNull(evidence.InvariantViolations);
        Assert.Equal(2, evidence.InvariantViolations.Count);
        Assert.Equal(
            InvariantSupervisor.SameCellConflictCode,
            evidence.InvariantViolations[0].Code);
        Assert.Contains(
            evidence.InvariantViolations,
            violation =>
                violation.Code == InvariantSupervisor.CurrentCellReservationCode);
        SimulationFaultReplayContext replay = Assert.IsType<
            SimulationFaultReplayContext>(evidence.ReplayContext);
        Assert.Equal("fault-fixture", replay.ScenarioId);
        Assert.Equal(new string('b', 64), replay.MapFingerprint);
        Assert.Same(host.Snapshot, evidence.Snapshot);
        SimulationRunTransition faultTransition =
            host.RunControl.GetTransitions().Single(transition =>
                transition.Sequence == evidence.FaultTransitionSequence);
        Assert.Equal(SimulationRunState.Faulted, faultTransition.To);

        long stoppedAt = host.TotalSteps;
        Thread.Sleep(120);
        Assert.Equal(stoppedAt, host.TotalSteps);
    }

    [Fact]
    public void CurrentCellOutsideReservation_FaultsHostWithExplicitCode()
    {
        FleetSimulation fleet = CreateFleet(
            ("R01", new GridPosition(5, 5)));
        using var host = new SimulationHost(fleet, StepSeconds, maxStepsPerAdvance: 5);
        host.Start();
        Assert.True(
            SpinWait.SpinUntil(() => host.Snapshot is not null, TimeSpan.FromSeconds(2)));

        host.Post(fleet => MoveTrackedPoseForTest(
            fleet,
            "R01",
            new GridPosition(5, 6)));

        Assert.True(
            SpinWait.SpinUntil(
                () => host.InvariantViolation is not null ||
                      host.Fault is not null,
                TimeSpan.FromSeconds(2)),
            "实际所在格未自持时，宿主未进入 Faulted。");
        Assert.Equal(SimulationRunState.Faulted, host.RunState);
        InvariantViolation violation = Assert.IsType<InvariantViolation>(
            host.InvariantViolation);
        Assert.Equal(InvariantSupervisor.CurrentCellReservationCode, violation.Code);
        Assert.Equal(new[] { "R01" }, violation.RobotIds);
        Assert.Contains("(5, 6)", violation.Message);
    }

    [Fact]
    public void TaskBindingToMissingRobot_FaultsHostWithExplicitCode()
    {
        FleetSimulation fleet = CreateFleet(
            ("R01", new GridPosition(5, 5)));
        using var host = new SimulationHost(
            fleet,
            StepSeconds,
            maxStepsPerAdvance: 5,
            taskBindingProvider: () =>
                new[]
                {
                    new SimulationTaskBindingSnapshot(
                        "T0001",
                        "ToPickup",
                        IsTerminal: false,
                        AssignedRobotId: "R99"),
                });
        host.Start();

        Assert.True(
            SpinWait.SpinUntil(
                () => host.RunState == SimulationRunState.Faulted,
                TimeSpan.FromSeconds(2)),
            "活动任务引用缺失机器人时，宿主未进入 Faulted。");
        InvariantViolation violation = Assert.IsType<InvariantViolation>(
            host.InvariantViolation);
        Assert.Equal(InvariantSupervisor.TaskRobotExistsCode, violation.Code);
        Assert.Equal(new[] { "R99" }, violation.RobotIds);
        SimulationFaultEvidence evidence = Assert.IsType<SimulationFaultEvidence>(
            host.FaultEvidence);
        Assert.Equal(InvariantSupervisor.TaskRobotExistsCode, evidence.Code);
    }

    [Fact]
    public void TaskEventStateMismatch_FaultsHostWithExplicitCode()
    {
        FleetSimulation fleet = CreateFleet(
            ("R01", new GridPosition(5, 5)));
        using var host = new SimulationHost(
            fleet,
            StepSeconds,
            maxStepsPerAdvance: 5,
            taskBindingProvider: () =>
                new[]
                {
                    new SimulationTaskBindingSnapshot(
                        "T0001",
                        "ToPickup",
                        IsTerminal: false,
                        AssignedRobotId: "R01"),
                },
            taskEventProvider: () =>
                new[]
                {
                    new SimulationTaskEventSnapshot(
                        Sequence: 1,
                        TickCount: 0,
                        SimulatedSeconds: 0.0,
                        TaskId: "T0001",
                        ToState: "ToDrop",
                        IsTerminalState: false),
                });
        host.Start();

        Assert.True(
            SpinWait.SpinUntil(
                () => host.RunState == SimulationRunState.Faulted,
                TimeSpan.FromSeconds(2)),
            "任务事件状态与当前任务状态不一致时，宿主未进入 Faulted。");
        InvariantViolation violation = Assert.IsType<InvariantViolation>(
            host.InvariantViolation);
        Assert.Equal(InvariantSupervisor.TaskEventStateCode, violation.Code);
    }

    [Fact]
    public void SameCellEvidence_RequiresExplicitResetAndNewScene()
    {
        FleetSimulation fleet = CreateFleet(
            ("R01", new GridPosition(5, 5)),
            ("R02", new GridPosition(5, 6)));
        using var host = new SimulationHost(fleet, StepSeconds, maxStepsPerAdvance: 5);
        host.Start();
        Assert.True(
            SpinWait.SpinUntil(() => host.Snapshot is not null, TimeSpan.FromSeconds(2)));
        host.Post(CollapseTrackedPosesForTest);
        Assert.True(
            SpinWait.SpinUntil(
                () => host.RunState == SimulationRunState.Faulted,
                TimeSpan.FromSeconds(2)));

        Assert.False(host.RunControl.TryStartNewRun());
        Assert.False(host.RunControl.TryResume());
        Assert.False(host.RunControl.TryStep());
        Assert.True(host.ResetFromFault());
        Assert.Equal(SimulationRunState.Stopped, host.RunState);
        Assert.True(host.RunControl.RequiresNewScene);
        Assert.False(host.RunControl.TryStartNewRun());
        SimulationFaultEvidence evidence = Assert.IsType<SimulationFaultEvidence>(
            host.FaultEvidence);
        Assert.True(evidence.IsManuallyReset);
        SimulationRunTransition resetTransition =
            host.RunControl.GetTransitions().Single(transition =>
                transition.Sequence == evidence.ResetTransitionSequence);
        Assert.Equal(SimulationRunState.Faulted, resetTransition.From);
        Assert.Equal(SimulationRunState.Stopped, resetTransition.To);

        host.RunControl.ResetForNewScene();
        Assert.False(host.RunControl.RequiresNewScene);
        Assert.True(host.RunControl.TryStartNewRun());
    }

    [Fact]
    public void IllegalRuntimeCommands_RejectWithoutFaultAndTicksContinue()
    {
        FleetSimulation fleet = CreateFleet(("R01", new GridPosition(5, 5)));
        using var host = new SimulationHost(fleet, StepSeconds, maxStepsPerAdvance: 5);
        host.Start();
        Assert.True(
            SpinWait.SpinUntil(
                () => host.Snapshot is not null && host.TotalSteps > 0,
                TimeSpan.FromSeconds(2)));

        long before = host.TotalSteps;
        Assert.False(host.RunControl.TryResume());
        Assert.False(host.RunControl.TryStep());
        Assert.Equal(SimulationRunState.Running, host.RunState);
        Assert.Null(host.Fault);
        Assert.Null(host.InvariantViolation);

        Assert.True(
            SpinWait.SpinUntil(
                () => host.TotalSteps > before,
                TimeSpan.FromSeconds(2)),
            "非法运行命令被拒绝后，宿主未继续推进。");
    }

    [Fact]
    public void ObserverThreadBlockedForHalfSecond_DoesNotStopHostTicks()
    {
        FleetSimulation fleet = CreateFleet(("R01", new GridPosition(5, 5)));
        using var host = new SimulationHost(fleet, StepSeconds, maxStepsPerAdvance: 5);
        host.Start();
        Assert.True(
            SpinWait.SpinUntil(
                () => host.Snapshot is not null && host.TotalSteps > 0,
                TimeSpan.FromSeconds(2)));

        long before = host.TotalSteps;
        Thread.Sleep(500);
        long advanced = host.TotalSteps - before;

        Assert.True(advanced >= 3, $"观察线程阻塞 500 ms 期间仅推进 {advanced} tick。");
        Assert.Equal(SimulationRunState.Running, host.RunState);
        Assert.Null(host.Fault);
        Assert.Null(host.InvariantViolation);
    }

    [Fact]
    public void LocalRobotFailure_DoesNotEscalateHostToFaulted()
    {
        GridMap map = PathfindingTestMaps.CreateWallWithGap();
        var fleet = new FleetSimulation(map, new IntersectionMap(map), StepSeconds);
        AddRobot(fleet, map, "R01", new GridPosition(24, 9));
        AddRobot(fleet, map, "R02", new GridPosition(24, 6));
        fleet.SetGoal("R01", new GridPosition(24, 9));
        fleet.SetGoal("R02", new GridPosition(24, 20));

        for (int i = 0; i < FleetSimulation.BlockedStallTicks + 20; i++)
        {
            fleet.Step();
        }

        AgvSnapshot failed = fleet.GetSnapshot().Robots.First(robot => robot.RobotId == "R02");
        Assert.Equal(DispatchState.DeadlockRecoveryFailed, failed.State);

        using var host = new SimulationHost(fleet, StepSeconds, maxStepsPerAdvance: 5);
        host.Start();
        Assert.True(
            SpinWait.SpinUntil(() => host.Snapshot is not null, TimeSpan.FromSeconds(2)));
        long before = host.TotalSteps;
        Assert.True(
            SpinWait.SpinUntil(
                () => host.TotalSteps > before,
                TimeSpan.FromSeconds(2)));

        Assert.Equal(SimulationRunState.Running, host.RunState);
        Assert.Null(host.Fault);
        Assert.Null(host.InvariantViolation);
        Assert.Equal(
            DispatchState.DeadlockRecoveryFailed,
            host.Snapshot!.Robots.First(robot => robot.RobotId == "R02").State);
    }

    [Fact]
    public void InvariantSupervisor_MeasureCostAt2_5_20Robots()
    {
        var supervisor = new InvariantSupervisor();
        const int iterationsPerRound = 2000;
        const int measuredRounds = 7;

        foreach (int robotCount in new[] { 2, 5, 20 })
        {
            FleetSnapshot snapshot = CreateUniqueSnapshot(robotCount);
            for (int i = 0; i < 200; i++)
            {
                supervisor.Check(snapshot);
            }

            var roundMicroseconds = new double[measuredRounds];
            var allocatedBytes = new long[measuredRounds];
            int violationCount = 0;
            for (int round = 0; round < measuredRounds; round++)
            {
                long allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
                var stopwatch = Stopwatch.StartNew();
                for (int i = 0; i < iterationsPerRound; i++)
                {
                    violationCount += supervisor.Check(snapshot).Count;
                }

                stopwatch.Stop();
                roundMicroseconds[round] =
                    stopwatch.Elapsed.TotalMilliseconds * 1000.0 / iterationsPerRound;
                allocatedBytes[round] =
                    GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
            }

            double[] ordered = roundMicroseconds.OrderBy(value => value).ToArray();
            double average = roundMicroseconds.Average();
            double p50 = Percentile(ordered, 0.50);
            double p95 = Percentile(ordered, 0.95);

            Assert.Equal(0, violationCount);
            Console.WriteLine(
                $"[SIM-PERF] robots={robotCount} avgUs={average:0.000} " +
                $"p50Us={p50:0.000} p95Us={p95:0.000} " +
                $"allocatedBytesTotal={allocatedBytes.Sum()} " +
                $"rounds={measuredRounds} iterationsPerRound={iterationsPerRound}");
        }
    }

    private static double Percentile(double[] ordered, double percentile)
    {
        int index = (int)Math.Ceiling(percentile * ordered.Length) - 1;
        return ordered[Math.Clamp(index, 0, ordered.Length - 1)];
    }

    private static SimulationFaultReplayContext CreateReplayContext() =>
        new(
            ScenarioId: "fault-fixture",
            ScenarioName: "故障测试场地",
            GenerationSeed: 20261203,
            MapFingerprintAlgorithm: "SHA-256",
            MapFingerprint: new string('b', 64),
            MapRows: 30,
            MapColumns: 30,
            CellSizeMeters: 0.55,
            ObstacleCount: 495,
            WalkableCellCount: 405,
            RobotCount: 2,
            StepSeconds: StepSeconds,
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
            ActiveTaskIds: new[] { "T0001" },
            ExternalTasks: Array.Empty<SimulationFaultExternalTaskReference>(),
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
            TaskEvents: Array.Empty<TaskEvent>());

    private static FleetSimulation CreateFleet(
        params (string Id, GridPosition Start)[] robots)
    {
        var map = new GridMap(30, 30, 0.55);
        var fleet = new FleetSimulation(map, new IntersectionMap(map), StepSeconds);
        foreach ((string id, GridPosition start) in robots)
        {
            AddRobot(fleet, map, id, start);
        }

        return fleet;
    }

    private static void AddRobot(
        FleetSimulation fleet,
        GridMap map,
        string id,
        GridPosition start)
    {
        WorldPosition center = map.GetCellCenter(start);
        fleet.AddRobot(new AgvRobot(
            id,
            new Pose2D(center.XMeters, center.YMeters, 0.0),
            1.5,
            2.0,
            90.0));
    }

    private static void CollapseTrackedPosesForTest(FleetSimulation fleet)
    {
        // This is deliberately test-only: production code has no API to bypass traffic reservations.
        FieldInfo tracksField = typeof(FleetSimulation).GetField(
            "_tracks",
            BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("找不到 FleetSimulation._tracks。");
        var tracks = (Dictionary<string, RobotTrack>)tracksField.GetValue(fleet)!;

        PropertyInfo trackedPose = typeof(RobotTrack).GetProperty(
            nameof(RobotTrack.TrackedPose))
            ?? throw new InvalidOperationException("找不到 RobotTrack.TrackedPose。");
        trackedPose.SetValue(tracks["R02"], tracks["R01"].TrackedPose);
    }

    private static void MoveTrackedPoseForTest(
        FleetSimulation fleet,
        string robotId,
        GridPosition cell)
    {
        FieldInfo tracksField = typeof(FleetSimulation).GetField(
            "_tracks",
            BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("找不到 FleetSimulation._tracks。");
        var tracks = (Dictionary<string, RobotTrack>)tracksField.GetValue(fleet)!;
        FieldInfo mapField = typeof(FleetSimulation).GetField(
            "_map",
            BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("找不到 FleetSimulation._map。");
        var map = (GridMap)mapField.GetValue(fleet)!;
        WorldPosition center = map.GetCellCenter(cell);
        PropertyInfo trackedPose = typeof(RobotTrack).GetProperty(
            nameof(RobotTrack.TrackedPose))
            ?? throw new InvalidOperationException("找不到 RobotTrack.TrackedPose。");
        trackedPose.SetValue(tracks[robotId], new Pose2D(
            center.XMeters,
            center.YMeters,
            0.0));
    }

    private static FleetSnapshot CreateUniqueSnapshot(int robotCount)
    {
        var robots = new AgvSnapshot[robotCount];
        for (int i = 0; i < robotCount; i++)
        {
            var cell = new GridPosition(i / 10, i % 10);
            robots[i] = new AgvSnapshot(
                $"R{i + 1:00}",
                new Pose2D((cell.Column + 0.5) * 0.55, (cell.Row + 0.5) * 0.55, 0.0),
                DispatchState.Idle,
                cell,
                SpeedMps: 0.0,
                GoalCell: null,
                WaitingForRobotId: null,
                RemainingPath: Array.Empty<GridPosition>(),
                ReservedPath: new[] { cell });
        }

        return new FleetSnapshot(
            Array.AsReadOnly(robots),
            TickCount: 10,
            SimulatedSeconds: 0.5,
            DeadlockCycle: Array.Empty<string>());
    }
}
