using RobotSim.Core.Algorithms;
using RobotSim.Core.Dispatch;
using RobotSim.Core.Map;
using RobotSim.Core.Simulation;
using RobotSim.Core.Sites;
using RobotSim.Core.Tasks;
using Xunit.Abstractions;

namespace RobotSim.Core.Tests;

/// <summary>
/// 货架形场地的左右上料口布局比较。
/// </summary>
/// <remarks>
/// 本实验只改变上料站位置、数量和队列格，不改变地图、车辆、任务流、
/// 路径规划或交通参数。候选结果不能直接修改生产布局，必须先完成
/// 多场地复验并形成 ADR。
/// </remarks>
public sealed class PickupLayoutComparisonExperimentTests(
    ITestOutputHelper output)
{
    private const int RobotCount = 20;
    private const int TickCount = 4_000;

    [Fact]
    public void NamedVenues_TwentyRobots_CompareLeftAndTwoSidedPickupLayouts()
    {
        VenueCase[] venues =
        {
            new(
                "sorting-center",
                new[] { 6, 22 },
                StationColumn: 28,
                QueueColumn: 27),
            new(
                "gateway",
                new[] { 4, 15, 26 },
                StationColumn: 29,
                QueueColumn: 28),
            new(
                "rack-aisle",
                new[] { 8, 12, 16 },
                StationColumn: 29,
                QueueColumn: 28),
            new(
                "loop",
                new[] { 4, 12, 20 },
                StationColumn: 28,
                QueueColumn: 27),
        };

        output.WriteLine(
            "venue,layout,seed,completed,failed,waiting,distance," +
            "maxReserved,deadlockRecoveries,cycleP50,cycleP95," +
            "recoveryP50,recoveryP95,reentryRate");
        foreach (int seed in new[] { 20261209, 20261210, 20261211 })
        {
            foreach (VenueCase venueCase in venues)
            {
                ShowcaseVenue baseline =
                    ShowcaseVenue.FindByIdOrFirst(venueCase.Id);
                var variants = CreateLayoutVariants(
                    venueCase,
                    baseline);
                foreach (LayoutVariant variant in variants)
                {
                    Result result = Run(variant, seed);
                    output.WriteLine(
                        $"{venueCase.Id},{variant.Name},{seed}," +
                        $"{result.Completed},{result.Failed}," +
                        $"{result.WaitingRobotTicks}," +
                        $"{result.DistanceMeters:0.0}," +
                        $"{result.MaximumReservedPathCells}," +
                        $"{result.DeadlockRecoveries}," +
                        $"{result.CycleP50Seconds:0.000}," +
                        $"{result.CycleP95Seconds:0.000}," +
                        $"{result.RecoveryP50Ticks:0.#}," +
                        $"{result.RecoveryP95Ticks:0.#}," +
                        $"{result.RecoveryReentryRatePercent:0.###}");
                    Assert.True(
                        result.Completed > 0,
                        $"{venueCase.Id}/{variant.Name}/{seed} " +
                        "应至少完成一个任务。");
                    Assert.Equal(0, result.SameCellConflictCount);
                }
            }
        }
    }

    private static IReadOnlyList<LayoutVariant> CreateLayoutVariants(
        VenueCase venueCase,
        ShowcaseVenue baseline)
    {
        int baselinePickupCount = baseline.Stations
            .GetByKind(StationKind.Pickup)
            .Count;
        HashSet<GridPosition> occupiedStations =
            baseline.Stations.Stations
                .Select(station => station.Cell)
                .ToHashSet();
        int[] availableRows = venueCase.Rows
            .Where(row => !occupiedStations.Contains(
                new GridPosition(
                    row,
                    venueCase.StationColumn)))
            .ToArray();
        int maximumRightCount = Math.Min(
            venueCase.Rows.Count,
            availableRows.Length);
        int minimumRightCount = Math.Min(2, maximumRightCount);
        int balancedRightCount = Math.Min(
            maximumRightCount,
            baseline.Id == "gateway" || baseline.Id == "loop"
                ? 3
                : availableRows.Length);
        var variants = new List<LayoutVariant>
        {
            new(
                "one-sided",
                baseline,
                baselinePickupCount),
        };
        if (minimumRightCount > 0)
        {
            variants.Add(new(
                $"two-sided-{minimumRightCount}",
                CreateRightPickupVariant(
                    venueCase,
                    availableRows,
                    baseline,
                    minimumRightCount),
                baselinePickupCount + minimumRightCount));
        }
        if (balancedRightCount > minimumRightCount
            && balancedRightCount > 0)
        {
            variants.Add(new LayoutVariant(
                $"two-sided-{balancedRightCount}",
                CreateRightPickupVariant(
                    venueCase,
                    availableRows,
                    baseline,
                    balancedRightCount),
                baselinePickupCount + balancedRightCount));
        }

        return variants;
    }

    private static Result Run(LayoutVariant variant, int seed)
    {
        using SortingScenario scenario =
            ScenarioCompositionRoot.CreateSortingScenario(
                variant.Venue,
                RobotCount,
                SortingScenario.DefaultAccelerationMps2,
                SortingScenario.DefaultAngularSpeedDegPerSec,
                AlgorithmProfile.SortingApplicationDefault,
                initialPlacementOptions:
                    new InitialRobotPlacementOptions(
                        InitialRobotPlacementMode.StratifiedByWorkArea,
                        seed));

        int sameCellConflictCount = 0;
        var supervisor = new InvariantSupervisor();
        for (int tick = 0; tick < TickCount; tick++)
        {
            scenario.Step();
            FleetSnapshot fleet = scenario.CaptureRuntimeSnapshot(tick).Fleet;
            IReadOnlyList<InvariantViolation> violations =
                supervisor.Check(fleet);
            if (violations.Count > 0)
            {
                throw new InvalidOperationException(
                    $"{variant.Name}/{seed} 在 tick {fleet.TickCount} " +
                    $"违反不变量：{violations[0].Code}:{violations[0].Message}");
            }

            sameCellConflictCount += fleet.Robots
                .GroupBy(robot => robot.Cell)
                .Count(group => group.Count() > 1);
        }

        SortingRuntimeSnapshot snapshot =
            scenario.CaptureRuntimeSnapshot(TickCount);
        int completed = snapshot.Tasks.Count(task =>
            task.State == TaskState.Completed);
        int failed = snapshot.Tasks.Count(task =>
            task.State == TaskState.Failed);
        double[] cycles = snapshot.Tasks
            .Where(task =>
                task.State == TaskState.Completed &&
                task.CycleSeconds is not null)
            .Select(task => task.CycleSeconds!.Value)
            .Order()
            .ToArray();
        Assert.Equal(
            variant.ExpectedPickupCount,
            variant.Venue.Stations
                .GetByKind(StationKind.Pickup)
                .Count);
        return new Result(
            completed,
            failed,
            snapshot.RuntimeMetrics.WaitingRobotTicks,
            snapshot.RuntimeMetrics.TotalDrivingDistanceMeters,
            snapshot.RuntimeMetrics.MaximumReservedPathCells,
            snapshot.RuntimeMetrics.DeadlockRecoveryCount,
            Percentile(cycles, 0.50),
            Percentile(cycles, 0.95),
            snapshot.RuntimeMetrics.DeadlockRecoveryEpisodes
                .DurationP50Ticks ?? 0.0,
            snapshot.RuntimeMetrics.DeadlockRecoveryEpisodes
                .DurationP95Ticks ?? 0.0,
            snapshot.RuntimeMetrics.DeadlockRecoveryEpisodes
                .ReentryRatePercent ?? 0.0,
            sameCellConflictCount);
    }

    private static ShowcaseVenue CreateRightPickupVariant(
        VenueCase venueCase,
        IReadOnlyList<int> rows,
        ShowcaseVenue baseline,
        int count)
    {
        var pickups = new List<Station>(count);
        var queues = new Dictionary<
            string,
            IReadOnlyList<GridPosition>>(StringComparer.Ordinal);
        int firstPickupNumber = baseline.Stations
            .GetByKind(StationKind.Pickup)
            .Count + 1;
        for (int index = 0; index < count; index++)
        {
            string stationId = $"P{firstPickupNumber + index}";
            int row = rows[index];
            pickups.Add(Station.Create(
                stationId,
                StationKind.Pickup,
                new GridPosition(
                    row,
                    venueCase.StationColumn),
                dwellSeconds: 1.0,
                serviceCapacity: 3));
            queues[stationId] = new[]
            {
                new GridPosition(
                    row - 1,
                    venueCase.QueueColumn),
                new GridPosition(
                    row + 1,
                    venueCase.QueueColumn),
            };
        }

        return ShowcaseVenue.CreatePickupLayoutVariant(
            baseline,
            $"{baseline.Id}-right-{count}",
            $"{baseline.Name} · 左右上料 {count}",
            $"{baseline.Description} 右侧增加 {count} 个上料口。",
            pickups,
            queues);
    }

    private static double Percentile(
        IReadOnlyList<double> sortedValues,
        double percentile)
    {
        if (sortedValues.Count == 0)
        {
            return 0.0;
        }

        int index = (int)Math.Ceiling(
            percentile * sortedValues.Count) - 1;
        return sortedValues[Math.Clamp(
            index,
            0,
            sortedValues.Count - 1)];
    }

    private sealed record LayoutVariant(
        string Name,
        ShowcaseVenue Venue,
        int ExpectedPickupCount);

    private sealed record VenueCase(
        string Id,
        IReadOnlyList<int> Rows,
        int StationColumn,
        int QueueColumn);

    private readonly record struct Result(
        int Completed,
        int Failed,
        long WaitingRobotTicks,
        double DistanceMeters,
        int MaximumReservedPathCells,
        int DeadlockRecoveries,
        double CycleP50Seconds,
        double CycleP95Seconds,
        double RecoveryP50Ticks,
        double RecoveryP95Ticks,
        double RecoveryReentryRatePercent,
        int SameCellConflictCount);
}
