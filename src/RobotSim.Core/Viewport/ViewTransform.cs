using RobotSim.Core.Map;

namespace RobotSim.Core.Viewport;

/// <summary>
/// 视口变换。唯一负责世界坐标（米）与控件客户区坐标（像素）之间的换算，
/// 并持有缩放倍数与平移偏移，避免缩放/平移逻辑散落到各个控件里。
/// </summary>
/// <remarks>
/// 换算关系为：<c>screen = offset + world × pixelsPerMeter × zoom</c>。
/// 其中 <c>pixelsPerMeter</c> 是基准比例（由 <see cref="FitToView"/> 决定），
/// <c>zoom</c> 是用户缩放倍数。两者相乘得到实际比例，因此 0.55 米不会
/// 被当成 0.55 像素。
/// </remarks>
public sealed class ViewTransform
{
    /// <summary>缩放倍数下限。</summary>
    public const double MinimumZoom = 0.1;

    /// <summary>缩放倍数上限。</summary>
    public const double MaximumZoom = 20.0;

    private double _pixelsPerMeter = 1.0;
    private double _zoom = 1.0;
    private double _offsetXPixels;
    private double _offsetYPixels;

    /// <summary>当前缩放倍数，1.0 表示按基准比例显示。</summary>
    public double Zoom => _zoom;

    /// <summary>当前实际比例：每米对应的像素数。</summary>
    public double MetersToPixelsScale => _pixelsPerMeter * _zoom;

    /// <summary>世界坐标 X 分量换算为屏幕 X 像素。</summary>
    public double WorldXToScreenX(double xMeters) => _offsetXPixels + (xMeters * MetersToPixelsScale);

    /// <summary>世界坐标 Y 分量换算为屏幕 Y 像素。</summary>
    public double WorldYToScreenY(double yMeters) => _offsetYPixels + (yMeters * MetersToPixelsScale);

    /// <summary>世界坐标换算为屏幕坐标。</summary>
    public ScreenPoint WorldToScreen(WorldPosition world) =>
        new(WorldXToScreenX(world.XMeters), WorldYToScreenY(world.YMeters));

    /// <summary>屏幕坐标换算为世界坐标。</summary>
    public WorldPosition ScreenToWorld(ScreenPoint screen)
    {
        double scale = MetersToPixelsScale;
        return new WorldPosition(
            (screen.X - _offsetXPixels) / scale,
            (screen.Y - _offsetYPixels) / scale);
    }

    /// <summary>返回当前视口覆盖的世界坐标范围，用于绘制裁剪。</summary>
    public WorldBounds GetVisibleWorldBounds(int viewportWidthPixels, int viewportHeightPixels)
    {
        WorldPosition topLeft = ScreenToWorld(new ScreenPoint(0, 0));
        WorldPosition bottomRight = ScreenToWorld(new ScreenPoint(viewportWidthPixels, viewportHeightPixels));

        return new WorldBounds(
            topLeft.XMeters,
            topLeft.YMeters,
            bottomRight.XMeters,
            bottomRight.YMeters);
    }

    /// <summary>
    /// 围绕屏幕锚点缩放。缩放后锚点处的世界坐标仍落在同一个屏幕位置，
    /// 因此缩放时鼠标指向的格子不会漂移。
    /// </summary>
    public void ZoomAt(ScreenPoint anchor, double zoomFactor)
    {
        if (!(zoomFactor > 0.0) || double.IsInfinity(zoomFactor))
        {
            throw new ArgumentOutOfRangeException(nameof(zoomFactor), zoomFactor, "缩放因子必须是有限正数。");
        }

        WorldPosition anchorWorld = ScreenToWorld(anchor);
        double targetZoom = Math.Clamp(_zoom * zoomFactor, MinimumZoom, MaximumZoom);
        if (targetZoom.Equals(_zoom))
        {
            return;
        }

        _zoom = targetZoom;
        KeepWorldPointAtScreenPosition(anchorWorld, anchor);
    }

    /// <summary>按屏幕像素平移视口。</summary>
    public void Pan(double deltaXPixels, double deltaYPixels)
    {
        _offsetXPixels += deltaXPixels;
        _offsetYPixels += deltaYPixels;
    }

    /// <summary>
    /// 按内容物理尺寸与视口尺寸重置基准比例，使内容居中显示并留出边距，
    /// 同时把缩放倍数复位为 1.0。
    /// </summary>
    public void FitToView(
        double contentWidthMeters,
        double contentHeightMeters,
        int viewportWidthPixels,
        int viewportHeightPixels,
        double paddingPixels)
    {
        if (!(contentWidthMeters > 0.0) || double.IsInfinity(contentWidthMeters))
        {
            throw new ArgumentOutOfRangeException(nameof(contentWidthMeters), contentWidthMeters, "内容宽度必须是有限正数。");
        }

        if (!(contentHeightMeters > 0.0) || double.IsInfinity(contentHeightMeters))
        {
            throw new ArgumentOutOfRangeException(nameof(contentHeightMeters), contentHeightMeters, "内容高度必须是有限正数。");
        }

        if (viewportWidthPixels <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(viewportWidthPixels), viewportWidthPixels, "视口宽度必须是正整数。");
        }

        if (viewportHeightPixels <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(viewportHeightPixels), viewportHeightPixels, "视口高度必须是正整数。");
        }

        if (paddingPixels < 0.0 || double.IsNaN(paddingPixels))
        {
            throw new ArgumentOutOfRangeException(nameof(paddingPixels), paddingPixels, "边距必须是非负数。");
        }

        // 窗口极小时可用区域可能不为正，退化为 1 像素以保证比例始终为正、后续换算是可逆的。
        double usableWidth = Math.Max(viewportWidthPixels - (2.0 * paddingPixels), 1.0);
        double usableHeight = Math.Max(viewportHeightPixels - (2.0 * paddingPixels), 1.0);

        _pixelsPerMeter = Math.Min(usableWidth / contentWidthMeters, usableHeight / contentHeightMeters);
        _zoom = 1.0;
        _offsetXPixels = (viewportWidthPixels - (contentWidthMeters * MetersToPixelsScale)) / 2.0;
        _offsetYPixels = (viewportHeightPixels - (contentHeightMeters * MetersToPixelsScale)) / 2.0;
    }

    /// <summary>把指定世界坐标范围完整适配到视口并居中。</summary>
    public void FitBoundsToView(
        WorldBounds bounds,
        int viewportWidthPixels,
        int viewportHeightPixels,
        double paddingPixels)
    {
        double width = bounds.RightMeters - bounds.LeftMeters;
        double height = bounds.BottomMeters - bounds.TopMeters;
        FitToView(
            width,
            height,
            viewportWidthPixels,
            viewportHeightPixels,
            paddingPixels);
        Pan(
            -bounds.LeftMeters * MetersToPixelsScale,
            -bounds.TopMeters * MetersToPixelsScale);
    }

    private void KeepWorldPointAtScreenPosition(WorldPosition world, ScreenPoint screen)
    {
        double scale = MetersToPixelsScale;
        _offsetXPixels = screen.X - (world.XMeters * scale);
        _offsetYPixels = screen.Y - (world.YMeters * scale);
    }
}
