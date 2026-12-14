using RobotSim.Core.Map;

namespace RobotSim.Core.Sites;

/// <summary>解析机器人执行站点作业时应停靠的格。</summary>
/// <remarks>
/// 站点本身可以位于不可通行的深色区域；此时机器人停靠其相邻的可通行工作格。
/// 站点格本身可通行时保持原行为，兼容普通测试地图和未使用工作区掩码的场景。
/// </remarks>
public static class StationServiceCell
{
    /// <summary>返回站点的服务停靠格；没有任何可通行邻格时抛出异常。</summary>
    public static GridPosition Resolve(GridMap map, Station station)
    {
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(station);

        if (map.IsWalkable(station.Cell))
        {
            return station.Cell;
        }

        double centerRow = (map.Rows - 1) / 2.0;
        double centerColumn = (map.Columns - 1) / 2.0;
        GridPosition[] neighbors =
        [
            new(station.Cell.Row - 1, station.Cell.Column),
            new(station.Cell.Row + 1, station.Cell.Column),
            new(station.Cell.Row, station.Cell.Column - 1),
            new(station.Cell.Row, station.Cell.Column + 1),
        ];

        GridPosition? serviceCell = neighbors
            .Where(map.IsWithinBounds)
            .Where(map.IsWalkable)
            .OrderBy(cell =>
                Math.Abs(cell.Row - centerRow) +
                Math.Abs(cell.Column - centerColumn))
            .ThenBy(cell => cell.Row)
            .ThenBy(cell => cell.Column)
            .Cast<GridPosition?>()
            .FirstOrDefault();

        return serviceCell
            ?? throw new InvalidOperationException(
                $"站点 {station.Id}（{station.Cell}）没有相邻可通行服务格。");
    }
}
