using RobotSim.Core.Map;
using RobotSim.Core.Pathfinding;

namespace RobotSim.Core.Sites;

/// <summary>地图批量编辑可以统一设置的格子类型。</summary>
public enum MapCellType
{
    WorkArea,
    NonWorkArea,
    Pickup,
    Drop,
    ClearPickup,
    ClearDrop,
}

/// <summary>一次批量格子类型编辑的结果。</summary>
public sealed record MapCellBatchEditResult(
    bool Success,
    GridMap? Map,
    StationMap? Stations,
    IReadOnlyList<ZoneRect>? Lanes,
    string? Problem,
    IReadOnlyList<string>? RemainingConflicts)
{
    public static MapCellBatchEditResult Ok(
        GridMap map,
        StationMap stations,
        IReadOnlyList<ZoneRect> lanes,
        IReadOnlyList<string>? remainingConflicts = null) =>
        new(
            true,
            map,
            stations,
            lanes,
            null,
            remainingConflicts ?? Array.Empty<string>());

    public static MapCellBatchEditResult Fail(string problem) =>
        new(false, null, null, null, problem, null);
}

/// <summary>
/// 把一组格子的最终类型作为一次原子修改应用。
/// </summary>
/// <remarks>
/// 选择顺序不参与结果：先得到整批修改后的地图和站点，再统一检查站点数量、
/// 队列分配与可达性。任一项失败都不返回部分结果。已有站点或队列被涉及时会
/// 拒绝含混的改写，避免一次点击无意中删除服务位。
/// </remarks>
public static class MapCellBatchEditor
{
    public static MapCellBatchEditResult Apply(
        ShowcaseVenue source,
        IEnumerable<GridPosition> selectedCells,
        MapCellType targetType)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(selectedCells);
        HashSet<string> inheritedConflicts =
            StationGeometryValidator
                .FindConflicts(source.Map, source.Stations)
                .ToHashSet(StringComparer.Ordinal);

        GridPosition[] cells = selectedCells
            .Distinct()
            .OrderBy(cell => cell.Row)
            .ThenBy(cell => cell.Column)
            .ToArray();
        if (cells.Length == 0)
        {
            return MapCellBatchEditResult.Fail("请先选择要修改的格子。");
        }

        GridPosition outside = cells.FirstOrDefault(cell =>
            !source.Map.IsWithinBounds(cell));
        if (!source.Map.IsWithinBounds(outside))
        {
            return MapCellBatchEditResult.Fail(
                $"格 ({outside.Row}, {outside.Column}) 超出地图范围。");
        }

        var selected = cells.ToHashSet();
        Station? unsupported = source.Stations.Stations.FirstOrDefault(station =>
            selected.Contains(station.Cell) &&
            station.Kind is not (StationKind.Pickup or StationKind.Drop));
        if (unsupported is not null)
        {
            return MapCellBatchEditResult.Fail(
                $"格 ({unsupported.Cell.Row}, {unsupported.Cell.Column}) 是" +
                $"{Describe(unsupported.Kind)}，批量类型编辑不修改这类站点。");
        }

        List<Station> retained = new();
        List<Station> added = new();
        foreach (Station station in source.Stations.Stations)
        {
            if (!selected.Contains(station.Cell))
            {
                retained.Add(station);
                continue;
            }

            if (targetType == MapCellType.WorkArea)
            {
                // 站点叠在工作格之上；“工作区域”只改底图，不拆除已有站点。
                retained.Add(station);
                continue;
            }
            if (targetType == MapCellType.NonWorkArea)
            {
                return MapCellBatchEditResult.Fail(
                    $"格 ({station.Cell.Row}, {station.Cell.Column}) 是站点 " +
                    $"{station.Id}，不能设为非工作区域。");
            }
            if (targetType == MapCellType.ClearPickup)
            {
                if (station.Kind != StationKind.Pickup)
                {
                    retained.Add(station);
                }
                continue;
            }
            if (targetType == MapCellType.ClearDrop)
            {
                if (station.Kind != StationKind.Drop)
                {
                    retained.Add(station);
                }
                continue;
            }

            StationKind? requestedKind = targetType switch
            {
                MapCellType.Pickup => StationKind.Pickup,
                MapCellType.Drop => StationKind.Drop,
                _ => null,
            };
            if (requestedKind == station.Kind)
            {
                retained.Add(station);
            }
        }

        GridMap map = BuildMap(source.Map, cells, targetType);
        HashSet<GridPosition> retainedQueues = retained
            .SelectMany(station =>
                source.Stations.GetQueueCells(station.Id))
            .ToHashSet();
        GridPosition? touchedQueue = cells
            .Select(cell => (GridPosition?)cell)
            .FirstOrDefault(cell => retainedQueues.Contains(cell!.Value));
        if (touchedQueue is { } queueCell)
        {
            string owner = retained.First(station =>
                source.Stations.GetQueueCells(station.Id)
                    .Contains(queueCell)).Id;
            return MapCellBatchEditResult.Fail(
                $"格 ({queueCell.Row}, {queueCell.Column}) 是站点 " +
                $"{owner} 的队列格，请先单独调整该站点。");
        }

        if (targetType is MapCellType.Pickup or MapCellType.Drop)
        {
            StationKind kind = targetType == MapCellType.Pickup
                ? StationKind.Pickup
                : StationKind.Drop;
            HashSet<string> usedIds = retained
                .Select(station => station.Id)
                .ToHashSet(StringComparer.Ordinal);
            foreach (GridPosition cell in cells)
            {
                if (source.Stations.FindByCell(cell)?.Kind == kind)
                {
                    continue;
                }

                added.Add(Station.Create(
                    NextStationId(usedIds, kind),
                    kind,
                    cell,
                    serviceCapacity: kind == StationKind.Pickup
                        ? 2
                        : Station.DefaultServiceCapacity));
            }
        }

        var queues = new Dictionary<string, IReadOnlyList<GridPosition>>(
            StringComparer.Ordinal);
        foreach (Station station in retained)
        {
            IReadOnlyList<GridPosition> queueCells =
                source.Stations.GetQueueCells(station.Id);
            if (queueCells.Any(cell => !map.IsWalkable(cell)))
            {
                return MapCellBatchEditResult.Fail(
                    $"站点 {station.Id} 的队列格被本次修改阻断。");
            }

            queues[station.Id] = queueCells;
        }

        HashSet<GridPosition> unavailable = retained
            .Concat(added)
            .Select(station => station.Cell)
            .Concat(queues.Values.SelectMany(queueCells => queueCells))
            .Concat(cells)
            .ToHashSet();
        foreach (Station station in added)
        {
            GridPosition serviceCell;
            try
            {
                serviceCell = StationServiceCell.Resolve(map, station);
            }
            catch (InvalidOperationException exception)
            {
                return MapCellBatchEditResult.Fail(exception.Message);
            }

            int requiredQueueCells = station.ServiceCapacity - 1;
            GridPosition[] allocated = Enumerable.Range(0, map.Rows)
                .SelectMany(row => Enumerable.Range(0, map.Columns)
                    .Select(column => new GridPosition(row, column)))
                .Where(cell =>
                    map.IsWalkable(cell) &&
                    !unavailable.Contains(cell))
                .OrderBy(cell =>
                    Math.Abs(cell.Row - serviceCell.Row) +
                    Math.Abs(cell.Column - serviceCell.Column))
                .ThenBy(cell => cell.Row)
                .ThenBy(cell => cell.Column)
                .Take(requiredQueueCells)
                .ToArray();
            if (allocated.Length != requiredQueueCells)
            {
                return MapCellBatchEditResult.Fail(
                    $"无法为{Describe(station.Kind)} {station.Id} 的容量 " +
                    $"{station.ServiceCapacity} 分配足够的队列格。");
            }

            queues[station.Id] = allocated;
            unavailable.UnionWith(allocated);
        }

        Station[] stations = retained.Concat(added).ToArray();
        StationMap candidateMap;
        try
        {
            candidateMap = new StationMap(stations, queues);
        }
        catch (ArgumentException exception)
        {
            return MapCellBatchEditResult.Fail(exception.Message);
        }

        string[] newConflicts = StationGeometryValidator
            .FindConflicts(map, candidateMap)
            .Where(conflict => !inheritedConflicts.Contains(conflict))
            .ToArray();
        if (newConflicts.Length > 0)
        {
            return MapCellBatchEditResult.Fail(
                "本次修改会新增站点冲突：" +
                string.Join("；", newConflicts));
        }

        if (candidateMap.GetByKind(StationKind.Pickup).Count == 0)
        {
            return MapCellBatchEditResult.Fail("地图至少需要一个上料口。");
        }
        if (candidateMap.GetByKind(StationKind.Drop).Count == 0)
        {
            return MapCellBatchEditResult.Fail("地图至少需要一个格口。");
        }
        if (!WorkAreaEditor.HasConnectedWalkableCells(map))
        {
            return MapCellBatchEditResult.Fail(
                "本次修改会切断可通行区域，请保留连接通道。");
        }

        GridPosition start = StationLayoutEditor.FindReachabilityOrigin(
            candidateMap,
            map);
        foreach (Station station in candidateMap.Stations)
        {
            GridPosition serviceCell;
            try
            {
                serviceCell = StationServiceCell.Resolve(map, station);
            }
            catch (InvalidOperationException exception)
            {
                return MapCellBatchEditResult.Fail(exception.Message);
            }

            PathResult path = Pathfinder.FindPath(map, start, serviceCell);
            if (!path.Success)
            {
                return MapCellBatchEditResult.Fail(
                    $"站点 {station.Id} 的服务格 {serviceCell} 不可达：" +
                    path.FailureReason);
            }
        }

        HashSet<GridPosition> workCells = source.Lanes
            .SelectMany(lane => lane.Expand())
            .ToHashSet();
        foreach (GridPosition cell in cells)
        {
            if (targetType == MapCellType.NonWorkArea)
            {
                workCells.Remove(cell);
            }
            else
            {
                workCells.Add(cell);
            }
        }

        return MapCellBatchEditResult.Ok(
            map,
            candidateMap,
            WorkAreaEditor.CompressRows(workCells),
            StationGeometryValidator.FindConflicts(map, candidateMap));
    }

    private static GridMap BuildMap(
        GridMap source,
        IReadOnlyCollection<GridPosition> cells,
        MapCellType targetType)
    {
        HashSet<GridPosition> obstacles = source.Obstacles.ToHashSet();
        if (targetType == MapCellType.NonWorkArea)
        {
            obstacles.UnionWith(cells);
        }
        else
        {
            obstacles.ExceptWith(cells);
        }

        return new GridMap(
            source.Rows,
            source.Columns,
            source.CellSizeMeters,
            obstacles);
    }

    private static string NextStationId(
        HashSet<string> usedIds,
        StationKind kind)
    {
        string prefix = kind == StationKind.Pickup ? "P" : "D";
        for (int index = 1; index <= 9_999; index++)
        {
            string candidate = $"{prefix}{index}";
            if (usedIds.Add(candidate))
            {
                return candidate;
            }
        }

        throw new InvalidOperationException(
            $"{Describe(kind)}编号已超过 9999 个。");
    }

    private static string Describe(StationKind kind) =>
        kind switch
        {
            StationKind.Pickup => "上料口",
            StationKind.Drop => "格口",
            StationKind.Charging => "充电位",
            StationKind.Parking => "停车位",
            _ => kind.ToString(),
        };
}
