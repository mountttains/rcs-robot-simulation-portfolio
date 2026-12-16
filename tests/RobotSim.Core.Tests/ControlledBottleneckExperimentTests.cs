using RobotSim.Core.Algorithms;
using RobotSim.Core.Map;
using RobotSim.Core.Simulation;
using RobotSim.Core.Sites;
using RobotSim.Core.Tasks;
using RobotSim.Core.Traffic;
using Xunit.Abstractions;

namespace RobotSim.Core.Tests;

public sealed class ControlledBottleneckExperimentTests(
    ITestOutputHelper output)
{
    private const int TickLimit = 1000;
    private static readonly int[] Seeds =
    {
        20261290,
        20261291,
        20261292,
    };

    [Fact]
    public void SortingCenter20_DesignPilot_ComparesDirectionTokenAndSlots()
    {
        foreach (int seed in Seeds)
        {
            Write("direction", Run(seed, withSlots: false));
            Write("slots", Run(seed, withSlots: true));
        }
    }

    [Fact]
    public void SortingCenter20_Independent_ConfirmsAtomicEpochV7()
    {
        foreach (int seed in new[] { 20261293, 20261294, 20261295 })
        {
            Write("direction", Run(seed, withSlots: false));
            Write("slots", Run(seed, withSlots: true));
        }
    }

    [Fact]
    public void SortingCenter20_DesignPilot_ComparesExitClearanceAndRetention()
    {
        foreach (int seed in Seeds)
        {
            Write("slots", Run(seed, withSlots: true));
            Write(
                "slotsExit",
                Run(
                    seed,
                    withSlots: true,
                    requireExitClearance: true));
            Write(
                "slotsRetain",
                Run(
                    seed,
                    withSlots: true,
                    retainExitReservation: true));
            Write(
                "slotsPlatoon",
                Run(
                    seed,
                    withSlots: true,
                    retainExitReservation: true,
                    shareExitByPlatoon: true));
        }
    }

    [Fact]
    public void SortingCenter20_Independent_ComparesExitClearanceAndRetention()
    {
        foreach (int seed in new[] { 20261293, 20261294, 20261295 })
        {
            Write("slots", Run(seed, withSlots: true));
            Write(
                "slotsExit",
                Run(
                    seed,
                    withSlots: true,
                    requireExitClearance: true));
            Write(
                "slotsRetain",
                Run(
                    seed,
                    withSlots: true,
                    retainExitReservation: true));
            Write(
                "slotsPlatoon",
                Run(
                    seed,
                    withSlots: true,
                    retainExitReservation: true,
                    shareExitByPlatoon: true));
        }
    }

    [Fact]
    public void SortingCenter20_Steady6000_ComparesContinuousExitRetention()
    {
        foreach ((string group, int[] seeds) in new[]
                 {
                     ("design", Seeds),
                     ("independent", new[] { 20261293, 20261294, 20261295 }),
                 })
        {
            foreach (int seed in seeds)
            {
                Write(
                    "direction6000",
                    Run(seed, withSlots: false, tickLimit: 6000));
                Write(
                    "timeout6000",
                    Run(seed, withSlots: true, tickLimit: 6000));
                Write(
                    "retain6000",
                    Run(
                        seed,
                        withSlots: true,
                        retainExitReservation: true,
                        tickLimit: 6000));
                Write(
                    "platoon6000",
                    Run(
                        seed,
                        withSlots: true,
                        retainExitReservation: true,
                        shareExitByPlatoon: true,
                        tickLimit: 6000));
            }
        }
    }

    private void Write(string arm, RunResult result)
    {
        output.WriteLine(
            $"EXP0114,{arm},{result.Seed}," +
            $"completed={result.Completed}," +
            $"failed={result.Failed}," +
            $"wait={result.WaitingRobotTicks}," +
            $"recovery={result.Recoveries}," +
            $"permitted={result.Permitted}," +
            $"deniedRetry={result.Expired}," +
            $"closed={result.Closed}," +
            $"spatialDenied={result.SpatialDenied}," +
            $"transactionMissing={result.TransactionMissing}," +
            $"notReady={result.NotReady}," +
            $"opposite={result.Opposite}," +
            $"capacity={result.Capacity}," +
            $"switches={result.Switches}," +
            $"epochExtensions={result.EpochExtensions}," +
            $"revokedUnentered={result.RevokedUnentered}," +
            $"maxWait={result.MaxWait}," +
            $"entryDelay={result.EntryDelay}," +
            $"exitBlocked={result.ExitBlocked}," +
            $"retainedAdmissions={result.RetainedAdmissions}," +
            $"firstConflict={result.FirstConflict}," +
            $"clusterStats={result.ClusterStats}," +
            $"conflicts={result.Conflicts}");
    }

    private static RunResult Run(
        int seed,
        bool withSlots,
        bool requireExitClearance = false,
        bool retainExitReservation = false,
        bool shareExitByPlatoon = false,
        int tickLimit = TickLimit)
    {
        (int StartRow, int Count)[] clusterDefinitions =
        {
            (3, 3),
            (14, 3),
            (19, 4),
            (25, 2),
        };
        GridPosition[][] clusterControls = clusterDefinitions
            .Select(item => Enumerable.Range(item.StartRow, item.Count)
                .Select(row => new GridPosition(row, 3))
                .ToArray())
            .ToArray();
        GridMap map = ShowcaseVenue.Default.Map;
        HashSet<GridPosition> HoldsFor(GridPosition[] control)
        {
            var holds = new HashSet<GridPosition>();
            foreach (GridPosition cell in control)
            {
                foreach (int column in new[]
                         {
                             cell.Column - 1,
                             cell.Column + 1,
                         })
                {
                    var hold = new GridPosition(cell.Row, column);
                    if (map.IsWalkable(hold))
                    {
                        holds.Add(hold);
                    }
                }
            }
            return holds;
        }
        ITrafficScheduler scheduler = withSlots
            ? new MultiClusterAtomicEpochBottleneckTrafficScheduler(
                clusterControls.Select(control =>
                    new AtomicEpochBottleneckTrafficScheduler(
                        control,
                        HoldsFor(control),
                        new EpochBottleneckOptions(
                            EpochTicks: 20,
                            MaxVehiclesPerEpoch: 4),
                        requireExitClearance: requireExitClearance,
                        retainExitReservation: retainExitReservation,
                        shareExitByPlatoon: shareExitByPlatoon))
                    .ToArray())
            : new CompositeTrafficScheduler(
                clusterControls.Select(control =>
                    (ITrafficScheduler)
                    new CorridorAdmissionTrafficScheduler(
                        control,
                        maxVehiclesInside: 4)).ToArray());
        using SortingScenario scenario =
            ScenarioCompositionRoot.CreateSortingScenario(
                ShowcaseVenue.Default,
                robotCount: 20,
                SortingScenario.DefaultAccelerationMps2,
                SortingScenario.DefaultAngularSpeedDegPerSec,
                AlgorithmProfile.SortingApplicationDefault,
                initialPlacementOptions:
                    new InitialRobotPlacementOptions(
                        InitialRobotPlacementMode.StratifiedByWorkArea,
                        seed),
                fleetTuning: FleetTuningOptions.IntersectionAwareFallback,
                trafficScheduler: scheduler);
        scenario.ConfigureAutoIssue(true);
        var supervisor = new InvariantSupervisor();
        int conflicts = 0;
        string firstConflict = "none";
        for (int tick = 0; tick < tickLimit; tick++)
        {
            scenario.Step();
            IReadOnlyList<InvariantViolation> violations =
                supervisor.Check(
                    scenario.Fleet.GetSnapshot());
            conflicts += violations.Count;
            if (firstConflict == "none"
                && violations.Count > 0)
            {
                FleetSnapshot snapshot =
                    scenario.Fleet.GetSnapshot();
                firstConflict =
                    $"tick={tick}:code={violations[0].Code}:" +
                    $"robots={string.Join("/", violations[0].RobotIds)}:" +
                    $"message={violations[0].Message}:" +
                    $"state={string.Join(";", snapshot.Robots
                        .Where(robot => violations[0].RobotIds.Contains(
                            robot.RobotId))
                        .Select(robot =>
                            $"{robot.RobotId}:{robot.State}@{robot.Cell}:reserved={string.Join("-", robot.ReservedPath ?? Array.Empty<GridPosition>())}"))}";
            }
        }

        IReadOnlyList<SortingTask> tasks =
            scenario.Dispatcher.Tasks;
        FleetRuntimeMetrics metrics =
            scenario.Fleet.GetRuntimeMetrics();
        EpochBottleneckSnapshot epoch =
            (scheduler as MultiClusterAtomicEpochBottleneckTrafficScheduler)
                ?.CaptureAggregateSnapshot()
            ?? new EpochBottleneckSnapshot(
                EpochBottleneckOptions.Default,
                null,
                0,
                0,
                0,
                0,
                0,
                0,
                0,
                0,
                0,
                0,
                0);
        AtomicEpochBottleneckTrafficScheduler[] atomic =
            scheduler is MultiClusterAtomicEpochBottleneckTrafficScheduler multi
                ? multi.Clusters.ToArray()
                : Array.Empty<AtomicEpochBottleneckTrafficScheduler>();
        IReadOnlyList<AtomicEpochClusterSnapshot> clusterSnapshots =
            (scheduler as MultiClusterAtomicEpochBottleneckTrafficScheduler)
                ?.CaptureClusterSnapshots()
            ?? Array.Empty<AtomicEpochClusterSnapshot>();
        string clusterStats = string.Join(
            "|",
            clusterSnapshots.Select(cluster =>
                $"r{cluster.FirstControlCell.Row}:" +
                $"a{cluster.AdmittedCount}/" +
                $"c{cluster.CompletedCount}/" +
                $"hw{cluster.HoldingWaitRobotTicks}/" +
                $"busy{cluster.EpochBusyTicks}/" +
                $"e{cluster.CompletedEpochs}/" +
                $"ct{cluster.ClearTicksTotal}/" +
                $"mx{cluster.MaxClearTicks}/" +
                $"x{cluster.ExtensionCount}/" +
                $"cl{cluster.DeniedClosedCount}/" +
                $"op{cluster.DeniedOppositeCount}/" +
                $"rv{cluster.RevokedExpiredUnenteredCount}/" +
                $"it{cluster.InsideRobotTicks}/" +
                $"dt{cluster.CompletedDwellTicksTotal}/" +
                $"dw{cluster.MaxDwellTicks}/" +
                $"cf{cluster.CompletedForwardCount}/" +
                $"cr{cluster.CompletedReverseCount}"));
        var result = new RunResult(
            seed,
            tasks.Count(task =>
                task.State == TaskState.Completed),
            tasks.Count(task =>
                task.State == TaskState.Failed),
            metrics.WaitingRobotTicks,
            metrics.DeadlockRecoveryCount,
            epoch.AdmittedCount,
            epoch.DeniedDrainingCount,
            epoch.DirectionSwitchCount,
            epoch.MaxHoldingWaitTicks,
            0,
            atomic.Sum(item => item.DeniedClosedCount),
            atomic.Sum(item => item.DeniedSpatialReservationCount),
            atomic.Sum(item => item.DeniedTransactionMissingCount),
            atomic.Sum(item => item.DeniedNotReadyCount),
            atomic.Sum(item => item.DeniedOppositeCount),
            atomic.Sum(item => item.DeniedCapacityCount),
            atomic.Sum(item => item.EpochExtensionCount),
            atomic.Sum(item => item.RevokedExpiredUnenteredCount),
            firstConflict,
            clusterStats,
            conflicts,
            atomic.Sum(item => item.DeniedExitOccupiedCount),
            atomic.Sum(item => item.RetainedAdmissionCount));
        if (!withSlots)
        {
            Assert.Equal(0, result.Conflicts);
        }
        return result;
    }

    private sealed record RunResult(
        int Seed,
        int Completed,
        int Failed,
        long WaitingRobotTicks,
        long Recoveries,
        long Permitted,
        long Expired,
        long Switches,
        long MaxWait,
        long EntryDelay,
        long Closed,
        long SpatialDenied,
        long TransactionMissing,
        long NotReady,
        long Opposite,
        long Capacity,
        long EpochExtensions,
        long RevokedUnentered,
        string FirstConflict,
        string ClusterStats,
        int Conflicts,
        long ExitBlocked,
        long RetainedAdmissions);
}
