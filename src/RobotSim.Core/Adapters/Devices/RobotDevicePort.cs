using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;

namespace RobotSim.Core.Adapters.Devices;

public enum DeviceCommandAcceptance
{
    Accepted = 0,
    Rejected = 1,
    TimedOut = 2,
    Disconnected = 3,
    Unresponsive = 4,
}

/// <summary>设备端口对一次底层命令投递的即时结果。</summary>
public readonly record struct DeviceCommandResult(
    DeviceCommandAcceptance Acceptance,
    string? Reason)
{
    public bool IsAccepted => Acceptance == DeviceCommandAcceptance.Accepted;

    public static DeviceCommandResult Accepted { get; } =
        new(DeviceCommandAcceptance.Accepted, null);
}

/// <summary>设备适配器返回的值快照；不暴露可变机器人对象。</summary>
public sealed record DeviceRobotState(
    string RobotId,
    Pose2D Pose,
    double SpeedMps,
    bool IsIdle,
    DeviceCommandAcceptance LastCommandStatus);

/// <summary>
/// 机器人设备最小端口。实现必须非阻塞，网络或真机 I/O 只能在其后台通道执行。
/// </summary>
public interface IRobotDevicePort
{
    string RobotId { get; }

    DeviceCommandResult TrySubmit(RobotCommand command);

    DeviceRobotState CaptureState();
}

/// <summary>
/// 仿真设备适配器：把现有 <see cref="AgvRobot"/> 包装为不暴露实体对象的端口。
/// </summary>
/// <remarks>本适配器只代表仿真通道，不表示已支持真实设备。</remarks>
public sealed class SimulationDeviceAdapter : IRobotDevicePort
{
    private readonly AgvRobot _robot;
    private DeviceCommandResult _lastResult = DeviceCommandResult.Accepted;

    public SimulationDeviceAdapter(AgvRobot robot)
    {
        ArgumentNullException.ThrowIfNull(robot);
        _robot = robot;
        RobotId = robot.RobotId;
    }

    public string RobotId { get; }

    /// <summary>只执行非阻塞内存投递；本适配器不包含网络、串口或真实设备 I/O。</summary>
    public DeviceCommandResult TrySubmit(RobotCommand command)
    {
        if (command is null)
        {
            return _lastResult = new DeviceCommandResult(
                DeviceCommandAcceptance.Rejected,
                "设备命令不能为空。");
        }

        try
        {
            _robot.PutCommand(command);
            return _lastResult = DeviceCommandResult.Accepted;
        }
        catch (Exception ex)
        {
            return _lastResult = new DeviceCommandResult(
                DeviceCommandAcceptance.Rejected,
                ex.Message);
        }
    }

    public DeviceRobotState CaptureState() =>
        new(
            RobotId,
            _robot.Pose,
            _robot.SpeedMps,
            _robot.IsIdle,
            _lastResult.Acceptance);
}
