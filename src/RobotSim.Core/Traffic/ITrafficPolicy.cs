using RobotSim.Core.Map;

namespace RobotSim.Core.Traffic;

/// <summary>交通策略可选稳定身份，用于实验记录和故障证据追溯。</summary>
public interface ITrafficPolicyIdentity : IPolicyIdentity
{
}

public static class TrafficPolicyIdentity
{
    public const int MaxPolicyIdLength =
        PolicyIdentityText.MaxPolicyIdLength;

    public static string Describe(ITrafficPolicy policy)
        => PolicyIdentityText.Describe(policy);
}

/// <summary>
/// 交通控制决策端口。仿真引擎只消费申请、释放、持有视图与死锁环，
/// 不再把某种预约粒度写死为唯一实现。
/// </summary>
public interface ITrafficPolicy
{
    GridReservationTable Table { get; }

    int HoldingCount { get; }

    /// <summary>占用/释放发生变化的单调版本号；用于识别路径准备后的交通状态变化。</summary>
    long Revision { get; }

    ReservationResult TryReserve(string robotId, IReadOnlyList<GridPosition> segment);

    ReservationResult TryReserve(
        string robotId,
        IReadOnlyList<GridPosition> segment,
        bool recordWaitRelation);

    bool Release(string robotId);

    IReadOnlyList<GridPosition> GetHeldCells(string robotId);

    IReadOnlyList<GridPosition> GetHeldCellsCopy(string robotId);

    bool RequiresExclusiveReservation(GridPosition cell);

    IReadOnlyList<string> FindDeadlockCycle();

    /// <summary>返回等待者到阻塞方的只读副本，用于诊断和实验追溯。</summary>
    IReadOnlyDictionary<string, IReadOnlyList<string>>
        GetWaitForEdgesCopy();

    void Reset();
}

/// <summary>一次批量预约事务中某个机器人的目标预约。</summary>
public sealed record TrafficReservationRequest(
    string RobotId,
    IReadOnlyList<GridPosition> Cells);

/// <summary>
/// 批量预约事务的显式结果。
/// </summary>
/// <remarks>
/// 拒绝时 <see cref="FailedRequestIndex"/> 指向首个无法提交的请求，
/// <see cref="Failure"/> 保留该请求的稳定原因。成功的批量提交必须一次性
/// 推进交通版本，失败不得改变任何机器人持有格、等待边或版本。
/// </remarks>
public readonly record struct TrafficBatchReservationResult(
    bool IsGranted,
    int FailedRequestIndex,
    ReservationResult Failure)
{
    public static TrafficBatchReservationResult Granted { get; } =
        new(true, -1, default);

    public static TrafficBatchReservationResult Rejected(
        int requestIndex,
        ReservationResult failure)
    {
        if (requestIndex < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(requestIndex),
                requestIndex,
                "批量预约拒绝必须指向非负请求索引。");
        }

        return new(false, requestIndex, failure);
    }

    internal void ValidateFor(
        IReadOnlyList<TrafficReservationRequest> requests,
        string parameterName)
    {
        ArgumentNullException.ThrowIfNull(requests);
        if (IsGranted)
        {
            if (FailedRequestIndex != -1 ||
                Failure != default)
            {
                throw new ArgumentException(
                    "成功的批量预约不得携带失败索引或失败原因。",
                    parameterName);
            }

            return;
        }

        if (FailedRequestIndex < 0 ||
            FailedRequestIndex >= requests.Count)
        {
            throw new ArgumentException(
                "批量预约拒绝必须指向请求集合内的请求索引。",
                parameterName);
        }

        ReservationResult failure = Failure;
        if (failure.IsGranted)
        {
            throw new ArgumentException(
                "批量预约拒绝必须携带非 Granted 的失败原因。",
                parameterName);
        }

        failure.ValidateFor(
            requests[FailedRequestIndex].RobotId,
            parameterName);
    }
}

/// <summary>
/// 可选的事务性批量预约端口。
/// </summary>
/// <remarks>
/// 该端口只用于需要保证整批副作用原子性的候选路径提交。未实现本端口的
/// 交通策略不得参与批量目标提交，调用方必须在产生任何执行副作用前拒绝。
/// </remarks>
public interface ITrafficPolicyBatchReservation
{
    TrafficBatchReservationResult TryReserveBatch(
        IReadOnlyList<TrafficReservationRequest> requests);
}

/// <summary>单台机器人的交通持有格检查点。</summary>
public sealed record TrafficReservationHold(
    string RobotId,
    IReadOnlyList<GridPosition> Cells);

/// <summary>等待者到阻塞方的只读等待边检查点。</summary>
public sealed record TrafficWaitDependency(
    string WaitingRobotId,
    IReadOnlyList<string> BlockingRobotIds);

/// <summary>
/// 交通策略的原子状态检查点。只供恢复段边界现场使用，不产出预约或位移。
/// </summary>
public sealed record TrafficCheckpoint
{
    public const int MaxRobots = 10_000;
    public const int MaxHeldCells = 1_000_000;

    public TrafficCheckpoint(
        long Revision,
        IReadOnlyList<TrafficReservationHold> Holds,
        IReadOnlyList<TrafficWaitDependency> WaitFor)
    {
        ArgumentNullException.ThrowIfNull(Holds);
        ArgumentNullException.ThrowIfNull(WaitFor);
        if (Revision < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(Revision),
                "交通检查点版本不能为负。");
        }

        if (Holds.Count > MaxRobots
            || WaitFor.Count > MaxRobots)
        {
            throw new ArgumentException(
                "交通检查点机器人数或等待边数超过上限。");
        }

        TrafficReservationHold[] holds = Holds.ToArray();
        var holdByRobot = new Dictionary<string, TrafficReservationHold>(
            StringComparer.Ordinal);
        var cellOwners = new Dictionary<GridPosition, string>();
        long totalHeldCells = 0;
        foreach (TrafficReservationHold hold in holds)
        {
            if (hold is null
                || !IsIdentifier(hold.RobotId)
                || hold.Cells is null
                || hold.Cells.Count == 0
                || !holdByRobot.TryAdd(hold.RobotId, hold))
            {
                throw new ArgumentException(
                    "交通检查点包含非法、空或重复机器人持有项。");
            }

            GridPosition[] cells = hold.Cells.ToArray();
            var uniqueCells = new HashSet<GridPosition>();
            totalHeldCells += cells.Length;
            if (totalHeldCells > MaxHeldCells)
            {
                throw new ArgumentException(
                    "交通检查点持有格总数超过上限。");
            }

            foreach (GridPosition cell in cells)
            {
                if (cell.Row < 0
                    || cell.Column < 0
                    || !uniqueCells.Add(cell)
                    || !cellOwners.TryAdd(cell, hold.RobotId))
                {
                    throw new ArgumentException(
                        "交通检查点包含负格、重复格或跨机器人重复持有。");
                }
            }
        }

        TrafficWaitDependency[] waitFor = WaitFor.ToArray();
        var waitByRobot =
            new Dictionary<string, TrafficWaitDependency>(
                StringComparer.Ordinal);
        long totalWaitBlockers = 0;
        foreach (TrafficWaitDependency dependency in waitFor)
        {
            if (dependency is null
                || !IsIdentifier(dependency.WaitingRobotId)
                || !holdByRobot.ContainsKey(
                    dependency.WaitingRobotId)
                || dependency.BlockingRobotIds is null
                || dependency.BlockingRobotIds.Count == 0
                || !waitByRobot.TryAdd(
                    dependency.WaitingRobotId,
                    dependency))
            {
                throw new ArgumentException(
                    "交通检查点包含非法、重复或无持有格的等待者。");
            }

            string[] blockers = dependency.BlockingRobotIds.ToArray();
            var uniqueBlockers = new HashSet<string>(
                StringComparer.Ordinal);
            totalWaitBlockers += blockers.Length;
            if (totalWaitBlockers > MaxHeldCells)
            {
                throw new ArgumentException(
                    "交通检查点等待边阻塞方总数超过上限。");
            }

            if (blockers.Any(blocker =>
                    !IsIdentifier(blocker)
                    || string.Equals(
                        blocker,
                        dependency.WaitingRobotId,
                        StringComparison.Ordinal)
                    || !holdByRobot.ContainsKey(blocker)
                    || !uniqueBlockers.Add(blocker)))
            {
                throw new ArgumentException(
                    "交通检查点等待边包含非法、自等待、重复或无持有格的阻塞方。");
            }
        }

        this.Revision = Revision;
        this.Holds = Array.AsReadOnly(holds
            .Select(hold => hold with
            {
                Cells = Array.AsReadOnly(hold.Cells.ToArray()),
            })
            .ToArray());
        this.WaitFor = Array.AsReadOnly(waitFor
            .Select(dependency => dependency with
            {
                BlockingRobotIds = Array.AsReadOnly(
                    dependency.BlockingRobotIds.ToArray()),
            })
            .ToArray());
    }

    public long Revision { get; }

    public IReadOnlyList<TrafficReservationHold> Holds { get; }

    public IReadOnlyList<TrafficWaitDependency> WaitFor { get; }

    private static bool IsIdentifier(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Length <= 128
        && value.All(character => !char.IsControl(character))
        && string.Equals(
            value,
            value.Trim(),
            StringComparison.Ordinal);
}

/// <summary>
/// 可选交通检查点端口。未实现该端口的策略不得参与执行检查点恢复。
/// </summary>
public interface ITrafficPolicyCheckpoint
{
    TrafficCheckpoint CaptureCheckpoint();

    void RestoreCheckpoint(TrafficCheckpoint checkpoint);
}
