namespace RobotSim.Core.Simulation;

/// <summary>
/// 死锁恢复 episode 的只读指标。
/// </summary>
/// <remarks>
/// 一次 episode 从受害者成功进入退让开始，到退让完成、放弃或恢复失败结束。
/// P50/P95 只统计已经结束的 episode；进行中的 episode 不伪造时长。
/// </remarks>
public readonly record struct DeadlockRecoveryEpisodeMetrics(
    int StartedCount = 0,
    int CompletedCount = 0,
    int AbortedCount = 0,
    int FailedCount = 0,
    double? DurationP50Ticks = null,
    double? DurationP95Ticks = null,
    long DurationMaxTicks = 0,
    int ReentryCount = 0,
    double? ReentryRatePercent = null)
{
    public int TerminalCount =>
        CompletedCount + AbortedCount + FailedCount;
}

/// <summary>
/// 只记录恢复 episode 时长和重入事实，不参与受害者选择或运动决策。
/// </summary>
internal sealed class DeadlockRecoveryEpisodeTracker
{
    private readonly Dictionary<string, long> _activeStartedTicks =
        new(StringComparer.Ordinal);
    private readonly Dictionary<long, int> _durationCounts = new();
    private int _startedCount;
    private int _completedCount;
    private int _abortedCount;
    private int _failedCount;
    private int _reentryCount;
    private long _durationMaxTicks;

    public void Begin(
        string robotId,
        long tick,
        bool isRecoveryContextRetry)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        ValidateTick(tick);
        if (!_activeStartedTicks.TryAdd(robotId, tick))
        {
            throw new InvalidOperationException(
                $"机器人 {robotId} 已有未结束的死锁恢复 episode。");
        }

        _startedCount = SaturatingIncrement(_startedCount);
        if (isRecoveryContextRetry)
        {
            _reentryCount = SaturatingIncrement(_reentryCount);
        }
    }

    public void Complete(string robotId, long tick) =>
        Finish(robotId, tick, RecoveryEpisodeOutcome.Completed);

    public void Abort(string robotId, long tick) =>
        Finish(robotId, tick, RecoveryEpisodeOutcome.Aborted);

    public void Fail(string robotId, long tick) =>
        Finish(robotId, tick, RecoveryEpisodeOutcome.Failed);

    public DeadlockRecoveryEpisodeMetrics Capture()
    {
        int terminalCount =
            _completedCount + _abortedCount + _failedCount;
        return new DeadlockRecoveryEpisodeMetrics(
            _startedCount,
            _completedCount,
            _abortedCount,
            _failedCount,
            terminalCount == 0
                ? null
                : Percentile(0.50, terminalCount),
            terminalCount == 0
                ? null
                : Percentile(0.95, terminalCount),
            _durationMaxTicks,
            _reentryCount,
            _startedCount == 0
                ? null
                : (double)_reentryCount * 100.0 / _startedCount);
    }

    private void Finish(
        string robotId,
        long tick,
        RecoveryEpisodeOutcome outcome)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        ValidateTick(tick);
        if (!_activeStartedTicks.Remove(
                robotId,
                out long startedTick))
        {
            return;
        }

        if (tick < startedTick)
        {
            throw new InvalidOperationException(
                $"机器人 {robotId} 的恢复结束 tick {tick} " +
                $"早于开始 tick {startedTick}。");
        }

        long duration = tick - startedTick;
        _durationCounts[duration] =
            _durationCounts.GetValueOrDefault(duration) + 1;
        _durationMaxTicks = Math.Max(_durationMaxTicks, duration);
        switch (outcome)
        {
            case RecoveryEpisodeOutcome.Completed:
                _completedCount = SaturatingIncrement(_completedCount);
                break;
            case RecoveryEpisodeOutcome.Aborted:
                _abortedCount = SaturatingIncrement(_abortedCount);
                break;
            case RecoveryEpisodeOutcome.Failed:
                _failedCount = SaturatingIncrement(_failedCount);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(outcome));
        }
    }

    private double Percentile(double percentile, int sampleCount)
    {
        int rank = Math.Clamp(
            (int)Math.Ceiling(percentile * sampleCount),
            1,
            sampleCount);
        int seen = 0;
        foreach ((long duration, int count) in
                 _durationCounts.OrderBy(pair => pair.Key))
        {
            seen += count;
            if (seen >= rank)
            {
                return duration;
            }
        }

        return _durationMaxTicks;
    }

    private static int SaturatingIncrement(int value) =>
        value == int.MaxValue ? value : value + 1;

    private static void ValidateTick(long tick)
    {
        if (tick < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(tick));
        }
    }

    private enum RecoveryEpisodeOutcome
    {
        Completed,
        Aborted,
        Failed,
    }
}
