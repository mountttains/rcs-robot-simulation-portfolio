using RobotSim.Core.Adapters.Wes;
using RobotSim.WinForms.Controls;
using RobotSim.WinForms.Simulation;

namespace RobotSim.WinForms.Forms;

/// <summary>
/// WES DevelopmentLoopback 的人工联调页。页面只操作本机回环会话和协议自检，
/// 不代表 TLS、OIDC、mTLS、gRPC 或共享网络接入已经实现。
/// </summary>
internal sealed class WesConsolePage : UserControl
{
    private readonly WesDevelopmentLoopbackSession _session;
    private readonly FlowLayoutPanel _stack = new();
    private readonly Label _status = new();
    private readonly Label _verification = new();
    private readonly RichTextBox _log = new();
    private readonly NumericUpDown _httpPort = CreatePortInput("HTTP 端口", 5199);
    private readonly NumericUpDown _tcpPort = CreatePortInput("TCP 事件端口", 5200);
    private readonly NumericUpDown _udpPort = CreatePortInput("UDP 观测目标端口", 5201);
    private readonly TextBox _externalTaskId = new();
    private readonly ComboBox _pickupStation = new();
    private readonly ComboBox _dropStation = new();
    private readonly NumericUpDown _priority = new();
    private readonly Label _manualStatus = new();
    private readonly UiButton _startButton = new();
    private readonly UiButton _stopButton = new();
    private readonly UiButton _createTaskButton = new();
    private readonly UiButton _queryTaskButton = new();
    private readonly UiButton _cancelTaskButton = new();
    private readonly UiButton _selfTestButton = new();
    private readonly UiButton _readEventsButton = new();
    private readonly UiButton _udpProbeButton = new();
    private readonly System.Windows.Forms.Timer _statusTimer = new() { Interval = 1000 };
    private bool _busy;

    public WesConsolePage(WesDevelopmentLoopbackSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        _session = session;
        Dock = DockStyle.Fill;
        BackColor = UiTheme.Shell;
        Padding = new Padding(
            UiTheme.Scale(20),
            UiTheme.Scale(14),
            UiTheme.Scale(20),
            UiTheme.Scale(14));

        BuildLayout();
        WireActions();
        session.StatusChanged += (_, _) => QueueStatusRefresh();
        _statusTimer.Tick += (_, _) => RefreshStatus();
        VisibleChanged += (_, _) =>
        {
            _statusTimer.Enabled = Visible;
            if (Visible)
            {
                RefreshStatus();
            }
        };
        RefreshStatus();
    }

    public void ConfigurePorts(int? httpPort, int? tcpPort, int? udpPort)
    {
        SetPort(_httpPort, httpPort);
        SetPort(_tcpPort, tcpPort);
        SetPort(_udpPort, udpPort);
    }

    public async Task StartConfiguredEndpointsAsync(
        CancellationToken cancellationToken = default)
    {
        await StartAsync(
            new WesLoopbackEndpointOptions(
                (int)_httpPort.Value,
                (int)_tcpPort.Value,
                (int)_udpPort.Value),
            cancellationToken);
    }

    public async Task RunSelfTestAsync(CancellationToken cancellationToken = default)
    {
        if (_busy)
        {
            return;
        }

        SetBusy(true);
        _log.Clear();
        AppendLog("开始 HTTP/TCP/UDP 回环自检。");
        try
        {
            IReadOnlyList<WesSelfTestCheck> checks =
                await _session.RunSelfTestAsync(cancellationToken);
            int passed = 0;
            foreach (WesSelfTestCheck check in checks)
            {
                if (check.Passed)
                {
                    passed++;
                }

                AppendLog(
                    $"{(check.Passed ? "PASS" : "FAIL")}  {check.Name}  {check.Detail}");
            }

            _verification.Text =
                $"最近自检：{passed}/{checks.Count} 通过 · " +
                $"{(passed == checks.Count ? "全部通过" : "存在失败项")}";
            _verification.ForeColor =
                passed == checks.Count ? UiTheme.StateMoving : UiTheme.StateFault;
        }
        catch (Exception ex)
        {
            AppendLog($"FAIL  自检异常  {ex.GetType().Name}: {ex.Message}");
            _verification.Text = "最近自检：执行失败";
            _verification.ForeColor = UiTheme.StateFault;
        }
        finally
        {
            SetBusy(false);
            RefreshStatus();
        }
    }

    public async Task ProbeUdpAsync(CancellationToken cancellationToken = default)
    {
        if (_busy)
        {
            return;
        }

        SetBusy(true);
        try
        {
            WesUdpRobotObservation? observation =
                await _session.ProbeUdpObservationAsync(cancellationToken);
            if (observation is null)
            {
                AppendLog("FAIL  UDP 抽查：未收到合法 robotObservation。");
                _verification.Text = "UDP 抽查：未收到观测";
                _verification.ForeColor = UiTheme.StateFault;
            }
            else
            {
                AppendLog(
                    $"PASS  UDP robotObservation · {observation.RobotId} · " +
                    $"x={observation.XMeters:0.00} y={observation.YMeters:0.00} " +
                    $"theta={observation.ThetaRadians:0.00} speed={observation.SpeedMps:0.00}");
                _verification.Text =
                    $"UDP 抽查：收到 {observation.RobotId} · sequence {observation.Sequence}";
                _verification.ForeColor = UiTheme.StateMoving;
            }
        }
        catch (Exception ex)
        {
            AppendLog($"FAIL  UDP 抽查异常  {ex.GetType().Name}: {ex.Message}");
            _verification.Text = "UDP 抽查：执行失败";
            _verification.ForeColor = UiTheme.StateFault;
        }
        finally
        {
            SetBusy(false);
            RefreshStatus();
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _statusTimer.Dispose();
        }

        base.Dispose(disposing);
    }

    private void BuildLayout()
    {
        _stack.Dock = DockStyle.Fill;
        _stack.FlowDirection = FlowDirection.TopDown;
        _stack.WrapContents = false;
        _stack.AutoScroll = true;
        _stack.BackColor = UiTheme.Shell;
        _stack.Padding = Padding.Empty;

        CardPanel overview = new("WES 开发联调", "DevelopmentLoopback · 仅本机回环")
        {
            Height = UiTheme.Scale(190),
            Margin = new Padding(0, 0, 0, UiTheme.Scale(12)),
        };
        _status.AutoSize = false;
        _status.Dock = DockStyle.Fill;
        _status.Font = UiTheme.FontBody;
        _status.ForeColor = UiTheme.TextPrimary;
        _status.BackColor = UiTheme.Card;
        _status.Padding = new Padding(UiTheme.Scale(4));
        _status.AccessibleName = "WES 回环状态";
        overview.AddContent(_status);

        CardPanel endpoints = new("端点配置", "HTTP 与 TCP 监听；UDP 为 RCS→WES 发布目标")
        {
            Height = UiTheme.Scale(225),
            Margin = new Padding(0, 0, 0, UiTheme.Scale(12)),
        };
        var endpointBody = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            BackColor = UiTheme.Card,
            Padding = Padding.Empty,
        };
        var fields = new FlowLayoutPanel
        {
            AutoSize = true,
            WrapContents = true,
            BackColor = UiTheme.Card,
            Margin = Padding.Empty,
        };
        fields.Controls.Add(CreatePortField("HTTP", _httpPort));
        fields.Controls.Add(CreatePortField("TCP", _tcpPort));
        fields.Controls.Add(CreatePortField("UDP", _udpPort));
        endpointBody.Controls.Add(fields);

        var endpointActions = new FlowLayoutPanel
        {
            AutoSize = true,
            WrapContents = true,
            BackColor = UiTheme.Card,
            Margin = new Padding(0, UiTheme.Scale(8), 0, 0),
        };
        StyleButton(_startButton, "启动回环", UiButtonVariant.Primary, 94);
        StyleButton(_stopButton, "停止回环", UiButtonVariant.Danger, 94);
        _startButton.AccessibleName = "启动 WES 回环端点";
        _stopButton.AccessibleName = "停止 WES 回环端点";
        endpointActions.Controls.Add(_startButton);
        endpointActions.Controls.Add(_stopButton);
        endpointBody.Controls.Add(endpointActions);

        var truth = new Label
        {
            AutoSize = false,
            Height = UiTheme.Scale(54),
            Width = UiTheme.Scale(900),
            Font = UiTheme.FontSmall,
            ForeColor = UiTheme.TextMuted,
            BackColor = UiTheme.Card,
            Text =
                "已实现：HTTP 任务链、TCP 游标事件与 ACK、UDP robotObservation 发布。\r\n" +
                "未实现：TLS/OIDC/mTLS、共享网络匿名写、gRPC、生产持久介质。ADR-0010 仍为 Proposed。",
        };
        endpointBody.Controls.Add(truth);
        endpointBody.Resize += (_, _) =>
        {
            truth.Width = Math.Max(
                endpointBody.ClientSize.Width - endpointBody.Padding.Horizontal,
                UiTheme.Scale(320));
        };
        endpoints.AddContent(endpointBody);

        CardPanel taskOperations = new("任务操作", "从 WES 外部标识创建、查询和取消 RCS 任务")
        {
            Height = UiTheme.Scale(285),
            Margin = new Padding(0, 0, 0, UiTheme.Scale(12)),
        };
        var taskBody = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            RowCount = 4,
            ColumnCount = 1,
            BackColor = UiTheme.Card,
            Padding = Padding.Empty,
        };
        taskBody.RowStyles.Add(new RowStyle(SizeType.Absolute, UiTheme.Scale(58)));
        taskBody.RowStyles.Add(new RowStyle(SizeType.Absolute, UiTheme.Scale(48)));
        taskBody.RowStyles.Add(new RowStyle(SizeType.Absolute, UiTheme.Scale(44)));
        taskBody.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var taskFields = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            WrapContents = true,
            BackColor = UiTheme.Card,
            Margin = Padding.Empty,
        };
        _externalTaskId.Width = UiTheme.Scale(230);
        _externalTaskId.Font = UiTheme.FontBody;
        _externalTaskId.AccessibleName = "WES 外部任务编号";
        _externalTaskId.Text = $"UI-{DateTime.Now:yyyyMMddHHmmss}";
        _externalTaskId.Margin = new Padding(0, 0, UiTheme.Scale(12), UiTheme.Scale(8));

        ConfigureStationCombo(_pickupStation, "上料站", _session.PickupStationIds);
        ConfigureStationCombo(_dropStation, "落货格口", _session.DropStationIds);
        _priority.Minimum = 1;
        _priority.Maximum = 9;
        _priority.Value = 1;
        _priority.Width = UiTheme.Scale(64);
        _priority.Font = UiTheme.FontBody;
        _priority.AccessibleName = "任务优先级";
        _priority.Margin = new Padding(0, 0, UiTheme.Scale(12), UiTheme.Scale(8));
        taskFields.Controls.Add(CreateField("外部任务编号", _externalTaskId));
        taskFields.Controls.Add(CreateField("上料站", _pickupStation));
        taskFields.Controls.Add(CreateField("落货格口", _dropStation));
        taskFields.Controls.Add(CreateField("优先级", _priority));
        taskBody.Controls.Add(taskFields, 0, 0);

        var taskActions = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            WrapContents = true,
            BackColor = UiTheme.Card,
            Margin = Padding.Empty,
        };
        StyleButton(_createTaskButton, "创建任务", UiButtonVariant.Primary, 94);
        StyleButton(_queryTaskButton, "查询任务", UiButtonVariant.Secondary, 94);
        StyleButton(_cancelTaskButton, "取消任务", UiButtonVariant.Danger, 94);
        _createTaskButton.AccessibleName = "通过 WES 创建任务";
        _queryTaskButton.AccessibleName = "通过 WES 查询任务";
        _cancelTaskButton.AccessibleName = "通过 WES 取消任务";
        taskActions.Controls.Add(_createTaskButton);
        taskActions.Controls.Add(_queryTaskButton);
        taskActions.Controls.Add(_cancelTaskButton);
        taskBody.Controls.Add(taskActions, 0, 1);

        _manualStatus.AutoSize = false;
        _manualStatus.Dock = DockStyle.Fill;
        _manualStatus.Font = UiTheme.FontBody;
        _manualStatus.ForeColor = UiTheme.TextMuted;
        _manualStatus.BackColor = UiTheme.Card;
        _manualStatus.TextAlign = ContentAlignment.MiddleLeft;
        _manualStatus.AccessibleName = "WES 手工任务结果";
        taskBody.Controls.Add(_manualStatus, 0, 2);

        var taskHint = new Label
        {
            Dock = DockStyle.Fill,
            Font = UiTheme.FontSmall,
            ForeColor = UiTheme.TextMuted,
            BackColor = UiTheme.Card,
            Text =
                "写操作仍通过真实 HTTP 回环进入 WES 准入、幂等/outbox 与 Sorting 应用边界。\r\n" +
                "外部任务编号用于查询与取消；重复创建请使用页面自检验证幂等重放。",
        };
        taskBody.Controls.Add(taskHint, 0, 3);
        taskOperations.AddContent(taskBody);

        CardPanel verification = new("交互验证", "会创建并取消一个临时外部任务")
        {
            Height = UiTheme.Scale(470),
            Margin = Padding.Empty,
        };
        var verificationBody = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            RowCount = 3,
            ColumnCount = 1,
            BackColor = UiTheme.Card,
            Padding = Padding.Empty,
        };
        verificationBody.RowStyles.Add(new RowStyle(SizeType.Absolute, UiTheme.Scale(42)));
        verificationBody.RowStyles.Add(new RowStyle(SizeType.Absolute, UiTheme.Scale(43)));
        verificationBody.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var testActions = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            WrapContents = true,
            BackColor = UiTheme.Card,
            Margin = Padding.Empty,
        };
        StyleButton(_selfTestButton, "运行 HTTP/TCP/UDP 自检", UiButtonVariant.Primary, 190);
        StyleButton(_readEventsButton, "读取 TCP 事件", UiButtonVariant.Secondary, 120);
        StyleButton(_udpProbeButton, "抽查 UDP 观测", UiButtonVariant.Secondary, 124);
        _selfTestButton.AccessibleName = "运行 WES 回环自检";
        _readEventsButton.AccessibleName = "读取 WES TCP 可靠事件";
        _udpProbeButton.AccessibleName = "抽查 UDP robotObservation";
        testActions.Controls.Add(_selfTestButton);
        testActions.Controls.Add(_readEventsButton);
        testActions.Controls.Add(_udpProbeButton);
        verificationBody.Controls.Add(testActions, 0, 0);

        _verification.AutoSize = false;
        _verification.Dock = DockStyle.Fill;
        _verification.Font = UiTheme.FontBody;
        _verification.ForeColor = UiTheme.TextMuted;
        _verification.BackColor = UiTheme.Card;
        _verification.TextAlign = ContentAlignment.MiddleLeft;
        _verification.AccessibleName = "WES 最近自检结果";
        verificationBody.Controls.Add(_verification, 0, 1);

        _log.Dock = DockStyle.Fill;
        _log.ReadOnly = true;
        _log.BorderStyle = BorderStyle.FixedSingle;
        _log.BackColor = UiTheme.SurfaceHover;
        _log.ForeColor = UiTheme.TextPrimary;
        _log.Font = new Font("Consolas", 9f);
        _log.AccessibleName = "WES 联调日志";
        verificationBody.Controls.Add(_log, 0, 2);
        verification.AddContent(verificationBody);

        _stack.Controls.Add(overview);
        _stack.Controls.Add(endpoints);
        _stack.Controls.Add(taskOperations);
        _stack.Controls.Add(verification);
        _stack.Resize += (_, _) => LayoutCards();
        Controls.Add(_stack);
    }

    private void WireActions()
    {
        _startButton.Click += async (_, _) =>
        {
            await StartAsync(
                new WesLoopbackEndpointOptions(
                    (int)_httpPort.Value,
                    (int)_tcpPort.Value,
                    (int)_udpPort.Value));
        };
        _stopButton.Click += async (_, _) =>
        {
            if (_busy)
            {
                return;
            }

            SetBusy(true);
            try
            {
                await _session.StopAsync();
                AppendLog("WES DevelopmentLoopback 已停止。");
            }
            catch (Exception ex)
            {
                AppendLog($"停止失败：{ex.Message}");
            }
            finally
            {
                SetBusy(false);
                RefreshStatus();
            }
        };
        _selfTestButton.Click += async (_, _) => await RunSelfTestAsync();
        _readEventsButton.Click += async (_, _) => await ReadTcpEventsAsync();
        _udpProbeButton.Click += async (_, _) => await ProbeUdpAsync();
        _createTaskButton.Click += async (_, _) => await CreateManualTaskAsync();
        _queryTaskButton.Click += async (_, _) => await QueryManualTaskAsync();
        _cancelTaskButton.Click += async (_, _) => await CancelManualTaskAsync();
    }

    private async Task StartAsync(
        WesLoopbackEndpointOptions options,
        CancellationToken cancellationToken = default)
    {
        if (_busy)
        {
            return;
        }

        SetBusy(true);
        try
        {
            await _session.StartAsync(options, cancellationToken);
            AppendLog(
                $"WES DevelopmentLoopback 已启动 · HTTP {options.HttpPort} / " +
                $"TCP {options.TcpEventPort} / UDP {options.UdpObservationPort}");
        }
        catch (Exception ex)
        {
            AppendLog($"启动失败：{ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            SetBusy(false);
            RefreshStatus();
        }
    }

    private void RefreshStatus()
    {
        WesLoopbackSessionStatus status = _session.CaptureStatus();
        _status.Text =
            $"状态：{(status.IsRunning ? "运行中" : "未运行")}\r\n" +
            $"HTTP：{(status.HttpPort is { } http ? $"127.0.0.1:{http}" : "未启用")}\r\n" +
            $"TCP：{(status.TcpEventPort is { } tcp ? $"127.0.0.1:{tcp}" : "未启用")}\r\n" +
            $"UDP：{(status.UdpObservationPort is { } udp ? $"RCS → 127.0.0.1:{udp}" : "未启用")} · " +
            $"已发布 {status.UdpPublishedPackets} 包" +
            (status.LastError is { } error ? $"\r\n最近错误：{error}" : string.Empty);
        _status.ForeColor = status.IsRunning ? UiTheme.TextPrimary : UiTheme.TextMuted;

        _startButton.Enabled = !_busy && !status.IsRunning;
        _stopButton.Enabled = !_busy && status.IsRunning;
        _selfTestButton.Enabled = !_busy && status.IsRunning;
        _readEventsButton.Enabled = !_busy && status.IsRunning;
        _udpProbeButton.Enabled = !_busy && status.IsRunning;
        _createTaskButton.Enabled = !_busy && status.IsRunning;
        _queryTaskButton.Enabled = !_busy && status.IsRunning;
        _cancelTaskButton.Enabled = !_busy && status.IsRunning;
        SetPortEnabled(_httpPort, !status.IsRunning);
        SetPortEnabled(_tcpPort, !status.IsRunning);
        SetPortEnabled(_udpPort, !status.IsRunning);
    }

    private void QueueStatusRefresh()
    {
        if (IsDisposed)
        {
            return;
        }

        if (InvokeRequired)
        {
            BeginInvoke(RefreshStatus);
        }
        else
        {
            RefreshStatus();
        }
    }

    private async Task CreateManualTaskAsync()
    {
        string externalTaskId = _externalTaskId.Text.Trim();
        if (externalTaskId.Length == 0)
        {
            _manualStatus.Text = "请填写外部任务编号。";
            _manualStatus.ForeColor = UiTheme.StateWarn;
            return;
        }

        SetBusy(true);
        try
        {
            WesCommandResponse result = await _session.CreateTaskAsync(
                externalTaskId,
                _pickupStation.SelectedItem?.ToString() ?? "P1",
                _dropStation.SelectedItem?.ToString() ?? "D1",
                (int)_priority.Value);
            _manualStatus.Text =
                $"创建结果：{result.Code} · RCS {result.RcsTaskId ?? "-"}";
            _manualStatus.ForeColor =
                result.Accepted ? UiTheme.StateMoving : UiTheme.StateFault;
            AppendLog(
                $"{(result.Accepted ? "PASS" : "FAIL")}  WES 创建任务 {externalTaskId} · " +
                $"{result.Code} · {result.RcsTaskId ?? "-"}");
        }
        catch (Exception ex)
        {
            _manualStatus.Text = $"创建失败：{ex.Message}";
            _manualStatus.ForeColor = UiTheme.StateFault;
            AppendLog($"FAIL  WES 创建任务 {externalTaskId} · {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async Task ReadTcpEventsAsync()
    {
        if (_busy)
        {
            return;
        }

        SetBusy(true);
        try
        {
            WesTcpEventResponse response = await _session.ReadTcpEventsAsync(cursor: 0);
            AppendLog(
                $"PASS  TCP 事件读取 · status={response.Status} · " +
                $"latest={response.LatestSequence} · count={response.Events.Count}");
            foreach (WesEvent item in response.Events.TakeLast(10))
            {
                AppendLog(
                    $"      #{item.Sequence} {item.EventType} · " +
                    $"{item.ExternalTaskId ?? "-"} · {item.Payload}");
            }

            _verification.Text =
                $"TCP 事件：{response.Events.Count} 条 · latest sequence {response.LatestSequence}";
            _verification.ForeColor =
                response.Status == "OK" ? UiTheme.StateMoving : UiTheme.StateFault;
        }
        catch (Exception ex)
        {
            AppendLog($"FAIL  TCP 事件读取 · {ex.GetType().Name}: {ex.Message}");
            _verification.Text = "TCP 事件读取失败";
            _verification.ForeColor = UiTheme.StateFault;
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async Task QueryManualTaskAsync()
    {
        string externalTaskId = _externalTaskId.Text.Trim();
        if (externalTaskId.Length == 0)
        {
            _manualStatus.Text = "请填写外部任务编号。";
            _manualStatus.ForeColor = UiTheme.StateWarn;
            return;
        }

        SetBusy(true);
        try
        {
            WesTaskStateRead task = await _session.QueryTaskAsync(externalTaskId);
            _manualStatus.Text =
                $"查询结果：{task.ExternalTaskId} · {task.RcsTaskId} · {task.State}";
            _manualStatus.ForeColor = UiTheme.StateMoving;
            AppendLog($"PASS  WES 查询任务 {task.ExternalTaskId} · {task.RcsTaskId} · {task.State}");
        }
        catch (Exception ex)
        {
            _manualStatus.Text = $"查询失败：{ex.Message}";
            _manualStatus.ForeColor = UiTheme.StateFault;
            AppendLog($"FAIL  WES 查询任务 {externalTaskId} · {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async Task CancelManualTaskAsync()
    {
        string externalTaskId = _externalTaskId.Text.Trim();
        if (externalTaskId.Length == 0)
        {
            _manualStatus.Text = "请填写外部任务编号。";
            _manualStatus.ForeColor = UiTheme.StateWarn;
            return;
        }

        SetBusy(true);
        try
        {
            WesCommandResponse result = await _session.CancelTaskAsync(externalTaskId);
            _manualStatus.Text =
                $"取消结果：{result.Code} · RCS {result.RcsTaskId ?? "-"}";
            _manualStatus.ForeColor =
                result.Accepted ? UiTheme.StateMoving : UiTheme.StateFault;
            AppendLog(
                $"{(result.Accepted ? "PASS" : "FAIL")}  WES 取消任务 {externalTaskId} · " +
                $"{result.Code}");
        }
        catch (Exception ex)
        {
            _manualStatus.Text = $"取消失败：{ex.Message}";
            _manualStatus.ForeColor = UiTheme.StateFault;
            AppendLog($"FAIL  WES 取消任务 {externalTaskId} · {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        RefreshStatus();
    }

    private void AppendLog(string message)
    {
        _log.AppendText($"[{DateTime.Now:HH:mm:ss}] {message}{Environment.NewLine}");
        _log.SelectionStart = _log.TextLength;
        _log.ScrollToCaret();
    }

    private void LayoutCards()
    {
        int available = Math.Max(
            _stack.ClientSize.Width - _stack.Padding.Horizontal - SystemInformation.VerticalScrollBarWidth,
            UiTheme.Scale(320));
        foreach (Control control in _stack.Controls)
        {
            control.Width = available;
        }
    }

    private static NumericUpDown CreatePortInput(string accessibleName, int value)
    {
        var input = new NumericUpDown
        {
            Minimum = 1,
            Maximum = 65535,
            Value = value,
            Width = UiTheme.Scale(82),
            Font = UiTheme.FontBody,
            AccessibleName = accessibleName,
            Margin = new Padding(0, 0, UiTheme.Scale(14), UiTheme.Scale(8)),
        };
        return input;
    }

    private static Control CreatePortField(string label, NumericUpDown input)
    {
        var panel = new FlowLayoutPanel
        {
            AutoSize = true,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            BackColor = UiTheme.Card,
            Margin = new Padding(0, 0, UiTheme.Scale(14), UiTheme.Scale(4)),
        };
        panel.Controls.Add(new Label
        {
            Text = label,
            AutoSize = true,
            Font = UiTheme.FontSmall,
            ForeColor = UiTheme.TextMuted,
            BackColor = UiTheme.Card,
        });
        panel.Controls.Add(input);
        return panel;
    }

    private static Control CreateField(string label, Control input)
    {
        var panel = new FlowLayoutPanel
        {
            AutoSize = true,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            BackColor = UiTheme.Card,
            Margin = new Padding(0, 0, UiTheme.Scale(12), UiTheme.Scale(4)),
        };
        panel.Controls.Add(new Label
        {
            Text = label,
            AutoSize = true,
            Font = UiTheme.FontSmall,
            ForeColor = UiTheme.TextMuted,
            BackColor = UiTheme.Card,
        });
        panel.Controls.Add(input);
        return panel;
    }

    private static void ConfigureStationCombo(
        ComboBox combo,
        string accessibleName,
        IReadOnlyList<string> stationIds)
    {
        combo.DropDownStyle = ComboBoxStyle.DropDownList;
        combo.Width = UiTheme.Scale(82);
        combo.Font = UiTheme.FontBody;
        combo.AccessibleName = accessibleName;
        combo.Margin = new Padding(0, 0, UiTheme.Scale(12), UiTheme.Scale(8));
        combo.Items.AddRange(stationIds.Cast<object>().ToArray());
        if (combo.Items.Count > 0)
        {
            combo.SelectedIndex = 0;
        }
    }

    private static void SetPort(NumericUpDown input, int? value)
    {
        if (value is { } port)
        {
            input.Value = Math.Clamp(port, (int)input.Minimum, (int)input.Maximum);
        }
    }

    private static void SetPortEnabled(NumericUpDown input, bool enabled)
    {
        input.Enabled = enabled;
    }

    private static void StyleButton(
        UiButton button,
        string text,
        UiButtonVariant variant,
        int width)
    {
        button.Text = text;
        button.Variant = variant;
        button.Width = UiTheme.Scale(width);
        button.Height = UiTheme.Scale(32);
        button.Margin = new Padding(0, 0, UiTheme.Scale(8), UiTheme.Scale(8));
    }
}
