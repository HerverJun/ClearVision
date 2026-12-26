// DesktopWindowGeometry.cs
// 无边框桌面窗口的纯几何、主题调色板与状态持久化模型。

namespace ClearVision.Product.Desktop.WindowChrome;

/// <summary>
/// 自动隐藏任务栏贴靠的屏幕边缘。
/// </summary>
[Flags]
internal enum AutoHideTaskbarEdges
{
    None = 0,
    Left = 1 << 0,
    Top = 1 << 1,
    Right = 1 << 2,
    Bottom = 1 << 3
}

/// <summary>
/// 桌面无边框窗口的 DWM 与顶边缩放带调色板，与 StudioFrontend Quiet Precision 主题保持一致。
/// </summary>
internal sealed record DesktopWindowPalette(
    string Theme,
    Color WindowBackColor,
    Color TitleBarBackColor,
    Color BorderColor,
    Color InactiveBorderColor,
    bool UseDarkMode)
{
    public static DesktopWindowPalette Light { get; } = new(
        Theme: "light",
        WindowBackColor: Color.FromArgb(0xF2, 0xF3, 0xF5),
        TitleBarBackColor: Color.FromArgb(0xF6, 0xF7, 0xF9),
        BorderColor: Color.FromArgb(0xCB, 0xD0, 0xD6),
        InactiveBorderColor: Color.FromArgb(0xDF, 0xE2, 0xE6),
        UseDarkMode: false);

    public static DesktopWindowPalette Dark { get; } = new(
        Theme: "dark",
        WindowBackColor: Color.FromArgb(0x10, 0x11, 0x14),
        TitleBarBackColor: Color.FromArgb(0x13, 0x15, 0x19),
        BorderColor: Color.FromArgb(0x3A, 0x3E, 0x47),
        InactiveBorderColor: Color.FromArgb(0x26, 0x29, 0x30),
        UseDarkMode: true);

    public static string NormalizeTheme(string? rawTheme)
    {
        return string.Equals(rawTheme?.Trim(), "dark", StringComparison.OrdinalIgnoreCase)
            ? "dark"
            : "light";
    }

    public static DesktopWindowPalette FromTheme(string? rawTheme)
    {
        return NormalizeTheme(rawTheme) == "dark" ? Dark : Light;
    }
}

/// <summary>
/// 最大化状态下 WM_NCCALCSIZE 需要补偿的客户区内缩量（物理像素）。
/// </summary>
internal readonly record struct DesktopWindowInsets(int Left, int Top, int Right, int Bottom);

/// <summary>
/// 持久化的桌面窗口几何与主题状态。
/// </summary>
internal sealed record DesktopWindowStateRecord
{
    public int X { get; init; }
    public int Y { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
    public bool IsMaximized { get; init; }
    public string Theme { get; init; } = "light";
}

/// <summary>
/// 无边框窗口的纯托管几何与命中计算（无 Win32 依赖，便于跨平台单测）。
/// </summary>
internal static class DesktopWindowGeometry
{
    internal const int HtTop = 12;
    internal const int HtTopLeft = 13;
    internal const int HtTopRight = 14;

    private const int BaseDefaultWidth = 1440;
    private const int BaseDefaultHeight = 880;
    private const int BaseMinWidth = 1040;
    private const int BaseMinHeight = 640;
    private const int MinVisibleOverlapWidth = 160;
    private const int MinVisibleOverlapHeight = 64;

    /// <summary>
    /// 按窗口 DPI 计算最小窗口尺寸（物理像素），并在提供当前显示器工作区时进行安全钳位，
    /// 避免 1366×768@125% 等高缩放小屏上窗口最小尺寸超出屏幕工作区而无法缩放。
    /// </summary>
    public static Size ComputeMinimumWindowSize(int dpi, Rectangle? workingArea = null)
    {
        var safeDpi = dpi > 0 ? dpi : 96;
        var scale = Math.Max(1.0, safeDpi / 96.0);
        var rawWidth = (int)Math.Round(BaseMinWidth * scale);
        var rawHeight = (int)Math.Round(BaseMinHeight * scale);

        if (workingArea is null || workingArea.Value.IsEmpty)
        {
            return new Size(rawWidth, rawHeight);
        }

        var work = workingArea.Value;
        var maxWidth = Math.Min(work.Width, Math.Max(Math.Min(640, work.Width), (int)Math.Floor(work.Width * 0.92)));
        var maxHeight = Math.Min(work.Height, Math.Max(Math.Min(480, work.Height), (int)Math.Floor(work.Height * 0.92)));

        return new Size(
            Math.Min(rawWidth, Math.Max(1, maxWidth)),
            Math.Min(rawHeight, Math.Max(1, maxHeight)));
    }

    /// <summary>
    /// 计算首次启动（无历史记忆）时的窗口初始尺寸，确保不超过主屏工作区。
    /// </summary>
    public static Size ComputeDefaultInitialSize(int dpi, Rectangle? primaryWorkingArea)
    {
        var safeDpi = dpi > 0 ? dpi : 96;
        var scale = Math.Max(1.0, safeDpi / 96.0);
        var targetWidth = (int)Math.Round(BaseDefaultWidth * scale);
        var targetHeight = (int)Math.Round(BaseDefaultHeight * scale);
        var minSize = ComputeMinimumWindowSize(safeDpi, primaryWorkingArea);

        if (primaryWorkingArea is null || primaryWorkingArea.Value.IsEmpty)
        {
            return new Size(Math.Max(minSize.Width, targetWidth), Math.Max(minSize.Height, targetHeight));
        }

        var work = primaryWorkingArea.Value;
        var maxWidth = Math.Min(work.Width, Math.Max(Math.Min(640, work.Width), (int)Math.Floor(work.Width * 0.92)));
        var maxHeight = Math.Min(work.Height, Math.Max(Math.Min(480, work.Height), (int)Math.Floor(work.Height * 0.92)));
        var effectiveMinWidth = Math.Min(minSize.Width, maxWidth);
        var effectiveMinHeight = Math.Min(minSize.Height, maxHeight);

        return new Size(
            Math.Clamp(targetWidth, effectiveMinWidth, maxWidth),
            Math.Clamp(targetHeight, effectiveMinHeight, maxHeight));
    }

    /// <summary>
    /// 计算非最大化状态下顶部原生缩放带的物理像素高度（96 DPI 下 4px，随 DPI 等比微增）。
    /// </summary>
    public static int ComputeTopResizeBandHeight(int dpi)
    {
        var safeDpi = dpi > 0 ? dpi : 96;
        return Math.Max(4, (int)Math.Round(4.0 * safeDpi / 96.0));
    }

    /// <summary>
    /// 计算顶部左右两角斜向缩放热区的物理像素宽度。
    /// </summary>
    public static int ComputeCornerHitWidth(int frameX, int paddedBorder, int dpi)
    {
        var safeDpi = dpi > 0 ? dpi : 96;
        var scaledCorner = (int)Math.Round(12.0 * safeDpi / 96.0);
        return Math.Max(Math.Max(0, frameX) + Math.Max(0, paddedBorder) + 4, scaledCorner);
    }

    /// <summary>
    /// 计算最大化状态下 WM_NCCALCSIZE 的客户区四边内缩量，避免内容溢出显示器或遮死自动隐藏任务栏。
    /// </summary>
    public static DesktopWindowInsets ComputeMaximizedClientInsets(
        int frameX,
        int frameY,
        int paddedBorder,
        AutoHideTaskbarEdges autoHideEdges,
        int autoHideReservePx = 2)
    {
        var borderX = Math.Max(0, frameX) + Math.Max(0, paddedBorder);
        var borderY = Math.Max(0, frameY) + Math.Max(0, paddedBorder);
        var reserve = Math.Max(0, autoHideReservePx);

        return new DesktopWindowInsets(
            Left: borderX + (autoHideEdges.HasFlag(AutoHideTaskbarEdges.Left) ? reserve : 0),
            Top: borderY + (autoHideEdges.HasFlag(AutoHideTaskbarEdges.Top) ? reserve : 0),
            Right: borderX + (autoHideEdges.HasFlag(AutoHideTaskbarEdges.Right) ? reserve : 0),
            Bottom: borderY + (autoHideEdges.HasFlag(AutoHideTaskbarEdges.Bottom) ? reserve : 0));
    }

    /// <summary>
    /// 评估非最大化状态下落在顶部缩放带内的客户端坐标命中结果（HTTOPLEFT / HTTOPRIGHT / HTTOP / 0）。
    /// </summary>
    public static int ResolveTopResizeHitTest(
        int clientX,
        int clientY,
        int clientWidth,
        int topBandHeight,
        int cornerWidth,
        bool isMaximized)
    {
        if (isMaximized || clientWidth <= 0 || topBandHeight <= 0)
        {
            return 0;
        }

        if (clientY < 0 || clientY >= topBandHeight)
        {
            return 0;
        }

        var safeCorner = Math.Clamp(cornerWidth, 1, Math.Max(1, clientWidth / 3));
        if (clientX < safeCorner)
        {
            return HtTopLeft;
        }

        if (clientX >= clientWidth - safeCorner)
        {
            return HtTopRight;
        }

        return HtTop;
    }

    /// <summary>
    /// 校验持久化窗口边界在当前显示器拓扑中是否安全可见；若目标副屏已移除则回落到主屏居中。
    /// </summary>
    public static Rectangle ResolveRestoredBounds(
        Rectangle? savedBounds,
        IReadOnlyList<Rectangle> workingAreas,
        Rectangle primaryWorkingArea,
        Size minimumSize)
    {
        var fallbackWork = primaryWorkingArea.IsEmpty
            ? new Rectangle(0, 0, BaseDefaultWidth, BaseDefaultHeight)
            : primaryWorkingArea;

        var clampedMinWidth = Math.Min(Math.Max(640, minimumSize.Width), Math.Max(640, fallbackWork.Width));
        var clampedMinHeight = Math.Min(Math.Max(480, minimumSize.Height), Math.Max(480, fallbackWork.Height));

        if (savedBounds is { Width: > 0, Height: > 0 } candidate && workingAreas.Count > 0)
        {
            var matchedWork = workingAreas
                .Select(area => new { Area = area, Overlap = Rectangle.Intersect(candidate, area) })
                .Where(item => !item.Overlap.IsEmpty &&
                    item.Overlap.Width >= MinVisibleOverlapWidth &&
                    item.Overlap.Height >= MinVisibleOverlapHeight &&
                    candidate.Top >= item.Area.Top - 16 &&
                    candidate.Top <= item.Area.Bottom - MinVisibleOverlapHeight)
                .OrderByDescending(item => (long)item.Overlap.Width * item.Overlap.Height)
                .FirstOrDefault();

            if (matchedWork != null)
            {
                var work = matchedWork.Area;
                var width = Math.Clamp(candidate.Width, Math.Min(clampedMinWidth, work.Width), work.Width);
                var height = Math.Clamp(candidate.Height, Math.Min(clampedMinHeight, work.Height), work.Height);
                var minX = work.Left - width + MinVisibleOverlapWidth;
                var maxX = work.Right - MinVisibleOverlapWidth;
                var x = Math.Clamp(candidate.X, minX, maxX);
                var y = Math.Clamp(candidate.Y, work.Top, Math.Max(work.Top, work.Bottom - MinVisibleOverlapHeight));
                return new Rectangle(x, y, width, height);
            }
        }

        var defaultWidth = Math.Clamp(BaseDefaultWidth, clampedMinWidth, fallbackWork.Width);
        var defaultHeight = Math.Clamp(BaseDefaultHeight, clampedMinHeight, fallbackWork.Height);
        var centeredX = fallbackWork.Left + Math.Max(0, (fallbackWork.Width - defaultWidth) / 2);
        var centeredY = fallbackWork.Top + Math.Max(0, (fallbackWork.Height - defaultHeight) / 2);
        return new Rectangle(centeredX, centeredY, defaultWidth, defaultHeight);
    }
}

/// <summary>
/// 桌面窗口位置、最大化态与主题偏好的轻量本地持久化存储。
/// </summary>
internal sealed class DesktopWindowStateStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    private readonly string _filePath;

    public DesktopWindowStateStore(string? filePath = null)
    {
        _filePath = string.IsNullOrWhiteSpace(filePath)
            ? GetDefaultFilePath()
            : filePath;
    }

    public static string GetDefaultFilePath()
    {
        var baseDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(baseDir, "ClearVision.Product", "window-state.json");
    }

    public DesktopWindowStateRecord? Load()
    {
        try
        {
            if (!File.Exists(_filePath))
            {
                return null;
            }

            var json = File.ReadAllText(_filePath);
            var parsed = JsonSerializer.Deserialize<DesktopWindowStateRecord>(json, SerializerOptions);
            if (parsed is null)
            {
                return null;
            }

            return parsed with
            {
                Theme = DesktopWindowPalette.NormalizeTheme(parsed.Theme)
            };
        }
        catch
        {
            return null;
        }
    }

    public void Save(DesktopWindowStateRecord state)
    {
        ArgumentNullException.ThrowIfNull(state);

        try
        {
            var directory = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var normalized = state with
            {
                Theme = DesktopWindowPalette.NormalizeTheme(state.Theme)
            };

            var tempPath = $"{_filePath}.{Guid.NewGuid():N}.tmp";
            var json = JsonSerializer.Serialize(normalized, SerializerOptions);
            File.WriteAllText(tempPath, json, Encoding.UTF8);
            File.Move(tempPath, _filePath, overwrite: true);
        }
        catch
        {
            // 窗口记忆属于非关键增强，磁盘异常不应阻断关闭或主题切换。
        }
    }
}
