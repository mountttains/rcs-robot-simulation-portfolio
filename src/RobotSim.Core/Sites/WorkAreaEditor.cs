using RobotSim.Core.Map;

namespace RobotSim.Core.Sites;

/// <summary>工作区域编辑结果。</summary>
public sealed record WorkAreaEditResult(
    bool Success,
    GridMap? Map,
    IReadOnlyList<ZoneRect>? Lanes,
    string? Problem)
{
    public static WorkAreaEditResult Ok(
        GridMap map,
        IReadOnlyList<ZoneRect> lanes) =>
        new(true, map, Array.AsReadOnly(lanes.ToArray()), null);

    public static WorkAreaEditResult Fail(string problem) =>
        new(false, null, null, problem);
}

/// <summary>
/// 将单个深色格加入工作区域，或清除工作区域内的障碍。
/// </summary>
/// <remarks>
/// 工作区域由矩形 `ZoneRect` 联合描述，单格编辑暂时追加 1×1 矩形。
/// 新格必须与已有工作区域相邻，避免一次编辑产生与主场景断开的孤岛。
/// </remarks>
public static class WorkAreaEditor
{
    public static WorkAreaEditResult Apply(
        ShowcaseVenue source,
        GridPosition cell)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (!source.Map.IsWithinBounds(cell))
        {
            return WorkAreaEditResult.Fail("目标格超出地图范围。");
        }

        bool alreadyInLane = source.Lanes.Any(lane =>
            cell.Row >= lane.StartRow &&
            cell.Row < lane.StartRow + lane.RowCount &&
            cell.Column >= lane.StartColumn &&
            cell.Column < lane.StartColumn + lane.ColumnCount);
        if (alreadyInLane && source.Map.IsWalkable(cell))
        {
            return WorkAreaEditResult.Fail("该格已经是工作区域。");
        }

        if (!alreadyInLane)
        {
            bool touchesWorkArea = Neighbors(cell).Any(candidate =>
                source.Lanes.Any(lane =>
                    candidate.Row >= lane.StartRow &&
                    candidate.Row < lane.StartRow + lane.RowCount &&
                    candidate.Column >= lane.StartColumn &&
                    candidate.Column < lane.StartColumn + lane.ColumnCount));
            if (source.Lanes.Count > 0 && !touchesWorkArea)
            {
                return WorkAreaEditResult.Fail(
                    "目标格与现有工作区域不连通，请先扩展相邻格。");
            }
        }

        var obstacles = source.Map.Obstacles
            .Where(obstacle => obstacle != cell)
            .ToArray();
        var newMap = new GridMap(
            source.Map.Rows,
            source.Map.Columns,
            source.Map.CellSizeMeters,
            obstacles);
        var lanes = source.Lanes.ToList();
        if (!alreadyInLane)
        {
            lanes.Add(new ZoneRect(cell.Row, cell.Column, 1, 1));
        }

        return WorkAreaEditResult.Ok(newMap, lanes);
    }

    /// <summary>
    /// 把单格移出工作区域并设为深色障碍。站点服务格和站点队列格不可移除；
    /// 改动若会切断剩余可通行区域也会被拒绝。
    /// </summary>
    public static WorkAreaEditResult Remove(
        ShowcaseVenue source,
        GridPosition cell)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (!source.Map.IsWithinBounds(cell))
        {
            return WorkAreaEditResult.Fail("目标格超出地图范围。");
        }

        HashSet<GridPosition> workCells = source.Lanes
            .SelectMany(lane => lane.Expand())
            .ToHashSet();
        if (!workCells.Contains(cell))
        {
            return WorkAreaEditResult.Fail("该格已经是非工作区域。");
        }

        HashSet<GridPosition> queueCells = source.Stations.Stations
            .SelectMany(station =>
                source.Stations.GetQueueCells(station.Id))
            .ToHashSet();
        Station? station = source.Stations.FindByCell(cell);
        if (station is not null || queueCells.Contains(cell))
        {
            string owner = station is null
                ? "站点队列格"
                : $"站点 {station.Id}";
            return WorkAreaEditResult.Fail(
                $"{owner} 不能设为非工作区域。");
        }
        if (source.Stations.Stations.Any(station =>
                StationServiceCell.Resolve(source.Map, station) ==
                cell))
        {
            return WorkAreaEditResult.Fail(
                "站点服务格不能设为非工作区域。");
        }

        var obstacles = source.Map.Obstacles.ToHashSet();
        obstacles.Add(cell);
        var newMap = new GridMap(
            source.Map.Rows,
            source.Map.Columns,
            source.Map.CellSizeMeters,
            obstacles);
        if (!HasConnectedWalkableCells(newMap))
        {
            return WorkAreaEditResult.Fail(
                "设为非工作区域会切断可通行区域，请保留连接通道。");
        }

        workCells.Remove(cell);
        return WorkAreaEditResult.Ok(
            newMap,
            CompressRows(workCells));
    }

    /// <summary>判断格是否属于当前工作区域；不要求该格本身可通行。</summary>
    public static bool Contains(
        ShowcaseVenue source,
        GridPosition cell) =>
        source.Lanes.Any(lane =>
            cell.Row >= lane.StartRow &&
            cell.Row < lane.StartRow + lane.RowCount &&
            cell.Column >= lane.StartColumn &&
            cell.Column < lane.StartColumn + lane.ColumnCount);

    internal static IReadOnlyList<ZoneRect> CompressRows(
        IEnumerable<GridPosition> cells)
    {
        var result = new List<ZoneRect>();
        foreach (IGrouping<int, GridPosition> row in cells
                     .Distinct()
                     .GroupBy(cell => cell.Row)
                     .OrderBy(group => group.Key))
        {
            int[] columns = row.Select(cell => cell.Column)
                .OrderBy(column => column)
                .ToArray();
            int start = columns[0];
            int previous = start;
            for (int index = 1; index <= columns.Length; index++)
            {
                bool ends =
                    index == columns.Length ||
                    columns[index] != previous + 1;
                if (ends)
                {
                    result.Add(new ZoneRect(
                        row.Key,
                        start,
                        1,
                        previous - start + 1));
                    if (index < columns.Length)
                    {
                        start = columns[index];
                    }
                }
                if (index < columns.Length)
                {
                    previous = columns[index];
                }
            }
        }

        return result.AsReadOnly();
    }

    internal static bool HasConnectedWalkableCells(GridMap map)
    {
        GridPosition? first = null;
        int expected = 0;
        for (int row = 0; row < map.Rows; row++)
        {
            for (int column = 0; column < map.Columns; column++)
            {
                var cell = new GridPosition(row, column);
                if (!map.IsWalkable(cell))
                {
                    continue;
                }

                first ??= cell;
                expected++;
            }
        }
        if (first is not { } start)
        {
            return expected == 0;
        }

        var visited = new HashSet<GridPosition> { start };
        var queue = new Queue<GridPosition>();
        queue.Enqueue(start);
        while (queue.Count > 0)
        {
            GridPosition current = queue.Dequeue();
            foreach (GridPosition neighbor in Neighbors(current))
            {
                if (map.IsWithinBounds(neighbor) &&
                    map.IsWalkable(neighbor) &&
                    visited.Add(neighbor))
                {
                    queue.Enqueue(neighbor);
                }
            }
        }

        return visited.Count == expected;
    }

    private static IEnumerable<GridPosition> Neighbors(GridPosition cell)
    {
        yield return new GridPosition(cell.Row - 1, cell.Column);
        yield return new GridPosition(cell.Row, cell.Column + 1);
        yield return new GridPosition(cell.Row + 1, cell.Column);
        yield return new GridPosition(cell.Row, cell.Column - 1);
    }
}
