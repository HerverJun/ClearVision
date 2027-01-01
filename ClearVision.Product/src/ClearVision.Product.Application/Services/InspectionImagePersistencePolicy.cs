using System.Globalization;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;

namespace ClearVision.Product.Application.Services;

public static class InspectionImagePersistencePolicy
{
    public const string ManagedSubdirectoryName = ".clearvision-managed-images";

    public static bool ShouldPersistImage(string? savePolicy, InspectionStatus status)
    {
        var policy = (savePolicy ?? "NgOnly").Trim();
        if (policy.Equals("None", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (policy.Equals("All", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return status == InspectionStatus.NG;
    }

    public static string GetStatusFolder(InspectionStatus status) => status switch
    {
        InspectionStatus.OK => "OK",
        InspectionStatus.NG => "NG",
        _ => "ERROR"
    };

    public static string ResolveExpectedExtension(byte[]? imageBytes)
    {
        var guessed = InspectionImageFormatDetector.GuessExtension(imageBytes);
        return guessed is ".png" or ".jpg" or ".bmp" ? ".jpg" : guessed;
    }

    public static string BuildDeterministicRelativePath(InspectionResult result, string? extension = null)
    {
        ArgumentNullException.ThrowIfNull(result);

        var timestamp = result.InspectionTime == default ? DateTime.UtcNow : result.InspectionTime;
        var dateFolder = timestamp.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        var statusFolder = GetStatusFolder(result.Status);
        var resolvedExtension = string.IsNullOrWhiteSpace(extension)
            ? ResolveExpectedExtension(result.OutputImage)
            : (extension.StartsWith('.') ? extension.ToLowerInvariant() : "." + extension.ToLowerInvariant());
        var fileName = $"{result.ProjectId:N}_{result.Id:N}_{timestamp:HHmmssfff}{resolvedExtension}";
        return $"{dateFolder}/{statusFolder}/{fileName}";
    }

    public static string ToPlatformRelativePath(string relativePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(relativePath);
        return relativePath.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
    }
}
