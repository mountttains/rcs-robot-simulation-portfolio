using RobotSim.Core.Map;
using RobotSim.Core.Persistence;
using RobotSim.Core.Sites;

namespace RobotSim.Core.Tests;

/// <summary>
/// 站点表测试：类型、标识唯一性、格唯一性、与地图的相容性。
/// </summary>
public class StationMapTests
{
    private static GridMap CreateMap() => new(30, 30, 0.55, new[] { new GridPosition(15, 15) });

    [Fact]
    public void Create_UsesDefaultDwellByKind()
    {
        Assert.Equal(
            Station.DefaultPickupDwellSeconds,
            Station.Create("P1", StationKind.Pickup, new GridPosition(1, 1)).DwellSeconds);

        Assert.Equal(
            Station.DefaultDropDwellSeconds,
            Station.Create("D1", StationKind.Drop, new GridPosition(2, 2)).DwellSeconds);

        // 充电位与等待区不涉及停留。
        Assert.Equal(0.0, Station.Create("C1", StationKind.Charging, new GridPosition(3, 3)).DwellSeconds);
    }

    [Fact]
    public void Create_ExplicitDwellOverridesDefault()
    {
        Station station = Station.Create("D1", StationKind.Drop, new GridPosition(2, 2), 5.5);

        Assert.Equal(5.5, station.DwellSeconds);
    }

    [Theory]
    [InlineData(-0.1)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void Create_RejectsInvalidDwell(double dwell)
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => Station.Create("D1", StationKind.Drop, new GridPosition(2, 2), dwell));
    }

    [Fact]
    public void StationMap_RejectsDuplicateId()
    {
        var stations = new[]
        {
            Station.Create("S1", StationKind.Pickup, new GridPosition(1, 1)),
            Station.Create("S1", StationKind.Drop, new GridPosition(2, 2)),
        };

        Assert.Throws<ArgumentException>(() => new StationMap(stations));
    }

    [Fact]
    public void StationMap_RejectsDuplicateCell()
    {
        // 同一格挂两个站点会让「到达后执行哪个」产生歧义，必须拒绝。
        var stations = new[]
        {
            Station.Create("S1", StationKind.Pickup, new GridPosition(5, 5)),
            Station.Create("S2", StationKind.Drop, new GridPosition(5, 5)),
        };

        Assert.Throws<ArgumentException>(() => new StationMap(stations));
    }

    [Fact]
    public void FindByIdAndCell_Work()
    {
        var map = new StationMap(new[]
        {
            Station.Create("P1", StationKind.Pickup, new GridPosition(3, 4)),
        });

        Assert.NotNull(map.FindById("P1"));
        Assert.NotNull(map.FindByCell(new GridPosition(3, 4)));
        Assert.Null(map.FindById("P9"));
        Assert.Null(map.FindByCell(new GridPosition(9, 9)));
    }

    [Fact]
    public void GetByKind_ReturnsSortedById()
    {
        var map = new StationMap(new[]
        {
            Station.Create("D2", StationKind.Drop, new GridPosition(1, 5)),
            Station.Create("D1", StationKind.Drop, new GridPosition(1, 1)),
            Station.Create("P1", StationKind.Pickup, new GridPosition(2, 2)),
        });

        Assert.Equal(new[] { "D1", "D2" }, map.GetByKind(StationKind.Drop).Select(s => s.Id));
    }

    [Fact]
    public void Validate_ReportsOutOfBoundsCell()
    {
        var stationMap = new StationMap(new[]
        {
            Station.Create("S1", StationKind.Pickup, new GridPosition(99, 99)),
        });

        IReadOnlyList<string> problems = stationMap.Validate(CreateMap());

        Assert.Single(problems);
        Assert.Contains("超出地图范围", problems[0]);
    }

    [Fact]
    public void Validate_ReportsStationOnObstacle()
    {
        var stationMap = new StationMap(new[]
        {
            Station.Create("S1", StationKind.Drop, new GridPosition(15, 15)),
        });

        IReadOnlyList<string> problems = stationMap.Validate(CreateMap());

        Assert.Single(problems);
        Assert.Contains("障碍格", problems[0]);
    }

    [Fact]
    public void Validate_EmptyWhenCompatible()
    {
        var stationMap = new StationMap(new[]
        {
            Station.Create("S1", StationKind.Pickup, new GridPosition(1, 1)),
            Station.Create("S2", StationKind.Drop, new GridPosition(2, 2)),
        });

        Assert.Empty(stationMap.Validate(CreateMap()));
    }
}
