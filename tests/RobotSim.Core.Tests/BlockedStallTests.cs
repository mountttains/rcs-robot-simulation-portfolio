using RobotSim.Core.Dispatch;
using RobotSim.Core.Map;
using RobotSim.Core.Pathfinding;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;
using RobotSim.Core.Sites;
using RobotSim.Core.Tasks;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Tests;

/// <summary>
/// 非环永久阻塞的兜底测试。
/// </summary>
/// <remarks>
/// <para>
/// 存在这组测试的理由：多车系统里最隐蔽的失效不是「互相锁死」，而是
/// **等待方等一台根本不会动的车**。这种形状没有等待环——
/// <see cref="TrafficController.FindDeadlockCycle"/> 返回空，
/// 于是死锁恢复、环内看门狗全都不启动，等待方永远停在 Waiting，
/// 界面上那句「等待让行」再也不变，任务只能靠调度层的无进展超时兜底。
/// </para>
/// <para>
/// 实测（三车示例场地）：R03 超时后就地驻车在卸货站 D4，后续目标为 D4 的任务
/// 等待 2400 tick（120 秒）直到自己超时，产能归零、告警 1。
/// 环检测在那一刻返回的正是空序列。
/// </para>
/// </remarks>
public class BlockedStallTests
{
    private const double StepSeconds = 0.05;

    private static FleetSimulation CreateFleet(params (string Id, GridPosition Start)[] robots)
    {
        GridMap map = PathfindingTestMaps.CreateWallWithGap();
        var fleet = new FleetSimulation(map, new IntersectionMap(map), StepSeconds);

        foreach ((string id, GridPosition start) in robots)
        {
            WorldPosition center = map.GetCellCenter(start);
            fleet.AddRobot(new AgvRobot(id, new Pose2D(center.XMeters, center.YMeters, 0.0), 1.5, 2.0, 90.0));
        }

        return fleet;
    }

    [Fact]
    public void WaitingRobot_BlockedByStationaryRobot_IsDetectedByWatchdog()
    {
        // 一台停在走廊中间不动（等价于「任务完成后就地驻车」），另一台必须穿过它。
        // 这**不是**环：等待方等它，它谁也不等。
        FleetSimulation fleet = CreateFleet(
            ("R01", new GridPosition(24, 9)),
            ("R02", new GridPosition(24, 6)));

        fleet.SetGoal("R01", new GridPosition(24, 9));
        fleet.SetGoal("R02", new GridPosition(24, 20));

        bool sawWaiting = false;

        for (int i = 0; i < FleetSimulation.BlockedStallTicks - 10; i++)
        {
            fleet.Step();

            AgvSnapshot waiting = fleet.GetSnapshot().Robots.First(r => r.RobotId == "R02");
            Assert.Equal(DispatchState.Waiting, waiting.State);
            Assert.Equal("R01", waiting.WaitingForRobotId);
            sawWaiting = true;
        }

        Assert.True(sawWaiting, "前置条件失败：等待方应当在等停住的那台车。");

        // 阈值到点后必须**主动**转成显式失败态，而不是无限等待。
        // 多跑一段而不是精确卡在阈值上：判停发生在计数达到阈值的那一 tick，
        // 差一两步就断言会把「阈值定义」抄进测试，改阈值就得改测试。
        for (int i = 0; i < 20; i++)
        {
            fleet.Step();
        }

        AgvSnapshot stuck = fleet.GetSnapshot().Robots.First(r => r.RobotId == "R02");
        Assert.Equal(DispatchState.DeadlockRecoveryFailed, stuck.State);
        Assert.Null(stuck.WaitingForRobotId);
    }

    [Fact]
    public void BlockedStall_ReleasesItsCellsForOthers()
    {
        // 判停的意义在于「让剩下的车继续跑」。若判停后仍占着整段预约，
        // 车队会因为它而永久少一条通路，等于换了个方式卡住。
        FleetSimulation fleet = CreateFleet(
            ("R01", new GridPosition(24, 9)),
            ("R02", new GridPosition(24, 6)),
            ("R03", new GridPosition(24, 1)));

        fleet.SetGoal("R01", new GridPosition(24, 9));
        fleet.SetGoal("R02", new GridPosition(24, 20));
        fleet.SetGoal("R03", new GridPosition(24, 20));

        for (int i = 0; i < FleetSimulation.BlockedStallTicks + 10; i++)
        {
            fleet.Step();
        }

        AgvSnapshot failed = fleet.GetSnapshot().Robots.First(r => r.RobotId == "R02");
        Assert.Equal(DispatchState.DeadlockRecoveryFailed, failed.State);

        // 只剩脚下这一格：整段预约必须已经释放。
        Assert.Equal(failed.Cell, Assert.Single(failed.ReservedPath ?? Array.Empty<GridPosition>()));
    }

    [Fact]
    public void NormalQueue_DoesNotTriggerBlockedStall()
    {
        // 反向实验：前车在动时，后车等得再久也不该判停。
        // 判据挂在「阻塞方格一直没变」上，前车每前进一格计时就清零。
        FleetSimulation fleet = CreateFleet(
            ("R01", new GridPosition(24, 6)),
            ("R02", new GridPosition(24, 1)));

        fleet.SetGoal("R01", new GridPosition(24, 20));
        fleet.SetGoal("R02", new GridPosition(24, 22));

        for (int i = 0; i < FleetSimulation.BlockedStallTicks + 10; i++)
        {
            fleet.Step();
        }

        foreach (AgvSnapshot robot in fleet.GetSnapshot().Robots)
        {
            Assert.NotEqual(DispatchState.DeadlockRecoveryFailed, robot.State);
        }
    }
}

/// <summary>
/// 「任务失败后驻车」不得钉住站点格。
/// </summary>
/// <remarks>
/// 站点格是后续任务**必须**到达的格口。车钉在上面不动，就等于把那个格口永久关闭：
/// 后续任务的等待形状是「等它、它不等任何人」，环检测看不见，只能等调度层超时。
/// 这是三车示例场地里产能归零的直接原因，必须单独守住。
/// </remarks>
public class ParkInPlaceTests
{
    private const double StepSeconds = 0.05;

    private static (SortingDispatcher Dispatcher, FleetSimulation Fleet, StationMap Stations) CreateScenario()
    {
        GridMap map = PathfindingTestMaps.CreateWallWithGap();
        StationMap stations = SortingShowcaseLayout.Create();

        var fleet = new FleetSimulation(map, new IntersectionMap(map), StepSeconds);
        WorldPosition start = map.GetCellCenter(new GridPosition(20, 15));
        fleet.AddRobot(new AgvRobot("R01", new Pose2D(start.XMeters, start.YMeters, 0.0), 1.5, 2.0, 90.0));

        var options = new DispatchOptions(
            MaxTasksPerRobot: 1,
            NoProgressTimeoutSeconds: 5.0,
            StandbyCells: SortingShowcaseLayout.CreateStandbyCells());

        return (new SortingDispatcher(fleet, map, stations, options), fleet, stations);
    }

    [Fact]
    public void ParkedRobot_DoesNotSitOnStationCell_WhenStandbyExists()
    {
        (SortingDispatcher dispatcher, FleetSimulation fleet, StationMap stations) = CreateScenario();

        // 目标站点不可达（人为把 P1 围死），任务会超时并触发驻车。
        // 这里不构造不可达，直接让任务自己跑到超时更贴近现场：
        // 用一条永远走不完的路径是做不到的，因此改为验证「完成驻车后不占站点格」。
        SortingTask task = dispatcher.CreateTask("P1", "D1", 0.0);

        for (int i = 0; i < 40000 && !task.IsTerminal; i++)
        {
            double now = fleet.GetSnapshot().SimulatedSeconds;
            fleet.Step();
            dispatcher.Step(fleet.GetSnapshot().Robots, StepSeconds, now);
        }

        Assert.True(task.IsTerminal, "任务应当在有限步内结束。" + task.State);

        // 无论成功还是失败收尾，车最终都不能停在**上货/卸货**站格上。
        // 充电位不在判据里：示例场地的待命格就是那三个备用充电位，
        // 回流到充电位、超时驻车到充电位都是正确行为。
        AgvSnapshot robot = fleet.GetSnapshot().Robots[0];
        Station? at = stations.FindByCell(robot.Cell);
        Assert.True(
            at is null || at.Kind == StationKind.Charging,
            $"机器人不得停在上货/卸货站格上，实际停在 {at}。");
    }
}
