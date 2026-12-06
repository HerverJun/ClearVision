using ClearVision.Product.Desktop.Configuration;

namespace ClearVision.Product.Desktop;

internal enum StudioStartupPageKind
{
    Legacy,
    StudioFrontendPreview,
    Welcome
}

internal sealed record StudioStartupPageDecision(
    StudioStartupPageKind Kind,
    string? PagePath,
    string? RequiredFilePath,
    string? DiagnosticMessage)
{
    public bool IsNavigable => Kind is StudioStartupPageKind.Legacy or StudioStartupPageKind.StudioFrontendPreview;
}

internal static class StudioStartupPageResolver
{
    public const string LegacyPagePath = "/index.html";
    public const string StudioFrontendPreviewPagePath = "/app/index.html";
    public const string StudioFrontendPreviewEnvVar = "CLEARVISION_STUDIO_FRONTEND";

    public static StudioStartupPageDecision Resolve(
        StudioOptions options,
        string? baseDirectory = null,
        string? legacyWebRoot = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (ShouldUseStudioFrontendPreview(options))
        {
            var previewDecision = TryResolveStudioFrontendPreview(baseDirectory, legacyWebRoot);
            if (previewDecision != null)
            {
                return previewDecision;
            }
        }

        return ResolveLegacy(baseDirectory, legacyWebRoot);
    }

    public static bool ShouldUseStudioFrontendPreview(StudioOptions options)
    {
        var envValue = Environment.GetEnvironmentVariable(StudioFrontendPreviewEnvVar);
        if (!string.IsNullOrWhiteSpace(envValue))
        {
            if (string.Equals(envValue, "1", StringComparison.OrdinalIgnoreCase)
                || string.Equals(envValue, "true", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (string.Equals(envValue, "0", StringComparison.OrdinalIgnoreCase)
                || string.Equals(envValue, "false", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return options.StudioFrontendPreviewEnabled;
    }

    public static StudioStartupPageDecision? TryResolveStudioFrontendPreview(
        string? baseDirectory = null,
        string? legacyWebRoot = null)
    {
        var root = legacyWebRoot ?? DesktopWebRootResolver.Resolve(baseDirectory);
        var previewIndexPath = Path.Combine(root, "app", "index.html");
        if (!File.Exists(previewIndexPath))
        {
            return null;
        }

        return new StudioStartupPageDecision(
            StudioStartupPageKind.StudioFrontendPreview,
            StudioFrontendPreviewPagePath,
            previewIndexPath,
            DiagnosticMessage: null);
    }

    public static Uri CreateInitialPageUri(int webPort, StudioStartupPageDecision decision)
    {
        if (webPort < 1 || webPort > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(webPort), "Web port must be between 1 and 65535.");
        }

        ArgumentNullException.ThrowIfNull(decision);
        if (!decision.IsNavigable || string.IsNullOrWhiteSpace(decision.PagePath))
        {
            throw new InvalidOperationException(decision.DiagnosticMessage ?? "Startup page is not navigable.");
        }

        return new Uri($"https://app.local{decision.PagePath}");
    }

    public static StudioStartupPageDecision ResolveLegacy(
        string? baseDirectory = null,
        string? legacyWebRoot = null)
    {
        var root = legacyWebRoot ?? DesktopWebRootResolver.Resolve(baseDirectory);
        var indexPath = Path.Combine(root, "index.html");
        if (File.Exists(indexPath))
        {
            return new StudioStartupPageDecision(
                StudioStartupPageKind.Legacy,
                LegacyPagePath,
                indexPath,
                DiagnosticMessage: null);
        }

        return new StudioStartupPageDecision(
            StudioStartupPageKind.Welcome,
            PagePath: null,
            indexPath,
            $"未找到旧前端入口文件：{indexPath}");
    }
}
