using RobotSim.Core.Map;
using RobotSim.Core.Simulation;
using RobotSim.Core.Tasks;

namespace RobotSim.Core.Dispatch;

/// <summary>一次任务到空闲机器人的分配请求。</summary>
public sealed record TaskAssignmentRequest
{
    private IReadOnlyList<AgvSnapshot> _idleRobots =
        Array.Empty<AgvSnapshot>();

    public TaskAssignmentRequest(
        SortingTask Task,
        WorldPosition PickupPosition,
        IReadOnlyList<AgvSnapshot> IdleRobots)
    {
        this.Task = Task ?? throw new ArgumentNullException(nameof(Task));
        this.PickupPosition = PickupPosition;
        this.IdleRobots = IdleRobots;
    }

    public SortingTask Task { get; init; }

    public WorldPosition PickupPosition { get; init; }

    public IReadOnlyList<AgvSnapshot> IdleRobots
    {
        get => _idleRobots;
        init => _idleRobots = value is null
            ? throw new ArgumentNullException(nameof(value))
            : Array.AsReadOnly(value.ToArray());
    }

    /// <summary>
    /// 上一次成功获派任务的机器人编号。轮转策略据此选择编号顺序中的下一台车。
    /// 最近车策略忽略该字段；null 表示本场景尚未成功分配过任务。
    /// </summary>
    public string? LastAssignedRobotId { get; init; }

    private IReadOnlyDictionary<string, int> _assignmentCounts =
        new Dictionary<string, int>(StringComparer.Ordinal);

    /// <summary>
    /// 各机器人累计成功获派任务数。缺失编号按 0 处理。
    /// </summary>
    public IReadOnlyDictionary<string, int> AssignmentCounts
    {
        get => _assignmentCounts;
        init => _assignmentCounts = value is null
            ? throw new ArgumentNullException(nameof(value))
            : new Dictionary<string, int>(
                value,
                StringComparer.Ordinal);
    }

    private IReadOnlyDictionary<string, double>
        _estimatedTravelSecondsByRobot =
            new Dictionary<string, double>(
                StringComparer.Ordinal);

    /// <summary>
    /// 各空闲机器人到上货格的交通感知预计行驶时间。
    /// 缺省或旧调用方为空，分配策略只能回退到几何距离。
    /// </summary>
    public IReadOnlyDictionary<string, double>
        EstimatedTravelSecondsByRobot
    {
        get => _estimatedTravelSecondsByRobot;
        init => _estimatedTravelSecondsByRobot =
            value is null
                ? throw new ArgumentNullException(nameof(value))
                : new Dictionary<string, double>(
                    value,
                    StringComparer.Ordinal);
    }

    public void Deconstruct(
        out SortingTask Task,
        out WorldPosition PickupPosition,
        out IReadOnlyList<AgvSnapshot> IdleRobots)
    {
        Task = this.Task;
        PickupPosition = this.PickupPosition;
        IdleRobots = this.IdleRobots;
    }
}

/// <summary>
/// 任务分配策略端口。只从调用方给出的空闲机器人中选择，不修改任务或机器人状态。
/// </summary>
public interface ITaskAssignmentPolicy
{
    /// <summary>返回一个机器人编号；空列表时返回 null。返回的编号必须属于请求中的空闲集合。</summary>
    string? SelectRobot(TaskAssignmentRequest request);
}

/// <summary>声明策略会消费交通感知预计行驶时间。</summary>
public interface ITrafficAwareTaskAssignmentPolicy
    : ITaskAssignmentPolicy
{
}

/// <summary>
/// 在公平优先策略上允许有限 ETA 追赶的参数。
/// </summary>
public sealed record FairnessBoundedTrafficAwareAssignmentOptions(
    int MaxAssignmentCountLead = 1,
    double MinimumEtaSavingSeconds = 5.0)
{
    public static FairnessBoundedTrafficAwareAssignmentOptions Default
        { get; } = new();

    public void Validate()
    {
        if (MaxAssignmentCountLead is < 0 or > 10)
        {
            throw new ArgumentOutOfRangeException(
                nameof(MaxAssignmentCountLead),
                MaxAssignmentCountLead,
                "任务分配允许的累计派单次数领先量必须在 0..10 内。");
        }
        if (!double.IsFinite(MinimumEtaSavingSeconds) ||
            MinimumEtaSavingSeconds is < 0.0 or > 10_000.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(MinimumEtaSavingSeconds),
                MinimumEtaSavingSeconds,
                "ETA 追赶所需最小节省秒数必须为 0..10000 内的有限值。");
        }
    }
}

/// <summary>
/// 历史基线分配策略：到上货格的曼哈顿距离最近，同距离按机器人编号升序。
/// </summary>
/// <remarks>
/// 保持改造前的历史行为。本策略不依赖路径规划：交通介入后“直线最近”不等于最快到达，
/// 精确最快分配需要候选策略与实验，不应在这里提前固化。
/// </remarks>
public sealed class NearestIdleRobotAssignmentPolicy
    : ITaskAssignmentPolicy,
      ITaskPolicyIdentity
{
    public string PolicyId => nameof(NearestIdleRobotAssignmentPolicy);

    public string? SelectRobot(TaskAssignmentRequest request)
    {
        TaskAssignmentRequestValidation.Validate(request);
        if (request.IdleRobots.Count == 0)
        {
            return null;
        }

        AgvSnapshot best = request.IdleRobots
            .OrderBy(robot =>
                Math.Abs(robot.Pose.XMeters - request.PickupPosition.XMeters) +
                Math.Abs(robot.Pose.YMeters - request.PickupPosition.YMeters))
            .ThenBy(robot => robot.RobotId, StringComparer.Ordinal)
            .First();
        return best.RobotId;
    }
}

/// <summary>
/// 公平候选：按机器人编号顺序轮转，跳过当前不在候选集合中的车辆。
/// </summary>
/// <remarks>
/// 该策略只保证空闲候选获得派单机会，不声称距离最低或吞吐最高。
/// 使用稳定的机器人编号顺序，避免字典遍历顺序影响可复现性。
/// </remarks>
public sealed class RoundRobinIdleRobotAssignmentPolicy
    : ITaskAssignmentPolicy,
      ITaskPolicyIdentity
{
    public string PolicyId => nameof(RoundRobinIdleRobotAssignmentPolicy);

    public string? SelectRobot(TaskAssignmentRequest request)
    {
        TaskAssignmentRequestValidation.Validate(request);
        if (request.IdleRobots.Count == 0)
        {
            return null;
        }

        AgvSnapshot[] ordered = request.IdleRobots
            .OrderBy(robot => robot.RobotId, StringComparer.Ordinal)
            .ToArray();
        if (request.LastAssignedRobotId is not { } lastAssigned)
        {
            return ordered[0].RobotId;
        }

        foreach (AgvSnapshot robot in ordered)
        {
            if (string.CompareOrdinal(
                    robot.RobotId,
                    lastAssigned) > 0)
            {
                return robot.RobotId;
            }
        }

        return ordered[0].RobotId;
    }
}

/// <summary>
/// 公平候选：先选择累计派单次数最少的机器人，再按上货点距离和编号定序。
/// </summary>
/// <remarks>
/// 该策略在长期保证派单次数均衡，同时避免为了轮转把最近车换成明显更远的车。
/// 距离仍是几何距离；真实通行时间由后续交通实验验证。
/// </remarks>
public sealed class LeastAssignedNearestIdleRobotAssignmentPolicy
    : ITaskAssignmentPolicy,
      ITaskPolicyIdentity
{
    public string PolicyId =>
        nameof(LeastAssignedNearestIdleRobotAssignmentPolicy);

    public string? SelectRobot(TaskAssignmentRequest request)
    {
        TaskAssignmentRequestValidation.Validate(request);
        if (request.IdleRobots.Count == 0)
        {
            return null;
        }

        AgvSnapshot best = request.IdleRobots
            .OrderBy(robot => request.AssignmentCounts.GetValueOrDefault(
                robot.RobotId))
            .ThenBy(robot =>
                Math.Abs(robot.Pose.XMeters - request.PickupPosition.XMeters) +
                Math.Abs(robot.Pose.YMeters - request.PickupPosition.YMeters))
            .ThenBy(robot => robot.RobotId, StringComparer.Ordinal)
            .First();
        return best.RobotId;
    }
}

/// <summary>
/// 排序应用候选：保留派单公平性，再按交通感知预计到达时间选择机器人。
/// </summary>
/// <remarks>
/// 累计派单次数仍是第一排序键，避免拥堵代价导致部分车辆长期空闲。
/// 同派单次数下使用交通感知行驶时间；无上下文时回退到几何距离。
/// </remarks>
public sealed class LeastAssignedTrafficAwareIdleRobotAssignmentPolicy
    : ITrafficAwareTaskAssignmentPolicy,
      ITaskPolicyIdentity
{
    public string PolicyId =>
        nameof(LeastAssignedTrafficAwareIdleRobotAssignmentPolicy);

    public string? SelectRobot(TaskAssignmentRequest request)
    {
        TaskAssignmentRequestValidation.Validate(request);
        if (request.IdleRobots.Count == 0)
        {
            return null;
        }

        AgvSnapshot best = request.IdleRobots
            .OrderBy(robot => request.AssignmentCounts.GetValueOrDefault(
                robot.RobotId))
            .ThenBy(robot => EstimatedCost(request, robot))
            .ThenBy(robot => ManhattanDistance(
                robot,
                request.PickupPosition))
            .ThenBy(robot => robot.RobotId, StringComparer.Ordinal)
            .First();
        return best.RobotId;
    }

    private static double EstimatedCost(
        TaskAssignmentRequest request,
        AgvSnapshot robot) =>
        request.EstimatedTravelSecondsByRobot.TryGetValue(
            robot.RobotId,
            out double seconds)
            ? seconds
            : ManhattanDistance(robot, request.PickupPosition);

    private static double ManhattanDistance(
        AgvSnapshot robot,
        WorldPosition pickup) =>
        Math.Abs(robot.Pose.XMeters - pickup.XMeters) +
        Math.Abs(robot.Pose.YMeters - pickup.YMeters);
}

/// <summary>
/// 公平有界候选：允许累计派单略多的空闲车凭显著更短的 ETA 取得一次机会。
/// </summary>
/// <remarks>
/// 只在“累计次数最少”与“次数最多领先配置值”的空闲车之间比较，避免完全按 ETA
/// 选择导致远车或低 ETA 车长期吃掉派单。只有次数领先者的预计到达时间严格节省
/// 超过配置阈值时才越过最少次数优先；否则保持原公平策略。派单成功后计数递增，
/// 因而领先量受分配历史和配置上界约束，不需要额外游标。
/// </remarks>
public sealed class FairnessBoundedTrafficAwareIdleRobotAssignmentPolicy
    : ITrafficAwareTaskAssignmentPolicy,
      ITaskPolicyIdentity
{
    public FairnessBoundedTrafficAwareIdleRobotAssignmentPolicy(
        FairnessBoundedTrafficAwareAssignmentOptions? options = null)
    {
        Options = options ??
            FairnessBoundedTrafficAwareAssignmentOptions.Default;
        Options.Validate();
    }

    public FairnessBoundedTrafficAwareAssignmentOptions Options { get; }

    public string PolicyId =>
        nameof(FairnessBoundedTrafficAwareIdleRobotAssignmentPolicy);

    public string? SelectRobot(TaskAssignmentRequest request)
    {
        TaskAssignmentRequestValidation.Validate(request);
        if (request.IdleRobots.Count == 0)
        {
            return null;
        }

        int minimumCount = request.IdleRobots.Min(robot =>
            request.AssignmentCounts.GetValueOrDefault(robot.RobotId));
        AgvSnapshot baseline = request.IdleRobots
            .Where(robot =>
                request.AssignmentCounts.GetValueOrDefault(
                    robot.RobotId) == minimumCount)
            .OrderBy(robot => EstimatedCost(request, robot))
            .ThenBy(robot => ManhattanDistance(
                robot,
                request.PickupPosition))
            .ThenBy(robot => robot.RobotId, StringComparer.Ordinal)
            .First();
        if (Options.MaxAssignmentCountLead == 0 ||
            !request.EstimatedTravelSecondsByRobot.TryGetValue(
                baseline.RobotId,
                out double baselineSeconds))
        {
            return baseline.RobotId;
        }

        AgvSnapshot[] chasers = request.IdleRobots
            .Where(robot =>
            {
                int count = request.AssignmentCounts.GetValueOrDefault(
                    robot.RobotId);
                return count > minimumCount &&
                    count <= minimumCount +
                        Options.MaxAssignmentCountLead &&
                    request.EstimatedTravelSecondsByRobot.ContainsKey(
                        robot.RobotId);
            })
            .OrderBy(robot => EstimatedCost(request, robot))
            .ThenBy(robot => ManhattanDistance(
                robot,
                request.PickupPosition))
            .ThenBy(robot => robot.RobotId, StringComparer.Ordinal)
            .Take(1)
            .ToArray();
        if (chasers.Length == 0)
        {
            return baseline.RobotId;
        }

        AgvSnapshot chasing = chasers[0];
        double chasingSeconds = request
            .EstimatedTravelSecondsByRobot[chasing.RobotId];
        return baselineSeconds - chasingSeconds >
            Options.MinimumEtaSavingSeconds
                ? chasing.RobotId
                : baseline.RobotId;
    }

    private static double EstimatedCost(
        TaskAssignmentRequest request,
        AgvSnapshot robot) =>
        request.EstimatedTravelSecondsByRobot.TryGetValue(
            robot.RobotId,
            out double seconds)
            ? seconds
            : ManhattanDistance(robot, request.PickupPosition);

    private static double ManhattanDistance(
        AgvSnapshot robot,
        WorldPosition pickup) =>
        Math.Abs(robot.Pose.XMeters - pickup.XMeters) +
        Math.Abs(robot.Pose.YMeters - pickup.YMeters);
}

internal static class TaskAssignmentRequestValidation
{
    public static void Validate(TaskAssignmentRequest? request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Task);
        ArgumentNullException.ThrowIfNull(request.IdleRobots);
        if (request.LastAssignedRobotId is { } lastAssignedRobotId
            && !TaskPolicyRequestValidation.IsIdentifier(
                lastAssignedRobotId))
        {
            throw new ArgumentException(
                "上一次获派机器人编号必须非空、规范且不含控制字符。",
                nameof(request));
        }

        foreach ((string robotId, int count) in
                 request.AssignmentCounts)
        {
            if (!TaskPolicyRequestValidation.IsIdentifier(robotId)
                || count < 0)
            {
                throw new ArgumentException(
                    "任务分配历史必须使用规范机器人编号和非负派单次数。",
                    nameof(request));
            }
        }

        if (!TaskPolicyRequestValidation.IsIdentifier(request.Task.TaskId)
            || !TaskPolicyRequestValidation.IsIdentifier(
                request.Task.PickupStationId)
            || !TaskPolicyRequestValidation.IsIdentifier(
                request.Task.DropStationId)
            || request.Task.State is not (
                TaskState.Created or
                TaskState.AwaitingReassignment)
            || !double.IsFinite(request.Task.CreatedSeconds)
            || request.Task.CreatedSeconds < 0.0
            || request.Task.AssignedRobotId is not null
            || request.Task.FinishedSeconds is not null
            || request.Task.State == TaskState.Created &&
                request.Task.StartedSeconds is not null
            || !double.IsFinite(request.PickupPosition.XMeters)
            || !double.IsFinite(request.PickupPosition.YMeters))
        {
            throw new ArgumentException(
                "任务分配请求缺少有效标识、可分配任务生命周期或有限上货坐标。",
                nameof(request));
        }

        var robotIds = new HashSet<string>(StringComparer.Ordinal);
        for (int index = 0; index < request.IdleRobots.Count; index++)
        {
            AgvSnapshot robot = request.IdleRobots[index];
            if (!TaskPolicyRequestValidation.IsIdentifier(robot.RobotId)
                || robot.State is not (
                    DispatchState.Idle or
                    DispatchState.Arrived)
                || robot.ValidCell is null
                || !double.IsFinite(robot.Pose.XMeters)
                || !double.IsFinite(robot.Pose.YMeters)
                || !double.IsFinite(robot.Pose.ThetaRadians)
                || !double.IsFinite(robot.SpeedMps)
                || robot.SpeedMps < 0.0
                || !HasFiniteAssignmentDistance(
                    robot,
                    request.PickupPosition))
            {
                throw new ArgumentException(
                    $"空闲机器人[{index}]缺少有效编号、可分配状态、位姿、速度或地图格。",
                    nameof(request));
            }

            if (!robotIds.Add(robot.RobotId))
            {
                throw new ArgumentException(
                    $"空闲机器人编号 {robot.RobotId} 重复。",
                    nameof(request));
            }
        }

        foreach ((string robotId, double seconds) in
                 request.EstimatedTravelSecondsByRobot)
        {
            if (!robotIds.Contains(robotId) ||
                double.IsNaN(seconds) ||
                seconds < 0.0)
            {
                throw new ArgumentException(
                    "交通感知预计行驶时间必须属于请求中的空闲机器人，且为非负非NaN数值。",
                    nameof(request));
            }
        }
    }

    private static bool HasFiniteAssignmentDistance(
        AgvSnapshot robot,
        WorldPosition pickup)
    {
        double distance =
            Math.Abs(robot.Pose.XMeters - pickup.XMeters) +
            Math.Abs(robot.Pose.YMeters - pickup.YMeters);
        return double.IsFinite(distance);
    }
}
