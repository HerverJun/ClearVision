using System.IO.Compression;
using System.Text.Json;
using ClearVision.Product.Core.Interfaces;
using ClearVision.Product.Runtime;
using ClearVision.Product.Runtime.Abstractions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ClearVision.Product.Station.Sync;

public sealed partial class StationPackageDeploymentService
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
    private readonly IConfigurationService? _configurationService;
    private readonly Action<string, string> _copyDirectory;
    private readonly Action<string, string> _moveDirectory;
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
        IHttpClientFactory? httpClientFactory = null,
        IConfigurationService? configurationService = null)
        : this(options, runtimeHost, settingsStore, siteProfileStore, logger, httpClientFactory, configurationService, null, null)
    {
    }

    internal StationPackageDeploymentService(
        IOptions<StationSyncOptions> options,
        RuntimeHost runtimeHost,
        StationLocalSettingsStore settingsStore,
        StationSiteProfileStore siteProfileStore,
        ILogger<StationPackageDeploymentService> logger,
        IHttpClientFactory? httpClientFactory,
        IConfigurationService? configurationService,
        Action<string, string>? copyDirectoryOverride,
        Action<string, string>? moveDirectoryOverride)
    {
        _options = options.Value;
        _runtimeHost = runtimeHost;
        _settingsStore = settingsStore;
        _siteProfileStore = siteProfileStore;
        _logger = logger;
        _httpClientFactory = httpClientFactory;
        _configurationService = configurationService;
        _copyDirectory = copyDirectoryOverride ?? CopyDirectory;
        _moveDirectory = moveDirectoryOverride ?? Directory.Move;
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
            throw new InvalidOperationException("DeployPackage payload is missing packageId.");
        if (string.IsNullOrWhiteSpace(payload.DownloadUrl))
            throw new InvalidOperationException("DeployPackage payload is missing downloadUrl.");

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
            var backupStaging = Path.Combine(packageRoot, $".deploy-lkg-{Guid.NewGuid():N}");
            try
            {
                await DownloadAsync(payload, downloadPath, cancellationToken);
                await VerifyHashAsync(downloadPath, payload.Sha256, cancellationToken);

                ResetDirectory(stagingRoot);
                ZipFile.ExtractToDirectory(downloadPath, stagingRoot);
                var runtimeRoot = ResolveRuntimeRoot(stagingRoot);
                var manifest = ValidateExtractedPackage(stagingRoot, runtimeRoot, payload);

                if (_runtimeHost.GetSnapshot().State == RuntimeHostState.Running)
                    await _runtimeHost.StopAsync(cancellationToken);

                var hadPreviousActive = File.Exists(Path.Combine(activeRoot, "package.json"));
                var backupCompleted = false;
                if (hadPreviousActive)
                {
                    _copyDirectory(activeRoot, backupStaging);
                    backupCompleted = true;
                }

                var displacedActive = Path.Combine(packageRoot, $".deploy-displaced-{Guid.NewGuid():N}");
                var activeModified = false;
                try
                {
                    var archiveTarget = Path.Combine(archiveRoot, $"{packageFileSegment}-{DateTime.UtcNow:yyyyMMddHHmmssfff}");
                    if (Directory.Exists(archiveTarget)) Directory.Delete(archiveTarget, recursive: true);

                    if (Directory.Exists(activeRoot))
                    {
                        _moveDirectory(activeRoot, displacedActive);
                        activeModified = true;
                    }
                    else
                    {
                        activeModified = true;
                    }

                    _moveDirectory(runtimeRoot, activeRoot);

                    if (!File.Exists(Path.Combine(activeRoot, "package.json")))
                        throw new InvalidOperationException("Package is missing runtime package.json.");

                    await LoadPackageWithLocalProfileAsync(activeRoot, cancellationToken);
                    var packageVersion = ResolvePackageVersion(payload, manifest, _runtimeHost.LoadedPackage);
                    _settingsStore.UpdateLastGoodPackage(activeRoot, packageVersion);

                    // 仅在新包加载确认成功后再原子更新 last-known-good，避免部署失败时破坏历史回滚版本。
                    if (backupCompleted && Directory.Exists(backupStaging))
                    {
                        ReplaceDirectoryAtomically(backupStaging, lastKnownGoodRoot, packageRoot);
                    }

                    if (Directory.Exists(displacedActive))
                    {
                        try { _moveDirectory(displacedActive, archiveTarget); }
                        catch { TryDeleteDirectory(displacedActive); }
                    }

                    TrimArchiveDirectories(archiveRoot, MaxRetainedArchiveDirectories);
                    var preflightWarning = BuildDeploymentPreflightWarning(_runtimeHost.LoadedPackage);
                    return string.IsNullOrEmpty(preflightWarning)
                        ? $"Package {payload.PackageId} deployed."
                        : $"Package {payload.PackageId} deployed. {preflightWarning}";
                }
                catch
                {
                    if (activeModified)
                    {
                        RestoreOriginalActivePackage(
                            activeRoot,
                            displacedActive,
                            backupCompleted && Directory.Exists(backupStaging) ? backupStaging : null);
                        await TryReloadRolledBackPackageAsync(activeRoot);
                    }
                    throw;
                }
                finally
                {
                    TryDeleteDirectory(displacedActive);
                }
            }
            finally
            {
                TryDelete(downloadPath);
                TryDeleteDirectory(backupStaging);
                TryDeleteDirectory(stagingRoot);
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

            var rollbackStaging = Path.Combine(packageRoot, $".rollback-staging-{Guid.NewGuid():N}");
            var preRollbackBackup = Path.Combine(packageRoot, $".pre-rollback-{Guid.NewGuid():N}");
            var displacedActive = Path.Combine(packageRoot, $".rollback-displaced-{Guid.NewGuid():N}");
            var activeExisted = File.Exists(Path.Combine(activeRoot, "package.json"));
            var backupCompleted = false;
            var activeModified = false;

            try
            {
                // Step 1: 隔离准备并校验目标回滚包（此阶段绝不触碰 activeRoot）
                _copyDirectory(rollbackSource, rollbackStaging);
                if (!File.Exists(Path.Combine(rollbackStaging, "package.json")))
                    throw new InvalidOperationException("回退目标运行包缺少 package.json。");

                // Step 2: 完整备份当前可用 activeRoot；若中途异常，backupCompleted=false 且 activeModified=false，原 activeRoot 保持原样
                if (activeExisted)
                {
                    _copyDirectory(activeRoot, preRollbackBackup);
                    backupCompleted = true;
                }

                // Step 3: 同卷原子切换 activeRoot -> displacedActive，再将校验完成的 staging 移入 activeRoot
                if (Directory.Exists(activeRoot))
                {
                    _moveDirectory(activeRoot, displacedActive);
                }
                activeModified = true;
                _moveDirectory(rollbackStaging, activeRoot);

                // Step 4: 加载验证并更新持久化元数据
                await LoadPackageWithLocalProfileAsync(activeRoot, cancellationToken);
                var loaded = _runtimeHost.LoadedPackage;
                var packageVersion = loaded?.Manifest.PackageVersion ?? loaded?.Manifest.RuntimeApiVersion;
                _settingsStore.UpdateLastGoodPackage(activeRoot, packageVersion);

                // Step 5: 成功后原子更新 last-known-good
                if (activeExisted && backupCompleted && Directory.Exists(preRollbackBackup))
                {
                    ReplaceDirectoryAtomically(preRollbackBackup, lastKnownGoodRoot, packageRoot);
                }

                var preflightWarning = BuildDeploymentPreflightWarning(loaded);
                var baseMessage = $"已回退至运行包 {loaded?.Manifest.PackageName ?? loaded?.Manifest.PackageId}（{packageVersion ?? "1.0.0"}）。";
                return string.IsNullOrEmpty(preflightWarning) ? baseMessage : $"{baseMessage} {preflightWarning}";
            }
            catch
            {
                // 仅当 activeRoot 已被改动时才执行恢复；备份中途或 staging 阶段失败绝不破坏原 activeRoot
                if (activeModified && activeExisted)
                {
                    RestoreOriginalActivePackage(
                        activeRoot,
                        displacedActive,
                        backupCompleted ? preRollbackBackup : null);
                    await TryReloadRolledBackPackageAsync(activeRoot);
                }
                else if (activeExisted && File.Exists(Path.Combine(activeRoot, "package.json")) && _runtimeHost.LoadedPackage == null)
                {
                    await TryReloadRolledBackPackageAsync(activeRoot);
                }
                throw;
            }
            finally
            {
                TryDeleteDirectory(rollbackStaging);
                TryDeleteDirectory(displacedActive);
                TryDeleteDirectory(preRollbackBackup);
            }
        }
        finally
        {
            _deploymentGate.Release();
        }
    }

    private void RestoreOriginalActivePackage(string activeRoot, string displacedActive, string? verifiedBackupRoot)
    {
        if (Directory.Exists(displacedActive) && File.Exists(Path.Combine(displacedActive, "package.json")))
        {
            TryDeleteDirectory(activeRoot);
            try
            {
                Directory.Move(displacedActive, activeRoot);
                return;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to move displaced active package back; falling back to copy restore.");
            }
        }

        if (!string.IsNullOrWhiteSpace(verifiedBackupRoot) &&
            Directory.Exists(verifiedBackupRoot) &&
            File.Exists(Path.Combine(verifiedBackupRoot, "package.json")))
        {
            RollBack(activeRoot, verifiedBackupRoot);
        }
        else if (!File.Exists(Path.Combine(activeRoot, "package.json")))
        {
            TryDeleteDirectory(activeRoot);
        }
    }

    private static void ReplaceDirectoryAtomically(string verifiedSourceDir, string targetDir, string parentRoot)
    {
        var oldTarget = Path.Combine(parentRoot, $".replaced-{Guid.NewGuid():N}");
        var movedOld = false;
        try
        {
            if (Directory.Exists(targetDir))
            {
                Directory.Move(targetDir, oldTarget);
                movedOld = true;
            }

            Directory.Move(verifiedSourceDir, targetDir);
        }
        catch
        {
            if (movedOld && !Directory.Exists(targetDir) && Directory.Exists(oldTarget))
            {
                try { Directory.Move(oldTarget, targetDir); } catch { }
            }
            throw;
        }
        finally
        {
            TryDeleteDirectory(oldTarget);
        }
    }

    private string? BuildDeploymentPreflightWarning(RuntimePackage? loadedPackage)
    {
        if (loadedPackage == null || _configurationService == null)
        {
            return null;
        }

        try
        {
            var localConfig = _configurationService.GetCurrent();
            var preflight = RuntimeDevicePreflightEvaluator.Evaluate(loadedPackage, localConfig, _runtimeHost.ActiveSiteProfile);
            if (preflight.IsReady)
            {
                return null;
            }

            var summary = RuntimeDevicePreflightEvaluator.FormatCompactSummary(preflight, maxItems: 3);
            _logger.LogWarning(
                "Deployed package {PackageId} passed package validation but has {IssueCount} local device/protection preflight warning(s): {Summary}",
                loadedPackage.Manifest.PackageId,
                preflight.Issues.Count,
                summary);
            return $"[预检提醒({preflight.Issues.Count}项)：{summary}]";
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Device preflight evaluation failed after package load.");
            return null;
        }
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
            throw new InvalidOperationException("DeployPackage payload is missing downloadUrl.");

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

    private async Task TryReloadRolledBackPackageAsync(string activeRoot)
    {
        if (!File.Exists(Path.Combine(activeRoot, "package.json"))) return;
        try { await LoadPackageWithLocalProfileAsync(activeRoot, CancellationToken.None); }
        catch (Exception ex) { _logger.LogWarning(ex, "Failed to reload rolled-back runtime package from {ActiveRoot}.", activeRoot); }
    }

    private void TrimArchiveDirectories(string archiveRoot, int maxRetained)
    {
        try
        {
            if (!Directory.Exists(archiveRoot) || maxRetained <= 0) return;
            var directories = new DirectoryInfo(archiveRoot)
                .EnumerateDirectories()
                .OrderByDescending(dir => dir.CreationTimeUtc)
                .ThenByDescending(dir => dir.LastWriteTimeUtc)
                .ThenByDescending(dir => dir.Name, StringComparer.Ordinal)
                .Skip(maxRetained)
                .ToList();

            foreach (var directory in directories)
            {
                try { directory.Delete(recursive: true); }
                catch (Exception ex) { _logger.LogWarning(ex, "Failed to remove expired package archive directory {ArchiveDirectory}.", directory.FullName); }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to trim package archive directory {ArchiveRoot}.", archiveRoot);
        }
    }
}
