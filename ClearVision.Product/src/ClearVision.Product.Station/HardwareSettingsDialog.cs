using System.ComponentModel;
using ClearVision.Product.Core.Cameras;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Services;

namespace ClearVision.Product.Station;

public sealed class HardwareSettingsDialog : Form
{
    private static readonly string[] PlcProtocols =
    [
        ExecutionPlcProtocols.SiemensS7,
        ExecutionPlcProtocols.MitsubishiMc,
        ExecutionPlcProtocols.OmronFins,
        ExecutionPlcProtocols.ModbusTcp
    ];

    private static readonly string[] S7CpuTypes =
    [
        "S71200",
        "S71500",
        "S7300",
        "S7400",
        "S7200Smart",
        "S7200"
    ];

    private static readonly string[] PlcByteOrders = ["Default", "ABCD", "BADC", "CDAB", "DCBA"];

    private static readonly string[] PlcDataTypes =
    [
        "Bit",
        "Bool",
        "Byte",
        "Word",
        "Int16",
        "DWord",
        "Int32",
        "Float",
        "LWord",
        "Int64",
        "Double",
        "String"
    ];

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

    // Camera controls
    private readonly ListBox _cameraList = new();
    private readonly TextBox _cameraIdTextBox = new();
    private readonly TextBox _cameraNameTextBox = new();
    private readonly TextBox _cameraSerialTextBox = new();
    private readonly TextBox _cameraManufacturerTextBox = new();
    private readonly NumericUpDown _cameraExposureInput = new();
    private readonly NumericUpDown _cameraGainInput = new();
    private readonly ComboBox _cameraPixelFormatCombo = new();
    private readonly ComboBox _cameraTriggerModeCombo = new();
    private readonly ComboBox _cameraHardwareTriggerSourceCombo = new();
    private readonly ComboBox _cameraSoftwareTriggerSourceCombo = new();
    private readonly NumericUpDown _cameraTargetFrameRateInput = new();
    private readonly NumericUpDown _enterDebounceInput = new();
    private readonly NumericUpDown _enterTimeoutInput = new();
    private readonly TextBox _enterDeviceTextBox = new();
    private readonly CheckBox _ignoreEnterBusyCheckBox = new();
    private readonly TextBox _serialTriggerPortTextBox = new();
    private readonly NumericUpDown _serialTriggerBaudInput = new();
    private readonly NumericUpDown _serialTriggerDebounceInput = new();
    private readonly NumericUpDown _serialTriggerTimeoutInput = new();
    private readonly CheckBox _ignoreSerialBusyCheckBox = new();
    private readonly CheckBox _cameraEnabledCheckBox = new();
    private readonly Label _cameraStatusLabel = new();

    // PLC / Modbus controls
    private readonly ListBox _plcList = new();
    private readonly TextBox _plcIdTextBox = new();
    private readonly TextBox _plcNameTextBox = new();
    private readonly CheckBox _plcEnabledCheckBox = new();
    private readonly ComboBox _plcProtocolCombo = new();
    private readonly TextBox _plcHostTextBox = new();
    private readonly NumericUpDown _plcPortInput = new();
    private readonly ComboBox _s7CpuTypeCombo = new();
    private readonly NumericUpDown _s7RackInput = new();
    private readonly NumericUpDown _s7SlotInput = new();
    private readonly NumericUpDown _modbusUnitIdInput = new();
    private readonly ComboBox _plcByteOrderCombo = new();
    private readonly TextBox _plcHeartbeatAddressTextBox = new();
    private readonly NumericUpDown _plcHeartbeatIntervalInput = new();
    private readonly DataGridView _plcBindingsGrid = new();

    // TCP controls
    private readonly ListBox _tcpList = new();
    private readonly TextBox _tcpIdTextBox = new();
    private readonly TextBox _tcpNameTextBox = new();
    private readonly CheckBox _tcpEnabledCheckBox = new();
    private readonly ComboBox _tcpModeCombo = new();
    private readonly TextBox _tcpRemoteHostTextBox = new();
    private readonly NumericUpDown _tcpRemotePortInput = new();
    private readonly TextBox _tcpLocalHostTextBox = new();
    private readonly NumericUpDown _tcpLocalPortInput = new();
    private readonly ComboBox _tcpEncodingCombo = new();
    private readonly ComboBox _tcpFrameModeCombo = new();
    private readonly ComboBox _tcpLineEndingCombo = new();
    private readonly NumericUpDown _tcpFixedLengthInput = new();
    private readonly NumericUpDown _tcpTimeoutInput = new();
    private readonly CheckBox _tcpKeepAliveCheckBox = new();
    private readonly CheckBox _tcpReconnectCheckBox = new();
    private readonly CheckBox _tcpConnectOnStartupCheckBox = new();
    private readonly TextBox _tcpDescriptionTextBox = new();

    // Serial controls
    private readonly ListBox _serialList = new();
    private readonly TextBox _serialProfileIdTextBox = new();
    private readonly TextBox _serialProfileNameTextBox = new();
    private readonly CheckBox _serialProfileEnabledCheckBox = new();
    private readonly TextBox _serialPortNameTextBox = new();
    private readonly NumericUpDown _serialBaudRateInput = new();
    private readonly NumericUpDown _serialDataBitsInput = new();
    private readonly ComboBox _serialStopBitsCombo = new();
    private readonly ComboBox _serialParityCombo = new();

    private readonly Label _commStatusLabel = new();

    public HardwareSettingsDialog(StationHardwareSettingsService settingsService)
    {
        _settingsService = settingsService;

        Text = "现场硬件与设备通讯设置";
        Width = 980;
        Height = 720;
        MinimumSize = new Size(840, 600);
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.Dpi;
        BackColor = Color.FromArgb(244, 247, 250);

        Controls.Add(BuildLayout());
        Load += async (_, _) => await LoadSettingsAsync();
    }

    private Control BuildLayout()
    {
        var tabs = new TabControl
        {
            Dock = DockStyle.Fill,
            Padding = new Point(12, 6)
        };

        tabs.TabPages.Add(new TabPage("相机配置") { Controls = { BuildCameraTab() } });
        tabs.TabPages.Add(new TabPage("设备通讯") { Controls = { BuildCommunicationTab() } });
        return tabs;
    }

    private Control BuildCameraTab()
    {
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            Padding = new Padding(12),
            BackColor = BackColor
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 260));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        _cameraList.Dock = DockStyle.Fill;
        _cameraList.SelectedIndexChanged += (_, _) => SelectCamera(_cameraList.SelectedIndex);

        var left = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3
        };
        left.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        left.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        left.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        left.Controls.Add(_cameraList, 0, 0);

        var leftButtons = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true };
        leftButtons.Controls.Add(CreateButton("搜索并添加", async (_, _) => await DiscoverAndAddCamerasAsync()));
        leftButtons.Controls.Add(CreateButton("新增", (_, _) => AddCamera()));
        leftButtons.Controls.Add(CreateButton("删除", (_, _) => RemoveSelectedCamera()));
        left.Controls.Add(leftButtons, 0, 1);

        _cameraStatusLabel.AutoSize = false;
        _cameraStatusLabel.Height = 42;
        _cameraStatusLabel.Dock = DockStyle.Fill;
        _cameraStatusLabel.ForeColor = Color.DimGray;
        _cameraStatusLabel.Text = "相机配置保存在 Station 本地。";
        left.Controls.Add(_cameraStatusLabel, 0, 2);

        ConfigureNumeric(_cameraExposureInput, 10, 1_000_000, 5000, 1);
        ConfigureNumeric(_cameraGainInput, 0, 24, 1, 2);
        _cameraPixelFormatCombo.DropDownStyle = ComboBoxStyle.DropDownList;
        _cameraPixelFormatCombo.Items.AddRange(["Mono8", "BGR8", "RGB8", "BayerRG8", "BayerGB8", "BayerGR8", "BayerBG8", "Auto"]);
        _cameraTriggerModeCombo.DropDownStyle = ComboBoxStyle.DropDownList;
        _cameraTriggerModeCombo.Items.AddRange(["Software", "External", "Continuous"]);
        _cameraTriggerModeCombo.SelectedIndexChanged += (_, _) => SyncCameraTriggerControls();
        _cameraHardwareTriggerSourceCombo.DropDownStyle = ComboBoxStyle.DropDownList;
        _cameraHardwareTriggerSourceCombo.Items.AddRange(["Line0", "Line1", "Line2", "Line3"]);
        _cameraSoftwareTriggerSourceCombo.DropDownStyle = ComboBoxStyle.DropDownList;
        _cameraSoftwareTriggerSourceCombo.Items.AddRange(["Manual", "EnterPhotoelectric", "SerialPhotoelectric"]);
        _cameraSoftwareTriggerSourceCombo.SelectedIndexChanged += (_, _) => SyncCameraTriggerControls();
        ConfigureNumeric(_cameraTargetFrameRateInput, CameraTriggerModeExtensions.MinTargetFrameRateFps, CameraTriggerModeExtensions.MaxTargetFrameRateFps, CameraTriggerModeExtensions.DefaultTargetFrameRateFps, 0);
        ConfigureNumeric(_enterDebounceInput, CameraSoftwareTriggerSourceExtensions.MinEnterPhotoelectricDebounceMs, CameraSoftwareTriggerSourceExtensions.MaxEnterPhotoelectricDebounceMs, CameraSoftwareTriggerSourceExtensions.DefaultEnterPhotoelectricDebounceMs, 0);
        ConfigureNumeric(_enterTimeoutInput, CameraSoftwareTriggerSourceExtensions.MinEnterPhotoelectricTimeoutMs, CameraSoftwareTriggerSourceExtensions.MaxEnterPhotoelectricTimeoutMs, CameraSoftwareTriggerSourceExtensions.DefaultEnterPhotoelectricTimeoutMs, 0);
        ConfigureNumeric(_serialTriggerBaudInput, 1, 1_000_000, CameraSoftwareTriggerSourceExtensions.DefaultSerialPhotoelectricBaudRate, 0);
        ConfigureNumeric(_serialTriggerDebounceInput, CameraSoftwareTriggerSourceExtensions.MinEnterPhotoelectricDebounceMs, CameraSoftwareTriggerSourceExtensions.MaxEnterPhotoelectricDebounceMs, CameraSoftwareTriggerSourceExtensions.DefaultEnterPhotoelectricDebounceMs, 0);
        ConfigureNumeric(_serialTriggerTimeoutInput, CameraSoftwareTriggerSourceExtensions.MinEnterPhotoelectricTimeoutMs, CameraSoftwareTriggerSourceExtensions.MaxEnterPhotoelectricTimeoutMs, CameraSoftwareTriggerSourceExtensions.DefaultEnterPhotoelectricTimeoutMs, 0);
        _ignoreEnterBusyCheckBox.Text = "忙碌时忽略回车光电触发";
        _ignoreEnterBusyCheckBox.Checked = true;
        _ignoreSerialBusyCheckBox.Text = "忙碌时忽略串口光电触发";
        _ignoreSerialBusyCheckBox.Checked = true;
        _cameraEnabledCheckBox.Text = "启用";
        _cameraEnabledCheckBox.Checked = true;

        var form = CreateFormGrid();
        AddFormRow(form, "绑定 ID", _cameraIdTextBox);
        AddFormRow(form, "显示名称", _cameraNameTextBox);
        AddFormRow(form, "序列号", _cameraSerialTextBox);
        AddFormRow(form, "厂商", _cameraManufacturerTextBox);
        AddFormRow(form, "曝光(us)", _cameraExposureInput);
        AddFormRow(form, "增益(dB)", _cameraGainInput);
        AddFormRow(form, "像素格式", _cameraPixelFormatCombo);
        AddFormRow(form, "触发模式", _cameraTriggerModeCombo);
        AddFormRow(form, "外触发输入线", _cameraHardwareTriggerSourceCombo);
        AddFormRow(form, "软件触发来源", _cameraSoftwareTriggerSourceCombo);
        AddFormRow(form, "采集帧率(fps)", _cameraTargetFrameRateInput);
        AddFormRow(form, "回车防抖(ms)", _enterDebounceInput);
        AddFormRow(form, "回车超时(ms)", _enterTimeoutInput);
        AddFormRow(form, "回车设备过滤", _enterDeviceTextBox);
        AddFormRow(form, "回车防重复", _ignoreEnterBusyCheckBox);
        AddFormRow(form, "串口号", _serialTriggerPortTextBox);
        AddFormRow(form, "串口波特率", _serialTriggerBaudInput);
        AddFormRow(form, "串口防抖(ms)", _serialTriggerDebounceInput);
        AddFormRow(form, "串口超时(ms)", _serialTriggerTimeoutInput);
        AddFormRow(form, "串口防重复", _ignoreSerialBusyCheckBox);
        AddFormRow(form, "启用状态", _cameraEnabledCheckBox);

        var actionRow = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true };
        actionRow.Controls.Add(CreateButton("设为活动相机", (_, _) => SetSelectedCameraActive()));
        actionRow.Controls.Add(CreateButton("测试连接", async (_, _) => await TestSelectedCameraAsync()));
        actionRow.Controls.Add(CreateButton("保存相机配置", async (_, _) => await SaveCameraSettingsAsync()));
        var actionRowIndex = form.RowCount++;
        form.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        form.Controls.Add(actionRow, 1, actionRowIndex);

        root.Controls.Add(left, 0, 0);
        root.Controls.Add(form, 1, 0);
        return root;
    }

    private Control BuildCommunicationTab()
    {
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            Padding = new Padding(8),
            BackColor = BackColor
        };
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var subTabs = new TabControl
        {
            Dock = DockStyle.Fill,
            Padding = new Point(10, 4)
        };
        subTabs.TabPages.Add(new TabPage("PLC / Modbus") { Controls = { BuildPlcProfilesPage() } });
        subTabs.TabPages.Add(new TabPage("TCP 通讯") { Controls = { BuildTcpProfilesPage() } });
        subTabs.TabPages.Add(new TabPage("串口通讯") { Controls = { BuildSerialProfilesPage() } });
        root.Controls.Add(subTabs, 0, 0);

        var footer = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            AutoSize = true,
            Padding = new Padding(0, 6, 0, 0)
        };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        _commStatusLabel.Dock = DockStyle.Fill;
        _commStatusLabel.TextAlign = ContentAlignment.MiddleLeft;
        _commStatusLabel.ForeColor = Color.DimGray;
        _commStatusLabel.Text = "统一管理 PLC/Modbus、TCP 与串口 Profile，保存后将同步清理旧连接。";

        var footerButtons = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = false };
        footerButtons.Controls.Add(CreateButton("刷新配置", async (_, _) => await LoadSettingsAsync()));
        footerButtons.Controls.Add(CreateButton("保存全部通讯配置", async (_, _) => await SaveCommunicationProfilesAsync()));

        footer.Controls.Add(_commStatusLabel, 0, 0);
        footer.Controls.Add(footerButtons, 1, 0);
        root.Controls.Add(footer, 0, 1);

        return root;
    }

    private Control BuildPlcProfilesPage()
    {
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            Padding = new Padding(8),
            BackColor = BackColor
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 230));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        _plcList.Dock = DockStyle.Fill;
        _plcList.SelectedIndexChanged += (_, _) => SelectPlcProfile(_plcList.SelectedIndex);

        var left = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
        left.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        left.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        left.Controls.Add(_plcList, 0, 0);

        var leftButtons = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true };
        leftButtons.Controls.Add(CreateButton("新增 PLC", (_, _) => AddPlcProfile()));
        leftButtons.Controls.Add(CreateButton("删除", (_, _) => RemoveSelectedPlcProfile()));
        left.Controls.Add(leftButtons, 0, 1);

        var right = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3 };
        right.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        right.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        right.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        _plcProtocolCombo.DropDownStyle = ComboBoxStyle.DropDownList;
        _plcProtocolCombo.Items.AddRange(PlcProtocols);
        _plcProtocolCombo.SelectedIndexChanged += (_, _) => OnPlcProtocolChanged();
        ConfigureNumeric(_plcPortInput, 1, 65535, 502, 0);
        _s7CpuTypeCombo.DropDownStyle = ComboBoxStyle.DropDownList;
        _s7CpuTypeCombo.Items.AddRange(S7CpuTypes);
        ConfigureNumeric(_s7RackInput, 0, 15, 0, 0);
        ConfigureNumeric(_s7SlotInput, 0, 31, 1, 0);
        ConfigureNumeric(_modbusUnitIdInput, 0, 255, 1, 0);
        _plcByteOrderCombo.DropDownStyle = ComboBoxStyle.DropDownList;
        _plcByteOrderCombo.Items.AddRange(PlcByteOrders);
        ConfigureNumeric(_plcHeartbeatIntervalInput, 0, 600_000, 0, 0);
        _plcEnabledCheckBox.Text = "启用该 Profile";
        _plcEnabledCheckBox.Checked = true;

        var form = CreateCompactFourColumnForm();
        AddFourColumnPair(form, "ProfileId", _plcIdTextBox, "显示名称", _plcNameTextBox);
        AddFourColumnPair(form, "协议", _plcProtocolCombo, "主机 IP", _plcHostTextBox);
        AddFourColumnPair(form, "端口", _plcPortInput, "字节序", _plcByteOrderCombo);
        AddFourColumnPair(form, "S7 CPU", _s7CpuTypeCombo, "Modbus UnitId", _modbusUnitIdInput);
        AddFourColumnPair(form, "S7 Rack", _s7RackInput, "S7 Slot", _s7SlotInput);
        AddFourColumnPair(form, "心跳地址", _plcHeartbeatAddressTextBox, "心跳间隔(ms)", _plcHeartbeatIntervalInput);
        AddFourColumnPair(form, "启用状态", _plcEnabledCheckBox, string.Empty, new Label { AutoSize = true });
        right.Controls.Add(form, 0, 0);

        ConfigurePlcBindingsGrid();
        right.Controls.Add(_plcBindingsGrid, 0, 1);

        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true };
        actions.Controls.Add(CreateButton("添加白名单地址", (_, _) => AddPlcBindingRow()));
        actions.Controls.Add(CreateButton("删除选中地址", (_, _) => DeleteSelectedPlcBindingRow()));
        actions.Controls.Add(CreateButton("测试已保存连接", async (_, _) => await TestSelectedPlcProfileAsync()));
        right.Controls.Add(actions, 0, 2);

        root.Controls.Add(left, 0, 0);
        root.Controls.Add(right, 1, 0);
        return root;
    }

    private Control BuildTcpProfilesPage()
    {
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            Padding = new Padding(8),
            BackColor = BackColor
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 230));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        _tcpList.Dock = DockStyle.Fill;
        _tcpList.SelectedIndexChanged += (_, _) => SelectTcpProfile(_tcpList.SelectedIndex);

        var left = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
        left.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        left.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        left.Controls.Add(_tcpList, 0, 0);

        var leftButtons = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true };
        leftButtons.Controls.Add(CreateButton("新增 TCP", (_, _) => AddTcpProfile()));
        leftButtons.Controls.Add(CreateButton("删除", (_, _) => RemoveSelectedTcpProfile()));
        left.Controls.Add(leftButtons, 0, 1);

        _tcpEnabledCheckBox.Text = "启用该 Profile";
        _tcpModeCombo.DropDownStyle = ComboBoxStyle.DropDownList;
        _tcpModeCombo.Items.AddRange([TcpCommunicationProfile.ModeClient, TcpCommunicationProfile.ModeServer]);
        _tcpModeCombo.SelectedIndexChanged += (_, _) => SyncTcpControls();
        ConfigureNumeric(_tcpRemotePortInput, 0, 65535, 9000, 0);
        ConfigureNumeric(_tcpLocalPortInput, 0, 65535, 9001, 0);
        _tcpEncodingCombo.DropDownStyle = ComboBoxStyle.DropDownList;
        _tcpEncodingCombo.Items.AddRange([
            TcpCommunicationProfile.EncodingUtf8,
            TcpCommunicationProfile.EncodingAscii,
            TcpCommunicationProfile.EncodingGbk,
            TcpCommunicationProfile.EncodingHex
        ]);
        _tcpFrameModeCombo.DropDownStyle = ComboBoxStyle.DropDownList;
        _tcpFrameModeCombo.Items.AddRange([
            TcpCommunicationProfile.FrameModeRaw,
            TcpCommunicationProfile.FrameModeLine,
            TcpCommunicationProfile.FrameModeFixedLength
        ]);
        _tcpFrameModeCombo.SelectedIndexChanged += (_, _) => SyncTcpControls();
        _tcpLineEndingCombo.DropDownStyle = ComboBoxStyle.DropDownList;
        _tcpLineEndingCombo.Items.AddRange([
            TcpCommunicationProfile.LineEndingNone,
            TcpCommunicationProfile.LineEndingCr,
            TcpCommunicationProfile.LineEndingLf,
            TcpCommunicationProfile.LineEndingCrlf
        ]);
        ConfigureNumeric(_tcpFixedLengthInput, 0, TcpCommunicationProfile.MaxFrameBytes, 0, 0);
        ConfigureNumeric(_tcpTimeoutInput, TcpCommunicationProfile.MinTimeoutMs, TcpCommunicationProfile.MaxTimeoutMs, TcpCommunicationProfile.DefaultTimeoutMs, 0);
        _tcpKeepAliveCheckBox.Text = "KeepAlive";
        _tcpReconnectCheckBox.Text = "自动重连";
        _tcpConnectOnStartupCheckBox.Text = "启动时自动建连/监听";

        var form = CreateFormGrid();
        AddFormRow(form, "ProfileId", _tcpIdTextBox);
        AddFormRow(form, "名称", _tcpNameTextBox);
        AddFormRow(form, "通讯模式", _tcpModeCombo);
        AddFormRow(form, "远端主机", _tcpRemoteHostTextBox);
        AddFormRow(form, "远端端口", _tcpRemotePortInput);
        AddFormRow(form, "本地监听 IP", _tcpLocalHostTextBox);
        AddFormRow(form, "本地监听端口", _tcpLocalPortInput);
        AddFormRow(form, "编码", _tcpEncodingCombo);
        AddFormRow(form, "分帧模式", _tcpFrameModeCombo);
        AddFormRow(form, "行结束符", _tcpLineEndingCombo);
        AddFormRow(form, "固定字节数", _tcpFixedLengthInput);
        AddFormRow(form, "超时(ms)", _tcpTimeoutInput);
        AddFormRow(form, "保活选项", _tcpKeepAliveCheckBox);
        AddFormRow(form, "重连选项", _tcpReconnectCheckBox);
        AddFormRow(form, "启动选项", _tcpConnectOnStartupCheckBox);
        AddFormRow(form, "备注", _tcpDescriptionTextBox);
        AddFormRow(form, "启用状态", _tcpEnabledCheckBox);

        root.Controls.Add(left, 0, 0);
        root.Controls.Add(form, 1, 0);
        return root;
    }

    private Control BuildSerialProfilesPage()
    {
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            Padding = new Padding(8),
            BackColor = BackColor
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 230));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        _serialList.Dock = DockStyle.Fill;
        _serialList.SelectedIndexChanged += (_, _) => SelectSerialProfile(_serialList.SelectedIndex);

        var left = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
        left.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        left.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        left.Controls.Add(_serialList, 0, 0);

        var leftButtons = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true };
        leftButtons.Controls.Add(CreateButton("新增串口", (_, _) => AddSerialProfile()));
        leftButtons.Controls.Add(CreateButton("删除", (_, _) => RemoveSelectedSerialProfile()));
        left.Controls.Add(leftButtons, 0, 1);

        _serialProfileEnabledCheckBox.Text = "启用该 Profile";
        ConfigureNumeric(_serialBaudRateInput, 110, 1_000_000, 9600, 0);
        ConfigureNumeric(_serialDataBitsInput, 5, 8, 8, 0);
        _serialStopBitsCombo.DropDownStyle = ComboBoxStyle.DropDownList;
        _serialStopBitsCombo.Items.AddRange(["One", "OnePointFive", "Two"]);
        _serialParityCombo.DropDownStyle = ComboBoxStyle.DropDownList;
        _serialParityCombo.Items.AddRange(["None", "Odd", "Even"]);

        var form = CreateFormGrid();
        AddFormRow(form, "ProfileId", _serialProfileIdTextBox);
        AddFormRow(form, "名称", _serialProfileNameTextBox);
        AddFormRow(form, "串口号", _serialPortNameTextBox);
        AddFormRow(form, "波特率", _serialBaudRateInput);
        AddFormRow(form, "数据位", _serialDataBitsInput);
        AddFormRow(form, "停止位", _serialStopBitsCombo);
        AddFormRow(form, "校验位", _serialParityCombo);
        AddFormRow(form, "启用状态", _serialProfileEnabledCheckBox);

        root.Controls.Add(left, 0, 0);
        root.Controls.Add(form, 1, 0);
        return root;
    }

    private async Task LoadSettingsAsync()
    {
        try
        {
            var snapshot = await _settingsService.LoadAsync();
            _cameraBindings.Clear();
            _cameraBindings.AddRange(snapshot.Cameras);
            _activeCameraId = snapshot.ActiveCameraId;
            _plcProfiles.Clear();
            _plcProfiles.AddRange(snapshot.PlcProfiles);
            _tcpProfiles.Clear();
            _tcpProfiles.AddRange(snapshot.TcpProfiles);
            _serialProfiles.Clear();
            _serialProfiles.AddRange(snapshot.SerialProfiles);
            _revision = snapshot.Revision;

            RefreshCameraList();
            RefreshPlcList();
            RefreshTcpList();
            RefreshSerialList();
            _commStatusLabel.ForeColor = Color.DimGray;
            _commStatusLabel.Text = $"已加载通讯配置 (rev #{_revision})：PLC {_plcProfiles.Count} / TCP {_tcpProfiles.Count} / 串口 {_serialProfiles.Count}。";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"加载现场硬件设置失败：{ex.Message}", "现场硬件设置", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    // ─── Camera Handlers ───────────────────────────────────────────

    private void RefreshCameraList()
    {
        _loadingCameraForm = true;
        try
        {
            _cameraList.Items.Clear();
            foreach (var binding in _cameraBindings)
            {
                var activeSuffix = binding.Id.Equals(_activeCameraId, StringComparison.OrdinalIgnoreCase) ? "  [活动]" : string.Empty;
                _cameraList.Items.Add($"{binding.DisplayName} ({binding.Id}){activeSuffix}");
            }

            _selectedCameraIndex = _cameraBindings.Count > 0 ? Math.Clamp(_selectedCameraIndex, 0, _cameraBindings.Count - 1) : -1;
            _cameraList.SelectedIndex = _selectedCameraIndex;
            LoadCameraForm(_selectedCameraIndex);
        }
        finally
        {
            _loadingCameraForm = false;
        }
    }

    private void SelectCamera(int nextIndex)
    {
        if (_loadingCameraForm)
        {
            return;
        }

        CommitCameraForm(_selectedCameraIndex);
        _selectedCameraIndex = nextIndex;
        LoadCameraForm(nextIndex);
    }

    private void LoadCameraForm(int index)
    {
        _loadingCameraForm = true;
        try
        {
            var hasCamera = index >= 0 && index < _cameraBindings.Count;
            SetCameraEditorEnabled(hasCamera);
            if (!hasCamera)
            {
                _cameraIdTextBox.Text = string.Empty;
                _cameraNameTextBox.Text = string.Empty;
                _cameraSerialTextBox.Text = string.Empty;
                _cameraManufacturerTextBox.Text = string.Empty;
                _cameraExposureInput.Value = 5000;
                _cameraGainInput.Value = 1;
                _cameraPixelFormatCombo.SelectedItem = "Mono8";
                _cameraTriggerModeCombo.SelectedItem = "Software";
                _cameraHardwareTriggerSourceCombo.SelectedItem = "Line0";
                _cameraSoftwareTriggerSourceCombo.SelectedItem = "Manual";
                _cameraTargetFrameRateInput.Value = CameraTriggerModeExtensions.DefaultTargetFrameRateFps;
                _enterDebounceInput.Value = CameraSoftwareTriggerSourceExtensions.DefaultEnterPhotoelectricDebounceMs;
                _enterTimeoutInput.Value = CameraSoftwareTriggerSourceExtensions.DefaultEnterPhotoelectricTimeoutMs;
                _enterDeviceTextBox.Text = string.Empty;
                _ignoreEnterBusyCheckBox.Checked = true;
                _serialTriggerPortTextBox.Text = string.Empty;
                _serialTriggerBaudInput.Value = CameraSoftwareTriggerSourceExtensions.DefaultSerialPhotoelectricBaudRate;
                _serialTriggerDebounceInput.Value = CameraSoftwareTriggerSourceExtensions.DefaultEnterPhotoelectricDebounceMs;
                _serialTriggerTimeoutInput.Value = CameraSoftwareTriggerSourceExtensions.DefaultEnterPhotoelectricTimeoutMs;
                _ignoreSerialBusyCheckBox.Checked = true;
                _cameraEnabledCheckBox.Checked = true;
                SyncCameraTriggerControls();
                return;
            }

            var binding = _cameraBindings[index];
            binding.Normalize();
            _cameraIdTextBox.Text = binding.Id;
            _cameraNameTextBox.Text = binding.DisplayName;
            _cameraSerialTextBox.Text = binding.SerialNumber;
            _cameraManufacturerTextBox.Text = binding.Manufacturer;
            SetNumericValue(_cameraExposureInput, binding.ExposureTimeUs);
            SetNumericValue(_cameraGainInput, binding.GainDb);
            SelectComboValue(_cameraPixelFormatCombo, binding.PixelFormat);
            SelectComboValue(_cameraTriggerModeCombo, CameraTriggerModeExtensions.Normalize(binding.TriggerMode).ToConfigValue());
            SelectComboValue(_cameraHardwareTriggerSourceCombo, CameraHardwareTriggerSourceExtensions.Normalize(binding.HardwareTriggerSource));
            SelectComboValue(_cameraSoftwareTriggerSourceCombo, CameraSoftwareTriggerSourceExtensions.Normalize(binding.SoftwareTriggerSource).ToConfigValue());
            SetNumericValue(_cameraTargetFrameRateInput, CameraTriggerModeExtensions.NormalizeTargetFrameRate(binding.TargetFrameRateFps));
            SetNumericValue(_enterDebounceInput, binding.EnterPhotoelectricDebounceMs);
            SetNumericValue(_enterTimeoutInput, binding.EnterPhotoelectricTimeoutMs);
            _enterDeviceTextBox.Text = binding.EnterPhotoelectricDeviceId;
            _ignoreEnterBusyCheckBox.Checked = binding.IgnoreEnterTriggerWhileBusy;
            _serialTriggerPortTextBox.Text = binding.SerialPhotoelectricPortName;
            SetNumericValue(_serialTriggerBaudInput, binding.SerialPhotoelectricBaudRate);
            SetNumericValue(_serialTriggerDebounceInput, binding.SerialPhotoelectricDebounceMs);
            SetNumericValue(_serialTriggerTimeoutInput, binding.SerialPhotoelectricTimeoutMs);
            _ignoreSerialBusyCheckBox.Checked = binding.IgnoreSerialPhotoelectricTriggerWhileBusy;
            _cameraEnabledCheckBox.Checked = binding.IsEnabled;
            SyncCameraTriggerControls();
        }
        finally
        {
            _loadingCameraForm = false;
        }
    }

    private void CommitCameraForm(int index)
    {
        if (_loadingCameraForm || index < 0 || index >= _cameraBindings.Count)
        {
            return;
        }

        var binding = _cameraBindings[index];
        binding.Id = string.IsNullOrWhiteSpace(_cameraIdTextBox.Text) ? binding.Id : _cameraIdTextBox.Text.Trim();
        binding.DisplayName = _cameraNameTextBox.Text.Trim();
        binding.SerialNumber = _cameraSerialTextBox.Text.Trim();
        binding.Manufacturer = _cameraManufacturerTextBox.Text.Trim();
        binding.ExposureTimeUs = (double)_cameraExposureInput.Value;
        binding.GainDb = (double)_cameraGainInput.Value;
        binding.PixelFormat = _cameraPixelFormatCombo.Text;
        binding.TriggerMode = CameraTriggerModeExtensions.Normalize(_cameraTriggerModeCombo.Text).ToConfigValue();
        binding.HardwareTriggerSource = CameraHardwareTriggerSourceExtensions.Normalize(_cameraHardwareTriggerSourceCombo.Text);
        binding.SoftwareTriggerSource = CameraSoftwareTriggerSourceExtensions.Normalize(_cameraSoftwareTriggerSourceCombo.Text).ToConfigValue();
        binding.TargetFrameRateFps = (int)_cameraTargetFrameRateInput.Value;
        binding.EnterPhotoelectricDebounceMs = (int)_enterDebounceInput.Value;
        binding.EnterPhotoelectricTimeoutMs = (int)_enterTimeoutInput.Value;
        binding.EnterPhotoelectricDeviceId = _enterDeviceTextBox.Text.Trim();
        binding.IgnoreEnterTriggerWhileBusy = _ignoreEnterBusyCheckBox.Checked;
        binding.SerialPhotoelectricPortName = _serialTriggerPortTextBox.Text.Trim();
        binding.SerialPhotoelectricBaudRate = (int)_serialTriggerBaudInput.Value;
        binding.SerialPhotoelectricDebounceMs = (int)_serialTriggerDebounceInput.Value;
        binding.SerialPhotoelectricTimeoutMs = (int)_serialTriggerTimeoutInput.Value;
        binding.IgnoreSerialPhotoelectricTriggerWhileBusy = _ignoreSerialBusyCheckBox.Checked;
        binding.IsEnabled = _cameraEnabledCheckBox.Checked;
        binding.Normalize();
    }

    private void SetCameraEditorEnabled(bool enabled)
    {
        foreach (var control in new Control[]
        {
            _cameraIdTextBox, _cameraNameTextBox, _cameraSerialTextBox, _cameraManufacturerTextBox,
            _cameraExposureInput, _cameraGainInput, _cameraPixelFormatCombo, _cameraTriggerModeCombo,
            _cameraHardwareTriggerSourceCombo, _cameraSoftwareTriggerSourceCombo, _cameraTargetFrameRateInput,
            _enterDebounceInput, _enterTimeoutInput, _enterDeviceTextBox, _ignoreEnterBusyCheckBox,
            _serialTriggerPortTextBox, _serialTriggerBaudInput, _serialTriggerDebounceInput,
            _serialTriggerTimeoutInput, _ignoreSerialBusyCheckBox, _cameraEnabledCheckBox
        })
        {
            control.Enabled = enabled;
        }

        SyncCameraTriggerControls();
    }

    private void SyncCameraTriggerControls()
    {
        var hasCamera = _selectedCameraIndex >= 0 && _selectedCameraIndex < _cameraBindings.Count;
        if (!hasCamera)
        {
            foreach (var control in new Control[]
            {
                _cameraHardwareTriggerSourceCombo, _cameraSoftwareTriggerSourceCombo, _cameraTargetFrameRateInput,
                _enterDebounceInput, _enterTimeoutInput, _enterDeviceTextBox, _ignoreEnterBusyCheckBox,
                _serialTriggerPortTextBox, _serialTriggerBaudInput, _serialTriggerDebounceInput,
                _serialTriggerTimeoutInput, _ignoreSerialBusyCheckBox
            })
            {
                control.Enabled = false;
            }

            return;
        }

        var triggerMode = CameraTriggerModeExtensions.Normalize(_cameraTriggerModeCombo.Text);
        var softwareSource = CameraSoftwareTriggerSourceExtensions.Normalize(_cameraSoftwareTriggerSourceCombo.Text);
        var isSoftware = triggerMode == CameraTriggerMode.Software;
        var isExternal = triggerMode == CameraTriggerMode.External;
        var isEnterPhotoelectric = isSoftware && softwareSource == CameraSoftwareTriggerSource.EnterPhotoelectric;
        var isSerialPhotoelectric = isSoftware && softwareSource == CameraSoftwareTriggerSource.SerialPhotoelectric;

        _cameraHardwareTriggerSourceCombo.Enabled = isExternal;
        _cameraSoftwareTriggerSourceCombo.Enabled = isSoftware;
        _cameraTargetFrameRateInput.Enabled = !isSoftware;
        _enterDebounceInput.Enabled = isEnterPhotoelectric;
        _enterTimeoutInput.Enabled = isEnterPhotoelectric;
        _enterDeviceTextBox.Enabled = isEnterPhotoelectric;
        _ignoreEnterBusyCheckBox.Enabled = isEnterPhotoelectric;
        _serialTriggerPortTextBox.Enabled = isSerialPhotoelectric;
        _serialTriggerBaudInput.Enabled = isSerialPhotoelectric;
        _serialTriggerDebounceInput.Enabled = isSerialPhotoelectric;
        _serialTriggerTimeoutInput.Enabled = isSerialPhotoelectric;
        _ignoreSerialBusyCheckBox.Enabled = isSerialPhotoelectric;
    }

    private async Task DiscoverAndAddCamerasAsync()
    {
        CommitCameraForm(_selectedCameraIndex);
        var devices = (await _settingsService.DiscoverCamerasAsync()).ToList();
        var added = 0;
        foreach (var device in devices)
        {
            if (string.IsNullOrWhiteSpace(device.CameraId) ||
                _cameraBindings.Any(binding => binding.SerialNumber.Equals(device.CameraId, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            _cameraBindings.Add(new CameraBindingConfig
            {
                Id = BuildCameraBindingId(device),
                DisplayName = string.IsNullOrWhiteSpace(device.Name) ? device.CameraId : device.Name,
                SerialNumber = device.CameraId,
                IpAddress = device.IpAddress ?? string.Empty,
                Manufacturer = string.IsNullOrWhiteSpace(device.Manufacturer) ? "Huaray" : device.Manufacturer,
                ModelName = device.Model ?? string.Empty,
                InterfaceType = device.ConnectionType ?? string.Empty,
                IsEnabled = true
            });
            added += 1;
        }

        if (string.IsNullOrWhiteSpace(_activeCameraId) && _cameraBindings.Count > 0)
        {
            _activeCameraId = _cameraBindings[0].Id;
        }

        RefreshCameraList();
        _cameraStatusLabel.Text = added > 0 ? $"已添加 {added} 台在线相机。" : "未发现新的在线相机。";
    }

    private void AddCamera()
    {
        CommitCameraForm(_selectedCameraIndex);
        var binding = new CameraBindingConfig
        {
            Id = $"cam-{Guid.NewGuid():N}"[..12],
            DisplayName = "Camera",
            IsEnabled = true
        };
        binding.Normalize();
        _cameraBindings.Add(binding);
        if (string.IsNullOrWhiteSpace(_activeCameraId))
        {
            _activeCameraId = binding.Id;
        }

        _selectedCameraIndex = _cameraBindings.Count - 1;
        RefreshCameraList();
    }

    private void RemoveSelectedCamera()
    {
        if (_selectedCameraIndex < 0 || _selectedCameraIndex >= _cameraBindings.Count)
        {
            return;
        }

        var binding = _cameraBindings[_selectedCameraIndex];
        if (MessageBox.Show(this, $"删除相机绑定“{binding.DisplayName}”？", "删除相机", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
        {
            return;
        }

        _cameraBindings.RemoveAt(_selectedCameraIndex);
        if (binding.Id.Equals(_activeCameraId, StringComparison.OrdinalIgnoreCase))
        {
            _activeCameraId = _cameraBindings.FirstOrDefault(item => item.IsEnabled)?.Id
                ?? _cameraBindings.FirstOrDefault()?.Id
                ?? string.Empty;
        }

        _selectedCameraIndex = Math.Min(_selectedCameraIndex, _cameraBindings.Count - 1);
        RefreshCameraList();
    }

    private void SetSelectedCameraActive()
    {
        CommitCameraForm(_selectedCameraIndex);
        if (_selectedCameraIndex < 0 || _selectedCameraIndex >= _cameraBindings.Count)
        {
            return;
        }

        _activeCameraId = _cameraBindings[_selectedCameraIndex].Id;
        RefreshCameraList();
    }

    private async Task TestSelectedCameraAsync()
    {
        CommitCameraForm(_selectedCameraIndex);
        if (_selectedCameraIndex < 0 || _selectedCameraIndex >= _cameraBindings.Count)
        {
            return;
        }

        _cameraStatusLabel.Text = "正在测试相机连接...";
        var result = await _settingsService.TestCameraAsync(_cameraBindings[_selectedCameraIndex]);
        _cameraStatusLabel.ForeColor = result.Success ? Color.SeaGreen : Color.Firebrick;
        _cameraStatusLabel.Text = result.Message;
    }

    private async Task SaveCameraSettingsAsync()
    {
        CommitCameraForm(_selectedCameraIndex);
        try
        {
            var snapshot = await _settingsService.SaveCameraBindingsAsync(_cameraBindings, _activeCameraId, _revision);
            _cameraBindings.Clear();
            _cameraBindings.AddRange(snapshot.Cameras);
            _activeCameraId = snapshot.ActiveCameraId;
            _revision = snapshot.Revision;
            _cameraStatusLabel.ForeColor = Color.SeaGreen;
            _cameraStatusLabel.Text = "相机配置已保存并应用到当前 Station。";
            RefreshCameraList();
        }
        catch (Exception ex)
        {
            _cameraStatusLabel.ForeColor = Color.Firebrick;
            _cameraStatusLabel.Text = $"保存失败：{ex.Message}";
        }
    }

    // ─── PLC / Modbus Profile Handlers ─────────────────────────────

    private void ConfigurePlcBindingsGrid()
    {
        _plcBindingsGrid.Dock = DockStyle.Fill;
        _plcBindingsGrid.AutoGenerateColumns = false;
        _plcBindingsGrid.AllowUserToAddRows = false;
        _plcBindingsGrid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _plcBindingsGrid.MultiSelect = false;
        _plcBindingsGrid.DataError += (_, e) => e.ThrowException = false;
        _plcBindingsGrid.Columns.Add(new DataGridViewTextBoxColumn { DataPropertyName = nameof(PlcBindingRow.Address), HeaderText = "地址", Width = 110 });
        var dataTypeCol = new DataGridViewComboBoxColumn
        {
            DataPropertyName = nameof(PlcBindingRow.DataType),
            HeaderText = "数据类型",
            Width = 90,
            FlatStyle = FlatStyle.Flat
        };
        dataTypeCol.Items.AddRange(PlcDataTypes);
        _plcBindingsGrid.Columns.Add(dataTypeCol);
        _plcBindingsGrid.Columns.Add(new DataGridViewCheckBoxColumn { DataPropertyName = nameof(PlcBindingRow.CanRead), HeaderText = "可读", Width = 52 });
        _plcBindingsGrid.Columns.Add(new DataGridViewCheckBoxColumn { DataPropertyName = nameof(PlcBindingRow.CanWrite), HeaderText = "可写", Width = 52 });
        _plcBindingsGrid.Columns.Add(new DataGridViewTextBoxColumn { DataPropertyName = nameof(PlcBindingRow.MaxElementCount), HeaderText = "最大数量", Width = 72 });
        _plcBindingsGrid.Columns.Add(new DataGridViewTextBoxColumn
        {
            DataPropertyName = nameof(PlcBindingRow.AllowedFunctionCodesText),
            HeaderText = "Modbus功能码(逗号分隔)",
            AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill
        });
    }

    private void RefreshPlcList()
    {
        _loadingPlcForm = true;
        try
        {
            _plcList.Items.Clear();
            foreach (var profile in _plcProfiles)
            {
                var name = string.IsNullOrWhiteSpace(profile.Name) ? profile.Id : profile.Name;
                var disabled = profile.Enabled ? string.Empty : " [禁用]";
                _plcList.Items.Add($"{name} ({profile.Id}) [{profile.Protocol}]{disabled}");
            }

            _selectedPlcIndex = _plcProfiles.Count > 0 ? Math.Clamp(_selectedPlcIndex, 0, _plcProfiles.Count - 1) : -1;
            _plcList.SelectedIndex = _selectedPlcIndex;
            LoadPlcForm(_selectedPlcIndex);
        }
        finally
        {
            _loadingPlcForm = false;
        }
    }

    private void SelectPlcProfile(int nextIndex)
    {
        if (_loadingPlcForm)
        {
            return;
        }

        CommitPlcForm(_selectedPlcIndex);
        _selectedPlcIndex = nextIndex;
        LoadPlcForm(nextIndex);
    }

    private void LoadPlcForm(int index)
    {
        _loadingPlcForm = true;
        try
        {
            var hasItem = index >= 0 && index < _plcProfiles.Count;
            foreach (var control in new Control[]
            {
                _plcIdTextBox, _plcNameTextBox, _plcEnabledCheckBox, _plcProtocolCombo, _plcHostTextBox,
                _plcPortInput, _s7CpuTypeCombo, _s7RackInput, _s7SlotInput, _modbusUnitIdInput,
                _plcByteOrderCombo, _plcHeartbeatAddressTextBox, _plcHeartbeatIntervalInput, _plcBindingsGrid
            })
            {
                control.Enabled = hasItem;
            }

            if (!hasItem)
            {
                _plcIdTextBox.Text = string.Empty;
                _plcNameTextBox.Text = string.Empty;
                _plcEnabledCheckBox.Checked = true;
                SelectComboValue(_plcProtocolCombo, ExecutionPlcProtocols.ModbusTcp);
                _plcHostTextBox.Text = string.Empty;
                SetNumericValue(_plcPortInput, 502);
                SelectComboValue(_s7CpuTypeCombo, "S71200");
                SetNumericValue(_s7RackInput, 0);
                SetNumericValue(_s7SlotInput, 1);
                SetNumericValue(_modbusUnitIdInput, 1);
                SelectComboValue(_plcByteOrderCombo, "Default");
                _plcHeartbeatAddressTextBox.Text = string.Empty;
                SetNumericValue(_plcHeartbeatIntervalInput, 0);
                _plcBindings = [];
                _plcBindingsGrid.DataSource = _plcBindings;
                return;
            }

            var profile = _plcProfiles[index];
            profile.Normalize();
            _plcIdTextBox.Text = profile.Id;
            _plcNameTextBox.Text = profile.Name;
            _plcEnabledCheckBox.Checked = profile.Enabled;
            SelectComboValue(_plcProtocolCombo, profile.Protocol);
            _plcHostTextBox.Text = profile.Host;
            SetNumericValue(_plcPortInput, profile.Port > 0 ? profile.Port : GetDefaultPlcPort(profile.Protocol));
            SelectComboValue(_s7CpuTypeCombo, profile.CpuType);
            SetNumericValue(_s7RackInput, profile.Rack);
            SetNumericValue(_s7SlotInput, profile.Slot);
            SetNumericValue(_modbusUnitIdInput, profile.UnitId);
            SelectComboValue(_plcByteOrderCombo, profile.ByteOrder);
            _plcHeartbeatAddressTextBox.Text = profile.HeartbeatAddress;
            SetNumericValue(_plcHeartbeatIntervalInput, profile.HeartbeatIntervalMs);

            _plcBindings = new BindingList<PlcBindingRow>(
                profile.Bindings.Select(PlcBindingRow.FromEntity).ToList());
            _plcBindingsGrid.DataSource = _plcBindings;
            SyncPlcProtocolControls();
        }
        finally
        {
            _loadingPlcForm = false;
        }
    }

    private void CommitPlcForm(int index)
    {
        if (_loadingPlcForm || index < 0 || index >= _plcProfiles.Count)
        {
            return;
        }

        _plcBindingsGrid.EndEdit();
        var profile = _plcProfiles[index];
        profile.Id = _plcIdTextBox.Text.Trim();
        profile.Name = _plcNameTextBox.Text.Trim();
        profile.Enabled = _plcEnabledCheckBox.Checked;
        profile.Protocol = _plcProtocolCombo.Text.Trim();
        profile.Host = _plcHostTextBox.Text.Trim();
        profile.Port = (int)_plcPortInput.Value;
        profile.CpuType = _s7CpuTypeCombo.Text.Trim();
        profile.Rack = (int)_s7RackInput.Value;
        profile.Slot = (int)_s7SlotInput.Value;
        profile.UnitId = (int)_modbusUnitIdInput.Value;
        profile.ByteOrder = _plcByteOrderCombo.Text.Trim();
        profile.HeartbeatAddress = _plcHeartbeatAddressTextBox.Text.Trim();
        profile.HeartbeatIntervalMs = (int)_plcHeartbeatIntervalInput.Value;
        profile.Bindings = _plcBindings
            .Where(row => !string.IsNullOrWhiteSpace(row.Address))
            .Select(row => row.ToEntity())
            .ToList();
        profile.Normalize();
    }

    private void OnPlcProtocolChanged()
    {
        if (_loadingPlcForm)
        {
            return;
        }

        var currentPort = (int)_plcPortInput.Value;
        if (currentPort is 102 or 502 or 5002 or 9600)
        {
            SetNumericValue(_plcPortInput, GetDefaultPlcPort(_plcProtocolCombo.Text));
        }

        SyncPlcProtocolControls();
    }

    private void SyncPlcProtocolControls()
    {
        var hasItem = _selectedPlcIndex >= 0 && _selectedPlcIndex < _plcProfiles.Count;
        var protocol = _plcProtocolCombo.Text.Trim();
        var isS7 = hasItem && string.Equals(protocol, ExecutionPlcProtocols.SiemensS7, StringComparison.OrdinalIgnoreCase);
        var isModbus = hasItem && string.Equals(protocol, ExecutionPlcProtocols.ModbusTcp, StringComparison.OrdinalIgnoreCase);

        _s7CpuTypeCombo.Enabled = isS7;
        _s7RackInput.Enabled = isS7;
        _s7SlotInput.Enabled = isS7;
        _modbusUnitIdInput.Enabled = isModbus;
    }

    private void AddPlcProfile()
    {
        CommitPlcForm(_selectedPlcIndex);
        var nextIndex = _plcProfiles.Count + 1;
        var profile = new PlcExecutionResourceProfile
        {
            Id = $"plc-{nextIndex}",
            Name = $"PLC {nextIndex}",
            Enabled = true,
            Protocol = ExecutionPlcProtocols.ModbusTcp,
            Host = "127.0.0.1",
            Port = 502,
            CpuType = "S71200",
            Rack = 0,
            Slot = 1,
            UnitId = 1,
            ByteOrder = "Default",
            Bindings =
            [
                new PlcExecutionResourceBinding
                {
                    Address = "0",
                    DataType = "Word",
                    CanRead = true,
                    CanWrite = false,
                    MaxElementCount = 10,
                    AllowedFunctionCodes = ["ReadHolding"]
                }
            ]
        };
        _plcProfiles.Add(profile);
        _selectedPlcIndex = _plcProfiles.Count - 1;
        RefreshPlcList();
    }

    private void RemoveSelectedPlcProfile()
    {
        if (_selectedPlcIndex < 0 || _selectedPlcIndex >= _plcProfiles.Count)
        {
            return;
        }

        _plcProfiles.RemoveAt(_selectedPlcIndex);
        _selectedPlcIndex = Math.Min(_selectedPlcIndex, _plcProfiles.Count - 1);
        RefreshPlcList();
    }

    private void AddPlcBindingRow()
    {
        if (_selectedPlcIndex < 0 || _selectedPlcIndex >= _plcProfiles.Count)
        {
            return;
        }

        var protocol = _plcProtocolCombo.Text.Trim();
        var isModbus = string.Equals(protocol, ExecutionPlcProtocols.ModbusTcp, StringComparison.OrdinalIgnoreCase);
        var defaultAddress = protocol switch
        {
            ExecutionPlcProtocols.SiemensS7 => "DB1.DBW0",
            ExecutionPlcProtocols.MitsubishiMc => "D100",
            ExecutionPlcProtocols.OmronFins => "DM100",
            _ => "0"
        };
        _plcBindings.Add(new PlcBindingRow
        {
            Address = defaultAddress,
            DataType = "Word",
            CanRead = true,
            CanWrite = false,
            MaxElementCount = isModbus ? 10 : 1,
            AllowedFunctionCodesText = isModbus ? "ReadHolding" : string.Empty
        });
    }

    private void DeleteSelectedPlcBindingRow()
    {
        if (_plcBindingsGrid.CurrentRow?.DataBoundItem is PlcBindingRow row)
        {
            _plcBindings.Remove(row);
        }
    }

    private async Task TestSelectedPlcProfileAsync()
    {
        CommitPlcForm(_selectedPlcIndex);
        if (_selectedPlcIndex < 0 || _selectedPlcIndex >= _plcProfiles.Count)
        {
            return;
        }

        var profileId = _plcProfiles[_selectedPlcIndex].Id;
        _commStatusLabel.ForeColor = Color.DimGray;
        _commStatusLabel.Text = $"正在测试已保存的 PLC Profile '{profileId}'...";
        var result = await _settingsService.TestPlcConnectionAsync(profileId, CancellationToken.None);
        _commStatusLabel.ForeColor = result.Success ? Color.SeaGreen : Color.Firebrick;
        _commStatusLabel.Text = result.Message;
    }

    // ─── TCP Profile Handlers ──────────────────────────────────────

    private void RefreshTcpList()
    {
        _loadingTcpForm = true;
        try
        {
            _tcpList.Items.Clear();
            foreach (var profile in _tcpProfiles)
            {
                var disabled = profile.Enabled ? string.Empty : " [禁用]";
                _tcpList.Items.Add($"{profile.Name} ({profile.Id}) [{profile.Mode}]{disabled}");
            }

            _selectedTcpIndex = _tcpProfiles.Count > 0 ? Math.Clamp(_selectedTcpIndex, 0, _tcpProfiles.Count - 1) : -1;
            _tcpList.SelectedIndex = _selectedTcpIndex;
            LoadTcpForm(_selectedTcpIndex);
        }
        finally
        {
            _loadingTcpForm = false;
        }
    }

    private void SelectTcpProfile(int nextIndex)
    {
        if (_loadingTcpForm)
        {
            return;
        }

        CommitTcpForm(_selectedTcpIndex);
        _selectedTcpIndex = nextIndex;
        LoadTcpForm(nextIndex);
    }

    private void LoadTcpForm(int index)
    {
        _loadingTcpForm = true;
        try
        {
            var hasItem = index >= 0 && index < _tcpProfiles.Count;
            foreach (var control in new Control[]
            {
                _tcpIdTextBox, _tcpNameTextBox, _tcpEnabledCheckBox, _tcpModeCombo,
                _tcpRemoteHostTextBox, _tcpRemotePortInput, _tcpLocalHostTextBox, _tcpLocalPortInput,
                _tcpEncodingCombo, _tcpFrameModeCombo, _tcpLineEndingCombo, _tcpFixedLengthInput,
                _tcpTimeoutInput, _tcpKeepAliveCheckBox, _tcpReconnectCheckBox,
                _tcpConnectOnStartupCheckBox, _tcpDescriptionTextBox
            })
            {
                control.Enabled = hasItem;
            }

            if (!hasItem)
            {
                _tcpIdTextBox.Text = string.Empty;
                _tcpNameTextBox.Text = string.Empty;
                _tcpEnabledCheckBox.Checked = true;
                SelectComboValue(_tcpModeCombo, TcpCommunicationProfile.ModeClient);
                _tcpRemoteHostTextBox.Text = "127.0.0.1";
                SetNumericValue(_tcpRemotePortInput, 9000);
                _tcpLocalHostTextBox.Text = "127.0.0.1";
                SetNumericValue(_tcpLocalPortInput, 9001);
                SelectComboValue(_tcpEncodingCombo, TcpCommunicationProfile.EncodingUtf8);
                SelectComboValue(_tcpFrameModeCombo, TcpCommunicationProfile.FrameModeRaw);
                SelectComboValue(_tcpLineEndingCombo, TcpCommunicationProfile.LineEndingNone);
                SetNumericValue(_tcpFixedLengthInput, 0);
                SetNumericValue(_tcpTimeoutInput, TcpCommunicationProfile.DefaultTimeoutMs);
                _tcpKeepAliveCheckBox.Checked = true;
                _tcpReconnectCheckBox.Checked = true;
                _tcpConnectOnStartupCheckBox.Checked = false;
                _tcpDescriptionTextBox.Text = string.Empty;
                return;
            }

            var profile = _tcpProfiles[index];
            profile.Normalize();
            _tcpIdTextBox.Text = profile.Id;
            _tcpNameTextBox.Text = profile.Name;
            _tcpEnabledCheckBox.Checked = profile.Enabled;
            SelectComboValue(_tcpModeCombo, profile.Mode);
            _tcpRemoteHostTextBox.Text = profile.RemoteHost;
            SetNumericValue(_tcpRemotePortInput, profile.RemotePort);
            _tcpLocalHostTextBox.Text = profile.LocalHost;
            SetNumericValue(_tcpLocalPortInput, profile.LocalPort);
            SelectComboValue(_tcpEncodingCombo, profile.Encoding);
            SelectComboValue(_tcpFrameModeCombo, profile.FrameMode);
            SelectComboValue(_tcpLineEndingCombo, profile.LineEnding);
            SetNumericValue(_tcpFixedLengthInput, profile.FixedLength);
            SetNumericValue(_tcpTimeoutInput, profile.TimeoutMs);
            _tcpKeepAliveCheckBox.Checked = profile.KeepAlive;
            _tcpReconnectCheckBox.Checked = profile.Reconnect;
            _tcpConnectOnStartupCheckBox.Checked = profile.ConnectOnStartup;
            _tcpDescriptionTextBox.Text = profile.Description;
            SyncTcpControls();
        }
        finally
        {
            _loadingTcpForm = false;
        }
    }

    private void CommitTcpForm(int index)
    {
        if (_loadingTcpForm || index < 0 || index >= _tcpProfiles.Count)
        {
            return;
        }

        var profile = _tcpProfiles[index];
        profile.Id = _tcpIdTextBox.Text.Trim();
        profile.Name = _tcpNameTextBox.Text.Trim();
        profile.Enabled = _tcpEnabledCheckBox.Checked;
        profile.Mode = TcpCommunicationProfile.NormalizeMode(_tcpModeCombo.Text);
        profile.RemoteHost = _tcpRemoteHostTextBox.Text.Trim();
        profile.RemotePort = (int)_tcpRemotePortInput.Value;
        profile.LocalHost = _tcpLocalHostTextBox.Text.Trim();
        profile.LocalPort = (int)_tcpLocalPortInput.Value;
        profile.Encoding = TcpCommunicationProfile.NormalizeEncoding(_tcpEncodingCombo.Text);
        profile.FrameMode = TcpCommunicationProfile.NormalizeFrameMode(_tcpFrameModeCombo.Text);
        profile.LineEnding = TcpCommunicationProfile.NormalizeLineEnding(_tcpLineEndingCombo.Text);
        profile.FixedLength = (int)_tcpFixedLengthInput.Value;
        profile.TimeoutMs = (int)_tcpTimeoutInput.Value;
        profile.KeepAlive = _tcpKeepAliveCheckBox.Checked;
        profile.Reconnect = _tcpReconnectCheckBox.Checked;
        profile.ConnectOnStartup = _tcpConnectOnStartupCheckBox.Checked;
        profile.Description = _tcpDescriptionTextBox.Text.Trim();
        profile.Normalize();
    }

    private void SyncTcpControls()
    {
        var hasItem = _selectedTcpIndex >= 0 && _selectedTcpIndex < _tcpProfiles.Count;
        if (!hasItem)
        {
            return;
        }

        var isServer = string.Equals(_tcpModeCombo.Text, TcpCommunicationProfile.ModeServer, StringComparison.OrdinalIgnoreCase);
        _tcpRemoteHostTextBox.Enabled = !isServer;
        _tcpRemotePortInput.Enabled = !isServer;
        _tcpReconnectCheckBox.Enabled = !isServer;
        _tcpLocalHostTextBox.Enabled = isServer;
        _tcpLocalPortInput.Enabled = isServer;

        var frameMode = _tcpFrameModeCombo.Text;
        _tcpLineEndingCombo.Enabled = string.Equals(frameMode, TcpCommunicationProfile.FrameModeLine, StringComparison.OrdinalIgnoreCase);
        _tcpFixedLengthInput.Enabled = string.Equals(frameMode, TcpCommunicationProfile.FrameModeFixedLength, StringComparison.OrdinalIgnoreCase);
    }

    private void AddTcpProfile()
    {
        CommitTcpForm(_selectedTcpIndex);
        var nextIndex = _tcpProfiles.Count + 1;
        _tcpProfiles.Add(new TcpCommunicationProfile
        {
            Id = $"tcp-{nextIndex}",
            Name = $"TCP Profile {nextIndex}",
            Enabled = true,
            Mode = TcpCommunicationProfile.ModeClient,
            RemoteHost = "127.0.0.1",
            RemotePort = 9000,
            LocalHost = "127.0.0.1",
            LocalPort = 9001,
            Encoding = TcpCommunicationProfile.EncodingUtf8,
            FrameMode = TcpCommunicationProfile.FrameModeRaw,
            LineEnding = TcpCommunicationProfile.LineEndingNone,
            TimeoutMs = TcpCommunicationProfile.DefaultTimeoutMs,
            KeepAlive = true,
            Reconnect = true
        });
        _selectedTcpIndex = _tcpProfiles.Count - 1;
        RefreshTcpList();
    }

    private void RemoveSelectedTcpProfile()
    {
        if (_selectedTcpIndex < 0 || _selectedTcpIndex >= _tcpProfiles.Count)
        {
            return;
        }

        _tcpProfiles.RemoveAt(_selectedTcpIndex);
        _selectedTcpIndex = Math.Min(_selectedTcpIndex, _tcpProfiles.Count - 1);
        RefreshTcpList();
    }

    // ─── Serial Profile Handlers ───────────────────────────────────

    private void RefreshSerialList()
    {
        _loadingSerialForm = true;
        try
        {
            _serialList.Items.Clear();
            foreach (var profile in _serialProfiles)
            {
                var name = string.IsNullOrWhiteSpace(profile.Name) ? profile.Id : profile.Name;
                var disabled = profile.Enabled ? string.Empty : " [禁用]";
                _serialList.Items.Add($"{name} ({profile.Id}) [{profile.PortName}]{disabled}");
            }

            _selectedSerialIndex = _serialProfiles.Count > 0 ? Math.Clamp(_selectedSerialIndex, 0, _serialProfiles.Count - 1) : -1;
            _serialList.SelectedIndex = _selectedSerialIndex;
            LoadSerialForm(_selectedSerialIndex);
        }
        finally
        {
            _loadingSerialForm = false;
        }
    }

    private void SelectSerialProfile(int nextIndex)
    {
        if (_loadingSerialForm)
        {
            return;
        }

        CommitSerialForm(_selectedSerialIndex);
        _selectedSerialIndex = nextIndex;
        LoadSerialForm(nextIndex);
    }

    private void LoadSerialForm(int index)
    {
        _loadingSerialForm = true;
        try
        {
            var hasItem = index >= 0 && index < _serialProfiles.Count;
            foreach (var control in new Control[]
            {
                _serialProfileIdTextBox, _serialProfileNameTextBox, _serialProfileEnabledCheckBox,
                _serialPortNameTextBox, _serialBaudRateInput, _serialDataBitsInput,
                _serialStopBitsCombo, _serialParityCombo
            })
            {
                control.Enabled = hasItem;
            }

            if (!hasItem)
            {
                _serialProfileIdTextBox.Text = string.Empty;
                _serialProfileNameTextBox.Text = string.Empty;
                _serialProfileEnabledCheckBox.Checked = true;
                _serialPortNameTextBox.Text = "COM1";
                SetNumericValue(_serialBaudRateInput, 9600);
                SetNumericValue(_serialDataBitsInput, 8);
                SelectComboValue(_serialStopBitsCombo, "One");
                SelectComboValue(_serialParityCombo, "None");
                return;
            }

            var profile = _serialProfiles[index];
            profile.Normalize();
            _serialProfileIdTextBox.Text = profile.Id;
            _serialProfileNameTextBox.Text = profile.Name;
            _serialProfileEnabledCheckBox.Checked = profile.Enabled;
            _serialPortNameTextBox.Text = profile.PortName;
            SetNumericValue(_serialBaudRateInput, profile.BaudRate);
            SetNumericValue(_serialDataBitsInput, profile.DataBits);
            SelectComboValue(_serialStopBitsCombo, profile.StopBits);
            SelectComboValue(_serialParityCombo, profile.Parity);
        }
        finally
        {
            _loadingSerialForm = false;
        }
    }

    private void CommitSerialForm(int index)
    {
        if (_loadingSerialForm || index < 0 || index >= _serialProfiles.Count)
        {
            return;
        }

        var profile = _serialProfiles[index];
        profile.Id = _serialProfileIdTextBox.Text.Trim();
        profile.Name = _serialProfileNameTextBox.Text.Trim();
        profile.Enabled = _serialProfileEnabledCheckBox.Checked;
        profile.PortName = _serialPortNameTextBox.Text.Trim();
        profile.BaudRate = (int)_serialBaudRateInput.Value;
        profile.DataBits = (int)_serialDataBitsInput.Value;
        profile.StopBits = _serialStopBitsCombo.Text.Trim();
        profile.Parity = _serialParityCombo.Text.Trim();
        profile.Normalize();
    }

    private void AddSerialProfile()
    {
        CommitSerialForm(_selectedSerialIndex);
        var nextIndex = _serialProfiles.Count + 1;
        _serialProfiles.Add(new SerialExecutionResourceProfile
        {
            Id = $"serial-{nextIndex}",
            Name = $"串口 {nextIndex}",
            Enabled = true,
            PortName = "COM1",
            BaudRate = 9600,
            DataBits = 8,
            StopBits = "One",
            Parity = "None"
        });
        _selectedSerialIndex = _serialProfiles.Count - 1;
        RefreshSerialList();
    }

    private void RemoveSelectedSerialProfile()
    {
        if (_selectedSerialIndex < 0 || _selectedSerialIndex >= _serialProfiles.Count)
        {
            return;
        }

        _serialProfiles.RemoveAt(_selectedSerialIndex);
        _selectedSerialIndex = Math.Min(_selectedSerialIndex, _serialProfiles.Count - 1);
        RefreshSerialList();
    }

    private async Task SaveCommunicationProfilesAsync()
    {
        CommitPlcForm(_selectedPlcIndex);
        CommitTcpForm(_selectedTcpIndex);
        CommitSerialForm(_selectedSerialIndex);
        try
        {
            var snapshot = await _settingsService.SaveCommunicationProfilesAsync(
                _plcProfiles,
                _tcpProfiles,
                _serialProfiles,
                _revision);
            _plcProfiles.Clear();
            _plcProfiles.AddRange(snapshot.PlcProfiles);
            _tcpProfiles.Clear();
            _tcpProfiles.AddRange(snapshot.TcpProfiles);
            _serialProfiles.Clear();
            _serialProfiles.AddRange(snapshot.SerialProfiles);
            _revision = snapshot.Revision;

            RefreshPlcList();
            RefreshTcpList();
            RefreshSerialList();
            _commStatusLabel.ForeColor = Color.SeaGreen;
            _commStatusLabel.Text = $"设备通讯配置已保存并同步运行态 (rev #{_revision})。";
        }
        catch (Exception ex)
        {
            _commStatusLabel.ForeColor = Color.Firebrick;
            _commStatusLabel.Text = $"保存失败：{ex.Message}";
        }
    }

    private static int GetDefaultPlcPort(string? protocol)
    {
        return (protocol ?? string.Empty).Trim().ToUpperInvariant() switch
        {
            ExecutionPlcProtocols.SiemensS7 => 102,
            ExecutionPlcProtocols.MitsubishiMc => 5002,
            ExecutionPlcProtocols.OmronFins => 9600,
            _ => 502
        };
    }

    private static string BuildCameraBindingId(CameraInfo device)
    {
        var seed = string.IsNullOrWhiteSpace(device.CameraId) ? Guid.NewGuid().ToString("N") : device.CameraId;
        var safe = new string(seed.Where(char.IsLetterOrDigit).Take(8).ToArray());
        return string.IsNullOrWhiteSpace(safe) ? $"cam-{Guid.NewGuid():N}"[..12] : $"cam-{safe}";
    }

    private static TableLayoutPanel CreateFormGrid()
    {
        var form = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            AutoScroll = true,
            Padding = new Padding(12, 0, 0, 0)
        };
        form.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 110));
        form.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        return form;
    }

    private static TableLayoutPanel CreateCompactFourColumnForm()
    {
        var form = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            ColumnCount = 4,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(8, 0, 0, 4)
        };
        form.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 92));
        form.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        form.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 96));
        form.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        return form;
    }

    private static void AddFourColumnPair(TableLayoutPanel form, string leftLabel, Control leftInput, string rightLabel, Control rightInput)
    {
        var row = form.RowCount++;
        form.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        form.Controls.Add(new Label { Text = leftLabel, AutoSize = true, Margin = new Padding(0, 6, 6, 4) }, 0, row);
        leftInput.Dock = DockStyle.Fill;
        leftInput.Margin = new Padding(0, 3, 10, 3);
        form.Controls.Add(leftInput, 1, row);
        form.Controls.Add(new Label { Text = rightLabel, AutoSize = true, Margin = new Padding(0, 6, 6, 4) }, 2, row);
        rightInput.Dock = DockStyle.Fill;
        rightInput.Margin = new Padding(0, 3, 0, 3);
        form.Controls.Add(rightInput, 3, row);
    }

    private static void AddFormRow(TableLayoutPanel form, string label, Control input)
    {
        var row = form.RowCount++;
        form.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        form.Controls.Add(new Label
        {
            Text = label,
            AutoSize = true,
            TextAlign = ContentAlignment.MiddleLeft,
            Margin = new Padding(0, 8, 8, 8)
        }, 0, row);
        input.Dock = DockStyle.Top;
        input.Margin = new Padding(0, 4, 0, 4);
        form.Controls.Add(input, 1, row);
    }

    private static Button CreateButton(string text, EventHandler handler)
    {
        var button = new Button
        {
            Text = text,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(10, 5, 10, 5),
            Margin = new Padding(0, 0, 8, 6),
            FlatStyle = FlatStyle.System
        };
        button.Click += handler;
        return button;
    }

    private static void ConfigureNumeric(NumericUpDown input, decimal min, decimal max, decimal value, int decimals)
    {
        input.Minimum = min;
        input.Maximum = max;
        input.DecimalPlaces = decimals;
        input.Value = Math.Clamp(value, min, max);
        input.ThousandsSeparator = true;
    }

    private static void SetNumericValue(NumericUpDown input, double value) => SetNumericValue(input, (decimal)value);

    private static void SetNumericValue(NumericUpDown input, int value) => SetNumericValue(input, (decimal)value);

    private static void SetNumericValue(NumericUpDown input, decimal value)
    {
        input.Value = Math.Clamp(value, input.Minimum, input.Maximum);
    }

    private static void SelectComboValue(ComboBox combo, string value)
    {
        var index = combo.Items
            .Cast<object>()
            .Select((item, itemIndex) => new { Text = item.ToString() ?? string.Empty, Index = itemIndex })
            .FirstOrDefault(item => item.Text.Equals(value, StringComparison.OrdinalIgnoreCase))
            ?.Index ?? -1;

        if (index >= 0)
        {
            combo.SelectedIndex = index;
        }
        else if (combo.Items.Count > 0)
        {
            combo.SelectedIndex = 0;
        }
    }

    private sealed class PlcBindingRow
    {
        public string Address { get; set; } = string.Empty;
        public string DataType { get; set; } = "Word";
        public bool CanRead { get; set; } = true;
        public bool CanWrite { get; set; }
        public int MaxElementCount { get; set; } = 1;
        public string AllowedFunctionCodesText { get; set; } = string.Empty;

        public static PlcBindingRow FromEntity(PlcExecutionResourceBinding binding)
        {
            var normalizedType = PlcExecutionResourceBinding.NormalizeDataType(binding.DataType);
            if (!PlcDataTypes.Contains(normalizedType, StringComparer.OrdinalIgnoreCase))
            {
                normalizedType = "Word";
            }

            return new PlcBindingRow
            {
                Address = binding.Address,
                DataType = PlcDataTypes.First(t => t.Equals(normalizedType, StringComparison.OrdinalIgnoreCase)),
                CanRead = binding.CanRead,
                CanWrite = binding.CanWrite,
                MaxElementCount = Math.Max(1, binding.MaxElementCount),
                AllowedFunctionCodesText = string.Join(", ", binding.AllowedFunctionCodes ?? [])
            };
        }

        public PlcExecutionResourceBinding ToEntity() => new()
        {
            Address = (Address ?? string.Empty).Trim(),
            DataType = PlcExecutionResourceBinding.NormalizeDataType(DataType),
            CanRead = CanRead,
            CanWrite = CanWrite,
            MaxElementCount = Math.Max(1, MaxElementCount),
            AllowedFunctionCodes = (AllowedFunctionCodesText ?? string.Empty)
                .Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList()
        };
    }
}
