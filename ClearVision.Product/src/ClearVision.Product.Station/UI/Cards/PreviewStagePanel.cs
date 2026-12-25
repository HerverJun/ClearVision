namespace ClearVision.Product.Station.UI.Cards;

/// <summary>
/// Central optical darkroom stage (#0B0E14) hosting the native PictureBox for zero-overhead
/// image display, a dark top chrome bar with live outcome/latency badges, and a clean guided
/// empty state when no runtime package or image is active.
/// </summary>
internal sealed class PreviewStagePanel : UserControl
{
    private readonly AntdUI.Panel _shell;
    private readonly Label _titleLabel;
    private readonly AntdUI.Tag _outcomeTag;
    private readonly Label _timingLabel;
    private readonly Panel _stageContainer;
    private readonly PictureBox _previewBox;
    private readonly Panel _emptyStateOverlay;
    private readonly Label _emptyTitleLabel;
    private readonly Label _emptyDescLabel;
    private readonly AntdUI.Button _emptyLoadPackageButton;
    private readonly AntdUI.Button _emptyLoadLastGoodButton;
    private readonly AntdUI.Button _emptyConnectStudioButton;
    private bool _hasImage;
    private bool _hasPackage;

    public PreviewStagePanel()
    {
        Dock = DockStyle.Fill;
        BackColor = Color.Transparent;
        Margin = new Padding(0);

        _shell = new AntdUI.Panel
        {
            Dock = DockStyle.Fill,
            Back = StationTheme.StageBg,
            BackColor = Color.Transparent,
            BorderColor = StationTheme.StageBorder,
            BorderWidth = 1f,
            Radius = 8,
            Shadow = 0,
            Padding = new Padding(1)
        };
        StationTheme.EnableDoubleBuffering(_shell);

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = StationTheme.StageBg,
            Margin = new Padding(0),
            Padding = new Padding(0)
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        // Top darkroom header bar
        var chromeBar = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 3,
            RowCount = 1,
            BackColor = StationTheme.StageChrome,
            Padding = new Padding(12, 0, 12, 0),
            Margin = new Padding(0)
        };
        chromeBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        chromeBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        chromeBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        chromeBar.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        _titleLabel = new Label
        {
            Text = "光学预览舞台 · 等待图像",
            Font = StationTheme.CaptionBoldFont,
            ForeColor = StationTheme.StageText,
            AutoEllipsis = true,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            BackColor = Color.Transparent
        };

        _timingLabel = new Label
        {
            Text = string.Empty,
            Font = StationTheme.MonoFont,
            ForeColor = StationTheme.StageTextMuted,
            AutoSize = true,
            Anchor = AnchorStyles.Right,
            Margin = new Padding(8, 0, 8, 0),
            BackColor = Color.Transparent
        };

        _outcomeTag = StationTheme.CreateTag("待机", AntdUI.TTypeMini.Default);
        _outcomeTag.Anchor = AnchorStyles.Right;
        _outcomeTag.Visible = false;

        chromeBar.Controls.Add(_titleLabel, 0, 0);
        chromeBar.Controls.Add(_timingLabel, 1, 0);
        chromeBar.Controls.Add(_outcomeTag, 2, 0);

        // Stage canvas hosting native PictureBox + empty guide overlay
        _stageContainer = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = StationTheme.StageBg,
            Margin = new Padding(0)
        };

        _previewBox = new PictureBox
        {
            Dock = DockStyle.Fill,
            BackColor = StationTheme.StageBg,
            SizeMode = PictureBoxSizeMode.Zoom,
            Visible = false
        };

        _emptyStateOverlay = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = StationTheme.StageBg
        };

        var centerStack = new TableLayoutPanel
        {
            ColumnCount = 1,
            RowCount = 3,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = Color.Transparent
        };
        centerStack.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        centerStack.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        centerStack.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        centerStack.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        _emptyTitleLabel = new Label
        {
            Text = "ClearVision Station 已就绪",
            Font = StationTheme.BrandTitleFont,
            ForeColor = StationTheme.StageText,
            AutoSize = true,
            Anchor = AnchorStyles.None,
            Margin = new Padding(0, 0, 0, 8)
        };

        _emptyDescLabel = new Label
        {
            Text = "加载本地运行包，或连接 ClearVision Studio 等待下发。界面将根据运行包自动裁剪卡片与工具。",
            Font = StationTheme.CaptionFont,
            ForeColor = StationTheme.StageTextMuted,
            AutoSize = true,
            MaximumSize = new Size(420, 0),
            TextAlign = ContentAlignment.MiddleCenter,
            Anchor = AnchorStyles.None,
            Margin = new Padding(0, 0, 0, 18)
        };

        var actionRow = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = false,
            Anchor = AnchorStyles.None,
            BackColor = Color.Transparent,
            Margin = new Padding(0)
        };

        _emptyLoadPackageButton = StationTheme.CreateButton("加载运行包", AntdUI.TTypeMini.Primary, (_, _) => LoadPackageRequested?.Invoke());
        _emptyLoadLastGoodButton = StationTheme.CreateButton("加载上次可用包", AntdUI.TTypeMini.Default, (_, _) => LoadLastGoodRequested?.Invoke());
        _emptyConnectStudioButton = StationTheme.CreateButton("Studio 连接", AntdUI.TTypeMini.Default, (_, _) => StudioConnectionRequested?.Invoke());
        _emptyLoadLastGoodButton.DefaultBack = StationTheme.StageChrome;
        _emptyLoadLastGoodButton.ForeColor = StationTheme.StageText;
        _emptyLoadLastGoodButton.DefaultBorderColor = StationTheme.StageBorder;
        _emptyConnectStudioButton.DefaultBack = StationTheme.StageChrome;
        _emptyConnectStudioButton.ForeColor = StationTheme.StageText;
        _emptyConnectStudioButton.DefaultBorderColor = StationTheme.StageBorder;

        actionRow.Controls.Add(_emptyLoadPackageButton);
        actionRow.Controls.Add(_emptyLoadLastGoodButton);
        actionRow.Controls.Add(_emptyConnectStudioButton);

        centerStack.Controls.Add(_emptyTitleLabel, 0, 0);
        centerStack.Controls.Add(_emptyDescLabel, 0, 1);
        centerStack.Controls.Add(actionRow, 0, 2);

        _emptyStateOverlay.Controls.Add(centerStack);
        _emptyStateOverlay.Resize += (_, _) => CenterChild(_emptyStateOverlay, centerStack);
        centerStack.SizeChanged += (_, _) => CenterChild(_emptyStateOverlay, centerStack);

        _stageContainer.Controls.Add(_previewBox);
        _stageContainer.Controls.Add(_emptyStateOverlay);

        root.Controls.Add(chromeBar, 0, 0);
        root.Controls.Add(_stageContainer, 0, 1);
        _shell.Controls.Add(root);
        Controls.Add(_shell);
    }

    public event Action? LoadPackageRequested;

    public event Action? LoadLastGoodRequested;

    public event Action? StudioConnectionRequested;

    public void UpdateEmptyActionState(bool hasPackage, bool hasLastGood, bool isRunning, StationInputMode inputMode)
    {
        _hasPackage = hasPackage;
        _emptyLoadPackageButton.Visible = !hasPackage;
        _emptyLoadLastGoodButton.Visible = !hasPackage && hasLastGood;
        _emptyConnectStudioButton.Visible = !hasPackage;
        _emptyLoadPackageButton.Enabled = !isRunning;
        _emptyLoadLastGoodButton.Enabled = !isRunning && hasLastGood;

        if (!hasPackage)
        {
            StationTheme.SetLabelIfChanged(_emptyTitleLabel, "ClearVision Station 已就绪");
            StationTheme.SetLabelIfChanged(
                _emptyDescLabel,
                "加载本地运行包，或连接 ClearVision Studio 等待远程下发。界面将根据运行包能力自动装配卡片。");
        }
        else if (!_hasImage)
        {
            StationTheme.SetLabelIfChanged(_emptyTitleLabel, "运行包已就绪，等待检测图像");
            var hint = inputMode == StationInputMode.Camera
                ? "点击上方“启动系统”或触发相机采集，实时画面将在此处显示。"
                : "点击上方“选择图片”或“启动系统”开始检测，结果图将在此处显示。";
            StationTheme.SetLabelIfChanged(_emptyDescLabel, hint);
        }

        _emptyStateOverlay.Visible = !_hasImage;
        _previewBox.Visible = _hasImage;
    }

    public void SetPreviewImage(byte[] bytes, string? caption = null)
    {
        using var stream = new MemoryStream(bytes);
        using var image = Image.FromStream(stream);
        var cloned = (Image)image.Clone();
        var previous = _previewBox.Image;
        _previewBox.Image = cloned;
        previous?.Dispose();

        _hasImage = true;
        _emptyStateOverlay.Visible = false;
        _previewBox.Visible = true;

        var resolution = $"{cloned.Width}×{cloned.Height}";
        var titleText = string.IsNullOrWhiteSpace(caption)
            ? $"光学预览舞台 · {resolution}"
            : $"{caption} · {resolution}";
        StationTheme.SetLabelIfChanged(_titleLabel, titleText);
    }

    public void UpdateOutcomeOverlay(string? outcomeText, long? executionTimeMs)
    {
        if (string.IsNullOrWhiteSpace(outcomeText))
        {
            _outcomeTag.Visible = false;
            StationTheme.SetLabelIfChanged(_timingLabel, string.Empty);
            return;
        }

        var tagType = outcomeText switch
        {
            "OK" => AntdUI.TTypeMini.Success,
            "NG" or "执行失败" or "执行超时" or "故障" => AntdUI.TTypeMini.Error,
            "判定无效" or "未判定" or "停止中" => AntdUI.TTypeMini.Warn,
            _ => AntdUI.TTypeMini.Info
        };

        StationTheme.SetTagIfChanged(_outcomeTag, outcomeText, tagType);
        _outcomeTag.Visible = true;
        StationTheme.SetLabelIfChanged(
            _timingLabel,
            executionTimeMs.HasValue ? $"{executionTimeMs.Value} ms" : string.Empty);
    }

    public void ResetHeaderIfIdle(string? packageName)
    {
        if (_hasImage)
        {
            return;
        }

        var text = string.IsNullOrWhiteSpace(packageName)
            ? "光学预览舞台 · 等待运行包"
            : $"光学预览舞台 · {packageName}";
        StationTheme.SetLabelIfChanged(_titleLabel, text);
    }

    private static void CenterChild(Control parent, Control child)
    {
        var x = Math.Max(16, (parent.ClientSize.Width - child.Width) / 2);
        var y = Math.Max(16, (parent.ClientSize.Height - child.Height) / 2);
        child.Location = new Point(x, y);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _previewBox.Image?.Dispose();
        }

        base.Dispose(disposing);
    }
}
