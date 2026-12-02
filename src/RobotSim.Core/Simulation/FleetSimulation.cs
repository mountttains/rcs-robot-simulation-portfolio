using RobotSim.Core.Adapters.Devices;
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
/// <param name="ManualDirectTarget">
/// 人工直连的世界坐标目标，非直连时为 null。界面必须据此绘制真实直线路径，
/// 不能把 <paramref name="ReservedPath"/> 当作运动轨迹；后者还包含斜穿时用于
/// 车体足迹保护、但并不实际经过的侧格。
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
    IReadOnlyList<GridPosition>? ReservedPath = null,
    WorldPosition? ManualDirectTarget = null,
    bool HasManualForwardLookahead = false);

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
/// 多机运行累计指标。用于比较路径规划、交通控制和调度策略，不参与控制决策。
/// </summary>
public readonly record struct FleetRuntimeMetrics(
    long TickCount,
    double SimulatedSeconds,
    double TotalDrivingDistanceMeters,
    double TotalTurnDegrees,
    long WaitingRobotTicks,
    int ReservationRejectionCount,
    int PathPlanningCount,
    double TotalPathPlanningMilliseconds,
    int DeadlockRecoveryCount,
    int DeadlockAutoRetryCount,
    int TrafficAwarePlanningCount = 0,
    int TrafficAwarePlanningFallbackCount = 0)
{
    public double AveragePathPlanningMilliseconds =>
        PathPlanningCount > 0
            ? TotalPathPlanningMilliseconds / PathPlanningCount
            : 0.0;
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
    private readonly ITrafficPolicy _traffic;
    private readonly FleetTuningOptions _tuning;
    private readonly IPathPlanner _pathPlanner;
    private readonly IPathExecutionPlanner _executionPlanner;
    private readonly Func<AgvRobot, IRobotDevicePort> _devicePortFactory;
    private readonly List<AgvRobot> _robots = new();
    private readonly Dictionary<string, RobotTrack> _tracks = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IRobotDevicePort> _devicePorts =
        new(StringComparer.Ordinal);
    private readonly Dictionary<string, RobotPlan> _plans = new();
    private long _tickCount;
    private double _simulatedSeconds;
    private int _deadlockRecoveryCount;
    private int _deadlockAutoRetryCount;
    private double _totalDrivingDistanceMeters;
    private double _totalTurnDegrees;
    private long _waitingRobotTicks;
    private int _reservationRejectionCount;
    private int _pathPlanningCount;
    private double _totalPathPlanningMilliseconds;
    private int _trafficAwarePlanningCount;
    private int _trafficAwarePlanningFallbackCount;

    public FleetSimulation(
        GridMap map,
        IntersectionMap intersections,
        double stepSeconds = 0.05,
        FleetTuningOptions? tuning = null,
        IPathPlanner? pathPlanner = null,
        ITrafficPolicy? trafficPolicy = null,
        IPathExecutionPlanner? executionPlanner = null,
        Func<AgvRobot, IRobotDevicePort>? devicePortFactory = null)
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
        _traffic = trafficPolicy ?? new TrafficController(intersections);
        _pathPlanner = pathPlanner ?? new PathfinderPlanner();
        _executionPlanner = executionPlanner ?? new DefaultPathExecutionPlanner();
        _devicePortFactory = devicePortFactory ?? (robot => new SimulationDeviceAdapter(robot));
        StepSeconds = stepSeconds;
    }

    /// <summary>当前生效的调度阈值。参数化后便于做阈值扫描与 A/B 对比。</summary>
    public FleetTuningOptions Tuning => _tuning;

    /// <summary>当前路径规划端口。替换它即可切换候选算法，无需修改仿真推进主循环。</summary>
    public IPathPlanner PathPlanner => _pathPlanner;

    /// <summary>当前路径执行规划端口。替换它即可改变段拆分与动作生成，无需改推进主循环。</summary>
    public IPathExecutionPlanner ExecutionPlanner => _executionPlanner;

    /// <summary>仿真步长，单位秒。</summary>
    public double StepSeconds { get; }

    /// <summary>已推进步数。</summary>
    public long TickCount => _tickCount;

    /// <summary>累计执行过的死锁退让动作次数，用于诊断与验收。</summary>
    public int DeadlockRecoveryCount => _deadlockRecoveryCount;

    /// <summary>
    /// 失败态被自动清除、重新投入调度的次数。
    /// </summary>
    /// <remarks>
    /// 与 <see cref="DeadlockRecoveryCount"/> 分开计：那个是「主动退让让路」，
    /// 这个是「自己卡死后重试」。混在一起看不出是哪条机制在起作用。
    /// 该值持续偏高说明阈值或退让判据仍有问题，值得单独排查。
    /// </remarks>
    public int DeadlockAutoRetryCount => _deadlockAutoRetryCount;

    /// <summary>读取累计运行指标。</summary>
    public FleetRuntimeMetrics GetRuntimeMetrics() =>
        new(
            _tickCount,
            _simulatedSeconds,
            _totalDrivingDistanceMeters,
            _totalTurnDegrees,
            _waitingRobotTicks,
            _reservationRejectionCount,
            _pathPlanningCount,
            _totalPathPlanningMilliseconds,
            _deadlockRecoveryCount,
            _deadlockAutoRetryCount,
            _trafficAwarePlanningCount,
            _trafficAwarePlanningFallbackCount);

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
    public ITrafficPolicy Traffic => _traffic;

    /// <summary>
    /// 当前全部机器人的只读列表。
    /// </summary>
    /// <remarks>
    /// 仅供**直接下发硬件指令**的入口使用（键盘控制、测试）。
    /// 正常调度不应绕过 <see cref="SetGoal"/> 自己碰机器人，否则预约就不成立。
    /// </remarks>
    public IReadOnlyList<AgvRobot> Robots => _robots;

    /// <summary>操作层机器人注册表。编号与推算位姿以本表为准。</summary>
    public IReadOnlyCollection<RobotTrack> Tracks => _tracks.Values;

    /// <summary>读取指定机器人的设备端口；当前生产实现为仿真适配器。</summary>
    public IRobotDevicePort GetDevicePort(string robotId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        return _devicePorts.TryGetValue(robotId, out IRobotDevicePort? port)
            ? port
            : throw new ArgumentException($"未找到机器人 {robotId}。", nameof(robotId));
    }

    private DeviceCommandResult SubmitDeviceCommand(AgvRobot robot, RobotCommand command) =>
        GetDevicePort(robot.RobotId).TrySubmit(command);

    /// <summary>读取某机器人的操作层推算位姿。</summary>
    public Pose2D GetTrackedPose(string robotId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        return _tracks.TryGetValue(robotId, out RobotTrack? track)
            ? track.TrackedPose
            : throw new ArgumentException($"未找到机器人 {robotId}。", nameof(robotId));
    }

    /// <summary>尝试读取操作层推算位姿，找不到机器人时返回 false。</summary>
    public bool TryGetTrackedPose(string robotId, out Pose2D pose)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);

        if (_tracks.TryGetValue(robotId, out RobotTrack? track))
        {
            pose = track.TrackedPose;
            return true;
        }

        pose = default;
        return false;
    }

    /// <summary>立即停止全部机器人：清空指令槽并丢弃目标。</summary>
    public void StopAll()
    {
        foreach (AgvRobot robot in _robots)
        {
            robot.Stop();
            _traffic.Release(robot.RobotId);

            RobotPlan plan = _plans[robot.RobotId];
            plan.Goal = null;
            plan.Execution.Clear();
            plan.State = DispatchState.Idle;
            plan.WaitingFor = null;
            plan.WaitingSinceTick = -1;
            plan.RecoveryAttempts = 0;
            plan.RetreatTarget = null;
            plan.RetreatStep = null;
            plan.RetreatCooldownUntilTick = 0;
            plan.ReservationShrunk = false;
            plan.ManualDirectTarget = null;
            plan.ManualForwardRun = null;
            plan.ManualMotion = false;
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
        ClearPlanForManualTakeover(plan);
        plan.ManualMotion = true;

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
            DeviceCommandResult result = SubmitDeviceCommand(robot, command);
            if (!result.IsAccepted)
            {
                plan.State = DispatchState.Idle;
            }

            return result.IsAccepted;
        }

        // 转向：只保留脚下这一格。
        _traffic.Release(robotId);
        _traffic.TryReserve(robotId, new[] { currentCell });
        plan.State = DispatchState.Idle;
        return SubmitDeviceCommand(robot, command).IsAccepted;
    }

    /// <summary>
    /// 手动接管时清空调度计划里的一切「意图」：目标、路径、路径游标、等待、退让、人工直连目标。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 提成一处是因为此前有九处各写一遍，字段清单一旦分叉就会漏。已经漏过一次：
    /// <see cref="RobotPlan.ManualDirectTarget"/> 在手动接管时没被清，
    /// 于是「先人工直连、再按 W」会留下一个过期的直连目标，
    /// 切换目的地后车会朝那个旧点开过去。
    /// </para>
    /// <para>
    /// 只清意图，不动预约、不动位姿、不动机器人：这三项由调用方按自己的语义处置
    ///（手动转向要保留脚下格、手动前进要重新扫格、切换自动要释放旧路线）。
    /// </para>
    /// </remarks>
    private static void ClearPlanForManualTakeover(RobotPlan plan)
    {
        plan.Goal = null;
        plan.Execution.Clear();
        plan.WaitingFor = null;
        plan.WaitingSinceTick = -1;
        plan.BlockedCell = null;
        plan.BlockedSinceTick = -1;
        plan.RecoveryAttempts = 0;
        plan.RetreatTarget = null;
        plan.RetreatStep = null;
        plan.RetreatRequiresReplan = false;
        plan.RetreatCooldownUntilTick = 0;
        plan.ReservationShrunk = false;
        plan.ManualForwardRun = null;
        plan.ManualDirectTarget = null;
    }

    /// <summary>
    /// 为手动位移申请目标格；通过则返回 true。
    /// </summary>
    /// <remarks>
    /// 只处理前进：本阶段机器人不支持倒车（<see cref="RobotCommand.Move"/> 在构造处拒绝负距），
    /// 因此目标格恒为「沿朝向轴前方一格」。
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

        // 目标格 = 沿朝向轴前进一格。
        (double dirX, double dirY) = robot.Pose.Direction;
        WorldPosition ahead = new(
            robot.Pose.XMeters + (dirX * _map.CellSizeMeters),
            robot.Pose.YMeters + (dirY * _map.CellSizeMeters));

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
        _tracks[robot.RobotId] = new RobotTrack(robot.RobotId, robot, robot.Pose);
        IRobotDevicePort devicePort = _devicePortFactory(robot)
            ?? throw new InvalidOperationException(
                $"机器人 {robot.RobotId} 的设备端口工厂返回 null。");
        if (!string.Equals(devicePort.RobotId, robot.RobotId, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"设备端口编号 {devicePort.RobotId} 与机器人 {robot.RobotId} 不一致。");
        }

        _devicePorts[robot.RobotId] = devicePort;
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

        // 自动调度或已有直连中的车都可以改派。先停住当前运动，再从当前真实位姿
        // 重新扫描新直线；新路线校验和换约成功之前不清理旧目标，因此新目标不可达时
        // 仍可恢复旧直连，不会把机器人留在“无目标但已停机”的中间态。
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

        double dx = target.XMeters - robot.Pose.XMeters;
        double dy = target.YMeters - robot.Pose.YMeters;
        double distance = Math.Sqrt((dx * dx) + (dy * dy));

        if (distance < 1e-9)
        {
            blockedReason = "目标即当前位姿";
            return false;
        }

        SweptRun run = TraceRun(
            new WorldPosition(robot.Pose.XMeters, robot.Pose.YMeters),
            (dx / distance, dy / distance),
            distance,
            robotId);

        if (run.BlockingReason is { } reason)
        {
            blockedReason = reason;
            return false;
        }

        if (run.ReachableMeters < distance - BoundaryToleranceMeters)
        {
            blockedReason = "直线超出地图范围";
            return false;
        }

        // 一次扫过太多格会让沿线独占把场地锁住，而且「全程通畅」几乎不可能成立。
        if (run.Cells.Count > MaxManualDirectCells)
        {
            blockedReason = $"直线经过约 {run.Cells.Count} 格，超出直连上限 {MaxManualDirectCells} 格";
            return false;
        }

        ReservationResult reservation = _traffic.TryReserve(robotId, run.Cells, recordWaitRelation: false);
        if (!reservation.IsGranted)
        {
            blockedReason = reservation.BlockingRobotId is { } blocker
                ? $"直线经过 {blocker} 占用的格"
                : "沿线通行申请被拒绝";
            return false;
        }

        // 放弃自动调度与人工计划的一切：目标、路径、等待关系、退让状态、旧的直连目标。
        // 不清的话调度器会拿旧路径继续下发，与直连指令互相覆盖。
        ClearPlanForManualTakeover(plan);
        plan.ManualMotion = true;

        plan.State = DispatchState.ManualDirect;
        plan.ManualDirectTarget = target;

        return true;
    }

    /// <summary>
    /// 沿给定方向扫描一段行程所经过的格，并给出「可以安全前进多远」。
    /// </summary>
    /// <param name="origin">起点世界坐标。</param>
    /// <param name="unitDirection">单位方向向量。可以不是格方向：任意朝向都要能走。</param>
    /// <param name="maxDistanceMeters">本次最多扫多远。</param>
    /// <param name="robotId">申请者。自己已占的格不算冲突。</param>
    /// <remarks>
    /// <para>
    /// **逐格边界推进（Amanatides–Woo 体素遍历）而不是按固定步长采样。** 采样步长再小
    /// 也可能整个跳过「线段只擦过极短一段」的格，而这里漏一格就意味着车会从墙里或
    /// 另一台车上穿过去。逐边界推进天然不重复、不遗漏，代价只是一个循环。
    /// </para>
    /// <para>
    /// **同时跨行跨列（对角）时额外检查两个侧格，并把它们一并纳入本次扫过的格。**
    /// 零宽线段穿过两格公共顶点时，数学上并没有进入侧格；但车体有宽度，斜穿时确实压在两格上。
    /// 只检查不预约还会留下 TOCTOU：别的车能在本车穿越途中合法开进侧格。
    /// </para>
    /// <para>
    /// **可安全距离取「最后一个安全格的格心在方向轴上的投影」，不取格边界。**
    /// 停在边界上时 <c>floor</c> 反算可能落到尚未获准进入的那一格，下一步续约就会
    /// 从别人的地上起步——这正是「贴着墙走突然穿墙」以及「两车同格」的共同成因。
    /// </para>
    /// </remarks>
    private SweptRun TraceRun(
        WorldPosition origin,
        (double X, double Y) unitDirection,
        double maxDistanceMeters,
        string robotId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);

        var cells = new List<GridPosition>();

        double dirX = unitDirection.X;
        double dirY = unitDirection.Y;

        if (!(maxDistanceMeters > 0.0) || !double.IsFinite(maxDistanceMeters))
        {
            return new SweptRun(cells, default, 0.0, "行程长度必须是有限正数", null);
        }

        if (Math.Abs(dirX) < 1e-12 && Math.Abs(dirY) < 1e-12)
        {
            return new SweptRun(cells, default, 0.0, "方向向量为零", null);
        }

        if (!_map.TryGetCell(origin, out GridPosition startCell))
        {
            return new SweptRun(cells, default, 0.0, "起点在地图范围之外", null);
        }

        if (!_map.IsWalkable(startCell))
        {
            return new SweptRun(
                cells, startCell, 0.0,
                $"起点格 {startCell.Row}行{startCell.Column}列 不可通行", null);
        }

        double cellSize = _map.CellSizeMeters;

        int row = startCell.Row;
        int column = startCell.Column;
        int stepRow = dirY > 0.0 ? 1 : dirY < 0.0 ? -1 : 0;
        int stepColumn = dirX > 0.0 ? 1 : dirX < 0.0 ? -1 : 0;

        double tMaxRow = double.PositiveInfinity;
        double tDeltaRow = double.PositiveInfinity;
        if (stepRow != 0)
        {
            double nextRowBoundary = (stepRow > 0 ? row + 1 : row) * cellSize;
            tMaxRow = (nextRowBoundary - origin.YMeters) / dirY;
            tDeltaRow = cellSize / Math.Abs(dirY);
        }

        double tMaxColumn = double.PositiveInfinity;
        double tDeltaColumn = double.PositiveInfinity;
        if (stepColumn != 0)
        {
            double nextColumnBoundary = (stepColumn > 0 ? column + 1 : column) * cellSize;
            tMaxColumn = (nextColumnBoundary - origin.XMeters) / dirX;
            tDeltaColumn = cellSize / Math.Abs(dirX);
        }

        var seen = new HashSet<GridPosition> { startCell };
        cells.Add(startCell);

        GridPosition endCell = startCell;
        string? stopReason = null;
        string? blockingRobotId = null;

        while (true)
        {
            bool crossRow;
            bool crossColumn;
            double boundaryDistance;

            if (tMaxRow < tMaxColumn - BoundaryToleranceMeters)
            {
                crossRow = true;
                crossColumn = false;
                boundaryDistance = tMaxRow;
            }
            else if (tMaxColumn < tMaxRow - BoundaryToleranceMeters)
            {
                crossRow = false;
                crossColumn = true;
                boundaryDistance = tMaxColumn;
            }
            else
            {
                // 两个边界在同一时刻到达：斜穿顶点。45° 时浮点差在 1e-15 量级，必须合并。
                crossRow = true;
                crossColumn = true;
                boundaryDistance = Math.Min(tMaxRow, tMaxColumn);
            }

            if (boundaryDistance > maxDistanceMeters + BoundaryToleranceMeters)
            {
                break;
            }

            int nextRow = row + (crossRow ? stepRow : 0);
            int nextColumn = column + (crossColumn ? stepColumn : 0);

            var stepCells = new List<GridPosition>(3) { new(nextRow, nextColumn) };

            if (crossRow && crossColumn)
            {
                stepCells.Add(new GridPosition(nextRow, column));
                stepCells.Add(new GridPosition(row, nextColumn));
            }

            foreach (GridPosition cell in stepCells)
            {
                if (!_map.IsWalkable(cell))
                {
                    stopReason = $"前方 {cell.Row}行{cell.Column}列 不可通行";
                    break;
                }

                string? owner = _traffic.Table.GetOwner(cell);
                if (owner is not null && !string.Equals(owner, robotId, StringComparison.Ordinal))
                {
                    stopReason = $"{owner} 占用了 {cell.Row}行{cell.Column}列";
                    blockingRobotId = owner;
                    break;
                }
            }

            if (stopReason is not null)
            {
                break;
            }

            foreach (GridPosition cell in stepCells)
            {
                if (seen.Add(cell))
                {
                    cells.Add(cell);
                }
            }

            row = nextRow;
            column = nextColumn;
            endCell = new GridPosition(row, column);

            if (crossRow)
            {
                tMaxRow += tDeltaRow;
            }

            if (crossColumn)
            {
                tMaxColumn += tDeltaColumn;
            }
        }

        // 没跨出起点格 = 整段都在这一个格里，走满不会越界。
        double reachable = endCell == startCell
            ? maxDistanceMeters
            : Math.Min(
                maxDistanceMeters,
                Math.Max(0.0, ProjectOnto(origin, unitDirection, _map.GetCellCenter(endCell))));

        return new SweptRun(cells, endCell, reachable, stopReason, blockingRobotId);
    }

    /// <summary>
    /// 判定「同时跨行跨列」的容差，单位米。
    /// </summary>
    /// <remarks>
    /// 45° 斜行时两个边界理论上同时到达，浮点上只差 1e-15 量级；容差取 1e-9 米
    /// （格边长的十亿分之一量级）足以合并它，又远小于任何真实的角度偏差。
    /// </remarks>
    private const double BoundaryToleranceMeters = 1e-9;

    /// <summary>
    /// 一次人工直连允许扫过的格数上限。
    /// </summary>
    /// <remarks>
    /// 取 40 格：分拣中心对角线约 42 格，略小于它——即「大致覆盖半张地图」的直连被允许，
    /// 再长就拒绝。这条上限是**安全阀**而不是精确指标：一次扫过几十格会让沿线独占
    /// 把整个场地锁住，而且「全程通畅」这个前提几乎不可能成立。
    /// </remarks>
    private const int MaxManualDirectCells = 40;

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
            // 人工运动标记一并清掉，否则下一次 SetGoal 会误判「上一段还是手动」而多发一次停机。
            plan.ManualMotion = false;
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
            SubmitDeviceCommand(robot, new RobotCommand.Turn(turnDegrees));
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

        SubmitDeviceCommand(robot, new RobotCommand.Move(distance));
        return true;
    }

    /// <summary>直连到达：把预约收缩到落点格，状态交还给普通调度。</summary>
    private void ArriveFromManualDirect(AgvRobot robot, RobotPlan plan)
    {
        plan.ManualDirectTarget = null;
        plan.ManualMotion = false;
        plan.State = DispatchState.Idle;

        _traffic.Release(robot.RobotId);

        if (CellOf(robot.Pose) is { } landed)
        {
            _traffic.TryReserve(robot.RobotId, new[] { landed });
        }
    }

    /// <summary>
    /// 判断当前朝向能否手动前进，并给出「车头落在格方向的偏差角」供界面提示。
    /// </summary>
    /// <param name="robotId">目标机器人。</param>
    /// <param name="suggestedTurnDegrees">
    /// 车头偏离最近格方向的角度，单位度，正值为顺时针。已对齐时为 0。
    /// </param>
    /// <returns>朝向已在 8 个格方向之一（容差约 1.2°）内返回 true。</returns>
    /// <remarks>
    /// <para>
    /// **它不再决定「能不能前进」**：手动前进沿任意朝向都成立（见 <see cref="PutManualForwardRun(string,double,out double)"/>）。
    /// 保留它只为一件事：界面可以在车头悬在 22° 这种角度时提示「再转 22° 可走正交路径」，
    /// 因为正交朝向在栅格地图上仍然更好读、更容易预判会经过哪些格。
    /// </para>
    /// <para>
    /// 这也是「45°/15° 只是输入策略、不是机器人能力上限」在 API 层的体现：
    /// 对齐是一个**建议**，而不是一道门禁。
    /// </para>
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
        _tracks.Remove(robotId);
        _devicePorts.Remove(robotId);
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
    /// 不传前视窗口即「点按」语义：只走 <paramref name="maxDistanceMeters"/> 内的一小段，
    /// 走完自然停下。长按请用带 <c>lookaheadMeters</c> 的重载。
    /// </para>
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
        out double grantedMeters) =>
        PutManualForwardRun(robotId, maxDistanceMeters, lookaheadMeters: 0.0, out grantedMeters);

    /// <summary>
    /// 手动直行，并可登记「滚动前视」窗口：按住期间由仿真 tick 自动续约。
    /// </summary>
    /// <param name="robotId">目标机器人。</param>
    /// <param name="maxDistanceMeters">本次最多走多远；被挡时缩短到障碍前。</param>
    /// <param name="lookaheadMeters">
    /// 前方希望保持的已预约行程，单位米。<c>0</c> 表示只走这一段的点按语义。
    /// </param>
    /// <param name="grantedMeters">实际下发的位移长度；被挡时为 0。</param>
    /// <returns>是否下发了指令。</returns>
    /// <remarks>
    /// 视窗写进计划而不是由界面每帧喂进来：一旦界面掉帧或一帧推进多个 tick，
    /// 按帧续约就会漏拍，车走完视窗在格心停住，速度又归零。
    /// 松键时调 <see cref="ReleaseManualForwardLookahead"/> 把窗口清零即可，
    /// 已预约的部分照常走完并沿刹车曲线自然减速。
    /// </remarks>
    public bool PutManualForwardRun(
        string robotId,
        double maxDistanceMeters,
        double lookaheadMeters,
        out double grantedMeters)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        grantedMeters = 0.0;

        if (!(maxDistanceMeters > 0.0) || !double.IsFinite(maxDistanceMeters))
        {
            return false;
        }

        if (lookaheadMeters < 0.0 || !double.IsFinite(lookaheadMeters))
        {
            throw new ArgumentOutOfRangeException(
                nameof(lookaheadMeters),
                lookaheadMeters,
                "前视距离必须是非负有限数。");
        }

        AgvRobot robot = FindRobot(robotId)
            ?? throw new ArgumentException($"未找到机器人 {robotId}。", nameof(robotId));

        RobotPlan plan = _plans[robotId];

        // 失败态的车不接受手动前进：它已停机并只占着一格，让它动起来会让「已判停」名不副实。
        if (plan.State == DispatchState.DeadlockRecoveryFailed)
        {
            return false;
        }

        // 正在人工直连中的车不能按 W 接管：它正沿另一条直线开，
        // 中途改方向会从当前位置突然拐走，原来承诺的沿线格还占着没人认领。
        // 这与「自动调度中可按 W 接管」不同——自动段本来就允许被打断。
        if (plan.State == DispatchState.ManualDirect && !robot.IsIdle)
        {
            return false;
        }

        // 自动段或手动转向中按 W：先硬停，再按当前位置扫格。
        // 不先停会让覆盖指令带着旧速度走，转向也永远不会被打断。
        if (!robot.IsIdle)
        {
            robot.Stop();
        }

        if (CellOf(robot.Pose) is not { } currentCell)
        {
            return false;
        }

        // 手动接管：放弃原目标与路径。与 PutManualCommand 同口径。
        ClearPlanForManualTakeover(plan);
        plan.ManualMotion = true;

        // 沿**当前真实朝向**扫一段：不要求朝向落在 0°/45°/90° 上。
        // 机器人是连续位姿，能停在任意角度；禁止非八方向前进等于给能力加了一条
        // 机器人本身并不存在的限制。
        (double dirX, double dirY) = robot.Pose.Direction;

        // 长按时首段就直接铺满前视窗口：起步那一条 Move 已经覆盖整窗，
        // 不必等下一 tick 才扩张，否则起步瞬间仍在按「一格」的刹车曲线走。
        double requestMeters = Math.Max(maxDistanceMeters, lookaheadMeters);

        SweptRun run = TraceRun(
            new WorldPosition(robot.Pose.XMeters, robot.Pose.YMeters),
            (dirX, dirY),
            requestMeters,
            robotId);

        // 一格都进不去：仍占住脚下格，保持「不占位的车不存在」这个不变量。
        // 不在这里清 <see cref="RobotPlan.ManualMotion"/>：这条不是「手动前进自然结束」，
        // 而是「本次没动成」——前视窗口可能还在（用户仍按着），手动通道的意图依然有效。
        if (run.EndCell == currentCell || run.ReachableMeters <= 1e-6)
        {
            _traffic.Release(robotId);
            _traffic.TryReserve(robotId, new[] { currentCell }, recordWaitRelation: false);
            plan.State = DispatchState.Idle;
            plan.WaitingFor = run.BlockingRobotId;
            return false;
        }

        ReservationResult reservation = _traffic.TryReserve(robotId, run.Cells, recordWaitRelation: false);
        if (!reservation.IsGranted)
        {
            // 扫描时是空的，落表时被别人抢先：把行程缩到脚下这一格。
            _traffic.Release(robotId);
            _traffic.TryReserve(robotId, new[] { currentCell }, recordWaitRelation: false);
            plan.State = DispatchState.Idle;
            plan.WaitingFor = reservation.BlockingRobotId;
            return false;
        }

        plan.State = DispatchState.Executing;
        SubmitDeviceCommand(robot, new RobotCommand.Move(run.ReachableMeters));
        plan.ManualForwardRun = new ManualForwardRun(
            Math.Sign(dirY),
            Math.Sign(dirX),
            (dirX, dirY),
            run.EndCell,
            lookaheadMeters);
        grantedMeters = run.ReachableMeters;
        return true;
    }

    /// <summary>
    /// 设置手动前进的滚动前视窗口，并立刻尝试补齐一次。
    /// </summary>
    /// <param name="robotId">目标机器人。</param>
    /// <param name="lookaheadMeters">希望保持的前方已预约行程，单位米。</param>
    /// <param name="grantedAdditionalMeters">本次实际追加的距离，单位米。</param>
    /// <returns>确实追加了行程返回 true。</returns>
    /// <remarks>
    /// <para>
    /// 只负责「登记窗口 + 补一次」，持续续约由 <see cref="Step"/> 每 tick 自动完成。
    /// 界面按住期间只需在按下时登记一次，不必也不应该按帧调用：
    /// 一帧可能推进多个 tick，也可能掉帧，按帧续约会漏拍。
    /// </para>
    /// <para>
    /// 之前界面要等上一条一格的 <see cref="PutManualForwardRun"/> 完全停稳后才追加下一条，
    /// 每次都会让 <see cref="AgvRobot.PutCommand"/> 把速度清零。本方法沿当前朝向继续
    /// 申请空闲格，并延长**同一条**位移目标，因此速度曲线可以跨格连续。
    /// </para>
    /// <para>
    /// 视窗有界：松键后车只会走完当前已预约的一小段并自然减速，不会一路滑到场地尽头。
    /// 新增格仍沿用八方向与 corner-cut 规则，且整段换约是原子的。
    /// </para>
    /// </remarks>
    public bool MaintainManualForwardLookahead(
        string robotId,
        double lookaheadMeters,
        out double grantedAdditionalMeters)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        grantedAdditionalMeters = 0.0;

        if (!(lookaheadMeters > 0.0) || !double.IsFinite(lookaheadMeters))
        {
            throw new ArgumentOutOfRangeException(
                nameof(lookaheadMeters),
                lookaheadMeters,
                "前视距离必须是有限正数。");
        }

        AgvRobot robot = FindRobot(robotId)
            ?? throw new ArgumentException($"未找到机器人 {robotId}。", nameof(robotId));

        RobotPlan plan = _plans[robotId];
        if (plan.State == DispatchState.DeadlockRecoveryFailed ||
            plan.ManualForwardRun is not { } run)
        {
            return false;
        }

        // 登记窗口：即使这一次补不上（前方已到障碍），后续 tick 仍会继续尝试，
        // 障碍让开后不必等用户重新按键。
        plan.ManualForwardRun = run with { LookaheadMeters = lookaheadMeters };

        if (robot.IsIdle)
        {
            return false;
        }

        return TryExtendManualForward(robot, plan, lookaheadMeters, out grantedAdditionalMeters);
    }

    /// <summary>
    /// 撤销滚动前视窗口：松键时调用。已预约的那一小段照常走完并自然减速。
    /// </summary>
    /// <returns>确实有窗口被撤销返回 true。</returns>
    public bool ReleaseManualForwardLookahead(string robotId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);

        if (!_plans.TryGetValue(robotId, out RobotPlan? plan) ||
            plan.ManualForwardRun is not { } run ||
            run.LookaheadMeters <= 0.0)
        {
            return false;
        }

        plan.ManualForwardRun = run with { LookaheadMeters = 0.0 };
        return true;
    }

    /// <summary>
    /// 键盘松键：撤销前视窗口，并把当前位移目标缩短到可自然停车的位置。
    /// </summary>
    /// <returns>确实存在手动前进动作并进入受控制动返回 true。</returns>
    /// <remarks>
    /// 与 <see cref="ReleaseManualForwardLookahead"/> 的区别：后者只停止续约，
    /// 已承诺的窗口仍会走完；本方法保留当前速度，但立即从松键时刻开始计算停车距离。
    /// </remarks>
    public bool RequestManualForwardBrake(string robotId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);

        AgvRobot robot = FindRobot(robotId)
            ?? throw new ArgumentException($"未找到机器人 {robotId}。", nameof(robotId));

        if (!_plans.TryGetValue(robotId, out RobotPlan? plan) ||
            plan.ManualForwardRun is not { } run)
        {
            return false;
        }

        plan.ManualForwardRun = run with { LookaheadMeters = 0.0 };
        return robot.BeginControlledStop();
    }

    /// <summary>当前是否登记着滚动前视窗口（即「键还按着」）。</summary>
    /// <remarks>
    /// 界面用它区分两种停稳：窗口仍在 = 被挡或正在等障碍让开，不要再下发新指令；
    /// 窗口已撤销 = 这是点按走完的那个停稳，可以重新起步。
    /// </remarks>
    public bool HasManualForwardLookahead(string robotId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);

        return _plans.TryGetValue(robotId, out RobotPlan? plan) &&
               plan.ManualForwardRun is { LookaheadMeters: > 0.0 };
    }

    /// <summary>每 tick 的续约：把前视窗口内尚缺的空闲格补进当前这条位移。</summary>
    /// <remarks>
    /// 放在调度决策之后、物理推进之前调用：预约与目标延长基于本 tick 的最新位姿，
    /// 延长后当 tick 的位移就按新目标准确积分，不会滞后一 tick。
    /// </remarks>
    private void RenewManualForwardLookahead(AgvRobot robot, RobotPlan plan)
    {
        if (plan.ManualForwardRun is not { LookaheadMeters: > 0.0 } run ||
            robot.IsIdle ||
            plan.State == DispatchState.DeadlockRecoveryFailed)
        {
            return;
        }

        TryExtendManualForward(robot, plan, run.LookaheadMeters, out _);
    }

    /// <summary>
    /// 沿当前朝向把窗口内缺失的空闲格补进预约，并延长同一条位移目标。
    /// </summary>
    /// <returns>确实追加了行程返回 true。</returns>
    /// <remarks>
    /// 延长的距离取「新扫到终点相对当前位姿在朝向轴上的投影」，不取「新增格数 × 步长」：
    /// 任意角度下格步长不再是常量（同一段行程跨过的行、列格数不同），按格数算会超程或欠程。
    /// </remarks>
    private bool TryExtendManualForward(
        AgvRobot robot,
        RobotPlan plan,
        double lookaheadMeters,
        out double grantedAdditionalMeters)
    {
        grantedAdditionalMeters = 0.0;

        if (plan.ManualForwardRun is not { } run)
        {
            return false;
        }

        WorldPosition endCenter = _map.GetCellCenter(run.EndCell);
        double reservedAhead = AxialProjection(robot.Pose, endCenter);
        double lookaheadRemaining = lookaheadMeters - reservedAhead;
        if (lookaheadRemaining <= 1e-9)
        {
            return false;
        }

        // **从已预约远端的格心继续往前扫，而不是从当前位姿重新扫一遍视窗。**
        // 从当前位姿扫的话窗口天然只覆盖「到远端为止」，于是「新可得距离 − 已预约距离」
        // 恒为 0，续约永远失败：车被刹车曲线一路压到格心停住，长按变成一格一停。
        // 起点取格心也让链式扫描严格沿同一条直线，不因车体横向偏移而逐格漂移。
        // 至少准备两格：视窗余量不足一格时仍要能补进下一格（与旧实现「至少补一格」同义）。
        WorldPosition scanOrigin = endCenter;
        double scanDistance = Math.Max(_map.CellSizeMeters * 2.0, lookaheadRemaining + _map.CellSizeMeters);

        SweptRun next = TraceRun(scanOrigin, run.Direction, scanDistance, robot.RobotId);
        if (next.Cells.Count <= 1)
        {
            return false;
        }

        double newReachable = ProjectOnto(
            new WorldPosition(robot.Pose.XMeters, robot.Pose.YMeters),
            run.Direction,
            _map.GetCellCenter(next.EndCell));

        if (newReachable <= reservedAhead + 1e-9)
        {
            return false;
        }
        if (next.EndCell == run.EndCell || next.ReachableMeters <= reservedAhead + 1e-9)
        {
            return false;
        }

        var previousHold = new List<GridPosition>(_traffic.GetHeldCells(robot.RobotId));
        var extendedHold = new List<GridPosition>(previousHold);
        foreach (GridPosition cell in next.Cells)
        {
            if (!extendedHold.Contains(cell))
            {
                extendedHold.Add(cell);
            }
        }

        ReservationResult reservation = _traffic.TryReserve(
            robot.RobotId,
            extendedHold,
            recordWaitRelation: false);
        if (!reservation.IsGranted)
        {
            return false;
        }

        double additionalDistance = newReachable - reservedAhead;
        if (!(additionalDistance > 1e-9) || !robot.ExtendCurrentMove(additionalDistance))
        {
            // 同一线程内正常情况下不会走到这里；若机器人状态已变，
            // 把刚扩展的预约恢复成延长前版本，避免多锁前方格。
            _traffic.TryReserve(robot.RobotId, previousHold, recordWaitRelation: false);
            return false;
        }

        plan.ManualForwardRun = run with { EndCell = next.EndCell };
        plan.State = DispatchState.Executing;

        // 续约成功后必须清掉收缩标记：被挡停稳时曾把预约收缩到脚下这一格，
        // 不清的话最后停稳那次收缩会被这个标志挡掉，整条走廊永久被锁。
        plan.ReservationShrunk = false;

        grantedAdditionalMeters = additionalDistance;
        return true;
    }

    /// <summary>
    /// 把朝向吸附到 8 个格方向之一，得到一步的行列增量。
    /// </summary>
    /// <param name="isDiagonal">这一步是否为对角（需要 corner-cut 侧格检查）。</param>
    /// <returns>朝向与任何一个格方向的夹角超过约 1.2° 时返回 false。</returns>
    /// <remarks>
    /// <para>
    /// **只用于「对齐建议」与诊断，不再作为手动前进的前提。** 手动前进走
    /// <see cref="TraceRun"/>，沿真实朝向扫格，任意角度都成立。
    /// </para>
    /// <para>
    /// 容差取 0.03（分量差）而不是更宽的值：这里不是「就近取整」而是「必须真的朝向那个方向」，
    /// 否则界面会在车头偏 5° 时就报「已对齐」，误导操作者。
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
        plan.Execution.Clear();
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
        plan.ManualForwardRun = null;
        plan.ManualMotion = false;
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
    /// <remarks>
    /// <para>
    /// **从当前位置重新规划，不做任何位姿吸附。** 机器人可能停在格内任意位置、任意角度
    ///（手动键控允许这样停），此时「当前格」由 <c>floor(pose / cellSize)</c> 反算得到，
    /// 路径从这一格起算，但车本身留在原地。执行器会先转向第一段的方向，
    /// 再沿轴向投影前进，偏移量与角差都由后续位移自然吸收——不会瞬移，也不该瞬移。
    /// </para>
    /// <para>
    /// **必须停掉仍在执行的手动动作。** 手动前进的位移指令是「还能走多远」，
    /// 切换到自动路径时若不停，车会先把手动那一段走完，期间调度器以为它在执行自动段，
    /// 两边的预约互相对不上。
    /// </para>
    /// <para>
    /// **换目标要释放旧路线预约，但脚下这一格必须立刻重占。** 只 Release 不重占会制造
    /// 「不占位的车」——它在等待让行期间 held == 0，于是别的车完全合法地把这一格
    /// 当成自己的路径格开进来，表现为「两车同格」甚至「穿过停在原地的车」。
    /// </para>
    /// </remarks>
    public void SetGoal(string robotId, GridPosition goal)
    {
        RobotPlan plan = GetPlanOrThrow(robotId);

        // 换目标会清空活动路径并释放旧预约，因此必须先停掉仍在执行的位移。
        // 旧实现只停手动动作，自动段继续跑但已丢掉路径与预约，车会进入
        // “物理位置移动、交通表只锁旧格”的脱节状态，最终可能穿过等待车辆。
        // 自动段中途改目标也先停车；随后从实际位置重新规划，是此处唯一安全语义。
        if (FindRobot(robotId) is { IsIdle: false } movingRobot)
        {
            movingRobot.Stop();
        }

        plan.Goal = goal;
        plan.Execution.Clear();
        plan.State = DispatchState.Idle;
        plan.WaitingFor = null;
        plan.WaitingSinceTick = -1;
        plan.RecoveryAttempts = 0;
        plan.RetreatTarget = null;
        plan.RetreatStep = null;
        plan.RetreatCooldownUntilTick = 0;
        plan.ReservationShrunk = false;
        plan.ManualForwardRun = null;
        plan.ManualMotion = false;

        // 人工直连中又被下达了自动目标：放弃直连，回到逐格调度。
        // 不清理的话车会停在 ManualDirect 状态且同时持有 Goal，两个通道都不动它。
        plan.ManualDirectTarget = null;

        // 换目标要释放旧预约，否则旧路径上的格永远被占着。
        _traffic.Release(robotId);

        // 但**脚下这一格必须立刻重新占住**：机器人还站在这里。
        // 只 Release 不重占会制造「不占位的车」——它在等待让行期间 held == 0，
        // 于是别的车完全合法地把这一格当成自己的路径格开进来，
        // 表现为「两车同格」甚至「穿过停在原地的车」。
        if (FindRobot(robotId) is { } ownRobot && CellOf(ownRobot.Pose) is { } ownCell)
        {
            _traffic.TryReserve(robotId, new[] { ownCell });
        }
    }

    /// <summary>
    /// 开始一次手动持续转向：按住期间一直转，直到 <see cref="EndManualTurn"/>。
    /// </summary>
    /// <param name="robotId">目标机器人。</param>
    /// <param name="direction">+1 顺时针（右转），−1 逆时针（左转）。</param>
    /// <returns>确实开始旋转返回 true。</returns>
    /// <remarks>
    /// <para>
    /// **不走 <see cref="PutManualCommand"/> 的 <see cref="RobotCommand.Turn"/>**：那条指令带固定角度，
    /// 转完就吸附到目标角度。按住需要的是「没有终点、松开才停」，因此由
    /// <see cref="AgvRobot.BeginContinuousTurn"/> 直接接管转向模型。
    /// </para>
    /// <para>
    /// 转向不改变占据的格，所以不需要向交通层申请新格；但仍要放掉旧的整段预约并占住脚下这一格：
    /// 否则一条已经不再需要的走廊会被这台车锁着，而后车完全有权开进它脚下。
    /// </para>
    /// </remarks>
    public bool BeginManualTurn(string robotId, int direction)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);

        if (direction is not (1 or -1))
        {
            throw new ArgumentOutOfRangeException(nameof(direction), direction, "转向方向只能是 1 或 -1。");
        }

        AgvRobot robot = FindRobot(robotId)
            ?? throw new ArgumentException($"未找到机器人 {robotId}。", nameof(robotId));

        RobotPlan plan = _plans[robotId];
        if (plan.State == DispatchState.DeadlockRecoveryFailed)
        {
            return false;
        }

        if (CellOf(robot.Pose) is not { } currentCell)
        {
            return false;
        }

        ClearPlanForManualTakeover(plan);
        plan.ManualMotion = true;

        // 持续转向期间不能报空闲：快照会被界面当成「没在做事」，
        // 而调度器也把 Idle 当成可分配任务的车，会在人正在转车头时派一单下来。
        plan.State = DispatchState.Executing;

        _traffic.Release(robotId);
        _traffic.TryReserve(robotId, new[] { currentCell }, recordWaitRelation: false);

        robot.BeginContinuousTurn(direction);
        return true;
    }

    /// <summary>
    /// 结束手动持续转向：立即停在**当前真实角度**，不吸附到任何整角。
    /// </summary>
    /// <param name="robotId">目标机器人。</param>
    /// <param name="turnedDegrees">本次实际转过的角度，单位度，带符号（正为顺时针）。</param>
    /// <returns>确实打断了一次持续旋转返回 true。</returns>
    public bool EndManualTurn(string robotId, out double turnedDegrees)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        turnedDegrees = 0.0;

        AgvRobot robot = FindRobot(robotId)
            ?? throw new ArgumentException($"未找到机器人 {robotId}。", nameof(robotId));

        if (!robot.Rotation.IsContinuous)
        {
            return false;
        }

        // 取有符号净转角：按住期间可能改过方向，绝对值相加会报错净方向。
        turnedDegrees = robot.Rotation.ContinuousNetRadians * 180.0 / Math.PI;

        robot.CancelContinuousTurn();

        // 松开即结束：人工运动标记必须一起清。留着它会让之后每一次
        // <see cref="SetGoal"/> 都以为「上一段是手动」，对一台已经停稳的车多发一次停机。
        RobotPlan plan = _plans[robotId];
        plan.ManualMotion = false;
        plan.State = DispatchState.Idle;

        return true;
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

        // 滚动前视在这里续约而不是靠界面按帧调用：一帧可能推进多个 tick，
        // 界面也可能掉帧。续约必须在每个 tick 的推进之前完成，
        // 当 tick 的位移才会按延长后的目标积分，速度曲线不出现断点。
        foreach (AgvRobot robot in _robots)
        {
            RenewManualForwardLookahead(robot, _plans[robot.RobotId]);
        }

        foreach (AgvRobot robot in _robots)
        {
            if (_plans[robot.RobotId].State == DispatchState.Waiting)
            {
                _waitingRobotTicks++;
            }
        }

        foreach (AgvRobot robot in _robots)
        {
            Pose2D before = robot.Pose;
            RobotMotionDelta delta = robot.AdvanceMotion(StepSeconds);
            _tracks[robot.RobotId].ApplyMotionDelta(delta);
            robot.ApplyMotionDelta(delta);
            Pose2D after = _tracks[robot.RobotId].TrackedPose;

            _totalDrivingDistanceMeters += before.DistanceTo(after);
            _totalTurnDegrees += Math.Abs(
                Pose2D.ShortestDeltaRadians(before.ThetaRadians, after.ThetaRadians)) *
                180.0 / Math.PI;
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
            int remaining = plan.Execution.ActivePath is { } route
                ? Math.Max(0, route.Count - 1 - plan.Execution.PathIndex)
                : 0;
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

        // 严格模式要求「落点在所有对方剩余路径之外」；宽松模式只要求「对方还没走到」。
        //
        // 严格判据在一格宽走廊里恒无解：退到哪都在对方必经路上，候选为空，
        // 于是两车干等到 600/1200 tick 被判停——这就是「死锁后一分钟不动」。
        // 宽松模式承认「短暂共用走廊」是可接受的代价：先让开的一方几 tick 内就能通过。
        if (!_tuning.RetreatIntoPeersPath && blocked.Count == 0)
        {
            // 连对方路径都取不到（对方尚无路径）：无从判断，按无解处理。
            return false;
        }

        IReadOnlyList<GridPosition>? route = plan.Execution.ActivePath;

        // 第一档：退到既定路径上**已经走过**的格，路径一字不改，代价最小。
        if (route is { Count: > 0 } &&
            plan.Execution.PathIndex >= 1 &&
            plan.Execution.PathIndex < route.Count)
        {
            GridPosition first = route[plan.Execution.PathIndex - 1];
            if (IsAdjacent(currentCell, first) &&
                _map.IsWalkable(first) &&
                IsRetreatCellFree(first, selfId))
            {
                for (int i = plan.Execution.PathIndex - 1; i >= 0; i--)
                {
                    GridPosition cell = route[i];
                    if (!_map.IsWalkable(cell) || IsRetreatCellBlocked(cell, blocked) || !IsRetreatCellFree(cell, selfId))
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
        // **假设**：退让格必须是**相邻**格（掉头一次转向 + 一格前进能到），不允许长途绕行。
        // 这是为「退让本身不撞车」服务的：跨格退让会穿过未经预约的中间格。
        Span<GridPosition> neighbors = stackalloc GridPosition[4];
        neighbors[0] = new GridPosition(currentCell.Row - 1, currentCell.Column);
        neighbors[1] = new GridPosition(currentCell.Row, currentCell.Column + 1);
        neighbors[2] = new GridPosition(currentCell.Row + 1, currentCell.Column);
        neighbors[3] = new GridPosition(currentCell.Row, currentCell.Column - 1);

        foreach (GridPosition neighbor in neighbors)
        {
            if (!_map.IsWalkable(neighbor) || IsRetreatCellBlocked(neighbor, blocked) || !IsRetreatCellFree(neighbor, selfId))
            {
                continue;
            }

            // 退到自己路径的前方等于没退，排除。
            if (route is { Count: > 0 } &&
                IsOnRouteAhead(route, plan.Execution.PathIndex, neighbor))
            {
                continue;
            }

            intent = new RetreatIntent(neighbor, neighbor, RequiresReplan: true);
            return true;
        }

        return false;
    }

    /// <summary>
    /// 某格是否因为落在对方剩余路径上而被排除。
    /// </summary>
    /// <remarks>
    /// <see cref="FleetTuningOptions.RetreatIntoPeersPath"/> 为 true 时直接放行：
    /// 允许退到「对方还没走到」的格。这是解开一格宽走廊互锁的**唯一**出路——
    /// 严格判据下走廊里没有任何一格是安全的。
    /// 代价是两车短暂共用一条走廊，但环在几 tick 内就解开，
    /// 比起「双方干等 30 秒后被一起判停」这个代价可以接受。
    /// </remarks>
    private bool IsRetreatCellBlocked(GridPosition cell, HashSet<GridPosition> peersRemainingCells) =>
        !_tuning.RetreatIntoPeersPath && peersRemainingCells.Contains(cell);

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

            if (_plans.TryGetValue(otherId, out RobotPlan? other) &&
                other.Execution.ActivePath is { Count: > 0 } otherRoute)
            {
                int from = Math.Clamp(
                    other.Execution.PathIndex,
                    0,
                    otherRoute.Count - 1);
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

        if (plan.RetreatTarget is not { } target ||
            plan.Execution.ActivePath is not { } route)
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
            // 先把预约收回到脚下这一格再放弃：Turn 分支会带着「脚下+目标」两格的预约
            // 停在原地等下一 tick 掉头，若此刻直接 Abort，车会以 Waiting 状态占着
            // 两格不放，阻塞方照样拿不到资源，环还解不开。
            _traffic.TryReserve(robot.RobotId, new[] { currentCell });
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
            SubmitDeviceCommand(
                robot,
                new RobotCommand.Move(Math.Max(0.0, AxialProjection(robot.Pose, center))));
        }
        else
        {
            // 其余角度一律**原地转向**，下一 tick 再下发位移。
            // 这包括「退让格在正后方」——本阶段机器人不支持倒车（见 RobotCommand.Move），
            // 要回到身后的格必须先掉头。掉头比倒车多花一次转向，但它与真机能力一致，
            // 也让「车头永远指向即将行进的方向」成为可依赖的视觉不变量。
            SubmitDeviceCommand(robot, new RobotCommand.Turn(deltaDegrees));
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
        plan.Execution.ResetSegment();
        plan.WaitingFor = null;
        plan.WaitingSinceTick = -1;

        if (requiresReplan)
        {
            // 退到了路径外：旧路径已不连续，必须重新规划。
            // 这不违背「界面路径稳定」——那条约束针对的是正常行进，
            // 而退让本身已经让位置回退了，旧路径不可能还成立。
            plan.Execution.Clear();
            plan.ReservationShrunk = false;
        }
        else if (plan.Execution.ActivePath is { } route)
        {
            // 既定路径不变，只把索引退回到安全格。
            for (int i = 0; i < route.Count; i++)
            {
                if (route[i] == target)
                {
                    plan.Execution.RewindTo(i);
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
    /// <remarks>
    /// <para>
    /// 失败态是**可观测**的，不是终态：停放 <see cref="FleetTuningOptions.FailedRetryCooldownTicks"/>
    /// 之后由 <see cref="TryAdvanceDispatch"/> 自动清除，重新从当前位置规划。
    /// </para>
    /// <para>
    /// **为什么必须能自动清**：早前失败态是永久的——车停下、仍在调度里但被
    /// <see cref="TryAdvanceDispatch"/> 第一行直接跳过，任务靠无进展超时（120 秒）兜底，
    /// 表现为「这台车从此再也不动了」。若它恰好停在一格宽的走廊里，那条通路就此永久关闭，
    /// 后面的车全部堵死。对一台演示用的仿真来说，「停下来想一想再重试」
    /// 远优于「永久报废」。
    /// </para>
    /// <para>
    /// 自动清除时**清掉路径保留目标**：车已经退到别处，旧路径的 PathIndex 不再可信，
    /// 必须从当前位置重新规划，否则会朝一个已经走不到的方向继续下发指令。
    /// </para>
    /// </remarks>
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
        plan.WaitingFor = null;
        plan.WaitingSinceTick = -1;

        // 路径作废：停机位置与 PathIndex 已经不匹配，重启时必须重新规划。
        plan.Execution.Clear();
        plan.ReservationShrunk = false;
        plan.ManualForwardRun = null;
        plan.ManualDirectTarget = null;
        plan.ManualMotion = false;

        plan.FailedUntilTick = _tickCount + _tuning.FailedRetryCooldownTicks;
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
    /// <para>
    /// 阈值到达后转 <see cref="DispatchState.DeadlockRecoveryFailed"/>。
    /// 不在这里尝试绕行重规划：实测（2026-11-30）在「同一格卡满 60 秒」时才重算，
    /// 对用户感知的死锁时长毫无帮助（该响的时候已经不响了），反而把最坏静止
    /// 从 119 秒抬高到 459 秒——绕出去的路更长，静默时间被拖长。
    /// 要缩短死锁时长必须靠退让判据与冷却，不是靠最后一刻换路。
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
        // 已进入失败态的车：配置了自动重试冷却时到点恢复调度，否则永久退出。
        //
        // 永久退出的后果是这台车所在格被永久占住，若它停在一格宽走廊里，
        // 整条通路就此关闭——这才是「死锁之后一直不动」的收尾原因。
        // 冷却为 0（默认）时保持历史行为，既有的判停断言不受影响。
        if (plan.State == DispatchState.DeadlockRecoveryFailed)
        {
            if (_tuning.FailedRetryCooldownTicks <= 0 || _tickCount < plan.FailedUntilTick)
            {
                return false;
            }

            // 失效计数与冷却一并清零：这是一次全新的尝试，不是延续上一次失败的记账。
            plan.RecoveryAttempts = 0;
            plan.DeadlockSinceTick = -1;
            plan.BlockedCell = null;
            plan.BlockedSinceTick = -1;
            plan.State = plan.Goal is null ? DispatchState.Idle : DispatchState.AwaitingReservation;
            _deadlockAutoRetryCount++;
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

        // 手动前进是独立的手动通道：动作未完成时保持 Executing；
        // 一旦停稳，只占脚下格并交还空闲状态，不能让前视预约永久锁住走廊。
        if (plan.ManualForwardRun is { } forwardRun)
        {
            if (!robot.IsIdle)
            {
                plan.State = DispatchState.Executing;
                return true;
            }

            // 停稳但窗口还在（用户仍按着，只是前方被占或被障碍挡住）：
            // 车已经完全静止，无法靠 ExtendCurrentMove 续上，只能重新起步。
            // 这里速度本来就是 0，重新下发不构成速度跳变。
            if (forwardRun.LookaheadMeters > 0.0)
            {
                ShrinkReservationToCurrentCell(robot, plan);

                if (PutManualForwardRun(
                    robot.RobotId,
                    _map.CellSizeMeters,
                    forwardRun.LookaheadMeters,
                    out _))
                {
                    return true;
                }

                // 前方仍被占：**保留窗口**等下一 tick 重试。
                // 清掉窗口等于偷偷把用户按着的手指松开——障碍让开后车就不会再走了。
                // EndCell 改到脚下格，续约从当前位置重新扫起。
                if (CellOf(robot.Pose) is { } stillHere)
                {
                    plan.ManualForwardRun = forwardRun with { EndCell = stillHere };
                }

                return true;
            }

            ShrinkReservationToCurrentCell(robot, plan);
            plan.ManualForwardRun = null;
            plan.ManualMotion = false;
            plan.State = DispatchState.Idle;
            return true;
        }

        if (plan.Goal is not { } goal)
        {
            // 持续转向的车没有目标格，但它并不空闲：正在转就是一个正在执行的动作。
            // 不区分的话每 tick 都会把它重置成 Idle，界面显示空闲而车头还在转。
            plan.State = robot.Rotation.IsContinuous ? DispatchState.Executing : DispatchState.Idle;
            return true;
        }

        // 已到达目标格且动作完成 → 完成。
        GridPosition currentCell = CellOf(robot.Pose) ?? default;
        if (robot.IsIdle && currentCell == goal && !plan.Execution.HasActivePath)
        {
            plan.State = DispatchState.Arrived;
            return true;
        }

        // 尚未规划路径：规划一次。
        if (!plan.Execution.HasActivePath)
        {
            PathResult path = PlanPath(robot, currentCell, goal);
            _pathPlanningCount++;
            if (!path.Success)
            {
                plan.State = DispatchState.Idle;
                plan.Goal = null;
                plan.LastFailure = path.FailureReason;
                return true;
            }

            plan.Execution.Accept(path.Cells);
            plan.ReservationShrunk = false;
            plan.State = DispatchState.AwaitingReservation;
        }

        IReadOnlyList<GridPosition> route = plan.Execution.ActivePath!;

        // 路径已走完但仍未到目标格（浮点位置偏差）→ 收尾。
        if (plan.Execution.PathIndex >= route.Count - 1 && robot.IsIdle)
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
        if (plan.Execution.SegmentMoving)
        {
            SyncPathIndexToPosition(robot, plan, route);
            plan.Execution.CompleteSegment();
        }

        // 上一 tick 只下发了转向，此刻转角已完成、角度已对齐。
        // 直接按同一段下发位移，不重新找段：重新找段会用当前位置重算方向，
        // 而当前位置已经因转向而略偏离格心，算出的段可能退化成零长度。
        bool turnJustFinished = plan.Execution.NeedsTurn;
        if (turnJustFinished)
        {
            plan.Execution.CompleteTurn();
        }

        if (plan.Execution.PathIndex >= route.Count - 1)
        {
            ShrinkReservationToCurrentCell(robot, plan);
            plan.State = DispatchState.Arrived;
            return true;
        }

        // 需要新段时（刚完成转向 / 刚走完上一段）才重新找段并预约。
        // 转向完成的情况下不再重复预约——预约在上一 tick 找段时已经拿到。
        if (!turnJustFinished)
        {
            // 段拆分由 EXEC 规划端口负责；预约粒度仍由交通参数决定。
            ExecutionSegmentPlan segment =
                _executionPlanner.PlanSegment(
                    route,
                    plan.Execution.PathIndex,
                    _tuning.SegmentReservationCells);
            int segmentEnd = segment.EndIndex;
            IReadOnlyList<GridPosition> segmentCells = segment.Cells;

            ReservationResult reservation = _traffic.TryReserve(robot.RobotId, segmentCells);
            if (!reservation.IsGranted)
            {
                _reservationRejectionCount++;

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
            plan.Execution.BeginSegment(segmentEnd);
        }

        plan.State = DispatchState.Executing;

        // 拿到预约才下发指令：这是本类存在的核心理由。
        IssueCommandForSegment(
            robot,
            route,
            plan.Execution.PathIndex,
            plan.Execution.SegmentEndIndex,
            plan);
        return true;
    }

    /// <summary>
    /// 生成一次任务路径。交通感知模式只在首次规划时读取当前交通快照，不参与后续逐段执行。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 其他车当前持有的整段资源作为硬障碍，避免一开始就选一条必然等待的路线；
    /// 其尚未走完的既定路线作为软代价，让后规划的车在等价或近似等价的路线中主动分流。
    /// </para>
    /// <para>
    /// **硬障碍必须有回退**：其他车的占用是临时的，若当前快照把地图切成不可达，
    /// 直接清空目标会把正常的交通等待误判成规划失败。此时退回“只保留软代价”的请求，
    /// 由交通层继续仲裁；规划结果仍不授予任何新预约。
    /// </para>
    /// <para>
    /// 这里不做运行中连续重规划。Q15 的真实重规划准入与串行化必须先有实验依据；
    /// 本方法只在 <see cref="PathExecutionState.ActivePath"/> 为空时调用。
    /// </para>
    /// </remarks>
    private PathResult PlanPath(AgvRobot robot, GridPosition start, GridPosition goal)
    {
        var request = new PathPlanningRequest(
            _map,
            start,
            goal,
            InitialHeadingRadians: robot.Pose.ThetaRadians,
            Motion: new PathMotionParameters(
                robot.LinearMotion.MaxSpeedMps,
                robot.LinearMotion.AccelerationMps2,
                robot.Rotation.AngularSpeedDegPerSec));

        if (!_tuning.TrafficAwarePlanning)
        {
            PathResult plain = _pathPlanner.Plan(request);
            _totalPathPlanningMilliseconds += plain.ElapsedMs;
            return plain;
        }

        TrafficPlanningContext context = CollectTrafficPlanningContext(robot.RobotId);
        var awareRequest = request with
        {
            BlockedCells = context.BlockedCells,
            CellPenalties = context.CellPenalties,
        };

        _trafficAwarePlanningCount++;
        PathResult aware = _pathPlanner.Plan(awareRequest);
        _totalPathPlanningMilliseconds += aware.ElapsedMs;

        if (aware.Success ||
            context.BlockedCells.Count == 0 ||
            aware.FailureReason != PathFailureReason.Unreachable)
        {
            return aware;
        }

        _trafficAwarePlanningFallbackCount++;
        PathResult fallback = _pathPlanner.Plan(awareRequest with { BlockedCells = null });
        _totalPathPlanningMilliseconds += fallback.ElapsedMs;
        return fallback;
    }

    /// <summary>
    /// 收集一次首次规划所需的动态交通上下文。
    /// </summary>
    /// <remarks>
    /// 集合只在当前仿真线程内使用，并随本次调用结束丢弃。交通控制器仍是资源真值：
    /// 规划时读到的占用只影响候选路线，不能替代执行前的 <c>TryReserve</c>。
    /// </remarks>
    private TrafficPlanningContext CollectTrafficPlanningContext(string selfId)
    {
        var blockedCells = new HashSet<GridPosition>();
        var cellPenalties = new Dictionary<GridPosition, int>();

        foreach (AgvRobot other in _robots)
        {
            if (string.Equals(other.RobotId, selfId, StringComparison.Ordinal))
            {
                continue;
            }

            // 当前持有格是已承诺给他人的资源。即使机器人尚未驶入整段，
            // 后续申请也会被拒绝，因此首次规划阶段将其视为硬障碍更接近真实代价。
            foreach (GridPosition cell in _traffic.GetHeldCells(other.RobotId))
            {
                blockedCells.Add(cell);
                AddPlanningPenalty(cellPenalties, cell);
            }

            if (!_plans.TryGetValue(other.RobotId, out RobotPlan? otherPlan) ||
                otherPlan.Execution.ActivePath is not { Count: > 0 } otherRoute)
            {
                continue;
            }

            int from = Math.Clamp(
                otherPlan.Execution.PathIndex,
                0,
                otherRoute.Count - 1);
            for (int i = from; i < otherRoute.Count; i++)
            {
                AddPlanningPenalty(cellPenalties, otherRoute[i]);
            }
        }

        return new TrafficPlanningContext(blockedCells, cellPenalties);
    }

    /// <summary>
    /// 同一格只记一次拥堵代价，避免多台车路线重叠时把整数代价无界放大。
    /// </summary>
    private void AddPlanningPenalty(Dictionary<GridPosition, int> penalties, GridPosition cell)
    {
        if (_tuning.PlannedRouteCellPenalty <= 0)
        {
            return;
        }

        penalties.TryAdd(cell, _tuning.PlannedRouteCellPenalty);
    }

    /// <summary>
    /// 从 <paramref name="startIndex"/> 起，找出同方向连续延伸到的最远路径索引。
    /// </summary>
    /// <remarks>
    /// 四邻接路径上「同方向」就是行增量列增量都相同。只合并同向段而不是整条路径，
    /// 因为转向必须停车：真机的转向是原地旋转（<see cref="RobotCommand.Turn"/>），
    /// 不能边走边转。
    /// </remarks>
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
                plan.Execution.AdvanceTo(Math.Max(i, plan.Execution.PathIndex));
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
        ExecutionCommandPlan command = _executionPlanner.PlanNextCommand(
            _map,
            robot.Pose,
            route,
            startIndex,
            endIndex);
        SubmitDeviceCommand(robot, command.Command);
        if (command.NeedsTurn)
        {
            plan.Execution.MarkTurning();
            return;
        }

        if (command.SegmentMoving)
        {
            plan.Execution.MarkMoving();
        }

        // 真正重新跑起来 = 上一次退让有效，连续无效计数归零。
        plan.RecoveryAttempts = 0;
    }

    /// <summary>
    /// 两点差在朝向轴上的**带符号**投影：正为车头前方，负为正后方。
    /// </summary>
    /// <remarks>
    /// 保留符号而不夹成非负：调用方需要靠正负判断「目标在前还是身后」。
    /// 身后时正确处置是**原地掉头**（本阶段不支持倒车），而不是传负距给 <see cref="RobotCommand.Move"/>——
    /// 负数在那里会被构造处直接拒绝。
    /// </remarks>
    private static double AxialProjection(Pose2D pose, WorldPosition target)
    {
        (double dirX, double dirY) = pose.Direction;
        double offsetX = target.XMeters - pose.XMeters;
        double offsetY = target.YMeters - pose.YMeters;
        return (offsetX * dirX) + (offsetY * dirY);
    }

    /// <summary>
    /// 任意方向向量上的带符号投影：正为沿 <paramref name="direction"/> 方向，负为反向。
    /// </summary>
    /// <remarks>
    /// 与 <see cref="AxialProjection"/> 的区别只有一点：方向向量来自参数而不是位姿。
    /// 手动前进在**扫描时定下的那条直线**上算距离，不能用当前位姿做轴——
    /// 车在行进中位置在变，而这条直线不变。
    /// </remarks>
    private static double ProjectOnto(
        WorldPosition origin,
        (double X, double Y) direction,
        WorldPosition target)
    {
        double offsetX = target.XMeters - origin.XMeters;
        double offsetY = target.YMeters - origin.YMeters;
        return (offsetX * direction.X) + (offsetY * direction.Y);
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
            Pose2D trackedPose = _tracks[robot.RobotId].TrackedPose;

            snapshots.Add(new AgvSnapshot(
                robot.RobotId,
                trackedPose,
                plan.State,
                CellOf(trackedPose) ?? default,
                robot.SpeedMps,
                plan.Goal,
                plan.WaitingFor,
                BuildRemainingPath(plan),
                plan.RecoveryAttempts,
                _traffic.GetHeldCellsCopy(robot.RobotId),
                plan.ManualDirectTarget,
                plan.ManualForwardRun is { LookaheadMeters: > 0.0 }));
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
        if (plan.Execution.ActivePath is not { Count: > 0 } route)
        {
            return Array.Empty<GridPosition>();
        }

        int start = Math.Clamp(plan.Execution.PathIndex, 0, route.Count - 1);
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
    /// 一次首次路径规划使用的其他车辆快照。
    /// </summary>
    /// <param name="BlockedCells">其他车辆当前已持有的资源，作为硬障碍尝试避让。</param>
    /// <param name="CellPenalties">当前占用与其他车辆既定未来路线形成的软拥堵代价。</param>
    private readonly record struct TrafficPlanningContext(
        HashSet<GridPosition> BlockedCells,
        Dictionary<GridPosition, int> CellPenalties);

    /// <summary>
    /// 一次退让意图：退到哪里、下一小步落在哪、是否需要重规划。
    /// </summary>
    private readonly record struct RetreatIntent(
        GridPosition Target,
        GridPosition Step,
        bool RequiresReplan);

    /// <summary>
    /// 当前手动前进的直线描述：真实朝向、已预约远端格与前视窗口。
    /// </summary>
    /// <param name="StepRow">行方向符号（−1/0/+1）。仅用于诊断与旧日志。</param>
    /// <param name="StepColumn">列方向符号（−1/0/+1）。仅用于诊断与旧日志。</param>
    /// <param name="Direction">
    /// 单位朝向向量。**续约必须沿它扫格**，不能沿「行/列符号」重推：
    /// 37° 这类角度下符号组合无法还原方向，按符号续约会拐到另一条斜线上。
    /// </param>
    /// <param name="EndCell">已预约行程的远端格。</param>
    /// <param name="LookaheadMeters">
    /// 前方希望保持的已预约行程，单位米。<c>0</c> 表示不自动续约（点按、或已松键）。
    /// </param>
    /// <remarks>
    /// 前视窗口存在这里而不是只由界面持有，是因为续约必须由仿真 tick 驱动：
    /// 界面一帧可能推进多个 tick，也可能掉帧，靠界面按帧调用会在低帧率、高倍速、
    /// 窗口失去焦点等情况下漏掉续约，车照样走完视窗停在格心。
    /// </remarks>
    private readonly record struct ManualForwardRun(
        int StepRow,
        int StepColumn,
        (double X, double Y) Direction,
        GridPosition EndCell,
        double LookaheadMeters);

    /// <summary>
    /// 一次直线扫格的结果。
    /// </summary>
    /// <param name="Cells">扫过并确认可通行、无他人占用的格（含起点格）。</param>
    /// <param name="EndCell">最后一个安全格。</param>
    /// <param name="ReachableMeters">从起点出发可以安全行驶的距离，单位米。</param>
    /// <param name="BlockingReason">被挡原因，未被挡时为 null。</param>
    /// <param name="BlockingRobotId">阻挡的机器人编号，被障碍或地图边界挡住时为 null。</param>
    /// <remarks>
    /// 手动前进与人工直连共用这一个结果类型：两条通道对「扫过哪些格、能走多远」的口径
    /// 必须完全一致，否则同一段直线会在两条通道上得到不同的落点。
    /// </remarks>
    private readonly record struct SweptRun(
        List<GridPosition> Cells,
        GridPosition EndCell,
        double ReachableMeters,
        string? BlockingReason,
        string? BlockingRobotId);

    /// <summary>单台机器人的调度计划。</summary>
    private sealed class RobotPlan
    {
        public DispatchState State { get; set; } = DispatchState.Idle;

        public GridPosition? Goal { get; set; }

        /// <summary>EXEC 持有的不可变活动路径与路径游标。</summary>
        public PathExecutionState Execution { get; } = new();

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

        /// <summary>
        /// 失败态最早可以自动解除的 tick。
        /// </summary>
        /// <remarks>
        /// 早前 <see cref="DispatchState.DeadlockRecoveryFailed"/> 是永久的，
        /// 车停在哪里就永久占住那格。改成立即永远不动之后，一台车卡在走廊里
        /// 就等于整条走廊作废。现在到点自动重试，代价是多一次规划，收益是通路还在。
        /// </remarks>
        public long FailedUntilTick { get; set; }

        /// <summary>到达后已把预约收缩到脚下单格，不再重复收缩。</summary>
        public bool ReservationShrunk { get; set; }

        /// <summary>
        /// 人工直连导航的目标点（世界坐标，米）。非 <see cref="DispatchState.ManualDirect"/> 时为 null。
        /// </summary>
        /// <remarks>
        /// 存世界坐标而不是格：人工指定的是「开到这里」，不该被格心量化。
        /// 配合这个通道的语义（快速复位）保留连续坐标才是合理的。
        /// </remarks>
        public WorldPosition? ManualDirectTarget { get; set; }

        /// <summary>非 null 表示当前正在执行可续约的手动前进。</summary>
        public ManualForwardRun? ManualForwardRun { get; set; }

        /// <summary>
        /// 上一段动作来自手动通道（键盘/直连）。
        /// </summary>
        /// <remarks>
        /// 只用来回答一个问题：重新下达自动目标时是否需要先把手动动作硬停。
        /// 自动段中途换目标不能停（会把连续位移打断成急刹），手动段必须停
        ///（否则滚动前视会继续把车往前推，与自动段的预约对不上）。
        /// 没有这个标记时只能靠「机器人此刻在不在动」猜，而自动段同样在动。
        /// </remarks>
        public bool ManualMotion { get; set; }

        public PathFailureReason LastFailure { get; set; }
    }
}
