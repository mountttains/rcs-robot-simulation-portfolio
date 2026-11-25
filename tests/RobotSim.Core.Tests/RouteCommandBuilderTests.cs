using RobotSim.Core.Map;
using RobotSim.Core.Pathfinding;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;

namespace RobotSim.Core.Tests;

/// <summary>
/// 路径 → 指令序列测试。核心判据是端到端：拆解后逐条执行，机器人必须到达终点、朝向正确。
/// </summary>
public class RouteCommandBuilderTests
{
    private const double Delta = 0.05;

    private static GridMap CreateMap() => PathfindingTestMaps.CreateEmpty();

    private static (double X, double Y) CenterOf(GridMap map, GridPosition cell)
    {
        WorldPosition center = map.GetCellCenter(cell);
        return (center.XMeters, center.YMeters);
    }

    [Fact]
    public void Build_EmptyPath_Throws()
    {
        GridMap map = CreateMap();
        var pose = new Pose2D(0, 0, 0);

        Assert.Throws<ArgumentException>(() => RouteCommandBuilder.Build(map, pose, Array.Empty<GridPosition>()));
    }

    [Fact]
    public void Build_NonContiguousPath_Throws()
    {
        GridMap map = CreateMap();
        var pose = new Pose2D(0, 0, 0);

        var path = new List<GridPosition>
        {
            new(5, 5),
            new(5, 9), // 跳跃，不是四邻接
        };

        Assert.Throws<ArgumentException>(() => RouteCommandBuilder.Build(map, pose, path));
    }

    [Fact]
    public void Build_SingleCellPath_ProducesNoCommands()
    {
        GridMap map = CreateMap();
        var pose = new Pose2D(0, 0, 0);

        IReadOnlyList<PlannedCommand> commands =
            RouteCommandBuilder.Build(map, pose, new[] { new GridPosition(5, 5) });

        Assert.Empty(commands);
    }

    [Fact]
    public void Build_TwoCellPath_ProducesMoveAndMaybeTurn()
    {
        GridMap map = CreateMap();
        (double x, double y) start = CenterOf(map, new GridPosition(5, 5));

        // 朝东（θ=0），目标在东侧，理论上不需要转向。
        var pose = new Pose2D(start.x, start.y, 0.0);

        IReadOnlyList<PlannedCommand> commands = RouteCommandBuilder.Build(
            map, pose, new[] { new GridPosition(5, 5), new GridPosition(5, 6) });

        // 朝向已对齐，不应产生转向指令。
        Assert.DoesNotContain(commands, c => c.Command is RobotCommand.Turn);
        Assert.Single(commands);
        Assert.IsType<RobotCommand.Move>(commands[0].Command);

        var move = (RobotCommand.Move)commands[0].Command;
        Assert.Equal(map.CellSizeMeters, move.DistanceMeters, precision: 6);
    }

    [Fact]
    public void Build_ReversedDirection_EmitsTurnThenMove()
    {
        GridMap map = CreateMap();
        (double x, double y) start = CenterOf(map, new GridPosition(5, 5));

        // 朝东，但目标在西侧，必须先转 180°。
        var pose = new Pose2D(start.x, start.y, 0.0);

        IReadOnlyList<PlannedCommand> commands = RouteCommandBuilder.Build(
            map, pose, new[] { new GridPosition(5, 5), new GridPosition(5, 4) });

        Assert.Equal(2, commands.Count);
        Assert.IsType<RobotCommand.Turn>(commands[0].Command);
        Assert.IsType<RobotCommand.Move>(commands[1].Command);

        var turn = (RobotCommand.Turn)commands[0].Command;

        // 从东（0°）转到西（180°），最短路径可以是 +180° 或 −180°，
        // 两者等价；判据只要求绝对值正确。
        Assert.Equal(180.0, Math.Abs(turn.AngleDegrees), precision: 6);
    }

    [Fact]
    public void Build_MultiSegmentPath_EndsAtLastCellCenter()
    {
        GridMap map = CreateMap();
        (double x, double y) start = CenterOf(map, new GridPosition(5, 5));
        var pose = new Pose2D(start.x, start.y, 0.0);

        // 一条 L 形路径：向东 3 格，再向南 2 格。
        var path = new List<GridPosition>
        {
            new(5, 5), new(5, 6), new(5, 7), new(5, 8),
            new(6, 8), new(7, 8),
        };

        IReadOnlyList<PlannedCommand> commands = RouteCommandBuilder.Build(map, pose, path);

        Assert.NotEmpty(commands);

        (double endX, double endY) = CenterOf(map, path[^1]);
        Pose2D final = commands[^1].ExpectedPoseAfter;

        Assert.Equal(endX, final.XMeters, precision: 6);
        Assert.Equal(endY, final.YMeters, precision: 6);
    }

    [Fact]
    public void Build_EveryCommandHasNonEmptyDescription()
    {
        GridMap map = CreateMap();
        (double x, double y) start = CenterOf(map, new GridPosition(5, 5));
        var pose = new Pose2D(start.x, start.y, 0.0);

        var path = new List<GridPosition> { new(5, 5), new(5, 6), new(6, 6) };

        IReadOnlyList<PlannedCommand> commands = RouteCommandBuilder.Build(map, pose, path);

        Assert.All(commands, c => Assert.False(string.IsNullOrWhiteSpace(c.Description)));
    }

    [Fact]
    public void Build_ThenExecute_ArrivesAtPathEnd()
    {
        // 端到端判据：拆解 + 逐条执行后，真实位姿与预期位姿一致。
        // 这条测试同时覆盖「路径拆解正确」与「机器人能执行这些指令」两件事。
        GridMap map = PathfindingTestMaps.CreateWallWithGap();

        var startCell = new GridPosition(20, 15);
        var goalCell = new GridPosition(8, 25);

        PathResult path = Pathfinder.FindPath(map, startCell, goalCell);
        Assert.True(path.Success, "前置条件：默认地图上该路径应可达。");

        (double sx, double sy) = CenterOf(map, startCell);
        var robot = new AgvRobot("R01", new Pose2D(sx, sy, 0.0), 1.5, 2.0, 180.0);

        IReadOnlyList<PlannedCommand> commands =
            RouteCommandBuilder.Build(map, robot.Pose, path.Cells);

        // 逐条下发：每条必须等上一条执行完（这就是真机语义）。
        foreach (PlannedCommand planned in commands)
        {
            robot.PutCommand(planned.Command);

            for (int i = 0; i < 5000 && !robot.IsIdle; i++)
            {
                robot.Advance(Delta);
            }

            Assert.True(robot.IsIdle, $"指令「{planned.Description}」未能执行完成。");
            Assert.Equal(planned.ExpectedPoseAfter.XMeters, robot.Pose.XMeters, precision: 4);
            Assert.Equal(planned.ExpectedPoseAfter.YMeters, robot.Pose.YMeters, precision: 4);
        }

        (double gx, double gy) = CenterOf(map, goalCell);
        Assert.Equal(gx, robot.Pose.XMeters, precision: 4);
        Assert.Equal(gy, robot.Pose.YMeters, precision: 4);
    }

    [Fact]
    public void Build_WithArbitraryInitialHeading_StillArrivesCorrectly()
    {
        // 初始朝向随意（仿真初始化时才给定），拆解必须先从实际朝向转到位。
        GridMap map = CreateMap();
        var startCell = new GridPosition(10, 10);
        var goalCell = new GridPosition(10, 14);

        PathResult path = Pathfinder.FindPath(map, startCell, goalCell);
        Assert.True(path.Success);

        (double sx, double sy) = CenterOf(map, startCell);

        // 朝北（θ = 270°），目标是正东。
        var robot = new AgvRobot(
            "R01", new Pose2D(sx, sy, 3.0 * Math.PI / 2.0), 1.5, 2.0, 180.0);

        IReadOnlyList<PlannedCommand> commands =
            RouteCommandBuilder.Build(map, robot.Pose, path.Cells);

        foreach (PlannedCommand planned in commands)
        {
            robot.PutCommand(planned.Command);
            for (int i = 0; i < 5000 && !robot.IsIdle; i++)
            {
                robot.Advance(Delta);
            }
        }

        (double gx, double gy) = CenterOf(map, goalCell);
        Assert.Equal(gx, robot.Pose.XMeters, precision: 4);
        Assert.Equal(gy, robot.Pose.YMeters, precision: 4);
    }

    [Fact]
    public void ToShortestDegrees_ReturnsSignedShortestAngle()
    {
        // 从 350° 到 10°：最短是 +20°，不是 −340°。
        double from = 350.0 * Math.PI / 180.0;
        double to = 10.0 * Math.PI / 180.0;

        double delta = RouteCommandBuilder.ToShortestDegrees(from, to);

        Assert.Equal(20.0, delta, precision: 6);
    }

    [Fact]
    public void ToShortestDegrees_NegativeCase()
    {
        double from = 10.0 * Math.PI / 180.0;
        double to = 350.0 * Math.PI / 180.0;

        double delta = RouteCommandBuilder.ToShortestDegrees(from, to);

        Assert.Equal(-20.0, delta, precision: 6);
    }
}
