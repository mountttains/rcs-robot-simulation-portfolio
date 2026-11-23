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
    /// <summary>UI 刷新间隔，约 30FPS（手册 3.4 节建议值）。</summary>
    private const int RenderIntervalMs = 33;

    /// <summary>
    /// M1 使用的加速度。手册附录 A 把默认加速度列为待导师确认项，
    /// 因此这里显式声明为可调参数的当前取值，而不是包装成「默认值」隐藏起来。
    /// </summary>
    private const double AccelerationMps2 = 2.0;

    /// <summary>单轮仿真循环最多补算的 tick 数，避免系统卡顿后无限追赶（手册 3.4 节）。</summary>
    private const int MaxCatchUpTicksPerLoop = 5;

    /// <summary>速度调节范围，单位 m/s。下限取非零值，避免设置成 0 后机器人永远不动。</summary>
    private const double MinSpeedMps = 0.2;
    private const double MaxSpeedLimitMps = 5.0;

    /// <summary>加速度调节范围，单位 m/s²。</summary>
    private const double MinAccelerationMps2 = 0.2;
    private const double MaxAccelerationLimitMps2 = 10.0;

    private readonly GridCanvasControl _canvas = new();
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

    public MainForm()
    {
        Text = "RCS 机器人仿真 — M1 单机器人运动与键控";
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(640, 480);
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
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);

        // 布局完成后才能取到真实的客户区尺寸，此时再做自适应缩放。
        _canvas.ResetView();
        _canvas.Focus();
        UpdateViewStatus();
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

        _hintLabel.Spring = true;
        _hintLabel.TextAlign = ContentAlignment.MiddleLeft;
        _hintLabel.Text = "W/↑ 前进 · A/← 左转 · D/→ 右转 · 滚轮缩放 · 中键或空格+左键平移 · 双击或 Home 复位";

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

        // WinForms 按 z-order 反向处理 Dock：后加入的控件排在 z-order 前列，
        // 因此 Dock=Fill 的画布必须先加入，Top/Bottom 的兄弟控件后加入，
        // 否则画布会占满整个客户区并盖住参数面板与状态栏（实测会盖掉顶部 44px，
        // 导致地图上边框不可见，M0 网格验证脚本报「未能识别地图边框」）。
        Controls.Add(_canvas);
        Controls.Add(_controlPanel);
        Controls.Add(_statusStrip);
    }

    private void BuildControlPanel()
    {
        _controlPanel.Dock = DockStyle.Top;
        _controlPanel.Height = 44;
        _controlPanel.Padding = new Padding(8, 6, 8, 6);
        _controlPanel.BackColor = Color.FromArgb(240, 243, 247);

        var speedCaption = new Label
        {
            Text = "速度",
            AutoSize = true,
            Location = new Point(8, 12),
        };

        _speedTrackBar.Minimum = (int)(MinSpeedMps * 10);
        _speedTrackBar.Maximum = (int)(MaxSpeedLimitMps * 10);
        _speedTrackBar.TickFrequency = 5;
        _speedTrackBar.SmallChange = 1;
        _speedTrackBar.LargeChange = 5;
        _speedTrackBar.AutoSize = false;
        _speedTrackBar.Size = new Size(150, 28);
        _speedTrackBar.Location = new Point(44, 4);
        _speedTrackBar.Value = (int)(RobotDefaults.MaxSpeedMps * 10);

        _speedValueLabel.AutoSize = true;
        _speedValueLabel.Location = new Point(200, 12);
        _speedValueLabel.Text = $"{RobotDefaults.MaxSpeedMps:0.0} m/s";

        var accelerationCaption = new Label
        {
            Text = "加速度",
            AutoSize = true,
            Location = new Point(276, 12),
        };

        _accelerationTrackBar.Minimum = (int)(MinAccelerationMps2 * 10);
        _accelerationTrackBar.Maximum = (int)(MaxAccelerationLimitMps2 * 10);
        _accelerationTrackBar.TickFrequency = 10;
        _accelerationTrackBar.SmallChange = 1;
        _accelerationTrackBar.LargeChange = 5;
        _accelerationTrackBar.AutoSize = false;
        _accelerationTrackBar.Size = new Size(150, 28);
        _accelerationTrackBar.Location = new Point(330, 4);
        _accelerationTrackBar.Value = (int)(AccelerationMps2 * 10);

        _accelerationValueLabel.AutoSize = true;
        _accelerationValueLabel.Location = new Point(486, 12);
        _accelerationValueLabel.Text = $"{AccelerationMps2:0.0} m/s²";

        _demoRouteButton.Text = "自动演示";
        _demoRouteButton.AutoSize = false;
        _demoRouteButton.Size = new Size(84, 28);
        _demoRouteButton.Location = new Point(576, 6);

        _stopButton.Text = "停止";
        _stopButton.AutoSize = false;
        _stopButton.Size = new Size(60, 28);
        _stopButton.Location = new Point(666, 6);

        _controlPanel.Controls.AddRange(new Control[]
        {
            speedCaption,
            _speedTrackBar,
            _speedValueLabel,
            accelerationCaption,
            _accelerationTrackBar,
            _accelerationValueLabel,
            _demoRouteButton,
            _stopButton,
        });
    }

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
        _stopButton.Click += (_, _) => _engine.Enqueue(new SimulationCommand.Stop());
    }

    /// <summary>
    /// 把两个滑块的当前值作为一条命令投递。合并成一条命令是必要的：
    /// 分别投递会出现「先改速度、再改加速度」的中间态，运动中会产生一次无意义的轨迹跳变。
    /// </summary>
    private void ApplyMotionConfiguration()
    {
        double speed = _speedTrackBar.Value / 10.0;
        double acceleration = _accelerationTrackBar.Value / 10.0;

        _speedValueLabel.Text = $"{speed:0.0} m/s";
        _accelerationValueLabel.Text = $"{acceleration:0.0} m/s²";

        _engine.Enqueue(new SimulationCommand.ConfigureMotion(speed, acceleration));
    }

    private void StartDemoRoute()
    {
        SimulationSnapshot snapshot = _engine.GetSnapshot();
        IReadOnlyList<GridPosition> route = DemoRoutes.CreateRectangleLoop(
            _canvas.Map,
            snapshot.Robot.Cell);

        _engine.Enqueue(new SimulationCommand.FollowRoute(route));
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
