namespace RobotSim.WinForms.Controls;

/// <summary>
/// 右侧业务面板：车辆 / 任务 / 格口三个页签，每个页签是一组行式列表。
/// </summary>
/// <remarks>
/// <para>
/// 页签用自绘的 48px 条而不是 <see cref="TabControl"/>：原生页签的边框、选中态、
/// 内边距都受系统主题控制，在一张白卡片上会显得脏，而且没法做出模板里
/// 「文字 + 灰色计数 + 下划线 2px」的形态。
/// </para>
/// <para>
/// 行内容用真 <see cref="Label"/>：文本要进 UI Automation 树，验收脚本才能读到
/// 「任务编号 · 状态」，而不必按像素猜行位置。
/// </para>
/// </remarks>
internal sealed class SidePanel : Panel
{
    private const int TabBarHeightDesign = 48;
    private const int RowHeightDesign = 54;

    private readonly List<Tab> _tabs = new();
    private readonly Panel _tabStrip;
    private readonly Panel _pageHost;
    private readonly Panel _pageCanvas;
    private readonly Panel _filterHost;
    private readonly Panel _filterFrame;
    private readonly TextBox _filterBox;
    private readonly int _tabBarHeight;
    private readonly int _rowHeight;

    private int _selectedIndex = -1;
    private Label? _emptyHint;
    private IReadOnlyList<RowModel> _sourceRows = Array.Empty<RowModel>();
    private string _sourceEmptyText = "暂无数据";

    public SidePanel()
    {
        SetStyle(ControlStyles.Selectable, true);
        _tabBarHeight = UiTheme.Scale(TabBarHeightDesign);
        _rowHeight = UiTheme.Scale(RowHeightDesign);

        BackColor = UiTheme.Card;
        DoubleBuffered = true;
        TabStop = true;
        AccessibleRole = AccessibleRole.PageTabList;
        AccessibleName = "业务态势页签";
        AccessibleDescription = "使用左右方向键切换车辆、任务和格口。";

        _tabStrip = new Panel
        {
            Dock = DockStyle.Top,
            Height = _tabBarHeight,
            BackColor = UiTheme.Card,
        };
        _tabStrip.Paint += DrawTabStrip;
        _tabStrip.MouseDown += HandleTabStripClick;

        _filterBox = new TextBox
        {
            Dock = DockStyle.None,
            AutoSize = false,
            Font = UiTheme.FontBody,
            ForeColor = UiTheme.TextPrimary,
            BackColor = UiTheme.Card,
            BorderStyle = BorderStyle.None,
            PlaceholderText = "筛选编号或状态",
            AccessibleName = "筛选业务态势列表",
        };
        _filterBox.TextChanged += (_, _) =>
        {
            _lastSignature = null;
            SyncRows(FilterRows(_sourceRows), EffectiveEmptyText(_sourceEmptyText));
        };
        _filterFrame = new Panel
        {
            BackColor = UiTheme.Card,
            Height = UiTheme.Scale(42),
        };
        _filterFrame.Paint += (_, e) =>
        {
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            var bounds = new Rectangle(0, 0, _filterFrame.Width - 1, _filterFrame.Height - 1);
            using var path = KpiCard.RoundedRect(bounds, UiTheme.Scale(5));
            using var pen = new Pen(
                _filterBox.Focused ? UiTheme.FocusRing : UiTheme.CardBorder,
                _filterBox.Focused ? 1.5f : 1f);
            e.Graphics.DrawPath(pen, path);
        };
        _filterBox.GotFocus += (_, _) => _filterFrame.Invalidate();
        _filterBox.LostFocus += (_, _) => _filterFrame.Invalidate();
        _filterFrame.Controls.Add(_filterBox);

        _filterHost = new Panel
        {
            Dock = DockStyle.Top,
            Height = _filterFrame.Height + UiTheme.Scale(18),
            BackColor = UiTheme.Card,
            Padding = new Padding(
                UiTheme.Scale(16),
                UiTheme.Scale(4),
                UiTheme.Scale(16),
                UiTheme.Scale(10)),
        };
        _filterHost.Controls.Add(_filterFrame);
        void LayoutFilterBox()
        {
            int width = Math.Max(
                _filterHost.ClientSize.Width - _filterHost.Padding.Horizontal,
                20);
            _filterFrame.SetBounds(
                _filterHost.Padding.Left,
                Math.Max(
                    (_filterHost.ClientSize.Height - _filterFrame.Height) / 2,
                    0),
                width,
                _filterFrame.Height);

            int horizontalInset = UiTheme.Scale(12);
            _filterBox.SetBounds(
                horizontalInset,
                0,
                Math.Max(width - (horizontalInset * 2), 20),
                _filterFrame.Height);
        }
        _filterHost.Resize += (_, _) => LayoutFilterBox();
        LayoutFilterBox();

        _pageHost = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = UiTheme.Card,
            AutoScroll = true,
            TabStop = true,
            AccessibleRole = AccessibleRole.List,
            AccessibleName = "业务态势列表滚动区",
        };
        _pageCanvas = new Panel
        {
            BackColor = UiTheme.Card,
            Location = Point.Empty,
        };
        _pageHost.Controls.Add(_pageCanvas);
        _pageHost.Resize += (_, _) => LayoutPageCanvas();

        Controls.Add(_pageHost);
        Controls.Add(_filterHost);
        Controls.Add(_tabStrip);
    }

    /// <summary>当前选中的页签索引。<see cref="SelectionChanged"/> 由用户点击触发。</summary>
    public int SelectedIndex => _selectedIndex;

    /// <summary>列表筛选框的占位文案。</summary>
    [System.ComponentModel.DesignerSerializationVisibility(
        System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string FilterPlaceholder
    {
        get => _filterBox.PlaceholderText;
        set => _filterBox.PlaceholderText = value ?? string.Empty;
    }

    /// <summary>用户切换页签时触发。</summary>
    public event EventHandler<int>? SelectionChanged;

    /// <summary>
    /// 用户点击某一行时触发，参数为该行的 <see cref="RowModel.Key"/>。
    /// </summary>
    /// <remarks>
    /// 用 key 而不是行号：行顺序会随数据排序变化（车辆按编号排序），行号在两次刷新之间不稳定。
    /// </remarks>
    public event EventHandler<string>? RowClicked;

    /// <summary>当前高亮的行 key。null 表示不高亮任何行。</summary>
    /// <remarks>
    /// 加 <see cref="DesignerSerializationVisibilityAttribute"/>：本控件从不进设计器，
    /// 而 WinForms 分析器会对 public 且可写的属性报 WFO1000（缺序列化配置），这里是误报。
    /// </remarks>
    [System.ComponentModel.DesignerSerializationVisibility(
        System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string? SelectedKey
    {
        get => _selectedKey;
        set
        {
            if (string.Equals(_selectedKey, value, StringComparison.Ordinal))
            {
                return;
            }

            _selectedKey = value;
            foreach (RowView row in _rows)
            {
                row.SetSelected(row.Key is not null && string.Equals(row.Key, _selectedKey, StringComparison.Ordinal));
            }
        }
    }

    private string? _selectedKey;

    /// <summary>添加一个页签，返回其索引。</summary>
    public int AddTab(string title)
    {
        _tabs.Add(new Tab(title));
        if (_selectedIndex < 0)
        {
            _selectedIndex = 0;
        }

        _tabStrip.Invalidate();
        return _tabs.Count - 1;
    }

    /// <summary>设置页签标题上的灰色计数。传 null 表示不显示。</summary>
    public void SetTabCount(int index, string? count)
    {
        if (index < 0 || index >= _tabs.Count)
        {
            return;
        }

        _tabs[index] = _tabs[index] with { Count = count };
        _tabStrip.Invalidate();
    }

    /// <summary>选中某个页签（不触发 <see cref="SelectionChanged"/>，供程序初始化用）。</summary>
    public void SetSelectedIndex(int index)
    {
        if (index < 0 || index >= _tabs.Count || index == _selectedIndex)
        {
            return;
        }

        _selectedIndex = index;
        _tabStrip.Invalidate();
        BuildPage(index);
    }

    /// <summary>
    /// 用一组行刷新某个页签。行数变化时才重建控件，行数不变只改文本——
    /// 每帧重建会让鼠标按下与抬起之间的控件被换掉，点击选中时灵时不灵。
    /// </summary>
    public void SetRows(int tabIndex, IReadOnlyList<RowModel> rows, string emptyText)
    {
        ArgumentNullException.ThrowIfNull(rows);

        if (tabIndex != _selectedIndex)
        {
            // 非当前页的数据先丢掉：面板只显示一页，缓存其它页会在切换时突然变成旧数据。
            return;
        }

        _sourceRows = rows;
        _sourceEmptyText = emptyText;
        SyncRows(FilterRows(_sourceRows), EffectiveEmptyText(emptyText));
    }

    private void BuildPage(int index)
    {
        // 切页时清空，等待下一次 SetRows 填内容。
        foreach (Control control in _pageCanvas.Controls.Cast<Control>().ToArray())
        {
            control.Dispose();
        }

        _rows.Clear();
        _emptyHint = null;
        _lastSignature = null;
        _sourceRows = Array.Empty<RowModel>();
        _sourceEmptyText = "暂无数据";
        _pageHost.AutoScrollPosition = Point.Empty;
        LayoutPageCanvas(0);

        if (_filterBox.TextLength > 0)
        {
            _filterBox.Clear();
        }

        _ = index;
    }

    private readonly List<RowView> _rows = new();
    private string? _lastSignature;

    private void SyncRows(IReadOnlyList<RowModel> rows, string emptyText)
    {
        // 签名用于判断「内容真的变了没有」。每帧重排 Label 位置会触发大量
        // 无效布局，30FPS 下表现为右侧面板持续抖动。
        var builder = new System.Text.StringBuilder(rows.Count * 40);
        builder.Append(_filterBox.Text).Append('\u001e');
        foreach (RowModel row in rows)
        {
            builder.Append(row.Signature).Append('\u001f');
        }

        string key = builder.ToString();
        if (key == _lastSignature)
        {
            return;
        }

        _lastSignature = key;
        LayoutPageCanvas(rows.Count);

        while (_rows.Count > rows.Count)
        {
            RowView last = _rows[^1];
            _rows.RemoveAt(_rows.Count - 1);
            last.Dispose();
        }

        while (_rows.Count < rows.Count)
        {
            RowView view = CreateRowView();
            _rows.Add(view);
        }

        int rowWidth = Math.Max(
            _pageCanvas.Width > 0 ? _pageCanvas.Width - 2 : Width - 2,
            20);

        for (int i = 0; i < rows.Count; i++)
        {
            _rows[i].Bind(rows[i], i * _rowHeight, rows[i].Key, rowWidth);
            _rows[i].SetSelected(rows[i].Key is not null && string.Equals(rows[i].Key, _selectedKey, StringComparison.Ordinal));
        }

        SyncEmptyHint(rows.Count == 0, emptyText);
    }

    private IReadOnlyList<RowModel> FilterRows(IReadOnlyList<RowModel> rows)
    {
        string filter = _filterBox.Text.Trim();
        if (filter.Length == 0)
        {
            return rows;
        }

        return rows
            .Where(row =>
                row.Title.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                row.Sub.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                (row.Badge?.Contains(filter, StringComparison.OrdinalIgnoreCase) ?? false) ||
                (row.Key?.Contains(filter, StringComparison.OrdinalIgnoreCase) ?? false))
            .ToArray();
    }

    private string EffectiveEmptyText(string emptyText) =>
        _filterBox.Text.Trim().Length == 0
            ? emptyText
            : "没有匹配当前筛选条件的记录";

    private void SyncEmptyHint(bool visible, string text)
    {
        if (!visible)
        {
            if (_emptyHint is not null)
            {
                _pageCanvas.Controls.Remove(_emptyHint);
                _emptyHint.Dispose();
                _emptyHint = null;
            }

            return;
        }

        if (_emptyHint is null)
        {
            _emptyHint = new Label
            {
                Text = text,
                AutoSize = false,
                Font = UiTheme.FontBody,
                ForeColor = UiTheme.TextMuted,
                BackColor = UiTheme.Card,
                TextAlign = ContentAlignment.MiddleLeft,
                Left = 0,
                Top = 0,
                Height = _rowHeight,
            };
            _pageCanvas.Controls.Add(_emptyHint);
        }

        _emptyHint.Text = text;
        _emptyHint.Width = Math.Max(
            _pageCanvas.Width > 0 ? _pageCanvas.Width - 2 : Width - 2,
            20);
        _emptyHint.BringToFront();
    }

    private RowView CreateRowView()
    {
        // 用面板自身宽度兜底：_pageHost 是 Dock=Fill，构建早期 ClientSize 可能还是 0，
        // 按它算会让每一行宽度只有兜底的 20px，文字被压成一条。
        int currentWidth = Math.Max(
            _pageCanvas.Width > 0 ? _pageCanvas.Width - 2 : Width - 2,
            20);

        var host = new Panel
        {
            BackColor = UiTheme.Card,
            Height = _rowHeight,
            Left = 0,
            Width = currentWidth,
        };

        // 整行可点：点标题、点副标题、点圆点都应该选中同一台车。
        // 只给 Panel 挂事件不够——Label 会吃掉点击，所以逐个挂。

        var dot = new Panel
        {
            Width = UiTheme.Scale(8),
            Height = UiTheme.Scale(8),
            BackColor = UiTheme.TextMuted,
        };

        var title = new Label
        {
            AutoSize = false,
            Font = UiTheme.FontBody,
            ForeColor = UiTheme.TextPrimary,
            BackColor = Color.Transparent,
            TextAlign = ContentAlignment.BottomLeft,
        };

        var badge = new Label
        {
            AutoSize = false,
            Font = UiTheme.FontSmall,
            ForeColor = UiTheme.TextPrimary,
            BackColor = UiTheme.AccentSoft,
            TextAlign = ContentAlignment.MiddleCenter,
            UseMnemonic = false,
        };

        var sub = new Label
        {
            AutoSize = false,
            Font = UiTheme.FontSmall,
            ForeColor = UiTheme.TextMuted,
            BackColor = Color.Transparent,
            TextAlign = ContentAlignment.TopLeft,
        };

        host.Controls.Add(title);
        host.Controls.Add(badge);
        host.Controls.Add(sub);
        host.Controls.Add(dot);
        _pageCanvas.Controls.Add(host);

        var view = new RowView(host, dot, title, badge, sub, _rowHeight);

        // 点击：把行 key 报上去。key 为空的行点了没反应。
        EventHandler clickHandler = (_, _) =>
        {
            if (view.Key is { } key)
            {
                RowClicked?.Invoke(this, key);
            }
        };

        host.Click += clickHandler;
        title.Click += clickHandler;
        sub.Click += clickHandler;
        badge.Click += clickHandler;
        dot.Click += clickHandler;

        // 立即按当前宽度排一次内部控件。
        // 不能只等 OnResize：面板尺寸在行创建之前就已固定时 OnResize 不会再触发，
        // 子控件的 Left/Top 会一直停在 0、宽高停在默认值，表现为「侧栏一片空白」。
        view.SetWidth(currentWidth);

        return view;
    }

    /// <summary>
    /// 滚动区只移动一个固定高度的内容面板，行控件保持相对坐标。
    /// </summary>
    /// <remarks>
    /// 直接把行放在 <see cref="ScrollableControl.AutoScroll"/> 控件里时，滚动后
    /// <see cref="Control.Top"/> 会包含负滚动偏移；实时刷新再把 Top 写回绝对位置，
    /// 就会与滚动位置互相覆盖，表现为列表来回跳或到不了底部。
    /// </remarks>
    private void LayoutPageCanvas(int? contentRowCount = null)
    {
        int rows = contentRowCount ??
            (_rows.Count > 0
                ? _rows.Count
                : _emptyHint is null ? 0 : 1);
        int contentHeight = Math.Max(
            rows * _rowHeight,
            _pageHost.ClientSize.Height);
        bool needsVerticalScroll = contentHeight > _pageHost.ClientSize.Height;
        int contentWidth = Math.Max(
            _pageHost.ClientSize.Width -
                (needsVerticalScroll
                    ? SystemInformation.VerticalScrollBarWidth
                    : 0) -
                2,
            20);

        if (_pageCanvas.Width != contentWidth)
        {
            _pageCanvas.Width = contentWidth;
        }

        if (_pageCanvas.Height != contentHeight)
        {
            _pageCanvas.Height = contentHeight;
        }

        _pageHost.AutoScrollMinSize = new Size(0, contentHeight);
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);

        _tabStrip.Invalidate();
        LayoutPageCanvas();

        int width = Math.Max(_pageCanvas.Width - 2, 20);
        foreach (RowView row in _rows)
        {
            row.SetWidth(width);
        }

        if (_emptyHint is not null)
        {
            _emptyHint.Width = width;
        }
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);

        if (!Visible || _sourceRows.Count == 0)
        {
            return;
        }

        // 行首次创建时父控件可能仍不可见，徽标的可见性会暂时返回 false，
        // 若签名已缓存，页面真正显示后就再也不会重新计算宽度。
        _lastSignature = null;
        SyncRows(FilterRows(_sourceRows), EffectiveEmptyText(_sourceEmptyText));
    }

    private void HandleTabStripClick(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left)
        {
            return;
        }

        int index = HitTestTab(e.X);
        if (index < 0 || index == _selectedIndex)
        {
            return;
        }

        Focus();
        ActivateTab(index);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);

        if (_tabs.Count == 0)
        {
            return;
        }

        int target = e.KeyCode switch
        {
            Keys.Left => Math.Max(_selectedIndex - 1, 0),
            Keys.Right => Math.Min(_selectedIndex + 1, _tabs.Count - 1),
            Keys.Home => 0,
            Keys.End => _tabs.Count - 1,
            _ => -1,
        };

        if (target >= 0 && target != _selectedIndex)
        {
            ActivateTab(target);
            e.Handled = true;
        }
    }

    protected override void OnGotFocus(EventArgs e)
    {
        base.OnGotFocus(e);
        _tabStrip.Invalidate();
    }

    protected override void OnLostFocus(EventArgs e)
    {
        base.OnLostFocus(e);
        _tabStrip.Invalidate();
    }

    private void ActivateTab(int index)
    {
        _selectedIndex = index;
        _lastSignature = null;
        _tabStrip.Invalidate();
        BuildPage(index);
        SelectionChanged?.Invoke(this, index);
    }

    private int HitTestTab(int x)
    {
        int left = UiTheme.Scale(14);
        for (int i = 0; i < _tabs.Count; i++)
        {
            int width = MeasureTabWidth(_tabs[i], i);
            if (x >= left && x < left + width)
            {
                return i;
            }

            left += width;
        }

        return -1;
    }

    private int MeasureTabWidth(Tab tab, int index)
    {
        Size textSize = TextRenderer.MeasureText(tab.Title, UiTheme.FontTitle);
        int width = textSize.Width + UiTheme.Scale(20);

        if (!string.IsNullOrEmpty(tab.Count))
        {
            width += TextRenderer.MeasureText(tab.Count, UiTheme.FontSmall).Width + UiTheme.Scale(4);
        }

        _ = index;
        return width;
    }

    private void DrawTabStrip(object? sender, PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.Clear(UiTheme.Card);
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

        int left = UiTheme.Scale(14);
        int baseline = (_tabBarHeight - 1);

        for (int i = 0; i < _tabs.Count; i++)
        {
            Tab tab = _tabs[i];
            bool selected = i == _selectedIndex;
            int width = MeasureTabWidth(tab, i);

            Color foreground = selected ? UiTheme.NavigationAccent : UiTheme.TextMuted;

            var titleRect = new Rectangle(left, 0, width, _tabBarHeight - UiTheme.Scale(2));
            string title = tab.Title;
            if (!string.IsNullOrEmpty(tab.Count))
            {
                title += " " + tab.Count;
            }

            TextRenderer.DrawText(
                g,
                title,
                UiTheme.FontTitle,
                titleRect,
                foreground,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);

            if (selected)
            {
                // 选中态下划线 2px：与文字同色，长度只覆盖文字区域而不是整格。
                int underlineWidth = Math.Max(width - UiTheme.Scale(12), 10);
                int underlineX = left + ((width - underlineWidth) / 2);
                using var brush = new SolidBrush(UiTheme.NavigationAccent);
                g.FillRectangle(
                    brush,
                    underlineX,
                    baseline - UiTheme.Scale(8),
                    underlineWidth,
                    Math.Max(UiTheme.Scale(2), 2));
            }

            left += width;
        }

        if (Focused && ShowFocusCues)
        {
            int selectedLeft = UiTheme.Scale(14);
            for (int i = 0; i < _selectedIndex; i++)
            {
                selectedLeft += MeasureTabWidth(_tabs[i], i);
            }

            int selectedWidth = _selectedIndex >= 0 && _selectedIndex < _tabs.Count
                ? MeasureTabWidth(_tabs[_selectedIndex], _selectedIndex)
                : 0;
            if (selectedWidth > 0)
            {
                ControlPaint.DrawFocusRectangle(
                    g,
                    new Rectangle(selectedLeft + 3, 3, selectedWidth - 6, _tabBarHeight - 8),
                    UiTheme.TextPrimary,
                    UiTheme.Card);
            }
        }

        // 页签条下沿分隔线。
        using var border = new Pen(UiTheme.CardBorder);
        g.DrawLine(border, 0, baseline, Width, baseline);
    }

    private sealed record Tab(string Title, string? Count = null);

    /// <summary>
    /// 一行的内容。由调用方组装，面板不解释字段含义。
    /// </summary>
    /// <param name="Title">主标题，如「R01 · 执行中」。</param>
    /// <param name="Sub">副标题，如「P2 → D3 · 已完成 2 单」。</param>
    /// <param name="DotColor">左侧状态点颜色。</param>
    /// <param name="Signature">用于判断内容是否变化的短标识，必须覆盖全部可见字段。</param>
    public readonly record struct RowModel(string Title, string Sub, Color DotColor, string Signature)
    {
        /// <summary>
        /// 行的稳定标识，用于点击与选中高亮。null 表示这行不可点。
        /// </summary>
        /// <remarks>
        /// 不放进主构造参数：现有的三个页签（任务、格口）里有不可点的行，
        /// 给所有构造点都加一个 null 实参只是噪声。
        /// </remarks>
        public string? Key { get; init; }

        /// <summary>右侧状态徽标。为空时不显示。</summary>
        public string? Badge { get; init; }
    }

    /// <summary>一行对应的控件组。行控件按需复用，不每帧重建。</summary>
    private sealed class RowView : IDisposable
    {
        private readonly Panel _host;
        private readonly Panel _dot;
        private readonly Label _title;
        private readonly Label _badge;
        private readonly Label _sub;
        private readonly int _height;
        private bool _selected;
        private Color _badgeTint = UiTheme.TextMuted;

        public RowView(Panel host, Panel dot, Label title, Label badge, Label sub, int height)
        {
            _host = host;
            _dot = dot;
            _title = title;
            _badge = badge;
            _sub = sub;
            _height = height;

            _host.Cursor = Cursors.Hand;
        }

        /// <summary>这一行当前绑定的 key。null 表示不可点。</summary>
        public string? Key { get; private set; }

        /// <summary>设置选中高亮。</summary>
        /// <remarks>
        /// 高亮用背景色而不是前景色：副标题本来就是弱化灰色，改前景在浅色主题上会看不清。
        /// </remarks>
        public void SetSelected(bool selected)
        {
            if (_selected == selected)
            {
                return;
            }

            _selected = selected;
            Color background = selected ? UiTheme.SelectedRow : UiTheme.Card;

            _host.BackColor = background;
            _title.BackColor = background;
            _badge.BackColor = selected
                ? UiTheme.Mix(_badgeTint, UiTheme.Card, 0.86)
                : UiTheme.Mix(_badgeTint, UiTheme.Card, 0.9);
            _sub.BackColor = background;
        }

        public void Bind(RowModel model, int top, string? key, int width)
        {
            Key = key;

            if (_title.Text != model.Title)
            {
                _title.Text = model.Title;
            }

            if (_sub.Text != model.Sub)
            {
                _sub.Text = model.Sub;
            }

            string badgeText = model.Badge ?? string.Empty;
            if (_badge.Text != badgeText)
            {
                _badge.Text = badgeText;
            }

            _badge.Visible = badgeText.Length > 0;
            _badgeTint = model.DotColor;
            _badge.ForeColor = UiTheme.TextPrimary;
            _badge.BackColor = _selected
                ? UiTheme.Mix(_badgeTint, UiTheme.Card, 0.86)
                : UiTheme.Mix(_badgeTint, UiTheme.Card, 0.9);

            if (_dot.BackColor != model.DotColor)
            {
                _dot.BackColor = model.DotColor;
            }

            _title.AccessibleName = badgeText.Length == 0
                ? model.Title
                : $"{model.Title} · {badgeText}";

            if (_host.Top != top)
            {
                _host.Top = top;
            }

            _host.Visible = true;
            SetWidth(width);
        }

        public Panel Host => _host;

        public void SetWidth(int width)
        {
            if (_host.Width != width)
            {
                _host.Width = width;
            }

            int inset = UiTheme.Scale(14);
            int dotSize = _dot.Width;
            int textLeft = inset + dotSize + UiTheme.Scale(8);
            int badgeWidth = _badge.Visible
                ? Math.Min(
                    TextRenderer.MeasureText(_badge.Text, _badge.Font).Width + UiTheme.Scale(14),
                    UiTheme.Scale(96))
                : 0;
            int badgeGap = badgeWidth > 0 ? UiTheme.Scale(8) : 0;
            int textWidth = Math.Max(width - textLeft - inset - badgeWidth - badgeGap, 20);

            _dot.Left = inset;
            _dot.Top = (_height - dotSize) / 2;

            int titleHeight = (_height / 2) - UiTheme.Scale(2);
            _title.Left = textLeft;
            _title.Top = UiTheme.Scale(7);
            _title.Width = textWidth;
            _title.Height = titleHeight;

            _badge.Left = width - inset - badgeWidth;
            _badge.Top = (_height - UiTheme.Scale(28)) / 2;
            _badge.Width = badgeWidth;
            _badge.Height = UiTheme.Scale(28);
            _badge.Visible = badgeWidth > 0;
            _badge.Region?.Dispose();
            _badge.Region = badgeWidth > 0
                ? new Region(RoundedRect(new Rectangle(0, 0, badgeWidth, _badge.Height), _badge.Height / 2))
                : null;

            _sub.Left = textLeft;
            _sub.Top = _title.Bottom;
            _sub.Width = textWidth;
            _sub.Height = Math.Max(_height - _title.Bottom - UiTheme.Scale(4), 14);
        }

        public void Dispose()
        {
            _host.Dispose();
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
    }
}
