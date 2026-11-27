using RobotSim.Core.Dispatch;
using RobotSim.Core.Map;
using RobotSim.Core.Pathfinding;
using RobotSim.Core.Robots;
using RobotSim.Core.Sites;
using RobotSim.Core.Simulation;
using RobotSim.Core.Tasks;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Tests;

/// <summary>
/// 移除机器人：车队、占用表、任务三个视角都要同步干净。
/// </summary>
/// <remarks>
/// 「删掉一台车」看似只是列表移除，但有三处状态会留下悬空引用：
/// 占用表里的格、调度器里的任务映射、以及快照里的租约。
/// 任何一处漏掉，都会表现为「车已撤走但格子永远被占」这种极难定位的现象。
/// </remarks>
public sealed class RemoveRobotTests
{
    private const double StepSeconds = 0.05;

    private static FleetSimulation CreateFleet(GridMap map, params (string Id, GridPosition Start)[] robots)
    {
        var fleet = new FleetSimulation(map, new IntersectionMap(map), StepSeconds);

        foreach ((string id, GridPosition start) in robots)
        {
            WorldPosition center = map.GetCellCenter(start);
            fleet.AddRobot(new AgvRobot(
                id, new Pose2D(center.XMeters, center.YMeters, 0.0), 1.5, 2.0, 90.0));
        }

        return fleet;
    }

    [Fact]
    public void RemoveRobot_ReleasesItsCells()
    {
        GridMap map = PathfindingTestMaps.CreateWallWithGap();
        FleetSimulation fleet = CreateFleet(map, ("R01", new GridPosition(20, 10)));
        GridPosition cell = fleet.GetSnapshot().Robots[0].Cell;

        Assert.True(fleet.IsCellOccupied(cell));

        Assert.True(fleet.RemoveRobot("R01"));

        // 关键判据：格子必须真正空出来，否则后续车永远进不去这一格。
        Assert.False(fleet.IsCellOccupied(cell));
        Assert.Empty(fleet.Robots);
    }

    [Fact]
    public void RemoveRobot_UnknownId_ReturnsFalse()
    {
        GridMap map = PathfindingTestMaps.CreateWallWithGap();
        FleetSimulation fleet = CreateFleet(map, ("R01", new GridPosition(20, 10)));

        Assert.False(fleet.RemoveRobot("R99"));
        Assert.Single(fleet.Robots);
    }

    [Fact]
    public void RemoveRobot_ThenOtherRobotCanEnterItsCell()
    {
        // 端到端：撤走一台车之后，另一台车必须能真的开进它原来的格。
        GridMap map = PathfindingTestMaps.CreateWallWithGap();
        FleetSimulation fleet = CreateFleet(
            map,
            ("R01", new GridPosition(20, 10)),
            ("R02", new GridPosition(20, 12)));

        GridPosition vacated = fleet.GetSnapshot().Robots.First(r => r.RobotId == "R01").Cell;

        Assert.True(fleet.RemoveRobot("R01"));

        fleet.SetGoal("R02", vacated);

        for (int i = 0; i < 400; i++)
        {
            fleet.Step();
        }

        AgvSnapshot r02 = fleet.GetSnapshot().Robots.First(r => r.RobotId == "R02");
        Assert.Equal(vacated, r02.Cell);
    }

    [Fact]
    public void RemoveRobot_WhileMoving_StopsItFirst()
    {
        GridMap map = PathfindingTestMaps.CreateWallWithGap();
        FleetSimulation fleet = CreateFleet(map, ("R01", new GridPosition(20, 10)));

        fleet.SetGoal("R01", new GridPosition(20, 20));

        // 推进几 tick 让它真的动起来。
        for (int i = 0; i < 30; i++)
        {
            fleet.Step();
        }

        Assert.True(fleet.RemoveRobot("R01"));

        // 没有任何残留：既不在车队里，占用表里也不该有它的格。
        Assert.DoesNotContain(fleet.GetSnapshot().Robots, r => r.RobotId == "R01");
        Assert.Equal(0, fleet.Traffic.Table.OccupiedCount);
    }

    [Fact]
    public void ReleaseRobotByForce_MarksTaskFailed()
    {
        // 撤走正在干活的��：任务必须收尾，否则会永远停在「已派车」。
        GridMap map = PathfindingTestMaps.CreateWallWithGap();

        var stations = new StationMap(new[]
        {
            Station.Create("P1", StationKind.Pickup, new GridPosition(20, 10)),
            Station.Create("D1", StationKind.Drop, new GridPosition(26, 10)),
        });

        FleetSimulation fleet = CreateFleet(map, ("R01", new GridPosition(20, 14)));
        var dispatcher = new SortingDispatcher(fleet, map, stations);

        SortingTask task = dispatcher.CreateTask("P1", "D1", 0.0);

        dispatcher.Step(fleet.GetSnapshot().Robots, StepSeconds, 0.0);

        Assert.NotNull(task.AssignedRobotId);

        bool released = dispatcher.ReleaseRobotByForce("R01", 1.0);
        Assert.True(released);

        // 任务进入失败终态，不是留在 Created/Assigned 里等一个已不存在的车。
        Assert.True(task.IsTerminal, $"撤车后任务必须进入终态，实际 {task.State}。");
        Assert.Equal(TaskState.Failed, task.State);
    }

    [Fact]
    public void ReleaseRobotByForce_NoTask_ReturnsFalse()
    {
        GridMap map = PathfindingTestMaps.CreateWallWithGap();

        var stations = new StationMap(new[]
        {
            Station.Create("P1", StationKind.Pickup, new GridPosition(20, 10)),
            Station.Create("D1", StationKind.Drop, new GridPosition(26, 10)),
        });

        FleetSimulation fleet = CreateFleet(map, ("R01", new GridPosition(20, 14)));
        var dispatcher = new SortingDispatcher(fleet, map, stations);

        Assert.False(dispatcher.ReleaseRobotByForce("R01", 0.0));
    }
}
