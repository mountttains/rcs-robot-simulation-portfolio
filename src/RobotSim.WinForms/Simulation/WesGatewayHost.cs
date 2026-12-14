using RobotSim.Core.Adapters.Wes;
using RobotSim.Core.Persistence;
using RobotSim.Core.Simulation;

namespace RobotSim.WinForms.Simulation;

public sealed record WesGatewayEndpointOptions(
    int? HttpPort,
    int? TcpEventPort,
    int? UdpObservationPort);

public sealed record WesGatewayStatus(
    bool IsRunning,
    bool AllEndpointsHealthy,
    int? HttpPort,
    int? TcpEventPort,
    int? UdpObservationPort,
    long UdpPublishedPackets,
    string? UdpPublishLastError,
    string? HttpLastError,
    string? HttpLastRequestError,
    string? TcpLastError,
    string? ServerInstanceId,
    long SceneGeneration,
    string? LastError,
    bool OutboxPumpRunning,
    string? OutboxPumpLastError);

/// <summary>
/// RCS 侧 WES 接入服务宿主。只负责对外端点生命周期与应用适配，不包含联调客户端界面。
/// </summary>
public sealed class WesGatewayHost : IAsyncDisposable
{
    private readonly Func<SortingScenarioHost> _hostProvider;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _stateGate = new();
    private WesLoopbackHttpServer? _httpServer;
    private WesLoopbackTcpEventServer? _tcpServer;
    private WesLoopbackUdpObservationPublisher? _udpPublisher;
    private SortingScenarioWesApplication? _application;
    private WesOutboxDispatcher? _dispatcher;
    private WesOutboxPump? _outboxPump;
    private FileWesReliabilityStore? _store;
    private int? _httpPort;
    private int? _tcpPort;
    private int? _udpPort;
    private long _sceneGeneration;
    private string? _lastError;
    private string? _lastSceneCleanupError;
    private int _disposeState;

    public WesGatewayHost(Func<SortingScenarioHost> hostProvider)
    {
        ArgumentNullException.ThrowIfNull(hostProvider);
        _hostProvider = hostProvider;
    }

    public IReadOnlyList<SimulationFaultExternalTaskReference>
        CaptureExternalTaskReferences()
    {
        try
        {
            if (!_gate.Wait(0))
            {
                return Array.Empty<SimulationFaultExternalTaskReference>();
            }
        }
        catch (ObjectDisposedException)
        {
            return Array.Empty<SimulationFaultExternalTaskReference>();
        }

        try
        {
            SortingScenarioWesApplication? application;
            lock (_stateGate)
            {
                application = _application;
            }

            return application?.CaptureExternalTaskReferences()
                ?? Array.Empty<SimulationFaultExternalTaskReference>();
        }
        catch (ObjectDisposedException)
        {
            return Array.Empty<SimulationFaultExternalTaskReference>();
        }
        finally
        {
            _gate.Release();
        }
    }

    public WesGatewayStatus CaptureStatus()
    {
        lock (_stateGate)
        {
            bool hasEndpoints = _httpServer is not null
                || _tcpServer is not null
                || _udpPublisher is not null;
            bool allEndpointsHealthy = hasEndpoints
                && (_httpServer?.IsRunning ?? true)
                && (_tcpServer?.IsListening ?? true)
                && (_udpPublisher?.IsPublishing ?? true);
            return new WesGatewayStatus(
                _httpServer?.IsRunning == true
                    || _tcpServer?.IsListening == true
                    || _udpPublisher?.IsPublishing == true,
                allEndpointsHealthy,
                _httpPort,
                _tcpPort,
                _udpPort,
                _udpPublisher?.PublishedPackets ?? 0,
                _udpPublisher?.LastPublishError,
                _httpServer?.LastLoopError,
                _httpServer?.LastRequestError,
                _tcpServer?.LastError,
                _httpServer?.ServerInstanceId,
                _sceneGeneration,
                _lastError,
                _outboxPump?.IsRunning == true,
                _outboxPump?.LastError);
        }
    }

    /// <summary>把旧场景端口/宿主清理失败投影到 WES 网关最后错误。</summary>
    public void ReportSceneCleanupFailure(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        string error = FormatGatewayError(
            new AggregateException(
                "SCENE_CLEANUP_FAILED",
                exception));
        lock (_stateGate)
        {
            _lastSceneCleanupError = error;
            _lastError = error;
        }
    }

    /// <summary>清理已恢复的场景故障，不覆盖之后产生的其他端点错误。</summary>
    public void ClearSceneCleanupFailure()
    {
        lock (_stateGate)
        {
            if (string.Equals(
                    _lastError,
                    _lastSceneCleanupError,
                    StringComparison.Ordinal))
            {
                _lastError = null;
            }

            _lastSceneCleanupError = null;
        }
    }

    /// <summary>
    /// 原子替换场景宿主，并清空适配器内的外部任务映射与已受理缓存。
    /// </summary>
    /// <remarks>
    /// 宿主切换回调在应用映射锁内执行，外部 WES 命令无法观察到“新宿主已替换、
    /// 应用状态尚未清零”的中间状态。持久可靠性存储不随场景重置删除。
    /// </remarks>
    public void ResetForNewScene(Action switchSceneHost)
    {
        ArgumentNullException.ThrowIfNull(switchSceneHost);
        ObjectDisposedException.ThrowIf(
            Volatile.Read(ref _disposeState) != 0,
            this);
        if (!_gate.Wait(0))
        {
            throw new InvalidOperationException(
                "WES 网关正在启动、停止或释放，当前不能重置场景。");
        }

        try
        {
            lock (_stateGate)
            {
                ObjectDisposedException.ThrowIf(
                    _disposeState != 0,
                    this);
                if (_sceneGeneration == long.MaxValue)
                {
                    throw new InvalidOperationException(
                        "WES 网关场景代次已达到可表示上限。");
                }

                if (_application is null)
                {
                    switchSceneHost();
                }
                else
                {
                    _application.ResetForNewScene(switchSceneHost);
                }

                _sceneGeneration++;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task StartAsync(
        WesGatewayEndpointOptions options,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(
            Volatile.Read(ref _disposeState) != 0,
            this);
        ArgumentNullException.ThrowIfNull(options);
        if (options.HttpPort is null
            && options.TcpEventPort is null
            && options.UdpObservationPort is null)
        {
            throw new ArgumentException(
                "至少选择一个 WES 接入端点。",
                nameof(options));
        }

        ValidateEndpointPort(options.HttpPort, "HTTP");
        ValidateEndpointPort(options.TcpEventPort, "TCP");
        ValidateEndpointPort(options.UdpObservationPort, "UDP");

        await _gate.WaitAsync(cancellationToken);
        try
        {
            ObjectDisposedException.ThrowIf(
                Volatile.Read(ref _disposeState) != 0,
                this);
            cancellationToken.ThrowIfCancellationRequested();
            (
                bool hasResources,
                bool hasEndpoints,
                bool allEndpointsRunning,
                bool outboxPumpRunning,
                bool optionsMatch) =
                CaptureStartupState(options);
            if (hasResources)
            {
                if (hasEndpoints
                    && allEndpointsRunning
                    && outboxPumpRunning
                    && optionsMatch)
                {
                    return;
                }

                throw new InvalidOperationException(
                    !hasEndpoints
                        ? "WES 网关存在启动未完成或清理未完成的内部资源，请先停止网关再重新启动。"
                        : allEndpointsRunning
                        && optionsMatch
                        ? "WES outbox pump 已退出但端点仍在运行，请先停止网关再重新启动。"
                        : allEndpointsRunning
                        ? "WES 网关已在其他端口配置下运行，请先停止网关再应用新配置。"
                        : "WES 网关存在已退出但尚未停止的端点，请先停止网关再重新启动。");
            }

            FileWesReliabilityStore? store = null;
            SortingScenarioWesApplication? application = null;
            WesOutboxDispatcher? dispatcher = null;
            WesOutboxPump? outboxPump = null;
            WesLoopbackHttpServer? httpServer = null;
            WesLoopbackTcpEventServer? tcpServer = null;
            WesLoopbackUdpObservationPublisher? udpPublisher = null;
            BoundedWesEventJournal? events = null;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                string statePath = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "RcsRobotSimulation",
                    "wes-state.json");
                store = new FileWesReliabilityStore(statePath);
                lock (_stateGate)
                {
                    _store = store;
                }

                WesEventJournalSnapshot eventJournal =
                    await store.GetEventJournalAsync(cancellationToken);
                events = new BoundedWesEventJournal(
                    capacity: store.EventCapacity,
                    initialSequence: eventJournal.HighWater,
                    initialEvents: eventJournal.Events);
                application = new SortingScenarioWesApplication(
                    _hostProvider,
                    _sceneGeneration);
                lock (_stateGate)
                {
                    _application = application;
                }

                dispatcher = new WesOutboxDispatcher(
                    store,
                    application,
                    events);
                lock (_stateGate)
                {
                    _dispatcher = dispatcher;
                }

                outboxPump = new WesOutboxPump(dispatcher);

                if (options.HttpPort is { } httpPort)
                {
                    httpServer = new WesLoopbackHttpServer(
                        new WesLoopbackServerOptions
                        {
                            Prefix = $"http://127.0.0.1:{httpPort}/",
                            Profile = "DevelopmentLoopback",
                            AdditionalFeatures = new[]
                            {
                                WesFeatureNames.SceneGeneration,
                            },
                        },
                        store,
                        application,
                        id => _hostProvider().Stations.FindById(id)?.Kind,
                        dispatcher,
                        outboxPump);
                    await httpServer.StartAsync();
                    if (!httpServer.IsRunning)
                    {
                        throw new InvalidOperationException(
                            "WES HTTP 回环服务启动后未进入运行状态。");
                    }

                    cancellationToken.ThrowIfCancellationRequested();
                }

                if (options.TcpEventPort is { } tcpPort)
                {
                    tcpServer = new WesLoopbackTcpEventServer(events, tcpPort);
                    await tcpServer.StartAsync();
                    if (!tcpServer.IsListening)
                    {
                        throw new InvalidOperationException(
                            "WES TCP 事件服务启动后未进入监听状态。");
                    }

                    cancellationToken.ThrowIfCancellationRequested();
                }

                if (options.UdpObservationPort is { } udpPort)
                {
                    udpPublisher = new WesLoopbackUdpObservationPublisher(
                        application.CaptureSnapshot,
                        udpPort);
                    await udpPublisher.StartAsync();
                    if (!udpPublisher.IsPublishing)
                    {
                        throw new InvalidOperationException(
                            "WES UDP 观测发布器启动后未进入发布状态。");
                    }

                    cancellationToken.ThrowIfCancellationRequested();
                }

                await outboxPump.StartAsync(cancellationToken);
                if (!outboxPump.IsRunning)
                {
                    throw new InvalidOperationException(
                        "WES outbox pump 启动后未进入运行状态。");
                }

                cancellationToken.ThrowIfCancellationRequested();
            }
            catch (Exception startFailure)
            {
                var cleanupFailures = new List<Exception>();
                await TryDisposeOutboxPumpAsync(
                    outboxPump,
                    cleanupFailures);
                await TryDisposeEndpointAsync(
                    httpServer,
                    "HTTP",
                    cleanupFailures);
                await TryDisposeEndpointAsync(
                    tcpServer,
                    "TCP",
                    cleanupFailures);
                await TryDisposeEndpointAsync(
                    udpPublisher,
                    "UDP",
                    cleanupFailures);
                if (cleanupFailures.Count == 0)
                {
                    TryDisposeDispatcher(
                        dispatcher,
                        cleanupFailures);
                    TryDisposeApplication(
                        application,
                        cleanupFailures);
                    TryDisposeStore(
                        store,
                        cleanupFailures);
                }

                if (cleanupFailures.Count > 0)
                {
                    lock (_stateGate)
                    {
                        if (ReferenceEquals(_application, application))
                        {
                            _httpServer = httpServer;
                            _tcpServer = tcpServer;
                            _udpPublisher = udpPublisher;
                            _httpPort = options.HttpPort;
                            _tcpPort = options.TcpEventPort;
                            _udpPort = options.UdpObservationPort;
                            _outboxPump = outboxPump;
                        }
                    }

                    throw new AggregateException(
                        "WES 网关启动失败且端点清理失败。",
                        new[] { startFailure }.Concat(cleanupFailures));
                }

                lock (_stateGate)
                {
                    if (ReferenceEquals(_application, application))
                    {
                        _application = null;
                        _dispatcher = null;
                        _outboxPump = null;
                        _store = null;
                    }
                }

                throw;
            }

            lock (_stateGate)
            {
                _application = application;
                _dispatcher = dispatcher;
                _outboxPump = outboxPump;
                _store = store;
                _httpServer = httpServer;
                _tcpServer = tcpServer;
                _udpPublisher = udpPublisher;
                _httpPort = options.HttpPort;
                _tcpPort = options.TcpEventPort;
                _udpPort = options.UdpObservationPort;
                _lastError = null;
                _lastSceneCleanupError = null;
            }
        }
        catch (Exception ex)
        {
            lock (_stateGate)
            {
                _lastError = FormatGatewayError(ex);
            }

            throw;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            WesLoopbackHttpServer? httpServer;
            WesLoopbackTcpEventServer? tcpServer;
            WesLoopbackUdpObservationPublisher? udpPublisher;
            SortingScenarioWesApplication? application;
            WesOutboxDispatcher? dispatcher;
            WesOutboxPump? outboxPump;
            FileWesReliabilityStore? store;
            lock (_stateGate)
            {
                httpServer = _httpServer;
                tcpServer = _tcpServer;
                udpPublisher = _udpPublisher;
                application = _application;
                dispatcher = _dispatcher;
                outboxPump = _outboxPump;
                store = _store;
            }

            var cleanupFailures = new List<Exception>();
            await TryDisposeOutboxPumpAsync(
                outboxPump,
                cleanupFailures);
            await TryDisposeEndpointAsync(
                httpServer,
                "HTTP",
                cleanupFailures);
            await TryDisposeEndpointAsync(
                tcpServer,
                "TCP",
                cleanupFailures);
            await TryDisposeEndpointAsync(
                udpPublisher,
                "UDP",
                cleanupFailures);
            if (cleanupFailures.Count == 0)
            {
                TryDisposeDispatcher(dispatcher, cleanupFailures);
                TryDisposeApplication(application, cleanupFailures);
                TryDisposeStore(store, cleanupFailures);
            }

            if (cleanupFailures.Count > 0)
            {
                throw new AggregateException(
                    "WES 网关停止时存在端点清理失败。",
                    cleanupFailures);
            }

            lock (_stateGate)
            {
                if (ReferenceEquals(_httpServer, httpServer)
                    && ReferenceEquals(_tcpServer, tcpServer)
                    && ReferenceEquals(_udpPublisher, udpPublisher))
                {
                    _httpServer = null;
                    _tcpServer = null;
                    _udpPublisher = null;
                    _application = null;
                    _dispatcher = null;
                    _outboxPump = null;
                    _store = null;
                    _httpPort = null;
                    _tcpPort = null;
                    _udpPort = null;
                    _lastError = null;
                    _lastSceneCleanupError = null;
                }
            }
        }
        catch (Exception ex)
        {
            lock (_stateGate)
            {
                _lastError = FormatGatewayError(ex);
            }

            throw;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.CompareExchange(ref _disposeState, 1, 0) != 0)
        {
            return;
        }

        try
        {
            await StopAsync();
        }
        catch
        {
            Volatile.Write(ref _disposeState, 0);
            throw;
        }

        _gate.Dispose();
    }

    private static async Task TryDisposeOutboxPumpAsync(
        WesOutboxPump? outboxPump,
        List<Exception> failures)
    {
        if (outboxPump is null)
        {
            return;
        }

        try
        {
            await outboxPump.DisposeAsync();
        }
        catch (Exception ex)
        {
            failures.Add(new InvalidOperationException(
                "WES outbox pump 释放失败。",
                ex));
        }
    }

    private static async Task TryDisposeEndpointAsync(
        IAsyncDisposable? endpoint,
        string endpointRole,
        List<Exception> failures)
    {
        if (endpoint is null)
        {
            return;
        }

        try
        {
            await endpoint.DisposeAsync();
        }
        catch (Exception ex)
        {
            failures.Add(new InvalidOperationException(
                $"WES {endpointRole} 端点释放失败。",
                ex));
        }
    }

    private static void TryDisposeApplication(
        SortingScenarioWesApplication? application,
        List<Exception> failures)
    {
        if (application is null)
        {
            return;
        }

        try
        {
            application.Dispose();
        }
        catch (Exception ex)
        {
            failures.Add(new InvalidOperationException(
                "WES 应用适配器释放失败。",
                ex));
        }
    }

    private static void TryDisposeDispatcher(
        WesOutboxDispatcher? dispatcher,
        List<Exception> failures)
    {
        if (dispatcher is null)
        {
            return;
        }

        try
        {
            dispatcher.Dispose();
        }
        catch (Exception ex)
        {
            failures.Add(new InvalidOperationException(
                "WES outbox 调度器释放失败。",
                ex));
        }
    }

    private static void TryDisposeStore(
        FileWesReliabilityStore? store,
        List<Exception> failures)
    {
        if (store is null)
        {
            return;
        }

        try
        {
            store.Dispose();
        }
        catch (Exception ex)
        {
            failures.Add(new InvalidOperationException(
                "WES 可靠性存储释放失败。",
                ex));
        }
    }

    private static string FormatGatewayError(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        const int maxLength = 512;
        const int maxNestedExceptions = 8;
        var parts = new List<string>(maxNestedExceptions + 1)
        {
            $"{exception.GetType().Name}: {exception.Message}",
        };
        IReadOnlyList<Exception> nested = exception is AggregateException aggregate
            ? aggregate.Flatten().InnerExceptions.Take(maxNestedExceptions).ToArray()
            : exception.InnerException is { } inner
                ? new[] { inner }
                : Array.Empty<Exception>();
        foreach (Exception nestedException in nested)
        {
            parts.Add(
                $"{nestedException.GetType().Name}: {nestedException.Message}");
        }

        string source = string.Join(" | ", parts);
        var builder = new System.Text.StringBuilder(
            Math.Min(source.Length, maxLength));
        foreach (char character in source)
        {
            if (builder.Length == maxLength - 1)
            {
                builder.Append('…');
                break;
            }

            builder.Append(char.IsControl(character) ? ' ' : character);
        }

        string normalized = builder.ToString().Trim();
        return normalized.Length == 0
            ? "WES 网关发生未知异常。"
            : normalized;
    }

    private (
        bool HasResources,
        bool HasEndpoints,
        bool AllRunning,
        bool OutboxPumpRunning,
        bool OptionsMatch)
        CaptureStartupState(WesGatewayEndpointOptions options)
    {
        lock (_stateGate)
        {
            bool hasEndpoints = _httpServer is not null
                || _tcpServer is not null
                || _udpPublisher is not null;
            bool hasResources = hasEndpoints
                || _application is not null
                || _dispatcher is not null
                || _outboxPump is not null
                || _store is not null;
            bool allRunning = hasEndpoints
                && (_httpServer?.IsRunning ?? true)
                && (_tcpServer?.IsListening ?? true)
                && (_udpPublisher?.IsPublishing ?? true);
            bool outboxPumpRunning =
                _outboxPump?.IsRunning == true;
            bool optionsMatch =
                _httpPort == options.HttpPort
                && _tcpPort == options.TcpEventPort
                && _udpPort == options.UdpObservationPort;
            return (
                hasResources,
                hasEndpoints,
                allRunning,
                outboxPumpRunning,
                optionsMatch);
        }
    }

    private static void ValidateEndpointPort(int? port, string endpointName)
    {
        if (port is < 1 or > 65_535)
        {
            throw new ArgumentOutOfRangeException(
                nameof(WesGatewayEndpointOptions),
                port,
                $"{endpointName} 端点端口必须为 1-65535。");
        }
    }
}
