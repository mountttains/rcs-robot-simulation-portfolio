namespace RobotSim.Core.Pathfinding;

/// <summary>路径规划成功后的平滑策略。</summary>
public enum PathSmoothingMode
{
    /// <summary>保留路径规划器原始路线。</summary>
    Off = 0,

    /// <summary>旧策略：只要求完整目标代价不退化。</summary>
    ObjectiveOnly = 1,

    /// <summary>当前策略：额外禁止捷径首次引入动态拥堵格。</summary>
    TrafficSafe = 2,
}
