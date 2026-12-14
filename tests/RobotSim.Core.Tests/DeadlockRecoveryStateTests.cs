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

        state.RecordAttempt(pathIndex: 3);
        state.RecordAttempt(pathIndex: 3);
        state.BeginRetreatCooldown(nowTick: 10, durationTicks: 5);
        state.BeginCycleIfNeeded(nowTick: 7);
        state.BeginCycleIfNeeded(nowTick: 9);
        state.DeferRetryUntil(50);

        Assert.Equal(2, state.RecoveryAttempts);
        Assert.Equal(3, state.FurthestPathIndex);
        Assert.Equal(15, state.RetreatCooldownUntilTick);
        Assert.True(state.IsRetreatCoolingDown(14));
        Assert.False(state.IsRetreatCoolingDown(15));
        Assert.Equal(7, state.DeadlockSinceTick);
        Assert.Equal(10, state.CycleAge(17));
        Assert.Equal(50, state.RetryNotBeforeTick);

        state.ResetAttemptsAndCooldown();
        state.ClearCycle();

        Assert.Equal(0, state.RecoveryAttempts);
        Assert.Equal(3, state.FurthestPathIndex);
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
        Assert.Equal(-1, state.FurthestPathIndex);
    }

    [Fact]
    public void ExecutingWithoutNewFurthestPathProgress_PreservesAttempts()
    {
        var state = new DeadlockRecoveryState();
        state.RecordAttempt(pathIndex: 6);

        Assert.False(state.ObservePathProgress(6));

        state.RecordAttempt(pathIndex: 6);
        Assert.Equal(2, state.RecoveryAttempts);
        Assert.Equal(6, state.FurthestPathIndex);
    }

    [Fact]
    public void AutomaticRetryWithoutProgress_PreservesAttemptsAndStopsAtLimit()
    {
        var state = new DeadlockRecoveryState();
        state.RecordAttempt(pathIndex: 6);
        state.RecordAttempt(pathIndex: 6);
        state.DeferRetryUntil(20);

        Assert.True(state.TryBeginAutomaticRetry(
            nowTick: 20,
            cooldownTicks: 60,
            maxRecoveryAttempts: 8));
        Assert.Equal(2, state.RecoveryAttempts);

        for (int attempt = 3; attempt <= 8; attempt++)
        {
            state.RecordAttempt(pathIndex: 6);
        }

        state.DeferRetryUntil(80);
        Assert.False(state.TryBeginAutomaticRetry(
            nowTick: 80,
            cooldownTicks: 60,
            maxRecoveryAttempts: 8));
        Assert.Equal(8, state.RecoveryAttempts);
    }

    [Fact]
    public void AutomaticRetryWithResetStartsNewRecoveryBudget()
    {
        var state = new DeadlockRecoveryState();
        for (int attempt = 0; attempt < 8; attempt++)
        {
            state.RecordAttempt(pathIndex: 6);
        }

        state.DeferRetryUntil(80);

        Assert.True(state.TryBeginAutomaticRetry(
            nowTick: 80,
            cooldownTicks: 60,
            maxRecoveryAttempts: 8,
            resetRecoveryBudget: true));
        Assert.Equal(0, state.RecoveryAttempts);
        Assert.Equal(0, state.RetryNotBeforeTick);
        Assert.Equal(0, state.RetreatCooldownUntilTick);
    }

    [Fact]
    public void PathProgressBeyondFurthest_ResetsAttempts()
    {
        var state = new DeadlockRecoveryState();
        state.RecordAttempt(pathIndex: 4);
        state.RecordAttempt(pathIndex: 4);

        Assert.True(state.ObservePathProgress(5));
        Assert.Equal(0, state.RecoveryAttempts);
        Assert.Equal(5, state.FurthestPathIndex);
        Assert.False(state.ObservePathProgress(5));

        state.RecordAttempt(pathIndex: 5);
        Assert.Equal(1, state.RecoveryAttempts);
    }

    [Fact]
    public void NewGoalTaskStageOrPathContext_ResetsAttempts()
    {
        var state = new DeadlockRecoveryState();
        state.RecordAttempt(pathIndex: 4);
        state.BeginCycleIfNeeded(10);
        state.BeginRetreatCooldown(nowTick: 10, durationTicks: 60);
        state.DeferRetryUntil(70);

        state.ResetForNewContext();

        Assert.Equal(0, state.RecoveryAttempts);
        Assert.Equal(-1, state.FurthestPathIndex);
        Assert.Equal(-1, state.DeadlockSinceTick);
        Assert.Equal(0, state.RetryNotBeforeTick);

        state.RecordAttempt(pathIndex: 2);
        state.BeginCycleIfNeeded(90);
        state.BeginRetreatCooldown(nowTick: 90, durationTicks: 60);
        state.DeferRetryUntil(150);

        state.ResetForNewPathContext(pathIndex: 0);

        Assert.Equal(0, state.RecoveryAttempts);
        Assert.Equal(0, state.FurthestPathIndex);
        Assert.Equal(-1, state.DeadlockSinceTick);
        Assert.Equal(0, state.RetryNotBeforeTick);
        Assert.Equal(0, state.RetreatCooldownUntilTick);
    }

    [Fact]
    public void TwoRobotRepeatedNoProgressCycle_StopsAtConfiguredLimit()
    {
        var r07 = new DeadlockRecoveryState();
        var r16 = new DeadlockRecoveryState();

        for (int cycle = 1; cycle <= 8; cycle++)
        {
            r07.RecordAttempt(pathIndex: 6);
            r16.RecordAttempt(pathIndex: 6);
            Assert.False(r07.ObservePathProgress(6));
            Assert.False(r16.ObservePathProgress(6));
        }

        r07.DeferRetryUntil(200);
        r16.DeferRetryUntil(200);

        Assert.Equal(8, r07.RecoveryAttempts);
        Assert.Equal(8, r16.RecoveryAttempts);
        Assert.False(r07.TryBeginAutomaticRetry(
            nowTick: 200,
            cooldownTicks: 60,
            maxRecoveryAttempts: 8));
        Assert.False(r16.TryBeginAutomaticRetry(
            nowTick: 200,
            cooldownTicks: 60,
            maxRecoveryAttempts: 8));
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
        Assert.Equal(state.FurthestPathIndex, restored.FurthestPathIndex);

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

    [Fact]
    public void RetreatReentryAvoidance_IsBoundedAndCheckpointed()
    {
        var state = new DeadlockRecoveryState();
        state.BeginRetreatReentryAvoidance(
            new[]
            {
                new GridPosition(5, 4),
                new GridPosition(3, 4),
                new GridPosition(5, 4),
            },
            nowTick: 20,
            durationTicks: 30);

        Assert.True(state.TryGetRetreatReentryCells(
            nowTick: 49,
            out IReadOnlyList<GridPosition> cells));
        Assert.Equal(
            new[]
            {
                new GridPosition(3, 4),
                new GridPosition(5, 4),
            },
            cells);

        DeadlockRecoveryCheckpoint checkpoint =
            state.CaptureCheckpoint();
        var restored = new DeadlockRecoveryState();
        restored.RestoreCheckpoint(checkpoint);
        Assert.True(restored.TryGetRetreatReentryCells(
            nowTick: 30,
            out IReadOnlyList<GridPosition> restoredCells));
        Assert.Equal(cells, restoredCells);

        Assert.False(restored.TryGetRetreatReentryCells(
            nowTick: 50,
            out IReadOnlyList<GridPosition> expiredCells));
        Assert.Empty(expiredCells);
    }

    [Fact]
    public void RetreatReentryAvoidance_ClearsForNewPathContext()
    {
        var state = new DeadlockRecoveryState();
        state.BeginRetreatReentryAvoidance(
            new[] { new GridPosition(2, 2) },
            nowTick: 10,
            durationTicks: 20);

        state.ResetForNewPathContext(pathIndex: 0);

        Assert.False(state.TryGetRetreatReentryCells(
            nowTick: 10,
            out _));
    }
}
