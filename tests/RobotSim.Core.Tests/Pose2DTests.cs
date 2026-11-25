using RobotSim.Core.Robots;

namespace RobotSim.Core.Tests;

/// <summary>
/// 连续位姿测试：坐标约定、角度归一化、最短角差。
/// 这些换算一旦错，渲染、指令、调度会同时错，因此要逐项钉住。
/// </summary>
public class Pose2DTests
{
    private const double Deg90 = Math.PI / 2.0;
    private const double Deg180 = Math.PI;
    private const double Deg270 = 3.0 * Math.PI / 2.0;

    [Fact]
    public void Direction_ZeroRadians_PointsEast()
    {
        // θ=0 对应 +X，即「东」。Y 轴向下（与屏幕一致）。
        var pose = new Pose2D(0, 0, 0);
        (double dx, double dy) = pose.Direction;

        Assert.Equal(1.0, dx, precision: 12);
        Assert.Equal(0.0, dy, precision: 12);
    }

    [Fact]
    public void Direction_NinetyDegrees_PointsSouth()
    {
        // θ 顺时针增长，因此 θ=90° 在屏幕上是「向下」，即南。
        var pose = new Pose2D(0, 0, Deg90);
        (double dx, double dy) = pose.Direction;

        Assert.Equal(0.0, dx, precision: 12);
        Assert.Equal(1.0, dy, precision: 12);
    }

    [Fact]
    public void CompassName_MatchesDirection()
    {
        Assert.Equal("东", new Pose2D(0, 0, 0).CompassName);
        Assert.Equal("南", new Pose2D(0, 0, Deg90).CompassName);
        Assert.Equal("西", new Pose2D(0, 0, Deg180).CompassName);
        Assert.Equal("北", new Pose2D(0, 0, Deg270).CompassName);
    }

    [Fact]
    public void NormalizeRadians_WrapsNegativeToPositive()
    {
        Assert.Equal(Deg270, Pose2D.NormalizeRadians(-Deg90), precision: 12);
        Assert.Equal(0.0, Pose2D.NormalizeRadians(0.0), precision: 12);
        Assert.Equal(0.0, Pose2D.NormalizeRadians(2.0 * Math.PI), precision: 12);
    }

    [Fact]
    public void NormalizeRadians_RejectsNonFinite()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Pose2D.NormalizeRadians(double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => Pose2D.NormalizeRadians(double.PositiveInfinity));
    }

    [Fact]
    public void ToNormalizedDegrees_ConvertsRadiansToDegrees()
    {
        Assert.Equal(0.0, Pose2D.ToNormalizedDegrees(0.0), precision: 9);
        Assert.Equal(90.0, Pose2D.ToNormalizedDegrees(Deg90), precision: 9);
        Assert.Equal(180.0, Pose2D.ToNormalizedDegrees(Deg180), precision: 9);
        Assert.Equal(270.0, Pose2D.ToNormalizedDegrees(Deg270), precision: 9);
    }

    [Fact]
    public void ShortestDeltaRadians_CrossZeroTakesShortWay()
    {
        // 350° → 10° 的最短差是 +20°，不是 −340°。
        double from = 350.0 * Math.PI / 180.0;
        double to = 10.0 * Math.PI / 180.0;

        double delta = Pose2D.ShortestDeltaRadians(from, to);

        Assert.Equal(20.0, delta * 180.0 / Math.PI, precision: 9);
    }

    [Fact]
    public void ShortestDeltaRadians_ReverseDirection_IsNegative()
    {
        double from = 10.0 * Math.PI / 180.0;
        double to = 350.0 * Math.PI / 180.0;

        double delta = Pose2D.ShortestDeltaRadians(from, to);

        Assert.Equal(-20.0, delta * 180.0 / Math.PI, precision: 9);
    }

    [Fact]
    public void ShortestDeltaRadians_SameAngle_IsZero()
    {
        Assert.Equal(0.0, Pose2D.ShortestDeltaRadians(1.0, 1.0), precision: 12);
    }

    [Fact]
    public void ShortestDeltaRadians_AlwaysWithinPi()
    {
        // 任意角度对都必须落在 (-π, π]，否则转向会出现「绕远路」。
        for (int from = 0; from < 360; from += 17)
        {
            for (int to = 0; to < 360; to += 23)
            {
                double delta = Pose2D.ShortestDeltaRadians(
                    from * Math.PI / 180.0,
                    to * Math.PI / 180.0);

                Assert.True(
                    delta > -Math.PI - 1e-9 && delta <= Math.PI + 1e-9,
                    $"从 {from}° 到 {to}° 的最短差 {delta} 超出 (−π, π]。");
            }
        }
    }

    [Fact]
    public void Advance_MovesAlongHeadingOnly()
    {
        var pose = new Pose2D(1.0, 2.0, Deg90);

        Pose2D moved = pose.Advance(3.0);

        Assert.Equal(1.0, moved.XMeters, precision: 12);
        Assert.Equal(5.0, moved.YMeters, precision: 12);
        Assert.Equal(Deg90, moved.ThetaRadians, precision: 12);
    }

    [Fact]
    public void Advance_NegativeDistance_MovesBackward()
    {
        var pose = new Pose2D(0, 0, 0);

        Pose2D moved = pose.Advance(-2.0);

        Assert.Equal(-2.0, moved.XMeters, precision: 12);
    }

    [Fact]
    public void Advance_RejectsNonFinite()
    {
        var pose = new Pose2D(0, 0, 0);

        Assert.Throws<ArgumentOutOfRangeException>(() => pose.Advance(double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => pose.Advance(double.PositiveInfinity));
    }

    [Fact]
    public void DistanceTo_ComputesEuclideanDistance()
    {
        var a = new Pose2D(0, 0, 0);
        var b = new Pose2D(3, 4, 0);

        Assert.Equal(5.0, a.DistanceTo(b), precision: 12);
    }
}
