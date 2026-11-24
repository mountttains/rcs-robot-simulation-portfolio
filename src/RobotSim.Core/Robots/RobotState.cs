namespace RobotSim.Core.Robots;

/// <summary>
/// 机器人运行阶段。对应设计方案 4.3 节的状态图，但 M1 只落地单机必需的部分：
/// 多机冲突相关的 Waiting 需要 M4 的交通控制，此处不提前引入。
/// </summary>
public enum RobotState
{
    /// <summary>空闲：无运动目标。</summary>
    Idle,

    /// <summary>移动中：正在前往当前目标格。</summary>
    Moving,

    /// <summary>被阻挡：前方不可通行，命令被拒绝。</summary>
    Blocked,
}
