using RobotSim.Core.Map;
using RobotSim.Core.Viewport;

namespace RobotSim.Core.Tests;

/// <summary>ViewTransform 的交付/缩放/平移与坐标往返测试（对应设计方案 3.5 节）。</summary>
public sealed class ViewTransformTests
{
    private const double Tolerance = 1e-9;

    /// <summary>构造一个 16.5m × 16.5m 内容、1000×600 视口、无边距的已适配视口。</summary>
    private static ViewTransform CreateFittedView()
    {
        var view = new ViewTransform();
        view.FitToView(16.5, 16.5, 1000, 600, 0.0);
        return view;
    }

    [Fact]
    public void FitToView_ChoosesTheMoreConstrainingAxis()
    {
        ViewTransform view = CreateFittedView();

        // min(1000/16.5, 600/16.5) = 600/16.5 —— 高度是限制方向。
        Assert.Equal(600.0 / 16.5, view.MetersToPixelsScale, Tolerance);
        Assert.Equal(1.0, view.Zoom, Tolerance);
    }

    [Fact]
    public void FitToView_CentersContentWithinViewport()
    {
        ViewTransform view = CreateFittedView();

        // 内容宽度方向有富余：左右各留 (1000 - 16.5*scale)/2 像素。
        ScreenPoint topLeft = view.WorldToScreen(new WorldPosition(0, 0));
        ScreenPoint bottomRight = view.WorldToScreen(new WorldPosition(16.5, 16.5));

        Assert.Equal(0.0, topLeft.Y, Tolerance);
        Assert.Equal(600.0, bottomRight.Y, Tolerance);
        Assert.Equal(200.0, topLeft.X, Tolerance);
        Assert.Equal(800.0, bottomRight.X, Tolerance);

        // 世界中心应正好落在视口中心。
        ScreenPoint center = view.WorldToScreen(new WorldPosition(8.25, 8.25));
        Assert.Equal(500.0, center.X, Tolerance);
        Assert.Equal(300.0, center.Y, Tolerance);
    }

    [Fact]
    public void FitBoundsToView_CentersRequestedWorldRectangle()
    {
        var view = new ViewTransform();
        var bounds = new WorldBounds(2.0, 3.0, 14.0, 9.0);

        view.FitBoundsToView(bounds, 600, 300, 0.0);

        ScreenPoint topLeft = view.WorldToScreen(new WorldPosition(2.0, 3.0));
        ScreenPoint bottomRight = view.WorldToScreen(new WorldPosition(14.0, 9.0));
        Assert.Equal(0.0, topLeft.X, Tolerance);
        Assert.Equal(0.0, topLeft.Y, Tolerance);
        Assert.Equal(600.0, bottomRight.X, Tolerance);
        Assert.Equal(300.0, bottomRight.Y, Tolerance);
    }

    [Fact]
    public void WorldToScreen_And_ScreenToWorld_AreInverse()
    {
        ViewTransform view = CreateFittedView();

        var world = new WorldPosition(3.75, 11.2);
        WorldPosition roundTripped = view.ScreenToWorld(view.WorldToScreen(world));

        Assert.Equal(world.XMeters, roundTripped.XMeters, Tolerance);
        Assert.Equal(world.YMeters, roundTripped.YMeters, Tolerance);
    }

    [Fact]
    public void ZoomAt_KeepsTheAnchorWorldPointUnderTheSameScreenPixel()
    {
        ViewTransform view = CreateFittedView();
        var anchor = new ScreenPoint(320.0, 210.0);
        WorldPosition anchorWorld = view.ScreenToWorld(anchor);

        view.ZoomAt(anchor, 2.5);
        ScreenPoint afterZoom = view.WorldToScreen(anchorWorld);
        Assert.Equal(anchor.X, afterZoom.X, 6);
        Assert.Equal(anchor.Y, afterZoom.Y, 6);

        // 缩小方向同样应保持锚点不动。
        view.ZoomAt(anchor, 0.4);
        ScreenPoint afterShrink = view.WorldToScreen(anchorWorld);
        Assert.Equal(anchor.X, afterShrink.X, 6);
        Assert.Equal(anchor.Y, afterShrink.Y, 6);
    }

    [Fact]
    public void ZoomAt_ClampsToConfiguredLimits()
    {
        ViewTransform view = CreateFittedView();

        view.ZoomAt(new ScreenPoint(500, 300), 1e6);
        Assert.Equal(ViewTransform.MaximumZoom, view.Zoom, Tolerance);

        view.ZoomAt(new ScreenPoint(500, 300), 1e-9);
        Assert.Equal(ViewTransform.MinimumZoom, view.Zoom, Tolerance);
    }

    [Fact]
    public void ZoomAt_RejectsNonPositiveFactor()
    {
        ViewTransform view = CreateFittedView();

        Assert.Throws<ArgumentOutOfRangeException>(() => view.ZoomAt(new ScreenPoint(1, 1), 0.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => view.ZoomAt(new ScreenPoint(1, 1), -1.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => view.ZoomAt(new ScreenPoint(1, 1), double.PositiveInfinity));
    }

    [Fact]
    public void Pan_ShiftsWorldByWholePixelDelta()
    {
        ViewTransform view = CreateFittedView();
        ScreenPoint before = view.WorldToScreen(new WorldPosition(0, 0));

        view.Pan(12.5, -7.25);
        ScreenPoint after = view.WorldToScreen(new WorldPosition(0, 0));

        Assert.Equal(before.X + 12.5, after.X, 6);
        Assert.Equal(before.Y - 7.25, after.Y, 6);
    }

    [Fact]
    public void GetVisibleWorldBounds_CoversTheWholeViewport()
    {
        ViewTransform view = CreateFittedView();

        WorldBounds bounds = view.GetVisibleWorldBounds(1000, 600);

        Assert.Equal(0.0, bounds.TopMeters, Tolerance);
        Assert.Equal(16.5, bounds.BottomMeters, Tolerance);
        // 视口比内容宽 -> 左右能看到地图以外的世界坐标。
        Assert.True(bounds.LeftMeters < 0.0);
        Assert.True(bounds.RightMeters > 16.5);
    }

    [Fact]
    public void FitToView_RejectsInvalidArguments()
    {
        var view = new ViewTransform();

        Assert.Throws<ArgumentOutOfRangeException>(() => view.FitToView(0, 10, 100, 100, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => view.FitToView(10, 0, 100, 100, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => view.FitToView(10, 10, 0, 100, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => view.FitToView(10, 10, 100, 0, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => view.FitToView(10, 10, 100, 100, -1));
    }

    [Fact]
    public void ScreenToCell_UsesGridMapForTheFinalStep()
    {
        // 视口 -> 世界 -> 网格 的整链验证：屏幕中心应命中地图中心格 (14,14)+(15,15) 之间，
        // 这里选取明确落在 (14,14) 内的屏幕点。
        GridMap map = new(GridMapDefaults.Rows, GridMapDefaults.Columns, GridMapDefaults.CellSizeMeters);
        ViewTransform view = CreateFittedView();

        WorldPosition cellCenter = map.GetCellCenter(new GridPosition(14, 14));
        ScreenPoint screen = view.WorldToScreen(cellCenter);

        Assert.True(map.TryGetCell(view.ScreenToWorld(screen), out GridPosition cell));
        Assert.Equal(new GridPosition(14, 14), cell);
    }
}
