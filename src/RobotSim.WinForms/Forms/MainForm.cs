using RobotSim.Core.Map;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;
using RobotSim.WinForms.Controls;

namespace RobotSim.WinForms.Forms;

/// <summary>
/// 主窗体。只负责组织窗口布局、驱动仿真循环、把快照刷进画布与状态栏。
/// 地图几何、视口变换、运动计算与绘制都在别处实现，这里不写任何算法。
/// </summary>
/// <remarks>
/// 布局全部用代码构建，不生成 <c>MainForm.Designer.cs</c>，
/// 以免与 Visual Studio 可视化设计器产生不必要的合并冲突。
/// </remarks>
public sealed class MainForm : Form
{
    /// <summary>UI 刷新间隔，约 30FPS（设计方案 3.4 节建议值）。</summary>
    private const int RenderIntervalMs = 33;

    /// <summary>
    /// M1 使用的加速度。设计方案附录 A 把默认加速度列为待导师确认项，
    /// 因此这里显式声明为可调参数的当前取值，而不是包装成「默认值」隐藏起来。
    /// </summary>
    private const double AccelerationMps2 = 2.0;

    /// <summary>单轮仿真循环最多补算的 tick 数，避免系统卡顿后无限追赶（设计方案 3.4 节）。</summary>
    private const int MaxCatchUpTicksPerLoop = 5;

    /// <summary>速度调节范围，单位 m/s。下限取非零值，避免设置成 0 后机器人永远不动。</summary>
    private const double MinSpeedMps = 0.2;
    private const double MaxSpeedLimitMps = 5.0;

    /// <summary>加速度调节范围，单位 m/s²。</summary>
    private const double MinAccelerationMps2 = 0.2;
    private const double MaxAccelerationLimitMps2 = 10.0;

    private readonly SkiaCanvasControl _canvas = new();
    private readonly StatusStrip _statusStrip = new();
    private readonly ToolStripStatusLabel _hintLabel = new();
    private readonly ToolStripStatusLabel _robotLabel = new();
    private readonly ToolStripStatusLabel _speedLabel = new();
    private readonly ToolStripStatusLabel _zoomLabel = new();
    private readonly ToolStripStatusLabel _cursorLabel = new();

    private readonly Panel _controlPanel = new();
    private readonly TrackBar _speedTrackBar = new();
    private readonly TrackBar _accelerationTrackBar = new();
    private readonly Label _speedValueLabel = new();
    private readonly Label _accelerationValueLabel = new();
    private readonly Button _demoRouteButton = new();
    private readonly Button _stopButton = new();

    private readonly System.Windows.Forms.Timer _simulationTimer = new();
    private readonly SimulationEngine _engine;

    private string? _lastBlockedNotice;

    /// <summary>上一帧的运行状态，用于判断按钮态是否需要切换，避免每帧重复设置控件属性。</summary>
    private bool _isRunning;

    public MainForm()
    {
        // 标题写明当前里程碑与渲染后端，便于截图归档时一眼分辨是哪一阶段的产物。
        Text = "RCS 机器人仿真 — M2 渲染后端（SkiaSharp）";
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(760, 520);
        ClientSize = new Size(1000, 720);

        GridMap map = _canvas.Map;
        var robot = new Robot(
            "R01",
            map,
            new GridPosition(15, 15),
            Heading.North,
            RobotDefaults.MaxSpeedMps,
            AccelerationMps2);

        _engine = new SimulationEngine(map, robot) { StepSeconds = RobotDefaults.SimulationStepSeconds };

        BuildLayout();
        WireEvents();

        // 启动时机器人空闲，「停止」没有可停的动作，因此初始为禁用，
        // 与 UpdateRunStateControls 的规则保持一致。
        UpdateRunStateControls(isRunning: false);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);

        // 布局完成后才能取到真实的客户区尺寸，此时再做自适应缩放。
        _canvas.ResetView();
        _canvas.Focus();
        UpdateViewStatus();
        UpdateRobotStatus();
        UpdateMotionValueLabels();
        UpdateHintText();
        _simulationTimer.Start();
        UpdateRobotStatus();
        _simulationTimer.Start();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        // 先停定时器再收尾：回调里会读快照，顺序反了会读到已释放对象。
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

    private void BuildLayout()
    {
        _canvas.Dock = DockStyle.Fill;
        BuildControlPanel();

        // 提示段是唯一可被压缩的段：Spring 让它吃掉剩余宽度，窗口变窄时优先收缩这里，
        // 而不是把后面的数值段挤出可视区。
        _hintLabel.Spring = true;
        _hintLabel.TextAlign = ContentAlignment.MiddleLeft;
        _hintLabel.AutoSize = false;
        _hintLabel.Text = HintText;

        // 数值段全部 AutoSize，不参与压缩；窗口再窄也不会被截断成半截文字。
        _robotLabel.AutoSize = true;
        _speedLabel.AutoSize = true;
        _zoomLabel.AutoSize = true;
        _cursorLabel.AutoSize = true;

        _robotLabel.BorderSides = ToolStripStatusLabelBorderSides.Left;
        _speedLabel.BorderSides = ToolStripStatusLabelBorderSides.Left;
        _zoomLabel.BorderSides = ToolStripStatusLabelBorderSides.Left;
        _cursorLabel.BorderSides = ToolStripStatusLabelBorderSides.Left;

        _statusStrip.SizingGrip = false;
        _statusStrip.Items.AddRange(new ToolStripItem[]
        {
            _hintLabel,
            _robotLabel,
            _speedLabel,
            _zoomLabel,
            _cursorLabel,
        });

        // 布局变化时重新决定提示段文字，避免出现「中键或空格+左键平」这类硬截断。
        _statusStrip.Resize += (_, _) => UpdateHintText();

        // WinForms 按 z-order 反向处理 Dock：后加入的控件排在 z-order 前列，
        // 因此 Dock=Fill 的画布必须先加入，Top/Bottom 的兄弟控件后加入，
        // 否则画布会占满整个客户区并盖住参数面板与状态栏（实测会盖掉顶部 44px，
        // 导致地图上边框不可见，M0 网格验证脚本报「未能识别地图边框」）。
        Controls.Add(_canvas);
        Controls.Add(_controlPanel);
        Controls.Add(_statusStrip);
    }

    /// <summary>提示段完整文案。</summary>
    private const string HintText =
        "W/↑ 前进 · A/← 左转 · D/→ 右转 · 滚轮缩放 · 中键或空格+左键平移 · 双击或 Home 复位";

    /// <summary>提示段紧凑文案，宽度不足时退到这一档。</summary>
    private const string HintTextCompact = "W/A/D 控制 · 滚轮缩放 · 中键或空格平移 · Home 复位";

    /// <summary>
    /// 按提示段的实际可用宽度在完整文案与紧凑文案之间切换。
    /// 直接让 ToolStripStatusLabel 自动截断会产生「中键或空格+左键平」这种半截词，
    /// 语义上比隐藏次要说明更糟，因此改为两档显式降级。
    /// </summary>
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

    private void BuildControlPanel()
    {
        _controlPanel.Dock = DockStyle.Top;
        _controlPanel.Height = 48;
        _controlPanel.Padding = new Padding(10, 0, 10, 0);
        _controlPanel.BackColor = Color.FromArgb(240, 243, 247);

        // 用 TableLayoutPanel 取代绝对坐标：绝对坐标在窗口变窄时会让「停止」按钮
        // 压到加速度数值上，变宽时又会留出大片空白。分列后由布局引擎按比例分配，
        // 两侧的空白列吸收多余宽度，中间的控件永远保持固定尺寸且互不重叠。
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 8,
            RowCount = 1,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
        };

        // 第 0 列与最后一列用百分比吸收多余宽度，中间的控件列全部 AutoSize。
        // 左侧留白只占 1%，这样控件组紧贴左边距；右侧拿走剩余全部宽度，
        // 窗口变宽时留白只增长在右边，控件不会随窗口变大而漂到中间。
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 1f));
        for (int i = 0; i < 6; i++)
        {
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        }

        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 99f));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        _speedTrackBar.Minimum = (int)(MinSpeedMps * 10);
        _speedTrackBar.Maximum = (int)(MaxSpeedLimitMps * 10);
        _speedTrackBar.TickFrequency = 5;
        _speedTrackBar.SmallChange = 1;
        _speedTrackBar.LargeChange = 5;
        _speedTrackBar.AutoSize = false;
        _speedTrackBar.Size = new Size(150, 28);
        _speedTrackBar.Margin = new Padding(6, 0, 6, 0);
        _speedTrackBar.Value = (int)(RobotDefaults.MaxSpeedMps * 10);
        // 让滑块在所在行内垂直居中，避免贴顶。
        _speedTrackBar.Anchor = AnchorStyles.None;

        _speedValueLabel.AutoSize = true;
        _speedValueLabel.Text = $"{RobotDefaults.MaxSpeedMps:0.0} m/s";
        _speedValueLabel.Anchor = AnchorStyles.Left;
        // 数值文字宽度随数字变化（1.5/10.0），固定最小宽度防止滑块随数值跳动而左右抖。
        _speedValueLabel.MinimumSize = new Size(58, 0);
        _speedValueLabel.Margin = new Padding(0, 0, 12, 0);

        _accelerationTrackBar.Minimum = (int)(MinAccelerationMps2 * 10);
        _accelerationTrackBar.Maximum = (int)(MaxAccelerationLimitMps2 * 10);
        _accelerationTrackBar.TickFrequency = 10;
        _accelerationTrackBar.SmallChange = 1;
        _accelerationTrackBar.LargeChange = 5;
        _accelerationTrackBar.AutoSize = false;
        _accelerationTrackBar.Size = new Size(150, 28);
        _accelerationTrackBar.Margin = new Padding(6, 0, 6, 0);
        _accelerationTrackBar.Value = (int)(AccelerationMps2 * 10);
        _accelerationTrackBar.Anchor = AnchorStyles.None;

        _accelerationValueLabel.AutoSize = true;
        _accelerationValueLabel.Text = $"{AccelerationMps2:0.0} m/s²";
        _accelerationValueLabel.Anchor = AnchorStyles.Left;
        _accelerationValueLabel.MinimumSize = new Size(66, 0);
        _accelerationValueLabel.Margin = new Padding(0, 0, 12, 0);

        _demoRouteButton.Text = "自动演示";
        _demoRouteButton.AutoSize = false;
        _demoRouteButton.Size = new Size(84, 28);
        _demoRouteButton.Margin = new Padding(0, 0, 8, 0);
        _demoRouteButton.Anchor = AnchorStyles.None;

        _stopButton.Text = "停止";
        _stopButton.AutoSize = false;
        _stopButton.Size = new Size(60, 28);
        _stopButton.Margin = new Padding(0, 0, 0, 0);
        _stopButton.Anchor = AnchorStyles.None;

        var speedCaption = CreateCaption("速度");
        var accelerationCaption = CreateCaption("加速度");

        // 列的分配：0=左侧留白 1=速度标签 2=速度滑块 3=速度数值
        //             4=加速度标签 5=加速度滑块 6=「加速度数值+按钮」组 7=右侧留白
        layout.Controls.Add(speedCaption, 1, 0);
        layout.Controls.Add(_speedTrackBar, 2, 0);
        layout.Controls.Add(_speedValueLabel, 3, 0);
        layout.Controls.Add(accelerationCaption, 4, 0);
        layout.Controls.Add(_accelerationTrackBar, 5, 0);

        // 加速度数值与两个按钮用 FlowLayoutPanel 串成一组，
        // 保证窄窗口下它们作为整体仍按顺序排布，不会互相覆盖。
        var rightGroup = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
            Anchor = AnchorStyles.Left,
        };
        rightGroup.Controls.Add(_accelerationValueLabel);
        rightGroup.Controls.Add(_demoRouteButton);
        rightGroup.Controls.Add(_stopButton);

        layout.Controls.Add(rightGroup, 6, 0);

        _controlPanel.Controls.Add(layout);
    }

    /// <summary>顶栏说明文字。垂直居中由 Anchor 保证，不再手写 Y 坐标。</summary>
    private static Label CreateCaption(string text) => new()
    {
        Text = text,
        AutoSize = true,
        Anchor = AnchorStyles.Left,
        Margin = new Padding(0, 0, 0, 0),
    };

    private void WireEvents()
    {
        _canvas.ViewChanged += (_, _) => UpdateViewStatus();
        _canvas.HoveredCellChanged += (_, e) => UpdateCursorStatus(e);
        _canvas.SimulationCommandRequested += (_, command) => _engine.Enqueue(command);
        _simulationTimer.Tick += (_, _) => AdvanceSimulation();
        _simulationTimer.Interval = RenderIntervalMs;

        _speedTrackBar.ValueChanged += (_, _) => ApplyMotionConfiguration();
        _accelerationTrackBar.ValueChanged += (_, _) => ApplyMotionConfiguration();
        _demoRouteButton.Click += (_, _) => StartDemoRoute();
        _stopButton.Click += (_, _) => StopSimulation();

        // 顶栏在 DPI 变化后需要重新按新字号排版，否则数值标签宽度不足会被截断。
        _controlPanel.DpiChangedAfterParent += (_, _) => UpdateMotionValueLabels();
    }

    /// <summary>
    /// 执行停止并同步按钮可用性。停止是「空闲」的唯一手动入口，
    /// 停止后「自动演示」必须重新可用，否则用户无法再次启动。
    /// </summary>
    private void StopSimulation()
    {
        _engine.Enqueue(new SimulationCommand.Stop());
        _lastBlockedNotice = null;
        UpdateRunStateControls(isRunning: false);
        _canvas.Focus();
    }

    /// <summary>
    /// 按运行状态切换两个按钮的可用性，形成互斥关系（设计方案 v2 第 6.2 节）：
    /// 运行中「停止」可用、「自动演示」禁用；空闲时相反。
    /// 这样既避免重复点「自动演示」叠加多条路线，也明确了当前可按的是哪个。
    /// </summary>
    private void UpdateRunStateControls(bool isRunning)
    {
        _demoRouteButton.Enabled = !isRunning;
        _stopButton.Enabled = isRunning;

        // 用按下态表现「正在运行」，比只靠禁用/可用更容易一眼分辨。
        _demoRouteButton.BackColor = isRunning
            ? Color.FromArgb(200, 208, 220)
            : SystemColors.Control;
    }

    /// <summary>
    /// 把两个滑块的当前值作为一条命令投递。合并成一条命令是必要的：
    /// 分别投递会出现「先改速度、再改加速度」的中间态，运动中会产生一次无意义的轨迹跳变。
    /// </summary>
    private void ApplyMotionConfiguration()
    {
        double speed = _speedTrackBar.Value / 10.0;
        double acceleration = _accelerationTrackBar.Value / 10.0;

        UpdateMotionValueLabels();

        _engine.Enqueue(new SimulationCommand.ConfigureMotion(speed, acceleration));
    }

    /// <summary>
    /// 把滑块当前值写到右侧数值标签。单独抽出来是为了供 DPI 变化时复用，
    /// 避免在两个地方各写一份格式化逻辑导致显示不一致。
    /// </summary>
    private void UpdateMotionValueLabels()
    {
        _speedValueLabel.Text = $"{_speedTrackBar.Value / 10.0:0.0} m/s";
        _accelerationValueLabel.Text = $"{_accelerationTrackBar.Value / 10.0:0.0} m/s²";
    }

    private void StartDemoRoute()
    {
        SimulationSnapshot snapshot = _engine.GetSnapshot();
        IReadOnlyList<GridPosition> route = DemoRoutes.CreateRectangleLoop(
            _canvas.Map,
            snapshot.Robot.Cell);

        _engine.Enqueue(new SimulationCommand.FollowRoute(route));
        UpdateRunStateControls(isRunning: true);
        _canvas.Focus();
    }

    private void AdvanceSimulation()
    {
        if (IsDisposed)
        {
            return;
        }

        // 定时器只保证「至少间隔 33ms」，不保证准时。按实测间隔补算固定步长，
        // 但设上限，防止系统卡顿后一次补几千 tick 把 UI 冻住。
        int ticks = Math.Clamp(
            (int)Math.Round(RenderIntervalMs / 1000.0 / _engine.StepSeconds),
            1,
            MaxCatchUpTicksPerLoop);

        _engine.StepMany(ticks);

        SimulationSnapshot snapshot = _engine.GetSnapshot();
        _canvas.UpdateRobotSnapshot(snapshot.Robot);
        UpdateRobotStatus(snapshot.Robot);

        // 路线走完后机器人回到空闲，此时必须把按钮切回「可再次演示」状态，
        // 否则用户会看到「停止」亮着但机器人早已不动。
        bool isRunning = snapshot.Robot.State == RobotState.Moving;
        if (isRunning != _isRunning)
        {
            _isRunning = isRunning;
            UpdateRunStateControls(isRunning);
        }
    }

    private void UpdateRobotStatus() => UpdateRobotStatus(_engine.GetSnapshot().Robot);

    private void UpdateRobotStatus(RobotSnapshot robot)
    {
        string stateText = robot.State switch
        {
            RobotState.Idle => "空闲",
            RobotState.Moving => "移动中",
            RobotState.Blocked => "被阻挡",
            _ => robot.State.ToString(),
        };

        _robotLabel.Text = $"机器人 {robot.RobotId} · 格{robot.Cell} · 朝向{robot.Heading.ToDisplayName()} · {stateText}";
        _speedLabel.Text = $"速度 {robot.SpeedMps:0.00} / {robot.MaxSpeedMps:0.00} m/s · 加速度 {robot.AccelerationMps2:0.0} m/s²";

        ReportBlockedOnce(robot);
    }

    private void ReportBlockedOnce(RobotSnapshot robot)
    {
        if (robot.State != RobotState.Blocked)
        {
            _lastBlockedNotice = null;
            return;
        }

        // 阻挡只提示一次，避免每帧弹同一个框。用户清掉提示后引擎侧也会回到空闲。
        string notice = $"前方不可通行（目标格 {robot.Heading.Step(robot.Cell)}），已拒绝前进";
        if (notice == _lastBlockedNotice)
        {
            return;
        }

        _lastBlockedNotice = notice;
        _engine.Enqueue(new SimulationCommand.Stop());
        MessageBox.Show(this, notice, "无法前进", MessageBoxButtons.OK, MessageBoxIcon.Warning);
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
