using RobotSim.Core.Metrics;

namespace RobotSim.WinForms.Forms;

/// <summary>采集实验适用范围、局限和人工 ADR 证据判断。</summary>
internal sealed class ExperimentAssessmentDialog : Form
{
    private readonly TextBox _scope = new();
    private readonly TextBox _limitations = new();
    private readonly ComboBox _evidenceStatus = new();
    private readonly TextBox _decisionNote = new();
    private readonly Label _status = new();

    private ExperimentAssessmentDialog(ExperimentAssessment? initial)
    {
        Text = "实验适用范围与局限性";
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(620, 500);
        MinimumSize = new Size(520, 420);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = SystemFonts.MessageBoxFont;

        _scope.Multiline = true;
        _scope.ScrollBars = ScrollBars.Vertical;
        _scope.AccessibleName = "实验适用范围";
        _limitations.Multiline = true;
        _limitations.ScrollBars = ScrollBars.Vertical;
        _limitations.AccessibleName = "实验局限性";
        _decisionNote.Multiline = true;
        _decisionNote.ScrollBars = ScrollBars.Vertical;
        _decisionNote.AccessibleName = "ADR证据判断说明";
        _status.AccessibleName = "实验结论输入状态";

        _evidenceStatus.DropDownStyle = ComboBoxStyle.DropDownList;
        _evidenceStatus.Items.AddRange(new object[]
        {
            "待判定",
            "证据不足",
            "有条件支持",
            "足以支持 ADR",
        });
        _evidenceStatus.AccessibleName = "ADR证据充分性";

        if (initial is not null)
        {
            _scope.Text = initial.Scope;
            _limitations.Text = string.Join(
                Environment.NewLine,
                initial.Limitations);
            _evidenceStatus.SelectedIndex = (int)initial.EvidenceStatus;
            _decisionNote.Text = initial.DecisionNote ?? string.Empty;
        }
        else
        {
            _evidenceStatus.SelectedIndex = 0;
        }

        var save = new Button
        {
            Text = "保存结论",
            AutoSize = true,
        };
        save.Click += (_, _) => SaveAssessment();
        var cancel = new Button
        {
            Text = "取消",
            AutoSize = true,
            DialogResult = DialogResult.Cancel,
        };
        var buttonBar = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            AutoSize = true,
        };
        buttonBar.Controls.Add(cancel);
        buttonBar.Controls.Add(save);

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 6,
            Padding = new Padding(14),
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 110));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 32));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 32));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 36));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));

        AddField(layout, 0, "适用范围", _scope);
        AddField(layout, 1, "局限性", _limitations);
        AddField(layout, 2, "ADR 判断", _evidenceStatus);
        AddField(layout, 3, "判断说明", _decisionNote);
        layout.Controls.Add(_status, 0, 4);
        layout.SetColumnSpan(_status, 2);
        layout.Controls.Add(buttonBar, 0, 5);
        layout.SetColumnSpan(buttonBar, 2);

        _status.AutoEllipsis = true;
        _status.Dock = DockStyle.Fill;
        _status.TextAlign = ContentAlignment.MiddleLeft;
        Controls.Add(layout);
        AcceptButton = save;
        CancelButton = cancel;
    }

    public ExperimentAssessment? Assessment { get; private set; }

    public static ExperimentAssessment? Prompt(
        IWin32Window owner,
        ExperimentAssessment? initial = null)
    {
        using var dialog = new ExperimentAssessmentDialog(initial);
        return dialog.ShowDialog(owner) == DialogResult.OK
            ? dialog.Assessment
            : null;
    }

    private void SaveAssessment()
    {
        string[] limitations = _limitations.Text.Split(
            new[] { "\r\n", "\n" },
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        try
        {
            Assessment = new ExperimentAssessment(
                _scope.Text,
                limitations,
                (ExperimentEvidenceStatus)_evidenceStatus.SelectedIndex,
                _decisionNote.Text);
            DialogResult = DialogResult.OK;
            Close();
        }
        catch (ArgumentException ex)
        {
            _status.Text = ex.Message;
            _status.ForeColor = Color.Firebrick;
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
                Margin = new Padding(0, 6, 8, 5),
            },
            column: 0,
            row: row);
        control.Dock = DockStyle.Fill;
        control.Margin = new Padding(0, 2, 0, 6);
        layout.Controls.Add(control, column: 1, row: row);
    }
}
