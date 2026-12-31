using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using ClearVision.Product.Runtime;
using ClearVision.Product.Runtime.Abstractions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ClearVision.Product.Station.Sync;

public sealed class StationPackageDeploymentService
{
    public const string HttpClientName = "StationPackageDeployment";
    public static readonly TimeSpan DefaultDownloadTimeout = TimeSpan.FromMinutes(5);
    private const int MaxRetainedArchiveDirectories = 5;

    private readonly StationSyncOptions _options;
    private readonly RuntimeHost _runtimeHost;
    private readonly StationLocalSettingsStore _settingsStore;
    private readonly StationSiteProfileStore _siteProfileStore;
    private readonly ILogger<StationPackageDeploymentService> _logger;
    private readonly IHttpClientFactory? _httpClientFactory;
    private readonly Lazy<HttpClient> _fallbackHttpClient = new(() => new HttpClient(CreateHttpMessageHandler())
    {
        Timeout = DefaultDownloadTimeout
    });
    private readonly SemaphoreSlim _deploymentGate = new(1, 1);

    public StationPackageDeploymentService(
        IOptions<StationSyncOptions> options,
        RuntimeHost runtimeHost,
        StationLocalSettingsStore settingsStore,
        StationSiteProfileStore siteProfileStore,
        ILogger<StationPackageDeploymentService> logger,
        IHttpClientFactory? httpClientFactory = null)
    {
        _options = options.Value;
        _runtimeHost = runtimeHost;
        _settingsStore = settingsStore;
        _siteProfileStore = siteProfileStore;
        _logger = logger;
        _httpClientFactory = httpClientFactory;
    }

    public static SocketsHttpHandler CreateHttpMessageHandler() => new()
    {
        UseProxy = false,
        PooledConnectionLifetime = TimeSpan.FromMinutes(2)
    };

    public async Task<string> DeployAsync(string payloadJson, CancellationToken cancellationToken)
    {
        var payload = JsonSerializer.Deserialize<DeployPackagePayload>(
            payloadJson,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
            ?? throw new InvalidOperationException("DeployPackage payload is empty.");

        if (string.IsNullOrWhiteSpace(payload.PackageId))
        {
            throw new InvalidOperationException("DeployPackage payload is missing packageId.");
        }

        if (string.IsNullOrWhiteSpace(payload.DownloadUrl))
        {
            throw new InvalidOperationException("DeployPackage payload is missing downloadUrl.");
        }

        await _deploymentGate.WaitAsync(cancellationToken);
        try
        {
            var packageFileSegment = SanitizePackageFileSegment(payload.PackageId);
            var packageRoot = Path.GetFullPath(_options.ResolvedPackageDirectory);
            var stagingRoot = Path.Combine(packageRoot, "staging");
            var activeRoot = Path.Combine(packageRoot, "active");
            var lastKnownGoodRoot = Path.Combine(packageRoot, "last-known-good");
            var archiveRoot = Path.Combine(packageRoot, "archive");
            Directory.CreateDirectory(packageRoot);
            Directory.CreateDirectory(archiveRoot);

            var downloadPath = Path.Combine(packageRoot, $"{packageFileSegment}.cvpkg.download");
            try
            {
                await DownloadAsync(payload, downloadPath, cancellationToken);
                await VerifyHashAsync(downloadPath, payload.Sha256, cancellationToken);

                ResetDirectory(stagingRoot);
                ZipFile.ExtractToDirectory(downloadPath, stagingRoot);
                var runtimeRoot = ResolveRuntimeRoot(stagingRoot);
                var manifest = ValidateExtractedPackage(stagingRoot, runtimeRoot, payload);

                if (_runtimeHost.GetSnapshot().State == RuntimeHostState.Running)
                {
                    await _runtimeHost.StopAsync(cancellationToken);
                }

                if (Directory.Exists(activeRoot))
                {
                    ResetDirectory(lastKnownGoodRoot);
                    CopyDirectory(activeRoot, lastKnownGoodRoot);
                }

                try
                {
                    var archiveTarget = Path.Combine(archiveRoot, $"{packageFileSegment}-{DateTime.UtcNow:yyyyMMddHHmmssfff}");
                    if (Directory.Exists(archiveTarget))
                    {
                        Directory.Delete(archiveTarget, recursive: true);
                    }

                    if (Directory.Exists(activeRoot))
                    {
                        Directory.Move(activeRoot, archiveTarget);
                    }

                    Directory.Move(runtimeRoot, activeRoot);

                    if (!File.Exists(Path.Combine(activeRoot, "package.json")))
                    {
                        throw new InvalidOperationException("Package is missing runtime package.json.");
                    }

                    await LoadPackageWithLocalProfileAsync(activeRoot, cancellationToken);
                    var packageVersion = ResolvePackageVersion(payload, manifest, _runtimeHost.LoadedPackage);
                    _settingsStore.UpdateLastGoodPackage(activeRoot, packageVersion);
                    TrimArchiveDirectories(archiveRoot, MaxRetainedArchiveDirectories);
                    return $"Package {payload.PackageId} deployed.";
                }
                catch
                {
                    RollBack(activeRoot, lastKnownGoodRoot);
                    await TryReloadRolledBackPackageAsync(activeRoot);
                    throw;
                }
            }
            finally
            {
                TryDelete(downloadPath);
                if (Directory.Exists(stagingRoot))
                {
                    Directory.Delete(stagingRoot, recursive: true);
                }
            }
        }
        finally
        {
            _deploymentGate.Release();
        }
    }

    public async Task<string> RollbackAsync(CancellationToken cancellationToken = default)
    {
        await _deploymentGate.WaitAsync(cancellationToken);
        try
        {
            var packageRoot = Path.GetFullPath(_options.ResolvedPackageDirectory);
            var activeRoot = Path.Combine(packageRoot, "active");
            var lastKnownGoodRoot = Path.Combine(packageRoot, "last-known-good");
            var archiveRoot = Path.Combine(packageRoot, "archive");

            var rollbackSource = ResolveRollbackSourceDirectory(activeRoot, lastKnownGoodRoot, archiveRoot);
            if (string.IsNullOrWhiteSpace(rollbackSource))
                throw new InvalidOperationException("没有可回退的上一可用运行包版本。");

            if (_runtimeHost.GetSnapshot().State == RuntimeHostState.Running)
                await _runtimeHost.StopAsync(cancellationToken);

            var preRollbackBackup = Path.Combine(packageRoot, $".pre-rollback-{Guid.NewGuid():N}");
            var activeExisted = File.Exists(Path.Combine(activeRoot, "package.json"));
            try
            {
                if (activeExisted) CopyDirectory(activeRoot, preRollbackBackup);

                RollBack(activeRoot, rollbackSource);
                if (!File.Exists(Path.Combine(activeRoot, "package.json")))
                    throw new InvalidOperationException("回退目标运行包缺少 package.json。");

                await LoadPackageWithLocalProfileAsync(activeRoot, cancellationToken);
                var loaded = _runtimeHost.LoadedPackage;
                var packageVersion = loaded?.Manifest.PackageVersion ?? loaded?.Manifest.RuntimeApiVersion;
                _settingsStore.UpdateLastGoodPackage(activeRoot, packageVersion);

                if (activeExisted && Directory.Exists(preRollbackBackup))
                {
                    ResetDirectory(lastKnownGoodRoot);
                    CopyDirectory(preRollbackBackup, lastKnownGoodRoot);
                }

                return $"已回退至运行包 {loaded?.Manifest.PackageName ?? loaded?.Manifest.PackageId}（{packageVersion ?? "1.0.0"}）。";
            }
            catch
            {
                if (activeExisted && Directory.Exists(preRollbackBackup))
                {
                    RollBack(activeRoot, preRollbackBackup);
                    await TryReloadRolledBackPackageAsync(activeRoot);
                }
                throw;
            }
            finally
            {
                if (Directory.Exists(preRollbackBackup))
                    try { Directory.Delete(preRollbackBackup, recursive: true); } catch { }
            }
        }
        finally { _deploymentGate.Release(); }
    }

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

    private async Task DownloadAsync(DeployPackagePayload payload, string targetPath, CancellationToken cancellationToken)
    {
        var downloadUri = BuildDownloadUri(payload.DownloadUrl);
        using var request = new HttpRequestMessage(HttpMethod.Get, downloadUri);
        if (!string.IsNullOrWhiteSpace(_options.SharedToken))
        {
            request.Headers.TryAddWithoutValidation(StationSyncContractDefaults.StationTokenHeaderName, _options.SharedToken);
            request.Headers.TryAddWithoutValidation("X-Station-Token", _options.SharedToken);
        }

        var httpClient = _httpClientFactory?.CreateClient(HttpClientName) ?? _fallbackHttpClient.Value;
        using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        await using var responseStream = await response.Content.ReadAsStreamAsync(cancellationToken);
        await using var fileStream = File.Create(targetPath);
        await responseStream.CopyToAsync(fileStream, cancellationToken);
    }

    private Uri BuildDownloadUri(string downloadUrl)
    {
        if (string.IsNullOrWhiteSpace(downloadUrl))
        {
            throw new InvalidOperationException("DeployPackage payload is missing downloadUrl.");
        }

        var trimmed = downloadUrl.Trim();
        var hubUri = new Uri(_options.ResolvedStudioHubUrl, UriKind.Absolute);
        var baseUri = new Uri($"{hubUri.Scheme}://{hubUri.Authority}");
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var resolved))
        {
            if (trimmed.StartsWith("//", StringComparison.Ordinal) ||
                trimmed.StartsWith("\\\\", StringComparison.Ordinal) ||
                !Uri.TryCreate(baseUri, trimmed, out resolved))
            {
                throw new InvalidOperationException("DeployPackage downloadUrl is invalid or escapes the configured Studio origin.");
            }
        }

        if ((resolved.Scheme != Uri.UriSchemeHttp && resolved.Scheme != Uri.UriSchemeHttps) ||
            !IsSameOrigin(baseUri, resolved))
        {
            throw new InvalidOperationException("DeployPackage downloadUrl must point to the configured Studio origin.");
        }

        return resolved;
    }

    private async Task LoadPackageWithLocalProfileAsync(string packageRoot, CancellationToken cancellationToken)
    {
        var package = await _runtimeHost.LoadPackageAsync(packageRoot, cancellationToken);
        var profile = _siteProfileStore.LoadOrCreate(package);
        _runtimeHost.SetActiveSiteProfile(profile);
    }

    private static bool IsSameOrigin(Uri expectedOrigin, Uri candidate)
    {
        return string.Equals(expectedOrigin.Scheme, candidate.Scheme, StringComparison.OrdinalIgnoreCase) &&
               string.Equals(expectedOrigin.Host, candidate.Host, StringComparison.OrdinalIgnoreCase) &&
               expectedOrigin.Port == candidate.Port;
    }

    private static async Task VerifyHashAsync(string path, string? expectedSha256, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(expectedSha256))
        {
            throw new InvalidOperationException("DeployPackage payload is missing sha256.");
        }

        await using var stream = File.OpenRead(path);
        var hash = await SHA256.HashDataAsync(stream, cancellationToken);
        var actual = Convert.ToHexString(hash).ToLowerInvariant();
        var expected = expectedSha256.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)
            ? expectedSha256["sha256:".Length..]
            : expectedSha256;

        if (expected.Length != 64 || expected.Any(ch => !Uri.IsHexDigit(ch)))
        {
            throw new InvalidOperationException("DeployPackage payload sha256 is invalid.");
        }

        if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Downloaded package hash does not match the Studio manifest.");
        }
    }

    private static string SanitizePackageFileSegment(string packageId)
    {
        var sanitized = new string(packageId
            .Trim()
            .Select(ch => char.IsLetterOrDigit(ch) || ch is '-' or '_' or '.' ? ch : '_')
            .ToArray())
            .Trim('.');

        if (string.IsNullOrWhiteSpace(sanitized))
        {
            throw new InvalidOperationException("DeployPackage payload packageId is invalid.");
        }

        return sanitized.Length <= 128 ? sanitized : sanitized[..128];
    }

    private static string ResolveRuntimeRoot(string stagingRoot)
    {
        var rootPackageJson = Path.Combine(stagingRoot, "package.json");
        if (File.Exists(rootPackageJson))
        {
            return stagingRoot;
        }

        var nestedPackage = Path.Combine(stagingRoot, "package");
        return Directory.Exists(nestedPackage) ? nestedPackage : stagingRoot;
    }

    private static StationPackageManifestDto ValidateExtractedPackage(string stagingRoot, string runtimeRoot, DeployPackagePayload payload)
    {
        var manifestPath = Path.Combine(stagingRoot, "manifest.json");
        if (!File.Exists(manifestPath))
        {
            manifestPath = Path.Combine(runtimeRoot, "manifest.json");
        }

        if (!File.Exists(manifestPath))
        {
            throw new InvalidOperationException("Package manifest is missing.");
        }

        var manifest = JsonSerializer.Deserialize<StationPackageManifestDto>(
            File.ReadAllText(manifestPath),
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
            ?? throw new InvalidOperationException("Package manifest is invalid.");

        if (manifest.SchemaVersion <= 0)
        {
            throw new InvalidOperationException("Package manifest schemaVersion is invalid.");
        }

        if (string.IsNullOrWhiteSpace(manifest.PackageId))
        {
            throw new InvalidOperationException("Package manifest packageId is missing.");
        }

        if (!string.Equals(manifest.PackageId, payload.PackageId, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Package manifest packageId does not match deploy payload.");
        }

        if (!string.IsNullOrWhiteSpace(payload.Sha256) &&
            !string.IsNullOrWhiteSpace(manifest.Sha256) &&
            !string.Equals(NormalizeSha256(payload.Sha256), NormalizeSha256(manifest.Sha256), StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Package manifest sha256 does not match deploy payload.");
        }

        if (!IsStationVersionSupported(manifest.MinStationVersion))
        {
            throw new InvalidOperationException($"Package requires Station version {manifest.MinStationVersion} or newer.");
        }

        return manifest;
    }

    private static string? ResolvePackageVersion(
        DeployPackagePayload payload,
        StationPackageManifestDto manifest,
        RuntimePackage? loadedPackage)
    {
        if (!string.IsNullOrWhiteSpace(payload.PackageVersion))
        {
            return payload.PackageVersion.Trim();
        }

        if (!string.IsNullOrWhiteSpace(manifest.PackageVersion))
        {
            return manifest.PackageVersion.Trim();
        }

        var runtimeApiVersion = loadedPackage?.Manifest.RuntimeApiVersion;
        return string.IsNullOrWhiteSpace(runtimeApiVersion) ? null : runtimeApiVersion.Trim();
    }

    private async Task TryReloadRolledBackPackageAsync(string activeRoot)
    {
        if (!File.Exists(Path.Combine(activeRoot, "package.json")))
        {
            return;
        }

        try
        {
            await LoadPackageWithLocalProfileAsync(activeRoot, CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to reload rolled-back runtime package from {ActiveRoot}.", activeRoot);
        }
    }

    private void TrimArchiveDirectories(string archiveRoot, int maxRetained)
    {
        try
        {
            if (!Directory.Exists(archiveRoot) || maxRetained <= 0)
            {
                return;
            }

            var directories = new DirectoryInfo(archiveRoot)
                .EnumerateDirectories()
                .OrderByDescending(dir => dir.CreationTimeUtc)
                .ThenByDescending(dir => dir.LastWriteTimeUtc)
                .ThenByDescending(dir => dir.Name, StringComparer.Ordinal)
                .Skip(maxRetained)
                .ToList();

            foreach (var directory in directories)
            {
                try
                {
                    directory.Delete(recursive: true);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to remove expired package archive directory {ArchiveDirectory}.", directory.FullName);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to trim package archive directory {ArchiveRoot}.", archiveRoot);
        }
    }

    private static bool IsStationVersionSupported(string? minStationVersion)
    {
        if (string.IsNullOrWhiteSpace(minStationVersion))
        {
            return true;
        }

        var current = typeof(StationPackageDeploymentService).Assembly.GetName().Version ?? new Version(0, 1, 0);
        return TryParseVersion(minStationVersion, out var minimum) && current >= minimum;
    }

    private static bool TryParseVersion(string value, out Version version)
    {
        var normalized = value.Split('-', '+')[0];
        return Version.TryParse(normalized, out version!);
    }

    private static string NormalizeSha256(string value)
    {
        return value.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)
            ? value["sha256:".Length..]
            : value;
    }

    private static void RollBack(string activeRoot, string lastKnownGoodRoot)
    {
        if (Directory.Exists(activeRoot))
        {
            Directory.Delete(activeRoot, recursive: true);
        }

        if (!Directory.Exists(lastKnownGoodRoot))
        {
            return;
        }

        CopyDirectory(lastKnownGoodRoot, activeRoot);
    }

    private static void ResetDirectory(string path)
    {
        if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
        }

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
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
        }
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
