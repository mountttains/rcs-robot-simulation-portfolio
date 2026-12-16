namespace RobotSim.Core.Traffic;

public enum BottleneckBatchMemberPhase
{
    AdmittedAwaitingEntry,
    Inside,
}

public enum BottleneckBatchViolationCode
{
    UnknownOccupant,
    OccupantNotYetEntered,
    OccupantOutsideEpoch,
    WrongDirection,
}

public sealed record BottleneckBatchViolation(
    BottleneckBatchViolationCode Code,
    string RobotId,
    BottleneckAppointmentDirection? ObservedDirection);

public sealed record BottleneckBatchOccupant(
    string RobotId,
    BottleneckAppointmentDirection Direction,
    bool IsInside);

public sealed record BottleneckBatchAdmission(
    bool Admitted,
    string? Reason);

public sealed record BottleneckBatchEnterResult(
    bool Entered,
    bool SpatialReservationGranted,
    string? Reason);

/// <summary>
/// 单个方向时段批次的成员安全契约。进入动作把 TRAF 空间预约回调与成员状态
/// 转换放在同一同步调用内；回调失败不改变成员状态，不释放其他成员容量。
/// </summary>
public sealed class BottleneckBatchSafetyContract
{
    private readonly Dictionary<string, BottleneckBatchMemberPhase> _members =
        new(StringComparer.Ordinal);
    private readonly HashSet<string> _physicallyInside =
        new(StringComparer.Ordinal);

    public BottleneckBatchSafetyContract(
        BottleneckAppointmentDirection direction,
        int maxVehicles,
        long epochEndTick)
    {
        if (!Enum.IsDefined(direction)
            || maxVehicles is < 1 or > 16
            || epochEndTick < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(direction),
                "批次方向、容量或结束拍无效。");
        }
        Direction = direction;
        MaxVehicles = maxVehicles;
        EpochEndTick = epochEndTick;
    }

    public BottleneckAppointmentDirection Direction { get; }

    public int MaxVehicles { get; }

    public long EpochEndTick { get; private set; }

    public int MemberCount => _members.Count;

    public int AwaitingEntryCount => _members.Values.Count(phase =>
        phase == BottleneckBatchMemberPhase.AdmittedAwaitingEntry);

    public int InsideCount => _members.Values.Count(phase =>
        phase == BottleneckBatchMemberPhase.Inside);

    public bool TryGetPhase(
        string robotId,
        out BottleneckBatchMemberPhase phase) =>
        _members.TryGetValue(robotId, out phase);

    public IReadOnlyDictionary<string, BottleneckBatchMemberPhase>
        CaptureMembers() =>
        new Dictionary<string, BottleneckBatchMemberPhase>(
            _members,
            StringComparer.Ordinal);

    /// <summary>未满员批次可在仍有同向需求时延长准入期限；已满员不能延长。</summary>
    public bool TryExtendEpoch(long newEndTick)
    {
        if (newEndTick <= EpochEndTick
            || _members.Count >= MaxVehicles)
        {
            return false;
        }
        EpochEndTick = newEndTick;
        return true;
    }

    public BottleneckBatchAdmission TryAdmit(
        string robotId,
        BottleneckAppointmentDirection direction,
        long tick)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        if (tick < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(tick));
        }
        if (direction != Direction)
        {
            return new(false, "batch-wrong-direction");
        }
        if (tick >= EpochEndTick)
        {
            return new(false, "batch-closed");
        }
        if (_members.ContainsKey(robotId))
        {
            return new(false, "batch-already-member");
        }
        if (_members.Count >= MaxVehicles)
        {
            return new(false, "batch-capacity-full");
        }
        _members.Add(
            robotId,
            BottleneckBatchMemberPhase.AdmittedAwaitingEntry);
        return new(true, null);
    }

    public BottleneckBatchEnterResult TryEnterAtomically(
        string robotId,
        bool isInsideDomain,
        Func<bool> tryReserveSpace)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        ArgumentNullException.ThrowIfNull(tryReserveSpace);
        if (!isInsideDomain
            || !_members.TryGetValue(
                robotId,
                out BottleneckBatchMemberPhase phase)
            || phase != BottleneckBatchMemberPhase.AdmittedAwaitingEntry)
        {
            return new(false, false, "entry-not-ready");
        }
        if (!tryReserveSpace())
        {
            return new(false, false, "spatial-reservation-rejected");
        }
        _members[robotId] = BottleneckBatchMemberPhase.Inside;
        return new(true, true, null);
    }

    public bool ConfirmExit(string robotId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        if (!_members.TryGetValue(
                robotId,
                out BottleneckBatchMemberPhase phase)
            || phase != BottleneckBatchMemberPhase.Inside)
        {
            return false;
        }
        _physicallyInside.Remove(robotId);
        return _members.Remove(robotId);
    }

    public bool ConfirmActualInside(string robotId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        if (!_members.TryGetValue(
                robotId,
                out BottleneckBatchMemberPhase phase)
            || phase != BottleneckBatchMemberPhase.Inside)
        {
            return false;
        }
        _physicallyInside.Add(robotId);
        return true;
    }

    public bool IsPhysicallyInside(string robotId) =>
        _physicallyInside.Contains(robotId);

    public bool TryRevokeAuthorizedUnentered(
        string robotId,
        Func<bool> releaseEnteringReservation)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        ArgumentNullException.ThrowIfNull(releaseEnteringReservation);
        if (!_members.TryGetValue(
                robotId,
                out BottleneckBatchMemberPhase phase)
            || phase != BottleneckBatchMemberPhase.Inside
            || _physicallyInside.Contains(robotId)
            || !releaseEnteringReservation())
        {
            return false;
        }
        return _members.Remove(robotId);
    }

    /// <summary>仅允许在确认车辆仍在控制域外时撤销尚未进入的准入。</summary>
    public bool TryRevokeUnentered(
        string robotId,
        bool confirmedOutsideDomain)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        return confirmedOutsideDomain
            && _members.TryGetValue(
                robotId,
                out BottleneckBatchMemberPhase phase)
            && phase == BottleneckBatchMemberPhase.AdmittedAwaitingEntry
            && _members.Remove(robotId);
    }

    public IReadOnlyList<BottleneckBatchViolation> InspectActualOccupants(
        IReadOnlyCollection<BottleneckBatchOccupant> observations)
    {
        ArgumentNullException.ThrowIfNull(observations);
        var violations = new List<BottleneckBatchViolation>();
        foreach (BottleneckBatchOccupant observation in observations)
        {
            if (!observation.IsInside)
            {
                continue;
            }
            if (!_members.TryGetValue(
                    observation.RobotId,
                    out BottleneckBatchMemberPhase phase))
            {
                violations.Add(new(
                    BottleneckBatchViolationCode.UnknownOccupant,
                    observation.RobotId,
                    observation.Direction));
                continue;
            }
            if (phase != BottleneckBatchMemberPhase.Inside)
            {
                violations.Add(new(
                    BottleneckBatchViolationCode.OccupantNotYetEntered,
                    observation.RobotId,
                    observation.Direction));
            }
            if (observation.Direction != Direction)
            {
                violations.Add(new(
                    BottleneckBatchViolationCode.WrongDirection,
                    observation.RobotId,
                    observation.Direction));
            }
        }
        foreach ((string robotId, BottleneckBatchMemberPhase phase) in
                 _members)
        {
            if (phase == BottleneckBatchMemberPhase.Inside
                && !observations.Any(observation =>
                    observation.IsInside
                    && string.Equals(
                        observation.RobotId,
                        robotId,
                        StringComparison.Ordinal)))
            {
                violations.Add(new(
                    BottleneckBatchViolationCode
                        .OccupantOutsideEpoch,
                    robotId,
                    null));
            }
        }
        return Array.AsReadOnly(violations.ToArray());
    }
}
