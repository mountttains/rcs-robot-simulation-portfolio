using RobotSim.Core.Map;
using RobotSim.Core.Metrics;
using RobotSim.Core.Simulation;
using RobotSim.Core.Sites;
using RobotSim.Core.Tasks;

namespace RobotSim.Core.Dispatch;

/// <summary>任务调度的配置参数。</summary>
/// <param name="MaxTasksPerRobot">单台机器人同时最多持有的任务数。一期为 1，即「做完一个再接下一个」。</param>
public sealed record DispatchOptions(int MaxTasksPerRobot = 1)
{
    public static DispatchOptions Default { get; } = new();
}

/// <summary>
/// 分拣任务调度器：把任务与机器人舰队连起来。
/// </summary>
/// <remarks>
/// <para>
/// 这是 v3 第 6.1 节「任务层」的落地。职责边界很明确：
/// <list type="bullet">
///   <item>决定**谁去做**哪个任务（分配）；</item>
///   <item>推进任务状态机（去上货 → 装货 → 去卸货 → 卸货 → 完成）；</item>
///   <item>把「去哪一格」翻译成 <see cref="FleetSimulation.SetGoal"/>。</item>
/// </list>
/// **不做**寻路、不做交通仲裁、不算路径代价——那些属于路径层与交通层。
/// </para>
/// <para>
/// **为什么单独一层而不塞进 FleetSimulation**：FleetSimulation 只管「走到某格」，
/// 它不需要知道「为什么去那一格」。把业务语义混进去，将来换业务（比如改成巡检）
/// 就得改调度引擎本身，违反设计方案 2.1 节「UI 与业务分离」的同一条原则。
/// </para>
/// <para>
/// **状态推进的唯一依据是机器人实际位置**，不是「命令已下发」。
/// 若按命令下发推进状态，机器人可能还没到站、甚至被交通阻塞，
/// 任务进度就与现场脱节——这类错误在界面上表现为「任务说完成了但车还在路上」。
/// </para>
/// </remarks>
public sealed class SortingDispatcher
{
    private readonly FleetSimulation _fleet;
    private readonly GridMap _map;
    private readonly StationMap _stations;
    private readonly DispatchOptions _options;
    private readonly List<SortingTask> _tasks = new();
    private readonly Dictionary<string, string> _robotToTask = new(StringComparer.Ordinal);

    private long _nextTaskSequence;

    public SortingDispatcher(
        FleetSimulation fleet,
        GridMap map,
        StationMap stations,
        DispatchOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(fleet);
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(stations);

        _fleet = fleet;
        _map = map;
        _stations = stations;
        _options = options ?? DispatchOptions.Default;
    }

    /// <summary>产能统计器。由本类在任务进入终态时写入，保证「只计一次」。</summary>
    public ThroughputMetrics Metrics { get; } = new();

    /// <summary>全部任务，按创建顺序。</summary>
    public IReadOnlyList<SortingTask> Tasks => _tasks;

    /// <summary>
    /// 创建一个分拣任务：从 <paramref name="pickupStationId"/> 取货送到 <paramref name="dropStationId"/>。
    /// </summary>
    /// <exception cref="ArgumentException">站点不存在，或两个站点类型不匹配。</exception>
    public SortingTask CreateTask(string pickupStationId, string dropStationId, double nowSeconds)
    {
        Station pickup = RequireStation(pickupStationId, StationKind.Pickup);
        Station drop = RequireStation(dropStationId, StationKind.Drop);

        // 站点可达性在创建期就检查：让不可能完成的任务在**创建时**被拒绝，
        // 而不是等到机器人跑过去才发现。前者能给操作者明确反馈，后者只能看车白跑。
        if (!_map.IsWalkable(pickup.Cell))
        {
            throw new ArgumentException($"上货站点 {pickup.Id} 所在格 {pickup.Cell} 不可通行。", nameof(pickupStationId));
        }

        if (!_map.IsWalkable(drop.Cell))
        {
            throw new ArgumentException($"卸货站点 {drop.Id} 所在格 {drop.Cell} 不可通行。", nameof(dropStationId));
        }

        _nextTaskSequence++;
        var task = new SortingTask($"T{_nextTaskSequence:0000}", pickup.Id, drop.Id, nowSeconds);
        _tasks.Add(task);
        return task;
    }

    /// <summary>
    /// 推进一步调度：分配任务 → 推进状态 → 停留计时 → 终态计产能。
    /// </summary>
    /// <param name="snapshots">本 tick 的舰队快照，用于判断机器人实际位置。</param>
    /// <param name="deltaSeconds">本 tick 时长，单位秒。</param>
    /// <param name="nowSeconds">当前仿真时刻，单位秒。</param>
    public void Step(IReadOnlyList<AgvSnapshot> snapshots, double deltaSeconds, double nowSeconds)
    {
        ArgumentNullException.ThrowIfNull(snapshots);

        AssignIdleRobots(snapshots, nowSeconds);

        foreach (SortingTask task in _tasks)
        {
            if (task.IsTerminal)
            {
                continue;
            }

            AdvanceTask(task, snapshots, deltaSeconds, nowSeconds);
        }
    }

    /// <summary>取消任务。已完成的不能取消。</summary>
    public bool CancelTask(string taskId, double nowSeconds)
    {
        SortingTask? task = _tasks.FirstOrDefault(t => t.TaskId == taskId);
        if (task is null || task.IsTerminal)
        {
            return false;
        }

        TaskTransition transition = TaskStateMachine.TryTransition(task, TaskState.Cancelled, nowSeconds);
        if (!transition.Accepted)
        {
            return false;
        }

        ReleaseRobot(task);
        Metrics.RecordCancelled(task);
        return true;
    }

    /// <summary>把空闲机器人与待分配任务配对。</summary>
    /// <remarks>
    /// 按任务创建顺序（FIFO）取任务，为每个任务挑**直线距离最近**的空闲机器人。
    /// 不按曼哈顿距离或路径代价挑，是为了保持这一层不依赖路径层——
    /// 精确最近在交通层介入后本来就不等于最快到达，为它引入寻路依赖不值得。
    /// </remarks>
    private void AssignIdleRobots(IReadOnlyList<AgvSnapshot> snapshots, double nowSeconds)
    {
        List<SortingTask> pending = _tasks
            .Where(t => t.State == TaskState.Created)
            .OrderBy(t => t.CreatedSeconds)
            .ThenBy(t => t.TaskId, StringComparer.Ordinal)
            .ToList();

        if (pending.Count == 0)
        {
            return;
        }

        // 可分配的机器人：空闲且当前没有任务在身。
        List<AgvSnapshot> idle = snapshots
            .Where(s => s.State == DispatchState.Idle && !_robotToTask.ContainsKey(s.RobotId))
            .OrderBy(s => s.RobotId, StringComparer.Ordinal)
            .ToList();

        if (idle.Count == 0)
        {
            return;
        }

        foreach (SortingTask task in pending)
        {
            if (idle.Count == 0)
            {
                break;
            }

            Station pickup = RequireStation(task.PickupStationId, StationKind.Pickup);
            WorldPosition target = _map.GetCellCenter(pickup.Cell);

            AgvSnapshot best = idle
                .OrderBy(s => Math.Abs(s.Pose.XMeters - target.XMeters) + Math.Abs(s.Pose.YMeters - target.YMeters))
                .ThenBy(s => s.RobotId, StringComparer.Ordinal)
                .First();

            idle.RemoveAll(s => s.RobotId == best.RobotId);

            task.AssignedRobotId = best.RobotId;
            _robotToTask[best.RobotId] = task.TaskId;

            TaskStateMachine.TryTransition(task, TaskState.Assigned, nowSeconds);
            TaskStateMachine.TryTransition(task, TaskState.ToPickup, nowSeconds);

            // 分配完成才下发目标。下发与状态迁移必须成对，否则会出现
            // 「任务说在去上货，但车没动」或反过来的不一致。
            _fleet.SetGoal(best.RobotId, pickup.Cell);
        }
    }

    private void AdvanceTask(
        SortingTask task,
        IReadOnlyList<AgvSnapshot> snapshots,
        double deltaSeconds,
        double nowSeconds)
    {
        if (task.AssignedRobotId is not { } robotId)
        {
            return;
        }

        AgvSnapshot? snapshot = snapshots.FirstOrDefault(s => s.RobotId == robotId);
        if (snapshot is not { } robot)
        {
            // 机器人消失（被移除）：任务必须失败而不是永远挂着。
            Fail(task, nowSeconds);
            return;
        }

        switch (task.State)
        {
            case TaskState.ToPickup:
                TryArriveAtStation(task, robot, task.PickupStationId, nowSeconds);
                break;

            case TaskState.Picking:
                if (TaskStateMachine.AdvanceDwell(task, deltaSeconds))
                {
                    // 装货完成 → 去卸货格口。
                    Station drop = RequireStation(task.DropStationId, StationKind.Drop);
                    TaskStateMachine.TryTransition(task, TaskState.ToDrop, nowSeconds);
                    _fleet.SetGoal(robotId, drop.Cell);
                }

                break;

            case TaskState.ToDrop:
                TryArriveAtStation(task, robot, task.DropStationId, nowSeconds);
                break;

            case TaskState.Dropping:
                if (TaskStateMachine.AdvanceDwell(task, deltaSeconds))
                {
                    // 评审口径：原地等 2 秒即判定卸货完成。
                    TaskTransition transition = TaskStateMachine.TryTransition(task, TaskState.Completed, nowSeconds);
                    if (transition.Accepted)
                    {
                        // 只有迁移被接受才计产能，且 Metrics 内部还有一层去重。
                        // 两道保险是刻意的：产能虚高在界面上看不出来，代价最大。
                        Metrics.RecordCompleted(task);
                        ReleaseRobot(task);
                    }
                }

                break;
        }
    }

    /// <summary>机器人到达指定站点格时开始的停留。</summary>
    private void TryArriveAtStation(SortingTask task, AgvSnapshot robot, string stationId, double nowSeconds)
    {
        Station station = RequireStation(stationId, _stations.FindById(stationId)!.Kind);

        if (robot.State != DispatchState.Arrived || robot.Cell != station.Cell)
        {
            return;
        }

        TaskStateMachine.TryBeginDwell(task, station, nowSeconds);
    }

    private void Fail(SortingTask task, double nowSeconds)
    {
        TaskTransition transition = TaskStateMachine.TryTransition(task, TaskState.Failed, nowSeconds);
        if (transition.Accepted)
        {
            Metrics.RecordFailed(task);
            ReleaseRobot(task);
        }
    }

    private void ReleaseRobot(SortingTask task)
    {
        if (task.AssignedRobotId is { } robotId)
        {
            _robotToTask.Remove(robotId);
        }
    }

    private Station RequireStation(string stationId, StationKind expectedKind)
    {
        Station? station = _stations.FindById(stationId);
        if (station is null)
        {
            throw new ArgumentException($"站点 {stationId} 不存在。", nameof(stationId));
        }

        if (station.Kind != expectedKind)
        {
            throw new ArgumentException($"站点 {stationId} 的类型是 {station.Kind}，期望 {expectedKind}。", nameof(stationId));
        }

        return station;
    }
}
