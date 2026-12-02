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
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        ArgumentNullException.ThrowIfNull(vehicle);

        RobotId = robotId;
        Vehicle = vehicle;
        TrackedPose = initialPose;
    }

    public string RobotId { get; }

    public AgvRobot Vehicle { get; }

    public Pose2D TrackedPose { get; private set; }

    public void ApplyMotionDelta(RobotMotionDelta delta) =>
        TrackedPose = TrackedPose.ApplyMotion(delta);
}
