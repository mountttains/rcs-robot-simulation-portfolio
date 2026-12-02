namespace RobotSim.Core.Adapters.Wes;

public sealed record WesDispatchBatchResult(
    int Processed,
    int Failed,
    IReadOnlyList<string> FailureReasons);

/// <summary>
/// outbox 消费者：从持久队列读取命令、调用应用端口，并在同一持久存储中完成结果与出队。
/// </summary>
public sealed class WesOutboxDispatcher
{
    private readonly IWesReliabilityStore _store;
    private readonly IWesApplicationPort _application;
    private readonly BoundedWesEventJournal? _events;

    public WesOutboxDispatcher(
        IWesReliabilityStore store,
        IWesApplicationPort application,
        BoundedWesEventJournal? events = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(application);
        _store = store;
        _application = application;
        _events = events;
    }

    public async Task<WesDispatchBatchResult> ProcessPendingAsync(
        int maxCount = 32,
        CancellationToken cancellationToken = default)
    {
        IReadOnlyList<WesOutboxEntry> pending =
            await _store.ReadPendingAsync(maxCount, cancellationToken);
        int processed = 0;
        var failures = new List<string>();

        foreach (WesOutboxEntry entry in pending)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                WesCommandExecutionResult result =
                    entry.Command.Operation == WesOperation.CreateTask
                        ? await _application.CreateTaskAsync(
                            entry.Command,
                            cancellationToken)
                        : await _application.CancelTaskAsync(
                            entry.Command,
                            cancellationToken);

                await _store.CompleteAsync(
                    entry.OutboxId,
                    result,
                    DateTimeOffset.UtcNow,
                    cancellationToken);
                _events?.Append(new WesEvent(
                    Sequence: 0,
                    EventType: result.Accepted ? "TASK_ACCEPTED" : "TASK_REJECTED",
                    Severity: result.Accepted ? "Info" : "Warning",
                    RcsTaskId: result.RcsTaskId,
                    ExternalTaskId: entry.Command.ExternalTaskId,
                    SimulatedSeconds: null,
                    Payload: result.Message));
                processed++;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                failures.Add($"{entry.OutboxId}: {ex.Message}");
            }
        }

        return new WesDispatchBatchResult(
            processed,
            failures.Count,
            Array.AsReadOnly(failures.ToArray()));
    }
}

public sealed record WesEvent(
    long Sequence,
    string EventType,
    string Severity,
    string? RcsTaskId,
    string? ExternalTaskId,
    double? SimulatedSeconds,
    string Payload);

public enum WesEventReadStatus
{
    Success = 0,
    CursorExpired = 1,
}

public sealed record WesEventReadResult(
    WesEventReadStatus Status,
    IReadOnlyList<WesEvent> Events,
    long LatestSequence);

/// <summary>有界可靠事件历史；游标过期时显式返回，不静默跳号。</summary>
public sealed class BoundedWesEventJournal
{
    private readonly object _gate = new();
    private readonly Queue<WesEvent> _events = new();
    private TaskCompletionSource _changed = CreateSignal();
    private long _nextSequence;

    public BoundedWesEventJournal(int capacity = 1024)
    {
        if (capacity < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(capacity));
        }

        Capacity = capacity;
    }

    public int Capacity { get; }

    public WesEvent Append(WesEvent candidate)
    {
        ArgumentNullException.ThrowIfNull(candidate);

        lock (_gate)
        {
            var stored = candidate with { Sequence = ++_nextSequence };
            _events.Enqueue(stored);
            while (_events.Count > Capacity)
            {
                _events.Dequeue();
            }

            TaskCompletionSource changed = Interlocked.Exchange(
                ref _changed,
                CreateSignal());
            changed.TrySetResult();

            return stored;
        }
    }

    public WesEventReadResult ReadAfter(long sequence)
    {
        lock (_gate)
        {
            long latest = _nextSequence;
            long earliest = _events.Count == 0 ? latest + 1 : _events.Peek().Sequence;
            if (sequence + 1 < earliest)
            {
                return new WesEventReadResult(
                    WesEventReadStatus.CursorExpired,
                    Array.Empty<WesEvent>(),
                    latest);
            }

            WesEvent[] events = _events
                .Where(item => item.Sequence > sequence)
                .ToArray();
            return new WesEventReadResult(
                WesEventReadStatus.Success,
                Array.AsReadOnly(events),
                latest);
        }
    }

    /// <summary>等待 cursor 之后出现事件；游标过期时立即返回过期结果。</summary>
    public async Task<WesEventReadResult> WaitForEventsAfterAsync(
        long sequence,
        CancellationToken cancellationToken = default)
    {
        while (true)
        {
            TaskCompletionSource changed = _changed;
            WesEventReadResult result = ReadAfter(sequence);
            if (result.Status == WesEventReadStatus.CursorExpired
                || result.Events.Count > 0)
            {
                return result;
            }

            await changed.Task.WaitAsync(cancellationToken);
        }
    }

    private static TaskCompletionSource CreateSignal() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);
}
