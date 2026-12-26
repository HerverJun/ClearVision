using ClearVision.Product.Runtime.Abstractions;

namespace ClearVision.Product.Station.UI.Cards;

/// <summary>
/// Recent inspection results card powered by flicker-free ModernListView with semantic
/// outcome pills (OK / NG / Failure / Warn).
/// </summary>
internal sealed class RecentResultsCard : UserControl
{
    private readonly AntdUI.Panel _shell;
    private readonly Label _countLabel;
    private readonly ModernListView _listView;

    public RecentResultsCard()
    {
        Dock = DockStyle.Fill;
        BackColor = Color.Transparent;
        Margin = new Padding(0, 0, 0, 10);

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

        var title = StationTheme.CreateSectionTitle("最近结果");
        title.Anchor = AnchorStyles.Left;
        _countLabel = StationTheme.CreateMutedLabel("0 条");
        _countLabel.Anchor = AnchorStyles.Right;
        header.Controls.Add(title, 0, 0);
        header.Controls.Add(_countLabel, 1, 0);

        _listView = new ModernListView
        {
            Dock = DockStyle.Fill,
            BadgeColumnIndex = 2
        };
        var dpiScale = DeviceDpi > 96 ? DeviceDpi / 96f : 1f;
        _listView.Columns.Add("时间", ScaleWidth(74, dpiScale));
        _listView.Columns.Add("图片", ScaleWidth(98, dpiScale));
        _listView.Columns.Add("结果", ScaleWidth(66, dpiScale));
        _listView.Columns.Add("耗时", ScaleWidth(58, dpiScale));
        _listView.Columns.Add("诊断码", ScaleWidth(84, dpiScale));

        layout.Controls.Add(header, 0, 0);
        layout.Controls.Add(_listView, 0, 1);
        _shell.Controls.Add(layout);
        Controls.Add(_shell);
    }

    private static int ScaleWidth(int baseWidth, float dpiScale) =>
        (int)Math.Round(baseWidth * dpiScale);

    public void AddResult(RuntimeNormalizedResult result, string formattedOutcome, int maxRetainedCount)
    {
        var limit = Math.Max(1, maxRetainedCount);
        _listView.BeginUpdate();
        try
        {
            var item = new ListViewItem(result.CompletedAtUtc.LocalDateTime.ToString("HH:mm:ss"));
            item.SubItems.Add(Path.GetFileName(result.SourceImagePath) ?? result.ImageId);
            item.SubItems.Add(formattedOutcome);
            item.SubItems.Add($"{result.ExecutionTimeMs}ms");
            item.SubItems.Add(result.DiagnosticCode);
            _listView.Items.Insert(0, item);

            while (_listView.Items.Count > limit)
            {
                _listView.Items.RemoveAt(_listView.Items.Count - 1);
            }
        }
        finally
        {
            _listView.EndUpdate();
        }

        StationTheme.SetLabelIfChanged(_countLabel, $"{_listView.Items.Count} 条");
    }
}
