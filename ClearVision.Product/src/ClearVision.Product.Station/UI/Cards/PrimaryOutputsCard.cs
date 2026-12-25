using System.Globalization;
using System.Text.Json;

namespace ClearVision.Product.Station.UI.Cards;

/// <summary>
/// Package-adaptive card surfacing RuntimeNormalizedResult.PrimaryOutputs (measurements,
/// OCR text, barcode values, AI scores). Hidden automatically when a package produces no
/// primary outputs.
/// </summary>
internal sealed class PrimaryOutputsCard : UserControl
{
    private const int MaxDisplayedEntries = 10;

    private readonly AntdUI.Panel _shell;
    private readonly Label _countLabel;
    private readonly ModernListView _listView;
    private readonly Label _emptyLabel;
    private IReadOnlyList<string> _highlightedOutputs = [];
    private IReadOnlyDictionary<string, object?>? _latestOutputs;
    private string _lastRenderSignature = string.Empty;

    public PrimaryOutputsCard()
    {
        Dock = DockStyle.Top;
        Height = 176;
        BackColor = Color.Transparent;
        Margin = new Padding(0, 0, 0, 10);
        Visible = false;

        _shell = StationTheme.CreateCard(new Padding(12, 10, 12, 10));
        _shell.Dock = DockStyle.Fill;

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = Color.Transparent,
            Margin = new Padding(0)
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var header = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            ColumnCount = 2,
            RowCount = 1,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = Color.Transparent,
            Margin = new Padding(0, 0, 0, 6)
        };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        header.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var title = StationTheme.CreateSectionTitle("关键检测输出");
        title.Anchor = AnchorStyles.Left;
        _countLabel = StationTheme.CreateMutedLabel("0 项");
        _countLabel.Anchor = AnchorStyles.Right;
        header.Controls.Add(title, 0, 0);
        header.Controls.Add(_countLabel, 1, 0);

        var bodyHost = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = StationTheme.Surface
        };

        _listView = new ModernListView
        {
            Dock = DockStyle.Fill,
            Visible = false
        };
        _listView.Columns.Add("字段", 120);
        _listView.Columns.Add("测量 / 识别值", 156);

        _emptyLabel = new Label
        {
            Text = "运行检测后自动展示测量、OCR 或识别主输出",
            Font = StationTheme.CaptionFont,
            ForeColor = StationTheme.TextSubtle,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleCenter
        };

        bodyHost.Controls.Add(_listView);
        bodyHost.Controls.Add(_emptyLabel);

        layout.Controls.Add(header, 0, 0);
        layout.Controls.Add(bodyHost, 0, 1);
        _shell.Controls.Add(layout);
        Controls.Add(_shell);
    }

    public void SetHighlightedOutputs(IReadOnlyList<string>? highlightedOutputs)
    {
        _highlightedOutputs = highlightedOutputs ?? [];
        _lastRenderSignature = string.Empty;
        if (_latestOutputs is { Count: > 0 })
        {
            UpdateOutputs(_latestOutputs);
        }
        else if (_highlightedOutputs.Count > 0)
        {
            StationTheme.SetLabelIfChanged(
                _emptyLabel,
                $"等待运行 · 关注字段：{string.Join("、", _highlightedOutputs.Take(4))}");
        }
        else
        {
            StationTheme.SetLabelIfChanged(_emptyLabel, "运行检测后自动展示测量、OCR 或识别主输出");
        }
    }

    public void ClearOutputs(string? emptyMessage = null)
    {
        _latestOutputs = null;
        _lastRenderSignature = string.Empty;
        _listView.Items.Clear();
        _listView.Visible = false;
        _emptyLabel.Visible = true;
        StationTheme.SetLabelIfChanged(_countLabel, "0 项");
        if (!string.IsNullOrWhiteSpace(emptyMessage))
        {
            StationTheme.SetLabelIfChanged(_emptyLabel, emptyMessage);
        }
        else if (_highlightedOutputs.Count > 0)
        {
            StationTheme.SetLabelIfChanged(
                _emptyLabel,
                $"等待运行 · 关注字段：{string.Join("、", _highlightedOutputs.Take(4))}");
        }
        else
        {
            StationTheme.SetLabelIfChanged(_emptyLabel, "运行检测后自动展示测量、OCR 或识别主输出");
        }
    }

    public void UpdateOutputs(IReadOnlyDictionary<string, object?>? primaryOutputs)
    {
        if (primaryOutputs == null || primaryOutputs.Count == 0)
        {
            ClearOutputs("本次运行未产生主输出");
            return;
        }

        _latestOutputs = primaryOutputs;
        var entries = SelectEntries(primaryOutputs);
        if (entries.Count == 0)
        {
            ClearOutputs("本次运行未产生主输出");
            return;
        }

        var signature = string.Join("|", entries.Select(item => $"{item.Key}={item.Value}"));
        if (string.Equals(signature, _lastRenderSignature, StringComparison.Ordinal))
        {
            return;
        }

        _lastRenderSignature = signature;
        var countText = _highlightedOutputs.Count > 0 && entries.Count < primaryOutputs.Count
            ? $"重点 {entries.Count}/{primaryOutputs.Count}"
            : $"{primaryOutputs.Count} 项";
        StationTheme.SetLabelIfChanged(_countLabel, countText);

        _listView.BeginUpdate();
        try
        {
            _listView.Items.Clear();
            foreach (var (key, value) in entries)
            {
                var item = new ListViewItem(key);
                item.SubItems.Add(value);
                _listView.Items.Add(item);
            }
        }
        finally
        {
            _listView.EndUpdate();
        }

        _emptyLabel.Visible = false;
        _listView.Visible = true;
    }

    private List<(string Key, string Value)> SelectEntries(IReadOnlyDictionary<string, object?> primaryOutputs)
    {
        if (_highlightedOutputs.Count > 0)
        {
            var lookup = new Dictionary<string, KeyValuePair<string, object?>>(StringComparer.OrdinalIgnoreCase);
            foreach (var pair in primaryOutputs)
            {
                if (!string.IsNullOrWhiteSpace(pair.Key) && !lookup.ContainsKey(pair.Key))
                {
                    lookup[pair.Key] = pair;
                }
            }

            var matched = new List<(string Key, string Value)>();
            foreach (var key in _highlightedOutputs)
            {
                if (lookup.TryGetValue(key, out var found))
                {
                    matched.Add((found.Key, FormatValue(found.Value)));
                }
            }

            if (matched.Count > 0)
            {
                return matched;
            }
        }

        return primaryOutputs
            .Where(pair => !string.IsNullOrWhiteSpace(pair.Key))
            .Take(MaxDisplayedEntries)
            .Select(pair => (Key: pair.Key, Value: FormatValue(pair.Value)))
            .ToList();
    }

    private static string FormatValue(object? value)
    {
        if (value == null)
        {
            return "-";
        }

        return value switch
        {
            double d => d.ToString("0.####", CultureInfo.InvariantCulture),
            float f => f.ToString("0.####", CultureInfo.InvariantCulture),
            decimal m => m.ToString("0.####", CultureInfo.InvariantCulture),
            bool b => b ? "True" : "False",
            JsonElement element => element.ValueKind switch
            {
                JsonValueKind.String => element.GetString() ?? string.Empty,
                JsonValueKind.Number => element.GetRawText(),
                JsonValueKind.True => "True",
                JsonValueKind.False => "False",
                JsonValueKind.Null => "-",
                _ => Truncate(element.GetRawText(), 64)
            },
            _ => Truncate(value.ToString() ?? string.Empty, 64)
        };
    }

    private static string Truncate(string text, int maxLength)
    {
        return text.Length <= maxLength ? text : text[..(maxLength - 1)] + "…";
    }
}
