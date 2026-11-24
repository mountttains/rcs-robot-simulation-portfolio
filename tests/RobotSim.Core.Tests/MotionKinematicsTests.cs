using RobotSim.Core.Robots;

namespace RobotSim.Core.Tests;

/// <summary>
/// 运动学纯函数测试。设计方案 5.2 节的公式是本类的唯一实现，
/// 这里用可手算的数值锁死行为，避免后续重构悄悄改掉物理语义。
/// </summary>
public class MotionKinematicsTests
{
    [Fact]
    public void Advance_FromRest_ComputesConstantAccelerationSpeed()
    {
        // v = 0 + 2.0 × 0.5 = 1.0 m/s
        MotionStep step = MotionKinematics.Advance(
            currentSpeed: 0.0,
            acceleration: 2.0,
            maxSpeed: 1.5,
            deltaSeconds: 0.5);

        Assert.Equal(1.0, step.SpeedMps, 9);
        // s = (0 + 1.0) / 2 × 0.5 = 0.25 m
        Assert.Equal(0.25, step.DistanceMeters, 9);
    }

    [Fact]
    public void Advance_ClampsSpeedToMax()
    {
        MotionStep step = MotionKinematics.Advance(
            currentSpeed: 1.4,
            acceleration: 100.0,
            maxSpeed: 1.5,
            deltaSeconds: 0.05);

        Assert.Equal(1.5, step.SpeedMps, 9);
    }

    [Fact]
    public void Advance_NegativeAcceleration_Decelerates()
    {
        MotionStep step = MotionKinematics.Advance(
            currentSpeed: 1.0,
            acceleration: -2.0,
            maxSpeed: 1.5,
            deltaSeconds: 0.25);

        Assert.Equal(0.5, step.SpeedMps, 9);
        // s = (1.0 + 0.5) / 2 × 0.25 = 0.1875 m
        Assert.Equal(0.1875, step.DistanceMeters, 9);
    }

    [Fact]
    public void Advance_DecelerationBelowZero_SpeedFloorsAtZero()
    {
        MotionStep step = MotionKinematics.Advance(
            currentSpeed: 0.1,
            acceleration: -100.0,
            maxSpeed: 1.5,
            deltaSeconds: 0.5);

        Assert.Equal(0.0, step.SpeedMps, 9);
        Assert.True(step.DistanceMeters >= 0.0);
    }

    [Fact]
    public void Advance_KinematicsManualCheck_1_5mpsForHalfSecond()
    {
        // 设计方案课题 2 的最小验证：1.5 m/s × 0.5 s = 0.75 m
        MotionStep step = MotionKinematics.Advance(
            currentSpeed: 1.5,
            acceleration: 0.0,
            maxSpeed: 1.5,
            deltaSeconds: 0.5);

        Assert.Equal(1.5, step.SpeedMps, 9);
        Assert.Equal(0.75, step.DistanceMeters, 9);
    }

    [Theory]
    [InlineData(-1.0, 0.0, 1.5, 0.05)]
    [InlineData(0.0, 0.0, 0.0, 0.05)]
    [InlineData(0.0, 0.0, 1.5, 0.0)]
    [InlineData(0.0, 0.0, 1.5, -0.05)]
    [InlineData(double.NaN, 0.0, 1.5, 0.05)]
    [InlineData(0.0, double.PositiveInfinity, 1.5, 0.05)]
    public void Advance_RejectsInvalidArguments(double speed, double acceleration, double maxSpeed, double delta)
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => MotionKinematics.Advance(speed, acceleration, maxSpeed, delta));
    }

    [Fact]
    public void LimitToTarget_TruncatesWhenDistanceExceedsRemaining()
    {
        (double allowed, bool reached) = MotionKinematics.LimitToTarget(distance: 0.8, remainingDistance: 0.3);

        Assert.Equal(0.3, allowed, 9);
        Assert.True(reached);
    }

    [Fact]
    public void LimitToTarget_KeepsDistanceWhenShortOfTarget()
    {
        (double allowed, bool reached) = MotionKinematics.LimitToTarget(distance: 0.1, remainingDistance: 0.55);

        Assert.Equal(0.1, allowed, 9);
        Assert.False(reached);
    }

    [Fact]
    public void LimitToTarget_ExactDistanceCountsAsReached()
    {
        (double allowed, bool reached) = MotionKinematics.LimitToTarget(distance: 0.55, remainingDistance: 0.55);

        Assert.Equal(0.55, allowed, 9);
        Assert.True(reached);
    }

    [Fact]
    public void LimitToTarget_RejectsNegativeInput()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => MotionKinematics.LimitToTarget(-0.1, 0.5));
        Assert.Throws<ArgumentOutOfRangeException>(() => MotionKinematics.LimitToTarget(0.1, -0.5));
    }
}
