// MorphologyExecutionHelper.cs
// 形态学执行辅助器
// 封装形态学操作执行过程中的公共计算逻辑
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

internal static class MorphologyExecutionHelper
{
    private static readonly string[] ValidOperations =
    {
        "erode",
        "dilate",
        "open",
        "opening",
        "close",
        "closing",
        "gradient",
        "tophat",
        "top_hat",
        "blackhat",
        "black_hat"
    };

    private static readonly string[] ValidShapes =
    {
        "rect",
        "rectangle",
        "cross",
        "crossshape",
        "ellipse"
    };

    public static bool IsValidOperation(string operation)
    {
        return ValidOperations.Contains(operation, StringComparer.OrdinalIgnoreCase);
    }

    public static bool IsValidShape(string shape)
    {
        return ValidShapes.Contains(shape, StringComparer.OrdinalIgnoreCase);
    }

    public static Mat Execute(
        Mat src,
        string operation,
        string kernelShape,
        int kernelWidth,
        int kernelHeight,
        int iterations,
        int anchorX = -1,
        int anchorY = -1)
    {
        var shape = ParseShape(kernelShape);
        var morphType = ParseOperation(operation);
        int effectiveAnchorX = anchorX == -1 ? kernelWidth / 2 : anchorX;
        int effectiveAnchorY = anchorY == -1 ? kernelHeight / 2 : anchorY;
        var anchor = new Point(effectiveAnchorX, effectiveAnchorY);
        var reflectedAnchor = new Point(kernelWidth - 1 - effectiveAnchorX, kernelHeight - 1 - effectiveAnchorY);

        using var kernel = Cv2.GetStructuringElement(shape, new Size(kernelWidth, kernelHeight), anchor);
        var dst = new Mat();
        try
        {
            switch (morphType)
            {
                case MorphTypes.Open:
                {
                    using var eroded = new Mat();
                    using var reflectedKernel = new Mat();
                    Cv2.Erode(src, eroded, kernel, anchor, iterations);
                    Cv2.Flip(kernel, reflectedKernel, FlipMode.XY);
                    Cv2.Dilate(eroded, dst, reflectedKernel, reflectedAnchor, iterations);
                    return dst;
                }

                case MorphTypes.TopHat:
                {
                    using var eroded = new Mat();
                    using var reflectedKernel = new Mat();
                    using var opened = new Mat();
                    Cv2.Erode(src, eroded, kernel, anchor, iterations);
                    Cv2.Flip(kernel, reflectedKernel, FlipMode.XY);
                    Cv2.Dilate(eroded, opened, reflectedKernel, reflectedAnchor, iterations);
                    Cv2.Subtract(src, opened, dst);
                    return dst;
                }

                case MorphTypes.Close:
                {
                    ExecutePaddedClose(src, dst, kernel, anchor, reflectedAnchor, kernelWidth, kernelHeight, iterations);
                    return dst;
                }

                case MorphTypes.BlackHat:
                {
                    using var closed = new Mat();
                    ExecutePaddedClose(src, closed, kernel, anchor, reflectedAnchor, kernelWidth, kernelHeight, iterations);
                    Cv2.Subtract(closed, src, dst);
                    return dst;
                }

                default:
                    Cv2.MorphologyEx(src, dst, morphType, kernel, anchor, iterations);
                    return dst;
            }
        }
        catch
        {
            dst.Dispose();
            throw;
        }
    }

    private static void ExecutePaddedClose(
        Mat src,
        Mat dst,
        Mat kernel,
        Point anchor,
        Point reflectedAnchor,
        int kernelWidth,
        int kernelHeight,
        int iterations)
    {
        int padLeft = (kernelWidth - 1 - anchor.X) * iterations;
        int padRight = anchor.X * iterations;
        int padTop = (kernelHeight - 1 - anchor.Y) * iterations;
        int padBottom = anchor.Y * iterations;
        var minBorderScalar = GetMinimumBorderScalar(src.Depth());

        using var reflectedKernel = new Mat();
        Cv2.Flip(kernel, reflectedKernel, FlipMode.XY);

        if (padLeft == 0 && padRight == 0 && padTop == 0 && padBottom == 0)
        {
            using var dilatedDirect = new Mat();
            Cv2.Dilate(src, dilatedDirect, kernel, anchor, iterations, BorderTypes.Constant, minBorderScalar);
            Cv2.Erode(dilatedDirect, dst, reflectedKernel, reflectedAnchor, iterations, BorderTypes.Constant, minBorderScalar);
            return;
        }

        using var padded = new Mat();
        using var dilated = new Mat();
        using var eroded = new Mat();
        Cv2.CopyMakeBorder(src, padded, padTop, padBottom, padLeft, padRight, BorderTypes.Constant, minBorderScalar);
        Cv2.Dilate(padded, dilated, kernel, anchor, iterations, BorderTypes.Constant, minBorderScalar);
        Cv2.Erode(dilated, eroded, reflectedKernel, reflectedAnchor, iterations, BorderTypes.Constant, minBorderScalar);

        using var croppedView = new Mat(eroded, new Rect(padLeft, padTop, src.Cols, src.Rows));
        croppedView.CopyTo(dst);
    }

    private static Scalar GetMinimumBorderScalar(int depth)
    {
        return depth switch
        {
            MatType.CV_32F => Scalar.All(-float.MaxValue),
            MatType.CV_64F => Scalar.All(-double.MaxValue),
            MatType.CV_8S => Scalar.All(sbyte.MinValue),
            MatType.CV_16S => Scalar.All(short.MinValue),
            MatType.CV_32S => Scalar.All(int.MinValue),
            _ => Scalar.All(0)
        };
    }

    private static MorphShapes ParseShape(string kernelShape)
    {
        return kernelShape.ToLowerInvariant() switch
        {
            "rect" or "rectangle" => MorphShapes.Rect,
            "cross" or "crossshape" => MorphShapes.Cross,
            "ellipse" => MorphShapes.Ellipse,
            _ => MorphShapes.Rect
        };
    }

    private static MorphTypes ParseOperation(string operation)
    {
        return operation.ToLowerInvariant() switch
        {
            "erode" => MorphTypes.Erode,
            "dilate" => MorphTypes.Dilate,
            "open" or "opening" => MorphTypes.Open,
            "close" or "closing" => MorphTypes.Close,
            "gradient" => MorphTypes.Gradient,
            "tophat" or "top_hat" => MorphTypes.TopHat,
            "blackhat" or "black_hat" => MorphTypes.BlackHat,
            _ => MorphTypes.Close
        };
    }
}
