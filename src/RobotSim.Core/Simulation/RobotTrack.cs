using RobotSim.Core.Robots;

namespace RobotSim.Core.Simulation;

/// <summary>
/// 操作/控制层的机器人注册记录：编号、执行器和推算位姿均由此处绑定。
/// </summary>
/// <remarks>
/// 执行器不自行维护地图位姿。本类根据已知初始位姿和执行器返回的运动增量
/// 逐步推算位置；路径、交通、快照和 UI 均以 <see cref="TrackedPose"/> 为准。
/// </remarks>
public sealed class RobotTrack
{
    public RobotTrack(string robotId, AgvRobot vehicle, Pose2D initialPose)
    {
        ArgumentNullException.ThrowIfNull(vehicle);
        if (!IsValidRobotId(robotId))
        {
            throw new ArgumentException(
                "机器人跟踪编号必须非空、最多 128 字符、" +
                "不含控制字符且没有首尾空白。",
                nameof(robotId));
        }

        if (!string.Equals(
                robotId,
                vehicle.RobotId,
                StringComparison.Ordinal))
        {
            throw new ArgumentException(
                "机器人跟踪编号必须与执行器编号一致。",
                nameof(robotId));
        }

        if (!double.IsFinite(initialPose.XMeters) ||
            !double.IsFinite(initialPose.YMeters) ||
            !double.IsFinite(initialPose.ThetaRadians))
        {
            throw new ArgumentOutOfRangeException(
                nameof(initialPose),
                "机器人初始位姿必须是有限坐标和朝向。");
        }

        RobotId = robotId;
        Vehicle = vehicle;
        TrackedPose = initialPose;
    }

    public string RobotId { get; }

    public AgvRobot Vehicle { get; }

    public Pose2D TrackedPose { get; private set; }

    public void ApplyMotionDelta(RobotMotionDelta delta) =>
        TrackedPose = TrackedPose.ApplyMotion(delta);

#if DEBUG
    internal void SetTrackedPoseForDebug(Pose2D pose)
    {
        if (!double.IsFinite(pose.XMeters)
            || !double.IsFinite(pose.YMeters)
            || !double.IsFinite(pose.ThetaRadians))
        {
            throw new ArgumentException(
                "Debug 跟踪位姿必须由有限数值组成。",
                nameof(pose));
        }

        TrackedPose = pose;
    }
#endif

    private static bool IsValidRobotId(string? value) =>
        !string.IsNullOrWhiteSpace(value) &&
        value.Length <= 128 &&
        value.All(character => !char.IsControl(character)) &&
        string.Equals(
            value,
            value.Trim(),
            StringComparison.Ordinal);
}
