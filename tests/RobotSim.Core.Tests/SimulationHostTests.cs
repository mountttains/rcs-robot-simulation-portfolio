using RobotSim.Core.Map;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Tests;

public class SimulationHostTests
{
    private const double StepSeconds = 0.05;

    [Fact]
    public void Start_PublishesCompleteInitialSnapshot()
    {
        FleetSimulation fleet = CreateFleet();
        using var host = new SimulationHost(fleet, StepSeconds, maxStepsPerAdvance: 5);

        host.Start();

        Assert.True(
            SpinWait.SpinUntil(() => host.Snapshot is not null, TimeSpan.FromSeconds(2)),
            "宿主启动后未在时限内发布快照。");
        Assert.True(host.IsRunning);
        Assert.Equal(SimulationRunState.Running, host.RunState);
        Assert.Single(host.Snapshot!.Robots);
    }

    [Fact]
    public void StartWithoutRunning_MakesNoTicksUntilExplicitStart()
    {
        FleetSimulation fleet = CreateFleet();
        using var host = new SimulationHost(fleet, StepSeconds, maxStepsPerAdvance: 5);

        host.Start(runImmediately: false);
        Assert.True(
            SpinWait.SpinUntil(() => host.Snapshot is not null, TimeSpan.FromSeconds(2)));
        Thread.Sleep(80);

        Assert.Equal(SimulationRunState.Stopped, host.RunState);
        Assert.Equal(0, host.TotalSteps);
        Assert.True(host.RunControl.TryStartNewRun());
        Assert.True(
            SpinWait.SpinUntil(() => host.TotalSteps > 0, TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public void Post_ExecutesOnHostThreadAndPublishesResult()
    {
        FleetSimulation fleet = CreateFleet();
        using var host = new SimulationHost(fleet, StepSeconds, maxStepsPerAdvance: 5);
        host.Start();
        Assert.True(SpinWait.SpinUntil(() => host.Snapshot is not null, TimeSpan.FromSeconds(2)));

        int callerThread = Environment.CurrentManagedThreadId;
        int commandThread = 0;
        var goal = new GridPosition(10, 10);

        host.Post(engine =>
        {
            Volatile.Write(ref commandThread, Environment.CurrentManagedThreadId);
            engine.SetGoal("R01", goal);
        });

        Assert.True(
            SpinWait.SpinUntil(
                () => commandThread != 0 && host.Snapshot?.Robots[0].GoalCell == goal,
                TimeSpan.FromSeconds(2)));
        Assert.NotEqual(callerThread, commandThread);
    }

    [Fact]
    public void Pause_StopsAdvanceButStillConsumesCommands()
    {
        FleetSimulation fleet = CreateFleet();
        using var host = new SimulationHost(fleet, StepSeconds, maxStepsPerAdvance: 5);
        host.Start();
        Assert.True(SpinWait.SpinUntil(() => host.Snapshot is not null, TimeSpan.FromSeconds(2)));

        host.Pause();
        Assert.True(
            SpinWait.SpinUntil(() => host.IsPaused, TimeSpan.FromSeconds(1)),
            "宿主未进入暂停状态。");

        Thread.Sleep(50);
        long pausedAt = host.TotalSteps;
        var goal = new GridPosition(8, 12);
        host.Post(engine => engine.SetGoal("R01", goal));

        Assert.True(
            SpinWait.SpinUntil(
                () => host.Snapshot?.Robots[0].GoalCell == goal,
                TimeSpan.FromSeconds(2)),
            "暂停期间投递的命令未被消费。");
        Assert.Equal(pausedAt, host.TotalSteps);

        Assert.True(host.Resume());
        Assert.True(
            SpinWait.SpinUntil(() => host.TotalSteps > pausedAt, TimeSpan.FromSeconds(2)),
            "继续后仿真未恢复推进。");
    }

    [Fact]
    public void SingleStep_AdvancesExactlyOneTickAndReturnsToPaused()
    {
        FleetSimulation fleet = CreateFleet();
        using var host = new SimulationHost(fleet, StepSeconds, maxStepsPerAdvance: 5);
        host.Start();
        Assert.True(
            SpinWait.SpinUntil(() => host.Snapshot is not null, TimeSpan.FromSeconds(2)));
        Assert.True(host.Pause());
        Assert.True(
            SpinWait.SpinUntil(
                () => host.RunState == SimulationRunState.Paused,
                TimeSpan.FromSeconds(1)));

        Thread.Sleep(50);
        long before = host.TotalSteps;

        Assert.True(host.RequestSingleStep());
        Assert.True(
            SpinWait.SpinUntil(
                () => host.TotalSteps == before + 1 &&
                      host.RunState == SimulationRunState.Paused,
                TimeSpan.FromSeconds(2)));
        Thread.Sleep(80);
        Assert.Equal(before + 1, host.TotalSteps);
    }

    [Fact]
    public void Stop_CompletesAtTickBoundaryAndRequiresNewScene()
    {
        FleetSimulation fleet = CreateFleet();
        using var host = new SimulationHost(fleet, StepSeconds, maxStepsPerAdvance: 5);
        host.Start();
        Assert.True(
            SpinWait.SpinUntil(() => host.Snapshot is not null, TimeSpan.FromSeconds(2)));

        Assert.True(host.RequestStop());
        Assert.True(
            SpinWait.SpinUntil(
                () => host.RunState == SimulationRunState.Stopped,
                TimeSpan.FromSeconds(2)));
        long stoppedAt = host.TotalSteps;
        Thread.Sleep(80);

        Assert.Equal(stoppedAt, host.TotalSteps);
        Assert.True(host.RunControl.RequiresNewScene);
        Assert.False(host.RequestSingleStep());
    }

    [Fact]
    public void Fault_IsExposedAndStopsLoop()
    {
        FleetSimulation fleet = CreateFleet();
        using var host = new SimulationHost(fleet, StepSeconds, maxStepsPerAdvance: 5);
        host.Start();
        Assert.True(
            SpinWait.SpinUntil(
                () => host.Snapshot is not null,
                TimeSpan.FromSeconds(2)),
            "宿主启动后未发布故障前基线快照。");

        host.Post(_ => throw new InvalidOperationException("注入故障"));

        Assert.True(
            SpinWait.SpinUntil(() => host.Fault is not null, TimeSpan.FromSeconds(2)),
            "后台命令异常未被发布为 Fault。");
        Assert.Equal("注入故障", host.Fault!.Message);
        Assert.Equal(SimulationRunState.Faulted, host.RunState);
        SimulationFaultEvidence evidence = Assert.IsType<SimulationFaultEvidence>(
            host.FaultEvidence);
        Assert.Equal(SimulationFaultSource.HostException, evidence.Source);
        Assert.Equal("HOST_EXCEPTION", evidence.Code);
        Assert.Contains(nameof(InvalidOperationException), evidence.Message);
        Assert.Equal(new[] { "R01" }, evidence.RobotIds);
        Assert.NotNull(evidence.Snapshot);
        Assert.True(
            SpinWait.SpinUntil(() => !host.IsRunning, TimeSpan.FromSeconds(1)),
            "故障后后台线程未退出。");
    }

    [Fact]
    public void Dispose_BeforeStart_IsSafe()
    {
        FleetSimulation fleet = CreateFleet();
        var host = new SimulationHost(fleet, StepSeconds, maxStepsPerAdvance: 5);

        Exception? exception = Record.Exception(host.Dispose);

        Assert.Null(exception);
    }

    [Fact]
    public async Task Submit_ReturnsMonotonicCommandIdsAndResults()
    {
        FleetSimulation fleet = CreateFleet();
        using var host = new SimulationHost(
            fleet,
            StepSeconds,
            maxStepsPerAdvance: 5,
            commandCapacity: 4);
        host.Start();

        SimulationCommandTicket<int> first =
            host.Submit(engine => engine.GetSnapshot().Robots.Count);
        SimulationCommandTicket<int> second =
            host.Submit(engine => engine.GetSnapshot().Robots.Count);

        int firstResult = await first.Task.WaitAsync(TimeSpan.FromSeconds(2));
        int secondResult = await second.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.True(second.CommandId > first.CommandId);
        Assert.Equal(1, firstResult);
        Assert.Equal(1, secondResult);
    }

    [Fact]
    public async Task Submit_WhenBoundedQueueIsFull_ReturnsRejectedTicket()
    {
        FleetSimulation fleet = CreateFleet();
        using var host = new SimulationHost(
            fleet,
            StepSeconds,
            maxStepsPerAdvance: 5,
            commandCapacity: 1);

        SimulationCommandTicket<int> accepted =
            host.Submit(_ => 1);
        SimulationCommandTicket<int> rejected =
            host.Submit(_ => 2);

        Assert.Equal(1, host.PendingCommandCount);
        host.Start();
        Assert.Equal(1, await accepted.Task.WaitAsync(TimeSpan.FromSeconds(2)));
        await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await rejected.Task);
    }

    [Fact]
    public async Task Dispose_BeforeStart_FaultsQueuedSubmit()
    {
        FleetSimulation fleet = CreateFleet();
        var host = new SimulationHost(fleet, StepSeconds, maxStepsPerAdvance: 5);
        SimulationCommandTicket<int> ticket = host.Submit(_ => 1);

        host.Dispose();

        await Assert.ThrowsAsync<ObjectDisposedException>(() => ticket.Task);
    }

    private static FleetSimulation CreateFleet()
    {
        var map = new GridMap(30, 30, 0.55);
        var fleet = new FleetSimulation(map, new IntersectionMap(map), StepSeconds);
        WorldPosition center = map.GetCellCenter(new GridPosition(5, 5));
        fleet.AddRobot(new AgvRobot(
            "R01",
            new Pose2D(center.XMeters, center.YMeters, 0.0),
            1.5,
            2.0,
            90.0));
        return fleet;
    }
}
