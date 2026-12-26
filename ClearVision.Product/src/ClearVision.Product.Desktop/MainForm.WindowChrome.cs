// MainForm.WindowChrome.cs
// 主窗体的 Win32 DWM 无边框帧、顶部原生缩放热区、窗口记忆与可信窗口控制桥接。

using System.Reflection;
using System.Runtime.InteropServices;
using ClearVision.Product.Desktop.WindowChrome;
using Microsoft.Web.WebView2.Core;

namespace ClearVision.Product.Desktop;

public partial class MainForm
{
    private void InitializeWindowChrome()
    {
        TryApplyEmbeddedWindowIcon();

        var savedState = _windowStateStore.Load();
        _currentPalette = DesktopWindowPalette.FromTheme(savedState?.Theme);
        _webView.DefaultBackgroundColor = _currentPalette.WindowBackColor;

        ApplySavedOrDefaultWindowBounds(savedState);
        ApplyThemeChrome(_currentPalette, persist: false);
        SyncTopResizePadding();
    }

    private void TryApplyEmbeddedWindowIcon()
    {
        try
        {
            using var stream = Assembly.GetExecutingAssembly()
                .GetManifestResourceStream("ClearVision.Product.Desktop.Assets.ClearVision.ico");
            if (stream != null)
            {
                Icon = new Icon(stream);
            }
        }
        catch
        {
            // 非关键增强：图标加载异常不影响主窗体启动。
        }
    }

    protected override void OnMove(EventArgs e)
    {
        base.OnMove(e);
        CaptureNormalBoundsIfRestored();
        SyncMinimumSizeIfMonitorChanged();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        CaptureNormalBoundsIfRestored();
        SyncTopResizePadding();

        var isMaximized = IsWindowMaximized();
        if (isMaximized != _lastReportedMaximized)
        {
            _lastReportedMaximized = isMaximized;
            PublishWindowStateToFrontend();
        }
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == (Keys.Control | Keys.F5))
        {
            _ = ExecuteDesktopAppActionAsync(DesktopAppActionKind.ForceReload);
            return true;
        }

        if (IsDebugBuild && keyData == Keys.F12)
        {
            _ = ExecuteDesktopAppActionAsync(DesktopAppActionKind.OpenDevTools);
            return true;
        }

        return base.ProcessCmdKey(ref msg, keyData);
    }

    private void ApplyWindowChromeOnHandleCreated()
    {
        DesktopWindowNative.ApplyDwmChrome(Handle, _currentPalette, _isWindowActive);
        DesktopWindowNative.RefreshWindowFrame(Handle);
        SyncMinimumSizeForCurrentDpi();
        SyncTopResizePadding();
    }

    private bool TryHandleWindowChromeMessage(ref Message m)
    {
        switch (m.Msg)
        {
            case DesktopWindowNative.WmNcCalcSize when m.WParam != IntPtr.Zero && m.LParam != IntPtr.Zero:
                HandleNcCalcSize(ref m);
                return true;

            case DesktopWindowNative.WmNcHitTest:
                base.WndProc(ref m);
                HandleNcHitTest(ref m);
                return true;

            case DesktopWindowNative.WmActivate:
                base.WndProc(ref m);
                HandleWindowActivate(m.WParam);
                return true;

            case DesktopWindowNative.WmDpiChanged:
                base.WndProc(ref m);
                SyncMinimumSizeForCurrentDpi();
                SyncTopResizePadding();
                return true;

            default:
                return false;
        }
    }

    private void HandleNcCalcSize(ref Message m)
    {
        var originalParams = Marshal.PtrToStructure<DesktopWindowNative.NcCalcSizeParams>(m.LParam);
        var originalRect = originalParams.Rgrc0;

        // 先交由系统计算标准窗口边框，自动保留左/右/下三边外扩 7px 原生隐形缩放带
        base.WndProc(ref m);

        var calculatedParams = Marshal.PtrToStructure<DesktopWindowNative.NcCalcSizeParams>(m.LParam);
        if (DesktopWindowNative.IsZoomed(Handle))
        {
            var dpi = DesktopWindowNative.GetWindowDpi(Handle, DeviceDpi);
            var (frameX, frameY, paddedBorder) = DesktopWindowNative.GetFrameMetrics(Handle, dpi);
            var autoHideEdges = DesktopWindowNative.DetectAutoHideTaskbarEdges(Handle);
            var insets = DesktopWindowGeometry.ComputeMaximizedClientInsets(frameX, frameY, paddedBorder, autoHideEdges);

            calculatedParams.Rgrc0.Left = originalRect.Left + insets.Left;
            calculatedParams.Rgrc0.Top = originalRect.Top + insets.Top;
            calculatedParams.Rgrc0.Right = originalRect.Right - insets.Right;
            calculatedParams.Rgrc0.Bottom = originalRect.Bottom - insets.Bottom;
        }
        else
        {
            // 非最大化仅回收顶部原生标题栏高度，完整保留左/右/下外扩原生缩放边框
            calculatedParams.Rgrc0.Top = originalRect.Top;
        }

        Marshal.StructureToPtr(calculatedParams, m.LParam, fDeleteOld: false);
        m.Result = IntPtr.Zero;
    }

    private void HandleNcHitTest(ref Message m)
    {
        if (m.Result != (IntPtr)DesktopWindowNative.HtClient || IsWindowMaximized())
        {
            return;
        }

        var screenPoint = DesktopWindowNative.UnpackScreenPoint(m.LParam);
        var clientPoint = PointToClient(screenPoint);
        var dpi = DesktopWindowNative.GetWindowDpi(Handle, DeviceDpi);
        var (frameX, _, paddedBorder) = DesktopWindowNative.GetFrameMetrics(Handle, dpi);
        var topBandHeight = DesktopWindowGeometry.ComputeTopResizeBandHeight(dpi);
        var cornerWidth = DesktopWindowGeometry.ComputeCornerHitWidth(frameX, paddedBorder, dpi);

        var hit = DesktopWindowGeometry.ResolveTopResizeHitTest(
            clientPoint.X,
            clientPoint.Y,
            ClientSize.Width,
            topBandHeight,
            cornerWidth,
            isMaximized: false);
        if (hit != 0)
        {
            m.Result = (IntPtr)hit;
        }
    }

    private void HandleWindowActivate(IntPtr wParam)
    {
        var active = (wParam.ToInt64() & 0xFFFF) != 0;
        if (active == _isWindowActive)
        {
            return;
        }

        _isWindowActive = active;
        DesktopWindowNative.ApplyDwmChrome(Handle, _currentPalette, _isWindowActive);
        PublishWindowStateToFrontend();
    }

    private void OnWindowChromeWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (!DesktopWindowCommandChannel.TryParseAdmittedCommand(
                e.WebMessageAsJson,
                e.Source,
                IsDebugBuild,
                out var command))
        {
            return;
        }

        // 所有 Win32 窗口命令通过 PostMessage / BeginInvoke 异步投递，避免 WebView2 COM 回调重入死锁
        switch (command.Kind)
        {
            case DesktopWindowCommandKind.GetState:
                PublishWindowStateToFrontend();
                break;

            case DesktopWindowCommandKind.Minimize:
                DesktopWindowNative.PostSystemCommand(Handle, DesktopWindowNative.ScMinimize);
                break;

            case DesktopWindowCommandKind.ToggleMaximize:
                var sysCmd = IsWindowMaximized()
                    ? DesktopWindowNative.ScRestore
                    : DesktopWindowNative.ScMaximize;
                DesktopWindowNative.PostSystemCommand(Handle, sysCmd);
                break;

            case DesktopWindowCommandKind.Close:
                DesktopWindowNative.PostSystemCommand(Handle, DesktopWindowNative.ScClose);
                break;

            case DesktopWindowCommandKind.StartDrag:
                BeginInvoke(() =>
                {
                    if (!IsDisposed && IsHandleCreated)
                    {
                        DesktopWindowNative.BeginNativeDrag(Handle);
                    }
                });
                break;

            case DesktopWindowCommandKind.ShowSystemMenu:
                BeginInvoke(() =>
                {
                    if (!IsDisposed && IsHandleCreated)
                    {
                        DesktopWindowNative.ShowSystemMenu(Handle, Cursor.Position, IsWindowMaximized());
                    }
                });
                break;

            case DesktopWindowCommandKind.SyncTheme:
                var nextPalette = DesktopWindowPalette.FromTheme(command.Theme);
                BeginInvoke(() =>
                {
                    if (!IsDisposed)
                    {
                        ApplyThemeChrome(nextPalette, persist: true);
                        PublishWindowStateToFrontend();
                    }
                });
                break;

            case DesktopWindowCommandKind.AppAction:
                BeginInvoke(() => _ = ExecuteDesktopAppActionAsync(command.AppAction));
                break;
        }
    }

    private async Task ExecuteDesktopAppActionAsync(DesktopAppActionKind action)
    {
        if (IsDisposed || _webView.IsDisposed || !_webView2Host.IsInitialized)
        {
            return;
        }

        try
        {
            switch (action)
            {
                case DesktopAppActionKind.ForceReload:
                    await _webView2Host.ForceReloadAsync();
                    break;
                case DesktopAppActionKind.ClearCache:
                    await _webView2Host.ClearCacheAsync();
                    break;
                case DesktopAppActionKind.OpenDevTools when IsDebugBuild:
                    _webView.CoreWebView2?.OpenDevToolsWindow();
                    break;
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[MainForm] 执行桌面工具动作失败 ({action}): {ex.Message}");
        }
    }

    private void ApplySavedOrDefaultWindowBounds(DesktopWindowStateRecord? savedState)
    {
        var primaryWork = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1440, 900);
        var minSize = DesktopWindowGeometry.ComputeMinimumWindowSize(DeviceDpi, primaryWork);
        MinimumSize = minSize;

        if (savedState is { Width: > 0, Height: > 0 })
        {
            var workingAreas = Screen.AllScreens.Select(s => s.WorkingArea).ToArray();
            var savedRect = new Rectangle(savedState.X, savedState.Y, savedState.Width, savedState.Height);
            var candidateWork = workingAreas.Length > 0
                ? Screen.FromRectangle(savedRect).WorkingArea
                : primaryWork;
            var candidateMinSize = DesktopWindowGeometry.ComputeMinimumWindowSize(DeviceDpi, candidateWork);

            var restored = DesktopWindowGeometry.ResolveRestoredBounds(
                savedRect,
                workingAreas,
                primaryWork,
                candidateMinSize);

            var resolvedWork = workingAreas.Length > 0
                ? Screen.FromRectangle(restored).WorkingArea
                : primaryWork;
            var resolvedMinSize = DesktopWindowGeometry.ComputeMinimumWindowSize(DeviceDpi, resolvedWork);
            MinimumSize = resolvedMinSize;
            _lastMonitorWorkingArea = resolvedWork;

            StartPosition = FormStartPosition.Manual;
            Bounds = restored;
            _lastNormalBounds = restored;
            if (savedState.IsMaximized)
            {
                WindowState = FormWindowState.Maximized;
                _lastReportedMaximized = true;
            }
        }
        else
        {
            var initialSize = DesktopWindowGeometry.ComputeDefaultInitialSize(DeviceDpi, primaryWork);
            _lastMonitorWorkingArea = primaryWork;
            ClientSize = initialSize;
            StartPosition = FormStartPosition.CenterScreen;
            _lastNormalBounds = new Rectangle(Location, Size);
        }

        _isWindowStateInitialized = true;
    }

    private void ApplyThemeChrome(DesktopWindowPalette palette, bool persist)
    {
        _currentPalette = palette;
        BackColor = palette.TitleBarBackColor;
        _webView2Host.ApplyThemePalette(palette);

        if (IsHandleCreated)
        {
            DesktopWindowNative.ApplyDwmChrome(Handle, palette, _isWindowActive);
        }

        if (persist)
        {
            PersistWindowState();
        }
    }

    private void SyncMinimumSizeForCurrentDpi()
    {
        var dpi = DesktopWindowNative.GetWindowDpi(Handle, DeviceDpi);
        var workingArea = IsHandleCreated
            ? Screen.FromHandle(Handle).WorkingArea
            : Screen.PrimaryScreen?.WorkingArea;
        if (workingArea.HasValue)
        {
            _lastMonitorWorkingArea = workingArea.Value;
        }

        MinimumSize = DesktopWindowGeometry.ComputeMinimumWindowSize(dpi, workingArea);
    }

    private void SyncMinimumSizeIfMonitorChanged()
    {
        if (!_isWindowStateInitialized || !IsHandleCreated)
        {
            return;
        }

        var currentWork = Screen.FromHandle(Handle).WorkingArea;
        if (currentWork != _lastMonitorWorkingArea)
        {
            SyncMinimumSizeForCurrentDpi();
        }
    }

    private void SyncTopResizePadding()
    {
        var targetTop = IsWindowMaximized()
            ? 0
            : DesktopWindowGeometry.ComputeTopResizeBandHeight(
                IsHandleCreated ? DesktopWindowNative.GetWindowDpi(Handle, DeviceDpi) : DeviceDpi);

        if (Padding.Top != targetTop || Padding.Left != 0 || Padding.Right != 0 || Padding.Bottom != 0)
        {
            Padding = new Padding(0, targetTop, 0, 0);
        }
    }

    private void CaptureNormalBoundsIfRestored()
    {
        if (!_isWindowStateInitialized || WindowState != FormWindowState.Normal)
        {
            return;
        }

        if (Bounds.Width > 0 && Bounds.Height > 0)
        {
            _lastNormalBounds = Bounds;
        }
    }

    private bool IsWindowMaximized()
    {
        if (WindowState == FormWindowState.Maximized)
        {
            return true;
        }

        return IsHandleCreated && DesktopWindowNative.IsZoomed(Handle);
    }

    private void PublishWindowStateToFrontend()
    {
        if (!_webView2Host.IsInitialized)
        {
            return;
        }

        var snapshot = new DesktopWindowStateSnapshot(
            IsMaximized: IsWindowMaximized(),
            IsActive: _isWindowActive,
            Theme: _currentPalette.Theme,
            IsDebug: IsDebugBuild,
            SupportsNativeDragRegion: _webView2Host.SupportsNativeDragRegion);

        _webView2Host.PostRawWebMessageJson(
            DesktopWindowCommandChannel.SerializeStateChangedMessage(snapshot));
    }

    private void PersistWindowState()
    {
        if (!_isWindowStateInitialized)
        {
            return;
        }

        var normalBounds = WindowState == FormWindowState.Normal && Bounds.Width > 0 && Bounds.Height > 0
            ? Bounds
            : _lastNormalBounds;
        if (normalBounds.Width <= 0 || normalBounds.Height <= 0)
        {
            return;
        }

        _windowStateStore.Save(new DesktopWindowStateRecord
        {
            X = normalBounds.X,
            Y = normalBounds.Y,
            Width = normalBounds.Width,
            Height = normalBounds.Height,
            IsMaximized = IsWindowMaximized(),
            Theme = _currentPalette.Theme
        });
    }
}
