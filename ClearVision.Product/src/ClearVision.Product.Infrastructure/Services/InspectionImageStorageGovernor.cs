using System.Globalization;
using System.Text;
using ClearVision.Product.Application.Services;
using ClearVision.Product.Core.Entities;

namespace ClearVision.Product.Infrastructure.Services;

internal sealed class InspectionImageStorageGovernor
{
    private const string OwnershipManifestName = ".clearvision-inspection-images.manifest";
    private const string OwnershipManifestContents = "ClearVision.InspectionImages.v1";
    private const int SyncPeriodOperations = 200;
    private static readonly TimeSpan SyncPeriodInterval = TimeSpan.FromMinutes(5);

    private readonly object _gate = new();
    private readonly IInspectionStorageFreeSpaceProvider _freeSpaceProvider;
    private readonly Func<DateTimeOffset> _utcNow;
    private readonly Dictionary<string, ManagedRootState> _roots = new(StringComparer.OrdinalIgnoreCase);
    private long _trimmedFileCount;
    private bool _gapDetected;
    private bool _degraded;
    private DateTimeOffset? _lastSuccessfulCleanupAtUtc;

    public InspectionImageStorageGovernor(
        IInspectionStorageFreeSpaceProvider? freeSpaceProvider = null,
        Func<DateTimeOffset>? utcNow = null)
    {
        _freeSpaceProvider = freeSpaceProvider ?? new DriveInspectionStorageFreeSpaceProvider();
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
    }

    public bool TryPrepareRoot(StorageConfig storage, string candidateRoot, out string managedRoot) =>
        TryPrepareRootCore(storage, candidateRoot, forceFullSync: false, out managedRoot);

    public void EnsureProductionStartAllowed(StorageConfig storage)
    {
        lock (_gate)
        {
            var failures = new List<string>();
            foreach (var candidateRoot in InspectionImagePersistencePaths.ResolveImageSaveRoots(storage.ImageSavePath))
            {
                if (TryPrepareRootCore(storage, candidateRoot, forceFullSync: true, out var managedRoot))
                {
                    return;
                }

                failures.Add(string.IsNullOrWhiteSpace(managedRoot) ? candidateRoot : managedRoot);
            }

            var configuredMinimum = Math.Max(0, storage.MinFreeSpaceGb);
            throw new InvalidOperationException(
                $"INSPECTION_STORAGE_START_BLOCKED: no managed image root meets MinFreeSpaceGb={configuredMinimum}. Roots={string.Join(";", failures)}.");
        }
    }

    public void RecordImagePersisted(string managedRoot, string filePath, long fileBytes, DateTimeOffset? timestampUtc = null)
    {
        if (string.IsNullOrWhiteSpace(managedRoot) || string.IsNullOrWhiteSpace(filePath))
        {
            return;
        }

        lock (_gate)
        {
            if (!_roots.TryGetValue(managedRoot, out var state))
            {
                return;
            }

            var writtenAtUtc = timestampUtc ?? _utcNow();
            var entry = new TrackedImageFile(filePath, Math.Max(0L, fileBytes), writtenAtUtc);
            state.Files.Add(entry);
            state.FileCount++;
            state.TotalBytes += entry.SizeBytes;
            state.OperationsSinceSync++;
            if (!state.OldestImageAtUtc.HasValue || writtenAtUtc < state.OldestImageAtUtc.Value)
            {
                state.OldestImageAtUtc = writtenAtUtc;
            }
        }
    }

    public InspectionImageStorageHealth GetHealth()
    {
        lock (_gate)
        {
            var states = _roots.Values.ToList();
            return new InspectionImageStorageHealth(
                states.Count,
                states.Sum(root => root.FileCount),
                states.Sum(root => root.TotalBytes),
                states.Count == 0 ? null : states.Where(root => root.OldestImageAtUtc.HasValue).Select(root => root.OldestImageAtUtc).Min(),
                _trimmedFileCount,
                _gapDetected,
                _degraded || states.Any(root => root.Degraded),
                states.Select(root => root.AvailableFreeBytes).FirstOrDefault(bytes => bytes.HasValue),
                _lastSuccessfulCleanupAtUtc);
        }
    }

    private bool TryPrepareRootCore(
        StorageConfig storage,
        string candidateRoot,
        bool forceFullSync,
        out string managedRoot)
    {
        lock (_gate)
        {
            managedRoot = string.Empty;
            try
            {
                managedRoot = EnsureManagedRootLocked(candidateRoot);
                var now = _utcNow();
                var currentDay = DateOnly.FromDateTime(now.UtcDateTime.Date);
                var hasState = _roots.TryGetValue(managedRoot, out var state);
                var needsSync = forceFullSync ||
                    !hasState ||
                    state!.LastSyncDay != currentDay ||
                    state.OperationsSinceSync >= SyncPeriodOperations ||
                    (now - state.LastFullSyncAtUtc) >= SyncPeriodInterval;

                if (needsSync)
                {
                    state = CleanupAndMeasureLocked(managedRoot, storage.RetentionDays, now, currentDay);
                    _roots[managedRoot] = state;
                }
                else
                {
                    state!.AvailableFreeBytes = _freeSpaceProvider.GetAvailableFreeBytes(managedRoot);
                }

                var minimumFreeBytes = Math.Max(0L, storage.MinFreeSpaceGb) * 1024L * 1024L * 1024L;
                if (minimumFreeBytes > 0)
                {
                    if (!state.AvailableFreeBytes.HasValue)
                    {
                        state.Degraded = true;
                        _degraded = true;
                        return false;
                    }

                    if (state.AvailableFreeBytes.Value < minimumFreeBytes)
                    {
                        TrimOldestForFreeSpaceLocked(managedRoot, state, minimumFreeBytes);
                        if (!state.AvailableFreeBytes.HasValue || state.AvailableFreeBytes.Value < minimumFreeBytes)
                        {
                            state.Degraded = true;
                            _degraded = true;
                            return false;
                        }
                    }
                }

                state.Degraded = false;
                _degraded = _roots.Values.Any(root => root.Degraded);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                if (!string.IsNullOrWhiteSpace(managedRoot))
                {
                    _roots[managedRoot] = new ManagedRootState
                    {
                        Degraded = true,
                        LastFullSyncAtUtc = _utcNow(),
                        LastSyncDay = DateOnly.FromDateTime(_utcNow().UtcDateTime.Date)
                    };
                }

                _degraded = true;
                return false;
            }
        }
    }

    private string EnsureManagedRootLocked(string candidateRoot)
    {
        var normalizedCandidate = Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidateRoot));
        Directory.CreateDirectory(normalizedCandidate);
        if (HasValidManifest(normalizedCandidate))
        {
            return normalizedCandidate;
        }

        var manifestPath = Path.Combine(normalizedCandidate, OwnershipManifestName);
        if (File.Exists(manifestPath))
        {
            throw new IOException("INSPECTION_IMAGE_ROOT_NOT_OWNED: image root has an invalid ownership manifest.");
        }

        if (!Directory.EnumerateFileSystemEntries(normalizedCandidate).Any())
        {
            WriteManifest(normalizedCandidate);
            return normalizedCandidate;
        }

        // An administrator may configure an existing broad directory. Never claim or
        // recursively clean it. A dedicated child gives ClearVision an owned boundary.
        var managedChild = Path.Combine(normalizedCandidate, InspectionImagePersistencePolicy.ManagedSubdirectoryName);
        Directory.CreateDirectory(managedChild);
        if (!HasValidManifest(managedChild))
        {
            var childManifest = Path.Combine(managedChild, OwnershipManifestName);
            if (File.Exists(childManifest))
            {
                throw new IOException("INSPECTION_IMAGE_ROOT_NOT_OWNED: managed image child has an invalid ownership manifest.");
            }

            if (Directory.EnumerateFileSystemEntries(managedChild).Any())
            {
                throw new IOException("INSPECTION_IMAGE_ROOT_NOT_EMPTY: managed image child cannot be safely claimed.");
            }

            WriteManifest(managedChild);
        }

        return managedChild;
    }

    private ManagedRootState CleanupAndMeasureLocked(
        string managedRoot,
        int retentionDays,
        DateTimeOffset now,
        DateOnly currentDay)
    {
        if (!HasValidManifest(managedRoot))
        {
            throw new IOException("INSPECTION_IMAGE_ROOT_NOT_OWNED: cleanup requires a valid ownership manifest.");
        }

        var cutoffDate = retentionDays > 0
            ? currentDay.AddDays(-Math.Min(retentionDays, 3650))
            : (DateOnly?)null;

        foreach (var dayDirectory in Directory.EnumerateDirectories(managedRoot))
        {
            if (!TryGetOwnedDateDirectory(dayDirectory, out var day))
            {
                continue;
            }

            if (cutoffDate.HasValue && day < cutoffDate.Value)
            {
                var files = CountOwnedImageFiles(dayDirectory);
                Directory.Delete(dayDirectory, recursive: true);
                _trimmedFileCount += files;
                _gapDetected = _gapDetected || files > 0;
            }
        }

        var filesAfterCleanup = EnumerateOwnedImageFiles(managedRoot)
            .Select(file => new TrackedImageFile(
                file.FullName,
                file.Length,
                new DateTimeOffset(file.LastWriteTimeUtc, TimeSpan.Zero)))
            .OrderBy(item => item.LastWriteTimeUtc)
            .ThenBy(item => item.FilePath, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var state = new ManagedRootState
        {
            FileCount = filesAfterCleanup.Count,
            TotalBytes = filesAfterCleanup.Sum(file => file.SizeBytes),
            OldestImageAtUtc = filesAfterCleanup.Count == 0 ? null : filesAfterCleanup[0].LastWriteTimeUtc,
            AvailableFreeBytes = _freeSpaceProvider.GetAvailableFreeBytes(managedRoot),
            Degraded = false,
            LastFullSyncAtUtc = now,
            LastSyncDay = currentDay,
            OperationsSinceSync = 0,
            Files = filesAfterCleanup
        };
        _lastSuccessfulCleanupAtUtc = now;
        return state;
    }

    private void TrimOldestForFreeSpaceLocked(
        string managedRoot,
        ManagedRootState state,
        long minimumFreeBytes)
    {
        if (!HasValidManifest(managedRoot) || state.Files.Count == 0)
        {
            return;
        }

        var deletedAny = false;
        while (state.Files.Count > 0)
        {
            var freeBytes = _freeSpaceProvider.GetAvailableFreeBytes(managedRoot);
            state.AvailableFreeBytes = freeBytes;
            if (!freeBytes.HasValue || freeBytes.Value >= minimumFreeBytes)
            {
                break;
            }

            var oldest = state.Files[0];
            state.Files.RemoveAt(0);
            try
            {
                if (File.Exists(oldest.FilePath))
                {
                    File.Delete(oldest.FilePath);
                    deletedAny = true;
                    _trimmedFileCount++;
                    _gapDetected = true;
                    CleanupEmptyParentDirectories(managedRoot, Path.GetDirectoryName(oldest.FilePath));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Skip locked files and continue attempting older/next entries.
            }

            state.FileCount = Math.Max(0, state.FileCount - 1);
            state.TotalBytes = Math.Max(0L, state.TotalBytes - oldest.SizeBytes);
        }

        state.OldestImageAtUtc = state.Files.Count == 0
            ? null
            : state.Files[0].LastWriteTimeUtc;

        if (deletedAny)
        {
            state.AvailableFreeBytes = _freeSpaceProvider.GetAvailableFreeBytes(managedRoot);
            _lastSuccessfulCleanupAtUtc = _utcNow();
        }
    }

    private static void CleanupEmptyParentDirectories(string managedRoot, string? statusDirectory)
    {
        if (string.IsNullOrWhiteSpace(statusDirectory))
        {
            return;
        }

        var normalizedRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(managedRoot));
        var current = Path.TrimEndingDirectorySeparator(Path.GetFullPath(statusDirectory));
        while (!string.IsNullOrWhiteSpace(current) &&
               !string.Equals(current, normalizedRoot, StringComparison.OrdinalIgnoreCase) &&
               current.StartsWith(normalizedRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            if (Directory.Exists(current) && !Directory.EnumerateFileSystemEntries(current).Any())
            {
                Directory.Delete(current, recursive: false);
                current = Path.GetDirectoryName(current);
                continue;
            }

            break;
        }
    }

    private static bool HasValidManifest(string root)
    {
        var manifestPath = Path.Combine(root, OwnershipManifestName);
        return File.Exists(manifestPath) &&
               string.Equals(
                   File.ReadAllText(manifestPath, Encoding.UTF8).Trim(),
                   OwnershipManifestContents,
                   StringComparison.Ordinal);
    }

    private static void WriteManifest(string root)
    {
        File.WriteAllText(
            Path.Combine(root, OwnershipManifestName),
            OwnershipManifestContents,
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    private static bool TryGetOwnedDateDirectory(string path, out DateOnly day)
    {
        return DateOnly.TryParseExact(
            Path.GetFileName(path),
            "yyyyMMdd",
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out day);
    }

    private static int CountOwnedImageFiles(string dayDirectory) => Directory
        .EnumerateDirectories(dayDirectory)
        .Where(statusDirectory => Path.GetFileName(statusDirectory) is "OK" or "NG" or "ERROR")
        .SelectMany(statusDirectory => Directory.EnumerateFiles(statusDirectory, "*", SearchOption.TopDirectoryOnly))
        .Count();

    private static IEnumerable<FileInfo> EnumerateOwnedImageFiles(string managedRoot)
    {
        foreach (var dayDirectory in Directory.EnumerateDirectories(managedRoot))
        {
            if (!TryGetOwnedDateDirectory(dayDirectory, out _))
            {
                continue;
            }

            foreach (var statusDirectory in Directory.EnumerateDirectories(dayDirectory))
            {
                var status = Path.GetFileName(statusDirectory);
                if (status is not ("OK" or "NG" or "ERROR"))
                {
                    continue;
                }

                foreach (var file in Directory.EnumerateFiles(statusDirectory, "*", SearchOption.TopDirectoryOnly))
                {
                    yield return new FileInfo(file);
                }
            }
        }
    }

    private sealed class ManagedRootState
    {
        public int FileCount { get; set; }
        public long TotalBytes { get; set; }
        public DateTimeOffset? OldestImageAtUtc { get; set; }
        public long? AvailableFreeBytes { get; set; }
        public bool Degraded { get; set; }
        public DateTimeOffset LastFullSyncAtUtc { get; set; }
        public DateOnly LastSyncDay { get; set; }
        public int OperationsSinceSync { get; set; }
        public List<TrackedImageFile> Files { get; set; } = [];
    }

    private sealed record TrackedImageFile(
        string FilePath,
        long SizeBytes,
        DateTimeOffset LastWriteTimeUtc);
}

public sealed class DriveInspectionStorageFreeSpaceProvider : IInspectionStorageFreeSpaceProvider
{
    public long? GetAvailableFreeBytes(string path)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(path));
            return string.IsNullOrWhiteSpace(root) ? null : new DriveInfo(root).AvailableFreeSpace;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }
}
