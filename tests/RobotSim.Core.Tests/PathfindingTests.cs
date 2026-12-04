using RobotSim.Core.Map;
using RobotSim.Core.Pathfinding;

namespace RobotSim.Core.Tests;

/// <summary>
/// 课题 5 寻路验收。判据来自设计方案 6.4 节：
/// 同一图同起终点下两种算法代价一致；路径四邻接且不经过障碍。
/// </summary>
public sealed class PathfindingTests
{
    /// <summary>断言路径的相邻两格曼哈顿距离恒为 1，且首尾与请求一致。</summary>
    private static void AssertPathIsContiguous(GridPosition start, GridPosition goal, PathResult result)
    {
        Assert.True(result.Success, "期望规划成功，实际失败：" + result);
        Assert.True(result.Cells.Count >= 2 || start == goal, "成功路径至少包含起点与终点两格。");
        Assert.Equal(start, result.Cells[0]);
        Assert.Equal(goal, result.Cells[^1]);

        for (int i = 1; i < result.Cells.Count; i++)
        {
            GridPosition previous = result.Cells[i - 1];
            GridPosition current = result.Cells[i];
            int distance = Math.Abs(previous.Row - current.Row) + Math.Abs(previous.Column - current.Column);

            // 四邻接：不允许对角跳步，否则会切过障碍角点。
            Assert.Equal(1, distance);
        }
    }

    /// <summary>断言路径上没有任何障碍格。</summary>
    private static void AssertPathAvoidsObstacles(GridMap map, PathResult result)
    {
        foreach (GridPosition cell in result.Cells)
        {
            Assert.False(map.IsObstacle(cell), $"路径经过障碍格 {cell}。");
        }
    }

    // ---------------------------------------------------------------- 基本正确性

    [Fact]
    public void 空旷地图上两种算法都能找到最短路()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        var start = new GridPosition(2, 3);
        var goal = new GridPosition(25, 27);

        foreach (PathfindingAlgorithm algorithm in Enum.GetValues<PathfindingAlgorithm>())
        {
            PathResult result = Pathfinder.FindPath(map, start, goal, algorithm);

            AssertPathIsContiguous(start, goal, result);
            Assert.Equal(PathfindingTestMaps.RowAndColumnDistance(start, goal), result.Cost);
        }
    }

    [Fact]
    public void 起点等于终点返回单节点路径()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        var cell = new GridPosition(10, 10);

        foreach (PathfindingAlgorithm algorithm in Enum.GetValues<PathfindingAlgorithm>())
        {
            PathResult result = Pathfinder.FindPath(map, cell, cell, algorithm);

            Assert.True(result.Success);
            Assert.Single(result.Cells);
            Assert.Equal(0, result.Cost);
        }
    }

    [Fact]
    public void 必须绕行墙体缺口()
    {
        GridMap map = PathfindingTestMaps.CreateWallWithGap();
        var start = new GridPosition(5, 15);
        var goal = new GridPosition(25, 15);

        foreach (PathfindingAlgorithm algorithm in Enum.GetValues<PathfindingAlgorithm>())
        {
            PathResult result = Pathfinder.FindPath(map, start, goal, algorithm);

            AssertPathIsContiguous(start, goal, result);
            AssertPathAvoidsObstacles(map, result);

            // 墙在第 15 行、缺口在第 9 列。直线距离为 20 步，绕到缺口必然更长。
            Assert.True(result.Cost > PathfindingTestMaps.RowAndColumnDistance(start, goal));

            // 路径必须真的穿过缺口格。
            Assert.Contains(new GridPosition(15, 9), result.Cells);
        }
    }

    [Fact]
    public void 不可达时返回Unreachable而不是抛异常()
    {
        // 用整列墙把地图彻底隔断，不留缺口。
        var obstacles = new List<GridPosition>();
        for (int row = 0; row < PathfindingTestMaps.Rows; row++)
        {
            obstacles.Add(new GridPosition(row, 15));
        }

        var map = new GridMap(
            PathfindingTestMaps.Rows,
            PathfindingTestMaps.Columns,
            PathfindingTestMaps.CellSizeMeters,
            obstacles);

        var start = new GridPosition(5, 5);
        var goal = new GridPosition(5, 25);

        foreach (PathfindingAlgorithm algorithm in Enum.GetValues<PathfindingAlgorithm>())
        {
            PathResult result = Pathfinder.FindPath(map, start, goal, algorithm);

            Assert.False(result.Success);
            Assert.Equal(PathFailureReason.Unreachable, result.FailureReason);
            Assert.Empty(result.Cells);
        }
    }

    [Fact]
    public void 端点越界与端点在障碍上分别给出不同失败原因()
    {
        GridMap map = PathfindingTestMaps.CreateWallWithGap();

        PathResult outOfBounds = Pathfinder.FindPath(map, new GridPosition(-1, 5), new GridPosition(5, 5));
        Assert.False(outOfBounds.Success);
        Assert.Equal(PathFailureReason.OutOfBounds, outOfBounds.FailureReason);

        PathResult onObstacle = Pathfinder.FindPath(map, new GridPosition(5, 5), new GridPosition(15, 3));
        Assert.False(onObstacle.Success);
        Assert.Equal(PathFailureReason.EndpointBlocked, onObstacle.FailureReason);
    }

    // ---------------------------------------------------------------- 课题 5 核心判据

    [Fact]
    public void 三张固定地图上两算法代价一致()
    {
        foreach ((string name, GridMap map, GridPosition start, GridPosition goal) in PathfindingTestMaps.CreateAll())
        {
            PathComparison comparison = Pathfinder.Compare(map, start, goal);

            // 判据只要求代价相等。路径本身可能不止一条最短路，不比路径序列。
            Assert.True(
                comparison.CostMatches,
                $"地图「{name}」上两算法代价不一致：Dijkstra={comparison.Dijkstra.Cost}，A*={comparison.AStar.Cost}。");

            Assert.True(comparison.Dijkstra.Success, $"地图「{name}」Dijkstra 应当成功：{comparison.Dijkstra}");
            Assert.True(comparison.AStar.Success, $"地图「{name}」A* 应当成功：{comparison.AStar}");
        }
    }

    [Fact]
    public void 三张固定地图上两算法路径都合法()
    {
        foreach ((string name, GridMap map, GridPosition start, GridPosition goal) in PathfindingTestMaps.CreateAll())
        {
            foreach (PathfindingAlgorithm algorithm in Enum.GetValues<PathfindingAlgorithm>())
            {
                PathResult result = Pathfinder.FindPath(map, start, goal, algorithm);

                Assert.True(result.Success, $"地图「{name}」{algorithm} 应当成功：{result}");
                AssertPathIsContiguous(start, goal, result);
                AssertPathAvoidsObstacles(map, result);
            }
        }
    }

    [Fact]
    public void A星在限制型地图上扩展节点不多于Dijkstra()
    {
        // 只在「必须绕行」的两张图上比对：那里的启发函数才有明确收益。
        // 空旷地图不纳入此断言——小图上常数开销可能抵消启发收益，
        // 把它当判据会让正确实现随机失败（设计方案 6.4 节已说明不承诺每张图都更少）。
        foreach ((string name, GridMap map, GridPosition start, GridPosition goal) in PathfindingTestMaps.CreateAll())
        {
            if (name == "空旷")
            {
                continue;
            }

            PathComparison comparison = Pathfinder.Compare(map, start, goal);

            Assert.True(
                comparison.AStar.ExpandedNodes <= comparison.Dijkstra.ExpandedNodes,
                $"地图「{name}」A* 扩展 {comparison.AStar.ExpandedNodes} 节点，不应多于 Dijkstra 的 {comparison.Dijkstra.ExpandedNodes}。");
        }
    }

    [Fact]
    public void 两种算法不是同一实现的别名()
    {
        // 设计方案 6.4 节明确禁止「用同一方法换名字冒充两种算法」。
        // 空旷地图上启发函数引导最直接，两者扩展节点数必然不同，可作为结构性证据。
        GridMap map = PathfindingTestMaps.CreateEmpty();
        PathComparison comparison = Pathfinder.Compare(map, new GridPosition(0, 0), new GridPosition(29, 29));

        Assert.True(
            comparison.AStar.ExpandedNodes < comparison.Dijkstra.ExpandedNodes,
            $"空旷地图上 A* 应显著少扩展节点，实际 A*={comparison.AStar.ExpandedNodes}，Dijkstra={comparison.Dijkstra.ExpandedNodes}。");
    }

    [Fact]
    public void 扩展节点数被如实记录()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        PathResult result = Pathfinder.FindPath(map, new GridPosition(5, 5), new GridPosition(6, 5));

        // 相邻两格至少要展开起点，扩展数必须为正；同时不该整图全展开。
        Assert.True(result.ExpandedNodes >= 1);
        Assert.True(result.ExpandedNodes < PathfindingTestMaps.Rows * PathfindingTestMaps.Columns);
    }

    [Fact]
    public void IPathPlanner端口对所有内置实现保持一致契约()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        var start = new GridPosition(5, 5);
        var goal = new GridPosition(5, 12);
        var blocked = new HashSet<GridPosition> { new(5, 7) };
        var penalties = new Dictionary<GridPosition, int>
        {
            [new GridPosition(6, 6)] = 250,
        };
        var request = new PathPlanningRequest(
            map,
            start,
            goal,
            InitialHeadingRadians: Math.PI / 2.0,
            BlockedCells: blocked,
            CellPenalties: penalties,
            Motion: new PathMotionParameters(1.5, 2.0, 90.0));

        foreach (PathfindingAlgorithm algorithm in Enum.GetValues<PathfindingAlgorithm>())
        {
            IPathPlanner planner = new PathfinderPlanner(algorithm);
            Assert.Equal(algorithm.ToString(), planner.AlgorithmId);

            PathResult first = planner.Plan(request);
            PathResult second = planner.Plan(request);
            AssertPathIsContiguous(start, goal, first);
            AssertPathAvoidsObstacles(map, first);
            Assert.DoesNotContain(new GridPosition(5, 7), first.Cells);
            Assert.NotNull(first.EstimatedTravelSeconds);
            Assert.Equal(first.Cells, second.Cells);
            Assert.Equal(first.ObjectiveCost, second.ObjectiveCost);

            PathResult failed = planner.Plan(request with
            {
                Goal = new GridPosition(-1, -1),
            });
            Assert.False(failed.Success);
            Assert.Equal(PathFailureReason.OutOfBounds, failed.FailureReason);
            Assert.Empty(failed.Cells);
        }
    }
}
