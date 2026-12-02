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
        IReadOnlyList<ZoneRect> lanes,
        IReadOnlyList<GridPosition> standbyCells,
        int? generationSeed)
    {
        Id = id;
        Name = name;
        Description = description;
        Map = map;
        Stations = stations;
        Zones = zones;
        Lanes = lanes;
        StandbyCells = standbyCells;
        GenerationSeed = generationSeed;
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

    /// <summary>主通道范围。只用于场地展示，不参与寻路代价或交通规则。</summary>
    public IReadOnlyList<ZoneRect> Lanes { get; }

    /// <summary>待命格（充电位所在格）。回流目标从这里挑。</summary>
    public IReadOnlyList<GridPosition> StandbyCells { get; }

    /// <summary>
    /// 场地生成种子。仅程序生成的场地有值；固定手工场地为 <see langword="null"/>。
    /// </summary>
    public int? GenerationSeed { get; }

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
        CreateGeneratedWarehouse(20261201, "随机仓库 A"),
        CreateGeneratedWarehouse(20261202, "随机仓库 B"),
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
        ZoneMap zones)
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
            requireChargingStation: false);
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

        // 中部设备隔断占 3 列宽，两个门洞各 3 格高，形成可见的双向缓冲区。
        var obstacles = new List<GridPosition>();
        for (int row = 2; row <= 27; row++)
        {
            if (row is >= 5 and <= 7 || row is >= 19 and <= 21)
            {
                continue;
            }

            for (int column = 14; column <= 16; column++)
            {
                obstacles.Add(new GridPosition(row, column));
            }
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
            //
            // **为什么留在顶边而不是挪到格口附近**：回流只发生在「队列里没活可接」时，
            // 那一刻机器人本来就闲着，回程远近不影响产能；而待命格一旦靠近格口行，
            // 开局 20 台车会按「离待命格最近」铺满那一行，等于在格口正上方码一道人墙。
            // 顶边是车流最稀的一带（上料在左列、格口在最下行），停在那里才不挡路。
            // 真正该减的回流空驶由调度器的「卸货后直接接力」消除，不靠挪站点。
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
            zones,
            new[]
            {
                new ZoneRect(1, 4, 2, 26),
                new ZoneRect(5, 2, 3, 27),
                new ZoneRect(19, 2, 3, 27),
                new ZoneRect(26, 2, 3, 27),
                new ZoneRect(3, 1, 23, 3),
                new ZoneRect(3, 16, 23, 3),
            });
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

        // 门框：上横梁占两行，左右立柱各两列宽；开口朝下，保留完整回转空间。
        var obstacles = new List<GridPosition>();

        for (int row = 6; row <= 7; row++)
        {
            for (int column = 5; column <= 24; column++)
            {
                obstacles.Add(new GridPosition(row, column));
            }
        }

        for (int row = 8; row <= 22; row++)
        {
            for (int column = 5; column <= 6; column++)
            {
                obstacles.Add(new GridPosition(row, column));
            }

            for (int column = 23; column <= 24; column++)
            {
                obstacles.Add(new GridPosition(row, column));
            }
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
            zones,
            new[]
            {
                new ZoneRect(1, 3, 4, 26),
                new ZoneRect(2, 1, 26, 3),
                new ZoneRect(2, 26, 26, 3),
                new ZoneRect(23, 3, 5, 26),
            });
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

        // 四排三深货架：每排三格深，形成有实体体量的货架组。
        // 行 4..6、11..13、18..20、25..27，列 6..25；排间保留四格主通道。
        // 左侧留出 6 列，让上料区、人工操作面与货架端部之间有清楚的作业间距。
        var obstacles = new List<GridPosition>();
        foreach (int rackRow in new[] { 4, 5, 6, 11, 12, 13, 18, 19, 20, 25, 26, 27 })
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
            zones,
            new[]
            {
                new ZoneRect(0, 2, 4, 27),
                new ZoneRect(7, 2, 4, 27),
                new ZoneRect(14, 2, 4, 27),
                new ZoneRect(21, 2, 4, 27),
                new ZoneRect(28, 2, 2, 27),
                new ZoneRect(2, 2, 27, 3),
                new ZoneRect(2, 26, 27, 3),
            });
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

        // 两格厚的环状设施，四边中点各留三格宽门洞。
        var obstacles = new List<GridPosition>();

        for (int column = 5; column <= 25; column++)
        {
            if (column is >= 14 and <= 16)
            {
                continue;
            }

            for (int row = 7; row <= 8; row++)
            {
                obstacles.Add(new GridPosition(row, column));
            }

            for (int row = 22; row <= 23; row++)
            {
                obstacles.Add(new GridPosition(row, column));
            }
        }

        for (int row = 9; row <= 21; row++)
        {
            if (row is >= 14 and <= 16)
            {
                continue;
            }

            for (int column = 5; column <= 6; column++)
            {
                obstacles.Add(new GridPosition(row, column));
            }

            for (int column = 24; column <= 25; column++)
            {
                obstacles.Add(new GridPosition(row, column));
            }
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
            zones,
            new[]
            {
                new ZoneRect(2, 2, 26, 3),
                new ZoneRect(2, 25, 26, 3),
                new ZoneRect(2, 5, 3, 20),
                new ZoneRect(25, 5, 3, 20),
                new ZoneRect(14, 7, 3, 18),
            });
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
                int width = random.Next(Math.Max(4, maxWidth - 2), maxWidth + 1);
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
            stations.Add(Station.Create($"P{i + 1}", StationKind.Pickup, new GridPosition(pickupRows[i], 0)));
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
            $"种子 {seed} · 三格主通道 · 双深货架与随机仓块尺寸",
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
            generationSeed: seed);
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
        int? generationSeed = null)
    {
        var stationMap = new StationMap(stations);

        return Assemble(
            id,
            name,
            description,
            map,
            stationMap,
            zones,
            lanes,
            generationSeed,
            requireChargingStation: true);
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
        bool requireChargingStation)
    {
        var problems = new List<string>();
        problems.AddRange(stationMap.Validate(map));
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

        return new ShowcaseVenue(
            id,
            name,
            description,
            map,
            stationMap,
            zones,
            lanes,
            standby,
            generationSeed);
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
}
