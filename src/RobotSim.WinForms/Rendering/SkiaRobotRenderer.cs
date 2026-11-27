using RobotSim.Core.Map;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;
using RobotSim.Core.Viewport;
using RobotSim.WinForms.Controls;
using SkiaSharp;

namespace RobotSim.WinForms.Rendering;

/// <summary>
/// SkiaSharp 机器人渲染器。只负责把快照画到画布上，不持有仿真状态、不做运动计算。
/// </summary>
/// <remarks>
/// <para>
/// **视觉形态：实心圆 + 浅色描边 + 圆内朝向三角 + 圆内编号 + 左右侧轮条。**
/// 依据 2026-11-27 的设计参考稿（<c>docs/07-assets/ui-template/ref-robot-style.png</c>：
/// 实心圆、浅蓝白描边、圆内白三角表示朝向、圆心下方白色编号、
/// 圆左右边缘各一条深色竖向轮条、选中时圆外加蓝色方框）。
/// </para>
/// <para>
/// **为什么必须有侧轮条**：圆是旋转对称图形，单独一个三角旋转时，
/// 静止的圆提供不了任何「车体在转」的参照，看上去就像「箭头自己在转」。
/// 侧轮条是俯视图上真正的轮子，垂直于行进方向，随车头一起绕圆心旋转，
/// 读者才能把整台车看成一个刚体。
/// </para>
/// <para>
/// **为什么放弃早前的「半透明立体球」**：球体靠高光与暗部做体积感，
/// 但它把编号挤到圆外上方，而多车密集时圆外的字会互相压住读不出；
/// 实心圆能把编号放进圆内，且状态色饱和度足够，一眼分得清蓝/绿/黄/红。
/// 另有一个现实原因：原立体球的高光与暗部在机身直径不足 20px 时会糊成色斑。
/// </para>
/// <para>
/// **机身所有元素（圆、三角、轮条）都在同一个旋转坐标系里绘制**，编号除外：
/// 文字跟着车头转会变成侧躺的竖排字，多车密集时几乎无法辨认，
/// 因此编号在外层坐标系绘制，始终保持水平。
/// </para>
/// <para>
/// **描边与轮条的颜色都由状态基色派生，不新增主题色**：轮子是车身的一部分，
/// 它的深浅必须跟着蓝/绿/黄/红一起变；写死一个深灰会在绿色车身上变成脏点。
/// </para>
/// <para>
/// **颜色语义见 <see cref="AgvVisualState"/>**：蓝=空闲、绿=载货/执行中、黄=卸货、红=死锁。
/// 选中态不占用状态色，而是用**强调色描边方框**表示——它必须与四种状态色正交，
/// 否则「选中 + 死锁」这种组合无法表达。
/// </para>
/// </remarks>
internal sealed class SkiaRobotRenderer : IDisposable
{
    /// <summary>机身直径相对格边长的比例。留出边距给外凸的侧轮条。</summary>
    private const float BodyScale = 0.68f;

    /// <summary>描边宽度占机身半径的比例。</summary>
    /// <remarks>参考稿实测：圆直径 108px、浅色环宽约 2.5px，即 0.046r。取略大值保证缩小后仍可见。</remarks>
    private const float OutlineWidthScale = 0.055f;

    /// <summary>描边最小宽度，像素。保证缩小后仍有一像素级的浅边。</summary>
    private const float OutlineMinWidth = 1.1f;

    /// <summary>描边色由基色向白色混合的比例。参考稿实测边界色 #F3F8FF，接近纯白。</summary>
    private const float OutlineWhitenRatio = 0.85f;

    /// <summary>
    /// 侧轮条中心距圆心的距离，机身半径的倍数。
    /// </summary>
    /// <remarks>
    /// 参考稿实测 1.12r——轮条在描边**外侧**，把圆"撑"成一台有轮子的车。
    /// 若轮条画在圆内，它会与机身基色混在一起，又退化成"只有箭头在转"。
    /// </remarks>
    private const float WheelOffsetScale = 1.12f;

    /// <summary>侧轮条长度（沿行进方向），机身半径的倍数。参考稿实测 29/54 ≈ 0.54r。</summary>
    private const float WheelLengthScale = 0.54f;

    /// <summary>侧轮条厚度（垂直行进方向），机身半径的倍数。参考稿实测 0.14r。</summary>
    private const float WheelThicknessScale = 0.14f;

    /// <summary>侧轮条保留基色亮度的比例。越小越暗，用于与机身拉开层次。</summary>
    private const float WheelBrightnessRatio = 0.52f;

    /// <summary>侧轮条绘制的最小半径，像素。低于它轮条会糊成噪点，不如不画。</summary>
    private const float WheelMinRadiusPixels = 6f;

    /// <summary>选中框相对机身边缘的外扩量占半径的比例。需包住外凸的侧轮条。</summary>
    private const float SelectionPaddingScale = 0.42f;

    /// <summary>编号字号相对机身半径的比例。</summary>
    /// <remarks>
    /// 用比例而不是固定像素：固定字号在缩小后会把圆塞满，放大后又显得过小。
    /// 参考稿实测大写字母高 18px、圆半径 54px，字号 ≈ 26px ≈ 0.48r，取 0.52 留一点清晰余量。
    /// </remarks>
    private const float LabelSizeScale = 0.52f;

    /// <summary>编号基线相对圆心的下移量，机身半径的倍数。</summary>
    /// <remarks>参考稿实测编号文字垂直中心在 +0.19r，按 0.52r 字高的字面中心反推基线约 +0.36r。</remarks>
    private const float LabelBaselineOffsetScale = 0.36f;

    /// <summary>编号字号下限，像素。低于它就不再显示，避免糊成一团。</summary>
    private const float LabelMinSizePixels = 6.5f;

    /// <summary>
    /// 四种视觉状态对应的机身基础色。顺序与 <see cref="AgvVisualState"/> 一致。
    /// </summary>
    /// <remarks>
    /// 取主题里的 <c>Agv*</c> 四色而不是在这里写死：图例、右侧列表、状态栏都用同一组色，
    /// 分两处定义迟早会出现「图例是绿的、地图上是蓝的」这种没人能一眼看出的错配。
    /// </remarks>
    private static readonly SKColor[] StateColors =
    [
        SkiaPalette.Of(UiTheme.AgvIdle),
        SkiaPalette.Of(UiTheme.AgvCarrying),
        SkiaPalette.Of(UiTheme.AgvDropping),
        SkiaPalette.Of(UiTheme.AgvDeadlocked),
    ];

    /// <summary>选中框颜色。取主题强调色，与侧栏选中行同色，形成一致的「当前操作」语义。</summary>
    private static readonly SKColor SelectionColor = SkiaPalette.Of(UiTheme.Accent);

    private readonly SKPaint _bodyPaint;
    private readonly SKPaint _outlinePaint;
    private readonly SKPaint _wheelPaint;
    private readonly SKPaint _headingPaint;
    private readonly SKPaint _labelPaint;
    private readonly SKPaint _selectionPaint;
    private readonly SKFont _labelFont;

    /// <summary>
    /// 单位朝向三角：尖端在 (0, -1)，即「屏幕上方」。坐标是机身半径的倍数。
    /// </summary>
    private readonly SKPath _headingArrowPath;

    private SKColor _lastColor = SKColors.Transparent;
    private SKColor _lastOutlineColor = SKColors.Transparent;
    private SKColor _lastWheelColor = SKColors.Transparent;
    private float _lastLabelSize;

    private bool _disposed;

    public SkiaRobotRenderer()
    {
        _bodyPaint = new SKPaint
        {
            Style = SKPaintStyle.Fill,
            IsAntialias = true,
        };

        _outlinePaint = new SKPaint
        {
            Style = SKPaintStyle.Stroke,
            IsAntialias = true,
        };

        // 侧轮条用基色压暗后的实心圆角矩形：比机身深一档，才能在圆边缘独立成形。
        _wheelPaint = new SKPaint
        {
            Style = SKPaintStyle.Fill,
            IsAntialias = true,
        };

        // 朝向三角用白色实心：实心圆底色饱和度足够高，白三角反差明确。
        _headingPaint = new SKPaint
        {
            Color = new SKColor(255, 255, 255, 240),
            Style = SKPaintStyle.Fill,
            IsAntialias = true,
        };

        // 编号也用白色：它画在实心圆内，深色字会在蓝/绿/红底上读不出。
        _labelPaint = new SKPaint
        {
            Color = new SKColor(255, 255, 255, 245),
            Style = SKPaintStyle.Fill,
            IsAntialias = true,
        };

        _selectionPaint = new SKPaint
        {
            Color = SelectionColor,
            Style = SKPaintStyle.Stroke,
            IsAntialias = true,
        };

        _labelFont = new SKFont(SKTypeface.FromFamilyName("Segoe UI", SKFontStyle.Bold), 10f);

        _headingArrowPath = CreateUnitHeadingArrow();
    }

    /// <summary>
    /// 绘制连续位姿机器人。
    /// </summary>
    /// <param name="visualState">颜色语义。由调用方按任务与调度状态合并得出。</param>
    /// <param name="isSelected">
    /// 是否为「当前操作车辆」。为 true 时在圆外画一个强调色方框。
    /// </param>
    public void DrawAgv(
        SKCanvas canvas,
        AgvSnapshot robot,
        GridMap map,
        ViewTransform view,
        AgvVisualState visualState,
        bool isSelected = false)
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
        float radius = cellPixels * BodyScale / 2f;
        SKColor baseColor = StateColors[(int)visualState];

        // 机身整体进入旋转坐标系：圆、轮条、三角共用一套车体局部坐标，
        // 因此朝向变化时它们作为刚体一起转，而不是只有三角在转。
        float headingDegrees = (float)Pose2D.ToNormalizedDegrees(robot.Pose.ThetaRadians);

        canvas.Save();
        canvas.Translate(centerX, centerY);
        canvas.RotateDegrees(headingDegrees + 90f);

        DrawBody(canvas, radius, baseColor);
        DrawWheels(canvas, radius, baseColor);
        DrawHeadingArrow(canvas, radius);

        canvas.Restore();

        // 编号与选中框留在未旋转坐标系：文字跟车头转会侧躺，方框跟车头转也不再是「框」。
        DrawBadge(canvas, robot.RobotId, centerX, centerY, radius);

        if (isSelected)
        {
            DrawSelection(canvas, centerX, centerY, radius);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _bodyPaint.Dispose();
        _outlinePaint.Dispose();
        _wheelPaint.Dispose();
        _headingPaint.Dispose();
        _labelPaint.Dispose();
        _selectionPaint.Dispose();
        _labelFont.Dispose();
        _headingArrowPath.Dispose();

        _disposed = true;
    }

    /// <summary>画实心圆机身与浅色描边。坐标原点为圆心，由调用方完成旋转与平移。</summary>
    /// <param name="radius">机身半径，像素。</param>
    /// <param name="color">状态基色。</param>
    private void DrawBody(SKCanvas canvas, float radius, SKColor color)
    {
        // 基色每帧可能变（状态迁移），因此不预建四套画笔，只改一个画笔的颜色。
        // 赋值前比对可以避免每帧都触发画笔内部状态刷新。
        if (_lastColor != color)
        {
            _bodyPaint.Color = color;
            _lastColor = color;
        }

        var body = new SKRect(-radius, -radius, radius, radius);
        canvas.DrawOval(body, _bodyPaint);

        // 描边由基色向白色混合而来：地图底色与状态色（尤其绿色）在中低饱和度下接近，
        // 没有描边时圆边会融进格子线里，看上去像「一坨颜色」而不是「一台车」。
        // 用派生浅色而不是纯白：纯白描边在浅色地图背景上会亮得刺眼，
        // 而派生色自带状态倾向，绿车得到浅绿边、红车得到浅红边，四色都协调。
        SKColor outlineColor = Blend(color, SKColors.White, OutlineWhitenRatio);
        if (_lastOutlineColor != outlineColor)
        {
            _outlinePaint.Color = outlineColor;
            _lastOutlineColor = outlineColor;
        }

        _outlinePaint.StrokeWidth = Math.Max(radius * OutlineWidthScale, OutlineMinWidth);
        canvas.DrawOval(body, _outlinePaint);
    }

    /// <summary>
    /// 画左右侧轮条。坐标原点为圆心、车头朝 −Y，轮条垂直于行进方向。
    /// </summary>
    /// <remarks>
    /// 这是「整台车在转」的唯一视觉依据：圆是旋转对称的，只画三角时读者看到的是
    /// 「箭头自己在转」而不是「车在转」。轮子是俯视图上真实存在的部件，
    /// 它绕圆心转动才能把车体读成一个刚体。
    /// </remarks>
    private void DrawWheels(SKCanvas canvas, float radius, SKColor baseColor)
    {
        if (radius < WheelMinRadiusPixels)
        {
            return;
        }

        SKColor wheelColor = Blend(baseColor, SKColors.Black, 1f - WheelBrightnessRatio);
        if (_lastWheelColor != wheelColor)
        {
            _wheelPaint.Color = wheelColor;
            _lastWheelColor = wheelColor;
        }

        float halfLength = radius * WheelLengthScale / 2f;
        float halfThickness = radius * WheelThicknessScale / 2f;
        float offset = radius * WheelOffsetScale;
        float corner = halfThickness;

        var left = new SKRect(-offset - halfThickness, -halfLength, -offset + halfThickness, halfLength);
        var right = new SKRect(offset - halfThickness, -halfLength, offset + halfThickness, halfLength);

        canvas.DrawRoundRect(left, corner, corner, _wheelPaint);
        canvas.DrawRoundRect(right, corner, corner, _wheelPaint);
    }

    /// <summary>
    /// 画朝向三角：位于圆上三分之一，尖端指向车头。坐标原点为圆心。
    /// </summary>
    /// <remarks>
    /// 相比短线的优点：三角的「尖」本身就是一个方向信号，读者不需要先判断哪端是车头。
    /// 三角收在圆上三分之一而不顶到圆边，是为了留出外侧描边的呼吸感，
    /// 也让三角与圆心下方的编号之间有一段明确的空白。
    /// <para>
    /// 小尺寸时按比例缩放会不到 3px 而看不见，因此给底边宽度设了像素下限：
    /// 宁可比参考稿略宽，也不能让「车头在哪」这个问题在缩小后消失。
    /// </para>
    /// </remarks>
    private void DrawHeadingArrow(SKCanvas canvas, float radius)
    {
        if (radius < 5f)
        {
            return;
        }

        // 底边全宽 = 2 × 0.17r = 0.34r；低于 3px 时整体放大，保证三角仍可辨认。
        float minWidthScale = 3f / (0.34f * radius);
        float arrowScale = radius * Math.Max(1f, minWidthScale);

        canvas.Scale(arrowScale);
        canvas.DrawPath(_headingArrowPath, _headingPaint);
    }

    /// <summary>画机器人编号，位置在圆内偏下（三角下方）。</summary>
    private void DrawBadge(SKCanvas canvas, string text, float centerX, float centerY, float radius)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        float size = radius * LabelSizeScale;
        if (size < LabelMinSizePixels)
        {
            return;
        }

        // 字号随半径变化：改字号会重建字体度量，因此比对后仅在变化时更新。
        if (Math.Abs(_lastLabelSize - size) > 0.05f)
        {
            _labelFont.Size = size;
            _lastLabelSize = size;
        }

        _labelFont.MeasureText(text, out SKRect bounds);
        float originX = centerX - (bounds.Width / 2f) - bounds.Left;
        float originY = centerY + radius * LabelBaselineOffsetScale;

        canvas.DrawText(text, originX, originY, SKTextAlign.Left, _labelFont, _labelPaint);
    }

    /// <summary>画选中框：圆外的方框。</summary>
    /// <remarks>
    /// 用**方框**而不是外环圆：地图上一圈圈的圆已经被车身与格口占满，
    /// 方形轮廓在网格背景里辨识度更高，也不容易与死锁的圆环混淆。
    /// </remarks>
    private void DrawSelection(SKCanvas canvas, float centerX, float centerY, float radius)
    {
        float half = radius + Math.Max(radius * SelectionPaddingScale, 3f);
        _selectionPaint.StrokeWidth = Math.Max(radius * 0.10f, 1.4f);

        var box = new SKRect(centerX - half, centerY - half, centerX + half, centerY + half);
        canvas.DrawRect(box, _selectionPaint);
    }

    /// <summary>
    /// 构造单位朝向三角。所有坐标都是**机身半径的倍数**，绘制时统一缩放。
    /// </summary>
    /// <remarks>
    /// 三角默认朝**屏幕上方**，随车体坐标系整体旋转 θ+90°，这样「向上」在视觉上就是正前方，
    /// 不需要读者理解角度坐标系。三角收在圆上三分之一部（−0.85r 到 −0.50r），
    /// 既不顶到描边，也给圆心下方的编号让出空间。
    /// 尺寸来自参考稿实测：尖端 −0.85r、底边 −0.50r、底边半宽 0.17r。
    /// </remarks>
    private static SKPath CreateUnitHeadingArrow()
    {
        const float tipY = -0.85f;
        const float baseY = -0.50f;
        const float baseHalfWidth = 0.17f;

        var builder = new SKPathBuilder();

        builder.MoveTo(0f, tipY);
        builder.LineTo(-baseHalfWidth, baseY);
        builder.LineTo(baseHalfWidth, baseY);
        builder.Close();

        return builder.Detach();
    }

    /// <summary>按比例混合两种颜色。<paramref name="ratio"/> 为 0 取 <paramref name="from"/>，为 1 取 <paramref name="to"/>。</summary>
    private static SKColor Blend(SKColor from, SKColor to, float ratio)
    {
        return new SKColor(
            (byte)(from.Red + ((to.Red - from.Red) * ratio)),
            (byte)(from.Green + ((to.Green - from.Green) * ratio)),
            (byte)(from.Blue + ((to.Blue - from.Blue) * ratio)),
            255);
    }
}
