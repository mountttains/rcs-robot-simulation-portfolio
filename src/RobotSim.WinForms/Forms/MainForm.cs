using System.Diagnostics;
using RobotSim.Core.Map;
using RobotSim.Core.Pathfinding;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;
using RobotSim.WinForms.Controls;

namespace RobotSim.WinForms.Forms;

/// <summary>
/// 主窗体。只负责组织窗口布局、驱动仿真循环、把快照刷进各分区。
/// 地图几何、视口变换、运动计算与绘制都在别处实现，这里不写任何算法。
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
/// 因此画布与各分区一样直接挂在窗体上，地图分区只做外框不承载输入。
/// </para>
/// </remarks>
public sealed class MainForm : Form
{
    /// <summary>UI 刷新间隔，约 30FPS。</summary>
    private const int RenderIntervalMs = 33;

    /// <summary>加速度当前取值。原题未给默认值，此处显式声明而不包装成「默认值」。</summary>
    private const double AccelerationMps2 = 2.0;

    /// <summary>单轮仿真循环最多补算的 tick 数，避免卡顿后无限追赶。</summary>
    private const int MaxCatchUpTicksPerLoop = 5;

    private const double MinSpeedMps = 0.2;
    private const double MaxSpeedLimitMps = 5.0;
    private const double MinAccelerationMps2 = 0.2;
    private const double MaxAccelerationLimitMps2 = 10.0;

    /// <summary>侧栏宽度设计像素。左右栏同时启用时地图区被压缩约两倍于此宽度。</summary>
    private const int RailWidthDesign = 208;

    /// <summary>底部事件流区域总高度设计像素（含卡片标题条）。</summary>
    private const int BottomAreaHeightDesign = 124;

    /// <summary>顶部指标区高度设计像素。</summary>
    /// <remarks>
    /// 取值要能装下「口径 20 + 值 11pt」两行：11pt 文字在 144 DPI 下实测 30px，
    /// 62 的设计高度减去内外边距后正好卡在两行之间，值文字没有余量。
    /// 放宽到 72 才能给两行都留出稳定留白。
    /// </remarks>
    private const int MetricAreaHeightDesign = 72;

    /// <summary>控制条高度设计像素。</summary>
    private const int ControlBarHeightDesign = 44;

    /// <summary>地图标题条高度设计像素。</summary>
    private const int MapTitleHeightDesign = 24;

    /// <summary>指标卡宽度设计像素。</summary>
    private const int MetricTileWidthDesign = 150;

    private readonly SkiaCanvasControl _canvas = new();
    private readonly EventLogPanel _eventLog = new();
    private readonly RobotDetailPanel _robotDetail = new();

    private readonly SectionCard _leftCard = new("车辆");
    private readonly SectionCard _rightCard = new("详情");
    private readonly SectionCard _bottomCard = new("事件流");

    private readonly MetricTile _tileRobot = new("在线车辆", UiTheme.StateIdle);
    private readonly MetricTile _tileState = new("运行状态", UiTheme.StateIdle);
    private readonly MetricTile _tileTask = new("任务", UiTheme.TextMuted);
    private readonly MetricTile _tileAlarm = new("告警", UiTheme.TextMuted);
    private readonly MetricTile _tileMode = new("模式", UiTheme.Accent);

    private readonly Label _mapTitle = new();
    private readonly Label _robotRow = new();

    private readonly StatusStrip _statusStrip = new();
    private readonly ToolStripStatusLabel _hintLabel = new();
    private readonly ToolStripStatusLabel _robotLabel = new();
    private readonly ToolStripStatusLabel _motionLabel = new();
    private readonly ToolStripStatusLabel _zoomLabel = new();
    private readonly ToolStripStatusLabel _cursorLabel = new();

    private readonly Panel _metricBar = new();
    private readonly Panel _controlBar = new();

    private readonly TrackBar _speedTrackBar = new();
    private readonly TrackBar _accelerationTrackBar = new();
    private readonly Label _speedValueLabel = new();
    private readonly Label _accelerationValueLabel = new();
    private readonly Button _demoRouteButton = new();
    private readonly Button _stopButton = new();
    private readonly Button _showcaseButton = new();

    private readonly System.Windows.Forms.Timer _simulationTimer = new();
    private readonly SimulationEngine _engine;

    /// <summary>
    /// 真实经过时间 → 仿真步数的换算器。修设计方案 9.4.1：不能按常量推算 tick。
    /// </summary>
    private readonly SimulationClock _clock =
        new(RobotDefaults.SimulationStepSeconds, MaxCatchUpTicksPerLoop);

    /// <summary>
    /// 上一轮循环的时间戳，用于取真实经过时间。
    /// </summary>
    /// <remarks>
    /// 用 <see cref="Stopwatch"/> 而不是 <see cref="Environment.TickCount64"/>：
    /// 前者精度足够分辨 33ms 级别的间隔，后者在部分系统上只有 10–16ms 分辨率，
    /// 会让相邻两轮测出相同时间而抖动。
    /// </remarks>
    private long _lastTickTimestamp;

    private string? _lastBlockedNotice;
    private string? _lastTelemetryMarker;
    private bool _isRunning;

    /// <summary>用户最近一次点击的目的地。规划失败时仍保留，用于在图上标出「点了哪里」。</summary>
    private GridPosition? _pendingGoalCell;

    /// <summary>
    /// 当前要高亮的路径。单独持有引用而不是每帧读 <see cref="SimulationEngine.LastPath"/>：
    /// 引擎里那份结果在到达后并不会自动失效，直接读会让路径永远留在画面上。
    /// </summary>
    private IReadOnlyList<GridPosition>? _activePath;

    /// <summary>已经接管过的那份规划结果，用于判断「是否产生了新的一次规划」。</summary>
    private PathResult? _adoptedPath;

    /// <summary>
    /// 丢弃下一次出现的新规划结果，不把它画到图上。
    /// </summary>
    /// <remarks>
    /// 用户取消时，<see cref="SimulationCommand.NavigateTo"/> 可能已经在命令队列里排着，
    /// 引擎会把它的规划结果写进 LastPath。若不管，取消后下一帧会浮出一条通往
    /// 「已取消目的地」的绿线，看上去像取消没生效。
    /// </remarks>
    private bool _suppressPendingPlan;

    /// <summary>已记录的最近一次规划失败原因，避免每帧重复写事件流。</summary>
    private PathFailureReason _reportedFailure = PathFailureReason.None;

    /// <summary>验收演示当前处于第几步；0 表示未在演示。</summary>
    private int _showcaseStage;

    /// <summary>当前演示步骤的截止时刻（<see cref="Stopwatch"/> 时间戳）。超时就放弃该步，避免卡死。</summary>
    private long _showcaseDeadline;

    /// <summary>告警计数。当前只有「被阻挡」一个来源，M4 起由交通与任务失败补充。</summary>
    private int _alarmCount;

    public MainForm()
    {
        Text = "RCS 机器人仿真 — 单机运行监控";
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(UiTheme.Scale(1040), UiTheme.Scale(700));
        ClientSize = new Size(UiTheme.Scale(1360), UiTheme.Scale(860));
        BackColor = UiTheme.Shell;
        DoubleBuffered = true;

        GridMap map = _canvas.Map;
        var robot = new Robot(
            "R01",
            map,
            // 起点必须避开默认地图中部那道墙（第 15 行），否则机器人一开局就站在障碍格上，
            // 任何规划都会因「起点在障碍上」被拒，看起来像功能坏了。
            new GridPosition(20, 15),
            Heading.North,
            RobotDefaults.MaxSpeedMps,
            AccelerationMps2);

        _engine = new SimulationEngine(map, robot) { StepSeconds = RobotDefaults.SimulationStepSeconds };

        BuildLayout();
        WireEvents();

        UpdateRunStateControls(isRunning: false);
        RefreshDetail(_engine.GetSnapshot().Robot);
        RefreshMetrics(_engine.GetSnapshot().Robot);
        _eventLog.Append("系统", $"启动 · 场地 {map.Rows}×{map.Columns} · 单格 {map.CellSizeMeters:0.00} m · 车辆 {robot.RobotId} 就位");
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);

        _canvas.ResetView();
        _canvas.Focus();
        UpdateViewStatus();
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

    // ---------------------------------------------------------------- 布局

    private void BuildLayout()
    {
        BuildMetricBar();
        BuildControlBar();
        BuildBottomArea();
        BuildStatusStrip();
        BuildLeftCard();
        BuildRightCard();
        BuildMapRegion();

        _leftCard.Dock = DockStyle.Left;
        _leftCard.Width = UiTheme.Scale(RailWidthDesign);
        _rightCard.Dock = DockStyle.Right;
        _rightCard.Width = UiTheme.Scale(RailWidthDesign);

        // Dock 按「逆 z-order」处理：后加入 Controls 的先停靠，先占据外圈位置。
        // 因此这里的加入顺序是停靠顺序的完全反转，目标停靠顺序为：
        //   statusStrip(Bottom) → bottomCard(Bottom) → metricBar(Top) → controlBar(Top)
        //   → leftCard(Left) → rightCard(Right) → mapTitle(Top) → canvas(Fill)
        // 关键是两侧栏必须比 mapTitle 更早停靠，这样「地图」标题只横跨中间地图列，
        // 而不会连左右栏一起压住。画布必须最先加入（最后停靠），才能拿到剩余空间。
        // 画布之上不得再叠任何 Dock=Fill 的控件，否则会整片遮住地图。
        Controls.Add(_canvas);
        Controls.Add(_mapTitle);
        Controls.Add(_rightCard);
        Controls.Add(_leftCard);
        Controls.Add(_controlBar);
        Controls.Add(_metricBar);
        Controls.Add(_bottomCard);
        Controls.Add(_statusStrip);
    }

    /// <summary>
    /// 地图区：标题条 + 画布本体。
    /// </summary>
    /// <remarks>
    /// 画布**不能**放进任何 Panel：容器会成为「面积最大的子窗口」，
    /// 从而抢走键盘消息与鼠标自动化，实测表现为 W/A/D 与中键平移全部失效。
    /// 因此画布直接挂在窗体上（Dock=Fill），
    /// 区域边界感改由标题条与左右侧栏卡片的留白提供，不再叠加覆盖层。
    /// </remarks>
    private void BuildMapRegion()
    {
        _mapTitle.Dock = DockStyle.Top;
        _mapTitle.Height = UiTheme.Scale(MapTitleHeightDesign);
        _mapTitle.Text = "地图";
        _mapTitle.Font = UiTheme.FontTitle;
        _mapTitle.ForeColor = UiTheme.SectionTitle;
        _mapTitle.BackColor = UiTheme.Shell;
        _mapTitle.TextAlign = ContentAlignment.MiddleLeft;
        _mapTitle.Padding = new Padding(UiTheme.Gap + 2, 0, 0, 0);

        _canvas.Dock = DockStyle.Fill;
    }

    private void BuildMetricBar()
    {
        _metricBar.Dock = DockStyle.Top;
        _metricBar.Height = UiTheme.Scale(MetricAreaHeightDesign);
        _metricBar.BackColor = UiTheme.Shell;
        _metricBar.Padding = new Padding(UiTheme.Gap, UiTheme.Gap, UiTheme.Gap, 0);

        var row = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            BackColor = UiTheme.Shell,
            Padding = Padding.Empty,
            Margin = Padding.Empty,
        };

        foreach (MetricTile tile in new[] { _tileRobot, _tileState, _tileTask, _tileAlarm, _tileMode })
        {
            tile.Width = UiTheme.Scale(MetricTileWidthDesign);
            tile.Height = UiTheme.Scale(MetricAreaHeightDesign) - UiTheme.Gap - UiTheme.Scale(4);
            row.Controls.Add(tile);
        }

        _metricBar.Controls.Add(row);
    }

    private void BuildControlBar()
    {
        _controlBar.Dock = DockStyle.Top;
        _controlBar.Height = UiTheme.Scale(ControlBarHeightDesign);
        _controlBar.BackColor = UiTheme.Card;
        _controlBar.Padding = new Padding(UiTheme.Gap, 0, UiTheme.Gap, 0);

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 8,
            RowCount = 1,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
            BackColor = UiTheme.Card,
        };

        for (int i = 0; i < 6; i++)
        {
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        }

        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        _speedTrackBar.Minimum = (int)(MinSpeedMps * 10);
        _speedTrackBar.Maximum = (int)(MaxSpeedLimitMps * 10);
        _speedTrackBar.TickFrequency = 5;
        _speedTrackBar.SmallChange = 1;
        _speedTrackBar.LargeChange = 5;
        _speedTrackBar.AutoSize = false;
        _speedTrackBar.Size = new Size(UiTheme.Scale(132), UiTheme.Scale(26));
        _speedTrackBar.Margin = new Padding(UiTheme.Scale(4), 0, UiTheme.Scale(4), 0);
        _speedTrackBar.Value = (int)(RobotDefaults.MaxSpeedMps * 10);
        _speedTrackBar.Anchor = AnchorStyles.None;

        _speedValueLabel.AutoSize = true;
        _speedValueLabel.Text = $"{RobotDefaults.MaxSpeedMps:0.0} m/s";
        _speedValueLabel.Anchor = AnchorStyles.Left;
        _speedValueLabel.MinimumSize = new Size(UiTheme.Scale(56), 0);
        _speedValueLabel.Margin = new Padding(0, 0, UiTheme.Scale(14), 0);
        _speedValueLabel.Font = UiTheme.FontBody;
        _speedValueLabel.ForeColor = UiTheme.TextPrimary;

        _accelerationTrackBar.Minimum = (int)(MinAccelerationMps2 * 10);
        _accelerationTrackBar.Maximum = (int)(MaxAccelerationLimitMps2 * 10);
        _accelerationTrackBar.TickFrequency = 10;
        _accelerationTrackBar.SmallChange = 1;
        _accelerationTrackBar.LargeChange = 5;
        _accelerationTrackBar.AutoSize = false;
        _accelerationTrackBar.Size = new Size(UiTheme.Scale(132), UiTheme.Scale(26));
        _accelerationTrackBar.Margin = new Padding(UiTheme.Scale(4), 0, UiTheme.Scale(4), 0);
        _accelerationTrackBar.Value = (int)(AccelerationMps2 * 10);
        _accelerationTrackBar.Anchor = AnchorStyles.None;

        _accelerationValueLabel.AutoSize = true;
        _accelerationValueLabel.Text = $"{AccelerationMps2:0.0} m/s²";
        _accelerationValueLabel.Anchor = AnchorStyles.Left;
        _accelerationValueLabel.MinimumSize = new Size(UiTheme.Scale(64), 0);
        _accelerationValueLabel.Margin = new Padding(0, 0, UiTheme.Scale(14), 0);
        _accelerationValueLabel.Font = UiTheme.FontBody;
        _accelerationValueLabel.ForeColor = UiTheme.TextPrimary;

        StylePrimaryButton(_demoRouteButton, "自动演示", 84);
        _demoRouteButton.Margin = new Padding(0, 0, UiTheme.Gap, 0);
        StyleSecondaryButton(_stopButton, "停止", 60);
        _stopButton.Margin = new Padding(0, 0, UiTheme.Gap, 0);

        // 已经完成的课题按 M0 → M3 顺序落了三个能力层，但操作方式互不相干：
        // 视口靠鼠标、运动靠键盘、导航靠点击。给一条「按下去就自己演」的入口，
        // 让演示与验收不依赖操作者的即兴选点。
        StyleSecondaryButton(_showcaseButton, "验收演示", 96);
        _showcaseButton.Margin = new Padding(0, 0, 0, UiTheme.Gap);

        layout.Controls.Add(CreateCaption("速度"), 0, 0);
        layout.Controls.Add(_speedTrackBar, 1, 0);
        layout.Controls.Add(_speedValueLabel, 2, 0);
        layout.Controls.Add(CreateCaption("加速度"), 3, 0);
        layout.Controls.Add(_accelerationTrackBar, 4, 0);
        layout.Controls.Add(_accelerationValueLabel, 5, 0);
        layout.Controls.Add(new Panel { BackColor = UiTheme.Card, Margin = Padding.Empty }, 6, 0);

        var actions = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
            BackColor = UiTheme.Card,
            Anchor = AnchorStyles.Right,
        };
        actions.Controls.Add(_demoRouteButton);
        actions.Controls.Add(_stopButton);
        actions.Controls.Add(_showcaseButton);
        layout.Controls.Add(actions, 7, 0);

        _controlBar.Controls.Add(layout);
    }

    private static void StylePrimaryButton(Button button, string text, int designWidth)
    {
        ApplyButtonBase(button, text, designWidth);
        button.FlatAppearance.BorderSize = 0;
        button.BackColor = UiTheme.Accent;
        button.ForeColor = Color.White;
    }

    private static void StyleSecondaryButton(Button button, string text, int designWidth)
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
    /// 会随 DPI 放大。144 DPI 下 84px 的设计宽度装不下「自动演示」四个字，
    /// 实际被打成「自动演」。按实测文字宽取大者，才能在任意 DPI 下都不截断。
    /// </remarks>
    private static void ApplyButtonBase(Button button, string text, int designWidth)
    {
        button.Text = text;
        button.AutoSize = false;
        button.Font = UiTheme.FontBody;
        button.FlatStyle = FlatStyle.Flat;
        button.Cursor = Cursors.Hand;
        button.Anchor = AnchorStyles.None;

        int textWidth = TextRenderer.MeasureText(text, button.Font).Width;
        int width = Math.Max(UiTheme.Scale(designWidth), textWidth + (UiTheme.Scale(20)));
        button.Size = new Size(width, UiTheme.Scale(26));
    }

    private void BuildLeftCard()
    {
        var panel = new Panel { Dock = DockStyle.Fill, BackColor = UiTheme.Card };

        _robotRow.Dock = DockStyle.Top;
        _robotRow.Height = UiTheme.Scale(24);
        _robotRow.Text = "R01 · 空闲";
        _robotRow.Font = UiTheme.FontBody;
        _robotRow.ForeColor = UiTheme.TextPrimary;
        _robotRow.BackColor = Color.FromArgb(240, 246, 253);
        _robotRow.TextAlign = ContentAlignment.MiddleLeft;
        _robotRow.Padding = new Padding(UiTheme.Scale(6), 0, 0, 0);

        var placeholder = new Label
        {
            Dock = DockStyle.Top,
            Height = UiTheme.Scale(20),
            Text = "M4 起显示多车列表",
            Font = UiTheme.FontBody,
            ForeColor = UiTheme.TextMuted,
            BackColor = UiTheme.Card,
            TextAlign = ContentAlignment.TopLeft,
            Padding = new Padding(UiTheme.Scale(6), UiTheme.Scale(4), 0, 0),
        };

        panel.Controls.Add(placeholder);
        panel.Controls.Add(_robotRow);
        _leftCard.AddContent(panel);
    }

    private void BuildRightCard()
    {
        _robotDetail.Dock = DockStyle.Fill;
        _rightCard.AddContent(_robotDetail);
    }

    private void BuildBottomArea()
    {
        _bottomCard.Dock = DockStyle.Bottom;
        _bottomCard.Height = UiTheme.Scale(BottomAreaHeightDesign);

        // 不要在这里改 _bottomCard.Padding：SectionCard 用 Padding 撑出卡片外圈留白，
        // 描边位置也跟着 Padding 走，覆盖掉会让描边压在内容上。
        _eventLog.Dock = DockStyle.Fill;
        _bottomCard.AddContent(_eventLog);
    }

    private void BuildStatusStrip()
    {
        _hintLabel.Spring = true;
        _hintLabel.TextAlign = ContentAlignment.MiddleLeft;
        _hintLabel.AutoSize = false;
        _hintLabel.Text = HintText;
        _hintLabel.ForeColor = UiTheme.TextMuted;

        // 机器人遥测独占状态栏中段。五区布局把详情挪进了右侧卡片，但状态栏仍是
        // 「一眼看到车在哪、朝哪、跑多快」的常驻信息带，也让自动化脚本有稳定的读取通道。
        _robotLabel.AutoSize = true;
        _robotLabel.ForeColor = UiTheme.TextPrimary;
        _robotLabel.BorderSides = ToolStripStatusLabelBorderSides.Left;
        _robotLabel.BorderStyle = Border3DStyle.Etched;

        _motionLabel.AutoSize = true;
        _motionLabel.ForeColor = UiTheme.TextMuted;
        _motionLabel.BorderSides = ToolStripStatusLabelBorderSides.Left;
        _motionLabel.BorderStyle = Border3DStyle.Etched;

        _zoomLabel.AutoSize = true;
        _cursorLabel.AutoSize = true;
        _zoomLabel.BorderSides = ToolStripStatusLabelBorderSides.Left;
        _cursorLabel.BorderSides = ToolStripStatusLabelBorderSides.Left;
        _zoomLabel.ForeColor = UiTheme.TextMuted;
        _cursorLabel.ForeColor = UiTheme.TextMuted;

        _statusStrip.SizingGrip = false;
        _statusStrip.BackColor = UiTheme.Shell;
        _statusStrip.Items.AddRange(new ToolStripItem[]
        {
            _hintLabel, _robotLabel, _motionLabel, _zoomLabel, _cursorLabel,
        });
        _statusStrip.Resize += (_, _) => UpdateHintText();
    }

    private const string HintText =
        "左键点击设目的地 · 右键或 Esc 取消 · W/↑ 前进 · A/← 左转 · D/→ 右转 · 滚轮缩放 · 中键或空格+左键平移 · 双击或 Home 复位";

    private const string HintTextCompact =
        "左键设目的地 · 右键取消 · W/A/D 控制 · 滚轮缩放 · 中键平移 · Home 复位";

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

    private static Label CreateCaption(string text) => new()
    {
        Text = text,
        AutoSize = true,
        Anchor = AnchorStyles.Left,
        Margin = new Padding(0, 0, 0, 0),
        Font = UiTheme.FontBody,
        ForeColor = UiTheme.SectionTitle,
    };

    // ---------------------------------------------------------------- 事件

    private void WireEvents()
    {
        _canvas.ViewChanged += (_, _) => UpdateViewStatus();
        _canvas.HoveredCellChanged += (_, e) => UpdateCursorStatus(e);
        _canvas.SimulationCommandRequested += (_, command) =>
        {
            _engine.Enqueue(command);
            _eventLog.Append("输入", DescribeCommand(command));
        };

        _simulationTimer.Tick += (_, _) => AdvanceSimulation();
        _simulationTimer.Interval = RenderIntervalMs;

        _canvas.CellClicked += (_, e) => HandleCellClicked(e);
        _canvas.CancelRequested += (_, _) => CancelDestination();

        _speedTrackBar.ValueChanged += (_, _) => ApplyMotionConfiguration();
        _accelerationTrackBar.ValueChanged += (_, _) => ApplyMotionConfiguration();
        _demoRouteButton.Click += (_, _) => StartDemoRoute();
        _stopButton.Click += (_, _) => StopSimulation();
        _showcaseButton.Click += (_, _) => RunShowcaseDemo();

        _controlBar.DpiChangedAfterParent += (_, _) => UpdateMotionValueLabels();
    }

    /// <summary>
    /// 点击地图设目的地（课题 6）。障碍格直接拒绝并记录，不投递命令。
    /// </summary>
    /// <remarks>
    /// 障碍与越界都在这里先挡一次，是为了给出「点到了什么」的即时反馈。
    /// 引擎侧仍会再校验一遍：界面之外的调用方（测试、脚本）不走这条路径，
    /// 只在 UI 校验等于把正确性押在唯一的调用入口上。
    /// </remarks>
    private void HandleCellClicked(GridCellEventArgs e)
    {
        if (e.Cell is not { } cell)
        {
            return;
        }

        if (_canvas.Map.IsObstacle(cell))
        {
            // 点障碍格时同时清掉旧路径：否则画面上留着一条通往别处的绿线，
            // 用户会以为「这次点击也规划成功了」。
            ClearGoalOverlay();
            UpdateRunStateControls(_isRunning);
            _eventLog.Append("警示", $"目的地 {cell} 是障碍格，已拒绝");
            return;
        }

        RequestDestination(cell, "设置目的地");
        _canvas.Focus();
    }

    /// <summary>
    /// 把「前往某格」投递给引擎，并同步界面侧的目的地标记。
    /// </summary>
    /// <remarks>
    /// 点击与验收演示都需要这一步，抽出来是为了两条入口不会各自演化出不同行为：
    /// 漏清 <c>_adoptedPath</c> 会让重复前往同一格不再刷新路径，
    /// 漏清 <c>_suppressPendingPlan</c> 会让取消标记一直压着下一次正常规划。
    /// </remarks>
    private void RequestDestination(GridPosition cell, string sourceLabel)
    {
        _pendingGoalCell = cell;

        // 清掉「已接管」标记，让下一次规划结果被当作新结果接管。
        // 不清的话，重复点击同一目的地会因引用未变而不再刷新路径。
        _adoptedPath = null;
        _suppressPendingPlan = false;

        _engine.Enqueue(new SimulationCommand.NavigateTo(cell));
        _eventLog.Append("任务", $"{sourceLabel} {cell}，开始规划");
        UpdateRunStateControls(_isRunning);
    }

    /// <summary>
    /// 取消当前目的地（右键或 Esc）。误触设了目的地、或想中途放弃任务时使用。
    /// </summary>
    /// <remarks>
    /// 取消同时投递 Stop：只清界面标记而不停命令队列里的路线，
    /// 机器人会继续朝「已取消」的目的地跑完，与用户看到的画面矛盾。
    /// </remarks>
    private void CancelDestination()
    {
        if (_pendingGoalCell is null && _activePath is null)
        {
            // 没有可取消的东西时不出声。右键经常被随手按下，刷一条「已取消」只是噪音。
            _canvas.Focus();
            return;
        }

        _engine.Enqueue(new SimulationCommand.Stop());
        _lastBlockedNotice = null;
        ClearGoalOverlay();
        UpdateRunStateControls(isRunning: false);
        _eventLog.Append("系统", "取消目的地 · 路线已清除，位姿保留");
        _canvas.Focus();
    }

    /// <summary>清掉画面上的路径高亮与目的地标记，并丢弃可能已经排队的规划结果。</summary>
    private void ClearGoalOverlay()
    {
        _activePath = null;
        _pendingGoalCell = null;
        _suppressPendingPlan = true;
        _canvas.UpdatePathOverlay(null, null);
    }

    private static string DescribeCommand(SimulationCommand command) => command switch
    {
        SimulationCommand.MoveForward => "前进一格",
        SimulationCommand.TurnLeft => "左转 90°",
        SimulationCommand.TurnRight => "右转 90°",
        _ => command.GetType().Name,
    };

    private void StopSimulation()
    {
        _engine.Enqueue(new SimulationCommand.Stop());
        _lastBlockedNotice = null;

        // 停止也要清掉路径与目的地标记。只停运动而把绿线与红框留在图上，
        // 用户会以为机器人还在执行那个任务。
        ClearGoalOverlay();

        UpdateRunStateControls(isRunning: false);
        _eventLog.Append("系统", "停止 · 速度清零，位姿保留");
        _canvas.Focus();
    }

    /// <summary>
    /// 运行中禁用「自动演示」；「停止」只要还在跑或还有待执行的目的地即可点。
    /// 用背景色区分可点与不可点，比只靠灰化更容易一眼分辨。
    /// </summary>
    /// <remarks>
    /// 停止按钮不能只在运动时可点：误触设了目的地、机器人尚未起步时也需要一条撤销出口，
    /// 否则唯一的取消入口是灰的，用户只能再点一个别处来覆盖。
    /// </remarks>
    private void UpdateRunStateControls(bool isRunning)
    {
        bool canStop = isRunning || _pendingGoalCell is not null;
        bool showcaseActive = _showcaseStage != (int)ShowcaseStage.None;

        // 演示进行中禁用「自动演示」：两条自动路径同时驱动会让状态归属含混，
        // 演示的到达判据也就失去意义。
        _demoRouteButton.Enabled = !isRunning && !showcaseActive;
        _stopButton.Enabled = canStop || showcaseActive;

        // 演示进行中把按钮文案换成「中止演示」，并允许它作为停止入口：
        // 演示是自动推进的，操作者唯一的干预手段就是让它停下来。
        _showcaseButton.Text = showcaseActive ? "中止演示" : "验收演示";
        _showcaseButton.Enabled = showcaseActive || (!isRunning && _pendingGoalCell is null);

        _demoRouteButton.BackColor = isRunning
            ? UiTheme.Mix(UiTheme.Accent, UiTheme.Card, 0.62)
            : UiTheme.Accent;
        _stopButton.BackColor = isRunning ? UiTheme.StateWarn : UiTheme.Card;
        _stopButton.ForeColor = isRunning ? Color.White : UiTheme.TextMuted;
        _showcaseButton.ForeColor = showcaseActive ? Color.White : UiTheme.TextPrimary;
        _showcaseButton.BackColor = showcaseActive ? UiTheme.StateWarn : UiTheme.Card;
    }

    private void ApplyMotionConfiguration()
    {
        double speed = _speedTrackBar.Value / 10.0;
        double acceleration = _accelerationTrackBar.Value / 10.0;

        UpdateMotionValueLabels();
        _engine.Enqueue(new SimulationCommand.ConfigureMotion(speed, acceleration));
        _eventLog.Append("参数", $"速度 {speed:0.0} m/s · 加速度 {acceleration:0.0} m/s²");
    }

    private void UpdateMotionValueLabels()
    {
        _speedValueLabel.Text = $"{_speedTrackBar.Value / 10.0:0.0} m/s";
        _accelerationValueLabel.Text = $"{_accelerationTrackBar.Value / 10.0:0.0} m/s²";
    }

    private void StartDemoRoute()
    {
        SimulationSnapshot snapshot = _engine.GetSnapshot();
        IReadOnlyList<GridPosition> route = DemoRoutes.CreateRectangleLoop(_canvas.Map, snapshot.Robot.Cell);

        _engine.Enqueue(new SimulationCommand.FollowRoute(route));
        UpdateRunStateControls(isRunning: true);
        _eventLog.Append("任务", $"自动演示启动 · 路径 {route.Count} 个节点");
        _canvas.Focus();
    }

    // ---------------------------------------------------------------- 验收演示

    /// <summary>验收演示的阶段。0 表示未在演示。</summary>
    private enum ShowcaseStage
    {
        None = 0,

        /// <summary>M0/M1：视图复位 + 算法对比已完成，等待 M3 导航到达。</summary>
        Navigate = 1,

        /// <summary>M1 课题 2/3：改参数 + 键控转向与前进。</summary>
        Manual = 2,
    }

    /// <summary>单个演示阶段的最长等待时间，超时直接收尾，不让演示卡死。</summary>
    private const int ShowcaseStageTimeoutMs = 90_000;

    /// <summary>
    /// 一键跑完已经完成的三个课题。再按一次或按「停止」立即结束。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 演示必须**由代码串起来**而不是靠人按顺序操作：验收时最怕「这次跑出来了，
    /// 下次忘了先点哪里」。因此每一阶段都有明确的完成判据，由
    /// <see cref="PollShowcase"/> 在 UI 循环里推进。
    /// </para>
    /// <para>
    /// 全程只投递既有命令，不绕过引擎直接改状态。演示与手工操作走同一条路径，
    /// 演示能跑通就等于手工路径能跑通，不会出现「只有演示能用」的第二套逻辑。
    /// </para>
    /// </remarks>
    private void RunShowcaseDemo()
    {
        if (_showcaseStage != (int)ShowcaseStage.None)
        {
            EndShowcase("演示已中止");
            return;
        }

        _eventLog.Append("系统", "验收演示开始 · M0 视口 → M1 键控 → M3 导航");

        _canvas.ResetView();
        _eventLog.Append("演示", "① 视图复位 · 整图居中");

        SimulationSnapshot snapshot = _engine.GetSnapshot();
        GridPosition from = snapshot.Robot.Cell;

        GridPosition? goal = DemoScenarios.PickFarthestCornerGoal(_canvas.Map, from);
        if (goal is null)
        {
            _eventLog.Append("警示", "演示终止 · 当前地图找不到可达的演示目的地");
            EndShowcase(null);
            return;
        }

        // 课题 5 的两算法对照就放在这里：同一张图、同一起终点各跑一次，
        // 代价必须一致，扩展节点数只作观察指标（空旷图上 A* 未必更少）。
        PathComparison comparison = Pathfinder.Compare(_canvas.Map, from, goal.Value);
        _eventLog.Append(
            "算法",
            $"② A*/Dijkstra 对照 · 起点 {from} → {goal.Value} · 代价 {comparison.Dijkstra.Cost:0.##}/{comparison.AStar.Cost:0.##} · " +
            $"扩展节点 {comparison.Dijkstra.ExpandedNodes}/{comparison.AStar.ExpandedNodes} · 代价一致 {(comparison.CostMatches ? "是" : "否")}");

        if (!comparison.CostMatches)
        {
            // 代价不一致意味着某个算法错了，此时继续演示只会把错误演给人看。
            _eventLog.Append("警示", "演示终止 · 两算法代价不一致，需先修寻路");
            EndShowcase(null);
            return;
        }

        RequestDestination(goal.Value, "演示目的地");
        EnterShowcaseStage(ShowcaseStage.Navigate);
        _canvas.Focus();
    }

    private void EnterShowcaseStage(ShowcaseStage stage)
    {
        _showcaseStage = (int)stage;
        _showcaseDeadline = Stopwatch.GetTimestamp() +
                            (long)(ShowcaseStageTimeoutMs / 1000.0 * Stopwatch.Frequency);
        UpdateRunStateControls(_isRunning);
    }

    /// <summary>结束演示：复位阶段标记并刷新按钮状态。<paramref name="message"/> 为 null 时不写事件流。</summary>
    private void EndShowcase(string? message)
    {
        _showcaseStage = (int)ShowcaseStage.None;
        _showcaseDeadline = 0;

        if (message is not null)
        {
            _eventLog.Append("系统", message);
        }

        UpdateRunStateControls(_isRunning);
    }

    /// <summary>
    /// 每隔一帧检查当前演示阶段是否满足完成条件。
    /// </summary>
    /// <remarks>
    /// 用「轮询状态」而不是「等事件回调」：机器人到达、路线失败、参数生效
    /// 分散在不同路径上，逐个挂回调容易漏掉失败分支，轮询只有一个出口。
    /// </remarks>
    private void PollShowcase(RobotSnapshot robot)
    {
        if (_showcaseStage == (int)ShowcaseStage.None)
        {
            return;
        }

        if (Stopwatch.GetTimestamp() > _showcaseDeadline)
        {
            EndShowcase("演示超时 · 已终止，位姿保留");
            return;
        }

        switch ((ShowcaseStage)_showcaseStage)
        {
            case ShowcaseStage.Navigate:
                // 到达判据：回到空闲 + 手动模式（路线走完后引擎会退回 Manual）+ 目的地标记已清。
                if (robot.State == RobotState.Idle &&
                    robot.OperationMode == RobotOperationMode.Manual &&
                    _pendingGoalCell is null)
                {
                    _eventLog.Append("演示", $"③ 导航到达 {robot.Cell} · 已沿路径绕过障碍");

                    // 课题 3 的键控：右转后前进一格。走引擎命令队列，
                    // 与真实按键是同一条路径，只是不需要人工按键。
                    _engine.Enqueue(new SimulationCommand.TurnRight());
                    _engine.Enqueue(new SimulationCommand.ConfigureMotion(2.0, 4.0));
                    _engine.Enqueue(new SimulationCommand.MoveForward());
                    _eventLog.Append("演示", "④ 右转 90° · 参数改为 2.0 m/s / 4.0 m/s² · 前进一格");
                    EnterShowcaseStage(ShowcaseStage.Manual);
                }

                break;

            case ShowcaseStage.Manual:
                // 阻挡也算结束：MoveForward 被障碍拒绝时状态是 Blocked 而不是 Idle，
                // 只等 Idle 会让这一步一直挂到超时，演示看起来像卡死。
                if (robot.State == RobotState.Blocked)
                {
                    EndShowcase("验收演示结束 · 键控被障碍拒绝（已按预期给出反馈）");
                }
                else if (robot.State == RobotState.Idle)
                {
                    _eventLog.Append("系统", "验收演示完成 · M0/M1/M3 全部能力已演示");
                    EndShowcase(null);
                }

                break;
        }
    }

    private void AdvanceSimulation()
    {
        if (IsDisposed)
        {
            return;
        }

        // 定时器只保证「至少间隔 33ms」，不保证准时。按**实测经过时间**补算步数，
        // 而不是按常量 33ms 推算：后者会让仿真时间与真实时间不等速，
        // 所有「速度」验收都变成在不准的尺子上测量（设计方案 9.4.1）。
        // 单轮步数仍设上限，防止系统卡顿后一次补几千步把 UI 冻住。
        long now = Stopwatch.GetTimestamp();
        double elapsedSeconds = _lastTickTimestamp == 0
            ? RenderIntervalMs / 1000.0
            : (now - _lastTickTimestamp) / (double)Stopwatch.Frequency;
        _lastTickTimestamp = now;

        int ticks = _clock.Advance(elapsedSeconds);
        _engine.StepMany(ticks);

        SimulationSnapshot snapshot = _engine.GetSnapshot();
        _canvas.UpdateRobotSnapshot(snapshot.Robot);
        RefreshDetail(snapshot.Robot);
        RefreshMetrics(snapshot.Robot);
        RefreshPathOverlay(snapshot.Robot);
        PollShowcase(snapshot.Robot);

        bool isRunning = snapshot.Robot.State == RobotState.Moving;
        if (isRunning != _isRunning)
        {
            _isRunning = isRunning;
            UpdateRunStateControls(isRunning);
        }
    }

    /// <summary>
    /// 把引擎里最近一次的规划结果刷到画布与事件流上。
    /// </summary>
    /// <remarks>
    /// 每帧读 <see cref="SimulationEngine.LastPath"/> 而不是在点击时直接读：
    /// 规划发生在仿真线程内的一步里，点击那一刻结果还不存在。
    /// 这里只在「失败原因发生变化」时写事件流，否则 30FPS 会把同一条失败刷满屏。
    /// </remarks>
    private void RefreshPathOverlay(RobotSnapshot robot)
    {
        PathResult? path = _engine.LastPath;
        PathFailureReason failure = _engine.LastNavigationFailure;

        // 只在新一次规划产生时接管路径。用「对象引用是否变过」判断，
        // 而不是每帧无条件赋值：引擎里那份成功结果永远不会变，
        // 若无条件接管，下面刚清掉的路径会在同一帧被赋回来，路径永远消不掉。
        if (path is { Success: true } && !ReferenceEquals(path, _adoptedPath))
        {
            _adoptedPath = path;

            // 取消后浮现的第一份规划结果属于已被放弃的任务，接管但不显示。
            _activePath = _suppressPendingPlan ? null : path.Cells;
            _suppressPendingPlan = false;
        }

        // 到达终点后路径要从画面上消失。
        // 只把目的地标记置空不够：路径引用还在，画面上会永久留着一条已走完的绿线。
        if (_activePath is { Count: > 0 } active &&
            robot.State == RobotState.Idle &&
            robot.Cell == active[^1])
        {
            _activePath = null;
            _pendingGoalCell = null;
        }

        IReadOnlyList<GridPosition> pathCells = _activePath ?? Array.Empty<GridPosition>();
        _canvas.UpdatePathOverlay(pathCells, _pendingGoalCell);

        if (failure != _reportedFailure)
        {
            _reportedFailure = failure;

            if (failure != PathFailureReason.None)
            {
                _eventLog.Append("警示", $"规划失败 · {DescribeFailure(failure)}");
                UpdateRunStateControls(isRunning: false);
            }
        }
    }

    private static string DescribeFailure(PathFailureReason reason) => reason switch
    {
        PathFailureReason.OutOfBounds => "目的地超出地图范围",
        PathFailureReason.EndpointBlocked => "起点或目的地在障碍上",
        PathFailureReason.Unreachable => "当前地图内没有连通路径",
        _ => reason.ToString(),
    };

    // ---------------------------------------------------------------- 状态刷新

    private static string StateText(RobotState state) => state switch
    {
        RobotState.Idle => "空闲",
        RobotState.Moving => "移动中",
        RobotState.Blocked => "被阻挡",
        _ => state.ToString(),
    };

    private static Color StateColor(RobotState state) => state switch
    {
        RobotState.Idle => UiTheme.StateIdle,
        RobotState.Moving => UiTheme.StateMoving,
        RobotState.Blocked => UiTheme.StateWarn,
        _ => UiTheme.StateFault,
    };

    private void RefreshDetail(RobotSnapshot robot)
    {
        string stateText = StateText(robot.State);

        _robotDetail.Update(
            stateText,
            StateColor(robot.State),
            $"({robot.Cell.Row}, {robot.Cell.Column})",
            robot.Heading.ToDisplayName(),
            $"{robot.SpeedMps:0.00} / {robot.MaxSpeedMps:0.00} m/s",
            $"{robot.AccelerationMps2:0.0} m/s²");

        _robotRow.Text = $"{robot.RobotId} · {stateText}";

        // 状态栏遥测：文案里必须同时出现「机器人 R01」「格(r, c)」「朝向X」
        // 与「速度 x.xx / y.yy m/s」「加速度 z.z m/s²」这几种形态，
        // 验收脚本正是按这些模式从状态栏读取产品内部状态的。
        _robotLabel.Text = $"机器人 {robot.RobotId} · {stateText} · 格({robot.Cell.Row}, {robot.Cell.Column}) · 朝向{robot.Heading.ToDisplayName()} · {ModeText(robot.OperationMode)}";
        _robotLabel.ForeColor = StateColor(robot.State);
        _motionLabel.Text = $"速度 {robot.SpeedMps:0.00} / {robot.MaxSpeedMps:0.00} m/s · 加速度 {robot.AccelerationMps2:0.0} m/s²";

        // 事件流只在状态或所在格变化时留痕，避免 30FPS 刷屏。
        // 文案刻意不改用「格(14, 15)」这种形态：状态栏已用该形态承载遥测，
        // 事件流里重复出现会让按第一个匹配读取的脚本读到历史行。
        string marker = $"{robot.State}|{robot.Cell}";
        if (marker != _lastTelemetryMarker)
        {
            _lastTelemetryMarker = marker;
            _eventLog.Append(
                robot.State == RobotState.Blocked ? "警示" : "运动",
                $"{robot.RobotId} {stateText} @ {robot.Cell.Row}行{robot.Cell.Column}列 · 车头 {robot.Heading.ToDisplayName()}");
        }

        ReportBlockedOnce(robot);
    }

    private void RefreshMetrics(RobotSnapshot robot)
    {
        _tileRobot.Value = "1 / 1";

        _tileState.Value = StateText(robot.State);
        _tileState.SetAccent(StateColor(robot.State));

        // 任务与告警在 M4/M6 之前没有真实来源，显式显示占位而非伪造数字。
        _tileTask.Value = "—";
        _tileTask.SetAccent(UiTheme.TextMuted);

        _tileAlarm.Value = _alarmCount.ToString();
        _tileAlarm.SetAccent(_alarmCount > 0 ? UiTheme.StateFault : UiTheme.TextMuted);

        // 模式取自快照而非本地字段：它由仿真线程在命令执行时维护，
        // 界面只负责显示。若在 UI 侧自己推断，两者迟早会不一致。
        _tileMode.Value = ModeText(robot.OperationMode);
        _tileMode.SetAccent(robot.OperationMode == RobotOperationMode.Auto ? UiTheme.StateMoving : UiTheme.Accent);
    }

    private static string ModeText(RobotOperationMode mode) => mode switch
    {
        RobotOperationMode.Auto => "AUTO",
        RobotOperationMode.Manual => "MANUAL",
        _ => mode.ToString(),
    };

    private void ReportBlockedOnce(RobotSnapshot robot)
    {
        if (robot.State != RobotState.Blocked)
        {
            _lastBlockedNotice = null;
            return;
        }

        string notice = $"前方不可通行（目标格 {robot.Heading.Step(robot.Cell)}），已拒绝前进";
        if (notice == _lastBlockedNotice)
        {
            return;
        }

        _lastBlockedNotice = notice;
        _alarmCount++;
        _eventLog.Append("警示", notice);
        _engine.Enqueue(new SimulationCommand.Stop());
    }

    private void UpdateViewStatus()
    {
        _zoomLabel.Text = $"缩放 {_canvas.Zoom:0.00}×";
    }

    private void UpdateCursorStatus(GridCellEventArgs e)
    {
        _cursorLabel.Text = e.Cell is { } cell
            ? $"网格 ({cell.Row}, {cell.Column})  {e.WorldPosition}"
            : "网格 —";
    }
}
