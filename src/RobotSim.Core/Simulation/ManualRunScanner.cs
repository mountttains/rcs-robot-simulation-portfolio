using RobotSim.Core.Map;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Simulation;

/// <summary>一次手动直线扫描得到的格序列、可达距离和阻塞事实。</summary>
internal readonly record struct ManualSweptRun(
    List<GridPosition> Cells,
    GridPosition EndCell,
    double ReachableMeters,
    string? BlockingReason,
    string? BlockingRobotId);

/// <summary>
/// 扫描手动前进或人工直连经过的格。
/// </summary>
/// <remarks>
/// 扫描只读取地图和交通占用，不修改执行状态；许可申请仍由调用方决定。
/// </remarks>
internal sealed class ManualRunScanner
{
    /// <summary>
    /// 判定「同时跨行跨列」的容差，单位米。
    /// </summary>
    private const double BoundaryToleranceMeters = 1e-9;

    public ManualSweptRun TraceRun(
        GridMap map,
        ITrafficPolicy traffic,
        WorldPosition origin,
        (double X, double Y) unitDirection,
        double maxDistanceMeters,
        string robotId)
    {
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(traffic);
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);

        var cells = new List<GridPosition>();
        if (!(maxDistanceMeters > 0.0) || !double.IsFinite(maxDistanceMeters))
        {
            return new ManualSweptRun(
                cells,
                default,
                0.0,
                "行程长度必须是有限正数",
                null);
        }

        if (!TryNormalizeDirection(
                unitDirection,
                out double dirX,
                out double dirY))
        {
            return new ManualSweptRun(
                cells,
                default,
                0.0,
                "方向向量必须有限且非零",
                null);
        }

        if (!map.TryGetCell(origin, out GridPosition startCell))
        {
            return new ManualSweptRun(
                cells,
                default,
                0.0,
                "起点在地图范围之外",
                null);
        }

        if (!map.IsWalkable(startCell))
        {
            return new ManualSweptRun(
                cells,
                startCell,
                0.0,
                $"起点格 {startCell.Row}行{startCell.Column}列 不可通行",
                null);
        }

        double cellSize = map.CellSizeMeters;
        int row = startCell.Row;
        int column = startCell.Column;
        int stepRow = dirY > 0.0 ? 1 : dirY < 0.0 ? -1 : 0;
        int stepColumn = dirX > 0.0 ? 1 : dirX < 0.0 ? -1 : 0;

        double tMaxRow = double.PositiveInfinity;
        double tDeltaRow = double.PositiveInfinity;
        if (stepRow != 0)
        {
            double nextRowBoundary = (stepRow > 0 ? row + 1 : row) * cellSize;
            tMaxRow = (nextRowBoundary - origin.YMeters) / dirY;
            tDeltaRow = cellSize / Math.Abs(dirY);
        }

        double tMaxColumn = double.PositiveInfinity;
        double tDeltaColumn = double.PositiveInfinity;
        if (stepColumn != 0)
        {
            double nextColumnBoundary = (stepColumn > 0 ? column + 1 : column) * cellSize;
            tMaxColumn = (nextColumnBoundary - origin.XMeters) / dirX;
            tDeltaColumn = cellSize / Math.Abs(dirX);
        }

        var seen = new HashSet<GridPosition> { startCell };
        cells.Add(startCell);

        GridPosition endCell = startCell;
        string? stopReason = null;
        string? blockingRobotId = null;

        while (true)
        {
            bool crossRow;
            bool crossColumn;
            double boundaryDistance;
            if (tMaxRow < tMaxColumn - BoundaryToleranceMeters)
            {
                crossRow = true;
                crossColumn = false;
                boundaryDistance = tMaxRow;
            }
            else if (tMaxColumn < tMaxRow - BoundaryToleranceMeters)
            {
                crossRow = false;
                crossColumn = true;
                boundaryDistance = tMaxColumn;
            }
            else
            {
                crossRow = true;
                crossColumn = true;
                boundaryDistance = Math.Min(tMaxRow, tMaxColumn);
            }

            if (boundaryDistance > maxDistanceMeters + BoundaryToleranceMeters)
            {
                break;
            }

            int nextRow = row + (crossRow ? stepRow : 0);
            int nextColumn = column + (crossColumn ? stepColumn : 0);
            var stepCells = new List<GridPosition>(3)
            {
                new(nextRow, nextColumn),
            };
            if (crossRow && crossColumn)
            {
                stepCells.Add(new GridPosition(nextRow, column));
                stepCells.Add(new GridPosition(row, nextColumn));
            }

            foreach (GridPosition cell in stepCells)
            {
                if (!map.IsWalkable(cell))
                {
                    stopReason = $"前方 {cell.Row}行{cell.Column}列 不可通行";
                    break;
                }

                string? owner = traffic.Table.GetOwner(cell);
                if (owner is not null &&
                    !string.Equals(owner, robotId, StringComparison.Ordinal))
                {
                    stopReason = $"{owner} 占用了 {cell.Row}行{cell.Column}列";
                    blockingRobotId = owner;
                    break;
                }
            }

            if (stopReason is not null)
            {
                break;
            }

            foreach (GridPosition cell in stepCells)
            {
                if (seen.Add(cell))
                {
                    cells.Add(cell);
                }
            }

            row = nextRow;
            column = nextColumn;
            endCell = new GridPosition(row, column);
            if (crossRow)
            {
                tMaxRow += tDeltaRow;
            }

            if (crossColumn)
            {
                tMaxColumn += tDeltaColumn;
            }
        }

        double reachable = endCell == startCell
            ? maxDistanceMeters
            : Math.Min(
                maxDistanceMeters,
                Math.Max(
                    0.0,
                    ProjectOnto(
                        origin,
                        (dirX, dirY),
                        map.GetCellCenter(endCell))));
        return new ManualSweptRun(
            cells,
            endCell,
            reachable,
            stopReason,
            blockingRobotId);
    }

    private static bool TryNormalizeDirection(
        (double X, double Y) direction,
        out double normalizedX,
        out double normalizedY)
    {
        normalizedX = 0.0;
        normalizedY = 0.0;
        if (!double.IsFinite(direction.X) ||
            !double.IsFinite(direction.Y))
        {
            return false;
        }

        double scale = Math.Max(
            Math.Abs(direction.X),
            Math.Abs(direction.Y));
        if (!(scale > 0.0))
        {
            return false;
        }

        double scaledX = direction.X / scale;
        double scaledY = direction.Y / scale;
        double length = Math.Sqrt(
            (scaledX * scaledX) + (scaledY * scaledY));
        if (!double.IsFinite(length) || !(length > 0.0))
        {
            return false;
        }

        normalizedX = scaledX / length;
        normalizedY = scaledY / length;
        return true;
    }

    private static double ProjectOnto(
        WorldPosition origin,
        (double X, double Y) direction,
        WorldPosition target)
    {
        if (!TryNormalizeDirection(
                direction,
                out double normalizedX,
                out double normalizedY))
        {
            return 0.0;
        }

        double offsetX = target.XMeters - origin.XMeters;
        double offsetY = target.YMeters - origin.YMeters;
        return (offsetX * normalizedX) + (offsetY * normalizedY);
    }
}
