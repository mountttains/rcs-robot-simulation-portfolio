using RobotSim.Core.Map;

namespace RobotSim.Core.Sites;

/// <summary>
/// 地图上的一个区域。
/// </summary>
/// <remarks>
/// <para>
/// **本类型只承载结构，不含任何调度语义。** 区域该做什么（限速、禁入、寻路代价、
/// 交通预约影响、统计归属）尚未与导师确认，所以这里既不定义规则，也没有任何调用方
/// 按 <see cref="Kind"/> 分支——字段先就位，语义留空。
/// </para>
/// <para>
/// **<see cref="Kind"/> 当前不参与任何分支判断是刻意的，不是遗漏。** 取值含义未确认前
/// 按标签分支等于发明语义；等语义确定后应在这里显式引入规则，而不是靠字符串猜测。
/// </para>
/// <para>
/// 放在 <c>Sites/</c> 而不是 <c>Map/</c>：<c>Map/</c> 是三线共用只读区，本支线不可写；
/// 语义上区域既不是站点也不是寻路输入，只是同一层次的业务事实，随站点一起演进。
/// </para>
/// </remarks>
public sealed class Zone
{
    private readonly HashSet<GridPosition> _cellSet;

    private Zone(string id, string? name, string? kind, IReadOnlyList<GridPosition> cells)
    {
        GridPosition[] snapshot = cells.ToArray();
        Id = id;
        Name = name;
        Kind = kind;
        Cells = Array.AsReadOnly(snapshot);
        _cellSet = new HashSet<GridPosition>(snapshot);
    }

    /// <summary>区域标识，在同一张地图内唯一。</summary>
    public string Id { get; }

    /// <summary>可读名称，可为空。</summary>
    public string? Name { get; }

    /// <summary>
    /// 预留的类型标签。**代码不解释其取值**，只原样保留以便将来定义语义；
    /// 空字符串按「未指定」处理。此处不做任何分支判断是刻意的，不是遗漏。
    /// </summary>
    public string? Kind { get; }

    /// <summary>区域包含的全部格子，按 (行, 列) 升序去重，保证遍历与序列化顺序可复现。</summary>
    public IReadOnlyList<GridPosition> Cells { get; }

    /// <summary>格子数量。</summary>
    public int CellCount => Cells.Count;

    /// <summary>该格是否属于本区域。</summary>
    public bool Contains(GridPosition cell) => _cellSet.Contains(cell);

    /// <summary>创建区域并做结构性校验：标识非空、格子非空。</summary>
    /// <param name="cellSet">区域格子。重复项自动去重，顺序无关。</param>
    public static Zone Create(string id, IEnumerable<GridPosition> cellSet, string? name = null, string? kind = null)
    {
        ArgumentNullException.ThrowIfNull(cellSet);

        var ordered = cellSet
            .Distinct()
            .OrderBy(c => c.Row)
            .ThenBy(c => c.Column)
            .ToList();

        if (ordered.Count == 0)
        {
            throw new ArgumentException($"区域 {id} 不包含任何格子。", nameof(cellSet));
        }

        var zone = new Zone(
            id,
            string.IsNullOrWhiteSpace(name) ? null : name,
            string.IsNullOrWhiteSpace(kind) ? null : kind,
            ordered);
        zone.Validate();
        return zone;
    }

    internal void Validate()
    {
        if (string.IsNullOrWhiteSpace(Id) ||
            Id.Length > 128 ||
            Id.Any(char.IsControl) ||
            !string.Equals(
                Id,
                Id.Trim(),
                StringComparison.Ordinal))
        {
            throw new ArgumentException(
                "区域标识必须非空、最多 128 字符、不含控制字符且没有首尾空白。",
                nameof(Id));
        }

        if (Name is { } name &&
            (name.Length > 4_096 ||
             name.Any(char.IsControl)))
        {
            throw new ArgumentException(
                "区域名称最多 4096 字符且不含控制字符。",
                nameof(Name));
        }

        if (Kind is { } kind &&
            (kind.Length > 128 ||
             kind.Any(char.IsControl)))
        {
            throw new ArgumentException(
                "区域类型标签最多 128 字符且不含控制字符。",
                nameof(Kind));
        }

        if (Cells.Count == 0 ||
            Cells.Any(cell => cell.Row < 0 || cell.Column < 0))
        {
            throw new ArgumentException(
                "区域必须包含格，且格坐标不能为负。",
                nameof(Cells));
        }

        for (int index = 1; index < Cells.Count; index++)
        {
            GridPosition previous = Cells[index - 1];
            GridPosition current = Cells[index];
            if (previous.Row > current.Row
                || previous.Row == current.Row &&
                previous.Column >= current.Column)
            {
                throw new ArgumentException(
                    "区域格必须按行列严格递增且不得重复。",
                    nameof(Cells));
            }
        }
    }
}

/// <summary>
/// 区域表：一张地图上的全部区域。
/// </summary>
/// <remarks>
/// <para>
/// **区域互不重叠是构造期不变量。** 理由：区域语义尚未定义，一旦两区域共享格子，
/// 「该格属于哪个区域」就没有唯一答案；将来任何按区域生效的规则（限速、禁入、
/// 统计归属）都会因为遍历顺序不同而得到不同结果。与其让歧义活在数据里，
/// 不如在加载时就拒绝。若将来确认嵌套或重叠确有语义（例如「库区」包含若干「工位区」），
/// 应在这里改成显式规则并补测试，而不是简单放开检查。
/// </para>
/// <para>
/// 该规则的前提是「语义未定义时不存在唯一归属」；语义确定后此校验需重新评估。
/// </para>
/// <para>
/// 与 <see cref="StationMap"/> 的分工：站点表达「去做什么」，区域表达「一片范围」。
/// 站点可以落在区域内部，两者不冲突，也不互相校验。
/// </para>
/// </remarks>
public sealed class ZoneMap
{
    private readonly Dictionary<string, Zone> _byId = new(StringComparer.Ordinal);
    private readonly Dictionary<GridPosition, string> _cellOwner = new();

    /// <summary>从区域序列构造。标识重复、区域重叠或区域为空即抛异常。</summary>
    public ZoneMap(IEnumerable<Zone> zones)
    {
        ArgumentNullException.ThrowIfNull(zones);

        foreach (Zone zone in zones)
        {
            ArgumentNullException.ThrowIfNull(zone);
            zone.Validate();

            if (_byId.ContainsKey(zone.Id))
            {
                throw new ArgumentException($"区域标识 {zone.Id} 重复。", nameof(zones));
            }

            foreach (GridPosition cell in zone.Cells)
            {
                if (_cellOwner.TryGetValue(cell, out string? owner))
                {
                    throw new ArgumentException(
                        $"区域 {zone.Id} 与 {owner} 在格 {cell} 重叠；区域语义尚未定义，无法判定该格归属。",
                        nameof(zones));
                }

                _cellOwner[cell] = zone.Id;
            }

            _byId[zone.Id] = zone;
        }
    }

    /// <summary>空区域表。</summary>
    public static ZoneMap Empty { get; } = new(Array.Empty<Zone>());

    /// <summary>区域总数。</summary>
    public int Count => _byId.Count;

    /// <summary>全部区域。</summary>
    public IReadOnlyCollection<Zone> Zones => _byId.Values;

    /// <summary>按标识取区域。</summary>
    public Zone? FindById(string id) =>
        id is not null && _byId.TryGetValue(id, out Zone? zone) ? zone : null;

    /// <summary>取包含该格的区域。区域不重叠，因此最多一个。</summary>
    public Zone? FindByCell(GridPosition cell) =>
        _cellOwner.TryGetValue(cell, out string? id) ? _byId[id] : null;

    /// <summary>
    /// 校验全部区域是否与地图相容：格必须在界内且不是障碍。
    /// </summary>
    /// <remarks>
    /// 区域含障碍格直接判为不相容。理由：区域被用来框定一片「可用范围」，
    /// 若范围内含不可通行格，任何按区域生效的规则都会对机器给出做不到的要求；
    /// 而墙、立柱这类障碍本来就该是区域的边界，不是区域的一部分。
    /// 该规则的前提是「区域用于框定可用范围」；若语义改为禁入区这类本身含不可通行含义的类型，
    /// 此校验需重新评估。加载地图文件时必须调用本方法。
    /// </remarks>
    /// <returns>全部问题描述。空表示相容。</returns>
    public IReadOnlyList<string> Validate(GridMap map)
    {
        ArgumentNullException.ThrowIfNull(map);

        var problems = new List<string>();

        foreach (Zone zone in _byId.Values.OrderBy(z => z.Id, StringComparer.Ordinal))
        {
            foreach (GridPosition cell in zone.Cells)
            {
                if (!map.IsWithinBounds(cell))
                {
                    problems.Add($"区域 {zone.Id} 的格 {cell} 超出地图范围。");
                    break;
                }

                if (map.IsObstacle(cell))
                {
                    problems.Add($"区域 {zone.Id} 的格 {cell} 是障碍格。");
                    break;
                }
            }
        }

        return problems;
    }
}
