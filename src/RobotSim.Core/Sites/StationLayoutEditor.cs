using RobotSim.Core.Map;
using RobotSim.Core.Pathfinding;

namespace RobotSim.Core.Sites;

/// <summary>格网级站点类型编辑结果。</summary>
public sealed record StationLayoutEditResult(
    bool Success,
    StationMap? Stations,
    Station? Station,
    string? Problem)
{
    public static StationLayoutEditResult Ok(
        StationMap stations,
        Station station) =>
        new(true, stations, station, null);

    public static StationLayoutEditResult Fail(string problem) =>
        new(false, null, null, problem);
}

/// <summary>
/// 把单格站点配置转换为新的不可变站点表。
/// </summary>
/// <remarks>
/// 编辑器只允许设置上料口和格口。修改会替换该格原有站点，但保留其他站点及其队列。
/// 新站点先完成服务格、数量和可达性校验，调用方只有收到成功结果后才应生成地图版本。
/// </remarks>
public static class StationLayoutEditor
{
    public static StationLayoutEditResult Apply(
        ShowcaseVenue source,
        GridPosition cell,
        StationKind kind)
    {
        ArgumentNullException.ThrowIfNull(source);

        if (kind is not (StationKind.Pickup or StationKind.Drop))
        {
            return StationLayoutEditResult.Fail(
                "地图编辑只支持上料口和格口。");
        }

        if (!source.Map.IsWithinBounds(cell))
        {
            return StationLayoutEditResult.Fail("目标格超出地图范围。");
        }

        Station? existing = source.Stations.FindByCell(cell);
        if (existing?.Kind == kind)
        {
            return StationLayoutEditResult.Fail(
                $"该格已经是{Describe(kind)}。");
        }

        string stationId = CreateStationId(
            source.Stations,
            kind,
            excludingCell: cell);
        var station = Station.Create(stationId, kind, cell);
        try
        {
            _ = StationServiceCell.Resolve(source.Map, station);
        }
        catch (InvalidOperationException exception)
        {
            return StationLayoutEditResult.Fail(exception.Message);
        }

        var stations = source.Stations.Stations
            .Where(candidate => candidate.Cell != cell)
            .Append(station)
            .ToArray();
        var queues = new Dictionary<string, IReadOnlyList<GridPosition>>(
            StringComparer.Ordinal);
        foreach (Station candidate in stations)
        {
            if (candidate.Id == station.Id)
            {
                continue;
            }

            queues[candidate.Id] =
                source.Stations.GetQueueCells(candidate.Id);
        }

        StationMap candidateMap;
        try
        {
            candidateMap = new StationMap(stations, queues);
        }
        catch (ArgumentException exception)
        {
            return StationLayoutEditResult.Fail(exception.Message);
        }

        if (candidateMap.GetByKind(StationKind.Pickup).Count == 0)
        {
            return StationLayoutEditResult.Fail(
                "地图至少需要一个上料口。");
        }

        if (candidateMap.GetByKind(StationKind.Drop).Count == 0)
        {
            return StationLayoutEditResult.Fail(
                "地图至少需要一个格口。");
        }

        GridPosition origin = FindReachabilityOrigin(candidateMap, source.Map);
        foreach (Station candidate in candidateMap.Stations)
        {
            GridPosition serviceCell;
            try
            {
                serviceCell = StationServiceCell.Resolve(
                    source.Map,
                    candidate);
            }
            catch (InvalidOperationException exception)
            {
                return StationLayoutEditResult.Fail(exception.Message);
            }

            PathResult path = Pathfinder.FindPath(
                source.Map,
                origin,
                serviceCell);
            if (!path.Success)
            {
                return StationLayoutEditResult.Fail(
                    $"站点 {candidate.Id} 的服务格 {serviceCell} 不可达：" +
                    path.FailureReason);
            }
        }

        foreach ((string stationIdValue, IReadOnlyList<GridPosition> cells) in
                 queues)
        {
            foreach (GridPosition queueCell in cells)
            {
                if (!source.Map.IsWalkable(queueCell))
                {
                    return StationLayoutEditResult.Fail(
                        $"站点 {stationIdValue} 的队列格 {queueCell} 不可通行。");
                }
            }
        }

        return StationLayoutEditResult.Ok(candidateMap, station);
    }

    private static GridPosition FindReachabilityOrigin(
        StationMap stations,
        GridMap map)
    {
        Station? charging = stations
            .GetByKind(StationKind.Charging)
            .FirstOrDefault();
        if (charging is not null)
        {
            return StationServiceCell.Resolve(map, charging);
        }

        Station? parking = stations
            .GetByKind(StationKind.Parking)
            .FirstOrDefault();
        if (parking is not null)
        {
            return StationServiceCell.Resolve(map, parking);
        }

        for (int row = 0; row < map.Rows; row++)
        {
            for (int column = 0; column < map.Columns; column++)
            {
                var candidate = new GridPosition(row, column);
                if (map.IsWalkable(candidate))
                {
                    return candidate;
                }
            }
        }

        throw new InvalidOperationException("地图没有可通行格。");
    }

    private static string CreateStationId(
        StationMap stations,
        StationKind kind,
        GridPosition excludingCell)
    {
        string prefix = kind == StationKind.Pickup ? "P" : "D";
        HashSet<string> used = stations.Stations
            .Where(station => station.Cell != excludingCell)
            .Select(station => station.Id)
            .ToHashSet(StringComparer.Ordinal);
        for (int index = 1; index <= 9_999; index++)
        {
            string candidate = $"{prefix}{index}";
            if (!used.Contains(candidate))
            {
                return candidate;
            }
        }

        throw new InvalidOperationException(
            $"{Describe(kind)}编号已超过 9999 个。");
    }

    private static string Describe(StationKind kind) =>
        kind == StationKind.Pickup ? "上料口" : "格口";
}
