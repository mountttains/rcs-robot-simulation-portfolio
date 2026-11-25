using RobotSim.Core.Robots;

namespace RobotSim.Core.Tests;

/// <summary>
/// 梯形速度曲线测试：本类承担「消除瞬移感」的核心职责，因此判据要能证伪 V2 的行为。
/// </summary>
public class LinearMotionProfileTests
{
    private const double Delta = 0.05;

    private static LinearMotionProfile CreateProfile(double maxSpeed = 2.0, double acceleration = 2.0) =>
        new(maxSpeed, acceleration);

    /// <summary>跑到结束或达到步数上限，返回每步速度序列。</summary>
    private static List<double> RunToCompletion(
        LinearMotionProfile profile,
        double totalDistance,
        int maxSteps = 100_000)
    {
        var speeds = new List<double>();
        for (int i = 0; i < maxSteps && !profile.IsComplete; i++)
        {
            profile.Advance(totalDistance, Delta);
            speeds.Add(profile.SpeedMps);
        }

        return speeds;
    }

    [Fact]
    public void Advance_SingleStepDisplacementNeverExceedsMaxSpeedTimesDelta()
    {
        // 这是「禁止瞬移」的核心判据：位移只能来自速度 × 时间。
        var profile = CreateProfile(maxSpeed: 1.5, acceleration: 10.0);

        for (int i = 0; i < 200; i++)
        {
            double step = profile.Advance(100.0, Delta);
            Assert.True(
                step <= 1.5 * Delta + 1e-9,
                $"第 {i} 步位移 {step} 超过上限 {1.5 * Delta}，说明存在瞬移。");
        }
    }

    [Fact]
    public void Advance_LongDistance_ProducesTrapezoidShape()
    {
        // 距离足够长（远大于加速+减速所需），必须出现匀速段。
        var profile = CreateProfile(maxSpeed: 2.0, acceleration: 2.0);

        List<double> speeds = RunToCompletion(profile, totalDistance: 20.0);
        Assert.NotEmpty(speeds);

        int atMaxSpeed = speeds.Count(s => Math.Abs(s - 2.0) < 1e-6);
        Assert.True(atMaxSpeed > 20, $"长达 20 m 的距离应该有明显匀速段，实测仅 {atMaxSpeed} 步处于峰值。");

        // 开头必须加速（第一步速度小于峰值），结尾必须减速到 0。
        Assert.True(speeds[0] < 2.0);
        Assert.Equal(0.0, speeds[^1], precision: 9);

        // 峰值出现在中间而不是结尾：末尾减速，前面加速。
        int peakIndex = speeds.IndexOf(speeds.Max());
        Assert.True(peakIndex > 2 && peakIndex < speeds.Count - 3, "峰值应位于序列中段。");
    }

    [Fact]
    public void Advance_ShortDistance_ProducesTriangleShapeWithoutCruise()
    {
        // 单格 0.55 m、a=2.0：三角形曲线的峰值是 sqrt(a·D)=sqrt(2·0.55)≈1.049 m/s，
        // 而不是 v2「每格清零」模型的 sqrt(2as)≈1.483。两者是不同的物理前提：
        // 前者是「全程只加速到剩下一半距离够刹车」，后者是「加速一整个格再停下」。
        var profile = CreateProfile(maxSpeed: 2.0, acceleration: 2.0);

        List<double> speeds = RunToCompletion(profile, totalDistance: 0.55);

        double peak = speeds.Max();
        double expectedPeak = Math.Sqrt(2.0 * 0.55);

        Assert.True(
            Math.Abs(peak - expectedPeak) < 0.06,
            $"短距离峰值应约 {expectedPeak:0.###}（三角形曲线），实测 {peak:0.###}。");

        // 三角形曲线不得出现「贴着 v_max 不动」的匀速段。
        Assert.DoesNotContain(speeds, s => Math.Abs(s - 2.0) < 1e-6);
    }

    [Fact]
    public void Advance_ReachesExactTargetDistanceWithoutOvershoot()
    {
        var profile = CreateProfile();
        const double total = 3.7;

        RunToCompletion(profile, total);

        Assert.True(profile.IsComplete);
        Assert.Equal(total, profile.TraveledMeters, precision: 9);
    }

    [Fact]
    public void Advance_StopsWithZeroSpeedAtTarget()
    {
        // 到达后速度必须收敛到 0，否则上层会认为「还在动」。
        var profile = CreateProfile();
        RunToCompletion(profile, totalDistance: 2.0);

        Assert.Equal(0.0, profile.SpeedMps, precision: 9);
        Assert.True(profile.IsComplete);
    }

    [Fact]
    public void Advance_AfterComplete_IsIdempotent()
    {
        var profile = CreateProfile();
        RunToCompletion(profile, totalDistance: 1.0);

        Assert.Equal(0.0, profile.Advance(1.0, Delta));
        Assert.Equal(1.0, profile.TraveledMeters, precision: 9);
    }

    [Fact]
    public void Advance_ZeroDistance_CompletesImmediatelyWithoutMotion()
    {
        var profile = CreateProfile();

        double step = profile.Advance(0.0, Delta);

        Assert.Equal(0.0, step);
        Assert.True(profile.IsComplete);
        Assert.Equal(0.0, profile.SpeedMps);
    }

    [Fact]
    public void Advance_SpeedNeverExceedsMaxSpeed()
    {
        var profile = CreateProfile(maxSpeed: 1.0, acceleration: 50.0);

        List<double> speeds = RunToCompletion(profile, totalDistance: 50.0);

        Assert.All(speeds, s => Assert.True(s <= 1.0 + 1e-9, $"速度 {s} 超过上限 1.0。"));
    }

    [Fact]
    public void Advance_SpeedChangeNeverExceedsAccelerationTimesDelta()
    {
        // 这是「物理可信」的真正判据。位移合法不代表运动合法：
        // v2 的「到格心直接清零」位移每一步都合法（就是那一段路），
        // 但速度在一帧内从 0.7 掉到 0，等效减速度远超加速度上限，视觉上就是急刹顿挫。
        //
        // 反向实验（2026-11-25）证明该判据能抓到问题：把末步改成硬截断后，
        // 位移判据 Advance_TerminalStepDisplacement... 仍然通过，只有这一条会 FAIL。
        var profile = CreateProfile(maxSpeed: 2.0, acceleration: 2.0);
        const double total = 3.3;

        double maxAllowedDrop = profile.AccelerationMps2 * Delta + 1e-9;
        double previousSpeed = profile.SpeedMps;

        while (!profile.IsComplete)
        {
            profile.Advance(total, Delta);
            double drop = previousSpeed - profile.SpeedMps;

            Assert.True(
                drop <= maxAllowedDrop,
                $"速度从 {previousSpeed:0.####} 降到 {profile.SpeedMps:0.####}，"
                + $"单步跌幅 {drop:0.####} 超过加速度允许的 {maxAllowedDrop:0.####}，等效减速度超限。");

            previousSpeed = profile.SpeedMps;
        }
    }

    [Fact]
    public void Advance_DecelerationStartsBeforeTarget()
    {
        // 减速必须发生在到达之前，而不是到达那一刻速度仍然很高再被清零。
        // 判据用「峰值之后速度单调下降」：只要减速曲线成立，就不可能先不降最后突降。
        var profile = CreateProfile(maxSpeed: 2.0, acceleration: 2.0);
        const double total = 5.0;

        var speeds = new List<double>();
        while (!profile.IsComplete)
        {
            profile.Advance(total, Delta);
            speeds.Add(profile.SpeedMps);
        }

        int peakIndex = speeds.IndexOf(speeds.Max());
        for (int i = peakIndex; i < speeds.Count - 1; i++)
        {
            Assert.True(
                speeds[i + 1] <= speeds[i] + 1e-9,
                $"峰值后第 {i} 步速度从 {speeds[i]:0.###} 升到 {speeds[i + 1]:0.###}，减速不连续。");
        }

        // 末步速度降到 0，且它是本步内到位的结果。
        Assert.Equal(0.0, speeds[^1], precision: 9);
    }

    [Fact]
    public void Advance_TerminalStepDisplacementDoesNotExceedSpeedTimesDelta()
    {
        // 末步是「位移脱离速度」最容易发生的位一：历史实现就在这一步掉过 28% 超额。
        // 判据：末步位移 ✕ 不得超过步首速度乘时间（因为实际是缩短时间到位的）。
        var profile = CreateProfile(maxSpeed: 2.0, acceleration: 2.0);
        double previousSpeed = profile.SpeedMps;
        double lastStep = 0.0;

        while (!profile.IsComplete)
        {
            previousSpeed = profile.SpeedMps;
            lastStep = profile.Advance(3.3, Delta);
        }

        Assert.True(
            lastStep <= previousSpeed * Delta + 1e-9,
            $"末步位移 {lastStep:0.######} 超过步首速度乘时间 {previousSpeed * Delta:0.######}，构成瞬移。");
    }

    [Fact]
    public void Advance_LowerMaxSpeedMidway_DeceleratesInsteadOfJumping()
    {
        // 运行中调低上限：速度不能瞬间跳变（那正是要消除的瞬移感），
        // 必须按物理减速度逐步降下来。
        var profile = CreateProfile(maxSpeed: 2.0, acceleration: 2.0);
        for (int i = 0; i < 100; i++)
        {
            profile.Advance(50.0, Delta);
        }

        double before = profile.SpeedMps;
        Assert.True(before > 1.5, "前置条件：应已加速到接近上限。");

        profile.Reconfigure(maxSpeedMps: 0.5, accelerationMps2: 2.0);
        Assert.Equal(before, profile.SpeedMps);

        double step = profile.Advance(50.0, Delta);
        double after = profile.SpeedMps;

        // 一个步长内最多减少 a·dt。
        double maxDrop = 2.0 * Delta + 1e-9;
        Assert.True(before - after <= maxDrop, $"速度在一个步长内掉了 {before - after:0.###}，超过物理上限 {maxDrop:0.###}。");
        Assert.True(step > 0.0);
    }

    [Fact]
    public void Reconfigure_DoesNotResetProgress()
    {
        var profile = CreateProfile();
        for (int i = 0; i < 20; i++)
        {
            profile.Advance(10.0, Delta);
        }

        double traveled = profile.TraveledMeters;
        profile.Reconfigure(3.0, 3.0);

        Assert.Equal(traveled, profile.TraveledMeters, precision: 9);
    }

    [Fact]
    public void Reset_ClearsProgressAndSpeed()
    {
        var profile = CreateProfile();
        for (int i = 0; i < 20; i++)
        {
            profile.Advance(10.0, Delta);
        }

        profile.Reset();

        Assert.Equal(0.0, profile.TraveledMeters);
        Assert.Equal(0.0, profile.SpeedMps);
        Assert.False(profile.IsComplete);
    }

    [Fact]
    public void ResetWithSpeed_StartsAtGivenSpeed()
    {
        var profile = CreateProfile();
        profile.ResetWithSpeed(1.25);

        Assert.Equal(1.25, profile.SpeedMps);
        Assert.Equal(0.0, profile.TraveledMeters);
        Assert.False(profile.IsComplete);
    }

    [Fact]
    public void AdvanceAtConstantSpeed_KeepsSpeedUnchangedUntilArrival()
    {
        var profile = CreateProfile(maxSpeed: 1.0, acceleration: 2.0);
        profile.ResetWithSpeed(1.0);

        double step = profile.AdvanceAtConstantSpeed(2.0, Delta);

        Assert.Equal(1.0 * Delta, step, precision: 9);
        Assert.Equal(1.0, profile.SpeedMps);
        Assert.False(profile.IsComplete);
    }

    [Fact]
    public void Constructor_RejectsInvalidParameters()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new LinearMotionProfile(0.0, 2.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new LinearMotionProfile(-1.0, 2.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new LinearMotionProfile(double.NaN, 2.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new LinearMotionProfile(1.0, 0.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new LinearMotionProfile(1.0, -1.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new LinearMotionProfile(1.0, double.PositiveInfinity));
    }

    [Fact]
    public void Advance_RejectsInvalidArguments()
    {
        var profile = CreateProfile();

        Assert.Throws<ArgumentOutOfRangeException>(() => profile.Advance(-1.0, Delta));
        Assert.Throws<ArgumentOutOfRangeException>(() => profile.Advance(double.NaN, Delta));
        Assert.Throws<ArgumentOutOfRangeException>(() => profile.Advance(1.0, 0.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => profile.Advance(1.0, -0.05));
    }
}
