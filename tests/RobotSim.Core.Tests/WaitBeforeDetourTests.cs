using RobotSim.Core.Simulation;

namespace RobotSim.Core.Tests;

public sealed class WaitBeforeDetourTests
{
    [Theory]
    [InlineData(1.0, 0.4, 0.1, true)]
    [InlineData(1.0, 1.2, 0.1, false)]
    [InlineData(0.2, 0.1, 0.0, true)]
    [InlineData(0.2, 0.2, 0.0, true)]
    public void ShouldPreferWaitForBlocker_ComparesDetourAndReleaseTime(
        double detourExtraSeconds,
        double releaseSeconds,
        double safetySeconds,
        bool expected)
    {
        Assert.Equal(
            expected,
            FleetSimulation.ShouldPreferWaitForBlocker(
                detourExtraSeconds,
                releaseSeconds,
                safetySeconds));
    }

    [Fact]
    public void EventReplanEvaluation_RefreshesCooldownWithoutConsumingBudget()
    {
        var state = new PathExecutionState();

        state.MarkEventReplanEvaluation(tick: 20);

        Assert.Equal(0, state.EventReplanCount);
        Assert.False(state.CanEventReplan(
            tick: 24,
            cooldownTicks: 5,
            maxEventReplansPerGoal: 1));
        Assert.True(state.CanEventReplan(
            tick: 25,
            cooldownTicks: 5,
            maxEventReplansPerGoal: 1));
    }
}
