using System.Collections.Frozen;
using RobotSim.Core.Sites;

namespace RobotSim.Core.Adapters.Wes;

/// <summary>认证成功后的调用者上下文。principalId 不得由请求体提供。</summary>
public sealed record WesAuthenticatedPrincipal
{
    public WesAuthenticatedPrincipal(
        string PrincipalId,
        IReadOnlySet<string> Scopes)
    {
        ArgumentNullException.ThrowIfNull(Scopes);
        this.PrincipalId = PrincipalId;
        this.Scopes = Scopes.ToFrozenSet(StringComparer.Ordinal);
    }

    public string PrincipalId { get; }

    public IReadOnlySet<string> Scopes { get; }
}

/// <summary>与传输协议无关的外部任务请求 DTO。</summary>
public sealed record WesExternalTaskRequest(
    string? RequestId,
    string? ExternalTaskId,
    string? PickupStationId,
    string? DropStationId,
    int Priority,
    DateTimeOffset? Deadline,
    DateTimeOffset RequestedAt,
    IReadOnlyDictionary<string, string>? Metadata);

/// <summary>通过准入后的内部应用命令；不包含传输头和凭据。</summary>
public sealed record AdmittedWesCreateTaskCommand(
    string PrincipalId,
    string Operation,
    string RequestId,
    string ExternalTaskId,
    string PickupStationId,
    string DropStationId,
    int Priority,
    DateTimeOffset? Deadline,
    DateTimeOffset RequestedAt,
    IReadOnlyDictionary<string, string> Metadata);

/// <summary>准入结果。失败时 Command 必为 null。</summary>
public sealed record WesAdmissionResult(
    bool Accepted,
    string Code,
    bool Retryable,
    string? RequestId,
    AdmittedWesCreateTaskCommand? Command);

/// <summary>
/// WES 任务写请求的纯准入校验。
/// </summary>
/// <remarks>
/// 本类型不监听网络、不持久化幂等记录、不创建任务。它只落实 ADR-0010 的首层边界：
/// 身份来自认证上下文、scope 显式、协议/schema 版本显式、字段和站点有上限校验。
/// 幂等存储、outbox、背压和 DevelopmentLoopback HTTP/TCP/UDP 已由相邻适配类型承载；
/// 本类型保持纯准入职责。生产认证、共享网络、持久介质和部署决策仍未完成，
/// ADR-0010 继续保持 Proposed。
/// </remarks>
public sealed class WesTaskAdmissionValidator
{
    public const int SupportedProtocolMajor = 1;
    public const int MaxSupportedProtocolMinor = 0;
    public const int SupportedSchemaVersion = 1;
    public const string CreateTaskScope = "tasks:write";
    public const string ReadTaskScope = "tasks:read";
    public const string ReadRobotsScope = "robots:read";
    public const string ReadMetricsScope = "metrics:read";
    public const int MaxMetadataEntries = 32;
    public const int MaxMetadataKeyLength = 64;
    public const int MaxMetadataValueLength = 512;

    public WesAdmissionResult Validate(
        WesExternalTaskRequest request,
        WesAuthenticatedPrincipal? principal,
        int protocolMajor,
        int protocolMinor,
        int schemaVersion,
        DateTimeOffset now,
        Func<string, StationKind?> stationLookup)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(stationLookup);

        if (principal is null
            || !IsIdentifier(principal.PrincipalId)
            || principal.Scopes is null)
        {
            return Reject(
                WesErrorCodes.AuthRequired,
                retryable: false,
                request.RequestId);
        }

        if (now == default)
        {
            return Reject(
                WesErrorCodes.InvalidRequest,
                retryable: false,
                request.RequestId);
        }

        if (!principal.Scopes.Contains(CreateTaskScope))
        {
            return Reject(
                WesErrorCodes.Forbidden,
                retryable: false,
                request.RequestId);
        }

        if (protocolMajor != SupportedProtocolMajor
            || protocolMinor < 0
            || protocolMinor > MaxSupportedProtocolMinor)
        {
            return Reject(
                WesErrorCodes.ProtocolVersionUnsupported,
                retryable: false,
                request.RequestId);
        }

        if (schemaVersion != SupportedSchemaVersion)
        {
            return Reject(
                WesErrorCodes.SchemaVersionUnsupported,
                retryable: false,
                request.RequestId);
        }

        if (!IsIdentifier(request.RequestId)
            || !IsIdentifier(request.ExternalTaskId)
            || !IsIdentifier(request.PickupStationId)
            || !IsIdentifier(request.DropStationId)
            || request.RequestedAt == default
            || request.RequestedAt > now)
        {
            return Reject(
                WesErrorCodes.InvalidRequest,
                retryable: false,
                request.RequestId);
        }

        if (request.Deadline is { } deadline && deadline <= now)
        {
            return Reject(
                WesErrorCodes.DeadlineExpired,
                retryable: false,
                request.RequestId);
        }

        if (!TryValidateMetadata(request.Metadata, out IReadOnlyDictionary<string, string> metadata))
        {
            return Reject(
                WesErrorCodes.InvalidRequest,
                retryable: false,
                request.RequestId);
        }

        if (stationLookup(request.PickupStationId!) != StationKind.Pickup
            || stationLookup(request.DropStationId!) != StationKind.Drop)
        {
            return Reject(
                WesErrorCodes.StationNotFound,
                retryable: false,
                request.RequestId);
        }

        return new WesAdmissionResult(
            Accepted: true,
            Code: WesSuccessCodes.Accepted,
            Retryable: false,
            RequestId: request.RequestId,
            Command: new AdmittedWesCreateTaskCommand(
                principal.PrincipalId,
                Operation: "CreateTask",
                request.RequestId!,
                request.ExternalTaskId!,
                request.PickupStationId!,
                request.DropStationId!,
                request.Priority,
                request.Deadline,
                request.RequestedAt,
                metadata));
    }

    public WesCancelAdmissionResult ValidateCancel(
        string? requestId,
        string? externalTaskId,
        WesAuthenticatedPrincipal? principal,
        int protocolMajor,
        int protocolMinor,
        int schemaVersion)
    {
        if (principal is null
            || !IsIdentifier(principal.PrincipalId)
            || principal.Scopes is null)
        {
            return RejectCancel(
                WesErrorCodes.AuthRequired,
                retryable: false,
                requestId);
        }

        if (!principal.Scopes.Contains(CreateTaskScope))
        {
            return RejectCancel(
                WesErrorCodes.Forbidden,
                retryable: false,
                requestId);
        }

        if (protocolMajor != SupportedProtocolMajor
            || protocolMinor < 0
            || protocolMinor > MaxSupportedProtocolMinor)
        {
            return RejectCancel(
                WesErrorCodes.ProtocolVersionUnsupported,
                retryable: false,
                requestId);
        }

        if (schemaVersion != SupportedSchemaVersion)
        {
            return RejectCancel(
                WesErrorCodes.SchemaVersionUnsupported,
                retryable: false,
                requestId);
        }

        if (!IsIdentifier(requestId) || !IsIdentifier(externalTaskId))
        {
            return RejectCancel(
                WesErrorCodes.InvalidRequest,
                retryable: false,
                requestId);
        }

        return new WesCancelAdmissionResult(
            true,
            WesSuccessCodes.Accepted,
            Retryable: false,
            requestId,
            new AdmittedWesCancelTaskCommand(
                principal.PrincipalId,
                Operation: "CancelTask",
                requestId!,
                externalTaskId!));
    }

    private static bool IsIdentifier(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Length <= 128
        && value.All(character => !char.IsControl(character))
        && string.Equals(
            value,
            value.Trim(),
            StringComparison.Ordinal);

    private static bool TryValidateMetadata(
        IReadOnlyDictionary<string, string>? source,
        out IReadOnlyDictionary<string, string> metadata)
    {
        if (source is null || source.Count == 0)
        {
            metadata = new System.Collections.ObjectModel.ReadOnlyDictionary<
                string,
                string>(new Dictionary<string, string>(StringComparer.Ordinal));
            return true;
        }

        if (source.Count > MaxMetadataEntries)
        {
            metadata = new System.Collections.ObjectModel.ReadOnlyDictionary<
                string,
                string>(new Dictionary<string, string>(StringComparer.Ordinal));
            return false;
        }

        var copy = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach ((string key, string value) in source)
        {
            if (!IsIdentifier(key)
                || key.Length > MaxMetadataKeyLength
                || value is null
                || value.Length > MaxMetadataValueLength
                || !copy.TryAdd(key, value))
            {
                metadata = new System.Collections.ObjectModel.ReadOnlyDictionary<
                    string,
                    string>(
                    new Dictionary<string, string>(
                        StringComparer.Ordinal));
                return false;
            }
        }

        metadata = new System.Collections.ObjectModel.ReadOnlyDictionary<
            string,
            string>(copy);
        return true;
    }

    private static WesAdmissionResult Reject(
        string code,
        bool retryable,
        string? requestId) =>
        new(
            Accepted: false,
            code,
            retryable,
            EchoRequestId(requestId),
            Command: null);

    private static WesCancelAdmissionResult RejectCancel(
        string code,
        bool retryable,
        string? requestId) =>
        new(
            Accepted: false,
            code,
            retryable,
            EchoRequestId(requestId),
            Command: null);

    private static string? EchoRequestId(string? requestId) =>
        IsIdentifier(requestId) ? requestId : null;
}
