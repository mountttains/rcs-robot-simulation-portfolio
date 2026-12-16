using RobotSim.Core.Algorithms;
using RobotSim.Core.Simulation;
using RobotSim.Core.Sites;
using RobotSim.Core.Tasks;
using Xunit.Abstractions;

namespace RobotSim.Core.Tests;

public sealed class LeafWaiterTailShrinkCrossVenueExperimentTests(
    ITestOutputHelper output)
{
    [Fact]
    public void LeafWaiterSceneOption_RequiresTailShrinkEnabled()
    {
        Assert.Throws<ArgumentException>(() =>
            ScenarioCompositionRoot.CreateSortingScenario(
                ShowcaseVenue.Default,
                20,
                SortingScenario.DefaultAccelerationMps2,
                SortingScenario.DefaultAngularSpeedDegPerSec,
                AlgorithmProfile.SortingApplicationDefault,
                scenarioTuning: new ScenarioTuningOptions(
                    EnableFixedLaneTraffic: false,
                    EnableBlockedRequesterTailShrink: false,
                    BlockedRequesterTailShrinkOnlyForLeafWaiter: true)));
    }

    [Theory]
    [InlineData("sorting-center")]
    [InlineData("warehouse-a")]
    [InlineData("warehouse-b")]
    [InlineData("warehouse-c")]
    public void TwentyRobot_Design_ComparesLeafWaiterShrinkAcrossVenues(
        string venueId)
    {
        ShowcaseVenue venue =
            ShowcaseVenue.FindByIdOrFirst(venueId);
        foreach (int seed in new[] { 20261290, 20261291, 20261292 })
        {
            RunResult baseline = Run(venue, seed, enabled: false);
            RunResult leaf = Run(venue, seed, enabled: true);
            Write(venueId, "baseline", baseline, "EXP0194");
            Write(venueId, "leaf-waiter-shrink", leaf, "EXP0194");
            Assert.Equal(0, baseline.Conflicts);
            Assert.Equal(0, leaf.Conflicts);
            Assert.True(leaf.ShrinkGranted > 0);
        }
    }

    private void Write(
        string venueId,
        string arm,
        RunResult result,
        string experimentCode) =>
        output.WriteLine(
            $"{experimentCode}|{venueId}|{arm}|{result.Seed}|" +
            $"{result.Ticks}|{result.Completed}|{result.Failed}|" +
            $"{result.WaitingRobotTicks}|{result.Recoveries}|" +
            $"{result.Conflicts}|{result.ShrinkGranted}|" +
            $"{result.ReleasedTailCells}|{result.ShrinkSuppressed}");

    private static RunResult Run(
        ShowcaseVenue venue,
        int seed,
        bool enabled,
        int ticks = 6000,
        int robotCount = 20)
    {
        using SortingScenario scenario =
            ScenarioCompositionRoot.CreateSortingScenario(
                venue,
                robotCount,
                SortingScenario.DefaultAccelerationMps2,
                SortingScenario.DefaultAngularSpeedDegPerSec,
                AlgorithmProfile.SortingApplicationDefault,
                initialPlacementOptions:
                    new InitialRobotPlacementOptions(
                        InitialRobotPlacementMode.StratifiedByWorkArea,
                        seed),
                scenarioTuning: new ScenarioTuningOptions(
                    EnableFixedLaneTraffic: false,
                    EnableBlockedRequesterTailShrink: enabled,
                    BlockedRequesterTailShrinkOnlyForLeafWaiter:
                        enabled));
        Assert.Equal(venue.Id, scenario.Venue.Id);
        scenario.ConfigureAutoIssue(true);
        var supervisor = new InvariantSupervisor();
        int conflicts = 0;
        for (int tick = 0; tick < ticks; tick++)
        {
            scenario.Step();
            conflicts += supervisor.Check(
                scenario.Fleet.GetSnapshot()).Count;
        }
        FleetRuntimeMetrics metrics =
            scenario.Fleet.GetRuntimeMetrics();
        IReadOnlyList<SortingTask> tasks =
            scenario.Dispatcher.Tasks;
        return new RunResult(
            seed,
            ticks,
            tasks.Count(task =>
                task.State == TaskState.Completed),
            tasks.Count(task =>
                task.State == TaskState.Failed),
            metrics.WaitingRobotTicks,
            metrics.DeadlockRecoveryCount,
            conflicts,
            metrics.BlockedRequesterTailShrunkCount,
            metrics.BlockedRequesterReleasedTailCellCount,
            metrics.BlockedRequesterTailShrinkSuppressedCount);
    }

    private sealed record RunResult(
        int Seed,
        int Ticks,
        int Completed,
        int Failed,
        long WaitingRobotTicks,
        long Recoveries,
        int Conflicts,
        long ShrinkGranted,
        long ReleasedTailCells,
        long ShrinkSuppressed);
}
