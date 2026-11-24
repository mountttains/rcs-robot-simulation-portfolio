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
    /// 按设计方案课题 3 左转 90°。仅在空闲状态接受，移动中返回 false 表示命令未生效。
    /// </summary>
    public bool TryTurnLeft()
    {
        if (State != RobotState.Idle)
        {
            return false;
        }

        Heading = Heading.TurnLeft();
        return true;
    }

    /// <summary>按设计方案课题 3 右转 90°。仅在空闲状态接受。</summary>
    public bool TryTurnRight()
    {
        if (State != RobotState.Idle)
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
        if (State != RobotState.Idle)
        {
            return false;
        }

        GridPosition target = Heading.Step(Cell);
        if (!_map.IsWithinBounds(target))
        {
            State = RobotState.Blocked;
            return false;
        }

        StartLegTo(target);
        return true;
    }

    /// <summary>
    /// 按设计方案课题 2 让机器人沿预设测试路线依次经过各格中心。
    /// 路线中的起点若等于当前格会被跳过；其余格子必须四邻接且在地图内。
    /// </summary>
    public void StartRoute(IEnumerable<GridPosition> routeCells)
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
        }

        _pendingRouteCells.Clear();

        // 起点可能就是机器人当前所在格，跳过它，避免生成零长度腿。
        int startIndex = IsSameCell(cells[0], Cell) ? 1 : 0;
        if (startIndex >= cells.Count)
        {
            return;
        }

        ValidateRouteIsContiguous(cells, startIndex);

        for (int i = startIndex; i < cells.Count; i++)
        {
            _pendingRouteCells.Enqueue(cells[i]);
        }

        State = RobotState.Idle;
        TryBeginNextLegFromRoute();
    }

    /// <summary>取消当前路线与运动，速度归零。位置保持在当前位置。</summary>
    public void Stop()
    {
        _pendingRouteCells.Clear();
        TargetCell = null;
        SpeedMps = 0.0;
        State = RobotState.Idle;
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
            UpdateHeadingTowards(target);

            if (!TryBeginNextLegFromRoute())
            {
                State = RobotState.Idle;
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
        State = RobotState.Moving;
    }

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
