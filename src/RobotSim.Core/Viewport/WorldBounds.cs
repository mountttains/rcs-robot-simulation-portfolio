namespace RobotSim.Core.Viewport;

/// <summary>
/// 以米为单位的世界坐标轴对齐范围，用于描述视口当前覆盖的地图区域。
/// </summary>
public readonly record struct WorldBounds(
    double LeftMeters,
    double TopMeters,
    double RightMeters,
    double BottomMeters);
