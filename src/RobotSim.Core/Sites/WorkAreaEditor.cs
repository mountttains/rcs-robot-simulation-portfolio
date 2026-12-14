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

    private static IEnumerable<GridPosition> Neighbors(GridPosition cell)
    {
        yield return new GridPosition(cell.Row - 1, cell.Column);
        yield return new GridPosition(cell.Row, cell.Column + 1);
        yield return new GridPosition(cell.Row + 1, cell.Column);
        yield return new GridPosition(cell.Row, cell.Column - 1);
    }
}
