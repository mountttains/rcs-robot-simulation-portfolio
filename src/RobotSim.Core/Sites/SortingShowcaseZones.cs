using RobotSim.Core.Map;

namespace RobotSim.Core.Sites;

/// <summary>矩形格子范围，两端均含。<see cref="RowCount"/> 与 <see cref="ColumnCount"/> 为跨度。</summary>
/// <param name="StartRow">左上角行号。</param>
/// <param name="StartColumn">左上角列号。</param>
/// <param name="RowCount">行跨度。</param>
/// <param name="ColumnCount">列跨度。</param>
public readonly record struct ZoneRect(int StartRow, int StartColumn, int RowCount, int ColumnCount)
{
    /// <summary>把矩形展开为格子序列，顺序为先行后列。</summary>
    public IEnumerable<GridPosition> Expand()
    {
        for (int row = StartRow; row < StartRow + RowCount; row++)
        {
            for (int column = StartColumn; column < StartColumn + ColumnCount; column++)
            {
                yield return new GridPosition(row, column);
            }
        }
    }
}

/// <summary>
/// 示例场地的区域定义：上货区与卸货区各一块矩形。
/// </summary>
/// <remarks>
/// <para>
/// **这些区域当前不含任何调度语义**，只把「哪片地是上货区」这件事结构化地记下来。
/// 它们不影响寻路、不影响交通预约、不影响任务分配；限速、禁入等规则是否按区域生效
/// 尚未与导师确认，在确认前不实现，也不让任何代码按区域分支。
/// </para>
/// <para>
/// 与 <see cref="SortingShowcaseLayout"/> 的分工：那边管「站点在哪」，这边管「一片范围在哪」。
/// 两者用测试钉在一起，防止改了站点却忘了改区域。
/// </para>
/// </remarks>
public static class SortingShowcaseZones
{
    /// <summary>上货区标识。</summary>
    public const string PickupZoneId = "Z-PICKUP";

    /// <summary>卸货区标识。</summary>
    public const string DropZoneId = "Z-DROP";

    /// <summary>上货区：行 5–7、列 5–25，覆盖全部上货站并各留一格余量。</summary>
    public static ZoneRect PickupRect { get; } = new(5, 5, 3, 21);

    /// <summary>卸货区：行 23–25、列 8–28，覆盖全部卸货格口并各留一格余量。</summary>
    public static ZoneRect DropRect { get; } = new(23, 8, 3, 21);

    /// <summary>构造示例区域表。</summary>
    public static ZoneMap Create() => new(new[]
    {
        Zone.Create(PickupZoneId, PickupRect.Expand(), "上货区", "PickupArea"),
        Zone.Create(DropZoneId, DropRect.Expand(), "卸货区", "DropArea"),
    });
}
