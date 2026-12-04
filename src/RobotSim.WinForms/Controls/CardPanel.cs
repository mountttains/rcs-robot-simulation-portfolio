namespace RobotSim.WinForms.Controls;

/// <summary>
/// 带标题条与细描边的卡片容器。承载 KPI 区、地图区、右面板等区块。
/// </summary>
/// <remarks>
/// <para>
/// 视觉规格为冷蓝工业卡片：冰蓝底 + 1px 冷蓝描边 + 8px 圆角。
/// 不用原生 <see cref="GroupBox"/>：它的标题压在边框上、无法扁平化，
/// 而纯 Panel 又没有区域感。
/// </para>
/// <para>
/// 与旧版 <c>SectionCard</c> 的差别：旧版用「整体内缩 7px 露出窗体底色」来制造缝隙，
/// 那样在卡片叠放时外圈会重复留白、把可用面积吃得很碎。本版由调用方用 Margin 留缝，
/// <c>Dock</c> 布局忽略 Margin，因此只适用于 <see cref="TableLayoutPanel"/> 与绝对布局。
/// </para>
/// </remarks>
internal sealed class CardPanel : Panel
{
    private readonly Label _title;
    private readonly Label _meta;
    private readonly Panel _head;
    private readonly Panel _body;

    /// <summary>标题条右侧的追加控件（折叠按钮等），按添加顺序排列。</summary>
    private readonly List<Control> _headerControls = new();

    /// <summary>
    /// 标题条高度。由实测文字行高反推，不写死：标题是 9pt 粗体，
    /// 144 DPI 下实测行高已接近 26px，原先的 40 设计像素（→60px）虽然够，
    /// 但若将来字号上调就会变成文字压在分隔线上。
    /// </summary>
    private static int HeaderHeight =>
        Math.Max(TextRenderer.MeasureText("场地布局", UiTheme.FontTitle).Height + UiTheme.Scale(20), UiTheme.Scale(46));

    /// <summary>只有标题条、没有内容区时的最小高度。调用方给的高度小于它就会把卡片压成一团。</summary>
    public static int MinimumHeaderHeight => HeaderHeight;

    public CardPanel(string title, string meta = "")
    {
        BackColor = UiTheme.Card;
        DoubleBuffered = true;
        Padding = new Padding(0);

        _head = new Panel
        {
            Dock = DockStyle.Top,
            Height = HeaderHeight,
            BackColor = UiTheme.Card,
            Padding = new Padding(UiTheme.Scale(18), 0, UiTheme.Scale(18), 0),
        };

        _meta = new Label
        {
            Text = meta,
            Font = UiTheme.FontSmall,
            ForeColor = UiTheme.TextMuted,
            BackColor = Color.Transparent,
            TextAlign = ContentAlignment.MiddleRight,
            AutoSize = false,

            // 不走 Dock=Right：标题条里还要摆折叠按钮，两者都停靠右侧会互相覆盖。
            // 这里统一由 LayoutHeaderControls 绝对定位，顺序从左到右依次是
            // 标题(Fill) → 元信息 → 折叠按钮。
            Dock = DockStyle.None,
            Anchor = AnchorStyles.Top | AnchorStyles.Right,
        };

        // 元信息宽度按实测文字自适应，不能写死。
        // 写死 150 设计像素时，144 DPI 下只有 225px，而「切换后重建场景，任务与统计归零」
        // 这类文案实测超过 300px，Label 会把文字折成两行并顶出卡片边界。
        ResizeMetaToText();
        _meta.TextChanged += (_, _) => ResizeMetaToText();

        _title = new Label
        {
            Text = title,
            Dock = DockStyle.Fill,
            Font = UiTheme.FontTitle,
            ForeColor = UiTheme.TextPrimary,
            BackColor = Color.Transparent,
            TextAlign = ContentAlignment.MiddleLeft,
            AutoSize = false,
        };

        _head.Controls.Add(_title);
        _head.Controls.Add(_meta);

        // 标题条与卡片宽度变化时都要重排：卡片 Dock 到位时标题条未必已跟上尺寸，
        // 只挂 _head.Resize 会漏掉「卡片先变宽、标题条后跟上」的那一次。
        _head.Resize += (_, _) => LayoutHeaderControls();
        Resize += (_, _) => LayoutHeaderControls();

        _body = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = UiTheme.Card,
            Padding = new Padding(UiTheme.Scale(16), UiTheme.Scale(12), UiTheme.Scale(16), UiTheme.Scale(14)),
        };

        // Dock 顺序：Fill 先加、Top 后加，否则内容区会盖住标题条。
        Controls.Add(_body);
        Controls.Add(_head);
    }

    /// <summary>卡片标题。</summary>
    [System.ComponentModel.DesignerSerializationVisibility(
        System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string Title
    {
        get => _title.Text;
        set => _title.Text = value ?? string.Empty;
    }

    /// <summary>标题条右侧的元信息，如「30 × 30 格 · 单格 0.55 m」。</summary>
    [System.ComponentModel.DesignerSerializationVisibility(
        System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string Meta
    {
        get => _meta.Text;
        set => _meta.Text = value ?? string.Empty;
    }

    /// <summary>标题条右侧的元信息控件，需要放不止一个时用它，宽度由调用方给。</summary>
    public Label MetaLabel => _meta;

    /// <summary>
    /// 往标题条右侧追加一个控件（如折叠按钮）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 不设 <c>Dock=Right</c>：标题条里 <see cref="_title"/> 是 <c>Dock=Fill</c>、
    /// <see cref="_meta"/> 是 <c>Dock=Right</c>，再塞一个 Right 进去会与 <see cref="_meta"/>
    /// 争夺同一侧，实测按钮被停靠到完全不可见的位置。这里改用绝对定位，
    /// 由 <see cref="LayoutHeaderControls"/> 在每次尺寸变化时摆到最右侧。
    /// </para>
    /// <para>
    /// 后追加的控件更靠右，因此多次调用时最后一次调用的控件位于最右侧。
    /// </para>
    /// </remarks>
    public void AddHeaderControl(Control control)
    {
        ArgumentNullException.ThrowIfNull(control);

        control.Dock = DockStyle.None;
        control.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        control.Height = HeaderHeight;

        _headerControls.Add(control);

        // 必须插到 Controls 集合首位：绝对定位控件虽然不参与 Dock，
        // z-order 仍按加入顺序决定——排在 _meta 之后会被它的白底整块盖住。
        _head.Controls.Add(control);
        _head.Controls.SetChildIndex(control, 0);
        control.BringToFront();

        // Visible 必须等「整条可见链」都通了才生效：WinForms 里父控件不可见时
        // 把子控件设为 Visible=true 会被忽略，且父控件随后变为可见时也不会自动补上。
        // 这两张卡片在构建阶段都还挂在未显示的视图上，因此这里补一次延迟恢复。
        VisibleChanged += (_, _) => RestoreHeaderControlVisibility();
        RestoreHeaderControlVisibility();

        LayoutHeaderControls();
    }

    /// <summary>把追加控件的可 Visibility 补成 true。父链未可见时这次调用无副作用。</summary>
    private void RestoreHeaderControlVisibility()
    {
        foreach (Control control in _headerControls)
        {
            if (!control.Visible)
            {
                control.Visible = true;
            }
        }
    }

    /// <summary>把标题条右侧的元信息与追加控件按顺序贴右边排好。</summary>
    /// <remarks>
    /// 摆放顺序（从右往左）：追加控件（后加的更靠右）→ 元信息。
    /// 三者都用绝对定位，不再依赖 Dock：标题占 Fill、元信息与按钮各靠右，
    /// 混用 Dock 时后者会被前者的白底覆盖。
    /// </remarks>
    private void LayoutHeaderControls()
    {
        // 用卡片自身宽度兜底：_head 是 Dock=Top，在「卡片高度刚好等于标题条高度」
        // 这种极端尺寸下它的 ClientSize 还没算稳，按 0 或旧值摆放会把按钮推到看不见的地方
        // （运行记录卡片折叠后正好是这个尺寸）。
        int headWidth = _head.Width > 0 ? _head.Width : Width;
        int right = headWidth - _head.Padding.Right;

        // 逆序摆放：最后一次 AddHeaderControl 的控件拿到最靠右的位置。
        for (int i = _headerControls.Count - 1; i >= 0; i--)
        {
            Control control = _headerControls[i];
            control.SetBounds(right - control.Width, 0, control.Width, HeaderHeight);
            right = control.Left;
        }

        // 元信息放在按钮左侧，宽度统一由 ResizeMetaToText 计算。
        ResizeMetaToText();
        _meta.SetBounds(right - _meta.Width, 0, _meta.Width, HeaderHeight);
    }

    /// <summary>
    /// 把元信息宽度调整为实测文字宽，但不超过标题条可用宽度的一半。
    /// </summary>
    /// <remarks>
    /// 封顶是为了保证标题自身有位置：元信息与标题共处一条 46px 高的带里，
    /// 元信息无限长会把标题挤成空白。超长时宁可由 Label 自己省略尾部（EndEllipsis），
    /// 也不让它顶出卡片边界。
    /// </remarks>
    private void ResizeMetaToText()
    {
        if (string.IsNullOrEmpty(_meta.Text))
        {
            _meta.Width = 0;
            return;
        }

        int textWidth = TextRenderer.MeasureText(_meta.Text, _meta.Font).Width + UiTheme.Scale(8);
        int cap = Math.Max((ClientSize.Width > 0 ? ClientSize.Width : UiTheme.Scale(600)) / 2, UiTheme.Scale(120));

        // 标题条右侧有追加控件（折叠按钮）时，元信息必须让出它们占的宽度，
        // 否则长文本会压在按钮下面。
        int reserved = 0;
        foreach (Control control in _headerControls)
        {
            reserved += control.Width;
        }

        if (reserved > 0)
        {
            cap = Math.Max(cap - reserved, 0);
        }

        _meta.Width = Math.Min(textWidth, cap);
    }

    /// <summary>内容区。调用方往里塞控件。</summary>
    public Panel Body => _body;

    /// <summary>往内容区放控件。</summary>
    public void AddContent(Control control) => _body.Controls.Add(control);

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);

        e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;

        var rect = new Rectangle(0, 0, Width - 1, Height - 1);
        using var path = KpiCard.RoundedRect(rect, UiTheme.CornerRadius);
        using var pen = new Pen(UiTheme.CardBorder);
        e.Graphics.DrawPath(pen, path);

        // 冷色卡片顶部保留一条极弱的亮边，形成轻量玻璃层的边缘感；
        // 不增加阴影或发光，避免干扰工业数据本身。
        int inset = UiTheme.CornerRadius + 2;
        using var highlight = new Pen(Color.FromArgb(190, 255, 255, 255));
        e.Graphics.DrawLine(highlight, inset, 1, Math.Max(inset, Width - inset - 1), 1);

        int markerX = UiTheme.Scale(9);
        int markerHeight = UiTheme.Scale(24);
        int markerY = Math.Max((_head.Height - markerHeight) / 2, 0);
        using var marker = new SolidBrush(UiTheme.NavigationAccent);
        e.Graphics.FillRectangle(marker, markerX, markerY, Math.Max(UiTheme.Scale(3), 2), markerHeight);

        // 标题条与内容区之间的分隔线。
        int dividerY = _head.Bottom - 1;
        if (dividerY > 0)
        {
            using var divider = new Pen(UiTheme.CardBorder);
            e.Graphics.DrawLine(divider, 1, dividerY, Width - 2, dividerY);
        }
    }
}
