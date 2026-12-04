using RobotSim.Core.Tasks;
using RobotSim.WinForms.Simulation;

namespace RobotSim.WinForms.Controls;

/// <summary>
/// 任务列表。回答「有哪些业务对象在跑」，并承担取消任务的选中。
/// </summary>
/// <remarks>
/// <para>
/// 行用真 <see cref="Label"/> 而不是自绘：文本进 UI Automation 树，
/// 验收脚本能读到「任务编号 · 状态」而不必按像素猜行位置。事件流之所以只能靠像素判据，
/// 正是因为它是自绘控件。
/// </para>
/// <para>
/// 行控件按任务编号复用而不是每帧重建：重建会让鼠标按下与抬起之间控件被换掉，
/// 点击选中时灵时不灵。任务表只增不减（终态也保留），因此复用不会无限增长。
/// </para>
/// </remarks>
internal sealed class TaskListView : Panel
{
    private const int RowHeightDesign = 24;
    private const int InsetDesign = 2;

    private readonly int _rowHeight;
    private readonly Dictionary<string, Label> _rows = new(StringComparer.Ordinal);
    private string? _selectedTaskId;

    public TaskListView()
    {
        _rowHeight = UiTheme.Scale(RowHeightDesign);
        BackColor = UiTheme.Card;
        AutoScroll = true;
    }

    /// <summary>当前选中的任务编号。未选中为 null。</summary>
    [System.ComponentModel.DesignerSerializationVisibility(
        System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string? SelectedTaskId => _selectedTaskId;

    /// <summary>用户点击某一行时触发，参数是任务编号。</summary>
    public event EventHandler<string>? TaskSelected;

    /// <summary>按最新投影刷新行文本与选中态。只允许 UI 线程调用。</summary>
    public void UpdateTasks(IReadOnlyList<TaskView> tasks)
    {
        ArgumentNullException.ThrowIfNull(tasks);

        // 选中项指向的任务若已不存在（换场地才会发生），清掉选中避免列表永远高亮一行幽灵。
        if (_selectedTaskId is { } selected)
        {
            bool exists = false;
            foreach (TaskView task in tasks)
            {
                if (string.Equals(task.TaskId, selected, StringComparison.Ordinal))
                {
                    exists = true;
                    break;
                }
            }

            if (!exists)
            {
                _selectedTaskId = null;
            }
        }

        for (int i = 0; i < tasks.Count; i++)
        {
            TaskView task = tasks[i];

            if (!_rows.TryGetValue(task.TaskId, out Label? row))
            {
                row = CreateRow(task.TaskId);
                _rows[task.TaskId] = row;
                Controls.Add(row);
            }

            string robot = task.AssignedRobotId ?? "—";
            string text = $"{task.TaskId} · {TaskStateText.Describe(task.State)} · " +
                          $"{task.PickupStationId}→{task.DropStationId} · {robot}";

            if (row.Text != text)
            {
                row.Text = text;
            }

            row.ForeColor = StateColor(task.State);

            int top = i * _rowHeight;
            if (row.Top != top)
            {
                row.Top = top;
            }

            bool isSelected = string.Equals(task.TaskId, _selectedTaskId, StringComparison.Ordinal);
            Color background = isSelected ? UiTheme.SelectedRow : UiTheme.Card;
            if (row.BackColor != background)
            {
                row.BackColor = background;
            }
        }

        SyncRowWidths();
    }

    /// <summary>列表为空时的提示。用真标签而不是自绘，脚本可据此判断「一条任务都没有」。</summary>
    private Label? _emptyHint;

    /// <summary>刷新空列表提示。</summary>
    public void SetEmptyHintVisible(bool visible)
    {
        if (visible && _emptyHint is null)
        {
            _emptyHint = new Label
            {
                Text = "暂无任务",
                AutoSize = false,
                Font = UiTheme.FontBody,
                ForeColor = UiTheme.TextMuted,
                BackColor = UiTheme.Card,
                TextAlign = ContentAlignment.MiddleLeft,
                Padding = new Padding(UiTheme.Scale(4), 0, 0, 0),
                Left = 0,
                Top = 0,
                Width = Math.Max(ClientSize.Width - UiTheme.Scale(InsetDesign), 10),
                Height = _rowHeight,
            };
            Controls.Add(_emptyHint);
            _emptyHint.BringToFront();
        }
        else if (!visible && _emptyHint is not null)
        {
            Controls.Remove(_emptyHint);
            _emptyHint.Dispose();
            _emptyHint = null;
        }
    }

    private Label CreateRow(string taskId)
    {
        var row = new Label
        {
            AutoSize = false,
            Font = UiTheme.FontBody,
            ForeColor = UiTheme.TextPrimary,
            BackColor = UiTheme.Card,
            TextAlign = ContentAlignment.MiddleLeft,
            Cursor = Cursors.Hand,
            Padding = new Padding(UiTheme.Scale(4), 0, 0, 0),
            Left = 0,
            Height = _rowHeight,
            Tag = taskId,
        };

        row.Click += (_, _) => Select(taskId);
        return row;
    }

    private void Select(string taskId)
    {
        if (string.Equals(_selectedTaskId, taskId, StringComparison.Ordinal))
        {
            return;
        }

        _selectedTaskId = taskId;
        TaskSelected?.Invoke(this, taskId);
    }

    private void SyncRowWidths()
    {
        int width = Math.Max(ClientSize.Width - UiTheme.Scale(InsetDesign), 10);

        foreach (Label row in _rows.Values)
        {
            if (row.Width != width)
            {
                row.Width = width;
            }
        }
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        SyncRowWidths();
    }

    private static Color StateColor(TaskState state) => state switch
    {
        TaskState.Created => UiTheme.TextMuted,
        TaskState.Assigned or TaskState.ToPickup or TaskState.ToDrop => UiTheme.StateMoving,
        TaskState.Picking or TaskState.Dropping => UiTheme.Accent,
        TaskState.Returning => UiTheme.StateWarn,
        TaskState.AwaitingReassignment => UiTheme.StateWarn,
        TaskState.Completed => UiTheme.StateIdle,
        TaskState.Failed => UiTheme.StateFault,
        TaskState.Cancelled => UiTheme.TextMuted,
        _ => UiTheme.TextPrimary,
    };
}
