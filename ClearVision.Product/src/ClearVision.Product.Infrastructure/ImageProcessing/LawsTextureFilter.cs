using ClearVision.Product.Infrastructure.Operators;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.ImageProcessing;

/// <summary>
/// Laws texture filtering (5x5 outer-product basis kernels) + local squared-response energy computation.
/// </summary>
public static class LawsTextureFilter
{
    public static Mat Apply(
        Mat src,
        string kernelCombo,
        bool subtractLocalMean = true,
        int localMeanWindowSize = 15,
        BorderTypes borderType = BorderTypes.Replicate)
    {
        if (src == null)
        {
            throw new ArgumentNullException(nameof(src));
        }

        if (src.Empty())
        {
            throw new ArgumentException("Input image is empty.", nameof(src));
        }

        if (!LawsTextureFilterCore.TryParseKernelCombo(kernelCombo, out var kernelSpec, out var kernelError))
        {
            throw new ArgumentException(kernelError, nameof(kernelCombo));
        }

        if (subtractLocalMean &&
            (localMeanWindowSize < LawsTextureFilterCore.MinWindowSize ||
             localMeanWindowSize > LawsTextureFilterCore.MaxLowLevelWindowSize))
        {
            throw new ArgumentOutOfRangeException(
                nameof(localMeanWindowSize),
                localMeanWindowSize,
                $"localMeanWindowSize must be between {LawsTextureFilterCore.MinWindowSize} and {LawsTextureFilterCore.MaxLowLevelWindowSize} when subtractLocalMean is enabled.");
        }

        if (!LawsTextureFilterCore.IsSupportedLowLevelBorderType(borderType, out var borderError))
        {
            throw new ArgumentOutOfRangeException(nameof(borderType), borderType, borderError);
        }

        var depthName = ImageInputRuntimeContractEvaluator.ToDepthName(src.Depth());
        if (!LawsTextureFilterCore.IsSupportedImageLayout(depthName, src.Channels(), out _, out var layoutError))
        {
            throw new ArgumentException(layoutError, nameof(src));
        }

        if (depthName == LawsTextureFilterCore.DepthCv32F && !Cv2.CheckRange(src, quiet: true))
        {
            throw new ArgumentException(
                "IMAGE_NONFINITE_INPUT: Input CV_32F image contains NaN or Infinity values.",
                nameof(src));
        }

        using var gray32F = ConvertToNormalizedGray32F(src, depthName);

        Mat? demeaned = null;
        Mat? filtered = null;
        try
        {
            var input = gray32F;
            if (subtractLocalMean)
            {
                var win = LawsTextureFilterCore.NormalizeOddWindowSize(localMeanWindowSize);
                demeaned = new Mat();
                using var mean = new Mat();
                Cv2.Blur(gray32F, mean, new Size(win, win), new Point(-1, -1), borderType);
                Cv2.Subtract(gray32F, mean, demeaned);
                input = demeaned;
            }

            using var kernel = Mat.FromArray(LawsTextureFilterCore.CreateKernel2D(kernelSpec));
            filtered = new Mat();
            Cv2.Filter2D(input, filtered, MatType.CV_32FC1, kernel, new Point(-1, -1), 0, borderType);

            if (!Cv2.CheckRange(filtered, quiet: true))
            {
                throw new OverflowException(
                    "IMAGE_NONFINITE_OUTPUT: Laws 5x5 convolution response overflowed float32.");
            }

            var output = filtered;
            filtered = null;
            return output;
        }
        finally
        {
            filtered?.Dispose();
            demeaned?.Dispose();
        }
    }

    public static Mat ComputeEnergy(
        Mat filtered32F,
        int windowSize = 15,
        BorderTypes borderType = BorderTypes.Replicate)
    {
        if (filtered32F == null)
        {
            throw new ArgumentNullException(nameof(filtered32F));
        }

        if (filtered32F.Empty())
        {
            throw new ArgumentException("Filtered image is empty.", nameof(filtered32F));
        }

        if (filtered32F.Type() != MatType.CV_32FC1)
        {
            throw new ArgumentException("Filtered image must be CV_32FC1.", nameof(filtered32F));
        }

        if (windowSize < LawsTextureFilterCore.MinWindowSize ||
            windowSize > LawsTextureFilterCore.MaxLowLevelWindowSize)
        {
            throw new ArgumentOutOfRangeException(
                nameof(windowSize),
                windowSize,
                $"windowSize must be between {LawsTextureFilterCore.MinWindowSize} and {LawsTextureFilterCore.MaxLowLevelWindowSize}.");
        }

        if (!LawsTextureFilterCore.IsSupportedLowLevelBorderType(borderType, out var borderError))
        {
            throw new ArgumentOutOfRangeException(nameof(borderType), borderType, borderError);
        }

        if (!Cv2.CheckRange(filtered32F, quiet: true))
        {
            throw new ArgumentException(
                "IMAGE_NONFINITE_INPUT: Filtered CV_32FC1 image contains NaN or Infinity values.",
                nameof(filtered32F));
        }

        var win = LawsTextureFilterCore.NormalizeOddWindowSize(windowSize);

        using var sq = new Mat();
        Cv2.Multiply(filtered32F, filtered32F, sq);
        if (!Cv2.CheckRange(sq, quiet: true))
        {
            throw new OverflowException(
                "IMAGE_NONFINITE_OUTPUT: Squared Laws texture response overflowed float32.");
        }

        Mat? energy = null;
        try
        {
            energy = new Mat();
            // Energy is the local box-filtered mean of squared responses.
            Cv2.Blur(sq, energy, new Size(win, win), new Point(-1, -1), borderType);

            if (!Cv2.CheckRange(energy, quiet: true))
            {
                throw new OverflowException(
                    "IMAGE_NONFINITE_OUTPUT: Smoothed Laws texture energy contains non-finite values.");
            }

            var output = energy;
            energy = null;
            return output;
        }
        finally
        {
            energy?.Dispose();
        }
    }

    private static Mat ConvertToNormalizedGray32F(Mat src, string depthName)
    {
        if (!LawsTextureFilterCore.TryResolveInputNormalizationScale(depthName, out var scale, out var scaleError))
        {
            throw new ArgumentException(scaleError, nameof(src));
        }

        if (src.Channels() == 1)
        {
            Mat? singleOut = null;
            try
            {
                singleOut = new Mat();
                src.ConvertTo(singleOut, MatType.CV_32FC1, scale);
                var result = singleOut;
                singleOut = null;
                return result;
            }
            finally
            {
                singleOut?.Dispose();
            }
        }

        using var gray = OperatorImageDepthHelper.EnsureSingleChannelGray(src);
        if (depthName == LawsTextureFilterCore.DepthCv32F && !Cv2.CheckRange(gray, quiet: true))
        {
            throw new ArgumentException(
                "IMAGE_NONFINITE_INPUT: Grayscale converted CV_32F image contains NaN or Infinity values.",
                nameof(src));
        }

        Mat? outMat = null;
        try
        {
            outMat = new Mat();
            gray.ConvertTo(outMat, MatType.CV_32FC1, scale);
            var result = outMat;
            outMat = null;
            return result;
        }
        finally
        {
            outMat?.Dispose();
        }
    }
}
