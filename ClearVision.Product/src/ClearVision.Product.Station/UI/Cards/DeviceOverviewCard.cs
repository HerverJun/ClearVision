using ClearVision.Product.Runtime.Abstractions;

namespace ClearVision.Product.Station.UI.Cards;

/// <summary>
/// Consolidated left-top overview card showing runtime status, on-demand camera/PLC rows,
/// and loaded package + asset summary. Unused hardware rows collapse automatically.
/// </summary>
internal sealed class DeviceOverviewCard : UserControl
{
    private readonly StationCardPanel _shell;
    private readonly AntdUI.Tag _stateTag;
    private readonly Label _stateDetailLabel;

    private readonly TableLayoutPanel _cameraRow;
    private readonly AntdUI.Badge _cameraBadge;
    private readonly Label _cameraDetailLabel;

    private readonly TableLayoutPanel _plcRow;
    private readonly AntdUI.Badge _plcBadge;
    private readonly Label _plcDetailLabel;

    private readonly TableLayoutPanel _preflightRow;
    private readonly AntdUI.Badge _preflightBadge;
    private readonly Label _preflightDetailLabel;

    private readonly Panel _packageDivider;
    private readonly Label _packageNameLabel;
    private readonly Label _packageDetailLabel;
    private readonly FlowLayoutPanel _assetTagsPanel;

    public DeviceOverviewCard()
    {
        Dock = DockStyle.Top;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        BackColor = Color.Transparent;
        Margin = new Padding(0, 0, 0, 10);

        _shell = StationTheme.CreateCard(new Padding(14, 12, 14, 12), autoHeight: true);
        _shell.Dock = DockStyle.Top;

        var stack = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            ColumnCount = 1,
            RowCount = 7,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = Color.Transparent,
            Margin = new Padding(0),
            Padding = new Padding(0)
        };
        stack.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (var i = 0; i < 7; i += 1)
        {
            stack.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        }

        // Header row: title + status tag
        var header = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            ColumnCount = 2,
            RowCount = 1,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = Color.Transparent,
            Margin = new Padding(0, 0, 0, 4)
        };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        header.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var title = StationTheme.CreateSectionTitle("设备与运行总览");
        title.AutoSize = false;
        title.Dock = DockStyle.Fill;
        title.Height = Math.Max(22, (int)Math.Ceiling(StationTheme.CardTitleFont.Height * 1.25f));
        title.TextAlign = ContentAlignment.MiddleLeft;
        title.AutoEllipsis = true;
        _stateTag = StationTheme.CreateTag("空闲", AntdUI.TTypeMini.Default);
        _stateTag.Anchor = AnchorStyles.Right;
        header.Controls.Add(title, 0, 0);
        header.Controls.Add(_stateTag, 1, 0);

        _stateDetailLabel = StationTheme.CreateMutedLabel("等待加载运行包");
        _stateDetailLabel.Dock = DockStyle.Top;
        _stateDetailLabel.MaximumSize = new Size(320, 0);
        _stateDetailLabel.Margin = new Padding(0, 0, 0, 8);

        (_cameraRow, _cameraBadge, _cameraDetailLabel) = CreateStatusRow("现场相机");
        (_plcRow, _plcBadge, _plcDetailLabel) = CreateStatusRow("PLC 通讯");
        (_preflightRow, _preflightBadge, _preflightDetailLabel) = CreateStatusRow("设备预检");
        _preflightRow.Visible = false;

        _packageDivider = new Panel
        {
            Dock = DockStyle.Top,
            Height = 1,
            BackColor = StationTheme.Border,
            Margin = new Padding(0, 6, 0, 8)
        };

        var packageBlock = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            ColumnCount = 1,
            RowCount = 3,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = Color.Transparent,
            Margin = new Padding(0)
        };
        packageBlock.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        packageBlock.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        packageBlock.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        packageBlock.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        _packageNameLabel = new Label
        {
            Text = "未加载运行包",
            Font = StationTheme.BodyBoldFont,
            ForeColor = StationTheme.TextPrimary,
            AutoSize = true,
            MaximumSize = new Size(320, 0),
            BackColor = Color.Transparent,
            Margin = new Padding(0, 0, 0, 3)
        };

        _packageDetailLabel = new Label
        {
            Text = "加载本地包或从 Studio 下发后自动启用对应功能模块。",
            Font = StationTheme.CaptionFont,
            ForeColor = StationTheme.TextSecondary,
            AutoSize = true,
            MaximumSize = new Size(320, 0),
            BackColor = Color.Transparent,
            Margin = new Padding(0)
        };

        _assetTagsPanel = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = true,
            BackColor = Color.Transparent,
            Margin = new Padding(0, 6, 0, 0),
            Visible = false
        };

        packageBlock.Controls.Add(_packageNameLabel, 0, 0);
        packageBlock.Controls.Add(_packageDetailLabel, 0, 1);
        packageBlock.Controls.Add(_assetTagsPanel, 0, 2);

        stack.Controls.Add(header, 0, 0);
        stack.Controls.Add(_stateDetailLabel, 0, 1);
        stack.Controls.Add(_cameraRow, 0, 2);
        stack.Controls.Add(_plcRow, 0, 3);
        stack.Controls.Add(_preflightRow, 0, 4);
        stack.Controls.Add(_packageDivider, 0, 5);
        stack.Controls.Add(packageBlock, 0, 6);

        _shell.Controls.Add(stack);
        Controls.Add(_shell);
        SizeChanged += (_, _) => SyncWrapWidths();
    }

    private void SyncWrapWidths()
    {
        var contentWidth = Math.Max(200, ClientSize.Width - _shell.Padding.Horizontal - 8);
        var rowDetailWidth = Math.Max(180, contentWidth - 16);
        _stateDetailLabel.MaximumSize = new Size(contentWidth, 0);
        _packageNameLabel.MaximumSize = new Size(contentWidth, 0);
        _packageDetailLabel.MaximumSize = new Size(contentWidth, 0);
        _cameraDetailLabel.MaximumSize = new Size(rowDetailWidth, 0);
        _plcDetailLabel.MaximumSize = new Size(rowDetailWidth, 0);
        _preflightDetailLabel.MaximumSize = new Size(rowDetailWidth, 0);
        _shell.SyncAutoHeight();
    }

    public void ApplyCapabilities(StationUiCapabilityPlan plan)
    {
        SuspendLayout();
        try
        {
            _cameraRow.Visible = plan.ShowCameraStatus;
            _plcRow.Visible = plan.ShowPlcStatus;
            if (!plan.HasPackage)
            {
                _preflightRow.Visible = false;
            }

            _assetTagsPanel.Controls.Clear();
            if (plan.HasPackage)
            {
                AddCapabilityTag(plan.InputMode switch
                {
                    StationInputMode.Camera => "相机输入",
                    StationInputMode.File => "图片文件",
                    _ => "无采图"
                }, plan.InputMode == StationInputMode.Camera ? AntdUI.TTypeMini.Success : AntdUI.TTypeMini.Info);

                if (plan.PlcProtocols.Count > 0)
                {
                    AddCapabilityTag("PLC " + string.Join("/", plan.PlcProtocols), AntdUI.TTypeMini.Warn);
                }

                if (plan.HasDeepLearningOperators)
                {
                    AddCapabilityTag("AI 推理", AntdUI.TTypeMini.Primary);
                }

                if (plan.CalibrationAssetCount > 0)
                {
                    AddCapabilityTag($"标定×{plan.CalibrationAssetCount}", AntdUI.TTypeMini.Default);
                }

                if (plan.SpatialAssetCount > 0)
                {
                    AddCapabilityTag($"空间资产×{plan.SpatialAssetCount}", AntdUI.TTypeMini.Default);
                }
            }

            _assetTagsPanel.Visible = _assetTagsPanel.Controls.Count > 0;
        }
        finally
        {
            ResumeLayout(true);
            _shell.SyncAutoHeight();
        }
    }

    public void UpdateRuntimeState(RuntimeHostState state, string detailText)
    {
        var (text, tagType) = state switch
        {
            RuntimeHostState.Running => ("运行中", AntdUI.TTypeMini.Success),
            RuntimeHostState.Stopping => ("停止中", AntdUI.TTypeMini.Warn),
            RuntimeHostState.Faulted => ("故障", AntdUI.TTypeMini.Error),
            RuntimeHostState.Loaded => ("就绪", AntdUI.TTypeMini.Info),
            _ => ("空闲", AntdUI.TTypeMini.Default)
        };

        StationTheme.SetTagIfChanged(_stateTag, text, tagType);
        StationTheme.SetLabelIfChanged(_stateDetailLabel, detailText);
    }

    public void UpdateCameraStatus(string statusText, AntdUI.TState state, string detailText)
    {
        if (!_cameraRow.Visible)
        {
            return;
        }

        StationTheme.SetBadgeIfChanged(_cameraBadge, statusText, state);
        StationTheme.SetLabelIfChanged(_cameraDetailLabel, detailText);
    }

    public void UpdatePlcStatus(string statusText, AntdUI.TState state, string detailText)
    {
        if (!_plcRow.Visible)
        {
            return;
        }

        StationTheme.SetBadgeIfChanged(_plcBadge, statusText, state);
        StationTheme.SetLabelIfChanged(_plcDetailLabel, detailText);
    }

    public void UpdateDevicePreflight(bool visible, string statusText, AntdUI.TState state, string detailText)
    {
        var visibilityChanged = _preflightRow.Visible != visible;
        if (visibilityChanged)
        {
            _preflightRow.Visible = visible;
        }

        if (visible)
        {
            StationTheme.SetBadgeIfChanged(_preflightBadge, statusText, state);
            StationTheme.SetLabelIfChanged(_preflightDetailLabel, detailText);
        }

        if (visibilityChanged)
        {
            _shell.SyncAutoHeight();
        }
    }

    public void UpdatePackageSummary(string packageName, Color nameColor, string detailText)
    {
        StationTheme.SetLabelIfChanged(_packageNameLabel, packageName, nameColor);
        StationTheme.SetLabelIfChanged(_packageDetailLabel, detailText);
    }

    private void AddCapabilityTag(string text, AntdUI.TTypeMini type)
    {
        var tag = StationTheme.CreateTag(text, type);
        tag.Margin = new Padding(0, 0, 5, 4);
        _assetTagsPanel.Controls.Add(tag);
    }

    private static (TableLayoutPanel Row, AntdUI.Badge Badge, Label Detail) CreateStatusRow(string labelText)
    {
        var row = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            ColumnCount = 2,
            RowCount = 2,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = StationTheme.SurfaceSubtle,
            Padding = new Padding(8, 6, 8, 6),
            Margin = new Padding(0, 0, 0, 6)
        };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        row.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        row.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var title = new Label
        {
            Text = labelText,
            Font = StationTheme.CaptionBoldFont,
            ForeColor = StationTheme.TextSecondary,
            AutoSize = true,
            BackColor = Color.Transparent,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0)
        };

        var badge = StationTheme.CreateStatusBadge("未评估", AntdUI.TState.Default);
        badge.Anchor = AnchorStyles.Right;

        var detail = new Label
        {
            Text = "-",
            Font = StationTheme.CaptionFont,
            ForeColor = StationTheme.TextSubtle,
            AutoSize = true,
            MaximumSize = new Size(240, 0),
            BackColor = Color.Transparent,
            Margin = new Padding(0, 3, 0, 0)
        };

        row.Controls.Add(title, 0, 0);
        row.Controls.Add(badge, 1, 0);
        row.Controls.Add(detail, 0, 1);
        row.SetColumnSpan(detail, 2);

        return (row, badge, detail);
    }
}
