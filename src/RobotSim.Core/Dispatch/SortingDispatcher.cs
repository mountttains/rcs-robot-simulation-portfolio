using RobotSim.Core.Map;
using RobotSim.Core.Metrics;
using RobotSim.Core.Simulation;
using RobotSim.Core.Sites;
using RobotSim.Core.Tasks;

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
public sealed record DispatchOptions(
    int MaxTasksPerRobot = 1,
    double? NoProgressTimeoutSeconds = 120.0,
    IReadOnlyList<GridPosition>? StandbyCells = null,
    bool RelayAfterDrop = false)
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
    private readonly ITaskExecutionCommandPort _executionPort;
    private readonly List<SortingTask> _tasks = new();
    private readonly Dictionary<string, string> _robotToTask = new(StringComparer.Ordinal);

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
        ITaskExecutionCommandPort? executionPort = null)
    {
        ArgumentNullException.ThrowIfNull(fleet);
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(stations);

        _fleet = fleet;
        _map = map;
        _stations = stations;
        _options = options ?? DispatchOptions.Default;
        _assignmentPolicy = assignmentPolicy ?? new NearestIdleRobotAssignmentPolicy();
        _executionPort = executionPort ?? new FleetTaskExecutionPort(fleet);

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
    public ThroughputMetrics Metrics { get; } = new();

    /// <summary>当前任务分配策略。替换它可在不改状态机的情况下比较候选策略。</summary>
    public ITaskAssignmentPolicy AssignmentPolicy => _assignmentPolicy;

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
    /// 生产路径（<c>SortingSession</c>）必须传，否则会出现「任务取消了车还在跑」。
    /// </param>
    public bool CancelTask(string taskId, double nowSeconds, IReadOnlyList<AgvSnapshot>? snapshots = null)
    {
        SortingTask? task = _tasks.FirstOrDefault(t => t.TaskId == taskId);
        if (task is null || task.IsTerminal)
        {
            return false;
        }

        // 货已交付、只剩回程：取消只放弃回程，车本来就在往待命点走，不动它。
        bool alreadyDelivered = task.State == TaskState.Returning;

        TaskTransition transition = TaskStateMachine.TryTransition(task, TaskState.Cancelled, nowSeconds);
        if (!transition.Accepted)
        {
            return false;
        }

        if (!alreadyDelivered && snapshots is not null && task.AssignedRobotId is { } robotId)
        {
            foreach (AgvSnapshot robot in snapshots)
            {
                if (string.Equals(robot.RobotId, robotId, StringComparison.Ordinal))
                {
                    // 就地驻车：目标设成当前所在格，下一 tick 即进入 Arrived，
                    // 既不再移动，也能按空闲车被重新分配。
                    Handoff(task, robotId, robot.Cell, TaskExecutionPhase.Park);
                    break;
                }
            }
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
        //
        // Arrived 也算可分配：机器人到达目标格后会**永久**停在 Arrived 直到下一次 SetGoal
        // （见 FleetSimulation.TryAdvanceDispatch），而本类释放任务时并不清目标。
        // 只认 Idle 会让「做完一个任务的车」再也接不到活——流水线只跑得动第一单。
        // 判据里排除了仍持有任务的车，所以 Arrived 一定是「已交付、无任务」的真实空闲。
        List<AgvSnapshot> idle = snapshots
            .Where(s => (s.State == DispatchState.Idle || s.State == DispatchState.Arrived)
                        && !_robotToTask.ContainsKey(s.RobotId))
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

            string? selectedId = _assignmentPolicy.SelectRobot(
                new TaskAssignmentRequest(task, target, idle));
            if (selectedId is null)
            {
                break;
            }

            int selectedIndex = idle.FindIndex(
                s => string.Equals(s.RobotId, selectedId, StringComparison.Ordinal));
            if (selectedIndex < 0)
            {
                throw new InvalidOperationException(
                    $"任务分配策略返回了非空闲机器人 {selectedId}。");
            }

            AgvSnapshot best = idle[selectedIndex];
            idle.RemoveAll(s => s.RobotId == best.RobotId);

            task.AssignedRobotId = best.RobotId;
            _robotToTask[best.RobotId] = task.TaskId;

            TaskStateMachine.TryTransition(task, TaskState.Assigned, nowSeconds);
            TaskStateMachine.TryTransition(task, TaskState.ToPickup, nowSeconds);

            // 分配完成才下发目标。下发与状态迁移必须成对，否则会出现
            // 「任务说在去上货，但车没动」或反过来的不一致。
            Handoff(task, best.RobotId, pickup.Cell, TaskExecutionPhase.ToPickup);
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
                    Station drop = RequireStation(task.DropStationId, StationKind.Drop);
                    TaskStateMachine.TryTransition(task, TaskState.ToDrop, nowSeconds);
                    Handoff(task, robotId, drop.Cell, TaskExecutionPhase.ToDrop);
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
            TaskTransition started = TaskStateMachine.TryTransition(task, TaskState.Returning, nowSeconds);
            if (!started.Accepted)
            {
                return;
            }

            task.ReturnStationId = target.StationId;
            task.ReturnCell = target.Cell;
            Handoff(task, robot.RobotId, target.Cell, TaskExecutionPhase.Return);

            // 注意此处**不**释放任务占用：机器人还在忙，此时放它去接新任务会让
            // 它带着没走完的回流目标去取货，两个目标互相覆盖。
            return;
        }

        CompleteTask(task, nowSeconds);
    }

    private void TryFinishReturn(SortingTask task, AgvSnapshot robot, double nowSeconds)
    {
        if (task.ReturnCell is not { } cell)
        {
            // 状态与数据不一致（不应发生）：按已交付收尾，避免任务永远挂着。
            CompleteTask(task, nowSeconds);
            return;
        }

        // 站点型目标可能在执行中被移除（换场地）；待命格没有这一层，
        // 但两者统一到 ReturnCell 后判断方式一致：目标格没了就就地收尾。
        if (task.ReturnStationId is { } stationId && _stations.FindById(stationId) is null)
        {
            CompleteTask(task, nowSeconds);
            return;
        }

        // 与去上货/卸货同一判据：Arrived 且实际在目标格，不看命令是否下发。
        if (robot.State != DispatchState.Arrived || robot.Cell != cell)
        {
            return;
        }

        CompleteTask(task, nowSeconds);
    }

    /// <summary>按已完成收尾：计产能并释放机器人。</summary>
    /// <returns>迁移未被接受（例如已是终态）时返回 false，此时未计产能、未释放机器人。</returns>
    private bool CompleteTask(SortingTask task, double nowSeconds)
    {
        TaskTransition transition = TaskStateMachine.TryTransition(task, TaskState.Completed, nowSeconds);
        if (!transition.Accepted)
        {
            return false;
        }

        // 只有迁移被接受才计产能，且 Metrics 内部还有一层去重。
        // 两道保险是刻意的：产能虚高在界面上看不出来，代价最大。
        Metrics.RecordCompleted(task);
        ReleaseRobot(task);
        return true;
    }

    /// <summary>
    /// 卸货完成后尝试把同一台车直接投入下一单，跳过回流空驶。
    /// </summary>
    /// <returns>已接下下一单返回 true（当前单已按完成收尾）；队列里没有可接的单返回 false。</returns>
    /// <remarks>
    /// <para>
    /// **为什么先收尾再分配**：只有 <see cref="CompleteTask"/> 里的 <c>ReleaseRobot</c>
    /// 能清掉当前单对机器人的占用，之后同一台车才是「无任务」的空闲车。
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

        if (!CompleteTask(current, nowSeconds))
        {
            return false;
        }

        Station pickup = RequireStation(next.PickupStationId, StationKind.Pickup);

        next.AssignedRobotId = robot.RobotId;
        _robotToTask[robot.RobotId] = next.TaskId;

        TaskStateMachine.TryTransition(next, TaskState.Assigned, nowSeconds);
        TaskStateMachine.TryTransition(next, TaskState.ToPickup, nowSeconds);

        // 分配与下发成对，与 AssignIdleRobots 保持一致：否则会出现
        // 「任务说在去上货，但车没动」或反过来的不一致。
        Handoff(next, robot.RobotId, pickup.Cell, TaskExecutionPhase.ToPickup);
        return true;
    }

    /// <summary>从待分配任务里挑离当前卸货口最近的一单。</summary>
    /// <remarks>
    /// <para>
    /// **必须排除已被占用的上料站**：实测 12 车 24 单场景里，不加这一层的接力版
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

        var busyPickups = new HashSet<string>(StringComparer.Ordinal);
        foreach (SortingTask other in _tasks)
        {
            if (ReferenceEquals(other, current) || other.IsTerminal)
            {
                continue;
            }

            if (other.State is TaskState.ToPickup or TaskState.Picking)
            {
                busyPickups.Add(other.PickupStationId);
            }
        }

        SortingTask? best = null;
        SortingTask? bestFallback = null;
        int bestDistance = int.MaxValue;
        int bestFallbackDistance = int.MaxValue;

        foreach (SortingTask candidate in _tasks)
        {
            if (ReferenceEquals(candidate, current) || candidate.State != TaskState.Created)
            {
                continue;
            }

            Station pickup = RequireStation(candidate.PickupStationId, StationKind.Pickup);

            int distance = Math.Abs(pickup.Cell.Row - drop.Cell.Row)
                           + Math.Abs(pickup.Cell.Column - drop.Cell.Column);

            // 上料站已被别人占着：记入备选但不首选。
            // **不直接排除**：任务池可能全部指向同一个上料站，
            // 那时排除等于「宁可不干活」，车反而要空驶回待命格再被分配过来。
            if (busyPickups.Contains(candidate.PickupStationId))
            {
                if (IsBetter(candidate, distance, bestFallback, bestFallbackDistance))
                {
                    bestFallback = candidate;
                    bestFallbackDistance = distance;
                }

                continue;
            }

            if (IsBetter(candidate, distance, best, bestDistance))
            {
                best = candidate;
                bestDistance = distance;
            }
        }

        return best ?? bestFallback;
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

    /// <summary>回流目标：一个格，外加「它来自哪个站点」（待命格没有站点编号）。</summary>
    private readonly record struct ReturnTarget(GridPosition Cell, string? StationId);

    /// <summary>
    /// 解析回流目标：配了固定待命格就用待命格，否则退回「最近充电位 → 最近等待区」。
    /// </summary>
    /// <returns>null 表示既无待命格也无可用站点，调用方应就地收尾。</returns>
    private ReturnTarget? ResolveReturnTarget(SortingTask task, IReadOnlyList<AgvSnapshot> snapshots)
    {
        Station drop = RequireStation(task.DropStationId, StationKind.Drop);

        if (_standbyCells.Length > 0)
        {
            return new ReturnTarget(NearestStandbyCell(drop.Cell, task, snapshots), StationId: null);
        }

        // 待命格为空时完全退回原有逻辑，行为与改造前一致。
        if (NearestStation(drop.Cell, StationKind.Charging) is { } charging)
        {
            return new ReturnTarget(charging.Cell, charging.Id);
        }

        if (NearestStation(drop.Cell, StationKind.Parking) is { } parking)
        {
            return new ReturnTarget(parking.Cell, parking.Id);
        }

        return null;
    }

    /// <summary>
    /// 从固定待命格里挑离 <paramref name="from"/> 最近的、尚未被占用的格。
    /// </summary>
    /// <remarks>
    /// <para>
    /// **必须排除已被占用的格**：待命格改成固定格就是为了让多车各停各位，
    /// 若两台车算出同一个最近格，回流又退化成在一个格口排队，改造没有意义。
    /// </para>
    /// <para>
    /// 占用有两个来源，缺一不可：
    /// <list type="number">
    ///   <item>正在回流的任务已认领的格（否则同 tick 多车会选中同一格）；</item>
    ///   <item>任意机器人当前所在格（否则后完成的车会把车开到前车身上）。</item>
    /// </list>
    /// 只看前者在单车测试里也能过，但多车接连完工时就会撞格。
    /// </para>
    /// <para>
    /// **全部被占用时退回最近格而不是就地收尾**：占满只是拥挤，不是故障，
    /// 排队比「放弃回流把车丢在卸货口」更接近现场做法。这不算新增兜底分支——
    /// 判据仍然是「有一个格要去」，只是格被先到的车占了。
    /// </para>
    /// <para>
    /// **同距离时按 (Row, Column) 序数排序**：待命格没有站点编号，
    /// 只能靠坐标定序；用遍历顺序会随配置列表的书写顺序变化，不可复现。
    /// </para>
    /// </remarks>
    private GridPosition NearestStandbyCell(
        GridPosition from,
        SortingTask task,
        IReadOnlyList<AgvSnapshot> snapshots)
    {
        var claimed = new HashSet<GridPosition>();

        foreach (SortingTask other in _tasks)
        {
            if (ReferenceEquals(other, task) || other.State != TaskState.Returning)
            {
                continue;
            }

            if (other.ReturnCell is { } cell)
            {
                claimed.Add(cell);
            }
        }

        foreach (AgvSnapshot robot in snapshots)
        {
            claimed.Add(robot.Cell);
        }

        var free = new List<GridPosition>(_standbyCells.Length);
        foreach (GridPosition cell in _standbyCells)
        {
            if (!claimed.Contains(cell))
            {
                free.Add(cell);
            }
        }

        IReadOnlyList<GridPosition> candidates = free.Count > 0 ? free : _standbyCells;

        return candidates
            .OrderBy(c => Math.Abs(c.Row - from.Row) + Math.Abs(c.Column - from.Column))
            .ThenBy(c => c.Row)
            .ThenBy(c => c.Column)
            .First();
    }

    /// <summary>按站点类型选最近的站点格。仅用于未配置待命格的退化路径。</summary>
    private Station? NearestStation(GridPosition from, StationKind kind) =>
        _stations.GetByKind(kind)
            .Where(s => _map.IsWalkable(s.Cell))
            .OrderBy(s => Math.Abs(s.Cell.Row - from.Row) + Math.Abs(s.Cell.Column - from.Column))
            .ThenBy(s => s.Id, StringComparer.Ordinal)
            .FirstOrDefault();

    /// <summary>记录机器人是否发生了可观察的位移进展。</summary>
    private static void TrackProgress(SortingTask task, AgvSnapshot robot, double nowSeconds)
    {
        if (task.LastSeenCell == robot.Cell)
        {
            return;
        }

        task.LastSeenCell = robot.Cell;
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

        if (task.State is not (TaskState.ToPickup or TaskState.ToDrop or TaskState.Returning))
        {
            return false;
        }

        return nowSeconds - task.ProgressSeconds >= limit;
    }

    private void OnTimeout(SortingTask task, AgvSnapshot robot, double nowSeconds)
    {
        // 回流中超时说明货已交付、只是回程走不通。判 Failed 会把一次成功的分拣
        // 记成失败，产能虚低；这里按已完成收尾，只放弃回流。
        if (task.State == TaskState.Returning)
        {
            CompleteTask(task, nowSeconds);
            ParkInPlace(robot, task);
            return;
        }

        Fail(task, nowSeconds);

        // 超时往往正是因为目标不可达或被长期占用。只释放任务占用不够：
        // 机器人会继续朝那个走不通的目标挤，占用顺着任务转移到下一单。
        // 让它就地驻车，路径与预约一并作废。
        ParkInPlace(robot, task);
    }

    /// <summary>把机器人目标改成它当前所在格，等价于「就地停住」。</summary>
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
    private void ParkInPlace(AgvSnapshot robot, SortingTask task)
    {
        GridPosition target = robot.Cell;

        if (_standbyCells.Length > 0 && _stations.FindByCell(robot.Cell) is not null)
        {
            target = _standbyCells
                .OrderBy(c => Math.Abs(c.Row - robot.Cell.Row) + Math.Abs(c.Column - robot.Cell.Column))
                .ThenBy(c => c.Row)
                .ThenBy(c => c.Column)
                .First();
        }

        Handoff(task, robot.RobotId, target, TaskExecutionPhase.Park);
    }

    private void Handoff(
        SortingTask task,
        string robotId,
        GridPosition goal,
        TaskExecutionPhase phase) =>
        _executionPort.Handoff(new TaskExecutionHandoff(
            task.TaskId,
            robotId,
            goal,
            phase));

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

        if (!_robotToTask.TryGetValue(robotId, out string? taskId))
        {
            return false;
        }

        _robotToTask.Remove(robotId);

        SortingTask? task = _tasks.FirstOrDefault(t => t.TaskId == taskId);
        if (task is null || task.IsTerminal)
        {
            return true;
        }

        TaskTransition transition = TaskStateMachine.TryTransition(task, TaskState.Failed, nowSeconds);
        if (transition.Accepted)
        {
            Metrics.RecordFailed(task);
        }

        return true;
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
