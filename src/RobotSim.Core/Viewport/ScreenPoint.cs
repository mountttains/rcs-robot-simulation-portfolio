using System.Globalization;

namespace RobotSim.Core.Viewport;

/// <summary>
/// 控件客户区坐标，单位为像素。原点在客户区左上角，X 向右增大、Y 向下增大。
/// 之所以不复用 System.Drawing.PointF，是为了让 Core 完全不依赖绘图库。
/// </summary>
public readonly record struct ScreenPoint(double X, double Y)
{
    public override string ToString() =>
        string.Format(CultureInfo.InvariantCulture, "({0:0.##} px, {1:0.##} px)", X, Y);
}
