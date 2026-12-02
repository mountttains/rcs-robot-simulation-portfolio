using RobotSim.Core.Dispatch;
using RobotSim.Core.Map;
using RobotSim.Core.Metrics;
using RobotSim.Core.Pathfinding;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;
using RobotSim.Core.Sites;
using RobotSim.Core.Tasks;
using RobotSim.Core.Traffic;

namespace RobotSim.WinForms.Simulation;

/// <summary>
/// 分拣演示场景：把一个 <see cref="ShowcaseVenue"/> 装成可推进的仿真。
/// </summary>
/// <remarks>
/// <para>
/// **为什么单独一层而不写在表单里**：装配顺序有硬约束（站点必须与地图相容、
/// 待命格必须可通行、机器人初始位姿不能压在障碍上），写在 <c>MainForm</c> 里
/// 就只能在启动瞬间才被检验。独立出来后可以脱离窗口单独构造，便于将来加自动化判据。
/// </para>
/// <para>
/// 本类**不做**时间推进调度以外的决策，也不碰 UI：它只负责把 Core 的零件按正确顺序装好。
/// 换场地时重建整个对象，而不是在原对象上就地改——场馆里的机器人、任务、预约表
/// 都绑定在旧地图的格坐标上，就地改会留下一批指向不存在的格的状态。
/// </para>
/// </remarks>
public sealed class SortingScenario
{
    /// <summary>默认车辆数。</summary>
    /// <remarks>
    /// 20 台是为了把「多机」跑成真问题：4 台时四台各停各位、路线几乎不交叉，
    /// 交通层几乎没有机会被触发，调度与防撞的行为都看不出来。
    /// 代价是场地可能坐不下：起始格不够时构造会抛异常，这比默默减车好——
    /// 偷偷少放几台会让「为什么只有 15 台」这种问题查很久。
    /// </remarks>
    public const int DefaultRobotCount = 20;

    /// <summary>默认加速度，单位 m/s²。设计方案把默认加速度列为待确认项，此处显式声明为场景参数。</summary>
    public const double DefaultAccelerationMps2 = 2.0;

    /// <summary>默认角速度，单位 度/秒。转向按匀速处理，不设角加速度。</summary>
    public const double DefaultAngularSpeedDegPerSec = 90.0;

    /// <summary>
    /// 自动补单的最小间隔，单位秒（仿真时间）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 这一版从 6 秒降到 1 秒，并改成「一次补到空闲车数量」。原因见
    /// <see cref="TryIssueTask"/>：间隔 6 秒 + 每轮只补 1 单，在 20 台车的场地上
    /// 等于让 95% 的车长期无活可干，用户看到的现象就是「派发不是同时的，
    /// 别的车要等很久才出发」。
    /// </para>
    /// <para>
    /// 仍然保留间隔而不是每 tick 都补：补单本身要抛站点、建任务，
    /// 每 tick 都跑属于纯浪费；1 秒足够跟上车辆周转，又不会让待分配队列被瞬间灌满。
    /// </para>
    /// </remarks>
    public const double TaskIssueIntervalSeconds = 1.0;

    /// <summary>
    /// 未完成任务数下限。实际上限取 <see cref="MaxOpenTasksFor"/>(车辆数)，保证每台车都能持一单。
    /// </summary>
    /// <remarks>
    /// 早前这里是硬上限 12，而默认车队 20 台。后果是无论车有多少，
    /// 同时最多只有 12 台能接活，剩下 8 台永远闲置——这与「效率为主」直接冲突。
    /// 现在 12 只作为低车数时的下限，避免 1 台车时也允许 12 单堆积。
    /// </remarks>
    public const int MaxOpenTasks = 12;

    /// <summary>
    /// 每台车预留的待分配任务数（队列深度）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// **不能只按「空闲车数」补单**：车全在忙时没有空闲车，补单量为 0，
    /// 于是「卸货完成那一刻队列里一个待分配任务都没有」成为稳态。
    /// 结果是每台车卸完货都必须空驶回待命格，再等下一 tick 才能接单——
    /// 在示例场地上这趟回程约 28 格，跟一单的有效行程同量级。
    /// </para>
    /// <para>
    /// 取 2 而不是更大：20 台车开局同时出发、也会同时完工，
    /// 缓冲区至少得满一台车一个备选，否则第一波就会有一半的车还是得回流。
    /// 再放大没有额外收益（每个机器人只需要「离卸货口最近的一单」），
    /// 却会让任务创建到开工的等待变长——`平均周期` 是从创建时刻算的，
    /// 队列越深这个指标越虚高。
    /// </para>
    /// </remarks>
    public const int QueueDepthPerRobot = 2;

    private readonly SortingDispatcher _dispatcher;
    private readonly ManualControlCommandService _manualControl;
    private readonly SortingCommandService _commands;
    private readonly GridPosition[] _standbyCells;
    private readonly DispatchOptions _dispatchOptions;

    private double _maxSpeedMps;
    private double _angularSpeedDegPerSec;
    private double _nextIssueSeconds;

    public SortingScenario(
        ShowcaseVenue? venue = null,
        int robotCount = DefaultRobotCount,
        double accelerationMps2 = DefaultAccelerationMps2,
        double angularSpeedDegPerSec = DefaultAngularSpeedDegPerSec,
        PathfindingAlgorithm pathfindingAlgorithm = PathfindingAlgorithm.AStar)
    {
        if (robotCount < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(robotCount), robotCount, "车辆数至少为 1。");
        }

        Venue = venue ?? ShowcaseVenue.All[0];
        Map = Venue.Map;
        Stations = Venue.Stations;

        _standbyCells = Venue.StandbyCells.ToArray();
        _maxSpeedMps = RobotDefaults.MaxSpeedMps;
        _angularSpeedDegPerSec = angularSpeedDegPerSec;

        // 交通层用「效率优先」参数组，不用历史默认值。
        //
        // 历史默认（整段独占 + 80 tick 退让冷却 + 严格退让判据）在 20 台车的场地上
        // 表现为「一冲突就双方静止，几十秒后才判停」。效率优先组做三件事：
        // ① 退让冷却从 80 tick 降到 20 tick（1 秒），互锁能在几 tick 内解开；
        // ② 退让允许落到对方还没走到的格；
        // ③ 失败态 3 秒后自动重试，而不是永久报废。
        // **预约粒度仍是整段**（`SegmentReservationCells = 0`）：视窗 3/5/8 格实测为
        // 负优化，数据与根因见 `FleetTuningOptions.EfficiencyFirst` 注释。
        // 以上都是**方向性调整，未做 A/B 标定**，参数值取自 FleetTuningOptions 的注释说明。
        Fleet = new FleetSimulation(
            Map,
            new IntersectionMap(Map),
            RobotDefaults.SimulationStepSeconds,
            FleetTuningOptions.EfficiencyFirst,
            new PathfinderPlanner(pathfindingAlgorithm));

        AdmitRobots(robotCount, accelerationMps2, angularSpeedDegPerSec);

        _dispatchOptions = new DispatchOptions(
            MaxTasksPerRobot: 1,
            NoProgressTimeoutSeconds: 120.0,
            StandbyCells: _standbyCells,

            // **接力当前不默认启用**。`RelayThroughputProbe` 实测（20 车 / 24 单 / 12000 tick）：
            // 关闭接力完成 21 单、每单 43.3 m；开启接力完成 20 单、每单 39.2 m。
            // 「少跑」与「多完成」在本场景不是同一个目标，没有足够依据把它设为默认，
            // 因此先回到关闭（每单完成后经回流再到下一单），代码能力保留为候选。
            RelayAfterDrop: false);

        _dispatcher = new SortingDispatcher(Fleet, Map, Stations, _dispatchOptions);
        _manualControl = new ManualControlCommandService(Fleet, () => _dispatcher.Tasks);
        _commands = new SortingCommandService(Fleet, Stations, _dispatcher);
    }

    /// <summary>当前场地。</summary>
    public ShowcaseVenue Venue { get; }

    /// <summary>场地地图。与画布的 <c>Map</c> 是同一个实例。</summary>
    public GridMap Map { get; }

    /// <summary>场地站点表。</summary>
    public StationMap Stations { get; }

    /// <summary>多机引擎。</summary>
    public FleetSimulation Fleet { get; }

    /// <summary>分拣任务调度器，同时持有产能统计。</summary>
    public SortingDispatcher Dispatcher => _dispatcher;

    /// <summary>业务区域表。当前只承载结构，不含调度语义。</summary>
    public ZoneMap Zones => Venue.Zones;

    /// <summary>待命格（充电位所在格）。回流目标从这里挑。</summary>
    public IReadOnlyList<GridPosition> StandbyCells => _standbyCells;

    /// <summary>是否启用自动补单。关闭后只跑已在队列里的任务。</summary>
    public bool AutoIssueEnabled { get; private set; } = true;

    /// <summary>配置自动补单策略。</summary>
    public SortingCommandResult ConfigureAutoIssue(bool enabled)
    {
        AutoIssueEnabled = enabled;
        return SortingCommandResult.Accepted;
    }

    /// <summary>加速度当前取值。</summary>
    public double AccelerationMps2 { get; private set; } = DefaultAccelerationMps2;

    /// <summary>已推进的仿真时间，单位秒。</summary>
    public double SimulatedSeconds => Fleet.GetSnapshot().SimulatedSeconds;

    /// <summary>当前场景的累计运行指标，供统计页与实验导出读取。</summary>
    public FleetRuntimeMetrics RuntimeMetrics => Fleet.GetRuntimeMetrics();

    /// <summary>
    /// 把一台车加入车队：自动分配下一个可用编号，并在空闲待命格（无空位时退到全图空可通行格）上放下。
    /// </summary>
    /// <returns>新车的机器人编号。</returns>
    /// <remarks>
    /// <para>
    /// 起始格选择必须避开占用表。旧实现用 <c>index % length</c> 取待命格，
    /// 车数超过待命格数时直接撞格，而 <see cref="FleetSimulation.AddRobot"/> 会抛异常，
    /// 报错信息却是「起始格已被占用」——与真正的起因（待命格不够）脱节。
    /// </para>
    /// <para>
    /// 空位搜索顺序：待命格（充电位）→ 其余可通行格。优先待命格是为了让新车回流的默认位置合理；
    /// 待命格全满时允许占用普通通道格，否则「加第 5 台车」在只有 4 个充电位的场地上永远失败。
    /// </para>
    /// </remarks>
    public bool TryAddRobot(out string? robotId, out string? failureReason)
    {
        GridPosition? startCell = FindFreeStartCell();
        if (startCell is not { } cell)
        {
            robotId = null;
            failureReason = "场地已无可用的空闲格，无法再加入车辆。";
            return false;
        }

        robotId = NextRobotId();
        WorldPosition center = Map.GetCellCenter(cell);

        var robot = new AgvRobot(
            robotId,
            new Pose2D(center.XMeters, center.YMeters, 0.0),
            RobotDefaults.MaxSpeedMps,
            AccelerationMps2,
            _angularSpeedDegPerSec);

        Fleet.AddRobot(robot);
        failureReason = null;
        return true;
    }

    /// <summary>兼容直接调用者：失败时抛异常，界面应使用 <see cref="TryAddRobot"/>。</summary>
    public string AddRobot()
    {
        if (!TryAddRobot(out string? robotId, out string? failureReason))
        {
            throw new InvalidOperationException(failureReason);
        }

        return robotId!;
    }

    /// <summary>下一个可用机器人编号。已占用编号不重复使用，避免界面上的历史引用指向新车。</summary>
    private string NextRobotId()
    {
        var used = new HashSet<string>(Fleet.Robots.Select(r => r.RobotId), StringComparer.Ordinal);

        for (int i = 1; ; i++)
        {
            string candidate = $"R{i:00}";
            if (!used.Contains(candidate))
            {
                return candidate;
            }
        }
    }

    /// <summary>
    /// 找一个没被任何机器人占用的可通行格。待命格优先，其次按「到最近待命格的距离」由近及远。
    /// </summary>
    /// <remarks>
    /// <para>
    /// **不能按 (0,0) 起逐行扫描**：车数超过待命格数时（默认 20 台而充电位只有 4 个），
    /// 逐行扫描会把 15 台车整整齐齐码在左上角，既不真实也挡住上料口。
    /// 按距离排序后，多出来的车会自然围着待命区散开，视觉与业务都合理。
    /// </para>
    /// <para>
    /// 距离用曼哈顿距离而不是直线距离：网格上两者的排序差异很小，
    /// 而曼哈顿距离不需要开平方，标量开销更低。
    /// </para>
    /// </remarks>
    private GridPosition? FindFreeStartCell()
    {
        foreach (GridPosition cell in _standbyCells)
        {
            if (Map.IsWalkable(cell) && !Fleet.IsCellOccupied(cell))
            {
                return cell;
            }
        }

        // 待命格全满：按到最近待命格的曼哈顿距离由近及远挑第一个空格。
        // 待命格本身可能全部被占，此时它们仍是合理的「几何中心」参照点。
        GridPosition? best = null;
        int bestDistance = int.MaxValue;

        for (int row = 0; row < Map.Rows; row++)
        {
            for (int column = 0; column < Map.Columns; column++)
            {
                var cell = new GridPosition(row, column);

                if (!Map.IsWalkable(cell) || Fleet.IsCellOccupied(cell))
                {
                    continue;
                }

                int distance = MinManhattanToStandby(cell);
                if (distance >= bestDistance)
                {
                    continue;
                }

                bestDistance = distance;
                best = cell;
            }
        }

        return best;
    }

    /// <summary>到最近的待命格的曼哈顿距离。待命格为空时退化为到地图中心。</summary>
    private int MinManhattanToStandby(GridPosition cell)
    {
        if (_standbyCells.Length == 0)
        {
            return Math.Abs(cell.Row - (Map.Rows / 2)) + Math.Abs(cell.Column - (Map.Columns / 2));
        }

        int best = int.MaxValue;

        foreach (GridPosition standby in _standbyCells)
        {
            int distance = Math.Abs(cell.Row - standby.Row) + Math.Abs(cell.Column - standby.Column);
            if (distance < best)
            {
                best = distance;
            }
        }

        return best;
    }

    /// <summary>
    /// 车间初始位置：取各待命格。多台车各占一格，不会开局就叠在一起。
    /// </summary>
    /// <remarks>
    /// 车数超过待命格数时不能再用取模——那样两台车会拿到同一格，<see cref="FleetSimulation.AddRobot"/>
    /// 现在会直接抛异常。改为「按顺序取空闲待命格，取完退到全图空可通行格」。
    /// </remarks>
    private GridPosition StartCellFor(int index)
    {
        if (index < _standbyCells.Length && !Fleet.IsCellOccupied(_standbyCells[index]))
        {
            return _standbyCells[index];
        }

        return FindFreeStartCell()
            ?? throw new InvalidOperationException($"场地已无空闲格可安置第 {index + 1} 台车。");
    }

    private void AdmitRobots(int robotCount, double accelerationMps2, double angularSpeedDegPerSec)
    {
        AccelerationMps2 = accelerationMps2;

        for (int i = 0; i < robotCount; i++)
        {
            GridPosition startCell = StartCellFor(i);
            WorldPosition center = Map.GetCellCenter(startCell);

            // 朝向取正东（θ=0），与地图 +X 一致，开局不需要先转 90°。
            var robot = new AgvRobot(
                $"R{i + 1:00}",
                new Pose2D(center.XMeters, center.YMeters, 0.0),
                RobotDefaults.MaxSpeedMps,
                accelerationMps2,
                angularSpeedDegPerSec);

            Fleet.AddRobot(robot);
        }
    }

    /// <summary>
    /// 推进一帧：先让引擎走一步，再把新快照交给调度器推进任务与补单。
    /// </summary>
    /// <remarks>
    /// 顺序不能反：调度器要做的事是「看机器人现在在哪，然后决定下一步去哪」。
    /// 若先调调度器，它读到的是上一帧的位置，任务状态与实际位置会错开一帧，
    /// 表现为「任务说已到站，但车还在半路」。
    /// </remarks>
    public void Step()
    {
        Fleet.Step();
        AdvanceBusiness(Fleet.GetSnapshot());
    }

    /// <summary>
    /// 在车队已经推进后推进自动补单与任务调度。仅供场景宿主或直接测试调用。
    /// </summary>
    public void AdvanceBusiness(FleetSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        if (AutoIssueEnabled)
        {
            TryIssueTask(snapshot, snapshot.SimulatedSeconds);
        }

        _dispatcher.Step(
            snapshot.Robots,
            RobotDefaults.SimulationStepSeconds,
            snapshot.SimulatedSeconds);
    }

    /// <summary>采集当前场景的完整不可变投影。必须在场景所有者线程调用。</summary>
    public SortingRuntimeSnapshot CaptureRuntimeSnapshot(long version) =>
        SortingRuntimeSnapshot.Capture(
            version,
            Fleet,
            _dispatcher,
            AutoIssueEnabled,
            CaptureExecutionProfile());

    /// <summary>采集当前实际生效的配置，供实验记录与后续实验比较使用。</summary>
    private ExperimentExecutionProfile CaptureExecutionProfile()
    {
        var mapSummary = new ExperimentMapSummary(
            Map.Rows,
            Map.Columns,
            Map.CellSizeMeters,
            Map.ObstacleCount,
            (Map.Rows * Map.Columns) - Map.ObstacleCount,
            Stations.Count,
            Zones.Count);

        var taskProfile = new ExperimentTaskProfile(
            _dispatchOptions.MaxTasksPerRobot,
            _dispatchOptions.NoProgressTimeoutSeconds is { } timeout && double.IsFinite(timeout)
                ? timeout
                : null,
            _standbyCells.Length,
            _dispatchOptions.RelayAfterDrop,
            AutoIssueEnabled);

        return new ExperimentExecutionProfile(
            Venue.Id,
            Venue.Name,
            Venue.GenerationSeed,
            mapSummary,
            Fleet.Robots.Count,
            Fleet.PathPlanner.Algorithm.ToString(),
            Fleet.Traffic.GetType().Name,
            Fleet.Tuning,
            taskProfile,
            _maxSpeedMps,
            AccelerationMps2,
            _angularSpeedDegPerSec);
    }

    /// <summary>
    /// 按固定间隔补单：轮流配对（上料 Pi → 格口 Dj），不随机。
    /// </summary>
    /// <remarks>
    /// 用轮转而不用随机：演示要可复现，同一时刻按同一按钮必须得到同一组任务。
    /// 配对时错开序号，使路线交叉而不是全平行——平行路线永远不会产生拥堵，
    /// 交通管控是否起作用就看不出来。
    /// </remarks>
    private void TryIssueTask(FleetSnapshot snapshot, double nowSeconds)
    {
        if (nowSeconds + 1e-9 < _nextIssueSeconds)
        {
            return;
        }

        _nextIssueSeconds = nowSeconds + TaskIssueIntervalSeconds;

        int openTasks = 0;
        foreach (var task in _dispatcher.Tasks)
        {
            if (!task.IsTerminal)
            {
                openTasks++;
            }
        }

        // 按缺口补齐到队列深度，与「现在有几台车空着」无关。
        //
        // 早前每轮固定 1 单（间隔 6 秒），第 20 台车要等到第 114 秒才有活；
        // 后来又改成「补到空闲车数」，仍留下一个稳态缺口：车全在忙时补单量为 0，
        // 于是任何一台卸完货那一刻队列都是空的，只能空驶回待命格。
        // 现在按「车辆数 × 队列深度」补，保证卸货完成时队列里一定有候选可接力。
        int issueCount = Math.Max(MaxOpenTasksFor(snapshot.Robots.Count) - openTasks, 0);
        for (int i = 0; i < issueCount; i++)
        {
            if (!TryIssueNextTask(nowSeconds))
            {
                break;
            }
        }
    }

    /// <summary>
    /// 未完成任务数的实际上限：至少 <see cref="MaxOpenTasks"/>，且不低于「车辆数 × 队列深度」。
    /// </summary>
    /// <remarks>
    /// 上限的意义是「别让队列无限增长」，而不是「限制有多少车能干活」。
    /// 下限保证小车队不会让队列无限堆积，上限保证大车队每台车都有备选单可接。
    /// </remarks>
    private static int MaxOpenTasksFor(int robotCount) =>
        Math.Max(MaxOpenTasks, robotCount * QueueDepthPerRobot);

    /// <summary>
    /// 补一单；站点表为空等构造性错误时返回 false 而不是抛出，避免打断仿真帧。
    /// </summary>
    private bool TryIssueNextTask(double nowSeconds)
    {
        return _commands.TryIssueTask(nowSeconds, out _).IsAccepted;
    }

    /// <summary>人工补一单，返回受理结果与创建出的任务编号。</summary>
    public SortingCommandResult TryIssueManualTask(out string? taskId) =>
        _commands.TryIssueTask(Fleet.GetSnapshot().SimulatedSeconds, out taskId);

    /// <summary>按外部指定的上料站/格口创建任务；不改变外部系统的身份与幂等语义。</summary>
    public SortingCommandResult TryIssueTask(
        string pickupStationId,
        string dropStationId,
        out string? taskId)
    {
        taskId = null;
        Station? pickup = Stations.FindById(pickupStationId);
        Station? drop = Stations.FindById(dropStationId);
        if (pickup?.Kind != StationKind.Pickup || drop?.Kind != StationKind.Drop)
        {
            return SortingCommandResult.Reject(
                SortingCommandFailure.MissingStations,
                "上料站或卸货站不存在或类型不符。");
        }

        taskId = _dispatcher.CreateTask(
            pickup.Id,
            drop.Id,
            Fleet.GetSnapshot().SimulatedSeconds).TaskId;
        return SortingCommandResult.Accepted;
    }

    /// <summary>兼容直接调用者：失败时抛异常，界面应使用 <see cref="TryIssueManualTask"/>。</summary>
    public string IssueManualTask()
    {
        SortingCommandResult result = TryIssueManualTask(out string? taskId);
        if (!result.IsAccepted)
        {
            throw new InvalidOperationException(result.Reason);
        }

        return taskId!;
    }

    /// <summary>
    /// 查这台车手上是否有未终结的任务。权威判定规则位于 <see cref="ManualTakeoverPolicy"/>。
    /// </summary>
    /// <param name="robotId">机器人编号。</param>
    /// <param name="activeTask">找到的非终态任务；没有时为 null。</param>
    /// <param name="reason">拒绝人工接管时给人看的一句话，形如「T0003 去卸货」；没有任务时为 null。</param>
    /// <returns>确实持有未终结任务返回 true。</returns>
    /// <remarks>
    /// <para>
    /// **为什么需要这条判定**：手动转向、手动前进、人工直连都会清掉 Fleet 的目标与路径
    ///（见 <c>FleetSimulation.ClearPlanForManualTakeover</c>），但任务层仍认为这台车在执行任务。
    /// 结果是任务停在原地等无进展超时，操作者只看到「车不动了，任务也没失败」。
    /// </para>
    /// <para>
    /// 判据是「任务未终结且绑定这台车」，与调度器的「空闲且不持有任务才可分配」是同一口径的两面。
    /// 取消任务会立刻让本查询返回 false，因此「先取消任务、再人工接管」这条路径天然成立。
    /// </para>
    /// </remarks>
    public bool TryFindActiveTaskForRobot(
        string robotId,
        out SortingTask? activeTask,
        out string? reason)
    {
        ManualTakeoverDecision decision =
            ManualTakeoverPolicy.Evaluate(robotId, _dispatcher.Tasks);
        if (decision.IsAllowed)
        {
            activeTask = null;
            reason = null;
            return false;
        }

        activeTask = _dispatcher.Tasks.First(task => task.TaskId == decision.BlockingTaskId);
        reason = $"{activeTask.TaskId} {TaskStateText.Describe(activeTask.State)}";
        return true;
    }

    /// <summary>查询指定机器人是否允许被人工接管。</summary>
    public ManualTakeoverDecision EvaluateManualTakeover(string robotId) =>
        _manualControl.EvaluateManualTakeover(robotId);

    /// <summary>设置人工路径目标；任务车在命令进入 Fleet 前被拒绝。</summary>
    public bool TrySetManualGoal(
        string robotId,
        GridPosition goal,
        out ManualTakeoverDecision takeover)
    {
        return _manualControl.TrySetManualGoal(robotId, goal, out takeover);
    }

    /// <summary>执行 VIEW 形成的带模式目的地命令。</summary>
    public ManualDestinationCommandResult TryApplyManualDestinationCommand(
        SetManualDestinationCommand command) =>
        _manualControl.TryApply(command);

    /// <summary>启动人工直连；任务车在命令进入 Fleet 前被拒绝。</summary>
    public bool TryStartManualDirectMove(
        string robotId,
        GridPosition targetCell,
        out ManualTakeoverDecision takeover,
        out string? blockedReason)
    {
        return _manualControl.TryStartManualDirectMove(
            robotId,
            targetCell,
            out takeover,
            out blockedReason);
    }

    /// <summary>下发人工硬件指令；任务车在命令进入 Fleet 前被拒绝。</summary>
    public bool TryPutManualCommand(
        string robotId,
        RobotCommand command,
        out ManualTakeoverDecision takeover,
        out string? blockingRobotId)
    {
        return _manualControl.TryPutManualCommand(
            robotId,
            command,
            out takeover,
            out blockingRobotId);
    }

    /// <summary>启动人工前进；任务车在命令进入 Fleet 前被拒绝。</summary>
    public bool TryPutManualForwardRun(
        string robotId,
        double maxDistanceMeters,
        out ManualTakeoverDecision takeover,
        out double grantedMeters)
    {
        return _manualControl.TryPutManualForwardRun(
            robotId,
            maxDistanceMeters,
            out takeover,
            out grantedMeters);
    }

    /// <summary>启动持续人工转向；任务车在命令进入 Fleet 前被拒绝。</summary>
    public bool TryBeginManualTurn(
        string robotId,
        int direction,
        out ManualTakeoverDecision takeover)
    {
        return _manualControl.TryBeginManualTurn(robotId, direction, out takeover);
    }

    /// <summary>停止全部人工目的地；任一活动任务存在时整条命令被拒绝。</summary>
    public bool TryStopAllForManualTakeover(out ManualTakeoverDecision takeover)
    {
        return _manualControl.TryStopAll(out takeover);
    }

    /// <summary>取消任务并返回稳定结果；已终态或不存在时包含原因。</summary>
    public SortingCommandResult TryCancelTask(string taskId)
    {
        FleetSnapshot snapshot = Fleet.GetSnapshot();
        return _commands.TryCancelTask(
            taskId,
            snapshot.SimulatedSeconds,
            snapshot.Robots);
    }

    /// <summary>兼容布尔调用方。</summary>
    public bool CancelTask(string taskId) => TryCancelTask(taskId).IsAccepted;

    /// <summary>
    /// 移除一台机器人：先让调度器释放它手上的任务，再把它从车队中删掉。
    /// </summary>
    /// <returns>确实移除返回 true；编号不存在返回 false。</returns>
    /// <remarks>
    /// <para>
    /// **顺序不能反**：先删车再释放任务，调度器会拿着一个不存在的机器人编号去推进任务，
    /// 表现为那个任务永远停在「已派车」——既不会失败也不会重派。
    /// </para>
    /// <para>
    /// 直接移除正在执行任务的车，任务会被标为失败而不是静默丢弃：
    /// 产能统计要能看出「这一单是被人为撤车弄丢的」，而不是凭空少一单。
    /// </para>
    /// </remarks>
    public bool TryRemoveRobot(string robotId, out string? failureReason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);

        if (!Fleet.Robots.Any(r => r.RobotId == robotId))
        {
            failureReason = $"机器人 {robotId} 不存在。";
            return false;
        }

        FleetSnapshot snapshot = Fleet.GetSnapshot();
        _dispatcher.ReleaseRobotByForce(robotId, snapshot.SimulatedSeconds);

        bool removed = Fleet.RemoveRobot(robotId);
        failureReason = removed ? null : $"机器人 {robotId} 无法移除。";
        return removed;
    }

    /// <summary>兼容布尔调用方。</summary>
    public bool RemoveRobot(string robotId) =>
        TryRemoveRobot(robotId, out _);

    /// <summary>全部停车并清空目标。</summary>
    public void StopAll() => Fleet.StopAll();

    /// <summary>把速度/加速度命令应用到全部在册机器人，保留已走距离与当前速度。</summary>
    public SortingCommandResult TryConfigureMotion(
        double maxSpeedMps,
        double accelerationMps2)
    {
        SortingCommandResult result =
            _commands.TryConfigureMotion(maxSpeedMps, accelerationMps2);
        if (!result.IsAccepted)
        {
            return result;
        }

        _maxSpeedMps = maxSpeedMps;
        AccelerationMps2 = accelerationMps2;
        return result;
    }

    /// <summary>一次应用速度、加速度与角速度，避免部分成功。</summary>
    public SortingCommandResult TryConfigureMotion(
        double maxSpeedMps,
        double accelerationMps2,
        double angularSpeedDegPerSec)
    {
        SortingCommandResult result =
            _commands.TryConfigureMotion(
                maxSpeedMps,
                accelerationMps2,
                angularSpeedDegPerSec);
        if (!result.IsAccepted)
        {
            return result;
        }

        _maxSpeedMps = maxSpeedMps;
        AccelerationMps2 = accelerationMps2;
        _angularSpeedDegPerSec = angularSpeedDegPerSec;
        return result;
    }

    /// <summary>兼容直接调用者：失败时抛异常。</summary>
    public void ReconfigureMotion(double maxSpeedMps, double accelerationMps2)
    {
        SortingCommandResult result =
            TryConfigureMotion(maxSpeedMps, accelerationMps2);
        if (!result.IsAccepted)
        {
            throw new ArgumentOutOfRangeException(nameof(maxSpeedMps), result.Reason);
        }
    }

    /// <summary>把角速度命令应用到全部机器人。</summary>
    public SortingCommandResult TryConfigureRotation(double angularSpeedDegPerSec)
    {
        SortingCommandResult result =
            _commands.TryConfigureRotation(angularSpeedDegPerSec);
        if (!result.IsAccepted)
        {
            return result;
        }

        _angularSpeedDegPerSec = angularSpeedDegPerSec;
        return result;
    }

    /// <summary>兼容直接调用者：失败时抛异常。</summary>
    public void ReconfigureRotation(double angularSpeedDegPerSec)
    {
        SortingCommandResult result = TryConfigureRotation(angularSpeedDegPerSec);
        if (!result.IsAccepted)
        {
            throw new ArgumentOutOfRangeException(
                nameof(angularSpeedDegPerSec),
                result.Reason);
        }
    }
}
