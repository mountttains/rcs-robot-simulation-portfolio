namespace RobotSim.WinForms.Controls;

/// <summary>顶部运行指标条。只展示调用方已计算好的计数与运行时间。</summary>
internal sealed class HeaderMetricsStrip : Control
{
    private static readonly string[] Labels =
    [
        "机器人总数",
        "在线机器人",
        "空闲机器人",
        "任务执行中",
        "任务总数",
        "运行时间",
    ];

    private static readonly string[] CompactLabels =
    [
        "机器人",
        "在线",
        "空闲",
        "执行中",
        "任务",
        "运行",
    ];

    private readonly Label[] _labelControls = new Label[Labels.Length];
    private readonly Label[] _valueControls = new Label[Labels.Length];

    public HeaderMetricsStrip()
    {
        SetStyle(
            ControlStyles.AllPaintingInWmPaint
            | ControlStyles.OptimizedDoubleBuffer
            | ControlStyles.ResizeRedraw
            | ControlStyles.UserPaint,
            true);
        BackColor = UiTheme.Header;
        TabStop = false;
        AccessibleName = "运行指标";

        for (int index = 0; index < Labels.Length; index++)
        {
            var label = new Label
            {
                Text = Labels[index],
                AutoSize = false,
                Font = UiTheme.FontSmall,
                ForeColor = Color.White,
                BackColor = Color.Transparent,
                TextAlign = ContentAlignment.MiddleCenter,
                UseMnemonic = false,
            };
            var value = new Label
            {
                Text = "0",
                AutoSize = false,
                Font = UiTheme.FontTitle,
                ForeColor = Color.White,
                BackColor = Color.Transparent,
                TextAlign = ContentAlignment.MiddleCenter,
                UseMnemonic = false,
            };
            _labelControls[index] = label;
            _valueControls[index] = value;
            Controls.Add(label);
            Controls.Add(value);
        }

        _valueControls[^1].Text = "00:00:00";
        Resize += (_, _) => LayoutMetrics();
        LayoutMetrics();
    }

    public void UpdateMetrics(
        int totalRobots,
        int onlineRobots,
        int idleRobots,
        int executingTasks,
        int totalTasks,
        double simulatedSeconds)
    {
        TimeSpan runtime = TimeSpan.FromSeconds(Math.Max(simulatedSeconds, 0.0));
        string[] values =
        [
            totalRobots.ToString(),
            onlineRobots.ToString(),
            idleRobots.ToString(),
            executingTasks.ToString(),
            totalTasks.ToString(),
            $"{(int)runtime.TotalHours:00}:{runtime.Minutes:00}:{runtime.Seconds:00}",
        ];
        for (int index = 0; index < values.Length; index++)
        {
            _valueControls[index].Text = values[index];
        }

        AccessibleDescription =
            $"{Labels[0]} {values[0]}，{Labels[1]} {values[1]}，" +
            $"{Labels[2]} {values[2]}，{Labels[3]} {values[3]}，" +
            $"{Labels[4]} {values[4]}，{Labels[5]} {values[5]}";
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);

        Graphics graphics = e.Graphics;
        graphics.Clear(BackColor);
        graphics.TextRenderingHint =
            System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

        int columnWidth = Math.Max(Width / Labels.Length, 1);
        for (int index = 1; index < Labels.Length; index++)
        {
            int x = index * columnWidth;
            using var divider = new Pen(UiTheme.HeaderMuted);
            graphics.DrawLine(
                divider,
                x,
                UiTheme.Scale(13),
                x,
                Height - UiTheme.Scale(13));
        }
    }

    private void LayoutMetrics()
    {
        int columnWidth = Math.Max(Width / Labels.Length, 1);
        bool compact = Width < UiTheme.Scale(660);
        for (int index = 0; index < Labels.Length; index++)
        {
            int left = index * columnWidth;
            int width = index == Labels.Length - 1
                ? Width - left
                : columnWidth;
            _labelControls[index].Text =
                compact ? CompactLabels[index] : Labels[index];
            _labelControls[index].SetBounds(
                left,
                UiTheme.Scale(7),
                width,
                UiTheme.Scale(20));
            _valueControls[index].SetBounds(
                left,
                UiTheme.Scale(28),
                width,
                Math.Max(Height - UiTheme.Scale(30), UiTheme.Scale(20)));
        }
    }
}
