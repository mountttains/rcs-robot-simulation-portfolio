using RobotSim.Core.Metrics;

namespace RobotSim.WinForms.Controls;

/// <summary>
/// 统计页顶部的紧凑指标带。四项累计指标共用一张表面，避免四张大卡片占用纵向空间。
/// </summary>
internal sealed class StatsOverviewBar : Panel
{
    private const int HeightDesign = 72;

    private readonly MetricCell _completed = CreateCell("已完成任务");
    private readonly MetricCell _failed = CreateCell("失败 / 取消");
    private readonly MetricCell _cycle = CreateCell("平均周期");
    private readonly MetricCell _deadlock = CreateCell("死锁恢复");

    public StatsOverviewBar()
    {
        Height = UiTheme.Scale(HeightDesign);
        BackColor = UiTheme.Card;
        DoubleBuffered = true;

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 4,
            RowCount = 1,
            BackColor = UiTheme.Card,
            Margin = Padding.Empty,
            Padding = new Padding(UiTheme.Scale(8), 0, UiTheme.Scale(8), 0),
        };
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        for (int i = 0; i < 4; i++)
        {
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25f));
        }

        layout.Controls.Add(_completed.Host, 0, 0);
        layout.Controls.Add(_failed.Host, 1, 0);
        layout.Controls.Add(_cycle.Host, 2, 0);
        layout.Controls.Add(_deadlock.Host, 3, 0);
        Controls.Add(layout);
    }

    /// <summary>指标带在无裁切时需要的设计高度。</summary>
    public static int RequiredHeight => UiTheme.Scale(HeightDesign);

    public void Update(
        int completed,
        double throughput,
        int failed,
        int cancelled,
        MetricSample cycle,
        int deadlockRecoveries)
    {
        _completed.SetValues(
            $"{completed} 单",
            $"吞吐 {throughput:0.0} 单/min",
            UiTheme.TextPrimary);
        _failed.SetValues(
            $"{failed} / {cancelled}",
            failed > 0
                ? "存在失败任务，见事件流"
                : cancelled > 0
                    ? "存在已取消任务"
                    : "未发生失败或取消",
            failed > 0
                ? UiTheme.StateFault
                : cancelled > 0
                    ? UiTheme.StateWarn
                    : UiTheme.TextPrimary);
        _cycle.SetValues(
            cycle.Value is { } average ? $"{average:0.0} s" : "—",
            "从任务创建到回流完成",
            UiTheme.TextPrimary);
        _deadlock.SetValues(
            $"{deadlockRecoveries} 次",
            deadlockRecoveries > 0 ? "已自动退让解开" : "未发生死锁",
            deadlockRecoveries > 0 ? UiTheme.StateWarn : UiTheme.TextPrimary);
    }

    public void ShowUnavailable(string detail)
    {
        _completed.SetValues("—", detail, UiTheme.StateFault);
        _failed.SetValues("—", detail, UiTheme.StateFault);
        _cycle.SetValues("—", detail, UiTheme.StateFault);
        _deadlock.SetValues("—", detail, UiTheme.StateFault);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);

        e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        var rect = new Rectangle(0, 0, Width - 1, Height - 1);
        using var path = KpiCard.RoundedRect(rect, UiTheme.CornerRadius);
        using var border = new Pen(UiTheme.CardBorder);
        e.Graphics.DrawPath(border, path);

        using var divider = new Pen(UiTheme.CardBorderSoft);
        int top = UiTheme.Scale(12);
        int bottom = Height - UiTheme.Scale(12);
        for (int i = 1; i < 4; i++)
        {
            int x = (Width * i) / 4;
            e.Graphics.DrawLine(divider, x, top, x, bottom);
        }
    }

    private static MetricCell CreateCell(string caption)
    {
        var cell = new MetricCell(caption);
        cell.Host.Dock = DockStyle.Fill;
        cell.Host.Margin = Padding.Empty;
        cell.Host.Padding = new Padding(
            UiTheme.Scale(16),
            UiTheme.Scale(7),
            UiTheme.Scale(10),
            UiTheme.Scale(7));
        return cell;
    }

    private sealed class MetricCell
    {
        private readonly Label _value;
        private readonly Label _detail;

        public MetricCell(string caption)
        {
            var layout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 3,
                BackColor = UiTheme.Card,
                Margin = Padding.Empty,
                Padding = Padding.Empty,
            };
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 31f));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 44f));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 25f));

            var title = new Label
            {
                Text = caption,
                Dock = DockStyle.Fill,
                Font = UiTheme.FontSmall,
                ForeColor = UiTheme.TextMuted,
                BackColor = UiTheme.Card,
                TextAlign = ContentAlignment.MiddleLeft,
                AutoSize = false,
                AccessibleName = caption,
            };
            _value = new Label
            {
                Text = "—",
                Dock = DockStyle.Fill,
                Font = UiTheme.FontPageTitle,
                ForeColor = UiTheme.TextPrimary,
                BackColor = UiTheme.Card,
                TextAlign = ContentAlignment.MiddleLeft,
                AutoSize = false,
            };
            _detail = new Label
            {
                Text = string.Empty,
                Dock = DockStyle.Fill,
                Font = UiTheme.FontSmall,
                ForeColor = UiTheme.TextMuted,
                BackColor = UiTheme.Card,
                TextAlign = ContentAlignment.MiddleLeft,
                AutoSize = false,
            };

            layout.Controls.Add(title, 0, 0);
            layout.Controls.Add(_value, 0, 1);
            layout.Controls.Add(_detail, 0, 2);
            Host = layout;
        }

        public Control Host { get; }

        public void SetValues(string value, string detail, Color valueColor)
        {
            _value.Text = value;
            _value.ForeColor = valueColor;
            _detail.Text = detail;
        }
    }
}
