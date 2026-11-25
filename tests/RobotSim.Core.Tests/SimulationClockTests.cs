using RobotSim.Core.Simulation;

namespace RobotSim.Core.Tests;

/// <summary>
/// 仿真时钟测试：真实经过时间 → 固定步数的换算，以及不准时定时器下的长期速率一致性。
/// </summary>
public class SimulationClockTests
{
    private static SimulationClock CreateClock(double stepSeconds = 0.05, int maxSteps = 5) =>
        new(stepSeconds, maxSteps);

    [Fact]
    public void Advance_BelowOneStep_ExecutesNothingAndKeepsRemainder()
    {
        var clock = CreateClock();

        // 单轮 0.02s 不足一步，不推进，但余量必须留下。
        Assert.Equal(0, clock.Advance(0.02));
        Assert.Equal(0, clock.Advance(0.02));

        // 累计 0.06s 跨过一步；余量 0.01s 继续留待下轮。
        Assert.Equal(1, clock.Advance(0.02));
        Assert.Equal(0, clock.Advance(0.0));
    }

    [Fact]
    public void Advance_ExactMultiple_ExecutesExactSteps()
    {
        var clock = CreateClock();

        Assert.Equal(3, clock.Advance(0.15));
        Assert.Equal(3, clock.TotalSteps);
        Assert.Equal(0.15, clock.SimulatedSeconds, precision: 9);
    }

    [Fact]
    public void Advance_FloatingAccumulation_DoesNotLoseStep()
    {
        var clock = CreateClock();

        // 3 × 0.05 在 double 下累加得 0.14999999999999997，直接 floor 会少算一步。
        Assert.Equal(1, clock.Advance(0.05));
        Assert.Equal(1, clock.Advance(0.05));
        Assert.Equal(1, clock.Advance(0.05));
        Assert.Equal(3, clock.TotalSteps);
    }

    [Fact]
    public void Advance_LongTick_ClampsToMaxStepsAndRecordsDropped()
    {
        var clock = CreateClock(maxSteps: 5);

        // 真实卡顿 1 秒 = 20 步，单轮上限 5 步，其余丢弃。
        Assert.Equal(5, clock.Advance(1.0));
        Assert.Equal(5, clock.TotalSteps);
        Assert.Equal(15, clock.DroppedSteps);
    }

    [Fact]
    public void Advance_AfterClamp_DoesNotKeepChasingBacklog()
    {
        var clock = CreateClock(maxSteps: 5);

        clock.Advance(1.0);

        // 丢弃的步数不能留在待补时间里：否则下一轮仍会顶到上限，形成永久滞后。
        Assert.Equal(0, clock.Advance(0.0));
    }

    [Fact]
    public void Advance_JitteryTimer_TracksRealTimeOnAverage()
    {
        var clock = CreateClock(stepSeconds: 0.05, maxSteps: 5);

        // 模拟定时器抖动：33ms / 47ms / 12ms 交替，每轮都小于一步。
        double[] intervals = { 0.033, 0.047, 0.012 };
        double totalSeconds = 0.0;
        for (int i = 0; i < 300; i++)
        {
            double interval = intervals[i % intervals.Length];
            totalSeconds += interval;
            clock.Advance(interval);
        }

        // 抖动只影响相位，不影响总量：仿真时间应贴近真实时间，误差不超过一个步长。
        Assert.Equal(totalSeconds, clock.SimulatedSeconds, tolerance: clock.StepSeconds);
        Assert.Equal(0, clock.DroppedSteps);
    }

    [Fact]
    public void Advance_ZeroElapsed_IsHarmless()
    {
        var clock = CreateClock();

        Assert.Equal(0, clock.Advance(0.0));
        Assert.Equal(0, clock.TotalSteps);
    }

    [Fact]
    public void Constructor_RejectsInvalidStepSeconds()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new SimulationClock(0.0, 5));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SimulationClock(-0.05, 5));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SimulationClock(double.NaN, 5));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SimulationClock(double.PositiveInfinity, 5));
    }

    [Fact]
    public void Constructor_RejectsInvalidMaxSteps()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new SimulationClock(0.05, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SimulationClock(0.05, -1));
    }

    [Fact]
    public void Advance_RejectsNegativeElapsed()
    {
        var clock = CreateClock();

        Assert.Throws<ArgumentOutOfRangeException>(() => clock.Advance(-0.01));
        Assert.Throws<ArgumentOutOfRangeException>(() => clock.Advance(double.NaN));
    }
}
