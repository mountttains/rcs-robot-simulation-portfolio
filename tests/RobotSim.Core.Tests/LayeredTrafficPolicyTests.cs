using RobotSim.Core.Algorithms;
using RobotSim.Core.Dispatch;
using RobotSim.Core.Map;
using RobotSim.Core.Pathfinding;
using RobotSim.Core.Simulation;
using RobotSim.Core.Sites;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Tests;

public sealed class LayeredTrafficPolicyTests
{
    [Fact]
    public void SortingCenterCandidate_IsStronglyConnected()
    {
        MapTrafficLayout layout =
            ShowcaseFixedLaneLayouts
                .CreateSortingCenterCandidate(
                    ShowcaseVenue.Default);

        IReadOnlyList<GridPosition> unreachable =
            layout.FindCellsOutsideStronglyConnectedComponent();

        Assert.True(
            unreachable.Count == 0,
            $"固定布局使 {unreachable.Count} 个可通行格无法双向往返：" +
            string.Join(
                " ",
                unreachable
                    .Take(20)
                    .Select(cell =>
                        $"({cell.Row},{cell.Column})")));
    }

    [Fact]
    public void SortingCenterColumnAlternatingV5_MatchesConfirmedDirections()
    {
        MapTrafficLayout layout =
            ShowcaseFixedLaneLayouts
                .CreateSortingCenterColumnAlternatingV5(
                    ShowcaseVenue.Default);

        for (int column = 0;
             column < ShowcaseVenue.Default.Map.Columns;
             column++)
        {
            GridPosition from = new(7, column);
            bool downAllowed = layout.IsTransitionAllowed(
                from, new GridPosition(8, column));
            bool upAllowed = layout.IsTransitionAllowed(
                from, new GridPosition(6, column));
            bool expectedFixed =
                column >= 3
                && ShowcaseVenue.Default.Map.IsWalkable(
                    new GridPosition(7, column))
                && ShowcaseVenue.Default.Map.IsWalkable(
                    new GridPosition(8, column));
            bool expectedDown = column % 2 == 1;
            Assert.True(
                (!expectedFixed || expectedDown) ==
                downAllowed,
                $"列{column}向下不符合规则。");
            Assert.True(
                (!expectedFixed || !expectedDown) ==
                upAllowed,
                $"列{column}向上不符合规则。");
        }
        Assert.Empty(
            layout.FindCellsOutsideStronglyConnectedComponent());
    }

    [Fact]
    public void WarehouseARingCandidate_IsStronglyConnected()
    {
        ShowcaseVenue warehouseA =
            ShowcaseVenue.Selectable.Single(venue =>
                string.Equals(
                    venue.Id,
                    "warehouse-a",
                    StringComparison.Ordinal));
        MapTrafficLayout layout =
            ShowcaseFixedLaneLayouts
                .CreateWarehouseARingCandidate(warehouseA);

        IReadOnlyList<GridPosition> unreachable =
            layout.FindCellsOutsideStronglyConnectedComponent();

        Assert.Empty(unreachable);
        Assert.Equal(4, layout.Lanes.Count);
        Assert.Equal(4, layout.Crossings.Count);
        GridPosition origin = warehouseA.StandbyCells[0];
        foreach (GridPosition service in warehouseA.Stations
                     .Stations
                     .Select(station =>
                         StationServiceCell.Resolve(
                             warehouseA.Map,
                             station))
                     .Distinct())
        {
            PathResult path = new AStarPathPlanner().Plan(
                new PathPlanningRequest(
                    warehouseA.Map,
                    origin,
                    service,
                    ForbiddenTransitions:
                        layout.ForbiddenTransitions));
            Assert.True(path.Success);
            Assert.True(
                layout.IsRouteAllowed(path.Cells!));
        }
        Station leftPickup =
            warehouseA.Stations.GetByKind(
                StationKind.Pickup)[0];
        IReadOnlyList<GridPosition> leftQueue =
            warehouseA.Stations.GetQueueCells(
                leftPickup.Id);
        Assert.Equal(2, leftQueue.Count);
        Assert.True(layout.IsTransitionAllowed(
            leftQueue[1],
            leftQueue[0]));
        Assert.True(layout.IsTransitionAllowed(
            leftQueue[0],
            StationServiceCell.Resolve(
                warehouseA.Map,
                leftPickup)));
        Station rightPickup =
            warehouseA.Stations.GetByKind(
                StationKind.Pickup)[3];
        IReadOnlyList<GridPosition> rightQueue =
            warehouseA.Stations.GetQueueCells(
                rightPickup.Id);
        Assert.Equal(2, rightQueue.Count);
        Assert.True(layout.IsTransitionAllowed(
            rightQueue[1],
            rightQueue[0]));
        Assert.True(layout.IsTransitionAllowed(
            rightQueue[0],
            StationServiceCell.Resolve(
                warehouseA.Map,
                rightPickup)));
    }

    [Fact]
    public void WarehouseBRingCandidate_IsStronglyConnected()
    {
        ShowcaseVenue warehouseB =
            ShowcaseVenue.Selectable.Single(venue =>
                string.Equals(
                    venue.Id,
                    "warehouse-b",
                    StringComparison.Ordinal));
        MapTrafficLayout layout =
            ShowcaseFixedLaneLayouts
                .CreateWarehouseBRingCandidate(warehouseB);

        Assert.Empty(
            layout.FindCellsOutsideStronglyConnectedComponent());
        GridPosition origin = warehouseB.StandbyCells[0];
        foreach (GridPosition service in warehouseB.Stations
                     .Stations
                     .Select(station =>
                         StationServiceCell.Resolve(
                             warehouseB.Map,
                             station))
                     .Distinct())
        {
            PathResult path = new AStarPathPlanner().Plan(
                new PathPlanningRequest(
                    warehouseB.Map,
                    origin,
                    service,
                    ForbiddenTransitions:
                        layout.ForbiddenTransitions));
            Assert.True(path.Success);
            Assert.True(layout.IsRouteAllowed(path.Cells!));
        }
        Station leftPickup =
            warehouseB.Stations.GetByKind(
                StationKind.Pickup)[0];
        IReadOnlyList<GridPosition> leftQueue =
            warehouseB.Stations.GetQueueCells(
                leftPickup.Id);
        Assert.True(layout.IsTransitionAllowed(
            leftQueue[1],
            leftQueue[0]));
        Assert.True(layout.IsTransitionAllowed(
            leftQueue[0],
            StationServiceCell.Resolve(
                warehouseB.Map,
                leftPickup)));
        Station rightPickup =
            warehouseB.Stations.GetByKind(
                StationKind.Pickup)[3];
        IReadOnlyList<GridPosition> rightQueue =
            warehouseB.Stations.GetQueueCells(
                rightPickup.Id);
        Assert.True(layout.IsTransitionAllowed(
            rightQueue[1],
            rightQueue[0]));
        Assert.True(layout.IsTransitionAllowed(
            rightQueue[0],
            StationServiceCell.Resolve(
                warehouseB.Map,
                rightPickup)));
    }

    [Fact]
    public void LeaseOuter_DelegatesFixedLaneRouteGuidance()
    {
        var layout = new MapTrafficLayout(
            new GridMap(5, 5, 1.0),
            new[]
            {
                new FixedTrafficLane(
                    "east-2",
                    FixedTrafficLaneAxis.Row,
                    coordinate: 2,
                    minimum: 0,
                    maximum: 4,
                    direction: 1),
            },
            Array.Empty<TrafficCrossingResource>());
        var fixedLane = new FixedLaneTrafficScheduler(
            new SequentialTrafficScheduler(),
            layout,
            reverseDirectionPenalty: 77);
        var lease = new PersistentTimeWindowTrafficScheduler(
            fixedLane,
            new TimeWindowLeaseOptions(
                HorizonCells: 2,
                ValidityTicks: 5));

        IReadOnlyDictionary<GridPosition, int> penalties =
            lease.CreatePathCellPenalties(
                new GridPosition(2, 4),
                new GridPosition(2, 0));

        Assert.Equal(77, penalties[new GridPosition(2, 2)]);
        Assert.Same(fixedLane, lease.InnerScheduler);
        Assert.Equal(
            fixedLane.AllocatesRoutes,
            lease.AllocatesRoutes);
    }

    [Fact]
    public void SortingScenario_LayersFixedLaneWindowAndLeaseWithoutDefaults()
    {
        MapTrafficLayout layout =
            ShowcaseFixedLaneLayouts
                .CreateSortingCenterCandidate(
                    ShowcaseVenue.Default);
        var fixedLane = new FixedLaneTrafficScheduler(
            new AcyclicTrafficScheduler(int.MaxValue),
            layout);
        FleetTuningOptions window =
            FleetTuningOptions.IntersectionAwareFallback with
            {
                SegmentReservationCells = 2,
                MaxReservationCells = 4,
            };
        using SortingScenario scenario =
            ScenarioCompositionRoot.CreateSortingScenario(
                ShowcaseVenue.Default,
                robotCount: 8,
                SortingScenario.DefaultAccelerationMps2,
                SortingScenario.DefaultAngularSpeedDegPerSec,
                AlgorithmProfile.SortingApplicationDefault,
                fleetTuning: window,
                trafficScheduler: fixedLane,
                scenarioTuning: new ScenarioTuningOptions(
                    EnableTimeWindowLease: true,
                    TimeWindowLease:
                        new TimeWindowLeaseOptions(
                            HorizonCells: 3,
                            ValidityTicks: 5,
                            SafetyBufferTicks: 1)));
        Assert.NotNull(scenario.TimeWindowLeaseScheduler);
        Assert.Same(
            fixedLane,
            scenario.TimeWindowLeaseScheduler!.InnerScheduler);
        Assert.Equal(
            2,
            scenario.Fleet.Tuning.SegmentReservationCells);
        Assert.Equal(
            4,
            scenario.Fleet.Tuning.MaxReservationCells);
        Assert.Equal(
            layout.LayoutFingerprint,
            scenario.Fleet.TrafficLayoutFingerprint);

        scenario.ConfigureAutoIssue(false);
        string pickup =
            scenario.Stations.GetByKind(StationKind.Pickup)[0].Id;
        string drop =
            scenario.Stations.GetByKind(StationKind.Drop)[0].Id;
        for (int index = 0; index < 8; index++)
        {
            scenario.Dispatcher.CreateTask(
                pickup,
                drop,
                0.0);
        }

        Dictionary<string, GridPosition> initialCells =
            scenario.Fleet.GetSnapshot().Robots.ToDictionary(
                robot => robot.RobotId,
                robot => robot.Cell,
                StringComparer.Ordinal);
        int maximumHeldCells = 0;
        bool sawLease = false;
        for (int tick = 0; tick < 400; tick++)
        {
            scenario.Step();
            FleetSnapshot snapshot = scenario.Fleet.GetSnapshot();
            Assert.Equal(
                snapshot.Robots.Count,
                snapshot.Robots
                    .Select(robot => robot.Cell)
                    .Distinct()
                    .Count());
            maximumHeldCells = Math.Max(
                maximumHeldCells,
                snapshot.Robots
                    .Select(robot =>
                        robot.ReservedPath?.Count ?? 0)
                    .DefaultIfEmpty(0)
                    .Max());
            sawLease |=
                scenario.TimeWindowLeaseScheduler.LeaseTable
                    .CaptureLeases().Count > 0;
        }

        Assert.True(maximumHeldCells > 0);
        Assert.InRange(maximumHeldCells, 1, 4);
        Assert.True(sawLease);
        Assert.Contains(
            scenario.Fleet.GetSnapshot().Robots,
            robot => robot.Cell != initialCells[robot.RobotId]);
        SortingRuntimeSnapshot runtime =
            scenario.CaptureRuntimeSnapshot(version: 1);
        Assert.Equal(
            layout.LayoutFingerprint,
            runtime.ExecutionProfile
                .TrafficLayoutFingerprint);
    }
}
