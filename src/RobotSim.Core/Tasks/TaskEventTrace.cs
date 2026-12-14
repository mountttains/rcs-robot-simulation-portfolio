namespace RobotSim.Core.Tasks;

public enum TaskEventKind
{
    Created,
    Assigned,
    StateChanged,
    ExecutionFailure,
}

/// <summary>任务创建、分配、状态迁移和执行失败的不可变审计事件。</summary>
public readonly record struct TaskEvent(
    long Sequence,
    long TickCount,
    double SimulatedSeconds,
    TaskEventKind Kind,
    string TaskId,
    string? RobotId,
    TaskState? FromState,
    TaskState? ToState,
    string? Code,
    string? Detail,
    double? DropCompletedSeconds = null);

/// <summary>有界、单调序号的 TASK 事件轨迹。</summary>
public sealed class TaskEventTrace
{
    public const int DefaultCapacity = 512;
    public const int MaxIdentifierCharacters = 128;
    public const int MaxCodeCharacters = 128;
    public const int MaxDetailCharacters = 4_096;

    private readonly Queue<TaskEvent> _events = new();
    private long _sequence;
    private long _droppedEventCount;
    private readonly int _capacity;

    public TaskEventTrace(int capacity = DefaultCapacity)
    {
        if (capacity < 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(capacity),
                capacity,
                "任务事件轨迹容量至少为 1。");
        }

        _capacity = capacity;
    }

    public int Capacity => _capacity;

    /// <summary>因容量上限而淘汰的事件总数。</summary>
    public long DroppedEventCount => _droppedEventCount;

    /// <summary>确认还能追加指定数量的事件，不修改轨迹。</summary>
    public void EnsureCanAppend(int eventCount = 1)
    {
        if (eventCount < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(eventCount));
        }

        if (_sequence > long.MaxValue - eventCount)
        {
            throw new InvalidOperationException(
                $"TASK 事件序号不足以追加 {eventCount} 条事件。");
        }
    }

    public void RecordCreated(
        SortingTask task,
        long tickCount,
        double nowSeconds) =>
        Append(
            TaskEventKind.Created,
            task,
            tickCount,
            nowSeconds,
            null,
            null,
            TaskState.Created,
            null,
            null);

    public void RecordTransition(
        SortingTask task,
        TaskState from,
        TaskState to,
        long tickCount,
        double nowSeconds,
        string? code = null,
        string? detail = null) =>
        Append(
            TaskEventKind.StateChanged,
            task,
            tickCount,
            nowSeconds,
            task.AssignedRobotId,
            from,
            to,
            code,
            detail);

    public void RecordAssigned(
        SortingTask task,
        string robotId,
        long tickCount,
        double nowSeconds) =>
        Append(
            TaskEventKind.Assigned,
            task,
            tickCount,
            nowSeconds,
            robotId,
            task.State,
            task.State,
            null,
            null);

    public void RecordExecutionFailure(
        SortingTask task,
        string robotId,
        long tickCount,
        double nowSeconds,
        string? code,
        string? detail) =>
        Append(
            TaskEventKind.ExecutionFailure,
            task,
            tickCount,
            nowSeconds,
            robotId,
            task.State,
            task.State,
            code,
            detail);

    public IReadOnlyList<TaskEvent> Snapshot() =>
        Array.AsReadOnly(_events.ToArray());

    internal TaskEventTraceState CaptureState() =>
        new(_events.ToArray(), _sequence, _droppedEventCount);

    internal void RestoreState(TaskEventTraceState state)
    {
        ValidateState(state);

        _events.Clear();
        foreach (TaskEvent taskEvent in state.Events)
        {
            _events.Enqueue(taskEvent);
        }

        _sequence = state.Sequence;
        _droppedEventCount = state.DroppedEventCount;
    }

    internal void ValidateState(TaskEventTraceState state)
    {
        if (state.Events is null
            || state.Events.Length > _capacity
            || state.Sequence < 0
            || state.DroppedEventCount < 0)
        {
            throw new ArgumentException(
                "TASK 事件轨迹快照无效。",
                nameof(state));
        }

        long previousSequence = 0;
        bool hasEvents = false;
        foreach (TaskEvent taskEvent in state.Events)
        {
            if (taskEvent.Sequence <= 0 ||
                hasEvents &&
                    (previousSequence == long.MaxValue ||
                     taskEvent.Sequence != previousSequence + 1) ||
                taskEvent.Sequence > state.Sequence ||
                taskEvent.TickCount < 0 ||
                !double.IsFinite(taskEvent.SimulatedSeconds) ||
                taskEvent.SimulatedSeconds < 0.0 ||
                string.IsNullOrWhiteSpace(taskEvent.TaskId) ||
                taskEvent.TaskId.Length > MaxIdentifierCharacters ||
                taskEvent.TaskId.Any(char.IsControl) ||
                !string.Equals(
                    taskEvent.TaskId,
                    taskEvent.TaskId.Trim(),
                    StringComparison.Ordinal) ||
                !Enum.IsDefined(taskEvent.Kind) ||
                taskEvent.RobotId is { } robotId &&
                    (string.IsNullOrWhiteSpace(robotId) ||
                     robotId.Length > 128 ||
                     robotId.Any(char.IsControl) ||
                     !string.Equals(
                         robotId,
                         robotId.Trim(),
                         StringComparison.Ordinal)) ||
                !IsValidEventStatePair(
                    taskEvent.Kind,
                    taskEvent.FromState,
                    taskEvent.ToState) ||
                taskEvent.Kind == TaskEventKind.ExecutionFailure &&
                    string.IsNullOrWhiteSpace(taskEvent.Code) ||
                !IsValidCode(taskEvent.Code) ||
                !IsValidDetail(taskEvent.Detail) ||
                taskEvent.DropCompletedSeconds is { } dropCompleted &&
                    (!double.IsFinite(dropCompleted) ||
                     dropCompleted < 0.0 ||
                     dropCompleted > taskEvent.SimulatedSeconds + 1e-9))
            {
                throw new ArgumentException(
                    "TASK 事件轨迹快照包含无效事件元数据。",
                    nameof(state));
            }

            previousSequence = taskEvent.Sequence;
            hasEvents = true;
        }

        int expectedEventCount = (int)Math.Min(
            state.Sequence,
            _capacity);
        long expectedDropped = state.Sequence - expectedEventCount;
        if (state.Events.Length != expectedEventCount ||
            hasEvents && previousSequence != state.Sequence ||
            state.DroppedEventCount < expectedDropped ||
            state.Sequence != long.MaxValue &&
                state.DroppedEventCount != expectedDropped)
        {
            throw new ArgumentException(
                "TASK 事件轨迹快照的序号、窗口长度与淘汰计数不一致。",
                nameof(state));
        }
    }

    private void Append(
        TaskEventKind kind,
        SortingTask task,
        long tickCount,
        double nowSeconds,
        string? robotId,
        TaskState? from,
        TaskState? to,
        string? code,
        string? detail)
    {
        ArgumentNullException.ThrowIfNull(task);
        ValidateEventContext(task, tickCount, nowSeconds);
        if (robotId is not null && !IsValidIdentifier(robotId))
        {
            throw new ArgumentException(
                "TASK 事件机器人编号必须非空、最多 128 字符、" +
                "不含控制字符且没有首尾空白。",
                nameof(robotId));
        }

        if (!IsValidEventStatePair(kind, from, to))
        {
            throw new ArgumentException(
                "任务事件必须包含已定义目标状态，并满足 Created/源状态规则。",
                nameof(task));
        }

        EnsureCanAppend();
        string? normalizedCode = code is null
            ? null
            : NormalizeCode(code, nameof(code));
        string? normalizedDetail = NormalizeDetail(detail);

        _events.Enqueue(new TaskEvent(
            ++_sequence,
            tickCount,
            nowSeconds,
            kind,
            task.TaskId,
            robotId,
            from,
            to,
            normalizedCode,
            normalizedDetail,
            task.DropCompletedSeconds));
        while (_events.Count > _capacity)
        {
            _events.Dequeue();
            if (_droppedEventCount < long.MaxValue)
            {
                _droppedEventCount++;
            }
        }
    }

    internal static void ValidateEventContext(
        SortingTask task,
        long tickCount,
        double nowSeconds)
    {
        ArgumentNullException.ThrowIfNull(task);
        if (tickCount < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(tickCount),
                tickCount,
                "tick 不能为负数。");
        }

        if (!double.IsFinite(nowSeconds) || nowSeconds < 0.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(nowSeconds),
                nowSeconds,
                "仿真时刻必须是非负有限数。");
        }

        if (task.DropCompletedSeconds is { } dropCompleted &&
            (!double.IsFinite(dropCompleted) ||
             dropCompleted < 0.0 ||
             dropCompleted > nowSeconds + 1e-9))
        {
            throw new ArgumentOutOfRangeException(
                nameof(task),
                dropCompleted,
                "任务卸货完成时刻必须位于 [0, 当前事件时刻] 内。");
        }
    }

    internal static string NormalizeCode(
        string? code,
        string parameterName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code, parameterName);
        if (code.Length > MaxCodeCharacters ||
            code.Any(char.IsControl))
        {
            throw new ArgumentException(
                $"任务事件码不得超过 {MaxCodeCharacters} 个字符且不得包含控制字符。",
                parameterName);
        }

        return code.Trim();
    }

    internal static string? NormalizeDetail(string? detail)
    {
        if (detail is null)
        {
            return null;
        }

        var builder = new System.Text.StringBuilder(
            Math.Min(detail.Length, MaxDetailCharacters));
        foreach (char character in detail)
        {
            if (builder.Length == MaxDetailCharacters - 1)
            {
                builder.Append('…');
                break;
            }

            builder.Append(char.IsControl(character) ? ' ' : character);
        }

        string normalized = builder.ToString().Trim();
        return normalized.Length == 0 ? null : normalized;
    }

    internal static bool IsValidCode(string? code) =>
        code is null ||
        !string.IsNullOrWhiteSpace(code) &&
        code.Length <= MaxCodeCharacters &&
        code.All(character => !char.IsControl(character)) &&
        string.Equals(
            code,
            code.Trim(),
            StringComparison.Ordinal);

    internal static bool IsValidDetail(string? detail) =>
        detail is null ||
        !string.IsNullOrWhiteSpace(detail) &&
        detail.Length <= MaxDetailCharacters &&
        detail.All(character => !char.IsControl(character)) &&
        string.Equals(
            detail,
            detail.Trim(),
            StringComparison.Ordinal);

    private static bool IsValidIdentifier(string? value) =>
        !string.IsNullOrWhiteSpace(value) &&
        value.Length <= MaxIdentifierCharacters &&
        value.All(character => !char.IsControl(character)) &&
        string.Equals(
            value,
            value.Trim(),
            StringComparison.Ordinal);

    private static bool IsValidEventStatePair(
        TaskEventKind kind,
        TaskState? from,
        TaskState? to) =>
        Enum.IsDefined(kind) &&
        to is { } targetState &&
        Enum.IsDefined(targetState) &&
        (kind == TaskEventKind.Created
            ? from is null
            : from is { } sourceState &&
              Enum.IsDefined(sourceState));
}

internal readonly record struct TaskEventTraceState(
    TaskEvent[] Events,
    long Sequence,
    long DroppedEventCount);
