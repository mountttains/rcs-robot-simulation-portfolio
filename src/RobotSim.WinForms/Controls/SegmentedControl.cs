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
    private const int ItemPaddingDesign = 14;
    private const int HeightDesign = 34;

    private readonly List<string> _options = new();
    private int _selectedIndex;
    private int _hoverIndex = -1;
    private bool _usePrimaryAccent;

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

    /// <summary>是否使用橙色主操作强调；默认使用蓝色导航强调。</summary>
    [System.ComponentModel.DesignerSerializationVisibility(
        System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool UsePrimaryAccent
    {
        get => _usePrimaryAccent;
        set
        {
            if (_usePrimaryAccent == value)
            {
                return;
            }

            _usePrimaryAccent = value;
            Invalidate();
        }
    }

    /// <summary>选中项变化时触发。</summary>
    public event EventHandler<int>? SelectionChanged;

    /// <summary>批量设置选项。会按文字宽度重算控件宽度。</summary>
    public void SetOptions(params string[] options)
    {
        ArgumentNullException.ThrowIfNull(options);

        _options.Clear();
        _options.AddRange(options);
        _selectedIndex = _options.Count > 0 ? 0 : -1;

        RebuildAccessibilityTargets();
        Width = MeasureTotalWidth();
        LayoutAccessibilityTargets();
        UpdateAccessibilityStates();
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
        UpdateAccessibilityStates();
        AccessibilityNotifyClients(AccessibleEvents.Selection, index);
        for (int i = 0; i < Controls.Count; i++)
        {
            AccessibilityNotifyClients(AccessibleEvents.StateChange, i);
        }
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
                using var brush = new SolidBrush(
                    _usePrimaryAccent ? UiTheme.AccentSoft : UiTheme.NavigationAccentSoft);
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

            Color foreground = selected
                ? (_usePrimaryAccent ? UiTheme.AccentText : UiTheme.NavigationAccent)
                : UiTheme.SectionTitle;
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

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        LayoutAccessibilityTargets();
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
        UpdateAccessibilityStates();
        AccessibilityNotifyClients(AccessibleEvents.Selection, index);
        for (int i = 0; i < Controls.Count; i++)
        {
            AccessibilityNotifyClients(AccessibleEvents.StateChange, i);
        }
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

    private Rectangle GetItemBounds(int index)
    {
        int left = 0;
        for (int i = 0; i < index; i++)
        {
            left += MeasureItemWidth(_options[i]);
        }

        return new Rectangle(left, 0, MeasureItemWidth(_options[index]), Height);
    }

    private void RebuildAccessibilityTargets()
    {
        foreach (Control control in Controls.Cast<Control>().ToArray())
        {
            Controls.Remove(control);
            control.Dispose();
        }

        for (int i = 0; i < _options.Count; i++)
        {
            var target = new SegmentAccessibilityTarget(this, i)
            {
                AccessibleName = _options[i],
                AccessibleRole = AccessibleRole.RadioButton,
                BackColor = Color.Transparent,
                Cursor = Cursors.Hand,
                TabStop = false,
            };
            Controls.Add(target);
        }
    }

    private void LayoutAccessibilityTargets()
    {
        for (int i = 0; i < Controls.Count && i < _options.Count; i++)
        {
            Controls[i].Bounds = GetItemBounds(i);
        }
    }

    private void UpdateAccessibilityStates()
    {
        for (int i = 0; i < Controls.Count && i < _options.Count; i++)
        {
            Controls[i].AccessibleDescription =
                i == _selectedIndex ? "已选中" : "未选中";
        }
    }

    private void SelectFromPointer(int index)
    {
        if (index < 0 || index == _selectedIndex)
        {
            return;
        }

        Focus();
        SelectIndexFromUser(index);
    }

    private void SetHoverIndex(int index)
    {
        if (_hoverIndex == index)
        {
            return;
        }

        _hoverIndex = index;
        Cursor = index >= 0 ? Cursors.Hand : Cursors.Default;
        Invalidate();
    }

    private sealed class SegmentAccessibilityTarget(
        SegmentedControl owner,
        int index)
        : Label
    {
        protected override AccessibleObject CreateAccessibilityInstance() =>
            new SegmentItemAccessibleObject(owner, index, this);

        protected override void OnClick(EventArgs e)
        {
            base.OnClick(e);
            owner.SelectFromPointer(index);
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            owner.SetHoverIndex(index);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            owner.SetHoverIndex(-1);
        }
    }

    private sealed class SegmentItemAccessibleObject(
        SegmentedControl owner,
        int index,
        Control control)
        : ControlAccessibleObject(control)
    {
        public override string? Name
        {
            get => owner._options[index];
            set { }
        }

        public override AccessibleRole Role => AccessibleRole.RadioButton;

        public override AccessibleStates State
        {
            get
            {
                AccessibleStates state =
                    AccessibleStates.Selectable | AccessibleStates.Focusable;
                if (index == owner._selectedIndex)
                {
                    state |= AccessibleStates.Checked | AccessibleStates.Selected;
                }
                if (owner.Focused && index == owner._selectedIndex)
                {
                    state |= AccessibleStates.Focused;
                }
                return state;
            }
        }

        public override string? DefaultAction => "选择";

        public override void DoDefaultAction() =>
            owner.SelectFromPointer(index);

        public override void Select(AccessibleSelection flags)
        {
            if ((flags & (AccessibleSelection.TakeFocus |
                          AccessibleSelection.TakeSelection)) != 0)
            {
                owner.SelectFromPointer(index);
            }
        }
    }

}
