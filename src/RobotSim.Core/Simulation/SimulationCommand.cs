using RobotSim.Core.Robots;

namespace RobotSim.Core.Simulation;

/// <summary>
/// 仿真命令。UI/网络线程只投递命令，不直接改机器人状态（设计方案 3.4 节跨线程规则）。
/// </summary>
public abstract record SimulationCommand
{
    /// <summary>朝当前朝向前进一格。</summary>
    public sealed record MoveForward : SimulationCommand;

    /// <summary>左转 90°。</summary>
    public sealed record TurnLeft : SimulationCommand;

    /// <summary>右转 90°。</summary>
    public sealed record TurnRight : SimulationCommand;

    /// <summary>沿预设测试路线行进（课题 2 的自动移动演示）。</summary>
    public sealed record FollowRoute(IReadOnlyList<Map.GridPosition> Cells) : SimulationCommand;

    /// <summary>停止当前运动，速度归零。</summary>
    public sealed record Stop : SimulationCommand;

    /// <summary>调整最大速度与加速度（课题 2 的可调参数）。</summary>
    public sealed record ConfigureMotion(double MaxSpeedMps, double AccelerationMps2) : SimulationCommand;
}

/// <summary>
/// 机器人状态快照。UI 只读取它，拿不到可变的 <see cref="Robot"/> 实体。
/// </summary>
public sealed record RobotSnapshot(
    string RobotId,
    Map.GridPosition Cell,
    Map.WorldPosition Position,
    Heading Heading,
    double SpeedMps,
    double MaxSpeedMps,
    double AccelerationMps2,
    RobotState State);

/// <summary>
/// 引擎状态快照：机器人状态 + 仿真累计进度，供 UI 一次读全，避免逐项取值产生撕裂。
/// </summary>
public sealed record SimulationSnapshot(
    RobotSnapshot Robot,
    long TickCount,
    double SimulatedSeconds);
