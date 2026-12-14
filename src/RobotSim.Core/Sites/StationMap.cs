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
/// <param name="DwellSeconds">在该站的停留时长，单位秒。上料和卸货当前统一为 1 秒。</param>
/// <param name="ServiceCapacity">
/// 同时在站服务或前往该站的机器人上限。默认 1，避免多个机器人提前涌向同一个单格站点。
/// </param>
public sealed record Station(
    string Id,
    StationKind Kind,
    GridPosition Cell,
    double DwellSeconds,
    int ServiceCapacity = Station.DefaultServiceCapacity)
{
    private const int MaxIdentifierCharacters = 128;

    /// <summary>默认站点服务容量。当前地图未建模显式站外队列，因此默认只接纳一台车。</summary>
    public const int DefaultServiceCapacity = 1;

    /// <summary>服务容量上限，用于拒绝异常的超大配置。</summary>
    public const int MaxServiceCapacity = 10_000;

    /// <summary>上货格默认停留时长。评审只给了卸货的 2 秒，装货按同口径处理并标注为可配置。</summary>
    public const double DefaultPickupDwellSeconds = 1.0;

    /// <summary>卸货格口停留时长。评审给的简化口径：原地等 2 秒即判定完成。</summary>
    public const double DefaultDropDwellSeconds = 1.0;

    /// <summary>创建站点并校验参数。</summary>
    public static Station Create(
        string id,
        StationKind kind,
        GridPosition cell,
        double? dwellSeconds = null,
        int serviceCapacity = DefaultServiceCapacity)
    {
        double dwell = dwellSeconds ?? kind switch
        {
            StationKind.Pickup => DefaultPickupDwellSeconds,
            StationKind.Drop => DefaultDropDwellSeconds,
            _ => 0.0,
        };

        var station = new Station(id, kind, cell, dwell, serviceCapacity);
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

        if (ServiceCapacity < 1 || ServiceCapacity > MaxServiceCapacity)
        {
            throw new ArgumentOutOfRangeException(
                nameof(ServiceCapacity),
                ServiceCapacity,
                $"站点服务容量必须在 1..{MaxServiceCapacity} 内。");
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
    private readonly Dictionary<string, IReadOnlyList<GridPosition>> _queueCells =
        new(StringComparer.Ordinal);

    /// <summary>从站点序列和可选的站外队列格构造。标识重复或格重复即抛异常。</summary>
    public StationMap(
        IEnumerable<Station> stations,
        IReadOnlyDictionary<string, IReadOnlyList<GridPosition>>? queueCells = null)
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

        var occupiedQueueCells = new Dictionary<GridPosition, string>();
        foreach ((string stationId, IReadOnlyList<GridPosition> cells) in
                 queueCells ?? new Dictionary<string, IReadOnlyList<GridPosition>>())
        {
            if (!_byId.TryGetValue(stationId, out Station? station))
            {
                throw new ArgumentException(
                    $"队列格引用了不存在的站点 {stationId}。",
                    nameof(queueCells));
            }

            ArgumentNullException.ThrowIfNull(cells);
            GridPosition[] copy = cells.ToArray();
            if (copy.Length > Station.MaxServiceCapacity - 1)
            {
                throw new ArgumentException(
                    $"站点 {stationId} 的队列格数量超过上限。",
                    nameof(queueCells));
            }

            if (station.ServiceCapacity > 1 + copy.Length)
            {
                throw new ArgumentException(
                    $"站点 {stationId} 的服务容量 {station.ServiceCapacity} " +
                    $"超过服务格与 {copy.Length} 个队列格的物理容量。",
                    nameof(queueCells));
            }

            var stationQueueCells = new HashSet<GridPosition>();
            for (int index = 0; index < copy.Length; index++)
            {
                GridPosition cell = copy[index];
                if (cell.Row < 0 ||
                    cell.Column < 0 ||
                    cell == station.Cell ||
                    !stationQueueCells.Add(cell))
                {
                    throw new ArgumentException(
                        $"站点 {stationId} 的队列格必须非负、互不重复且不能等于服务格。",
                        nameof(queueCells));
                }

                if (_byCell.ContainsKey(cell))
                {
                    throw new ArgumentException(
                        $"队列格 {cell} 已被站点 {_byCell[cell].Id} 使用。",
                        nameof(queueCells));
                }

                if (occupiedQueueCells.TryGetValue(cell, out string? owner))
                {
                    throw new ArgumentException(
                        $"队列格 {cell} 同时属于站点 {owner} 和 {stationId}。",
                        nameof(queueCells));
                }

                occupiedQueueCells[cell] = stationId;
            }

            _queueCells[stationId] = Array.AsReadOnly(copy);
        }

        foreach (Station station in _byId.Values)
        {
            int queueCount = _queueCells.GetValueOrDefault(
                station.Id,
                Array.Empty<GridPosition>()).Count;
            if (station.ServiceCapacity > 1 + queueCount)
            {
                throw new ArgumentException(
                    $"站点 {station.Id} 的服务容量 {station.ServiceCapacity} " +
                    $"需要至少 {station.ServiceCapacity - 1} 个队列格。",
                    nameof(queueCells));
            }

            _queueCells.TryAdd(
                station.Id,
                Array.Empty<GridPosition>());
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

    /// <summary>取站点站外队列格，顺序为从服务格近端到远端。</summary>
    public IReadOnlyList<GridPosition> GetQueueCells(string stationId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stationId);
        return _queueCells.TryGetValue(
            stationId,
            out IReadOnlyList<GridPosition>? cells)
            ? cells
            : throw new ArgumentException(
                $"站点 {stationId} 不存在。",
                nameof(stationId));
    }

    /// <summary>取某一类型的全部站点，按标识升序，保证遍历顺序可复现。</summary>
    public IReadOnlyList<Station> GetByKind(StationKind kind) =>
        _byId.Values
            .Where(s => s.Kind == kind)
            .OrderBy(s => s.Id, StringComparer.Ordinal)
            .ToList();

    /// <summary>
    /// 复制站点表并把指定类型的服务容量统一覆盖为新值。
    /// </summary>
    /// <remarks>
    /// 队列格保持不变，因此新容量仍受地图中“1 个服务格 + 队列格数”的物理上限约束。
    /// 该方法用于运行参数的受控实验覆盖，不修改原始地图版本。
    /// </remarks>
    public StationMap WithServiceCapacity(
        StationKind kind,
        int serviceCapacity)
    {
        if (kind is not (StationKind.Pickup or StationKind.Drop))
        {
            throw new ArgumentOutOfRangeException(
                nameof(kind),
                kind,
                "只能覆盖上料口或卸货口的服务容量。");
        }

        if (serviceCapacity < 1 ||
            serviceCapacity > Station.MaxServiceCapacity)
        {
            throw new ArgumentOutOfRangeException(
                nameof(serviceCapacity),
                serviceCapacity,
                $"站点服务容量必须在 1..{Station.MaxServiceCapacity} 内。");
        }

        Station[] stations = _byId.Values
            .OrderBy(station => station.Id, StringComparer.Ordinal)
            .Select(station =>
                station.Kind == kind
                    ? station with { ServiceCapacity = serviceCapacity }
                    : station)
            .ToArray();
        return new StationMap(stations, _queueCells);
    }

    /// <summary>
    /// 校验全部站点是否与地图相容：格必须在界内且不是障碍。
    /// </summary>
    /// <remarks>
    /// 单独提供而不是在构造函数里校验，是因为站点表可以脱离具体地图构造（便于测试），
    /// 而「站点落在障碍上」只有结合地图才能判断。加载地图文件时必须调用本方法。
    /// </remarks>
    /// <returns>全部问题描述。空表示相容。</returns>
    public IReadOnlyList<string> Validate(
        GridMap map,
        bool allowStationCellOnObstacle = false)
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

            if (map.IsObstacle(station.Cell)
                && !allowStationCellOnObstacle)
            {
                problems.Add($"站点 {station.Id} 的格 {station.Cell} 是障碍格。");
            }

            foreach (GridPosition queueCell in _queueCells[station.Id])
            {
                if (!map.IsWithinBounds(queueCell))
                {
                    problems.Add(
                        $"站点 {station.Id} 的队列格 {queueCell} 超出地图范围。");
                }
                else if (map.IsObstacle(queueCell))
                {
                    problems.Add(
                        $"站点 {station.Id} 的队列格 {queueCell} 是障碍格。");
                }
            }
        }

        return problems;
    }
}
