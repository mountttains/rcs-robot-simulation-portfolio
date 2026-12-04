namespace RobotSim.WinForms.Controls;

/// <summary>
/// 顶部 KPI 指标卡：口径 + 大号数值 + 单位 + 副行说明。
/// </summary>
/// <remarks>
/// <para>
/// 与旧版 <see cref="MetricTile"/> 的区别是排版层级：旧版把数值和口径挤在同一块色条旁边，
/// 这块按模板的三行结构排（口径 12px / 数值 23px / 副行 11.5px），
/// 汇报时第一眼就能读到数字。
/// </para>
/// <para>
/// 不做任何计算：数字与文案都由调用方给好。指标口径的定义属于业务层，
/// 放在这里会和调度器里的统计形成两套口径。
/// </para>
/// </remarks>
internal sealed class KpiCard : Panel
{
    private const int CaptionHeightDesign = 24;
    private const int ValueHeightDesign = 42;
    private const int SubHeightDesign = 22;

    /// <summary>卡片上下内边距之和（设计像素），参与 <see cref="RequiredHeight"/> 计算。</summary>
    private const int VerticalPaddingDesign = 24;

    private readonly Label _caption;
    private readonly Label _tag;
    private readonly Label _value;
    private readonly Label _unit;
    private readonly Label _sub;
    private readonly Panel _accentBar;

    /// <summary>
    /// 卡片在无裁剪、无重叠的前提下需要的高度。
    /// </summary>
    /// <remarks>
    /// **必须由实测字体高度反推，不能用估算常量。** 字号以磅为单位，GDI+ 会按真实 DPI 放大
    /// （16pt 粗体在 144 DPI 下实测行高超过卡片设计高度），而 Dock 布局不会因为内容变高
    /// 就自动撑开父容器——它只会把剩下的空间给 Fill 行，剩多少给多少，不够就变负数，
    /// 表现正是“标题与数值叠在一起”。
    /// </remarks>
    public static int RequiredHeight
    {
        get
        {
            int caption = Math.Max(TextRenderer.MeasureText("产能在跑", UiTheme.FontBody).Height, UiTheme.Scale(CaptionHeightDesign));
            int value = Math.Max(TextRenderer.MeasureText("0.0", UiTheme.FontMetric).Height, UiTheme.Scale(ValueHeightDesign));
            int sub = Math.Max(TextRenderer.MeasureText("进行中 0 · 仿真 0 s", UiTheme.FontSmall).Height, UiTheme.Scale(SubHeightDesign));

            return caption + value + sub + UiTheme.Scale(VerticalPaddingDesign);
        }
    }

    public KpiCard(string caption, string tag)
    {
        BackColor = UiTheme.Card;
        Padding = new Padding(UiTheme.Scale(12), UiTheme.Scale(9), UiTheme.Scale(12), UiTheme.Scale(8));
        DoubleBuffered = true;

        // 左侧 3px 色条：不依赖文字颜色表达状态，弱视与投影环境下也能分辨。
        _accentBar = new Panel
        {
            Dock = DockStyle.Left,
            Width = Math.Max(UiTheme.Scale(3), 2),
            BackColor = UiTheme.Accent,
        };

        _caption = new Label
        {
            Text = caption,
            Dock = DockStyle.Top,
            Height = UiTheme.Scale(CaptionHeightDesign),
            Font = UiTheme.FontBody,
            ForeColor = UiTheme.SectionTitle,
            BackColor = Color.Transparent,
            TextAlign = ContentAlignment.MiddleLeft,
            AutoSize = false,
        };

        _tag = new Label
        {
            Text = tag,
            Dock = DockStyle.Right,
            Width = Math.Max(
                UiTheme.Scale(46),
                TextRenderer.MeasureText(tag, UiTheme.FontSmall).Width + UiTheme.Scale(8)),
            Font = UiTheme.FontSmall,
            ForeColor = UiTheme.TextMuted,
            BackColor = Color.Transparent,
            TextAlign = ContentAlignment.MiddleRight,
            AutoSize = false,
        };

        // 数值与单位同一行：单位用更小字号右上对齐，避免「12 个」里的「个」与数字等大而抢眼。
        var valueRow = new Panel
        {
            Dock = DockStyle.Top,
            Height = UiTheme.Scale(ValueHeightDesign),
            BackColor = Color.Transparent,
        };

        _unit = new Label
        {
            Text = string.Empty,
            Dock = DockStyle.Right,
            Width = UiTheme.Scale(52),
            Font = UiTheme.FontSmall,
            ForeColor = UiTheme.TextMuted,
            BackColor = Color.Transparent,
            TextAlign = ContentAlignment.MiddleLeft,
            AutoSize = false,
        };

        _value = new Label
        {
            Text = "—",
            Dock = DockStyle.Fill,
            Font = UiTheme.FontMetric,
            ForeColor = UiTheme.TextPrimary,
            BackColor = Color.Transparent,
            TextAlign = ContentAlignment.MiddleLeft,
            AutoSize = false,
        };

        valueRow.Controls.Add(_value);
        valueRow.Controls.Add(_unit);

        _sub = new Label
        {
            Text = string.Empty,
            Dock = DockStyle.Fill,
            Font = UiTheme.FontSmall,
            ForeColor = UiTheme.TextMuted,
            BackColor = Color.Transparent,
            TextAlign = ContentAlignment.MiddleLeft,
            AutoSize = false,
        };

        // Dock 按逆 z-order 停靠：Fill 先加、Top/Right 后加，才能各占各的位置。
        Controls.Add(_sub);
        Controls.Add(valueRow);
        Controls.Add(_caption);
        Controls.Add(_tag);
        Controls.Add(_accentBar);
    }

    /// <summary>主数值。<c>null</c> 或空显示占位符。</summary>
    [System.ComponentModel.DesignerSerializationVisibility(
        System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string Value
    {
        get => _value.Text;
        set => _value.Text = string.IsNullOrEmpty(value) ? "—" : value;
    }

    /// <summary>数值后的单位/分母，如「/ 4 台」「个/min」。</summary>
    [System.ComponentModel.DesignerSerializationVisibility(
        System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string Unit
    {
        get => _unit.Text;
        set => _unit.Text = value ?? string.Empty;
    }

    /// <summary>副行说明，如「2 台执行中 · 2 台空闲」。</summary>
    [System.ComponentModel.DesignerSerializationVisibility(
        System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string Sub
    {
        get => _sub.Text;
        set => _sub.Text = value ?? string.Empty;
    }

    /// <summary>更换强调色，让指标本身反映状态（如告警数为 0 与 &gt;0 用不同色）。</summary>
    public void SetAccent(Color accent)
    {
        _accentBar.BackColor = accent;
    }

    /// <summary>
    /// 一次性刷新三个文本与强调色。分开设四次属性会触发四次重绘，
    /// 30FPS 刷新下会看到指标闪。
    /// </summary>
    public void Update(string value, string unit, string sub, Color accent)
    {
        _value.Text = string.IsNullOrEmpty(value) ? "—" : value;
        _unit.Text = unit ?? string.Empty;
        _sub.Text = sub ?? string.Empty;
        _accentBar.BackColor = accent;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);

        // 卡片描边 + 圆角与主卡片保持一致。
        // 系统 Panel 无边框，必须自绘，否则四张 KPI 会变成四块白斑。
        e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;

        var rect = new Rectangle(0, 0, Width - 1, Height - 1);
        using var path = RoundedRect(rect, UiTheme.CornerRadius);
        using var pen = new Pen(UiTheme.CardBorder);
        e.Graphics.DrawPath(pen, path);

        int inset = UiTheme.CornerRadius + 2;
        using var highlight = new Pen(Color.FromArgb(190, 255, 255, 255));
        e.Graphics.DrawLine(highlight, inset, 1, Math.Max(inset, Width - inset - 1), 1);
    }

    internal static System.Drawing.Drawing2D.GraphicsPath RoundedRect(Rectangle rect, int radius)
    {
        int d = radius * 2;
        var path = new System.Drawing.Drawing2D.GraphicsPath();

        if (d <= 0)
        {
            path.AddRectangle(rect);
            return path;
        }

        path.AddArc(rect.X, rect.Y, d, d, 180, 90);
        path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
        path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}
