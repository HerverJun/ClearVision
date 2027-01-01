using System.ComponentModel;
using System.Drawing.Drawing2D;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Station.UI;

namespace ClearVision.Product.Station;

public sealed partial class HardwareSettingsDialog : Form
{
    private static readonly string[] PlcProtocols =
        [ExecutionPlcProtocols.SiemensS7, ExecutionPlcProtocols.MitsubishiMc, ExecutionPlcProtocols.OmronFins, ExecutionPlcProtocols.ModbusTcp];
    private static readonly string[] S7CpuTypes = ["S71200", "S71500", "S7300", "S7400", "S7200Smart", "S7200"];
    private static readonly string[] PlcByteOrders = ["Default", "ABCD", "BADC", "CDAB", "DCBA"];
    private static readonly string[] PlcDataTypes =
        ["Bit", "Bool", "Byte", "Word", "Int16", "DWord", "Int32", "Float", "LWord", "Int64", "Double", "String"];
    private static readonly string[] TcpModes = [TcpCommunicationProfile.ModeClient, TcpCommunicationProfile.ModeServer];
    private static readonly string[] TcpEncodings =
        [TcpCommunicationProfile.EncodingUtf8, TcpCommunicationProfile.EncodingAscii, TcpCommunicationProfile.EncodingGbk, TcpCommunicationProfile.EncodingHex];
    private static readonly string[] TcpFrameModes =
        [TcpCommunicationProfile.FrameModeRaw, TcpCommunicationProfile.FrameModeLine, TcpCommunicationProfile.FrameModeFixedLength, TcpCommunicationProfile.FrameModeDelimiter];
    private static readonly string[] TcpLineEndings =
        [TcpCommunicationProfile.LineEndingNone, TcpCommunicationProfile.LineEndingCr, TcpCommunicationProfile.LineEndingLf, TcpCommunicationProfile.LineEndingCrlf];
    private static readonly string[] SerialStopBitsOptions = ["One", "OnePointFive", "Two"];
    private static readonly string[] SerialParityOptions = ["None", "Odd", "Even"];

    private readonly StationHardwareSettingsService _settingsService;
    private readonly List<CameraBindingConfig> _cameraBindings = [];
    private readonly List<PlcExecutionResourceProfile> _plcProfiles = [];
    private readonly List<TcpCommunicationProfile> _tcpProfiles = [];
    private readonly List<SerialExecutionResourceProfile> _serialProfiles = [];

    private string _activeCameraId = string.Empty;
    private long _revision;
    private int _selectedCameraIndex = -1;
    private int _selectedPlcIndex = -1;
    private int _selectedTcpIndex = -1;
    private int _selectedSerialIndex = -1;
    private bool _loadingCameraForm;
    private bool _loadingPlcForm;
    private bool _loadingTcpForm;
    private bool _loadingSerialForm;
    private BindingList<PlcBindingRow> _plcBindings = [];

    private string _cameraStatusText = "相机配置保存在 Station 本地。";
    private Color _cameraStatusColor = StationTheme.TextSecondary;
    private string _commStatusText = "统一管理 PLC/Modbus、TCP 与串口 Profile，保存后将同步清理旧连接。";
    private Color _commStatusColor = StationTheme.TextSecondary;

    // Shell & footer controls
    private readonly AntdUI.Tabs _mainTabs = new();
    private readonly Label _statusLabel = new();
    private AntdUI.Button _saveCameraButton = null!;
    private AntdUI.Button _saveCommButton = null!;
    private AntdUI.Button _generateSkeletonButton = null!;

    // PLC / Modbus controls
    private readonly ListBox _plcList = new();
    private Label _plcCountLabel = null!;
    private AntdUI.Button _testPlcButton = null!;
    private readonly AntdUI.Input _plcIdTextBox = StationTheme.CreateInput("例如 plc-1");
    private readonly AntdUI.Input _plcNameTextBox = StationTheme.CreateInput("例如 主控 PLC");
    private readonly AntdUI.Checkbox _plcEnabledCheckBox = StationTheme.CreateCheckbox("启用该 Profile", true);
    private readonly AntdUI.Select _plcProtocolCombo = StationTheme.CreateSelect(PlcProtocols);
    private readonly AntdUI.Input _plcHostTextBox = StationTheme.CreateInput("127.0.0.1");
    private readonly AntdUI.InputNumber _plcPortInput = StationTheme.CreateNumberInput(1, 65535, 502, 0);
    private readonly AntdUI.Select _s7CpuTypeCombo = StationTheme.CreateSelect(S7CpuTypes);
    private readonly AntdUI.InputNumber _s7RackInput = StationTheme.CreateNumberInput(0, 15, 0, 0);
    private readonly AntdUI.InputNumber _s7SlotInput = StationTheme.CreateNumberInput(0, 31, 1, 0);
    private readonly AntdUI.InputNumber _modbusUnitIdInput = StationTheme.CreateNumberInput(0, 255, 1, 0);
    private readonly AntdUI.Select _plcByteOrderCombo = StationTheme.CreateSelect(PlcByteOrders);
    private readonly AntdUI.Input _plcHeartbeatAddressTextBox = StationTheme.CreateInput("可选，例如 DB1.DBW0");
    private readonly AntdUI.InputNumber _plcHeartbeatIntervalInput = StationTheme.CreateNumberInput(0, 600_000, 0, 0);
    private readonly DataGridView _plcBindingsGrid = new();

    // TCP controls
    private readonly ListBox _tcpList = new();
    private Label _tcpCountLabel = null!;
    private AntdUI.Button _testTcpButton = null!;
    private readonly AntdUI.Input _tcpIdTextBox = StationTheme.CreateInput("例如 tcp-1");
    private readonly AntdUI.Input _tcpNameTextBox = StationTheme.CreateInput("例如 MES 上报通道");
    private readonly AntdUI.Checkbox _tcpEnabledCheckBox = StationTheme.CreateCheckbox("启用该 Profile", true);
    private readonly AntdUI.Select _tcpModeCombo = StationTheme.CreateSelect(TcpModes);
    private readonly AntdUI.Input _tcpRemoteHostTextBox = StationTheme.CreateInput("127.0.0.1");
    private readonly AntdUI.InputNumber _tcpRemotePortInput = StationTheme.CreateNumberInput(0, 65535, 9000, 0);
    private readonly AntdUI.Input _tcpLocalHostTextBox = StationTheme.CreateInput("127.0.0.1");
    private readonly AntdUI.InputNumber _tcpLocalPortInput = StationTheme.CreateNumberInput(0, 65535, 9001, 0);
    private readonly AntdUI.Select _tcpEncodingCombo = StationTheme.CreateSelect(TcpEncodings);
    private readonly AntdUI.Select _tcpFrameModeCombo = StationTheme.CreateSelect(TcpFrameModes);
    private readonly AntdUI.Select _tcpLineEndingCombo = StationTheme.CreateSelect(TcpLineEndings);
    private readonly AntdUI.InputNumber _tcpFixedLengthInput = StationTheme.CreateNumberInput(0, TcpCommunicationProfile.MaxFrameBytes, 0, 0);
    private readonly AntdUI.Input _tcpDelimiterTextBox = StationTheme.CreateInput("例如 \\r\\n 或 ;");
    private readonly AntdUI.Checkbox _tcpStripDelimiterCheckBox = StationTheme.CreateCheckbox("剥离分隔符", true);
    private readonly AntdUI.InputNumber _tcpTimeoutInput = StationTheme.CreateNumberInput(
        TcpCommunicationProfile.MinTimeoutMs, TcpCommunicationProfile.MaxTimeoutMs, TcpCommunicationProfile.DefaultTimeoutMs, 0);
    private readonly AntdUI.Checkbox _tcpKeepAliveCheckBox = StationTheme.CreateCheckbox("KeepAlive", true);
    private readonly AntdUI.Checkbox _tcpReconnectCheckBox = StationTheme.CreateCheckbox("自动重连", true);
    private readonly AntdUI.Checkbox _tcpConnectOnStartupCheckBox = StationTheme.CreateCheckbox("启动时自动建连/监听", false);
    private readonly AntdUI.Input _tcpDescriptionTextBox = StationTheme.CreateInput("可选备注说明");

    // Serial controls
    private readonly ListBox _serialList = new();
    private Label _serialCountLabel = null!;
    private readonly AntdUI.Input _serialProfileIdTextBox = StationTheme.CreateInput("例如 serial-1");
    private readonly AntdUI.Input _serialProfileNameTextBox = StationTheme.CreateInput("例如 光源控制器");
    private readonly AntdUI.Checkbox _serialProfileEnabledCheckBox = StationTheme.CreateCheckbox("启用该 Profile", true);
    private readonly AntdUI.Input _serialPortNameTextBox = StationTheme.CreateInput("COM1");
    private readonly AntdUI.InputNumber _serialBaudRateInput = StationTheme.CreateNumberInput(110, 1_000_000, 9600, 0);
    private readonly AntdUI.InputNumber _serialDataBitsInput = StationTheme.CreateNumberInput(5, 8, 8, 0);
    private readonly AntdUI.Select _serialStopBitsCombo = StationTheme.CreateSelect(SerialStopBitsOptions);
    private readonly AntdUI.Select _serialParityCombo = StationTheme.CreateSelect(SerialParityOptions);

    public HardwareSettingsDialog(StationHardwareSettingsService settingsService)
    {
        _settingsService = settingsService;

        Text = "现场硬件与设备通讯设置";
        Width = 1040;
        Height = 740;
        MinimumSize = new Size(900, 620);
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.Dpi;
        StationTheme.ConfigureWindowChrome(this, StationTheme.Surface);

        Controls.Add(BuildLayout());
        SyncFooterForCurrentTab();
        Load += async (_, _) => await LoadSettingsAsync();
    }

    private Control BuildLayout()
    {
        var shell = CreateGrid(1, 2, StationTheme.BgCanvas);
        shell.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        shell.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        shell.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        _mainTabs.Dock = DockStyle.Fill;
        _mainTabs.Type = AntdUI.TabType.Line;
        _mainTabs.Gap = 8;
        _mainTabs.BackColor = StationTheme.BgCanvas;
        _mainTabs.ForeColor = StationTheme.TextSecondary;
        _mainTabs.Fill = StationTheme.Brand;
        _mainTabs.FillHover = StationTheme.BrandHover;
        _mainTabs.FillActive = StationTheme.Brand;
        _mainTabs.Font = StationTheme.BodyBoldFont;
        _mainTabs.Margin = new Padding(0);
        _mainTabs.Pages.Add(CreateTabPage("相机配置", BuildCameraPage()));
        _mainTabs.Pages.Add(CreateTabPage("PLC / Modbus", BuildPlcProfilesPage()));
        _mainTabs.Pages.Add(CreateTabPage("TCP 通讯", BuildTcpProfilesPage()));
        _mainTabs.Pages.Add(CreateTabPage("串口通讯", BuildSerialProfilesPage()));
        _mainTabs.SelectedIndex = 0;
        _mainTabs.SelectedIndexChanged += (_, _) => SyncFooterForCurrentTab();

        var tabsHost = new Panel { Dock = DockStyle.Fill, BackColor = StationTheme.BgCanvas, Padding = new Padding(12, 8, 12, 0), Margin = new Padding(0) };
        tabsHost.Controls.Add(_mainTabs);

        shell.Controls.Add(tabsHost, 0, 0);
        shell.Controls.Add(BuildFooterBar(), 0, 1);
        return shell;
    }

    private static AntdUI.TabPage CreateTabPage(string title, Control content)
    {
        var page = new AntdUI.TabPage { Text = title, BackColor = StationTheme.BgCanvas, Padding = new Padding(0, 10, 0, 12) };
        content.Dock = DockStyle.Fill;
        page.Controls.Add(content);
        return page;
    }

    private Control BuildFooterBar()
    {
        var footerPanel = new Panel
        {
            Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = StationTheme.Surface, Padding = new Padding(16, 10, 16, 10), Margin = new Padding(0)
        };
        footerPanel.Paint += (_, e) => DrawHorizontalBorder(e.Graphics, footerPanel.Width, 0);

        var row = CreateTwoColumnHeaderRow();
        _statusLabel.Dock = DockStyle.Fill;
        _statusLabel.Font = StationTheme.BodyFont;
        _statusLabel.ForeColor = StationTheme.TextSecondary;
        _statusLabel.TextAlign = ContentAlignment.MiddleLeft;
        _statusLabel.AutoEllipsis = true;
        _statusLabel.Margin = new Padding(0, 0, 12, 0);

        var refreshButton = StationTheme.CreateButton("刷新配置", AntdUI.TTypeMini.Default, async (_, _) => await LoadSettingsAsync());
        refreshButton.Margin = new Padding(0, 0, 8, 0);
        _generateSkeletonButton = StationTheme.CreateButton("从运行包补全缺失骨架", AntdUI.TTypeMini.Default, (_, _) => GenerateSkeletonFromLoadedPackage());
        _generateSkeletonButton.Margin = new Padding(0, 0, 8, 0);
        _generateSkeletonButton.Enabled = _settingsService.HasLoadedPackage;
        _saveCameraButton = StationTheme.CreateButton("保存相机配置", AntdUI.TTypeMini.Primary, async (_, _) => await SaveCameraSettingsAsync());
        _saveCameraButton.Margin = new Padding(0);
        _saveCommButton = StationTheme.CreateButton("保存全部通讯配置", AntdUI.TTypeMini.Primary, async (_, _) => await SaveCommunicationProfilesAsync());
        _saveCommButton.Margin = new Padding(0);

        row.Controls.Add(_statusLabel, 0, 0);
        row.Controls.Add(CreateActionFlow(wrapContents: false, refreshButton, _generateSkeletonButton, _saveCameraButton, _saveCommButton), 1, 0);
        footerPanel.Controls.Add(row);
        return footerPanel;
    }

    private void SyncFooterForCurrentTab()
    {
        var isCameraTab = _mainTabs.SelectedIndex <= 0;
        _saveCameraButton.Visible = isCameraTab;
        _saveCommButton.Visible = !isCameraTab;
        StationTheme.SetLabelIfChanged(
            _statusLabel,
            isCameraTab ? _cameraStatusText : _commStatusText,
            isCameraTab ? _cameraStatusColor : _commStatusColor);
    }

    private void SetCameraStatus(string text, Color? color = null)
    {
        _cameraStatusText = text;
        _cameraStatusColor = color ?? StationTheme.TextSecondary;
        if (_mainTabs.SelectedIndex <= 0)
        {
            StationTheme.SetLabelIfChanged(_statusLabel, _cameraStatusText, _cameraStatusColor);
        }
    }

    private void SetCommStatus(string text, Color? color = null)
    {
        _commStatusText = text;
        _commStatusColor = color ?? StationTheme.TextSecondary;
        if (_mainTabs.SelectedIndex > 0)
        {
            StationTheme.SetLabelIfChanged(_statusLabel, _commStatusText, _commStatusColor);
        }
    }

    private async Task LoadSettingsAsync()
    {
        try
        {
            var snapshot = await _settingsService.LoadAsync();
            ReplaceItems(_cameraBindings, snapshot.Cameras);
            _activeCameraId = snapshot.ActiveCameraId;
            ReplaceItems(_plcProfiles, snapshot.PlcProfiles);
            ReplaceItems(_tcpProfiles, snapshot.TcpProfiles);
            ReplaceItems(_serialProfiles, snapshot.SerialProfiles);
            _revision = snapshot.Revision;

            RefreshCameraList();
            RefreshPlcList();
            RefreshTcpList();
            RefreshSerialList();

            SetCameraStatus($"已加载 {_cameraBindings.Count} 台相机绑定 (rev #{_revision})，相机配置保存在 Station 本地。");
            SetCommStatus($"已加载通讯配置 (rev #{_revision})：PLC {_plcProfiles.Count} / TCP {_tcpProfiles.Count} / 串口 {_serialProfiles.Count}。");
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"加载现场硬件设置失败：{ex.Message}", "现场硬件设置", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    // ─── Shared Layout, List & Form Factories ──────────────────────

    private static TableLayoutPanel CreateGrid(int columns, int rows, Color? backColor = null) => new()
    {
        Dock = DockStyle.Fill, ColumnCount = columns, RowCount = rows,
        BackColor = backColor ?? Color.Transparent, Margin = new Padding(0)
    };

    private static TableLayoutPanel CreateMasterDetailLayout(int leftWidth, Control leftCard, Control rightCard)
    {
        var root = CreateGrid(2, 1, StationTheme.BgCanvas);
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, leftWidth));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        leftCard.Dock = DockStyle.Fill;
        leftCard.Margin = new Padding(0, 0, 12, 0);
        rightCard.Dock = DockStyle.Fill;
        rightCard.Margin = new Padding(0);
        root.Controls.Add(leftCard, 0, 0);
        root.Controls.Add(rightCard, 1, 0);
        return root;
    }

    private static AntdUI.Panel CreateListCard(string title, ListBox listBox, out Label countLabel, params Control[] actionButtons)
    {
        ConfigureModernListBox(listBox);
        var card = StationTheme.CreateCard(new Padding(12));
        var layout = CreateGrid(1, 3);
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var header = CreateTwoColumnHeaderRow(new Padding(2, 0, 2, 8));
        countLabel = StationTheme.CreateMutedLabel("0 项", StationTheme.CaptionFont);
        countLabel.Anchor = AnchorStyles.Right;
        header.Controls.Add(StationTheme.CreateSectionTitle(title), 0, 0);
        header.Controls.Add(countLabel, 1, 0);

        foreach (var button in actionButtons)
        {
            button.Margin = new Padding(0, 0, 6, 4);
        }

        var buttonFlow = CreateActionFlow(wrapContents: true, actionButtons);
        buttonFlow.Dock = DockStyle.Top;
        buttonFlow.Margin = new Padding(0, 10, 0, 0);

        layout.Controls.Add(header, 0, 0);
        layout.Controls.Add(listBox, 0, 1);
        layout.Controls.Add(buttonFlow, 0, 2);
        card.Controls.Add(layout);
        return card;
    }

    private static AntdUI.Panel CreateEditorCard(string title, Control body, params Control[] headerActions)
    {
        var card = StationTheme.CreateCard(new Padding(18, 14, 18, 14));
        var layout = CreateGrid(1, 2);
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var headerHost = new Panel
        {
            Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = Color.Transparent, Padding = new Padding(0, 0, 0, 10), Margin = new Padding(0, 0, 0, 10)
        };
        headerHost.Paint += (_, e) => DrawHorizontalBorder(e.Graphics, headerHost.Width, headerHost.Height - 1);

        var headerRow = CreateTwoColumnHeaderRow();
        var titleLabel = StationTheme.CreateSectionTitle(title);
        titleLabel.Font = StationTheme.BrandTitleFont;
        titleLabel.Anchor = AnchorStyles.Left;
        headerRow.Controls.Add(titleLabel, 0, 0);

        if (headerActions.Length > 0)
        {
            foreach (var action in headerActions)
            {
                action.Margin = new Padding(6, 0, 0, 0);
            }

            headerRow.Controls.Add(CreateActionFlow(wrapContents: false, headerActions), 1, 0);
        }

        headerHost.Controls.Add(headerRow);
        body.Dock = DockStyle.Fill;
        layout.Controls.Add(headerHost, 0, 0);
        layout.Controls.Add(body, 0, 1);
        card.Controls.Add(layout);
        return card;
    }

    private static TableLayoutPanel CreateTwoColumnHeaderRow(Padding? margin = null)
    {
        var row = new TableLayoutPanel
        {
            Dock = DockStyle.Top, ColumnCount = 2, RowCount = 1,
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = Color.Transparent, Margin = margin ?? new Padding(0)
        };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        return row;
    }

    private static FlowLayoutPanel CreateActionFlow(bool wrapContents, params Control[] controls)
    {
        var flow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.LeftToRight, WrapContents = wrapContents,
            BackColor = Color.Transparent, Margin = new Padding(0)
        };
        flow.Controls.AddRange(controls);
        return flow;
    }

    private static (Panel Host, TableLayoutPanel Form) CreateScrollableFourColumnForm()
    {
        var host = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = StationTheme.Surface, Margin = new Padding(0) };
        StationTheme.EnableDoubleBuffering(host);
        var form = CreateFourColumnFormTable(new Padding(0, 0, 10, 8));
        host.Controls.Add(form);
        return (host, form);
    }

    private static TableLayoutPanel CreateFourColumnFormTable(Padding padding)
    {
        var form = new TableLayoutPanel
        {
            Dock = DockStyle.Top, ColumnCount = 4, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = StationTheme.Surface, Padding = padding, Margin = new Padding(0)
        };
        form.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 104));
        form.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        form.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 108));
        form.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        return form;
    }

    private static void AddSectionHeader(TableLayoutPanel form, string title, bool isFirst = false)
    {
        var row = form.RowCount++;
        form.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var label = new Label
        {
            Text = title, Font = StationTheme.CaptionBoldFont, ForeColor = StationTheme.TextSecondary,
            AutoSize = true, BackColor = Color.Transparent, Margin = new Padding(0, isFirst ? 0 : 12, 0, 4)
        };
        form.Controls.Add(label, 0, row);
        form.SetColumnSpan(label, 4);
    }

    private static void AddFourColumnPair(
        TableLayoutPanel form, string leftLabel, Control leftInput, string? rightLabel = null, Control? rightInput = null)
    {
        var row = form.RowCount++;
        form.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        form.Controls.Add(CreateFieldLabel(leftLabel), 0, row);
        ConfigureFormInputLayout(leftInput, isRightColumn: false);
        form.Controls.Add(leftInput, 1, row);

        if (!string.IsNullOrEmpty(rightLabel) && rightInput != null)
        {
            form.Controls.Add(CreateFieldLabel(rightLabel), 2, row);
            ConfigureFormInputLayout(rightInput, isRightColumn: true);
            form.Controls.Add(rightInput, 3, row);
        }
    }

    private static Label CreateFieldLabel(string text) => new()
    {
        Text = text, Font = StationTheme.BodyFont, ForeColor = StationTheme.TextSecondary,
        AutoSize = true, Anchor = AnchorStyles.Left, BackColor = Color.Transparent, Margin = new Padding(0, 6, 8, 6)
    };

    private static void ConfigureFormInputLayout(Control control, bool isRightColumn)
    {
        var rightMargin = isRightColumn ? 0 : 16;
        if (control is AntdUI.Checkbox)
        {
            control.Dock = DockStyle.None;
            control.Anchor = AnchorStyles.Left;
            control.Margin = new Padding(0, 6, rightMargin, 6);
            return;
        }

        control.Dock = DockStyle.Fill;
        control.Margin = new Padding(0, 4, rightMargin, 4);
    }

    private static void ConfigureModernListBox(ListBox listBox)
    {
        listBox.Dock = DockStyle.Fill;
        listBox.BorderStyle = BorderStyle.None;
        listBox.BackColor = StationTheme.Surface;
        listBox.ForeColor = StationTheme.TextPrimary;
        listBox.IntegralHeight = false;
        listBox.DrawMode = DrawMode.OwnerDrawFixed;
        listBox.ItemHeight = 34;
        StationTheme.EnableDoubleBuffering(listBox);
        listBox.DrawItem += (_, e) => DrawModernListItem(listBox, e);
    }

    private static void DrawModernListItem(ListBox listBox, DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= listBox.Items.Count)
        {
            return;
        }

        var g = e.Graphics;
        using (var clearBrush = new SolidBrush(StationTheme.Surface))
        {
            g.FillRectangle(clearBrush, e.Bounds);
        }

        var isSelected = (e.State & DrawItemState.Selected) == DrawItemState.Selected;
        var cardRect = new Rectangle(e.Bounds.X + 2, e.Bounds.Y + 2, Math.Max(8, e.Bounds.Width - 4), Math.Max(8, e.Bounds.Height - 4));
        if (isSelected)
        {
            FillRoundedRect(g, cardRect, 6, StationTheme.BrandSoft);
            FillRoundedRect(g, new Rectangle(cardRect.X + 3, cardRect.Y + 7, 3, Math.Max(4, cardRect.Height - 14)), 2, StationTheme.Brand);
        }

        var rawText = listBox.Items[e.Index]?.ToString() ?? string.Empty;
        string? badgeText = null;
        var badgeBg = StationTheme.SurfaceMuted;
        var badgeFg = StationTheme.TextSubtle;
        var isDisabled = false;

        if (rawText.EndsWith("  [活动]", StringComparison.Ordinal))
        {
            rawText = rawText[..^6];
            badgeText = "活动";
            badgeBg = StationTheme.OkSoft;
            badgeFg = StationTheme.Ok;
        }
        else if (rawText.EndsWith(" [禁用]", StringComparison.Ordinal))
        {
            rawText = rawText[..^5];
            badgeText = "禁用";
            isDisabled = true;
        }

        var textRightLimit = cardRect.Right - 8;
        if (!string.IsNullOrEmpty(badgeText))
        {
            var pillRect = new Rectangle(cardRect.Right - 44, cardRect.Y + (cardRect.Height - 18) / 2, 36, 18);
            textRightLimit = pillRect.Left - 6;
            FillRoundedRect(g, pillRect, 4, badgeBg);
            TextRenderer.DrawText(
                g, badgeText, StationTheme.CaptionBoldFont, pillRect, badgeFg,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }

        var textRect = new Rectangle(cardRect.X + 12, cardRect.Y, Math.Max(10, textRightLimit - (cardRect.X + 12)), cardRect.Height);
        var textColor = isSelected
            ? (isDisabled ? StationTheme.TextSecondary : StationTheme.BrandHover)
            : (isDisabled ? StationTheme.TextSubtle : StationTheme.TextPrimary);
        TextRenderer.DrawText(
            g, rawText, isSelected ? StationTheme.BodyBoldFont : StationTheme.BodyFont, textRect, textColor,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
    }

    private static void DrawHorizontalBorder(Graphics g, int width, int y)
    {
        using var pen = new Pen(StationTheme.Border);
        g.DrawLine(pen, 0, y, width, y);
    }

    private static void FillRoundedRect(Graphics g, Rectangle rect, int radius, Color color)
    {
        var prev = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = StationTheme.CreateRoundedRectPath(rect, radius);
        using var brush = new SolidBrush(color);
        g.FillPath(brush, path);
        g.SmoothingMode = prev;
    }

    private static void RefreshListCore<T>(
        IReadOnlyList<T> items, ListBox listBox, Label countLabel, string unit,
        ref int selectedIndex, ref bool loadingFlag, Func<T, string> formatItem, Action<int> loadForm)
    {
        loadingFlag = true;
        try
        {
            listBox.Items.Clear();
            foreach (var item in items) listBox.Items.Add(formatItem(item));

            StationTheme.SetLabelIfChanged(countLabel, $"{items.Count} {unit}");
            selectedIndex = items.Count > 0 ? Math.Clamp(selectedIndex, 0, items.Count - 1) : -1;
            listBox.SelectedIndex = selectedIndex;
            loadForm(selectedIndex);
        }
        finally
        {
            loadingFlag = false;
        }
    }

    private static void SelectListItem(int nextIndex, bool loadingFlag, ref int selectedIndex, Action<int> commit, Action<int> load)
    {
        if (loadingFlag) return;
        commit(selectedIndex);
        selectedIndex = nextIndex;
        load(nextIndex);
    }

    private static void RemoveProfile<T>(List<T> profiles, ref int selectedIndex, Action refresh)
    {
        if (selectedIndex < 0 || selectedIndex >= profiles.Count) return;
        profiles.RemoveAt(selectedIndex);
        selectedIndex = Math.Min(selectedIndex, profiles.Count - 1);
        refresh();
    }

    private static void ReplaceItems<T>(List<T> target, IEnumerable<T> source)
    {
        target.Clear();
        target.AddRange(source);
    }

    private static void SetControlsEnabled(bool enabled, params Control[] controls)
    {
        foreach (var control in controls) control.Enabled = enabled;
    }

    private static string TrimText(AntdUI.Input input) => (input.Text ?? string.Empty).Trim();
    private static void SetNumericValue(AntdUI.InputNumber input, double value) => SetNumericValue(input, (decimal)value);
    private static void SetNumericValue(AntdUI.InputNumber input, int value) => SetNumericValue(input, (decimal)value);
    private static void SetNumericValue(AntdUI.InputNumber input, decimal value) =>
        input.Value = Math.Clamp(value, input.Minimum ?? decimal.MinValue, input.Maximum ?? decimal.MaxValue);
}
