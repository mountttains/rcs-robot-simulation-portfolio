namespace RobotSim.WinForms.Controls;

/// <summary>
/// 带标题的区块容器。五个分区都由它承载，保证每个区域都有统一的「标题条 + 内容区」结构。
/// </summary>
/// <remarks>
/// 不用 Panel + 手写边框，而是自绘圆角描边与标题条：
/// WinForms 原生 GroupBox 的标题会压在边框上、无法改成扁平风格，
/// 而纯 Panel 又完全没有区域感。自绘一层能让五个区在视觉上等权。
/// <para>
/// 卡片本体比其他控件内缩 <see cref="UiTheme.Gap"/>，外圈露出窗体底色，
/// 这样五个区之间才有可见缝隙。若不内缩，各区会紧贴在一起连成一整块，
/// 区域划分反而看不出来。内缩不能用 Margin 实现——Dock 布局会忽略 Margin。
/// </para>
/// </remarks>
internal sealed class SectionCard : Panel
{
    /// <summary>卡片本体相对控件边界的内缩设计像素，含 1px 描边占位。</summary>
    private const int InsetDesign = 7;

    /// <summary>标题条高度设计像素。</summary>
    private const int TitleBarHeightDesign = 26;

    private readonly Label _titleLabel;
    private readonly Panel _content;
    private readonly Panel _titleBar;

    public SectionCard(string title)
    {
        int inset = UiTheme.Scale(InsetDesign);

        BackColor = UiTheme.Shell;
        Padding = new Padding(inset);

        _titleBar = new Panel
        {
            Dock = DockStyle.Top,
            Height = UiTheme.Scale(TitleBarHeightDesign),
            BackColor = UiTheme.Card,
            Padding = new Padding(UiTheme.CardPadding, 0, UiTheme.CardPadding, 0),
        };

        _titleLabel = new Label
        {
            Text = title,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            Font = UiTheme.FontTitle,
            ForeColor = UiTheme.SectionTitle,
            BackColor = Color.Transparent,
        };
        _titleBar.Controls.Add(_titleLabel);

        _content = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = UiTheme.Card,
            Padding = new Padding(UiTheme.CardPadding, 0, UiTheme.CardPadding, UiTheme.CardPadding),
        };

        // Dock 顺序：Fill 先加，Top 后加，否则内容区会盖住标题条。
        Controls.Add(_content);
        Controls.Add(_titleBar);
    }

    /// <summary>卡片标题。仅在构造时设定，运行期不再改动。</summary>
    /// <remarks>
    /// <see cref="DesignerSerializationVisibility.Hidden"/> 是分析器 WFO1000 的要求：
    /// 自定义控件的公开属性必须显式声明是否参与设计器序列化，
    /// 否则项目把该诊断当作错误处理时无法构建。
    /// </remarks>
    [System.ComponentModel.DesignerSerializationVisibility(
        System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string Title
    {
        get => _titleLabel.Text;
        set => _titleLabel.Text = value;
    }

    /// <summary>往内容区放控件。</summary>
    public void AddContent(Control control) => _content.Controls.Add(control);

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);

        // 描边画在内缩后的卡片本体上，而不是控件边界上，
        // 否则会贴住窗体边缘、与相邻分区的描边并成一条线。
        int inset = UiTheme.Scale(InsetDesign);
        var rect = new Rectangle(inset - 1, inset - 1, Width - (inset * 2) + 1, Height - (inset * 2) + 1);
        if (rect.Width <= 0 || rect.Height <= 0)
        {
            return;
        }

        using var pen = new Pen(UiTheme.CardBorder);
        using var path = RoundedRect(rect, UiTheme.Scale(4));
        e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        e.Graphics.DrawPath(pen, path);

        // 标题条与内容区之间的分隔线，让「标题」和「内容」在视觉上分开。
        int dividerY = rect.Top + _titleBar.Height - 1;
        using var divider = new Pen(UiTheme.CardBorder);
        e.Graphics.DrawLine(divider, rect.Left + 1, dividerY, rect.Right - 1, dividerY);
    }

    private static System.Drawing.Drawing2D.GraphicsPath RoundedRect(Rectangle rect, int radius)
    {
        int d = radius * 2;
        var path = new System.Drawing.Drawing2D.GraphicsPath();
        path.AddArc(rect.X, rect.Y, d, d, 180, 90);
        path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
        path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}
