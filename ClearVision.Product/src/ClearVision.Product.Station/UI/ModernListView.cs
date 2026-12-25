using System.Drawing.Drawing2D;

namespace ClearVision.Product.Station.UI;

/// <summary>
/// Flicker-free OwnerDraw ListView styled to match ClearVision Quiet Precision.
/// Optionally renders one column as semantic pill badges (e.g., OK / NG / Failure).
/// </summary>
internal sealed class ModernListView : ListView
{
    public int BadgeColumnIndex { get; set; } = -1;

    public Func<string, (Color Bg, Color Fg)>? BadgeColorResolver { get; set; }

    public ModernListView()
    {
        View = View.Details;
        FullRowSelect = true;
        GridLines = false;
        BorderStyle = BorderStyle.None;
        BackColor = StationTheme.Surface;
        ForeColor = StationTheme.TextPrimary;
        Font = StationTheme.CaptionFont;
        HeaderStyle = ColumnHeaderStyle.Nonclickable;
        OwnerDraw = true;
        DoubleBuffered = true;
        HideSelection = false;

        // Enforce comfortable modern row height via lightweight ImageList trick
        SmallImageList = new ImageList { ImageSize = new Size(1, 26) };
    }

    protected override void OnDrawColumnHeader(DrawListViewColumnHeaderEventArgs e)
    {
        using var bgBrush = new SolidBrush(StationTheme.SurfaceMuted);
        e.Graphics.FillRectangle(bgBrush, e.Bounds);

        using var borderPen = new Pen(StationTheme.Border);
        e.Graphics.DrawLine(borderPen, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);

        var textRect = Rectangle.Inflate(e.Bounds, -6, 0);
        TextRenderer.DrawText(
            e.Graphics,
            e.Header?.Text ?? string.Empty,
            StationTheme.CaptionBoldFont,
            textRect,
            StationTheme.TextSecondary,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
    }

    protected override void OnDrawItem(DrawListViewItemEventArgs e)
    {
        // Handled per-subitem to ensure full-row background and crisp separators.
    }

    protected override void OnDrawSubItem(DrawListViewSubItemEventArgs e)
    {
        var isSelected = e.Item?.Selected == true;
        var isAlternate = (e.ItemIndex % 2) == 1;
        var rowBg = isSelected
            ? StationTheme.BrandSoft
            : (isAlternate ? StationTheme.SurfaceSubtle : StationTheme.Surface);

        using var bgBrush = new SolidBrush(rowBg);
        e.Graphics.FillRectangle(bgBrush, e.Bounds);

        using var linePen = new Pen(StationTheme.Border);
        e.Graphics.DrawLine(linePen, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);

        var text = e.SubItem?.Text ?? string.Empty;
        if (e.ColumnIndex == BadgeColumnIndex && !string.IsNullOrWhiteSpace(text))
        {
            DrawPillBadge(e.Graphics, e.Bounds, text);
            return;
        }

        var textRect = Rectangle.Inflate(e.Bounds, -6, 0);
        var textColor = isSelected ? StationTheme.TextPrimary : (e.ColumnIndex == 0 ? StationTheme.TextSecondary : StationTheme.TextPrimary);
        TextRenderer.DrawText(
            e.Graphics,
            text,
            e.ColumnIndex == 0 ? StationTheme.MonoFont : StationTheme.CaptionFont,
            textRect,
            textColor,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
    }

    private void DrawPillBadge(Graphics g, Rectangle cellBounds, string text)
    {
        var (pillBg, pillFg) = BadgeColorResolver?.Invoke(text) ?? ResolveDefaultOutcomeColors(text);
        var textSize = TextRenderer.MeasureText(
            g,
            text,
            StationTheme.CaptionBoldFont,
            Size.Empty,
            TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);

        var pillWidth = Math.Min(cellBounds.Width - 8, textSize.Width + 12);
        var pillHeight = Math.Min(cellBounds.Height - 6, 18);
        if (pillWidth < 16 || pillHeight < 12)
        {
            return;
        }

        var pillRect = new Rectangle(
            cellBounds.Left + 4,
            cellBounds.Top + (cellBounds.Height - pillHeight) / 2,
            pillWidth,
            pillHeight);

        var previousSmoothing = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var path = StationTheme.CreateRoundedRectPath(pillRect, 4))
        using (var brush = new SolidBrush(pillBg))
        {
            g.FillPath(brush, path);
        }

        g.SmoothingMode = previousSmoothing;

        TextRenderer.DrawText(
            g,
            text,
            StationTheme.CaptionBoldFont,
            pillRect,
            pillFg,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
    }

    public static (Color Bg, Color Fg) ResolveDefaultOutcomeColors(string outcome)
    {
        return outcome switch
        {
            "OK" => (StationTheme.OkSoft, StationTheme.Ok),
            "NG" => (StationTheme.NgSoft, StationTheme.Ng),
            "执行失败" or "执行超时" or "故障" => (StationTheme.NgSoft, StationTheme.Ng),
            "判定无效" or "未判定" => (StationTheme.WarnSoft, StationTheme.Warn),
            _ => (StationTheme.SurfaceMuted, StationTheme.TextSecondary)
        };
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            SmallImageList?.Dispose();
        }

        base.Dispose(disposing);
    }
}
