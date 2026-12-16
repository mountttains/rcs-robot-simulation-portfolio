using RobotSim.Core.Map;

namespace RobotSim.Core.Pathfinding;

/// <summary>
/// 将阶梯路线压缩为同长度或更短的无碰撞直段折线。
/// </summary>
internal static class PathSmoother
{
    /// <summary>
    /// 交通安全平滑：除完整目标代价不退化外，不允许捷径首次引入带动态拥堵惩罚的格。
    /// </summary>
    internal static IReadOnlyList<GridPosition>
        SimplifyWithTrafficSafety(
            PathPlanningRequest request,
            IReadOnlyList<GridPosition> path)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(path);
        if (request.ForbiddenTransitions is { Count: > 0 })
        {
            return path;
        }

        IReadOnlyList<GridPosition> simplified =
            SimplifyWithoutObjectiveRegression(request, path);
        if (simplified.SequenceEqual(path) ||
            request.CellPenalties is not { Count: > 0 } penalties)
        {
            return simplified;
        }

        HashSet<GridPosition> originalCells = path.ToHashSet();
        return simplified.Any(cell =>
            penalties.GetValueOrDefault(cell) > 0 &&
            !originalCells.Contains(cell))
            ? path
            : simplified;
    }

    /// <summary>
    /// 在不抬高完整路径目标函数的前提下，把阶梯路线压缩为更少直段。
    /// </summary>
    /// <remarks>
    /// 几何上更少转向的捷径可能穿过更高拥堵代价的格。这里以请求中的完整目标函数
    /// 为准，只有平滑候选的代价不高于原路径时才接受，避免后处理把交通选择改坏。
    /// </remarks>
    public static IReadOnlyList<GridPosition> SimplifyWithoutObjectiveRegression(
        PathPlanningRequest request,
        IReadOnlyList<GridPosition> path)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(path);
        if (request.ForbiddenTransitions is { Count: > 0 })
        {
            return path;
        }

        IReadOnlyList<GridPosition> simplified = Simplify(
            request.Map,
            path,
            request.BlockedCells);
        if (simplified.SequenceEqual(path))
        {
            return path;
        }

        int originalObjective = PathCostModel.EvaluatePathCost(
            request,
            path);
        int simplifiedObjective = PathCostModel.EvaluatePathCost(
            request,
            simplified);
        return simplifiedObjective <= originalObjective
            ? simplified
            : path;
    }

    public static IReadOnlyList<GridPosition> Simplify(
        GridMap map,
        IReadOnlyList<GridPosition> path,
        IReadOnlySet<GridPosition>? hardBlocked)
    {
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(path);
        if (path.Count <= 2)
        {
            return path;
        }

        var result = new List<GridPosition>(path.Count)
        {
            path[0],
        };
        int currentIndex = 0;
        while (currentIndex < path.Count - 1)
        {
            int bestEndIndex = currentIndex + 1;
            IReadOnlyList<GridPosition>? bestSegment = null;
            int bestTurns = int.MaxValue;
            for (int candidateIndex = path.Count - 1;
                 candidateIndex > currentIndex;
                 candidateIndex--)
            {
                if (!TryCreateAxisAlignedSegment(
                        map,
                        path[currentIndex],
                        path[candidateIndex],
                        hardBlocked,
                        out IReadOnlyList<GridPosition> horizontalFirst,
                        out IReadOnlyList<GridPosition> verticalFirst))
                {
                    continue;
                }

                GridPosition? previous = result.Count >= 2
                    ? result[^2]
                    : null;
                int horizontalTurns = CountTurns(
                    previous,
                    result[^1],
                    horizontalFirst);
                int verticalTurns = CountTurns(
                    previous,
                    result[^1],
                    verticalFirst);
                IReadOnlyList<GridPosition> candidate =
                    verticalTurns < horizontalTurns
                        ? verticalFirst
                        : horizontalFirst;
                int turns = Math.Min(horizontalTurns, verticalTurns);
                if (turns > bestTurns)
                {
                    continue;
                }

                bestEndIndex = candidateIndex;
                bestSegment = candidate;
                bestTurns = turns;
                break;
            }

            if (bestSegment is null)
            {
                bestSegment = new[] { path[currentIndex + 1] };
            }

            result.AddRange(bestSegment.Skip(1));
            currentIndex = bestEndIndex;
        }

        return Array.AsReadOnly(result.ToArray());
    }

    private static bool TryCreateAxisAlignedSegment(
        GridMap map,
        GridPosition start,
        GridPosition goal,
        IReadOnlySet<GridPosition>? hardBlocked,
        out IReadOnlyList<GridPosition> horizontalFirst,
        out IReadOnlyList<GridPosition> verticalFirst)
    {
        horizontalFirst = BuildLPath(
            start,
            goal,
            horizontalFirst: true);
        verticalFirst = BuildLPath(
            start,
            goal,
            horizontalFirst: false);
        bool horizontalSafe = IsSafe(horizontalFirst);
        bool verticalSafe = IsSafe(verticalFirst);
        if (!horizontalSafe && !verticalSafe)
        {
            return false;
        }

        if (!horizontalSafe)
        {
            horizontalFirst = verticalFirst;
        }
        else if (!verticalSafe)
        {
            verticalFirst = horizontalFirst;
        }

        return true;

        bool IsSafe(IReadOnlyList<GridPosition> cells)
        {
            for (int index = 1; index < cells.Count; index++)
            {
                GridPosition cell = cells[index];
                if (!map.IsWalkable(cell)
                    || index < cells.Count - 1 &&
                    hardBlocked?.Contains(cell) == true)
                {
                    return false;
                }
            }

            return true;
        }
    }

    private static IReadOnlyList<GridPosition> BuildLPath(
        GridPosition start,
        GridPosition goal,
        bool horizontalFirst)
    {
        var cells = new List<GridPosition>
        {
            start,
        };
        int row = start.Row;
        int column = start.Column;
        int rowStep = Math.Sign(goal.Row - row);
        int columnStep = Math.Sign(goal.Column - column);

        if (horizontalFirst)
        {
            while (column != goal.Column)
            {
                column += columnStep;
                cells.Add(new GridPosition(row, column));
            }

            while (row != goal.Row)
            {
                row += rowStep;
                cells.Add(new GridPosition(row, column));
            }
        }
        else
        {
            while (row != goal.Row)
            {
                row += rowStep;
                cells.Add(new GridPosition(row, column));
            }

            while (column != goal.Column)
            {
                column += columnStep;
                cells.Add(new GridPosition(row, column));
            }
        }

        return cells;
    }

    private static int CountTurns(
        GridPosition? previousCell,
        GridPosition currentCell,
        IReadOnlyList<GridPosition> nextCells)
    {
        int? incoming = previousCell is { } previous
            ? Direction(previous, currentCell)
            : null;
        int turns = 0;
        GridPosition cursor = currentCell;
        foreach (GridPosition next in nextCells.Skip(1))
        {
            int? outgoing = Direction(cursor, next);
            if (incoming is not null &&
                outgoing is not null &&
                incoming != outgoing)
            {
                turns++;
            }

            incoming = outgoing ?? incoming;
            cursor = next;
        }

        return turns;
    }

    private static int? Direction(
        GridPosition from,
        GridPosition to)
    {
        if (to.Row == from.Row - 1 && to.Column == from.Column)
        {
            return 0;
        }

        if (to.Row == from.Row && to.Column == from.Column + 1)
        {
            return 1;
        }

        if (to.Row == from.Row + 1 && to.Column == from.Column)
        {
            return 2;
        }

        if (to.Row == from.Row && to.Column == from.Column - 1)
        {
            return 3;
        }

        return null;
    }
}
