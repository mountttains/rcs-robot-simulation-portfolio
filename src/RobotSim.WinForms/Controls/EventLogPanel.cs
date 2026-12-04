using System.Diagnostics;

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
    private const int MaxCategoryLength = 32;
    private const int MaxMessageLength = 4_096;
    private static readonly TimeSpan DuplicateCoalesceWindow =
        TimeSpan.FromSeconds(2);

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

    private readonly Entry[] _entries = new Entry[MaxEntries];
    private readonly VScrollBar _scrollBar = new();
    private readonly ToolTip _toolTip = new()
    {
        AutoPopDelay = 30_000,
        ReshowDelay = 250,
        ShowAlways = true,
    };
    private long _droppedEntryCount;
    private long _appendedEntryCount;
    private long _lastAppendTimestamp;
    private int _headIndex;
    private int _entryCount;
    private bool _followTail = true;
    private int _scrollOffset;
    private int _toolTipLogicalIndex = -1;

    public EventLogPanel()
    {
        BackColor = LogBackgroundColor;
        DoubleBuffered = true;
        Padding = new Padding(0);

        _scrollBar.Dock = DockStyle.Right;
        _scrollBar.Width = ScrollBarWidth;
        _scrollBar.Visible = false;
        _scrollBar.SmallChange = RowHeight;
        _scrollBar.AccessibleName = "事件流滚动";
        _scrollBar.Scroll += (_, _) =>
        {
            _scrollOffset = _scrollBar.Value;
            int visibleRows = Math.Max(ClientSize.Height / RowHeight, 1);
            _followTail =
                _scrollOffset >= CalculateMaxOffset(visibleRows);
            UpdateAccessibleName(refreshDescription: false);
            ResetToolTip();
            Invalidate();
        };
        Controls.Add(_scrollBar);
        AccessibleName = "事件流，暂无事件";
        SystemColorsChanged += (_, _) =>
        {
            BackColor = LogBackgroundColor;
            _toolTip.SetToolTip(this, string.Empty);
            _toolTipLogicalIndex = -1;
            Invalidate();
        };
    }

    /// <summary>当前保留的事件条数，供外部核对（不参与布局）。</summary>
    public int EntryCount => _entryCount;

    /// <summary>因容量上限被淘汰的事件总数。</summary>
    public long DroppedEntryCount => _droppedEntryCount;

    /// <summary>当前场景生命周期累计追加的事件数。</summary>
    public long AppendedEntryCount => _appendedEntryCount;

    /// <summary>保留容量。</summary>
    public int Capacity => MaxEntries;

    /// <summary>
    /// 追加一条事件。只允许 UI 线程调用——事件流是表现层的一部分，
    /// 不承担跨线程缓冲职责，跨线程一侧应先进命令队列。
    /// </summary>
    public void Append(string category, string message)
    {
        string normalizedCategory = NormalizeCategory(category);
        string normalizedMessage = NormalizeMessage(message);
        DateTime now = DateTime.Now;
        long monotonicNow = Stopwatch.GetTimestamp();
        Entry entry = new(
            now,
            normalizedCategory,
            normalizedMessage,
            RepeatCount: 1);
        if (_appendedEntryCount < long.MaxValue)
        {
            _appendedEntryCount++;
        }

        if (_entryCount > 0)
        {
            int lastIndex = (_headIndex + _entryCount - 1) % MaxEntries;
            Entry last = _entries[lastIndex];
            if (string.Equals(
                    last.Category,
                    entry.Category,
                    StringComparison.Ordinal)
                && string.Equals(
                    last.Message,
                    entry.Message,
                    StringComparison.Ordinal)
                && _lastAppendTimestamp != 0
                && Stopwatch.GetElapsedTime(
                    _lastAppendTimestamp,
                    monotonicNow) <= DuplicateCoalesceWindow)
            {
                _entries[lastIndex] = last with
                {
                    Time = now,
                    RepeatCount = last.RepeatCount == int.MaxValue
                        ? int.MaxValue
                        : last.RepeatCount + 1,
                };
                _lastAppendTimestamp = monotonicNow;
                RefreshAfterAppend(shiftedHistory: false);
                return;
            }
        }

        bool shiftedHistory = false;
        if (_entryCount < MaxEntries)
        {
            int tailIndex = (_headIndex + _entryCount) % MaxEntries;
            _entries[tailIndex] = entry;
            _entryCount++;
        }
        else
        {
            _entries[_headIndex] = entry;
            _headIndex = (_headIndex + 1) % MaxEntries;
            shiftedHistory = true;
            if (_droppedEntryCount < long.MaxValue)
            {
                _droppedEntryCount++;
            }
        }

        _lastAppendTimestamp = monotonicNow;
        RefreshAfterAppend(shiftedHistory);
    }

    private void RefreshAfterAppend(bool shiftedHistory)
    {
        int visibleRows = Math.Max(ClientSize.Height / RowHeight, 1);
        int maxOffset = CalculateMaxOffset(visibleRows);
        _scrollOffset = _followTail
            ? maxOffset
            : Math.Min(
                Math.Max(
                    _scrollOffset - (shiftedHistory ? RowHeight : 0),
                    0),
                maxOffset);

        SyncScrollBar(visibleRows);
        UpdateAccessibleName();
        _toolTip.SetToolTip(this, string.Empty);
        _toolTipLogicalIndex = -1;
        Invalidate();
    }

    /// <summary>为新场景重置事件流及容量计数。</summary>
    public void ResetForNewScene()
    {
        Array.Clear(_entries, 0, _entries.Length);
        _headIndex = 0;
        _entryCount = 0;
        _followTail = true;
        _scrollOffset = 0;
        _scrollBar.Value = 0;
        _scrollBar.Visible = false;
        _droppedEntryCount = 0;
        _appendedEntryCount = 0;
        _lastAppendTimestamp = 0;
        _toolTip.SetToolTip(this, string.Empty);
        _toolTipLogicalIndex = -1;
        UpdateAccessibleName();
        Invalidate();
    }

    /// <summary>清空屏幕上的运行记录，保留本场景累计追加与淘汰计数。</summary>
    public void ClearEntries()
    {
        Array.Clear(_entries, 0, _entries.Length);
        _headIndex = 0;
        _entryCount = 0;
        _followTail = true;
        _scrollOffset = 0;
        _scrollBar.Value = 0;
        _scrollBar.Visible = false;
        _lastAppendTimestamp = 0;
        _toolTip.SetToolTip(this, string.Empty);
        _toolTipLogicalIndex = -1;
        UpdateAccessibleName();
        Invalidate();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);

        int visibleRows = Math.Max(ClientSize.Height / RowHeight, 1);
        int maxOffset = CalculateMaxOffset(visibleRows);
        _scrollOffset = _followTail
            ? maxOffset
            : Math.Clamp(_scrollOffset, 0, maxOffset);
        SyncScrollBar(visibleRows);
        ResetToolTip();
        Invalidate();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);

        int visibleRows = Math.Max(ClientSize.Height / RowHeight, 1);
        int maxOffset = CalculateMaxOffset(visibleRows);
        _scrollOffset = Math.Clamp(_scrollOffset - (e.Delta / 120 * RowHeight * 3), 0, maxOffset);
        _followTail = _scrollOffset >= maxOffset;

        SyncScrollBar(visibleRows);
        UpdateAccessibleName(refreshDescription: false);
        ResetToolTip();
        Invalidate();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);

        int visibleRows = Math.Max(ClientSize.Height / RowHeight, 1);
        int firstRow = _scrollOffset / RowHeight;
        int logicalIndex = e.Y >= 0 && e.Y < visibleRows * RowHeight
            ? firstRow + (e.Y / RowHeight)
            : -1;
        if (logicalIndex >= _entryCount)
        {
            logicalIndex = -1;
        }

        if (logicalIndex == _toolTipLogicalIndex)
        {
            return;
        }

        _toolTipLogicalIndex = logicalIndex;
        if (logicalIndex < 0)
        {
            _toolTip.SetToolTip(this, string.Empty);
            return;
        }

        Entry entry = GetEntry(logicalIndex);
        string message = entry.RepeatCount > 1
            ? $"{entry.Message}  ×{entry.RepeatCount}"
            : entry.Message;
        _toolTip.SetToolTip(
            this,
            $"{entry.Time:HH:mm:ss} [{entry.Category}] {message}");
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _toolTip.Dispose();
        }

        base.Dispose(disposing);
    }

    /// <summary>当前内容滚到底部时的像素偏移。行数按完整可见行计算，绘制不会露出半行。</summary>
    private int CalculateMaxOffset(int visibleRows) =>
        Math.Max(_entryCount - visibleRows, 0) * RowHeight;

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
            _scrollBar.AccessibleDescription = "全部事件已在当前视图中显示";
            return;
        }

        _scrollOffset = Math.Clamp(_scrollOffset, 0, maxOffset);
        _scrollBar.AccessibleDescription =
            $"共 {_entryCount} 条事件，每页约 {visibleRows} 行";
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

        if (_entryCount == 0)
        {
            TextRenderer.DrawText(
                g,
                "暂无事件",
                UiTheme.FontBody,
                new Rectangle(LeftPadding, 0, ClientSize.Width, RowHeight * 2),
                MutedTextColor,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
            return;
        }

        int firstRow = _scrollOffset / RowHeight;
        int visibleRows = Math.Max(ClientSize.Height / RowHeight, 1);
        int timeColumnWidth = Math.Max(
            TimeColumnWidth,
            TextRenderer.MeasureText("00:00:00", UiTheme.FontMono).Width +
                GapPx);
        int categoryColumnWidth = Math.Max(
            CategoryColumnWidth,
            TextRenderer.MeasureText("故障", UiTheme.FontBody).Width +
                GapPx);
        int contentWidth =
            ClientSize.Width - (_scrollBar.Visible ? _scrollBar.Width : 0);
        int minimumMessageWidth = UiTheme.Scale(80);
        bool showCategoryColumn =
            contentWidth -
                (LeftPadding + TextInset + timeColumnWidth + categoryColumnWidth) >=
            minimumMessageWidth;

        for (int i = 0; i < visibleRows; i++)
        {
            int index = firstRow + i;
            if (index >= _entryCount)
            {
                break;
            }

            Entry entry = GetEntry(index);
            int y = (index * RowHeight) - _scrollOffset;

            // 交替行底色，让长流水也能顺着看下去而不串行。
            if (!SystemInformation.HighContrast && index % 2 == 1)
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
                new Rectangle(
                    LeftPadding + TextInset,
                    y,
                    timeColumnWidth,
                    RowHeight),
                MutedTextColor,
                TextFormatFlags.Left |
                TextFormatFlags.VerticalCenter |
                TextFormatFlags.EndEllipsis);

            if (showCategoryColumn)
            {
                TextRenderer.DrawText(
                    g,
                    entry.Category,
                    UiTheme.FontBody,
                    new Rectangle(
                        LeftPadding + TextInset + timeColumnWidth,
                        y,
                        categoryColumnWidth,
                        RowHeight),
                    categoryColor,
                    TextFormatFlags.Left |
                    TextFormatFlags.VerticalCenter |
                    TextFormatFlags.EndEllipsis);
            }

            int messageLeft = LeftPadding + TextInset + timeColumnWidth +
                (showCategoryColumn ? categoryColumnWidth : 0);
            int messageWidth = Math.Max(
                contentWidth - messageLeft - GapPx,
                10);
            string message = entry.RepeatCount > 1
                ? $"{entry.Message}  ×{entry.RepeatCount}"
                : entry.Message;
            string displayedMessage = showCategoryColumn
                ? message
                : $"[{entry.Category}] {message}";
            TextRenderer.DrawText(
                g,
                displayedMessage,
                UiTheme.FontBody,
                new Rectangle(messageLeft, y, messageWidth, RowHeight),
                PrimaryTextColor,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }
    }

    /// <summary>事件类型对应的颜色，与机器人状态色共用同一套语义。</summary>
    private static Color ColorFor(string category) =>
        SystemInformation.HighContrast
            ? SystemColors.WindowText
            : category switch
            {
                "故障" => UiTheme.StateFault,
                "警示" => UiTheme.StateWarn,
                "任务" => UiTheme.AccentText,
                "协议" => Color.FromArgb(110, 82, 168),
                "运动" => UiTheme.StateMoving,
                _ => UiTheme.TextMuted,
            };

    private static Color LogBackgroundColor =>
        SystemInformation.HighContrast ? SystemColors.Window : UiTheme.Card;

    private static Color PrimaryTextColor =>
        SystemInformation.HighContrast
            ? SystemColors.WindowText
            : UiTheme.TextPrimary;

    private static Color MutedTextColor =>
        SystemInformation.HighContrast
            ? SystemColors.WindowText
            : UiTheme.TextMuted;

    private void UpdateAccessibleName(bool refreshDescription = true)
    {
        string position = _followTail ? "跟随最新" : "查看历史";
        AccessibleName = _droppedEntryCount > 0
            ? $"事件流，当前 {_entryCount} 条，已淘汰 {_droppedEntryCount} 条，{position}"
            : $"事件流，当前 {_entryCount} 条，{position}";
        if (refreshDescription)
        {
            AccessibleDescription = BuildAccessibleDescription();
        }
    }

    private string BuildAccessibleDescription()
    {
        const int maxLength = 2_048;
        const int maxEntries = 6;
        if (_entryCount == 0)
        {
            return "事件流为空";
        }

        var recent = new List<string>();
        int remaining = maxLength - "最近事件：".Length;
        int first = Math.Max(_entryCount - maxEntries, 0);
        for (int index = _entryCount - 1; index >= first; index--)
        {
            Entry entry = GetEntry(index);
            string message = entry.RepeatCount > 1
                ? $"{entry.Message} ×{entry.RepeatCount}"
                : entry.Message;
            string rendered =
                $"{entry.Time:HH:mm:ss} [{entry.Category}] {message}";
            if (rendered.Length > remaining)
            {
                recent.Insert(
                    0,
                    remaining > 1
                        ? $"{rendered[..(remaining - 1)]}…"
                        : "…");
                break;
            }

            recent.Insert(0, rendered);
            remaining -= rendered.Length + 1;
            if (remaining <= 0)
            {
                break;
            }
        }

        return $"最近事件：{string.Join("；", recent)}";
    }

    private Entry GetEntry(int logicalIndex) =>
        _entries[(_headIndex + logicalIndex) % MaxEntries];

    private void ResetToolTip()
    {
        _toolTip.SetToolTip(this, string.Empty);
        _toolTipLogicalIndex = -1;
    }

    private static string NormalizeCategory(string? category)
    {
        string normalized = NormalizeSingleLine(
            category,
            MaxCategoryLength,
            appendEllipsis: false);
        return normalized.Length == 0 ? "系统" : normalized;
    }

    private static string NormalizeMessage(string? message)
    {
        string normalized = NormalizeSingleLine(
            message,
            MaxMessageLength,
            appendEllipsis: true);
        return normalized.Length == 0 ? "空事件消息" : normalized;
    }

    private static string NormalizeSingleLine(
        string? value,
        int maxLength,
        bool appendEllipsis)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        int contentLimit = appendEllipsis && value.Length > maxLength
            ? maxLength - 1
            : maxLength;
        var builder = new System.Text.StringBuilder(
            Math.Min(value.Length, maxLength));
        bool truncated = false;
        foreach (char character in value)
        {
            if (builder.Length == contentLimit)
            {
                truncated = true;
                break;
            }

            builder.Append(char.IsControl(character) ? ' ' : character);
        }

        string normalized = builder.ToString().Trim();
        return truncated && appendEllipsis
            ? $"{normalized}…"
            : normalized;
    }

    private readonly record struct Entry(
        DateTime Time,
        string Category,
        string Message,
        int RepeatCount);
}
