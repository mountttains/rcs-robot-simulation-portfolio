namespace RobotSim.Core.Map;

/// <summary>
/// M0 阶段地图的默认参数（对应设计方案 4.2 节参数表）。
/// 集中定义是为了让行列数与单格物理尺寸只有一个来源，避免散落的魔法数字。
/// </summary>
public static class GridMapDefaults
{
    public const int Rows = 30;

    public const int Columns = 30;

    /// <summary>单格物理边长，单位米。</summary>
    public const double CellSizeMeters = 0.55;
}
