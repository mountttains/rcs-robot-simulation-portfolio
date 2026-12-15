using RobotSim.Core.Map;

namespace RobotSim.Core.Sites;

/// <summary>
/// 查找站点服务格与队列之间的几何争用。
/// </summary>
/// <remarks>
/// 返回稳定的中文说明，供单格编辑、批量编辑和版本保存共用。
/// 地图加载不在这里决定是否兼容；编辑操作则用编辑前后的结果差判断是否新增冲突，
/// 从而允许用户通过取消站点逐步清理已经保存的旧冲突。
/// </remarks>
public static class StationGeometryValidator
{
    public static IReadOnlyList<string> FindConflicts(
        GridMap map,
        StationMap stations)
    {
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(stations);

        List<string> conflicts = new();
        HashSet<string> reported = new(StringComparer.Ordinal);
        Dictionary<GridPosition, List<string>> serviceOwners = new();
        foreach (Station station in stations.Stations)
        {
            GridPosition serviceCell;
            try
            {
                serviceCell = StationServiceCell.Resolve(map, station);
            }
            catch (InvalidOperationException exception)
            {
                Add(exception.Message);
                continue;
            }

            if (!serviceOwners.TryGetValue(
                    serviceCell,
                    out List<string>? owners))
            {
                owners = new List<string>();
                serviceOwners[serviceCell] = owners;
            }
            owners.Add(station.Id);
        }

        foreach ((GridPosition cell, List<string> owners) in serviceOwners)
        {
            for (int first = 0; first < owners.Count; first++)
            {
                for (int second = first + 1; second < owners.Count; second++)
                {
                    string left = owners[first];
                    string right = owners[second];
                    if (string.CompareOrdinal(left, right) > 0)
                    {
                        (left, right) = (right, left);
                    }
                    Add(
                        $"站点 {left} 与 {right} 共用服务格 " +
                        $"{Format(cell)}，请先调整站点位置。");
                }
            }
        }

        Dictionary<GridPosition, string> queueOwners = new();
        foreach (Station station in stations.Stations)
        {
            foreach (GridPosition cell in stations.GetQueueCells(station.Id))
            {
                if (!map.IsWalkable(cell))
                {
                    Add(
                        $"站点 {station.Id} 的队列格 {Format(cell)} " +
                        "不可通行。");
                }
                if (serviceOwners.TryGetValue(
                        cell,
                        out List<string>? owners))
                {
                    foreach (string owner in owners.Where(owner =>
                                 !string.Equals(
                                     owner,
                                     station.Id,
                                     StringComparison.Ordinal)))
                    {
                        Add(
                            $"站点 {owner} 的服务格 {Format(cell)} " +
                            $"与站点 {station.Id} 的队列格冲突。");
                    }
                }
                if (queueOwners.TryGetValue(
                        cell,
                        out string? otherOwner))
                {
                    Add(
                        $"站点 {otherOwner} 与 {station.Id} 的队列格 " +
                        $"{Format(cell)} 重叠。");
                }
                else
                {
                    queueOwners[cell] = station.Id;
                }
            }
        }

        return conflicts.AsReadOnly();

        void Add(string conflict)
        {
            if (reported.Add(conflict))
            {
                conflicts.Add(conflict);
            }
        }
    }

    private static string Format(GridPosition cell) =>
        $"({cell.Row}, {cell.Column})";
}
