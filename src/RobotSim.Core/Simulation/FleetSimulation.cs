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

    /// <summary>死锁恢复中：正在退回上一安全格。</summary>
    Recovering = 5,

    /// <summary>
    /// 死锁恢复失败：连续多次退让仍无法解开，机器人已停机并释放预约。
    /// 这是一个**显式失败态**，不参与后续调度，以免静默卡住而无法察觉。
    /// </summary>
    DeadlockRecoveryFailed = 6,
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
/// <param name="RecoveryAttempts">
/// 连续死锁退让次数。成功走完一段或到达目标后归零。
/// 该值大于 <see cref="FleetSimulation.MaxRecoveryAttempts"/> 时机器人转入
/// <see cref="DispatchState.DeadlockRecoveryFailed"/>。
/// </param>
/// <param name="ReservedPath">
/// 当前**已拿到预约**的格段（含脚下那一格），无预约时为空。
/// <para>
/// 与 <see cref="RemainingPath"/> 的区别是「承诺强度」：<c>RemainingPath</c> 是引擎计划要走的
/// 整条路线，<c>ReservedPath</c> 是交通层已经授予、其他车不可能抢走的那些格。
/// 界面应当只画后者——把整条计划都画出来，等于向操作者承诺一段尚未被仲裁的行程，
/// 而真机指令是单条覆盖、不排队的（纪要 32:40），中途随时可能被让行改写。
/// </para>
/// </param>
public readonly record struct AgvSnapshot(
    string RobotId,
    Pose2D Pose,
    DispatchState State,
    GridPosition Cell,
    double SpeedMps,
    GridPosition? GoalCell,
    string? WaitingForRobotId,
    IReadOnlyList<GridPosition> RemainingPath,
    int RecoveryAttempts = 0,
    IReadOnlyList<GridPosition>? ReservedPath = null);

/// <summary>多机仿真快照。</summary>
/// <param name="Robots">全部机器人快照，按编号升序。</param>
/// <param name="TickCount">已推进的仿真步数。</param>
/// <param name="SimulatedSeconds">仿真时间。</param>
/// <param name="DeadlockCycle">检测到的死锁环，无则为空。</param>
public sealed record FleetSnapshot(
    IReadOnlyList<AgvSnapshot> Robots,
    long TickCount,
    double SimulatedSeconds,
    IReadOnlyList<string> DeadlockCycle)
{
    /// <summary>
    /// 已进入明确失败态（死锁恢复无解）的机器人编号，按编号升序。
    /// </summary>
    /// <remarks>
    /// 与 <see cref="AgvSnapshot.State"/> 是同一事实的两种读法：
    /// 单机看状态，整体看这张表。不放进主构造参数，避免破坏既有构造调用。
    /// </remarks>
    public IReadOnlyList<string> StuckRobotIds => Robots
        .Where(r => r.State == DispatchState.DeadlockRecoveryFailed)
        .Select(r => r.RobotId)
        .ToArray();
}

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
/// <para>
/// **死锁自动恢复**：整段独占 + 换约仍会在「互相都拿不到下一段」时形成等待环。
/// 恢复动作只在快照之外多出一个步骤——选一台受害车退回它已经走过的一格，
/// 把前方预约让给阻塞方。交通控制依旧只授予/释放资源，位移由本类下发指令完成，
/// 机器人位姿始终由 <see cref="AgvRobot.Advance"/> 推进，不存在瞬移。
/// </para>
/// </remarks>
public sealed class FleetSimulation
{
    /// <summary>
    /// 单台车允许的连续死锁退让次数。超过即判定恢复无解，转入
    /// <see cref="DispatchState.DeadlockRecoveryFailed"/>。
    /// </summary>
    /// <remarks>
    /// 计数在「重新下发前进位移指令」时归零，因此这里量的是**连续无效**的次数，
    /// 而不是整个任务期间的累计次数。
    /// </remarks>
    public const int MaxRecoveryAttempts = 3;

    /// <summary>
    /// 退让后的冷却 tick 数。退让刚完成时不要立刻抢回原位，
    /// 先给阻塞方几个 tick 把车开过去，否则两车会原地来回推。
    /// </summary>
    public const int RetreatCooldownTicks = 80;

    /// <summary>
    /// 死锁环停滞判定阈值（tick）：环里某车从首次进入环起过了这么久仍在环里，
    /// 判定恢复无解，转入 <see cref="DispatchState.DeadlockRecoveryFailed"/>。
    /// </summary>
    /// <remarks>
    /// 只管**成环**的情形。不成环的永久阻塞由
    /// <see cref="BlockedStallTicks"/> 单独管——那条路径上根本没有环，
    /// 用这个阈值永远触发不了。
    /// </remarks>
    public const int DeadlockStallTicks = 600;

    /// <summary>
    /// 非环阻塞判定阈值（tick）：同一个阻塞方格不动超过这么久，判定永久受阻，
    /// 转入 <see cref="DispatchState.DeadlockRecoveryFailed"/>。
    /// </summary>
    /// <remarks>
    /// <para>
    /// **为什么需要这条**：<see cref="TrafficController.FindDeadlockCycle"/> 找的是等待环。
    /// 「A 等 B、B 不等任何人」不构成环，于是
    /// <see cref="EnforceCycleStallWatchdog"/> 不会跑、
    /// <see cref="PlanDeadlockRecovery"/> 也一早就 return。结果是等待方**永远**停在
    /// <see cref="DispatchState.Waiting"/>，界面上那句「等待让行」再也不变，
    /// 任务只能靠调度层的无进展超时兜底（默认 120 秒），产能为 0。
    /// </para>
    /// <para>
    /// 判据取「阻塞方格一直没变」而不是「等得久」：正常排队时阻塞方格会随前车前进而换掉，
    /// 计时随之清零；只有前车真的纹丝不动，计时才会累加到这个阈值。
    /// 因此它对繁忙但仍在流动的路口零误伤，不需要靠调大阈值来避让干扰。
    /// </para>
    /// <para>
    /// 阈值取得比 <see cref="DeadlockStallTicks"/> 大一倍：这条路径上没有退让动作，
    /// 一触发就是「停车退出服务」，宁可多等一会儿也不要误杀正在被慢慢疏解的车。
    /// </para>
    /// </remarks>
    public const int BlockedStallTicks = 1200;

    private readonly GridMap _map;
    private readonly TrafficController _traffic;
    private readonly List<AgvRobot> _robots = new();
    private readonly Dictionary<string, RobotPlan> _plans = new();
    private long _tickCount;
    private double _simulatedSeconds;
    private int _deadlockRecoveryCount;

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

    /// <summary>累计执行过的死锁退让动作次数，用于诊断与验收。</summary>
    public int DeadlockRecoveryCount => _deadlockRecoveryCount;

    /// <summary>
    /// 死锁受害者选择规则。默认 <see cref="DeadlockVictimRule.LongestWaiting"/>。
    /// </summary>
    /// <remarks>
    /// 可写是为了做反向实验：换成 <see cref="DeadlockVictimRule.Random"/> 后，
    /// 同一场景的恢复结果不再可复现，单测里的确定性判据应当 FAIL。
    /// </remarks>
    public DeadlockVictimRule VictimRule { get; set; } = DeadlockVictimRule.LongestWaiting;

    /// <summary>
    /// 随机源。仅在 <see cref="VictimRule"/> 为 <see cref="DeadlockVictimRule.Random"/> 时使用。
    /// </summary>
    /// <remarks>
    /// 必须由调用方按种子构造；不给就用确定性选择，绝不隐式引入不可复现行为。
    /// </remarks>
    public Random? VictimRandom { get; set; }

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
            plan.WaitingFor = null;
            plan.WaitingSinceTick = -1;
            plan.RecoveryAttempts = 0;
            plan.RetreatTarget = null;
            plan.RetreatStep = null;
            plan.RetreatCooldownUntilTick = 0;
            plan.ReservationShrunk = false;
        }
    }

    /// <summary>
    /// 下发一条**手动**硬件指令（键盘控制等），但必须经过交通仲裁。
    /// </summary>
    /// <param name="robotId">目标机器人。</param>
    /// <param name="command">硬件指令。</param>
    /// <returns>是否真的下发。<c>false</c> 表示被交通层挡下，机器人原地不动。</returns>
    /// <remarks>
    /// <para>
    /// **为什么不能直接调 <see cref="AgvRobot.PutCommand"/>**：那条路径没有任何仲裁，
    /// 命令会原样落到机器人身上。实测两车相距一格时连按两次前进，
    /// 中心距从 1.10 m 一路压到 0.248 m 并判定为同一格 ——
    /// 界面上就是一台车从另一台上碾过去。
    /// </para>
    /// <para>
    /// 仲裁口径与自动调度**完全一致**，不允许手动通道另立一套：先算出这一步会进入哪一格，
    /// 再把「脚下格 + 目标格」作为一段向 <see cref="TrafficController.TryReserve"/> 申请。
    /// 目标格被别人占着就拒绝，与自动调度时「等下一格空出来」是同一个判定，
    /// 只是手动模式下没有重试循环，直接把拒绝返回给调用方。
    /// </para>
    /// <para>
    /// 转向不需要仲裁：原地转向不改变占据的格。但转向会清掉调度计划里的段状态，
    /// 因此手动介入后必须把计划重置为「无目标」，否则调度器会拿旧路径继续下发指令，
    /// 与手动操作互相覆盖。
    /// </para>
    /// </remarks>
    public bool PutManualCommand(string robotId, RobotCommand command)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        ArgumentNullException.ThrowIfNull(command);

        AgvRobot robot = FindRobot(robotId)
            ?? throw new ArgumentException($"未找到机器人 {robotId}。", nameof(robotId));

        RobotPlan plan = _plans[robotId];

        // 失败态的车不参与调度，也不接受手动指令：它已经停机并只占着脚下这一格，
        // 让它动起来会让「已判停」这个状态名不副实。
        if (plan.State == DispatchState.DeadlockRecoveryFailed)
        {
            return false;
        }

        if (CellOf(robot.Pose) is not { } currentCell)
        {
            return false;
        }

        // 手动接管：放弃原目标与路径，避免调度器与手动操作各下发一半。
        plan.Goal = null;
        plan.Path = null;
        plan.PathIndex = 0;
        plan.NeedsTurn = false;
        plan.SegmentMoving = false;
        plan.LegEndIndex = 0;
        plan.WaitingFor = null;
        plan.WaitingSinceTick = -1;
        plan.BlockedCell = null;
        plan.BlockedSinceTick = -1;
        plan.RecoveryAttempts = 0;
        plan.RetreatTarget = null;
        plan.RetreatStep = null;
        plan.RetreatCooldownUntilTick = 0;
        plan.ReservationShrunk = false;

        if (command is RobotCommand.Move move)
        {
            if (!TryReserveManualStep(robot, plan, currentCell, move.DistanceMeters))
            {
                plan.State = DispatchState.Waiting;
                return false;
            }

            plan.State = DispatchState.Executing;
            robot.PutCommand(command);
            return true;
        }

        // 转向：只保留脚下这一格。
        _traffic.Release(robotId);
        _traffic.TryReserve(robotId, new[] { currentCell });
        plan.State = DispatchState.Idle;
        robot.PutCommand(command);
        return true;
    }

    /// <summary>
    /// 为手动位移申请目标格；通过则返回 true。
    /// </summary>
    /// <remarks>
    /// 位移为负（倒车）时也按「进入车尾那一格」申请——占据的格不因倒车而与前进不同，
    /// 只按前进方向算会让倒车绕过仲裁。
    /// </remarks>
    private bool TryReserveManualStep(
        AgvRobot robot,
        RobotPlan plan,
        GridPosition currentCell,
        double distanceMeters)
    {
        // 走不到一格就不换格，无需申请：把脚下这一格续上即可。
        if (!(Math.Abs(distanceMeters) >= _map.CellSizeMeters))
        {
            _traffic.Release(robot.RobotId);
            _traffic.TryReserve(robot.RobotId, new[] { currentCell });
            return true;
        }

        // 目标格 = 沿朝向轴前进（倒车则后退）一格。
        (double dirX, double dirY) = robot.Pose.Direction;
        double sign = distanceMeters >= 0.0 ? 1.0 : -1.0;
        WorldPosition ahead = new(
            robot.Pose.XMeters + (dirX * sign * _map.CellSizeMeters),
            robot.Pose.YMeters + (dirY * sign * _map.CellSizeMeters));

        if (!_map.TryGetCell(ahead, out GridPosition nextCell) || !_map.IsWalkable(nextCell))
        {
            return false;
        }

        ReservationResult reservation = _traffic.TryReserve(robot.RobotId, new[] { currentCell, nextCell });
        if (!reservation.IsGranted)
        {
            plan.WaitingFor = reservation.BlockingRobotId;
            plan.WaitingSinceTick = _tickCount;
            plan.BlockedCell = reservation.BlockingCell;
            plan.BlockedSinceTick = _tickCount;

            // 被挡时仍要占住脚下这一格：否则「申请失败」会顺手把它变成不占位的车。
            _traffic.TryReserve(robot.RobotId, new[] { currentCell });
            return false;
        }

        return true;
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
        plan.WaitingFor = null;
        plan.WaitingSinceTick = -1;
        plan.RecoveryAttempts = 0;
        plan.RetreatTarget = null;
        plan.RetreatStep = null;
        plan.RetreatCooldownUntilTick = 0;
        plan.ReservationShrunk = false;

        // 换目标要释放旧预约，否则旧路径上的格永远被占着。
        _traffic.Release(robotId);

        // 但**脚下这一格必须立刻重新占住**：机器人还站在这里。
        //
        // 只 Release 不重占会制造「不占位的车」——它在等待让行期间 held == 0，
        // 于是别的车完全合法地把这一格当成自己的路径格开进来，
        // 表现为「两车同格」甚至「穿过停在原地的车」。
        // 实测：三车场景里 R02 在 Waiting 中 held 恒为 0，被 R01 直接开进它所在的格。
        // 旧路径碰巧从不经过别人脚下，所以这个洞一直没被触发。
        if (FindRobot(robotId) is { } ownRobot && CellOf(ownRobot.Pose) is { } ownCell)
        {
            _traffic.TryReserve(robotId, new[] { ownCell });
        }
    }

    /// <summary>推进一步：死锁恢复 → 规划 → 预约 → 下发 → 推进物理。</summary>
    public void Step()
    {
        // 非环阻塞的兜底必须放在最前：PlanDeadlockRecovery 在「没有环」时会立刻 return，
        // 而恰恰是这种情况下等待方会被无声地永久挂住。
        EnforceBlockedStallWatchdog();

        // 死锁恢复要在调度循环之前决定：本 tick 的退让动作必须优先于新的前进申请，
        // 否则被阻塞方会在受害者释放格之前又白白失败一次。
        PlanDeadlockRecovery();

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
    /// 检出死锁环后安排一次退让。只做决定，不动机器人——位移由 <see cref="TryAdvanceRetreat"/> 下发。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 一次只安排一台受害者：环里的车同一 tick 内互相退让会互相抵消，谁都退不成。
    /// </para>
    /// <para>
    /// **受害者选择规则（假设，待与导师确认）**：等待时间最长者优先退让；
    /// 平手时剩余路径最短者优先；再平手按编号升序。
    /// 依据：等得最久的车本来就在饿着，继续让它等下去会把队头阻塞放大；
    /// 而剩余路径短的车少走一格占总里程的比例更小，让它退让对总量的影响最小。
    /// 编号升序只为保证同一场景每次选同一台，让恢复过程可复现。
    /// </para>
    /// </remarks>
    private void PlanDeadlockRecovery()
    {
        IReadOnlyList<string> cycle = _traffic.FindDeadlockCycle();

        if (cycle.Count == 0)
        {
            foreach (RobotPlan plan in _plans.Values)
            {
                plan.DeadlockSinceTick = -1;
            }

            return;
        }

        EnforceCycleStallWatchdog(cycle);

        // 已有一台在退让：等它退完再谈下一个环。
        if (_plans.Values.Any(p => p.RetreatTarget is not null))
        {
            return;
        }

        var candidateList = new List<RecoveryCandidate>(cycle.Count);

        foreach (string id in cycle.OrderBy(x => x, StringComparer.Ordinal))
        {
            if (!_plans.TryGetValue(id, out RobotPlan? plan))
            {
                continue;
            }

            if (plan.State is DispatchState.DeadlockRecoveryFailed or DispatchState.Arrived)
            {
                continue;
            }

            // 冷却期间的受害者不重复退让：退完先让一步，给阻塞方时间开过去。
            if (_tickCount < plan.RetreatCooldownUntilTick)
            {
                continue;
            }

            AgvRobot? robot = FindRobot(id);
            if (robot is not { IsIdle: true })
            {
                // 还没停稳的车不能退：仓促反向会让它带着旧速度撞回去。
                continue;
            }

            if (!TryFindRetreatTarget(robot, plan, id, cycle, out RetreatIntent intent))
            {
                continue;
            }

            long waitingSince = plan.WaitingSinceTick >= 0 ? plan.WaitingSinceTick : _tickCount;
            int remaining = plan.Path is { } route ? Math.Max(0, route.Count - 1 - plan.PathIndex) : 0;
            candidateList.Add(new RecoveryCandidate(
                id, waitingSince, remaining, intent.Target, intent.Step, intent.RequiresReplan));
        }

        RecoveryCandidate? picked = DeadlockRecoveryPolicy.SelectVictim(candidateList, VictimRule, VictimRandom);
        if (picked is not { } victim)
        {
            // 本 tick 无人可退（没走过路、退让无益、或还在冷却）。保持现状等下一 tick，
            // 兜底交给 <see cref="EnforceCycleStallWatchdog"/>，不允许静默卡住。
            return;
        }

        RobotPlan victimPlan = _plans[victim.RobotId];
        victimPlan.RetreatTarget = victim.SafeTarget;
        victimPlan.RetreatStep = victim.FirstStep;
        victimPlan.RetreatRequiresReplan = victim.RequiresReplan;
        victimPlan.State = DispatchState.Recovering;
        victimPlan.RecoveryAttempts++;

        // 连续退让无效果：判定恢复无解，转入可观测失败态，不再无限重试。
        if (victimPlan.RecoveryAttempts > MaxRecoveryAttempts)
        {
            FailRobot(victim.RobotId, victimPlan);
        }
    }

    /// <summary>
    /// 找出一格可以退的**安全格**，并给出下一小步的落点。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 安全格的定义：**当前无他人预约**，且**不在环内其它车还没走完的路径上**。
    /// </para>
    /// <para>
    /// 后半句是关键：同一条走廊上退一格并不解开死锁——退到的位置依然在对方的必经之路上，
    /// 对方还是过不去，两车只会在原地来回推。只有退到对方路径之外，让让才真正变成「让对方过去」。
    /// 找不到这样的格就不让，交给看门狗报失败，而不是做一个无效动作假装恢复。
    /// </para>
    /// <para>
    /// 两档优先级：先退已经在既定路径上走过的格（路径不用换，代价最小）；
    /// 都不行才退到路径外的相邻格，并标记需要重新规划。
    /// </para>
    /// </remarks>
    private bool TryFindRetreatTarget(
        AgvRobot robot,
        RobotPlan plan,
        string selfId,
        IReadOnlyList<string> cycle,
        out RetreatIntent intent)
    {
        intent = default;

        if (CellOf(robot.Pose) is not { } currentCell)
        {
            return false;
        }

        var blocked = CollectCycleRemainingCells(selfId, cycle);
        if (blocked.Count == 0)
        {
            return false;
        }

        IReadOnlyList<GridPosition>? route = plan.Path;

        // 第一档：退到既定路径上**已经走过**的格，路径一字不改，代价最小。
        if (route is { Count: > 0 } && plan.PathIndex >= 1 && plan.PathIndex < route.Count)
        {
            GridPosition first = route[plan.PathIndex - 1];
            if (IsAdjacent(currentCell, first) &&
                _map.IsWalkable(first) &&
                IsRetreatCellFree(first, selfId))
            {
                for (int i = plan.PathIndex - 1; i >= 0; i--)
                {
                    GridPosition cell = route[i];
                    if (!_map.IsWalkable(cell) || blocked.Contains(cell) || !IsRetreatCellFree(cell, selfId))
                    {
                        continue;
                    }

                    intent = new RetreatIntent(cell, first, RequiresReplan: false);
                    return true;
                }
            }
        }

        // 第二档：退到路径外的相邻安全格，退完后重新规划。
        // 这条路给「一步都还没走、身后没有历史格」的车留出退让手段——
        // 它往往正是刚被堵在环入口的那台，恰恰最该退。
        //
        // **假设**：退让格必须是**相邻**格（一次倒车能到），不允许长途绕行。
        // 这是为「退让本身不撞车」服务的：跨格退让会穿过未经预约的中间格。
        Span<GridPosition> neighbors = stackalloc GridPosition[4];
        neighbors[0] = new GridPosition(currentCell.Row - 1, currentCell.Column);
        neighbors[1] = new GridPosition(currentCell.Row, currentCell.Column + 1);
        neighbors[2] = new GridPosition(currentCell.Row + 1, currentCell.Column);
        neighbors[3] = new GridPosition(currentCell.Row, currentCell.Column - 1);

        foreach (GridPosition neighbor in neighbors)
        {
            if (!_map.IsWalkable(neighbor) || blocked.Contains(neighbor) || !IsRetreatCellFree(neighbor, selfId))
            {
                continue;
            }

            // 退到自己路径的前方等于没退，排除。
            if (route is { Count: > 0 } && IsOnRouteAhead(route, plan.PathIndex, neighbor))
            {
                continue;
            }

            intent = new RetreatIntent(neighbor, neighbor, RequiresReplan: true);
            return true;
        }

        return false;
    }

    /// <summary>两格是否四邻接相邻。用曼哈顿距离判定，与网格邻接口径一致。</summary>
    private static bool IsAdjacent(GridPosition a, GridPosition b) =>
        Math.Abs(a.Row - b.Row) + Math.Abs(a.Column - b.Column) == 1;

    /// <summary>环内其它车剩余路径的并集。退让落点必须落在它之外。</summary>
    private HashSet<GridPosition> CollectCycleRemainingCells(string selfId, IReadOnlyList<string> cycle)
    {
        var blocked = new HashSet<GridPosition>();

        foreach (string otherId in cycle)
        {
            if (string.Equals(otherId, selfId, StringComparison.Ordinal))
            {
                continue;
            }

            if (_plans.TryGetValue(otherId, out RobotPlan? other) && other.Path is { Count: > 0 } otherRoute)
            {
                int from = Math.Clamp(other.PathIndex, 0, otherRoute.Count - 1);
                for (int i = from; i < otherRoute.Count; i++)
                {
                    blocked.Add(otherRoute[i]);
                }
            }
        }

        return blocked;
    }

    /// <summary>某格是否可以被自己退过去：空闲或本来就自己持有。</summary>
    private bool IsRetreatCellFree(GridPosition cell, string selfId)
    {
        string? owner = _traffic.Table.GetOwner(cell);
        return owner is null || string.Equals(owner, selfId, StringComparison.Ordinal);
    }

    /// <summary>某格是否在自己路径的当前位置或前方。</summary>
    private static bool IsOnRouteAhead(IReadOnlyList<GridPosition> route, int pathIndex, GridPosition cell)
    {
        for (int i = Math.Max(0, pathIndex); i < route.Count; i++)
        {
            if (route[i] == cell)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 执行退让：保留「所在格 + 下一小步」、释放前方整段，再下发后退指令。
    /// </summary>
    /// <remarks>
    /// 顺序不能反。先退后释放的话，机器人一边往后走一边仍占着前方整段，
    /// 阻塞方拿不到任何资源，环根本没被解开；而退让目标格若没有先锁住，
    /// 别人可能在这一 tick 抢走它，机器人退过去就撞在别人的预约格上。
    /// </remarks>
    private bool TryAdvanceRetreat(AgvRobot robot, RobotPlan plan)
    {
        plan.State = DispatchState.Recovering;

        if (!robot.IsIdle)
        {
            return false;
        }

        if (plan.RetreatTarget is not { } target || plan.Path is not { } route)
        {
            AbortRetreat(plan);
            return false;
        }

        if (CellOf(robot.Pose) is not { } currentCell)
        {
            AbortRetreat(plan);
            return false;
        }

        if (currentCell == target)
        {
            CompleteRetreat(robot, plan, target);
            return false;
        }

        // 退让是逐格后退，不是一次跳好几格：每一格都要重新申请、都要真实跑完。
        GridPosition step = plan.RetreatStep ?? FindPreviousCellOnRoute(route, currentCell) ?? target;

        ReservationResult reservation = _traffic.TryReserve(robot.RobotId, new[] { currentCell, step });
        if (!reservation.IsGranted)
        {
            // 目标已被抢走：本次退让作废，下一 tick 重新选受害者。
            AbortRetreat(plan);
            return false;
        }

        WorldPosition center = _map.GetCellCenter(step);
        double desired = Math.Atan2(
            center.YMeters - robot.Pose.YMeters,
            center.XMeters - robot.Pose.XMeters);

        double deltaDegrees = Pose2D.ShortestDeltaRadians(robot.Pose.ThetaRadians, desired) * 180.0 / Math.PI;

        if (Math.Abs(deltaDegrees) <= 1.0)
        {
            // 车头已对准退让格：前进，距离取沿轴的投影（正）。
            robot.PutCommand(new RobotCommand.Move(Math.Max(0.0, AxialProjection(robot.Pose, center))));
        }
        else if (Math.Abs(Math.Abs(deltaDegrees) - 180.0) <= 1.0)
        {
            // 退让格在正后方：倒车。倒车不改变朝向，与真机一致。
            // 此处投影是**负数**，倒车距离要取它的绝对值再取负，保留负数而不是 0。
            robot.PutCommand(new RobotCommand.Move(-Math.Abs(AxialProjection(robot.Pose, center))));
        }
        else
        {
            // 拐角处朝向不对：原地转正，下一 tick 再下发位移。
            robot.PutCommand(new RobotCommand.Turn(deltaDegrees));
            return false;
        }

        _deadlockRecoveryCount++;
        return false;
    }

    /// <summary>退让到位后的收尾：把路径索引退回去、预约收缩到脚下这一格、进入让行冷却。</summary>
    private void CompleteRetreat(AgvRobot robot, RobotPlan plan, GridPosition target)
    {
        bool requiresReplan = plan.RetreatRequiresReplan;

        plan.RetreatTarget = null;
        plan.RetreatStep = null;
        plan.RetreatRequiresReplan = false;
        plan.SegmentMoving = false;
        plan.NeedsTurn = false;
        plan.LegEndIndex = 0;
        plan.WaitingFor = null;
        plan.WaitingSinceTick = -1;

        if (requiresReplan)
        {
            // 退到了路径外：旧路径已不连续，必须重新规划。
            // 这不违背「界面路径稳定」——那条约束针对的是正常行进，
            // 而退让本身已经让位置回退了，旧路径不可能还成立。
            plan.Path = null;
            plan.PathIndex = 0;
            plan.ReservationShrunk = false;
        }
        else if (plan.Path is { } route)
        {
            // 既定路径不变，只把索引退回到安全格。
            for (int i = 0; i < route.Count; i++)
            {
                if (route[i] == target)
                {
                    plan.PathIndex = i;
                    break;
                }
            }
        }

        // 只留脚下这一格：前方全放给阻塞方，否则环还在。
        _traffic.TryReserve(robot.RobotId, new[] { target });

        plan.RetreatCooldownUntilTick = _tickCount + RetreatCooldownTicks;
        plan.State = DispatchState.Recovering;
    }

    /// <summary>退让放弃：收回标志，让这台车下一 tick 还能被重新选中。</summary>
    private static void AbortRetreat(RobotPlan plan)
    {
        plan.RetreatTarget = null;
        plan.RetreatStep = null;
        plan.RetreatRequiresReplan = false;
        plan.State = DispatchState.Waiting;
    }

    /// <summary>在路径上找某格的前一格；找不到返回 null。</summary>
    private static GridPosition? FindPreviousCellOnRoute(IReadOnlyList<GridPosition> route, GridPosition cell)
    {
        for (int i = 1; i < route.Count; i++)
        {
            if (route[i] == cell)
            {
                return route[i - 1];
            }
        }

        return null;
    }

    /// <summary>
    /// 到达后把整段预约收缩到脚下这一格。
    /// </summary>
    /// <remarks>
    /// 不收缩的话，最后一段的预约会永久占着整条走廊——包括后面根本不会再去的格。
    /// 他人无法通行，环也永远解不开。到达后车只在原地停着，占住脚下这一格就够。
    /// </remarks>
    private void ShrinkReservationToCurrentCell(AgvRobot robot, RobotPlan plan)
    {
        if (plan.ReservationShrunk)
        {
            return;
        }

        if (CellOf(robot.Pose) is { } cell)
        {
            _traffic.TryReserve(robot.RobotId, new[] { cell });
            plan.ReservationShrunk = true;
        }
    }

    /// <summary>把某台车转入明确的失败态：停机、释放预约、只保留当前格。</summary>
    private void FailRobot(string robotId, RobotPlan plan)
    {
        AgvRobot? robot = FindRobot(robotId);
        robot?.Stop();

        GridPosition? cell = robot is null ? null : CellOf(robot.Pose);
        _traffic.Release(robotId);

        // 车还停在原地，这一格必须继续占住，否则别人会「合法」地开进来。
        if (cell is { } parked)
        {
            _traffic.TryReserve(robotId, new[] { parked });
        }

        plan.State = DispatchState.DeadlockRecoveryFailed;
        plan.RetreatTarget = null;
        plan.RetreatStep = null;
        plan.SegmentMoving = false;
        plan.NeedsTurn = false;
        plan.LegEndIndex = 0;
        plan.WaitingFor = null;
        plan.WaitingSinceTick = -1;
    }

    /// <summary>
    /// 非环阻塞看门狗：等待方持续等**同一个方格**超过 <see cref="BlockedStallTicks"/>，
    /// 判定永久受阻，转入 <see cref="DispatchState.DeadlockRecoveryFailed"/>。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 与 <see cref="EnforceCycleStallWatchdog"/> 的分工：那个管成环的死锁（能抓出环、
    /// 能选受害车退让）；这个管**不成环**的单向永久阻塞——阻塞方占着一格停那儿不动，
    /// 等待方等它，而它不等任何人。等待环算法看不见这种形状，必须单独兜底。
    /// </para>
    /// <para>
    /// 计时锚在**阻塞方格**上而不是「等了多久」：正常排队时前车开走、阻塞方格随即改变，
    /// 计时自动清零；只有前车真的不动，格子才会一直是同一个。
    /// </para>
    /// </remarks>
    private void EnforceBlockedStallWatchdog()
    {
        foreach (KeyValuePair<string, RobotPlan> entry in _plans)
        {
            RobotPlan plan = entry.Value;

            // 退让中、已失败、已到达都不计：它们本来就不该被这条规则判停。
            if (plan.State is not DispatchState.Waiting ||
                plan.BlockedCell is not { } blockedCell)
            {
                plan.BlockedCell = null;
                plan.BlockedSinceTick = -1;
                continue;
            }

            if (plan.BlockedSinceTick < 0)
            {
                plan.BlockedSinceTick = _tickCount;
                continue;
            }

            if (_tickCount - plan.BlockedSinceTick < BlockedStallTicks)
            {
                continue;
            }

            FailRobot(entry.Key, plan);

            // 记账：把这次判停写进最后失败原因，界面与日志能看出是「被同一格卡住」
            // 而不是规划失败——两者的处置完全不同，混在一起就没法诊断。
            plan.LastFailure = PathFailureReason.Unreachable;
        }
    }

    /// <remarks>
    /// 与 <see cref="MaxRecoveryAttempts"/> 互补：那个管「退了 N 次都没用」，
    /// 这个管「连一次都退不了」（无安全格可退），两者都不允许静默卡住。
    /// </remarks>
    private void EnforceCycleStallWatchdog(IReadOnlyList<string> cycle)
    {
        var nowInCycle = new HashSet<string>(cycle, StringComparer.Ordinal);

        foreach (KeyValuePair<string, RobotPlan> entry in _plans)
        {
            RobotPlan plan = entry.Value;

            if (!nowInCycle.Contains(entry.Key))
            {
                plan.DeadlockSinceTick = -1;
                continue;
            }

            if (plan.DeadlockSinceTick < 0)
            {
                plan.DeadlockSinceTick = _tickCount;
                continue;
            }

            if (plan.State == DispatchState.DeadlockRecoveryFailed)
            {
                continue;
            }

            if (_tickCount - plan.DeadlockSinceTick >= DeadlockStallTicks)
            {
                FailRobot(entry.Key, plan);
            }
        }
    }

    private AgvRobot? FindRobot(string robotId) =>
        _robots.FirstOrDefault(r => string.Equals(r.RobotId, robotId, StringComparison.Ordinal));

    /// <summary>
    /// 推进某台车的调度决策。返回 true 表示本 tick 允许它运动。
    /// </summary>
    private bool TryAdvanceDispatch(AgvRobot robot, RobotPlan plan)
    {
        // 已进入失败态的车不再参与调度：它停位不动、预约已释放，其它车照常跑。
        if (plan.State == DispatchState.DeadlockRecoveryFailed)
        {
            return false;
        }

        // 死锁退让中的车走另一条路径，不与正常前进抢预约。
        if (plan.RetreatTarget is not null)
        {
            return TryAdvanceRetreat(robot, plan);
        }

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
            plan.ReservationShrunk = false;
            plan.State = DispatchState.AwaitingReservation;
        }

        IReadOnlyList<GridPosition> route = plan.Path!;

        // 路径已走完但仍未到目标格（浮点位置偏差）→ 收尾。
        if (plan.PathIndex >= route.Count - 1 && robot.IsIdle)
        {
            ShrinkReservationToCurrentCell(robot, plan);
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
            ShrinkReservationToCurrentCell(robot, plan);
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
                // 记下从哪一 tick 开始等，受害者选择要用「等待最久」这个量。
                if (plan.State != DispatchState.Waiting)
                {
                    plan.WaitingSinceTick = _tickCount;
                }

                plan.State = DispatchState.Waiting;
                plan.WaitingFor = reservation.BlockingRobotId;

                // 阻塞方格变了就重新计时：说明前面在动，只是这一格刚被别人占住，
                // 属于正常排队而不是永久阻塞。只有一直是同一格才算卡死。
                if (plan.BlockedCell != reservation.BlockingCell)
                {
                    plan.BlockedCell = reservation.BlockingCell;
                    plan.BlockedSinceTick = _tickCount;
                }

                return false;
            }

            plan.WaitingFor = null;
            plan.WaitingSinceTick = -1;
            plan.BlockedCell = null;
            plan.BlockedSinceTick = -1;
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
    /// <para>
    /// **朝向必须对准「段首向段末」的轴向，不能对准「当前位置到段末格心」的连线。**
    /// 机器人是连续位姿，可以停在格内任意一点；起点带横向偏移时，后者与前者的夹角
    /// 不为零，车头就会斜着走完整段，把偏移一路放大成横向漂移，
    /// 累计过半个格边长后 <c>floor(pose / cellSize)</c> 反算的所在格就与真实位置脱节，
    /// 贴着墙行驶时表现为「穿墙」。因此这里用**路径上相邻两格的格心差**定方向，
    /// 那是严格轴向的，与车实际站在格内哪里无关。
    /// </para>
    /// </remarks>
    private void IssueCommandForSegment(
        AgvRobot robot,
        IReadOnlyList<GridPosition> route,
        int startIndex,
        int endIndex,
        RobotPlan plan)
    {
        GridPosition targetCell = route[endIndex];
        WorldPosition target = _map.GetCellCenter(targetCell);

        // 段内行进方向：取路径上「段首→段首的下一格」的格心差。
        // startIndex == endIndex 时（单格段）退化为当前位置到该格心的连线，
        // 此时段内只有一格，用连线方向不会引入跨格横向漂移。
        double desired;
        if (endIndex > startIndex && startIndex >= 0 && startIndex + 1 < route.Count)
        {
            WorldPosition from = _map.GetCellCenter(route[startIndex]);
            WorldPosition to = _map.GetCellCenter(route[startIndex + 1]);
            desired = Math.Atan2(to.YMeters - from.YMeters, to.XMeters - from.XMeters);
        }
        else
        {
            desired = Math.Atan2(
                target.YMeters - robot.Pose.YMeters,
                target.XMeters - robot.Pose.XMeters);
        }

        double turnDegrees = Pose2D.ShortestDeltaRadians(robot.Pose.ThetaRadians, desired) * 180.0 / Math.PI;

        if (Math.Abs(turnDegrees) > 1.0)
        {
            // 先只下发转向。下一 tick 车空闲后会重新走到这里，那时角度已对齐，
            // 于是按同一段（LegEndIndex 仍是同一个值，因为 LegIssued 未置位）下发位移。
            robot.PutCommand(new RobotCommand.Turn(turnDegrees));
            plan.NeedsTurn = true;
            return;
        }

        // 位移量取「目标格心相对当前位置」在**朝向轴上**的投影，不能取两点欧氏距离，
        // 也不能取「格数 × 格边长」。
        //
        // <para>
        // 三种取法各自错在哪：
        // <list type="bullet">
        //   <item><b>格数 × 格边长</b>：忽略停车偏移，每次 StopAll/让行都叠一次，累计过半格后穿墙（实测 40705 次）；</item>
        //   <item><b>两点欧氏距离</b>：车头是轴向的，沿轴走斜边长度必然超程，
        //         每段都多走 <c>√(a²+o²) − a</c>，越走越偏，实测反而恶化；</item>
        //   <item><b>轴向投影</b>（当前）：车头朝哪就走多远，与真机一致。
        //         垂直方向的分量留给后续段自然收敛，不会累积放大。</item>
        // </list>
        // </para>
        (double dirX, double dirY) = robot.Pose.Direction;
        double offsetX = target.XMeters - robot.Pose.XMeters;
        double offsetY = target.YMeters - robot.Pose.YMeters;

        // 朝向已对准，投影必然为正；夹到 0 只防浮点噪声造成负位移（会被当成倒车）。
        double distance = Math.Max(0.0, (offsetX * dirX) + (offsetY * dirY));

        robot.PutCommand(new RobotCommand.Move(distance));
        plan.SegmentMoving = true;

        // 真正重新跑起来 = 上一次退让有效，连续无效计数归零。
        plan.RecoveryAttempts = 0;
    }

    /// <summary>
    /// 两点差在朝向轴上的**带符号**投影：正为车头前方，负为正后方。
    /// </summary>
    /// <remarks>
    /// 不在这里夹正负：前进与倒车对符号的用法相反。夹成非负会让倒车退化成 0，
    /// 表现为「退让不发任何位移指令」——既有退让测试正是这么发现的。
    /// </remarks>
    private static double AxialProjection(Pose2D pose, WorldPosition target)
    {
        (double dirX, double dirY) = pose.Direction;
        double offsetX = target.XMeters - pose.XMeters;
        double offsetY = target.YMeters - pose.YMeters;
        return (offsetX * dirX) + (offsetY * dirY);
    }

    /// <summary>当前位姿到某格中心的直线距离，单位米。</summary>
    /// <remarks>
    /// 不用 <c>格数 × 格边长</c> 代替：连续位姿下机器人可以停在格内任意位置，
    /// 两者之差正是偏移量，而偏移量必须靠下一次位移自然吸收掉。
    /// </remarks>
    private static double DistanceToCellCenter(Pose2D pose, WorldPosition cellCenter)
    {
        double dx = cellCenter.XMeters - pose.XMeters;
        double dy = cellCenter.YMeters - pose.YMeters;
        return Math.Sqrt((dx * dx) + (dy * dy));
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
                BuildRemainingPath(plan),
                plan.RecoveryAttempts,
                _traffic.GetHeldCellsCopy(robot.RobotId)));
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

    /// <summary>
    /// 一次退让意图：退到哪里、下一小步落在哪、是否需要重规划。
    /// </summary>
    private readonly record struct RetreatIntent(
        GridPosition Target,
        GridPosition Step,
        bool RequiresReplan);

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

        /// <summary>进入 <see cref="DispatchState.Waiting"/> 的 tick。−1 表示当前不在等待。</summary>
        public long WaitingSinceTick { get; set; } = -1;

        /// <summary>连续死锁退让次数。重新下发前进位移或重新下达目标时归零。</summary>
        public int RecoveryAttempts { get; set; }

        /// <summary>正在退让时最终要退到的安全格；非退让状态为 null。</summary>
        public GridPosition? RetreatTarget { get; set; }

        /// <summary>退让路径上的下一小步（逐格后退，不跳格）。</summary>
        public GridPosition? RetreatStep { get; set; }

        /// <summary>退到的位置不在既定路径上，退完后必须重新规划。</summary>
        public bool RetreatRequiresReplan { get; set; }

        /// <summary>退让冷却截止 tick。在此之前不再选它当受害者。</summary>
        public long RetreatCooldownUntilTick { get; set; }

        // 首次进入死锁环的 tick。−1 表示当前不在环里。
        public long DeadlockSinceTick { get; set; } = -1;

        /// <summary>进入等待时记下的阻塞方格。等的是同一格就不重置计时。</summary>
        public GridPosition? BlockedCell { get; set; }

        /// <summary>从哪一 tick 开始持续等同一个阻塞方格。−1 表示当前不计时。</summary>
        public long BlockedSinceTick { get; set; } = -1;

        /// <summary>到达后已把预约收缩到脚下单格，不再重复收缩。</summary>
        public bool ReservationShrunk { get; set; }

        public PathFailureReason LastFailure { get; set; }
    }
}
