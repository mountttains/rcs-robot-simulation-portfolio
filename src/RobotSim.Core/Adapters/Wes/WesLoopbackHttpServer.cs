using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RobotSim.Core.Adapters.Wes;

public sealed record WesErrorResponse
{
    public WesErrorResponse(
        string errorCode,
        string message,
        bool retryable,
        string? requestId,
        string correlationId,
        int? retryAfterMs)
    {
        errorCode = WesProtocolText.RequireIdentifier(
            errorCode,
            nameof(errorCode));
        message = WesProtocolText.RequireMessage(message, nameof(message));
        correlationId = WesProtocolText.RequireIdentifier(
            correlationId,
            nameof(correlationId));
        if (retryAfterMs is <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(retryAfterMs),
                retryAfterMs,
                "Retry-After 必须为正数。");
        }

        if (retryable != retryAfterMs.HasValue)
        {
            throw new ArgumentException(
                "retryable 与 retryAfterMs 必须同时存在或同时为空。",
                nameof(retryAfterMs));
        }

        if (!WesErrorCatalog.IsKnownError(errorCode))
        {
            throw new ArgumentException(
                "错误响应必须使用已知的 WES 错误码。",
                nameof(errorCode));
        }

        if (!WesErrorCatalog.IsRetryabilityCompatible(errorCode, retryable))
        {
            throw new ArgumentException(
                "错误响应的可重试标识与错误码目录不一致。",
                nameof(retryable));
        }

        ErrorCode = errorCode;
        Message = message;
        Retryable = retryable;
        RequestId = WesProtocolText.NormalizeOptionalIdentifier(
            requestId,
            nameof(requestId));
        CorrelationId = correlationId;
        RetryAfterMs = retryAfterMs;
    }

    public string ErrorCode { get; }

    public string Message { get; }

    public bool Retryable { get; }

    public string? RequestId { get; }

    public string CorrelationId { get; }

    public int? RetryAfterMs { get; }
}

public sealed record WesCommandResponse
{
    public WesCommandResponse(
        bool accepted,
        string code,
        string message,
        bool retryable,
        string? requestId,
        string? rcsTaskId,
        DateTimeOffset receivedAt,
        string correlationId)
    {
        code = WesProtocolText.RequireIdentifier(code, nameof(code));
        message = WesProtocolText.RequireMessage(message, nameof(message));
        correlationId = WesProtocolText.RequireIdentifier(
            correlationId,
            nameof(correlationId));
        if (receivedAt == default)
        {
            throw new ArgumentException(
                "受理时间不能是默认值。",
                nameof(receivedAt));
        }

        Accepted = accepted;
        bool acceptedCode = string.Equals(
            code,
            WesSuccessCodes.Accepted,
            StringComparison.Ordinal);
        if (accepted != acceptedCode)
        {
            throw new ArgumentException(
                "命令响应的 accepted 状态必须与 ACCEPTED 成功码一致。",
                nameof(code));
        }

        if (accepted && !WesProtocolText.IsIdentifier(requestId))
        {
            throw new ArgumentException(
                "已受理响应必须携带有效请求号。",
                nameof(requestId));
        }

        if (accepted &&
            (retryable || string.IsNullOrWhiteSpace(rcsTaskId)))
        {
            throw new ArgumentException(
                "已受理响应必须不可重试并包含 RCS 任务号。",
                nameof(code));
        }

        if (!accepted && rcsTaskId is not null)
        {
            throw new ArgumentException(
                "拒绝响应不得携带 RCS 任务号。",
                nameof(rcsTaskId));
        }

        Code = code;
        Message = message;
        Retryable = retryable;
        RequestId = WesProtocolText.NormalizeOptionalIdentifier(
            requestId,
            nameof(requestId));
        RcsTaskId = WesProtocolText.NormalizeOptionalIdentifier(
            rcsTaskId,
            nameof(rcsTaskId));
        ReceivedAt = receivedAt;
        CorrelationId = correlationId;
    }

    public bool Accepted { get; }

    public string Code { get; }

    public string Message { get; }

    public bool Retryable { get; }

    public string? RequestId { get; }

    public string? RcsTaskId { get; }

    public DateTimeOffset ReceivedAt { get; }

    public string CorrelationId { get; }
}

public sealed record WesCapabilitiesResponse
{
    public WesCapabilitiesResponse(
        string profile,
        string minProtocolVersion,
        string maxProtocolVersion,
        IReadOnlyList<int> supportedSchemaVersions,
        IReadOnlyList<string> features,
        IReadOnlyList<string> authenticationProfiles,
        string serverInstanceId)
    {
        profile = WesProtocolText.RequireIdentifier(profile, nameof(profile));
        minProtocolVersion = WesProtocolText.RequireIdentifier(
            minProtocolVersion,
            nameof(minProtocolVersion));
        maxProtocolVersion = WesProtocolText.RequireIdentifier(
            maxProtocolVersion,
            nameof(maxProtocolVersion));
        (int minMajor, int minMinor) = WesProtocolText.RequireVersion(
            minProtocolVersion,
            nameof(minProtocolVersion));
        (int maxMajor, int maxMinor) = WesProtocolText.RequireVersion(
            maxProtocolVersion,
            nameof(maxProtocolVersion));
        if (minMajor > maxMajor
            || minMajor == maxMajor && minMinor > maxMinor)
        {
            throw new ArgumentException(
                "最小协议版本不能高于最大协议版本。",
                nameof(minProtocolVersion));
        }

        serverInstanceId = WesProtocolText.RequireIdentifier(
            serverInstanceId,
            nameof(serverInstanceId));
        ArgumentNullException.ThrowIfNull(supportedSchemaVersions);
        ArgumentNullException.ThrowIfNull(features);
        ArgumentNullException.ThrowIfNull(authenticationProfiles);

        int[] declaredSchemas = supportedSchemaVersions.ToArray();
        if (declaredSchemas.Length == 0
            || declaredSchemas.Any(version => version < 1)
            || declaredSchemas.Distinct().Count()
                != declaredSchemas.Length)
        {
            throw new ArgumentException(
                "支持的 schema 版本必须是非空、去重的正整数集合。",
                nameof(supportedSchemaVersions));
        }

        int[] schemas = declaredSchemas.Order().ToArray();
        Profile = profile;
        MinProtocolVersion = minProtocolVersion;
        MaxProtocolVersion = maxProtocolVersion;
        SupportedSchemaVersions = Array.AsReadOnly(schemas);
        IReadOnlyList<string> normalizedFeatures =
            NormalizeIdentifiers(features, nameof(features));
        if (normalizedFeatures.Count == 0)
        {
            throw new ArgumentException(
                "能力列表不能为空。",
                nameof(features));
        }

        Features = normalizedFeatures;
        AuthenticationProfiles = NormalizeIdentifiers(
            authenticationProfiles,
            nameof(authenticationProfiles));
        ServerInstanceId = serverInstanceId;
    }

    public string Profile { get; }

    public string MinProtocolVersion { get; }

    public string MaxProtocolVersion { get; }

    public IReadOnlyList<int> SupportedSchemaVersions { get; }

    public IReadOnlyList<string> Features { get; }

    public IReadOnlyList<string> AuthenticationProfiles { get; }

    public string ServerInstanceId { get; }

    private static IReadOnlyList<string> NormalizeIdentifiers(
        IEnumerable<string> values,
        string parameterName)
    {
        string[] input = values.ToArray();
        string[] normalized = input
            .Select(value => WesProtocolText.RequireIdentifier(
                value,
                parameterName))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();
        if (normalized.Length != input.Length)
        {
            throw new ArgumentException(
                "能力/认证标识不能为空且不能重复。",
                parameterName);
        }

        return Array.AsReadOnly(normalized);
    }
}

public sealed record WesSystemStatusResponse
{
    public WesSystemStatusResponse(
        string profile,
        string protocolVersion,
        int schemaVersion,
        string serverInstanceId,
        bool backgroundOutboxPumpSupported,
        bool backgroundOutboxPumpRunning,
        string? backgroundOutboxPumpLastError,
        DateTimeOffset observedAtUtc)
    {
        Profile = WesProtocolText.RequireIdentifier(
            profile,
            nameof(profile));
        ProtocolVersion = WesProtocolText.RequireIdentifier(
            protocolVersion,
            nameof(protocolVersion));
        _ = WesProtocolText.RequireVersion(
            ProtocolVersion,
            nameof(protocolVersion));
        if (schemaVersion < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(schemaVersion));
        }

        ServerInstanceId = WesProtocolText.RequireIdentifier(
            serverInstanceId,
            nameof(serverInstanceId));
        if ((!backgroundOutboxPumpSupported
                && (backgroundOutboxPumpRunning
                    || backgroundOutboxPumpLastError is not null))
            || (backgroundOutboxPumpLastError is { } error
                && (error.Length > 512
                    || error.Any(char.IsControl))))
        {
            throw new ArgumentException(
                "WES 系统状态中的后台 outbox pump 字段不一致或错误文本非法。");
        }

        if (observedAtUtc == default)
        {
            throw new ArgumentException(
                "WES 系统状态观测时间不能是默认值。",
                nameof(observedAtUtc));
        }

        this.Profile = Profile;
        this.ProtocolVersion = ProtocolVersion;
        this.SchemaVersion = schemaVersion;
        this.ServerInstanceId = ServerInstanceId;
        this.BackgroundOutboxPumpSupported =
            backgroundOutboxPumpSupported;
        this.BackgroundOutboxPumpRunning =
            backgroundOutboxPumpRunning;
        this.BackgroundOutboxPumpLastError =
            backgroundOutboxPumpLastError;
        ObservedAtUtc = observedAtUtc.ToUniversalTime();
    }

    public string Profile { get; }

    public string ProtocolVersion { get; }

    public int SchemaVersion { get; }

    public string ServerInstanceId { get; }

    public bool BackgroundOutboxPumpSupported { get; }

    public bool BackgroundOutboxPumpRunning { get; }

    public string? BackgroundOutboxPumpLastError { get; }

    public DateTimeOffset ObservedAtUtc { get; }
}

public sealed record WesLoopbackServerOptions
{
    public string Prefix { get; init; } = "http://127.0.0.1:5199/";

    public int MaxRequestBodyBytes { get; init; } = 256 * 1024;

    public string Profile { get; init; } = "DevelopmentLoopback";

    public IReadOnlyList<string> AdditionalFeatures { get; init; } =
        Array.Empty<string>();

}

/// <summary>
/// 本机开发用 WES HTTP 入口。只允许绑定 IPv4/IPv6 回环地址。
/// </summary>
/// <remarks>
/// 该类型实现 WES 最小 HTTP 链路；TLS/OIDC/mTLS、TCP/UDP/gRPC 不在本实现内。
/// ADR-0010 仍为 Proposed。
/// </remarks>
public sealed class WesLoopbackHttpServer : IAsyncDisposable
{
    public const int MaxConcurrentRequests = 256;
    public const int MaxConcurrentRequestsPerPrincipal = 32;

    private const int MaxCorrelationIdLength = 128;
    private const int MaxAdditionalFeatures = 32;
    private const int MaxResponseBytes = 8 * 1024 * 1024;

    private static readonly string[] BaseFeatures =
    {
        "tasks:create",
        "tasks:cancel",
        "tasks:read",
        "robots:read",
        "metrics:read",
        "idempotency:file",
        "outbox:transactional",
        WesFeatureNames.AtomicObservation,
        WesFeatureNames.RobotWaitingMetadata,
        WesFeatureNames.RobotExecutionRetry,
        WesFeatureNames.RobotDeadlockMetadata,
        WesFeatureNames.SystemStatus,
    };

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly WesLoopbackServerOptions _options;
    private readonly IReadOnlyList<string> _additionalFeatures;
    private readonly WesIngressService _ingress;
    private readonly IWesReliabilityStore _store;
    private readonly WesOutboxDispatcher _dispatcher;
    private readonly bool _ownsDispatcher;
    private readonly WesOutboxPump? _backgroundOutboxPump;
    private readonly IWesApplicationPort _application;
    private readonly HttpListener _listener = new();
    private readonly object _lifecycleGate = new();
    private readonly ConcurrentDictionary<string, PrincipalRequestQuota>
        _principalQuotas = new(StringComparer.Ordinal);
    // 随机不透明标识：只关联一次监听器生命周期，不包含主机名、路径或进程信息。
    private readonly string _serverInstanceId = Guid.NewGuid().ToString("N");
    private readonly CancellationTokenSource _stop = new();
    private readonly ConcurrentDictionary<long, Task> _requestTasks = new();
    private Task? _acceptLoop;
    private long _requestTaskSequence;
    private string? _lastLoopError;
    private string? _lastRequestError;
    private bool _started;
    private bool _stopped;
    private bool _disposed;

    public WesLoopbackHttpServer(
        WesLoopbackServerOptions options,
        IWesReliabilityStore store,
        IWesApplicationPort application,
        Func<string, RobotSim.Core.Sites.StationKind?> stationLookup,
        WesOutboxDispatcher? dispatcher = null,
        WesOutboxPump? backgroundOutboxPump = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(application);
        ArgumentNullException.ThrowIfNull(stationLookup);

        ValidateLoopbackPrefix(options);
        if (options.MaxRequestBodyBytes <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                options.MaxRequestBodyBytes,
                "WES 请求体上限必须为正数。");
        }

        _additionalFeatures = ValidateAdditionalFeatures(options);
        _options = options;
        _store = store;
        _application = application;
        _ingress = new WesIngressService(store, stationLookup);
        _ownsDispatcher = dispatcher is null;
        _dispatcher = dispatcher ?? new WesOutboxDispatcher(store, application);
        _backgroundOutboxPump = backgroundOutboxPump;
        try
        {
            if (_backgroundOutboxPump is { } pump &&
                !ReferenceEquals(pump.Dispatcher, _dispatcher))
            {
                throw new ArgumentException(
                    "WES 后台 outbox pump 必须绑定当前 HTTP 服务的同一 Dispatcher。",
                    nameof(backgroundOutboxPump));
            }

            _listener.Prefixes.Add(options.Prefix);
        }
        catch (Exception failure)
        {
            var cleanupFailures = new List<Exception>();
            if (_ownsDispatcher)
            {
                try
                {
                    _dispatcher.Dispose();
                }
                catch (Exception cleanupFailure)
                {
                    cleanupFailures.Add(cleanupFailure);
                }
            }

            try
            {
                _listener.Close();
            }
            catch (Exception cleanupFailure)
            {
                cleanupFailures.Add(cleanupFailure);
            }

            try
            {
                _stop.Dispose();
            }
            catch (Exception cleanupFailure)
            {
                cleanupFailures.Add(cleanupFailure);
            }

            if (cleanupFailures.Count > 0)
            {
                throw new AggregateException(
                    "WES HTTP 服务构造失败且资源清理未完全成功。",
                    new[] { failure }.Concat(cleanupFailures));
            }

            throw;
        }
    }

    public string Profile => _options.Profile;

    public string Prefix => _options.Prefix;

    public string ServerInstanceId => _serverInstanceId;

    public bool IsListening => _listener.IsListening;

    public string? LastLoopError => Volatile.Read(ref _lastLoopError);

    public string? LastRequestError => Volatile.Read(ref _lastRequestError);

    public bool IsRunning
    {
        get
        {
            lock (_lifecycleGate)
            {
                return !_disposed
                    && !_stopped
                    && _acceptLoop is { IsCompleted: false }
                    && _listener.IsListening;
            }
        }
    }

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lifecycleGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_stopped)
            {
                throw new InvalidOperationException(
                    "WES HTTP 回环服务已停止，不能重新启动。");
            }

            if (_started)
            {
                if (_acceptLoop is null || _acceptLoop.IsCompleted)
                {
                    throw new InvalidOperationException(
                        "WES HTTP 回环服务后台循环已意外结束。");
                }

                return;
            }

            _listener.Start();
            _started = true;
            _acceptLoop = Task.Run(() => RunAcceptLoopAsync(_stop.Token));
        }

        await Task.CompletedTask;
    }

    public async Task StopAsync()
    {
        Exception? shutdownFailure = null;
        Task? acceptLoop;
        lock (_lifecycleGate)
        {
            if (!_stopped)
            {
                _stopped = true;
                if (!_stop.IsCancellationRequested)
                {
                    try
                    {
                        _stop.Cancel();
                    }
                    catch (Exception ex)
                    {
                        shutdownFailure = CombineShutdownFailure(
                            shutdownFailure,
                            ex);
                    }
                }
            }

            shutdownFailure = TryStopHttpListener(shutdownFailure);
            acceptLoop = _acceptLoop;
        }

        if (acceptLoop is not null)
        {
            try
            {
                await acceptLoop;
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                shutdownFailure = CombineShutdownFailure(
                    shutdownFailure,
                    ex);
            }
        }

        Task[] requestTasks = _requestTasks.Values.ToArray();
        try
        {
            if (requestTasks.Length > 0)
            {
                await Task.WhenAll(requestTasks);
            }
        }
        catch (Exception ex)
        {
            shutdownFailure = CombineShutdownFailure(
                shutdownFailure,
                ex);
        }
        finally
        {
            _requestTasks.Clear();
        }

        if (shutdownFailure is not null)
        {
            System.Runtime.ExceptionServices
                .ExceptionDispatchInfo
                .Capture(shutdownFailure)
                .Throw();
        }
    }

    private static Exception CombineShutdownFailure(
        Exception? existing,
        Exception next) =>
        existing is null
            ? next
            : new AggregateException(existing, next);

    private Exception? TryStopHttpListener(Exception? shutdownFailure)
    {
        if (!_started || !_listener.IsListening)
        {
            return shutdownFailure;
        }

        try
        {
            _listener.Stop();
            return shutdownFailure;
        }
        catch (Exception stopFailure)
        {
            shutdownFailure = CombineShutdownFailure(
                shutdownFailure,
                stopFailure);
            try
            {
                _listener.Abort();
            }
            catch (Exception abortFailure)
            {
                shutdownFailure = CombineShutdownFailure(
                    shutdownFailure,
                    abortFailure);
            }

            return shutdownFailure;
        }
    }

    public async ValueTask DisposeAsync()
    {
        bool disposeResources;
        lock (_lifecycleGate)
        {
            disposeResources = !_disposed;
        }

        if (!disposeResources)
        {
            return;
        }

        await StopAsync();
        List<Exception>? failures = null;
        lock (_lifecycleGate)
        {
            if (!_disposed)
            {
                if (_ownsDispatcher)
                {
                    TryDisposeResource(
                        _dispatcher.Dispose,
                        "WES HTTP dispatcher",
                        ref failures);
                }

                TryDisposeResource(
                    _listener.Close,
                    "WES HTTP listener",
                    ref failures);
                TryDisposeResource(
                    _stop.Dispose,
                    "WES HTTP stop token",
                    ref failures);
                foreach ((string principalId, PrincipalRequestQuota quota) in
                         _principalQuotas.ToArray())
                {
                    try
                    {
                        quota.Dispose();
                        _principalQuotas.TryRemove(principalId, out _);
                    }
                    catch (Exception exception)
                    {
                        (failures ??= new List<Exception>()).Add(
                            new InvalidOperationException(
                                $"WES HTTP principal {principalId} 配额释放失败。",
                                exception));
                    }
                }

                _disposed = failures is null
                    && _principalQuotas.IsEmpty;
            }
        }

        if (failures is { Count: > 0 })
        {
            throw new AggregateException(
                "WES HTTP 服务释放未完全成功。",
                failures);
        }
    }

    private static void TryDisposeResource(
        Action dispose,
        string resourceName,
        ref List<Exception>? failures)
    {
        try
        {
            dispose();
        }
        catch (Exception exception)
        {
            (failures ??= new List<Exception>()).Add(
                new InvalidOperationException(
                    $"{resourceName} 释放失败。",
                    exception));
        }
    }

    private async Task AcceptLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            HttpListenerContext? context;
            try
            {
                context = await _listener.GetContextAsync()
                    .WaitAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (ObjectDisposedException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (HttpListenerException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }

            if (_requestTasks.Count >= MaxConcurrentRequests)
            {
                try
                {
                    context.Response.StatusCode =
                        (int)HttpStatusCode.ServiceUnavailable;
                    context.Response.Close();
                }
                catch (Exception)
                {
                }

                Volatile.Write(
                    ref _lastRequestError,
                    "WES HTTP 并发请求数量超过上限。");
                continue;
            }

            TrackRequest(
                context,
                cancellationToken);
        }
    }

    private void TrackRequest(
        HttpListenerContext context,
        CancellationToken cancellationToken)
    {
        long sequence;
        try
        {
            sequence = NextRequestTaskSequence();
        }
        catch
        {
            try
            {
                context.Response.Abort();
            }
            catch (Exception)
            {
            }

            throw;
        }

        Task task = Task.Run(
            () => HandleContextSafelyAsync(
                context,
                cancellationToken),
            CancellationToken.None);
        _requestTasks[sequence] = task;
        _ = task.ContinueWith(
            completedTask => _requestTasks.TryRemove(sequence, out _),
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private long NextRequestTaskSequence()
    {
        while (true)
        {
            long current = Volatile.Read(ref _requestTaskSequence);
            if (current == long.MaxValue)
            {
                throw new InvalidOperationException(
                    "WES HTTP 请求任务序号已达到可表示上限。");
            }

            long next = current + 1;
            if (Interlocked.CompareExchange(
                    ref _requestTaskSequence,
                    next,
                    current) == current)
            {
                return next;
            }
        }
    }

    private async Task RunAcceptLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            await AcceptLoopAsync(cancellationToken);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            Volatile.Write(
                ref _lastLoopError,
                WesTransportLifecycleValidation.FormatLoopError(ex));
            throw;
        }
    }

    private async Task HandleContextSafelyAsync(
        HttpListenerContext context,
        CancellationToken cancellationToken)
    {
        string correlationId = "unknown";
        try
        {
            correlationId = ReadCorrelationId(context.Request);
            await HandleContextAsync(context, correlationId, cancellationToken);
        }
        catch (WesHttpException ex)
        {
            await TryWriteErrorAsync(
                context.Response,
                ex.StatusCode,
                ex.Code,
                ex.Message,
                ex.Retryable,
                ex.RequestId,
                correlationId,
                ex.RetryAfterMs,
                cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            Volatile.Write(
                ref _lastRequestError,
                WesTransportLifecycleValidation.FormatLoopError(ex));
            await TryWriteErrorAsync(
                context.Response,
                HttpStatusCode.InternalServerError,
                WesErrorCodes.InternalError,
                "内部错误。",
                retryable: false,
                requestId: null,
                correlationId,
                retryAfterMs: null,
                cancellationToken);
        }
        finally
        {
            try
            {
                context.Response.Close();
            }
            catch (Exception)
            {
            }
        }
    }

    private static async Task TryWriteErrorAsync(
        HttpListenerResponse response,
        HttpStatusCode statusCode,
        string errorCode,
        string message,
        bool retryable,
        string? requestId,
        string correlationId,
        int? retryAfterMs,
        CancellationToken cancellationToken)
    {
        try
        {
            await WriteErrorAsync(
                response,
                statusCode,
                errorCode,
                message,
                retryable,
                requestId,
                correlationId,
                retryAfterMs,
                cancellationToken);
        }
        catch (Exception)
        {
            // The peer may already be disconnected or the listener may be
            // stopping; the accept loop must remain available for shutdown.
        }
    }

    private async Task HandleContextAsync(
        HttpListenerContext context,
        string correlationId,
        CancellationToken cancellationToken)
    {
        HttpListenerRequest request = context.Request;
        string path = request.Url?.AbsolutePath.TrimEnd('/') ?? string.Empty;

        if (request.HttpMethod == "GET"
            && path == "/api/v1/system/capabilities")
        {
            await WriteJsonAsync(
                context.Response,
                HttpStatusCode.OK,
                CreateCapabilities(),
                cancellationToken);
            return;
        }

        if (request.HttpMethod == "GET"
            && path == "/api/v1/system/status")
        {
            await WriteJsonAsync(
                context.Response,
                HttpStatusCode.OK,
                CreateSystemStatus(),
                cancellationToken);
            return;
        }

        WesAuthenticatedPrincipal principal = ResolveDevelopmentPrincipal();
        (int protocolMajor, int protocolMinor) =
            ReadProtocolVersionHeader(request);
        int schemaVersion = ReadRequiredIntHeader(request, "X-Schema-Version");
        using WesPrincipalRequestLease quotaLease =
            AcquirePrincipalQuota(
                principal.PrincipalId,
                request.HttpMethod,
                path);

        if (request.HttpMethod == "POST" && path == "/api/v1/tasks")
        {
            ValidateContentType(request);
            string? idempotencyKey =
                ReadOptionalSingleHeader(request, "Idempotency-Key");
            string body = await ReadBodyAsync(
                request,
                _options.MaxRequestBodyBytes,
                cancellationToken);
            WesExternalTaskRequest? taskRequest;
            try
            {
                taskRequest = JsonSerializer.Deserialize<WesExternalTaskRequest>(
                    body,
                    JsonOptions);
            }
            catch (JsonException)
            {
                throw new WesHttpException(
                    HttpStatusCode.BadRequest,
                    WesErrorCodes.InvalidRequest,
                    "JSON 请求体格式错误。",
                    requestId: null);
            }

            if (taskRequest is null)
            {
                throw new WesHttpException(
                    HttpStatusCode.BadRequest,
                    WesErrorCodes.InvalidRequest,
                    "请求体不能为空。",
                    requestId: null);
            }

            WesIngressResult result = await _ingress.SubmitCreateAsync(
                taskRequest,
                principal,
                idempotencyKey,
                protocolMajor,
                protocolMinor,
                schemaVersion,
                DateTimeOffset.UtcNow,
                cancellationToken);
            await WriteIngressResultAsync(
                context.Response,
                result,
                principal.PrincipalId,
                WesOperation.CreateTask,
                taskRequest.RequestId,
                correlationId,
                cancellationToken);
            return;
        }

        const string tasksPrefix = "/api/v1/tasks/";
        if (path.StartsWith(tasksPrefix, StringComparison.Ordinal)
            && request.HttpMethod == "DELETE")
        {
            string externalTaskId = DecodeTaskPathSegment(
                path[tasksPrefix.Length..]);
            string? idempotencyKey =
                ReadOptionalSingleHeader(request, "Idempotency-Key");
            WesIngressResult result = await _ingress.SubmitCancelAsync(
                externalTaskId,
                idempotencyKey,
                principal,
                idempotencyKey,
                protocolMajor,
                protocolMinor,
                schemaVersion,
                DateTimeOffset.UtcNow,
                cancellationToken);
            await WriteIngressResultAsync(
                context.Response,
                result,
                principal.PrincipalId,
                WesOperation.CancelTask,
                idempotencyKey,
                correlationId,
                cancellationToken);
            return;
        }

        if (path.StartsWith(tasksPrefix, StringComparison.Ordinal)
            && request.HttpMethod == "GET")
        {
            EnsureScope(principal, WesTaskAdmissionValidator.ReadTaskScope);
            string externalTaskId = DecodeTaskPathSegment(
                path[tasksPrefix.Length..]);
            WesApplicationSnapshot snapshot = _application.CaptureSnapshot();
            WesTaskView? task = snapshot.Tasks.FirstOrDefault(
                value => string.Equals(
                    value.ExternalTaskId,
                    externalTaskId,
                    StringComparison.Ordinal) &&
                         string.Equals(
                             value.OwnerPrincipalId,
                             principal.PrincipalId,
                             StringComparison.Ordinal));
            if (task is null)
            {
                throw new WesHttpException(
                    HttpStatusCode.NotFound,
                    WesErrorCodes.TaskNotFound,
                    "外部任务不存在。",
                    requestId: null);
            }

            await WriteJsonAsync(
                context.Response,
                HttpStatusCode.OK,
                task,
                cancellationToken);
            return;
        }

        if (request.HttpMethod == "GET" && path == "/api/v1/robots")
        {
            EnsureScope(principal, WesTaskAdmissionValidator.ReadRobotsScope);
            WesObservationSnapshotView observation =
                WesObservationSnapshotView.From(
                    _application.CaptureSnapshot(),
                    principal.PrincipalId);
            await WriteJsonAsync(
                context.Response,
                HttpStatusCode.OK,
                observation.Robots,
                cancellationToken);
            return;
        }

        if (request.HttpMethod == "GET"
            && path == "/api/v1/observations/snapshot")
        {
            EnsureScope(principal, WesTaskAdmissionValidator.ReadTaskScope);
            EnsureScope(principal, WesTaskAdmissionValidator.ReadRobotsScope);
            WesApplicationSnapshot snapshot = _application.CaptureSnapshot();
            await WriteJsonAsync(
                context.Response,
                HttpStatusCode.OK,
                WesObservationSnapshotView.From(
                    snapshot,
                    principal.PrincipalId),
                cancellationToken);
            return;
        }

        if (request.HttpMethod == "GET" && path == "/api/v1/metrics/summary")
        {
            EnsureScope(principal, WesTaskAdmissionValidator.ReadMetricsScope);
            WesApplicationSnapshot snapshot = _application.CaptureSnapshot();
            await WriteJsonAsync(
                context.Response,
                HttpStatusCode.OK,
                WesMetricsSummaryView.From(
                    snapshot.Metrics,
                    snapshot.SceneGeneration),
                cancellationToken);
            return;
        }

        throw new WesHttpException(
            WesErrorCatalog.GetStatus(WesErrorCodes.InvalidRequest),
            WesErrorCodes.InvalidRequest,
            "未知接口。",
            requestId: null);
    }

    private async Task WriteIngressResultAsync(
        HttpListenerResponse response,
        WesIngressResult ingress,
        string principalId,
        WesOperation operation,
        string? requestId,
        string correlationId,
        CancellationToken cancellationToken)
    {
        if (!ingress.Admitted || ingress.Claim is null)
        {
            (HttpStatusCode status, string effectiveRequestId) =
                MapErrorStatus(ingress.Code, requestId);
            int? retryAfter = ingress.Code == WesErrorCodes.QueueCapacityExceeded
                ? 1000
                : null;
            await WriteErrorAsync(
                response,
                status,
                ingress.Code,
                ingress.Message ?? "请求被拒绝。",
                ingress.Retryable,
                effectiveRequestId,
                correlationId,
                retryAfter,
                cancellationToken);
            return;
        }

        if (ingress.Claim.Status is WesClaimStatus.New or WesClaimStatus.InProgress)
        {
            WesDispatchBatchResult dispatch =
                await _dispatcher.ProcessPendingAsync(
                    cancellationToken: cancellationToken);
            if (dispatch.Failed > 0)
            {
                string requestLabel = requestId ?? "-";
                string reasons = dispatch.FailureReasons.Count == 0
                    ? "未返回诊断。"
                    : string.Join(
                        "; ",
                        dispatch.FailureReasons.Take(8)) +
                      (dispatch.FailureReasons.Count > 8
                          ? $"；另有 {dispatch.FailureReasons.Count - 8} 条"
                          : string.Empty);
                Volatile.Write(
                    ref _lastRequestError,
                    WesTransportLifecycleValidation.FormatDiagnostic(
                        $"WES {operation} request {requestLabel} " +
                        $"派发失败 {dispatch.Failed} 条：{reasons}",
                        "WES outbox 派发失败。"));
            }
        }

        WesIdempotencyRecord? record = requestId is null
            ? null
            : await _store.GetRecordAsync(
                principalId,
                operation,
                requestId,
                cancellationToken);
        if (record is null)
        {
            throw new WesHttpException(
                HttpStatusCode.ServiceUnavailable,
                WesErrorCodes.CommandResultUnknown,
                "命令已持久受理，但结果暂不可查询。",
                requestId,
                retryable: true,
                retryAfterMs: 1000);
        }

        if (record.State == WesIdempotencyState.InProgress)
        {
            throw new WesHttpException(
                HttpStatusCode.ServiceUnavailable,
                WesErrorCodes.CommandResultUnknown,
                "命令仍在处理中。",
                requestId,
                retryable: true,
                retryAfterMs: 1000);
        }

        HttpStatusCode successStatus = operation == WesOperation.CreateTask
            ? HttpStatusCode.Created
            : HttpStatusCode.OK;
        if (record.State == WesIdempotencyState.Accepted)
        {
            await WriteJsonAsync(
                response,
                successStatus,
                new WesCommandResponse(
                    true,
                    record.Code,
                    record.Message,
                    record.Retryable,
                    requestId,
                    record.RcsTaskId,
                    DateTimeOffset.UtcNow,
                    correlationId),
                cancellationToken);
            return;
        }

        (HttpStatusCode errorStatus, _) = MapErrorStatus(record.Code, requestId);
        await WriteErrorAsync(
            response,
            errorStatus,
            record.Code,
            record.Message,
            record.Retryable,
            requestId,
            correlationId,
            retryAfterMs: record.Retryable ? 1000 : null,
            cancellationToken: cancellationToken);
    }

    private WesCapabilitiesResponse CreateCapabilities() =>
        new(
            _options.Profile,
            "1.0",
            "1.0",
            new[] { WesTaskAdmissionValidator.SupportedSchemaVersion },
            BaseFeatures
                .Concat(
                    _additionalFeatures)
                .Concat(
                    _backgroundOutboxPump is not null
                        ? new[]
                        {
                            WesFeatureNames.OutboxBackgroundConsumption,
                        }
                        : Array.Empty<string>())
                .ToArray(),
            _options.Profile == "DevelopmentLoopback"
                ? new[] { "DevelopmentLoopbackAnonymous" }
                : Array.Empty<string>(),
            _serverInstanceId);

    private WesSystemStatusResponse CreateSystemStatus() =>
        new(
            _options.Profile,
            "1.0",
            WesTaskAdmissionValidator.SupportedSchemaVersion,
            _serverInstanceId,
            _backgroundOutboxPump is not null,
            _backgroundOutboxPump?.IsRunning == true,
            _backgroundOutboxPump?.LastError,
            DateTimeOffset.UtcNow);

    private static WesAuthenticatedPrincipal ResolveDevelopmentPrincipal()
    {
        return new WesAuthenticatedPrincipal(
            "development-loopback",
            new HashSet<string>(
                new[]
                {
                    WesTaskAdmissionValidator.CreateTaskScope,
                    WesTaskAdmissionValidator.ReadTaskScope,
                    WesTaskAdmissionValidator.ReadRobotsScope,
                    WesTaskAdmissionValidator.ReadMetricsScope,
                },
                StringComparer.Ordinal));
    }

    private WesPrincipalRequestLease AcquirePrincipalQuota(
        string principalId,
        string method,
        string path)
    {
        PrincipalRequestQuota quota =
            _principalQuotas.GetOrAdd(
                principalId,
                _ => new PrincipalRequestQuota(
                    MaxConcurrentRequestsPerPrincipal));
        SemaphoreSlim gate = !string.Equals(
                method,
                "POST",
                StringComparison.Ordinal)
            ? string.Equals(
                    method,
                    "DELETE",
                    StringComparison.Ordinal) &&
                path.StartsWith(
                    "/api/v1/tasks/",
                    StringComparison.Ordinal)
                ? quota.Cancel
                : quota.Read
            : string.Equals(
                    path,
                    "/api/v1/tasks",
                    StringComparison.Ordinal)
                ? quota.Create
                : quota.Read;
        if (!gate.Wait(0))
        {
            throw new WesHttpException(
                HttpStatusCode.TooManyRequests,
                WesErrorCodes.RateLimited,
                "当前主体的并发请求超过上限。",
                requestId: null,
                retryable: true,
                retryAfterMs: 1000);
        }

        return new WesPrincipalRequestLease(gate);
    }

    private sealed class PrincipalRequestQuota : IDisposable
    {
        public PrincipalRequestQuota(int capacity)
        {
            Create = new SemaphoreSlim(capacity, capacity);
            Cancel = new SemaphoreSlim(capacity, capacity);
            Read = new SemaphoreSlim(capacity, capacity);
        }

        public SemaphoreSlim Create { get; }

        public SemaphoreSlim Cancel { get; }

        public SemaphoreSlim Read { get; }

        public void Dispose()
        {
            Create.Dispose();
            Cancel.Dispose();
            Read.Dispose();
        }
    }

    private sealed class WesPrincipalRequestLease(
        SemaphoreSlim gate) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
            {
                gate.Release();
            }
        }
    }

    private static void EnsureScope(
        WesAuthenticatedPrincipal principal,
        string requiredScope)
    {
        if (principal.Scopes is null
            || !principal.Scopes.Contains(requiredScope))
        {
            throw new WesHttpException(
                HttpStatusCode.Forbidden,
                WesErrorCodes.Forbidden,
                $"缺少所需 scope：{requiredScope}。",
                requestId: null);
        }
    }

    private static void ValidateLoopbackPrefix(WesLoopbackServerOptions options)
    {
        if (!string.Equals(
                options.Profile,
                "DevelopmentLoopback",
                StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                "当前实现只允许 DevelopmentLoopback profile。");
        }

        if (!Uri.TryCreate(options.Prefix, UriKind.Absolute, out Uri? uri)
            || uri.Scheme != Uri.UriSchemeHttp
            || !(string.Equals(uri.Host, "127.0.0.1", StringComparison.Ordinal)
                || string.Equals(uri.Host, "::1", StringComparison.Ordinal)))
        {
            throw new ArgumentException(
                "WES 开发 profile 只能绑定 127.0.0.1 或 ::1。",
                nameof(options));
        }

    }

    private static IReadOnlyList<string> ValidateAdditionalFeatures(
        WesLoopbackServerOptions options)
    {
        string[] additional =
            options.AdditionalFeatures?.ToArray()
            ?? Array.Empty<string>();
        if (additional.Length > MaxAdditionalFeatures)
        {
            throw new ArgumentException(
                $"WES 附加能力不能超过 {MaxAdditionalFeatures} 项。",
                nameof(options));
        }

        var reserved = new HashSet<string>(
            BaseFeatures,
            StringComparer.Ordinal)
        {
            WesFeatureNames.OutboxBackgroundConsumption,
        };

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string feature in additional)
        {
            if (!WesProtocolText.IsIdentifier(feature))
            {
                throw new ArgumentException(
                    "WES 附加能力必须是非空、规范化且最多 128 字符的协议标识。",
                    nameof(options));
            }

            if (!seen.Add(feature))
            {
                throw new ArgumentException(
                    $"WES 附加能力重复：{feature}。",
                    nameof(options));
            }

            if (reserved.Contains(feature))
            {
                throw new ArgumentException(
                    $"WES 附加能力不能与基础能力重复：{feature}。",
                    nameof(options));
            }
        }

        return Array.AsReadOnly(additional);
    }

    private static int ReadRequiredIntHeader(
        HttpListenerRequest request,
        string name)
    {
        string? text = ReadOptionalSingleHeader(request, name);
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new WesHttpException(
                HttpStatusCode.BadRequest,
                WesErrorCodes.VersionNegotiationRequired,
                $"缺少 {name}。",
                requestId: null,
                retryable: true);
        }

        if (!int.TryParse(
                text.Trim(),
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out int value))
        {
            throw new WesHttpException(
                HttpStatusCode.BadRequest,
                WesErrorCodes.InvalidRequest,
                $"{name} 必须是整数。",
                requestId: null);
        }

        return value;
    }

    private static (int Major, int Minor) ReadProtocolVersionHeader(
        HttpListenerRequest request)
    {
        string? text = ReadOptionalSingleHeader(
            request,
            "X-Protocol-Version");
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new WesHttpException(
                HttpStatusCode.BadRequest,
                WesErrorCodes.VersionNegotiationRequired,
                "缺少 X-Protocol-Version。",
                requestId: null,
                retryable: true);
        }

        string[] parts = text.Trim().Split('.');
        int minor = 0;
        if (parts.Length is < 1 or > 2
            || !int.TryParse(
                parts[0],
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out int major)
            || (parts.Length == 2
                && !int.TryParse(
                    parts[1],
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out minor)))
        {
            throw new WesHttpException(
                HttpStatusCode.BadRequest,
                WesErrorCodes.InvalidRequest,
                "X-Protocol-Version 格式必须为 major[.minor]。",
                requestId: null);
        }

        return (major, minor);
    }

    private static void ValidateContentType(HttpListenerRequest request)
    {
        string? contentType = ReadOptionalSingleHeader(
            request,
            "Content-Type");
        int parameterIndex = contentType?.IndexOf(';') ?? -1;
        string mediaType = (parameterIndex >= 0
                ? contentType![..parameterIndex]
                : contentType ?? string.Empty)
            .Trim();
        if (!string.Equals(
                mediaType,
                "application/json",
                StringComparison.OrdinalIgnoreCase))
        {
            throw new WesHttpException(
                HttpStatusCode.UnsupportedMediaType,
                WesErrorCodes.UnsupportedMediaType,
                "Content-Type 必须为 application/json。",
                requestId: null);
        }
    }

    private static async Task<string> ReadBodyAsync(
        HttpListenerRequest request,
        int maxBytes,
        CancellationToken cancellationToken)
    {
        if (request.ContentLength64 > maxBytes)
        {
            throw new WesHttpException(
                HttpStatusCode.RequestEntityTooLarge,
                WesErrorCodes.MessageTooLarge,
                "请求体超过大小上限。",
                requestId: null);
        }

        using var output = new MemoryStream();
        byte[] buffer = new byte[8192];
        int total = 0;
        int read;
        while ((read = await request.InputStream.ReadAsync(
                   buffer.AsMemory(0, buffer.Length),
                   cancellationToken)) > 0)
        {
            total += read;
            if (total > maxBytes)
            {
                throw new WesHttpException(
                    HttpStatusCode.RequestEntityTooLarge,
                    WesErrorCodes.MessageTooLarge,
                    "请求体超过大小上限。",
                    requestId: null);
            }

            output.Write(buffer, 0, read);
        }

        try
        {
            return new UTF8Encoding(
                    encoderShouldEmitUTF8Identifier: false,
                    throwOnInvalidBytes: true)
                .GetString(
                    output.GetBuffer(),
                    0,
                    checked((int)output.Length));
        }
        catch (DecoderFallbackException)
        {
            throw new WesHttpException(
                HttpStatusCode.BadRequest,
                WesErrorCodes.InvalidRequest,
                "请求体不是有效 UTF-8。",
                requestId: null);
        }
    }

    private static string ReadCorrelationId(HttpListenerRequest request)
    {
        string[]? values =
            request.Headers.GetValues("X-Correlation-Id");
        string? candidate =
            values is { Length: 1 } ? values[0] : null;
        return !WesProtocolText.IsIdentifier(candidate)
            || candidate!.Length > MaxCorrelationIdLength
                ? Guid.NewGuid().ToString("N")
                : candidate!.Trim();
    }

    private static string? ReadOptionalSingleHeader(
        HttpListenerRequest request,
        string name)
    {
        string[]? values = request.Headers.GetValues(name);
        if (values is null || values.Length == 0)
        {
            return null;
        }

        if (values.Length != 1)
        {
            throw new WesHttpException(
                HttpStatusCode.BadRequest,
                WesErrorCodes.InvalidRequest,
                $"请求头 {name} 只能出现一次。",
                requestId: null);
        }

        return values[0];
    }

    private static string DecodeTaskPathSegment(string value)
    {
        try
        {
            return Uri.UnescapeDataString(value);
        }
        catch (UriFormatException exception)
        {
            throw new WesHttpException(
                HttpStatusCode.BadRequest,
                WesErrorCodes.InvalidRequest,
                "任务路径包含无效百分号编码。",
                requestId: null,
                innerException: exception);
        }
    }

    private static (HttpStatusCode Status, string RequestId) MapErrorStatus(
        string code,
        string? requestId) =>
        (WesErrorCatalog.GetStatus(code),
        WesProtocolText.IsIdentifier(requestId)
            ? WesProtocolText.RequireIdentifier(
                requestId,
                nameof(requestId))
            : string.Empty);

    private static async Task WriteErrorAsync(
        HttpListenerResponse response,
        HttpStatusCode status,
        string code,
        string message,
        bool retryable,
        string? requestId,
        string correlationId,
        int? retryAfterMs,
        CancellationToken cancellationToken)
    {
        if (retryable)
        {
            retryAfterMs ??= 1000;
        }
        else if (retryAfterMs is not null)
        {
            throw new ArgumentException(
                "不可重试错误不得携带 Retry-After。",
                nameof(retryAfterMs));
        }

        HttpStatusCode catalogStatus = WesErrorCatalog.GetStatus(code);
        if (status != catalogStatus)
        {
            throw new ArgumentException(
                $"HTTP 状态 {status} 与错误码 {code} 的目录映射 {catalogStatus} 不一致。",
                nameof(status));
        }

        var body = new WesErrorResponse(
            code,
            message,
            retryable,
            string.IsNullOrWhiteSpace(requestId) ? null : requestId,
            correlationId,
            retryAfterMs);
        if (retryAfterMs is { } delay)
        {
            response.Headers["Retry-After"] =
                Math.Max(1, (int)Math.Ceiling(delay / 1000.0)).ToString();
        }

        await WriteJsonAsync(
            response,
            status,
            body,
            cancellationToken);
    }

    private static async Task WriteJsonAsync<T>(
        HttpListenerResponse response,
        HttpStatusCode status,
        T value,
        CancellationToken cancellationToken)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(value, JsonOptions);
        if (bytes.Length > MaxResponseBytes)
        {
            throw new InvalidOperationException(
                $"WES HTTP 响应超过 {MaxResponseBytes} 字节上限。");
        }

        response.StatusCode = (int)status;
        response.ContentType = "application/json; charset=utf-8";
        response.ContentEncoding = Encoding.UTF8;
        response.ContentLength64 = bytes.Length;
        try
        {
            await response.OutputStream.WriteAsync(
                bytes.AsMemory(),
                cancellationToken);
        }
        catch
        {
            try
            {
                response.Abort();
            }
            catch
            {
            }

            throw;
        }
    }

    private sealed class WesHttpException : Exception
    {
        public WesHttpException(
            HttpStatusCode statusCode,
            string code,
            string message,
            string? requestId,
            bool retryable = false,
            int? retryAfterMs = null,
            Exception? innerException = null)
            : base(message, innerException)
        {
            HttpStatusCode catalogStatus = WesErrorCatalog.GetStatus(code);
            if (statusCode != catalogStatus)
            {
                throw new ArgumentException(
                    $"HTTP 状态 {statusCode} 与错误码 {code} 的目录映射 {catalogStatus} 不一致。",
                    nameof(statusCode));
            }

            if (!WesErrorCatalog.IsRetryabilityCompatible(code, retryable))
            {
                throw new ArgumentException(
                    "错误码的可重试语义与错误目录不一致。",
                    nameof(retryable));
            }

            if (retryAfterMs is <= 0)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(retryAfterMs),
                    retryAfterMs,
                    "Retry-After 必须为正数。");
            }

            if (!retryable && retryAfterMs is not null)
            {
                throw new ArgumentException(
                    "不可重试错误不得携带 Retry-After。",
                    nameof(retryAfterMs));
            }

            StatusCode = statusCode;
            Code = code;
            RequestId = requestId;
            Retryable = retryable;
            RetryAfterMs = retryAfterMs;
        }

        public HttpStatusCode StatusCode { get; }

        public string Code { get; }

        public string? RequestId { get; }

        public bool Retryable { get; }

        public int? RetryAfterMs { get; }
    }
}
