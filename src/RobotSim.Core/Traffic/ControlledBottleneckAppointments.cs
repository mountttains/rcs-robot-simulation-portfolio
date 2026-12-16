namespace RobotSim.Core.Traffic;

/// <summary>受控瓶颈的通行方向，顺序由瓶颈配置决定。</summary>
public enum BottleneckAppointmentDirection
{
    Forward = 1,
    Reverse = 2,
}

/// <summary>受控瓶颈时段预约的冻结参数。</summary>
public sealed record BottleneckAppointmentOptions(
    int SlotTicks = 10,
    int SlotsPerDirectionTurn = 2,
    int VehiclesPerSlot = 1,
    int MaxPendingPerDirection = 32,
    int MissCooldownTicks = 20)
{
    public static BottleneckAppointmentOptions Default { get; } =
        new();

    internal void Validate()
    {
        if (SlotTicks is < 1 or > 1000
            || SlotsPerDirectionTurn is < 1 or > 16
            || VehiclesPerSlot is < 1 or > 16
            || MaxPendingPerDirection is < 1 or > 256
            || MissCooldownTicks is < 0 or > 1000)
        {
            throw new ArgumentOutOfRangeException(
                nameof(SlotTicks),
                "瓶颈预约参数超出有界范围。");
        }
    }
}

public enum BottleneckAppointmentStatus
{
    Scheduled,
    Queued,
    Permitted,
    Early,
    Expired,
    Cooldown,
    QueueFull,
    AlreadyConsumed,
    DirectionChanged,
}

public sealed record BottleneckAppointmentSlot(
    string RobotId,
    BottleneckAppointmentDirection Direction,
    long StartTick,
    long EndTick,
    long Sequence);

public sealed record BottleneckAppointmentResult(
    BottleneckAppointmentStatus Status,
    BottleneckAppointmentSlot? Slot = null);

/// <summary>
/// 只管理“谁在哪个粗粒度时段获准进入”的候选表。它不持有机器人、不写
/// GridReservationTable，也不授权越过 TRAF 的空间预约；调用方必须先证明车辆
/// 在等待位停稳，并在获得准入票后再次通过实际交通预约。
/// </summary>
public sealed class ControlledBottleneckAppointmentTable
{
    private readonly BottleneckAppointmentOptions _options;
    private readonly Dictionary<string, PendingRequest> _pending =
        new(StringComparer.Ordinal);
    private readonly Dictionary<string, BottleneckAppointmentSlot> _slots =
        new(StringComparer.Ordinal);
    private readonly HashSet<string> _consumed =
        new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _cooldownUntil =
        new(StringComparer.Ordinal);
    private readonly Dictionary<BottleneckAppointmentDirection, long>
        _nextSequence = new()
        {
            [BottleneckAppointmentDirection.Forward] = 1,
            [BottleneckAppointmentDirection.Reverse] = 1,
        };
    private BottleneckAppointmentDirection? _activeDirection;
    private int _remainingTurnSlots;
    private long _currentSlotEnd;
    private int _currentSlotAssigned;
    private long _grantSequence;

    public ControlledBottleneckAppointmentTable(
        BottleneckAppointmentOptions? options = null)
    {
        _options = options ?? BottleneckAppointmentOptions.Default;
        _options.Validate();
    }

    public BottleneckAppointmentOptions Options => _options;

    public int PendingCount => _pending.Count;

    public int ScheduledCount => _slots.Count;

    public long PermittedCount { get; private set; }

    public long ExpiredCount { get; private set; }

    public long DirectionSwitchCount { get; private set; }

    public long MaxWaitTicksObserved { get; private set; }

    public bool IsAwaitingEntry(string robotId) =>
        _pending.ContainsKey(robotId)
        || _slots.ContainsKey(robotId)
        || _cooldownUntil.ContainsKey(robotId);

    /// <summary>推进已有预约的过期/冷却生命周期，不创建新请求。</summary>
    public void Advance(long tick)
    {
        if (tick < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(tick));
        }
        PruneExpired(tick);
    }

    public void Reset()
    {
        _pending.Clear();
        _slots.Clear();
        _consumed.Clear();
        _cooldownUntil.Clear();
        _nextSequence[BottleneckAppointmentDirection.Forward] = 1;
        _nextSequence[BottleneckAppointmentDirection.Reverse] = 1;
        _activeDirection = null;
        _remainingTurnSlots = 0;
        _currentSlotEnd = 0;
        _currentSlotAssigned = 0;
        _grantSequence = 0;
        PermittedCount = 0;
        ExpiredCount = 0;
        DirectionSwitchCount = 0;
        MaxWaitTicksObserved = 0;
    }

    public BottleneckAppointmentResult Request(
        string robotId,
        BottleneckAppointmentDirection direction,
        long tick)
    {
        ValidateRobotId(robotId);
        if (!Enum.IsDefined(direction))
        {
            throw new ArgumentOutOfRangeException(nameof(direction));
        }
        if (tick < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(tick));
        }
        PruneExpired(tick);

        if (_consumed.Contains(robotId))
        {
            return new BottleneckAppointmentResult(
                BottleneckAppointmentStatus.AlreadyConsumed);
        }
        if (_cooldownUntil.TryGetValue(
                robotId,
                out long cooldownUntil))
        {
            if (tick < cooldownUntil)
            {
                return new BottleneckAppointmentResult(
                    BottleneckAppointmentStatus.Cooldown);
            }
            _cooldownUntil.Remove(robotId);
        }
        if (_slots.TryGetValue(
                robotId,
                out BottleneckAppointmentSlot? existing))
        {
            return new BottleneckAppointmentResult(
                BottleneckAppointmentStatus.Scheduled,
                existing);
        }
        if (_pending.TryGetValue(
                robotId,
                out PendingRequest? pending))
        {
            if (pending.Direction != direction)
            {
                return new BottleneckAppointmentResult(
                    BottleneckAppointmentStatus.DirectionChanged);
            }
            PruneExpired(tick);
            return new BottleneckAppointmentResult(
                BottleneckAppointmentStatus.Queued);
        }
        int directionPending = _pending.Values.Count(item =>
            item.Direction == direction);
        if (directionPending >= _options.MaxPendingPerDirection)
        {
            return new BottleneckAppointmentResult(
                BottleneckAppointmentStatus.QueueFull);
        }
        long sequence = _nextSequence[direction]++;
        _pending.Add(
            robotId,
            new PendingRequest(
                robotId,
                direction,
                sequence,
                FirstReadyTick: tick));
        Pump(tick);
        return _slots.TryGetValue(
            robotId,
            out BottleneckAppointmentSlot? assigned)
            ? new BottleneckAppointmentResult(
                BottleneckAppointmentStatus.Scheduled,
                assigned)
            : new BottleneckAppointmentResult(
                BottleneckAppointmentStatus.Queued);
    }

    public BottleneckAppointmentResult TryEnter(
        string robotId,
        long tick)
    {
        ValidateRobotId(robotId);
        if (tick < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(tick));
        }
        PruneExpired(tick);
        if (_consumed.Contains(robotId))
        {
            return new BottleneckAppointmentResult(
                BottleneckAppointmentStatus.AlreadyConsumed);
        }
        if (_cooldownUntil.TryGetValue(
                robotId,
                out long cooldownUntil)
            && tick < cooldownUntil)
        {
            return new BottleneckAppointmentResult(
                BottleneckAppointmentStatus.Expired);
        }
        if (!_slots.TryGetValue(
                robotId,
                out BottleneckAppointmentSlot? slot)
            || tick < slot.StartTick)
        {
            return new BottleneckAppointmentResult(
                BottleneckAppointmentStatus.Early,
                slot);
        }
        _consumed.Add(robotId);
        _slots.Remove(robotId);
        PermittedCount++;
        return new BottleneckAppointmentResult(
            BottleneckAppointmentStatus.Permitted,
            slot);
    }

    /// <summary>车辆确认已实际驶出瓶颈后调用；未消费时段不能由调用方静默清除。</summary>
    public bool CompleteEntry(
        string robotId,
        long tick)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        PruneExpired(tick);
        return _consumed.Remove(robotId);
    }

    private void Pump(long tick)
    {
        while (_pending.Count > 0)
        {
            if (_activeDirection is null
                || _remainingTurnSlots == 0)
            {
                BottleneckAppointmentDirection? selected =
                    SelectDirection();
                if (selected is null)
                {
                    return;
                }
                if (_activeDirection is not null
                    && _activeDirection != selected)
                {
                    DirectionSwitchCount++;
                }
                _activeDirection = selected;
                _remainingTurnSlots =
                    _options.SlotsPerDirectionTurn;
            }

            PendingRequest? next = _pending.Values
                .Where(request =>
                    request.Direction == _activeDirection)
                .OrderBy(request => request.FirstReadyTick)
                .ThenBy(request => request.Sequence)
                .ThenBy(request => request.RobotId, StringComparer.Ordinal)
                .FirstOrDefault();
            if (next is null)
            {
                if (_pending.Count > 0)
                {
                    _remainingTurnSlots = 0;
                    continue;
                }
                return;
            }

            long alignedStart = AlignUp(
                tick,
                _options.SlotTicks);
            bool newSlot =
                _currentSlotAssigned >=
                    _options.VehiclesPerSlot
                || alignedStart >= _currentSlotEnd;
            long start;
            if (newSlot)
            {
                start = Math.Max(
                    alignedStart,
                    _currentSlotEnd);
                _currentSlotEnd =
                    start + _options.SlotTicks;
                _currentSlotAssigned = 0;
                _remainingTurnSlots--;
            }
            else
            {
                start = _currentSlotEnd -
                    _options.SlotTicks;
            }
            var slot = new BottleneckAppointmentSlot(
                next.RobotId,
                next.Direction,
                start,
                _currentSlotEnd,
                _grantSequence++);
            _slots.Add(next.RobotId, slot);
            _pending.Remove(next.RobotId);
            _currentSlotAssigned++;
            MaxWaitTicksObserved = Math.Max(
                MaxWaitTicksObserved,
                Math.Max(0, start - next.FirstReadyTick));
        }
    }

    private BottleneckAppointmentDirection? SelectDirection()
    {
        PendingRequest? forward = _pending.Values
            .Where(item =>
                item.Direction ==
                    BottleneckAppointmentDirection.Forward)
            .OrderBy(item => item.FirstReadyTick)
            .ThenBy(item => item.Sequence)
            .FirstOrDefault();
        PendingRequest? reverse = _pending.Values
            .Where(item =>
                item.Direction ==
                    BottleneckAppointmentDirection.Reverse)
            .OrderBy(item => item.FirstReadyTick)
            .ThenBy(item => item.Sequence)
            .FirstOrDefault();
        if (forward is null)
        {
            return reverse?.Direction;
        }
        if (reverse is null)
        {
            return forward.Direction;
        }
        return forward.FirstReadyTick < reverse.FirstReadyTick
            || forward.FirstReadyTick == reverse.FirstReadyTick
                && forward.Sequence <= reverse.Sequence
            ? forward.Direction
            : reverse.Direction;
    }

    private void PruneExpired(long tick)
    {
        foreach ((string robotId, BottleneckAppointmentSlot slot) in
                 _slots.ToArray())
        {
            if (tick < slot.EndTick)
            {
                continue;
            }
            _slots.Remove(robotId);
            _consumed.Remove(robotId);
            ExpiredCount++;
            _cooldownUntil[robotId] =
                tick + _options.MissCooldownTicks;
        }
    }

    private static long AlignUp(long tick, int slotTicks) =>
        tick % slotTicks == 0
            ? tick
            : checked(
                tick - tick % slotTicks +
                slotTicks);

    private static void ValidateRobotId(string robotId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
    }

    private sealed record PendingRequest(
        string RobotId,
        BottleneckAppointmentDirection Direction,
        long Sequence,
        long FirstReadyTick);
}
