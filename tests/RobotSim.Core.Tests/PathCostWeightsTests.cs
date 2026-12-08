using RobotSim.Core.Map;
using RobotSim.Core.Pathfinding;

namespace RobotSim.Core.Tests;

public class PathCostWeightsTests
{
    [Fact]
    public void DefaultWeights_PreserveExistingObjectiveCost()
    {
        var map = new GridMap(10, 10, 0.55);
        var request = new PathPlanningRequest(
            map,
            new GridPosition(5, 5),
            new GridPosition(5, 9),
            InitialHeadingRadians: Math.PI);

        PathResult implicitDefault = AStarPathfinder.FindPath(request);
        PathResult explicitDefault = AStarPathfinder.FindPath(
            request with
            {
                CostWeights = PathCostModel.PathCostWeights.Default,
            });

        Assert.True(implicitDefault.Success);
        Assert.Equal(implicitDefault.Cells, explicitDefault.Cells);
        Assert.Equal(
            implicitDefault.ObjectiveCost,
            explicitDefault.ObjectiveCost);
    }

    [Fact]
    public void StepOnlyWeights_RemoveTurnAndEdgeContributionsForBothAlgorithms()
    {
        var map = new GridMap(10, 10, 0.55);
        var request = new PathPlanningRequest(
            map,
            new GridPosition(5, 5),
            new GridPosition(5, 9),
            InitialHeadingRadians: Math.PI,
            CostWeights: new PathCostModel.PathCostWeights(
                TurnWeight: 0,
                EdgeWeight: 0));

        PathResult aStar = AStarPathfinder.FindPath(request);
        PathResult dijkstra = DijkstraPathfinder.FindPath(request);

        Assert.True(aStar.Success);
        Assert.Equal(aStar.Cost, dijkstra.Cost);
        Assert.Equal(aStar.ObjectiveCost, dijkstra.ObjectiveCost);
        Assert.Equal(
            aStar.Cost * PathCostModel.StepWeight,
            aStar.ObjectiveCost);
    }

    [Fact]
    public void NegativeWeights_AreRejectedBeforeSearch()
    {
        var map = new GridMap(10, 10, 0.55);
        var request = new PathPlanningRequest(
            map,
            new GridPosition(1, 1),
            new GridPosition(8, 8),
            CostWeights: new PathCostModel.PathCostWeights(
                TurnWeight: -1));

        Assert.Throws<ArgumentOutOfRangeException>(
            () => AStarPathfinder.FindPath(request));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => DijkstraPathfinder.FindPath(request));
    }

    [Fact]
    public void EvaluatePathCost_MatchesPlannerObjectiveWithPenalties()
    {
        var map = new GridMap(10, 10, 0.55);
        var request = new PathPlanningRequest(
            map,
            new GridPosition(5, 5),
            new GridPosition(5, 9),
            InitialHeadingRadians: Math.PI,
            CellPenalties: new Dictionary<GridPosition, int>
            {
                [new GridPosition(5, 7)] = 12_345,
            });

        PathResult result = AStarPathfinder.FindPath(request);

        Assert.True(result.Success);
        Assert.Equal(
            result.ObjectiveCost,
            PathCostModel.EvaluatePathCost(request, result.Cells));
    }

    [Fact]
    public void EvaluatePathCost_RejectsPathWithMismatchedEndpoints()
    {
        var map = new GridMap(10, 10, 0.55);
        var request = new PathPlanningRequest(
            map,
            new GridPosition(5, 5),
            new GridPosition(5, 9));

        Assert.Throws<ArgumentException>(() =>
            PathCostModel.EvaluatePathCost(
                request,
                new[]
                {
                    new GridPosition(5, 5),
                    new GridPosition(5, 6),
                }));
    }
}
