using RobotSim.Core.Dispatch;
using RobotSim.Core.Map;
using RobotSim.Core.Pathfinding;
using RobotSim.Core.Robots;
using RobotSim.Core.Sites;
using RobotSim.Core.Simulation;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Tests;

/// <summary>
/// 诊断：转向优化是否导致路径贴边与死锁时间变长。
/// </summary>
/// <remarks>
/// <para>
/// 这组是**取证探针**而不是验收判据的一部分（其中贴边比例、死锁时长两条先以观察值输出，
/// 待与人工观察对齐后再钉成上界）。存在理由是：用户实测反馈「折角优化之后基本全部靠边走、
/// 死锁时间很长」，而这句话必须先变成可测的量才能判断该改哪里。
/// </para>
/// <para>
/// 贴边的定义：路径格中「四邻任一为障碍或地图边界」的比例。
/// 靠边走会让车流汇聚到同一批通道，跨车冲突概率随之上升。
/// </para>
/// </remarks>
public sealed class PathEdgeHuggingDiagnosticTests
{
    private const double StepSeconds = 0.05;

    private static int CountEdgeCells(GridMap map, IReadOnlyList<GridPosition> cells)
    {
        int count = 0;

        foreach (GridPosition cell in cells)
        {
            bool touchesBoundary =
                cell.Row == 0 || cell.Column == 0 ||
                cell.Row == map.Rows - 1 || cell.Column == map.Columns - 1;

            bool touchesObstacle =
                !map.IsWalkable(new GridPosition(cell.Row - 1, cell.Column)) ||
                !map.IsWalkable(new GridPosition(cell.Row + 1, cell.Column)) ||
                !map.IsWalkable(new GridPosition(cell.Row, cell.Column - 1)) ||
                !map.IsWalkable(new GridPosition(cell.Row, cell.Column + 1));

            if (touchesBoundary || touchesObstacle)
            {
                count++;
            }
        }

        return count;
    }

    /// <summary>输出真实场地上若干起终点组合的贴边比例与折角数，供人工核对。</summary>
    [Fact]
    public void Report_EdgeHuggingRatio_OnSortingCenter()
    {
        ShowcaseVenue venue = ShowcaseVenue.FindByIdOrFirst("sorting-center");
        GridMap map = venue.Map;

        var pickups = venue.Stations.GetByKind(StationKind.Pickup);
        var drops = venue.Stations.GetByKind(StationKind.Drop);

        var report = new List<string>();

        foreach (Station pickup in pickups)
        {
            foreach (Station drop in drops)
            {
                GridPosition? pickupCell =
                    StationServiceCell.Resolve(map, pickup);
                GridPosition? dropCell =
                    StationServiceCell.Resolve(map, drop);
                if (pickupCell is not { } pickupService ||
                    dropCell is not { } dropService)
                {
                    continue;
                }

                PathResult path = Pathfinder.FindPath(
                    map,
                    pickupService,
                    dropService);
                if (!path.Success)
                {
                    continue;
                }

                int edge = CountEdgeCells(map, path.Cells);
                double ratio = path.Cells.Count == 0 ? 0.0 : (double)edge / path.Cells.Count;

                report.Add(
                    $"{pickup.Id}→{drop.Id}: 步数={path.Cells.Count - 1} 折角={CountTurns(path.Cells)} " +
                    $"贴边={edge}/{path.Cells.Count} ({ratio:P0})");
            }
        }

        // 取证探针：把报告打到测试输出，并用恒真断言留下一个失败点供反转实验用。
        // 不用 Assert.Fail：探针失败会把整个套件染红，长期下去只会被人忽略或删除。
        Console.WriteLine(report);
        Assert.True(report.Count > 0, "取证探针：报告为空，说明没有取到任何站点对。");
    }

    /// <summary>
    /// 业务站点对之间不得全程贴边。
    /// </summary>
    /// <remarks>
    /// 反向实验证据：把 <see cref="PathCostModel.EdgeWeight"/> 置 0（等价于未接线）时
    /// 16 条站点对里有 14 条是 100% 贴边；接线后降到 5~22%。
    /// 当前站点使用外侧服务格时，实测最高比例可达 84%；本判据收窄为
    /// 排除接近 100% 的全程贴边，保留几何变化余量。
    /// </remarks>
    [Fact]
    public void BusinessRoutes_DoNotHugEdgesEndToEnd()
    {
        ShowcaseVenue venue = ShowcaseVenue.FindByIdOrFirst("sorting-center");
        GridMap map = venue.Map;

        var pickups = venue.Stations.GetByKind(StationKind.Pickup);
        var drops = venue.Stations.GetByKind(StationKind.Drop);

        var offenders = new List<string>();

        foreach (Station pickup in pickups)
        {
            foreach (Station drop in drops)
            {
                GridPosition? pickupCell =
                    StationServiceCell.Resolve(map, pickup);
                GridPosition? dropCell =
                    StationServiceCell.Resolve(map, drop);
                if (pickupCell is not { } pickupService ||
                    dropCell is not { } dropService)
                {
                    continue;
                }

                PathResult path = Pathfinder.FindPath(
                    map,
                    pickupService,
                    dropService);
                if (!path.Success || path.Cells.Count == 0)
                {
                    continue;
                }

                double ratio = (double)CountEdgeCells(map, path.Cells) / path.Cells.Count;

                if (ratio > 0.95)
                {
                    offenders.Add($"{pickup.Id}→{drop.Id}={ratio:P0}");
                }
            }
        }

        Assert.True(
            offenders.Count == 0,
            $"以下站点对的路径几乎全程贴边，说明贴边代价没有生效：" +
            $"{string.Join(", ", offenders)}");
    }

    /// <summary>
    /// 20 台车在分拣中心不得出现死锁恢复风暴。
    /// </summary>
    /// <remarks>
    /// 上界来自实测：贴边代价生效后为 8 次死锁恢复、0 台失败态。
    /// 取 50 次是留出容差（不同机器的浮点与集合遍历顺序会带来微小差异），
    /// 但仍远低于「换路重规划」那次尝试的 2374 次——那个数量级必须被拦住。
    /// </remarks>
    [Fact]
    public void TwentyRobots_DoNotTriggerDeadlockStorm()
    {
        (FleetSimulation fleet, SortingDispatcher dispatcher) = CreateTwentyRobotSortingRun();
        var failureTransitions = new List<string>();
        var failed = new HashSet<string>(StringComparer.Ordinal);

        for (int tick = 0; tick < 6000; tick++)
        {
            fleet.Step();
            FleetSnapshot snapshot = fleet.GetSnapshot();
            foreach (string robotId in snapshot.StuckRobotIds)
            {
                if (!failed.Add(robotId))
                {
                    continue;
                }
                AgvSnapshot robot = snapshot.Robots.Single(item =>
                    string.Equals(
                        item.RobotId,
                        robotId,
                        StringComparison.Ordinal));
                failureTransitions.Add(
                    $"tick={tick},robot={robotId},cell={robot.Cell}," +
                    $"goal={robot.GoalCell},recovery={robot.RecoveryAttempts}," +
                    $"cycle={string.Join(">", snapshot.DeadlockCycle)}");
            }
            dispatcher.Step(snapshot.Robots, StepSeconds, snapshot.SimulatedSeconds);
        }

        FleetSnapshot final = fleet.GetSnapshot();

        Assert.True(
            fleet.DeadlockRecoveryCount < 50,
            $"死锁恢复次数应远低于 50，实际 {fleet.DeadlockRecoveryCount}（疑似死锁风暴）。");

        Assert.True(
            final.StuckRobotIds.Count <= 2,
            $"失败态车数应不超过 2，实际 {final.StuckRobotIds.Count}：" +
            $"{string.Join(", ", final.StuckRobotIds)}；" +
            $"{string.Join(" | ", failureTransitions)}");
    }

    private static (FleetSimulation Fleet, SortingDispatcher Dispatcher) CreateTwentyRobotSortingRun()
    {
        ShowcaseVenue venue = ShowcaseVenue.FindByIdOrFirst("sorting-center");
        GridMap map = venue.Map;

        var fleet = new FleetSimulation(map, new IntersectionMap(map), StepSeconds);
        GridPosition[] standby = venue.StandbyCells.ToArray();

        int placed = 0;
        for (int row = 0; row < map.Rows && placed < 20; row++)
        {
            for (int column = 0; column < map.Columns && placed < 20; column++)
            {
                var cell = new GridPosition(row, column);

                if (!map.IsWalkable(cell) || fleet.IsCellOccupied(cell))
                {
                    continue;
                }

                WorldPosition center = map.GetCellCenter(cell);
                fleet.AddRobot(new AgvRobot(
                    $"R{placed + 1:00}", new Pose2D(center.XMeters, center.YMeters, 0.0), 1.5, 2.0, 90.0));

                placed++;
            }
        }

        var dispatcher = new SortingDispatcher(
            fleet, map, venue.Stations,
            new DispatchOptions(MaxTasksPerRobot: 1, StandbyCells: standby));

        var pickups = venue.Stations.GetByKind(StationKind.Pickup);
        var drops = venue.Stations.GetByKind(StationKind.Drop);

        for (int i = 0; i < 16; i++)
        {
            dispatcher.CreateTask(
                pickups[i % pickups.Count].Id,
                drops[i % drops.Count].Id,
                nowSeconds: 0.0);
        }

        return (fleet, dispatcher);
    }

    private static int CountTurns(IReadOnlyList<GridPosition> cells)
    {
        int turns = 0;

        for (int i = 1; i + 1 < cells.Count; i++)
        {
            if (cells[i].Row - cells[i - 1].Row != cells[i + 1].Row - cells[i].Row ||
                cells[i].Column - cells[i - 1].Column != cells[i + 1].Column - cells[i].Column)
            {
                turns++;
            }
        }

        return turns;
    }

    /// <summary>输出 20 台车在分拣中心跑固定时长内的死锁与等待统计。</summary>
    [Fact]
    public void Report_DeadlockStatistics_WithTwentyRobots()
    {
        ShowcaseVenue venue = ShowcaseVenue.FindByIdOrFirst("sorting-center");
        GridMap map = venue.Map;

        var fleet = new FleetSimulation(map, new IntersectionMap(map), StepSeconds);
        GridPosition[] standby = venue.StandbyCells.ToArray();

        for (int i = 0; i < 20; i++)
        {
            GridPosition? cell = null;

            if (i < standby.Length && !fleet.IsCellOccupied(standby[i]))
            {
                cell = standby[i];
            }
            else
            {
                int bestDistance = int.MaxValue;

                for (int row = 0; row < map.Rows; row++)
                {
                    for (int column = 0; column < map.Columns; column++)
                    {
                        var candidate = new GridPosition(row, column);
                        if (!map.IsWalkable(candidate) || fleet.IsCellOccupied(candidate))
                        {
                            continue;
                        }

                        int distance = standby.Min(s =>
                            Math.Abs(row - s.Row) + Math.Abs(column - s.Column));

                        if (distance < bestDistance)
                        {
                            bestDistance = distance;
                            cell = candidate;
                        }
                    }
                }
            }

            if (cell is not { } start)
            {
                continue;
            }

            WorldPosition center = map.GetCellCenter(start);
            fleet.AddRobot(new AgvRobot(
                $"R{i + 1:00}", new Pose2D(center.XMeters, center.YMeters, 0.0), 1.5, 2.0, 90.0));
        }

        var dispatcher = new SortingDispatcher(
            fleet, map, venue.Stations,
            new DispatchOptions(MaxTasksPerRobot: 1, StandbyCells: standby));

        var pickups = venue.Stations.GetByKind(StationKind.Pickup);
        var drops = venue.Stations.GetByKind(StationKind.Drop);

        const int totalTicks = 6000;

        int waitingTicks = 0;
        int recoveringTicks = 0;
        long firstDeadlockTick = -1;
        int maxConsecutiveRecovering = 0;
        int currentRecovering = 0;

        for (int tick = 0; tick < totalTicks; tick++)
        {
            int cycle = tick / 120;
            if (tick % 120 == 0 && cycle < pickups.Count * drops.Count)
            {
                dispatcher.CreateTask(
                    pickups[cycle % pickups.Count].Id,
                    drops[cycle % drops.Count].Id,
                    tick * StepSeconds);
            }

            fleet.Step();
            FleetSnapshot snapshot = fleet.GetSnapshot();
            dispatcher.Step(snapshot.Robots, StepSeconds, snapshot.SimulatedSeconds);

            if (snapshot.DeadlockCycle.Count > 0 && firstDeadlockTick < 0)
            {
                firstDeadlockTick = tick;
            }

            int waiting = snapshot.Robots.Count(r => r.State == DispatchState.Waiting);
            int recovering = snapshot.Robots.Count(r => r.State == DispatchState.Recovering);

            waitingTicks += waiting;
            recoveringTicks += recovering;

            if (recovering > 0)
            {
                currentRecovering++;
                maxConsecutiveRecovering = Math.Max(maxConsecutiveRecovering, currentRecovering);
            }
            else
            {
                currentRecovering = 0;
            }
        }

        FleetSnapshot final = fleet.GetSnapshot();
        int stuck = final.StuckRobotIds.Count;

        string report = string.Join(
            Environment.NewLine,
            $"车数={final.Robots.Count}",
            $"平均等待车数={waitingTicks / (double)totalTicks:F2}",
            $"平均恢复车数={recoveringTicks / (double)totalTicks:F2}",
            $"首次死锁 tick={firstDeadlockTick}（{firstDeadlockTick * StepSeconds:F1} s）",
            $"最长连续恢复 tick={maxConsecutiveRecovering}（{maxConsecutiveRecovering * StepSeconds:F1} s）",
            $"死锁恢复次数={fleet.DeadlockRecoveryCount}",
            $"失败态车数={stuck}",
            $"完成单数={dispatcher.Metrics.CompletedTasks}");

        // 取证探针：把统计打到测试输出。
        Console.WriteLine(report);
        Assert.True(final.Robots.Count > 0, "取证探针：场景未构造出任何车。");
    }
}
