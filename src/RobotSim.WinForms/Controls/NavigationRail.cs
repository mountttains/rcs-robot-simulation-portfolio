namespace RobotSim.WinForms.Controls;

internal enum NavigationIcon
{
    Monitor = 0,
    Tasks = 1,
    Analytics = 2,
    Settings = 3,
    Wes = 4,
}

/// <summary>
/// 左侧图标导航栏。承载「当前在看哪一页」，是五个视图的唯一入口。
/// </summary>
/// <remarks>
/// <para>
/// 自绘而不是用一排 <see cref="Button"/>：模板的导航项是「图标在上、文字在下、
/// 选中时浅底 + 左侧竖条」的组合，WinForms 的 <see cref="Button"/> 无论怎么设
/// <c>TextImageRelation</c> 都做不出左侧竖条，而叠一层自绘 Panel 又会抢走点击。
/// </para>
/// <para>
/// 命中测试用「行区间」而不是子控件：导航项数量固定且等距，
/// 用区间判断比给每项建子控件更省，也避免子控件在 DPI 变化时各自错位。
/// </para>
/// </remarks>
internal sealed class NavigationRail : Panel
{
    /// <summary>导航栏宽度（设计像素）。模板是 72px。</summary>
    public const int RailWidthDesign = 72;

    /// <summary>导航项高度（设计像素）。</summary>
    /// <remarks>
    /// 由实测文字高度反推，不写死 54：144 DPI 下 9pt 粗体图标实测约 26px、
    /// 8pt 文字约 21px，加上间距已超过写死的值，导致文字下半截被裁。
    /// </remarks>
    private int ItemHeightDesign =>
        Math.Max(UiTheme.Scale(54), UiTheme.Scale(20) + CaptionHeight + UiTheme.Scale(18));

    /// <summary>导航项横向宽度（设计像素）。左右各留 6px 让选中态浅底不贴边。</summary>
    private const int ItemWidthDesign = 60;

    /// <summary>顶部品牌标尺寸（设计像素）。</summary>
    private const int LogoSizeDesign = 30;

    /// <summary>品牌标与首个导航项之间的距离（设计像素）。</summary>
    private const int LogoGapDesign = 12;

    private readonly List<Item> _items = new();
    private readonly int _itemHeight;
    private readonly int _itemWidth;
    private readonly int _logoSize;
    private int _hoverIndex = -1;

    /// <summary>文字区的实际像素高度。</summary>
    private static int CaptionHeight => TextRenderer.MeasureText("监控", UiTheme.FontSmall).Height;

    public NavigationRail()
    {
        SetStyle(ControlStyles.Selectable, true);
        _itemHeight = ItemHeightDesign;
        _itemWidth = UiTheme.Scale(ItemWidthDesign);
        _logoSize = UiTheme.Scale(LogoSizeDesign);

        DoubleBuffered = true;
        BackColor = UiTheme.Card;
        Width = UiTheme.Scale(RailWidthDesign);
        TabStop = true;
        AccessibleRole = AccessibleRole.PageTabList;
        AccessibleName = "主导航";
        AccessibleDescription = "监控、任务、统计、WES、设置；使用上下方向键切换页面。";
    }

    /// <summary>当前选中的导航项索引。未选中为 -1。</summary>
    public int SelectedIndex { get; private set; } = -1;

    /// <summary>选中项变化时触发，参数是新索引。</summary>
    public event EventHandler<int>? SelectionChanged;

    /// <summary>添加一个导航项。返回其索引。</summary>
    /// <param name="icon">线性图标类型。用 GDI+ 路径绘制，任意 DPI 下保持同一线宽。</param>
    /// <param name="caption">项下方的短文案。</param>
    public int AddItem(NavigationIcon icon, string caption)
    {
        _items.Add(new Item(icon, caption));
        Invalidate();
        return _items.Count - 1;
    }

    /// <summary>选中某一项。越界会被忽略而不是抛异常——导航是纯表现层，不该让调用方为此写校验。</summary>
    public void Select(int index)
    {
        if (index < 0 || index >= _items.Count || index == SelectedIndex)
        {
            return;
        }

        SelectedIndex = index;
        Invalidate();
        SelectionChanged?.Invoke(this, index);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);

        Graphics g = e.Graphics;
        g.Clear(BackColor);
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

        DrawLogo(g);
        DrawItems(g);

        // 右边界线：与右侧内容区分开，否则白色导航栏与白色卡片会连成一片。
        using var border = new Pen(UiTheme.CardBorder);
        g.DrawLine(border, Width - 1, 0, Width - 1, Height);
    }

    private void DrawLogo(Graphics g)
    {
        int left = (Width - _logoSize) / 2;
        int top = UiTheme.Scale(10);

        using var path = RoundedRect(new Rectangle(left, top, _logoSize, _logoSize), UiTheme.Scale(6));
        using var fill = new SolidBrush(UiTheme.Accent);
        g.FillPath(fill, path);

        // 品牌标里的图形：一个简化的小车轮廓。用直线与圆点拼，不引入图标字体依赖。
        int cx = left + (_logoSize / 2);
        int cy = top + (_logoSize / 2);
        int bodyWidth = (int)(_logoSize * 0.52);
        int bodyHeight = (int)(_logoSize * 0.30);

        using var glyphPen = new Pen(Color.White, Math.Max(UiTheme.Scale(2), 1.4f))
        {
            StartCap = System.Drawing.Drawing2D.LineCap.Round,
            EndCap = System.Drawing.Drawing2D.LineCap.Round,
        };

        var body = new Rectangle(cx - (bodyWidth / 2), cy - (bodyHeight / 2), bodyWidth, bodyHeight);
        g.DrawRectangle(glyphPen, body);

        int wheelRadius = Math.Max(UiTheme.Scale(1), 1);
        using var glyphBrush = new SolidBrush(Color.White);
        g.FillEllipse(glyphBrush, body.Left + UiTheme.Scale(2), body.Bottom - wheelRadius, wheelRadius * 2, wheelRadius * 2);
        g.FillEllipse(glyphBrush, body.Right - UiTheme.Scale(2) - (wheelRadius * 2), body.Bottom - wheelRadius, wheelRadius * 2, wheelRadius * 2);
    }

    private void DrawItems(Graphics g)
    {
        int startY = UiTheme.Scale(10) + _logoSize + UiTheme.Scale(LogoGapDesign);
        int itemLeft = (Width - _itemWidth) / 2;

        for (int i = 0; i < _items.Count; i++)
        {
            Item item = _items[i];
            var rect = new Rectangle(itemLeft, startY + (i * _itemHeight), _itemWidth, _itemHeight);
            bool selected = i == SelectedIndex;
            bool hovered = i == _hoverIndex;

            if (selected || hovered)
            {
                using var path = RoundedRect(rect, UiTheme.Scale(6));
                using var brush = new SolidBrush(selected ? UiTheme.AccentSoft : UiTheme.CardBorderSoft);
                g.FillPath(brush, path);
            }

            if (selected)
            {
                // 选中项左侧竖条：模板用 2×22 的圆角条。放在导航栏边界上，
                // 让「当前在哪一页」在不看文字颜色的情况下也能辨认。
                int barWidth = Math.Max(UiTheme.Scale(2), 2);
                int barHeight = UiTheme.Scale(22);
                var bar = new Rectangle(0, rect.Top + ((_itemHeight - barHeight) / 2), barWidth, barHeight);
                using var brush = new SolidBrush(UiTheme.Accent);
                g.FillRectangle(brush, bar);
            }

            if (selected && Focused && ShowFocusCues)
            {
                using var focusPen = new Pen(UiTheme.FocusRing, 1.5f);
                g.DrawRectangle(
                    focusPen,
                    Rectangle.Inflate(rect, -UiTheme.Scale(5), -UiTheme.Scale(5)));
            }

            Color foreground = selected ? UiTheme.AccentText : (hovered ? UiTheme.SectionTitle : UiTheme.TextMuted);

            // 图标在上、文字在下，两块高度均由实测字体高度给足，不用估算常量。
            int glyphHeight = UiTheme.Scale(22);
            int captionHeight = CaptionHeight;
            int contentHeight = glyphHeight + UiTheme.Scale(3) + captionHeight;
            int contentTop = rect.Top + Math.Max((rect.Height - contentHeight) / 2, 0);

            var glyphRect = new Rectangle(rect.Left, contentTop, rect.Width, glyphHeight);
            DrawNavigationIcon(g, item.Icon, glyphRect, foreground);

            var captionRect = new Rectangle(rect.Left, glyphRect.Bottom + UiTheme.Scale(3), rect.Width, captionHeight);
            TextRenderer.DrawText(
                g,
                item.Caption,
                UiTheme.FontSmall,
                captionRect,
                foreground,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }
    }

    private static void DrawNavigationIcon(
        Graphics g,
        NavigationIcon icon,
        Rectangle bounds,
        Color color)
    {
        int size = UiTheme.Scale(18);
        int left = bounds.Left + ((bounds.Width - size) / 2);
        int top = bounds.Top + ((bounds.Height - size) / 2);
        float width = Math.Max(1.6f, UiTheme.Scale(2) * 0.8f);

        using var pen = new Pen(color, width)
        {
            StartCap = System.Drawing.Drawing2D.LineCap.Round,
            EndCap = System.Drawing.Drawing2D.LineCap.Round,
            LineJoin = System.Drawing.Drawing2D.LineJoin.Round,
        };

        switch (icon)
        {
            case NavigationIcon.Monitor:
            {
                var screen = new Rectangle(left, top + (size / 10), size, (size * 7) / 10);
                g.DrawRectangle(pen, screen);
                int center = screen.Left + (screen.Width / 2);
                g.DrawLine(pen, center, screen.Bottom, center, top + (size * 9 / 10));
                g.DrawLine(pen, center - (size / 4), top + (size * 9 / 10), center + (size / 4), top + (size * 9 / 10));
                break;
            }

            case NavigationIcon.Tasks:
            {
                int rowGap = size / 3;
                for (int i = 0; i < 3; i++)
                {
                    int y = top + (i * rowGap) + (rowGap / 2);
                    g.DrawRectangle(pen, left, y - 1, 3, 3);
                    g.DrawLine(pen, left + 6, y, left + size, y);
                }

                break;
            }

            case NavigationIcon.Analytics:
            {
                int baseline = top + size - 1;
                int columnWidth = size / 4;
                g.DrawLine(pen, left, baseline, left + size, baseline);
                for (int i = 0; i < 3; i++)
                {
                    int height = (size * (4 + (i * 2))) / 10;
                    int x = left + 2 + (i * columnWidth);
                    g.DrawLine(pen, x, baseline - 2, x, baseline - height);
                }

                break;
            }

            case NavigationIcon.Wes:
            {
                int node = Math.Max(size / 6, 2);
                int leftX = left + node;
                int rightX = left + size - node;
                int centerY = top + (size / 2);
                g.DrawEllipse(pen, leftX - node, top + node, node * 2, node * 2);
                g.DrawEllipse(
                    pen,
                    rightX - node,
                    top + size - (node * 3),
                    node * 2,
                    node * 2);
                g.DrawLine(pen, leftX + node, top + (node * 2), rightX - node, top + size - (node * 3));
                break;
            }

            default:
            {
                int centerX = left + (size / 2);
                int centerY = top + (size / 2);
                int inner = Math.Max(size / 5, 3);
                int gearRadius = Math.Max((size * 2) / 5, inner + 2);
                int outer = size / 2;
                g.DrawEllipse(pen, centerX - inner, centerY - inner, inner * 2, inner * 2);
                g.DrawEllipse(
                    pen,
                    centerX - gearRadius,
                    centerY - gearRadius,
                    gearRadius * 2,
                    gearRadius * 2);
                for (int i = 0; i < 8; i++)
                {
                    double angle = Math.PI * 2 * i / 8.0;
                    int x1 = centerX + (int)(Math.Cos(angle) * gearRadius);
                    int y1 = centerY + (int)(Math.Sin(angle) * gearRadius);
                    int x2 = centerX + (int)(Math.Cos(angle) * outer);
                    int y2 = centerY + (int)(Math.Sin(angle) * outer);
                    g.DrawLine(pen, x1, y1, x2, y2);
                }

                break;
            }
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);

        int index = HitTest(e.Y);
        if (index != _hoverIndex)
        {
            _hoverIndex = index;
            Cursor = index >= 0 ? Cursors.Hand : Cursors.Default;
            Invalidate();
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);

        if (_hoverIndex != -1)
        {
            _hoverIndex = -1;
            Invalidate();
        }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);

        if (e.Button != MouseButtons.Left)
        {
            return;
        }

        int index = HitTest(e.Y);
        if (index >= 0)
        {
            Focus();
            Select(index);
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_items.Count == 0)
        {
            return;
        }

        int target = e.KeyCode switch
        {
            Keys.Up => Math.Max(SelectedIndex - 1, 0),
            Keys.Down => Math.Min(SelectedIndex + 1, _items.Count - 1),
            Keys.Home => 0,
            Keys.End => _items.Count - 1,
            _ => -1,
        };

        if (target >= 0 && target != SelectedIndex)
        {
            Select(target);
            e.Handled = true;
        }
    }

    protected override void OnGotFocus(EventArgs e)
    {
        base.OnGotFocus(e);
        Invalidate();
    }

    protected override void OnLostFocus(EventArgs e)
    {
        base.OnLostFocus(e);
        Invalidate();
    }

    /// <summary>把 y 坐标换算成导航项索引。不在任何项上时返回 -1。</summary>
    private int HitTest(int y)
    {
        int startY = UiTheme.Scale(10) + _logoSize + UiTheme.Scale(LogoGapDesign);
        int offset = y - startY;

        if (offset < 0)
        {
            return -1;
        }

        int index = offset / _itemHeight;
        return index >= 0 && index < _items.Count ? index : -1;
    }

    private static System.Drawing.Drawing2D.GraphicsPath RoundedRect(Rectangle rect, int radius)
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

    private readonly record struct Item(NavigationIcon Icon, string Caption);
}
