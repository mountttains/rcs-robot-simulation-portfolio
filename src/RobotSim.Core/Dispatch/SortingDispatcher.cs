using System.Collections.Frozen;
using System.Globalization;
using RobotSim.Core.Map;
using RobotSim.Core.Metrics;
using RobotSim.Core.Pathfinding;
using RobotSim.Core.Simulation;
using RobotSim.Core.Sites;
using RobotSim.Core.Tasks;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Dispatch;

/// <summary>
/// 任务超时阈值来源：调度器构造参数。硬编码会让不同场地无法调整，也不利于反向实验。
/// </summary>
/// <param name="MaxTasksPerRobot">单台机器人同时最多持有的任务数。一期为 1，即「做完一个再接下一个」。</param>
/// <param name="NoProgressTimeoutSeconds">
/// 无进展超时阈值，单位秒（**仿真时间**，不是墙钟）。null 或 <see cref="double.PositiveInfinity"/> 表示不启用。
/// <para>
/// **默认值属假设**：120 秒。依据是示例场地上单程约 10 格、3 m/s 上限，
/// 正常单段行驶不到 3 秒；120 秒约为单任务正常耗时（约 10 秒）的 12 倍，
/// 足以覆盖排队与让行，又不会让「被长期占用」的任务挂到观察窗口结束。
/// 该值未与评审确认，接入不同场地应按现场节拍调整。
/// </para>
/// </param>
/// <param name="StandbyCells">
/// 固定待命格列表。非空时回流优先选这些格；为空（null）时退回「最近充电位 → 最近等待区」。
/// <para>
/// **为什么改用固定待命格**：示例场地只有 1 个充电位、0 个等待区，
/// 「最近充电位」实际等于「全部回同一格」，多车回流会在那一个格口排队，
/// 回流耗时随车数线性膨胀——这正是 Returning 想解决的问题换了个位置复发。
/// 待命格可以用地图上的任意可通行格，不必是站点。
/// </para>
/// </param>
/// <param name="RelayAfterDrop">
/// 卸货完成后是否直接接下一单（跳过回流）。默认关闭。
/// <para>
/// **默认关闭是为了保住历史行为**：既有测试（尤其
/// <c>FullCycle_PassesThroughReturningBeforeCompleted</c>）把「必经过 Returning」钉成了契约，
/// 默认打开会让它们全部失败。需要「少跑空车」的演示路径显式开启。
/// </para>
/// <para>
/// 开启后只在**队列里确实有待分配任务**时接力；无活可接仍然回流，
/// 因此 <see cref="TaskState.Returning"/> 不是死状态，只是不再无条件经过。
/// </para>
/// </param>
/// <remarks>
/// 上料站是否可继续接纳机器人由站点自身的 <see cref="Station.ServiceCapacity"/> 决定。
/// 容量满时任务保持 <see cref="TaskState.Created"/>，不提前绑定机器人。
/// </remarks>
public sealed record DispatchOptions(
    int MaxTasksPerRobot = 1,
    double? NoProgressTimeoutSeconds = 120.0,
    IReadOnlyList<GridPosition>? StandbyCells = null,
    bool RelayAfterDrop = false,
    bool EnableIdleEvacuation = true,
    int IdleEvacuationDelayTicks = 100,
    int IdleEvacuationBufferRadiusCells = 12)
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
    private readonly ITaskAssignmentPolicy _assignmentPolicy;
    private readonly ITaskReturnPolicy _returnPolicy;
    private readonly ITaskPriorityPolicy _priorityPolicy;
    private readonly ITaskExecutionFailurePolicy _executionFailurePolicy;
    private readonly ITaskPreemptionPolicy _preemptionPolicy;
    private readonly ITaskExecutionCommandPort _executionPort;
    private readonly ITaskExecutionGoalReleasePort? _executionGoalReleasePort;
    private readonly ITaskExecutionParkingPort _parkingPort;
    private readonly List<SortingTask> _tasks = new();
    private readonly IReadOnlyList<SortingTask> _tasksView;
    private readonly TaskEventTrace _taskEvents = new();
    private readonly Dictionary<string, string> _robotToTask = new(StringComparer.Ordinal);
    private readonly Dictionary<string, GridPosition> _stationServiceCells =
        new(StringComparer.Ordinal);
    private readonly HashSet<GridPosition> _stationOccupiedCells = new();
    private readonly IReadOnlyDictionary<GridPosition, int>
        _pickupApproachPenalties;
    private readonly Dictionary<string, int> _robotPreemptionCounts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, double> _robotLastPreemptionSeconds = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _robotAssignmentCounts = new(StringComparer.Ordinal);
    private readonly HashSet<string> _emergencyHeldRobotIds = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IdleEvacuationState> _idleEvacuations =
        new(StringComparer.Ordinal);
    private int _idleEvacuationScheduledCount;
    private int _idleEvacuationAttemptCount;
    private int _idleEvacuationAcceptedCount;
    private string? _lastAssignedRobotId;
    private readonly FixedLaneExemptionPendingDispatchQueue?
        _fixedLaneExemptionPendingQueue;
    private readonly IFixedLaneExemptionPendingBindingTransaction?
        _fixedLaneExemptionPendingTransaction;
    private readonly FixedLaneExemptionPendingRouteResolver?
        _fixedLaneExemptionRouteResolver;
    private readonly TaskRouteDemandCommitmentRegistry?
        _taskRouteDemandCommitments;
    private readonly IPathPlanner? _commitmentPathPlanner;
    private readonly IReadOnlySet<(GridPosition From, GridPosition To)>?
        _commitmentForbiddenTransitions;
    private readonly Dictionary<string, FrozenTaskRoute>
        _frozenTaskRouteCells =
            new(StringComparer.Ordinal);

    // 待命格拷贝一份：调用方传入的列表可能被原地修改，
    // 而「跑了一半待命区悄悄变了」这类问题在现场极难定位。
    private readonly GridPosition[] _standbyCells;

    private long _nextTaskSequence;

    public SortingDispatcher(
        FleetSimulation fleet,
        GridMap map,
        StationMap stations,
        DispatchOptions? options = null,
        ITaskAssignmentPolicy? assignmentPolicy = null,
        ITaskExecutionCommandPort? executionPort = null,
        ITaskReturnPolicy? returnPolicy = null,
        ITaskPriorityPolicy? priorityPolicy = null,
        ITaskExecutionFailurePolicy? executionFailurePolicy = null,
        ITaskPreemptionPolicy? preemptionPolicy = null,
        FixedLaneExemptionPendingDispatchQueue?
            fixedLaneExemptionPendingQueue = null,
        IFixedLaneExemptionPendingBindingTransaction?
            fixedLaneExemptionPendingTransaction = null,
        FixedLaneExemptionPendingRouteResolver?
            fixedLaneExemptionRouteResolver = null,
        TaskRouteDemandCommitmentRegistry?
            taskRouteDemandCommitments = null,
        IPathPlanner? commitmentPathPlanner = null,
        IReadOnlySet<(GridPosition From, GridPosition To)>?
            commitmentForbiddenTransitions = null)
    {
        ArgumentNullException.ThrowIfNull(fleet);
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(stations);

        _tasksView = _tasks.AsReadOnly();
        _fixedLaneExemptionPendingQueue =
            fixedLaneExemptionPendingQueue;
        _fixedLaneExemptionPendingTransaction =
            fixedLaneExemptionPendingTransaction;
        _fixedLaneExemptionRouteResolver =
            fixedLaneExemptionRouteResolver;
        _taskRouteDemandCommitments =
            taskRouteDemandCommitments;
        _commitmentPathPlanner = commitmentPathPlanner;
        _commitmentForbiddenTransitions =
            commitmentForbiddenTransitions;
        _fleet = fleet;
        _map = map;
        _stations = stations;
        foreach (Station station in stations.Stations)
        {
            GridPosition serviceCell =
                StationServiceCell.Resolve(map, station);
            _stationServiceCells[station.Id] = serviceCell;
            _stationOccupiedCells.Add(station.Cell);
            _stationOccupiedCells.Add(serviceCell);
            foreach (GridPosition queueCell in
                     stations.GetQueueCells(station.Id))
            {
                _stationOccupiedCells.Add(queueCell);
            }
        }
        _pickupApproachPenalties =
            CreatePickupApproachPenalties(map, stations);
        _options = options ?? DispatchOptions.Default;
        _assignmentPolicy =
            TaskAssignmentPolicyFactory.Create(assignmentPolicy);
        _returnPolicy = TaskReturnPolicyFactory.Create(returnPolicy);
        _priorityPolicy =
            TaskPriorityPolicyFactory.Create(priorityPolicy);
        _executionFailurePolicy =
            TaskExecutionFailurePolicyFactory.Create(
                executionFailurePolicy);
        _preemptionPolicy =
            TaskPreemptionPolicyFactory.Create(preemptionPolicy);
        // 默认只为当前第一个调度位准备完整候选路径；其余机器人持有目标，
        // 在各自执行拍到来时由 EXEC 即时规划，避免同批候选被前序预约集体失效。
        // 确认路径通过 staging 提交，不在 TASK 阶段安装活动路径，保持原执行时序。
        _executionPort = executionPort ?? new ConfirmedPathTaskExecutionPort(
            new FleetTaskExecutionPort(
                fleet,
                TaskPathPreparationMode.None),
            new FleetTaskExecutionPathPreparationPort(
                fleet,
                TaskPathPreparationMode.LeadingRobotOnly));
        _executionGoalReleasePort =
            _executionPort as ITaskExecutionGoalReleasePort;
        _parkingPort =
            _executionPort as ITaskExecutionParkingPort
            ?? new FleetTaskExecutionPort(
                fleet,
                TaskPathPreparationMode.None);

        if (_options.MaxTasksPerRobot < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(options), _options.MaxTasksPerRobot, "单车任务上限必须至少为 1。");
        }

        // 允许 null 与 +∞（两者都表示「不启用超时」），但拒绝 NaN 与负数：
        // 负阈值会让每个任务在第一个 tick 就超时，属于配置错误而不是业务规则。
        if (_options.NoProgressTimeoutSeconds is { } timeout
            && (double.IsNaN(timeout) || timeout <= 0.0))
        {
            throw new ArgumentOutOfRangeException(nameof(options), timeout, "无进展超时阈值必须是正数或 +∞。");
        }

        if (_options.IdleEvacuationDelayTicks is < 0 or > 600)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                _options.IdleEvacuationDelayTicks,
                "空闲车离场等待必须在 0..600 tick 内。");
        }
        if (_options.IdleEvacuationBufferRadiusCells is < 1 or > 100)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                _options.IdleEvacuationBufferRadiusCells,
                "空闲车低冲突缓冲格半径必须在 1..100 内。");
        }

        _standbyCells = ValidateStandbyCells(_options.StandbyCells);
    }

    /// <summary>
    /// 校验待命格并去重。不可通行或重复配置直接拒绝。
    /// </summary>
    /// <remarks>
    /// **不静默跳过非法待命格**：静默跳过会让「配置打错一个字」表现为「回流行为莫名改变」——
    /// 少一个待命格时机器人只是更拥挤一点，界面上看不出任何异常。
    /// 重复格同理：两个机器人会被判定为可以去同一格，回流重新退化成排队。
    /// </remarks>
    private GridPosition[] ValidateStandbyCells(IReadOnlyList<GridPosition>? cells)
    {
        if (cells is not { Count: > 0 })
        {
            return Array.Empty<GridPosition>();
        }

        var unique = new HashSet<GridPosition>();
        var copy = new GridPosition[cells.Count];

        for (int i = 0; i < cells.Count; i++)
        {
            GridPosition cell = cells[i];

            if (!_map.IsWalkable(cell))
            {
                throw new ArgumentException($"待命格 {cell} 不可通行（越界或压在障碍上）。", nameof(cells));
            }

            if (!unique.Add(cell))
            {
                throw new ArgumentException($"待命格 {cell} 重复配置。", nameof(cells));
            }

            copy[i] = cell;
        }

        return copy;
    }

    /// <summary>产能统计器。由本类在任务进入终态时写入，保证「只计一次」。</summary>
    internal ThroughputMetrics Metrics { get; } = new();

    /// <summary>采集当前吞吐与周期摘要的只读快照。</summary>
    public ThroughputSnapshot CaptureThroughputSnapshot(
        double simulatedSeconds) =>
        Metrics.GetSnapshot(simulatedSeconds);

    /// <summary>采集可序列化的完整 TASK 所有者状态。</summary>
    public TaskRepositoryState CaptureTaskRepositoryState()
    {
        TaskRepositoryTaskState[] tasks = _tasks
            .Select(task =>
            {
                TaskMutableStateSnapshot state =
                    CaptureTaskMutableState(task);
                return new TaskRepositoryTaskState(
                    new SortingTaskSnapshot(
                        task.TaskId,
                        task.PickupStationId,
                        task.DropStationId,
                        task.State,
                        task.AssignedRobotId,
                        task.CreatedSeconds,
                        task.FinishedSeconds,
                        task.CycleSeconds,
                        task.Priority,
                        task.LastFailureCode,
                        task.LastFailureDetail,
                        task.LastExecutionFailureCode,
                        task.LastExecutionFailureDetail,
                        task.ExecutionReassignmentCount,
                        task.DropCompletedSeconds),
                    state.StartedSeconds,
                    state.RemainingDwellSeconds,
                    state.ReturnStationId,
                    state.ReturnCell,
                    state.ProgressSeconds,
                    state.LastSeenCell,
                    state.LastConsumedExecutionOutcomeSequence,
                    state.LastConsumedExecutionOutcomeRobotId,
                    state.LastHandledExecutionFailureRobotId,
                    state.LastHandledExecutionFailureSequence);
            })
            .ToArray();
        TaskEventTraceState taskEvents = _taskEvents.CaptureState();
        ThroughputMetricsState throughput = Metrics.CaptureState();
        return new TaskRepositoryState(
            Array.AsReadOnly(tasks),
            new TaskRepositoryEventWindow(
                taskEvents.Events,
                taskEvents.Sequence,
                taskEvents.DroppedEventCount),
            new TaskRepositoryThroughputState(
                throughput.CountedTaskIds,
                throughput.CycleSampleCount,
                throughput.CycleMeanSeconds,
                throughput.CompletedTasks,
                throughput.FailedTasks,
                throughput.CancelledTasks),
            Array.AsReadOnly(_robotToTask
                .OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => new TaskRepositoryRobotTaskBinding(
                    pair.Key,
                    pair.Value))
                .ToArray()),
            Array.AsReadOnly(_robotPreemptionCounts
                .OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => new TaskRepositoryRobotPreemptionCount(
                    pair.Key,
                    pair.Value))
                .ToArray()),
            Array.AsReadOnly(_robotLastPreemptionSeconds
                .OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => new TaskRepositoryRobotPreemptionTime(
                    pair.Key,
                    pair.Value))
                .ToArray()),
            PreemptionCount,
            _nextTaskSequence,
            Array.AsReadOnly(_emergencyHeldRobotIds
                .Order(StringComparer.Ordinal)
                .ToArray()),
            _lastAssignedRobotId,
            Array.AsReadOnly(_robotAssignmentCounts
                .OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair =>
                    new TaskRepositoryRobotAssignmentCount(
                        pair.Key,
                        pair.Value))
                .ToArray()));
    }

    /// <summary>向空 dispatcher 原子恢复持久任务仓库状态。</summary>
    public void RestoreTaskRepositoryState(
        TaskRepositoryState state,
        long tickCount,
        double simulatedSeconds)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (_tasks.Count != 0)
        {
            throw new InvalidOperationException(
                "任务仓库只能恢复到空 dispatcher。");
        }

        if (tickCount < 0
            || !double.IsFinite(simulatedSeconds)
            || simulatedSeconds < 0.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(tickCount),
                "任务仓库恢复 tick/仿真时间无效。");
        }

        HashSet<string> fleetRobots = _fleet
            .CaptureRobotIds()
            .ToHashSet(StringComparer.Ordinal);
        Dictionary<string, AgvSnapshot> fleetSnapshotByRobot =
            _fleet.GetSnapshot().Robots.ToDictionary(
                robot => robot.RobotId,
                StringComparer.Ordinal);
        var tasks = new List<SortingTask>(state.Tasks.Count);
        var taskById = new Dictionary<string, SortingTask>(
            StringComparer.Ordinal);
        var restoreGoals =
            new List<(SortingTask Task, string RobotId, GridPosition Goal)>();
        long maxTaskSequence = 0;
        foreach (TaskRepositoryTaskState taskState in state.Tasks)
        {
            ArgumentNullException.ThrowIfNull(taskState);
            SortingTaskSnapshot projection = taskState.Task;
            projection.Validate(
                simulatedSeconds,
                requireDropCompletionForReturning: true);
            RequireStation(
                projection.PickupStationId,
                StationKind.Pickup);
            RequireStation(
                projection.DropStationId,
                StationKind.Drop);
            if (projection.AssignedRobotId is { } robotId
                && !fleetRobots.Contains(robotId))
            {
                throw new ArgumentException(
                    $"任务 {projection.TaskId} 绑定了不存在的机器人 {robotId}。",
                    nameof(state));
            }

            (string? requiredRobotId, GridPosition? restoreGoal) =
                projection.State switch
                {
                    TaskState.Created
                        or TaskState.AwaitingReassignment
                        or TaskState.Completed
                        or TaskState.Failed
                        or TaskState.Cancelled =>
                            (null, null),
                    TaskState.ToPickup =>
                        (projection.AssignedRobotId,
                         _stationServiceCells[
                             projection.PickupStationId]),
                    TaskState.ToDrop =>
                        (projection.AssignedRobotId,
                         _stationServiceCells[
                             projection.DropStationId]),
                    TaskState.Returning =>
                        (projection.AssignedRobotId,
                         taskState.ReturnCell),
                    TaskState.Picking =>
                        ValidateRestoredDwell(
                            projection,
                            fleetSnapshotByRobot,
                            _stationServiceCells[projection.PickupStationId]),
                    TaskState.Dropping =>
                        ValidateRestoredDwell(
                            projection,
                            fleetSnapshotByRobot,
                            _stationServiceCells[projection.DropStationId]),
                    TaskState.Assigned =>
                            throw new ArgumentException(
                                $"任务 {projection.TaskId} 状态 {projection.State} " +
                                "是未完成阶段迁移的瞬态，不能仅从任务仓库恢复。",
                                nameof(state)),
                    _ => throw new ArgumentException(
                        $"任务 {projection.TaskId} 状态未知。",
                        nameof(state)),
                };
            if ((projection.State is
                    TaskState.ToPickup
                    or TaskState.ToDrop
                    or TaskState.Returning)
                && (requiredRobotId is null
                    || restoreGoal is null))
            {
                throw new ArgumentException(
                    $"任务 {projection.TaskId} 缺少可恢复目标或机器人绑定。",
                    nameof(state));
            }

            ValidateRestoredTaskMetadata(
                taskState,
                projection,
                tickCount,
                simulatedSeconds);
            if (!TaskRepositoryIdentity.TryParseTaskSequence(
                    projection.TaskId,
                    out long taskSequence))
            {
                throw new ArgumentException(
                    $"任务编号 {projection.TaskId} 不符合 Tnnnn 格式。",
                    nameof(state));
            }

            maxTaskSequence = Math.Max(
                maxTaskSequence,
                taskSequence);
            var task = new SortingTask(
                projection.TaskId,
                projection.PickupStationId,
                projection.DropStationId,
                projection.CreatedSeconds,
                projection.Priority)
            {
                State = projection.State,
                AssignedRobotId = projection.AssignedRobotId,
                StartedSeconds = taskState.StartedSeconds,
                FinishedSeconds = projection.FinishedSeconds,
                RemainingDwellSeconds =
                    taskState.RemainingDwellSeconds,
                ReturnStationId = taskState.ReturnStationId,
                ReturnCell = taskState.ReturnCell,
                ProgressSeconds = taskState.ProgressSeconds,
                LastSeenCell = taskState.LastSeenCell,
                LastConsumedExecutionOutcomeSequence =
                    taskState.LastConsumedExecutionOutcomeSequence,
                LastConsumedExecutionOutcomeRobotId =
                    taskState.LastConsumedExecutionOutcomeRobotId,
                LastFailureCode = projection.FailureCode,
                LastFailureDetail = projection.FailureDetail,
                LastExecutionFailureCode =
                    projection.ExecutionFailureCode,
                LastExecutionFailureDetail =
                    projection.ExecutionFailureDetail,
                LastHandledExecutionFailureRobotId =
                    taskState.LastHandledExecutionFailureRobotId,
                LastHandledExecutionFailureSequence =
                    taskState.LastHandledExecutionFailureSequence,
                DropCompletedSeconds = projection.DropCompletedSeconds,
                ExecutionReassignmentCount =
                    projection.ExecutionReassignmentCount,
            };
            if (!taskById.TryAdd(task.TaskId, task))
            {
                throw new ArgumentException(
                    "任务仓库包含重复任务编号。",
                    nameof(state));
            }

            tasks.Add(task);
            if (requiredRobotId is { } resumeRobotId
                && restoreGoal is { } resumeGoal)
            {
                restoreGoals.Add((
                    task,
                    resumeRobotId,
                    resumeGoal));
            }
        }

        if (state.NextTaskSequence < maxTaskSequence)
        {
            throw new ArgumentException(
                "任务仓库下一任务序号小于现有任务序号。",
                nameof(state));
        }

        var robotToTask = new Dictionary<string, string>(
            StringComparer.Ordinal);
        foreach (TaskRepositoryRobotTaskBinding binding in
                 state.RobotToTask)
        {
            if (!fleetRobots.Contains(binding.RobotId)
                || !taskById.ContainsKey(binding.TaskId)
                || !robotToTask.TryAdd(
                    binding.RobotId,
                    binding.TaskId))
            {
                throw new ArgumentException(
                    "任务仓库包含未知、重复或缺失任务的机器人绑定。",
                    nameof(state));
            }
        }

        foreach (SortingTask task in tasks)
        {
            bool hasBinding = task.AssignedRobotId is not null
                && robotToTask.TryGetValue(
                    task.AssignedRobotId,
                    out string? boundTaskId)
                && string.Equals(
                    boundTaskId,
                    task.TaskId,
                    StringComparison.Ordinal);
            bool shouldHaveBinding = task.AssignedRobotId is not null;
            if (hasBinding != shouldHaveBinding
                || !shouldHaveBinding
                    && robotToTask.Values.Contains(
                        task.TaskId,
                        StringComparer.Ordinal))
            {
                throw new ArgumentException(
                    "任务仓库机器人映射与任务绑定不一致。",
                    nameof(state));
            }
        }

        var preemptionCounts = new Dictionary<string, int>(
            StringComparer.Ordinal);
        foreach (TaskRepositoryRobotPreemptionCount count in
                 state.RobotPreemptionCounts)
        {
            if (!fleetRobots.Contains(count.RobotId)
                || count.Count < 0
                || !preemptionCounts.TryAdd(
                    count.RobotId,
                    count.Count))
            {
                throw new ArgumentException(
                    "任务仓库包含未知、重复或非法机器人抢占计数。",
                    nameof(state));
            }
        }

        var preemptionTimes = new Dictionary<string, double>(
            StringComparer.Ordinal);
        foreach (TaskRepositoryRobotPreemptionTime time in
                 state.RobotLastPreemptionTimes)
        {
            if (!fleetRobots.Contains(time.RobotId)
                || !double.IsFinite(time.SimulatedSeconds)
                || time.SimulatedSeconds < 0.0
                || time.SimulatedSeconds > simulatedSeconds + 1e-9
                || !preemptionTimes.TryAdd(
                    time.RobotId,
                    time.SimulatedSeconds))
            {
                throw new ArgumentException(
                    "任务仓库包含未知、重复或非法机器人抢占时刻。",
                    nameof(state));
            }
        }

        long totalPerRobotPreemptions =
            preemptionCounts.Values.Sum(value => (long)value);
        if (!preemptionCounts.Keys.ToHashSet(StringComparer.Ordinal)
                .SetEquals(preemptionTimes.Keys)
            || state.PreemptionCount < 0
            || state.PreemptionCount != int.MaxValue
                && totalPerRobotPreemptions > state.PreemptionCount)
        {
            throw new ArgumentException(
                "任务仓库机器人抢占计数与全局计数不一致。",
                nameof(state));
        }

        var emergencyHeldRobotIds = new HashSet<string>(
            StringComparer.Ordinal);
        foreach (string robotId in state.EmergencyHeldRobotIds)
        {
            if (!fleetRobots.Contains(robotId)
                || !emergencyHeldRobotIds.Add(robotId))
            {
                throw new ArgumentException(
                    "任务仓库包含未知或重复的急停保持机器人。",
                    nameof(state));
            }
        }

        if (state.LastAssignedRobotId is { } lastAssignedRobotId
            && (!IsValidDispatchIdentifier(lastAssignedRobotId)
                || !fleetRobots.Contains(lastAssignedRobotId)))
        {
            throw new ArgumentException(
                "任务仓库包含未知或非法公平派发游标。",
                nameof(state));
        }

        var assignmentCounts = new Dictionary<string, int>(
            StringComparer.Ordinal);
        foreach (TaskRepositoryRobotAssignmentCount count in
                 state.RobotAssignmentCounts)
        {
            if (!fleetRobots.Contains(count.RobotId)
                || count.Count < 0
                || !assignmentCounts.TryAdd(
                    count.RobotId,
                    count.Count))
            {
                throw new ArgumentException(
                    "任务仓库包含未知、重复或非法公平派单计数。",
                    nameof(state));
            }
        }

        TaskRepositoryEventWindow eventWindow = state.TaskEvents;
        var traceState = new TaskEventTraceState(
            eventWindow.Events
                ?? throw new ArgumentException(
                    "任务仓库事件数组缺失。",
                    nameof(state)),
            eventWindow.Sequence,
            eventWindow.DroppedEventCount);
        _taskEvents.ValidateState(traceState);
        foreach (TaskEvent taskEvent in traceState.Events)
        {
            if (!taskById.ContainsKey(taskEvent.TaskId)
                || taskEvent.TickCount > tickCount
                || taskEvent.SimulatedSeconds >
                    simulatedSeconds + 1e-9)
            {
                throw new ArgumentException(
                    "任务仓库事件引用了未知任务或未来时刻。",
                    nameof(state));
            }
        }

        TaskRepositoryThroughputState throughput = state.Throughput;
        var throughputState = new ThroughputMetricsState(
            throughput.CountedTaskIds
                ?? throw new ArgumentException(
                    "任务仓库产能样本缺失。",
                    nameof(state)),
            throughput.CycleSampleCount,
            throughput.CycleMeanSeconds,
            throughput.CompletedTasks,
            throughput.FailedTasks,
            throughput.CancelledTasks);
        ThroughputMetrics.ValidateState(throughputState);
        string[] expectedCountedTaskIds = tasks
            .Where(task => task.IsTerminal)
            .Select(task => task.TaskId)
            .Order(StringComparer.Ordinal)
            .ToArray();
        if (!expectedCountedTaskIds.SequenceEqual(
                throughputState.CountedTaskIds.Order(
                    StringComparer.Ordinal),
                StringComparer.Ordinal)
            || throughputState.CompletedTasks != tasks.Count(task =>
                task.State == TaskState.Completed)
            || throughputState.FailedTasks != tasks.Count(task =>
                task.State == TaskState.Failed)
            || throughputState.CancelledTasks != tasks.Count(task =>
                task.State == TaskState.Cancelled)
            || state.PreemptionCount < 0
            || state.NextTaskSequence < 0)
        {
            throw new ArgumentException(
                "任务仓库产能、抢占计数或任务序号与任务状态不一致。",
                nameof(state));
        }

        for (int index = 0; index < restoreGoals.Count; index++)
        {
            (SortingTask task, string robotId, GridPosition goal) =
                restoreGoals[index];
            if (task.State == TaskState.ToPickup)
            {
                restoreGoals[index] = (
                    task,
                    robotId,
                    GetPickupTarget(task, tasks));
            }
        }

        _fleet.RestoreTaskRepositoryClockAndGoals(
            tickCount,
            simulatedSeconds,
            restoreGoals
                .Where(goal => !emergencyHeldRobotIds.Contains(
                    goal.RobotId))
                .Select(goal => (goal.RobotId, goal.Goal))
                .ToArray());

        _tasks.AddRange(tasks);
        ReplaceDictionary(_robotToTask, robotToTask);
        ReplaceDictionary(
            _robotPreemptionCounts,
            preemptionCounts);
        ReplaceDictionary(
            _robotLastPreemptionSeconds,
            preemptionTimes);
        _emergencyHeldRobotIds.Clear();
        _emergencyHeldRobotIds.UnionWith(emergencyHeldRobotIds);
        _lastAssignedRobotId = state.LastAssignedRobotId;
        ReplaceDictionary(
            _robotAssignmentCounts,
            assignmentCounts);
        PreemptionCount = state.PreemptionCount;
        _nextTaskSequence = state.NextTaskSequence;
        _taskEvents.RestoreState(traceState);
        Metrics.RestoreState(throughputState);
    }

    private void ValidateRestoredTaskMetadata(
        TaskRepositoryTaskState taskState,
        SortingTaskSnapshot projection,
        long tickCount,
        double simulatedSeconds)
    {
        if (taskState.StartedSeconds is { } started
            && (!double.IsFinite(started)
                || started < projection.CreatedSeconds
                || started > simulatedSeconds + 1e-9)
            || !double.IsFinite(taskState.RemainingDwellSeconds)
            || taskState.RemainingDwellSeconds < 0.0
            || taskState.ReturnStationId is { } returnStationId
                && !IsValidDispatchIdentifier(returnStationId)
            || taskState.ReturnCell is { } returnCell
                && !_map.IsWalkable(returnCell)
            || !double.IsFinite(taskState.ProgressSeconds)
            || taskState.ProgressSeconds < projection.CreatedSeconds
            || taskState.ProgressSeconds > simulatedSeconds + 1e-9
            || taskState.LastSeenCell is { } lastSeen
                && !_map.IsWalkable(lastSeen)
            || taskState.LastConsumedExecutionOutcomeSequence < 0
            || (taskState.LastConsumedExecutionOutcomeRobotId is null)
                != (taskState.LastConsumedExecutionOutcomeSequence == 0)
            || taskState.LastConsumedExecutionOutcomeRobotId is { } consumedRobot
                && !IsValidDispatchIdentifier(consumedRobot)
            || taskState.LastHandledExecutionFailureSequence < 0
            || (taskState.LastHandledExecutionFailureRobotId is null)
                != (taskState.LastHandledExecutionFailureSequence == 0)
            || taskState.LastHandledExecutionFailureRobotId is { } handledRobot
                && !IsValidDispatchIdentifier(handledRobot)
            || projection.State == TaskState.Created
                && taskState.StartedSeconds is not null
            || RequiresStartedBeforeTerminal(projection.State)
                && taskState.StartedSeconds is null)
        {
            throw new ArgumentException(
                "任务仓库补充执行字段无效。",
                nameof(taskState));
        }
    }

    private static (
        string? RequiredRobotId,
        GridPosition? RestoreGoal) ValidateRestoredDwell(
            SortingTaskSnapshot projection,
            IReadOnlyDictionary<string, AgvSnapshot> robotSnapshots,
            GridPosition serviceCell)
    {
        if (projection.AssignedRobotId is not { } robotId
            || !robotSnapshots.TryGetValue(
                robotId,
                out AgvSnapshot snapshot)
            || snapshot.ValidCell is not { } currentCell
            || currentCell != serviceCell)
        {
            throw new ArgumentException(
                $"停留任务 {projection.TaskId} 的机器人不在站点服务格。",
                nameof(projection));
        }

        return (robotId, null);
    }

    private static bool RequiresStartedBeforeTerminal(
        TaskState state) =>
        state is TaskState.Assigned
            or TaskState.ToPickup
            or TaskState.Picking
            or TaskState.ToDrop
            or TaskState.Dropping
            or TaskState.Returning
            or TaskState.AwaitingReassignment
            or TaskState.Completed;

    /// <summary>有界任务事件轨迹。</summary>
    public IReadOnlyList<TaskEvent> GetTaskEvents() =>
        _taskEvents.Snapshot();

    /// <summary>有界事件轨迹因容量淘汰的事件数。</summary>
    public long DroppedTaskEventCount => _taskEvents.DroppedEventCount;

    /// <summary>当前任务分配策略。替换它可在不改状态机的情况下比较候选策略。</summary>
    internal ITaskAssignmentPolicy AssignmentPolicy => _assignmentPolicy;

    internal ITaskReturnPolicy ReturnPolicy => _returnPolicy;

    internal ITaskPriorityPolicy PriorityPolicy => _priorityPolicy;

    internal ITaskExecutionFailurePolicy ExecutionFailurePolicy =>
        _executionFailurePolicy;

    internal ITaskPreemptionPolicy PreemptionPolicy => _preemptionPolicy;

    /// <summary>当前五类 TASK 策略的稳定只读身份。</summary>
    public TaskPolicyProfile TaskPolicies =>
        new(
            TaskPolicyIdentity.Describe(_assignmentPolicy),
            TaskPolicyIdentity.Describe(_returnPolicy),
            TaskPolicyIdentity.Describe(_priorityPolicy),
            TaskPolicyIdentity.Describe(_preemptionPolicy),
            TaskPolicyIdentity.Describe(_executionFailurePolicy));

    /// <summary>全部任务，按创建顺序。</summary>
    public IReadOnlyList<SortingTask> Tasks => _tasksView;

    /// <summary>累计执行的任务抢占次数。</summary>
    public int PreemptionCount { get; private set; }

    public int IdleEvacuationScheduledCount =>
        _idleEvacuationScheduledCount;

    public int IdleEvacuationAttemptCount =>
        _idleEvacuationAttemptCount;

    public int IdleEvacuationAcceptedCount =>
        _idleEvacuationAcceptedCount;

    /// <summary>读取机器人当前分配任务的业务优先级；无任务时返回 0。</summary>
    public int GetAssignedTaskPriority(string robotId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        if (!_robotToTask.TryGetValue(robotId, out string? taskId))
        {
            return 0;
        }

        return _tasks.FirstOrDefault(task =>
            string.Equals(task.TaskId, taskId, StringComparison.Ordinal))?.Priority ?? 0;
    }

    /// <summary>指定机器人当前是否绑定一个任务。</summary>
    public bool HasAssignedTask(string robotId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        return _robotToTask.ContainsKey(robotId);
    }

    /// <summary>
    /// 创建一个分拣任务：从 <paramref name="pickupStationId"/> 取货送到 <paramref name="dropStationId"/>。
    /// </summary>
    /// <exception cref="ArgumentException">站点不存在，或两个站点类型不匹配。</exception>
    public SortingTask CreateTask(
        string pickupStationId,
        string dropStationId,
        double nowSeconds,
        int priority = 0)
    {
        if (!double.IsFinite(nowSeconds) || nowSeconds < 0.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(nowSeconds),
                nowSeconds,
                "创建时刻必须是非负有限数。");
        }

        Station pickup = RequireStation(pickupStationId, StationKind.Pickup);
        Station drop = RequireStation(dropStationId, StationKind.Drop);

        // 站点可达性在创建期就检查：让不可能完成的任务在**创建时**被拒绝，
        // 而不是等到机器人跑过去才发现。前者能给操作者明确反馈，后者只能看车白跑。
        if (!_stationServiceCells.TryGetValue(
                pickup.Id,
                out GridPosition pickupServiceCell))
        {
            throw new ArgumentException(
                $"上货站点 {pickup.Id} 没有可通行服务格。",
                nameof(pickupStationId));
        }

        if (!_stationServiceCells.TryGetValue(
                drop.Id,
                out GridPosition dropServiceCell))
        {
            throw new ArgumentException(
                $"卸货站点 {drop.Id} 没有可通行服务格。",
                nameof(dropStationId));
        }

        if (_nextTaskSequence == long.MaxValue)
        {
            throw new InvalidOperationException(
                "任务编号序列已达到可表示上限。");
        }

        _taskEvents.EnsureCanAppend();
        _nextTaskSequence++;
        var task = new SortingTask(
            TaskRepositoryIdentity.FormatTaskId(_nextTaskSequence),
            pickup.Id,
            drop.Id,
            nowSeconds,
            priority);
        _tasks.Add(task);
        _taskEvents.RecordCreated(task, _fleet.TickCount, nowSeconds);
        return task;
    }

    private void RefreshTaskRouteDemandCommitments(
        IReadOnlyList<AgvSnapshot> snapshots)
    {
        if (_taskRouteDemandCommitments is not { } registry)
        {
            return;
        }
        ArgumentNullException.ThrowIfNull(snapshots);
        SortingTask[] assigned = _tasks
            .Where(task =>
                !task.IsTerminal
                && task.AssignedRobotId is not null)
            .ToArray();
        var activeIds = assigned
            .Select(task => task.TaskId)
            .ToHashSet(StringComparer.Ordinal);
        foreach (string taskId in _frozenTaskRouteCells.Keys
                     .Where(id => !activeIds.Contains(id))
                     .ToArray())
        {
            _frozenTaskRouteCells.Remove(taskId);
        }
        var cells = new HashSet<GridPosition>();
        var snapshotsById = snapshots.ToDictionary(
            robot => robot.RobotId,
            StringComparer.Ordinal);
        foreach (SortingTask task in assigned)
        {
            if (!_frozenTaskRouteCells.TryGetValue(
                    task.TaskId,
                    out FrozenTaskRoute? route)
                || !snapshotsById.TryGetValue(
                    task.AssignedRobotId!,
                    out AgvSnapshot robot))
            {
                continue;
            }
            cells.UnionWith(RemainingTaskRouteCells(
                task,
                route,
                robot.ValidCell));
        }
        registry.Replace(
            cells,
            assigned.Length,
            _frozenTaskRouteCells.Count,
            assigned.All(task =>
                _frozenTaskRouteCells.ContainsKey(task.TaskId)),
            _fleet.TickCount + 1);
    }

    private void FreezeAssignedTaskRoute(
        SortingTask task,
        AgvSnapshot robot,
        GridPosition pickupTarget)
    {
        if (_taskRouteDemandCommitments is null
            || _commitmentPathPlanner is not { } planner
            || robot.ValidCell is not { } start)
        {
            return;
        }
        GridPosition drop =
            _stationServiceCells[task.DropStationId];
        PathResult approach = planner.Plan(
            new PathPlanningRequest(
                _map,
                start,
                pickupTarget,
                ForbiddenTransitions:
                    _commitmentForbiddenTransitions));
        PathResult delivery = planner.Plan(
            new PathPlanningRequest(
                _map,
                pickupTarget,
                drop,
                ForbiddenTransitions:
                    _commitmentForbiddenTransitions));
        if (!approach.Success || !delivery.Success)
        {
            return;
        }
        _frozenTaskRouteCells[task.TaskId] =
            new FrozenTaskRoute(
                approach.Cells,
                delivery.Cells);
    }

    private static IReadOnlyList<GridPosition> RemainingTaskRouteCells(
        SortingTask task,
        FrozenTaskRoute route,
        GridPosition? currentCell)
    {
        if (task.State == TaskState.Returning
            || task.State == TaskState.Dropping)
        {
            return currentCell is { } parked
                ? new[] { parked }
                : Array.Empty<GridPosition>();
        }
        bool delivered =
            task.State is TaskState.ToDrop;
        IReadOnlyList<GridPosition> selected =
            delivered ? route.Delivery : route.Approach;
        int start = currentCell is { } current
            ? IndexOf(selected, current)
            : -1;
        if (start < 0)
        {
            return delivered
                ? selected
                : route.Approach
                    .Concat(route.Delivery)
                    .ToArray();
        }
        return delivered
            ? selected.Skip(start).ToArray()
            : selected.Skip(start)
                .Concat(route.Delivery.Skip(1))
                .ToArray();
    }

    private static int IndexOf(
        IReadOnlyList<GridPosition> cells,
        GridPosition target)
    {
        for (int index = 0; index < cells.Count; index++)
        {
            if (cells[index] == target)
            {
                return index;
            }
        }
        return -1;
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
        if (!double.IsFinite(deltaSeconds) || deltaSeconds < 0.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(deltaSeconds),
                deltaSeconds,
                "推进步长必须是非负有限数。");
        }

        if (!double.IsFinite(nowSeconds) || nowSeconds < 0.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(nowSeconds),
                nowSeconds,
                "当前时刻必须是非负有限数。");
        }

        RefreshTaskRouteDemandCommitments(snapshots);

        if (_executionPort is ITaskExecutionBatchCommandPort batchPort)
        {
            DispatchStepStateSnapshot stateSnapshot =
                CaptureDispatchStepState();
            try
            {
                batchPort.BeginBatch();
                StepCore(snapshots, deltaSeconds, nowSeconds);
                ValidatePendingBatchTaskBindings(batchPort);
                batchPort.CommitBatch();
            }
            catch (Exception failure)
            {
                Exception? abortFailure = null;
                try
                {
                    batchPort.AbortBatch();
                }
                catch (Exception ex)
                {
                    abortFailure = ex;
                }

                try
                {
                    RestoreDispatchStepState(stateSnapshot);
                }
                catch (Exception rollbackFailure)
                {
                    var failures = new List<Exception>
                    {
                        failure,
                        rollbackFailure,
                    };
                    if (abortFailure is not null)
                    {
                        failures.Add(abortFailure);
                    }

                    throw new AggregateException(
                        "TASK 批次提交失败且状态回滚失败。",
                        failures);
                }

                if (abortFailure is not null)
                {
                    throw new AggregateException(
                        "TASK 批次提交失败且批次清理失败。",
                        failure,
                        abortFailure);
                }

                throw;
            }

            return;
        }

        StepCore(snapshots, deltaSeconds, nowSeconds);
    }

    private void ValidatePendingBatchTaskBindings(
        ITaskExecutionBatchCommandPort batchPort)
    {
        IReadOnlyList<TaskExecutionHandoff>? pending =
            batchPort.GetPendingHandoffs();
        if (pending is null)
        {
            throw new InvalidOperationException(
                "批量执行端口返回了 null pending handoff。");
        }

        foreach (TaskExecutionHandoff handoff in pending)
        {
            ArgumentNullException.ThrowIfNull(handoff);
            SortingTask? task = _tasks.FirstOrDefault(candidate =>
                string.Equals(
                    candidate.TaskId,
                    handoff.TaskId,
                    StringComparison.Ordinal));
            bool valid = false;
            if (task is not null)
            {
                valid = handoff.Phase switch
                {
                    TaskExecutionPhase.Park =>
                        task.AssignedRobotId is null &&
                        (task.State is
                            TaskState.AwaitingReassignment or
                            TaskState.Completed or
                            TaskState.Failed or
                            TaskState.Cancelled),
                    TaskExecutionPhase.ToPickup =>
                        string.Equals(
                            task.AssignedRobotId,
                            handoff.RobotId,
                            StringComparison.Ordinal) &&
                        task.State is TaskState.ToPickup or TaskState.Picking,
                    TaskExecutionPhase.ToDrop =>
                        string.Equals(
                            task.AssignedRobotId,
                            handoff.RobotId,
                            StringComparison.Ordinal) &&
                        task.State is TaskState.ToDrop or TaskState.Dropping,
                    TaskExecutionPhase.Return =>
                        string.Equals(
                            task.AssignedRobotId,
                            handoff.RobotId,
                            StringComparison.Ordinal) &&
                            task.State == TaskState.Returning ||
                        task.State == TaskState.Completed &&
                            task.AssignedRobotId is null,
                    _ => false,
                };
            }

            if (!valid)
            {
                throw new InvalidOperationException(
                    "BATCH_TASK_BINDING_CHANGED: " +
                    $"任务 {handoff.TaskId} 在批量 handoff 提交前与机器人 " +
                    $"{handoff.RobotId} 的绑定或阶段不一致。");
            }
        }
    }

    private DispatchStepStateSnapshot CaptureDispatchStepState() =>
        new(
            _tasks
                .Select(CaptureTaskMutableState)
                .ToArray(),
            new Dictionary<string, string>(
                _robotToTask,
                StringComparer.Ordinal),
            new Dictionary<string, int>(
                _robotPreemptionCounts,
                StringComparer.Ordinal),
            new Dictionary<string, double>(
                _robotLastPreemptionSeconds,
                StringComparer.Ordinal),
            new Dictionary<string, int>(
                _robotAssignmentCounts,
                StringComparer.Ordinal),
            _lastAssignedRobotId,
            PreemptionCount,
            _nextTaskSequence,
            _taskEvents.CaptureState(),
            Metrics.CaptureState());

    private void RestoreDispatchStepState(
        DispatchStepStateSnapshot snapshot)
    {
        ValidateDispatchStepState(snapshot);
        if (_tasks.Count != snapshot.Tasks.Length)
        {
            throw new InvalidOperationException(
                "TASK 批次回滚时任务数量已变化。");
        }

        for (int index = 0; index < snapshot.Tasks.Length; index++)
        {
            TaskMutableStateSnapshot taskState = snapshot.Tasks[index];
            SortingTask task = _tasks[index];
            if (!ReferenceEquals(task, taskState.Task))
            {
                throw new InvalidOperationException(
                    "TASK 批次回滚时任务对象顺序已变化。");
            }

            RestoreTaskMutableState(task, taskState);
        }

        ReplaceDictionary(_robotToTask, snapshot.RobotToTask);
        ReplaceDictionary(
            _robotPreemptionCounts,
            snapshot.RobotPreemptionCounts);
        ReplaceDictionary(
            _robotLastPreemptionSeconds,
            snapshot.RobotLastPreemptionSeconds);
        ReplaceDictionary(
            _robotAssignmentCounts,
            snapshot.RobotAssignmentCounts);
        _lastAssignedRobotId = snapshot.LastAssignedRobotId;
        PreemptionCount = snapshot.PreemptionCount;
        _nextTaskSequence = snapshot.NextTaskSequence;
        _taskEvents.RestoreState(snapshot.TaskEvents);
        Metrics.RestoreState(snapshot.Metrics);
    }

    private static TaskMutableStateSnapshot CaptureTaskMutableState(
        SortingTask task) =>
        new(
            task,
            task.State,
            task.AssignedRobotId,
            task.StartedSeconds,
            task.FinishedSeconds,
            task.RemainingDwellSeconds,
            task.ReturnStationId,
            task.ReturnCell,
            task.ProgressSeconds,
            task.LastSeenCell,
            task.LastConsumedExecutionOutcomeSequence,
            task.LastConsumedExecutionOutcomeRobotId,
            task.LastFailureCode,
            task.LastFailureDetail,
            task.LastExecutionFailureCode,
            task.LastExecutionFailureDetail,
            task.LastHandledExecutionFailureRobotId,
            task.LastHandledExecutionFailureSequence,
            task.DropCompletedSeconds,
            task.ExecutionReassignmentCount);

    private static void RestoreTaskMutableState(
        SortingTask task,
        TaskMutableStateSnapshot taskState)
    {
        task.State = taskState.State;
        task.AssignedRobotId = taskState.AssignedRobotId;
        task.StartedSeconds = taskState.StartedSeconds;
        task.FinishedSeconds = taskState.FinishedSeconds;
        task.RemainingDwellSeconds = taskState.RemainingDwellSeconds;
        task.ReturnStationId = taskState.ReturnStationId;
        task.ReturnCell = taskState.ReturnCell;
        task.ProgressSeconds = taskState.ProgressSeconds;
        task.LastSeenCell = taskState.LastSeenCell;
        task.LastConsumedExecutionOutcomeSequence =
            taskState.LastConsumedExecutionOutcomeSequence;
        task.LastConsumedExecutionOutcomeRobotId =
            taskState.LastConsumedExecutionOutcomeRobotId;
        task.LastFailureCode = taskState.LastFailureCode;
        task.LastFailureDetail = taskState.LastFailureDetail;
        task.LastExecutionFailureCode =
            taskState.LastExecutionFailureCode;
        task.LastExecutionFailureDetail =
            taskState.LastExecutionFailureDetail;
        task.LastHandledExecutionFailureRobotId =
            taskState.LastHandledExecutionFailureRobotId;
        task.LastHandledExecutionFailureSequence =
            taskState.LastHandledExecutionFailureSequence;
        task.DropCompletedSeconds = taskState.DropCompletedSeconds;
        task.ExecutionReassignmentCount =
            taskState.ExecutionReassignmentCount;
    }

    private static T InvokeGuardedTaskPolicy<T>(
        IReadOnlyList<SortingTask> guardedTasks,
        Func<T> invoke)
    {
        ArgumentNullException.ThrowIfNull(guardedTasks);
        ArgumentNullException.ThrowIfNull(invoke);
        TaskMutableStateSnapshot[] snapshots =
            guardedTasks.Select(CaptureTaskMutableState).ToArray();

        T result;
        try
        {
            result = invoke();
        }
        catch
        {
            RestoreTaskPolicySnapshot(guardedTasks, snapshots);
            throw;
        }

        for (int index = 0; index < guardedTasks.Count; index++)
        {
            if (!snapshots[index].Equals(
                    CaptureTaskMutableState(guardedTasks[index])))
            {
                RestoreTaskPolicySnapshot(guardedTasks, snapshots);
                throw new InvalidOperationException(
                    $"TASK 策略修改了只读任务 {guardedTasks[index].TaskId}。");
            }
        }

        return result;
    }

    private static void RestoreTaskPolicySnapshot(
        IReadOnlyList<SortingTask> tasks,
        IReadOnlyList<TaskMutableStateSnapshot> snapshots)
    {
        for (int index = 0; index < tasks.Count; index++)
        {
            RestoreTaskMutableState(tasks[index], snapshots[index]);
        }
    }

    private void ValidateDispatchStepState(
        DispatchStepStateSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (snapshot.Tasks is null ||
            _tasks.Count != snapshot.Tasks.Length)
        {
            throw new InvalidOperationException(
                "TASK 批次回滚时任务数量已变化。");
        }

        for (int index = 0; index < snapshot.Tasks.Length; index++)
        {
            TaskMutableStateSnapshot taskState = snapshot.Tasks[index];
            if (!ReferenceEquals(_tasks[index], taskState.Task))
            {
                throw new InvalidOperationException(
                    "TASK 批次回滚时任务对象顺序已变化。");
            }

            if (!Enum.IsDefined(taskState.State)
                || taskState.AssignedRobotId is { } assignedRobotId &&
                    (string.IsNullOrWhiteSpace(assignedRobotId) ||
                     assignedRobotId.Length > 128 ||
                     assignedRobotId.Any(char.IsControl))
                || taskState.StartedSeconds is { } started &&
                    (!double.IsFinite(started) || started < 0.0)
                || taskState.FinishedSeconds is { } finished &&
                    (!double.IsFinite(finished) || finished < 0.0)
                || !double.IsFinite(taskState.RemainingDwellSeconds)
                || taskState.RemainingDwellSeconds < 0.0
                || taskState.ReturnStationId is { } returnStationId &&
                    (string.IsNullOrWhiteSpace(returnStationId) ||
                     returnStationId.Length > 128 ||
                     returnStationId.Any(char.IsControl))
                || taskState.ReturnCell is { } returnCell &&
                    (returnCell.Row < 0 || returnCell.Column < 0)
                || !double.IsFinite(taskState.ProgressSeconds)
                || taskState.ProgressSeconds < 0.0
                || taskState.LastSeenCell is { } seenCell &&
                    (seenCell.Row < 0 || seenCell.Column < 0)
                || taskState.LastConsumedExecutionOutcomeSequence < 0
                || taskState.LastConsumedExecutionOutcomeRobotId
                    is { } consumedRobotId &&
                    (string.IsNullOrWhiteSpace(consumedRobotId) ||
                     consumedRobotId.Length > 128 ||
                     consumedRobotId.Any(char.IsControl))
                || (taskState.LastConsumedExecutionOutcomeRobotId is null) !=
                    (taskState.LastConsumedExecutionOutcomeSequence == 0)
                || !TaskEventTrace.IsValidCode(taskState.LastFailureCode)
                || !TaskEventTrace.IsValidDetail(taskState.LastFailureDetail)
                || !TaskEventTrace.IsValidCode(
                    taskState.LastExecutionFailureCode)
                || !TaskEventTrace.IsValidDetail(
                    taskState.LastExecutionFailureDetail)
                || taskState.LastHandledExecutionFailureRobotId
                    is { } handledRobotId &&
                    (string.IsNullOrWhiteSpace(handledRobotId) ||
                     handledRobotId.Length > 128 ||
                     handledRobotId.Any(char.IsControl))
                || taskState.LastHandledExecutionFailureSequence < 0
                || (taskState.LastHandledExecutionFailureRobotId is null) !=
                    (taskState.LastHandledExecutionFailureSequence == 0)
                || taskState.DropCompletedSeconds is { } dropCompleted &&
                    (!double.IsFinite(dropCompleted) ||
                     dropCompleted < 0.0)
                || taskState.ExecutionReassignmentCount < 0)
            {
                throw new ArgumentException(
                    "TASK 批次回滚快照包含无效任务字段。",
                    nameof(snapshot));
            }
        }

        if (snapshot.RobotToTask is null
            || snapshot.RobotPreemptionCounts is null
            || snapshot.RobotLastPreemptionSeconds is null
            || snapshot.RobotAssignmentCounts is null
            || snapshot.LastAssignedRobotId is { } lastAssignedRobotId
                && !IsValidDispatchIdentifier(lastAssignedRobotId)
            || snapshot.PreemptionCount < 0
            || snapshot.NextTaskSequence < 0
            || snapshot.RobotToTask.Any(pair =>
                !IsValidDispatchIdentifier(pair.Key) ||
                !IsValidDispatchIdentifier(pair.Value))
            || snapshot.RobotPreemptionCounts.Any(pair =>
                !IsValidDispatchIdentifier(pair.Key) ||
                pair.Value < 0)
            || snapshot.RobotLastPreemptionSeconds.Any(pair =>
                !IsValidDispatchIdentifier(pair.Key) ||
                !double.IsFinite(pair.Value) ||
                pair.Value < 0.0)
            || snapshot.RobotAssignmentCounts.Any(pair =>
                !IsValidDispatchIdentifier(pair.Key) ||
                pair.Value < 0))
        {
            throw new ArgumentException(
                "TASK 批次回滚快照包含无效映射或计数。",
                nameof(snapshot));
        }

        _taskEvents.ValidateState(snapshot.TaskEvents);
        ThroughputMetrics.ValidateState(snapshot.Metrics);
    }

    private static bool IsValidDispatchIdentifier(string? value) =>
        !string.IsNullOrWhiteSpace(value) &&
        value.Length <= TaskEventTrace.MaxIdentifierCharacters &&
        value.All(character => !char.IsControl(character));

    private static void ReplaceDictionary<TValue>(
        Dictionary<string, TValue> target,
        IReadOnlyDictionary<string, TValue> source)
    {
        target.Clear();
        foreach ((string key, TValue value) in source)
        {
            target.Add(key, value);
        }
    }

    private void StepCore(
        IReadOnlyList<AgvSnapshot> snapshots,
        double deltaSeconds,
        double nowSeconds)
    {
        HandleExecutionFailures(snapshots, nowSeconds);
        TryApplyPreemption(snapshots, nowSeconds);
        AdvancePickupQueues(snapshots, nowSeconds);
        AdvanceDropQueues(snapshots, nowSeconds);
        AssignIdleRobots(snapshots, nowSeconds);
        AdvanceIdleEvacuations(snapshots);

        foreach (SortingTask task in _tasks)
        {
            if (task.IsTerminal)
            {
                continue;
            }

            if (task.AssignedRobotId is { } robotId &&
                _emergencyHeldRobotIds.Contains(robotId))
            {
                continue;
            }

            AdvanceTask(task, snapshots, deltaSeconds, nowSeconds);
        }
    }

    /// <summary>单车急停锁定。锁定期间不重新分配、不推进该车任务。</summary>
    public void HoldRobotForEmergency(string robotId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        _emergencyHeldRobotIds.Add(robotId);
    }

    /// <summary>
    /// 解除单车急停锁定；若该车仍有未完成任务，重新下发当前阶段目标。
    /// </summary>
    public bool TryReleaseRobotEmergencyHold(
        string robotId,
        out string? failureReason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        failureReason = null;
        if (!_emergencyHeldRobotIds.Remove(robotId) ||
            !_robotToTask.TryGetValue(robotId, out string? taskId))
        {
            return true;
        }

        SortingTask? task = _tasks.FirstOrDefault(
            candidate => string.Equals(
                candidate.TaskId,
                taskId,
                StringComparison.Ordinal));
        if (task is null || task.IsTerminal)
        {
            return true;
        }

        GridPosition target;
        TaskExecutionPhase phase;
        switch (task.State)
        {
            case TaskState.ToPickup:
                target = GetPickupTarget(task);
                phase = TaskExecutionPhase.ToPickup;
                break;

            case TaskState.ToDrop:
                target = GetStationServiceCell(
                    task.DropStationId,
                    StationKind.Drop);
                phase = TaskExecutionPhase.ToDrop;
                break;

            case TaskState.Returning when task.ReturnCell is { } returnCell:
                target = returnCell;
                phase = TaskExecutionPhase.Return;
                break;

            default:
                return true;
        }

        TaskExecutionHandoffResult handoff =
            Handoff(task, robotId, target, phase);
        if (handoff.IsAccepted)
        {
            return true;
        }

        _emergencyHeldRobotIds.Add(robotId);
        failureReason =
            $"恢复机器人 {robotId} 失败：{handoff.Code} · {handoff.Detail}";
        return false;
    }

    public void ClearRobotEmergencyHold(string robotId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        _emergencyHeldRobotIds.Remove(robotId);
    }

    private bool TryApplyPreemption(
        IReadOnlyList<AgvSnapshot> snapshots,
        double nowSeconds)
    {
        SortingTask[] activeTasks = _tasks
            .Where(task =>
                task.State == TaskState.ToPickup &&
                task.AssignedRobotId is not null)
            .OrderBy(task => task.Priority)
            .ThenBy(task => task.TaskId, StringComparer.Ordinal)
            .ToArray();
        SortingTask[] pendingTasks = _tasks
            .Where(task => task.State is
                TaskState.Created or
                TaskState.AwaitingReassignment)
            .OrderByDescending(task => task.Priority)
            .ThenBy(task => task.CreatedSeconds)
            .ThenBy(task => task.TaskId, StringComparer.Ordinal)
            .ToArray();
        if (activeTasks.Length == 0 || pendingTasks.Length == 0)
        {
            return false;
        }

        foreach (SortingTask active in activeTasks)
        {
            if (active.AssignedRobotId is { } assignedRobotId &&
                _emergencyHeldRobotIds.Contains(assignedRobotId))
            {
                continue;
            }

            AgvSnapshot? robot = snapshots
                .Where(snapshot => string.Equals(
                    snapshot.RobotId,
                    active.AssignedRobotId,
                    StringComparison.Ordinal) &&
                    snapshot.HasValidCell)
                .Select(snapshot => (AgvSnapshot?)snapshot)
                .FirstOrDefault();
            if (robot is null ||
                !TaskStateMachine.IsAllowed(
                    active.State,
                    TaskState.AwaitingReassignment))
            {
                continue;
            }

            AgvSnapshot robotSnapshot = robot.Value;
            foreach (SortingTask pending in pendingTasks)
            {
                TaskPreemptionDecision decision =
                    InvokeGuardedTaskPolicy(
                        new[] { active, pending },
                        () => _preemptionPolicy.Evaluate(
                            new TaskPreemptionRequest(
                                active,
                                pending,
                                nowSeconds,
                                _robotPreemptionCounts.GetValueOrDefault(
                                    robotSnapshot.RobotId),
                                _robotLastPreemptionSeconds.TryGetValue(
                                    robotSnapshot.RobotId,
                                    out double lastPreemption)
                                    ? lastPreemption
                                    : null)));
                if (!decision.IsInitialized)
                {
                    throw new InvalidOperationException(
                        "任务抢占策略返回了未显式构造的默认决策。");
                }

                TaskPreemptionDecisionValidation.ValidateCode(decision.Code);

                if (!decision.Allowed)
                {
                    continue;
                }

                _taskEvents.EnsureCanAppend();
                TaskExecutionHandoffResult handoff =
                    ParkForTaskRelease(robotSnapshot, active);
                if (!handoff.IsAccepted)
                {
                    continue;
                }

                TaskTransition transition = Transition(
                    active,
                    TaskState.AwaitingReassignment,
                    nowSeconds,
                    "TASK_PREEMPTED",
                    "任务被更高优先级待分配任务抢占。");
                if (!transition.Accepted)
                {
                    continue;
                }

                active.AssignedRobotId = null;
                _robotToTask.Remove(robotSnapshot.RobotId);
                _robotPreemptionCounts[robotSnapshot.RobotId] =
                    SaturatingIncrement(
                        _robotPreemptionCounts.GetValueOrDefault(
                            robotSnapshot.RobotId));
                _robotLastPreemptionSeconds[robotSnapshot.RobotId] = nowSeconds;
                PreemptionCount = SaturatingIncrement(PreemptionCount);
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 取消任务。已完成的不能取消。
    /// </summary>
    /// <remarks>
    /// <para>
    /// **必须把机器人从原任务里摘干净**：只改任务状态、只从 <c>_robotToTask</c> 移除是不够的。
    /// <see cref="FleetSimulation"/> 只认自己的 <c>plan.Goal</c>，不看任务状态；
    /// 若不清目标，被取消的那台车会继续朝上货站/卸货站跑完整段路，
    /// 表现为「任务已经取消了，车还在动」——操作者唯一的补救手段是再点一次地图改目标。
    /// </para>
    /// <para>
    /// 处置分两种，按「货有没有交付」划界：
    /// <list type="bullet">
    ///   <item>货**尚未**卸完（Created/Assigned/ToPickup/Picking/ToDrop/Dropping）：
    ///         任务作废，车就地驻车并释放任务占用，按空闲车等待重新分配。
    ///         不让它去待命点：待命点是「干完活之后」的归宿，半途取消的车去待命点
    ///         会被误读成它执行完了这一单。</item>
    ///   <item>已在**回流**（Returning）：货已交付，取消的只是回程。
    ///         此时让它继续回待命点是对的——这与超时路径对 Returning 的处置一致
    ///         （见 <c>OnTimeout</c>：回流超时也按完成收尾而不是判失败）。</item>
    /// </list>
    /// </para>
    /// </remarks>
    /// <param name="taskId">要取消的任务编号。</param>
    /// <param name="nowSeconds">当前仿真时刻。</param>
    /// <param name="snapshots">
    /// 本 tick 的舰队快照，用于把机器人就地驻车。
    /// **传 null 表示只取消任务、不动机器人**（既有测试与不关心车去向的调用方用）。
    /// 生产取消命令路径（`SortingScenario` → `SortingCommandService`）必须传，
    /// 否则会出现「任务取消了车还在跑」。
    /// </param>
    public bool CancelTask(string taskId, double nowSeconds, IReadOnlyList<AgvSnapshot>? snapshots = null)
    {
        if (!double.IsFinite(nowSeconds) || nowSeconds < 0.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(nowSeconds),
                nowSeconds,
                "取消时刻必须是非负有限数。");
        }

        SortingTask? task = _tasks.FirstOrDefault(t => t.TaskId == taskId);
        if (task is null || task.IsTerminal)
        {
            return false;
        }

        // 货已交付、只剩回程：取消只放弃回程，车本来就在往待命点走，不动它。
        bool alreadyDelivered = task.State == TaskState.Returning;

        if (!TaskStateMachine.IsAllowed(task.State, TaskState.Cancelled))
        {
            return false;
        }

        _taskEvents.EnsureCanAppend();

        // 先让执行层接受“就地驻车”，再把任务写入终态。
        // 若先行终态，TASK 会暂时声称已结束而机器人仍沿原目标继续跑。
        TaskExecutionHandoffResult handoff = TaskExecutionHandoffResult.Accepted;
        if (!alreadyDelivered && snapshots is not null && task.AssignedRobotId is { } robotId)
        {
            AgvSnapshot? assignedRobot = snapshots
                .Where(robot => string.Equals(
                    robot.RobotId,
                    robotId,
                    StringComparison.Ordinal))
                .Select(robot => (AgvSnapshot?)robot)
                .FirstOrDefault();
            if (assignedRobot is null)
            {
                return false;
            }

            if (assignedRobot.Value.ValidCell is not { } assignedCell)
            {
                return false;
            }

            // 就地驻车：目标设成当前所在格，下一 tick 即进入 Arrived，
            // 既不再移动，也能按空闲车被重新分配。
            handoff = Handoff(
                task,
                robotId,
                assignedCell,
                TaskExecutionPhase.Park);
        }

        if (!handoff.IsAccepted)
        {
            return false;
        }

        string cancellationCode = TaskEventTrace.NormalizeCode(
            "TASK_CANCELLED",
            nameof(task));
        string cancellationDetail = alreadyDelivered
            ? "取消回流，货物已交付。"
            : "任务取消，机器人就地驻车。";
        RequireTransition(
            task,
            TaskState.Cancelled,
            nowSeconds,
            cancellationCode,
            cancellationDetail);

        // Cancelled is a terminal failure fact used by runtime and WES views.
        // Persist the stable reason before releasing the robot or recording metrics,
        // so a later observation failure cannot leave a terminal task with no reason.
        task.LastFailureCode = cancellationCode;
        task.LastFailureDetail = cancellationDetail;
        ReleaseRobot(task);
        Metrics.RecordCancelled(task);
        return true;
    }

    /// <summary>处理已分配机器人的执行失败，并按注入策略决定任务处置。</summary>
    private void HandleExecutionFailures(
        IReadOnlyList<AgvSnapshot> snapshots,
        double nowSeconds)
    {
        foreach (SortingTask task in _tasks)
        {
            if (task.IsTerminal ||
                task.AssignedRobotId is not { } robotId)
            {
                continue;
            }

            if (_emergencyHeldRobotIds.Contains(robotId))
            {
                continue;
            }

            AgvSnapshot? candidate = snapshots
                .FirstOrDefault(robot =>
                    string.Equals(
                        robot.RobotId,
                        robotId,
                        StringComparison.Ordinal));
            if (candidate is not { } robot ||
                robot.ExecutionOutcome is not
                {
                    Kind: PathExecutionOutcomeKind.Failed,
                } failure ||
                (string.Equals(
                     task.LastHandledExecutionFailureRobotId,
                     robotId,
                     StringComparison.Ordinal) &&
                 failure.Sequence <= task.LastHandledExecutionFailureSequence))
            {
                continue;
            }

            TaskExecutionFailureDisposition disposition =
                InvokeGuardedTaskPolicy(
                    new[] { task },
                    () => _executionFailurePolicy.Decide(
                        new TaskExecutionFailureContext(
                            task,
                            robot,
                            failure)));
            if (!Enum.IsDefined(disposition))
            {
                throw new InvalidOperationException(
                    $"执行失败策略返回未定义处置：{(int)disposition}。");
            }

            if (disposition == TaskExecutionFailureDisposition.ReassignBeforePickup &&
                (task.State != TaskState.ToPickup ||
                 !TaskStateMachine.IsAllowed(
                     task.State,
                     TaskState.AwaitingReassignment)))
            {
                throw new InvalidOperationException(
                    $"执行失败策略对任务 {task.TaskId} 的 {task.State} 状态返回了仅适用于 " +
                    $"{TaskState.ToPickup} 的改派处置。");
            }

            if (disposition == TaskExecutionFailureDisposition.FailTask &&
                !TaskStateMachine.IsAllowed(task.State, TaskState.Failed))
            {
                throw new InvalidOperationException(
                    $"执行失败策略对任务 {task.TaskId} 的 {task.State} " +
                    $"状态返回了不可执行的 {TaskState.Failed} 处置。");
            }

            if (!TaskPolicyRequestValidation.IsIdentifier(robotId))
            {
                throw new InvalidOperationException(
                    $"任务 {task.TaskId} 的执行失败机器人编号无效，不能写入事件。");
            }

            string executionFailureCode = TaskEventTrace.NormalizeCode(
                failure.Code ?? "EXEC_FAILED",
                nameof(failure));
            string? executionFailureDetail =
                TaskEventTrace.NormalizeDetail(failure.Reason) ??
                executionFailureCode;
            TaskEventTrace.ValidateEventContext(
                task,
                _fleet.TickCount,
                nowSeconds);
            _taskEvents.EnsureCanAppend(2);
            TaskExecutionHandoffResult? releaseResult = null;
            if (disposition ==
                TaskExecutionFailureDisposition.ReassignBeforePickup)
            {
                releaseResult =
                    _executionGoalReleasePort?.ReleaseGoal(
                        task.TaskId,
                        robotId) ??
                    TaskExecutionHandoffResult.Rejected(
                        "TASK_REASSIGN_RELEASE_UNSUPPORTED",
                        "当前执行端口不支持释放旧机器人目标。");
                ValidateExecutionResult(releaseResult.Value);
                if (!releaseResult.Value.IsAccepted)
                {
                    TaskExecutionHandoffResult parked =
                        ParkForTaskRelease(robot, task);
                    if (!parked.IsAccepted)
                    {
                        continue;
                    }
                }
            }

            task.LastHandledExecutionFailureRobotId = robotId;
            task.LastHandledExecutionFailureSequence = failure.Sequence;
            task.LastExecutionFailureCode = executionFailureCode;
            task.LastExecutionFailureDetail = executionFailureDetail;
            _taskEvents.RecordExecutionFailure(
                task,
                robotId,
                _fleet.TickCount,
                nowSeconds,
                executionFailureCode,
                executionFailureDetail);
            switch (disposition)
            {
                case TaskExecutionFailureDisposition.WaitForTimeout:
                    break;

                case TaskExecutionFailureDisposition.FailTask:
                    RequireFail(
                        task,
                        nowSeconds,
                        executionFailureCode,
                        executionFailureDetail);
                    break;

                case TaskExecutionFailureDisposition.ReassignBeforePickup:
                    TaskExecutionHandoffResult released =
                        releaseResult!.Value;
                    if (!released.IsAccepted)
                    {
                        RequireFail(
                            task,
                            nowSeconds,
                            released.Code,
                            released.Detail);
                        break;
                    }

                    RequireTransition(
                        task,
                        TaskState.AwaitingReassignment,
                        nowSeconds,
                        executionFailureCode,
                        executionFailureDetail);
                    _robotToTask.Remove(robotId);
                    task.AssignedRobotId = null;
                    task.LastSeenCell = null;
                    task.ExecutionReassignmentCount =
                        SaturatingIncrement(
                            task.ExecutionReassignmentCount);

                    break;

                default:
                    throw new ArgumentOutOfRangeException(
                        nameof(disposition),
                        disposition,
                        "未知的执行失败处置。");
            }
        }
    }

    /// <summary>把空闲机器人与待分配任务配对。</summary>
    /// <remarks>
    /// 由注入的优先级策略逐项选出任务，再为每个任务挑空闲机器人。
    /// 默认优先级策略保持创建顺序（FIFO）的历史行为。
    /// 几何最近策略保留为通用默认；排序应用通过只读交通行程估算选择预计更早到达的车。
    /// </remarks>
    private void AssignIdleRobots(IReadOnlyList<AgvSnapshot> snapshots, double nowSeconds)
    {
        HashSet<string> pendingExemptionTaskIds =
            _fixedLaneExemptionPendingQueue?
                .CaptureDemands()
                .Select(demand => demand.TaskId)
                .ToHashSet(StringComparer.Ordinal)
            ?? new HashSet<string>(StringComparer.Ordinal);
        if (_fixedLaneExemptionPendingQueue is not null)
        {
            ReleaseFixedLaneExemptionBindings(
                snapshots,
                nowSeconds,
                pendingExemptionTaskIds);
        }
        List<SortingTask> pending = _tasks
            .Where(t => t.State is
                    TaskState.Created or
                    TaskState.AwaitingReassignment
                && !pendingExemptionTaskIds.Contains(t.TaskId))
            .ToList();

        if (pending.Count == 0
            && pendingExemptionTaskIds.Count == 0)
        {
            return;
        }

        // 可分配的机器人：空闲且当前没有任务在身。
        //
        // Arrived 也算可分配：机器人到达目标格后会**永久**停在 Arrived 直到下一次 SetGoal
        // （见 FleetSimulation.TryAdvanceDispatch），而本类释放任务时并不清目标。
        // 只认 Idle 会让「做完一个任务的车」再也接不到活——流水线只跑得动第一单。
        // 判据里排除了仍持有任务的车，所以 Arrived 一定是「已交付、无任务」的真实空闲。
        List<AgvSnapshot> idle = snapshots
            .Where(s => (s.State == DispatchState.Idle || s.State == DispatchState.Arrived)
                        && s.HasValidCell
                        && !_emergencyHeldRobotIds.Contains(s.RobotId)
                        && !_robotToTask.ContainsKey(s.RobotId))
            .OrderBy(s => s.RobotId, StringComparer.Ordinal)
            .ToList();

        Dictionary<string, int> activePickups = CountActivePickupAssignments();
        Dictionary<string, int> activeDrops = CountActiveDropReservations();
        if (idle.Count > 0
            && _fixedLaneExemptionPendingQueue is not null
            && _fixedLaneExemptionRouteResolver is not null)
        {
            AutoEnqueueExemptionDependentTasks(
                snapshots,
                idle,
                pendingExemptionTaskIds,
                activePickups,
                activeDrops);
            pending.RemoveAll(task =>
                pendingExemptionTaskIds.Contains(task.TaskId));
        }

        if (idle.Count == 0)
        {
            return;
        }

        DispatchFixedLaneExemptionDemands(
            idle,
            activePickups,
            activeDrops,
            nowSeconds);

        if (pending.Count == 0)
        {
            return;
        }

        while (pending.Count > 0)
        {
            if (idle.Count == 0)
            {
                break;
            }

            SortingTask[] eligible = pending
                .Where(task =>
                    HasPickupCapacity(task, activePickups) &&
                    HasDropCapacity(task, activeDrops))
                .ToArray();
            if (eligible.Length == 0)
            {
                break;
            }

            var request = new TaskPriorityRequest(
                Array.AsReadOnly(eligible),
                nowSeconds);
            SortingTask? task = InvokeGuardedTaskPolicy(
                eligible,
                () => _priorityPolicy.SelectNextTask(request));
            if (task is null)
            {
                throw new InvalidOperationException(
                    "任务优先级策略在存在候选任务时返回了 null。");
            }

            int priorityIndex = pending.IndexOf(task);
            if (priorityIndex < 0)
            {
                throw new InvalidOperationException(
                    $"任务优先级策略返回了不在候选集内的任务 {task.TaskId}。");
            }

            pending.RemoveAt(priorityIndex);

            Station pickup = RequireStation(task.PickupStationId, StationKind.Pickup);
            GridPosition pickupTarget = GetPickupTarget(
                task,
                snapshots: snapshots);
            WorldPosition target = _map.GetCellCenter(pickupTarget);
            var estimatedTravelSeconds =
                new Dictionary<string, double>(
                    idle.Count,
                    StringComparer.Ordinal);
            if (_assignmentPolicy is
                ITrafficAwareTaskAssignmentPolicy)
            {
                foreach (AgvSnapshot robot in idle)
                {
                    estimatedTravelSeconds[robot.RobotId] =
                        _fleet.EstimateTrafficAwareTravelSeconds(
                            robot.RobotId,
                            pickupTarget);
                }
            }

            string? selectedId = InvokeGuardedTaskPolicy(
                new[] { task },
                () => _assignmentPolicy.SelectRobot(
                    new TaskAssignmentRequest(
                        task,
                        target,
                        Array.AsReadOnly(idle.ToArray()))
                    {
                        LastAssignedRobotId = _lastAssignedRobotId,
                        AssignmentCounts = new Dictionary<string, int>(
                            _robotAssignmentCounts,
                            StringComparer.Ordinal),
                        EstimatedTravelSecondsByRobot =
                            estimatedTravelSeconds,
                    }));
            if (selectedId is null)
            {
                throw new InvalidOperationException(
                    "任务分配策略在存在空闲机器人时返回了 null。");
            }
            int selectedIndex = idle.FindIndex(
                s => string.Equals(s.RobotId, selectedId, StringComparison.Ordinal));
            if (selectedIndex < 0)
            {
                throw new InvalidOperationException(
                    $"任务分配策略返回了非空闲机器人 {selectedId}。");
            }

            AgvSnapshot best = idle[selectedIndex];
            FreezeAssignedTaskRoute(
                task,
                best,
                pickupTarget);
            RefreshTaskRouteDemandCommitments(snapshots);
            _taskEvents.EnsureCanAppend(3);
            idle.RemoveAll(s => s.RobotId == best.RobotId);

            TaskExecutionHandoffResult handoff =
                Handoff(
                    task,
                    best.RobotId,
                    pickupTarget,
                    TaskExecutionPhase.ToPickup);
            if (!handoff.IsAccepted)
            {
                RequireFail(task, nowSeconds, handoff.Code, handoff.Detail);
                continue;
            }

            ResetExecutionOutcomeHandling(task);
            task.AssignedRobotId = best.RobotId;
            _robotToTask[best.RobotId] = task.TaskId;
            _idleEvacuations.Remove(best.RobotId);

            _taskEvents.RecordAssigned(
                task,
                best.RobotId,
                _fleet.TickCount,
                nowSeconds);
            RequireTransition(task, TaskState.Assigned, nowSeconds);
            RequireTransition(task, TaskState.ToPickup, nowSeconds);
            activePickups[task.PickupStationId] =
                activePickups.GetValueOrDefault(task.PickupStationId) + 1;
            activeDrops[task.DropStationId] =
                activeDrops.GetValueOrDefault(task.DropStationId) + 1;
            _lastAssignedRobotId = best.RobotId;
            _robotAssignmentCounts[best.RobotId] =
                SaturatingIncrement(
                    _robotAssignmentCounts.GetValueOrDefault(
                        best.RobotId));
        }
    }

    private void ReleaseFixedLaneExemptionBindings(
        IReadOnlyList<AgvSnapshot> snapshots,
        double nowSeconds,
        HashSet<string> pendingExemptionTaskIds)
    {
        if (_fixedLaneExemptionPendingQueue is not { } queue)
        {
            return;
        }
        foreach ((string robotId, string taskId) in
                 _robotToTask.ToArray())
        {
            SortingTask? task = _tasks.FirstOrDefault(item =>
                string.Equals(
                    item.TaskId,
                    taskId,
                    StringComparison.Ordinal));
            if (task?.State != TaskState.ToPickup
                || !TaskStateMachine.IsAllowed(
                    task.State,
                    TaskState.AwaitingReassignment))
            {
                continue;
            }
            AgvSnapshot robot = snapshots.FirstOrDefault(item =>
                string.Equals(
                    item.RobotId,
                    robotId,
                    StringComparison.Ordinal));
            if (!robot.HasValidCell
                || !_fleet.TryTakeFixedLaneExemptionPending(
                    robotId,
                    out FixedLanePendingExemptionObservation? observation)
                || observation is null)
            {
                continue;
            }
            TaskExecutionHandoffResult parked =
                ParkForTaskRelease(robot, task);
            if (!parked.IsAccepted)
            {
                continue;
            }
            RequireTransition(
                task,
                TaskState.AwaitingReassignment,
                nowSeconds,
                "FIXED_LANE_EXEMPTION_PENDING_DISPATCH",
                observation.Reason);
            _robotToTask.Remove(robotId);
            task.AssignedRobotId = null;
            task.LastSeenCell = null;
            task.ExecutionReassignmentCount =
                SaturatingIncrement(task.ExecutionReassignmentCount);
            queue.Enqueue(new FixedLaneExemptionPendingDemand(
                task.TaskId,
                observation.TargetCell,
                _fleet.TickCount,
                observation.Route));
            pendingExemptionTaskIds.Add(task.TaskId);
        }
    }

    private void AutoEnqueueExemptionDependentTasks(
        IReadOnlyList<AgvSnapshot> snapshots,
        IReadOnlyList<AgvSnapshot> idle,
        HashSet<string> pendingExemptionTaskIds,
        Dictionary<string, int> activePickups,
        Dictionary<string, int> activeDrops)
    {
        if (_fixedLaneExemptionPendingQueue is not { } queue
            || _fixedLaneExemptionRouteResolver is not { } resolver)
        {
            return;
        }
        foreach (SortingTask task in _tasks.Where(item =>
                     item.State is
                         (TaskState.Created
                          or TaskState.AwaitingReassignment)
                     && item.AssignedRobotId is null
                     && !pendingExemptionTaskIds.Contains(item.TaskId)
                     && HasPickupCapacity(item, activePickups)
                     && HasDropCapacity(item, activeDrops)))
        {
            GridPosition pickupTarget = GetPickupTarget(
                task,
                snapshots: snapshots);
            var demand = new FixedLaneExemptionPendingDemand(
                task.TaskId,
                pickupTarget,
                _fleet.TickCount);
            bool exemptionOffersShorterRoute = idle.Any(robot =>
            {
                if (!robot.HasValidCell)
                {
                    return false;
                }
                int hardLength = resolver.GetHardRouteLength(
                    robot.Cell,
                    pickupTarget);
                IReadOnlyList<IReadOnlyList<GridPosition>> routes =
                    resolver.Resolve(
                        demand,
                        robot.RobotId,
                        robot.Cell);
                return hardLength < 0
                    ? routes.Count > 0
                    : routes.Count > 0
                        && routes.Min(route => route.Count) < hardLength;
            });
            if (!exemptionOffersShorterRoute)
            {
                continue;
            }
            queue.Enqueue(demand);
            pendingExemptionTaskIds.Add(task.TaskId);
        }
    }

    private void DispatchFixedLaneExemptionDemands(
        List<AgvSnapshot> idle,
        Dictionary<string, int> activePickups,
        Dictionary<string, int> activeDrops,
        double nowSeconds)
    {
        if (_fixedLaneExemptionPendingQueue is not { } queue
            || _fixedLaneExemptionPendingTransaction is not { } transaction)
        {
            return;
        }
        foreach (FixedLaneExemptionPendingDemand demand in
                 queue.CaptureDemands())
        {
            if (idle.Count == 0)
            {
                break;
            }
            SortingTask? task = _tasks.FirstOrDefault(item =>
                string.Equals(
                    item.TaskId,
                    demand.TaskId,
                    StringComparison.Ordinal));
            if (task is null
                || task.State is not (
                    TaskState.Created or
                    TaskState.AwaitingReassignment)
                || !HasPickupCapacity(task, activePickups)
                || !HasDropCapacity(task, activeDrops))
            {
                continue;
            }

            string[] candidateRobotIds = idle
                .Select(robot => robot.RobotId)
                .ToArray();
            if (!queue.TryDispatch(
                    demand.TaskId,
                    candidateRobotIds,
                    _fleet.TickCount,
                    transaction,
                    out FixedLaneExemptionPendingDispatchReceipt? receipt)
                || receipt is null)
            {
                continue;
            }
            int selectedIndex = idle.FindIndex(robot =>
                string.Equals(
                    robot.RobotId,
                    receipt.RobotId,
                    StringComparison.Ordinal));
            if (selectedIndex < 0)
            {
                throw new InvalidOperationException(
                    "豁免绑定事务返回了不在空闲候选集合内的机器人。");
            }
            idle.RemoveAt(selectedIndex);
            _taskEvents.EnsureCanAppend(3);
            ResetExecutionOutcomeHandling(task);
            task.AssignedRobotId = receipt.RobotId;
            _robotToTask[receipt.RobotId] = task.TaskId;
            _idleEvacuations.Remove(receipt.RobotId);
            _taskEvents.RecordAssigned(
                task,
                receipt.RobotId,
                _fleet.TickCount,
                nowSeconds);
            RequireTransition(task, TaskState.Assigned, nowSeconds);
            RequireTransition(task, TaskState.ToPickup, nowSeconds);
            activePickups[task.PickupStationId] =
                activePickups.GetValueOrDefault(task.PickupStationId) + 1;
            activeDrops[task.DropStationId] =
                activeDrops.GetValueOrDefault(task.DropStationId) + 1;
            _lastAssignedRobotId = receipt.RobotId;
            _robotAssignmentCounts[receipt.RobotId] =
                SaturatingIncrement(
                    _robotAssignmentCounts.GetValueOrDefault(
                        receipt.RobotId));
        }
    }

    /// <summary>统计每个上料站当前已绑定、尚未完成取货的任务数。</summary>
    private Dictionary<string, int> CountActivePickupAssignments()
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (SortingTask task in _tasks)
        {
            if (task.AssignedRobotId is null ||
                task.State is not (TaskState.ToPickup or TaskState.Picking))
            {
                continue;
            }

            counts[task.PickupStationId] =
                counts.GetValueOrDefault(task.PickupStationId) + 1;
        }

        return counts;
    }

    private bool HasPickupCapacity(
        SortingTask task,
        IReadOnlyDictionary<string, int> activePickups)
    {
        Station pickup = RequireStation(task.PickupStationId, StationKind.Pickup);
        return activePickups.GetValueOrDefault(task.PickupStationId) <
            pickup.ServiceCapacity;
    }

    /// <summary>
    /// 统计已经承诺给同一格口、但尚未完成卸货的任务数。
    /// </summary>
    /// <remarks>
    /// 这里统计的是业务预占，不等于车辆已经到达格口。取货前就预占目标格口，
    /// 可以避免多台车完成取货后才同时发现格口容量不足，再把问题推入道路等待。
    /// </remarks>
    private Dictionary<string, int> CountActiveDropReservations()
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (SortingTask task in _tasks)
        {
            if (!ReservesDropCapacity(task))
            {
                continue;
            }

            counts[task.DropStationId] =
                counts.GetValueOrDefault(task.DropStationId) + 1;
        }

        return counts;
    }

    private static bool ReservesDropCapacity(SortingTask task) =>
        task.State is
            TaskState.Assigned or
            TaskState.ToPickup or
            TaskState.Picking or
            TaskState.ToDrop or
            TaskState.Dropping or
            TaskState.AwaitingReassignment;

    private bool HasDropCapacity(
        SortingTask task,
        IReadOnlyDictionary<string, int> activeDrops)
    {
        Station drop = RequireStation(task.DropStationId, StationKind.Drop);
        int otherReservations =
            activeDrops.GetValueOrDefault(task.DropStationId) -
            (ReservesDropCapacity(task) ? 1 : 0);
        return Math.Max(0, otherReservations) <
            drop.ServiceCapacity;
    }

    /// <summary>按服务格、队列近端到远端的顺序返回站点可用槽位。</summary>
    private IReadOnlyList<GridPosition> GetStationSlots(
        Station station,
        StationKind kind)
    {
        var slots = new List<GridPosition>(
            1 + _stations.GetQueueCells(station.Id).Count)
        {
            GetStationServiceCell(station.Id, kind),
        };
        slots.AddRange(_stations.GetQueueCells(station.Id));
        return slots;
    }

    private IReadOnlyList<GridPosition> GetPickupSlots(Station station) =>
        GetStationSlots(station, StationKind.Pickup);

    /// <summary>计算任务应前往的上料站槽位。</summary>
    private GridPosition GetPickupTarget(
        SortingTask task,
        IReadOnlyList<SortingTask>? taskSource = null,
        IReadOnlyList<AgvSnapshot>? snapshots = null)
    {
        Station station = RequireStation(
            task.PickupStationId,
            StationKind.Pickup);
        IReadOnlyList<SortingTask> source = taskSource ?? _tasks;
        List<SortingTask> active = OrderActivePickupTasks(
            station,
            source,
            snapshots);

        int index = active.IndexOf(task);
        if (index < 0)
        {
            active.Add(task);
            index = active.Count - 1;
        }

        IReadOnlyList<GridPosition> slots = GetPickupSlots(station);
        if (index >= slots.Count)
        {
            throw new InvalidOperationException(
                $"上料站 {station.Id} 的活动任务数超过服务格与队列格容量。");
        }

        return slots[index];
    }

    /// <summary>计算任务应前往的卸货服务格或队列格。</summary>
    private GridPosition GetDropTarget(
        SortingTask task,
        IReadOnlyList<SortingTask>? taskSource = null,
        IReadOnlyList<AgvSnapshot>? snapshots = null)
    {
        Station station = RequireStation(
            task.DropStationId,
            StationKind.Drop);
        IReadOnlyList<SortingTask> source = taskSource ?? _tasks;
        List<SortingTask> active = OrderActiveDropTasks(
            station,
            source,
            snapshots);

        int index = active.IndexOf(task);
        if (index < 0)
        {
            active.Add(task);
            index = active.Count - 1;
        }

        IReadOnlyList<GridPosition> slots = GetStationSlots(
            station,
            StationKind.Drop);
        if (index >= slots.Count)
        {
            throw new InvalidOperationException(
                $"卸货口 {station.Id} 的活动任务数超过服务格与队列格容量。");
        }

        return slots[index];
    }

    /// <summary>已到达队列格的车辆在站内前序任务释放后自动前移。</summary>
    private void AdvancePickupQueues(
        IReadOnlyList<AgvSnapshot> snapshots,
        double nowSeconds)
    {
        foreach (Station station in _stations.GetByKind(StationKind.Pickup))
        {
            if (_stations.GetQueueCells(station.Id).Count == 0)
            {
                continue;
            }

            IReadOnlyList<GridPosition> slots = GetPickupSlots(station);
            List<SortingTask> active = OrderActivePickupTasks(
                station,
                _tasks,
                snapshots);

            for (int index = 0;
                 index < active.Count && index < slots.Count;
                 index++)
            {
                SortingTask task = active[index];
                if (task.State != TaskState.ToPickup ||
                    task.AssignedRobotId is not { } robotId)
                {
                    continue;
                }

                AgvSnapshot? robot = snapshots.FirstOrDefault(candidate =>
                    string.Equals(
                        candidate.RobotId,
                        robotId,
                        StringComparison.Ordinal));
                if (robot is not { } arrivedRobot ||
                    !arrivedRobot.HasValidCell ||
                    arrivedRobot.State != DispatchState.Arrived)
                {
                    continue;
                }

                GridPosition target = slots[index];
                if (arrivedRobot.ValidCell == target ||
                    arrivedRobot.GoalCell == target)
                {
                    continue;
                }

                TaskExecutionHandoffResult handoff = Handoff(
                    task,
                    robotId,
                    target,
                    TaskExecutionPhase.ToPickup);
                if (!handoff.IsAccepted)
                {
                    RequireFail(
                        task,
                        nowSeconds,
                        "TASK_PICKUP_QUEUE_HANDOFF_REJECTED",
                        handoff.Detail);
                }
            }
        }
    }

    /// <summary>已到达卸货队列格的车辆在前序任务释放后自动前移。</summary>
    private void AdvanceDropQueues(
        IReadOnlyList<AgvSnapshot> snapshots,
        double nowSeconds)
    {
        foreach (Station station in _stations.GetByKind(StationKind.Drop))
        {
            if (_stations.GetQueueCells(station.Id).Count == 0)
            {
                continue;
            }

            IReadOnlyList<GridPosition> slots = GetStationSlots(
                station,
                StationKind.Drop);
            List<SortingTask> active = OrderActiveDropTasks(
                station,
                _tasks,
                snapshots);

            for (int index = 0;
                 index < active.Count && index < slots.Count;
                 index++)
            {
                SortingTask task = active[index];
                if (task.State != TaskState.ToDrop ||
                    task.AssignedRobotId is not { } robotId)
                {
                    continue;
                }

                AgvSnapshot? robot = snapshots.FirstOrDefault(candidate =>
                    string.Equals(
                        candidate.RobotId,
                        robotId,
                        StringComparison.Ordinal));
                if (robot is not { } arrivedRobot ||
                    !arrivedRobot.HasValidCell ||
                    arrivedRobot.State != DispatchState.Arrived)
                {
                    continue;
                }

                GridPosition target = slots[index];
                if (arrivedRobot.ValidCell == target ||
                    arrivedRobot.GoalCell == target)
                {
                    continue;
                }

                TaskExecutionHandoffResult handoff = Handoff(
                    task,
                    robotId,
                    target,
                    TaskExecutionPhase.ToDrop);
                if (!handoff.IsAccepted)
                {
                    RequireFail(
                        task,
                        nowSeconds,
                        "TASK_DROP_QUEUE_HANDOFF_REJECTED",
                        handoff.Detail);
                }
            }
        }
    }

    /// <summary>
    /// 按物理队列位置排序，而不是只按任务启动时间排序。
    /// </summary>
    /// <remarks>
    /// 车辆可能从队列远端先到达。若仍按任务创建/启动顺序分配槽位，
    /// 后车会占用前车进入服务格所需的唯一通道，形成“有预约但谁都不动”的队列死锁。
    /// 在 `Picking` 任务之后，优先使用车辆当前到服务格的曼哈顿距离；
    /// 位置相同再接回启动时刻与任务号，保持结果可复现。
    /// </remarks>
    private List<SortingTask> OrderActivePickupTasks(
        Station station,
        IEnumerable<SortingTask> source,
        IReadOnlyList<AgvSnapshot>? snapshots)
    {
        SortingTask[] active = source
            .Where(candidate =>
                string.Equals(
                    candidate.PickupStationId,
                    station.Id,
                    StringComparison.Ordinal) &&
                candidate.AssignedRobotId is not null &&
                candidate.State is TaskState.ToPickup or TaskState.Picking)
            .ToArray();
        if (snapshots is null)
        {
            return active
                .OrderBy(candidate =>
                    candidate.State == TaskState.Picking ? 0 : 1)
                .ThenBy(candidate =>
                    candidate.StartedSeconds ?? double.MaxValue)
                .ThenBy(candidate => candidate.TaskId, StringComparer.Ordinal)
                .ToList();
        }

        GridPosition serviceCell = GetStationServiceCell(
            station.Id,
            StationKind.Pickup);
        var snapshotById = snapshots
            .Where(snapshot => snapshot.HasValidCell)
            .ToDictionary(
                snapshot => snapshot.RobotId,
                snapshot => snapshot.ValidCell!.Value,
                StringComparer.Ordinal);
        return active
            .OrderBy(candidate =>
                candidate.State == TaskState.Picking ? 0 : 1)
            .ThenBy(candidate =>
                candidate.AssignedRobotId is { } robotId &&
                snapshotById.TryGetValue(robotId, out GridPosition cell)
                    ? Math.Abs(cell.Row - serviceCell.Row) +
                      Math.Abs(cell.Column - serviceCell.Column)
                    : int.MaxValue)
            .ThenBy(candidate =>
                candidate.StartedSeconds ?? double.MaxValue)
            .ThenBy(candidate => candidate.TaskId, StringComparer.Ordinal)
            .ToList();
    }

    private List<SortingTask> OrderActiveDropTasks(
        Station station,
        IEnumerable<SortingTask> source,
        IReadOnlyList<AgvSnapshot>? snapshots)
    {
        SortingTask[] active = source
            .Where(candidate =>
                string.Equals(
                    candidate.DropStationId,
                    station.Id,
                    StringComparison.Ordinal) &&
                candidate.AssignedRobotId is not null &&
                candidate.State is TaskState.ToDrop or TaskState.Dropping)
            .ToArray();
        if (snapshots is null)
        {
            return active
                .OrderBy(candidate =>
                    candidate.State == TaskState.Dropping ? 0 : 1)
                .ThenBy(candidate =>
                    candidate.StartedSeconds ?? double.MaxValue)
                .ThenBy(candidate => candidate.TaskId, StringComparer.Ordinal)
                .ToList();
        }

        GridPosition serviceCell = GetStationServiceCell(
            station.Id,
            StationKind.Drop);
        var snapshotById = snapshots
            .Where(snapshot => snapshot.HasValidCell)
            .ToDictionary(
                snapshot => snapshot.RobotId,
                snapshot => snapshot.ValidCell!.Value,
                StringComparer.Ordinal);
        return active
            .OrderBy(candidate =>
                candidate.State == TaskState.Dropping ? 0 : 1)
            .ThenBy(candidate =>
                candidate.AssignedRobotId is { } robotId &&
                snapshotById.TryGetValue(robotId, out GridPosition cell)
                    ? Math.Abs(cell.Row - serviceCell.Row) +
                      Math.Abs(cell.Column - serviceCell.Column)
                    : int.MaxValue)
            .ThenBy(candidate =>
                candidate.StartedSeconds ?? double.MaxValue)
            .ThenBy(candidate => candidate.TaskId, StringComparer.Ordinal)
            .ToList();
    }

    private void AdvanceTask(
        SortingTask task,
        IReadOnlyList<AgvSnapshot> snapshots,
        double deltaSeconds,
        double nowSeconds)
    {
        if (task.AssignedRobotId is not { } robotId)
        {
            if (task.State == TaskState.AwaitingReassignment &&
                HasTimedOut(task, nowSeconds))
            {
                RequireFail(
                    task,
                    nowSeconds,
                    "TASK_REASSIGNMENT_TIMEOUT",
                    "任务等待改派超过仿真时间窗口。");
            }

            return;
        }

        AgvSnapshot? snapshot = snapshots.FirstOrDefault(s => s.RobotId == robotId);
        if (snapshot is not { } robot)
        {
            // 机器人消失（被移除）：任务必须失败而不是永远挂着。
            RequireFail(
                task,
                nowSeconds,
                "TASK_ROBOT_MISSING",
                $"已分配机器人 {robotId} 不在当前快照中。");
            return;
        }

        // 先更新进展基准，再判超时：本 tick 刚产生的进展不能被上一条陈旧时刻算成超时。
        TrackProgress(task, robot, nowSeconds);

        if (HasTimedOut(task, nowSeconds))
        {
            OnTimeout(task, robot, nowSeconds);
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
                    GridPosition dropTarget = GetDropTarget(
                        task,
                        snapshots: snapshots);
                    _taskEvents.EnsureCanAppend();
                    TaskExecutionHandoffResult handoff =
                        Handoff(
                            task,
                            robotId,
                            dropTarget,
                            TaskExecutionPhase.ToDrop);
                    if (!handoff.IsAccepted)
                    {
                        RequireFail(
                            task,
                            nowSeconds,
                            handoff.Code,
                            handoff.Detail);
                    }
                    else
                    {
                        RequireTransition(task, TaskState.ToDrop, nowSeconds);
                    }
                }

                break;

            case TaskState.ToDrop:
                TryArriveAtStation(task, robot, task.DropStationId, nowSeconds);
                break;

            case TaskState.Dropping:
                if (TaskStateMachine.AdvanceDwell(task, deltaSeconds))
                {
                    // 评审口径：原地等 2 秒即判定卸货完成。
                    //
                    // 先尝试接力：队列里还有待分配任务就直接接着干，不空驶回待命格。
                    // 示例场地上回程约 28 格（格口在第 29 行、待命格在第 1 行），
                    // 与一单的有效行程同量级——不接力的代价是白跑半单。
                    // 开关默认关闭，理由见 DispatchOptions.RelayAfterDrop。
                    if (!_options.RelayAfterDrop || !TryHandOffToNextTask(task, robot, nowSeconds))
                    {
                        BeginReturn(task, robot, snapshots, nowSeconds);
                    }
                }

                break;

            case TaskState.Returning:
                TryFinishReturn(task, robot, nowSeconds);
                break;
        }
    }

    /// <summary>
    /// 卸货停留结束：有可用待命点就先回流，没有则就地收尾。
    /// </summary>
    /// <remarks>
    /// 就地收尾那一条不是「简化实现」，是必须保留的退化路径：
    /// 场地可能既没有配待命格，也没有充电位和等待区（很多测试场地一个都没有）。
    /// 此时把机器人留在卸货格口是唯一能做的事，但不能因此让任务永远不结束。
    /// </remarks>
    private void BeginReturn(SortingTask task, AgvSnapshot robot, IReadOnlyList<AgvSnapshot> snapshots, double nowSeconds)
    {
        if (ResolveReturnTarget(task, snapshots) is { } target)
        {
            _taskEvents.EnsureCanAppend();
            TaskExecutionHandoffResult handoff =
                Handoff(task, robot.RobotId, target.Cell, TaskExecutionPhase.Return);
            if (!handoff.IsAccepted)
            {
                RequireFail(
                    task,
                    nowSeconds,
                    handoff.Code,
                    handoff.Detail);
                return;
            }

            RequireTransition(task, TaskState.Returning, nowSeconds);
            task.ReturnStationId = target.StationId;
            task.ReturnCell = target.Cell;

            // 注意此处**不**释放任务占用：机器人还在忙，此时放它去接新任务会让
            // 它带着没走完的回流目标去取货，两个目标互相覆盖。
            return;
        }

        if (!CompleteTask(task, nowSeconds))
        {
            throw new InvalidOperationException(
                $"任务 {task.TaskId} 在无回流目标时未能从 " +
                $"{task.State} 完成收尾。");
        }
    }

    private void TryFinishReturn(SortingTask task, AgvSnapshot robot, double nowSeconds)
    {
        if (task.ReturnCell is not { } cell)
        {
            // 状态与数据不一致（不应发生）：按已交付收尾，避免任务永远挂着。
            if (!CompleteTask(task, nowSeconds))
            {
                throw new InvalidOperationException(
                    $"任务 {task.TaskId} 在回流目标缺失时未能从 " +
                    $"{task.State} 完成收尾。");
            }

            return;
        }

        // 站点型目标可能在执行中被移除（换场地）；待命格没有这一层，
        // 但两者统一到 ReturnCell 后判断方式一致：目标格没了就就地收尾。
        if (task.ReturnStationId is { } stationId && _stations.FindById(stationId) is null)
        {
            if (!CompleteTask(task, nowSeconds))
            {
                throw new InvalidOperationException(
                    $"任务 {task.TaskId} 在回流站点被移除时未能从 " +
                    $"{task.State} 完成收尾。");
            }

            return;
        }

        // 与去上货/卸货同一判据：EXEC 已发布 Arrived 且实际在目标格，不看命令是否下发。
        if (!HasArrivedAt(robot, cell) ||
            IsExecutionOutcomeConsumed(task, robot))
        {
            return;
        }

        if (CompleteTask(task, nowSeconds))
        {
            MarkExecutionOutcomeConsumed(task, robot);
        }
    }

    /// <summary>按已完成收尾：计产能并释放机器人。</summary>
    /// <returns>迁移未被接受（例如已是终态）时返回 false，此时未计产能、未释放机器人。</returns>
    private bool CompleteTask(SortingTask task, double nowSeconds)
    {
        TaskTransition transition = Transition(
            task,
            TaskState.Completed,
            nowSeconds);
        if (!transition.Accepted)
        {
            return false;
        }

        // 只有迁移被接受才计产能，且 Metrics 内部还有一层去重。
        // 两道保险是刻意的：产能虚高在界面上看不出来，代价最大。
        Metrics.RecordCompleted(task);
        ScheduleIdleEvacuation(task);
        ReleaseRobot(task);
        return true;
    }

    private void ScheduleIdleEvacuation(SortingTask task)
    {
        if (!_options.EnableIdleEvacuation ||
            task.AssignedRobotId is not { } robotId)
        {
            return;
        }

        _idleEvacuations[robotId] = new IdleEvacuationState(
            _fleet.TickCount + _options.IdleEvacuationDelayTicks);
        _idleEvacuationScheduledCount = SaturatingIncrement(
            _idleEvacuationScheduledCount);
    }

    /// <summary>
    /// 完成任务并释放机器人后，若它仍占用站点格，则在宽限期后移到停车目标。
    /// </summary>
    /// <remarks>
    /// 新任务分配先于本方法执行，因此离场不会抢走可立即接单的车辆。
    /// 只要车辆离开站点格、重新接单或进入急停，就撤销对应意图，避免重复改目标。
    /// </remarks>
    private void AdvanceIdleEvacuations(
        IReadOnlyList<AgvSnapshot> snapshots)
    {
        if (_idleEvacuations.Count == 0)
        {
            return;
        }

        Dictionary<string, AgvSnapshot> byRobot = snapshots
            .Where(snapshot => snapshot.HasValidCell)
            .ToDictionary(
                snapshot => snapshot.RobotId,
                StringComparer.Ordinal);
        long nowTick = _fleet.TickCount;
        foreach ((string robotId, IdleEvacuationState state) in
                 _idleEvacuations.ToArray())
        {
            if (!byRobot.TryGetValue(robotId, out AgvSnapshot robot) ||
                _robotToTask.ContainsKey(robotId) ||
                _emergencyHeldRobotIds.Contains(robotId) ||
                robot.ValidCell is not { } robotCell ||
                !_stationOccupiedCells.Contains(robotCell))
            {
                _idleEvacuations.Remove(robotId);
                continue;
            }

            if (nowTick < state.CheckedTick ||
                robot.State is not (
                    DispatchState.Idle or DispatchState.Arrived))
            {
                continue;
            }

            GridPosition? target = SelectIdleEvacuationTarget(
                robotId,
                robotCell);
            if (target is not { } evacuationCell)
            {
                _idleEvacuations[robotId] = state with
                {
                    CheckedTick = nowTick + RetryDelayTicks,
                };
                continue;
            }

            _idleEvacuationAttemptCount = SaturatingIncrement(
                _idleEvacuationAttemptCount);
            TaskExecutionHandoffResult result = _parkingPort.ParkRobot(
                robotId,
                evacuationCell,
                "IDLE_EVACUATION_STARTED");
            if (result.IsAccepted)
            {
                _idleEvacuationAcceptedCount = SaturatingIncrement(
                    _idleEvacuationAcceptedCount);
            }
            _idleEvacuations[robotId] = state with
            {
                CheckedTick = nowTick + RetryDelayTicks,
            };
        }
    }

    private int RetryDelayTicks =>
        Math.Max(1, _options.IdleEvacuationDelayTicks);

    private GridPosition? SelectIdleEvacuationTarget(
        string robotId,
        GridPosition source)
    {
        FleetSnapshot current = _fleet.GetSnapshot();
        var unavailable = new HashSet<GridPosition>();
        foreach (AgvSnapshot robot in current.Robots)
        {
            if (string.Equals(
                    robot.RobotId,
                    robotId,
                    StringComparison.Ordinal))
            {
                continue;
            }

            if (robot.ValidCell is { } cell)
            {
                unavailable.Add(cell);
            }

            if (robot.GoalCell is { } goal)
            {
                unavailable.Add(goal);
            }
        }

        foreach (SortingTask task in _tasks)
        {
            if (!task.IsTerminal &&
                task.State == TaskState.Returning &&
                task.ReturnCell is { } claimed)
            {
                unavailable.Add(claimed);
            }
        }

        GridPosition? standby = SelectNearestAvailable(
            source,
            _standbyCells,
            unavailable);
        if (standby is not null)
        {
            return standby;
        }

        GridPosition? parking = SelectNearestAvailable(
            source,
            GetStationTargets(StationKind.Parking)
                .Select(target => target.Cell)
                .ToArray(),
            unavailable);
        if (parking is not null)
        {
            return parking;
        }

        GridPosition? buffer = null;
        long bestDistance = long.MaxValue;
        for (int row = 0; row < _map.Rows; row++)
        {
            for (int column = 0; column < _map.Columns; column++)
            {
                var candidate = new GridPosition(row, column);
                if (candidate == source ||
                    _stationOccupiedCells.Contains(candidate) ||
                    unavailable.Contains(candidate) ||
                    !_map.IsWalkable(candidate))
                {
                    continue;
                }

                long distance = ManhattanDistance(source, candidate);
                if (distance == 0 ||
                    distance >
                    _options.IdleEvacuationBufferRadiusCells)
                {
                    continue;
                }

                if (distance < bestDistance ||
                    distance == bestDistance &&
                    (buffer is null ||
                     candidate.Row < buffer.Value.Row ||
                     candidate.Row == buffer.Value.Row &&
                     candidate.Column < buffer.Value.Column))
                {
                    buffer = candidate;
                    bestDistance = distance;
                }
            }
        }

        return buffer;
    }

    private static GridPosition? SelectNearestAvailable(
        GridPosition source,
        IReadOnlyList<GridPosition> candidates,
        IReadOnlySet<GridPosition> unavailable)
    {
        GridPosition? best = null;
        long bestDistance = long.MaxValue;
        foreach (GridPosition candidate in candidates)
        {
            if (candidate == source ||
                unavailable.Contains(candidate))
            {
                continue;
            }

            long distance = ManhattanDistance(source, candidate);
            if (distance < bestDistance ||
                distance == bestDistance &&
                (best is null ||
                 candidate.Row < best.Value.Row ||
                 candidate.Row == best.Value.Row &&
                 candidate.Column < best.Value.Column))
            {
                best = candidate;
                bestDistance = distance;
            }
        }

        return best;
    }

    private static long ManhattanDistance(
        GridPosition left,
        GridPosition right) =>
        Math.Abs((long)left.Row - right.Row) +
        Math.Abs((long)left.Column - right.Column);

    private sealed record IdleEvacuationState(long CheckedTick);

    /// <summary>
    /// 卸货完成后尝试把同一台车直接投入下一单，跳过回流空驶。
    /// </summary>
    /// <returns>已接下下一单返回 true（当前单已按完成收尾）；队列里没有可接的单返回 false。</returns>
    /// <remarks>
    /// <para>
    /// **先确认下一单 handoff，再收尾当前单**：可失败的执行端口在状态写入前完成；
    /// 只有 <see cref="CompleteTask"/> 里的 <c>ReleaseRobot</c> 能清掉当前单对机器人的占用，
    /// 之后同一台车才是「无任务」的空闲车。
    /// 反过来先写 <c>_robotToTask</c> 会覆盖当前单的键，让它的释放逻辑再也找不到自己，
    /// 表现为任务永不终结、车永远被一张已经交付的单占着。
    /// </para>
    /// <para>
    /// **为什么用曼哈顿距离挑单**：本层不依赖路径层，与 <see cref="AssignIdleRobots"/> 同一条约定
    /// （ADR-0007 P-07 回流/待命选址与 P-03 任务分配均未定契约）。
    /// 「最短到达」在交通层介入后本来就不等于曼哈顿最近，为它把 PLAN 引进来会把两层绑死。
    /// </para>
    /// <para>
    /// **只做「格可通行」这一层检查**：完整可达性要寻路，本层不做。
    /// 上料格被围死时会走到超时失败——这与 <see cref="AssignIdleRobots"/> 的现有行为一致
    /// （它同样只依赖 <see cref="CreateTask"/> 期的可通行检查），不是本次新增的风险。
    /// </para>
    /// </remarks>
    private bool TryHandOffToNextTask(SortingTask current, AgvSnapshot robot, double nowSeconds)
    {
        SortingTask? next = SelectNextTaskFor(current);
        if (next is null)
        {
            return false;
        }

        if (!TaskStateMachine.IsAllowed(
                current.State,
                TaskState.Completed))
        {
            return false;
        }

        _taskEvents.EnsureCanAppend(4);
        Station pickup = RequireStation(next.PickupStationId, StationKind.Pickup);
        GridPosition pickupTarget = GetPickupTarget(next);
        TaskExecutionHandoffResult handoff =
            Handoff(
                next,
                robot.RobotId,
                pickupTarget,
                TaskExecutionPhase.ToPickup);
        if (!handoff.IsAccepted)
        {
            RequireFail(
                next,
                nowSeconds,
                handoff.Code,
                handoff.Detail);
            return CompleteTask(current, nowSeconds);
        }

        if (!CompleteTask(current, nowSeconds))
        {
            return false;
        }

        ResetExecutionOutcomeHandling(next);
        next.AssignedRobotId = robot.RobotId;
        _robotToTask[robot.RobotId] = next.TaskId;

        _taskEvents.RecordAssigned(
            next,
            robot.RobotId,
            _fleet.TickCount,
            nowSeconds);
        RequireTransition(next, TaskState.Assigned, nowSeconds);
        RequireTransition(next, TaskState.ToPickup, nowSeconds);

        return true;
    }

    /// <summary>从待分配任务里挑离当前卸货口最近的一单。</summary>
    /// <remarks>
    /// <para>
    /// **必须排除容量已满的上料站**：实测 12 车 24 单场景里，不加这一层的接力版
    /// 完成 17 单、每单 57.9 m，比不接力的 21 单 / 43.3 m 更差。
    /// 原因是同一格口附近的最近上料站是同一处——四台车从不同格口出发却全选 P4，
    /// 上料口前排成一列，把「少跑空车」省下的时间全还给了站点争用。
    /// </para>
    /// <para>
    /// 判据用「是否有其它未终态任务指向同一上料站」而不是「此刻站点上有几台车」：
    /// 前者覆盖了「车已在路上、还没到站」这段最长的争用窗口，
    /// 后者只能看见已经挤在格口上的那部分。
    /// </para>
    /// <para>
    /// 同距离按 (创建时刻, 任务编号) 定序，不依赖 <c>_tasks</c> 的遍历顺序——
    /// 用遍历顺序会随任务创建时序漂移，同配置重跑拿不到同样的分配，不可复现。
    /// </para>
    /// </remarks>
    private SortingTask? SelectNextTaskFor(SortingTask current)
    {
        Station drop = RequireStation(current.DropStationId, StationKind.Drop);
        Dictionary<string, int> activePickups = CountActivePickupAssignments();
        Dictionary<string, int> activeDrops = CountActiveDropReservations();
        activeDrops[current.DropStationId] =
            Math.Max(
                0,
                activeDrops.GetValueOrDefault(current.DropStationId) - 1);

        SortingTask? best = null;
        int bestDistance = int.MaxValue;

        foreach (SortingTask candidate in _tasks)
        {
            if (ReferenceEquals(candidate, current) || candidate.State != TaskState.Created)
            {
                continue;
            }

            if (!HasPickupCapacity(candidate, activePickups) ||
                !HasDropCapacity(candidate, activeDrops))
            {
                continue;
            }

            Station pickup = RequireStation(candidate.PickupStationId, StationKind.Pickup);

            int distance =
                Math.Abs(pickup.Cell.Row - drop.Cell.Row) +
                Math.Abs(pickup.Cell.Column - drop.Cell.Column);

            if (IsBetter(candidate, distance, best, bestDistance))
            {
                best = candidate;
                bestDistance = distance;
            }
        }

        return best;
    }

    private static bool IsBetter(SortingTask candidate, int distance, SortingTask? current, int currentDistance)
    {
        if (current is null)
        {
            return true;
        }

        if (distance != currentDistance)
        {
            return distance < currentDistance;
        }

        return CompareTaskOrder(candidate, current) < 0;
    }

    private static int CompareTaskOrder(SortingTask left, SortingTask right)
    {
        int byCreated = left.CreatedSeconds.CompareTo(right.CreatedSeconds);
        return byCreated != 0 ? byCreated : string.CompareOrdinal(left.TaskId, right.TaskId);
    }

    private static int SaturatingIncrement(int value) =>
        value == int.MaxValue ? int.MaxValue : value + 1;

    /// <summary>
    /// 解析回流目标：配了固定待命格就用待命格，否则退回「最近充电位 → 最近等待区」。
    /// </summary>
    /// <returns>null 表示既无待命格也无可用站点，调用方应就地收尾。</returns>
    private TaskReturnTarget? ResolveReturnTarget(
        SortingTask task,
        IReadOnlyList<AgvSnapshot> snapshots)
    {
        Station drop = RequireStation(task.DropStationId, StationKind.Drop);

        var occupied = new HashSet<GridPosition>();
        foreach (SortingTask other in _tasks)
        {
            if (!ReferenceEquals(other, task) &&
                other.State == TaskState.Returning &&
                other.ReturnCell is { } claimed)
            {
                occupied.Add(claimed);
            }
        }

        foreach (AgvSnapshot robot in snapshots)
        {
            if (robot.ValidCell is { } cell)
            {
                occupied.Add(cell);
            }
        }

        var request = new TaskReturnRequest(
            DropCell: drop.Cell,
            StandbyCells: Array.AsReadOnly(_standbyCells.ToArray()),
            OccupiedCells: occupied.ToFrozenSet(),
            ChargingStations: Array.AsReadOnly(
                GetStationTargets(StationKind.Charging).ToArray()),
            ParkingStations: Array.AsReadOnly(
                GetStationTargets(StationKind.Parking).ToArray()));
        TaskReturnTarget? selected =
            _returnPolicy.SelectReturnTarget(request);
        if (selected is { } target)
        {
            bool isStandby =
                target.StationId is null &&
                request.StandbyCells.Contains(target.Cell);
            bool isStation =
                target.StationId is not null &&
                (request.ChargingStations.Contains(target) ||
                 request.ParkingStations.Contains(target));
            bool isExecutableCell =
                _map.IsWithinBounds(target.Cell) &&
                _map.IsWalkable(target.Cell);
            if ((!isStandby && !isStation) || !isExecutableCell)
            {
                throw new InvalidOperationException(
                    $"回流选址策略返回了请求候选之外或不可通行的目标 " +
                    $"({target.Cell.Row}, {target.Cell.Column})。");
            }
        }

        return selected;
    }

    private IReadOnlyList<TaskReturnTarget> GetStationTargets(StationKind kind) =>
        _stations.GetByKind(kind)
            .Where(s => _map.IsWalkable(s.Cell))
            .Select(s => new TaskReturnTarget(s.Cell, s.Id))
            .ToArray();

    /// <summary>记录机器人是否发生了可观察的位移进展。</summary>
    private static void TrackProgress(SortingTask task, AgvSnapshot robot, double nowSeconds)
    {
        if (robot.ValidCell is not { } currentCell)
        {
            return;
        }

        if (task.LastSeenCell == currentCell)
        {
            return;
        }

        task.LastSeenCell = currentCell;
        task.ProgressSeconds = nowSeconds;
    }

    /// <summary>
    /// 判断任务是否已超过无进展阈值。
    /// </summary>
    /// <remarks>
    /// 只对「在路上」的状态计时。装货/卸货停留是站点配置的有界等待，
    /// 按定义就没有位移；把停留纳入超时会误伤把停留配长了的场地。
    /// <see cref="TaskState.Created"/> 也不纳入：那是排队等车，属于场地忙，
    /// 判它失败会把「产能不足」错记成「任务故障」。
    /// </remarks>
    private bool HasTimedOut(SortingTask task, double nowSeconds)
    {
        if (_options.NoProgressTimeoutSeconds is not { } limit || !double.IsFinite(limit))
        {
            return false;
        }

        if (task.State is not (
                TaskState.ToPickup or
                TaskState.ToDrop or
                TaskState.Returning or
                TaskState.AwaitingReassignment))
        {
            return false;
        }

        return nowSeconds - task.ProgressSeconds >= limit;
    }

    private void OnTimeout(
        SortingTask task,
        AgvSnapshot robot,
        double nowSeconds)
    {
        TaskState timeoutOutcome = task.State == TaskState.Returning
            ? TaskState.Completed
            : TaskState.Failed;
        if (!TaskStateMachine.IsAllowed(task.State, timeoutOutcome))
        {
            throw new InvalidOperationException(
                $"任务 {task.TaskId} 的超时收尾 {timeoutOutcome} " +
                $"与当前状态 {task.State} 不兼容。");
        }

        // 回流中超时说明货已交付、只是回程走不通。判 Failed 会把一次成功的分拣
        // 记成失败，产能虚低；这里按已完成收尾，只放弃回流。
        if (task.State == TaskState.Returning)
        {
            _taskEvents.EnsureCanAppend();
            TaskExecutionHandoffResult parked =
                ParkForTaskRelease(robot, task);
            if (!parked.IsAccepted)
            {
                task.LastFailureCode = TaskEventTrace.NormalizeCode(
                    parked.Code,
                    nameof(parked));
                task.LastFailureDetail =
                    TaskEventTrace.NormalizeDetail(parked.Detail);
                return;
            }

            if (!CompleteTask(task, nowSeconds))
            {
                throw new InvalidOperationException(
                    $"任务 {task.TaskId} 在回流超时驻车后未能从 " +
                    $"{task.State} 完成收尾。");
            }

            return;
        }

        _taskEvents.EnsureCanAppend();
        TaskExecutionHandoffResult timeoutPark =
            ParkForTaskRelease(robot, task);
        if (!timeoutPark.IsAccepted)
        {
            task.LastFailureCode = TaskEventTrace.NormalizeCode(
                timeoutPark.Code,
                nameof(timeoutPark));
            task.LastFailureDetail =
                TaskEventTrace.NormalizeDetail(timeoutPark.Detail);
            return;
        }

        RequireFail(
            task,
            nowSeconds,
            "TASK_NO_PROGRESS_TIMEOUT",
            "任务在仿真时间窗口内没有产生可观察进展。");
    }

    /// <summary>为任务释放设置安全停驻目标，并避免长期占用站点格。</summary>
    /// <remarks>
    /// <para>
    /// FleetSimulation 没有「清空目标」的单车接口（<see cref="FleetSimulation.StopAll"/>
    /// 是全车队级的，用在这里会顺手停掉别人）。目标设为当前格后下一 tick 即进入
    /// Arrived，既不再移动，也能按空闲车被重新分配。
    /// </para>
    /// <para>
    /// **但如果它就停在站点格里，就不能真的就地停住。** 停住的含义是「这一格归我，
    /// 我不动了」，而站点格恰恰是后续任务必须到达的格口。一旦有车钉在站点格上，
    /// 那个格口就再也收不到货：后续任务的等待环是「A 等这台停着的车、它谁也不等」，
    /// 形不成环，<see cref="TrafficController.FindDeadlockCycle"/> 看不见，
    /// 死锁恢复也就永远不启动——实测三车场景里 R03 超时后停在 D4，
    /// 后续目标为 D4 的任务等了 2400 tick（120 秒）直到自己超时，产能归零。
    /// </para>
    /// <para>
    /// 所以只要配了待命格就回待命格；没有待命格（很多测试场地一个都没有）才真正就地停——
    /// 那条退化路径必须保留，否则无处可去的车会永远挂着。
    /// </para>
    /// </remarks>
    private TaskExecutionHandoffResult ParkForTaskRelease(
        AgvSnapshot robot,
        SortingTask task)
    {
        if (robot.ValidCell is not { } robotCell)
        {
            return TaskExecutionHandoffResult.Rejected(
                "TASK_PARK_REJECTED",
                $"机器人 {robot.RobotId} 的位姿无法映射到有效地图格。");
        }

        GridPosition target = robotCell;

        if (_standbyCells.Length > 0 &&
            _stationOccupiedCells.Contains(robotCell))
        {
            var occupied = new HashSet<GridPosition>();
            foreach (AgvSnapshot snapshot in _fleet.GetSnapshot().Robots)
            {
                if (string.Equals(
                        snapshot.RobotId,
                        robot.RobotId,
                        StringComparison.Ordinal))
                {
                    continue;
                }

                if (snapshot.ValidCell is { } occupiedCell)
                {
                    occupied.Add(occupiedCell);
                }

                if (snapshot.GoalCell is { } claimedGoal)
                {
                    occupied.Add(claimedGoal);
                }
            }
            foreach (SortingTask other in _tasks)
            {
                if (!ReferenceEquals(other, task) &&
                    !other.IsTerminal &&
                    other.State == TaskState.Returning &&
                    other.ReturnCell is { } claimed)
                {
                    occupied.Add(claimed);
                }
            }

            GridPosition? availableStandby = _standbyCells
                .Where(cell => !occupied.Contains(cell))
                .OrderBy(c =>
                    Math.Abs((long)c.Row - robotCell.Row) +
                    Math.Abs((long)c.Column - robotCell.Column))
                .ThenBy(c => c.Row)
                .ThenBy(c => c.Column)
                .Cast<GridPosition?>()
                .FirstOrDefault();
            if (availableStandby is not { } standby)
            {
                return TaskExecutionHandoffResult.Rejected(
                    "TASK_PARK_REJECTED",
                    "当前没有未被其他机器人或回流任务占用的待命格。");
            }

            target = standby;
        }

        return Handoff(
            task,
            robot.RobotId,
            target,
            TaskExecutionPhase.Park);
    }

    private TaskExecutionHandoffResult Handoff(
        SortingTask task,
        string robotId,
        GridPosition goal,
        TaskExecutionPhase phase)
    {
        if (!IsTaskHandoffContextValid(task, robotId, phase))
        {
            return TaskExecutionHandoffResult.Rejected(
                "TASK_HANDOFF_BINDING_MISMATCH",
                $"任务 {task.TaskId} 不能在阶段 {phase} 向机器人 " +
                $"{robotId} 移交目标。");
        }

        TaskEventTrace.ValidateEventContext(
            task,
            _fleet.TickCount,
            _fleet.SimulatedSeconds);
        IReadOnlyDictionary<GridPosition, int>? cellPenalties =
            phase == TaskExecutionPhase.ToPickup
                ? null
                : _pickupApproachPenalties;
        PreparedPathPlan? confirmedPath = null;
        if (_taskRouteDemandCommitments is not null
            && _frozenTaskRouteCells.TryGetValue(
                task.TaskId,
                out FrozenTaskRoute? frozen))
        {
            IReadOnlyList<GridPosition>? frozenCells =
                phase == TaskExecutionPhase.ToPickup
                    ? frozen.Approach
                    : phase == TaskExecutionPhase.ToDrop
                        ? frozen.Delivery
                        : null;
            AgvSnapshot? current = _fleet.GetSnapshot().Robots
                .FirstOrDefault(robot => string.Equals(
                    robot.RobotId,
                    robotId,
                    StringComparison.Ordinal));
            if (frozenCells is { Count: > 1 }
                && current?.ValidCell is { } start
                && frozenCells[0] == start
                && frozenCells[^1] == goal)
            {
                confirmedPath = new PreparedPathPlan(
                    start,
                    goal,
                    _fleet.CurrentTrafficRevision,
                    frozenCells,
                    RequireTrafficRevision: true);
            }
        }
        TaskExecutionHandoffResult result = _executionPort.Handoff(
            new TaskExecutionHandoff(
                task.TaskId,
                robotId,
                goal,
                phase,
                ConfirmedPath: confirmedPath,
                CellPenalties: cellPenalties));
        ValidateExecutionResult(result);
        return result;
    }

    internal const int PickupApproachAvoidancePenalty =
        PathCostModel.StepWeight * 50;

    internal static IReadOnlyDictionary<GridPosition, int>
        CreatePickupApproachPenalties(
            GridMap map,
            StationMap stations)
    {
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(stations);

        var penalties = new Dictionary<GridPosition, int>();
        foreach (Station station in
                 stations.GetByKind(StationKind.Pickup))
        {
            penalties[StationServiceCell.Resolve(map, station)] =
                PickupApproachAvoidancePenalty;
            foreach (GridPosition queueCell in
                     stations.GetQueueCells(station.Id))
            {
                penalties[queueCell] =
                    PickupApproachAvoidancePenalty;
            }
        }

        return penalties.ToFrozenDictionary();
    }

    private bool IsTaskHandoffContextValid(
        SortingTask task,
        string robotId,
        TaskExecutionPhase phase)
    {
        if (!TaskPolicyRequestValidation.IsIdentifier(robotId) ||
            !ReferenceEquals(
                _tasks.FirstOrDefault(candidate =>
                    string.Equals(
                        candidate.TaskId,
                        task.TaskId,
                        StringComparison.Ordinal)),
                task))
        {
            return false;
        }

        bool hasMatchingBinding =
            string.Equals(
                task.AssignedRobotId,
                robotId,
                StringComparison.Ordinal);
        bool hasMatchingRobotMapping =
            _robotToTask.TryGetValue(robotId, out string? assignedTaskId) &&
            string.Equals(
                assignedTaskId,
                task.TaskId,
                StringComparison.Ordinal);
        return phase switch
        {
            TaskExecutionPhase.ToPickup =>
                (task.AssignedRobotId is null &&
                 (task.State is
                     TaskState.Created or
                     TaskState.AwaitingReassignment) &&
                 TaskStateMachine.IsAllowed(task.State, TaskState.Assigned) &&
                 TaskStateMachine.IsAllowed(
                     TaskState.Assigned,
                     TaskState.ToPickup)) ||
                hasMatchingBinding &&
                hasMatchingRobotMapping &&
                task.State == TaskState.ToPickup,
            TaskExecutionPhase.ToDrop =>
                hasMatchingBinding &&
                hasMatchingRobotMapping &&
                (task.State == TaskState.ToDrop ||
                 task.State == TaskState.Picking &&
                 TaskStateMachine.IsAllowed(
                     TaskState.Picking,
                     TaskState.ToDrop)),
            TaskExecutionPhase.Return =>
                hasMatchingBinding &&
                hasMatchingRobotMapping &&
                (task.State == TaskState.Returning ||
                 task.State == TaskState.Dropping &&
                 TaskStateMachine.IsAllowed(
                     TaskState.Dropping,
                     TaskState.Returning)),
            TaskExecutionPhase.Park =>
                !task.IsTerminal &&
                hasMatchingBinding &&
                hasMatchingRobotMapping,
            _ => false,
        };
    }

    private static void ValidateExecutionResult(
        TaskExecutionHandoffResult result)
    {
        if (string.IsNullOrWhiteSpace(result.Code)
            || !TaskEventTrace.IsValidCode(result.Code)
            || !TaskEventTrace.IsValidDetail(result.Detail)
            || !string.Equals(
                result.Code,
                result.Code.Trim(),
                StringComparison.Ordinal)
            || result.PlanningRevision < 0
            || result.IsAccepted
                != string.Equals(
                    result.Code,
                    "ACCEPTED",
                    StringComparison.Ordinal)
            || (!result.IsAccepted || !result.PathPrepared) &&
                result.PlanningRevision != 0
            || result.IsAccepted && result.Detail is not null
            || !result.IsAccepted &&
                (result.PathPrepared ||
                 string.IsNullOrWhiteSpace(result.Detail)))
        {
            throw new InvalidOperationException(
                "TASK 执行端口返回了不一致的 handoff 结果。");
        }
    }

    private TaskTransition Transition(
        SortingTask task,
        TaskState target,
        double nowSeconds,
        string? code = null,
        string? detail = null)
    {
        ArgumentNullException.ThrowIfNull(task);
        string? normalizedCode = code is null
            ? null
            : TaskEventTrace.NormalizeCode(code, nameof(code));
        string? normalizedDetail =
            TaskEventTrace.NormalizeDetail(detail);
        TaskEventTrace.ValidateEventContext(
            task,
            _fleet.TickCount,
            nowSeconds);
        if (TaskStateMachine.IsAllowed(task.State, target))
        {
            _taskEvents.EnsureCanAppend();
        }

        TaskState from = task.State;
        TaskTransition transition = TaskStateMachine.TryTransition(
            task,
            target,
            nowSeconds);
        if (transition.Accepted)
        {
            _taskEvents.RecordTransition(
                task,
                from,
                target,
                _fleet.TickCount,
                nowSeconds,
                normalizedCode,
                normalizedDetail);
        }

        return transition;
    }

    private TaskTransition RequireTransition(
        SortingTask task,
        TaskState target,
        double nowSeconds,
        string? code = null,
        string? detail = null)
    {
        TaskTransition transition = Transition(
            task,
            target,
            nowSeconds,
            code,
            detail);
        if (!transition.Accepted)
        {
            throw new InvalidOperationException(
                $"TASK 正常流程要求任务 {task.TaskId} 迁移到 {target}，" +
                $"但状态机返回：{transition.Message}");
        }

        return transition;
    }

    private TaskTransition BeginDwell(
        SortingTask task,
        Station station,
        double nowSeconds)
    {
        ArgumentNullException.ThrowIfNull(task);
        ArgumentNullException.ThrowIfNull(station);
        TaskState dwellTarget = station.Kind switch
        {
            StationKind.Pickup => TaskState.Picking,
            StationKind.Drop => TaskState.Dropping,
            _ => throw new ArgumentException(
                $"站点 {station.Id} 的类型 {station.Kind} 不支持停留。",
                nameof(station)),
        };
        if (TaskStateMachine.IsAllowed(task.State, dwellTarget))
        {
            _taskEvents.EnsureCanAppend();
        }

        TaskState from = task.State;
        TaskTransition transition = TaskStateMachine.TryBeginDwell(
            task,
            station,
            nowSeconds);
        if (transition.Accepted)
        {
            _taskEvents.RecordTransition(
                task,
                from,
                task.State,
                _fleet.TickCount,
                nowSeconds);
        }

        return transition;
    }

    /// <summary>机器人到达指定站点格时开始的停留。</summary>
    private void TryArriveAtStation(SortingTask task, AgvSnapshot robot, string stationId, double nowSeconds)
    {
        Station station = RequireStation(stationId, _stations.FindById(stationId)!.Kind);
        GridPosition serviceCell = GetStationServiceCell(
            station.Id,
            station.Kind);

        if (!HasArrivedAt(robot, serviceCell) ||
            IsExecutionOutcomeConsumed(task, robot))
        {
            return;
        }

        TaskTransition transition = BeginDwell(task, station, nowSeconds);
        if (transition.Accepted)
        {
            MarkExecutionOutcomeConsumed(task, robot);
        }
    }

    private static bool IsExecutionOutcomeConsumed(
        SortingTask task,
        AgvSnapshot robot)
    {
        PathExecutionOutcome? outcome = robot.ExecutionOutcome;
        return outcome is not null &&
               string.Equals(
                   task.LastConsumedExecutionOutcomeRobotId,
                   robot.RobotId,
                   StringComparison.Ordinal) &&
               outcome.Sequence <= task.LastConsumedExecutionOutcomeSequence;
    }

    private static void MarkExecutionOutcomeConsumed(
        SortingTask task,
        AgvSnapshot robot)
    {
        PathExecutionOutcome outcome = robot.ExecutionOutcome
            ?? throw new InvalidOperationException(
                "消费到达结果时机器人执行结果已消失。");
        if (outcome.Sequence <= 0)
        {
            throw new InvalidOperationException(
                "消费到达结果时执行结果序号必须为正。");
        }

        task.LastConsumedExecutionOutcomeSequence = outcome.Sequence;
        task.LastConsumedExecutionOutcomeRobotId = robot.RobotId;
    }

    private static bool HasArrivedAt(AgvSnapshot robot, GridPosition cell) =>
        robot.ValidCell == cell &&
        robot.State == DispatchState.Arrived &&
        robot.ExecutionOutcome is
        {
            Kind: PathExecutionOutcomeKind.Arrived,
            Cell: { } outcomeCell,
            Sequence: > 0,
        } &&
        outcomeCell == cell;

    private bool Fail(
        SortingTask task,
        double nowSeconds,
        string code,
        string? detail)
    {
        code = TaskEventTrace.NormalizeCode(code, nameof(code));
        detail = TaskEventTrace.NormalizeDetail(detail);
        TaskTransition transition = Transition(
            task,
            TaskState.Failed,
            nowSeconds,
            code,
            detail);
        if (transition.Accepted)
        {
            task.LastFailureCode = code;
            task.LastFailureDetail = detail;
            Metrics.RecordFailed(task);
            ReleaseRobot(task);
        }

        return transition.Accepted;
    }

    private void RequireFail(
        SortingTask task,
        double nowSeconds,
        string code,
        string? detail)
    {
        if (!Fail(task, nowSeconds, code, detail))
        {
            throw new InvalidOperationException(
                $"任务 {task.TaskId} 在已知失败路径上未能迁移到 " +
                $"{TaskState.Failed}。");
        }
    }

    private void ReleaseRobot(SortingTask task)
    {
        if (task.AssignedRobotId is { } robotId)
        {
            _robotToTask.Remove(robotId);
            task.AssignedRobotId = null;
        }
    }

    /// <summary>
    /// 强制释放某台机器人手上的任务：任务标为失败，机器人从映射表里摘掉。
    /// </summary>
    /// <returns>该机器人手上确实有任务并已释放返回 true。</returns>
    /// <remarks>
    /// <para>
    /// 供「移除机器人」使用。与 <see cref="CancelTask"/> 的区别是语义方向相反：
    /// 那个是「任务不要了，车留下」，这个是「车不要了，任务作废」。
    /// </para>
    /// <para>
    /// **任务必须标失败而不是静默丢弃**：否则产能统计里会凭空少一单，
    /// 操作者看不出「这一单是被撤车弄丢的」。标成失败后统计页的失败数会 +1，
    /// 与「有人手工撤了一台正在干活的���」这个事实对应得上。
    /// </para>
    /// </remarks>
    public bool ReleaseRobotByForce(string robotId, double nowSeconds)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        if (!double.IsFinite(nowSeconds) || nowSeconds < 0.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(nowSeconds),
                nowSeconds,
                "时刻必须是非负有限数值。");
        }

        ClearRobotEmergencyHold(robotId);
        if (!_robotToTask.TryGetValue(robotId, out string? taskId))
        {
            return false;
        }

        SortingTask? task = _tasks.FirstOrDefault(t => t.TaskId == taskId);
        if (task is null || task.IsTerminal)
        {
            _robotToTask.Remove(robotId);
            if (task is not null &&
                string.Equals(
                    task.AssignedRobotId,
                    robotId,
                    StringComparison.Ordinal))
            {
                task.AssignedRobotId = null;
            }

            return true;
        }

        TaskTransition transition = Transition(
            task,
            TaskState.Failed,
            nowSeconds,
            "TASK_ROBOT_REMOVED",
            $"机器人 {robotId} 被强制移除。");
        if (!transition.Accepted)
        {
            return false;
        }

        task.LastFailureCode = TaskEventTrace.NormalizeCode(
            "TASK_ROBOT_REMOVED",
            nameof(task));
        task.LastFailureDetail = TaskEventTrace.NormalizeDetail(
            $"机器人 {robotId} 被强制移除。");
        _robotToTask.Remove(robotId);
        if (string.Equals(
                task.AssignedRobotId,
                robotId,
                StringComparison.Ordinal))
        {
            task.AssignedRobotId = null;
        }

        Metrics.RecordFailed(task);
        return true;
    }

    /// <summary>
    /// 把尚未绑定机器人的任务放入独立豁免待分发队列。普通AssignIdleRobots
    /// 不再消费该任务；只有注入的绑定事务成功后才登记robot-to-task映射。
    /// </summary>
    public void EnqueueFixedLaneExemptionTask(string taskId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(taskId);
        if (_fixedLaneExemptionPendingQueue is not { } queue)
        {
            throw new InvalidOperationException(
                "当前调度器未装配固定豁免待分发队列。");
        }
        SortingTask task = _tasks.FirstOrDefault(item =>
            string.Equals(
                item.TaskId,
                taskId,
                StringComparison.Ordinal))
            ?? throw new ArgumentException(
                $"未找到任务 {taskId}。",
                nameof(taskId));
        if (task.State is not (
                TaskState.Created or TaskState.AwaitingReassignment)
            || task.AssignedRobotId is not null
            || _robotToTask.Values.Contains(
                taskId,
                StringComparer.Ordinal))
        {
            throw new InvalidOperationException(
                $"任务 {taskId} 已绑定或不在待分发状态。");
        }
        queue.Enqueue(new FixedLaneExemptionPendingDemand(
            task.TaskId,
            _stationServiceCells[task.PickupStationId],
            _fleet.TickCount));
    }

    private static void ResetExecutionOutcomeHandling(SortingTask task)
    {
        task.LastConsumedExecutionOutcomeRobotId = null;
        task.LastConsumedExecutionOutcomeSequence = 0;
        task.LastHandledExecutionFailureRobotId = null;
        task.LastHandledExecutionFailureSequence = 0;
    }

    /// <summary>
    /// 在机器人已无活动任务时清理所有按机器人编号缓存的调度状态。
    /// </summary>
    /// <remarks>
    /// 用于撤车后编号复用。仍存在活动绑定时必须拒绝，调用方应先完成任务释放。
    /// </remarks>
    public bool TryForgetUnassignedRobot(
        string robotId,
        out string? failureReason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        failureReason = null;
        if (_robotToTask.ContainsKey(robotId))
        {
            failureReason =
                $"机器人 {robotId} 仍绑定活动任务，不能清理调度状态。";
            return false;
        }

        _robotPreemptionCounts.Remove(robotId);
        _robotLastPreemptionSeconds.Remove(robotId);
        _robotAssignmentCounts.Remove(robotId);
        _emergencyHeldRobotIds.Remove(robotId);
        if (string.Equals(
                _lastAssignedRobotId,
                robotId,
                StringComparison.Ordinal))
        {
            _lastAssignedRobotId = null;
        }

        return true;
    }

    private GridPosition GetStationServiceCell(
        string stationId,
        StationKind expectedKind)
    {
        Station station = RequireStation(stationId, expectedKind);
        return _stationServiceCells.TryGetValue(
            station.Id,
            out GridPosition serviceCell)
            ? serviceCell
            : throw new InvalidOperationException(
                $"站点 {station.Id} 没有可通行服务格。");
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

    private sealed record DispatchStepStateSnapshot(
        TaskMutableStateSnapshot[] Tasks,
        IReadOnlyDictionary<string, string> RobotToTask,
        IReadOnlyDictionary<string, int> RobotPreemptionCounts,
        IReadOnlyDictionary<string, double> RobotLastPreemptionSeconds,
        IReadOnlyDictionary<string, int> RobotAssignmentCounts,
        string? LastAssignedRobotId,
        int PreemptionCount,
        long NextTaskSequence,
        TaskEventTraceState TaskEvents,
        ThroughputMetricsState Metrics);

    private sealed record TaskMutableStateSnapshot(
        SortingTask Task,
        TaskState State,
        string? AssignedRobotId,
        double? StartedSeconds,
        double? FinishedSeconds,
        double RemainingDwellSeconds,
        string? ReturnStationId,
        GridPosition? ReturnCell,
        double ProgressSeconds,
        GridPosition? LastSeenCell,
        long LastConsumedExecutionOutcomeSequence,
        string? LastConsumedExecutionOutcomeRobotId,
        string? LastFailureCode,
        string? LastFailureDetail,
        string? LastExecutionFailureCode,
        string? LastExecutionFailureDetail,
        string? LastHandledExecutionFailureRobotId,
        long LastHandledExecutionFailureSequence,
        double? DropCompletedSeconds,
        int ExecutionReassignmentCount);

    private sealed record FrozenTaskRoute(
        IReadOnlyList<GridPosition> Approach,
        IReadOnlyList<GridPosition> Delivery);
}
