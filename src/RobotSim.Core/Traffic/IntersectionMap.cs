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
/// **当前成熟度：仅识别，未参与放行裁决。** 当前 <see cref="TrafficController"/>
/// 对整段内每个格都做独占预约，因此本类不会额外改变通行结果。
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
    private readonly IReadOnlyCollection<GridPosition> _intersectionsView;
    private readonly GridMap _map;

    public IntersectionMap(GridMap map)
    {
        ArgumentNullException.ThrowIfNull(map);

        _map = map;
        Analyze();
        _intersectionsView = Array.AsReadOnly(_intersections.ToArray());
    }

    /// <summary>路口总数。</summary>
    public int IntersectionCount => _intersections.Count;

    /// <summary>全部路口格。</summary>
    public IReadOnlyCollection<GridPosition> Intersections =>
        _intersectionsView;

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
                }
            }
        }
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
