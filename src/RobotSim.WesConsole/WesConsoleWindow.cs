namespace RobotSim.WesConsole;

/// <summary>
/// 独立窗口宿主，保留跨进程联调和窗口级诊断入口。
/// 日常联调优先使用 RCS 主窗口中的 WES 页面。
/// </summary>
internal sealed class WesConsoleWindow : Form
{
    public WesConsoleWindow(WesConsoleOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        Text = "RCS WES 联调控制台";
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.None;
        BackColor = Color.FromArgb(241, 246, 252);
        Font = new Font("Microsoft YaHei UI", 9f);
        ConfigureInitialBounds();

        Controls.Add(new WesConsoleView(options)
        {
            Dock = DockStyle.Fill,
        });
    }

    private void ConfigureInitialBounds()
    {
        float dpiScale;
        using (Graphics desktop = Graphics.FromHwnd(IntPtr.Zero))
        {
            dpiScale = Math.Max(desktop.DpiX / 96f, 0.75f);
        }

        int Scale(int designPixels) =>
            Math.Max(1, (int)Math.Round(designPixels * dpiScale));
        Rectangle work = Screen.PrimaryScreen?.WorkingArea
            ?? new Rectangle(0, 0, 1280, 800);
        int clientWidth = Math.Min(
            Scale(1100),
            Math.Max(work.Width - Scale(24), Scale(720)));
        int clientHeight = Math.Min(
            Scale(760),
            Math.Max(work.Height - Scale(40), Scale(620)));
        ClientSize = new Size(clientWidth, clientHeight);
        MinimumSize = new Size(
            Math.Min(Scale(900), clientWidth),
            Math.Min(Scale(680), clientHeight));
    }
}
