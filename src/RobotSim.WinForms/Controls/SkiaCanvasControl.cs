using System.Windows.Forms;
using RobotSim.Core.Map;
using RobotSim.Core.Dispatch;
using RobotSim.Core.Pathfinding;
using RobotSim.Core.Simulation;
using RobotSim.Core.Sites;
using RobotSim.Core.Viewport;
using RobotSim.WinForms.Rendering;
using SkiaSharp;
using SkiaSharp.Views.Desktop;

namespace RobotSim.WinForms.Controls;

/// <summary>
/// 网格地图画布（SkiaSharp 实现）。承载 Skia 绘制、滚轮缩放、左键拖动平移，以及网格命中测试。
/// 只负责把输入翻译成视口变化并抛出事件，不实现任何仿真算法。
/// </summary>
/// <remarks>
/// <para>
/// 与 <see cref="GridCanvasControl"/> 的公开契约一致（事件名、<see cref="Map"/>、<see cref="Zoom"/>、
/// <see cref="UpdateFleetSnapshot"/>、<see cref="ResetView"/>），差别只在绘制后端。
/// </para>
/// <para>
/// **鼠标分工**：左键拖动 = 平移地图（最高频操作，不该需要修饰键）；空格+左键 = 给当前操作车辆
/// 设目的地。两者共用左键，靠空格修饰键区分，因此不需要「拖动距离阈值」之类含糊的启发式——
/// 用户按住空格就明确表达「我要点格，不是要拖图」。中键不再赋功能。
/// </para>
/// </remarks>
internal sealed class SkiaCanvasControl : SKControl
{
    /// <summary>滚轮每格（120 delta）对应的缩放倍数。</summary>
    private const double ZoomFactorPerWheelNotch = 1.15;

    /// <summary>完整适配时地图与视口边缘的像素间距。</summary>
    private const double FitPaddingPixels = 8.0;

    /// <summary>左键拖动超过该像素数才视为平移，否则当作一次点击。</summary>
    /// <remarks>
    /// 没有这个阈值时，任何一次点击都会先挪动 1~2 px 地图——手一歪画面就跳。
    /// 阈值取 3px：比手抖大，比有意的拖动小。
    /// </remarks>
    private const int PanDragThresholdPixels = 3;

    /// <summary>地图范围之外的画布底色。保持白色，避免外围网格喧宾夺主。</summary>
    private static readonly SKColor BackgroundColor = SkiaPalette.Of(UiTheme.MapCanvasBackground);

    private readonly SkiaGridRenderer _renderer = new();
    private readonly SkiaRobotRenderer _robotRenderer = new();
    private readonly SkiaSiteRenderer _siteRenderer = new();
    private readonly SkiaOverlayRenderer _overlayRenderer = new();
    private readonly ViewTransform _view = new();
    private readonly SKPaint _cellSelectionFillPaint = new()
    {
        Style = SKPaintStyle.Fill,
        Color = SkiaPalette.Of(UiTheme.NavigationAccent).WithAlpha(54),
        IsAntialias = true,
    };
    private readonly SKPaint _cellSelectionStrokePaint = new()
    {
        Style = SKPaintStyle.Stroke,
        StrokeWidth = 2f,
        Color = SkiaPalette.Of(UiTheme.NavigationAccent).WithAlpha(235),
        IsAntialias = true,
    };

    private GridPosition? _hoveredCell;
    private Point _lastPanPointer;
    private Point _leftDownPointer;
    private bool _isLeftButtonHeld;
    private bool _leftDragExceededThreshold;
    private bool _isPanModifierDown;
    private bool _hasUserAdjustedView;

    /// <summary>当前处于按下状态的手动控制键。用于过滤系统自动重复，并在失焦时补发抬起。</summary>
    private readonly HashSet<ManualControlAction> _heldControlKeys = new();

    /// <summary>
    /// 当前处于按下状态的预设数字键。
    /// </summary>
    /// <remarks>
    /// 与 <see cref="_heldControlKeys"/> 分开：那个表示「物理按键仍按着」，直接对应一个人的手指；
    /// 这个只用来抑制「按住不放时系统连发 KeyDown 导致预设一路跳档」。
    /// 两个语义挤进同一个集合时，一次抬手会把另一类状态一并清掉。
    /// </remarks>
    private readonly HashSet<MotionParameterKind> _heldPresetKeys = new();
    private IReadOnlyList<AgvSnapshot> _fleetRobots = Array.Empty<AgvSnapshot>();
    private IReadOnlyList<string> _deadlockCycle = Array.Empty<string>();

    /// <summary>当前操作车辆编号。渲染时给它加选中框，让键盘生效对象在画布上可见。</summary>
    private string? _selectedRobotId;

    /// <summary>机器人编号 → 视觉状态。缺项的车按空闲上色。</summary>
    private IReadOnlyDictionary<string, AgvVisualState> _robotVisualStates =
        new Dictionary<string, AgvVisualState>(StringComparer.Ordinal);

    private IReadOnlyList<GridPosition> _pathCells = Array.Empty<GridPosition>();
    private GridPosition? _goalCell;

    /// <summary>机器人编号 → 该车已预约的格段。用于一次性画出全车队的路线。</summary>
    private IReadOnlyDictionary<string, IReadOnlyList<GridPosition>> _robotPaths =
        new Dictionary<string, IReadOnlyList<GridPosition>>(StringComparer.Ordinal);

    /// <summary>机器人编号 → 目的地格。</summary>
    private IReadOnlyDictionary<string, GridPosition> _robotGoals =
        new Dictionary<string, GridPosition>(StringComparer.Ordinal);
    private StationMap _stations = StationMap.Empty;
    private ZoneMap _zones = ZoneMap.Empty;
    private IReadOnlyList<ZoneRect> _lanes = Array.Empty<ZoneRect>();
    private IReadOnlyList<GridPosition> _selectedEditCells =
        Array.Empty<GridPosition>();
    private bool _cellSelectionMode;
    private bool _showPaths = true;
    private bool _showDynamicReservations = true;
    private WorldBounds? _viewContentBounds;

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
    /// 默认就带障碍而不是空旷地图，是为了让绕行与多车穿缺口的冲突「开箱可见」：
    /// 空旷地图上任何调度行为都无从观察。缺口只留一个，保证任意两格之间仍然连通，
    /// 不会出现开局就不可达的演示。
    /// </remarks>
    private static GridMap CreateDefaultMap() =>
        PathfindingTestMaps.CreateWallWithGap();

    /// <summary>
    /// 换掉当前地图。会重置视口到「整图居中」并清掉路径覆盖层。
    /// </summary>
    /// <remarks>
    /// <see cref="Map"/> 是只读属性而不是可变属性：地图换掉之后原来那批格子坐标可能不再有意义，
    /// 悬停格、路径快照、目的地标记都必须一起失效。收在一个方法里做，
    /// 比让调用方自己逐个清更容易保证不漏。
    /// </remarks>
    public void SetMap(GridMap map)
    {
        ArgumentNullException.ThrowIfNull(map);

        if (ReferenceEquals(Map, map))
        {
            return;
        }

        Map = map;
        _hoveredCell = null;
        _pathCells = Array.Empty<GridPosition>();
        _goalCell = null;
        _robotPaths = new Dictionary<string, IReadOnlyList<GridPosition>>(StringComparer.Ordinal);
        _robotGoals = new Dictionary<string, GridPosition>(StringComparer.Ordinal);
        _hasUserAdjustedView = false;

        ResetView();
    }

    /// <summary>设置默认适配内容范围；null 表示完整地图。</summary>
    public void SetViewContentBounds(WorldBounds? bounds)
    {
        _viewContentBounds = bounds;
        ResetView();
    }

    /// <summary>
    /// 设置场地语义图层：站点、区域与工作通道。
    /// </summary>
    /// <remarks>
    /// 本控件是纯绘制件，不持有任务表或调度状态。
    /// </remarks>
    public void SetSiteLayers(
        StationMap stations,
        ZoneMap zones,
        IReadOnlyList<ZoneRect>? lanes = null)
    {
        _stations = stations ?? StationMap.Empty;
        _zones = zones ?? ZoneMap.Empty;
        _lanes = lanes ?? Array.Empty<ZoneRect>();

        Invalidate();
    }

    /// <summary>控制规划路线和目的地覆盖层是否显示。场地与机器人图层不受影响。</summary>
    public void SetPathsVisible(bool visible)
    {
        if (_showPaths == visible)
        {
            return;
        }

        _showPaths = visible;
        Invalidate();
    }

    /// <summary>控制执行期预约窗口和选中车阻塞格是否显示。</summary>
    public void SetDynamicReservationsVisible(bool visible)
    {
        if (_showDynamicReservations == visible)
        {
            return;
        }

        _showDynamicReservations = visible;
        Invalidate();
    }

    /// <summary>视口/光标/点击相关状态变化时触发，供状态栏刷新显示。</summary>
    public event EventHandler? ViewChanged;

    /// <summary>鼠标停留单元格发生变化时触发。</summary>
    public event EventHandler<GridCellEventArgs>? HoveredCellChanged;

    /// <summary>在地图上用「空格+左键」点击某格时触发；具体走路径还是直连由界面模式决定。</summary>
    public event EventHandler<GridCellEventArgs>? CellClicked;

    /// <summary>在停止态点击地图格时触发，供站点编辑菜单使用。</summary>
    public event EventHandler<GridCellEventArgs>? CellRightClicked;

    /// <summary>多选修改状态下，普通左键单击某格时触发。</summary>
    public event EventHandler<GridCellEventArgs>? EditCellClicked;

    /// <summary>普通左键单击机器人时触发。</summary>
    public event EventHandler<string>? RobotSelected;

    /// <summary>请求取消当前目的地时触发（右键或 Esc），并携带明确来源。</summary>
    public event EventHandler<CancelRequestedEventArgs>? CancelRequested;

    /// <summary>手动控制键按下/抬起。按住时长由调用方判定。</summary>
    public event EventHandler<ManualControlEventArgs>? ManualControlChanged;

    /// <summary>键盘请求切换速度、加速度或角速度的预设值。</summary>
    public event EventHandler<MotionParameterAdjustmentEventArgs>? MotionParameterAdjustmentRequested;

    /// <summary>当前显示的地图。</summary>
    public GridMap Map { get; private set; }

    /// <summary>
    /// 更新地图编辑已被右键选中的格子高亮。
    /// </summary>
    public void SetSelectedMapCells(IEnumerable<GridPosition>? selectedCells)
    {
        _selectedEditCells = selectedCells?.Distinct().ToArray()
            ?? Array.Empty<GridPosition>();
        Invalidate();
    }

    /// <summary>设置多选修改状态；拖动仍然只用于平移地图。</summary>
    public void SetCellSelectionMode(bool enabled)
    {
        _cellSelectionMode = enabled;
        Cursor = enabled ? Cursors.Cross : Cursors.Default;
        Invalidate();
    }

    /// <summary>当前缩放倍数。</summary>
    public double Zoom => _view.Zoom;

    /// <summary>
    /// 推入多机快照与各自的视觉状态（v3 连续位姿引擎）。传空序列表示不画任何机器人。
    /// </summary>
    /// <param name="visualStates">
    /// 机器人编号 → 视觉状态。颜色语义由调用方按「任务状态 + 调度状态」合并得出，
    /// 绘制层不参与该判断：调度状态分不出「任务占用」与「站点作业」，那两者是任务状态。
    /// 缺项的车按空闲上色，不会因为漏传而消失。
    /// </param>
    public void UpdateFleetSnapshot(
        IReadOnlyList<AgvSnapshot>? robots,
        IReadOnlyDictionary<string, AgvVisualState>? visualStates = null,
        string? selectedRobotId = null,
        IReadOnlyList<string>? deadlockCycle = null)
    {
        _fleetRobots = robots ?? Array.Empty<AgvSnapshot>();
        _deadlockCycle = deadlockCycle ?? Array.Empty<string>();
        _robotVisualStates = visualStates ?? new Dictionary<string, AgvVisualState>(StringComparer.Ordinal);

        // 选中量单独存：《选中变化时也要重绘》，而它不属于快照。
        if (!string.Equals(_selectedRobotId, selectedRobotId, StringComparison.Ordinal))
        {
            _selectedRobotId = selectedRobotId;
        }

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

    /// <summary>
    /// 推入全车队的路线与目的地，每台车各画各的。
    /// </summary>
    /// <param name="paths">机器人编号 → 已预约格段。</param>
    /// <param name="goals">机器人编号 → 目的地格。</param>
    /// <remarks>
    /// 与 <see cref="UpdatePathOverlay"/> 的区别是「多车同时可见」：
    /// 后者只能存一条线，多车场景下后来者会覆盖前者，表现就是「只有一台车有路线」。
    /// 两个方法并存，因为地图上手工点击设目的地那一路是单车语义，不需要按车区分。
    /// </remarks>
    public void UpdateFleetPaths(
        IReadOnlyDictionary<string, IReadOnlyList<GridPosition>>? paths,
        IReadOnlyDictionary<string, GridPosition>? goals)
    {
        _robotPaths = paths ?? new Dictionary<string, IReadOnlyList<GridPosition>>(StringComparer.Ordinal);
        _robotGoals = goals ?? new Dictionary<string, GridPosition>(StringComparer.Ordinal);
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

        if (_viewContentBounds is { } bounds)
        {
            _view.FitBoundsToView(
                bounds,
                ClientSize.Width,
                ClientSize.Height,
                FitPaddingPixels);
        }
        else
        {
            _view.FitToView(
                Map.WidthMeters,
                Map.HeightMeters,
                ClientSize.Width,
                ClientSize.Height,
                FitPaddingPixels);
        }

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

        // 图层顺序固定为「作业通道/区域底色 → 深色障碍 → 网格 → 场地语义 → 路径/目的地 → 机器人」：
        // 通道与业务区域只负责铺底；深色障碍先铺底，再由统一网格覆盖，
        // 使深色区域仍保留与工作区一致的格划分；
        // 障碍必须先于站点绘制，否则内部货架会挡住上料口与格口；
        // 场地语义（区域框、通道边线、站点）压住障碍和网格，路径再压住站点，
        // 确保业务标记与“走去哪”的计划始终可读；
        // 机器人最后画，任何标记都不该盖住它——盖住了就看不出它是否已经到位。
        var viewportSize = new SKSize(e.Info.Width, e.Info.Height);
        _renderer.DrawSurface(canvas, Map, _view, viewportSize);

        if (_lanes.Count > 0 || _zones.Count > 0)
        {
            _siteRenderer.DrawBackdrop(canvas, Map, _view, _lanes, _zones);
        }

        _overlayRenderer.DrawMap(canvas, Map, _view);

        _renderer.Draw(canvas, Map, _view, viewportSize);

        if (_stations.Count > 0 || _zones.Count > 0)
        {
            _siteRenderer.Draw(
                canvas,
                Map,
                _view,
                _stations,
                _zones,
                _lanes);
        }

        DrawMapCellSelection(canvas);

        if (_showPaths)
        {
            _overlayRenderer.DrawPlan(canvas, Map, _view, _pathCells, _goalCell);
        }

        // 全车队路线：每台车的已预约格段各画一条，并标出自己的目的地。
        // 路线画在机器人之前、车站之后：路线是「计划」，不能让计划盖住「车现在在哪」。
        foreach ((string robotId, IReadOnlyList<GridPosition> path) in _robotPaths)
        {
            if (!_showPaths || path.Count == 0)
            {
                continue;
            }

            GridPosition? goal = _robotGoals.TryGetValue(robotId, out GridPosition g) ? g : null;
            _overlayRenderer.DrawPlan(canvas, Map, _view, path, goal);
        }

        // 人工直连单独按真实起点与目标绘制直线；其预约格只表达交通占用，
        // 不能拿来当运动轨迹，否则斜穿保护的侧格会把路线画成奇怪折返。
        if (_showPaths)
        {
            GridPosition[] cycleCells = _deadlockCycle
                .Select(robotId => _fleetRobots.FirstOrDefault(
                    robot => string.Equals(
                        robot.RobotId,
                        robotId,
                        StringComparison.Ordinal)))
                .Where(robot => robot.HasValidCell && robot.ValidCell is not null)
                .Select(robot => robot.ValidCell!.Value)
                .ToArray();
            _overlayRenderer.DrawDeadlockCycle(
                canvas,
                Map,
                _view,
                cycleCells);

            foreach (AgvSnapshot agv in _fleetRobots)
            {
                if (agv.State == DispatchState.ManualDirect &&
                    agv.ManualDirectTarget is { } target)
                {
                    _overlayRenderer.DrawDirectRoute(
                        canvas,
                        Map,
                        _view,
                        agv.Pose,
                        target);
                }

                if (agv.DeadlockRetreatTarget is { } retreatTarget)
                {
                    _overlayRenderer.DrawDeadlockRetreat(
                        canvas,
                        Map,
                        _view,
                        agv.ValidCell,
                        retreatTarget,
                        agv.DeadlockRetreatStep);
                }
            }
        }

        if (_showDynamicReservations)
        {
            _overlayRenderer.DrawDynamicReservations(
                canvas,
                Map,
                _view,
                _fleetRobots,
                _selectedRobotId);
        }

        foreach (AgvSnapshot agv in _fleetRobots)
        {
            // 机身颜色由业务状态决定，绘制层只负责按枚举查色。
            // 缺项按空闲上色：漏传一台车不应该让它从地图上消失。
            AgvVisualState visualState = _robotVisualStates.TryGetValue(agv.RobotId, out AgvVisualState state)
                ? state
                : AgvVisualState.Idle;

            _robotRenderer.DrawAgv(
                canvas, agv, Map, _view, visualState,
                string.Equals(agv.RobotId, _selectedRobotId, StringComparison.Ordinal));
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
        Cursor = HitTestRobot(e.Location) is not null
            ? Cursors.Hand
            : Cursors.Default;
        OnViewChanged();
        Invalidate();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);

        base.OnMouseDown(e);

        // 自定义绘制控件不会自动获得键盘焦点，这里补上，空格修饰键才生效。
        Focus();

        // 空格 + 左键：给当前操作车辆设目的地。
        if (e.Button == MouseButtons.Left && _isPanModifierDown)
        {
            CellClicked?.Invoke(this, CreateCellEventArgs(e.Location));
            return;
        }

        // 左键（不带修饰键）：开始可能的拖动平移。
        // 按下瞬间不判为平移，等移动超过阈值才真开始拖，否则单击也会推地图。
        if (e.Button == MouseButtons.Left)
        {
            _leftDragExceededThreshold = false;
            _leftDownPointer = e.Location;
            _lastPanPointer = e.Location;
            _isLeftButtonHeld = true;
            return;
        }

        if (e.Button == MouseButtons.Right)
        {
            GridCellEventArgs cell = CreateCellEventArgs(e.Location);
            if (cell.Cell is { })
            {
                CellRightClicked?.Invoke(this, cell);
            }
            else
            {
                // 地图外右键仍保留“取消目的地”的旧行为。
                CancelRequested?.Invoke(
                    this,
                    new CancelRequestedEventArgs(ManualCancelSource.RightClick));
            }
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);

        base.OnMouseMove(e);

        if (_isLeftButtonHeld)
        {
            if (!_leftDragExceededThreshold)
            {
                int dx = Math.Abs(e.X - _leftDownPointer.X);
                int dy = Math.Abs(e.Y - _leftDownPointer.Y);

                if (dx < PanDragThresholdPixels && dy < PanDragThresholdPixels)
                {
                    UpdateHoveredCell(e.Location);
                    return;
                }

                _leftDragExceededThreshold = true;
                Cursor = Cursors.SizeAll;
            }

            _view.Pan(e.X - _lastPanPointer.X, e.Y - _lastPanPointer.Y);
            _lastPanPointer = e.Location;

            _hasUserAdjustedView = true;
            OnViewChanged();
            Invalidate();
            return;
        }

        UpdateHoveredCell(e.Location);
        Cursor = HitTestRobot(e.Location) is not null
            ? Cursors.Hand
            : Cursors.Default;
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);

        base.OnMouseUp(e);

        if (e.Button != MouseButtons.Left)
        {
            return;
        }

        bool wasClick =
            _isLeftButtonHeld &&
            !_leftDragExceededThreshold;
        _isLeftButtonHeld = false;
        _leftDragExceededThreshold = false;
        Cursor = Cursors.Default;

        if (wasClick && _cellSelectionMode)
        {
            GridCellEventArgs cell = CreateCellEventArgs(e.Location);
            if (cell.Cell is not null)
            {
                EditCellClicked?.Invoke(this, cell);
            }
            return;
        }

        if (wasClick && HitTestRobot(e.Location) is { } robotId)
        {
            RobotSelected?.Invoke(this, robotId);
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        UpdateHoveredCell(null);
    }

    private string? HitTestRobot(Point point)
    {
        float cellPixels =
            (float)(Map.CellSizeMeters * _view.MetersToPixelsScale);
        float radius = Math.Max(cellPixels * 0.55f, 5f);
        float radiusSquared = radius * radius;
        string? bestId = null;
        float bestDistance = float.MaxValue;

        foreach (AgvSnapshot robot in _fleetRobots)
        {
            ScreenPoint screen = _view.WorldToScreen(
                new WorldPosition(robot.Pose.XMeters, robot.Pose.YMeters));
            float dx = point.X - (float)screen.X;
            float dy = point.Y - (float)screen.Y;
            float distance = (dx * dx) + (dy * dy);
            if (distance <= radiusSquared && distance < bestDistance)
            {
                bestDistance = distance;
                bestId = robot.RobotId;
            }
        }

        return bestId;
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
            CancelRequested?.Invoke(
                this,
                new CancelRequestedEventArgs(ManualCancelSource.Escape));
            e.Handled = true;
            e.SuppressKeyPress = true;
            return;
        }

        // 数字键切预设参数：1 最高速度，2 加速度，3 角速度；加 Shift 反向循环。
        // 只在画布有焦点时到达这里，因此输入框/下拉框里打数字不会被误当成调参。
        //
        // **只接受无修饰键与仅 Shift 两种形式**：Ctrl+数字、Alt+数字 属于系统或应用快捷键，
        // 顺手把运动参数改掉等于在完全无关的操作里丢掉当前设定。
        // 这类组合直接放过（不置 Handled），让上层照常处理自己的快捷键。
        if (TryResolveMotionPresetKey(e, out MotionParameterKind presetParameter) &&
            !e.Control && !e.Alt)
        {
            // 系统自动重复会在按住期间连发 KeyDown：只认第一次，否则按住一秒会跳好几档。
            if (_heldPresetKeys.Add(presetParameter))
            {
                MotionParameterAdjustmentRequested?.Invoke(
                    this,
                    new MotionParameterAdjustmentEventArgs(
                        presetParameter,
                        e.Shift ? -1 : 1));
            }

            e.Handled = true;
            e.SuppressKeyPress = true;
            return;
        }

        // 手动控制：W/↑ 前进，A/← 左转，D/→ 右转。
        // 短按最小角度、长按连续转向与松开吸附策略都由调用方决定。
        //
        // 按下只发一个事件，不在这里决定「转多少度」：按一下与按住必须区分，
        // 而「按住多久」只有调用方（带计时器）才知道。画布只负责翻译按键。
        ManualControlAction? action = e.KeyCode switch
        {
            Keys.W or Keys.Up => ManualControlAction.Forward,
            Keys.A or Keys.Left => ManualControlAction.TurnLeft,
            Keys.D or Keys.Right => ManualControlAction.TurnRight,
            _ => null,
        };

        if (action is not null)
        {
            // 系统自动重复会在按住期间连发 KeyDown；只认第一次，否则按住会变成高频连发。
            if (!e.Control && !e.Shift && !e.Alt)
            {
                if (!_heldControlKeys.Add(action.Value))
                {
                    e.Handled = true;
                    e.SuppressKeyPress = true;
                    return;
                }

                ManualControlChanged?.Invoke(this, new ManualControlEventArgs(action.Value, isPressed: true));
            }

            e.Handled = true;
            e.SuppressKeyPress = true;
            return;
        }
    }

    /// <summary>
    /// 接收窗体在 <see cref="KeyPreview"/> 阶段转发的按键。
    /// </summary>
    /// <remarks>
    /// 自绘 SKControl 在部分输入注入方式下能获得 WinForms 焦点，却不会成为 UIA
    /// 的 focused element。把窗体收到的按键显式转进来，避免输入是否生效依赖
    /// 自动化层能否识别这个自定义控件。
    /// </remarks>
    internal void ForwardKeyDownFromHost(KeyEventArgs e) => OnKeyDown(e);

    protected override void OnKeyUp(KeyEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);

        base.OnKeyUp(e);

        if (e.KeyCode == Keys.Space)
        {
            _isPanModifierDown = false;
            e.Handled = true;
            return;
        }

        // 数字键抬手只做一件事：允许下一次按下再触发一次切换。
        // 不按修饰键状态过滤——按下时可能带着 Shift、抬起时已经松开，过滤会漏清。
        // 但必须「确实登记过」才当成自己的事件：Ctrl+数字 / Alt+数字 的 KeyDown 已经被放过，
        // 这里的 KeyUp 也不能吞掉，否则上层快捷键只收到半边事件。
        if (TryResolveMotionPresetKey(e, out MotionParameterKind releasedPreset) &&
            _heldPresetKeys.Remove(releasedPreset))
        {
            e.Handled = true;
            return;
        }

        ManualControlAction? action = e.KeyCode switch
        {
            Keys.W or Keys.Up => ManualControlAction.Forward,
            Keys.A or Keys.Left => ManualControlAction.TurnLeft,
            Keys.D or Keys.Right => ManualControlAction.TurnRight,
            _ => null,
        };

        if (action is not null && _heldControlKeys.Remove(action.Value))
        {
            ManualControlChanged?.Invoke(this, new ManualControlEventArgs(action.Value, isPressed: false));
            e.Handled = true;
        }
    }

    /// <summary>接收窗体转发的抬手事件，保证按住状态不会因焦点显示差异而卡死。</summary>
    internal void ForwardKeyUpFromHost(KeyEventArgs e) => OnKeyUp(e);

    /// <summary>
    /// 处理只有字符事件的输入注入路径。
    /// </summary>
    /// <returns>字符是否被识别为画布快捷键。</returns>
    /// <remarks>
    /// 这条路径无法表达持续按住，所以对 W/A/D 发一次按下后立即补发抬起。
    /// 真实键盘仍走 KeyDown/KeyUp，不会被这里重复触发。
    /// </remarks>
    internal bool ForwardCharacterFromHost(char keyChar)
    {
        char normalized = char.ToLowerInvariant(keyChar);
        ManualControlAction? action = normalized switch
        {
            'w' => ManualControlAction.Forward,
            'a' => ManualControlAction.TurnLeft,
            'd' => ManualControlAction.TurnRight,
            _ => null,
        };

        if (action is { } manualAction)
        {
            ManualControlChanged?.Invoke(
                this,
                new ManualControlEventArgs(manualAction, isPressed: true));
            ManualControlChanged?.Invoke(
                this,
                new ManualControlEventArgs(manualAction, isPressed: false));
            return true;
        }

        if (normalized is '1' or '2' or '3')
        {
            MotionParameterKind parameter = normalized switch
            {
                '1' => MotionParameterKind.MaxSpeed,
                '2' => MotionParameterKind.Acceleration,
                _ => MotionParameterKind.AngularSpeed,
            };
            MotionParameterAdjustmentRequested?.Invoke(
                this,
                new MotionParameterAdjustmentEventArgs(parameter, +1));
            return true;
        }

        return false;
    }

    protected override void OnLostFocus(EventArgs e)
    {
        base.OnLostFocus(e);

        // 失焦后收不到 KeyUp，必须在这里复位，否则修饰键会一直卡在按下状态，
        // 手动键控也会一直“按着不放”。
        _isPanModifierDown = false;
        _isLeftButtonHeld = false;
        _leftDragExceededThreshold = false;

        ReleaseAllHeldControlKeys();
    }

    /// <summary>把仍在按下状态的输入键全部复位：手动键补发一次抬起，预设键直接清空。</summary>
    private void ReleaseAllHeldControlKeys()
    {
        // 预设键不需要补发事件：没有「按住生效」的副作用，清掉防重复标记就够。
        _heldPresetKeys.Clear();

        if (_heldControlKeys.Count == 0)
        {
            return;
        }

        foreach (ManualControlAction action in _heldControlKeys.OrderBy(a => (int)a))
        {
            ManualControlChanged?.Invoke(this, new ManualControlEventArgs(action, isPressed: false));
        }

        _heldControlKeys.Clear();
    }

    /// <summary>
    /// 把数字键翻译为预设参数切换。1 = 最高速度，2 = 加速度，3 = 角速度。
    /// </summary>
    /// <remarks>
    /// 不在这里判修饰键的合法性：Shift 的含义（反向循环）与「Ctrl/Alt 不应触发」
    /// 都属于同一个调用点的判定，放在调用方一次判完，避免两个地方各判一半。
    /// 用 <see cref="Keys.D1"/> 而不是字符比较，避免受键盘布局与小键盘影响。
    /// </remarks>
    private static bool TryResolveMotionPresetKey(KeyEventArgs e, out MotionParameterKind parameter)
    {
        parameter = default;

        switch (e.KeyCode)
        {
            case Keys.D1:
                parameter = MotionParameterKind.MaxSpeed;
                return true;

            case Keys.D2:
                parameter = MotionParameterKind.Acceleration;
                return true;

            case Keys.D3:
                parameter = MotionParameterKind.AngularSpeed;
                return true;

            default:
                return false;
        }
    }

    protected override void OnDoubleClick(EventArgs e)
    {
        base.OnDoubleClick(e);
        if (_cellSelectionMode)
        {
            return;
        }
        ResetView();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _renderer.Dispose();
            _robotRenderer.Dispose();
            _overlayRenderer.Dispose();
            _cellSelectionFillPaint.Dispose();
            _cellSelectionStrokePaint.Dispose();
        }

        base.Dispose(disposing);
    }

    private void DrawMapCellSelection(SKCanvas canvas)
    {
        foreach (GridPosition cell in _selectedEditCells)
        {
            if (!Map.IsWithinBounds(cell))
            {
                continue;
            }

            double cellSize = Map.CellSizeMeters;
            float left = (float)_view.WorldXToScreenX(cell.Column * cellSize);
            float right = (float)_view.WorldXToScreenX(
                (cell.Column + 1) * cellSize);
            float top = (float)_view.WorldYToScreenY(cell.Row * cellSize);
            float bottom = (float)_view.WorldYToScreenY(
                (cell.Row + 1) * cellSize);
            SKRect rect = new(left, top, right, bottom);
            rect.Inflate(-1.5f, -1.5f);
            if (rect.Width < 2f || rect.Height < 2f)
            {
                continue;
            }

            canvas.DrawRect(rect, _cellSelectionFillPaint);
            canvas.DrawRect(rect, _cellSelectionStrokePaint);
        }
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
