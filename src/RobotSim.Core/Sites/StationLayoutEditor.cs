using RobotSim.Core.Map;
using RobotSim.Core.Pathfinding;

namespace RobotSim.Core.Sites;

/// <summary>格网级站点类型编辑结果。</summary>
public sealed record StationLayoutEditResult(
    bool Success,
    StationMap? Stations,
    Station? Station,
    string? Problem,
    IReadOnlyList<string>? RemainingConflicts)
{
    public static StationLayoutEditResult Ok(
        StationMap stations,
        Station station,
        IReadOnlyList<string>? remainingConflicts = null) =>
        new(
            true,
            stations,
            station,
            null,
            remainingConflicts ?? Array.Empty<string>());

    public static StationLayoutEditResult Fail(string problem) =>
        new(false, null, null, problem, null);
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
        HashSet<string> inheritedConflicts =
            StationGeometryValidator
                .FindConflicts(source.Map, source.Stations)
                .ToHashSet(StringComparer.Ordinal);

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
        var station = Station.Create(
            stationId,
            kind,
            cell,
            serviceCapacity: kind == StationKind.Pickup
                ? 2
                : Station.DefaultServiceCapacity);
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

        int requiredQueueCells = station.ServiceCapacity - 1;
        if (requiredQueueCells > 0)
        {
            GridPosition serviceCell = StationServiceCell.Resolve(
                source.Map,
                station);
            HashSet<GridPosition> unavailable = stations
                .Select(candidate => candidate.Cell)
                .Concat(queues.Values.SelectMany(cells => cells))
                .Concat(stations.Select(candidate =>
                    StationServiceCell.Resolve(
                        source.Map,
                        candidate)))
                .ToHashSet();
            GridPosition[] allocated = Enumerable.Range(0, source.Map.Rows)
                .SelectMany(row => Enumerable.Range(0, source.Map.Columns)
                    .Select(column =>
                        new GridPosition(row, column)))
                .Where(cell =>
                    source.Map.IsWalkable(cell) &&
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
                return StationLayoutEditResult.Fail(
                    $"无法为{Describe(kind)} {station.Id} 的默认容量 " +
                    $"{station.ServiceCapacity} 分配 {requiredQueueCells} 个队列格。");
            }

            queues[station.Id] = allocated;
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

        string[] newConflicts = StationGeometryValidator
            .FindConflicts(source.Map, candidateMap)
            .Where(conflict => !inheritedConflicts.Contains(conflict))
            .ToArray();
        if (newConflicts.Length > 0)
        {
            return StationLayoutEditResult.Fail(
                string.Join("；", newConflicts));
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

        return StationLayoutEditResult.Ok(
            candidateMap,
            station,
            StationGeometryValidator.FindConflicts(
                source.Map,
                candidateMap));
    }

    /// <summary>
    /// 单独修改已有上料口或格口的服务容量。容量增加时从服务格附近分配额外
    /// 队列格；容量减少时按原有近端到远端顺序保留较近队列。
    /// </summary>
    public static StationLayoutEditResult SetCapacity(
        ShowcaseVenue source,
        GridPosition cell,
        int serviceCapacity)
    {
        ArgumentNullException.ThrowIfNull(source);
        HashSet<string> inheritedConflicts =
            StationGeometryValidator
                .FindConflicts(source.Map, source.Stations)
                .ToHashSet(StringComparer.Ordinal);
        if (serviceCapacity is < 1 or > Station.MaxServiceCapacity)
        {
            return StationLayoutEditResult.Fail(
                $"站点容量必须在 1..{Station.MaxServiceCapacity} 内。");
        }

        Station? existing = source.Stations.FindByCell(cell);
        if (existing is null ||
            existing.Kind is not (
                StationKind.Pickup or StationKind.Drop))
        {
            return StationLayoutEditResult.Fail(
                "只有上料口和格口可以修改服务容量。");
        }
        if (existing.ServiceCapacity == serviceCapacity)
        {
            return StationLayoutEditResult.Fail(
                $"{Describe(existing.Kind)} {existing.Id} 已经是容量 {serviceCapacity}。");
        }

        GridPosition serviceCell = StationServiceCell.Resolve(
            source.Map,
            existing);
        int required = serviceCapacity - 1;
        IReadOnlyList<GridPosition> currentQueues =
            source.Stations.GetQueueCells(existing.Id);
        List<GridPosition> assigned = currentQueues
            .Take(required)
            .ToList();
        var queues = new Dictionary<string, IReadOnlyList<GridPosition>>(
            StringComparer.Ordinal);
        foreach (Station candidate in source.Stations.Stations)
        {
            if (string.Equals(
                    candidate.Id,
                    existing.Id,
                    StringComparison.Ordinal))
            {
                continue;
            }

            queues[candidate.Id] =
                source.Stations.GetQueueCells(candidate.Id);
        }

        if (assigned.Count < required)
        {
            HashSet<GridPosition> unavailable = source.Stations.Stations
                .Select(candidate => candidate.Cell)
                .Concat(source.Stations.Stations.Select(candidate =>
                    StationServiceCell.Resolve(
                        source.Map,
                        candidate)))
                .Concat(queues.Values.SelectMany(cells => cells))
                .Concat(assigned)
                .ToHashSet();
            GridPosition[] extra = Enumerable.Range(0, source.Map.Rows)
                .SelectMany(row => Enumerable.Range(0, source.Map.Columns)
                    .Select(column =>
                        new GridPosition(row, column)))
                .Where(candidateCell =>
                    source.Map.IsWalkable(candidateCell) &&
                    !unavailable.Contains(candidateCell))
                .OrderBy(candidateCell =>
                    Math.Abs(candidateCell.Row - serviceCell.Row) +
                    Math.Abs(candidateCell.Column - serviceCell.Column))
                .ThenBy(candidateCell => candidateCell.Row)
                .ThenBy(candidateCell => candidateCell.Column)
                .Take(required - assigned.Count)
                .ToArray();
            if (extra.Length != required - assigned.Count)
            {
                return StationLayoutEditResult.Fail(
                    $"站点 {existing.Id} 最多只能配置 " +
                    $"{assigned.Count + extra.Length + 1} 个服务位。");
            }

            assigned.AddRange(extra);
        }
        queues[existing.Id] = assigned;

        var updated = Station.Create(
            existing.Id,
            existing.Kind,
            existing.Cell,
            existing.DwellSeconds,
            serviceCapacity);
        Station[] stations = source.Stations.Stations
            .Select(candidate => string.Equals(
                    candidate.Id,
                    existing.Id,
                    StringComparison.Ordinal)
                ? updated
                : candidate)
            .ToArray();
        try
        {
            var candidateMap = new StationMap(stations, queues);
            string[] newConflicts = StationGeometryValidator
                .FindConflicts(source.Map, candidateMap)
                .Where(conflict => !inheritedConflicts.Contains(conflict))
                .ToArray();
            if (newConflicts.Length > 0)
            {
                return StationLayoutEditResult.Fail(
                    string.Join("；", newConflicts));
            }

            return StationLayoutEditResult.Ok(
                candidateMap,
                updated,
                StationGeometryValidator.FindConflicts(
                    source.Map,
                    candidateMap));
        }
        catch (ArgumentException exception)
        {
            return StationLayoutEditResult.Fail(exception.Message);
        }
    }

    internal static string? FindGeometryConflict(
        GridMap map,
        IReadOnlyList<Station> stations,
        IReadOnlyDictionary<string, IReadOnlyList<GridPosition>> queues)
    {
        StationMap stationMap;
        try
        {
            stationMap = new StationMap(stations, queues);
        }
        catch (ArgumentException exception)
        {
            return exception.Message;
        }

        return StationGeometryValidator
            .FindConflicts(map, stationMap)
            .FirstOrDefault();
    }

    internal static GridPosition FindReachabilityOrigin(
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
