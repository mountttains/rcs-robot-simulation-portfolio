using RobotSim.Core.Map;
using RobotSim.WinForms.Controls;

namespace RobotSim.WinForms.Forms;

/// <summary>
/// 主窗体。只负责组织窗口布局，并把画布的视口与命中事件转成状态栏文字。
/// 地图几何、视口变换和绘制都在别处实现，这里不写任何坐标换算。
/// </summary>
/// <remarks>
/// 布局全部用代码构建，不生成 <c>MainForm.Designer.cs</c>，
/// 以免与 Visual Studio 可视化设计器产生不必要的合并冲突。
/// </remarks>
public sealed class MainForm : Form
{
    private readonly GridCanvasControl _canvas = new();
    private readonly StatusStrip _statusStrip = new();
    private readonly ToolStripStatusLabel _hintLabel = new();
    private readonly ToolStripStatusLabel _zoomLabel = new();
    private readonly ToolStripStatusLabel _cursorLabel = new();
    private readonly ToolStripStatusLabel _worldLabel = new();

    public MainForm()
    {
        Text = "RCS 机器人仿真 — M0 网格视口";
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(640, 480);
        ClientSize = new Size(1000, 720);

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
    }

    private void BuildLayout()
    {
        _canvas.Dock = DockStyle.Fill;

        _hintLabel.Spring = true;
        _hintLabel.TextAlign = ContentAlignment.MiddleLeft;
        _hintLabel.Text = "滚轮缩放 · 中键或空格+左键平移 · 双击或 Home 复位";

        _zoomLabel.BorderSides = ToolStripStatusLabelBorderSides.Left;
        _cursorLabel.BorderSides = ToolStripStatusLabelBorderSides.Left;
        _worldLabel.BorderSides = ToolStripStatusLabelBorderSides.Left;

        _statusStrip.SizingGrip = false;
        _statusStrip.Items.AddRange(new ToolStripItem[]
        {
            _hintLabel,
            _zoomLabel,
            _cursorLabel,
            _worldLabel,
        });

        // 先加画布再加状态栏，保证 Dock 顺序为“状态栏贴底、画布填满剩余区域”。
        Controls.Add(_canvas);
        Controls.Add(_statusStrip);
    }

    private void WireEvents()
    {
        _canvas.ViewChanged += (_, _) => UpdateViewStatus();
        _canvas.HoveredCellChanged += (_, e) => UpdateCursorStatus(e);
    }

    private void UpdateViewStatus()
    {
        _zoomLabel.Text = $"缩放 {_canvas.Zoom:0.00}×";
    }

    private void UpdateCursorStatus(GridCellEventArgs e)
    {
        _cursorLabel.Text = e.Cell is { } cell
            ? $"网格 ({cell.Row}, {cell.Column})"
            : "网格 —";

        _worldLabel.Text = double.IsNaN(e.WorldPosition.XMeters) || double.IsNaN(e.WorldPosition.YMeters)
            ? "世界 —"
            : $"世界 {e.WorldPosition}";
    }
}
