using System.Security.Cryptography;
using System.Text.Json;
using ClearVision.Product.Runtime.Abstractions;

namespace ClearVision.Product.Station.Sync;

public sealed partial class StationPackageDeploymentService
{
    private static string? ResolveRollbackSourceDirectory(string activeRoot, string lastKnownGoodRoot, string archiveRoot)
    {
        var currentPackageId = TryReadPackageId(activeRoot);
        bool IsDifferentValidPackage(string dir)
        {
            if (!File.Exists(Path.Combine(dir, "package.json"))) return false;
            var candidateId = TryReadPackageId(dir);
            return string.IsNullOrWhiteSpace(currentPackageId) || !string.Equals(candidateId, currentPackageId, StringComparison.OrdinalIgnoreCase);
        }

        if (Directory.Exists(lastKnownGoodRoot) && IsDifferentValidPackage(lastKnownGoodRoot))
            return lastKnownGoodRoot;

        if (Directory.Exists(archiveRoot))
        {
            var archived = new DirectoryInfo(archiveRoot).EnumerateDirectories()
                .OrderByDescending(d => d.CreationTimeUtc).ThenByDescending(d => d.LastWriteTimeUtc).ThenByDescending(d => d.Name, StringComparer.Ordinal)
                .FirstOrDefault(d => IsDifferentValidPackage(d.FullName));
            if (archived != null) return archived.FullName;
        }

        return File.Exists(Path.Combine(lastKnownGoodRoot, "package.json")) ? lastKnownGoodRoot : null;
    }

    private static string? TryReadPackageId(string packageDirectory)
    {
        var packageJson = Path.Combine(packageDirectory, "package.json");
        if (!File.Exists(packageJson)) return null;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(packageJson));
            return doc.RootElement.TryGetProperty("packageId", out var p) || doc.RootElement.TryGetProperty("PackageId", out p) ? p.GetString() : null;
        }
        catch { return null; }
    }

    private static bool IsSameOrigin(Uri expectedOrigin, Uri candidate) =>
        string.Equals(expectedOrigin.Scheme, candidate.Scheme, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(expectedOrigin.Host, candidate.Host, StringComparison.OrdinalIgnoreCase) &&
        expectedOrigin.Port == candidate.Port;

    private static async Task VerifyHashAsync(string path, string? expectedSha256, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(expectedSha256))
            throw new InvalidOperationException("DeployPackage payload is missing sha256.");

        await using var stream = File.OpenRead(path);
        var hash = await SHA256.HashDataAsync(stream, cancellationToken);
        var actual = Convert.ToHexString(hash).ToLowerInvariant();
        var expected = NormalizeSha256(expectedSha256);

        if (expected.Length != 64 || expected.Any(ch => !Uri.IsHexDigit(ch)))
            throw new InvalidOperationException("DeployPackage payload sha256 is invalid.");

        if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Downloaded package hash does not match the Studio manifest.");
    }

    private static string SanitizePackageFileSegment(string packageId)
    {
        var sanitized = new string(packageId
            .Trim()
            .Select(ch => char.IsLetterOrDigit(ch) || ch is '-' or '_' or '.' ? ch : '_')
            .ToArray())
            .Trim('.');

        if (string.IsNullOrWhiteSpace(sanitized))
            throw new InvalidOperationException("DeployPackage payload packageId is invalid.");

        return sanitized.Length <= 128 ? sanitized : sanitized[..128];
    }

    private static string ResolveRuntimeRoot(string stagingRoot)
    {
        if (File.Exists(Path.Combine(stagingRoot, "package.json"))) return stagingRoot;
        var nestedPackage = Path.Combine(stagingRoot, "package");
        return Directory.Exists(nestedPackage) ? nestedPackage : stagingRoot;
    }

    private static StationPackageManifestDto ValidateExtractedPackage(string stagingRoot, string runtimeRoot, DeployPackagePayload payload)
    {
        var manifestPath = Path.Combine(stagingRoot, "manifest.json");
        if (!File.Exists(manifestPath)) manifestPath = Path.Combine(runtimeRoot, "manifest.json");
        if (!File.Exists(manifestPath)) throw new InvalidOperationException("Package manifest is missing.");

        var manifest = JsonSerializer.Deserialize<StationPackageManifestDto>(
            File.ReadAllText(manifestPath),
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
            ?? throw new InvalidOperationException("Package manifest is invalid.");

        if (manifest.SchemaVersion <= 0) throw new InvalidOperationException("Package manifest schemaVersion is invalid.");
        if (string.IsNullOrWhiteSpace(manifest.PackageId)) throw new InvalidOperationException("Package manifest packageId is missing.");
        if (!string.Equals(manifest.PackageId, payload.PackageId, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Package manifest packageId does not match deploy payload.");
        if (!string.IsNullOrWhiteSpace(payload.Sha256) &&
            !string.IsNullOrWhiteSpace(manifest.Sha256) &&
            !string.Equals(NormalizeSha256(payload.Sha256), NormalizeSha256(manifest.Sha256), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Package manifest sha256 does not match deploy payload.");
        if (!IsStationVersionSupported(manifest.MinStationVersion))
            throw new InvalidOperationException($"Package requires Station version {manifest.MinStationVersion} or newer.");

        return manifest;
    }

    private static string? ResolvePackageVersion(DeployPackagePayload payload, StationPackageManifestDto manifest, ClearVision.Product.Runtime.RuntimePackage? loadedPackage)
    {
        if (!string.IsNullOrWhiteSpace(payload.PackageVersion)) return payload.PackageVersion.Trim();
        if (!string.IsNullOrWhiteSpace(manifest.PackageVersion)) return manifest.PackageVersion.Trim();
        var runtimeApiVersion = loadedPackage?.Manifest.RuntimeApiVersion;
        return string.IsNullOrWhiteSpace(runtimeApiVersion) ? null : runtimeApiVersion.Trim();
    }

    private static bool IsStationVersionSupported(string? minStationVersion)
    {
        if (string.IsNullOrWhiteSpace(minStationVersion)) return true;
        var current = typeof(StationPackageDeploymentService).Assembly.GetName().Version ?? new Version(0, 1, 0);
        return TryParseVersion(minStationVersion, out var minimum) && current >= minimum;
    }

    private static bool TryParseVersion(string value, out Version version) =>
        Version.TryParse(value.Split('-', '+')[0], out version!);

    private static string NormalizeSha256(string value) =>
        value.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) ? value["sha256:".Length..] : value;

    private static void RollBack(string activeRoot, string lastKnownGoodRoot)
    {
        if (Directory.Exists(activeRoot)) Directory.Delete(activeRoot, recursive: true);
        if (!Directory.Exists(lastKnownGoodRoot)) return;
        CopyDirectory(lastKnownGoodRoot, activeRoot);
    }

    private static void ResetDirectory(string path)
    {
        if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        Directory.CreateDirectory(path);
    }

    private static void CopyDirectory(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var sourcePath in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var relativePath = Path.GetRelativePath(source, sourcePath);
            var targetPath = Path.Combine(target, relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);
            File.Copy(sourcePath, targetPath, overwrite: true);
        }
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    private static void TryDeleteDirectory(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); } catch { }
    }

    private sealed class DeployPackagePayload
    {
        public string PackageId { get; set; } = string.Empty;
        public string? PackageName { get; set; }
        public string? PackageVersion { get; set; }
        public string DownloadUrl { get; set; } = string.Empty;
        public string? Sha256 { get; set; }
    }
}
