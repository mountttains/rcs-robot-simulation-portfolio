using RobotSim.Core.Map;
using RobotSim.Core.Pathfinding;

namespace RobotSim.Core.Traffic;

/// <summary>从入口前格开始、进入单向车道后有限反向并从侧向驶出的局部尾段。</summary>
public sealed record FixedLaneExemptionSuffix
{
    public FixedLaneExemptionSuffix(
        string laneId,
        int exemptDirection,
        IReadOnlyList<GridPosition> cells,
        int reverseCellCount)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(laneId);
        ArgumentNullException.ThrowIfNull(cells);
        if (cells.Count < 3 || reverseCellCount < 1)
        {
            throw new ArgumentException(
                "豁免尾段必须包含入口前格、至少一次反向移动和出口格。");
        }
        LaneId = laneId;
        ExemptDirection = exemptDirection;
        Cells = Array.AsReadOnly(cells.ToArray());
        ReverseCellCount = reverseCellCount;
    }

    public string LaneId { get; }

    public int ExemptDirection { get; }

    public IReadOnlyList<GridPosition> Cells { get; }

    public int ReverseCellCount { get; }

    public GridPosition PreEntryCell => Cells[0];

    public GridPosition ExitCell => Cells[^1];
}

/// <summary>
/// 枚举从当前入口前格出发的有限反向尾段。这里只生成几何候选，不授予许可，
/// 也不判断当前是否已有车辆或许可占用目标车道。
/// </summary>
public static class FixedLaneExemptionSuffixes
{
    public const string CandidateId = "fixed-lane-exemption";
    public const string CandidateSource = "fixed-lane-exemption-suffix";

    public static IReadOnlyList<FixedLaneExemptionSuffix> Enumerate(
        MapTrafficLayout layout,
        GridPosition preEntryCell,
        int maxConsecutiveReverseCells)
    {
        ArgumentNullException.ThrowIfNull(layout);
        if (maxConsecutiveReverseCells is < 1 or > 16)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxConsecutiveReverseCells),
                maxConsecutiveReverseCells,
                "固定车道豁免距离必须在 1..16 格内。");
        }
        if (!layout.Map.IsWalkable(preEntryCell))
        {
            return Array.Empty<FixedLaneExemptionSuffix>();
        }

        var suffixes = new List<FixedLaneExemptionSuffix>();
        foreach (FixedTrafficLane lane in layout.Lanes)
        {
            if (lane.Contains(preEntryCell))
            {
                continue;
            }
            if (lane.Axis == FixedTrafficLaneAxis.Column)
            {
                EnumerateColumnLane(
                    layout,
                    lane,
                    preEntryCell,
                    maxConsecutiveReverseCells,
                    suffixes);
            }
            else
            {
                EnumerateRowLane(
                    layout,
                    lane,
                    preEntryCell,
                    maxConsecutiveReverseCells,
                    suffixes);
            }
        }
        return Array.AsReadOnly(suffixes
            .OrderBy(suffix => suffix.LaneId, StringComparer.Ordinal)
            .ThenBy(suffix => suffix.ReverseCellCount)
            .ThenBy(suffix => suffix.ExitCell.Row)
            .ThenBy(suffix => suffix.ExitCell.Column)
            .ToArray());
    }

    /// <summary>把布局内全部合法局部尾段展开为搜索可消费的来源索引宏转移。</summary>
    public static IReadOnlyDictionary<
        GridPosition,
        IReadOnlyList<PathMacroTransition>> BuildMacroTransitions(
            MapTrafficLayout layout,
            int maxConsecutiveReverseCells)
    {
        ArgumentNullException.ThrowIfNull(layout);
        var byOrigin =
            new Dictionary<GridPosition, List<PathMacroTransition>>();
        foreach (FixedTrafficLane lane in layout.Lanes)
        {
            for (int offset = lane.Minimum;
                 offset <= lane.Maximum;
                 offset++)
            {
                GridPosition entry = lane.CellAt(offset);
                if (!layout.Map.IsWalkable(entry))
                {
                    continue;
                }
                foreach (int sign in new[] { -1, 1 })
                {
                    GridPosition preEntry =
                        lane.Axis == FixedTrafficLaneAxis.Column
                            ? new GridPosition(
                                entry.Row,
                                entry.Column + sign)
                            : new GridPosition(
                                entry.Row + sign,
                                entry.Column);
                    foreach (FixedLaneExemptionSuffix suffix in
                             Enumerate(
                                 layout,
                                 preEntry,
                                 maxConsecutiveReverseCells))
                    {
                        if (!string.Equals(
                                suffix.LaneId,
                                lane.LaneId,
                                StringComparison.Ordinal))
                        {
                            continue;
                        }
                        if (!byOrigin.TryGetValue(
                                suffix.PreEntryCell,
                                out List<PathMacroTransition>? transitions))
                        {
                            transitions =
                                new List<PathMacroTransition>();
                            byOrigin.Add(
                                suffix.PreEntryCell,
                                transitions);
                        }
                        if (transitions.Any(existing =>
                                existing.To == suffix.ExitCell
                                && existing.Cells.SequenceEqual(
                                    suffix.Cells)))
                        {
                            continue;
                        }
                        transitions.Add(new PathMacroTransition(
                            suffix.PreEntryCell,
                            suffix.ExitCell,
                            suffix.Cells));
                    }
                }
            }
        }

        return byOrigin.ToDictionary(
            pair => pair.Key,
            pair => (IReadOnlyList<PathMacroTransition>)
                Array.AsReadOnly(pair.Value
                    .OrderBy(
                        transition => transition.To.Row)
                    .ThenBy(
                        transition => transition.To.Column)
                    .ThenBy(
                        transition => transition.Cells.Count)
                    .ToArray()));
    }

    private static void EnumerateColumnLane(
        MapTrafficLayout layout,
        FixedTrafficLane lane,
        GridPosition preEntryCell,
        int maxReverseCells,
        List<FixedLaneExemptionSuffix> results)
    {
        if (Math.Abs(preEntryCell.Column - lane.Coordinate) != 1
            || preEntryCell.Row < lane.Minimum
            || preEntryCell.Row > lane.Maximum)
        {
            return;
        }
        var entry = new GridPosition(
            preEntryCell.Row,
            lane.Coordinate);
        if (!layout.Map.IsWalkable(entry))
        {
            return;
        }

        var cells = new List<GridPosition>
        {
            preEntryCell,
            entry,
        };
        int exemptDirection = -lane.Direction;
        for (int reverse = 1; reverse <= maxReverseCells; reverse++)
        {
            int row = preEntryCell.Row + reverse * exemptDirection;
            if (row < lane.Minimum || row > lane.Maximum)
            {
                break;
            }
            var laneCell = new GridPosition(row, lane.Coordinate);
            if (!layout.Map.IsWalkable(laneCell))
            {
                break;
            }
            cells.Add(laneCell);
            AddColumnExits(
                layout,
                lane,
                cells,
                reverse,
                results);
        }
    }

    private static void AddColumnExits(
        MapTrafficLayout layout,
        FixedTrafficLane lane,
        List<GridPosition> prefix,
        int reverseCellCount,
        List<FixedLaneExemptionSuffix> results)
    {
        GridPosition last = prefix[^1];
        foreach (int column in new[]
                 {
                     lane.Coordinate - 1,
                     lane.Coordinate + 1,
                 })
        {
            var exit = new GridPosition(last.Row, column);
            if (!layout.Map.IsWalkable(exit))
            {
                continue;
            }
            results.Add(new FixedLaneExemptionSuffix(
                lane.LaneId,
                -lane.Direction,
                prefix.Append(exit).ToArray(),
                reverseCellCount));
        }
    }

    private static void EnumerateRowLane(
        MapTrafficLayout layout,
        FixedTrafficLane lane,
        GridPosition preEntryCell,
        int maxReverseCells,
        List<FixedLaneExemptionSuffix> results)
    {
        if (Math.Abs(preEntryCell.Row - lane.Coordinate) != 1
            || preEntryCell.Column < lane.Minimum
            || preEntryCell.Column > lane.Maximum)
        {
            return;
        }
        var entry = new GridPosition(
            lane.Coordinate,
            preEntryCell.Column);
        if (!layout.Map.IsWalkable(entry))
        {
            return;
        }

        var cells = new List<GridPosition>
        {
            preEntryCell,
            entry,
        };
        int exemptDirection = -lane.Direction;
        for (int reverse = 1; reverse <= maxReverseCells; reverse++)
        {
            int column =
                preEntryCell.Column + reverse * exemptDirection;
            if (column < lane.Minimum || column > lane.Maximum)
            {
                break;
            }
            var laneCell = new GridPosition(
                lane.Coordinate,
                column);
            if (!layout.Map.IsWalkable(laneCell))
            {
                break;
            }
            cells.Add(laneCell);
            GridPosition last = cells[^1];
            foreach (int row in new[]
                     {
                         lane.Coordinate - 1,
                         lane.Coordinate + 1,
                     })
            {
                var exit = new GridPosition(row, last.Column);
                if (!layout.Map.IsWalkable(exit))
                {
                    continue;
                }
                results.Add(new FixedLaneExemptionSuffix(
                    lane.LaneId,
                    exemptDirection,
                    cells.Append(exit).ToArray(),
                    reverse));
            }
        }
    }
}
