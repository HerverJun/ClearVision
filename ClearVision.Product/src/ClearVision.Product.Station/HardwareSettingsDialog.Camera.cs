using ClearVision.Product.Core.Cameras;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Station.UI;

namespace ClearVision.Product.Station;

public sealed partial class HardwareSettingsDialog
{
    private static readonly string[] CameraPixelFormats =
        ["Mono8", "BGR8", "RGB8", "BayerRG8", "BayerGB8", "BayerGR8", "BayerBG8", "Auto"];
    private static readonly string[] CameraTriggerModes = ["Software", "External", "Continuous"];
    private static readonly string[] CameraHardwareTriggerSources = ["Line0", "Line1", "Line2", "Line3"];
    private static readonly string[] CameraSoftwareTriggerSources = ["Manual", "EnterPhotoelectric", "SerialPhotoelectric"];

    private readonly ListBox _cameraList = new();
    private Label _cameraCountLabel = null!;
    private AntdUI.Button _setActiveCameraButton = null!;
    private AntdUI.Button _testCameraButton = null!;
    private readonly AntdUI.Input _cameraIdTextBox = StationTheme.CreateInput("例如 cam-01");
    private readonly AntdUI.Input _cameraNameTextBox = StationTheme.CreateInput("例如 上料工位相机");
    private readonly AntdUI.Input _cameraSerialTextBox = StationTheme.CreateInput("设备序列号");
    private readonly AntdUI.Input _cameraManufacturerTextBox = StationTheme.CreateInput("例如 Huaray");
    private readonly AntdUI.InputNumber _cameraExposureInput = StationTheme.CreateNumberInput(10, 1_000_000, 5000, 1);
    private readonly AntdUI.InputNumber _cameraGainInput = StationTheme.CreateNumberInput(0, 24, 1, 2, 0.1m);
    private readonly AntdUI.Select _cameraPixelFormatCombo = StationTheme.CreateSelect(CameraPixelFormats);
    private readonly AntdUI.Select _cameraTriggerModeCombo = StationTheme.CreateSelect(CameraTriggerModes);
    private readonly AntdUI.Select _cameraHardwareTriggerSourceCombo = StationTheme.CreateSelect(CameraHardwareTriggerSources);
    private readonly AntdUI.Select _cameraSoftwareTriggerSourceCombo = StationTheme.CreateSelect(CameraSoftwareTriggerSources);
    private readonly AntdUI.InputNumber _cameraTargetFrameRateInput = StationTheme.CreateNumberInput(
        CameraTriggerModeExtensions.MinTargetFrameRateFps,
        CameraTriggerModeExtensions.MaxTargetFrameRateFps,
        CameraTriggerModeExtensions.DefaultTargetFrameRateFps, 0);
    private readonly AntdUI.InputNumber _enterDebounceInput = StationTheme.CreateNumberInput(
        CameraSoftwareTriggerSourceExtensions.MinEnterPhotoelectricDebounceMs,
        CameraSoftwareTriggerSourceExtensions.MaxEnterPhotoelectricDebounceMs,
        CameraSoftwareTriggerSourceExtensions.DefaultEnterPhotoelectricDebounceMs, 0);
    private readonly AntdUI.InputNumber _enterTimeoutInput = StationTheme.CreateNumberInput(
        CameraSoftwareTriggerSourceExtensions.MinEnterPhotoelectricTimeoutMs,
        CameraSoftwareTriggerSourceExtensions.MaxEnterPhotoelectricTimeoutMs,
        CameraSoftwareTriggerSourceExtensions.DefaultEnterPhotoelectricTimeoutMs, 0);
    private readonly AntdUI.Input _enterDeviceTextBox = StationTheme.CreateInput("可选：限定输入设备 ID");
    private readonly AntdUI.Checkbox _ignoreEnterBusyCheckBox = StationTheme.CreateCheckbox("忙碌时忽略回车光电触发", true);
    private readonly AntdUI.Input _serialTriggerPortTextBox = StationTheme.CreateInput("例如 COM3");
    private readonly AntdUI.InputNumber _serialTriggerBaudInput = StationTheme.CreateNumberInput(
        1, 1_000_000, CameraSoftwareTriggerSourceExtensions.DefaultSerialPhotoelectricBaudRate, 0);
    private readonly AntdUI.InputNumber _serialTriggerDebounceInput = StationTheme.CreateNumberInput(
        CameraSoftwareTriggerSourceExtensions.MinEnterPhotoelectricDebounceMs,
        CameraSoftwareTriggerSourceExtensions.MaxEnterPhotoelectricDebounceMs,
        CameraSoftwareTriggerSourceExtensions.DefaultEnterPhotoelectricDebounceMs, 0);
    private readonly AntdUI.InputNumber _serialTriggerTimeoutInput = StationTheme.CreateNumberInput(
        CameraSoftwareTriggerSourceExtensions.MinEnterPhotoelectricTimeoutMs,
        CameraSoftwareTriggerSourceExtensions.MaxEnterPhotoelectricTimeoutMs,
        CameraSoftwareTriggerSourceExtensions.DefaultEnterPhotoelectricTimeoutMs, 0);
    private readonly AntdUI.Checkbox _ignoreSerialBusyCheckBox = StationTheme.CreateCheckbox("忙碌时忽略串口光电触发", true);
    private readonly AntdUI.Checkbox _cameraEnabledCheckBox = StationTheme.CreateCheckbox("启用该相机", true);

    private Control BuildCameraPage()
    {
        _cameraList.SelectedIndexChanged += (_, _) =>
            SelectListItem(_cameraList.SelectedIndex, _loadingCameraForm, ref _selectedCameraIndex, CommitCameraForm, LoadCameraForm);
        _cameraTriggerModeCombo.SelectedIndexChanged += (_, _) => SyncCameraTriggerControls();
        _cameraSoftwareTriggerSourceCombo.SelectedIndexChanged += (_, _) => SyncCameraTriggerControls();

        var discoverBtn = StationTheme.CreateButton("搜索并添加", AntdUI.TTypeMini.Default, async (_, _) => await DiscoverAndAddCamerasAsync(), height: 30);
        var addBtn = StationTheme.CreateButton("新增", AntdUI.TTypeMini.Default, (_, _) => AddCamera(), height: 30);
        var removeBtn = StationTheme.CreateButton("删除", AntdUI.TTypeMini.Error, (_, _) => RemoveSelectedCamera(), height: 30, ghost: true);
        var leftCard = CreateListCard("相机列表", _cameraList, out _cameraCountLabel, discoverBtn, addBtn, removeBtn);

        _setActiveCameraButton = StationTheme.CreateButton("设为活动相机", AntdUI.TTypeMini.Default, (_, _) => SetSelectedCameraActive(), height: 30);
        _testCameraButton = StationTheme.CreateButton("测试连接", AntdUI.TTypeMini.Default, async (_, _) => await TestSelectedCameraAsync(), height: 30);

        var (formHost, form) = CreateScrollableFourColumnForm();

        AddSectionHeader(form, "基础与身份信息", isFirst: true);
        AddFourColumnPair(form, "绑定 ID", _cameraIdTextBox, "显示名称", _cameraNameTextBox);
        AddFourColumnPair(form, "序列号", _cameraSerialTextBox, "厂商", _cameraManufacturerTextBox);
        AddFourColumnPair(form, "启用状态", _cameraEnabledCheckBox);

        AddSectionHeader(form, "成像与触发参数");
        AddFourColumnPair(form, "曝光 (us)", _cameraExposureInput, "增益 (dB)", _cameraGainInput);
        AddFourColumnPair(form, "像素格式", _cameraPixelFormatCombo, "触发模式", _cameraTriggerModeCombo);
        AddFourColumnPair(form, "外触发输入线", _cameraHardwareTriggerSourceCombo, "采集帧率 (fps)", _cameraTargetFrameRateInput);
        AddFourColumnPair(form, "软件触发来源", _cameraSoftwareTriggerSourceCombo);

        AddSectionHeader(form, "回车光电触发");
        AddFourColumnPair(form, "回车防抖 (ms)", _enterDebounceInput, "回车超时 (ms)", _enterTimeoutInput);
        AddFourColumnPair(form, "回车设备过滤", _enterDeviceTextBox, "回车防重复", _ignoreEnterBusyCheckBox);

        AddSectionHeader(form, "串口光电触发");
        AddFourColumnPair(form, "串口号", _serialTriggerPortTextBox, "串口波特率", _serialTriggerBaudInput);
        AddFourColumnPair(form, "串口防抖 (ms)", _serialTriggerDebounceInput, "串口超时 (ms)", _serialTriggerTimeoutInput);
        AddFourColumnPair(form, "串口防重复", _ignoreSerialBusyCheckBox);

        var rightCard = CreateEditorCard("相机参数配置", formHost, _setActiveCameraButton, _testCameraButton);
        return CreateMasterDetailLayout(276, leftCard, rightCard);
    }

    private void RefreshCameraList()
    {
        RefreshListCore(
            _cameraBindings, _cameraList, _cameraCountLabel, "台",
            ref _selectedCameraIndex, ref _loadingCameraForm,
            binding =>
            {
                var activeSuffix = binding.Id.Equals(_activeCameraId, StringComparison.OrdinalIgnoreCase) ? "  [活动]" : string.Empty;
                return $"{binding.DisplayName} ({binding.Id}){activeSuffix}";
            },
            LoadCameraForm);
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
                SetNumericValue(_cameraExposureInput, 5000);
                SetNumericValue(_cameraGainInput, 1);
                StationTheme.SetSelectValue(_cameraPixelFormatCombo, "Mono8");
                StationTheme.SetSelectValue(_cameraTriggerModeCombo, "Software");
                StationTheme.SetSelectValue(_cameraHardwareTriggerSourceCombo, "Line0");
                StationTheme.SetSelectValue(_cameraSoftwareTriggerSourceCombo, "Manual");
                SetNumericValue(_cameraTargetFrameRateInput, CameraTriggerModeExtensions.DefaultTargetFrameRateFps);
                SetNumericValue(_enterDebounceInput, CameraSoftwareTriggerSourceExtensions.DefaultEnterPhotoelectricDebounceMs);
                SetNumericValue(_enterTimeoutInput, CameraSoftwareTriggerSourceExtensions.DefaultEnterPhotoelectricTimeoutMs);
                _enterDeviceTextBox.Text = string.Empty;
                _ignoreEnterBusyCheckBox.Checked = true;
                _serialTriggerPortTextBox.Text = string.Empty;
                SetNumericValue(_serialTriggerBaudInput, CameraSoftwareTriggerSourceExtensions.DefaultSerialPhotoelectricBaudRate);
                SetNumericValue(_serialTriggerDebounceInput, CameraSoftwareTriggerSourceExtensions.DefaultEnterPhotoelectricDebounceMs);
                SetNumericValue(_serialTriggerTimeoutInput, CameraSoftwareTriggerSourceExtensions.DefaultEnterPhotoelectricTimeoutMs);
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
            StationTheme.SetSelectValue(_cameraPixelFormatCombo, binding.PixelFormat);
            StationTheme.SetSelectValue(_cameraTriggerModeCombo, CameraTriggerModeExtensions.Normalize(binding.TriggerMode).ToConfigValue());
            StationTheme.SetSelectValue(_cameraHardwareTriggerSourceCombo, CameraHardwareTriggerSourceExtensions.Normalize(binding.HardwareTriggerSource));
            StationTheme.SetSelectValue(_cameraSoftwareTriggerSourceCombo, CameraSoftwareTriggerSourceExtensions.Normalize(binding.SoftwareTriggerSource).ToConfigValue());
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
        var cameraIdText = TrimText(_cameraIdTextBox);
        binding.Id = string.IsNullOrWhiteSpace(cameraIdText) ? binding.Id : cameraIdText;
        binding.DisplayName = TrimText(_cameraNameTextBox);
        binding.SerialNumber = TrimText(_cameraSerialTextBox);
        binding.Manufacturer = TrimText(_cameraManufacturerTextBox);
        binding.ExposureTimeUs = (double)_cameraExposureInput.Value;
        binding.GainDb = (double)_cameraGainInput.Value;
        binding.PixelFormat = StationTheme.GetSelectText(_cameraPixelFormatCombo);
        binding.TriggerMode = CameraTriggerModeExtensions.Normalize(StationTheme.GetSelectText(_cameraTriggerModeCombo)).ToConfigValue();
        binding.HardwareTriggerSource = CameraHardwareTriggerSourceExtensions.Normalize(StationTheme.GetSelectText(_cameraHardwareTriggerSourceCombo));
        binding.SoftwareTriggerSource = CameraSoftwareTriggerSourceExtensions.Normalize(StationTheme.GetSelectText(_cameraSoftwareTriggerSourceCombo)).ToConfigValue();
        binding.TargetFrameRateFps = (int)_cameraTargetFrameRateInput.Value;
        binding.EnterPhotoelectricDebounceMs = (int)_enterDebounceInput.Value;
        binding.EnterPhotoelectricTimeoutMs = (int)_enterTimeoutInput.Value;
        binding.EnterPhotoelectricDeviceId = TrimText(_enterDeviceTextBox);
        binding.IgnoreEnterTriggerWhileBusy = _ignoreEnterBusyCheckBox.Checked;
        binding.SerialPhotoelectricPortName = TrimText(_serialTriggerPortTextBox);
        binding.SerialPhotoelectricBaudRate = (int)_serialTriggerBaudInput.Value;
        binding.SerialPhotoelectricDebounceMs = (int)_serialTriggerDebounceInput.Value;
        binding.SerialPhotoelectricTimeoutMs = (int)_serialTriggerTimeoutInput.Value;
        binding.IgnoreSerialPhotoelectricTriggerWhileBusy = _ignoreSerialBusyCheckBox.Checked;
        binding.IsEnabled = _cameraEnabledCheckBox.Checked;
        binding.Normalize();
    }

    private void SetCameraEditorEnabled(bool enabled)
    {
        SetControlsEnabled(
            enabled,
            _cameraIdTextBox, _cameraNameTextBox, _cameraSerialTextBox, _cameraManufacturerTextBox,
            _cameraExposureInput, _cameraGainInput, _cameraPixelFormatCombo, _cameraTriggerModeCombo,
            _cameraHardwareTriggerSourceCombo, _cameraSoftwareTriggerSourceCombo, _cameraTargetFrameRateInput,
            _enterDebounceInput, _enterTimeoutInput, _enterDeviceTextBox, _ignoreEnterBusyCheckBox,
            _serialTriggerPortTextBox, _serialTriggerBaudInput, _serialTriggerDebounceInput,
            _serialTriggerTimeoutInput, _ignoreSerialBusyCheckBox, _cameraEnabledCheckBox,
            _setActiveCameraButton, _testCameraButton);

        SyncCameraTriggerControls();
    }

    private void SyncCameraTriggerControls()
    {
        var hasCamera = _selectedCameraIndex >= 0 && _selectedCameraIndex < _cameraBindings.Count;
        if (!hasCamera)
        {
            SetControlsEnabled(
                false,
                _cameraHardwareTriggerSourceCombo, _cameraSoftwareTriggerSourceCombo, _cameraTargetFrameRateInput,
                _enterDebounceInput, _enterTimeoutInput, _enterDeviceTextBox, _ignoreEnterBusyCheckBox,
                _serialTriggerPortTextBox, _serialTriggerBaudInput, _serialTriggerDebounceInput,
                _serialTriggerTimeoutInput, _ignoreSerialBusyCheckBox);
            return;
        }

        var triggerMode = CameraTriggerModeExtensions.Normalize(StationTheme.GetSelectText(_cameraTriggerModeCombo));
        var softwareSource = CameraSoftwareTriggerSourceExtensions.Normalize(StationTheme.GetSelectText(_cameraSoftwareTriggerSourceCombo));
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
        SetCameraStatus(
            added > 0 ? $"已添加 {added} 台在线相机。" : "未发现新的在线相机。",
            added > 0 ? StationTheme.Ok : StationTheme.TextSecondary);
    }

    private void AddCamera()
    {
        CommitCameraForm(_selectedCameraIndex);
        var binding = new CameraBindingConfig { Id = $"cam-{Guid.NewGuid():N}"[..12], DisplayName = "Camera", IsEnabled = true };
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

        SetCameraStatus("正在测试相机连接...", StationTheme.Info);
        var result = await _settingsService.TestCameraAsync(_cameraBindings[_selectedCameraIndex]);
        SetCameraStatus(result.Message, result.Success ? StationTheme.Ok : StationTheme.Ng);
    }

    private async Task SaveCameraSettingsAsync()
    {
        CommitCameraForm(_selectedCameraIndex);
        try
        {
            var snapshot = await _settingsService.SaveCameraBindingsAsync(_cameraBindings, _activeCameraId, _revision);
            ReplaceItems(_cameraBindings, snapshot.Cameras);
            _activeCameraId = snapshot.ActiveCameraId;
            _revision = snapshot.Revision;
            SetCameraStatus("相机配置已保存并应用到当前 Station。", StationTheme.Ok);
            RefreshCameraList();
        }
        catch (Exception ex)
        {
            SetCameraStatus($"保存失败：{ex.Message}", StationTheme.Ng);
        }
    }

    private static string BuildCameraBindingId(CameraInfo device)
    {
        var seed = string.IsNullOrWhiteSpace(device.CameraId) ? Guid.NewGuid().ToString("N") : device.CameraId;
        var safe = new string(seed.Where(char.IsLetterOrDigit).Take(8).ToArray());
        return string.IsNullOrWhiteSpace(safe) ? $"cam-{Guid.NewGuid():N}"[..12] : $"cam-{safe}";
    }
}
