namespace RobotSim.Core.Robots;

/// <summary>
/// 机器人朝向。世界坐标 Y 轴向下，因此 North 对应行号减小、South 对应行号增大。
/// 枚举值按顺时针排列，转向运算依赖这个顺序，不要调整顺序。
/// </summary>
/// <remarks>
/// 为什么不直接用连续角度：网格是四邻接整数坐标，「前进一格」必须落在四个相邻格之一，
/// 连续角度在这个坐标系里没有表达力（37.5° 前进一格该去哪，没有答案）。
/// 真要支持斜向或任意方向，需要同时更换连续位姿、几何碰撞与折线路径表示，
/// 换这个枚举只是其中最小的一块。
/// <para>
/// 若外部只需要角度（例如绘图、上报、读配置），一律走
/// <see cref="HeadingExtensions.ToDegrees"/> 与 <see cref="HeadingExtensions.FromDegrees"/>，
/// 不要在调用处手写 <c>(int)heading * 90</c>。集中换算的意义是：
/// 将来真换成连续角度时，只需改那两个方法，所有调用点不动。
/// </para>
/// </remarks>
public enum Heading
{
    North = 0,
    East = 1,
    South = 2,
    West = 3,
}
