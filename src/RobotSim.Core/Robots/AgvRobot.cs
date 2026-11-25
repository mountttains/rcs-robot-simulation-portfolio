using RobotSim.Core.Simulation;

namespace RobotSim.Core.Robots;

/// <summary>
/// 机器人当前正在执行的指令种类。
/// </summary>
public enum ActiveMotion
{
    /// <summary>空闲，可以接受新指令。</summary>
    None = 0,

    /// <summary>正在执行 <see cref="RobotCommand.Move"/>。</summary>
    Moving = 1,

    /// <summary>正在执行 <see cref="RobotCommand.Turn"/>。</summary>
    Turning = 2,
}

/// <summary>
/// 单体 AGV 机器人：连续位姿 + 梯形直线运动 + 恒角速度转向 + 单槽指令覆盖。
/// </summary>
/// <remarks>
/// <para>
/// 取代 v2 的 <see cref="Robot"/>。差异是结构性的，不是参数差异：
/// v2 用四值枚举表示朝向、每到一个格心就把速度清零并吸附，等价于无限大减速度；
/// 本类用连续位姿 + 刹车曲线，位移恒等于速度对时间的积分。
/// </para>
/// <para>
/// **只有仿真线程可以调用会改变状态的方法**（<see cref="PutCommand"/> 除外，
/// 它由任意线程投递但语义是覆盖）。读取一律走 <see cref="GetSnapshot"/>。
/// </para>
/// <para>
/// 覆盖语义的一个直接后果：**旧 <see cref="Robot"/> 的「路线队列」概念在这里不存在**。
/// 路径由调度层拆成一条条 <see cref="RobotCommand"/>，逐条下发；机器人自己不知道
/// 「整条路径」，也不该知道——真机就不知道。
/// </para>
/// </remarks>
public sealed class AgvRobot
{
    /// <summary>到达判定容差，单位米。</summary>
    private const double DistanceToleranceMeters = 1e-6;

    private readonly CommandSlot _slot = new();

    private double _commandRemainingMeters;

    /// <summary>当前位移指令的方向：+1 前进，−1 后退。倒退不改变朝向。</summary>
    private double _commandDirection = 1.0;

    /// <summary>槽内是否有已投递但尚未开始执行的指令。</summary>
    private bool _hasPendingCommand;

    public AgvRobot(
        string robotId,
        Pose2D initialPose,
        double maxSpeedMps,
        double accelerationMps2,
        double angularSpeedDegPerSec)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);

        RobotId = robotId;
        Pose = initialPose;
        LinearMotion = new LinearMotionProfile(maxSpeedMps, accelerationMps2);
        Rotation = new RotationMotion(angularSpeedDegPerSec);
    }

    public string RobotId { get; }

    /// <summary>当前位姿。只应由本类的推进方法改变。</summary>
    public Pose2D Pose { get; private set; }

    /// <summary>直线运动曲线。对外只读，参数调整走 <see cref="ReconfigureMotion"/>。</summary>
    public LinearMotionProfile LinearMotion { get; }

    /// <summary>转向模型。</summary>
    public RotationMotion Rotation { get; }

    /// <summary>当前执行的指令种类。</summary>
    public ActiveMotion ActiveMotion { get; private set; }

    /// <summary>当前速度，单位 m/s。转向中为 0。</summary>
    public double SpeedMps => LinearMotion.SpeedMps;

    /// <summary>被覆盖掉的指令条数，用于诊断下发过密。</summary>
    public int OverwrittenCommandCount => _slot.OverwrittenCount;

    /// <summary>
    /// 投递指令。**不排队**：已有未执行完的指令会被覆盖。
    /// </summary>
    /// <remarks>
    /// 覆盖时把当前动作整体重置——包括把速度清零、把未走完的距离丢弃。
    /// 这是真机行为：新的位移指令下车，底盘不再完成旧的位移。
    /// 保留旧速度会让新指令的第一段位移基于错误的初速。
    /// </remarks>
    public void PutCommand(RobotCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);

        _slot.Put(command);
        _hasPendingCommand = true;
        ActiveMotion = ActiveMotion.None;

        LinearMotion.Reset();
        Rotation.Reset();
        _commandRemainingMeters = 0.0;
        _commandDirection = 1.0;
    }

    /// <summary>是否仍有指令待执行（已入槽但未开始）。</summary>
    public bool HasPendingCommand => _hasPendingCommand;

    /// <summary>
    /// 机器人是否空闲。空闲 = 槽内无指令且当前动作已完成。
    /// </summary>
    /// <remarks>
    /// 判断「能否下发下一条」必须用这个属性而不是 <see cref="ActiveMotion"/>：
    /// 指令入槽与开始执行之间隔着一次 <see cref="Advance"/>，只看动作状态会把
    /// 「刚投递、还没开始」误当成空闲。
    /// </remarks>
    public bool IsIdle => !_hasPendingCommand && ActiveMotion == ActiveMotion.None;

    /// <summary>
    /// 取走当前待执行指令并开始执行。返回是否需要继续（即是否接下了指令）。
    /// </summary>
    /// <remarks>
    /// 与 <see cref="PutCommand"/> 分开是刻意的：投递可能来自任意线程，
    /// 而「开始执行」必须发生在仿真线程内，且要在同一 tick 内与状态推进相邻，
    /// 否则会读到半更新的位姿。
    /// </remarks>
    private void StartPendingCommand()
    {
        RobotCommand? command = _slot.Take();
        _hasPendingCommand = false;

        if (command is null)
        {
            return;
        }

        switch (command)
        {
            case RobotCommand.Move move:
                _commandRemainingMeters = Math.Abs(move.DistanceMeters);
                _commandDirection = move.IsReverse ? -1.0 : 1.0;

                LinearMotion.Reset();
                ActiveMotion = _commandRemainingMeters > DistanceToleranceMeters
                    ? ActiveMotion.Moving
                    : ActiveMotion.None;
                break;

            case RobotCommand.Turn turn:
                Rotation.Start(Pose.ThetaRadians, turn.AngleDegrees * Math.PI / 180.0);
                ActiveMotion = Rotation.IsRotating ? ActiveMotion.Turning : ActiveMotion.None;
                break;

            case RobotCommand.ReadStatus:
                // 不改变状态，也不产生运动。
                ActiveMotion = ActiveMotion.None;
                break;

            default:
                throw new NotSupportedException($"未处理的机器人指令：{command.GetType().Name}");
        }
    }

    /// <summary>
    /// 推进一个时间步：先开始待执行指令，再推进当前动作。
    /// </summary>
    /// <remarks>
    /// 顺序不能反：若先推进再取指令，投递的那条指令要等下一 tick 才生效，
    /// 表现为「按了之后先顿一帧」。反过来则同一帧就开始动。
    /// </remarks>
    public void Advance(double deltaSeconds)
    {
        StartPendingCommand();

        switch (ActiveMotion)
        {
            case ActiveMotion.Moving:
                AdvanceLinear(deltaSeconds);
                break;

            case ActiveMotion.Turning:
                AdvanceRotation(deltaSeconds);
                break;

            case ActiveMotion.None:
            default:
                break;
        }
    }

    private void AdvanceLinear(double deltaSeconds)
    {
        double step = LinearMotion.Advance(_commandRemainingMeters, deltaSeconds);

        // 倒退时沿车头反向位移，但朝向不变——真机倒退时车头方向不变，只是轮子反向。
        // 通过改朝向再把位移取正来「实现」倒退是错的方法：朝向会被永久改掉，
        // 后续任何前进都会朝反方向走。
        Pose = Pose.Advance(step * _commandDirection);

        if (LinearMotion.IsComplete)
        {
            ActiveMotion = ActiveMotion.None;
            _commandRemainingMeters = 0.0;
            _commandDirection = 1.0;
        }
    }

    private void AdvanceRotation(double deltaSeconds)
    {
        double step = Rotation.Advance(deltaSeconds);
        Pose = Pose with { ThetaRadians = Pose2D.NormalizeRadians(Pose.ThetaRadians + step) };

        if (!Rotation.IsRotating)
        {
            // 吸附到精确目标角度，避免几十次转向后累积误差。
            Pose = Pose with { ThetaRadians = Rotation.TargetRadians };
            ActiveMotion = ActiveMotion.None;
        }
    }

    /// <summary>运行中调整运动参数。已走距离与当前速度保留。</summary>
    public void ReconfigureMotion(double maxSpeedMps, double accelerationMps2) =>
        LinearMotion.Reconfigure(maxSpeedMps, accelerationMps2);

    /// <summary>运行中调整角速度。</summary>
    public void ReconfigureRotation(double angularSpeedDegPerSec) =>
        Rotation.Reconfigure(angularSpeedDegPerSec);

    /// <summary>紧急停止：丢弃当前指令，速度与转速归零，位姿保留。</summary>
    public void Stop()
    {
        _slot.Clear();
        _hasPendingCommand = false;
        LinearMotion.Reset();
        Rotation.Reset();
        _commandRemainingMeters = 0.0;
        _commandDirection = 1.0;
        ActiveMotion = ActiveMotion.None;
    }

    /// <summary>读取当前进度与位姿副本。任意线程可调用。</summary>
    public CommandProgress GetSnapshot()
    {
        double progress = ActiveMotion switch
        {
            ActiveMotion.Moving when _commandRemainingMeters > DistanceToleranceMeters =>
                1.0 - (Math.Max(0.0, _commandRemainingMeters - LinearMotion.TraveledMeters) / _commandRemainingMeters),
            _ => _hasPendingCommand ? 0.0 : 1.0,
        };

        return new CommandProgress(
            Pose,
            _hasPendingCommand || ActiveMotion != ActiveMotion.None,
            progress);
    }
}
