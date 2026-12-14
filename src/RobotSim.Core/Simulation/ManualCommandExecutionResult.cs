namespace RobotSim.Core.Simulation;

/// <summary>底层手动 Move/Turn 命令的执行结果。</summary>
public readonly record struct ManualCommandExecutionResult
{
    public const string AcceptedCode = "MANUAL_COMMAND_ACCEPTED";

    public ManualCommandExecutionResult(
        bool isAccepted,
        string code,
        string? detail,
        string? blockingRobotId = null)
    {
        code = ManualResultMetadata.RequireCode(code, nameof(code));
        detail = detail is null
            ? null
            : ManualResultMetadata.RequireDetail(detail, nameof(detail));
        blockingRobotId = ManualResultMetadata.OptionalIdentifier(
            blockingRobotId,
            nameof(blockingRobotId));
        bool acceptedCode = string.Equals(
            code,
            AcceptedCode,
            StringComparison.Ordinal);
        if (isAccepted != acceptedCode)
        {
            throw new ArgumentException(
                "手动命令受理状态必须与成功码一致。",
                nameof(code));
        }

        if (isAccepted)
        {
            if (detail is not null || blockingRobotId is not null)
            {
                throw new ArgumentException(
                    "已受理手动命令不得携带说明或阻塞机器人。");
            }
        }
        else if (detail is null)
        {
            throw new ArgumentException(
                "手动命令拒绝必须提供原因。",
                nameof(detail));
        }

        IsAccepted = isAccepted;
        Code = code;
        Detail = detail;
        BlockingRobotId = blockingRobotId;
    }

    public bool IsAccepted { get; }

    public string Code { get; }

    public string? Detail { get; }

    public string? BlockingRobotId { get; }

    public static ManualCommandExecutionResult Accepted { get; } =
        new(true, AcceptedCode, null);

    public static ManualCommandExecutionResult Rejected(
        string code,
        string detail,
        string? blockingRobotId = null) =>
        new(false, code, detail, blockingRobotId);
}

/// <summary>手动前进的稳定受理结果与实际下发行程。</summary>
public readonly record struct ManualForwardRunExecutionResult
{
    public const string AcceptedCode = "MANUAL_FORWARD_ACCEPTED";

    public ManualForwardRunExecutionResult(
        bool isAccepted,
        string code,
        string? detail,
        double grantedMeters,
        string? blockingRobotId = null)
    {
        code = ManualResultMetadata.RequireCode(code, nameof(code));
        detail = detail is null
            ? null
            : ManualResultMetadata.RequireDetail(detail, nameof(detail));
        blockingRobotId = ManualResultMetadata.OptionalIdentifier(
            blockingRobotId,
            nameof(blockingRobotId));
        bool acceptedCode = string.Equals(
            code,
            AcceptedCode,
            StringComparison.Ordinal);
        if (isAccepted != acceptedCode)
        {
            throw new ArgumentException(
                "手动前进受理状态必须与成功码一致。",
                nameof(code));
        }

        if (!double.IsFinite(grantedMeters) || grantedMeters < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(grantedMeters));
        }

        if ((isAccepted && grantedMeters <= 0.0)
            || (!isAccepted && grantedMeters != 0.0))
        {
            throw new ArgumentException(
                "手动前进受理状态与实际行程不一致。",
                nameof(grantedMeters));
        }

        if (isAccepted && (detail is not null || blockingRobotId is not null))
        {
            throw new ArgumentException(
                "已受理手动前进不得携带说明或阻塞机器人。");
        }

        if (!isAccepted && detail is null)
        {
            throw new ArgumentException(
                "手动前进拒绝必须提供原因。",
                nameof(detail));
        }

        IsAccepted = isAccepted;
        Code = code;
        Detail = detail;
        GrantedMeters = grantedMeters;
        BlockingRobotId = blockingRobotId;
    }

    public bool IsAccepted { get; }

    public string Code { get; }

    public string? Detail { get; }

    public double GrantedMeters { get; }

    public string? BlockingRobotId { get; }

    public static ManualForwardRunExecutionResult Accepted(double grantedMeters) =>
        new(true, AcceptedCode, null, grantedMeters);

    public static ManualForwardRunExecutionResult Rejected(
        string code,
        string detail,
        string? blockingRobotId = null) =>
        new(false, code, detail, 0.0, blockingRobotId);
}
