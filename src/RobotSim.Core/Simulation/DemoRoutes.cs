using RobotSim.Core.Map;

namespace RobotSim.Core.Simulation;

/// <summary>
/// 内置演示路线。课题 2 的验收要求「机器人沿预设测试路线移动」，
/// 这里提供可直接用、且明确在地图范围内的固定路线，避免在窗体里手写坐标。
/// </summary>
public static class DemoRoutes
{
    /// <summary>
    /// 以 <paramref name="start"/> 为起点的「先接近、后绕行」演示路线。
    /// </summary>
    /// <remarks>
    /// 路线必须以起点开头：<see cref="Robots.Robot.StartRoute"/> 要求整条路线四邻接，
    /// 若直接把矩形环线交给它，机器人当前位置到环线首格之间会缺一段腿，导致路线被拒绝。
    /// 因此这里先生成「横移到左边界、再纵移到上边界」的接近段，再顺时针绕矩形一圈。
    ///
    /// 行数不足时自动缩小尺寸，保证任何合法起点都能得到可执行路线。
    /// </remarks>
    public static IReadOnlyList<GridPosition> CreateRectangleLoop(
        GridMap map,
        GridPosition start,
        int halfWidth = 3,
        int halfHeight = 2)
    {
        ArgumentNullException.ThrowIfNull(map);
        if (!map.IsWithinBounds(start))
        {
            throw new ArgumentOutOfRangeException(nameof(start), start, "起点超出地图范围。");
        }

        if (halfWidth < 1 || halfHeight < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(halfWidth), halfWidth, "半宽与半高都必须至少为 1。");
        }

        // 收缩到地图边界内，避免为了演示而越界。
        int size = Math.Min(halfWidth, Math.Min(halfHeight, 10));
        int left = Math.Max(start.Column - size, 0);
        int right = Math.Min(start.Column + size, map.Columns - 1);
        int top = Math.Max(start.Row - size, 0);
        int bottom = Math.Min(start.Row + size, map.Rows - 1);

        var cells = new List<GridPosition> { start };

        // 接近段：先横移到左边界所在列，再纵移到上边界。两步都是单轴移动，天然四邻接。
        for (int column = start.Column - 1; column >= left; column--)
        {
            cells.Add(new GridPosition(start.Row, column));
        }

        for (int row = start.Row - 1; row >= top; row--)
        {
            cells.Add(new GridPosition(row, left));
        }

        // 绕行段：从 (top, left) 出发顺时针一圈。起点 (top, left) 已在接近段末尾加入。
        for (int column = left + 1; column <= right; column++)
        {
            cells.Add(new GridPosition(top, column));
        }

        for (int row = top + 1; row <= bottom; row++)
        {
            cells.Add(new GridPosition(row, right));
        }

        for (int column = right - 1; column >= left; column--)
        {
            cells.Add(new GridPosition(bottom, column));
        }

        for (int row = bottom - 1; row > top; row--)
        {
            cells.Add(new GridPosition(row, left));
        }

        return cells;
    }
}
