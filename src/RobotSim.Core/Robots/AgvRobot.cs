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

    /// <summary>槽内是否有已投递但尚未开始执行的指令。</summary>
    private bool _hasPendingCommand;

    public AgvRobot(
        string robotId,
        Pose2D initialPose,
        double maxSpeedMps,
        double accelerationMps2,
        double angularSpeedDegPerSec)
    {
        if (!IsValidRobotId(robotId))
        {
            throw new ArgumentException(
                "机器人编号必须非空、最多 128 字符、不含控制字符且没有首尾空白。",
                nameof(robotId));
        }

        if (!IsFinitePose(initialPose))
        {
            throw new ArgumentOutOfRangeException(
                nameof(initialPose),
                "机器人初始位姿必须是有限坐标和朝向。");
        }

        RobotId = robotId;
        Pose = initialPose;
        LinearMotion = new LinearMotionProfile(maxSpeedMps, accelerationMps2);
        Rotation = new RotationMotion(angularSpeedDegPerSec);
    }

    /// <summary>操作层注入的兼容绑定键；机器人不得据此自行定位或识别业务身份。</summary>
    public string RobotId { get; }

    /// <summary>
    /// 操作层维护的推算位姿镜像，仅供兼容独立运动模型与现有快照调用。
    /// </summary>
    /// <remarks>
    /// Fleet 运行链通过 <see cref="AdvanceMotion"/> 获取相对增量，再调用
    /// <see cref="ApplyMotionDelta"/> 更新该镜像；快照的位置真相在
    /// <c>RobotTrack.TrackedPose</c>。最终目标是从本类移除位姿。
    /// </remarks>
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
    /// 例外是零值停止命令：它不清零速度，而是让直线运动沿可实现的减速度停车，
    /// 或让转向停在当前真实角度。
    /// </remarks>
    public void PutCommand(RobotCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);

        _slot.Put(command);

        if (command is RobotCommand.Move { DistanceMeters: 0.0 } or
            RobotCommand.Turn { AngleDegrees: 0.0 })
        {
            _slot.Clear();
            _hasPendingCommand = false;
            ApplyZeroCommandStop();
            return;
        }

        _hasPendingCommand = true;
        ActiveMotion = ActiveMotion.None;

        LinearMotion.Reset();
        Rotation.Reset();
        _commandRemainingMeters = 0.0;
    }

    /// <summary>把同类型零值命令解释为停止请求。</summary>
    private void ApplyZeroCommandStop()
    {
        if (ActiveMotion == ActiveMotion.Moving && !LinearMotion.IsComplete)
        {
            BeginControlledStop();
            return;
        }

        if (ActiveMotion == ActiveMotion.Turning)
        {
            Rotation.StopPreservingCurrent();
            ActiveMotion = ActiveMotion.None;
            return;
        }

        LinearMotion.Reset();
        Rotation.StopPreservingCurrent();
        _commandRemainingMeters = 0.0;
        ActiveMotion = ActiveMotion.None;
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
                // 距离在构造处已保证非负（本阶段不支持倒车），因此无需记录方向。
                _commandRemainingMeters = move.DistanceMeters;

                LinearMotion.Reset();
                ActiveMotion = _commandRemainingMeters > DistanceToleranceMeters
                    ? ActiveMotion.Moving
                    : ActiveMotion.None;
                break;

            case RobotCommand.Turn turn:
                Rotation.Start(Pose.ThetaRadians, turn.AngleDegrees * Math.PI / 180.0);
                ActiveMotion = Rotation.IsRotating ? ActiveMotion.Turning : ActiveMotion.None;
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
        ApplyMotionDelta(AdvanceMotion(deltaSeconds));
    }

    /// <summary>
    /// 只推进执行器并返回相对运动增量，不修改位姿。
    /// </summary>
    /// <remarks>
    /// 操作/控制层使用本方法并维护唯一地图位姿；<see cref="Advance"/> 仅作为独立
    /// 运动模型的兼容入口。
    /// </remarks>
    public RobotMotionDelta AdvanceMotion(double deltaSeconds)
    {
        StartPendingCommand();

        double forwardMeters = 0.0;
        double turnRadians = 0.0;
        ActiveMotion motionDuringTick = ActiveMotion;

        switch (motionDuringTick)
        {
            case ActiveMotion.Moving:
                forwardMeters = AdvanceLinear(deltaSeconds);
                break;

            case ActiveMotion.Turning:
                turnRadians = AdvanceRotation(deltaSeconds);
                break;

            case ActiveMotion.None:
            default:
                break;
        }

        return new RobotMotionDelta(
            forwardMeters,
            turnRadians,
            SpeedMps,
            motionDuringTick);
    }

    /// <summary>把执行器返回的增量应用到操作层维护的位姿。</summary>
    public void ApplyMotionDelta(RobotMotionDelta delta) => Pose = Pose.ApplyMotion(delta);

    private double AdvanceLinear(double deltaSeconds)
    {
        double step = LinearMotion.Advance(_commandRemainingMeters, deltaSeconds);

        if (LinearMotion.IsComplete)
        {
            ActiveMotion = ActiveMotion.None;
            _commandRemainingMeters = 0.0;
        }

        return step;
    }

    private static bool IsValidRobotId(string? value) =>
        !string.IsNullOrWhiteSpace(value) &&
        value.Length <= 128 &&
        value.All(character => !char.IsControl(character)) &&
        string.Equals(
            value,
            value.Trim(),
            StringComparison.Ordinal);

    private static bool IsFinitePose(Pose2D pose) =>
        double.IsFinite(pose.XMeters) &&
        double.IsFinite(pose.YMeters) &&
        double.IsFinite(pose.ThetaRadians);

    private double AdvanceRotation(double deltaSeconds)
    {
        double step = Rotation.Advance(deltaSeconds);

        if (!Rotation.IsRotating)
        {
            ActiveMotion = ActiveMotion.None;
        }

        return step;
    }

    /// <summary>
    /// 延长正在执行的直线位移目标，保留当前速度与已走距离。
    /// </summary>
    /// <param name="additionalDistanceMeters">追加距离，单位米，必须是有限正数。</param>
    /// <returns>确实延长返回 true；当前没有可延长的直线动作时返回 false。</returns>
    /// <remarks>
    /// <para>
    /// 这是仿真层对**同一条连续位移**的目标延伸，不是新增一条排队指令。它只改变
    /// <see cref="LinearMotionProfile"/> 看到的目标总距离，因此下一 tick 的加速度仍受
    /// 原运动曲线约束，不会产生速度跳变。
    /// </para>
    /// <para>
    /// 调用者必须先取得新增区域的通行权，再延长目标。本方法不处理路径、地图或交通，
    /// 只回答「机器人能否继续走得更远」。
    /// </para>
    /// </remarks>
    public bool ExtendCurrentMove(double additionalDistanceMeters)
    {
        if (!(additionalDistanceMeters > 0.0) || !double.IsFinite(additionalDistanceMeters))
        {
            throw new ArgumentOutOfRangeException(
                nameof(additionalDistanceMeters),
                additionalDistanceMeters,
                "追加距离必须是有限正数。");
        }

        if (_hasPendingCommand ||
            ActiveMotion != ActiveMotion.Moving ||
            LinearMotion.IsComplete)
        {
            return false;
        }

        _commandRemainingMeters += additionalDistanceMeters;
        return true;
    }

    /// <summary>当前是否可以在不新增排队指令的前提下延长直线位移。</summary>
    public bool CanExtendCurrentMove =>
        !_hasPendingCommand &&
        ActiveMotion == ActiveMotion.Moving &&
        !LinearMotion.IsComplete;

    /// <summary>
    /// 把当前直线指令的目标缩短到「以当前速度按设定减速度能够停车」的位置。
    /// </summary>
    /// <returns>确实存在正在执行的直线动作返回 true。</returns>
    /// <remarks>
    /// 与 <see cref="Stop"/> 不同，本方法不清零速度：下一 tick 会从当前速度开始，
    /// 按运动学允许的减速度自然停车。零值命令由这里收束，不会产生速度瞬间归零的急刹。
    /// </remarks>
    private bool BeginControlledStop()
    {
        if (_hasPendingCommand ||
            ActiveMotion != ActiveMotion.Moving ||
            LinearMotion.IsComplete)
        {
            return false;
        }

        double stoppingDistance =
            (LinearMotion.SpeedMps * LinearMotion.SpeedMps) /
            (2.0 * LinearMotion.AccelerationMps2);
        _commandRemainingMeters = Math.Min(
            _commandRemainingMeters,
            LinearMotion.TraveledMeters + stoppingDistance);
        return true;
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
        ActiveMotion = ActiveMotion.None;
    }

    /// <summary>读取当前进度与位姿副本。</summary>
    /// <remarks>
    /// 生产仿真由后台宿主推进；UI 与其他只读消费者应读取宿主发布的整体
    /// <c>FleetSnapshot</c>，不得在运行过程中从其他线程零散读取本对象的多个字段。
    /// 本方法只服务于同一仿真线程内的执行/设备状态投影与独立模型判据。
    /// </remarks>
    public CommandProgress GetSnapshot()
    {
        double progress;

        switch (ActiveMotion)
        {
            case ActiveMotion.Moving when _commandRemainingMeters > DistanceToleranceMeters:
                progress = 1.0 -
                    (Math.Max(0.0, _commandRemainingMeters - LinearMotion.TraveledMeters) /
                     _commandRemainingMeters);
                break;

            case ActiveMotion.Turning:
                double totalRadians = Math.Abs(Rotation.CommandedRadians);
                progress = totalRadians <= 1e-9
                    ? 1.0
                    : 1.0 - (Math.Abs(Rotation.RemainingRadians) / totalRadians);
                break;

            case ActiveMotion.None:
            default:
                progress = _hasPendingCommand ? 0.0 : 1.0;
                break;
        }

        return new CommandProgress(
            Pose,
            _hasPendingCommand || ActiveMotion != ActiveMotion.None,
            Math.Clamp(progress, 0.0, 1.0),
            true);
    }

    internal RobotPhysicalCheckpoint CapturePhysicalCheckpoint() =>
        new(
            Pose,
            ActiveMotion,
            _hasPendingCommand,
            _commandRemainingMeters,
            LinearMotion.CaptureCheckpoint(),
            Rotation.CaptureCheckpoint(),
            _slot.CaptureCheckpoint());

    internal void RestorePhysicalCheckpoint(
        RobotPhysicalCheckpoint checkpoint)
    {
        ArgumentNullException.ThrowIfNull(checkpoint);
        Pose = checkpoint.Pose;
        ActiveMotion = checkpoint.ActiveMotion;
        _hasPendingCommand = checkpoint.HasPendingCommand;
        _commandRemainingMeters =
            checkpoint.CommandRemainingMeters;
        LinearMotion.RestoreCheckpoint(checkpoint.LinearMotion);
        Rotation.RestoreCheckpoint(checkpoint.Rotation);
        _slot.RestoreCheckpoint(checkpoint.CommandSlot);
    }
}
