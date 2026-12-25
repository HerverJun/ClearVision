using System.Text.Json;
using ClearVision.Product.Runtime.Abstractions;
using ClearVision.Product.Station.UI;

namespace ClearVision.Product.Station;

internal sealed class RuntimeParameterEditor
{
    private static readonly Color ModifiedBorderColor = Color.FromArgb(0xDC, 0xA6, 0x57);

    private readonly AntdUI.Panel _rowCard;
    private readonly AntdUI.Tag _modifiedTag;

    public RuntimeParameterEditor(
        RuntimeParameterDefinition definition,
        AntdUI.InputNumber numericControl,
        double defaultValue,
        AntdUI.Panel rowCard,
        AntdUI.Tag modifiedTag)
    {
        Definition = definition;
        NumericControl = numericControl;
        DefaultValue = defaultValue;
        _rowCard = rowCard;
        _modifiedTag = modifiedTag;

        NumericControl.ValueChanged += (_, _) => RefreshModifiedState();
        RefreshModifiedState();
    }

    public RuntimeParameterDefinition Definition { get; }

    public AntdUI.InputNumber NumericControl { get; }

    public double DefaultValue { get; }

    public double CurrentValue => (double)NumericControl.Value;

    public bool IsModified => !RuntimeParameterControlFactory.IsSameNumber(CurrentValue, DefaultValue);

    public void SetEnabled(bool enabled)
    {
        NumericControl.Enabled = enabled;
    }

    public void RefreshModifiedState()
    {
        var modified = IsModified;
        if (_modifiedTag.Visible != modified)
        {
            _modifiedTag.Visible = modified;
        }

        var targetCardBorder = modified ? ModifiedBorderColor : StationTheme.Border;
        if (_rowCard.BorderColor != targetCardBorder)
        {
            _rowCard.BorderColor = targetCardBorder;
        }

        var targetInputBorder = modified ? ModifiedBorderColor : StationTheme.BorderStrong;
        if (NumericControl.BorderColor != targetInputBorder)
        {
            NumericControl.BorderColor = targetInputBorder;
        }
    }
}

internal static class RuntimeParameterControlFactory
{
    public static RuntimeParameterEditor CreateNumericInput(
        RuntimeParameterDefinition definition,
        JsonElement currentValue,
        TableLayoutPanel target,
        int rowIndex)
    {
        var defaultValue = TryGetNumber(definition.DefaultValue, out var parsedDefault)
            ? parsedDefault
            : 0.0d;
        var current = TryGetNumber(currentValue, out var parsedCurrent)
            ? parsedCurrent
            : defaultValue;
        var min = definition.Min ?? 0.0d;
        var max = definition.Max ?? 1.0d;
        var step = definition.Step ?? 0.01d;
        if (max < min)
        {
            (min, max) = (max, min);
        }

        current = Math.Clamp(current, min, max);
        defaultValue = Math.Clamp(defaultValue, min, max);

        var rowCard = StationTheme.CreateCard(
            padding: new Padding(10, 8, 10, 8),
            background: StationTheme.SurfaceSubtle,
            radius: 6,
            autoHeight: true);
        rowCard.Dock = DockStyle.Top;
        rowCard.Margin = new Padding(0, 0, 0, 8);

        var content = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            ColumnCount = 1,
            RowCount = 3,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = Color.Transparent,
            Margin = new Padding(0),
            Padding = new Padding(0)
        };
        content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        content.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        content.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        content.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        // Header: parameter display name + modified indicator tag
        var headerRow = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            ColumnCount = 2,
            RowCount = 1,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = Color.Transparent,
            Margin = new Padding(0, 0, 0, 6)
        };
        headerRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        headerRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        headerRow.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var titleLabel = new Label
        {
            Text = string.IsNullOrWhiteSpace(definition.DisplayName)
                ? definition.ParameterName
                : definition.DisplayName,
            AutoSize = true,
            MaximumSize = new Size(190, 0),
            Font = StationTheme.BodyBoldFont,
            ForeColor = StationTheme.TextPrimary,
            BackColor = Color.Transparent,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 1, 6, 0)
        };

        var modifiedTag = StationTheme.CreateTag("已修改", AntdUI.TTypeMini.Warn);
        modifiedTag.Padding = new Padding(5, 1, 5, 1);
        modifiedTag.Anchor = AnchorStyles.Right;
        modifiedTag.Margin = new Padding(0);
        modifiedTag.Visible = false;

        headerRow.Controls.Add(titleLabel, 0, 0);
        headerRow.Controls.Add(modifiedTag, 1, 0);

        // Input row: AntdUI.InputNumber + apply timing hint
        var valueRow = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            ColumnCount = 2,
            RowCount = 1,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = Color.Transparent,
            Margin = new Padding(0, 0, 0, 5)
        };
        valueRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        valueRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        valueRow.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var numeric = StationTheme.CreateNumberInput(
            min: ToDecimal(min),
            max: ToDecimal(max),
            value: ToDecimal(current),
            decimals: DetermineDecimalPlaces(step),
            increment: ToDecimal(step <= 0 ? 0.01d : step),
            height: 28);
        numeric.Width = 128;
        numeric.Margin = new Padding(0, 0, 8, 0);

        var timingHint = StationTheme.CreateMutedLabel("下次运行生效");
        timingHint.ForeColor = StationTheme.TextSubtle;
        timingHint.Anchor = AnchorStyles.Left;
        timingHint.Margin = new Padding(0);

        valueRow.Controls.Add(numeric, 0, 0);
        valueRow.Controls.Add(timingHint, 1, 0);

        // Footer: default value & valid range summary
        var detailLabel = StationTheme.CreateMutedLabel(
            $"默认 {FormatNumber(defaultValue)}  ·  范围 {FormatNumber(min)} ~ {FormatNumber(max)}");
        detailLabel.Dock = DockStyle.Top;
        detailLabel.MaximumSize = new Size(224, 0);
        detailLabel.Margin = new Padding(0);

        content.Controls.Add(headerRow, 0, 0);
        content.Controls.Add(valueRow, 0, 1);
        content.Controls.Add(detailLabel, 0, 2);
        rowCard.Controls.Add(content);

        target.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        target.Controls.Add(rowCard, 0, rowIndex);

        return new RuntimeParameterEditor(definition, numeric, defaultValue, rowCard, modifiedTag);
    }

    public static bool TryGetNumber(JsonElement value, out double number)
    {
        number = 0;
        return value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out number);
    }

    public static JsonElement CreateNumberElement(double value)
    {
        return JsonSerializer.SerializeToElement(value);
    }

    public static bool IsSameNumber(double left, double right)
    {
        return Math.Abs(left - right) <= 0.000_000_1d;
    }

    private static int DetermineDecimalPlaces(double step)
    {
        if (step <= 0)
        {
            return 2;
        }

        var text = step.ToString("0.########", System.Globalization.CultureInfo.InvariantCulture);
        var dotIndex = text.IndexOf('.', StringComparison.Ordinal);
        return dotIndex < 0 ? 0 : Math.Min(4, text.Length - dotIndex - 1);
    }

    private static decimal ToDecimal(double value)
    {
        return (decimal)Math.Clamp(value, (double)decimal.MinValue, (double)decimal.MaxValue);
    }

    private static string FormatNumber(double value)
    {
        return value.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture);
    }
}
