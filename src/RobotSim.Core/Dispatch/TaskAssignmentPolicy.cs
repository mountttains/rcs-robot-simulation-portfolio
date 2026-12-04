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

/// <summary>
/// 默认分配策略：到上货格的曼哈顿距离最近，同距离按机器人编号升序。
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

internal static class TaskAssignmentRequestValidation
{
    public static void Validate(TaskAssignmentRequest? request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Task);
        ArgumentNullException.ThrowIfNull(request.IdleRobots);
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
