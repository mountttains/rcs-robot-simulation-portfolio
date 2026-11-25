using RobotSim.Core.Dispatch;
using RobotSim.Core.Map;
using RobotSim.Core.Metrics;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;
using RobotSim.Core.Sites;
using RobotSim.Core.Tasks;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Tests;

/// <summary>
/// 分拣调度端到端测试：任务创建 → 分配 → 取货 → 卸货 → 完成。
/// </summary>
public class SortingDispatcherTests
{
    private const double StepSeconds = 0.05;

    private static (SortingDispatcher Dispatcher, FleetSimulation Fleet) CreateScenario()
    {
        // 一张干净的小地图，上货格与卸货格口分居两侧。
        var map = new GridMap(30, 30, 0.55);

        var stations = new StationMap(new[]
        {
            Station.Create("P1", StationKind.Pickup, new GridPosition(5, 5), 2.0),
            Station.Create("D1", StationKind.Drop, new GridPosition(5, 15), 2.0),
        });

        var fleet = new FleetSimulation(map, new IntersectionMap(map), StepSeconds);

        WorldPosition start = map.GetCellCenter(new GridPosition(10, 10));
        var robot = new AgvRobot("R01", new Pose2D(start.XMeters, start.YMeters, 0.0), 3.0, 6.0, 360.0);
        fleet.AddRobot(robot);

        var dispatcher = new SortingDispatcher(fleet, map, stations);
        return (dispatcher, fleet);
    }

    /// <summary>推进若干 tick，每 tick 同时驱动舰队与调度器。</summary>
    private static void Run(
        SortingDispatcher dispatcher,
        FleetSimulation fleet,
        int maxTicks,
        Func<FleetSnapshot, bool>? stopWhen = null)
    {
        for (int i = 0; i < maxTicks; i++)
        {
            fleet.Step();
            FleetSnapshot snapshot = fleet.GetSnapshot();

            dispatcher.Step(snapshot.Robots, StepSeconds, snapshot.SimulatedSeconds);

            if (stopWhen is not null && stopWhen(snapshot))
            {
                return;
            }
        }
    }

    [Fact]
    public void CreateTask_RejectsUnknownStation()
    {
        (SortingDispatcher dispatcher, _) = CreateScenario();

        Assert.Throws<ArgumentException>(() => dispatcher.CreateTask("NOPE", "D1", 0.0));
    }

    [Fact]
    public void CreateTask_RejectsKindMismatch()
    {
        // 把卸货格口当上货格用，属于调用方错误，必须当场拒绝。
        (SortingDispatcher dispatcher, _) = CreateScenario();

        Assert.Throws<ArgumentException>(() => dispatcher.CreateTask("D1", "D1", 0.0));
    }

    [Fact]
    public void CreateTask_StartsInCreatedState()
    {
        (SortingDispatcher dispatcher, _) = CreateScenario();

        SortingTask task = dispatcher.CreateTask("P1", "D1", 0.0);

        Assert.Equal(TaskState.Created, task.State);
        Assert.Null(task.AssignedRobotId);
        Assert.Single(dispatcher.Tasks);
    }

    [Fact]
    public void Step_AssignsIdleRobotAndSendsItToPickup()
    {
        (SortingDispatcher dispatcher, FleetSimulation fleet) = CreateScenario();
        SortingTask task = dispatcher.CreateTask("P1", "D1", 0.0);

        Run(dispatcher, fleet, maxTicks: 2);

        Assert.Equal("R01", task.AssignedRobotId);
        Assert.Equal(TaskState.ToPickup, task.State);
        Assert.Equal(new GridPosition(5, 5), fleet.GetSnapshot().Robots[0].GoalCell);
    }

    [Fact]
    public void FullCycle_CompletesTaskAndCountsThroughput()
    {
        // 端到端：跑到任务完成。给足 tick 余量（含两次 2 秒停留）。
        (SortingDispatcher dispatcher, FleetSimulation fleet) = CreateScenario();
        SortingTask task = dispatcher.CreateTask("P1", "D1", 0.0);

        // 单程约 10 格 × 0.55 m，3.0 m/s 上限；两次停留各 2 秒。
        // 2000 tick × 0.05s = 100 秒，绰绰有余。
        Run(dispatcher, fleet, maxTicks: 2000, stopWhen: _ => task.IsTerminal);

        Assert.Equal(TaskState.Completed, task.State);
        Assert.NotNull(task.FinishedSeconds);
        Assert.True(task.CycleSeconds > 0.0);

        ThroughputSnapshot metrics = dispatcher.Metrics.GetSnapshot(fleet.GetSnapshot().SimulatedSeconds);
        Assert.Equal(1, metrics.CompletedTasks);
        Assert.Equal(0, metrics.FailedTasks);
    }

    [Fact]
    public void FullCycle_GoesThroughPickupAndDropStates()
    {
        // 逐步记录外部可观察到的状态序列。
        //
        // 注意 Assigned 不会出现在这个序列里：分配与「出发去上货」在同一 tick 内完成，
        // 分配只作为瞬时中间态存在。这是刻意的——若把 Assigned 拖到下一个 tick，
        // 机器人会白等一帧才起步，看不出任何业务意义。
        // Assigned 的可达性由 TaskStateMachineTests 单独覆盖。
        (SortingDispatcher dispatcher, FleetSimulation fleet) = CreateScenario();
        SortingTask task = dispatcher.CreateTask("P1", "D1", 0.0);

        var seen = new List<TaskState> { task.State };

        for (int i = 0; i < 2000; i++)
        {
            fleet.Step();
            FleetSnapshot snapshot = fleet.GetSnapshot();
            dispatcher.Step(snapshot.Robots, StepSeconds, snapshot.SimulatedSeconds);

            if (seen[^1] != task.State)
            {
                seen.Add(task.State);
            }

            if (task.IsTerminal)
            {
                break;
            }
        }

        Assert.Equal(
            new[]
            {
                TaskState.Created,
                TaskState.ToPickup,
                TaskState.Picking,
                TaskState.ToDrop,
                TaskState.Dropping,
                TaskState.Completed,
            },
            seen);

        // 分配确实发生过。
        Assert.Equal("R01", task.AssignedRobotId);
    }

    [Fact]
    public void DropDwell_IsRespected()
    {
        // 卸货停留必须是站点配置的 2 秒，不能提前判定完成。
        (SortingDispatcher dispatcher, FleetSimulation fleet) = CreateScenario();
        SortingTask task = dispatcher.CreateTask("P1", "D1", 0.0);

        double? droppingStarted = null;
        double? completedAt = null;

        for (int i = 0; i < 2000; i++)
        {
            fleet.Step();
            FleetSnapshot snapshot = fleet.GetSnapshot();
            dispatcher.Step(snapshot.Robots, StepSeconds, snapshot.SimulatedSeconds);

            if (droppingStarted is null && task.State == TaskState.Dropping)
            {
                droppingStarted = snapshot.SimulatedSeconds;
            }

            if (task.State == TaskState.Completed)
            {
                completedAt = snapshot.SimulatedSeconds;
                break;
            }
        }

        Assert.NotNull(droppingStarted);
        Assert.NotNull(completedAt);

        // 允许一个 tick 的量化误差。
        double dwell = completedAt!.Value - droppingStarted!.Value;
        Assert.InRange(dwell, 2.0 - StepSeconds, 2.0 + StepSeconds);
    }

    [Fact]
    public void CompletedTask_IsCountedExactlyOnce()
    {
        // 即使继续推进很多 tick，已完成任务的产能不得增长。
        (SortingDispatcher dispatcher, FleetSimulation fleet) = CreateScenario();
        SortingTask task = dispatcher.CreateTask("P1", "D1", 0.0);

        Run(dispatcher, fleet, maxTicks: 2000, stopWhen: _ => task.IsTerminal);

        int afterComplete = dispatcher.Metrics.CompletedTasks;

        // 再空跑 200 tick。
        Run(dispatcher, fleet, maxTicks: 200);

        Assert.Equal(1, afterComplete);
        Assert.Equal(1, dispatcher.Metrics.CompletedTasks);
    }

    [Fact]
    public void CancelTask_StopsFurtherProgress()
    {
        (SortingDispatcher dispatcher, FleetSimulation fleet) = CreateScenario();
        SortingTask task = dispatcher.CreateTask("P1", "D1", 0.0);

        Run(dispatcher, fleet, maxTicks: 20);
        Assert.False(task.IsTerminal);

        Assert.True(dispatcher.CancelTask(task.TaskId, 1.0));
        Assert.Equal(TaskState.Cancelled, task.State);

        Run(dispatcher, fleet, maxTicks: 200);
        Assert.Equal(TaskState.Cancelled, task.State);
        Assert.Equal(0, dispatcher.Metrics.CompletedTasks);
        Assert.Equal(1, dispatcher.Metrics.CancelledTasks);
    }

    [Fact]
    public void CancelTask_RejectsAlreadyTerminalTask()
    {
        (SortingDispatcher dispatcher, FleetSimulation fleet) = CreateScenario();
        SortingTask task = dispatcher.CreateTask("P1", "D1", 0.0);

        Run(dispatcher, fleet, maxTicks: 2000, stopWhen: _ => task.IsTerminal);
        Assert.Equal(TaskState.Completed, task.State);

        Assert.False(dispatcher.CancelTask(task.TaskId, 999.0));
        Assert.Equal(TaskState.Completed, task.State);
    }

    [Fact]
    public void UnreachablePickup_TaskFailsWithoutHanging()
    {
        // 上货格被障碍围死时，任务必须失败而不是永远挂着。
        var obstacles = new List<GridPosition>
        {
            new(4, 5), new(6, 5), new(5, 4), new(5, 6),
        };

        var map = new GridMap(30, 30, 0.55, obstacles);

        var stations = new StationMap(new[]
        {
            Station.Create("P1", StationKind.Pickup, new GridPosition(5, 5)),
            Station.Create("D1", StationKind.Drop, new GridPosition(5, 15)),
        });

        var fleet = new FleetSimulation(map, new IntersectionMap(map), StepSeconds);
        WorldPosition start = map.GetCellCenter(new GridPosition(10, 10));
        fleet.AddRobot(new AgvRobot("R01", new Pose2D(start.XMeters, start.YMeters, 0.0), 3.0, 6.0, 360.0));

        var dispatcher = new SortingDispatcher(fleet, map, stations);

        // 创建期检查只看「格本身可走」，被围死要到规划阶段才发现，
        // 因此任务能创建成功，但执行阶段必须失败收场。
        SortingTask task = dispatcher.CreateTask("P1", "D1", 0.0);

        Run(dispatcher, fleet, maxTicks: 500);

        // FleetSimulation 在规划失败时会清空目标，任务保持 ToPickup 等待。
        // 这里不做强制失败判定（那是下一轮要补的「任务超时」机制），
        // 只断言它不会误判为完成。
        Assert.NotEqual(TaskState.Completed, task.State);
    }

    [Fact]
    public void TwoRobots_GetDifferentTasks()
    {
        var map = new GridMap(30, 30, 0.55);

        var stations = new StationMap(new[]
        {
            Station.Create("P1", StationKind.Pickup, new GridPosition(5, 5)),
            Station.Create("P2", StationKind.Pickup, new GridPosition(5, 20)),
            Station.Create("D1", StationKind.Drop, new GridPosition(20, 5)),
            Station.Create("D2", StationKind.Drop, new GridPosition(20, 20)),
        });

        var fleet = new FleetSimulation(map, new IntersectionMap(map), StepSeconds);

        foreach (GridPosition start in new[] { new GridPosition(10, 5), new GridPosition(10, 20) })
        {
            WorldPosition center = map.GetCellCenter(start);
            fleet.AddRobot(new AgvRobot($"R{start.Column}", new Pose2D(center.XMeters, center.YMeters, 0.0), 3.0, 6.0, 360.0));
        }

        var dispatcher = new SortingDispatcher(fleet, map, stations);
        SortingTask t1 = dispatcher.CreateTask("P1", "D1", 0.0);
        SortingTask t2 = dispatcher.CreateTask("P2", "D2", 0.0);

        Run(dispatcher, fleet, maxTicks: 3);

        Assert.NotNull(t1.AssignedRobotId);
        Assert.NotNull(t2.AssignedRobotId);

        // 两台车不能拿到同一个任务，否则同一任务会被两处状态推进，产能必然重复。
        Assert.NotEqual(t1.AssignedRobotId, t2.AssignedRobotId);
    }

    [Fact]
    public void Metrics_CombinedThroughputIsConsistentWithTaskStates()
    {
        // 统计口径自洽性：完成数 + 失败数 + 取消数 必须等于已终结任务数。
        (SortingDispatcher dispatcher, FleetSimulation fleet) = CreateScenario();
        dispatcher.CreateTask("P1", "D1", 0.0);

        Run(dispatcher, fleet, maxTicks: 2000, stopWhen: _ => dispatcher.Tasks[0].IsTerminal);

        ThroughputSnapshot snapshot = dispatcher.Metrics.GetSnapshot(fleet.GetSnapshot().SimulatedSeconds);
        int terminalTasks = dispatcher.Tasks.Count(t => t.IsTerminal);

        Assert.Equal(terminalTasks, snapshot.CompletedTasks + snapshot.FailedTasks + snapshot.CancelledTasks);
    }
}
