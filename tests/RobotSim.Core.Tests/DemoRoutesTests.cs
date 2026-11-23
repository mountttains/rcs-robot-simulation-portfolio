using RobotSim.Core.Map;
using RobotSim.Core.Simulation;

namespace RobotSim.Core.Tests;

/// <summary>
/// 内置演示路线测试。路线必须始终可被 Robot.StartRoute 接受，
/// 否则「自动演示」按钮会在运行时抛异常。
/// </summary>
public class DemoRoutesTests
{
    private static GridMap CreateMap() => new(30, 30, 0.55);

    [Fact]
    public void CreateRectangleLoop_IsContiguousFourNeighbour()
    {
        GridMap map = CreateMap();
        var start = new GridPosition(15, 15);

        IReadOnlyList<GridPosition> route = DemoRoutes.CreateRectangleLoop(map, start);

        Assert.True(route.Count > 4, "路线应至少有若干格");
        for (int i = 1; i < route.Count; i++)
        {
            int distance = Math.Abs(route[i].Row - route[i - 1].Row)
                + Math.Abs(route[i].Column - route[i - 1].Column);
            Assert.Equal(1, distance);
        }
    }

    [Fact]
    public void CreateRectangleLoop_AllCellsWithinMap()
    {
        GridMap map = CreateMap();

        IReadOnlyList<GridPosition> route = DemoRoutes.CreateRectangleLoop(map, new GridPosition(15, 15));

        Assert.All(route, cell => Assert.True(map.IsWithinBounds(cell), $"{cell} 越界"));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(0, 29)]
    [InlineData(29, 0)]
    [InlineData(29, 29)]
    [InlineData(15, 15)]
    public void CreateRectangleLoop_WorksAtCornersAndCenter(int row, int column)
    {
        GridMap map = CreateMap();

        IReadOnlyList<GridPosition> route = DemoRoutes.CreateRectangleLoop(map, new GridPosition(row, column));

        Assert.NotEmpty(route);
        Assert.All(route, cell => Assert.True(map.IsWithinBounds(cell), $"{cell} 越界"));
    }

    [Fact]
    public void CreateRectangleLoop_IsAcceptedByRobot()
    {
        // 与「自动演示」按钮走同一条路径：生成的路线必须能被 StartRoute 接受。
        GridMap map = CreateMap();
        var robot = new Robots.Robot("R1", map, new GridPosition(15, 15), Robots.Heading.North, 1.5, 2.0);

        IReadOnlyList<GridPosition> route = DemoRoutes.CreateRectangleLoop(map, new GridPosition(15, 15));

        // 起点通常不在路线上（环线来自矩形边），StartRoute 不应抛异常。
        robot.StartRoute(route);
        Assert.NotEqual(Robots.RobotState.Idle, robot.State);
    }

    [Fact]
    public void CreateRectangleLoop_RejectsOutOfBoundsStart()
    {
        GridMap map = CreateMap();

        Assert.Throws<ArgumentOutOfRangeException>(
            () => DemoRoutes.CreateRectangleLoop(map, new GridPosition(30, 30)));
    }
}
