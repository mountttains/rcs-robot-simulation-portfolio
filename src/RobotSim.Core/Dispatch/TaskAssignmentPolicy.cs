using RobotSim.Core.Map;
using RobotSim.Core.Simulation;
using RobotSim.Core.Tasks;

namespace RobotSim.Core.Dispatch;

/// <summary>一次任务到空闲机器人的分配请求。</summary>
public sealed record TaskAssignmentRequest(
    SortingTask Task,
    WorldPosition PickupPosition,
    IReadOnlyList<AgvSnapshot> IdleRobots);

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
public sealed class NearestIdleRobotAssignmentPolicy : ITaskAssignmentPolicy
{
    public string? SelectRobot(TaskAssignmentRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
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
