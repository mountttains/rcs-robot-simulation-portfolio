using RobotSim.Core.Simulation;

namespace RobotSim.Core.Persistence;

public enum SimulationFaultReplayCandidateStatus
{
    Ready = 1,
    PlanNotReady = 2,
    SnapshotUnavailable = 3,
    SnapshotNotLive = 4,
    RepositoryUnavailable = 5,
}

/// <summary>
/// 故障证据可恢复为候选任务仓库场景的预检结果。
/// </summary>
/// <remarks>
/// 该结果只证明可以构造候选仓库文档；创建并替换运行场景仍由宿主完成。
/// </remarks>
public sealed record SimulationFaultReplayCandidateResult
{
    public SimulationFaultReplayCandidateResult(
        SimulationFaultReplayCandidateStatus status,
        TaskRepositoryDocument? document,
        string? reason)
    {
        if (!Enum.IsDefined(status)
            || (status == SimulationFaultReplayCandidateStatus.Ready)
                != (document is not null)
            || status == SimulationFaultReplayCandidateStatus.Ready
                && reason is not null
            || status != SimulationFaultReplayCandidateStatus.Ready
                && !TaskRepositoryDocument.IsPlanText(reason))
        {
            throw new ArgumentException(
                "故障重放候选状态、仓库文档与原因不一致。");
        }

        Status = status;
        Document = document;
        Reason = reason;
    }

    public SimulationFaultReplayCandidateStatus Status { get; }

    public bool IsReady =>
        Status == SimulationFaultReplayCandidateStatus.Ready;

    public TaskRepositoryDocument? Document { get; }

    public string? Reason { get; }
}

/// <summary>
/// 将已校验的故障证据转换为可交给场景宿主恢复的候选任务仓库。
/// </summary>
public static class SimulationFaultReplayCandidateFactory
{
    public static SimulationFaultReplayCandidateResult Create(
        SimulationFaultEvidenceDocument evidence,
        SimulationFaultReplayContext current)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        ArgumentNullException.ThrowIfNull(current);

        SimulationFaultReplayPlanResult plan =
            SimulationFaultReplayPlanner.Create(evidence, current);
        if (!plan.IsReady)
        {
            string detail = plan.Errors.Count > 0
                ? string.Join(" | ", plan.Errors)
                : string.Join(
                    " | ",
                    plan.Differences.Select(difference =>
                        $"{difference.Code}: {difference.Message}"));
            return Failure(
                SimulationFaultReplayCandidateStatus.PlanNotReady,
                string.IsNullOrWhiteSpace(detail)
                    ? "故障重放预检未通过。"
                    : $"故障重放预检未通过：{detail}");
        }

        SimulationFaultReplayContextDocument replayContext =
            evidence.ReplayContext!;
        if (evidence.Snapshot is null)
        {
            return Failure(
                SimulationFaultReplayCandidateStatus.SnapshotUnavailable,
                "故障证据没有可用于恢复机器人位姿的快照。");
        }

        if (evidence.SnapshotCapturedLive is not true)
        {
            return Failure(
                SimulationFaultReplayCandidateStatus.SnapshotNotLive,
                "故障快照未证明为实时采集，不能自动构造候选场景。");
        }

        if (replayContext.TaskRepositoryState is null)
        {
            return Failure(
                SimulationFaultReplayCandidateStatus.RepositoryUnavailable,
                replayContext.TaskRepositoryStateError is { } error
                    ? $"完整 TASK 仓库不可恢复：{error}"
                    : "旧故障证据未包含完整 TASK 仓库，不能自动构造候选场景。");
        }

        try
        {
            TaskRepositoryDocument document =
                SimulationFaultReplayTaskRepositoryFactory.CreateDocument(
                    replayContext,
                    evidence.Snapshot);
            return new SimulationFaultReplayCandidateResult(
                SimulationFaultReplayCandidateStatus.Ready,
                document,
                reason: null);
        }
        catch (Exception exception) when (
            exception is ArgumentException or InvalidDataException)
        {
            return Failure(
                SimulationFaultReplayCandidateStatus.RepositoryUnavailable,
                $"完整 TASK 仓库候选构建失败：{exception.Message}");
        }
    }

    private static SimulationFaultReplayCandidateResult Failure(
        SimulationFaultReplayCandidateStatus status,
        string reason) =>
        new(
            status,
            document: null,
            NormalizeReason(reason));

    private static string NormalizeReason(string reason)
    {
        const int maxLength = 4_096;
        string source = string.IsNullOrWhiteSpace(reason)
            ? "故障候选场景恢复不可用。"
            : reason.Trim();
        var builder = new System.Text.StringBuilder(
            Math.Min(source.Length, maxLength));
        foreach (char character in source)
        {
            if (builder.Length == maxLength - 1)
            {
                builder.Append('…');
                break;
            }

            builder.Append(char.IsControl(character) ? ' ' : character);
        }

        string normalized = builder.ToString().Trim();
        return normalized.Length == 0
            ? "故障候选场景恢复不可用。"
            : normalized;
    }
}
