namespace RobotSim.Core.Simulation;

/// <summary>手动控制动作。转向时长由按下/抬起区间决定，不写进动作枚举。</summary>
public enum ManualControlAction
{
    // Zero is deliberately invalid so an uninitialized command cannot mean Forward.
    Forward = 1,
    TurnLeft = 2,
    TurnRight = 3,
}

/// <summary>相互独立的人工控制命令通道。</summary>
public enum ManualCommandChannel
{
    // Keep the default value outside the legal channel set.
    Forward = 1,
    Turn = 2,
    Destination = 3,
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
        ValidateChannel(channel);
        lock (_sync)
        {
            return _inFlight.Add(channel);
        }
    }

    public void Exit(ManualCommandChannel channel)
    {
        ValidateChannel(channel);
        lock (_sync)
        {
            _inFlight.Remove(channel);
        }
    }

    public bool IsInFlight(ManualCommandChannel channel)
    {
        ValidateChannel(channel);
        lock (_sync)
        {
            return _inFlight.Contains(channel);
        }
    }

    private static void ValidateChannel(ManualCommandChannel channel)
    {
        if (!Enum.IsDefined(typeof(ManualCommandChannel), channel))
        {
            throw new ArgumentOutOfRangeException(
                nameof(channel),
                channel,
                "人工控制通道必须是已定义值。");
        }
    }
}
