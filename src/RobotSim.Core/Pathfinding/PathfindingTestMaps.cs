using RobotSim.Core.Map;

namespace RobotSim.Core.Pathfinding;

/// <summary>
/// 课题 5 验证实验用的三张固定地图。
/// </summary>
/// <remarks>
/// 设计文档 6.4 节要求用固定地图跑对比实验，以保证结果可复现、可回归。
/// 三张图分别覆盖三类搜索形态：
/// <list type="bullet">
///   <item>空旷：无障碍，A* 的启发引导最直接，是最优情况的上界。</item>
///   <item>中央墙体带缺口：必须绕行再穿缺口，考察启发函数遇障碍时的绕路能力。</item>
///   <item>狭窄通道：只有一条通路，两种算法都只能逐个展开，是最差情况的下界。</item>
/// </list>
/// 三张图都用 30×30、单格 0.55 m，与运行期地图参数一致，
/// 这样实验中的扩展节点数对实际界面上的点击规划也有参考意义。
/// </remarks>
public static class PathfindingTestMaps
{
    /// <summary>测试地图的行数，与 <see cref="GridMapDefaults"/> 保持一致。</summary>
    public const int Rows = 30;

    /// <summary>测试地图的列数。</summary>
    public const int Columns = 30;

    /// <summary>测试地图的单格物理尺寸（米）。</summary>
    public const double CellSizeMeters = 0.55;

    /// <summary>空旷地图：只有边界，没有内部障碍。</summary>
    public static GridMap CreateEmpty() =>
        new(Rows, Columns, CellSizeMeters);

    /// <summary>
    /// 中央墙体带缺口：第 15 行铺满整行，仅在第 9 列留一个缺口。
    /// 起终点分居墙两侧时，必须绕到缺口才能通过。
    /// </summary>
    public static GridMap CreateWallWithGap()
    {
        const int wallRow = 15;
        const int gapColumn = 9;

        var obstacles = new List<GridPosition>(Columns - 1);
        for (int column = 0; column < Columns; column++)
        {
            if (column == gapColumn)
            {
                continue;
            }

            obstacles.Add(new GridPosition(wallRow, column));
        }

        return new GridMap(Rows, Columns, CellSizeMeters, obstacles);
    }

    /// <summary>
    /// 狭窄通道：两道竖墙把地图切成三块，每道墙只留一个开口，
    /// 且两个开口分别在上下两端，形成一条必须往返穿行的长通道。
    /// </summary>
    public static GridMap CreateNarrowCorridor()
    {
        const int firstWallColumn = 10;
        const int secondWallColumn = 20;
        const int firstGapRow = 2;
        const int secondGapRow = Rows - 3;

        var obstacles = new List<GridPosition>();

        for (int row = 0; row < Rows; row++)
        {
            if (row != firstGapRow)
            {
                obstacles.Add(new GridPosition(row, firstWallColumn));
            }

            if (row != secondGapRow)
            {
                obstacles.Add(new GridPosition(row, secondWallColumn));
            }
        }

        return new GridMap(Rows, Columns, CellSizeMeters, obstacles);
    }

    /// <summary>
    /// 三张地图连同各自的起终点。起终点都选在障碍之外，且保证可达，
    /// 使对比实验测的是搜索效率而不是失败分支。
    /// </summary>
    public static IReadOnlyList<(string Name, GridMap Map, GridPosition Start, GridPosition Goal)> CreateAll() =>
        new (string, GridMap, GridPosition, GridPosition)[]
        {
            ("空旷", CreateEmpty(), new GridPosition(2, 2), new GridPosition(Rows - 3, Columns - 3)),
            ("中央墙体带缺口", CreateWallWithGap(), new GridPosition(3, 3), new GridPosition(Rows - 4, Columns - 4)),
            ("狭窄通道", CreateNarrowCorridor(), new GridPosition(2, 2), new GridPosition(Rows - 3, Columns - 3)),
        };

    /// <summary>
    /// 无障碍时两格间的最短路径长度（曼哈顿距离）。
    /// 测试用它作为「理论下界」与规划结果比对：规划代价不可能小于它。
    /// </summary>
    public static int RowAndColumnDistance(GridPosition from, GridPosition to) =>
        Math.Abs(from.Row - to.Row) + Math.Abs(from.Column - to.Column);
}
