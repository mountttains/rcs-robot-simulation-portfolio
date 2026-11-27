using RobotSim.Core.Map;
using RobotSim.Core.Pathfinding;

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
        IReadOnlyList<GridPosition> standbyCells)
    {
        Id = id;
        Name = name;
        Description = description;
        Map = map;
        Stations = stations;
        Zones = zones;
        StandbyCells = standbyCells;
    }

    /// <summary>场地标识，用于切换与日志。</summary>
    public string Id { get; }

    /// <summary>场地显示名。</summary>
    public string Name { get; }

    /// <summary>一句话说明这张场地的交通特征，显示在设置页。</summary>
    public string Description { get; }

    public GridMap Map { get; }

    public StationMap Stations { get; }

    /// <summary>区域表。只用于展示。</summary>
    public ZoneMap Zones { get; }

    /// <summary>待命格（充电位所在格）。回流目标从这里挑。</summary>
    public IReadOnlyList<GridPosition> StandbyCells { get; }

    /// <summary>
    /// 全部内置场地，按「由易到难」排序。
    /// </summary>
    /// <remarks>
    /// 顺序有意义：设置页用它决定下拉顺序，也让「换个场地试试」有一条默认的渐进路径。
    /// </remarks>
    public static IReadOnlyList<ShowcaseVenue> All { get; } = new[]
    {
        CreateSortingCenter(),
        CreateGateway(),
        CreateRackAisle(),
        CreateLoop(),
    };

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

    // ------------------------------------------------------------------ 场地 A：分拣中心

    /// <summary>
    /// 分拣中心：物料从左侧人工上料口进厂，成品从底部格口出。
    /// </summary>
    /// <remarks>
    /// 中部一道竖墙把场地分成「收料侧」与「发货侧」，只留上下两个门洞。
    /// 车流方向因此天然是「左边进 → 穿门洞 → 下行到格口」，两台以上就会在门洞前排队，
    /// 这是最能暴露交通预约行为的构型。
    /// </remarks>
    private static ShowcaseVenue CreateSortingCenter()
    {
        const int rows = 30;
        const int columns = 30;
        const double cell = 0.55;

        // 竖墙在列 15，行 2..27，留两个门洞（行 6 与行 20）。
        var obstacles = new List<GridPosition>();
        for (int row = 2; row <= 27; row++)
        {
            if (row == 6 || row == 20)
            {
                continue;
            }

            obstacles.Add(new GridPosition(row, 15));
        }

        var map = new GridMap(rows, columns, cell, obstacles);

        var stations = new List<Station>
        {
            // 上料：占满最左一列（列 0）。
            // **必须是最外圈**：上料是人工操作，人站在地图外往格子里放料，
            // 占在内侧格（原列 1）时站点与外墙之间还隔一格，人伸手进不去。
            Station.Create("P1", StationKind.Pickup, new GridPosition(4, 0)),
            Station.Create("P2", StationKind.Pickup, new GridPosition(11, 0)),
            Station.Create("P3", StationKind.Pickup, new GridPosition(19, 0)),
            Station.Create("P4", StationKind.Pickup, new GridPosition(25, 0)),

            // 格口：最下一行（行 28 已是末行，索引 0..29），贴着发货线。
            Station.Create("D1", StationKind.Drop, new GridPosition(29, 4)),
            Station.Create("D2", StationKind.Drop, new GridPosition(29, 11)),
            Station.Create("D3", StationKind.Drop, new GridPosition(29, 20)),
            Station.Create("D4", StationKind.Drop, new GridPosition(29, 26)),

            // 待命：沿顶边分散。四台车若停在相邻格，开局会叠成一团看不清；
            // 行 1 在竖墙（行 2..27）之外，全线可通行。
            Station.Create("C1", StationKind.Charging, new GridPosition(1, 4)),
            Station.Create("C2", StationKind.Charging, new GridPosition(1, 9)),
            Station.Create("C3", StationKind.Charging, new GridPosition(1, 19)),
            Station.Create("C4", StationKind.Charging, new GridPosition(1, 24)),
        };

        var zones = new ZoneMap(new[]
        {
            Zone.Create("Z-IN", new ZoneRect(2, 0, 26, 4).Expand(), "上料区", "Induction"),
            Zone.Create("Z-IDLE", new ZoneRect(1, 24, 1, 5).Expand(), "待命区", "Standby"),
        });

        return Build(
            "sorting-center",
            "分拣中心",
            "左侧人工上料 → 穿中部双门洞 → 底部格口。两台以上必在门洞前排队。",
            map,
            stations,
            zones);
    }

    // ------------------------------------------------------------------ 场地 B：门字形

    /// <summary>
    /// 门字形：一道 U 形墙把场地围出半个死角，车必须绕过整个门框才能到达对侧。
    /// </summary>
    /// <remarks>
    /// 与「中间一道墙」的差别是绕行距离更长，且两个上料口分居门框内外，
    /// 会出现「同在门框内但必须绕出去」的路线，适合观察路径长度对调度的影响。
    /// </remarks>
    private static ShowcaseVenue CreateGateway()
    {
        const int rows = 30;
        const int columns = 30;
        const double cell = 0.55;

        // 门框：上横梁行 8（列 6..23），左立柱列 6（行 8..22），右立柱列 23（行 8..22）。
        // 开口朝下，车只能从行 23 以下穿过去。
        var obstacles = new List<GridPosition>();

        for (int column = 6; column <= 23; column++)
        {
            obstacles.Add(new GridPosition(8, column));
        }

        for (int row = 9; row <= 22; row++)
        {
            obstacles.Add(new GridPosition(row, 6));
            obstacles.Add(new GridPosition(row, 23));
        }

        var map = new GridMap(rows, columns, cell, obstacles);

        var stations = new List<Station>
        {
            // 上料全部靠最左列，格口全部靠最下行，与其它场地保持一致。
            Station.Create("P1", StationKind.Pickup, new GridPosition(3, 0)),
            Station.Create("P2", StationKind.Pickup, new GridPosition(12, 0)),
            Station.Create("P3", StationKind.Pickup, new GridPosition(26, 0)),

            Station.Create("D1", StationKind.Drop, new GridPosition(29, 3)),
            Station.Create("D2", StationKind.Drop, new GridPosition(29, 15)),
            Station.Create("D3", StationKind.Drop, new GridPosition(29, 28)),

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
            zones);
    }

    // ------------------------------------------------------------------ 场地 C：货架形

    /// <summary>
    /// 货架形：四排平行货架，通道只在两端。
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

        // 四排货架，行 6/12/18/24，列 6..25。
        // 左侧留出 6 列而不是 4 列：上料区框要占前 5 列才装得下「上料区」三个字，
        // 而区域不能含障碍格（构造期会被 ZoneMap.Validate 拒绝）。
        var obstacles = new List<GridPosition>();
        foreach (int rackRow in new[] { 6, 12, 18, 24 })
        {
            for (int column = 6; column <= 25; column++)
            {
                obstacles.Add(new GridPosition(rackRow, column));
            }
        }

        var map = new GridMap(rows, columns, cell, obstacles);

        var stations = new List<Station>
        {
            // 上料口放在最左列，正对着两条货架之间的横向通道（行 9/15/21 都是通道行）。
            Station.Create("P1", StationKind.Pickup, new GridPosition(9, 0)),
            Station.Create("P2", StationKind.Pickup, new GridPosition(15, 0)),
            Station.Create("P3", StationKind.Pickup, new GridPosition(21, 0)),

            Station.Create("D1", StationKind.Drop, new GridPosition(29, 8)),
            Station.Create("D2", StationKind.Drop, new GridPosition(29, 15)),
            Station.Create("D3", StationKind.Drop, new GridPosition(29, 22)),

            // 待命沿顶边分散，行 1 与各货架（行 6/12/18/24）不冲突。
            Station.Create("C1", StationKind.Charging, new GridPosition(1, 4)),
            Station.Create("C2", StationKind.Charging, new GridPosition(1, 11)),
            Station.Create("C3", StationKind.Charging, new GridPosition(1, 18)),
            Station.Create("C4", StationKind.Charging, new GridPosition(1, 25)),
        };

        var zones = new ZoneMap(new[]
        {
            // 上料区只占第 0、1 两列：货架从列 6 开始，坑得再宽也与货架不冲突，
            // 但坑过宽会让“贴边人工上料”的语义看不清，只框最边一窄条。
            Zone.Create("Z-IN", new ZoneRect(2, 0, 26, 2).Expand(), "上料区", "Induction"),
            Zone.Create("Z-IDLE", new ZoneRect(1, 5, 1, 24).Expand(), "待命区", "Standby"),
        });

        return Build(
            "rack-aisle",
            "货架形",
            "四排平行货架，只能在两端纵向通道错车，最容易出现互让与死锁。",
            map,
            stations,
            zones);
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

        // 方框：行 8 与行 22（列 6..24），列 6 与列 24（行 8..22），四边中点各留一个门。
        var obstacles = new List<GridPosition>();

        for (int column = 6; column <= 24; column++)
        {
            if (column == 15)
            {
                continue;
            }

            obstacles.Add(new GridPosition(8, column));
            obstacles.Add(new GridPosition(22, column));
        }

        for (int row = 9; row <= 21; row++)
        {
            if (row == 15)
            {
                continue;
            }

            obstacles.Add(new GridPosition(row, 6));
            obstacles.Add(new GridPosition(row, 24));
        }

        var map = new GridMap(rows, columns, cell, obstacles);

        var stations = new List<Station>
        {
            // 上料靠最左列、格口靠最下行，与其它场地一致。
            Station.Create("P1", StationKind.Pickup, new GridPosition(4, 0)),
            Station.Create("P2", StationKind.Pickup, new GridPosition(15, 0)),
            Station.Create("P3", StationKind.Pickup, new GridPosition(26, 0)),

            // 格口一个在框内、两个在框外：跨框与不跨框两条路线同时存在。
            Station.Create("D1", StationKind.Drop, new GridPosition(29, 4)),
            Station.Create("D2", StationKind.Drop, new GridPosition(29, 15)),
            Station.Create("D3", StationKind.Drop, new GridPosition(29, 26)),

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
            zones);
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
        ZoneMap zones)
    {
        var stationMap = new StationMap(stations);

        var problems = new List<string>();
        problems.AddRange(stationMap.Validate(map));
        problems.AddRange(zones.Validate(map));

        if (problems.Count > 0)
        {
            throw new InvalidOperationException(
                $"场地 {name} 定义不合法：{string.Join("；", problems)}");
        }

        GridPosition[] standby = stationMap.GetByKind(StationKind.Charging)
            .Select(s => s.Cell)
            .ToArray();

        if (standby.Length == 0)
        {
            throw new InvalidOperationException($"场地 {name} 没有充电位，无法作为待命点。");
        }

        // 从第一个待命位出发，必须能到达每一个上料站与格口。
        GridPosition origin = standby[0];
        foreach (Station station in stationMap.Stations)
        {
            if (station.Cell == origin)
            {
                continue;
            }

            PathResult path = Pathfinder.FindPath(map, origin, station.Cell);
            if (!path.Success)
            {
                throw new InvalidOperationException(
                    $"场地 {name} 的站点 {station.Id}（{station.Cell}）从待命位 {origin} 不可达：{path.FailureReason}");
            }
        }

        return new ShowcaseVenue(id, name, description, map, stationMap, zones, standby);
    }
}
