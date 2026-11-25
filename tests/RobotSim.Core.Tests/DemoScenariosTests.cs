using RobotSim.Core.Map;
using RobotSim.Core.Pathfinding;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;

namespace RobotSim.Core.Tests;

/// <summary>
/// 演示场景测试：目的角点必须可达、且确实比其它角点更远，否则演示会退化成原地不动。
/// </summary>
public class DemoScenariosTests
{
    [Fact]
    public void PickFarthestCornerGoal_PicksReachableCorner()
    {
        GridMap map = PathfindingTestMaps.CreateWallWithGap();

        GridPosition? goal = DemoScenarios.PickFarthestCornerGoal(map, new GridPosition(20, 15));

        Assert.NotNull(goal);
        Assert.True(map.IsWalkable(goal.Value));
        Assert.NotEqual(new GridPosition(20, 15), goal.Value);
    }

    [Fact]
    public void PickFarthestCornerGoal_PickedGoalIsFartherThanAllOthers()
    {
        GridMap map = PathfindingTestMaps.CreateWallWithGap();
        var from = new GridPosition(20, 15);

        GridPosition? goal = DemoScenarios.PickFarthestCornerGoal(map, from);
        Assert.NotNull(goal);

        double pickedCost = Pathfinder.FindPath(map, from, goal.Value).Cost;

        foreach (GridPosition corner in new[]
                 {
                     new GridPosition(2, 2),
                     new GridPosition(2, 27),
                     new GridPosition(27, 2),
                     new GridPosition(27, 27),
                 })
        {
            PathResult result = Pathfinder.FindPath(map, from, corner);
            if (!result.Success)
            {
                continue;
            }

            Assert.True(pickedCost >= result.Cost, $"角点 {corner} 的代价 {result.Cost} 超过了被选中的 {goal.Value}（{pickedCost}）。");
        }
    }

    [Fact]
    public void PickFarthestCornerGoal_SkipsCurrentCell()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();

        // 起点正好在左上角点上，必须换一个角，不能退化成零长度路径。
        GridPosition? goal = DemoScenarios.PickFarthestCornerGoal(map, new GridPosition(2, 2));

        Assert.NotNull(goal);
        Assert.NotEqual(new GridPosition(2, 2), goal.Value);
    }

    [Fact]
    public void PickFarthestCornerGoal_ReturnsNullWhenMapTooSmall()
    {
        var tiny = new GridMap(4, 4, 0.55);

        Assert.Null(DemoScenarios.PickFarthestCornerGoal(tiny, new GridPosition(1, 1)));
    }

    [Fact]
    public void PickFarthestCornerGoal_ReturnsNullWhenAllCornersBlocked()
    {
        var obstacles = new List<GridPosition>();
        foreach (GridPosition corner in new[]
                 {
                     new GridPosition(2, 2),
                     new GridPosition(2, 27),
                     new GridPosition(27, 2),
                     new GridPosition(27, 27),
                 })
        {
            obstacles.Add(corner);
        }

        var map = new GridMap(30, 30, 0.55, obstacles);

        Assert.Null(DemoScenarios.PickFarthestCornerGoal(map, new GridPosition(15, 20)));
    }

    [Fact]
    public void DefaultStartCell_IsWalkableOnDefaultMap()
    {
        GridMap map = PathfindingTestMaps.CreateWallWithGap();

        Assert.True(map.IsWalkable(DemoScenarios.DefaultStartCell));
    }

    [Fact]
    public void PickFarthestCornerGoal_RejectsNullMap()
    {
        Assert.Throws<ArgumentNullException>(() => DemoScenarios.PickFarthestCornerGoal(null!, new GridPosition(0, 0)));
    }
}
