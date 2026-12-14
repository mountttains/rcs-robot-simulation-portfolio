namespace RobotSim.WinForms.Controls;

/// <summary>与浅色主题一致的开关键，替代系统蓝色 CheckBox。</summary>
internal sealed class UiSwitch : Control
{
    private const int TrackWidthDesign = 44;
    private const int TrackHeightDesign = 22;
    private const int TextGapDesign = 12;

    private bool _checked;
    private bool _hovered;
    private bool _syncingAccessibilityProxy;
    private readonly CheckBox _accessibilityProxy;

    public UiSwitch()
    {
        _accessibilityProxy = new CheckBox
        {
            AutoSize = false,
            TabStop = false,
            Visible = true,
            Bounds = new Rectangle(-1, 0, 1, 1),
        };
        _accessibilityProxy.CheckedChanged += (_, _) =>
        {
            if (_syncingAccessibilityProxy)
            {
                return;
            }

            Checked = _accessibilityProxy.Checked;
        };

        SetStyle(
            ControlStyles.AllPaintingInWmPaint
            | ControlStyles.OptimizedDoubleBuffer
            | ControlStyles.ResizeRedraw
            | ControlStyles.UserPaint
            | ControlStyles.Selectable,
            true);

        BackColor = UiTheme.Card;
        Font = UiTheme.FontBody;
        ForeColor = UiTheme.TextPrimary;
        AccessibleRole = AccessibleRole.CheckButton;
        TabStop = true;
        Cursor = Cursors.Hand;
        Height = UiTheme.Scale(38);
        Controls.Add(_accessibilityProxy);
    }

    [System.ComponentModel.DesignerSerializationVisibility(
        System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool Checked
    {
        get => _checked;
        set
        {
            if (_checked == value)
            {
                return;
            }

            _checked = value;
            SyncAccessibilityProxy();
            CheckedChanged?.Invoke(this, EventArgs.Empty);
            Invalidate();
        }
    }

    public event EventHandler? CheckedChanged;

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);

        Graphics g = e.Graphics;
        g.Clear(BackColor);
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        _accessibilityProxy.AccessibleName = AccessibleName;

        int trackWidth = UiTheme.Scale(TrackWidthDesign);
        int trackHeight = UiTheme.Scale(TrackHeightDesign);
        int trackTop = (Height - trackHeight) / 2;
        var track = new Rectangle(0, trackTop, trackWidth, trackHeight);
        Color trackColor = !Enabled
            ? UiTheme.TrackGray
            : (_checked
                ? (_hovered
                    ? UiTheme.Mix(UiTheme.NavigationAccent, Color.White, 0.12)
                    : UiTheme.NavigationAccent)
                : UiTheme.MapBorder);

        using var trackPath = RoundedRect(track, trackHeight / 2);
        using var trackBrush = new SolidBrush(trackColor);
        g.FillPath(trackBrush, trackPath);

        int thumbSize = Math.Max(trackHeight - UiTheme.Scale(4), UiTheme.Scale(12));
        int thumbLeft = _checked
            ? track.Right - thumbSize - UiTheme.Scale(2)
            : track.Left + UiTheme.Scale(2);
        var thumb = new Rectangle(thumbLeft, trackTop + ((trackHeight - thumbSize) / 2), thumbSize, thumbSize);
        using var thumbBrush = new SolidBrush(Enabled ? UiTheme.Card : UiTheme.CardBorderSoft);
        g.FillEllipse(thumbBrush, thumb);

        int textLeft = track.Right + UiTheme.Scale(TextGapDesign);
        TextRenderer.DrawText(
            g,
            Text,
            Font,
            new Rectangle(textLeft, 0, Math.Max(Width - textLeft, 0), Height),
            Enabled ? ForeColor : UiTheme.TextMuted,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);

        if (Focused && ShowFocusCues)
        {
            using var focusPen = new Pen(UiTheme.FocusRing, 1.5f);
            using var focusPath = RoundedRect(new Rectangle(1, 1, Width - 3, Height - 3), UiTheme.Scale(5));
            g.DrawPath(focusPen, focusPath);
        }
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        base.OnMouseEnter(e);
        _hovered = true;
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _hovered = false;
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button == MouseButtons.Left && ClientRectangle.Contains(e.Location))
        {
            Focus();
            Checked = !Checked;
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);

        if (e.KeyCode is Keys.Space or Keys.Enter)
        {
            Checked = !Checked;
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

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        _accessibilityProxy.SetBounds(-1, 0, 1, Height);
    }

    private void SyncAccessibilityProxy()
    {
        _syncingAccessibilityProxy = true;
        try
        {
            _accessibilityProxy.Checked = _checked;
        }
        finally
        {
            _syncingAccessibilityProxy = false;
        }
    }

    internal void Toggle() => Checked = !Checked;

    protected override AccessibleObject CreateAccessibilityInstance() => new UiSwitchAccessibleObject(this);

    private static System.Drawing.Drawing2D.GraphicsPath RoundedRect(Rectangle rect, int radius)
    {
        int d = Math.Max(radius * 2, 1);
        var path = new System.Drawing.Drawing2D.GraphicsPath();
        path.AddArc(rect.X, rect.Y, d, d, 180, 90);
        path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
        path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    private sealed class UiSwitchAccessibleObject : ControlAccessibleObject
    {
        public UiSwitchAccessibleObject(UiSwitch owner)
            : base(owner)
        {
        }

        public override string? DefaultAction => "切换";

        public override string? Name => SwitchOwner.AccessibleName ?? SwitchOwner.Text;

        public override AccessibleRole Role => AccessibleRole.CheckButton;

        public override AccessibleStates State =>
            base.State | (SwitchOwner.Checked ? AccessibleStates.Checked : AccessibleStates.None);

        private UiSwitch SwitchOwner =>
            Owner as UiSwitch ?? throw new InvalidOperationException("开关无障碍对象绑定了错误的所有者。");

        public override void DoDefaultAction() => SwitchOwner.Toggle();

    }
}
