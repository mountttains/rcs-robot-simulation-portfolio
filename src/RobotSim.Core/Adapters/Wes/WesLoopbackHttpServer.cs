using System.Net;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RobotSim.Core.Adapters.Wes;

public sealed record WesErrorResponse(
    string ErrorCode,
    string Message,
    bool Retryable,
    string? RequestId,
    string CorrelationId,
    int? RetryAfterMs);

public sealed record WesCommandResponse(
    bool Accepted,
    string Code,
    string Message,
    bool Retryable,
    string? RequestId,
    string? RcsTaskId,
    DateTimeOffset ReceivedAt,
    string CorrelationId);

public sealed record WesCapabilitiesResponse(
    string Profile,
    string MinProtocolVersion,
    string MaxProtocolVersion,
    IReadOnlyList<int> SupportedSchemaVersions,
    IReadOnlyList<string> Features,
    IReadOnlyList<string> AuthenticationProfiles,
    string ServerInstanceId);

public sealed record WesLoopbackServerOptions
{
    public string Prefix { get; init; } = "http://127.0.0.1:5199/";

    public int MaxRequestBodyBytes { get; init; } = 256 * 1024;

    public string Profile { get; init; } = "DevelopmentLoopback";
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
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly WesLoopbackServerOptions _options;
    private readonly WesIngressService _ingress;
    private readonly IWesReliabilityStore _store;
    private readonly WesOutboxDispatcher _dispatcher;
    private readonly IWesApplicationPort _application;
    private readonly HttpListener _listener = new();
    private readonly string _serverInstanceId = Guid.NewGuid().ToString("N");
    private readonly CancellationTokenSource _stop = new();
    private Task? _acceptLoop;

    public WesLoopbackHttpServer(
        WesLoopbackServerOptions options,
        IWesReliabilityStore store,
        IWesApplicationPort application,
        Func<string, RobotSim.Core.Sites.StationKind?> stationLookup,
        WesOutboxDispatcher? dispatcher = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(application);
        ArgumentNullException.ThrowIfNull(stationLookup);

        ValidateLoopbackPrefix(options);
        _options = options;
        _store = store;
        _application = application;
        _ingress = new WesIngressService(store, stationLookup);
        _dispatcher = dispatcher ?? new WesOutboxDispatcher(store, application);
        _listener.Prefixes.Add(options.Prefix);
    }

    public string Profile => _options.Profile;

    public string Prefix => _options.Prefix;

    public bool IsListening => _listener.IsListening;

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        if (_listener.IsListening)
        {
            return;
        }

        _listener.Start();
        _acceptLoop = Task.Run(() => AcceptLoopAsync(_stop.Token));
        await Task.CompletedTask;
    }

    public async Task StopAsync()
    {
        if (!_stop.IsCancellationRequested)
        {
            _stop.Cancel();
        }

        if (_listener.IsListening)
        {
            _listener.Stop();
        }

        if (_acceptLoop is not null)
        {
            try
            {
                await _acceptLoop;
            }
            catch (OperationCanceledException)
            {
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        _listener.Close();
        _stop.Dispose();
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
            catch (HttpListenerException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }

            _ = Task.Run(
                () => HandleContextSafelyAsync(context, cancellationToken),
                CancellationToken.None);
        }
    }

    private async Task HandleContextSafelyAsync(
        HttpListenerContext context,
        CancellationToken cancellationToken)
    {
        string correlationId = ReadCorrelationId(context.Request);
        try
        {
            await HandleContextAsync(context, correlationId, cancellationToken);
        }
        catch (WesHttpException ex)
        {
            await WriteErrorAsync(
                context.Response,
                ex.StatusCode,
                ex.Code,
                ex.Message,
                ex.Retryable,
                ex.RequestId,
                correlationId,
                ex.RetryAfterMs);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception)
        {
            await WriteErrorAsync(
                context.Response,
                HttpStatusCode.InternalServerError,
                "INTERNAL_ERROR",
                "内部错误。",
                retryable: false,
                requestId: null,
                correlationId,
                retryAfterMs: null);
        }
        finally
        {
            try
            {
                context.Response.Close();
            }
            catch (ObjectDisposedException)
            {
            }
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
                CreateCapabilities());
            return;
        }

        WesAuthenticatedPrincipal principal = ResolveDevelopmentPrincipal();
        (int protocolMajor, int protocolMinor) =
            ReadProtocolVersionHeader(request);
        int schemaVersion = ReadRequiredIntHeader(request, "X-Schema-Version");

        if (request.HttpMethod == "POST" && path == "/api/v1/tasks")
        {
            ValidateContentType(request);
            string body = await ReadBodyAsync(request, _options.MaxRequestBodyBytes);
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
                    "INVALID_REQUEST",
                    "JSON 请求体格式错误。",
                    requestId: null);
            }

            if (taskRequest is null)
            {
                throw new WesHttpException(
                    HttpStatusCode.BadRequest,
                    "INVALID_REQUEST",
                    "请求体不能为空。",
                    requestId: null);
            }

            WesIngressResult result = await _ingress.SubmitCreateAsync(
                taskRequest,
                principal,
                request.Headers["Idempotency-Key"],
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
            string externalTaskId = Uri.UnescapeDataString(path[tasksPrefix.Length..]);
            WesIngressResult result = await _ingress.SubmitCancelAsync(
                externalTaskId,
                request.Headers["Idempotency-Key"],
                principal,
                request.Headers["Idempotency-Key"],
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
                request.Headers["Idempotency-Key"],
                correlationId,
                cancellationToken);
            return;
        }

        if (path.StartsWith(tasksPrefix, StringComparison.Ordinal)
            && request.HttpMethod == "GET")
        {
            string externalTaskId = Uri.UnescapeDataString(path[tasksPrefix.Length..]);
            WesApplicationSnapshot snapshot = _application.CaptureSnapshot();
            WesTaskView? task = snapshot.Tasks.FirstOrDefault(
                value => string.Equals(
                    value.ExternalTaskId,
                    externalTaskId,
                    StringComparison.Ordinal));
            if (task is null)
            {
                throw new WesHttpException(
                    HttpStatusCode.NotFound,
                    "TASK_NOT_FOUND",
                    "外部任务不存在。",
                    requestId: null);
            }

            await WriteJsonAsync(context.Response, HttpStatusCode.OK, task);
            return;
        }

        if (request.HttpMethod == "GET" && path == "/api/v1/robots")
        {
            await WriteJsonAsync(
                context.Response,
                HttpStatusCode.OK,
                _application.CaptureSnapshot().Robots);
            return;
        }

        if (request.HttpMethod == "GET" && path == "/api/v1/metrics/summary")
        {
            await WriteJsonAsync(
                context.Response,
                HttpStatusCode.OK,
                _application.CaptureSnapshot().Metrics);
            return;
        }

        throw new WesHttpException(
            HttpStatusCode.NotFound,
            "INVALID_REQUEST",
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
            int? retryAfter = ingress.Code == "QUEUE_CAPACITY_EXCEEDED" ? 1000 : null;
            await WriteErrorAsync(
                response,
                status,
                ingress.Code,
                ingress.Message ?? "请求被拒绝。",
                ingress.Retryable,
                effectiveRequestId,
                correlationId,
                retryAfter);
            return;
        }

        if (ingress.Claim.Status is WesClaimStatus.New or WesClaimStatus.InProgress)
        {
            await _dispatcher.ProcessPendingAsync(cancellationToken: cancellationToken);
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
                "COMMAND_RESULT_UNKNOWN",
                "命令已持久受理，但结果暂不可查询。",
                requestId,
                retryable: true,
                retryAfterMs: 1000);
        }

        if (record.State == WesIdempotencyState.InProgress)
        {
            throw new WesHttpException(
                HttpStatusCode.ServiceUnavailable,
                "COMMAND_RESULT_UNKNOWN",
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
                    correlationId));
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
            retryAfterMs: record.Retryable ? 1000 : null);
    }

    private WesCapabilitiesResponse CreateCapabilities() =>
        new(
            _options.Profile,
            "1.0",
            "1.0",
            new[] { WesTaskAdmissionValidator.SupportedSchemaVersion },
            new[]
            {
                "tasks:create",
                "tasks:cancel",
                "tasks:read",
                "robots:read",
                "metrics:read",
                "idempotency:file",
                "outbox:transactional",
            },
            _options.Profile == "DevelopmentLoopback"
                ? new[] { "DevelopmentLoopbackAnonymous" }
                : Array.Empty<string>(),
            _serverInstanceId);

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
                },
                StringComparer.Ordinal));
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

    private static int ReadRequiredIntHeader(
        HttpListenerRequest request,
        string name)
    {
        string? text = request.Headers[name];
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new WesHttpException(
                HttpStatusCode.BadRequest,
                "VERSION_NEGOTIATION_REQUIRED",
                $"缺少 {name}。",
                requestId: null,
                retryable: true);
        }

        if (!int.TryParse(text, out int value))
        {
            throw new WesHttpException(
                HttpStatusCode.BadRequest,
                "INVALID_REQUEST",
                $"{name} 必须是整数。",
                requestId: null);
        }

        return value;
    }

    private static (int Major, int Minor) ReadProtocolVersionHeader(
        HttpListenerRequest request)
    {
        string? text = request.Headers["X-Protocol-Version"];
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new WesHttpException(
                HttpStatusCode.BadRequest,
                "VERSION_NEGOTIATION_REQUIRED",
                "缺少 X-Protocol-Version。",
                requestId: null,
                retryable: true);
        }

        string[] parts = text.Split('.');
        if (parts.Length is < 1 or > 2
            || !int.TryParse(parts[0], out int major)
            || (parts.Length == 2 && !int.TryParse(parts[1], out _)))
        {
            throw new WesHttpException(
                HttpStatusCode.BadRequest,
                "INVALID_REQUEST",
                "X-Protocol-Version 格式必须为 major[.minor]。",
                requestId: null);
        }

        int minor = parts.Length == 2 ? int.Parse(parts[1]) : 0;
        return (major, minor);
    }

    private static void ValidateContentType(HttpListenerRequest request)
    {
        string? contentType = request.ContentType;
        if (contentType is null
            || !contentType.StartsWith(
                "application/json",
                StringComparison.OrdinalIgnoreCase))
        {
            throw new WesHttpException(
                HttpStatusCode.UnsupportedMediaType,
                "UNSUPPORTED_MEDIA_TYPE",
                "Content-Type 必须为 application/json。",
                requestId: null);
        }
    }

    private static async Task<string> ReadBodyAsync(
        HttpListenerRequest request,
        int maxBytes)
    {
        if (request.ContentLength64 > maxBytes)
        {
            throw new WesHttpException(
                HttpStatusCode.RequestEntityTooLarge,
                "MESSAGE_TOO_LARGE",
                "请求体超过大小上限。",
                requestId: null);
        }

        using var output = new MemoryStream();
        byte[] buffer = new byte[8192];
        int total = 0;
        int read;
        while ((read = await request.InputStream.ReadAsync(buffer)) > 0)
        {
            total += read;
            if (total > maxBytes)
            {
                throw new WesHttpException(
                    HttpStatusCode.RequestEntityTooLarge,
                    "MESSAGE_TOO_LARGE",
                    "请求体超过大小上限。",
                    requestId: null);
            }

            output.Write(buffer, 0, read);
        }

        return Encoding.UTF8.GetString(output.ToArray());
    }

    private static string ReadCorrelationId(HttpListenerRequest request) =>
        string.IsNullOrWhiteSpace(request.Headers["X-Correlation-Id"])
            ? Guid.NewGuid().ToString("N")
            : request.Headers["X-Correlation-Id"]!;

    private static (HttpStatusCode Status, string RequestId) MapErrorStatus(
        string code,
        string? requestId) =>
        (code switch
        {
            "AUTH_REQUIRED" or "AUTH_TOKEN_EXPIRED" or "REPLAY_DETECTED" =>
                HttpStatusCode.Unauthorized,
            "FORBIDDEN" => HttpStatusCode.Forbidden,
            "PROTOCOL_VERSION_UNSUPPORTED" => HttpStatusCode.UpgradeRequired,
            "SCHEMA_VERSION_UNSUPPORTED" or "UNSUPPORTED_MEDIA_TYPE" =>
                HttpStatusCode.UnsupportedMediaType,
            "TASK_NOT_FOUND" => HttpStatusCode.NotFound,
            "DUPLICATE_REQUEST_CONFLICT" or
            "REQUEST_IN_PROGRESS" or
            "TASK_ALREADY_TERMINAL" or
            "TASK_NOT_CANCELLABLE" => HttpStatusCode.Conflict,
            "QUEUE_CAPACITY_EXCEEDED" or "RATE_LIMITED" =>
                HttpStatusCode.TooManyRequests,
            "RCS_NOT_READY" or
            "IDEMPOTENCY_STORE_UNAVAILABLE" or
            "COMMAND_RESULT_UNKNOWN" => HttpStatusCode.ServiceUnavailable,
            "STATION_NOT_FOUND" or "CAPABILITY_NOT_SUPPORTED" =>
                HttpStatusCode.UnprocessableEntity,
            _ => HttpStatusCode.BadRequest,
        },
        requestId ?? string.Empty);

    private static async Task WriteErrorAsync(
        HttpListenerResponse response,
        HttpStatusCode status,
        string code,
        string message,
        bool retryable,
        string? requestId,
        string correlationId,
        int? retryAfterMs)
    {
        if (retryAfterMs is { } delay)
        {
            response.Headers["Retry-After"] =
                Math.Max(1, (int)Math.Ceiling(delay / 1000.0)).ToString();
        }

        await WriteJsonAsync(
            response,
            status,
            new WesErrorResponse(
                code,
                message,
                retryable,
                string.IsNullOrWhiteSpace(requestId) ? null : requestId,
                correlationId,
                retryAfterMs));
    }

    private static async Task WriteJsonAsync<T>(
        HttpListenerResponse response,
        HttpStatusCode status,
        T value)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(value, JsonOptions);
        response.StatusCode = (int)status;
        response.ContentType = "application/json; charset=utf-8";
        response.ContentEncoding = Encoding.UTF8;
        response.ContentLength64 = bytes.Length;
        await response.OutputStream.WriteAsync(bytes);
    }

    private sealed class WesHttpException : Exception
    {
        public WesHttpException(
            HttpStatusCode statusCode,
            string code,
            string message,
            string? requestId,
            bool retryable = false,
            int? retryAfterMs = null)
            : base(message)
        {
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
