using RobotSim.Core.Map;
using RobotSim.Core.Simulation;

namespace RobotSim.Core.Dispatch;

/// <summary>TASK 向执行层提交的阶段目标。</summary>
public enum TaskExecutionPhase
{
    ToPickup = 0,
    ToDrop = 1,
    Return = 2,
    Park = 3,
}

/// <summary>
/// TASK 到 EXEC 的不可变目标移交。
/// </summary>
/// <remarks>
/// 当前迁移阶段只移交任务阶段、机器人和目标格；既定路径仍由 Fleet 在取得交通上下文后规划。
/// 该类型不放宽 ADR-0005 关于“EXEC 持有路径与游标”的目标要求，只是建立可注入的任务→执行边界。
/// </remarks>
public sealed record TaskExecutionHandoff(
    string TaskId,
    string RobotId,
    GridPosition GoalCell,
    TaskExecutionPhase Phase);

/// <summary>TASK 向执行层提交目标的端口。</summary>
public interface ITaskExecutionCommandPort
{
    void Handoff(TaskExecutionHandoff handoff);
}

/// <summary>把目标移交保持为现有 Fleet.SetGoal 行为的兼容适配器。</summary>
public sealed class FleetTaskExecutionPort : ITaskExecutionCommandPort
{
    private readonly FleetSimulation _fleet;

    public FleetTaskExecutionPort(FleetSimulation fleet)
    {
        ArgumentNullException.ThrowIfNull(fleet);
        _fleet = fleet;
    }

    public void Handoff(TaskExecutionHandoff handoff)
    {
        ArgumentNullException.ThrowIfNull(handoff);
        _fleet.SetGoal(handoff.RobotId, handoff.GoalCell);
    }
}
