using RobotSim.Core.Map;

namespace RobotSim.Core.Robots;

/// <summary>
/// 朝向与网格步进的换算。集中在一个地方，避免四个方向的行列增量散落在各处。
/// </summary>
public static class HeadingExtensions
{
    /// <summary>按设计方案课题 3 要求左转 90°。</summary>
    public static Heading TurnLeft(this Heading heading) =>
        (Heading)(((int)heading + 3) % 4);

    /// <summary>按设计方案课题 3 要求右转 90°。</summary>
    public static Heading TurnRight(this Heading heading) =>
        (Heading)(((int)heading + 1) % 4);

    /// <summary>朝向前进一格后的网格坐标。越界判断由调用方通过地图完成。</summary>
    public static GridPosition Step(this Heading heading, GridPosition from)
    {
        return heading switch
        {
            Heading.North => new GridPosition(from.Row - 1, from.Column),
            Heading.East => new GridPosition(from.Row, from.Column + 1),
            Heading.South => new GridPosition(from.Row + 1, from.Column),
            Heading.West => new GridPosition(from.Row, from.Column - 1),
            _ => throw new ArgumentOutOfRangeException(nameof(heading), heading, "未知朝向。"),
        };
    }

    /// <summary>中文显示名，供状态栏与调试输出使用。</summary>
    public static string ToDisplayName(this Heading heading) => heading switch
    {
        Heading.North => "北",
        Heading.East => "东",
        Heading.South => "南",
        Heading.West => "西",
        _ => "未知",
    };

    // ---------------------------------------------------------------- 角度表示
    //
    // 以下三项是「将来换连续角度」的预留接口。当前实现按枚举换算，行为与原枚举完全一致。
    //
    // 为什么要先包这一层：一旦外部代码开始依赖「朝向 = 0/90/180/270 度」，
    // 将来把 Heading 换成 float 弧度时，这些调用点全都不用改，
    // 只需改本文件的三个换算实现。若外部直接写 (int)heading * 90，
    // 换实现时就要满仓库找乘法。
    //
    // 为什么现在不真的换成连续角度：网格是四邻接整数坐标，
    // 「前进一格」必须落在四邻格之一，连续角度在这个坐标系里没有表达力。
    // 真要支持斜向/任意方向，需要同时换连续位姿、几何碰撞与折线路径，
    // 换 Heading 只是其中最小的一块。

    /// <summary>
    /// 朝向对应的角度，单位「度」。北为 0，顺时针增大，取值范围 [0, 360)。
    /// </summary>
    /// <remarks>
    /// 世界坐标 Y 轴向下，因此角度按屏幕坐标系顺时针增长（北 0°、东 90°、南 180°、西 270°），
    /// 这不是数学上的逆时针约定。绘图或换算时务必注意方向。
    /// </remarks>
    public static double ToDegrees(this Heading heading) => (int)heading * 90.0;

    /// <summary>
    /// 朝向对应的角度，单位「弧度」。北为 0，顺时针增大，取值范围 [0, 2π)。
    /// </summary>
    public static double ToRadians(this Heading heading) => heading.ToDegrees() * Math.PI / 180.0;

    /// <summary>
    /// 由角度反算朝向，取最接近的四方向。
    /// </summary>
    /// <remarks>
    /// 这是「加回量化」的入口：外部若只有角度（例如从配置文件或网络读到的航向），
    /// 必须先经过它落到四方向之一，才能用于网格移动。
    /// 传入 <c>NaN</c> 或无穷大时抛异常——静默返回某个方向会让错误数据看起来正常。
    /// </remarks>
    public static Heading FromDegrees(double degrees)
    {
        if (!double.IsFinite(degrees))
        {
            throw new ArgumentOutOfRangeException(nameof(degrees), degrees, "角度必须是有限数值。");
        }

        // 归一化到 [0, 360) 后再四舍五入到最近的 90 度。
        // 用 Math.Round 而不是截断：截断会让 89.9° 变成北、359.9° 变成西，
        // 而按「最接近」它俩分别应该是东和北。
        double normalized = degrees % 360.0;
        if (normalized < 0.0)
        {
            normalized += 360.0;
        }

        int quadrant = (int)Math.Round(normalized / 90.0, MidpointRounding.AwayFromZero) % 4;
        return (Heading)quadrant;
    }
}
