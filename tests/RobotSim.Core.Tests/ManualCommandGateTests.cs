using RobotSim.Core.Simulation;

namespace RobotSim.Core.Tests;

public class ManualCommandGateTests
{
    [Fact]
    public void SameChannel_RejectsSecondCommandUntilExit()
    {
        var gate = new ManualCommandGate();

        Assert.True(gate.TryEnter(ManualCommandChannel.Forward));
        Assert.False(gate.TryEnter(ManualCommandChannel.Forward));
        Assert.True(gate.IsInFlight(ManualCommandChannel.Forward));

        gate.Exit(ManualCommandChannel.Forward);

        Assert.True(gate.TryEnter(ManualCommandChannel.Forward));
    }

    [Fact]
    public void DifferentChannels_DoNotBlockEachOther()
    {
        var gate = new ManualCommandGate();

        Assert.True(gate.TryEnter(ManualCommandChannel.Forward));
        Assert.True(gate.TryEnter(ManualCommandChannel.Turn));
        Assert.True(gate.TryEnter(ManualCommandChannel.Destination));
    }

    [Fact]
    public void Exit_UnknownOrRepeatedChannel_IsSafe()
    {
        var gate = new ManualCommandGate();

        gate.Exit(ManualCommandChannel.Turn);
        gate.Exit(ManualCommandChannel.Turn);

        Assert.False(gate.IsInFlight(ManualCommandChannel.Turn));
    }
}
