using RobotSim.Core.Persistence;
using RobotSim.Core.Simulation;
using RobotSim.WinForms.Controls;

namespace RobotSim.WinForms.Forms;

/// <summary>分页浏览故障证据历史并打开只读检查视图。</summary>
internal sealed class FaultEvidenceHistoryDialog : Form
{
    private readonly string _directory;
    private readonly ISimulationFaultEvidenceHistoryStore _historyStore;
    private readonly Func<Task<SimulationFaultReplayContext>>?
        _currentReplayContextProvider;
    private readonly Func<bool>? _replayActivationAllowedProvider;
    private readonly ListView _list = new();
    private readonly Label _pageSummary = new();
    private readonly Label _selectionPath = new();
    private readonly Button _openEvidence = new();
    private readonly Button _previousPage = new();
    private readonly Button _nextPage = new();
    private SimulationFaultEvidenceHistoryPage _page;
    private bool _loading;

    public FaultEvidenceHistoryDialog(
        string directory,
        SimulationFaultEvidenceHistoryPage page,
        ISimulationFaultEvidenceHistoryStore historyStore,
        Func<Task<SimulationFaultReplayContext>>?
            currentReplayContextProvider = null,
        Func<bool>? replayActivationAllowedProvider = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(historyStore);

        _directory = directory;
        _page = page;
        _historyStore = historyStore;
        _currentReplayContextProvider =
            currentReplayContextProvider;
        _replayActivationAllowedProvider =
            replayActivationAllowedProvider;

        Text = "故障证据历史";
        AccessibleName = "故障证据历史";
        AccessibleDescription =
            $"只读故障证据历史，当前页 {page.Entries.Count} 条。";
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(UiTheme.Scale(1080), UiTheme.Scale(580));
        MinimumSize = new Size(UiTheme.Scale(760), UiTheme.Scale(380));
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = UiTheme.FontBody;
        BackColor = UiTheme.Card;

        _pageSummary.Dock = DockStyle.Fill;
        _pageSummary.TextAlign = ContentAlignment.MiddleLeft;
        _pageSummary.AutoEllipsis = true;
        _pageSummary.ForeColor = UiTheme.TextMuted;
        _pageSummary.Padding =
            new Padding(0, 0, 0, UiTheme.Scale(8));
        _pageSummary.AccessibleName = "故障证据历史目录摘要";

        _list.Dock = DockStyle.Fill;
        _list.View = View.Details;
        _list.FullRowSelect = true;
        _list.GridLines = true;
        _list.MultiSelect = false;
        _list.HideSelection = false;
        _list.UseCompatibleStateImageBehavior = false;
        _list.AccessibleName = "故障证据历史记录";
        _list.Columns.Add("保存时间", UiTheme.Scale(156));
        _list.Columns.Add("来源", UiTheme.Scale(130));
        _list.Columns.Add("故障码", UiTheme.Scale(190));
        _list.Columns.Add("tick", UiTheme.Scale(100));
        _list.Columns.Add("仿真时间", UiTheme.Scale(110));
        _list.Columns.Add("机器人数", UiTheme.Scale(82));
        _list.Columns.Add("故障迁移", UiTheme.Scale(88));
        _list.Columns.Add("复位迁移", UiTheme.Scale(88));

        _selectionPath.Dock = DockStyle.Fill;
        _selectionPath.AutoEllipsis = true;
        _selectionPath.TextAlign = ContentAlignment.MiddleLeft;
        _selectionPath.ForeColor = UiTheme.TextMuted;
        _selectionPath.AccessibleName = "选中故障证据文件";
        _selectionPath.Text = "未选择记录。";
        _list.SelectedIndexChanged += (_, _) =>
        {
            _selectionPath.Text =
                _list.SelectedItems.Count == 0
                    ? "未选择记录。"
                    : _list.SelectedItems[0].Tag
                        is SimulationFaultEvidenceHistoryEntry entry
                        ? entry.Path
                        : "未记录文件路径。";
            UpdateActionState();
        };
        _list.DoubleClick += (_, _) => _ = OpenSelectedEvidenceAsync();

        _openEvidence.Text = "查看证据";
        _openEvidence.AutoSize = true;
        _openEvidence.AccessibleName = "查看选中的故障证据";
        _openEvidence.Click += (_, _) => _ = OpenSelectedEvidenceAsync();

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
        buttons.Controls.Add(_openEvidence);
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

    public TaskRepositoryDocument? RequestedReplayDocument
    {
        get;
        private set;
    }

    public string? RequestedReplaySource
    {
        get;
        private set;
    }

    public bool RequestedReplayToFault
    {
        get;
        private set;
    }

    public long RequestedReplayMaximumAdditionalTicks
    {
        get;
        private set;
    }

    public string? RequestedReplayAuditId
    {
        get;
        private set;
    }

    public SimulationFaultEvidenceDocument? RequestedReplayEvidence
    {
        get;
        private set;
    }

    private async Task LoadPageAsync(int offset)
    {
        if (_loading)
        {
            return;
        }

        _loading = true;
        UpdateActionState();
        _pageSummary.Text = "正在读取故障证据历史…";
        try
        {
            SimulationFaultEvidenceHistoryPage page =
                await _historyStore.ListPageAsync(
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
                    $"读取故障证据历史分页失败：{ex.GetType().Name}: {ex.Message}";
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

    private void PopulatePage(SimulationFaultEvidenceHistoryPage page)
    {
        _page = page;
        _pageSummary.Text =
            $"目录：{_directory} · 第 {page.Offset + 1} 条起" +
            $" · 本页 {page.Entries.Count} 条";
        _list.BeginUpdate();
        try
        {
            _list.Items.Clear();
            foreach (SimulationFaultEvidenceHistoryEntry entry in page.Entries)
            {
                var item = new ListViewItem(
                    FormatSavedAt(entry.SavedAtUtcTicks));
                item.SubItems.Add(entry.Source);
                item.SubItems.Add(entry.Code);
                item.SubItems.Add(entry.TickCount.ToString());
                item.SubItems.Add($"{entry.SimulatedSeconds:0.###} s");
                item.SubItems.Add(entry.RobotCount.ToString());
                item.SubItems.Add(entry.FaultTransitionSequence.ToString());
                item.SubItems.Add(
                    entry.ResetTransitionSequence?.ToString() ?? "-");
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
            _selectionPath.Text = "当前页没有故障证据。";
        }

        UpdateActionState();
    }

    private void UpdateActionState()
    {
        bool hasSelection =
            _list.SelectedItems.Count > 0
            && _list.SelectedItems[0].Tag
                is SimulationFaultEvidenceHistoryEntry;
        _openEvidence.Enabled = !_loading && hasSelection;
        _previousPage.Enabled = !_loading && _page.Offset > 0;
        _nextPage.Enabled = !_loading && _page.HasMore;
    }

    private async Task OpenSelectedEvidenceAsync()
    {
        if (_loading
            || _list.SelectedItems.Count == 0
            || _list.SelectedItems[0].Tag
                is not SimulationFaultEvidenceHistoryEntry entry)
        {
            return;
        }

        _loading = true;
        UpdateActionState();
        _selectionPath.Text = "正在读取故障证据…";
        try
        {
            SimulationFaultEvidenceDocument document =
                await _historyStore.ReadEntryAsync(entry);
            if (IsDisposed)
            {
                return;
            }

            SimulationFaultReplayPlanResult? replayPlan = null;
            SimulationFaultReplayCandidateResult? replayCandidate = null;
            string? replayError = null;
            if (document.ReplayContext is not null
                && _currentReplayContextProvider is not null)
            {
                try
                {
                    SimulationFaultReplayContext currentContext =
                        await _currentReplayContextProvider();
                    replayPlan =
                        SimulationFaultReplayPlanner.Create(
                            document,
                            currentContext);
                    if (replayPlan.IsReady)
                    {
                        replayCandidate =
                            SimulationFaultReplayCandidateFactory.Create(
                                document,
                                currentContext);
                    }
                }
                catch (Exception ex)
                {
                    replayError =
                        $"重放预检失败：{ex.GetType().Name}: {ex.Message}";
                }
            }

            if (IsDisposed)
            {
                return;
            }

            string summary =
                SimulationFaultEvidenceInspectionFormatter.Format(
                    document,
                    replayPlan);
            if (replayError is not null)
            {
                summary += Environment.NewLine +
                    Environment.NewLine +
                    replayError;
            }
            else if (replayCandidate is { IsReady: false, Reason: { } reason })
            {
                summary += Environment.NewLine +
                    Environment.NewLine +
                    $"候选场景恢复：不可用 · {reason}";
            }
            else if (replayCandidate?.IsReady == true)
            {
                bool allowed =
                    _replayActivationAllowedProvider?.Invoke() == true;
                bool replayable =
                    SimulationFaultReplayExecution.IsReplayableSource(
                        document.Source);
                summary += Environment.NewLine +
                    Environment.NewLine +
                    (allowed
                        ? "候选场景恢复：可用 · 将重建同场景并保持暂停。"
                        : "候选场景恢复：可用 · 当前仿真运行中，停止后才能恢复。");
                summary += Environment.NewLine +
                    (replayable
                        ? "自动重放到故障：可用 · 命中目标故障码即成功，错码、超时或停止会明确收敛。"
                        : $"自动重放到故障：不可用 · 当前来源 {document.Source} 没有可重放命令序列。");
            }

            bool activationAllowed =
                _replayActivationAllowedProvider?.Invoke() == true;
            bool canRestore =
                replayCandidate?.IsReady == true
                && activationAllowed;
            bool canReplayToFault =
                canRestore
                && SimulationFaultReplayExecution.IsReplayableSource(
                    document.Source);
            using var inspection = new FaultEvidenceInspectionDialog(
                summary,
                canRestore,
                canReplayToFault,
                document.ReplayAuditReference is not null);
            inspection.ShowDialog(this);
            if (inspection.OpenReplayAuditRequested
                && document.ReplayAuditReference is { } auditReference)
            {
                RequestedReplayAuditId = auditReference.AuditId;
                DialogResult = DialogResult.OK;
                Close();
                return;
            }

            if ((inspection.RestoreCandidateRequested
                    || inspection.ReplayToFaultRequested)
                && replayCandidate?.Document is { } repository)
            {
                RequestedReplayDocument = repository;
                RequestedReplaySource = entry.Path;
                RequestedReplayToFault =
                    inspection.ReplayToFaultRequested;
                RequestedReplayMaximumAdditionalTicks =
                    inspection.ReplayMaximumAdditionalTicks;
                RequestedReplayEvidence = document;
                DialogResult = DialogResult.OK;
                Close();
                return;
            }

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
                    $"读取故障证据失败：{ex.GetType().Name}: {ex.Message}";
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

