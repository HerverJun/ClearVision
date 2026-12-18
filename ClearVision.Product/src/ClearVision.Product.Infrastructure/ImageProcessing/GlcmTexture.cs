using ClearVision.Product.Infrastructure.Operators;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.ImageProcessing;

public readonly record struct GlcmFeatures(
    double Contrast,
    double Correlation,
    double Energy,
    double Homogeneity,
    double Entropy);

public readonly record struct GlcmDirection(int Dx, int Dy, int Degrees)
{
    public override string ToString() => $"{Degrees}deg({Dx},{Dy})";
}

/// <summary>
/// GLCM (Gray-Level Co-occurrence Matrix) texture features.
/// </summary>
public static class GlcmTexture
{
    public static IReadOnlyList<GlcmDirection> GetDefaultDirections() =>
        GlcmTextureCore.GetDefaultDirections();

    public static (GlcmFeatures Mean, IReadOnlyDictionary<GlcmDirection, GlcmFeatures> PerDirection) Compute(
        Mat src,
        int levels = GlcmTextureCore.DefaultLevels,
        int distance = GlcmTextureCore.DefaultDistance,
        IReadOnlyList<GlcmDirection>? directions = null,
        bool symmetric = GlcmTextureCore.DefaultSymmetric,
        bool normalize = GlcmTextureCore.DefaultNormalize)
    {
        if (src == null)
        {
            throw new ArgumentNullException(nameof(src));
        }

        if (src.Empty())
        {
            throw new ArgumentException("Input image is empty.", nameof(src));
        }

        if (levels < GlcmTextureCore.MinLevels || levels > GlcmTextureCore.MaxLevels)
        {
            throw new ArgumentOutOfRangeException(
                nameof(levels),
                levels,
                $"Levels must be within [{GlcmTextureCore.MinLevels}, {GlcmTextureCore.MaxLevels}].");
        }

        if (distance < GlcmTextureCore.MinDistance)
        {
            throw new ArgumentOutOfRangeException(
                nameof(distance),
                distance,
                $"Distance must be >= {GlcmTextureCore.MinDistance}.");
        }

        directions ??= GetDefaultDirections();
        if (directions.Count == 0)
        {
            throw new ArgumentException("At least one direction is required.", nameof(directions));
        }

        if (!GlcmTextureCore.TryValidateDirectionSet(directions, out var directionError))
        {
            throw new ArgumentException(directionError, nameof(directions));
        }

        var depthName = ImageInputRuntimeContractEvaluator.ToDepthName(src.Depth());
        if (!GlcmTextureCore.IsSupportedImageLayout(depthName, src.Channels(), out var layoutError))
        {
            throw new ArgumentException(layoutError, nameof(src));
        }

        if (depthName == GlcmTextureCore.DepthCv32F && !Cv2.CheckRange(src, quiet: true))
        {
            throw new ArgumentException(
                "IMAGE_NONFINITE_INPUT: Input CV_32F image contains NaN or Infinity values.",
                nameof(src));
        }

        if (!GlcmTextureCore.TryValidateSamplingGeometry(src.Width, src.Height, distance, directions, out var geometryError))
        {
            throw new ArgumentException(geometryError, nameof(distance));
        }

        using var gray = OperatorImageDepthHelper.EnsureSingleChannelGray(src);

        GlcmTextureComputationResult computation;
        string computeError;
        bool succeeded;

        switch (depthName)
        {
            case GlcmTextureCore.DepthCv8U:
            {
                var buffer = ExtractSingleChannelBuffer<byte>(gray);
                succeeded = GlcmTextureCore.TryComputeFromUInt8(
                    buffer,
                    gray.Width,
                    gray.Height,
                    levels,
                    distance,
                    directions,
                    symmetric,
                    normalize,
                    out computation,
                    out computeError);
                break;
            }
            case GlcmTextureCore.DepthCv16U:
            {
                var buffer = ExtractSingleChannelBuffer<ushort>(gray);
                succeeded = GlcmTextureCore.TryComputeFromUInt16(
                    buffer,
                    gray.Width,
                    gray.Height,
                    levels,
                    distance,
                    directions,
                    symmetric,
                    normalize,
                    out computation,
                    out computeError);
                break;
            }
            case GlcmTextureCore.DepthCv32F:
            {
                if (!Cv2.CheckRange(gray, quiet: true))
                {
                    throw new ArgumentException(
                        "IMAGE_NONFINITE_INPUT: Grayscale CV_32F conversion produced NaN or Infinity values.",
                        nameof(src));
                }

                var buffer = ExtractSingleChannelBuffer<float>(gray);
                succeeded = GlcmTextureCore.TryComputeFromFloat32(
                    buffer,
                    gray.Width,
                    gray.Height,
                    levels,
                    distance,
                    directions,
                    symmetric,
                    normalize,
                    out computation,
                    out computeError);
                break;
            }
            default:
                throw new ArgumentException(
                    $"IMAGE_DEPTH_UNSUPPORTED: Unsupported image depth '{depthName}'.",
                    nameof(src));
        }

        if (!succeeded)
        {
            throw new ArgumentException(computeError);
        }

        return (computation.Mean, computation.PerDirection);
    }

    private static unsafe T[] ExtractSingleChannelBuffer<T>(Mat gray)
        where T : unmanaged
    {
        var rows = gray.Rows;
        var cols = gray.Cols;
        var totalElements = (long)rows * cols;
        if (rows <= 0 || cols <= 0 || totalElements > Array.MaxLength)
        {
            throw new ArgumentException(
                $"Invalid grayscale matrix dimensions ({cols}x{rows}).",
                nameof(gray));
        }

        var buffer = new T[(int)totalElements];
        var stepBytes = (long)gray.Step();
        var rowBytes = (long)cols * sizeof(T);
        var srcBase = (byte*)gray.DataPointer;

        fixed (T* dstPtr = buffer)
        {
            var dstBase = (byte*)dstPtr;
            if (gray.IsContinuous() && stepBytes == rowBytes)
            {
                var totalBytes = totalElements * sizeof(T);
                Buffer.MemoryCopy(srcBase, dstBase, totalBytes, totalBytes);
                return buffer;
            }

            for (var y = 0; y < rows; y++)
            {
                Buffer.MemoryCopy(
                    srcBase + (y * stepBytes),
                    dstBase + (y * rowBytes),
                    rowBytes,
                    rowBytes);
            }
        }

        return buffer;
    }
}
