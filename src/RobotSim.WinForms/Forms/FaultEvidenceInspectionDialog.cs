namespace RobotSim.WinForms.Forms;

/// <summary>可滚动、只读的故障证据检查结果。</summary>
public sealed class FaultEvidenceInspectionDialog : Form
{
    public FaultEvidenceInspectionDialog(
        string detailText,
        bool canRestoreCandidate = false,
        bool canReplayToFault = false,
        bool canOpenReplayAudit = false)
    {
        ArgumentNullException.ThrowIfNull(detailText);

        Text = "故障证据检查";
        AccessibleName = "故障证据检查";
        AccessibleDescription = "只读故障证据、诊断明细和重放预检结果";
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(960, 700);
        MinimumSize = new Size(640, 440);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = SystemFonts.MessageBoxFont;

        string headerSummary = BuildHeaderSummary(detailText);
        AccessibleDescription =
            "只读故障证据、诊断明细和重放预检结果。" +
            headerSummary;
        var summary = new Label
        {
            Dock = DockStyle.Fill,
            AutoSize = false,
            AutoEllipsis = true,
            Text = headerSummary,
            TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(4, 4, 0, 8),
            MinimumSize = new Size(0, 32),
            AccessibleName = "故障证据检查摘要",
            AccessibleDescription = headerSummary,
        };
        var detail = new TextBox
        {
            Dock = DockStyle.Fill,
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Both,
            WordWrap = false,
            BorderStyle = BorderStyle.FixedSingle,
            BackColor = SystemColors.Window,
            ForeColor = SystemColors.WindowText,
            Text = detailText,
            AccessibleName =
                $"故障证据检查详情，{detailText.Count(character => character == '\n') + 1} 行",
            AccessibleDescription = BuildAccessibleSummary(detailText),
            AccessibleRole = AccessibleRole.Text,
            HideSelection = false,
        };
        var closeButton = new Button
        {
            Text = "关闭",
            AutoSize = true,
            DialogResult = DialogResult.Cancel,
            Anchor = AnchorStyles.Right,
            AccessibleName = "关闭故障证据检查",
        };
        var restoreCandidateButton = new Button
        {
            Text = "恢复候选场景",
            AutoSize = true,
            Enabled = canRestoreCandidate,
            AccessibleName = "恢复故障证据候选场景",
            AccessibleDescription = canRestoreCandidate
                ? "重建同一场景，并在故障边界恢复任务仓库；候选场景保持暂停。"
                : "当前故障证据未通过候选场景恢复预检。",
        };
        restoreCandidateButton.Click += (_, _) =>
        {
            RestoreCandidateRequested = true;
            DialogResult = DialogResult.OK;
            Close();
        };
        var openReplayAuditButton = new Button
        {
            Text = "查看关联审计",
            AutoSize = true,
            Enabled = canOpenReplayAudit,
            AccessibleName = "查看关联故障重放审计",
            AccessibleDescription = canOpenReplayAudit
                ? "严格回读并显示此故障证据引用的重放审计。"
                : "此故障证据没有可用的重放审计引用。",
        };
        openReplayAuditButton.Click += (_, _) =>
        {
            OpenReplayAuditRequested = true;
            DialogResult = DialogResult.OK;
            Close();
        };
        var replayToFaultButton = new Button
        {
            Text = "恢复并重放",
            AutoSize = true,
            Enabled = canReplayToFault,
            AccessibleName = "恢复候选场景并重放到目标故障",
            AccessibleDescription = canReplayToFault
                ? "重建同一场景，从故障边界继续推进并核对目标故障码。"
                : "当前证据来源或候选恢复预检不支持自动重放。",
        };
        var replayTickLimitLabel = new Label
        {
            Text = "重放上限",
            AutoSize = true,
            Enabled = canReplayToFault,
            AccessibleName = "重放附加 tick 上限",
        };
        var replayTickLimitInput = new NumericUpDown
        {
            Minimum = 1,
            Maximum = 1_000_000,
            Increment = 1_000,
            Value = RobotSim.Core.Persistence.SimulationFaultReplayExecution
                .DefaultMaxAdditionalTicks,
            Width = 110,
            Enabled = canReplayToFault,
            AccessibleName = "重放附加 tick 上限",
            AccessibleDescription =
                "默认 10000 tick；只在恢复并重放时生效。",
        };
        var replayTickUnitLabel = new Label
        {
            Text = "tick",
            AutoSize = true,
            Enabled = canReplayToFault,
        };
        replayToFaultButton.Click += (_, _) =>
        {
            ReplayToFaultRequested = true;
            ReplayMaximumAdditionalTicks =
                (long)replayTickLimitInput.Value;
            DialogResult = DialogResult.OK;
            Close();
        };
        var buttonBar = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            AutoSize = true,
            Padding = new Padding(0, 8, 0, 0),
        };
        buttonBar.Controls.Add(closeButton);
        buttonBar.Controls.Add(openReplayAuditButton);
        buttonBar.Controls.Add(restoreCandidateButton);
        buttonBar.Controls.Add(replayToFaultButton);
        buttonBar.Controls.Add(replayTickLimitInput);
        buttonBar.Controls.Add(replayTickUnitLabel);
        buttonBar.Controls.Add(replayTickLimitLabel);

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            Padding = new Padding(12),
        };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(summary, 0, 0);
        layout.Controls.Add(detail, 0, 1);
        layout.Controls.Add(buttonBar, 0, 2);
        Controls.Add(layout);

        AcceptButton = closeButton;
        CancelButton = closeButton;
        ActiveControl = detail;
        Shown += (_, _) => detail.Focus();
    }

    /// <summary>用户是否请求恢复故障证据对应的候选场景。</summary>
    public bool RestoreCandidateRequested { get; private set; }

    /// <summary>用户是否请求恢复候选场景并继续推进到目标故障。</summary>
    public bool ReplayToFaultRequested { get; private set; }

    /// <summary>用户是否请求打开故障证据引用的重放审计。</summary>
    public bool OpenReplayAuditRequested { get; private set; }

    /// <summary>用户选择的附加 tick 上限。</summary>
    public long ReplayMaximumAdditionalTicks { get; private set; } =
        RobotSim.Core.Persistence.SimulationFaultReplayExecution
            .DefaultMaxAdditionalTicks;

    private static string BuildAccessibleSummary(string detailText)
    {
        const int maxLength = 1_024;
        string[] lines = detailText
            .Split('\n')
            .Select(line => line.Trim())
            .Where(line => line.Length > 0)
            .ToArray();
        string[] prioritized = lines
            .Where(IsPriorityLine)
            .Concat(lines)
            .Distinct(StringComparer.Ordinal)
            .Take(10)
            .ToArray();
        string summary = string.Join(
            "；",
            prioritized);
        return summary.Length <= maxLength
            ? summary
            : $"{summary[..maxLength]}…";
    }

    private static string BuildHeaderSummary(string detailText)
    {
        const int maxLength = 512;
        string[] lines = detailText.Split('\n');
        string? faultCode = FindLine(lines, "故障码：");
        string? faultMessage = FindLine(lines, "故障消息：");
        string? tick = FindLine(lines, "tick：");
        string? bindings = FindLine(lines, "TASK 绑定：");
        string? events = FindLine(lines, "TASK 事件快照：");
        string? divergence = FindLine(lines, "TASK/Fleet 目标分叉：");
        string? completeness = FindLine(lines, "诊断完整性：");
        string summary = string.Join(
            " · ",
            new[]
            {
                faultCode,
                faultMessage,
                tick,
                completeness,
                bindings,
                events,
                divergence ?? "TASK/Fleet 目标分叉：无",
            }.Where(value => !string.IsNullOrWhiteSpace(value)));
        return summary.Length <= maxLength
            ? summary
            : $"{summary[..(maxLength - 1)]}…";
    }

    private static string? FindLine(
        IEnumerable<string> lines,
        string prefix) =>
        lines
            .Select(line => line.Trim())
            .FirstOrDefault(line =>
                line.StartsWith(prefix, StringComparison.Ordinal));

    private static bool IsPriorityLine(string line) =>
        line.StartsWith("故障码：", StringComparison.Ordinal) ||
        line.StartsWith("故障消息：", StringComparison.Ordinal) ||
        line.StartsWith("tick：", StringComparison.Ordinal) ||
        line.StartsWith("TASK 绑定：", StringComparison.Ordinal) ||
        line.StartsWith("TASK 事件快照：", StringComparison.Ordinal) ||
        line.StartsWith("TASK/Fleet 目标分叉：", StringComparison.Ordinal) ||
        line.StartsWith("诊断完整性：", StringComparison.Ordinal) ||
        line.StartsWith("重放审计：", StringComparison.Ordinal) ||
        line.StartsWith("证据采集：", StringComparison.Ordinal);
}
