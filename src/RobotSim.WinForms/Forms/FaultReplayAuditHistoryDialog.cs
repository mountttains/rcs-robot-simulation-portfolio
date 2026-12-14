using RobotSim.Core.Persistence;
using RobotSim.WinForms.Controls;

namespace RobotSim.WinForms.Forms;

/// <summary>分页浏览、严格回读并检查本地故障重放审计。</summary>
internal sealed class FaultReplayAuditHistoryDialog : Form
{
    private readonly string _directory;
    private readonly ISimulationFaultReplayAuditStore _store;
    private readonly ListView _list = new();
    private readonly Label _pageSummary = new();
    private readonly Label _selectionPath = new();
    private readonly Button _openAudit = new();
    private readonly Button _previousPage = new();
    private readonly Button _nextPage = new();
    private SimulationFaultReplayAuditHistoryPage _page;
    private bool _loading;

    public FaultReplayAuditHistoryDialog(
        string directory,
        SimulationFaultReplayAuditHistoryPage page,
        ISimulationFaultReplayAuditStore store)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(store);
        _directory = directory;
        _page = page;
        _store = store;

        Text = "故障重放审计历史";
        AccessibleName = "故障重放审计历史";
        AccessibleDescription =
            $"只读故障重放审计，当前页 {page.Entries.Count} 条。";
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(UiTheme.Scale(1180), UiTheme.Scale(600));
        MinimumSize = new Size(UiTheme.Scale(820), UiTheme.Scale(400));
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = UiTheme.FontBody;
        BackColor = UiTheme.Card;

        _pageSummary.Dock = DockStyle.Fill;
        _pageSummary.TextAlign = ContentAlignment.MiddleLeft;
        _pageSummary.AutoEllipsis = true;
        _pageSummary.ForeColor = UiTheme.TextMuted;
        _pageSummary.Padding = new Padding(0, 0, 0, UiTheme.Scale(8));
        _pageSummary.AccessibleName = "故障重放审计目录摘要";

        _list.Dock = DockStyle.Fill;
        _list.View = View.Details;
        _list.FullRowSelect = true;
        _list.GridLines = true;
        _list.MultiSelect = false;
        _list.HideSelection = false;
        _list.UseCompatibleStateImageBehavior = false;
        _list.AccessibleName = "故障重放审计记录";
        _list.Columns.Add("保存时间", UiTheme.Scale(150));
        _list.Columns.Add("审计 ID", UiTheme.Scale(190));
        _list.Columns.Add("终态", UiTheme.Scale(100));
        _list.Columns.Add("场景", UiTheme.Scale(130));
        _list.Columns.Add("目标故障", UiTheme.Scale(190));
        _list.Columns.Add("原始 tick", UiTheme.Scale(95));
        _list.Columns.Add("候选 tick", UiTheme.Scale(95));
        _list.Columns.Add("实际观察", UiTheme.Scale(210));
        _list.SelectedIndexChanged += (_, _) =>
        {
            _selectionPath.Text =
                _list.SelectedItems.Count == 0
                    ? "未选择记录。"
                    : _list.SelectedItems[0].Tag
                        is SimulationFaultReplayAuditHistoryEntry entry
                        ? entry.Path
                        : "未记录文件路径。";
            UpdateActionState();
        };
        _list.DoubleClick += (_, _) => _ = OpenSelectedAuditAsync();

        _openAudit.Text = "检查审计";
        _openAudit.AutoSize = true;
        _openAudit.AccessibleName = "严格回读并检查选中审计";
        _openAudit.Click += (_, _) => _ = OpenSelectedAuditAsync();

        _previousPage.Text = "上一页";
        _previousPage.AutoSize = true;
        _previousPage.Click += (_, _) =>
            _ = LoadPageAsync(Math.Max(0, _page.Offset - _page.PageSize));

        _nextPage.Text = "下一页";
        _nextPage.AutoSize = true;
        _nextPage.Click += (_, _) =>
            _ = LoadPageAsync(_page.Offset + _page.PageSize);

        var close = new Button
        {
            Text = "关闭",
            AutoSize = true,
            DialogResult = DialogResult.Cancel,
        };
        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            AutoSize = true,
            Padding = new Padding(0, UiTheme.Scale(8), 0, 0),
        };
        buttons.Controls.Add(close);
        buttons.Controls.Add(_openAudit);
        buttons.Controls.Add(_nextPage);
        buttons.Controls.Add(_previousPage);

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4,
            Padding = new Padding(UiTheme.Scale(14)),
        };
        layout.RowStyles.Add(
            new RowStyle(SizeType.Absolute, UiTheme.Scale(32)));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(
            new RowStyle(SizeType.Absolute, UiTheme.Scale(28)));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(_pageSummary, 0, 0);
        layout.Controls.Add(_list, 0, 1);
        layout.Controls.Add(_selectionPath, 0, 2);
        layout.Controls.Add(buttons, 0, 3);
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
        _pageSummary.Text = "正在读取故障重放审计历史…";
        try
        {
            SimulationFaultReplayAuditHistoryPage page =
                await _store.ListPageAsync(
                    _directory,
                    offset,
                    _page.PageSize);
            if (!IsDisposed)
            {
                PopulatePage(page);
            }
        }
        catch (Exception ex)
        {
            if (!IsDisposed)
            {
                string error =
                    $"读取故障重放审计分页失败：{ex.GetType().Name}: {ex.Message}";
                PopulatePage(_page);
                _selectionPath.Text = error;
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

    private void PopulatePage(SimulationFaultReplayAuditHistoryPage page)
    {
        _page = page;
        _pageSummary.Text =
            $"目录：{_directory} · 第 {page.Offset + 1} 条起" +
            $" · 本页 {page.Entries.Count} 条";
        _list.BeginUpdate();
        try
        {
            _list.Items.Clear();
            foreach (SimulationFaultReplayAuditHistoryEntry entry in
                     page.Entries)
            {
                var item = new ListViewItem(
                    FormatSavedAt(entry.SavedAtUtcTicks));
                item.SubItems.Add(entry.AuditId);
                item.SubItems.Add(FormatStatus(entry.Status));
                item.SubItems.Add(entry.ScenarioId);
                item.SubItems.Add(
                    $"{entry.TargetSource}/{entry.TargetCode}");
                item.SubItems.Add(entry.SourceTickCount.ToString());
                item.SubItems.Add(entry.CandidateTickCount.ToString());
                item.SubItems.Add(
                    $"{entry.ObservedSource ?? "-"}/" +
                    $"{entry.ObservedCode ?? "-"} · " +
                    $"tick {entry.ObservedTick?.ToString() ?? "-"}");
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
            _selectionPath.Text = "当前页没有故障重放审计。";
        }

        UpdateActionState();
    }

    private void UpdateActionState()
    {
        bool hasSelection =
            _list.SelectedItems.Count > 0
            && _list.SelectedItems[0].Tag
                is SimulationFaultReplayAuditHistoryEntry;
        _openAudit.Enabled = !_loading && hasSelection;
        _previousPage.Enabled = !_loading && _page.Offset > 0;
        _nextPage.Enabled = !_loading && _page.HasMore;
    }

    private async Task OpenSelectedAuditAsync()
    {
        if (_loading
            || _list.SelectedItems.Count == 0
            || _list.SelectedItems[0].Tag
                is not SimulationFaultReplayAuditHistoryEntry entry)
        {
            return;
        }

        _loading = true;
        UpdateActionState();
        _selectionPath.Text = "正在严格回读故障重放审计…";
        try
        {
            SimulationFaultReplayAudit audit =
                await _store.ReadEntryAsync(entry);
            if (IsDisposed)
            {
                return;
            }

            string detail =
                SimulationFaultReplayAuditInspectionFormatter.Format(audit);
            using var inspection =
                new FaultReplayAuditInspectionDialog(detail);
            inspection.ShowDialog(this);
            if (!IsDisposed)
            {
                _selectionPath.Text = entry.Path;
            }
        }
        catch (Exception ex)
        {
            if (!IsDisposed)
            {
                _selectionPath.Text =
                    $"回读故障重放审计失败：{ex.GetType().Name}: {ex.Message}";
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

    private static string FormatStatus(string status) =>
        status switch
        {
            nameof(SimulationFaultReplayExecutionStatus.Succeeded) => "成功",
            nameof(SimulationFaultReplayExecutionStatus.DifferentFault) =>
                "不同故障",
            nameof(SimulationFaultReplayExecutionStatus.TimedOut) => "超时",
            nameof(SimulationFaultReplayExecutionStatus.Stopped) => "已停止",
            nameof(SimulationFaultReplayExecutionStatus.ObservationFailed) =>
                "观察失败",
            nameof(SimulationFaultReplayExecutionStatus.HostFaultWithoutEvidence) =>
                "宿主故障无证据",
            _ => status,
        };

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
