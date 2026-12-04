using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;

namespace RobotSim.Core.Adapters.Devices;

/// <summary>
/// 用于开发联调的只读机器人状态 + 可配置故障命令适配器。
/// 不修改机器人状态，不代表真实设备能力。
/// </summary>
public class FaultInjectingSimulationDeviceAdapter
    : IRobotDevicePort,
      IDisposable
{
    private readonly AgvRobot _robot;
    private readonly SimulationDeviceAdapter _fallbackAdapter;
    private readonly object _lifecycleGate = new();
    private readonly DeviceCommandResult _failureResult;
    private DeviceCommandResult _lastResult =
        DeviceCommandResult.Accepted;
    private long _remainingFailures;
    private bool _fallbackDisposed;
    private bool _disposed;

    public FaultInjectingSimulationDeviceAdapter(
        AgvRobot robot,
        DeviceCommandAcceptance failureAcceptance =
            DeviceCommandAcceptance.Rejected,
        string? reason = null,
        long failureCount = long.MaxValue)
    {
        ArgumentNullException.ThrowIfNull(robot);
        if (!Enum.IsDefined(failureAcceptance)
            || failureAcceptance == DeviceCommandAcceptance.Accepted)
        {
            throw new ArgumentOutOfRangeException(
                nameof(failureAcceptance),
                failureAcceptance,
                "故障注入适配器只接受明确的失败受理状态。");
        }

        if (failureCount < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(failureCount));
        }

        _robot = robot;
        _fallbackAdapter = new SimulationDeviceAdapter(robot);
        _remainingFailures = failureCount;
        _failureResult = new DeviceCommandResult(
            failureAcceptance,
            string.IsNullOrWhiteSpace(reason)
                ? $"开发联调注入设备故障 {DeviceFailureCodes.From(failureAcceptance)}。"
                : DeviceResultNormalization.NormalizeReason(reason));
        RobotId = robot.RobotId;
    }

    public string RobotId { get; }

    public DeviceCommandResult TrySubmit(RobotCommand command)
    {
        lock (_lifecycleGate)
        {
            if (_disposed)
            {
                return _lastResult = new DeviceCommandResult(
                    DeviceCommandAcceptance.Disconnected,
                    "拒绝型仿真设备端口已关闭。");
            }

            if (command is null)
            {
                return _lastResult = new DeviceCommandResult(
                    DeviceCommandAcceptance.Rejected,
                    "设备命令不能为空。");
            }

            if (_remainingFailures > 0)
            {
                if (_remainingFailures != long.MaxValue)
                {
                    _remainingFailures--;
                }

                return _lastResult = _failureResult;
            }

            return _lastResult =
                _fallbackAdapter.TrySubmit(command);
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

    public void Dispose()
    {
        Exception? failure = null;
        lock (_lifecycleGate)
        {
            if (_disposed && _fallbackDisposed)
            {
                return;
            }

            if (!_fallbackDisposed)
            {
                try
                {
                    _fallbackAdapter.Dispose();
                    _fallbackDisposed = true;
                }
                catch (Exception exception)
                {
                    failure = exception;
                }
            }

            if (failure is null)
            {
                _disposed = true;
                _lastResult = new DeviceCommandResult(
                    DeviceCommandAcceptance.Disconnected,
                    "拒绝型仿真设备端口已关闭。");
            }
        }

        if (failure is not null)
        {
            throw new InvalidOperationException(
                "故障注入设备端口的 fallback 适配器释放失败。",
                failure);
        }
    }
}

/// <summary>恒定拒绝命令的便捷故障注入适配器。</summary>
public sealed class RejectingSimulationDeviceAdapter
    : FaultInjectingSimulationDeviceAdapter
{
    public RejectingSimulationDeviceAdapter(AgvRobot robot)
        : base(
            robot,
            DeviceCommandAcceptance.Rejected,
            "开发联调注入的设备拒绝。")
    {
    }
}
