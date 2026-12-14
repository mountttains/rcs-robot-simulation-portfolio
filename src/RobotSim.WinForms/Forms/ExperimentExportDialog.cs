using RobotSim.Core.Metrics;

namespace RobotSim.WinForms.Forms;

internal sealed record ExperimentExportRequest(
    string ExperimentId,
    IReadOnlyList<string> LinkedAdrIds,
    string? Notes,
    ExperimentComparisonMetadata? Comparison,
    ExperimentAssessment? Assessment);

/// <summary>
/// 采集导出所需的实验编号、关联 ADR 与备注。
/// </summary>
/// <remarks>
/// 编号与 ADR 必须由操作者从实验索引中选择，不能根据当前时间或文件序号自动发明，
/// 否则导出记录会引用一个尚未登记、也无法被 ADR 追溯的实验。
/// </remarks>
internal sealed class ExperimentExportDialog : Form
{
    private readonly TextBox _experimentId = new();
    private readonly TextBox _linkedAdrIds = new();
    private readonly TextBox _comparisonGroupId = new();
    private readonly TextBox _candidateId = new();
    private readonly ComboBox _runRole = new();
    private readonly NumericUpDown _repetitionIndex = new();
    private readonly Button _assessmentButton = new();
    private readonly TextBox _notes = new();
    private ExperimentAssessment? _assessment;

    private ExperimentExportDialog()
    {
        Text = "实验记录信息";
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        ClientSize = new Size(520, 480);

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 9,
            Padding = new Padding(16),
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 90));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int row = 0; row < 7; row++)
        {
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));
        }

        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));

        _experimentId.Text = "EXP-0002";
        _experimentId.Dock = DockStyle.Fill;
        AddField(layout, 0, "实验编号", _experimentId);

        _linkedAdrIds.Text = "ADR-0002";
        _linkedAdrIds.Dock = DockStyle.Fill;
        AddField(layout, 1, "关联 ADR", _linkedAdrIds);

        _comparisonGroupId.Dock = DockStyle.Fill;
        _comparisonGroupId.AccessibleName = "比较组";
        AddField(layout, 2, "比较组（可选）", _comparisonGroupId);

        _candidateId.Dock = DockStyle.Fill;
        _candidateId.AccessibleName = "候选标识";
        AddField(layout, 3, "候选标识（可选）", _candidateId);

        _runRole.DropDownStyle = ComboBoxStyle.DropDownList;
        _runRole.Items.AddRange(new object[] { "未设置", "基线", "候选" });
        _runRole.SelectedIndex = 0;
        _runRole.Dock = DockStyle.Fill;
        _runRole.AccessibleName = "比较角色";
        AddField(layout, 4, "比较角色", _runRole);

        _repetitionIndex.Minimum = 0;
        _repetitionIndex.Maximum = 1_000_000;
        _repetitionIndex.Value = 0;
        _repetitionIndex.Dock = DockStyle.Fill;
        _repetitionIndex.AccessibleName = "重复序号";
        AddField(layout, 5, "重复序号", _repetitionIndex);

        _assessmentButton.Text = "未填写适用范围与局限";
        _assessmentButton.AccessibleName = "设置实验适用范围与局限性";
        _assessmentButton.Dock = DockStyle.Fill;
        _assessmentButton.Click += (_, _) =>
        {
            ExperimentAssessment? assessment =
                ExperimentAssessmentDialog.Prompt(this, _assessment);
            if (assessment is not null)
            {
                _assessment = assessment;
                _assessmentButton.Text = "已填写 · " + DescribeEvidenceStatus(
                    assessment.EvidenceStatus);
            }
        };
        AddField(layout, 6, "结论边界", _assessmentButton);

        _notes.Multiline = true;
        _notes.ScrollBars = ScrollBars.Vertical;
        _notes.Dock = DockStyle.Fill;
        AddField(layout, 7, "备注", _notes);

        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
        };
        var cancel = new Button
        {
            Text = "取消",
            DialogResult = DialogResult.Cancel,
            AutoSize = true,
        };
        var confirm = new Button
        {
            Text = "下一步",
            AutoSize = true,
        };
        confirm.Click += (_, _) => Confirm();
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(confirm);
        layout.Controls.Add(buttons, 1, 8);

        AcceptButton = confirm;
        CancelButton = cancel;
        Controls.Add(layout);
    }

    public ExperimentExportRequest? Request { get; private set; }

    public static ExperimentExportRequest? Prompt(IWin32Window owner)
    {
        using var dialog = new ExperimentExportDialog();
        return dialog.ShowDialog(owner) == DialogResult.OK ? dialog.Request : null;
    }

    private void Confirm()
    {
        try
        {
            string experimentId =
                ExperimentIdentifier.NormalizeExperimentId(_experimentId.Text);
            string[] adrTokens = _linkedAdrIds.Text.Split(
                new[] { ',', ';', ' ', '\t', '\r', '\n' },
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            IReadOnlyList<string> adrIds =
                ExperimentIdentifier.NormalizeAdrIds(adrTokens);
            ExperimentComparisonMetadata? comparison =
                ParseComparisonMetadata();

            Request = new ExperimentExportRequest(
                experimentId,
                adrIds,
                string.IsNullOrWhiteSpace(_notes.Text) ? null : _notes.Text.Trim(),
                comparison,
                _assessment);
            DialogResult = DialogResult.OK;
            Close();
        }
        catch (ArgumentException ex)
        {
            MessageBox.Show(
                this,
                ex.Message,
                "实验记录信息不完整",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
        }
    }

    private ExperimentComparisonMetadata? ParseComparisonMetadata()
    {
        string groupId = _comparisonGroupId.Text.Trim();
        string candidateId = _candidateId.Text.Trim();
        int roleIndex = _runRole.SelectedIndex;
        int repetitionIndex = (int)_repetitionIndex.Value;

        if (roleIndex == 0)
        {
            if (groupId.Length > 0
                || candidateId.Length > 0
                || repetitionIndex != 0)
            {
                throw new ArgumentException(
                    "填写比较组、候选标识或重复序号时必须选择“基线”或“候选”角色。");
            }

            return null;
        }

        if (groupId.Length == 0 || candidateId.Length == 0)
        {
            throw new ArgumentException(
                "设置比较角色时必须填写比较组和候选标识。");
        }

        return new ExperimentComparisonMetadata(
            groupId,
            candidateId,
            roleIndex == 1
                ? ExperimentRunRole.Baseline
                : ExperimentRunRole.Variant,
            repetitionIndex);
    }

    private static string DescribeEvidenceStatus(
        ExperimentEvidenceStatus status) =>
        status switch
        {
            ExperimentEvidenceStatus.Undetermined => "待判定",
            ExperimentEvidenceStatus.Insufficient => "证据不足",
            ExperimentEvidenceStatus.Conditional => "有条件支持",
            ExperimentEvidenceStatus.SupportsAdr => "足以支持 ADR",
            _ => status.ToString(),
        };

    private static void AddField(
        TableLayoutPanel layout,
        int row,
        string label,
        Control control)
    {
        layout.Controls.Add(
            new Label
            {
                Text = label,
                AutoSize = true,
                Anchor = AnchorStyles.Left | AnchorStyles.Top,
                Margin = new Padding(0, 6, 8, 6),
            },
            column: 0,
            row: row);

        control.Margin = new Padding(0, 2, 0, 8);
        layout.Controls.Add(control, column: 1, row);
    }
}
