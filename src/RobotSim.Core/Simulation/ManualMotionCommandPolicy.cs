using RobotSim.Core.Robots;

namespace RobotSim.Core.Simulation;

/// <summary>
/// 手动按住时使用的底盘命令值。
/// </summary>
/// <remarks>
/// <para>
/// 真实底盘只接受前进与转向两类执行命令。手动按住不是速度控制：
/// 按下时发送一个本次运行不可能走完的行程/转角，松开时发送同类型命令值 0，
/// 由底盘按自身能力停车。
/// </para>
/// <para>
/// 这里的数值只代表当前仿真底盘的米/度单位。接入真实设备时，
/// 应由设备适配层按厂商协议单位与字段上限转换；UI 和执行层不得自行计算这些数值。
/// </para>
/// </remarks>
public static class ManualMotionCommandPolicy
{
    /// <summary>按住前进时发送的行程，单位米。</summary>
    public const double HoldDistanceMeters = 1_000_000_000.0;

    /// <summary>按住转向时发送的有符号转角幅度，单位度。</summary>
    public const double HoldAngleDegrees = 1_000_000_000.0;

    public static RobotCommand.Move CreateForwardHold() =>
        new(HoldDistanceMeters);

    public static RobotCommand.Move CreateForwardStop() =>
        new(0.0);

    public static RobotCommand.Turn CreateTurnHold(int direction)
    {
        if (direction is not (-1 or 1))
        {
            throw new ArgumentOutOfRangeException(
                nameof(direction),
                direction,
                "转向方向只能是 -1 或 1。");
        }

        return new RobotCommand.Turn(direction * HoldAngleDegrees);
    }

    public static RobotCommand.Turn CreateTurnStop() =>
        new(0.0);
}
