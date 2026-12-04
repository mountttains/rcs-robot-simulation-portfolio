using RobotSim.Core.Map;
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

    [Fact]
    public void PostRetreatBarrier_IsBoundedObservableAndCheckpointed()
    {
        var state = new DeadlockRecoveryState();
        state.BeginPostRetreatBarrier(
            new GridPosition(4, 4),
            "R02",
            nowTick: 20,
            durationTicks: 30);

        Assert.True(state.TryGetPostRetreatBarrier(out PostRetreatBarrier barrier));
        Assert.Equal(new GridPosition(4, 4), barrier.BlockingCell);
        Assert.Equal("R02", barrier.BlockingRobotId);
        Assert.Equal(50, barrier.UntilTick);

        DeadlockRecoveryCheckpoint checkpoint = state.CaptureCheckpoint();
        var restored = new DeadlockRecoveryState();
        restored.RestoreCheckpoint(checkpoint);
        Assert.True(restored.TryGetPostRetreatBarrier(out PostRetreatBarrier restoredBarrier));
        Assert.Equal(barrier, restoredBarrier);

        restored.ClearPostRetreatBarrier();
        Assert.False(restored.TryGetPostRetreatBarrier(out _));

        restored.BeginPostRetreatBarrier(
            new GridPosition(2, 3),
            "R03",
            nowTick: 5,
            durationTicks: 10);
        restored.ResetForNewContext();
        Assert.False(restored.TryGetPostRetreatBarrier(out _));
    }

    [Fact]
    public void PostRetreatBarrier_RejectsInvalidContext()
    {
        var state = new DeadlockRecoveryState();

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            state.BeginPostRetreatBarrier(
                new GridPosition(1, 1),
                "R02",
                nowTick: 1,
                durationTicks: -1));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            state.BeginPostRetreatBarrier(
                new GridPosition(-1, 1),
                "R02",
                nowTick: 1,
                durationTicks: 5));
        Assert.Throws<ArgumentException>(() =>
            state.BeginPostRetreatBarrier(
                new GridPosition(1, 1),
                " ",
                nowTick: 1,
                durationTicks: 5));
    }
}
