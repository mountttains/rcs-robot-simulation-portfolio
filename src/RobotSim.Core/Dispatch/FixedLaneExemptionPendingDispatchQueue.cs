using RobotSim.Core.Map;

namespace RobotSim.Core.Dispatch;

/// <summary>等待有限反向豁免的独立任务需求；不持有也不占用机器人。</summary>
public sealed record FixedLaneExemptionPendingDemand(
    string TaskId,
    GridPosition PickupCell,
    long EnqueuedTick,
    IReadOnlyList<GridPosition>? PreferredRoute = null);

/// <summary>一次候选绑定的提交结果；Committed 才能表示许可与路径已原子安装。</summary>
public sealed record FixedLaneExemptionPendingBindingResult(
    bool Committed,
    string? RobotId,
    long? GrantToken,
    string? Reason,
    IReadOnlyList<GridPosition>? Route = null)
{
    public static FixedLaneExemptionPendingBindingResult Deferred(
        string reason) =>
        new(false, null, null, reason);
}

/// <summary>
/// 绑定事务必须验证并同时提交：机器人当前连续位置、入口可执行、车道空、
/// 出口可驶出、方向许可和路径安装；失败不得留下部分绑定。
/// </summary>
public interface IFixedLaneExemptionPendingBindingTransaction
{
    FixedLaneExemptionPendingBindingResult TryCommit(
        FixedLaneExemptionPendingDemand demand,
        string robotId,
        long tick);
}

public sealed record FixedLaneExemptionPendingDispatchReceipt(
    string TaskId,
    string RobotId,
    long GrantToken,
    long CommittedTick,
    IReadOnlyList<GridPosition>? Route = null);

/// <summary>
/// 独立待分发集合。任务在绑定事务成功前一直留在这里，不进入robot-to-task映射；
/// 每次可尝试多个候选机器人，但最多只有一个事务能成功移除需求。
/// </summary>
public sealed class FixedLaneExemptionPendingDispatchQueue
{
    private readonly Dictionary<string, FixedLaneExemptionPendingDemand>
        _pending = new(StringComparer.Ordinal);

    public int Count => _pending.Count;
    public long EnqueuedCount { get; private set; }
    public long CommitAttemptCount { get; private set; }
    public long CommittedCount { get; private set; }
    public long DeferredAttemptCount { get; private set; }

    public IReadOnlyList<FixedLaneExemptionPendingDemand>
        CaptureDemands() =>
        Array.AsReadOnly(_pending.Values
            .OrderBy(item => item.EnqueuedTick)
            .ThenBy(item => item.TaskId, StringComparer.Ordinal)
            .ToArray());

    public void Enqueue(FixedLaneExemptionPendingDemand demand)
    {
        ArgumentNullException.ThrowIfNull(demand);
        ArgumentException.ThrowIfNullOrWhiteSpace(demand.TaskId);
        if (demand.EnqueuedTick < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(demand),
                "待分发需求入队拍不能为负。");
        }
        if (!_pending.TryAdd(demand.TaskId, demand))
        {
            throw new ArgumentException(
                $"任务 {demand.TaskId} 已在豁免待分发队列。",
                nameof(demand));
        }
        EnqueuedCount++;
    }

    public bool TryDispatch(
        string taskId,
        IReadOnlyList<string> candidateRobotIds,
        long tick,
        IFixedLaneExemptionPendingBindingTransaction transaction,
        out FixedLaneExemptionPendingDispatchReceipt? receipt)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(taskId);
        ArgumentNullException.ThrowIfNull(candidateRobotIds);
        ArgumentNullException.ThrowIfNull(transaction);
        if (tick < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(tick));
        }
        receipt = null;
        if (!_pending.TryGetValue(
                taskId,
                out FixedLaneExemptionPendingDemand? demand))
        {
            return false;
        }
        foreach (string robotId in candidateRobotIds)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
            CommitAttemptCount++;
            FixedLaneExemptionPendingBindingResult result =
                transaction.TryCommit(demand, robotId, tick);
            if (!result.Committed)
            {
                DeferredAttemptCount++;
                continue;
            }
            if (result.RobotId != robotId
                || result.GrantToken is null)
            {
                throw new InvalidOperationException(
                    "豁免绑定事务报告成功但机器人或许可令牌不一致。");
            }
            _pending.Remove(taskId);
            CommittedCount++;
            receipt = new FixedLaneExemptionPendingDispatchReceipt(
                taskId,
                robotId,
                result.GrantToken.Value,
                tick,
                result.Route);
            return true;
        }
        return false;
    }

    public bool Cancel(string taskId) =>
        _pending.Remove(taskId);

    public void Reset()
    {
        _pending.Clear();
        EnqueuedCount = 0;
        CommitAttemptCount = 0;
        CommittedCount = 0;
        DeferredAttemptCount = 0;
    }
}
