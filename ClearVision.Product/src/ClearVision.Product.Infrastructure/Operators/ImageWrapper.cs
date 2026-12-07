using ClearVision.Product.Infrastructure.Memory;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// Image data wrapper with ref-count lifecycle and CoW support.
/// Memory policy: keep only one strong representation (Mat or bytes) to avoid dual-cache peaks.
/// </summary>
public sealed class ImageWrapper : IDisposable
{
    private Mat? _mat;
    private int _refCount = 1;
    private readonly object _lock = new();
    private bool _disposed;
    private byte[]? _bytes;
    private readonly MatPool _pool;
    private ImageWrapper? _parentOwner;

    public int Width => GetMat().Width;
    public int Height => GetMat().Height;
    public int Channels => GetMat().Channels();

    public ImageWrapper(Mat mat, MatPool? pool = null)
    {
        _mat = mat ?? throw new ArgumentNullException(nameof(mat));
        _pool = pool ?? MatPool.Shared;
    }

    public ImageWrapper(byte[] bytes, MatPool? pool = null)
    {
        _bytes = bytes ?? throw new ArgumentNullException(nameof(bytes));
        _pool = pool ?? MatPool.Shared;
    }

    private ImageWrapper(Mat sharedHeader, ImageWrapper parentOwner)
    {
        _mat = sharedHeader ?? throw new ArgumentNullException(nameof(sharedHeader));
        _pool = MatPool.Shared;
        _parentOwner = parentOwner ?? throw new ArgumentNullException(nameof(parentOwner));
    }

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
                throw new InvalidOperationException("Failed to decode image bytes.");

            _mat = decoded;

            // Switch to Mat representation and release encoded cache to avoid dual-cache memory pressure.
            _bytes = null;
            return _mat;
        }
    }

    /// <summary>
    /// CoW write access.
    /// When multiple holders exist, returns an independent pooled Mat copy.
    /// </summary>
    public Mat GetWritableMat()
    {
        Mat mat;
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            mat = GetMat();
            if (_refCount == 1 && _parentOwner == null)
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

                if (_refCount == 1)
                {
                    // Ownership of _mat transfers to outputWrapper; this wrapper is about to be released.
                    _mat = null;
                }
                else
                {
                    // Multiple holders still reference this._mat; isolate outputWrapper onto its own pooled copy.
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
    /// Returns PNG bytes by default.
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
            return mat.ToBytes(".png");
        }
    }

    public byte[] GetBytes(string extension)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return GetMat().ToBytes(extension);
    }

    public byte[] ToBytes()
    {
        return GetBytes();
    }

    public bool IsDecoded => _mat != null;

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

        if (_mat != null && !_mat.IsDisposed)
            _pool.Return(_mat);

        _mat = null;
        _bytes = null;
        return null;
    }

    public static ImageWrapper FromBytes(byte[] bytes, MatPool? pool = null)
    {
        return new ImageWrapper(bytes, pool);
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
            image = new ImageWrapper(mat);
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
