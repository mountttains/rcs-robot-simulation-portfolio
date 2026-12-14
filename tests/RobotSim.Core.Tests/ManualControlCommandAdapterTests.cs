using RobotSim.Core.Dispatch;
using RobotSim.Core.Map;
using RobotSim.Core.Simulation;

namespace RobotSim.Core.Tests;

public class ManualControlCommandAdapterTests
{
    [Fact]
    public void PathNavigationMode_CreatesPathTargetCommand()
    {
        var target = new GridPosition(12, 7);

        SetManualDestinationCommand command =
            ManualControlCommandAdapter.CreateDestination(
                "R03",
                ManualDestinationMode.PathNavigation,
                target);

        Assert.Equal("R03", command.RobotId);
        Assert.Equal(target, command.TargetCell);
        Assert.Equal(ManualDestinationMode.PathNavigation, command.Mode);
    }

    [Fact]
    public void DirectMode_CreatesDirectDestinationCommand()
    {
        var target = new GridPosition(4, 19);

        SetManualDestinationCommand command =
            ManualControlCommandAdapter.CreateDestination(
                "R02",
                ManualDestinationMode.Direct,
                target);

        Assert.Equal("R02", command.RobotId);
        Assert.Equal(target, command.TargetCell);
        Assert.Equal(ManualDestinationMode.Direct, command.Mode);
    }

    [Theory]
    [InlineData(ManualCancelSource.Escape)]
    [InlineData(ManualCancelSource.RightClick)]
    public void CancelGestures_CreateTraceableCancelCommand(ManualCancelSource source)
    {
        CancelManualDestinationsCommand command =
            ManualControlCommandAdapter.CreateCancel(source);

        Assert.Equal(source, command.Source);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void DestinationCommand_RejectsMissingRobotId(string robotId)
    {
        Assert.Throws<ArgumentException>(() =>
            ManualControlCommandAdapter.CreateDestination(
                robotId,
                ManualDestinationMode.PathNavigation,
                new GridPosition(1, 1)));
    }
}
