using RobotSim.Core.Dispatch;
using RobotSim.Core.Map;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;
using RobotSim.Core.Sites;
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
    /// 每轮自动补单的间隔，单位秒（仿真时间）。
    /// </summary>
    /// <remarks>
    /// 取值不能太密：任务创建后要等空闲车，补单快于完成速度只会让待分配队列无限增长，
    /// 界面上看起来像「任务越堆越多、车却没动」。也不能太疏：演示时要能持续看到车在跑。
    /// </remarks>
    public const double TaskIssueIntervalSeconds = 6.0;

    /// <summary>同时存在的未完成任务上限。超出后暂停补单，避免队列无限增长。</summary>
    public const int MaxOpenTasks = 12;

    private readonly SortingDispatcher _dispatcher;
    private readonly GridPosition[] _standbyCells;

    private double _angularSpeedDegPerSec;
    private double _nextIssueSeconds;
    private int _issueSequence;

    public SortingScenario(
        ShowcaseVenue? venue = null,
        int robotCount = DefaultRobotCount,
        double accelerationMps2 = DefaultAccelerationMps2,
        double angularSpeedDegPerSec = DefaultAngularSpeedDegPerSec)
    {
        if (robotCount < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(robotCount), robotCount, "车辆数至少为 1。");
        }

        Venue = venue ?? ShowcaseVenue.All[0];
        Map = Venue.Map;
        Stations = Venue.Stations;

        _standbyCells = Venue.StandbyCells.ToArray();
        _angularSpeedDegPerSec = angularSpeedDegPerSec;

        Fleet = new FleetSimulation(Map, new IntersectionMap(Map), RobotDefaults.SimulationStepSeconds);

        AdmitRobots(robotCount, accelerationMps2, angularSpeedDegPerSec);

        var options = new DispatchOptions(
            MaxTasksPerRobot: 1,
            NoProgressTimeoutSeconds: 120.0,
            StandbyCells: _standbyCells);

        _dispatcher = new SortingDispatcher(Fleet, Map, Stations, options);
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
    public bool AutoIssueEnabled { get; set; } = true;

    /// <summary>加速度当前取值。</summary>
    public double AccelerationMps2 { get; private set; } = DefaultAccelerationMps2;

    /// <summary>已推进的仿真时间，单位秒。</summary>
    public double SimulatedSeconds => Fleet.GetSnapshot().SimulatedSeconds;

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
    public string AddRobot()
    {
        string robotId = NextRobotId();
        GridPosition startCell = FindFreeStartCell()
            ?? throw new InvalidOperationException("场地已无可用的空闲格，无法再加入车辆。");

        WorldPosition center = Map.GetCellCenter(startCell);

        var robot = new AgvRobot(
            robotId,
            new Pose2D(center.XMeters, center.YMeters, 0.0),
            RobotDefaults.MaxSpeedMps,
            AccelerationMps2,
            _angularSpeedDegPerSec);

        Fleet.AddRobot(robot);
        return robotId;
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

        FleetSnapshot snapshot = Fleet.GetSnapshot();

        if (AutoIssueEnabled)
        {
            TryIssueTask(snapshot.SimulatedSeconds);
        }

        _dispatcher.Step(
            snapshot.Robots,
            RobotDefaults.SimulationStepSeconds,
            snapshot.SimulatedSeconds);
    }

    /// <summary>
    /// 按固定间隔补单：轮流配对（上料 Pi → 格口 Dj），不随机。
    /// </summary>
    /// <remarks>
    /// 用轮转而不用随机：演示要可复现，同一时刻按同一按钮必须得到同一组任务。
    /// 配对时错开序号，使路线交叉而不是全平行——平行路线永远不会产生拥堵，
    /// 交通管控是否起作用就看不出来。
    /// </remarks>
    private void TryIssueTask(double nowSeconds)
    {
        if (nowSeconds + 1e-9 < _nextIssueSeconds)
        {
            return;
        }

        int openTasks = 0;
        foreach (var task in _dispatcher.Tasks)
        {
            if (!task.IsTerminal)
            {
                openTasks++;
            }
        }

        if (openTasks >= MaxOpenTasks)
        {
            // 队列已满：推迟到下一个间隔再试，不累计欠账，否则恢复补单时会一次灌进来一堆。
            _nextIssueSeconds = nowSeconds + TaskIssueIntervalSeconds;
            return;
        }

        _nextIssueSeconds = nowSeconds + TaskIssueIntervalSeconds;
        _ = IssueNextTask(nowSeconds);
    }

    /// <summary>人工补一单。供界面「创建任务」按钮使用，返回创建出的任务编号。</summary>
    public string IssueManualTask() => IssueNextTask(Fleet.GetSnapshot().SimulatedSeconds);

    private string IssueNextTask(double nowSeconds)
    {
        IReadOnlyList<Station> pickups = Stations.GetByKind(StationKind.Pickup);
        IReadOnlyList<Station> drops = Stations.GetByKind(StationKind.Drop);

        if (pickups.Count == 0 || drops.Count == 0)
        {
            throw new InvalidOperationException("场地没有可用的上料站或格口。");
        }

        Station pickup = pickups[_issueSequence % pickups.Count];
        Station drop = drops[(_issueSequence + 1) % drops.Count];
        _issueSequence++;

        return _dispatcher.CreateTask(pickup.Id, drop.Id, nowSeconds).TaskId;
    }

    /// <summary>取消任务。返回是否真的取消（已终态的任务会返回 false）。</summary>
    public bool CancelTask(string taskId)
    {
        FleetSnapshot snapshot = Fleet.GetSnapshot();
        return _dispatcher.CancelTask(taskId, snapshot.SimulatedSeconds, snapshot.Robots);
    }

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
    public bool RemoveRobot(string robotId)
    {
        if (!Fleet.Robots.Any(r => r.RobotId == robotId))
        {
            return false;
        }

        FleetSnapshot snapshot = Fleet.GetSnapshot();
        _dispatcher.ReleaseRobotByForce(robotId, snapshot.SimulatedSeconds);

        return Fleet.RemoveRobot(robotId);
    }

    /// <summary>全部停车并清空目标。</summary>
    public void StopAll() => Fleet.StopAll();

    /// <summary>把速度/加速度改动应用到全部在册机器人，保留已走距离与当前速度。</summary>
    public void ReconfigureMotion(double maxSpeedMps, double accelerationMps2)
    {
        AccelerationMps2 = accelerationMps2;

        foreach (AgvRobot robot in Fleet.Robots)
        {
            robot.ReconfigureMotion(maxSpeedMps, accelerationMps2);
        }
    }

    /// <summary>把朝向速度改动应用到全部机器人。</summary>
    public void ReconfigureRotation(double angularSpeedDegPerSec)
    {
        _angularSpeedDegPerSec = angularSpeedDegPerSec;

        foreach (AgvRobot robot in Fleet.Robots)
        {
            robot.ReconfigureRotation(angularSpeedDegPerSec);
        }
    }
}
