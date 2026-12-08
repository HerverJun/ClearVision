namespace ClearVision.Product.Desktop;

internal static class DesktopWebRootResolver
{
#if DEBUG
    private const bool DefaultPreferProjectSource = true;
#else
    private const bool DefaultPreferProjectSource = false;
#endif

    public static string Resolve(
        string? baseDirectory = null,
        bool preferProjectSource = DefaultPreferProjectSource)
    {
        var normalizedBaseDirectory = Path.GetFullPath(
            string.IsNullOrWhiteSpace(baseDirectory)
                ? AppContext.BaseDirectory
                : baseDirectory);

        if (preferProjectSource &&
            TryFindProjectWwwRoot(normalizedBaseDirectory, out var projectWwwRoot))
        {
            return projectWwwRoot;
        }

        return Path.GetFullPath(Path.Combine(normalizedBaseDirectory, "wwwroot"));
    }

    private static bool TryFindProjectWwwRoot(string baseDirectory, out string wwwRoot)
    {
        var current = new DirectoryInfo(baseDirectory);
        while (current != null)
        {
            var projectFile = Path.Combine(current.FullName, "ClearVision.Product.Desktop.csproj");
            var candidateWwwRoot = Path.Combine(current.FullName, "wwwroot");
            var studioIndexFile = Path.Combine(candidateWwwRoot, "app", "index.html");

            if (File.Exists(projectFile) && File.Exists(studioIndexFile))
            {
                wwwRoot = Path.GetFullPath(candidateWwwRoot);
                return true;
            }

            current = current.Parent;
        }

        wwwRoot = string.Empty;
        return false;
    }
}
