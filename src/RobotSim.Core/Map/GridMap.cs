namespace RobotSim.Core.Map;

/// <summary>
/// 网格地图的基础几何模型：行列数量、单格物理尺寸，以及网格坐标与世界坐标的互转。
/// 不包含障碍物、机器人等运行期状态。
/// </summary>
public sealed class GridMap
{
    public GridMap(int rows, int columns, double cellSizeMeters)
    {
        if (rows <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(rows), rows, "行数必须是正整数。");
        }

        if (columns <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(columns), columns, "列数必须是正整数。");
        }

        if (!(cellSizeMeters > 0.0) || double.IsInfinity(cellSizeMeters))
        {
            throw new ArgumentOutOfRangeException(nameof(cellSizeMeters), cellSizeMeters, "单格物理尺寸必须是有限正数。");
        }

        Rows = rows;
        Columns = columns;
        CellSizeMeters = cellSizeMeters;
    }

    public int Rows { get; }

    public int Columns { get; }

    public double CellSizeMeters { get; }

    /// <summary>地图物理宽度，单位米。</summary>
    public double WidthMeters => Columns * CellSizeMeters;

    /// <summary>地图物理高度，单位米。</summary>
    public double HeightMeters => Rows * CellSizeMeters;

    public bool IsWithinBounds(int row, int column) =>
        row >= 0 && row < Rows && column >= 0 && column < Columns;

    public bool IsWithinBounds(GridPosition cell) => IsWithinBounds(cell.Row, cell.Column);

    /// <summary>返回指定网格中心的世界坐标。</summary>
    public WorldPosition GetCellCenter(GridPosition cell)
    {
        if (!IsWithinBounds(cell))
        {
            throw new ArgumentOutOfRangeException(
                nameof(cell),
                cell,
                $"网格坐标 {cell} 超出地图范围（{Rows} 行 × {Columns} 列）。");
        }

        return new WorldPosition(
            (cell.Column + 0.5) * CellSizeMeters,
            (cell.Row + 0.5) * CellSizeMeters);
    }

    /// <summary>
    /// 把世界坐标换算为网格坐标。坐标落在地图之外时返回 false，
    /// 并按设计方案 4.1 节要求不做边缘钳制，以免鼠标点到地图外时误选边缘格。
    /// </summary>
    public bool TryGetCell(WorldPosition world, out GridPosition cell)
    {
        int column = (int)Math.Floor(world.XMeters / CellSizeMeters);
        int row = (int)Math.Floor(world.YMeters / CellSizeMeters);

        if (!IsWithinBounds(row, column))
        {
            cell = default;
            return false;
        }

        cell = new GridPosition(row, column);
        return true;
    }
}
