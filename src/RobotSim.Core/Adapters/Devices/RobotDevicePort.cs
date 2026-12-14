using System.Text;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;

namespace RobotSim.Core.Adapters.Devices;

public enum DeviceCommandAcceptance
{
    // Keep zero outside the enum: DeviceCommandResult is a value type and
    // default(DeviceCommandResult) must not look like a successful command.
    Accepted = 1,
    Rejected = 2,
    TimedOut = 3,
    Disconnected = 4,
    Unresponsive = 5,
}

/// <summary>设备端口对一次底层命令投递的即时结果。</summary>
public readonly record struct DeviceCommandResult
{
    public DeviceCommandResult(
        DeviceCommandAcceptance acceptance,
        string? reason)
    {
        if (!Enum.IsDefined(acceptance))
        {
            throw new ArgumentOutOfRangeException(
                nameof(acceptance),
                acceptance,
                "设备命令结果必须是已定义的接受状态。");
        }

        Acceptance = acceptance;
        Reason = reason;
    }

    public DeviceCommandAcceptance Acceptance { get; }

    public string? Reason { get; }

    public bool IsAccepted => Acceptance == DeviceCommandAcceptance.Accepted;

    public static DeviceCommandResult Accepted { get; } =
        new(DeviceCommandAcceptance.Accepted, null);
}

/// <summary>设备拒绝类别的稳定内部诊断码。</summary>
public static class DeviceFailureCodes
{
    /// <summary>只把四种明确失败状态映射为稳定诊断码。</summary>
    public static string From(DeviceCommandAcceptance acceptance) =>
        acceptance switch
        {
            DeviceCommandAcceptance.Rejected => "DEVICE_REJECTED",
            DeviceCommandAcceptance.TimedOut => "DEVICE_TIMED_OUT",
            DeviceCommandAcceptance.Disconnected => "DEVICE_DISCONNECTED",
            DeviceCommandAcceptance.Unresponsive => "DEVICE_UNRESPONSIVE",
            _ => throw new ArgumentOutOfRangeException(
                nameof(acceptance),
                acceptance,
                "只有明确失败状态才能映射为设备失败码。"),
        };
}

internal static class DeviceResultNormalization
{
    private const int MaxReasonCharacters = 4_096;

    public static string? NormalizeReason(string? reason)
    {
        if (string.IsNullOrWhiteSpace(reason))
        {
            return null;
        }

        var builder = new StringBuilder(
            Math.Min(reason.Length, MaxReasonCharacters));
        foreach (char character in reason)
        {
            if (builder.Length == MaxReasonCharacters - 1)
            {
                builder.Append('…');
                break;
            }

            builder.Append(char.IsControl(character) ? ' ' : character);
        }

        string normalized = builder.ToString().Trim();
        return normalized.Length == 0 ? null : normalized;
    }
}

/// <summary>设备适配器返回的值快照；不暴露可变机器人对象。</summary>
public sealed record DeviceRobotState
{
    public DeviceRobotState(
        string robotId,
        Pose2D pose,
        double speedMps,
        bool isIdle,
        DeviceCommandAcceptance lastCommandStatus)
    {
        if (!IsValidRobotId(robotId)
            || !double.IsFinite(pose.XMeters)
            || !double.IsFinite(pose.YMeters)
            || !double.IsFinite(pose.ThetaRadians)
            || !double.IsFinite(speedMps)
            || speedMps < 0.0
            || isIdle && speedMps > 1e-9
            || !Enum.IsDefined(lastCommandStatus))
        {
            throw new ArgumentOutOfRangeException(
                nameof(robotId),
                "设备状态必须具有有效机器人编号、有限位姿、非负有限速度、空闲/速度一致性和已定义命令状态。");
        }

        RobotId = robotId;
        Pose = pose;
        SpeedMps = speedMps;
        IsIdle = isIdle;
        LastCommandStatus = lastCommandStatus;
    }

    public string RobotId { get; }

    public Pose2D Pose { get; }

    public double SpeedMps { get; }

    public bool IsIdle { get; }

    public DeviceCommandAcceptance LastCommandStatus { get; }

    private static bool IsValidRobotId(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Length <= 128
        && value.All(character => !char.IsControl(character))
        && string.Equals(
            value,
            value.Trim(),
            StringComparison.Ordinal);
}

/// <summary>
/// 机器人设备最小端口。实现必须非阻塞，网络或真机 I/O 只能在其后台通道执行。
/// </summary>
/// <remarks>
/// 工厂创建的端口所有权交给该机器人的 Fleet/EXEC 组合。需要释放句柄的实现
/// 可同时实现 <see cref="IDisposable"/>；加车失败和撤车时由 Fleet 调用一次释放。
/// 释放实现必须幂等且非阻塞，真实 I/O 关闭只能交给其后台通道。
/// </remarks>
public interface IRobotDevicePort
{
    string RobotId { get; }

    DeviceCommandResult TrySubmit(RobotCommand command);

    DeviceRobotState CaptureState();
}

/// <summary>设备端口最近一次投递结果的可恢复快照。</summary>
public sealed record RobotDevicePortCheckpoint
{
    public RobotDevicePortCheckpoint(
        string robotId,
        DeviceCommandAcceptance lastCommandStatus,
        string? lastCommandReason)
    {
        if (!IsValidRobotId(robotId)
            || !Enum.IsDefined(lastCommandStatus)
            || lastCommandReason is { Length: > 4_096 }
            || lastCommandReason?.Any(char.IsControl) == true
            || lastCommandReason is not null
                && !string.Equals(
                    lastCommandReason,
                    lastCommandReason.Trim(),
                    StringComparison.Ordinal)
            || lastCommandStatus == DeviceCommandAcceptance.Accepted
                && lastCommandReason is not null)
        {
            throw new ArgumentException(
                "设备端口检查点包含非法机器人编号或最近命令结果。");
        }

        RobotId = robotId;
        LastCommandStatus = lastCommandStatus;
        LastCommandReason = lastCommandReason;
    }

    public string RobotId { get; }

    public DeviceCommandAcceptance LastCommandStatus { get; }

    public string? LastCommandReason { get; }

    private static bool IsValidRobotId(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Length <= 128
        && value.All(character => !char.IsControl(character))
        && string.Equals(
            value,
            value.Trim(),
            StringComparison.Ordinal);
}

/// <summary>
/// 可参与执行现场检查点的设备端口。真实 I/O 端口只有在其实现能原子恢复
/// 待执行命令和最近结果时才应实现本接口。
/// </summary>
public interface IRobotDevicePortCheckpoint
{
    RobotDevicePortCheckpoint CaptureCheckpoint();

    void RestoreCheckpoint(RobotDevicePortCheckpoint checkpoint);
}

/// <summary>
/// 仿真设备适配器：把现有 <see cref="AgvRobot"/> 包装为不暴露实体对象的端口。
/// </summary>
/// <remarks>本适配器只代表仿真通道，不表示已支持真实设备。</remarks>
public sealed class SimulationDeviceAdapter :
    IRobotDevicePort,
    IRobotDevicePortCheckpoint,
    IDisposable
{
    private readonly AgvRobot _robot;
    private readonly object _lifecycleGate = new();
    private bool _disposed;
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
        lock (_lifecycleGate)
        {
            if (_disposed)
            {
                return new DeviceCommandResult(
                    DeviceCommandAcceptance.Disconnected,
                    "设备端口已关闭。");
            }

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
            catch (Exception ex) when (
                ex is ArgumentException
                or InvalidOperationException
                or NotSupportedException)
            {
                return _lastResult = new DeviceCommandResult(
                    DeviceCommandAcceptance.Rejected,
                    ex.Message);
            }
        }
    }

    public DeviceRobotState CaptureState()
    {
        lock (_lifecycleGate)
        {
            return new DeviceRobotState(
                RobotId,
                _robot.Pose,
                _robot.SpeedMps,
                _robot.IsIdle,
                _lastResult.Acceptance);
        }
    }

    public RobotDevicePortCheckpoint CaptureCheckpoint()
    {
        lock (_lifecycleGate)
        {
            return new RobotDevicePortCheckpoint(
                RobotId,
                _lastResult.Acceptance,
                _lastResult.Reason);
        }
    }

    public void RestoreCheckpoint(
        RobotDevicePortCheckpoint checkpoint)
    {
        ArgumentNullException.ThrowIfNull(checkpoint);
        lock (_lifecycleGate)
        {
            if (_disposed)
            {
                throw new InvalidOperationException(
                    "设备端口已关闭，不能恢复检查点。");
            }

            if (!string.Equals(
                    checkpoint.RobotId,
                    RobotId,
                    StringComparison.Ordinal))
            {
                throw new ArgumentException(
                    "设备端口检查点与当前机器人不一致。",
                    nameof(checkpoint));
            }

            _lastResult = new DeviceCommandResult(
                checkpoint.LastCommandStatus,
                checkpoint.LastCommandReason);
        }
    }

    public void Dispose()
    {
        lock (_lifecycleGate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _lastResult = new DeviceCommandResult(
                DeviceCommandAcceptance.Disconnected,
                "设备端口已关闭。");
        }
    }
}
