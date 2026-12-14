using RobotSim.Core.Persistence;
using RobotSim.WinForms.Controls;

namespace RobotSim.WinForms.Forms;

/// <summary>只读展示本地任务流历史目录中的快照摘要。</summary>
internal sealed class TaskFlowHistoryDialog : Form
{
    private readonly string _directory;
    private readonly ITaskFlowHistoryStore _historyStore;
    private readonly ListView _list = new();
    private readonly TextBox _details = new();
    private readonly Label _pageSummary = new();
    private readonly Label _selectionPath = new();
    private readonly Button _loadDetails = new();
    private readonly Button _previousPage = new();
    private readonly Button _nextPage = new();
    private TaskFlowHistoryPage _page;
    private bool _loading;

    public TaskFlowHistoryDialog(
        string directory,
        TaskFlowHistoryPage page,
        ITaskFlowHistoryStore historyStore)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(historyStore);

        _directory = directory;
        _historyStore = historyStore;
        _page = page;

        Text = "任务流历史";
        AccessibleName = "任务流历史";
        AccessibleDescription =
            $"只读任务流快照历史，当前页 {page.Entries.Count} 条。";
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(UiTheme.Scale(980), UiTheme.Scale(560));
        MinimumSize = new Size(UiTheme.Scale(680), UiTheme.Scale(360));
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = UiTheme.FontBody;
        BackColor = UiTheme.Card;

        _pageSummary.Dock = DockStyle.Fill;
        _pageSummary.TextAlign = ContentAlignment.MiddleLeft;
        _pageSummary.AutoEllipsis = true;
        _pageSummary.ForeColor = UiTheme.TextMuted;
        _pageSummary.Padding =
            new Padding(0, 0, 0, UiTheme.Scale(8));
        _pageSummary.AccessibleName = "任务流历史目录摘要";

        _list.Dock = DockStyle.Fill;
        _list.View = View.Details;
        _list.FullRowSelect = true;
        _list.GridLines = true;
        _list.MultiSelect = false;
        _list.HideSelection = false;
        _list.UseCompatibleStateImageBehavior = false;
        _list.AccessibleName = "任务流历史记录";
        _list.Columns.Add("保存时间", UiTheme.Scale(156));
        _list.Columns.Add("场景", UiTheme.Scale(150));
        _list.Columns.Add("版本", UiTheme.Scale(100));
        _list.Columns.Add("tick", UiTheme.Scale(100));
        _list.Columns.Add("仿真时间", UiTheme.Scale(110));
        _list.Columns.Add("任务数", UiTheme.Scale(82));
        _list.Columns.Add("事件数", UiTheme.Scale(82));
        _list.Columns.Add("文件", UiTheme.Scale(260));
        _selectionPath.Dock = DockStyle.Fill;
        _selectionPath.AutoEllipsis = true;
        _selectionPath.TextAlign = ContentAlignment.MiddleLeft;
        _selectionPath.ForeColor = UiTheme.TextMuted;
        _selectionPath.AccessibleName = "选中任务流历史文件";
        _selectionPath.Text = "未选择记录。";
        _list.SelectedIndexChanged += (_, _) =>
        {
            _selectionPath.Text =
                _list.SelectedItems.Count == 0
                    ? "未选择记录。"
                    : _list.SelectedItems[0].Tag is TaskFlowHistoryEntry selectedEntry
                        ? selectedEntry.Path
                        : "未记录文件路径。";
            UpdateActionState();
        };

        _details.Dock = DockStyle.Fill;
        _details.Multiline = true;
        _details.ReadOnly = true;
        _details.ScrollBars = ScrollBars.Both;
        _details.WordWrap = false;
        _details.BorderStyle = BorderStyle.FixedSingle;
        _details.BackColor = SystemColors.Window;
        _details.ForeColor = SystemColors.WindowText;
        _details.Text = "选择一条记录后点击“查看详情”。";
        _details.AccessibleName = "任务流历史快照详情";

        _loadDetails.Text = "查看详情";
        _loadDetails.AutoSize = true;
        _loadDetails.AccessibleName = "查看选中的任务流快照详情";
        _loadDetails.Click += (_, _) => _ = LoadSelectedDetailsAsync();
        _list.DoubleClick += (_, _) => _ = LoadSelectedDetailsAsync();

        _previousPage.Text = "上一页";
        _previousPage.AutoSize = true;
        _previousPage.AccessibleName = "上一页任务流历史";
        _previousPage.Click += (_, _) =>
            _ = LoadPageAsync(Math.Max(0, _page.Offset - _page.PageSize));

        _nextPage.Text = "下一页";
        _nextPage.AutoSize = true;
        _nextPage.AccessibleName = "下一页任务流历史";
        _nextPage.Click += (_, _) =>
            _ = LoadPageAsync(_page.Offset + _page.PageSize);

        var close = new Button
        {
            Text = "关闭",
            AutoSize = true,
            DialogResult = DialogResult.Cancel,
            Anchor = AnchorStyles.Right,
        };
        var buttonBar = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            AutoSize = true,
            Padding = new Padding(0, UiTheme.Scale(8), 0, 0),
        };
        buttonBar.Controls.Add(_previousPage);
        buttonBar.Controls.Add(_nextPage);
        buttonBar.Controls.Add(close);
        buttonBar.Controls.Add(_loadDetails);

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 5,
            Padding = new Padding(UiTheme.Scale(14)),
        };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, UiTheme.Scale(32)));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, UiTheme.Scale(28)));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(_pageSummary, 0, 0);
        layout.Controls.Add(_list, 0, 1);
        layout.Controls.Add(_details, 0, 2);
        layout.Controls.Add(_selectionPath, 0, 3);
        layout.Controls.Add(buttonBar, 0, 4);
        Controls.Add(layout);

        AcceptButton = close;
        CancelButton = close;
        ActiveControl = _list;
        PopulatePage(page);
    }

    private async Task LoadPageAsync(int offset)
    {
        if (_loading)
        {
            return;
        }

        _loading = true;
        UpdateActionState();
        _pageSummary.Text = "正在读取任务流历史…";
        try
        {
            TaskFlowHistoryPage page =
                await _historyStore.ListPageAsync(
                    _directory,
                    offset,
                    _page.PageSize);
            if (IsDisposed)
            {
                return;
            }

            PopulatePage(page);
        }
        catch (Exception ex)
        {
            if (!IsDisposed)
            {
                string error =
                    $"读取任务流历史分页失败：{ex.GetType().Name}: {ex.Message}";
                PopulatePage(_page);
                _details.Text = error;
            }
        }
        finally
        {
            _loading = false;
            if (!IsDisposed)
            {
                UpdateActionState();
            }
        }
    }

    private void PopulatePage(TaskFlowHistoryPage page)
    {
        _page = page;
        _pageSummary.Text =
            $"目录：{_directory} · 第 {page.Offset + 1} 条起" +
            $" · 本页 {page.Entries.Count} 条";
        _details.Text = "选择一条记录后点击“查看详情”。";
        _list.BeginUpdate();
        try
        {
            _list.Items.Clear();
            foreach (TaskFlowHistoryEntry entry in page.Entries)
            {
                var item = new ListViewItem(
                    FormatSavedAt(entry.SavedAtUtcTicks));
                item.SubItems.Add(entry.ScenarioId);
                item.SubItems.Add(entry.SnapshotVersion.ToString());
                item.SubItems.Add(entry.TickCount.ToString());
                item.SubItems.Add($"{entry.SimulatedSeconds:0.###} s");
                item.SubItems.Add(entry.TaskCount.ToString());
                item.SubItems.Add(entry.EventCount.ToString());
                item.SubItems.Add(Path.GetFileName(entry.Path));
                item.Tag = entry;
                _list.Items.Add(item);
            }
        }
        finally
        {
            _list.EndUpdate();
        }

        if (_list.Items.Count > 0)
        {
            _list.Items[0].Selected = true;
            _list.Items[0].Focused = true;
            _list.EnsureVisible(0);
            _selectionPath.Text = page.Entries[0].Path;
        }
        else
        {
            _selectionPath.Text = "当前页没有任务流快照。";
        }

        UpdateActionState();
    }

    private void UpdateActionState()
    {
        bool hasSelection =
            _list.SelectedItems.Count > 0
            && _list.SelectedItems[0].Tag
                is TaskFlowHistoryEntry;
        _loadDetails.Enabled = !_loading && hasSelection;
        _previousPage.Enabled = !_loading && _page.Offset > 0;
        _nextPage.Enabled = !_loading && _page.HasMore;
    }

    private async Task LoadSelectedDetailsAsync()
    {
        if (_loading
            || _list.SelectedItems.Count == 0
            || _list.SelectedItems[0].Tag
                is not TaskFlowHistoryEntry entry)
        {
            return;
        }

        _loading = true;
        UpdateActionState();
        _details.Text = "正在读取任务流快照…";
        try
        {
            TaskFlowSnapshot snapshot =
                await _historyStore.ReadVersionAsync(
                    _directory,
                    entry.SnapshotVersion,
                    entry.ScenarioId);
            if (IsDisposed)
            {
                return;
            }

            _details.Text =
                TaskFlowSnapshotInspectionFormatter.Format(snapshot);
            _details.SelectionStart = 0;
            _details.SelectionLength = 0;
        }
        catch (Exception ex)
        {
            if (!IsDisposed)
            {
                _details.Text =
                    $"读取任务流快照失败：{ex.GetType().Name}: {ex.Message}";
            }
        }
        finally
        {
            _loading = false;
            if (!IsDisposed)
            {
                UpdateActionState();
            }
        }
    }

    private static string FormatSavedAt(long utcTicks)
    {
        if (utcTicks < DateTime.MinValue.Ticks
            || utcTicks > DateTime.MaxValue.Ticks)
        {
            return "未知";
        }

        return new DateTimeOffset(utcTicks, TimeSpan.Zero)
            .ToLocalTime()
            .ToString("yyyy-MM-dd HH:mm:ss");
    }
}

