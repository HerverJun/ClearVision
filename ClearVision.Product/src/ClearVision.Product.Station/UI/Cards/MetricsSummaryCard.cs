using ClearVision.Product.Core.Outcomes;

namespace ClearVision.Product.Station.UI.Cards;

/// <summary>
/// Compact 2x2 KPI metrics card (Throughput, Yield, Latest Verdict, Latency) replacing the
/// previously duplicated 7-card right-sidebar stack. Uses monospace KPI typography and
/// diff-before-set updates to avoid redundant GDI repaints.
/// </summary>
internal sealed class MetricsSummaryCard : UserControl
{
    private readonly StationCardPanel _shell;
    private readonly TableLayoutPanel _grid;
    private readonly Panel _productionTile;
    private readonly Panel _yieldTile;
    private readonly Label _productionValue;
    private readonly Label _productionDetail;
    private readonly Label _yieldValue;
    private readonly Label _yieldDetail;
    private readonly Label _verdictValue;
    private readonly Label _verdictDetail;
    private readonly Label _timingValue;
    private readonly Label _timingDetail;

    public MetricsSummaryCard()
    {
        Dock = DockStyle.Top;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        BackColor = Color.Transparent;
        Margin = new Padding(0, 0, 0, 10);

        _shell = StationTheme.CreateCard(new Padding(10, 10, 10, 10), autoHeight: true);
        _shell.Dock = DockStyle.Top;

        _grid = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            ColumnCount = 2,
            RowCount = 2,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = Color.Transparent,
            Margin = new Padding(0)
        };
        _grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        _grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        _grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        (_productionTile, _productionValue, _productionDetail) = AddMetricTile(_grid, 0, 0, "产量统计", "0", "OK 0 · NG 0");
        (_yieldTile, _yieldValue, _yieldDetail) = AddMetricTile(_grid, 1, 0, "良率统计", "--", "尚无有效样本");
        (_, _verdictValue, _verdictDetail) = AddMetricTile(_grid, 0, 1, "当前判定", "空闲", "等待运行结果");
        (_, _timingValue, _timingDetail) = AddMetricTile(_grid, 1, 1, "推理耗时", "--", "Avg -- · P95 --");

        _shell.Controls.Add(_grid);
        Controls.Add(_shell);
    }

    public void SetYieldVisible(bool visible)
    {
        if (_yieldTile.Visible == visible)
        {
            return;
        }

        _grid.SuspendLayout();
        try
        {
            _yieldTile.Visible = visible;
            _grid.SetColumnSpan(_productionTile, visible ? 1 : 2);
            _productionTile.Margin = new Padding(0, 0, visible ? 4 : 0, 4);
        }
        finally
        {
            _grid.ResumeLayout(true);
            _shell.SyncAutoHeight();
        }
    }

    public void UpdateProduction(InspectionOutcomeStatistics stats)
    {
        var total = stats.TotalAttemptCount;
        StationTheme.SetLabelIfChanged(
            _productionValue,
            total.ToString(),
            total > 0 ? StationTheme.TextPrimary : StationTheme.TextSubtle);

        var detail = $"OK {stats.OkCount} · NG {stats.NgCount}" +
            (stats.ExecutionFailureCount > 0 ? $" · 异常 {stats.ExecutionFailureCount}" : string.Empty);
        StationTheme.SetLabelIfChanged(_productionDetail, detail);

        var validCount = stats.ValidDecisionCount;
        if (validCount <= 0)
        {
            StationTheme.SetLabelIfChanged(_yieldValue, "--", StationTheme.TextSubtle);
            StationTheme.SetLabelIfChanged(_yieldDetail, "等待形成有效样本");
            return;
        }

        var yieldPct = stats.YieldRate * 100.0;
        var yieldColor = yieldPct >= 95.0
            ? StationTheme.Ok
            : (yieldPct >= 80.0 ? StationTheme.Warn : StationTheme.Ng);
        StationTheme.SetLabelIfChanged(_yieldValue, $"{yieldPct:F1}%", yieldColor);
        StationTheme.SetLabelIfChanged(_yieldDetail, $"有效样本 {validCount}");
    }

    public void UpdateVerdict(string verdictText, Color verdictColor, string detailText)
    {
        StationTheme.SetLabelIfChanged(_verdictValue, verdictText, verdictColor);
        StationTheme.SetLabelIfChanged(_verdictDetail, detailText);
    }

    public void UpdateTiming(long? latestMs, double averageMs, double p95Ms, bool hasSamples)
    {
        StationTheme.SetLabelIfChanged(
            _timingValue,
            latestMs.HasValue ? $"{latestMs.Value} ms" : "--",
            latestMs.HasValue ? StationTheme.Info : StationTheme.TextSubtle);
        StationTheme.SetLabelIfChanged(
            _timingDetail,
            hasSamples ? $"Avg {averageMs:F1} · P95 {p95Ms:F1}" : "等待形成耗时统计");
    }

    private static (Panel Tile, Label Value, Label Detail) AddMetricTile(
        TableLayoutPanel grid,
        int col,
        int row,
        string title,
        string initialValue,
        string initialDetail)
    {
        var detailLineHeight = Math.Max(20, (int)Math.Ceiling(StationTheme.CaptionFont.Height * 1.25f));
        var tileMinHeight = Math.Max(
            84,
            StationTheme.CaptionBoldFont.Height + StationTheme.KpiCompactFont.Height + detailLineHeight + 28);

        var tile = new Panel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = StationTheme.SurfaceSubtle,
            Padding = new Padding(10, 8, 10, 8),
            Margin = new Padding(col == 0 ? 0 : 4, row == 0 ? 0 : 4, col == 0 ? 4 : 0, row == 0 ? 4 : 0),
            MinimumSize = new Size(0, tileMinHeight)
        };

        var stack = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            RowCount = 3,
            BackColor = Color.Transparent,
            Margin = new Padding(0)
        };
        stack.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        stack.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        stack.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        stack.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var titleLabel = new Label
        {
            Text = title,
            Font = StationTheme.CaptionBoldFont,
            ForeColor = StationTheme.TextSecondary,
            AutoSize = true,
            Margin = new Padding(0, 0, 0, 2)
        };

        var valueLabel = new Label
        {
            Text = initialValue,
            Font = StationTheme.KpiCompactFont,
            ForeColor = StationTheme.TextSubtle,
            AutoSize = true,
            Margin = new Padding(0, 0, 0, 2)
        };

        var detailLabel = new Label
        {
            Text = initialDetail,
            Font = StationTheme.CaptionFont,
            ForeColor = StationTheme.TextSubtle,
            AutoEllipsis = true,
            AutoSize = false,
            Height = detailLineHeight,
            TextAlign = ContentAlignment.MiddleLeft,
            Dock = DockStyle.Top,
            Margin = new Padding(0)
        };

        stack.Controls.Add(titleLabel, 0, 0);
        stack.Controls.Add(valueLabel, 0, 1);
        stack.Controls.Add(detailLabel, 0, 2);
        tile.Controls.Add(stack);

        grid.Controls.Add(tile, col, row);
        return (tile, valueLabel, detailLabel);
    }
}
