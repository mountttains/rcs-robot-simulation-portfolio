using System.Diagnostics;
using RobotSim.Core.Dispatch;
using RobotSim.Core.Map;
using RobotSim.Core.Metrics;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;
using RobotSim.Core.Sites;
using RobotSim.Core.Tasks;
using RobotSim.WinForms.Controls;
using RobotSim.WinForms.Rendering;
using RobotSim.WinForms.Simulation;

namespace RobotSim.WinForms.Forms;

/// <summary>
/// 主窗体。负责组织窗口布局、驱动仿真循环、把快照刷进各视图。
/// 地图几何、视口变换、运动计算、任务状态机都在别处实现，这里不写任何算法。
/// </summary>
/// <remarks>
/// <para>
/// 布局全部用代码构建，不生成 <c>MainForm.Designer.cs</c>，
/// 以免与 Visual Studio 可视化设计器产生不必要的合并冲突。
/// </para>
/// <para>
/// **画布不能被容器面板包住。** 容器自身也是独立窗口句柄且面积必然不小于其
/// 最大子控件，一旦套进去，容器就会成为「面积最大的子窗口」，键盘消息与鼠标
/// 自动化都会投给它而不是画布，实测表现为 W/A/D 与中键平移全部失效。
/// 因此画布与各分区一样直接挂在窗体上，地图区只靠上下两条标题/图例带做出边界。
/// </para>
/// <para>
/// **四个视图不是四套控件树。** 监控页的控件与其余三页的容器并列挂在窗体上，
/// 靠 <see cref="Control.Visible"/> 互斥切换。这样切页不需要重建控件，
/// 仿真定时器也不必因为切页而暂停——在任务页看任务推进时，车依然在跑。
/// </para>
/// </remarks>
public sealed class MainForm : Form
{
    /// <summary>UI 刷新间隔，约 30FPS。</summary>
    private const int RenderIntervalMs = 33;

    /// <summary>单轮仿真循环最多补算的 tick 数（已含倍速乘积），避免卡顿后无限追赶。</summary>
    private const int MaxCatchUpTicksPerLoop = 8;

    private const double MinSpeedMps = 0.2;
    private const double MaxSpeedLimitMps = 5.0;
    private const double MinAccelerationMps2 = 0.2;
    private const double MaxAccelerationLimitMps2 = 10.0;
    private const double MinAngularSpeedDegPerSec = 15.0;
    private const double MaxAngularSpeedDegPerSec = 180.0;

    /// <summary>右侧业务面板宽度设计像素。模板是 316px。</summary>
    private const int SidePanelWidthDesign = 316;

    /// <summary>右侧业务面板折叠后的宽度设计像素。只留一条窄边作为展开入口。</summary>
    private const int SidePanelCollapsedWidthDesign = 12;

    /// <summary>顶栏高度设计像素。模板是 54px。</summary>
    private const int TopBarHeightDesign = 54;

    /// <summary>地图图例条高度设计像素。</summary>
    private const int MapLegendHeightDesign = 30;

    /// <summary>统计页分时产能的时间桶宽度（仿真秒）。</summary>
    private const double ThroughputBucketSeconds = 30.0;

    /// <summary>分时产能保留的桶数。</summary>
    private const int ThroughputBucketCount = 12;

    /// <summary>
    /// 运行记录区展示的行数。
    /// </summary>
    /// <remarks>
    /// 高度由行数 × 实测行高反推，不写死像素：记录是 9pt 正文，
    /// 144 DPI 下实测行高已近 24px，写死高度会要么装不下 5 行、要么把地图挤成一条。
    /// </remarks>
    private const int EventVisibleRows = 5;

    /// <summary>事件流单行高度。由实测行高反推，与 <see cref="EventLogPanel"/> 内部行高同量级。</summary>
    private static int EventRowHeight =>
        Math.Max(TextRenderer.MeasureText("系统 12:00:00", UiTheme.FontBody).Height + UiTheme.Scale(6), UiTheme.Scale(20));

    // ---------------------------------------------------------------- 视图索引

    private const int ViewMonitor = 0;
    private const int ViewTasks = 1;
    private const int ViewStats = 2;
    private const int ViewSettings = 3;

    // ---------------------------------------------------------------- 场景与时间

    /// <summary>
    /// 当前场景。换场地时整份替换，而不是就地改写内部状态——
    /// 机器人、任务、预约表都绑定在旧地图的格坐标上，就地换图会留下一批指向不存在格子的状态。
    /// </summary>
    private SortingScenario _scenario;

    private readonly SimulationClock _clock =
        new(RobotDefaults.SimulationStepSeconds, MaxCatchUpTicksPerLoop);

    private long _lastTickTimestamp;

    // ---------------------------------------------------------------- 外壳控件

    private readonly NavigationRail _rail = new();
    private readonly Panel _topBar = new();
    private readonly StatusStrip _statusBar = new();

    private readonly ToolStripStatusLabel _hintLabel = new();
    private readonly ToolStripStatusLabel _taskLabel = new();
    private readonly ToolStripStatusLabel _clockLabel = new();
    private readonly ToolStripStatusLabel _robotLabel = new();
    private readonly ToolStripStatusLabel _zoomLabel = new();
    private readonly ToolStripStatusLabel _cursorLabel = new();

    // ---------------------------------------------------------------- 顶栏控件

    private readonly Button _runButton = new();
    private readonly Button _stopButton = new();
    private readonly Button _createTaskButton = new();
    private readonly Button _cancelTaskButton = new();
    private readonly SegmentedControl _speedSegment = new();

    // ---------------------------------------------------------------- 监控页

    private readonly SkiaCanvasControl _canvas = new();
    private readonly CardPanel _mapCard = new("场地布局", string.Empty);
    private readonly SidePanel _sidePanel = new();
    private readonly MapLegend _mapLegend = new();

    /// <summary>侧栏折叠按钮。折叠后地图占满宽度，让地图成为视觉中心。</summary>
    private readonly CollapseButton _sidePanelToggle = new() { TargetName = "车辆任务面板" };

    /// <summary>运行记录。挂在监控页底部，承载「刚才发生过什么」。</summary>
    private readonly CardPanel _eventCard = new("运行记录", "最近 500 条");
    private readonly EventLogPanel _eventLog = new();

    /// <summary>运行记录折叠按钮。事件流是「需要时再看」的信息，平时不该占地图高度。</summary>
    private readonly CollapseButton _eventToggle = new() { TargetName = "运行记录" };

    /// <summary>侧栏是否已折叠。折叠时只留一条窄边，不整块隐藏——整块隐藏后就没入口再打开。</summary>
    private bool _sidePanelCollapsed;

    /// <summary>运行记录是否已折叠。折叠时只保留标题条。</summary>
    private bool _eventCollapsed;

    // ---------------------------------------------------------------- 任务页

    private readonly Panel _taskView = new();
    private readonly TaskTable _taskTable = new();
    private readonly Label _throughputLabel = new();

    // ---------------------------------------------------------------- 统计页

    private readonly Panel _statsView = new();
    private readonly KpiCard _statCompleted = new("已完成任务", "Done");
    private readonly KpiCard _statFailed = new("失败任务", "Failed");
    private readonly KpiCard _statCycle = new("平均周期", "Cycle");
    private readonly KpiCard _statDeadlock = new("死锁恢复", "Recover");
    private readonly Panel _statKpiArea = new();
    private readonly BarChart _throughputChart = new();
    private readonly CardPanel _chuteFlowCard = new("格口分流", string.Empty);
    private readonly SidePanel _chuteFlowList = new();

    // ---------------------------------------------------------------- 设置页

    private readonly Panel _settingsView = new();
    private readonly TrackBar _speedTrackBar = new();
    private readonly TrackBar _accelerationTrackBar = new();
    private readonly TrackBar _angularSpeedTrackBar = new();
    private readonly Label _speedValueLabel = new();
    private readonly Label _accelerationValueLabel = new();
    private readonly Label _angularSpeedValueLabel = new();
    private readonly CheckBox _autoIssueCheck = new();
    private readonly CheckBox _showZoneCheck = new();
    private readonly CheckBox _showLabelCheck = new();
    private readonly SegmentedControl _venueSegment = new();
    private readonly Label _venueNote = new();

    // ---------------------------------------------------------------- 车队卡片

    private readonly Button _addRobotButton = new();
    private readonly Button _removeRobotButton = new();
    private readonly Label _fleetNote = new();
    private readonly TrackBar _robotCountTrackBar = new();
    private readonly Label _robotCountValueLabel = new();

    /// <summary>车数滑杆上限。</summary>
    /// <remarks>
    /// 取 60：分拣中心 30×30 约 700 余可通行格，60 台仍能散开；
    /// 再多就只剩「车贴车」，调度行为反而看不出来。
    /// </remarks>
    private const int MaxRobotCount = 60;

    /// <summary>
    /// 三个显示开关的当前取值。以字段为准，不以 <see cref="CheckBox.Checked"/> 为准。
    /// </summary>
    /// <remarks>
    /// **不能用复选框的 Checked 当状态源。** 复选框要到 <c>BuildSettingsView</c> 才创建并
    /// 赋初值，而 <c>BuildMonitorView</c> 更早就要根据开关状态决定往画布传哪份图层数据。
    /// 以 Checked 为准则会出现「设置页还没建好，监控页已经读到 false」，
    /// 站点图层被整层抹掉——表现就是地图上只剩网格与机器人，看不到上料站与格口。
    /// </remarks>
    private bool _showZones = true;

    private bool _showStations = true;

    // ---------------------------------------------------------------- 运行状态

    private int _activeView = ViewMonitor;
    private int _speedMultiplier = 1;
    private bool _isPaused;
    private string? _selectedTaskId;

    /// <summary>
    /// 当前操作车辆。键盘键控、空格+左键设目的地都作用于它。
    /// </summary>
    /// <remarks>
    /// 以前两处都硬编码 <c>Robots.FirstOrDefault()</c>，多车时等于只有一台车能被操作。
    /// 这里存编号而不是对象引用：换场地会整份重建车队，存引用会指向已被丢弃的实例。
    /// null 表示还没选，实际取值由 <see cref="ActiveRobotId"/> 兜底为编号最小的车。
    /// </remarks>
    private string? _activeRobotId;

    /// <summary>当前按住的手动控制键。只影响当前操作车辆。</summary>
    private readonly HashSet<ManualControlAction> _heldManualActions = new();

    /// <summary>手动转向单步角度，单位度。按一下 A/D 转这个角度。</summary>
    /// <remarks>
    /// 取 15°：角速度滑杆调到 30°/s 时，按住 1 秒正好转 30°（两拍）。
    /// 要求更细可调小，但低于 5° 后自动重复的频率会高到产生覆盖重置。
    /// </remarks>
    private const double ManualTurnStepDegrees = 15.0;

    /// <summary>
    /// 手动前进时单次下发的行程时长，单位秒。乘以当前最高速度得到该次位移长度。
    /// </summary>
    /// <remarks>
    /// 取 0.4s：1.5 m/s 时约 0.6 m，略多于一格（0.55 m），
    /// 于是「按一下刚好走一格出头」，按住则一段接一段。
    /// </remarks>
    private const double ManualForwardRunSeconds = 0.4;

    /// <summary>正在倾倒的格口站点编号集合。由 <see cref="RefreshFleet"/> 维护，供渲染查询。</summary>
    private readonly HashSet<string> _busyChutes = new(StringComparer.Ordinal);

    /// <summary>分时产能桶：每个桶记录该时间段内完成的任务数。</summary>
    private readonly int[] _bucketCounts = new int[ThroughputBucketCount];

    /// <summary>已计入分时桶的任务编号，避免重复计数。</summary>
    private readonly HashSet<string> _bucketedTaskIds = new(StringComparer.Ordinal);

    /// <summary>上一次写入事件流的状态标记，避免 30FPS 刷屏。</summary>
    private string? _lastFleetMarker;

    public MainForm()
        : this(ShowcaseVenue.All[0])
    {
    }

    /// <summary>以指定场地启动。场地切换后可用 <see cref="SwitchVenue"/> 换到其它场地。</summary>
    public MainForm(ShowcaseVenue venue)
        : this(venue, initialView: null)
    {
    }

    /// <summary>以指定场地与初始视图启动。视图为 null 时打开监控页。</summary>
    /// <param name="initialView">
    /// 初始视图索引。主要供截图工具使用：模拟点击会受窗口前台状态影响而落空，
    /// 而「当前是哪个视图」必须确定，否则会对着错页面做评审。
    /// </param>
    public MainForm(ShowcaseVenue venue, int? initialView)
    {
        ArgumentNullException.ThrowIfNull(venue);

        _scenario = new SortingScenario(venue);

        Text = "RCS 分拣调度仿真";
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(UiTheme.Scale(1180), UiTheme.Scale(720));
        ClientSize = new Size(UiTheme.Scale(1440), UiTheme.Scale(900));
        BackColor = UiTheme.Shell;
        DoubleBuffered = true;

        BuildShell();
        BuildTopBar();
        BuildMonitorView();
        BuildTaskView();
        BuildStatsView();
        BuildSettingsView();

        AssembleControls();
        WireEvents();

        SwitchView(initialView ?? ViewMonitor);
        SyncVenueSelection();
        RefreshEverything(_scenario.Fleet.GetSnapshot());
        AppendStartupLog();
    }

    /// <summary>把场地分段控件的选中项同步成当前场景的场地，避免设置页显示的与实际跑的不一致。</summary>
    private void SyncVenueSelection()
    {
        for (int i = 0; i < ShowcaseVenue.All.Count; i++)
        {
            if (ReferenceEquals(ShowcaseVenue.All[i], _scenario.Venue))
            {
                _venueSegment.SetSelectedIndex(i);
                return;
            }
        }
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);

        _canvas.ResetView();
        _canvas.Focus();
        UpdateHintText();

        // 起表必须在启动定时器之前：否则第一轮会拿「进程启动到窗口显示」这段
        // 未定义间隔当经过时间，直接顶到单轮上限并记一笔丢弃。
        _lastTickTimestamp = Stopwatch.GetTimestamp();
        _simulationTimer.Start();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        _simulationTimer.Stop();
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _simulationTimer.Dispose();
        }

        base.Dispose(disposing);
    }

    private readonly System.Windows.Forms.Timer _simulationTimer = new();

    // ---------------------------------------------------------------- 布局装配

    private void BuildShell()
    {
        // 导航栏必须显式 Dock 到左侧。不设 Dock 时它只是一个按 Width 尺寸浮在
        // (0,0) 的普通控件，会被后停靠的顶栏直接盖住——表现就是“左边区域什么都没了”。
        _rail.Dock = DockStyle.Left;

        _rail.AddItem("◱", "监控");
        _rail.AddItem("☰", "任务");
        _rail.AddItem("◤", "统计");
        _rail.AddItem("⚙", "设置");
        _rail.SelectionChanged += (_, index) => SwitchView(index);

        _statusBar.SizingGrip = false;
        _statusBar.BackColor = UiTheme.Card;
        _statusBar.Padding = new Padding(UiTheme.Scale(8), 0, UiTheme.Scale(8), 0);

        _hintLabel.Spring = true;
        _hintLabel.TextAlign = ContentAlignment.MiddleLeft;
        _hintLabel.AutoSize = false;
        _hintLabel.ForeColor = UiTheme.TextMuted;

        ConfigureStatusLabel(_taskLabel, UiTheme.TextPrimary);
        _taskLabel.BorderSides = ToolStripStatusLabelBorderSides.Left;
        _taskLabel.BorderStyle = Border3DStyle.Etched;

        ConfigureStatusLabel(_clockLabel, UiTheme.TextPrimary);
        _clockLabel.BorderSides = ToolStripStatusLabelBorderSides.Left;
        _clockLabel.BorderStyle = Border3DStyle.Etched;

        ConfigureStatusLabel(_robotLabel, UiTheme.TextPrimary);
        _robotLabel.BorderSides = ToolStripStatusLabelBorderSides.Left;
        _robotLabel.BorderStyle = Border3DStyle.Etched;

        ConfigureStatusLabel(_zoomLabel, UiTheme.TextMuted);
        _zoomLabel.BorderSides = ToolStripStatusLabelBorderSides.Left;

        ConfigureStatusLabel(_cursorLabel, UiTheme.TextMuted);
        _cursorLabel.BorderSides = ToolStripStatusLabelBorderSides.Left;

        _statusBar.Height = TextRenderer.MeasureText("监控", UiTheme.FontSmall).Height + UiTheme.Scale(8);
        _statusBar.Items.AddRange(new ToolStripItem[]
        {
            _hintLabel, _taskLabel, _clockLabel, _robotLabel, _zoomLabel, _cursorLabel,
        });
        _statusBar.Resize += (_, _) => UpdateHintText();
    }

    private static void ConfigureStatusLabel(ToolStripStatusLabel label, Color color)
    {
        label.AutoSize = true;
        label.ForeColor = color;
    }

    private void BuildTopBar()
    {
        _topBar.Dock = DockStyle.Top;
        _topBar.Height = UiTheme.Scale(TopBarHeightDesign);
        _topBar.BackColor = UiTheme.Card;
        _topBar.Paint += (_, e) =>
        {
            using var pen = new Pen(UiTheme.CardBorder);
            e.Graphics.DrawLine(pen, 0, _topBar.Height - 1, _topBar.Width, _topBar.Height - 1);
        };

        // 左段：品牌。用绝对定位而不是 Dock，因为顶栏里混排了固定宽度与弹性段，
        // Dock 会让弹性段把固定段挤扁。
        var brandTitle = new Label
        {
            Text = "分拣中心 · RCS 调度仿真",
            Font = UiTheme.FontTitle,
            ForeColor = UiTheme.TextPrimary,
            BackColor = Color.Transparent,
            AutoSize = false,
            TextAlign = ContentAlignment.BottomLeft,
        };

        var brandSub = new Label
        {
            Text = "Sorting Center Simulation",
            Font = UiTheme.FontSmall,
            ForeColor = UiTheme.TextMuted,
            BackColor = Color.Transparent,
            AutoSize = false,
            TextAlign = ContentAlignment.TopLeft,
        };

        StylePrimaryButton(_runButton, "开始仿真", 84);
        StyleGhostButton(_stopButton, "停止", 60);
        StyleGhostButton(_createTaskButton, "创建任务", 84);
        StyleGhostButton(_cancelTaskButton, "取消任务", 84);

        _speedSegment.SetOptions("1×", "2×", "4×");
        _speedSegment.SetSelectedIndex(0);
        _speedSegment.SelectionChanged += (_, index) => _speedMultiplier = index switch
        {
            1 => 2,
            2 => 4,
            _ => 1,
        };

        _topBar.Controls.Add(brandTitle);
        _topBar.Controls.Add(brandSub);
        _topBar.Controls.Add(_runButton);
        _topBar.Controls.Add(_stopButton);
        _topBar.Controls.Add(_createTaskButton);
        _topBar.Controls.Add(_cancelTaskButton);
        _topBar.Controls.Add(_speedSegment);

        // 位置在 Resize 里算：DPI 与窗口宽度都会变，写死会错位。
        _topBar.Resize += (_, _) => LayoutTopBar(brandTitle, brandSub);
    }

    private void LayoutTopBar(Label brandTitle, Label brandSub)
    {
        int padding = UiTheme.Scale(20);
        int gap = UiTheme.Scale(10);

        int brandWidth = UiTheme.Scale(230);
        int centerY = _topBar.Height / 2;
        int lineHeight = UiTheme.Scale(18);

        brandTitle.SetBounds(padding, centerY - lineHeight, brandWidth, lineHeight);
        brandSub.SetBounds(padding, centerY, brandWidth, lineHeight);

        // 右侧按钮从右往左排：倍速 → 取消任务 → 创建任务 → 停止 → 开始。
        int right = _topBar.Width - padding;

        right = PlaceRight(_speedSegment, right);
        right -= gap;
        right = PlaceRight(_cancelTaskButton, right);
        right -= gap;
        right = PlaceRight(_createTaskButton, right);
        right -= gap;
        right = PlaceRight(_stopButton, right);
        right -= gap;
        _ = PlaceRight(_runButton, right);
    }

    /// <summary>把一个控件按右对齐放好，返回其左边界。</summary>
    private static int PlaceRight(Control control, int right)
    {
        int top = Math.Max((control.Parent!.Height - control.Height) / 2, 0);
        control.SetBounds(right - control.Width, top, control.Width, control.Height);
        return control.Left;
    }

    private void BuildMonitorView()
    {
        // 地图卡片：标题条 + 画布 + 图例。画布**不能**放进 CardPanel 的 Body 里
        // （容器会抢键盘消息），因此卡片只做上下两条带，中间留给直接挂在窗体上的画布。
        // 地图卡片只承载标题条，高度必须不小于标题条本身，否则内容区被压成负高度，
        // 标题会与下方内容重叠。
        _mapCard.Dock = DockStyle.Top;
        _mapCard.Height = CardPanel.MinimumHeaderHeight;
        _mapCard.MetaLabel.Width = UiTheme.Scale(220);

        // 监控页曾经在顶栏下面摆四个 KPI 卡片（产能/在线车辆/进行中任务/格口占用）。
        // 去掉了：其中三个与右侧面板、底部状态栏的数值重复，剩下的产能也不需要常驻，
        // 整条 KPI 带只会把地图往下推、挤掉视觉重心。要到统计口径请到「统计」页。

        _sidePanel.Dock = DockStyle.Right;
        _sidePanel.Width = UiTheme.Scale(SidePanelWidthDesign);
        _sidePanel.AddTab("车辆");
        _sidePanel.AddTab("任务");
        _sidePanel.AddTab("格口");
        _sidePanel.SelectionChanged += (_, _) =>
        {
            // 切页需要一套完整的视觉状态才能给车辆列表上色，因此走整条刷新链，
            // 而不是只调 RefreshSidePanel——只调它就拿不到 visualStates。
            RefreshEverything(_scenario.Fleet.GetSnapshot());
        };

        _sidePanel.RowClicked += (_, key) =>
        {
            // 只有车辆页签的行带 key，任务/格口行的点击会落到这里也无害：
            // SelectRobot 会校验该编号是否真在车队里。
            SelectRobot(key);
        };

        // 折叠按钮放在地图卡片的标题条上（地图卡片与侧栏同处监控页，
        // 按钮贴着地图区右边界，指代关系最直接）。
        _sidePanelToggle.Toggled += (_, collapsed) =>
        {
            _sidePanelCollapsed = collapsed;
            ApplySidePanelCollapsed();
        };
        _mapCard.AddHeaderControl(_sidePanelToggle);

        _mapLegend.Dock = DockStyle.Bottom;
        _mapLegend.SetItems(new[]
        {
            new MapLegend.Item("空闲", UiTheme.AgvIdle, false),
            new MapLegend.Item("载货 · 任务中", UiTheme.AgvCarrying, false),
            new MapLegend.Item("卸货", UiTheme.AgvDropping, false),
            new MapLegend.Item("死锁", UiTheme.AgvDeadlocked, false),
            new MapLegend.Item("格口空间", UiTheme.ChuteIdleFill, true),
            new MapLegend.Item("格口倾倒中", UiTheme.AgvDropping, true),
        });
        _mapLegend.SetHint("车头短线指示朝向 · 空格+左键设目的地 · 左键拖动平移");

        // 运行记录：固定高度，与地图同处左列。地图占剩余空间，高度不足时先压地图不压记录。
        // 高度按「表头 + N 行实测行高」反推，写死像素在 144 DPI 下必然算错。
        _eventCard.Dock = DockStyle.Bottom;
        _eventCard.Height = CardPanel.MinimumHeaderHeight + (EventRowHeight * EventVisibleRows) + UiTheme.Scale(10);
        _eventLog.Dock = DockStyle.Fill;
        _eventLog.BackColor = UiTheme.Card;
        _eventCard.AddContent(_eventLog);
        _eventCard.Body.Padding = new Padding(UiTheme.Scale(4), UiTheme.Scale(4), UiTheme.Scale(4), UiTheme.Scale(4));

        _eventToggle.Toggled += (_, collapsed) =>
        {
            _eventCollapsed = collapsed;
            ApplyEventCollapsed();
        };
        _eventCard.AddHeaderControl(_eventToggle);

        _canvas.Dock = DockStyle.Fill;
        _canvas.SetMap(_scenario.Map);
        ApplySiteLayers();

        _mapCard.Title = "场地布局";
        UpdateMapCardMeta();
    }

    /// <summary>按折叠状态调整右侧业务面板：折叠时只留一条窄边。</summary>
    /// <remarks>
    /// 不整块隐藏：隐藏后页面上就没有再展开的入口了。留一条窄边既腾出宽度，
    /// 又保留了「这里还有东西」的可见性。
    /// </remarks>
    private void ApplySidePanelCollapsed()
    {
        _sidePanel.Width = UiTheme.Scale(_sidePanelCollapsed ? SidePanelCollapsedWidthDesign : SidePanelWidthDesign);
        _sidePanel.Visible = true;
        _canvas.Focus();
    }

    /// <summary>按折叠状态调整运行记录高度：折叠时只保留标题条。</summary>
    private void ApplyEventCollapsed()
    {
        _eventCard.Height = _eventCollapsed
            ? CardPanel.MinimumHeaderHeight
            : CardPanel.MinimumHeaderHeight + (EventRowHeight * EventVisibleRows) + UiTheme.Scale(10);

        _eventLog.Visible = !_eventCollapsed;
        _canvas.Focus();
    }

    private void UpdateMapCardMeta()
    {
        _mapCard.Meta =
            $"{_scenario.Venue.Name} · {_scenario.Map.Rows} × {_scenario.Map.Columns} 格 · " +
            $"单格 {_scenario.Map.CellSizeMeters:0.00} m";
    }

    /// <summary>
    /// 把场地语义图层推给画布。开关状态由三个显示开关字段决定。
    /// </summary>
    /// <remarks>
    /// 读字段而不是读 <see cref="CheckBox.Checked"/>：本方法会在设置页建好之前被调用，
    /// 那时复选框一律是 false，直接把站点图层清空了。
    /// </remarks>
    private void ApplySiteLayers()
    {
        _canvas.SetSiteLayers(
            _showStations ? _scenario.Stations : StationMap.Empty,
            _showZones ? _scenario.Zones : ZoneMap.Empty,
            Array.Empty<ZoneRect>(),
            IsChuteBusy);
    }

    /// <summary>某格口当前是否有车在倾倒。供渲染层查询，每次重绘调用。</summary>
    private bool IsChuteBusy(GridPosition cell) =>
        _scenario.Stations.FindByCell(cell) is { Kind: StationKind.Drop } station
        && _busyChutes.Contains(station.Id);

    private void BuildTaskView()
    {
        _taskView.Dock = DockStyle.Fill;
        _taskView.BackColor = UiTheme.Shell;
        _taskView.Padding = new Padding(UiTheme.Scale(20), UiTheme.Scale(14), UiTheme.Scale(20), UiTheme.Scale(14));

        var container = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = UiTheme.Shell,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
        };
        container.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

        // 产能条行高必须含标题条：CardPanel 的标题条自己吃掉 54px，
        // 早前这一行只给了 52 设计像素（→78px），内容区只剩 24px，
        // 而 9pt 粗体实测行高约 26px，文字下半截就被切掉了。
        int throughputRowHeight =
            CardPanel.MinimumHeaderHeight
            + Math.Max(TextRenderer.MeasureText("完成 0 · 失败 0 · 取消 0", UiTheme.FontTitle).Height, UiTheme.Scale(26))
            + UiTheme.Scale(14);
        container.RowStyles.Add(new RowStyle(SizeType.Absolute, throughputRowHeight));
        container.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        // 产能条：一行文本 + 一行说明。
        // 「完成 N · 失败 N · 取消 N」这一行的措辞是窗口级验收脚本的读取契约
        // （tools/verify-m6-sorting.ps1 的 GetThroughput），改动前须同步脚本。
        _throughputLabel.Text = "完成 0 · 失败 0 · 取消 0";
        _throughputLabel.Font = UiTheme.FontTitle;
        _throughputLabel.ForeColor = UiTheme.TextPrimary;
        _throughputLabel.BackColor = UiTheme.Card;
        _throughputLabel.Dock = DockStyle.Fill;
        _throughputLabel.TextAlign = ContentAlignment.MiddleLeft;
        _throughputLabel.Padding = new Padding(UiTheme.Scale(14), 0, 0, 0);

        var throughputCard = new CardPanel("分拣任务 · 产能统计", "Simulated Time Based")
        {
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 0, 0, UiTheme.Scale(8)),
        };
        throughputCard.AddContent(_throughputLabel);
        throughputCard.Body.Padding = Padding.Empty;
        container.Controls.Add(throughputCard, 0, 0);

        var tableCard = new CardPanel("任务列表", "点击行可选中，再按顶栏「取消任务」")
        {
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
        };

        _taskTable.Dock = DockStyle.Fill;
        tableCard.AddContent(_taskTable);
        tableCard.Body.Padding = new Padding(0, 0, 0, 0);
        container.Controls.Add(tableCard, 0, 1);

        _taskView.Controls.Add(container);
    }

    private void BuildStatsView()
    {
        _statsView.Dock = DockStyle.Fill;
        _statsView.BackColor = UiTheme.Shell;
        _statsView.Padding = new Padding(UiTheme.Scale(20), UiTheme.Scale(14), UiTheme.Scale(20), UiTheme.Scale(14));

        var container = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = UiTheme.Shell,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
        };
        container.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        container.RowStyles.Add(new RowStyle(SizeType.Absolute, UiTheme.Scale(KpiCard.RequiredHeight + 14)));
        container.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        _statKpiArea.Dock = DockStyle.Fill;
        _statKpiArea.BackColor = UiTheme.Shell;

        var kpiRow = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 4,
            RowCount = 1,
            BackColor = UiTheme.Shell,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
        };

        for (int i = 0; i < 4; i++)
        {
            kpiRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25f));
        }

        kpiRow.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        KpiCard[] cards = { _statCompleted, _statFailed, _statCycle, _statDeadlock };
        for (int i = 0; i < cards.Length; i++)
        {
            cards[i].Dock = DockStyle.Fill;
            cards[i].Margin = new Padding(i == 0 ? 0 : UiTheme.Scale(6), 0, i == 3 ? 0 : UiTheme.Scale(6), 0);
            kpiRow.Controls.Add(cards[i], i, 0);
        }

        _statKpiArea.Controls.Add(kpiRow);
        container.Controls.Add(_statKpiArea, 0, 0);

        var body = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = UiTheme.Shell,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
        };
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, UiTheme.Scale(340)));
        body.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        var chartCard = new CardPanel("分时产能", "每 30 s 仿真时间完成的任务数")
        {
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 0, UiTheme.Scale(10), 0),
        };
        _throughputChart.Dock = DockStyle.Fill;
        _throughputChart.SetEmptyText("暂无完成记录 · 任务完成后此处出现分时产能");
        chartCard.AddContent(_throughputChart);
        body.Controls.Add(chartCard, 0, 0);

        _chuteFlowCard.Dock = DockStyle.Fill;
        _chuteFlowCard.Margin = Padding.Empty;
        _chuteFlowList.Dock = DockStyle.Fill;
        _chuteFlowList.AddTab("格口");
        _chuteFlowCard.AddContent(_chuteFlowList);
        _chuteFlowCard.Body.Padding = new Padding(0, 0, 0, 0);
        body.Controls.Add(_chuteFlowCard, 1, 0);

        container.Controls.Add(body, 0, 1);
        _statsView.Controls.Add(container);
    }

    private void BuildSettingsView()
    {
        _settingsView.Dock = DockStyle.Fill;
        _settingsView.BackColor = UiTheme.Shell;
        _settingsView.Padding = new Padding(UiTheme.Scale(20), UiTheme.Scale(14), UiTheme.Scale(20), UiTheme.Scale(14));
        _settingsView.AutoScroll = true;

        // 行高按内容实测累加，不写死绝对值。
        // 写死时「任务与显示」那张卡里第三个复选框会被裁掉——
        // 三个复选框加间距已超过原先给的高度；
        // 而三张卡片的行高各自写死，也会让卡片高度与内容多少脱钩。
        var venueCard = BuildVenueCard();
        var fleetCard = BuildFleetSettingsCard();
        var motionCard = BuildMotionSettingsCard();
        var displayCard = BuildDisplaySettingsCard();

        // 先让容器按默认尺寸完成一次布局，否则子控件的 Height 还是构造时的初始值，
        // 量出来的卡片高度会明显偏小（实测某张卡只量到 206px，内容需要 400+px）。
        _settingsView.Controls.Add(venueCard);
        _settingsView.Controls.Add(fleetCard);
        _settingsView.Controls.Add(motionCard);
        _settingsView.Controls.Add(displayCard);
        _settingsView.PerformLayout();

        // 用绝对定位纵向堆叠，理由见 RelayoutSettingsCards 的注释。
        foreach (CardPanel card in new[] { venueCard, fleetCard, motionCard, displayCard })
        {
            card.Dock = DockStyle.None;
            card.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        }

        _settingsCards = new[] { venueCard, fleetCard, motionCard, displayCard };

        // 初始先按当前量到的宽度摆一遍，真实尺寸在窗口定下来后再重排。
        RelayoutSettingsCards();

        // 卡片是绝对定位，不跟着重排就会停在旧宽度上。
        _settingsView.Resize += (_, _) => RelayoutSettingsCards();

        // 构建时窗口还没定尺寸，ClientSize 可能仍是初始值，
        // 首次可见时再按真实宽度重排一次。
        _settingsView.VisibleChanged += (_, _) =>
        {
            if (_settingsView.Visible)
            {
                RelayoutSettingsCards();
            }
        };
    }

    /// <summary>设置页三张卡片，按此顺序自上而下摆放。</summary>
    private CardPanel[] _settingsCards = Array.Empty<CardPanel>();

    /// <summary>按当前视图宽度重新摆放三张设置卡片，左对齐、宽度一致、高度按内容实测。</summary>
    /// <remarks>
    /// 走绝对定位而不是 <see cref="TableLayoutPanel"/>：后者的绝对行高必须在布局前算好，
    /// 而布局前量不到真实内容高度，正好构成死循环——结果是卡片高度与实际内容脱钩，
    /// 内容多的卡被裁、内容少的卡留一大片空白。
    /// </remarks>
    private void RelayoutSettingsCards()
    {
        if (_settingsCards.Length == 0)
        {
            return;
        }

        int available = _settingsView.ClientSize.Width - _settingsView.Padding.Horizontal;
        if (available <= 0)
        {
            return;
        }

        int cardGap = UiTheme.Scale(12);
        int y = _settingsView.Padding.Top;

        foreach (CardPanel card in _settingsCards)
        {
            card.SetBounds(_settingsView.Padding.Left, y, available, CardHeight(card));
            y = card.Bottom + cardGap;
        }
    }

    /// <summary>卡片总高（含外层 Margin），供 <see cref="TableLayoutPanel"/> 的绝对行高使用。</summary>
    /// <remarks>
    /// <para>
    /// 不能直接用 <see cref="CardPanel.Body"/> 的 <c>PreferredSize</c>：内容区是 <c>Dock=Fill</c>，
    /// 它的首选尺寸由父容器反推，不反映子控件真实需求，量出来永远是当前高度。
    /// 所以这里逐个子控件累加。
    /// </para>
    /// <para>
    /// 必须计入 <see cref="Control.Margin"/>：<c>TableLayoutPanel</c> 的绝对行高包含外边距，
    /// 漏掉这一项会让每张卡片比行高矮一截，卡片之间出现宽窄不一的缝。
    /// </para>
    /// </remarks>
    private static int CardHeight(CardPanel card)
    {
        // 先布局一次，让 AutoSize 的内容面板把高度算出来；否则量到的还是构造时的初始值。
        card.Body.PerformLayout();

        int content = 0;

        foreach (Control child in card.Body.Controls)
        {
            content += child.Height + child.Margin.Vertical;
        }

        return CardPanel.MinimumHeaderHeight + card.Body.Padding.Vertical + content + card.Margin.Vertical;
    }

    /// <summary>
    /// 场地切换卡片。四个内置场地按「由易到难」排列，切换时整份重建场景。
    /// </summary>
    /// <remarks>
    /// 换场地会清空任务表与产能统计：新场地的站点坐标不同，旧任务引用的站点
    /// 新场地里可能不存在，留着只会产生一批永远不可能完成的任务。
    /// </remarks>
    private CardPanel BuildVenueCard()
    {
        var card = new CardPanel("场地切换", "切换后重建场景，任务与统计归零")
        {
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 0, 0, UiTheme.Scale(10)),
        };

        var layout = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = false,
            BackColor = UiTheme.Card,
            Padding = new Padding(0, UiTheme.Scale(4), 0, 0),
            Margin = Padding.Empty,
        };

        _venueSegment.SetOptions(ShowcaseVenue.All.Select(v => v.Name).ToArray());
        _venueSegment.Margin = new Padding(0, 0, 0, UiTheme.Scale(8));

        // 场地说明按容器宽度自动换行，不写死宽度：
        // 写死 760 设计像素时，窗口变窄会溢出到卡片外，窗口变宽又留一大片空白。
        _venueNote.Text = ShowcaseVenue.All[0].Description;
        _venueNote.Font = UiTheme.FontSmall;
        _venueNote.ForeColor = UiTheme.TextMuted;
        _venueNote.BackColor = UiTheme.Card;
        _venueNote.AutoSize = false;
        _venueNote.Height = TextRenderer.MeasureText("国", UiTheme.FontSmall).Height * 2 + UiTheme.Scale(8);
        _venueNote.Margin = new Padding(0, 0, 0, UiTheme.Scale(4));

        layout.Controls.Add(_venueSegment);
        layout.Controls.Add(_venueNote);

        // 容器高度 = 内边距 + 分段控件 + 说明文字（含外边距）。
        // FlowLayoutPanel 不设 AutoSize 时必须自己算，不然卡片内容区会把它压扁。
        layout.Height = layout.Padding.Vertical +
            _venueSegment.Height + _venueSegment.Margin.Vertical +
            _venueNote.Height + _venueNote.Margin.Vertical;

        // 说明文字随卡片宽度伸缩：FlowLayoutPanel 不会自动让子控件填满宽度，
        // 必须在这里显式同步，否则换行位置永远是按初始宽度算的，窗口放大后右侧留白。
        layout.Resize += (_, _) =>
        {
            int available = layout.ClientSize.Width - layout.Padding.Horizontal;
            if (available > 0 && _venueNote.Width != available)
            {
                _venueNote.Width = available;
            }
        };

        card.AddContent(layout);
        return card;
    }

    /// <summary>
    /// 换场地：重建场景、重置画布与全部视图的缓存。
    /// </summary>
    /// <remarks>
    /// **不能只换地图而不换场景。** 机器人、任务、预约表都绑定在旧地图的格坐标上，
    /// 只调 <c>SetMap</c> 会让机器人继续站在一个已经不存在的格子里，
    /// 表现为「车停在墙里」或「车消失」。因此这里整份替换 <see cref="_scenario"/>。
    /// </remarks>
    private void SwitchVenue(ShowcaseVenue venue)
    {
        if (ReferenceEquals(venue, _scenario.Venue))
        {
            return;
        }

        _scenario.StopAll();

        _scenario = new SortingScenario(
            venue,
            SortingScenario.DefaultRobotCount,
            _accelerationTrackBar.Value / 10.0,
            _angularSpeedTrackBar.Value);

        _scenario.AutoIssueEnabled = _autoIssueCheck.Checked && !_isPaused;
        _scenario.ReconfigureMotion(_speedTrackBar.Value / 10.0, _accelerationTrackBar.Value / 10.0);

        // 全部缓存归零：分时产能桶、已完成计数、选中任务、事件流都指向旧场地。
        Array.Clear(_bucketCounts);
        _bucketedTaskIds.Clear();
        _busyChutes.Clear();
        _selectedTaskId = null;
        _lastFleetMarker = null;
        _eventLog.Clear();

        _canvas.SetMap(_scenario.Map);
        ApplySiteLayers();
        UpdateMapCardMeta();

        _venueNote.Text = venue.Description;
        SyncVenueSelection();

        FleetSnapshot snapshot = _scenario.Fleet.GetSnapshot();
        RefreshEverything(snapshot);

        _eventLog.Append("系统", $"切换场地 · {venue.Name} · {venue.Description}");
        _eventLog.Append(
            "系统",
            $"场地 {venue.Map.Rows}×{venue.Map.Columns} · 障碍 {venue.Map.ObstacleCount} 格 · " +
            $"上料 {_scenario.Stations.GetByKind(StationKind.Pickup).Count} 个 · " +
            $"格口 {_scenario.Stations.GetByKind(StationKind.Drop).Count} 个 · " +
            $"车辆 {_scenario.Fleet.Robots.Count} 台");

        _canvas.Focus();
    }

    private CardPanel BuildFleetSettingsCard()
    {
        var card = new CardPanel("车队", "拖动滑杆或按按钮随时增减；运行中也能改")
        {
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 0, 0, UiTheme.Scale(10)),
        };

        var stack = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = false,
            BackColor = UiTheme.Card,
            Padding = new Padding(0, UiTheme.Scale(6), 0, 0),
            Margin = Padding.Empty,
        };

        StyleGhostButton(_addRobotButton, "添加机器人", 108);
        StyleGhostButton(_removeRobotButton, "移除当前车辆", 108);

        _addRobotButton.Margin = new Padding(0, 0, UiTheme.Scale(8), UiTheme.Scale(8));
        _removeRobotButton.Margin = new Padding(0, 0, 0, UiTheme.Scale(8));

        var buttonRow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            AutoSize = false,
            BackColor = UiTheme.Card,
            Height = _addRobotButton.Height + UiTheme.Scale(8),
            Margin = Padding.Empty,
            Padding = Padding.Empty,
        };

        buttonRow.Controls.Add(_addRobotButton);
        buttonRow.Controls.Add(_removeRobotButton);

        // 车数滑杆：一次拖到目标台数，比连点按钮快得多。
        // 上限取 60：分拣中心 30×30 约 700 余可通行格，60 台仍能散开，
        // 再多就只剩「车贴车」而看不出调度行为。
        var countRow = new TableLayoutPanel
        {
            ColumnCount = 3,
            RowCount = 1,
            Height = UiTheme.Scale(40),
            BackColor = UiTheme.Card,
            Margin = new Padding(0, 0, 0, UiTheme.Scale(6)),
            Padding = Padding.Empty,
        };
        countRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, UiTheme.Scale(64)));
        countRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        countRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, UiTheme.Scale(72)));

        ConfigureTrackBar(_robotCountTrackBar, 1, MaxRobotCount, SortingScenario.DefaultRobotCount, 5);
        ConfigureValueLabel(_robotCountValueLabel);

        countRow.Controls.Add(CreateCaption("车辆数"), 0, 0);
        countRow.Controls.Add(_robotCountTrackBar, 1, 0);
        countRow.Controls.Add(_robotCountValueLabel, 2, 0);

        _fleetNote.Text = "当前操作车辆：—";
        _fleetNote.Font = UiTheme.FontSmall;
        _fleetNote.ForeColor = UiTheme.TextMuted;
        _fleetNote.BackColor = UiTheme.Card;
        _fleetNote.AutoSize = false;
        _fleetNote.Height = TextRenderer.MeasureText("国", UiTheme.FontSmall).Height * 2 + UiTheme.Scale(16);
        _fleetNote.Padding = new Padding(0, UiTheme.Scale(6), 0, 0);
        _fleetNote.Margin = Padding.Empty;

        stack.Controls.Add(countRow);
        stack.Controls.Add(buttonRow);
        stack.Controls.Add(_fleetNote);

        // 高度显式累加：Dock 之后 AutoSize 不参与尺寸计算，见 BuildDisplaySettingsCard 的同一条注解。
        stack.Height = stack.Padding.Vertical +
            countRow.Height + countRow.Margin.Vertical +
            buttonRow.Height + buttonRow.Margin.Vertical +
            _fleetNote.Height + _fleetNote.Margin.Vertical;

        stack.Resize += (_, _) =>
        {
            int available = stack.ClientSize.Width - stack.Padding.Horizontal;
            if (available > 0 && _fleetNote.Width != available)
            {
                _fleetNote.Width = available;
            }
        };

        card.AddContent(stack);
        return card;
    }

    private CardPanel BuildMotionSettingsCard()
    {
        var card = new CardPanel("仿真参数", "改动立即生效，不打断正在执行的任务")
        {
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 0, 0, UiTheme.Scale(10)),
        };

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            ColumnCount = 3,
            RowCount = 3,
            BackColor = UiTheme.Card,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, UiTheme.Scale(84)));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, UiTheme.Scale(86)));

        // 行高与整表高度都要显式给：TableLayoutPanel 放在 Dock=Fill 的内容区里
        // 不会自己撑开，不给高度会得到一张 0 高的表，三行内容全部叠在一起。
        for (int i = 0; i < 3; i++)
        {
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, UiTheme.Scale(44)));
        }

        layout.Height = UiTheme.Scale(44) * 3;

        ConfigureTrackBar(_speedTrackBar,
            (int)(MinSpeedMps * 10), (int)(MaxSpeedLimitMps * 10),
            (int)(RobotDefaults.MaxSpeedMps * 10), 5);
        ConfigureTrackBar(_accelerationTrackBar,
            (int)(MinAccelerationMps2 * 10), (int)(MaxAccelerationLimitMps2 * 10),
            (int)(SortingScenario.DefaultAccelerationMps2 * 10), 10);
        ConfigureTrackBar(_angularSpeedTrackBar,
            (int)MinAngularSpeedDegPerSec, (int)MaxAngularSpeedDegPerSec,
            (int)SortingScenario.DefaultAngularSpeedDegPerSec, 30);

        ConfigureValueLabel(_speedValueLabel);
        ConfigureValueLabel(_accelerationValueLabel);
        ConfigureValueLabel(_angularSpeedValueLabel);

        layout.Controls.Add(CreateCaption("最高速度"), 0, 0);
        layout.Controls.Add(_speedTrackBar, 1, 0);
        layout.Controls.Add(_speedValueLabel, 2, 0);

        layout.Controls.Add(CreateCaption("加速度"), 0, 1);
        layout.Controls.Add(_accelerationTrackBar, 1, 1);
        layout.Controls.Add(_accelerationValueLabel, 2, 1);

        layout.Controls.Add(CreateCaption("角速度"), 0, 2);
        layout.Controls.Add(_angularSpeedTrackBar, 1, 2);
        layout.Controls.Add(_angularSpeedValueLabel, 2, 2);

        card.AddContent(layout);
        UpdateMotionValueLabels();
        return card;
    }

    private CardPanel BuildDisplaySettingsCard()
    {
        var card = new CardPanel("任务与显示", "自动补单关闭后只跑队列里已有的任务")
        {
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
        };

        // 复选框与说明文字放在同一个容器里。
        // 早前把两者分别 AddContent 到内容区：内容区是 Dock=Fill，
        // 两个 Dock=Top 的兄弟控件会争同一条顶边、互相覆盖，说明文字整个消失。
        var stack = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = false,
            BackColor = UiTheme.Card,
            Padding = new Padding(0, UiTheme.Scale(6), 0, 0),
            Margin = Padding.Empty,
        };

        ConfigureCheckBox(_autoIssueCheck, "自动补单", isChecked: true);
        ConfigureCheckBox(_showZoneCheck, "显示业务区域框", _showZones);
        ConfigureCheckBox(_showLabelCheck, "显示上料站与格口", _showStations);

        var note = new Label
        {
            Text = "区域与通道当前只用于展示，不参与寻路代价、限速或禁入。\r\n" +
                   "格口容量与电量模型尚未实现，统计页对应指标不显示推算值。",
            Font = UiTheme.FontSmall,
            ForeColor = UiTheme.TextMuted,
            BackColor = UiTheme.Card,
            AutoSize = false,
            Height = TextRenderer.MeasureText("国", UiTheme.FontSmall).Height * 2 + UiTheme.Scale(16),
            Padding = new Padding(0, UiTheme.Scale(10), 0, 0),
            Margin = Padding.Empty,
        };

        stack.Controls.Add(_autoIssueCheck);
        stack.Controls.Add(_showZoneCheck);
        stack.Controls.Add(_showLabelCheck);
        stack.Controls.Add(note);

        // 高度显式累加：FlowLayoutPanel 设了 Dock 之后 AutoSize 不参与尺寸计算，
        // 光靠 AutoSize 会得到一个不确定的高度，卡片据此算行高就会偏。
        stack.Height = stack.Padding.Vertical + note.Height + note.Margin.Vertical;
        foreach (CheckBox box in new[] { _autoIssueCheck, _showZoneCheck, _showLabelCheck })
        {
            stack.Height += box.Height + box.Margin.Vertical;
        }

        // 说明文字宽度跟容器同步，换行位置才不会算错。
        stack.Resize += (_, _) =>
        {
            int available = stack.ClientSize.Width - stack.Padding.Horizontal;
            if (available > 0 && note.Width != available)
            {
                note.Width = available;
            }
        };

        card.AddContent(stack);
        return card;
    }

    private static void ConfigureTrackBar(TrackBar bar, int min, int max, int value, int tickFrequency)
    {
        bar.Minimum = min;
        bar.Maximum = max;

        // 不画刻度点：TrackBar 的 TickFrequency 控制的是刻度间距，
        // 取值偏小会在整条轨道上铺满小点（截图里那排密点就是这么来的），
        // 而滑块本身已经由右侧数值标签给出精确读数，不需要刻度辅助。
        bar.TickStyle = TickStyle.None;
        bar.TickFrequency = Math.Max(tickFrequency, 1);

        bar.SmallChange = 1;
        bar.LargeChange = Math.Max((max - min) / 10, 1);
        bar.AutoSize = false;
        bar.Height = UiTheme.Scale(26);
        bar.Dock = DockStyle.Fill;
        bar.Margin = new Padding(0, UiTheme.Scale(9), UiTheme.Scale(8), UiTheme.Scale(9));
        bar.Value = Math.Clamp(value, min, max);
    }

    private static void ConfigureValueLabel(Label label)
    {
        label.AutoSize = false;
        label.Dock = DockStyle.Fill;
        label.TextAlign = ContentAlignment.MiddleLeft;
        label.Font = UiTheme.FontBody;
        label.ForeColor = UiTheme.TextPrimary;
        label.BackColor = UiTheme.Card;
        label.Margin = Padding.Empty;
    }

    private static void ConfigureCheckBox(CheckBox box, string text, bool isChecked)
    {
        box.Text = text;
        box.Checked = isChecked;

        // 宽高按实测文字给足：写死 300×32 时，144 DPI 下 9pt 正文实测行高约 24px，
        // 「显示上料站与格口」这类较长文案会顶破控件边界，表现为文字被裁一半。
        box.AutoSize = false;
        box.Width = TextRenderer.MeasureText(text, UiTheme.FontBody).Width + UiTheme.Scale(40);
        box.Height = TextRenderer.MeasureText(text, UiTheme.FontBody).Height + UiTheme.Scale(12);
        box.Font = UiTheme.FontBody;
        box.ForeColor = UiTheme.TextPrimary;
        box.BackColor = UiTheme.Card;
        box.FlatStyle = FlatStyle.System;
        box.Margin = new Padding(0, 0, 0, UiTheme.Scale(4));
    }

    private static Label CreateCaption(string text) => new()
    {
        Text = text,
        AutoSize = false,
        Dock = DockStyle.Fill,
        TextAlign = ContentAlignment.MiddleLeft,
        Font = UiTheme.FontBody,
        ForeColor = UiTheme.SectionTitle,
        BackColor = UiTheme.Card,
        Margin = Padding.Empty,
    };

    /// <summary>
    /// 把所有控件挂到窗体上。
    /// </summary>
    /// <remarks>
    /// **Dock 按逆 z-order 处理：后加入的控件先停靠。** 因此这里的加入顺序是
    /// 停靠顺序的完全反转，目标停靠顺序为
    /// statusBar(Bottom) → topBar(Top) → rail(Left)
    /// → [四个视图容器争夺 Fill] → 监控页的 kpiArea(Top) → sidePanel(Right)
    /// → mapLegend(Bottom) → mapCard(Top) → canvas(剩余)。
    /// <para>
    /// 四个 Fill 控件必须最先加入（最后停靠），靠 Visible 互斥；
    /// <see cref="Control.Visible"/> 为 false 的控件不参与 Dock 布局，
    /// 因此不会出现「某个隐藏视图吃掉了画布空间」。
    /// </para>
    /// </remarks>
    private void AssembleControls()
    {
        // Fill 层（最后停靠，最先加入）
        Controls.Add(_canvas);
        Controls.Add(_taskView);
        Controls.Add(_statsView);
        Controls.Add(_settingsView);

        // 监控页的外围带
        Controls.Add(_mapCard);
        Controls.Add(_eventCard);
        Controls.Add(_mapLegend);
        Controls.Add(_sidePanel);

        // 外壳
        Controls.Add(_rail);
        Controls.Add(_topBar);
        Controls.Add(_statusBar);

        _taskView.Visible = false;
        _statsView.Visible = false;
        _settingsView.Visible = false;
    }

    // ---------------------------------------------------------------- 事件接线

    private void WireEvents()
    {
        _canvas.ViewChanged += (_, _) => UpdateViewStatus();
        _canvas.HoveredCellChanged += (_, e) => UpdateCursorStatus(e);
        _canvas.CellClicked += (_, e) => HandleCellClicked(e);
        _canvas.CancelRequested += (_, _) => CancelAllDestinations();

        _canvas.ManualControlChanged += (_, e) => HandleManualControl(e);
        _addRobotButton.Click += (_, _) => AddRobot();
        _removeRobotButton.Click += (_, _) => RemoveActiveRobot();

        // 滑杆只在用户松手后生效（MouseUp / KeyUp），拖动过程中不逐步增减：
        // 一次拖动会经过十几个中间值，逐步增减会让车队在一帧内反复重建。
        _robotCountTrackBar.MouseUp += (_, _) => ApplyRobotCount(_robotCountTrackBar.Value);
        _robotCountTrackBar.KeyUp += (_, _) => ApplyRobotCount(_robotCountTrackBar.Value);
        _robotCountTrackBar.ValueChanged += (_, _) =>
            _robotCountValueLabel.Text = $"{_robotCountTrackBar.Value} 台";

        _simulationTimer.Interval = RenderIntervalMs;
        _simulationTimer.Tick += (_, _) => AdvanceSimulation();

        _runButton.Click += (_, _) => ToggleRun();
        _stopButton.Click += (_, _) => StopAll();
        _createTaskButton.Click += (_, _) => CreateTask();
        _cancelTaskButton.Click += (_, _) => CancelSelectedTask();

        _taskTable.TaskSelected += (_, taskId) => _selectedTaskId = taskId;

        _speedTrackBar.ValueChanged += (_, _) => ApplyMotionConfiguration();
        _accelerationTrackBar.ValueChanged += (_, _) => ApplyMotionConfiguration();
        _angularSpeedTrackBar.ValueChanged += (_, _) => ApplyMotionConfiguration();

        _autoIssueCheck.CheckedChanged += (_, _) =>
        {
            _scenario.AutoIssueEnabled = _autoIssueCheck.Checked;
            _eventLog.Append("参数", _autoIssueCheck.Checked ? "自动补单已开启" : "自动补单已关闭");
        };

        _showZoneCheck.CheckedChanged += (_, _) =>
        {
            _showZones = _showZoneCheck.Checked;
            ApplySiteLayers();
            _eventLog.Append("参数", _showZones ? "业务区域框已显示" : "业务区域框已隐藏");
        };

        _showLabelCheck.CheckedChanged += (_, _) =>
        {
            _showStations = _showLabelCheck.Checked;
            ApplySiteLayers();
            _eventLog.Append("参数", _showStations ? "站点图层已显示" : "站点图层已隐藏");
        };

        _venueSegment.SelectionChanged += (_, index) => SwitchVenue(ShowcaseVenue.All[index]);
    }

    // ---------------------------------------------------------------- 视图切换

    private void SwitchView(int index)
    {
        if (index < 0 || index > ViewSettings)
        {
            return;
        }

        _activeView = index;

        bool monitor = index == ViewMonitor;
        _canvas.Visible = monitor;
        _sidePanel.Visible = monitor;
        _mapCard.Visible = monitor;
        _mapLegend.Visible = monitor;
        _eventCard.Visible = monitor;

        _taskView.Visible = index == ViewTasks;
        _statsView.Visible = index == ViewStats;
        _settingsView.Visible = index == ViewSettings;

        _rail.Select(index);

        if (monitor)
        {
            // 切回监控页时画布可能因隐藏而丢失焦点，W/A/D 会失效。
            _canvas.Focus();
        }

        if (index == ViewStats)
        {
            RefreshStats(_scenario.Fleet.GetSnapshot());
        }
    }

    private void ToggleRun()
    {
        _isPaused = !_isPaused;
        _scenario.AutoIssueEnabled = !_isPaused && _autoIssueCheck.Checked;

        UpdateRunButton();
        _eventLog.Append("系统", _isPaused ? "仿真已暂停 · 车辆就地停驻" : "仿真已继续");
        _canvas.Focus();
    }

    private void UpdateRunButton()
    {
        _runButton.Text = _isPaused ? "继续仿真" : "暂停仿真";
        _runButton.BackColor = _isPaused ? UiTheme.Accent : UiTheme.Mix(UiTheme.Accent, UiTheme.Card, 0.12);
    }

    private void StopAll()
    {
        _scenario.StopAll();
        _canvas.UpdatePathOverlay(null, null);
        _eventLog.Append("系统", "停止 · 全部车辆目标已清除，位姿保留");
        _canvas.Focus();
    }

    private void CancelAllDestinations()
    {
        _scenario.StopAll();
        _canvas.UpdatePathOverlay(null, null);
        _eventLog.Append("系统", "已取消全部目的地");
        _canvas.Focus();
    }

    // ---------------------------------------------------------------- 手工操作

    private void CreateTask()
    {
        try
        {
            string taskId = _scenario.IssueManualTask();
            _eventLog.Append("任务", $"{taskId} 创建 · 等待派车");
        }
        catch (ArgumentException ex)
        {
            _eventLog.Append("警示", $"创建任务被拒绝 · {ex.Message}");
        }
        catch (InvalidOperationException ex)
        {
            _eventLog.Append("警示", $"创建任务被拒绝 · {ex.Message}");
        }

        _canvas.Focus();
    }

    private void CancelSelectedTask()
    {
        string? taskId = _selectedTaskId;

        if (taskId is null)
        {
            _eventLog.Append("警示", "未选中任务 · 先在任务页点击一行");
            return;
        }

        bool cancelled = _scenario.CancelTask(taskId);
        _eventLog.Append(
            cancelled ? "任务" : "警示",
            cancelled ? $"{taskId} 已取消 · 车辆释放" : $"{taskId} 无法取消 · 已终态");
    }

    /// <summary>
    /// 人工点目的地：优先走**直线直连**（快速复位），走不通再退回自动逐格导航。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 触发条件是「空格 + 左键」，普通左键留给拖动平移。
    /// </para>
    /// <para>
    /// **为什么先试直连**：这是人工介入的主要用途——某台车卡住、偏了目标、
    /// 或需要迅速把它摆开让出通道。此时让它按格子绕路既慢又不合直觉，
    /// 而沿直线开过去就是操作者心里想的那件事。
    /// </para>
    /// <para>
    /// **为什么直连失败要自动退回逐格导航**：直连要求「沿途所有格空闲」，
    /// 而在繁忙场景里这个条件经常不成立。此时直接拒绝会让用户觉得点了没反应；
    /// 退回自动调度至少能保证车最终到达，只是可能绕路。
    /// 事件流会写清走了哪条通道，操作者能看出差别。
    /// </para>
    /// <para>
    /// **自动调度本身完全不受影响**：直连只在这条人工通道上发生，
    /// 所有由调度器派发的行驶仍然逐格走 A* 路径。
    /// </para>
    /// </remarks>
    private void HandleCellClicked(GridCellEventArgs e)
    {
        if (e.Cell is not { } cell)
        {
            return;
        }

        string? robotId = ActiveRobotId;
        if (robotId is null)
        {
            return;
        }

        if (!_scenario.Map.IsWalkable(cell))
        {
            _canvas.UpdatePathOverlay(null, null);
            _eventLog.Append("警示", $"目的地 {cell.Row}行{cell.Column}列 不可通行，已拒绝");
            return;
        }

        // 先试人工直连（直线开过去）。
        if (_scenario.Fleet.StartManualDirectMove(robotId, cell, out string? blockedReason))
        {
            _canvas.UpdatePathOverlay(null, cell);
            _eventLog.Append("输入", $"{robotId} 人工直连 → {cell.Row}行{cell.Column}列");
            _canvas.Focus();
            return;
        }

        // 直连不可行（沿途有车/障碍、或车正在运动）：退回自动逐格导航。
        _scenario.Fleet.SetGoal(robotId, cell);
        _canvas.UpdatePathOverlay(null, cell);
        _eventLog.Append(
            "任务",
            $"{robotId} 逐格导航 → {cell.Row}行{cell.Column}列（直连不可用：{blockedReason}）");
        _canvas.Focus();
    }

    /// <summary>
    /// 添加一台机器人：落在最近的空闲待命格（无空位退到全图空格），自动编号并切换为当前操作车辆。
    /// </summary>
    /// <remarks>
    /// 加车失败的唯一现实原因是场地坐满了。这类失败必须写进事件流——静默失败会让用户
    /// 反复点按钮却不知道为什么没反应。
    /// </remarks>
    private void AddRobot()
    {
        try
        {
            string robotId = _scenario.AddRobot();
            _activeRobotId = robotId;

            FleetSnapshot snapshot = _scenario.Fleet.GetSnapshot();
            RefreshEverything(snapshot);
            SyncRobotCountControls(snapshot.Robots.Count);

            AgvSnapshot? added = snapshot.Robots.FirstOrDefault(r => r.RobotId == robotId);
            string where = added is { } a ? $"（{a.Cell.Row}行{a.Cell.Column}列）" : string.Empty;

            _eventLog.Append("系统", $"已添加 {robotId}{where} · 车队共 {snapshot.Robots.Count} 台");
            _canvas.Focus();
        }
        catch (ArgumentException ex)
        {
            _eventLog.Append("警示", $"添加机器人被拒绝 · {ex.Message}");
        }
        catch (InvalidOperationException ex)
        {
            _eventLog.Append("警示", $"添加机器人被拒绝 · {ex.Message}");
        }
    }

    /// <summary>
    /// 移除当前操作车辆。若有任务在身，任务会被标为失败而不是静默丢弃。
    /// </summary>
    /// <remarks>
    /// 移除后把当前操作车辆让给剩余车的编号最小者：不让它悬空，否则下次按键
    /// 会落到一个已被删掉的编号上，表现为「按键没反应」。
    /// </remarks>
    private void RemoveActiveRobot()
    {
        string? robotId = ActiveRobotId;
        if (robotId is null)
        {
            _eventLog.Append("警示", "移除被拒绝 · 车队为空");
            return;
        }

        if (_scenario.Fleet.Robots.Count <= 1)
        {
            _eventLog.Append("警示", "移除被拒绝 · 至少保留一台车");
            return;
        }

        try
        {
            bool removed = _scenario.RemoveRobot(robotId);
            if (!removed)
            {
                _eventLog.Append("警示", $"移除被拒绝 · 未找到 {robotId}");
                return;
            }

            _activeRobotId = _scenario.Fleet.Robots.FirstOrDefault()?.RobotId;

            FleetSnapshot snapshot = _scenario.Fleet.GetSnapshot();
            RefreshEverything(snapshot);
            SyncRobotCountControls(snapshot.Robots.Count);

            _eventLog.Append("系统", $"已移除 {robotId} · 车队剩 {snapshot.Robots.Count} 台");
            _canvas.Focus();
        }
        catch (ArgumentException ex)
        {
            _eventLog.Append("警示", $"移除被拒绝 · {ex.Message}");
        }
        catch (InvalidOperationException ex)
        {
            _eventLog.Append("警示", $"移除被拒绝 · {ex.Message}");
        }
    }

    /// <summary>
    /// 把车队车辆数调整到目标值：少则撤、多则增。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 撤车顺序**从编号最大的开始**：撤走最新加入的车比撤走老车更符合直觉
    /// （用户刚加的那台通常就是试用的），也避免「撤走正在干活的 R01」这种意外。
    /// </para>
    /// <para>
    /// 减车**保留至少一台**：空车队会让键盘与点目的地都无处可落。
    /// </para>
    /// </remarks>
    private void ApplyRobotCount(int targetCount)
    {
        int current = _scenario.Fleet.Robots.Count;
        if (targetCount == current)
        {
            return;
        }

        int added = 0;
        int removed = 0;

        while (_scenario.Fleet.Robots.Count < targetCount)
        {
            try
            {
                string robotId = _scenario.AddRobot();
                _activeRobotId = robotId;
                added++;
            }
            catch (InvalidOperationException)
            {
                // 场地已满：停在当前数量，如实告知而不是静默截断。
                _eventLog.Append("警示", $"场地已无可用的空闲格，车队停在 {_scenario.Fleet.Robots.Count} 台");
                break;
            }
        }

        while (_scenario.Fleet.Robots.Count > targetCount && _scenario.Fleet.Robots.Count > 1)
        {
            // 从编号最大的开始撤。
            string victim = _scenario.Fleet.Robots
                .OrderByDescending(r => r.RobotId, StringComparer.Ordinal)
                .First()
                .RobotId;

            if (!_scenario.RemoveRobot(victim))
            {
                break;
            }

            removed++;
        }

        // 当前操作车辆可能已被撤掉，重新兜底一次。
        if (ActiveRobotId is null)
        {
            _activeRobotId = _scenario.Fleet.Robots.FirstOrDefault()?.RobotId;
        }

        FleetSnapshot snapshot = _scenario.Fleet.GetSnapshot();
        RefreshEverything(snapshot);

        // 滑杆回填到实际数量：目标值与现实不符时（场地满、至少留一台）必须让控件说实话。
        SyncRobotCountControls(snapshot.Robots.Count);

        _eventLog.Append("系统", $"车队调整 · 增 {added} 撤 {removed} · 现有 {snapshot.Robots.Count} 台");
        _canvas.Focus();
    }

    /// <summary>把车数滑杆与读数同步到给定数量。</summary>
    /// <remarks>
    /// 三个入口（滑杆、加车按钮、拨车按钮）共用这一个同步点，否则控件显示与实际车队会分叉。
    /// </remarks>
    private void SyncRobotCountControls(int count)
    {
        int clamped = Math.Clamp(count, _robotCountTrackBar.Minimum, _robotCountTrackBar.Maximum);

        if (_robotCountTrackBar.Value != clamped)
        {
            _robotCountTrackBar.Value = clamped;
        }

        _robotCountValueLabel.Text = $"{count} 台";
    }

    /// <summary>把某台车设为当前操作车辆。由侧栏车辆行点击触发。</summary>
    /// <remarks>
    /// 必须立刻刷新整条链而不只是提示文字：选中框画在画布上，
    /// 只改字段的话要等下一个定时器 tick 才看到方框跟着走，手感像「点了没反应」。
    /// </remarks>
    private void SelectRobot(string robotId)
    {
        if (!_scenario.Fleet.Robots.Any(r => r.RobotId == robotId))
        {
            return;
        }

        _activeRobotId = robotId;
        RefreshEverything(_scenario.Fleet.GetSnapshot());
        _eventLog.Append("输入", $"当前操作车辆切换为 {robotId}");
        _canvas.Focus();
    }

    /// <summary>刷新车队卡片上的「当前操作车辆」提示。</summary>
    private void UpdateFleetNote()
    {
        string? robotId = ActiveRobotId;
        _fleetNote.Text = robotId is null
            ? "当前操作车辆：—（车队为空）"
            : $"当前操作车辆：{robotId}（点击右侧车辆列表可切换）\r\n" +
              "键盘 W/A/D 与空格+左键只作用于这一台";
    }

    /// <summary>
    /// 当前操作车辆编号。未选或所选车已不存在时退到编号最小的车。
    /// </summary>
    private string? ActiveRobotId
    {
        get
        {
            if (_activeRobotId is { } id && _scenario.Fleet.Robots.Any(r => r.RobotId == id))
            {
                return id;
            }

            return _scenario.Fleet.Robots.FirstOrDefault()?.RobotId;
        }
    }

    // ---------------------------------------------------------------- 手动键控

    /// <summary>
    /// 手动控制键按下/抬起。
    /// </summary>
    /// <remarks>
    /// <para>
    /// **速度控制（rate control）**：按一下给一个最小步长，按住则在上一条指令执行完之后
    /// 继续追加同样的一步。有效角速度 = 步长 ÷ 该步耗时，而步耗时由角速度滑杆决定，
    /// 因此把滑杆调到 30°/s、步长 15° 时，按住 1 秒正好转 30°。
    /// </para>
    /// <para>
    /// **为什么必须等上一条执行完**：单槽覆盖语义下每条新指令都会 <c>Rotation.Reset()</c> /
    /// <c>LinearMotion.Reset()</c>。若按住期间每帧都下发，转向会被反复重置在原地抖动，
    /// 前进则永远停在初速。这是本项目最容易踩的一个坑，注释留在
    /// <see cref="RobotCommand"/> 与 <see cref="AgvRobot.PutCommand"/> 两处。
    /// </para>
    /// <para>
    /// 松开转向时立刻 <see cref="FleetSimulation.StopRobot"/>：不这么做，车会把已下发的
    /// 剩余角度转完，手感变成「按一下等它自己转完」。前进不打断——它下发的是整段预约内的
    /// 一条位移，让车自然减速停下比突然清零更接近真机。
    /// </para>
    /// </remarks>
    private void HandleManualControl(ManualControlEventArgs e)
    {
        string? robotId = ActiveRobotId;
        if (robotId is null)
        {
            return;
        }

        if (e.IsPressed)
        {
            if (!_heldManualActions.Add(e.Action))
            {
                return;
            }

            ApplyManualStep(robotId, e.Action);
            return;
        }

        if (!_heldManualActions.Remove(e.Action))
        {
            return;
        }

        if (e.Action != ManualControlAction.Forward)
        {
            _scenario.Fleet.StopRobot(robotId);
            _eventLog.Append("输入", $"{robotId} · {DescribeManualAction(e.Action)} 停");
        }
    }

    /// <summary>按住期间的追加动作。由仿真推进节拍驱动，且只在上一条指令执行完之后才追加。</summary>
    private void RepeatHeldManualActions()
    {
        if (_heldManualActions.Count == 0)
        {
            return;
        }

        string? robotId = ActiveRobotId;
        if (robotId is null)
        {
            return;
        }

        // 上一段还没走完就再下发，等于把速度清零重来。必须等它空闲。
        AgvRobot? robot = _scenario.Fleet.Robots.FirstOrDefault(r => r.RobotId == robotId);
        if (robot is null || !robot.IsIdle)
        {
            return;
        }

        foreach (ManualControlAction action in _heldManualActions.OrderBy(a => (int)a))
        {
            ApplyManualStep(robotId, action);
            break;
        }
    }

    private void ApplyManualStep(string robotId, ManualControlAction action)
    {
        if (action == ManualControlAction.Forward)
        {
            ApplyManualForward(robotId);
            return;
        }

        ApplyManualTurn(robotId, action);
    }

    /// <summary>前进：按当前最高速度估一段行程，交给 Core 整段预约后一次下发。</summary>
    /// <remarks>
    /// 朝向不在 8 个格方向内时会被 Core 拒绝。此时给出「要转多少度」而不是
    /// 「无法前进」——后者对操作者毫无帮助，前者一句话就能照着做。
    /// </remarks>
    private void ApplyManualForward(string robotId)
    {
        double speed = _speedTrackBar.Value / 10.0;
        double maxDistance = Math.Max(_scenario.Map.CellSizeMeters, speed * ManualForwardRunSeconds);

        if (_scenario.Fleet.PutManualForwardRun(robotId, maxDistance, out double grantedMeters))
        {
            _eventLog.Append("输入", $"{robotId} · 前进 {grantedMeters:0.00} m");
            return;
        }

        if (!_scenario.Fleet.IsManualHeadingAligned(robotId, out double suggestedTurn))
        {
            _eventLog.Append(
                "警示",
                $"{robotId} · 车头未对准格方向，先转 {suggestedTurn:+0;-0;0}° 才能直行");
            return;
        }

        _eventLog.Append("警示", $"{robotId} · 前方无空余格，前进被拒绝");
    }

    private void ApplyManualTurn(string robotId, ManualControlAction action)
    {
        double degrees = action == ManualControlAction.TurnLeft
            ? -ManualTurnStepDegrees
            : ManualTurnStepDegrees;

        // 转向不占新格，但必须走手动通道：它会清掉调度计划，避免自动循迹与手动操作对打。
        if (_scenario.Fleet.PutManualCommand(robotId, new RobotCommand.Turn(degrees), out _))
        {
            _eventLog.Append(
                "输入",
                $"{robotId} · {(degrees < 0 ? "左转" : "右转")} {Math.Abs(degrees):0}°");
        }
    }

    private static string DescribeManualAction(ManualControlAction action) => action switch
    {
        ManualControlAction.Forward => "前进",
        ManualControlAction.TurnLeft => "左转",
        ManualControlAction.TurnRight => "右转",
        _ => action.ToString(),
    };

    private void ApplyMotionConfiguration()
    {
        double speed = _speedTrackBar.Value / 10.0;
        double acceleration = _accelerationTrackBar.Value / 10.0;
        double angular = _angularSpeedTrackBar.Value;

        UpdateMotionValueLabels();

        _scenario.ReconfigureMotion(speed, acceleration);
        _scenario.ReconfigureRotation(angular);

        _eventLog.Append(
            "参数",
            $"速度 {speed:0.0} m/s · 加速度 {acceleration:0.0} m/s² · 角速度 {angular:0}°/s");
    }

    private void UpdateMotionValueLabels()
    {
        _speedValueLabel.Text = $"{_speedTrackBar.Value / 10.0:0.0} m/s";
        _accelerationValueLabel.Text = $"{_accelerationTrackBar.Value / 10.0:0.0} m/s²";
        _angularSpeedValueLabel.Text = $"{_angularSpeedTrackBar.Value} °/s";
    }

    // ---------------------------------------------------------------- 仿真推进

    private void AdvanceSimulation()
    {
        if (IsDisposed || _isPaused)
        {
            return;
        }

        // 定时器只保证「至少间隔 33ms」，不保证准时。按**实测经过时间**补算步数，
        // 而不是按常量 33ms 推算：后者会让仿真时间与真实时间不等速，
        // 所有「速度」验收都变成在不准的尺子上测量。
        long now = Stopwatch.GetTimestamp();
        double elapsedSeconds = _lastTickTimestamp == 0
            ? RenderIntervalMs / 1000.0
            : (now - _lastTickTimestamp) / (double)Stopwatch.Frequency;
        _lastTickTimestamp = now;

        int baseTicks = _clock.Advance(elapsedSeconds);
        int ticks = Math.Min(baseTicks * _speedMultiplier, MaxCatchUpTicksPerLoop);

        for (int i = 0; i < ticks; i++)
        {
            _scenario.Step();
        }

        // 按住手动键时按节拍追加动作。放在 Step 之后：本帧的位姿已经推进完，
        // 追加的位移与转向基于最新的位置与朝向，不会滞后一帧。
        RepeatHeldManualActions();

        RefreshEverything(_scenario.Fleet.GetSnapshot());
    }

    /// <summary>把当前快照刷到所有视图。切页不会中断刷新，因此在任务页也能看到任务推进。</summary>
    private void RefreshEverything(FleetSnapshot snapshot)
    {
        UpdateBusyChutes();
        BucketCompletedTasks();

        Dictionary<string, AgvVisualState> visualStates = ResolveVisualStates(snapshot);
        _canvas.UpdateFleetSnapshot(snapshot.Robots, visualStates, ActiveRobotId);
        RefreshPathOverlay(snapshot);

        RefreshSidePanel(snapshot, visualStates);
        RefreshStatus(snapshot, visualStates);
        UpdateFleetNote();

        if (_activeView == ViewTasks)
        {
            RefreshTaskTable(snapshot);
            RefreshThroughputBar(snapshot);
        }

        if (_activeView == ViewStats)
        {
            RefreshStats(snapshot);
        }

        LogStateChanges(snapshot);
    }

    /// <summary>
    /// 收集正在倾倒的格口编号，供地图格口着色与「格口占用」KPI 使用。
    /// </summary>
    /// <remarks>
    /// 只收 <see cref="TaskState.Dropping"/>，不收 <see cref="TaskState.Picking"/>：
    /// 本集合的语义是「哪个<b>格口</b>正在被占用」，上料站不是格口，
    /// 混进来会让「格口占用 2/4」在上料阶段就虚高。
    /// 车身颜色那边的黄色语义更宽（含上货），两处口径不同是刻意的。
    /// </remarks>
    private void UpdateBusyChutes()
    {
        _busyChutes.Clear();

        foreach (SortingTask task in _scenario.Dispatcher.Tasks)
        {
            if (task.State == TaskState.Dropping)
            {
                _busyChutes.Add(task.DropStationId);
            }
        }
    }

    /// <summary>
    /// 把「调度状态 + 任务状态」合并成四种视觉状态。
    /// </summary>
    /// <remarks>
    /// <para>
    /// **必须两路合并，只看一路一定错。** 调度状态（<see cref="DispatchState"/>）描述的是
    /// 「车能不能走」，它没有「载货」「卸货」这两个概念；而那两者是任务状态。
    /// 反过来只看任务状态又分不出「死锁」——任务仍停在「去卸货」，车却卡住了。
    /// </para>
    /// <para>
    /// 优先级：死锁 &gt; 卸货 &gt; 载货 &gt; 空闲。
    /// 死锁最优先是因为它是唯一需要人立刻介入的状态，被别的颜色盖掉就失去意义。
    /// </para>
    /// </remarks>
    private Dictionary<string, AgvVisualState> ResolveVisualStates(FleetSnapshot snapshot)
    {
        // 车 → 它在身的任务。任务表里一台车最多一个非终态任务（MaxTasksPerRobot=1）。
        var taskByRobot = new Dictionary<string, SortingTask>(StringComparer.Ordinal);
        foreach (SortingTask task in _scenario.Dispatcher.Tasks)
        {
            if (task.IsTerminal || task.AssignedRobotId is not { } robotId)
            {
                continue;
            }

            taskByRobot[robotId] = task;
        }

        var states = new Dictionary<string, AgvVisualState>(snapshot.Robots.Count, StringComparer.Ordinal);

        foreach (AgvSnapshot robot in snapshot.Robots)
        {
            states[robot.RobotId] = ResolveVisualState(robot, taskByRobot.GetValueOrDefault(robot.RobotId));
        }

        return states;
    }

    private static AgvVisualState ResolveVisualState(AgvSnapshot robot, SortingTask? task)
    {
        // 死锁优先：恢复中与恢复失败都是「这台车已经卡住」，必须红色。
        if (robot.State is DispatchState.Recovering or DispatchState.DeadlockRecoveryFailed)
        {
            return AgvVisualState.Deadlocked;
        }

        if (task is null)
        {
            return AgvVisualState.Idle;
        }

        // 上货与卸货都是「停在站台上做装载动作」，视觉上用同一种颜色：
        // 两者都是任务里的静止作业段，分开上色只会让人以为有两种不同作业，
        // 而实际差别（取货 / 倾倒）已经由车所在站点表达。
        if (task.State is TaskState.Picking or TaskState.Dropping)
        {
            return AgvVisualState.Dropping;
        }

        // 剩下的一切「任务在身但不在站台作业」的阶段都算载货：
        // 去上货、去卸货、回流中都是同一个视觉语义——车被占着、正在跑。
        return AgvVisualState.Carrying;
    }

    /// <summary>把「刚刚完成」的任务计入分时桶。同一任务只计一次。</summary>
    private void BucketCompletedTasks()
    {
        double now = _scenario.SimulatedSeconds;
        int newestBucket = (int)(now / ThroughputBucketSeconds);

        foreach (SortingTask task in _scenario.Dispatcher.Tasks)
        {
            if (task.State != TaskState.Completed || task.FinishedSeconds is not { } finished)
            {
                continue;
            }

            if (!_bucketedTaskIds.Add(task.TaskId))
            {
                continue;
            }

            int bucket = (int)(finished / ThroughputBucketSeconds);
            int offset = newestBucket - bucket;

            // 桶按「距离当前多少个桶」索引，0 是当前桶。超出自留窗口的任务不记账。
            if (offset >= 0 && offset < ThroughputBucketCount)
            {
                _bucketCounts[offset]++;
            }
        }
    }

    private void RefreshSidePanel(FleetSnapshot snapshot, IReadOnlyDictionary<string, AgvVisualState> visualStates)
    {
        _sidePanel.SetTabCount(0, snapshot.Robots.Count.ToString());
        _sidePanel.SetTabCount(1, _scenario.Dispatcher.Tasks.Count.ToString());
        _sidePanel.SetTabCount(2, _scenario.Stations.GetByKind(StationKind.Drop).Count.ToString());

        switch (_sidePanel.SelectedIndex)
        {
            case 0:
                _sidePanel.SelectedKey = ActiveRobotId;
                _sidePanel.SetRows(0, BuildRobotRows(snapshot, visualStates), "暂无车辆");
                break;

            case 1:
                _sidePanel.SetRows(1, BuildTaskRows(), "暂无任务");
                break;

            case 2:
                _sidePanel.SetRows(2, BuildChuteRows(), "暂无格口");
                break;
        }
    }

    /// <summary>
    /// 车辆列表行。状态点颜色取视觉状态色，与地图上的机身色严格一致。
    /// </summary>
    /// <remarks>
    /// 文字仍用调度状态（「申请预约」「等待让行」这类细分），颜色只用四档。
    /// 两者刻意不同：颜色负责「一眼分辨大类」，文字负责「同一大类里到底卡在哪一步」。
    /// </remarks>
    private static IReadOnlyList<SidePanel.RowModel> BuildRobotRows(
        FleetSnapshot snapshot,
        IReadOnlyDictionary<string, AgvVisualState> visualStates)
    {
        var rows = new List<SidePanel.RowModel>(snapshot.Robots.Count);

        foreach (AgvSnapshot robot in snapshot.Robots)
        {
            string stateText = StateText(robot.State);
            AgvVisualState visual = visualStates.TryGetValue(robot.RobotId, out AgvVisualState v)
                ? v
                : AgvVisualState.Idle;
            Color stateColor = VisualStateColor(visual);

            string sub = robot.GoalCell is { } goal
                ? $"→ ({goal.Row}, {goal.Column}) · {robot.SpeedMps:0.00} m/s"
                : $"待命 · {robot.SpeedMps:0.00} m/s";

            rows.Add(new SidePanel.RowModel(
                $"{robot.RobotId} · {stateText}",
                sub,
                stateColor,
                $"{robot.RobotId}|{stateText}|{sub}")
            {
                Key = robot.RobotId,
            });
        }

        return rows;
    }

    private IReadOnlyList<SidePanel.RowModel> BuildTaskRows()
    {
        var rows = new List<SidePanel.RowModel>();

        foreach (SortingTask task in _scenario.Dispatcher.Tasks)
        {
            string stateText = TaskStateText.Describe(task.State);
            Color stateColor = TaskStateColor(task.State);

            string sub = task.AssignedRobotId is { } robot
                ? $"{task.PickupStationId} → {task.DropStationId} · {robot}"
                : $"{task.PickupStationId} → {task.DropStationId} · 待派车";

            rows.Add(new SidePanel.RowModel(
                $"{task.TaskId} · {stateText}",
                sub,
                stateColor,
                $"{task.TaskId}|{stateText}|{sub}"));
        }

        return rows;
    }

    private IReadOnlyList<SidePanel.RowModel> BuildChuteRows()
    {
        var rows = new List<SidePanel.RowModel>();

        foreach (Station chute in _scenario.Stations.GetByKind(StationKind.Drop))
        {
            bool busy = _busyChutes.Contains(chute.Id);
            string stateText = busy ? "倾倒中" : "空闲";

            rows.Add(new SidePanel.RowModel(
                $"{chute.Id} · {stateText}",
                $"格 ({chute.Cell.Row}, {chute.Cell.Column}) · 停留 {chute.DwellSeconds:0.0} s",
                busy ? UiTheme.Accent : UiTheme.StateMoving,
                $"{chute.Id}|{stateText}"));
        }

        return rows;
    }

    private void RefreshTaskTable(FleetSnapshot snapshot)
    {
        var rows = new List<TaskRowModel>(_scenario.Dispatcher.Tasks.Count);

        foreach (SortingTask task in _scenario.Dispatcher.Tasks)
        {
            double elapsed = task.FinishedSeconds is { } finished
                ? finished - task.CreatedSeconds
                : snapshot.SimulatedSeconds - task.CreatedSeconds;

            // 任务号 + 状态 + 路线 + 车辆合成一列。
            // 这一形态是 tools/verify-m6-sorting.ps1 的读取契约（GetTaskRows 的正则
            // 匹配 '^(T\d{4})\s*·\s*(.+)$' 并从中抽取状态），拆成多列会让脚本读不到。
            string summary =
                $"{task.TaskId} · {TaskStateText.Describe(task.State)} · " +
                $"{task.PickupStationId}→{task.DropStationId} · {task.AssignedRobotId ?? "—"}";

            rows.Add(new TaskRowModel(
                summary,
                TaskStateText.Describe(task.State),
                task.PickupStationId,
                task.DropStationId,
                task.AssignedRobotId,
                Math.Max(elapsed, 0.0),
                task.CycleSeconds,
                TaskStateColor(task.State),
                task.IsTerminal));
        }

        _taskTable.UpdateTasks(rows, row => row.IsTerminal ? row.CycleText : $"{row.ElapsedSeconds:0.0} s");
    }

    private void RefreshThroughputBar(FleetSnapshot snapshot)
    {
        ThroughputSnapshot throughput = _scenario.Dispatcher.Metrics.GetSnapshot(snapshot.SimulatedSeconds);

        _throughputLabel.Text =
            $"完成 {throughput.CompletedTasks} · 失败 {throughput.FailedTasks} · 取消 {throughput.CancelledTasks}   " +
            $"{throughput.ThroughputPerMinute:0.0} 单/min · " +
            $"平均周期 {(throughput.AverageCycleSeconds is { } cycle ? $"{cycle:0.0} s" : "—")}";
    }

    private void RefreshStats(FleetSnapshot snapshot)
    {
        ThroughputSnapshot throughput = _scenario.Dispatcher.Metrics.GetSnapshot(snapshot.SimulatedSeconds);

        _statCompleted.Update(
            $"{throughput.CompletedTasks}",
            "单",
            $"吞吐 {throughput.ThroughputPerMinute:0.0} 单/min",
            UiTheme.StateMoving);

        _statFailed.Update(
            $"{throughput.FailedTasks}",
            $"取消 {throughput.CancelledTasks}",
            throughput.FailedTasks > 0 ? "存在不可完成任务，见事件流" : "无失败",
            throughput.FailedTasks > 0 ? UiTheme.StateFault : UiTheme.TextMuted);

        _statCycle.Update(
            throughput.AverageCycleSeconds is { } cycle ? $"{cycle:0.0}" : "—",
            throughput.AverageCycleSeconds is null ? string.Empty : "s",
            "从任务创建到回流完成",
            UiTheme.Accent);

        _statDeadlock.Update(
            $"{_scenario.Fleet.DeadlockRecoveryCount}",
            "次",
            _scenario.Fleet.DeadlockRecoveryCount > 0 ? "已自动退让解开" : "未发生死锁",
            _scenario.Fleet.DeadlockRecoveryCount > 0 ? UiTheme.StateWarn : UiTheme.TextMuted);

        RefreshThroughputChart();
        RefreshChuteFlow();
    }

    private void RefreshThroughputChart()
    {
        var bars = new List<BarChart.Bar>(ThroughputBucketCount);

        for (int i = ThroughputBucketCount - 1; i >= 0; i--)
        {
            double bucketStart = _scenario.SimulatedSeconds - ((i + 1) * ThroughputBucketSeconds);

            // 仿真时间还没跑到这个桶时不出柱子：把未来时段画成 0 会让人以为「这段时间没有产能」。
            if (bucketStart < -ThroughputBucketSeconds)
            {
                break;
            }

            bars.Add(new BarChart.Bar(
                bucketStart < 0 ? "0" : $"{bucketStart:0}",
                _bucketCounts[i],
                UiTheme.Accent));
        }

        _throughputChart.SetBars(bars);
    }

    private void RefreshChuteFlow()
    {
        // 每个格口累计接收了多少单，是「分流是否均衡」的唯一可观察证据。
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (Station chute in _scenario.Stations.GetByKind(StationKind.Drop))
        {
            counts[chute.Id] = 0;
        }

        foreach (SortingTask task in _scenario.Dispatcher.Tasks)
        {
            if (task.State is TaskState.Completed or TaskState.Returning && counts.ContainsKey(task.DropStationId))
            {
                counts[task.DropStationId]++;
            }
        }

        int total = counts.Values.Sum();

        var rows = new List<SidePanel.RowModel>(counts.Count);
        foreach ((string chuteId, int count) in counts.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            string share = total > 0 ? $"{count * 100.0 / total:0}%" : "—";
            rows.Add(new SidePanel.RowModel(
                $"{chuteId} · {count} 单",
                $"占比 {share} · {(count > 0 ? "已分流" : "无任务")}",
                count > 0 ? UiTheme.Accent : UiTheme.TextMuted,
                $"{chuteId}|{count}"));
        }

        _chuteFlowList.SetRows(0, rows, "暂无格口数据");
    }

    private void RefreshStatus(FleetSnapshot snapshot, IReadOnlyDictionary<string, AgvVisualState> visualStates)
    {
        int openTasks = _scenario.Dispatcher.Tasks.Count(t => !t.IsTerminal);
        _taskLabel.Text = $"分拣任务 {openTasks} 进行中 / {_scenario.Dispatcher.Tasks.Count} 总计";
        _clockLabel.Text = $"仿真 {snapshot.SimulatedSeconds:0.0} s · {_speedMultiplier}×";

        AgvSnapshot? active = ActiveRobotId is { } activeId
            ? snapshot.Robots.FirstOrDefault(r => r.RobotId == activeId)
            : null;

        if (active is { } robot)
        {
            string stateText = StateText(robot.State);
            _robotLabel.Text =
                $"机器人 {robot.RobotId} · {stateText} · 格({robot.Cell.Row}, {robot.Cell.Column}) · " +
                $"朝向 {Pose2D.ToNormalizedDegrees(robot.Pose.ThetaRadians):0}° · 速度 {robot.SpeedMps:0.00} m/s";

            AgvVisualState visual = visualStates.TryGetValue(robot.RobotId, out AgvVisualState v)
                ? v
                : AgvVisualState.Idle;
            _robotLabel.ForeColor = VisualStateColor(visual);
        }

        _zoomLabel.Text = $"缩放 {_canvas.Zoom:0.00}×";
    }

    /// <summary>把「车刚换了状态 / 任务刚完成 / 出现死锁」写进事件流，按标记去重。</summary>
    private void LogStateChanges(FleetSnapshot snapshot)
    {
        var marker = new System.Text.StringBuilder();
        foreach (AgvSnapshot robot in snapshot.Robots)
        {
            marker.Append(robot.RobotId).Append(':').Append(robot.State).Append('|');
        }

        string current = marker.ToString();
        if (current == _lastFleetMarker)
        {
            return;
        }

        _lastFleetMarker = current;

        foreach (AgvSnapshot robot in snapshot.Robots)
        {
            if (robot.State == DispatchState.Recovering)
            {
                _eventLog.Append("警示", $"{robot.RobotId} 死锁恢复中 · 退回上一安全格让行");
            }
            else if (robot.State == DispatchState.DeadlockRecoveryFailed)
            {
                _eventLog.Append("故障", $"{robot.RobotId} 死锁恢复失败 · 已停机并释放预约");
            }
        }
    }

    /// <summary>把画布上的路线同步成「全车队各自的规划路线」。</summary>
    /// <remarks>
    /// <para>
    /// **画的是 <see cref="AgvSnapshot.RemainingPath"/>，不是 <c>ReservedPath</c>。**
    /// 后者是交通层已授予的那一小段（通常只有一两格），拿它当「路线规划」画出来，
    /// 多车场景下几乎每台车都只有一格甚至空白，看上去就是「只有一台车有路线」。
    /// 用户要看的是规划层的完整计划，所以这里取引擎的既定路线。
    /// </para>
    /// <para>
    /// **必须逐车收集，不能只取第一台。** 早前实现取 <c>snapshot.Robots[0]</c> 再交给单条路径的接口，
    /// 多车场景下表现为「只有一台车有路线」——其实是每帧都在重画同一台车。
    /// </para>
    /// </remarks>
    private void RefreshPathOverlay(FleetSnapshot snapshot)
    {
        var paths = new Dictionary<string, IReadOnlyList<GridPosition>>(snapshot.Robots.Count, StringComparer.Ordinal);
        var goals = new Dictionary<string, GridPosition>(snapshot.Robots.Count, StringComparer.Ordinal);

        foreach (AgvSnapshot robot in snapshot.Robots)
        {
            // 取既定完整路线；引擎还没给出（未派任务或刚到达）时退回已预约段。
            IReadOnlyList<GridPosition>? path = robot.RemainingPath is { Count: > 0 } planned
                ? planned
                : robot.ReservedPath;
            if (path is not { Count: > 0 })
            {
                // 没有路线的车不参与绘制：给它画一条空线或只画目的地，
                // 会让人误以为它在等一个走不到的地方。
                continue;
            }

            paths[robot.RobotId] = path;

            if (robot.GoalCell is { } goal)
            {
                goals[robot.RobotId] = goal;
            }
        }

        _canvas.UpdateFleetPaths(paths, goals);
    }

    // ---------------------------------------------------------------- 文案映射

    private static string StateText(DispatchState state) => state switch
    {
        DispatchState.Idle => "空闲",
        DispatchState.AwaitingReservation => "申请预约",
        DispatchState.Executing => "移动中",
        DispatchState.Waiting => "等待让行",
        DispatchState.Arrived => "已到达",
        DispatchState.Recovering => "恢复中",
        DispatchState.ManualDirect => "人工直连",
        DispatchState.DeadlockRecoveryFailed => "恢复失败",
        _ => state.ToString(),
    };

    private static Color StateColor(DispatchState state) => state switch
    {
        DispatchState.Idle => UiTheme.StateIdle,
        DispatchState.AwaitingReservation or DispatchState.Executing => UiTheme.StateMoving,
        DispatchState.Waiting => UiTheme.StateWarn,
        DispatchState.Arrived => UiTheme.StateMoving,
        DispatchState.Recovering => UiTheme.StateWarn,

        // 人工直连用强调色：它与自动调度是两条通道，配色上也要能区分，
        // 否则操作者看不出"这台车是我手动拽过去的"还是"调度器派它去的"。
        DispatchState.ManualDirect => UiTheme.Accent,
        DispatchState.DeadlockRecoveryFailed => UiTheme.StateFault,
        _ => UiTheme.TextMuted,
    };

    private static Color TaskStateColor(TaskState state) => state switch
    {
        TaskState.Created => UiTheme.TextMuted,
        TaskState.Assigned or TaskState.ToPickup or TaskState.ToDrop or TaskState.Returning => UiTheme.Accent,
        TaskState.Picking or TaskState.Dropping => UiTheme.AgvDropping,
        TaskState.Completed => UiTheme.AgvCarrying,
        TaskState.Failed => UiTheme.AgvDeadlocked,
        TaskState.Cancelled => UiTheme.TextMuted,
        _ => UiTheme.TextMuted,
    };

    /// <summary>视觉状态对应的颜色。图例、右侧列表、状态栏、地图共用这一处映射。</summary>
    private static Color VisualStateColor(AgvVisualState state) => state switch
    {
        AgvVisualState.Idle => UiTheme.AgvIdle,
        AgvVisualState.Carrying => UiTheme.AgvCarrying,
        AgvVisualState.Dropping => UiTheme.AgvDropping,
        AgvVisualState.Deadlocked => UiTheme.AgvDeadlocked,
        _ => UiTheme.TextMuted,
    };

    // ---------------------------------------------------------------- 状态栏与提示

    private const string HintText =
        "空格+左键设目的地 · 左键拖动平移 · 右键或 Esc 取消 · W/↑ 按住前进 · A/← 左转 · D/→ 右转 · 滚轮缩放 · 双击或 Home 复位";

    private const string HintTextCompact =
        "空格+左键设目的地 · 右键取消 · W/A/D 按住连续 · 滚轮缩放 · 左键拖动平移 · Home 复位";

    private void UpdateHintText()
    {
        if (_hintLabel.Width <= 0)
        {
            return;
        }

        Size full = TextRenderer.MeasureText(HintText, _hintLabel.Font);
        string target = full.Width <= _hintLabel.Width ? HintText : HintTextCompact;

        if (_hintLabel.Text != target)
        {
            _hintLabel.Text = target;
        }
    }

    private void UpdateViewStatus() => _zoomLabel.Text = $"缩放 {_canvas.Zoom:0.00}×";

    private void UpdateCursorStatus(GridCellEventArgs e)
    {
        _cursorLabel.Text = e.Cell is { } cell
            ? $"网格 ({cell.Row}, {cell.Column})"
            : "网格 —";
    }

    private void AppendStartupLog()
    {
        _eventLog.Append(
            "系统",
            $"启动 · 场地 {_scenario.Map.Rows}×{_scenario.Map.Columns} · 单格 {_scenario.Map.CellSizeMeters:0.00} m · " +
            $"站点 {_scenario.Stations.Count} 个 · 车辆 {_scenario.Fleet.Robots.Count} 台");

        _eventLog.Append(
            "系统",
            $"上料 {_scenario.Stations.GetByKind(StationKind.Pickup).Count} 个 · " +
            $"格口 {_scenario.Stations.GetByKind(StationKind.Drop).Count} 个 · " +
            $"待命位 {_scenario.StandbyCells.Count} 个 · 自动补单每 {SortingScenario.TaskIssueIntervalSeconds:0} s");

        UpdateRunButton();
    }

    // ---------------------------------------------------------------- 按钮样式

    private static void StylePrimaryButton(Button button, string text, int designWidth)
    {
        ApplyButtonBase(button, text, designWidth);
        button.FlatAppearance.BorderSize = 0;
        button.BackColor = UiTheme.Accent;
        button.ForeColor = Color.White;
    }

    private static void StyleGhostButton(Button button, string text, int designWidth)
    {
        ApplyButtonBase(button, text, designWidth);
        button.FlatAppearance.BorderColor = UiTheme.CardBorder;
        button.FlatAppearance.BorderSize = 1;
        button.BackColor = UiTheme.Card;
        button.ForeColor = UiTheme.TextPrimary;
    }

    /// <summary>
    /// 按钮公共尺寸。宽度取「设计宽度」与「实测文字宽 + 内边距」的较大者。
    /// </summary>
    /// <remarks>
    /// 不能只按设计宽度定死：设计宽度是 96 DPI 下的估值，而字号以磅为单位、
    /// 会随 DPI 放大。144 DPI 下 84px 的设计宽度装不下四个字，
    /// 实际会被截成三个字半。按实测文字宽取大者，才能在任意 DPI 下都不截断。
    /// </remarks>
    private static void ApplyButtonBase(Button button, string text, int designWidth)
    {
        button.Text = text;
        button.AutoSize = false;
        button.Font = UiTheme.FontBody;
        button.FlatStyle = FlatStyle.Flat;
        button.Cursor = Cursors.Hand;

        int textWidth = TextRenderer.MeasureText(text, button.Font).Width;
        int width = Math.Max(UiTheme.Scale(designWidth), textWidth + UiTheme.Scale(20));
        button.Size = new Size(width, UiTheme.Scale(30));
    }
}
