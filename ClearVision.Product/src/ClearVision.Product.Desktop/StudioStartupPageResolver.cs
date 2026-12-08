using ClearVision.Product.Desktop.Configuration;

namespace ClearVision.Product.Desktop;

internal enum StudioStartupPageKind
{
    StudioFrontend,
    Welcome
}

internal sealed record StudioStartupPageDecision(
    StudioStartupPageKind Kind,
    string? PagePath,
    string? RequiredFilePath,
    string? DiagnosticMessage)
{
    public bool IsNavigable => Kind == StudioStartupPageKind.StudioFrontend;
}

internal static class StudioStartupPageResolver
{
    public const string StudioFrontendPagePath = "/app/index.html";

    public static StudioStartupPageDecision Resolve(
        StudioOptions options,
        string? baseDirectory = null,
        string? webRoot = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        var root = webRoot ?? DesktopWebRootResolver.Resolve(baseDirectory);
        var studioIndexPath = Path.Combine(root, "app", "index.html");
        if (File.Exists(studioIndexPath))
        {
            return new StudioStartupPageDecision(
                StudioStartupPageKind.StudioFrontend,
                StudioFrontendPagePath,
                studioIndexPath,
                DiagnosticMessage: null);
        }

        return new StudioStartupPageDecision(
            StudioStartupPageKind.Welcome,
            PagePath: null,
            studioIndexPath,
            $"未找到 Studio 前端入口文件：{studioIndexPath}");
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
}
