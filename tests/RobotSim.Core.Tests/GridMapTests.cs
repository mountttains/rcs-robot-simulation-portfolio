using RobotSim.Core.Map;

namespace RobotSim.Core.Tests;

/// <summary>GridMap 的坐标换算与边界行为测试（对应设计方案 4.1 节约定）。</summary>
public sealed class GridMapTests
{
    private static GridMap CreateDefaultMap() =>
        new(GridMapDefaults.Rows, GridMapDefaults.Columns, GridMapDefaults.CellSizeMeters);

    [Theory]
    [InlineData(0, 30, 0.55)]
    [InlineData(30, 0, 0.55)]
    [InlineData(30, 30, 0.0)]
    [InlineData(30, 30, -0.55)]
    [InlineData(-1, 30, 0.55)]
    public void Constructor_RejectsNonPositiveDimensions(int rows, int columns, double cellSize)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new GridMap(rows, columns, cellSize));
    }

    [Fact]
    public void Defaults_AreThirtyByThirtyAtZeroPointFiveFiveMeters()
    {
        GridMap map = CreateDefaultMap();

        Assert.Equal(30, map.Rows);
        Assert.Equal(30, map.Columns);
        Assert.Equal(0.55, map.CellSizeMeters, 12);
        Assert.Equal(16.5, map.WidthMeters, 12);
        Assert.Equal(16.5, map.HeightMeters, 12);
    }

    [Fact]
    public void GetCellCenter_ReturnsGeometricCenter()
    {
        GridMap map = CreateDefaultMap();

        // (0,0) 的中心是 (0.275, 0.275)；(行 1, 列 2) 的中心是 (列+0.5, 行+0.5) * 0.55。
        WorldPosition first = map.GetCellCenter(new GridPosition(0, 0));
        Assert.Equal(0.275, first.XMeters, 12);
        Assert.Equal(0.275, first.YMeters, 12);

        WorldPosition offset = map.GetCellCenter(new GridPosition(1, 2));
        Assert.Equal((2 + 0.5) * 0.55, offset.XMeters, 12);
        Assert.Equal((1 + 0.5) * 0.55, offset.YMeters, 12);
    }

    [Fact]
    public void GetCellCenter_ThrowsWhenCellOutsideMap()
    {
        GridMap map = CreateDefaultMap();

        Assert.Throws<ArgumentOutOfRangeException>(() => map.GetCellCenter(new GridPosition(30, 0)));
        Assert.Throws<ArgumentOutOfRangeException>(() => map.GetCellCenter(new GridPosition(0, 30)));
        Assert.Throws<ArgumentOutOfRangeException>(() => map.GetCellCenter(new GridPosition(-1, 0)));
    }

    [Fact]
    public void TryGetCell_RoundTripsEveryCellCenter()
    {
        GridMap map = CreateDefaultMap();

        for (int row = 0; row < map.Rows; row++)
        {
            for (int column = 0; column < map.Columns; column++)
            {
                var expected = new GridPosition(row, column);
                WorldPosition center = map.GetCellCenter(expected);

                Assert.True(map.TryGetCell(center, out GridPosition actual));
                Assert.Equal(expected, actual);
            }
        }
    }

    [Theory]
    [InlineData(-0.001, 1.0)]    // 左边界之外
    [InlineData(1.0, -0.001)]    // 上边界之外
    [InlineData(16.6, 1.0)]      // 右边界之外
    [InlineData(1.0, 16.6)]      // 下边界之外
    [InlineData(100.0, 100.0)]   // 远在地图之外
    public void TryGetCell_RejectsOutOfBoundsWithoutClamping(double x, double y)
    {
        GridMap map = CreateDefaultMap();

        Assert.False(map.TryGetCell(new WorldPosition(x, y), out GridPosition cell));
        Assert.Equal(default, cell);
    }

    [Fact]
    public void TryGetCell_AtFarEdgeFollowsFloatingPointFloorWithoutClamping()
    {
        GridMap map = CreateDefaultMap();

        // 地图世界范围是半开区间 [0, 30 * 0.55)。0.55 无法用二进制精确表示，
        // 16.5 / 0.55 在双精度下为 29.999999999999996，向下取整得到最后一列 29。
        // 这是浮点取整语义，而非“越界钳制”：真正的越界值仍被拒绝（见紧邻的断言）。
        Assert.True(map.TryGetCell(new WorldPosition(16.5, 1.0), out GridPosition cell));
        Assert.Equal(new GridPosition(1, 29), cell);

        Assert.False(map.TryGetCell(new WorldPosition(16.5 + 1e-9, 1.0), out _));
    }

    [Fact]
    public void TryGetCell_AcceptsJustInsideTheFarEdges()
    {
        GridMap map = CreateDefaultMap();

        // 右下角最后一个格子内部的一点：col=29, row=29。
        Assert.True(map.TryGetCell(new WorldPosition(16.499, 16.499), out GridPosition cell));
        Assert.Equal(new GridPosition(29, 29), cell);
    }

    [Fact]
    public void IsWithinBounds_MatchesInclusiveExclusiveRange()
    {
        GridMap map = CreateDefaultMap();

        Assert.True(map.IsWithinBounds(0, 0));
        Assert.True(map.IsWithinBounds(29, 29));
        Assert.False(map.IsWithinBounds(30, 0));
        Assert.False(map.IsWithinBounds(0, 30));
        Assert.False(map.IsWithinBounds(-1, 0));
    }
}
