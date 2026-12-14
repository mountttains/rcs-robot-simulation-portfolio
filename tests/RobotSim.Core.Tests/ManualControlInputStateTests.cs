using RobotSim.Core.Simulation;

namespace RobotSim.Core.Tests;

public class ManualControlInputStateTests
{
    [Fact]
    public void FirstHeldAction_BecomesActiveAndLaterHeldActionIsBlocked()
    {
        var state = new ManualControlInputState();

        Assert.Equal(
            ManualInputPressResult.Accepted,
            state.TryPress(ManualControlAction.Forward));
        Assert.Equal(
            ManualInputPressResult.BlockedByActiveAction,
            state.TryPress(ManualControlAction.TurnLeft));

        Assert.Equal(ManualControlAction.Forward, state.ActiveAction);
        Assert.True(state.IsHeld(ManualControlAction.Forward));
        Assert.True(state.IsHeld(ManualControlAction.TurnLeft));
    }

    [Fact]
    public void ReleasingActiveAction_AllowsPreviouslyBlockedHeldActionToBePressedAgain()
    {
        var state = new ManualControlInputState();
        Assert.Equal(
            ManualInputPressResult.Accepted,
            state.TryPress(ManualControlAction.Forward));
        Assert.Equal(
            ManualInputPressResult.BlockedByActiveAction,
            state.TryPress(ManualControlAction.TurnLeft));

        Assert.True(state.TryRelease(ManualControlAction.Forward, out bool wasActive));
        Assert.True(wasActive);
        Assert.Null(state.ActiveAction);
        Assert.True(state.IsHeld(ManualControlAction.TurnLeft));

        // A blocked key remains physically held but has not started a command.
        // The operator must release and press it again before it may become active.
        Assert.True(state.TryRelease(ManualControlAction.TurnLeft, out wasActive));
        Assert.False(wasActive);
        Assert.Equal(
            ManualInputPressResult.Accepted,
            state.TryPress(ManualControlAction.TurnLeft));
        Assert.Equal(ManualControlAction.TurnLeft, state.ActiveAction);
    }

    [Fact]
    public void FocusLoss_ReleasesEveryHeldActionAndActiveOwnership()
    {
        var state = new ManualControlInputState();
        Assert.Equal(
            ManualInputPressResult.Accepted,
            state.TryPress(ManualControlAction.Forward));
        Assert.Equal(
            ManualInputPressResult.BlockedByActiveAction,
            state.TryPress(ManualControlAction.TurnRight));

        IReadOnlyList<ManualControlAction> released = state.ReleaseAll();

        Assert.Equal(
            new[] { ManualControlAction.Forward, ManualControlAction.TurnRight },
            released);
        Assert.Null(state.ActiveAction);
        Assert.False(state.IsHeld(ManualControlAction.Forward));
        Assert.False(state.IsHeld(ManualControlAction.TurnRight));
        Assert.Empty(state.ReleaseAll());
    }

    [Fact]
    public void FailedActivation_ClearsActiveOwnershipButKeepsPhysicalKeyHeld()
    {
        var state = new ManualControlInputState();
        Assert.Equal(
            ManualInputPressResult.Accepted,
            state.TryPress(ManualControlAction.Forward));

        state.Deactivate(ManualControlAction.Forward);

        Assert.Null(state.ActiveAction);
        Assert.True(state.IsHeld(ManualControlAction.Forward));
        Assert.Equal(
            ManualInputPressResult.Duplicate,
            state.TryPress(ManualControlAction.Forward));
    }
}
