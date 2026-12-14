using RobotSim.Core.Map;

namespace RobotSim.Core.Simulation;

/// <summary>退让完成后等待原阻塞关系解除的有界屏障。</summary>
public readonly record struct PostRetreatBarrier(
    GridPosition BlockingCell,
    string BlockingRobotId,
    long UntilTick);

/// <summary>单车死锁恢复记账的只读检查点。</summary>
public readonly record struct DeadlockRecoveryCheckpoint(
    int RecoveryAttempts,
    long RetreatCooldownUntilTick,
    long DeadlockSinceTick,
    long RetryNotBeforeTick,
    GridPosition? PostRetreatBarrierCell = null,
    string? PostRetreatBarrierRobotId = null,
    long PostRetreatBarrierUntilTick = 0,
    int FurthestPathIndex = -1,
    GridPosition[]? RetreatReentryCells = null,
    long RetreatReentryUntilTick = 0);

/// <summary>
/// 单车死锁恢复策略状态。
/// </summary>
/// <remarks>
/// 本类型只保存 Fleet/TRAF 的恢复记账，不持有活动退让计划；
/// 退让目标、下一步和重规划要求由 <see cref="PathExecutionState"/> 持有。
/// </remarks>
public sealed class DeadlockRecoveryState
{
    /// <summary>连续死锁退让次数。</summary>
    public int RecoveryAttempts { get; private set; }

    /// <summary>
    /// 当前恢复上下文中已经达到的最远路径游标。
    /// 只有超过此值才视为实质前进；仅返回同一格或执行动作不重置尝试次数。
    /// </summary>
    public int FurthestPathIndex { get; private set; } = -1;

    /// <summary>退让冷却截止 tick。</summary>
    public long RetreatCooldownUntilTick { get; private set; }

    /// <summary>首次进入当前死锁环的 tick；-1 表示不在环中。</summary>
    public long DeadlockSinceTick { get; private set; } = -1;

    /// <summary>死锁恢复失败后最早允许重试的 tick。</summary>
    public long RetryNotBeforeTick { get; private set; }

    private GridPosition? _postRetreatBarrierCell;
    private string? _postRetreatBarrierRobotId;
    private long _postRetreatBarrierUntilTick;
    private GridPosition[] _retreatReentryCells = Array.Empty<GridPosition>();
    private long _retreatReentryUntilTick;

    public void ResetAttemptsAndCooldown()
    {
        RecoveryAttempts = 0;
        RetreatCooldownUntilTick = 0;
    }

    /// <summary>新目标、人工接管或停止后重置全部恢复上下文。</summary>
    public void ResetForNewContext()
    {
        ResetAttemptsAndCooldown();
        ClearCycle();
        ClearPostRetreatBarrier();
        RetryNotBeforeTick = 0;
        FurthestPathIndex = -1;
        ClearRetreatReentryAvoidance();
    }

    public void ResetAttempts()
    {
        RecoveryAttempts = 0;
    }

    /// <summary>
    /// 在新路径上下文中重置失败循环。调用方必须确认路径已被成功替换，
    /// 而不是仅因自动重试重新规划了同一目标。
    /// </summary>
    public void ResetForNewPathContext(int pathIndex)
    {
        ValidatePathIndex(pathIndex);
        ResetAttemptsAndCooldown();
        ClearCycle();
        RetryNotBeforeTick = 0;
        ClearPostRetreatBarrier();
        FurthestPathIndex = pathIndex;
        ClearRetreatReentryAvoidance();
    }

    /// <summary>
    /// 仅当路径游标超过当前恢复代的历史最远值时，才把尝试次数视为已有实质进展并清零。
    /// </summary>
    /// <returns>本次观察到新的最远游标时返回 true。</returns>
    public bool ObservePathProgress(int pathIndex)
    {
        ValidatePathIndex(pathIndex);
        if (pathIndex <= FurthestPathIndex)
        {
            return false;
        }

        FurthestPathIndex = pathIndex;
        ResetAttempts();
        return true;
    }

    public void RecordAttempt()
    {
        if (RecoveryAttempts == int.MaxValue)
        {
            throw new InvalidOperationException(
                "死锁恢复尝试次数已达到可表示上限。");
        }

        RecoveryAttempts++;
    }

    /// <summary>
    /// 记录一次退让尝试，并把当前路径游标纳入无进展判定基线。
    /// </summary>
    public void RecordAttempt(int pathIndex)
    {
        ValidatePathIndex(pathIndex);
        if (pathIndex > FurthestPathIndex)
        {
            FurthestPathIndex = pathIndex;
        }

        RecordAttempt();
    }

    public void BeginRetreatCooldown(long nowTick, long durationTicks)
    {
        ValidateTick(nowTick, nameof(nowTick));
        ValidateTick(durationTicks, nameof(durationTicks));
        RetreatCooldownUntilTick = durationTicks > long.MaxValue - nowTick
            ? long.MaxValue
            : nowTick + durationTicks;
    }

    public bool IsRetreatCoolingDown(long nowTick)
    {
        ValidateTick(nowTick, nameof(nowTick));
        return nowTick < RetreatCooldownUntilTick;
    }

    public void ClearCycle()
    {
        DeadlockSinceTick = -1;
    }

    public void BeginCycleIfNeeded(long nowTick)
    {
        ValidateTick(nowTick, nameof(nowTick));
        if (DeadlockSinceTick < 0)
        {
            DeadlockSinceTick = nowTick;
        }
    }

    public long CycleAge(long nowTick)
    {
        ValidateTick(nowTick, nameof(nowTick));
        if (DeadlockSinceTick < 0)
        {
            return 0;
        }

        if (nowTick < DeadlockSinceTick)
        {
            throw new ArgumentOutOfRangeException(
                nameof(nowTick),
                nowTick,
                $"当前 tick 不得早于死锁开始 tick {DeadlockSinceTick}。");
        }

        return nowTick - DeadlockSinceTick;
    }

    public void DeferRetryUntil(long tick)
    {
        ValidateTick(tick, nameof(tick));
        RetryNotBeforeTick = tick;
    }

    /// <summary>记录退让完成后必须等待解除的原始阻塞关系。</summary>
    public void BeginPostRetreatBarrier(
        GridPosition blockingCell,
        string blockingRobotId,
        long nowTick,
        int durationTicks)
    {
        ValidateTick(nowTick, nameof(nowTick));
        if (durationTicks < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(durationTicks),
                durationTicks,
                "退让后屏障时长不能为负。");
        }

        if (blockingCell.Row < 0 || blockingCell.Column < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(blockingCell),
                blockingCell,
                "退让后屏障格不能为负。");
        }

        if (string.IsNullOrWhiteSpace(blockingRobotId) ||
            blockingRobotId.Length > 128 ||
            blockingRobotId.Any(char.IsControl) ||
            !string.Equals(
                blockingRobotId,
                blockingRobotId.Trim(),
                StringComparison.Ordinal))
        {
            throw new ArgumentException(
                "退让后屏障阻塞方编号无效。",
                nameof(blockingRobotId));
        }

        if (durationTicks == 0)
        {
            ClearPostRetreatBarrier();
            return;
        }

        _postRetreatBarrierCell = blockingCell;
        _postRetreatBarrierRobotId = blockingRobotId;
        _postRetreatBarrierUntilTick =
            durationTicks > long.MaxValue - nowTick
                ? long.MaxValue
                : nowTick + durationTicks;
    }

    public bool TryGetPostRetreatBarrier(out PostRetreatBarrier barrier)
    {
        if (_postRetreatBarrierCell is { } cell &&
            _postRetreatBarrierRobotId is { } robotId)
        {
            barrier = new PostRetreatBarrier(
                cell,
                robotId,
                _postRetreatBarrierUntilTick);
            return true;
        }

        barrier = default;
        return false;
    }

    public void ClearPostRetreatBarrier()
    {
        _postRetreatBarrierCell = null;
        _postRetreatBarrierRobotId = null;
        _postRetreatBarrierUntilTick = 0;
    }

    /// <summary>
    /// 退让后临时避开原环内其它车辆当前占用的格和剩余路径。
    /// </summary>
    /// <remarks>
    /// 该集合只作为规划软代价，不是交通占用真值。它用于阻止受害者退让后
    /// 立刻沿同一冲突路径重新进入原死锁环；没有替代路线时仍允许规划器穿越，
    /// 最终安全仍由交通仲裁保证。
    /// </remarks>
    public void BeginRetreatReentryAvoidance(
        IEnumerable<GridPosition> cells,
        long nowTick,
        int durationTicks)
    {
        ArgumentNullException.ThrowIfNull(cells);
        ValidateTick(nowTick, nameof(nowTick));
        if (durationTicks < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(durationTicks),
                durationTicks,
                "退让后防重入时长不能为负。");
        }

        GridPosition[] snapshot = cells
            .Distinct()
            .OrderBy(cell => cell.Row)
            .ThenBy(cell => cell.Column)
            .ToArray();
        if (snapshot.Any(cell =>
                cell.Row < 0 ||
                cell.Column < 0) ||
            snapshot.Length > 4_096)
        {
            throw new ArgumentOutOfRangeException(
                nameof(cells),
                "退让后防重入格必须非负且不超过 4096 个。");
        }

        if (durationTicks == 0 || snapshot.Length == 0)
        {
            ClearRetreatReentryAvoidance();
            return;
        }

        _retreatReentryCells = snapshot;
        _retreatReentryUntilTick =
            durationTicks > long.MaxValue - nowTick
                ? long.MaxValue
                : nowTick + durationTicks;
    }

    public bool TryGetRetreatReentryCells(
        long nowTick,
        out IReadOnlyList<GridPosition> cells)
    {
        ValidateTick(nowTick, nameof(nowTick));
        if (_retreatReentryCells.Length == 0 ||
            nowTick >= _retreatReentryUntilTick)
        {
            ClearRetreatReentryAvoidance();
            cells = Array.Empty<GridPosition>();
            return false;
        }

        cells = Array.AsReadOnly(_retreatReentryCells);
        return true;
    }

    public void ClearRetreatReentryAvoidance()
    {
        _retreatReentryCells = Array.Empty<GridPosition>();
        _retreatReentryUntilTick = 0;
    }

    internal DeadlockRecoveryCheckpoint CaptureCheckpoint() =>
        new(
            RecoveryAttempts,
            RetreatCooldownUntilTick,
            DeadlockSinceTick,
            RetryNotBeforeTick,
            _postRetreatBarrierCell,
            _postRetreatBarrierRobotId,
            _postRetreatBarrierUntilTick,
            FurthestPathIndex,
            _retreatReentryCells.Length == 0
                ? null
                : _retreatReentryCells.ToArray(),
            _retreatReentryUntilTick);

    internal void RestoreCheckpoint(
        DeadlockRecoveryCheckpoint checkpoint)
    {
        ValidateCheckpoint(checkpoint);

        RecoveryAttempts = checkpoint.RecoveryAttempts;
        RetreatCooldownUntilTick =
            checkpoint.RetreatCooldownUntilTick;
        DeadlockSinceTick = checkpoint.DeadlockSinceTick;
        RetryNotBeforeTick = checkpoint.RetryNotBeforeTick;
        _postRetreatBarrierCell =
            checkpoint.PostRetreatBarrierCell;
        _postRetreatBarrierRobotId =
            checkpoint.PostRetreatBarrierRobotId;
        _postRetreatBarrierUntilTick =
            checkpoint.PostRetreatBarrierUntilTick;
        FurthestPathIndex = checkpoint.FurthestPathIndex;
        _retreatReentryCells =
            checkpoint.RetreatReentryCells?.ToArray() ??
            Array.Empty<GridPosition>();
        _retreatReentryUntilTick =
            checkpoint.RetreatReentryUntilTick;
    }

    internal static void ValidateCheckpoint(
        DeadlockRecoveryCheckpoint checkpoint)
    {
        if (checkpoint.RecoveryAttempts < 0
            || checkpoint.RetreatCooldownUntilTick < 0
            || checkpoint.DeadlockSinceTick < -1
            || checkpoint.RetryNotBeforeTick < 0
            || checkpoint.FurthestPathIndex < -1
            || checkpoint.PostRetreatBarrierUntilTick < 0
            || checkpoint.RetreatReentryUntilTick < 0
            || checkpoint.RetreatReentryCells is { Length: > 4_096 }
            || checkpoint.RetreatReentryCells is { } reentryCells &&
                reentryCells.Any(cell =>
                    cell.Row < 0 ||
                    cell.Column < 0)
            || (checkpoint.RetreatReentryCells is null ||
                checkpoint.RetreatReentryCells.Length == 0) &&
                checkpoint.RetreatReentryUntilTick != 0
            || checkpoint.PostRetreatBarrierCell is { } barrierCell &&
                (barrierCell.Row < 0 ||
                 barrierCell.Column < 0)
            || (checkpoint.PostRetreatBarrierCell is null) !=
                (checkpoint.PostRetreatBarrierRobotId is null)
            || checkpoint.PostRetreatBarrierRobotId is { } barrierRobot &&
                (string.IsNullOrWhiteSpace(barrierRobot) ||
                 barrierRobot.Length > 128 ||
                 barrierRobot.Any(char.IsControl) ||
                 !string.Equals(
                     barrierRobot,
                     barrierRobot.Trim(),
                     StringComparison.Ordinal))
            || checkpoint.PostRetreatBarrierCell is null &&
                checkpoint.PostRetreatBarrierUntilTick != 0)
        {
            throw new ArgumentException(
                "死锁恢复检查点包含负计数或非法 tick。",
                nameof(checkpoint));
        }
    }

    /// <summary>
    /// 在冷却启用且已到期时开始一次全新的恢复尝试。
    /// </summary>
    /// <returns>允许自动重试时返回 true；冷却禁用或尚未到期时状态不变。</returns>
    public bool TryBeginAutomaticRetry(
        long nowTick,
        long cooldownTicks,
        int maxRecoveryAttempts) =>
        TryBeginAutomaticRetry(
            nowTick,
            cooldownTicks,
            maxRecoveryAttempts,
            resetRecoveryBudget: false);

    /// <summary>
    /// 开始一次新的恢复周期；可把上一周期的尝试次数清零。
    /// </summary>
    /// <remarks>
    /// 自动恢复开启时，最大尝试次数约束的是“一个恢复周期”，不是车辆整个生命期。
    /// 否则第 8 次失败后即使配置了冷却也无法再次恢复，车辆会永久停机。
    /// </remarks>
    public bool TryBeginAutomaticRetry(
        long nowTick,
        long cooldownTicks,
        int maxRecoveryAttempts,
        bool resetRecoveryBudget)
    {
        ValidateTick(nowTick, nameof(nowTick));
        ValidateTick(cooldownTicks, nameof(cooldownTicks));
        if (maxRecoveryAttempts < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxRecoveryAttempts),
                maxRecoveryAttempts,
                "最大恢复尝试次数不能为负。");
        }

        if (!resetRecoveryBudget &&
                RecoveryAttempts >= maxRecoveryAttempts ||
            cooldownTicks <= 0 ||
            nowTick < RetryNotBeforeTick)
        {
            return false;
        }

        ClearCycle();
        if (resetRecoveryBudget)
        {
            ResetAttemptsAndCooldown();
            ClearPostRetreatBarrier();
            ClearRetreatReentryAvoidance();
            RetryNotBeforeTick = 0;
        }

        return true;
    }

    private static void ValidatePathIndex(int pathIndex)
    {
        if (pathIndex < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(pathIndex),
                pathIndex,
                "路径游标不能为负。");
        }
    }

    private static void ValidateTick(long tick, string parameterName)
    {
        if (tick < 0)
        {
            throw new ArgumentOutOfRangeException(
                parameterName,
                tick,
                "tick 不能为负。");
        }
    }
}
