namespace RobotSim.WinForms.Controls;

/// <summary>启用双缓冲的标签，用于低频变化但文本较长的运行指标展示。</summary>
internal sealed class BufferedLabel : Label
{
    public BufferedLabel()
    {
        DoubleBuffered = true;
    }
}
