using RobotSim.Core.Map;
using RobotSim.Core.Viewport;
using RobotSim.WinForms.Controls;
using SkiaSharp;

namespace RobotSim.WinForms.Rendering;

/// <summary>
/// SkiaSharp 网格渲染器。与 <see cref="GridRenderer"/> 行为等价：只负责把地图与视口变换画到画布上，
/// 不持有缩放/平移状态，也不参与鼠标键盘输入。
/// </summary>
/// <remarks>
/// 全流程走 <see cref="ViewTransform"/> 换算屏幕坐标，不使用 <c>SKCanvas.SetMatrix</c>，
/// 这样像素取整点与 GDI+ 版一致，图形位置可逐像素对照。
/// </remarks>
internal sealed class SkiaGridRenderer : IDisposable
{
    /// <summary>每 5 格画一条颜色更深的参考线，便于肉眼定位行列。</summary>
    private const int ReferenceLineInterval = 5;

    /// <summary>相邻网格线的屏幕间距小于该像素值时不再画次要网格线，避免缩小时糊成一片。</summary>
    private const double MinorLineMinimumSpacingPixels = 4.0;

    private const float LineWidthPixels = 1.0f;
    private const float BorderWidthPixels = 2.0f;

    private readonly SKPaint _minorLinePaint;
    private readonly SKPaint _referenceLinePaint;
    private readonly SKPaint _borderPaint;
    private bool _disposed;

    public SkiaGridRenderer()
    {
        // 配色走主题：地图底色是浅色，网格线必须跟着调浅，
        // 否则旧版深色网格线在浅底上会变成一张「铁栅栏」，压住站点与机器人。
        _minorLinePaint = CreateLinePaint(SkiaPalette.Of(UiTheme.MapGrid), LineWidthPixels);
        _referenceLinePaint = CreateLinePaint(SkiaPalette.Of(UiTheme.MapGridBold), LineWidthPixels);
        _borderPaint = CreateLinePaint(SkiaPalette.Of(UiTheme.MapBorder), BorderWidthPixels);
    }

    /// <summary>把网格画到指定画布上。背景由调用方（控件）负责填充。</summary>
    public void Draw(SKCanvas canvas, GridMap map, ViewTransform view, SKSize viewportSize)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(view);

        // 对应 GDI+ 的 SmoothingMode.None：1 像素网格线必须锐利，不能抗锯齿。
        float mapLeft = ToDevicePixels(view.WorldXToScreenX(0));
        float mapTop = ToDevicePixels(view.WorldYToScreenY(0));
        float mapRight = ToDevicePixels(view.WorldXToScreenX(map.WidthMeters));
        float mapBottom = ToDevicePixels(view.WorldYToScreenY(map.HeightMeters));

        var mapRect = new SKRect(mapLeft, mapTop, mapRight, mapBottom);
        var viewportRect = new SKRect(0, 0, viewportSize.Width, viewportSize.Height);
        if (!mapRect.IntersectsWith(viewportRect))
        {
            return;
        }

        // 与 GDI+ 版一致：与视口求交后再裁剪线的端点，避免画出视口外的超长线段。
        SKRect visibleMapRect = SKRect.Intersect(mapRect, viewportRect);
        if (visibleMapRect.Width <= 0 || visibleMapRect.Height <= 0)
        {
            return;
        }

        bool drawMinorLines = map.CellSizeMeters * view.MetersToPixelsScale >= MinorLineMinimumSpacingPixels;
        WorldBounds visibleWorld = view.GetVisibleWorldBounds((int)viewportSize.Width, (int)viewportSize.Height);

        DrawColumnLines(canvas, map, view, visibleWorld, visibleMapRect, drawMinorLines);
        DrawRowLines(canvas, map, view, visibleWorld, visibleMapRect, drawMinorLines);

        // 边框最后画，保证被视口裁掉一部分时地图边界依然清晰可见。
        canvas.DrawRect(mapRect, _borderPaint);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _minorLinePaint.Dispose();
        _referenceLinePaint.Dispose();
        _borderPaint.Dispose();
        _disposed = true;
    }

    private static SKPaint CreateLinePaint(SKColor color, float strokeWidth) => new()
    {
        Color = color,
        StrokeWidth = strokeWidth,
        Style = SKPaintStyle.Stroke,
        IsAntialias = false,
        StrokeCap = SKStrokeCap.Butt,
    };

    /// <summary>像素取整，让 1 像素宽的线落在完整的设备像素上，避免发虚。</summary>
    private static float ToDevicePixels(double deviceCoordinate) => (float)Math.Round(deviceCoordinate);

    private static bool ShouldDrawLine(int gridIndex, bool drawMinorLines) =>
        drawMinorLines || (gridIndex % ReferenceLineInterval == 0);

    private void DrawColumnLines(
        SKCanvas canvas,
        GridMap map,
        ViewTransform view,
        WorldBounds visibleWorld,
        SKRect visibleMapRect,
        bool drawMinorLines)
    {
        int firstColumn = (int)Math.Clamp(
            Math.Floor(visibleWorld.LeftMeters / map.CellSizeMeters),
            0.0,
            map.Columns);
        int lastColumn = (int)Math.Clamp(
            Math.Ceiling(visibleWorld.RightMeters / map.CellSizeMeters),
            0.0,
            map.Columns);

        for (int column = firstColumn; column <= lastColumn; column++)
        {
            if (!ShouldDrawLine(column, drawMinorLines))
            {
                continue;
            }

            float x = ToDevicePixels(view.WorldXToScreenX(column * map.CellSizeMeters));
            canvas.DrawLine(
                x,
                visibleMapRect.Top,
                x,
                visibleMapRect.Bottom,
                column % ReferenceLineInterval == 0 ? _referenceLinePaint : _minorLinePaint);
        }
    }

    private void DrawRowLines(
        SKCanvas canvas,
        GridMap map,
        ViewTransform view,
        WorldBounds visibleWorld,
        SKRect visibleMapRect,
        bool drawMinorLines)
    {
        int firstRow = (int)Math.Clamp(
            Math.Floor(visibleWorld.TopMeters / map.CellSizeMeters),
            0.0,
            map.Rows);
        int lastRow = (int)Math.Clamp(
            Math.Ceiling(visibleWorld.BottomMeters / map.CellSizeMeters),
            0.0,
            map.Rows);

        for (int row = firstRow; row <= lastRow; row++)
        {
            if (!ShouldDrawLine(row, drawMinorLines))
            {
                continue;
            }

            float y = ToDevicePixels(view.WorldYToScreenY(row * map.CellSizeMeters));
            canvas.DrawLine(
                visibleMapRect.Left,
                y,
                visibleMapRect.Right,
                y,
                row % ReferenceLineInterval == 0 ? _referenceLinePaint : _minorLinePaint);
        }
    }
}
