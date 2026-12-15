using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Collections.Frozen;

namespace RobotSim.Core.Map;

/// <summary>固定车道的纵轴或横轴。</summary>
public enum FixedTrafficLaneAxis
{
    Row = 1,
    Column = 2,
}

/// <summary>场景级人工车道方向：Direction 为 -1/1；0 表示明确双向。</summary>
public sealed record ManualTrafficLaneDirection(
    FixedTrafficLaneAxis Axis,
    int Coordinate,
    int Direction)
{
    public int Direction { get; } = Validate(
        Axis,
        Coordinate,
        Direction);

    private static int Validate(
        FixedTrafficLaneAxis axis,
        int coordinate,
        int direction)
    {
        if (!Enum.IsDefined(axis)
            || coordinate < 0
            || direction is not (-1 or 0 or 1))
        {
            throw new ArgumentException(
                "人工车道方向必须有已定义轴、非负序号和 -1/0/1 方向。");
        }
        return direction;
    }
}

/// <summary>
/// 地图版本声明的一条固定方向车道。车道方向不可在运行期切换。
/// </summary>
public sealed record FixedTrafficLane
{
    public FixedTrafficLane(
        string laneId,
        FixedTrafficLaneAxis axis,
        int coordinate,
        int minimum,
        int maximum,
        int direction,
        int? maxVehicles = null,
        int clearAheadCells = 1)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(laneId);
        if (laneId.Length > 128
            || laneId.Any(char.IsControl)
            || !string.Equals(
                laneId,
                laneId.Trim(),
                StringComparison.Ordinal))
        {
            throw new ArgumentException(
                "固定车道标识必须规范、非空、无控制字符且不超过 128 个字符。",
                nameof(laneId));
        }
        if (!Enum.IsDefined(axis)
            || coordinate < 0
            || minimum < 0
            || maximum < minimum
            || direction is not (-1 or 1)
            || maxVehicles is < 1
            || clearAheadCells is < 1 or > 16)
        {
            throw new ArgumentException(
                "固定车道必须具有已定义轴、非负范围，方向只能为 -1 或 1。",
                nameof(axis));
        }

        LaneId = laneId;
        Axis = axis;
        Coordinate = coordinate;
        Minimum = minimum;
        Maximum = maximum;
        Direction = direction;
        MaxVehicles = maxVehicles ?? int.MaxValue;
        ClearAheadCells = clearAheadCells;
    }

    public string LaneId { get; }

    public FixedTrafficLaneAxis Axis { get; }

    public int Coordinate { get; }

    public int Minimum { get; }

    public int Maximum { get; }

    public int Direction { get; }

    public int MaxVehicles { get; }

    public int ClearAheadCells { get; }

    public bool Contains(GridPosition cell) =>
        Axis == FixedTrafficLaneAxis.Column
            ? cell.Column == Coordinate
              && cell.Row >= Minimum
              && cell.Row <= Maximum
            : cell.Row == Coordinate
              && cell.Column >= Minimum
              && cell.Column <= Maximum;

    public GridPosition CellAt(int offset)
    {
        if (offset < Minimum || offset > Maximum)
        {
            throw new ArgumentOutOfRangeException(
                nameof(offset),
                offset,
                "固定车道内的偏移超出声明范围。");
        }

        return Axis == FixedTrafficLaneAxis.Column
            ? new GridPosition(offset, Coordinate)
            : new GridPosition(Coordinate, offset);
    }
}

/// <summary>
/// 地图版本声明的一个交叉资源。容量按已获准占用该资源格的机器人计数。
/// </summary>
public sealed class TrafficCrossingResource
{
    public TrafficCrossingResource(
        string crossingId,
        IEnumerable<GridPosition> cells,
        int capacity)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(crossingId);
        ArgumentNullException.ThrowIfNull(cells);
        GridPosition[] snapshot = cells
            .OrderBy(cell => cell.Row)
            .ThenBy(cell => cell.Column)
            .ToArray();
        if (crossingId.Length > 128
            || crossingId.Any(char.IsControl)
            || !string.Equals(
                crossingId,
                crossingId.Trim(),
                StringComparison.Ordinal)
            || snapshot.Length == 0
            || snapshot.Any(cell =>
                cell.Row < 0 || cell.Column < 0)
            || snapshot.Distinct().Count() != snapshot.Length
            || capacity < 1
            || capacity > snapshot.Length)
        {
            throw new ArgumentException(
                "交叉资源必须具有规范标识、非空且不重复的非负格，容量必须在 1..资源格数内。",
                nameof(cells));
        }

        CrossingId = crossingId;
        Cells = Array.AsReadOnly(snapshot);
        Capacity = capacity;
    }

    public string CrossingId { get; }

    public IReadOnlyList<GridPosition> Cells { get; }

    public int Capacity { get; }

    public bool Contains(GridPosition cell) =>
        Cells.Contains(cell);
}

/// <summary>
/// 与具体地图绑定的不可变交通布局。仅描述静态结构和资源容量，不持有运行期状态。
/// </summary>
public sealed class MapTrafficLayout
{
    public const string FingerprintAlgorithm = "SHA-256";

    private readonly Dictionary<
        (FixedTrafficLaneAxis Axis, int Coordinate),
        IReadOnlyList<FixedTrafficLane>> _lanesByPosition;
    private readonly Dictionary<GridPosition, TrafficCrossingResource>
        _crossingsByCell;

    public MapTrafficLayout(
        GridMap map,
        IEnumerable<FixedTrafficLane> lanes,
        IEnumerable<TrafficCrossingResource> crossings)
    {
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(lanes);
        ArgumentNullException.ThrowIfNull(crossings);
        FixedTrafficLane?[] inputLanes = lanes
            .Select(lane => (FixedTrafficLane?)lane)
            .ToArray();
        TrafficCrossingResource?[] inputCrossings = crossings
            .Select(crossing =>
                (TrafficCrossingResource?)crossing)
            .ToArray();
        if (inputLanes.Length == 0
            || inputLanes.Any(lane => lane is null)
            || inputCrossings.Any(crossing => crossing is null))
        {
            throw new ArgumentException(
                "固定交通布局必须包含至少一条非 null 车道，且不得包含 null 资源。");
        }
        FixedTrafficLane[] laneSnapshot = inputLanes
            .Cast<FixedTrafficLane>()
            .OrderBy(lane => lane.Axis)
            .ThenBy(lane => lane.Coordinate)
            .ThenBy(lane => lane.LaneId, StringComparer.Ordinal)
            .ToArray();
        TrafficCrossingResource[] crossingSnapshot =
            inputCrossings
                .Cast<TrafficCrossingResource>()
                .OrderBy(
                    crossing => crossing.CrossingId,
                    StringComparer.Ordinal)
                .ToArray();

        if (laneSnapshot
                .GroupBy(lane => lane.LaneId, StringComparer.Ordinal)
                .Any(group => group.Count() > 1)
            || laneSnapshot
                .GroupBy(lane => (lane.Axis, lane.Coordinate))
                .Any(group =>
                {
                    FixedTrafficLane[] ranges = group
                        .OrderBy(lane => lane.Minimum)
                        .ToArray();
                    return ranges.Skip(1).Where((lane, index) =>
                            lane.Minimum <=
                            ranges[index].Maximum)
                        .Any();
                })
            || crossingSnapshot
                .GroupBy(
                    crossing => crossing.CrossingId,
                    StringComparer.Ordinal)
                .Any(group => group.Count() > 1))
        {
            throw new ArgumentException(
                "固定交通布局必须包含至少一条车道；车道标识不得重复，同轴同序号车道不得重叠，交叉资源标识也必须唯一。");
        }

        _lanesByPosition = new Dictionary<
            (FixedTrafficLaneAxis Axis, int Coordinate),
            IReadOnlyList<FixedTrafficLane>>();
        foreach (FixedTrafficLane lane in laneSnapshot)
        {
            bool outsideDeclaredAxis =
                lane.Axis == FixedTrafficLaneAxis.Column
                    ? lane.Coordinate >= map.Columns
                      || lane.Maximum >= map.Rows
                    : lane.Coordinate >= map.Rows
                      || lane.Maximum >= map.Columns;
            if (outsideDeclaredAxis)
            {
                throw new ArgumentException(
                    $"固定车道 {lane.LaneId} 的坐标范围超出地图。",
                    nameof(lanes));
            }
            foreach (int offset in Enumerable.Range(
                         lane.Minimum,
                         lane.Maximum - lane.Minimum + 1))
            {
                GridPosition cell = lane.CellAt(offset);
                if (!map.IsWalkable(cell))
                {
                    throw new ArgumentException(
                        $"固定车道 {lane.LaneId} 包含越界或障碍格 {cell}。",
                        nameof(lanes));
                }
            }
            (FixedTrafficLaneAxis Axis, int Coordinate) position =
                (lane.Axis, lane.Coordinate);
            if (!_lanesByPosition.TryGetValue(
                    position,
                    out IReadOnlyList<FixedTrafficLane>? ranges))
            {
                ranges = laneSnapshot
                    .Where(candidate =>
                        candidate.Axis == lane.Axis
                        && candidate.Coordinate ==
                            lane.Coordinate)
                    .ToArray();
                _lanesByPosition.Add(position, ranges);
            }
        }

        _crossingsByCell =
            new Dictionary<GridPosition, TrafficCrossingResource>();
        foreach (TrafficCrossingResource crossing in crossingSnapshot)
        {
            foreach (GridPosition cell in crossing.Cells)
            {
                if (!map.IsWalkable(cell))
                {
                    throw new ArgumentException(
                        $"交叉资源 {crossing.CrossingId} 包含越界或障碍格 {cell}。",
                        nameof(crossings));
                }
                if (!_crossingsByCell.TryAdd(cell, crossing))
                {
                    throw new ArgumentException(
                        $"交叉资源 {crossing.CrossingId} 与另一资源重叠于 {cell}；当前契约不允许多资源嵌套。",
                        nameof(crossings));
                }
            }
        }

        Map = map;
        MapFingerprint = GridMapFingerprint.Compute(map);
        LayoutFingerprint = ComputeLayoutFingerprint(
            laneSnapshot,
            crossingSnapshot);
        ForbiddenTransitions = BuildForbiddenTransitions(
            laneSnapshot);
        Lanes = Array.AsReadOnly(laneSnapshot);
        Crossings = Array.AsReadOnly(crossingSnapshot);
    }

    public GridMap Map { get; }

    public string MapFingerprint { get; }

    public string LayoutFingerprint { get; }

    public IReadOnlySet<(
        GridPosition From,
        GridPosition To)> ForbiddenTransitions { get; }

    public IReadOnlyList<FixedTrafficLane> Lanes { get; }

    public IReadOnlyList<TrafficCrossingResource> Crossings { get; }

    public bool TryGetCrossing(
        GridPosition cell,
        out TrafficCrossingResource? crossing) =>
        _crossingsByCell.TryGetValue(cell, out crossing);

    /// <summary>
    /// 判断一次相邻移动是否违反覆盖它的固定车道方向。未受固定车道约束的移动返回 true。
    /// </summary>
    public bool IsTransitionAllowed(
        GridPosition from,
        GridPosition to)
    {
        int rowDelta = to.Row - from.Row;
        int columnDelta = to.Column - from.Column;
        FixedTrafficLaneAxis axis;
        int coordinate;
        int delta;
        if (rowDelta == 0 && Math.Abs(columnDelta) == 1)
        {
            axis = FixedTrafficLaneAxis.Row;
            coordinate = from.Row;
            delta = columnDelta;
        }
        else if (columnDelta == 0 && Math.Abs(rowDelta) == 1)
        {
            axis = FixedTrafficLaneAxis.Column;
            coordinate = from.Column;
            delta = rowDelta;
        }
        else
        {
            return true;
        }

        if (!_lanesByPosition.TryGetValue(
                (axis, coordinate),
                out IReadOnlyList<FixedTrafficLane>? lanes))
        {
            return true;
        }
        FixedTrafficLane? lane = lanes.FirstOrDefault(
            candidate =>
                candidate.Contains(from)
                && candidate.Contains(to));
        if (lane is null)
        {
            return true;
        }
        return lane.Direction == Math.Sign(delta);
    }

    /// <summary>返回覆盖一次相邻移动的固定车道；未受约束时返回 false。</summary>
    public bool TryGetLaneForTransition(
        GridPosition from,
        GridPosition to,
        out FixedTrafficLane? lane)
    {
        lane = null;
        int rowDelta = to.Row - from.Row;
        int columnDelta = to.Column - from.Column;
        FixedTrafficLaneAxis axis;
        int coordinate;
        if (rowDelta == 0 && Math.Abs(columnDelta) == 1)
        {
            axis = FixedTrafficLaneAxis.Row;
            coordinate = from.Row;
        }
        else if (columnDelta == 0 && Math.Abs(rowDelta) == 1)
        {
            axis = FixedTrafficLaneAxis.Column;
            coordinate = from.Column;
        }
        else
        {
            return false;
        }
        if (!_lanesByPosition.TryGetValue(
                (axis, coordinate),
                out IReadOnlyList<FixedTrafficLane>? candidates))
        {
            return false;
        }
        lane = candidates.FirstOrDefault(candidate =>
            candidate.Contains(from)
            && candidate.Contains(to));
        return lane is not null;
    }

    public bool IsRouteAllowed(IReadOnlyList<GridPosition> cells)
    {
        ArgumentNullException.ThrowIfNull(cells);
        for (int index = 1; index < cells.Count; index++)
        {
            if (!IsTransitionAllowed(
                    cells[index - 1],
                    cells[index]))
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>
    /// 返回在固定方向约束下不能从全部可通行格往返到达的格。
    /// 该检查只验证静态有向拓扑，不代替场景站点可达性和运行实验。
    /// </summary>
    public IReadOnlyList<GridPosition>
        FindCellsOutsideStronglyConnectedComponent()
    {
        GridPosition[] walkable = Enumerable
            .Range(0, Map.Rows)
            .SelectMany(row => Enumerable
                .Range(0, Map.Columns)
                .Select(column =>
                    new GridPosition(row, column)))
            .Where(Map.IsWalkable)
            .ToArray();
        if (walkable.Length <= 1)
        {
            return Array.Empty<GridPosition>();
        }

        HashSet<GridPosition> forward =
            Reachable(walkable[0], reverse: false);
        HashSet<GridPosition> backward =
            Reachable(walkable[0], reverse: true);
        return Array.AsReadOnly(walkable
            .Where(cell =>
                !forward.Contains(cell)
                || !backward.Contains(cell))
            .ToArray());
    }

    private static string ComputeLayoutFingerprint(
        IReadOnlyList<FixedTrafficLane> lanes,
        IReadOnlyList<TrafficCrossingResource> crossings)
    {
        var canonical = new StringBuilder();
        canonical.Append("lanes=")
            .Append(lanes.Count)
            .Append('|');
        foreach (FixedTrafficLane lane in lanes
                     .OrderBy(
                         lane => lane.LaneId,
                         StringComparer.Ordinal))
        {
            AppendField(canonical, lane.LaneId);
            canonical.Append((int)lane.Axis)
                .Append(',')
                .Append(lane.Coordinate.ToString(
                    CultureInfo.InvariantCulture))
                .Append(',')
                .Append(lane.Minimum.ToString(
                    CultureInfo.InvariantCulture))
                .Append(',')
                .Append(lane.Maximum.ToString(
                    CultureInfo.InvariantCulture))
                .Append(',')
                .Append(lane.Direction.ToString(
                    CultureInfo.InvariantCulture))
                .Append(',')
                .Append(lane.MaxVehicles.ToString(
                    CultureInfo.InvariantCulture))
                .Append(',')
                .Append(lane.ClearAheadCells.ToString(
                    CultureInfo.InvariantCulture))
                .Append(';');
        }
        canonical.Append("crossings=")
            .Append(crossings.Count)
            .Append('|');
        foreach (TrafficCrossingResource crossing in crossings
                     .OrderBy(
                         crossing => crossing.CrossingId,
                         StringComparer.Ordinal))
        {
            AppendField(canonical, crossing.CrossingId);
            canonical.Append(crossing.Capacity.ToString(
                    CultureInfo.InvariantCulture))
                .Append('|')
                .Append(crossing.Cells.Count)
                .Append('|');
            foreach (GridPosition cell in crossing.Cells)
            {
                canonical.Append(cell.Row.ToString(
                        CultureInfo.InvariantCulture))
                    .Append(',')
                    .Append(cell.Column.ToString(
                        CultureInfo.InvariantCulture))
                    .Append(';');
            }
        }

        return Convert.ToHexString(
                SHA256.HashData(
                    Encoding.UTF8.GetBytes(
                        canonical.ToString())))
            .ToLowerInvariant();
    }

    private static FrozenSet<(
        GridPosition From,
        GridPosition To)> BuildForbiddenTransitions(
            IReadOnlyList<FixedTrafficLane> lanes)
    {
        var forbidden = new HashSet<(
            GridPosition From,
            GridPosition To)>();
        foreach (FixedTrafficLane lane in lanes)
        {
            for (int offset = lane.Minimum;
                 offset < lane.Maximum;
                 offset++)
            {
                GridPosition first = lane.CellAt(offset);
                GridPosition second = lane.CellAt(offset + 1);
                forbidden.Add(lane.Direction == 1
                    ? (second, first)
                    : (first, second));
            }
        }
        return forbidden.ToFrozenSet();
    }

    private static void AppendField(
        StringBuilder canonical,
        string value)
    {
        canonical.Append(value.Length.ToString(
                CultureInfo.InvariantCulture))
            .Append(':')
            .Append(value)
            .Append('|');
    }

    private HashSet<GridPosition> Reachable(
        GridPosition start,
        bool reverse)
    {
        var visited = new HashSet<GridPosition> { start };
        var pending = new Queue<GridPosition>();
        pending.Enqueue(start);
        while (pending.Count > 0)
        {
            GridPosition current = pending.Dequeue();
            foreach (GridPosition next in Neighbors(current))
            {
                if (!Map.IsWalkable(next)
                    || visited.Contains(next)
                    || !(reverse
                        ? IsTransitionAllowed(next, current)
                        : IsTransitionAllowed(current, next)))
                {
                    continue;
                }
                visited.Add(next);
                pending.Enqueue(next);
            }
        }
        return visited;
    }

    private static IEnumerable<GridPosition> Neighbors(
        GridPosition cell)
    {
        yield return new GridPosition(
            cell.Row - 1,
            cell.Column);
        yield return new GridPosition(
            cell.Row + 1,
            cell.Column);
        yield return new GridPosition(
            cell.Row,
            cell.Column - 1);
        yield return new GridPosition(
            cell.Row,
            cell.Column + 1);
    }
}
