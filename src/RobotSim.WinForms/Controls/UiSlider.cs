namespace RobotSim.WinForms.Controls;

/// <summary>统一的主题滑杆，支持鼠标拖动、方向键和可访问名称。</summary>
internal sealed class UiSlider : Control
{
    private const int PreferredHeightDesign = 34;
    private const int TrackHeightDesign = 5;
    private const int ThumbSizeDesign = 18;

    private int _minimum;
    private int _maximum = 100;
    private int _value = 50;
    private int _smallChange = 1;
    private int _largeChange = 10;
    private bool _dragging;
    private bool _hovered;
    private bool _syncingAccessibilityProxy;
    private readonly TrackBar _accessibilityProxy;

    public UiSlider()
    {
        _accessibilityProxy = new TrackBar
        {
            Minimum = 0,
            Maximum = 100,
            Value = 50,
            SmallChange = 1,
            LargeChange = 10,
            TickStyle = TickStyle.None,
            TabStop = false,
            Visible = true,
            Bounds = new Rectangle(-1, 0, 1, 1),
        };
        _accessibilityProxy.ValueChanged += (_, _) =>
        {
            if (_syncingAccessibilityProxy)
            {
                return;
            }

            Value = _accessibilityProxy.Value;
        };

        SetStyle(
            ControlStyles.AllPaintingInWmPaint
            | ControlStyles.OptimizedDoubleBuffer
            | ControlStyles.ResizeRedraw
            | ControlStyles.UserPaint
            | ControlStyles.Selectable,
            true);

        BackColor = UiTheme.Card;
        Height = UiTheme.Scale(PreferredHeightDesign);
        TabStop = true;
        Cursor = Cursors.Hand;
        AccessibleRole = AccessibleRole.Slider;
        Controls.Add(_accessibilityProxy);
    }

    [System.ComponentModel.DesignerSerializationVisibility(
        System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public int Minimum
    {
        get => _minimum;
        set
        {
            if (_minimum == value)
            {
                return;
            }

            _minimum = value;
            if (_maximum < _minimum)
            {
                _maximum = _minimum;
            }

            Value = Math.Clamp(_value, _minimum, _maximum);
            SyncAccessibilityProxyRange();
            Invalidate();
        }
    }

    [System.ComponentModel.DesignerSerializationVisibility(
        System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public int Maximum
    {
        get => _maximum;
        set
        {
            if (_maximum == value)
            {
                return;
            }

            _maximum = Math.Max(value, _minimum);
            Value = Math.Clamp(_value, _minimum, _maximum);
            SyncAccessibilityProxyRange();
            Invalidate();
        }
    }

    [System.ComponentModel.DesignerSerializationVisibility(
        System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public int Value
    {
        get => _value;
        set
        {
            int clamped = Math.Clamp(value, _minimum, _maximum);
            if (_value == clamped)
            {
                return;
            }

            _value = clamped;
            SyncAccessibilityProxyValue();
            ValueChanged?.Invoke(this, EventArgs.Empty);
            Invalidate();
        }
    }

    [System.ComponentModel.DesignerSerializationVisibility(
        System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public int SmallChange
    {
        get => _smallChange;
        set
        {
            _smallChange = Math.Max(value, 1);
            _accessibilityProxy.SmallChange = _smallChange;
        }
    }

    [System.ComponentModel.DesignerSerializationVisibility(
        System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public int LargeChange
    {
        get => _largeChange;
        set
        {
            _largeChange = Math.Max(value, 1);
            _accessibilityProxy.LargeChange = _largeChange;
        }
    }

    /// <summary>保留旧 TrackBar 调用点的刻度语义；0 表示不显示刻度点。</summary>
    [System.ComponentModel.DesignerSerializationVisibility(
        System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public int TickFrequency { get; set; }

    public event EventHandler? ValueChanged;

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);

        Graphics g = e.Graphics;
        g.Clear(BackColor);
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        _accessibilityProxy.AccessibleName = AccessibleName;

        int thumbSize = UiTheme.Scale(ThumbSizeDesign);
        int left = thumbSize / 2;
        int right = Math.Max(Width - (thumbSize / 2), left + 1);
        int centerY = Height / 2;
        int trackHeight = Math.Max(UiTheme.Scale(TrackHeightDesign), 2);
        var track = new Rectangle(left, centerY - (trackHeight / 2), Math.Max(right - left, 1), trackHeight);

        using var trackPath = RoundedRect(track, trackHeight / 2);
        using var trackBrush = new SolidBrush(UiTheme.TrackGray);
        g.FillPath(trackBrush, trackPath);

        double ratio = _maximum == _minimum ? 0.0 : (_value - _minimum) / (double)(_maximum - _minimum);
        int thumbCenter = left + (int)Math.Round((right - left) * ratio);
        var progress = new Rectangle(track.Left, track.Top, Math.Max(thumbCenter - track.Left, 1), track.Height);

        if (progress.Width > 0)
        {
            using var progressPath = RoundedRect(progress, trackHeight / 2);
            using var progressBrush = new SolidBrush(Enabled ? UiTheme.NavigationAccent : UiTheme.MapBorder);
            g.FillPath(progressBrush, progressPath);
        }

        if (TickFrequency > 0 && _maximum > _minimum && Width > UiTheme.Scale(80))
        {
            using var tickBrush = new SolidBrush(UiTheme.CardBorder);
            int tickCount = ((_maximum - _minimum) / TickFrequency) + 1;
            if (tickCount <= 30)
            {
                for (int i = 0; i < tickCount; i++)
                {
                    int x = left + (int)Math.Round((right - left) * i / (double)(tickCount - 1));
                    g.FillEllipse(tickBrush, x - 1, track.Bottom + 3, 2, 2);
                }
            }
        }

        var thumb = new Rectangle(
            thumbCenter - (thumbSize / 2),
            centerY - (thumbSize / 2),
            thumbSize,
            thumbSize);
        using var thumbBrush = new SolidBrush(_hovered || Focused ? UiTheme.Card : UiTheme.CardBorderSoft);
        using var thumbBorder = new Pen(Enabled ? UiTheme.NavigationAccent : UiTheme.MapBorder, 2f);
        g.FillEllipse(thumbBrush, thumb);
        g.DrawEllipse(thumbBorder, thumb);

        if (Focused && ShowFocusCues)
        {
            using var focusPen = new Pen(UiTheme.FocusRing, 1.5f);
            g.DrawRectangle(focusPen, 1, 1, Width - 3, Height - 3);
        }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left)
        {
            return;
        }

        Focus();
        _dragging = true;
        Capture = true;
        SetValueFromX(e.X);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_dragging)
        {
            SetValueFromX(e.X);
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        _dragging = false;
        Capture = false;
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

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);

        int delta = e.KeyCode switch
        {
            Keys.Left or Keys.Down => -SmallChange,
            Keys.Right or Keys.Up => SmallChange,
            Keys.PageDown => -LargeChange,
            Keys.PageUp => LargeChange,
            _ => 0,
        };

        if (e.KeyCode == Keys.Home)
        {
            Value = Minimum;
            e.Handled = true;
            return;
        }

        if (e.KeyCode == Keys.End)
        {
            Value = Maximum;
            e.Handled = true;
            return;
        }

        if (delta != 0)
        {
            Value += delta;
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
        _dragging = false;
        Capture = false;
        Invalidate();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        _accessibilityProxy.SetBounds(-1, 0, 1, Height);
    }

    private void SyncAccessibilityProxyRange()
    {
        _syncingAccessibilityProxy = true;
        try
        {
            _accessibilityProxy.Minimum = _minimum;
            _accessibilityProxy.Maximum = _maximum;
            _accessibilityProxy.Value = Math.Clamp(_value, _minimum, _maximum);
        }
        finally
        {
            _syncingAccessibilityProxy = false;
        }
    }

    private void SyncAccessibilityProxyValue()
    {
        _syncingAccessibilityProxy = true;
        try
        {
            _accessibilityProxy.Value = Math.Clamp(_value, _accessibilityProxy.Minimum, _accessibilityProxy.Maximum);
        }
        finally
        {
            _syncingAccessibilityProxy = false;
        }
    }

    protected override AccessibleObject CreateAccessibilityInstance() => new UiSliderAccessibleObject(this);

    private void SetValueFromX(int x)
    {
        int thumbSize = UiTheme.Scale(ThumbSizeDesign);
        int left = thumbSize / 2;
        int right = Math.Max(Width - (thumbSize / 2), left + 1);
        double ratio = Math.Clamp((x - left) / (double)Math.Max(right - left, 1), 0.0, 1.0);
        Value = _minimum + (int)Math.Round((Maximum - Minimum) * ratio);
    }

    private static System.Drawing.Drawing2D.GraphicsPath RoundedRect(Rectangle rect, int radius)
    {
        int d = Math.Max(radius * 2, 0);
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

    private sealed class UiSliderAccessibleObject : ControlAccessibleObject
    {
        public UiSliderAccessibleObject(UiSlider owner)
            : base(owner)
        {
        }

        public override AccessibleRole Role => AccessibleRole.Slider;

        public override string? Name =>
            (Owner as UiSlider ?? throw new InvalidOperationException("滑杆无障碍对象绑定了错误的所有者。"))
            .AccessibleName;

        public override string? Value =>
            (Owner as UiSlider ?? throw new InvalidOperationException("滑杆无障碍对象绑定了错误的所有者。"))
            .Value
            .ToString();

    }
}
