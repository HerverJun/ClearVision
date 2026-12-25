using System.Globalization;
using ClearVision.Product.Core.ProjectVariables;

namespace ClearVision.Product.Station.UI.Cards;

/// <summary>
/// Project global variable monitor & editor panel with in-place differential refresh
/// (eliminating full Items.Clear flicker) and on-demand edit/reset actions.
/// </summary>
internal sealed class ProjectVariableCard : UserControl
{
    private readonly ModernListView _listView;
    private readonly FlowLayoutPanel _buttonPanel;
    private readonly AntdUI.Button _editButton;
    private readonly AntdUI.Button _resetButton;
    private readonly Label _emptyLabel;
    private IReadOnlyList<ProjectGlobalVariableDefinition> _definitions = [];
    private IReadOnlyList<ProjectVariableValueSnapshot> _snapshots = [];

    public ProjectVariableCard()
    {
        Dock = DockStyle.Fill;
        BackColor = Color.Transparent;
        Margin = new Padding(0);

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = Color.Transparent,
            Margin = new Padding(0)
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var listHost = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = StationTheme.Surface
        };

        _listView = new ModernListView
        {
            Dock = DockStyle.Fill,
            MultiSelect = false
        };
        _listView.Columns.Add("名称", 82);
        _listView.Columns.Add("当前值", 68);
        _listView.Columns.Add("来源", 56);
        _listView.Columns.Add("版本", 38);
        _listView.Columns.Add("更新", 62);
        _listView.SelectedIndexChanged += (_, _) => SelectionChanged?.Invoke();
        _listView.DoubleClick += (_, _) => EditRequested?.Invoke();

        _emptyLabel = new Label
        {
            Text = "当前运行包未定义全局变量",
            Font = StationTheme.CaptionFont,
            ForeColor = StationTheme.TextSubtle,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleCenter,
            Visible = false
        };

        listHost.Controls.Add(_listView);
        listHost.Controls.Add(_emptyLabel);

        _buttonPanel = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            BackColor = Color.Transparent,
            Margin = new Padding(0, 8, 0, 0)
        };

        _editButton = StationTheme.CreateButton("编辑值", AntdUI.TTypeMini.Default, (_, _) => EditRequested?.Invoke(), height: 28);
        _resetButton = StationTheme.CreateButton("重置初值", AntdUI.TTypeMini.Default, (_, _) => ResetRequested?.Invoke(), height: 28, ghost: true);
        _buttonPanel.Controls.Add(_editButton);
        _buttonPanel.Controls.Add(_resetButton);

        layout.Controls.Add(listHost, 0, 0);
        layout.Controls.Add(_buttonPanel, 0, 1);
        Controls.Add(layout);
    }

    public event Action? SelectionChanged;

    public event Action? EditRequested;

    public event Action? ResetRequested;

    public void RefreshVariables(
        IReadOnlyList<ProjectGlobalVariableDefinition>? definitions,
        IReadOnlyList<ProjectVariableValueSnapshot>? snapshots,
        bool showManualActions)
    {
        _definitions = definitions ?? [];
        _snapshots = snapshots ?? [];
        _buttonPanel.Visible = showManualActions && _definitions.Count > 0;

        if (_definitions.Count == 0)
        {
            _listView.Items.Clear();
            _listView.Visible = false;
            _emptyLabel.Visible = true;
            return;
        }

        _emptyLabel.Visible = false;
        _listView.Visible = true;

        var definitionsById = _definitions.ToDictionary(item => item.Id);
        var rows = new List<(Guid Id, string Name, string Value, string Source, string Version, string Updated)>();
        foreach (var snapshot in _snapshots)
        {
            if (!definitionsById.TryGetValue(snapshot.VariableId, out var definition))
            {
                continue;
            }

            rows.Add((
                definition.Id,
                string.IsNullOrWhiteSpace(definition.DisplayName) ? definition.Name : definition.DisplayName,
                FormatValue(snapshot.Value),
                FormatUpdatedBy(snapshot.UpdatedBy),
                snapshot.Version.ToString(CultureInfo.InvariantCulture),
                snapshot.UpdatedAtUtc.ToLocalTime().ToString("HH:mm:ss")));
        }

        var canUpdateInPlace = _listView.Items.Count == rows.Count &&
            rows.Select((row, index) => _listView.Items[index].Tag is Guid existingId && existingId == row.Id).All(match => match);

        _listView.BeginUpdate();
        try
        {
            if (canUpdateInPlace)
            {
                for (var i = 0; i < rows.Count; i += 1)
                {
                    var item = _listView.Items[i];
                    var row = rows[i];
                    SetSubItemIfChanged(item, 0, row.Name);
                    SetSubItemIfChanged(item, 1, row.Value);
                    SetSubItemIfChanged(item, 2, row.Source);
                    SetSubItemIfChanged(item, 3, row.Version);
                    SetSubItemIfChanged(item, 4, row.Updated);
                }
            }
            else
            {
                var selectedId = _listView.SelectedItems.Count > 0 && _listView.SelectedItems[0].Tag is Guid id
                    ? id
                    : (Guid?)null;
                _listView.Items.Clear();
                foreach (var row in rows)
                {
                    var item = new ListViewItem(row.Name) { Tag = row.Id };
                    item.SubItems.Add(row.Value);
                    item.SubItems.Add(row.Source);
                    item.SubItems.Add(row.Version);
                    item.SubItems.Add(row.Updated);
                    if (selectedId.HasValue && selectedId.Value == row.Id)
                    {
                        item.Selected = true;
                    }

                    _listView.Items.Add(item);
                }
            }
        }
        finally
        {
            _listView.EndUpdate();
        }
    }

    public bool TryGetSelected(out ProjectGlobalVariableDefinition definition, out ProjectVariableValueSnapshot snapshot)
    {
        definition = default!;
        snapshot = default!;
        if (_listView.SelectedItems.Count == 0 || _listView.SelectedItems[0].Tag is not Guid variableId)
        {
            return false;
        }

        var foundDef = _definitions.FirstOrDefault(item => item.Id == variableId);
        var foundSnap = _snapshots.FirstOrDefault(item => item.VariableId == variableId);
        if (foundDef == null || foundSnap == null)
        {
            return false;
        }

        definition = foundDef;
        snapshot = foundSnap;
        return true;
    }

    public void UpdateActionButtons(bool canEdit, bool canReset)
    {
        _editButton.Enabled = canEdit;
        _resetButton.Enabled = canReset;
    }

    public static string? PromptForValue(
        IWin32Window owner,
        string title,
        ProjectGlobalVariableDefinition definition,
        string currentValue)
    {
        using var dialog = new Form
        {
            Text = title,
            StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MinimizeBox = false,
            MaximizeBox = false,
            ClientSize = new Size(400, 168),
            AutoScaleMode = AutoScaleMode.Dpi
        };
        StationTheme.ConfigureWindowChrome(dialog, StationTheme.SurfaceSubtle);

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            Padding = new Padding(16),
            BackColor = StationTheme.BgCanvas
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var displayName = string.IsNullOrWhiteSpace(definition.DisplayName) ? definition.Name : definition.DisplayName;
        var label = new Label
        {
            Text = $"{displayName} ({definition.ValueType})",
            Font = StationTheme.BodyBoldFont,
            ForeColor = StationTheme.TextPrimary,
            AutoSize = true,
            Margin = new Padding(0, 0, 0, 8)
        };

        var input = StationTheme.CreateInput("请输入变量值");
        input.Dock = DockStyle.Top;
        input.Text = currentValue;
        input.Margin = new Padding(0, 0, 0, 14);

        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            FlowDirection = FlowDirection.RightToLeft,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = false,
            BackColor = Color.Transparent,
            Margin = new Padding(0)
        };

        var okButton = StationTheme.CreateButton("确定", AntdUI.TTypeMini.Primary, (_, _) =>
        {
            dialog.DialogResult = DialogResult.OK;
            dialog.Close();
        });
        okButton.Margin = new Padding(8, 0, 0, 0);

        var cancelButton = StationTheme.CreateButton("取消", AntdUI.TTypeMini.Default, (_, _) =>
        {
            dialog.DialogResult = DialogResult.Cancel;
            dialog.Close();
        }, ghost: true);
        cancelButton.Margin = new Padding(0);

        buttons.Controls.Add(okButton);
        buttons.Controls.Add(cancelButton);

        root.Controls.Add(label, 0, 0);
        root.Controls.Add(input, 0, 1);
        root.Controls.Add(buttons, 0, 2);
        dialog.Controls.Add(root);

        dialog.KeyPreview = true;
        dialog.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter)
            {
                dialog.DialogResult = DialogResult.OK;
                dialog.Close();
            }
            else if (e.KeyCode == Keys.Escape)
            {
                dialog.DialogResult = DialogResult.Cancel;
                dialog.Close();
            }
        };

        return dialog.ShowDialog(owner) == DialogResult.OK ? input.Text : null;
    }

    public static string FormatValue(System.Text.Json.JsonElement value)
    {
        return ProjectVariableValueConverter.ToObject(value)?.ToString() ?? string.Empty;
    }

    private static string FormatUpdatedBy(ProjectVariableUpdatedBy updatedBy)
    {
        return updatedBy switch
        {
            ProjectVariableUpdatedBy.Initial => "初始值",
            ProjectVariableUpdatedBy.StudioManual => "Studio 写入",
            ProjectVariableUpdatedBy.StationManual => "工站写入",
            ProjectVariableUpdatedBy.OperatorOutput => "算子输出",
            ProjectVariableUpdatedBy.VariableWrite => "变量写入",
            ProjectVariableUpdatedBy.VariableIncrement => "变量递增",
            ProjectVariableUpdatedBy.Reset => "重置",
            _ => updatedBy.ToString()
        };
    }

    private static void SetSubItemIfChanged(ListViewItem item, int index, string text)
    {
        if (!string.Equals(item.SubItems[index].Text, text, StringComparison.Ordinal))
        {
            item.SubItems[index].Text = text;
        }
    }
}
