using RobotSim.Core.Dispatch;
using RobotSim.Core.Simulation;

namespace RobotSim.WinForms.Controls;

/// <summary>
/// 手动控制的按下/抬起事件。
/// </summary>
/// <remarks>
/// <para>
/// 与 <see cref="RobotSim.Core.Simulation.SimulationCommand"/> 分开：后者是「执行一个动作」的
/// 离散语义（且被旧引擎 <c>SimulationEngine</c> 使用），而手动键控需要知道**按住多久**。
/// 把时长塞进命令记录会让每条命令都携带一个对自动调度毫无意义的字段。
/// </para>
/// <para>
/// 由画布发出按下与抬起两个事件，时长判定与指令生成留给调用方：
/// 画布只负责翻译输入，不决定「多短算单击」。
/// </para>
/// </remarks>
internal sealed class ManualControlEventArgs : EventArgs
{
    public ManualControlEventArgs(ManualControlAction action, bool isPressed)
    {
        Action = action;
        IsPressed = isPressed;
    }

    /// <summary>哪个动作。</summary>
    public ManualControlAction Action { get; }

    /// <summary>true 为按下，false 为抬起。</summary>
    public bool IsPressed { get; }

}

/// <summary>取消目的地请求及其输入来源。</summary>
internal sealed class CancelRequestedEventArgs : EventArgs
{
    public CancelRequestedEventArgs(ManualCancelSource source)
    {
        Source = source;
    }

    public ManualCancelSource Source { get; }
}

/// <summary>可由键盘切换预设的运动参数。</summary>
internal enum MotionParameterKind
{
    MaxSpeed = 0,
    Acceleration = 1,
    AngularSpeed = 2,
}

/// <summary>键盘请求把某个运动参数切到相邻预设。</summary>
/// <remarks>
/// 传的是「方向」而不是「数值」：预设序列与最近起点选择都在界面层，
/// 画布只管翻译按键。这样换预设表不必改输入层，输入层也不必知道当前参数值。
/// </remarks>
internal sealed class MotionParameterAdjustmentEventArgs : EventArgs
{
    public MotionParameterAdjustmentEventArgs(MotionParameterKind parameter, int direction)
    {
        if (direction is not (-1 or 1))
        {
            throw new ArgumentOutOfRangeException(nameof(direction), direction, "切换方向只能是 -1 或 1。");
        }

        Parameter = parameter;
        Direction = direction;
    }

    public MotionParameterKind Parameter { get; }

    /// <summary>-1 表示反向循环（Shift+数字），1 表示正向循环。</summary>
    public int Direction { get; }
}
