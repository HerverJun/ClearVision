using System.Drawing;
using System.Text.Json;
using ClearVision.Product.Core.Events;
using ClearVision.Product.Core.Interfaces;
using ClearVision.Product.Desktop.Handlers;
using ClearVision.Product.Desktop.WindowChrome;
using ClearVision.Product.Infrastructure.Services;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace ClearVision.Product.Desktop.Tests;

[TestClassification(TestDomain.Desktop, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "desktop")]
public class DesktopWindowChromeTests
{
    [Theory]
    [InlineData(96, 4)]
    [InlineData(144, 6)]
    [InlineData(192, 8)]
    public void ComputeTopResizeBandHeight_ShouldScaleWithDpi(int dpi, int expected)
    {
        DesktopWindowGeometry.ComputeTopResizeBandHeight(dpi).Should().Be(expected);
    }

    [Fact]
    public void ComputeMinimumWindowSize_ShouldClampToMonitorWorkingAreaOnHighScaleSmallDisplays()
    {
        // 1366x768 @ 125% (120 DPI) 扣除任务栏后工作区约 1366x718；未钳位时会算出 1300x800 超出屏幕高度
        var compactWork = new Rectangle(0, 0, 1366, 718);
        var compactMin = DesktopWindowGeometry.ComputeMinimumWindowSize(120, compactWork);
        compactMin.Width.Should().BeLessThanOrEqualTo(compactWork.Width);
        compactMin.Height.Should().BeLessThanOrEqualTo(compactWork.Height);
        compactMin.Height.Should().BeLessThan(718);

        // 1920x1040 @ 100% (96 DPI) 保持标准 1040x640 最小尺寸
        var standardMin = DesktopWindowGeometry.ComputeMinimumWindowSize(96, new Rectangle(0, 0, 1920, 1040));
        standardMin.Should().Be(new Size(1040, 640));
    }

    [Theory]
    [InlineData(2, 1, 1200, 4, 14, false, DesktopWindowGeometry.HtTopLeft)]
    [InlineData(1195, 2, 1200, 4, 14, false, DesktopWindowGeometry.HtTopRight)]
    [InlineData(600, 3, 1200, 4, 14, false, DesktopWindowGeometry.HtTop)]
    [InlineData(600, 4, 1200, 4, 14, false, 0)]
    [InlineData(600, 1, 1200, 4, 14, true, 0)]
    public void ResolveTopResizeHitTest_ShouldClassifyCornersEdgesAndMaximizedState(
        int clientX,
        int clientY,
        int clientWidth,
        int topBandHeight,
        int cornerWidth,
        bool isMaximized,
        int expectedHit)
    {
        var hit = DesktopWindowGeometry.ResolveTopResizeHitTest(
            clientX,
            clientY,
            clientWidth,
            topBandHeight,
            cornerWidth,
            isMaximized);

        hit.Should().Be(expectedHit);
    }

    [Fact]
    public void ComputeMaximizedClientInsets_ShouldCompensateStandardFrameAndAutoHideTaskbar()
    {
        var standard = DesktopWindowGeometry.ComputeMaximizedClientInsets(4, 4, 4, AutoHideTaskbarEdges.None);
        standard.Should().Be(new DesktopWindowInsets(8, 8, 8, 8));

        var autoHideBottom = DesktopWindowGeometry.ComputeMaximizedClientInsets(4, 4, 4, AutoHideTaskbarEdges.Bottom);
        autoHideBottom.Should().Be(new DesktopWindowInsets(8, 8, 8, 10));

        var autoHideLeft = DesktopWindowGeometry.ComputeMaximizedClientInsets(5, 5, 4, AutoHideTaskbarEdges.Left, autoHideReservePx: 3);
        autoHideLeft.Should().Be(new DesktopWindowInsets(12, 9, 9, 9));
    }

    [Fact]
    public void ResolveRestoredBounds_ShouldFallbackToPrimaryScreenWhenSavedMonitorIsDisconnected()
    {
        var primary = new Rectangle(0, 0, 1920, 1040);
        var savedOnRemovedSecondary = new Rectangle(2100, 100, 1400, 860);

        var resolved = DesktopWindowGeometry.ResolveRestoredBounds(
            savedOnRemovedSecondary,
            [primary],
            primary,
            new Size(1040, 640));

        resolved.Width.Should().Be(1440);
        resolved.Height.Should().Be(880);
        primary.Contains(resolved).Should().BeTrue();
    }

    [Fact]
    public void ResolveRestoredBounds_ShouldPreserveValidMultiMonitorPlacement()
    {
        var primary = new Rectangle(0, 0, 1920, 1040);
        var secondary = new Rectangle(1920, 0, 1920, 1040);
        var saved = new Rectangle(2020, 80, 1360, 820);

        var resolved = DesktopWindowGeometry.ResolveRestoredBounds(
            saved,
            [primary, secondary],
            primary,
            new Size(1040, 640));

        resolved.Should().Be(saved);
    }

    [Fact]
    public void DesktopWindowStateStore_ShouldPersistAndHandleCorruptedJsonGracefully()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"cv-window-state-{Guid.NewGuid():N}.json");
        try
        {
            var store = new DesktopWindowStateStore(tempFile);
            store.Load().Should().BeNull();

            store.Save(new DesktopWindowStateRecord
            {
                X = 120,
                Y = 90,
                Width = 1480,
                Height = 900,
                IsMaximized = true,
                Theme = "DARK"
            });

            var loaded = store.Load();
            loaded.Should().NotBeNull();
            loaded!.X.Should().Be(120);
            loaded.Y.Should().Be(90);
            loaded.Width.Should().Be(1480);
            loaded.Height.Should().Be(900);
            loaded.IsMaximized.Should().BeTrue();
            loaded.Theme.Should().Be("dark");

            File.WriteAllText(tempFile, "{ invalid json");
            store.Load().Should().BeNull();
        }
        finally
        {
            if (File.Exists(tempFile))
            {
                File.Delete(tempFile);
            }
        }
    }

    [Theory]
    [InlineData("{\"messageType\":\"desktopWindow:minimize\"}", "https://app.local/app/index.html", false, true, nameof(DesktopWindowCommandKind.Minimize))]
    [InlineData("{\"messageType\":\"desktopWindow:toggleMaximize\"}", "https://app.local/app/index.html", false, true, nameof(DesktopWindowCommandKind.ToggleMaximize))]
    [InlineData("{\"messageType\":\"desktopWindow:close\"}", "https://app.local/app/index.html", false, true, nameof(DesktopWindowCommandKind.Close))]
    [InlineData("{\"messageType\":\"desktopWindow:syncTheme\",\"payload\":{\"theme\":\"dark\"}}", "https://app.local/app/index.html", false, true, nameof(DesktopWindowCommandKind.SyncTheme))]
    [InlineData("{\"messageType\":\"desktopWindow:appAction\",\"payload\":{\"action\":\"forceReload\"}}", "https://app.local/app/index.html", false, true, nameof(DesktopWindowCommandKind.AppAction))]
    [InlineData("{\"messageType\":\"desktopWindow:appAction\",\"payload\":{\"action\":\"openDevTools\"}}", "https://app.local/app/index.html", true, true, nameof(DesktopWindowCommandKind.AppAction))]
    [InlineData("{\"messageType\":\"desktopWindow:appAction\",\"payload\":{\"action\":\"openDevTools\"}}", "https://app.local/app/index.html", false, false, nameof(DesktopWindowCommandKind.None))]
    [InlineData("{\"messageType\":\"desktopWindow:close\"}", "https://evil.example/app/index.html", true, false, nameof(DesktopWindowCommandKind.None))]
    [InlineData("{\"messageType\":\"desktopWindow:unknown\"}", "https://app.local/app/index.html", true, false, nameof(DesktopWindowCommandKind.None))]
    public void TryParseAdmittedCommand_ShouldEnforceTrustedOriginAndWhitelist(
        string json,
        string source,
        bool isDebugBuild,
        bool expectedAllowed,
        string expectedKindName)
    {
        var allowed = DesktopWindowCommandChannel.TryParseAdmittedCommand(json, source, isDebugBuild, out var command);

        allowed.Should().Be(expectedAllowed);
        if (expectedAllowed)
        {
            command.Kind.ToString().Should().Be(expectedKindName);
        }
    }

    [Fact]
    public async Task WebMessageHandler_ShouldPassThroughTrustedWindowCommandsWithoutRejection()
    {
        var services = new ServiceCollection();
        using var provider = services.BuildServiceProvider();
        var handler = new WebMessageHandler(
            provider.GetRequiredService<IServiceScopeFactory>(),
            new OperatorFactory(),
            Substitute.For<IInspectionEventBus>(),
            NullLogger<WebMessageHandler>.Instance,
            NullLoggerFactory.Instance);

        var trustedResponse = await handler.DispatchWebMessageAsync(
            "{\"messageType\":\"desktopWindow:minimize\"}",
            "https://app.local/app/index.html");
        trustedResponse.Success.Should().BeTrue();

        var untrustedResponse = await handler.DispatchWebMessageAsync(
            "{\"messageType\":\"desktopWindow:minimize\"}",
            "https://evil.example/app/index.html");
        untrustedResponse.Success.Should().BeFalse();
        using var doc = JsonDocument.Parse(untrustedResponse.Data!);
        doc.RootElement.GetProperty("code").GetString().Should().Be("forbidden");
    }

    [Fact]
    public void BuildStartupInjectionScript_ShouldExposeFrozenDesktopChromeMetadata()
    {
        var script = WebView2Host.BuildStartupInjectionScript(
            apiBaseUrl: "http://localhost:5000/api",
            cssVersion: "123",
            supportsNativeDragRegion: true,
            isDebugBuild: true);

        script.Should().Contain("\"desktopChrome\":{\"enabled\":true,\"supportsNativeDragRegion\":true,\"isDebug\":true}");
        script.Should().Contain("Object.defineProperty(startup, 'desktopChrome'");
    }

    [Fact]
    public void EmbeddedApplicationIcon_ShouldBeValidMultiResolutionIcoResource()
    {
        using var stream = typeof(MainForm).Assembly
            .GetManifestResourceStream("ClearVision.Product.Desktop.Assets.ClearVision.ico");

        stream.Should().NotBeNull("Desktop 主程序集必须嵌入高清多分辨率应用图标以兼容单文件发布");

        using var reader = new BinaryReader(stream!);
        var reserved = reader.ReadUInt16();
        var imageType = reader.ReadUInt16();
        var frameCount = reader.ReadUInt16();

        reserved.Should().Be(0);
        imageType.Should().Be(1); // ICON
        frameCount.Should().BeGreaterThanOrEqualTo(7);
    }
}
