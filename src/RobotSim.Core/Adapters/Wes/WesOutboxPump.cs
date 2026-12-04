namespace RobotSim.Core.Adapters.Wes;

/// <summary>
/// DevelopmentLoopback 的后台 outbox 消费者。HTTP 请求仍可同步触发派发，
/// Dispatcher 的单消费者门禁负责串行化两侧。
/// </summary>
public sealed class WesOutboxPump : IAsyncDisposable
{
    private static readonly TimeSpan DefaultInterval =
        TimeSpan.FromSeconds(1);
    private static readonly TimeSpan MaximumInterval =
        TimeSpan.FromSeconds(30);

    private readonly WesOutboxDispatcher _dispatcher;
    private readonly int _maxBatchSize;
    private readonly SemaphoreSlim _lifecycleGate = new(1, 1);
    private readonly object _stateGate = new();
    private CancellationTokenSource? _stop;
    private Task? _loopTask;
    private string? _lastError;
    private int _disposed;

    public WesOutboxPump(
        WesOutboxDispatcher dispatcher,
        int maxBatchSize = 32)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        if (maxBatchSize is < 1 or
            > WesOutboxDispatcher.MaxPendingBatchSize)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxBatchSize),
                maxBatchSize,
                $"WES outbox pump 单批数量必须在 1.." +
                $"{WesOutboxDispatcher.MaxPendingBatchSize} 内。");
        }

        _dispatcher = dispatcher;
        _maxBatchSize = maxBatchSize;
    }

    public bool IsRunning
    {
        get
        {
            lock (_stateGate)
            {
                return _loopTask is { IsCompleted: false };
            }
        }
    }

    public string? LastError
    {
        get
        {
            lock (_stateGate)
            {
                return _lastError;
            }
        }
    }

    internal WesOutboxDispatcher Dispatcher => _dispatcher;

    public async Task StartAsync(
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(
            Volatile.Read(ref _disposed) != 0,
            this);
        await _lifecycleGate.WaitAsync(cancellationToken);
        try
        {
            ObjectDisposedException.ThrowIf(
                Volatile.Read(ref _disposed) != 0,
                this);
            lock (_stateGate)
            {
                if (_loopTask is { IsCompleted: false })
                {
                    return;
                }

                if (_loopTask is not null)
                {
                    throw new InvalidOperationException(
                        "WES outbox pump 上次后台循环已退出，必须停止后重建。");
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            var stop = new CancellationTokenSource();
            Task loopTask = Task.Run(
                () => RunAsync(stop.Token),
                CancellationToken.None);
            lock (_stateGate)
            {
                _stop = stop;
                _loopTask = loopTask;
                _lastError = null;
            }
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    public async Task StopAsync(
        CancellationToken cancellationToken = default)
    {
        await _lifecycleGate.WaitAsync(cancellationToken);
        try
        {
            CancellationTokenSource? stop;
            Task? loopTask;
            lock (_stateGate)
            {
                stop = _stop;
                loopTask = _loopTask;
            }

            if (stop is null || loopTask is null)
            {
                return;
            }

            Exception? stopFailure = null;
            try
            {
                stop.Cancel();
            }
            catch (Exception exception)
            {
                stopFailure = exception;
            }

            try
            {
                await loopTask.WaitAsync(cancellationToken);
            }
            catch (OperationCanceledException)
                when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                stopFailure = CombineStopFailure(
                    stopFailure,
                    exception);
            }

            try
            {
                stop.Dispose();
            }
            catch (Exception exception)
            {
                stopFailure = CombineStopFailure(
                    stopFailure,
                    exception);
            }

            lock (_stateGate)
            {
                if (ReferenceEquals(_stop, stop))
                {
                    _stop = null;
                    _loopTask = null;
                }
            }

            if (stopFailure is not null)
            {
                throw new InvalidOperationException(
                    "WES outbox pump 停止未完全成功。",
                    stopFailure);
            }
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    private static Exception CombineStopFailure(
        Exception? existing,
        Exception next) =>
        existing is null
            ? next
            : new AggregateException(existing, next);

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.CompareExchange(ref _disposed, 1, 0) != 0)
        {
            return;
        }

        try
        {
            await StopAsync();
        }
        catch
        {
            Volatile.Write(ref _disposed, 0);
            throw;
        }

        _lifecycleGate.Dispose();
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        TimeSpan delay = DefaultInterval;
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                WesDispatchBatchResult result =
                    await _dispatcher.ProcessPendingAsync(
                        _maxBatchSize,
                        cancellationToken);
                if (result.Failed == 0)
                {
                    delay = DefaultInterval;
                    lock (_stateGate)
                    {
                        _lastError = null;
                    }
                }
                else
                {
                    string firstFailure =
                        result.FailureReasons.FirstOrDefault()
                        ?? "未返回失败原因。";
                    lock (_stateGate)
                    {
                        _lastError =
                            WesTransportLifecycleValidation.FormatDiagnostic(
                                $"WES outbox pump 本批失败 " +
                                $"{result.Failed} 条：{firstFailure}",
                                "WES outbox 后台派发失败。");
                    }

                    delay = GrowDelay(delay);
                }
            }
            catch (OperationCanceledException)
                when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                lock (_stateGate)
                {
                    _lastError =
                        WesTransportLifecycleValidation.FormatLoopError(
                            exception);
                }

                delay = GrowDelay(delay);
            }

            TimeSpan jitteredDelay = ApplyJitter(delay);
            try
            {
                await Task.Delay(
                    jitteredDelay,
                    cancellationToken);
            }
            catch (OperationCanceledException)
                when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
        }
    }

    private static TimeSpan GrowDelay(TimeSpan current)
    {
        double nextMilliseconds = Math.Min(
            MaximumInterval.TotalMilliseconds,
            current.TotalMilliseconds * 2.0);
        return TimeSpan.FromMilliseconds(nextMilliseconds);
    }

    private static TimeSpan ApplyJitter(TimeSpan delay)
    {
        double factor = 0.8 + (Random.Shared.NextDouble() * 0.4);
        return TimeSpan.FromMilliseconds(
            Math.Max(
                1.0,
                Math.Min(
                    MaximumInterval.TotalMilliseconds,
                    delay.TotalMilliseconds * factor)));
    }
}
