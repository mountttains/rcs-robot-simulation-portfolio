using RobotSim.Core.Map;
using RobotSim.Core.Pathfinding;

namespace RobotSim.Core.Tests;

/// <summary>
/// 转向代价接入后的量化收益。
/// </summary>
/// <remarks>
/// <para>
/// <see cref="PathCostModel"/> 长期「已编码未接线」（<c>DEVELOPMENT_PROGRESS.md §5.5</c> 记录过：
/// 它在全仓零引用，而 <see cref="PathSmoothnessTests"/> 按「已经生效」写断言，
/// 导致那组测试在验证一条未生效的代码路径）。
/// 接线之后这里补两件事：<b>收益是可量化的</b>，且<b>步数没有变长</b>。
/// </para>
/// <para>
/// 为什么要专门写这组：折角在本仿真里格外昂贵——每次转向都要停车原地旋转
/// （真机不能边走边转），因此「折角少」直接换算成「吞吐高」，不是观感问题。
/// </para>
/// </remarks>
public sealed class TurnAwarePathingTests
{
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

    [Theory]
    [InlineData(4, 4, 25, 25)]
    [InlineData(20, 15, 6, 12)]
    [InlineData(2, 2, 27, 27)]
    [InlineData(10, 3, 10, 25)]
    [InlineData(28, 28, 1, 1)]
    public void AStar_ProducesNearOptimalTurnCount(int fromRow, int fromColumn, int toRow, int toColumn)
    {
        // 空旷可行区域内的最短路，折角理论上限是 2（一次进、一次出；同一行/列时为 0）。
        // 跨墙时因必须穿缺口，正常也在 2 附近。给到 3 是留出缺口位置带来的额外一次。
        GridMap map = PathfindingTestMaps.CreateWallWithGap();

        PathResult result = Pathfinder.FindPath(
            map, new GridPosition(fromRow, fromColumn), new GridPosition(toRow, toColumn));

        Assert.True(result.Success, "期望规划成功：" + result);

        int turns = CountTurns(result.Cells);
        Assert.True(
            turns <= 3,
            $"折角数应不超过 3，实际 {turns}。路径：{string.Join(" ", result.Cells)}");
    }

    [Fact]
    public void TurnAwareCost_DoesNotLengthenPath()
    {
        // 转向优化只能发生在「步数相同」的候选之间。为了少拐一个弯而多走几格
        // 会被操作者看成「路线莫名其妙绕远」，因此步数必须与曼哈顿下界加绕行一致。
        GridMap map = PathfindingTestMaps.CreateWallWithGap();

        foreach ((int fromRow, int fromColumn, int toRow, int toColumn) in new[]
                 {
                     (4, 4, 25, 25),
                     (20, 15, 6, 12),
                     (2, 2, 27, 27),
                     (10, 3, 10, 25),
                 })
        {
            PathResult result = Pathfinder.FindPath(
                map, new GridPosition(fromRow, fromColumn), new GridPosition(toRow, toColumn));

            Assert.True(result.Success);
            Assert.Equal(result.Cells.Count - 1, result.Cost);
        }
    }

    [Fact]
    public void BothAlgorithms_AgreeOnStepCount()
    {
        // 两种算法现在状态空间相同（都带方向），差别只在排序键。
        // 因此步数必须逐个场景一致——这是「两者不是同一实现的别名」与
        // 「两者正确性互相印证」这两条判据同时成立的前提。
        GridMap map = PathfindingTestMaps.CreateWallWithGap();

        foreach ((int fromRow, int fromColumn, int toRow, int toColumn) in new[]
                 {
                     (4, 4, 25, 25),
                     (20, 15, 6, 12),
                     (2, 2, 27, 27),
                     (10, 3, 10, 25),
                     (28, 28, 1, 1),
                 })
        {
            PathComparison comparison = Pathfinder.Compare(
                map, new GridPosition(fromRow, fromColumn), new GridPosition(toRow, toColumn));

            Assert.True(comparison.CostMatches, $"步数不一致：{comparison.Dijkstra.Cost} vs {comparison.AStar.Cost}。");
            Assert.Equal(comparison.Dijkstra.Cells.Count, comparison.AStar.Cells.Count);
        }
    }

    [Fact]
    public void TurnCostModel_ChargesHalfTurnAsTwoQuarterTurns()
    {
        const int turnWeight = 17;

        int quarterTurn = PathCostModel.TurnCost(
            incoming: 1,
            outgoing: 2,
            turnWeight);
        int halfTurn = PathCostModel.TurnCost(
            incoming: 1,
            outgoing: 3,
            turnWeight);

        Assert.Equal(turnWeight, quarterTurn);
        Assert.Equal(2 * quarterTurn, halfTurn);
    }

    [Fact]
    public void MotionAlignedWeights_MakeSlowerRotationMoreExpensive()
    {
        var map = new GridMap(10, 10, 0.55);
        var fastMotion = new PathMotionParameters(
            MaxSpeedMps: 1.5,
            AccelerationMps2: 2.0,
            AngularSpeedDegPerSec: 180.0);
        var slowMotion = fastMotion with
        {
            AngularSpeedDegPerSec = 90.0,
        };

        PathCostModel.PathCostWeights fast =
            PathCostModel.CreateMotionAlignedWeights(map, fastMotion);
        PathCostModel.PathCostWeights slow =
            PathCostModel.CreateMotionAlignedWeights(map, slowMotion);

        Assert.True(
            fast.TurnWeight > PathCostModel.StepWeight,
            "1.5 m/s、180 °/s 时，一次 90° 转向已经比走一格更慢。");
        Assert.True(
            slow.TurnWeight > fast.TurnWeight,
            $"慢速旋转必须更贵：180 °/s={fast.TurnWeight}，90 °/s={slow.TurnWeight}。");
    }

    [Fact]
    public void Planner_UsesMotionAlignedWeightsByDefault()
    {
        var map = new GridMap(10, 10, 0.55);
        var motion = new PathMotionParameters(
            MaxSpeedMps: 1.5,
            AccelerationMps2: 2.0,
            AngularSpeedDegPerSec: 180.0);
        var request = new PathPlanningRequest(
            map,
            new GridPosition(2, 2),
            new GridPosition(6, 7),
            InitialHeadingRadians: Math.PI / 2.0,
            Motion: motion);

        PathResult result = AStarPathfinder.FindPath(request);
        PathCostModel.PathCostWeights weights =
            PathCostModel.CreateMotionAlignedWeights(map, motion);

        Assert.True(result.Success);
        Assert.Equal(
            PathCostModel.EvaluatePathCost(request, result.Cells),
            result.ObjectiveCost);
        Assert.Equal(
            (result.Cells.Count - 1) * PathCostModel.StepWeight +
            result.TurnCount * weights.TurnWeight +
            result.EdgeCellCount * weights.EdgeWeight,
            result.ObjectiveCost);
    }

    [Fact]
    public void StraightCorridor_HasZeroTurns()
    {
        // 同一行直走：不该有任何折角。这条最容易在方向状态写错时暴露
        // （例如把起点入向当成一次转向，整条直路会被判成 1 个折角）。
        GridMap map = PathfindingTestMaps.CreateEmpty();

        PathResult result = Pathfinder.FindPath(
            map, new GridPosition(20, 4), new GridPosition(20, 26));

        Assert.True(result.Success);
        Assert.Equal(0, CountTurns(result.Cells));
    }

    [Theory]
    [InlineData(4, 4, 25, 25)]
    [InlineData(20, 15, 6, 12)]
    [InlineData(10, 3, 10, 25)]
    [InlineData(28, 28, 1, 1)]
    public void AutomaticDispatch_StepsAreOrthogonalOnly(int fromRow, int fromColumn, int toRow, int toColumn)
    {
        // **边界判据**：自动调度只走 4 邻接，因此每次换向必然是 90°。
        //
        // 斜向直连是**人工专用**的快速复位通道（见 ManualDirectMoveTests）。
        // 若哪天有人把对角邻居塞进 GridNeighbors，自动调度会开始斜穿格缝：
        // 车体没有足迹建模，斜穿会贴着障碍角与别的车擦过去，冲突检测也就失去意义。
        // 这条测试就是那道门闩——它一红，说明斜向被误引入了自动路径。
        GridMap map = PathfindingTestMaps.CreateEmpty();

        PathResult result = Pathfinder.FindPath(
            map, new GridPosition(fromRow, fromColumn), new GridPosition(toRow, toColumn));

        Assert.True(result.Success);

        for (int i = 1; i < result.Cells.Count; i++)
        {
            int rowDelta = Math.Abs(result.Cells[i].Row - result.Cells[i - 1].Row);
            int columnDelta = Math.Abs(result.Cells[i].Column - result.Cells[i - 1].Column);

            Assert.True(
                rowDelta + columnDelta == 1,
                $"自动路径第 {i} 步跨了 ({rowDelta},{columnDelta})，不是正交 4 邻接的单格移动。");
        }
    }
}
