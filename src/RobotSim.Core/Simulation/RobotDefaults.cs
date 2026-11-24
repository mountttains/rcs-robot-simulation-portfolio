using RobotSim.Core.Robots;

namespace RobotSim.Core.Simulation;

/// <summary>
/// M1 阶段的机器人默认参数。
/// </summary>
/// <remarks>
/// 设计方案 4.2 节把「默认加速度」列为待导师确认项（附录 A P0），
/// 因此这里不提供加速度的默认值——调用方必须显式给出，
/// 避免把猜测固化成看似权威的常量。
/// </remarks>
public static class RobotDefaults
{
    /// <summary>课题 2 明确的默认线速度，单位 m/s。</summary>
    public const double MaxSpeedMps = 1.5;

    /// <summary>仿真步长，单位秒。设计方案 3.4 节建议 0.05s（20Hz）。</summary>
    public const double SimulationStepSeconds = 0.05;

    /// <summary>
    /// 创建使用默认速度与指定加速度的机器人。
    /// 加速度取值范围由调用方（或配置文件）决定，本类不预设。
    /// </summary>
    public static Robot CreateRobot(
        string robotId,
        Map.GridMap map,
        Map.GridPosition startCell,
        Heading heading,
        double accelerationMps2) =>
        new(robotId, map, startCell, heading, MaxSpeedMps, accelerationMps2);
}
