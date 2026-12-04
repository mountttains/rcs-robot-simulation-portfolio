using RobotSim.Core.Robots;

namespace RobotSim.Core.Simulation;

/// <summary>新建车队时一台机器人的完整静止初始化事实。</summary>
public sealed record RobotPlacement
{
    public RobotPlacement(
        string robotId,
        Pose2D pose,
        double maxSpeedMps,
        double accelerationMps2,
        double angularSpeedDegPerSec)
    {
        if (!IsValidRobotId(robotId)
            || !double.IsFinite(pose.XMeters)
            || !double.IsFinite(pose.YMeters)
            || !double.IsFinite(pose.ThetaRadians)
            || !(maxSpeedMps > 0.0)
            || !double.IsFinite(maxSpeedMps)
            || !(accelerationMps2 > 0.0)
            || !double.IsFinite(accelerationMps2)
            || !(angularSpeedDegPerSec > 0.0)
            || !double.IsFinite(angularSpeedDegPerSec))
        {
            throw new ArgumentException(
                "机器人初始位置必须具有规范编号、有限位姿和正有限运动参数。");
        }

        RobotId = robotId;
        Pose = pose;
        MaxSpeedMps = maxSpeedMps;
        AccelerationMps2 = accelerationMps2;
        AngularSpeedDegPerSec = angularSpeedDegPerSec;
    }

    public string RobotId { get; }

    public Pose2D Pose { get; }

    public double MaxSpeedMps { get; }

    public double AccelerationMps2 { get; }

    public double AngularSpeedDegPerSec { get; }

    private static bool IsValidRobotId(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Length <= 128
        && value.All(character => !char.IsControl(character))
        && string.Equals(
            value,
            value.Trim(),
            StringComparison.Ordinal);
}
