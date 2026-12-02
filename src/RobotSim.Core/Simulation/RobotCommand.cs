using RobotSim.Core.Robots;

namespace RobotSim.Core.Simulation;

/// <summary>
/// 机器人指令。**只有三条**，与真机协议一一对应。
/// </summary>
/// <remarks>
/// <para>
/// v2 的 7 条命令（含 <c>FollowRoute</c>／<c>NavigateTo</c>／<c>ConfigureMotion</c>）
/// 把业务概念混进了硬件协议。真机不认识「导航到某格」，它只认位移、角度、读状态。
/// </para>
/// <para>
/// **下发语义与 v2 相反**：不排队，新指令直接覆盖旧指令。这条规则来自真机——
/// 底盘是单指令执行器，覆盖是它唯一的并发语义。调度层因此必须做状态机：
/// 下发 → 等完成 → 再下发下一条。
/// </para>
/// </remarks>
public abstract record RobotCommand
{
    /// <summary>
    /// 直线**前进**。距离必须为非负：本阶段机器人物理上不支持倒车。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 位移是**相对量**而不是目标坐标，与真机一致：真机自己闭环走完这段距离，
    /// 上层不需要（也无法）干预中间过程。
    /// </para>
    /// <para>
    /// **负距离在构造处就被拒绝，不再靠调用方自觉**。倒车能力一旦存在于指令层，
    /// 任何一条新通道（键盘、直连、死锁退让）都可能不自觉地用它，
    /// 而「退让时倒一格再前进一格」这类循环在日志里表现为无意义的抖动。
    /// 要回到身后的格，正确做法是原地掉头（<see cref="Turn"/>）后前进。
    /// </para>
    /// <para>
    /// 零距离不在这里拒绝：调用方按「本段长度为 0，无需下发」自行裁剪是更贴切的处理，
    /// 而构造期抛异常会把「算出来正好是 0」这种正常边界变成崩溃。
    /// </para>
    /// </remarks>
    public sealed record Move : RobotCommand
    {
        /// <summary>构造前进指令。负数距离、非有限值直接拒绝。</summary>
        /// <exception cref="ArgumentOutOfRangeException">距离为负或非有限数。</exception>
        public Move(double distanceMeters)
        {
            if (!double.IsFinite(distanceMeters))
            {
                throw new ArgumentOutOfRangeException(
                    nameof(distanceMeters), distanceMeters, "位移必须是有限数值。");
            }

            if (distanceMeters < 0.0)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(distanceMeters),
                    distanceMeters,
                    "本阶段机器人不支持倒车：位移必须为非负。要回到身后的格请先原地转向。");
            }

            DistanceMeters = distanceMeters;
        }

        /// <summary>要前进的距离，单位米，非负。</summary>
        public double DistanceMeters { get; init; }

        /// <summary>
        /// 位移是否为负。
        /// </summary>
        /// <remarks>
        /// 保留这个属性只用于诊断与断言：现在它恒为 false，因为负数在构造时已抛异常。
        /// 删掉它会连带改掉 <see cref="AgvRobot"/> 里几处方向记账，收益不抵风险。
        /// </remarks>
        public bool IsReverse => DistanceMeters < 0.0;
    }

    /// <summary>
    /// 原地转向。正值为顺时针，负值为逆时针，单位度。
    /// </summary>
    /// <remarks>
    /// 走最短方向：转 350° 等价于转 −10°。见 <see cref="RotationMotion"/>。
    /// </remarks>
    public sealed record Turn(double AngleDegrees) : RobotCommand;

    /// <summary>
    /// 读取当前位姿与执行进度。不改变任何状态。
    /// </summary>
    public sealed record ReadStatus : RobotCommand;
}

/// <summary>指令执行进度。由机器人自身状态推导，供调度层判断能否下发下一条。</summary>
/// <param name="Pose">当前位姿。</param>
/// <param name="IsBusy">是否仍在执行当前指令。</param>
/// <param name="ProgressRatio">当前指令完成比例，0~1。空闲时为 1；进度未知时为 0。</param>
/// <param name="IsProgressKnown">
/// 当前进度是否有确定终点。持续旋转没有目标角度，因此该值为 false；
/// 调用方不得把此时的 <paramref name="ProgressRatio"/> 当成完成度。
/// </param>
public readonly record struct CommandProgress(
    Pose2D Pose,
    bool IsBusy,
    double ProgressRatio,
    bool IsProgressKnown = true)
{
    /// <summary>空闲且已完成，可以接受新指令。</summary>
    public bool IsReady => !IsBusy;
}

/// <summary>一个 tick 产生的相对运动增量，由操作/控制层累加到推算位姿。</summary>
public readonly record struct RobotMotionDelta(
    double ForwardMeters,
    double TurnRadians,
    double SpeedMps,
    ActiveMotion Phase);

/// <summary>
/// 指令槽：只装一条指令，新指令覆盖旧指令，**不排队**。
/// </summary>
/// <remarks>
/// <para>
/// 用「单槽 + 覆盖」而不是队列，是因为真机底盘就是单指令执行器。
/// 排队会在仿真里造出真机不具备的能力——上层可以一口气塞十段路，
/// 于是「路径每一格都要确认无人占用才能下发」这条安全前提被绕过，
/// 多机场景下会凭空产生碰撞。
/// </para>
/// <para>
/// 覆盖时保留被覆盖指令的编号供上层观察，便于诊断「谁把谁的指令顶掉了」。
/// </para>
/// </remarks>
public sealed class CommandSlot
{
    private long _nextSequence;

    /// <summary>槽内当前指令。null 表示空。</summary>
    public RobotCommand? Current { get; private set; }

    /// <summary>当前指令的序号，单调递增，用于日志与诊断。</summary>
    public long CurrentSequence { get; private set; }

    /// <summary>被覆盖掉的指令条数。持续增长说明上层下发过密。</summary>
    public int OverwrittenCount { get; private set; }

    /// <summary>
    /// 新指令入槽。已有未执行完的指令时，直接丢弃旧的并计数。
    /// </summary>
    /// <returns>新指令的序号。</returns>
    public long Put(RobotCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);

        if (Current is not null)
        {
            OverwrittenCount++;
        }

        _nextSequence++;
        Current = command;
        CurrentSequence = _nextSequence;
        return CurrentSequence;
    }

    /// <summary>取出当前指令并清空槽。用于「执行完这一条」。</summary>
    public RobotCommand? Take()
    {
        RobotCommand? command = Current;
        Current = null;
        return command;
    }

    /// <summary>清空槽，不改变已覆盖计数。</summary>
    public void Clear() => Current = null;
}
