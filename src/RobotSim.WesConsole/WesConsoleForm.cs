namespace RobotSim.WesConsole;

internal sealed class WesConsoleForm : Form
{
    private enum StatusTone
    {
        Success,
        Warning,
        Failure,
    }

    private const int MaxLogLines = 1_000;
    private const int MaxLogMessageCharacters = 4_096;
    private const string AtomicObservationFeature = "observation:atomic";
    private const string RobotWaitingFeature = "robots:waiting";
    private const string OutboxBackgroundFeature = "outbox:background";
    private const string SystemStatusFeature = "system:status";
    private const string RobotExecutionRetryFeature =
        "robots:executionRetry";
    private const string RobotDeadlockFeature = "robots:deadlock";
    private static readonly Color ShellColor = Color.FromArgb(241, 246, 252);
    private static readonly Color CardColor = Color.FromArgb(248, 251, 255);
    private static readonly Color AccentColor = Color.FromArgb(37, 99, 235);
    private static readonly Color SuccessColor = Color.FromArgb(22, 128, 87);
    private static readonly Color WarningColor = Color.FromArgb(198, 80, 34);
    private static readonly Color FailureColor = Color.FromArgb(190, 45, 45);

    private readonly TextBox _baseAddress = new();
    private readonly NumericUpDown _tcpPort = new();
    private readonly NumericUpDown _udpPort = new();
    private readonly TextBox _externalTaskId = new();
    private readonly ComboBox _pickupStation = new();
    private readonly ComboBox _dropStation = new();
    private readonly NumericUpDown _priority = new();
    private readonly Label _status = new();
    private readonly ToolTip _statusToolTip = new()
    {
        AutoPopDelay = 30_000,
        ReshowDelay = 250,
        ShowAlways = true,
    };
    private readonly RichTextBox _log = new();
    private readonly Label _logServerInstanceLabel = new();
    private readonly List<Button> _connectionButtons = new();
    private readonly List<Button> _taskActionButtons = new();
    private readonly List<Button> _observationActionButtons = new();
    private readonly TableLayoutPanel _rootLayout = new();
    private readonly TableLayoutPanel _topWorkspace = new();
    private Control _connectionGroup = null!;
    private Control _taskGroup = null!;
    private Button _checkConnectionButton = null!;
    private string? _verifiedEndpointSignature;
    private bool _narrowTopWorkspace;
    private readonly float _dpiScale;
    private string? _knownServerInstanceId;
    private bool _serverInstanceChanged;
    private int _logLineCount;
    private long _droppedLogLineCount;
    private bool _busy;
    private readonly CancellationTokenSource _lifetimeCancellation = new();
    private int _lifetimeState;

    public WesConsoleForm(WesConsoleOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        using (Graphics desktop = Graphics.FromHwnd(IntPtr.Zero))
        {
            _dpiScale = Math.Max(desktop.DpiX / 96f, 0.75f);
        }

        Text = "RCS WES 联调控制台";
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.None;
        BackColor = ShellColor;
        Font = new Font("Microsoft YaHei UI", 9f);
        ConfigureInitialBounds();

        _baseAddress.Text = options.BaseAddress.ToString();
        ConfigurePort(_tcpPort, options.TcpEventPort);
        ConfigurePort(_udpPort, options.UdpObservationPort);
        ConfigureStation(_pickupStation, "上料站", options.PickupStationId);
        ConfigureStation(_dropStation, "落货格口", options.DropStationId);
        _externalTaskId.Text = $"WES-{DateTime.Now:yyyyMMddHHmmss}";
        _externalTaskId.AccessibleDescription =
            "任务号属于当前服务实例";
        _priority.Minimum = 1;
        _priority.Maximum = 9;
        _priority.Value = 1;
        _priority.Width = 72;

        BuildLayout();
        WireEndpointValidation();
        ApplyConnectionGate();
        AppendLog("控制台已启动。RCS 侧需先启动 WES 接入端点。");
    }

    private void ConfigureInitialBounds()
    {
        Rectangle work = Screen.PrimaryScreen?.WorkingArea
            ?? new Rectangle(0, 0, 1280, 800);
        int clientWidth = Math.Min(
            Scale(1100),
            Math.Max(work.Width - Scale(24), Scale(720)));
        int clientHeight = Math.Min(
            Scale(760),
            Math.Max(work.Height - Scale(40), Scale(620)));
        ClientSize = new Size(clientWidth, clientHeight);
        MinimumSize = new Size(
            Math.Min(Scale(900), clientWidth),
            Math.Min(Scale(680), clientHeight));
    }

    private void BuildLayout()
    {
        _rootLayout.Dock = DockStyle.Fill;
        _rootLayout.ColumnCount = 1;
        _rootLayout.RowCount = 3;
        _rootLayout.Padding = new Padding(Scale(16));
        _rootLayout.BackColor = ShellColor;
        _rootLayout.ColumnStyles.Add(
            new ColumnStyle(SizeType.Percent, 100));
        _rootLayout.RowStyles.Add(
            new RowStyle(SizeType.Absolute, Scale(220)));
        _rootLayout.RowStyles.Add(
            new RowStyle(SizeType.Absolute, Scale(92)));
        _rootLayout.RowStyles.Add(
            new RowStyle(SizeType.Percent, 100));

        _topWorkspace.Dock = DockStyle.Fill;
        _topWorkspace.BackColor = ShellColor;
        _topWorkspace.Margin = Padding.Empty;
        _connectionGroup = BuildConnectionGroup();
        _taskGroup = BuildTaskGroup();
        _topWorkspace.Controls.Add(_connectionGroup);
        _topWorkspace.Controls.Add(_taskGroup);

        _rootLayout.Controls.Add(_topWorkspace, 0, 0);
        _rootLayout.Controls.Add(BuildVerificationGroup(), 0, 1);
        _rootLayout.Controls.Add(BuildLogGroup(), 0, 2);
        Controls.Add(_rootLayout);

        LayoutTopWorkspace(force: true);
        Resize += (_, _) => LayoutTopWorkspace(force: false);
    }

    private void LayoutTopWorkspace(bool force)
    {
        bool narrow = ClientSize.Width < Scale(980);
        if (!force && narrow == _narrowTopWorkspace)
        {
            return;
        }

        _narrowTopWorkspace = narrow;
        _topWorkspace.SuspendLayout();
        _topWorkspace.ColumnStyles.Clear();
        _topWorkspace.RowStyles.Clear();
        _topWorkspace.ColumnCount = narrow ? 1 : 2;
        _topWorkspace.RowCount = narrow ? 2 : 1;
        for (int index = 0; index < _topWorkspace.ColumnCount; index++)
        {
            _topWorkspace.ColumnStyles.Add(
                new ColumnStyle(SizeType.Percent, 100f));
        }

        for (int index = 0; index < _topWorkspace.RowCount; index++)
        {
            _topWorkspace.RowStyles.Add(
                new RowStyle(SizeType.Percent, 100f));
        }

        _topWorkspace.SetCellPosition(
            _connectionGroup,
            new TableLayoutPanelCellPosition(0, 0));
        _topWorkspace.SetCellPosition(
            _taskGroup,
            narrow
                ? new TableLayoutPanelCellPosition(0, 1)
                : new TableLayoutPanelCellPosition(1, 0));
        _rootLayout.RowStyles[0].Height = Scale(narrow ? 410 : 220);
        _topWorkspace.ResumeLayout(performLayout: true);
    }

    private Control BuildConnectionGroup()
    {
        var group = CreateGroup("RCS 接入端点", "外部客户端进程 · 不直接访问仿真状态");
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 4,
            RowCount = 2,
            Padding = new Padding(Scale(8)),
            BackColor = CardColor,
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 58));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 18));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 18));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 112));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, Scale(62)));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        _baseAddress.Dock = DockStyle.Fill;
        _baseAddress.Margin = new Padding(0, Scale(3), Scale(8), Scale(3));
        _baseAddress.AccessibleName = "RCS 地址";

        _tcpPort.Dock = DockStyle.Fill;
        _tcpPort.Margin = new Padding(0, Scale(3), Scale(8), Scale(3));
        _tcpPort.AccessibleName = "TCP 事件端口";
        _udpPort.Dock = DockStyle.Fill;
        _udpPort.Margin = new Padding(0, Scale(3), Scale(8), Scale(3));
        _udpPort.AccessibleName = "UDP 观测端口";

        layout.Controls.Add(WrapField("RCS HTTP 地址", _baseAddress), 0, 0);
        layout.Controls.Add(WrapField("TCP 事件端口", _tcpPort), 1, 0);
        layout.Controls.Add(WrapField("UDP 观测端口", _udpPort), 2, 0);
        _checkConnectionButton = CreateButton("检查连接", primary: true);
        _connectionButtons.Add(_checkConnectionButton);
        _checkConnectionButton.Dock = DockStyle.Fill;
        _checkConnectionButton.Margin =
            new Padding(0, Scale(3), 0, Scale(3));
        _checkConnectionButton.Click += (_, _) =>
            RunBusyAndObserve(CheckConnectionAsync);
        layout.Controls.Add(_checkConnectionButton, 3, 0);

        _status.Dock = DockStyle.Fill;
        _status.TextAlign = ContentAlignment.MiddleLeft;
        _status.Padding = new Padding(Scale(4), 0, 0, 0);
        _status.Text = "状态：尚未连接";
        _status.ForeColor = Color.FromArgb(82, 96, 116);
        _status.AutoEllipsis = true;
        _status.AccessibleName = "WES 连接状态";
        _status.AccessibleDescription = _status.Text;
        layout.Controls.Add(_status, 0, 1);
        layout.SetColumnSpan(_status, 4);

        group.Controls.Add(layout);
        return group;
    }

    private Control BuildTaskGroup()
    {
        var group = CreateGroup("任务下发", "创建、查询和取消外部任务");
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 4,
            RowCount = 3,
            Padding = new Padding(Scale(8)),
            BackColor = CardColor,
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 35));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 20));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 20));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 88));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, Scale(62)));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, Scale(50)));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        _externalTaskId.Dock = DockStyle.Fill;
        _externalTaskId.Margin =
            new Padding(0, Scale(3), Scale(8), Scale(3));
        _externalTaskId.AccessibleName = "WES 外部任务编号";
        _pickupStation.Dock = DockStyle.Fill;
        _pickupStation.Margin =
            new Padding(0, Scale(3), Scale(8), Scale(3));
        _dropStation.Dock = DockStyle.Fill;
        _dropStation.Margin =
            new Padding(0, Scale(3), Scale(8), Scale(3));
        _priority.Dock = DockStyle.Fill;
        _priority.Margin =
            new Padding(0, Scale(3), 0, Scale(3));
        _priority.AccessibleName = "任务优先级";

        layout.Controls.Add(WrapField("外部任务编号", _externalTaskId), 0, 0);
        layout.Controls.Add(WrapField("上料站", _pickupStation), 1, 0);
        layout.Controls.Add(WrapField("落货格口", _dropStation), 2, 0);
        layout.Controls.Add(WrapField("优先级", _priority), 3, 0);

        var actions = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            Padding = new Padding(0, Scale(3), 0, Scale(3)),
            BackColor = CardColor,
        };
        Button create = CreateButton("创建任务", primary: true);
        Button query = CreateButton("查询任务");
        Button cancel = CreateButton("取消任务");
        _taskActionButtons.AddRange(new[] { create, query, cancel });
        cancel.ForeColor = FailureColor;
        cancel.FlatAppearance.BorderColor = FailureColor;
        create.Click += (_, _) => RunBusyAndObserve(CreateTaskAsync);
        query.Click += (_, _) => RunBusyAndObserve(QueryTaskAsync);
        cancel.Click += (_, _) => RunBusyAndObserve(CancelTaskAsync);
        actions.Controls.Add(create);
        actions.Controls.Add(query);
        actions.Controls.Add(cancel);
        layout.Controls.Add(actions, 0, 1);
        layout.SetColumnSpan(actions, 4);

        var hint = new Label
        {
            Dock = DockStyle.Fill,
            Text =
                "RCS 启动示例：RobotSim.WinForms.exe --wes-loopback 5199 " +
                "--wes-tcp-events 5200 --wes-udp-observations 5201",
            TextAlign = ContentAlignment.MiddleLeft,
            ForeColor = Color.FromArgb(82, 96, 116),
            Padding = new Padding(Scale(4), 0, 0, 0),
        };
        layout.Controls.Add(hint, 0, 2);
        layout.SetColumnSpan(hint, 4);

        group.Controls.Add(layout);
        return group;
    }

    private Control BuildVerificationGroup()
    {
        var group = CreateGroup(
            "观测与自检",
            "机器人快照、TCP 事件、UDP 只读观测和端到端检查");
        var actions = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            Padding = new Padding(
                Scale(10),
                Scale(8),
                Scale(10),
                Scale(6)),
            BackColor = CardColor,
        };

        Button queryRobots = CreateButton("查询机器人快照");
        Button readTcp = CreateButton("读取 TCP 事件");
        Button probeUdp = CreateButton("抽查 UDP 观测");
        Button selfTest = CreateButton("运行端到端自检");
        _observationActionButtons.AddRange(
            new[] { queryRobots, readTcp, probeUdp, selfTest });
        queryRobots.TabIndex = 0;
        readTcp.TabIndex = 1;
        probeUdp.TabIndex = 2;
        selfTest.TabIndex = 3;
        queryRobots.Click += (_, _) =>
            RunBusyAndObserve(QueryRobotsAsync);
        readTcp.Click += (_, _) =>
            RunBusyAndObserve(ReadTcpEventsAsync);
        probeUdp.Click += (_, _) =>
            RunBusyAndObserve(ProbeUdpAsync);
        selfTest.Click += (_, _) =>
            RunBusyAndObserve(RunSelfTestAsync);
        actions.Controls.Add(queryRobots);
        actions.Controls.Add(readTcp);
        actions.Controls.Add(probeUdp);
        actions.Controls.Add(selfTest);

        group.Controls.Add(actions);
        return group;
    }

    private Control BuildLogGroup()
    {
        var group = CreateGroup("联调日志", "每次请求的实际结果");
        _log.Dock = DockStyle.Fill;
        _log.ReadOnly = true;
        _log.BackColor = Color.FromArgb(231, 238, 248);
        _log.BorderStyle = BorderStyle.None;
        _log.Font = new Font("Consolas", 9f);
        _log.MinimumSize = new Size(0, 120);
        _log.WordWrap = false;
        _log.ScrollBars = RichTextBoxScrollBars.ForcedBoth;
        _log.AccessibleName = "WES 联调日志";
        _log.AccessibleDescription =
            "保留最近 1000 条日志；超宽记录使用水平滚动，不自动换行";
        var host = new Panel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(Scale(8)),
            BackColor = CardColor,
        };
        host.Controls.Add(_log);
        _logServerInstanceLabel.AutoSize = false;
        _logServerInstanceLabel.Text = "服务实例：尚未连接";
        _logServerInstanceLabel.Dock = DockStyle.Top;
        _logServerInstanceLabel.AutoEllipsis = true;
        _logServerInstanceLabel.Padding =
            new Padding(Scale(4), 0, 0, Scale(2));
        _logServerInstanceLabel.ForeColor = Color.FromArgb(82, 96, 116);
        _logServerInstanceLabel.Font = new Font("Consolas", 8.5f);
        _logServerInstanceLabel.Height = Math.Max(
            TextRenderer.MeasureText(
                "服务实例：W",
                _logServerInstanceLabel.Font).Height + Scale(6),
            Scale(24));
        _logServerInstanceLabel.AccessibleName = "当前 WES 服务实例";
        host.Controls.Add(_logServerInstanceLabel);
        group.Controls.Add(host);
        return group;
    }

    private async Task CheckConnectionAsync()
    {
        _verifiedEndpointSignature = null;
        ApplyConnectionGate();
        using WesConsoleClient client = CreateClient();
        WesCapabilitiesView capabilities =
            await client.GetCapabilitiesAsync(_lifetimeCancellation.Token);
        if (IsDisposed)
        {
            return;
        }

        ObserveServerInstance(client.LastServerInstanceId);
        bool sceneGenerationSupported = capabilities.Features.Contains(
            "scene:generation",
            StringComparer.Ordinal);
        bool atomicObservationSupported = capabilities.Features.Contains(
            AtomicObservationFeature,
            StringComparer.Ordinal);
        bool robotWaitingSupported = capabilities.Features.Contains(
            RobotWaitingFeature,
            StringComparer.Ordinal);
        bool robotExecutionRetrySupported = capabilities.Features.Contains(
            RobotExecutionRetryFeature,
            StringComparer.Ordinal);
        bool robotDeadlockSupported = capabilities.Features.Contains(
            RobotDeadlockFeature,
            StringComparer.Ordinal);
        bool outboxBackgroundSupported = capabilities.Features.Contains(
            OutboxBackgroundFeature,
            StringComparer.Ordinal);
        bool systemStatusSupported = capabilities.Features.Contains(
            SystemStatusFeature,
            StringComparer.Ordinal);
        WesSystemStatusView? systemStatus = null;
        if (systemStatusSupported)
        {
            systemStatus = await client.GetSystemStatusAsync(
                _lifetimeCancellation.Token);
            if (IsDisposed)
            {
                return;
            }

            WesConsoleClient.ValidateSystemStatusMatchesCapabilities(
                systemStatus,
                capabilities);
        }

        string serverText = _knownServerInstanceId is { Length: > 8 } serverId
            ? $" · server {serverId[..8]}"
            : string.Empty;
        bool serviceHealthy =
            systemStatus is null
            || !systemStatus.BackgroundOutboxPumpSupported
            || systemStatus.BackgroundOutboxPumpRunning
                && systemStatus.BackgroundOutboxPumpLastError is null;
        SetStatus(
            $"状态：已连接 · {capabilities.Profile} · protocol " +
            $"{capabilities.MinProtocolVersion}–{capabilities.MaxProtocolVersion}" +
            serverText +
            (_serverInstanceChanged ? " · 服务器已重启" : string.Empty) +
            (!serviceHealthy ? " · 后台 pump 不健康" : string.Empty),
            _serverInstanceChanged || !serviceHealthy
                ? StatusTone.Warning
                : StatusTone.Success);
        AppendLog(
            $"{(serviceHealthy ? "PASS" : "WARN")}  连接 · " +
            $"{capabilities.Profile} · " +
            $"{capabilities.Features.Count} 项能力 · " +
            $"server {capabilities.ServerInstanceId}" +
            (sceneGenerationSupported ? " · scene:generation" : string.Empty) +
            (atomicObservationSupported
                ? " · observation:atomic"
                : string.Empty) +
            (robotWaitingSupported
                ? " · robots:waiting"
                : " · robots:waiting 未声明（旧服务兼容）") +
            (robotExecutionRetrySupported
                ? " · robots:executionRetry"
                : " · robots:executionRetry 旧服务兼容") +
            (robotDeadlockSupported
                ? " · robots:deadlock"
                : " · robots:deadlock 旧服务兼容") +
            (outboxBackgroundSupported
                ? " · outbox:background"
                : " · outbox:background 旧服务兼容") +
            (systemStatusSupported
                ? " · system:status" +
                  (systemStatus!.BackgroundOutboxPumpSupported
                      ? systemStatus.BackgroundOutboxPumpRunning
                          ? systemStatus.BackgroundOutboxPumpLastError is null
                              ? "（pump 运行）"
                              : "（pump 运行但存在最后错误）"
                          : "（pump 未运行）"
                      : "（无后台 pump）")
                : " · system:status 旧服务兼容"));
        _verifiedEndpointSignature = CurrentEndpointSignature();
        ApplyConnectionGate();
    }

    private async Task CreateTaskAsync()
    {
        string externalTaskId = _externalTaskId.Text.Trim();
        using WesConsoleClient client = CreateClient();
        WesCommandResponse result = await client.CreateTaskAsync(
            externalTaskId,
            SelectedStation(_pickupStation, "P1"),
            SelectedStation(_dropStation, "D1"),
            (int)_priority.Value,
            _lifetimeCancellation.Token);
        if (IsDisposed)
        {
            return;
        }

        AppendLog(
            $"{(result.Accepted ? "PASS" : "FAIL")}  创建任务 {externalTaskId} · " +
            $"{result.Code} · RCS {result.RcsTaskId ?? "-"}");
        MarkTaskContextCurrent();
        SetStatus(
            $"状态：创建受理 · {externalTaskId} → {result.RcsTaskId ?? "-"}",
            result.Accepted);
    }

    private async Task QueryTaskAsync()
    {
        string externalTaskId = _externalTaskId.Text.Trim();
        using WesConsoleClient client = CreateClient();
        WesTaskStateRead task = await client.QueryTaskAsync(
            externalTaskId,
            _lifetimeCancellation.Token);
        if (IsDisposed)
        {
            return;
        }

        string finishedText = task.FinishedSimTime is { } finished
            ? $"{finished:0.000}"
            : "-";
        string sceneText = task.SceneGeneration is { } scene
            ? $" · scene={scene}"
            : string.Empty;
        AppendLog(
            $"PASS  查询任务 {externalTaskId} · {task.RcsTaskId} · " +
            $"{task.State} · priority={task.Priority} · " +
            $"robot={task.AssignedRobotId ?? "-"}{sceneText}");
        MarkTaskContextCurrent();
        AppendLog(
            $"      {task.PickupStationId ?? "-"} → " +
            $"{task.DropStationId ?? "-"} · " +
            $"created={task.CreatedSimTime:0.000} · " +
            $"finished={finishedText}");
        if (task.FailureCode is not null)
        {
            string failureLabel = task.State == "Failed"
                ? "任务失败"
                : "最近失败原因";
            AppendLog(
                $"      {failureLabel} · " +
                $"{task.FailureCode} · " +
                $"{task.FailureDetail ?? "-"}");
        }

        if (task.ExecutionFailureCode is not null)
        {
            AppendLog(
                $"      执行失败 · {task.ExecutionFailureCode} · " +
                $"{task.ExecutionFailureDetail ?? "-"}");
        }

        SetStatus($"状态：{externalTaskId} · {task.State}", connected: true);
    }

    private async Task CancelTaskAsync()
    {
        string externalTaskId = _externalTaskId.Text.Trim();
        using WesConsoleClient client = CreateClient();
        WesCommandResponse result =
            await client.CancelTaskAsync(
                externalTaskId,
                _lifetimeCancellation.Token);
        if (IsDisposed)
        {
            return;
        }

        AppendLog(
            $"{(result.Accepted ? "PASS" : "FAIL")}  取消任务 {externalTaskId} · " +
            result.Code);
        MarkTaskContextCurrent();
        SetStatus(
            $"状态：取消已受理 · {externalTaskId}",
            result.Accepted);
    }

    private async Task ReadTcpEventsAsync()
    {
        using WesConsoleClient client = CreateClient();
        WesTcpEventInspection events =
            await client.ReadTcpEventsAsync(
                cursor: 0,
                cancellationToken: _lifetimeCancellation.Token);
        if (IsDisposed)
        {
            return;
        }

        AppendLog(
            $"{(events.Status == "OK" ? "PASS" : "FAIL")}  TCP 事件 · " +
            $"status={events.Status} · events={events.EventCount} · " +
            $"latest={events.LatestSequence}");
        SetStatus(
            $"状态：TCP {events.Status} · {events.EventCount} 条事件",
            events.Status == "OK");
    }

    private async Task QueryRobotsAsync()
    {
        using WesConsoleClient client = CreateClient();
        IReadOnlyList<WesRobotStateRead> robots =
            await client.QueryRobotSnapshotAsync(
                _lifetimeCancellation.Token);
        if (IsDisposed)
        {
            return;
        }

        string sceneText =
            robots.FirstOrDefault()?.SceneGeneration is { } generation
                ? $" · scene {generation}"
                : string.Empty;
        AppendLog($"PASS  机器人快照 · {robots.Count} 台{sceneText}");
        foreach (WesRobotStateRead robot in robots)
        {
            string cellText = robot.IsCellValid
                ? $"({robot.CellRow},{robot.CellColumn})"
                : "—（位姿无效）";
            AppendLog(
                $"      {robot.RobotId} · {robot.State} · " +
                $"cell={cellText} · " +
                $"pose=({robot.XMeters:0.00},{robot.YMeters:0.00}," +
                $"{robot.ThetaRadians:0.000}) · speed={robot.SpeedMps:0.00} · " +
                $"task={robot.CurrentTaskId ?? "-"} · seq={robot.Sequence} · " +
                $"t={robot.SampleSimTime:0.000}" +
                (robot.IsExecutionRetryExhausted
                    ? " · 执行重试已耗尽"
                    : string.Empty) +
                FormatWaitMetadata(
                    robot.BlockingRobotId,
                    robot.WaitingSinceTick,
                    robot.BlockedCellRow,
                    robot.BlockedCellColumn,
                    robot.BlockedSinceTick,
                    robot.SampleTick) +
                FormatDeadlockMetadata(robot));
        }

        SetStatus(
            $"状态：机器人快照 {robots.Count} 台 · 结构校验通过",
            connected: true);
    }

    private async Task ProbeUdpAsync()
    {
        using WesConsoleClient client = CreateClient();
        WesUdpRobotObservation? observation =
            await client.ProbeUdpObservationAsync(
                TimeSpan.FromSeconds(2),
                _lifetimeCancellation.Token);
        if (IsDisposed)
        {
            return;
        }

        if (observation is null)
        {
            AppendLog("FAIL  UDP 抽查 · 未收到合法 robotObservation");
            SetStatus("状态：UDP 未收到观测", connected: false);
            return;
        }

        AppendLog(
            $"PASS  UDP · {observation.RobotId} · " +
            $"x={observation.XMeters:0.00} y={observation.YMeters:0.00} " +
            $"validCell={observation.HasValidCell.ToString().ToLowerInvariant()} " +
            $"sequence={observation.Sequence}" +
            FormatWaitMetadata(
                observation.BlockingRobotId,
                observation.WaitingSinceTick,
                observation.BlockedCellRow,
                observation.BlockedCellColumn,
                observation.BlockedSinceTick,
                observation.SampleTick));
        SetStatus(
            $"状态：UDP 收到 {observation.RobotId} · seq {observation.Sequence}",
            connected: true);
    }

    private static string FormatWaitMetadata(
        string? blockingRobotId,
        long? waitingSinceTick,
        int? blockedCellRow,
        int? blockedCellColumn,
        long? blockedSinceTick,
        long? sampleTick)
    {
        var parts = new List<string>(4);
        if (blockingRobotId is not null)
        {
            parts.Add($"blocker={blockingRobotId}");
        }

        if (waitingSinceTick is { } waitingSince)
        {
            parts.Add($"waitSince={waitingSince}");
        }

        if (blockedCellRow is { } row &&
            blockedCellColumn is { } column)
        {
            parts.Add($"blockedCell=({row},{column})");
        }

        if (blockedSinceTick is { } blockedSince)
        {
            parts.Add($"blockedSince={blockedSince}");
        }

        if (sampleTick is { } sample)
        {
            parts.Add($"sampleTick={sample}");
        }

        return parts.Count == 0
            ? string.Empty
            : $" · {string.Join(" · ", parts)}";
    }

    private static string FormatDeadlockMetadata(WesRobotStateRead robot)
    {
        if (!robot.HasDeadlockRetreat)
        {
            return string.Empty;
        }

        string step = robot.DeadlockRetreatStepRow is { } stepRow &&
                      robot.DeadlockRetreatStepColumn is { } stepColumn
            ? $"({stepRow},{stepColumn})"
            : "未解析";
        string reason = robot.DeadlockVictimReason ?? "未记录";
        if (reason.Length > 120)
        {
            reason = reason[..119] + "…";
        }

        return
            $" · 死锁退让→({robot.DeadlockRetreatTargetRow}," +
            $"{robot.DeadlockRetreatTargetColumn}) · 下一步 {step}" +
            $" · {reason}";
    }

    private async Task RunSelfTestAsync()
    {
        using WesConsoleClient client = CreateClient();
        IReadOnlyList<WesSelfTestCheck> checks =
            await client.RunSelfTestAsync(
                SelectedStation(_pickupStation, "P1"),
                SelectedStation(_dropStation, "D1"),
                _lifetimeCancellation.Token);
        if (IsDisposed)
        {
            return;
        }

        ObserveServerInstance(client.LastServerInstanceId);
        foreach (WesSelfTestCheck check in
                 WesSelfTestPresentation.ForDisplay(checks))
        {
            string result = check.Passed
                ? "PASS"
                : check.Retryable
                    ? "RETRY"
                    : "FAIL";
            AppendLog(
                $"{result}  {check.Name} · {check.Detail}");
        }

        int passed = checks.Count(check => check.Passed);
        int retryable = checks.Count(check =>
            !check.Passed && check.Retryable);
        int hardFailures = checks.Count(check =>
            !check.Passed && !check.Retryable);
        SetStatus(
            $"状态：自检 {passed}/{checks.Count} 通过" +
            (hardFailures > 0
                ? $" · {hardFailures} 项失败"
                : string.Empty) +
            (retryable > 0 ? $" · {retryable} 项可重试" : string.Empty) +
            (_serverInstanceChanged ? " · 服务器已重启" : string.Empty),
            passed == checks.Count
                ? StatusTone.Success
                : hardFailures > 0
                    ? StatusTone.Failure
                    : StatusTone.Warning);
    }

    private void RunBusyAndObserve(Func<Task> action)
    {
        _ = RunBusyAndObserveAsync(action);
    }

    private void WireEndpointValidation()
    {
        _baseAddress.TextChanged += (_, _) => InvalidateConnectionOnEdit();
        _tcpPort.ValueChanged += (_, _) => InvalidateConnectionOnEdit();
        _udpPort.ValueChanged += (_, _) => InvalidateConnectionOnEdit();
    }

    private void InvalidateConnectionOnEdit()
    {
        if (_verifiedEndpointSignature is null)
        {
            return;
        }

        _verifiedEndpointSignature = null;
        SetStatus(
            "状态：端点已修改，请重新检查连接",
            StatusTone.Warning);
        ApplyConnectionGate();
    }

    private string CurrentEndpointSignature() =>
        $"{_baseAddress.Text.Trim()}\u001f{_tcpPort.Value}\u001f{_udpPort.Value}";

    private void ApplyConnectionGate()
    {
        bool connected =
            !_busy
            && _verifiedEndpointSignature is not null
            && string.Equals(
                _verifiedEndpointSignature,
                CurrentEndpointSignature(),
                StringComparison.Ordinal);
        foreach (Button button in _connectionButtons)
        {
            button.Enabled = !_busy;
        }

        foreach (Button button in _taskActionButtons)
        {
            button.Enabled = connected;
        }

        foreach (Button button in _observationActionButtons)
        {
            button.Enabled = connected;
        }
    }

    private async Task RunBusyAndObserveAsync(Func<Task> action)
    {
        try
        {
            await RunBusyAsync(action);
        }
        catch (Exception ex)
        {
            if (!IsDisposed && !_lifetimeCancellation.IsCancellationRequested)
            {
                try
                {
                    AppendLog(
                        $"FAIL  未处理操作异常 {ex.GetType().Name}: {ex.Message}");
                    SetStatus(
                        $"状态：操作异常 · {ex.Message}",
                        StatusTone.Failure);
                }
                catch (Exception feedbackFailure)
                {
                    System.Diagnostics.Debug.WriteLine(
                        $"WES 联调操作异常：" +
                        $"{ex.GetType().Name}: {ex.Message} | " +
                        $"{feedbackFailure.GetType().Name}: " +
                        feedbackFailure.Message);
                }
            }
        }
    }

    private async Task RunBusyAsync(Func<Task> action)
    {
        if (_busy)
        {
            return;
        }

        try
        {
            SetBusy(true);
            await action();
        }
        catch (Exception ex)
        {
            if (!IsDisposed && !_lifetimeCancellation.IsCancellationRequested)
            {
                AppendLog($"FAIL  {ex.GetType().Name}: {ex.Message}");
                SetStatus($"状态：操作失败 · {ex.Message}", connected: false);
            }
        }
        finally
        {
            if (!IsDisposed)
            {
                SetBusy(false);
            }
            else
            {
                _busy = false;
                DisposeLifetimeCancellation();
            }
        }
    }

    private void ObserveServerInstance(string? serverInstanceId)
    {
        if (string.IsNullOrWhiteSpace(serverInstanceId) ||
            string.Equals(
                serverInstanceId,
                _knownServerInstanceId,
                StringComparison.Ordinal))
        {
            return;
        }

        if (_knownServerInstanceId is not null)
        {
            _serverInstanceChanged = true;
            _externalTaskId.BackColor = Color.FromArgb(255, 244, 225);
            _externalTaskId.AccessibleDescription =
                "任务号与已有日志来自上一服务实例，仅作历史追溯";
            _logServerInstanceLabel.ForeColor = Color.FromArgb(198, 80, 34);
            AppendLog(
                $"========== 服务实例 {serverInstanceId} ==========");
            AppendLog(
                $"警示  服务实例已变化 · {_knownServerInstanceId} → " +
                $"{serverInstanceId} · 已重新加载能力 · " +
                "旧任务号与日志仅代表上一实例历史");
        }
        else
        {
            AppendLog($"实例  当前服务 {serverInstanceId}");
        }

        _knownServerInstanceId = serverInstanceId;
        _logServerInstanceLabel.Text = $"当前服务实例：{serverInstanceId}";
        _logServerInstanceLabel.AccessibleDescription =
            _serverInstanceChanged
                ? "已切换到新服务实例，旧日志保留为历史"
                : "当前连接的服务实例";
        _log.AccessibleDescription =
            $"日志按服务实例分段，当前实例 {serverInstanceId}";
        UpdateLogAccessibleName();
    }

    private void UpdateLogAccessibleName()
    {
        string instanceText = _knownServerInstanceId is null
            ? string.Empty
            : $"，当前实例 {_knownServerInstanceId}";
        _log.AccessibleName = _droppedLogLineCount > 0
            ? $"WES 联调日志，最近 {_logLineCount} 条，已淘汰 " +
              $"{_droppedLogLineCount} 条{instanceText}"
            : $"WES 联调日志，最近 {_logLineCount} 条{instanceText}";
    }

    private void MarkTaskContextCurrent()
    {
        _serverInstanceChanged = false;
        _externalTaskId.BackColor = CardColor;
        _externalTaskId.AccessibleDescription =
            "任务号属于当前服务实例";
        _logServerInstanceLabel.ForeColor = Color.FromArgb(82, 96, 116);
        _logServerInstanceLabel.AccessibleDescription =
            "当前任务上下文属于当前服务实例";
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            CancelLifetime();
            _statusToolTip.Dispose();
            if (!_busy)
            {
                DisposeLifetimeCancellation();
            }
        }

        base.Dispose(disposing);
    }

    private void CancelLifetime()
    {
        if (Volatile.Read(ref _lifetimeState) == 0 &&
            Interlocked.CompareExchange(ref _lifetimeState, 1, 0) == 0)
        {
            _lifetimeCancellation.Cancel();
        }
    }

    private void DisposeLifetimeCancellation()
    {
        if (Interlocked.Exchange(ref _lifetimeState, 2) != 2)
        {
            _lifetimeCancellation.Dispose();
        }
    }

    private WesConsoleClient CreateClient() =>
        new(
            ParseBaseAddress(),
            (int)_tcpPort.Value,
            (int)_udpPort.Value);

    private Uri ParseBaseAddress()
    {
        if (!Uri.TryCreate(
                _baseAddress.Text.Trim(),
                UriKind.Absolute,
                out Uri? result)
            || result.Scheme is not ("http" or "https"))
        {
            throw new InvalidOperationException("RCS 地址必须是有效的 HTTP(S) URI。");
        }

        return result;
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        _baseAddress.Enabled = !busy;
        _tcpPort.Enabled = !busy;
        _udpPort.Enabled = !busy;
        _externalTaskId.Enabled = !busy;
        _pickupStation.Enabled = !busy;
        _dropStation.Enabled = !busy;
        _priority.Enabled = !busy;
        ApplyConnectionGate();
        UseWaitCursor = busy;
    }

    private void SetStatus(string text, bool connected)
    {
        SetStatus(
            text,
            connected ? StatusTone.Success : StatusTone.Failure);
    }

    private void SetStatus(string text, StatusTone tone)
    {
        _status.Text = text;
        _status.ForeColor = tone switch
        {
            StatusTone.Success => SuccessColor,
            StatusTone.Warning => WarningColor,
            _ => FailureColor,
        };
        string bounded = text.Length <= 4_096
            ? text
            : $"{text[..4_095]}…";
        string toneText = tone switch
        {
            StatusTone.Success => "成功",
            StatusTone.Warning => "警示",
            _ => "失败",
        };
        _status.AccessibleDescription = $"{toneText}：{bounded}";
        _statusToolTip.SetToolTip(_status, bounded);
    }

    private void AppendLog(string text)
    {
        string normalized = string.IsNullOrWhiteSpace(text)
            ? "空日志消息"
            : text
                .Replace('\r', ' ')
                .Replace('\n', ' ')
                .Trim();
        if (normalized.Length > MaxLogMessageCharacters)
        {
            normalized =
                $"{normalized[..(MaxLogMessageCharacters - 1)]}…";
        }

        _log.AppendText(
            $"[{DateTime.Now:HH:mm:ss}] {normalized}{Environment.NewLine}");
        _logLineCount++;
        while (_logLineCount > MaxLogLines)
        {
            int removeCount = _logLineCount - MaxLogLines;
            int firstKeptCharacter = _log.GetFirstCharIndexFromLine(removeCount);
            if (firstKeptCharacter <= 0)
            {
                break;
            }

            _log.Select(0, firstKeptCharacter);
            _log.SelectedText = string.Empty;
            _logLineCount -= removeCount;
            _droppedLogLineCount =
                _droppedLogLineCount <= long.MaxValue - removeCount
                    ? _droppedLogLineCount + removeCount
                    : long.MaxValue;
        }

        UpdateLogAccessibleName();
        int lastLineStart = _log.GetFirstCharIndexFromLine(
            Math.Max(0, _logLineCount - 1));
        _log.SelectionStart = lastLineStart < 0
            ? _log.TextLength
            : lastLineStart;
        _log.SelectionLength = 0;
        _log.ScrollToCaret();
    }

    private GroupBox CreateGroup(string title, string subtitle)
    {
        var group = new GroupBox
        {
            Text = $"{title}    {subtitle}",
            Dock = DockStyle.Fill,
            ForeColor = Color.FromArgb(33, 55, 82),
            BackColor = CardColor,
            Padding = new Padding(Scale(8)),
            Margin = new Padding(0, 0, Scale(10), 0),
        };
        return group;
    }

    private Button CreateButton(string text, bool primary = false)
    {
        var button = new Button
        {
            Text = text,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Height = Scale(36),
            MinimumSize = new Size(Scale(102), Scale(36)),
            FlatStyle = FlatStyle.Flat,
            BackColor = primary ? AccentColor : Color.White,
            ForeColor = primary ? Color.White : Color.FromArgb(33, 55, 82),
            Cursor = Cursors.Hand,
            Margin = new Padding(0, 0, 10, 0),
        };
        button.FlatAppearance.BorderColor =
            primary ? AccentColor : Color.FromArgb(176, 192, 213);
        return button;
    }

    private Control WrapField(string label, Control input)
    {
        var panel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            RowCount = 2,
            ColumnCount = 1,
            Margin = Padding.Empty,
            BackColor = CardColor,
        };
        int labelHeight =
            TextRenderer.MeasureText(label, Font).Height + Scale(4);
        panel.RowStyles.Add(
            new RowStyle(SizeType.Absolute, labelHeight));
        panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        panel.Controls.Add(new Label
        {
            Text = label,
            Dock = DockStyle.Fill,
            ForeColor = Color.FromArgb(82, 96, 116),
            Margin = Padding.Empty,
        }, 0, 0);
        panel.Controls.Add(input, 0, 1);
        return panel;
    }

    private int Scale(int designPixels) =>
        Math.Max(1, (int)Math.Round(designPixels * _dpiScale));

    private static void ConfigurePort(NumericUpDown input, int value)
    {
        input.Minimum = 1;
        input.Maximum = 65535;
        input.Value = value;
        input.ThousandsSeparator = false;
    }

    private static void ConfigureStation(
        ComboBox input,
        string accessibleName,
        string value)
    {
        input.DropDownStyle = ComboBoxStyle.DropDown;
        input.AccessibleName = accessibleName;
        input.Items.Add(value);
        input.Text = value;
    }

    private static string SelectedStation(ComboBox input, string fallback)
    {
        string value = input.Text.Trim();
        return value.Length == 0 ? fallback : value;
    }
}
