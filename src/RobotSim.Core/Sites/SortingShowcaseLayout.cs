using RobotSim.Core.Map;

namespace RobotSim.Core.Sites;

/// <summary>
/// 示例分拣场地：一组自定的上货格、卸货格口与充电位，用于演示与验收。
/// </summary>
/// <remarks>
/// <para>
/// 布局按设计方案 5.1 节的站点层设计：**两侧上货、中部卸货**，
/// 这样机器人的行驶路线会自然交叉，才能看出交通管控是否起作用。
/// 若站点都排成一列，机器人各走各的，调度算法好坏完全体现不出来。
/// </para>
/// <para>
/// 所有站点都落在空旷网格上，不与障碍冲突。
/// 默认地图中部第 15 行有一道带缺口的墙，因此上货区与卸货区分居墙两侧，
/// 机器人必须穿过缺口——这是天然的瓶颈，正好用来观察路口预约行为。
/// </para>
/// </remarks>
public static class SortingShowcaseLayout
{
    /// <summary>上货区行号。在墙的上侧（行号小于 15）。</summary>
    private const int PickupRow = 6;

    /// <summary>卸货区行号。在墙的下侧（行号大于 15）。</summary>
    private const int DropRow = 24;

    /// <summary>各站点的列位置。分散排布以制造交叉路线。</summary>
    private static readonly int[] Columns = { 6, 12, 18, 24 };

    /// <summary>
    /// 分散充电位的格坐标（不含 C1）。
    /// </summary>
    /// <remarks>
    /// 全部放在卸货行下方三行：任务完成后机器人只需短距离回流，
    /// 且按列分散到 4 / 15 / 27，四台车各停各位，不会挤在同一个格口排队。
    /// 若只留 C1 一个充电位，「最近充电位」等于「全部回同一格」，
    /// 回流耗时随车数线性膨胀——这正是 Returning 要解决的问题。
    /// </remarks>
    private static readonly GridPosition[] SpareChargingCells =
    {
        new(DropRow + 3, 4),
        new(DropRow + 3, 15),
        new(DropRow + 3, 27),
    };

    /// <summary>
    /// 构造示例站点表。
    /// </summary>
    /// <param name="pickupDwellSeconds">上货停留时长，单位秒。</param>
    /// <param name="dropDwellSeconds">卸货停留时长，单位秒。评审口径为 2 秒。</param>
    public static StationMap Create(
        double pickupDwellSeconds = Station.DefaultPickupDwellSeconds,
        double dropDwellSeconds = Station.DefaultDropDwellSeconds)
    {
        var stations = new List<Station>();

        for (int i = 0; i < Columns.Length; i++)
        {
            int column = Columns[i];

            stations.Add(Station.Create(
                $"P{i + 1}",
                StationKind.Pickup,
                new GridPosition(PickupRow, column),
                pickupDwellSeconds));

            // 卸货格口列位置错开一位，让路线斜向交叉而不是平行。
            stations.Add(Station.Create(
                $"D{i + 1}",
                StationKind.Drop,
                new GridPosition(DropRow, (column + 3) % GridMapDefaults.Columns),
                dropDwellSeconds));
        }

        // 充电位放角落，本期不建模电量，仅作位置占位。
        // C1 的坐标被示例地图与已有测试钉住，只能追加不能挪动。
        stations.Add(Station.Create("C1", StationKind.Charging, new GridPosition(2, 2)));

        for (int i = 0; i < SpareChargingCells.Length; i++)
        {
            stations.Add(Station.Create($"C{i + 2}", StationKind.Charging, SpareChargingCells[i]));
        }

        return new StationMap(stations);
    }

    /// <summary>
    /// 示例场地的固定待命格：全部充电位所在格。
    /// </summary>
    /// <remarks>
    /// 单独提供而不是让调用方自己从站点表里筛，是为了让「待命格就是这些充电位」
    /// 这件事只有一处定义。传给 <c>DispatchOptions.StandbyCells</c> 即可启用。
    /// </remarks>
    public static IReadOnlyList<GridPosition> CreateStandbyCells() =>
        Create()
            .GetByKind(StationKind.Charging)
            .Select(s => s.Cell)
            .ToArray();

    /// <summary>
    /// 校验示例布局与给定地图相容。返回问题清单，空表示相容。
    /// </summary>
    /// <remarks>
    /// 示例布局是硬编码的，换一张小地图就可能越界或压在障碍上。
    /// 提供这个方法让调用方能在启动时自检，而不是等运行到一半才发现站点不可达。
    /// </remarks>
    public static IReadOnlyList<string> Validate(GridMap map, StationMap stations)
    {
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(stations);

        return stations.Validate(map);
    }
}
