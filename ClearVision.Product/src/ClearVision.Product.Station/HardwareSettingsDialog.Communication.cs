using System.ComponentModel;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Station.UI;

namespace ClearVision.Product.Station;

public sealed partial class HardwareSettingsDialog
{
    // ─── PLC / Modbus Page & Handlers ──────────────────────────────

    private Control BuildPlcProfilesPage()
    {
        _plcList.SelectedIndexChanged += (_, _) =>
            SelectListItem(_plcList.SelectedIndex, _loadingPlcForm, ref _selectedPlcIndex, CommitPlcForm, LoadPlcForm);
        _plcProtocolCombo.SelectedIndexChanged += (_, _) => OnPlcProtocolChanged();

        var addBtn = StationTheme.CreateButton("新增 PLC", AntdUI.TTypeMini.Default, (_, _) => AddPlcProfile(), height: 30);
        var removeBtn = StationTheme.CreateButton(
            "删除", AntdUI.TTypeMini.Error, (_, _) => RemoveProfile(_plcProfiles, ref _selectedPlcIndex, RefreshPlcList), height: 30, ghost: true);
        var leftCard = CreateListCard("PLC / Modbus 列表", _plcList, out _plcCountLabel, addBtn, removeBtn);

        _testPlcButton = StationTheme.CreateButton("测试连接", AntdUI.TTypeMini.Default, async (_, _) => await TestSelectedPlcProfileAsync(), height: 30);

        var body = CreateGrid(1, 3, StationTheme.Surface);
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        body.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var form = CreateFourColumnFormTable(new Padding(0, 0, 0, 8));
        AddFourColumnPair(form, "ProfileId", _plcIdTextBox, "显示名称", _plcNameTextBox);
        AddFourColumnPair(form, "协议", _plcProtocolCombo, "主机 IP", _plcHostTextBox);
        AddFourColumnPair(form, "端口", _plcPortInput, "字节序", _plcByteOrderCombo);
        AddFourColumnPair(form, "S7 CPU", _s7CpuTypeCombo, "Modbus UnitId", _modbusUnitIdInput);
        AddFourColumnPair(form, "S7 Rack", _s7RackInput, "S7 Slot", _s7SlotInput);
        AddFourColumnPair(form, "心跳地址", _plcHeartbeatAddressTextBox, "心跳间隔 (ms)", _plcHeartbeatIntervalInput);
        AddFourColumnPair(form, "启用状态", _plcEnabledCheckBox);

        var whitelistBar = CreateTwoColumnHeaderRow(new Padding(0, 6, 0, 6));
        var whitelistTitle = StationTheme.CreateSectionTitle("读写地址白名单");
        whitelistTitle.Anchor = AnchorStyles.Left;
        var addRowBtn = StationTheme.CreateButton("添加白名单地址", AntdUI.TTypeMini.Default, (_, _) => AddPlcBindingRow(), height: 28);
        addRowBtn.Margin = new Padding(0, 0, 6, 0);
        var presetBtn = StationTheme.CreateButton("Modbus预设", AntdUI.TTypeMini.Default, (_, _) => ShowModbusPresetMenu(), height: 28);
        presetBtn.Margin = new Padding(0, 0, 6, 0);
        var delRowBtn = StationTheme.CreateButton("删除选中地址", AntdUI.TTypeMini.Error, (_, _) => DeleteSelectedPlcBindingRow(), height: 28, ghost: true);
        delRowBtn.Margin = new Padding(0);
        whitelistBar.Controls.Add(whitelistTitle, 0, 0);
        whitelistBar.Controls.Add(CreateActionFlow(wrapContents: false, addRowBtn, presetBtn, delRowBtn), 1, 0);

        ConfigurePlcBindingsGrid();
        body.Controls.Add(form, 0, 0);
        body.Controls.Add(whitelistBar, 0, 1);
        body.Controls.Add(_plcBindingsGrid, 0, 2);

        return CreateMasterDetailLayout(256, leftCard, CreateEditorCard("PLC / Modbus 参数", body, _testPlcButton));
    }

    private void ConfigurePlcBindingsGrid()
    {
        _plcBindingsGrid.Dock = DockStyle.Fill;
        _plcBindingsGrid.MinimumSize = new Size(0, 140);
        _plcBindingsGrid.AutoGenerateColumns = false;
        _plcBindingsGrid.AllowUserToAddRows = false;
        _plcBindingsGrid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _plcBindingsGrid.MultiSelect = false;
        _plcBindingsGrid.DataError += (_, e) => e.ThrowException = false;

        var dataTypeCol = new DataGridViewComboBoxColumn
        {
            DataPropertyName = nameof(PlcBindingRow.DataType), HeaderText = "数据类型", Width = 90, FlatStyle = FlatStyle.Flat
        };
        dataTypeCol.Items.AddRange(PlcDataTypes);

        _plcBindingsGrid.Columns.AddRange(
            new DataGridViewTextBoxColumn { DataPropertyName = nameof(PlcBindingRow.Address), HeaderText = "地址", Width = 100 },
            dataTypeCol,
            new DataGridViewCheckBoxColumn { DataPropertyName = nameof(PlcBindingRow.CanRead), HeaderText = "可读", Width = 48 },
            new DataGridViewCheckBoxColumn { DataPropertyName = nameof(PlcBindingRow.CanWrite), HeaderText = "可写", Width = 48 },
            new DataGridViewTextBoxColumn { DataPropertyName = nameof(PlcBindingRow.MaxElementCount), HeaderText = "最大数量", Width = 68 },
            new DataGridViewTextBoxColumn { DataPropertyName = nameof(PlcBindingRow.Description), HeaderText = "说明", Width = 110 },
            new DataGridViewTextBoxColumn
            {
                DataPropertyName = nameof(PlcBindingRow.AllowedFunctionCodesText),
                HeaderText = "Modbus功能码(逗号分隔)",
                AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill
            });
        StationTheme.StyleDataGridView(_plcBindingsGrid);
    }

    private void RefreshPlcList() => RefreshListCore(
        _plcProfiles, _plcList, _plcCountLabel, "项", ref _selectedPlcIndex, ref _loadingPlcForm,
        p => $"{(string.IsNullOrWhiteSpace(p.Name) ? p.Id : p.Name)} ({p.Id}) [{p.Protocol}]{(p.Enabled ? string.Empty : " [禁用]")}",
        LoadPlcForm);

    private void LoadPlcForm(int index)
    {
        _loadingPlcForm = true;
        try
        {
            var hasItem = index >= 0 && index < _plcProfiles.Count;
            SetControlsEnabled(
                hasItem,
                _plcIdTextBox, _plcNameTextBox, _plcEnabledCheckBox, _plcProtocolCombo, _plcHostTextBox,
                _plcPortInput, _s7CpuTypeCombo, _s7RackInput, _s7SlotInput, _modbusUnitIdInput,
                _plcByteOrderCombo, _plcHeartbeatAddressTextBox, _plcHeartbeatIntervalInput,
                _plcBindingsGrid, _testPlcButton);

            var profile = hasItem
                ? _plcProfiles[index]
                : new PlcExecutionResourceProfile
                {
                    Id = string.Empty, Name = string.Empty, Enabled = true, Protocol = ExecutionPlcProtocols.ModbusTcp,
                    Host = string.Empty, Port = 502, CpuType = "S71200", Rack = 0, Slot = 1, UnitId = 1,
                    ByteOrder = "Default", HeartbeatAddress = string.Empty, HeartbeatIntervalMs = 0, Bindings = []
                };
            if (hasItem) profile.Normalize();

            _plcIdTextBox.Text = profile.Id;
            _plcNameTextBox.Text = profile.Name;
            _plcEnabledCheckBox.Checked = profile.Enabled;
            StationTheme.SetSelectValue(_plcProtocolCombo, profile.Protocol);
            _plcHostTextBox.Text = profile.Host;
            SetNumericValue(_plcPortInput, profile.Port > 0 ? profile.Port : GetDefaultPlcPort(profile.Protocol));
            StationTheme.SetSelectValue(_s7CpuTypeCombo, profile.CpuType);
            SetNumericValue(_s7RackInput, profile.Rack);
            SetNumericValue(_s7SlotInput, profile.Slot);
            SetNumericValue(_modbusUnitIdInput, profile.UnitId);
            StationTheme.SetSelectValue(_plcByteOrderCombo, profile.ByteOrder);
            _plcHeartbeatAddressTextBox.Text = profile.HeartbeatAddress;
            SetNumericValue(_plcHeartbeatIntervalInput, profile.HeartbeatIntervalMs);

            _plcBindings = hasItem ? new BindingList<PlcBindingRow>(profile.Bindings.Select(PlcBindingRow.FromEntity).ToList()) : [];
            _plcBindingsGrid.DataSource = _plcBindings;
            if (hasItem) SyncPlcProtocolControls();
        }
        finally
        {
            _loadingPlcForm = false;
        }
    }

    private void CommitPlcForm(int index)
    {
        if (_loadingPlcForm || index < 0 || index >= _plcProfiles.Count) return;

        _plcBindingsGrid.EndEdit();
        var profile = _plcProfiles[index];
        profile.Id = TrimText(_plcIdTextBox);
        profile.Name = TrimText(_plcNameTextBox);
        profile.Enabled = _plcEnabledCheckBox.Checked;
        profile.Protocol = StationTheme.GetSelectText(_plcProtocolCombo).Trim();
        profile.Host = TrimText(_plcHostTextBox);
        profile.Port = (int)_plcPortInput.Value;
        profile.CpuType = StationTheme.GetSelectText(_s7CpuTypeCombo).Trim();
        profile.Rack = (int)_s7RackInput.Value;
        profile.Slot = (int)_s7SlotInput.Value;
        profile.UnitId = (int)_modbusUnitIdInput.Value;
        profile.ByteOrder = StationTheme.GetSelectText(_plcByteOrderCombo).Trim();
        profile.HeartbeatAddress = TrimText(_plcHeartbeatAddressTextBox);
        profile.HeartbeatIntervalMs = (int)_plcHeartbeatIntervalInput.Value;
        profile.Bindings = _plcBindings.Where(row => !string.IsNullOrWhiteSpace(row.Address)).Select(row => row.ToEntity()).ToList();
        profile.Normalize();
    }

    private void OnPlcProtocolChanged()
    {
        if (_loadingPlcForm) return;

        if ((int)_plcPortInput.Value is 102 or 502 or 5002 or 9600)
        {
            SetNumericValue(_plcPortInput, GetDefaultPlcPort(StationTheme.GetSelectText(_plcProtocolCombo)));
        }

        SyncPlcProtocolControls();
    }

    private void SyncPlcProtocolControls()
    {
        var hasItem = _selectedPlcIndex >= 0 && _selectedPlcIndex < _plcProfiles.Count;
        var protocol = StationTheme.GetSelectText(_plcProtocolCombo).Trim();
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
        _plcProfiles.Add(new PlcExecutionResourceProfile
        {
            Id = $"plc-{nextIndex}", Name = $"PLC {nextIndex}", Enabled = true,
            Protocol = ExecutionPlcProtocols.ModbusTcp, Host = "127.0.0.1", Port = 502,
            CpuType = "S71200", Rack = 0, Slot = 1, UnitId = 1, ByteOrder = "Default",
            Bindings =
            [
                new PlcExecutionResourceBinding
                {
                    Address = "0", DataType = "Word", CanRead = true, CanWrite = false,
                    MaxElementCount = 10, AllowedFunctionCodes = ["ReadHolding"]
                }
            ]
        });
        _selectedPlcIndex = _plcProfiles.Count - 1;
        RefreshPlcList();
    }

    private void AddPlcBindingRow()
    {
        if (_selectedPlcIndex < 0 || _selectedPlcIndex >= _plcProfiles.Count) return;

        var protocol = StationTheme.GetSelectText(_plcProtocolCombo).Trim();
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
            Address = defaultAddress, DataType = "Word", CanRead = true, CanWrite = false,
            MaxElementCount = isModbus ? 10 : 1, AllowedFunctionCodesText = isModbus ? "ReadHolding" : string.Empty
        });
    }

    private void DeleteSelectedPlcBindingRow()
    {
        if (_plcBindingsGrid.CurrentRow?.DataBoundItem is PlcBindingRow row) _plcBindings.Remove(row);
    }

    private async Task TestSelectedPlcProfileAsync()
    {
        CommitPlcForm(_selectedPlcIndex);
        if (_selectedPlcIndex < 0 || _selectedPlcIndex >= _plcProfiles.Count) return;
        var draftProfile = _plcProfiles[_selectedPlcIndex];
        SetCommStatus($"正在测试 PLC '{draftProfile.Id}' ({draftProfile.Host}:{draftProfile.Port})...", StationTheme.Info);
        var result = await _settingsService.TestPlcConnectionAsync(draftProfile, CancellationToken.None);
        var message = result.Message;
        if (!string.IsNullOrWhiteSpace(result.Warning) &&
            !message.Contains(result.Warning, StringComparison.Ordinal))
        {
            message = $"{message}（{result.Warning}）";
        }

        var statusColor = !result.Success
            ? StationTheme.Ng
            : (!result.VerifiedProtocol || !string.IsNullOrWhiteSpace(result.Warning))
                ? StationTheme.Warn
                : StationTheme.Ok;
        SetCommStatus(message, statusColor);
    }

    private async Task TestSelectedTcpProfileAsync()
    {
        CommitTcpForm(_selectedTcpIndex);
        if (_selectedTcpIndex < 0 || _selectedTcpIndex >= _tcpProfiles.Count) return;
        var draftProfile = _tcpProfiles[_selectedTcpIndex];
        SetCommStatus($"正在探测 TCP '{draftProfile.Id}'...", StationTheme.Info);
        var result = await _settingsService.TestTcpConnectionAsync(draftProfile, CancellationToken.None);
        SetCommStatus(result.Message, result.Success ? StationTheme.Ok : StationTheme.Ng);
    }

    private void ShowModbusPresetMenu()
    {
        if (_plcBindingsGrid.CurrentRow?.DataBoundItem is not PlcBindingRow row) return;
        var menu = new ContextMenuStrip();
        foreach (var (label, codes) in StationCommunicationSkeletonBuilder.ModbusFunctionCodePresets)
        {
            var captured = codes;
            menu.Items.Add(label, null, (_, _) => { row.AllowedFunctionCodesText = captured; _plcBindingsGrid.Refresh(); });
        }
        menu.Show(Cursor.Position);
    }

    private void GenerateSkeletonFromLoadedPackage()
    {
        var requirements = _settingsService.GetLoadedPackageRequirements();
        if (requirements == null) { SetCommStatus("当前尚未加载运行包，无法生成通讯骨架。", StationTheme.Ng); return; }
        CommitCameraForm(_selectedCameraIndex);
        CommitPlcForm(_selectedPlcIndex);
        CommitTcpForm(_selectedTcpIndex);
        CommitSerialForm(_selectedSerialIndex);
        var summary = StationCommunicationSkeletonBuilder.MergeMissingSkeleton(
            requirements, _cameraBindings, _plcProfiles, _tcpProfiles, _serialProfiles);
        RefreshCameraList();
        RefreshPlcList();
        RefreshTcpList();
        RefreshSerialList();
        var msg = summary.ToSummaryMessage();
        SetCameraStatus(msg, StationTheme.Ok);
        SetCommStatus(msg, StationTheme.Ok);
    }

    // ─── TCP Page & Handlers ───────────────────────────────────────

    private Control BuildTcpProfilesPage()
    {
        _tcpList.SelectedIndexChanged += (_, _) =>
            SelectListItem(_tcpList.SelectedIndex, _loadingTcpForm, ref _selectedTcpIndex, CommitTcpForm, LoadTcpForm);
        _tcpModeCombo.SelectedIndexChanged += (_, _) => SyncTcpControls();
        _tcpFrameModeCombo.SelectedIndexChanged += (_, _) => SyncTcpControls();

        var addBtn = StationTheme.CreateButton("新增 TCP", AntdUI.TTypeMini.Default, (_, _) => AddTcpProfile(), height: 30);
        var removeBtn = StationTheme.CreateButton(
            "删除", AntdUI.TTypeMini.Error, (_, _) => RemoveProfile(_tcpProfiles, ref _selectedTcpIndex, RefreshTcpList), height: 30, ghost: true);
        var leftCard = CreateListCard("TCP 通道列表", _tcpList, out _tcpCountLabel, addBtn, removeBtn);
        _testTcpButton = StationTheme.CreateButton("探测连接", AntdUI.TTypeMini.Default, async (_, _) => await TestSelectedTcpProfileAsync(), height: 30);

        var (formHost, form) = CreateScrollableFourColumnForm();
        AddSectionHeader(form, "基础配置", isFirst: true);
        AddFourColumnPair(form, "ProfileId", _tcpIdTextBox, "名称", _tcpNameTextBox);
        AddFourColumnPair(form, "通讯模式", _tcpModeCombo, "启用状态", _tcpEnabledCheckBox);

        AddSectionHeader(form, "网络端点");
        AddFourColumnPair(form, "远端主机", _tcpRemoteHostTextBox, "远端端口", _tcpRemotePortInput);
        AddFourColumnPair(form, "本地监听 IP", _tcpLocalHostTextBox, "本地监听端口", _tcpLocalPortInput);

        AddSectionHeader(form, "编码与分帧");
        AddFourColumnPair(form, "编码", _tcpEncodingCombo, "分帧模式", _tcpFrameModeCombo);
        AddFourColumnPair(form, "行结束符", _tcpLineEndingCombo, "固定字节数", _tcpFixedLengthInput);
        AddFourColumnPair(form, "自定义分隔符", _tcpDelimiterTextBox, "分隔符处理", _tcpStripDelimiterCheckBox);
        AddFourColumnPair(form, "超时 (ms)", _tcpTimeoutInput);

        AddSectionHeader(form, "连接行为与备注");
        AddFourColumnPair(form, "保活选项", _tcpKeepAliveCheckBox, "重连选项", _tcpReconnectCheckBox);
        AddFourColumnPair(form, "启动选项", _tcpConnectOnStartupCheckBox, "备注", _tcpDescriptionTextBox);

        return CreateMasterDetailLayout(256, leftCard, CreateEditorCard("TCP 通讯参数", formHost, _testTcpButton));
    }

    private void RefreshTcpList() => RefreshListCore(
        _tcpProfiles, _tcpList, _tcpCountLabel, "项", ref _selectedTcpIndex, ref _loadingTcpForm,
        p => $"{p.Name} ({p.Id}) [{p.Mode}]{(p.Enabled ? string.Empty : " [禁用]")}",
        LoadTcpForm);

    private void LoadTcpForm(int index)
    {
        _loadingTcpForm = true;
        try
        {
            var hasItem = index >= 0 && index < _tcpProfiles.Count;
            SetControlsEnabled(
                hasItem,
                _tcpIdTextBox, _tcpNameTextBox, _tcpEnabledCheckBox, _tcpModeCombo,
                _tcpRemoteHostTextBox, _tcpRemotePortInput, _tcpLocalHostTextBox, _tcpLocalPortInput,
                _tcpEncodingCombo, _tcpFrameModeCombo, _tcpLineEndingCombo, _tcpFixedLengthInput,
                _tcpDelimiterTextBox, _tcpStripDelimiterCheckBox,
                _tcpTimeoutInput, _tcpKeepAliveCheckBox, _tcpReconnectCheckBox,
                _tcpConnectOnStartupCheckBox, _tcpDescriptionTextBox);

            var profile = hasItem
                ? _tcpProfiles[index]
                : new TcpCommunicationProfile
                {
                    Id = string.Empty, Name = string.Empty, Enabled = true, Mode = TcpCommunicationProfile.ModeClient,
                    RemoteHost = "127.0.0.1", RemotePort = 9000, LocalHost = "127.0.0.1", LocalPort = 9001,
                    Encoding = TcpCommunicationProfile.EncodingUtf8, FrameMode = TcpCommunicationProfile.FrameModeRaw,
                    LineEnding = TcpCommunicationProfile.LineEndingNone, FixedLength = 0,
                    TimeoutMs = TcpCommunicationProfile.DefaultTimeoutMs, KeepAlive = true, Reconnect = true,
                    ConnectOnStartup = false, Description = string.Empty
                };
            if (hasItem) profile.Normalize();

            _tcpIdTextBox.Text = profile.Id;
            _tcpNameTextBox.Text = profile.Name;
            _tcpEnabledCheckBox.Checked = profile.Enabled;
            StationTheme.SetSelectValue(_tcpModeCombo, profile.Mode);
            _tcpRemoteHostTextBox.Text = profile.RemoteHost;
            SetNumericValue(_tcpRemotePortInput, profile.RemotePort);
            _tcpLocalHostTextBox.Text = profile.LocalHost;
            SetNumericValue(_tcpLocalPortInput, profile.LocalPort);
            StationTheme.SetSelectValue(_tcpEncodingCombo, profile.Encoding);
            StationTheme.SetSelectValue(_tcpFrameModeCombo, profile.FrameMode);
            StationTheme.SetSelectValue(_tcpLineEndingCombo, profile.LineEnding);
            SetNumericValue(_tcpFixedLengthInput, profile.FixedLength);
            _tcpDelimiterTextBox.Text = profile.Delimiter;
            _tcpStripDelimiterCheckBox.Checked = profile.StripDelimiter;
            SetNumericValue(_tcpTimeoutInput, profile.TimeoutMs);
            _tcpKeepAliveCheckBox.Checked = profile.KeepAlive;
            _tcpReconnectCheckBox.Checked = profile.Reconnect;
            _tcpConnectOnStartupCheckBox.Checked = profile.ConnectOnStartup;
            _tcpDescriptionTextBox.Text = profile.Description;
            if (hasItem) SyncTcpControls();
        }
        finally
        {
            _loadingTcpForm = false;
        }
    }

    private void CommitTcpForm(int index)
    {
        if (_loadingTcpForm || index < 0 || index >= _tcpProfiles.Count) return;

        var profile = _tcpProfiles[index];
        profile.Id = TrimText(_tcpIdTextBox);
        profile.Name = TrimText(_tcpNameTextBox);
        profile.Enabled = _tcpEnabledCheckBox.Checked;
        profile.Mode = TcpCommunicationProfile.NormalizeMode(StationTheme.GetSelectText(_tcpModeCombo));
        profile.RemoteHost = TrimText(_tcpRemoteHostTextBox);
        profile.RemotePort = (int)_tcpRemotePortInput.Value;
        profile.LocalHost = TrimText(_tcpLocalHostTextBox);
        profile.LocalPort = (int)_tcpLocalPortInput.Value;
        profile.Encoding = TcpCommunicationProfile.NormalizeEncoding(StationTheme.GetSelectText(_tcpEncodingCombo));
        profile.FrameMode = TcpCommunicationProfile.NormalizeFrameMode(StationTheme.GetSelectText(_tcpFrameModeCombo));
        profile.LineEnding = TcpCommunicationProfile.NormalizeLineEnding(StationTheme.GetSelectText(_tcpLineEndingCombo));
        profile.FixedLength = (int)_tcpFixedLengthInput.Value;
        profile.Delimiter = _tcpDelimiterTextBox.Text ?? string.Empty;
        profile.StripDelimiter = _tcpStripDelimiterCheckBox.Checked;
        profile.TimeoutMs = (int)_tcpTimeoutInput.Value;
        profile.KeepAlive = _tcpKeepAliveCheckBox.Checked;
        profile.Reconnect = _tcpReconnectCheckBox.Checked;
        profile.ConnectOnStartup = _tcpConnectOnStartupCheckBox.Checked;
        profile.Description = TrimText(_tcpDescriptionTextBox);
        profile.Normalize();
    }

    private void SyncTcpControls()
    {
        if (_selectedTcpIndex < 0 || _selectedTcpIndex >= _tcpProfiles.Count) return;

        var isServer = string.Equals(StationTheme.GetSelectText(_tcpModeCombo), TcpCommunicationProfile.ModeServer, StringComparison.OrdinalIgnoreCase);
        _tcpRemoteHostTextBox.Enabled = !isServer;
        _tcpRemotePortInput.Enabled = !isServer;
        _tcpReconnectCheckBox.Enabled = !isServer;
        _tcpLocalHostTextBox.Enabled = isServer;
        _tcpLocalPortInput.Enabled = isServer;

        var frameMode = StationTheme.GetSelectText(_tcpFrameModeCombo);
        var isLine = string.Equals(frameMode, TcpCommunicationProfile.FrameModeLine, StringComparison.OrdinalIgnoreCase);
        _tcpLineEndingCombo.Enabled = isLine;
        _tcpFixedLengthInput.Enabled = string.Equals(frameMode, TcpCommunicationProfile.FrameModeFixedLength, StringComparison.OrdinalIgnoreCase);
        var isDelimiter = string.Equals(frameMode, TcpCommunicationProfile.FrameModeDelimiter, StringComparison.OrdinalIgnoreCase);
        _tcpDelimiterTextBox.Enabled = isDelimiter;
        _tcpStripDelimiterCheckBox.Enabled = isLine || isDelimiter;
    }

    private void AddTcpProfile()
    {
        CommitTcpForm(_selectedTcpIndex);
        var nextIndex = _tcpProfiles.Count + 1;
        _tcpProfiles.Add(new TcpCommunicationProfile
        {
            Id = $"tcp-{nextIndex}", Name = $"TCP Profile {nextIndex}", Enabled = true,
            Mode = TcpCommunicationProfile.ModeClient, RemoteHost = "127.0.0.1", RemotePort = 9000,
            LocalHost = "127.0.0.1", LocalPort = 9001, Encoding = TcpCommunicationProfile.EncodingUtf8,
            FrameMode = TcpCommunicationProfile.FrameModeRaw, LineEnding = TcpCommunicationProfile.LineEndingNone,
            TimeoutMs = TcpCommunicationProfile.DefaultTimeoutMs, KeepAlive = true, Reconnect = true
        });
        _selectedTcpIndex = _tcpProfiles.Count - 1;
        RefreshTcpList();
    }

    // ─── Serial Page & Handlers ────────────────────────────────────

    private Control BuildSerialProfilesPage()
    {
        _serialList.SelectedIndexChanged += (_, _) =>
            SelectListItem(_serialList.SelectedIndex, _loadingSerialForm, ref _selectedSerialIndex, CommitSerialForm, LoadSerialForm);

        var addBtn = StationTheme.CreateButton("新增串口", AntdUI.TTypeMini.Default, (_, _) => AddSerialProfile(), height: 30);
        var removeBtn = StationTheme.CreateButton(
            "删除", AntdUI.TTypeMini.Error, (_, _) => RemoveProfile(_serialProfiles, ref _selectedSerialIndex, RefreshSerialList), height: 30, ghost: true);
        var leftCard = CreateListCard("串口列表", _serialList, out _serialCountLabel, addBtn, removeBtn);

        var (formHost, form) = CreateScrollableFourColumnForm();
        AddSectionHeader(form, "基础配置", isFirst: true);
        AddFourColumnPair(form, "ProfileId", _serialProfileIdTextBox, "名称", _serialProfileNameTextBox);
        AddFourColumnPair(form, "启用状态", _serialProfileEnabledCheckBox);

        AddSectionHeader(form, "串口参数");
        AddFourColumnPair(form, "串口号", _serialPortNameTextBox, "波特率", _serialBaudRateInput);
        AddFourColumnPair(form, "数据位", _serialDataBitsInput, "停止位", _serialStopBitsCombo);
        AddFourColumnPair(form, "校验位", _serialParityCombo);

        return CreateMasterDetailLayout(256, leftCard, CreateEditorCard("串口通讯参数", formHost));
    }

    private void RefreshSerialList() => RefreshListCore(
        _serialProfiles, _serialList, _serialCountLabel, "项", ref _selectedSerialIndex, ref _loadingSerialForm,
        p => $"{(string.IsNullOrWhiteSpace(p.Name) ? p.Id : p.Name)} ({p.Id}) [{p.PortName}]{(p.Enabled ? string.Empty : " [禁用]")}",
        LoadSerialForm);

    private void LoadSerialForm(int index)
    {
        _loadingSerialForm = true;
        try
        {
            var hasItem = index >= 0 && index < _serialProfiles.Count;
            SetControlsEnabled(
                hasItem,
                _serialProfileIdTextBox, _serialProfileNameTextBox, _serialProfileEnabledCheckBox,
                _serialPortNameTextBox, _serialBaudRateInput, _serialDataBitsInput,
                _serialStopBitsCombo, _serialParityCombo);

            var profile = hasItem
                ? _serialProfiles[index]
                : new SerialExecutionResourceProfile
                {
                    Id = string.Empty, Name = string.Empty, Enabled = true, PortName = "COM1",
                    BaudRate = 9600, DataBits = 8, StopBits = "One", Parity = "None"
                };
            if (hasItem) profile.Normalize();

            _serialProfileIdTextBox.Text = profile.Id;
            _serialProfileNameTextBox.Text = profile.Name;
            _serialProfileEnabledCheckBox.Checked = profile.Enabled;
            _serialPortNameTextBox.Text = profile.PortName;
            SetNumericValue(_serialBaudRateInput, profile.BaudRate);
            SetNumericValue(_serialDataBitsInput, profile.DataBits);
            StationTheme.SetSelectValue(_serialStopBitsCombo, profile.StopBits);
            StationTheme.SetSelectValue(_serialParityCombo, profile.Parity);
        }
        finally
        {
            _loadingSerialForm = false;
        }
    }

    private void CommitSerialForm(int index)
    {
        if (_loadingSerialForm || index < 0 || index >= _serialProfiles.Count) return;

        var profile = _serialProfiles[index];
        profile.Id = TrimText(_serialProfileIdTextBox);
        profile.Name = TrimText(_serialProfileNameTextBox);
        profile.Enabled = _serialProfileEnabledCheckBox.Checked;
        profile.PortName = TrimText(_serialPortNameTextBox);
        profile.BaudRate = (int)_serialBaudRateInput.Value;
        profile.DataBits = (int)_serialDataBitsInput.Value;
        profile.StopBits = StationTheme.GetSelectText(_serialStopBitsCombo).Trim();
        profile.Parity = StationTheme.GetSelectText(_serialParityCombo).Trim();
        profile.Normalize();
    }

    private void AddSerialProfile()
    {
        CommitSerialForm(_selectedSerialIndex);
        var nextIndex = _serialProfiles.Count + 1;
        _serialProfiles.Add(new SerialExecutionResourceProfile
        {
            Id = $"serial-{nextIndex}", Name = $"串口 {nextIndex}", Enabled = true,
            PortName = "COM1", BaudRate = 9600, DataBits = 8, StopBits = "One", Parity = "None"
        });
        _selectedSerialIndex = _serialProfiles.Count - 1;
        RefreshSerialList();
    }

    // ─── Shared Communication Save & Helpers ───────────────────────

    private async Task SaveCommunicationProfilesAsync()
    {
        CommitPlcForm(_selectedPlcIndex);
        CommitTcpForm(_selectedTcpIndex);
        CommitSerialForm(_selectedSerialIndex);
        try
        {
            var snapshot = await _settingsService.SaveCommunicationProfilesAsync(
                _plcProfiles, _tcpProfiles, _serialProfiles, _revision);
            ReplaceItems(_plcProfiles, snapshot.PlcProfiles);
            ReplaceItems(_tcpProfiles, snapshot.TcpProfiles);
            ReplaceItems(_serialProfiles, snapshot.SerialProfiles);
            _revision = snapshot.Revision;

            RefreshPlcList();
            RefreshTcpList();
            RefreshSerialList();
            SetCommStatus($"设备通讯配置已保存并同步运行态 (rev #{_revision})。", StationTheme.Ok);
        }
        catch (Exception ex)
        {
            SetCommStatus($"保存失败：{ex.Message}", StationTheme.Ng);
        }
    }

    private static int GetDefaultPlcPort(string? protocol) =>
        (protocol ?? string.Empty).Trim().ToUpperInvariant() switch
        {
            ExecutionPlcProtocols.SiemensS7 => 102,
            ExecutionPlcProtocols.MitsubishiMc => 5002,
            ExecutionPlcProtocols.OmronFins => 9600,
            _ => 502
        };
}
