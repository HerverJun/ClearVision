// DesktopWindowNative.cs
// Win32 / DWM 原生无边框窗口协议封装，保留 Windows 10/11 原生缩放、圆角、阴影与系统菜单。

using System.Runtime.InteropServices;

namespace ClearVision.Product.Desktop.WindowChrome;

internal static class DesktopWindowNative
{
    internal const int WmNcCalcSize = 0x0083;
    internal const int WmNcHitTest = 0x0084;
    internal const int WmActivate = 0x0006;
    internal const int WmSize = 0x0005;
    internal const int WmDpiChanged = 0x02E0;
    internal const int WmSysCommand = 0x0112;
    internal const int WmNcLButtonDown = 0x00A1;

    internal const int HtClient = 1;
    internal const int HtCaption = 2;

    internal const int ScSize = 0xF000;
    internal const int ScMove = 0xF010;
    internal const int ScMinimize = 0xF020;
    internal const int ScMaximize = 0xF030;
    internal const int ScClose = 0xF060;
    internal const int ScRestore = 0xF120;

    private const int SmCxSizeFrame = 32;
    private const int SmCySizeFrame = 33;
    private const int SmCxPaddedBorder = 92;

    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwaBorderColor = 34;
    private const int DwmwcpRound = 2;

    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpFrameChanged = 0x0020;

    private const uint MonitorDefaultToNearest = 2;

    private const uint AbmGetState = 0x00000004;
    private const uint AbmGetTaskbarPos = 0x00000005;
    private const int AbsAutoHide = 0x00000001;
    private const uint AbeLeft = 0;
    private const uint AbeTop = 1;
    private const uint AbeRight = 2;
    private const uint AbeBottom = 3;

    private const uint MfByCommand = 0x00000000;
    private const uint MfEnabled = 0x00000000;
    private const uint MfGrayed = 0x00000001;
    private const uint TpmReturnCmd = 0x0100;
    private const uint TpmRightButton = 0x0002;

    [StructLayout(LayoutKind.Sequential)]
    internal struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;

        public Rectangle ToRectangle() => Rectangle.FromLTRB(Left, Top, Right, Bottom);
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct NcCalcSizeParams
    {
        public Rect Rgrc0;
        public Rect Rgrc1;
        public Rect Rgrc2;
        public IntPtr Lppos;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Margins
    {
        public int LeftWidth;
        public int RightWidth;
        public int TopHeight;
        public int BottomHeight;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int CbSize;
        public Rect RcMonitor;
        public Rect RcWork;
        public uint DwFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AppBarData
    {
        public int CbSize;
        public IntPtr HWnd;
        public uint UCallbackMessage;
        public uint UEdge;
        public Rect Rc;
        public IntPtr LParam;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(IntPtr hWnd, ref Margins pMarInset);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int dwAttribute, ref int pvAttribute, int cbAttribute);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool IsZoomed(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetricsForDpi(int nIndex, uint dpi);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(
        IntPtr hWnd,
        IntPtr hWndInsertAfter,
        int x,
        int y,
        int cx,
        int cy,
        uint uFlags);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MonitorInfo lpmi);

    [DllImport("shell32.dll")]
    private static extern IntPtr SHAppBarMessage(uint dwMessage, ref AppBarData pData);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern IntPtr GetSystemMenu(IntPtr hWnd, [MarshalAs(UnmanagedType.Bool)] bool bRevert);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnableMenuItem(IntPtr hMenu, uint uIdEnableItem, uint uEnable);

    [DllImport("user32.dll")]
    private static extern uint TrackPopupMenuEx(
        IntPtr hMenu,
        uint fuFlags,
        int x,
        int y,
        IntPtr hwnd,
        IntPtr lptpm);

    /// <summary>
    /// 启用 DWM 阴影、Windows 11 圆角与主题同步外描边（在旧版 Windows 上按 best-effort 安全忽略不支持项）。
    /// </summary>
    public static void ApplyDwmChrome(IntPtr hwnd, DesktopWindowPalette palette, bool isActive)
    {
        if (!OperatingSystem.IsWindows() || hwnd == IntPtr.Zero)
        {
            return;
        }

        try
        {
            // 仅向顶部延伸 1px DWM 玻璃帧，既保留原生阴影与圆角，又不引发经典边框绘制伪影。
            var margins = new Margins
            {
                LeftWidth = 0,
                RightWidth = 0,
                TopHeight = 1,
                BottomHeight = 0
            };
            _ = DwmExtendFrameIntoClientArea(hwnd, ref margins);

            var cornerPref = DwmwcpRound;
            _ = DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref cornerPref, sizeof(int));

            var darkMode = palette.UseDarkMode ? 1 : 0;
            _ = DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref darkMode, sizeof(int));

            var borderColor = isActive ? palette.BorderColor : palette.InactiveBorderColor;
            var borderColorRef = borderColor.R | (borderColor.G << 8) | (borderColor.B << 16);
            _ = DwmSetWindowAttribute(hwnd, DwmwaBorderColor, ref borderColorRef, sizeof(int));
        }
        catch
        {
            // 非 Win11 或受限远程桌面环境下安全降级，不影响窗口主功能。
        }
    }

    /// <summary>
    /// 通知 Windows 重新计算非客户区帧，消除首帧残影。
    /// </summary>
    public static void RefreshWindowFrame(IntPtr hwnd)
    {
        if (!OperatingSystem.IsWindows() || hwnd == IntPtr.Zero)
        {
            return;
        }

        _ = SetWindowPos(
            hwnd,
            IntPtr.Zero,
            0,
            0,
            0,
            0,
            SwpNoMove | SwpNoSize | SwpNoZOrder | SwpNoActivate | SwpFrameChanged);
    }

    public static int GetWindowDpi(IntPtr hwnd, int fallbackDpi = 96)
    {
        if (!OperatingSystem.IsWindows() || hwnd == IntPtr.Zero)
        {
            return fallbackDpi > 0 ? fallbackDpi : 96;
        }

        try
        {
            var dpi = (int)GetDpiForWindow(hwnd);
            return dpi > 0 ? dpi : (fallbackDpi > 0 ? fallbackDpi : 96);
        }
        catch
        {
            return fallbackDpi > 0 ? fallbackDpi : 96;
        }
    }

    public static (int FrameX, int FrameY, int PaddedBorder) GetFrameMetrics(IntPtr hwnd, int dpi)
    {
        if (!OperatingSystem.IsWindows())
        {
            return (4, 4, 4);
        }

        var safeDpi = (uint)(dpi > 0 ? dpi : GetWindowDpi(hwnd));
        try
        {
            return (
                GetSystemMetricsForDpi(SmCxSizeFrame, safeDpi),
                GetSystemMetricsForDpi(SmCySizeFrame, safeDpi),
                GetSystemMetricsForDpi(SmCxPaddedBorder, safeDpi));
        }
        catch
        {
            return (
                GetSystemMetrics(SmCxSizeFrame),
                GetSystemMetrics(SmCySizeFrame),
                GetSystemMetrics(SmCxPaddedBorder));
        }
    }

    /// <summary>
    /// 检测当前窗口所在显示器是否启用了自动隐藏任务栏及其贴靠边。
    /// </summary>
    public static AutoHideTaskbarEdges DetectAutoHideTaskbarEdges(IntPtr hwnd)
    {
        if (!OperatingSystem.IsWindows() || hwnd == IntPtr.Zero)
        {
            return AutoHideTaskbarEdges.None;
        }

        try
        {
            var stateData = new AppBarData
            {
                CbSize = Marshal.SizeOf<AppBarData>()
            };
            var state = SHAppBarMessage(AbmGetState, ref stateData).ToInt64();
            if ((state & AbsAutoHide) == 0)
            {
                return AutoHideTaskbarEdges.None;
            }

            var monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
            if (monitor == IntPtr.Zero)
            {
                return AutoHideTaskbarEdges.None;
            }

            var monitorInfo = new MonitorInfo
            {
                CbSize = Marshal.SizeOf<MonitorInfo>()
            };
            if (!GetMonitorInfo(monitor, ref monitorInfo))
            {
                return AutoHideTaskbarEdges.None;
            }

            var posData = new AppBarData
            {
                CbSize = Marshal.SizeOf<AppBarData>()
            };
            if (SHAppBarMessage(AbmGetTaskbarPos, ref posData) == IntPtr.Zero)
            {
                return AutoHideTaskbarEdges.None;
            }

            var monitorRect = monitorInfo.RcMonitor.ToRectangle();
            var taskbarRect = posData.Rc.ToRectangle();
            var expandedMonitor = Rectangle.Inflate(monitorRect, 4, 4);
            if (!expandedMonitor.IntersectsWith(taskbarRect))
            {
                return AutoHideTaskbarEdges.None;
            }

            return posData.UEdge switch
            {
                AbeLeft => AutoHideTaskbarEdges.Left,
                AbeTop => AutoHideTaskbarEdges.Top,
                AbeRight => AutoHideTaskbarEdges.Right,
                AbeBottom => AutoHideTaskbarEdges.Bottom,
                _ => AutoHideTaskbarEdges.None
            };
        }
        catch
        {
            return AutoHideTaskbarEdges.None;
        }
    }

    /// <summary>
    /// 异步投递原生 WM_SYSCOMMAND（严禁在 WebView2 COM 回调内同步 SendMessage 避免重入死锁）。
    /// </summary>
    public static void PostSystemCommand(IntPtr hwnd, int systemCommand)
    {
        if (!OperatingSystem.IsWindows() || hwnd == IntPtr.Zero)
        {
            return;
        }

        _ = PostMessage(hwnd, WmSysCommand, (IntPtr)systemCommand, IntPtr.Zero);
    }

    /// <summary>
    /// 在旧版 WebView2 Runtime 不支持 app-region: drag 时作为降级窗口拖拽实现。
    /// </summary>
    public static void BeginNativeDrag(IntPtr hwnd)
    {
        if (!OperatingSystem.IsWindows() || hwnd == IntPtr.Zero)
        {
            return;
        }

        _ = ReleaseCapture();
        _ = SendMessage(hwnd, WmNcLButtonDown, (IntPtr)HtCaption, IntPtr.Zero);
    }

    /// <summary>
    /// 在指定屏幕坐标弹出 Windows 原生窗口系统菜单（还原/移动/大小/最小化/最大化/关闭）。
    /// </summary>
    public static void ShowSystemMenu(IntPtr hwnd, Point screenPoint, bool isMaximized)
    {
        if (!OperatingSystem.IsWindows() || hwnd == IntPtr.Zero)
        {
            return;
        }

        var menu = GetSystemMenu(hwnd, bRevert: false);
        if (menu == IntPtr.Zero)
        {
            return;
        }

        _ = EnableMenuItem(menu, (uint)ScRestore, MfByCommand | (isMaximized ? MfEnabled : MfGrayed));
        _ = EnableMenuItem(menu, (uint)ScMove, MfByCommand | (isMaximized ? MfGrayed : MfEnabled));
        _ = EnableMenuItem(menu, (uint)ScSize, MfByCommand | (isMaximized ? MfGrayed : MfEnabled));
        _ = EnableMenuItem(menu, (uint)ScMaximize, MfByCommand | (isMaximized ? MfGrayed : MfEnabled));
        _ = EnableMenuItem(menu, (uint)ScMinimize, MfByCommand | MfEnabled);
        _ = EnableMenuItem(menu, (uint)ScClose, MfByCommand | MfEnabled);

        var command = TrackPopupMenuEx(
            menu,
            TpmReturnCmd | TpmRightButton,
            screenPoint.X,
            screenPoint.Y,
            hwnd,
            IntPtr.Zero);
        if (command != 0)
        {
            PostSystemCommand(hwnd, (int)command);
        }
    }

    public static Point UnpackScreenPoint(IntPtr lParam)
    {
        var raw = unchecked((int)lParam.ToInt64());
        var x = unchecked((short)(raw & 0xFFFF));
        var y = unchecked((short)((raw >> 16) & 0xFFFF));
        return new Point(x, y);
    }
}
