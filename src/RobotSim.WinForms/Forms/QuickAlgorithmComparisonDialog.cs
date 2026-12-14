using RobotSim.Core.Metrics;
using RobotSim.Core.Simulation;
using RobotSim.Core.Sites;

namespace RobotSim.WinForms.Forms;

/// <summary>采集应用内快速算法候选对比的固定上下文。</summary>
internal sealed class QuickAlgorithmComparisonDialog : Form
{
    private readonly ComboBox _family = new();
    private readonly ComboBox _venue = new();
    private readonly NumericUpDown _robotCount = new();
    private readonly NumericUpDown _taskCount = new();
    private readonly NumericUpDown _seed = new();
    private readonly NumericUpDown _tickLimit = new();

    private QuickAlgorithmComparisonDialog(
        IReadOnlyList<ShowcaseVenue>? venues)
    {
        Text = "快速算法候选对比";
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        ClientSize = new Size(560, 430);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = SystemFonts.MessageBoxFont;
        KeyPreview = true;

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 8,
            Padding = new Padding(16),
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 110));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int row = 0; row < 6; row++)
        {
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        }

        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));

        _family.DropDownStyle = ComboBoxStyle.DropDownList;
        _family.AccessibleName = "算法候选族";
        _family.Items.Add(new FamilyOption(
            QuickAlgorithmFamily.PathPlanning,
            "路径规划：当前 A* / 步数 A* / 转向 A* / Dijkstra"));
        _family.Items.Add(new FamilyOption(
            QuickAlgorithmFamily.TrafficControl,
            "交通控制：hard+soft / off / soft-only / hard-max8"));
        _family.Items.Add(new FamilyOption(
            QuickAlgorithmFamily.EventReplanning,
            "事件重规划：first-only / 任意解除 / 目标格解除 / budget 2 / budget 4"));
        _family.SelectedIndex = 0;
        AddField(layout, 0, "候选族", _family);

        _venue.DropDownStyle = ComboBoxStyle.DropDownList;
        _venue.AccessibleName = "实验场地";
        IReadOnlyList<ShowcaseVenue> venueOptions =
            venues is { Count: > 0 }
                ? venues
                : ShowcaseVenue.Selectable;
        foreach (ShowcaseVenue item in venueOptions)
        {
            _venue.Items.Add(new VenueOption(item, item.Name));
        }

        _venue.SelectedIndex = Math.Max(
            0,
            venueOptions
                .Select((item, index) => (item, index))
                .FirstOrDefault(pair =>
                    ReferenceEquals(pair.item, ShowcaseVenue.Default))
                .index);
        AddField(layout, 1, "场地", _venue);

        ConfigureNumeric(
            _robotCount,
            minimum: 1,
            maximum: 1_000,
            value: SortingScenario.DefaultRobotCount,
            "车辆数");
        AddField(layout, 2, "车辆数", _robotCount);

        ConfigureNumeric(
            _taskCount,
            minimum: 1,
            maximum: 500,
            value: 20,
            "任务数");
        AddField(layout, 3, "任务数", _taskCount);

        ConfigureNumeric(
            _seed,
            minimum: int.MinValue,
            maximum: int.MaxValue,
            value: 20261201,
            "随机种子");
        AddField(layout, 4, "随机种子", _seed);

        ConfigureNumeric(
            _tickLimit,
            minimum: 1,
            maximum: 1_000_000,
            value: 4000,
            "tick 上限");
        AddField(layout, 5, "tick 上限", _tickLimit);

        var note = new Label
        {
            Text =
                "快速批跑只在内存中生成交互预检报告：固定同一场地、任务输入和种子，" +
                "每个候选独立从初始状态运行。结果不会写正式实验记录，不能单独支持 ADR 选型。",
            Dock = DockStyle.Fill,
            ForeColor = Color.DimGray,
            Padding = new Padding(0, 8, 0, 8),
        };
        layout.Controls.Add(note, 0, 6);
        layout.SetColumnSpan(note, 2);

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
        var run = new Button
        {
            Text = "开始批跑",
            AutoSize = true,
        };
        run.Click += (_, _) => Confirm();
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(run);
        layout.Controls.Add(buttons, 0, 7);
        layout.SetColumnSpan(buttons, 2);

        AcceptButton = run;
        CancelButton = cancel;
        KeyDown += (_, eventArgs) =>
        {
            if (eventArgs.KeyCode != Keys.Enter)
            {
                return;
            }

            eventArgs.SuppressKeyPress = true;
            Confirm();
        };
        Controls.Add(layout);
    }

    public QuickAlgorithmComparisonOptions? Options { get; private set; }

    public static QuickAlgorithmComparisonOptions? Prompt(
        IWin32Window owner,
        IReadOnlyList<ShowcaseVenue>? venues = null)
    {
        using var dialog = new QuickAlgorithmComparisonDialog(venues);
        return dialog.ShowDialog(owner) == DialogResult.OK
            ? dialog.Options
            : null;
    }

    private void Confirm()
    {
        if (_family.SelectedItem is not FamilyOption family ||
            _venue.SelectedItem is not VenueOption venue)
        {
            MessageBox.Show(
                this,
                "请选择候选族和场地。",
                "快速批跑配置不完整",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            return;
        }

        Options = new QuickAlgorithmComparisonOptions(
            venue.Venue,
            family.Family,
            (int)_robotCount.Value,
            (int)_taskCount.Value,
            (int)_seed.Value,
            (int)_tickLimit.Value);
        DialogResult = DialogResult.OK;
        Close();
    }

    private static void ConfigureNumeric(
        NumericUpDown input,
        decimal minimum,
        decimal maximum,
        decimal value,
        string accessibleName)
    {
        input.Minimum = minimum;
        input.Maximum = maximum;
        input.Value = Math.Clamp(value, minimum, maximum);
        input.Dock = DockStyle.Fill;
        input.AccessibleName = accessibleName;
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
                Anchor = AnchorStyles.Left,
            },
            0,
            row);
        control.Margin = new Padding(0, 2, 0, 8);
        layout.Controls.Add(control, 1, row);
    }

    private sealed record FamilyOption(
        QuickAlgorithmFamily Family,
        string Label)
    {
        public override string ToString() => Label;
    }

    private sealed record VenueOption(
        ShowcaseVenue Venue,
        string Label)
    {
        public override string ToString() => Label;
    }
}
