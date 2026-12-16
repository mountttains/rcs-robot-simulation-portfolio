using RobotSim.Core.Algorithms;
using RobotSim.Core.Dispatch;
using RobotSim.Core.Map;
using RobotSim.Core.Simulation;
using RobotSim.Core.Sites;

namespace RobotSim.Core.Tests;

public class InitialRobotPlacementTests
{
    private const int RobotCount = 20;

    [Fact]
    public void PlacementOptions_RequireSeedOnlyForStratifiedMode()
    {
        Assert.Throws<ArgumentException>(() =>
            new InitialRobotPlacementOptions(
                InitialRobotPlacementMode.NearStandby,
                seed: 1));
        Assert.Throws<ArgumentException>(() =>
            new InitialRobotPlacementOptions(
                InitialRobotPlacementMode.StratifiedByWorkArea));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new InitialRobotPlacementOptions(
                (InitialRobotPlacementMode)999,
                seed: 1));
    }

    [Fact]
    public void StratifiedPlacement_UsesDistinctWalkableNonStationCells()
    {
        ShowcaseVenue venue = ShowcaseVenue.FindByIdOrFirst(
            "sorting-center");
        using SortingScenario scenario = CreateScenario(
            venue,
            InitialRobotPlacementOptions.StratifiedByWorkArea);

        GridPosition[] cells = scenario
            .CaptureRuntimeSnapshot(1)
            .Fleet
            .Robots
            .Select(robot => robot.Cell)
            .ToArray();
        HashSet<GridPosition> reserved = venue.Stations.Stations
            .Select(station =>
                StationServiceCell.Resolve(venue.Map, station))
            .Concat(venue.Stations.Stations.SelectMany(station =>
                venue.Stations.GetQueueCells(station.Id)))
            .ToHashSet();

        Assert.Equal(RobotCount, cells.Distinct().Count());
        Assert.All(cells, cell => Assert.True(venue.Map.IsWalkable(cell)));
        Assert.All(cells, cell => Assert.DoesNotContain(cell, reserved));
        Assert.True(
            cells.Count(cell => cell.Row <= 8) >= 5,
            "分层投放应覆盖上方工作带。");
        Assert.True(
            cells.Count(cell => cell.Row >= 20) >= 5,
            "分层投放应覆盖下方工作带。");
    }

    [Fact]
    public void SamePlacementSeed_ProducesIdenticalRobotCells()
    {
        ShowcaseVenue venue = ShowcaseVenue.FindByIdOrFirst(
            "sorting-center");
        var options = new InitialRobotPlacementOptions(
            InitialRobotPlacementMode.StratifiedByWorkArea,
            seed: 12345);

        using SortingScenario first = CreateScenario(venue, options);
        using SortingScenario second = CreateScenario(venue, options);

        Assert.Equal(
            RobotCells(first),
            RobotCells(second));
    }

    [Fact]
    public void DifferentPlacementSeeds_ProduceDifferentRobotCells()
    {
        ShowcaseVenue venue = ShowcaseVenue.FindByIdOrFirst(
            "sorting-center");
        using SortingScenario first = CreateScenario(
            venue,
            new InitialRobotPlacementOptions(
                InitialRobotPlacementMode.StratifiedByWorkArea,
                seed: 12345));
        using SortingScenario second = CreateScenario(
            venue,
            new InitialRobotPlacementOptions(
                InitialRobotPlacementMode.StratifiedByWorkArea,
                seed: 67890));

        Assert.NotEqual(RobotCells(first), RobotCells(second));
    }

    [Fact]
    public void NearStandbyPlacement_PreservesLegacyStandbySlotOrder()
    {
        ShowcaseVenue venue = ShowcaseVenue.FindByIdOrFirst(
            "sorting-center");
        using SortingScenario scenario = CreateScenario(
            venue,
            InitialRobotPlacementOptions.NearStandby);

        GridPosition[] cells = RobotCells(scenario);
        Assert.Equal(
            venue.StandbyCells.Take(4),
            cells.Take(4));
    }

    [Fact]
    public void ScenarioSnapshot_RecordsInitialPlacementConfiguration()
    {
        ShowcaseVenue venue = ShowcaseVenue.FindByIdOrFirst(
            "sorting-center");
        var options = new InitialRobotPlacementOptions(
            InitialRobotPlacementMode.StratifiedByWorkArea,
            seed: 24680);

        using SortingScenario scenario = CreateScenario(venue, options);
        SortingRuntimeSnapshot snapshot =
            scenario.CaptureRuntimeSnapshot(1);

        Assert.Equal(
            nameof(InitialRobotPlacementMode.StratifiedByWorkArea),
            snapshot.ExecutionProfile.Task.InitialRobotPlacementPolicy);
        Assert.Equal(
            24680,
            snapshot.ExecutionProfile.Task.InitialRobotPlacementSeed);
    }

    [Fact]
    public void StratifiedPlacement_SupportsEveryBuiltInVenue()
    {
        foreach (ShowcaseVenue venue in ShowcaseVenue.All)
        {
            using SortingScenario scenario = CreateScenario(
                venue,
                InitialRobotPlacementOptions.StratifiedByWorkArea);
            GridPosition[] cells = RobotCells(scenario);
            HashSet<GridPosition> reserved = venue.Stations.Stations
                .Select(station =>
                    StationServiceCell.Resolve(venue.Map, station))
                .Concat(venue.Stations.Stations.SelectMany(station =>
                    venue.Stations.GetQueueCells(station.Id)))
                .ToHashSet();

            Assert.Equal(
                RobotCount,
                cells.Distinct().Count());
            Assert.All(
                cells,
                cell =>
                {
                    Assert.True(venue.Map.IsWalkable(cell));
                    Assert.DoesNotContain(cell, reserved);
                });
        }
    }

    [Fact]
    public void StratifiedPlacement_DoesNotUseDisconnectedWalkableIsland()
    {
        var obstacles = Enumerable.Range(0, 10)
            .Select(row => new GridPosition(row, 5))
            .ToArray();
        var map = new GridMap(10, 10, 0.55, obstacles);
        var stations = new StationMap(new[]
        {
            Station.Create(
                "P1",
                StationKind.Pickup,
                new GridPosition(2, 1)),
            Station.Create(
                "D1",
                StationKind.Drop,
                new GridPosition(2, 3)),
            Station.Create(
                "C1",
                StationKind.Charging,
                new GridPosition(1, 1)),
        });
        ShowcaseVenue venue = ShowcaseVenue.CreateLoaded(
            "disconnected",
            "断连测试",
            map,
            stations,
            ZoneMap.Empty);
        using SortingScenario scenario =
            ScenarioCompositionRoot.CreateSortingScenario(
                venue,
                5,
                2.0,
                90.0,
                AlgorithmProfile.Default,
                initialPlacementOptions:
                    InitialRobotPlacementOptions.StratifiedByWorkArea);

        GridPosition[] cells = RobotCells(scenario);
        Assert.All(cells, cell => Assert.True(cell.Column < 5));
    }

    private static SortingScenario CreateScenario(
        ShowcaseVenue venue,
        InitialRobotPlacementOptions options) =>
        ScenarioCompositionRoot.CreateSortingScenario(
            venue,
            RobotCount,
            2.0,
            90.0,
            AlgorithmProfile.Default,
            initialPlacementOptions: options);

    [Fact]
    public void AutomaticFixedLane_RequiresAcyclicProfileButExplicitMismatchStillRejected()
    {
        ShowcaseVenue venue = ShowcaseVenue.Default;
        using SortingScenario generic =
            ScenarioCompositionRoot.CreateSortingScenario(
                venue,
                RobotCount,
                2.0,
                90.0,
                AlgorithmProfile.Default,
                initialPlacementOptions:
                    InitialRobotPlacementOptions.StratifiedByWorkArea);
        using SortingScenario production =
            ScenarioCompositionRoot.CreateSortingScenario(
                venue,
                RobotCount,
                2.0,
                90.0,
                AlgorithmProfile.SortingApplicationDefault,
                initialPlacementOptions:
                    InitialRobotPlacementOptions.StratifiedByWorkArea);

        Assert.Null(generic.FixedLaneExemptionScheduler);
        Assert.NotNull(production.FixedLaneExemptionScheduler);
        Assert.Throws<InvalidOperationException>(() =>
            ScenarioCompositionRoot.CreateSortingScenario(
                venue,
                RobotCount,
                2.0,
                90.0,
                AlgorithmProfile.Default,
                initialPlacementOptions:
                    InitialRobotPlacementOptions.StratifiedByWorkArea,
                scenarioTuning: new ScenarioTuningOptions(
                    EnableFixedLaneTraffic: true)));
    }

    private static GridPosition[] RobotCells(
        SortingScenario scenario) =>
        scenario.CaptureRuntimeSnapshot(1)
            .Fleet
            .Robots
            .Select(robot => robot.Cell)
            .ToArray();
}
