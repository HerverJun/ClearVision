using ClearVision.Product.Runtime.Abstractions;
using ClearVision.Product.Station.Sync;

namespace ClearVision.Product.Station;

public sealed class StudioConnectionDialog : Form
{
    private readonly StationSyncSettingsStore _settingsStore;
    private readonly StationHubClient _hubClient;
    private readonly StationStudioConnectionTester _connectionTester;
    private readonly StationLanDiscoveryClient _discoveryClient = new();
    private readonly System.Windows.Forms.Timer _statusTimer = new();
    private readonly CheckBox _enabledCheckBox = new();
    private readonly ListBox _discoveredListBox = new();
    private readonly Button _scanLanButton = new();
    private readonly TextBox _studioBaseUrlTextBox = new();
    private readonly TextBox _sharedTokenTextBox = new();
    private readonly Button _toggleTokenButton = new();
    private readonly Button _testConnectionButton = new();
    private readonly Button _saveAndConnectButton = new();
    private readonly Button _disableSyncButton = new();
    private readonly Label _connectionStatusLabel = new();
    private readonly Label _targetHubLabel = new();
    private readonly Label _lastErrorLabel = new();
    private readonly Label _settingsPathLabel = new();
    private readonly Label _operationMessageLabel = new();
    private readonly List<StationDiscoveredStudioDto> _discoveredStudios = [];
    private CancellationTokenSource? _scanCts;
    private bool _isBusy;

    public StudioConnectionDialog(
        StationSyncSettingsStore settingsStore,
        StationHubClient hubClient,
        StationStudioConnectionTester connectionTester)
    {
        _settingsStore = settingsStore;
        _hubClient = hubClient;
        _connectionTester = connectionTester;

        Text = "Studio 连接";
        Width = 680;
        Height = 620;
        MinimumSize = new Size(580, 540);
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        AutoScaleMode = AutoScaleMode.Dpi;
        BackColor = Color.White;

        BuildUi();
        LoadSettings();
        RefreshConnectionStatus();

        _statusTimer.Interval = 1000;
        _statusTimer.Tick += (_, _) => RefreshConnectionStatus();
        _statusTimer.Start();

        Shown += async (_, _) => await ScanStudiosAsync(autoTriggered: true);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        CancelOngoingScan();
        _statusTimer.Stop();
        _statusTimer.Dispose();
        base.OnFormClosed(e);
    }

    private void BuildUi()
    {
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 6,
            Padding = new Padding(16),
            BackColor = Color.White
        };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        Controls.Add(root);

        root.Controls.Add(new Label
        {
            Text = "点击下方自动发现的 Studio 一键填充，或直接输入 Studio 所在电脑的 IP（如 192.168.1.10）。局域网免密直连模式下口令可留空。",
            AutoSize = true,
            MaximumSize = new Size(620, 0),
            ForeColor = Color.DimGray,
            Margin = new Padding(0, 0, 0, 10)
        }, 0, 0);

        root.Controls.Add(BuildDiscoveryPanel(), 0, 1);
        root.Controls.Add(BuildInputPanel(), 0, 2);
        root.Controls.Add(BuildStatusPanel(), 0, 3);

        _operationMessageLabel.AutoSize = true;
        _operationMessageLabel.MaximumSize = new Size(620, 0);
        _operationMessageLabel.ForeColor = Color.DimGray;
        _operationMessageLabel.Margin = new Padding(0, 8, 0, 8);
        root.Controls.Add(_operationMessageLabel, 0, 4);

        root.Controls.Add(BuildButtonPanel(), 0, 5);
    }

    private Control BuildDiscoveryPanel()
    {
        var container = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            ColumnCount = 2,
            RowCount = 2,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Margin = new Padding(0, 0, 0, 12)
        };
        container.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        container.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        container.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        container.RowStyles.Add(new RowStyle(SizeType.Absolute, 86));

        var headerLabel = new Label
        {
            Text = "局域网 / 本机可用 Studio（单击填充，双击直接连接）",
            AutoSize = true,
            Font = new Font(SystemFonts.DefaultFont, FontStyle.Bold),
            Margin = new Padding(0, 4, 8, 6)
        };
        ConfigureButton(_scanLanButton, "扫描局域网", async (_, _) => await ScanStudiosAsync(autoTriggered: false));
        _scanLanButton.Margin = new Padding(0, 0, 0, 6);

        _discoveredListBox.Dock = DockStyle.Fill;
        _discoveredListBox.IntegralHeight = false;
        _discoveredListBox.SelectedIndexChanged += (_, _) => ApplySelectedDiscoveredStudio(autoConnect: false);
        _discoveredListBox.DoubleClick += (_, _) => ApplySelectedDiscoveredStudio(autoConnect: true);

        container.Controls.Add(headerLabel, 0, 0);
        container.Controls.Add(_scanLanButton, 1, 0);
        container.Controls.Add(_discoveredListBox, 0, 1);
        container.SetColumnSpan(_discoveredListBox, 2);
        return container;
    }

    private Control BuildInputPanel()
    {
        var panel = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            ColumnCount = 2,
            RowCount = 3,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Margin = new Padding(0, 0, 0, 12)
        };
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 110));
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        _enabledCheckBox.Text = "启用与 Studio 同步";
        _enabledCheckBox.AutoSize = true;
        _enabledCheckBox.Margin = new Padding(0, 0, 0, 8);
        panel.Controls.Add(_enabledCheckBox, 1, 0);

        panel.Controls.Add(CreateFieldLabel("Studio 地址"), 0, 1);
        _studioBaseUrlTextBox.Dock = DockStyle.Fill;
        _studioBaseUrlTextBox.PlaceholderText = "例如 192.168.1.10 或 http://192.168.1.10:5000";
        _studioBaseUrlTextBox.Margin = new Padding(0, 0, 0, 8);
        _studioBaseUrlTextBox.TextChanged += (_, _) => RefreshTargetHub();
        panel.Controls.Add(_studioBaseUrlTextBox, 1, 1);

        panel.Controls.Add(CreateFieldLabel("连接口令(选填)"), 0, 2);
        panel.Controls.Add(BuildTokenInput(), 1, 2);

        return panel;
    }

    private Control BuildTokenInput()
    {
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            Margin = new Padding(0)
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        _sharedTokenTextBox.Dock = DockStyle.Fill;
        _sharedTokenTextBox.UseSystemPasswordChar = true;
        _sharedTokenTextBox.PlaceholderText = "Studio 开启局域网免密直连时可留空";
        _sharedTokenTextBox.Margin = new Padding(0, 0, 8, 0);

        ConfigureButton(_toggleTokenButton, "显示", (_, _) => ToggleTokenVisibility());
        layout.Controls.Add(_sharedTokenTextBox, 0, 0);
        layout.Controls.Add(_toggleTokenButton, 1, 0);
        return layout;
    }

    private Control BuildStatusPanel()
    {
        var panel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 4,
            BackColor = Color.FromArgb(248, 250, 252),
            Padding = new Padding(12),
            Margin = new Padding(0)
        };
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 112));
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (var i = 0; i < 4; i += 1)
        {
            panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        }

        AddInfoRow(panel, 0, "当前状态", _connectionStatusLabel);
        AddInfoRow(panel, 1, "目标 Hub", _targetHubLabel);
        AddInfoRow(panel, 2, "最近错误", _lastErrorLabel);
        AddInfoRow(panel, 3, "配置文件", _settingsPathLabel);
        return panel;
    }

    private Control BuildButtonPanel()
    {
        var panel = new FlowLayoutPanel
        {
            Dock = DockStyle.Right,
            FlowDirection = FlowDirection.RightToLeft,
            AutoSize = true,
            WrapContents = false,
            Margin = new Padding(0)
        };

        var cancelButton = new Button { Text = "取消", DialogResult = DialogResult.Cancel };
        ConfigureButton(cancelButton, "取消", (_, _) => Close());
        ConfigureButton(_disableSyncButton, "关闭同步", (_, _) => DisableSync());
        ConfigureButton(_saveAndConnectButton, "保存并连接", (_, _) => SaveAndConnect());
        ConfigureButton(_testConnectionButton, "测试连接", async (_, _) => await TestConnectionAsync());

        panel.Controls.Add(cancelButton);
        panel.Controls.Add(_disableSyncButton);
        panel.Controls.Add(_saveAndConnectButton);
        panel.Controls.Add(_testConnectionButton);
        return panel;
    }

    private void LoadSettings()
    {
        var settings = _settingsStore.Current;
        _enabledCheckBox.Checked = settings.Enabled;
        _studioBaseUrlTextBox.Text = settings.StudioBaseUrl;
        _sharedTokenTextBox.Text = settings.SharedToken;
        _settingsPathLabel.Text = settings.SettingsPath;
        RefreshTargetHub();
    }

    private async Task ScanStudiosAsync(bool autoTriggered)
    {
        if (IsDisposed || Disposing)
        {
            return;
        }

        CancelOngoingScan();
        _scanCts = new CancellationTokenSource();
        var token = _scanCts.Token;

        _scanLanButton.Enabled = false;
        _operationMessageLabel.Text = "正在扫描本机及局域网内开启的 Studio...";
        try
        {
            var found = await _discoveryClient.DiscoverAsync(
                TimeSpan.FromMilliseconds(1200),
                cancellationToken: token);

            if (IsDisposed || Disposing || token.IsCancellationRequested)
            {
                return;
            }

            _discoveredStudios.Clear();
            _discoveredStudios.AddRange(found);
            _discoveredListBox.Items.Clear();

            foreach (var studio in _discoveredStudios)
            {
                var authLabel = studio.RequiresToken ? "需口令" : "免密直连";
                var machine = string.IsNullOrWhiteSpace(studio.MachineName) ? "Studio" : studio.MachineName;
                _discoveredListBox.Items.Add($"{machine}  |  {studio.StudioBaseUrl}  |  {authLabel}");
            }

            if (_discoveredStudios.Count == 0)
            {
                _operationMessageLabel.Text = autoTriggered
                    ? "未自动发现局域网 Studio，您也可以直接输入 IP 地址连接。"
                    : "未扫描到开启中的 Studio（请确认 Studio 已开启局域网或本机接入，并放行防火墙 UDP 5099）。";
            }
            else
            {
                _operationMessageLabel.Text = $"发现 {_discoveredStudios.Count} 台可用 Studio，单击填入地址，双击立即连接。";
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (!IsDisposed && !Disposing)
            {
                _operationMessageLabel.Text = $"局域网扫描失败：{ex.Message}";
            }
        }
        finally
        {
            if (!IsDisposed && !Disposing)
            {
                _scanLanButton.Enabled = !_isBusy;
            }
        }
    }

    private void ApplySelectedDiscoveredStudio(bool autoConnect)
    {
        var index = _discoveredListBox.SelectedIndex;
        if (index < 0 || index >= _discoveredStudios.Count)
        {
            return;
        }

        var studio = _discoveredStudios[index];
        _studioBaseUrlTextBox.Text = studio.StudioBaseUrl;
        _enabledCheckBox.Checked = true;
        if (!studio.RequiresToken)
        {
            _sharedTokenTextBox.Text = string.Empty;
            _operationMessageLabel.Text = $"已选择免密直连 Studio：{studio.StudioBaseUrl}（无需填写口令）。";
        }
        else
        {
            _operationMessageLabel.Text = $"已选择 Studio：{studio.StudioBaseUrl}（该 Studio 已开启口令校验，请确认口令一致）。";
        }

        if (autoConnect && (!studio.RequiresToken || !string.IsNullOrWhiteSpace(_sharedTokenTextBox.Text)))
        {
            SaveAndConnect();
        }
    }

    private async Task TestConnectionAsync()
    {
        var settings = BuildSettings(enabled: true);
        if (!ValidateSettings(settings))
        {
            return;
        }

        _studioBaseUrlTextBox.Text = settings.StudioBaseUrl;
        SetBusy(true);
        _operationMessageLabel.Text = "正在测试 Studio /health 和 SignalR 入口...";
        try
        {
            var result = await _connectionTester.TestAsync(settings);
            _operationMessageLabel.Text = result.Message;
            MessageBox.Show(
                this,
                result.Message,
                result.Success ? "测试成功" : "测试失败",
                MessageBoxButtons.OK,
                result.Success ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
        }
        finally
        {
            SetBusy(false);
            RefreshConnectionStatus();
        }
    }

    private void SaveAndConnect()
    {
        var shouldEnable = _enabledCheckBox.Checked;
        if (!shouldEnable)
        {
            DisableSync();
            return;
        }

        var settings = BuildSettings(enabled: true);
        if (!ValidateSettings(settings))
        {
            return;
        }

        _studioBaseUrlTextBox.Text = settings.StudioBaseUrl;
        var saved = _settingsStore.SaveConnectionSettings(settings);
        _operationMessageLabel.Text = string.IsNullOrWhiteSpace(saved.SharedToken)
            ? "已保存配置（免密模式），正在实时连接 Studio..."
            : "已保存配置，正在实时连接 Studio...";
        _targetHubLabel.Text = saved.ResolvedStudioHubUrl;
        RefreshConnectionStatus();
    }

    private void DisableSync()
    {
        var settings = BuildSettings(enabled: false);
        _enabledCheckBox.Checked = false;
        _settingsStore.SaveConnectionSettings(settings);
        _operationMessageLabel.Text = "已关闭同步，Station 将停止向 Studio 上报。";
        RefreshConnectionStatus();
    }

    private StationSyncConnectionSettings BuildSettings(bool enabled)
    {
        var baseUrl = StationLanDiscoveryClient.NormalizeStudioBaseUrlInput(_studioBaseUrlTextBox.Text);
        return new StationSyncConnectionSettings
        {
            Enabled = enabled,
            StudioBaseUrl = baseUrl,
            StudioHubUrl = StationSyncOptions.ResolveStudioHubUrl(baseUrl, string.Empty),
            SharedToken = _sharedTokenTextBox.Text.Trim(),
            SettingsPath = _settingsStore.SettingsPath
        };
    }

    private bool ValidateSettings(StationSyncConnectionSettings settings)
    {
        if (string.IsNullOrWhiteSpace(settings.StudioBaseUrl))
        {
            MessageBox.Show(this, "请填写 Studio 地址（或从上方扫描列表中点选）。", "Studio 连接", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }

        if (!Uri.TryCreate(settings.StudioBaseUrl, UriKind.Absolute, out var baseUri) ||
            (baseUri.Scheme != Uri.UriSchemeHttp && baseUri.Scheme != Uri.UriSchemeHttps))
        {
            MessageBox.Show(this, "Studio 地址格式无效，例如 192.168.1.10 或 http://192.168.1.10:5000。", "Studio 连接", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }

        return true;
    }

    private void RefreshConnectionStatus()
    {
        _connectionStatusLabel.Text = _hubClient.IsConnected
            ? $"已连接 ({_hubClient.ConnectionState})"
            : $"未连接 ({_hubClient.ConnectionState})";
        _connectionStatusLabel.ForeColor = _hubClient.IsConnected ? Color.SeaGreen : Color.DimGray;
        _lastErrorLabel.Text = string.IsNullOrWhiteSpace(_hubClient.LastErrorMessage)
            ? "-"
            : _hubClient.LastErrorMessage;
        RefreshTargetHub();
    }

    private void RefreshTargetHub()
    {
        var baseUrl = StationLanDiscoveryClient.NormalizeStudioBaseUrlInput(_studioBaseUrlTextBox.Text);
        var hubUrl = StationSyncOptions.ResolveStudioHubUrl(baseUrl, string.Empty);
        _targetHubLabel.Text = string.IsNullOrWhiteSpace(hubUrl) ? "-" : hubUrl;
    }

    private void ToggleTokenVisibility()
    {
        _sharedTokenTextBox.UseSystemPasswordChar = !_sharedTokenTextBox.UseSystemPasswordChar;
        _toggleTokenButton.Text = _sharedTokenTextBox.UseSystemPasswordChar ? "显示" : "隐藏";
    }

    private void SetBusy(bool busy)
    {
        _isBusy = busy;
        _testConnectionButton.Enabled = !busy;
        _saveAndConnectButton.Enabled = !busy;
        _disableSyncButton.Enabled = !busy;
        _toggleTokenButton.Enabled = !busy;
        _scanLanButton.Enabled = !busy;
    }

    private void CancelOngoingScan()
    {
        if (_scanCts == null)
        {
            return;
        }

        try
        {
            _scanCts.Cancel();
            _scanCts.Dispose();
        }
        catch
        {
        }
        finally
        {
            _scanCts = null;
        }
    }

    private static Label CreateFieldLabel(string text)
    {
        return new Label
        {
            Text = text,
            AutoSize = true,
            TextAlign = ContentAlignment.MiddleLeft,
            Margin = new Padding(0, 4, 8, 8)
        };
    }

    private static void AddInfoRow(TableLayoutPanel panel, int row, string title, Label valueLabel)
    {
        panel.Controls.Add(new Label
        {
            Text = title,
            AutoSize = true,
            Font = new Font(SystemFonts.DefaultFont, FontStyle.Bold),
            Margin = new Padding(0, 0, 8, 6)
        }, 0, row);

        valueLabel.AutoSize = true;
        valueLabel.MaximumSize = new Size(460, 0);
        valueLabel.Margin = new Padding(0, 0, 0, 6);
        panel.Controls.Add(valueLabel, 1, row);
    }

    private static void ConfigureButton(Button button, string text, EventHandler onClick)
    {
        button.Text = text;
        button.AutoSize = true;
        button.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        button.Padding = new Padding(10, 5, 10, 5);
        button.Margin = new Padding(8, 0, 0, 0);
        button.FlatStyle = FlatStyle.System;
        button.Click += onClick;
    }
}
