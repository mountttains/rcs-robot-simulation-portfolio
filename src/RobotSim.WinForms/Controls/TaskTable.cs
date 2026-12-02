namespace RobotSim.WinForms.Controls;

/// <summary>
/// 带表头的任务表。回答「有哪些任务、各自到哪一步了」。
/// </summary>
/// <remarks>
/// <para>
/// 行用真 <see cref="Label"/> 而不是整块自绘：任务编号与状态要进 UI Automation 树，
/// <c>tools/</c> 下的窗口级脚本正是按「T0001 · 状态 · …」的文本形态读取任务行的。
/// 表头也做成 Label，脚本可以据此确认「表确实存在」。
/// </para>
/// <para>
/// **不每帧重建行控件**：重建会让鼠标按下与抬起之间控件被换掉，点击选中时灵时不灵。
/// 任务表只增不减（终态也保留），因此复用不会无限增长。
/// </para>
/// </remarks>
internal sealed class TaskTable : Panel
{
    /// <summary>各列宽度比例（占可用宽度的百分比权重）。</summary>
    private static readonly (string Title, int Weight)[] Columns =
    {
        ("任务号", 14),
        ("状态", 14),
        ("起点", 12),
        ("终点", 12),
        ("车辆", 12),
        ("耗时", 12),
        ("周期", 12),
    };

    private const int HeaderHeightDesign = 30;
    private const int RowHeightDesign = 30;
    private const int ScrollBarWidthDesign = 14;

    private readonly Panel _header;
    private readonly Panel _rows;
    private readonly VScrollBar _scrollBar;
    private readonly int _rowHeight;
    private readonly Dictionary<string, Label[]> _rowLabels = new(StringComparer.Ordinal);
    private readonly List<string> _order = new();

    private string? _selectedTaskId;
    private Label? _emptyHint;

    public TaskTable()
    {
        _rowHeight = UiTheme.Scale(RowHeightDesign);

        BackColor = UiTheme.Card;
        DoubleBuffered = true;

        _header = new Panel
        {
            Dock = DockStyle.Top,
            Height = UiTheme.Scale(HeaderHeightDesign),
            BackColor = UiTheme.Card,
        };
        _header.Paint += DrawHeader;

        _scrollBar = new VScrollBar
        {
            Dock = DockStyle.Right,
            Width = UiTheme.Scale(ScrollBarWidthDesign),
            Visible = false,
            SmallChange = _rowHeight,
        };
        _scrollBar.Scroll += (_, _) => LayoutRows();

        _rows = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = UiTheme.Card,
        };

        Controls.Add(_rows);
        Controls.Add(_header);
        Controls.Add(_scrollBar);
    }

    /// <summary>当前选中的任务编号。未选中为 null。</summary>
    public string? SelectedTaskId => _selectedTaskId;

    /// <summary>用户点击某一行时触发，参数是任务编号。</summary>
    public event EventHandler<string>? TaskSelected;

    /// <summary>
    /// 用最新任务列表刷新表格。
    /// </summary>
    /// <param name="tasks">任务视图，按创建顺序。</param>
    /// <param name="elapsedOf">
    /// 取「任务已耗时秒数」的委托。未完成任务由界面按当前仿真时间推算，
    /// 已完成任务直接用任务自带的周期。解耦成一个委托是为了让本控件不认识 Core 类型。
    /// </param>
    public void UpdateTasks(
        IReadOnlyList<TaskRowModel> tasks,
        Func<TaskRowModel, string> elapsedOf,
        string emptyText = "暂无任务 · 可派发下一单或开启自动补单")
    {
        ArgumentNullException.ThrowIfNull(tasks);
        ArgumentNullException.ThrowIfNull(elapsedOf);

        if (_selectedTaskId is { } selected && !tasks.Any(t => t.TaskId == selected))
        {
            _selectedTaskId = null;
        }

        _order.Clear();
        foreach (TaskRowModel task in tasks)
        {
            _order.Add(task.TaskId);
        }

        // 行控件只补齐/回收，不重建。
        foreach (string stale in _rowLabels.Keys.Where(id => !_order.Contains(id, StringComparer.Ordinal)).ToArray())
        {
            foreach (Label label in _rowLabels[stale])
            {
                label.Dispose();
            }

            _rowLabels.Remove(stale);
        }

        for (int i = 0; i < tasks.Count; i++)
        {
            TaskRowModel task = tasks[i];
            if (!_rowLabels.TryGetValue(task.TaskId, out Label[]? cells))
            {
                cells = CreateRow(task.TaskId);
                _rowLabels[task.TaskId] = cells;
            }

            string[] texts =
            [
                task.TaskId,
                task.StateText,
                task.PickupStationId,
                task.DropStationId,
                task.RobotId ?? "—",
                elapsedOf(task),
                task.CycleText,
            ];

            for (int c = 0; c < cells.Length; c++)
            {
                if (cells[c].Text != texts[c])
                {
                    cells[c].Text = texts[c];
                }

                cells[c].ForeColor = c == 1 ? task.StateColor : UiTheme.TextPrimary;
            }

            // 可见表格按列展示；首列额外提供一个完整行摘要的无障碍名称，
            // 保留窗口级脚本原先按「T0001 · 状态 · 路线 · 车辆」读取的契约。
            cells[0].AccessibleName =
                $"{task.TaskId} · {task.StateText} · {task.PickupStationId}→{task.DropStationId} · " +
                $"{task.RobotId ?? "—"}";

            bool isSelected = string.Equals(task.TaskId, _selectedTaskId, StringComparison.Ordinal);
            Color background = isSelected ? UiTheme.SelectedRow : UiTheme.Card;
            foreach (Label label in cells)
            {
                if (label.BackColor != background)
                {
                    label.BackColor = background;
                }
            }
        }

        SyncEmptyHint(tasks.Count == 0, emptyText);
        LayoutRows();
    }

    private void SyncEmptyHint(bool visible, string text)
    {
        if (!visible)
        {
            if (_emptyHint is not null)
            {
                _rows.Controls.Remove(_emptyHint);
                _emptyHint.Dispose();
                _emptyHint = null;
            }

            return;
        }

        if (_emptyHint is null)
        {
            _emptyHint = new Label
            {
                Text = "暂无任务 · 可派发下一单或开启自动补单",
                AutoSize = false,
                Font = UiTheme.FontBody,
                ForeColor = UiTheme.TextMuted,
                BackColor = UiTheme.Card,
                TextAlign = ContentAlignment.MiddleLeft,
                Left = 0,
                Top = 0,
                Height = _rowHeight,
            };
            _rows.Controls.Add(_emptyHint);
        }

        _emptyHint.Text = text;
        _emptyHint.Width = Math.Max(_rows.ClientSize.Width - UiTheme.Scale(4), 20);
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);

        if (_emptyHint is not null)
        {
            _emptyHint.Width = Math.Max(_rows.ClientSize.Width - UiTheme.Scale(4), 20);
        }

        LayoutRows();
        _header.Invalidate();
    }

    private void LayoutRows()
    {
        int available = Math.Max(_rows.ClientSize.Width - UiTheme.Scale(4), 40);
        int[] widths = ComputeColumnWidths(available);

        int totalHeight = _order.Count * _rowHeight;
        bool needScroll = totalHeight > _rows.ClientSize.Height;

        if (_scrollBar.Visible != needScroll)
        {
            _scrollBar.Visible = needScroll;
        }

        int offset = needScroll ? _scrollBar.Value : 0;

        if (needScroll)
        {
            _scrollBar.Minimum = 0;
            _scrollBar.Maximum = Math.Max(totalHeight - _rows.ClientSize.Height + _rowHeight, 0);
            _scrollBar.LargeChange = Math.Max(_rowHeight, _rows.ClientSize.Height);
        }

        int top = -offset;
        foreach (string taskId in _order)
        {
            if (!_rowLabels.TryGetValue(taskId, out Label[]? cells))
            {
                continue;
            }

            // 滚动到可视区外的行直接隐藏，避免 WinForms 为屏外 Label 做布局。
            bool visible = top + _rowHeight > 0 && top < _rows.ClientSize.Height;

            int left = UiTheme.Scale(14);
            for (int c = 0; c < cells.Length; c++)
            {
                Label cell = cells[c];
                cell.Visible = visible;

                if (cell.Left != left)
                {
                    cell.Left = left;
                }

                if (cell.Top != top)
                {
                    cell.Top = top;
                }

                if (cell.Width != widths[c])
                {
                    cell.Width = widths[c];
                }

                left += widths[c];
            }

            top += _rowHeight;
        }

        if (_emptyHint is not null)
        {
            _emptyHint.Top = 0;
        }
    }

    private int[] ComputeColumnWidths(int available)
    {
        int padding = UiTheme.Scale(28);
        int usable = Math.Max(available - padding, 100);
        int totalWeight = Columns.Sum(c => c.Weight);

        var widths = new int[Columns.Length];
        for (int i = 0; i < Columns.Length; i++)
        {
            widths[i] = Math.Max((usable * Columns[i].Weight) / totalWeight, 20);
        }

        return widths;
    }

    private Label[] CreateRow(string taskId)
    {
        var cells = new Label[Columns.Length];
        for (int i = 0; i < Columns.Length; i++)
        {
            var label = new Label
            {
                AutoSize = false,
                Font = i == 0 ? UiTheme.FontMono : UiTheme.FontBody,
                ForeColor = UiTheme.TextPrimary,
                BackColor = UiTheme.Card,
                TextAlign = ContentAlignment.MiddleLeft,
                Height = _rowHeight,
                Left = 0,
                Top = 0,
                Cursor = Cursors.Hand,
                Tag = taskId,
            };

            label.Click += (_, _) => Select(taskId);
            _rows.Controls.Add(label);
            cells[i] = label;
        }

        return cells;
    }

    private void Select(string taskId)
    {
        if (string.Equals(_selectedTaskId, taskId, StringComparison.Ordinal))
        {
            return;
        }

        _selectedTaskId = taskId;

        foreach ((string id, Label[] cells) in _rowLabels)
        {
            bool selected = string.Equals(id, taskId, StringComparison.Ordinal);
            Color background = selected ? UiTheme.SelectedRow : UiTheme.Card;
            foreach (Label cell in cells)
            {
                cell.BackColor = background;
            }
        }

        TaskSelected?.Invoke(this, taskId);
    }

    private void DrawHeader(object? sender, PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.Clear(UiTheme.Card);
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

        int available = Math.Max(_header.ClientSize.Width - UiTheme.Scale(4), 40);
        int[] widths = ComputeColumnWidths(available);

        int left = UiTheme.Scale(14);
        for (int i = 0; i < Columns.Length; i++)
        {
            TextRenderer.DrawText(
                g,
                Columns[i].Title,
                UiTheme.FontSmall,
                new Rectangle(left, 0, widths[i], _header.Height),
                UiTheme.TextMuted,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter);

            left += widths[i];
        }

        using var border = new Pen(UiTheme.CardBorder);
        g.DrawLine(border, 0, _header.Height - 1, _header.ClientSize.Width, _header.Height - 1);
    }
}

/// <summary>
/// 任务表一行所需的展示数据。本控件不认识 Core 的任务类型，由调用方投影。
/// </summary>
/// <param name="TaskId">任务编号。</param>
/// <param name="StateText">状态中文名。</param>
/// <param name="PickupStationId">上货站编号。</param>
/// <param name="DropStationId">卸货格口编号。</param>
/// <param name="RobotId">执行车辆编号，未分配为 null。</param>
/// <param name="ElapsedSeconds">已耗时（秒）。未完成为从创建到当前的时长，已完成为周期时长。</param>
/// <param name="CycleSeconds">完成周期（秒），未完成为 null。</param>
/// <param name="StateColor">状态对应的颜色。</param>
/// <param name="IsTerminal">是否已进入终态。</param>
public readonly record struct TaskRowModel(
    string TaskId,
    string StateText,
    string PickupStationId,
    string DropStationId,
    string? RobotId,
    double ElapsedSeconds,
    double? CycleSeconds,
    Color StateColor,
    bool IsTerminal)
{
    /// <summary>周期列文本。未完成显示进行中的已耗时，完成显示周期。</summary>
    public string CycleText => CycleSeconds is { } cycle ? $"{cycle:0.0} s" : "—";
}
