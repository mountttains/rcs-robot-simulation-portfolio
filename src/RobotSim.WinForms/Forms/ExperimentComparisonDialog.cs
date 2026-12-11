using RobotSim.Core.Metrics;
using RobotSim.Core.Persistence;
using RobotSim.Core.Sites;

namespace RobotSim.WinForms.Forms;

/// <summary>读取两份实验记录并展示只读比较结果。</summary>
internal sealed class ExperimentComparisonDialog : Form
{
    private readonly IExperimentComparisonStore _store;
    private readonly IExperimentComparisonBatchManifestStore _manifestStore;
    private readonly TextBox _baselinePath = new();
    private readonly TextBox _variantPath = new();
    private readonly Label _status = new();
    private readonly TextBox _result = new();
    private readonly Button _compare = new();
    private readonly Button _addToBatch = new();
    private readonly Button _clearBatch = new();
    private readonly Button _loadBatchManifest = new();
    private readonly Button _loadComparisonResult = new();
    private readonly Button _scanBatchDirectory = new();
    private readonly Button _discoverRecordPairs = new();
    private readonly Button _saveBatchManifest = new();
    private readonly Button _exportComparison = new();
    private readonly Button _quickRun = new();
    private readonly Button _showOverview = new();
    private readonly Button _copyComparison = new();
    private readonly List<ExperimentComparisonReport> _batchReports = new();
    private readonly HashSet<string> _batchSignatures = new(StringComparer.Ordinal);
    private readonly HashSet<string> _batchComparisonIdentities =
        new(StringComparer.Ordinal);
    private readonly List<ExperimentComparisonBatchPair> _batchPairs = new();
    private readonly IReadOnlyList<ShowcaseVenue> _venues;
    private ExperimentComparisonReport? _lastReport;
    private ExperimentComparisonBatchPair? _lastPair;
    private bool _lastReportDuplicate;
    private bool _operationInFlight;

    public ExperimentComparisonDialog(
        IExperimentComparisonStore? store = null,
        IExperimentComparisonBatchManifestStore? manifestStore = null,
        IReadOnlyList<ShowcaseVenue>? venues = null)
    {
        _store = store ?? new JsonExperimentComparisonStore();
        _manifestStore =
            manifestStore ?? new JsonExperimentComparisonBatchManifestStore();
        _venues = venues is { Count: > 0 }
            ? venues.ToArray()
            : ShowcaseVenue.Selectable;
        Text = "实验比较与候选总览";
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(1120, 760);
        MinimumSize = new Size(820, 560);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = SystemFonts.MessageBoxFont;

        _baselinePath.AccessibleName = "基线实验记录路径";
        _variantPath.AccessibleName = "候选实验记录路径";
        _status.AccessibleName = "实验比较状态";
        _result.AccessibleName = "实验比较结果详情";

        var baselineBrowse = CreateBrowseButton(
            "选择基线文件",
            "选择基线实验记录",
            _baselinePath);
        var variantBrowse = CreateBrowseButton(
            "选择候选文件",
            "选择候选实验记录",
            _variantPath);

        _status.AutoEllipsis = true;
        _status.Dock = DockStyle.Fill;
        _status.TextAlign = ContentAlignment.MiddleLeft;
        _status.Text =
            "可选择实验记录比较，或直接“快速批跑”同场地、同任务、同种子的路径/交通候选；固定上下文不一致时会阻断完成数比较。";

        _result.Dock = DockStyle.Fill;
        _result.Multiline = true;
        _result.ReadOnly = true;
        _result.ScrollBars = ScrollBars.Both;
        _result.WordWrap = false;
        _result.BorderStyle = BorderStyle.FixedSingle;
        _result.BackColor = SystemColors.Window;
        _result.ForeColor = SystemColors.WindowText;
        _result.Font = new Font(FontFamily.GenericMonospace, 9F);

        _compare.Text = "开始比较";
        _compare.AccessibleName = "开始比较实验记录";
        _compare.AutoSize = true;
        _compare.Click += (_, _) =>
            RunGuardedOperation("实验比较", CompareRecordsAsync);

        _addToBatch.Text = "加入批次";
        _addToBatch.AccessibleName = "加入实验比较批次";
        _addToBatch.AutoSize = true;
        _addToBatch.Enabled = false;
        _addToBatch.Click += (_, _) => AddLastComparisonToBatch();

        _clearBatch.Text = "清空批次";
        _clearBatch.AccessibleName = "清空实验比较批次";
        _clearBatch.AutoSize = true;
        _clearBatch.Enabled = false;
        _clearBatch.Click += (_, _) => ClearBatch();

        _loadBatchManifest.Text = "批量清单";
        _loadBatchManifest.AccessibleName = "从清单加载实验比较批次";
        _loadBatchManifest.AutoSize = true;
        _loadBatchManifest.Click += (_, _) =>
            RunGuardedOperation("批次清单加载", LoadBatchManifestAsync);

        _loadComparisonResult.Text = "查看结果";
        _loadComparisonResult.AccessibleName = "查看已保存的实验比较结果";
        _loadComparisonResult.AutoSize = true;
        _loadComparisonResult.Click += (_, _) =>
            RunGuardedOperation("比较结果加载", LoadComparisonResultAsync);

        _scanBatchDirectory.Text = "扫描目录";
        _scanBatchDirectory.AccessibleName = "扫描目录中的实验比较批次清单";
        _scanBatchDirectory.AutoSize = true;
        _scanBatchDirectory.Click += (_, _) =>
            RunGuardedOperation("批次目录扫描", ScanBatchDirectoryAsync);

        _discoverRecordPairs.Text = "发现配对";
        _discoverRecordPairs.AccessibleName = "按实验比较身份发现配对";
        _discoverRecordPairs.AutoSize = true;
        _discoverRecordPairs.Click += (_, _) =>
            RunGuardedOperation("实验记录配对", DiscoverRecordPairsAsync);

        _saveBatchManifest.Text = "保存清单";
        _saveBatchManifest.AccessibleName = "保存实验比较批次清单";
        _saveBatchManifest.AutoSize = true;
        _saveBatchManifest.Enabled = false;
        _saveBatchManifest.Click += (_, _) =>
            RunGuardedOperation("批次清单保存", SaveBatchManifestAsync);

        _exportComparison.Text = "导出结果";
        _exportComparison.AccessibleName = "导出实验比较结果";
        _exportComparison.AutoSize = true;
        _exportComparison.Enabled = false;
        _exportComparison.Click += (_, _) =>
            RunGuardedOperation("比较结果导出", ExportComparisonAsync);

        _quickRun.Text = "快速批跑";
        _quickRun.AccessibleName = "快速批跑算法候选对比";
        _quickRun.AutoSize = true;
        _quickRun.Click += (_, _) =>
            RunGuardedOperation("快速算法批跑", RunQuickComparisonAsync);

        _showOverview.Text = "对比总览";
        _showOverview.AccessibleName = "查看候选对比总览";
        _showOverview.AutoSize = true;
        _showOverview.Enabled = false;
        _showOverview.Click += (_, _) => RenderComparisonOverview();

        _copyComparison.Text = "复制结果";
        _copyComparison.AccessibleName = "复制实验比较结果";
        _copyComparison.AutoSize = true;
        _copyComparison.Enabled = false;
        _copyComparison.Click += (_, _) => CopyComparisonResult();

        var close = new Button
        {
            Text = "关闭",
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
        buttonBar.Controls.Add(close);
        buttonBar.Controls.Add(_copyComparison);
        buttonBar.Controls.Add(_exportComparison);
        buttonBar.Controls.Add(_saveBatchManifest);
        buttonBar.Controls.Add(_scanBatchDirectory);
        buttonBar.Controls.Add(_discoverRecordPairs);
        buttonBar.Controls.Add(_loadComparisonResult);
        buttonBar.Controls.Add(_loadBatchManifest);
        buttonBar.Controls.Add(_clearBatch);
        buttonBar.Controls.Add(_addToBatch);
        buttonBar.Controls.Add(_compare);

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 3,
            RowCount = 6,
            Padding = new Padding(14),
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 132));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 128));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));

        AddPathRow(layout, 0, "基线记录", _baselinePath, baselineBrowse);
        AddPathRow(layout, 1, "候选记录", _variantPath, variantBrowse);
        layout.Controls.Add(_status, 0, 2);
        layout.SetColumnSpan(_status, 3);
        var resultHeader = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
        };
        resultHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        resultHeader.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        resultHeader.Controls.Add(
            new Label
            {
                Text = "比较结果（只读）",
                AutoSize = true,
                Anchor = AnchorStyles.Left,
            },
            0,
            0);
        var resultActions = new FlowLayoutPanel
        {
            AutoSize = true,
            Anchor = AnchorStyles.Right,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
        };
        resultActions.Controls.Add(_showOverview);
        resultActions.Controls.Add(_quickRun);
        resultHeader.Controls.Add(resultActions, 1, 0);
        layout.Controls.Add(resultHeader, 0, 3);
        layout.SetColumnSpan(resultHeader, 3);
        layout.Controls.Add(_result, 0, 4);
        layout.SetColumnSpan(_result, 3);
        layout.Controls.Add(buttonBar, 0, 5);
        layout.SetColumnSpan(buttonBar, 3);

        Controls.Add(layout);
        AcceptButton = _compare;
        CancelButton = close;
        RefreshAsyncActionAvailability();
    }

    private async Task CompareRecordsAsync()
    {
        string baselinePath = _baselinePath.Text.Trim();
        string variantPath = _variantPath.Text.Trim();
        if (baselinePath.Length == 0 || variantPath.Length == 0)
        {
            SetStatus("请填写基线记录与候选记录路径。", isError: true);
            return;
        }

        _compare.Enabled = false;
        UseWaitCursor = true;
        SetStatus("正在回读并校验实验记录…", isError: false);
        try
        {
            ExperimentRecord baseline =
                await ExperimentRecordReader.ReadAsync(baselinePath);
            ExperimentRecord variant =
                await ExperimentRecordReader.ReadAsync(variantPath);
            ExperimentComparisonReport report =
                ExperimentComparisonEvaluator.Compare(baseline, variant);
            _lastReport = report;
            _lastPair = new ExperimentComparisonBatchPair(
                Path.GetFullPath(baselinePath),
                Path.GetFullPath(variantPath));
            RenderCurrentComparison();
            bool duplicate = _batchSignatures.Contains(
                    ExperimentComparisonExporter.Serialize(report))
                || (ExperimentComparisonEvaluator.TryGetComparisonIdentity(
                        report,
                        out string comparisonIdentity)
                    && _batchComparisonIdentities.Contains(comparisonIdentity));
            _lastReportDuplicate = duplicate;
            _addToBatch.Enabled = !duplicate;
            _exportComparison.Enabled = true;
            SetStatus(
                duplicate
                    ? "比较完成；该结果已存在于批次中。"
                    : report.Status == ExperimentComparisonStatus.Comparable
                        ? "比较完成；结果只描述本次固定上下文观测。"
                        : "比较完成，但固定上下文存在阻断差异。",
                isError: false);
        }
        catch (Exception ex)
        {
            _lastReport = null;
            _lastPair = null;
            _lastReportDuplicate = false;
            _addToBatch.Enabled = false;
            _exportComparison.Enabled = _batchReports.Count > 0;
            if (_batchReports.Count > 0)
            {
                RenderBatchSummary();
            }
            else
            {
                SetComparisonResultText(string.Empty);
            }
            SetStatus($"比较失败：{FormatError(ex)}", isError: true);
        }
        finally
        {
            UseWaitCursor = false;
            _compare.Enabled = true;
        }
    }

    private void AddLastComparisonToBatch()
    {
        if (_lastReport is null)
        {
            return;
        }

        string signature = ExperimentComparisonExporter.Serialize(_lastReport);
        bool hasIdentity =
            ExperimentComparisonEvaluator.TryGetComparisonIdentity(
                _lastReport,
                out string identity);
        if (_batchSignatures.Contains(signature)
            || hasIdentity && _batchComparisonIdentities.Contains(identity))
        {
            _addToBatch.Enabled = false;
            SetStatus(
                "该比较结果或比较身份已存在于批次中，未重复加入。",
                isError: true);
            return;
        }

        _batchSignatures.Add(signature);
        if (hasIdentity)
        {
            _batchComparisonIdentities.Add(identity);
        }

        _batchReports.Add(_lastReport);
        if (_lastPair is not null)
        {
            _batchPairs.Add(_lastPair);
        }

        _lastReport = null;
        _lastPair = null;
        _lastReportDuplicate = false;
        _addToBatch.Enabled = false;
        _clearBatch.Enabled = true;
        _saveBatchManifest.Enabled = CanSaveBatchManifest;
        RenderBatchSummary();
        _exportComparison.Enabled = true;
        SetStatus($"已加入比较批次：{_batchReports.Count} 对。", isError: false);
    }

    private void ClearBatch()
    {
        _batchReports.Clear();
        _batchSignatures.Clear();
        _batchComparisonIdentities.Clear();
        _batchPairs.Clear();
        _lastReportDuplicate = false;
        _clearBatch.Enabled = false;
        _saveBatchManifest.Enabled = false;
        _addToBatch.Enabled = _lastReport is not null;
        _exportComparison.Enabled = _lastReport is not null;
        if (_lastReport is not null)
        {
            RenderCurrentComparison();
        }
        else
        {
            SetComparisonResultText(string.Empty);
        }
        SetStatus("比较批次已清空。", isError: false);
    }

    private void RenderCurrentComparison()
    {
        if (_lastReport is null)
        {
            return;
        }

        ExperimentComparisonSummary summary = _batchReports.Count == 0
            ? ExperimentComparisonBatchEvaluator.Summarize(new[] { _lastReport })
            : ExperimentComparisonBatchEvaluator.Summarize(
                _batchReports.Append(_lastReport));
        ExperimentComparisonReport[] batchReports = _batchReports
            .Append(_lastReport)
            .ToArray();
        SetComparisonResultText(
            ExperimentComparisonInspectionFormatter.Format(
                _lastReport,
                summary,
                batchReports));
    }

    private void RenderBatchSummary()
    {
        if (_batchReports.Count == 0)
        {
            return;
        }

        ExperimentComparisonReport latest = _batchReports[^1];
        ExperimentComparisonSummary summary =
            ExperimentComparisonBatchEvaluator.Summarize(_batchReports);
        SetComparisonResultText(
            ExperimentComparisonInspectionFormatter.Format(
                latest,
                summary,
                _batchReports));
    }

    private async Task LoadBatchManifestAsync()
    {
        using var dialog = new OpenFileDialog
        {
            Title = "选择实验比较批次清单",
            Filter = "比较批次清单 (*.json)|*.json|所有文件 (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false,
        };
        if (dialog.ShowDialog(FindForm()) != DialogResult.OK)
        {
            return;
        }

        _loadBatchManifest.Enabled = false;
        UseWaitCursor = true;
        SetStatus("正在加载比较批次清单…", isError: false);
        try
        {
            ExperimentComparisonBatchResult result =
                await ExperimentComparisonBatchLoader.LoadAsync(dialog.FileName);
            string manifestDirectory =
                Path.GetDirectoryName(result.ManifestPath)
                ?? Environment.CurrentDirectory;
            ExperimentComparisonBatchPair[] resolvedPairs =
                result.Manifest.Pairs
                    .Select(pair => new ExperimentComparisonBatchPair(
                    ResolveManifestPath(manifestDirectory, pair.BaselinePath),
                    ResolveManifestPath(manifestDirectory, pair.VariantPath)))
                    .ToArray();
            ReplaceBatchState(result.Reports, resolvedPairs);

            _clearBatch.Enabled = true;
            _saveBatchManifest.Enabled = CanSaveBatchManifest;
            _addToBatch.Enabled = false;
            _exportComparison.Enabled = true;
            RenderBatchSummary();
            SetStatus(
                FormatBatchStatus(
                    $"已加载 {result.Reports.Count} 对",
                    result.Summary,
                    errorCount: 0),
                isError:
                    result.Summary.Scope == ExperimentComparisonScope.Incomparable);
        }
        catch (Exception ex)
        {
            SetStatus($"批次清单加载失败：{FormatError(ex)}", isError: true);
        }
        finally
        {
            UseWaitCursor = false;
            _loadBatchManifest.Enabled = true;
        }
    }

    private async Task SaveBatchManifestAsync()
    {
        if (!CanSaveBatchManifest)
        {
            SetStatus(
                _lastReport is not null
                    ? "当前比较结果尚未加入批次，拒绝保存不完整清单。"
                    : "当前没有可保存的批次清单。",
                isError: true);
            return;
        }

        ExperimentComparisonBatchPair[] pairSnapshot =
            _batchPairs.ToArray();
        if (pairSnapshot.Length != _batchReports.Count)
        {
            SetStatus(
                "当前批次报告数与源路径对数不一致，拒绝保存清单。",
                isError: true);
            return;
        }

        using var dialog = new SaveFileDialog
        {
            Title = "保存实验比较批次清单",
            Filter = "比较批次清单 (*.json)|*.json|所有文件 (*.*)|*.*",
            DefaultExt = "json",
            AddExtension = true,
            FileName = $"experiment-comparison-batch-{DateTime.Now:yyyyMMdd-HHmmss}.json",
        };
        if (dialog.ShowDialog(FindForm()) != DialogResult.OK)
        {
            return;
        }

        _saveBatchManifest.Enabled = false;
        SetStatus("正在保存批次清单…", isError: false);
        try
        {
            ExperimentComparisonBatchPair[] checksumPairs =
                await CreateChecksumPairsAsync(pairSnapshot);
            if (checksumPairs.Length != _batchReports.Count)
            {
                throw new InvalidDataException(
                    "批次清单保存前报告数与源路径对数不一致。");
            }

            var manifest = new ExperimentComparisonBatchManifest(
                ExperimentComparisonBatchManifestFormat.CurrentVersion,
                checksumPairs,
                "由统计页实验比较批次生成。");
            await _manifestStore.SaveAsync(dialog.FileName, manifest);
            await ExperimentComparisonBatchManifestJson.ReadAsync(
                dialog.FileName);
            SetStatus($"批次清单已保存并回读校验：{dialog.FileName}", isError: false);
        }
        catch (Exception ex)
        {
            SetStatus($"批次清单保存失败：{FormatError(ex)}", isError: true);
        }
        finally
        {
            _saveBatchManifest.Enabled = CanSaveBatchManifest;
        }
    }

    private static async Task<ExperimentComparisonBatchPair[]> CreateChecksumPairsAsync(
        IEnumerable<ExperimentComparisonBatchPair> pairs)
    {
        var result = new List<ExperimentComparisonBatchPair>();
        foreach (ExperimentComparisonBatchPair pair in pairs)
        {
            string baselineSha256 =
                await ExperimentComparisonBatchFileChecksum.ComputeAsync(
                    pair.BaselinePath);
            string variantSha256 =
                await ExperimentComparisonBatchFileChecksum.ComputeAsync(
                    pair.VariantPath);
            result.Add(new ExperimentComparisonBatchPair(
                pair.BaselinePath,
                pair.VariantPath,
                baselineSha256,
                variantSha256));
        }

        return result.ToArray();
    }

    private async Task LoadComparisonResultAsync()
    {
        using var dialog = new OpenFileDialog
        {
            Title = "查看实验比较结果",
            Filter = "实验比较结果 (*.json)|*.json|所有文件 (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false,
        };
        if (dialog.ShowDialog(FindForm()) != DialogResult.OK)
        {
            return;
        }

        _loadComparisonResult.Enabled = false;
        UseWaitCursor = true;
        SetStatus("正在回读实验比较结果…", isError: false);
        try
        {
            ExperimentComparisonExportDocument document =
                await ExperimentComparisonDocumentReader.ReadAsync(dialog.FileName);
            ReplaceBatchState(
                document.Reports,
                Array.Empty<ExperimentComparisonBatchPair>());

            _clearBatch.Enabled = true;
            _saveBatchManifest.Enabled = false;
            _addToBatch.Enabled = false;
            _exportComparison.Enabled = true;
            RenderBatchSummary();
            SetStatus(
                FormatBatchStatus(
                    $"已加载 {document.Reports.Count} 对比较结果，" +
                    $"生成于 {document.GeneratedAtUtc:yyyy-MM-dd HH:mm:ss} UTC，" +
                    $"Core {document.GeneratorVersion}",
                    document.Summary,
                    errorCount: 0),
                isError:
                    document.Summary.Scope == ExperimentComparisonScope.Incomparable);
        }
        catch (Exception ex)
        {
            SetStatus($"比较结果加载失败：{FormatError(ex)}", isError: true);
        }
        finally
        {
            UseWaitCursor = false;
            _loadComparisonResult.Enabled = true;
        }
    }

    private async Task ScanBatchDirectoryAsync()
    {
        using var dialog = new FolderBrowserDialog
        {
            Description = "选择包含比较批次清单的目录",
            UseDescriptionForTitle = true,
            ShowNewFolderButton = false,
        };
        if (dialog.ShowDialog(FindForm()) != DialogResult.OK)
        {
            return;
        }

        _scanBatchDirectory.Enabled = false;
        UseWaitCursor = true;
        SetStatus("正在扫描目录中的批次清单…", isError: false);
        try
        {
            ExperimentComparisonBatchScanResult result =
                await ExperimentComparisonBatchDirectoryScanner.ScanAsync(
                    dialog.SelectedPath);
            if (result.Errors.Count > 0)
            {
                SetStatus(
                    $"批次目录扫描存在 {result.Errors.Count} 个错误；" +
                    $"已识别 {result.ManifestPaths.Count} 个清单、" +
                    $"{result.Reports.Count} 对报告，部分结果未应用且不可保存。",
                    isError: true);
                return;
            }

            if (result.Summary is null)
            {
                SetStatus(
                    $"未发现可加载的比较批次清单；扫描错误 {result.Errors.Count} 个。",
                    isError: true);
                return;
            }

            var pairKeys = new HashSet<string>(StringComparer.Ordinal);
            var resolvedPairs =
                new List<ExperimentComparisonBatchPair>();
            foreach (ExperimentComparisonBatchResult batch in result.Batches)
            {
                string manifestDirectory =
                    Path.GetDirectoryName(batch.ManifestPath)
                    ?? Environment.CurrentDirectory;
                foreach (ExperimentComparisonBatchPair pair in batch.Manifest.Pairs)
                {
                    var resolved = new ExperimentComparisonBatchPair(
                        ResolveManifestPath(manifestDirectory, pair.BaselinePath),
                        ResolveManifestPath(manifestDirectory, pair.VariantPath));
                    string key =
                        $"{resolved.BaselinePath}\0{resolved.VariantPath}";
                    if (pairKeys.Add(key))
                    {
                        resolvedPairs.Add(resolved);
                    }
                }
            }

            ReplaceBatchState(result.Reports, resolvedPairs);
            _clearBatch.Enabled = true;
            _saveBatchManifest.Enabled = CanSaveBatchManifest;
            _addToBatch.Enabled = false;
            _exportComparison.Enabled = true;
            RenderBatchSummary();
            SetStatus(
                FormatBatchStatus(
                    $"扫描 {result.ManifestPaths.Count} 个清单、{result.Reports.Count} 对",
                    result.Summary,
                    result.Errors.Count),
                isError:
                    result.Summary.Scope == ExperimentComparisonScope.Incomparable);
        }
        catch (Exception ex)
        {
            SetStatus($"目录扫描失败：{FormatError(ex)}", isError: true);
        }
        finally
        {
            UseWaitCursor = false;
            _scanBatchDirectory.Enabled = true;
        }
    }

    private async Task DiscoverRecordPairsAsync()
    {
        using var dialog = new FolderBrowserDialog
        {
            Description = "选择包含实验记录的目录",
            UseDescriptionForTitle = true,
            ShowNewFolderButton = false,
        };
        if (dialog.ShowDialog(FindForm()) != DialogResult.OK)
        {
            return;
        }

        _discoverRecordPairs.Enabled = false;
        UseWaitCursor = true;
        SetStatus("正在按实验比较身份发现配对…", isError: false);
        try
        {
            ExperimentComparisonRecordDiscoveryResult result =
                await ExperimentComparisonRecordDiscovery.DiscoverAsync(
                    dialog.SelectedPath);
            if (result.Errors.Count > 0)
            {
                SetStatus(
                    $"实验配对发现存在 {result.Errors.Count} 个错误；" +
                    $"已识别 {result.RecordPaths.Count} 个记录、" +
                    $"{result.Pairs.Count} 个候选配对，部分结果未应用且不可保存。",
                    isError: true);
                return;
            }

            if (result.Summary is null || result.Manifest is null)
            {
                SetStatus(
                    $"未发现可配对实验记录；已识别 {result.RecordPaths.Count} 个记录，" +
                    $"错误 {result.Errors.Count} 个。",
                    isError: true);
                return;
            }

            ReplaceBatchState(result.Reports, result.Pairs);
            _clearBatch.Enabled = true;
            _saveBatchManifest.Enabled = CanSaveBatchManifest;
            _addToBatch.Enabled = false;
            _exportComparison.Enabled = true;
            RenderBatchSummary();
            SetStatus(
                FormatBatchStatus(
                    $"发现 {result.Pairs.Count} 对",
                    result.Summary,
                    result.Errors.Count),
                isError:
                    result.Errors.Count > 0
                    || result.Summary.Scope == ExperimentComparisonScope.Incomparable);
        }
        catch (Exception ex)
        {
            SetStatus($"实验配对发现失败：{FormatError(ex)}", isError: true);
        }
        finally
        {
            UseWaitCursor = false;
            _discoverRecordPairs.Enabled = true;
        }
    }

    private async Task ExportComparisonAsync()
    {
        IReadOnlyList<ExperimentComparisonReport> reports = CurrentReports();
        ExperimentComparisonSummary? summary = CurrentSummary();
        if (reports.Count == 0 || summary is null)
        {
            SetStatus("当前没有可导出的比较结果。", isError: true);
            return;
        }

        using var dialog = new SaveFileDialog
        {
            Title = "导出实验比较结果",
            Filter = "实验比较结果 (*.json)|*.json|所有文件 (*.*)|*.*",
            DefaultExt = "json",
            AddExtension = true,
            FileName =
                $"experiment-comparison-{DateTime.Now:yyyyMMdd-HHmmss}.json",
        };
        if (dialog.ShowDialog(FindForm()) != DialogResult.OK)
        {
            return;
        }

        _exportComparison.Enabled = false;
        SetStatus("正在导出比较结果…", isError: false);
        try
        {
            await _store.SaveAsync(dialog.FileName, reports, summary);
            await ExperimentComparisonDocumentReader.ReadAsync(dialog.FileName);
            SetStatus($"比较结果已导出并回读校验：{dialog.FileName}", isError: false);
        }
        catch (Exception ex)
        {
            SetStatus($"比较结果导出失败：{FormatError(ex)}", isError: true);
        }
        finally
        {
            _exportComparison.Enabled = true;
        }
    }

    private void CopyComparisonResult()
    {
        if (string.IsNullOrWhiteSpace(_result.Text))
        {
            SetStatus("当前没有可复制的比较结果。", isError: true);
            return;
        }

        try
        {
            Clipboard.SetText(_result.Text);
            SetStatus("比较结果已复制到剪贴板。", isError: false);
        }
        catch (Exception ex)
        {
            SetStatus($"比较结果复制失败：{FormatError(ex)}", isError: true);
        }
    }

    private void SetComparisonResultText(string text)
    {
        _result.Text = text;
        _copyComparison.Enabled = !string.IsNullOrWhiteSpace(text);
        _showOverview.Enabled =
            !_operationInFlight && CurrentReports().Count > 0;
    }

    private void RenderComparisonOverview()
    {
        IReadOnlyList<ExperimentComparisonReport> reports = CurrentReports();
        if (reports.Count == 0)
        {
            SetStatus("当前没有可生成总览的比较报告。", isError: true);
            return;
        }

        SetComparisonResultText(
            ExperimentComparisonOverviewFormatter.Format(reports));
        SetStatus(
            $"已按候选聚合 {reports.Count} 对报告；总览不替代逐对反例与 ADR 评审。",
            isError: false);
    }

    private async Task RunQuickComparisonAsync()
    {
        QuickAlgorithmComparisonOptions? options =
            QuickAlgorithmComparisonDialog.Prompt(
                FindForm() ?? this,
                _venues);
        if (options is null)
        {
            return;
        }

        _quickRun.Enabled = false;
        UseWaitCursor = true;
        SetStatus(
            $"正在快速批跑 {FormatFamily(options.Family)} · " +
            $"{options.Venue.Name} · {options.RobotCount} 车 · " +
            $"{options.TaskCount} 任务…",
            isError: false);
        try
        {
            QuickAlgorithmComparisonResult result =
                await Task.Run(() =>
                    QuickAlgorithmComparisonRunner.Run(options));
            ReplaceBatchState(
                result.Reports,
                Array.Empty<ExperimentComparisonBatchPair>());
            _clearBatch.Enabled = true;
            _saveBatchManifest.Enabled = false;
            _addToBatch.Enabled = false;
            _exportComparison.Enabled = true;
            RenderComparisonOverview();
            SetStatus(
                $"快速批跑完成：{FormatFamily(options.Family)} · " +
                $"{result.Reports.Count} 个候选 · seed {options.Seed} · " +
                "仅用于交互预检，不构成 ADR 证据。",
                isError: false);
        }
        finally
        {
            UseWaitCursor = false;
        }
    }

    private IReadOnlyList<ExperimentComparisonReport> CurrentReports()
    {
        if (_lastReport is not null)
        {
            return _batchReports.Append(_lastReport).ToArray();
        }

        return _batchReports.ToArray();
    }

    private ExperimentComparisonSummary? CurrentSummary()
    {
        IReadOnlyList<ExperimentComparisonReport> reports = CurrentReports();
        return reports.Count == 0
            ? null
            : ExperimentComparisonBatchEvaluator.Summarize(reports);
    }

    private void ReplaceBatchState(
        IReadOnlyList<ExperimentComparisonReport> reports,
        IReadOnlyList<ExperimentComparisonBatchPair> pairs)
    {
        ArgumentNullException.ThrowIfNull(reports);
        ArgumentNullException.ThrowIfNull(pairs);

        ExperimentComparisonReport[] reportSnapshot =
            reports.ToArray();
        var signatureSnapshot = new HashSet<string>(StringComparer.Ordinal);
        foreach (ExperimentComparisonReport report in reportSnapshot)
        {
            string signature =
                ExperimentComparisonExporter.Serialize(report);
            if (!signatureSnapshot.Add(signature))
            {
                throw new InvalidDataException(
                    "待替换批次包含完全重复的比较报告。");
            }
        }

        ExperimentComparisonBatchPair[] pairSnapshot =
            pairs.ToArray();
        if (pairSnapshot.Length > 0 &&
            pairSnapshot.Length != reportSnapshot.Length)
        {
            throw new InvalidDataException(
                "待替换批次的报告数与源路径对数不一致。");
        }

        var identitySnapshot = new HashSet<string>(StringComparer.Ordinal);
        foreach (ExperimentComparisonReport report in reportSnapshot)
        {
            if (ExperimentComparisonEvaluator.TryGetComparisonIdentity(
                    report,
                    out string identity) &&
                !identitySnapshot.Add(identity))
            {
                throw new InvalidDataException(
                    "待替换批次包含相同比较身份和固定上下文的重复报告。");
            }
        }

        _batchReports.Clear();
        _batchReports.AddRange(reportSnapshot);
        _batchSignatures.Clear();
        _batchSignatures.UnionWith(signatureSnapshot);
        _batchComparisonIdentities.Clear();
        _batchComparisonIdentities.UnionWith(identitySnapshot);
        _batchPairs.Clear();
        _batchPairs.AddRange(pairSnapshot);
        _lastReport = null;
        _lastPair = null;
        _lastReportDuplicate = false;
    }

    private static string ResolveManifestPath(
        string manifestDirectory,
        string path) =>
        Path.IsPathRooted(path)
            ? Path.GetFullPath(path)
            : Path.GetFullPath(Path.Combine(manifestDirectory, path));

    private bool CanSaveBatchManifest =>
        _lastReport is null &&
        _batchPairs.Count > 0 &&
        _batchPairs.Count == _batchReports.Count;

    private static string FormatBatchStatus(
        string prefix,
        ExperimentComparisonSummary summary,
        int errorCount) =>
        summary.Scope == ExperimentComparisonScope.Incomparable
            ? $"{prefix}；实际不可比 " +
              $"{summary.IncomparableCount}/{summary.ComparisonCount}，" +
              $"整批不形成结论；错误 {errorCount}。"
            : $"{prefix}；改善 {summary.ImprovedCount} · " +
              $"回退 {summary.RegressedCount} · " +
              $"持平 {summary.TiedCount}；" +
              $"P95 改善/回退/持平 " +
              $"{summary.CycleP95ImprovedCount}/" +
              $"{summary.CycleP95RegressedCount}/" +
              $"{summary.CycleP95TiedCount}；" +
              $"局部恶化 " +
              $"{summary.FailedTaskRegressedCount}/" +
              $"{summary.WaitingRegressedCount}/" +
              $"{summary.DeadlockRecoveryRegressedCount}/" +
              $"{summary.ExecutionFailureRegressedCount}；" +
              $"错误 {errorCount}。";

    private void SetStatus(string message, bool isError)
    {
        _status.Text = message;
        _status.ForeColor = isError ? Color.Firebrick : SystemColors.ControlText;
    }

    private static string FormatError(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        const int maxLength = 512;
        const int maxNestedExceptions = 4;
        var parts = new List<string>(maxNestedExceptions + 1)
        {
            $"{exception.GetType().Name}: {exception.Message}",
        };
        IReadOnlyList<Exception> nested = exception is AggregateException aggregate
            ? aggregate.Flatten().InnerExceptions.Take(maxNestedExceptions).ToArray()
            : exception.InnerException is { } inner
                ? new[] { inner }
                : Array.Empty<Exception>();
        foreach (Exception nestedException in nested)
        {
            parts.Add(
                $"{nestedException.GetType().Name}: {nestedException.Message}");
        }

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

        string normalized = builder.ToString().Trim();
        return normalized.Length == 0
            ? "实验比较操作发生未知异常。"
            : normalized;
    }

    private void RunGuardedOperation(
        string operation,
        Func<Task> action)
    {
        if (_operationInFlight)
        {
            SetStatus(
                $"操作进行中，请等待当前操作完成：{operation}",
                isError: false);
            return;
        }

        _operationInFlight = true;
        RefreshAsyncActionAvailability();
        _ = RunGuardedOperationAsync(operation, action);
    }

    private async Task RunGuardedOperationAsync(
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
                SetStatus(
                    $"{operation}失败 · {FormatError(ex)}",
                    isError: true);
            }
            catch (Exception loggingFailure)
            {
                System.Diagnostics.Debug.WriteLine(
                    $"{operation}失败，状态更新亦失败：" +
                    $"{FormatError(ex)} | {FormatError(loggingFailure)}");
            }
        }
        finally
        {
            _operationInFlight = false;
            if (!IsDisposed)
            {
                RefreshAsyncActionAvailability();
            }
        }
    }

    private void RefreshAsyncActionAvailability()
    {
        bool idle = !_operationInFlight;
        _compare.Enabled = idle;
        _loadBatchManifest.Enabled = idle;
        _loadComparisonResult.Enabled = idle;
        _scanBatchDirectory.Enabled = idle;
        _discoverRecordPairs.Enabled = idle;
        _saveBatchManifest.Enabled = idle && CanSaveBatchManifest;
        _exportComparison.Enabled =
            idle && (_lastReport is not null || _batchReports.Count > 0);
        _addToBatch.Enabled =
            idle && _lastReport is not null && !_lastReportDuplicate;
        _clearBatch.Enabled = idle && _batchReports.Count > 0;
        _copyComparison.Enabled =
            idle && !string.IsNullOrWhiteSpace(_result.Text);
        _quickRun.Enabled = idle;
        _showOverview.Enabled = idle && CurrentReports().Count > 0;
    }

    private static string FormatFamily(QuickAlgorithmFamily family) =>
        family switch
        {
            QuickAlgorithmFamily.PathPlanning => "路径规划",
            QuickAlgorithmFamily.TrafficControl => "交通控制",
            QuickAlgorithmFamily.EventReplanning => "事件重规划",
            _ => family.ToString(),
        };

    private static Button CreateBrowseButton(
        string text,
        string accessibleName,
        TextBox destination)
    {
        var button = new Button
        {
            Text = text,
            AccessibleName = accessibleName,
            Dock = DockStyle.Fill,
            Margin = new Padding(6, 2, 0, 8),
        };
        button.Click += (_, _) =>
        {
            using var dialog = new OpenFileDialog
            {
                Title = accessibleName,
                Filter = "实验记录 (*.json)|*.json|所有文件 (*.*)|*.*",
                CheckFileExists = true,
                Multiselect = false,
            };
            if (dialog.ShowDialog(button.FindForm()) == DialogResult.OK)
            {
                destination.Text = dialog.FileName;
            }
        };
        return button;
    }

    private static void AddPathRow(
        TableLayoutPanel layout,
        int row,
        string label,
        TextBox path,
        Button browse)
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

        path.Dock = DockStyle.Fill;
        path.Margin = new Padding(0, 2, 8, 8);
        layout.Controls.Add(path, 1, row);
        layout.Controls.Add(browse, 2, row);
    }
}
