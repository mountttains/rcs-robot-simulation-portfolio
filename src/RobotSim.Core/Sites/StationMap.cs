using RobotSim.Core.Map;

namespace RobotSim.Core.Sites;

/// <summary>站点类型。站点是「带业务语义的格」，不改变寻路的四邻接性质。</summary>
public enum StationKind
{
    /// <summary>上货格：机器人到此装货。</summary>
    Pickup = 0,

    /// <summary>卸货格口：机器人到此等待固定时长后判定卸货完成。</summary>
    Drop = 1,

    /// <summary>充电位。本期不建模电量，仅作位置占位。</summary>
    Charging = 2,

    /// <summary>等待区：不参与业务流转，仅作停靠点。</summary>
    Parking = 3,
}

/// <summary>
/// 一个站点：类型 + 所在格 + 可读标识。
/// </summary>
/// <param name="Id">站点标识，在同一张地图内唯一。</param>
/// <param name="Kind">站点类型。</param>
/// <param name="Cell">所在格。</param>
/// <param name="DwellSeconds">在该站的停留时长，单位秒。卸货格口按评审口径取 2 秒。</param>
public sealed record Station(string Id, StationKind Kind, GridPosition Cell, double DwellSeconds)
{
    private const int MaxIdentifierCharacters = 128;

    /// <summary>上货格默认停留时长。评审只给了卸货的 2 秒，装货按同口径处理并标注为可配置。</summary>
    public const double DefaultPickupDwellSeconds = 2.0;

    /// <summary>卸货格口停留时长。评审给的简化口径：原地等 2 秒即判定完成。</summary>
    public const double DefaultDropDwellSeconds = 2.0;

    /// <summary>创建站点并校验参数。</summary>
    public static Station Create(string id, StationKind kind, GridPosition cell, double? dwellSeconds = null)
    {
        double dwell = dwellSeconds ?? kind switch
        {
            StationKind.Pickup => DefaultPickupDwellSeconds,
            StationKind.Drop => DefaultDropDwellSeconds,
            _ => 0.0,
        };

        var station = new Station(id, kind, cell, dwell);
        station.Validate();
        return station;
    }

    /// <summary>校验站点结构；站点表接纳入口也会复用。</summary>
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Id) ||
            Id.Length > MaxIdentifierCharacters ||
            Id.Any(char.IsControl) ||
            !string.Equals(
                Id,
                Id.Trim(),
                StringComparison.Ordinal))
        {
            throw new ArgumentException(
                $"站点标识必须非空、最多 {MaxIdentifierCharacters} 字符、" +
                "不含控制字符且没有首尾空白。",
                nameof(Id));
        }

        if (!Enum.IsDefined(Kind))
        {
            throw new ArgumentOutOfRangeException(
                nameof(Kind),
                Kind,
                "站点类型未定义。");
        }

        if (Cell.Row < 0 || Cell.Column < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(Cell),
                Cell,
                "站点格坐标不能为负。");
        }

        if (!double.IsFinite(DwellSeconds) || DwellSeconds < 0.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(DwellSeconds),
                DwellSeconds,
                "停留时长必须是非负有限数值。");
        }
    }
}

/// <summary>
/// 站点表：一张地图上的全部站点。
/// </summary>
/// <remarks>
/// <para>
/// 站点与障碍同属「地图事实」，但分属两层：障碍决定「能不能通行」，站点决定「去做什么」。
/// 分开存放的理由是两者的生命周期与变更频率完全不同——障碍几乎不变，
/// 站点会随业务配置频繁调整。
/// </para>
/// <para>
/// 同一格允许存在多个同名站点吗？**不允许**。格与站点是一对多会带来
/// 「到达该格后该执行哪个站点」的歧义，而一期的业务只需要一个语义。
/// 需要多语义时应当拆成不同格或扩展站点类型，而不是让一格挂多个站点。
/// </para>
/// </remarks>
public sealed class StationMap
{
    private readonly Dictionary<string, Station> _byId = new(StringComparer.Ordinal);
    private readonly Dictionary<GridPosition, Station> _byCell = new();

    /// <summary>从站点序列构造。标识重复或格重复即抛异常。</summary>
    public StationMap(IEnumerable<Station> stations)
    {
        ArgumentNullException.ThrowIfNull(stations);

        foreach (Station station in stations)
        {
            ArgumentNullException.ThrowIfNull(station);
            station.Validate();

            if (_byId.ContainsKey(station.Id))
            {
                throw new ArgumentException($"站点标识 {station.Id} 重复。", nameof(stations));
            }

            if (_byCell.ContainsKey(station.Cell))
            {
                throw new ArgumentException(
                    $"格 {station.Cell} 已存在站点 {_byCell[station.Cell].Id}，同一格不能挂两个站点。",
                    nameof(stations));
            }

            _byId[station.Id] = station;
            _byCell[station.Cell] = station;
        }
    }

    /// <summary>空站点表。</summary>
    public static StationMap Empty { get; } = new(Array.Empty<Station>());

    /// <summary>站点总数。</summary>
    public int Count => _byId.Count;

    /// <summary>全部站点。</summary>
    public IReadOnlyCollection<Station> Stations => _byId.Values;

    /// <summary>按标识取站点。</summary>
    public Station? FindById(string id) =>
        id is not null && _byId.TryGetValue(id, out Station? station) ? station : null;

    /// <summary>按格取站点。</summary>
    public Station? FindByCell(GridPosition cell) =>
        _byCell.TryGetValue(cell, out Station? station) ? station : null;

    /// <summary>取某一类型的全部站点，按标识升序，保证遍历顺序可复现。</summary>
    public IReadOnlyList<Station> GetByKind(StationKind kind) =>
        _byId.Values
            .Where(s => s.Kind == kind)
            .OrderBy(s => s.Id, StringComparer.Ordinal)
            .ToList();

    /// <summary>
    /// 校验全部站点是否与地图相容：格必须在界内且不是障碍。
    /// </summary>
    /// <remarks>
    /// 单独提供而不是在构造函数里校验，是因为站点表可以脱离具体地图构造（便于测试），
    /// 而「站点落在障碍上」只有结合地图才能判断。加载地图文件时必须调用本方法。
    /// </remarks>
    /// <returns>全部问题描述。空表示相容。</returns>
    public IReadOnlyList<string> Validate(GridMap map)
    {
        ArgumentNullException.ThrowIfNull(map);

        var problems = new List<string>();

        foreach (Station station in _byId.Values.OrderBy(s => s.Id, StringComparer.Ordinal))
        {
            if (!map.IsWithinBounds(station.Cell))
            {
                problems.Add($"站点 {station.Id} 的格 {station.Cell} 超出地图范围。");
                continue;
            }

            if (map.IsObstacle(station.Cell))
            {
                problems.Add($"站点 {station.Id} 的格 {station.Cell} 是障碍格。");
            }
        }

        return problems;
    }
}
