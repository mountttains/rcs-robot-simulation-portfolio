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
/// 任务回流（Returning）端到端测试。
/// </summary>
/// <remarks>
/// 这一组测试的存在理由：当前实现里「卸货完成」与「任务完成」是两个不同的时刻。
/// 若把 Returning 改成立即 Completed，机器人会永远停在卸货格口，
/// 任务一多就把卸货区堵死——这个缺陷在单任务测试里完全看不出来，
/// 所以判据里必须包含「机器人最终离开卸货格」这一条。
/// </remarks>
public class TaskReturningTests
{
    private const double StepSeconds = 0.05;

    private static (SortingDispatcher Dispatcher, FleetSimulation Fleet) CreateScenario(
        Station[] standbys,
        ITaskReturnPolicy? returnPolicy = null)
    {
        var map = new GridMap(30, 30, 0.55);

        var all = new List<Station>
        {
            Station.Create("P1", StationKind.Pickup, new GridPosition(5, 5), 2.0),
            Station.Create("D1", StationKind.Drop, new GridPosition(5, 15), 2.0),
        };
        all.AddRange(standbys);

        var fleet = new FleetSimulation(map, new IntersectionMap(map), StepSeconds);
        WorldPosition start = map.GetCellCenter(new GridPosition(10, 10));
        fleet.AddRobot(new AgvRobot("R01", new Pose2D(start.XMeters, start.YMeters, 0.0), 3.0, 6.0, 360.0));

        var dispatcher = new SortingDispatcher(
            fleet,
            map,
            new StationMap(all),
            returnPolicy: returnPolicy);
        return (dispatcher, fleet);
    }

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
    public void NoReturnPolicy_CompletesAtDropAndReleasesRobot()
    {
        (SortingDispatcher dispatcher, FleetSimulation fleet) =
            CreateScenario(
                new[] { Station.Create("C1", StationKind.Charging, new GridPosition(5, 25)) },
                new NoReturnTaskReturnPolicy());

        SortingTask task = dispatcher.CreateTask("P1", "D1", 0.0);
        Run(dispatcher, fleet, maxTicks: 4000, stopWhen: _ => task.IsTerminal);

        Assert.Equal(TaskState.Completed, task.State);
        Assert.Null(task.ReturnCell);
        Assert.Equal(
            new GridPosition(5, 15),
            Assert.Single(fleet.GetSnapshot().Robots).Cell);
    }

    [Fact]
    public void FullCycle_PassesThroughReturningBeforeCompleted()
    {
        (SortingDispatcher dispatcher, FleetSimulation fleet) = CreateScenario(new[]
        {
            Station.Create("C1", StationKind.Charging, new GridPosition(5, 25)),
        });

        SortingTask task = dispatcher.CreateTask("P1", "D1", 0.0);
        var seen = new List<TaskState> { task.State };

        Run(dispatcher, fleet, maxTicks: 4000, stopWhen: _ =>
        {
            if (seen[^1] != task.State)
            {
                seen.Add(task.State);
            }

            return task.IsTerminal;
        });

        Assert.Equal(
            new[]
            {
                TaskState.Created,
                TaskState.ToPickup,
                TaskState.Picking,
                TaskState.ToDrop,
                TaskState.Dropping,
                TaskState.Returning,
                TaskState.Completed,
            },
            seen);

        Assert.Equal("C1", task.ReturnStationId);
        Assert.Equal(1, dispatcher.Metrics.CompletedTasks);
    }

    [Fact]
    public void Returning_EndsAtStandbyCellNotDropCell()
    {
        // 判据核心：任务完成后机器人必须离开卸货格口。
        // 把 Returning 改成立即 Completed 时这条断言会失败。
        (SortingDispatcher dispatcher, FleetSimulation fleet) = CreateScenario(new[]
        {
            Station.Create("C1", StationKind.Charging, new GridPosition(5, 25)),
        });

        SortingTask task = dispatcher.CreateTask("P1", "D1", 0.0);
        Run(dispatcher, fleet, maxTicks: 4000, stopWhen: _ => task.IsTerminal);

        Assert.Equal(TaskState.Completed, task.State);

        AgvSnapshot robot = fleet.GetSnapshot().Robots[0];
        Assert.Equal(new GridPosition(5, 25), robot.Cell);
        Assert.NotEqual(new GridPosition(5, 15), robot.Cell);
    }

    [Fact]
    public void Returning_PrefersChargingOverNearerParking()
    {
        // 充电位远、等待区近，仍应选充电位：优先级先于距离。
        (SortingDispatcher dispatcher, FleetSimulation fleet) = CreateScenario(new[]
        {
            Station.Create("PARK1", StationKind.Parking, new GridPosition(5, 16)),
            Station.Create("C1", StationKind.Charging, new GridPosition(5, 25)),
        });

        SortingTask task = dispatcher.CreateTask("P1", "D1", 0.0);
        Run(dispatcher, fleet, maxTicks: 4000, stopWhen: _ => task.State == TaskState.Returning);

        Assert.Equal(TaskState.Returning, task.State);
        Assert.Equal("C1", task.ReturnStationId);
    }

    [Fact]
    public void Returning_FallsBackToParkingWhenNoCharging()
    {
        (SortingDispatcher dispatcher, FleetSimulation fleet) = CreateScenario(new[]
        {
            Station.Create("PARK1", StationKind.Parking, new GridPosition(20, 20)),
        });

        SortingTask task = dispatcher.CreateTask("P1", "D1", 0.0);
        Run(dispatcher, fleet, maxTicks: 4000, stopWhen: _ => task.IsTerminal);

        Assert.Equal(TaskState.Completed, task.State);
        Assert.Equal("PARK1", task.ReturnStationId);
        Assert.Equal(new GridPosition(20, 20), fleet.GetSnapshot().Robots[0].Cell);
    }

    [Fact]
    public void Returning_WithoutAnyStandby_CompletesAtDropCell()
    {
        // 退化路径：场地没有充电位也没有等待区时，不能因为「无处可回」就永远不结束。
        (SortingDispatcher dispatcher, FleetSimulation fleet) = CreateScenario(Array.Empty<Station>());

        SortingTask task = dispatcher.CreateTask("P1", "D1", 0.0);
        Run(dispatcher, fleet, maxTicks: 4000, stopWhen: _ => task.IsTerminal);

        Assert.Equal(TaskState.Completed, task.State);
        Assert.Null(task.ReturnStationId);
        Assert.Equal(new GridPosition(5, 15), fleet.GetSnapshot().Robots[0].Cell);
    }

    [Fact]
    public void Returning_HoldsRobotUntilArrival_ThenReleasesIt()
    {
        (SortingDispatcher dispatcher, FleetSimulation fleet) = CreateScenario(new[]
        {
            Station.Create("C1", StationKind.Charging, new GridPosition(5, 25)),
        });

        SortingTask first = dispatcher.CreateTask("P1", "D1", 0.0);
        Run(dispatcher, fleet, maxTicks: 4000, stopWhen: _ => first.State == TaskState.Returning);

        // 回流途中不能被派新任务：否则两个目标互相覆盖，回程与取货都走不成。
        SortingTask second = dispatcher.CreateTask("P1", "D1", fleet.GetSnapshot().SimulatedSeconds);
        Run(dispatcher, fleet, maxTicks: 20);

        Assert.Equal(TaskState.Returning, first.State);
        Assert.Equal(TaskState.Created, second.State);
        Assert.Null(second.AssignedRobotId);

        // 到达待命点后才释放机器人。
        Run(dispatcher, fleet, maxTicks: 4000, stopWhen: _ => second.AssignedRobotId is not null);

        Assert.Equal(TaskState.Completed, first.State);
        Assert.Equal("R01", second.AssignedRobotId);
    }
}

/// <summary>
/// 任务超时测试。
/// </summary>
/// <remarks>
/// 两个方向都要断言：该超时的必须超时（否则任务永久挂着），
/// 不该超时的绝不能超时（否则正常任务被误判失败，产能虚低）。
/// </remarks>
public class TaskTimeoutTests
{
    private const double StepSeconds = 0.05;

    private static (SortingDispatcher Dispatcher, FleetSimulation Fleet) CreateBlockedScenario(
        DispatchOptions options,
        bool addReachableTask = false)
    {
        // 上货格 P1 被四格围死：规划阶段才发现不可达，任务会停在 ToPickup。
        var obstacles = new List<GridPosition>
        {
            new(4, 5), new(6, 5), new(5, 4), new(5, 6),
        };

        var map = new GridMap(30, 30, 0.55, obstacles);

        var stationList = new List<Station>
        {
            Station.Create("P1", StationKind.Pickup, new GridPosition(5, 5)),
            Station.Create("D1", StationKind.Drop, new GridPosition(5, 15)),
        };

        if (addReachableTask)
        {
            stationList.Add(Station.Create("P2", StationKind.Pickup, new GridPosition(10, 20)));
            stationList.Add(Station.Create("D2", StationKind.Drop, new GridPosition(20, 20)));
        }

        var fleet = new FleetSimulation(map, new IntersectionMap(map), StepSeconds);
        WorldPosition start = map.GetCellCenter(new GridPosition(10, 10));
        fleet.AddRobot(new AgvRobot("R01", new Pose2D(start.XMeters, start.YMeters, 0.0), 3.0, 6.0, 360.0));

        var dispatcher = new SortingDispatcher(fleet, map, new StationMap(stationList), options);
        return (dispatcher, fleet);
    }

    private static (SortingDispatcher Dispatcher, FleetSimulation Fleet) CreateNormalScenario(
        DispatchOptions options,
        double dropDwellSeconds = 2.0)
    {
        var map = new GridMap(30, 30, 0.55);
        var stations = new StationMap(new[]
        {
            Station.Create("P1", StationKind.Pickup, new GridPosition(5, 5), 2.0),
            Station.Create("D1", StationKind.Drop, new GridPosition(5, 15), dropDwellSeconds),
        });

        var fleet = new FleetSimulation(map, new IntersectionMap(map), StepSeconds);
        WorldPosition start = map.GetCellCenter(new GridPosition(10, 10));
        fleet.AddRobot(new AgvRobot("R01", new Pose2D(start.XMeters, start.YMeters, 0.0), 3.0, 6.0, 360.0));

        return (new SortingDispatcher(fleet, map, stations, options), fleet);
    }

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
    public void Timeout_FailsTaskStuckWithoutProgress()
    {
        var options = new DispatchOptions(NoProgressTimeoutSeconds: 5.0);
        (SortingDispatcher dispatcher, FleetSimulation fleet) = CreateBlockedScenario(options);

        SortingTask task = dispatcher.CreateTask("P1", "D1", 0.0);

        // 5 秒阈值 + 余量。若超时机制失效，任务会一直停在 ToPickup。
        Run(dispatcher, fleet, maxTicks: 600, stopWhen: _ => task.IsTerminal);

        Assert.Equal(TaskState.Failed, task.State);
        Assert.NotNull(task.FinishedSeconds);
        Assert.InRange(task.FinishedSeconds!.Value, 5.0, 5.0 + 1.0);
        Assert.Equal(1, dispatcher.Metrics.FailedTasks);
        Assert.Equal(0, dispatcher.Metrics.CompletedTasks);
    }

    [Fact]
    public void Timeout_DoesNotFireWhenThresholdNotReached()
    {
        // 同一场景、同一阈值，只跑不到阈值的时间：任务必须还没失败。
        var options = new DispatchOptions(NoProgressTimeoutSeconds: 5.0);
        (SortingDispatcher dispatcher, FleetSimulation fleet) = CreateBlockedScenario(options);

        SortingTask task = dispatcher.CreateTask("P1", "D1", 0.0);
        Run(dispatcher, fleet, maxTicks: 80); // 4 秒

        Assert.Equal(TaskState.ToPickup, task.State);
        Assert.Equal(0, dispatcher.Metrics.FailedTasks);
    }

    [Fact]
    public void Timeout_UsesSimulatedTimeNotWallClock()
    {
        // 两个方向共同排掉墙钟：
        // ① 本用例「仿真时刻不推进 → 跑多少 tick 都不超时」；
        // ② Timeout_FailsTaskStuckWithoutProgress 里 5 秒阈值只用约 0.1 秒真实时间就跑完，
        //    墙钟实现根本等不到 5 秒，必然不触发。
        var options = new DispatchOptions(NoProgressTimeoutSeconds: 5.0);
        (SortingDispatcher dispatcher, FleetSimulation fleet) = CreateBlockedScenario(options);

        SortingTask task = dispatcher.CreateTask("P1", "D1", 0.0);

        for (int i = 0; i < 600; i++)
        {
            fleet.Step();
            FleetSnapshot snapshot = fleet.GetSnapshot();
            dispatcher.Step(snapshot.Robots, StepSeconds, 0.0);
        }

        Assert.Equal(TaskState.ToPickup, task.State);
        Assert.Equal(0, dispatcher.Metrics.FailedTasks);
    }

    [Fact]
    public void Timeout_DoesNotHitNormalTask()
    {
        // 默认阈值下跑完一整单，不得被超时误伤。
        (SortingDispatcher dispatcher, FleetSimulation fleet) = CreateNormalScenario(DispatchOptions.Default);

        SortingTask task = dispatcher.CreateTask("P1", "D1", 0.0);
        Run(dispatcher, fleet, maxTicks: 4000, stopWhen: _ => task.IsTerminal);

        Assert.Equal(TaskState.Completed, task.State);
        Assert.Equal(0, dispatcher.Metrics.FailedTasks);
    }

    [Fact]
    public void Timeout_DoesNotFireDuringDwell()
    {
        // 装货/卸货停留按定义没有位移。停留远长于阈值时不能判失败，
        // 否则把停留时长配长一点的场地会整片误伤。
        // 阈值取 10 秒：正常单段行驶约 2~3 秒，判据不依赖「刚好卡在边界」。
        var options = new DispatchOptions(NoProgressTimeoutSeconds: 10.0);
        (SortingDispatcher dispatcher, FleetSimulation fleet) = CreateNormalScenario(options, dropDwellSeconds: 20.0);

        SortingTask task = dispatcher.CreateTask("P1", "D1", 0.0);
        Run(dispatcher, fleet, maxTicks: 6000, stopWhen: _ => task.IsTerminal);

        Assert.Equal(TaskState.Completed, task.State);
        Assert.Equal(0, dispatcher.Metrics.FailedTasks);
    }

    [Fact]
    public void Timeout_DisabledWhenThresholdIsNull()
    {
        var options = new DispatchOptions(NoProgressTimeoutSeconds: null);
        (SortingDispatcher dispatcher, FleetSimulation fleet) = CreateBlockedScenario(options);

        SortingTask task = dispatcher.CreateTask("P1", "D1", 0.0);
        Run(dispatcher, fleet, maxTicks: 3000); // 150 秒，远超默认阈值

        Assert.Equal(TaskState.ToPickup, task.State);
        Assert.Equal(0, dispatcher.Metrics.FailedTasks);
    }

    [Fact]
    public void Timeout_ReleasesRobotForNextTask()
    {
        // 超时后机器人必须能被下一单接手，否则一次故障就永久少一台车。
        var options = new DispatchOptions(NoProgressTimeoutSeconds: 5.0);
        (SortingDispatcher dispatcher, FleetSimulation fleet) = CreateBlockedScenario(options, addReachableTask: true);

        SortingTask blocked = dispatcher.CreateTask("P1", "D1", 0.0);
        Run(dispatcher, fleet, maxTicks: 400, stopWhen: _ => blocked.IsTerminal);

        SortingTask next = dispatcher.CreateTask("P2", "D2", fleet.GetSnapshot().SimulatedSeconds);
        Run(
            dispatcher,
            fleet,
            maxTicks: 4000,
            stopWhen: _ => next.State == TaskState.ToPickup);

        Assert.Equal(TaskState.Failed, blocked.State);
        Assert.Equal("R01", next.AssignedRobotId);
        Run(dispatcher, fleet, maxTicks: 4000, stopWhen: _ => next.IsTerminal);
        Assert.Equal(TaskState.Completed, next.State);
    }

    [Fact]
    public void Timeout_RejectsNonPositiveThresholdAtConstruction()
    {
        var map = new GridMap(10, 10, 0.55);
        var fleet = new FleetSimulation(map, new IntersectionMap(map), StepSeconds);
        var stations = new StationMap(new[]
        {
            Station.Create("P1", StationKind.Pickup, new GridPosition(1, 1)),
            Station.Create("D1", StationKind.Drop, new GridPosition(2, 2)),
        });

        Assert.Throws<ArgumentOutOfRangeException>(
            () => new SortingDispatcher(fleet, map, stations, new DispatchOptions(NoProgressTimeoutSeconds: 0.0)));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new SortingDispatcher(fleet, map, stations, new DispatchOptions(NoProgressTimeoutSeconds: -1.0)));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new SortingDispatcher(fleet, map, stations, new DispatchOptions(NoProgressTimeoutSeconds: double.NaN)));
    }
}

/// <summary>
/// 固定待命格（<see cref="DispatchOptions.StandbyCells"/>）回流测试。
/// </summary>
/// <remarks>
/// 这组测试的存在理由：待命格改造就是为了让多车各停各位。
/// 若两台车仍算出同一个最近格，回流又会退化成在一个格口排队——
/// 那正是改造要消除的缺陷，而它在单车测试里完全看不出来。
/// </remarks>
public class StandbyCellReturnTests
{
    private const double StepSeconds = 0.05;

    private static (SortingDispatcher Dispatcher, FleetSimulation Fleet) CreateScenario(
        IReadOnlyList<GridPosition>? standbyCells,
        Station[]? extraStations = null,
        int robotCount = 1)
    {
        var map = new GridMap(30, 30, 0.55);

        var all = new List<Station>
        {
            Station.Create("P1", StationKind.Pickup, new GridPosition(5, 5), 2.0),
            Station.Create("D1", StationKind.Drop, new GridPosition(5, 15), 2.0),
        };

        // 多车场景给第二台车准备好独立的取/卸站点：两车共用同一个卸货格会互相
        // 堵在格口，那是站点争用问题，会把「回流不落到同一格」这条判据污染掉。
        if (robotCount > 1)
        {
            all.Add(Station.Create("P2", StationKind.Pickup, new GridPosition(5, 25), 2.0));
            all.Add(Station.Create("D2", StationKind.Drop, new GridPosition(20, 25), 2.0));
        }

        if (extraStations is not null)
        {
            all.AddRange(extraStations);
        }

        // Automatic sorting uses traffic-aware planning. In this two-robot case the farther
        // standby cell lies behind the nearer occupied standby cell; planning without peer
        // occupancy can create a permanent blocked tail even though both targets are distinct.
        var fleet = new FleetSimulation(
            map,
            new IntersectionMap(map),
            StepSeconds,
            FleetTuningOptions.IntersectionAwareFallback);

        GridPosition[] starts = robotCount == 1
            ? new[] { new GridPosition(10, 10) }
            : new[] { new GridPosition(10, 10), new GridPosition(10, 22) };

        for (int i = 0; i < robotCount; i++)
        {
            WorldPosition start = map.GetCellCenter(starts[i]);
            fleet.AddRobot(new AgvRobot($"R{i + 1:00}", new Pose2D(start.XMeters, start.YMeters, 0.0), 3.0, 6.0, 360.0));
        }

        var options = new DispatchOptions(StandbyCells: standbyCells);
        return (new SortingDispatcher(fleet, map, new StationMap(all), options), fleet);
    }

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
    public void StandbyCells_TakePrecedenceOverCharging()
    {
        // 场地里有更近的充电位，但配了待命格时必须用待命格。
        GridPosition standby = new(25, 25);
        (SortingDispatcher dispatcher, FleetSimulation fleet) = CreateScenario(
            new[] { standby },
            new[] { Station.Create("C1", StationKind.Charging, new GridPosition(5, 16)) });

        SortingTask task = dispatcher.CreateTask("P1", "D1", 0.0);
        Run(dispatcher, fleet, maxTicks: 4000, stopWhen: _ => task.IsTerminal);

        Assert.Equal(TaskState.Completed, task.State);
        Assert.Equal(standby, task.ReturnCell);
        Assert.Null(task.ReturnStationId);
        Assert.Equal(standby, fleet.GetSnapshot().Robots[0].Cell);
    }

    [Fact]
    public void StandbyCells_TwoRobots_ReturnToDifferentCells()
    {
        // 核心判据：两车回流不得落到同一格。
        // 把 FindReturnStation 改成「忽略 StandbyCells、直接用最近 Charging」时这条必须 FAIL。
        GridPosition[] standby =
        {
            new(25, 4),
            new(25, 15),
        };

        (SortingDispatcher dispatcher, FleetSimulation fleet) = CreateScenario(
            standby,
            new[] { Station.Create("C1", StationKind.Charging, new GridPosition(5, 16)) },
            robotCount: 2);

        SortingTask first = dispatcher.CreateTask("P1", "D1", 0.0);
        SortingTask second = dispatcher.CreateTask("P2", "D2", 0.0);

        // 两车完工时刻不同，不能要求同时处于 Returning；跑到全部收工再看结果。
        Run(dispatcher, fleet, maxTicks: 12000, stopWhen: _ => first.IsTerminal && second.IsTerminal);

        Assert.Equal(TaskState.Completed, first.State);
        Assert.Equal(TaskState.Completed, second.State);
        Assert.NotNull(first.ReturnCell);
        Assert.NotNull(second.ReturnCell);

        // 核心断言：目标格不同。
        Assert.NotEqual(first.ReturnCell, second.ReturnCell);

        // 落地断言：两车真的停在不同格上。
        Dictionary<string, GridPosition> cells = fleet.GetSnapshot().Robots
            .ToDictionary(r => r.RobotId, r => r.Cell);
        string firstRobotId = dispatcher.GetTaskEvents()
            .First(taskEvent =>
                taskEvent.Kind == TaskEventKind.Assigned &&
                taskEvent.TaskId == first.TaskId)
            .RobotId!;
        string secondRobotId = dispatcher.GetTaskEvents()
            .First(taskEvent =>
                taskEvent.Kind == TaskEventKind.Assigned &&
                taskEvent.TaskId == second.TaskId)
            .RobotId!;

        Assert.Equal(first.ReturnCell!.Value, cells[firstRobotId]);
        Assert.Equal(second.ReturnCell!.Value, cells[secondRobotId]);
        Assert.NotEqual(cells[firstRobotId], cells[secondRobotId]);
    }

    [Fact]
    public void StandbyCells_NearestIsChosenDeterministically()
    {
        // 待命格没有编号可排序，同距离必须按 (Row, Column) 定序，否则结果依赖配置书写顺序。
        GridPosition near = new(6, 20);
        GridPosition far = new(25, 4);

        // 传入顺序故意把远的放前面：若实现按遍历顺序取，会选中 far。
        (SortingDispatcher dispatcher, FleetSimulation fleet) = CreateScenario(new[] { far, near });

        SortingTask task = dispatcher.CreateTask("P1", "D1", 0.0);
        Run(dispatcher, fleet, maxTicks: 4000, stopWhen: _ => task.State == TaskState.Returning);

        Assert.Equal(near, task.ReturnCell);
    }

    [Fact]
    public void StandbyCells_UnwalkableCell_ThrowsOnConstruction()
    {
        // 越界格：静默跳过会让「配置打错字」表现为「回流行为莫名改变」。
        var map = new GridMap(30, 30, 0.55);
        var fleet = new FleetSimulation(map, new IntersectionMap(map), StepSeconds);
        var stations = new StationMap(new[]
        {
            Station.Create("P1", StationKind.Pickup, new GridPosition(5, 5)),
            Station.Create("D1", StationKind.Drop, new GridPosition(5, 15)),
        });

        var options = new DispatchOptions(StandbyCells: new[] { new GridPosition(99, 99) });

        Assert.Throws<ArgumentException>(() => new SortingDispatcher(fleet, map, stations, options));
    }

    [Fact]
    public void StandbyCells_OnObstacle_ThrowsOnConstruction()
    {
        // 压障碍格：同上，必须当场拒绝而不是等到回流时才发现去不了。
        var map = new GridMap(30, 30, 0.55, new[] { new GridPosition(20, 20) });
        var fleet = new FleetSimulation(map, new IntersectionMap(map), StepSeconds);
        var stations = new StationMap(new[]
        {
            Station.Create("P1", StationKind.Pickup, new GridPosition(5, 5)),
            Station.Create("D1", StationKind.Drop, new GridPosition(5, 15)),
        });

        var options = new DispatchOptions(StandbyCells: new[] { new GridPosition(20, 20) });

        Assert.Throws<ArgumentException>(() => new SortingDispatcher(fleet, map, stations, options));
    }

    [Fact]
    public void StandbyCells_Duplicate_ThrowsOnConstruction()
    {
        // 重复格会让两车判定为「可以去同一格」，回流重新退化成排队。
        var map = new GridMap(30, 30, 0.55);
        var fleet = new FleetSimulation(map, new IntersectionMap(map), StepSeconds);
        var stations = new StationMap(new[]
        {
            Station.Create("P1", StationKind.Pickup, new GridPosition(5, 5)),
            Station.Create("D1", StationKind.Drop, new GridPosition(5, 15)),
        });

        var options = new DispatchOptions(
            StandbyCells: new[] { new GridPosition(25, 15), new GridPosition(25, 15) });

        Assert.Throws<ArgumentException>(() => new SortingDispatcher(fleet, map, stations, options));
    }

    [Fact]
    public void StandbyCells_AllUnreachable_FallsBackToCompleteInPlace()
    {
        // 待命格全部被围死：不能新增第三种兜底，必须落回「原地驻车 + Completed」。
        var obstacles = new List<GridPosition>();
        GridPosition stranded = new(5, 25);

        obstacles.Add(new GridPosition(stranded.Row - 1, stranded.Column));
        obstacles.Add(new GridPosition(stranded.Row + 1, stranded.Column));
        obstacles.Add(new GridPosition(stranded.Row, stranded.Column - 1));
        obstacles.Add(new GridPosition(stranded.Row, stranded.Column + 1));

        // 再加一圈外环，确保真的无路可进。
        foreach (int delta in new[] { -2, 2 })
        {
            for (int c = stranded.Column - 2; c <= stranded.Column + 2; c++)
            {
                obstacles.Add(new GridPosition(stranded.Row + delta, c));
            }
        }

        foreach (int delta in new[] { -2, 2 })
        {
            for (int r = stranded.Row - 1; r <= stranded.Row + 1; r++)
            {
                obstacles.Add(new GridPosition(r, stranded.Column + delta));
            }
        }

        var map = new GridMap(30, 30, 0.55, obstacles);
        var fleet = new FleetSimulation(map, new IntersectionMap(map), StepSeconds);
        WorldPosition start = map.GetCellCenter(new GridPosition(10, 10));
        fleet.AddRobot(new AgvRobot("R01", new Pose2D(start.XMeters, start.YMeters, 0.0), 3.0, 6.0, 360.0));

        var stations = new StationMap(new[]
        {
            Station.Create("P1", StationKind.Pickup, new GridPosition(5, 5), 2.0),
            Station.Create("D1", StationKind.Drop, new GridPosition(5, 15), 2.0),
        });

        var options = new DispatchOptions(StandbyCells: new[] { stranded });
        var dispatcher = new SortingDispatcher(fleet, map, stations, options);

        SortingTask task = dispatcher.CreateTask("P1", "D1", 0.0);
        Run(dispatcher, fleet, maxTicks: 6000, stopWhen: _ => task.IsTerminal);

        // 目标格不可达时任务进入 Returning 后由超时收尾，按已交付记 Completed。
        Assert.Equal(TaskState.Completed, task.State);
        Assert.Equal(1, dispatcher.Metrics.CompletedTasks);
        Assert.Equal(0, dispatcher.Metrics.FailedTasks);
    }
}

/// <summary>平均任务周期：口径补充与不重复计入。</summary>
public class AverageCycleMetricsTests
{
    private const double StepSeconds = 0.05;

    private static SortingTask CompletedTask(string id, double created, double finished)
    {
        var task = new SortingTask(id, "P1", "D1", created);
        TaskStateMachine.TryTransition(task, TaskState.Assigned, created);
        TaskStateMachine.TryTransition(task, TaskState.ToPickup, created);
        TaskStateMachine.TryTransition(task, TaskState.Picking, created);
        TaskStateMachine.TryTransition(task, TaskState.ToDrop, created);
        TaskStateMachine.TryTransition(task, TaskState.Dropping, created);
        TaskStateMachine.TryTransition(task, TaskState.Completed, finished);
        return task;
    }

    [Fact]
    public void RepeatedCompletion_DoesNotSkewAverageCycle()
    {
        // 不变量：重复完成既不加完成数，也不往周期样本里塞第二个值。
        // 退化时会表现为「平均周期被同一个任务拉偏」，界面上看不出来。
        var metrics = new ThroughputMetrics();
        SortingTask first = CompletedTask("T1", 0.0, 10.0);
        SortingTask second = CompletedTask("T2", 0.0, 30.0);

        Assert.True(metrics.RecordCompleted(first));
        Assert.True(metrics.RecordCompleted(second));

        double? before = metrics.GetSnapshot(60.0).AverageCycleSeconds;

        Assert.False(metrics.RecordCompleted(first));
        Assert.False(metrics.RecordCompleted(first));

        ThroughputSnapshot after = metrics.GetSnapshot(60.0);

        Assert.Equal(2, after.CompletedTasks);
        Assert.Equal(before!.Value, after.AverageCycleSeconds!.Value, precision: 9);
        Assert.Equal(20.0, after.AverageCycleSeconds!.Value, precision: 9);
    }

    [Fact]
    public void AverageCycle_MatchesSimulatedCycleEndToEnd()
    {
        // 端到端核对：平均周期必须等于 created→finished 的仿真时长，不是墙钟。
        var map = new GridMap(30, 30, 0.55);
        var stations = new StationMap(new[]
        {
            Station.Create("P1", StationKind.Pickup, new GridPosition(5, 5), 2.0),
            Station.Create("D1", StationKind.Drop, new GridPosition(5, 15), 2.0),
        });

        var fleet = new FleetSimulation(map, new IntersectionMap(map), StepSeconds);
        WorldPosition start = map.GetCellCenter(new GridPosition(10, 10));
        fleet.AddRobot(new AgvRobot("R01", new Pose2D(start.XMeters, start.YMeters, 0.0), 3.0, 6.0, 360.0));

        var dispatcher = new SortingDispatcher(fleet, map, stations);
        SortingTask task = dispatcher.CreateTask("P1", "D1", 0.0);

        for (int i = 0; i < 4000 && !task.IsTerminal; i++)
        {
            fleet.Step();
            FleetSnapshot snapshot = fleet.GetSnapshot();
            dispatcher.Step(snapshot.Robots, StepSeconds, snapshot.SimulatedSeconds);
        }

        Assert.Equal(TaskState.Completed, task.State);

        ThroughputSnapshot metrics = dispatcher.Metrics.GetSnapshot(fleet.GetSnapshot().SimulatedSeconds);

        Assert.NotNull(metrics.AverageCycleSeconds);
        Assert.Equal(task.CycleSeconds!.Value, metrics.AverageCycleSeconds!.Value, precision: 9);

        // 仿真时长而不是墙钟：这段仿真只跑了很短的真实时间，周期必须是秒级以上的仿真时间。
        Assert.True(metrics.AverageCycleSeconds!.Value > 4.0);
    }
}
