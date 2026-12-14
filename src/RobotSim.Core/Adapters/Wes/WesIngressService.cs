using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using RobotSim.Core.Sites;

namespace RobotSim.Core.Adapters.Wes;

/// <summary>准入后、outbox 声明后的请求状态。</summary>
public sealed record WesIngressResult
{
    public WesIngressResult(
        bool Admitted,
        string Code,
        bool Retryable,
        string? Message,
        WesClaimResult? Claim)
    {
        if (!WesProtocolText.IsIdentifier(Code)
            || Message is not null && !WesProtocolText.IsMessage(Message))
        {
            throw new ArgumentException(
                "WES ingress 结果包含非法状态码或消息。");
        }

        bool statusMatches = Claim switch
        {
            null =>
                !Admitted &&
                WesErrorCatalog.IsKnownError(Code) &&
                WesErrorCatalog.IsRetryabilityCompatible(Code, Retryable),
            { Status: WesClaimStatus.New } =>
                Admitted &&
                Code == WesSuccessCodes.RequestAccepted &&
                !Retryable,
            { Status: WesClaimStatus.Replay } =>
                Admitted &&
                Code == WesSuccessCodes.Replayed &&
                !Retryable,
            { Status: WesClaimStatus.InProgress } =>
                Admitted &&
                Code == WesErrorCodes.RequestInProgress &&
                Retryable,
            { Status: WesClaimStatus.Conflict } =>
                !Admitted &&
                Code == WesErrorCodes.DuplicateRequestConflict &&
                !Retryable,
            { Status: WesClaimStatus.CapacityExceeded } =>
                !Admitted &&
                Code == WesErrorCodes.QueueCapacityExceeded &&
                Retryable,
            _ => false,
        };
        if (!statusMatches)
        {
            throw new ArgumentException(
                "WES ingress 结果与 claim 状态、固定码或可重试标志不一致。");
        }

        this.Admitted = Admitted;
        this.Code = Code;
        this.Retryable = Retryable;
        this.Message = Message;
        this.Claim = Claim;
    }

    public bool Admitted { get; }

    public string Code { get; }

    public bool Retryable { get; }

    public string? Message { get; }

    public WesClaimResult? Claim { get; }
}

/// <summary>
/// 共享 WES 写请求入口：认证/版本/字段准入 → 持久幂等声明 + outbox。
/// </summary>
public sealed class WesIngressService
{
    private readonly WesTaskAdmissionValidator _validator;
    private readonly IWesReliabilityStore _store;
    private readonly Func<string, StationKind?> _stationLookup;

    public WesIngressService(
        IWesReliabilityStore store,
        Func<string, StationKind?> stationLookup,
        WesTaskAdmissionValidator? validator = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(stationLookup);

        _store = store;
        _stationLookup = stationLookup;
        _validator = validator ?? new WesTaskAdmissionValidator();
    }

    public async Task<WesIngressResult> SubmitCreateAsync(
        WesExternalTaskRequest request,
        WesAuthenticatedPrincipal? principal,
        string? idempotencyKey,
        int protocolMajor,
        int protocolMinor,
        int schemaVersion,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        WesAdmissionResult admission = _validator.Validate(
            request,
            principal,
            protocolMajor,
            protocolMinor,
            schemaVersion,
            now,
            _stationLookup);
        if (!admission.Accepted)
        {
            return RejectedAdmission(admission.Code, admission.Retryable);
        }

        if (!string.Equals(
                idempotencyKey,
                admission.Command!.RequestId,
                StringComparison.Ordinal))
        {
            return RejectedAdmission(
                WesErrorCodes.InvalidRequest,
                retryable: false);
        }

        AdmittedWesCreateTaskCommand admitted = admission.Command;
        var command = new WesOutboxCommand(
            admitted.PrincipalId,
            WesOperation.CreateTask,
            admitted.RequestId,
            admitted.ExternalTaskId,
            admitted.PickupStationId,
            admitted.DropStationId,
            admitted.Priority,
            admitted.Deadline,
            admitted.RequestedAt,
            admitted.Metadata);
        string hash = WesRequestFingerprint.Create(request);
        WesClaimResult claim = await _store.ClaimAndEnqueueAsync(
            admitted.PrincipalId,
            WesOperation.CreateTask,
            admitted.RequestId,
            hash,
            command,
            now,
            cancellationToken);
        ValidateClaim(
            claim,
            WesReliabilityStoreBase.CreateIdempotencyKey(
                admitted.PrincipalId,
                WesOperation.CreateTask,
                admitted.RequestId),
            hash);
        return AcceptedClaim(claim);
    }

    public async Task<WesIngressResult> SubmitCancelAsync(
        string? externalTaskId,
        string? requestId,
        WesAuthenticatedPrincipal? principal,
        string? idempotencyKey,
        int protocolMajor,
        int protocolMinor,
        int schemaVersion,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        if (now == default)
        {
            return RejectedAdmission(
                WesErrorCodes.InvalidRequest,
                retryable: false);
        }

        WesCancelAdmissionResult admission = _validator.ValidateCancel(
            requestId,
            externalTaskId,
            principal,
            protocolMajor,
            protocolMinor,
            schemaVersion);
        if (!admission.Accepted)
        {
            return RejectedAdmission(admission.Code, admission.Retryable);
        }

        if (!string.Equals(
                idempotencyKey,
                admission.Command!.RequestId,
                StringComparison.Ordinal))
        {
            return RejectedAdmission(
                WesErrorCodes.InvalidRequest,
                retryable: false);
        }

        AdmittedWesCancelTaskCommand admitted = admission.Command;
        var command = new WesOutboxCommand(
            admitted.PrincipalId,
            WesOperation.CancelTask,
            admitted.RequestId,
            admitted.ExternalTaskId,
            PickupStationId: null,
            DropStationId: null,
            Priority: 0,
            Deadline: null,
            RequestedAt: now,
            new Dictionary<string, string>(StringComparer.Ordinal));
        string hash = WesRequestFingerprint.CreateCancel(admitted.ExternalTaskId);
        WesClaimResult claim = await _store.ClaimAndEnqueueAsync(
            admitted.PrincipalId,
            WesOperation.CancelTask,
            admitted.RequestId,
            hash,
            command,
            now,
            cancellationToken);
        ValidateClaim(
            claim,
            WesReliabilityStoreBase.CreateIdempotencyKey(
                admitted.PrincipalId,
                WesOperation.CancelTask,
                admitted.RequestId),
            hash);
        return AcceptedClaim(claim);
    }

    private static void ValidateClaim(
        WesClaimResult claim,
        string expectedKey,
        string requestHash)
    {
        ArgumentNullException.ThrowIfNull(claim);
        if (!Enum.IsDefined(claim.Status))
        {
            throw new InvalidOperationException(
                "WES 可靠存储返回了未定义的幂等声明状态。");
        }

        bool needsRecord = claim.Status is
            WesClaimStatus.New
            or WesClaimStatus.Replay
            or WesClaimStatus.InProgress
            or WesClaimStatus.Conflict;
        if (needsRecord != (claim.Record is not null))
        {
            throw new InvalidOperationException(
                "WES 幂等声明状态与记录存在性不一致。");
        }

        bool needsEntry = claim.Status == WesClaimStatus.New;
        if (needsEntry != (claim.Entry is not null))
        {
            throw new InvalidOperationException(
                "WES 幂等声明状态与 outbox 条目存在性不一致。");
        }

        if (claim.Record is { } record)
        {
            if (!string.Equals(
                    record.Key,
                    expectedKey,
                    StringComparison.Ordinal)
                || string.IsNullOrWhiteSpace(record.RequestHash)
                || record.RequestHash.Length > 1_024
                || record.RequestHash.Any(char.IsControl)
                || (claim.Status != WesClaimStatus.Conflict &&
                    !string.Equals(
                        record.RequestHash,
                        requestHash,
                        StringComparison.Ordinal))
                || (claim.Status == WesClaimStatus.Conflict &&
                    string.Equals(
                        record.RequestHash,
                        requestHash,
                        StringComparison.Ordinal))
                || !Enum.IsDefined(record.State)
                || !WesProtocolText.IsIdentifier(record.Code)
                || !WesProtocolText.IsMessage(record.Message)
                || record.RcsTaskId is { } recordTaskId &&
                    !WesProtocolText.IsIdentifier(recordTaskId)
                || record.UpdatedAt == default
                || record.State == WesIdempotencyState.InProgress
                    && (!string.Equals(
                            record.Code,
                            WesErrorCodes.RequestInProgress,
                            StringComparison.Ordinal) ||
                        !record.Retryable ||
                        record.RcsTaskId is not null)
                || record.State == WesIdempotencyState.Accepted
                    && (!string.Equals(
                            record.Code,
                            WesSuccessCodes.Accepted,
                            StringComparison.Ordinal) ||
                        record.Retryable ||
                        string.IsNullOrWhiteSpace(record.RcsTaskId))
                || record.State == WesIdempotencyState.Rejected
                    && (!WesErrorCatalog.IsKnownError(record.Code) ||
                        string.Equals(
                            record.Code,
                            WesSuccessCodes.Accepted,
                            StringComparison.Ordinal) ||
                        record.RcsTaskId is not null ||
                        record.Retryable))
            {
                throw new InvalidOperationException(
                    "WES 幂等声明携带了不完整记录。");
            }
        }

        if (claim.Status == WesClaimStatus.New
            && (claim.Record is null
                || !string.Equals(
                    claim.Entry!.IdempotencyKey,
                    expectedKey,
                    StringComparison.Ordinal)
                || !WesProtocolText.IsIdentifier(claim.Entry.OutboxId)
                || claim.Entry.Command is null
                || claim.Entry.CreatedAt == default
                || claim.Entry.LeaseOwner is not null
                || claim.Entry.LeaseToken is not null
                || claim.Entry.LeaseExpiresAt is not null
                || claim.Record.UpdatedAt != claim.Entry.CreatedAt
                || claim.Record.State != WesIdempotencyState.InProgress))
        {
            throw new InvalidOperationException(
                "WES 新声明与 outbox/幂等记录不一致。");
        }

        if (claim.Status == WesClaimStatus.New)
        {
            try
            {
                _ = WesReliabilityStoreBase.ValidateClaimArguments(
                    claim.Entry!.Command.PrincipalId,
                    claim.Entry.Command.Operation,
                    claim.Entry.Command.RequestId,
                    claim.Record!.RequestHash,
                    claim.Entry.Command,
                    claim.Entry.CreatedAt);
            }
            catch (ArgumentException exception)
            {
                throw new InvalidOperationException(
                    "WES 新声明的 outbox 命令未通过完整结构校验。",
                    exception);
            }
        }

        if ((claim.Status == WesClaimStatus.InProgress
                && claim.Record!.State != WesIdempotencyState.InProgress)
            || (claim.Status == WesClaimStatus.Replay
                && claim.Record!.State == WesIdempotencyState.InProgress))
        {
            throw new InvalidOperationException(
                "WES 幂等声明结果与记录状态不一致。");
        }
    }

    private static WesIngressResult AcceptedClaim(WesClaimResult claim) =>
        claim.Status switch
        {
            WesClaimStatus.New =>
                new(true, WesSuccessCodes.RequestAccepted, false, null, claim),
            WesClaimStatus.Replay =>
                new(true, WesSuccessCodes.Replayed, false, null, claim),
            WesClaimStatus.InProgress =>
                new(true, WesErrorCodes.RequestInProgress, true, null, claim),
            WesClaimStatus.Conflict =>
                new(
                    false,
                    WesErrorCodes.DuplicateRequestConflict,
                    false,
                    "同一幂等键的载荷不同。",
                    claim),
            WesClaimStatus.CapacityExceeded =>
                new(
                    false,
                    WesErrorCodes.QueueCapacityExceeded,
                    true,
                    "持久 outbox 已满。",
                    claim),
            _ => throw new ArgumentOutOfRangeException(nameof(claim)),
        };

    private static WesIngressResult RejectedAdmission(string code, bool retryable) =>
        new(false, code, retryable, "请求未通过准入。", Claim: null);
}

/// <summary>规范化载荷哈希；认证头、传输头和 correlation id 不参与。</summary>
public static class WesRequestFingerprint
{
    public static string Create(WesExternalTaskRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var canonical = new
        {
            request.ExternalTaskId,
            request.PickupStationId,
            request.DropStationId,
            request.Priority,
            Deadline = request.Deadline?.ToUniversalTime().ToString("O"),
            RequestedAt = request.RequestedAt.ToUniversalTime().ToString("O"),
            Metadata = (request.Metadata ?? new Dictionary<string, string>())
                .OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => new[] { pair.Key, pair.Value })
                .ToArray(),
        };
        return Hash(JsonSerializer.Serialize(canonical));
    }

    public static string CreateCancel(string externalTaskId) =>
        Hash(JsonSerializer.Serialize(new { Operation = "CancelTask", externalTaskId }));

    private static string Hash(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
