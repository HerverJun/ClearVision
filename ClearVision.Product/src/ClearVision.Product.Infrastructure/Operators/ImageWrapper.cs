using System.Buffers;
using System.Runtime.InteropServices;
using System.Text.Json;
using ClearVision.Product.Infrastructure.Memory;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// Image data wrapper with ref-count lifecycle and CoW support.
/// Memory policy: keep only one strong representation (Mat or bytes) to avoid dual-cache peaks.
/// </summary>
public sealed class ImageWrapper : IDisposable
{
    private const int DefaultMaxExtractedImageBytes = 25 * 1024 * 1024;

    private Mat? _mat;
    private int _refCount = 1;
    private readonly object _lock = new();
    private bool _disposed;
    private byte[]? _bytes;
    private readonly MatPool _pool;
    private readonly bool _ownsMat = true;
    private ImageWrapper? _parentOwner;

    public int Width => GetMat().Width;
    public int Height => GetMat().Height;
    public int Channels => GetMat().Channels();

    public ImageWrapper(Mat mat, MatPool? pool = null)
    {
        _mat = mat ?? throw new ArgumentNullException(nameof(mat));
        _pool = pool ?? MatPool.Shared;
        _ownsMat = true;
    }

    public ImageWrapper(byte[] bytes, MatPool? pool = null)
    {
        _bytes = bytes ?? throw new ArgumentNullException(nameof(bytes));
        _pool = pool ?? MatPool.Shared;
        _ownsMat = true;
    }

    private ImageWrapper(Mat externalMat, bool ownsMat, MatPool? pool = null)
    {
        _mat = externalMat ?? throw new ArgumentNullException(nameof(externalMat));
        _pool = pool ?? MatPool.Shared;
        _ownsMat = ownsMat;
    }

    private ImageWrapper(Mat sharedHeader, ImageWrapper parentOwner)
    {
        _mat = sharedHeader ?? throw new ArgumentNullException(nameof(sharedHeader));
        _pool = MatPool.Shared;
        _ownsMat = true;
        _parentOwner = parentOwner ?? throw new ArgumentNullException(nameof(parentOwner));
    }

    internal bool OwnsMat => _ownsMat;

    internal bool IsSharedView => _parentOwner != null;

    internal int SharedViewDepth
    {
        get
        {
            var depth = 0;
            var current = _parentOwner;
            while (current != null)
            {
                depth++;
                current = current._parentOwner;
            }

            return depth;
        }
    }

    /// <summary>
    /// Creates a zero-copy read-only view wrapper that pins this parent ImageWrapper via AddRef()
    /// until the view itself is released or disposed, preventing premature MatPool return while
    /// isolating independent Dispose() calls on the view.
    /// </summary>
    public ImageWrapper CreateSharedView()
    {
        AddRef();
        try
        {
            var mat = GetMat();
            var viewHeader = new Mat(mat, new Rect(0, 0, mat.Width, mat.Height));
            return new ImageWrapper(viewHeader, this);
        }
        catch
        {
            Release();
            throw;
        }
    }

    public Mat MatReadOnly
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return GetMat();
        }
    }

    public Mat GetMat()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (_mat != null)
            return _mat;

        lock (_lock)
        {
            if (_mat != null)
                return _mat;

            if (_bytes == null)
                throw new InvalidOperationException("Image data is empty and cannot be decoded.");

            var decoded = Cv2.ImDecode(_bytes, ImreadModes.Unchanged);
            if (decoded == null || decoded.Empty())
            {
                decoded?.Dispose();
                throw new InvalidOperationException("Failed to decode image bytes.");
            }

            _mat = decoded;

            // Switch to Mat representation and release encoded cache to avoid dual-cache memory pressure.
            _bytes = null;
            return _mat;
        }
    }

    /// <summary>
    /// CoW write access.
    /// When multiple holders exist or the underlying Mat is borrowed externally, returns an independent pooled Mat copy.
    /// </summary>
    public Mat GetWritableMat()
    {
        Mat mat;
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            mat = GetMat();
            if (_refCount == 1 && _parentOwner == null && _ownsMat)
                return mat;
        }

        var pooledMat = _pool.Rent(mat.Width, mat.Height, mat.Type());
        try
        {
            mat.CopyTo(pooledMat);
            return pooledMat;
        }
        catch
        {
            _pool.Return(pooledMat);
            throw;
        }
    }

    /// <summary>
    /// Prevents Use-After-Return pool aliasing when an operator obtains an in-place Mat via
    /// GetWritableMat() (with RefCount == 1) and wraps that same Mat into a new output ImageWrapper.
    /// </summary>
    internal void DetachOrIsolateSharedMat(ImageWrapper outputWrapper)
    {
        if (ReferenceEquals(this, outputWrapper))
            return;

        lock (_lock)
        {
            if (_disposed || _mat == null || _mat.IsDisposed)
                return;

            lock (outputWrapper._lock)
            {
                if (outputWrapper._disposed || outputWrapper._mat == null || !ReferenceEquals(_mat, outputWrapper._mat))
                    return;

                if (_refCount == 1 && _ownsMat)
                {
                    // Ownership of _mat transfers to outputWrapper; this wrapper is about to be released.
                    _mat = null;
                }
                else
                {
                    // Multiple holders or borrowed external Mat: isolate outputWrapper onto its own pooled copy.
                    var isolated = outputWrapper._pool.Rent(_mat.Width, _mat.Height, _mat.Type());
                    try
                    {
                        _mat.CopyTo(isolated);
                        outputWrapper._mat = isolated;
                    }
                    catch
                    {
                        outputWrapper._pool.Return(isolated);
                        throw;
                    }
                }
            }
        }
    }

    public ImageWrapper AddRef()
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_refCount <= 0)
                throw new ObjectDisposedException(nameof(ImageWrapper));

            checked
            {
                _refCount++;
            }
        }

        return this;
    }

    public void Release()
    {
        ImageWrapper? parentToRelease = null;
        lock (_lock)
        {
            if (_refCount <= 0)
                throw new InvalidOperationException("[ImageWrapper] RefCount became negative (double release detected).");

            _refCount--;
            if (_refCount == 0)
            {
                parentToRelease = DisposeCoreLocked();
            }
        }

        parentToRelease?.Release();
    }

    public int RefCount
    {
        get
        {
            lock (_lock)
            {
                return _refCount;
            }
        }
    }

    /// <summary>
    /// Returns PNG bytes by default, safely degrading float/signed/2-channel Mats into an 8-bit visualization snapshot.
    /// Cache is kept only for bytes-only wrappers; once Mat exists we avoid persisting bytes cache.
    /// </summary>
    public byte[] GetBytes()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (_bytes != null && _mat == null)
            return _bytes;

        lock (_lock)
        {
            if (_bytes != null && _mat == null)
                return _bytes;

            var mat = GetMat();
            return EncodeMatForSnapshot(mat, ".png");
        }
    }

    public byte[] GetBytes(string? extension)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var normalizedExtension = NormalizeSnapshotExtension(extension);

        if (_bytes != null && _mat == null && CanReuseEncodedBytesDirectly(_bytes, normalizedExtension))
            return _bytes;

        lock (_lock)
        {
            if (_bytes != null && _mat == null && CanReuseEncodedBytesDirectly(_bytes, normalizedExtension))
                return _bytes;

            var mat = GetMat();
            return EncodeMatForSnapshot(mat, normalizedExtension);
        }
    }

    public byte[] ToBytes()
    {
        return GetBytes();
    }

    public bool IsDecoded => _mat != null;

    internal byte[]? PeekEncodedBytesIfUndecoded()
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _mat == null && _bytes != null ? _bytes.ToArray() : null;
        }
    }

    public void Dispose()
    {
        ImageWrapper? parentToRelease;
        lock (_lock)
        {
            _refCount = 0;
            parentToRelease = DisposeCoreLocked();
        }

        parentToRelease?.Release();
        GC.SuppressFinalize(this);
    }

    private ImageWrapper? DisposeCoreLocked()
    {
        if (_disposed)
            return null;

        _disposed = true;

        if (_parentOwner != null)
        {
            _mat?.Dispose();
            _mat = null;
            _bytes = null;
            var parent = _parentOwner;
            _parentOwner = null;
            return parent;
        }

        if (_ownsMat && _mat != null && !_mat.IsDisposed)
            _pool.Return(_mat);

        _mat = null;
        _bytes = null;
        return null;
    }

    public static ImageWrapper FromBytes(byte[] bytes, MatPool? pool = null)
    {
        return new ImageWrapper(bytes, pool);
    }

    /// <summary>
    /// Creates a non-owning wrapper over an externally managed <see cref="Mat"/>.
    /// Releasing or disposing this wrapper neither returns the <see cref="Mat"/> to <see cref="MatPool.Shared"/>
    /// nor disposes the caller's <see cref="Mat"/>.
    /// </summary>
    internal static ImageWrapper WrapExternalMat(Mat mat)
    {
        return new ImageWrapper(mat, ownsMat: false);
    }

    public static bool TryGetFromObject(object? value, out ImageWrapper? image)
    {
        return TryGetFromObject(value, out image, out _);
    }

    public static bool TryGetFromObject(object? value, out ImageWrapper? image, out bool ownsCreatedWrapper)
    {
        image = null;
        ownsCreatedWrapper = false;

        if (value == null)
            return false;

        if (value is ImageWrapper wrapper)
        {
            image = wrapper;
            return true;
        }

        if (value is byte[] bytes)
        {
            image = new ImageWrapper(bytes);
            ownsCreatedWrapper = true;
            return true;
        }

        if (value is Mat mat)
        {
            image = new ImageWrapper(mat, ownsMat: false);
            return true;
        }

        return false;
    }

    public static bool TryGetFromInputs(Dictionary<string, object>? inputs, string key, out ImageWrapper? image)
    {
        image = null;

        if (inputs == null)
            return false;
        if (!inputs.TryGetValue(key, out var value))
            return false;

        return TryGetFromObject(value, out image);
    }

    public static implicit operator byte[](ImageWrapper wrapper)
    {
        if (wrapper == null)
            throw new ArgumentNullException(nameof(wrapper));
        return wrapper.GetBytes();
    }

    public static string NormalizeSnapshotExtension(string? extension)
    {
        return ClearVision.Product.Core.Services.DebugOptions.NormalizeImageFormat(extension);
    }

    /// <summary>
    /// Safely encodes any <see cref="Mat"/> into an image snapshot of the requested format:
    /// - Standard <c>CV_8U</c> (1/3/4 channels, converting BGRA to BGR for JPEG) and <c>CV_16U</c> (1/3/4 channels for PNG/TIFF) encode directly.
    /// - 2-channel <see cref="Mat"/>s are converted to 1-channel magnitude <c>Magnitude(ch0, ch1)</c>.
    /// - Floating-point, signed, or non-natively-supported depths scrub <c>NaN</c>/<c>Inf</c> to 0 and linearly map valid finite <c>[min, max]</c> into <c>[0, 255]</c> <c>CV_8U</c>.
    /// </summary>
    public static byte[] EncodeMatForSnapshot(Mat mat, string? extension = ".png")
    {
        ArgumentNullException.ThrowIfNull(mat);
        if (mat.IsDisposed)
            throw new ObjectDisposedException(nameof(Mat));

        if (mat.Empty() || mat.Rows <= 0 || mat.Cols <= 0)
            return Array.Empty<byte>();

        var normalizedExtension = NormalizeSnapshotExtension(extension);
        var channels = mat.Channels();
        var depth = mat.Depth();
        var isStandardChannels = channels is 1 or 3 or 4;
        var isJpeg = normalizedExtension is ".jpg" or ".jpeg";

        if (depth == MatType.CV_8U && isStandardChannels)
        {
            if (channels == 4 && isJpeg)
            {
                using var bgr = new Mat();
                Cv2.CvtColor(mat, bgr, ColorConversionCodes.BGRA2BGR);
                return bgr.ToBytes(normalizedExtension);
            }

            return mat.ToBytes(normalizedExtension);
        }

        if (depth == MatType.CV_16U &&
            isStandardChannels &&
            normalizedExtension is ".png" or ".tif" or ".tiff")
        {
            return mat.ToBytes(normalizedExtension);
        }

        var rawContiguous = CopyMatToContiguousBytes(mat);
        var visBytes = NormalizeContiguousPixelsTo8Bit(
            rawContiguous,
            mat.Cols,
            mat.Rows,
            channels,
            depth,
            out var outChannels);

        var visType = MatType.MakeType(MatType.CV_8U, outChannels);
        using var visMat = CreateMatFromContiguousBytes(mat.Rows, mat.Cols, visType, visBytes);
        if (outChannels == 4 && isJpeg)
        {
            using var bgr = new Mat();
            Cv2.CvtColor(visMat, bgr, ColorConversionCodes.BGRA2BGR);
            return bgr.ToBytes(normalizedExtension);
        }

        return visMat.ToBytes(normalizedExtension);
    }

    internal static byte[] CopyMatToContiguousBytes(Mat mat)
    {
        ArgumentNullException.ThrowIfNull(mat);
        if (mat.IsDisposed)
            throw new ObjectDisposedException(nameof(Mat));

        if (mat.Empty() || mat.Rows <= 0 || mat.Cols <= 0)
            return Array.Empty<byte>();

        var rows = mat.Rows;
        var cols = mat.Cols;
        var elemSize = (int)mat.ElemSize();
        var rowBytes = checked(cols * elemSize);
        var totalBytes = checked(rows * rowBytes);
        var buffer = new byte[totalBytes];
        var step = mat.Step();

        if (mat.IsContinuous() || step == rowBytes)
        {
            Marshal.Copy(mat.Data, buffer, 0, totalBytes);
            return buffer;
        }

        var baseAddress = mat.Data.ToInt64();
        for (var r = 0; r < rows; r++)
        {
            var rowPtr = new IntPtr(checked(baseAddress + (r * step)));
            Marshal.Copy(rowPtr, buffer, r * rowBytes, rowBytes);
        }

        return buffer;
    }

    internal static Mat CreateMatFromContiguousBytes(
        int rows,
        int cols,
        MatType type,
        byte[] rawBytes,
        MatPool? pool = null)
    {
        if (rows <= 0 || cols <= 0)
        {
            return new Mat(0, 0, type);
        }

        var mat = pool != null
            ? pool.Rent(width: cols, height: rows, type: type)
            : new Mat(rows, cols, type);

        try
        {
            var elemSize = (int)mat.ElemSize();
            var rowBytes = checked(cols * elemSize);
            var totalBytes = checked(rows * rowBytes);
            if (rawBytes.Length < totalBytes)
            {
                throw new ArgumentException($"Raw pixel buffer ({rawBytes.Length} bytes) is smaller than expected {totalBytes} bytes.", nameof(rawBytes));
            }

            var step = mat.Step();
            if (mat.IsContinuous() || step == rowBytes)
            {
                Marshal.Copy(rawBytes, 0, mat.Data, totalBytes);
                return mat;
            }

            var baseAddress = mat.Data.ToInt64();
            for (var r = 0; r < rows; r++)
            {
                var rowPtr = new IntPtr(checked(baseAddress + (r * step)));
                Marshal.Copy(rawBytes, r * rowBytes, rowPtr, rowBytes);
            }

            return mat;
        }
        catch
        {
            if (pool != null)
            {
                pool.Return(mat);
            }
            else
            {
                mat.Dispose();
            }

            throw;
        }
    }

    /// <summary>
    /// Pure-managed normalization of contiguous raw pixel buffer into 8-bit visualization samples.
    /// </summary>
    internal static byte[] NormalizeContiguousPixelsTo8Bit(
        ReadOnlySpan<byte> rawContiguous,
        int width,
        int height,
        int channels,
        int depth,
        out int outChannels)
    {
        var pixelCount = checked(width * height);
        if (pixelCount <= 0 || channels <= 0)
        {
            outChannels = 1;
            return Array.Empty<byte>();
        }

        var bytesPerElement = GetDepthByteSize(depth);
        var requiredBytes = checked(pixelCount * channels * bytesPerElement);
        if (rawContiguous.Length < requiredBytes)
        {
            throw new ArgumentException($"Raw pixel buffer ({rawContiguous.Length} bytes) is smaller than expected {requiredBytes} bytes.");
        }

        if (channels == 2)
        {
            outChannels = 1;
            var rented = ArrayPool<double>.Shared.Rent(pixelCount);
            try
            {
                var span = rented.AsSpan(0, pixelCount);
                for (var i = 0; i < pixelCount; i++)
                {
                    var ch0 = ReadChannelElementAsDouble(rawContiguous, i * 2, depth);
                    var ch1 = ReadChannelElementAsDouble(rawContiguous, (i * 2) + 1, depth);
                    span[i] = double.IsFinite(ch0) && double.IsFinite(ch1)
                        ? double.Hypot(ch0, ch1)
                        : double.NaN;
                }

                return MapFiniteRangeTo8Bit(span, depth);
            }
            finally
            {
                ArrayPool<double>.Shared.Return(rented);
            }
        }

        outChannels = channels is 1 or 3 or 4 ? channels : (channels > 4 ? 3 : 1);
        var sampleCount = checked(pixelCount * outChannels);
        var sampleBuffer = ArrayPool<double>.Shared.Rent(sampleCount);
        try
        {
            var span = sampleBuffer.AsSpan(0, sampleCount);
            if (outChannels == channels)
            {
                for (var i = 0; i < sampleCount; i++)
                {
                    span[i] = ReadChannelElementAsDouble(rawContiguous, i, depth);
                }
            }
            else
            {
                for (var p = 0; p < pixelCount; p++)
                {
                    var srcBase = p * channels;
                    var dstBase = p * outChannels;
                    for (var c = 0; c < outChannels; c++)
                    {
                        span[dstBase + c] = ReadChannelElementAsDouble(rawContiguous, srcBase + c, depth);
                    }
                }
            }

            return MapFiniteRangeTo8Bit(span, depth);
        }
        finally
        {
            ArrayPool<double>.Shared.Return(sampleBuffer);
        }
    }

    private static int GetDepthByteSize(int depth) => depth switch
    {
        MatType.CV_8U or MatType.CV_8S => 1,
        MatType.CV_16U or MatType.CV_16S => 2,
        MatType.CV_32S or MatType.CV_32F => 4,
        MatType.CV_64F => 8,
        _ => throw new NotSupportedException($"Unsupported OpenCV Mat depth value: {depth}.")
    };

    private static double ReadChannelElementAsDouble(ReadOnlySpan<byte> raw, int elementIndex, int depth) => depth switch
    {
        MatType.CV_8U => raw[elementIndex],
        MatType.CV_8S => (sbyte)raw[elementIndex],
        MatType.CV_16U => BitConverter.ToUInt16(raw.Slice(elementIndex * 2, 2)),
        MatType.CV_16S => BitConverter.ToInt16(raw.Slice(elementIndex * 2, 2)),
        MatType.CV_32S => BitConverter.ToInt32(raw.Slice(elementIndex * 4, 4)),
        MatType.CV_32F => BitConverter.ToSingle(raw.Slice(elementIndex * 4, 4)),
        MatType.CV_64F => BitConverter.ToDouble(raw.Slice(elementIndex * 8, 8)),
        _ => 0.0
    };

    private static byte[] MapFiniteRangeTo8Bit(ReadOnlySpan<double> samples, int sourceDepth)
    {
        var output = new byte[samples.Length];
        var min = double.PositiveInfinity;
        var max = double.NegativeInfinity;
        var hasFinite = false;

        for (var i = 0; i < samples.Length; i++)
        {
            var value = samples[i];
            if (!double.IsFinite(value))
            {
                continue;
            }

            hasFinite = true;
            if (value < min)
            {
                min = value;
            }

            if (value > max)
            {
                max = value;
            }
        }

        if (!hasFinite)
        {
            return output;
        }

        var range = max - min;
        if (range > 0.0)
        {
            if (double.IsFinite(range))
            {
                for (var i = 0; i < samples.Length; i++)
                {
                    var value = samples[i];
                    if (!double.IsFinite(value))
                    {
                        output[i] = 0;
                        continue;
                    }

                    var mapped = ((value - min) * 255.0) / range;
                    output[i] = (byte)Math.Clamp(Math.Round(mapped, MidpointRounding.AwayFromZero), 0.0, 255.0);
                }
            }
            else
            {
                var halfMin = min * 0.5;
                var halfRange = (max * 0.5) - halfMin;
                for (var i = 0; i < samples.Length; i++)
                {
                    var value = samples[i];
                    if (!double.IsFinite(value))
                    {
                        output[i] = 0;
                        continue;
                    }

                    var mapped = halfRange > 0.0 ? (((value * 0.5) - halfMin) * 255.0) / halfRange : 0.0;
                    output[i] = (byte)Math.Clamp(Math.Round(mapped, MidpointRounding.AwayFromZero), 0.0, 255.0);
                }
            }

            return output;
        }

        byte flatValue;
        if (min <= 0.0)
        {
            flatValue = 0;
        }
        else if ((sourceDepth == MatType.CV_32F || sourceDepth == MatType.CV_64F) && min <= 1.0)
        {
            flatValue = (byte)Math.Clamp(Math.Round(min * 255.0), 0.0, 255.0);
        }
        else if (sourceDepth == MatType.CV_16U)
        {
            flatValue = (byte)Math.Clamp(Math.Round(min / 257.0), 0.0, 255.0);
        }
        else
        {
            flatValue = (byte)Math.Clamp(Math.Round(min), 0.0, 255.0);
        }

        for (var i = 0; i < samples.Length; i++)
        {
            output[i] = double.IsFinite(samples[i]) ? flatValue : (byte)0;
        }

        return output;
    }

    private static bool CanReuseEncodedBytesDirectly(byte[] bytes, string normalizedExtension)
    {
        var detectedExtension = DetectEncodedImageExtension(bytes);
        if (detectedExtension == null)
        {
            // Unknown / synthetic byte payloads in unit tests: preserve passthrough for default .png.
            return string.Equals(normalizedExtension, ".png", StringComparison.OrdinalIgnoreCase);
        }

        return detectedExtension switch
        {
            ".jpg" => normalizedExtension is ".jpg" or ".jpeg",
            ".tif" => normalizedExtension is ".tif" or ".tiff",
            _ => string.Equals(detectedExtension, normalizedExtension, StringComparison.OrdinalIgnoreCase)
        };
    }

    private static string? DetectEncodedImageExtension(byte[] bytes)
    {
        if (bytes.Length >= 8 &&
            bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47 &&
            bytes[4] == 0x0D && bytes[5] == 0x0A && bytes[6] == 0x1A && bytes[7] == 0x0A)
        {
            return ".png";
        }

        if (bytes.Length >= 3 &&
            bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF)
        {
            return ".jpg";
        }

        if (bytes.Length >= 14 &&
            bytes[0] == 0x42 && bytes[1] == 0x4D)
        {
            return ".bmp";
        }

        if (bytes.Length >= 12 &&
            bytes[0] == 0x52 && bytes[1] == 0x49 && bytes[2] == 0x46 && bytes[3] == 0x46 &&
            bytes[8] == 0x57 && bytes[9] == 0x45 && bytes[10] == 0x42 && bytes[11] == 0x50)
        {
            return ".webp";
        }

        if (bytes.Length >= 4 &&
            ((bytes[0] == 0x49 && bytes[1] == 0x49 && bytes[2] == 0x2A && bytes[3] == 0x00) ||
             (bytes[0] == 0x4D && bytes[1] == 0x4D && bytes[2] == 0x00 && bytes[3] == 0x2A)))
        {
            return ".tif";
        }

        return null;
    }

    /// <summary>
    /// Scoped lease for transient <see cref="Mat"/> resolution from runtime or JSON-deserialized output dictionaries.
    /// Disposes only temporary <see cref="Mat"/> instances allocated during decoding/fallback without touching caller-owned <see cref="Mat"/> or <see cref="ImageWrapper"/>.
    /// </summary>
    public readonly struct AnalysisMatLease : IDisposable
    {
        private readonly Mat? _ownedMat;

        internal AnalysisMatLease(Mat mat, Mat? ownedMat)
        {
            Mat = mat;
            _ownedMat = ownedMat;
        }

        public Mat Mat { get; }

        internal bool OwnsMat => _ownedMat != null;

        public void Dispose()
        {
            _ownedMat?.Dispose();
        }
    }

    public static AnalysisMatLease ResolveTransientAnalysisMat(
        IReadOnlyDictionary<string, object>? outputData,
        string key = "Image",
        int maxBytes = DefaultMaxExtractedImageBytes)
    {
        if (TryFindOutputEntry(outputData, key, out var rawValue) && rawValue != null)
        {
            if (rawValue is Mat existingMat && !existingMat.IsDisposed)
            {
                return new AnalysisMatLease(existingMat, ownedMat: null);
            }

            if (rawValue is ImageWrapper wrapper)
            {
                try
                {
                    var wrappedMat = wrapper.GetMat();
                    if (!wrappedMat.IsDisposed)
                    {
                        return new AnalysisMatLease(wrappedMat, ownedMat: null);
                    }
                }
                catch
                {
                    // Fall back to empty Mat if wrapper is disposed or holds undecodable bytes.
                }
            }

            if (TryExtractEncodedImageBytes(rawValue, out var encodedBytes, maxBytes))
            {
                Mat? decoded = null;
                try
                {
                    decoded = Cv2.ImDecode(encodedBytes, ImreadModes.Unchanged);
                    if (decoded != null && !decoded.Empty())
                    {
                        return new AnalysisMatLease(decoded, ownedMat: decoded);
                    }
                }
                catch
                {
                    // Fall back to empty Mat when encoded payload is not a valid image stream.
                }

                decoded?.Dispose();
            }
        }

        var emptyFallback = new Mat();
        return new AnalysisMatLease(emptyFallback, ownedMat: emptyFallback);
    }

    internal static bool TryExtractEncodedImageBytesFromDictionary(
        IReadOnlyDictionary<string, object>? outputData,
        out byte[] imageBytes,
        string key = "Image",
        int maxBytes = DefaultMaxExtractedImageBytes)
    {
        imageBytes = Array.Empty<byte>();
        return TryFindOutputEntry(outputData, key, out var rawValue) &&
               TryExtractEncodedImageBytes(rawValue, out imageBytes, maxBytes);
    }

    internal static bool TryExtractEncodedImageBytes(
        object? rawValue,
        out byte[] imageBytes,
        int maxBytes = DefaultMaxExtractedImageBytes)
    {
        imageBytes = Array.Empty<byte>();
        if (rawValue == null || maxBytes <= 0)
        {
            return false;
        }

        switch (rawValue)
        {
            case byte[] bytes when bytes.Length > 0 && bytes.Length <= maxBytes:
                imageBytes = bytes;
                return true;

            case string text when !string.IsNullOrWhiteSpace(text):
                return TryDecodeBase64Payload(text, maxBytes, out imageBytes);

            case JsonElement jsonElement:
                if (jsonElement.ValueKind == JsonValueKind.String)
                {
                    return TryDecodeBase64Payload(jsonElement.GetString(), maxBytes, out imageBytes);
                }

                if (jsonElement.ValueKind == JsonValueKind.Array)
                {
                    var length = jsonElement.GetArrayLength();
                    if (length <= 0 || length > maxBytes)
                    {
                        return false;
                    }

                    var buffer = new byte[length];
                    var idx = 0;
                    foreach (var element in jsonElement.EnumerateArray())
                    {
                        if (element.ValueKind != JsonValueKind.Number ||
                            !element.TryGetInt32(out var byteVal) ||
                            byteVal is < 0 or > 255)
                        {
                            return false;
                        }

                        buffer[idx++] = (byte)byteVal;
                    }

                    imageBytes = buffer;
                    return true;
                }

                return false;

            case IEnumerable<byte> byteSequence:
                var list = new List<byte>();
                foreach (var b in byteSequence)
                {
                    if (list.Count >= maxBytes)
                    {
                        return false;
                    }

                    list.Add(b);
                }

                if (list.Count == 0)
                {
                    return false;
                }

                imageBytes = list.ToArray();
                return true;

            default:
                return false;
        }
    }

    private static bool TryFindOutputEntry(
        IReadOnlyDictionary<string, object>? outputData,
        string key,
        out object? value)
    {
        value = null;
        if (outputData == null || string.IsNullOrEmpty(key))
        {
            return false;
        }

        if (outputData.TryGetValue(key, out value))
        {
            return true;
        }

        foreach (var pair in outputData)
        {
            if (string.Equals(pair.Key, key, StringComparison.OrdinalIgnoreCase))
            {
                value = pair.Value;
                return true;
            }
        }

        return false;
    }

    private static bool TryDecodeBase64Payload(string? text, int maxBytes, out byte[] decoded)
    {
        decoded = Array.Empty<byte>();
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var payload = text.Trim();
        if (payload.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            var commaIndex = payload.IndexOf(',');
            if (commaIndex < 0 || commaIndex == payload.Length - 1)
            {
                return false;
            }

            payload = payload[(commaIndex + 1)..];
        }

        var maxBase64Chars = ((maxBytes + 2) / 3) * 4;
        if (payload.Length > maxBase64Chars + (1024 * 1024))
        {
            return false;
        }

        try
        {
            var bytes = Convert.FromBase64String(payload);
            if (bytes.Length == 0 || bytes.Length > maxBytes)
            {
                return false;
            }

            decoded = bytes;
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    public static (int width, int height, int channels)? TryParsePngDimensions(byte[] pngData)
    {
        if (pngData == null || pngData.Length < 24)
            return null;

        if (pngData[0] != 0x89 || pngData[1] != 0x50 || pngData[2] != 0x4E || pngData[3] != 0x47)
            return null;

        int width = (pngData[16] << 24) | (pngData[17] << 16) | (pngData[18] << 8) | pngData[19];
        int height = (pngData[20] << 24) | (pngData[21] << 16) | (pngData[22] << 8) | pngData[23];

        int colorType = pngData.Length > 25 ? pngData[25] : 2;
        int channels = colorType switch
        {
            0 => 1,
            2 => 3,
            3 => 3,
            4 => 2,
            6 => 4,
            _ => 3
        };

        return (width, height, channels);
    }
}
