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
}
