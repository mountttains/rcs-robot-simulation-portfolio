namespace RobotSim.Core.Map;

/// <summary>
/// 网格地图的基础几何模型：行列数量、单格物理尺寸，以及网格坐标与世界坐标的互转。
/// 不包含障碍物、机器人等运行期状态。
/// </summary>
public sealed class GridMap
{
    public GridMap(int rows, int columns, double cellSizeMeters)
        : this(rows, columns, cellSizeMeters, Array.Empty<GridPosition>())
    {
    }

    /// <summary>构造地图并一次性指定障碍格。</summary>
    /// <param name="obstacles">障碍格。重复项自动去重；任一格越界即抛异常。</param>
    public GridMap(int rows, int columns, double cellSizeMeters, IEnumerable<GridPosition> obstacles)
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

        if (!double.IsFinite(columns * cellSizeMeters) ||
            !double.IsFinite(rows * cellSizeMeters))
        {
            throw new ArgumentOutOfRangeException(
                nameof(cellSizeMeters),
                cellSizeMeters,
                "地图物理宽高必须是有限正数。");
        }

        ArgumentNullException.ThrowIfNull(obstacles);

        Rows = rows;
        Columns = columns;
        CellSizeMeters = cellSizeMeters;

        // 构造期就校验越界，不让「障碍在地图外」这种数据活到运行期。
        // 否则寻路会把它当作永远无法进入的格子，表现为莫名其妙的不可达。
        _obstacles = new HashSet<GridPosition>();
        foreach (GridPosition obstacle in obstacles)
        {
            if (obstacle.Row < 0 || obstacle.Row >= rows || obstacle.Column < 0 || obstacle.Column >= columns)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(obstacles),
                    obstacle,
                    $"障碍格 {obstacle} 超出地图范围（{rows} 行 × {columns} 列）。");
            }

            _obstacles.Add(obstacle);
        }

        _obstaclesView = Array.AsReadOnly(_obstacles.ToArray());
    }

    public int Rows { get; }

    public int Columns { get; }

    public double CellSizeMeters { get; }

    /// <summary>障碍格集合。构造后不可增删，保证寻路与渲染读到的是同一份事实。</summary>
    /// <remarks>
    /// 用 <see cref="HashSet{T}"/> 而不是二维布尔数组：障碍通常只占地图的少部分，
    /// 稀疏存储让「地图绝大多数格可通行」时判断成本与内存都更低，
    /// 也让 <c>Blocked[,]</c> 那种「行列转置写反了也照样跑」的错误无法发生。
    /// </remarks>
    private readonly HashSet<GridPosition> _obstacles;
    private readonly IReadOnlyCollection<GridPosition> _obstaclesView;

    /// <summary>障碍格数量。</summary>
    public int ObstacleCount => _obstacles.Count;

    /// <summary>全部障碍格。返回只读视图，避免调用方改到内部集合。</summary>
    public IReadOnlyCollection<GridPosition> Obstacles => _obstaclesView;

    /// <summary>
    /// 综合判断某格能否通行：在界内且不是障碍。
    /// 寻路、前进、点击校验都必须走这一个入口，避免各自写一套判断而分叉。
    /// </summary>
    public bool IsWalkable(int row, int column) =>
        IsWithinBounds(row, column) && !_obstacles.Contains(new GridPosition(row, column));

    public bool IsWalkable(GridPosition cell) => IsWalkable(cell.Row, cell.Column);

    /// <summary>是否为障碍格。越界返回 false，越界判断请用 <see cref="IsWithinBounds(GridPosition)"/>。</summary>
    public bool IsObstacle(GridPosition cell) => _obstacles.Contains(cell);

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
        if (!double.IsFinite(world.XMeters) ||
            !double.IsFinite(world.YMeters) ||
            world.XMeters < 0.0 ||
            world.YMeters < 0.0 ||
            world.XMeters >= WidthMeters ||
            world.YMeters >= HeightMeters)
        {
            cell = default;
            return false;
        }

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
