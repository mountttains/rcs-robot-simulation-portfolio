namespace RobotSim.WinForms.Controls;

/// <summary>
/// 顶部指标卡。每个卡显示一个数字与其口径，横向排开构成「一眼看全局」的判断区。
/// </summary>
/// <remarks>
/// 汇报时第一句话要能说出数字，因此顶栏必须是「指标」而不是「控件」。
/// 卡内不做任何计算，只负责把外部传入的文本与状态色呈现出来。
/// </remarks>
internal sealed class MetricTile : Panel
{
    /// <summary>口径标签高度设计像素。</summary>
    /// <remarks>
    /// 不能贴着文字实测高度取值：144 DPI 下 8.5pt 文字实测 23px，
    /// 若高度只给 16(→24px)，就只剩 1px 余量，个别字形会被切到。
    /// 给到 20(→30px) 才能稳当装下。
    /// </remarks>
    private const int CaptionHeightDesign = 20;

    private readonly Label _valueLabel;
    private readonly Label _captionLabel;
    private readonly Panel _accentBar;
    private Color _accent;

    public MetricTile(string caption, Color accent)
    {
        _accent = accent;
        BackColor = UiTheme.Card;
        Padding = new Padding(UiTheme.Scale(10), UiTheme.Scale(6), UiTheme.Scale(10), UiTheme.Scale(6));
        Margin = new Padding(0, 0, UiTheme.Gap, 0);

        _captionLabel = new Label
        {
            Text = caption,
            Dock = DockStyle.Top,
            Height = UiTheme.Scale(CaptionHeightDesign),
            Font = UiTheme.FontBody,
            ForeColor = UiTheme.TextMuted,
            BackColor = Color.Transparent,
            TextAlign = ContentAlignment.MiddleLeft,
        };

        _valueLabel = new Label
        {
            Text = "—",
            Dock = DockStyle.Fill,
            Font = UiTheme.FontMetric,
            ForeColor = UiTheme.TextPrimary,
            BackColor = Color.Transparent,
            TextAlign = ContentAlignment.MiddleLeft,
        };

        // 左侧色条：不依赖文字颜色表达状态，弱视与投影环境下也能分辨。
        _accentBar = new Panel
        {
            Dock = DockStyle.Left,
            Width = UiTheme.Scale(3),
            BackColor = accent,
        };

        Controls.Add(_valueLabel);
        Controls.Add(_captionLabel);
        Controls.Add(_accentBar);
    }

    /// <summary>指标值。传 null 或空表示无数据，显示占位符。</summary>
    /// <remarks>
    /// <see cref="System.ComponentModel.DesignerSerializationVisibility.Hidden"/>
    /// 是分析器 WFO1000 的要求：自定义控件的公开属性必须显式声明序列化行为。
    /// </remarks>
    [System.ComponentModel.DesignerSerializationVisibility(
        System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string Value
    {
        get => _valueLabel.Text;
        set => _valueLabel.Text = string.IsNullOrEmpty(value) ? "—" : value;
    }

    /// <summary>更换强调色，用于让指标本身反映状态（如告警数为 0 与 >0 用不同色）。</summary>
    public void SetAccent(Color accent)
    {
        _accent = accent;
        _accentBar.BackColor = accent;
        _valueLabel.ForeColor = accent == UiTheme.TextMuted ? UiTheme.TextPrimary : accent;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);

        using var pen = new Pen(UiTheme.CardBorder);
        e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
    }
}
