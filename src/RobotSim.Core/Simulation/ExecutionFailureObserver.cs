namespace RobotSim.Core.Simulation;

/// <summary>一条新观察到且需要向操作者展示的执行失败或拒绝。</summary>
public readonly record struct ObservedExecutionFailure(
    string RobotId,
    PathExecutionOutcome Outcome);

/// <summary>
/// 按机器人结果序号筛选新出现的执行失败或拒绝。
/// </summary>
/// <remarks>
/// EXEC 结果会留在快照中直到下一次执行，而 UI/VIS 会高频刷新同一快照。
/// 本类型只消费序号前进的失败类结果，避免同一故障被逐帧重复记录；
/// 场景重建后应调用 <see cref="Reset"/>，允许新机器人实例从序号 1 重新开始。
/// </remarks>
public sealed class ExecutionFailureObserver
{
    private readonly Dictionary<string, long> _lastSequenceByRobot =
        new(StringComparer.Ordinal);

    public IReadOnlyList<ObservedExecutionFailure> Observe(
        IReadOnlyList<AgvSnapshot> robots)
    {
        ArgumentNullException.ThrowIfNull(robots);
        var observed = new List<ObservedExecutionFailure>();
        var robotIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (AgvSnapshot robot in robots)
        {
            if (string.IsNullOrWhiteSpace(robot.RobotId) ||
                robot.RobotId.Length > 128 ||
                robot.RobotId.Any(char.IsControl))
            {
                throw new ArgumentException(
                    "执行失败观察输入包含无效机器人编号。",
                    nameof(robots));
            }

            if (!robotIds.Add(robot.RobotId))
            {
                throw new ArgumentException(
                    $"执行失败观察输入包含重复机器人 {robot.RobotId}。",
                    nameof(robots));
            }

            if (robot.ExecutionOutcome is not { } outcome ||
                outcome.Kind is not (
                    PathExecutionOutcomeKind.Failed or
                    PathExecutionOutcomeKind.Rejected))
            {
                continue;
            }

            if (outcome.Sequence <= 0 ||
                string.IsNullOrWhiteSpace(outcome.Code) ||
                outcome.Code.Length > 128 ||
                outcome.Code.Any(char.IsControl) ||
                string.IsNullOrWhiteSpace(outcome.Reason) ||
                outcome.Reason.Length > 4_096 ||
                outcome.Reason.Any(char.IsControl) ||
                (outcome.Cell is { } outcomeCell &&
                 (outcomeCell.Row < 0 || outcomeCell.Column < 0)))
            {
                throw new ArgumentException(
                    $"机器人 {robot.RobotId} 的执行失败结果元数据不合法。",
                    nameof(robots));
            }

            if (_lastSequenceByRobot.TryGetValue(robot.RobotId, out long lastSequence) &&
                outcome.Sequence <= lastSequence)
            {
                continue;
            }

            _lastSequenceByRobot[robot.RobotId] = outcome.Sequence;
            observed.Add(new ObservedExecutionFailure(robot.RobotId, outcome));
        }

        foreach (string staleRobotId in _lastSequenceByRobot.Keys
                     .Where(robotId => !robotIds.Contains(robotId))
                     .ToArray())
        {
            _lastSequenceByRobot.Remove(staleRobotId);
        }

        return observed.Count == 0
            ? Array.Empty<ObservedExecutionFailure>()
            : observed.AsReadOnly();
    }

    /// <summary>遗忘指定机器人的结果序号，用于同场景移除或替换实例。</summary>
    public void Forget(string robotId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        _lastSequenceByRobot.Remove(robotId);
    }

    public void Reset()
    {
        _lastSequenceByRobot.Clear();
    }
}
