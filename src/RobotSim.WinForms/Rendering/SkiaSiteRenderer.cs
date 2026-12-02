using RobotSim.Core.Map;
using RobotSim.Core.Sites;
using RobotSim.Core.Viewport;
using RobotSim.WinForms.Controls;
using SkiaSharp;

namespace RobotSim.WinForms.Rendering;

/// <summary>
/// 场地业务语义图层：区域虚线框、通道底纹、上料站、格口、充电位。
/// </summary>
/// <remarks>
/// <para>
/// 与 <see cref="SkiaGridRenderer"/>(静态网格) 和 <see cref="SkiaOverlayRenderer"/>(规划路径/目的地)
/// 分工：本渲染器只画「场地本来就有的东西」——站点在哪、哪片是上料区、哪条是通道。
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
    /// <summary>站点方块相对格边长的比例。比机器人机身略小，机器人站在站点上时仍能看到站点边缘。</summary>
    private const float StationBoxScale = 0.78f;

    /// <summary>格口方块的横向比例（格口是扁的，与模板的 46×32 观感接近）。</summary>
    private const float ChuteWidthScale = 0.80f;

    private const float ChuteHeightScale = 0.62f;

    /// <summary>站点编号字号，以格边长为单位换算，缩放时随之变化但有上下限。</summary>
    /// <remarks>
    /// 上限不能压得太低：地图区在 1440 宽窗口、右侧面板占 316 后只剩约 900px，
    /// 30 格摊下来每格不到 30px，编号若上限只有 13px 就看不清是 P1 还是 P2。
    /// </remarks>
    private const float LabelFontSizeMinPixels = 8f;
    private const float LabelFontSizeMaxPixels = 18f;

    private readonly SKPaint _zoneFillPaint;
    private readonly SKPaint _zoneStrokePaint;
    private readonly SKPaint _standbyFillPaint;
    private readonly SKPaint _standbyStrokePaint;
    private readonly SKPaint _laneFillPaint;
    private readonly SKPaint _laneStrokePaint;
    private readonly SKPaint _laneGuidePaint;
    private readonly SKPaint _stationFillPaint;
    private readonly SKPaint _stationStrokePaint;
    private readonly SKPaint _chuteIdleFillPaint;
    private readonly SKPaint _chuteIdleStrokePaint;
    private readonly SKPaint _chuteBusyFillPaint;
    private readonly SKPaint _chuteBusyStrokePaint;
    private readonly SKPaint _chargingFillPaint;
    private readonly SKPaint _chargingStrokePaint;
    private readonly SKPaint _chargingIconPaint;
    private readonly SKPaint _zoneLabelPaint;
    private readonly SKPaint _stationLabelPaint;
    private readonly SKPaint _chuteLabelPaint;
    private readonly SKPaint _chuteLabelInvertedPaint;

    private readonly SKFont _zoneFont;
    private readonly SKFont _stationFont;
    private readonly SKFont _chuteFont;

    private bool _disposed;

    public SkiaSiteRenderer()
    {
        _zoneFillPaint = FillPaint(SkiaPalette.Of(UiTheme.ZoneFill));
        _zoneStrokePaint = DashedStrokePaint(SkiaPalette.Of(UiTheme.ZoneLine), 1.0f, 4f, 3f);
        _standbyFillPaint = FillPaint(SkiaPalette.Of(UiTheme.StandbyFill));
        _standbyStrokePaint = DashedStrokePaint(SkiaPalette.Of(UiTheme.StandbyLine), 1.0f, 4f, 3f);
        _laneFillPaint = FillPaint(SkiaPalette.Of(UiTheme.MapLane));
        _laneStrokePaint = StrokePaint(SkiaPalette.Of(UiTheme.MapLaneLine), 1.0f);
        _laneGuidePaint = DashedStrokePaint(SkiaPalette.Of(UiTheme.MapLaneLine), 1.2f, 7f, 5f);

        _stationFillPaint = FillPaint(SKColors.White);
        _stationStrokePaint = StrokePaint(SkiaPalette.Of(UiTheme.AccentLine), 1.2f);

        _chuteIdleFillPaint = FillPaint(SkiaPalette.Of(UiTheme.ChuteIdleFill));
        _chuteIdleStrokePaint = StrokePaint(SkiaPalette.Of(UiTheme.ChuteIdleLine), 1.2f);
        _chuteBusyFillPaint = FillPaint(SkiaPalette.Of(UiTheme.Accent));
        _chuteBusyStrokePaint = StrokePaint(SkiaPalette.Of(UiTheme.Accent), 1.2f);

        _chargingFillPaint = FillPaint(SkiaPalette.Of(UiTheme.StandbyFill));
        _chargingStrokePaint = StrokePaint(SkiaPalette.Of(UiTheme.StandbyLine), 1.2f);
        _chargingIconPaint = FillPaint(SkiaPalette.Of(UiTheme.StateWarn));

        _zoneLabelPaint = FillPaint(SkiaPalette.Of(UiTheme.TextMuted));
        _stationLabelPaint = FillPaint(SkiaPalette.Of(UiTheme.TextPrimary));
        _chuteLabelPaint = FillPaint(SkiaPalette.Of(UiTheme.StateMoving));
        _chuteLabelInvertedPaint = FillPaint(SKColors.White);

        _zoneFont = new SKFont(SKTypeface.FromFamilyName("Microsoft YaHei UI", SKFontStyle.Bold), 10f);
        _stationFont = new SKFont(SKTypeface.FromFamilyName("Microsoft YaHei UI", SKFontStyle.Bold), 9f);
        _chuteFont = new SKFont(SKTypeface.FromFamilyName("Consolas", SKFontStyle.Bold), 10f);
    }

    /// <summary>
    /// 画场地语义图层。应在网格之后、机器人之前调用。
    /// </summary>
    /// <param name="lanes">
    /// 通道矩形（世界坐标下的格范围）。场地没有配通道定义时传空序列。
    /// </param>
    /// <param name="isChuteBusy">
    /// 查询某格口是否正被占用（有车在倾倒或排队）。为 null 时所有格口按空闲画。
    /// </param>
    public void Draw(
        SKCanvas canvas,
        GridMap map,
        ViewTransform view,
        StationMap stations,
        ZoneMap zones,
        IReadOnlyList<ZoneRect> lanes,
        Func<GridPosition, bool>? isChuteBusy)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(stations);
        ArgumentNullException.ThrowIfNull(zones);

        float cellPixels = (float)(map.CellSizeMeters * view.MetersToPixelsScale);

        // 缩得太小时站点方块不足 2px，画出来只是噪点，且标签会糊成一片。
        bool drawLabels = cellPixels >= 14f;

        // 绘制顺序：区域底色 → 通道 → 区域虚线框 → 站点 → 区域名。
        // 区域名必须排在站点之后：上料区只有 3 格宽（约 90px），名字比框还宽，
        // 而框内就站着上料站点方块。名字先画就必然被站点方块盖掉一半，
        // 表现就是“区域框在，但字被挡住”。
        DrawZoneBackgrounds(canvas, map, view, zones);
        DrawLanes(canvas, map, view, lanes, cellPixels);
        DrawZoneStrokes(canvas, map, view, zones);
        DrawStations(canvas, map, view, stations, cellPixels, drawLabels, isChuteBusy);

        if (drawLabels)
        {
            DrawZoneLabels(canvas, map, view, zones, cellPixels);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _zoneFillPaint.Dispose();
        _zoneStrokePaint.Dispose();
        _standbyFillPaint.Dispose();
        _standbyStrokePaint.Dispose();
        _laneFillPaint.Dispose();
        _laneStrokePaint.Dispose();
        _laneGuidePaint.Dispose();
        _stationFillPaint.Dispose();
        _stationStrokePaint.Dispose();
        _chuteIdleFillPaint.Dispose();
        _chuteIdleStrokePaint.Dispose();
        _chuteBusyFillPaint.Dispose();
        _chuteBusyStrokePaint.Dispose();
        _chargingFillPaint.Dispose();
        _chargingStrokePaint.Dispose();
        _chargingIconPaint.Dispose();
        _zoneLabelPaint.Dispose();
        _stationLabelPaint.Dispose();
        _chuteLabelPaint.Dispose();
        _chuteLabelInvertedPaint.Dispose();
        _zoneFont.Dispose();
        _stationFont.Dispose();
        _chuteFont.Dispose();

        _disposed = true;
    }

    private void DrawZoneBackgrounds(SKCanvas canvas, GridMap map, ViewTransform view, ZoneMap zones)
    {
        foreach (Zone zone in zones.Zones)
        {
            SKRect rect = GetCellSpanRect(map, view, zone.Cells);
            if (rect.Width < 3f || rect.Height < 3f)
            {
                continue;
            }

            canvas.DrawRoundRect(rect, 4f, 4f, _zoneFillPaint);
        }
    }

    private void DrawZoneStrokes(SKCanvas canvas, GridMap map, ViewTransform view, ZoneMap zones)
    {
        foreach (Zone zone in zones.Zones)
        {
            SKRect rect = GetCellSpanRect(map, view, zone.Cells);
            if (rect.Width < 3f || rect.Height < 3f)
            {
                continue;
            }

            canvas.DrawRoundRect(rect, 4f, 4f, _zoneStrokePaint);
        }
    }

    /// <summary>
    /// 画区域名。**必须在站点之后调用**，否则会被框内的站点方块盖住。
    /// </summary>
    /// <remarks>
    /// 贴左上角内侧画，并且用不透明底衬一小块背景，
    /// 这样即使压在站点方块或网格线上也能读清。
    /// 底衬尺寸按实测文字宽算，不写死——区域名长度会变（「上料区」与「上料区 · 人工上料」差一倍）。
    /// </remarks>
    private void DrawZoneLabels(
        SKCanvas canvas,
        GridMap map,
        ViewTransform view,
        ZoneMap zones,
        float cellPixels)
    {
        float textSize = Math.Clamp(cellPixels * 0.40f, LabelFontSizeMinPixels, LabelFontSizeMaxPixels);
        using var font = new SKFont(_zoneFont.Typeface, textSize);

        foreach (Zone zone in zones.Zones)
        {
            if (string.IsNullOrWhiteSpace(zone.Name))
            {
                continue;
            }

            SKRect rect = GetCellSpanRect(map, view, zone.Cells);
            if (rect.Width < 3f || rect.Height < 3f)
            {
                continue;
            }

            float textWidth = font.MeasureText(zone.Name);

            // 区域框宽不足时把名字转 90° 竖排贴在框内左侧：
            // 上料区只有 3 格宽，横排名字必然溢出框外、压到相邻格上。
            bool vertical = textWidth > rect.Width - 6f;

            if (vertical)
            {
                canvas.Save();
                canvas.Translate(rect.Left + textSize + 2f, rect.Top + 4f);
                canvas.RotateDegrees(90f);
                DrawZoneLabelBacking(canvas, zone.Name, font, textSize, 0f, 0f);
                canvas.Restore();
                continue;
            }

            DrawZoneLabelBacking(canvas, zone.Name, font, textSize, rect.Left + 5f, rect.Top + textSize + 3f);
        }
    }

    /// <summary>区域名与它的底衬。底衬用半透明白，盖住底下的网格与站点边线。</summary>
    private void DrawZoneLabelBacking(
        SKCanvas canvas,
        string text,
        SKFont font,
        float textSize,
        float x,
        float y)
    {
        float textWidth = font.MeasureText(text);
        var backing = new SKRect(x - 2f, y - textSize, x + textWidth + 3f, y + textSize * 0.32f);

        using var backingPaint = new SKPaint
        {
            Color = new SKColor(255, 255, 255, 210),
            Style = SKPaintStyle.Fill,
            IsAntialias = true,
        };

        canvas.DrawRoundRect(backing, 2f, 2f, backingPaint);
        canvas.DrawText(text, x, y, SKTextAlign.Left, font, _zoneLabelPaint);
    }

    private void DrawLanes(
        SKCanvas canvas,
        GridMap map,
        ViewTransform view,
        IReadOnlyList<ZoneRect> lanes,
        float cellPixels)
    {
        foreach (ZoneRect lane in lanes)
        {
            SKRect rect = GetCellSpanRect(map, view, lane.Expand());
            if (rect.Width < 3f || rect.Height < 3f)
            {
                continue;
            }

            canvas.DrawRoundRect(rect, 3f, 3f, _laneFillPaint);
            canvas.DrawRoundRect(rect, 3f, 3f, _laneStrokePaint);

            if (cellPixels < 10f)
            {
                continue;
            }

            DrawLaneDirection(canvas, rect);
        }
    }

    /// <summary>在主通道中央画中性虚线，表达这里是可通行地面，不虚构单向通行规则。</summary>
    private void DrawLaneDirection(SKCanvas canvas, SKRect rect)
    {
        if (rect.Width >= rect.Height)
        {
            float centerY = rect.MidY;
            canvas.DrawLine(rect.Left + 8f, centerY, rect.Right - 8f, centerY, _laneGuidePaint);
            return;
        }

        float centerX = rect.MidX;
        canvas.DrawLine(centerX, rect.Top + 8f, centerX, rect.Bottom - 8f, _laneGuidePaint);
    }

    private void DrawStations(
        SKCanvas canvas,
        GridMap map,
        ViewTransform view,
        StationMap stations,
        float cellPixels,
        bool drawLabels,
        Func<GridPosition, bool>? isChuteBusy)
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
                    DrawChute(canvas, cellRect, station, cellPixels, drawLabels, isChuteBusy);
                    break;

                case StationKind.Charging:
                case StationKind.Parking:
                    DrawBox(canvas, cellRect, StationBoxScale, StationBoxScale,
                        _chargingFillPaint, _chargingStrokePaint);
                    if (drawLabels && station.Kind == StationKind.Charging)
                    {
                        DrawChargingMark(canvas, cellRect, station, cellPixels);
                    }

                    break;

                default:
                    DrawBox(canvas, cellRect, StationBoxScale, StationBoxScale,
                        _stationFillPaint, _stationStrokePaint);
                    DrawPickupMark(canvas, cellRect);
                    break;
            }

            if (drawLabels && station.Kind is StationKind.Pickup or StationKind.Drop)
            {
                DrawStationLabel(canvas, cellRect, station, cellPixels);
            }
        }
    }

    private void DrawChute(
        SKCanvas canvas,
        SKRect cellRect,
        Station station,
        float cellPixels,
        bool drawLabels,
        Func<GridPosition, bool>? isChuteBusy)
    {
        bool busy = isChuteBusy?.Invoke(station.Cell) ?? false;

        DrawBox(
            canvas,
            cellRect,
            ChuteWidthScale,
            ChuteHeightScale,
            busy ? _chuteBusyFillPaint : _chuteIdleFillPaint,
            busy ? _chuteBusyStrokePaint : _chuteIdleStrokePaint);

        if (!drawLabels)
        {
            return;
        }

        // 格口编号画在方块正中：格口是「目的地」，编号要能一眼对上任务表里的 Dj。
        float textSize = Math.Clamp(cellPixels * 0.38f, LabelFontSizeMinPixels, LabelFontSizeMaxPixels);
        using var font = new SKFont(_chuteFont.Typeface, textSize);
        SKFontMetrics metrics = font.Metrics;

        float centerX = cellRect.MidX;
        float centerY = cellRect.MidY - (metrics.Ascent + metrics.Descent) / 2f;

        canvas.DrawText(
            station.Id,
            centerX,
            centerY,
            SKTextAlign.Center,
            font,
            busy ? _chuteLabelInvertedPaint : _chuteLabelPaint);
    }

    private void DrawPickupMark(SKCanvas canvas, SKRect cellRect)
    {
        float width = cellRect.Width * 0.42f;
        float height = cellRect.Height * 0.24f;
        var pallet = new SKRect(
            cellRect.MidX - (width / 2f),
            cellRect.MidY - (height / 2f),
            cellRect.MidX + (width / 2f),
            cellRect.MidY + (height / 2f));

        canvas.DrawRoundRect(pallet, 1.5f, 1.5f, _stationStrokePaint);
        canvas.DrawLine(pallet.Left + 2f, pallet.MidY, pallet.Right - 2f, pallet.MidY, _stationStrokePaint);
    }

    private void DrawChargingMark(SKCanvas canvas, SKRect cellRect, Station station, float cellPixels)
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

        if (cellPixels < 18f)
        {
            return;
        }

        float textSize = Math.Clamp(cellPixels * 0.24f, LabelFontSizeMinPixels, LabelFontSizeMaxPixels);
        using var font = new SKFont(_stationFont.Typeface, textSize);
        canvas.DrawText(
            station.Id,
            cellRect.MidX,
            cellRect.Bottom - 1f,
            SKTextAlign.Center,
            font,
            _stationLabelPaint);
    }

    private void DrawStationLabel(SKCanvas canvas, SKRect cellRect, Station station, float cellPixels)
    {
        // 上料站编号画在方块下方，避免与站在站上的机器人编号重叠。
        if (station.Kind != StationKind.Pickup)
        {
            return;
        }

        float textSize = Math.Clamp(cellPixels * 0.34f, LabelFontSizeMinPixels, LabelFontSizeMaxPixels);
        using var font = new SKFont(_stationFont.Typeface, textSize);
        SKFontMetrics metrics = font.Metrics;

        float x = cellRect.MidX;
        float y = cellRect.Bottom - 2f - metrics.Descent;

        canvas.DrawText(station.Id, x, y, SKTextAlign.Center, font, _stationLabelPaint);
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

    private static SKPaint DashedStrokePaint(SKColor color, float width, float dash, float gap) => new()
    {
        Color = color,
        Style = SKPaintStyle.Stroke,
        StrokeWidth = width,
        IsAntialias = true,
        PathEffect = SKPathEffect.CreateDash(new[] { dash, gap }, 0f),
    };
}
