using ClearVision.Product.Runtime;
using ClearVision.Product.Runtime.Abstractions;
using ClearVision.Product.Station.UI;

namespace ClearVision.Product.Station;

public sealed class RuntimeParameterPanel : UserControl
{
    private readonly TableLayoutPanel _layout = new();
    private readonly Label _emptyLabel = new();
    private readonly Panel _scrollHost = new();
    private readonly TableLayoutPanel _parameterRows = new();
    private readonly AntdUI.Button _applyButton;
    private readonly AntdUI.Button _cancelButton;
    private readonly AntdUI.Button _resetButton;
    private readonly AntdUI.Button _importButton;
    private readonly AntdUI.Button _exportButton;
    private readonly List<RuntimeParameterEditor> _editors = [];
    private RuntimePackage? _package;
    private RuntimeSiteProfile? _profile;
    private bool _editingEnabled;

    public RuntimeParameterPanel()
    {
        _applyButton = StationTheme.CreateButton("应用", AntdUI.TTypeMini.Primary, (_, _) => OnApply(), height: 28);
        _cancelButton = StationTheme.CreateButton("取消修改", AntdUI.TTypeMini.Default, (_, _) => Render(), height: 28);
        _resetButton = StationTheme.CreateButton("恢复默认", AntdUI.TTypeMini.Default, (_, _) => ResetRequested?.Invoke(), height: 28);
        _importButton = StationTheme.CreateButton("导入", AntdUI.TTypeMini.Default, (_, _) => ImportRequested?.Invoke(), height: 26, ghost: true);
        _exportButton = StationTheme.CreateButton("导出", AntdUI.TTypeMini.Default, (_, _) => OnExport(), height: 26, ghost: true);

        BuildUi();
    }

    public Action<RuntimeSiteProfile>? ApplyRequested { get; set; }

    public Action? ResetRequested { get; set; }

    public Action? ImportRequested { get; set; }

    public Action<RuntimeSiteProfile>? ExportRequested { get; set; }

    public void LoadPackage(RuntimePackage? package, RuntimeSiteProfile? profile)
    {
        _package = package;
        _profile = profile == null ? null : RuntimeParameterOverrideApplier.CloneProfile(profile);
        Render();
    }

    public void SetEditingEnabled(bool enabled)
    {
        _editingEnabled = enabled;
        ApplyEditingState();
    }

    private void BuildUi()
    {
        Dock = DockStyle.Fill;
        BackColor = Color.Transparent;
        ForeColor = StationTheme.TextPrimary;
        Font = StationTheme.BodyFont;
        Margin = new Padding(0);

        _layout.Dock = DockStyle.Fill;
        _layout.ColumnCount = 1;
        _layout.RowCount = 3;
        _layout.BackColor = Color.Transparent;
        _layout.Margin = new Padding(0);
        _layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        _emptyLabel.AutoSize = true;
        _emptyLabel.Dock = DockStyle.Top;
        _emptyLabel.Font = StationTheme.CaptionFont;
        _emptyLabel.ForeColor = StationTheme.TextSubtle;
        _emptyLabel.BackColor = Color.Transparent;
        _emptyLabel.MaximumSize = new Size(260, 0);
        _emptyLabel.Margin = new Padding(0, 6, 0, 6);
        _emptyLabel.Text = "当前运行包未开放现场参数";

        _scrollHost.Dock = DockStyle.Fill;
        _scrollHost.AutoScroll = true;
        _scrollHost.HorizontalScroll.Enabled = false;
        _scrollHost.HorizontalScroll.Visible = false;
        _scrollHost.BackColor = Color.Transparent;
        _scrollHost.Margin = new Padding(0);
        _scrollHost.Padding = new Padding(0, 0, 2, 0);
        StationTheme.EnableDoubleBuffering(_scrollHost);

        _parameterRows.Dock = DockStyle.Top;
        _parameterRows.ColumnCount = 1;
        _parameterRows.AutoSize = true;
        _parameterRows.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        _parameterRows.BackColor = Color.Transparent;
        _parameterRows.Margin = new Padding(0);
        _parameterRows.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        StationTheme.EnableDoubleBuffering(_parameterRows);
        _scrollHost.Controls.Add(_parameterRows);

        var footer = BuildActionFooter();

        _layout.Controls.Add(_emptyLabel, 0, 0);
        _layout.Controls.Add(_scrollHost, 0, 1);
        _layout.Controls.Add(footer, 0, 2);
        Controls.Add(_layout);
        SetEditingEnabled(false);
    }

    private Control BuildActionFooter()
    {
        var footer = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            ColumnCount = 1,
            RowCount = 3,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = Color.Transparent,
            Margin = new Padding(0, 4, 0, 0),
            Padding = new Padding(0)
        };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        footer.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        footer.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        footer.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var divider = new Panel
        {
            Dock = DockStyle.Top,
            Height = 1,
            BackColor = StationTheme.Border,
            Margin = new Padding(0, 0, 0, 8)
        };

        var primaryRow = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            BackColor = Color.Transparent,
            Margin = new Padding(0, 0, 0, 2)
        };

        ConfigureCompactButton(_applyButton, new Padding(11, 0, 11, 0), new Padding(0, 0, 6, 4));
        ConfigureCompactButton(_cancelButton, new Padding(9, 0, 9, 0), new Padding(0, 0, 6, 4));
        ConfigureCompactButton(_resetButton, new Padding(9, 0, 9, 0), new Padding(0, 0, 0, 4));
        primaryRow.Controls.AddRange([_applyButton, _cancelButton, _resetButton]);

        var secondaryRow = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            BackColor = Color.Transparent,
            Margin = new Padding(0)
        };

        ConfigureCompactButton(_importButton, new Padding(8, 0, 8, 0), new Padding(0, 0, 4, 0));
        ConfigureCompactButton(_exportButton, new Padding(8, 0, 8, 0), new Padding(0));
        secondaryRow.Controls.AddRange([_importButton, _exportButton]);

        footer.Controls.Add(divider, 0, 0);
        footer.Controls.Add(primaryRow, 0, 1);
        footer.Controls.Add(secondaryRow, 0, 2);
        return footer;
    }

    private void Render()
    {
        SuspendLayout();
        _scrollHost.SuspendLayout();
        _parameterRows.SuspendLayout();
        try
        {
            ClearParameterRows();
            _editors.Clear();

            var definitions = _package?.ParameterSchema.Parameters
                .Where(definition =>
                    definition.SiteTunable &&
                    definition.ValueType == RuntimeParameterValueType.Number &&
                    definition.UiKind == RuntimeParameterUiKind.NumericInput)
                .OrderBy(definition => definition.GroupName, StringComparer.CurrentCulture)
                .ThenBy(definition => definition.Order)
                .ThenBy(definition => definition.DisplayName, StringComparer.CurrentCulture)
                .ToList()
                ?? [];

            if (definitions.Count == 0)
            {
                _emptyLabel.Visible = true;
                _scrollHost.Visible = false;
                ApplyEditingState();
                return;
            }

            _emptyLabel.Visible = false;
            _scrollHost.Visible = true;
            var overridesById = (_profile?.Overrides ?? [])
                .GroupBy(item => item.ParameterId, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.Last().Value, StringComparer.Ordinal);

            for (var index = 0; index < definitions.Count; index += 1)
            {
                var definition = definitions[index];
                var currentValue = overridesById.TryGetValue(definition.Id, out var overrideValue)
                    ? overrideValue
                    : definition.DefaultValue;
                _editors.Add(RuntimeParameterControlFactory.CreateNumericInput(
                    definition,
                    currentValue,
                    _parameterRows,
                    index));
            }

            ApplyEditingState();
        }
        finally
        {
            _parameterRows.ResumeLayout(true);
            _scrollHost.ResumeLayout(true);
            ResumeLayout(true);
        }
    }

    private void ApplyEditingState()
    {
        foreach (var editor in _editors)
        {
            editor.SetEnabled(_editingEnabled);
        }

        var canEdit = _editingEnabled && _editors.Count > 0;
        _applyButton.Enabled = canEdit;
        _cancelButton.Enabled = canEdit;
        _resetButton.Enabled = canEdit;
        _importButton.Enabled = canEdit;
        _exportButton.Enabled = canEdit;
    }

    private void ClearParameterRows()
    {
        var previousControls = new Control[_parameterRows.Controls.Count];
        _parameterRows.Controls.CopyTo(previousControls, 0);
        _parameterRows.Controls.Clear();
        _parameterRows.RowStyles.Clear();
        _parameterRows.RowCount = 0;

        foreach (var control in previousControls)
        {
            control.Dispose();
        }
    }

    private void OnApply()
    {
        var profile = CreateDraftProfile();
        if (profile == null)
        {
            return;
        }

        ApplyRequested?.Invoke(profile);
    }

    private void OnExport()
    {
        var profile = CreateDraftProfile();
        if (profile == null)
        {
            return;
        }

        ExportRequested?.Invoke(profile);
    }

    private RuntimeSiteProfile? CreateDraftProfile()
    {
        if (_package == null)
        {
            return null;
        }

        var profile = _profile == null
            ? new RuntimeSiteProfile()
            : RuntimeParameterOverrideApplier.CloneProfile(_profile);
        profile.ProfileId = string.IsNullOrWhiteSpace(profile.ProfileId) ? "local-site" : profile.ProfileId;
        profile.PackageId = _package.Manifest.PackageId;
        profile.FlowHash = _package.Manifest.FlowHash;
        profile.UpdatedAtUtc = DateTimeOffset.UtcNow;
        profile.UpdatedBy = string.IsNullOrWhiteSpace(profile.UpdatedBy) ? "local-engineer" : profile.UpdatedBy;
        profile.Overrides = _editors
            .Where(editor => !RuntimeParameterControlFactory.IsSameNumber(editor.CurrentValue, editor.DefaultValue))
            .Select(editor => new RuntimeParameterOverride
            {
                ParameterId = editor.Definition.Id,
                Value = RuntimeParameterControlFactory.CreateNumberElement(editor.CurrentValue)
            })
            .ToList();
        return profile;
    }

    private static void ConfigureCompactButton(AntdUI.Button button, Padding padding, Padding margin)
    {
        button.Font = StationTheme.CaptionFont;
        button.Padding = padding;
        button.Margin = margin;
    }
}
