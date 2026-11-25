using RobotSim.Core.Robots;

namespace RobotSim.Core.Tests;

/// <summary>
/// 朝向角度换算验收。这层是为「将来可能换连续角度」预留的封装，
/// 因此必须保证：当前行为与枚举完全等价，且换算可逆。
/// </summary>
public sealed class HeadingAngleTests
{
    public static TheoryData<Heading, double> AllHeadings => new()
    {
        { Heading.North, 0.0 },
        { Heading.East, 90.0 },
        { Heading.South, 180.0 },
        { Heading.West, 270.0 },
    };

    [Theory]
    [MemberData(nameof(AllHeadings))]
    public void 朝向转角度符合屏幕坐标顺时针约定(Heading heading, double expectedDegrees)
    {
        // 世界坐标 Y 轴向下，因此北为 0°、东为 90°、南为 180°、西为 270°。
        // 这是屏幕坐标的顺时针约定，不是数学上的逆时针。
        Assert.Equal(expectedDegrees, heading.ToDegrees());
    }

    [Theory]
    [MemberData(nameof(AllHeadings))]
    public void 角度可无损还原为朝向(Heading heading, double expectedDegrees)
    {
        Assert.Equal(expectedDegrees, heading.ToDegrees());

        // 往返一致：枚举 → 角度 → 枚举，必须回到原值。
        Assert.Equal(heading, HeadingExtensions.FromDegrees(heading.ToDegrees()));
    }

    [Theory]
    [InlineData(0.0, Heading.North)]
    [InlineData(89.9, Heading.East)]
    [InlineData(90.0, Heading.East)]
    [InlineData(134.0, Heading.East)]
    [InlineData(136.0, Heading.South)]
    [InlineData(180.0, Heading.South)]
    [InlineData(270.0, Heading.West)]
    [InlineData(359.9, Heading.North)]
    [InlineData(-90.0, Heading.West)]
    [InlineData(450.0, Heading.East)]
    public void 任意角度量化到最近的四方向(double degrees, Heading expected)
    {
        // 量化必须取「最接近」而不是「向下截断」：
        // 89.9° 截断会得到北，但它显然更接近东。
        Assert.Equal(expected, HeadingExtensions.FromDegrees(degrees));
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void 非法角度抛异常而不是静默返回方向(double degrees)
    {
        // 静默返回某个方向会让错误数据看起来像正常输入，排查时无迹可寻。
        Assert.Throws<ArgumentOutOfRangeException>(() => HeadingExtensions.FromDegrees(degrees));
    }

    [Fact]
    public void 弧度换算与角度一致()
    {
        Assert.Equal(0.0, Heading.North.ToRadians());
        Assert.Equal(Math.PI / 2, Heading.East.ToRadians(), precision: 10);
        Assert.Equal(Math.PI, Heading.South.ToRadians(), precision: 10);
        Assert.Equal(Math.PI * 3 / 2, Heading.West.ToRadians(), precision: 10);
    }

    [Fact]
    public void 快照暴露的角度与枚举一致()
    {
        var cell = new RobotSim.Core.Map.GridPosition(5, 5);
        var position = new RobotSim.Core.Map.WorldPosition(3.025, 3.025);

        foreach ((Heading heading, double expected) in new[]
        {
            (Heading.North, 0.0),
            (Heading.East, 90.0),
            (Heading.South, 180.0),
            (Heading.West, 270.0),
        })
        {
            var snapshot = new RobotSim.Core.Simulation.RobotSnapshot(
                "R01", cell, position, heading, 0.0, 1.5, 2.0,
                RobotState.Idle, RobotOperationMode.Manual);

            Assert.Equal(expected, snapshot.HeadingDegrees);
        }
    }
}

