using RobotSim.Core.Map;
using RobotSim.Core.Sites;
using RobotSim.Core.Viewport;
using RobotSim.WinForms.Controls;
using SkiaSharp;

namespace RobotSim.WinForms.Rendering;

/// <summary>
/// 场地业务语义图层：上料站、格口、充电位。
/// </summary>
/// <remarks>
/// <para>
/// 与 <see cref="SkiaGridRenderer"/>(静态网格) 和 <see cref="SkiaOverlayRenderer"/>(规划路径/目的地)
/// 分工：本渲染器只画「场地本来就有的东西」——站点在哪、哪条是通道。
/// 它不读机器人快照，也不读规划结果，因此站点图层可以独立于调度状态刷新。
/// </para>
/// <para>
/// **为什么不画成模板里那种固定坐标的示意图**：模板的 SVG 是 1200×520 的手绘图，
/// 站点位置写死在像素坐标里。真实场地是 30×30 栅格，一旦换图，示意图就与数据脱节。
/// 这里所有元素都从 <see cref="StationMap"/> 与 <see cref="ZoneMap"/> 反推屏幕坐标，
/// 换地图、加站点都不需要改代码。
/// </para>
/// <para>
/// 站点状态（空闲/占用）由调度器决定，本类只接收一个查询委托，不持有任务状态。
/// </para>
/// </remarks>
internal sealed class SkiaSiteRenderer : IDisposable
{
    private readonly SKPaint _laneFillPaint;
    private readonly SKPaint _laneStrokePaint;
    private readonly SKPaint _zoneFillPaint;
    private readonly SKPaint _zoneFillSecondaryPaint;
    private readonly SKPaint _zoneFillTertiaryPaint;
    private readonly SKPaint _chuteIdleFillPaint;
    private readonly SKPaint _chuteIdleStrokePaint;
    private readonly SKPaint _pickupFramePaint;
    private readonly SKPaint _pickupFillPaint;
    private readonly SKPaint _chargingFillPaint;
    private readonly SKPaint _chargingStrokePaint;
    private readonly SKPaint _chargingIconPaint;

    private bool _disposed;

    public SkiaSiteRenderer()
    {
        _laneFillPaint = FillPaint(SkiaPalette.Of(UiTheme.LaneFill));
        _laneStrokePaint = StrokePaint(SkiaPalette.Of(UiTheme.LaneLine), 1.2f);
        _zoneFillPaint = FillPaint(SkiaPalette.Of(UiTheme.ZoneFill));
        _zoneFillSecondaryPaint = FillPaint(SkiaPalette.Of(UiTheme.ZoneFillSecondary));
        _zoneFillTertiaryPaint = FillPaint(SkiaPalette.Of(UiTheme.ZoneFillTertiary));
        _chuteIdleFillPaint = FillPaint(SkiaPalette.Of(UiTheme.ChuteIdleFill));
        _chuteIdleStrokePaint = StrokePaint(SkiaPalette.Of(UiTheme.ChuteIdleLine), 1.2f);
        _pickupFramePaint = FillPaint(SkiaPalette.Of(UiTheme.PickupFrame));
        _pickupFillPaint = FillPaint(SkiaPalette.Of(UiTheme.PickupFill));

        _chargingFillPaint = FillPaint(SkiaPalette.Of(UiTheme.StandbyFill));
        _chargingStrokePaint = StrokePaint(SkiaPalette.Of(UiTheme.StandbyLine), 1.2f);
        _chargingIconPaint = FillPaint(SkiaPalette.Of(UiTheme.StateWarn));

    }

    /// <summary>画作业通道与业务区域底色。必须在网格之前调用。</summary>
    /// <remarks>
    /// 这两层只在深色场地上铺出“可能通行的工作面”，格坐标仍由随后绘制的网格表达。
    /// 数据来自场地定义，不在渲染器里写死业务坐标。
    /// </remarks>
    public void DrawBackdrop(
        SKCanvas canvas,
        GridMap map,
        ViewTransform view,
        IReadOnlyList<ZoneRect> lanes,
        ZoneMap zones)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(lanes);
        ArgumentNullException.ThrowIfNull(zones);

        DrawLaneBackgrounds(canvas, map, view, lanes);
        DrawZoneBackgrounds(canvas, map, view, zones);
    }

    /// <summary>画作业通道边线与站点。应在网格之后、机器人之前调用。</summary>
    /// <param name="lanes">主通道矩形。场地没有配通道定义时传空序列。</param>
    public void Draw(
        SKCanvas canvas,
        GridMap map,
        ViewTransform view,
        StationMap stations,
        ZoneMap zones,
        IReadOnlyList<ZoneRect> lanes)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(stations);
        ArgumentNullException.ThrowIfNull(zones);
        ArgumentNullException.ThrowIfNull(lanes);

        float cellPixels = (float)(map.CellSizeMeters * view.MetersToPixelsScale);

        // 缩得太小时站点标记不足 2px，画出来只会成为噪点。
        bool drawStationMarks = cellPixels >= 14f;

        DrawLaneStrokes(canvas, map, view, lanes);
        DrawStations(canvas, map, view, stations, drawStationMarks);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _laneFillPaint.Dispose();
        _laneStrokePaint.Dispose();
        _zoneFillPaint.Dispose();
        _zoneFillSecondaryPaint.Dispose();
        _zoneFillTertiaryPaint.Dispose();
        _chuteIdleFillPaint.Dispose();
        _chuteIdleStrokePaint.Dispose();
        _pickupFramePaint.Dispose();
        _pickupFillPaint.Dispose();
        _chargingFillPaint.Dispose();
        _chargingStrokePaint.Dispose();
        _chargingIconPaint.Dispose();

        _disposed = true;
    }

    private void DrawLaneBackgrounds(
        SKCanvas canvas,
        GridMap map,
        ViewTransform view,
        IReadOnlyList<ZoneRect> lanes)
    {
        foreach (ZoneRect lane in lanes)
        {
            SKRect rect = GetCellSpanRect(map, view, lane.Expand());
            if (rect.Width >= 2f && rect.Height >= 2f)
            {
                canvas.DrawRect(rect, _laneFillPaint);
            }
        }
    }

    private void DrawLaneStrokes(
        SKCanvas canvas,
        GridMap map,
        ViewTransform view,
        IReadOnlyList<ZoneRect> lanes)
    {
        foreach (ZoneRect lane in lanes)
        {
            SKRect rect = GetCellSpanRect(map, view, lane.Expand());
            if (rect.Width >= 2f && rect.Height >= 2f)
            {
                canvas.DrawRect(rect, _laneStrokePaint);
            }
        }
    }

    private void DrawZoneBackgrounds(SKCanvas canvas, GridMap map, ViewTransform view, ZoneMap zones)
    {
        int colorIndex = 0;
        foreach (Zone zone in zones.Zones.OrderBy(zone => zone.Id, StringComparer.Ordinal))
        {
            SKPaint fill = (colorIndex % 3) switch
            {
                1 => _zoneFillSecondaryPaint,
                2 => _zoneFillTertiaryPaint,
                _ => _zoneFillPaint,
            };

            foreach (GridPosition cell in zone.Cells)
            {
                SKRect rect = GetCellRect(map, view, cell);
                if (rect.Width >= 1f && rect.Height >= 1f)
                {
                    canvas.DrawRect(rect, fill);
                }
            }

            colorIndex++;
        }
    }

    private void DrawStations(
        SKCanvas canvas,
        GridMap map,
        ViewTransform view,
        StationMap stations,
        bool drawStationMarks)
    {
        foreach (Station station in stations.Stations)
        {
            SKRect cellRect = GetCellRect(map, view, station.Cell);
            if (cellRect.Width < 2f || cellRect.Height < 2f)
            {
                continue;
            }

            switch (station.Kind)
            {
                case StationKind.Drop:
                    DrawChute(canvas, cellRect);
                    break;

                case StationKind.Pickup:
                    DrawPickup(canvas, cellRect);
                    break;

                case StationKind.Charging:
                case StationKind.Parking:
                    DrawBox(canvas, cellRect, 0.92f, 0.92f,
                        _chargingFillPaint, _chargingStrokePaint);
                    if (drawStationMarks && station.Kind == StationKind.Charging)
                    {
                        DrawChargingMark(canvas, cellRect);
                    }

                    break;

                default:
                    DrawStationCell(
                        canvas,
                        cellRect,
                        _chuteIdleFillPaint);
                    break;
            }
        }
    }

    private void DrawPickup(
        SKCanvas canvas,
        SKRect cellRect)
    {
        const float inset = 0.8f;
        var frame = new SKRect(
            cellRect.Left + inset,
            cellRect.Top + inset,
            cellRect.Right - inset,
            cellRect.Bottom - inset);
        canvas.DrawRect(frame, _pickupFramePaint);

        float horizontalInset = Math.Max(frame.Width * 0.17f, 1f);
        float verticalInset = Math.Max(frame.Height * 0.09f, 1f);
        var core = new SKRect(
            frame.Left + horizontalInset,
            frame.Top + verticalInset,
            frame.Right - horizontalInset,
            frame.Bottom - verticalInset);
        canvas.DrawRect(core, _pickupFillPaint);
    }

    private void DrawChute(
        SKCanvas canvas,
        SKRect cellRect)
    {
        DrawStationCell(canvas, cellRect, _chuteIdleFillPaint);
    }

    private void DrawChargingMark(SKCanvas canvas, SKRect cellRect)
    {
        float size = Math.Clamp(cellRect.Width * 0.32f, 3f, 9f);
        float cx = cellRect.MidX;
        float cy = cellRect.MidY;

        using var lightning = new SKPathBuilder();
        lightning.MoveTo(cx + (size * 0.08f), cy - size);
        lightning.LineTo(cx - (size * 0.55f), cy + (size * 0.08f));
        lightning.LineTo(cx - (size * 0.05f), cy + (size * 0.08f));
        lightning.LineTo(cx - (size * 0.22f), cy + size);
        lightning.LineTo(cx + (size * 0.52f), cy - (size * 0.16f));
        lightning.LineTo(cx + (size * 0.02f), cy - (size * 0.16f));
        lightning.Close();
        using SKPath path = lightning.Detach();
        canvas.DrawPath(path, _chargingIconPaint);
    }

    private void DrawStationCell(
        SKCanvas canvas,
        SKRect cellRect,
        SKPaint fill)
    {
        const float inset = 0.8f;
        var cellFill = new SKRect(
            cellRect.Left + inset,
            cellRect.Top + inset,
            cellRect.Right - inset,
            cellRect.Bottom - inset);
        canvas.DrawRect(cellFill, fill);
    }

    private static void DrawBox(
        SKCanvas canvas,
        SKRect cellRect,
        float widthScale,
        float heightScale,
        SKPaint fill,
        SKPaint stroke)
    {
        float width = cellRect.Width * widthScale;
        float height = cellRect.Height * heightScale;
        float left = cellRect.MidX - (width / 2f);
        float top = cellRect.MidY - (height / 2f);

        var box = new SKRect(left, top, left + width, top + height);
        canvas.DrawRoundRect(box, 2f, 2f, fill);
        canvas.DrawRoundRect(box, 2f, 2f, stroke);
    }

    /// <summary>把一组格子包成一个屏幕矩形。用于区域与通道。</summary>
    private static SKRect GetCellSpanRect(GridMap map, ViewTransform view, IEnumerable<GridPosition> cells)
    {
        int minRow = int.MaxValue;
        int maxRow = int.MinValue;
        int minColumn = int.MaxValue;
        int maxColumn = int.MinValue;

        foreach (GridPosition cell in cells)
        {
            minRow = Math.Min(minRow, cell.Row);
            maxRow = Math.Max(maxRow, cell.Row);
            minColumn = Math.Min(minColumn, cell.Column);
            maxColumn = Math.Max(maxColumn, cell.Column);
        }

        if (minRow > maxRow)
        {
            return SKRect.Empty;
        }

        double left = view.WorldXToScreenX(minColumn * map.CellSizeMeters);
        double right = view.WorldXToScreenX((maxColumn + 1) * map.CellSizeMeters);
        double top = view.WorldYToScreenY(minRow * map.CellSizeMeters);
        double bottom = view.WorldYToScreenY((maxRow + 1) * map.CellSizeMeters);

        return new SKRect((float)left, (float)top, (float)right, (float)bottom);
    }

    private static SKRect GetCellRect(GridMap map, ViewTransform view, GridPosition cell)
    {
        double left = view.WorldXToScreenX(cell.Column * map.CellSizeMeters);
        double right = view.WorldXToScreenX((cell.Column + 1) * map.CellSizeMeters);
        double top = view.WorldYToScreenY(cell.Row * map.CellSizeMeters);
        double bottom = view.WorldYToScreenY((cell.Row + 1) * map.CellSizeMeters);

        return new SKRect((float)left, (float)top, (float)right, (float)bottom);
    }

    private static SKPaint FillPaint(SKColor color) => new()
    {
        Color = color,
        Style = SKPaintStyle.Fill,
        IsAntialias = true,
    };

    private static SKPaint StrokePaint(SKColor color, float width) => new()
    {
        Color = color,
        Style = SKPaintStyle.Stroke,
        StrokeWidth = width,
        IsAntialias = true,
    };

}
