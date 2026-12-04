namespace RobotSim.WinForms.Controls;

/// <summary>
/// 地图图例条。说明画布上每种颜色与图形代表什么。
/// </summary>
/// <remarks>
/// 图例不是装饰：地图上同时有「站点方块」「机器人圆点」「区域虚框」三类语义，
/// 不给图例就只能靠记忆。模板把它放在地图卡片底部固定一条。
/// </remarks>
internal sealed class MapLegend : Control
{
    private const int HeightDesign = 38;
    private const int SwatchSizeDesign = 10;
    private const int ItemGapDesign = 22;
    private const int InnerGapDesign = 8;

    private readonly List<Item> _items = new();
    private string _hint = string.Empty;

    public MapLegend()
    {
        SetStyle(
            ControlStyles.AllPaintingInWmPaint
            | ControlStyles.OptimizedDoubleBuffer
            | ControlStyles.ResizeRedraw
            | ControlStyles.UserPaint,
            true);

        BackColor = UiTheme.Card;
        Height = UiTheme.Scale(HeightDesign);
    }

    /// <summary>替换图例项。</summary>
    public void SetItems(IEnumerable<Item> items)
    {
        ArgumentNullException.ThrowIfNull(items);

        _items.Clear();
        _items.AddRange(items);
        Invalidate();
    }

    /// <summary>右端的操作提示。留空则不显示。</summary>
    public void SetHint(string hint)
    {
        _hint = hint ?? string.Empty;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);

        Graphics g = e.Graphics;
        g.Clear(BackColor);
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

        // 上沿分隔线：与地图区域分开，说明这一条不属于画布。
        using (var border = new Pen(UiTheme.CardBorder))
        {
            g.DrawLine(border, 0, 0, Width, 0);
        }

        int left = UiTheme.Scale(14);
        int centerY = Height / 2;

        foreach (Item item in _items)
        {
            if (left > Width - UiTheme.Scale(40))
            {
                break;
            }

            int size = UiTheme.Scale(SwatchSizeDesign);
            var swatch = new Rectangle(left, centerY - (size / 2), size, size);

            using var brush = new SolidBrush(item.Color);
            using var pen = new Pen(UiTheme.Mix(item.Color, Color.Black, 0.12));

            if (item.IsSquare)
            {
                g.FillRectangle(brush, swatch);
                g.DrawRectangle(pen, swatch);
            }
            else
            {
                g.FillEllipse(brush, swatch);
                g.DrawEllipse(pen, swatch);
            }

            int textLeft = swatch.Right + UiTheme.Scale(InnerGapDesign);
            string text = Width < UiTheme.Scale(760) && item.CompactText is { Length: > 0 }
                ? item.CompactText
                : item.Text;
            Size textSize = TextRenderer.MeasureText(text, UiTheme.FontSmall);

            TextRenderer.DrawText(
                g,
                text,
                UiTheme.FontSmall,
                new Rectangle(textLeft, 0, textSize.Width + 4, Height),
                UiTheme.SectionTitle,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter);

            left = textLeft + textSize.Width + UiTheme.Scale(ItemGapDesign);
        }

        if (!string.IsNullOrEmpty(_hint))
        {
            Size hintSize = TextRenderer.MeasureText(_hint, UiTheme.FontSmall);
            int hintLeft = Math.Max(Width - hintSize.Width - UiTheme.Scale(14), left);

            if (hintLeft > left)
            {
                TextRenderer.DrawText(
                    g,
                    _hint,
                    UiTheme.FontSmall,
                    new Rectangle(hintLeft, 0, Width - hintLeft - UiTheme.Scale(8), Height),
                    UiTheme.TextMuted,
                    TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
            }
        }
    }

    /// <summary>一个图例项。</summary>
    /// <param name="Text">说明文字。</param>
    /// <param name="Color">色块颜色。</param>
    /// <param name="IsSquare">true 画方块（站点/格口），false 画圆点（机器人）。</param>
    public readonly record struct Item(
        string Text,
        Color Color,
        bool IsSquare,
        string? CompactText = null);
}
