using System.Globalization;

namespace RobotSim.Core.Map;

/// <summary>
/// 世界坐标，单位为米。原点位于地图左上角，X 向右增大、Y 向下增大。
/// 相等性按坐标值精确比较；判断“是否到达目标”应使用距离阈值，不要依赖相等性。
/// </summary>
public readonly record struct WorldPosition(double XMeters, double YMeters)
{
    public override string ToString() =>
        string.Format(CultureInfo.InvariantCulture, "({0:0.###} m, {1:0.###} m)", XMeters, YMeters);
}
