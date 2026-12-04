namespace RobotSim.Core.Simulation;

/// <summary>
/// 把「真实经过时间」换算成固定仿真步数，并持有仿真时间轴。
/// </summary>
/// <remarks>
/// <para>
/// 存在的唯一理由是修设计方案 9.4.1 记录的缺陷：UI 定时器按常量 33ms 推算 tick 数，
/// 而 <see cref="System.Windows.Forms.Timer"/> 只保证「至少间隔」，不保证准时。
/// 定时器实际间隔偏长时仿真会整体变慢，偏短时变快，于是所有「速度」验收都在一把不准的尺子上。
/// </para>
/// <para>
/// 本类只做时间累加与截断，不触碰任何实体状态，因此可以脱离 UI 与仿真引擎单独测试。
/// 累计的余量按步长向下取整保留，不会因为定时器抖动而丢时间。
/// </para>
/// </remarks>
public sealed class SimulationClock
{
    /// <summary>
    /// 取整容差。浮点累加 3 × 0.05 会得到 0.14999999999999997，
    /// 直接 floor 会少算一步，表现为「每隔几十帧卡一下」。
    /// </summary>
    private const double Epsilon = 1e-9;

    private double _pendingSeconds;

    public SimulationClock(double stepSeconds, int maxStepsPerAdvance)
    {
        if (!double.IsFinite(stepSeconds) || stepSeconds <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(stepSeconds), stepSeconds, "步长必须是有限正数。");
        }

        if (maxStepsPerAdvance < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxStepsPerAdvance), maxStepsPerAdvance, "单轮最多步数至少为 1。");
        }

        StepSeconds = stepSeconds;
        MaxStepsPerAdvance = maxStepsPerAdvance;
    }

    /// <summary>固定仿真步长，单位秒。</summary>
    public double StepSeconds { get; }

    /// <summary>单轮最多推进多少步。系统卡顿后不允许无限追赶，否则一次补算上千步会冻住界面。</summary>
    public int MaxStepsPerAdvance { get; }

    /// <summary>累计已执行的仿真步数。</summary>
    public long TotalSteps { get; private set; }

    /// <summary>累计仿真时间，单位秒。等于 <see cref="TotalSteps"/> × <see cref="StepSeconds"/>。</summary>
    public double SimulatedSeconds
    {
        get
        {
            double seconds = TotalSteps * StepSeconds;
            return double.IsFinite(seconds)
                ? seconds
                : double.MaxValue;
        }
    }

    /// <summary>累计因超出单轮上限而丢弃的步数。持续增长说明机器跟不上仿真频率。</summary>
    public long DroppedSteps { get; private set; }

    /// <summary>
    /// 送入一段真实经过时间，返回本轮应执行的仿真步数（可能为 0）。
    /// </summary>
    /// <remarks>
    /// 不足一步的时间留到下一轮继续累计，因此长期平均速率与真实时钟一致；
    /// 只有超出 <see cref="MaxStepsPerAdvance"/> 的部分被真正丢弃。
    /// 丢弃的部分也从待补时间里扣掉——留着它们会形成「一直追赶一直丢」的滞后队列，
    /// 仿真时间将永久落后于真实时间。
    /// </remarks>
    public int Advance(double elapsedSeconds)
    {
        if (!double.IsFinite(elapsedSeconds) || elapsedSeconds < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(elapsedSeconds), elapsedSeconds, "经过时间必须是有限非负数。");
        }

        _pendingSeconds = double.IsFinite(_pendingSeconds + elapsedSeconds)
            ? _pendingSeconds + elapsedSeconds
            : double.MaxValue;
        double dueStepValue = Math.Floor(
            (_pendingSeconds + Epsilon) / StepSeconds);
        if (dueStepValue < 1.0)
        {
            return 0;
        }

        long dueSteps = dueStepValue >= long.MaxValue
            ? long.MaxValue
            : (long)dueStepValue;
        int executedSteps = (int)Math.Min(dueSteps, MaxStepsPerAdvance);
        long droppedSteps = dueSteps - executedSteps;

        if (dueSteps == long.MaxValue)
        {
            _pendingSeconds = 0.0;
        }
        else
        {
            _pendingSeconds = Math.Max(
                0.0,
                _pendingSeconds - dueSteps * StepSeconds);
        }

        TotalSteps = SaturatingAdd(TotalSteps, executedSteps);
        DroppedSteps = SaturatingAdd(DroppedSteps, droppedSteps);
        return executedSteps;
    }

    private static long SaturatingAdd(long left, long right) =>
        left > long.MaxValue - right
            ? long.MaxValue
            : left + right;
}
