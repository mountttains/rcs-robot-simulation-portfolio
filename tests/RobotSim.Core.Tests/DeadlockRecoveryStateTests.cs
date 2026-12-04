using RobotSim.Core.Simulation;

namespace RobotSim.Core.Tests;

public class DeadlockRecoveryStateTests
{
    [Fact]
    public void RecoveryBookkeeping_HasSingleExplicitOwner()
    {
        var state = new DeadlockRecoveryState();

        Assert.Equal(0, state.RecoveryAttempts);
        Assert.Equal(0, state.RetreatCooldownUntilTick);
        Assert.Equal(-1, state.DeadlockSinceTick);
        Assert.Equal(0, state.RetryNotBeforeTick);

        state.RecordAttempt();
        state.RecordAttempt();
        state.BeginRetreatCooldown(nowTick: 10, durationTicks: 5);
        state.BeginCycleIfNeeded(nowTick: 7);
        state.BeginCycleIfNeeded(nowTick: 9);
        state.DeferRetryUntil(50);

        Assert.Equal(2, state.RecoveryAttempts);
        Assert.Equal(15, state.RetreatCooldownUntilTick);
        Assert.True(state.IsRetreatCoolingDown(14));
        Assert.False(state.IsRetreatCoolingDown(15));
        Assert.Equal(7, state.DeadlockSinceTick);
        Assert.Equal(10, state.CycleAge(17));
        Assert.Equal(50, state.RetryNotBeforeTick);

        state.ResetAttemptsAndCooldown();
        state.ClearCycle();

        Assert.Equal(0, state.RecoveryAttempts);
        Assert.Equal(0, state.RetreatCooldownUntilTick);
        Assert.Equal(-1, state.DeadlockSinceTick);
        Assert.Equal(50, state.RetryNotBeforeTick);

        state.RecordAttempt();
        state.BeginRetreatCooldown(nowTick: 60, durationTicks: 5);
        state.BeginCycleIfNeeded(nowTick: 61);
        state.DeferRetryUntil(80);

        state.ResetForNewContext();

        Assert.Equal(0, state.RecoveryAttempts);
        Assert.Equal(0, state.RetreatCooldownUntilTick);
        Assert.Equal(-1, state.DeadlockSinceTick);
        Assert.Equal(0, state.RetryNotBeforeTick);
    }
}
