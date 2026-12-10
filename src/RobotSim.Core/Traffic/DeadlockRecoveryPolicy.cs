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
/// <param name="PeerRouteOverlapCells">退让目标/首步落在环内其他车辆剩余路径上的格数。</param>
/// <param name="PeerRoutePathOverlapCells">完整退让路径落在同伴未来路径上的格数。</param>
/// <param name="PeerRouteReentryPressure">按同伴路径中距当前位置的权重累计的重新进入压力。</param>
/// <param name="PostRetreatPathCost">从退让目标重新规划回原目标所需步数。</param>
/// <param name="PostRetreatPathOverlapCells">重新规划路径与同伴未来路径重叠的格数。</param>
/// <param name="PostRetreatReentryPressure">重新规划路径的加权重入压力。</param>
/// <param name="PostRetreatPlanningFailed">完成退让后无法重新规划回原目标。</param>
/// <param name="DispatchOrder">当前拍内的机器人调度顺序，0 为最先调度。</param>
/// <param name="HeldReservationCells">机器人当前持有的交通预约格数。</param>
public readonly record struct RecoveryCandidate(
    string RobotId,
    long WaitingSinceTick,
    int RemainingPathCells,
    Map.GridPosition SafeTarget,
    Map.GridPosition FirstStep,
    bool RequiresReplan,
    int PeerRouteOverlapCells = 0,
    int PeerRoutePathOverlapCells = 0,
    int PeerRouteReentryPressure = 0,
    int PostRetreatPathCost = 0,
    int PostRetreatPathOverlapCells = 0,
    int PostRetreatReentryPressure = 0,
    bool PostRetreatPlanningFailed = false,
    int TaskPriority = 0,
    int DispatchOrder = 0,
    int HeldReservationCells = 0);

/// <summary>只读查询机器人当前非终态任务的业务优先级；0 表示无优先级上下文。</summary>
public delegate int RobotTaskPriorityLookup(string robotId);

/// <summary>只读查询机器人当前是否仍绑定活动任务。</summary>
public delegate bool RobotTaskPresenceLookup(string robotId);

/// <summary>一次死锁受害者选择请求。</summary>
/// <remarks>
/// 候选为空表示本拍没有可退让对象，策略应返回 <see langword="null"/>。
/// 候选必须属于本次检测到的环；环中可以包含因失败、冷却或无安全格而未形成候选的成员。
/// </remarks>
public readonly record struct DeadlockVictimSelectionRequest(
    IReadOnlyList<RecoveryCandidate> Candidates,
    DeadlockVictimRule Rule,
    Random? Random,
    long Tick,
    IReadOnlyList<string> Cycle);

/// <summary>
/// 死锁受害者选择端口；实现必须是纯决策且不得移动机器人。
/// 返回值必须为请求中某个候选的原值或 <see langword="null"/>，不得构造请求之外的候选。
/// </summary>
public interface IDeadlockVictimPolicy
{
    RecoveryCandidate? SelectVictim(DeadlockVictimSelectionRequest request);
}

/// <summary>死锁受害者策略的可选稳定身份。</summary>
public interface IDeadlockVictimPolicyIdentity : IPolicyIdentity
{
}

/// <summary>声明策略需要完整的退让后重新规划风险指标。</summary>
public interface IPostRetreatRiskAwareDeadlockVictimPolicy
    : IDeadlockVictimPolicy
{
}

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
        EnsureRuleDefined(rule, nameof(rule));
        RecoveryCandidate[] snapshot = ValidateCandidates(
            candidates,
            tick: null,
            candidateParameterName: nameof(candidates));

        if (snapshot.Length == 0)
        {
            return null;
        }

        return SelectValidatedVictim(snapshot, rule, random);
    }

    private static RecoveryCandidate SelectValidatedVictim(
        RecoveryCandidate[] candidates,
        DeadlockVictimRule rule,
        Random? random)
    {
        IEnumerable<RecoveryCandidate> ordered = rule switch
        {
            DeadlockVictimRule.LongestWaiting => candidates
                .OrderBy(c => c.WaitingSinceTick)
                .ThenBy(c => c.RemainingPathCells)
                .ThenBy(c => c.RobotId, StringComparer.Ordinal),

            DeadlockVictimRule.ShortestRemaining => candidates
                .OrderBy(c => c.RemainingPathCells)
                .ThenBy(c => c.WaitingSinceTick)
                .ThenBy(c => c.RobotId, StringComparer.Ordinal),

            DeadlockVictimRule.Random => candidates
                .OrderBy(c => c.RobotId, StringComparer.Ordinal),

            _ => throw new ArgumentOutOfRangeException(
                nameof(rule),
                rule,
                "未定义的死锁受害者选择规则。"),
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

    /// <summary>校验带环上下文的完整选择请求，并返回默认规则的选择结果。</summary>
    internal static RecoveryCandidate? SelectVictim(
        DeadlockVictimSelectionRequest request)
    {
        RecoveryCandidate[] candidates = ValidateSelectionRequest(request);
        return candidates.Length == 0
            ? null
            : SelectValidatedVictim(candidates, request.Rule, request.Random);
    }

    /// <summary>校验完整请求；返回按请求顺序复制的候选快照。</summary>
    internal static RecoveryCandidate[] ValidateSelectionRequest(
        DeadlockVictimSelectionRequest request)
    {
        EnsureRuleDefined(request.Rule, nameof(request));

        if (request.Tick < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(request),
                request.Tick,
                "死锁受害者选择 tick 不得为负数。");
        }

        RecoveryCandidate[] candidates = ValidateCandidates(
            request.Candidates,
            request.Tick,
            nameof(request));
        string[] cycle = ValidateCycle(request.Cycle, nameof(request));

        var cycleIds = new HashSet<string>(cycle, StringComparer.Ordinal);
        foreach (RecoveryCandidate candidate in candidates)
        {
            if (!cycleIds.Contains(candidate.RobotId))
            {
                throw new ArgumentException(
                    $"候选机器人 {candidate.RobotId} 不属于本次死锁环。",
                    nameof(request));
            }
        }

        return candidates;
    }

    private static RecoveryCandidate[] ValidateCandidates(
        IReadOnlyList<RecoveryCandidate>? candidates,
        long? tick,
        string candidateParameterName)
    {
        if (candidates is null)
        {
            throw new ArgumentNullException(candidateParameterName);
        }

        var snapshot = new RecoveryCandidate[candidates.Count];
        var robotIds = new HashSet<string>(StringComparer.Ordinal);

        for (int index = 0; index < candidates.Count; index++)
        {
            RecoveryCandidate candidate = candidates[index];
            ValidateCandidate(candidate, tick, candidateParameterName, index);

            if (!robotIds.Add(candidate.RobotId))
            {
                throw new ArgumentException(
                    $"候选机器人编号 {candidate.RobotId} 重复。",
                    candidateParameterName);
            }

            snapshot[index] = candidate;
        }

        return snapshot;
    }

    private static void ValidateCandidate(
        RecoveryCandidate candidate,
        long? tick,
        string parameterName,
        int index)
    {
        string label = $"候选[{index}]";

        if (string.IsNullOrWhiteSpace(candidate.RobotId))
        {
            throw new ArgumentException(
                $"{label} 的机器人编号不能为空。",
                parameterName);
        }

        EnsureNonNegative(
            candidate.WaitingSinceTick,
            $"{label}.WaitingSinceTick",
            parameterName);
        if (tick is { } currentTick &&
            candidate.WaitingSinceTick > currentTick)
        {
            throw new ArgumentOutOfRangeException(
                parameterName,
                candidate.WaitingSinceTick,
                $"{label}.WaitingSinceTick 不得晚于请求 tick {currentTick}。");
        }

        EnsureNonNegative(
            candidate.RemainingPathCells,
            $"{label}.RemainingPathCells",
            parameterName);
        EnsureNonNegative(
            candidate.SafeTarget.Row,
            $"{label}.SafeTarget.Row",
            parameterName);
        EnsureNonNegative(
            candidate.SafeTarget.Column,
            $"{label}.SafeTarget.Column",
            parameterName);
        EnsureNonNegative(
            candidate.FirstStep.Row,
            $"{label}.FirstStep.Row",
            parameterName);
        EnsureNonNegative(
            candidate.FirstStep.Column,
            $"{label}.FirstStep.Column",
            parameterName);
        EnsureNonNegative(
            candidate.PeerRouteOverlapCells,
            $"{label}.PeerRouteOverlapCells",
            parameterName);
        EnsureNonNegative(
            candidate.PeerRoutePathOverlapCells,
            $"{label}.PeerRoutePathOverlapCells",
            parameterName);
        EnsureNonNegative(
            candidate.PeerRouteReentryPressure,
            $"{label}.PeerRouteReentryPressure",
            parameterName);
        EnsureNonNegative(
            candidate.PostRetreatPathCost,
            $"{label}.PostRetreatPathCost",
            parameterName);
        EnsureNonNegative(
            candidate.PostRetreatPathOverlapCells,
            $"{label}.PostRetreatPathOverlapCells",
            parameterName);
        EnsureNonNegative(
            candidate.PostRetreatReentryPressure,
            $"{label}.PostRetreatReentryPressure",
            parameterName);
        EnsureNonNegative(
            candidate.DispatchOrder,
            $"{label}.DispatchOrder",
            parameterName);
        EnsureNonNegative(
            candidate.HeldReservationCells,
            $"{label}.HeldReservationCells",
            parameterName);
    }

    private static string[] ValidateCycle(
        IReadOnlyList<string>? cycle,
        string parameterName)
    {
        if (cycle is null)
        {
            throw new ArgumentNullException(parameterName);
        }

        var snapshot = new string[cycle.Count];
        var robotIds = new HashSet<string>(StringComparer.Ordinal);
        for (int index = 0; index < cycle.Count; index++)
        {
            string robotId = cycle[index];
            if (string.IsNullOrWhiteSpace(robotId))
            {
                throw new ArgumentException(
                    $"死锁环成员[{index}]的机器人编号不能为空。",
                    parameterName);
            }

            if (!robotIds.Add(robotId))
            {
                throw new ArgumentException(
                    $"死锁环成员机器人编号 {robotId} 重复。",
                    parameterName);
            }

            snapshot[index] = robotId;
        }

        return snapshot;
    }

    private static void EnsureRuleDefined(
        DeadlockVictimRule rule,
        string parameterName)
    {
        if (!Enum.IsDefined(typeof(DeadlockVictimRule), rule))
        {
            throw new ArgumentOutOfRangeException(
                parameterName,
                rule,
                "未定义的死锁受害者选择规则。");
        }
    }

    private static void EnsureNonNegative(
        long value,
        string fieldName,
        string parameterName)
    {
        if (value < 0)
        {
            throw new ArgumentOutOfRangeException(
                parameterName,
                value,
                $"{fieldName} 不得为负数。");
        }
    }
}

/// <summary>
/// 将既有规则枚举适配为可注入端口；默认行为与静态实现完全一致。
/// </summary>
public sealed class ConfiguredDeadlockVictimPolicy
    : IDeadlockVictimPolicy,
      IDeadlockVictimPolicyIdentity
{
    public string PolicyId => nameof(ConfiguredDeadlockVictimPolicy);

    public RecoveryCandidate? SelectVictim(DeadlockVictimSelectionRequest request) =>
        DeadlockRecoveryPolicy.SelectVictim(request);
}
