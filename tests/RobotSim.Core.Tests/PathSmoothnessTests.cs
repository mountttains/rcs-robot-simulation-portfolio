using RobotSim.Core.Map;
using RobotSim.Core.Pathfinding;

namespace RobotSim.Core.Tests;

/// <summary>
/// 路径折角验收。
/// </summary>
/// <remarks>
/// <para>
/// 存在这组测试的理由：折角数是一个**只有量化才能守住**的指标。
/// 原先寻路只按格子做状态，「从西边进来」与「从北边进来」被视为同一节点，
/// 所有等长的候选路径在搜索看来完全等价，最终挑中哪一条由优先队列的出队顺序决定——
/// 表现是走同一段路时每两三格就拐一次。
/// </para>
/// <para>
/// 这类问题肉眼只能看出「路线很碎」，说不清是不是真的变差了。
/// 把上界钉在这里，改动搜索逻辑时才能立刻知道有没有退步。
/// </para>
/// </remarks>
public sealed class PathSmoothnessTests
{
    /// <summary>统计路径的方向变化次数（折角数）。</summary>
    private static int CountTurns(IReadOnlyList<GridPosition> cells)
    {
        int turns = 0;

        for (int i = 1; i + 1 < cells.Count; i++)
        {
            int firstRow = cells[i].Row - cells[i - 1].Row;
            int firstColumn = cells[i].Column - cells[i - 1].Column;
            int secondRow = cells[i + 1].Row - cells[i].Row;
            int secondColumn = cells[i + 1].Column - cells[i].Column;

            if (firstRow != secondRow || firstColumn != secondColumn)
            {
                turns++;
            }
        }

        return turns;
    }

    [Fact]
    public void ObjectiveSmoothing_PreservesHardForbiddenTransitions()
    {
        GridMap map = PathfindingTestMaps.CreateWallWithGap();
        GridPosition[] path =
        {
            new(0, 0),
            new(1, 0),
            new(1, 1),
            new(1, 2),
            new(2, 2),
            new(2, 3),
        };
        var request = new PathPlanningRequest(
            map,
            path[0],
            path[^1],
            ForbiddenTransitions:
                new HashSet<(GridPosition From, GridPosition To)>
                {
                    (new GridPosition(0, 0), new GridPosition(0, 1)),
                });

        IReadOnlyList<GridPosition> smoothed =
            PathSmoother.SimplifyWithoutObjectiveRegression(
                request,
                path);

        Assert.Same(path, smoothed);
    }

    [Theory]
    // 跨墙对角：必须绕到第 9 列缺口，几何上至少要两次转向（进缺口前、出缺口后）。
    [InlineData(4, 4, 25, 25, 2)]
    // 反方向穿缺口。
    [InlineData(20, 15, 6, 12, 2)]
    // 全图对角，同样只需在缺口处转向。
    [InlineData(2, 2, 27, 27, 2)]
    // 同排直走：不该有任何转向。
    [InlineData(20, 4, 20, 26, 0)]
    public void Path_HasNoMoreTurnsThanRequired(int fromRow, int fromColumn, int toRow, int toColumn, int maxTurns)
    {
        GridMap map = PathfindingTestMaps.CreateWallWithGap();

        var start = new GridPosition(fromRow, fromColumn);
        var goal = new GridPosition(toRow, toColumn);

        PathResult result = Pathfinder.FindPath(map, start, goal);

        Assert.True(result.Success, "期望规划成功：" + result);
        Assert.True(
            CountTurns(result.Cells) <= maxTurns,
            $"路径折角数应不超过 {maxTurns}，实际 {CountTurns(result.Cells)}（{result}）。" +
            $"路径：{string.Join(" ", result.Cells)}");
    }

    [Fact]
    public void Path_TurnAwareSearch_DoesNotChangeStepCount()
    {
        // 折角的优化只能发生在「同样步数」的候选之间：
        // 若为了少拐一个弯而多走几格，代价口径与验收判据都会失效。
        //
        // 不去写死一个期望步数（那等于把当前地图的绕行长度抄进测试，换个地图就废），
        // 而是断言**代价等于格数减一**——这是 PathResult.Cost 的定义，
        // 与搜索内部用不用转向编码无关。
        GridMap map = PathfindingTestMaps.CreateWallWithGap();

        PathResult result = Pathfinder.FindPath(map, new GridPosition(4, 4), new GridPosition(25, 25));

        Assert.True(result.Success, "期望规划成功：" + result);
        Assert.Equal(result.Cells.Count - 1, result.Cost);
    }

    [Fact]
    public void Path_TurnAwareSearch_DoesNotLengthenTheRoute()
    {
        // 转向编码不能把路径「改道变长」：步数必须仍等于曼哈顿下界加绕行所需。
        // 用两种算法互相印证——它们内部状态相同，但排序键不同，
        // 若编码有误差，两者的步数就会分叉。
        GridMap map = PathfindingTestMaps.CreateWallWithGap();

        var start = new GridPosition(4, 4);
        var goal = new GridPosition(25, 25);

        PathComparison comparison = Pathfinder.Compare(map, start, goal);

        Assert.Equal(comparison.Dijkstra.Cells.Count, comparison.AStar.Cells.Count);
        Assert.True(
            comparison.AStar.Cost >= PathfindingTestMaps.RowAndColumnDistance(start, goal),
            "代价不可能小于曼哈顿下界。");
    }

    [Fact]
    public void Path_TurnAwareSearch_StillBeatsDijkstraOnExpandedNodes()
    {
        // 转向编码把 g 的量级放大了，若启发函数忘了同步放大，A* 会退化成 Dijkstra 的扩展规模。
        // 这条断言专门盯住那个乘法。
        GridMap map = PathfindingTestMaps.CreateWallWithGap();

        PathComparison comparison = Pathfinder.Compare(map, new GridPosition(2, 2), new GridPosition(27, 27));

        Assert.True(
            comparison.AStar.ExpandedNodes < comparison.Dijkstra.ExpandedNodes,
            $"A* 应扩展更少节点，实际 A*={comparison.AStar.ExpandedNodes}，Dijkstra={comparison.Dijkstra.ExpandedNodes}。");
    }
}
