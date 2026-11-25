using System.Windows.Forms;
using RobotSim.Core.Map;
using RobotSim.Core.Pathfinding;
using RobotSim.Core.Simulation;
using RobotSim.Core.Viewport;
using RobotSim.WinForms.Rendering;
using SkiaSharp;
using SkiaSharp.Views.Desktop;

namespace RobotSim.WinForms.Controls;

/// <summary>
/// 网格地图画布（SkiaSharp 实现）。承载 Skia 绘制、滚轮缩放、中键/空格+左键平移，以及网格命中测试。
/// 只负责把输入翻译成视口变化并抛出事件，不实现任何仿真算法。
/// </summary>
/// <remarks>
/// 与 <see cref="GridCanvasControl"/> 的公开契约一致（事件名、<see cref="Map"/>、<see cref="Zoom"/>、
/// <see cref="UpdateRobotSnapshot"/>、<see cref="ResetView"/>），差别只在绘制后端。
/// </remarks>
public sealed class SkiaCanvasControl : SKControl
{
    /// <summary>滚轮每格（120 delta）对应的缩放倍数。</summary>
    private const double ZoomFactorPerWheelNotch = 1.15;

    /// <summary>自适应视图时地图四周留出的像素边距。</summary>
    private const double FitPaddingPixels = 24.0;

    /// <summary>画布背景色，与 GDI+ 版 BackColor 保持一致。</summary>
    private static readonly SKColor BackgroundColor = new(248, 249, 251);

    private readonly SkiaGridRenderer _renderer = new();
    private readonly SkiaRobotRenderer _robotRenderer = new();
    private readonly SkiaOverlayRenderer _overlayRenderer = new();
    private readonly ViewTransform _view = new();

    private GridPosition? _hoveredCell;
    private Point _lastPanPointer;
    private bool _isPanning;
    private bool _isPanModifierDown;
    private bool _hasUserAdjustedView;
    private RobotSnapshot? _robotSnapshot;
    private IReadOnlyList<AgvSnapshot> _fleetRobots = Array.Empty<AgvSnapshot>();
    private IReadOnlyList<GridPosition> _pathCells = Array.Empty<GridPosition>();
    private GridPosition? _goalCell;

    public SkiaCanvasControl()
    {
        // SKControl 只设了 DoubleBuffered 与 ResizeRedraw，没有 Selectable；
        // 缺了它 Focus() 会静默失败，W/A/D 键盘控制随即失效，因此必须自己补上。
        SetStyle(ControlStyles.Selectable, true);
        TabStop = true;

        Map = CreateDefaultMap();
    }

    /// <summary>
    /// 默认地图：30×30，并在中部放一段带缺口的墙。
    /// </summary>
    /// <remarks>
    /// 默认就带障碍而不是空旷地图，是为了让课题 5/6 的能力「开箱可见」：
    /// 空旷地图上 A* 与 Dijkstra 的差别、绕行行为都无从观察。
    /// 缺口留在一侧，保证任意两格之间仍然连通，不会出现开局就不可达的演示。
    /// </remarks>
    private static GridMap CreateDefaultMap() =>
        PathfindingTestMaps.CreateWallWithGap();

    /// <summary>视口/光标/点击相关状态变化时触发，供状态栏刷新显示。</summary>
    public event EventHandler? ViewChanged;

    /// <summary>鼠标停留单元格发生变化时触发。</summary>
    public event EventHandler<GridCellEventArgs>? HoveredCellChanged;

    /// <summary>在地图上按下鼠标左键时触发。</summary>
    public event EventHandler<GridCellEventArgs>? CellClicked;

    /// <summary>请求取消当前目的地时触发（右键或 Esc）。</summary>
    public event EventHandler? CancelRequested;

    /// <summary>需要向仿真引擎投递命令时触发（M1 起）。</summary>
    public event EventHandler<SimulationCommand>? SimulationCommandRequested;

    /// <summary>当前显示的地图。</summary>
    public GridMap Map { get; }
    /// <summary>当前缩放倍数。</summary>
    public double Zoom => _view.Zoom;

    /// <summary>
    /// 推入最新机器人快照并请求重绘。由 UI 定时器在 UI 线程调用，
    /// 因此这里不需要加锁——跨线程同步在仿真引擎内部完成。
    /// </summary>
    public void UpdateRobotSnapshot(RobotSnapshot? snapshot)
    {
        _robotSnapshot = snapshot;
        Invalidate();
    }

    /// <summary>
    /// 推入多机快照（v3 连续位姿引擎）。传空序列表示不画任何机器人。
    /// </summary>
    /// <remarks>
    /// 与 <see cref="UpdateRobotSnapshot"/> 并存而不是替换：v2 单机引擎仍在运行，
    /// 两条通道各自负责自己的快照类型，迁移期不会互相干扰。
    /// </remarks>
    public void UpdateFleetSnapshot(IReadOnlyList<AgvSnapshot>? robots)
    {
        _fleetRobots = robots ?? Array.Empty<AgvSnapshot>();
        Invalidate();
    }

    /// <summary>
    /// 设置要高亮的规划路径与目的地标记。传空序列 / null 表示清除。
    /// </summary>
    /// <remarks>
    /// 路径与目的地分开传而不是打包成一个对象：规划失败时路径为空但目的地仍然要显示，
    /// 让用户看到「我点的就是这个格子，但走不过去」。打包后会一并被清掉，反而丢失信息。
    /// </remarks>
    public void UpdatePathOverlay(IReadOnlyList<GridPosition>? pathCells, GridPosition? goalCell)
    {
        _pathCells = pathCells ?? Array.Empty<GridPosition>();
        _goalCell = goalCell;
        Invalidate();
    }

    /// <summary>把缩放和平移复位，让整张地图居中且完整可见。</summary>
    public void ResetView()
    {
        if (ClientSize.Width <= 0 || ClientSize.Height <= 0)
        {
            // 布局尚未完成，等下一次 OnSizeChanged 再自适应。
            return;
        }

        _view.FitToView(
            Map.WidthMeters,
            Map.HeightMeters,
            ClientSize.Width,
            ClientSize.Height,
            FitPaddingPixels);

        _hasUserAdjustedView = false;
        OnViewChanged();
        Invalidate();
    }

    // Escape 默认被当作「对话框键」交由 Form.ProcessDialogKey 处理，不会走到 KeyDown。
    // 没有声明成输入键，Esc 取消目的地就永远收不到消息。
    protected override bool IsInputKey(Keys keyData) =>
        (keyData & Keys.KeyCode) is Keys.Space or Keys.Escape || base.IsInputKey(keyData);

    protected override void OnPaintSurface(SKPaintSurfaceEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);

        base.OnPaintSurface(e);

        SKCanvas canvas = e.Surface.Canvas;

        // SKControl 不会用 BackColor 填底，必须自己清屏，否则会看到上一帧残留。
        canvas.Clear(BackgroundColor);

        _renderer.Draw(canvas, Map, _view, new SKSize(e.Info.Width, e.Info.Height));

        // 覆盖层夹在网格与机器人之间：障碍属于地图本身，必须盖住网格线；
        // 路径与目的地属于「计划」，要能被机器人本体的绘制压住，
        // 否则机器人走到目的地时会被红色标记盖掉，看不出它已经到位。
        _overlayRenderer.Draw(canvas, Map, _view, _pathCells, _goalCell);

        if (_robotSnapshot is { } robot)
        {
            // 机器人画在网格之上，保证机身覆盖网格线，视觉上「站在格子里」。
            _robotRenderer.Draw(canvas, robot, Map, _view);
        }

        foreach (AgvSnapshot agv in _fleetRobots)
        {
            // 连续位姿机器人：任意角度朝向，机身沿朝向旋转。
            _robotRenderer.DrawAgv(canvas, agv, Map, _view);
        }
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);

        if (_hasUserAdjustedView)
        {
            Invalidate();
            return;
        }

        // 用户还没手动缩放/平移过，尺寸变化时保持“地图完整可见”。
        ResetView();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);

        base.OnMouseWheel(e);

        double notches = e.Delta / (double)SystemInformation.MouseWheelScrollDelta;
        _view.ZoomAt(new ScreenPoint(e.X, e.Y), Math.Pow(ZoomFactorPerWheelNotch, notches));

        _hasUserAdjustedView = true;
        UpdateHoveredCell(e.Location);
        OnViewChanged();
        Invalidate();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);

        base.OnMouseDown(e);

        // 自定义绘制控件不会自动获得键盘焦点，这里补上，空格平移修饰键才生效。
        Focus();

        bool isPanRequest = e.Button == MouseButtons.Middle
            || (e.Button == MouseButtons.Left && _isPanModifierDown);

        if (isPanRequest)
        {
            _isPanning = true;
            _lastPanPointer = e.Location;
            Cursor = Cursors.SizeAll;
            return;
        }

        if (e.Button == MouseButtons.Left)
        {
            CellClicked?.Invoke(this, CreateCellEventArgs(e.Location));
            return;
        }

        // 右键取消目的地，与「左键设定」成对。误触设目的地后最直觉的撤销动作就是右键，
        // 而且它不落在任何一个格子上，不会被误读成「又设了一个新目的地」。
        if (e.Button == MouseButtons.Right)
        {
            CancelRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);

        base.OnMouseMove(e);

        if (_isPanning)
        {
            _view.Pan(e.X - _lastPanPointer.X, e.Y - _lastPanPointer.Y);
            _lastPanPointer = e.Location;

            _hasUserAdjustedView = true;
            OnViewChanged();
            Invalidate();
            return;
        }

        UpdateHoveredCell(e.Location);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);

        base.OnMouseUp(e);

        bool isPanReleaseButton = e.Button == MouseButtons.Middle || e.Button == MouseButtons.Left;
        if (_isPanning && isPanReleaseButton)
        {
            _isPanning = false;
            Cursor = Cursors.Default;
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        UpdateHoveredCell(null);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);

        base.OnKeyDown(e);

        if (e.KeyCode == Keys.Space)
        {
            _isPanModifierDown = true;
            e.Handled = true;
            return;
        }

        if (e.KeyCode == Keys.Home)
        {
            ResetView();
            e.Handled = true;
            return;
        }

        if (e.KeyCode == Keys.Escape)
        {
            CancelRequested?.Invoke(this, EventArgs.Empty);
            e.Handled = true;
            e.SuppressKeyPress = true;
            return;
        }

        // 课题 3 只要求三种控制：前进、左转、右转。方向键不额外映射为平移，
        // 避免与「朝向」语义混淆（North 是朝向而不是屏幕上箭头键）。
        SimulationCommand? command = e.KeyCode switch
        {
            Keys.W or Keys.Up => new SimulationCommand.MoveForward(),
            Keys.A or Keys.Left => new SimulationCommand.TurnLeft(),
            Keys.D or Keys.Right => new SimulationCommand.TurnRight(),
            _ => null,
        };

        if (command is not null)
        {
            SimulationCommandRequested?.Invoke(this, command);
            e.Handled = true;
            e.SuppressKeyPress = true;
        }
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);

        base.OnKeyUp(e);

        if (e.KeyCode == Keys.Space)
        {
            _isPanModifierDown = false;
            e.Handled = true;
        }
    }

    protected override void OnLostFocus(EventArgs e)
    {
        base.OnLostFocus(e);

        // 失焦后收不到 KeyUp，必须在这里复位，否则平移修饰键会一直卡在按下状态。
        _isPanModifierDown = false;
    }

    protected override void OnDoubleClick(EventArgs e)
    {
        base.OnDoubleClick(e);
        ResetView();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _renderer.Dispose();
            _robotRenderer.Dispose();
            _overlayRenderer.Dispose();
        }

        base.Dispose(disposing);
    }

    private void UpdateHoveredCell(Point? location)
    {
        GridPosition? cell = null;
        if (location is { } point)
        {
            WorldPosition world = _view.ScreenToWorld(new ScreenPoint(point.X, point.Y));
            if (Map.TryGetCell(world, out GridPosition hit))
            {
                cell = hit;
            }
        }

        if (cell == _hoveredCell)
        {
            return;
        }

        _hoveredCell = cell;
        HoveredCellChanged?.Invoke(this, CreateCellEventArgs(location));
    }

    private GridCellEventArgs CreateCellEventArgs(Point? location)
    {
        if (location is not { } point)
        {
            return new GridCellEventArgs(null, new WorldPosition(double.NaN, double.NaN));
        }

        WorldPosition world = _view.ScreenToWorld(new ScreenPoint(point.X, point.Y));
        GridPosition? cell = Map.TryGetCell(world, out GridPosition hit) ? hit : null;

        return new GridCellEventArgs(cell, world);
    }

    private void OnViewChanged() => ViewChanged?.Invoke(this, EventArgs.Empty);
}
