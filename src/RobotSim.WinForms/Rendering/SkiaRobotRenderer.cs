using RobotSim.Core.Map;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;
using RobotSim.Core.Viewport;
using RobotSim.WinForms.Controls;
using SkiaSharp;

namespace RobotSim.WinForms.Rendering;

/// <summary>
/// SkiaSharp 机器人渲染器：状态色圆环、圆心朝向线和机器人编号。
/// </summary>
/// <remarks>
/// 本类只负责把快照画到画布上，不持有仿真状态，也不参与运动计算。
/// 朝向线从圆心指向车头，避免圆内三角与外凸轮条让机器人在高密度地图里显得过小。
/// </remarks>
internal sealed class SkiaRobotRenderer : IDisposable
{
    /// <summary>机器人圆环直径相对格边长的比例。</summary>
    private const float BodyScale = 0.84f;

    /// <summary>圆环宽度占半径的比例。</summary>
    private const float OutlineWidthScale = 0.09f;

    /// <summary>圆环最小线宽，像素。</summary>
    private const float OutlineMinWidth = 1.6f;

    /// <summary>朝向线长度占半径的比例。</summary>
    private const float HeadingLengthScale = 0.82f;

    /// <summary>朝向线宽度占半径的比例。</summary>
    private const float HeadingWidthScale = 0.07f;

    /// <summary>编号字号相对半径的比例。</summary>
    private const float LabelSizeScale = 0.38f;

    /// <summary>编号字号下限，像素。低于该值不显示编号。</summary>
    private const float LabelMinSizePixels = 6.5f;

    /// <summary>选中框相对圆环的外扩量占半径的比例。</summary>
    private const float SelectionPaddingScale = 0.28f;

    private static readonly SKColor[] StateColors =
    [
        SkiaPalette.Of(UiTheme.AgvIdle),
        SkiaPalette.Of(UiTheme.AgvCarrying),
        SkiaPalette.Of(UiTheme.AgvDropping),
        SkiaPalette.Of(UiTheme.AgvDeadlocked),
    ];

    private readonly SKPaint _bodyPaint;
    private readonly SKPaint _outlinePaint;
    private readonly SKPaint _headingPaint;
    private readonly SKPaint _labelPaint;
    private readonly SKPaint _selectionPaint;
    private readonly SKFont _labelFont;
    private SKColor _lastStateColor = SKColors.Transparent;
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

        _headingPaint = new SKPaint
        {
            Style = SKPaintStyle.Stroke,
            StrokeCap = SKStrokeCap.Round,
            IsAntialias = true,
        };

        _labelPaint = new SKPaint
        {
            Color = SkiaPalette.Of(UiTheme.TextPrimary),
            Style = SKPaintStyle.Fill,
            IsAntialias = true,
        };

        _selectionPaint = new SKPaint
        {
            Color = SkiaPalette.Of(UiTheme.Accent),
            Style = SKPaintStyle.Stroke,
            IsAntialias = true,
        };

        _labelFont = new SKFont(SKTypeface.FromFamilyName("Segoe UI", SKFontStyle.Bold), 10f);
    }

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
        SKColor stateColor = StateColors[(int)visualState];

        if (_lastStateColor != stateColor)
        {
            _bodyPaint.Color = Blend(stateColor, SKColors.White, 0.92f);
            _outlinePaint.Color = stateColor;
            _headingPaint.Color = stateColor;
            _lastStateColor = stateColor;
        }

        var body = new SKRect(centerX - radius, centerY - radius, centerX + radius, centerY + radius);
        canvas.DrawOval(body, _bodyPaint);
        _outlinePaint.StrokeWidth = Math.Max(radius * OutlineWidthScale, OutlineMinWidth);
        canvas.DrawOval(body, _outlinePaint);

        float headingDegrees = (float)Pose2D.ToNormalizedDegrees(robot.Pose.ThetaRadians);
        canvas.Save();
        canvas.Translate(centerX, centerY);
        canvas.RotateDegrees(headingDegrees + 90f);
        _headingPaint.StrokeWidth = Math.Max(radius * HeadingWidthScale, 1.4f);
        canvas.DrawLine(0f, 0f, 0f, -radius * HeadingLengthScale, _headingPaint);
        canvas.Restore();

        DrawBadge(canvas, robot.RobotId, centerX, centerY, radius);

        if (isSelected)
        {
            float half = radius + Math.Max(radius * SelectionPaddingScale, 3f);
            _selectionPaint.StrokeWidth = Math.Max(radius * 0.08f, 1.4f);
            canvas.DrawRect(
                new SKRect(centerX - half, centerY - half, centerX + half, centerY + half),
                _selectionPaint);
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
        _headingPaint.Dispose();
        _labelPaint.Dispose();
        _selectionPaint.Dispose();
        _labelFont.Dispose();
        _disposed = true;
    }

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

        if (Math.Abs(_lastLabelSize - size) > 0.05f)
        {
            _labelFont.Size = size;
            _lastLabelSize = size;
        }

        _labelFont.MeasureText(text, out SKRect bounds);
        float originX = centerX - (bounds.Width / 2f) - bounds.Left;
        float originY = centerY + (radius * 0.46f);
        canvas.DrawText(text, originX, originY, SKTextAlign.Left, _labelFont, _labelPaint);
    }

    private static SKColor Blend(SKColor from, SKColor to, float ratio) =>
        new(
            (byte)(from.Red + ((to.Red - from.Red) * ratio)),
            (byte)(from.Green + ((to.Green - from.Green) * ratio)),
            (byte)(from.Blue + ((to.Blue - from.Blue) * ratio)),
            255);
}
