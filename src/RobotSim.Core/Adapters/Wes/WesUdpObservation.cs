using System.Text.Json;
using System.Text.Json.Serialization;
using RobotSim.Core.Simulation;

namespace RobotSim.Core.Adapters.Wes;

internal static class WesUdpObservationValidation
{
    public static bool IsState(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Length <= 64
        && value.All(character => !char.IsControl(character))
        && string.Equals(
            value,
            value.Trim(),
            StringComparison.Ordinal)
        && Enum.TryParse<DispatchState>(
            value,
            ignoreCase: false,
            out DispatchState state)
        && Enum.IsDefined(state)
        && string.Equals(
            value,
            state.ToString(),
            StringComparison.Ordinal);
}

/// <summary>UDP 允许承载的唯一消息：机器人只读观测。</summary>
public sealed record WesUdpRobotObservation
{
    public WesUdpRobotObservation(
        string robotId,
        double xMeters,
        double yMeters,
        double thetaRadians,
        double speedMps,
        string state,
        double sampleSimTime,
        long sequence,
        bool hasValidCell = true,
        string? blockingRobotId = null,
        long? waitingSinceTick = null,
        int? blockedCellRow = null,
        int? blockedCellColumn = null,
        long? blockedSinceTick = null,
        long? sampleTick = null)
    {
        bool hasWaitMetadata = blockingRobotId is not null ||
            waitingSinceTick is not null ||
            blockedCellRow is not null ||
            blockedCellColumn is not null ||
            blockedSinceTick is not null;
        if (!WesProtocolText.IsIdentifier(robotId)
            || !IsState(state)
            || !double.IsFinite(xMeters)
            || !double.IsFinite(yMeters)
            || !double.IsFinite(thetaRadians)
            || !double.IsFinite(speedMps)
            || speedMps < 0.0
            || !double.IsFinite(sampleSimTime)
            || sampleSimTime < 0.0
            || sequence < 0
            || blockingRobotId is not null
                && (!WesProtocolText.IsIdentifier(blockingRobotId) ||
                    string.Equals(
                        blockingRobotId,
                        robotId,
                        StringComparison.Ordinal))
            || waitingSinceTick is < 0
            || blockedSinceTick is < 0
            || sampleTick is < 0
            || hasWaitMetadata && sampleTick is null
            || waitingSinceTick is { } waitingTick &&
                sampleTick is { } sampleTickValue &&
                waitingTick > sampleTickValue
            || blockedSinceTick is { } blockedTick &&
                sampleTick is { } blockedSampleTick &&
                blockedTick > blockedSampleTick
            || (blockedCellRow is null) != (blockedCellColumn is null)
            || (blockedCellRow is null) != (blockedSinceTick is null)
            || blockedCellRow is < 0
            || blockedCellColumn is < 0
            || waitingSinceTick is { } waitingSince
                && (blockedCellRow is null ||
                    blockedSinceTick < waitingSince)
            || !hasValidCell
                && state is not (
                    "ExecutionFailed" or
                    "DeadlockRecoveryFailed"))
        {
            throw new ArgumentException(
                "UDP 机器人观测包含无效标识、状态、数值或序号。");
        }

        RobotId = robotId;
        XMeters = xMeters;
        YMeters = yMeters;
        ThetaRadians = thetaRadians;
        SpeedMps = speedMps;
        State = state;
        SampleSimTime = sampleSimTime;
        Sequence = sequence;
        HasValidCell = hasValidCell;
        BlockingRobotId = blockingRobotId;
        WaitingSinceTick = waitingSinceTick;
        BlockedCellRow = blockedCellRow;
        BlockedCellColumn = blockedCellColumn;
        BlockedSinceTick = blockedSinceTick;
        SampleTick = sampleTick;
    }

    public string RobotId { get; }

    public double XMeters { get; }

    public double YMeters { get; }

    public double ThetaRadians { get; }

    public double SpeedMps { get; }

    public string State { get; }

    public double SampleSimTime { get; }

    public long Sequence { get; }

    public bool HasValidCell { get; }

    public string? BlockingRobotId { get; }

    public long? WaitingSinceTick { get; }

    public int? BlockedCellRow { get; }

    public int? BlockedCellColumn { get; }

    public long? BlockedSinceTick { get; }

    public long? SampleTick { get; }

    private static bool IsState(string? value) =>
        WesUdpObservationValidation.IsState(value);
}

/// <summary>UDP 解码器没有应用端口依赖，因此不可能通过该通道修改任务。</summary>
public static class WesUdpObservationDecoder
{
    public const int MaxPayloadBytes = 4_096;

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    public static bool TryDecode(
        ReadOnlySpan<byte> payload,
        out WesUdpRobotObservation? observation,
        out string errorCode)
    {
        if (payload.Length > MaxPayloadBytes)
        {
            observation = null;
            errorCode = WesErrorCodes.InvalidRequest;
            return false;
        }

        try
        {
            UdpEnvelope? envelope = JsonSerializer.Deserialize<UdpEnvelope>(
                payload,
                Options);
            bool hasWaitMetadata = envelope is not null &&
                (envelope.BlockingRobotId is not null ||
                 envelope.WaitingSinceTick is not null ||
                 envelope.BlockedCell is not null ||
                 envelope.BlockedSinceTick is not null);
            if (envelope is null
                || !string.Equals(
                    envelope.MessageType,
                    "robotObservation",
                    StringComparison.Ordinal)
                || envelope.ProtocolMajor != WesTaskAdmissionValidator.SupportedProtocolMajor
                || envelope.SchemaVersion != WesTaskAdmissionValidator.SupportedSchemaVersion
                || !IsIdentifier(envelope.RobotId)
                || !IsState(envelope.State)
                || envelope.XMeters is not { } xMeters
                || !double.IsFinite(xMeters)
                || envelope.YMeters is not { } yMeters
                || !double.IsFinite(yMeters)
                || envelope.ThetaRadians is not { } thetaRadians
                || !double.IsFinite(thetaRadians)
                || envelope.SpeedMps is not { } speedMps
                || !double.IsFinite(speedMps)
                || speedMps < 0.0
                || envelope.SampleSimTime is not { } sampleSimTime
                || !double.IsFinite(sampleSimTime)
                || sampleSimTime < 0.0
                || envelope.Sequence is not { } sequence
                || sequence < 0
                || envelope.BlockingRobotId is { } blockingRobotId &&
                    (!IsIdentifier(blockingRobotId) ||
                     string.Equals(
                         blockingRobotId,
                         envelope.RobotId,
                         StringComparison.Ordinal))
                || envelope.WaitingSinceTick is < 0
                || envelope.BlockedSinceTick is < 0
                || envelope.SampleTick is < 0
                || hasWaitMetadata && envelope.SampleTick is null
                || envelope.WaitingSinceTick is { } waitingTick &&
                    envelope.SampleTick is { } sampleTickValue &&
                    waitingTick > sampleTickValue
                || envelope.BlockedSinceTick is { } blockedTick &&
                    envelope.SampleTick is { } blockedSampleTick &&
                    blockedTick > blockedSampleTick
                || envelope.BlockedCell is { } blockedCell &&
                    (blockedCell.Row is not { } blockedRow ||
                     blockedRow < 0 ||
                     blockedCell.Column is not { } blockedColumn ||
                     blockedColumn < 0)
                || envelope.BlockedCell is null &&
                    envelope.BlockedSinceTick is not null
                || envelope.BlockedCell is not null &&
                    envelope.BlockedSinceTick is null
                || envelope.WaitingSinceTick is { } waitingSince &&
                    (envelope.BlockedCell is null ||
                     envelope.BlockedSinceTick < waitingSince)
                || envelope.HasValidCell is false
                    && envelope.State is not (
                        "ExecutionFailed" or
                        "DeadlockRecoveryFailed"))
            {
                observation = null;
                errorCode = WesErrorCodes.InvalidRequest;
                return false;
            }

            observation = new WesUdpRobotObservation(
                envelope.RobotId!,
                xMeters,
                yMeters,
                thetaRadians,
                speedMps,
                envelope.State!,
                sampleSimTime,
                sequence,
                envelope.HasValidCell ?? true,
                envelope.BlockingRobotId,
                envelope.WaitingSinceTick,
                envelope.BlockedCell?.Row,
                envelope.BlockedCell?.Column,
                envelope.BlockedSinceTick,
                envelope.SampleTick);
            errorCode = WesSuccessCodes.Accepted;
            return true;
        }
        catch (Exception exception) when (
            exception is JsonException or ArgumentException)
        {
            observation = null;
            errorCode = WesErrorCodes.InvalidRequest;
            return false;
        }
    }

    private static bool IsIdentifier(string? value) =>
        WesProtocolText.IsIdentifier(value);

    private static bool IsState(string? value) =>
        WesUdpObservationValidation.IsState(value);

    private sealed class UdpEnvelope
    {
        public string? MessageType { get; init; }

        public int ProtocolMajor { get; init; }

        public int SchemaVersion { get; init; }

        public string? RobotId { get; init; }

        public double? XMeters { get; init; }

        public double? YMeters { get; init; }

        public double? ThetaRadians { get; init; }

        public double? SpeedMps { get; init; }

        public string? State { get; init; }

        public double? SampleSimTime { get; init; }

        public long? Sequence { get; init; }

        public bool? HasValidCell { get; init; }

        public string? BlockingRobotId { get; init; }

        public long? WaitingSinceTick { get; init; }

        public UdpCell? BlockedCell { get; init; }

        public long? BlockedSinceTick { get; init; }

        public long? SampleTick { get; init; }
    }

    private sealed class UdpCell
    {
        public int? Row { get; init; }

        public int? Column { get; init; }
    }
}
