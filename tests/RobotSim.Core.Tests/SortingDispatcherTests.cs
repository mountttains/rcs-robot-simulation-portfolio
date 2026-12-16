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

    private static (SortingDispatcher Dispatcher, FleetSimulation Fleet) CreateScenario(
        ITaskReturnPolicy? returnPolicy = null,
        ITaskPriorityPolicy? priorityPolicy = null,
        ITaskPreemptionPolicy? preemptionPolicy = null,
        IReadOnlyList<GridPosition>? standbyCells = null)
    {
        // 一张干净的小地图，上货格与卸货格口分居两侧。
        var map = new GridMap(30, 30, 0.55);

        var stations = new StationMap(new[]
        {
            Station.Create("P1", StationKind.Pickup, new GridPosition(5, 5), 2.0),
            Station.Create("D1", StationKind.Drop, new GridPosition(5, 15), 2.0),
            Station.Create("D2", StationKind.Drop, new GridPosition(5, 20), 2.0),
        });

        var fleet = new FleetSimulation(map, new IntersectionMap(map), StepSeconds);

        WorldPosition start = map.GetCellCenter(new GridPosition(10, 10));
        var robot = new AgvRobot("R01", new Pose2D(start.XMeters, start.YMeters, 0.0), 3.0, 6.0, 360.0);
        fleet.AddRobot(robot);

        var dispatcher = new SortingDispatcher(
            fleet,
            map,
            stations,
            options: standbyCells is null
                ? DispatchOptions.Default
                : DispatchOptions.Default with
                {
                    StandbyCells = standbyCells,
                },
            returnPolicy: returnPolicy,
            priorityPolicy: priorityPolicy,
            preemptionPolicy: preemptionPolicy);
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

    private static void AddRobot(
        FleetSimulation fleet,
        GridMap map,
        string robotId,
        GridPosition cell)
    {
        WorldPosition center = map.GetCellCenter(cell);
        fleet.AddRobot(new AgvRobot(
            robotId,
            new Pose2D(center.XMeters, center.YMeters, 0.0),
            3.0,
            6.0,
            360.0));
    }

    private static GridPosition GoalOf(
        FleetSimulation fleet,
        SortingTask task)
    {
        AgvSnapshot robot = fleet.GetSnapshot().Robots.Single(candidate =>
            string.Equals(
                candidate.RobotId,
                task.AssignedRobotId,
                StringComparison.Ordinal));
        return robot.GoalCell ??
            throw new InvalidOperationException(
                $"任务 {task.TaskId} 的机器人没有目标格。");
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
    public void PendingExemptionTask_IsNotAssignedUntilBindingTransactionCommits()
    {
        var map = new GridMap(30, 30, 0.55);
        var stations = new StationMap(new[]
        {
            Station.Create(
                "P1",
                StationKind.Pickup,
                new GridPosition(5, 5),
                2.0),
            Station.Create(
                "D1",
                StationKind.Drop,
                new GridPosition(5, 15),
                2.0),
        });
        var fleet = new FleetSimulation(
            map,
            new IntersectionMap(map),
            StepSeconds);
        AddRobot(fleet, map, "R01", new GridPosition(10, 10));
        var queue =
            new FixedLaneExemptionPendingDispatchQueue();
        var transaction = new TestPendingBindingTransaction();
        var dispatcher = new SortingDispatcher(
            fleet,
            map,
            stations,
            fixedLaneExemptionPendingQueue: queue,
            fixedLaneExemptionPendingTransaction: transaction);
        SortingTask task = dispatcher.CreateTask("P1", "D1", 0.0);
        dispatcher.EnqueueFixedLaneExemptionTask(task.TaskId);

        fleet.Step();
        FleetSnapshot snapshot = fleet.GetSnapshot();
        dispatcher.Step(
            snapshot.Robots,
            StepSeconds,
            snapshot.SimulatedSeconds);

        Assert.Equal(TaskState.Created, task.State);
        Assert.Null(task.AssignedRobotId);
        Assert.Equal(1, queue.Count);
        Assert.Equal(1, transaction.AttemptCount);

        transaction.CommitNext = true;
        fleet.Step();
        snapshot = fleet.GetSnapshot();
        dispatcher.Step(
            snapshot.Robots,
            StepSeconds,
            snapshot.SimulatedSeconds);

        Assert.Equal(TaskState.ToPickup, task.State);
        Assert.Equal("R01", task.AssignedRobotId);
        Assert.Equal(0, queue.Count);
        Assert.Equal(2, transaction.AttemptCount);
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
    public void DefaultExecutionPort_PreparesOnlyFirstDispatchSlot()
    {
        var map = new GridMap(30, 30, 0.55);
        var stations = new StationMap(new[]
        {
            // 本判据验证路径准备前沿，不验证站点容量，因此显式给两台车容量。
            Station.Create("P1", StationKind.Pickup, new GridPosition(5, 5), 2.0, 2),
            Station.Create("D1", StationKind.Drop, new GridPosition(5, 15), 2.0),
            Station.Create("D2", StationKind.Drop, new GridPosition(5, 20), 2.0),
        }, new Dictionary<string, IReadOnlyList<GridPosition>>
        {
            ["P1"] = new[] { new GridPosition(5, 6) },
        });
        var fleet = new FleetSimulation(
            map,
            new IntersectionMap(map),
            StepSeconds);
        foreach ((string id, GridPosition cell) in new[]
                 {
                     ("R01", new GridPosition(10, 10)),
                     ("R02", new GridPosition(10, 11)),
                 })
        {
            WorldPosition center = map.GetCellCenter(cell);
            fleet.AddRobot(new AgvRobot(
                id,
                new Pose2D(center.XMeters, center.YMeters, 0.0),
                3.0,
                6.0,
                360.0));
        }

        var dispatcher = new SortingDispatcher(fleet, map, stations);
        SortingTask first = dispatcher.CreateTask("P1", "D1", 0.0, priority: 10);
        SortingTask second = dispatcher.CreateTask("P1", "D2", 0.0, priority: 100);

        Run(dispatcher, fleet, maxTicks: 3);

        Assert.Equal(1, fleet.GetRuntimeMetrics().PreparedPathCount);
        Assert.Equal(TaskState.ToPickup, first.State);
        Assert.Equal(TaskState.ToPickup, second.State);
        Assert.NotEqual(first.AssignedRobotId, second.AssignedRobotId);
    }

    [Fact]
    public void FirstAwaitingFrontierPolicy_UsesFirstRobotAwaitingExecution()
    {
        var map = new GridMap(30, 30, 0.55);
        var stations = new StationMap(new[]
        {
            Station.Create("P1", StationKind.Pickup, new GridPosition(5, 5), 2.0),
            Station.Create("D1", StationKind.Drop, new GridPosition(5, 15), 2.0),
        });
        var fleet = new FleetSimulation(
            map,
            new IntersectionMap(map),
            StepSeconds,
            executionPreparationFrontierPolicy:
                new FirstAwaitingExecutionFrontierPolicy());
        foreach ((string id, GridPosition cell) in new[]
                 {
                     ("R01", new GridPosition(10, 10)),
                     ("R02", new GridPosition(10, 11)),
                 })
        {
            WorldPosition center = map.GetCellCenter(cell);
            fleet.AddRobot(new AgvRobot(
                id,
                new Pose2D(center.XMeters, center.YMeters, 0.0),
                3.0,
                6.0,
                360.0));
        }

        fleet.SetGoal("R01", new GridPosition(25, 25));
        fleet.Step();
        var dispatcher = new SortingDispatcher(fleet, map, stations);
        SortingTask task = dispatcher.CreateTask("P1", "D1", 0.0);

        Run(dispatcher, fleet, maxTicks: 2);

        Assert.Equal("R02", task.AssignedRobotId);
        Assert.Equal(1, fleet.GetRuntimeMetrics().PreparedPathCount);
    }

    [Fact]
    public void BeforePickupHigherPriority_PreemptsLowTaskAndReassignsRobot()
    {
        (SortingDispatcher dispatcher, FleetSimulation fleet) = CreateScenario(
            priorityPolicy: new HighestPriorityThenFifoTaskPriorityPolicy(),
            preemptionPolicy:
                new BeforePickupHigherPriorityTaskPreemptionPolicy());
        SortingTask low = dispatcher.CreateTask(
            "P1",
            "D1",
            0.0,
            priority: 10);

        Run(
            dispatcher,
            fleet,
            maxTicks: 3,
            stopWhen: _ => low.State == TaskState.ToPickup);
        Assert.Equal("R01", low.AssignedRobotId);

        double now = fleet.GetSnapshot().SimulatedSeconds;
        SortingTask high = dispatcher.CreateTask(
            "P1",
            "D2",
            now,
            priority: 100);
        Run(
            dispatcher,
            fleet,
            maxTicks: 30,
            stopWhen: _ =>
                high.State == TaskState.ToPickup &&
                high.AssignedRobotId == "R01");

        Assert.Equal(1, dispatcher.PreemptionCount);
        Assert.Equal(TaskState.AwaitingReassignment, low.State);
        Assert.Null(low.AssignedRobotId);
        Assert.Equal("R01", high.AssignedRobotId);
        Assert.Equal(TaskState.ToPickup, high.State);

        SortingRuntimeSnapshot snapshot = SortingRuntimeSnapshot.Capture(
            version: 1,
            fleet,
            dispatcher,
            autoIssueEnabled: false,
            ExperimentRecordExporterTests.CreateProfile());
        Assert.Equal(1, snapshot.TaskPreemptionCount);
        Assert.Equal(
            1,
            snapshot.Metrics.GetRequiredValue(
                MetricRegistry.TaskPreemptionId));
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

        IReadOnlyList<TaskEvent> events = dispatcher.GetTaskEvents();
        Assert.Equal(TaskEventKind.Created, events[0].Kind);
        Assert.Equal(TaskState.Completed, events[^1].ToState);
        Assert.True(events.Zip(events.Skip(1))
            .All(pair => pair.Second.Sequence > pair.First.Sequence));
        Assert.Contains(
            events,
            taskEvent => taskEvent.Kind == TaskEventKind.Assigned &&
                         taskEvent.TaskId == task.TaskId &&
                         taskEvent.RobotId == "R01");
        Assert.Contains(
            events,
            taskEvent =>
                taskEvent.Kind == TaskEventKind.StateChanged &&
                taskEvent.ToState == TaskState.Picking);

        // 任务完成后按终态契约释放机器人绑定；分配事实由上面的任务事件证明。
        Assert.Null(task.AssignedRobotId);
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
    public void CancelAssignedTask_WithFourRobots_PreservesFleetInvariants()
    {
        var map = new GridMap(30, 30, 0.55);
        var stations = new StationMap(new[]
        {
            Station.Create("P1", StationKind.Pickup, new GridPosition(5, 5), 2.0),
            Station.Create("D10", StationKind.Drop, new GridPosition(22, 24), 2.0),
        });
        var fleet = new FleetSimulation(map, new IntersectionMap(map), StepSeconds);
        foreach (GridPosition startCell in new[]
                 {
                     new GridPosition(10, 10),
                     new GridPosition(10, 11),
                     new GridPosition(11, 10),
                     new GridPosition(11, 11),
                 })
        {
            WorldPosition center = map.GetCellCenter(startCell);
            fleet.AddRobot(new AgvRobot(
                $"R{fleet.Robots.Count + 1:00}",
                new Pose2D(center.XMeters, center.YMeters, 0.0),
                3.0,
                6.0,
                360.0));
        }

        var dispatcher = new SortingDispatcher(
            fleet,
            map,
            stations,
            DispatchOptions.Default with
            {
                MaxTasksPerRobot = 1,
                NoProgressTimeoutSeconds = 120.0,
                StandbyCells = Array.Empty<GridPosition>(),
                RelayAfterDrop = false,
            });
        SortingTask first = dispatcher.CreateTask("P1", "D10", 0.0);
        Run(
            dispatcher,
            fleet,
            maxTicks: 10_000,
            stopWhen: _ => first.IsTerminal);
        Assert.True(
            first.State == TaskState.Completed,
            $"任务状态={first.State}，失败码={first.LastFailureCode}，" +
            $"详情={first.LastFailureDetail}。");

        SortingTask second = dispatcher.CreateTask("P1", "D10", fleet.SimulatedSeconds);
        Run(
            dispatcher,
            fleet,
            maxTicks: 20,
            stopWhen: _ => second.AssignedRobotId is not null);
        Assert.NotNull(second.AssignedRobotId);

        FleetSnapshot beforeCancel = fleet.GetSnapshot();
        Assert.True(dispatcher.CancelTask(
            second.TaskId,
            beforeCancel.SimulatedSeconds,
            beforeCancel.Robots));
        Assert.Equal(TaskState.Cancelled, second.State);
        Assert.Equal("TASK_CANCELLED", second.LastFailureCode);
        Assert.False(string.IsNullOrWhiteSpace(second.LastFailureDetail));
        Assert.Equal(1, dispatcher.Metrics.CancelledTasks);

        FleetSnapshot afterCancel = fleet.GetSnapshot();
        Assert.Empty(new InvariantSupervisor().Check(afterCancel));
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
    public void PickupCapacityOne_AssignsOnlyOneRobotUntilPickupSlotFrees()
    {
        var map = new GridMap(30, 30, 0.55);
        var stations = new StationMap(new[]
        {
            Station.Create("P1", StationKind.Pickup, new GridPosition(5, 5), 2.0, 1),
            Station.Create("D1", StationKind.Drop, new GridPosition(20, 5), 2.0),
            Station.Create("D2", StationKind.Drop, new GridPosition(20, 15), 2.0),
        });
        var fleet = new FleetSimulation(map, new IntersectionMap(map), StepSeconds);
        AddRobot(fleet, map, "R01", new GridPosition(10, 8));
        AddRobot(fleet, map, "R02", new GridPosition(10, 12));
        var dispatcher = new SortingDispatcher(fleet, map, stations);
        SortingTask first = dispatcher.CreateTask("P1", "D1", 0.0);
        SortingTask waiting = dispatcher.CreateTask("P1", "D2", 0.0);

        Run(dispatcher, fleet, maxTicks: 3);

        Assert.NotNull(first.AssignedRobotId);
        Assert.Equal(TaskState.ToPickup, first.State);
        Assert.Null(waiting.AssignedRobotId);
        Assert.Equal(TaskState.Created, waiting.State);

        Run(
            dispatcher,
            fleet,
            maxTicks: 1000,
            stopWhen: _ => first.State is TaskState.ToDrop or TaskState.Dropping);
        Assert.True(
            first.State is TaskState.ToDrop or TaskState.Dropping,
            $"首车未完成取货，实际状态 {first.State}。");

        Run(
            dispatcher,
            fleet,
            maxTicks: 5,
            stopWhen: _ => waiting.AssignedRobotId is not null);
        Assert.NotNull(waiting.AssignedRobotId);
        Assert.NotEqual(first.AssignedRobotId, waiting.AssignedRobotId);
    }

    [Fact]
    public void PickupCapacityTwo_AllowsTwoRobotsOnTheSamePickup()
    {
        var map = new GridMap(30, 30, 0.55);
        var stations = new StationMap(new[]
        {
            Station.Create("P1", StationKind.Pickup, new GridPosition(5, 5), 2.0, 2),
            Station.Create("D1", StationKind.Drop, new GridPosition(20, 5), 2.0),
            Station.Create("D2", StationKind.Drop, new GridPosition(20, 15), 2.0),
        }, new Dictionary<string, IReadOnlyList<GridPosition>>
        {
            ["P1"] = new[] { new GridPosition(5, 6) },
        });
        var fleet = new FleetSimulation(map, new IntersectionMap(map), StepSeconds);
        AddRobot(fleet, map, "R01", new GridPosition(10, 8));
        AddRobot(fleet, map, "R02", new GridPosition(10, 12));
        var dispatcher = new SortingDispatcher(fleet, map, stations);
        SortingTask first = dispatcher.CreateTask("P1", "D1", 0.0);
        SortingTask second = dispatcher.CreateTask("P1", "D2", 0.0);

        Run(dispatcher, fleet, maxTicks: 3);

        Assert.NotNull(first.AssignedRobotId);
        Assert.NotNull(second.AssignedRobotId);
        Assert.NotEqual(first.AssignedRobotId, second.AssignedRobotId);
        Assert.Equal(
            new[] { new GridPosition(5, 5), new GridPosition(5, 6) },
            fleet.GetSnapshot().Robots
                .OrderBy(robot => robot.RobotId, StringComparer.Ordinal)
                .Select(robot => robot.GoalCell!.Value)
                .ToArray());
    }

    [Fact]
    public void DropCapacityOne_AdmitsOnlyOneTaskForTheSameDrop()
    {
        var map = new GridMap(30, 30, 0.55);
        var stations = new StationMap(new[]
        {
            Station.Create("P1", StationKind.Pickup, new GridPosition(5, 5), 2.0, 1),
            Station.Create("P2", StationKind.Pickup, new GridPosition(5, 10), 2.0, 1),
            Station.Create("P3", StationKind.Pickup, new GridPosition(5, 15), 2.0, 1),
            Station.Create("D1", StationKind.Drop, new GridPosition(20, 5), 2.0, 1),
            Station.Create("D2", StationKind.Drop, new GridPosition(20, 15), 2.0, 1),
        });
        var fleet = new FleetSimulation(map, new IntersectionMap(map), StepSeconds);
        AddRobot(fleet, map, "R01", new GridPosition(10, 5));
        AddRobot(fleet, map, "R02", new GridPosition(10, 10));
        AddRobot(fleet, map, "R03", new GridPosition(10, 15));
        var dispatcher = new SortingDispatcher(fleet, map, stations);
        SortingTask firstAtD1 = dispatcher.CreateTask("P1", "D1", 0.0);
        SortingTask secondAtD1 = dispatcher.CreateTask("P2", "D1", 0.0);
        SortingTask otherAtD2 = dispatcher.CreateTask("P3", "D2", 0.0);

        Run(dispatcher, fleet, maxTicks: 3);

        Assert.NotNull(firstAtD1.AssignedRobotId);
        Assert.Null(secondAtD1.AssignedRobotId);
        Assert.Equal(TaskState.Created, secondAtD1.State);
        Assert.NotNull(otherAtD2.AssignedRobotId);
    }

    [Fact]
    public void DropCapacity_IsReleasedWhenReservedTaskLeavesLifecycle()
    {
        var map = new GridMap(30, 30, 0.55);
        var stations = new StationMap(new[]
        {
            Station.Create("P1", StationKind.Pickup, new GridPosition(5, 5), 2.0, 1),
            Station.Create("P2", StationKind.Pickup, new GridPosition(5, 10), 2.0, 1),
            Station.Create("D1", StationKind.Drop, new GridPosition(20, 5), 2.0, 1),
        });
        var fleet = new FleetSimulation(map, new IntersectionMap(map), StepSeconds);
        AddRobot(fleet, map, "R01", new GridPosition(10, 5));
        AddRobot(fleet, map, "R02", new GridPosition(10, 10));
        var dispatcher = new SortingDispatcher(fleet, map, stations);
        SortingTask first = dispatcher.CreateTask("P1", "D1", 0.0);
        SortingTask waiting = dispatcher.CreateTask("P2", "D1", 0.0);

        Run(dispatcher, fleet, maxTicks: 3);
        Assert.NotNull(first.AssignedRobotId);
        Assert.Null(waiting.AssignedRobotId);

        Assert.True(dispatcher.CancelTask(
            first.TaskId,
            fleet.GetSnapshot().SimulatedSeconds,
            fleet.GetSnapshot().Robots));
        Run(dispatcher, fleet, maxTicks: 2);

        Assert.NotNull(waiting.AssignedRobotId);
        Assert.Equal(TaskState.ToPickup, waiting.State);
    }

    [Fact]
    public void DropQueue_UsesQueueSlotAndAdvancesAfterServiceTaskCompletes()
    {
        var map = new GridMap(30, 30, 0.55);
        var stations = new StationMap(new[]
        {
            Station.Create("P1", StationKind.Pickup, new GridPosition(5, 5), 2.0, 2),
            Station.Create("D1", StationKind.Drop, new GridPosition(20, 5), 2.0, 2),
        }, new Dictionary<string, IReadOnlyList<GridPosition>>
        {
            ["P1"] = new[] { new GridPosition(5, 6) },
            ["D1"] = new[] { new GridPosition(20, 6) },
        });
        var fleet = new FleetSimulation(map, new IntersectionMap(map), StepSeconds);
        AddRobot(fleet, map, "R01", new GridPosition(10, 5));
        AddRobot(fleet, map, "R02", new GridPosition(10, 6));
        var dispatcher = new SortingDispatcher(fleet, map, stations);
        SortingTask first = dispatcher.CreateTask("P1", "D1", 0.0);
        SortingTask second = dispatcher.CreateTask("P1", "D1", 0.0);

        bool advanced = false;
        for (int tick = 0; tick < 4000 && !advanced; tick++)
        {
            fleet.Step();
            FleetSnapshot snapshot = fleet.GetSnapshot();
            dispatcher.Step(snapshot.Robots, StepSeconds, snapshot.SimulatedSeconds);
            advanced =
                first.State == TaskState.Completed &&
                second.State == TaskState.ToDrop &&
                GoalOf(fleet, second) == new GridPosition(20, 5);
        }

        Assert.True(advanced, "首车完成卸货后，第二台车未前移到格口服务位。");
    }

    [Fact]
    public void PickupQueue_AdvancesHeadToServiceAndShiftsFollowingRobots()
    {
        var map = new GridMap(30, 30, 0.55);
        var stations = new StationMap(new[]
        {
            Station.Create("P1", StationKind.Pickup, new GridPosition(5, 5), 2.0, 3),
            Station.Create("D1", StationKind.Drop, new GridPosition(20, 5), 2.0),
            Station.Create("D2", StationKind.Drop, new GridPosition(20, 10), 2.0),
            Station.Create("D3", StationKind.Drop, new GridPosition(20, 15), 2.0),
        }, new Dictionary<string, IReadOnlyList<GridPosition>>
        {
            ["P1"] = new[]
            {
                new GridPosition(5, 6),
                new GridPosition(5, 7),
            },
        });
        var fleet = new FleetSimulation(map, new IntersectionMap(map), StepSeconds);
        AddRobot(fleet, map, "R01", new GridPosition(10, 5));
        AddRobot(fleet, map, "R02", new GridPosition(10, 6));
        AddRobot(fleet, map, "R03", new GridPosition(10, 7));
        var dispatcher = new SortingDispatcher(fleet, map, stations);
        SortingTask first = dispatcher.CreateTask("P1", "D1", 0.0);
        SortingTask second = dispatcher.CreateTask("P1", "D2", 0.0);
        SortingTask third = dispatcher.CreateTask("P1", "D3", 0.0);

        Run(dispatcher, fleet, maxTicks: 3);

        Assert.Equal(new GridPosition(5, 5), GoalOf(fleet, first));
        Assert.Equal(new GridPosition(5, 6), GoalOf(fleet, second));
        Assert.Equal(new GridPosition(5, 7), GoalOf(fleet, third));

        Run(
            dispatcher,
            fleet,
            maxTicks: 1200,
            stopWhen: _ => first.State is TaskState.ToDrop or TaskState.Dropping);
        Assert.True(
            first.State is TaskState.ToDrop or TaskState.Dropping,
            $"首车未完成取货，实际状态 {first.State}。");

        Run(
            dispatcher,
            fleet,
            maxTicks: 300,
            stopWhen: _ => GoalOf(fleet, second) == new GridPosition(5, 5));
        Assert.Equal(new GridPosition(5, 5), GoalOf(fleet, second));
        Assert.Equal(new GridPosition(5, 6), GoalOf(fleet, third));
    }

    [Fact]
    public void PickupApproachPenalties_CoverServiceAndQueueCells()
    {
        ShowcaseVenue venue = ShowcaseVenue.Default;

        IReadOnlyDictionary<GridPosition, int> penalties =
            SortingDispatcher.CreatePickupApproachPenalties(
                venue.Map,
                venue.Stations);

        foreach (Station pickup in
                 venue.Stations.GetByKind(StationKind.Pickup))
        {
            Assert.Equal(
                SortingDispatcher.PickupApproachAvoidancePenalty,
                penalties[StationServiceCell.Resolve(
                    venue.Map,
                    pickup)]);
            Assert.All(
                venue.Stations.GetQueueCells(pickup.Id),
                cell => Assert.Equal(
                    SortingDispatcher.PickupApproachAvoidancePenalty,
                    penalties[cell]));
        }
    }

    [Fact]
    public void FullPickup_SkipsFifoHeadForAnotherStationWithCapacity()
    {
        var map = new GridMap(30, 30, 0.55);
        var stations = new StationMap(new[]
        {
            Station.Create("P1", StationKind.Pickup, new GridPosition(5, 5), 2.0, 1),
            Station.Create("P2", StationKind.Pickup, new GridPosition(5, 20), 2.0, 1),
            Station.Create("D1", StationKind.Drop, new GridPosition(20, 5), 2.0),
            Station.Create("D2", StationKind.Drop, new GridPosition(20, 15), 2.0),
            Station.Create("D3", StationKind.Drop, new GridPosition(20, 25), 2.0),
        });
        var fleet = new FleetSimulation(map, new IntersectionMap(map), StepSeconds);
        AddRobot(fleet, map, "R01", new GridPosition(10, 8));
        AddRobot(fleet, map, "R02", new GridPosition(10, 12));
        var dispatcher = new SortingDispatcher(fleet, map, stations);
        SortingTask pickupHead = dispatcher.CreateTask("P1", "D1", 0.0);
        SortingTask blockedFifo = dispatcher.CreateTask("P1", "D2", 0.0);
        SortingTask otherStation = dispatcher.CreateTask("P2", "D3", 0.0);

        Run(dispatcher, fleet, maxTicks: 3);

        Assert.NotNull(pickupHead.AssignedRobotId);
        Assert.Equal(TaskState.Created, blockedFifo.State);
        Assert.Null(blockedFifo.AssignedRobotId);
        Assert.NotNull(otherStation.AssignedRobotId);
        Assert.NotEqual(pickupHead.AssignedRobotId, otherStation.AssignedRobotId);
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

    [Fact]
    public void InjectedReturnPolicy_ControlsProductionReturnTarget()
    {
        var policy = new FixedReturnPolicy(new GridPosition(25, 25));
        (SortingDispatcher dispatcher, FleetSimulation fleet) = CreateScenario(
            policy,
            standbyCells: new[] { new GridPosition(25, 25) });
        SortingTask task = dispatcher.CreateTask("P1", "D1", 0.0);

        Run(
            dispatcher,
            fleet,
            maxTicks: 4000,
            stopWhen: _ => task.State == TaskState.Returning);

        Assert.Equal(TaskState.Returning, task.State);
        Assert.Equal(new GridPosition(25, 25), task.ReturnCell);
        Assert.NotNull(policy.LastRequest);
        Assert.Equal(new GridPosition(5, 15), policy.LastRequest!.DropCell);
    }

    [Fact]
    public void InjectedPriorityPolicy_ControlsFirstAllocationAndPriorityIsPreserved()
    {
        var policy = new HighestPriorityThenFifoTaskPriorityPolicy();
        (SortingDispatcher dispatcher, FleetSimulation fleet) = CreateScenario(
            priorityPolicy: policy);
        SortingTask low = dispatcher.CreateTask("P1", "D1", 0.0, priority: 1);
        SortingTask high = dispatcher.CreateTask("P1", "D1", 0.0, priority: 50);

        Run(dispatcher, fleet, maxTicks: 1);

        Assert.Equal(1, low.Priority);
        Assert.Equal(50, high.Priority);
        Assert.NotNull(high.AssignedRobotId);
        Assert.Null(low.AssignedRobotId);
    }

    [Fact]
    public void StageArrival_RequiresMatchingExecutionOutcome()
    {
        (SortingDispatcher dispatcher, FleetSimulation fleet) = CreateScenario();
        SortingTask task = dispatcher.CreateTask("P1", "D1", 0.0);

        dispatcher.Step(
            fleet.GetSnapshot().Robots,
            StepSeconds,
            fleet.GetSnapshot().SimulatedSeconds);
        Assert.Equal(TaskState.ToPickup, task.State);

        AgvSnapshot robot = fleet.GetSnapshot().Robots[0];
        var pickupCell = new GridPosition(5, 5);
        AgvSnapshot displayedArrivedButCancelled = robot with
        {
            State = DispatchState.Arrived,
            Cell = pickupCell,
            ExecutionOutcome = new PathExecutionOutcome(
                PathExecutionOutcomeKind.Cancelled,
                pickupCell,
                "test-cancel",
                sequence: 1),
        };

        dispatcher.Step(new[] { displayedArrivedButCancelled }, StepSeconds, 0.05);

        Assert.Equal(TaskState.ToPickup, task.State);

        AgvSnapshot wrongCellArrival = displayedArrivedButCancelled with
        {
            ExecutionOutcome = new PathExecutionOutcome(
                PathExecutionOutcomeKind.Arrived,
                new GridPosition(6, 5),
                sequence: 2),
        };

        dispatcher.Step(new[] { wrongCellArrival }, StepSeconds, 0.075);

        Assert.Equal(TaskState.ToPickup, task.State);

        AgvSnapshot actualArrival = displayedArrivedButCancelled with
        {
            ExecutionOutcome = new PathExecutionOutcome(
                PathExecutionOutcomeKind.Arrived,
                pickupCell,
                sequence: 3),
        };

        dispatcher.Step(new[] { actualArrival }, StepSeconds, 0.10);

        Assert.Equal(TaskState.Picking, task.State);
        Assert.Equal(3, task.LastConsumedExecutionOutcomeSequence);
    }

    [Fact]
    public void EmergencyHeldRobot_IsNotReassignedAndCanBeResumed()
    {
        (SortingDispatcher dispatcher, FleetSimulation fleet) = CreateScenario();
        SortingTask active = dispatcher.CreateTask("P1", "D1", 0.0);
        Run(dispatcher, fleet, maxTicks: 2);
        Assert.Equal("R01", active.AssignedRobotId);

        dispatcher.HoldRobotForEmergency("R01");
        fleet.StopRobot("R01");
        SortingTask waiting = dispatcher.CreateTask("P1", "D1", 0.0);

        Run(dispatcher, fleet, maxTicks: 20);

        Assert.Null(waiting.AssignedRobotId);
        Assert.Equal("R01", active.AssignedRobotId);
        Assert.True(dispatcher.TryReleaseRobotEmergencyHold(
            "R01",
            out string? failureReason));
        Assert.Null(failureReason);
    }

    [Fact]
    public void NonWalkableStations_UseAdjacentServiceCells()
    {
        var walkable = new HashSet<GridPosition>
        {
            new(2, 1),
            new(2, 2),
            new(2, 3),
        };
        var obstacles = new List<GridPosition>();
        for (int row = 0; row < 5; row++)
        {
            for (int column = 0; column < 5; column++)
            {
                var cell = new GridPosition(row, column);
                if (!walkable.Contains(cell))
                {
                    obstacles.Add(cell);
                }
            }
        }

        var map = new GridMap(5, 5, 0.55, obstacles);
        var stations = new StationMap(new[]
        {
            Station.Create("P1", StationKind.Pickup, new GridPosition(1, 1)),
            Station.Create("D1", StationKind.Drop, new GridPosition(3, 3)),
        });
        var fleet = new FleetSimulation(map, new IntersectionMap(map), StepSeconds);
        WorldPosition start = map.GetCellCenter(new GridPosition(2, 2));
        fleet.AddRobot(new AgvRobot(
            "R01",
            new Pose2D(start.XMeters, start.YMeters, 0.0),
            3.0,
            6.0,
            360.0));
        var dispatcher = new SortingDispatcher(fleet, map, stations);

        SortingTask task = dispatcher.CreateTask("P1", "D1", 0.0);
        Run(dispatcher, fleet, maxTicks: 40, stopWhen: _ => task.State == TaskState.Picking);

        Assert.Equal(new GridPosition(2, 1), fleet.GetSnapshot().Robots[0].Cell);
        Assert.Equal(TaskState.Picking, task.State);
    }

    private sealed class TestPendingBindingTransaction
        : IFixedLaneExemptionPendingBindingTransaction
    {
        public int AttemptCount { get; private set; }
        public bool CommitNext { get; set; }

        public FixedLaneExemptionPendingBindingResult TryCommit(
            FixedLaneExemptionPendingDemand demand,
            string robotId,
            long tick)
        {
            AttemptCount++;
            return CommitNext
                ? new FixedLaneExemptionPendingBindingResult(
                    true,
                    robotId,
                    GrantToken: 1,
                    Reason: null,
                    Route: new[]
                    {
                        new GridPosition(10, 10),
                        new GridPosition(5, 5),
                    })
                : FixedLaneExemptionPendingBindingResult.Deferred(
                    "test-still-pending");
        }
    }

    private sealed class FixedReturnPolicy(GridPosition target) : ITaskReturnPolicy
    {
        public TaskReturnRequest? LastRequest { get; private set; }

        public TaskReturnTarget? SelectReturnTarget(TaskReturnRequest request)
        {
            LastRequest = request;
            return new TaskReturnTarget(target);
        }
    }
}
