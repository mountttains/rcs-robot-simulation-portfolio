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
    /// 人工直连导航中：沿当前朝向直线开向人工指定的世界坐标点。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 这是**唯一的非逐格运动通道**，专用于人工快速复位（例如某台车卡住、
    /// 或需要把它迅速摆到另一处）。自动调度永远不走这个状态。
    /// </para>
    /// <para>
    /// **与自动调度的隔离**：处在此状态的车不参与 <see cref="TryAdvanceDispatch"/> 的
    /// 逐格预约，也不写等待关系与死锁等待图。它只做两件事：沿直线推进寻、到达后交还。
    /// 因此它不可能把死锁算法弄乱。
    /// </para>
    /// </remarks>
    ManualDirect = 7,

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
    /// 单台车允许的连续死锁退让次数的**默认值**。实际生效值取自 <see cref="FleetTuningOptions"/>。
    /// </summary>
    /// <remarks>
    /// 保留这个常量是为了不破坏既有引用（测试与文档都直接引用它）；
    /// 但运行期判定已改用实例字段，否则 EXP-0007 的阈值扫描无从下手。
    /// </remarks>
    public const int MaxRecoveryAttempts = FleetTuningOptions.DefaultMaxRecoveryAttempts;

    /// <summary>
    /// 退让后冷却 tick 数的**默认值**。实际生效值取自 <see cref="FleetTuningOptions"/>。
    /// </summary>
    public const int RetreatCooldownTicks = FleetTuningOptions.DefaultRetreatCooldownTicks;

    /// <summary>
    /// 死锁环停滞判定阈值（tick）的**默认值**。实际生效值取自 <see cref="FleetTuningOptions"/>。
    /// </summary>
    public const int DeadlockStallTicks = FleetTuningOptions.DefaultDeadlockStallTicks;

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
    /// <summary>
    /// 非环阻塞判定阈值（tick）的**默认值**。实际生效值取自 <see cref="FleetTuningOptions"/>。
    /// </summary>
    public const int BlockedStallTicks = FleetTuningOptions.DefaultBlockedStallTicks;

    private readonly GridMap _map;
    private readonly TrafficController _traffic;
    private readonly FleetTuningOptions _tuning;
    private readonly List<AgvRobot> _robots = new();
    private readonly Dictionary<string, RobotPlan> _plans = new();
    private long _tickCount;
    private double _simulatedSeconds;
    private int _deadlockRecoveryCount;

    public FleetSimulation(
        GridMap map,
        IntersectionMap intersections,
        double stepSeconds = 0.05,
        FleetTuningOptions? tuning = null)
    {
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(intersections);

        if (!(stepSeconds > 0.0) || !double.IsFinite(stepSeconds))
        {
            throw new ArgumentOutOfRangeException(nameof(stepSeconds), stepSeconds, "步长必须是有限正数。");
        }

        _tuning = tuning ?? FleetTuningOptions.Default;
        _tuning.Validate();

        _map = map;
        _traffic = new TrafficController(intersections);
        StepSeconds = stepSeconds;
    }

    /// <summary>当前生效的调度阈值。参数化后便于做阈值扫描与 A/B 对比。</summary>
    public FleetTuningOptions Tuning => _tuning;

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
            plan.ManualDirectTarget = null;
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
    public bool PutManualCommand(string robotId, RobotCommand command) =>
        PutManualCommand(robotId, command, out _);

    /// <summary>
    /// 下发一条**手动**硬件指令，并返回被谁挡住。
    /// </summary>
    /// <param name="blockingRobotId">被挡时给出阻挡者编号；通过或不是位移指令时为 null。</param>
    /// <remarks>
    /// 手动通道需要知道「被谁挡住」才能给用户一句有意义的提示。
    /// 但不能把这条信息存进调度状态机——否则看门狗会把它当成永久阻塞。详见下方注解。
    /// </remarks>
    public bool PutManualCommand(string robotId, RobotCommand command, out string? blockingRobotId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        ArgumentNullException.ThrowIfNull(command);

        blockingRobotId = null;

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
            if (!TryReserveManualStep(robot, plan, currentCell, move.DistanceMeters, out string? blocker))
            {
                // 被挡时只把「谁挡住」写进 WaitingFor 供界面一行提示，
                // 但**不**写 BlockedCell / BlockedSinceTick。两类记录区别很具体：
                //
                //   WaitingFor  —— 一次性事实，给人和日志看；
                //   BlockedCell —— 看门狗计时的锤点。写下它，1200 tick 后同一格仍未变，
                //                   车就被判为「永久故障」停机，而用户只是按了一下被挡的键。
                //
                // 等待关系（Wait-For 边）也不写：手动通道没有重试循环，
                // 「正在等」这个状态不存在，写进去会让死锁环把人工操作当成一环。
                plan.WaitingFor = blocker;
                plan.State = DispatchState.Waiting;
                blockingRobotId = blocker;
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
        double distanceMeters,
        out string? blockingRobotId)
    {
        blockingRobotId = null;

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

        // recordWaitRelation: false —— 手动通道不参与死锁检测，见 PutManualCommand 的注解。
        ReservationResult reservation = _traffic.TryReserve(
            robot.RobotId, new[] { currentCell, nextCell }, recordWaitRelation: false);

        if (!reservation.IsGranted)
        {
            // 被挡时仍要占住脚下这一格：否则「申请失败」会顺手把它变成不占位的车。
            _traffic.TryReserve(robot.RobotId, new[] { currentCell }, recordWaitRelation: false);
            blockingRobotId = reservation.BlockingRobotId;
            return false;
        }

        return true;
    }

    /// <summary>
    /// 加入一台机器人。编号重复、起始位姿在地图外、起始格已被占均抛异常。
    /// </summary>
    /// <remarks>
    /// **起始格冲突必须显式失败**。旧实现丢弃了 <see cref="TrafficController.TryReserve"/> 的返回值，
    /// 于是「加车到别人脚下」会静默成功，两台车同格且无任何报错——运行期加车时这几乎必然发生，
    /// 因为界面选格是独立于占用表做的。
    /// </remarks>
    public void AddRobot(AgvRobot robot)
    {
        ArgumentNullException.ThrowIfNull(robot);

        if (_robots.Any(r => r.RobotId == robot.RobotId))
        {
            throw new ArgumentException($"机器人编号 {robot.RobotId} 已存在。", nameof(robot));
        }

        GridPosition? startCell = CellOf(robot.Pose);
        if (startCell is not { } cell)
        {
            throw new ArgumentException(
                $"机器人 {robot.RobotId} 的起始位姿在地图范围之外（{robot.Pose.XMeters:0.###}, {robot.Pose.YMeters:0.###}）。",
                nameof(robot));
        }

        if (!_traffic.Table.IsFree(cell))
        {
            throw new ArgumentException(
                $"机器人 {robot.RobotId} 的起始格 {cell.Row}行{cell.Column}列 已被 {_traffic.Table.GetOwner(cell)} 占用。",
                nameof(robot));
        }

        _robots.Add(robot);
        _plans[robot.RobotId] = new RobotPlan();

        // 初始格立即占住：否则开局那一瞬间别的车可以「合法」挤进同一格。
        _traffic.TryReserve(robot.RobotId, new[] { cell });
    }

    /// <summary>某格当前是否有机器人占着。供界面选空位加车使用。</summary>
    public bool IsCellOccupied(GridPosition cell) => !_traffic.Table.IsFree(cell);

    /// <summary>
    /// 人工直连导航：让车沿当前朝向直接开向目标点，**不走逐格路径**。
    /// </summary>
    /// <param name="robotId">目标机器人。</param>
    /// <param name="targetCell">人工指定的目的格。实际开向该格的格心。</param>
    /// <param name="blockedReason">被拒绝时给出原因；成功时为空。</param>
    /// <returns>成功开始直连返回 true。</returns>
    /// <remarks>
    /// <para>
    /// **用途只有一个：人工快速复位。** 典型场景是某台车卡在路中间、或需要迅速把它
    /// 摆到另一处让出通道。自动调度**从不**调用这个方法，它仍然逐格走 A* 路径。
    /// </para>
    /// <para>
    /// **为什么不做完整几何碰撞检测，而是要求全程通畅**：本仿真的占用粒度只有「格」，
    /// 没有车体半径与足迹。斜向长距离直连会从格与格的缝隙里穿过去，
    /// 若沿途有别的车或障碍，「碰撞」就无从判定。因此这里的规则是：
    /// **从当前位置到目标点的直线所扫过的所有格，必须全部可通行且无人占用**，
    /// 否则整条直连被拒绝。宁可拒绝，也不要造出一条看着像穿模的运动。
    /// </para>
    /// <para>
    /// **沿途格会被独占预约**：不只检查、还要预约，否则另一台车能在本车穿越途中
    /// 开进被扫过的格，检查时成立的前提在行驶中失效（TOCTOU）。
    /// 到达后预约自动收缩到落点那一格，交还给普通调度。
    /// </para>
    /// <para>
    /// **与死锁检测隔离**：不写等待关系（<c>recordWaitRelation: false</c>），
    /// 被拒也不进等待图——人工通道没有重试循环，写进去会让死锁环把人工操作当成一环。
    /// </para>
    /// </remarks>
    public bool StartManualDirectMove(
        string robotId,
        GridPosition targetCell,
        out string? blockedReason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        blockedReason = null;

        AgvRobot robot = FindRobot(robotId)
            ?? throw new ArgumentException($"未找到机器人 {robotId}。", nameof(robotId));

        RobotPlan plan = _plans[robotId];

        if (!_map.IsWalkable(targetCell))
        {
            blockedReason = $"目标格 {targetCell.Row}行{targetCell.Column}列 不可通行";
            return false;
        }

        // 运动中的车能不能接管，取决于它是**哪种运动**：
        //
        //   已在人工直连中 → 拒绝。此时它正沿另一条直线开，中途改方向会从当前位置
        //                    突然拐走，而原来承诺的那条沿线格还占着没人认领。
        //   自动调度中     → 允许。人工介入的本意就是"打断调度、马上照我说的走"，
        //                    拒绝等于要求操作者先手动停车，反而更慢。
        //                    自动段的沿线预约在下面会被整体释放。
        if (plan.State == DispatchState.ManualDirect && !robot.IsIdle)
        {
            blockedReason = "该车正在人工直连中，请等它停稳或先停止";
            return false;
        }

        // 自动调度中的车要接管，必须先让它停下：否则覆盖指令会让它带着旧速度转向。
        if (!robot.IsIdle)
        {
            robot.Stop();
        }

        if (CellOf(robot.Pose) is not { } currentCell)
        {
            blockedReason = "当前位姿在地图范围之外";
            return false;
        }

        if (currentCell == targetCell)
        {
            blockedReason = "目标即当前所在格";
            return false;
        }

        WorldPosition target = _map.GetCellCenter(targetCell);

        if (!TryCollectSweptCells(robot.Pose, target, out List<GridPosition> swept, out string? sweepReason))
        {
            blockedReason = sweepReason;
            return false;
        }

        // 除了脚下这一格，其余被扫到的格都必须是空的。
        foreach (GridPosition cell in swept)
        {
            if (cell == currentCell)
            {
                continue;
            }

            if (!_map.IsWalkable(cell))
            {
                blockedReason = $"直线经过不可通行格 {cell.Row}行{cell.Column}列";
                return false;
            }

            string? owner = _traffic.Table.GetOwner(cell);
            if (owner is not null && !string.Equals(owner, robotId, StringComparison.Ordinal))
            {
                blockedReason = $"直线经过 {owner} 占用的格 {cell.Row}行{cell.Column}列";
                return false;
            }
        }

        ReservationResult reservation = _traffic.TryReserve(robotId, swept, recordWaitRelation: false);
        if (!reservation.IsGranted)
        {
            blockedReason = reservation.BlockingRobotId is { } blocker
                ? $"直线经过 {blocker} 占用的格"
                : "沿线通行申请被拒绝";
            return false;
        }

        // 放弃自动调度的一切：目标、路径、等待关系、退让状态。
        // 不清理的话调度器会拿旧路径继续下发，与直连指令互相覆盖。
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

        plan.State = DispatchState.ManualDirect;
        plan.ManualDirectTarget = target;

        return true;
    }

    /// <summary>
    /// 收集从 <paramref name="from"/> 直线运动到 <paramref name="to"/> 所扫过的全部格。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 采样而不是解析求交：格边长 0.55 m，按 1/8 格步长沿直线取点，任何被扫过的格
    /// 都不可能漏掉（相邻采样点的间距远小于格宽）。解析法（求线段与所有格边界的交点）
    /// 在浮点下更容易漏掉正好擦过顶点的情况。
    /// </para>
    /// <para>
    /// 采样点落在格边界上时按 <c>floor</c> 归格（与 <see cref="GridMap.TryGetCell"/> 一致），
    /// 因此擦过顶点的情形会同时收进两侧的格——这正是我们想要的保守行为。
    /// </para>
    /// </remarks>
    private bool TryCollectSweptCells(
        Pose2D from,
        WorldPosition to,
        out List<GridPosition> swept,
        out string? reason)
    {
        swept = new List<GridPosition>();
        reason = null;

        double dx = to.XMeters - from.XMeters;
        double dy = to.YMeters - from.YMeters;
        double distance = Math.Sqrt((dx * dx) + (dy * dy));

        if (distance < 1e-9)
        {
            return false;
        }

        // 采样步长取 1/8 格：保证每个被扫过的格至少落到一个采样点。
        double sampleStep = _map.CellSizeMeters / 8.0;
        int sampleCount = Math.Max(1, (int)Math.Ceiling(distance / sampleStep));

        // 直线过长时拒绝：一次扫过几十格会让沿线独占把整个场地锁住，
        // 而且"全程通畅"这个前提几乎不可能成立。快速复位本身也该是短距离。
        if (sampleCount > MaxManualDirectSamples)
        {
            reason = $"直线距离过长（约 {(sampleCount * sampleStep) / _map.CellSizeMeters:0} 格），超出直连上限";
            return false;
        }

        var seen = new HashSet<GridPosition>();

        for (int i = 0; i <= sampleCount; i++)
        {
            double ratio = (double)i / sampleCount;
            var point = new WorldPosition(
                from.XMeters + (dx * ratio),
                from.YMeters + (dy * ratio));

            if (!_map.TryGetCell(point, out GridPosition cell))
            {
                reason = "直线超出地图范围";
                return false;
            }

            if (seen.Add(cell))
            {
                swept.Add(cell);
            }
        }

        return swept.Count > 0;
    }

    /// <summary>
    /// 直连采样点的数量上限。
    /// </summary>
    /// <remarks>
    /// 每个正交格边长产生 8 个采样点。取 320 = 40 格：分拣中心对角线约 42 格，
    /// 略小于它——即「大致覆盖半张地图」的直连被允许，再长就拒绝。
    /// 这个上限是**安全阀**而不是精确指标，取值未做参数扫描。
    /// </remarks>
    private const int MaxManualDirectSamples = 320;

    /// <summary>
    /// 推进人工直连导航：朝目标点转向、直线推进、到达后交还调度。
    /// </summary>
    /// <param name="robot">机器人。</param>
    /// <param name="plan">调度计划。</param>
    /// <returns>仍在直连中返回 true（本 tick 已占用，不再进自动调度）。</returns>
    /// <remarks>
    /// <para>
    /// **推进方式**：先转到目标方向，再按剩余距离下发一条位移。若目标方向与当前朝向
    /// 差异很大，位移量按**朝向轴上的投影**取——与自动段同一口径，
    /// 避免"车头没对准却硬走一条斜边"造成超程。
    /// </para>
    /// <para>
    /// **到达判定**：剩余距离小于半格即视为到达。不要求精确落到格心：
    /// 直连的语义就是「开到这附近」，落到格心反而会多走一段。
    /// 到达后把预约收缩到落点那格，状态交还给 Idle，下一 tick 由自动调度接手。
    /// </para>
    /// </remarks>
    private bool AdvanceManualDirect(AgvRobot robot, RobotPlan plan)
    {
        if (plan.ManualDirectTarget is not { } target)
        {
            // 目标丢失（例如被 StopAll 清过）：直接退出直连。
            plan.State = DispatchState.Idle;
            return false;
        }

        double offsetX = target.XMeters - robot.Pose.XMeters;
        double offsetY = target.YMeters - robot.Pose.YMeters;
        double remaining = Math.Sqrt((offsetX * offsetX) + (offsetY * offsetY));

        // 到达：半格以内就算到了。见方法注释。
        if (remaining <= _map.CellSizeMeters * 0.5)
        {
            ArriveFromManualDirect(robot, plan);
            return false;
        }

        // 指令还在执行：什么都不做，等它完成。与自动调度同一纪律。
        if (!robot.IsIdle)
        {
            return true;
        }

        double desired = Math.Atan2(offsetY, offsetX);
        double turnDegrees = Pose2D.ShortestDeltaRadians(robot.Pose.ThetaRadians, desired) * 180.0 / Math.PI;

        // 朝向未对准：先转。这一步不移动，所以下一 tick 会重新进来。
        if (Math.Abs(turnDegrees) > 1.0)
        {
            robot.PutCommand(new RobotCommand.Turn(turnDegrees));
            return true;
        }

        // 朝向已对准：位移取朝向轴上的投影。
        (double dirX, double dirY) = robot.Pose.Direction;
        double distance = Math.Max(0.0, (offsetX * dirX) + (offsetY * dirY));

        if (distance <= 1e-6)
        {
            // 投影为零：说明朝向虽已"对准"但实际垂直（浮点边界情形）。
            // 直接按到达处理，避免原地空转。
            ArriveFromManualDirect(robot, plan);
            return false;
        }

        robot.PutCommand(new RobotCommand.Move(distance));
        return true;
    }

    /// <summary>直连到达：把预约收缩到落点格，状态交还给普通调度。</summary>
    private void ArriveFromManualDirect(AgvRobot robot, RobotPlan plan)
    {
        plan.ManualDirectTarget = null;
        plan.State = DispatchState.Idle;

        _traffic.Release(robot.RobotId);

        if (CellOf(robot.Pose) is { } landed)
        {
            _traffic.TryReserve(robot.RobotId, new[] { landed });
        }
    }

    /// <summary>
    /// 当前朝向能否沿格方向手动行进；若不能，返回把车转正所需的角度（度，带符号）。
    /// </summary>
    /// <param name="robotId">目标机器人。</param>
    /// <param name="suggestedTurnDegrees">
    /// 需要转的角度，单位度，正值为顺时针。已对齐时为 0。
    /// </param>
    /// <returns>朝向已在 8 个格方向之一（容差 1.2°）内返回 true。</returns>
    /// <remarks>
    /// 供界面在长按前进被拒绝时给出可执行的提示（「先转 22°」比「无法前进」有用得多）。
    /// 只读，不改变任何状态。
    /// </remarks>
    public bool IsManualHeadingAligned(string robotId, out double suggestedTurnDegrees)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        suggestedTurnDegrees = 0.0;

        AgvRobot robot = FindRobot(robotId)
            ?? throw new ArgumentException($"未找到机器人 {robotId}。", nameof(robotId));

        (double dirX, double dirY) = robot.Pose.Direction;

        if (TryResolveStep(dirX, dirY, out _, out _, out _))
        {
            return true;
        }

        // 找最近的 45° 倍数，返回带符号的最短差值。
        double degrees = Math.Atan2(dirY, dirX) * 180.0 / Math.PI;
        double snapped = Math.Round(degrees / 45.0) * 45.0;

        suggestedTurnDegrees = Pose2D.ShortestDeltaRadians(
            degrees * Math.PI / 180.0,
            snapped * Math.PI / 180.0) * 180.0 / Math.PI;

        return false;
    }

    /// <summary>
    /// 移除一台机器人：停机、释放预约、从车队与计划表里删除。
    /// </summary>
    /// <returns>确实移除了返回 true；编号不存在返回 false。</returns>
    /// <remarks>
    /// <para>
    /// **不要用「停机后留着」代替移除**：留下的车仍占着脚下那一格，而调度器仍把它
    /// 当成可派车的对象，表现为「已撤走的车还在接活」。
    /// </para>
    /// <para>
    /// 业务层（任务）必须先放手再调用这里：本类不知道任务的存在，删掉一台仍在执行任务的
    /// 车会让那个任务永远停在「已派车」状态。这条约束由
    /// <see cref="Dispatch.SortingDispatcher.ReleaseRobot"/> 侧保证。
    /// </para>
    /// </remarks>
    public bool RemoveRobot(string robotId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);

        AgvRobot? robot = FindRobot(robotId);
        if (robot is null)
        {
            return false;
        }

        robot.Stop();
        _traffic.Release(robotId);

        _robots.Remove(robot);
        _plans.Remove(robotId);
        return true;
    }

    /// <summary>
    /// 手动直行：沿当前朝向往前，把连续空闲格整段预约并一次性下发一条位移指令。
    /// </summary>
    /// <param name="robotId">目标机器人。</param>
    /// <param name="maxDistanceMeters">本次最多走多远（由按压时长或速度上限决定）。</param>
    /// <param name="grantedMeters">实际下发的位移长度；被挡时为 0。</param>
    /// <returns>是否下发了指令。</returns>
    /// <remarks>
    /// <para>
    /// **为什么不用「一格一条 Move」实现长按**：覆盖语义下每次下发都会
    /// <see cref="AgvRobot.PutCommand"/> 里的 <c>LinearMotion.Reset()</c> 把速度清零，
    /// 于是每格都要从 0 重新加速、到格心刹到 0，长按前进会变成一顿一顿的。
    /// 整段一次下发让梯形曲线在整段内只做一次加速—匀速—减速，手感才是「按住就走」。
    /// </para>
    /// <para>
    /// **为什么可以整段下发而不违反逐格确认**：这里的「整段」是沿**单一朝向**逐格扫描出来的
    /// 连续空闲格，扫描时就逐格问过占用表，且落表是原子的（任一格被占则整段缩短到它前面）。
    /// 与自动调度「整段独占」是同一个不变量，不是绕过。
    /// </para>
    /// <para>
    /// 与 <see cref="PutManualCommand"/> 的分工：那个是「一步一格」的严格语义（测试与单步键控都用它），
    /// 被挡就整体拒绝；这个负责长按时的连续行进，被挡就把行程缩短，不整体失败。
    /// </para>
    /// </remarks>
    public bool PutManualForwardRun(
        string robotId,
        double maxDistanceMeters,
        out double grantedMeters)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        grantedMeters = 0.0;

        if (!(maxDistanceMeters > 0.0) || !double.IsFinite(maxDistanceMeters))
        {
            return false;
        }

        AgvRobot robot = FindRobot(robotId)
            ?? throw new ArgumentException($"未找到机器人 {robotId}。", nameof(robotId));

        RobotPlan plan = _plans[robotId];

        if (plan.State == DispatchState.DeadlockRecoveryFailed || !robot.IsIdle)
        {
            return false;
        }

        if (CellOf(robot.Pose) is not { } currentCell)
        {
            return false;
        }

        // 手动接管：放弃原目标与路径。与 PutManualCommand 同口径。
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

        // 沿朝向逐格扫描。用格心差而不是「位姿 + 距离」推进，
        // 否则起始带横向偏移时扫描链会逐渐偏离格中心线（与自动段同样的漂移成因）。
        (double dirX, double dirY) = robot.Pose.Direction;

        if (!TryResolveStep(dirX, dirY, out int stepRow, out int stepColumn, out bool isDiagonal))
        {
            // 朝向不对齐 8 个方向中的任何一个：先拒绝，让用户把车转正。
            // 贪心地「找个最近的格凑数」会在车头与运动方向之间制造看不见的夹角，
            // 表现是车斜着蹭过格线，比拒绝更难排查。
            return false;
        }

        // 斜向一步走对角，长度是格边长的 √2 倍；正交一步就是一格。
        double stepLength = isDiagonal
            ? _map.CellSizeMeters * Math.Sqrt(2.0)
            : _map.CellSizeMeters;

        var run = new List<GridPosition> { currentCell };
        GridPosition cursor = currentCell;
        int maxCells = Math.Max(1, (int)Math.Floor(maxDistanceMeters / stepLength));

        for (int i = 0; i < maxCells; i++)
        {
            var next = new GridPosition(cursor.Row + stepRow, cursor.Column + stepColumn);

            if (!_map.IsWalkable(next) || _traffic.Table.GetOwner(next) is not null)
            {
                break;
            }

            // corner-cut 规则：斜向一步会**擦过**两个侧格的公共顶点。
            // 侧格里有障碍或别的车时不能走——那一步会从它身上切过去。
            // 车体在仿真里只有「格」这一种占用粒度（没有半径/足迹），
            // 所以这条侧格检查就是唯一的几何防撞手段，不能省。
            if (isDiagonal)
            {
                var sideA = new GridPosition(cursor.Row + stepRow, cursor.Column);
                var sideB = new GridPosition(cursor.Row, cursor.Column + stepColumn);

                if (!_map.IsWalkable(sideA) || !_map.IsWalkable(sideB) ||
                    _traffic.Table.GetOwner(sideA) is not null ||
                    _traffic.Table.GetOwner(sideB) is not null)
                {
                    break;
                }

                // 侧格也要预约：只检查不预约的话，另一台车可以在本车穿越途中开进侧格，
                // 于是「检查时为空」这个前提在行驶过程中失效（TOCTOU）。
                // 代价是斜向长距离行进会占住一条三格宽的带，因此单次行程不宜过长。
                run.Add(sideA);
                run.Add(sideB);
            }

            run.Add(next);
            cursor = next;
        }

        if (cursor == currentCell)
        {
            // 一格都进不去：仍占住脚下格，保持「不占位的车不存在」这个不变量。
            _traffic.Release(robotId);
            _traffic.TryReserve(robotId, new[] { currentCell }, recordWaitRelation: false);
            plan.State = DispatchState.Idle;
            return false;
        }

        ReservationResult reservation = _traffic.TryReserve(robotId, run, recordWaitRelation: false);
        if (!reservation.IsGranted)
        {
            // 扫描时是空的，落表时被别人抢先：把行程缩到脚下这一格。
            _traffic.Release(robotId);
            _traffic.TryReserve(robotId, new[] { currentCell }, recordWaitRelation: false);
            plan.State = DispatchState.Idle;
            plan.WaitingFor = reservation.BlockingRobotId;
            return false;
        }

        // 位移量取「最后那个自由格的格心」在朝向轴上的投影：
        // 停车点可能带偏移，直接乘格数会把它再叠一次。
        WorldPosition lastCenter = _map.GetCellCenter(cursor);
        double distance = Math.Max(0.0, AxialProjection(robot.Pose, lastCenter));

        if (distance <= 1e-6)
        {
            plan.State = DispatchState.Idle;
            return false;
        }

        plan.State = DispatchState.Executing;
        robot.PutCommand(new RobotCommand.Move(distance));
        grantedMeters = distance;
        return true;
    }

    /// <summary>
    /// 把朝向吸附到 8 个格方向之一，得到一步的行列增量。
    /// </summary>
    /// <param name="isDiagonal">这一步是否为对角（需要 corner-cut 侧格检查）。</param>
    /// <returns>朝向与任何一个格方向的夹角超过约 1.2° 时返回 false。</returns>
    /// <remarks>
    /// <para>
    /// **容差取 0.03（分量差）而不是更宽的值**：因为这里不是「就近取整」而是「必须真的朝向那个方向」。
    /// 若容差放宽到 ±5°，一辆朝 40° 的车会被当成走 45°，视觉上车头与运动方向出现 5° 夹角，
    /// 表现为「斜着蹭」，而这种偏差在连续行走中会累积成横向漂移。
    /// </para>
    /// <para>
    /// 15° 的转向步进能精确落在 0°／45°／90° 上（<see cref="RotationMotion"/> 到达时会吸附到精确角度），
    /// 因此严格容差不影响正常操作，只拦真正的「没转正」。
    /// </para>
    /// </remarks>
    private static bool TryResolveStep(
        double dirX,
        double dirY,
        out int stepRow,
        out int stepColumn,
        out bool isDiagonal)
    {
        stepRow = 0;
        stepColumn = 0;
        isDiagonal = false;

        const double componentTolerance = 0.03;

        double absX = Math.Abs(dirX);
        double absY = Math.Abs(dirY);

        // 纯竖直或纯水平：另一分量接近 0。
        if (absX <= componentTolerance)
        {
            stepRow = Math.Sign(dirY);
            return stepRow != 0;
        }

        if (absY <= componentTolerance)
        {
            stepColumn = Math.Sign(dirX);
            return stepColumn != 0;
        }

        // 对角：两分量绝对值相等。
        if (Math.Abs(absX - absY) <= componentTolerance)
        {
            stepRow = Math.Sign(dirY);
            stepColumn = Math.Sign(dirX);
            isDiagonal = true;
            return true;
        }

        return false;
    }

    /// <summary>
    /// 立即停止单台机器人：清空指令槽、速度归零、释放预约，但**保留位姿并继续占住脚下格**。
    /// </summary>
    /// <remarks>
    /// 与 <see cref="StopAll"/> 的区别是范围为单台，且重占脚下格。手动键控的「松开即停」走这里：
    /// 松开键时必须立刻断掉正在执行的转向，否则车会按指令把剩下的角度转完。
    /// 与 <see cref="PutManualCommand"/> 一致，本方法不写任何等待/死锁记账。
    /// </remarks>
    public void StopRobot(string robotId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);

        AgvRobot robot = FindRobot(robotId)
            ?? throw new ArgumentException($"未找到机器人 {robotId}。", nameof(robotId));

        RobotPlan plan = _plans[robotId];

        robot.Stop();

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
        plan.ManualDirectTarget = null;
        plan.State = DispatchState.Idle;

        _traffic.Release(robotId);

        // 车还站在这里，这一格必须继续占住。
        if (CellOf(robot.Pose) is { } parked)
        {
            _traffic.TryReserve(robotId, new[] { parked });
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

        // 人工直连中又被下达了自动目标：放弃直连，回到逐格调度。
        // 不清理的话车会停在 ManualDirect 状态且同时持有 Goal，两个通道都不动它。
        plan.ManualDirectTarget = null;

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
        if (victimPlan.RecoveryAttempts > _tuning.MaxRecoveryAttempts)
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

        plan.RetreatCooldownUntilTick = _tickCount + _tuning.RetreatCooldownTicks;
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

            if (_tickCount - plan.BlockedSinceTick < _tuning.BlockedStallTicks)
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

            if (_tickCount - plan.DeadlockSinceTick >= _tuning.DeadlockStallTicks)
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

        // 人工直连中：走独立通道，**完全不进**逐格预约与死锁逻辑。
        // 这是自动调度与人工操作的唯一隔离点，删掉这一行就会让直连的车
        // 被调度器当成"有目标但没有路径"而重新规划。
        if (plan.State == DispatchState.ManualDirect)
        {
            return AdvanceManualDirect(robot, plan);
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
            int segmentEnd = FindStraightSegmentEnd(route, plan.PathIndex);

            // 滑动视窗：只预约前方有限格。整段预约（历史行为）一次把整条直线段锁死，
            // 后车必须等前车走完整段才能进入，这是「路口空转」的主要来源
            // （ADR-0003 问题 P-2）。视窗模式把锁定范围缩到 N 格，走完再续约。
            //
            // 代价必须说清：换约频次随 1/N 上升，每 tick 都要重新全量检查占用；
            // N 过小（如 1）时退化成逐格锁，两车在路口中间相遇会互相等待——
            // 那正是 TrafficController 类注释里明确要避免的死锁形状。
            if (_tuning.SegmentReservationCells > 0)
            {
                int windowEnd = Math.Min(segmentEnd, plan.PathIndex + _tuning.SegmentReservationCells);
                segmentEnd = windowEnd;
            }

            var segmentCells = new List<GridPosition>(segmentEnd - plan.PathIndex + 1);
            for (int i = plan.PathIndex; i <= segmentEnd; i++)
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
            plan.LegEndIndex = segmentEnd;
        }

        plan.State = DispatchState.Executing;

        // 拿到预约才下发指令：这是本类存在的核心理由。
        IssueCommandForSegment(robot, route, plan.PathIndex, plan.LegEndIndex, plan);
        return true;
    }

    /// <summary>
    /// 长时间被同一格阻塞时尝试换一条路，绕开当前拥堵。
    /// </summary>
    /// <param name="goal">最终目标格。</param>
    /// <param name="currentCell">机器人当前所在格。</param>
    /// <returns>确实换了新路径返回 true。</returns>
    /// <remarks>
    /// <para>
    /// **默认不启用**：<see cref="FleetTuningOptions.ReplanAfterBlockedTicks"/> 为 0 时直接返回。
    /// 实测开启后是负优化（死锁恢复 8 → 2374 次），详见该参数的说明。
    /// </para>
    /// <para>
    /// **只在不拥塞的替选路径确实存在时才换**。若新路径与旧路径前半段完全相同，
    /// 换过去等于把同一次等待重新计时一遍，还会丢掉已拿到的预约——净亏损。
    /// 因此要求新路径在「被阻塞格之前」就与原路径分叉。
    /// </para>
    /// <para>
    /// **不做全局最优**：这是一次局部脱困，不是重新做全程规划。
    /// 求全局最优需要把其它车的计划路径全当成动态障碍放进搜索空间，
    /// 那是时空 A*（带时间维）的范畴，代价与复杂度都远超当前阶段需要。
    /// </para>
    /// </remarks>
    private bool TryReplanAroundBlockage(
        AgvRobot robot,
        RobotPlan plan,
        GridPosition goal,
        GridPosition currentCell)
    {
        if (_tuning.ReplanAfterBlockedTicks <= 0)
        {
            return false;
        }

        // 还在排队初期：不动。刚被挡就换路会让路径在拥堵时反复横跳。
        if (plan.BlockedSinceTick < 0 || _tickCount - plan.BlockedSinceTick < _tuning.ReplanAfterBlockedTicks)
        {
            return false;
        }

        // 同一段阻塞只试一次重规划：失败后继续每 tick 重算毫无意义，
        // 只会把 CPU 烧在同一个必然失败的搜索上。
        if (plan.LastReplanBlockedTick == plan.BlockedSinceTick)
        {
            return false;
        }

        plan.LastReplanBlockedTick = plan.BlockedSinceTick;

        // 把「别人占着的格」当作临时障碍参与搜索。
        //
        // 这是本次脱困的关键：不加这一步，重算出来的路径会与旧路径一模一样
        // （同一张图、同一起终点，A* 是确定性的），于是「重试」变成纯空转。
        HashSet<GridPosition> blocked = CollectBlockedCells(robot.RobotId);

        PathResult detour = Pathfinder.FindPath(_map, currentCell, goal, blocked);
        if (!detour.Success)
        {
            // 绕不开是正常结果（走廊只有一条路时必然如此）。保持原路径继续排队，
            // 交给死锁恢复与看门狗兜底，不要把目标清掉。
            return false;
        }

        // 新路径必须真的不同：前几步就与原路径分叉才算有效脱困。
        if (!IsDifferentRoute(plan.Path, plan.PathIndex, detour.Cells))
        {
            return false;
        }

        plan.Path = detour.Cells;
        plan.PathIndex = 0;
        plan.LegEndIndex = 0;
        plan.SegmentMoving = false;
        plan.NeedsTurn = false;
        plan.ReservationShrunk = false;
        plan.State = DispatchState.AwaitingReservation;

        // 旧预约必须释放，否则旧路径上的格会一直被占着，别人也过不去。
        // 但脚下这一格要立刻重占——车还站在这里。
        _traffic.Release(robot.RobotId);
        _traffic.TryReserve(robot.RobotId, new[] { currentCell });

        return true;
    }

    /// <summary>收集当前被其它机器人占着的格，供重规划当作临时障碍。</summary>
    private HashSet<GridPosition> CollectBlockedCells(string selfId)
    {
        var blocked = new HashSet<GridPosition>();

        foreach (AgvRobot other in _robots)
        {
            if (string.Equals(other.RobotId, selfId, StringComparison.Ordinal))
            {
                continue;
            }

            foreach (GridPosition cell in _traffic.GetHeldCells(other.RobotId))
            {
                blocked.Add(cell);
            }
        }

        return blocked;
    }

    /// <summary>
    /// 两条路线在「原路径尚未走过的那一段」上是否不同。
    /// </summary>
    /// <remarks>
    /// 只比前几步：绕行的意义在于**尽早分叉**。若新路径前五格与旧路径相同，
    /// 那么它同样会撞上同一个阻塞格，换过去只是白丢预约。
    /// </remarks>
    private static bool IsDifferentRoute(
        IReadOnlyList<GridPosition>? oldRoute,
        int pathIndex,
        IReadOnlyList<GridPosition> newRoute)
    {
        if (oldRoute is null || oldRoute.Count == 0)
        {
            return true;
        }

        int lookAhead = Math.Min(5, Math.Min(oldRoute.Count - pathIndex, newRoute.Count));

        for (int i = 0; i < lookAhead; i++)
        {
            if (oldRoute[pathIndex + i] != newRoute[i])
            {
                return true;
            }
        }

        return false;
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

        /// <summary>
        /// 上一次尝试重规划时所处的阻塞计时的起点（<see cref="BlockedSinceTick"/>）。
        /// </summary>
        /// <remarks>
        /// 与 <see cref="BlockedSinceTick"/> 比对即可判断「这一段阻塞已经试过重规划」。
        /// 不这样记账的话，每 tick 都会重跑一次必然失败的搜索——
        /// 走廊只有一条路时重规划永远失败，而失败的重算要烧掉一次完整 A*。
        /// </remarks>
        public long LastReplanBlockedTick { get; set; } = -1;

        /// <summary>
        /// 人工直连导航的目标点（世界坐标，米）。非 <see cref="DispatchState.ManualDirect"/> 时为 null。
        /// </summary>
        /// <remarks>
        /// 存世界坐标而不是格：人工指定的是「开到这里」，不该被格心量化。
        /// 配合这个通道的语义（快速复位）保留连续坐标才是合理的。
        /// </remarks>
        public WorldPosition? ManualDirectTarget { get; set; }

        public PathFailureReason LastFailure { get; set; }
    }
}
