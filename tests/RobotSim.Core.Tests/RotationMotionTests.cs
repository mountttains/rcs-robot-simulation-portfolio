using RobotSim.Core.Robots;

namespace RobotSim.Core.Tests;

/// <summary>
/// 转向测试：恒定角速度、忠实执行有符号转角、精确到点与零值停止。
/// </summary>
public class RotationMotionTests
{
    private const double Delta = 0.05;
    private const double Deg90 = Math.PI / 2.0;

    [Fact]
    public void Advance_ConstantAngularSpeed_NoAccelerationPhase()
    {
        // 评审明确豁免角加速度：每一步转角必须相同，不得出现「起步慢、收尾慢」。
        // 角速度 90°/s、步长 0.05s → 每步 4.5°。
        var rotation = new RotationMotion(90.0);
        rotation.Start(0.0, Math.PI);

        var steps = new List<double>();
        while (rotation.IsRotating)
        {
            steps.Add(rotation.Advance(Delta));
        }

        double expected = 90.0 * Math.PI / 180.0 * Delta;

        // 除最后一步（可能是剩余量的一部分）外，每步都应恰好等于该值。
        for (int i = 0; i < steps.Count - 1; i++)
        {
            Assert.Equal(expected, steps[i], precision: 9);
        }
    }

    [Fact]
    public void Start_PreservesCommandedDirectionAndMagnitude()
    {
        var rotation = new RotationMotion(90.0);
        double from = 350.0 * Math.PI / 180.0;
        double delta = 340.0 * Math.PI / 180.0;

        rotation.Start(from, delta);

        Assert.Equal(delta, rotation.RemainingRadians, precision: 9);
    }

    [Fact]
    public void Advance_ReachesExactTargetAngle()
    {
        // 到达时必须精确吸附，不能残留 1e-3 级误差——否则几十次转向后朝向会明显偏移。
        var rotation = new RotationMotion(70.0);
        rotation.Start(1.234, Deg90);

        while (rotation.IsRotating)
        {
            rotation.Advance(Delta);
        }

        Assert.Equal(0.0, rotation.RemainingRadians, precision: 12);
        Assert.Equal(
            Pose2D.NormalizeRadians(1.234 + Deg90),
            rotation.CurrentRadians,
            precision: 12);
    }

    [Fact]
    public void Advance_NegativeAngle_RotatesCounterClockwise()
    {
        var rotation = new RotationMotion(90.0);
        rotation.Start(0.0, -Deg90);

        double step = rotation.Advance(Delta);

        Assert.True(step < 0.0);
        Assert.Equal(-Deg90, rotation.RemainingRadians + step, precision: 9);
    }

    [Fact]
    public void Advance_ZeroAngle_DoesNothing()
    {
        var rotation = new RotationMotion(90.0);
        rotation.Start(0.5, 0.0);

        Assert.False(rotation.IsRotating);
        Assert.Equal(0.0, rotation.Advance(Delta));
        Assert.Equal(0.5, rotation.CurrentRadians, precision: 12);
    }

    [Fact]
    public void Advance_FullTurnExecutesFullCircle()
    {
        var rotation = new RotationMotion(90.0);
        rotation.Start(0.0, 2.0 * Math.PI);

        Assert.True(rotation.IsRotating);
        Assert.Equal(2.0 * Math.PI, rotation.RemainingRadians, precision: 9);
    }

    [Fact]
    public void StopPreservingCurrent_DoesNotSnap()
    {
        var rotation = new RotationMotion(90.0);
        rotation.Start(0.0, Math.PI);
        rotation.Advance(Delta);
        double current = rotation.CurrentRadians;

        rotation.StopPreservingCurrent();

        Assert.False(rotation.IsRotating);
        Assert.Equal(current, rotation.CurrentRadians, precision: 12);
    }

    [Fact]
    public void Advance_AfterComplete_IsIdempotent()
    {
        var rotation = new RotationMotion(90.0);
        rotation.Start(0.0, Deg90);
        while (rotation.IsRotating)
        {
            rotation.Advance(Delta);
        }

        Assert.Equal(0.0, rotation.Advance(Delta));
    }

    [Fact]
    public void Reconfigure_KeepsProgress()
    {
        var rotation = new RotationMotion(90.0);
        rotation.Start(0.0, Math.PI);
        rotation.Advance(Delta);
        double remainingBefore = rotation.RemainingRadians;

        rotation.Reconfigure(180.0);

        Assert.Equal(remainingBefore, rotation.RemainingRadians, precision: 12);
        Assert.Equal(180.0, rotation.AngularSpeedDegPerSec);
    }

    [Fact]
    public void SnapToTarget_FinishesImmediately()
    {
        var rotation = new RotationMotion(90.0);
        rotation.Start(0.0, Math.PI);
        rotation.Advance(Delta);

        rotation.SnapToTarget();

        Assert.False(rotation.IsRotating);
        Assert.Equal(Math.PI, rotation.CurrentRadians, precision: 12);
    }

    [Fact]
    public void Constructor_RejectsInvalidAngularSpeed()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new RotationMotion(0.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RotationMotion(-90.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RotationMotion(double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RotationMotion(double.PositiveInfinity));
    }

    [Fact]
    public void Advance_RejectsInvalidDelta()
    {
        var rotation = new RotationMotion(90.0);
        rotation.Start(0.0, Math.PI);

        Assert.Throws<ArgumentOutOfRangeException>(() => rotation.Advance(0.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => rotation.Advance(-0.05));
        Assert.Throws<ArgumentOutOfRangeException>(() => rotation.Advance(double.NaN));
    }

    [Fact]
    public void Start_RejectsNonFiniteAngles()
    {
        var rotation = new RotationMotion(90.0);

        Assert.Throws<ArgumentOutOfRangeException>(() => rotation.Start(double.NaN, 0.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => rotation.Start(0.0, double.PositiveInfinity));
    }
}
