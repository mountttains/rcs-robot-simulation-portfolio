namespace RobotSim.WinForms.Controls;

/// <summary>
/// 机器人详情面板。回答「为什么是这样」：当前状态、所在格、朝向、速度构成一条可读的因果链。
/// </summary>
/// <remarks>
/// 用「标签 + 值」的自绘行而不是多个独立 Label：
/// 行式布局能让值对齐成一列，扫视时不需要在文字之间跳跃。
/// </remarks>
internal sealed class RobotDetailPanel : Panel
{
    /// <summary>行高设计像素。实际像素按 DPI 换算，否则 144 DPI 下文字下半截会被裁掉。</summary>
    private const int RowHeightDesign = 22;

    /// <summary>标签列宽设计像素。</summary>
    private const int LabelWidthDesign = 56;

    private readonly List<(string Label, string Value, Color ValueColor)> _rows = new();
    private readonly int _rowHeight;
    private readonly int _labelWidth;

    public RobotDetailPanel()
    {
        _rowHeight = UiTheme.Scale(RowHeightDesign);
        _labelWidth = UiTheme.Scale(LabelWidthDesign);

        BackColor = UiTheme.Card;
        DoubleBuffered = true;
    }

    /// <summary>
    /// 用一份快照刷新面板。所有入参都由调用方给好文本，
    /// 本控件不做状态判断与单位换算，避免与 Core 里的规则分叉。
    /// </summary>
    public void Update(string stateText, Color stateColor, string cellText, string headingText, string speedText, string accelerationText)
    {
        _rows.Clear();
        _rows.Add(("状态", stateText, stateColor));
        _rows.Add(("所在格", cellText, UiTheme.TextPrimary));
        _rows.Add(("朝向", headingText, UiTheme.TextPrimary));
        _rows.Add(("速度", speedText, UiTheme.TextPrimary));
        _rows.Add(("加速度", accelerationText, UiTheme.TextPrimary));

        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);

        Graphics g = e.Graphics;
        g.Clear(BackColor);

        for (int i = 0; i < _rows.Count; i++)
        {
            (string label, string value, Color valueColor) = _rows[i];
            int y = i * _rowHeight;

            TextRenderer.DrawText(
                g,
                label,
                UiTheme.FontBody,
                new Rectangle(0, y, _labelWidth, _rowHeight),
                UiTheme.TextMuted,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter);

            TextRenderer.DrawText(
                g,
                value,
                UiTheme.FontBody,
                new Rectangle(_labelWidth, y, Math.Max(Width - _labelWidth, 10), _rowHeight),
                valueColor,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }
    }
}
