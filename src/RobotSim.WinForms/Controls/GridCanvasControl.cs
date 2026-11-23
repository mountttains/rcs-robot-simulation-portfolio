using System.Drawing.Drawing2D;
using System.Windows.Forms;
using RobotSim.Core.Map;
using RobotSim.Core.Simulation;
using RobotSim.Core.Viewport;
using RobotSim.WinForms.Rendering;

namespace RobotSim.WinForms.Controls;

/// <summary>
/// 网格地图画布。承载 GDI+ 绘制、滚轮缩放、中键/空格+左键平移，以及网格命中测试。
/// 只负责把输入翻译成视口变化并抛出事件，不实现任何仿真算法。
/// </summary>
/// <remarks>
/// M1 起本控件还负责把机器人快照画到网格之上。快照由外部（<see cref="MainForm"/>）
/// 通过 <see cref="UpdateRobotSnapshot"/> 推入，控件不持有仿真引擎，也不做运动计算。
/// </remarks>
public sealed class GridCanvasControl : Control
{
    /// <summary>滚轮每格（120 delta）对应的缩放倍数。</summary>
    private const double ZoomFactorPerWheelNotch = 1.15;

    /// <summary>自适应视图时地图四周留出的像素边距。</summary>
    private const double FitPaddingPixels = 24.0;

    private readonly GridRenderer _renderer = new();
    private readonly RobotRenderer _robotRenderer = new();
    private readonly ViewTransform _view = new();

    private GridPosition? _hoveredCell;
    private Point _lastPanPointer;
    private bool _isPanning;
    private bool _isPanModifierDown;
    private bool _hasUserAdjustedView;
    private RobotSnapshot? _robotSnapshot;

    public GridCanvasControl()
    {
        // UserPaint + AllPaintingInWmPaint + OptimizedDoubleBuffer 组合起来才不会有残影，
        // ResizeRedraw 保证窗口尺寸变化后整块重画。
        SetStyle(
            ControlStyles.UserPaint
            | ControlStyles.AllPaintingInWmPaint
            | ControlStyles.OptimizedDoubleBuffer
            | ControlStyles.ResizeRedraw
            | ControlStyles.Selectable,
            true);

        BackColor = Color.FromArgb(248, 249, 251);
        TabStop = true;
        Map = new GridMap(GridMapDefaults.Rows, GridMapDefaults.Columns, GridMapDefaults.CellSizeMeters);
    }

    /// <summary>视口/光标/点击相关状态变化时触发，供状态栏刷新显示。</summary>
    public event EventHandler? ViewChanged;

    /// <summary>鼠标停留单元格发生变化时触发。</summary>
    public event EventHandler<GridCellEventArgs>? HoveredCellChanged;

    /// <summary>在地图上按下鼠标左键时触发。</summary>
    public event EventHandler<GridCellEventArgs>? CellClicked;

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

    protected override bool IsInputKey(Keys keyData) =>
        (keyData & Keys.KeyCode) == Keys.Space || base.IsInputKey(keyData);

    protected override void OnPaint(PaintEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);

        base.OnPaint(e);
        _renderer.Draw(e.Graphics, Map, _view, ClientSize);

        if (_robotSnapshot is { } robot)
        {
            // 机器人画在网格之上，保证机身覆盖网格线，视觉上「站在格子里」。
            _robotRenderer.Draw(e.Graphics, robot, Map, _view);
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
