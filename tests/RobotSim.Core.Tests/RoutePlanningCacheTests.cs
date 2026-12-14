using RobotSim.Core.Map;
using RobotSim.Core.Pathfinding;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Tests;

public sealed class RoutePlanningCacheTests
{
    private const double StepSeconds = 0.05;

    [Fact]
    public void CompletePlanningContext_ReusesRouteWithoutCountingComputeTime()
    {
        var map = new GridMap(30, 30, 0.55);
        GridPosition start = new(5, 5);
        GridPosition goal = new(5, 15);
        var request = new PathPlanningRequest(map, start, goal);
        var key = RoutePlanningCacheKey.Create(
            "AStar",
            GridMapFingerprint.Compute(map),
            PathSmoothingMode.ObjectiveOnly,
            trafficRevision: 3,
            planRevision: 7,
            request);
        var cache = new RoutePlanningCache(4);
        PathResult original = AStarPathfinder.FindPath(request);

        cache.Set(key, original);

        Assert.True(cache.TryGet(key, out PathResult cached));
        Assert.Equal(original.Cells, cached.Cells);
        Assert.Equal(original.ObjectiveCost, cached.ObjectiveCost);
        Assert.Equal(0.0, cached.ElapsedMs);
    }

    [Fact]
    public void Capacity_EvictsLeastRecentlyUsedEntry()
    {
        var map = new GridMap(10, 10, 0.55);
        var cache = new RoutePlanningCache(2);
        PathPlanningRequest firstRequest =
            new(map, new GridPosition(1, 1), new GridPosition(1, 3));
        PathPlanningRequest secondRequest =
            new(map, new GridPosition(1, 1), new GridPosition(1, 4));
        PathPlanningRequest thirdRequest =
            new(map, new GridPosition(1, 1), new GridPosition(1, 5));
        RoutePlanningCacheKey Key(PathPlanningRequest request) =>
            RoutePlanningCacheKey.Create(
                "AStar",
                GridMapFingerprint.Compute(map),
                PathSmoothingMode.Off,
                0,
                0,
                request);
        RoutePlanningCacheKey firstKey = Key(firstRequest);
        RoutePlanningCacheKey secondKey = Key(secondRequest);
        RoutePlanningCacheKey thirdKey = Key(thirdRequest);
        cache.Set(firstKey, AStarPathfinder.FindPath(firstRequest));
        cache.Set(secondKey, AStarPathfinder.FindPath(secondRequest));

        Assert.True(cache.TryGet(firstKey, out _));
        cache.Set(thirdKey, AStarPathfinder.FindPath(thirdRequest));

        Assert.False(cache.TryGet(secondKey, out _));
        Assert.True(cache.TryGet(firstKey, out _));
        Assert.True(cache.TryGet(thirdKey, out _));
    }

    [Fact]
    public void TrafficOrPlanRevisionChange_InvalidatesAllEntries()
    {
        var map = new GridMap(10, 10, 0.55);
        var request = new PathPlanningRequest(
            map,
            new GridPosition(1, 1),
            new GridPosition(1, 3));
        var cache = new RoutePlanningCache(4);
        RoutePlanningCacheKey key = RoutePlanningCacheKey.Create(
            "AStar",
            GridMapFingerprint.Compute(map),
            PathSmoothingMode.Off,
            1,
            4,
            request);
        cache.Set(key, AStarPathfinder.FindPath(request));
        Assert.Equal(0, cache.InvalidateIfVersionChanged(1, 4));

        Assert.Equal(1, cache.InvalidateIfVersionChanged(2, 4));
        Assert.Equal(0, cache.Count);
        Assert.False(cache.TryGet(key, out _));

        cache.Set(key with { TrafficRevision = 2 }, AStarPathfinder.FindPath(request));
        Assert.Equal(1, cache.InvalidateIfVersionChanged(2, 5));
        Assert.Equal(0, cache.Count);
    }

    [Fact]
    public void Fleet_ReusesStableEstimateAndManualStopInvalidates()
    {
        var map = new GridMap(30, 30, 0.55);
        var planner = new CountingPlanner(new AStarPathPlanner());
        FleetTuningOptions tuning =
            FleetTuningOptions.IntersectionAwareFallback with
            {
                EnableRoutePlanningCache = true,
                RoutePlanningCacheCapacity = 16,
            };
        var fleet = new FleetSimulation(
            map,
            new IntersectionMap(map),
            StepSeconds,
            tuning,
            pathPlanner: planner);
        WorldPosition start = map.GetCellCenter(new GridPosition(10, 10));
        fleet.AddRobot(
            new AgvRobot(
                "R01",
                new Pose2D(start.XMeters, start.YMeters, 0.0),
                3.0,
                6.0,
                360.0));
        GridPosition goal = new(20, 20);

        double first = fleet.EstimateTrafficAwareTravelSeconds("R01", goal);
        double second = fleet.EstimateTrafficAwareTravelSeconds("R01", goal);
        FleetRuntimeMetrics cachedMetrics = fleet.GetRuntimeMetrics();

        Assert.True(double.IsFinite(first));
        Assert.Equal(first, second);
        Assert.Equal(1, planner.InvocationCount);
        Assert.Equal(1, cachedMetrics.PathPlannerInvocationCount);
        Assert.Equal(1, cachedMetrics.PathCacheMissCount);
        Assert.Equal(1, cachedMetrics.PathCacheHitCount);

        fleet.StopRobot("R01");
        _ = fleet.EstimateTrafficAwareTravelSeconds("R01", goal);
        FleetRuntimeMetrics invalidatedMetrics = fleet.GetRuntimeMetrics();

        Assert.Equal(2, planner.InvocationCount);
        Assert.True(invalidatedMetrics.PathCacheInvalidatedEntryCount >= 1);
    }

    private sealed class CountingPlanner(IPathPlanner inner) : IPathPlanner
    {
        public string AlgorithmId => inner.AlgorithmId;

        public int InvocationCount { get; private set; }

        public PathResult Plan(PathPlanningRequest request)
        {
            InvocationCount++;
            return inner.Plan(request);
        }
    }
}
