using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// Immutable identity of the exact ONNX bytes observed at a canonical filesystem path.
/// For production-sized models (> 64 KiB), caches the SHA-256 digest by O(1) filesystem
/// metadata (canonical path, byte length, last write UTC ticks) to avoid reading multi-hundred-MB
/// model files from disk on every inference frame, while still hashing tiny test fixtures directly
/// so same-tick in-place test mutations are always observed immediately.
/// </summary>
internal readonly record struct OnnxModelFileIdentity(
    string CanonicalPath,
    string ContentSha256)
{
    private const long MetadataMemoSizeThresholdBytes = 64 * 1024;
    private const int MaxMetadataMemoEntries = 64;

    private static readonly ConcurrentDictionary<string, CachedFileDigest> MetadataDigestCache =
        new(StringComparer.OrdinalIgnoreCase);

    private static int _fullHashComputationCount;

    internal static int FullHashComputationCountForTests => Volatile.Read(ref _fullHashComputationCount);

    public static OnnxModelFileIdentity Capture(string modelPath)
    {
        var canonicalPath = Canonicalize(modelPath);
        var fileInfo = new FileInfo(canonicalPath);
        if (fileInfo.Exists && fileInfo.Length > MetadataMemoSizeThresholdBytes)
        {
            var length = fileInfo.Length;
            var lastWriteTicks = fileInfo.LastWriteTimeUtc.Ticks;
            if (MetadataDigestCache.TryGetValue(canonicalPath, out var cached) &&
                cached.Length == length &&
                cached.LastWriteUtcTicks == lastWriteTicks)
            {
                return new OnnxModelFileIdentity(canonicalPath, cached.ContentSha256);
            }

            using var largeStream = OpenReadStream(canonicalPath);
            var digest = ComputeSha256(largeStream);
            StoreMetadataDigest(canonicalPath, length, lastWriteTicks, digest);
            return new OnnxModelFileIdentity(canonicalPath, digest);
        }

        using var stream = OpenReadStream(canonicalPath);
        return new OnnxModelFileIdentity(canonicalPath, ComputeSha256(stream));
    }

    public static OnnxModelFileSnapshot CaptureSnapshot(string modelPath)
    {
        var canonicalPath = Canonicalize(modelPath);
        var fileInfo = new FileInfo(canonicalPath);
        var lastWriteTicks = fileInfo.Exists ? fileInfo.LastWriteTimeUtc.Ticks : 0L;
        var content = File.ReadAllBytes(canonicalPath);
        Interlocked.Increment(ref _fullHashComputationCount);
        var sha256 = Convert.ToHexString(SHA256.HashData(content));
        if (content.Length > MetadataMemoSizeThresholdBytes && lastWriteTicks > 0)
        {
            StoreMetadataDigest(canonicalPath, content.Length, lastWriteTicks, sha256);
        }

        return new OnnxModelFileSnapshot(
            new OnnxModelFileIdentity(canonicalPath, sha256),
            content);
    }

    internal static void ClearMetadataCache(string? modelPath = null)
    {
        if (string.IsNullOrWhiteSpace(modelPath))
        {
            MetadataDigestCache.Clear();
            return;
        }

        var canonicalPath = Canonicalize(modelPath);
        MetadataDigestCache.TryRemove(canonicalPath, out _);
    }

    private static FileStream OpenReadStream(string canonicalPath) =>
        new(
            canonicalPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 128 * 1024,
            options: FileOptions.SequentialScan);

    private static string Canonicalize(string modelPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modelPath);
        return new FileInfo(Path.GetFullPath(modelPath)).FullName;
    }

    private static string ComputeSha256(Stream stream)
    {
        Interlocked.Increment(ref _fullHashComputationCount);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private static void StoreMetadataDigest(string canonicalPath, long length, long lastWriteTicks, string sha256)
    {
        if (MetadataDigestCache.Count >= MaxMetadataMemoEntries && !MetadataDigestCache.ContainsKey(canonicalPath))
        {
            MetadataDigestCache.Clear();
        }

        MetadataDigestCache[canonicalPath] = new CachedFileDigest(length, lastWriteTicks, sha256);
    }

    private readonly record struct CachedFileDigest(long Length, long LastWriteUtcTicks, string ContentSha256);
}

internal sealed record OnnxModelFileSnapshot(
    OnnxModelFileIdentity Identity,
    byte[] Content);
