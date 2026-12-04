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
    private long _cycleSampleCount;
    private double _cycleMeanSeconds;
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
    /// <returns>
    /// 本次是否真的计入了产能。false 表示任务尚未 Completed、任务编号此前已计过，
    /// 或任务已进入其他计数类别。
    /// </returns>
    public bool RecordCompleted(SortingTask task)
    {
        ArgumentNullException.ThrowIfNull(task);

        if (task.State != TaskState.Completed)
        {
            return false;
        }

        if (!_countedTaskIds.Add(task.TaskId))
        {
            return false;
        }

        _completedTasks = SaturatingIncrement(_completedTasks);

        if (task.CycleSeconds is { } cycle && double.IsFinite(cycle) && cycle >= 0.0)
        {
            _cycleSampleCount++;
            _cycleMeanSeconds +=
                (cycle - _cycleMeanSeconds) / _cycleSampleCount;
        }

        return true;
    }

    /// <summary>记录一次任务失败。任务必须已 Failed，且同一任务只计一次。</summary>
    public bool RecordFailed(SortingTask task)
    {
        ArgumentNullException.ThrowIfNull(task);

        if (task.State != TaskState.Failed)
        {
            return false;
        }

        if (!_countedTaskIds.Add(task.TaskId))
        {
            return false;
        }

        _failedTasks = SaturatingIncrement(_failedTasks);
        return true;
    }

    /// <summary>记录一次任务取消。任务必须已 Cancelled，且同一任务只计一次。</summary>
    public bool RecordCancelled(SortingTask task)
    {
        ArgumentNullException.ThrowIfNull(task);

        if (task.State != TaskState.Cancelled)
        {
            return false;
        }

        if (!_countedTaskIds.Add(task.TaskId))
        {
            return false;
        }

        _cancelledTasks = SaturatingIncrement(_cancelledTasks);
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
            if (!double.IsFinite(perMinute))
            {
                perMinute = double.MaxValue;
            }
        }

        double? averageCycle = _cycleSampleCount > 0
            ? _cycleMeanSeconds
            : null;

        return new ThroughputSnapshot(
            CompletedTasks,
            _failedTasks,
            _cancelledTasks,
            perMinute,
            averageCycle,
            (int)Math.Min(_cycleSampleCount, int.MaxValue));
    }

    /// <summary>清空全部统计。用于换场地或重跑。</summary>
    public void Reset()
    {
        _countedTaskIds.Clear();
        _cycleSampleCount = 0;
        _cycleMeanSeconds = 0.0;
        _completedTasks = 0;
        _failedTasks = 0;
        _cancelledTasks = 0;
    }

    internal ThroughputMetricsState CaptureState() =>
        new(
            _countedTaskIds.ToArray(),
            _cycleSampleCount,
            _cycleMeanSeconds,
            _completedTasks,
            _failedTasks,
            _cancelledTasks);

    internal void RestoreState(ThroughputMetricsState state)
    {
        ValidateState(state);

        _countedTaskIds.Clear();
        foreach (string taskId in state.CountedTaskIds)
        {
            _countedTaskIds.Add(taskId);
        }

        _cycleSampleCount = state.CycleSampleCount;
        _cycleMeanSeconds = state.CycleMeanSeconds;
        _completedTasks = state.CompletedTasks;
        _failedTasks = state.FailedTasks;
        _cancelledTasks = state.CancelledTasks;
    }

    internal static void ValidateState(ThroughputMetricsState state)
    {
        if (state.CountedTaskIds is null
            || state.CycleSampleCount < 0
            || !double.IsFinite(state.CycleMeanSeconds)
            || state.CycleMeanSeconds < 0.0
            || state.CompletedTasks < 0
            || state.FailedTasks < 0
            || state.CancelledTasks < 0)
        {
            throw new ArgumentException(
                "产能统计快照无效。",
                nameof(state));
        }

        var taskIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (string? taskId in state.CountedTaskIds)
        {
            if (string.IsNullOrWhiteSpace(taskId) ||
                taskId.Length > TaskEventTrace.MaxIdentifierCharacters ||
                taskId.Any(char.IsControl) ||
                !string.Equals(
                    taskId,
                    taskId.Trim(),
                    StringComparison.Ordinal) ||
                !taskIds.Add(taskId))
            {
                throw new ArgumentException(
                    "产能统计快照包含空白、超长、含控制字符、带首尾空白或重复的任务号。",
                    nameof(state));
            }
        }

        long terminalTasks =
            (long)state.CompletedTasks +
            state.FailedTasks +
            state.CancelledTasks;
        if (terminalTasks != state.CountedTaskIds.Length ||
            state.CycleSampleCount > state.CompletedTasks ||
            state.CycleSampleCount == 0 &&
            state.CycleMeanSeconds != 0.0)
        {
            throw new ArgumentException(
                "产能统计快照与任务计数或周期样本不一致。",
                nameof(state));
        }
    }

    private static int SaturatingIncrement(int value) =>
        value == int.MaxValue ? int.MaxValue : value + 1;
}

internal readonly record struct ThroughputMetricsState(
    string[] CountedTaskIds,
    long CycleSampleCount,
    double CycleMeanSeconds,
    int CompletedTasks,
    int FailedTasks,
    int CancelledTasks);
