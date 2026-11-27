namespace RobotSim.WinForms.Controls;

/// <summary>手动控制动作。</summary>
internal enum ManualControlAction
{
    /// <summary>前进（W / ↑）。</summary>
    Forward = 0,

    /// <summary>左转（A / ←）。</summary>
    TurnLeft = 1,

    /// <summary>右转（D / →）。</summary>
    TurnRight = 2,
}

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
