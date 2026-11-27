namespace RobotSim.Core.Simulation;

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
/// <param name="ReplanAfterBlockedTicks">
/// 被同一格阻塞多少 tick 后尝试换路。**默认 0 = 关闭**。
/// </param>
/// <remarks>
/// <para>
/// **ReplanAfterBlockedTicks 默认关闭，因为实测是负优化**（2026-11-27）。
/// 在分拣中心、20 台车、6000 tick 的固定场景上开启（40 tick）后：
/// 死锁恢复次数从 **8 暴涨到 2374**，失败态车从 0 涨到 **4**，完成单数 8 → 8（无改善）。
/// </para>
/// <para>
/// 根因推测（**未单独验证**）：重规划会释放旧预约再重占，而新路径又把别人的占用
/// 当障碍参与搜索，若干台车同时重规划就互相踩踏——A 绕开 B，B 又绕开 A 的新位置，
/// 来回震荡。这与 ADR-0003 里「局部贪心回避会放大全局振荡」的推测一致。
/// 若要开这个能力，必须先把「谁有权重规划」串行化（如每 tick 最多一台），
/// 并给它单独的可失败判据。在那之前保持关闭。
/// </para>
/// </remarks>
public sealed record FleetTuningOptions(
    int MaxRecoveryAttempts = FleetTuningOptions.DefaultMaxRecoveryAttempts,
    int RetreatCooldownTicks = FleetTuningOptions.DefaultRetreatCooldownTicks,
    int DeadlockStallTicks = FleetTuningOptions.DefaultDeadlockStallTicks,
    int BlockedStallTicks = FleetTuningOptions.DefaultBlockedStallTicks,
    int SegmentReservationCells = 0,
    int ReplanAfterBlockedTicks = FleetTuningOptions.DefaultReplanAfterBlockedTicks)
{
    /// <summary>历史常量值：连续退让 3 次。</summary>
    public const int DefaultMaxRecoveryAttempts = 3;

    /// <summary>历史常量值：退让冷却 80 tick（4 秒 @20Hz）。</summary>
    public const int DefaultRetreatCooldownTicks = 80;

    /// <summary>历史常量值：死锁环停滞 600 tick（30 秒 @20Hz）。</summary>
    public const int DefaultDeadlockStallTicks = 600;

    /// <summary>历史常量值：非环阻塞 1200 tick（60 秒 @20Hz）。</summary>
    public const int DefaultBlockedStallTicks = 1200;

    /// <summary>默认关闭换路重规划（实测为负优化，见类型注释）。</summary>
    public const int DefaultReplanAfterBlockedTicks = 0;

    /// <summary>默认配置：与历史常量完全一致，整段预约。</summary>
    public static FleetTuningOptions Default { get; } = new();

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
    }
}
