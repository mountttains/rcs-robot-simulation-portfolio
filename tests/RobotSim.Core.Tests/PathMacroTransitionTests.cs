using RobotSim.Core.Map;
using RobotSim.Core.Pathfinding;

namespace RobotSim.Core.Tests;

public sealed class PathMacroTransitionTests
{
    [Fact]
    public void AStarAndDijkstra_UseMacroAndPreserveFullCost()
    {
        var map = new GridMap(
            6,
            6,
            1.0,
            new[]
            {
                new GridPosition(1, 0),
            });
        var start = new GridPosition(0, 0);
        var goal = new GridPosition(4, 4);
        var macro = new PathMacroTransition(
            start,
            new GridPosition(0, 3),
            new[]
            {
                new GridPosition(0, 0),
                new GridPosition(0, 1),
                new GridPosition(0, 2),
                new GridPosition(0, 3),
            });
        var forbidden =
            new HashSet<(GridPosition From, GridPosition To)>
            {
                (new GridPosition(0, 0), new GridPosition(0, 1)),
                (new GridPosition(0, 1), new GridPosition(0, 2)),
                (new GridPosition(0, 2), new GridPosition(0, 3)),
            };
        var request = new PathPlanningRequest(
            map,
            start,
            goal,
            CellPenalties:
                new Dictionary<GridPosition, int>
                {
                    [new GridPosition(0, 2)] = 100_000,
                },
            ForbiddenTransitions: forbidden,
            MacroTransitions:
                new Dictionary<
                    GridPosition,
                    IReadOnlyList<PathMacroTransition>>
                {
                    [start] = new[] { macro },
                });

        PathResult astar = AStarPathfinder.FindPath(request);
        PathResult dijkstra = DijkstraPathfinder.FindPath(request);

        Assert.True(astar.Success);
        Assert.True(dijkstra.Success);
        Assert.Equal(astar.Cells, dijkstra.Cells);
        Assert.Equal(astar.ObjectiveCost, dijkstra.ObjectiveCost);
        Assert.Contains(
            new GridPosition(0, 2),
            astar.Cells);
        Assert.Equal(
            PathCostModel.EvaluatePathCost(
                request with { ForbiddenTransitions = null },
                astar.Cells),
            astar.ObjectiveCost);
    }

    [Fact]
    public void Macro_DoesNotCrossHardBlockedCell()
    {
        var map = new GridMap(6, 6, 1.0);
        var start = new GridPosition(0, 0);
        var goal = new GridPosition(4, 4);
        var macro = new PathMacroTransition(
            start,
            new GridPosition(0, 3),
            new[]
            {
                new GridPosition(0, 0),
                new GridPosition(0, 1),
                new GridPosition(0, 2),
                new GridPosition(0, 3),
            });
        var request = new PathPlanningRequest(
            map,
            start,
            goal,
            BlockedCells:
                new HashSet<GridPosition>
                {
                    new GridPosition(0, 1),
                },
            MacroTransitions:
                new Dictionary<
                    GridPosition,
                    IReadOnlyList<PathMacroTransition>>
                {
                    [start] = new[] { macro },
                });

        PathResult result = AStarPathfinder.FindPath(request);

        Assert.True(result.Success);
        Assert.DoesNotContain(
            new GridPosition(0, 1),
            result.Cells);
    }

    [Fact]
    public void CacheKey_SeparatesRequestsWithAndWithoutMacros()
    {
        var map = new GridMap(6, 6, 1.0);
        var start = new GridPosition(0, 0);
        var goal = new GridPosition(4, 4);
        var request = new PathPlanningRequest(
            map,
            start,
            goal);
        var macro = new PathMacroTransition(
            start,
            new GridPosition(0, 2),
            new[]
            {
                new GridPosition(0, 0),
                new GridPosition(0, 1),
                new GridPosition(0, 2),
            });

        RoutePlanningCacheKey plainKey =
            RoutePlanningCacheKey.Create(
                "AStar",
                "map",
                PathSmoothingMode.ObjectiveOnly,
                trafficRevision: 1,
                planRevision: 1,
                request);
        RoutePlanningCacheKey macroKey =
            RoutePlanningCacheKey.Create(
                "AStar",
                "map",
                PathSmoothingMode.ObjectiveOnly,
                trafficRevision: 1,
                planRevision: 1,
                request with
                {
                    MacroTransitions =
                        new Dictionary<
                            GridPosition,
                            IReadOnlyList<PathMacroTransition>>
                        {
                            [start] = new[] { macro },
                        },
                });

        Assert.NotEqual(plainKey, macroKey);
    }
}
