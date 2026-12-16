using System.Text;
using RobotSim.Core.Adapters.Devices;
using RobotSim.Core.Adapters.Wes;
using RobotSim.Core.Algorithms;
using RobotSim.Core.Dispatch;
using RobotSim.Core.Map;
using RobotSim.Core.Metrics;
using RobotSim.Core.Pathfinding;
using RobotSim.Core.Persistence;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;
using RobotSim.Core.Sites;
using RobotSim.Core.Tasks;
using RobotSim.Core.Traffic;
using RobotSim.WinForms.Controls;
using RobotSim.WinForms.Rendering;
using RobotSim.WinForms.Simulation;
using RobotSim.WesConsole;

namespace RobotSim.WinForms.Forms;

/// <summary>
/// 主窗体。负责组织窗口布局、驱动仿真循环、把快照刷进各视图。
/// 地图几何、视口变换、运动计算、任务状态机都在别处实现，这里不写任何算法。
/// </summary>
/// <remarks>
/// <para>
/// 布局全部用代码构建，不生成 <c>MainForm.Designer.cs</c>，
/// 以免与 Visual Studio 可视化设计器产生不必要的合并冲突。
/// </para>
/// <para>
/// **画布不能被容器面板包住。** 容器自身也是独立窗口句柄且面积必然不小于其
/// 最大子控件，一旦套进去，容器就会成为「面积最大的子窗口」，键盘消息与鼠标
/// 自动化都会投给它而不是画布，实测表现为 W/A/D 与中键平移全部失效。
/// 因此画布与各分区一样直接挂在窗体上，地图区只靠上下两条标题/图例带做出边界。
/// </para>
/// <para>
/// **五个视图不是五套控件树。** 监控页的控件与其余四页的容器并列挂在窗体上，
/// 靠 <see cref="Control.Visible"/> 互斥切换。这样切页不需要重建控件，
/// 仿真定时器也不必因为切页而暂停——在任务页看任务推进时，车依然在跑。
/// </para>
/// </remarks>
public sealed class MainForm : Form
{
    /// <summary>用户保存该版本后，应用默认从分拣中心基准切换到它。</summary>
    private const string DefaultStartupVariantId =
        "sorting-center-v1";

    private const string DefaultMapLegendHint =
        "单击机器人选车 · 空格+左键设目的地 · 左键拖动平移";

    /// <summary>UI 刷新间隔，约 30FPS。</summary>
    private const int RenderIntervalMs = 33;

    /// <summary>
    /// 统计页数据刷新间隔。统计数字无需跟随画布帧率重绘，
    /// 低频刷新可避免长文本标签持续清屏再绘制造成的闪烁。
    /// </summary>
    private const int StatsRefreshIntervalMs = 500;

    /// <summary>单轮仿真循环最多补算的 tick 数（已含倍速乘积），避免卡顿后无限追赶。</summary>
    private const int MaxCatchUpTicksPerLoop = 8;

    private const double MinSpeedMps = 0.2;
    private const double MaxSpeedLimitMps = 5.0;
    private const double MinAccelerationMps2 = 0.2;
    private const double MaxAccelerationLimitMps2 = 10.0;
    private const double MinAngularSpeedDegPerSec = 15.0;
    private const double MaxAngularSpeedDegPerSec = 180.0;

    /// <summary>右侧业务面板宽度设计像素。模板是 316px。</summary>
    private const int SidePanelWidthDesign = 360;

    /// <summary>顶栏高度设计像素。放大后保持品牌与运行控制的清晰层级。</summary>
    private const int TopBarHeightDesign = 72;

    /// <summary>设置页宽屏双列布局的最小可用宽度（设计像素）。</summary>
    private const int SettingsTwoColumnMinWidthDesign = 1040;

    /// <summary>统计页分时产能的时间桶宽度（仿真秒）。</summary>
    private const double ThroughputBucketSeconds =
        MetricRegistry.DefaultThroughputBucketSeconds;

    /// <summary>分时产能保留的桶数。</summary>
    private const int ThroughputBucketCount =
        MetricRegistry.DefaultThroughputBucketCount;
    private const string ThroughputEmptyHintText =
        "暂无完成记录\r\n完成任务后，这里会按 30 秒仿真时间为区间显示产能";

    /// <summary>默认车辆数。自动分拣演示仍可从设置页调整到场景允许的数量。</summary>
    private const int ManualDemoRobotCount =
        SortingScenario.DefaultRobotCount;

    /// <summary>
    /// 运行记录区展示的行数。
    /// </summary>
    /// <remarks>
    /// 高度由行数 × 实测行高反推，不写死像素：记录是 9pt 正文，
    /// 144 DPI 下实测行高已近 24px，写死高度会要么装不下 5 行、要么把地图挤成一条。
    /// </remarks>
    /// <summary>事件流单行高度。由实测行高反推，与 <see cref="EventLogPanel"/> 内部行高同量级。</summary>
    private static int EventRowHeight =>
        Math.Max(TextRenderer.MeasureText("系统 12:00:00", UiTheme.FontBody).Height + UiTheme.Scale(6), UiTheme.Scale(20));

    /// <summary>
    /// 当前窗口高度下适合常驻的事件流行数。
    /// </summary>
    /// <remarks>
    /// 高 DPI 下同一窗口可能只显示较少的设计像素高度。固定 5 行会把地图压得过矮，
    /// 因此常规高度保留 3 行，低高度窗口减少到 2 行；完整历史仍可滚动查看。
    /// </remarks>
    private int EventVisibleRows =>
        ClientSize.Height < UiTheme.Scale(680) ? 2 : 3;

    /// <summary>统计页归因卡片容纳标题、两行正文和卡片间距所需的高度。</summary>
    private static int StatsAttributionRowHeight
    {
        get
        {
            int lineHeight = TextRenderer.MeasureText(
                "运行指标",
                UiTheme.FontBody).Height;
            return UiTheme.Scale(12)
                + CardPanel.MinimumHeaderHeight
                + UiTheme.Scale(12 + 14 + 8)
                + (lineHeight * 2);
        }
    }

    // ---------------------------------------------------------------- 视图索引

    private const int ViewMonitor = 0;
    private const int ViewTasks = 1;
    private const int ViewStats = 2;
    private const int ViewWes = 3;
    private const int ViewSettings = 4;
    private const int DefaultWesLoopbackPort = 5199;
    private const int DefaultWesTcpEventPort = 5200;
    private const int DefaultWesUdpObservationPort = 5201;

    private enum TaskFilter
    {
        All = 0,
        Active = 1,
        Completed = 2,
        Exceptional = 3,
    }

    // ---------------------------------------------------------------- 场景与时间

    /// <summary>
    /// 当前场景。换场地时整份替换，而不是就地改写内部状态——
    /// 机器人、任务、预约表都绑定在旧地图的格坐标上，就地换图会留下一批指向不存在格子的状态。
    /// </summary>
    private SortingScenarioHost _host = null!;

    // ---------------------------------------------------------------- 外壳控件

    private readonly NavigationRail _rail = new();
    private readonly Panel _topBar = new();
    private readonly StatusStrip _statusBar = new();

    private readonly ToolStripStatusLabel _hintLabel = new();
    private readonly ToolStripStatusLabel _taskLabel = new();
    private readonly ToolStripStatusLabel _clockLabel = new();
    private readonly ToolStripStatusLabel _robotLabel = new();
    private readonly ToolStripStatusLabel _leaseLabel = new();
    private readonly ToolStripStatusLabel _etaDelayLabel = new();
    private readonly ToolStripStatusLabel _zoomLabel = new();
    private readonly ToolStripStatusLabel _cursorLabel = new();

    // ---------------------------------------------------------------- 顶栏控件

    private readonly HeaderMetricsStrip _headerMetrics = new();
    private readonly Label _faultBannerLabel = new();
    private readonly UiButton _runButton = new();
    private readonly UiButton _stepButton = new();
    private readonly UiButton _stopButton = new();
    private readonly UiButton _emergencyStopButton = new();
    private readonly UiButton _clearScreenButton = new();
    private readonly UiButton _exportFaultButton = new();
    private readonly UiButton _inspectFaultButton = new();
    private readonly UiButton _topBarOverflowButton = new();
    private readonly ContextMenuStrip _topBarOverflowMenu = new();
    private readonly ToolStripMenuItem _overflowStepItem = new("单步");
    private readonly ToolStripMenuItem _overflowExportFaultItem = new("导出故障证据");
    private readonly ToolStripMenuItem _overflowArchiveFaultItem = new("归档故障证据");
    private readonly ToolStripMenuItem _overflowInspectFaultItem = new("检查故障证据");
    private readonly ToolStripMenuItem _overflowFaultHistoryItem = new("故障历史");
    private readonly ToolStripMenuItem _overflowFaultReplayAuditItem =
        new("重放审计历史");
    private readonly ToolStripMenuItem _overflowExportTaskRepositoryItem =
        new("导出任务仓库");
    private readonly ToolStripMenuItem _overflowRestoreTaskRepositoryItem =
        new("恢复任务仓库");
    private readonly UiButton _createTaskButton = new();
    private readonly UiButton _cancelTaskButton = new();
    private readonly UiButton _exportTaskFlowButton = new();
    private readonly UiButton _taskHistoryButton = new();
    private readonly SegmentedControl _speedSegment = new();

    // ---------------------------------------------------------------- 监控页

    private readonly SkiaCanvasControl _canvas = new();
    private readonly SurfacePanel _mapArea = new();
    private readonly CardPanel _mapCard = new("场地布局", string.Empty);
    private readonly SidePanel _sidePanel = new();
    private readonly CardPanel _sidePanelCard = new("业务态势", string.Empty);
    private readonly MapLegend _mapLegend = new();

    /// <summary>运行记录。挂在监控页底部，承载「刚才发生过什么」。</summary>
    private readonly CardPanel _eventCard = new("运行记录", "最近 500 条");
    private readonly EventLogPanel _eventLog = new();

    /// <summary>地图标题栏中的目的地模式按钮。false 为路径导航，true 为人工直连。</summary>
    private readonly UiButton _destinationModeButton = new();
    private readonly UiButton _manualHeadingModeButton = new();
    private readonly UiButton _fitViewButton = new();
    private readonly UiButton _sidePanelToggleButton = new();
    private readonly UiButton _singleRobotEmergencyButton = new();
    private readonly UiButton _mapLayerButton = new();
    private readonly ContextMenuStrip _mapLayerMenu = new();
    private readonly ToolStripMenuItem _layerStationsItem = new("站点与格口") { CheckOnClick = true };
    private readonly ToolStripMenuItem _layerPathsItem = new("规划路线") { CheckOnClick = true };
    private readonly ToolStripMenuItem _layerDynamicReservationsItem =
        new("动态预约窗口") { CheckOnClick = true };

    private bool _manualDirectDestinationMode;
    private bool _compactMapHeader;
    private bool _sidePanelExpanded = true;

    /// <summary>
    /// false 为格网朝向：A/D 每次转 45°，W 沿对齐后的格方向连续前进。
    /// true 为自由朝向：A/D 按住连续转，W 沿真实角度连续前进。
    /// </summary>
    private bool _freeHeadingMode;

    // ---------------------------------------------------------------- 任务页

    private readonly Panel _taskView = new();
    private readonly TaskTable _taskTable = new();
    private readonly Label _throughputLabel = new();
    private readonly Panel _taskToolbar = new();
    private readonly SegmentedControl _taskFilterSegment = new();
    private readonly TextBox _taskSearchInput = new();
    private TaskFilter _taskFilter;
    private string _taskSearchText = string.Empty;

    // ---------------------------------------------------------------- 统计页

    private readonly Panel _statsView = new();
    private readonly StatsOverviewBar _statOverview = new();
    private readonly Panel _statKpiArea = new();
    private readonly BufferedLabel _pathPlanningAttribution = new();
    private readonly BarChart _throughputChart = new();
    private readonly Label _throughputEmptyHint = new();
    private readonly CardPanel _chuteFlowCard = new("格口分流", string.Empty);
    private readonly UiButton _compareExperimentButton = new();
    private readonly UiButton _exportExperimentButton = new();
    private readonly SidePanel _chuteFlowList = new();
    private readonly IExperimentRecordStore _experimentRecordStore =
        new JsonExperimentRecordStore();
    private readonly ISimulationFaultEvidenceStore _faultEvidenceStore =
        new JsonSimulationFaultEvidenceStore();
    private readonly ISimulationFaultEvidenceHistoryStore
        _faultEvidenceHistoryStore =
            new JsonSimulationFaultEvidenceHistoryStore();
    private readonly ITaskFlowHistoryStore _taskFlowHistoryStore =
        new JsonTaskFlowHistoryStore();
    private readonly ITaskRepositoryStore _taskRepositoryStore =
        new JsonTaskRepositoryStore();
    private readonly ISimulationFaultReplayAuditStore _faultReplayAuditStore =
        new JsonSimulationFaultReplayAuditStore();
    private long _nextStatsRefreshAt;

    // ---------------------------------------------------------------- WES 页

    private readonly Panel _wesView = new();
    private readonly WesConsoleView _wesConsoleView;

    // ---------------------------------------------------------------- 设置页

    private readonly Panel _settingsView = new();
    private readonly UiSlider _speedTrackBar = new();
    private readonly UiSlider _accelerationTrackBar = new();
    private readonly UiSlider _angularSpeedTrackBar = new();
    private readonly Label _speedValueLabel = new();
    private readonly Label _accelerationValueLabel = new();
    private readonly Label _angularSpeedValueLabel = new();
    private readonly UiSwitch _autoIssueCheck = new();
    private readonly UiSwitch _showLabelCheck = new();
    private readonly UiSwitch _autoArchiveTaskFlowCheck = new();
    private readonly UiSwitch _autoArchiveFaultEvidenceCheck = new();
    private readonly SegmentedControl _venueSegment = new();
    private readonly SegmentedControl _pathPlannerSegment = new();
    private readonly Label _pathPlannerIdLabel = new();
    private readonly Label _pathPlannerNote = new();
    private readonly Label _venueNote = new();
    private readonly Label _mapFileNote = new();
    private readonly UiButton _openMapButton = new();
    private readonly UiButton _saveMapButton = new();
    private readonly UiButton _saveMapVersionButton = new();
    private readonly UiButton _discardMapEditButton = new();
    private readonly UiButton _openMonitorButton = new();
    private readonly ComboBox _mapVariantCombo = new();
    private readonly Label _mapVariantLabel = new();
    private readonly List<ShowcaseVenue> _mapVariantChoices = new();
    private readonly IMapVariantStore _mapVariantStore =
        new JsonMapVariantStore();
    private readonly List<ShowcaseVenue> _venues = new(ShowcaseVenue.Selectable);
    private readonly AlgorithmCatalog _algorithmCatalog =
        AlgorithmCatalog.Default;
    private AlgorithmProfile _algorithmProfile =
        AlgorithmProfile.SortingApplicationDefault;
    private string? _currentMapPath;
    private bool _mapFileOperationInFlight;
    private bool _mapImportRequired;
    private bool _mapVariantLoadStarted;
    private bool _mapVariantsLoaded;
    private readonly HashSet<GridPosition> _mapSelectedCells = new();
    private bool _mapCellSelectionMode;
    private bool _mapVariantEditInFlight;
    private bool _syncingMapVariantControls;
    private ShowcaseVenue? _mapEditSource;
    private ShowcaseVenue? _mapEditDraft;
    private bool _mapEditDirty;

    // ---------------------------------------------------------------- 车队卡片

    private readonly Label _fleetNote = new();
    private readonly UiSlider _robotCountTrackBar = new();
    private readonly NumericUpDown _robotCountInput = new();
    private readonly NumericUpDown _pickupCapacityInput = new();
    private readonly NumericUpDown _dropCapacityInput = new();
    private readonly NumericUpDown _taskQueueDepthInput = new();
    private readonly NumericUpDown _assignmentFairnessLeadInput = new();
    private readonly NumericUpDown _assignmentEtaSavingInput = new();
    private readonly NumericUpDown _idleEvacuationDelayInput = new();
    private readonly NumericUpDown _idleEvacuationRadiusInput = new();
    private readonly NumericUpDown _routeCacheCapacityInput = new();
    private readonly NumericUpDown _denseFleetThresholdInput = new();
    private readonly NumericUpDown _leaseRecommendationMaxRobotInput = new();
    private readonly NumericUpDown _etaHorizonInput = new();
    private readonly NumericUpDown _etaValidityInput = new();
    private readonly NumericUpDown _etaSafetyBufferInput = new();
    private readonly NumericUpDown _leaseHorizonInput = new();
    private readonly NumericUpDown _leaseValidityInput = new();
    private readonly NumericUpDown _leaseSafetyBufferInput = new();
    private readonly NumericUpDown _leaseActivationOffsetInput = new();
    private readonly NumericUpDown _leaseRerouteMaxInput = new();
    private readonly NumericUpDown _jointLeaseRouteRobotsInput = new();
    private readonly NumericUpDown _contendedHorizonInput = new();
    private readonly NumericUpDown _contendedHorizonLimitInput = new();
    private readonly NumericUpDown _contendedHorizonCooldownInput = new();
    private readonly NumericUpDown _minProgressConflictInput = new();
    private readonly NumericUpDown _minPressureDeferredRobotsInput = new();
    private readonly NumericUpDown _minPressureDeferredTicksInput = new();
    private readonly NumericUpDown _pressureLeaseSuspensionTicksInput = new();
    private readonly NumericUpDown _pressureLeaseSuspensionProbeInput = new();
    private readonly NumericUpDown _observedDelayGainInput = new();
    private readonly UiSwitch _trafficAwarePlanningCheck = new();
    private readonly UiSwitch _hardTrafficBlockersCheck = new();
    private readonly UiSwitch _retreatIntoPeersPathCheck = new();
    private readonly UiSwitch _avoidDeadlockReentryCheck = new();
    private readonly UiSwitch _cooperativeEvacuationCheck = new();
    private readonly UiSwitch _resetRecoveryBudgetCheck = new();
    private readonly UiSwitch _pathSmoothingCheck = new();
    private readonly UiSwitch _relayAfterDropCheck = new();
    private readonly UiSwitch _goalReleaseReplanningCheck = new();
    private readonly UiSwitch _blockedEventReplanningCheck = new();
    private readonly UiSwitch _idleEvacuationCheck = new();
    private readonly UiSwitch _routePlanningCacheCheck = new();
    private readonly UiSwitch _fleetScalePresetCheck = new();
    private readonly UiSwitch _fixedLaneTrafficCheck = new();
    private readonly UiSwitch _realtimeEtaShadowCheck = new();
    private readonly UiSwitch _timeWindowLeaseCheck = new();
    private readonly UiSwitch _leasePrefixAdmissionCheck = new();
    private readonly UiSwitch _selectiveLeasePreemptionCheck = new();
    private readonly UiSwitch _adaptiveLeaseConflictCheck = new();
    private readonly UiSwitch _leaseConflictRerouteCheck = new();
    private readonly UiSwitch _initialLeaseRouteSelectionCheck = new();
    private readonly UiSwitch _jointLeaseRouteSelectionCheck = new();
    private readonly UiSwitch _contentionAdaptiveHorizonCheck = new();
    private readonly UiSwitch _progressDrivenHorizonCheck = new();
    private readonly UiSwitch _pressureLeaseSuspensionCheck = new();
    private readonly UiButton _applyScenarioTuningButton = new();
    private readonly UiButton _editTrafficLanesButton = new();
    private readonly Label _scenarioTuningNote = new();
    private readonly Label _trafficLaneNote = new();
    private bool _syncingScenarioTuning;
    private IReadOnlyList<ManualTrafficLaneDirection>
        _manualTrafficLaneDirections =
            Array.Empty<ManualTrafficLaneDirection>();
    private ScenarioTuningOptions _scenarioTuning =
        ScenarioTuningOptions.Default;
    private readonly bool _dynamicTrafficBatchGrayRequested;
    private readonly bool _dynamicTrafficBatchFortyRobotGrayRequested;
    private readonly bool _leafWaiterShrinkGrayRequested;

    /// <summary>
    /// 车数上限。滑杆与数字框共用这一个值。
    /// </summary>
    /// <remarks>
    /// 取 60：分拣中心 30×30 约 700 余可通行格，60 台仍能散开；
    /// 再多就只剩「车贴车」，调度行为反而看不出来。
    /// </remarks>
    private const int MaxRobotCount = 60;

    /// <summary>
    /// 正在由代码回填车数控件。为 true 时控件事件不得反向触发 <see cref="ApplyRobotCount"/>。
    /// </summary>
    /// <remarks>
    /// 没有这道闸门时会形成闭环：ApplyRobotCount → SyncRobotCountControls → 控件值变化
    /// → ValueChanged → ApplyRobotCount，增车阶段每加一台就重入一次。
    /// </remarks>
    private bool _syncingRobotCount;

    /// <summary>同一时刻只允许一个车队调整命令序列运行。</summary>
    private bool _robotCountApplyInFlight;

    /// <summary>调整期间收到的最新目标数量；运行结束后合并处理。</summary>
    private int? _pendingRobotCountTarget;

    private bool _pendingRobotCountKeepFocus;

    private long _pendingRobotCountSceneGeneration;

    /// <summary>
    /// 数字框的去抖定时器。
    /// </summary>
    /// <remarks>
    /// <para>
    /// **必须有**：<see cref="NumericUpDown.ValueChanged"/> 在键入过程中逐字符触发。
    /// 想从 20 改成 35 时，打出 "3" 的那一瞬就已经触发一次「改成 3 台」——
    /// 车队会被真的删掉 17 台再加回来，途中还释放了一批任务。
    /// </para>
    /// <para>
    /// 去抖窗口取 400 ms：正常连续键入的字符间隔远小于它，而上/下按钮每点一次
    /// 都会重新计时，连点也能合并成一次调整。
    /// </para>
    /// </remarks>
    private readonly System.Windows.Forms.Timer _robotCountDebounce = new() { Interval = 400 };

    /// <summary>
    /// 三个显示开关的当前取值。以字段为准，不以 <see cref="CheckBox.Checked"/> 为准。
    /// </summary>
    /// <remarks>
    /// **不能用复选框的 Checked 当状态源。** 复选框要到 <c>BuildSettingsView</c> 才创建并
    /// 赋初值，而 <c>BuildMonitorView</c> 更早就要根据开关状态决定往画布传哪份图层数据。
    /// 以 Checked 为准则会出现「设置页还没建好，监控页已经读到 false」，
    /// 站点图层被整层抹掉——表现就是地图上只剩网格与机器人，看不到上料站与格口。
    /// </remarks>
    private bool _showStations = true;

    /// <summary>规划路线是否显示。路径是高频临时信息，允许从地图标题栏直接切换。</summary>
    private bool _showPaths = true;

    /// <summary>执行期预约窗口与阻塞格是否显示。默认开启，便于解释等待与绕行。</summary>
    private bool _showDynamicReservations = true;

    // ---------------------------------------------------------------- 运行状态

    private int _activeView = ViewMonitor;
    private int _speedMultiplier = 1;
    private SimulationRunControl _runControl => _host.RunControl;
    private bool _lastForwardedKeyDownWasProcessKey;
    private string? _selectedTaskId;
    private Exception? _reportedHostFault;
    private InvariantViolation? _reportedInvariantViolation;
    private SimulationFaultEvidence? _lastFaultEvidence;
    private readonly ExecutionFailureObserver _executionFailures = new();

    /// <summary>
    /// 当前操作车辆。键盘键控、空格+左键设目的地都作用于它。
    /// </summary>
    /// <remarks>
    /// 以前两处都硬编码 <c>Robots.FirstOrDefault()</c>，多车时等于只有一台车能被操作。
    /// 这里存编号而不是对象引用：换场地会整份重建车队，存引用会指向已被丢弃的实例。
    /// null 表示还没选，实际取值由 <see cref="ActiveRobotId"/> 兜底为编号最小的车。
    /// </remarks>
    private string? _activeRobotId;

    /// <summary>
    /// 手动键的物理按住集合与唯一生效动作。输入生命周期由 Core 类型独立测试。
    /// </summary>
    private readonly ManualControlInputState _manualInputState = new();
    private readonly ManualCommandGate _manualCommandGate = new();

    /// <summary>本次连续转向开始前的真实朝向，用于短按补足最小转角。</summary>
    private double? _manualTurnStartHeadingDegrees;

    /// <summary>短按最小转角与格网朝向吸附步长。</summary>
    private const double MinimumTurnDegrees = 15.0;

    /// <summary>正在倾倒的格口站点编号集合。由 <see cref="RefreshFleet"/> 维护，供渲染查询。</summary>
    private readonly HashSet<string> _busyChutes = new(StringComparer.Ordinal);

    /// <summary>上一次写入事件流的状态标记，避免 30FPS 刷屏。</summary>
    private string? _lastFleetMarker;
    private string? _lastStatsFailureMessage;
    private string? _lastFaultInspectionSource;
    private string? _lastFaultInspectionCode;
    private string? _lastWesGatewayDiagnosticSignature;
    private string? _lastDirectSceneCleanupDiagnostic;
    /// <summary>已退出但尚未释放成功的场景资源；仅由 UI 所有者线程访问。</summary>
    private readonly List<IDisposable> _deferredSceneCleanupResources = new();
    private bool _faultInspectionBusy;
    private bool _faultArchiveInFlight;
    private bool _faultHistoryBrowseInFlight;
    private bool _taskCreateInFlight;
    private bool _taskFlowExportInFlight;
    private bool _taskHistoryBrowseInFlight;
    private bool _taskFlowAutoArchiveInFlight;
    private bool _taskRepositoryIoInFlight;
    private bool _taskFlowAutoArchivePending;
    private bool _syncingAutoArchiveTaskFlowCheck;
    private bool _syncingAutoArchiveFaultEvidenceCheck;
    private int _lastAutoArchivedTerminalTaskCount;
    private string? _lastTaskFlowHistoryDirectory;
    private string? _lastFaultEvidenceHistoryDirectory;
    private SimulationFaultEvidence? _lastAutoArchivedFaultEvidence;
    private SimulationFaultEvidence? _pendingAutoArchiveFaultEvidence;
    private bool _faultEvidenceAutoArchiveInFlight;
    private bool _faultReplayAuditHistoryInFlight;
    private bool _motionConfigInFlight;
    private bool _motionConfigPending;
    private long _motionConfigPendingSceneGeneration;
    private bool _cancelAllDestinationsInFlight;
    private bool _taskCancelInFlight;
    private bool _emergencyStopInFlight;
    private bool _singleRobotEmergencyInFlight;
    private readonly HashSet<string> _singleRobotEmergencyStops =
        new(StringComparer.Ordinal);
    private long _sceneGeneration;

    /// <summary>故障复位后的可见提示；开始下一次运行前保持在状态提示栏。</summary>
    private string? _postResetNotice;
    private SimulationFaultReplayExecution? _faultReplayExecution;
    private SimulationFaultEvidenceDocument? _faultReplaySourceEvidence;
    private TaskRepositoryDocument? _faultReplayCandidateDocument;
    private bool _faultReplayAuditSaveInFlight;
    private SimulationFaultReplayAuditReference?
        _lastSavedReplayAuditReference;

    public MainForm()
        : this(ShowcaseVenue.Default)
    {
    }

    /// <summary>以指定场地启动。场地切换后可用 <see cref="SwitchVenue"/> 换到其它场地。</summary>
    public MainForm(ShowcaseVenue venue)
        : this(venue, initialView: null, wesLoopbackPort: null)
    {
    }

    /// <summary>以指定场地与初始视图启动。视图为 null 时打开监控页。</summary>
    /// <param name="initialView">
    /// 初始视图索引。主要供截图工具使用：模拟点击会受窗口前台状态影响而落空，
    /// 而「当前是哪个视图」必须确定，否则会对着错页面做评审。
    /// </param>
    public MainForm(ShowcaseVenue venue, int? initialView)
        : this(venue, initialView, wesLoopbackPort: null)
    {
    }

    /// <summary>以指定场地、初始视图和可选 WES 开发回环端口启动。</summary>
    public MainForm(ShowcaseVenue venue, int? initialView, int? wesLoopbackPort)
        : this(venue, initialView, wesLoopbackPort, testUiBlockOnStartMs: null)
    {
    }

    /// <summary>以指定场地、初始视图、WES 端口和 Debug UI 阻塞测试参数启动。</summary>
    public MainForm(
        ShowcaseVenue venue,
        int? initialView,
        int? wesLoopbackPort,
        int? testUiBlockOnStartMs)
        : this(
            venue,
            initialView,
            wesLoopbackPort,
            testUiBlockOnStartMs,
            testManualDirectCell: null)
    {
    }

    public MainForm(
        ShowcaseVenue venue,
        int? initialView,
        int? wesLoopbackPort,
        int? testUiBlockOnStartMs,
        GridPosition? testManualDirectCell)
        : this(
            venue,
            initialView,
            wesLoopbackPort,
            testUiBlockOnStartMs,
            testManualDirectCell,
            wesTcpEventPort: null,
            wesUdpObservationPort: null)
    {
    }

    public MainForm(
        ShowcaseVenue venue,
        int? initialView,
        int? wesLoopbackPort,
        int? testUiBlockOnStartMs,
        GridPosition? testManualDirectCell,
        int? wesTcpEventPort,
        int? wesUdpObservationPort,
        bool testRejectDevice = false,
        bool testInvariantFault = false,
        DeviceCommandAcceptance? testDeviceFailure = null,
        long? testDeviceFailureCount = null,
        bool requireInitialMapImport = false,
        bool enableDynamicTrafficBatchGray = true,
        bool enableDynamicTrafficBatchFortyRobotGray = true,
        bool enableLeafWaiterShrinkGray = true)
    {
        ArgumentNullException.ThrowIfNull(venue);

        _dynamicTrafficBatchGrayRequested =
            enableDynamicTrafficBatchGray;
        _dynamicTrafficBatchFortyRobotGrayRequested =
            enableDynamicTrafficBatchFortyRobotGray;
        _leafWaiterShrinkGrayRequested =
            enableLeafWaiterShrinkGray;
        _mapImportRequired = requireInitialMapImport;
        _wesLoopbackPort = wesLoopbackPort ?? DefaultWesLoopbackPort;
        _testUiBlockOnStartMs = testUiBlockOnStartMs;
        _testManualDirectCell = testManualDirectCell;
        _wesTcpEventPort = wesTcpEventPort ?? DefaultWesTcpEventPort;
        _wesUdpObservationPort =
            wesUdpObservationPort ?? DefaultWesUdpObservationPort;
        _testDeviceFailure = testDeviceFailure
            ?? (testRejectDevice
                ? DeviceCommandAcceptance.Rejected
                : null);
        _testDeviceFailureCount =
            testDeviceFailureCount ?? long.MaxValue;
        _testInvariantFault = testInvariantFault;
        var scenario = CreateScenario(
            venue,
            ManualDemoRobotCount,
            SortingScenario.DefaultAccelerationMps2,
            SortingScenario.DefaultAngularSpeedDegPerSec);
        _host = new SortingScenarioHost(scenario);
        _wesGatewayHost = new WesGatewayHost(() => _host);
        _wesConsoleView = new WesConsoleView(
            new WesConsoleOptions(
                new Uri(
                    $"http://127.0.0.1:{_wesLoopbackPort.Value}/"),
                _wesTcpEventPort.Value,
                _wesUdpObservationPort.Value,
                "P1",
                "D1"));

        // 场景装载完成不等于开始运行；自动补单默认开启，点击「开始仿真」后自动派单。
        _host.Post(new ConfigureAutoIssueCommand(true));

        Text = "RCS 分拣调度仿真";
        StartPosition = FormStartPosition.CenterScreen;
        ConfigureInitialWindowBounds();
        BackColor = UiTheme.Shell;
        DoubleBuffered = true;
        KeyPreview = true;

        BuildShell();
        BuildTopBar();
        BuildMonitorView();
        BuildTaskView();
        BuildStatsView();
        BuildWesView();
        BuildSettingsView();

        AssembleControls();
        Resize += (_, _) => ApplyResponsiveLayout();
        WireEvents();

        SwitchView(
            requireInitialMapImport
                ? ViewSettings
                : initialView ?? ViewMonitor);
        SyncVenueSelection();
        RefreshEverything(_host.Snapshot);
        UpdateMapImportGateControls();
        AppendStartupLog();
        ApplyResponsiveLayout();
    }

    /// <summary>
    /// 以当前显示器工作区约束初始窗口和最小窗口尺寸。
    /// </summary>
    /// <remarks>
    /// 设计稿按 1600×1000 设计像素绘制，但 150% DPI 下会被换算成 2400×1500 物理像素，
    /// 大于常见的 1920×1040 工作区。若仍直接使用设计尺寸，窗口右侧操作区和底部状态区
    /// 会落到屏幕之外。这里保留设计稿作为“期望尺寸”，再用当前工作区做上限，
    /// 让界面先在真实可用空间内完整显示。
    /// </remarks>
    private void ConfigureInitialWindowBounds()
    {
        Rectangle work = Screen.FromPoint(Cursor.Position).WorkingArea;

        int maxClientWidth = Math.Max(
            Math.Min(
                UiTheme.Scale(1600),
                work.Width - UiTheme.Scale(32)),
            1);
        int maxClientHeight = Math.Max(
            Math.Min(
                UiTheme.Scale(1000),
                work.Height - UiTheme.Scale(64)),
            1);

        // MinimumSize 是外框尺寸；最小设计宽度取 1080，保证大字号下顶栏和两列设置不被挤扁。
        MinimumSize = new Size(
            Math.Max(
                Math.Min(
                    UiTheme.Scale(1080),
                    work.Width - UiTheme.Scale(12)),
                1),
            Math.Max(
                Math.Min(
                    UiTheme.Scale(680),
                    work.Height - UiTheme.Scale(40)),
                1));

        ClientSize = new Size(
            maxClientWidth,
            maxClientHeight);
    }

    /// <summary>
    /// 根据当前客户区尺寸调整监控页和顶栏，避免固定设计尺寸在窄窗口中挤出边界。
    /// </summary>
    private void ApplyResponsiveLayout()
    {
        if (ClientSize.Width <= 0 || ClientSize.Height <= 0)
        {
            return;
        }

        _sidePanelCard.Width = ResolveSidePanelWidth();
        _eventCard.Height = ResolveEventCardHeight();

        LayoutTopBar();
        UpdateMapHeaderDensity();
        UpdateHintText();
    }

    private void UpdateMapHeaderDensity()
    {
        if (_mapCard.Width <= 0)
        {
            return;
        }

        bool compact = _mapCard.Width < UiTheme.Scale(900);
        if (_compactMapHeader == compact)
        {
            return;
        }

        _compactMapHeader = compact;
        _mapCard.MetaLabel.Visible = !compact;
        _manualHeadingModeButton.Width = UiTheme.Scale(compact ? 108 : 146);
        _destinationModeButton.Width = UiTheme.Scale(compact ? 108 : 146);
        _fitViewButton.Width = UiTheme.Scale(compact ? 80 : 94);
        _mapLayerButton.Width = UiTheme.Scale(compact ? 68 : 82);
        UpdateManualHeadingModeButton();
        UpdateDestinationModeButton();
    }

    /// <summary>右侧业务面板在窄窗口中收窄，但始终保留可读的两行文本宽度。</summary>
    private int ResolveSidePanelWidth()
    {
        int available = Math.Max(ClientSize.Width - _rail.Width, UiTheme.Scale(640));
        int adaptive = (int)(available * 0.25);
        int preferred = Math.Clamp(
            adaptive,
            UiTheme.Scale(SidePanelWidthDesign - 36),
            UiTheme.Scale(SidePanelWidthDesign + 24));
        int maximumForMap = Math.Max(
            ClientSize.Width - _rail.Width - UiTheme.Scale(180),
            UiTheme.Scale(160));
        return Math.Min(preferred, maximumForMap);
    }

    private int CalculateEventCardHeight() =>
        CardPanel.MinimumHeaderHeight + (EventRowHeight * EventVisibleRows) + UiTheme.Scale(10);

    private int ResolveEventCardHeight()
    {
        int minimum =
            CardPanel.MinimumHeaderHeight + EventRowHeight + UiTheme.Scale(10);
        int maximum = Math.Max(minimum, ClientSize.Height / 3);
        return Math.Min(CalculateEventCardHeight(), maximum);
    }

    /// <summary>把场地分段控件的选中项同步成当前场景的场地，避免设置页显示的与实际跑的不一致。</summary>
    private void SyncVenueSelection()
    {
        IReadOnlyList<ShowcaseVenue> families = GetVenueFamilies();
        int familyIndex = -1;
        for (int index = 0; index < families.Count; index++)
        {
            if (string.Equals(
                    families[index].MapFamilyId,
                    _host.Venue.MapFamilyId,
                    StringComparison.Ordinal))
            {
                familyIndex = index;
                break;
            }
        }
        if (familyIndex < 0 || familyIndex >= families.Count)
        {
            return;
        }

        _syncingMapVariantControls = true;
        try
        {
            _venueSegment.SetSelectedIndex(familyIndex);
            PopulateMapVariantChoices(
                _host.Venue.MapFamilyId,
                _host.Venue.Id);
            _venueNote.Text = _host.Venue.Description;
        }
        finally
        {
            _syncingMapVariantControls = false;
        }

        SyncScenarioTuningControls(_host.Stations);
    }

    private void SyncScenarioTuningControls(StationMap stations)
    {
        _syncingScenarioTuning = true;
        try
        {
            (int pickupValue, int pickupMaximum) =
                ResolveStationCapacityBounds(stations, StationKind.Pickup);
            (int dropValue, int dropMaximum) =
                ResolveStationCapacityBounds(stations, StationKind.Drop);
            ConfigureIntegerInput(
                _pickupCapacityInput,
                1,
                pickupMaximum,
                pickupValue,
                "上料容量");
            ConfigureIntegerInput(
                _dropCapacityInput,
                1,
                dropMaximum,
                dropValue,
                "格口容量");
            ConfigureIntegerInput(
                _taskQueueDepthInput,
                1,
                100,
                _scenarioTuning.TaskQueueDepthPerRobot,
                "每车任务队列深度");
            ConfigureIntegerInput(
                _assignmentFairnessLeadInput,
                0,
                10,
                _scenarioTuning
                    .AssignmentFairnessMaxAssignmentCountLead,
                "有界 ETA 追赶允许的累计派单次数领先量");
            ConfigureDecimalInput(
                _assignmentEtaSavingInput,
                0m,
                10_000m,
                (decimal)_scenarioTuning
                    .AssignmentMinimumEtaSavingSeconds,
                increment: 0.5m,
                decimalPlaces: 1,
                "有界 ETA 追赶所需最小节省秒数");
            ConfigureIntegerInput(
                _idleEvacuationDelayInput,
                0,
                600,
                _scenarioTuning.IdleEvacuationDelayTicks,
                "空闲车离场等待拍数");
            ConfigureIntegerInput(
                _idleEvacuationRadiusInput,
                1,
                100,
                _scenarioTuning.IdleEvacuationBufferRadiusCells,
                "空闲车缓冲格搜索半径");
            ConfigureIntegerInput(
                _routeCacheCapacityInput,
                0,
                100_000,
                _scenarioTuning.RoutePlanningCacheCapacity,
                "路径缓存容量");
            FleetTuningOptions fleetTuning =
                _host.Snapshot.ExecutionProfile.FleetTuning;
            bool trafficAwarePlanning =
                _scenarioTuning.TrafficAwarePlanning ??
                fleetTuning.TrafficAwarePlanning;
            bool automaticStrategy =
                _scenarioTuning.EnableFleetScaleStrategyPreset;
            if (automaticStrategy &&
                _scenarioTuning.TrafficAwarePlanning is null)
            {
                trafficAwarePlanning =
                    FleetScaleStrategyPresets.Resolve(
                        _host.Venue,
                        _host.Snapshot.Fleet.Robots.Count,
                        fleetTuning,
                        enabled: true,
                        _scenarioTuning.DenseFleetThreshold)
                    .Tuning.TrafficAwarePlanning;
            }
            _trafficAwarePlanningCheck.Checked =
                trafficAwarePlanning;
            _trafficAwarePlanningCheck.Enabled = !automaticStrategy;
            _hardTrafficBlockersCheck.Checked =
                _scenarioTuning.UseHardTrafficBlockers ??
                fleetTuning.UseHardTrafficBlockers;
            _hardTrafficBlockersCheck.Enabled =
                !automaticStrategy &&
                _trafficAwarePlanningCheck.Checked;
            _retreatIntoPeersPathCheck.Checked =
                _scenarioTuning.RetreatIntoPeersPath ??
                fleetTuning.RetreatIntoPeersPath;
            _avoidDeadlockReentryCheck.Checked =
                _scenarioTuning.AvoidDeadlockReentry ??
                fleetTuning.AvoidDeadlockReentry;
            _cooperativeEvacuationCheck.Checked =
                _scenarioTuning.CooperativeEvacuation ??
                fleetTuning.CooperativeEvacuation;
            _resetRecoveryBudgetCheck.Checked =
                _scenarioTuning.ResetRecoveryBudgetAfterFailure ??
                fleetTuning.ResetRecoveryBudgetAfterFailure;
            _pathSmoothingCheck.Checked =
                _scenarioTuning.EnablePathSmoothing ??
                true;
            _relayAfterDropCheck.Checked =
                _scenarioTuning.RelayAfterDrop ??
                _host.Snapshot.ExecutionProfile.Task.RelayAfterDrop;
            _goalReleaseReplanningCheck.Checked =
                _scenarioTuning.EnableGoalReleaseReplanning &&
                fleetTuning.EventDrivenReplanning &&
                fleetTuning.EventReplanTrigger ==
                    EventReplanTrigger.TargetGoalCellCleared &&
                fleetTuning.MaxEventReplansPerGoal >= 1;
            _blockedEventReplanningCheck.Checked =
                _scenarioTuning.EnableBlockedEventReplanning &&
                fleetTuning.EventDrivenReplanning &&
                fleetTuning.EventReplanTrigger ==
                    EventReplanTrigger.Blocked &&
                fleetTuning.MaxEventReplansPerGoal >= 1;
            _idleEvacuationCheck.Checked =
                _scenarioTuning.EnableIdleEvacuation;
            _idleEvacuationDelayInput.Enabled =
                _idleEvacuationCheck.Checked;
            _idleEvacuationRadiusInput.Enabled =
                _idleEvacuationCheck.Checked;
            _routePlanningCacheCheck.Checked =
                _scenarioTuning.EnableRoutePlanningCache;
            _routeCacheCapacityInput.Enabled =
                _routePlanningCacheCheck.Checked;
            _fleetScalePresetCheck.Checked = automaticStrategy;
            ConfigureIntegerInput(
                _denseFleetThresholdInput,
                1,
                10_000,
                _scenarioTuning.DenseFleetThreshold,
                "密集车队规模阈值");
            _denseFleetThresholdInput.Enabled = automaticStrategy;
            ConfigureIntegerInput(
                _leaseRecommendationMaxRobotInput,
                0,
                10_000,
                _scenarioTuning.RecommendedTimeWindowLeaseMaxRobotCount ??
                _host.Venue.RecommendedTimeWindowLeaseMaxRobotCount,
                "租约推荐车队上限；0 表示关闭推荐");
            _leaseRecommendationMaxRobotInput.Enabled =
                _host.Venue.RecommendsTimeWindowLease;
            _leaseRecommendationMaxRobotInput.AccessibleDescription =
                _host.Venue.RecommendsTimeWindowLease
                    ? "场地存在自动推荐区间时可调整上限；显式租约开关优先。"
                    : "当前场地没有自动推荐租约区间；此项不生效，请使用跨拍时间窗租约开关显式启用。";
            RealtimeEtaShadowOptions eta =
                _scenarioTuning.RealtimeEtaShadow ??
                RealtimeEtaShadowOptions.Default;
            ConfigureIntegerInput(
                _etaHorizonInput,
                1,
                64,
                eta.HorizonCells,
                "实时 ETA 短视窗格数");
            ConfigureIntegerInput(
                _etaValidityInput,
                1,
                600,
                eta.ValidityTicks,
                "实时 ETA 预测有效期");
            ConfigureIntegerInput(
                _etaSafetyBufferInput,
                0,
                600,
                eta.SafetyBufferTicks,
                "实时 ETA 安全缓冲拍数");
            _realtimeEtaShadowCheck.Checked = eta.Enabled;
            _etaHorizonInput.Enabled = eta.Enabled;
            _etaValidityInput.Enabled = eta.Enabled;
            _etaSafetyBufferInput.Enabled = eta.Enabled;
            TimeWindowLeaseOptions lease =
                _scenarioTuning.TimeWindowLease ??
                TimeWindowLeaseOptions.Recommended;
            ConfigureIntegerInput(
                _leaseHorizonInput,
                1,
                64,
                lease.HorizonCells,
                "时间窗租约前视格数");
            ConfigureIntegerInput(
                _leaseValidityInput,
                1,
                600,
                lease.ValidityTicks,
                "时间窗租约有效期");
            ConfigureIntegerInput(
                _leaseSafetyBufferInput,
                0,
                600,
                lease.SafetyBufferTicks,
                "时间窗租约安全缓冲");
            ConfigureIntegerInput(
                _leaseActivationOffsetInput,
                0,
                600,
                lease.ActivationOffsetTicks,
                "时间窗租约激活偏移");
            ConfigureIntegerInput(
                _leaseRerouteMaxInput,
                0,
                100,
                lease.MaxConflictReroutesPerGoal,
                "每目标租约冲突重规划次数");
            ConfigureIntegerInput(
                _jointLeaseRouteRobotsInput,
                0,
                16,
                lease.MaxJointLeaseRouteRobots,
                "联合租约选路车辆数上限");
            ConfigureIntegerInput(
                _contendedHorizonInput,
                1,
                lease.HorizonCells,
                lease.ContendedHorizonCells,
                "租约拥塞前视格数");
            ConfigureIntegerInput(
                _contendedHorizonLimitInput,
                0,
                10_000,
                lease.MaxContendedHorizonTicks,
                "连续拥塞前视上限；0 表示不限");
            ConfigureIntegerInput(
                _contendedHorizonCooldownInput,
                0,
                10_000,
                lease.ContendedHorizonCooldownTicks,
                "拥塞前视冷却；0 表示不冷却");
            ConfigureIntegerInput(
                _minProgressConflictInput,
                1,
                100,
                lease.MinProgressStalledConflictRobots,
                "进展收缩所需最小并发冲突车辆数");
            ConfigureIntegerInput(
                _minPressureDeferredRobotsInput,
                1,
                1_000,
                lease.MinPressureLeaseDeferredRobots,
                "压力退场所需最小并发租约暂缓车辆数");
            ConfigureIntegerInput(
                _minPressureDeferredTicksInput,
                1,
                10_000,
                lease.MinPressureLeaseDeferredTicks,
                "压力退场前最小连续暂缓拍数");
            ConfigureIntegerInput(
                _pressureLeaseSuspensionTicksInput,
                1,
                100_000,
                lease.PressureLeaseSuspensionTicks,
                "压力触发租约退场持续拍数");
            ConfigureIntegerInput(
                _pressureLeaseSuspensionProbeInput,
                0,
                100_000,
                lease.PressureLeaseSuspensionProbeTicks,
                "压力退场无进展提前回滚拍数；0 表示关闭");
            _timeWindowLeaseCheck.Checked =
                _scenarioTuning.EnableTimeWindowLease ??
                FleetScaleStrategyPresets.RecommendsTimeWindowLease(
                    _host.Venue,
                    _host.Snapshot.Fleet.Robots.Count,
                    _scenarioTuning.RecommendedTimeWindowLeaseMaxRobotCount ??
                    _host.Venue.RecommendedTimeWindowLeaseMaxRobotCount);
            _fixedLaneTrafficCheck.Checked =
                _scenarioTuning.EnableFixedLaneTraffic ??
                (!_timeWindowLeaseCheck.Checked
                 && TrafficLayoutPresetCatalog.Resolve(
                     _host.Venue,
                     _host.Snapshot.Fleet.Robots.Count)
                    is not null);
            _fixedLaneTrafficCheck.Enabled =
                !_timeWindowLeaseCheck.Checked;
            _manualTrafficLaneDirections =
                _scenarioTuning.ManualTrafficLaneDirections ??
                Array.Empty<ManualTrafficLaneDirection>();
            UpdateTrafficLaneNote();
            _leasePrefixAdmissionCheck.Checked =
                lease.EnableFarConflictPrefixAdmission;
            _selectiveLeasePreemptionCheck.Checked =
                lease.EnableSelectivePriorityPreemption;
            _adaptiveLeaseConflictCheck.Checked =
                lease.EnableAdaptiveLeaseConflictResolution;
            _leaseConflictRerouteCheck.Checked =
                lease.EnableConflictAwareRerouting;
            _initialLeaseRouteSelectionCheck.Checked =
                lease.EnableInitialLeaseAwareRouteSelection;
            _jointLeaseRouteSelectionCheck.Checked =
                lease.EnableJointLeaseAwareRouteSelection;
            _contentionAdaptiveHorizonCheck.Checked =
                lease.EnableContentionAdaptiveHorizon;
            _progressDrivenHorizonCheck.Checked =
                lease.EnableProgressDrivenHorizon;
            _pressureLeaseSuspensionCheck.Checked =
                lease.EnablePressureDrivenLeaseSuspension;
            _leaseHorizonInput.Enabled =
                _timeWindowLeaseCheck.Checked;
            _leaseValidityInput.Enabled =
                _timeWindowLeaseCheck.Checked;
            _leaseSafetyBufferInput.Enabled =
                _timeWindowLeaseCheck.Checked;
            _leaseActivationOffsetInput.Enabled =
                _timeWindowLeaseCheck.Checked;
            _leasePrefixAdmissionCheck.Enabled =
                _timeWindowLeaseCheck.Checked;
            _selectiveLeasePreemptionCheck.Enabled =
                _timeWindowLeaseCheck.Checked;
            _adaptiveLeaseConflictCheck.Enabled =
                _timeWindowLeaseCheck.Checked;
            _leaseConflictRerouteCheck.Enabled =
                _timeWindowLeaseCheck.Checked;
            _initialLeaseRouteSelectionCheck.Enabled =
                _timeWindowLeaseCheck.Checked;
            _jointLeaseRouteSelectionCheck.Enabled =
                _timeWindowLeaseCheck.Checked;
            _contentionAdaptiveHorizonCheck.Enabled =
                _timeWindowLeaseCheck.Checked;
            _pressureLeaseSuspensionCheck.Enabled =
                _timeWindowLeaseCheck.Checked;
            _progressDrivenHorizonCheck.Enabled =
                _timeWindowLeaseCheck.Checked;
            _leaseRerouteMaxInput.Enabled =
                _timeWindowLeaseCheck.Checked &&
                _leaseConflictRerouteCheck.Checked;
            _jointLeaseRouteRobotsInput.Enabled =
                _timeWindowLeaseCheck.Checked &&
                _jointLeaseRouteSelectionCheck.Checked;
            _contendedHorizonInput.Enabled =
                _timeWindowLeaseCheck.Checked &&
                (_contentionAdaptiveHorizonCheck.Checked ||
                 _progressDrivenHorizonCheck.Checked);
            _contendedHorizonLimitInput.Enabled =
                _timeWindowLeaseCheck.Checked &&
                _contentionAdaptiveHorizonCheck.Checked;
            _contendedHorizonCooldownInput.Enabled =
                _timeWindowLeaseCheck.Checked &&
                _contentionAdaptiveHorizonCheck.Checked;
            _minProgressConflictInput.Enabled =
                _timeWindowLeaseCheck.Checked &&
                _progressDrivenHorizonCheck.Checked;
            _minPressureDeferredRobotsInput.Enabled =
                _timeWindowLeaseCheck.Checked &&
                _pressureLeaseSuspensionCheck.Checked;
            _minPressureDeferredTicksInput.Enabled =
                _timeWindowLeaseCheck.Checked &&
                _pressureLeaseSuspensionCheck.Checked;
            _pressureLeaseSuspensionTicksInput.Enabled =
                _timeWindowLeaseCheck.Checked &&
                _pressureLeaseSuspensionCheck.Checked;
            _pressureLeaseSuspensionProbeInput.Enabled =
                _timeWindowLeaseCheck.Checked &&
                _pressureLeaseSuspensionCheck.Checked;
            RealtimeEtaShadowOptions observedEta =
                _scenarioTuning.RealtimeEtaShadow ??
                RealtimeEtaShadowOptions.Default;
            ConfigureIntegerInput(
                _observedDelayGainInput,
                0,
                100,
                observedEta.ObservedDelayGainPercent,
                "ETA 实测延迟反馈增益");
            _observedDelayGainInput.Enabled = eta.Enabled;
            _scenarioTuningNote.Text =
                $"当前地图可配置上料 1..{pickupMaximum}、格口 1..{dropMaximum}；" +
                "值受服务格与队列格总数约束。";
        }
        finally
        {
            _syncingScenarioTuning = false;
        }
    }

    private static (int Value, int Maximum) ResolveStationCapacityBounds(
        StationMap stations,
        StationKind kind)
    {
        IReadOnlyList<Station> selected = stations.GetByKind(kind);
        if (selected.Count == 0)
        {
            return (1, 1);
        }

        int value = selected.Min(station => station.ServiceCapacity);
        int maximum = selected.Min(station =>
            1 + stations.GetQueueCells(station.Id).Count);
        return (Math.Clamp(value, 1, maximum), maximum);
    }

    private IReadOnlyList<ShowcaseVenue> GetVenueFamilies()
    {
        var families = new List<ShowcaseVenue>();
        foreach (IGrouping<string, ShowcaseVenue> group in
                 _venues.GroupBy(
                     venue => venue.MapFamilyId,
                     StringComparer.Ordinal))
        {
            ShowcaseVenue family = group
                .OrderBy(venue => venue.MapVariantNumber)
                .ThenBy(venue => venue.Name, StringComparer.Ordinal)
                .First();
            families.Add(family);
        }

        var preferredOrder = ShowcaseVenue.Selectable
            .Select((venue, index) => (venue.MapFamilyId, index))
            .ToDictionary(
                pair => pair.MapFamilyId,
                pair => pair.index,
                StringComparer.Ordinal);
        return families
            .OrderBy(venue => preferredOrder.GetValueOrDefault(
                venue.MapFamilyId,
                int.MaxValue))
            .ThenBy(venue => venue.MapFamilyName, StringComparer.Ordinal)
            .ThenBy(venue => venue.MapFamilyId, StringComparer.Ordinal)
            .ToArray();
    }

    private void PopulateMapVariantChoices(
        string familyId,
        string selectedVariantId)
    {
        _mapVariantChoices.Clear();
        _mapVariantChoices.AddRange(
            _venues
                .Where(venue => string.Equals(
                    venue.MapFamilyId,
                    familyId,
                    StringComparison.Ordinal))
                .OrderBy(venue => venue.MapVariantNumber)
                .ThenBy(venue => venue.Name, StringComparer.Ordinal));
        _mapVariantCombo.BeginUpdate();
        try
        {
            _mapVariantCombo.Items.Clear();
            foreach (ShowcaseVenue venue in _mapVariantChoices)
            {
                _mapVariantCombo.Items.Add(venue.MapVariantLabel);
            }

            int selectedIndex = -1;
            for (int index = 0; index < _mapVariantChoices.Count; index++)
            {
                if (string.Equals(
                        _mapVariantChoices[index].Id,
                        selectedVariantId,
                        StringComparison.Ordinal))
                {
                    selectedIndex = index;
                    break;
                }
            }
            _mapVariantCombo.SelectedIndex =
                selectedIndex >= 0 && selectedIndex < _mapVariantCombo.Items.Count
                    ? selectedIndex
                    : 0;
        }
        finally
        {
            _mapVariantCombo.EndUpdate();
        }
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);

        _canvas.ResetView();
        _canvas.Focus();
        UpdateHintText();

        _simulationTimer.Start();
        RunGuardedUiOperation(
            "地图版本加载",
            LoadMapVariantsAsync);
        RunGuardedUiOperation(
            "WES DevelopmentLoopback 启动",
            StartWesEndpointsAsync);

#if DEBUG
        if (_testInvariantFault)
        {
            RunGuardedUiOperation(
                "调试不变量故障注入",
                RunInvariantFaultSmokeAsync);
        }

        if (_testManualDirectCell is { } directCell)
        {
            RunGuardedUiOperation(
                "调试人工直连",
                () => RunManualDirectSmokeAsync(directCell));
        }

#endif
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        if (e.Cancel)
        {
            return;
        }

        try
        {
            DisposeWesGatewaySynchronously();
        }
        catch (Exception ex)
        {
            if (!IsDisposed)
            {
                _eventLog.Append(
                    "故障",
                    $"WES 网关关闭失败 · {ex.Message}");
            }
        }
        finally
        {
            _simulationTimer.Stop();
            _robotCountDebounce.Stop();
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _topBarOverflowMenu.Dispose();
            _simulationTimer.Dispose();
            _robotCountDebounce.Dispose();
            try
            {
                RetryDeferredSceneCleanups();
            }
            catch (Exception ex)
            {
                _eventLog.Append(
                    "故障",
                    "旧场景延迟清理重试失败 · " +
                    FormatExceptionChain(ex));
            }

            try
            {
                DisposeWesGatewaySynchronously();
            }
            catch (Exception ex)
            {
                _eventLog.Append(
                    "故障",
                    "WES 网关释放失败 · " +
                    FormatExceptionChain(ex));
            }

            try
            {
                _host.Dispose();
            }
            catch (Exception ex)
            {
                _eventLog.Append(
                    "故障",
                    "场景宿主释放失败 · " +
                    FormatExceptionChain(ex));
            }
        }

        base.Dispose(disposing);
    }

    private void DisposeWesGatewaySynchronously()
    {
        Task.Run(
                () => _wesGatewayHost.DisposeAsync().AsTask())
            .GetAwaiter()
            .GetResult();
    }

    private readonly System.Windows.Forms.Timer _simulationTimer = new();
    private readonly int? _wesLoopbackPort;
    private readonly int? _testUiBlockOnStartMs;
    private readonly GridPosition? _testManualDirectCell;
    private readonly int? _wesTcpEventPort;
    private readonly int? _wesUdpObservationPort;
    private readonly DeviceCommandAcceptance? _testDeviceFailure;
    private readonly long _testDeviceFailureCount;
    private readonly bool _testInvariantFault;
    private readonly WesGatewayHost _wesGatewayHost;

    private async Task StartWesEndpointsAsync()
    {
        try
        {
            await _wesGatewayHost.StartAsync(
                new WesGatewayEndpointOptions(
                    _wesLoopbackPort,
                    _wesTcpEventPort,
                    _wesUdpObservationPort));
            if (IsDisposed)
            {
                return;
            }

            _eventLog.Append(
                "系统",
                "WES DevelopmentLoopback 接入服务已启动；可在 WES 页面联调");
            AppendWesGatewayDiagnostics(_wesGatewayHost.CaptureStatus());
        }
        catch (Exception ex)
        {
            _eventLog.Append("故障", $"WES 开发回环启动失败 · {ex.Message}");
        }
    }

#if DEBUG
    private async Task RunInvariantFaultSmokeAsync()
    {
        for (int i = 0; i < 50; i++)
        {
            await Task.Delay(100);
            if (_runControl.State == SimulationRunState.Running)
            {
                break;
            }
        }

        if (_runControl.State != SimulationRunState.Running)
        {
            return;
        }

        _host.Post(new CollapseTrackedPosesForDebugCommand());
    }

    private async Task RunManualDirectSmokeAsync(GridPosition target)
    {
        StartSimulationRun();
        SetManualDirectDestinationMode(true);
        await HandleCellClickedCoreAsync(new GridCellEventArgs(
            target,
            _host.Map.GetCellCenter(target)));
    }

#endif

    // ---------------------------------------------------------------- 布局装配

    private void BuildShell()
    {
        // 导航栏必须显式 Dock 到左侧。不设 Dock 时它只是一个按 Width 尺寸浮在
        // (0,0) 的普通控件，会被后停靠的顶栏直接盖住——表现就是“左边区域什么都没了”。
        _rail.Dock = DockStyle.Left;

        _rail.AddItem(NavigationIcon.Monitor, "监控");
        _rail.AddItem(NavigationIcon.Tasks, "任务");
        _rail.AddItem(NavigationIcon.Analytics, "统计");
        _rail.AddItem(NavigationIcon.Wes, "WES");
        _rail.AddItem(NavigationIcon.Settings, "设置");
        _rail.SelectionChanged += (_, index) =>
            RunGuardedUiAction(
                "切换页面",
                () => SwitchView(index));

        _statusBar.SizingGrip = false;
        _statusBar.BackColor = UiTheme.Card;
        _statusBar.Padding = new Padding(
            UiTheme.Scale(12),
            UiTheme.Scale(4),
            UiTheme.Scale(12),
            UiTheme.Scale(4));

        _hintLabel.Spring = true;
        _hintLabel.TextAlign = ContentAlignment.MiddleLeft;
        _hintLabel.AutoSize = false;
        _hintLabel.ForeColor = UiTheme.TextMuted;

        ConfigureStatusLabel(_taskLabel, UiTheme.TextPrimary);
        _taskLabel.BorderSides = ToolStripStatusLabelBorderSides.Left;
        _taskLabel.BorderStyle = Border3DStyle.Etched;

        ConfigureStatusLabel(_clockLabel, UiTheme.TextPrimary);
        _clockLabel.BorderSides = ToolStripStatusLabelBorderSides.Left;
        _clockLabel.BorderStyle = Border3DStyle.Etched;

        ConfigureStatusLabel(_robotLabel, UiTheme.TextPrimary);
        _robotLabel.BorderSides = ToolStripStatusLabelBorderSides.Left;
        _robotLabel.BorderStyle = Border3DStyle.Etched;

        ConfigureStatusLabel(_leaseLabel, UiTheme.TextMuted);
        _leaseLabel.BorderSides = ToolStripStatusLabelBorderSides.Left;
        _leaseLabel.BorderStyle = Border3DStyle.Etched;
        _leaseLabel.Visible = false;

        ConfigureStatusLabel(_etaDelayLabel, UiTheme.TextMuted);
        _etaDelayLabel.BorderSides = ToolStripStatusLabelBorderSides.Left;
        _etaDelayLabel.BorderStyle = Border3DStyle.Etched;
        _etaDelayLabel.Visible = false;

        ConfigureStatusLabel(_zoomLabel, UiTheme.TextMuted);
        _zoomLabel.BorderSides = ToolStripStatusLabelBorderSides.Left;

        ConfigureStatusLabel(_cursorLabel, UiTheme.TextMuted);
        _cursorLabel.BorderSides = ToolStripStatusLabelBorderSides.Left;

        _statusBar.Height = TextRenderer.MeasureText("监控", UiTheme.FontSmall).Height + UiTheme.Scale(14);
        _statusBar.Items.AddRange(new ToolStripItem[]
        {
            _hintLabel,
            _taskLabel,
            _clockLabel,
            _robotLabel,
            _leaseLabel,
            _etaDelayLabel,
            _zoomLabel,
            _cursorLabel,
        });
        _statusBar.Resize += (_, _) => UpdateHintText();
    }

    private static void ConfigureStatusLabel(ToolStripStatusLabel label, Color color)
    {
        label.AutoSize = true;
        label.ForeColor = color;
    }

    private void BuildTopBar()
    {
        _topBar.Dock = DockStyle.Top;
        _topBar.Height = UiTheme.Scale(TopBarHeightDesign);
        _topBar.BackColor = UiTheme.Header;
        _topBar.Paint += (_, e) =>
        {
            using var pen = new Pen(UiTheme.HeaderMuted);
            e.Graphics.DrawLine(pen, 0, _topBar.Height - 1, _topBar.Width, _topBar.Height - 1);
        };

        // 左段是实时运行指标，场地名由地图卡片与窗口标题承载。
        UpdateBrandForVenue();
        _headerMetrics.BackColor = UiTheme.Header;
        _headerMetrics.AccessibleName = "运行指标";

        StylePrimaryButton(_runButton, "开始仿真", 84);
        StyleGhostButton(_stepButton, "单步", 54);
        StyleGhostButton(_stopButton, "停止", 60);
        StyleDangerButton(_emergencyStopButton, "急停", 60);
        StyleGhostButton(_clearScreenButton, "清屏", 58);
        StyleGhostButton(_exportFaultButton, "导出故障", 92);
        StyleGhostButton(_inspectFaultButton, "检查故障", 92);
        StyleGhostButton(_topBarOverflowButton, "更多 ▾", 72);
        _overflowStepItem.Click += (_, _) => _stepButton.PerformClick();
        _overflowExportFaultItem.Click += (_, _) =>
            _exportFaultButton.PerformClick();
        _overflowArchiveFaultItem.Click += (_, _) =>
            RunGuardedUiOperation(
                "故障证据归档",
                ArchiveCurrentFaultEvidenceAsync);
        _overflowInspectFaultItem.Click += (_, _) =>
            _inspectFaultButton.PerformClick();
        _overflowFaultHistoryItem.Click += (_, _) =>
            RunGuardedUiOperation(
                "故障历史浏览",
                BrowseFaultEvidenceHistoryAsync);
        _overflowFaultReplayAuditItem.Click += (_, _) =>
            RunGuardedUiOperation(
                "故障重放审计历史",
                BrowseFaultReplayAuditHistoryAsync);
        _overflowExportTaskRepositoryItem.Click += (_, _) =>
            RunGuardedUiOperation(
                "任务仓库导出",
                ExportTaskRepositoryAsync);
        _overflowRestoreTaskRepositoryItem.Click += (_, _) =>
            RunGuardedUiOperation(
                "任务仓库恢复",
                RestoreTaskRepositoryAsync);
        _topBarOverflowMenu.Items.AddRange(new ToolStripItem[]
        {
            _overflowStepItem,
            _overflowExportFaultItem,
            _overflowArchiveFaultItem,
            _overflowInspectFaultItem,
            _overflowFaultHistoryItem,
            _overflowFaultReplayAuditItem,
            _overflowExportTaskRepositoryItem,
            _overflowRestoreTaskRepositoryItem,
        });
        _topBarOverflowMenu.Opening += (_, _) =>
        {
            _overflowStepItem.Visible = !_stepButton.Visible;
            _overflowExportFaultItem.Visible = !_exportFaultButton.Visible;
            _overflowArchiveFaultItem.Visible = true;
            _overflowInspectFaultItem.Visible = !_inspectFaultButton.Visible;
            _overflowStepItem.Enabled = _stepButton.Enabled;
            _overflowExportFaultItem.Enabled = _exportFaultButton.Enabled;
            _overflowArchiveFaultItem.Enabled =
                _exportFaultButton.Enabled && !_faultArchiveInFlight;
            _overflowInspectFaultItem.Enabled = _inspectFaultButton.Enabled;
            _overflowFaultHistoryItem.Enabled =
                !_faultHistoryBrowseInFlight;
            _overflowFaultReplayAuditItem.Enabled =
                !_faultReplayAuditHistoryInFlight;
            _overflowExportTaskRepositoryItem.Enabled =
                !_taskRepositoryIoInFlight;
            _overflowRestoreTaskRepositoryItem.Enabled =
                CanRestoreTaskRepository();
        };
        _topBarOverflowButton.ContextMenuStrip = _topBarOverflowMenu;
        _topBarOverflowButton.Click += (_, _) =>
        {
            if (_topBarOverflowMenu.Visible)
            {
                _topBarOverflowMenu.Close();
                return;
            }

            _topBarOverflowMenu.Show(
                _topBarOverflowButton,
                new Point(0, _topBarOverflowButton.Height));
        };
        _topBarOverflowButton.AccessibleName = "更多仿真与诊断操作";
        _stepButton.AccessibleName = "单步推进一个固定tick";
        _emergencyStopButton.AccessibleName = "急停全部车辆";
        _clearScreenButton.AccessibleName = "清空运行记录";
        _exportFaultButton.AccessibleName = "导出故障证据";
        _inspectFaultButton.AccessibleName = "检查故障证据";

        _faultBannerLabel.AutoSize = false;
        _faultBannerLabel.BackColor = UiTheme.StateFaultSoft;
        _faultBannerLabel.ForeColor = UiTheme.StateFault;
        _faultBannerLabel.Font = UiTheme.FontBody;
        _faultBannerLabel.TextAlign = ContentAlignment.MiddleLeft;
        _faultBannerLabel.AutoEllipsis = true;
        _faultBannerLabel.Padding =
            new Padding(UiTheme.Scale(12), 0, UiTheme.Scale(12), 0);
        _faultBannerLabel.AccessibleName = "仿真故障提示";
        _faultBannerLabel.Visible = false;

        _speedSegment.SetOptions("1×", "2×", "4×");
        _speedSegment.UsePrimaryAccent = true;
        _speedSegment.SetSelectedIndex(0);
        _speedSegment.AccessibleName = "仿真倍速";
        _speedSegment.SelectionChanged += (_, index) =>
        {
            _speedMultiplier = index switch
        {
            1 => 2,
            2 => 4,
            _ => 1,
        };
            _host.SetSpeedMultiplier(_speedMultiplier);
        };

        _topBar.Controls.Add(_headerMetrics);
        _topBar.Controls.Add(_faultBannerLabel);
        _topBar.Controls.Add(_runButton);
        _topBar.Controls.Add(_stepButton);
        _topBar.Controls.Add(_stopButton);
        _topBar.Controls.Add(_emergencyStopButton);
        _topBar.Controls.Add(_clearScreenButton);
        _topBar.Controls.Add(_exportFaultButton);
        _topBar.Controls.Add(_inspectFaultButton);
        _topBar.Controls.Add(_topBarOverflowButton);
        _topBar.Controls.Add(_speedSegment);

        // 位置在 Resize 里算：DPI 与窗口宽度都会变，写死会错位。
        _topBar.Resize += (_, _) =>
            LayoutTopBar(closeOverflowMenu: true);
    }

    /// <summary>
    /// 按实际宽度重排顶栏。左侧为运行指标，右侧为运行控制。
    /// </summary>
    private void LayoutTopBar(bool closeOverflowMenu = false)
    {
        if (_topBar.Width <= 0)
        {
            return;
        }

        if (closeOverflowMenu)
        {
            _topBarOverflowMenu.Close();
        }
        int padding = UiTheme.Scale(20);
        int gap = UiTheme.Scale(10);

        // 顶栏只保留高频安全操作。单步与故障取证仍可访问，但收进“更多”菜单，
        // 避免把验证平台能力与运行控制混成一条按钮带。
        _stepButton.Visible = false;
        _exportFaultButton.Visible = false;
        _inspectFaultButton.Visible = false;
        _topBarOverflowButton.Visible = true;

        int actionsWidth =
            _runButton.Width + gap +
            _stopButton.Width + gap +
            _emergencyStopButton.Width + gap +
            _topBarOverflowButton.Width +
            (_clearScreenButton.Visible
                ? gap + _clearScreenButton.Width
                : 0) + gap +
            _speedSegment.Width;
        var hiddenActions = new List<string>
        {
            "单步",
            "导出故障证据",
            "归档故障证据",
            "检查故障证据",
            "故障历史",
            "导出任务仓库",
            "恢复任务仓库",
        };

        _topBarOverflowButton.AccessibleDescription =
            hiddenActions.Count == 0
                ? "当前没有收起操作"
                : $"已收起操作：{string.Join("、", hiddenActions)}";

        int metricsWidth = Math.Max(
            _topBar.Width - (padding * 2) - actionsWidth - (gap * 2),
            0);
        bool faulted =
            _runControl.State == SimulationRunState.Faulted;
        _headerMetrics.Visible =
            !faulted && metricsWidth >= UiTheme.Scale(280);
        _headerMetrics.SetBounds(
            padding,
            0,
            metricsWidth,
            _topBar.Height);
        _faultBannerLabel.Visible = faulted && metricsWidth > 0;
        _faultBannerLabel.SetBounds(
            padding,
            0,
            metricsWidth,
            _topBar.Height);

        // 常规运行控制固定可见：倍速、清屏、更多、急停、停止、开始/暂停/继续。
        // 任务创建和取消属于业务层，放在任务页，不占用仿真控制的位置。
        int right = _topBar.Width - padding;

        right = PlaceRight(_speedSegment, right);
        if (_clearScreenButton.Visible)
        {
            right -= gap;
            right = PlaceRight(_clearScreenButton, right);
        }

        right -= gap;
        right = PlaceRight(_topBarOverflowButton, right);
        right -= gap;
        right = PlaceRight(_emergencyStopButton, right);
        right -= gap;

        right = PlaceRight(_stopButton, right);
        right -= gap;

        _ = PlaceRight(_runButton, right);
    }

    /// <summary>把一个控件按右对齐放好，返回其左边界。</summary>
    private static int PlaceRight(Control control, int right)
    {
        int top = Math.Max((control.Parent!.Height - control.Height) / 2, 0);
        control.SetBounds(right - control.Width, top, control.Width, control.Height);
        return control.Left;
    }

    private void BuildMonitorView()
    {
        _mapArea.Dock = DockStyle.Fill;
        _mapArea.CornerRadius = UiTheme.Scale(12);
        _mapArea.Padding = new Padding(
            UiTheme.Scale(8),
            UiTheme.Scale(6),
            UiTheme.Scale(8),
            UiTheme.Scale(8));

        // 地图卡片：标题条 + 画布 + 图例。画布**不能**放进 CardPanel 的 Body 里
        // （容器会抢键盘消息），因此卡片只做上下两条带，中间留给直接挂在窗体上的画布。
        // 地图卡片只承载标题条，高度必须不小于标题条本身，否则内容区被压成负高度，
        // 标题会与下方内容重叠。
        _mapCard.Dock = DockStyle.Top;
        _mapCard.Height = CardPanel.MinimumHeaderHeight;
        _mapCard.MetaLabel.Width = UiTheme.Scale(220);

        // 监控页曾经在顶栏下面摆四个 KPI 卡片（产能/在线车辆/进行中任务/格口占用）。
        // 去掉了：其中三个与右侧面板、底部状态栏的数值重复，剩下的产能也不需要常驻，
        // 整条 KPI 带只会把地图往下推、挤掉视觉重心。要到统计口径请到「统计」页。

        _sidePanelCard.Dock = DockStyle.Right;
        _sidePanelCard.Width = ResolveSidePanelWidth();
        _sidePanelCard.Body.Padding = Padding.Empty;
        _sidePanel.Dock = DockStyle.Fill;
        _sidePanelCard.AddContent(_sidePanel);
        _sidePanel.AddTab("车辆");
        _sidePanel.AddTab("任务");
        _sidePanel.AddTab("格口");
        StyleDangerButton(_singleRobotEmergencyButton, "急停选中车", 108);
        _singleRobotEmergencyButton.AccessibleName = "急停当前选中车辆";
        _singleRobotEmergencyButton.Click += (_, _) =>
            RunGuardedUiOperation(
                "单车急停",
                ToggleSelectedRobotEmergencyAsync);
        _sidePanelCard.AddHeaderControl(_singleRobotEmergencyButton);
        _sidePanel.SelectionChanged += (_, _) =>
        {
            // 切页需要一套完整的视觉状态才能给车辆列表上色，因此走整条刷新链，
            // 而不是只调 RefreshSidePanel——只调它就拿不到 visualStates。
            RefreshEverything(_host.Snapshot);
        };

        _sidePanel.RowClicked += (_, key) =>
        {
            // 只有车辆页签的行带 key，任务/格口行的点击会落到这里也无害：
            // SelectRobot 会校验该编号是否真在车队里。
            SelectRobot(key);
        };

        StyleGhostButton(_manualHeadingModeButton, string.Empty, 146);
        _manualHeadingModeButton.Click += (_, _) =>
            SetFreeHeadingMode(!_freeHeadingMode);
        UpdateManualHeadingModeButton();
        _mapCard.AddHeaderControl(_manualHeadingModeButton);

        StyleGhostButton(_destinationModeButton, string.Empty, 146);
        _destinationModeButton.Click += (_, _) =>
            SetManualDirectDestinationMode(!_manualDirectDestinationMode);
        UpdateDestinationModeButton();
        _mapCard.AddHeaderControl(_destinationModeButton);

        StyleGhostButton(_fitViewButton, "适配视图", 94);
        _fitViewButton.Variant = UiButtonVariant.Quiet;
        _fitViewButton.AccessibleName = "适配地图视图";
        _fitViewButton.Click += (_, _) =>
        {
            _canvas.ResetView();
            _canvas.Focus();
        };
        _mapCard.AddHeaderControl(_fitViewButton);

        StyleGhostButton(_mapLayerButton, "图层 ▾", 82);
        _mapLayerButton.Variant = UiButtonVariant.Quiet;
        _mapLayerButton.AccessibleName = "地图图层";
        BuildMapLayerMenu();
        _mapLayerButton.Click += (_, _) => _mapLayerMenu.Show(
            _mapLayerButton,
            new Point(0, _mapLayerButton.Height));
        _mapCard.AddHeaderControl(_mapLayerButton);

        StyleGhostButton(_sidePanelToggleButton, "显示态势", 92);
        _sidePanelToggleButton.Variant = UiButtonVariant.Quiet;
        _sidePanelToggleButton.AccessibleName = "显示业务态势侧栏";
        _sidePanelToggleButton.Click += (_, _) =>
        {
            _sidePanelExpanded = !_sidePanelExpanded;
            UpdateSidePanelVisibility();
            _canvas.Focus();
        };
        _mapCard.AddHeaderControl(_sidePanelToggleButton);

        _mapLegend.Dock = DockStyle.Bottom;
        _mapLegend.SetItems(new[]
        {
            new MapLegend.Item("空闲 · 无任务", UiTheme.AgvIdle, false, "空闲"),
            new MapLegend.Item("有任务 · 含等待/作业", UiTheme.AgvCarrying, false, "任务中"),
            new MapLegend.Item("上货/卸货中", UiTheme.AgvDropping, false, "站点作业"),
            new MapLegend.Item("死锁", UiTheme.AgvDeadlocked, false, "死锁"),
            new MapLegend.Item("上料口", UiTheme.PickupFill, true, "上料"),
            new MapLegend.Item("格口空间", UiTheme.ChuteIdleFill, true, "格口"),
            new MapLegend.Item("工作区域", UiTheme.LaneFill, true, "作业区"),
            new MapLegend.Item(
                "预约窗口·路径预留",
                UiTheme.StateWarn,
                true,
                "预约"),
            new MapLegend.Item("阻塞格", UiTheme.StateFault, true, "阻塞"),
        });
        _mapLegend.SetHint(DefaultMapLegendHint);

        // 运行记录：横贯监控页底部，完整保留事件流，不塞进右侧业务栏。
        // 高度按「表头 + N 行实测行高」反推，写死像素在 144 DPI 下必然算错。
        _eventCard.Dock = DockStyle.Bottom;
        _eventCard.Height = ResolveEventCardHeight();
        _eventLog.Dock = DockStyle.Fill;
        _eventLog.BackColor = UiTheme.Card;
        _eventCard.AddContent(_eventLog);
        _eventCard.Body.Padding = new Padding(UiTheme.Scale(4), UiTheme.Scale(4), UiTheme.Scale(4), UiTheme.Scale(4));

        _canvas.Dock = DockStyle.Fill;
        _canvas.SetMap(_host.Map);
        _canvas.SetViewContentBounds(_host.Venue.FocusBounds);
        ApplySiteLayers();

        _mapCard.Title = "场地布局";
        UpdateMapCardMeta();

        // Fill 控件先加入，随后是底部图例和顶部标题；WinForms 按逆 z-order 停靠。
        _mapArea.Controls.Add(_canvas);
        _mapArea.Controls.Add(_mapLegend);
        _mapArea.Controls.Add(_mapCard);
        UpdateSidePanelVisibility();
    }

    /// <summary>顶栏标题跟随当前场地；窗口标题也只保留场地名。</summary>
    private void UpdateBrandForVenue()
    {
        Text = $"RCS · {_host.Venue.Name}";
    }

    private void UpdateMapCardMeta()
    {
        _mapCard.Meta =
            $"{_host.Venue.Name} · {_host.Map.Rows} × {_host.Map.Columns} 格 · " +
            $"单格 {_host.Map.CellSizeMeters:0.00} m";
    }

    /// <summary>
    /// 把场地语义图层推给画布。开关状态由三个显示开关字段决定。
    /// </summary>
    /// <remarks>
    /// 读字段而不是读 <see cref="CheckBox.Checked"/>：本方法会在设置页建好之前被调用，
    /// 那时复选框一律是 false，直接把站点图层清空了。
    /// </remarks>
    private void ApplySiteLayers()
    {
        _canvas.SetSiteLayers(
            _showStations ? _host.Stations : StationMap.Empty,
            ZoneMap.Empty,
            _host.Venue.Lanes);
    }

    private void BuildMapLayerMenu()
    {
        _mapLayerMenu.ShowImageMargin = false;
        _mapLayerMenu.ShowCheckMargin = true;
        _mapLayerMenu.BackColor = UiTheme.Card;
        _mapLayerMenu.Font = UiTheme.FontBody;
        _mapLayerMenu.Renderer = new ToolStripProfessionalRenderer(new MapLayerMenuColors());
        _mapLayerMenu.Items.AddRange(new ToolStripItem[]
        {
            _layerStationsItem,
            _layerPathsItem,
            _layerDynamicReservationsItem,
        });

        _layerStationsItem.Click += (_, _) => SetStationsVisible(_layerStationsItem.Checked);
        _layerPathsItem.Click += (_, _) => SetPathsVisible(_layerPathsItem.Checked);
        _layerDynamicReservationsItem.Click += (_, _) =>
            SetDynamicReservationsVisible(
                _layerDynamicReservationsItem.Checked);
        SyncLayerVisibilityControls();
    }

    private void SyncLayerVisibilityControls()
    {
        _layerStationsItem.Checked = _showStations;
        _layerPathsItem.Checked = _showPaths;
        _layerDynamicReservationsItem.Checked =
            _showDynamicReservations;

        _showLabelCheck.Checked = _showStations;
    }

    private void SetStationsVisible(bool visible)
    {
        if (_showStations == visible)
        {
            SyncLayerVisibilityControls();
            return;
        }

        _showStations = visible;
        SyncLayerVisibilityControls();
        ApplySiteLayers();
        _eventLog.Append("参数", _showStations ? "站点图层已显示" : "站点图层已隐藏");
        _canvas.Focus();
    }

    private void SetPathsVisible(bool visible)
    {
        if (_showPaths == visible)
        {
            SyncLayerVisibilityControls();
            return;
        }

        _showPaths = visible;
        SyncLayerVisibilityControls();
        _canvas.SetPathsVisible(_showPaths);
        _eventLog.Append("参数", _showPaths ? "规划路线已显示" : "规划路线已隐藏");
        _canvas.Focus();
    }

    private void SetDynamicReservationsVisible(bool visible)
    {
        if (_showDynamicReservations == visible)
        {
            SyncLayerVisibilityControls();
            return;
        }

        _showDynamicReservations = visible;
        SyncLayerVisibilityControls();
        _canvas.SetDynamicReservationsVisible(
            _showDynamicReservations);
        _eventLog.Append(
            "参数",
            _showDynamicReservations
                ? "动态预约窗口已显示"
                : "动态预约窗口已隐藏");
        _canvas.Focus();
    }

    private void BuildTaskView()
    {
        _taskView.Dock = DockStyle.Fill;
        _taskView.BackColor = UiTheme.Shell;
        _taskView.Padding = new Padding(UiTheme.Scale(24), UiTheme.Scale(18), UiTheme.Scale(24), UiTheme.Scale(18));

        var container = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = UiTheme.Shell,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
        };
        container.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

        // 产能条行高必须含标题条：CardPanel 的标题条自己吃掉 54px，
        // 早前这一行只给了 52 设计像素（→78px），内容区只剩 24px，
        // 而 9pt 粗体实测行高约 26px，文字下半截就被切掉了。
        int throughputRowHeight =
            CardPanel.MinimumHeaderHeight
            + Math.Max(TextRenderer.MeasureText("完成 0 · 失败 0 · 取消 0", UiTheme.FontTitle).Height, UiTheme.Scale(26))
            + UiTheme.Scale(14);
        container.RowStyles.Add(new RowStyle(SizeType.Absolute, throughputRowHeight));
        container.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        // 产能条：一行文本 + 一行说明。
        // 「完成 N · 失败 N · 取消 N」这一行的措辞是窗口级验收脚本的读取契约
        // （tools/verify-m6-sorting.ps1 的 GetThroughput），改动前须同步脚本。
        _throughputLabel.Text = "完成 0 · 失败 0 · 取消 0";
        _throughputLabel.Font = UiTheme.FontTitle;
        _throughputLabel.ForeColor = UiTheme.TextPrimary;
        _throughputLabel.BackColor = UiTheme.Card;
        _throughputLabel.Dock = DockStyle.Fill;
        _throughputLabel.TextAlign = ContentAlignment.MiddleLeft;
        _throughputLabel.Padding = new Padding(UiTheme.Scale(20), 0, UiTheme.Scale(16), 0);

        var throughputCard = new CardPanel("分拣任务 · 产能统计", "Simulated Time Based")
        {
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 0, 0, UiTheme.Scale(8)),
        };
        throughputCard.AddContent(_throughputLabel);
        throughputCard.Body.Padding = Padding.Empty;
        container.Controls.Add(throughputCard, 0, 0);

        var tableCard = new CardPanel("任务列表", "选择未完成任务后可取消")
        {
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
        };

        _taskToolbar.Dock = DockStyle.Top;
        _taskToolbar.Height = UiTheme.Scale(56);
        _taskToolbar.BackColor = UiTheme.Card;
        _taskToolbar.Padding = new Padding(
            UiTheme.Scale(16),
            UiTheme.Scale(10),
            UiTheme.Scale(16),
            UiTheme.Scale(8));

        _taskFilterSegment.SetOptions("全部", "执行中", "已完成", "异常");
        _taskFilterSegment.SetSelectedIndex(0);
        _taskFilterSegment.AccessibleName = "任务状态筛选";
        _taskFilterSegment.Top = UiTheme.Scale(11);
        _taskFilterSegment.Left = UiTheme.Scale(16);

        _taskSearchInput.Font = UiTheme.FontBody;
        _taskSearchInput.ForeColor = UiTheme.TextPrimary;
        _taskSearchInput.BackColor = UiTheme.Card;
        _taskSearchInput.BorderStyle = BorderStyle.FixedSingle;
        _taskSearchInput.PlaceholderText = "搜索任务号、站点或车辆";
        _taskSearchInput.AccessibleName = "搜索任务";
        _taskSearchInput.Height = UiTheme.Scale(36);
        _taskSearchInput.Width = UiTheme.Scale(270);
        _taskSearchInput.Top = UiTheme.Scale(10);

        StyleGhostButton(_createTaskButton, "派发模拟任务", 128);
        StyleGhostButton(_cancelTaskButton, "取消所选任务", 124);
        _createTaskButton.Variant = UiButtonVariant.Blue;
        StyleGhostButton(_exportTaskFlowButton, "归档任务流", 112);
        StyleGhostButton(_taskHistoryButton, "任务历史", 100);
        _createTaskButton.AccessibleName = "派发模拟任务";
        _cancelTaskButton.AccessibleName = "取消所选任务";
        _exportTaskFlowButton.AccessibleName = "归档任务流快照到历史目录";
        _taskHistoryButton.AccessibleName = "浏览任务流历史";

        _taskToolbar.Controls.Add(_taskFilterSegment);
        _taskToolbar.Controls.Add(_createTaskButton);
        _taskToolbar.Controls.Add(_cancelTaskButton);
        _taskToolbar.Controls.Add(_exportTaskFlowButton);
        _taskToolbar.Controls.Add(_taskHistoryButton);
        _taskToolbar.Controls.Add(_taskSearchInput);
        _taskToolbar.Resize += (_, _) => LayoutTaskToolbar();

        _taskTable.Dock = DockStyle.Fill;
        tableCard.AddContent(_taskTable);
        tableCard.AddContent(_taskToolbar);
        tableCard.Body.Padding = new Padding(0, 0, 0, 0);
        container.Controls.Add(tableCard, 0, 1);

        _taskView.Controls.Add(container);
        LayoutTaskToolbar();
    }

    /// <summary>任务工具条按可用宽度重排，右侧始终为滚动表格和卡片边框留出安全距离。</summary>
    private void LayoutTaskToolbar()
    {
        if (_taskToolbar.ClientSize.Width <= 0)
        {
            return;
        }

        int leftInset = UiTheme.Scale(16);
        int rightInset = UiTheme.Scale(18);
        int actionGap = UiTheme.Scale(8);
        int searchGap = UiTheme.Scale(12);
        int actionsWidth =
            _createTaskButton.Width
            + actionGap
            + _cancelTaskButton.Width
            + actionGap
            + _exportTaskFlowButton.Width
            + actionGap
            + _taskHistoryButton.Width;
        int minimumSearchWidth = UiTheme.Scale(120);
        int requiredSingleRow =
            leftInset + _taskFilterSegment.Width + searchGap + actionsWidth +
            UiTheme.Scale(24) + minimumSearchWidth + rightInset;
        bool twoRows =
            _taskToolbar.ClientSize.Width < requiredSingleRow;

        _taskToolbar.Height = UiTheme.Scale(twoRows ? 96 : 56);
        _taskFilterSegment.Left = leftInset;
        _taskFilterSegment.Top = UiTheme.Scale(twoRows ? 10 : 11);

        if (twoRows)
        {
            int searchWidth = Math.Min(
                UiTheme.Scale(270),
                Math.Max(
                    _taskToolbar.ClientSize.Width -
                        _taskFilterSegment.Right -
                        searchGap -
                        rightInset,
                    UiTheme.Scale(80)));
            _taskSearchInput.Width = searchWidth;
            _taskSearchInput.Left = Math.Max(
                _taskToolbar.ClientSize.Width - searchWidth - rightInset,
                _taskFilterSegment.Right + searchGap);
            _taskSearchInput.Top = UiTheme.Scale(10);

            _createTaskButton.Left = leftInset;
            _createTaskButton.Top = UiTheme.Scale(54);
            _cancelTaskButton.Left =
                _createTaskButton.Right + actionGap;
            _cancelTaskButton.Top = _createTaskButton.Top;
            _exportTaskFlowButton.Left =
                _cancelTaskButton.Right + actionGap;
            _exportTaskFlowButton.Top = _createTaskButton.Top;
            _taskHistoryButton.Left =
                _exportTaskFlowButton.Right + actionGap;
            _taskHistoryButton.Top = _createTaskButton.Top;
            return;
        }

        int actionTop = Math.Max(
            (_taskToolbar.ClientSize.Height - _createTaskButton.Height) / 2,
            0);
        _createTaskButton.Left = _taskFilterSegment.Right + searchGap;
        _createTaskButton.Top = actionTop;
        _cancelTaskButton.Left = _createTaskButton.Right + actionGap;
        _cancelTaskButton.Top = actionTop;
        _exportTaskFlowButton.Left = _cancelTaskButton.Right + actionGap;
        _exportTaskFlowButton.Top = actionTop;
        _taskHistoryButton.Left =
            _exportTaskFlowButton.Right + actionGap;
        _taskHistoryButton.Top = actionTop;

        int actionsRight = _taskHistoryButton.Right;
        int available = Math.Max(
            _taskToolbar.ClientSize.Width -
                actionsRight -
                UiTheme.Scale(24) -
                rightInset,
            minimumSearchWidth);
        _taskSearchInput.Width = Math.Min(UiTheme.Scale(270), available);
        _taskSearchInput.Left = Math.Max(
            _taskToolbar.ClientSize.Width - _taskSearchInput.Width - rightInset,
            actionsRight + searchGap);
        _taskSearchInput.Top = UiTheme.Scale(10);
    }

    private void BuildStatsView()
    {
        _statsView.Dock = DockStyle.Fill;
        _statsView.BackColor = UiTheme.Shell;
        _statsView.Padding = new Padding(UiTheme.Scale(24), UiTheme.Scale(18), UiTheme.Scale(24), UiTheme.Scale(18));

        var container = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 15,
            BackColor = UiTheme.Shell,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
        };
        container.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        container.RowStyles.Add(new RowStyle(SizeType.Absolute, StatsOverviewBar.RequiredHeight + UiTheme.Scale(12)));
        container.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        container.RowStyles.Add(
            new RowStyle(SizeType.Absolute, StatsAttributionRowHeight));

        _statKpiArea.Dock = DockStyle.Fill;
        _statKpiArea.BackColor = UiTheme.Shell;

        _statOverview.Dock = DockStyle.Fill;
        _statKpiArea.Controls.Add(_statOverview);
        container.Controls.Add(_statKpiArea, 0, 0);

        var body = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = UiTheme.Shell,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
        };
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, UiTheme.Scale(400)));
        body.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        var chartCard = new CardPanel("分时产能", "每 30 s 仿真时间完成的任务数")
        {
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 0, UiTheme.Scale(14), 0),
        };
        StyleGhostButton(_compareExperimentButton, "比较实验", 92);
        StyleGhostButton(_exportExperimentButton, "导出实验", 92);
        chartCard.AddHeaderControl(_compareExperimentButton);
        chartCard.AddHeaderControl(_exportExperimentButton);
        _throughputChart.Dock = DockStyle.Fill;
        _throughputChart.SetEmptyText(
            ThroughputEmptyHintText);
        _throughputEmptyHint.Text = ThroughputEmptyHintText;
        _throughputEmptyHint.Dock = DockStyle.Fill;
        _throughputEmptyHint.BackColor = UiTheme.Card;
        _throughputEmptyHint.ForeColor = UiTheme.TextMuted;
        _throughputEmptyHint.Font = UiTheme.FontBody;
        _throughputEmptyHint.TextAlign = ContentAlignment.MiddleCenter;
        _throughputEmptyHint.AccessibleName = "暂无完成记录";
        _throughputChart.Controls.Add(_throughputEmptyHint);
        _throughputEmptyHint.BringToFront();
        chartCard.AddContent(_throughputChart);
        body.Controls.Add(chartCard, 0, 0);

        _chuteFlowCard.Dock = DockStyle.Fill;
        _chuteFlowCard.Margin = Padding.Empty;
        _chuteFlowList.Dock = DockStyle.Fill;
        _chuteFlowList.FilterPlaceholder = "筛选格口";
        _chuteFlowList.AddTab("格口");
        _chuteFlowCard.AddContent(_chuteFlowList);
        _chuteFlowCard.Body.Padding = new Padding(0, 0, 0, 0);
        body.Controls.Add(_chuteFlowCard, 1, 0);

        container.Controls.Add(body, 0, 1);

        var attributionCard = new CardPanel(
            "执行与规划归因",
            "handoff 路径准备与逐车执行前沿即时规划")
        {
            Dock = DockStyle.Fill,
            Margin = new Padding(0, UiTheme.Scale(12), 0, 0),
        };
        _pathPlanningAttribution.Dock = DockStyle.Fill;
        // AutoEllipsis 会在长文本溢出时自动弹出 Tooltip；该 Tooltip 会随
        // 指标刷新反复重新计时，表现为标签持续闪烁。这里改为在卡片内稳定换行。
        _pathPlanningAttribution.AutoEllipsis = false;
        _pathPlanningAttribution.AutoSize = false;
        _pathPlanningAttribution.TextAlign = ContentAlignment.MiddleLeft;
        _pathPlanningAttribution.BackColor = UiTheme.Card;
        _pathPlanningAttribution.ForeColor = UiTheme.TextPrimary;
        _pathPlanningAttribution.Font = UiTheme.FontBody;
        _pathPlanningAttribution.Padding = new Padding(UiTheme.Scale(4));
        _pathPlanningAttribution.AccessibleName = "执行与规划归因";
        attributionCard.AddContent(_pathPlanningAttribution);
        container.Controls.Add(attributionCard, 0, 2);

        _statsView.Controls.Add(container);
    }

    /// <summary>
    /// WES 联调页复用独立控制台的协议客户端视图。
    /// 页面只通过本机端点访问 RCS，不持有场景或任务对象。
    /// </summary>
    private void BuildWesView()
    {
        _wesView.Dock = DockStyle.Fill;
        _wesView.BackColor = UiTheme.Shell;
        _wesView.Padding = new Padding(
            UiTheme.Scale(8),
            UiTheme.Scale(4),
            UiTheme.Scale(8),
            UiTheme.Scale(8));

        _wesConsoleView.Dock = DockStyle.Fill;
        _wesView.Controls.Add(_wesConsoleView);
    }

    private void BuildSettingsView()
    {
        _settingsView.Dock = DockStyle.Fill;
        _settingsView.BackColor = UiTheme.Shell;
        _settingsView.Padding = new Padding(UiTheme.Scale(24), UiTheme.Scale(18), UiTheme.Scale(24), UiTheme.Scale(18));
        _settingsView.AutoScroll = true;

        // 行高按内容实测累加，不写死绝对值。
        // 写死时「任务与显示」那张卡里第三个复选框会被裁掉——
        // 三个复选框加间距已超过原先给的高度；
        // 而三张卡片的行高各自写死，也会让卡片高度与内容多少脱钩。
        var venueCard = BuildVenueCard();
        var algorithmCard = BuildAlgorithmSettingsCard();
        var fleetCard = BuildFleetSettingsCard();
        var motionCard = BuildMotionSettingsCard();
        var displayCard = BuildDisplaySettingsCard();

        // 先让容器按默认尺寸完成一次布局，否则子控件的 Height 还是构造时的初始值，
        // 量出来的卡片高度会明显偏小（实测某张卡只量到 206px，内容需要 400+px）。
        _settingsView.Controls.Add(venueCard);
        _settingsView.Controls.Add(algorithmCard);
        _settingsView.Controls.Add(fleetCard);
        _settingsView.Controls.Add(motionCard);
        _settingsView.Controls.Add(displayCard);
        _settingsView.PerformLayout();

        // 用绝对定位纵向堆叠，理由见 RelayoutSettingsCards 的注释。
        foreach (CardPanel card in new[]
                 {
                     venueCard,
                     algorithmCard,
                     fleetCard,
                     motionCard,
                     displayCard,
                 })
        {
            card.Dock = DockStyle.None;
            card.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        }

        _settingsCards = new[]
        {
            venueCard,
            algorithmCard,
            fleetCard,
            motionCard,
            displayCard,
        };

        // 初始先按当前量到的宽度摆一遍，真实尺寸在窗口定下来后再重排。
        RelayoutSettingsCards();

        // 卡片是绝对定位，不跟着重排就会停在旧宽度上。
        _settingsView.Resize += (_, _) => RelayoutSettingsCards();

        // 构建时窗口还没定尺寸，ClientSize 可能仍是初始值，
        // 首次可见时再按真实宽度重排一次。
        _settingsView.VisibleChanged += (_, _) =>
        {
            if (_settingsView.Visible)
            {
                RelayoutSettingsCards();
            }
        };
    }

    /// <summary>设置页卡片，按此顺序自上而下摆放。</summary>
    private CardPanel[] _settingsCards = Array.Empty<CardPanel>();

    /// <summary>按当前视图宽度重新摆放三张设置卡片，左对齐、宽度一致、高度按内容实测。</summary>
    /// <remarks>
    /// 走绝对定位而不是 <see cref="TableLayoutPanel"/>：后者的绝对行高必须在布局前算好，
    /// 而布局前量不到真实内容高度，正好构成死循环——结果是卡片高度与实际内容脱钩，
    /// 内容多的卡被裁、内容少的卡留一大片空白。
    /// </remarks>
    private void RelayoutSettingsCards()
    {
        if (_settingsCards.Length == 0)
        {
            return;
        }

        int available = _settingsView.ClientSize.Width - _settingsView.Padding.Horizontal;
        if (available <= 0)
        {
            return;
        }

        int cardGap = UiTheme.Scale(12);
        int y = _settingsView.Padding.Top;
        int left = _settingsView.Padding.Left;

        // 场地卡与算法卡横跨整行；其余设置按可用宽度选择单列或双列。
        // 宽屏仍纵向堆会留下大块无意义留白，也让滑杆过长、读数离轨道过远。
        CardPanel venueCard = _settingsCards[0];
        venueCard.SetBounds(left, y, available, CardHeight(venueCard));
        y = venueCard.Bottom + cardGap;

        CardPanel algorithmCard = _settingsCards[1];
        algorithmCard.SetBounds(left, y, available, CardHeight(algorithmCard));
        y = algorithmCard.Bottom + cardGap;

        bool twoColumns = available >= UiTheme.Scale(SettingsTwoColumnMinWidthDesign);
        if (twoColumns)
        {
            int columnGap = UiTheme.Scale(12);
            int columnWidth = Math.Max((available - columnGap) / 2, UiTheme.Scale(360));

            CardPanel fleetCard = _settingsCards[2];
            CardPanel motionCard = _settingsCards[3];
            int rowHeight = Math.Max(CardHeight(fleetCard), CardHeight(motionCard));
            fleetCard.SetBounds(left, y, columnWidth, rowHeight);
            motionCard.SetBounds(left + columnWidth + columnGap, y, columnWidth, rowHeight);
            y += rowHeight + cardGap;

            CardPanel displayCard = _settingsCards[4];
            displayCard.SetBounds(left, y, available, CardHeight(displayCard));
            return;
        }

        for (int i = 2; i < _settingsCards.Length; i++)
        {
            CardPanel card = _settingsCards[i];
            card.SetBounds(left, y, available, CardHeight(card));
            y = card.Bottom + cardGap;
        }
    }

    /// <summary>卡片总高（含外层 Margin），供 <see cref="TableLayoutPanel"/> 的绝对行高使用。</summary>
    /// <remarks>
    /// <para>
    /// 不能直接用 <see cref="CardPanel.Body"/> 的 <c>PreferredSize</c>：内容区是 <c>Dock=Fill</c>，
    /// 它的首选尺寸由父容器反推，不反映子控件真实需求，量出来永远是当前高度。
    /// 所以这里逐个子控件累加。
    /// </para>
    /// <para>
    /// 必须计入 <see cref="Control.Margin"/>：<c>TableLayoutPanel</c> 的绝对行高包含外边距，
    /// 漏掉这一项会让每张卡片比行高矮一截，卡片之间出现宽窄不一的缝。
    /// </para>
    /// </remarks>
    private static int CardHeight(CardPanel card)
    {
        // 先布局一次，让 AutoSize 的内容面板把高度算出来；否则量到的还是构造时的初始值。
        card.Body.PerformLayout();

        int content = 0;

        foreach (Control child in card.Body.Controls)
        {
            content += child.Height + child.Margin.Vertical;
        }

        return CardPanel.MinimumHeaderHeight + card.Body.Padding.Vertical + content + card.Margin.Vertical;
    }

    /// <summary>
    /// 场地切换卡片。四个内置场地按「由易到难」排列，切换时整份重建场景。
    /// </summary>
    /// <remarks>
    /// 换场地会清空任务表与产能统计：新场地的站点坐标不同，旧任务引用的站点
    /// 新场地里可能不存在，留着只会产生一批永远不可能完成的任务。
    /// </remarks>
    private CardPanel BuildVenueCard()
    {
        var card = new CardPanel(
            "地图导入与场景",
            _mapImportRequired
                ? "请先导入 JSON 地图；导入成功后才开放监控与仿真"
                : "切换后重建场景，任务与统计归零")
        {
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 0, 0, UiTheme.Scale(10)),
        };

        var layout = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = false,
            BackColor = UiTheme.Card,
            Padding = new Padding(0, UiTheme.Scale(4), 0, 0),
            Margin = Padding.Empty,
        };

        IReadOnlyList<ShowcaseVenue> families = GetVenueFamilies();
        _venueSegment.SetOptions(families
            .Select(v => v.MapFamilyName)
            .ToArray());
        _venueSegment.Text = "场地切换";
        _venueSegment.AccessibleName = "场地切换";
        _venueSegment.Margin = new Padding(0, 0, 0, UiTheme.Scale(8));

        // 场地说明按容器宽度自动换行，不写死宽度：
        // 写死 760 设计像素时，窗口变窄会溢出到卡片外，窗口变宽又留一大片空白。
        _venueNote.Text = families[0].Description;
        _venueNote.Font = UiTheme.FontSmall;
        _venueNote.ForeColor = UiTheme.TextMuted;
        _venueNote.BackColor = UiTheme.Card;
        _venueNote.AutoSize = false;
        _venueNote.Height = TextRenderer.MeasureText("国", UiTheme.FontSmall).Height * 2 + UiTheme.Scale(8);
        _venueNote.Margin = new Padding(0, 0, 0, UiTheme.Scale(4));

        layout.Controls.Add(_venueSegment);
        layout.Controls.Add(_venueNote);

        var variantRow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            AutoSize = true,
            BackColor = UiTheme.Card,
            Margin = new Padding(0, 0, 0, UiTheme.Scale(4)),
            Padding = Padding.Empty,
        };
        _mapVariantLabel.Text = "地图版本";
        _mapVariantLabel.AutoSize = true;
        _mapVariantLabel.Anchor = AnchorStyles.Left;
        _mapVariantLabel.Font = UiTheme.FontSmall;
        _mapVariantLabel.ForeColor = UiTheme.TextMuted;
        _mapVariantLabel.Margin = new Padding(0, 0, UiTheme.Scale(8), 0);
        _mapVariantCombo.DropDownStyle = ComboBoxStyle.DropDownList;
        _mapVariantCombo.AccessibleName = "地图版本";
        _mapVariantCombo.Width = UiTheme.Scale(190);
        _mapVariantCombo.Margin = Padding.Empty;
        variantRow.Controls.Add(_mapVariantLabel);
        variantRow.Controls.Add(_mapVariantCombo);
        layout.Controls.Add(variantRow);

        var mapActions = new FlowLayoutPanel
        {
            AutoSize = true,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            BackColor = UiTheme.Card,
            Margin = new Padding(0, 0, 0, UiTheme.Scale(4)),
            Padding = Padding.Empty,
        };
        if (_mapImportRequired)
        {
            StylePrimaryButton(_openMapButton, "导入 JSON 地图", 128);
        }
        else
        {
            StyleGhostButton(_openMapButton, "打开地图", 88);
        }
        StyleGhostButton(_saveMapButton, "保存地图", 88);
        StyleGhostButton(_saveMapVersionButton, "保存地图版本", 112);
        StyleGhostButton(_discardMapEditButton, "放弃编辑", 88);
        _openMapButton.AccessibleName = _mapImportRequired
            ? "导入 JSON 地图"
            : "打开地图文件";
        _saveMapButton.AccessibleName = "保存当前地图文件";
        _saveMapVersionButton.AccessibleName = "保存当前地图编辑为新版本";
        _discardMapEditButton.AccessibleName = "放弃当前地图编辑";
        _openMapButton.Margin = new Padding(0, 0, UiTheme.Scale(8), 0);
        _saveMapButton.Margin = new Padding(0, 0, UiTheme.Scale(8), 0);
        _saveMapVersionButton.Margin = new Padding(0, 0, UiTheme.Scale(8), 0);
        _discardMapEditButton.Margin = Padding.Empty;
        mapActions.Controls.Add(_openMapButton);
        mapActions.Controls.Add(_saveMapButton);
        mapActions.Controls.Add(_saveMapVersionButton);
        mapActions.Controls.Add(_discardMapEditButton);
        mapActions.Height = _openMapButton.Height + UiTheme.Scale(4);
        _saveMapVersionButton.Enabled = false;
        _discardMapEditButton.Enabled = false;
        layout.Controls.Add(mapActions);

        _mapFileNote.AutoSize = false;
        _mapFileNote.Font = UiTheme.FontSmall;
        _mapFileNote.ForeColor = UiTheme.TextMuted;
        _mapFileNote.BackColor = UiTheme.Card;
        _mapFileNote.TextAlign = ContentAlignment.MiddleLeft;
        _mapFileNote.Height = TextRenderer.MeasureText("国", UiTheme.FontSmall).Height + UiTheme.Scale(8);
        _mapFileNote.Margin = new Padding(0, UiTheme.Scale(4), 0, 0);
        _mapFileNote.Text = $"内置场景 · {_host.Venue.Name}";
        layout.Controls.Add(_mapFileNote);

        // 容器高度 = 内边距 + 分段控件 + 说明文字 + 文件操作（含外边距）。
        // FlowLayoutPanel 不设 AutoSize 时必须自己算，不然卡片内容区会把它压扁。
        layout.Height = layout.Padding.Vertical +
            _venueSegment.Height + _venueSegment.Margin.Vertical +
            _venueNote.Height + _venueNote.Margin.Vertical +
            variantRow.Height + variantRow.Margin.Vertical +
            mapActions.Height + mapActions.Margin.Vertical +
            _mapFileNote.Height + _mapFileNote.Margin.Vertical;

        // 说明文字随卡片宽度伸缩：FlowLayoutPanel 不会自动让子控件填满宽度，
        // 必须在这里显式同步，否则换行位置永远是按初始宽度算的，窗口放大后右侧留白。
        layout.Resize += (_, _) =>
        {
            int available = layout.ClientSize.Width - layout.Padding.Horizontal;
            if (available > 0 && _venueNote.Width != available)
            {
                _venueNote.Width = available;
            }

            if (available > 0 && _mapFileNote.Width != available)
            {
                _mapFileNote.Width = available;
            }
        };

        card.AddContent(layout);
        UpdateMapImportGateControls();
        return card;
    }

    private CardPanel BuildAlgorithmSettingsCard()
    {
        var card = new CardPanel(
            "路径规划算法",
            "仅允许在 Stopped 状态应用；切换会重建场景、任务、统计和预约")
        {
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 0, 0, UiTheme.Scale(10)),
        };

        var layout = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = false,
            BackColor = UiTheme.Card,
            Padding = new Padding(0, UiTheme.Scale(4), 0, 0),
            Margin = Padding.Empty,
        };

        _pathPlannerSegment.SetOptions(
            _algorithmCatalog.PathPlanners
                .Select(registration => registration.DisplayName)
                .ToArray());
        _pathPlannerSegment.AccessibleName = "路径规划算法";
        _pathPlannerSegment.AccessibleDescription =
            "运行中禁用；停止后选择会重建当前场景。";
        _pathPlannerSegment.Margin =
            new Padding(0, 0, 0, UiTheme.Scale(8));

        _pathPlannerIdLabel.AutoSize = false;
        _pathPlannerIdLabel.Height =
            TextRenderer.MeasureText("国", UiTheme.FontTitle).Height +
            UiTheme.Scale(8);
        _pathPlannerIdLabel.Font = UiTheme.FontTitle;
        _pathPlannerIdLabel.ForeColor = UiTheme.TextPrimary;
        _pathPlannerIdLabel.BackColor = UiTheme.Card;
        _pathPlannerIdLabel.TextAlign = ContentAlignment.MiddleLeft;
        _pathPlannerIdLabel.Margin =
            new Padding(0, 0, 0, UiTheme.Scale(4));
        _pathPlannerIdLabel.AccessibleName = "当前路径规划算法 ID";

        _pathPlannerNote.AutoSize = false;
        _pathPlannerNote.Height =
            TextRenderer.MeasureText("国", UiTheme.FontSmall).Height * 2 +
            UiTheme.Scale(12);
        _pathPlannerNote.Font = UiTheme.FontSmall;
        _pathPlannerNote.ForeColor = UiTheme.TextMuted;
        _pathPlannerNote.BackColor = UiTheme.Card;
        _pathPlannerNote.TextAlign = ContentAlignment.MiddleLeft;
        _pathPlannerNote.Margin = Padding.Empty;
        _pathPlannerNote.Text =
            "A* 是当前运行默认；Dijkstra 仅作为实验候选。" +
            "\r\n本阶段不提供运行中热切换，也不改变 TRAF、EXEC、TASK 或死锁默认策略。";

        layout.Controls.Add(_pathPlannerSegment);
        layout.Controls.Add(_pathPlannerIdLabel);
        layout.Controls.Add(_pathPlannerNote);
        layout.Height = layout.Padding.Vertical +
            _pathPlannerSegment.Height + _pathPlannerSegment.Margin.Vertical +
            _pathPlannerIdLabel.Height + _pathPlannerIdLabel.Margin.Vertical +
            _pathPlannerNote.Height + _pathPlannerNote.Margin.Vertical;

        void SyncRowWidths()
        {
            int available =
                layout.ClientSize.Width - layout.Padding.Horizontal;
            if (available <= 0)
            {
                return;
            }

            _pathPlannerIdLabel.Width = available;
            _pathPlannerNote.Width = available;
        }

        layout.Resize += (_, _) => SyncRowWidths();
        card.AddContent(layout);
        SyncRowWidths();
        SyncPathPlannerSelection();
        UpdatePathPlannerDisplay(_algorithmProfile.PathPlannerId);
        return card;
    }

    private void ApplyPathPlannerSelection(int index)
    {
        if (index < 0 || index >= _algorithmCatalog.PathPlanners.Count)
        {
            SyncPathPlannerSelection();
            return;
        }

        string requestedId =
            _algorithmCatalog.PathPlanners[index].Id;
        if (string.Equals(
                requestedId,
                _algorithmProfile.PathPlannerId,
                StringComparison.Ordinal))
        {
            SyncPathPlannerSelection();
            return;
        }

        string? stateRejection =
            ScenarioCompositionRoot.ValidateAlgorithmSelectionState(
                _runControl.State);
        if (stateRejection is not null)
        {
            SyncPathPlannerSelection();
            _eventLog.Append(
                "警示",
                stateRejection);
            return;
        }

        if (!ConfirmDiscardMapEdit())
        {
            SyncPathPlannerSelection();
            return;
        }

        AlgorithmProfile requestedProfile =
            _algorithmProfile.WithPathPlannerId(requestedId);
        try
        {
            ResetScenarioForNewRun(
                _host.Venue,
                _currentMapPath,
                requestedProfile);
            _eventLog.Append(
                "参数",
                $"路径规划算法已应用 · {requestedId} · 场景、任务、统计和预约已重建");
        }
        catch (Exception ex)
        {
            SyncPathPlannerSelection();
            ReportSceneTransitionFailure("路径规划算法切换失败", ex);
        }
    }

    private void SyncPathPlannerSelection()
    {
        int index = -1;
        for (int i = 0; i < _algorithmCatalog.PathPlanners.Count; i++)
        {
            if (string.Equals(
                    _algorithmCatalog.PathPlanners[i].Id,
                    _algorithmProfile.PathPlannerId,
                    StringComparison.Ordinal))
            {
                index = i;
                break;
            }
        }

        if (index >= 0)
        {
            _pathPlannerSegment.SetSelectedIndex(index);
        }
    }

    private void UpdatePathPlannerDisplay(string pathPlannerId)
    {
        _pathPlannerIdLabel.Text = $"当前 PathPlannerId：{pathPlannerId}";
        _pathPlannerIdLabel.AccessibleDescription =
            $"当前实际路径规划算法为 {pathPlannerId}。";
        _pathPlannerSegment.AccessibleDescription =
            _runControl.IsStopped
                ? $"当前实际路径规划算法为 {pathPlannerId}；可选择并重建场景。"
                : $"当前实际路径规划算法为 {pathPlannerId}；运行中禁止切换。";
    }

    /// <summary>
    /// 换场地：重建场景、重置画布与全部视图的缓存。
    /// </summary>
    /// <remarks>
    /// **不能只换地图而不换场景。** 机器人、任务、预约表都绑定在旧地图的格坐标上，
    /// 只调 <c>SetMap</c> 会让机器人继续站在一个已经不存在的格子里，
    /// 表现为「车停在墙里」或「车消失」。因此这里整份替换场景宿主。
    /// </remarks>
    private void HandleVenueSelection(int index)
    {
        if (_syncingMapVariantControls)
        {
            return;
        }

        IReadOnlyList<ShowcaseVenue> families = GetVenueFamilies();
        if (index < 0 || index >= families.Count)
        {
            return;
        }

        ShowcaseVenue family = families[index];
        if (string.Equals(
                family.MapFamilyId,
                _host.Venue.MapFamilyId,
                StringComparison.Ordinal))
        {
            SyncVenueSelection();
            return;
        }

        if (!ConfirmDiscardMapEdit())
        {
            SyncVenueSelection();
            return;
        }

        ShowcaseVenue venue = family;
        bool hasRunData =
            _runControl.IsActive ||
            _host.Snapshot.Fleet.SimulatedSeconds > 0.0 ||
            _host.Snapshot.Tasks.Count > 0;
        if (hasRunData)
        {
            DialogResult result = MessageBox.Show(
                this,
                "切换场地会重建场景，并清空当前任务与统计结果。\r\n是否继续？",
                "切换场地",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2);
            if (result != DialogResult.Yes)
            {
                SyncVenueSelection();
                return;
            }
        }

        SwitchVenue(venue);
    }

    private void HandleVariantSelection(int index)
    {
        if (_syncingMapVariantControls
            || index < 0
            || index >= _mapVariantChoices.Count)
        {
            return;
        }

        ShowcaseVenue venue = _mapVariantChoices[index];
        if (ReferenceEquals(venue, _host.Venue)
            || string.Equals(venue.Id, _host.Venue.Id, StringComparison.Ordinal))
        {
            return;
        }

        if (!ConfirmDiscardMapEdit())
        {
            SyncVenueSelection();
            return;
        }

        bool hasRunData =
            _runControl.IsActive ||
            _host.Snapshot.Fleet.SimulatedSeconds > 0.0 ||
            _host.Snapshot.Tasks.Count > 0;
        if (hasRunData)
        {
            DialogResult result = MessageBox.Show(
                this,
                "切换地图版本会重建场景，并清空当前任务与统计结果。\r\n是否继续？",
                "切换地图版本",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2);
            if (result != DialogResult.Yes)
            {
                SyncVenueSelection();
                return;
            }
        }

        SwitchVenue(venue);
    }

    /// <summary>
    /// 换场地：重建场景并清空与旧地图绑定的运行数据。
    /// </summary>
    private void SwitchVenue(ShowcaseVenue venue)
    {
        if (ReferenceEquals(venue, _host.Venue))
        {
            return;
        }

        try
        {
            ResetScenarioForNewRun(venue, currentMapPath: null);
        }
        catch (Exception ex)
        {
            if (!ReferenceEquals(_host.Venue, venue))
            {
                SyncVenueSelection();
            }

            ReportSceneTransitionFailure("场地切换失败", ex);
            return;
        }

        _eventLog.Append("系统", $"切换场地 · {venue.Name} · {venue.Description}");

        _canvas.Focus();
    }

    private async Task LoadMapVariantsAsync()
    {
        if (_mapVariantLoadStarted || IsDisposed)
        {
            return;
        }

        _mapVariantLoadStarted = true;
        try
        {
            MapVariantCatalogResult result =
                await _mapVariantStore.LoadAllAsync();
            if (IsDisposed)
            {
                return;
            }

            int added = 0;
            foreach (ShowcaseVenue variant in result.Variants)
            {
                if (_venues.Any(venue => string.Equals(
                        venue.Id,
                        variant.Id,
                        StringComparison.Ordinal)))
                {
                    continue;
                }

                _venues.Add(variant);
                added++;
            }

            _mapVariantsLoaded = true;
            if (added > 0)
            {
                _eventLog.Append(
                    "地图",
                    $"已加载 {added} 个地图版本 · " +
                    $"{JsonMapVariantStore.DefaultDirectory}");
            }

            foreach (string problem in result.Problems.Take(8))
            {
                _eventLog.Append("警示", $"地图版本读取失败 · {problem}");
            }

            ShowcaseVenue? startupVariant =
                string.Equals(
                    _host.Venue.Id,
                    ShowcaseVenue.Default.Id,
                    StringComparison.Ordinal)
                    ? result.Variants.FirstOrDefault(variant =>
                        string.Equals(
                            variant.Id,
                            DefaultStartupVariantId,
                            StringComparison.Ordinal))
                    : null;
            if (startupVariant is not null)
            {
                SwitchVenue(startupVariant);
                return;
            }

            SyncVenueSelection();
        }
        catch (Exception exception)
        {
            if (!IsDisposed)
            {
                _mapVariantsLoaded = true;
                _eventLog.Append(
                    "警示",
                    $"地图版本目录读取失败 · {exception.Message}");
            }
        }
    }

    private void HandleMapCellRightClick(GridPosition cell)
    {
        // 运行中右键仍承担“取消当前目的地”，避免编辑菜单打断正在执行的控制。
        if (!_runControl.IsStopped)
        {
            CancelAllDestinations(ManualCancelSource.RightClick);
            return;
        }

        if (!_mapVariantsLoaded)
        {
            _eventLog.Append("地图", "地图版本目录仍在加载，完成后再编辑站点。");
            return;
        }

        if (_mapCellSelectionMode)
        {
            ShowMapCellBatchContextMenu(cell);
            return;
        }

        Station? existing = _host.Stations.FindByCell(cell);
        var menu = new ContextMenuStrip
        {
            ShowImageMargin = false,
            ShowCheckMargin = true,
        };
        var current = new ToolStripMenuItem(
            existing is null
                ? $"格 ({cell.Row}, {cell.Column}) · 当前无站点"
                : $"格 ({cell.Row}, {cell.Column}) · 当前 {DescribeStationKind(existing.Kind)}")
        {
            Enabled = false,
        };
        menu.Items.Add(current);
        menu.Items.Add(new ToolStripSeparator());
        AddStationEditMenuItem(
            menu,
            cell,
            StationKind.Pickup,
            existing?.Kind == StationKind.Pickup);
        AddStationEditMenuItem(
            menu,
            cell,
            StationKind.Drop,
            existing?.Kind == StationKind.Drop);
        if (existing is
            { Kind: StationKind.Pickup or StationKind.Drop })
        {
            var capacity = new ToolStripMenuItem(
                $"修改{DescribeStationKind(existing.Kind)}容量" +
                $"（当前 {existing.ServiceCapacity}）…");
            capacity.Click += (_, _) =>
                RunGuardedUiAction(
                    "修改站点容量",
                    () => PromptStationCapacity(cell));
            menu.Items.Add(capacity);
            var removeStation = new ToolStripMenuItem(
                $"取消{DescribeStationKind(existing.Kind)}（恢复普通工作格）");
            removeStation.Click += (_, _) =>
                RunGuardedUiAction(
                    $"取消{DescribeStationKind(existing.Kind)}",
                    () => ApplyStationRemovalToDraft(cell, existing.Kind));
            menu.Items.Add(removeStation);
        }
        menu.Items.Add(new ToolStripSeparator());
        var workArea = new ToolStripMenuItem("设为工作区域");
        workArea.Click += (_, _) =>
            RunGuardedUiAction(
                "扩展工作区域",
                () => ApplyWorkAreaEditToDraft(cell));
        menu.Items.Add(workArea);
        ShowcaseVenue editSource = _mapEditDraft ?? _host.Venue;
        var nonWorkArea = new ToolStripMenuItem(
            "设为非工作区域（深色）")
        {
            Enabled = WorkAreaEditor.Contains(editSource, cell),
        };
        nonWorkArea.Click += (_, _) =>
            RunGuardedUiAction(
                "设为非工作区域",
                () => ApplyNonWorkAreaEditToDraft(cell));
        menu.Items.Add(nonWorkArea);
        menu.Items.Add(new ToolStripSeparator());
        var startBatch = new ToolStripMenuItem(
            "多选修改格子类型…");
        startBatch.Click += (_, _) =>
            RunGuardedUiAction(
                "开始多选修改地图格子",
                () => BeginMapCellBatchSelection(cell));
        menu.Items.Add(startBatch);
        menu.Items.Add(new ToolStripSeparator());
        var cancel = new ToolStripMenuItem("取消当前目的地")
        {
            Enabled = _selectedTaskId is not null
                || _canvas.Map is not null,
        };
        cancel.Click += (_, _) =>
            CancelAllDestinations(ManualCancelSource.RightClick);
        menu.Items.Add(cancel);
        menu.Show(
            _canvas,
            _canvas.PointToClient(Cursor.Position));
    }

    private void BeginMapCellBatchSelection(GridPosition cell)
    {
        if (!_host.Map.IsWithinBounds(cell))
        {
            return;
        }

        _mapSelectedCells.Clear();
        _mapSelectedCells.Add(cell);
        _mapCellSelectionMode = true;
        _canvas.SetCellSelectionMode(true);
        _mapLegend.SetHint(
            "多选修改：左键追加/取消 · 右键统一改类型 · Esc 结束");
        SyncMapCellSelectionControls();
        _eventLog.Append(
            "地图",
            "已进入多选修改 · 左键逐个追加或取消格子 · 右键一次统一改类型 · Esc 结束");
    }

    private void ShowMapCellBatchContextMenu(GridPosition cell)
    {
        if (_mapSelectedCells.Add(cell))
        {
            SyncMapCellSelectionControls();
        }

        var menu = new ContextMenuStrip
        {
            ShowImageMargin = false,
            ShowCheckMargin = true,
        };
        menu.Items.Add(new ToolStripMenuItem(
            $"已选 {_mapSelectedCells.Count} 格 · 左键继续追加/取消")
        {
            Enabled = false,
        });
        menu.Items.Add(new ToolStripSeparator());
        foreach ((MapCellType type, string label) in new[]
                 {
                     (MapCellType.WorkArea, "工作区域"),
                     (MapCellType.NonWorkArea, "非工作区域（深色障碍）"),
                     (MapCellType.Pickup, "上料口"),
                     (MapCellType.Drop, "格口"),
                 })
        {
            var item = new ToolStripMenuItem(
                $"将所选 {_mapSelectedCells.Count} 格设为{label}");
            item.Click += (_, _) =>
                RunGuardedUiAction(
                    "批量修改地图格子类型",
                    () => ApplyMapCellBatchEditToDraft(type));
            menu.Items.Add(item);
        }
        ShowcaseVenue editSource = _mapEditDraft ?? _host.Venue;
        int selectedPickups = _mapSelectedCells.Count(cell =>
            editSource.Stations.FindByCell(cell)?.Kind ==
            StationKind.Pickup);
        int selectedDrops = _mapSelectedCells.Count(cell =>
            editSource.Stations.FindByCell(cell)?.Kind ==
            StationKind.Drop);
        if (selectedPickups > 0 || selectedDrops > 0)
        {
            menu.Items.Add(new ToolStripSeparator());
        }
        if (selectedPickups > 0)
        {
            var clearPickup = new ToolStripMenuItem(
                $"取消所选上料口（{selectedPickups} 个，恢复普通工作格）");
            clearPickup.Click += (_, _) =>
                RunGuardedUiAction(
                    "批量取消上料口",
                    () => ApplyMapCellBatchEditToDraft(MapCellType.ClearPickup));
            menu.Items.Add(clearPickup);
        }
        if (selectedDrops > 0)
        {
            var clearDrop = new ToolStripMenuItem(
                $"取消所选格口（{selectedDrops} 个，恢复普通工作格）");
            clearDrop.Click += (_, _) =>
                RunGuardedUiAction(
                    "批量取消格口",
                    () => ApplyMapCellBatchEditToDraft(MapCellType.ClearDrop));
            menu.Items.Add(clearDrop);
        }
        menu.Items.Add(new ToolStripSeparator());
        var removeSelection = new ToolStripMenuItem(
            $"取消本格选择（余 {Math.Max(0, _mapSelectedCells.Count - 1)} 格）");
        removeSelection.Click += (_, _) =>
            RunGuardedUiAction(
                "取消地图格子选择",
                () => ToggleMapEditCellSelection(cell));
        menu.Items.Add(removeSelection);
        var clearSelection = new ToolStripMenuItem("清空选择并结束多选");
        clearSelection.Click += (_, _) =>
            RunGuardedUiAction(
                "结束地图多选",
                ClearMapCellSelection);
        menu.Items.Add(clearSelection);
        menu.Show(
            _canvas,
            _canvas.PointToClient(Cursor.Position));
    }

    private void ToggleMapEditCellSelection(GridPosition cell)
    {
        if (!_mapCellSelectionMode ||
            !_host.Map.IsWithinBounds(cell))
        {
            return;
        }

        if (!_mapSelectedCells.Add(cell))
        {
            _mapSelectedCells.Remove(cell);
        }
        SyncMapCellSelectionControls();
    }

    private void ClearMapCellSelection()
    {
        if (_mapCellSelectionMode)
        {
            EndMapCellBatchSelection();
            return;
        }
        _mapSelectedCells.Clear();
        SyncMapCellSelectionControls();
    }

    private void EndMapCellBatchSelection()
    {
        bool wasSelecting = _mapCellSelectionMode;
        _mapCellSelectionMode = false;
        _mapSelectedCells.Clear();
        _canvas.SetCellSelectionMode(false);
        _mapLegend.SetHint(DefaultMapLegendHint);
        SyncMapCellSelectionControls();
        if (wasSelecting)
        {
            _eventLog.Append("地图", "已结束多选修改");
        }
    }

    private void HandleCanvasCancelRequested(CancelRequestedEventArgs e)
    {
        if (_mapCellSelectionMode &&
            e.Source is ManualCancelSource.Escape
                or ManualCancelSource.RightClick)
        {
            EndMapCellBatchSelection();
            return;
        }

        CancelAllDestinations(e.Source);
    }

    private void SyncMapCellSelectionControls()
    {
        _canvas.SetSelectedMapCells(_mapSelectedCells);
    }

    private void ApplyMapCellBatchEditToDraft(MapCellType type)
    {
        if (_mapSelectedCells.Count == 0)
        {
            return;
        }

        ShowcaseVenue source = _mapEditDraft ?? _host.Venue;
        GridPosition[] selected = _mapSelectedCells
            .OrderBy(cell => cell.Row)
            .ThenBy(cell => cell.Column)
            .ToArray();
        StationKind? targetStationKind = type switch
        {
            MapCellType.Pickup => StationKind.Pickup,
            MapCellType.Drop => StationKind.Drop,
            _ => null,
        };
        Station[] replaced = targetStationKind is null
            ? Array.Empty<Station>()
            : selected
                .Select(source.Stations.FindByCell)
                .Where(station =>
                    station is not null &&
                    station.Kind != targetStationKind)
                .Cast<Station>()
                .ToArray();
        if (replaced.Length > 0)
        {
            string stationList = string.Join(
                "、",
                replaced.Take(6).Select(station =>
                    $"{station.Id} ({station.Cell.Row},{station.Cell.Column})"));
            if (replaced.Length > 6)
            {
                stationList += $" 等 {replaced.Length} 个";
            }
            DialogResult confirmation = MessageBox.Show(
                this,
                $"所选格中有 {replaced.Length} 个已有站点将被替换：" +
                $"{stationList}。\n\n继续统一设为{DescribeMapCellType(type)}吗？",
                "确认批量修改站点类型",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2);
            if (confirmation != DialogResult.Yes)
            {
                return;
            }
        }

        MapCellBatchEditResult edit = MapCellBatchEditor.Apply(
            source,
            selected,
            type);
        if (!edit.Success)
        {
            _eventLog.Append(
                "警示",
                edit.Problem ?? "批量格子类型修改未应用。");
            MessageBox.Show(
                this,
                edit.Problem ?? "批量格子类型修改未应用。",
                "批量修改格子类型",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            return;
        }

        try
        {
            ShowcaseVenue draft = ShowcaseVenue.CreateEditingDraft(
                source,
                edit.Map!,
                edit.Stations!,
                source.Zones,
                edit.Lanes!);
            ActivateMapEditDraft(
                draft,
                $"{DescribeMapCellType(type)} · {selected.Length} 格");
            EndMapCellBatchSelection();
            ReportRemainingStationConflicts(edit.RemainingConflicts);
        }
        catch (Exception exception) when (
            exception is ArgumentException
            or InvalidOperationException)
        {
            _eventLog.Append(
                "警示",
                $"批量地图编辑装配失败 · {exception.Message}");
            MessageBox.Show(
                this,
                exception.Message,
                "批量地图编辑装配失败",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
        }
    }

    private void ApplyStationRemovalToDraft(
        GridPosition cell,
        StationKind kind)
    {
        ShowcaseVenue source = _mapEditDraft ?? _host.Venue;
        MapCellType type = kind == StationKind.Pickup
            ? MapCellType.ClearPickup
            : MapCellType.ClearDrop;
        string operation = $"取消{DescribeStationKind(kind)}";
        MapCellBatchEditResult edit = MapCellBatchEditor.Apply(
            source,
            new[] { cell },
            type);
        if (!edit.Success)
        {
            _eventLog.Append(
                "警示",
                edit.Problem ?? $"{operation}未应用。");
            MessageBox.Show(
                this,
                edit.Problem ?? $"{operation}未应用。",
                operation,
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            return;
        }

        try
        {
            ShowcaseVenue draft = ShowcaseVenue.CreateEditingDraft(
                source,
                edit.Map!,
                edit.Stations!,
                source.Zones,
                edit.Lanes!);
            ActivateMapEditDraft(
                draft,
                $"{operation} ({cell.Row}, {cell.Column})");
            ReportRemainingStationConflicts(edit.RemainingConflicts);
        }
        catch (Exception exception) when (
            exception is ArgumentException
            or InvalidOperationException)
        {
            _eventLog.Append(
                "警示",
                $"{operation}装配失败 · {exception.Message}");
            MessageBox.Show(
                this,
                exception.Message,
                $"{operation}装配失败",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
        }
    }

    private void ReportRemainingStationConflicts(
        IReadOnlyList<string>? conflicts)
    {
        if (conflicts is not { Count: > 0 })
        {
            return;
        }

        _eventLog.Append(
            "警示",
            $"草稿仍有 {conflicts.Count} 项已有站点冲突 · 本次修改未新增冲突 · " +
            $"解决前不能保存版本或开始仿真 · {conflicts[0]}");
    }

    private static string DescribeMapCellType(MapCellType type) =>
        type switch
        {
            MapCellType.WorkArea => "工作区域",
            MapCellType.NonWorkArea => "非工作区域",
            MapCellType.Pickup => "上料口",
            MapCellType.Drop => "格口",
            MapCellType.ClearPickup => "取消上料口",
            MapCellType.ClearDrop => "取消格口",
            _ => type.ToString(),
        };

    private void AddStationEditMenuItem(
        ContextMenuStrip menu,
        GridPosition cell,
        StationKind kind,
        bool alreadySet)
    {
        var item = new ToolStripMenuItem(
            alreadySet
                ? $"已是{DescribeStationKind(kind)}"
                : $"设为{DescribeStationKind(kind)}")
        {
            Enabled = !alreadySet,
        };
        item.Click += (_, _) =>
            RunGuardedUiAction(
                "地图站点编辑",
                () => ApplyStationEditToDraft(cell, kind));
        menu.Items.Add(item);
    }

    private static string DescribeStationKind(StationKind kind) =>
        kind switch
        {
            StationKind.Pickup => "上料口",
            StationKind.Drop => "格口",
            StationKind.Charging => "充电位",
            StationKind.Parking => "停车位",
            _ => kind.ToString(),
        };

    private void ApplyStationEditToDraft(
        GridPosition cell,
        StationKind kind)
    {
        ShowcaseVenue source = _mapEditDraft ?? _host.Venue;
        StationLayoutEditResult edit = StationLayoutEditor.Apply(
            source,
            cell,
            kind);
        if (!edit.Success)
        {
            _eventLog.Append("警示", edit.Problem ?? "站点编辑未应用。");
            MessageBox.Show(
                this,
                edit.Problem ?? "站点编辑未应用。",
                "地图站点编辑",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            return;
        }

        try
        {
            ShowcaseVenue draft = ShowcaseVenue.CreateEditingDraft(
                source,
                source.Map,
                edit.Stations!,
                source.Zones,
                source.Lanes);
            ActivateMapEditDraft(
                draft,
                $"{DescribeStationKind(kind)} ({cell.Row}, {cell.Column})");
            ReportRemainingStationConflicts(edit.RemainingConflicts);
        }
        catch (Exception exception) when (
            exception is ArgumentException
            or InvalidOperationException)
        {
            _eventLog.Append("警示", $"地图版本装配失败 · {exception.Message}");
            MessageBox.Show(
                this,
                exception.Message,
                "地图版本装配失败",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
        }
    }

    private void PromptStationCapacity(GridPosition cell)
    {
        ShowcaseVenue source = _mapEditDraft ?? _host.Venue;
        Station? existing = source.Stations.FindByCell(cell);
        if (existing is not
            { Kind: StationKind.Pickup or StationKind.Drop })
        {
            return;
        }

        int? capacity = StationCapacityDialog.Prompt(
            this,
            existing.Id,
            existing.Kind,
            existing.ServiceCapacity);
        if (capacity is not { } requested)
        {
            return;
        }

        StationLayoutEditResult edit =
            StationLayoutEditor.SetCapacity(
                source,
                cell,
                requested);
        if (!edit.Success)
        {
            _eventLog.Append(
                "警示",
                edit.Problem ?? "站点容量修改未应用。");
            MessageBox.Show(
                this,
                edit.Problem ?? "站点容量修改未应用。",
                "修改站点容量",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            return;
        }

        try
        {
            ShowcaseVenue draft = ShowcaseVenue.CreateEditingDraft(
                source,
                source.Map,
                edit.Stations!,
                source.Zones,
                source.Lanes);
            ActivateMapEditDraft(
                draft,
                $"{DescribeStationKind(existing.Kind)} {existing.Id} " +
                $"容量 {existing.ServiceCapacity}→{requested}");
            ReportRemainingStationConflicts(edit.RemainingConflicts);
        }
        catch (Exception exception) when (
            exception is ArgumentException
            or InvalidOperationException)
        {
            _eventLog.Append(
                "警示",
                $"地图版本装配失败 · {exception.Message}");
            MessageBox.Show(
                this,
                exception.Message,
                "地图版本装配失败",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
        }
    }

    private void ApplyWorkAreaEditToDraft(GridPosition cell)
    {
        ShowcaseVenue source = _mapEditDraft ?? _host.Venue;
        WorkAreaEditResult edit = WorkAreaEditor.Apply(source, cell);
        if (!edit.Success)
        {
            _eventLog.Append("警示", edit.Problem ?? "工作区域编辑未应用。");
            MessageBox.Show(
                this,
                edit.Problem ?? "工作区域编辑未应用。",
                "工作区域编辑",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            return;
        }

        try
        {
            ShowcaseVenue draft = ShowcaseVenue.CreateEditingDraft(
                source,
                edit.Map!,
                source.Stations,
                source.Zones,
                edit.Lanes!);
            ActivateMapEditDraft(draft, $"工作区域 ({cell.Row}, {cell.Column})");
        }
        catch (Exception exception) when (
            exception is ArgumentException
            or InvalidOperationException)
        {
            _eventLog.Append("警示", $"工作区域装配失败 · {exception.Message}");
            MessageBox.Show(
                this,
                exception.Message,
                "工作区域装配失败",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
        }
    }

    private void ApplyNonWorkAreaEditToDraft(GridPosition cell)
    {
        ShowcaseVenue source = _mapEditDraft ?? _host.Venue;
        WorkAreaEditResult edit = WorkAreaEditor.Remove(source, cell);
        if (!edit.Success)
        {
            _eventLog.Append(
                "警示",
                edit.Problem ?? "非工作区域编辑未应用。");
            MessageBox.Show(
                this,
                edit.Problem ?? "非工作区域编辑未应用。",
                "非工作区域编辑",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            return;
        }

        try
        {
            ShowcaseVenue draft = ShowcaseVenue.CreateEditingDraft(
                source,
                edit.Map!,
                source.Stations,
                source.Zones,
                edit.Lanes!);
            ActivateMapEditDraft(
                draft,
                $"非工作区域 ({cell.Row}, {cell.Column})");
        }
        catch (Exception exception) when (
            exception is ArgumentException
            or InvalidOperationException)
        {
            _eventLog.Append(
                "警示",
                $"地图版本装配失败 · {exception.Message}");
            MessageBox.Show(
                this,
                exception.Message,
                "地图版本装配失败",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
        }
    }

    private void ActivateMapEditDraft(
        ShowcaseVenue draft,
        string change)
    {
        ShowcaseVenue? previousDraft = _mapEditDraft;
        _mapEditDraft = draft;
        _mapEditDirty = true;
        if (previousDraft is null)
        {
            _mapEditSource = _host.Venue;
            _venues.Add(draft);
        }
        else
        {
            int index = _venues.IndexOf(previousDraft);
            if (index >= 0)
            {
                _venues[index] = draft;
            }
            else
            {
                _venues.Add(draft);
            }
        }

        try
        {
            ResetScenarioForNewRun(draft, currentMapPath: null);
            _eventLog.Append("地图", $"编辑草稿已更新 · {change} · 尚未保存版本");
            _canvas.Focus();
            UpdateMapEditControls();
        }
        catch
        {
            _venues.Remove(draft);
            _mapEditDraft = previousDraft;
            _mapEditDirty = previousDraft is not null;
            throw;
        }
    }

    private async Task SaveMapEditVersionAsync()
    {
        if (!_mapEditDirty ||
            _mapEditDraft is not { } draft ||
            _mapVariantEditInFlight ||
            IsDisposed)
        {
            return;
        }

        IReadOnlyList<string> conflicts =
            StationGeometryValidator.FindConflicts(
                draft.Map,
                draft.Stations);
        if (conflicts.Count > 0)
        {
            string detail = string.Join(
                "\n",
                conflicts.Take(5).Select(conflict => $"· {conflict}"));
            string more = conflicts.Count > 5
                ? $"\n…另有 {conflicts.Count - 5} 项"
                : string.Empty;
            _eventLog.Append(
                "警示",
                $"地图版本保存被拒绝 · 仍有 {conflicts.Count} 项站点冲突 · " +
                conflicts[0]);
            MessageBox.Show(
                this,
                $"当前草稿仍有 {conflicts.Count} 项站点服务格/队列冲突：" +
                $"\n\n{detail}{more}\n\n" +
                "请取消或移走相关站点，直到冲突清空后再保存。",
                "暂不能保存地图版本",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            return;
        }

        int variantNumber = _venues
            .Where(venue => !ReferenceEquals(venue, draft) &&
                string.Equals(
                    venue.MapFamilyId,
                    draft.MapFamilyId,
                    StringComparison.Ordinal))
            .Select(venue => venue.MapVariantNumber)
            .DefaultIfEmpty(0)
            .Max() + 1;
        string variantId = $"{draft.MapFamilyId}-v{variantNumber}";
        while (_venues.Any(venue => string.Equals(
                   venue.Id,
                   variantId,
                   StringComparison.Ordinal)))
        {
            variantNumber++;
            variantId = $"{draft.MapFamilyId}-v{variantNumber}";
        }

        ShowcaseVenue version;
        try
        {
            version = ShowcaseVenue.CreateVariant(
                variantId,
                $"{draft.MapFamilyName} · v{variantNumber}",
                $"基于 {draft.MapFamilyName} 保存的人工编辑版本。",
                draft.MapFamilyId,
                draft.MapFamilyName,
                variantNumber,
                draft.SourceVariantId,
                draft.Map,
                draft.Stations,
                draft.Zones,
                draft.Lanes,
                draft.GenerationSeed,
                draft.TrafficLayout);
        }
        catch (Exception exception) when (
            exception is ArgumentException
            or InvalidOperationException)
        {
            _eventLog.Append("警示", $"地图版本装配失败 · {exception.Message}");
            MessageBox.Show(
                this,
                exception.Message,
                "地图版本装配失败",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            return;
        }

        _mapVariantEditInFlight = true;
        UpdateMapEditControls();
        try
        {
            await _mapVariantStore.SaveAsync(version);
            if (IsDisposed)
            {
                return;
            }

            _venues.Remove(draft);
            _venues.Add(version);
            _mapEditDraft = null;
            _mapEditSource = null;
            _mapEditDirty = false;
            ResetScenarioForNewRun(version, currentMapPath: null);
            UpdateMapEditControls();
            _eventLog.Append(
                "地图",
                $"已保存地图版本 · {version.Name} · {version.Id}");
            _canvas.Focus();
        }
        catch (Exception exception)
        {
            if (!IsDisposed)
            {
                _eventLog.Append(
                    "故障",
                    $"地图版本保存失败 · {exception.Message}");
                MessageBox.Show(
                    this,
                    exception.Message,
                    "地图版本保存失败",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
            }
        }
        finally
        {
            _mapVariantEditInFlight = false;
            UpdateMapEditControls();
        }
    }

    private void DiscardMapEdit()
    {
        if (_mapEditDraft is not { } draft)
        {
            return;
        }

        ShowcaseVenue? source = _mapEditSource;
        _venues.Remove(draft);
        _mapEditDraft = null;
        _mapEditSource = null;
        _mapEditDirty = false;
        if (source is not null)
        {
            ResetScenarioForNewRun(source, currentMapPath: null);
            _eventLog.Append("地图", "已放弃未保存的地图编辑");
        }

        UpdateMapEditControls();
        _canvas.Focus();
    }

    private bool ConfirmDiscardMapEdit()
    {
        if (!_mapEditDirty)
        {
            return true;
        }

        DialogResult result = MessageBox.Show(
            this,
            "当前地图有未保存编辑。继续操作将放弃这些修改，是否继续？",
            "未保存的地图编辑",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning,
            MessageBoxDefaultButton.Button2);
        if (result != DialogResult.Yes)
        {
            return false;
        }

        DiscardMapEdit();
        return true;
    }

    private void UpdateMapEditControls()
    {
        bool hasDraft = _mapEditDirty && _mapEditDraft is not null;
        _saveMapVersionButton.Enabled =
            !_mapImportRequired
            && hasDraft
            && !_mapVariantEditInFlight
            && !IsDisposed;
        _discardMapEditButton.Enabled =
            !_mapImportRequired
            && hasDraft
            && !_mapVariantEditInFlight
            && !IsDisposed;
        if (hasDraft)
        {
            _mapFileNote.Text = "编辑中 · 尚未保存地图版本";
            _mapFileNote.ForeColor = UiTheme.StateWarn;
        }
        else
        {
            UpdateMapFileNote();
        }
    }

    /// <summary>异步打开版本化地图文件；只有解析、装配和场景构造全部成功后才替换当前场景。</summary>
    private async Task OpenMapFileAsync()
    {
        if (!TryBeginMapFileOperation())
        {
            return;
        }

        try
        {
            string? path = MapFilePathDialog.Prompt(
                this,
                MapFileDialogMode.Open,
                _currentMapPath);
            if (path is null)
            {
                return;
            }

            if (!ConfirmDiscardMapEdit())
            {
                return;
            }

            long sceneGeneration = _sceneGeneration;
            MapLoadResult loaded = await MapFileService.LoadAsync(path);
            if (!IsCurrentScene(sceneGeneration))
            {
                return;
            }

            ShowcaseVenue? restoredVariant = null;
            if (!loaded.Success)
            {
                MapVariantDocumentReadResult variant =
                    await JsonMapVariantStore
                        .ReadPortableDocumentAsync(path);
                if (!IsCurrentScene(sceneGeneration))
                {
                    return;
                }
                if (!variant.Success || variant.Venue is null)
                {
                    ReportMapFileFailure(
                        "地图文件未加载",
                        loaded.Problems);
                    return;
                }
                restoredVariant = variant.Venue;
            }

            ShowcaseVenue venue;
            bool addedVenueFamily = false;
            try
            {
                venue = restoredVariant
                    ?? (loaded.TrafficLayout is null
                    ? ShowcaseVenue.FindEquivalentBuiltIn(
                        loaded.Map!,
                        loaded.Stations!,
                        loaded.Zones!)
                    : null) ?? ShowcaseVenue.CreateLoaded(
                        CreateLoadedVenueId(path),
                        loaded.Name,
                        loaded.Map!,
                        loaded.Stations!,
                        loaded.Zones!,
                        loaded.TrafficLayout);
                addedVenueFamily = !_venues.Any(candidate =>
                    string.Equals(
                        candidate.Id,
                        venue.Id,
                        StringComparison.Ordinal));
            }
            catch (Exception ex) when (
                ex is ArgumentException or InvalidOperationException)
            {
                ReportMapFileFailure("地图不能装配为场景", new[] { ex.Message });
                return;
            }

            try
            {
                if (addedVenueFamily)
                {
                    _venues.Add(venue);
                }
                _venueSegment.SetOptions(
                    GetVenueFamilies()
                        .Select(v => v.MapFamilyName)
                        .ToArray());
                ResetScenarioForNewRun(venue, path);
            }
            catch (Exception ex)
            {
                if (ReferenceEquals(_host.Venue, venue))
                {
                    ReportMapFileFailure(
                        "地图场景已激活但视图刷新失败",
                        new[] { ex.Message });
                    return;
                }

                if (addedVenueFamily)
                {
                    _venues.Remove(venue);
                }
                _venueSegment.SetOptions(
                    GetVenueFamilies()
                        .Select(v => v.MapFamilyName)
                        .ToArray());
                SyncVenueSelection();
                ReportMapFileFailure("地图场景启动失败", new[] { ex.Message });
                return;
            }

            _eventLog.Append(
                "地图",
                restoredVariant is null
                    ? $"已加载 {path} · {loaded.Map!.Rows}×{loaded.Map.Columns} · " +
                      $"v{loaded.SchemaVersion}{(loaded.IsLegacyVersion ? "（旧版本）" : string.Empty)} · " +
                      $"障碍 {venue.Map.ObstacleCount} · 站点 {venue.Stations.Count} · " +
                      $"区域 {venue.Zones.Count} · 固定布局 " +
                      $"{(venue.TrafficLayout is null ? "未声明" : venue.TrafficLayout.LayoutFingerprint[..12])}"
                    : $"已恢复地图版本 {venue.Id} · " +
                      $"{venue.Map.Rows}×{venue.Map.Columns} · " +
                      $"工作区 {venue.Lanes.Count} · 障碍 {venue.Map.ObstacleCount} · " +
                      $"站点 {venue.Stations.Count} · 来源 {venue.SourceVariantId ?? "基准"} · " +
                      $"固定布局 {(venue.TrafficLayout is null ? "未声明" : venue.TrafficLayout.LayoutFingerprint[..12])}");
            if (_mapImportRequired)
            {
                _mapImportRequired = false;
                UpdateMapImportGateControls();
                SwitchView(ViewMonitor);
                _eventLog.Append(
                    "系统",
                    "JSON 地图导入完成 · 场景已就绪，监控与仿真入口已开放");
            }
            _canvas.Focus();
        }
        finally
        {
            EndMapFileOperation();
        }
    }

    /// <summary>异步把当前只读场景事实原子保存为 v2 地图文件。</summary>
    private async Task SaveMapFileAsync()
    {
        if (!TryBeginMapFileOperation())
        {
            return;
        }

        try
        {
            string initialPath = _currentMapPath
                ?? Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                    $"{_host.Venue.Id}.json");
            string? path = MapFilePathDialog.Prompt(
                this,
                MapFileDialogMode.Save,
                initialPath);
            if (path is null)
            {
                return;
            }

            long sceneGeneration = _sceneGeneration;
            GridMap map = _host.Map;
            StationMap stations = _host.Stations;
            string venueName = _host.Venue.Name;
            ZoneMap zones = _host.Zones;
            try
            {
                await MapFileService.SaveAsync(
                    path,
                    map,
                    stations,
                    venueName,
                    zones,
                    trafficLayout:
                        _host.Venue.TrafficLayout);
                if (!IsCurrentScene(sceneGeneration))
                {
                    return;
                }

                _currentMapPath = path;
                UpdateMapFileNote();
                _eventLog.Append("地图", $"已保存 · {path}");
            }
            catch (Exception ex) when (
                ex is IOException
                or UnauthorizedAccessException
                or ArgumentException
                or InvalidOperationException)
            {
                if (!IsCurrentScene(sceneGeneration))
                {
                    return;
                }

                ReportMapFileFailure("地图保存失败", new[] { ex.Message });
            }
        }
        finally
        {
            EndMapFileOperation();
        }
    }

    private string CreateLoadedVenueId(string path)
    {
        string stem = Path.GetFileNameWithoutExtension(path);
        string baseId = string.IsNullOrWhiteSpace(stem) ? "custom" : $"file-{stem}";
        string candidate = baseId;
        int suffix = 2;
        while (_venues.Any(v => string.Equals(v.Id, candidate, StringComparison.Ordinal)))
        {
            candidate = $"{baseId}-{suffix++}";
        }

        return candidate;
    }

    private void ReportMapFileFailure(string title, IReadOnlyList<string> problems)
    {
        string detail = string.Join(Environment.NewLine, problems);
        UpdateMapFileNote($"{title}：{problems.FirstOrDefault() ?? "未知错误"}");
        _eventLog.Append("地图", $"{title} · {detail}");
        MessageBox.Show(
            this,
            detail,
            title,
            MessageBoxButtons.OK,
            MessageBoxIcon.Warning);
    }

    private void ReportSceneTransitionFailure(string title, Exception exception)
    {
        _eventLog.Append("故障", $"{title} · {exception.Message}");
        MessageBox.Show(
            this,
            exception.Message,
            title,
            MessageBoxButtons.OK,
            MessageBoxIcon.Warning);
    }

    /// <summary>
    /// 重建场景并把运行生命周期归零。开始新运行和切换场地共用这一条路径，
    /// 避免某条入口忘了清理任务、预约表、统计桶或手动输入状态。
    /// </summary>
    private void ResetScenarioForNewRun(
        ShowcaseVenue venue,
        string? currentMapPath,
        AlgorithmProfile? algorithmProfile = null,
        int? robotCount = null)
    {
        if (_mapCellSelectionMode || _mapSelectedCells.Count > 0)
        {
            ClearMapCellSelection();
        }
        if (_sceneGeneration == long.MaxValue)
        {
            throw new InvalidOperationException(
                "UI 场景代次已达到可表示上限。");
        }

        AlgorithmProfile requestedProfile =
            algorithmProfile ?? _algorithmProfile;
        ActivatePreparedScenarioHost(
            PrepareScenarioHost(
                venue,
                requestedProfile,
                robotCount),
            venue,
            currentMapPath,
            requestedProfile);
    }

    private void ActivatePreparedScenarioHost(
        SortingScenarioHost nextHost,
        ShowcaseVenue venue,
        string? currentMapPath,
        AlgorithmProfile algorithmProfile)
    {
        ArgumentNullException.ThrowIfNull(algorithmProfile);
        if (_sceneGeneration == long.MaxValue)
        {
            throw new InvalidOperationException(
                "UI 场景代次已达到可表示上限。");
        }

        try
        {
            ClearManualInputState(ActiveRobotId);
        }
        catch (Exception failure)
        {
            try
            {
                nextHost.Dispose();
            }
            catch (Exception cleanupFailure)
            {
                DeferSceneCleanup(nextHost);
                throw new AggregateException(
                    "输入状态清理失败且候选场景清理失败。",
                    failure,
                    cleanupFailure);
            }

            throw;
        }

        SortingScenarioHost previousHost = _host;
        try
        {
            _wesGatewayHost.ResetForNewScene(
                () => _host = nextHost);
        }
        catch (Exception failure)
        {
            _host = previousHost;
            try
            {
                nextHost.Dispose();
            }
            catch (Exception cleanupFailure)
            {
                DeferSceneCleanup(nextHost);
                throw new AggregateException(
                    "WES 场景重置失败且候选场景清理失败。",
                    failure,
                    cleanupFailure);
            }

            throw;
        }

        _lastDirectSceneCleanupDiagnostic = null;
        WesGatewayStatus wesGatewayStatus =
            _wesGatewayHost.CaptureStatus();
        _sceneGeneration++;
        _algorithmProfile = algorithmProfile;
        _currentMapPath = currentMapPath;

        Exception? previousHostDisposeFailure = null;
        try
        {
            previousHost.Dispose();
        }
        catch (Exception ex)
        {
            previousHostDisposeFailure = ex;
        }

        _runControl.ResetForNewScene();
        _faultReplayExecution = null;
        _faultReplaySourceEvidence = null;
        _faultReplayCandidateDocument = null;
        _lastSavedReplayAuditReference = null;

        // 全部缓存归零：分时产能桶、已完成计数、选中任务、事件流都指向旧场景。
        _busyChutes.Clear();
        _singleRobotEmergencyStops.Clear();
        _selectedTaskId = null;
        _taskFilter = TaskFilter.All;
        _taskSearchText = string.Empty;
        _taskTable.ResetForNewScene();
        _taskSearchInput.Text = string.Empty;
        _taskFilterSegment.SetSelectedIndex(0);
        _lastFleetMarker = null;
        _taskFlowAutoArchivePending = false;
        _lastAutoArchivedTerminalTaskCount =
            CountTerminalTasks(_host.Snapshot.Tasks);
        _executionFailures.Reset();
        _eventLog.ResetForNewScene();
        RetryDeferredSceneCleanups();

        _canvas.SetMap(_host.Map);
        _canvas.SetViewContentBounds(_host.Venue.FocusBounds);
        ApplySiteLayers();
        UpdateBrandForVenue();
        UpdateMapCardMeta();
        _venueNote.Text = venue.Description;
        SyncVenueSelection();
        SyncPathPlannerSelection();
        UpdateMapEditControls();

        RefreshEverything(_host.Snapshot);
        UpdateRunControlState();

        _eventLog.Append(
            "系统",
            $"场景已装载 · 车辆 {_host.Snapshot.Fleet.Robots.Count} 台 · 尚未开始运行");
        if (previousHostDisposeFailure is not null)
        {
            DeferSceneCleanup(previousHost);
            _wesGatewayHost.ReportSceneCleanupFailure(
                previousHostDisposeFailure);
            _lastDirectSceneCleanupDiagnostic =
                _wesGatewayHost.CaptureStatus().LastError;
            _eventLog.Append(
                "故障",
                "SCENE_CLEANUP_FAILED · 旧场景宿主释放失败 · " +
                FormatExceptionChain(previousHostDisposeFailure));
        }

        if (wesGatewayStatus.IsRunning)
        {
            _eventLog.Append(
                "协议",
                $"WES 网关 · server " +
                $"{wesGatewayStatus.ServerInstanceId ?? "-"} · " +
                $"场景代次 {wesGatewayStatus.SceneGeneration} · " +
                $"UDP 累计 {wesGatewayStatus.UdpPublishedPackets}");
        }

        wesGatewayStatus = _wesGatewayHost.CaptureStatus();
        _lastWesGatewayDiagnosticSignature = null;
        AppendWesGatewayDiagnostics(wesGatewayStatus);
    }

    private void RetryDeferredSceneCleanups()
    {
        if (_deferredSceneCleanupResources.Count == 0)
        {
            return;
        }

        var failures = new List<Exception>();
        int cleanedCount = 0;
        for (int index = _deferredSceneCleanupResources.Count - 1;
             index >= 0;
             index--)
        {
            IDisposable resource =
                _deferredSceneCleanupResources[index];
            try
            {
                resource.Dispose();
                _deferredSceneCleanupResources.RemoveAt(index);
                cleanedCount++;
            }
            catch (Exception exception)
            {
                failures.Add(exception);
            }
        }

        if (cleanedCount > 0)
        {
            _eventLog.Append(
                "系统",
                $"旧场景延迟清理完成 · {cleanedCount} 个资源");
            if (failures.Count == 0)
            {
                _wesGatewayHost.ClearSceneCleanupFailure();
                _lastDirectSceneCleanupDiagnostic = null;
            }
        }

        if (failures.Count == 0)
        {
            return;
        }

        Exception cleanupFailure = failures.Count == 1
            ? failures[0]
            : new AggregateException(
                "多个旧场景宿主延迟清理失败。",
                failures);
        _wesGatewayHost.ReportSceneCleanupFailure(cleanupFailure);
        _lastDirectSceneCleanupDiagnostic =
            _wesGatewayHost.CaptureStatus().LastError;
        _eventLog.Append(
            "故障",
            "SCENE_CLEANUP_FAILED · 旧场景资源延迟清理仍失败 · " +
            FormatExceptionChain(cleanupFailure));
    }

    private void DeferSceneCleanup(IDisposable resource)
    {
        if (!_deferredSceneCleanupResources.Any(item =>
                ReferenceEquals(item, resource)))
        {
            _deferredSceneCleanupResources.Add(resource);
        }
    }

    private void AppendWesGatewayDiagnostics(WesGatewayStatus status)
    {
        _lastWesGatewayDiagnosticSignature = BuildWesGatewayDiagnosticSignature(status);
        if (status.IsRunning && !status.AllEndpointsHealthy)
        {
            _eventLog.Append(
                "警示",
                "WES 网关仅部分端点运行 · 请检查 HTTP/TCP/UDP 最后错误并重新启动");
        }

        if (status.IsRunning && !status.OutboxPumpRunning)
        {
            _eventLog.Append(
                "警示",
                "WES outbox 后台派发未运行 · pending 命令只能等待请求触发");
        }

        if (status.LastError is { } gatewayError &&
            !string.Equals(
                gatewayError,
                _lastDirectSceneCleanupDiagnostic,
                StringComparison.Ordinal))
        {
            _eventLog.Append(
                "警示",
                $"WES 网关最后错误 · {gatewayError}");
        }

        if (status.UdpPublishLastError is { } udpPublishError)
        {
            _eventLog.Append(
                "警示",
                $"WES UDP 发布最后错误 · {udpPublishError}");
        }

        if (status.HttpLastError is { } httpError)
        {
            _eventLog.Append(
                "警示",
                $"WES HTTP 监听最后错误 · {httpError}");
        }

        if (status.HttpLastRequestError is { } httpRequestError)
        {
            _eventLog.Append(
                "警示",
                $"WES HTTP 请求最后错误 · {httpRequestError}");
        }

        if (status.TcpLastError is { } tcpError)
        {
            _eventLog.Append(
                "警示",
                $"WES TCP 最后错误 · {tcpError}");
        }

        if (status.OutboxPumpLastError is { } outboxError)
        {
            _eventLog.Append(
                "警示",
                $"WES outbox 后台派发最后错误 · {outboxError}");
        }
    }

    private void LogWesGatewayDiagnosticChanges()
    {
        WesGatewayStatus status = _wesGatewayHost.CaptureStatus();
        if (string.Equals(
                BuildWesGatewayDiagnosticSignature(status),
                _lastWesGatewayDiagnosticSignature,
                StringComparison.Ordinal))
        {
            return;
        }

        AppendWesGatewayDiagnostics(status);
    }

    private static string BuildWesGatewayDiagnosticSignature(
        WesGatewayStatus status) =>
        $"{status.IsRunning}|{status.AllEndpointsHealthy}|" +
        $"{status.OutboxPumpRunning}|{status.OutboxPumpLastError}|" +
        $"{status.LastError}|{status.HttpLastError}|" +
        $"{status.HttpLastRequestError}|{status.TcpLastError}|" +
        $"{status.UdpPublishLastError}";

    private static string FormatExceptionChain(Exception exception)
    {
        const int maxNestedExceptions = 8;
        const int maxLength = 512;
        var parts = new List<string>
        {
            $"{exception.GetType().Name}: {exception.Message}",
        };
        IEnumerable<Exception> nested = exception is AggregateException aggregate
            ? aggregate.Flatten().InnerExceptions
            : EnumerateInnerExceptions(exception);
        parts.AddRange(
            nested
                .Take(maxNestedExceptions)
                .Select(inner =>
                    $"{inner.GetType().Name}: {inner.Message}"));

        string source = string.Join(" | ", parts);
        var builder = new System.Text.StringBuilder(
            Math.Min(source.Length, maxLength));
        foreach (char character in source)
        {
            if (builder.Length == maxLength - 1)
            {
                builder.Append('…');
                break;
            }

            builder.Append(char.IsControl(character) ? ' ' : character);
        }

        return builder.ToString().Trim();
    }

    private static IEnumerable<Exception> EnumerateInnerExceptions(
        Exception exception)
    {
        Exception? current = exception.InnerException;
        while (current is not null)
        {
            yield return current;
            current = current.InnerException;
        }
    }

    private SortingScenarioHost PrepareScenarioHost(
        ShowcaseVenue venue,
        AlgorithmProfile? algorithmProfile = null,
        int? robotCount = null)
    {
        int requestedRobotCount = Math.Clamp(
            robotCount ?? _robotCountTrackBar.Value,
            1,
            MaxRobotCount);
        SortingScenario scenario = CreateScenario(
            venue,
            requestedRobotCount,
            _accelerationTrackBar.Value / 10.0,
            _angularSpeedTrackBar.Value,
            algorithmProfile: algorithmProfile);
        return PrepareScenarioHost(
            scenario,
            applyMotionControls: true);
    }

    private SortingScenarioHost PrepareScenarioHost(
        SortingScenario scenario,
        bool applyMotionControls)
    {
        SortingScenarioHost? host = null;
        try
        {
            host = SortingScenarioHost.Create(
                scenario,
                _deferredSceneCleanupResources);
            host.Post(new ConfigureAutoIssueCommand(true));
            if (applyMotionControls)
            {
                double initialSpeed = _speedTrackBar.Value / 10.0;
                double initialAcceleration =
                    _accelerationTrackBar.Value / 10.0;
                host.Post(new ReconfigureAllMotionCommand(
                    initialSpeed,
                    initialAcceleration));
            }

            return host;
        }
        catch (Exception failure)
        {
            if (host is null)
            {
                DeferSceneCleanup(scenario);
                throw;
            }

            try
            {
                host.Dispose();
            }
            catch (Exception cleanupFailure)
            {
                DeferSceneCleanup(host);
                throw new AggregateException(
                    "新场景准备失败且候选场景清理失败。",
                    failure,
                    cleanupFailure);
            }

            throw;
        }
    }

    private SortingScenario CreateScenario(
        ShowcaseVenue venue,
        int robotCount,
        double accelerationMps2,
        double angularSpeedDegPerSec,
        IReadOnlyList<RobotPlacement>? robotPlacements = null,
        AlgorithmProfile? algorithmProfile = null)
    {
        AlgorithmProfile profile =
            algorithmProfile ?? _algorithmProfile;
        ScenarioTuningOptions scenarioTuning =
            ResolveScenarioTuning(venue, robotCount);
#if DEBUG
        if (_testDeviceFailure is { } failureAcceptance)
        {
            return ScenarioCompositionRoot.CreateSortingScenario(
                venue,
                robotCount,
                accelerationMps2,
                angularSpeedDegPerSec,
                profile,
                _algorithmCatalog,
                devicePortFactory: robot =>
                    new FaultInjectingSimulationDeviceAdapter(
                        robot,
                        failureAcceptance,
                        failureCount: _testDeviceFailureCount),
                robotPlacements: robotPlacements,
                initialPlacementOptions:
                    InitialRobotPlacementOptions.StratifiedByWorkArea,
                scenarioTuning: scenarioTuning);
        }
#endif
        return ScenarioCompositionRoot.CreateSortingScenario(
            venue,
            robotCount,
            accelerationMps2,
            angularSpeedDegPerSec,
            profile,
            _algorithmCatalog,
            robotPlacements: robotPlacements,
            initialPlacementOptions:
                InitialRobotPlacementOptions.StratifiedByWorkArea,
            scenarioTuning: scenarioTuning);
    }

    private ScenarioTuningOptions ResolveScenarioTuning(
        ShowcaseVenue venue,
        int robotCount)
    {
        if (_scenarioTuning.DynamicTrafficBatchProgression is not null)
        {
            return _scenarioTuning;
        }
        DynamicTrafficBatchProgressionOptions? gray =
            DynamicTrafficBatchGrayRollout
                .ResolveSixtyEfficiencyReciprocalBlockerShrink(
                    _leafWaiterShrinkGrayRequested,
                    venue,
                    robotCount)
            ?? DynamicTrafficBatchGrayRollout
                .ResolveFiftyEfficiencyLeafWaiterShrink(
                    _leafWaiterShrinkGrayRequested,
                    venue,
                    robotCount)
            ?? DynamicTrafficBatchGrayRollout
                .ResolveFortyEfficiencyLeafWaiterShrink(
                    _leafWaiterShrinkGrayRequested,
                    venue,
                    robotCount)
            ?? DynamicTrafficBatchGrayRollout
                .ResolveThirtyEfficiencyLeafWaiterShrink(
                    _leafWaiterShrinkGrayRequested,
                    venue,
                    robotCount)
            ?? DynamicTrafficBatchGrayRollout.ResolveFortyEfficiency(
                _dynamicTrafficBatchFortyRobotGrayRequested,
                venue,
                robotCount)
            ?? DynamicTrafficBatchGrayRollout.ResolveFortyRobot(
                _dynamicTrafficBatchFortyRobotGrayRequested,
                venue,
                robotCount)
            ?? DynamicTrafficBatchGrayRollout.ResolveTwentyRobot(
                _dynamicTrafficBatchGrayRequested,
                venue,
                robotCount)
            ?? DynamicTrafficBatchGrayRollout.ResolveThirtyEfficiency(
                _dynamicTrafficBatchGrayRequested,
                venue,
                robotCount)
            ?? DynamicTrafficBatchGrayRollout.Resolve(
                _dynamicTrafficBatchGrayRequested,
                venue);
        return gray is null
            ? _scenarioTuning
            : _scenarioTuning with
            {
                DynamicTrafficBatchProgression = gray,
                EnableBlockedRequesterTailShrink =
                    DynamicTrafficBatchGrayRollout
                        .UsesBlockedRequesterTailShrink(
                            venue,
                            robotCount)
                    || gray
                        .BlockedRequesterTailShrinkOnlyForLeafWaiter,
            };
    }

    private void UpdateMapFileNote(string? failure = null)
    {
        if (!string.IsNullOrWhiteSpace(failure))
        {
            _mapFileNote.Text = $"警告 · {failure}";
            _mapFileNote.ForeColor = UiTheme.StateFault;
            return;
        }

        if (_mapImportRequired)
        {
            _mapFileNote.Text =
                "尚未导入地图 · 请选择 RCS JSON 地图文件；导入成功后才开放监控与仿真";
            _mapFileNote.ForeColor = UiTheme.StateWarn;
            return;
        }

        _mapFileNote.Text = _currentMapPath is { } path
            ? $"地图文件 · {Path.GetFileName(path)}"
            : $"内置场景 · {_host.Venue.Name}";
        _mapFileNote.ForeColor = UiTheme.TextMuted;
    }

    /// <summary>
    /// 启动地图导入门禁：未导入 JSON 前只开放设置页和导入入口，
    /// 避免默认场景被误认为用户已经选择的正式场景。
    /// </summary>
    private void UpdateMapImportGateControls()
    {
        bool mapReady = !_mapImportRequired;
        _venueSegment.Enabled = mapReady;
        _mapVariantLabel.Enabled = mapReady;
        _mapVariantCombo.Enabled = mapReady;
        _saveMapButton.Enabled =
            mapReady && !_mapFileOperationInFlight;
        _openMapButton.Enabled = !_mapFileOperationInFlight;
        _headerMetrics.Visible = mapReady;

        if (_mapImportRequired)
        {
            SetButtonText(_openMapButton, "导入 JSON 地图", 128);
            _openMapButton.Variant = UiButtonVariant.Primary;
            _openMapButton.AccessibleName = "导入 JSON 地图";
        }
        else
        {
            SetButtonText(_openMapButton, "打开地图", 88);
            _openMapButton.Variant = UiButtonVariant.Secondary;
            _openMapButton.AccessibleName = "打开地图文件";
        }

        UpdateMapEditControls();
        UpdateRunControlState();
    }

    private CardPanel BuildFleetSettingsCard()
    {
        var card = new CardPanel(
            "车队与吞吐",
            "车辆数可即时调整；站点容量和任务队列深度应用后重建场景")
        {
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 0, 0, UiTheme.Scale(10)),
        };

        var stack = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = false,
            BackColor = UiTheme.Card,
            Padding = new Padding(0, UiTheme.Scale(6), 0, 0),
            Margin = Padding.Empty,
        };

        // 车辆数只有两种等价入口：滑杆用于快速调整，数字框用于精确输入。
        // 不再保留“添加”“移除当前车辆”按钮，避免同一个数量状态存在三套入口。
        var countRow = new TableLayoutPanel
        {
            ColumnCount = 3,
            RowCount = 1,
            Height = UiTheme.Scale(52),
            BackColor = UiTheme.Card,
            Margin = new Padding(0, 0, 0, UiTheme.Scale(6)),
            Padding = Padding.Empty,
        };
        countRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, UiTheme.Scale(64)));
        countRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        countRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, UiTheme.Scale(72)));
        countRow.RowStyles.Add(new RowStyle(SizeType.Absolute, UiTheme.Scale(52)));

        ConfigureTrackBar(
            _robotCountTrackBar,
            1,
            MaxRobotCount,
            ManualDemoRobotCount,
            5,
            "车辆数量");
        ConfigureRobotCountInput(_robotCountInput, ManualDemoRobotCount);

        countRow.Controls.Add(CreateCaption("车辆数"), 0, 0);
        countRow.Controls.Add(_robotCountTrackBar, 1, 0);
        countRow.Controls.Add(_robotCountInput, 2, 0);

        var tuningGrid = new TableLayoutPanel
        {
            ColumnCount = 4,
            RowCount = 14,
            AutoSize = true,
            Dock = DockStyle.Top,
            BackColor = UiTheme.Card,
            Margin = new Padding(0, 0, 0, UiTheme.Scale(4)),
            Padding = Padding.Empty,
        };
        tuningGrid.ColumnStyles.Add(
            new ColumnStyle(SizeType.Percent, 34f));
        tuningGrid.ColumnStyles.Add(
            new ColumnStyle(SizeType.Percent, 16f));
        tuningGrid.ColumnStyles.Add(
            new ColumnStyle(SizeType.Percent, 34f));
        tuningGrid.ColumnStyles.Add(
            new ColumnStyle(SizeType.Percent, 16f));
        AddScenarioTuningRow(
            tuningGrid,
            0,
            "上料容量",
            _pickupCapacityInput);
        AddScenarioTuningRow(
            tuningGrid,
            1,
            "格口容量",
            _dropCapacityInput);
        AddScenarioTuningRow(
            tuningGrid,
            2,
            "每车任务深度",
            _taskQueueDepthInput);
        AddScenarioTuningRow(
            tuningGrid,
            3,
            "空闲离场等待(拍)",
            _idleEvacuationDelayInput);
        AddScenarioTuningRow(
            tuningGrid,
            4,
            "路径缓存容量",
            _routeCacheCapacityInput);
        AddScenarioTuningRow(
            tuningGrid,
            5,
            "密集车队阈值",
            _denseFleetThresholdInput);
        AddScenarioTuningRow(
            tuningGrid,
            6,
            "租约自动推荐上限",
            _leaseRecommendationMaxRobotInput);
        AddScenarioTuningRow(
            tuningGrid,
            7,
            "空闲缓冲半径(格)",
            _idleEvacuationRadiusInput);
        AddScenarioTuningRow(
            tuningGrid,
            8,
            "ETA 短视窗(格)",
            _etaHorizonInput);
        AddScenarioTuningRow(
            tuningGrid,
            9,
            "ETA 有效期(拍)",
            _etaValidityInput);
        AddScenarioTuningRow(
            tuningGrid,
            10,
            "ETA 安全缓冲(拍)",
            _etaSafetyBufferInput);
        AddScenarioTuningRow(
            tuningGrid,
            11,
            "租约短视窗(格)",
            _leaseHorizonInput);
        AddScenarioTuningRow(
            tuningGrid,
            12,
            "租约有效期(拍)",
            _leaseValidityInput);
        AddScenarioTuningRow(
            tuningGrid,
            13,
            "租约安全缓冲(拍)",
            _leaseSafetyBufferInput);
        AddScenarioTuningRow(
            tuningGrid,
            14,
            "租约激活偏移(拍)",
            _leaseActivationOffsetInput);
        AddScenarioTuningRow(
            tuningGrid,
            15,
            "ETA 延迟反馈(%)",
            _observedDelayGainInput);
        AddScenarioTuningRow(
            tuningGrid,
            16,
            "租约冲突改路上限",
            _leaseRerouteMaxInput);
        AddScenarioTuningRow(
            tuningGrid,
            17,
            "联合租约选路车辆",
            _jointLeaseRouteRobotsInput);
        AddScenarioTuningRow(
            tuningGrid,
            18,
            "拥塞租约前视(格)",
            _contendedHorizonInput);
        AddScenarioTuningRow(
            tuningGrid,
            19,
            "拥塞前视上限(拍)",
            _contendedHorizonLimitInput);
        AddScenarioTuningRow(
            tuningGrid,
            20,
            "拥塞前视冷却(拍)",
            _contendedHorizonCooldownInput);
        AddScenarioTuningRow(
            tuningGrid,
            21,
            "进展收缩最少冲突车",
            _minProgressConflictInput);
        AddScenarioTuningRow(
            tuningGrid,
            22,
            "压力退场最少暂缓车",
            _minPressureDeferredRobotsInput);
        AddScenarioTuningRow(
            tuningGrid,
            23,
            "压力退场暂缓拍数",
            _minPressureDeferredTicksInput);
        AddScenarioTuningRow(
            tuningGrid,
            24,
            "租约退场持续(拍)",
            _pressureLeaseSuspensionTicksInput);
        AddScenarioTuningRow(
            tuningGrid,
            25,
            "退场无进展回滚(拍)",
            _pressureLeaseSuspensionProbeInput);
        AddScenarioTuningRow(
            tuningGrid,
            26,
            "派单公平领先量",
            _assignmentFairnessLeadInput);
        AddScenarioTuningRow(
            tuningGrid,
            27,
            "ETA 追赶阈值(秒)",
            _assignmentEtaSavingInput);

        var strategyPanel = new TableLayoutPanel
        {
            ColumnCount = 2,
            RowCount = 12,
            AutoSize = false,
            BackColor = UiTheme.Card,
            Margin = new Padding(0, UiTheme.Scale(2), 0, UiTheme.Scale(6)),
            Padding = Padding.Empty,
        };
        strategyPanel.ColumnStyles.Add(
            new ColumnStyle(SizeType.Percent, 50f));
        strategyPanel.ColumnStyles.Add(
            new ColumnStyle(SizeType.Percent, 50f));
        UiSwitch[] strategyChecks =
        [
            _trafficAwarePlanningCheck,
            _hardTrafficBlockersCheck,
            _retreatIntoPeersPathCheck,
            _avoidDeadlockReentryCheck,
            _cooperativeEvacuationCheck,
            _resetRecoveryBudgetCheck,
            _pathSmoothingCheck,
            _relayAfterDropCheck,
            _goalReleaseReplanningCheck,
            _blockedEventReplanningCheck,
            _idleEvacuationCheck,
            _routePlanningCacheCheck,
            _fleetScalePresetCheck,
            _fixedLaneTrafficCheck,
            _realtimeEtaShadowCheck,
            _timeWindowLeaseCheck,
            _leasePrefixAdmissionCheck,
            _selectiveLeasePreemptionCheck,
            _adaptiveLeaseConflictCheck,
            _leaseConflictRerouteCheck,
            _initialLeaseRouteSelectionCheck,
            _jointLeaseRouteSelectionCheck,
            _contentionAdaptiveHorizonCheck,
            _progressDrivenHorizonCheck,
            _pressureLeaseSuspensionCheck,
        ];
        string[] strategyLabels =
        [
            "交通感知规划",
            "使用硬占用格",
            "允许向同伴路径退让",
            "避免死锁重入",
            "无任务车协作让位",
            "失败后重置恢复预算",
            "启用路径平滑",
            "卸货后接力",
            "目标释放回切",
            "首次受阻受控改道",
            "任务后空闲离场",
            "路径规划缓存",
            "按车队规模自动装配",
            "固定车道约束",
            "实时 ETA 只读影子层",
            "跨拍时间窗租约",
            "租约远期冲突前缀准入",
            "租约选择性优先级抢占",
            "租约自适应冲突治理",
            "租约冲突感知改路",
            "租约感知首次多候选选路",
            "租约感知车队联合选路",
            "租约拥塞自适应前视",
            "租约进展驱动前视",
            "租约压力驱动退场/重入",
        ];
        for (int index = 0; index < strategyChecks.Length; index++)
        {
            UiSwitch check = strategyChecks[index];
            int row = index / 2;
            int column = index % 2;
            ConfigureCheckBox(check, strategyLabels[index], isChecked: false);
            check.Width =
                TextRenderer.MeasureText(
                    strategyLabels[index],
                    check.Font).Width +
                UiTheme.Scale(96);
            check.Margin = new Padding(
                0,
                0,
                UiTheme.Scale(8),
                UiTheme.Scale(3));
            if (column == 0)
            {
                strategyPanel.RowStyles.Add(
                    new RowStyle(SizeType.AutoSize));
            }
            strategyPanel.Controls.Add(check, column, row);
        }

        strategyPanel.Height = Enumerable.Range(
                0,
                (strategyChecks.Length + 1) / 2)
            .Sum(row => Enumerable.Range(0, 2)
                .Where(column =>
                    row * 2 + column < strategyChecks.Length)
                .Select(column =>
                {
                    UiSwitch check =
                        strategyChecks[row * 2 + column];
                    return check.Height + check.Margin.Vertical;
                })
                .Max());

        StyleGhostButton(
            _editTrafficLanesButton,
            "编辑固定车道方向…",
            168);
        _editTrafficLanesButton.AccessibleName =
            "编辑每列和每行的固定行驶方向";
        _editTrafficLanesButton.Margin =
            new Padding(0, 0, 0, UiTheme.Scale(4));
        _trafficLaneNote.Text = "当前固定车道：无";
        _trafficLaneNote.Font = UiTheme.FontSmall;
        _trafficLaneNote.ForeColor = UiTheme.TextMuted;
        _trafficLaneNote.BackColor = UiTheme.Card;
        _trafficLaneNote.AutoSize = false;
        _trafficLaneNote.Height =
            TextRenderer.MeasureText(
                "国",
                UiTheme.FontSmall).Height * 2 +
            UiTheme.Scale(12);
        _trafficLaneNote.Margin = Padding.Empty;

        StyleGhostButton(
            _applyScenarioTuningButton,
            "应用参数并重建",
            148);
        _applyScenarioTuningButton.AccessibleName =
            "应用效率参数与策略开关并重建场景";
        _applyScenarioTuningButton.Margin =
            new Padding(0, 0, 0, UiTheme.Scale(4));

        _scenarioTuningNote.Text =
            "容量上限由地图队列格决定；修改会重建场景并清空运行数据。";
        _scenarioTuningNote.Font = UiTheme.FontSmall;
        _scenarioTuningNote.ForeColor = UiTheme.TextMuted;
        _scenarioTuningNote.BackColor = UiTheme.Card;
        _scenarioTuningNote.AutoSize = false;
        _scenarioTuningNote.Height =
            TextRenderer.MeasureText("国", UiTheme.FontSmall).Height * 2 +
            UiTheme.Scale(12);
        _scenarioTuningNote.Margin = Padding.Empty;

        _fleetNote.Text = "当前操作车辆：—";
        _fleetNote.Font = UiTheme.FontSmall;
        _fleetNote.ForeColor = UiTheme.TextMuted;
        _fleetNote.BackColor = UiTheme.Card;
        _fleetNote.AutoSize = false;
        _fleetNote.Height = TextRenderer.MeasureText("国", UiTheme.FontSmall).Height * 2 + UiTheme.Scale(16);
        _fleetNote.Padding = new Padding(0, UiTheme.Scale(6), 0, 0);
        _fleetNote.Margin = Padding.Empty;

        var monitorActions = new FlowLayoutPanel
        {
            AutoSize = true,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            BackColor = UiTheme.Card,
            Margin = new Padding(0, UiTheme.Scale(6), 0, 0),
            Padding = Padding.Empty,
        };
        StyleGhostButton(_openMonitorButton, "前往监控页选择", 132);
        _openMonitorButton.AccessibleName = "前往监控页选择当前操作车辆";
        _openMonitorButton.Margin = Padding.Empty;
        monitorActions.Controls.Add(_openMonitorButton);
        monitorActions.Height = _openMonitorButton.Height + UiTheme.Scale(6);

        stack.Controls.Add(countRow);
        stack.Controls.Add(tuningGrid);
        stack.Controls.Add(strategyPanel);
        stack.Controls.Add(_editTrafficLanesButton);
        stack.Controls.Add(_trafficLaneNote);
        stack.Controls.Add(_applyScenarioTuningButton);
        stack.Controls.Add(_scenarioTuningNote);
        stack.Controls.Add(_fleetNote);
        stack.Controls.Add(monitorActions);

        // 高度显式累加：Dock 之后 AutoSize 不参与尺寸计算，见 BuildDisplaySettingsCard 的同一条注解。
        stack.Height = stack.Padding.Vertical +
            countRow.Height + countRow.Margin.Vertical +
            tuningGrid.PreferredSize.Height + tuningGrid.Margin.Vertical +
            strategyPanel.Height + strategyPanel.Margin.Vertical +
            _editTrafficLanesButton.Height +
                _editTrafficLanesButton.Margin.Vertical +
            _trafficLaneNote.Height +
                _trafficLaneNote.Margin.Vertical +
            _applyScenarioTuningButton.Height +
                _applyScenarioTuningButton.Margin.Vertical +
            _scenarioTuningNote.Height + _scenarioTuningNote.Margin.Vertical +
            _fleetNote.Height + _fleetNote.Margin.Vertical +
            monitorActions.Height + monitorActions.Margin.Vertical;

        // FlowLayoutPanel 在 TopDown 方向不会把子控件拉宽到容器宽度，
        // 因此显式同步数量行与车辆说明的宽度，避免滑杆被压成短条。
        void SyncRowWidths()
        {
            int available = stack.ClientSize.Width - stack.Padding.Horizontal;
            if (available <= 0)
            {
                return;
            }

            if (countRow.Width != available)
            {
                countRow.Width = available;
            }

            if (_fleetNote.Width != available)
            {
                _fleetNote.Width = available;
            }

            if (tuningGrid.Width != available)
            {
                tuningGrid.Width = available;
            }

            if (strategyPanel.Width != available)
            {
                strategyPanel.Width = available;
            }

            if (_scenarioTuningNote.Width != available)
            {
                _scenarioTuningNote.Width = available;
            }

            if (monitorActions.Width != available)
            {
                monitorActions.Width = available;
            }
        }

        stack.Resize += (_, _) => SyncRowWidths();

        card.AddContent(stack);

        // 主动同步一次：首次显示时 Resize 未必在可见前触发，
        // 而控件宽度若还停在默认值上，用户第一眼看到的就是错位的布局。
        SyncRowWidths();

        return card;
    }

    private CardPanel BuildMotionSettingsCard()
    {
        var card = new CardPanel("仿真参数", "改动立即生效，不打断正在执行的任务")
        {
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 0, 0, UiTheme.Scale(10)),
        };

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            ColumnCount = 3,
            RowCount = 4,
            BackColor = UiTheme.Card,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, UiTheme.Scale(84)));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, UiTheme.Scale(86)));

        // 行高与整表高度都要显式给：TableLayoutPanel 放在 Dock=Fill 的内容区里
        // 不会自己撑开，不给高度会得到一张 0 高的表，三行内容全部叠在一起。
        for (int i = 0; i < 3; i++)
        {
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, UiTheme.Scale(52)));
        }

        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, UiTheme.Scale(34)));
        layout.Height = (UiTheme.Scale(52) * 3) + UiTheme.Scale(34);

        ConfigureTrackBar(_speedTrackBar,
            (int)(MinSpeedMps * 10), (int)(MaxSpeedLimitMps * 10),
            (int)(RobotDefaults.MaxSpeedMps * 10), 5, "最高速度");
        ConfigureTrackBar(_accelerationTrackBar,
            (int)(MinAccelerationMps2 * 10), (int)(MaxAccelerationLimitMps2 * 10),
            (int)(SortingScenario.DefaultAccelerationMps2 * 10), 10, "加速度");
        ConfigureTrackBar(_angularSpeedTrackBar,
            (int)MinAngularSpeedDegPerSec, (int)MaxAngularSpeedDegPerSec,
            (int)SortingScenario.DefaultAngularSpeedDegPerSec, 30, "角速度");

        ConfigureValueLabel(_speedValueLabel);
        ConfigureValueLabel(_accelerationValueLabel);
        ConfigureValueLabel(_angularSpeedValueLabel);

        layout.Controls.Add(CreateCaption("最高速度"), 0, 0);
        layout.Controls.Add(_speedTrackBar, 1, 0);
        layout.Controls.Add(_speedValueLabel, 2, 0);

        layout.Controls.Add(CreateCaption("加速度"), 0, 1);
        layout.Controls.Add(_accelerationTrackBar, 1, 1);
        layout.Controls.Add(_accelerationValueLabel, 2, 1);

        layout.Controls.Add(CreateCaption("角速度"), 0, 2);
        layout.Controls.Add(_angularSpeedTrackBar, 1, 2);
        layout.Controls.Add(_angularSpeedValueLabel, 2, 2);

        var hotkeyHint = new Label
        {
            Text = "键盘：1 循环最高速度预设 · 2 加速度 · 3 角速度（Shift+数字 反向循环）",
            Dock = DockStyle.Fill,
            AutoSize = false,
            TextAlign = ContentAlignment.MiddleLeft,
            Font = UiTheme.FontSmall,
            ForeColor = UiTheme.TextMuted,
            BackColor = UiTheme.Card,
            Margin = Padding.Empty,
        };
        layout.Controls.Add(hotkeyHint, 0, 3);
        layout.SetColumnSpan(hotkeyHint, 3);

        card.AddContent(layout);
        UpdateMotionValueLabels();
        return card;
    }

    private CardPanel BuildDisplaySettingsCard()
    {
        var card = new CardPanel("演示模式与显示", "默认手动演示；开启自动补单后用于自动分拣演示")
        {
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
        };

        // 操作模式与站点显示开关并排。
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            ColumnCount = 2,
            RowCount = 4,
            AutoSize = false,
            BackColor = UiTheme.Card,
            Padding = new Padding(0, UiTheme.Scale(4), 0, 0),
            Margin = Padding.Empty,
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, UiTheme.Scale(42)));

        ConfigureCheckBox(_autoIssueCheck, "自动补单（自动分拣演示）", isChecked: true);
        ConfigureCheckBox(_showLabelCheck, "显示上料站与格口", _showStations);
        ConfigureCheckBox(
            _autoArchiveTaskFlowCheck,
            "终态、故障或停止时自动归档任务流",
            isChecked: false);
        ConfigureCheckBox(
            _autoArchiveFaultEvidenceCheck,
            "后续故障发生时自动归档证据",
            isChecked: false);
        _autoIssueCheck.Dock = DockStyle.Fill;
        _showLabelCheck.Dock = DockStyle.Fill;
        _autoArchiveTaskFlowCheck.Dock = DockStyle.Fill;
        _autoArchiveFaultEvidenceCheck.Dock = DockStyle.Fill;
        _autoIssueCheck.Margin = new Padding(0, 0, 0, UiTheme.Scale(2));
        _showLabelCheck.Margin = Padding.Empty;
        _autoArchiveTaskFlowCheck.Margin = Padding.Empty;
        _autoArchiveFaultEvidenceCheck.Margin = Padding.Empty;

        var note = new Label
        {
            Text = "关闭自动补单时，程序装载场景但不会派发任务，直接控制车辆即可。\r\n" +
                   "格口容量由设置页按地图队列上限配置；电量模型尚未实现。\r\n" +
                   "任务流自动归档不包含车辆位姿、交通预约或运行状态，不能直接恢复现场。",
            Dock = DockStyle.Fill,
            Font = UiTheme.FontSmall,
            ForeColor = UiTheme.TextMuted,
            BackColor = UiTheme.Card,
            AutoSize = false,
            Height = TextRenderer.MeasureText("国", UiTheme.FontSmall).Height * 3 + UiTheme.Scale(16),
            Padding = new Padding(0, UiTheme.Scale(10), 0, 0),
            Margin = Padding.Empty,
        };

        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, UiTheme.Scale(42)));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, UiTheme.Scale(42)));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, note.Height));
        layout.Height =
            layout.Padding.Vertical
            + UiTheme.Scale(126)
            + note.Height;

        layout.Controls.Add(_autoIssueCheck, 0, 0);
        layout.Controls.Add(_showLabelCheck, 1, 0);
        layout.Controls.Add(_autoArchiveTaskFlowCheck, 0, 1);
        layout.SetColumnSpan(_autoArchiveTaskFlowCheck, 2);
        layout.Controls.Add(_autoArchiveFaultEvidenceCheck, 0, 2);
        layout.SetColumnSpan(_autoArchiveFaultEvidenceCheck, 2);
        layout.Controls.Add(note, 0, 3);
        layout.SetColumnSpan(note, 2);

        card.AddContent(layout);
        return card;
    }

    private static void ConfigureTrackBar(
        UiSlider bar,
        int min,
        int max,
        int value,
        int tickFrequency,
        string accessibleName)
    {
        bar.AccessibleName = accessibleName;
        bar.Minimum = min;
        bar.Maximum = max;

        bar.TickFrequency = Math.Max(tickFrequency, 1);

        bar.SmallChange = 1;
        bar.LargeChange = Math.Max((max - min) / 10, 1);
        bar.AutoSize = false;
        bar.Height = UiTheme.Scale(34);
        bar.Dock = DockStyle.Fill;
        bar.Margin = new Padding(0, UiTheme.Scale(12), UiTheme.Scale(8), UiTheme.Scale(12));
        bar.Value = Math.Clamp(value, min, max);
    }

    private static void ConfigureValueLabel(Label label)
    {
        label.AutoSize = false;
        label.Dock = DockStyle.Fill;
        label.TextAlign = ContentAlignment.MiddleLeft;
        label.Font = UiTheme.FontBody;
        label.ForeColor = UiTheme.TextPrimary;
        label.BackColor = UiTheme.Card;
        label.Margin = Padding.Empty;
    }

    /// <summary>
    /// 车数数字框：滑杆之外的精确输入通道。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 上限与滑杆共用 <see cref="MaxRobotCount"/>。步长取 1：加减按钮点一次正好一台，
    /// 与「20 加减要一直按」这个诉求对齐（用户抱怨的是滑杆没有步进按钮，
    /// 而不是缺一个能一次跳 5 台的按钮）。
    /// </para>
    /// <para>
    /// 不在这里绑事件：事件接线统一放在 <c>WireEvents</c>，否则控件构造与行为分离，
    /// 排查「点了没反应」时要满文件找。
    /// </para>
    /// </remarks>
    private static void ConfigureRobotCountInput(NumericUpDown input, int value)
    {
        input.Minimum = 1;
        input.Maximum = MaxRobotCount;
        input.Increment = 1;
        input.Value = Math.Clamp(value, 1, MaxRobotCount);
        input.Font = UiTheme.FontBody;
        input.AccessibleName = "车辆数量输入";
        input.AccessibleDescription = "直接输入目标车辆数，停止输入后应用。";
        input.ForeColor = UiTheme.TextPrimary;
        input.BackColor = UiTheme.Card;
        input.BorderStyle = BorderStyle.FixedSingle;
        input.TextAlign = HorizontalAlignment.Center;
        input.AutoSize = false;
        input.Dock = DockStyle.Fill;

        // 车辆数只接受“直接键入”和滑杆调整；隐藏原生上下箭头，避免再出现 ±1 入口。
        if (input.Controls.Count > 0)
        {
            input.Controls[0].Visible = false;
        }

        // 上下外边距与滑杆一致：两者同一行，居中线要能对上。
        input.Margin = new Padding(0, UiTheme.Scale(12), UiTheme.Scale(8), UiTheme.Scale(12));
    }

    private static void AddScenarioTuningRow(
        TableLayoutPanel grid,
        int row,
        string caption,
        NumericUpDown input)
    {
        ConfigureIntegerInput(input, 1, 1, 1, caption);
        int gridRow = row / 2;
        int column = row % 2 == 0 ? 0 : 2;
        if (column == 0)
        {
            grid.RowStyles.Add(
                new RowStyle(
                    SizeType.Absolute,
                    UiTheme.Scale(36)));
        }
        grid.Controls.Add(
            CreateCaption(caption),
            column,
            gridRow);
        grid.Controls.Add(input, column + 1, gridRow);
    }

    private static void ConfigureIntegerInput(
        NumericUpDown input,
        int minimum,
        int maximum,
        int value,
        string accessibleName)
    {
        input.Minimum = Math.Min(minimum, maximum);
        input.Maximum = Math.Max(minimum, maximum);
        input.Increment = 1;
        input.Value = Math.Clamp(
            value,
            (int)input.Minimum,
            (int)input.Maximum);
        input.Font = UiTheme.FontBody;
        input.AccessibleName = accessibleName;
        input.ForeColor = UiTheme.TextPrimary;
        input.BackColor = UiTheme.Card;
        input.BorderStyle = BorderStyle.FixedSingle;
        input.TextAlign = HorizontalAlignment.Center;
        input.AutoSize = false;
        input.Dock = DockStyle.Fill;
        input.Margin = new Padding(
            UiTheme.Scale(6),
            UiTheme.Scale(2),
            0,
            UiTheme.Scale(2));
    }

    private static void ConfigureDecimalInput(
        NumericUpDown input,
        decimal minimum,
        decimal maximum,
        decimal value,
        decimal increment,
        int decimalPlaces,
        string accessibleName)
    {
        input.DecimalPlaces = decimalPlaces;
        input.Minimum = Math.Min(minimum, maximum);
        input.Maximum = Math.Max(minimum, maximum);
        input.Increment = increment;
        input.Value = Math.Clamp(
            value,
            input.Minimum,
            input.Maximum);
        input.Font = UiTheme.FontBody;
        input.AccessibleName = accessibleName;
        input.ForeColor = UiTheme.TextPrimary;
        input.BackColor = UiTheme.Card;
        input.BorderStyle = BorderStyle.FixedSingle;
        input.TextAlign = HorizontalAlignment.Center;
        input.AutoSize = false;
        input.Dock = DockStyle.Fill;
        input.Margin = new Padding(
            UiTheme.Scale(6),
            UiTheme.Scale(2),
            0,
            UiTheme.Scale(2));
    }

    private static void ConfigureCheckBox(UiSwitch box, string text, bool isChecked)
    {
        box.Text = text;
        box.AccessibleName = text;
        box.Checked = isChecked;

        // 宽高按实测文字给足：写死 300×32 时，144 DPI 下 9pt 正文实测行高约 24px，
        // 「显示上料站与格口」这类较长文案会顶破控件边界，表现为文字被裁一半。
        box.Width = TextRenderer.MeasureText(text, UiTheme.FontBody).Width + UiTheme.Scale(40);
        box.Height = TextRenderer.MeasureText(text, UiTheme.FontBody).Height + UiTheme.Scale(12);
        box.Font = UiTheme.FontBody;
        box.ForeColor = UiTheme.TextPrimary;
        box.BackColor = UiTheme.Card;
        box.Margin = new Padding(0, 0, 0, UiTheme.Scale(4));
    }

    private static Label CreateCaption(string text) => new()
    {
        Text = text,
        AutoSize = false,
        Dock = DockStyle.Fill,
        TextAlign = ContentAlignment.MiddleLeft,
        Font = UiTheme.FontBody,
        ForeColor = UiTheme.SectionTitle,
        BackColor = UiTheme.Card,
        Margin = Padding.Empty,
    };

    /// <summary>
    /// 把所有控件挂到窗体上。
    /// </summary>
    /// <remarks>
    /// **Dock 按逆 z-order 处理：后加入的控件先停靠。** 因此这里的加入顺序是
    /// 停靠顺序的完全反转，目标停靠顺序为
    /// statusBar(Bottom) → topBar(Top) → rail(Left)
    /// → [四个视图容器争夺 Fill] → 监控页的 kpiArea(Top) → sidePanel(Right)
    /// → mapLegend(Bottom) → mapCard(Top) → canvas(剩余)。
    /// <para>
    /// 四个 Fill 控件必须最先加入（最后停靠），靠 Visible 互斥；
    /// <see cref="Control.Visible"/> 为 false 的控件不参与 Dock 布局，
    /// 因此不会出现「某个隐藏视图吃掉了画布空间」。
    /// </para>
    /// </remarks>
    private void AssembleControls()
    {
        // Fill 层（最后停靠，最先加入）
        Controls.Add(_mapArea);
        Controls.Add(_taskView);
        Controls.Add(_statsView);
        Controls.Add(_wesView);
        Controls.Add(_settingsView);

        // 监控页外围：业务栏在右，事件流横贯底部。
        Controls.Add(_sidePanelCard);
        Controls.Add(_eventCard);

        // 外壳
        Controls.Add(_rail);
        Controls.Add(_topBar);
        Controls.Add(_statusBar);

        _taskView.Visible = false;
        _statsView.Visible = false;
        _wesView.Visible = false;
        _settingsView.Visible = false;
    }

    // ---------------------------------------------------------------- 事件接线

    private void WireEvents()
    {
        KeyDown += (_, e) =>
            RunGuardedUiAction(
                "键盘按下转发",
                () => ForwardKeyDownToCanvas(null, e));
        KeyPress += (_, e) =>
            RunGuardedUiAction(
                "键盘字符转发",
                () => ForwardKeyPressToCanvas(null, e));
        KeyUp += (_, e) =>
            RunGuardedUiAction(
                "键盘抬起转发",
                () => ForwardKeyUpToCanvas(null, e));

        _canvas.ViewChanged += (_, _) => UpdateViewStatus();
        _canvas.HoveredCellChanged += (_, e) => UpdateCursorStatus(e);
        _canvas.RobotSelected += (_, robotId) => SelectRobot(robotId);
        _canvas.CellClicked += (_, e) => HandleCellClicked(e);
        _canvas.EditCellClicked += (_, e) =>
        {
            if (e.Cell is { } cell)
            {
                ToggleMapEditCellSelection(cell);
            }
        };
        _canvas.CancelRequested += (_, e) => HandleCanvasCancelRequested(e);
        _canvas.CellRightClicked += (_, e) =>
        {
            if (e.Cell is { } cell)
            {
                HandleMapCellRightClick(cell);
            }
        };

        _canvas.ManualControlChanged += (_, e) => HandleManualControl(e);
        _canvas.MotionParameterAdjustmentRequested += (_, e) => AdjustMotionParameter(e);
        // 滑杆只在用户松手后生效（MouseUp / KeyUp），拖动过程中不逐步增减：
        // 一次拖动会经过十几个中间值，逐步增减会让车队在一帧内反复重建。
        // 不再把焦点抢回画布：抢焦点会让「按住方向键微调」在校验失败后直接失效
        // （焦点跳到画布，后续方向键变成控车）。焦点处理交给 ApplyRobotCount 的
        // keepFocus 参数按来源决定。
        _robotCountTrackBar.MouseUp += (_, _) => ApplyRobotCount(_robotCountTrackBar.Value, keepFocus: false);
        _robotCountTrackBar.KeyUp += (_, _) => ApplyRobotCount(_robotCountTrackBar.Value, keepFocus: true);

        // 数字框：ValueChanged 在键入过程中会逐字符触发（打 "35" 时中间会出现 "3"），
        // 直接应用会把车队一路删到 3 台再补回来。因此统一走去抖：
        // 停止输入 400 ms 后才真正调整，上/下按钮连点也会合并成一次。
        _robotCountInput.ValueChanged += (_, _) =>
        {
            if (_syncingRobotCount)
            {
                return;
            }

            // 数字框表达目标值，滑杆必须立即跟随该目标，而不是等车队实际
            // 重建完成后才一起跳变。这里只同步显示，不触发车队调整。
            _robotCountTrackBar.Value = (int)_robotCountInput.Value;
            _robotCountDebounce.Stop();
            _robotCountDebounce.Start();
        };

        _robotCountDebounce.Tick += (_, _) =>
        {
            _robotCountDebounce.Stop();

            if (_syncingRobotCount || IsDisposed)
            {
                return;
            }

            ApplyRobotCount((int)_robotCountInput.Value, keepFocus: true);
        };

        // 回车与离开焦点都立刻结算，不等满 400 ms：用户已经用动作宣告输入结束。
        _robotCountInput.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter)
            {
                e.SuppressKeyPress = true;
                _robotCountDebounce.Stop();
                ApplyRobotCount((int)_robotCountInput.Value, keepFocus: true);
            }
        };

        _robotCountInput.LostFocus += (_, _) =>
        {
            if (!_robotCountDebounce.Enabled)
            {
                return;
            }

            _robotCountDebounce.Stop();
            ApplyRobotCount((int)_robotCountInput.Value, keepFocus: true);
        };

        _simulationTimer.Interval = RenderIntervalMs;
        _simulationTimer.Tick += (_, _) =>
            RunGuardedUiAction("界面刷新", AdvanceSimulation);

        _runButton.Click += (_, _) =>
            RunGuardedUiAction("运行控制", ToggleRun);
        _stepButton.Click += (_, _) =>
            RunGuardedUiAction("单步运行", StepSimulationRun);
        _stopButton.Click += (_, _) =>
            RunGuardedUiOperation("停止运行", StopSimulationRunAsync);
        _emergencyStopButton.Click += (_, _) => EmergencyStopSimulation();
        _clearScreenButton.Click += (_, _) =>
            RunGuardedUiAction("清空事件屏幕", ClearEventScreen);
        _exportFaultButton.Click += (_, _) => ExportFaultEvidence();
        _inspectFaultButton.Click += (_, _) => InspectFaultEvidence();
        _createTaskButton.Click += (_, _) => CreateTask();
        _cancelTaskButton.Click += (_, _) => CancelSelectedTask();
        _exportTaskFlowButton.Click += (_, _) =>
            RunGuardedUiOperation("任务流归档", ExportTaskFlowAsync);
        _taskHistoryButton.Click += (_, _) =>
            RunGuardedUiOperation("任务历史浏览", BrowseTaskFlowHistoryAsync);
        _compareExperimentButton.Click += (_, _) =>
            RunGuardedUiAction("打开实验比较", CompareExperiments);
        _exportExperimentButton.Click += (_, _) => ExportExperiment();
        _openMapButton.Click += (_, _) =>
            RunGuardedUiOperation("地图打开", OpenMapFileAsync);
        _saveMapButton.Click += (_, _) =>
            RunGuardedUiOperation("地图保存", SaveMapFileAsync);
        _saveMapVersionButton.Click += (_, _) =>
            RunGuardedUiOperation(
                "保存地图版本",
                SaveMapEditVersionAsync);
        _discardMapEditButton.Click += (_, _) =>
            RunGuardedUiAction(
                "放弃地图编辑",
                DiscardMapEdit);
        _openMonitorButton.Click += (_, _) =>
            RunGuardedUiAction(
                "切换到监控页",
                () => SwitchView(ViewMonitor));
        _applyScenarioTuningButton.Click += (_, _) =>
            RunGuardedUiAction(
                "应用场景效率参数",
                ApplyScenarioTuning);
        _editTrafficLanesButton.Click += (_, _) =>
            RunGuardedUiAction(
                "编辑固定车道方向",
                EditTrafficLaneDirections);

        _taskTable.TaskSelected += (_, taskId) =>
            RunGuardedUiAction("选择任务", () =>
            {
                _selectedTaskId = taskId;
                UpdateCancelTaskState();
            });

        _taskFilterSegment.SelectionChanged += (_, index) =>
            RunGuardedUiAction("筛选任务", () =>
            {
                _taskFilter = index switch
                {
                    1 => TaskFilter.Active,
                    2 => TaskFilter.Completed,
                    3 => TaskFilter.Exceptional,
                    _ => TaskFilter.All,
                };
                RefreshTaskTable(_host.Snapshot);
            });

        _taskSearchInput.TextChanged += (_, _) =>
            RunGuardedUiAction("搜索任务", () =>
            {
                _taskSearchText = _taskSearchInput.Text.Trim();
                RefreshTaskTable(_host.Snapshot);
            });

        _speedTrackBar.ValueChanged += (_, _) => ApplyMotionConfiguration();
        _accelerationTrackBar.ValueChanged += (_, _) => ApplyMotionConfiguration();
        _angularSpeedTrackBar.ValueChanged += (_, _) => ApplyMotionConfiguration();
        _trafficAwarePlanningCheck.CheckedChanged += (_, _) =>
            _hardTrafficBlockersCheck.Enabled =
                !_fleetScalePresetCheck.Checked &&
                _trafficAwarePlanningCheck.Checked;
        _routePlanningCacheCheck.CheckedChanged += (_, _) =>
            _routeCacheCapacityInput.Enabled =
                _routePlanningCacheCheck.Checked;
        _goalReleaseReplanningCheck.CheckedChanged += (_, _) =>
        {
            if (!_syncingScenarioTuning &&
                _goalReleaseReplanningCheck.Checked)
            {
                _blockedEventReplanningCheck.Checked = false;
            }
        };
        _blockedEventReplanningCheck.CheckedChanged += (_, _) =>
        {
            if (!_syncingScenarioTuning &&
                _blockedEventReplanningCheck.Checked)
            {
                _goalReleaseReplanningCheck.Checked = false;
            }
        };
        _idleEvacuationCheck.CheckedChanged += (_, _) =>
        {
            _idleEvacuationDelayInput.Enabled =
                _idleEvacuationCheck.Checked;
            _idleEvacuationRadiusInput.Enabled =
                _idleEvacuationCheck.Checked;
        };
        _fleetScalePresetCheck.CheckedChanged += (_, _) =>
        {
            _denseFleetThresholdInput.Enabled =
                _fleetScalePresetCheck.Checked;
            _trafficAwarePlanningCheck.Enabled =
                !_fleetScalePresetCheck.Checked;
            _hardTrafficBlockersCheck.Enabled =
                !_fleetScalePresetCheck.Checked &&
                _trafficAwarePlanningCheck.Checked;
        };
        _realtimeEtaShadowCheck.CheckedChanged += (_, _) =>
        {
            _etaHorizonInput.Enabled =
                _realtimeEtaShadowCheck.Checked;
            _etaValidityInput.Enabled =
                _realtimeEtaShadowCheck.Checked;
            _etaSafetyBufferInput.Enabled =
                _realtimeEtaShadowCheck.Checked;
            _observedDelayGainInput.Enabled =
                _realtimeEtaShadowCheck.Checked;
        };
        _timeWindowLeaseCheck.CheckedChanged += (_, _) =>
        {
            if (_timeWindowLeaseCheck.Checked)
            {
                _fixedLaneTrafficCheck.Checked = false;
            }
            _fixedLaneTrafficCheck.Enabled =
                !_timeWindowLeaseCheck.Checked;
            UpdateTrafficLaneNote();
            _leaseHorizonInput.Enabled =
                _timeWindowLeaseCheck.Checked;
            _leaseValidityInput.Enabled =
                _timeWindowLeaseCheck.Checked;
            _leaseSafetyBufferInput.Enabled =
                _timeWindowLeaseCheck.Checked;
            _leaseActivationOffsetInput.Enabled =
                _timeWindowLeaseCheck.Checked;
            _leasePrefixAdmissionCheck.Enabled =
                _timeWindowLeaseCheck.Checked;
            _selectiveLeasePreemptionCheck.Enabled =
                _timeWindowLeaseCheck.Checked;
            _adaptiveLeaseConflictCheck.Enabled =
                _timeWindowLeaseCheck.Checked;
            _leaseConflictRerouteCheck.Enabled =
                _timeWindowLeaseCheck.Checked;
            _initialLeaseRouteSelectionCheck.Enabled =
                _timeWindowLeaseCheck.Checked;
            _jointLeaseRouteSelectionCheck.Enabled =
                _timeWindowLeaseCheck.Checked;
            _contentionAdaptiveHorizonCheck.Enabled =
                _timeWindowLeaseCheck.Checked;
            _progressDrivenHorizonCheck.Enabled =
                _timeWindowLeaseCheck.Checked;
            _pressureLeaseSuspensionCheck.Enabled =
                _timeWindowLeaseCheck.Checked;
            _leaseRerouteMaxInput.Enabled =
                _timeWindowLeaseCheck.Checked &&
                _leaseConflictRerouteCheck.Checked;
            _jointLeaseRouteRobotsInput.Enabled =
                _timeWindowLeaseCheck.Checked &&
                _jointLeaseRouteSelectionCheck.Checked;
            _contendedHorizonInput.Enabled =
                _timeWindowLeaseCheck.Checked &&
                (_contentionAdaptiveHorizonCheck.Checked ||
                 _progressDrivenHorizonCheck.Checked);
            _contendedHorizonLimitInput.Enabled =
                _timeWindowLeaseCheck.Checked &&
                _contentionAdaptiveHorizonCheck.Checked;
            _contendedHorizonCooldownInput.Enabled =
                _timeWindowLeaseCheck.Checked &&
                _contentionAdaptiveHorizonCheck.Checked;
            _minProgressConflictInput.Enabled =
                _timeWindowLeaseCheck.Checked &&
                _progressDrivenHorizonCheck.Checked;
            _minPressureDeferredRobotsInput.Enabled =
                _timeWindowLeaseCheck.Checked &&
                _pressureLeaseSuspensionCheck.Checked;
            _minPressureDeferredTicksInput.Enabled =
                _timeWindowLeaseCheck.Checked &&
                _pressureLeaseSuspensionCheck.Checked;
            _pressureLeaseSuspensionTicksInput.Enabled =
                _timeWindowLeaseCheck.Checked &&
                _pressureLeaseSuspensionCheck.Checked;
            _pressureLeaseSuspensionProbeInput.Enabled =
                _timeWindowLeaseCheck.Checked &&
                _pressureLeaseSuspensionCheck.Checked;
        };
        _fixedLaneTrafficCheck.CheckedChanged += (_, _) =>
            UpdateTrafficLaneNote();
        _leaseConflictRerouteCheck.CheckedChanged += (_, _) =>
        {
            _leaseRerouteMaxInput.Enabled =
                _timeWindowLeaseCheck.Checked &&
                _leaseConflictRerouteCheck.Checked;
        };
        _jointLeaseRouteSelectionCheck.CheckedChanged += (_, _) =>
        {
            _jointLeaseRouteRobotsInput.Enabled =
                _timeWindowLeaseCheck.Checked &&
                _jointLeaseRouteSelectionCheck.Checked;
        };
        _contentionAdaptiveHorizonCheck.CheckedChanged += (_, _) =>
        {
            _contendedHorizonInput.Enabled =
                _timeWindowLeaseCheck.Checked &&
                (_contentionAdaptiveHorizonCheck.Checked ||
                 _progressDrivenHorizonCheck.Checked);
            _contendedHorizonLimitInput.Enabled =
                _timeWindowLeaseCheck.Checked &&
                _contentionAdaptiveHorizonCheck.Checked;
            _contendedHorizonCooldownInput.Enabled =
                _timeWindowLeaseCheck.Checked &&
                _contentionAdaptiveHorizonCheck.Checked;
        };
        _progressDrivenHorizonCheck.CheckedChanged += (_, _) =>
        {
            _contendedHorizonInput.Enabled =
                _timeWindowLeaseCheck.Checked &&
                (_contentionAdaptiveHorizonCheck.Checked ||
                 _progressDrivenHorizonCheck.Checked);
            _minProgressConflictInput.Enabled =
                _timeWindowLeaseCheck.Checked &&
                _progressDrivenHorizonCheck.Checked;
        };
        _pressureLeaseSuspensionCheck.CheckedChanged += (_, _) =>
        {
            _minPressureDeferredRobotsInput.Enabled =
                _timeWindowLeaseCheck.Checked &&
                _pressureLeaseSuspensionCheck.Checked;
            _minPressureDeferredTicksInput.Enabled =
                _timeWindowLeaseCheck.Checked &&
                _pressureLeaseSuspensionCheck.Checked;
            _pressureLeaseSuspensionTicksInput.Enabled =
                _timeWindowLeaseCheck.Checked &&
                _pressureLeaseSuspensionCheck.Checked;
            _pressureLeaseSuspensionProbeInput.Enabled =
                _timeWindowLeaseCheck.Checked &&
                _pressureLeaseSuspensionCheck.Checked;
        };

        _autoIssueCheck.CheckedChanged += (_, _) =>
            RunGuardedUiAction("自动补单设置", () =>
            {
                if (_runControl.CanAdvance)
                {
                    _host.Post(new ConfigureAutoIssueCommand(
                        _autoIssueCheck.Checked));
                }

                _eventLog.Append(
                    "参数",
                    _autoIssueCheck.Checked
                        ? "自动补单已开启 · 自动分拣演示模式"
                        : "自动补单已关闭 · 手动控制模式");
            });

        _autoArchiveTaskFlowCheck.CheckedChanged += (_, _) =>
            RunGuardedUiAction(
                "自动归档任务流设置",
                ToggleAutomaticTaskFlowArchive);

        _autoArchiveFaultEvidenceCheck.CheckedChanged += (_, _) =>
            RunGuardedUiAction(
                "自动归档故障证据设置",
                ToggleAutomaticFaultEvidenceArchive);

        _showLabelCheck.CheckedChanged += (_, _) =>
            RunGuardedUiAction(
                "站点标签显示",
                () => SetStationsVisible(_showLabelCheck.Checked));

        _venueSegment.SelectionChanged += (_, index) =>
            RunGuardedUiAction(
                "切换场地",
                () => HandleVenueSelection(index));

        _mapVariantCombo.SelectedIndexChanged += (_, _) =>
            RunGuardedUiAction(
                "切换地图版本",
                () => HandleVariantSelection(_mapVariantCombo.SelectedIndex));

        _pathPlannerSegment.SelectionChanged += (_, index) =>
            RunGuardedUiAction(
                "切换路径规划算法",
                () => ApplyPathPlannerSelection(index));
    }

    /// <summary>监控页只有画布持有焦点时，窗体才转发控制键。</summary>
    private void ForwardKeyDownToCanvas(object? sender, KeyEventArgs e)
    {
        _lastForwardedKeyDownWasProcessKey = e.KeyCode == Keys.ProcessKey;

        if (!ShouldForwardKeyToCanvas())
        {
            return;
        }

        _canvas.ForwardKeyDownFromHost(e);
        if (e.Handled)
        {
            e.SuppressKeyPress = true;
        }
    }

    /// <summary>
    /// 某些输入注入路径只把字符送到 <see cref="KeyPress"/>，KeyDown 只暴露
    /// <see cref="Keys.ProcessKey"/>。此时用字符补一条“按下并松开”的短动作。
    /// 真实键盘正常产生具名 KeyCode 时不会走这里，避免一次按键触发两遍。
    /// </summary>
    private void ForwardKeyPressToCanvas(object? sender, KeyPressEventArgs e)
    {
        bool shouldForward = _lastForwardedKeyDownWasProcessKey;
        _lastForwardedKeyDownWasProcessKey = false;

        if (!shouldForward || !ShouldForwardKeyToCanvas())
        {
            return;
        }

        if (_canvas.ForwardCharacterFromHost(e.KeyChar))
        {
            e.Handled = true;
        }
    }

    /// <summary>抬手必须与按下经过同一路由，否则按住集合会残留。</summary>
    private void ForwardKeyUpToCanvas(object? sender, KeyEventArgs e)
    {
        if (!ShouldForwardKeyToCanvas())
        {
            return;
        }

        _canvas.ForwardKeyUpFromHost(e);
        if (e.Handled)
        {
            e.SuppressKeyPress = true;
        }
    }

    /// <summary>
    /// 监控页的可编辑参数控件占用键盘时不得转发；其余区域以地图控制为准。
    /// 自定义 Skia 控件不一定能成为 UIA 的 focused element，不能再要求引用相等。
    /// </summary>
    private bool ShouldForwardKeyToCanvas()
    {
        if (_activeView != ViewMonitor)
        {
            return false;
        }

        return ActiveControl is not TextBoxBase
            and not NumericUpDown
            and not UiSlider
            and not UiButton
            and not SegmentedControl
            and not CollapseButton;
    }

    // ---------------------------------------------------------------- 视图切换

    private void SwitchView(int index)
    {
        if (index < 0 || index > ViewSettings)
        {
            return;
        }

        if (_mapImportRequired && index != ViewSettings)
        {
            index = ViewSettings;
        }

        _activeView = index;

        bool monitor = index == ViewMonitor;
        _mapArea.Visible = monitor;
        UpdateSidePanelVisibility();
        _eventCard.Visible = monitor;

        _taskView.Visible = index == ViewTasks;
        _statsView.Visible = index == ViewStats;
        _wesView.Visible = index == ViewWes;
        _settingsView.Visible = index == ViewSettings;

        // 地图缩放与网格坐标只对监控页有意义。其他页面继续显示会让用户误以为
        // 当前仍有可操作的画布，状态栏改成了各自页面的操作说明。
        _zoomLabel.Visible = monitor;
        _cursorLabel.Visible = monitor;
        UpdateHintText();

        _rail.Select(index);

        if (monitor)
        {
            // 切回监控页时画布可能因隐藏而丢失焦点，W/A/D 会失效。
            _canvas.Focus();
        }

        if (index == ViewStats)
        {
            RefreshStats(_host.Snapshot);
        }

        if (index == ViewTasks)
        {
            SortingRuntimeSnapshot snapshot = _host.Snapshot;
            RefreshTaskTable(snapshot);
            RefreshThroughputBar(snapshot);
        }
    }

    private void UpdateSidePanelVisibility()
    {
        _sidePanelCard.Visible =
            _activeView == ViewMonitor &&
            _sidePanelExpanded;
        _sidePanelToggleButton.Text = _sidePanelExpanded
            ? "隐藏态势"
            : "显示态势";
        _sidePanelToggleButton.AccessibleName = _sidePanelExpanded
            ? "隐藏业务态势侧栏"
            : "显示业务态势侧栏";
        PerformLayout();
    }

    private void ToggleRun()
    {
        switch (_runControl.State)
        {
            case SimulationRunState.Stopped:
                StartSimulationRun();
                break;

            case SimulationRunState.Running:
                PauseSimulationRun();
                break;

            case SimulationRunState.Paused:
                ResumeSimulationRun();
                break;

            case SimulationRunState.Faulted:
                ResetFaultedSimulation();
                break;
        }

        _canvas.Focus();
    }

    /// <summary>从 Stopped 开始运行；若刚从一次已结束运行停止，则先重建场景。</summary>
    private bool StartSimulationRun(
        bool? autoIssueOverride = null,
        SimulationFaultReplayExecution? replayExecution = null)
    {
        if (_mapImportRequired)
        {
            SwitchView(ViewSettings);
            return false;
        }

        if (!_runControl.IsStopped)
        {
            return false;
        }

        IReadOnlyList<string> conflicts =
            StationGeometryValidator.FindConflicts(
                _host.Map,
                _host.Stations);
        if (conflicts.Count > 0)
        {
            _eventLog.Append(
                "警示",
                $"开始仿真被拒绝 · 地图仍有 {conflicts.Count} 项站点冲突 · " +
                conflicts[0]);
            MessageBox.Show(
                this,
                $"当前地图仍有 {conflicts.Count} 项站点服务格/队列冲突：" +
                $"\n\n{conflicts[0]}\n\n" +
                "请在地图右键菜单中取消或移走相关站点后再开始。",
                "暂不能开始仿真",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            return false;
        }

        if (_mapCellSelectionMode || _mapSelectedCells.Count > 0)
        {
            ClearMapCellSelection();
        }
        _postResetNotice = null;
        if (_runControl.RequiresNewScene)
        {
            if (replayExecution is not null)
            {
                _eventLog.Append(
                    "警示",
                    "故障重放候选场景仍要求重建，已拒绝从非候选现场开始重放。");
                return false;
            }

            try
            {
                ResetScenarioForNewRun(_host.Venue, _currentMapPath);
            }
            catch (Exception ex)
            {
                ReportSceneTransitionFailure("新运行场景重建失败", ex);
                return false;
            }
        }

        if (!_runControl.TryStartNewRun())
        {
            return false;
        }

        _faultReplayExecution = replayExecution;
        if (replayExecution is null)
        {
            _faultReplaySourceEvidence = null;
            _faultReplayCandidateDocument = null;
            _lastSavedReplayAuditReference = null;
        }

        bool autoIssueEnabled =
            autoIssueOverride ?? _autoIssueCheck.Checked;
        _host.Post(new ConfigureAutoIssueCommand(autoIssueEnabled));
        UpdateRunControlState();
        RefreshEverything(_host.Snapshot);

        if (replayExecution is { } replay)
        {
            _eventLog.Append(
                "系统",
                $"故障重放开始 · 目标 {replay.ExpectedCode}" +
                $" · tick {replay.StartTick}..{replay.DeadlineTick}");
        }
        else
        {
            _eventLog.Append(
                "系统",
                autoIssueEnabled
                    ? "仿真开始 · 自动分拣演示"
                    : "仿真开始 · 手动控制演示");
        }

#if DEBUG
        if (_testUiBlockOnStartMs is { } blockMilliseconds
            && blockMilliseconds > 0)
        {
            Thread.Sleep(blockMilliseconds);
        }
#endif
        return true;
    }

    private void StartFaultReplayExecution(
        SimulationFaultEvidenceDocument sourceEvidence,
        TaskRepositoryDocument candidate,
        long maximumAdditionalTicks)
    {
        ArgumentNullException.ThrowIfNull(sourceEvidence);
        ArgumentNullException.ThrowIfNull(candidate);
        string faultSource = sourceEvidence.Source;
        string expectedCode = sourceEvidence.Code;
        if (!SimulationFaultReplayExecution.IsReplayableSource(faultSource))
        {
            _eventLog.Append(
                "警示",
                $"故障来源 {faultSource} 没有可重放命令序列，候选场景保持暂停。");
            return;
        }

        if (!_runControl.IsStopped)
        {
            _eventLog.Append(
                "警示",
                "故障重放只能在恢复后的 Stopped 候选场景上启动。");
            return;
        }

        SimulationFaultReplayExecution replay;
        try
        {
            replay = SimulationFaultReplayExecution.Start(
                faultSource,
                expectedCode,
                _host.Snapshot.Fleet.TickCount,
                maximumAdditionalTicks);
        }
        catch (Exception ex) when (
            ex is ArgumentException or InvalidOperationException)
        {
            _eventLog.Append(
                "警示",
                $"故障重放无法启动 · {ex.Message}");
            return;
        }

        bool started = StartSimulationRun(
            autoIssueOverride: false,
            replayExecution: replay);
        if (started)
        {
            _faultReplaySourceEvidence = sourceEvidence;
            _faultReplayCandidateDocument = candidate;
        }
    }

    /// <summary>临时冻结本次运行，保留任务、路径、位姿与指标；继续后回到同一现场。</summary>
    private void PauseSimulationRun()
    {
        ClearManualInputState(ActiveRobotId);
        if (!_runControl.TryPause())
        {
            return;
        }

        _host.Post(new ConfigureAutoIssueCommand(false));
        UpdateRunControlState();
        RefreshEverything(_host.Snapshot);
        _eventLog.Append("系统", "仿真已暂停 · 当前快照保留，可继续");
    }

    /// <summary>从暂停恢复同一次运行，不重建场景，也不重新装载任务。</summary>
    private void ResumeSimulationRun()
    {
        if (!_runControl.TryResume())
        {
            return;
        }

        bool autoIssueEnabled =
            _faultReplayExecution is { IsTerminal: false }
            ? false
            : _autoIssueCheck.Checked;
        _host.Post(new ConfigureAutoIssueCommand(autoIssueEnabled));
        UpdateRunControlState();
        RefreshEverything(_host.Snapshot);
        _eventLog.Append("系统", "仿真已继续");
    }

    /// <summary>在暂停点单步推进恰好一个固定 tick，完成后仍停在暂停态。</summary>
    private void StepSimulationRun()
    {
        if (_mapImportRequired)
        {
            SwitchView(ViewSettings);
            return;
        }

        if (!_runControl.TryStep())
        {
            _eventLog.Append(
                "警示",
                $"单步被拒绝 · {_runControl.LastRejectionReason ?? "当前状态不支持单步"}");
            return;
        }

        UpdateRunControlState();
        _eventLog.Append("系统", "单步 · 推进一个固定 tick");
        _canvas.Focus();
    }

    /// <summary>人工确认故障后重建场景；不允许从 Faulted 直接恢复推进。</summary>
    private void ResetFaultedSimulation()
    {
        if (!_host.ResetFromFault())
        {
            return;
        }

        _lastFaultEvidence = _host.FaultEvidence is { } currentEvidence
            ? AttachReplayAuditReference(currentEvidence)
            : null;
        _reportedHostFault = null;
        _reportedInvariantViolation = null;
        string resetNotice = _lastFaultEvidence is { } evidence
            ? $"故障已人工复位 · {evidence.Code} · tick {evidence.TickCount}" +
              $" · 机器人 {FormatRobotIds(evidence.RobotIds)}" +
              $" · 迁移 #{evidence.FaultTransitionSequence}" +
              $"→#{evidence.ResetTransitionSequence} · 场景已重建 · 尚未开始运行"
            : "故障已人工复位 · 场景已重建 · 尚未开始运行";
        try
        {
            ResetScenarioForNewRun(_host.Venue, _currentMapPath);
        }
        catch (Exception ex)
        {
            ReportSceneTransitionFailure("故障复位场景重建失败", ex);
            return;
        }

        _postResetNotice = resetNotice;
        _eventLog.Append("系统", resetNotice);
        UpdateRunControlState();
        _canvas.Focus();
    }

    /// <summary>结束本次运行，保留最终快照供查看；下一次开始会重建场景。</summary>
    private async Task StopSimulationRunAsync()
    {
        SortingScenarioHost host = _host;
        long sceneGeneration = _sceneGeneration;
        RequestAutomaticTaskFlowArchive();
        ClearManualInputState(ActiveRobotId);
        try
        {
            // 与手动制动命令按 FIFO 执行，确保进入 Stopping 前没有遗留动作。
            await host.Submit(
                new ConfigureAutoIssueCommand(false)).Task;
        }
        catch (Exception ex)
        {
            if (!IsCurrentScene(sceneGeneration)
                || !ReferenceEquals(host, _host))
            {
                return;
            }

            _eventLog.Append(
                "故障",
                $"停止前关闭自动派单失败 · {ex.Message}");
        }

        if (!IsCurrentScene(sceneGeneration)
            || !ReferenceEquals(host, _host))
        {
            return;
        }

        if (!host.RequestStop())
        {
            return;
        }

        UpdateRunControlState();

        // 停止不调用 Fleet.StopAll：那会改写最终目标与路径，反而破坏刚刚结束的运行现场。
        RefreshEverything(_host.Snapshot);
        _eventLog.Append("系统", "停止请求已提交 · 当前拍结束后停止并保留最终快照");
        _canvas.Focus();
    }

    /// <summary>
    /// 为 WinForms 事件入口观察异步任务的最终异常，避免异常越过窗口事件边界。
    /// </summary>
    private void RunGuardedUiAction(
        string operation,
        Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            if (IsDisposed)
            {
                return;
            }

            try
            {
                _eventLog.Append(
                    "故障",
                    $"{operation}失败 · {ex.GetType().Name}: {ex.Message}");
            }
            catch (Exception loggingFailure)
            {
                System.Diagnostics.Debug.WriteLine(
                    $"{operation}失败，事件记录亦失败：" +
                    $"{ex.GetType().Name}: {ex.Message} | " +
                    $"{loggingFailure.GetType().Name}: {loggingFailure.Message}");
            }
        }
    }

    private void RunGuardedUiOperation(
        string operation,
        Func<Task> action)
    {
        _ = RunGuardedUiOperationAsync(operation, action);
    }

    private async Task RunGuardedUiOperationAsync(
        string operation,
        Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            if (IsDisposed)
            {
                return;
            }

            try
            {
                _eventLog.Append(
                    "故障",
                    $"{operation}失败 · {ex.GetType().Name}: {ex.Message}");
            }
            catch (Exception loggingFailure)
            {
                System.Diagnostics.Debug.WriteLine(
                    $"{operation}失败，事件记录亦失败：" +
                    $"{ex.GetType().Name}: {ex.Message} | " +
                    $"{loggingFailure.GetType().Name}: {loggingFailure.Message}");
            }
        }
    }

    /// <summary>
    /// 急停：先冻结推进，再在场景所有者线程停止全部车辆并清除目标/路径。
    /// </summary>
    /// <remarks>
    /// 急停与普通“停止”语义不同。普通停止会保留最终任务与路径现场供诊断；
    /// 急停则保留车辆位姿，但立即丢弃运动意图，并让运行停在可继续观察的暂停态。
    /// </remarks>
    private void EmergencyStopSimulation() =>
        RunGuardedUiOperation("急停", EmergencyStopSimulationAsync);

    private async Task EmergencyStopSimulationAsync()
    {
        if (_emergencyStopInFlight ||
            _runControl.State is not (
                SimulationRunState.Running or
                SimulationRunState.Paused))
        {
            return;
        }

        long sceneGeneration = _sceneGeneration;
        _emergencyStopInFlight = true;
        try
        {
            if (_runControl.State == SimulationRunState.Running &&
                !_runControl.TryPause())
            {
                UpdateRunControlState();
                return;
            }

            ClearManualInputState(ActiveRobotId);
            UpdateRunControlState();

            var ticket = _host.Submit(
                new EmergencyStopAllCommand());
            await ticket.Task;

            if (IsDisposed || sceneGeneration != _sceneGeneration)
            {
                return;
            }

            RefreshEverything(_host.Snapshot);
            _eventLog.Append(
                "警示",
                $"急停完成 · 全部车辆已停止并清除目标 · 命令 {ticket.CommandId}");
        }
        catch (Exception ex)
        {
            if (!IsDisposed && sceneGeneration == _sceneGeneration)
            {
                _eventLog.Append("故障", $"急停失败 · {ex.Message}");
            }
        }
        finally
        {
            _emergencyStopInFlight = false;
            if (!IsDisposed)
            {
                UpdateRunControlState();
                _canvas.Focus();
            }
        }
    }

    /// <summary>对当前选中车辆执行单车急停，或解除它的急停锁定。</summary>
    private async Task ToggleSelectedRobotEmergencyAsync()
    {
        string? robotId = ActiveRobotId;
        if (robotId is null ||
            _singleRobotEmergencyInFlight ||
            _runControl.State is not (
                SimulationRunState.Running or
                SimulationRunState.Paused))
        {
            return;
        }

        long sceneGeneration = _sceneGeneration;
        bool stop = !_singleRobotEmergencyStops.Contains(robotId);
        _singleRobotEmergencyInFlight = true;
        UpdateRunControlState();
        try
        {
            var ticket = _host.Submit(
                new SetRobotEmergencyStoppedCommand(robotId, stop));
            SortingCommandResult result = await ticket.Task;
            if (IsDisposed || sceneGeneration != _sceneGeneration)
            {
                return;
            }

            if (!result.IsAccepted)
            {
                _eventLog.Append(
                    "警示",
                    result.Reason ?? $"{robotId} 单车急停请求被拒绝。");
                return;
            }

            if (stop)
            {
                _singleRobotEmergencyStops.Add(robotId);
                _eventLog.Append(
                    "警示",
                    $"{robotId} 单车急停 · 已停止并锁定，其他车辆继续运行");
            }
            else
            {
                _singleRobotEmergencyStops.Remove(robotId);
                _eventLog.Append("系统", $"{robotId} 已解除单车急停锁定");
            }

            RefreshEverything(_host.Snapshot);
        }
        finally
        {
            _singleRobotEmergencyInFlight = false;
            if (!IsDisposed)
            {
                UpdateRunControlState();
                _canvas.Focus();
            }
        }
    }

    private void UpdateSingleRobotEmergencyButton()
    {
        string? robotId = ActiveRobotId;
        bool emergencyStopped =
            robotId is not null &&
            _singleRobotEmergencyStops.Contains(robotId);
        _singleRobotEmergencyButton.Text = robotId is null
            ? "急停选中车"
            : emergencyStopped
                ? $"恢复 {robotId}"
                : $"急停 {robotId}";
        _singleRobotEmergencyButton.Variant = emergencyStopped
            ? UiButtonVariant.Positive
            : UiButtonVariant.Danger;
        _singleRobotEmergencyButton.Enabled =
            robotId is not null &&
            !_singleRobotEmergencyInFlight &&
            _runControl.State is
                SimulationRunState.Running or
                SimulationRunState.Paused;
        _singleRobotEmergencyButton.AccessibleName = robotId is null
            ? "急停当前选中车辆"
            : emergencyStopped
                ? $"解除机器人 {robotId} 的急停锁定"
                : $"急停机器人 {robotId}";
    }

    /// <summary>仅清空运行记录视图，不修改任务、指标或仿真状态。</summary>
    private void ClearEventScreen()
    {
        if (_runControl.State == SimulationRunState.Faulted)
        {
            return;
        }

        _eventLog.ClearEntries();
        _canvas.Focus();
    }

    private void UpdateRunControlState()
    {
        switch (_runControl.State)
        {
            case SimulationRunState.Stopped:
                SetButtonText(_runButton, "开始仿真", 84);
                _runButton.Variant = UiButtonVariant.Primary;
                break;

            case SimulationRunState.Running:
                SetButtonText(
                    _runButton,
                    _faultReplayExecution is { IsTerminal: false }
                        ? "暂停重放"
                        : "暂停仿真",
                    84);
                _runButton.Variant = UiButtonVariant.Secondary;
                break;

            case SimulationRunState.Paused:
                SetButtonText(
                    _runButton,
                    _faultReplayExecution is { IsTerminal: false }
                        ? "继续重放"
                        : "继续仿真",
                    84);
                _runButton.Variant = UiButtonVariant.Primary;
                break;

            case SimulationRunState.Stepping:
                SetButtonText(_runButton, "单步中", 84);
                _runButton.Variant = UiButtonVariant.Secondary;
                break;

            case SimulationRunState.Stopping:
                SetButtonText(_runButton, "停止中", 84);
                _runButton.Variant = UiButtonVariant.Secondary;
                break;

            case SimulationRunState.Faulted:
                SetButtonText(_runButton, "复位并重建", 112);
                _runButton.Variant = UiButtonVariant.Danger;
                break;
        }

        bool stableOperational = _runControl.State is
            SimulationRunState.Running or SimulationRunState.Paused;
        bool canRequestStop = _runControl.State is
            SimulationRunState.Running or
            SimulationRunState.Paused or
            SimulationRunState.Stepping;
        _runButton.Enabled = !_mapImportRequired
            && (_runControl.State is
                SimulationRunState.Stopped or
                SimulationRunState.Running or
                SimulationRunState.Paused or
                SimulationRunState.Faulted)
            && !_taskRepositoryIoInFlight;
        _stepButton.Enabled =
            !_mapImportRequired
            && _runControl.State == SimulationRunState.Paused
            && !_taskRepositoryIoInFlight;
        _stopButton.Enabled =
            !_mapImportRequired
            && canRequestStop
            && !_taskRepositoryIoInFlight;
        _clearScreenButton.Visible =
            _runControl.State != SimulationRunState.Faulted;
        _emergencyStopButton.Enabled =
            stableOperational && !_emergencyStopInFlight;
        UpdateSingleRobotEmergencyButton();
        _exportFaultButton.Enabled =
            (_host.FaultEvidence is not null ||
             _lastFaultEvidence is not null)
            && !_faultReplayAuditSaveInFlight;
        _overflowArchiveFaultItem.Enabled =
            _exportFaultButton.Enabled && !_faultArchiveInFlight;
        _inspectFaultButton.Enabled = !_faultInspectionBusy;
        _overflowFaultHistoryItem.Enabled =
            !_faultHistoryBrowseInFlight;
        _overflowFaultReplayAuditItem.Enabled =
            !_faultReplayAuditHistoryInFlight;
        _overflowExportTaskRepositoryItem.Enabled =
            !_taskRepositoryIoInFlight;
        _overflowRestoreTaskRepositoryItem.Enabled =
            CanRestoreTaskRepository();
        _createTaskButton.Enabled =
            stableOperational && !_taskCreateInFlight;
        _exportTaskFlowButton.Enabled = !_taskFlowExportInFlight;
        _taskHistoryButton.Enabled = !_taskHistoryBrowseInFlight;
        _pathPlannerSegment.Enabled = _runControl.IsStopped;
        UpdatePathPlannerDisplay(_host.Snapshot.PathPlannerId);
        UpdateCancelTaskState();
        UpdateFaultBanner();
        LayoutTopBar();
        UpdateHintText();
    }

    private void UpdateFaultBanner()
    {
        if (_runControl.State != SimulationRunState.Faulted)
        {
            _faultBannerLabel.Text = string.Empty;
            return;
        }

        string reason =
            _host.InvariantViolation?.Code ??
            (_host.Fault is { } fault
                ? FormatExceptionChain(fault)
                : null) ??
            "UNKNOWN";
        SimulationFaultEvidence? evidence = _host.FaultEvidence;
        string details = evidence is null
            ? "点击右侧“复位并重建”重新装载场景"
            : $"tick {evidence.TickCount} · 机器人 " +
              $"{FormatRobotIds(evidence.RobotIds)} · " +
              "点击右侧“复位并重建”重新装载场景";
        _faultBannerLabel.Text =
            $"仿真故障 · {reason} · {details}";
        _faultBannerLabel.AccessibleDescription =
            _faultBannerLabel.Text;
    }

    private void CancelAllDestinations(ManualCancelSource source) =>
        RunGuardedUiOperation(
            "取消全部目的地",
            () => CancelAllDestinationsAsync(source));

    private async Task CancelAllDestinationsAsync(ManualCancelSource source)
    {
        if (_runControl.IsStopped || _cancelAllDestinationsInFlight)
        {
            return;
        }

        long sceneGeneration = _sceneGeneration;
        CancelManualDestinationsCommand command =
            ManualControlCommandAdapter.CreateCancel(source);
        ClearManualInputState(ActiveRobotId);
        ManualTakeoverDecision takeover = default;
        SimulationCommandTicket<StopForManualTakeoverCommandResult>
            ticket = default;
        _cancelAllDestinationsInFlight = true;
        try
        {
            ticket = _host.Submit(
                new StopForManualTakeoverCommand(command));
            StopForManualTakeoverCommandResult result =
                await ticket.Task;
            if (IsDisposed || sceneGeneration != _sceneGeneration)
            {
                return;
            }

            takeover = result.Takeover;
            if (!result.Accepted)
            {
                ReportManualTakeoverDenied("取消全部目的地", takeover);
                _canvas.Focus();
                return;
            }

            _canvas.UpdatePathOverlay(null, null);
            _eventLog.Append(
                "系统",
                $"已取消全部目的地（{DescribeCancelSource(command.Source)}）");
            _canvas.Focus();
        }
        catch (Exception ex)
        {
            if (IsDisposed || sceneGeneration != _sceneGeneration)
            {
                return;
            }

            _eventLog.Append("故障", $"取消目的地命令 {ticket.CommandId} 失败 · {ex.Message}");
        }
        finally
        {
            _cancelAllDestinationsInFlight = false;
        }
    }

    private static string DescribeCancelSource(ManualCancelSource source) => source switch
    {
        ManualCancelSource.Escape => "Esc",
        ManualCancelSource.RightClick => "右键",
        _ => source.ToString(),
    };

    // ---------------------------------------------------------------- 手工操作

    private void CreateTask() =>
        RunGuardedUiOperation("派发任务", CreateTaskAsync);

    private async Task CreateTaskAsync()
    {
        if (_taskCreateInFlight)
        {
            return;
        }

        if (!RequireActiveRunForBusinessCommand("派发任务"))
        {
            return;
        }

        long sceneGeneration = _sceneGeneration;
        _taskCreateInFlight = true;
        try
        {
            UpdateRunControlState();
            SimulationCommandTicket<ManualTaskCommandResult> ticket =
                _host.Submit(new IssueManualTaskCommand());
            ManualTaskCommandResult commandResult = await ticket.Task;
            SortingCommandResult result = commandResult.Result;
            string? taskId = commandResult.TaskId;
            if (IsDisposed || sceneGeneration != _sceneGeneration)
            {
                return;
            }

            if (result.IsAccepted)
            {
                _eventLog.Append("任务", $"{taskId} 创建 · 等待派车");
            }
            else
            {
                _eventLog.Append("警示", $"创建任务被拒绝 · {result.Reason}");
            }

            RefreshEverything(_host.Snapshot);
            if (_activeView == ViewTasks && !IsDisposed)
            {
                _taskTable.Focus();
            }
            else if (!IsDisposed)
            {
                _canvas.Focus();
            }
        }
        catch (Exception ex)
        {
            if (IsDisposed || sceneGeneration != _sceneGeneration)
            {
                return;
            }

            _eventLog.Append(
                "故障",
                $"派发任务命令失败 · {ex.Message}");
        }
        finally
        {
            _taskCreateInFlight = false;
            if (!IsDisposed)
            {
                UpdateRunControlState();
            }
        }
    }

    private void CancelSelectedTask() =>
        RunGuardedUiOperation("取消任务", CancelSelectedTaskAsync);

    private async Task CancelSelectedTaskAsync()
    {
        if (_taskCancelInFlight)
        {
            return;
        }

        if (!RequireActiveRunForBusinessCommand("取消任务"))
        {
            return;
        }

        long sceneGeneration = _sceneGeneration;
        string? taskId = _selectedTaskId;

        if (taskId is null)
        {
            _eventLog.Append("警示", "未选中任务 · 先在任务页点击一行");
            return;
        }

        _taskCancelInFlight = true;
        try
        {
            UpdateCancelTaskState();
            SimulationCommandTicket<SortingCommandResult> ticket =
                _host.Submit(new CancelTaskCommand(taskId));
            SortingCommandResult result = await ticket.Task;
            if (IsDisposed || sceneGeneration != _sceneGeneration)
            {
                return;
            }

            _eventLog.Append(
                result.IsAccepted ? "任务" : "警示",
                result.IsAccepted
                    ? $"{taskId} 已取消 · 车辆释放"
                    : $"{taskId} 无法取消 · {result.Reason}");
            RefreshEverything(_host.Snapshot);
            if (_activeView == ViewTasks && !IsDisposed)
            {
                _taskTable.Focus();
            }
        }
        catch (Exception ex)
        {
            if (IsDisposed || sceneGeneration != _sceneGeneration)
            {
                return;
            }

            _eventLog.Append(
                "故障",
                $"取消任务命令失败 · {ex.Message}");
        }
        finally
        {
            _taskCancelInFlight = false;
            if (!IsDisposed)
            {
                UpdateCancelTaskState();
            }
        }
    }

    private async Task ExportTaskFlowAsync()
    {
        if (_taskFlowExportInFlight || IsDisposed)
        {
            return;
        }

        using var dialog = new FolderBrowserDialog
        {
            Description = "选择任务流历史归档目录",
            UseDescriptionForTitle = true,
            ShowNewFolderButton = true,
        };
        if (_lastTaskFlowHistoryDirectory is { } lastDirectory
            && Directory.Exists(lastDirectory))
        {
            dialog.SelectedPath = lastDirectory;
        }

        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        long sceneGeneration = _sceneGeneration;
        _taskFlowExportInFlight = true;
        UpdateRunControlState();
        try
        {
            TaskFlowSnapshot snapshot =
                await _host.CaptureTaskFlowSnapshotAsync();
            if (!IsCurrentScene(sceneGeneration))
            {
                return;
            }

            TaskFlowHistoryEntry entry =
                await _taskFlowHistoryStore.SaveAsync(
                    dialog.SelectedPath,
                    snapshot);
            if (!IsCurrentScene(sceneGeneration))
            {
                return;
            }

            _lastTaskFlowHistoryDirectory = dialog.SelectedPath;
            _lastAutoArchivedTerminalTaskCount =
                CountTerminalTasks(snapshot.Tasks);
            _eventLog.Append(
                "导出",
                $"任务流快照已归档 · {entry.Path}" +
                $" · 版本 {snapshot.SnapshotVersion}" +
                $" · tick {snapshot.TickCount}" +
                $" · 任务 {snapshot.Tasks.Count}" +
                $" · 事件 {snapshot.TaskEvents.Count}");
        }
        catch (Exception ex)
        {
            if (!IsCurrentScene(sceneGeneration))
            {
                return;
            }

            _eventLog.Append("故障", $"任务流快照归档失败 · {ex.Message}");
        }
        finally
        {
            _taskFlowExportInFlight = false;
            if (!IsDisposed)
            {
                UpdateRunControlState();
            }
        }
    }

    private void ToggleAutomaticTaskFlowArchive()
    {
        if (_syncingAutoArchiveTaskFlowCheck)
        {
            return;
        }

        if (!_autoArchiveTaskFlowCheck.Checked)
        {
            _taskFlowAutoArchivePending = false;
            _eventLog.Append(
                "参数",
                "自动归档任务流已关闭");
            return;
        }

        string? directory = _lastTaskFlowHistoryDirectory;
        if (directory is null || !Directory.Exists(directory))
        {
            using var dialog = new FolderBrowserDialog
            {
                Description = "选择自动归档任务流的历史目录",
                UseDescriptionForTitle = true,
                ShowNewFolderButton = true,
            };
            if (dialog.ShowDialog(this) != DialogResult.OK)
            {
                SyncAutomaticTaskFlowArchiveCheck(isChecked: false);
                return;
            }

            directory = dialog.SelectedPath;
        }

        _lastTaskFlowHistoryDirectory = directory;
        _lastAutoArchivedTerminalTaskCount =
            CountTerminalTasks(_host.Snapshot.Tasks);
        _taskFlowAutoArchivePending = false;
        _eventLog.Append(
            "参数",
            $"自动归档任务流已开启 · {directory}");
    }

    private void SyncAutomaticTaskFlowArchiveCheck(bool isChecked)
    {
        _syncingAutoArchiveTaskFlowCheck = true;
        try
        {
            _autoArchiveTaskFlowCheck.Checked = isChecked;
        }
        finally
        {
            _syncingAutoArchiveTaskFlowCheck = false;
        }
    }

    private void MaybeScheduleAutomaticTaskFlowArchive(
        SortingRuntimeSnapshot runtimeSnapshot)
    {
        if (!_autoArchiveTaskFlowCheck.Checked
            || _lastTaskFlowHistoryDirectory is null)
        {
            return;
        }

        int terminalTaskCount =
            CountTerminalTasks(runtimeSnapshot.Tasks);
        if (terminalTaskCount > _lastAutoArchivedTerminalTaskCount)
        {
            RequestAutomaticTaskFlowArchive();
        }
    }

    private void RequestAutomaticTaskFlowArchive()
    {
        if (!_autoArchiveTaskFlowCheck.Checked
            || _lastTaskFlowHistoryDirectory is null)
        {
            return;
        }

        _taskFlowAutoArchivePending = true;
        if (!_taskFlowAutoArchiveInFlight)
        {
            _ = ArchiveAutomaticTaskFlowAsync();
        }
    }

    private async Task ArchiveAutomaticTaskFlowAsync()
    {
        _taskFlowAutoArchiveInFlight = true;
        try
        {
            while (_taskFlowAutoArchivePending
                   && _autoArchiveTaskFlowCheck.Checked
                   && !IsDisposed)
            {
                _taskFlowAutoArchivePending = false;
                string? directory = _lastTaskFlowHistoryDirectory;
                if (directory is null)
                {
                    break;
                }

                long sceneGeneration = _sceneGeneration;
                try
                {
                    TaskFlowSnapshot snapshot =
                        await _host.CaptureTaskFlowSnapshotAsync();
                    if (IsDisposed
                        || sceneGeneration != _sceneGeneration
                        || !_autoArchiveTaskFlowCheck.Checked)
                    {
                        break;
                    }

                    TaskFlowHistoryEntry entry =
                        await _taskFlowHistoryStore.SaveAsync(
                            directory,
                            snapshot);
                    if (IsDisposed
                        || sceneGeneration != _sceneGeneration)
                    {
                        break;
                    }

                    _lastAutoArchivedTerminalTaskCount =
                        CountTerminalTasks(snapshot.Tasks);
                    _eventLog.Append(
                        "导出",
                        $"自动归档任务流 · {entry.Path}" +
                        $" · 版本 {snapshot.SnapshotVersion}" +
                        $" · tick {snapshot.TickCount}");
                    _taskFlowAutoArchivePending =
                        CountTerminalTasks(_host.Snapshot.Tasks)
                        > _lastAutoArchivedTerminalTaskCount;
                }
                catch (Exception ex)
                {
                    if (!IsDisposed
                        && sceneGeneration == _sceneGeneration)
                    {
                        _taskFlowAutoArchivePending = false;
                        _lastAutoArchivedTerminalTaskCount =
                            CountTerminalTasks(_host.Snapshot.Tasks);
                        _eventLog.Append(
                            "故障",
                            $"自动归档任务流失败 · {ex.Message}");
                    }

                    break;
                }
            }
        }
        finally
        {
            _taskFlowAutoArchiveInFlight = false;
            if (!IsDisposed
                && _taskFlowAutoArchivePending
                && _autoArchiveTaskFlowCheck.Checked)
            {
                MaybeScheduleAutomaticTaskFlowArchive(_host.Snapshot);
            }
        }
    }

    private static int CountTerminalTasks(
        IReadOnlyList<SortingTaskSnapshot> tasks) =>
        tasks.Count(task => task.IsTerminal);

    private void ToggleAutomaticFaultEvidenceArchive()
    {
        if (_syncingAutoArchiveFaultEvidenceCheck)
        {
            return;
        }

        if (!_autoArchiveFaultEvidenceCheck.Checked)
        {
            _pendingAutoArchiveFaultEvidence = null;
            _eventLog.Append(
                "参数",
                "自动归档故障证据已关闭");
            return;
        }

        string? directory = _lastFaultEvidenceHistoryDirectory;
        if (directory is null || !Directory.Exists(directory))
        {
            using var dialog = new FolderBrowserDialog
            {
                Description = "选择自动归档故障证据的历史目录",
                UseDescriptionForTitle = true,
                ShowNewFolderButton = true,
            };
            if (dialog.ShowDialog(this) != DialogResult.OK)
            {
                SyncAutomaticFaultEvidenceArchiveCheck(isChecked: false);
                return;
            }

            directory = dialog.SelectedPath;
        }

        _lastFaultEvidenceHistoryDirectory = directory;
        _lastAutoArchivedFaultEvidence =
            _host.FaultEvidence ?? _lastFaultEvidence;
        _pendingAutoArchiveFaultEvidence = null;
        _eventLog.Append(
            "参数",
            $"后续故障自动归档已开启 · {directory}");
    }

    private void SyncAutomaticFaultEvidenceArchiveCheck(bool isChecked)
    {
        _syncingAutoArchiveFaultEvidenceCheck = true;
        try
        {
            _autoArchiveFaultEvidenceCheck.Checked = isChecked;
        }
        finally
        {
            _syncingAutoArchiveFaultEvidenceCheck = false;
        }
    }

    private void MaybeScheduleAutomaticFaultEvidenceArchive(
        SimulationFaultEvidence? evidence)
    {
        if (!_autoArchiveFaultEvidenceCheck.Checked
            || _lastFaultEvidenceHistoryDirectory is null
            || evidence is null
            || ReferenceEquals(evidence, _lastAutoArchivedFaultEvidence))
        {
            return;
        }

        _pendingAutoArchiveFaultEvidence = evidence;
        if (!_faultEvidenceAutoArchiveInFlight)
        {
            _ = ArchiveAutomaticFaultEvidenceAsync();
        }
    }

    private void MaybeScheduleFaultEvidenceArchive(
        SimulationFaultEvidence? evidence)
    {
        if (_faultReplayExecution is { IsTerminal: false })
        {
            return;
        }

        MaybeScheduleAutomaticFaultEvidenceArchive(evidence);
    }

    private async Task ArchiveAutomaticFaultEvidenceAsync()
    {
        _faultEvidenceAutoArchiveInFlight = true;
        try
        {
            while (_pendingAutoArchiveFaultEvidence is { } evidence
                   && _autoArchiveFaultEvidenceCheck.Checked
                   && !IsDisposed)
            {
                _pendingAutoArchiveFaultEvidence = null;
                string? directory =
                    _lastFaultEvidenceHistoryDirectory;
                if (directory is null)
                {
                    break;
                }

                long sceneGeneration = _sceneGeneration;
                try
                {
                    SimulationFaultEvidence enriched =
                        EnrichFaultEvidence(evidence);
                    SimulationFaultEvidenceHistoryEntry entry =
                        await _faultEvidenceHistoryStore.SaveAsync(
                            directory,
                            enriched);
                    _lastAutoArchivedFaultEvidence = evidence;
                    if (IsDisposed
                        || sceneGeneration != _sceneGeneration)
                    {
                        break;
                    }

                    _eventLog.Append(
                        "导出",
                        $"自动归档故障证据 · {entry.Path}" +
                        $" · {entry.Code}" +
                        $" · tick {entry.TickCount}");
                }
                catch (Exception ex)
                {
                    _lastAutoArchivedFaultEvidence = evidence;
                    if (!IsDisposed
                        && sceneGeneration == _sceneGeneration)
                    {
                        _eventLog.Append(
                            "故障",
                            $"自动归档故障证据失败 · {ex.Message}");
                    }

                    break;
                }
            }
        }
        finally
        {
            _faultEvidenceAutoArchiveInFlight = false;
            if (!IsDisposed
                && _autoArchiveFaultEvidenceCheck.Checked
                && _pendingAutoArchiveFaultEvidence is not null)
            {
                _ = ArchiveAutomaticFaultEvidenceAsync();
            }
        }
    }

    private async Task BrowseFaultEvidenceHistoryAsync()
    {
        if (_faultHistoryBrowseInFlight || IsDisposed)
        {
            return;
        }

        using var dialog = new FolderBrowserDialog
        {
            Description = "选择故障证据历史目录",
            UseDescriptionForTitle = true,
            ShowNewFolderButton = true,
        };
        if (_lastFaultEvidenceHistoryDirectory is { } lastDirectory
            && Directory.Exists(lastDirectory))
        {
            dialog.SelectedPath = lastDirectory;
        }

        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        long sceneGeneration = _sceneGeneration;
        _faultHistoryBrowseInFlight = true;
        UpdateRunControlState();
        try
        {
            SimulationFaultEvidenceHistoryPage historyPage =
                await _faultEvidenceHistoryStore.ListPageAsync(
                    dialog.SelectedPath,
                    offset: 0,
                    pageSize: 100);
            if (!IsCurrentScene(sceneGeneration))
            {
                return;
            }

            if (historyPage.Entries.Count == 0)
            {
                _eventLog.Append(
                    "警示",
                    $"故障证据历史目录中没有记录 · {dialog.SelectedPath}");
                return;
            }

            _lastFaultEvidenceHistoryDirectory = dialog.SelectedPath;
            using var historyDialog = new FaultEvidenceHistoryDialog(
                dialog.SelectedPath,
                historyPage,
                _faultEvidenceHistoryStore,
                _host.CreateFaultReplayContextAsync,
                () => _runControl.IsStopped
                    && !_taskRepositoryIoInFlight);
            historyDialog.ShowDialog(this);
            if (IsCurrentScene(sceneGeneration))
            {
                _eventLog.Append(
                    "历史",
                    $"已查看故障证据历史 · 本页 {historyPage.Entries.Count} 条 · " +
                    dialog.SelectedPath);
            }

            if (historyDialog.RequestedReplayAuditId is { } auditId
                && IsCurrentScene(sceneGeneration))
            {
                await ShowFaultReplayAuditByIdAsync(
                    auditId,
                    sceneGeneration);
            }
            else if (historyDialog.RequestedReplayDocument is { } replayDocument
                && historyDialog.RequestedReplaySource is { } replaySource
                && historyDialog.RequestedReplayEvidence is { } sourceEvidence
                && IsCurrentScene(sceneGeneration))
            {
                await RestoreFaultReplayCandidateAsync(
                    replayDocument,
                    replaySource,
                    sceneGeneration,
                    sourceEvidence,
                    historyDialog.RequestedReplayToFault,
                    historyDialog.RequestedReplayMaximumAdditionalTicks);
            }
        }
        finally
        {
            _faultHistoryBrowseInFlight = false;
            if (!IsDisposed)
            {
                UpdateRunControlState();
            }
        }
    }

    private bool CanRestoreTaskRepository() =>
        !_taskRepositoryIoInFlight
        && _runControl.IsStopped
        && !_emergencyStopInFlight
        && !_singleRobotEmergencyInFlight
        && !_motionConfigInFlight;

    private async Task BrowseFaultReplayAuditHistoryAsync()
    {
        if (_faultReplayAuditHistoryInFlight || IsDisposed)
        {
            return;
        }

        long sceneGeneration = _sceneGeneration;
        _faultReplayAuditHistoryInFlight = true;
        UpdateRunControlState();
        try
        {
            string directory = GetFaultReplayAuditDirectory();
            SimulationFaultReplayAuditHistoryPage page =
                await _faultReplayAuditStore.ListPageAsync(
                    directory,
                    offset: 0,
                    pageSize: 100);
            if (!IsCurrentScene(sceneGeneration))
            {
                return;
            }

            if (page.Entries.Count == 0)
            {
                _eventLog.Append(
                    "警示",
                    $"故障重放审计目录中没有记录 · {directory}");
                return;
            }

            using var dialog = new FaultReplayAuditHistoryDialog(
                directory,
                page,
                _faultReplayAuditStore);
            dialog.ShowDialog(this);
            if (IsCurrentScene(sceneGeneration))
            {
                _eventLog.Append(
                    "历史",
                    $"已查看故障重放审计 · 本页 {page.Entries.Count} 条 · " +
                    directory);
            }
        }
        catch (Exception ex)
        {
            if (IsCurrentScene(sceneGeneration))
            {
                _eventLog.Append(
                    "故障",
                    "故障重放审计历史读取失败 · " +
                    FormatExceptionChain(ex));
            }
        }
        finally
        {
            _faultReplayAuditHistoryInFlight = false;
            if (!IsDisposed)
            {
                UpdateRunControlState();
            }
        }
    }

    private async Task ShowFaultReplayAuditByIdAsync(
        string auditId,
        long sceneGeneration)
    {
        if (IsDisposed || !IsCurrentScene(sceneGeneration))
        {
            return;
        }

        try
        {
            SimulationFaultReplayAudit audit =
                await _faultReplayAuditStore.ReadByAuditIdAsync(
                    GetFaultReplayAuditDirectory(),
                    auditId);
            if (!IsCurrentScene(sceneGeneration))
            {
                return;
            }

            string detail =
                SimulationFaultReplayAuditInspectionFormatter.Format(audit);
            _eventLog.Append(
                "审计",
                $"已打开关联故障重放审计 · {audit.AuditId} · {audit.Status}");
            using var dialog =
                new FaultReplayAuditInspectionDialog(detail);
            dialog.ShowDialog(this);
        }
        catch (Exception ex)
        {
            if (!IsCurrentScene(sceneGeneration))
            {
                return;
            }

            string detail =
                $"打开关联重放审计失败 · " + FormatExceptionChain(ex);
            _eventLog.Append("故障", detail);
            MessageBox.Show(
                this,
                detail,
                "关联重放审计",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
        }
    }

    private async Task ExportTaskRepositoryAsync()
    {
        if (_taskRepositoryIoInFlight || IsDisposed)
        {
            return;
        }

        using var dialog = new SaveFileDialog
        {
            Title = "导出任务仓库",
            Filter = "任务仓库 (*.json)|*.json",
            DefaultExt = "json",
            AddExtension = true,
            FileName =
                $"task-repository-{DateTime.Now:yyyyMMdd-HHmmss}.json",
        };
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        long sceneGeneration = _sceneGeneration;
        _taskRepositoryIoInFlight = true;
        UpdateRunControlState();
        try
        {
            TaskRepositoryDocument document =
                await _host.CaptureTaskRepositoryDocumentAsync();
            if (!IsCurrentScene(sceneGeneration))
            {
                return;
            }

            await _taskRepositoryStore.SaveAsync(
                dialog.FileName,
                document);
            if (!IsCurrentScene(sceneGeneration))
            {
                return;
            }

            _eventLog.Append(
                "导出",
                $"任务仓库已保存 · {dialog.FileName}" +
                $" · 版本 {document.SnapshotVersion}" +
                $" · 任务 {document.State.Tasks.Count}" +
                    $" · {(document.ExecutionCheckpoint is null ? "执行现场仅可重新规划" : "含交通、EXEC 与机器人物理检查点")}");
            if (document.ExecutionCheckpoint is null
                && document.ExecutionCheckpointError is { } executionError)
            {
                _eventLog.Append(
                    "警示",
                    $"执行现场未归档 · {executionError}");
            }
        }
        catch (Exception ex)
        {
            if (IsCurrentScene(sceneGeneration))
            {
                _eventLog.Append(
                    "故障",
                    $"任务仓库导出失败 · {ex.Message}");
            }
        }
        finally
        {
            _taskRepositoryIoInFlight = false;
            if (!IsDisposed)
            {
                UpdateRunControlState();
            }
        }
    }

    private async Task RestoreTaskRepositoryAsync()
    {
        if (IsDisposed || !CanRestoreTaskRepository())
        {
            _eventLog.Append(
                "警示",
                "任务仓库只能在仿真停止时恢复；恢复会重建场景。");
            return;
        }

        using var dialog = new OpenFileDialog
        {
            Title = "恢复任务仓库",
            Filter = "任务仓库 (*.json)|*.json|所有文件 (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false,
        };
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        long sceneGeneration = _sceneGeneration;
        _taskRepositoryIoInFlight = true;
        UpdateRunControlState();
        try
        {
            TaskRepositoryDocument document =
                await _taskRepositoryStore.ReadAsync(
                    dialog.FileName);
            if (!IsCurrentScene(sceneGeneration))
            {
                return;
            }

            using (var preview = new TaskRepositoryInspectionDialog(
                       dialog.FileName,
                       TaskRepositoryInspectionFormatter.Format(
                           document)))
            {
                if (preview.ShowDialog(this) != DialogResult.OK)
                {
                    return;
                }
            }

            if (IsDisposed || !IsCurrentScene(sceneGeneration))
            {
                return;
            }

            (bool activated, string? reason) =
                await TryActivateTaskRepositoryDocumentAsync(
                    document,
                    sceneGeneration);
            if (!activated && reason is not null)
            {
                _eventLog.Append(
                    "警示",
                    $"任务仓库恢复被拒绝 · {reason}");
                MessageBox.Show(
                    this,
                    reason,
                    "任务仓库恢复",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
            }
            else if (activated)
            {
                int safelyStoppedManualTurns =
                    document.ExecutionCheckpoint?.Robots.Count(
                        robot => robot.ManualTurnStartRadians is not null)
                    ?? 0;
                _eventLog.Append(
                    "系统",
                    $"任务仓库已恢复 · {dialog.FileName}" +
                    $" · 任务 {document.State.Tasks.Count}" +
                    $" · tick {document.TickCount}" +
                    $" · {(document.ExecutionCheckpoint is null ? "按任务重新规划" : "恢复执行与机器人物理检查点")}" +
                    (safelyStoppedManualTurns == 0
                        ? string.Empty
                        : $" · {safelyStoppedManualTurns} 台活动手动转向已安全停车"));
            }
        }
        catch (Exception ex)
        {
            if (IsCurrentScene(sceneGeneration))
            {
                _eventLog.Append(
                    "故障",
                    $"任务仓库恢复失败 · {ex.Message}");
            }
        }
        finally
        {
            _taskRepositoryIoInFlight = false;
            if (!IsDisposed)
            {
                UpdateRunControlState();
            }
        }
    }

    private async Task<(bool Activated, string? Reason)>
        TryActivateTaskRepositoryDocumentAsync(
            TaskRepositoryDocument document,
            long sceneGeneration)
    {
        if (IsDisposed || !IsCurrentScene(sceneGeneration))
        {
            return (false, null);
        }

        ShowcaseVenue? venue = _venues.FirstOrDefault(candidate =>
            string.Equals(
                candidate.Id,
                document.ScenarioId,
                StringComparison.Ordinal));
        if (venue is null)
        {
            return (
                false,
                $"当前进程没有场景 {document.ScenarioId} 的定义，不能恢复任务仓库。");
        }

        if (document.Robots.Count > MaxRobotCount)
        {
            return (
                false,
                $"任务仓库包含 {document.Robots.Count} 台机器人，" +
                $"超过界面上限 {MaxRobotCount}。");
        }

        RobotPlacement[] placements = document.Robots
            .Select(robot => new RobotPlacement(
                robot.RobotId,
                new Pose2D(
                    robot.Pose.X,
                    robot.Pose.Y,
                    robot.Pose.Theta),
                robot.MaxSpeedMps,
                robot.AccelerationMps2,
                robot.AngularSpeedDegPerSec))
            .ToArray();
        RobotPlacement first = placements[0];
        SortingScenario scenario = CreateScenario(
            venue,
            placements.Length,
            first.AccelerationMps2,
            first.AngularSpeedDegPerSec,
            placements);
        SortingScenarioHost? candidateHost = null;
        bool activated = false;
        try
        {
            candidateHost = PrepareScenarioHost(
                scenario,
                applyMotionControls: false);
            TaskRepositoryRestoreResult result =
                await candidateHost.RestoreTaskRepositoryAsync(document);
            if (!IsCurrentScene(sceneGeneration))
            {
                return (false, null);
            }

            if (!result.IsAccepted)
            {
                return (
                    false,
                    result.Reason ?? "任务仓库恢复被拒绝。");
            }

            string? mapPath = ReferenceEquals(
                _host.Venue,
                venue)
                ? _currentMapPath
                : null;
            ActivatePreparedScenarioHost(
                candidateHost,
                venue,
                mapPath,
                _algorithmProfile);
            activated = true;
            candidateHost = null;

            _singleRobotEmergencyStops.Clear();
            foreach (string robotId in
                     document.State.EmergencyHeldRobotIds)
            {
                _singleRobotEmergencyStops.Add(robotId);
            }

            _robotCountTrackBar.Value = Math.Clamp(
                placements.Length,
                _robotCountTrackBar.Minimum,
                _robotCountTrackBar.Maximum);
            _speedTrackBar.Value = Math.Clamp(
                (int)Math.Round(
                    first.MaxSpeedMps * 10.0,
                    MidpointRounding.AwayFromZero),
                _speedTrackBar.Minimum,
                _speedTrackBar.Maximum);
            _accelerationTrackBar.Value = Math.Clamp(
                (int)Math.Round(
                    first.AccelerationMps2 * 10.0,
                    MidpointRounding.AwayFromZero),
                _accelerationTrackBar.Minimum,
                _accelerationTrackBar.Maximum);
            _angularSpeedTrackBar.Value = Math.Clamp(
                (int)Math.Round(
                    first.AngularSpeedDegPerSec,
                    MidpointRounding.AwayFromZero),
                _angularSpeedTrackBar.Minimum,
                _angularSpeedTrackBar.Maximum);
            RefreshEverything(_host.Snapshot);
            return (true, null);
        }
        finally
        {
            if (!activated && candidateHost is not null)
            {
                try
                {
                    candidateHost.Dispose();
                }
                catch (Exception cleanupFailure)
                {
                    DeferSceneCleanup(candidateHost);
                    if (!IsDisposed)
                    {
                        _eventLog.Append(
                            "故障",
                            "任务仓库候选场景清理失败 · " +
                            FormatExceptionChain(cleanupFailure));
                    }
                }
            }
        }
    }

    private async Task BrowseTaskFlowHistoryAsync()
    {
        if (_taskHistoryBrowseInFlight || IsDisposed)
        {
            return;
        }

        using var dialog = new FolderBrowserDialog
        {
            Description = "选择任务流历史目录",
            ShowNewFolderButton = true,
            UseDescriptionForTitle = true,
        };
        if (_lastTaskFlowHistoryDirectory is { } lastDirectory
            && Directory.Exists(lastDirectory))
        {
            dialog.SelectedPath = lastDirectory;
        }

        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        long sceneGeneration = _sceneGeneration;
        _taskHistoryBrowseInFlight = true;
        UpdateRunControlState();
        try
        {
            TaskFlowHistoryPage historyPage =
                await _taskFlowHistoryStore.ListPageAsync(
                    dialog.SelectedPath,
                    offset: 0,
                    pageSize: 100);
            if (!IsCurrentScene(sceneGeneration))
            {
                return;
            }

            if (historyPage.Entries.Count == 0)
            {
                _eventLog.Append(
                    "警示",
                    $"任务流历史目录中没有快照 · {dialog.SelectedPath}");
                return;
            }

            using var historyDialog = new TaskFlowHistoryDialog(
                dialog.SelectedPath,
                historyPage,
                _taskFlowHistoryStore);
            _lastTaskFlowHistoryDirectory = dialog.SelectedPath;
            historyDialog.ShowDialog(this);
            if (IsCurrentScene(sceneGeneration))
            {
                _eventLog.Append(
                    "历史",
                    $"已查看任务流历史 · 本页 {historyPage.Entries.Count} 条 · " +
                    dialog.SelectedPath);
            }
        }
        finally
        {
            _taskHistoryBrowseInFlight = false;
            if (!IsDisposed)
            {
                UpdateRunControlState();
            }
        }
    }

    private void ExportExperiment() =>
        RunGuardedUiOperation("实验记录导出", ExportExperimentAsync);

    private async Task ExportExperimentAsync()
    {
        ExperimentExportRequest? request = ExperimentExportDialog.Prompt(this);
        if (request is null)
        {
            return;
        }

        using var dialog = new SaveFileDialog
        {
            Title = "导出实验记录",
            Filter = "实验记录 (*.json)|*.json",
            DefaultExt = "json",
            AddExtension = true,
            FileName = $"{request.ExperimentId}-{DateTime.Now:yyyyMMdd-HHmmss}.json",
        };
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        SortingRuntimeSnapshot snapshot = _host.Snapshot;
        long sceneGeneration = _sceneGeneration;
        try
        {
            ExperimentManifest manifest =
                ExperimentRecordExporter.CreateManifest(
                    snapshot,
                    request.ExperimentId,
                    request.LinkedAdrIds,
                    request.Notes,
                    comparison: request.Comparison,
                    assessment: request.Assessment);
            await _experimentRecordStore.SaveAsync(
                dialog.FileName,
                manifest,
                snapshot);
            if (!IsCurrentScene(sceneGeneration))
            {
                return;
            }

            _eventLog.Append(
                "导出",
                $"{manifest.ExperimentId} 已保存 · {dialog.FileName} · tick {snapshot.Fleet.TickCount}");
        }
        catch (Exception ex)
        {
            if (!IsCurrentScene(sceneGeneration))
            {
                return;
            }

            _eventLog.Append("故障", $"实验记录导出失败 · {ex.Message}");
        }
    }

    private void CompareExperiments()
    {
        using var dialog = new ExperimentComparisonDialog(
            venues: _venues.ToArray());
        dialog.ShowDialog(this);
    }

    private async Task ArchiveCurrentFaultEvidenceAsync()
    {
        if (_faultArchiveInFlight || IsDisposed)
        {
            return;
        }

        SimulationFaultEvidence? evidence =
            _host.FaultEvidence ?? _lastFaultEvidence;
        if (evidence is null)
        {
            _eventLog.Append("警示", "当前没有可归档的故障证据");
            return;
        }

        using var dialog = new FolderBrowserDialog
        {
            Description = "选择故障证据历史归档目录",
            UseDescriptionForTitle = true,
            ShowNewFolderButton = true,
        };
        if (_lastFaultEvidenceHistoryDirectory is { } lastDirectory
            && Directory.Exists(lastDirectory))
        {
            dialog.SelectedPath = lastDirectory;
        }

        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        long sceneGeneration = _sceneGeneration;
        _faultArchiveInFlight = true;
        UpdateRunControlState();
        try
        {
            SimulationFaultEvidence enriched =
                EnrichFaultEvidence(evidence);
            SimulationFaultEvidenceHistoryEntry entry =
                await _faultEvidenceHistoryStore.SaveAsync(
                    dialog.SelectedPath,
                    enriched);
            _lastFaultEvidenceHistoryDirectory = dialog.SelectedPath;
            _lastAutoArchivedFaultEvidence = evidence;
            if (!IsCurrentScene(sceneGeneration))
            {
                return;
            }

            _eventLog.Append(
                "导出",
                $"故障证据已归档 · {entry.Path}" +
                $" · {entry.Code}" +
                $" · tick {entry.TickCount}");
        }
        catch (Exception ex)
        {
            if (IsCurrentScene(sceneGeneration))
            {
                _eventLog.Append(
                    "故障",
                    $"故障证据归档失败 · {ex.Message}");
            }
        }
        finally
        {
            _faultArchiveInFlight = false;
            if (!IsDisposed)
            {
                UpdateRunControlState();
            }
        }
    }

    private void ExportFaultEvidence() =>
        RunGuardedUiOperation("故障证据导出", ExportFaultEvidenceAsync);

    private async Task ExportFaultEvidenceAsync()
    {
        SimulationFaultEvidence? evidence =
            _host.FaultEvidence ?? _lastFaultEvidence;
        if (evidence is null)
        {
            _eventLog.Append("警示", "当前没有可导出的故障证据");
            return;
        }

        long sceneGeneration = _sceneGeneration;
        try
        {
            evidence = EnrichFaultEvidence(evidence);
        }
        catch (Exception ex)
        {
            if (!IsCurrentScene(sceneGeneration))
            {
                return;
            }

            _eventLog.Append(
                "警示",
                $"故障证据的 WES 外部任务关联采集失败，已使用原证据继续导出 · {ex.Message}");
        }

        using var dialog = new SaveFileDialog
        {
            Title = "导出故障证据",
            Filter = "故障证据 (*.json)|*.json",
            DefaultExt = "json",
            AddExtension = true,
            FileName =
                $"fault-{SafeFileStem(evidence.Code)}-" +
                $"{DateTime.Now:yyyyMMdd-HHmmss}.json",
        };
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        try
        {
            await _faultEvidenceStore.SaveAsync(
                dialog.FileName,
                evidence);
            if (!IsCurrentScene(sceneGeneration))
            {
                return;
            }

            SimulationFaultEvidenceReadResult validation =
                await SimulationFaultEvidenceReader.ReadAsync(dialog.FileName);
            if (!IsCurrentScene(sceneGeneration))
            {
                return;
            }

            if (!validation.Success)
            {
                throw new InvalidDataException(
                    "导出文件独立校验失败：" +
                    string.Join(" | ", validation.Errors));
            }

            if (validation.Document?.ReplayContext is { } replayContext)
            {
                SimulationFaultReplayContext currentReplayContext =
                    await _host.CreateFaultReplayContextAsync();
                if (!IsCurrentScene(sceneGeneration))
                {
                    return;
                }

                SimulationFaultReplayCompatibilityResult compatibility =
                    SimulationFaultReplayCompatibility.Compare(
                        replayContext,
                        currentReplayContext);
                if (!compatibility.IsCompatible ||
                    compatibility.HasWarnings)
                {
                    _eventLog.Append(
                        "警示",
                        "故障证据已导出，但当前场景与原现场存在差异 · " +
                        string.Join(
                            " | ",
                            compatibility.Differences.Select(difference =>
                                $"{difference.Code}: {difference.Message}")));
                }
            }

            _eventLog.Append(
                "导出",
                $"故障证据已保存并通过校验/兼容预检 · {dialog.FileName} · {evidence.Code}" +
                $" · 迁移 #{evidence.FaultTransitionSequence}" +
                $"→#{evidence.ResetTransitionSequence?.ToString() ?? "-"}");
        }
        catch (Exception ex)
        {
            if (!IsCurrentScene(sceneGeneration))
            {
                return;
            }

            _eventLog.Append("故障", $"故障证据导出失败 · {ex.Message}");
        }
    }

    private SimulationFaultEvidence EnrichFaultEvidence(
        SimulationFaultEvidence evidence)
    {
        SimulationFaultEvidence enriched =
            AttachReplayAuditReference(evidence);

        if (evidence.ReplayContext is not { } context)
        {
            return enriched;
        }

        IReadOnlyList<SimulationFaultExternalTaskReference> externalTasks =
            _wesGatewayHost.CaptureExternalTaskReferences();
        return externalTasks.Count == 0
            ? enriched
            : enriched with
            {
                ReplayContext = context with
                {
                    ExternalTasks = externalTasks,
                },
            };
    }

    private SimulationFaultEvidence AttachReplayAuditReference(
        SimulationFaultEvidence evidence)
    {
        if (_lastSavedReplayAuditReference is not { } replayAudit
            || !string.Equals(
                replayAudit.ObservedSource,
                evidence.Source.ToString(),
                StringComparison.Ordinal)
            || !string.Equals(
                replayAudit.ObservedCode,
                evidence.Code,
                StringComparison.Ordinal)
            || replayAudit.ObservedTick != evidence.TickCount
            || replayAudit.ObservedFaultTransitionSequence
                != evidence.FaultTransitionSequence)
        {
            return evidence;
        }

        return evidence with
        {
            ReplayAuditReference = replayAudit,
        };
    }

    private void InspectFaultEvidence() =>
        RunGuardedUiOperation("故障证据检查", InspectFaultEvidenceAsync);

    private async Task InspectFaultEvidenceAsync()
    {
        if (_faultInspectionBusy || IsDisposed)
        {
            return;
        }

        _faultInspectionBusy = true;
        _inspectFaultButton.Enabled = false;
        long sceneGeneration = _sceneGeneration;
        try
        {
            using var dialog = new OpenFileDialog
            {
                Title = "检查故障证据",
                Filter = "故障证据 (*.json)|*.json|所有文件 (*.*)|*.*",
                CheckFileExists = true,
                Multiselect = false,
            };
            if (dialog.ShowDialog(this) != DialogResult.OK)
            {
                return;
            }

            SimulationFaultEvidenceReadResult result =
                await SimulationFaultEvidenceReader.ReadAsync(dialog.FileName);
            if (!IsCurrentScene(sceneGeneration))
            {
                return;
            }

            if (!result.Success)
            {
                string errors = string.Join(Environment.NewLine, result.Errors);
                AppendFaultInspectionFailure(
                    $"故障证据检查失败 · {dialog.FileName} · {errors}");
                MessageBox.Show(
                    this,
                    errors,
                    "故障证据无效",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
                return;
            }

            await ShowFaultEvidenceInspectionAsync(
                result.Document!,
                dialog.FileName,
                sceneGeneration);
        }
        catch (Exception ex)
        {
            if (!IsCurrentScene(sceneGeneration))
            {
                return;
            }

            AppendFaultInspectionFailure(
                $"故障证据检查异常 · {ex.GetType().Name}: {ex.Message}");
            MessageBox.Show(
                this,
                ex.Message,
                "故障证据检查失败",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
        finally
        {
            _faultInspectionBusy = false;
            if (!IsDisposed)
            {
                _inspectFaultButton.Enabled = true;
            }
        }
    }

    private async Task ShowFaultEvidenceInspectionAsync(
        SimulationFaultEvidenceDocument document,
        string source,
        long sceneGeneration)
    {
        SimulationFaultReplayPlanResult? replayPlan = null;
        SimulationFaultReplayCandidateResult? replayCandidate = null;
        if (document.ReplayContext is { } replayContext)
        {
            SimulationFaultReplayContext currentReplayContext =
                await _host.CreateFaultReplayContextAsync();
            if (!IsCurrentScene(sceneGeneration))
            {
                return;
            }

            replayPlan =
                SimulationFaultReplayPlanner.Create(
                    document,
                    currentReplayContext);
            if (replayPlan.IsReady)
            {
                replayCandidate =
                    SimulationFaultReplayCandidateFactory.Create(
                        document,
                        currentReplayContext);
            }
        }

        string summary = SimulationFaultEvidenceInspectionFormatter.Format(
            document,
            replayPlan);
        bool replayableSource =
            SimulationFaultReplayExecution.IsReplayableSource(
                document.Source);
        if (replayCandidate is { IsReady: false, Reason: { } reason })
        {
            summary += Environment.NewLine +
                Environment.NewLine +
                $"候选场景恢复：不可用 · {reason}";
        }
        else if (replayCandidate?.IsReady == true)
        {
            summary += Environment.NewLine +
                Environment.NewLine +
                (_runControl.IsStopped
                    ? "候选场景恢复：可用 · 将重建同场景并保持暂停。"
                    : "候选场景恢复：可用 · 当前仿真运行中，停止后才能恢复。");
            summary += Environment.NewLine +
                (replayableSource
                    ? "自动重放到故障：可用 · 命中目标故障码即成功，错码、超时或停止会明确收敛。"
                    : $"自动重放到故障：不可用 · 当前来源 {document.Source} 没有可重放命令序列。");
        }

        _lastFaultInspectionSource = source;
        _lastFaultInspectionCode = document.Code;
        _eventLog.Append(
            "系统",
            $"故障证据检查完成 · {source} · {document.Code}");
        bool canRestoreCandidate =
            replayCandidate?.IsReady == true
            && _runControl.IsStopped
            && !_taskRepositoryIoInFlight;
        bool canReplayToFault =
            canRestoreCandidate
            && replayableSource;
        using var dialog = new FaultEvidenceInspectionDialog(
            summary,
            canRestoreCandidate,
            canReplayToFault,
            document.ReplayAuditReference is not null);
        dialog.ShowDialog(this);
        if (dialog.OpenReplayAuditRequested
            && document.ReplayAuditReference is { } auditReference)
        {
            await ShowFaultReplayAuditByIdAsync(
                auditReference.AuditId,
                sceneGeneration);
            return;
        }

        if ((dialog.RestoreCandidateRequested
                || dialog.ReplayToFaultRequested)
            && replayCandidate?.Document is { } repository)
        {
            await RestoreFaultReplayCandidateAsync(
                repository,
                source,
                sceneGeneration,
                document,
                dialog.ReplayToFaultRequested,
                dialog.ReplayMaximumAdditionalTicks);
        }
    }

    private async Task RestoreFaultReplayCandidateAsync(
        TaskRepositoryDocument document,
        string source,
        long sceneGeneration,
        SimulationFaultEvidenceDocument sourceEvidence,
        bool replayToFault,
        long maximumAdditionalTicks)
    {
        if (IsDisposed || !IsCurrentScene(sceneGeneration))
        {
            return;
        }

        if (!CanRestoreTaskRepository())
        {
            _eventLog.Append(
                "警示",
                "故障候选场景只能在仿真停止且无其他恢复操作时建立。");
            return;
        }

        _taskRepositoryIoInFlight = true;
        UpdateRunControlState();
        try
        {
            (bool activated, string? reason) =
                await TryActivateTaskRepositoryDocumentAsync(
                    document,
                    sceneGeneration);
            if (activated)
            {
                if (!IsDisposed)
                {
                    _eventLog.Append(
                        "系统",
                        $"故障候选场景已恢复并保持暂停 · {source}" +
                        $" · 任务 {document.State.Tasks.Count}" +
                        $" · tick {document.TickCount}");
                }

                if (replayToFault)
                {
                    StartFaultReplayExecution(
                        sourceEvidence,
                        document,
                        maximumAdditionalTicks);
                }

                return;
            }

            if (!IsCurrentScene(sceneGeneration))
            {
                return;
            }

            if (!activated && reason is not null)
            {
                _eventLog.Append(
                    "警示",
                    $"故障候选场景恢复被拒绝 · {reason}");
                MessageBox.Show(
                    this,
                    reason,
                    "故障候选场景恢复",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
            }
        }
        catch (Exception ex)
        {
            if (IsCurrentScene(sceneGeneration))
            {
                _eventLog.Append(
                    "故障",
                    $"故障候选场景恢复失败 · " +
                    FormatExceptionChain(ex));
            }
        }
        finally
        {
            _taskRepositoryIoInFlight = false;
            if (!IsDisposed)
            {
                UpdateRunControlState();
            }
        }
    }

    private void AppendFaultInspectionFailure(string detail)
    {
        string previous =
            _lastFaultInspectionSource is { } source &&
            _lastFaultInspectionCode is { } code
                ? $" · 上次有效检查保持为 {source} · {code}"
                : string.Empty;
        _eventLog.Append("故障", $"{detail}{previous}");
    }

    private static string SafeFileStem(string value)
    {
        char[] invalid = Path.GetInvalidFileNameChars();
        return string.Concat(value.Select(character =>
            invalid.Contains(character) ? '_' : character));
    }

    /// <summary>切换目的地点击使用的通道，并立即把当前模式写回按钮文字与事件流。</summary>
    private void SetManualDirectDestinationMode(bool enabled)
    {
        _manualDirectDestinationMode = enabled;
        UpdateDestinationModeButton();
        _eventLog.Append(
            "输入",
            enabled
                ? "目的地模式：人工直连（直线通畅才执行，失败不自动改走路径）"
                : "目的地模式：路径导航（A* 逐格路径）");
        _canvas.Focus();
    }

    private void SetFreeHeadingMode(bool enabled)
    {
        if (_freeHeadingMode == enabled)
        {
            return;
        }

        string? robotId = ActiveRobotId;
        bool hadManualAction = _manualInputState.ActiveAction is not null;
        ClearManualInputState(robotId);

        // 模式切换必须断开已经承诺的手动动作，避免旧模式的前视或连续转向
        // 在新模式下继续生效。自动路径和任务不因这个纯输入策略切换而停止。
        if (hadManualAction &&
            robotId is not null &&
            _host.Snapshot.Fleet.Robots.Any(r => r.RobotId == robotId))
        {
            _host.Post(new StopRobotForManualInputCommand(robotId));
        }

        _freeHeadingMode = enabled;
        UpdateManualHeadingModeButton();

        if (!enabled)
        {
            SnapManualHeadingToGrid(robotId);
        }

        _eventLog.Append(
            "输入",
            enabled
                ? "操控模式：自由朝向（A/D 按住连续转向、短按最少 15°，W 沿真实角度连续前进）"
                : "操控模式：格网朝向（A/D 按住连续转向、短按最少 15°，松开吸附 15°，W 连续跨格）");
        _canvas.Focus();
    }

    private void UpdateManualHeadingModeButton()
    {
        _manualHeadingModeButton.Text = _freeHeadingMode
            ? (_compactMapHeader ? "自由朝向" : "操控：自由朝向")
            : (_compactMapHeader ? "格网朝向" : "操控：格网朝向");
    }

    private void SnapManualHeadingToGrid(string? robotId) =>
        RunGuardedUiOperation(
            "朝向吸附",
            () => SnapManualHeadingToGridAsync(robotId));

    private async Task SnapManualHeadingToGridAsync(string? robotId)
    {
        if (robotId is null || !_runControl.CanAdvance)
        {
            return;
        }

        AgvSnapshot? robot =
            _host.Snapshot.Fleet.Robots.FirstOrDefault(r => r.RobotId == robotId);
        if (robot is not { State: DispatchState.Idle })
        {
            return;
        }

        if (TryGetNearestHeadingDelta(
                robotId,
                MinimumTurnDegrees,
                toleranceDegrees: 0.1,
                out double turnDegrees))
        {
            return;
        }

        SimulationCommandTicket<ManualTurnCommandResult> ticket =
            _host.Submit(new PutManualCommandCommand(
                robotId,
                new RobotCommand.Turn(turnDegrees)));
        ManualTurnCommandResult? result =
            await AwaitManualTurnCommandAsync(ticket, "朝向吸附");
        if (result is not { } turnCommand)
        {
            return;
        }

        ManualCommandExecutionResult commandResult = turnCommand.Result;
        ManualTakeoverDecision takeover = turnCommand.Takeover;
        if (!commandResult.IsAccepted)
        {
            if (!takeover.IsAllowed)
            {
                ReportManualTakeoverDenied("朝向吸附", takeover);
            }
            else
            {
                _eventLog.Append(
                    "警示",
                    $"{robotId} · 朝向吸附被拒绝 · {commandResult.Code} · {commandResult.Detail}");
            }

            return;
        }

        _eventLog.Append(
            "输入",
            $"{robotId} · 朝向吸附到最近 15°（{turnDegrees:+0.0;-0.0;0.0}°）");
    }

    /// <summary>判断当前朝向是否落在指定角度栅格上，并返回最近栅格的修正角。</summary>
    private bool TryGetNearestHeadingDelta(
        string robotId,
        double stepDegrees,
        double toleranceDegrees,
        out double turnDegrees)
    {
        double currentDegrees = Pose2D.ToNormalizedDegrees(CurrentTheta(robotId));
        double targetDegrees = Math.Round(
            currentDegrees / stepDegrees,
            MidpointRounding.AwayFromZero) * stepDegrees;
        turnDegrees = Pose2D.ShortestDeltaRadians(
            currentDegrees * Math.PI / 180.0,
            targetDegrees * Math.PI / 180.0) * 180.0 / Math.PI;
        return Math.Abs(turnDegrees) <= toleranceDegrees;
    }

    private void UpdateDestinationModeButton()
    {
        _destinationModeButton.Text = _manualDirectDestinationMode
            ? (_compactMapHeader ? "人工直连" : "目的地：人工直连")
            : (_compactMapHeader ? "路径导航" : "目的地：路径导航");
    }

    /// <summary>按顶部显式选择的模式，把一次目的地点击交给路径规划或人工直连。</summary>
    /// <remarks>
    /// <para>触发条件是「空格 + 左键」，普通左键留给拖动平移。</para>
    /// <para>
    /// 目的地模式不能「先直连、失败再偷偷改走路径」：同一次点击最终走哪条通道
    /// 必须只由操作者当前选择的模式决定。否则直线是否碰到墙或车辆会让同一手势
    /// 产生两种完全不同的运动，操作者无法建立稳定预期，也无法判断路径规划是否真的被调用。
    /// </para>
    /// </remarks>
    private void HandleCellClicked(GridCellEventArgs e) =>
        RunGuardedUiOperation(
            "目的地命令",
            () => HandleCellClickedAsync(e));

    private async Task HandleCellClickedAsync(GridCellEventArgs e)
    {
        if (!_manualCommandGate.TryEnter(ManualCommandChannel.Destination))
        {
            return;
        }

        try
        {
            await HandleCellClickedCoreAsync(e);
        }
        finally
        {
            _manualCommandGate.Exit(ManualCommandChannel.Destination);
        }
    }

    private async Task HandleCellClickedCoreAsync(GridCellEventArgs e)
    {
        if (!RequireRunningForManualControl("设置目的地"))
        {
            return;
        }

        long sceneGeneration = _sceneGeneration;
        if (e.Cell is not { } cell)
        {
            return;
        }

        string? robotId = ActiveRobotId;
        if (robotId is null)
        {
            return;
        }

        if (!_host.Map.IsWalkable(cell))
        {
            _canvas.UpdatePathOverlay(null, null);
            _eventLog.Append("警示", $"目的地 {cell.Row}行{cell.Column}列 不可通行，已拒绝");
            return;
        }

        ManualDestinationMode mode = _manualDirectDestinationMode
            ? ManualDestinationMode.Direct
            : ManualDestinationMode.PathNavigation;
        SetManualDestinationCommand command =
            ManualControlCommandAdapter.CreateDestination(robotId, mode, cell);
        string operation = mode == ManualDestinationMode.Direct
            ? "人工直连"
            : "路径导航";

        SimulationCommandTicket<ManualDestinationCommandResult> ticket =
            _host.Submit(new ApplyManualDestinationCommand(command));
        ManualDestinationCommandResult? commandOutcome =
            await AwaitManualDestinationCommandAsync(
                ticket,
                operation);
        if (IsDisposed || sceneGeneration != _sceneGeneration)
        {
            return;
        }

        if (commandOutcome is not { } result)
        {
            return;
        }

        bool accepted = result.IsAccepted;
        if (!accepted)
        {
            if (!result.Takeover.IsAllowed)
            {
                ReportManualTakeoverDenied(operation, result.Takeover);
                _canvas.Focus();
                return;
            }

            if (mode == ManualDestinationMode.Direct)
            {
                _eventLog.Append(
                    "警示",
                    $"{robotId} 人工直连被拒绝 · {result.BlockedReason}；切换为「路径导航」可尝试绕行");
            }
            else
            {
                _eventLog.Append(
                    "警示",
                    $"{robotId} 路径导航被拒绝 · {result.BlockedReason ?? "应用层未受理"}");
            }

            _canvas.Focus();
            return;
        }

        _canvas.UpdatePathOverlay(null, cell);
        _eventLog.Append(
            mode == ManualDestinationMode.Direct ? "输入" : "任务",
            $"{robotId} {operation} → {cell.Row}行{cell.Column}列");
        _canvas.Focus();
    }

    /// <summary>
    /// 把车队车辆数调整到目标值：少则撤、多则增。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 撤车顺序**从编号最大的开始**：撤走最新加入的车比撤走老车更符合直觉
    /// （用户刚加的那台通常就是试用的），也避免「撤走正在干活的 R01」这种意外。
    /// </para>
    /// <para>
    /// 减车**保留至少一台**：空车队会让键盘与点目的地都无处可落。
    /// </para>
    /// </remarks>
    /// <param name="targetCount">目标台数，内部会夹到滑杆上限与下限 1 之间。</param>
    /// <param name="keepFocus">
    /// 为 true 时不把焦点抢回画布。滑杆键盘微调与数字框输入都要保住焦点，
    /// 否则按一次方向键/敲一个数字就被打断，微调实际不可用。
    /// 滑杆拖拽（MouseUp）仍然回画布，因为那时用户的注意力已经转回地图。
    /// </param>
    private void EditTrafficLaneDirections()
    {
        IReadOnlyList<ManualTrafficLaneDirection> current =
            _manualTrafficLaneDirections.Any(item =>
                item.Direction != 0)
                ? _manualTrafficLaneDirections
                : EffectiveAutomaticLaneDirections();
        IReadOnlyList<ManualTrafficLaneDirection>? selected =
            TrafficLaneDirectionDialog.Prompt(
                this,
                _host.Map,
                current);
        if (selected is null)
        {
            return;
        }
        _manualTrafficLaneDirections = selected
            .Where(item => item.Direction != 0)
            .ToArray();
        _fixedLaneTrafficCheck.Checked =
            _manualTrafficLaneDirections.Count > 0
            && !_timeWindowLeaseCheck.Checked;
        UpdateTrafficLaneNote();
        _scenarioTuningNote.Text =
            "固定车道方向已修改；点击“应用参数并重建”后生效。";
    }

    private IReadOnlyList<ManualTrafficLaneDirection>
        EffectiveAutomaticLaneDirections()
    {
        TrafficLayoutPreset? preset =
            TrafficLayoutPresetCatalog.Resolve(
                _host.Venue,
                _host.Snapshot.Fleet.Robots.Count);
        MapTrafficLayout? layout =
            preset?.CreateLayout(_host.Venue);
        return layout is null
            ? Array.Empty<ManualTrafficLaneDirection>()
            : Array.AsReadOnly(layout.Lanes
                .Select(lane =>
                    new ManualTrafficLaneDirection(
                        lane.Axis,
                        lane.Coordinate,
                        lane.Direction))
                .ToArray());
    }

    private void UpdateTrafficLaneNote()
    {
        if (_timeWindowLeaseCheck.Checked)
        {
            _trafficLaneNote.Text =
                "固定车道关闭：当前灰度策略为跨拍时间窗租约。";
            return;
        }
        IReadOnlyList<ManualTrafficLaneDirection> directions =
            _manualTrafficLaneDirections.Any(item =>
                item.Direction != 0)
                ? _manualTrafficLaneDirections
                : _fixedLaneTrafficCheck.Checked
                    ? EffectiveAutomaticLaneDirections()
                    : Array.Empty<
                        ManualTrafficLaneDirection>();
        string summary = string.Join(
            " · ",
            directions
                .OrderBy(item => item.Axis)
                .ThenBy(item => item.Coordinate)
                .Select(item =>
                {
                    string kind = item.Axis ==
                            FixedTrafficLaneAxis.Column
                        ? "列"
                        : "行";
                    string arrow = item.Axis ==
                            FixedTrafficLaneAxis.Column
                        ? item.Direction < 0 ? "↑" : "↓"
                        : item.Direction < 0 ? "←" : "→";
                    return
                        $"{kind}索引{item.Coordinate}{arrow}（第{item.Coordinate + 1}{kind}）";
                }));
        _trafficLaneNote.Text = summary.Length == 0
            ? "当前固定车道：关闭（双向）"
            : $"当前固定车道：{summary}";
    }

    private void ApplyScenarioTuning()
    {
        if (_syncingScenarioTuning)
        {
            return;
        }

        var next = new ScenarioTuningOptions(
            PickupServiceCapacity: (int)_pickupCapacityInput.Value,
            DropServiceCapacity: (int)_dropCapacityInput.Value,
            TaskQueueDepthPerRobot: (int)_taskQueueDepthInput.Value,
            AssignmentFairnessMaxAssignmentCountLead:
                (int)_assignmentFairnessLeadInput.Value,
            AssignmentMinimumEtaSavingSeconds:
                (double)_assignmentEtaSavingInput.Value,
            TrafficAwarePlanning:
                _fleetScalePresetCheck.Checked
                    ? null
                    : _trafficAwarePlanningCheck.Checked,
            UseHardTrafficBlockers:
                _hardTrafficBlockersCheck.Checked,
            RetreatIntoPeersPath:
                _retreatIntoPeersPathCheck.Checked,
            AvoidDeadlockReentry:
                _avoidDeadlockReentryCheck.Checked,
            CooperativeEvacuation:
                _cooperativeEvacuationCheck.Checked,
            ResetRecoveryBudgetAfterFailure:
                _resetRecoveryBudgetCheck.Checked,
            EnablePathSmoothing:
                _pathSmoothingCheck.Checked,
            RelayAfterDrop:
                _relayAfterDropCheck.Checked,
            EnableGoalReleaseReplanning:
                _goalReleaseReplanningCheck.Checked,
            EnableBlockedEventReplanning:
                _blockedEventReplanningCheck.Checked,
            EnableIdleEvacuation:
                _idleEvacuationCheck.Checked,
            IdleEvacuationDelayTicks:
                (int)_idleEvacuationDelayInput.Value,
            IdleEvacuationBufferRadiusCells:
                (int)_idleEvacuationRadiusInput.Value,
            EnableRoutePlanningCache:
                _routePlanningCacheCheck.Checked,
            RoutePlanningCacheCapacity:
                (int)_routeCacheCapacityInput.Value,
            EnableFleetScaleStrategyPreset:
                _fleetScalePresetCheck.Checked,
            DenseFleetThreshold:
                (int)_denseFleetThresholdInput.Value,
            RecommendedTimeWindowLeaseMaxRobotCount:
                (int)_leaseRecommendationMaxRobotInput.Value,
            RealtimeEtaShadow:
                new RealtimeEtaShadowOptions(
                    Enabled: _realtimeEtaShadowCheck.Checked,
                    HorizonCells: (int)_etaHorizonInput.Value,
                    ValidityTicks: (int)_etaValidityInput.Value,
                    SafetyBufferTicks:
                        (int)_etaSafetyBufferInput.Value,
                    BaseUncertaintyTicks:
                        (_scenarioTuning.RealtimeEtaShadow ??
                         RealtimeEtaShadowOptions.Default)
                        .BaseUncertaintyTicks,
                    WaitingUncertaintyDivisor:
                        (_scenarioTuning.RealtimeEtaShadow ??
                         RealtimeEtaShadowOptions.Default)
                        .WaitingUncertaintyDivisor,
                    BlockedOrRecoveryUncertaintyTicks:
                        (_scenarioTuning.RealtimeEtaShadow ??
                         RealtimeEtaShadowOptions.Default)
                        .BlockedOrRecoveryUncertaintyTicks,
                    MaxUncertaintyTicks:
                        (_scenarioTuning.RealtimeEtaShadow ??
                         RealtimeEtaShadowOptions.Default)
                        .MaxUncertaintyTicks,
                    ObservedDelayDecayPercent:
                        (_scenarioTuning.RealtimeEtaShadow ??
                         RealtimeEtaShadowOptions.Default)
                        .ObservedDelayDecayPercent,
                    MaxObservedDelayTicks:
                        (_scenarioTuning.RealtimeEtaShadow ??
                         RealtimeEtaShadowOptions.Default)
                        .MaxObservedDelayTicks,
                    ObservedDelayGainPercent:
                        (int)_observedDelayGainInput.Value,
                    ObservedDelayLowGainPercent:
                        (_scenarioTuning.RealtimeEtaShadow ??
                         RealtimeEtaShadowOptions.Default)
                        .ObservedDelayLowGainPercent,
                    ObservedDelayAdaptiveThresholdTicks:
                        (_scenarioTuning.RealtimeEtaShadow ??
                         RealtimeEtaShadowOptions.Default)
                        .ObservedDelayAdaptiveThresholdTicks,
                    UseObservedDelayInIdealEta:
                        (_scenarioTuning.RealtimeEtaShadow ??
                         RealtimeEtaShadowOptions.Default)
                        .UseObservedDelayInIdealEta,
                    UseObservedDelayInWaitDecision:
                        (_scenarioTuning.RealtimeEtaShadow ??
                         RealtimeEtaShadowOptions.Default)
                        .UseObservedDelayInWaitDecision),
            EnableTimeWindowLease:
                _timeWindowLeaseCheck.Checked,
            EnableFixedLaneTraffic:
                !_timeWindowLeaseCheck.Checked
                && _fixedLaneTrafficCheck.Checked,
            TimeWindowLease:
                new TimeWindowLeaseOptions(
                    HorizonCells:
                        (int)_leaseHorizonInput.Value,
                    SafetyBufferTicks:
                        (int)_leaseSafetyBufferInput.Value,
                    ActivationOffsetTicks:
                        (int)_leaseActivationOffsetInput.Value,
                    ValidityTicks:
                        (int)_leaseValidityInput.Value,
                    AdaptiveTailDivisor:
                        (_scenarioTuning.TimeWindowLease ??
                         TimeWindowLeaseOptions.Recommended)
                        .AdaptiveTailDivisor,
                    MaxAdaptiveTailTicks:
                        (_scenarioTuning.TimeWindowLease ??
                         TimeWindowLeaseOptions.Recommended)
                        .MaxAdaptiveTailTicks,
                    UseDynamicEta:
                        (_scenarioTuning.TimeWindowLease ??
                         TimeWindowLeaseOptions.Recommended)
                        .UseDynamicEta,
                    MaxActiveLeases:
                        (_scenarioTuning.TimeWindowLease ??
                         TimeWindowLeaseOptions.Recommended)
                        .MaxActiveLeases,
                    EnableFarConflictPrefixAdmission:
                        _leasePrefixAdmissionCheck.Checked,
                    EnableSelectivePriorityPreemption:
                        _selectiveLeasePreemptionCheck.Checked,
                    EnableAdaptiveLeaseConflictResolution:
                        _adaptiveLeaseConflictCheck.Checked,
                    EnableConflictAwareRerouting:
                        _leaseConflictRerouteCheck.Checked,
                    MaxConflictReroutesPerGoal:
                        (int)_leaseRerouteMaxInput.Value,
                    EnableInitialLeaseAwareRouteSelection:
                        _initialLeaseRouteSelectionCheck.Checked,
                    EnableJointLeaseAwareRouteSelection:
                        _jointLeaseRouteSelectionCheck.Checked,
                    MaxJointLeaseRouteRobots:
                        (int)_jointLeaseRouteRobotsInput.Value,
                    EnableContentionAdaptiveHorizon:
                        _contentionAdaptiveHorizonCheck.Checked,
                    ContendedHorizonCells:
                        (int)_contendedHorizonInput.Value,
                    MaxContendedHorizonTicks:
                        (int)_contendedHorizonLimitInput.Value,
                    ContendedHorizonCooldownTicks:
                        (int)_contendedHorizonCooldownInput.Value,
                    EnableProgressDrivenHorizon:
                        _progressDrivenHorizonCheck.Checked,
                    MinProgressStalledConflictRobots:
                        (int)_minProgressConflictInput.Value,
                    EnablePressureDrivenLeaseSuspension:
                        _pressureLeaseSuspensionCheck.Checked,
                    MinPressureLeaseDeferredRobots:
                        (int)_minPressureDeferredRobotsInput.Value,
                    MinPressureLeaseDeferredTicks:
                        (int)_minPressureDeferredTicksInput.Value,
                    PressureLeaseSuspensionTicks:
                        (int)_pressureLeaseSuspensionTicksInput.Value,
                    PressureLeaseSuspensionProbeTicks:
                        (int)_pressureLeaseSuspensionProbeInput.Value),
            ManualTrafficLaneDirections:
                _manualTrafficLaneDirections.Any(item =>
                    item.Direction != 0)
                    ? _manualTrafficLaneDirections.ToArray()
                    : null,
            DynamicTrafficBatchProgression:
                _scenarioTuning.DynamicTrafficBatchProgression);
        if (next == _scenarioTuning)
        {
            return;
        }

        bool hasRunData =
            _runControl.IsActive ||
            _host.Snapshot.Fleet.SimulatedSeconds > 0.0 ||
            _host.Snapshot.Tasks.Count > 0;
        if (hasRunData)
        {
            DialogResult result = MessageBox.Show(
                this,
                "应用效率参数会重建场景，并清空当前任务与统计结果。\r\n是否继续？",
                "应用效率参数",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2);
            if (result != DialogResult.Yes)
            {
                SyncScenarioTuningControls(_host.Stations);
                return;
            }
        }

        ScenarioTuningOptions previous = _scenarioTuning;
        _scenarioTuning = next;
        try
        {
            ResetScenarioForNewRun(
                _host.Venue,
                _currentMapPath);
        }
        catch (Exception ex)
        {
            _scenarioTuning = previous;
            SyncScenarioTuningControls(_host.Stations);
            ReportSceneTransitionFailure(
                "应用场景效率参数失败",
                ex);
            return;
        }

        _eventLog.Append(
            "参数",
            $"效率参数已应用 · 上料容量 {next.PickupServiceCapacity} · " +
            $"格口容量 {next.DropServiceCapacity} · " +
            $"每车任务深度 {next.TaskQueueDepthPerRobot}");
    }

    private void ApplyRobotCount(int targetCount, bool keepFocus) =>
        RunGuardedUiOperation(
            "车队调整",
            () => ApplyRobotCountAsync(targetCount, keepFocus));

    private async Task ApplyRobotCountAsync(int targetCount, bool keepFocus)
    {
        targetCount = Math.Clamp(targetCount, 1, MaxRobotCount);
        long sceneGeneration = _sceneGeneration;

        if (_robotCountApplyInFlight)
        {
            _pendingRobotCountTarget = targetCount;
            _pendingRobotCountKeepFocus = keepFocus;
            _pendingRobotCountSceneGeneration = sceneGeneration;
            return;
        }

        _robotCountApplyInFlight = true;
        try
        {
            while (true)
            {
                await ApplyRobotCountCoreAsync(
                    targetCount,
                    keepFocus,
                    sceneGeneration);
                if (IsDisposed)
                {
                    break;
                }

                if (_pendingRobotCountTarget is not int pendingTarget)
                {
                    break;
                }

                long pendingSceneGeneration =
                    _pendingRobotCountSceneGeneration;
                targetCount = Math.Clamp(
                    pendingTarget,
                    1,
                    MaxRobotCount);
                keepFocus = _pendingRobotCountKeepFocus;
                _pendingRobotCountTarget = null;
                if (pendingSceneGeneration != _sceneGeneration)
                {
                    break;
                }

                sceneGeneration = pendingSceneGeneration;
            }
        }
        catch (Exception ex)
        {
            if (!IsDisposed && sceneGeneration == _sceneGeneration)
            {
                _eventLog.Append(
                    "故障",
                    $"车队调整失败 · {ex.Message}");
                SyncRobotCountControls(_host.Snapshot.Fleet.Robots.Count);
            }
        }
        finally
        {
            _pendingRobotCountTarget = null;
            _pendingRobotCountSceneGeneration = 0;
            _robotCountApplyInFlight = false;
        }
    }

    private async Task ApplyRobotCountCoreAsync(
        int targetCount,
        bool keepFocus,
        long sceneGeneration)
    {
        int current = _host.Snapshot.Fleet.Robots.Count;
        if (targetCount == current)
        {
            // 数量没变也可能是因为输入超出上限被夹回来：控件要如实反映真实值。
            SyncRobotCountControls(current);
            return;
        }

        // 运行停止后的旧宿主已关闭命令入口；设置页表达的是下一次场景
        // 的目标车队配置，因此直接按目标数量重建，而不是提交注定失败的
        // 增车/撤车命令。
        if (_runControl.RequiresNewScene || _runControl.IsStopping)
        {
            await RebuildStoppedScenarioForRobotCountAsync(
                targetCount,
                keepFocus,
                sceneGeneration);
            return;
        }

        int added = 0;
        int removed = 0;

        while (_host.Snapshot.Fleet.Robots.Count < targetCount)
        {
            SimulationCommandTicket<AddRobotCommandResult> addTicket =
                _host.Submit(new AddRobotCommand());
            AddRobotCommandResult addResult;
            try
            {
                addResult = await addTicket.Task;
            }
            catch (Exception ex)
            {
                if (IsDisposed || sceneGeneration != _sceneGeneration)
                {
                    return;
                }

                _eventLog.Append("故障", $"增车命令 {addTicket.CommandId} 失败 · {ex.Message}");
                break;
            }

            if (IsDisposed || sceneGeneration != _sceneGeneration)
            {
                return;
            }

            if (!addResult.Added)
            {
                // 场地已满：停在当前数量，如实告知而不是静默截断。
                _eventLog.Append(
                    "警示",
                    $"{addResult.FailureReason} 车队停在 " +
                    $"{_host.Snapshot.Fleet.Robots.Count} 台");
                break;
            }

            _activeRobotId = addResult.RobotId;
            added++;
        }

        while (_host.Snapshot.Fleet.Robots.Count > targetCount &&
               _host.Snapshot.Fleet.Robots.Count > 1)
        {
            // 从编号最大的开始撤。
            string? activeBeforeRemoval = ActiveRobotId;
            string victim = _host.Snapshot.Fleet.Robots
                .OrderByDescending(r => r.RobotId, StringComparer.Ordinal)
                .First()
                .RobotId;
            if (string.Equals(
                    activeBeforeRemoval,
                    victim,
                    StringComparison.Ordinal))
            {
                ClearManualInputState(victim);
            }

            SimulationCommandTicket<RemoveRobotCommandResult> removeTicket =
                _host.Submit(new RemoveRobotCommand(victim));
            RemoveRobotCommandResult removeResult;
            try
            {
                removeResult = await removeTicket.Task;
            }
            catch (Exception ex)
            {
                if (IsDisposed || sceneGeneration != _sceneGeneration)
                {
                    return;
                }

                _eventLog.Append("故障", $"撤车命令 {removeTicket.CommandId} 失败 · {ex.Message}");
                break;
            }

            if (IsDisposed || sceneGeneration != _sceneGeneration)
            {
                return;
            }

            if (!removeResult.Removed)
            {
                _eventLog.Append(
                    "警示",
                    removeResult.FailureReason ??
                    $"机器人 {victim} 无法移除");
                break;
            }

            _executionFailures.Forget(victim);
            _singleRobotEmergencyStops.Remove(victim);
            removed++;
        }

        if (IsDisposed || sceneGeneration != _sceneGeneration)
        {
            return;
        }

        // 当前操作车辆可能已被撤掉，重新兜底一次。
        if (ActiveRobotId is null)
        {
            _activeRobotId = _host.Snapshot.Fleet.Robots
                .Select(robot => robot.RobotId)
                .FirstOrDefault();
        }

        FleetSnapshot snapshot = _host.Snapshot.Fleet;
        RefreshEverything(_host.Snapshot);

        // 控件回填到实际数量：目标值与现实不符时（场地满、至少留一台）必须让控件说实话。
        SyncRobotCountControls(snapshot.Robots.Count);

        _eventLog.Append("系统", $"车队调整 · 增 {added} 撤 {removed} · 现有 {snapshot.Robots.Count} 台");
        if (!keepFocus)
        {
            _canvas.Focus();
        }
    }

    private async Task RebuildStoppedScenarioForRobotCountAsync(
        int targetCount,
        bool keepFocus,
        long sceneGeneration)
    {
        while (_runControl.IsStopping &&
               !IsDisposed &&
               sceneGeneration == _sceneGeneration)
        {
            await Task.Delay(20);
        }

        if (IsDisposed ||
            sceneGeneration != _sceneGeneration ||
            !_runControl.RequiresNewScene)
        {
            return;
        }

        if (targetCount == _host.Snapshot.Fleet.Robots.Count)
        {
            SyncRobotCountControls(targetCount);
            return;
        }

        // PrepareScenarioHost 从滑杆读取重建数量；先同步到用户目标。
        // 重建失败时外层异常边界会把控件回填到旧场景的实际数量。
        SyncRobotCountControls(targetCount);
        _eventLog.Append(
            "系统",
            $"运行已停止，按目标车辆数 {targetCount} 重建场景");
        ResetScenarioForNewRun(
            _host.Venue,
            _currentMapPath,
            robotCount: targetCount);

        if (!keepFocus)
        {
            _canvas.Focus();
        }
    }

    /// <summary>把车数滑杆与数字框同步到给定数量。</summary>
    /// <remarks>
    /// 三个入口（滑杆、数字框、加减车按钮）共用这一个同步点，否则控件显示与实际车队会分叉。
    /// 回填期间置 <see cref="_syncingRobotCount"/>，避免数字框的 ValueChanged 反向重入。
    /// </remarks>
    private void SyncRobotCountControls(int count)
    {
        int clamped = Math.Clamp(count, _robotCountTrackBar.Minimum, _robotCountTrackBar.Maximum);

        // 控件已经改为实际值：之前排队的去抖调整已经没有意义，且会把用户
        // 刚被夹回来的输入再应用一遍（例如输入 99 被夹到 60，去抖再到就又想加）。
        _robotCountDebounce.Stop();

        _syncingRobotCount = true;
        try
        {
            if (_robotCountTrackBar.Value != clamped)
            {
                _robotCountTrackBar.Value = clamped;
            }

            decimal target = Math.Clamp(count, (int)_robotCountInput.Minimum, (int)_robotCountInput.Maximum);
            if (_robotCountInput.Value != target)
            {
                _robotCountInput.Value = target;
            }
        }
        finally
        {
            _syncingRobotCount = false;
        }
    }

    /// <summary>把某台车设为当前操作车辆。由侧栏车辆行点击触发。</summary>
    /// <remarks>
    /// 必须立刻刷新整条链而不只是提示文字：选中框画在画布上，
    /// 只改字段的话要等下一个定时器 tick 才看到方框跟着走，手感像「点了没反应」。
    /// </remarks>
    private void SelectRobot(string robotId)
    {
        if (!_host.Snapshot.Fleet.Robots.Any(r => r.RobotId == robotId))
        {
            return;
        }

        // 换操作对象前断开旧车的手动动作：否则那台车会带着「按住转向」继续转，
        // 而后续按键已经作用到新车上。
        if (!string.Equals(ActiveRobotId, robotId, StringComparison.Ordinal))
        {
            ClearManualInputState(ActiveRobotId);
        }

        _activeRobotId = robotId;
        RefreshEverything(_host.Snapshot);
        _eventLog.Append("输入", $"当前操作车辆切换为 {robotId}");
        _canvas.Focus();
    }

    /// <summary>
    /// 清空手动输入状态：当前生效动作与物理按住集合，并断开当前生效动作的真实运动。
    /// </summary>
    /// <param name="robotId">
    /// 仍在生效动作所作用的机器人；传 null 表示不需要断开运动（车已停、或场景已重建）。
    /// </param>
    /// <remarks>
    /// **必须断开真实运动而不只是清集合**：持续转向在 Core 内部自行推进、没有终点，
    /// 只清界面状态会让被切走的那台车一直转下去，而操作者已经拿不到它的松手事件。
    /// 只断手动动作，不调 <c>StopRobot</c>：后者会顺带清掉目标与预约，对场景重建场景是多余破坏。
    /// </remarks>
    private void ClearManualInputState(string? robotId)
    {
        // 存在性守卫：移除车辆时这个调用发生在删车之前，而换场地时会传入旧车队的编号，
        // 两种情形都不该因为「找不到机器人」而把上层操作打断。
        bool robotExists = robotId is not null &&
                           _host.Snapshot.Fleet.Robots.Any(
                               r => string.Equals(r.RobotId, robotId, StringComparison.Ordinal));

        if (robotExists && _manualInputState.ActiveAction is { } action)
        {
            PostManualRelease(
                robotId!,
                action,
                "清理手动输入状态");
        }

        _manualInputState.ReleaseAll();
        _manualTurnStartHeadingDegrees = null;
    }

    /// <summary>
    /// 投递一次手动动作释放；投递失败时记录故障，但不阻断本地输入状态清理。
    /// </summary>
    private void PostManualRelease(
        string robotId,
        ManualControlAction action,
        string operation)
    {
        try
        {
            if (action == ManualControlAction.Forward)
            {
                _host.Post(new RequestManualForwardBrakeCommand(robotId));
            }
            else
            {
                _host.Post(new EndManualTurnCommand(robotId));
            }
        }
        catch (Exception ex)
        {
            _eventLog.Append(
                "故障",
                $"{robotId} · {operation}失败 · {ex.Message}");
        }
    }

    /// <summary>刷新车队卡片上的「当前操作车辆」提示。</summary>
    private void UpdateFleetNote()
    {
        string? robotId = ActiveRobotId;
        _fleetNote.Text = robotId is null
            ? "当前操作车辆：—（车队为空）"
            : $"当前操作车辆：{robotId}\r\n" +
              "可在监控页右侧“业务态势 → 车辆”中切换";
    }

    /// <summary>
    /// 当前操作车辆编号。未选或所选车已不存在时退到编号最小的车。
    /// </summary>
    private string? ActiveRobotId
    {
        get
        {
            if (_activeRobotId is { } id &&
                _host.Snapshot.Fleet.Robots.Any(r => r.RobotId == id))
            {
                return id;
            }

            return _host.Snapshot.Fleet.Robots
                .Select(robot => robot.RobotId)
                .FirstOrDefault();
        }
    }

    // ---------------------------------------------------------------- 手动键控

    /// <summary>
    /// 手动控制键按下/抬起。
    /// </summary>
    /// <remarks>
    /// <para>
    /// **转向是「按住连续旋转、松开停在真实角度」**，不是「按一次转固定角度」。
    /// 按下时向 Core 登记一次持续旋转（<c>BeginManualTurn</c>），按住期间一个 tick 都不再
    /// 下发指令；松开时打断旋转，车就停在那一刻的真实角度上。整角吸附（45°/90°）
    /// 只可能发生在自动路径的段首对齐，不会发生在手动转向里。
    /// </para>
    /// <para>
    /// **为什么不能按住期间反复下发**：单槽覆盖语义下每条新指令都会
    /// <c>Rotation.Reset()</c> / <c>LinearMotion.Reset()</c>。若按键期间每帧都下发，
    /// 转向会被反复重置在原地抖动，前进则永远停在初速。
    /// 这也是持续旋转必须由 Core 提供、而不是靠界面「转一小步再转一小步」拼出来的原因。
    /// </para>
    /// <para>
    /// **多键互斥：先按生效，松开后允许下一动作。** 本阶段不支持边走边转。
    /// 早前采用「最新按下动作生效」，问题不在语义而在状态：它把旧键从物理键集合里删掉，
    /// 画布仍以为旧键按着，于是松开新键后旧键既不会恢复、它的抬手事件又永远不来。
    /// 现在改为「第一个按下的键独占，直到它松开」，其间其它 W/A/D 一律忽略并写一条提示。
    /// </para>
    /// </remarks>
    private void HandleManualControl(ManualControlEventArgs e) =>
        RunGuardedUiOperation(
            "手动控制",
            () => HandleManualControlAsync(e));

    private async Task HandleManualControlAsync(ManualControlEventArgs e)
    {
        if (e.IsPressed)
        {
            await HandleManualControlPressed(e.Action);
            return;
        }

        await HandleManualControlReleased(e.Action);
    }

    private async Task HandleManualControlPressed(ManualControlAction action)
    {
        if (!RequireRunningForManualControl(DescribeManualAction(action)))
        {
            return;
        }

        ManualInputPressResult pressResult = _manualInputState.TryPress(action);
        if (pressResult == ManualInputPressResult.Duplicate)
        {
            return;
        }

        string? robotId = ActiveRobotId;
        if (robotId is null)
        {
            return;
        }

        // 已有动作在生效：新输入被忽略。**不删旧键、不停旧动作**，
        // 操作者松开当前键之后，新按下的键才需要重新按一次才生效。
        if (pressResult == ManualInputPressResult.BlockedByActiveAction)
        {
            ManualControlAction active = _manualInputState.ActiveAction!.Value;
            _eventLog.Append(
                "输入",
                $"{robotId} · {DescribeManualAction(action)} 被忽略：当前手动动作（{DescribeManualAction(active)}）进行中，请先松开当前键");
            return;
        }

        if (!await TryApplyManualStep(robotId, action))
        {
            // 本次动作没有成立（最常见的是前进被障碍挡住）。
            // 物理键仍记为按下，用于等待对应 KeyUp；但不能再占用“当前生效动作”，
            // 否则 RepeatHeldManualActions 会每帧重试并刷日志，同时挡住 A/D 转向脱困。
            _manualInputState.Deactivate(action);
        }
    }

    private async Task HandleManualControlReleased(ManualControlAction action)
    {
        if (!_manualInputState.TryRelease(action, out bool wasActive))
        {
            return;
        }

        // 被忽略的键抬手：只清物理状态，不碰机器人（它本来就没启动过任何东西）。
        if (!wasActive)
        {
            return;
        }

        double? turnStartHeading = _manualTurnStartHeadingDegrees;
        _manualTurnStartHeadingDegrees = null;

        string? robotId = ActiveRobotId;
        if (robotId is null)
        {
            return;
        }

        if (action == ManualControlAction.Forward)
        {
            // 松键必须形成一条真实的零值前进命令，由设备按自身能力停车。
            SimulationCommandTicket<bool> brakeTicket = _host.Submit(
                new RequestManualForwardBrakeCommand(robotId));
            if (await AwaitBoolCommandAsync(brakeTicket, "前进制动"))
            {
                _eventLog.Append("输入", $"{robotId} · 前进 松开，已发送停止命令");
            }

            return;
        }

        // 转向松开立即停止。自由模式保留真实角度；格网模式再吸附到最近的
        // 15° 输入栅格，既保留长按连续转向，又保证后续 W 的朝向可预测。
        SimulationCommandTicket<ManualTurnCommandResult> endTurnTicket =
            _host.Submit(new EndManualTurnCommand(robotId));
        ManualTurnCommandResult? ended =
            await AwaitManualTurnCommandAsync(endTurnTicket, "结束转向");
        if (ended is not { } turnOutcome)
        {
            return;
        }

        ManualCommandExecutionResult endedResult = turnOutcome.Result;
        double turnedDegrees = turnOutcome.TurnedDegrees;
        if (endedResult.IsAccepted)
        {
            _eventLog.Append(
                "输入",
                $"{robotId} · {DescribeManualAction(action)} 松开，" +
                $"已转 {Math.Abs(turnedDegrees):0.0}°");

            if (turnStartHeading is { } startHeading)
            {
                await CompleteManualTurn(
                    robotId,
                    action,
                    startHeading,
                    turnedDegrees);
            }
        }
        else if (!string.Equals(
                endedResult.Code,
                "MANUAL_TURN_NOT_ACTIVE",
                StringComparison.Ordinal))
        {
            _eventLog.Append(
                "警示",
                $"{robotId} · 结束转向失败 · {endedResult.Code} · {endedResult.Detail}");
        }
    }

    /// <summary>只负责把应用层拒绝结果写进事件流，不承担任务规则判断。</summary>
    private void ReportManualTakeoverDenied(
        string attempt,
        ManualTakeoverDecision takeover)
    {
        if (takeover.IsAllowed)
        {
            return;
        }

        string robotId = takeover.BlockingRobotId ?? "—";
        string taskId = takeover.BlockingTaskId ?? "—";
        string state = takeover.BlockingTaskState is { } taskState
            ? TaskStateText.Describe(taskState)
            : "执行中";

        _eventLog.Append(
            "警示",
            $"{robotId} · {attempt} 被拒绝：任务执行中，请先取消任务（{taskId} {state}）");
    }

    private async Task<bool> AwaitBoolCommandAsync(
        SimulationCommandTicket<bool> ticket,
        string operation)
    {
        long sceneGeneration = _sceneGeneration;
        try
        {
            bool result = await ticket.Task;
            return !IsDisposed && sceneGeneration == _sceneGeneration &&
                result;
        }
        catch (Exception ex)
        {
            if (IsDisposed || sceneGeneration != _sceneGeneration)
            {
                return false;
            }

            _eventLog.Append("故障", $"{operation}命令 {ticket.CommandId} 失败 · {ex.Message}");
            return false;
        }
    }

    private async Task<ManualTurnCommandResult?> AwaitManualTurnCommandAsync(
        SimulationCommandTicket<ManualTurnCommandResult> ticket,
        string operation)
    {
        long sceneGeneration = _sceneGeneration;
        try
        {
            ManualTurnCommandResult result = await ticket.Task;
            return !IsDisposed && sceneGeneration == _sceneGeneration
                ? result
                : null;
        }
        catch (Exception ex)
        {
            if (IsDisposed || sceneGeneration != _sceneGeneration)
            {
                return null;
            }

            _eventLog.Append(
                "故障",
                $"{operation}命令 {ticket.CommandId} 失败 · {ex.Message}");
            return null;
        }
    }

    private async Task<ManualDestinationCommandResult?>
        AwaitManualDestinationCommandAsync(
            SimulationCommandTicket<ManualDestinationCommandResult> ticket,
            string operation)
    {
        long sceneGeneration = _sceneGeneration;
        try
        {
            ManualDestinationCommandResult result =
                await ticket.Task;
            return !IsDisposed && sceneGeneration == _sceneGeneration
                ? result
                : null;
        }
        catch (Exception ex)
        {
            if (IsDisposed || sceneGeneration != _sceneGeneration)
            {
                return null;
            }

            _eventLog.Append(
                "故障",
                $"{operation}命令 {ticket.CommandId} 失败 · {ex.Message}");
            return null;
        }
    }

    /// <summary>手动运动与目的地改派只在 Running 下生效，Paused 和 Stopped 都显式拒绝。</summary>
    private bool RequireRunningForManualControl(string attempt)
    {
        if (_runControl.State == SimulationRunState.Running)
        {
            return true;
        }

        _eventLog.Append(
            "警示",
            $"{attempt} 被拒绝：请先开始或继续仿真");
        return false;
    }

    /// <summary>任务命令只在一次活动运行中受理；暂停时允许取消，但不允许继续推进任务。</summary>
    private bool RequireActiveRunForBusinessCommand(string attempt)
    {
        if (_runControl.IsActive)
        {
            return true;
        }

        _eventLog.Append(
            "警示",
            $"{attempt} 被拒绝：本次运行尚未开始");
        return false;
    }

    /// <summary>读取当前操作车辆的真实朝向（弧度）。取不到时返回 0。</summary>
    private double CurrentTheta(string robotId) =>
        _host.Snapshot.Fleet.Robots.FirstOrDefault(r => r.RobotId == robotId) is { } robot
            ? robot.Pose.ThetaRadians
            : 0.0;

    /// <summary>按住期间的追加动作。前进走滚动前视，转向由 Core 持续旋转自行推进。</summary>
    /// <remarks>
    /// 转向**不在这里续发**：持续旋转在 Core 内部按角速度推进，界面每帧再下发只会重置它。
    /// 这里只负责前进的起步与前视续约。
    /// </remarks>
    private void RepeatHeldManualActions() =>
        RunGuardedUiOperation(
            "手动持续动作",
            RepeatHeldManualActionsAsync);

    private async Task RepeatHeldManualActionsAsync()
    {
        // 判据用「当前生效动作」而不是「有键按着」：被忽略的其它键同样按着，
        // 用它当开关会让一个从未启动的动作每帧把车推一下。
        if (_manualInputState.ActiveAction != ManualControlAction.Forward)
        {
            return;
        }

        string? robotId = ActiveRobotId;
        if (robotId is null)
        {
            return;
        }

        AgvSnapshot? robot =
            _host.Snapshot.Fleet.Robots.FirstOrDefault(r => r.RobotId == robotId);
        if (robot is null)
        {
            return;
        }

        // 按住期间任务被派下来（手动作刚走完、状态回到空闲的那个窗口）：
        // 继续续约就会把刚下达的目标清掉，任务重新陷入无进展超时。
        // 这里静静释放按键状态，并保留任务不动。
        ManualTakeoverDecision takeover =
            _host.EvaluateManualTakeover(robotId);
        if (!takeover.IsAllowed)
        {
            PostManualRelease(
                robotId,
                ManualControlAction.Forward,
                "任务接管拒绝后的前进释放");
            _manualInputState.ReleaseAll();

            string state = takeover.BlockingTaskState is { } taskState
                ? TaskStateText.Describe(taskState)
                : "执行中";
            _eventLog.Append(
                "警示",
                $"{robotId} · 前进 已停止：任务执行中，请先取消任务（{takeover.BlockingTaskId} {state}）");
            return;
        }

        // 已经登记了前视窗口：续约由仿真 tick 负责，界面不再每帧调用。
        // 一帧可能推进多个 tick，按帧续约会漏拍，车照样走完视窗停在格心。
        if (robot.Value.HasManualForwardLookahead)
        {
            return;
        }

        if (robot.Value.State == DispatchState.Idle)
        {
            // 停稳且没有窗口：这是点按走完（或上一次被挡后松键），重新起步。
            await ApplyManualForward(robotId);
        }
    }

    private async Task<bool> TryApplyManualStep(string robotId, ManualControlAction action)
    {
        if (action == ManualControlAction.Forward)
        {
            return await ApplyManualForward(robotId);
        }

        return await ApplyManualTurn(robotId, action);
    }

    /// <summary>前进：按当前最高速度估一段行程，交给 Core 沿真实朝向扫格并整段预约。</summary>
    /// <remarks>
    /// 任意朝向都能前进，因此这里**不再有「车头未对准格方向」这条拒绝分支**。
    /// 被拒绝只剩两种现实原因：前方不可通行格，或前方格被别的车占着。
    /// </remarks>
    private async Task<bool> ApplyManualForward(string robotId)
    {
        if (!_manualCommandGate.TryEnter(ManualCommandChannel.Forward))
        {
            return false;
        }

        try
        {
            return await ApplyManualForwardCoreAsync(robotId);
        }
        finally
        {
            _manualCommandGate.Exit(ManualCommandChannel.Forward);
        }
    }

    private async Task<bool> ApplyManualForwardCoreAsync(string robotId)
    {
        if (!_freeHeadingMode)
        {
            if (!TryGetNearestHeadingDelta(
                    robotId,
                    MinimumTurnDegrees,
                    toleranceDegrees: 0.1,
                    out double turnDegrees))
            {
                SimulationCommandTicket<ManualTurnCommandResult>
                    alignmentTicket = _host.Submit(
                        new PutManualCommandCommand(
                            robotId,
                            new RobotCommand.Turn(turnDegrees)));
                ManualTurnCommandResult? alignment =
                    await AwaitManualTurnCommandAsync(
                        alignmentTicket,
                        "前进对齐");
                if (alignment is not { } alignmentOutcome)
                {
                    return false;
                }

                ManualCommandExecutionResult alignmentResult =
                    alignmentOutcome.Result;
                ManualTakeoverDecision alignmentTakeover =
                    alignmentOutcome.Takeover;
                if (alignmentResult.IsAccepted)
                {
                    _eventLog.Append(
                        "输入",
                        $"{robotId} · 前进前自动对齐 15° 栅格（{turnDegrees:+0.0;-0.0;0.0}°）" +
                        "；继续按住 W 将在对齐后连续前进");
                    return true;
                }

                if (!alignmentTakeover.IsAllowed)
                {
                    ReportManualTakeoverDenied("前进", alignmentTakeover);
                }
                else
                {
                    _eventLog.Append(
                        "警示",
                        $"{robotId} · 前进对齐被拒绝 · {alignmentResult.Code} · " +
                        alignmentResult.Detail);
                }

                return false;
            }
        }

        // 按键只表达“按住前进”。长行程由 Core 的设备命令策略生成，
        // 不在这里用速度、加速度或固定米数拼造底盘命令。
        SimulationCommandTicket<ManualTurnCommandResult> forwardTicket =
            _host.Submit(new BeginManualForwardHoldCommand(robotId));
        ManualTurnCommandResult? forward =
            await AwaitManualTurnCommandAsync(forwardTicket, "前进");
        if (forward is not { } forwardOutcome)
        {
            return false;
        }

        ManualCommandExecutionResult forwardResult =
            forwardOutcome.Result;
        ManualTakeoverDecision forwardTakeover =
            forwardOutcome.Takeover;
        if (forwardResult.IsAccepted)
        {
            _eventLog.Append(
                "输入",
                $"{robotId} · 前进 按住中（松开发送停止命令）");
            return true;
        }

        if (!forwardTakeover.IsAllowed)
        {
            ReportManualTakeoverDenied("前进", forwardTakeover);
            return false;
        }

        _eventLog.Append(
            "警示",
            $"{robotId} · 前进被拒绝 · {forwardResult.Code} · {forwardResult.Detail}");
        return false;
    }

    /// <summary>开始按住转向。角度不在这里决定，由按压时长与当前角速度共同决定。</summary>
    private async Task<bool> ApplyManualTurn(string robotId, ManualControlAction action)
    {
        if (!_manualCommandGate.TryEnter(ManualCommandChannel.Turn))
        {
            return false;
        }

        try
        {
            return await ApplyManualTurnCoreAsync(robotId, action);
        }
        finally
        {
            _manualCommandGate.Exit(ManualCommandChannel.Turn);
        }
    }

    private async Task<bool> ApplyManualTurnCoreAsync(
        string robotId,
        ManualControlAction action)
    {
        int direction = action switch
        {
            ManualControlAction.TurnLeft => -1,
            ManualControlAction.TurnRight => 1,
            _ => 0,
        };

        if (direction == 0)
        {
            return false;
        }

        _manualTurnStartHeadingDegrees = Pose2D.ToNormalizedDegrees(CurrentTheta(robotId));
        SimulationCommandTicket<ManualTurnCommandResult> turnTicket =
            _host.Submit(new BeginManualTurnCommand(robotId, direction));
        ManualTurnCommandResult? turn =
            await AwaitManualTurnCommandAsync(turnTicket, "转向");
        if (turn is not { } turnOutcome)
        {
            _manualTurnStartHeadingDegrees = null;
            return false;
        }

        ManualCommandExecutionResult turnResult = turnOutcome.Result;
        ManualTakeoverDecision takeover = turnOutcome.Takeover;
        if (turnResult.IsAccepted)
        {
            _eventLog.Append(
                "输入",
                $"{robotId} · {(direction < 0 ? "左转" : "右转")} 按住中（{_angularSpeedTrackBar.Value}°/s）");
            return true;
        }

        if (!takeover.IsAllowed)
        {
            ReportManualTakeoverDenied("转向", takeover);
        }
        else
        {
            _eventLog.Append(
                "警示",
                $"{robotId} · 转向被拒绝 · {turnResult.Code} · {turnResult.Detail}");
        }

        _manualTurnStartHeadingDegrees = null;
        return false;
    }

    private async Task CompleteManualTurn(
        string robotId,
        ManualControlAction action,
        double startHeadingDegrees,
        double turnedDegrees)
    {
        int direction = action == ManualControlAction.TurnLeft ? -1 : 1;
        double currentDegrees = Pose2D.ToNormalizedDegrees(CurrentTheta(robotId));
        double targetDegrees;

        if (_freeHeadingMode)
        {
            if (Math.Abs(turnedDegrees) >= MinimumTurnDegrees - 1e-6)
            {
                return;
            }

            targetDegrees = startHeadingDegrees + (direction * MinimumTurnDegrees);
        }
        else
        {
            double snappedDegrees =
                Math.Round(
                    currentDegrees / MinimumTurnDegrees,
                    MidpointRounding.AwayFromZero) * MinimumTurnDegrees;
            double progressToSnap = direction * Pose2D.ShortestDeltaRadians(
                startHeadingDegrees * Math.PI / 180.0,
                snappedDegrees * Math.PI / 180.0) * 180.0 / Math.PI;

            if (progressToSnap >= MinimumTurnDegrees - 1e-6)
            {
                targetDegrees = snappedDegrees;
            }
            else
            {
                double minimumTarget = startHeadingDegrees + (direction * MinimumTurnDegrees);
                targetDegrees = direction < 0
                    ? Math.Floor(minimumTarget / MinimumTurnDegrees) * MinimumTurnDegrees
                    : Math.Ceiling(minimumTarget / MinimumTurnDegrees) * MinimumTurnDegrees;
            }
        }

        double correctionDegrees = Pose2D.ShortestDeltaRadians(
            currentDegrees * Math.PI / 180.0,
            targetDegrees * Math.PI / 180.0) * 180.0 / Math.PI;

        if (Math.Abs(correctionDegrees) <= 0.1)
        {
            return;
        }

        SimulationCommandTicket<ManualTurnCommandResult> correctionTicket =
            _host.Submit(new PutManualCommandCommand(
                robotId,
                new RobotCommand.Turn(correctionDegrees)));
        ManualTurnCommandResult? correction =
            await AwaitManualTurnCommandAsync(
                correctionTicket,
                "转向修正");
        if (correction is not { } correctionOutcome)
        {
            return;
        }

        ManualCommandExecutionResult correctionResult =
            correctionOutcome.Result;
        ManualTakeoverDecision takeover = correctionOutcome.Takeover;
        if (correctionResult.IsAccepted)
        {
            _eventLog.Append(
                "输入",
                $"{robotId} · {(_freeHeadingMode ? "补足最小转角" : "对齐 15° 朝向")}" +
                $" {correctionDegrees:+0.0;-0.0;0.0}°");
        }
        else if (!takeover.IsAllowed)
        {
            ReportManualTakeoverDenied("转向", takeover);
        }
        else
        {
            _eventLog.Append(
                "警示",
                $"{robotId} · 转向修正被拒绝 · {correctionResult.Code} · " +
                correctionResult.Detail);
        }
    }

    private static string DescribeManualAction(ManualControlAction action) => action switch
    {
        ManualControlAction.Forward => "前进",
        ManualControlAction.TurnLeft => "左转",
        ManualControlAction.TurnRight => "右转",
        _ => action.ToString(),
    };

    // ---------------------------------------------------------------- 参数预设

    /// <summary>最高速度预设，单位 m/s。窄到宽，覆盖「慢速微调」到「全速跑通」。</summary>
    private static readonly double[] MaxSpeedPresets = { 0.5, 1.0, 1.5, 2.0, 3.0, 5.0 };

    /// <summary>加速度预设，单位 m/s²。</summary>
    private static readonly double[] AccelerationPresets = { 0.5, 1.0, 2.0, 4.0, 8.0, 10.0 };

    /// <summary>角速度预设，单位 °/s。键盘按住转向的可调范围就落在这档。</summary>
    private static readonly double[] AngularSpeedPresets = { 15.0, 30.0, 45.0, 90.0, 180.0 };

    /// <summary>把画布发来的「1/2/3 + Shift」请求换成滑杆上的一个预设值。</summary>
    /// <remarks>
    /// <para>
    /// 从**当前值最近的预设**起步，而不是从数组第一个：滑杆可能被鼠标拖到 17°/s，
    /// 此时按 3 应该去 15 或 30，而不是从头开始循环。
    /// </para>
    /// <para>
    /// 只改滑杆，不改别处：滑杆自带 ValueChanged，最终仍走
    /// <see cref="ApplyMotionConfiguration"/> 这一条应用路径，键盘与鼠标不会分叉。
    /// </para>
    /// </remarks>
    private void AdjustMotionParameter(MotionParameterAdjustmentEventArgs e)
    {
        UiSlider trackBar = e.Parameter switch
        {
            MotionParameterKind.MaxSpeed => _speedTrackBar,
            MotionParameterKind.Acceleration => _accelerationTrackBar,
            MotionParameterKind.AngularSpeed => _angularSpeedTrackBar,
            _ => throw new ArgumentOutOfRangeException(nameof(e)),
        };

        double[] presets = e.Parameter switch
        {
            MotionParameterKind.MaxSpeed => MaxSpeedPresets,
            MotionParameterKind.Acceleration => AccelerationPresets,
            _ => AngularSpeedPresets,
        };

        // 滑杆单位是 0.1（速度/加速度）或 1（角速度），预设先换算成滑杆刻度再比较。
        bool perTenth = e.Parameter != MotionParameterKind.AngularSpeed;
        int scale = perTenth ? 10 : 1;

        int current = trackBar.Value;
        int nearestIndex = 0;
        int nearestDistance = int.MaxValue;

        for (int i = 0; i < presets.Length; i++)
        {
            int scaled = (int)Math.Round(presets[i] * scale);
            int distance = Math.Abs(scaled - current);
            if (distance < nearestDistance)
            {
                nearestDistance = distance;
                nearestIndex = i;
            }
        }

        // 已经在某个预设上时按「切换」而不是「重设同一个值」：否则按一下毫无反应。
        int nextIndex = presets.Length;
        if (nearestDistance == 0)
        {
            nextIndex = (nearestIndex + e.Direction + presets.Length) % presets.Length;
        }
        else
        {
            nextIndex = e.Direction > 0
                ? FindNextPresetAbove(presets, current, scale, nearestIndex)
                : FindNextPresetBelow(presets, current, scale, nearestIndex);
        }

        double previous = trackBar.Value / (double)scale;
        double target = presets[nextIndex];

        trackBar.Value = Math.Clamp(
            (int)Math.Round(target * scale),
            trackBar.Minimum,
            trackBar.Maximum);

        // 报**实际生效值**而不是目标预设：滑杆被 Minimum/Maximum 夹住时两者不同，
        // 只写目标值会让操作者以为参数已经到了一个它其实到不了的位置。
        double applied = trackBar.Value / (double)scale;

        _eventLog.Append(
            "参数",
            applied == target
                ? $"{DescribeParameter(e.Parameter)}预设：{previous:0.#} → {applied:0.#} {DescribeParameterUnit(e.Parameter)}"
                : $"{DescribeParameter(e.Parameter)}预设：{previous:0.#} → {applied:0.#} {DescribeParameterUnit(e.Parameter)}（限位，目标 {target:0.#} 超出范围）");
    }

    /// <summary>向上循环时找第一个大于当前值的预设；已到顶就回绕到最小档。</summary>
    private static int FindNextPresetAbove(double[] presets, int current, int scale, int nearestIndex)
    {
        for (int i = nearestIndex; i < presets.Length; i++)
        {
            if ((int)Math.Round(presets[i] * scale) > current)
            {
                return i;
            }
        }

        return 0;
    }

    /// <summary>向下循环时找最后一个小于当前值的预设；已到底就回绕到最大档。</summary>
    private static int FindNextPresetBelow(double[] presets, int current, int scale, int nearestIndex)
    {
        for (int i = nearestIndex; i >= 0; i--)
        {
            if ((int)Math.Round(presets[i] * scale) < current)
            {
                return i;
            }
        }

        return presets.Length - 1;
    }

    private static string DescribeParameter(MotionParameterKind parameter) => parameter switch
    {
        MotionParameterKind.MaxSpeed => "最高速度",
        MotionParameterKind.Acceleration => "加速度",
        _ => "角速度",
    };

    private static string DescribeParameterUnit(MotionParameterKind parameter) => parameter switch
    {
        MotionParameterKind.MaxSpeed => "m/s",
        MotionParameterKind.Acceleration => "m/s²",
        _ => "°/s",
    };

    private void ApplyMotionConfiguration() =>
        RunGuardedUiOperation(
            "运动参数调整",
            ApplyMotionConfigurationAsync);

    private async Task ApplyMotionConfigurationAsync()
    {
        if (_motionConfigInFlight)
        {
            _motionConfigPending = true;
            _motionConfigPendingSceneGeneration = _sceneGeneration;
            return;
        }

        long sceneGeneration = _sceneGeneration;
        _motionConfigInFlight = true;
        try
        {
            bool repeat = false;
            do
            {
                _motionConfigPending = false;
                double speed = _speedTrackBar.Value / 10.0;
                double acceleration = _accelerationTrackBar.Value / 10.0;
                double angular = _angularSpeedTrackBar.Value;

                UpdateMotionValueLabels();

                SimulationCommandTicket<SortingCommandResult> ticket =
                    _host.Submit(
                        new ConfigureMotionCommand(
                            speed,
                            acceleration,
                            angular));
                SortingCommandResult result;
                try
                {
                    result = await ticket.Task;
                }
                catch (Exception ex)
                {
                    if (IsDisposed)
                    {
                        return;
                    }

                    if (sceneGeneration != _sceneGeneration)
                    {
                        if (_motionConfigPending &&
                            _motionConfigPendingSceneGeneration ==
                            _sceneGeneration)
                        {
                            sceneGeneration = _sceneGeneration;
                            continue;
                        }

                        return;
                    }

                    _eventLog.Append(
                        "故障",
                        $"参数命令 {ticket.CommandId} 失败 · {ex.Message}");
                    return;
                }

                if (IsDisposed)
                {
                    return;
                }

                if (sceneGeneration != _sceneGeneration)
                {
                    if (_motionConfigPending &&
                        _motionConfigPendingSceneGeneration ==
                        _sceneGeneration)
                    {
                        sceneGeneration = _sceneGeneration;
                        continue;
                    }

                    return;
                }

                if (!result.IsAccepted)
                {
                    _eventLog.Append(
                        "警示",
                        $"运动参数被拒绝 · {result.Reason}");
                    return;
                }

                _eventLog.Append(
                    "参数",
                    $"速度 {speed:0.0} m/s · 加速度 {acceleration:0.0} m/s² · " +
                    $"角速度 {angular:0}°/s");
                repeat = _motionConfigPending &&
                    _motionConfigPendingSceneGeneration ==
                    sceneGeneration;
            }
            while (repeat);
        }
        catch (Exception ex)
        {
            if (!IsDisposed && sceneGeneration == _sceneGeneration)
            {
                _eventLog.Append(
                    "故障",
                    $"运动参数调整失败 · {ex.Message}");
            }
        }
        finally
        {
            _motionConfigPending = false;
            _motionConfigPendingSceneGeneration = 0;
            _motionConfigInFlight = false;
        }
    }

    private void UpdateMotionValueLabels()
    {
        _speedValueLabel.Text = $"{_speedTrackBar.Value / 10.0:0.0} m/s";
        _accelerationValueLabel.Text = $"{_accelerationTrackBar.Value / 10.0:0.0} m/s²";
        _angularSpeedValueLabel.Text = $"{_angularSpeedTrackBar.Value} °/s";
    }

    // ---------------------------------------------------------------- 仿真推进

    private void AdvanceSimulation()
    {
        if (IsDisposed)
        {
            return;
        }

        LogWesGatewayDiagnosticChanges();

        if (_host.Fault is { } fault && !ReferenceEquals(_reportedHostFault, fault))
        {
            _reportedHostFault = fault;
            UpdateRunControlState();
            SimulationFaultEvidence? evidence = _host.FaultEvidence;
            string detail = evidence is null
                ? $"{fault.GetType().Name}: {fault.Message}"
                : $"{evidence.Code} · tick {evidence.TickCount}" +
                  $" · 机器人 {FormatRobotIds(evidence.RobotIds)}" +
                  $" · 迁移 #{evidence.FaultTransitionSequence}" +
                  $" · {fault.GetType().Name}: {fault.Message}";
            _eventLog.Append("警示", $"仿真线程故障 · {detail}");
            RequestAutomaticTaskFlowArchive();
            MaybeScheduleFaultEvidenceArchive(evidence);
        }

        if (_host.InvariantViolation is { } violation &&
            !ReferenceEquals(_reportedInvariantViolation, violation))
        {
            _reportedInvariantViolation = violation;
            UpdateRunControlState();
            SimulationFaultEvidence? evidence = _host.FaultEvidence;
            string audit = evidence is null
                ? string.Empty
                : $" · 机器人 {FormatRobotIds(evidence.RobotIds)}" +
                  $" · 迁移 #{evidence.FaultTransitionSequence}";
            _eventLog.Append(
                "故障",
                $"系统不变量破坏 · {violation.Code} · tick {violation.TickCount}" +
                $"{audit} · {violation.Message}");
            RequestAutomaticTaskFlowArchive();
            MaybeScheduleFaultEvidenceArchive(evidence);
        }

        if (_runControl.CanAdvance)
        {
            RepeatHeldManualActions();
        }

        ObserveFaultReplayExecution();
        RefreshEverything(_host.Snapshot);
        UpdateRunControlState();
    }

    private void ObserveFaultReplayExecution()
    {
        SimulationFaultReplayExecution? replay =
            _faultReplayExecution;
        if (replay is null || replay.IsTerminal)
        {
            return;
        }

        SimulationFaultReplayExecution next;
        SimulationFaultEvidence? observedEvidence = _host.FaultEvidence;
        try
        {
            next = replay.Observe(
                _runControl.State,
                _host.Snapshot.Fleet.TickCount,
                observedEvidence);
        }
        catch (Exception ex) when (
            ex is ArgumentException or InvalidOperationException)
        {
            SimulationFaultReplayExecution failed =
                replay.FailObservation(ex.Message);
            _faultReplayExecution = failed;
            _eventLog.Append(
                "故障",
                $"故障重放观察失败，已请求停止推进 · {failed.Summary}");
            _ = PersistFaultReplayAuditAsync(
                failed,
                observedEvidence: null);
            if (_runControl.CanAdvance)
            {
                _host.RequestStop();
            }

            return;
        }

        if (ReferenceEquals(next, replay))
        {
            return;
        }

        _faultReplayExecution = next;
        if (!next.IsTerminal)
        {
            return;
        }

        _eventLog.Append(
            next.IsSuccessful ? "系统" : "警示",
            $"故障重放{ReplayStatusText(next.Status)} · {next.Summary}");
        _ = PersistFaultReplayAuditAsync(
            next,
            observedEvidence);
        if (next.Status ==
                SimulationFaultReplayExecutionStatus.TimedOut
            && _runControl.CanAdvance)
        {
            _host.RequestStop();
        }
    }

    private async Task PersistFaultReplayAuditAsync(
        SimulationFaultReplayExecution execution,
        SimulationFaultEvidence? observedEvidence)
    {
        SimulationFaultEvidenceDocument? sourceEvidence =
            _faultReplaySourceEvidence;
        TaskRepositoryDocument? candidate =
            _faultReplayCandidateDocument;
        if (sourceEvidence is null || candidate is null)
        {
            _eventLog.Append(
                "警示",
                "故障重放终态缺少原始证据或候选仓库，未生成审计文件。");
            MaybeScheduleAutomaticFaultEvidenceArchive(observedEvidence);
            return;
        }

        if (_faultReplayAuditSaveInFlight)
        {
            _eventLog.Append(
                "警示",
                "已有故障重放审计正在写入，本次终态未重复排队。");
            MaybeScheduleAutomaticFaultEvidenceArchive(observedEvidence);
            return;
        }

        _faultReplayAuditSaveInFlight = true;
        try
        {
            SimulationFaultReplayAudit audit =
                SimulationFaultReplayAuditFactory.Create(
                    sourceEvidence,
                    candidate,
                    execution,
                    Guid.NewGuid().ToString("N"),
                    observedEvidence);
            string directory = GetFaultReplayAuditDirectory();
            SimulationFaultReplayAuditSaveResult saved =
                await _faultReplayAuditStore.SaveAsync(
                    directory,
                    audit);
            if (IsDisposed)
            {
                return;
            }

            _eventLog.Append(
                "导出",
                $"故障重放审计已保存 · {saved.Path}" +
                $" · ID {audit.AuditId}" +
                $" · {ReplayStatusText(execution.Status)}" +
                $" · tick {execution.ObservedTick?.ToString() ?? "-"}");

            if (observedEvidence is not null
                && audit.ObservedSource is { } observedSource
                && audit.ObservedCode is { } observedCode
                && audit.ObservedTick is { } observedTick
                && audit.ObservedFaultTransitionSequence is { } observedTransition)
            {
                _lastSavedReplayAuditReference =
                    new SimulationFaultReplayAuditReference(
                        audit.AuditId,
                        audit.SchemaVersion,
                        audit.Status,
                        saved.SavedAtUtcTicks,
                        observedSource,
                        observedCode,
                        observedTick,
                        observedTransition);
            }

            MaybeScheduleAutomaticFaultEvidenceArchive(observedEvidence);
        }
        catch (Exception ex)
        {
            if (!IsDisposed)
            {
                _eventLog.Append(
                    "故障",
                    "故障重放审计保存失败 · " +
                    FormatExceptionChain(ex));
            }

            MaybeScheduleAutomaticFaultEvidenceArchive(observedEvidence);
        }
        finally
        {
            _faultReplayAuditSaveInFlight = false;
            if (!IsDisposed)
            {
                UpdateRunControlState();
            }
        }
    }

    private static string GetFaultReplayAuditDirectory()
    {
        string root = Environment.GetFolderPath(
            Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(root))
        {
            root = Path.GetTempPath();
        }

        return Path.Combine(
            root,
            "RcsRobotSimulation",
            "fault-replay-audits");
    }

    private static string ReplayStatusText(
        SimulationFaultReplayExecutionStatus status) =>
        status switch
        {
            SimulationFaultReplayExecutionStatus.Succeeded => "成功",
            SimulationFaultReplayExecutionStatus.DifferentFault => "命中不同故障",
            SimulationFaultReplayExecutionStatus.TimedOut => "超时",
            SimulationFaultReplayExecutionStatus.Stopped => "已停止",
            SimulationFaultReplayExecutionStatus.ObservationFailed =>
                "观察失败",
            SimulationFaultReplayExecutionStatus.HostFaultWithoutEvidence =>
                "宿主故障且无证据",
            _ => "运行中",
        };

    private static string FormatRobotIds(IReadOnlyList<string> robotIds) =>
        robotIds.Count == 0 ? "无" : string.Join(", ", robotIds);

    private void UpdateTimeWindowLeaseStatus(
        TimeWindowLeaseRuntimeSnapshot? leases)
    {
        if (leases is not { Enabled: true })
        {
            _leaseLabel.Visible = false;
            _leaseLabel.Text = string.Empty;
            return;
        }

        string window = leases.EarliestWindowStartTick is { } start &&
                        leases.LatestP95EndTick is { } end
            ? $" · 窗口 {start}..{end}"
            : " · 无活动窗口";
        _leaseLabel.Text =
            $"租约 {leases.ActiveLeaseCount} 活跃" +
            $" · 续签 {leases.RenewedCount:N0}" +
            $" · 冲突 {leases.ConflictRejectionCount:N0}" +
            $" · 暂缓 {leases.DeferredConflictCount:N0}" +
            $" · 最长等待 {leases.MaximumDeferralTicks} tick" +
            window;
        string tooltip =
            $"发放 {leases.IssuedCount:N0} · 撤销 {leases.RevokedCount:N0} · " +
            $"过期 {leases.ExpiredCount:N0} · 消费 {leases.ConsumedCount:N0} · " +
            $"最大版本 {leases.MaximumLeaseVersion} · " +
            $"准入拒绝 {leases.ReservationGateRejectionCount:N0} · " +
            $"前缀截断 {leases.ConflictPrefixTruncationCount:N0} · " +
            $"选择性抢占 {leases.SelectivePriorityPreemptionCount:N0} · " +
            $"联合选路 {leases.JointLeaseAwareRouteSelectionCount:N0} · " +
            $"当前前视 {leases.CurrentEffectiveHorizonCells} · " +
            $"拥塞拍 {leases.ContendedHorizonTickCount:N0} · " +
            $"连续 {leases.CurrentContendedHorizonStreakTicks} · " +
            $"上限触发 {(leases.ContendedHorizonBudgetExhausted ? "是" : "否")} · " +
            $"冷却 {leases.CurrentContendedHorizonCooldownTicks} · " +
            $"冷却阻止 {leases.ContendedHorizonCooldownBlockedTickCount:N0} · " +
            $"进展收缩 {leases.ProgressDrivenHorizonShrinkCount:N0} · " +
            $"进展冲突峰值 {leases.MaxProgressStalledConflictRobotsObserved} · " +
            $"压力退场 {leases.CurrentLeaseSuspendedRobotCount} 当前/" +
            $"{leases.LeaseSuspensionActivationCount:N0} 次 · " +
            $"重入 {leases.LeaseSuspensionReentryCount:N0} · " +
            $"无进展回滚 {leases.LeaseSuspensionEarlyReentryCount:N0} · " +
            $"门禁退场放行 {leases.LeaseSuspensionAdmissionBypassCount:N0} · " +
            $"压力暂缓 {leases.CurrentPressureLeaseDeferredRobotCount} 当前/" +
            $"{leases.MaxPressureLeaseDeferredRobotsObserved} 峰值";
        if (ActiveRobotId is { } robotId)
        {
            RobotTimeWindowLeaseRuntimeSnapshot? robot =
                leases.Robots.FirstOrDefault(candidate =>
                    string.Equals(
                        candidate.RobotId,
                        robotId,
                        StringComparison.Ordinal));
            if (robot is not null)
            {
                tooltip += Environment.NewLine +
                    $"{robot.RobotId}：租约 {robot.ActiveLeaseCount} · " +
                    $"暂缓累计 {robot.DeferredConflictCount} · " +
                    $"连续等待 {robot.CurrentDeferralTicks} tick";
                if (robot.LeaseSuspendedUntilTick is { } suspendedUntil)
                {
                    tooltip += Environment.NewLine +
                        $"压力退场至 Tick {suspendedUntil}";
                }
                if (robot.ActiveConflict is { } conflict)
                {
                    tooltip += Environment.NewLine +
                        $"冲突格 ({conflict.Cell.Row},{conflict.Cell.Column}) · " +
                        $"阻塞 {conflict.BlockingRobotId ?? "无"} · " +
                        $"持续 {Math.Max(0, conflict.ObservedTick - conflict.SinceTick)} tick";
                }
            }
        }
        _leaseLabel.ToolTipText = tooltip;
        _leaseLabel.Visible = true;
    }

    private void UpdateObservedEtaDelayStatus(
        ObservedEtaDelayDiagnostics? diagnostics)
    {
        RobotObservedEtaDelayDiagnostic[] robots =
            diagnostics?.Robots
                .Where(robot => robot.SampleCount > 0)
                .OrderByDescending(robot =>
                    robot.MaximumObservedDelayTicks)
                .ThenBy(robot => robot.RobotId, StringComparer.Ordinal)
                .ToArray() ??
            Array.Empty<RobotObservedEtaDelayDiagnostic>();
        if (robots.Length == 0)
        {
            _etaDelayLabel.Visible = false;
            _etaDelayLabel.Text = string.Empty;
            return;
        }

        long sampleCount = robots.Sum(robot => (long)robot.SampleCount);
        _etaDelayLabel.Text =
            $"ETA 实测偏差 最大 {robots[0].MaximumObservedDelayTicks} tick" +
            $" · 样本 {sampleCount:N0}";
        string tooltip = "按车实测 ETA 延迟";
        if (ActiveRobotId is { } robotId)
        {
            RobotObservedEtaDelayDiagnostic? selected =
                robots.FirstOrDefault(robot =>
                    string.Equals(
                        robot.RobotId,
                        robotId,
                        StringComparison.Ordinal));
            if (selected is not null)
            {
                tooltip += Environment.NewLine +
                    $"{selected.RobotId}：偏置 {selected.DelayBiasTicks} tick · " +
                    $"最近 {selected.LastObservedDelayTicks} · " +
                    $"最大 {selected.MaximumObservedDelayTicks} · " +
                    $"样本 {selected.SampleCount}";
            }
        }
        _etaDelayLabel.ToolTipText = tooltip;
        _etaDelayLabel.Visible = true;
    }

    /// <summary>把当前快照刷到所有视图。切页不会中断刷新，因此在任务页也能看到任务推进。</summary>
    private void RefreshEverything(SortingRuntimeSnapshot runtimeSnapshot)
    {
        FleetSnapshot snapshot = runtimeSnapshot.Fleet;
        UpdateBusyChutes(runtimeSnapshot);

        Dictionary<string, AgvVisualState> visualStates =
            ResolveVisualStates(runtimeSnapshot);
        UpdateHeaderMetrics(runtimeSnapshot, visualStates);
        _canvas.UpdateFleetSnapshot(
            snapshot.Robots,
            visualStates,
            ActiveRobotId,
            snapshot.DeadlockCycle);
        RefreshPathOverlay(snapshot);

        RefreshSidePanel(snapshot, visualStates);
        RefreshStatus(snapshot, visualStates);
        UpdateTimeWindowLeaseStatus(runtimeSnapshot.TimeWindowLeases);
        UpdateObservedEtaDelayStatus(runtimeSnapshot.ObservedEtaDelays);
        UpdateFleetNote();
        UpdatePathPlannerDisplay(runtimeSnapshot.PathPlannerId);
        UpdateCancelTaskState();

        if (_activeView == ViewTasks)
        {
            RefreshTaskTable(runtimeSnapshot);
            RefreshThroughputBar(runtimeSnapshot);
        }

        if (_activeView == ViewStats)
        {
            RefreshStatsIfDue(runtimeSnapshot);
        }

        LogStateChanges(runtimeSnapshot);
        MaybeScheduleAutomaticTaskFlowArchive(runtimeSnapshot);
    }

    private void UpdateHeaderMetrics(
        SortingRuntimeSnapshot runtimeSnapshot,
        IReadOnlyDictionary<string, AgvVisualState> visualStates)
    {
        FleetSnapshot fleet = runtimeSnapshot.Fleet;
        int online = fleet.Robots.Count(robot =>
            robot.HasValidCell &&
            robot.State != DispatchState.ExecutionFailed);
        int idle = visualStates.Count(pair =>
            pair.Value == AgvVisualState.Idle);
        int executingTasks = runtimeSnapshot.Tasks.Count(task =>
            !task.IsTerminal &&
            task.AssignedRobotId is not null);

        _headerMetrics.UpdateMetrics(
            fleet.Robots.Count,
            online,
            idle,
            executingTasks,
            runtimeSnapshot.Tasks.Count,
            fleet.SimulatedSeconds);
    }

    /// <summary>
    /// 收集正在倾倒的格口编号，供地图格口着色与「格口占用」KPI 使用。
    /// </summary>
    /// <remarks>
    /// 只收 <see cref="TaskState.Dropping"/>，不收 <see cref="TaskState.Picking"/>：
    /// 本集合的语义是「哪个<b>格口</b>正在被占用」，上料站不是格口，
    /// 混进来会让「格口占用 2/4」在上料阶段就虚高。
    /// 车身颜色那边的黄色语义更宽（含上货），两处口径不同是刻意的。
    /// </remarks>
    private void UpdateBusyChutes(SortingRuntimeSnapshot runtimeSnapshot)
    {
        _busyChutes.Clear();

        foreach (SortingTaskSnapshot task in runtimeSnapshot.Tasks)
        {
            if (task.State == TaskState.Dropping)
            {
                _busyChutes.Add(task.DropStationId);
            }
        }
    }

    /// <summary>
    /// 把「调度状态 + 任务状态」合并成四种视觉状态。
    /// </summary>
    /// <remarks>
    /// <para>
    /// **必须两路合并，只看一路一定错。** 调度状态（<see cref="DispatchState"/>）描述的是
    /// 「车能不能走」，它没有「任务占用」「站点作业」这两个概念；而那两者是任务状态。
    /// 反过来只看任务状态又分不出「死锁」——任务仍停在「去卸货」，车却卡住了。
    /// </para>
    /// <para>
    /// 优先级：死锁 &gt; 站点作业 &gt; 任务占用 &gt; 空闲。
    /// 死锁最优先是因为它是唯一需要人立刻介入的状态，被别的颜色盖掉就失去意义。
    /// </para>
    /// </remarks>
    private Dictionary<string, AgvVisualState> ResolveVisualStates(
        SortingRuntimeSnapshot runtimeSnapshot)
    {
        ArgumentNullException.ThrowIfNull(runtimeSnapshot);

        // 车队和任务必须来自同一份运行快照。把任务改从 _host.Snapshot 另取，
        // 会让快速刷新时用较新的任务状态解释较旧的车队状态，偶发留下绿色残影。
        FleetSnapshot snapshot = runtimeSnapshot.Fleet;

        // 车 → 它在身的任务。任务表里一台车最多一个非终态任务（MaxTasksPerRobot=1）。
        var taskByRobot =
            new Dictionary<string, SortingTaskSnapshot>(StringComparer.Ordinal);
        foreach (SortingTaskSnapshot task in runtimeSnapshot.Tasks)
        {
            if (task.IsTerminal || task.AssignedRobotId is not { } robotId)
            {
                continue;
            }

            taskByRobot[robotId] = task;
        }

        var states = new Dictionary<string, AgvVisualState>(snapshot.Robots.Count, StringComparer.Ordinal);

        foreach (AgvSnapshot robot in snapshot.Robots)
        {
            // SortingTaskSnapshot 是值类型。GetValueOrDefault 在缺项时会返回
            // 一个 TaskId/机器人绑定均为空的默认结构体，而不会返回 null；
            // 直接传给可空参数会把“无任务”误判成“有任务”。必须显式区分命中。
            SortingTaskSnapshot? task =
                taskByRobot.TryGetValue(
                    robot.RobotId,
                    out SortingTaskSnapshot activeTask)
                    ? activeTask
                    : null;
            states[robot.RobotId] = ResolveVisualState(robot, task);
        }

        return states;
    }

    private static AgvVisualState ResolveVisualState(
        AgvSnapshot robot,
        SortingTaskSnapshot? task)
    {
        // 死锁优先：恢复中与恢复失败都是「这台车已经卡住」，必须红色。
        if (robot.State is DispatchState.Recovering or DispatchState.DeadlockRecoveryFailed)
        {
            return AgvVisualState.Deadlocked;
        }

        if (task is null)
        {
            return AgvVisualState.Idle;
        }

        // 上货与卸货都是「停在站台上做装载动作」，视觉上用同一种颜色：
        // 两者都是任务里的静止作业段，分开上色只会让人以为有两种不同作业，
        // 而实际差别（取货 / 倾倒）已经由车所在站点表达。
        if (task.Value.State is TaskState.Picking or TaskState.Dropping)
        {
            return AgvVisualState.Dropping;
        }

        // 去上货、等待预约、等待让行、去卸货和回流都属于任务占用。
        // 绿色表达“这辆车有任务”，不等同于“这一帧速度大于零”。
        return AgvVisualState.TaskActive;
    }

    private void RefreshSidePanel(FleetSnapshot snapshot, IReadOnlyDictionary<string, AgvVisualState> visualStates)
    {
        foreach (string staleRobotId in _singleRobotEmergencyStops
            .Where(robotId => !snapshot.Robots.Any(robot =>
                string.Equals(
                    robot.RobotId,
                    robotId,
                    StringComparison.Ordinal)))
            .ToArray())
        {
            _singleRobotEmergencyStops.Remove(staleRobotId);
        }

        UpdateSingleRobotEmergencyButton();
        _sidePanelCard.Meta =
            $"{snapshot.Robots.Count} 车 · {_host.Snapshot.Tasks.Count} 任务";
        _sidePanel.SetTabCount(0, snapshot.Robots.Count.ToString());
        _sidePanel.SetTabCount(1, _host.Snapshot.Tasks.Count.ToString());
        _sidePanel.SetTabCount(2, _host.Stations.GetByKind(StationKind.Drop).Count.ToString());

        switch (_sidePanel.SelectedIndex)
        {
            case 0:
                _sidePanel.SelectedKey = ActiveRobotId;
                _sidePanel.SetRows(0, BuildRobotRows(snapshot, visualStates), "暂无车辆");
                break;

            case 1:
                _sidePanel.SetRows(1, BuildTaskRows(), "暂无任务");
                break;

            case 2:
                _sidePanel.SetRows(2, BuildChuteRows(), "暂无格口");
                break;
        }
    }

    /// <summary>
    /// 车辆列表行。状态点颜色取视觉状态色，与地图上的机身色严格一致。
    /// </summary>
    /// <remarks>
    /// 文字仍用调度状态（「申请预约」「等待让行」这类细分），颜色只用四档。
    /// 两者刻意不同：颜色负责「一眼分辨大类」，文字负责「同一大类里到底卡在哪一步」。
    /// </remarks>
    private IReadOnlyList<SidePanel.RowModel> BuildRobotRows(
        FleetSnapshot snapshot,
        IReadOnlyDictionary<string, AgvVisualState> visualStates)
    {
        var rows = new List<SidePanel.RowModel>(snapshot.Robots.Count);
        double secondsPerTick = snapshot.TickCount > 0
            ? snapshot.SimulatedSeconds / snapshot.TickCount
            : 0.0;

        foreach (AgvSnapshot robot in snapshot.Robots)
        {
            bool emergencyStopped =
                _singleRobotEmergencyStops.Contains(robot.RobotId);
            string stateText = emergencyStopped
                ? "急停锁定"
                : StateText(robot.State);
            AgvVisualState visual = visualStates.TryGetValue(robot.RobotId, out AgvVisualState v)
                ? v
                : AgvVisualState.Idle;
            Color stateColor = emergencyStopped
                ? UiTheme.StateFault
                : VisualStateColor(visual);

            string sub = emergencyStopped
                ? "已锁定 · 等待人工恢复"
                : BuildRobotSubText(
                    robot,
                    snapshot.TickCount,
                    secondsPerTick);

            rows.Add(new SidePanel.RowModel(
                robot.RobotId,
                sub,
                stateColor,
                $"{robot.RobotId}|{stateText}|{sub}")
            {
                Key = robot.RobotId,
                Badge = stateText,
            });
        }

        return rows;
    }

    private static string BuildRobotSubText(
        AgvSnapshot robot,
        long currentTick,
        double secondsPerTick)
    {
        if (robot.DeadlockRetreatTarget is { } retreatTarget)
        {
            string step = robot.DeadlockRetreatStep is { } stepCell
                ? $"下一步 ({stepCell.Row}, {stepCell.Column})"
                : "下一步未解析";
            string reason = robot.DeadlockVictimReason ?? "旧快照未记录原因";
            if (reason.Length > 160)
            {
                reason = reason[..159] + "…";
            }

            return
                $"死锁退让 → ({retreatTarget.Row}, {retreatTarget.Column}) · " +
                $"{step} · {reason}";
        }

        if (robot.WaitingForRobotId is not null ||
            robot.WaitingSinceTick >= 0 ||
            robot.BlockedCell is not null)
        {
            var parts = new List<string>(4);
            if (robot.WaitingForRobotId is { } blocker)
            {
                parts.Add($"等待 {blocker}");
            }
            else if (robot.WaitingSinceTick >= 0)
            {
                parts.Add("等待前方资源");
            }
            else
            {
                parts.Add("阻塞观察");
            }

            if (robot.WaitingSinceTick >= 0)
            {
                parts.Add(FormatTickDuration(
                    robot.WaitingSinceTick,
                    currentTick,
                    secondsPerTick));
            }

            if (robot.BlockedCell is { } blocked)
            {
                parts.Add($"阻塞格 ({blocked.Row}, {blocked.Column})");
            }

            if (robot.BlockedSinceTick >= 0 &&
                robot.BlockedSinceTick != robot.WaitingSinceTick)
            {
                parts.Add("阻塞 " + FormatTickDuration(
                    robot.BlockedSinceTick,
                    currentTick,
                    secondsPerTick));
            }

            return string.Join(" · ", parts);
        }

        if (robot.ExecutionRetryExhausted)
        {
            string code = robot.ExecutionOutcome?.Code ?? "未知";
            return $"执行重试已耗尽 · {code} · " +
                $"{robot.ExecutionRetryCount} 次";
        }

        return robot.GoalCell is { } goal
            ? $"→ ({goal.Row}, {goal.Column}) · {robot.SpeedMps:0.00} m/s"
            : $"待命 · {robot.SpeedMps:0.00} m/s";
    }

    private static string FormatTickDuration(
        long startTick,
        long currentTick,
        double secondsPerTick)
    {
        if (startTick < 0 || currentTick < startTick)
        {
            return "计时未知";
        }

        if (!double.IsFinite(secondsPerTick) || secondsPerTick <= 0.0)
        {
            return $"自 tick {startTick}";
        }

        double seconds =
            (currentTick - startTick) * secondsPerTick;
        return seconds >= 60.0
            ? $"{seconds / 60.0:0.0} min"
            : $"{seconds:0.0} s";
    }

    private IReadOnlyList<SidePanel.RowModel> BuildTaskRows()
    {
        var rows = new List<SidePanel.RowModel>();

        foreach (SortingTaskSnapshot task in _host.Snapshot.Tasks)
        {
            string stateText = TaskStateText.Describe(task.State);
            Color stateColor = TaskStateColor(task.State);

            string sub = task.AssignedRobotId is { } robot
                ? $"{task.PickupStationId} → {task.DropStationId} · {robot}"
                : $"{task.PickupStationId} → {task.DropStationId} · 待派车";

            rows.Add(new SidePanel.RowModel(
                task.TaskId,
                sub,
                stateColor,
                $"{task.TaskId}|{stateText}|{sub}")
            {
                Badge = stateText,
            });
        }

        return rows;
    }

    private IReadOnlyList<SidePanel.RowModel> BuildChuteRows()
    {
        var rows = new List<SidePanel.RowModel>();

        foreach (Station chute in _host.Stations.GetByKind(StationKind.Drop))
        {
            bool busy = _busyChutes.Contains(chute.Id);
            string stateText = busy ? "倾倒中" : "空闲";

            rows.Add(new SidePanel.RowModel(
                chute.Id,
                $"格 ({chute.Cell.Row}, {chute.Cell.Column}) · 停留 {chute.DwellSeconds:0.0} s",
                busy ? UiTheme.Accent : UiTheme.StateMoving,
                $"{chute.Id}|{stateText}")
            {
                Badge = stateText,
            });
        }

        return rows;
    }

    private void RefreshTaskTable(SortingRuntimeSnapshot runtimeSnapshot)
    {
        FleetSnapshot snapshot = runtimeSnapshot.Fleet;
        var rows = new List<TaskRowModel>(runtimeSnapshot.Tasks.Count);

        foreach (SortingTaskSnapshot task in runtimeSnapshot.Tasks)
        {
            if (!MatchesTaskFilter(task))
            {
                continue;
            }

            double elapsed = task.FinishedSeconds is { } finished
                ? finished - task.CreatedSeconds
                : snapshot.SimulatedSeconds - task.CreatedSeconds;
            (string? FailureText, string? FailureDetail) failure =
                DescribeTaskFailure(task);

            rows.Add(new TaskRowModel(
                task.TaskId,
                TaskStateText.Describe(task.State),
                task.PickupStationId,
                task.DropStationId,
                task.AssignedRobotId,
                Math.Max(elapsed, 0.0),
                task.CycleSeconds,
                TaskStateColor(task.State),
                task.IsTerminal,
                failure.FailureText,
                failure.FailureDetail));
        }

        string emptyText = _taskFilter == TaskFilter.All && _taskSearchText.Length == 0
            ? BuildTaskEmptyText()
            : "没有匹配当前筛选条件的任务";
        _taskTable.UpdateTasks(
            rows,
            row => row.IsTerminal ? row.CycleText : $"{row.ElapsedSeconds:0.0} s",
            emptyText);
        _selectedTaskId = _taskTable.SelectedTaskId;
        UpdateCancelTaskState();
    }

    private static (string? FailureText, string? FailureDetail)
        DescribeTaskFailure(SortingTaskSnapshot task)
    {
        var labels = new List<string>();
        var details = new List<string>();
        if (task.FailureCode is { } taskCode)
        {
            string label = task.State == TaskState.Failed
                ? "失败"
                : "最近失败";
            labels.Add($"{label} {taskCode}");
            details.Add(
                $"任务 {taskCode} · {task.FailureDetail ?? "无详情"}");
        }

        if (task.ExecutionFailureCode is { } executionCode)
        {
            labels.Add($"执行失败 {executionCode}");
            details.Add(
                $"执行 {executionCode} · " +
                $"{task.ExecutionFailureDetail ?? "无详情"}");
        }

        return labels.Count == 0
            ? (null, null)
            : (string.Join(" / ", labels), string.Join(Environment.NewLine, details));
    }

    private string BuildTaskEmptyText()
    {
        if (_autoIssueCheck.Checked)
        {
            return _runControl.IsActive
                ? "自动补单已开启 · 等待首条模拟任务派发"
                : "自动补单已开启 · 点击顶部“开始仿真”后自动派发任务";
        }

        return _runControl.IsActive
            ? "暂无任务 · 点击“派发模拟任务”创建一条模拟任务"
            : "仿真未运行 · 请先点击顶部“开始仿真”，再派发模拟任务";
    }

    private bool MatchesTaskFilter(SortingTaskSnapshot task)
    {
        bool matchesState = _taskFilter switch
        {
            TaskFilter.Active => !task.IsTerminal,
            TaskFilter.Completed => task.State == TaskState.Completed,
            TaskFilter.Exceptional => task.State is TaskState.Failed or TaskState.Cancelled,
            _ => true,
        };

        if (!matchesState || _taskSearchText.Length == 0)
        {
            return matchesState;
        }

        return task.TaskId.Contains(_taskSearchText, StringComparison.OrdinalIgnoreCase)
            || task.PickupStationId.Contains(_taskSearchText, StringComparison.OrdinalIgnoreCase)
            || task.DropStationId.Contains(_taskSearchText, StringComparison.OrdinalIgnoreCase)
            || (task.AssignedRobotId?.Contains(_taskSearchText, StringComparison.OrdinalIgnoreCase) ?? false);
    }

    /// <summary>取消按钮只在当前选中任务仍可取消时启用，避免无意义点击。</summary>
    private void UpdateCancelTaskState()
    {
        SortingTaskSnapshot? selected = _selectedTaskId is { } taskId
            ? _host.Snapshot.Tasks.FirstOrDefault(task => task.TaskId == taskId)
            : null;

        bool canCancel =
            !_taskCancelInFlight &&
            _runControl.IsActive &&
            selected is { IsTerminal: false };
        _cancelTaskButton.Enabled = canCancel;
        _cancelTaskButton.Variant = canCancel
            ? UiButtonVariant.Danger
            : UiButtonVariant.Secondary;
        if (selected is null)
        {
            _selectedTaskId = null;
        }
    }

    private void RefreshThroughputBar(SortingRuntimeSnapshot runtimeSnapshot)
    {
        MetricsSnapshot metrics = runtimeSnapshot.Metrics;
        int completed = RequireNonNegativeIntMetric(
            metrics,
            MetricRegistry.CompletedTasksId);
        int failed = RequireNonNegativeIntMetric(
            metrics,
            MetricRegistry.FailedTasksId);
        int cancelled = RequireNonNegativeIntMetric(
            metrics,
            MetricRegistry.CancelledTasksId);
        double throughput = RequireNonNegativeFiniteMetric(
            metrics,
            MetricRegistry.ThroughputId);
        MetricSample cycle = RequireCycleMetric(metrics);

        _throughputLabel.Text =
            $"完成 {completed} · 失败 {failed} · 取消 {cancelled}   " +
            $"{throughput:0.0} 单/min · " +
            $"平均周期 {(cycle.Value is { } average ? $"{average:0.0} s" : "—")}";
    }

    private void RefreshStats(SortingRuntimeSnapshot runtimeSnapshot)
    {
        _nextStatsRefreshAt =
            Environment.TickCount64 + StatsRefreshIntervalMs;

        try
        {
            RefreshStatsCore(runtimeSnapshot);
            _lastStatsFailureMessage = null;
        }
        catch (Exception ex)
        {
            ShowStatsUnavailable(ex);
        }
    }

    private void RefreshStatsIfDue(SortingRuntimeSnapshot runtimeSnapshot)
    {
        if (Environment.TickCount64 < _nextStatsRefreshAt)
        {
            return;
        }

        RefreshStats(runtimeSnapshot);
    }

    private static void SetLabelContent(
        Label label,
        string text,
        string accessibleName)
    {
        if (!string.Equals(
                label.Text,
                text,
                StringComparison.Ordinal))
        {
            label.Text = text;
        }

        if (!string.Equals(
                label.AccessibleName,
                accessibleName,
                StringComparison.Ordinal))
        {
            label.AccessibleName = accessibleName;
        }
    }

    private void RefreshStatsCore(SortingRuntimeSnapshot runtimeSnapshot)
    {
        MetricsSnapshot metrics = runtimeSnapshot.Metrics;
        int completed = RequireNonNegativeIntMetric(
            metrics,
            MetricRegistry.CompletedTasksId);
        int failed = RequireNonNegativeIntMetric(
            metrics,
            MetricRegistry.FailedTasksId);
        int cancelled = RequireNonNegativeIntMetric(
            metrics,
            MetricRegistry.CancelledTasksId);
        double throughput = RequireNonNegativeFiniteMetric(
            metrics,
            MetricRegistry.ThroughputId);
        MetricSample cycle = RequireCycleMetric(metrics);
        int deadlockRecoveries =
            RequireNonNegativeIntMetric(
                metrics,
                MetricRegistry.DeadlockRecoveryId);
        int preparedPaths =
            RequireNonNegativeIntMetric(
                metrics,
                MetricRegistry.PreparedPathId);
        int acceptedPreparedPaths =
            RequireNonNegativeIntMetric(
                metrics,
                MetricRegistry.PreparedPathAcceptedId);
        int rejectedPreparedPaths =
            RequireNonNegativeIntMetric(
                metrics,
                MetricRegistry.PreparedPathRejectedId);
        int frontierPlans =
            RequireNonNegativeIntMetric(
                metrics,
                MetricRegistry.FrontierPathPlanningId);
        int acceptedFrontierPlans =
            RequireNonNegativeIntMetric(
                metrics,
                MetricRegistry.FrontierPathAcceptedId);
        int maximumReservedPathCells =
            RequireNonNegativeIntMetric(
                metrics,
                MetricRegistry.MaximumReservedPathCellsId);
        MetricSample recoveryP50 =
            metrics.GetRequiredSample(
                MetricRegistry.RecoveryDurationP50Id);
        MetricSample recoveryP95 =
            metrics.GetRequiredSample(
                MetricRegistry.RecoveryDurationP95Id);
        MetricSample recoveryReentryRate =
            metrics.GetRequiredSample(
                MetricRegistry.RecoveryReentryRateId);

        _statOverview.Update(
            completed,
            throughput,
            failed,
            cancelled,
            cycle,
            deadlockRecoveries);

        string attribution =
            $"handoff 路径：准备 {preparedPaths} · 采用 {acceptedPreparedPaths} · " +
            $"回退 {rejectedPreparedPaths}    执行前沿：规划 {frontierPlans} · " +
            $"采用 {acceptedFrontierPlans}    最大预约：{maximumReservedPathCells} 格";
        string recoveryAttribution =
            $"死锁恢复：P50 " +
            $"{(recoveryP50.Value is { } p50 ? $"{p50:0} tick" : "—")} · " +
            $"P95 " +
            $"{(recoveryP95.Value is { } p95 ? $"{p95:0} tick" : "—")} · " +
            $"重入 " +
            $"{(recoveryReentryRate.Value is { } reentry ? $"{reentry:0.0}%" : "—")}";
        string statsText =
            attribution + Environment.NewLine + recoveryAttribution;
        SetLabelContent(
            _pathPlanningAttribution,
            statsText,
            $"执行与规划归因：{attribution}；{recoveryAttribution}");

        RefreshThroughputChart(runtimeSnapshot);
        RefreshChuteFlow(runtimeSnapshot);
    }

    private void ShowStatsUnavailable(Exception exception)
    {
        const string message = "统计快照不可用";
        _statOverview.ShowUnavailable(message);
        SetLabelContent(_pathPlanningAttribution, message, message);
        _throughputChart.SetEmptyText(message);
        _throughputChart.SetBars(Array.Empty<BarChart.Bar>());
        _throughputEmptyHint.Text = message;
        _throughputEmptyHint.AccessibleName = message;
        _throughputEmptyHint.Visible = true;
        _chuteFlowList.SetRows(
            0,
            Array.Empty<SidePanel.RowModel>(),
            message);

        string detail = $"{exception.GetType().Name}: {exception.Message}";
        if (!string.Equals(
                _lastStatsFailureMessage,
                detail,
                StringComparison.Ordinal))
        {
            _eventLog.Append("系统", $"统计页刷新失败 · {detail}");
            _lastStatsFailureMessage = detail;
        }
    }

    private static int RequireNonNegativeIntMetric(
        MetricsSnapshot metrics,
        string metricId)
    {
        double value = metrics.GetRequiredValue(metricId);
        if (!double.IsFinite(value)
            || value < 0.0
            || value > int.MaxValue
            || value != Math.Truncate(value))
        {
            throw new InvalidOperationException(
                $"指标 {metricId} 不是可展示的非负整数。");
        }

        return (int)value;
    }

    private static double RequireNonNegativeFiniteMetric(
        MetricsSnapshot metrics,
        string metricId)
    {
        double value = metrics.GetRequiredValue(metricId);
        if (!double.IsFinite(value) || value < 0.0)
        {
            throw new InvalidOperationException(
                $"指标 {metricId} 不是非负有限数值。");
        }

        return value;
    }

    private static MetricSample RequireCycleMetric(MetricsSnapshot metrics)
    {
        MetricSample cycle =
            metrics.GetRequiredSample(MetricRegistry.AverageCycleId);
        if (cycle.SampleCount < 0
            || cycle.Value is { } average &&
                (!double.IsFinite(average) || average < 0.0))
        {
            throw new InvalidOperationException(
                "平均周期指标包含非法值或样本数。");
        }

        return cycle;
    }

    private void RefreshThroughputChart(SortingRuntimeSnapshot runtimeSnapshot)
    {
        ThroughputBucketSnapshot[] sourceBuckets =
            runtimeSnapshot.Metrics.ThroughputBuckets
                .OrderBy(value => value.BucketStartSimTime)
                .ToArray();
        var bars = new List<BarChart.Bar>(ThroughputBucketCount);
        if (sourceBuckets.Length > 0)
        {
            double interval = sourceBuckets[0].WidthSeconds;
            double latestStart =
                sourceBuckets[^1].BucketStartSimTime;
            var valuesByStart =
                sourceBuckets.ToDictionary(
                    bucket => bucket.BucketStartSimTime,
                    bucket => bucket.CompletedTasks);
            for (int index = 0;
                 index < ThroughputBucketCount;
                 index++)
            {
                double start =
                    latestStart -
                    ((ThroughputBucketCount - 1 - index) * interval);
                bool exists = start >= -1e-9;
                string label = exists ? $"{start:0}" : "—";
                int completed = exists &&
                    valuesByStart.TryGetValue(
                        Math.Max(start, 0.0),
                        out int value)
                    ? value
                    : 0;
                bars.Add(new BarChart.Bar(
                    label,
                    completed,
                    UiTheme.Accent));
            }
        }

        // 固定保留完整统计窗口，早期只有少数区间可计算时用占位槽，
        // 避免两根柱子被自动拉满整张图而失去横向时间尺度。
        bool hasData = bars.Any(bar => bar.Value > 0);
        _throughputEmptyHint.Text = ThroughputEmptyHintText;
        _throughputEmptyHint.AccessibleName = "暂无完成记录";
        _throughputChart.SetEmptyText(ThroughputEmptyHintText);
        _throughputEmptyHint.Visible = !hasData;
        _throughputChart.SetBars(hasData ? bars : Array.Empty<BarChart.Bar>());
    }

    private void RefreshChuteFlow(SortingRuntimeSnapshot runtimeSnapshot)
    {
        // 每个格口累计接收了多少单，是「分流是否均衡」的唯一可观察证据。
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (Station chute in _host.Stations.GetByKind(StationKind.Drop))
        {
            counts[chute.Id] = 0;
        }

        foreach (SortingTaskSnapshot task in runtimeSnapshot.Tasks)
        {
            if (task.DropCompletedSeconds is not null &&
                counts.ContainsKey(task.DropStationId))
            {
                counts[task.DropStationId]++;
            }
        }

        int total = counts.Values.Sum();

        var rows = new List<SidePanel.RowModel>(counts.Count);
        foreach ((string chuteId, int count) in counts.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            string share = total > 0 ? $"{count * 100.0 / total:0}%" : "—";
            rows.Add(new SidePanel.RowModel(
                $"{chuteId} · {count} 单",
                $"占比 {share} · {(count > 0 ? "已分流" : "无任务")}",
                count > 0 ? UiTheme.Accent : UiTheme.TextMuted,
                $"{chuteId}|{count}"));
        }

        _chuteFlowList.SetRows(0, rows, "暂无格口数据");
    }

    private void RefreshStatus(FleetSnapshot snapshot, IReadOnlyDictionary<string, AgvVisualState> visualStates)
    {
        int openTasks = _host.Snapshot.Tasks.Count(t => !t.IsTerminal);
        _taskLabel.Text = $"分拣任务 {openTasks} 进行中 / {_host.Snapshot.Tasks.Count} 总计";
        string runStateText = _runControl.State switch
        {
            SimulationRunState.Running => "运行中",
            SimulationRunState.Paused => "已暂停",
            SimulationRunState.Stepping => "单步中",
            SimulationRunState.Stopping => "停止中",
            SimulationRunState.Faulted => "故障",
            _ => "未运行",
        };
        _clockLabel.Text = $"仿真 {snapshot.SimulatedSeconds:0.0} s · {_speedMultiplier}× · {runStateText}";

        AgvSnapshot? active = ActiveRobotId is { } activeId
            ? snapshot.Robots.FirstOrDefault(r => r.RobotId == activeId)
            : null;

        if (active is { } robot)
        {
            string stateText = StateText(robot.State);
            string executionSuffix = robot.ExecutionOutcome switch
            {
                { Kind: PathExecutionOutcomeKind.Failed } outcome =>
                    $" · 执行失败 {NormalizeExecutionCode(outcome.Code)}",
                { Kind: PathExecutionOutcomeKind.Rejected } outcome =>
                    $" · 指令被拒绝 {NormalizeExecutionCode(outcome.Code)}",
                _ => string.Empty,
            };
            string cellText = robot.ValidCell is { } cell
                ? $"格({cell.Row}, {cell.Column})"
                : "格 —（位姿无效）";
            _robotLabel.Text =
                $"机器人 {robot.RobotId} · {stateText} · {cellText} · " +
                $"朝向 {Pose2D.ToNormalizedDegrees(robot.Pose.ThetaRadians):0}° · 速度 {robot.SpeedMps:0.00} m/s" +
                executionSuffix;

            AgvVisualState visual = visualStates.TryGetValue(robot.RobotId, out AgvVisualState v)
                ? v
                : AgvVisualState.Idle;
            _robotLabel.ForeColor = VisualStateColor(visual);
        }

        _zoomLabel.Text = $"缩放 {_canvas.Zoom:0.00}×";
    }

    /// <summary>把「车刚换了状态 / 任务刚完成 / 出现死锁」写进事件流，按标记去重。</summary>
    private void LogStateChanges(SortingRuntimeSnapshot runtimeSnapshot)
    {
        FleetSnapshot snapshot = runtimeSnapshot.Fleet;
        foreach (ObservedExecutionFailure observed in
                 _executionFailures.Observe(snapshot.Robots))
        {
            string detail = string.IsNullOrWhiteSpace(observed.Outcome.Reason)
                ? "执行层未提供详情"
                : observed.Outcome.Reason;
            string code = NormalizeExecutionCode(observed.Outcome.Code);
            if (observed.Outcome.Kind == PathExecutionOutcomeKind.Failed)
            {
                _eventLog.Append(
                    "故障",
                    $"{observed.RobotId} 执行失败 · {code} · {detail}");
            }
            else
            {
                _eventLog.Append(
                    "警示",
                    $"{observed.RobotId} 指令被拒绝 · {code} · {detail}");
            }
        }

        var marker = new System.Text.StringBuilder();
        foreach (AgvSnapshot robot in snapshot.Robots)
        {
            marker.Append(robot.RobotId).Append(':').Append(robot.State).Append('|');
        }

        string current = marker.ToString();
        if (current == _lastFleetMarker)
        {
            return;
        }

        _lastFleetMarker = current;

        foreach (AgvSnapshot robot in snapshot.Robots)
        {
            if (robot.State == DispatchState.Recovering)
            {
                _eventLog.Append("警示", $"{robot.RobotId} 死锁恢复中 · 退回上一安全格让行");
            }
            else if (robot.State == DispatchState.DeadlockRecoveryFailed)
            {
                _eventLog.Append("故障", $"{robot.RobotId} 死锁恢复失败 · 已停机并释放预约");
            }
        }
    }

    private static string NormalizeExecutionCode(string? code) =>
        string.IsNullOrWhiteSpace(code) ? "EXEC_FAILED" : code;

    private sealed class MapLayerMenuColors : ProfessionalColorTable
    {
        public override Color MenuItemSelected => UiTheme.AccentSoft;

        public override Color MenuItemBorder => UiTheme.AccentLine;

        public override Color ToolStripDropDownBackground => UiTheme.Card;

        public override Color ImageMarginGradientBegin => UiTheme.Card;

        public override Color ImageMarginGradientMiddle => UiTheme.Card;

        public override Color ImageMarginGradientEnd => UiTheme.Card;
    }

    /// <summary>把画布上的路线同步成「全车队各自的规划路线」。</summary>
    /// <remarks>
    /// <para>
    /// **画的是 <see cref="AgvSnapshot.RemainingPath"/>，不是 <c>ReservedPath</c>。**
    /// 后者是交通层已授予的那一小段（通常只有一两格），拿它当「路线规划」画出来，
    /// 多车场景下几乎每台车都只有一格甚至空白，看上去就是「只有一台车有路线」。
    /// 用户要看的是规划层的完整计划，所以这里取引擎的既定路线。
    /// </para>
    /// <para>
    /// **必须逐车收集，不能只取第一台。** 早前实现取 <c>snapshot.Robots[0]</c> 再交给单条路径的接口，
    /// 多车场景下表现为「只有一台车有路线」——其实是每帧都在重画同一台车。
    /// </para>
    /// </remarks>
    private void RefreshPathOverlay(FleetSnapshot snapshot)
    {
        var paths = new Dictionary<string, IReadOnlyList<GridPosition>>(snapshot.Robots.Count, StringComparer.Ordinal);
        var goals = new Dictionary<string, GridPosition>(snapshot.Robots.Count, StringComparer.Ordinal);

        foreach (AgvSnapshot robot in snapshot.Robots)
        {
            // 人工直连的真实轨迹是一条连续直线，不是预约格的折线。
            // ReservedPath 还含斜穿时用于车体保护的侧格，画成路线会出现来回折返。
            if (robot.State == DispatchState.ManualDirect &&
                robot.ManualDirectTarget is not null)
            {
                continue;
            }

            // 只画引擎确认的格路径。ReservedPath 是交通占用集合，既可能包含斜穿
            // 保护的侧格，也不代表底盘实际运动轨迹，不能作为路线回退。
            if (robot.RemainingPath is not { Count: > 0 } path)
            {
                // 没有路线的车不参与绘制：给它画一条空线或只画目的地，
                // 会让人误以为它在等一个走不到的地方。
                continue;
            }

            paths[robot.RobotId] = path;

            if (robot.GoalCell is { } goal)
            {
                goals[robot.RobotId] = goal;
            }
        }

        _canvas.UpdateFleetPaths(paths, goals);
    }

    // ---------------------------------------------------------------- 文案映射

    private static string StateText(DispatchState state) => state switch
    {
        DispatchState.Idle => "空闲",
        DispatchState.AwaitingReservation => "申请预约",
        DispatchState.Executing => "移动中",
        DispatchState.Waiting => "等待让行",
        DispatchState.Arrived => "已到达",
        DispatchState.Recovering => "恢复中",
        DispatchState.ManualDirect => "人工直连",
        DispatchState.DeadlockRecoveryFailed => "恢复失败",
        DispatchState.ExecutionFailed => "执行失败",
        _ => state.ToString(),
    };

    private static Color StateColor(DispatchState state) => state switch
    {
        DispatchState.Idle => UiTheme.StateIdle,
        DispatchState.AwaitingReservation or DispatchState.Executing => UiTheme.StateMoving,
        DispatchState.Waiting => UiTheme.StateWarn,
        DispatchState.Arrived => UiTheme.StateMoving,
        DispatchState.Recovering => UiTheme.StateWarn,

        // 人工直连用强调色：它与自动调度是两条通道，配色上也要能区分，
        // 否则操作者看不出"这台车是我手动拽过去的"还是"调度器派它去的"。
        DispatchState.ManualDirect => UiTheme.Accent,
        DispatchState.DeadlockRecoveryFailed => UiTheme.StateFault,
        DispatchState.ExecutionFailed => UiTheme.StateFault,
        _ => UiTheme.TextMuted,
    };

    private static Color TaskStateColor(TaskState state) => state switch
    {
        TaskState.Created => UiTheme.TextMuted,
        TaskState.Assigned or TaskState.ToPickup or TaskState.ToDrop or TaskState.Returning => UiTheme.AccentText,
        TaskState.AwaitingReassignment => UiTheme.StateWarn,
        TaskState.Picking or TaskState.Dropping =>
            UiTheme.StateDroppingText,
        TaskState.Completed => UiTheme.AgvCarrying,
        TaskState.Failed => UiTheme.AgvDeadlocked,
        TaskState.Cancelled => UiTheme.TextMuted,
        _ => UiTheme.TextMuted,
    };

    /// <summary>视觉状态对应的颜色。图例、右侧列表、状态栏、地图共用这一处映射。</summary>
    private static Color VisualStateColor(AgvVisualState state) => state switch
    {
        AgvVisualState.Idle => UiTheme.AgvIdle,
        AgvVisualState.TaskActive => UiTheme.AgvCarrying,
        AgvVisualState.Dropping => UiTheme.StateDroppingText,
        AgvVisualState.Deadlocked => UiTheme.AgvDeadlocked,
        _ => UiTheme.TextMuted,
    };

    // ---------------------------------------------------------------- 状态栏与提示

    private const string MonitorHintText =
        "空格+左键设目的地 · 操控切格网/自由 · W 前进 · A/D 按住连续转向/短按最少15° · 1/2/3 切运动预设";

    private const string MonitorHintTextCompact =
        "空格+左键设目的地 · 操控切模式 · W 前进 · A/D 连续转向/短按15°";

    private const string MonitorHintTextNarrow =
        "空格+左键设点 · W/A/D 控车";

    private void UpdateHintText()
    {
        if (_hintLabel.Width <= 0)
        {
            return;
        }

        if (_mapImportRequired)
        {
            _hintLabel.Text =
                "请先在设置页导入 RCS JSON 地图 · 导入成功后才可进入监控与仿真";
            return;
        }

        if (_runControl.State == SimulationRunState.Faulted)
        {
            string reason =
                _host.InvariantViolation?.Code ??
                _host.Fault?.GetType().Name ??
                "UNKNOWN";
            SimulationFaultEvidence? evidence = _host.FaultEvidence;
            string audit = evidence is null
                ? string.Empty
                : $" · tick {evidence.TickCount}" +
                  $" · 机器人 {FormatRobotIds(evidence.RobotIds)}" +
                  $" · 迁移 #{evidence.FaultTransitionSequence}";
            _hintLabel.Text =
                $"仿真已停止 · {reason}{audit} · 点击故障按钮人工复位并重建场景";
            return;
        }

        if (_faultReplayExecution is { IsTerminal: true } completedReplay
            && _runControl.IsStopped)
        {
            _hintLabel.Text = completedReplay.Summary;
            return;
        }

        if (_faultReplayExecution is { IsTerminal: false } activeReplay)
        {
            string controls = _runControl.State ==
                    SimulationRunState.Paused
                ? "可继续、单步或停止"
                : "可暂停或停止";
            _hintLabel.Text =
                activeReplay.Summary +
                $" · 当前 tick {_host.Snapshot.Fleet.TickCount}" +
                $" · {controls}";
            return;
        }

        if (_runControl.IsStopped && _postResetNotice is not null)
        {
            _hintLabel.Text = _postResetNotice;
            return;
        }

        (string fullText, string compactText, string narrowText) = _activeView switch
        {
            ViewTasks => (
                "先开始仿真再派发模拟任务 · 选择未完成任务后可取消",
                "开始仿真后派发任务 · 选择任务后可取消",
                "先开始仿真 · 再派发任务"),
            ViewStats => (
                "按 30 s 仿真时间统计 · 完成、失败、取消与死锁恢复口径见卡片说明",
                "按 30 s 仿真时间统计",
                "30 s 统计区间"),
            ViewWes => (
                "WES 页面只通过本机 HTTP/TCP/UDP 协议联调 · 不直接访问仿真状态",
                "WES 仅通过本机协议联调",
                "WES 协议联调"),
            ViewSettings => (
                "设置即时生效 · 切换场地会重建场景并清空任务与统计",
                "设置即时生效 · 切换场地会清空运行数据",
                "设置即时生效"),
            _ => (
                MonitorHintText,
                MonitorHintTextCompact,
                MonitorHintTextNarrow),
        };

        Size full = TextRenderer.MeasureText(fullText, _hintLabel.Font);
        Size compact = TextRenderer.MeasureText(compactText, _hintLabel.Font);
        string target = full.Width <= _hintLabel.Width
            ? fullText
            : compact.Width <= _hintLabel.Width
                ? compactText
                : narrowText;

        if (_hintLabel.Text != target)
        {
            _hintLabel.Text = target;
        }
    }

    private void UpdateViewStatus() => _zoomLabel.Text = $"缩放 {_canvas.Zoom:0.00}×";

    private void UpdateCursorStatus(GridCellEventArgs e)
    {
        _cursorLabel.Text = e.Cell is { } cell
            ? $"网格 ({cell.Row}, {cell.Column})"
            : "网格 —";
    }

    private bool IsCurrentScene(long sceneGeneration) =>
        !IsDisposed && sceneGeneration == _sceneGeneration;

    private bool TryBeginMapFileOperation()
    {
        if (IsDisposed || _mapFileOperationInFlight)
        {
            return false;
        }

        _mapFileOperationInFlight = true;
        _openMapButton.Enabled = false;
        _saveMapButton.Enabled = false;
        UseWaitCursor = true;
        return true;
    }

    private void EndMapFileOperation()
    {
        _mapFileOperationInFlight = false;
        if (IsDisposed)
        {
            return;
        }

        UpdateMapImportGateControls();
        UseWaitCursor = false;
    }

    private void AppendStartupLog()
    {
        _eventLog.Append(
            "系统",
            $"启动 · 场地 {_host.Map.Rows}×{_host.Map.Columns} · 单格 {_host.Map.CellSizeMeters:0.00} m · " +
            $"站点 {_host.Stations.Count} 个 · 车辆 {_host.Snapshot.Fleet.Robots.Count} 台");

        _eventLog.Append(
            "系统",
            $"上料 {_host.Stations.GetByKind(StationKind.Pickup).Count} 个 · " +
            $"格口 {_host.Stations.GetByKind(StationKind.Drop).Count} 个 · " +
            $"待命位 {_host.StandbyCells.Count} 个");

        _eventLog.Append(
            "系统",
            $"场景装载完成 · 尚未运行 · 默认手动控制；自动补单间隔 {SortingScenario.TaskIssueIntervalSeconds:0} s");

        UpdateRunControlState();
    }

    // ---------------------------------------------------------------- 按钮样式

    private static void StylePrimaryButton(UiButton button, string text, int designWidth)
    {
        ApplyButtonBase(button, text, designWidth);
        button.Variant = UiButtonVariant.Primary;
    }

    private static void StyleGhostButton(UiButton button, string text, int designWidth)
    {
        ApplyButtonBase(button, text, designWidth);
        button.Variant = UiButtonVariant.Secondary;
    }

    private static void StylePositiveButton(UiButton button, string text, int designWidth)
    {
        ApplyButtonBase(button, text, designWidth);
        button.Variant = UiButtonVariant.Positive;
    }

    private static void StyleDangerButton(UiButton button, string text, int designWidth)
    {
        ApplyButtonBase(button, text, designWidth);
        button.Variant = UiButtonVariant.Danger;
    }

    /// <summary>
    /// 按钮公共尺寸。宽度取「设计宽度」与「实测文字宽 + 内边距」的较大者。
    /// </summary>
    /// <remarks>
    /// 不能只按设计宽度定死：设计宽度是 96 DPI 下的估值，而字号以磅为单位、
    /// 会随 DPI 放大。144 DPI 下 84px 的设计宽度装不下四个字，
    /// 实际会被截成三个字半。按实测文字宽取大者，才能在任意 DPI 下都不截断。
    /// </remarks>
    private static void ApplyButtonBase(UiButton button, string text, int designWidth)
    {
        button.Text = text;
        button.Font = UiTheme.FontBody;
        button.Cursor = Cursors.Hand;
        ResizeButtonToText(button, text, designWidth);
    }

    private static void SetButtonText(
        UiButton button,
        string text,
        int designWidth)
    {
        button.Text = text;
        ResizeButtonToText(button, text, designWidth);
    }

    private static void ResizeButtonToText(
        UiButton button,
        string text,
        int designWidth)
    {
        int textWidth = TextRenderer.MeasureText(text, button.Font).Width;
        int width = Math.Max(UiTheme.Scale(designWidth), textWidth + UiTheme.Scale(20));
        button.Size = new Size(width, UiTheme.Scale(32));
    }
}
