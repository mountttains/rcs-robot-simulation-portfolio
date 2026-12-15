using RobotSim.Core.Map;

namespace RobotSim.Core.Sites;

/// <summary>
/// 内置场地的内存固定车道候选。这里不是地图文件或生产默认的来源；
/// 在布局进入正式地图版本前，只供显式实验装配使用。
/// </summary>
public static class ShowcaseFixedLaneLayouts
{
    public const string SortingCenterCandidateId =
        "sorting-center-fixed-lanes-v0";
    public const string SortingCenterCandidateV1Id =
        "sorting-center-fixed-lanes-v1-inverted";
    public const string SortingCenterCandidateV2Id =
        "sorting-center-fixed-lanes-v2-split-loops";
    public const string SortingCenterCandidateV3Id =
        "sorting-center-fixed-lanes-v3-relaxed-upper-full-capacity";
    public const string SortingCenterCandidateV4Id =
        "sorting-center-fixed-lanes-v4-relaxed-lower";
    public const string SortingCenterCandidateV5Id =
        "sorting-center-column-alternating-v5";
    public const string SortingCenterCandidateV6Id =
        "sorting-center-column-alternating-v6-index1-only-bidirectional";
    public const int SortingCenterRecommendedMinRobotCount = 20;
    public const int SortingCenterRecommendedMaxRobotCount = 20;
    public const string WarehouseARingCandidateId =
        "warehouse-a-ring-v0";
    public const string WarehouseBRingCandidateId =
        "warehouse-b-ring-v0";

    public static bool RecommendsFor(
        ShowcaseVenue venue,
        int robotCount) =>
        string.Equals(
            venue.Id,
            ShowcaseVenue.Default.Id,
            StringComparison.Ordinal)
        && robotCount is >=
            SortingCenterRecommendedMinRobotCount
            and <= SortingCenterRecommendedMaxRobotCount;

    public static MapTrafficLayout
        CreateSortingCenterCandidate(
            ShowcaseVenue venue)
    {
        ArgumentNullException.ThrowIfNull(venue);
        if (!string.Equals(
                venue.Id,
                ShowcaseVenue.Default.Id,
                StringComparison.Ordinal))
        {
            throw new ArgumentException(
                "当前只有默认分拣中心定义了固定车道候选。",
                nameof(venue));
        }

        return new MapTrafficLayout(
            venue.Map,
            new[]
            {
                Lane(
                    "trunk-north-2",
                    FixedTrafficLaneAxis.Column,
                    2,
                    2,
                    28,
                    -1),
                Lane(
                    "trunk-north-3",
                    FixedTrafficLaneAxis.Column,
                    3,
                    2,
                    28,
                    -1),
                Lane(
                    "trunk-south-4",
                    FixedTrafficLaneAxis.Column,
                    4,
                    2,
                    28,
                    1),
                Lane(
                    "trunk-south-5",
                    FixedTrafficLaneAxis.Column,
                    5,
                    2,
                    28,
                    1),
                Lane(
                    "upper-east-6",
                    FixedTrafficLaneAxis.Row,
                    6,
                    2,
                    27,
                    1),
                Lane(
                    "upper-east-7",
                    FixedTrafficLaneAxis.Row,
                    7,
                    2,
                    27,
                    1),
                Lane(
                    "upper-west-8",
                    FixedTrafficLaneAxis.Row,
                    8,
                    2,
                    27,
                    -1),
                Lane(
                    "upper-west-9",
                    FixedTrafficLaneAxis.Row,
                    9,
                    2,
                    27,
                    -1),
                Lane(
                    "lower-east-20",
                    FixedTrafficLaneAxis.Row,
                    20,
                    2,
                    27,
                    1),
                Lane(
                    "lower-east-21",
                    FixedTrafficLaneAxis.Row,
                    21,
                    2,
                    27,
                    1),
                Lane(
                    "lower-west-22",
                    FixedTrafficLaneAxis.Row,
                    22,
                    2,
                    27,
                    -1),
                Lane(
                    "lower-west-23",
                    FixedTrafficLaneAxis.Row,
                    23,
                    2,
                    27,
                    -1),
            },
            new[]
            {
                Crossing(
                    "upper-north-entry",
                    rows: new[] { 6, 7 },
                    columns: new[] { 2, 3 }),
                Crossing(
                    "upper-south-exit",
                    rows: new[] { 8, 9 },
                    columns: new[] { 4, 5 }),
                Crossing(
                    "lower-south-entry",
                    rows: new[] { 20, 21 },
                    columns: new[] { 4, 5 }),
                Crossing(
                    "lower-north-exit",
                    rows: new[] { 22, 23 },
                    columns: new[] { 2, 3 }),
            });
    }

    /// <summary>
    /// v1 根据 v0 三个设计种子暴露的反向请求位置反转整套循环方向。
    /// 方向改名同时进入布局语义指纹，避免与 v0 混淆。
    /// </summary>
    public static MapTrafficLayout
        CreateSortingCenterCandidateV1(
            ShowcaseVenue venue)
    {
        MapTrafficLayout baseline =
            CreateSortingCenterCandidate(venue);
        return new MapTrafficLayout(
            baseline.Map,
            baseline.Lanes.Select(lane =>
                new FixedTrafficLane(
                    SwapDirectionName(lane.LaneId),
                    lane.Axis,
                    lane.Coordinate,
                    lane.Minimum,
                    lane.Maximum,
                    -lane.Direction)),
            baseline.Crossings.Select(crossing =>
                new TrafficCrossingResource(
                    SwapDirectionName(
                        crossing.CrossingId),
                    crossing.Cells,
                    crossing.Capacity)));
    }

    /// <summary>
    /// v2 根据 v0/v1 的逆转向量把上下横道拆成两个独立闭环：
    /// 左主干向南、右主干向北；每条横道从靠近主干的下游侧向东，
    /// 从回程侧向西。交叉资源只包围各闭环的新入口和出口。
    /// </summary>
    public static MapTrafficLayout
        CreateSortingCenterCandidateV2(
            ShowcaseVenue venue)
    {
        ArgumentNullException.ThrowIfNull(venue);
        if (!IsSortingCenterFamily(venue))
        {
            throw new ArgumentException(
                "分叉环路固定候选只适用于分拣中心地图族。",
                nameof(venue));
        }

        return new MapTrafficLayout(
            venue.Map,
            new[]
            {
                Lane(
                    "trunk-south-2",
                    FixedTrafficLaneAxis.Column,
                    2,
                    2,
                    28,
                    1),
                Lane(
                    "trunk-south-3",
                    FixedTrafficLaneAxis.Column,
                    3,
                    2,
                    28,
                    1),
                Lane(
                    "trunk-north-4",
                    FixedTrafficLaneAxis.Column,
                    4,
                    2,
                    28,
                    -1),
                Lane(
                    "trunk-north-5",
                    FixedTrafficLaneAxis.Column,
                    5,
                    2,
                    28,
                    -1),
                Lane(
                    "upper-west-6",
                    FixedTrafficLaneAxis.Row,
                    6,
                    2,
                    27,
                    -1),
                Lane(
                    "upper-west-7",
                    FixedTrafficLaneAxis.Row,
                    7,
                    2,
                    27,
                    -1),
                Lane(
                    "upper-east-8",
                    FixedTrafficLaneAxis.Row,
                    8,
                    2,
                    27,
                    1),
                Lane(
                    "upper-east-9",
                    FixedTrafficLaneAxis.Row,
                    9,
                    2,
                    27,
                    1),
                Lane(
                    "lower-east-20",
                    FixedTrafficLaneAxis.Row,
                    20,
                    2,
                    27,
                    1),
                Lane(
                    "lower-east-21",
                    FixedTrafficLaneAxis.Row,
                    21,
                    2,
                    27,
                    1),
                Lane(
                    "lower-west-22",
                    FixedTrafficLaneAxis.Row,
                    22,
                    2,
                    27,
                    -1),
                Lane(
                    "lower-west-23",
                    FixedTrafficLaneAxis.Row,
                    23,
                    2,
                    27,
                    -1),
            },
            new[]
            {
                Crossing(
                    "upper-entry-8-9-2-3",
                    rows: new[] { 8, 9 },
                    columns: new[] { 2, 3 }),
                Crossing(
                    "upper-exit-6-7-4-5",
                    rows: new[] { 6, 7 },
                    columns: new[] { 4, 5 }),
                Crossing(
                    "lower-entry-20-21-2-3",
                    rows: new[] { 20, 21 },
                    columns: new[] { 2, 3 }),
                Crossing(
                    "lower-exit-22-23-4-5",
                    rows: new[] { 22, 23 },
                    columns: new[] { 4, 5 }),
            });
    }

    private static bool IsSortingCenterFamily(
        ShowcaseVenue venue) =>
        string.Equals(
            venue.MapFamilyId,
            ShowcaseVenue.Default.MapFamilyId,
            StringComparison.Ordinal)
        || string.Equals(
            venue.Id,
            ShowcaseVenue.Default.Id,
            StringComparison.Ordinal);

    /// <summary>
    /// v3 只保留 v2 中实际形成稳定闭环的方向：上区取消东向硬约束，
    /// 避免只向上却需要向西驶出的车在回程横道被拦截；交叉容量取资源
    /// 全部格数，先隔离方向约束本身的效果。
    /// </summary>
    public static MapTrafficLayout
        CreateSortingCenterCandidateV3(
            ShowcaseVenue venue)
    {
        MapTrafficLayout baseline =
            CreateSortingCenterCandidateV2(venue);
        return new MapTrafficLayout(
            baseline.Map,
            baseline.Lanes
                .Where(lane =>
                    !lane.LaneId.StartsWith(
                        "upper-east-",
                        StringComparison.Ordinal))
                .Select(lane => new FixedTrafficLane(
                    lane.LaneId,
                    lane.Axis,
                    lane.Coordinate,
                    lane.Minimum,
                    lane.Maximum,
                    lane.Direction)),
            baseline.Crossings.Select(crossing =>
                new TrafficCrossingResource(
                    crossing.CrossingId,
                    crossing.Cells,
                    crossing.Cells.Count)));
    }

    /// <summary>
    /// v4 移除没有逆反样本的下区方向约束，保留主干方向和上区西向回程，
    /// 检验下区绕行是否造成完成数回退。
    /// </summary>
    public static MapTrafficLayout
        CreateSortingCenterCandidateV4(
            ShowcaseVenue venue)
    {
        MapTrafficLayout baseline =
            CreateSortingCenterCandidateV3(venue);
        return new MapTrafficLayout(
            baseline.Map,
            baseline.Lanes
                .Where(lane =>
                    !lane.LaneId.StartsWith(
                        "lower-",
                        StringComparison.Ordinal))
                .Select(lane => new FixedTrafficLane(
                    lane.LaneId,
                    lane.Axis,
                    lane.Coordinate,
                    lane.Minimum,
                    lane.Maximum,
                    lane.Direction)),
            baseline.Crossings);
    }

    /// <summary>
    /// 用户确认的交叉单向语义：索引2是上料区第一列，保持双向；
    /// 从索引3开始向下、向上逐列交替，即索引6向上。
    /// 横向通道保持双向自由通行，避免把纵向列规则误写成整条横带方向。
    /// </summary>
    public static MapTrafficLayout
        CreateSortingCenterColumnAlternatingV5(
            ShowcaseVenue venue,
            int maxVehicles = int.MaxValue,
            int clearAheadCells = 1)
    {
        ArgumentNullException.ThrowIfNull(venue);
        if (!IsSortingCenterFamily(venue))
        {
            throw new ArgumentException(
                "列交替固定车道只适用于分拣中心地图族。",
                nameof(venue));
        }

        return CreateSortingCenterColumnAlternatingV5(
            venue.Map,
            maxVehicles,
            clearAheadCells);
    }

    /// <summary>
    /// 按给定分拣中心通行几何重新生成列交替布局。
    /// </summary>
    /// <remarks>
    /// 用于地图草稿：只有来源布局与旧几何上的 v5 完全一致时，调用方才应使用
    /// 新几何上的结果替换它；人工方向布局必须保留，不能被这里静默覆盖。
    /// </remarks>
    public static MapTrafficLayout
        CreateSortingCenterColumnAlternatingV5(
            GridMap map,
            int maxVehicles = int.MaxValue,
            int clearAheadCells = 1)
    {
        ArgumentNullException.ThrowIfNull(map);

        return new MapTrafficLayout(
            map,
            AlternatingColumnLanes(
                map,
                firstColumn: 3,
                maxVehicles,
                clearAheadCells),
            Array.Empty<TrafficCrossingResource>());
    }

    /// <summary>
    /// 分拣中心宽主干修订候选：只有索引1保持双向，索引2起逐列交替。
    /// </summary>
    /// <remarks>
    /// v5 的实验语义是索引2保持双向；本候选把索引2设为向上，
    /// 因而沿用 v5 作为自动预设，只有显式声明本布局的地图版本使用它。
    /// </remarks>
    public static MapTrafficLayout
        CreateSortingCenterColumnAlternatingV6(
            ShowcaseVenue venue,
            int maxVehicles = int.MaxValue,
            int clearAheadCells = 1)
    {
        ArgumentNullException.ThrowIfNull(venue);
        if (!IsSortingCenterFamily(venue))
        {
            throw new ArgumentException(
                "列交替固定车道只适用于分拣中心地图族。",
                nameof(venue));
        }

        return CreateSortingCenterColumnAlternatingV6(
            venue.Map,
            maxVehicles,
            clearAheadCells);
    }

    public static MapTrafficLayout
        CreateSortingCenterColumnAlternatingV6(
            GridMap map,
            int maxVehicles = int.MaxValue,
            int clearAheadCells = 1)
    {
        ArgumentNullException.ThrowIfNull(map);

        return new MapTrafficLayout(
            map,
            AlternatingColumnLanes(
                map,
                firstColumn: 2,
                maxVehicles,
                clearAheadCells),
            Array.Empty<TrafficCrossingResource>());
    }

    private static IEnumerable<FixedTrafficLane>
        AlternatingColumnLanes(
            GridMap map,
            int firstColumn,
            int maxVehicles,
            int clearAheadCells)
    {
        for (int column = firstColumn;
             column < map.Columns;
             column++)
        {
            int direction = column % 2 == 1 ? 1 : -1;
            int start = -1;
            for (int row = 0; row <= map.Rows; row++)
            {
                bool walkable = row < map.Rows
                    && map.IsWalkable(row, column);
                if (walkable)
                {
                    if (start < 0)
                    {
                        start = row;
                    }
                    continue;
                }
                if (start >= 0 && row - start >= 2)
                {
                    yield return new FixedTrafficLane(
                        $"column-{column}-{start}-{row - 1}",
                        FixedTrafficLaneAxis.Column,
                        column,
                        start,
                        row - 1,
                        direction,
                        maxVehicles,
                        clearAheadCells);
                }
                start = -1;
            }
        }
    }

    private static FixedTrafficLane Lane(
        string id,
        FixedTrafficLaneAxis axis,
        int coordinate,
        int minimum,
        int maximum,
        int direction,
        int? maxVehicles = null,
        int clearAheadCells = 1) =>
        new(
            id,
            axis,
            coordinate,
            minimum,
            maximum,
            direction,
            maxVehicles,
            clearAheadCells);

    private static TrafficCrossingResource Crossing(
        string id,
        IReadOnlyList<int> rows,
        IReadOnlyList<int> columns) =>
        new(
            id,
            rows.SelectMany(row =>
                columns.Select(column =>
                    new GridPosition(row, column))),
            capacity: 2);

    private static string SwapDirectionName(string id)
    {
        string swapped = id
            .Replace(
                "north",
                "__reversed_south__",
                StringComparison.Ordinal)
            .Replace(
                "south",
                "north",
                StringComparison.Ordinal)
            .Replace(
                "__reversed_south__",
                "south",
                StringComparison.Ordinal);
        return swapped
            .Replace(
                "east",
                "__reversed_west__",
                StringComparison.Ordinal)
            .Replace(
                "west",
                "east",
                StringComparison.Ordinal)
            .Replace(
                "__reversed_west__",
                "west",
                StringComparison.Ordinal);
    }

    /// <summary>
    /// 仓库 A 的顺时针外围闭环候选。上料服务格位于左右边界，
    /// 格口服务格位于上下边界，与闭环四条单向边自然对齐。
    /// </summary>
    public static MapTrafficLayout CreateWarehouseARingCandidate(
        ShowcaseVenue venue)
    {
        ArgumentNullException.ThrowIfNull(venue);
        if (!string.Equals(
                venue.Id,
                "warehouse-a",
                StringComparison.Ordinal))
        {
            throw new ArgumentException(
                "环形固定车道候选只用于仓库 A。",
                nameof(venue));
        }

        return new MapTrafficLayout(
            venue.Map,
            new[]
            {
                Lane(
                    "ring-top-east",
                    FixedTrafficLaneAxis.Row,
                    6,
                    1,
                    28,
                    1),
                Lane(
                    "ring-right-south",
                    FixedTrafficLaneAxis.Column,
                    28,
                    6,
                    23,
                    1),
                Lane(
                    "ring-bottom-west",
                    FixedTrafficLaneAxis.Row,
                    23,
                    1,
                    28,
                    -1),
                Lane(
                    "ring-left-north",
                    FixedTrafficLaneAxis.Column,
                    1,
                    6,
                    23,
                    -1),
            },
            new[]
            {
                Crossing(
                    "ring-north-west",
                    rows: new[] { 6, 7 },
                    columns: new[] { 1, 2 }),
                Crossing(
                    "ring-north-east",
                    rows: new[] { 6, 7 },
                    columns: new[] { 27, 28 }),
                Crossing(
                    "ring-south-west",
                    rows: new[] { 22, 23 },
                    columns: new[] { 1, 2 }),
                Crossing(
                    "ring-south-east",
                    rows: new[] { 22, 23 },
                    columns: new[] { 27, 28 }),
            });
    }

    /// <summary>
    /// 仓库 B 在内缩外围通道上的顺时针固定环。货架岛保持在环内，
    /// 左右上料和上下格口服务格位于环边，避免为固定车道重画货架。
    /// </summary>
    public static MapTrafficLayout CreateWarehouseBRingCandidate(
        ShowcaseVenue venue)
    {
        ArgumentNullException.ThrowIfNull(venue);
        if (!string.Equals(
                venue.Id,
                "warehouse-b",
                StringComparison.Ordinal))
        {
            throw new ArgumentException(
                "内缩环形固定车道候选只用于仓库 B。",
                nameof(venue));
        }

        return new MapTrafficLayout(
            venue.Map,
            new[]
            {
                Lane(
                    "ring-top-east",
                    FixedTrafficLaneAxis.Row,
                    1,
                    1,
                    28,
                    1),
                Lane(
                    "ring-right-south",
                    FixedTrafficLaneAxis.Column,
                    28,
                    1,
                    28,
                    1),
                Lane(
                    "ring-bottom-west",
                    FixedTrafficLaneAxis.Row,
                    28,
                    1,
                    28,
                    -1),
                Lane(
                    "ring-left-north",
                    FixedTrafficLaneAxis.Column,
                    1,
                    1,
                    28,
                    -1),
            },
            new[]
            {
                Crossing(
                    "ring-north-west",
                    rows: new[] { 1, 2 },
                    columns: new[] { 1, 2 }),
                Crossing(
                    "ring-north-east",
                    rows: new[] { 1, 2 },
                    columns: new[] { 27, 28 }),
                Crossing(
                    "ring-south-west",
                    rows: new[] { 27, 28 },
                    columns: new[] { 1, 2 }),
                Crossing(
                    "ring-south-east",
                    rows: new[] { 27, 28 },
                    columns: new[] { 27, 28 }),
            });
    }
}
