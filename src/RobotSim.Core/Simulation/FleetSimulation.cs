using RobotSim.Core.Map;
using RobotSim.Core.Pathfinding;
using RobotSim.Core.Robots;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Simulation;

/// <summary>单台机器人的调度状态。</summary>
public enum DispatchState
{
    /// <summary>空闲，等待任务。</summary>
    Idle = 0,

    /// <summary>已规划路径，正在逐格申请预约。</summary>
    AwaitingReservation = 1,

    /// <summary>已拿到预约，正在执行指令。</summary>
    Executing = 2,

    /// <summary>预约被他人占用，等待中。</summary>
    Waiting = 3,

    /// <summary>已完成目标。</summary>
    Arrived = 4,
}

/// <summary>汇报给 UI 的单机快照。</summary>
/// <param name="RobotId">机器人编号。</param>
/// <param name="Pose">当前位姿。</param>
/// <param name="State">调度状态。</param>
/// <param name="Cell">当前所在格。</param>
/// <param name="SpeedMps">当前速度。</param>
/// <param name="GoalCell">当前目标格，无目标时为 null。</param>
/// <param name="WaitingForRobotId">若在等待，阻塞方编号。</param>
/// <param name="RemainingPath">本任务的**既定**完整路径，已走过的格不含在内；无目标时为空。</param>
public readonly record struct AgvSnapshot(
    string RobotId,
    Pose2D Pose,
    DispatchState State,
    GridPosition Cell,
    double SpeedMps,
    GridPosition? GoalCell,
    string? WaitingForRobotId,
    IReadOnlyList<GridPosition> RemainingPath);

/// <summary>多机仿真快照。</summary>
/// <param name="Robots">全部机器人快照，按编号升序。</param>
/// <param name="TickCount">已推进的仿真步数。</param>
/// <param name="SimulatedSeconds">仿真时间。</param>
/// <param name="DeadlockCycle">检测到的死锁环，无则为空。</param>
public sealed record FleetSnapshot(
    IReadOnlyList<AgvSnapshot> Robots,
    long TickCount,
    double SimulatedSeconds,
    IReadOnlyList<string> DeadlockCycle);

/// <summary>
/// 多机调度引擎：路径规划 + 逐格预约 + 指令下发 + 死锁检测。
/// </summary>
/// <remarks>
/// <para>
/// 这是设计方案 v3 第 6 章「重中之重」的落地。核心循环每一 tick 做四件事：
/// <list type="number">
///   <item>对空闲且有目标的机器人规划路径；</item>
///   <item>按预约规则推进每台车的下一步（拿到预约才下发指令）；</item>
///   <item>推进一步机器人物理；</item>
///   <item>检测死锁并记录。</item>
/// </list>
/// </para>
/// <para>
/// **为什么每格都要预约**：真机的指令是单条覆盖、不排队，因此上层必须逐条下发。
/// 若一次性把整条路径塞进去，只有最后一条会生效（其余被覆盖），
/// 而且绕过了「进入某格前确认无人占用」这道安全前提——那正是多机碰撞的根源。
/// 逐格预约不是为了好看，是为了让「无同格冲突」成为可证明的性质。
/// </para>
/// <para>
/// **不变量**（由固定种子跑指定 tick 验证）：同一 tick 内任意两机器人不占同一格。
/// 这条由预约表强制：一格同时只有一个拥有者。
/// </para>
/// </remarks>
public sealed class FleetSimulation
{
    private readonly GridMap _map;
    private readonly TrafficController _traffic;
    private readonly List<AgvRobot> _robots = new();
    private readonly Dictionary<string, RobotPlan> _plans = new();
    private long _tickCount;
    private double _simulatedSeconds;

    public FleetSimulation(GridMap map, IntersectionMap intersections, double stepSeconds = 0.05)
    {
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(intersections);

        if (!(stepSeconds > 0.0) || !double.IsFinite(stepSeconds))
        {
            throw new ArgumentOutOfRangeException(nameof(stepSeconds), stepSeconds, "步长必须是有限正数。");
        }

        _map = map;
        _traffic = new TrafficController(intersections);
        StepSeconds = stepSeconds;
    }

    /// <summary>仿真步长，单位秒。</summary>
    public double StepSeconds { get; }

    /// <summary>已推进步数。</summary>
    public long TickCount => _tickCount;

    /// <summary>交通控制器，供测试与诊断读取。</summary>
    public TrafficController Traffic => _traffic;

    /// <summary>
    /// 当前全部机器人的只读列表。
    /// </summary>
    /// <remarks>
    /// 仅供**直接下发硬件指令**的入口使用（键盘控制、测试）。
    /// 正常调度不应绕过 <see cref="SetGoal"/> 自己碰机器人，否则预约就不成立。
    /// </remarks>
    public IReadOnlyList<AgvRobot> Robots => _robots;

    /// <summary>立即停止全部机器人：清空指令槽并丢弃目标。</summary>
    public void StopAll()
    {
        foreach (AgvRobot robot in _robots)
        {
            robot.Stop();
            _traffic.Release(robot.RobotId);

            RobotPlan plan = _plans[robot.RobotId];
            plan.Goal = null;
            plan.Path = null;
            plan.PathIndex = 0;
            plan.NeedsTurn = false;
            plan.SegmentMoving = false;
            plan.LegEndIndex = 0;
            plan.State = DispatchState.Idle;
        }
    }

    /// <summary>加入一台机器人。编号重复抛异常。</summary>
    public void AddRobot(AgvRobot robot)
    {
        ArgumentNullException.ThrowIfNull(robot);

        if (_robots.Any(r => r.RobotId == robot.RobotId))
        {
            throw new ArgumentException($"机器人编号 {robot.RobotId} 已存在。", nameof(robot));
        }

        _robots.Add(robot);
        _plans[robot.RobotId] = new RobotPlan();

        // 初始格立即占住：否则开局那一瞬间别的车可以「合法」挤进同一格。
        GridPosition? startCell = CellOf(robot.Pose);
        if (startCell is { } cell)
        {
            _traffic.TryReserve(robot.RobotId, new[] { cell });
        }
    }

    /// <summary>
    /// 给机器人下达目标格。已在执行任务时直接覆盖（与真机覆盖语义一致）。
    /// </summary>
    public void SetGoal(string robotId, GridPosition goal)
    {
        RobotPlan plan = GetPlanOrThrow(robotId);

        plan.Goal = goal;
        plan.Path = null;
        plan.PathIndex = 0;
        plan.State = DispatchState.Idle;
        plan.NeedsTurn = false;
        plan.SegmentMoving = false;
        plan.LegEndIndex = 0;

        // 换目标要释放旧预约，否则旧路径上的格永远被占着。
        _traffic.Release(robotId);
    }

    /// <summary>推进一步：规划 → 预约 → 下发 → 推进物理 → 死锁检测。</summary>
    public void Step()
    {
        // 顺序很重要：先集中完成全部调度决策与预约，再统一推进物理。
        // 若一边推进一边预约，先处理的车会在别人还没申请时就占掉资源，
        // 结果取决于机器人列表顺序，破坏「同种子结果一致」。
        foreach (AgvRobot robot in _robots)
        {
            TryAdvanceDispatch(robot, _plans[robot.RobotId]);
        }

        foreach (AgvRobot robot in _robots)
        {
            robot.Advance(StepSeconds);
        }

        _tickCount++;
        _simulatedSeconds += StepSeconds;
    }

    /// <summary>
    /// 推进某台车的调度决策。返回 true 表示本 tick 允许它运动。
    /// </summary>
    private bool TryAdvanceDispatch(AgvRobot robot, RobotPlan plan)
    {
        if (plan.Goal is not { } goal)
        {
            plan.State = DispatchState.Idle;
            return true;
        }

        // 已到达目标格且动作完成 → 完成。
        GridPosition currentCell = CellOf(robot.Pose) ?? default;
        if (robot.IsIdle && currentCell == goal && plan.Path is null)
        {
            plan.State = DispatchState.Arrived;
            return true;
        }

        // 尚未规划路径：规划一次。
        if (plan.Path is null)
        {
            PathResult path = Pathfinder.FindPath(_map, currentCell, goal);
            if (!path.Success)
            {
                plan.State = DispatchState.Idle;
                plan.Goal = null;
                plan.LastFailure = path.FailureReason;
                return true;
            }

            plan.Path = path.Cells;
            plan.PathIndex = 0;
            plan.State = DispatchState.AwaitingReservation;
        }

        IReadOnlyList<GridPosition> route = plan.Path!;

        // 路径已走完但仍未到目标格（浮点位置偏差）→ 收尾。
        if (plan.PathIndex >= route.Count - 1 && robot.IsIdle)
        {
            plan.State = DispatchState.Arrived;
            return true;
        }

        // 指令还在执行中：什么都不做，等它完成。这就是真机「单指令、不排队」的体现。
        if (!robot.IsIdle)
        {
            plan.State = DispatchState.Executing;
            return true;
        }

        // 整个**直线段**的指令已经下发过，且机器人已空闲 → 这一段走完了。
        //
        // 段末结算而不是格末结算，是让机器人能连续跑长距离的关键：
        // 若每格结算，每格都要重新下发一条 Move，而覆盖语义会在每次下发时
        // 把速度清零（见 AgvRobot.PutCommand），于是走十格就停十次。
        if (plan.SegmentMoving)
        {
            SyncPathIndexToPosition(robot, plan, route);
            plan.PathIndex = Math.Max(plan.PathIndex, plan.LegEndIndex);
            plan.SegmentMoving = false;
        }

        // 上一 tick 只下发了转向，此刻转角已完成、角度已对齐。
        // 直接按同一段下发位移，不重新找段：重新找段会用当前位置重算方向，
        // 而当前位置已经因转向而略偏离格心，算出的段可能退化成零长度。
        bool turnJustFinished = plan.NeedsTurn;
        if (turnJustFinished)
        {
            plan.NeedsTurn = false;
        }

        if (plan.PathIndex >= route.Count - 1)
        {
            plan.State = DispatchState.Arrived;
            return true;
        }

        // 需要新段时（刚完成转向 / 刚走完上一段）才重新找段并预约。
        // 转向完成的情况下不再重复预约——预约在上一 tick 找段时已经拿到。
        if (!turnJustFinished)
        {
            int newSegmentEnd = FindStraightSegmentEnd(route, plan.PathIndex);

            var segmentCells = new List<GridPosition>(newSegmentEnd - plan.PathIndex + 1);
            for (int i = plan.PathIndex; i <= newSegmentEnd; i++)
            {
                segmentCells.Add(route[i]);
            }

            ReservationResult reservation = _traffic.TryReserve(robot.RobotId, segmentCells);
            if (!reservation.IsGranted)
            {
                plan.State = DispatchState.Waiting;
                plan.WaitingFor = reservation.BlockingRobotId;
                return false;
            }

            plan.WaitingFor = null;
            plan.LegEndIndex = newSegmentEnd;
        }

        plan.State = DispatchState.Executing;

        // 拿到预约才下发指令：这是本类存在的核心理由。
        IssueCommandForSegment(robot, route, plan.PathIndex, plan.LegEndIndex, plan);
        return true;
    }

    /// <summary>
    /// 从 <paramref name="startIndex"/> 起，找出同方向连续延伸到的最远路径索引。
    /// </summary>
    /// <remarks>
    /// 四邻接路径上「同方向」就是行增量列增量都相同。只合并同向段而不是整条路径，
    /// 因为转向必须停车：真机的转向是原地旋转（<see cref="RobotCommand.Turn"/>），
    /// 不能边走边转。
    /// </remarks>
    private static int FindStraightSegmentEnd(IReadOnlyList<GridPosition> route, int startIndex)
    {
        int end = startIndex + 1;
        if (end >= route.Count)
        {
            return Math.Max(startIndex, route.Count - 1);
        }

        int rowDelta = route[end].Row - route[startIndex].Row;
        int columnDelta = route[end].Column - route[startIndex].Column;

        while (end + 1 < route.Count)
        {
            int nextRowDelta = route[end + 1].Row - route[end].Row;
            int nextColumnDelta = route[end + 1].Column - route[end].Column;

            if (nextRowDelta != rowDelta || nextColumnDelta != columnDelta)
            {
                break;
            }

            end++;
        }

        return end;
    }

    /// <summary>把路径索引对齐到机器人实际所在格，避免覆盖或浮点偏差导致索引漂移。</summary>
    private void SyncPathIndexToPosition(AgvRobot robot, RobotPlan plan, IReadOnlyList<GridPosition> route)
    {
        GridPosition? actual = CellOf(robot.Pose);
        if (actual is not { } cell)
        {
            return;
        }

        for (int i = 0; i < route.Count; i++)
        {
            if (route[i] == cell)
            {
                plan.PathIndex = Math.Max(i, plan.PathIndex);
                return;
            }
        }
    }

    /// <summary>
    /// 为一段同方向的连续格下发指令：对齐朝向后**一次性走完整段**。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 这是「不再一格一停」的关键。原先每格下发一条 <c>Move(单格边长)</c>，
    /// 而覆盖语义下每次下发都会 <c>LinearMotion.Reset()</c> 把速度清零，
    /// 于是机器人每格都要重新从 0 加速、到格心再刹到 0，视觉上就是一格一顿。
    /// </para>
    /// <para>
    /// 整段一次下发后，梯形速度曲线在整段内只做一次加速—匀速—减速，
    /// 与真机「下发一段位移、底盘自己跑完」的行为一致。
    /// </para>
    /// <para>
    /// 转向仍与位移分两个 tick 下发：单槽覆盖语义下一次只能有一条指令，
    /// 连发两条会把转向无声顶掉。
    /// </para>
    /// </remarks>
    private void IssueCommandForSegment(
        AgvRobot robot,
        IReadOnlyList<GridPosition> route,
        int startIndex,
        int endIndex,
        RobotPlan plan)
    {
        GridPosition to = route[endIndex];
        WorldPosition target = _map.GetCellCenter(to);

        double desired = Math.Atan2(
            target.YMeters - robot.Pose.YMeters,
            target.XMeters - robot.Pose.XMeters);

        double turnDegrees = Pose2D.ShortestDeltaRadians(robot.Pose.ThetaRadians, desired) * 180.0 / Math.PI;

        if (Math.Abs(turnDegrees) > 1.0)
        {
            // 先只下发转向。下一 tick 车空闲后会重新走到这里，那时角度已对齐，
            // 于是按同一段（LegEndIndex 仍是同一个值，因为 LegIssued 未置位）下发位移。
            robot.PutCommand(new RobotCommand.Turn(turnDegrees));
            plan.NeedsTurn = true;
            return;
        }

        int cells = endIndex - startIndex;
        robot.PutCommand(new RobotCommand.Move(cells * _map.CellSizeMeters));
        plan.SegmentMoving = true;
    }

    /// <summary>读取全部机器人快照与死锁状态。</summary>
    public FleetSnapshot GetSnapshot()
    {
        var snapshots = new List<AgvSnapshot>(_robots.Count);

        foreach (AgvRobot robot in _robots.OrderBy(r => r.RobotId, StringComparer.Ordinal))
        {
            RobotPlan plan = _plans[robot.RobotId];

            snapshots.Add(new AgvSnapshot(
                robot.RobotId,
                robot.Pose,
                plan.State,
                CellOf(robot.Pose) ?? default,
                robot.SpeedMps,
                plan.Goal,
                plan.WaitingFor,
                BuildRemainingPath(plan)));
        }

        return new FleetSnapshot(snapshots, _tickCount, _simulatedSeconds, _traffic.FindDeadlockCycle());
    }

    /// <summary>
    /// 截取「尚未走过」的那部分既定路径，供界面绘制。
    /// </summary>
    /// <remarks>
    /// 必须返回**引擎自己规划的那份**路径，不能让界面每次拿当前格重算：
    /// 机器人位置是连续的，每帧反算出的所在格会在两格之间来回跳，
    /// 重算出的路径于是每帧换一条，画面上就是「路线一直在变」。
    /// 真机也只有一条既定路径，不存在边走边重新规划的行为。
    /// </remarks>
    private static IReadOnlyList<GridPosition> BuildRemainingPath(RobotPlan plan)
    {
        if (plan.Path is not { Count: > 0 } route)
        {
            return Array.Empty<GridPosition>();
        }

        int start = Math.Clamp(plan.PathIndex, 0, route.Count - 1);
        if (start == route.Count - 1)
        {
            return Array.Empty<GridPosition>();
        }

        var remaining = new List<GridPosition>(route.Count - start);
        for (int i = start; i < route.Count; i++)
        {
            remaining.Add(route[i]);
        }

        return remaining;
    }

    /// <summary>把世界坐标换算成网格坐标，越界返回 null。</summary>
    private GridPosition? CellOf(Pose2D pose) =>
        _map.TryGetCell(new WorldPosition(pose.XMeters, pose.YMeters), out GridPosition cell)
            ? cell
            : null;

    private RobotPlan GetPlanOrThrow(string robotId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);

        return _plans.TryGetValue(robotId, out RobotPlan? plan)
            ? plan
            : throw new ArgumentException($"未找到机器人 {robotId}。", nameof(robotId));
    }

    /// <summary>单台机器人的调度计划。</summary>
    private sealed class RobotPlan
    {
        public DispatchState State { get; set; } = DispatchState.Idle;

        public GridPosition? Goal { get; set; }

        public IReadOnlyList<GridPosition>? Path { get; set; }

        public int PathIndex { get; set; }

        /// <summary>本格的两阶段标志：正在转向（还没起步）。</summary>
        public bool NeedsTurn { get; set; }

        /// <summary>本段的位移指令已下发、正在执行。</summary>
        public bool SegmentMoving { get; set; }

        /// <summary>本次下发的直线段在路径上的末索引。段末结算时用它前移 <see cref="PathIndex"/>。</summary>
        public int LegEndIndex { get; set; }

        public string? WaitingFor { get; set; }

        public PathFailureReason LastFailure { get; set; }
    }
}
