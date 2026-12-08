using System.Drawing.Drawing2D;
using RobotSim.Core.Map;
using RobotSim.Core.Viewport;

namespace RobotSim.WinForms.Rendering;

/// <summary>
/// GDI+ 网格渲染器。只负责把地图与视口变换画到画布上，
/// 不持有缩放/平移状态，也不参与鼠标键盘输入。
/// </summary>
internal sealed class GridRenderer : IDisposable
{
    /// <summary>每 5 格画一条颜色更深的参考线，便于肉眼定位行列。</summary>
    private const int ReferenceLineInterval = 5;

    /// <summary>相邻网格线的屏幕间距小于该像素值时不再画次要网格线，避免缩小时糊成一片。</summary>
    private const double MinorLineMinimumSpacingPixels = 4.0;

    private const float LineWidthPixels = 1.0f;
    private const float BorderWidthPixels = 2.0f;

    private readonly Pen _minorLinePen;
    private readonly Pen _referenceLinePen;
    private readonly Pen _borderPen;
    private bool _disposed;

    public GridRenderer()
    {
        _minorLinePen = new Pen(Color.FromArgb(214, 219, 226), LineWidthPixels);
        _referenceLinePen = new Pen(Color.FromArgb(158, 168, 182), LineWidthPixels);
        _borderPen = new Pen(Color.FromArgb(46, 54, 66), BorderWidthPixels);
    }

    /// <summary>把网格画到指定绘图面上。背景由调用方（控件）负责填充。</summary>
    public void Draw(Graphics graphics, GridMap map, ViewTransform view, Size viewportSize)
    {
        ArgumentNullException.ThrowIfNull(graphics);
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(view);

        graphics.SmoothingMode = SmoothingMode.None;

        float mapLeft = ToDevicePixels(view.WorldXToScreenX(0));
        float mapTop = ToDevicePixels(view.WorldYToScreenY(0));
        float mapRight = ToDevicePixels(view.WorldXToScreenX(map.WidthMeters));
        float mapBottom = ToDevicePixels(view.WorldYToScreenY(map.HeightMeters));

        var mapRect = new RectangleF(mapLeft, mapTop, mapRight - mapLeft, mapBottom - mapTop);
        var viewportRect = new RectangleF(0, 0, viewportSize.Width, viewportSize.Height);
        RectangleF visibleMapRect = RectangleF.Intersect(mapRect, viewportRect);
        if (visibleMapRect.Width <= 0 || visibleMapRect.Height <= 0)
        {
            return;
        }

        bool drawMinorLines = map.CellSizeMeters * view.MetersToPixelsScale >= MinorLineMinimumSpacingPixels;
        WorldBounds visibleWorld = view.GetVisibleWorldBounds(viewportSize.Width, viewportSize.Height);

        DrawColumnLines(graphics, map, view, visibleWorld, visibleMapRect, drawMinorLines);
        DrawRowLines(graphics, map, view, visibleWorld, visibleMapRect, drawMinorLines);

        // 边框最后画，保证被视口裁掉一部分时地图边界依然清晰可见。
        graphics.DrawRectangle(_borderPen, mapRect.X, mapRect.Y, mapRect.Width, mapRect.Height);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _minorLinePen.Dispose();
        _referenceLinePen.Dispose();
        _borderPen.Dispose();
        _disposed = true;
    }

    /// <summary>像素取整，让 1 像素宽的线落在完整的设备像素上，避免发虚。</summary>
    private static float ToDevicePixels(double deviceCoordinate) => (float)Math.Round(deviceCoordinate);

    private static bool ShouldDrawLine(int gridIndex, bool drawMinorLines) =>
        drawMinorLines || (gridIndex % ReferenceLineInterval == 0);

    private void DrawColumnLines(
        Graphics graphics,
        GridMap map,
        ViewTransform view,
        WorldBounds visibleWorld,
        RectangleF visibleMapRect,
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
            graphics.DrawLine(
                column % ReferenceLineInterval == 0 ? _referenceLinePen : _minorLinePen,
                x,
                visibleMapRect.Top,
                x,
                visibleMapRect.Bottom);
        }
    }

    private void DrawRowLines(
        Graphics graphics,
        GridMap map,
        ViewTransform view,
        WorldBounds visibleWorld,
        RectangleF visibleMapRect,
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
            graphics.DrawLine(
                row % ReferenceLineInterval == 0 ? _referenceLinePen : _minorLinePen,
                visibleMapRect.Left,
                y,
                visibleMapRect.Right,
                y);
        }
    }
}
