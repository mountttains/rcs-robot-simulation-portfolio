namespace RobotSim.WinForms.Controls;

/// <summary>
/// 迷你柱状图。用于统计页的分时产能，以及任何「一串按序排列的数值」。
/// </summary>
/// <remarks>
/// <para>
/// 自绘柱状图而不是引入图表库：这里只需要「一组等宽柱子 + 上限参考线 + 数值标注」，
/// 引入图表库会带来一个第三方依赖、一套主题配置，以及无法与 <see cref="UiTheme"/> 对齐的默认配色。
/// </para>
/// <para>
/// **空数据显示的是「空坐标轴 + 提示」，不是随机柱子。** 统计页在仿真刚开始时没有任何数据，
/// 画假数据会让人以为产能已经跑起来了。
/// </para>
/// </remarks>
internal sealed class BarChart : Control
{
    private const int MaxBars = 64;
    private const int MaxLabelLength = 64;
    private const int AxisLabelHeightDesign = 18;
    private const int ValueLabelHeightDesign = 16;
    private const int TopPaddingDesign = 14;
    private const int RightPaddingDesign = 10;
    private const int LeftPaddingDesign = 34;
    private const int BarGapDesign = 6;

    private readonly List<Bar> _bars = new();
    private string _emptyText = "暂无数据";

    public BarChart()
    {
        SetStyle(
            ControlStyles.AllPaintingInWmPaint
            | ControlStyles.OptimizedDoubleBuffer
            | ControlStyles.ResizeRedraw
            | ControlStyles.UserPaint,
            true);

        BackColor = UiTheme.Card;
        Font = UiTheme.FontSmall;
        AccessibleRole = AccessibleRole.Graphic;
        AccessibleName = _emptyText;
        AccessibleDescription = _emptyText;
    }

    /// <summary>替换全部柱子。传空序列显示「暂无数据」。</summary>
    public void SetBars(IReadOnlyList<Bar> bars)
    {
        ArgumentNullException.ThrowIfNull(bars);
        if (bars.Count > MaxBars)
        {
            throw new ArgumentException(
                $"柱状图最多显示 {MaxBars} 个区间。",
                nameof(bars));
        }

        foreach (Bar bar in bars)
        {
            if (string.IsNullOrWhiteSpace(bar.Label)
                || bar.Label.Length > MaxLabelLength
                || bar.Value < 0
                || bar.Color.IsEmpty)
            {
                throw new ArgumentException(
                    $"柱状图项目必须具有不超过 {MaxLabelLength} 字符的非空标签、" +
                    "非负整数值和有效颜色。",
                    nameof(bars));
            }
        }

        _bars.Clear();
        _bars.AddRange(bars);
        if (_bars.Count == 0)
        {
            AccessibleName = _emptyText;
            AccessibleDescription = _emptyText;
        }
        else
        {
            int latestValue = _bars[^1].Value;
            int peakValue = _bars.Max(bar => bar.Value);
            AccessibleName =
                $"分时产能图，{_bars.Count} 个统计区间，最新 {latestValue}，峰值 {peakValue}";
            AccessibleDescription = string.Join(
                "；",
                _bars.Select(bar => $"{bar.Label}：{bar.Value}"));
        }

        Invalidate();
    }

    /// <summary>自定义空数据提示。</summary>
    public void SetEmptyText(string text)
    {
        _emptyText = text ?? "暂无数据";
        if (_bars.Count == 0)
        {
            AccessibleName = _emptyText;
            AccessibleDescription = _emptyText;
        }

        Invalidate();
    }

    /// <summary>柱子之间的横向间距（设计像素）。柱子多时按需压缩。</summary>
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);

        Graphics g = e.Graphics;
        g.Clear(BackColor);
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

        if (_bars.Count == 0)
        {
            TextRenderer.DrawText(
                g,
                _emptyText,
                UiTheme.FontBody,
                ClientRectangle,
                UiTheme.TextMuted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            return;
        }

        int left = UiTheme.Scale(LeftPaddingDesign);
        int right = Width - UiTheme.Scale(RightPaddingDesign);
        int top = UiTheme.Scale(TopPaddingDesign) + UiTheme.Scale(ValueLabelHeightDesign);
        int bottom = Height - UiTheme.Scale(AxisLabelHeightDesign);

        if (right <= left || bottom <= top)
        {
            return;
        }

        int maxValue = Math.Max(_bars.Max(b => b.Value), 1);
        int plotWidth = right - left;
        int plotHeight = bottom - top;

        DrawYAxis(g, left, top, bottom, maxValue);
        DrawBars(g, left, right, top, bottom, maxValue, plotWidth, plotHeight);
    }

    private void DrawYAxis(Graphics g, int left, int top, int bottom, int maxValue)
    {
        // 三条参考线：0、中点、上限。多于三条会与柱子打架，少于三条读不出量级。
        for (int i = 0; i <= 2; i++)
        {
            int y = bottom - ((bottom - top) * i / 2);
            int value = (int)Math.Round(maxValue * (i / 2.0));

            using var pen = new Pen(i == 0 ? UiTheme.CardBorder : UiTheme.CardBorderSoft);
            g.DrawLine(pen, left, y, Width - UiTheme.Scale(RightPaddingDesign), y);

            TextRenderer.DrawText(
                g,
                value.ToString(),
                UiTheme.FontSmall,
                new Rectangle(0, y - (UiTheme.Scale(AxisLabelHeightDesign) / 2), left - UiTheme.Scale(6), UiTheme.Scale(AxisLabelHeightDesign)),
                UiTheme.TextMuted,
                TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
        }
    }

    private void DrawBars(
        Graphics g,
        int left,
        int right,
        int top,
        int bottom,
        int maxValue,
        int plotWidth,
        int plotHeight)
    {
        int gap = UiTheme.Scale(BarGapDesign);
        int slotWidth = Math.Max(plotWidth / Math.Max(_bars.Count, 1), 1);
        if (_bars.Count > plotWidth)
        {
            return;
        }

        gap = Math.Min(gap, Math.Max(slotWidth - 1, 0));
        int barWidth = Math.Max(slotWidth - gap, 1);

        for (int i = 0; i < _bars.Count; i++)
        {
            Bar bar = _bars[i];

            int height = bar.Value <= 0
                ? 0
                : Math.Max((int)Math.Round(plotHeight * (bar.Value / (double)maxValue)), 2);

            int x = left + (i * slotWidth) + (gap / 2);
            int barTop = bottom - height;

            if (height > 0)
            {
                var rect = new Rectangle(x, barTop, barWidth, height);
                using var brush = new SolidBrush(bar.Color);
                g.FillRectangle(brush, rect);
            }

            // 数值标在柱顶上方：柱子本身只有几像素宽时，标在柱内会看不清。
            if (bar.Value > 0 && slotWidth >= UiTheme.Scale(18))
            {
                TextRenderer.DrawText(
                    g,
                    bar.Value.ToString(),
                    UiTheme.FontSmall,
                    new Rectangle(x - gap, barTop - UiTheme.Scale(ValueLabelHeightDesign), barWidth + (gap * 2), UiTheme.Scale(ValueLabelHeightDesign)),
                    UiTheme.SectionTitle,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }

            // 横轴标签：柱子太密时隔一个画一个，避免文字叠在一起。
            int labelStep = Math.Max(slotWidth / Math.Max(TextRenderer.MeasureText("00", UiTheme.FontSmall).Width, 1), 1);
            if (i % labelStep == 0)
            {
                TextRenderer.DrawText(
                    g,
                    bar.Label,
                    UiTheme.FontSmall,
                    new Rectangle(x - gap, bottom + UiTheme.Scale(2), barWidth + (gap * 2), UiTheme.Scale(AxisLabelHeightDesign)),
                    UiTheme.TextMuted,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.Top);
            }
        }

        _ = plotWidth;
    }

    /// <summary>一根柱子。由调用方给好标签、值与颜色。</summary>
    /// <param name="Label">横轴标签，如「0–10s」。</param>
    /// <param name="Value">柱高对应的数值。</param>
    /// <param name="Color">柱体颜色。</param>
    public readonly record struct Bar(string Label, int Value, Color Color);
}
