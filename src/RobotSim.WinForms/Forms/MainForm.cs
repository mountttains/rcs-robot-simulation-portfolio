using System.Diagnostics;
using RobotSim.Core.Map;
using RobotSim.Core.Pathfinding;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;
using RobotSim.Core.Traffic;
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

    /// <summary>默认角速度，单位 度/秒。纪要要求转向按匀速处理，不设角加速度。</summary>
    private const double DefaultAngularSpeedDegPerSec = 90.0;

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

    /// <summary>
    /// v3 连续位姿多机引擎。界面从 v2 单机引擎迁移到它，是「一格一格」问题的根本修复。
    /// </summary>
    /// <remarks>
    /// v2 的 <c>SimulationEngine</c> 仍在代码里（其测试仍全绿），但界面不再驱动它。
    /// 保留而不删除，是因为迁移期需要随时对照旧行为，且删除会连带作废大量既有验收判据。
    /// </remarks>
    private readonly FleetSimulation _fleet;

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

    /// <summary>上一次记录下来的死锁环签名，避免同一环每帧重复写事件流。</summary>
    private string? _lastDeadlockSignature;

    /// <summary>验收演示第④步是否已下发位移指令。</summary>
    private bool _showcaseManualIssued;

    /// <summary>自动演示的矩形环线路径与当前进度。</summary>
    private IReadOnlyList<GridPosition>? _demoRoute;
    private int _demoRouteIndex;

    /// <summary>用户最近一次点击的目的地。规划失败时仍保留，用于在图上标出「点了哪里」。</summary>
    private GridPosition? _pendingGoalCell;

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

        // v3：连续位姿 + 梯形速度曲线 + 恒角速度转向 + 逐段预约。
        // 单机演示只放一台车，但引擎本身就是多机的（M4 直接加车即可）。
        _fleet = new FleetSimulation(map, new IntersectionMap(map), RobotDefaults.SimulationStepSeconds);

        GridPosition startCell = DemoScenarios.DefaultStartCell;
        WorldPosition startCenter = map.GetCellCenter(startCell);
        var robot = new AgvRobot(
            "R01",
            // 朝向取 0 弧度（正东），与地图坐标系的 +X 一致，避免开局就转一个 90°。
            new Pose2D(startCenter.XMeters, startCenter.YMeters, 0.0),
            RobotDefaults.MaxSpeedMps,
            AccelerationMps2,
            DefaultAngularSpeedDegPerSec);

        _fleet.AddRobot(robot);

        BuildLayout();
        WireEvents();

        UpdateRunStateControls(isRunning: false);
        RefreshFleet(_fleet.GetSnapshot());
        _eventLog.Append(
            "系统",
            $"启动 · 场地 {map.Rows}×{map.Columns} · 单格 {map.CellSizeMeters:0.00} m · 车辆 {robot.RobotId} 就位 · " +
            $"加速度 {AccelerationMps2:0.0} m/s² · 角速度 {DefaultAngularSpeedDegPerSec:0}°/s");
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

        // 键盘控制直接转成 v3 指令：W/S 走 Move 正负位移，A/D 走 Turn 正负角度。
        // 不再有「前进一格」这种业务概念——真机也只认位移量。
        _canvas.SimulationCommandRequested += (_, command) =>
        {
            RobotCommand? hardware = command switch
            {
                SimulationCommand.MoveForward => new RobotCommand.Move(_canvas.Map.CellSizeMeters),
                SimulationCommand.TurnLeft => new RobotCommand.Turn(-90.0),
                SimulationCommand.TurnRight => new RobotCommand.Turn(90.0),
                _ => null,
            };

            if (hardware is not null)
            {
                _fleet.Robots[0].PutCommand(hardware);
                _eventLog.Append("输入", DescribeCommand(command));
            }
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
        _reportedFailure = PathFailureReason.None;

        _fleet.SetGoal("R01", cell);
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
        if (_pendingGoalCell is null)
        {
            // 没有可取消的东西时不出声。右键经常被随手按下，刷一条「已取消」只是噪音。
            _canvas.Focus();
            return;
        }

        StopRobot();
        _eventLog.Append("系统", "取消目的地 · 路线已清除，位姿保留");
        _canvas.Focus();
    }

    /// <summary>清掉画面上的路径高亮与目的地标记。</summary>
    private void ClearGoalOverlay()
    {
        _pendingGoalCell = null;
        _canvas.UpdatePathOverlay(null, null);
    }

    /// <summary>立即停车：丢弃引擎里的目标并清空指令槽。</summary>
    private void StopRobot()
    {
        _fleet.StopAll();
        _lastBlockedNotice = null;
        ClearGoalOverlay();
        UpdateRunStateControls(isRunning: false);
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
        StopRobot();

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

        // 原地改���数：v3 的 Reconfigure 保留已走距离与当前速度，
        // 下一帧沿新上限/新加速度自然收敛，不会因拖动滑杆造出速度跳变。
        foreach (AgvRobot robot in _fleet.Robots)
        {
            robot.ReconfigureMotion(speed, acceleration);
        }

        _eventLog.Append("参数", $"速度 {speed:0.0} m/s · 加速度 {acceleration:0.0} m/s²");
    }

    private void UpdateMotionValueLabels()
    {
        _speedValueLabel.Text = $"{_speedTrackBar.Value / 10.0:0.0} m/s";
        _accelerationValueLabel.Text = $"{_accelerationTrackBar.Value / 10.0:0.0} m/s²";
    }

    private void StartDemoRoute()
    {
        // 自动演示改为沿矩形环线逐点下达目标：v3 引擎自己负责逐段预约与指令下发，
        // 界面不能再干预中间过程（那正是旧模型“整条路线塞进队列”的错误做法）。
        FleetSnapshot snapshot = _fleet.GetSnapshot();
        if (snapshot.Robots.Count == 0)
        {
            return;
        }

        IReadOnlyList<GridPosition> route = DemoRoutes.CreateRectangleLoop(_canvas.Map, snapshot.Robots[0].Cell);
        if (route.Count == 0)
        {
            return;
        }

        // 先只设环线首格作为目标；到达后再推下一格。
        _demoRoute = route;
        _demoRouteIndex = 0;
        AdvanceDemoRoute();
        _eventLog.Append("任务", $"自动演示启动 · 环线 {route.Count} 个节点");
        _canvas.Focus();
    }

    /// <summary>把自动演示的下一格设为当前目标，并把索引前移。</summary>
    private void AdvanceDemoRoute()
    {
        if (_demoRoute is null || _demoRouteIndex >= _demoRoute.Count - 1)
        {
            _demoRoute = null;
            return;
        }

        _demoRouteIndex++;
        GridPosition next = _demoRoute[_demoRouteIndex];
        _fleet.SetGoal("R01", next);
        UpdateRunStateControls(isRunning: true);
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

        _eventLog.Append("系统", "验收演示开始 · 视图复位 → 算法对比 → 逐段导航 → 转向与位移");

        _canvas.ResetView();
        _eventLog.Append("演示", "① 视图复位 · 整图居中");

        FleetSnapshot snapshot = _fleet.GetSnapshot();
        GridPosition from = snapshot.Robots[0].Cell;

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
        _showcaseManualIssued = false;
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
    private void PollShowcase(AgvSnapshot robot)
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
                // 到达判据：调度状态变成 Arrived，且目的地标记已清。
                if (robot.State == DispatchState.Arrived && _pendingGoalCell is null)
                {
                    _eventLog.Append("演示", $"③ 导航到达 {robot.Cell} · 已沿路径绕过障碍");

                    // 课题 3 的键控：右转后前进一格，直接下发 v3 指令。
                    // 与真实按键走同一条 PutCommand 路径，只是不需要人工按键。
                    AgvRobot agv = _fleet.Robots[0];
                    agv.PutCommand(new RobotCommand.Turn(90.0));
                    _eventLog.Append("演示", "④ 右转 90° · 前进一格（连续位姿，无瞬移）");
                    EnterShowcaseStage(ShowcaseStage.Manual);
                }

                break;

            case ShowcaseStage.Manual:
                if (robot.State == DispatchState.Idle && robot.SpeedMps <= 0.01)
                {
                    // 转向已完成 → 下发位移指令，然后结束演示。
                    if (_showcaseManualIssued)
                    {
                        _eventLog.Append("系统", "验收演示完成 · 连续位姿 + 逐段下发已演示");
                        EndShowcase(null);
                    }
                    else
                    {
                        _showcaseManualIssued = true;
                        _fleet.Robots[0].PutCommand(new RobotCommand.Move(_canvas.Map.CellSizeMeters));
                    }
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

        for (int i = 0; i < ticks; i++)
        {
            _fleet.Step();
        }

        FleetSnapshot snapshot = _fleet.GetSnapshot();
        _canvas.UpdateFleetSnapshot(snapshot.Robots);
        RefreshFleet(snapshot);

        bool isRunning = snapshot.Robots.Any(r => r.State is DispatchState.Executing or DispatchState.AwaitingReservation);
        if (isRunning != _isRunning)
        {
            _isRunning = isRunning;
            UpdateRunStateControls(isRunning);
        }
    }

    /// <summary>
    /// 把多机快照刷到各分区。单机演示阶段只取第一台车做详情展示。
    /// </summary>
    private void RefreshFleet(FleetSnapshot snapshot)
    {
        if (snapshot.Robots.Count == 0)
        {
            return;
        }

        AgvSnapshot robot = snapshot.Robots[0];

        RefreshDetail(robot);
        RefreshMetrics(snapshot);
        RefreshPathOverlay(robot);

        // 死锁是调度正确性的最高级别异常，一旦检出必须立刻可见。
        if (snapshot.DeadlockCycle.Count > 0 && _lastDeadlockSignature != string.Join(">", snapshot.DeadlockCycle))
        {
            _lastDeadlockSignature = string.Join(">", snapshot.DeadlockCycle);
            _eventLog.Append("警示", $"检出死锁环 · {string.Join(" → ", snapshot.DeadlockCycle)}");
            _alarmCount++;
        }
    }

    /// <summary>
    /// 把当前目标格的规划结果刷到画布上。
    /// </summary>
    /// <remarks>
    /// 路径直接从引擎按需规划一次用于显示，而不是每帧读引擎内部字段：
    /// v3 引擎里路径属于调度内部状态，没有对外暴露的 LastPath，
    /// 界面要画路径就自己算一次，避免为了显示而在引擎上开一个只为 UI 服务的口子。
    /// </remarks>
    private void RefreshPathOverlay(AgvSnapshot robot)
    {
        if (_pendingGoalCell is not { } goal)
        {
            _canvas.UpdatePathOverlay(Array.Empty<GridPosition>(), null);
            return;
        }

        PathResult path = Pathfinder.FindPath(_canvas.Map, robot.Cell, goal);
        if (!path.Success)
        {
            if (_reportedFailure != path.FailureReason)
            {
                _reportedFailure = path.FailureReason;
                _eventLog.Append("警示", $"规划失败 · {DescribeFailure(path.FailureReason)}");
            }

            _canvas.UpdatePathOverlay(Array.Empty<GridPosition>(), goal);
            return;
        }

        _reportedFailure = PathFailureReason.None;

        // 到达后路径要从画面上消失，否则会永久留着一条已走完的绿线。
        if (robot.Cell == goal && robot.State == DispatchState.Arrived)
        {
            _pendingGoalCell = null;
            _canvas.UpdatePathOverlay(Array.Empty<GridPosition>(), null);
            return;
        }

        _canvas.UpdatePathOverlay(path.Cells, goal);
    }

    private static string DescribeFailure(PathFailureReason reason) => reason switch
    {
        PathFailureReason.OutOfBounds => "目的地超出地图范围",
        PathFailureReason.EndpointBlocked => "起点或目的地在障碍上",
        PathFailureReason.Unreachable => "当前地图内没有连通路径",
        _ => reason.ToString(),
    };

    // ---------------------------------------------------------------- 状态刷新

    private static string StateText(DispatchState state) => state switch
    {
        DispatchState.Idle => "空闲",
        DispatchState.AwaitingReservation => "申请预约",
        DispatchState.Executing => "移动中",
        DispatchState.Waiting => "等待让行",
        DispatchState.Arrived => "已到达",
        _ => state.ToString(),
    };

    private static Color StateColor(DispatchState state) => state switch
    {
        DispatchState.Idle => UiTheme.StateIdle,
        DispatchState.Executing => UiTheme.StateMoving,
        DispatchState.AwaitingReservation => UiTheme.StateMoving,
        DispatchState.Waiting => UiTheme.StateWarn,
        DispatchState.Arrived => UiTheme.StateIdle,
        _ => UiTheme.StateFault,
    };

    private void RefreshDetail(AgvSnapshot robot)
    {
        string stateText = StateText(robot.State);

        _robotDetail.Update(
            stateText,
            StateColor(robot.State),
            $"({robot.Cell.Row}, {robot.Cell.Column})",
            $"{Pose2D.ToNormalizedDegrees(robot.Pose.ThetaRadians):0}° ({robot.Pose.CompassName})",
            $"{robot.SpeedMps:0.00} m/s",
            $"{AccelerationMps2:0.0} m/s²");

        _robotRow.Text = $"{robot.RobotId} · {stateText}";

        // 状态栏遥测：文案里必须同时出现「机器人 R01」「格(r, c)」「朝向X」
        // 与「速度 x.xx / y.yy m/s」「加速度 z.z m/s²」这几种形态，
        // 验收脚本正是按这些模式从状态栏读取产品内部状态的。
        _robotLabel.Text =
            $"机器人 {robot.RobotId} · {stateText} · 格({robot.Cell.Row}, {robot.Cell.Column}) · " +
            $"朝向{Pose2D.ToNormalizedDegrees(robot.Pose.ThetaRadians):0}° · {(robot.GoalCell is null ? "无目标" : "有目标")}";
        _robotLabel.ForeColor = StateColor(robot.State);

        // 速度文案保留「速度 x.xx / y.yy m/s」形态，验收脚本按它读取速度。
        _motionLabel.Text =
            $"速度 {robot.SpeedMps:0.00} / {RobotDefaults.MaxSpeedMps:0.00} m/s · 加速度 {AccelerationMps2:0.0} m/s²";

        // 事件流只在状态或所在格变化时留痕，避免 30FPS 刷屏。
        string marker = $"{robot.State}|{robot.Cell}";
        if (marker != _lastTelemetryMarker)
        {
            _lastTelemetryMarker = marker;
            _eventLog.Append(
                robot.State == DispatchState.Waiting ? "警示" : "运动",
                $"{robot.RobotId} {stateText} @ {robot.Cell.Row}行{robot.Cell.Column}列 · 车头 {Pose2D.ToNormalizedDegrees(robot.Pose.ThetaRadians):0}°");
        }
    }

    private void RefreshMetrics(FleetSnapshot snapshot)
    {
        int total = snapshot.Robots.Count;
        int active = snapshot.Robots.Count(r => r.State is not DispatchState.Idle and not DispatchState.Arrived);

        _tileRobot.Value = $"{total} / {total}";

        AgvSnapshot first = snapshot.Robots[0];
        _tileState.Value = StateText(first.State);
        _tileState.SetAccent(StateColor(first.State));

        // 任务与告警在任务系统落地前没有真实来源，显式显示占位而非伪造数字。
        _tileTask.Value = "—";
        _tileTask.SetAccent(UiTheme.TextMuted);

        _tileAlarm.Value = _alarmCount.ToString();
        _tileAlarm.SetAccent(_alarmCount > 0 ? UiTheme.StateFault : UiTheme.TextMuted);

        // 模式由「有没有目标」推导：v3 引擎不再有独立的手动/自动枚举，
        // 有目标即调度驱动（AUTO），无目标即待命（MANUAL）。
        bool isAuto = snapshot.Robots.Any(r => r.GoalCell is not null);
        _tileMode.Value = isAuto ? "AUTO" : "MANUAL";
        _tileMode.SetAccent(isAuto ? UiTheme.StateMoving : UiTheme.Accent);

        _ = active;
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
        _fleet.Robots[0].Stop();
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
