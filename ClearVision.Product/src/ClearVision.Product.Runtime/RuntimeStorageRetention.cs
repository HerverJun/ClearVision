using System.Globalization;
using ClearVision.Product.Runtime.Abstractions;
using Microsoft.Extensions.Logging;

namespace ClearVision.Product.Runtime;

public sealed record RuntimeAlarmNotification(
    string Code,
    string Message,
    bool IsCritical,
    DateTimeOffset OccurredAtUtc,
    string? Source = null,
    string? RecoveryAction = null);

internal sealed class RuntimeStorageRetentionManager
{
    private const long CheckIntervalTicks = TimeSpan.TicksPerMinute * 5;
    private readonly object _gate = new();
    private long _lastCheckTicks;
    private long _lastLowSpaceAlertTicks;

    public void EnforceIfDue(
        string dataRoot,
        RuntimeProfile profile,
        ILogger logger,
        Action<RuntimeAlarmNotification>? alarmCallback = null,
        bool force = false)
    {
        var nowTicks = DateTimeOffset.UtcNow.UtcTicks;
        lock (_gate)
        {
            if (!force && _lastCheckTicks > 0 && nowTicks - _lastCheckTicks < CheckIntervalTicks)
            {
                return;
            }

            _lastCheckTicks = nowTicks;
        }

        var result = EnforceRetention(dataRoot, profile.RetentionDays, profile.MinFreeSpaceGb, logger);
        if (result.LowFreeSpace)
        {
            var shouldNotify = false;
            lock (_gate)
            {
                if (_lastLowSpaceAlertTicks == 0 || nowTicks - _lastLowSpaceAlertTicks >= CheckIntervalTicks)
                {
                    _lastLowSpaceAlertTicks = nowTicks;
                    shouldNotify = true;
                }
            }

            if (shouldNotify)
            {
                alarmCallback?.Invoke(new RuntimeAlarmNotification(
                    Code: "STORAGE_LOW_SPACE",
                    Message: $"磁盘剩余空间不足（当前 {result.AvailableFreeSpaceGb:F2} GB，阈值 {Math.Max(1, profile.MinFreeSpaceGb)} GB）。",
                    IsCritical: true,
                    OccurredAtUtc: DateTimeOffset.UtcNow,
                    Source: "RuntimeStorageRetention",
                    RecoveryAction: "请检查存储路径并及时清理历史归档或下调保留天数。"));
            }
        }
    }

    public static RuntimeStorageCleanupResult EnforceRetention(
        string dataRoot,
        int retentionDays,
        int minFreeSpaceGb,
        ILogger? logger = null)
    {
        if (string.IsNullOrWhiteSpace(dataRoot) || !Directory.Exists(dataRoot))
        {
            return new RuntimeStorageCleanupResult(0, 0, false, 0);
        }

        var effectiveDays = Math.Max(1, retentionDays);
        var cutoffDate = DateTime.Now.Date.AddDays(-effectiveDays);
        var deletedFiles = 0;
        var deletedDirectories = 0;

        deletedDirectories += CleanupExpiredDateDirectories(Path.Combine(dataRoot, "images"), cutoffDate, logger);
        deletedDirectories += CleanupExpiredDateDirectories(Path.Combine(dataRoot, "runs"), cutoffDate, logger);

        var lowFreeSpace = false;
        var availableGb = 0d;
        if (minFreeSpaceGb > 0)
        {
            try
            {
                var fullPath = Path.GetFullPath(dataRoot);
                var driveRoot = Path.GetPathRoot(fullPath);
                if (!string.IsNullOrWhiteSpace(driveRoot))
                {
                    var drive = new DriveInfo(driveRoot);
                    var minFreeBytes = (long)minFreeSpaceGb * 1024L * 1024L * 1024L;
                    var availableBytes = drive.AvailableFreeSpace;
                    availableGb = availableBytes / (1024d * 1024d * 1024d);

                    if (availableBytes < minFreeBytes)
                    {
                        var removed = TrimOldestImagesForSpace(
                            Path.Combine(dataRoot, "images"),
                            drive,
                            minFreeBytes,
                            logger);
                        deletedFiles += removed;
                        availableBytes = drive.AvailableFreeSpace;
                        availableGb = availableBytes / (1024d * 1024d * 1024d);
                        lowFreeSpace = availableBytes < minFreeBytes;
                    }
                }
            }
            catch (Exception ex)
            {
                logger?.LogWarning(ex, "Failed to inspect or reclaim disk space under {DataRoot}.", dataRoot);
            }
        }

        return new RuntimeStorageCleanupResult(deletedFiles, deletedDirectories, lowFreeSpace, availableGb);
    }

    private static int CleanupExpiredDateDirectories(string rootDir, DateTime cutoffDate, ILogger? logger)
    {
        if (!Directory.Exists(rootDir))
        {
            return 0;
        }

        var removed = 0;
        foreach (var dir in Directory.EnumerateDirectories(rootDir))
        {
            var name = Path.GetFileName(dir);
            if (!DateTime.TryParseExact(name, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var dirDate))
            {
                continue;
            }

            if (dirDate >= cutoffDate)
            {
                continue;
            }

            try
            {
                Directory.Delete(dir, recursive: true);
                removed++;
            }
            catch (Exception ex)
            {
                logger?.LogWarning(ex, "Failed to delete expired runtime directory {Directory}.", dir);
            }
        }

        return removed;
    }

    private static int TrimOldestImagesForSpace(
        string imagesRoot,
        DriveInfo drive,
        long minFreeBytes,
        ILogger? logger)
    {
        if (!Directory.Exists(imagesRoot))
        {
            return 0;
        }

        var deleted = 0;
        var orderedDateDirs = Directory.EnumerateDirectories(imagesRoot)
            .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (var dateDir in orderedDateDirs)
        {
            if (drive.AvailableFreeSpace >= minFreeBytes)
            {
                break;
            }

            IEnumerable<FileInfo> files;
            try
            {
                files = new DirectoryInfo(dateDir)
                    .EnumerateFiles("*", SearchOption.AllDirectories)
                    .OrderBy(file => file.LastWriteTimeUtc);
            }
            catch (Exception ex)
            {
                logger?.LogWarning(ex, "Failed to enumerate image files under {Directory}.", dateDir);
                continue;
            }

            foreach (var file in files)
            {
                if (drive.AvailableFreeSpace >= minFreeBytes)
                {
                    break;
                }

                try
                {
                    file.Delete();
                    deleted++;
                }
                catch (Exception ex)
                {
                    logger?.LogWarning(ex, "Failed to delete archived runtime image {FilePath}.", file.FullName);
                }
            }

            try
            {
                if (!Directory.EnumerateFileSystemEntries(dateDir).Any())
                {
                    Directory.Delete(dateDir, recursive: true);
                }
            }
            catch
            {
            }
        }

        return deleted;
    }
}

public sealed record RuntimeStorageCleanupResult(
    int DeletedFileCount,
    int DeletedDirectoryCount,
    bool LowFreeSpace,
    double AvailableFreeSpaceGb);
