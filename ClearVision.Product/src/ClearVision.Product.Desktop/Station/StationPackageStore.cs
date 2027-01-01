using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using ClearVision.Product.Application.DTOs;
using ClearVision.Product.Application.Services;
using ClearVision.Product.Core.Decisions;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Infrastructure.Data;
using ClearVision.Product.Runtime;
using ClearVision.Product.Runtime.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ClearVision.Product.Desktop.Station;

public sealed class StationPackageStore
{
    private static readonly JsonSerializerOptions PackageJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        Converters =
        {
            new JsonStringEnumConverter()
        }
    };

    private static readonly JsonSerializerOptions StablePackageJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = false,
        Converters =
        {
            new JsonStringEnumConverter()
        }
    };

    private const int MaxRetainedTestPackages = 5;

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<StationPackageStore> _logger;
    private readonly IWorkflowArtifactAdmissionGate? _workflowArtifactAdmissionGate;
    private readonly string _rootDirectory;
    private readonly string _testPackagesDirectory;

    public StationPackageStore(
        IServiceScopeFactory scopeFactory,
        ILogger<StationPackageStore> logger,
        IWorkflowArtifactAdmissionGate? workflowArtifactAdmissionGate = null)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        _workflowArtifactAdmissionGate = workflowArtifactAdmissionGate;
        var appDataRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ClearVisionStudio");
        _rootDirectory = Path.Combine(appDataRoot, "packages");
        _testPackagesDirectory = Path.Combine(appDataRoot, "station-packages", "test");
        Directory.CreateDirectory(FilesDirectory);
        Directory.CreateDirectory(_testPackagesDirectory);
    }

    private string FilesDirectory => Path.Combine(_rootDirectory, "files");
    private string TestFilesDirectory => Path.Combine(_testPackagesDirectory, "files");

    public IReadOnlyList<StationPackageManifestDto> GetPackages()
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<VisionDbContext>();
        return db.StationPackageRecords
            .OrderByDescending(item => item.Id)
            .AsEnumerable()
            .Select(item => ToManifest(item))
            .ToList();
    }

    public IReadOnlyList<StationPackageManifestDto> GetProductionPackages()
    {
        return GetPackages()
            .Where(item => item.PackageKind == StationPackageKind.Production)
            .ToList();
    }

    public StationPackageManifestDto? GetPackage(string packageId)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<VisionDbContext>();
        var entity = db.StationPackageRecords.FirstOrDefault(item => item.PackageId == packageId);
        return entity == null ? null : ToManifest(entity);
    }

    public string? GetPackagePath(string packageId)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<VisionDbContext>();
        return db.StationPackageRecords
            .Where(item => item.PackageId == packageId)
            .Select(item => item.FilePath)
            .FirstOrDefault();
    }

    public bool TryGetPackageFileForDownload(string packageId, out string path)
    {
        path = string.Empty;
        var storedPath = GetPackagePath(packageId);
        if (string.IsNullOrWhiteSpace(storedPath))
        {
            return false;
        }

        if (!TryNormalizeAllowedPackagePath(storedPath, out var normalizedPath))
        {
            _logger.LogWarning("Rejected Station package download for {PackageId}; stored path is outside the package directory.", packageId);
            return false;
        }

        if (!File.Exists(normalizedPath))
        {
            return false;
        }

        path = normalizedPath;
        return true;
    }

    public async Task<StationPackageManifestDto> CreateTestPackageAsync(CancellationToken cancellationToken)
    {
        var packageId = $"pkg_{DateTime.UtcNow:yyyyMMddHHmmss}_{Guid.NewGuid():N}"[..32];
        var packageName = "ClearVision Test Package";
        var packageVersion = ResolveNextTestPackageVersion();
        var packageDirectory = Path.Combine(TestFilesDirectory, packageId);
        Directory.CreateDirectory(packageDirectory);

        var staging = Path.Combine(packageDirectory, "staging");
        if (Directory.Exists(staging))
        {
            Directory.Delete(staging, recursive: true);
        }

        var targetFile = Path.Combine(packageDirectory, $"{packageId}.cvpkg");
        StationPackageManifestDto manifest;
        try
        {
            var runtimeRoot = Path.Combine(staging, "package");
            Directory.CreateDirectory(runtimeRoot);
            Directory.CreateDirectory(Path.Combine(runtimeRoot, "quality"));
            Directory.CreateDirectory(Path.Combine(runtimeRoot, "field"));

            var flow = CreateSmokeFlow(packageId);
            var flowBytes = JsonSerializer.SerializeToUtf8Bytes(flow, StablePackageJsonOptions);
            var flowEntity = flow.ToEntity();
            var flowHash = ExecutionFlowIdentity.ComputeFlowHash(flowEntity);
            var runtimeManifest = new RuntimePackageManifest
            {
                PackageId = packageId,
                PackageName = packageName,
                RuntimeApiVersion = "1.0",
                MinStationVersion = "0.1.0",
                CreatedAt = DateTimeOffset.UtcNow,
                CreatedBy = "Studio",
                SourceProjectId = Guid.Empty,
                EntryFlow = "flow.json",
                FlowHash = flowHash,
                DecisionConfigurationHash = ExecutionFlowIdentity.ComputeDecisionConfigurationHash(
                    flowEntity.DecisionConfiguration),
                OperatorCatalogVersion = "test-package",
                ExportAllowed = true,
                PendingParameters = [],
                MissingResources = [],
                FieldExtensions = new RuntimeFieldExtensions
                {
                    RuntimeParameters = "field/runtime-parameters.json",
                    DefaultSiteProfile = "field/station-profile.default.json"
                }
            };
            var runtimeProfile = new RuntimeProfile();
            var validationReport = new RuntimeValidationReport
            {
                GeneratedAtUtc = DateTimeOffset.UtcNow,
                IsValid = true,
                FlowHash = flowHash,
                Notes =
                [
                    "Purpose=Station remote deployment smoke test",
                    "OperatorCount=1",
                    "ConnectionCount=0"
                ]
            };
            var parameterSchema = new RuntimeParameterSchema
            {
                PackageId = packageId,
                FlowHash = flowHash,
                Parameters = []
            };
            var defaultSiteProfile = new RuntimeSiteProfile
            {
                ProfileId = "package-default",
                PackageId = packageId,
                FlowHash = flowHash,
                Revision = 0,
                UpdatedAtUtc = runtimeManifest.CreatedAt,
                UpdatedBy = "Studio",
                Overrides = []
            };

            await File.WriteAllBytesAsync(Path.Combine(runtimeRoot, "package.json"), JsonSerializer.SerializeToUtf8Bytes(runtimeManifest, PackageJsonOptions), cancellationToken);
            await File.WriteAllBytesAsync(Path.Combine(runtimeRoot, "flow.json"), flowBytes, cancellationToken);
            await File.WriteAllBytesAsync(Path.Combine(runtimeRoot, "runtime-profile.json"), JsonSerializer.SerializeToUtf8Bytes(runtimeProfile, PackageJsonOptions), cancellationToken);
            await File.WriteAllBytesAsync(Path.Combine(runtimeRoot, "quality", "validation-report.json"), JsonSerializer.SerializeToUtf8Bytes(validationReport, PackageJsonOptions), cancellationToken);
            await File.WriteAllBytesAsync(Path.Combine(runtimeRoot, "field", "runtime-parameters.json"), JsonSerializer.SerializeToUtf8Bytes(parameterSchema, PackageJsonOptions), cancellationToken);
            await File.WriteAllBytesAsync(Path.Combine(runtimeRoot, "field", "station-profile.default.json"), JsonSerializer.SerializeToUtf8Bytes(defaultSiteProfile, PackageJsonOptions), cancellationToken);
            await File.WriteAllTextAsync(Path.Combine(runtimeRoot, "README.runtime.md"), "ClearVision Station deployment smoke-test runtime package.", cancellationToken);

            manifest = new StationPackageManifestDto
            {
                PackageId = packageId,
                PackageName = packageName,
                PackageVersion = packageVersion,
                PackageKind = StationPackageKind.Test,
                FlowHash = flowHash,
                CreatedBy = "Studio",
                MinStationVersion = "0.1.0",
                CreatedAtUtc = DateTimeOffset.UtcNow
            };
            await File.WriteAllTextAsync(
                Path.Combine(staging, "manifest.json"),
                JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }),
                cancellationToken);

            if (File.Exists(targetFile))
            {
                File.Delete(targetFile);
            }

            ZipFile.CreateFromDirectory(staging, targetFile, CompressionLevel.Fastest, includeBaseDirectory: false);
        }
        finally
        {
            if (Directory.Exists(staging))
            {
                Directory.Delete(staging, recursive: true);
            }
        }

        manifest.SizeBytes = new FileInfo(targetFile).Length;
        manifest.Sha256 = await ComputeSha256Async(targetFile, cancellationToken);
        Persist(manifest, targetFile);
        CleanupExcessTestPackages(MaxRetainedTestPackages);
        return manifest;
    }

    public async Task<StationPackageManifestDto> ImportRuntimePackageAsync(
        string runtimePackageRootPath,
        string? createdBy,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(runtimePackageRootPath))
        {
            throw new ArgumentException("Runtime package root path is required.", nameof(runtimePackageRootPath));
        }

        var runtimeRoot = Path.GetFullPath(runtimePackageRootPath);
        var runtimeManifestPath = Path.Combine(runtimeRoot, "package.json");
        if (!File.Exists(runtimeManifestPath))
        {
            throw new FileNotFoundException("Runtime package manifest was not found.", runtimeManifestPath);
        }

        var runtimeManifestJson = await File.ReadAllTextAsync(runtimeManifestPath, cancellationToken);
        var runtimeManifest = JsonSerializer.Deserialize<RuntimePackageManifest>(runtimeManifestJson, PackageJsonOptions)
            ?? throw new InvalidOperationException("Runtime package manifest could not be read.");
        if (!string.Equals(runtimeManifest.EntryFlow, "flow.json", StringComparison.OrdinalIgnoreCase))
        {
            throw new RuntimePackageException("Station import requires the canonical flow.json entry artifact.");
        }

        var runtimeFlowPath = Path.Combine(runtimeRoot, "flow.json");
        if (!File.Exists(runtimeFlowPath))
        {
            throw new RuntimePackageException("Runtime package flow.json was not found.");
        }

        string? admittedFlowJson = null;
        string? admittedFlowHash = null;
        string? admittedDecisionConfigurationHash = null;
        if (_workflowArtifactAdmissionGate == null)
        {
            throw WorkflowArtifactAdmissionFailures.GateUnavailable("station.import");
        }

        if (_workflowArtifactAdmissionGate != null)
        {
            var originalFlowJson = await File.ReadAllTextAsync(runtimeFlowPath, cancellationToken);
            var admission = _workflowArtifactAdmissionGate.InspectJson(originalFlowJson, "station.import");
            if (!admission.AllowedToSyncStation || admission.Flow == null)
            {
                var diagnostic = admission.Report.PrimaryDiagnostic?.Code ??
                    $"workflow_artifact_{admission.Disposition.ToString().ToLowerInvariant()}";
                throw new RuntimePackageException(
                    $"Station import blocked by workflow artifact admission: {diagnostic}. {admission.Report.PublicMessage}");
            }

            if (admission.Disposition == WorkflowArtifactAdmissionDisposition.RepairableLegacy)
            {
                admittedFlowJson = JsonSerializer.Serialize(admission.Flow, StablePackageJsonOptions);
                var admittedEntity = admission.Flow.ToEntity();
                admittedFlowHash = ExecutionFlowIdentity.ComputeFlowHash(admittedEntity);
                admittedDecisionConfigurationHash = ExecutionFlowIdentity.ComputeDecisionConfigurationHash(
                    admittedEntity.DecisionConfiguration);
                runtimeManifest.FlowHash = admittedFlowHash;
                runtimeManifest.DecisionConfigurationHash = admittedDecisionConfigurationHash;
            }
        }

        var packageId = SanitizePackageId(runtimeManifest.PackageId);
        var packageDirectory = Path.Combine(FilesDirectory, packageId);
        Directory.CreateDirectory(packageDirectory);

        var staging = Path.Combine(packageDirectory, "staging");
        if (Directory.Exists(staging))
        {
            Directory.Delete(staging, recursive: true);
        }

        var stagedRuntimeRoot = Path.Combine(staging, "package");
        CopyDirectory(runtimeRoot, stagedRuntimeRoot);
        if (admittedFlowJson != null)
        {
            await File.WriteAllTextAsync(
                Path.Combine(stagedRuntimeRoot, "flow.json"),
                admittedFlowJson,
                cancellationToken);
            await StationPackageStoreHelpers.RewriteHashBoundMetadataAsync(
                stagedRuntimeRoot,
                admittedFlowHash!,
                admittedDecisionConfigurationHash!,
                StablePackageJsonOptions,
                cancellationToken);
        }

        var packageName = string.IsNullOrWhiteSpace(runtimeManifest.PackageName)
            ? packageId
            : runtimeManifest.PackageName.Trim();
        var packageVersion = ResolveNextProductionPackageVersion(packageName, runtimeManifest);
        var manifest = new StationPackageManifestDto
        {
            PackageId = packageId,
            PackageName = packageName,
            PackageVersion = packageVersion,
            PackageKind = StationPackageKind.Production,
            FlowHash = admittedFlowHash ?? runtimeManifest.FlowHash,
            CreatedBy = string.IsNullOrWhiteSpace(createdBy)
                ? (string.IsNullOrWhiteSpace(runtimeManifest.CreatedBy) ? "Studio" : runtimeManifest.CreatedBy.Trim())
                : createdBy.Trim(),
            MinStationVersion = string.IsNullOrWhiteSpace(runtimeManifest.MinStationVersion)
                ? "0.1.0"
                : runtimeManifest.MinStationVersion.Trim(),
            CreatedAtUtc = runtimeManifest.CreatedAt == default ? DateTimeOffset.UtcNow : runtimeManifest.CreatedAt
        };

        Directory.CreateDirectory(staging);
        await File.WriteAllTextAsync(
            Path.Combine(staging, "manifest.json"),
            JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }),
            cancellationToken);

        var targetFile = Path.Combine(packageDirectory, $"{packageId}.cvpkg");
        if (File.Exists(targetFile))
        {
            File.Delete(targetFile);
        }

        ZipFile.CreateFromDirectory(staging, targetFile, CompressionLevel.Fastest, includeBaseDirectory: false);
        Directory.Delete(staging, recursive: true);

        manifest.SizeBytes = new FileInfo(targetFile).Length;
        manifest.Sha256 = await ComputeSha256Async(targetFile, cancellationToken);
        Persist(manifest, targetFile);
        CleanupExcessTestPackages(MaxRetainedTestPackages);
        return manifest;
    }

    private static Task<string> ComputeSha256Async(string path, CancellationToken cancellationToken) =>
        StationPackageStoreHelpers.ComputeSha256Async(path, cancellationToken);

    private static OperatorFlowDto CreateSmokeFlow(string packageId) =>
        StationPackageStoreHelpers.CreateSmokeFlow(packageId);

    private static void CopyDirectory(string sourceDirectory, string targetDirectory) =>
        StationPackageStoreHelpers.CopyDirectory(sourceDirectory, targetDirectory);

    private void Persist(StationPackageManifestDto manifest, string path)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<VisionDbContext>();
        var existing = db.StationPackageRecords.FirstOrDefault(item => item.PackageId == manifest.PackageId);
        if (existing == null)
        {
            existing = new StationPackageRecordEntity
            {
                PackageId = manifest.PackageId
            };
            db.StationPackageRecords.Add(existing);
        }

        existing.PackageName = manifest.PackageName;
        existing.PackageVersion = manifest.PackageVersion;
        existing.PackageKind = manifest.PackageKind.ToString();
        existing.FlowHash = manifest.FlowHash;
        existing.FileName = Path.GetFileName(path);
        existing.FilePath = path;
        existing.SizeBytes = manifest.SizeBytes;
        existing.Sha256 = manifest.Sha256;
        existing.CreatedBy = manifest.CreatedBy;
        existing.CreatedAtUtc = manifest.CreatedAtUtc;
        db.SaveChanges();

        _logger.LogInformation("Stored Station package {PackageId} at {PackagePath}", manifest.PackageId, path);
    }

    private string ResolveNextTestPackageVersion()
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<VisionDbContext>();
        var testVersions = db.StationPackageRecords
            .Where(item => item.PackageKind == StationPackageKind.Test.ToString())
            .OrderByDescending(item => item.Id)
            .Select(item => item.PackageVersion)
            .ToList();
        var maxPatch = -1;
        foreach (var v in testVersions)
        {
            if (Version.TryParse(v, out var parsed)) maxPatch = Math.Max(maxPatch, Math.Max(0, parsed.Build));
        }

        return $"0.1.{maxPatch + 1}";
    }

    private string ResolveNextProductionPackageVersion(string packageName, RuntimePackageManifest runtimeManifest)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<VisionDbContext>();
        var existingVersions = db.StationPackageRecords
            .Where(item => item.PackageKind == StationPackageKind.Production.ToString() && item.PackageName == packageName)
            .OrderByDescending(item => item.Id)
            .Select(item => item.PackageVersion)
            .ToList();

        var candidate = !string.IsNullOrWhiteSpace(runtimeManifest.PackageVersion)
            ? runtimeManifest.PackageVersion.Trim()
            : $"1.0.{Math.Max(0, runtimeManifest.SourceProjectRevision)}";
        if (existingVersions.Count == 0) return candidate;

        var maxVersion = existingVersions
            .Select(v => Version.TryParse(v, out var parsed)
                ? new Version(Math.Max(0, parsed.Major), Math.Max(0, parsed.Minor), Math.Max(0, parsed.Build))
                : new Version(1, 0, 0))
            .DefaultIfEmpty(new Version(1, 0, 0))
            .Max()!;
        if (Version.TryParse(candidate, out var candidateVer))
        {
            var normalizedCandidate = new Version(
                Math.Max(0, candidateVer.Major),
                Math.Max(0, candidateVer.Minor),
                Math.Max(0, candidateVer.Build));
            if (normalizedCandidate > maxVersion)
            {
                return candidate;
            }
        }

        return $"{maxVersion.Major}.{maxVersion.Minor}.{maxVersion.Build + 1}";
    }

    private void CleanupExcessTestPackages(int maxRetained)
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<VisionDbContext>();
            var excess = db.StationPackageRecords
                .Where(item => item.PackageKind == StationPackageKind.Test.ToString())
                .OrderByDescending(item => item.Id)
                .Skip(Math.Max(1, maxRetained))
                .ToList();
            if (excess.Count == 0) return;

            foreach (var record in excess)
            {
                db.StationPackageRecords.Remove(record);
                try
                {
                    if (!string.IsNullOrWhiteSpace(record.FilePath) && File.Exists(record.FilePath))
                    {
                        var dir = Path.GetDirectoryName(record.FilePath);
                        if (!string.IsNullOrWhiteSpace(dir) && TryNormalizeAllowedPackagePath(record.FilePath, out _))
                            Directory.Delete(dir, recursive: true);
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to delete expired test package file {FilePath}.", record.FilePath);
                }
            }

            db.SaveChanges();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to cleanup expired test packages.");
        }
    }

    private static StationPackageManifestDto ToManifest(StationPackageRecordEntity entity)
    {
        return new StationPackageManifestDto
        {
            PackageId = entity.PackageId,
            PackageName = entity.PackageName,
            PackageVersion = entity.PackageVersion,
            PackageKind = ParsePackageKind(entity.PackageKind),
            FlowHash = entity.FlowHash,
            CreatedBy = entity.CreatedBy,
            SizeBytes = entity.SizeBytes,
            Sha256 = entity.Sha256,
            CreatedAtUtc = entity.CreatedAtUtc
        };
    }

    private static StationPackageKind ParsePackageKind(string? value)
    {
        return Enum.TryParse<StationPackageKind>(value, ignoreCase: true, out var parsed)
            ? parsed
            : StationPackageKind.Production;
    }

    private bool TryNormalizeAllowedPackagePath(string storedPath, out string normalizedPath)
    {
        normalizedPath = string.Empty;

        try
        {
            var fullPath = Path.GetFullPath(storedPath);
            var filesRoot = EnsureTrailingSeparator(Path.GetFullPath(FilesDirectory));
            var testFilesRoot = EnsureTrailingSeparator(Path.GetFullPath(TestFilesDirectory));
            if (!fullPath.StartsWith(filesRoot, StringComparison.OrdinalIgnoreCase) &&
                !fullPath.StartsWith(testFilesRoot, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            normalizedPath = fullPath;
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or IOException)
        {
            return false;
        }
    }

    private static string EnsureTrailingSeparator(string path)
    {
        return path.EndsWith(Path.DirectorySeparatorChar)
            ? path
            : path + Path.DirectorySeparatorChar;
    }

    private static string SanitizePackageId(string packageId)
    {
        if (string.IsNullOrWhiteSpace(packageId))
        {
            return $"pkg_{DateTime.UtcNow:yyyyMMddHHmmss}_{Guid.NewGuid():N}"[..32];
        }

        var safe = string.Concat(packageId.Trim().Select(ch =>
            char.IsLetterOrDigit(ch) || ch is '-' or '_' or '.'
                ? ch
                : '_'));
        return string.IsNullOrWhiteSpace(safe) || safe is "." or ".."
            ? $"pkg_{DateTime.UtcNow:yyyyMMddHHmmss}_{Guid.NewGuid():N}"[..32]
            : safe;
    }
}
