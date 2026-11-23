using System.Drawing.Drawing2D;
using RobotSim.Core.Map;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;
using RobotSim.Core.Viewport;

namespace RobotSim.WinForms.Rendering;

/// <summary>
/// 机器人渲染器。只负责把快照画到画布上，不持有仿真状态、不做运动计算。
/// 与 <see cref="GridRenderer"/> 分开，避免网格与实体绘制互相牵制。
/// </summary>
internal sealed class RobotRenderer : IDisposable
{
    /// <summary>机身相对格边长的比例，留出边距便于看清所属格子。</summary>
    private const float BodyScale = 0.62f;

    /// <summary>朝向箭头相对格边长的比例。</summary>
    private const float ArrowLengthScale = 0.30f;

    private readonly Brush _bodyBrush;
    private readonly Brush _headingBrush;
    private readonly Pen _outlinePen;
    private readonly Pen _headingPen;
    private readonly Pen _blockedPen;
    private readonly Font _labelFont;
    private readonly Brush _labelBrush;
    private bool _disposed;

    public RobotRenderer()
    {
        _bodyBrush = new SolidBrush(Color.FromArgb(58, 116, 214));
        _headingBrush = new SolidBrush(Color.FromArgb(255, 214, 92));
        _outlinePen = new Pen(Color.FromArgb(30, 62, 120), 1.5f);
        _headingPen = new Pen(Color.FromArgb(30, 62, 120), 1.5f);
        _blockedPen = new Pen(Color.FromArgb(214, 72, 72), 2.0f);
        _labelFont = new Font("Segoe UI", 8f, FontStyle.Bold, GraphicsUnit.Point);
        _labelBrush = new SolidBrush(Color.White);
    }

    /// <summary>把机器人画到指定绘图面上。</summary>
    public void Draw(Graphics graphics, RobotSnapshot robot, GridMap map, ViewTransform view)
    {
        ArgumentNullException.ThrowIfNull(graphics);
        ArgumentNullException.ThrowIfNull(robot);
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(view);

        float cellPixels = (float)(map.CellSizeMeters * view.MetersToPixelsScale);
        if (cellPixels < 3f)
        {
            // 缩得过小时机身不足 2px，画出来只会是噪点，直接跳过。
            return;
        }

        var center = new PointF(
            (float)view.WorldToScreen(robot.Position).X,
            (float)view.WorldToScreen(robot.Position).Y);

        float bodyPixels = cellPixels * BodyScale;
        float half = bodyPixels / 2f;
        var body = new RectangleF(center.X - half, center.Y - half, bodyPixels, bodyPixels);

        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.FillEllipse(_bodyBrush, body);
        graphics.DrawEllipse(_outlinePen, body);

        // 朝向箭头：从机身边缘朝朝向方向画一小段，长度随格子缩放。
        var direction = GetHeadingVector(robot.Heading);
        float arrowLength = bodyPixels * ArrowLengthScale;
        var arrowStart = new PointF(center.X, center.Y);
        var arrowEnd = new PointF(
            center.X + (direction.X * (half + arrowLength)),
            center.Y + (direction.Y * (half + arrowLength)));
        graphics.DrawLine(_headingPen, arrowStart, arrowEnd);
        graphics.FillPolygon(_headingBrush, CreateArrowHead(arrowEnd, direction, arrowLength * 0.6f));

        if (robot.State == RobotState.Blocked)
        {
            // 阻挡状态用红圈标出，使「命令被拒绝」在画面上可观察，而不只依赖状态栏文字。
            graphics.DrawEllipse(
                _blockedPen,
                center.X - half - 2f,
                center.Y - half - 2f,
                bodyPixels + 4f,
                bodyPixels + 4f);
        }

        if (bodyPixels >= 18f)
        {
            DrawBadge(graphics, robot.RobotId, center, half);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _bodyBrush.Dispose();
        _headingBrush.Dispose();
        _outlinePen.Dispose();
        _headingPen.Dispose();
        _blockedPen.Dispose();
        _labelFont.Dispose();
        _labelBrush.Dispose();
        _disposed = true;
    }

    private void DrawBadge(Graphics graphics, string text, PointF center, float half)
    {
        // 机器人一开始可能没有编号，空白徽标只会造成视觉噪声。
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        SizeF size = graphics.MeasureString(text, _labelFont);
        var origin = new PointF(center.X - (size.Width / 2f), center.Y - half - size.Height);
        graphics.DrawString(text, _labelFont, _labelBrush, origin);
    }

    private static PointF GetHeadingVector(Heading heading) => heading switch
    {
        Heading.North => new PointF(0f, -1f),
        Heading.East => new PointF(1f, 0f),
        Heading.South => new PointF(0f, 1f),
        Heading.West => new PointF(-1f, 0f),
        _ => new PointF(0f, -1f),
    };

    private static PointF[] CreateArrowHead(PointF tip, PointF direction, float size)
    {
        // 以方向向量构造垂直向量，得到等腰三角形的两个底角。
        var normal = new PointF(-direction.Y, direction.X);
        return new[]
        {
            tip,
            new PointF(
                tip.X - (direction.X * size) + (normal.X * size * 0.5f),
                tip.Y - (direction.Y * size) + (normal.Y * size * 0.5f)),
            new PointF(
                tip.X - (direction.X * size) - (normal.X * size * 0.5f),
                tip.Y - (direction.Y * size) - (normal.Y * size * 0.5f)),
        };
    }
}
