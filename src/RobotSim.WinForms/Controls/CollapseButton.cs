namespace RobotSim.WinForms.Controls;

/// <summary>
/// 标题条右侧的折叠/展开按钮。自绘一个小三角，避免依赖图标字体。
/// </summary>
/// <remarks>
/// 不用 <see cref="Button"/>：默认按钮有系统边框与内边距，压进 40px 高的标题条里
/// 会在上下各留一道白边，看上去像贴歪了。这里只画一个字形，命中区仍是整个控件。
/// </remarks>
internal sealed class CollapseButton : Control
{
    private bool _collapsed;

    public CollapseButton()
    {
        SetStyle(
            ControlStyles.AllPaintingInWmPaint
            | ControlStyles.UserPaint
            | ControlStyles.OptimizedDoubleBuffer
            | ControlStyles.ResizeRedraw,
            true);

        Width = UiTheme.Scale(26);
        Cursor = Cursors.Hand;
        BackColor = UiTheme.Card;
        TabStop = true;
        AccessibleRole = AccessibleRole.PushButton;
        UpdateAccessibleName();
    }

    /// <summary>当前是否为「已折叠」状态。影响画出的三角方向与提示文案。</summary>
    [System.ComponentModel.DesignerSerializationVisibility(
        System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool Collapsed
    {
        get => _collapsed;
        set
        {
            if (_collapsed == value)
            {
                return;
            }

            _collapsed = value;
            UpdateAccessibleName();
            Invalidate();
        }
    }

    /// <summary>按钮对应的面板名称，用于生成无障碍名称。</summary>
    [System.ComponentModel.DesignerSerializationVisibility(
        System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string TargetName
    {
        get => _targetName;
        set
        {
            _targetName = string.IsNullOrWhiteSpace(value) ? "面板" : value;
            UpdateAccessibleName();
        }
    }

    private string _targetName = "面板";

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);

        e.Graphics.Clear(BackColor);
        e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;

        // 折叠时画「向下」三角（点它展开），展开时画「向上」三角。
        // 尺寸取半宽 7 设计像素（→10.5px）：早前用 5 时三角只有 7px 高，
        // 在 54px 高的标题条里几乎看不见，用户找不到折叠入口。
        int halfWidth = Math.Max(UiTheme.Scale(7), 8);
        int halfHeight = Math.Max(UiTheme.Scale(5), 6);
        int cx = Width / 2;
        int cy = Height / 2;

        Point[] triangle = _collapsed
            ? new[]
            {
                new Point(cx - halfWidth, cy - halfHeight),
                new Point(cx + halfWidth, cy - halfHeight),
                new Point(cx, cy + halfHeight),
            }
            : new[]
            {
                new Point(cx - halfWidth, cy + halfHeight),
                new Point(cx + halfWidth, cy + halfHeight),
                new Point(cx, cy - halfHeight),
            };

        using var brush = new SolidBrush(UiTheme.TextMuted);
        e.Graphics.FillPolygon(brush, triangle);

        if (Focused && ShowFocusCues)
        {
            using var focusPen = new Pen(UiTheme.FocusRing, 1.5f);
            e.Graphics.DrawRectangle(focusPen, 2, 2, Width - 5, Height - 5);
        }
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        base.OnMouseEnter(e);
        BackColor = UiTheme.CardBorderSoft;
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        BackColor = UiTheme.Card;
        Invalidate();
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);

        if (e.Button != MouseButtons.Left)
        {
            return;
        }

        Collapsed = !Collapsed;
        OnToggle();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode is Keys.Space or Keys.Enter)
        {
            Collapsed = !Collapsed;
            OnToggle();
            e.Handled = true;
            e.SuppressKeyPress = true;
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

    private void UpdateAccessibleName() =>
        AccessibleName = _collapsed ? $"展开{_targetName}" : $"折叠{_targetName}";

    /// <summary>切换时触发，参数是新的折叠状态。</summary>
    public event EventHandler<bool>? Toggled;

    private void OnToggle() => Toggled?.Invoke(this, _collapsed);
}
