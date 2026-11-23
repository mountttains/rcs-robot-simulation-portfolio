namespace RobotSim.Core.Robots;

/// <summary>
/// 机器人朝向。世界坐标 Y 轴向下，因此 North 对应行号减小、South 对应行号增大。
/// 枚举值按顺时针排列，转向运算依赖这个顺序，不要调整顺序。
/// </summary>
public enum Heading
{
    North = 0,
    East = 1,
    South = 2,
    West = 3,
}
