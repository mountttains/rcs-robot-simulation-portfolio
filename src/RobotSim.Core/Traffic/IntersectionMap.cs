using System.Collections.Frozen;
using RobotSim.Core.Map;

namespace RobotSim.Core.Traffic;

/// <summary>
/// 路口/瓶颈识别：标记未来交通策略可以单独处理的候选路口资源。
/// </summary>
/// <remarks>
/// <para>
/// 需求评审给的方案是「A* 寻路 + 类似十字路口交通管控的规则」。十字路口的本质是
/// **多方共享的资源**，不能靠各自谦让，必须有一处统一裁决。
/// </para>
/// <para>
/// **当前成熟度：作为滚动预约的保护区输入。** 启用滚动预约时，
/// 执行规划器把路口及其入口、出口格合并为一个原子申请；整段预约仍不读取本类。
/// 判定标准为可通行邻格数 ≥ 3（丁字路口及十字路口）。
/// </para>
/// <para>
/// 走廊/必经通道不在这里识别：那是**全局拓扑分析**，需要先算割点，
/// 成本高且对 30×30 图没必要。本类只回答「这个格是不是路口」这一个局部问题。
/// </para>
/// </remarks>
public sealed class IntersectionMap
{
    /// <summary>可放行邻格数达到该值即判定为路口。</summary>
    private const int IntersectionNeighborThreshold = 3;

    private readonly HashSet<GridPosition> _intersections = new();
    private readonly HashSet<GridPosition> _protectedIntersections = new();
    private readonly IReadOnlyCollection<GridPosition> _intersectionsView;
    private readonly IReadOnlySet<GridPosition>
        _protectedIntersectionCells;
    private readonly GridMap _map;

    public IntersectionMap(GridMap map)
    {
        ArgumentNullException.ThrowIfNull(map);

        _map = map;
        Analyze();
        _intersectionsView = Array.AsReadOnly(_intersections.ToArray());
        _protectedIntersectionCells =
            _protectedIntersections.ToFrozenSet();
    }

    /// <summary>路口总数。</summary>
    public int IntersectionCount => _intersections.Count;

    /// <summary>全部路口格。</summary>
    public IReadOnlyCollection<GridPosition> Intersections =>
        _intersectionsView;

    /// <summary>
    /// 真实通行冲突保护区：满足路口邻格条件，且周围存在不可通行格。
    /// </summary>
    /// <remarks>
    /// 空旷场地的内部格在四邻图上也具有十字形度数，但它没有固定分支或障碍边界，
    /// 不应因此把每个格都升级成需要整块预约的保护区。该集合供滚动预约使用，
    /// 不改变 <see cref="IsIntersection"/> 的历史查询语义。
    /// </remarks>
    public IReadOnlySet<GridPosition> ProtectedIntersectionCells =>
        _protectedIntersectionCells;

    /// <summary>该格是否应由滚动预约扩展为原子保护区。</summary>
    public bool IsProtectedIntersection(GridPosition cell) =>
        _protectedIntersections.Contains(cell);

    /// <summary>某格是否为路口候选资源。</summary>
    public bool IsIntersection(GridPosition cell) => _intersections.Contains(cell);

    /// <summary>某格的可通行邻格数量。</summary>
    public int CountWalkableNeighbors(GridPosition cell)
    {
        int count = 0;
        foreach (GridPosition neighbor in GridNeighbors4(cell))
        {
            if (_map.IsWalkable(neighbor))
            {
                count++;
            }
        }

        return count;
    }

    private void Analyze()
    {
        for (int row = 0; row < _map.Rows; row++)
        {
            for (int column = 0; column < _map.Columns; column++)
            {
                var cell = new GridPosition(row, column);
                if (!_map.IsWalkable(cell))
                {
                    continue;
                }

                if (CountWalkableNeighbors(cell) >= IntersectionNeighborThreshold)
                {
                    _intersections.Add(cell);
                    if (HasBlockedAdjacentCell(cell))
                    {
                        _protectedIntersections.Add(cell);
                    }
                }
            }
        }
    }

    private bool HasBlockedAdjacentCell(GridPosition cell)
    {
        for (int rowOffset = -1; rowOffset <= 1; rowOffset++)
        {
            for (int columnOffset = -1;
                 columnOffset <= 1;
                 columnOffset++)
            {
                if (rowOffset == 0 && columnOffset == 0)
                {
                    continue;
                }

                var adjacent = new GridPosition(
                    cell.Row + rowOffset,
                    cell.Column + columnOffset);
                if (!_map.IsWalkable(adjacent))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>四邻格（含越界项，调用方用 <see cref="GridMap.IsWalkable"/> 过滤）。</summary>
    private static IEnumerable<GridPosition> GridNeighbors4(GridPosition cell)
    {
        yield return new GridPosition(cell.Row - 1, cell.Column);
        yield return new GridPosition(cell.Row + 1, cell.Column);
        yield return new GridPosition(cell.Row, cell.Column - 1);
        yield return new GridPosition(cell.Row, cell.Column + 1);
    }
}
