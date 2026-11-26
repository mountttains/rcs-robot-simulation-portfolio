namespace RobotSim.Core.Traffic;

/// <summary>死锁受害者选择规则。</summary>
public enum DeadlockVictimRule
{
    /// <summary>等待时间最长者先退让；平手看剩余路径最短，再平手按编号升序。</summary>
    LongestWaiting = 0,

    /// <summary>剩余路径最短者先退让（退让代价占其总里程比例最小）。</summary>
    ShortestRemaining = 1,

    /// <summary>
    /// 随机选一个候选者。**仅用于反向实验与压力测试**：随机会让同一场景
    /// 每次选出不同受害者，破坏「同种子结果一致」这条不变量。
    /// </summary>
    Random = 2,
}

/// <summary>
/// 一个可退让的候选者：谁、等了多久、还剩多少路、退到哪、第一步落在哪。
/// </summary>
/// <param name="RobotId">机器人编号。</param>
/// <param name="WaitingSinceTick">进入等待的 tick，越早代表等得越久。</param>
/// <param name="RemainingPathCells">剩余路径格数。</param>
/// <param name="SafeTarget">最终退到的安全格。</param>
/// <param name="FirstStep">退让第一步的落点（逐格后退，不跳格）。</param>
/// <param name="RequiresReplan">退到的位置不在既定路径上，退完需重新规划。</param>
public readonly record struct RecoveryCandidate(
    string RobotId,
    long WaitingSinceTick,
    int RemainingPathCells,
    Map.GridPosition SafeTarget,
    Map.GridPosition FirstStep,
    bool RequiresReplan);

/// <summary>
/// 死锁受害者选择策略。**纯决策，不移动任何机器人**。
/// </summary>
/// <remarks>
/// <para>
/// 之所以单独成类而不写在 <see cref="TrafficController"/> 里：交通控制只裁决资源，
/// 「退谁」是调度层的问题；本类保持无状态、无副作用，可以脱离仿真单独测试，
/// 也方便把规则换成别的实现做反向实验。
/// </para>
/// <para>
/// <b>受害者选择规则是假设，待与导师确认。</b> 依据：
/// <list type="bullet">
///   <item>优先等得最久的车——它已经在队头饿着，再让它白等一次会把已有等待清零；</item>
///   <item>平手时选剩余路径短的车——退一格占其总里程比例最小，总代价最小；</item>
///   <item>再平手按编号升序——只为让同一场景每次选同一台，保证恢复过程可复现。</item>
/// </list>
/// 这三条都能被换成别的口径（例如按任务优先级、按电量），换掉后单测里的
/// 到达判据仍然成立，只有「选谁」的断言会变。
/// </para>
/// </remarks>
public static class DeadlockRecoveryPolicy
{
    /// <summary>
    /// 从候选者中挑一个受害者。候选为空返回 null。
    /// </summary>
    /// <param name="candidates">可退让的候选者。</param>
    /// <param name="rule">选择规则。</param>
    /// <param name="random">仅 <see cref="DeadlockVictimRule.Random"/> 时使用；必须由调用方按种子构造。</param>
    public static RecoveryCandidate? SelectVictim(
        IReadOnlyList<RecoveryCandidate> candidates,
        DeadlockVictimRule rule,
        Random? random = null)
    {
        ArgumentNullException.ThrowIfNull(candidates);

        if (candidates.Count == 0)
        {
            return null;
        }

        IEnumerable<RecoveryCandidate> ordered = rule switch
        {
            DeadlockVictimRule.ShortestRemaining => candidates
                .OrderBy(c => c.RemainingPathCells)
                .ThenBy(c => c.WaitingSinceTick)
                .ThenBy(c => c.RobotId, StringComparer.Ordinal),

            DeadlockVictimRule.Random => candidates
                .OrderBy(c => c.RobotId, StringComparer.Ordinal),

            // 默认按「等待最久优先」。
            _ => candidates
                .OrderBy(c => c.WaitingSinceTick)
                .ThenBy(c => c.RemainingPathCells)
                .ThenBy(c => c.RobotId, StringComparer.Ordinal),
        };

        RecoveryCandidate[] sorted = ordered.ToArray();

        if (rule == DeadlockVictimRule.Random)
        {
            // 没有随机源时退化为确定性选择，绝不悄悄引入不可复现行为。
            if (random is null)
            {
                return sorted[0];
            }

            return sorted[random.Next(sorted.Length)];
        }

        return sorted[0];
    }
}
