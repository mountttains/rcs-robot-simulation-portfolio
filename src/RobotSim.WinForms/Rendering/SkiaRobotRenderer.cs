using RobotSim.Core.Map;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;
using RobotSim.Core.Viewport;
using SkiaSharp;

namespace RobotSim.WinForms.Rendering;

/// <summary>
/// SkiaSharp 机器人渲染器。与 <see cref="RobotRenderer"/> 行为等价：只负责把快照画到画布上，
/// 不持有仿真状态、不做运动计算。
/// </summary>
internal sealed class SkiaRobotRenderer : IDisposable
{
    /// <summary>机身相对格边长的比例，留出边距便于看清所属格子。</summary>
    private const float BodyScale = 0.62f;

    /// <summary>朝向箭头相对格边长的比例。</summary>
    private const float ArrowLengthScale = 0.30f;

    /// <summary>与 GDI+ 版 8pt 等价的字号。SKFont 用像素单位，8pt 在 96dpi 下约等于 10.67px。</summary>
    private const float LabelFontSizePixels = 8f * 96f / 72f;

    private readonly SKPaint _bodyPaint;
    private readonly SKPaint _headingFillPaint;
    private readonly SKPaint _outlinePaint;
    private readonly SKPaint _headingStrokePaint;
    private readonly SKPaint _blockedPaint;
    private readonly SKPaint _labelPaint;
    private readonly SKFont _labelFont;

    /// <summary>按 <see cref="Heading"/> 序号索引的单位箭头路径（尖端在原点，向朝向反方向延伸 1 像素）。</summary>
    private readonly SKPath[] _arrowHeadPaths;
    private bool _disposed;

    public SkiaRobotRenderer()
    {
        _bodyPaint = CreateFillPaint(new SKColor(58, 116, 214));
        _headingFillPaint = CreateFillPaint(new SKColor(255, 214, 92));
        _outlinePaint = CreateStrokePaint(new SKColor(30, 62, 120), 1.5f);
        _headingStrokePaint = CreateStrokePaint(new SKColor(30, 62, 120), 1.5f);
        _blockedPaint = CreateStrokePaint(new SKColor(214, 72, 72), 2.0f);
        _labelPaint = CreateFillPaint(SKColors.White);

        // v4 起 SKPaint 不再承担字体与度量，必须用 SKFont；MeasureText 也挪到了 SKFont 上。
        _labelFont = new SKFont(SKTypeface.FromFamilyName("Segoe UI", SKFontStyle.Bold), LabelFontSizePixels);

        // 箭头只有四个朝向，预先建好单位路径，绘制时用平移+缩放定位，避免每帧分配 SKPath。
        _arrowHeadPaths = new SKPath[4];
        for (int index = 0; index < _arrowHeadPaths.Length; index++)
        {
            (float directionX, float directionY) = GetHeadingVector((Heading)index);
            _arrowHeadPaths[index] = CreateUnitArrowHead(directionX, directionY);
        }
    }

    /// <summary>把机器人画到指定画布上。</summary>
    public void Draw(SKCanvas canvas, RobotSnapshot robot, GridMap map, ViewTransform view)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        ArgumentNullException.ThrowIfNull(robot);
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(view);

        float cellPixels = (float)(map.CellSizeMeters * view.MetersToPixelsScale);
        if (cellPixels < 3f)
        {
            // 缩得过小时机身不足 2px，画出来只会是噪点，直接跳过。
            return;
        }

        ScreenPoint screen = view.WorldToScreen(robot.Position);
        float centerX = (float)screen.X;
        float centerY = (float)screen.Y;

        float bodyPixels = cellPixels * BodyScale;
        float half = bodyPixels / 2f;
        var body = new SKRect(centerX - half, centerY - half, centerX + half, centerY + half);

        canvas.DrawOval(body, _bodyPaint);
        canvas.DrawOval(body, _outlinePaint);

        // 朝向箭头：从机身边缘朝朝向方向画一小段，长度随格子缩放。
        (float directionX, float directionY) = GetHeadingVector(robot.Heading);
        float arrowLength = bodyPixels * ArrowLengthScale;
        float arrowEndX = centerX + (directionX * (half + arrowLength));
        float arrowEndY = centerY + (directionY * (half + arrowLength));
        canvas.DrawLine(centerX, centerY, arrowEndX, arrowEndY, _headingStrokePaint);

        // 单位箭头尖端在原点、底边在 -1 处；平移到箭头端点并放大到实际箭头长度即可。
        float arrowHeadSize = arrowLength * 0.6f;
        canvas.Save();
        canvas.Translate(arrowEndX, arrowEndY);
        canvas.Scale(arrowHeadSize, arrowHeadSize);
        canvas.DrawPath(_arrowHeadPaths[(int)robot.Heading], _headingFillPaint);
        canvas.Restore();

        if (robot.State == RobotState.Blocked)
        {
            // 阻挡状态用红圈标出，使「命令被拒绝」在画面上可观察，而不只依赖状态栏文字。
            var blockedBody = new SKRect(
                centerX - half - 2f,
                centerY - half - 2f,
                centerX + half + 2f,
                centerY + half + 2f);
            canvas.DrawOval(blockedBody, _blockedPaint);
        }

        if (bodyPixels >= 18f)
        {
            DrawBadge(canvas, robot.RobotId, centerX, centerY, half);
        }
    }

    /// <summary>
    /// 绘制连续位姿机器人（v3 引擎）。机身随朝向旋转，支持任意角度。
    /// </summary>
    /// <remarks>
    /// 与 <see cref="Draw"/> 的区别只有两处：位置取 <see cref="Pose2D"/>（连续坐标而非
    /// 格内插值），朝向取弧度（任意角度而非四值枚举）。这两处正是「运动逻辑脱离实际」
    /// 的直接修复——旧渲染只能画 0/90/180/270 四个方向，转向看起来是瞬间跳变。
    /// </remarks>
    public void DrawAgv(SKCanvas canvas, AgvSnapshot robot, GridMap map, ViewTransform view)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(view);

        float cellPixels = (float)(map.CellSizeMeters * view.MetersToPixelsScale);
        if (cellPixels < 3f)
        {
            return;
        }

        ScreenPoint screen = view.WorldToScreen(new WorldPosition(robot.Pose.XMeters, robot.Pose.YMeters));
        float centerX = (float)screen.X;
        float centerY = (float)screen.Y;

        float bodyPixels = cellPixels * BodyScale;
        float half = bodyPixels / 2f;
        var body = new SKRect(centerX - half, centerY - half, centerX + half, centerY + half);

        canvas.DrawOval(body, _bodyPaint);
        canvas.DrawOval(body, _outlinePaint);

        // 朝向箭头按弧度算方向，因此 37.5° 这类角度也能正确显示。
        float directionX = (float)Math.Cos(robot.Pose.ThetaRadians);
        float directionY = (float)Math.Sin(robot.Pose.ThetaRadians);
        float arrowLength = bodyPixels * ArrowLengthScale;
        float arrowEndX = centerX + (directionX * (half + arrowLength));
        float arrowEndY = centerY + (directionY * (half + arrowLength));
        canvas.DrawLine(centerX, centerY, arrowEndX, arrowEndY, _headingStrokePaint);

        // 箭头三角改成按朝向动态旋转，不再受四个预建路径限制。
        float arrowHeadSize = arrowLength * 0.6f;
        canvas.Save();
        canvas.Translate(arrowEndX, arrowEndY);
        canvas.RotateDegrees((float)Pose2D.ToNormalizedDegrees(robot.Pose.ThetaRadians));
        canvas.Scale(arrowHeadSize, arrowHeadSize);
        canvas.DrawPath(_arrowHeadPaths[0], _headingFillPaint);
        canvas.Restore();

        if (robot.State == DispatchState.Waiting)
        {
            // 等待预约时用红圈标出，让「被谁挡住了」在画面上可观察。
            var waitingBody = new SKRect(
                centerX - half - 2f,
                centerY - half - 2f,
                centerX + half + 2f,
                centerY + half + 2f);
            canvas.DrawOval(waitingBody, _blockedPaint);
        }

        if (bodyPixels >= 18f)
        {
            DrawBadge(canvas, robot.RobotId, centerX, centerY, half);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _bodyPaint.Dispose();
        _headingFillPaint.Dispose();
        _outlinePaint.Dispose();
        _headingStrokePaint.Dispose();
        _blockedPaint.Dispose();
        _labelPaint.Dispose();
        _labelFont.Dispose();

        foreach (SKPath path in _arrowHeadPaths)
        {
            path.Dispose();
        }

        _disposed = true;
    }

    private static SKPaint CreateFillPaint(SKColor color) => new()
    {
        Color = color,
        Style = SKPaintStyle.Fill,
        IsAntialias = true,
    };

    private static SKPaint CreateStrokePaint(SKColor color, float strokeWidth) => new()
    {
        Color = color,
        StrokeWidth = strokeWidth,
        Style = SKPaintStyle.Stroke,
        IsAntialias = true,
    };

    private void DrawBadge(SKCanvas canvas, string text, float centerX, float centerY, float half)
    {
        // 机器人一开始可能没有编号，空白徽标只会造成视觉噪声。
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        _labelFont.MeasureText(text, out SKRect bounds);
        float originX = centerX - (bounds.Width / 2f) - bounds.Left;
        float originY = centerY - half - bounds.Height - bounds.Top;
        canvas.DrawText(text, originX, originY, SKTextAlign.Left, _labelFont, _labelPaint);
    }

    private static (float X, float Y) GetHeadingVector(Heading heading) => heading switch
    {
        Heading.North => (0f, -1f),
        Heading.East => (1f, 0f),
        Heading.South => (0f, 1f),
        Heading.West => (-1f, 0f),
        _ => (0f, -1f),
    };

    private static SKPath CreateUnitArrowHead(float directionX, float directionY)
    {
        // 以方向向量构造垂直向量，得到等腰三角形的两个底角；尺寸固定为 1，绘制时再缩放。
        float normalX = -directionY;
        float normalY = directionX;

        var builder = new SKPathBuilder();
        builder.MoveTo(0f, 0f);
        builder.LineTo(-directionX + (normalX * 0.5f), -directionY + (normalY * 0.5f));
        builder.LineTo(-directionX - (normalX * 0.5f), -directionY - (normalY * 0.5f));
        builder.Close();
        return builder.Detach();
    }
}
