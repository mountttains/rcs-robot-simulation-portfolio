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
    /// 直线移动。正值为前进，负值为后退。
    /// </summary>
    /// <remarks>
    /// 位移是**相对量**而不是目标坐标，与真机一致：真机自己闭环走完这段距离，
    /// 上层不需要（也无法）干预中间过程。
    /// </remarks>
    public sealed record Move(double DistanceMeters) : RobotCommand
    {
        /// <summary>是否为倒退。倒退不改变朝向。</summary>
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
/// <param name="ProgressRatio">当前指令完成比例，0~1。空闲时为 1。</param>
public readonly record struct CommandProgress(Pose2D Pose, bool IsBusy, double ProgressRatio)
{
    /// <summary>空闲且已完成，可以接受新指令。</summary>
    public bool IsReady => !IsBusy;
}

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
