namespace RobotSim.WinForms.Controls;

/// <summary>
/// 底部事件流。承载「刚才发生过什么」，是后续所有里程碑验收的凭证。
/// </summary>
/// <remarks>
/// <para>
/// 用自绘列表而不是 <see cref="ListView"/>：ListView 的行高、悬停态、分隔线
/// 都受系统主题控制，无法做出扁平紧凑的运维流水观感。
/// </para>
/// <para>
/// 自绘还带来一个必要的性能修正：<c>ListView.EnsureVisible</c> 每次调用都会触发
/// 滚动重绘，在高频刷新路径里会拖住 UI 定时器。改为自绘后只改数据与滚动偏移，
/// 不再调用任何会同步重排的 API。
/// </para>
/// </remarks>
internal sealed class EventLogPanel : Panel
{
    /// <summary>保留的最大事件条数，超出后丢弃最早的。防止长时间运行耗尽内存。</summary>
    private const int MaxEntries = 500;

    // 以下尺寸以 96 DPI 为基准，按当前 DPI 换算。
    // 行高由实测文字高度反推：写死 18 设计像素时，144 DPI 下 9pt 正文实测行高已近 24px，
    // 会被裁掉下半截。
    private static readonly int RowHeight =
        Math.Max(TextRenderer.MeasureText("系统 12:00:00", UiTheme.FontBody).Height + UiTheme.Scale(6), UiTheme.Scale(20));

    private static readonly int TimeColumnWidth = UiTheme.Scale(62);
    private static readonly int CategoryColumnWidth = UiTheme.Scale(44);
    private static readonly int LeftPadding = UiTheme.Scale(6);
    private static readonly int ScrollBarWidth = UiTheme.Scale(12);
    private static readonly int SwatchWidth = UiTheme.Scale(3);
    private static readonly int GapPx = UiTheme.Scale(6);
    private static readonly int TextInset = UiTheme.Scale(8);

    private readonly List<Entry> _entries = new();
    private readonly VScrollBar _scrollBar = new();
    private int _scrollOffset;

    public EventLogPanel()
    {
        BackColor = UiTheme.Card;
        DoubleBuffered = true;
        Padding = new Padding(0);

        _scrollBar.Dock = DockStyle.Right;
        _scrollBar.Width = ScrollBarWidth;
        _scrollBar.Visible = false;
        _scrollBar.SmallChange = RowHeight;
        _scrollBar.Scroll += (_, _) =>
        {
            _scrollOffset = _scrollBar.Value;
            Invalidate();
        };
        Controls.Add(_scrollBar);
    }

    /// <summary>当前保留的事件条数，供外部核对（不参与布局）。</summary>
    public int EntryCount => _entries.Count;

    /// <summary>
    /// 追加一条事件。只允许 UI 线程调用——事件流是表现层的一部分，
    /// 不承担跨线程缓冲职责，跨线程一侧应先进命令队列。
    /// </summary>
    public void Append(string category, string message)
    {
        _entries.Add(new Entry(DateTime.Now, category, message));

        while (_entries.Count > MaxEntries)
        {
            _entries.RemoveAt(0);
        }

        // 事件流始终展示最新一条。滚动只在没有新事件时用于查看历史；
        // 下一条事件到达后会重新定位到底部。
        int visibleRows = Math.Max(ClientSize.Height / RowHeight, 1);
        _scrollOffset = CalculateMaxOffset(visibleRows);

        SyncScrollBar(visibleRows);
        Invalidate();
    }

    /// <summary>清空。切换地图或重置仿真时使用。</summary>
    public void Clear()
    {
        _entries.Clear();
        _scrollOffset = 0;
        _scrollBar.Value = 0;
        _scrollBar.Visible = false;
        Invalidate();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);

        int visibleRows = Math.Max(ClientSize.Height / RowHeight, 1);
        _scrollOffset = CalculateMaxOffset(visibleRows);
        SyncScrollBar(visibleRows);
        Invalidate();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);

        int visibleRows = Math.Max(ClientSize.Height / RowHeight, 1);
        int maxOffset = CalculateMaxOffset(visibleRows);
        _scrollOffset = Math.Clamp(_scrollOffset - (e.Delta / 120 * RowHeight * 3), 0, maxOffset);

        SyncScrollBar(visibleRows);
        Invalidate();
    }

    /// <summary>当前内容滚到底部时的像素偏移。行数按完整可见行计算，绘制不会露出半行。</summary>
    private int CalculateMaxOffset(int visibleRows) =>
        Math.Max(_entries.Count - visibleRows, 0) * RowHeight;

    private void SyncScrollBar(int visibleRows)
    {
        int maxOffset = CalculateMaxOffset(visibleRows);
        bool needed = maxOffset > 0;

        if (_scrollBar.Visible != needed)
        {
            _scrollBar.Visible = needed;
        }

        if (!needed)
        {
            return;
        }

        _scrollOffset = Math.Clamp(_scrollOffset, 0, maxOffset);
        _scrollBar.Minimum = 0;
        _scrollBar.LargeChange = Math.Max(RowHeight * visibleRows, RowHeight);

        // WinForms 滚动条实际可到达的最大值会再减去 LargeChange - 1。
        // 把 Maximum 设为「最大偏移 + 页长 - 1」，Value 才能准确落在底部；
        // 若直接把 Maximum 设为最大偏移，底部数值会被二次夹小，画面停在旧内容。
        _scrollBar.Maximum = maxOffset + _scrollBar.LargeChange - 1;
        _scrollBar.Value = Math.Clamp(_scrollOffset, _scrollBar.Minimum, maxOffset);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);

        Graphics g = e.Graphics;
        g.Clear(BackColor);

        if (_entries.Count == 0)
        {
            TextRenderer.DrawText(
                g,
                "暂无事件",
                UiTheme.FontBody,
                new Rectangle(LeftPadding, 0, ClientSize.Width, RowHeight * 2),
                UiTheme.TextMuted,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
            return;
        }

        int firstRow = _scrollOffset / RowHeight;
        int visibleRows = Math.Max(ClientSize.Height / RowHeight, 1);

        for (int i = 0; i < visibleRows; i++)
        {
            int index = firstRow + i;
            if (index >= _entries.Count)
            {
                break;
            }

            Entry entry = _entries[index];
            int y = (index * RowHeight) - _scrollOffset;

            // 交替行底色，让长流水也能顺着看下去而不串行。
            if (index % 2 == 1)
            {
                using var alt = new SolidBrush(Color.FromArgb(247, 249, 252));
                g.FillRectangle(alt, 0, y, ClientSize.Width - (_scrollBar.Visible ? _scrollBar.Width : 0), RowHeight);
            }

            Color categoryColor = ColorFor(entry.Category);

            // 类型色块：比整行染色更克制，也不影响文字可读性。
            using (var swatch = new SolidBrush(categoryColor))
            {
                g.FillRectangle(swatch, LeftPadding, y + GapPx, SwatchWidth, RowHeight - (GapPx * 2));
            }

            TextRenderer.DrawText(
                g,
                entry.Time.ToString("HH:mm:ss"),
                UiTheme.FontMono,
                new Rectangle(LeftPadding + TextInset, y, TimeColumnWidth, RowHeight),
                UiTheme.TextMuted,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter);

            TextRenderer.DrawText(
                g,
                entry.Category,
                UiTheme.FontBody,
                new Rectangle(LeftPadding + TextInset + TimeColumnWidth, y, CategoryColumnWidth, RowHeight),
                categoryColor,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter);

            int messageLeft = LeftPadding + TextInset + TimeColumnWidth + CategoryColumnWidth;
            int messageWidth = Math.Max(ClientSize.Width - messageLeft - (_scrollBar.Visible ? _scrollBar.Width : 0) - GapPx, 10);
            TextRenderer.DrawText(
                g,
                entry.Message,
                UiTheme.FontBody,
                new Rectangle(messageLeft, y, messageWidth, RowHeight),
                UiTheme.TextPrimary,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }
    }

    /// <summary>事件类型对应的颜色，与机器人状态色共用同一套语义。</summary>
    private static Color ColorFor(string category) => category switch
    {
        "故障" => UiTheme.StateFault,
        "警示" => UiTheme.StateWarn,
        "任务" => UiTheme.AccentText,
        "协议" => Color.FromArgb(110, 82, 168),
        "运动" => UiTheme.StateMoving,
        _ => UiTheme.TextMuted,
    };

    private readonly record struct Entry(DateTime Time, string Category, string Message);
}
