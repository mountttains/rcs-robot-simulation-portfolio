using RobotSim.Core.Dispatch;
using RobotSim.Core.Map;
using RobotSim.Core.Metrics;
using RobotSim.Core.Robots;
using RobotSim.Core.Sites;
using RobotSim.Core.Simulation;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Tests;

/// <summary>
/// 「卸货后直接接力」的效果量测。
/// </summary>
/// <remarks>
/// <para>
/// 这组不是寻常的单元断言，而是**量测探针**：它把配置差异前后两轮的
/// 完成单数、平均周期、以及「机器人走了多少格才换来一单产能」打印出来，
/// 并用「接力版必须严格更优」这个方向性断言兜住回归。
/// </para>
/// <para>
/// **为什么不钉死具体数值**：产能与车流强相关，浮点累加与集合遍历顺序
/// 会让不同机器上的结果略有差异；钉死数字的断言只会在换机器时全红，
/// 最后被人注释掉，反而不如只钉方向。
/// </para>
/// </remarks>
public sealed class RelayThroughputProbe
{
    private const double StepSeconds = 0.05;
    private const int Ticks = 12000;

    /// <summary>一次量测的结果。</summary>
    private readonly record struct Measurement(
        int Completed,
        int Failed,
        int Cancelled,
        double DistanceMeters,
        double AverageCycleSeconds);

    private static Measurement Run(bool relayEnabled, int robotCount, int taskCount)
    {
        ShowcaseVenue venue = ShowcaseVenue.FindByIdOrFirst("sorting-center");
        GridMap map = CreateRelayMap(venue);
        StationMap stations = CreateRelayStations(venue, map);

        var fleet = new FleetSimulation(
            map,
            new IntersectionMap(map),
            StepSeconds,
            FleetTuningOptions.EfficiencyFirst with
            {
                PostRetreatBarrierTicks = 0,
            });

        GridPosition[] standby = venue.StandbyCells.ToArray();

        for (int i = 0; i < robotCount; i++)
        {
            GridPosition? cell = null;

            for (int row = 0; row < map.Rows && cell is null; row++)
            {
                for (int column = 0; column < map.Columns; column++)
                {
                    var candidate = new GridPosition(row, column);
                    if (map.IsWalkable(candidate) && !fleet.IsCellOccupied(candidate))
                    {
                        cell = candidate;
                        break;
                    }
                }
            }

            if (cell is not { } start)
            {
                throw new InvalidOperationException("场地放不下更多车。");
            }

            WorldPosition center = map.GetCellCenter(start);
            fleet.AddRobot(new AgvRobot(
                $"R{i + 1:00}", new Pose2D(center.XMeters, center.YMeters, 0.0), 1.5, 2.0, 90.0));
        }

        var options = new DispatchOptions(
            MaxTasksPerRobot: 1,
            NoProgressTimeoutSeconds: 120.0,
            StandbyCells: standby,
            RelayAfterDrop: relayEnabled,
            EnableIdleEvacuation: false);

        var dispatcher = new SortingDispatcher(fleet, map, stations, options);

        var pickups = stations.GetByKind(StationKind.Pickup);
        var drops = stations.GetByKind(StationKind.Drop);

        // 任务一次性铺满：量测的是「有活可接时会不会白跑」，不是补单节奏。
        for (int i = 0; i < taskCount; i++)
        {
            dispatcher.CreateTask(
                pickups[i % pickups.Count].Id,
                drops[i % drops.Count].Id,
                0.0);
        }

        double distance = 0.0;
        Dictionary<string, GridPosition> lastCells = new(StringComparer.Ordinal);

        for (int tick = 0; tick < Ticks; tick++)
        {
            fleet.Step();
            FleetSnapshot snapshot = fleet.GetSnapshot();

            // 逐 tick 累加实际位移：用「所在格变了」近似计数，
            // 避免依赖引擎内部的位姿积分，也避免把原地转向算成里程。
            foreach (AgvSnapshot robot in snapshot.Robots)
            {
                if (lastCells.TryGetValue(robot.RobotId, out GridPosition previous)
                    && previous != robot.Cell)
                {
                    distance += map.CellSizeMeters;
                }

                lastCells[robot.RobotId] = robot.Cell;
            }

            dispatcher.Step(snapshot.Robots, StepSeconds, snapshot.SimulatedSeconds);
        }

        ThroughputSnapshot metrics = dispatcher.Metrics.GetSnapshot(Ticks * StepSeconds);

        return new Measurement(
            metrics.CompletedTasks,
            metrics.FailedTasks,
            metrics.CancelledTasks,
            distance,
            metrics.AverageCycleSeconds ?? 0.0);
    }

    private static GridMap CreateRelayMap(ShowcaseVenue venue)
    {
        // 接力探针保留历史 4 格左主干、无右侧回流的单侧场地口径。
        // 分拣中心后续的生产布局优化不应改变这项历史实验的输入。
        ZoneRect[] historicalLanes =
        [
            new(2, 2, 27, 4),
            new(5, 2, 5, 26),
            new(19, 2, 5, 26),
        ];
        HashSet<GridPosition> allowed = historicalLanes
            .SelectMany(lane => lane.Expand())
            .ToHashSet();
        var obstacles = new List<GridPosition>();
        for (int row = 0; row < venue.Map.Rows; row++)
        {
            for (int column = 0; column < venue.Map.Columns; column++)
            {
                var cell = new GridPosition(row, column);
                if (!allowed.Contains(cell))
                {
                    obstacles.Add(cell);
                }
            }
        }

        return new GridMap(
            venue.Map.Rows,
            venue.Map.Columns,
            venue.Map.CellSizeMeters,
            obstacles);
    }

    private static StationMap CreateRelayStations(
        ShowcaseVenue venue,
        GridMap map)
    {
        var stationCells = venue.Stations.Stations
            .Select(station => station.Cell)
            .ToHashSet();
        // 接力探针保留历史单侧 3 站夹具，不随生产场地新增右侧上料口而改变
        // 结论口径。生产布局是否增加右侧站点由独立映射测试和布局实验覆盖。
        HashSet<string> relayPickupIds = venue.Stations
            .GetByKind(StationKind.Pickup)
            .Where(station =>
                station.Cell.Column < venue.Map.Columns / 2)
            .Take(3)
            .Select(station => station.Id)
            .ToHashSet(StringComparer.Ordinal);
        var usedQueueCells = new HashSet<GridPosition>();
        var queueCells =
            new Dictionary<string, IReadOnlyList<GridPosition>>(
                StringComparer.Ordinal);
        var stations = new List<Station>();
        foreach (Station station in venue.Stations.Stations)
        {
            bool isPickup = station.Kind == StationKind.Pickup;
            if (isPickup && !relayPickupIds.Contains(station.Id))
            {
                continue;
            }

            stations.Add(Station.Create(
                station.Id,
                station.Kind,
                station.Cell,
                2.0,
                isPickup ? 3 : station.ServiceCapacity));
            if (!isPickup)
            {
                IReadOnlyList<GridPosition> sourceQueue =
                    venue.Stations.GetQueueCells(station.Id);
                if (sourceQueue.Count > 0)
                {
                    if (sourceQueue.Any(cell => !usedQueueCells.Add(cell)))
                    {
                        throw new InvalidOperationException(
                            $"站点 {station.Id} 的卸货队列格与接力夹具冲突。");
                    }

                    queueCells[station.Id] = sourceQueue;
                }

                continue;
            }

            GridPosition[] queue = Enumerable.Range(1, 6)
                .SelectMany(distance => new[]
                {
                    new GridPosition(station.Cell.Row, station.Cell.Column - distance),
                    new GridPosition(station.Cell.Row, station.Cell.Column + distance),
                    new GridPosition(station.Cell.Row - distance, station.Cell.Column),
                    new GridPosition(station.Cell.Row + distance, station.Cell.Column),
                })
                .Where(cell =>
                    map.IsWalkable(cell) &&
                    !stationCells.Contains(cell) &&
                    usedQueueCells.Add(cell))
                .Take(2)
                .ToArray();
            if (queue.Length != 2)
            {
                throw new InvalidOperationException(
                    $"站点 {station.Id} 无法找到接力实验所需队列格。");
            }

            queueCells[station.Id] = queue;
        }

        return new StationMap(stations, queueCells);
    }

    [Fact]
    public void Relay_CompletesAtLeastAsManyTasks_WithLessDrivingPerTask()
    {
        Measurement without = Run(relayEnabled: false, robotCount: 12, taskCount: 24);
        Measurement with = Run(relayEnabled: true, robotCount: 12, taskCount: 24);

        Console.WriteLine($"关闭接力: 完成={without.Completed} 失败={without.Failed} " +
                          $"里程={without.DistanceMeters:0.0} m 平均周期={without.AverageCycleSeconds:0.0} s");
        Console.WriteLine($"开启接力: 完成={with.Completed} 失败={with.Failed} " +
                          $"里程={with.DistanceMeters:0.0} m 平均周期={with.AverageCycleSeconds:0.0} s");

        double perTaskWithout = without.Completed == 0
            ? double.PositiveInfinity
            : without.DistanceMeters / without.Completed;

        double perTaskWith = with.Completed == 0
            ? double.PositiveInfinity
            : with.DistanceMeters / with.Completed;

        Console.WriteLine($"每单里程: 关闭={perTaskWithout:0.0} m 开启={perTaskWith:0.0} m");

        // 方向性断言：接力至少要能完成同样多的单，且每单消耗的里程不明显更高。
        // 若把 TryHandOffToNextTask 改成恒 false，开启版会退化到关闭版，比值趋近 1，
        // 这条断言就会失败——这正是反向实验的用法。
        Assert.True(
            with.Completed >= without.Completed,
            $"接力版完成数 {with.Completed} 少于关闭版 {without.Completed}。");

        Assert.True(
            perTaskWith < perTaskWithout * 0.95,
            $"接力版每单里程 {perTaskWith:0.0} m 未显著低于关闭版 {perTaskWithout:0.0} m。");
    }
}
