using RobotSim.Core.Simulation;

namespace RobotSim.Core.Tests;

public sealed class DeadlockRecoveryEpisodeTrackerTests
{
    [Fact]
    public void Capture_ReportsDurationDistributionAndReentry()
    {
        var tracker = new DeadlockRecoveryEpisodeTracker();

        tracker.Begin(
            "R01",
            tick: 10,
            isRecoveryContextRetry: false);
        tracker.Complete("R01", tick: 16);

        tracker.Begin(
            "R02",
            tick: 20,
            isRecoveryContextRetry: false);
        tracker.Abort("R02", tick: 23);

        tracker.Begin(
            "R01",
            tick: 30,
            isRecoveryContextRetry: true);
        tracker.Fail("R01", tick: 40);

        DeadlockRecoveryEpisodeMetrics metrics = tracker.Capture();

        Assert.Equal(3, metrics.StartedCount);
        Assert.Equal(1, metrics.CompletedCount);
        Assert.Equal(1, metrics.AbortedCount);
        Assert.Equal(1, metrics.FailedCount);
        Assert.Equal(3, metrics.TerminalCount);
        Assert.Equal(6.0, metrics.DurationP50Ticks!.Value);
        Assert.Equal(10.0, metrics.DurationP95Ticks!.Value);
        Assert.Equal(10, metrics.DurationMaxTicks);
        Assert.Equal(1, metrics.ReentryCount);
        Assert.Equal(
            100.0 / 3.0,
            metrics.ReentryRatePercent!.Value,
            precision: 9);
    }

    [Fact]
    public void Capture_NoEpisodesLeavesDistributionUnavailable()
    {
        DeadlockRecoveryEpisodeMetrics metrics =
            new DeadlockRecoveryEpisodeTracker().Capture();

        Assert.Equal(0, metrics.StartedCount);
        Assert.Equal(0, metrics.TerminalCount);
        Assert.Null(metrics.DurationP50Ticks);
        Assert.Null(metrics.DurationP95Ticks);
        Assert.Null(metrics.ReentryRatePercent);
    }
}
