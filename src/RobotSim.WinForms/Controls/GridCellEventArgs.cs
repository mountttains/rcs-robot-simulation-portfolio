using RobotSim.Core.Map;

namespace RobotSim.WinForms.Controls;

/// <summary>
/// 网格画布的单元格事件参数。指针不在地图范围内时 <see cref="Cell"/> 为 null，
/// 但 <see cref="WorldPosition"/> 始终是有效值，便于显示地图外的世界坐标。
/// </summary>
public sealed class GridCellEventArgs : EventArgs
{
    public GridCellEventArgs(GridPosition? cell, WorldPosition worldPosition)
    {
        Cell = cell;
        WorldPosition = worldPosition;
    }

    /// <summary>命中的网格坐标；在地图外时为 null。</summary>
    public GridPosition? Cell { get; }

    /// <summary>指针位置对应的世界坐标。</summary>
    public WorldPosition WorldPosition { get; }
}
