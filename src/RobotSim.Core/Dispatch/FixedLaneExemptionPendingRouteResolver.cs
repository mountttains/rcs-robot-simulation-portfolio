using RobotSim.Core.Map;
using RobotSim.Core.Pathfinding;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Dispatch;

/// <summary>
/// 按机器人当前格枚举真实有限豁免尾段，再从尾段出口沿硬单向可通行转移规划到
/// 任务目标。候选只描述精确路线，许可与空间所有权仍由Gate/TRAF决定。
/// </summary>
public sealed class FixedLaneExemptionPendingRouteResolver(
    MapTrafficLayout layout,
    IPathPlanner pathPlanner,
    int maxConsecutiveReverseCells)
{
    private readonly MapTrafficLayout _layout =
        layout ?? throw new ArgumentNullException(nameof(layout));
    private readonly IPathPlanner _pathPlanner =
        pathPlanner ?? throw new ArgumentNullException(nameof(pathPlanner));
    private readonly int _maxConsecutiveReverseCells =
        maxConsecutiveReverseCells is >= 1 and <= 16
            ? maxConsecutiveReverseCells
            : throw new ArgumentOutOfRangeException(
                nameof(maxConsecutiveReverseCells));
    private readonly IReadOnlySet<(GridPosition From, GridPosition To)>
        _forbiddenTransitions = BuildForbiddenTransitions(layout);

    public bool CanReachWithoutExemption(
        GridPosition start,
        GridPosition goal) =>
        GetHardRouteLength(start, goal) >= 0;

    public int GetHardRouteLength(
        GridPosition start,
        GridPosition goal)
    {
        if (start == goal)
        {
            return 1;
        }
        PathResult path = _pathPlanner.Plan(
            new PathPlanningRequest(
                _layout.Map,
                start,
                goal,
                ForbiddenTransitions:
                    _forbiddenTransitions));
        return path.Success && path.Cells.Count > 0
            ? path.Cells.Count
            : -1;
    }

    public IReadOnlyList<IReadOnlyList<GridPosition>> Resolve(
        FixedLaneExemptionPendingDemand demand,
        string robotId,
        GridPosition robotCell)
    {
        ArgumentNullException.ThrowIfNull(demand);
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        var routes =
            new List<IReadOnlyList<GridPosition>>();
        var unique = new HashSet<string>(StringComparer.Ordinal);
        bool preferredAdded = false;
        if (demand.PreferredRoute is { Count: > 1 } preferred
            && preferred[0] == robotCell
            && preferred[^1] == demand.PickupCell)
        {
            IReadOnlyList<GridPosition> copy =
                Array.AsReadOnly(preferred.ToArray());
            routes.Add(copy);
            unique.Add(Signature(copy));
            preferredAdded = true;
        }
        foreach (FixedLaneExemptionSuffix suffix in
                 FixedLaneExemptionSuffixes.Enumerate(
                     _layout,
                     robotCell,
                     _maxConsecutiveReverseCells))
        {
            IReadOnlyList<GridPosition> route;
            if (suffix.ExitCell == demand.PickupCell)
            {
                route = suffix.Cells;
            }
            else
            {
                PathResult tail = _pathPlanner.Plan(
                    new PathPlanningRequest(
                        _layout.Map,
                        suffix.ExitCell,
                        demand.PickupCell,
                        ForbiddenTransitions:
                            _forbiddenTransitions));
                if (!tail.Success
                    || tail.Cells.Count == 0
                    || tail.Cells[0] != suffix.ExitCell
                    || tail.Cells[^1] != demand.PickupCell)
                {
                    continue;
                }
                route = suffix.Cells
                    .Concat(tail.Cells.Skip(1))
                    .ToArray();
            }
            string signature = Signature(route);
            if (unique.Add(signature))
            {
                routes.Add(Array.AsReadOnly(route.ToArray()));
            }
        }
        var ordered = new List<IReadOnlyList<GridPosition>>(
            routes.Count);
        if (preferredAdded)
        {
            ordered.Add(routes[0]);
        }
        ordered.AddRange(routes
            .Skip(preferredAdded ? 1 : 0)
            .OrderBy(route => route.Count));
        return Array.AsReadOnly(ordered.ToArray());
    }

    private static string Signature(
        IReadOnlyList<GridPosition> route) =>
        string.Join(
            ";",
            route.Select(cell => $"{cell.Row},{cell.Column}"));

    private static IReadOnlySet<(GridPosition From, GridPosition To)>
        BuildForbiddenTransitions(MapTrafficLayout layout)
    {
        var forbidden =
            new HashSet<(GridPosition From, GridPosition To)>();
        foreach (GridPosition from in EnumerateWalkable(layout.Map))
        {
            foreach ((int row, int column) in new[]
                     {
                         (1, 0),
                         (-1, 0),
                         (0, 1),
                         (0, -1),
                     })
            {
                GridPosition to =
                    new(from.Row + row, from.Column + column);
                if (layout.Map.IsWalkable(to)
                    && !layout.IsTransitionAllowed(from, to))
                {
                    forbidden.Add((from, to));
                }
            }
        }
        return forbidden;
    }

    private static IEnumerable<GridPosition> EnumerateWalkable(
        GridMap map)
    {
        for (int row = 0; row < map.Rows; row++)
        {
            for (int column = 0; column < map.Columns; column++)
            {
                var cell = new GridPosition(row, column);
                if (map.IsWalkable(cell))
                {
                    yield return cell;
                }
            }
        }
    }
}
