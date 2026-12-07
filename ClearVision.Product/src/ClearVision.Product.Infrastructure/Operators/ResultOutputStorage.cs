using System.Globalization;
using System.Text;

namespace ClearVision.Product.Infrastructure.Operators;

public sealed record ResultOutputStorageHealth(
    string RootDirectory,
    int FileCount,
    long TotalBytes,
    DateTimeOffset? OldestFileAtUtc,
    long TrimmedFileCount,
    bool GapDetected,
    bool Degraded,
    DateTimeOffset? LastSuccessfulCleanupAtUtc);

public interface IResultOutputStorage
{
    string Save(string formattedText, string format);
    ResultOutputStorageHealth GetHealth();
}

/// <summary>
/// Server-owned result-output storage. The operator never accepts a path, and
/// all cleanup is limited to this manifest-owned root.
/// </summary>
public sealed class ResultOutputStorage : IResultOutputStorage
{
    private const string OwnershipManifestName = ".clearvision-result-output.manifest";
    private const string OwnershipManifestContents = "ClearVision.ResultOutput.v1";
    private readonly object _gate = new();
    private readonly string _rootDirectory;
    private readonly int _maxFiles;
    private readonly long _maxBytes;
    private readonly TimeSpan _retention;
    private readonly Func<DateTimeOffset> _utcNow;
    private readonly List<TrackedOutputFile> _indexedFiles = new();
    private bool _indexInitialized;
    private long _indexedTotalBytes;
    private int _diskScanCount;
    private long _trimmedFileCount;
    private bool _gapDetected;
    private bool _degraded;
    private DateTimeOffset? _lastSuccessfulCleanupAtUtc;

    internal int DiskScanCountForTests
    {
        get
        {
            lock (_gate)
            {
                return _diskScanCount;
            }
        }
    }

    public ResultOutputStorage(
        string? rootDirectory = null,
        int maxFiles = 500,
        long maxBytes = 64L * 1024 * 1024,
        TimeSpan? retention = null,
        Func<DateTimeOffset>? utcNow = null)
    {
        _rootDirectory = Path.GetFullPath(string.IsNullOrWhiteSpace(rootDirectory)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "ClearVision",
                "ResultOutput")
            : rootDirectory);
        _maxFiles = Math.Max(1, maxFiles);
        _maxBytes = Math.Max(1024, maxBytes);
        _retention = retention.GetValueOrDefault(TimeSpan.FromDays(7));
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
    }

    public string Save(string formattedText, string format)
    {
        ArgumentNullException.ThrowIfNull(formattedText);
        var extension = ResolveExtension(format);
        var encodedLength = Encoding.UTF8.GetByteCount(formattedText);
        if (encodedLength > _maxBytes)
        {
            throw new InvalidOperationException("RESULT_OUTPUT_QUOTA_EXCEEDED: one output exceeds the governed byte quota.");
        }

        lock (_gate)
        {
            EnsureOwnedRootLocked();
            EnsureIndexInitializedLocked();
            CleanupLocked(encodedLength, incomingFileCount: 1);
            var now = _utcNow();
            var directory = Path.Combine(_rootDirectory, now.ToString("yyyyMMdd", CultureInfo.InvariantCulture));
            Directory.CreateDirectory(directory);
            var filePath = Path.Combine(directory, $"result_{now:HHmmssfff}_{Guid.NewGuid():N}{extension}");
            File.WriteAllText(filePath, formattedText, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.SetLastWriteTimeUtc(filePath, now.UtcDateTime);
            TrackSavedFileLocked(new TrackedOutputFile(filePath, encodedLength, now.UtcDateTime));
            return filePath;
        }
    }

    public ResultOutputStorageHealth GetHealth()
    {
        lock (_gate)
        {
            try
            {
                EnsureOwnedRootLocked();
                RefreshIndexFromDiskLocked();
                CleanupLocked(incomingBytes: 0);
                return new ResultOutputStorageHealth(
                    _rootDirectory,
                    _indexedFiles.Count,
                    _indexedTotalBytes,
                    _indexedFiles.Count == 0 ? null : new DateTimeOffset(_indexedFiles[0].LastWriteTimeUtc, TimeSpan.Zero),
                    _trimmedFileCount,
                    _gapDetected,
                    _degraded,
                    _lastSuccessfulCleanupAtUtc);
            }
            catch
            {
                _degraded = true;
                return new ResultOutputStorageHealth(
                    _rootDirectory,
                    0,
                    0,
                    null,
                    _trimmedFileCount,
                    _gapDetected,
                    true,
                    _lastSuccessfulCleanupAtUtc);
            }
        }
    }

    private void EnsureIndexInitializedLocked()
    {
        if (!_indexInitialized)
        {
            RefreshIndexFromDiskLocked();
        }
    }

    private void RefreshIndexFromDiskLocked()
    {
        _indexedFiles.Clear();
        _indexedTotalBytes = 0;
        _diskScanCount++;

        if (Directory.Exists(_rootDirectory))
        {
            foreach (var path in Directory.EnumerateFiles(_rootDirectory, "*", SearchOption.AllDirectories))
            {
                if (string.Equals(Path.GetFileName(path), OwnershipManifestName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var info = new FileInfo(path);
                if (!IsWithinOwnedRoot(info.FullName))
                {
                    continue;
                }

                _indexedFiles.Add(new TrackedOutputFile(info.FullName, info.Length, info.LastWriteTimeUtc));
                _indexedTotalBytes += info.Length;
            }

            _indexedFiles.Sort(CompareTrackedFiles);
        }

        _indexInitialized = true;
    }

    private void TrackSavedFileLocked(TrackedOutputFile entry)
    {
        _indexedTotalBytes += entry.Length;
        if (_indexedFiles.Count == 0 || CompareTrackedFiles(_indexedFiles[^1], entry) <= 0)
        {
            _indexedFiles.Add(entry);
            return;
        }

        var insertIndex = _indexedFiles.BinarySearch(entry, Comparer<TrackedOutputFile>.Create(CompareTrackedFiles));
        if (insertIndex < 0)
        {
            insertIndex = ~insertIndex;
        }

        _indexedFiles.Insert(insertIndex, entry);
    }

    private void CleanupLocked(long incomingBytes, int incomingFileCount = 0)
    {
        var now = _utcNow();
        var cutoffUtc = (now - (_retention <= TimeSpan.Zero ? TimeSpan.FromDays(7) : _retention)).UtcDateTime;

        while (_indexedFiles.Count > 0 && _indexedFiles[0].LastWriteTimeUtc < cutoffUtc)
        {
            var expired = _indexedFiles[0];
            DeleteOwnedFileLocked(expired.FullName);
            _indexedFiles.RemoveAt(0);
            _indexedTotalBytes = Math.Max(0, _indexedTotalBytes - expired.Length);
        }

        while (_indexedFiles.Count + incomingFileCount > _maxFiles || _indexedTotalBytes + incomingBytes > _maxBytes)
        {
            if (_indexedFiles.Count == 0)
            {
                _degraded = true;
                throw new InvalidOperationException("RESULT_OUTPUT_QUOTA_EXCEEDED: governed output storage cannot satisfy its quota.");
            }

            var oldest = _indexedFiles[0];
            DeleteOwnedFileLocked(oldest.FullName);
            _indexedFiles.RemoveAt(0);
            _indexedTotalBytes = Math.Max(0, _indexedTotalBytes - oldest.Length);
        }

        _degraded = false;
        _lastSuccessfulCleanupAtUtc = now;
    }

    private void EnsureOwnedRootLocked()
    {
        Directory.CreateDirectory(_rootDirectory);
        var manifest = Path.Combine(_rootDirectory, OwnershipManifestName);
        if (!File.Exists(manifest))
        {
            File.WriteAllText(manifest, OwnershipManifestContents, Encoding.UTF8);
            return;
        }

        var contents = File.ReadAllText(manifest, Encoding.UTF8).Trim();
        if (!string.Equals(contents, OwnershipManifestContents, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("RESULT_OUTPUT_ROOT_NOT_OWNED: governed output root has an invalid ownership manifest.");
        }
    }

    private void DeleteOwnedFileLocked(string fullPath)
    {
        if (!IsWithinOwnedRoot(fullPath))
        {
            throw new InvalidOperationException("RESULT_OUTPUT_ROOT_ESCAPE: cleanup target is outside the governed output root.");
        }

        if (File.Exists(fullPath))
        {
            File.Delete(fullPath);
            _trimmedFileCount++;
        }

        _gapDetected = true;
    }

    private bool IsWithinOwnedRoot(string path)
    {
        var relative = Path.GetRelativePath(_rootDirectory, Path.GetFullPath(path));
        return !Path.IsPathRooted(relative) &&
               !relative.Equals("..", StringComparison.Ordinal) &&
               !relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal) &&
               !relative.StartsWith($"..{Path.AltDirectorySeparatorChar}", StringComparison.Ordinal);
    }

    private static int CompareTrackedFiles(TrackedOutputFile left, TrackedOutputFile right)
    {
        var timeCmp = left.LastWriteTimeUtc.CompareTo(right.LastWriteTimeUtc);
        return timeCmp != 0 ? timeCmp : StringComparer.OrdinalIgnoreCase.Compare(left.FullName, right.FullName);
    }

    private static string ResolveExtension(string? format) => format?.Trim().ToUpperInvariant() switch
    {
        "CSV" => ".csv",
        "TEXT" => ".txt",
        _ => ".json"
    };

    private readonly record struct TrackedOutputFile(string FullName, long Length, DateTime LastWriteTimeUtc);
}
