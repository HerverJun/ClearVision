using System.Drawing.Drawing2D;
using ClearVision.Product.Runtime.Abstractions;
using ClearVision.Product.Station.Sync;
using ClearVision.Product.Station.UI;

namespace ClearVision.Product.Station;

public sealed class StudioConnectionDialog : Form
{
    private static readonly Color OkPillBorder = Color.FromArgb(0xB4, 0xDF, 0xD3);
    private static readonly Color WarnPillBorder = Color.FromArgb(0xE8, 0xC8, 0x90);

    private readonly StationSyncSettingsStore _settingsStore;
    private readonly StationLocalSettingsStore? _localSettingsStore;
    private readonly StationHubClient _hubClient;
    private readonly StationStudioConnectionTester _connectionTester;
    private readonly StationLanDiscoveryClient _discoveryClient = new();
    private readonly System.Windows.Forms.Timer _statusTimer = new();
    private readonly AntdUI.Input _stationIdTextBox;
    private readonly AntdUI.Input _lineNameTextBox;
    private readonly AntdUI.Checkbox _enabledCheckBox;
    private readonly ListBox _discoveredListBox = new();
    private readonly Label _discoveryEmptyLabel = new();
    private readonly AntdUI.Button _scanLanButton;
    private readonly AntdUI.Input _studioBaseUrlTextBox;
    private readonly AntdUI.Input _sharedTokenTextBox;
    private readonly AntdUI.Button _toggleTokenButton;
    private readonly AntdUI.Button _testConnectionButton;
    private readonly AntdUI.Button _saveAndConnectButton;
    private readonly AntdUI.Button _disableSyncButton;
    private readonly AntdUI.Badge _connectionStatusBadge;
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
        StationStudioConnectionTester connectionTester,
        StationLocalSettingsStore? localSettingsStore = null)
    {
        _settingsStore = settingsStore;
        _localSettingsStore = localSettingsStore;
        _hubClient = hubClient;
        _connectionTester = connectionTester;

        _stationIdTextBox = StationTheme.CreateInput("例如 ST-01");
        _lineNameTextBox = StationTheme.CreateInput("例如 A线（选填）");
        _enabledCheckBox = StationTheme.CreateCheckbox("启用与 Studio 同步");
        _scanLanButton = StationTheme.CreateButton(
            "扫描局域网",
            AntdUI.TTypeMini.Default,
            async (_, _) => await ScanStudiosAsync(autoTriggered: false),
            height: 28);
        _studioBaseUrlTextBox = StationTheme.CreateInput("例如 192.168.1.10 或 http://192.168.1.10:5000");
        _sharedTokenTextBox = StationTheme.CreateInput("Studio 开启局域网免密直连时可留空", password: true);
        _toggleTokenButton = StationTheme.CreateButton(
            "显示",
            AntdUI.TTypeMini.Default,
            (_, _) => ToggleTokenVisibility(),
            height: 32);
        _testConnectionButton = StationTheme.CreateButton(
            "测试连接",
            AntdUI.TTypeMini.Default,
            async (_, _) => await TestConnectionAsync());
        _saveAndConnectButton = StationTheme.CreateButton(
            "保存并连接",
            AntdUI.TTypeMini.Primary,
            (_, _) => SaveAndConnect());
        _disableSyncButton = StationTheme.CreateButton(
            "关闭同步",
            AntdUI.TTypeMini.Error,
            (_, _) => DisableSync(),
            ghost: true);
        _connectionStatusBadge = StationTheme.CreateStatusBadge("未连接", AntdUI.TState.Default);

        Text = "工位标识与 Studio 连接";
        Width = 700;
        Height = 735;
        MinimumSize = new Size(640, 660);
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        AutoScaleMode = AutoScaleMode.Dpi;
        StationTheme.ConfigureWindowChrome(this, StationTheme.SurfaceSubtle);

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
            Padding = new Padding(16, 14, 16, 14),
            BackColor = StationTheme.BgCanvas
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        Controls.Add(root);

        var introLabel = new Label
        {
            Text = "点击下方自动发现的 Studio 一键填充，或直接输入 Studio 所在电脑的 IP（如 192.168.1.10）。局域网免密直连模式下口令可留空。",
            AutoSize = true,
            MaximumSize = new Size(640, 0),
            Font = StationTheme.CaptionFont,
            ForeColor = StationTheme.TextSecondary,
            BackColor = Color.Transparent,
            Margin = new Padding(2, 0, 2, 10)
        };
        root.Controls.Add(introLabel, 0, 0);

        root.Controls.Add(BuildDiscoveryCard(), 0, 1);
        root.Controls.Add(BuildInputCard(), 0, 2);
        root.Controls.Add(BuildStatusCard(), 0, 3);

        _operationMessageLabel.AutoSize = true;
        _operationMessageLabel.MaximumSize = new Size(640, 0);
        _operationMessageLabel.Font = StationTheme.CaptionFont;
        _operationMessageLabel.ForeColor = StationTheme.TextSecondary;
        _operationMessageLabel.BackColor = Color.Transparent;
        _operationMessageLabel.Margin = new Padding(2, 10, 2, 10);
        root.Controls.Add(_operationMessageLabel, 0, 4);

        root.Controls.Add(BuildButtonPanel(), 0, 5);
    }

    private Control BuildDiscoveryCard()
    {
        var card = StationTheme.CreateCard(new Padding(14, 12, 14, 12), autoHeight: true);
        card.Dock = DockStyle.Top;
        card.Margin = new Padding(0, 0, 0, 10);

        var container = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            ColumnCount = 2,
            RowCount = 2,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = StationTheme.Surface,
            Margin = new Padding(0)
        };
        container.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        container.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        container.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        container.RowStyles.Add(new RowStyle(SizeType.Absolute, 124));

        var titleStack = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            BackColor = StationTheme.Surface,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 0, 8, 8)
        };
        var headerLabel = StationTheme.CreateSectionTitle("自动发现 Studio");
        headerLabel.Margin = new Padding(0, 2, 8, 0);
        var subtitleLabel = StationTheme.CreateMutedLabel("单击填入地址，双击直接连接");
        subtitleLabel.Margin = new Padding(0, 4, 0, 0);
        titleStack.Controls.Add(headerLabel);
        titleStack.Controls.Add(subtitleLabel);

        _scanLanButton.Margin = new Padding(0, 0, 0, 8);

        var listBorderHost = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = StationTheme.Border,
            Padding = new Padding(1),
            Margin = new Padding(0)
        };

        var listInnerHost = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = StationTheme.Surface
        };

        _discoveredListBox.Dock = DockStyle.Fill;
        _discoveredListBox.BorderStyle = BorderStyle.None;
        _discoveredListBox.DrawMode = DrawMode.OwnerDrawFixed;
        _discoveredListBox.ItemHeight = 40;
        _discoveredListBox.IntegralHeight = false;
        _discoveredListBox.BackColor = StationTheme.Surface;
        _discoveredListBox.ForeColor = StationTheme.TextPrimary;
        _discoveredListBox.Font = StationTheme.BodyFont;
        StationTheme.EnableDoubleBuffering(_discoveredListBox);
        _discoveredListBox.DrawItem += OnDrawDiscoveredStudioItem;
        _discoveredListBox.Resize += (_, _) => _discoveredListBox.Invalidate();
        _discoveredListBox.SelectedIndexChanged += (_, _) => ApplySelectedDiscoveredStudio(autoConnect: false);
        _discoveredListBox.DoubleClick += (_, _) => ApplySelectedDiscoveredStudio(autoConnect: true);

        _discoveryEmptyLabel.Text = "正在扫描本机及局域网内开启的 Studio...";
        _discoveryEmptyLabel.Font = StationTheme.CaptionFont;
        _discoveryEmptyLabel.ForeColor = StationTheme.TextSubtle;
        _discoveryEmptyLabel.BackColor = StationTheme.Surface;
        _discoveryEmptyLabel.Dock = DockStyle.Fill;
        _discoveryEmptyLabel.TextAlign = ContentAlignment.MiddleCenter;
        _discoveryEmptyLabel.Visible = true;

        listInnerHost.Controls.Add(_discoveredListBox);
        listInnerHost.Controls.Add(_discoveryEmptyLabel);
        _discoveryEmptyLabel.BringToFront();
        listBorderHost.Controls.Add(listInnerHost);

        container.Controls.Add(titleStack, 0, 0);
        container.Controls.Add(_scanLanButton, 1, 0);
        container.Controls.Add(listBorderHost, 0, 1);
        container.SetColumnSpan(listBorderHost, 2);

        card.Controls.Add(container);
        return card;
    }

    private Control BuildInputCard()
    {
        var card = StationTheme.CreateCard(new Padding(14, 12, 14, 12), autoHeight: true);
        card.Dock = DockStyle.Top;
        card.Margin = new Padding(0, 0, 0, 10);

        var panel = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            ColumnCount = 2,
            RowCount = _localSettingsStore != null ? 5 : 4,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = StationTheme.Surface,
            Margin = new Padding(0)
        };
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 118));
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (var i = 0; i < panel.RowCount; i += 1)
        {
            panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        }

        var title = StationTheme.CreateSectionTitle(_localSettingsStore != null ? "工位标识与连接配置" : "连接配置");
        title.Margin = new Padding(0, 0, 0, 10);
        panel.Controls.Add(title, 0, 0);
        panel.SetColumnSpan(title, 2);

        var row = 1;
        if (_localSettingsStore != null)
        {
            panel.Controls.Add(CreateFieldLabel("工位 / 产线", bottomMargin: 10), 0, row);
            panel.Controls.Add(BuildStationIdentityInputs(), 1, row);
            row += 1;
        }

        _enabledCheckBox.Margin = new Padding(0, 0, 0, 10);
        panel.Controls.Add(_enabledCheckBox, 1, row);
        row += 1;

        panel.Controls.Add(CreateFieldLabel("Studio 地址", bottomMargin: 10), 0, row);
        _studioBaseUrlTextBox.Dock = DockStyle.Top;
        _studioBaseUrlTextBox.Margin = new Padding(0, 0, 0, 10);
        _studioBaseUrlTextBox.TextChanged += (_, _) => RefreshTargetHub();
        panel.Controls.Add(_studioBaseUrlTextBox, 1, row);
        row += 1;

        panel.Controls.Add(CreateFieldLabel("连接口令（选填）", bottomMargin: 0), 0, row);
        panel.Controls.Add(BuildTokenInput(), 1, row);

        card.Controls.Add(panel);
        return card;
    }

    private Control BuildStationIdentityInputs()
    {
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            ColumnCount = 2,
            RowCount = 1,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = StationTheme.Surface,
            Margin = new Padding(0, 0, 0, 10),
            Padding = new Padding(0)
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        _stationIdTextBox.Dock = DockStyle.Top;
        _stationIdTextBox.Margin = new Padding(0, 0, 8, 0);
        _lineNameTextBox.Dock = DockStyle.Top;
        _lineNameTextBox.Margin = new Padding(0);

        layout.Controls.Add(_stationIdTextBox, 0, 0);
        layout.Controls.Add(_lineNameTextBox, 1, 0);
        return layout;
    }

    private Control BuildTokenInput()
    {
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            ColumnCount = 2,
            RowCount = 1,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = StationTheme.Surface,
            Margin = new Padding(0),
            Padding = new Padding(0)
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        _sharedTokenTextBox.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        _sharedTokenTextBox.Margin = new Padding(0, 0, 8, 0);
        _toggleTokenButton.Anchor = AnchorStyles.Right;
        _toggleTokenButton.Margin = new Padding(0);

        layout.Controls.Add(_sharedTokenTextBox, 0, 0);
        layout.Controls.Add(_toggleTokenButton, 1, 0);
        return layout;
    }

    private Control BuildStatusCard()
    {
        var card = StationTheme.CreateCard(
            padding: new Padding(14, 11, 14, 11),
            background: StationTheme.SurfaceSubtle);
        card.Dock = DockStyle.Fill;
        card.Margin = new Padding(0);

        var panel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 6,
            BackColor = Color.Transparent,
            Margin = new Padding(0)
        };
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 96));
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (var i = 0; i < 5; i += 1)
        {
            panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        }

        panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var title = StationTheme.CreateSectionTitle("连接状态摘要");
        title.Margin = new Padding(0, 0, 0, 8);
        panel.Controls.Add(title, 0, 0);
        panel.SetColumnSpan(title, 2);

        AddInfoControlRow(panel, 1, "当前状态", _connectionStatusBadge);
        AddInfoRow(panel, 2, "目标 Hub", _targetHubLabel, StationTheme.MonoFont, StationTheme.TextPrimary);
        AddInfoRow(panel, 3, "最近错误", _lastErrorLabel, StationTheme.CaptionFont, StationTheme.TextSecondary);
        AddInfoRow(panel, 4, "配置文件", _settingsPathLabel, StationTheme.CaptionFont, StationTheme.TextSecondary);

        card.Controls.Add(panel);
        return card;
    }

    private Control BuildButtonPanel()
    {
        var bar = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            ColumnCount = 2,
            RowCount = 1,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = Color.Transparent,
            Margin = new Padding(0)
        };
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        bar.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        _disableSyncButton.Margin = new Padding(0);
        bar.Controls.Add(_disableSyncButton, 0, 0);

        var rightButtons = new FlowLayoutPanel
        {
            Dock = DockStyle.Right,
            FlowDirection = FlowDirection.RightToLeft,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = false,
            BackColor = Color.Transparent,
            Margin = new Padding(0)
        };

        var cancelButton = StationTheme.CreateButton("取消", AntdUI.TTypeMini.Default, (_, _) =>
        {
            DialogResult = DialogResult.Cancel;
            Close();
        }, ghost: true);

        _saveAndConnectButton.Margin = new Padding(8, 0, 0, 0);
        _testConnectionButton.Margin = new Padding(8, 0, 0, 0);
        cancelButton.Margin = new Padding(0);

        rightButtons.Controls.Add(_saveAndConnectButton);
        rightButtons.Controls.Add(_testConnectionButton);
        rightButtons.Controls.Add(cancelButton);

        bar.Controls.Add(rightButtons, 1, 0);
        return bar;
    }

    private void OnDrawDiscoveredStudioItem(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= _discoveredStudios.Count)
        {
            return;
        }

        var studio = _discoveredStudios[e.Index];
        var bounds = e.Bounds;
        var isSelected = (e.State & DrawItemState.Selected) == DrawItemState.Selected;

        var backColor = isSelected ? StationTheme.BrandSoft : StationTheme.Surface;
        using (var bgBrush = new SolidBrush(backColor))
        {
            e.Graphics.FillRectangle(bgBrush, bounds);
        }

        if (isSelected)
        {
            var accentRect = new Rectangle(bounds.Left, bounds.Top + 4, 3, Math.Max(4, bounds.Height - 8));
            using var accentBrush = new SolidBrush(StationTheme.Brand);
            e.Graphics.FillRectangle(accentBrush, accentRect);
        }

        if (e.Index < _discoveredStudios.Count - 1)
        {
            using var sepPen = new Pen(StationTheme.SurfaceMuted);
            e.Graphics.DrawLine(sepPen, bounds.Left + 10, bounds.Bottom - 1, bounds.Right - 10, bounds.Bottom - 1);
        }

        var pillText = studio.RequiresToken ? "需口令" : "免密直连";
        var pillBg = studio.RequiresToken ? StationTheme.WarnSoft : StationTheme.OkSoft;
        var pillBorder = studio.RequiresToken ? WarnPillBorder : OkPillBorder;
        var pillFg = studio.RequiresToken ? StationTheme.Warn : StationTheme.Ok;

        var pillTextSize = TextRenderer.MeasureText(
            e.Graphics,
            pillText,
            StationTheme.CaptionBoldFont,
            new Size(int.MaxValue, int.MaxValue),
            TextFormatFlags.NoPadding);
        var pillWidth = pillTextSize.Width + 16;
        const int pillHeight = 22;
        var pillRect = new Rectangle(
            bounds.Right - pillWidth - 10,
            bounds.Top + (bounds.Height - pillHeight) / 2,
            pillWidth,
            pillHeight);

        var previousSmoothing = e.Graphics.SmoothingMode;
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using (var pillPath = StationTheme.CreateRoundedRectPath(pillRect, pillHeight / 2))
        using (var pillBrush = new SolidBrush(pillBg))
        using (var pillPen = new Pen(pillBorder, 1f))
        {
            e.Graphics.FillPath(pillBrush, pillPath);
            e.Graphics.DrawPath(pillPen, pillPath);
        }

        e.Graphics.SmoothingMode = previousSmoothing;

        TextRenderer.DrawText(
            e.Graphics,
            pillText,
            StationTheme.CaptionBoldFont,
            pillRect,
            pillFg,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);

        var textLeft = bounds.Left + 12;
        var textWidth = Math.Max(40, pillRect.Left - textLeft - 10);
        var machine = string.IsNullOrWhiteSpace(studio.MachineName) ? "Studio" : studio.MachineName;

        var titleRect = new Rectangle(textLeft, bounds.Top + 4, textWidth, 18);
        var urlRect = new Rectangle(textLeft, bounds.Top + 21, textWidth, 16);

        TextRenderer.DrawText(
            e.Graphics,
            machine,
            StationTheme.BodyBoldFont,
            titleRect,
            StationTheme.TextPrimary,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

        TextRenderer.DrawText(
            e.Graphics,
            studio.StudioBaseUrl,
            StationTheme.MonoFont,
            urlRect,
            StationTheme.TextSecondary,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
    }

    private void LoadSettings()
    {
        if (_localSettingsStore != null)
        {
            var local = _localSettingsStore.Current;
            _stationIdTextBox.Text = local.StationId ?? string.Empty;
            _lineNameTextBox.Text = local.LineName ?? string.Empty;
        }

        var settings = _settingsStore.Current;
        _enabledCheckBox.Checked = settings.Enabled;
        _studioBaseUrlTextBox.Text = settings.StudioBaseUrl;
        _sharedTokenTextBox.Text = settings.SharedToken;
        StationTheme.SetLabelIfChanged(_settingsPathLabel, settings.SettingsPath);
        RefreshTargetHub();
    }

    private void PersistStationIdentityIfAvailable()
    {
        if (_localSettingsStore == null)
        {
            return;
        }

        var existing = _localSettingsStore.Current;
        var (stationId, lineName) = StationLocalSettingsStore.ResolvePersistedStationIdentity(
            _stationIdTextBox.Text,
            _lineNameTextBox.Text,
            existing.StationId);
        _localSettingsStore.UpdateStationIdentity(stationId, lineName);
        _stationIdTextBox.Text = _localSettingsStore.Current.StationId ?? string.Empty;
        _lineNameTextBox.Text = _localSettingsStore.Current.LineName ?? string.Empty;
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
        if (_discoveredStudios.Count == 0)
        {
            StationTheme.SetLabelIfChanged(_discoveryEmptyLabel, "正在扫描本机及局域网内开启的 Studio...");
            _discoveryEmptyLabel.Visible = true;
        }

        StationTheme.SetLabelIfChanged(_operationMessageLabel, "正在扫描本机及局域网内开启的 Studio...", StationTheme.TextSecondary);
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
            _discoveredListBox.BeginUpdate();
            try
            {
                _discoveredListBox.Items.Clear();
                foreach (var studio in _discoveredStudios)
                {
                    var authLabel = studio.RequiresToken ? "需口令" : "免密直连";
                    var machine = string.IsNullOrWhiteSpace(studio.MachineName) ? "Studio" : studio.MachineName;
                    _discoveredListBox.Items.Add($"{machine}  |  {studio.StudioBaseUrl}  |  {authLabel}");
                }
            }
            finally
            {
                _discoveredListBox.EndUpdate();
            }

            if (_discoveredStudios.Count == 0)
            {
                StationTheme.SetLabelIfChanged(_discoveryEmptyLabel, "未发现可用 Studio，可在下方手动输入 IP 地址连接");
                _discoveryEmptyLabel.Visible = true;
                StationTheme.SetLabelIfChanged(
                    _operationMessageLabel,
                    autoTriggered
                        ? "未自动发现局域网 Studio，您也可以直接输入 IP 地址连接。"
                        : "未扫描到开启中的 Studio（请确认 Studio 已开启局域网或本机接入，并放行防火墙 UDP 5099）。",
                    StationTheme.TextSecondary);
            }
            else
            {
                _discoveryEmptyLabel.Visible = false;
                StationTheme.SetLabelIfChanged(
                    _operationMessageLabel,
                    $"发现 {_discoveredStudios.Count} 台可用 Studio，单击填入地址，双击立即连接。",
                    StationTheme.Ok);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (!IsDisposed && !Disposing)
            {
                if (_discoveredStudios.Count == 0)
                {
                    StationTheme.SetLabelIfChanged(_discoveryEmptyLabel, "扫描失败，请手动输入 Studio 地址或重试");
                    _discoveryEmptyLabel.Visible = true;
                }

                StationTheme.SetLabelIfChanged(_operationMessageLabel, $"局域网扫描失败：{ex.Message}", StationTheme.Ng);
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
            StationTheme.SetLabelIfChanged(
                _operationMessageLabel,
                $"已选择免密直连 Studio：{studio.StudioBaseUrl}（无需填写口令）。",
                StationTheme.Ok);
        }
        else
        {
            StationTheme.SetLabelIfChanged(
                _operationMessageLabel,
                $"已选择 Studio：{studio.StudioBaseUrl}（该 Studio 已开启口令校验，请确认口令一致）。",
                StationTheme.Warn);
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
        StationTheme.SetLabelIfChanged(_operationMessageLabel, "正在测试 Studio /health 和 SignalR 入口...", StationTheme.TextSecondary);
        try
        {
            var result = await _connectionTester.TestAsync(settings);
            StationTheme.SetLabelIfChanged(
                _operationMessageLabel,
                result.Message,
                result.Success ? StationTheme.Ok : StationTheme.Warn);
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
        PersistStationIdentityIfAvailable();

        var shouldEnable = _enabledCheckBox.Checked;
        if (!shouldEnable)
        {
            DisableSync(alreadyPersistedIdentity: true);
            return;
        }

        var settings = BuildSettings(enabled: true);
        if (!ValidateSettings(settings))
        {
            return;
        }

        _studioBaseUrlTextBox.Text = settings.StudioBaseUrl;
        var saved = _settingsStore.SaveConnectionSettings(settings);
        StationTheme.SetLabelIfChanged(
            _operationMessageLabel,
            string.IsNullOrWhiteSpace(saved.SharedToken)
                ? "已保存工位标识与配置（免密模式），正在实时连接 Studio..."
                : "已保存工位标识与配置，正在实时连接 Studio...",
            StationTheme.Info);
        StationTheme.SetLabelIfChanged(_targetHubLabel, saved.ResolvedStudioHubUrl);
        RefreshConnectionStatus();
    }

    private void DisableSync(bool alreadyPersistedIdentity = false)
    {
        if (!alreadyPersistedIdentity)
        {
            PersistStationIdentityIfAvailable();
        }

        var settings = BuildSettings(enabled: false);
        _enabledCheckBox.Checked = false;
        _settingsStore.SaveConnectionSettings(settings);
        StationTheme.SetLabelIfChanged(
            _operationMessageLabel,
            _localSettingsStore != null
                ? "已保存工位标识并关闭同步，Station 将停止向 Studio 上报。"
                : "已关闭同步，Station 将停止向 Studio 上报。",
            StationTheme.TextSecondary);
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
            SharedToken = (_sharedTokenTextBox.Text ?? string.Empty).Trim(),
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
        var statusText = _hubClient.IsConnected
            ? $"已连接 ({_hubClient.ConnectionState})"
            : $"未连接 ({_hubClient.ConnectionState})";
        StationTheme.SetBadgeIfChanged(
            _connectionStatusBadge,
            statusText,
            _hubClient.IsConnected ? AntdUI.TState.Success : AntdUI.TState.Default,
            _hubClient.IsConnected ? StationTheme.Ok : StationTheme.TextSecondary);

        var hasError = !string.IsNullOrWhiteSpace(_hubClient.LastErrorMessage);
        StationTheme.SetLabelIfChanged(
            _lastErrorLabel,
            hasError ? _hubClient.LastErrorMessage! : "-",
            hasError ? StationTheme.Ng : StationTheme.TextSubtle);

        RefreshTargetHub();
    }

    private void RefreshTargetHub()
    {
        var baseUrl = StationLanDiscoveryClient.NormalizeStudioBaseUrlInput(_studioBaseUrlTextBox.Text);
        var hubUrl = StationSyncOptions.ResolveStudioHubUrl(baseUrl, string.Empty);
        StationTheme.SetLabelIfChanged(_targetHubLabel, string.IsNullOrWhiteSpace(hubUrl) ? "-" : hubUrl);
    }

    private void ToggleTokenVisibility()
    {
        _sharedTokenTextBox.UseSystemPasswordChar = !_sharedTokenTextBox.UseSystemPasswordChar;
        _sharedTokenTextBox.Invalidate();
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

    private static Label CreateFieldLabel(string text, int bottomMargin)
    {
        return new Label
        {
            Text = text,
            AutoSize = true,
            Font = StationTheme.BodyFont,
            ForeColor = StationTheme.TextSecondary,
            BackColor = Color.Transparent,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 0, 8, bottomMargin)
        };
    }

    private static void AddInfoControlRow(TableLayoutPanel panel, int row, string title, Control valueControl)
    {
        panel.Controls.Add(new Label
        {
            Text = title,
            AutoSize = true,
            Font = StationTheme.CaptionBoldFont,
            ForeColor = StationTheme.TextSecondary,
            BackColor = Color.Transparent,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 2, 8, 6)
        }, 0, row);

        valueControl.Anchor = AnchorStyles.Left;
        valueControl.Margin = new Padding(0, 0, 0, 6);
        panel.Controls.Add(valueControl, 1, row);
    }

    private static void AddInfoRow(TableLayoutPanel panel, int row, string title, Label valueLabel, Font valueFont, Color valueColor)
    {
        panel.Controls.Add(new Label
        {
            Text = title,
            AutoSize = true,
            Font = StationTheme.CaptionBoldFont,
            ForeColor = StationTheme.TextSecondary,
            BackColor = Color.Transparent,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 1, 8, 6)
        }, 0, row);

        valueLabel.AutoSize = true;
        valueLabel.MaximumSize = new Size(510, 0);
        valueLabel.Font = valueFont;
        valueLabel.ForeColor = valueColor;
        valueLabel.BackColor = Color.Transparent;
        valueLabel.Margin = new Padding(0, 1, 0, 6);
        panel.Controls.Add(valueLabel, 1, row);
    }
}
