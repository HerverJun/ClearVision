using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Cameras;
using ClearVision.Product.Core.Interfaces;
using ClearVision.Product.Core.ProjectVariables;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Runtime;
using ClearVision.Product.Runtime.Abstractions;
using ClearVision.Product.Station.Sync;
using ClearVision.Product.Station.UI;
using ClearVision.Product.Station.UI.Cards;

namespace ClearVision.Product.Station;

public sealed class MainForm : Form
{
    private const int DefaultLogRetainedLineCount = 200;
    private const int LeftSidebarExpandedWidth = 308;
    private const int LeftSidebarCompactWidth = 284;
    private const int RightSidebarWidth = 368;
    private static readonly TimeSpan LastRunPersistInterval = TimeSpan.FromSeconds(5);

    private readonly RuntimeHost _runtimeHost;
    private readonly StationLocalSettingsStore _settingsStore;
    private readonly StationSiteProfileStore _siteProfileStore;
    private readonly StationSyncSettingsStore _syncSettingsStore;
    private readonly StationHubClient _stationHubClient;
    private readonly StationStudioConnectionTester _studioConnectionTester;
    private readonly StationHardwareSettingsService _hardwareSettingsService;
    private readonly ICameraManager _cameraManager;
    private readonly IExecutionResourceProfileResolver? _profileResolver;
    private readonly ICommunicationLifecycleCoordinator? _lifecycleCoordinator;
    private readonly StationPackageDeploymentService? _packageDeploymentService;
    private readonly System.Windows.Forms.Timer _statusRefreshTimer = new();

    // Top toolbar buttons (streamlined primary actions + overflow menu)
    private readonly AntdUI.Button _loadPackageButton;
    private readonly AntdUI.Button _runSingleButton;
    private readonly AntdUI.Button _runFolderButton;
    private readonly AntdUI.Button _stopButton;
    private readonly AntdUI.Button _moreMenuButton;
    private readonly ContextMenuStrip _moreMenu = new();
    private readonly ToolStripMenuItem _loadLastGoodMenuItem = new("加载上次可用运行包");
    private readonly ToolStripMenuItem _rollbackPackageMenuItem = new("回退上一可用版本...");
    private readonly ToolStripMenuItem _chooseImageMenuItem = new("选择测试图片...");
    private readonly ToolStripMenuItem _chooseFolderMenuItem = new("选择批量目录...");
    private readonly ToolStripMenuItem _hardwareSettingsMenuItem = new("现场硬件设置...");
    private readonly ToolStripMenuItem _studioConnectionMenuItem = new("工位标识与 Studio 连接...");
    private readonly ToolStripMenuItem _toggleThemeMenuItem = new("切换为暗室深色主题");
    private readonly Panel _packageDivider = CreateToolbarDivider();
    private readonly Panel _runDivider = CreateToolbarDivider();

    // Adaptive dashboard layout & cards
    private readonly TableLayoutPanel _dashboardLayout = new();
    private readonly TableLayoutPanel _rightSidebar = new();
    private readonly DeviceOverviewCard _overviewCard = new();
    private readonly RuntimeParameterPanel _runtimeParameterPanel = new();
    private readonly ProjectVariableCard _projectVariableCard = new();
    private readonly LeftToolsCard _leftToolsCard;
    private readonly PreviewStagePanel _previewStage = new();
    private readonly MetricsSummaryCard _metricsCard = new();
    private readonly PrimaryOutputsCard _primaryOutputsCard = new();
    private readonly RecentResultsCard _recentResultsCard = new();
    private readonly RuntimeLogCard _runtimeLogCard = new();

    // Top-right read-only station identity & sync status badge (click to configure)
    private readonly AntdUI.Badge _studioSyncBadge;
    private readonly ToolTip _topbarToolTip = new();

    // Runtime state
    private readonly List<RuntimeNormalizedResult> _recentResults = [];
    private readonly List<long> _durations = [];
    private StationUiCapabilityPlan _capabilities = StationUiCapabilityPlan.Empty;
    private bool _observedPrimaryOutputs;
    private string? _selectedImagePath;
    private string? _selectedFolderPath;
    private RuntimePackage? _loadedPackage;
    private RuntimeSiteProfile? _activeSiteProfile;
    private string? _pendingLastRunIdToPersist;
    private DateTimeOffset _lastPersistedRunAtUtc = DateTimeOffset.MinValue;

    public MainForm(
        RuntimeHost runtimeHost,
        StationLocalSettingsStore settingsStore,
        StationSiteProfileStore siteProfileStore,
        StationSyncSettingsStore syncSettingsStore,
        StationHubClient stationHubClient,
        StationStudioConnectionTester studioConnectionTester,
        StationHardwareSettingsService hardwareSettingsService,
        ICameraManager cameraManager,
        IExecutionResourceProfileResolver? profileResolver = null,
        ICommunicationLifecycleCoordinator? lifecycleCoordinator = null,
        StationPackageDeploymentService? packageDeploymentService = null)
    {
        _runtimeHost = runtimeHost;
        _settingsStore = settingsStore;
        _siteProfileStore = siteProfileStore;
        _syncSettingsStore = syncSettingsStore;
        _stationHubClient = stationHubClient;
        _studioConnectionTester = studioConnectionTester;
        _hardwareSettingsService = hardwareSettingsService;
        _cameraManager = cameraManager;
        _profileResolver = profileResolver;
        _lifecycleCoordinator = lifecycleCoordinator;
        _packageDeploymentService = packageDeploymentService;

        StationTheme.InitializeApplication();

        Text = "ClearVision 工作站";
        var initialSize = ComputeInitialWindowSize(DeviceDpi, Screen.PrimaryScreen?.WorkingArea);
        Width = initialSize.Width;
        Height = initialSize.Height;
        MinimumSize = new Size(1120, 720);
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;
        StationTheme.ConfigureWindowChrome(this, StationTheme.Surface);

        var toolbarPad = new Padding(8, 0, 8, 0);
        var toolbarMargin = new Padding(0, 0, 6, 0);
        _loadPackageButton = StationTheme.CreateButton("加载运行包", AntdUI.TTypeMini.Default, async (_, _) => await LoadPackageFromPickerAsync(), padding: toolbarPad, margin: toolbarMargin);
        _runSingleButton = StationTheme.CreateButton("单张测试", AntdUI.TTypeMini.Default, async (_, _) => await RunSingleAsync(), padding: toolbarPad, margin: toolbarMargin);
        _runFolderButton = StationTheme.CreateButton("启动系统", AntdUI.TTypeMini.Primary, async (_, _) => await StartPrimaryRunAsync(), padding: toolbarPad, margin: toolbarMargin);
        _stopButton = StationTheme.CreateButton("停止", AntdUI.TTypeMini.Error, async (_, _) => await StopAsync(), padding: toolbarPad, margin: toolbarMargin);
        _moreMenuButton = StationTheme.CreateButton("更多 ⋯", AntdUI.TTypeMini.Default, (_, _) => ShowMoreMenu(), ghost: true, padding: toolbarPad, margin: new Padding(0));

        ConfigureMoreMenu();

        _studioSyncBadge = StationTheme.CreateStatusBadge("Studio 未连接", AntdUI.TState.Default);

        _leftToolsCard = new LeftToolsCard(_runtimeParameterPanel, _projectVariableCard);

        BuildUi();
        WireCardEvents();
        BindRuntimeEvents();
        LoadSettings();
        ApplyCapabilitiesForCurrentPackage();
        ApplySnapshot(_runtimeHost.GetSnapshot());
        RefreshHeaderCards();
        UpdateButtonStates();

        _statusRefreshTimer.Interval = 1000;
        _statusRefreshTimer.Tick += (_, _) =>
        {
            RefreshHeaderCards();
            FlushPendingLastRun(force: false);
        };
        _statusRefreshTimer.Start();
    }

    protected override async void OnShown(EventArgs e)
    {
        base.OnShown(e);
        await AutoLoadStartupPackageAsync();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        _statusRefreshTimer.Stop();
        _statusRefreshTimer.Dispose();
        _moreMenu.Dispose();
        _topbarToolTip.Dispose();
        FlushPendingLastRun(force: true);
        base.OnFormClosing(e);
    }

    private void BuildUi()
    {
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            Padding = new Padding(0),
            Margin = new Padding(0),
            BackColor = StationTheme.BgCanvas
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 54));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        Controls.Add(root);

        root.Controls.Add(BuildNavigationBar(), 0, 0);
        root.Controls.Add(BuildDashboardPanel(), 0, 1);
    }

    private Control BuildNavigationBar()
    {
        var bar = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = StationTheme.Surface,
            Padding = new Padding(10, 0, 10, 0),
            Margin = new Padding(0)
        };

        var bottomLine = new Panel
        {
            Dock = DockStyle.Bottom,
            Height = 1,
            BackColor = StationTheme.Border
        };

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 3,
            RowCount = 1,
            BackColor = Color.Transparent,
            Margin = new Padding(0)
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        // Brand block
        var brandPanel = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = false,
            Anchor = AnchorStyles.Left,
            BackColor = Color.Transparent,
            Margin = new Padding(0, 0, 8, 0)
        };
        var brandDot = new Panel
        {
            Size = new Size(8, 8),
            BackColor = StationTheme.Brand,
            Margin = new Padding(0, 6, 8, 0)
        };
        var brandLabel = new Label
        {
            Text = "ClearVision Station",
            Font = StationTheme.BrandTitleFont,
            ForeColor = StationTheme.TextPrimary,
            AutoSize = true,
            Margin = new Padding(0)
        };
        brandPanel.Controls.Add(brandDot);
        brandPanel.Controls.Add(brandLabel);

        // Primary execution & package controls
        var leftActions = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = false,
            Anchor = AnchorStyles.Left,
            BackColor = Color.Transparent,
            Margin = new Padding(0)
        };
        leftActions.Controls.Add(_packageDivider);
        leftActions.Controls.Add(_loadPackageButton);
        leftActions.Controls.Add(_runDivider);
        leftActions.Controls.Add(_runSingleButton);
        leftActions.Controls.Add(_runFolderButton);
        leftActions.Controls.Add(_stopButton);

        // Right station identity + sync badge & overflow menu
        var rightActions = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = false,
            Anchor = AnchorStyles.Right,
            BackColor = Color.Transparent,
            Margin = new Padding(0)
        };
        _studioSyncBadge.Margin = new Padding(0, 6, 10, 0);
        _studioSyncBadge.Cursor = Cursors.Hand;
        _studioSyncBadge.Click += (_, _) => ShowStudioConnectionDialog();
        rightActions.Controls.Add(_studioSyncBadge);
        rightActions.Controls.Add(_moreMenuButton);

        layout.Controls.Add(brandPanel, 0, 0);
        layout.Controls.Add(leftActions, 1, 0);
        layout.Controls.Add(rightActions, 2, 0);

        bar.Controls.Add(layout);
        bar.Controls.Add(bottomLine);
        return bar;
    }

    private Control BuildDashboardPanel()
    {
        _dashboardLayout.Dock = DockStyle.Fill;
        _dashboardLayout.ColumnCount = 3;
        _dashboardLayout.RowCount = 1;
        _dashboardLayout.Padding = new Padding(12, 12, 12, 10);
        _dashboardLayout.Margin = new Padding(0);
        _dashboardLayout.BackColor = StationTheme.BgCanvas;
        _dashboardLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, ScaleSidebarWidth(LeftSidebarCompactWidth, DeviceDpi)));
        _dashboardLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _dashboardLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, ScaleSidebarWidth(RightSidebarWidth, DeviceDpi)));
        _dashboardLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        // Left sidebar: consolidated overview + package-adaptive tools card
        var leftSidebar = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = Color.Transparent,
            Margin = new Padding(0, 0, 12, 0)
        };
        leftSidebar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        leftSidebar.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        leftSidebar.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        leftSidebar.Controls.Add(_overviewCard, 0, 0);
        leftSidebar.Controls.Add(_leftToolsCard, 0, 1);

        // Center stage: optical darkroom
        _previewStage.Margin = new Padding(0, 0, 12, 0);

        // Right sidebar: compact metrics + adaptive primary outputs + recent results + log
        _rightSidebar.Dock = DockStyle.Fill;
        _rightSidebar.ColumnCount = 1;
        _rightSidebar.RowCount = 4;
        _rightSidebar.BackColor = Color.Transparent;
        _rightSidebar.Margin = new Padding(0);
        _rightSidebar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _rightSidebar.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _rightSidebar.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _rightSidebar.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _rightSidebar.RowStyles.Add(new RowStyle(SizeType.Absolute, 162));

        _rightSidebar.Controls.Add(_metricsCard, 0, 0);
        _rightSidebar.Controls.Add(_primaryOutputsCard, 0, 1);
        _rightSidebar.Controls.Add(_recentResultsCard, 0, 2);
        _rightSidebar.Controls.Add(_runtimeLogCard, 0, 3);

        _dashboardLayout.Controls.Add(leftSidebar, 0, 0);
        _dashboardLayout.Controls.Add(_previewStage, 1, 0);
        _dashboardLayout.Controls.Add(_rightSidebar, 2, 0);
        return _dashboardLayout;
    }

    private void WireCardEvents()
    {
        _runtimeParameterPanel.ApplyRequested = ApplyRuntimeParameterProfile;
        _runtimeParameterPanel.ResetRequested = ResetRuntimeParameterProfileToDefault;
        _runtimeParameterPanel.ImportRequested = ImportRuntimeParameterProfile;
        _runtimeParameterPanel.ExportRequested = ExportRuntimeParameterProfile;

        _projectVariableCard.SelectionChanged += UpdateButtonStates;
        _projectVariableCard.EditRequested += async () => await EditSelectedProjectVariableAsync();
        _projectVariableCard.ResetRequested += async () => await ResetSelectedProjectVariableAsync();

        _previewStage.LoadPackageRequested += async () => await LoadPackageFromPickerAsync();
        _previewStage.LoadLastGoodRequested += async () => await LoadLastGoodPackageAsync();
        _previewStage.StudioConnectionRequested += ShowStudioConnectionDialog;
    }

    private void BindRuntimeEvents()
    {
        _runtimeHost.SnapshotChanged += snapshot => Ui(() =>
        {
            ApplySnapshot(snapshot);
            RefreshHeaderCards();
            UpdateButtonStates();
        });

        _runtimeHost.ResultAvailable += result => Ui(() =>
        {
            ScheduleLastRunPersist(result.RunId);
            ApplyResult(result);
            RefreshHeaderCards();
            UpdateButtonStates();
        });

        _runtimeHost.LogMessage += message => Ui(() => AppendLog(message));

        _runtimeHost.AlarmRaised += alarm => Ui(() =>
        {
            var levelTag = alarm.IsCritical ? "严重告警" : "告警";
            var actionSuffix = string.IsNullOrWhiteSpace(alarm.RecoveryAction)
                ? string.Empty
                : $" 建议：{alarm.RecoveryAction}";
            AppendLog($"[{levelTag}][{alarm.Code}] {alarm.Message}{actionSuffix}");
            RefreshHeaderCards();
        });
    }

    private void ApplyCapabilitiesForCurrentPackage()
    {
        var nextPlan = StationUiCapabilityResolver.Resolve(_loadedPackage, _observedPrimaryOutputs);
        _capabilities = nextPlan;

        _dashboardLayout.SuspendLayout();
        _rightSidebar.SuspendLayout();
        try
        {
            _overviewCard.ApplyCapabilities(nextPlan);
            _leftToolsCard.ApplyCapabilities(nextPlan);
            _metricsCard.SetYieldVisible(nextPlan.ShowYieldMetrics);
            _primaryOutputsCard.SetHighlightedOutputs(nextPlan.HighlightedOutputs);
            _primaryOutputsCard.Visible = nextPlan.HasPackage && nextPlan.ShowPrimaryOutputs;

            _recentResultsCard.Visible = nextPlan.ShowRecentResults;
            _runtimeLogCard.Visible = nextPlan.ShowRuntimeLog;
            _recentResultsCard.Margin = new Padding(0, 0, 0, nextPlan.ShowRuntimeLog ? 10 : 0);

            if (nextPlan.ShowRecentResults && nextPlan.ShowRuntimeLog)
            {
                _rightSidebar.RowStyles[2] = new RowStyle(SizeType.Percent, 100);
                _rightSidebar.RowStyles[3] = new RowStyle(SizeType.Absolute, 162);
            }
            else if (nextPlan.ShowRecentResults)
            {
                _rightSidebar.RowStyles[2] = new RowStyle(SizeType.Percent, 100);
                _rightSidebar.RowStyles[3] = new RowStyle(SizeType.Absolute, 0);
            }
            else if (nextPlan.ShowRuntimeLog)
            {
                _rightSidebar.RowStyles[2] = new RowStyle(SizeType.Absolute, 0);
                _rightSidebar.RowStyles[3] = new RowStyle(SizeType.Percent, 100);
            }
            else
            {
                _rightSidebar.RowStyles[2] = new RowStyle(SizeType.Absolute, 0);
                _rightSidebar.RowStyles[3] = new RowStyle(SizeType.Absolute, 0);
            }

            var targetLeftWidth = ScaleSidebarWidth(
                nextPlan.ShowLeftToolsSection ? LeftSidebarExpandedWidth : LeftSidebarCompactWidth,
                DeviceDpi);
            if ((int)_dashboardLayout.ColumnStyles[0].Width != targetLeftWidth)
            {
                _dashboardLayout.ColumnStyles[0].Width = targetLeftWidth;
            }

            _loadPackageButton.Visible = nextPlan.AllowLocalPackagePicker;
            _packageDivider.Visible = nextPlan.AllowLocalPackagePicker;

            // Show/subdue offline test buttons according to package mode & policy
            var showOfflineButtons = nextPlan.ShowOfflineInputButtons;
            _runSingleButton.Visible = showOfflineButtons || !nextPlan.HasPackage;
            _runFolderButton.Text = nextPlan.InputMode == StationInputMode.Camera ? "启动采集" : "启动系统";
            SyncMoreMenuItems();
        }
        finally
        {
            _rightSidebar.ResumeLayout(true);
            _dashboardLayout.ResumeLayout(true);
        }

        _previewStage.ResetHeaderIfIdle(_loadedPackage?.Manifest.PackageName);
    }

    private void LoadSettings()
    {
        var settings = _settingsStore.Current;

        if (settings.LastUnexpectedExitAtUtc.HasValue)
        {
            AppendLog($"检测到上次未正常退出：{settings.LastUnexpectedExitAtUtc:O}");
        }

        if (!string.IsNullOrWhiteSpace(settings.LastGoodPackagePath))
        {
            AppendLog($"上次可用运行包：{settings.LastGoodPackagePath}");
        }
    }

    private async Task LoadPackageFromPickerAsync()
    {
        using var dialog = new FolderBrowserDialog
        {
            Description = "请选择运行包目录。可直接选择包含 package.json 的导出包文件夹；如果选择的是上一级目录且其中只有一个运行包，也会自动识别。"
        };

        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        await LoadPackageAsync(dialog.SelectedPath);
    }

    private async Task AutoLoadStartupPackageAsync()
    {
        if (_runtimeHost.LoadedPackage != null)
        {
            SyncLoadedPackageFromRuntimeHost();
            return;
        }

        var lastGood = _settingsStore.Current.LastGoodPackagePath;
        if (string.IsNullOrWhiteSpace(lastGood) || !Directory.Exists(lastGood))
        {
            return;
        }

        await LoadPackageAsync(lastGood, showErrorDialog: false);
    }

    private async Task LoadLastGoodPackageAsync()
    {
        var lastGood = _settingsStore.Current.LastGoodPackagePath;
        if (string.IsNullOrWhiteSpace(lastGood))
        {
            AppendLog("当前还没有记录上次可用的运行包。");
            return;
        }

        await LoadPackageAsync(lastGood, showErrorDialog: true);
    }

    private Task LoadPackageAsync(string packagePath) => LoadPackageAsync(packagePath, showErrorDialog: true);

    private async Task LoadPackageAsync(string packagePath, bool showErrorDialog)
    {
        try
        {
            var resolvedPackagePath = ResolvePackageDirectory(packagePath);
            _loadedPackage = await _runtimeHost.LoadPackageAsync(
                resolvedPackagePath,
                RuntimePathTrustMode.UserInteractiveSelection);
            _observedPrimaryOutputs = false;
            _primaryOutputsCard.ClearOutputs();
            _activeSiteProfile = _siteProfileStore.LoadOrCreate(_loadedPackage);
            _runtimeHost.SetActiveSiteProfile(_activeSiteProfile);
            _runtimeParameterPanel.LoadPackage(_loadedPackage, _activeSiteProfile);
            ApplyCapabilitiesForCurrentPackage();
            RefreshProjectVariableMonitor();

            var resolvedVersion = TryReadDeployedPackageVersion(resolvedPackagePath);
            _settingsStore.UpdateLastGoodPackage(resolvedPackagePath, resolvedVersion);
            AppendLog($"运行包加载成功：{_loadedPackage.Manifest.PackageName}");
            AppendLog($"现场参数 Profile：Revision {_activeSiteProfile.Revision}，{_activeSiteProfile.Overrides.Count} 项覆盖。");
            LogDevicePreflightWarningIfNeeded(_loadedPackage);
        }
        catch (Exception ex)
        {
            if (showErrorDialog)
            {
                MessageBox.Show(this, ex.Message, "加载运行包失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }

            AppendLog($"运行包加载失败：{ex.Message}");
        }
        finally
        {
            ApplySnapshot(_runtimeHost.GetSnapshot());
            RefreshHeaderCards();
            UpdateButtonStates();
        }
    }

    private void ApplyRuntimeParameterProfile(RuntimeSiteProfile profile)
    {
        if (_loadedPackage == null)
        {
            return;
        }

        try
        {
            _activeSiteProfile = _siteProfileStore.Save(_loadedPackage, profile);
            _runtimeHost.SetActiveSiteProfile(_activeSiteProfile);
            _runtimeParameterPanel.LoadPackage(_loadedPackage, _activeSiteProfile);
            AppendLog($"现场参数已保存：Revision {_activeSiteProfile.Revision}，下次运行生效。");
            LogDevicePreflightWarningIfNeeded(_loadedPackage);
            RefreshHeaderCards();
            UpdateButtonStates();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "保存现场参数失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
            AppendLog($"现场参数保存失败：{ex.Message}");
        }
    }

    private void ResetRuntimeParameterProfileToDefault()
    {
        if (_loadedPackage == null)
        {
            return;
        }

        try
        {
            _activeSiteProfile = _siteProfileStore.ResetToPackageDefault(_loadedPackage, _activeSiteProfile);
            _runtimeHost.SetActiveSiteProfile(_activeSiteProfile);
            _runtimeParameterPanel.LoadPackage(_loadedPackage, _activeSiteProfile);
            AppendLog($"现场参数已恢复包默认值：Revision {_activeSiteProfile.Revision}，下次运行生效。");
            LogDevicePreflightWarningIfNeeded(_loadedPackage);
            RefreshHeaderCards();
            UpdateButtonStates();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "恢复现场参数失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
            AppendLog($"现场参数恢复默认失败：{ex.Message}");
        }
    }

    private void ImportRuntimeParameterProfile()
    {
        if (_loadedPackage == null)
        {
            return;
        }

        using var dialog = new OpenFileDialog
        {
            Filter = "JSON 文件|*.json|所有文件|*.*",
            Multiselect = false,
            Title = "导入现场参数 Profile"
        };

        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        try
        {
            _activeSiteProfile = _siteProfileStore.ImportFromFile(_loadedPackage, dialog.FileName);
            _runtimeHost.SetActiveSiteProfile(_activeSiteProfile);
            _runtimeParameterPanel.LoadPackage(_loadedPackage, _activeSiteProfile);
            AppendLog($"现场参数已导入：Revision {_activeSiteProfile.Revision}，{_activeSiteProfile.Overrides.Count} 项覆盖，下次运行生效。");
            LogDevicePreflightWarningIfNeeded(_loadedPackage);
            RefreshHeaderCards();
            UpdateButtonStates();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "导入现场参数失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
            AppendLog($"现场参数导入失败：{ex.Message}");
        }
    }

    private void ExportRuntimeParameterProfile(RuntimeSiteProfile profile)
    {
        if (_loadedPackage == null)
        {
            return;
        }

        using var dialog = new SaveFileDialog
        {
            Filter = "JSON 文件|*.json|所有文件|*.*",
            DefaultExt = "json",
            AddExtension = true,
            OverwritePrompt = true,
            Title = "导出现场参数 Profile",
            FileName = _siteProfileStore.GetSuggestedExportFileName(_loadedPackage)
        };

        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        try
        {
            _siteProfileStore.ExportToFile(_loadedPackage, profile, dialog.FileName);
            AppendLog($"现场参数已导出：{dialog.FileName}");
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "导出现场参数失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
            AppendLog($"现场参数导出失败：{ex.Message}");
        }
    }

    private void ChooseImage()
    {
        using var dialog = new OpenFileDialog
        {
            Filter = "图片文件|*.bmp;*.jpg;*.jpeg;*.png;*.tif;*.tiff",
            Multiselect = false
        };

        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        _selectedImagePath = dialog.FileName;
        _selectedFolderPath = null;
        LoadPreviewFromFile(_selectedImagePath);
        RefreshHeaderCards();
        UpdateButtonStates();
    }

    private void ChooseFolder()
    {
        using var dialog = new FolderBrowserDialog
        {
            Description = "请选择用于批量运行的图片文件夹",
            InitialDirectory = !string.IsNullOrWhiteSpace(_selectedFolderPath) && Directory.Exists(_selectedFolderPath)
                ? _selectedFolderPath
                : string.Empty
        };

        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        _selectedFolderPath = dialog.SelectedPath;
        _selectedImagePath = null;
        RefreshHeaderCards();
        UpdateButtonStates();
    }

    private async Task RunSingleAsync()
    {
        if (_selectedImagePath == null)
        {
            ChooseImage();
        }

        if (_selectedImagePath == null)
        {
            return;
        }

        try
        {
            await _runtimeHost.RunSingleAsync(
                _selectedImagePath,
                RuntimePathTrustMode.UserInteractiveSelection);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "单张运行失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
            AppendLog($"单张运行失败：{ex.Message}");
        }
        finally
        {
            UpdateButtonStates();
        }
    }

    private async Task StartPrimaryRunAsync()
    {
        if (_loadedPackage != null &&
            (_capabilities.InputMode == StationInputMode.Camera || _runtimeHost.IsCameraModeLoaded))
        {
            try
            {
                await _runtimeHost.StartCameraRunAsync();
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, "启动采集失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
                AppendLog($"启动采集失败：{ex.Message}");
            }
            finally
            {
                UpdateButtonStates();
            }

            return;
        }

        await RunFolderAsync();
    }

    private async Task RunFolderAsync()
    {
        if (_selectedFolderPath == null)
        {
            ChooseFolder();
        }

        if (_selectedFolderPath == null)
        {
            return;
        }

        try
        {
            await _runtimeHost.StartFolderRunAsync(
                _selectedFolderPath,
                RuntimePathTrustMode.UserInteractiveSelection);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "批量运行失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
            AppendLog($"批量运行失败：{ex.Message}");
        }
        finally
        {
            UpdateButtonStates();
        }
    }

    private async Task StopAsync()
    {
        var summary = await _runtimeHost.StopAsync();
        AppendLog(
            summary.WasRunning
                ? $"停止完成。待处理={summary.PendingCount}，丢弃={summary.DroppedCount}，超时={summary.TimedOut}"
                : "当前没有正在运行的任务。");
        UpdateButtonStates();
    }

    private void SyncLoadedPackageFromRuntimeHost()
    {
        var hostPackage = _runtimeHost.LoadedPackage;
        if (hostPackage == null)
        {
            if (_loadedPackage != null || _activeSiteProfile != null)
            {
                _loadedPackage = null;
                _activeSiteProfile = null;
                _observedPrimaryOutputs = false;
                _primaryOutputsCard.ClearOutputs();
                _runtimeParameterPanel.LoadPackage(null, null);
                ApplyCapabilitiesForCurrentPackage();
                RefreshProjectVariableMonitor();
            }

            return;
        }

        var hostProfile = _runtimeHost.ActiveSiteProfile ?? _siteProfileStore.LoadOrCreate(hostPackage);
        var packageChanged = !ReferenceEquals(hostPackage, _loadedPackage);
        var profileChanged = !ProfilesMatch(hostProfile, _activeSiteProfile);
        if (!packageChanged && !profileChanged)
        {
            return;
        }

        _loadedPackage = hostPackage;
        _activeSiteProfile = hostProfile;
        if (packageChanged)
        {
            _observedPrimaryOutputs = false;
            _primaryOutputsCard.ClearOutputs();
        }

        _runtimeParameterPanel.LoadPackage(_loadedPackage, _activeSiteProfile);
        if (packageChanged)
        {
            ApplyCapabilitiesForCurrentPackage();
            LogDevicePreflightWarningIfNeeded(_loadedPackage);
        }

        RefreshProjectVariableMonitor();
    }

    private void ApplySnapshot(RuntimeHostSnapshot snapshot)
    {
        SyncLoadedPackageFromRuntimeHost();
        _metricsCard.UpdateProduction(snapshot.SessionOutcomeStatistics);
    }

    private void ApplyResult(RuntimeNormalizedResult result)
    {
        if (_capabilities.ShowGlobalVariables)
        {
            RefreshProjectVariableMonitor();
        }

        var limit = _loadedPackage?.RuntimeProfile.RecentResultsLimit ?? 50;
        _recentResults.Insert(0, result);
        while (_recentResults.Count > limit)
        {
            _recentResults.RemoveAt(_recentResults.Count - 1);
        }

        _durations.Add(result.ExecutionTimeMs);
        if (_durations.Count > 500)
        {
            _durations.RemoveAt(0);
        }

        var formattedOutcome = StationStatusEvaluator.FormatCanonicalOutcome(result);
        _recentResultsCard.AddResult(result, formattedOutcome, limit);
        _previewStage.UpdateOutcomeOverlay(formattedOutcome, result.ExecutionTimeMs);

        if (result.PrimaryOutputs is { Count: > 0 })
        {
            if (!_observedPrimaryOutputs)
            {
                _observedPrimaryOutputs = true;
                if (!_primaryOutputsCard.Visible)
                {
                    ApplyCapabilitiesForCurrentPackage();
                }
            }

            _primaryOutputsCard.UpdateOutputs(result.PrimaryOutputs);
        }
        else
        {
            _primaryOutputsCard.ClearOutputs("本次运行未产生主输出");
        }

        var previewBytes = result.OutputImageBytes ?? result.SourceImageBytes;
        if (previewBytes is { Length: > 0 })
        {
            var caption = Path.GetFileName(result.SourceImagePath) ?? result.ImageId;
            _previewStage.SetPreviewImage(previewBytes, caption);
        }
    }

    private void RefreshHeaderCards()
    {
        var snapshot = _runtimeHost.GetSnapshot();
        var packageName = _loadedPackage?.Manifest.PackageName ?? "未加载";
        var stateDetail = !string.IsNullOrWhiteSpace(_selectedImagePath)
            ? $"当前图片：{Path.GetFileName(_selectedImagePath)}"
            : !string.IsNullOrWhiteSpace(_selectedFolderPath)
                ? $"当前目录：{Path.GetFileName(_selectedFolderPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))}"
                : $"当前运行包：{packageName}";
        _overviewCard.UpdateRuntimeState(snapshot.State, stateDetail);

        var localConfig = _hardwareSettingsService.GetCurrentConfig();

        if (_capabilities.ShowCameraStatus)
        {
            var cam = StationStatusEvaluator.EvaluateCameraStatus(_loadedPackage, _cameraManager, _activeSiteProfile);
            _overviewCard.UpdateCameraStatus(cam.StatusText, cam.State, cam.DetailText);
        }

        if (_capabilities.ShowPlcStatus)
        {
            var plc = StationStatusEvaluator.EvaluatePlcStatus(_loadedPackage, _profileResolver, _lifecycleCoordinator, localConfig, _activeSiteProfile);
            _overviewCard.UpdatePlcStatus(plc.StatusText, plc.State, plc.DetailText);
        }

        var showPreflight = StationStatusEvaluator.ShouldShowDevicePreflight(_loadedPackage, localConfig, _activeSiteProfile);
        if (showPreflight)
        {
            var preflight = StationStatusEvaluator.EvaluateDevicePreflight(_loadedPackage, localConfig, _activeSiteProfile);
            _overviewCard.UpdateDevicePreflight(true, preflight.StatusText, preflight.State, preflight.DetailText);
        }
        else
        {
            _overviewCard.UpdateDevicePreflight(false, string.Empty, AntdUI.TState.Default, string.Empty);
        }

        var pkgSummary = StationStatusEvaluator.EvaluatePackageSummary(_loadedPackage, localConfig, _activeSiteProfile);
        _overviewCard.UpdatePackageSummary(pkgSummary.Name, pkgSummary.NameColor, pkgSummary.Detail);

        _metricsCard.UpdateProduction(snapshot.SessionOutcomeStatistics);

        var latestResult = _recentResults.FirstOrDefault();
        var verdictText = latestResult != null
            ? StationStatusEvaluator.FormatCanonicalOutcome(latestResult)
            : snapshot.State switch
            {
                RuntimeHostState.Running => "运行中",
                RuntimeHostState.Stopping => "停止中",
                RuntimeHostState.Faulted => "故障",
                RuntimeHostState.Loaded => "就绪",
                _ => "空闲"
            };
        var verdictDetail = latestResult != null
            ? $"诊断码：{latestResult.DiagnosticCode}"
            : "等待运行结果";
        _metricsCard.UpdateVerdict(verdictText, StationStatusEvaluator.ResolveVerdictColor(verdictText), verdictDetail);
        _metricsCard.UpdateTiming(
            latestResult?.ExecutionTimeMs,
            ComputeAverageMs(),
            ComputeP95Ms(),
            _durations.Count > 0);

        var localSettings = _settingsStore.Current;
        var stationId = string.IsNullOrWhiteSpace(localSettings.StationId) ? "未命名工位" : localSettings.StationId.Trim();
        var lineName = localSettings.LineName?.Trim();
        var syncStateText = _stationHubClient.IsConnected ? "已连接" : "未连接";
        var badgeText = $"{stationId} · {syncStateText}";
        StationTheme.SetBadgeIfChanged(
            _studioSyncBadge,
            badgeText,
            _stationHubClient.IsConnected ? AntdUI.TState.Success : AntdUI.TState.Default,
            _stationHubClient.IsConnected ? StationTheme.Ok : StationTheme.TextSecondary);
        var tipText = string.IsNullOrWhiteSpace(lineName)
            ? $"工位：{stationId} | Studio {syncStateText}（点击配置工位标识与连接）"
            : $"工位：{stationId} · 产线：{lineName} | Studio {syncStateText}（点击配置工位标识与连接）";
        if (!string.Equals(_topbarToolTip.GetToolTip(_studioSyncBadge), tipText, StringComparison.Ordinal))
        {
            _topbarToolTip.SetToolTip(_studioSyncBadge, tipText);
        }
    }

    private void UpdateButtonStates()
    {
        var snapshot = _runtimeHost.GetSnapshot();
        var hasPackage = _loadedPackage != null;
        var running = snapshot.State is RuntimeHostState.Running or RuntimeHostState.Stopping;
        var hasLastGood = !string.IsNullOrWhiteSpace(_settingsStore.Current.LastGoodPackagePath);

        _loadPackageButton.Enabled = !running && _capabilities.AllowLocalPackagePicker;
        _runSingleButton.Enabled = hasPackage && !running && _capabilities.ShowOfflineInputButtons;
        _runFolderButton.Enabled = hasPackage && !running;
        _stopButton.Enabled = running;
        SyncMoreMenuItems();
        _runtimeParameterPanel.SetEditingEnabled(hasPackage && !running && _capabilities.ShowRuntimeParameters);

        var hasSelectedVariable = _projectVariableCard.TryGetSelected(out var selectedVariable, out _);
        var canWriteVar = hasSelectedVariable && hasPackage && !running && _capabilities.CanEditGlobalVariables && selectedVariable.ManualWriteAllowed;
        _projectVariableCard.UpdateActionButtons(canWriteVar, canWriteVar);

        _previewStage.UpdateEmptyActionState(hasPackage, hasLastGood, running, _capabilities.InputMode);
    }

    private void RefreshProjectVariableMonitor()
    {
        var definitions = _loadedPackage?.GlobalVariables.Variables;
        var snapshots = _loadedPackage == null ? [] : _runtimeHost.GetProjectVariableSnapshots();
        _projectVariableCard.RefreshVariables(definitions, snapshots, _capabilities.CanEditGlobalVariables);
    }

    private async Task EditSelectedProjectVariableAsync()
    {
        if (!_projectVariableCard.TryGetSelected(out var definition, out var snapshot) ||
            !CanEditProjectVariable(definition))
        {
            return;
        }

        var currentText = ProjectVariableCard.FormatValue(snapshot.Value);
        var entered = ProjectVariableCard.PromptForValue(this, $"编辑 {definition.Name}", definition, currentText);
        if (entered == null)
        {
            return;
        }

        if (!TryParseProjectVariableValue(entered, definition.ValueType, out var typedValue, out var error))
        {
            MessageBox.Show(this, error, "值无效", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        try
        {
            await _runtimeHost.SetProjectVariableValueAsync(definition.Id, typedValue, snapshot.Version);
            RefreshProjectVariableMonitor();
            UpdateButtonStates();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "编辑全局变量失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private async Task ResetSelectedProjectVariableAsync()
    {
        if (!_projectVariableCard.TryGetSelected(out var definition, out var snapshot) ||
            !CanEditProjectVariable(definition))
        {
            return;
        }

        var result = MessageBox.Show(
            this,
            $"确定将“{definition.Name}”重置为初始值吗？",
            "重置全局变量",
            MessageBoxButtons.OKCancel,
            MessageBoxIcon.Question);
        if (result != DialogResult.OK)
        {
            return;
        }

        try
        {
            await _runtimeHost.ResetProjectVariableAsync(definition.Id, snapshot.Version);
            RefreshProjectVariableMonitor();
            UpdateButtonStates();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "重置全局变量失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private bool CanEditProjectVariable(ProjectGlobalVariableDefinition definition)
    {
        var snapshot = _runtimeHost.GetSnapshot();
        return _loadedPackage != null &&
               _capabilities.CanEditGlobalVariables &&
               definition.ManualWriteAllowed &&
               snapshot.State is not (RuntimeHostState.Running or RuntimeHostState.Stopping);
    }

    private static bool TryParseProjectVariableValue(
        string text,
        ProjectGlobalVariableValueType valueType,
        out object? value,
        out string error)
    {
        value = null;
        error = string.Empty;
        switch (valueType)
        {
            case ProjectGlobalVariableValueType.String:
                value = text;
                return true;
            case ProjectGlobalVariableValueType.Int64:
                if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var longValue))
                {
                    value = longValue;
                    return true;
                }

                error = "请输入有效整数。";
                return false;
            case ProjectGlobalVariableValueType.Double:
                if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var doubleValue))
                {
                    value = doubleValue;
                    return true;
                }

                error = "请输入有效数值。";
                return false;
            case ProjectGlobalVariableValueType.Boolean:
                if (bool.TryParse(text, out var boolValue))
                {
                    value = boolValue;
                    return true;
                }

                error = "请输入 true 或 false。";
                return false;
            default:
                error = $"不支持的变量类型 '{valueType}'。";
                return false;
        }
    }

    private void AppendLog(string message)
    {
        var retained = _loadedPackage?.RuntimeProfile.LogRetainedLineCount ?? DefaultLogRetainedLineCount;
        _runtimeLogCard.AppendLog(message, retained);
    }

    private void LoadPreviewFromFile(string path)
    {
        try
        {
            _previewStage.SetPreviewImage(File.ReadAllBytes(path), Path.GetFileName(path));
        }
        catch (Exception ex)
        {
            AppendLog($"预览加载失败：{ex.Message}");
        }
    }

    private void ShowStudioConnectionDialog()
    {
        using var dialog = new StudioConnectionDialog(
            _syncSettingsStore,
            _stationHubClient,
            _studioConnectionTester,
            _settingsStore);
        dialog.ShowDialog(this);
        RefreshHeaderCards();
    }

    private void LogDevicePreflightWarningIfNeeded(RuntimePackage? package)
    {
        if (package?.Flow == null)
        {
            return;
        }

        var preflight = _hardwareSettingsService.EvaluateDevicePreflight(package, _activeSiteProfile);
        if (!preflight.IsReady)
        {
            AppendLog($"设备预检告警（缺失 {preflight.Issues.Count} 项）：{RuntimeDevicePreflightEvaluator.FormatCompactSummary(preflight)}");
        }
    }

    private void ShowHardwareSettingsDialog()
    {
        using var dialog = new HardwareSettingsDialog(_hardwareSettingsService);
        dialog.ShowDialog(this);
        RefreshHeaderCards();
    }

    private void ConfigureMoreMenu()
    {
        StationTheme.StyleContextMenu(_moreMenu);

        _loadLastGoodMenuItem.Click += async (_, _) => await LoadLastGoodPackageAsync();
        _rollbackPackageMenuItem.Click += async (_, _) => await RollbackPackageFromMenuAsync();
        _chooseImageMenuItem.Click += (_, _) => ChooseImage();
        _chooseFolderMenuItem.Click += (_, _) => ChooseFolder();
        _hardwareSettingsMenuItem.Click += (_, _) => ShowHardwareSettingsDialog();
        _studioConnectionMenuItem.Click += (_, _) => ShowStudioConnectionDialog();
        _toggleThemeMenuItem.Click += (_, _) => ToggleThemePreference();

        _moreMenu.Items.Add(_loadLastGoodMenuItem);
        _moreMenu.Items.Add(_rollbackPackageMenuItem);
        _moreMenu.Items.Add(_chooseImageMenuItem);
        _moreMenu.Items.Add(_chooseFolderMenuItem);
        _moreMenu.Items.Add(new ToolStripSeparator());
        _moreMenu.Items.Add(_hardwareSettingsMenuItem);
        _moreMenu.Items.Add(_studioConnectionMenuItem);
        _moreMenu.Items.Add(new ToolStripSeparator());
        _moreMenu.Items.Add(_toggleThemeMenuItem);
        _moreMenu.Opening += (_, _) => SyncMoreMenuItems();
    }

    private void ShowMoreMenu()
    {
        SyncMoreMenuItems();
        _moreMenu.Show(_moreMenuButton, new Point(0, _moreMenuButton.Height + 4));
    }

    private void SyncMoreMenuItems()
    {
        var snapshot = _runtimeHost.GetSnapshot();
        var running = snapshot.State is RuntimeHostState.Running or RuntimeHostState.Stopping;
        var localSettings = _settingsStore.Current;
        var hasLastGood = !string.IsNullOrWhiteSpace(localSettings.LastGoodPackagePath);

        _loadLastGoodMenuItem.Visible = _capabilities.AllowLocalPackagePicker;
        _loadLastGoodMenuItem.Enabled = !running && _capabilities.AllowLocalPackagePicker && hasLastGood;

        _rollbackPackageMenuItem.Visible = _packageDeploymentService != null;
        _rollbackPackageMenuItem.Enabled = !running && _packageDeploymentService != null;

        _chooseImageMenuItem.Visible = _capabilities.ShowOfflineInputButtons;
        _chooseImageMenuItem.Enabled = !running && _capabilities.ShowOfflineInputButtons;

        _chooseFolderMenuItem.Enabled = !running;

        _hardwareSettingsMenuItem.Visible = _capabilities.AllowHardwareSettings;
        _hardwareSettingsMenuItem.Enabled = !running && _capabilities.AllowHardwareSettings;

        var savedIsDark = string.Equals(localSettings.Theme, "dark", StringComparison.OrdinalIgnoreCase);
        var pendingRestart = !string.Equals(localSettings.Theme, StationTheme.CurrentTheme, StringComparison.OrdinalIgnoreCase);
        var targetLabel = savedIsDark ? "切换为浅色主题" : "切换为暗室深色主题";
        _toggleThemeMenuItem.Text = pendingRestart ? $"{targetLabel}（重启后生效）" : targetLabel;
    }

    private async Task RollbackPackageFromMenuAsync()
    {
        if (_packageDeploymentService == null)
        {
            return;
        }

        var confirm = MessageBox.Show(
            this,
            "确定要回退并加载上一可用运行包版本吗？当前现场参数将按工程维度保留。",
            "确认回退运行包",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Question);
        if (confirm != DialogResult.Yes)
        {
            return;
        }

        try
        {
            var message = await _packageDeploymentService.RollbackAsync();
            SyncLoadedPackageFromRuntimeHost();
            ApplySnapshot(_runtimeHost.GetSnapshot());
            RefreshHeaderCards();
            UpdateButtonStates();
            AppendLog(message);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "回退运行包失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
            AppendLog($"回退运行包失败：{ex.Message}");
        }
    }

    private void ToggleThemePreference()
    {
        var currentSaved = _settingsStore.Current.Theme;
        var nextTheme = string.Equals(currentSaved, "dark", StringComparison.OrdinalIgnoreCase) ? "light" : "dark";
        _settingsStore.UpdateTheme(nextTheme);
        var themeName = nextTheme == "dark" ? "暗室深色主题" : "浅色主题";
        AppendLog($"外观主题偏好已切换为{themeName}，重新启动 ClearVision 工作站后生效。");
        MessageBox.Show(
            this,
            $"已保存为{themeName}，重新启动 ClearVision 工作站后生效。",
            "外观主题已更新",
            MessageBoxButtons.OK,
            MessageBoxIcon.Information);
    }

    internal static Size ComputeInitialWindowSize(int deviceDpi, Rectangle? workingArea)
    {
        var scale = deviceDpi > 96 ? Math.Min(deviceDpi / 96f, 1.25f) : 1f;
        var targetWidth = (int)Math.Round(1360 * scale);
        var targetHeight = (int)Math.Round(880 * scale);
        if (workingArea is { Width: > 0, Height: > 0 } area)
        {
            targetWidth = Math.Min(targetWidth, Math.Max(1120, area.Width - 40));
            targetHeight = Math.Min(targetHeight, Math.Max(720, area.Height - 40));
        }

        return new Size(targetWidth, targetHeight);
    }

    internal static int ScaleSidebarWidth(int baseWidth, int deviceDpi)
    {
        var scale = deviceDpi > 96 ? Math.Min(deviceDpi / 96f, 1.25f) : 1f;
        return (int)Math.Round(baseWidth * scale);
    }

    private void ScheduleLastRunPersist(string runId)
    {
        if (string.IsNullOrWhiteSpace(runId))
        {
            return;
        }

        _pendingLastRunIdToPersist = runId;
        FlushPendingLastRun(force: false);
    }

    private void FlushPendingLastRun(bool force)
    {
        var pending = _pendingLastRunIdToPersist;
        if (string.IsNullOrWhiteSpace(pending))
        {
            return;
        }

        var now = DateTimeOffset.UtcNow;
        if (!force && now - _lastPersistedRunAtUtc < LastRunPersistInterval)
        {
            return;
        }

        _pendingLastRunIdToPersist = null;
        _lastPersistedRunAtUtc = now;
        try
        {
            _settingsStore.UpdateLastRun(pending);
        }
        catch
        {
            // Non-critical persistence should never block inspection flow.
        }
    }

    private void Ui(Action action)
    {
        if (IsDisposed)
        {
            return;
        }

        if (InvokeRequired)
        {
            BeginInvoke(() =>
            {
                if (!IsDisposed)
                {
                    action();
                }
            });
            return;
        }

        action();
    }

    private double ComputeAverageMs() => _durations.Count == 0 ? 0 : _durations.Average();

    private double ComputeP95Ms()
    {
        if (_durations.Count == 0)
        {
            return 0;
        }

        var ordered = _durations.OrderBy(value => value).ToArray();
        var index = Math.Clamp((int)Math.Ceiling(ordered.Length * 0.95) - 1, 0, ordered.Length - 1);
        return ordered[index];
    }

    private static Panel CreateToolbarDivider()
    {
        return new Panel
        {
            Width = 1,
            Height = 20,
            BackColor = StationTheme.Border,
            Margin = new Padding(2, 6, 6, 0)
        };
    }

    private static bool ProfilesMatch(RuntimeSiteProfile? left, RuntimeSiteProfile? right)
    {
        if (left == null || right == null)
        {
            return left == null && right == null;
        }

        return string.Equals(left.ProfileId, right.ProfileId, StringComparison.Ordinal) &&
               string.Equals(left.PackageId, right.PackageId, StringComparison.Ordinal) &&
               string.Equals(left.FlowHash, right.FlowHash, StringComparison.OrdinalIgnoreCase) &&
               left.Revision == right.Revision &&
               left.UpdatedAtUtc == right.UpdatedAtUtc &&
               left.Overrides.Count == right.Overrides.Count &&
               left.Overrides
                   .OrderBy(item => item.ParameterId, StringComparer.Ordinal)
                   .Zip(
                       right.Overrides.OrderBy(item => item.ParameterId, StringComparer.Ordinal),
                       (leftOverride, rightOverride) =>
                           string.Equals(leftOverride.ParameterId, rightOverride.ParameterId, StringComparison.Ordinal) &&
                           string.Equals(leftOverride.Value.GetRawText(), rightOverride.Value.GetRawText(), StringComparison.Ordinal))
                   .All(match => match);
    }

    private static string ResolvePackageDirectory(string selectedPath)
    {
        if (string.IsNullOrWhiteSpace(selectedPath))
        {
            throw new InvalidOperationException("未选择运行包目录。");
        }

        var normalized = Path.GetFullPath(selectedPath);
        if (!Directory.Exists(normalized))
        {
            throw new DirectoryNotFoundException($"目录不存在：{normalized}");
        }

        if (File.Exists(Path.Combine(normalized, "package.json")))
        {
            return normalized;
        }

        var candidateDirectories = Directory
            .EnumerateDirectories(normalized)
            .Where(path => File.Exists(Path.Combine(path, "package.json")))
            .ToList();

        if (candidateDirectories.Count == 1)
        {
            return candidateDirectories[0];
        }

        if (candidateDirectories.Count > 1)
        {
            throw new InvalidOperationException("你当前选择的是运行包上一级目录，且里面包含多个运行包。请进入具体的导出包子文件夹后再加载。");
        }

        throw new InvalidOperationException("所选目录不是有效的运行包目录。请确认该目录下包含 package.json。");
    }

    private static string? TryReadDeployedPackageVersion(string resolvedPackagePath)
    {
        try
        {
            var candidates = new[]
            {
                Path.Combine(resolvedPackagePath, "manifest.json"),
                Path.Combine(Path.GetDirectoryName(resolvedPackagePath) ?? string.Empty, "manifest.json")
            };
            foreach (var manifestPath in candidates)
            {
                if (string.IsNullOrWhiteSpace(manifestPath) || !File.Exists(manifestPath))
                {
                    continue;
                }

                var manifest = JsonSerializer.Deserialize<StationPackageManifestDto>(
                    File.ReadAllText(manifestPath),
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                if (!string.IsNullOrWhiteSpace(manifest?.PackageVersion))
                {
                    return manifest.PackageVersion.Trim();
                }
            }
        }
        catch
        {
            // Ignore missing or unreadable deployment manifest.
        }

        return null;
    }
}
