namespace RobotSim.Core.Simulation;

/// <summary>单车死锁恢复记账的只读检查点。</summary>
public readonly record struct DeadlockRecoveryCheckpoint(
    int RecoveryAttempts,
    long RetreatCooldownUntilTick,
    long DeadlockSinceTick,
    long RetryNotBeforeTick);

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

    /// <summary>退让冷却截止 tick。</summary>
    public long RetreatCooldownUntilTick { get; private set; }

    /// <summary>首次进入当前死锁环的 tick；-1 表示不在环中。</summary>
    public long DeadlockSinceTick { get; private set; } = -1;

    /// <summary>死锁恢复失败后最早允许重试的 tick。</summary>
    public long RetryNotBeforeTick { get; private set; }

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
        RetryNotBeforeTick = 0;
    }

    public void ResetAttempts()
    {
        RecoveryAttempts = 0;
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

    internal DeadlockRecoveryCheckpoint CaptureCheckpoint() =>
        new(
            RecoveryAttempts,
            RetreatCooldownUntilTick,
            DeadlockSinceTick,
            RetryNotBeforeTick);

    internal void RestoreCheckpoint(
        DeadlockRecoveryCheckpoint checkpoint)
    {
        ValidateCheckpoint(checkpoint);

        RecoveryAttempts = checkpoint.RecoveryAttempts;
        RetreatCooldownUntilTick =
            checkpoint.RetreatCooldownUntilTick;
        DeadlockSinceTick = checkpoint.DeadlockSinceTick;
        RetryNotBeforeTick = checkpoint.RetryNotBeforeTick;
    }

    internal static void ValidateCheckpoint(
        DeadlockRecoveryCheckpoint checkpoint)
    {
        if (checkpoint.RecoveryAttempts < 0
            || checkpoint.RetreatCooldownUntilTick < 0
            || checkpoint.DeadlockSinceTick < -1
            || checkpoint.RetryNotBeforeTick < 0)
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
        long cooldownTicks)
    {
        ValidateTick(nowTick, nameof(nowTick));
        ValidateTick(cooldownTicks, nameof(cooldownTicks));
        if (cooldownTicks <= 0 ||
            nowTick < RetryNotBeforeTick)
        {
            return false;
        }

        ResetAttempts();
        ClearCycle();
        return true;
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
