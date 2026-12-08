namespace RobotSim.Core.Map;

/// <summary>
/// 网格坐标。行号自上而下、列号自左向右增大，均是从 0 开始的整数索引。
/// 相等性按行列逐项比较，不受世界坐标和屏幕坐标影响。
/// </summary>
public readonly record struct GridPosition(int Row, int Column)
{
    public override string ToString() => $"({Row}, {Column})";
}
