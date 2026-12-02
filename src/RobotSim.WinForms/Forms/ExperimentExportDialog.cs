using RobotSim.Core.Metrics;

namespace RobotSim.WinForms.Forms;

internal sealed record ExperimentExportRequest(
    string ExperimentId,
    IReadOnlyList<string> LinkedAdrIds,
    string? Notes);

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
    private readonly TextBox _notes = new();

    private ExperimentExportDialog()
    {
        Text = "实验记录信息";
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        ClientSize = new Size(460, 292);

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 4,
            Padding = new Padding(16),
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 90));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 52));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 52));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));

        _experimentId.Text = "EXP-0002";
        _experimentId.Dock = DockStyle.Fill;
        AddField(layout, 0, "实验编号", _experimentId);

        _linkedAdrIds.Text = "ADR-0002";
        _linkedAdrIds.Dock = DockStyle.Fill;
        AddField(layout, 1, "关联 ADR", _linkedAdrIds);

        _notes.Multiline = true;
        _notes.ScrollBars = ScrollBars.Vertical;
        _notes.Dock = DockStyle.Fill;
        AddField(layout, 2, "备注", _notes);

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
        layout.Controls.Add(buttons, 1, 3);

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

            Request = new ExperimentExportRequest(
                experimentId,
                adrIds,
                string.IsNullOrWhiteSpace(_notes.Text) ? null : _notes.Text.Trim());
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
