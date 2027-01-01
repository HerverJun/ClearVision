using System.Globalization;
using ClearVision.Product.Application.Services;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Interfaces;

namespace ClearVision.Product.Infrastructure.Services;

public sealed class InspectionResultImageResolver : IInspectionResultImageResolver
{
    private static readonly string[] SupportedExtensions = [".jpg", ".jpeg", ".png", ".bmp", ".bin"];

    private readonly IConfigurationService _configurationService;

    public InspectionResultImageResolver(IConfigurationService configurationService)
    {
        _configurationService = configurationService ?? throw new ArgumentNullException(nameof(configurationService));
    }

    public async Task<ResolvedInspectionResultImage?> ResolveAsync(
        InspectionResult result,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(result);
        cancellationToken.ThrowIfCancellationRequested();

        var configuredPath = _configurationService.GetCurrent()?.Storage?.ImageSavePath;
        var candidateRoots = ExpandManagedRoots(InspectionImagePersistencePaths.ResolveImageSaveRoots(configuredPath));
        if (candidateRoots.Count == 0)
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(result.SavedImagePath))
        {
            var resolvedFromSavedPath = await TryReadBySavedPathAsync(
                candidateRoots,
                result.SavedImagePath,
                cancellationToken);
            if (resolvedFromSavedPath != null)
            {
                return resolvedFromSavedPath;
            }
        }

        return await TryReadByDeterministicFallbackAsync(candidateRoots, result, cancellationToken);
    }

    private static async Task<ResolvedInspectionResultImage?> TryReadBySavedPathAsync(
        IReadOnlyList<string> allowedRoots,
        string savedImagePath,
        CancellationToken cancellationToken)
    {
        var trimmed = savedImagePath.Trim();
        if (Path.IsPathRooted(trimmed))
        {
            var fullPath = Path.GetFullPath(trimmed);
            if (!allowedRoots.Any(root => IsSubPath(root, fullPath)) || !File.Exists(fullPath))
            {
                return null;
            }

            return await ReadResolvedImageAsync(fullPath, cancellationToken);
        }

        if (ContainsTraversalSegment(trimmed))
        {
            return null;
        }

        var platformRelative = InspectionImagePersistencePolicy.ToPlatformRelativePath(trimmed);
        foreach (var root in allowedRoots)
        {
            var candidate = Path.GetFullPath(Path.Combine(root, platformRelative));
            if (!IsSubPath(root, candidate) || !File.Exists(candidate))
            {
                continue;
            }

            return await ReadResolvedImageAsync(candidate, cancellationToken);
        }

        return null;
    }

    private static async Task<ResolvedInspectionResultImage?> TryReadByDeterministicFallbackAsync(
        IReadOnlyList<string> allowedRoots,
        InspectionResult result,
        CancellationToken cancellationToken)
    {
        if (result.ProjectId == Guid.Empty || result.Id == Guid.Empty)
        {
            return null;
        }

        var timestamp = result.InspectionTime == default ? DateTime.UtcNow : result.InspectionTime;
        var utcTimestamp = DateTime.SpecifyKind(timestamp, DateTimeKind.Utc);
        var localTimestamp = utcTimestamp.ToLocalTime();

        var dateFolders = new[]
        {
            timestamp.ToString("yyyyMMdd", CultureInfo.InvariantCulture),
            localTimestamp.ToString("yyyyMMdd", CultureInfo.InvariantCulture)
        }.Distinct(StringComparer.Ordinal).ToArray();

        var primaryStatusFolder = InspectionImagePersistencePolicy.GetStatusFolder(result.Status);
        var statusFolders = new[] { primaryStatusFolder, "NG", "OK", "ERROR" }
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        var prefix = $"{result.ProjectId:N}_{result.Id:N}_";
        foreach (var root in allowedRoots)
        {
            if (!Directory.Exists(root))
            {
                continue;
            }

            foreach (var dateFolder in dateFolders)
            {
                foreach (var statusFolder in statusFolders)
                {
                    var directory = Path.Combine(root, dateFolder, statusFolder);
                    if (!IsSubPath(root, directory) || !Directory.Exists(directory))
                    {
                        continue;
                    }

                    foreach (var ext in SupportedExtensions)
                    {
                        var exactCandidate = Path.Combine(directory, $"{prefix}{timestamp:HHmmssfff}{ext}");
                        if (File.Exists(exactCandidate))
                        {
                            return await ReadResolvedImageAsync(exactCandidate, cancellationToken);
                        }
                    }

                    foreach (var file in Directory.EnumerateFiles(directory, $"{prefix}*", SearchOption.TopDirectoryOnly))
                    {
                        if (IsSubPath(root, file) && File.Exists(file))
                        {
                            return await ReadResolvedImageAsync(file, cancellationToken);
                        }
                    }
                }
            }
        }

        return null;
    }

    private static async Task<ResolvedInspectionResultImage?> ReadResolvedImageAsync(
        string filePath,
        CancellationToken cancellationToken)
    {
        var bytes = await File.ReadAllBytesAsync(filePath, cancellationToken);
        if (bytes.Length == 0)
        {
            return null;
        }

        var contentType = InspectionImageFormatDetector.GuessContentType(bytes);
        if (contentType == "application/octet-stream")
        {
            var ext = Path.GetExtension(filePath).ToLowerInvariant();
            contentType = ext switch
            {
                ".jpg" or ".jpeg" => "image/jpeg",
                ".png" => "image/png",
                ".bmp" => "image/bmp",
                _ => contentType
            };
        }

        return new ResolvedInspectionResultImage(
            bytes,
            contentType,
            Path.GetFileName(filePath),
            filePath);
    }

    private static List<string> ExpandManagedRoots(IReadOnlyList<string> roots)
    {
        var expanded = new List<string>(roots.Count * 2);
        foreach (var root in roots)
        {
            if (string.IsNullOrWhiteSpace(root))
            {
                continue;
            }

            var normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
            if (!expanded.Contains(normalized, StringComparer.OrdinalIgnoreCase))
            {
                expanded.Add(normalized);
            }

            var managedChild = Path.Combine(normalized, InspectionImagePersistencePolicy.ManagedSubdirectoryName);
            if (!expanded.Contains(managedChild, StringComparer.OrdinalIgnoreCase))
            {
                expanded.Add(managedChild);
            }
        }

        return expanded;
    }

    private static bool ContainsTraversalSegment(string path)
    {
        var segments = path.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        return segments.Any(segment => segment is "." or "..");
    }

    private static bool IsSubPath(string root, string candidate)
    {
        var normalizedRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + Path.DirectorySeparatorChar;
        var normalizedCandidate = Path.GetFullPath(candidate);
        return normalizedCandidate.StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase);
    }
}
