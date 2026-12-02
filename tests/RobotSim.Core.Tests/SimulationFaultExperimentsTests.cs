using System.Diagnostics;
using System.Reflection;
using RobotSim.Core.Map;
using RobotSim.Core.Pathfinding;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;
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
        using var host = new SimulationHost(fleet, StepSeconds, maxStepsPerAdvance: 5);
        host.Start();
        Assert.True(
            SpinWait.SpinUntil(() => host.Snapshot is not null, TimeSpan.FromSeconds(2)));

        host.Post(CollapseTrackedPosesForTest);

        Assert.True(
            SpinWait.SpinUntil(
                () => host.RunState == SimulationRunState.Faulted,
                TimeSpan.FromSeconds(2)),
            "测试注入的同格冲突未使宿主进入 Faulted。");
        Assert.Null(host.Fault);
        InvariantViolation violation = Assert.IsType<InvariantViolation>(
            host.InvariantViolation);
        Assert.Equal(InvariantSupervisor.SameCellConflictCode, violation.Code);
        Assert.Equal(new[] { "R01", "R02" }, violation.RobotIds);
        Assert.NotNull(host.Snapshot);
        Assert.Equal(host.Snapshot!.Robots[0].Cell, host.Snapshot.Robots[1].Cell);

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
                () => host.RunState == SimulationRunState.Faulted,
                TimeSpan.FromSeconds(2)),
            "实际所在格未自持时，宿主未进入 Faulted。");
        InvariantViolation violation = Assert.IsType<InvariantViolation>(
            host.InvariantViolation);
        Assert.Equal(InvariantSupervisor.CurrentCellReservationCode, violation.Code);
        Assert.Equal(new[] { "R01" }, violation.RobotIds);
        Assert.Contains("(5, 6)", violation.Message);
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
        Assert.True(host.RunControl.TryResetFromFault());
        Assert.Equal(SimulationRunState.Stopped, host.RunState);
        Assert.True(host.RunControl.RequiresNewScene);
        Assert.False(host.RunControl.TryStartNewRun());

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
        const int iterations = 5000;

        foreach (int robotCount in new[] { 2, 5, 20 })
        {
            FleetSnapshot snapshot = CreateUniqueSnapshot(robotCount);
            for (int i = 0; i < 100; i++)
            {
                supervisor.Check(snapshot);
            }

            long allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
            var stopwatch = Stopwatch.StartNew();
            int violationCount = 0;
            for (int i = 0; i < iterations; i++)
            {
                violationCount += supervisor.Check(snapshot).Count;
            }

            stopwatch.Stop();
            long allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;

            Assert.Equal(0, violationCount);
            Console.WriteLine(
                $"[SIM-PERF] robots={robotCount} avgUs={stopwatch.Elapsed.TotalMilliseconds * 1000.0 / iterations:0.000} " +
                $"allocatedBytes={allocated} iterations={iterations}");
        }
    }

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
