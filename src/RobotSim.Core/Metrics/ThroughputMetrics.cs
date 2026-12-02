using RobotSim.Core.Tasks;

namespace RobotSim.Core.Metrics;

/// <summary>
/// 产能统计快照。对应设计方案 v3 第 6.6 节的定义。
/// </summary>
/// <param name="CompletedTasks">已完成任务数。</param>
/// <param name="FailedTasks">失败任务数。</param>
/// <param name="CancelledTasks">取消任务数。</param>
/// <param name="ThroughputPerMinute">吞吐量：完成任务数 / 仿真分钟。</param>
/// <param name="AverageCycleSeconds">平均任务周期，无完成记录时为 null。</param>
public readonly record struct ThroughputSnapshot(
    int CompletedTasks,
    int FailedTasks,
    int CancelledTasks,
    double ThroughputPerMinute,
    double? AverageCycleSeconds,
    int AverageCycleSampleCount = 0);

/// <summary>
/// 产能统计器。
/// </summary>
/// <remarks>
/// <para>
/// **核心不变量：同一任务只计一次产能。** 分拣逻辑里最容易犯的错就是
/// 状态机重复触发完成事件，导致完成数虚高、吞吐量虚高，
/// 而这个错误在界面上完全看不出来——数字变大只会让人以为效果好。
/// </para>
/// <para>
/// 因此这里用 <see cref="HashSet{T}"/> 记录已计数的任务编号：
/// 请求计数时的检查是显式的、可断言的，不依赖调用方「保证只调一次」。
/// </para>
/// </remarks>
public sealed class ThroughputMetrics
{
    private readonly HashSet<string> _countedTaskIds = new(StringComparer.Ordinal);
    private readonly List<double> _cycleSeconds = new();
    private int _completedTasks;
    private int _failedTasks;
    private int _cancelledTasks;

    /// <summary>已完成任务数。</summary>
    public int CompletedTasks => _completedTasks;

    /// <summary>失败任务数。</summary>
    public int FailedTasks => _failedTasks;

    /// <summary>取消任务数。</summary>
    public int CancelledTasks => _cancelledTasks;

    /// <summary>
    /// 记录一次任务完成。**重复调用同一任务不会重复计数**。
    /// </summary>
    /// <returns>本次是否真的计入了产能。false 表示该任务此前已计过。</returns>
    public bool RecordCompleted(SortingTask task)
    {
        ArgumentNullException.ThrowIfNull(task);

        if (!_countedTaskIds.Add(task.TaskId))
        {
            return false;
        }

        _completedTasks++;

        if (task.CycleSeconds is { } cycle && double.IsFinite(cycle) && cycle >= 0.0)
        {
            _cycleSeconds.Add(cycle);
        }

        return true;
    }

    /// <summary>记录一次任务失败。同一任务只计一次。</summary>
    public bool RecordFailed(SortingTask task)
    {
        ArgumentNullException.ThrowIfNull(task);

        if (!_countedTaskIds.Add(task.TaskId))
        {
            return false;
        }

        _failedTasks++;
        return true;
    }

    /// <summary>记录一次任务取消。同一任务只计一次。</summary>
    public bool RecordCancelled(SortingTask task)
    {
        ArgumentNullException.ThrowIfNull(task);

        if (!_countedTaskIds.Add(task.TaskId))
        {
            return false;
        }

        _cancelledTasks++;
        return true;
    }

    /// <summary>
    /// 取当前统计。
    /// </summary>
    /// <param name="simulatedSeconds">已仿真时长，单位秒。用于换算吞吐量。</param>
    public ThroughputSnapshot GetSnapshot(double simulatedSeconds)
    {
        if (!double.IsFinite(simulatedSeconds) || simulatedSeconds < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(simulatedSeconds), simulatedSeconds, "仿真时长必须是非负有限数值。");
        }

        double perMinute = 0.0;
        if (simulatedSeconds > 0.0)
        {
            perMinute = CompletedTasks / (simulatedSeconds / 60.0);
        }

        double? averageCycle = _cycleSeconds.Count > 0 ? _cycleSeconds.Average() : null;

        return new ThroughputSnapshot(
            CompletedTasks,
            _failedTasks,
            _cancelledTasks,
            perMinute,
            averageCycle,
            _cycleSeconds.Count);
    }

    /// <summary>清空全部统计。用于换场地或重跑。</summary>
    public void Reset()
    {
        _countedTaskIds.Clear();
        _cycleSeconds.Clear();
        _completedTasks = 0;
        _failedTasks = 0;
        _cancelledTasks = 0;
    }
}
