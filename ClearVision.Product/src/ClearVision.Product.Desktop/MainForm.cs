// MainForm.cs
// 主窗体生命周期、WebView2 集成与关闭协调。

using System.Diagnostics;
using System.Text.Json;
using System.Windows.Forms;
using ClearVision.Product.Desktop.Configuration;
using ClearVision.Product.Desktop.Triggers;
using ClearVision.Product.Desktop.WindowChrome;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Web.WebView2.WinForms;

namespace ClearVision.Product.Desktop;

/// <summary>
/// 主窗体，基于保留式 Win32 DWM 无边框帧集成 WebView2 控件。
/// </summary>
public partial class MainForm : Form
{
#if DEBUG
    private const bool IsDebugBuild = true;
#else
    private const bool IsDebugBuild = false;
#endif

    private readonly WebView2 _webView;
    private readonly WebView2Host _webView2Host;
    private readonly Handlers.WebMessageHandler? _messageHandler;
    private readonly EnterPhotoelectricTriggerInputService? _triggerInputService;
    private readonly DesktopWindowStateStore _windowStateStore = new();

    private DesktopWindowPalette _currentPalette = DesktopWindowPalette.Light;
    private Rectangle _lastNormalBounds;
    private Rectangle _lastMonitorWorkingArea;
    private bool _isWindowActive = true;
    private bool _lastReportedMaximized;
    private bool _isWindowStateInitialized;
    private bool _windowChromeSubscribed;
    private bool _allowClose;
    private bool _closingInProgress;
    private bool _disposedWebViewHost;

    public MainForm()
    {
        InitializeComponent();

        // 创建 WebView2 控件
        _webView = new WebView2
        {
            Dock = DockStyle.Fill
        };
        Controls.Add(_webView);

        // 创建 WebView2 宿主
        _messageHandler = Program.ServiceProvider?.GetService<Handlers.WebMessageHandler>();
        _triggerInputService = Program.ServiceProvider?.GetService<EnterPhotoelectricTriggerInputService>();
        var studioOptions = Program.ServiceProvider?.GetService<IOptions<StudioOptions>>()?.Value
            ?? new StudioOptions();
        _webView2Host = new WebView2Host(_webView, studioOptions);

        InitializeWindowChrome();

        // 窗体加载与关闭协调
        Load += MainForm_Load;
        FormClosing += MainForm_FormClosing;
    }

    private async void MainForm_Load(object? sender, EventArgs e)
    {
        try
        {
            await _webView2Host.InitializeAsync();
            _webView2Host.ApplyThemePalette(_currentPalette);

            if (_webView.CoreWebView2 != null)
            {
                _webView.CoreWebView2.WebMessageReceived += OnWindowChromeWebMessageReceived;
                _windowChromeSubscribed = true;
                _messageHandler?.Initialize(_webView);
                PublishWindowStateToFrontend();
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"WebView2 初始化失败: {ex.Message}",
                "错误",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        _triggerInputService?.AttachWindow(Handle);
        ApplyWindowChromeOnHandleCreated();
    }

    protected override void WndProc(ref Message m)
    {
        _triggerInputService?.HandleWindowMessage(m.Msg, m.LParam);

        if (TryHandleWindowChromeMessage(ref m))
        {
            return;
        }

        base.WndProc(ref m);
    }

    private async void MainForm_FormClosing(object? sender, FormClosingEventArgs e)
    {
        if (_allowClose)
        {
            PersistWindowState();
            await DisposeWebViewHostAsync();
            return;
        }

        if (_closingInProgress)
        {
            e.Cancel = true;
            return;
        }

        e.Cancel = true;
        _closingInProgress = true;

        try
        {
            var timeout = e.CloseReason == CloseReason.WindowsShutDown
                ? TimeSpan.FromSeconds(2)
                : TimeSpan.FromSeconds(5);
            var unsavedCheck = await CheckUnsavedChangesBeforeCloseAsync(timeout);
            if (unsavedCheck.HasUnsavedChanges && e.CloseReason != CloseReason.WindowsShutDown)
            {
                var prompt = string.IsNullOrWhiteSpace(unsavedCheck.Message)
                    ? "当前工程或 AI 工作区存在未保存修改，仍要退出吗？"
                    : unsavedCheck.Message;
                var choice = MessageBox.Show(
                    prompt,
                    "ClearVision",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Warning,
                    MessageBoxDefaultButton.Button2);
                if (choice != DialogResult.Yes)
                {
                    _closingInProgress = false;
                    return;
                }
            }

            var flushed = await FlushWorkspaceBeforeCloseAsync(timeout);
            if (!flushed && e.CloseReason != CloseReason.WindowsShutDown)
            {
                var choice = MessageBox.Show(
                    "Plan 修改尚未保存，仍要退出吗？",
                    "ClearVision",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Warning,
                    MessageBoxDefaultButton.Button2);
                if (choice != DialogResult.Yes)
                {
                    _closingInProgress = false;
                    return;
                }
            }

            _allowClose = true;
            BeginInvoke(new Action(Close));
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[MainForm] Shutdown coordination failed: {ex}");
            var choice = MessageBox.Show(
                "Plan 修改尚未保存，仍要退出吗？",
                "ClearVision",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2);
            if (choice == DialogResult.Yes)
            {
                _allowClose = true;
                BeginInvoke(new Action(Close));
                return;
            }

            _closingInProgress = false;
        }
    }

    private async Task<UnsavedChangesCheckResult> CheckUnsavedChangesBeforeCloseAsync(TimeSpan timeout)
    {
        try
        {
            var rawResult = await ExecuteScriptWithTimeoutAsync(
                BuildUnsavedChangesCheckScript(),
                timeout);
            return ParseUnsavedChangesCheckResult(rawResult);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[MainForm] Unsaved changes check failed: {ex}");
            return new UnsavedChangesCheckResult(false, null);
        }
    }

    internal static string BuildUnsavedChangesCheckScript()
    {
        return """
            (() => {
                try {
                    const checker = window.__clearVisionCheckUnsavedChanges;
                    if (typeof checker !== 'function') {
                        return { hasUnsavedChanges: false, reason: '' };
                    }

                    const result = checker();
                    if (typeof result === 'boolean') {
                        return { hasUnsavedChanges: result, reason: '' };
                    }

                    if (result && typeof result === 'object') {
                        const dirty = Boolean(result.hasUnsavedChanges ?? result.hasUnsaved ?? result.dirty);
                        const reason = typeof result.reason === 'string'
                            ? result.reason
                            : typeof result.message === 'string'
                                ? result.message
                                : '';
                        return { hasUnsavedChanges: dirty, reason };
                    }

                    return { hasUnsavedChanges: false, reason: '' };
                } catch {
                    return { hasUnsavedChanges: false, reason: '' };
                }
            })()
            """;
    }

    internal static UnsavedChangesCheckResult ParseUnsavedChangesCheckResult(string? rawScriptResult)
    {
        if (string.IsNullOrWhiteSpace(rawScriptResult) ||
            string.Equals(rawScriptResult.Trim(), "null", StringComparison.OrdinalIgnoreCase))
        {
            return new UnsavedChangesCheckResult(false, null);
        }

        try
        {
            using var document = JsonDocument.Parse(rawScriptResult);
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.True)
            {
                return new UnsavedChangesCheckResult(true, null);
            }

            if (root.ValueKind == JsonValueKind.Object)
            {
                var hasUnsaved = root.TryGetProperty("hasUnsavedChanges", out var flagEl) &&
                                 flagEl.ValueKind == JsonValueKind.True;
                var reason = root.TryGetProperty("reason", out var reasonEl) &&
                             reasonEl.ValueKind == JsonValueKind.String
                    ? reasonEl.GetString()
                    : null;
                return new UnsavedChangesCheckResult(hasUnsaved, string.IsNullOrWhiteSpace(reason) ? null : reason.Trim());
            }
        }
        catch (JsonException)
        {
        }

        return new UnsavedChangesCheckResult(false, null);
    }

    internal readonly record struct UnsavedChangesCheckResult(bool HasUnsavedChanges, string? Message);

    private async Task<bool> FlushWorkspaceBeforeCloseAsync(TimeSpan timeout)
    {
        try
        {
            var stopwatch = Stopwatch.StartNew();
            var operationId = Guid.NewGuid().ToString("N");
            var startResult = await ExecuteScriptWithTimeoutAsync(
                BuildAiWorkspaceFlushStartScript(operationId, "host_close"),
                timeout);
            if (!ParseBooleanScriptResult(startResult))
            {
                return false;
            }

            while (stopwatch.Elapsed < timeout)
            {
                var remaining = timeout - stopwatch.Elapsed;
                var rawStatus = await ExecuteScriptWithTimeoutAsync(
                    BuildAiWorkspaceFlushStatusScript(operationId),
                    remaining);
                var status = ParseAiWorkspaceFlushStatus(rawStatus);
                if (status.IsTerminal)
                {
                    return status.Succeeded;
                }

                var delay = TimeSpan.FromMilliseconds(Math.Min(
                    50,
                    Math.Max(1, (timeout - stopwatch.Elapsed).TotalMilliseconds)));
                await Task.Delay(delay);
            }

            return false;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[MainForm] AI workspace flush before close failed: {ex}");
            return false;
        }
    }

    private async Task<string?> ExecuteScriptWithTimeoutAsync(string script, TimeSpan timeout)
    {
        if (timeout <= TimeSpan.Zero)
        {
            return null;
        }

        var scriptTask = _webView2Host.ExecuteScriptAsync(script);
        var completed = await Task.WhenAny(scriptTask, Task.Delay(timeout));
        return completed == scriptTask
            ? await scriptTask
            : null;
    }

    internal static string BuildAiWorkspaceFlushStartScript(string operationId, string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        var operationIdJson = JsonSerializer.Serialize(operationId);
        var reasonJson = JsonSerializer.Serialize(string.IsNullOrWhiteSpace(reason) ? "host_close" : reason);
        return $$"""
            (() => {
                const operationId = {{operationIdJson}};
                const reason = {{reasonJson}};
                const storeName = '__clearVisionAiWorkspaceFlushResults';
                const store = window[storeName] || (window[storeName] = {});
                store[operationId] = { status: 'pending', value: false, error: '', startedAt: Date.now() };
                try {
                    const flush = window.__clearVisionFlushAiPanelWorkspace;
                    if (typeof flush !== 'function') {
                        store[operationId] = {
                            status: 'completed',
                            value: true,
                            error: '',
                            startedAt: Date.now()
                        };
                        return true;
                    }

                    Promise.resolve(flush(reason))
                        .then(value => {
                            store[operationId] = {
                                status: 'completed',
                                value: value === true,
                                error: '',
                                startedAt: Date.now()
                            };
                        })
                        .catch(error => {
                            store[operationId] = {
                                status: 'failed',
                                value: false,
                                error: String(error && (error.message || error) || 'unknown'),
                                startedAt: Date.now()
                            };
                        });
                    return true;
                } catch (error) {
                    store[operationId] = {
                        status: 'failed',
                        value: false,
                        error: String(error && (error.message || error) || 'unknown'),
                        startedAt: Date.now()
                    };
                    return false;
                }
            })()
            """;
    }

    internal static string BuildAiWorkspaceFlushStatusScript(string operationId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        var operationIdJson = JsonSerializer.Serialize(operationId);
        return $$"""
            (() => {
                const operationId = {{operationIdJson}};
                const store = window.__clearVisionAiWorkspaceFlushResults || {};
                const state = store[operationId] || { status: 'missing', value: false, error: '' };
                if (state.status === 'completed' || state.status === 'failed' || state.status === 'missing') {
                    delete store[operationId];
                }
                return state;
            })()
            """;
    }

    internal static bool ParseBooleanScriptResult(string? rawResult)
    {
        if (string.IsNullOrWhiteSpace(rawResult))
        {
            return false;
        }

        try
        {
            return JsonSerializer.Deserialize<bool>(rawResult);
        }
        catch (JsonException)
        {
            return string.Equals(rawResult.Trim(), "true", StringComparison.OrdinalIgnoreCase);
        }
    }

    internal static AiWorkspaceFlushStatus ParseAiWorkspaceFlushStatus(string? rawResult)
    {
        if (string.IsNullOrWhiteSpace(rawResult))
        {
            return AiWorkspaceFlushStatus.Failed;
        }

        try
        {
            using var document = JsonDocument.Parse(rawResult);
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.True)
            {
                return AiWorkspaceFlushStatus.Success;
            }

            if (root.ValueKind == JsonValueKind.False)
            {
                return AiWorkspaceFlushStatus.Failed;
            }

            if (root.ValueKind != JsonValueKind.Object)
            {
                return AiWorkspaceFlushStatus.Failed;
            }

            var status = root.TryGetProperty("status", out var statusElement)
                ? statusElement.GetString()
                : string.Empty;
            status = status?.Trim().ToLowerInvariant();
            if (status == "pending")
            {
                return AiWorkspaceFlushStatus.Pending;
            }

            if (status == "completed")
            {
                var succeeded = root.TryGetProperty("value", out var valueElement) &&
                    valueElement.ValueKind == JsonValueKind.True;
                return succeeded
                    ? AiWorkspaceFlushStatus.Success
                    : AiWorkspaceFlushStatus.Failed;
            }

            return AiWorkspaceFlushStatus.Failed;
        }
        catch (JsonException)
        {
            return AiWorkspaceFlushStatus.Failed;
        }
    }

    internal readonly record struct AiWorkspaceFlushStatus(bool IsTerminal, bool Succeeded)
    {
        public static AiWorkspaceFlushStatus Pending { get; } = new(false, false);
        public static AiWorkspaceFlushStatus Success { get; } = new(true, true);
        public static AiWorkspaceFlushStatus Failed { get; } = new(true, false);
    }

    private async Task DisposeWebViewHostAsync()
    {
        if (_disposedWebViewHost)
        {
            return;
        }

        _disposedWebViewHost = true;
        try
        {
            if (_windowChromeSubscribed && _webView.CoreWebView2 != null)
            {
                _webView.CoreWebView2.WebMessageReceived -= OnWindowChromeWebMessageReceived;
                _windowChromeSubscribed = false;
            }

            _messageHandler?.Dispose();
            await _webView2Host.DisposeAsync();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[MainForm] Shutdown cleanup failed: {ex}");
        }
    }

    private void InitializeComponent()
    {
        SuspendLayout();
        //
        // MainForm
        //
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(1440, 880);
        DoubleBuffered = true;
        FormBorderStyle = FormBorderStyle.Sizable;
        Name = "MainForm";
        StartPosition = FormStartPosition.CenterScreen;
        Text = "ClearVision";
        ResumeLayout(false);
    }
}
