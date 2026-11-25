using RobotSim.Core.Map;

namespace RobotSim.Core.Robots;

/// <summary>
/// 单个机器人。持有位置、朝向、速度等运行期状态，运动推进由 <see cref="Advance"/> 完成。
/// 按设计方案 3.4 节要求，本类型只允许仿真线程修改，UI 侧只能读取快照。
/// </summary>
/// <remarks>
/// 运动被约束为四方向、网格对齐：机器人在相邻格中心之间直线移动，
/// 因此转向只在空闲时接受——移动途中改变朝向会使当前目标格脱离行进轴，
/// 属于非法状态转移。
/// </remarks>
public sealed class Robot
{
    /// <summary>判定「已到达格中心」的容差，单位米。用于吸收浮点累加误差。</summary>
    private const double ArrivalToleranceMeters = 1e-6;

    private readonly GridMap _map;
    private readonly Queue<GridPosition> _pendingRouteCells = new();

    /// <summary>当前这一腿的起点格，用于到达后反推行进方向。</summary>
    private GridPosition _legOriginCell;

    public Robot(
        string robotId,
        GridMap map,
        GridPosition startCell,
        Heading heading,
        double maxSpeedMps,
        double accelerationMps2)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        ArgumentNullException.ThrowIfNull(map);

        if (!map.IsWithinBounds(startCell))
        {
            throw new ArgumentOutOfRangeException(nameof(startCell), startCell, "起始格超出地图范围。");
        }

        if (!(maxSpeedMps > 0.0) || double.IsInfinity(maxSpeedMps))
        {
            throw new ArgumentOutOfRangeException(nameof(maxSpeedMps), maxSpeedMps, "最大速度必须是有限正数。");
        }

        if (!double.IsFinite(accelerationMps2) || accelerationMps2 <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(accelerationMps2), accelerationMps2, "加速度必须是有限正数。");
        }

        _map = map;
        RobotId = robotId;
        Heading = heading;
        MaxSpeedMps = maxSpeedMps;
        AccelerationMps2 = accelerationMps2;
        Position = map.GetCellCenter(startCell);
        _legOriginCell = startCell;
        TargetCell = null;
        State = RobotState.Idle;
    }

    public string RobotId { get; }

    /// <summary>连续世界坐标。移动过程中位于两格中心之间。</summary>
    public WorldPosition Position { get; private set; }

    public Heading Heading { get; private set; }

    /// <summary>当前速度，单位 m/s。</summary>
    public double SpeedMps { get; private set; }

    /// <summary>最大速度，单位 m/s。对应设计方案课题 2 的默认 1.5 m/s。</summary>
    public double MaxSpeedMps { get; private set; }

    /// <summary>
    /// 加速度，单位 m/s²。设计方案附录 A 将默认值列为待导师确认项，
    /// 因此这里只作为可配置参数存在，代码不内置任何「权威」默认值。
    /// </summary>
    public double AccelerationMps2 { get; private set; }

    public RobotState State { get; private set; }

    /// <summary>
    /// 运行模式：命令来源是键盘（<see cref="RobotOperationMode.Manual"/>）
    /// 还是规划路径（<see cref="RobotOperationMode.Auto"/>）。
    /// </summary>
    /// <remarks>
    /// 与 <see cref="State"/> 正交：State 说「在不在动」，本属性说「谁让它动的」。
    /// 进入自动模式的唯一入口是 <see cref="StartRoute"/>，
    /// 退回手动模式的时机是路线走完、被 <see cref="Stop"/> 取消，或被键盘命令接管。
    /// </remarks>
    public RobotOperationMode OperationMode { get; private set; } = RobotOperationMode.Manual;

    /// <summary>当前正在前往的格中心；空闲时为 null。</summary>
    public GridPosition? TargetCell { get; private set; }

    /// <summary>机器人当前所在的网格坐标，按连续位置反算，移动途中属于其实际覆盖的格。</summary>
    public GridPosition Cell =>
        _map.TryGetCell(Position, out GridPosition cell) ? cell : GridPositionAtEdge();

    /// <summary>是否仍在沿预设路线行进（还有未完成的格子）。</summary>
    public bool HasPendingRouteCells => _pendingRouteCells.Count > 0;

    /// <summary>
    /// 调整最大速度与加速度。原地修改而不是重建实例，
    /// 这样正在执行的路线与当前位置都不会丢失；当前速度按新上限立即收敛。
    /// </summary>
    public void ConfigureMotion(double maxSpeedMps, double accelerationMps2)
    {
        if (!(maxSpeedMps > 0.0) || double.IsInfinity(maxSpeedMps))
        {
            throw new ArgumentOutOfRangeException(nameof(maxSpeedMps), maxSpeedMps, "最大速度必须是有限正数。");
        }

        if (!double.IsFinite(accelerationMps2) || accelerationMps2 <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(accelerationMps2), accelerationMps2, "加速度必须是有限正数。");
        }

        MaxSpeedMps = maxSpeedMps;
        AccelerationMps2 = accelerationMps2;

        // 调低上限后，当前速度不能滞留在上限之上，否则下一 tick 会先超速再回落。
        if (SpeedMps > MaxSpeedMps)
        {
            SpeedMps = MaxSpeedMps;
        }
    }

    /// <summary>
    /// 按设计方案课题 3 左转 90°。移动中拒绝，返回 false 表示命令未生效。
    /// </summary>
    /// <remarks>
    /// 自动模式下的转向会先强制停下再执行。原因：操作员按方向键的意图就是「我要接管」，
    /// 若因正在自动行驶而静默拒绝，界面没有任何反馈，用户只会认为按键失灵。
    /// 停下之后转与手动模式完全一致，不引入第二种行为。
    /// </remarks>
    public bool TryTurnLeft()
    {
        if (!TryTakeOverForManualCommand())
        {
            return false;
        }

        Heading = Heading.TurnLeft();
        return true;
    }

    /// <summary>按设计方案课题 3 右转 90°。移动中拒绝；自动模式下先接管再执行。</summary>
    public bool TryTurnRight()
    {
        if (!TryTakeOverForManualCommand())
        {
            return false;
        }

        Heading = Heading.TurnRight();
        return true;
    }

    /// <summary>
    /// 按设计方案课题 3 朝当前朝向前进一格。目标格越界或不可通行时拒绝并置为
    /// <see cref="RobotState.Blocked"/>，位置与朝向均不变。
    /// </summary>
    public bool TryMoveForward()
    {
        // 手动前进必须从格中心的静止状态起步，否则会脱出「格心到格心」的单轴轨迹。
        // 自动模式下先接管（停下、清路径），再按手动规则执行。
        if (State != RobotState.Idle)
        {
            if (OperationMode != RobotOperationMode.Auto)
            {
                return false;
            }

            // 在途：先停下。停下的位置可能不在格心，需先吸附，否则下一腿会斜穿。
            SnapToNearestCellCenter();
        }

        GridPosition target = Heading.Step(Cell);

        // 判可通行而不是只判越界：若只判越界，机器人会直接开进障碍格，
        // 寻路算出的绕行也就形同虚设。
        if (!_map.IsWalkable(target))
        {
            CancelRouteForManualControl();
            OperationMode = RobotOperationMode.Manual;
            State = RobotState.Blocked;
            return false;
        }

        CancelRouteForManualControl();
        OperationMode = RobotOperationMode.Manual;
        StartLegTo(target);
        return true;
    }

    /// <summary>
    /// 让手动命令接管：自动模式下先停下并清掉剩余路线，返回 true 表示可以继续执行命令。
    /// </summary>
    /// <remarks>
    /// 手动模式下若正在移动（刚按过前进），仍按既有规则拒绝——那是「一次一个格」的限流，
    /// 不是模式问题。只有自动模式才允许「强行接管」。
    /// </remarks>
    private bool TryTakeOverForManualCommand()
    {
        if (State == RobotState.Idle)
        {
            CancelRouteForManualControl();
            OperationMode = RobotOperationMode.Manual;
            return true;
        }

        if (OperationMode != RobotOperationMode.Auto)
        {
            return false;
        }

        // 自动行驶中按下方向键：视为操作员要接管。停下并吸附到最近格心，
        // 保证后续手动单步仍沿单轴运动。
        SnapToNearestCellCenter();
        CancelRouteForManualControl();
        OperationMode = RobotOperationMode.Manual;
        return true;
    }

    /// <summary>
    /// 把处于两格之间的机器人吸附到最近的格中心，速度归零、状态置空闲。
    /// </summary>
    /// <remarks>
    /// 手动接管时必需：手动单步的前提是「从格心走到相邻格心」。
    /// 若允许从半路起步，新腿起点与格心有偏差，运动就会斜穿格子。
    /// 已经落在格心上时不改变位置，因此静止调用是幂等的。
    /// </remarks>
    private void SnapToNearestCellCenter()
    {
        GridPosition nearest = Cell;
        Position = _map.GetCellCenter(nearest);
        _legOriginCell = nearest;
        TargetCell = null;
        SpeedMps = 0.0;
        State = RobotState.Idle;
    }

    /// <summary>
    /// 按设计方案课题 2 让机器人沿预设测试路线依次经过各格中心。
    /// 路线中的起点若等于当前格会被跳过；其余格子必须四邻接且在地图内。
    /// </summary>
    /// <returns>
    /// 路线被接受并开始执行返回 true；包含障碍格返回 false 且**保持原有路线不变**。
    /// </returns>
    /// <remarks>
    /// 障碍格不抛异常而是返回 false：这条路线通常来自规划器的输出或用户点击，
    /// 属于运行期可预期的输入。抛异常会让 UI 线程崩掉，
    /// 而设计方案 6.3 节明确要求「障碍 → 有明确提示」，因此失败应当可被上层读到。
    /// </remarks>
    public bool StartRoute(IEnumerable<GridPosition> routeCells)
    {
        ArgumentNullException.ThrowIfNull(routeCells);

        var cells = routeCells.ToList();
        if (cells.Count == 0)
        {
            throw new ArgumentException("路线不能为空。", nameof(routeCells));
        }

        foreach (GridPosition cell in cells)
        {
            if (!_map.IsWithinBounds(cell))
            {
                throw new ArgumentOutOfRangeException(nameof(routeCells), cell, "路线包含越界格。");
            }

            // 路线不得穿过障碍。若不在这里拦，机器人会按路线直接开进障碍格里，
            // 表现为「规划绕行了但执行时仍然穿墙」，反而比不规划更难排查。
            if (_map.IsObstacle(cell))
            {
                return false;
            }
        }

        // 把当前这一腿的目标格也当作必须路过的节点。
        //
        // 机器人停在两格之间时，它真正的位置不在任何格中心上。
        // 若直接从「当前格中心」起新腿，实际起点与格中心有偏差，
        // 新腿方向一旦与旧腿不同，运动就会斜穿格子——实测 offAxis 采样点从 0 变成 12。
        // 四邻接的前提是「先走完正在走的这一腿、落到格中心，再转向」。
        var routeFromCurrentPosition = new List<GridPosition>();
        if (TargetCell is { } inFlight)
        {
            routeFromCurrentPosition.Add(inFlight);
        }

        foreach (GridPosition cell in cells)
        {
            // 去重：在途目标可能与新路线首格相同。
            if (routeFromCurrentPosition.Count > 0 && routeFromCurrentPosition[^1] == cell)
            {
                continue;
            }

            routeFromCurrentPosition.Add(cell);
        }

        _pendingRouteCells.Clear();

        // 首节点若已在机器人所在格，跳过它，避免生成零长度腿。
        // 这里要覆盖两种情形：
        //   ① 静止在格心：Cell 就是首节点；
        //   ② 已越过旧腿半程：Cell 已变成在途目标格，同样不能重复入队。
        int startIndex = routeFromCurrentPosition.Count > 0 && IsSameCell(routeFromCurrentPosition[0], Cell) ? 1 : 0;

        if (startIndex >= routeFromCurrentPosition.Count)
        {
            // 路线只包含当前格：已到达，视为成功但不产生运动。
            // 在途情形下不能停：TargetCell 仍在，Advance 会自己走到格心再结束。
            if (TargetCell is null)
            {
                State = RobotState.Idle;
            }

            return true;
        }

        ValidateRouteIsContiguous(routeFromCurrentPosition, startIndex);

        for (int i = startIndex; i < routeFromCurrentPosition.Count; i++)
        {
            _pendingRouteCells.Enqueue(routeFromCurrentPosition[i]);
        }

        // 进入自动模式的唯一入口：路线被接受，运动由规划结果驱动。
        OperationMode = RobotOperationMode.Auto;

        // 在途改目的地时不要重置为 Idle：会闪一帧空闲，界面状态跳变。
        // 也不能重启当前腿（会重置 _legOriginCell 与速度），由 Advance 自然衔接。
        if (TargetCell is null)
        {
            State = RobotState.Idle;
            TryBeginNextLegFromRoute();
        }

        return true;
    }

    /// <summary>取消当前路线与运动，速度归零。位置保持在当前位置。</summary>
    public void Stop()
    {
        _pendingRouteCells.Clear();
        TargetCell = null;
        SpeedMps = 0.0;
        State = RobotState.Idle;

        // 路线被取消，运动不再由规划驱动，退回手动模式。
        OperationMode = RobotOperationMode.Manual;
    }

    /// <summary>
    /// 推进一个仿真时间步。仅 <see cref="RobotState.Moving"/> 时会移动。
    /// 返回本步是否恰好到达一个格中心（供调度层观察进度）。
    /// </summary>
    public bool Advance(double deltaSeconds)
    {
        if (!(deltaSeconds > 0.0) || !double.IsFinite(deltaSeconds))
        {
            throw new ArgumentOutOfRangeException(nameof(deltaSeconds), deltaSeconds, "时间步长必须是有限正数。");
        }

        if (State != RobotState.Moving || TargetCell is not { } target)
        {
            return false;
        }

        WorldPosition targetCenter = _map.GetCellCenter(target);
        double remaining = Distance(Position, targetCenter);

        MotionStep step = MotionKinematics.Advance(SpeedMps, AccelerationMps2, MaxSpeedMps, deltaSeconds);
        (double allowed, bool reached) = MotionKinematics.LimitToTarget(step.DistanceMeters, remaining);

        SpeedMps = step.SpeedMps;

        if (reached && allowed >= remaining - ArrivalToleranceMeters)
        {
            // 吸附到格中心：直接赋值而不是累加位移，避免浮点误差逐格累积。
            Position = targetCenter;
            TargetCell = null;
            SpeedMps = 0.0;

            // 朝向不在这里更新。若在到达时才按「这一段腿」反推朝向，
            // 紧接着开始的下一段腿可能换了方向，箭头会在整段新腿内指向旧方向
            // （实测表现为走折线时箭头方向明显滞后）。朝向统一由 StartLegTo
            // 在起腿那一刻按「起点 → 目标」确定，见 StartLegTo。
            if (!TryBeginNextLegFromRoute())
            {
                State = RobotState.Idle;

                // 路线已走完，没有后续规划驱动力，退回手动模式。
                OperationMode = RobotOperationMode.Manual;
            }

            return true;
        }

        Position = MoveTowards(Position, targetCenter, allowed);
        return false;
    }

    /// <summary>清掉阻挡提示。UI 读取过 <see cref="RobotState.Blocked"/> 后调用。</summary>
    public void ClearBlockedState()
    {
        if (State == RobotState.Blocked)
        {
            State = RobotState.Idle;
        }
    }

    private void StartLegTo(GridPosition target)
    {
        _legOriginCell = Cell;
        TargetCell = target;

        // 朝向在起腿时按「起点 → 目标」一次定死，而不是等到达后再反推。
        // 原因：到达后立即开始下一段腿，下一段方向可能与刚走完的这段不同，
        // 若朝向滞后到下一段中途才更新，画面上箭头会在整段路里指着旧方向。
        UpdateHeadingTowards(target);

        State = RobotState.Moving;
    }

    /// <summary>
    /// 键盘命令接管时清掉待走路线，避免「按一下前进却接着自动跑完剩余路径」。
    /// </summary>
    private void CancelRouteForManualControl() => _pendingRouteCells.Clear();

    private bool TryBeginNextLegFromRoute()
    {
        if (_pendingRouteCells.Count == 0)
        {
            return false;
        }

        GridPosition next = _pendingRouteCells.Dequeue();
        if (IsSameCell(next, Cell) && _pendingRouteCells.Count == 0)
        {
            return false;
        }

        StartLegTo(next);
        return true;
    }

    private void ValidateRouteIsContiguous(List<GridPosition> cells, int startIndex)
    {
        GridPosition previous = startIndex == 0 ? Cell : cells[startIndex - 1];
        for (int i = startIndex; i < cells.Count; i++)
        {
            if (ManhattanDistance(previous, cells[i]) != 1)
            {
                throw new ArgumentException(
                    $"路线在 {previous} 与 {cells[i]} 之间不是四邻接，无法按直线运动执行。",
                    nameof(cells));
            }

            previous = cells[i];
        }
    }

    private void UpdateHeadingTowards(GridPosition arrivedCell)
    {
        int rowDelta = arrivedCell.Row - _legOriginCell.Row;
        int columnDelta = arrivedCell.Column - _legOriginCell.Column;
        if (rowDelta < 0)
        {
            Heading = Robots.Heading.North;
        }
        else if (rowDelta > 0)
        {
            Heading = Robots.Heading.South;
        }
        else if (columnDelta > 0)
        {
            Heading = Robots.Heading.East;
        }
        else if (columnDelta < 0)
        {
            Heading = Robots.Heading.West;
        }
    }

    private GridPosition GridPositionAtEdge()
    {
        // 位置理论上不会跑到地图外；真出现时按最近可容纳格兜底，避免访问越界索引。
        int row = Math.Clamp((int)Math.Floor(Position.YMeters / _map.CellSizeMeters), 0, _map.Rows - 1);
        int column = Math.Clamp((int)Math.Floor(Position.XMeters / _map.CellSizeMeters), 0, _map.Columns - 1);
        return new GridPosition(row, column);
    }

    private static bool IsSameCell(GridPosition left, GridPosition right) =>
        left.Row == right.Row && left.Column == right.Column;

    private static int ManhattanDistance(GridPosition left, GridPosition right) =>
        Math.Abs(left.Row - right.Row) + Math.Abs(left.Column - right.Column);

    private static double Distance(WorldPosition from, WorldPosition to)
    {
        double dx = to.XMeters - from.XMeters;
        double dy = to.YMeters - from.YMeters;
        return Math.Sqrt((dx * dx) + (dy * dy));
    }

    private static WorldPosition MoveTowards(WorldPosition from, WorldPosition to, double distance)
    {
        double total = Distance(from, to);
        if (total <= 0.0)
        {
            return to;
        }

        double ratio = Math.Min(distance / total, 1.0);
        return new WorldPosition(
            from.XMeters + ((to.XMeters - from.XMeters) * ratio),
            from.YMeters + ((to.YMeters - from.YMeters) * ratio));
    }
}
