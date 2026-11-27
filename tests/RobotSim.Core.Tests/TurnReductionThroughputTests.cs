using RobotSim.Core.Dispatch;
using RobotSim.Core.Map;
using RobotSim.Core.Robots;
using RobotSim.Core.Sites;
using RobotSim.Core.Simulation;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Tests;

/// <summary>
/// 折角减少对仿真运行的实际影响。
/// </summary>
/// <remarks>
/// <para>
/// 折角在纯寻路层面只是个质量指标，但在本仿真里它直接换算成时间：
/// 每次转向都要**停车原地旋转**（<see cref="AgvRobot"/> 不能边走边转），
/// 所以「少拐两个弯」等于「少两次停车起步」。
/// </para>
/// <para>
/// 这组测试盯的是「接线后整套流程仍然正确、且更少的折角确实被下发到机器人」，
/// 不去断言某个具体的完工时刻——那会把当前阈值与地图细节抄进断言，
/// 一改参数就全红，最后只会被注释掉。
/// </para>
/// </remarks>
public sealed class TurnReductionThroughputTests
{
    private const double StepSeconds = 0.05;

    private static (FleetSimulation Fleet, SortingDispatcher Dispatcher) CreateScenario(
        ShowcaseVenue venue,
        int robotCount)
    {
        GridMap map = venue.Map;
        var fleet = new FleetSimulation(map, new IntersectionMap(map), StepSeconds);

        GridPosition[] standby = venue.StandbyCells.ToArray();

        for (int i = 0; i < robotCount; i++)
        {
            GridPosition start = standby[i % standby.Length];
            WorldPosition center = map.GetCellCenter(start);

            // 起始格可能已被占：错开一格再试，直到找到空格。
            int offset = 0;
            while (fleet.IsCellOccupied(start) && offset < map.Rows * map.Columns)
            {
                int row = (start.Row + (offset / map.Columns)) % map.Rows;
                int column = (start.Column + offset) % map.Columns;
                start = new GridPosition(row, column);
                offset++;

                if (!map.IsWalkable(start))
                {
                    continue;
                }

                center = map.GetCellCenter(start);
            }

            fleet.AddRobot(new AgvRobot(
                $"R{i + 1:00}", new Pose2D(center.XMeters, center.YMeters, 0.0), 1.5, 2.0, 90.0));
        }

        var dispatcher = new SortingDispatcher(
            fleet, map, venue.Stations,
            new DispatchOptions(MaxTasksPerRobot: 1, StandbyCells: standby));

        return (fleet, dispatcher);
    }

    /// <summary>统计一条路径的折角数。</summary>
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
    public void DispatchedPaths_StayNearMinimalTurnCount()
    {
        // 引擎规划出的每一段路径都经转向编码优化过。
        // 用真实场地（分拣中心）而不是测试专用小图，确保优化在业务路径上生效。
        ShowcaseVenue venue = ShowcaseVenue.FindByIdOrFirst("sorting-center");
        (FleetSimulation fleet, SortingDispatcher dispatcher) = CreateScenario(venue, robotCount: 4);

        var pickups = venue.Stations.GetByKind(StationKind.Pickup);
        var drops = venue.Stations.GetByKind(StationKind.Drop);

        Assert.NotEmpty(pickups);
        Assert.NotEmpty(drops);

        for (int i = 0; i < 4; i++)
        {
            dispatcher.CreateTask(pickups[i % pickups.Count].Id, drops[i % drops.Count].Id, 0.0);
        }

        int maxTurnsSeen = 0;

        for (int tick = 0; tick < 1200; tick++)
        {
            fleet.Step();
            dispatcher.Step(fleet.GetSnapshot().Robots, StepSeconds, tick * StepSeconds);

            foreach (AgvSnapshot robot in fleet.GetSnapshot().Robots)
            {
                if (robot.RemainingPath is { Count: > 2 } path)
                {
                    maxTurnsSeen = Math.Max(maxTurnsSeen, CountTurns(path));
                }
            }
        }

        // 分拣中心有竖墙双门洞，跨墙路线至少两次折角（进洞、出洞），
        // 加上起点到洞口的对接，给到 4。旧实现实测平均每 2.4 格拐一次，
        // 四五十格的路径会到十几个折角，因此这个上界本身就有区分力。
        Assert.True(
            maxTurnsSeen <= 4,
            $"业务路径折角数应不超过 4，实际观测到 {maxTurnsSeen}。");
    }

    [Fact]
    public void StraightRunBetweenStations_HasAtMostTwoTurns()
    {
        // 同一行（或同一列）的两点之间，理想路径是 0~2 个折角。
        // 若方向状态写错（例如把起点入向误算成转向），这里会立刻暴露。
        ShowcaseVenue venue = ShowcaseVenue.FindByIdOrFirst("sorting-center");
        GridMap map = venue.Map;

        var fleet = new FleetSimulation(map, new IntersectionMap(map), StepSeconds);

        GridPosition start = venue.StandbyCells[0];
        WorldPosition center = map.GetCellCenter(start);

        fleet.AddRobot(new AgvRobot("R01", new Pose2D(center.XMeters, center.YMeters, 0.0), 1.5, 2.0, 90.0));

        // 同行十余格：必须几乎不转弯。
        var goal = new GridPosition(start.Row, (start.Column + 12) % map.Columns);

        if (!map.IsWalkable(goal))
        {
            return;
        }

        fleet.SetGoal("R01", goal);

        for (int tick = 0; tick < 60; tick++)
        {
            fleet.Step();

            AgvSnapshot robot = fleet.GetSnapshot().Robots[0];
            if (robot.RemainingPath is { Count: > 2 } path)
            {
                int turns = CountTurns(path);
                Assert.True(turns <= 2, $"同行直走路径折角应不超过 2，实际 {turns}。");
                return;
            }
        }
    }
}
