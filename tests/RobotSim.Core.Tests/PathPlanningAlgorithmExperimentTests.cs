using RobotSim.Core.Map;
using RobotSim.Core.Pathfinding;

namespace RobotSim.Core.Tests;

/// <summary>EXP-0002 / EXP-0003 的可重复探针；结果不自动支持 ADR 升级。</summary>
public class PathPlanningAlgorithmExperimentTests
{
    [Fact]
    public void FixedAndScaledScenarios_RecordComparablePlanningEvidence()
    {
        foreach ((string name, GridMap map, GridPosition start, GridPosition goal)
                 in PathfindingTestMaps.CreateAll())
        {
            RecordScenario(name, map, start, goal, repetitions: 100);
        }

        int[] sizes = { 10, 20, 30 };
        double[] densities = { 0.0, 0.15, 0.30 };
        foreach (int size in sizes)
        {
            foreach (double density in densities)
            {
                int seed = (size * 1000) + (int)(density * 100);
                GridMap map = CreateSeededMap(size, density, seed);
                RecordScenario(
                    $"size={size} density={density:0.00} seed={seed}",
                    map,
                    new GridPosition(0, 0),
                    new GridPosition(size - 1, size - 1),
                    repetitions: 30);
            }
        }
    }

    private static void RecordScenario(
        string name,
        GridMap map,
        GridPosition start,
        GridPosition goal,
        int repetitions)
    {
        PathComparison comparison = Pathfinder.Compare(map, start, goal);
        Assert.Equal(comparison.Dijkstra.Success, comparison.AStar.Success);
        if (!comparison.Dijkstra.Success)
        {
            Assert.Equal(comparison.Dijkstra.FailureReason, comparison.AStar.FailureReason);
            Console.WriteLine(
                $"[PATH-EXP] scenario={name} success=false reason={comparison.AStar.FailureReason}");
            return;
        }

        Assert.Equal(comparison.Dijkstra.Cost, comparison.AStar.Cost);
        AssertValidPath(map, start, goal, comparison.Dijkstra);
        AssertValidPath(map, start, goal, comparison.AStar);

        double dijkstraP50 = MedianElapsed(
            map,
            start,
            goal,
            PathfindingAlgorithm.Dijkstra,
            repetitions);
        double aStarP50 = MedianElapsed(
            map,
            start,
            goal,
            PathfindingAlgorithm.AStar,
            repetitions);
        Console.WriteLine(
            $"[PATH-EXP] scenario={name} cost={comparison.AStar.Cost} " +
            $"turns={comparison.AStar.TurnCount} " +
            $"expandedDijkstra={comparison.Dijkstra.ExpandedNodes} " +
            $"expandedAStar={comparison.AStar.ExpandedNodes} " +
            $"p50DijkstraMs={dijkstraP50:0.0000} p50AStarMs={aStarP50:0.0000}");
    }

    private static double MedianElapsed(
        GridMap map,
        GridPosition start,
        GridPosition goal,
        PathfindingAlgorithm algorithm,
        int repetitions)
    {
        for (int i = 0; i < 5; i++)
        {
            _ = Pathfinder.FindPath(map, start, goal, algorithm);
        }

        double[] samples = new double[repetitions];
        for (int i = 0; i < repetitions; i++)
        {
            samples[i] = Pathfinder.FindPath(map, start, goal, algorithm).ElapsedMs;
        }

        Array.Sort(samples);
        return samples[samples.Length / 2];
    }

    private static void AssertValidPath(
        GridMap map,
        GridPosition start,
        GridPosition goal,
        PathResult result)
    {
        Assert.True(result.Success);
        Assert.Equal(start, result.Cells[0]);
        Assert.Equal(goal, result.Cells[^1]);
        for (int i = 1; i < result.Cells.Count; i++)
        {
            GridPosition previous = result.Cells[i - 1];
            GridPosition current = result.Cells[i];
            Assert.Equal(
                1,
                Math.Abs(previous.Row - current.Row)
                + Math.Abs(previous.Column - current.Column));
            Assert.False(map.IsObstacle(current));
        }
    }

    private static GridMap CreateSeededMap(
        int size,
        double density,
        int seed)
    {
        var random = new Random(seed);
        var obstacles = new List<GridPosition>();
        var start = new GridPosition(0, 0);
        var goal = new GridPosition(size - 1, size - 1);
        foreach (GridPosition cell in AllCells(size))
        {
            if (cell == start || cell == goal || random.NextDouble() >= density)
            {
                continue;
            }

            obstacles.Add(cell);
        }

        return new GridMap(size, size, 0.55, obstacles);
    }

    private static IEnumerable<GridPosition> AllCells(int size)
    {
        for (int row = 0; row < size; row++)
        {
            for (int column = 0; column < size; column++)
            {
                yield return new GridPosition(row, column);
            }
        }
    }
}
