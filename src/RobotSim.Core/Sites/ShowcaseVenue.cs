using RobotSim.Core.Map;
using RobotSim.Core.Pathfinding;
using RobotSim.Core.Viewport;

namespace RobotSim.Core.Sites;

/// <summary>
/// 一个可切换的演示场地：地图 + 站点 + 区域，三者必须互相相容。
/// </summary>
/// <remarks>
/// <para>
/// **为什么把三者绑在一起**：站点坐标是硬编码的，换一张地图就可能越界、压在障碍上，
/// 或者被墙隔断而永远不可达。分开传参时这种错误只能在运行到一半时才暴露，
/// 表现为「任务创建成功但车永远到不了」。绑成一个不可变对象后，构造期就能全部校验掉。
/// </para>
/// <para>
/// **区域只是展示用**：上料区/待命区矩形当前不参与寻路代价、限速或禁入，
/// 只用于在地图上框出「物料从哪进、车停哪」。语义未与评审确认前不实现任何按区域分支的规则。
/// </para>
/// </remarks>
public sealed class ShowcaseVenue
{
    private ShowcaseVenue(
        string id,
        string name,
        string description,
        GridMap map,
        StationMap stations,
        ZoneMap zones,
        IReadOnlyList<ZoneRect> lanes,
        IReadOnlyList<GridPosition> standbyCells,
        int? generationSeed,
        string? mapFamilyId = null,
        string? mapFamilyName = null,
        string? mapVariantLabel = null,
        int mapVariantNumber = 0,
        string? sourceVariantId = null,
        bool recommendsTimeWindowLease = false,
        int recommendedTimeWindowLeaseMinRobotCount = 0,
        int recommendedTimeWindowLeaseMaxRobotCount = 0,
        MapTrafficLayout? trafficLayout = null)
    {
        ArgumentNullException.ThrowIfNull(lanes);
        ArgumentNullException.ThrowIfNull(standbyCells);
        Id = id;
        Name = name;
        Description = description;
        Map = map;
        Stations = stations;
        Zones = zones;
        TrafficLayout = trafficLayout;
        Lanes = Array.AsReadOnly(lanes.ToArray());
        StandbyCells = Array.AsReadOnly(standbyCells.ToArray());
        GenerationSeed = generationSeed;
        MapFamilyId = string.IsNullOrWhiteSpace(mapFamilyId)
            ? id
            : mapFamilyId;
        MapFamilyName = string.IsNullOrWhiteSpace(mapFamilyName)
            ? name
            : mapFamilyName;
        MapVariantLabel = string.IsNullOrWhiteSpace(mapVariantLabel)
            ? "基准"
            : mapVariantLabel;
        if (mapVariantNumber < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(mapVariantNumber),
                mapVariantNumber,
                "地图变体序号不能为负。");
        }

        MapVariantNumber = mapVariantNumber;
        SourceVariantId = string.IsNullOrWhiteSpace(sourceVariantId)
            ? null
            : sourceVariantId;
        if (recommendedTimeWindowLeaseMaxRobotCount < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(recommendedTimeWindowLeaseMaxRobotCount),
                recommendedTimeWindowLeaseMaxRobotCount,
                "租约推荐车队上限不能为负。");
        }
        if (recommendedTimeWindowLeaseMinRobotCount < 0 || recommendedTimeWindowLeaseMinRobotCount > recommendedTimeWindowLeaseMaxRobotCount)
        {
            throw new ArgumentOutOfRangeException(
                nameof(recommendedTimeWindowLeaseMinRobotCount),
                recommendedTimeWindowLeaseMinRobotCount,
                "租约推荐车队下限必须在 0..上界内。");
        }

        RecommendsTimeWindowLease = recommendsTimeWindowLease;
        RecommendedTimeWindowLeaseMinRobotCount =
            recommendedTimeWindowLeaseMinRobotCount;
        RecommendedTimeWindowLeaseMaxRobotCount =
            recommendedTimeWindowLeaseMaxRobotCount;
    }

    /// <summary>场地标识，用于切换与日志。</summary>
    public string Id { get; }

    /// <summary>场地显示名。</summary>
    public string Name { get; }

    /// <summary>地图族标识。同一底图派生出的版本共享该标识。</summary>
    public string MapFamilyId { get; }

    /// <summary>地图族显示名，例如“分拣中心”。</summary>
    public string MapFamilyName { get; }

    /// <summary>地图版本显示名，例如“基准”或“v1”。</summary>
    public string MapVariantLabel { get; }

    /// <summary>地图版本序号；基准版本为 0。</summary>
    public int MapVariantNumber { get; }

    /// <summary>派生来源版本标识；基准版本为 null。</summary>
    public string? SourceVariantId { get; }

    /// <summary>定向实验是否支持在该场地默认装配推荐时间窗租约配置。</summary>
    public bool RecommendsTimeWindowLease { get; }

    /// <summary>该场地已有实验证据支持推荐租约的最小车队规模。</summary>
    public int RecommendedTimeWindowLeaseMinRobotCount { get; }

    /// <summary>
    /// 该场地已有实验证据支持推荐租约的车队规模上界；0 表示不提供推荐。
    /// 场景级参数可覆盖此默认值，显式租约开关优先级更高。
    /// </summary>
    public int RecommendedTimeWindowLeaseMaxRobotCount { get; }

    /// <summary>一句话说明这张场地的交通特征，显示在设置页。</summary>
    public string Description { get; }

    public GridMap Map { get; }

    public StationMap Stations { get; }

    /// <summary>区域表。只用于展示。</summary>
    public ZoneMap Zones { get; }

    /// <summary>
    /// 随该地图版本保存的可选固定交通布局。null 表示未声明固定车道能力。
    /// </summary>
    public MapTrafficLayout? TrafficLayout { get; }

    /// <summary>
    /// 工作区域范围。内建场地用它约束可通行格，同时作为浅青区域绘制；
    /// 不参与交通优先级或寻路代价。
    /// </summary>
    public IReadOnlyList<ZoneRect> Lanes { get; }

    /// <summary>默认适配范围：工作区域外接矩形与全部站点所在格。</summary>
    public WorldBounds FocusBounds
    {
        get
        {
            if (Lanes.Count == 0)
            {
                return new WorldBounds(
                    0.0,
                    0.0,
                    Map.WidthMeters,
                    Map.HeightMeters);
            }

            int minRow = Map.Rows;
            int minColumn = Map.Columns;
            int maxRow = -1;
            int maxColumn = -1;

            foreach (GridPosition cell in Lanes
                .SelectMany(lane => lane.Expand())
                .Concat(Stations.Stations.Select(station => station.Cell)))
            {
                minRow = Math.Min(minRow, cell.Row);
                minColumn = Math.Min(minColumn, cell.Column);
                maxRow = Math.Max(maxRow, cell.Row);
                maxColumn = Math.Max(maxColumn, cell.Column);
            }

            double cellSize = Map.CellSizeMeters;
            return new WorldBounds(
                minColumn * cellSize,
                minRow * cellSize,
                (maxColumn + 1) * cellSize,
                (maxRow + 1) * cellSize);
        }
    }

    /// <summary>待命格（充电位所在格）。回流目标从这里挑。</summary>
    public IReadOnlyList<GridPosition> StandbyCells { get; }

    /// <summary>
    /// 场地生成种子。仅程序生成的场地有值；固定手工场地为 <see langword="null"/>。
    /// </summary>
    public int? GenerationSeed { get; }

    /// <summary>
    /// 历史内置场地与实验场景定义。
    /// </summary>
    /// <remarks>
    /// 该列表继续供历史实验、旧文件按 ID 复现和兼容 `--venue` 启动使用；
    /// 当前设置页与快速实验界面使用 <see cref="Selectable"/>，不再直接展示
    /// 门字形、货架形、回字形等形状地图。
    /// </remarks>
    public static IReadOnlyList<ShowcaseVenue> All { get; } =
        Array.AsReadOnly(new[]
        {
            CreateSortingCenter(),
            CreateSortingCenterWithReturnAisle(),
            CreateGateway(),
            CreateRackAisle(),
            CreateLoop(),
            CreateGeneratedWarehouse(20261201, "随机仓库 A"),
            CreateGeneratedWarehouse(20261202, "随机仓库 B"),
        });

    /// <summary>应用未指定场地时使用的默认演示场地。</summary>
    public static ShowcaseVenue Default { get; } =
        All.First(venue => string.Equals(
            venue.Id,
            "sorting-center",
            StringComparison.Ordinal));

    /// <summary>
    /// 界面当前提供的生产地图集合：分拣中心与三张结构明确的仓库地图。
    /// </summary>
    /// <remarks>
    /// <see cref="All"/> 继续保留历史实验地图，已有实验和恢复文件仍可按 ID
    /// 找到原定义；用户可见地图不再使用门字形、货架形、回字形等形状命名。
    /// </remarks>
    public static IReadOnlyList<ShowcaseVenue> Selectable { get; } =
        Array.AsReadOnly(new[]
        {
            Default,
            CreateWarehouseA(),
            CreateWarehouseB(),
            CreateWarehouseC(),
        });

    /// <summary>
    /// 查找与导入内容等价的内置基准场地。
    /// </summary>
    /// <remarks>
    /// JSON v2 要求站点格本身可通行，而内置场地允许站点标记位于工作区外，
    /// 由相邻工作格提供服务。因此比较障碍时忽略“站点格由不可通行改为可通行”
    /// 这一导出差异；站点、队列、区域或其它障碍任一不同都不视为等价。
    /// 命中的导入应复用内置场地，避免同名地图族和运行几何分叉。
    /// </remarks>
    public static ShowcaseVenue? FindEquivalentBuiltIn(
        GridMap map,
        StationMap stations,
        ZoneMap zones)
    {
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(stations);
        ArgumentNullException.ThrowIfNull(zones);

        return Selectable.FirstOrDefault(candidate =>
            HasEquivalentMap(candidate.Map, map, stations) &&
            HasEquivalentStations(candidate.Stations, stations) &&
            HasEquivalentZones(candidate.Zones, zones));
    }

    private static bool HasEquivalentMap(
        GridMap expected,
        GridMap actual,
        StationMap actualStations)
    {
        if (expected.Rows != actual.Rows ||
            expected.Columns != actual.Columns ||
            expected.CellSizeMeters != actual.CellSizeMeters)
        {
            return false;
        }

        var stationCells = actualStations.Stations
            .Select(station => station.Cell)
            .ToHashSet();
        for (int row = 0; row < expected.Rows; row++)
        {
            for (int column = 0; column < expected.Columns; column++)
            {
                var cell = new GridPosition(row, column);
                if (expected.IsObstacle(cell) == actual.IsObstacle(cell))
                {
                    continue;
                }

                if (!stationCells.Contains(cell) || actual.IsObstacle(cell))
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static bool HasEquivalentStations(
        StationMap expected,
        StationMap actual)
    {
        if (expected.Count != actual.Count)
        {
            return false;
        }

        foreach (Station station in expected.Stations)
        {
            Station? candidate = actual.FindById(station.Id);
            if (candidate is null ||
                candidate.Kind != station.Kind ||
                candidate.Cell != station.Cell ||
                candidate.DwellSeconds != station.DwellSeconds ||
                candidate.ServiceCapacity != station.ServiceCapacity ||
                !expected.GetQueueCells(station.Id)
                    .SequenceEqual(actual.GetQueueCells(station.Id)))
            {
                return false;
            }
        }

        return true;
    }

    private static bool HasEquivalentZones(
        ZoneMap expected,
        ZoneMap actual)
    {
        if (expected.Count != actual.Count)
        {
            return false;
        }

        foreach (Zone zone in expected.Zones)
        {
            Zone? candidate = actual.FindById(zone.Id);
            if (candidate is null ||
                candidate.Name != zone.Name ||
                candidate.Kind != zone.Kind ||
                !candidate.Cells.SequenceEqual(zone.Cells))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>按标识取场地。<paramref name="id"/> 为 null 或不存在时返回首个场地。</summary>
    public static ShowcaseVenue FindByIdOrFirst(string? id)
    {
        if (!string.IsNullOrWhiteSpace(id))
        {
            foreach (ShowcaseVenue venue in All)
            {
                if (string.Equals(venue.Id, id, StringComparison.Ordinal))
                {
                    return venue;
                }
            }
        }

        return All[0];
    }

    /// <summary>
    /// 从已解析的场景文件内容装配一个可运行场地。
    /// </summary>
    /// <remarks>
    /// 文件加载器只负责语法、版本和几何相容性；本方法再校验站点可达性并选择待命参照。
    /// 自定义文件不强制必须有充电位：依次使用充电位、停车位、按行列排序的首个可通行格。
    /// 这一降级规则是**暂定实现**，只用于让无业务站点的手动地图也能启动；
    /// 若后续引入明确的任务前置条件，应由通用场景装配器重新校验。
    /// </remarks>
    public static ShowcaseVenue CreateLoaded(
        string id,
        string? name,
        GridMap map,
        StationMap stations,
        ZoneMap zones,
        MapTrafficLayout? trafficLayout = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(stations);
        ArgumentNullException.ThrowIfNull(zones);

        string displayName = string.IsNullOrWhiteSpace(name) ? "自定义地图" : name.Trim();
        return Assemble(
            id,
            displayName,
            "从场景文件加载 · 地图、站点与区域先完整校验后整体替换。",
            map,
            stations,
            zones,
            Array.Empty<ZoneRect>(),
            generationSeed: null,
            requireChargingStation: false,
            trafficLayout: trafficLayout);
    }

    /// <summary>
    /// 基于既有地图族创建不可变站点布局变体。
    /// </summary>
    /// <remarks>
    /// 变体只复制地图几何、区域与工作范围，站点表由编辑结果提供。构造时继续
    /// 复用正式场景装配校验，确保新版本至少在开始实验前就是可运行的。
    /// </remarks>
    public static ShowcaseVenue CreateVariant(
        string id,
        string name,
        string description,
        string mapFamilyId,
        string mapFamilyName,
        int mapVariantNumber,
        string? sourceVariantId,
        GridMap map,
        StationMap stations,
        ZoneMap zones,
        IReadOnlyList<ZoneRect> lanes,
        int? generationSeed,
        MapTrafficLayout? trafficLayout = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(description);
        ArgumentException.ThrowIfNullOrWhiteSpace(mapFamilyId);
        ArgumentException.ThrowIfNullOrWhiteSpace(mapFamilyName);
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(stations);
        ArgumentNullException.ThrowIfNull(zones);
        ArgumentNullException.ThrowIfNull(lanes);

        return Assemble(
            id,
            name,
            description,
            map,
            stations,
            zones,
            lanes,
            generationSeed,
            requireChargingStation: false,
            allowStationCellOnObstacle: true,
            mapFamilyId,
            mapFamilyName,
            $"v{mapVariantNumber}",
            mapVariantNumber,
            sourceVariantId,
            trafficLayout: trafficLayout);
    }

    /// <summary>
    /// 创建尚未持久化的地图编辑草稿。
    /// </summary>
    /// <remarks>
    /// 草稿仍复用正式场景装配校验，但不分配 vN、不写入版本目录。
    /// 用户点击“保存地图版本”后，调用方再从草稿创建正式变体。
    /// </remarks>
    public static ShowcaseVenue CreateEditingDraft(
        ShowcaseVenue source,
        GridMap map,
        StationMap stations,
        ZoneMap zones,
        IReadOnlyList<ZoneRect> lanes)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(stations);
        ArgumentNullException.ThrowIfNull(zones);
        ArgumentNullException.ThrowIfNull(lanes);

        MapTrafficLayout? trafficLayout = source.TrafficLayout;
        if (trafficLayout is not null &&
            string.Equals(
                source.MapFamilyId,
                Default.MapFamilyId,
                StringComparison.Ordinal))
        {
            MapTrafficLayout previousGenerated =
                ShowcaseFixedLaneLayouts
                    .CreateSortingCenterColumnAlternatingV5(
                        source.Map);
            if (string.Equals(
                    trafficLayout.LayoutFingerprint,
                    previousGenerated.LayoutFingerprint,
                    StringComparison.Ordinal))
            {
                trafficLayout =
                    ShowcaseFixedLaneLayouts
                        .CreateSortingCenterColumnAlternatingV5(map);
            }
            else
            {
                MapTrafficLayout previousV6 =
                    ShowcaseFixedLaneLayouts
                        .CreateSortingCenterColumnAlternatingV6(
                            source.Map);
                if (string.Equals(
                        trafficLayout.LayoutFingerprint,
                        previousV6.LayoutFingerprint,
                        StringComparison.Ordinal))
                {
                    trafficLayout =
                        ShowcaseFixedLaneLayouts
                            .CreateSortingCenterColumnAlternatingV6(map);
                }
            }
        }

        return Assemble(
            $"{source.MapFamilyId}-draft",
            $"{source.MapFamilyName} · 编辑中",
            "未保存的地图编辑草稿；点击保存地图版本后才生成正式版本。",
            map,
            stations,
            zones,
            lanes,
            source.GenerationSeed,
            requireChargingStation: false,
            allowStationCellOnObstacle: true,
            mapFamilyId: source.MapFamilyId,
            mapFamilyName: source.MapFamilyName,
            mapVariantLabel: "编辑中",
            mapVariantNumber: source.MapVariantNumber,
            sourceVariantId: source.Id,
            trafficLayout: trafficLayout);
    }

    /// <summary>
    /// 复制现有场地并增加实验上料站，不改变场地原始定义。
    /// </summary>
    /// <remarks>
    /// 固定内建场地保存的是工作区掩码后的地图，不能直接追加外侧站点。
    /// 本方法从工作区内的结构障碍重建未掩码底图，再复用正式 <see cref="Build"/>
    /// 完成站点、区域、队列和可达性校验。仅供有明确实验目的的布局比较使用。
    /// </remarks>
    internal static ShowcaseVenue CreatePickupLayoutVariant(
        ShowcaseVenue source,
        string id,
        string name,
        string description,
        IReadOnlyList<Station> additionalPickups,
        IReadOnlyDictionary<string, IReadOnlyList<GridPosition>> queueCells)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(description);
        ArgumentNullException.ThrowIfNull(additionalPickups);
        ArgumentNullException.ThrowIfNull(queueCells);

        var stations = new List<Station>(
            source.Stations.Count + additionalPickups.Count);
        stations.AddRange(source.Stations.Stations);
        stations.AddRange(additionalPickups);

        var mergedQueues = new Dictionary<
            string,
            IReadOnlyList<GridPosition>>(StringComparer.Ordinal);
        foreach (Station station in source.Stations.Stations)
        {
            mergedQueues[station.Id] =
                source.Stations.GetQueueCells(station.Id);
        }

        foreach ((string stationId, IReadOnlyList<GridPosition> cells) in
                 queueCells)
        {
            if (!mergedQueues.TryAdd(stationId, cells))
            {
                throw new ArgumentException(
                    $"实验布局重复定义站点 {stationId} 的队列格。",
                    nameof(queueCells));
            }
        }

        HashSet<GridPosition> allowed = source.Lanes
            .SelectMany(lane => lane.Expand())
            .ToHashSet();
        var structuralObstacles = new List<GridPosition>();
        for (int row = 0; row < source.Map.Rows; row++)
        {
            for (int column = 0;
                 column < source.Map.Columns;
                 column++)
            {
                var cell = new GridPosition(row, column);
                if (allowed.Contains(cell) &&
                    source.Map.IsObstacle(cell))
                {
                    structuralObstacles.Add(cell);
                }
            }
        }

        var rawMap = new GridMap(
            source.Map.Rows,
            source.Map.Columns,
            source.Map.CellSizeMeters,
            structuralObstacles);
        return Build(
            id,
            name,
            description,
            rawMap,
            stations,
            source.Zones,
            source.Lanes,
            source.GenerationSeed,
            queueCells: mergedQueues);
    }

    // ------------------------------------------------------------------ 场地 A：分拣中心

    /// <summary>
    /// 分拣中心：固定 30×30 底图上的双 T 形工作带。
    /// </summary>
    /// <remarks>
    /// 左侧纵向主干连接上下两条横向工作臂，格口贴在横臂外侧，上料口分布在左右两侧。
    /// 深灰 30×30 网格始终保留为底图，只有浅青 T 形带表示机器人工作区域。
    /// 两台以上车辆会在主干与横臂交汇处相遇，便于观察交通预约行为。
    /// </remarks>
    private static ShowcaseVenue CreateSortingCenter() =>
        CreateSortingCenterCore(
            "sorting-center",
            "分拣中心",
            "固定 30×30 底图上的双 T 形工作带；上料口分布在左右两侧，格口贴横臂外侧。",
            withReturnAisle: false);

    private static ShowcaseVenue CreateSortingCenterWithReturnAisle() =>
        CreateSortingCenterCore(
            "sorting-center-return-aisle",
            "分拣中心·右回环",
            "在原双 T 形底图基础上加宽左主干并增加右侧回流通道，作为缓解跨区拥堵的独立候选地图。",
            withReturnAisle: true);

    private static ShowcaseVenue CreateSortingCenterCore(
        string id,
        string name,
        string description,
        bool withReturnAisle)
    {
        const int rows = 30;
        const int columns = 30;
        const double cell = 0.55;

        // 原分拣中心保持 4 格宽左主干和单侧跨区通道；
        // 右回环地图使用 6 格宽左主干并增加右侧纵向回路。
        ZoneRect[] workAreas = withReturnAisle
            ?
            [
                new(2, 2, 27, 6),
                new(5, 2, 5, 26),
                new(19, 2, 5, 26),
                new(5, 25, 19, 3),
            ]
            :
            [
                new(2, 2, 27, 4),
                new(5, 2, 5, 26),
                new(19, 2, 5, 26),
            ];
        var workCells = workAreas
            .SelectMany(area => area.Expand())
            .ToHashSet();

        var stations = new List<Station>
        {
            // 上料口贴在工作带外侧，左右两侧都能进货。
            CreatePickup("P1", new GridPosition(3, 1)),
            CreatePickup("P2", new GridPosition(25, 1)),
            CreatePickup("P3", new GridPosition(15, 1)),
            CreatePickup("P4", new GridPosition(7, 28)),
            CreatePickup("P5", new GridPosition(21, 28)),

            // 待命点位于工作带内，避免开局车辆落到深灰底图上。
            Station.Create("C1", StationKind.Charging, new GridPosition(2, 3)),
            Station.Create("C2", StationKind.Charging, new GridPosition(6, 26)),
            Station.Create("C3", StationKind.Charging, new GridPosition(16, 3)),
            Station.Create("C4", StationKind.Charging, new GridPosition(21, 26)),
        };

        int[] dropColumns = [8, 12, 16, 20, 24];
        var dropQueues = new Dictionary<
            string,
            IReadOnlyList<GridPosition>>(StringComparer.Ordinal);
        for (int i = 0; i < dropColumns.Length; i++)
        {
            int column = dropColumns[i];
            string topId = $"D{(i * 2) + 1:00}";
            string bottomId = $"D{(i * 2) + 2:00}";
            stations.Add(Station.Create(
                topId,
                StationKind.Drop,
                new GridPosition(4, column),
                serviceCapacity: 2));
            stations.Add(Station.Create(
                bottomId,
                StationKind.Drop,
                new GridPosition(24, column),
                serviceCapacity: 2));
            dropQueues[topId] =
                new[] { new GridPosition(5, column) };
            dropQueues[bottomId] =
                new[] { new GridPosition(23, column) };
        }

        var stationCells = stations
            .Select(station => station.Cell)
            .ToHashSet();
        var obstacles = new List<GridPosition>();
        for (int row = 0; row < rows; row++)
        {
            for (int column = 0; column < columns; column++)
            {
                var cellPosition = new GridPosition(row, column);
                if (!workCells.Contains(cellPosition) &&
                    !stationCells.Contains(cellPosition))
                {
                    obstacles.Add(cellPosition);
                }
            }
        }

        var map = new GridMap(rows, columns, cell, obstacles);

        return Build(
            id,
            name,
            description,
            map,
            stations,
            ZoneMap.Empty,
            workAreas,
            queueCells: MergeQueues(
                CreatePickupQueues(
                    ("P1", new GridPosition(2, 2), new GridPosition(4, 2)),
                    ("P2", new GridPosition(24, 2), new GridPosition(26, 2)),
                    ("P3", new GridPosition(14, 2), new GridPosition(16, 2)),
                    ("P4", new GridPosition(6, 27), new GridPosition(8, 27)),
                    ("P5", new GridPosition(20, 27), new GridPosition(22, 27))),
                dropQueues),
            recommendsTimeWindowLease: false);
    }

    // ------------------------------------------------------------------ 场地 B：门字形

    /// <summary>
    /// 门字形：一道 U 形墙把场地围出半个死角，车必须绕过整个门框才能到达对侧。
    /// </summary>
    /// <remarks>
    /// 与「中间一道墙」的差别是绕行距离更长，且上料口分布在左右两侧纵向通道，
    /// 会出现「同在门框内但必须绕出去」的路线，适合观察路径长度对调度的影响。
    /// </remarks>
    private static ShowcaseVenue CreateGateway()
    {
        const int rows = 30;
        const int columns = 30;
        const double cell = 0.55;

        // 门框缩为一格厚，给车辆保留更宽的绕行空间。
        var obstacles = new List<GridPosition>();

        for (int column = 5; column <= 24; column++)
        {
            obstacles.Add(new GridPosition(6, column));
        }

        for (int row = 8; row <= 22; row++)
        {
            obstacles.Add(new GridPosition(row, 5));
            obstacles.Add(new GridPosition(row, 23));
        }

        var map = new GridMap(rows, columns, cell, obstacles);

        var stations = new List<Station>
        {
            // 上料覆盖左右两列，格口全部靠最下行。
            CreatePickup("P1", new GridPosition(3, 0)),
            CreatePickup("P2", new GridPosition(12, 0)),
            CreatePickup("P3", new GridPosition(19, 0)),
            CreatePickup("P4", new GridPosition(26, 0)),
            CreatePickup("P5", new GridPosition(13, 29)),
            CreatePickup("P6", new GridPosition(15, 29)),

            Station.Create("D1", StationKind.Drop, new GridPosition(28, 3)),
            Station.Create("D2", StationKind.Drop, new GridPosition(28, 15)),
            Station.Create("D3", StationKind.Drop, new GridPosition(28, 28)),

            Station.Create("C1", StationKind.Charging, new GridPosition(1, 3)),
            Station.Create("C2", StationKind.Charging, new GridPosition(1, 12)),
            Station.Create("C3", StationKind.Charging, new GridPosition(1, 19)),
            Station.Create("C4", StationKind.Charging, new GridPosition(1, 26)),
        };

        var zones = new ZoneMap(new[]
        {
            Zone.Create("Z-IN", new ZoneRect(1, 0, 27, 4).Expand(), "上料区", "Induction"),
            Zone.Create("Z-IDLE", new ZoneRect(1, 5, 1, 25).Expand(), "待命区", "Standby"),
        });

        return Build(
            "gateway",
            "门字形",
            "U 形门框挡住半个场地，所有跨区行程都得绕过门框下沿。",
            map,
            stations,
            zones,
            new[]
            {
                new ZoneRect(1, 3, 4, 26),
                new ZoneRect(2, 1, 26, 3),
                new ZoneRect(2, 26, 26, 3),
                new ZoneRect(23, 3, 5, 26),
                new ZoneRect(7, 3, 1, 26),
                new ZoneRect(8, 6, 15, 1),
                new ZoneRect(8, 24, 15, 1),
            },
            queueCells: CreatePickupQueues(
                ("P1", new GridPosition(2, 1), new GridPosition(4, 1)),
                ("P2", new GridPosition(11, 1), new GridPosition(13, 1)),
                ("P3", new GridPosition(18, 1), new GridPosition(20, 1)),
                ("P4", new GridPosition(25, 1), new GridPosition(27, 1)),
                ("P5", new GridPosition(11, 28), new GridPosition(14, 28)),
                ("P6", new GridPosition(16, 28), new GridPosition(18, 28))));
    }

    // ------------------------------------------------------------------ 场地 C：货架形

    /// <summary>
    /// 货架形：横向矩形工作区内的三排平行货架。
    /// </summary>
    /// <remarks>
    /// 这是最接近真实仓储的构型：车只能在货架端部的纵向通道里交换位置，
    /// 因此「谁先进入通道」直接决定后面能否通行，适合观察死锁与退让恢复。
    /// </remarks>
    private static ShowcaseVenue CreateRackAisle()
    {
        const int rows = 30;
        const int columns = 30;
        const double cell = 0.55;

        // 在 30×30 底图中央取 28×18 的横向工作区。
        // 三排货架占据中段，上下边缘和左右端部保留连续通道。
        var obstacles = new List<GridPosition>();
        foreach (int rackRow in new[] { 8, 9, 13, 14, 18, 19 })
        {
            for (int column = 6; column <= 25; column++)
            {
                obstacles.Add(new GridPosition(rackRow, column));
            }
        }

        var map = new GridMap(rows, columns, cell, obstacles);

        var stations = new List<Station>
        {
            // 上料口贴工作区左右边界外侧。
            CreatePickup("P1", new GridPosition(8, 1)),
            CreatePickup("P2", new GridPosition(16, 1)),
            CreatePickup("P3", new GridPosition(12, 1)),
            CreatePickup("P4", new GridPosition(8, 29)),
            CreatePickup("P5", new GridPosition(16, 29)),

            // 上下各 5 个格口，均贴工作区外侧。
            Station.Create("D1", StationKind.Drop, new GridPosition(3, 8)),
            Station.Create("D2", StationKind.Drop, new GridPosition(3, 12)),
            Station.Create("D3", StationKind.Drop, new GridPosition(3, 16)),
            Station.Create("D4", StationKind.Drop, new GridPosition(3, 20)),
            Station.Create("D5", StationKind.Drop, new GridPosition(3, 24)),
            Station.Create("D6", StationKind.Drop, new GridPosition(22, 8)),
            Station.Create("D7", StationKind.Drop, new GridPosition(22, 12)),
            Station.Create("D8", StationKind.Drop, new GridPosition(22, 16)),
            Station.Create("D9", StationKind.Drop, new GridPosition(22, 20)),
            Station.Create("D10", StationKind.Drop, new GridPosition(22, 24)),

            Station.Create("C1", StationKind.Charging, new GridPosition(5, 4)),
            Station.Create("C2", StationKind.Charging, new GridPosition(5, 26)),
            Station.Create("C3", StationKind.Charging, new GridPosition(18, 4)),
            Station.Create("C4", StationKind.Charging, new GridPosition(18, 26)),
        };

        return Build(
            "rack-aisle",
            "货架形",
            "27×18 横向工作区、三排平行货架；左右两侧共 5 个上料口与 10 个外侧格口。",
            map,
            stations,
            ZoneMap.Empty,
            new[]
            {
                new ZoneRect(4, 2, 3, 27),
                new ZoneRect(7, 2, 1, 27),
                new ZoneRect(10, 2, 2, 27),
                new ZoneRect(12, 2, 1, 27),
                new ZoneRect(15, 2, 2, 27),
                new ZoneRect(17, 2, 1, 27),
                new ZoneRect(20, 2, 2, 27),
                new ZoneRect(4, 2, 18, 4),
                new ZoneRect(4, 26, 18, 3),
            },
            queueCells: CreatePickupQueues(
                ("P1", new GridPosition(7, 2), new GridPosition(9, 2)),
                ("P2", new GridPosition(15, 2), new GridPosition(17, 2)),
                ("P3", new GridPosition(11, 2), new GridPosition(13, 2)),
                ("P4", new GridPosition(7, 28), new GridPosition(9, 28)),
                ("P5", new GridPosition(15, 28), new GridPosition(17, 28))));
    }

    // ------------------------------------------------------------------ 场地 D：回字形

    /// <summary>
    /// 回字形：一圈方框，四条边各留一个门。车只能沿框外围或穿框而过。
    /// </summary>
    /// <remarks>
    /// 四个门洞构成典型的「环岛」场景：只走外圈也能到达，但绕行代价高；
    /// 穿框而过更近却要抢同一批门洞。用来看「最短路径」与「整体吞吐」是否冲突。
    /// </remarks>
    private static ShowcaseVenue CreateLoop()
    {
        const int rows = 30;
        const int columns = 30;
        const double cell = 0.55;

        // 一格厚的环状设施，四边中点各留三格宽门洞。
        var obstacles = new List<GridPosition>();

        for (int column = 5; column <= 25; column++)
        {
            if (column is >= 14 and <= 16)
            {
                continue;
            }

            obstacles.Add(new GridPosition(7, column));
            obstacles.Add(new GridPosition(22, column));
        }

        for (int row = 9; row <= 21; row++)
        {
            if (row is >= 14 and <= 16)
            {
                continue;
            }

            obstacles.Add(new GridPosition(row, 5));
            obstacles.Add(new GridPosition(row, 24));
        }

        var map = new GridMap(rows, columns, cell, obstacles);

        var stations = new List<Station>
        {
            // 上料覆盖左右两侧、格口靠最下行。
            CreatePickup("P1", new GridPosition(4, 1)),
            CreatePickup("P2", new GridPosition(15, 1)),
            CreatePickup("P3", new GridPosition(20, 1)),
            CreatePickup("P4", new GridPosition(26, 1)),
            CreatePickup("P5", new GridPosition(12, 28)),
            CreatePickup("P6", new GridPosition(20, 28)),

            // 格口一个在框内、两个在框外：跨框与不跨框两条路线同时存在。
            Station.Create("D1", StationKind.Drop, new GridPosition(28, 4)),
            Station.Create("D2", StationKind.Drop, new GridPosition(28, 15)),
            Station.Create("D3", StationKind.Drop, new GridPosition(28, 26)),

            // 待命沿顶边分散。行 1 在方框（行 8..22）之外，全线可通行。
            Station.Create("C1", StationKind.Charging, new GridPosition(1, 4)),
            Station.Create("C2", StationKind.Charging, new GridPosition(1, 11)),
            Station.Create("C3", StationKind.Charging, new GridPosition(1, 19)),
            Station.Create("C4", StationKind.Charging, new GridPosition(1, 26)),
        };

        var zones = new ZoneMap(new[]
        {
            Zone.Create("Z-IN", new ZoneRect(2, 0, 26, 4).Expand(), "上料区", "Induction"),
            Zone.Create("Z-IDLE", new ZoneRect(1, 5, 1, 24).Expand(), "待命区", "Standby"),
        });

        return Build(
            "loop",
            "回字形",
            "四面环墙各开一门，存在「绕外圈」与「穿框而过」两条代价不同的路线。",
            map,
            stations,
            zones,
            new[]
            {
                new ZoneRect(2, 2, 26, 3),
                new ZoneRect(2, 25, 26, 3),
                new ZoneRect(2, 5, 4, 20),
                new ZoneRect(24, 5, 4, 20),
                new ZoneRect(8, 6, 14, 1),
                new ZoneRect(8, 25, 14, 1),
                new ZoneRect(14, 7, 3, 18),
            },
            queueCells: CreatePickupQueues(
                ("P1", new GridPosition(3, 2), new GridPosition(5, 2)),
                ("P2", new GridPosition(14, 2), new GridPosition(16, 2)),
                ("P3", new GridPosition(19, 2), new GridPosition(21, 2)),
                ("P4", new GridPosition(25, 2), new GridPosition(27, 2)),
                ("P5", new GridPosition(10, 27), new GridPosition(14, 27)),
                ("P6", new GridPosition(18, 27), new GridPosition(22, 27))));
    }

    // ------------------------------------------------------------------ 仓库 A / B / C

    /// <summary>仓库 A：横向窄长仓区，不设置货架，保留完整贯通通道。</summary>
    private static ShowcaseVenue CreateWarehouseA()
    {
        const int rows = 30;
        const int columns = 30;
        var map = new GridMap(rows, columns, 0.55);
        var layout = CreateWarehouseStationLayout(
            leftPickupColumn: 0,
            rightPickupColumn: 29,
            topDropRow: 5,
            bottomDropRow: 24,
            leftPickupRows: new[] { 9, 15, 20 },
            rightPickupRows: new[] { 9, 15, 20 },
            topDropColumns: new[] { 7, 13, 19, 25 },
            bottomDropColumns: new[] { 7, 13, 19, 25 },
            chargingCells:
            [
                new GridPosition(7, 2),
                new GridPosition(7, 27),
                new GridPosition(22, 2),
                new GridPosition(22, 27),
            ]);
        var ringQueues =
            new Dictionary<string, IReadOnlyList<GridPosition>>(
                layout.QueueCells,
                StringComparer.Ordinal);
        int[] leftRows = { 9, 15, 20 };
        for (int index = 0; index < leftRows.Length; index++)
        {
            int row = leftRows[index];
            ringQueues[$"P{index + 1}"] =
            [
                new GridPosition(row + 1, 1),
                new GridPosition(row + 2, 1),
            ];
            ringQueues[$"P{index + leftRows.Length + 1}"] =
            [
                new GridPosition(row - 1, 28),
                new GridPosition(row - 2, 28),
            ];
        }

        return Build(
            "warehouse-a",
            "仓库 A",
            "横向窄长仓区；不设置货架，保留完整贯通通道。",
            map,
            layout.Stations,
            ZoneMap.Empty,
            new[] { new ZoneRect(6, 1, 18, 28) },
            queueCells: ringQueues,
            recommendsTimeWindowLease: false);
    }

    /// <summary>仓库 B：标准双深货架仓区，多排实体货架由横纵巷道分隔。</summary>
    private static ShowcaseVenue CreateWarehouseB()
    {
        const int rows = 30;
        const int columns = 30;
        var obstacles = new HashSet<GridPosition>();

        foreach (int startRow in new[] { 5, 10, 15, 20 })
        {
            foreach (int startColumn in new[] { 5, 9, 14, 18, 23 })
            {
                AddObstacleBlock(
                    obstacles,
                    startRow,
                    startColumn,
                    rowCount: 2,
                    columnCount: 3);
            }
        }

        var map = new GridMap(rows, columns, 0.55, obstacles);
        var layout = CreateWarehouseStationLayout(
            leftPickupColumn: 0,
            rightPickupColumn: 29,
            topDropRow: 0,
            bottomDropRow: 29,
            leftPickupRows: new[] { 4, 15, 26 },
            rightPickupRows: new[] { 4, 15, 26 },
            topDropColumns: new[] { 7, 11, 15, 19 },
            bottomDropColumns: new[] { 7, 11, 15, 19 },
            chargingCells:
            [
                new GridPosition(2, 2),
                new GridPosition(2, 27),
                new GridPosition(27, 2),
                new GridPosition(27, 27),
            ]);
        var ringQueues =
            new Dictionary<string, IReadOnlyList<GridPosition>>(
                layout.QueueCells,
                StringComparer.Ordinal);
        int[] ringRows = { 4, 15, 26 };
        for (int index = 0; index < ringRows.Length; index++)
        {
            int row = ringRows[index];
            ringQueues[$"P{index + 1}"] =
            [
                new GridPosition(row + 1, 1),
                new GridPosition(row + 2, 1),
            ];
            ringQueues[$"P{index + ringRows.Length + 1}"] =
            [
                new GridPosition(row - 1, 28),
                new GridPosition(row - 2, 28),
            ];
        }

        return Build(
            "warehouse-b",
            "仓库 B",
            "标准双深货架仓区；多排实体货架由外围环路与横纵巷道分隔，所有通道贯通。",
            map,
            layout.Stations,
            ZoneMap.Empty,
            new[] { new ZoneRect(1, 1, 28, 28) },
            queueCells: ringQueues);
    }

    /// <summary>仓库 C：两个大仓区与中部连廊，仓架块尺寸固定种子可复现。</summary>
    private static ShowcaseVenue CreateWarehouseC()
    {
        const int rows = 34;
        const int columns = 36;
        const int seed = 20261211;
        var random = new Random(seed);
        var obstacles = new HashSet<GridPosition>();

        AddObstacleBlock(obstacles, 5, 6, rowCount: 2, columnCount: 4);
        AddObstacleBlock(obstacles, 10, 13, rowCount: 2, columnCount: 3);
        AddObstacleBlock(obstacles, 20, 18, rowCount: 2, columnCount: 3);
        AddObstacleBlock(obstacles, 25, 24, rowCount: 2, columnCount: 3);
        AddObstacleBlock(
            obstacles,
            29,
            30,
            rowCount: random.Next(2, 3),
            columnCount: 3);

        var map = new GridMap(rows, columns, 0.65, obstacles);
        var layout = CreateWarehouseStationLayout(
            leftPickupColumn: 1,
            rightPickupColumn: 35,
            topDropRow: 1,
            bottomDropRow: 32,
            leftPickupRows: new[] { 5, 10 },
            rightPickupRows: new[] { 20, 27 },
            topDropColumns: new[] { 5, 10, 15 },
            bottomDropColumns: new[] { 19, 24, 29 },
            chargingCells:
            [
                new GridPosition(3, 3),
                new GridPosition(3, 16),
                new GridPosition(30, 16),
                new GridPosition(30, 33),
            ]);

        return Build(
            "warehouse-c",
            "仓库 C",
            $"两个大仓区通过中部连廊连接；仅设置 5 个岛式货架，固定种子 {seed}，所有可通行格形成连通回路。",
            map,
            layout.Stations,
            ZoneMap.Empty,
            new[]
            {
                new ZoneRect(2, 2, 13, 16),
                new ZoneRect(12, 15, 7, 4),
                new ZoneRect(16, 15, 16, 20),
            },
            queueCells: layout.QueueCells);
    }

    private static (
        List<Station> Stations,
        IReadOnlyDictionary<string, IReadOnlyList<GridPosition>> QueueCells)
        CreateWarehouseStationLayout(
            int leftPickupColumn,
            int rightPickupColumn,
            int topDropRow,
            int bottomDropRow,
            IReadOnlyList<int> leftPickupRows,
            IReadOnlyList<int> rightPickupRows,
            IReadOnlyList<int> topDropColumns,
            IReadOnlyList<int> bottomDropColumns,
            IReadOnlyList<GridPosition> chargingCells)
    {
        var stations = new List<Station>(
            leftPickupRows.Count +
            rightPickupRows.Count +
            topDropColumns.Count +
            bottomDropColumns.Count +
            chargingCells.Count);
        var queues = new Dictionary<string, IReadOnlyList<GridPosition>>(
            StringComparer.Ordinal);

        for (int index = 0; index < leftPickupRows.Count; index++)
        {
            int row = leftPickupRows[index];
            string leftId = $"P{index + 1}";
            stations.Add(CreatePickup(
                leftId,
                new GridPosition(row, leftPickupColumn)));
            queues[leftId] =
            [
                new GridPosition(row - 1, leftPickupColumn + 1),
                new GridPosition(row + 1, leftPickupColumn + 1),
            ];
        }

        for (int index = 0; index < rightPickupRows.Count; index++)
        {
            int row = rightPickupRows[index];
            string rightId = $"P{leftPickupRows.Count + index + 1}";
            stations.Add(CreatePickup(
                rightId,
                new GridPosition(row, rightPickupColumn)));
            queues[rightId] =
            [
                new GridPosition(row - 1, rightPickupColumn - 1),
                new GridPosition(row + 1, rightPickupColumn - 1),
            ];
        }

        for (int index = 0; index < topDropColumns.Count; index++)
        {
            int column = topDropColumns[index];
            stations.Add(Station.Create(
                $"D{index + 1}",
                StationKind.Drop,
                new GridPosition(topDropRow, column)));
        }

        for (int index = 0; index < bottomDropColumns.Count; index++)
        {
            int column = bottomDropColumns[index];
            stations.Add(Station.Create(
                $"D{topDropColumns.Count + index + 1}",
                StationKind.Drop,
                new GridPosition(bottomDropRow, column)));
        }

        for (int index = 0; index < chargingCells.Count; index++)
        {
            stations.Add(Station.Create(
                $"C{index + 1}",
                StationKind.Charging,
                chargingCells[index]));
        }

        return (stations, queues);
    }

    private static void AddObstacleBlock(
        ISet<GridPosition> obstacles,
        int startRow,
        int startColumn,
        int rowCount,
        int columnCount)
    {
        for (int row = startRow; row < startRow + rowCount; row++)
        {
            for (int column = startColumn;
                 column < startColumn + columnCount;
                 column++)
            {
                obstacles.Add(new GridPosition(row, column));
            }
        }
    }

    /// <summary>
    /// 生成一张固定种子的仓储场地。相同种子始终生成同一张地图，便于复现实验。
    /// </summary>
    /// <remarks>
    /// 生成器只改变货架块的宽度、深度与位置，不破坏三条纵向主通道和四条横向主通道。
    /// 因此随机变化不会制造“看起来随机、实际站点不可达”的场地。
    /// </remarks>
    public static ShowcaseVenue CreateGeneratedWarehouse(int seed, string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        const int rows = 34;
        const int columns = 36;
        const double cell = 0.65;

        var random = new Random(seed);
        var obstacles = new HashSet<GridPosition>();

        // 四组货架带、每组三个仓块；通道固定在组与组、块与块之间。
        int[] rackBandStarts = { 7, 13, 19, 25 };
        (int Start, int End)[] columnBlocks = { (7, 13), (17, 23), (27, 31) };

        foreach (int bandStart in rackBandStarts)
        {
            foreach ((int blockStart, int blockEnd) in columnBlocks)
            {
                int maxWidth = blockEnd - blockStart + 1;
                int width = random.Next(Math.Max(3, maxWidth - 3), maxWidth);
                int startColumn = blockStart + random.Next(0, maxWidth - width + 1);
                int depth = random.Next(2, 4);
                int startRow = bandStart + (3 - depth);

                for (int row = startRow; row < startRow + depth; row++)
                {
                    for (int column = startColumn; column < startColumn + width; column++)
                    {
                        obstacles.Add(new GridPosition(row, column));
                    }
                }
            }
        }

        var map = new GridMap(rows, columns, cell, obstacles);

        int[] pickupRows = PickDistinct(random, new[] { 5, 11, 17, 23, 29 }, 4);
        int[] dropColumns = PickDistinct(random, new[] { 8, 15, 22, 29 }, 4);
        int[] chargingColumns = PickDistinct(random, new[] { 5, 12, 19, 26, 32 }, 4);

        var stations = new List<Station>();
        for (int i = 0; i < pickupRows.Length; i++)
        {
            stations.Add(CreatePickup(
                $"P{i + 1}",
                new GridPosition(pickupRows[i], 0)));
        }
        int[] rightPickupRows = { 11, 23 };
        for (int i = 0; i < rightPickupRows.Length; i++)
        {
            stations.Add(CreatePickup(
                $"P{pickupRows.Length + i + 1}",
                new GridPosition(rightPickupRows[i], columns - 1)));
        }

        for (int i = 0; i < dropColumns.Length; i++)
        {
            stations.Add(Station.Create($"D{i + 1}", StationKind.Drop, new GridPosition(rows - 1, dropColumns[i])));
        }

        for (int i = 0; i < chargingColumns.Length; i++)
        {
            stations.Add(Station.Create($"C{i + 1}", StationKind.Charging, new GridPosition(1, chargingColumns[i])));
        }

        var zones = new ZoneMap(new[]
        {
            Zone.Create("Z-IN", new ZoneRect(2, 0, 29, 4).Expand(), "上料区", "Induction"),
            Zone.Create("Z-IDLE", new ZoneRect(1, 5, 2, 29).Expand(), "待命区", "Standby"),
            Zone.Create("Z-OUT", new ZoneRect(31, 5, 3, 29).Expand(), "出库区", "Outbound"),
        });

        return Build(
            $"generated-{seed}",
            name,
            $"种子 {seed} · 三格主通道 · 双深货架 · 左右双侧上料口",
            map,
            stations,
            zones,
            new[]
            {
                new ZoneRect(0, 0, 7, 36),
                new ZoneRect(10, 0, 3, 36),
                new ZoneRect(16, 0, 3, 36),
                new ZoneRect(22, 0, 3, 36),
                new ZoneRect(28, 0, 6, 36),
                new ZoneRect(0, 0, 34, 7),
                new ZoneRect(0, 14, 34, 3),
                new ZoneRect(0, 24, 34, 3),
                new ZoneRect(0, 32, 34, 4),
            },
            generationSeed: seed,
            queueCells: CreatePickupQueues(
                pickupRows
                    .Select((row, index) => (
                        $"P{index + 1}",
                        new GridPosition(row - 1, 1),
                        new GridPosition(row + 1, 1)))
                    .Concat(rightPickupRows
                        .Select((row, index) => (
                            $"P{pickupRows.Length + index + 1}",
                            new GridPosition(row - 1, columns - 2),
                            new GridPosition(row + 1, columns - 2))))
                    .ToArray()));
    }

    private static int[] PickDistinct(Random random, int[] candidates, int count)
    {
        int[] shuffled = candidates.ToArray();
        for (int i = shuffled.Length - 1; i > 0; i--)
        {
            int swapIndex = random.Next(i + 1);
            (shuffled[i], shuffled[swapIndex]) = (shuffled[swapIndex], shuffled[i]);
        }

        return shuffled.Take(Math.Min(count, shuffled.Length)).Order().ToArray();
    }

    private static Station CreatePickup(
        string id,
        GridPosition cell) =>
        Station.Create(
            id,
            StationKind.Pickup,
            cell,
            serviceCapacity: 3);

    private static IReadOnlyDictionary<string, IReadOnlyList<GridPosition>>
        CreatePickupQueues(
            params (
                string StationId,
                GridPosition First,
                GridPosition Second)[] queues) =>
        queues.ToDictionary(
            queue => queue.StationId,
            queue => (IReadOnlyList<GridPosition>)new[]
            {
                queue.First,
                queue.Second,
            },
            StringComparer.Ordinal);

    private static IReadOnlyDictionary<string, IReadOnlyList<GridPosition>>
        MergeQueues(
            params IReadOnlyDictionary<
                string,
                IReadOnlyList<GridPosition>>[] queueSets)
    {
        var merged = new Dictionary<
            string,
            IReadOnlyList<GridPosition>>(StringComparer.Ordinal);
        foreach (var queueSet in queueSets)
        {
            foreach ((string stationId, IReadOnlyList<GridPosition> cells)
                     in queueSet)
            {
                if (!merged.TryAdd(stationId, cells))
                {
                    throw new ArgumentException(
                        $"站点 {stationId} 的队列配置重复。");
                }
            }
        }

        return merged;
    }

    // ------------------------------------------------------------------ 装配与自检

    /// <summary>
    /// 装配场地并做完整自检：站点合法性、区域合法性、站点可达性。
    /// </summary>
    /// <remarks>
    /// 三类问题都必须在构造期抛异常而不是运行时才发现：
    /// <list type="bullet">
    ///   <item>站点越界或压障碍 → 规划直接失败，任务永远卡在去上货；</item>
    ///   <item>区域含障碍 → 区域框会盖住墙，视觉上误导；</item>
    ///   <item>站点被墙隔断 → 任务能创建，但车永远到不了，最难排查。</item>
    /// </list>
    /// 可达性用生产寻路器验，不另写一套连通性算法——两套判据迟早会不一致。
    /// </remarks>
    private static ShowcaseVenue Build(
        string id,
        string name,
        string description,
        GridMap map,
        List<Station> stations,
        ZoneMap zones,
        IReadOnlyList<ZoneRect> lanes,
        int? generationSeed = null,
        IReadOnlyDictionary<string, IReadOnlyList<GridPosition>>?
            queueCells = null,
        bool recommendsTimeWindowLease = false,
        int recommendedTimeWindowLeaseMinRobotCount = 0,
        int recommendedTimeWindowLeaseMaxRobotCount = 0,
        MapTrafficLayout? trafficLayout = null)
    {
        var stationMap = new StationMap(stations, queueCells);

        return Assemble(
            id,
            name,
            description,
            map,
            stationMap,
            zones,
            lanes,
            generationSeed,
            requireChargingStation: true,
            recommendsTimeWindowLease:
                recommendsTimeWindowLease,
            recommendedTimeWindowLeaseMinRobotCount:
                recommendedTimeWindowLeaseMinRobotCount,
            recommendedTimeWindowLeaseMaxRobotCount:
                recommendedTimeWindowLeaseMaxRobotCount,
            trafficLayout: trafficLayout);
    }

    private static ShowcaseVenue Assemble(
        string id,
        string name,
        string description,
        GridMap map,
        StationMap stationMap,
        ZoneMap zones,
        IReadOnlyList<ZoneRect> lanes,
        int? generationSeed,
        bool requireChargingStation,
        bool allowStationCellOnObstacle = false,
        string? mapFamilyId = null,
        string? mapFamilyName = null,
        string? mapVariantLabel = null,
        int mapVariantNumber = 0,
        string? sourceVariantId = null,
        bool recommendsTimeWindowLease = false,
        int recommendedTimeWindowLeaseMinRobotCount = 0,
        int recommendedTimeWindowLeaseMaxRobotCount = 0,
        MapTrafficLayout? trafficLayout = null)
    {
        var problems = new List<string>();
        problems.AddRange(stationMap.Validate(
            map,
            allowStationCellOnObstacle));
        problems.AddRange(zones.Validate(map));

        foreach (ZoneRect lane in lanes)
        {
            GridPosition? invalid = lane
                .Expand()
                .Where(cell => !map.IsWithinBounds(cell))
                .Select(cell => (GridPosition?)cell)
                .FirstOrDefault();
            if (invalid is { } badCell)
            {
                problems.Add($"通道范围包含越界格 {badCell}。");
                break;
            }
        }

        if (problems.Count > 0)
        {
            throw new InvalidOperationException(
                $"场地 {name} 定义不合法：{string.Join("；", problems)}");
        }

        if (generationSeed is null)
        {
            map = RestrictMovementToWorkAreas(map, lanes);
        }

        if (trafficLayout is not null)
        {
            try
            {
                trafficLayout = new MapTrafficLayout(
                    map,
                    trafficLayout.Lanes,
                    trafficLayout.Crossings);
            }
            catch (ArgumentException exception)
            {
                throw new InvalidOperationException(
                    $"场地 {name} 的固定交通布局不能绑定到最终通行地图：{exception.Message}",
                    exception);
            }
        }

        foreach (Station station in stationMap.Stations)
        {
            foreach (GridPosition queueCell in
                     stationMap.GetQueueCells(station.Id))
            {
                if (!map.IsWithinBounds(queueCell) ||
                    !map.IsWalkable(queueCell))
                {
                    problems.Add(
                        $"站点 {station.Id} 的队列格 {queueCell} " +
                        "在通行区域约束后不可通行。");
                }
            }
        }

        if (problems.Count > 0)
        {
            throw new InvalidOperationException(
                $"场地 {name} 定义不合法：{string.Join("；", problems)}");
        }

        GridPosition[] standby = stationMap.GetByKind(StationKind.Charging)
            .Select(s => s.Cell)
            .ToArray();

        if (standby.Length == 0 && !requireChargingStation)
        {
            standby = stationMap.GetByKind(StationKind.Parking)
                .Select(s => s.Cell)
                .ToArray();
        }

        if (standby.Length == 0 && !requireChargingStation)
        {
            GridPosition? firstWalkable = FindFirstWalkable(map);
            if (firstWalkable is { } cell)
            {
                standby = new[] { cell };
            }
        }

        if (standby.Length == 0 && requireChargingStation)
        {
            throw new InvalidOperationException($"场地 {name} 没有充电位，无法作为待命点。");
        }

        if (standby.Length == 0)
        {
            throw new InvalidOperationException($"场地 {name} 没有可通行格，无法安置机器人。");
        }

        standby = standby
            .Select(cell =>
            {
                Station? station = stationMap.FindByCell(cell);
                return station is null
                    ? cell
                    : StationServiceCell.Resolve(map, station);
            })
            .Distinct()
            .ToArray();

        // 从第一个待命位出发，必须能到达每一个上料站与格口。
        GridPosition origin = standby[0];
        foreach (Station station in stationMap.Stations)
        {
            if (station.Cell == origin)
            {
                continue;
            }

            GridPosition serviceCell = StationServiceCell.Resolve(map, station);
            PathResult path = Pathfinder.FindPath(map, origin, serviceCell);
            if (!path.Success)
            {
                throw new InvalidOperationException(
                    $"场地 {name} 的站点 {station.Id}（{station.Cell}，服务格 {serviceCell}）从待命位 {origin} 不可达：{path.FailureReason}");
            }
        }

        return new ShowcaseVenue(
            id,
            name,
            description,
            map,
            stationMap,
            zones,
            lanes,
            standby,
            generationSeed,
            mapFamilyId,
            mapFamilyName,
            mapVariantLabel,
            mapVariantNumber,
            sourceVariantId,
            recommendsTimeWindowLease,
            recommendedTimeWindowLeaseMinRobotCount,
            recommendedTimeWindowLeaseMaxRobotCount,
            trafficLayout);
    }

    private static GridPosition? FindFirstWalkable(GridMap map)
    {
        for (int row = 0; row < map.Rows; row++)
        {
            for (int column = 0; column < map.Columns; column++)
            {
                var cell = new GridPosition(row, column);
                if (map.IsWalkable(cell))
                {
                    return cell;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// 内建场地只允许在浅青工作区和站点服务格内运动，其余深灰格作为不可通行背景。
    /// </summary>
    private static GridMap RestrictMovementToWorkAreas(
        GridMap map,
        IReadOnlyList<ZoneRect> lanes)
    {
        if (lanes.Count == 0)
        {
            return map;
        }

        var allowed = lanes
            .SelectMany(lane => lane.Expand())
            .ToHashSet();
        var obstacles = new List<GridPosition>();
        for (int row = 0; row < map.Rows; row++)
        {
            for (int column = 0; column < map.Columns; column++)
            {
                var cell = new GridPosition(row, column);
                if (map.IsObstacle(cell) || !allowed.Contains(cell))
                {
                    obstacles.Add(cell);
                }
            }
        }

        return new GridMap(
            map.Rows,
            map.Columns,
            map.CellSizeMeters,
            obstacles);
    }
}
