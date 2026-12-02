namespace RobotSim.Core.Simulation;

/// <summary>手动控制动作。转向时长由按下/抬起区间决定，不写进动作枚举。</summary>
public enum ManualControlAction
{
    Forward = 0,
    TurnLeft = 1,
    TurnRight = 2,
}

/// <summary>相互独立的人工控制命令通道。</summary>
public enum ManualCommandChannel
{
    Forward,
    Turn,
    Destination,
}

/// <summary>
/// 人工控制命令的在途闸门。每个通道最多允许一个未完成命令。
/// </summary>
public sealed class ManualCommandGate
{
    private readonly object _sync = new();
    private readonly HashSet<ManualCommandChannel> _inFlight = new();

    public bool TryEnter(ManualCommandChannel channel)
    {
        lock (_sync)
        {
            return _inFlight.Add(channel);
        }
    }

    public void Exit(ManualCommandChannel channel)
    {
        lock (_sync)
        {
            _inFlight.Remove(channel);
        }
    }

    public bool IsInFlight(ManualCommandChannel channel)
    {
        lock (_sync)
        {
            return _inFlight.Contains(channel);
        }
    }
}
