using RobotSim.Core.Pathfinding;

namespace RobotSim.Core.Simulation;

/// <summary>自动等待阻塞关系解除后，允许触发事件重规划的条件。</summary>
public enum EventReplanTrigger
{
    /// <summary>任意一次自动等待的阻塞关系解除都可触发。</summary>
    AnyWaitCleared = 0,

    /// <summary>
    /// 只有原等待阻塞格就是当前自动目标格时才触发。
    /// 分拣任务中该目标格由站点服务格解析得到，因此用于验证“目标站入口阻塞解除”候选。
    /// </summary>
    TargetGoalCellCleared = 1,

    /// <summary>
    /// 原等待阻塞关系仍存在，且同一阻塞格已持续达到配置阈值时触发。
    /// </summary>
    PersistentBlock = 2,

    /// <summary>
    /// 等待关系解除时触发；若关系仍未解除，则在持续阻塞达到阈值时也触发。
    /// </summary>
    WaitClearedOrPersistentBlock = 3,
}

/// <summary>事件重规划成功后如何处置活动路径。</summary>
public enum EventReplanReplacementPolicy
{
    /// <summary>保持历史实验语义：任何成功的新路径都替换活动路径并重置路径历史。</summary>
    AlwaysReplace = 0,

    /// <summary>
    /// 新路径与当前游标起的剩余路径完全相同时，只记录重规划冷却和统计，
    /// 保留原活动路径及其已走过历史。
    /// </summary>
    SkipUnchanged = 1,
}

/// <summary>事件重规划候选路径相对当前剩余路径的质量准入。</summary>
public enum EventReplanQualityPolicy
{
    /// <summary>保持历史语义：只要路径可执行就允许替换。</summary>
    AcceptAny = 0,

    /// <summary>候选路径在当前动态上下文下的目标代价必须严格低于原剩余路径。</summary>
    RequireLowerObjectiveCost = 1,

    /// <summary>候选路径与其他机器人剩余路径的重合压力必须严格更低。</summary>
    RequireLowerPeerPathPressure = 2,

    /// <summary>候选路径目标代价更低，或同伴路径压力更低，即允许安装。</summary>
    RequireLowerObjectiveCostOrPeerPathPressure = 3,
}

/// <summary>
/// 多机调度的可调阈值。默认值与历史 <c>const</c> 完全一致，因此不传参数时行为不变。
/// </summary>
/// <remarks>
/// <para>
/// **为什么要从 <c>const</c> 改成参数**：这四个阈值原本写死在
/// <see cref="FleetSimulation"/> 里，导致 EXP-0007「阈值扫描」根本做不了——
/// 想比较两个阈值只需改一行代码再重编译，而实验记录要求「同一份二进制、只换参数」
/// 才能归因。参数化之后同一次运行里可以并排跑两组配置。
/// </para>
/// <para>
/// **默认值的依据仍然缺失**（这是个诚实的状态，不是遗漏）：ADR-0004 的问题 P-6 明确记录
/// 「四个阈值无依据」。本次只是把它们变成可扫描的，没有、也不能凭空补上依据。
/// </para>
/// </remarks>
/// <param name="MaxRecoveryAttempts">
/// 单台车允许的连续死锁退让次数。超过即判定恢复无解，转入失败态。
/// 计数在「重新下发前进位移指令」时归零，因此量的是**连续无效**次数。
/// </param>
/// <param name="RetreatCooldownTicks">
/// 退让后的冷却 tick 数。退让刚完成时不要立刻抢回原位，先给阻塞方几个 tick 开过去，
/// 否则两车会原地来回推。
/// </param>
/// <param name="DeadlockStallTicks">
/// 死锁环停滞判定阈值（tick）。只管**成环**的情形。
/// </param>
/// <param name="BlockedStallTicks">
/// 非环阻塞判定阈值（tick）。同一个阻塞方格不动超过这么久，判定永久受阻。
/// </param>
/// <param name="SegmentReservationCells">
/// 自动调度一次预约多少格。「整段」= 0 或负数，表示按顺时针直线段全额预约（历史行为）。
/// 取正值 N 时改为**滑动视窗**：只预约前方 N 格，走完再续。
/// </param>
/// <param name="RetreatIntoPeersPath">
/// 退让落点是否允许落在「环内其它车剩余路径上、但它还没走到」的格。**默认 true**。
/// </param>
/// <param name="FailedRetryCooldownTicks">
/// 失败态停放多久后自动重新投入调度，单位 tick。适用于死锁恢复失败与带自动目标的执行失败。
/// **默认 0 tick（不自动重试，保持历史行为）**。
/// 取值 0 或负数表示失败态永久生效（历史行为）。
/// </param>
/// <param name="TrafficAwarePlanning">
/// 首次规划任务路径时，是否把其他车辆当前持有的资源和已规划路线纳入规划上下文。
/// **默认关闭**，以保持历史行为；<see cref="EfficiencyFirst"/> 显式启用。
/// </param>
/// <param name="PlannedRouteCellPenalty">
/// 规划路径每经过一个“其他车辆当前持有或计划经过”的格时增加的软代价。
/// 只在 <paramref name="TrafficAwarePlanning"/> 为 true 时生效。该值是暂定调参值，尚无实验标定。
/// </param>
/// <param name="UseHardTrafficBlockers">
/// 交通感知首次规划是否把其他车辆当前持有格作为硬障碍。false 表示只使用路线软代价。
/// </param>
/// <param name="MaxHardTrafficBlockerCells">
/// 使用硬障碍时的最大阻塞格数量。超过该值时本次规划退化为纯软代价。
/// </param>
/// <param name="EventDrivenReplanning">
/// 上一次等待关系解除时，是否允许从当前格重新规划剩余路线。默认关闭。
/// </param>
/// <param name="EventReplanCooldownTicks">两次事件驱动重规划之间的最小 tick 间隔。</param>
/// <param name="MaxEventReplansPerGoal">
/// 每个自动目标最多允许的事件重规划次数；int.MaxValue 表示不限制。
/// 新目标会重新获得完整预算，路径替换本身不重置次数。
/// </param>
/// <param name="EventReplanTrigger">
/// 哪类等待阻塞关系解除才允许触发事件重规划。默认保持历史候选的任意等待解除语义。
/// </param>
/// <param name="EventReplanReplacementPolicy">
/// 成功重规划后始终替换路径，或跳过与当前剩余路径完全相同的无变化结果。
/// </param>
/// <param name="EventReplanBlockedTicks">
/// `PersistentBlock` 触发前，同一阻塞格必须持续的 tick 数。
/// </param>
/// <param name="EventReplanQualityPolicy">
/// 成功重规划后是否要求候选路径具有更低目标代价。
/// </param>
/// <param name="MaxExecutionRetryAttempts">
/// 自动目标出现连续执行失败时，冷却恢复最多允许重试的次数。成功受理动作后计数归零。
/// 默认 3；仅在 <paramref name="FailedRetryCooldownTicks"/> 为正时生效。
/// </param>
/// <param name="PostRetreatBarrierTicks">
/// 退让完成后等待原阻塞方离开原阻塞格的最长 tick 数。0 表示关闭；超时后恢复普通调度。
/// </param>
/// <remarks>
/// <para>
/// **<paramref name="RetreatIntoPeersPath"/> 的来由**：原判定要求退让落点
/// 「不落在环内任何其它车的剩余路径上」。在一条一格宽的走廊里，这个条件恒不成立——
/// 退到哪都在对方必经之路上，于是候选恒为空，两台车只能干等到 600/1200 tick 判停，
/// 表现出来就是「死锁后一分钟不动」。
/// </para>
/// <para>
/// 放宽后的判据是「**对方还没走到**」：只要那一格当前不在对方视野内的最近几格、
/// 且未被任何人预约，退过去就是安全的。两车会短暂共用一条走廊，
/// 但先让开的一方立刻能通过，环在几 tick 内解开，而不是几十秒。
/// 置 false 可回到历史严格行为，用于做反向实验。
/// </para>
/// </remarks>
public sealed record FleetTuningOptions(
    int MaxRecoveryAttempts = FleetTuningOptions.DefaultMaxRecoveryAttempts,
    int RetreatCooldownTicks = FleetTuningOptions.DefaultRetreatCooldownTicks,
    int DeadlockStallTicks = FleetTuningOptions.DefaultDeadlockStallTicks,
    int BlockedStallTicks = FleetTuningOptions.DefaultBlockedStallTicks,
    int SegmentReservationCells = 0,
    bool RetreatIntoPeersPath = FleetTuningOptions.DefaultRetreatIntoPeersPath,
    int FailedRetryCooldownTicks = FleetTuningOptions.DefaultFailedRetryCooldownTicks,
    bool TrafficAwarePlanning = FleetTuningOptions.DefaultTrafficAwarePlanning,
    int PlannedRouteCellPenalty = FleetTuningOptions.DefaultPlannedRouteCellPenalty,
    int MaxExecutionRetryAttempts = FleetTuningOptions.DefaultMaxExecutionRetryAttempts,
    int PostRetreatBarrierTicks = FleetTuningOptions.DefaultPostRetreatBarrierTicks,
    bool UseHardTrafficBlockers = FleetTuningOptions.DefaultUseHardTrafficBlockers,
    int MaxHardTrafficBlockerCells = FleetTuningOptions.DefaultMaxHardTrafficBlockerCells,
    bool EventDrivenReplanning = FleetTuningOptions.DefaultEventDrivenReplanning,
    int EventReplanCooldownTicks = FleetTuningOptions.DefaultEventReplanCooldownTicks,
    int MaxEventReplansPerGoal =
        FleetTuningOptions.DefaultMaxEventReplansPerGoal,
    EventReplanTrigger EventReplanTrigger =
        FleetTuningOptions.DefaultEventReplanTrigger,
    EventReplanReplacementPolicy EventReplanReplacementPolicy =
        FleetTuningOptions.DefaultEventReplanReplacementPolicy,
    int EventReplanBlockedTicks =
        FleetTuningOptions.DefaultEventReplanBlockedTicks,
    EventReplanQualityPolicy EventReplanQualityPolicy =
        FleetTuningOptions.DefaultEventReplanQualityPolicy)
{
    /// <summary>历史常量值：连续退让 3 次。</summary>
    public const int DefaultMaxRecoveryAttempts = 3;

    /// <summary>历史常量值：退让冷却 80 tick（4 秒 @20Hz）。</summary>
    public const int DefaultRetreatCooldownTicks = 80;

    /// <summary>历史常量值：死锁环停滞 600 tick（30 秒 @20Hz）。</summary>
    public const int DefaultDeadlockStallTicks = 600;

    /// <summary>历史常量值：非环阻塞 1200 tick（60 秒 @20Hz）。</summary>
    public const int DefaultBlockedStallTicks = 1200;

    /// <summary>
    /// 默认**保持历史严格判据**：退让落点不得落在对方剩余路径上。
    /// </summary>
    /// <remarks>
    /// 默认值是 false 而不是 true，是为了让「不传参数时行为不变」这条契约继续成立
    /// （既有测试与 ADR 记录都按严格判据写）。放宽版本由
    /// <see cref="EfficiencyFirst"/> 显式启用。
    /// </remarks>
    public const bool DefaultRetreatIntoPeersPath = false;

    /// <summary>
    /// 失败态自动重试的默认冷却：0 = 不自动重试（历史行为，失败态永久生效）。
    /// </summary>
    /// <remarks>
    /// 历史行为是「判停即报废」，这样一台车能永久钉住一格。对演示场景这是不可接受的，
    /// 但它同时是既有测试断言的依据，因此只把「自动重试」作为可选能力提供，
    /// 由 <see cref="EfficiencyFirst"/> 启用。
    /// </remarks>
    public const int DefaultFailedRetryCooldownTicks = 0;

    /// <summary>默认不把其他车辆纳入首次路径规划，保持历史行为。</summary>
    public const bool DefaultTrafficAwarePlanning = false;

    /// <summary>
    /// 其他车辆占用或计划经过的格，每格默认软代价。
    /// </summary>
    /// <remarks>
    /// 取一个主步长的十分之一：允许路径为躲开若干重叠格而多走最多约十格，
    /// 又不会因为一次弱拥堵产生明显绕远。该关系是设计意图，不是实验结果。
    /// </remarks>
    public const int DefaultPlannedRouteCellPenalty = PathCostModel.StepWeight / 10;

    /// <summary>交通感知规划默认保留硬占用格屏障。</summary>
    public const bool DefaultUseHardTrafficBlockers = true;

    /// <summary>默认不限制硬障碍格数量，保持完整硬+软行为。</summary>
    public const int DefaultMaxHardTrafficBlockerCells = int.MaxValue;

    /// <summary>默认不启用事件驱动重规划，保持首次规划后路径稳定。</summary>
    public const bool DefaultEventDrivenReplanning = false;

    /// <summary>事件驱动重规划默认最小间隔 20 tick（1 秒 @20Hz）。</summary>
    public const int DefaultEventReplanCooldownTicks = 20;

    /// <summary>默认不限制每个自动目标的事件重规划次数，保持显式开启前的候选行为。</summary>
    public const int DefaultMaxEventReplansPerGoal = int.MaxValue;

    /// <summary>显式开启事件重规划时，默认保持“任意等待解除”历史候选语义。</summary>
    public const EventReplanTrigger DefaultEventReplanTrigger =
        EventReplanTrigger.AnyWaitCleared;

    /// <summary>默认保持历史“成功结果总是替换路径”语义。</summary>
    public const EventReplanReplacementPolicy
        DefaultEventReplanReplacementPolicy =
            EventReplanReplacementPolicy.AlwaysReplace;

    /// <summary>持续阻塞事件默认在阻塞 120 tick（6 秒 @20Hz）后触发。</summary>
    public const int DefaultEventReplanBlockedTicks = 120;

    /// <summary>默认接受任何可执行重规划结果，保持历史实验语义。</summary>
    public const EventReplanQualityPolicy
        DefaultEventReplanQualityPolicy =
            EventReplanQualityPolicy.AcceptAny;

    /// <summary>连续执行失败默认最多自动重试 3 次。</summary>
    public const int DefaultMaxExecutionRetryAttempts = 3;

    /// <summary>默认关闭退让后活锁屏障，保持历史行为。</summary>
    public const int DefaultPostRetreatBarrierTicks = 0;

    /// <summary>默认配置：与历史常量完全一致，整段预约。</summary>
    public static FleetTuningOptions Default { get; } = new();

    /// <summary>
    /// 「效率优先」配置：整段预约 + 交通感知首次规划 + 放宽退让落点 + 自动重试。
    /// </summary>
    /// <remarks>
    /// <para>
    /// **滑动视窗（SegmentReservationCells &gt; 0）已验证是负优化，不采用。**
    /// 2026-11-30 在分拣中心、20 台车、20 单、12000 tick 的固定场景上实测：
    /// </para>
    /// <list type="bullet">
    ///   <item>整段预约：退让 15 次；</item>
    ///   <item>视窗 3 格：退让 2373 次，完成 0 单；</item>
    ///   <item>视窗 5 格：退让 2383 次，完成 4 单；</item>
    ///   <item>视窗 8 格：退让 4765 次，完成 1 单。</item>
    /// </list>
    /// <para>
    /// 这条数据同时解释了历史记录里「开启换路重规划后死锁恢复 8 → 2374」那个数字：
    /// 2374 与本次「视窗 3 = 2373」几乎完全重合，说明当年那组实验真正触发风暴的
    /// 变量很可能是预约粒度，而不是重规划开关。**该归因未经复核，仅作线索记录。**
    /// </para>
    /// <para>
    /// 根因：视窗越小，一次性锁定的走廊越短，「我拿着 A 段等你 B 段、你拿着 B 段等我 A 段」
    /// 的环就越多；整段独占恰恰靠「一次拿满一条走廊」把这类环提前消掉了。
    /// </para>
    /// <para>
    /// 在整段预约基础上，本配置做四件不改变资源粒度的事：
    /// </para>
    /// <list type="bullet">
    ///   <item><c>TrafficAwarePlanning = true</c>：规划时把其他车辆当前持有格当硬障碍、未来路线当软拥堵代价；</item>
    ///   <item><c>RetreatIntoPeersPath = true</c>：走廊互锁时严格判据恒无解，退一格能立刻解开；</item>
    ///   <item><c>RetreatCooldownTicks = 20</c>（1 秒）：历史 80 tick（4 秒）太长；</item>
    ///   <item><c>FailedRetryCooldownTicks = 60</c>（3 秒）：判停的车自动重试，而不是永久报废。</item>
    /// </list>
    /// <para>
    /// 同一场景实测：20/20 完成、0 失败、退让 110 次；历史默认是同场景 7/20 完成、13 失败。
    /// 吞吐提升 3 倍，代价是退让次数上升——但退让是「让一步继续跑」，
    /// 远好过「卡死到任务超时」。
    /// </para>
    /// </remarks>
    public static FleetTuningOptions EfficiencyFirst { get; } = new(
        MaxRecoveryAttempts: 8,
        RetreatCooldownTicks: 20,
        DeadlockStallTicks: 300,
        BlockedStallTicks: 300,
        SegmentReservationCells: 0,
        RetreatIntoPeersPath: true,
        FailedRetryCooldownTicks: 60,
        TrafficAwarePlanning: true,
        PlannedRouteCellPenalty: DefaultPlannedRouteCellPenalty,
        MaxExecutionRetryAttempts: DefaultMaxExecutionRetryAttempts,
        PostRetreatBarrierTicks: DefaultPostRetreatBarrierTicks,
        UseHardTrafficBlockers: DefaultUseHardTrafficBlockers,
        MaxHardTrafficBlockerCells: DefaultMaxHardTrafficBlockerCells,
        EventDrivenReplanning: DefaultEventDrivenReplanning,
        EventReplanCooldownTicks: DefaultEventReplanCooldownTicks,
        MaxEventReplansPerGoal: DefaultMaxEventReplansPerGoal,
        EventReplanTrigger: DefaultEventReplanTrigger,
        EventReplanReplacementPolicy:
            DefaultEventReplanReplacementPolicy,
        EventReplanBlockedTicks: DefaultEventReplanBlockedTicks,
        EventReplanQualityPolicy: DefaultEventReplanQualityPolicy);

    /// <summary>
    /// 滑动视窗配置：每次只预约前方 <paramref name="cells"/> 格。
    /// </summary>
    /// <remarks>
    /// 用于验证「整段独占导致路口空转」这个假设（ADR-0003 问题 P-2）。
    /// 视窗越小，路口资源释放越早、后车跟进越紧，但换约频率上升、并行推进能力下降。
    /// </remarks>
    public static FleetTuningOptions WithSlidingWindow(int cells) => new(SegmentReservationCells: cells);

    /// <summary>校验取值的合理范围。构造后由 <see cref="FleetSimulation"/> 调用。</summary>
    internal void Validate()
    {
        if (MaxRecoveryAttempts < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(MaxRecoveryAttempts), MaxRecoveryAttempts, "退让尝试上限不能为负。");
        }

        if (RetreatCooldownTicks < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(RetreatCooldownTicks), RetreatCooldownTicks, "退让冷却不能为负。");
        }

        if (DeadlockStallTicks < 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(DeadlockStallTicks), DeadlockStallTicks, "死锁停滞阈值必须为正。");
        }

        if (BlockedStallTicks < 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(BlockedStallTicks), BlockedStallTicks, "非环阻塞阈值必须为正。");
        }

        if (PlannedRouteCellPenalty < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(PlannedRouteCellPenalty), PlannedRouteCellPenalty, "规划拥堵代价不能为负。");
        }

        if (MaxExecutionRetryAttempts < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(MaxExecutionRetryAttempts),
                MaxExecutionRetryAttempts,
                "执行失败重试上限不能为负。");
        }

        if (PostRetreatBarrierTicks < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(PostRetreatBarrierTicks),
                PostRetreatBarrierTicks,
                "退让后屏障时长不能为负。");
        }

        if (MaxHardTrafficBlockerCells < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(MaxHardTrafficBlockerCells),
                MaxHardTrafficBlockerCells,
                "硬障碍格数量上限不能为负。");
        }

        if (EventReplanCooldownTicks < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(EventReplanCooldownTicks),
                EventReplanCooldownTicks,
                "事件驱动重规划冷却不能为负。");
        }

        if (MaxEventReplansPerGoal < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(MaxEventReplansPerGoal),
                MaxEventReplansPerGoal,
                "每个自动目标的事件重规划次数不能为负。");
        }

        if (!Enum.IsDefined(EventReplanTrigger))
        {
            throw new ArgumentOutOfRangeException(
                nameof(EventReplanTrigger),
                EventReplanTrigger,
                "事件重规划触发规则未定义。");
        }

        if (!Enum.IsDefined(EventReplanReplacementPolicy))
        {
            throw new ArgumentOutOfRangeException(
                nameof(EventReplanReplacementPolicy),
                EventReplanReplacementPolicy,
                "事件重规划路径替换规则未定义。");
        }

        if (EventReplanBlockedTicks < 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(EventReplanBlockedTicks),
                EventReplanBlockedTicks,
                "持续阻塞事件阈值必须为正。");
        }

        if (!Enum.IsDefined(EventReplanQualityPolicy))
        {
            throw new ArgumentOutOfRangeException(
                nameof(EventReplanQualityPolicy),
                EventReplanQualityPolicy,
                "事件重规划路径质量规则未定义。");
        }
    }
}
