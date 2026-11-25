using RobotSim.Core.Map;

namespace RobotSim.Core.Traffic;

/// <summary>
/// 网格占用表：记录每个格当前被哪台机器人占用。
/// </summary>
/// <remarks>
/// <para>
/// 多机调度的最小正确性前提。没有它，两台车可以同时「认为」某个格是空的，
/// 于是各自开进去——这就是最典型的同格碰撞。
/// </para>
/// <para>
/// 表本身不做任何调度决策，只回答「这个格现在归谁」。所有仲裁逻辑放在
/// <see cref="TrafficController"/>，这样占用表可以被单独测试，
/// 出错时也能直接区分「记错了」还是「判错了」。
/// </para>
/// </remarks>
public sealed class GridReservationTable
{
    private readonly Dictionary<GridPosition, string> _owners = new();

    /// <summary>当前被占用的格数量。</summary>
    public int OccupiedCount => _owners.Count;

    /// <summary>查询某格的占用者。空闲返回 null。</summary>
    public string? GetOwner(GridPosition cell) =>
        _owners.TryGetValue(cell, out string? owner) ? owner : null;

    /// <summary>某格是否空闲（无人占用）。</summary>
    public bool IsFree(GridPosition cell) => !_owners.ContainsKey(cell);

    /// <summary>
    /// 尝试占用一个格。已被他人占用时返回 false，**不覆盖**。
    /// </summary>
    /// <remarks>
    /// 覆盖是最危险的失败模式：后者静默抢走前者的格，前者继续按旧假设行驶，
    /// 最终表现是「偶发穿模」，且日志上看不出任何异常。
    /// </remarks>
    public bool TryReserve(GridPosition cell, string robotId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);

        if (_owners.TryGetValue(cell, out string? existing))
        {
            // 自己重复占用视为成功：机器人每走一格都会重新声明当前格，
            // 把它当成失败会让正常前进被判为冲突。
            return existing == robotId;
        }

        _owners[cell] = robotId;
        return true;
    }

    /// <summary>释放某格。只有占用者本人能释放。</summary>
    /// <returns>确实释放了返回 true；不是自己的格返回 false。</returns>
    /// <remarks>
    /// 校验占用者身份而不是无条件删除：一台车释放别人的格会让另一台车
    /// 突然发现自己的格「消失了」，随后被第三台车占走。
    /// </remarks>
    public bool Release(GridPosition cell, string robotId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);

        if (_owners.TryGetValue(cell, out string? existing) && existing == robotId)
        {
            _owners.Remove(cell);
            return true;
        }

        return false;
    }

    /// <summary>强制清空，用于场景重置。</summary>
    public void Clear() => _owners.Clear();

    /// <summary>某台机器人当前占用的全部格。</summary>
    public IReadOnlyCollection<GridPosition> GetCellsOwnedBy(string robotId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);

        var cells = new List<GridPosition>();
        foreach ((GridPosition cell, string owner) in _owners)
        {
            if (owner == robotId)
            {
                cells.Add(cell);
            }
        }

        return cells;
    }
}
