namespace RobotSim.Core.Robots;

/// <summary>
/// 直线运动执行器的可恢复内部状态。
/// </summary>
public sealed record LinearMotionCheckpoint
{
    public LinearMotionCheckpoint(
        double maxSpeedMps,
        double accelerationMps2,
        double speedMps,
        double traveledMeters,
        bool isComplete)
    {
        if (!double.IsFinite(maxSpeedMps)
            || maxSpeedMps <= 0.0
            || !double.IsFinite(accelerationMps2)
            || accelerationMps2 <= 0.0
            || !double.IsFinite(speedMps)
            || speedMps < 0.0
            || !double.IsFinite(traveledMeters)
            || traveledMeters < 0.0
            || isComplete && speedMps > 1e-12
            || isComplete && traveledMeters < 0.0)
        {
            throw new ArgumentException(
                "直线运动检查点包含非法参数、速度或累计位移。");
        }

        MaxSpeedMps = maxSpeedMps;
        AccelerationMps2 = accelerationMps2;
        SpeedMps = speedMps;
        TraveledMeters = traveledMeters;
        IsComplete = isComplete;
    }

    public double MaxSpeedMps { get; }

    public double AccelerationMps2 { get; }

    public double SpeedMps { get; }

    public double TraveledMeters { get; }

    public bool IsComplete { get; }
}

/// <summary>
/// 转向执行器的可恢复内部状态。
/// </summary>
public sealed record RotationMotionCheckpoint
{
    public RotationMotionCheckpoint(
        double angularSpeedDegPerSec,
        double startRadians,
        double targetRadians,
        double rotatedRadians,
        double commandedRadians,
        double signedRotatedRadians,
        double remainingRadians,
        double lastStepRadians)
    {
        if (!double.IsFinite(angularSpeedDegPerSec)
            || angularSpeedDegPerSec <= 0.0
            || !double.IsFinite(startRadians)
            || !double.IsFinite(targetRadians)
            || !double.IsFinite(rotatedRadians)
            || rotatedRadians < 0.0
            || !double.IsFinite(commandedRadians)
            || !double.IsFinite(signedRotatedRadians)
            || !double.IsFinite(remainingRadians)
            || !double.IsFinite(lastStepRadians))
        {
            throw new ArgumentException(
                "转向检查点包含非法角速度或角度。");
        }

        AngularSpeedDegPerSec = angularSpeedDegPerSec;
        StartRadians = startRadians;
        TargetRadians = targetRadians;
        RotatedRadians = rotatedRadians;
        CommandedRadians = commandedRadians;
        SignedRotatedRadians = signedRotatedRadians;
        RemainingRadians = remainingRadians;
        LastStepRadians = lastStepRadians;
    }

    public double AngularSpeedDegPerSec { get; }

    public double StartRadians { get; }

    public double TargetRadians { get; }

    public double RotatedRadians { get; }

    public double CommandedRadians { get; }

    public double SignedRotatedRadians { get; }

    public double RemainingRadians { get; }

    public double LastStepRadians { get; }
}

/// <summary>
/// 单槽命令的完整内容与序号状态。
/// </summary>
public sealed record CommandSlotCheckpoint
{
    public CommandSlotCheckpoint(
        RobotCommand? current,
        long currentSequence,
        long nextSequence,
        int overwrittenCount)
    {
        if (currentSequence < 0
            || nextSequence < currentSequence
            || nextSequence == long.MaxValue
            || overwrittenCount < 0)
        {
            throw new ArgumentException(
                "命令槽检查点包含非法序号或覆盖计数。");
        }

        Current = current;
        CurrentSequence = currentSequence;
        NextSequence = nextSequence;
        OverwrittenCount = overwrittenCount;
    }

    public RobotCommand? Current { get; }

    public long CurrentSequence { get; }

    public long NextSequence { get; }

    public int OverwrittenCount { get; }
}

/// <summary>
/// 单台机器人位姿、运动执行器和命令槽的可恢复现场。
/// </summary>
public sealed record RobotPhysicalCheckpoint
{
    public RobotPhysicalCheckpoint(
        Pose2D pose,
        ActiveMotion activeMotion,
        bool hasPendingCommand,
        double commandRemainingMeters,
        LinearMotionCheckpoint linearMotion,
        RotationMotionCheckpoint rotation,
        CommandSlotCheckpoint commandSlot)
    {
        ArgumentNullException.ThrowIfNull(linearMotion);
        ArgumentNullException.ThrowIfNull(rotation);
        ArgumentNullException.ThrowIfNull(commandSlot);
        if (!IsFinitePose(pose)
            || !Enum.IsDefined(activeMotion)
            || !double.IsFinite(commandRemainingMeters)
            || commandRemainingMeters < 0.0
            || hasPendingCommand != (commandSlot.Current is not null)
            || hasPendingCommand && activeMotion != ActiveMotion.None
            || hasPendingCommand && commandRemainingMeters != 0.0
            || activeMotion == ActiveMotion.Moving
                && (hasPendingCommand
                    || linearMotion.IsComplete
                    || commandRemainingMeters <= 1e-9)
            || activeMotion == ActiveMotion.Turning
                && (hasPendingCommand
                    || Math.Abs(rotation.RemainingRadians) <= 1e-9)
            || activeMotion == ActiveMotion.None
                && (linearMotion.SpeedMps > 1e-12
                    && linearMotion.IsComplete))
        {
            throw new ArgumentException(
                "机器人物理检查点的位姿、动作或命令槽状态不一致。");
        }

        Pose = pose;
        ActiveMotion = activeMotion;
        HasPendingCommand = hasPendingCommand;
        CommandRemainingMeters = commandRemainingMeters;
        LinearMotion = linearMotion;
        Rotation = rotation;
        CommandSlot = commandSlot;
    }

    public Pose2D Pose { get; }

    public ActiveMotion ActiveMotion { get; }

    public bool HasPendingCommand { get; }

    public double CommandRemainingMeters { get; }

    public LinearMotionCheckpoint LinearMotion { get; }

    public RotationMotionCheckpoint Rotation { get; }

    public CommandSlotCheckpoint CommandSlot { get; }

    private static bool IsFinitePose(Pose2D pose) =>
        double.IsFinite(pose.XMeters)
        && double.IsFinite(pose.YMeters)
        && double.IsFinite(pose.ThetaRadians);
}
