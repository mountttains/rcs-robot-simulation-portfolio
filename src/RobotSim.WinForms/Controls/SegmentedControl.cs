namespace RobotSim.WinForms.Controls;

/// <summary>
/// 分段控件（模板的 <c>.seg</c>）：一组互斥的短选项，用于倍速、场地模式这类开关。
/// </summary>
/// <remarks>
/// 自绘而不是一排 <see cref="RadioButton"/>：原生单选钮带圆形标记，
/// 而模板是「整块拼接的矩形，选中那块浅底 + 品牌色文字」。
/// 用 <see cref="Control"/> 承载而不是 <see cref="Panel"/>，因为没有子控件，少一层窗口。
/// </remarks>
internal sealed class SegmentedControl : Control
{
    private const int ItemPaddingDesign = 11;
    private const int HeightDesign = 26;

    private readonly List<string> _options = new();
    private int _selectedIndex;
    private int _hoverIndex = -1;

    public SegmentedControl()
    {
        SetStyle(
            ControlStyles.AllPaintingInWmPaint
            | ControlStyles.OptimizedDoubleBuffer
            | ControlStyles.ResizeRedraw
            | ControlStyles.UserPaint
            | ControlStyles.Selectable,
            true);

        BackColor = UiTheme.Card;
        Font = UiTheme.FontBody;
        Height = UiTheme.Scale(HeightDesign);
        TabStop = true;
        AccessibleRole = AccessibleRole.Grouping;
        AccessibleDescription = "使用左右方向键切换互斥选项。";
    }

    /// <summary>当前选中项索引。未选为 -1。</summary>
    public int SelectedIndex => _selectedIndex;

    /// <summary>选中项变化时触发。</summary>
    public event EventHandler<int>? SelectionChanged;

    /// <summary>批量设置选项。会按文字宽度重算控件宽度。</summary>
    public void SetOptions(params string[] options)
    {
        ArgumentNullException.ThrowIfNull(options);

        _options.Clear();
        _options.AddRange(options);
        _selectedIndex = _options.Count > 0 ? 0 : -1;

        Width = MeasureTotalWidth();
        Invalidate();
    }

    /// <summary>程序化选中，不触发 <see cref="SelectionChanged"/>。</summary>
    public void SetSelectedIndex(int index)
    {
        if (index < 0 || index >= _options.Count || index == _selectedIndex)
        {
            return;
        }

        _selectedIndex = index;
        Invalidate();
    }

    /// <summary>按当前选项重新计算所需宽度。供调用方在 DPI 变化后重排。</summary>
    public int MeasureTotalWidth()
    {
        int total = 0;
        foreach (string option in _options)
        {
            total += MeasureItemWidth(option);
        }

        return total;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);

        Graphics g = e.Graphics;
        g.Clear(BackColor);
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

        if (_options.Count == 0)
        {
            return;
        }

        var outer = new Rectangle(0, 0, Width - 1, Height - 1);
        using var outerPath = KpiCard.RoundedRect(outer, UiTheme.CornerRadius);
        using var borderPen = new Pen(UiTheme.CardBorder);
        g.DrawPath(borderPen, outerPath);

        int left = 0;
        Rectangle selectedRect = Rectangle.Empty;
        for (int i = 0; i < _options.Count; i++)
        {
            string option = _options[i];
            int width = MeasureItemWidth(option);
            bool selected = i == _selectedIndex;
            bool hovered = i == _hoverIndex;

            var slot = new Rectangle(left, 0, width, Height);

            if (selected)
            {
                using var brush = new SolidBrush(UiTheme.AccentSoft);
                g.FillRectangle(brush, slot);
                selectedRect = slot;
            }
            else if (hovered)
            {
                using var brush = new SolidBrush(UiTheme.CardBorderSoft);
                g.FillRectangle(brush, slot);
            }

            // 选项之间的竖分隔线。最后一项不画，避免与外框重叠成双线。
            if (i > 0)
            {
                using var separator = new Pen(UiTheme.CardBorder);
                g.DrawLine(separator, left, 1, left, Height - 2);
            }

            Color foreground = selected ? UiTheme.AccentText : UiTheme.SectionTitle;
            TextRenderer.DrawText(
                g,
                option,
                selected ? UiTheme.FontTitle : Font,
                slot,
                foreground,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);

            left += width;
        }

        if (Focused && ShowFocusCues && selectedRect.Width > 0)
        {
            using var focusPen = new Pen(UiTheme.FocusRing, 1.5f);
            g.DrawRectangle(focusPen, Rectangle.Inflate(selectedRect, -3, -3));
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

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);

        int index = HitTest(e.X);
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

        int index = HitTest(e.X);
        if (index < 0 || index == _selectedIndex)
        {
            return;
        }

        Focus();
        SelectIndexFromUser(index);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_options.Count == 0)
        {
            return;
        }

        int target = e.KeyCode switch
        {
            Keys.Left or Keys.Up => Math.Max(_selectedIndex - 1, 0),
            Keys.Right or Keys.Down => Math.Min(_selectedIndex + 1, _options.Count - 1),
            Keys.Home => 0,
            Keys.End => _options.Count - 1,
            _ => -1,
        };

        if (target >= 0 && target != _selectedIndex)
        {
            SelectIndexFromUser(target);
            e.Handled = true;
        }
    }

    private void SelectIndexFromUser(int index)
    {
        _selectedIndex = index;
        Invalidate();
        SelectionChanged?.Invoke(this, index);
    }

    private int HitTest(int x)
    {
        int left = 0;
        for (int i = 0; i < _options.Count; i++)
        {
            int width = MeasureItemWidth(_options[i]);
            if (x >= left && x < left + width)
            {
                return i;
            }

            left += width;
        }

        return -1;
    }

    private int MeasureItemWidth(string option) =>
        TextRenderer.MeasureText(option, UiTheme.FontTitle).Width + UiTheme.Scale(ItemPaddingDesign * 2);
}
