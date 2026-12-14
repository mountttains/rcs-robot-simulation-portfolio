using System.Net;

namespace RobotSim.Core.Adapters.Wes;

/// <summary>WES DevelopmentLoopback 稳定错误码目录。</summary>
public static class WesErrorCodes
{
    public const string AuthRequired = "AUTH_REQUIRED";
    public const string Forbidden = "FORBIDDEN";
    public const string AuthTokenExpired = "AUTH_TOKEN_EXPIRED";
    public const string ReplayDetected = "REPLAY_DETECTED";
    public const string ProtocolVersionUnsupported = "PROTOCOL_VERSION_UNSUPPORTED";
    public const string SchemaVersionUnsupported = "SCHEMA_VERSION_UNSUPPORTED";
    public const string CapabilityNotSupported = "CAPABILITY_NOT_SUPPORTED";
    public const string VersionNegotiationRequired = "VERSION_NEGOTIATION_REQUIRED";
    public const string InvalidRequest = "INVALID_REQUEST";
    public const string MessageTooLarge = "MESSAGE_TOO_LARGE";
    public const string UnsupportedMediaType = "UNSUPPORTED_MEDIA_TYPE";
    public const string DuplicateRequestConflict = "DUPLICATE_REQUEST_CONFLICT";
    public const string RequestInProgress = "REQUEST_IN_PROGRESS";
    public const string StationNotFound = "STATION_NOT_FOUND";
    public const string TaskNotFound = "TASK_NOT_FOUND";
    public const string TaskAlreadyTerminal = "TASK_ALREADY_TERMINAL";
    public const string TaskNotCancellable = "TASK_NOT_CANCELLABLE";
    public const string RcsNotReady = "RCS_NOT_READY";
    public const string QueueCapacityExceeded = "QUEUE_CAPACITY_EXCEEDED";
    public const string RateLimited = "RATE_LIMITED";
    public const string IdempotencyStoreUnavailable =
        "IDEMPOTENCY_STORE_UNAVAILABLE";
    public const string EventCursorExpired = "EVENT_CURSOR_EXPIRED";
    public const string InternalError = "INTERNAL_ERROR";
    public const string CommandResultUnknown = "COMMAND_RESULT_UNKNOWN";
    public const string DeadlineExpired = "DEADLINE_EXPIRED";
}

/// <summary>WES 成功与重放状态码。</summary>
public static class WesSuccessCodes
{
    public const string Accepted = "ACCEPTED";
    public const string Ok = "OK";
    public const string RequestAccepted = "REQUEST_ACCEPTED";
    public const string Replayed = "REPLAYED";
}

/// <summary>稳定错误码到 HTTP 状态的映射。</summary>
public static class WesErrorCatalog
{
    public static bool IsKnownError(string? code) =>
        code switch
        {
            WesErrorCodes.AuthRequired
                or WesErrorCodes.Forbidden
                or WesErrorCodes.AuthTokenExpired
                or WesErrorCodes.ReplayDetected
                or WesErrorCodes.ProtocolVersionUnsupported
                or WesErrorCodes.SchemaVersionUnsupported
                or WesErrorCodes.CapabilityNotSupported
                or WesErrorCodes.VersionNegotiationRequired
                or WesErrorCodes.InvalidRequest
                or WesErrorCodes.MessageTooLarge
                or WesErrorCodes.UnsupportedMediaType
                or WesErrorCodes.DuplicateRequestConflict
                or WesErrorCodes.RequestInProgress
                or WesErrorCodes.StationNotFound
                or WesErrorCodes.TaskNotFound
                or WesErrorCodes.TaskAlreadyTerminal
                or WesErrorCodes.TaskNotCancellable
                or WesErrorCodes.RcsNotReady
                or WesErrorCodes.QueueCapacityExceeded
                or WesErrorCodes.RateLimited
                or WesErrorCodes.IdempotencyStoreUnavailable
                or WesErrorCodes.EventCursorExpired
                or WesErrorCodes.InternalError
                or WesErrorCodes.CommandResultUnknown
                or WesErrorCodes.DeadlineExpired => true,
            _ => false,
        };

    /// <summary>
    /// 返回目录规定的可重试策略；null 表示该错误允许由具体上下文决定。
    /// </summary>
    public static bool? RetryabilityFor(string code) =>
        code switch
        {
            WesErrorCodes.AuthTokenExpired
                or WesErrorCodes.VersionNegotiationRequired
                or WesErrorCodes.RequestInProgress
                or WesErrorCodes.RcsNotReady
                or WesErrorCodes.QueueCapacityExceeded
                or WesErrorCodes.RateLimited
                or WesErrorCodes.IdempotencyStoreUnavailable
                or WesErrorCodes.EventCursorExpired
                or WesErrorCodes.CommandResultUnknown => true,
            WesErrorCodes.InternalError => null,
            _ when IsKnownError(code) => false,
            _ => throw new ArgumentOutOfRangeException(
                nameof(code),
                code,
                "未知的 WES 错误码。"),
        };

    public static bool IsRetryabilityCompatible(
        string code,
        bool retryable) =>
        RetryabilityFor(code) is not { } required ||
        required == retryable;

    public static HttpStatusCode GetStatus(string code) =>
        code switch
        {
            WesErrorCodes.AuthRequired
                or WesErrorCodes.AuthTokenExpired
                or WesErrorCodes.ReplayDetected =>
                HttpStatusCode.Unauthorized,
            WesErrorCodes.Forbidden => HttpStatusCode.Forbidden,
            WesErrorCodes.ProtocolVersionUnsupported =>
                HttpStatusCode.UpgradeRequired,
            WesErrorCodes.SchemaVersionUnsupported
                or WesErrorCodes.UnsupportedMediaType =>
                HttpStatusCode.UnsupportedMediaType,
            WesErrorCodes.MessageTooLarge =>
                HttpStatusCode.RequestEntityTooLarge,
            WesErrorCodes.InvalidRequest
                or WesErrorCodes.VersionNegotiationRequired =>
                HttpStatusCode.BadRequest,
            WesErrorCodes.TaskNotFound => HttpStatusCode.NotFound,
            WesErrorCodes.DuplicateRequestConflict
                or WesErrorCodes.TaskAlreadyTerminal
                or WesErrorCodes.TaskNotCancellable
                or WesErrorCodes.EventCursorExpired =>
                HttpStatusCode.Conflict,
            WesErrorCodes.QueueCapacityExceeded
                or WesErrorCodes.RateLimited =>
                HttpStatusCode.TooManyRequests,
            WesErrorCodes.RcsNotReady
                or WesErrorCodes.IdempotencyStoreUnavailable
                or WesErrorCodes.RequestInProgress
                or WesErrorCodes.CommandResultUnknown =>
                HttpStatusCode.ServiceUnavailable,
            WesErrorCodes.StationNotFound
                or WesErrorCodes.CapabilityNotSupported
                or WesErrorCodes.DeadlineExpired =>
                HttpStatusCode.UnprocessableEntity,
            WesErrorCodes.InternalError => HttpStatusCode.InternalServerError,
            _ => throw new ArgumentOutOfRangeException(
                nameof(code),
                code,
                "未知的 WES 错误码。"),
        };
}
