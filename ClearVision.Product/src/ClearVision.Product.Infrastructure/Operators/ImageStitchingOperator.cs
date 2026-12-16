// ImageStitchingOperator.cs
// 图像拼接算子
// 使用特征匹配将多图配准并拼接成全景
// 作者：蘅芜君
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using Microsoft.Extensions.Logging;
using OpenCvSharp;
namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "图像拼接",
    Description = "将两张图像拼接成更大的全景式输出。",
    CategoryId = OperatorCategoryId.ImagePreprocessing,
    IconName = "stitch",
    Keywords = new[] { "stitch", "panorama", "merge image" }
)]
[AlgorithmInfo(
    Name = "基于 ORB 特征单应性配准与距离羽化/多频段金字塔融合的双图拼接",
    CoreApi = "ORB.DetectAndCompute / BFMatcher.KnnMatch / Cv2.FindHomography / Cv2.WarpPerspective / Cv2.DistanceTransform / Cv2.PyrDown / Cv2.PyrUp",
    ImplementationStrategy = "将 4 通道输入或单/多通道混拼输入统一规范化为 3 通道 BGR（双单通道输入保持 1 通道）；FeatureBased 模式提取最多 1200 个 ORB 特征点，经汉明距离 KNN 与 0.75 比率筛选及 RANSAC 单应性矩阵估计（至少 8 对有效匹配，失败自动回退手动水平重叠拼接）将两图透视投影至联合包围盒画布；再使用欧氏距离变换羽化或最高 5 层拉普拉斯金字塔多频段融合消除接缝。",
    TimeComplexity = "O(F² + W_out×H_out×C)",
    TypicalLatency = "含 ORB 特征匹配、托管像素级距离权重循环及金字塔构建，百万像素双图拼接通常在数十至上百毫秒量级",
    SpaceComplexity = "O(W_out×H_out×C)",
    SuitableUseCases = new[] { "大尺寸 PCB、长条形铝型材或宽幅卷材的双相机重叠视场全景拼图", "表面具有丰富角点与纹理特征且近似处于同一平面的相邻工位局部图像无缝合成" },
    UnsuitableUseCases = new[] { "大面积纯色、高反光无纹理或高重复规则网格表面在 FeatureBased 模式下的自动配准（特征不足或误匹配将回退或错位）", "存在显著三维景深视差的非平面大角度多视角图像拼接（单一平面单应性矩阵无法消除视差重影）" },
    KnownLimitations = new[] { "特征配准失败时不会直接报错，而是自动降级为按 OverlapPercent 计算水平重叠的左右手动平移拼接（ManualHorizontalStitch）", "4 通道 BGRA 输入与 1/3/4 通道混合拼接会自动转为 3 通道 BGR 输出（丢弃 Alpha 通道），且有效掩膜通过灰度阈值 >1 判定，画面边缘纯黑区域（灰度<=1）会被视为背景空洞" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[InputPort("Image1", "输入图像1", PortDataType.Image, IsRequired = true, Description = "作为拼接基准坐标系（手动模式下位于左侧）的第一幅输入图像，支持 1/3/4 通道图像。")]
[InputPort("Image2", "输入图像2", PortDataType.Image, IsRequired = true, Description = "待配准投影或向右拼接的第二幅输入图像，位深须与输入图像1一致（4 通道或跨通道输入会自动对齐为 3 通道 BGR）。")]
[OutputPort("Image", "拼接图像", PortDataType.Image, Description = "完成几何配准与重叠区接缝融合后的全景拼接图像（双单通道输入输出 1 通道，其余输出 3 通道 BGR）。")]
[OutputPort("OverlapRatio", "重叠比例", PortDataType.Float, Description = "两幅图像有效区域的实际重叠率（0.0~1.0）：特征模式下为有效掩膜交并比，手动模式下为重叠宽度占较窄图宽度的比例。")]
[OperatorParam("Method", "Method", "enum", Description = "配准拼接方式：FeatureBased 使用 ORB 特征与单应性矩阵自动配准（失败时回退手动拼接），Manual 按固定重叠率水平左右拼接。", DefaultValue = "FeatureBased", Options = new[] { "FeatureBased|特征点自动配准", "Manual|手动水平拼接" })]
[OperatorParam("OverlapPercent", "Overlap Percent", "double", Description = "手动模式（或特征配准失败回退时）两图水平重叠宽度占较窄图像宽度的百分比（单位 %，范围 0.0~90.0）。", DefaultValue = 20.0, Min = 0.0, Max = 90.0)]
[OperatorParam("BlendMode", "Blend Mode", "enum", Description = "重叠区域接缝融合策略：Linear 采用掩膜距离变换线性羽化过渡，MultiBand 采用拉普拉斯金字塔多频段融合抑制鬼影与曝光差。", DefaultValue = "Linear", Options = new[] { "Linear|距离羽化融合", "MultiBand|多频段金字塔融合" })]
public class ImageStitchingOperator : OperatorBase
{
    private const string LinearBlendImplementation = "FeatherDistanceBlend";
    private const string MultiBandBlendImplementation = "LaplacianPyramidMultiBand";

    public override OperatorType OperatorType => OperatorType.ImageStitching;

    public ImageStitchingOperator(ILogger<ImageStitchingOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        if (!TryGetInputImage(inputs, "Image1", out var image1) || image1 == null ||
            !TryGetInputImage(inputs, "Image2", out var image2) || image2 == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Image1 and Image2 are required"));
        }

        var rawSrc1 = image1.GetMat();
        var rawSrc2 = image2.GetMat();
        if (rawSrc1.Empty() || rawSrc2.Empty())
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input images are invalid"));
        }

        if (rawSrc1.Depth() != rawSrc2.Depth())
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(
                $"Input images must have matching bit depths (Image1: {rawSrc1.Type()}, Image2: {rawSrc2.Type()})"));
        }

        if (!TryNormalizeInputPair(rawSrc1, rawSrc2, out var normalized1, out var normalized2, out var channelError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(channelError));
        }

        using var owned1 = normalized1;
        using var owned2 = normalized2;
        var src1 = owned1 ?? rawSrc1;
        var src2 = owned2 ?? rawSrc2;

        var method = GetStringParam(@operator, "Method", "FeatureBased");
        var overlapPercent = GetDoubleParam(@operator, "OverlapPercent", 20.0, 0.0, 90.0);
        var blendMode = GetStringParam(@operator, "BlendMode", "Linear");

        Mat stitched;
        double overlapRatio;

        if (method.Equals("FeatureBased", StringComparison.OrdinalIgnoreCase) &&
            TryFeatureBasedStitch(src1, src2, blendMode, out var featureStitched, out overlapRatio) &&
            featureStitched != null)
        {
            stitched = featureStitched;
        }
        else
        {
            stitched = ManualHorizontalStitch(src1, src2, overlapPercent, blendMode, out overlapRatio);
        }

        var output = new Dictionary<string, object>
        {
            { "OverlapRatio", overlapRatio },
            { "BlendModeApplied", blendMode },
            { "BlendImplementation", ResolveBlendImplementation(blendMode) },
            { "MethodApplied", method }
        };

        return Task.FromResult(OperatorExecutionOutput.Success(CreateImageOutput(stitched, output)));
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var method = GetStringParam(@operator, "Method", "FeatureBased");
        var validMethods = new[] { "FeatureBased", "Manual" };
        if (!validMethods.Contains(method, StringComparer.OrdinalIgnoreCase))
        {
            return ValidationResult.Invalid("Method must be FeatureBased or Manual");
        }

        var overlap = GetDoubleParam(@operator, "OverlapPercent", 20.0);
        if (overlap < 0 || overlap >= 100)
        {
            return ValidationResult.Invalid("OverlapPercent must be in [0, 100)");
        }

        return ValidationResult.Valid();
    }

    private static bool TryNormalizeInputPair(
        Mat src1,
        Mat src2,
        out Mat? owned1,
        out Mat? owned2,
        out string error)
    {
        owned1 = null;
        owned2 = null;
        error = string.Empty;

        var ch1 = src1.Channels();
        var ch2 = src2.Channels();
        if (ch1 is not (1 or 3 or 4) || ch2 is not (1 or 3 or 4))
        {
            error = $"Unsupported image channel count (Image1: {ch1}, Image2: {ch2}). Expected 1, 3, or 4 channels.";
            return false;
        }

        // Both grayscale: preserve single-channel pipeline without conversion.
        if (ch1 == 1 && ch2 == 1)
        {
            return true;
        }

        // Both already 3-channel BGR: zero extra copy.
        if (ch1 == 3 && ch2 == 3)
        {
            return true;
        }

        // Normalize 4-channel inputs or mixed C1+C3/C4 pairs into uniform 3-channel BGR.
        try
        {
            if (ch1 != 3)
            {
                owned1 = OperatorImageDepthHelper.EnsureBgrColor(src1);
            }

            if (ch2 != 3)
            {
                owned2 = OperatorImageDepthHelper.EnsureBgrColor(src2);
            }

            return true;
        }
        catch
        {
            owned1?.Dispose();
            owned2?.Dispose();
            owned1 = null;
            owned2 = null;
            throw;
        }
    }

    private static bool TryFeatureBasedStitch(Mat src1, Mat src2, string blendMode, out Mat? stitched, out double overlapRatio)
    {
        stitched = null;
        overlapRatio = 0.0;

        using var gray1 = OperatorImageDepthHelper.EnsureSingleChannelGray(src1);
        using var gray2 = OperatorImageDepthHelper.EnsureSingleChannelGray(src2);

        using var orb = ORB.Create(1200);
        using var desc1 = new Mat();
        using var desc2 = new Mat();
        orb.DetectAndCompute(gray1, null, out var kp1, desc1);
        orb.DetectAndCompute(gray2, null, out var kp2, desc2);

        if (desc1.Empty() || desc2.Empty() || kp1.Length < 8 || kp2.Length < 8)
        {
            return false;
        }

        using var matcher = new BFMatcher(NormTypes.Hamming, false);
        var knn = matcher.KnnMatch(desc2, desc1, 2);

        var good = new List<DMatch>();
        foreach (var pair in knn)
        {
            if (pair.Length < 2)
            {
                continue;
            }

            if (pair[0].Distance < pair[1].Distance * 0.75f)
            {
                good.Add(pair[0]);
            }
        }

        if (good.Count < 8)
        {
            return false;
        }

        var srcPts = good.Select(m => kp2[m.QueryIdx].Pt).ToArray();
        var dstPts = good.Select(m => kp1[m.TrainIdx].Pt).ToArray();

        using var mask = new Mat();
        using var homography = Cv2.FindHomography(InputArray.Create(srcPts), InputArray.Create(dstPts), HomographyMethods.Ransac, 3, mask);
        if (homography.Empty())
        {
            return false;
        }

        var src1Corners = new[]
        {
            new Point2f(0, 0),
            new Point2f(src1.Width, 0),
            new Point2f(src1.Width, src1.Height),
            new Point2f(0, src1.Height)
        };
        var src2Corners = new[]
        {
            new Point2f(0, 0),
            new Point2f(src2.Width, 0),
            new Point2f(src2.Width, src2.Height),
            new Point2f(0, src2.Height)
        };
        var warpedCorners = Cv2.PerspectiveTransform(src2Corners, homography);
        var allCorners = src1Corners.Concat(warpedCorners).ToArray();
        if (allCorners.Any(point => !float.IsFinite(point.X) || !float.IsFinite(point.Y)))
        {
            return false;
        }

        var minX = Math.Floor(allCorners.Min(point => point.X));
        var minY = Math.Floor(allCorners.Min(point => point.Y));
        var maxX = Math.Ceiling(allCorners.Max(point => point.X));
        var maxY = Math.Ceiling(allCorners.Max(point => point.Y));
        var spanX = maxX - minX;
        var spanY = maxY - minY;
        var maxCanvasWidth = Math.Max(4096, (src1.Width + src2.Width) * 3);
        var maxCanvasHeight = Math.Max(4096, (src1.Height + src2.Height) * 3);
        if (!double.IsFinite(spanX) || !double.IsFinite(spanY) ||
            spanX <= 0 || spanY <= 0 ||
            spanX > maxCanvasWidth || spanY > maxCanvasHeight ||
            spanX * spanY > 64_000_000.0)
        {
            return false;
        }

        var width = Math.Max(1, (int)spanX);
        var height = Math.Max(1, (int)spanY);

        using var translation = Mat.Eye(3, 3, MatType.CV_64FC1).ToMat();
        translation.Set(0, 2, -minX);
        translation.Set(1, 2, -minY);
        using var translatedHomography = new Mat();
        using var noMatrix = new Mat();
        Cv2.Gemm(translation, homography, 1.0, noMatrix, 0.0, translatedHomography);

        using var warped1 = new Mat();
        using var warped2 = new Mat();
        Cv2.WarpPerspective(src1, warped1, translation, new Size(width, height));
        Cv2.WarpPerspective(src2, warped2, translatedHomography, new Size(width, height));

        using var mask1 = CreateNonZeroMask(warped1);
        using var mask2 = CreateNonZeroMask(warped2);
        stitched = BlendWarpedImages(warped1, warped2, mask1, mask2, blendMode);

        using var overlapMask = new Mat();
        Cv2.BitwiseAnd(mask1, mask2, overlapMask);
        var overlapPixels = Cv2.CountNonZero(overlapMask);
        using var unionMask = new Mat();
        Cv2.BitwiseOr(mask1, mask2, unionMask);
        var unionPixels = Cv2.CountNonZero(unionMask);
        overlapRatio = overlapPixels / (double)Math.Max(1, unionPixels);
        overlapRatio = Math.Clamp(overlapRatio, 0.0, 1.0);
        return true;
    }

    private static Mat ManualHorizontalStitch(Mat src1, Mat src2, double overlapPercent, string blendMode, out double overlapRatio)
    {
        var overlap = (int)Math.Round(Math.Min(src1.Width, src2.Width) * overlapPercent / 100.0);
        overlap = Math.Clamp(overlap, 0, Math.Min(src1.Width, src2.Width) - 1);

        var width = src1.Width + src2.Width - overlap;
        var height = Math.Max(src1.Height, src2.Height);
        var stitched = new Mat(height, width, src1.Type(), Scalar.Black);

        using (var roi1 = new Mat(stitched, new Rect(0, 0, src1.Width, src1.Height)))
        {
            src1.CopyTo(roi1);
        }

        var startX = src1.Width - overlap;
        using (var roi2 = new Mat(stitched, new Rect(startX, 0, src2.Width, src2.Height)))
        {
            src2.CopyTo(roi2);
        }

        if (overlap > 0)
        {
            using var warped1 = new Mat(height, width, src1.Type(), Scalar.Black);
            using var warped2 = new Mat(height, width, src1.Type(), Scalar.Black);
            using var mask1 = new Mat(height, width, MatType.CV_8UC1, Scalar.Black);
            using var mask2 = new Mat(height, width, MatType.CV_8UC1, Scalar.Black);

            using (var roi1 = new Mat(warped1, new Rect(0, 0, src1.Width, src1.Height)))
            using (var maskRoi1 = new Mat(mask1, new Rect(0, 0, src1.Width, src1.Height)))
            {
                src1.CopyTo(roi1);
                maskRoi1.SetTo(Scalar.White);
            }

            using (var roi2 = new Mat(warped2, new Rect(startX, 0, src2.Width, src2.Height)))
            using (var maskRoi2 = new Mat(mask2, new Rect(startX, 0, src2.Width, src2.Height)))
            {
                src2.CopyTo(roi2);
                maskRoi2.SetTo(Scalar.White);
            }

            stitched.Dispose();
            stitched = BlendWarpedImages(warped1, warped2, mask1, mask2, blendMode);
        }

        overlapRatio = overlap / (double)Math.Max(1, Math.Min(src1.Width, src2.Width));
        return stitched;
    }

    private static Mat CreateNonZeroMask(Mat image)
    {
        using var gray = OperatorImageDepthHelper.EnsureSingleChannelGray(image);
        var mask = new Mat();
        Cv2.Threshold(gray, mask, 1, 255, ThresholdTypes.Binary);
        return mask;
    }

    private static Mat BlendWarpedImages(Mat first, Mat second, Mat firstMask, Mat secondMask, string blendMode)
    {
        if (string.Equals(blendMode, "MultiBand", StringComparison.OrdinalIgnoreCase))
        {
            return MultiBandBlend(first, second, firstMask, secondMask);
        }

        return FeatherBlend(first, second, firstMask, secondMask);
    }

    private static string ResolveBlendImplementation(string blendMode)
    {
        return string.Equals(blendMode, "MultiBand", StringComparison.OrdinalIgnoreCase)
            ? MultiBandBlendImplementation
            : LinearBlendImplementation;
    }

    private static Mat FeatherBlend(Mat first, Mat second, Mat firstMask, Mat secondMask)
    {
        using var firstDistance = new Mat();
        using var secondDistance = new Mat();
        Cv2.DistanceTransform(firstMask, firstDistance, DistanceTypes.L2, DistanceTransformMasks.Mask3);
        Cv2.DistanceTransform(secondMask, secondDistance, DistanceTypes.L2, DistanceTransformMasks.Mask3);

        using var firstFloat = new Mat();
        using var secondFloat = new Mat();
        first.ConvertTo(firstFloat, MatType.MakeType(MatType.CV_32F, first.Channels()));
        second.ConvertTo(secondFloat, MatType.MakeType(MatType.CV_32F, second.Channels()));

        using var blendedFloat = new Mat(first.Size(), firstFloat.Type(), Scalar.All(0));
        var result = new Mat(first.Size(), first.Type(), Scalar.Black);

        for (var y = 0; y < first.Rows; y++)
        {
            for (var x = 0; x < first.Cols; x++)
            {
                var inFirst = firstMask.At<byte>(y, x) > 0;
                var inSecond = secondMask.At<byte>(y, x) > 0;
                if (!inFirst && !inSecond)
                {
                    continue;
                }

                if (first.Channels() == 1)
                {
                    var value = ResolveBlendValue(
                        inFirst ? firstFloat.At<float>(y, x) : 0f,
                        inSecond ? secondFloat.At<float>(y, x) : 0f,
                        inFirst ? firstDistance.At<float>(y, x) : 0f,
                        inSecond ? secondDistance.At<float>(y, x) : 0f,
                        inFirst,
                        inSecond);
                    blendedFloat.Set(y, x, value);
                    continue;
                }

                var firstPixel = inFirst ? firstFloat.At<Vec3f>(y, x) : new Vec3f();
                var secondPixel = inSecond ? secondFloat.At<Vec3f>(y, x) : new Vec3f();
                var firstWeight = inFirst ? firstDistance.At<float>(y, x) : 0f;
                var secondWeight = inSecond ? secondDistance.At<float>(y, x) : 0f;
                blendedFloat.Set(y, x, ResolveBlendValue(firstPixel, secondPixel, firstWeight, secondWeight, inFirst, inSecond));
            }
        }

        blendedFloat.ConvertTo(result, first.Type());
        return result;
    }

    private static Mat MultiBandBlend(Mat first, Mat second, Mat firstMask, Mat secondMask)
    {
        using var firstFloat = new Mat();
        using var secondFloat = new Mat();
        first.ConvertTo(firstFloat, MatType.MakeType(MatType.CV_32F, first.Channels()));
        second.ConvertTo(secondFloat, MatType.MakeType(MatType.CV_32F, second.Channels()));

        using var firstWeight = CreateFeatherWeight(firstMask, secondMask);
        var levels = DeterminePyramidLevels(first.Size());
        using var blendedFloat = BlendPyramid(firstFloat, secondFloat, firstWeight, levels);

        var result = new Mat(first.Size(), first.Type(), Scalar.Black);
        blendedFloat.ConvertTo(result, first.Type());
        return result;
    }

    private static Mat CreateFeatherWeight(Mat firstMask, Mat secondMask)
    {
        using var firstDistance = new Mat();
        using var secondDistance = new Mat();
        Cv2.DistanceTransform(firstMask, firstDistance, DistanceTypes.L2, DistanceTransformMasks.Mask3);
        Cv2.DistanceTransform(secondMask, secondDistance, DistanceTypes.L2, DistanceTransformMasks.Mask3);

        var weight = new Mat(firstMask.Size(), MatType.CV_32FC1, Scalar.All(0));
        for (var y = 0; y < firstMask.Rows; y++)
        {
            for (var x = 0; x < firstMask.Cols; x++)
            {
                var inFirst = firstMask.At<byte>(y, x) > 0;
                var inSecond = secondMask.At<byte>(y, x) > 0;
                if (inFirst && !inSecond)
                {
                    weight.Set(y, x, 1f);
                    continue;
                }

                if (!inFirst || !inSecond)
                {
                    continue;
                }

                var firstWeight = firstDistance.At<float>(y, x);
                var secondWeight = secondDistance.At<float>(y, x);
                var sum = Math.Max(1e-6f, firstWeight + secondWeight);
                weight.Set(y, x, firstWeight / sum);
            }
        }

        return weight;
    }

    private static int DeterminePyramidLevels(Size size)
    {
        var minDimension = Math.Min(size.Width, size.Height);
        var levels = 1;
        while (levels < 5 && minDimension >= 32)
        {
            levels++;
            minDimension /= 2;
        }

        return levels;
    }

    private static Mat BlendPyramid(Mat first, Mat second, Mat weight, int levels)
    {
        var firstGaussian = BuildGaussianPyramid(first, levels);
        var secondGaussian = BuildGaussianPyramid(second, levels);
        var weightGaussian = BuildGaussianPyramid(weight, levels);
        var firstLaplacian = BuildLaplacianPyramid(firstGaussian);
        var secondLaplacian = BuildLaplacianPyramid(secondGaussian);
        var blendedLevels = new List<Mat>(levels);

        try
        {
            for (var i = 0; i < levels; i++)
            {
                using var weightForChannels = ExpandWeightChannels(weightGaussian[i], first.Channels());
                using var inverseWeight = new Mat();
                Cv2.Subtract(Scalar.All(1.0), weightForChannels, inverseWeight);

                using var weightedFirst = new Mat();
                using var weightedSecond = new Mat();
                Cv2.Multiply(firstLaplacian[i], weightForChannels, weightedFirst);
                Cv2.Multiply(secondLaplacian[i], inverseWeight, weightedSecond);

                var blended = new Mat();
                Cv2.Add(weightedFirst, weightedSecond, blended);
                blendedLevels.Add(blended);
            }

            Mat? current = null;
            try
            {
                current = blendedLevels[^1].Clone();
                for (var i = levels - 2; i >= 0; i--)
                {
                    using var up = new Mat();
                    Cv2.PyrUp(current, up, blendedLevels[i].Size());
                    var next = new Mat();
                    Cv2.Add(up, blendedLevels[i], next);
                    current.Dispose();
                    current = next;
                }

                return current;
            }
            catch
            {
                current?.Dispose();
                throw;
            }
        }
        finally
        {
            foreach (var mat in firstGaussian.Concat(secondGaussian).Concat(weightGaussian).Concat(firstLaplacian).Concat(secondLaplacian).Concat(blendedLevels))
            {
                mat.Dispose();
            }
        }
    }

    private static List<Mat> BuildGaussianPyramid(Mat source, int levels)
    {
        var pyramid = new List<Mat>(levels) { source.Clone() };
        for (var i = 1; i < levels; i++)
        {
            var down = new Mat();
            Cv2.PyrDown(pyramid[i - 1], down);
            pyramid.Add(down);
        }

        return pyramid;
    }

    private static List<Mat> BuildLaplacianPyramid(IReadOnlyList<Mat> gaussian)
    {
        var laplacian = new List<Mat>(gaussian.Count);
        for (var i = 0; i < gaussian.Count - 1; i++)
        {
            using var up = new Mat();
            Cv2.PyrUp(gaussian[i + 1], up, gaussian[i].Size());
            var level = new Mat();
            Cv2.Subtract(gaussian[i], up, level);
            laplacian.Add(level);
        }

        laplacian.Add(gaussian[^1].Clone());
        return laplacian;
    }

    private static Mat ExpandWeightChannels(Mat weight, int channels)
    {
        if (channels == 1)
        {
            return weight.Clone();
        }

        var weights = Enumerable.Repeat(weight, channels).ToArray();
        var expanded = new Mat();
        Cv2.Merge(weights, expanded);
        return expanded;
    }

    private static float ResolveBlendValue(float firstValue, float secondValue, float firstWeight, float secondWeight, bool inFirst, bool inSecond)
    {
        if (inFirst && !inSecond)
        {
            return firstValue;
        }

        if (!inFirst && inSecond)
        {
            return secondValue;
        }

        var weightSum = Math.Max(1e-6f, firstWeight + secondWeight);
        return (firstValue * (firstWeight / weightSum)) + (secondValue * (secondWeight / weightSum));
    }

    private static Vec3f ResolveBlendValue(Vec3f firstValue, Vec3f secondValue, float firstWeight, float secondWeight, bool inFirst, bool inSecond)
    {
        if (inFirst && !inSecond)
        {
            return firstValue;
        }

        if (!inFirst && inSecond)
        {
            return secondValue;
        }

        var weightSum = Math.Max(1e-6f, firstWeight + secondWeight);
        var firstRatio = firstWeight / weightSum;
        var secondRatio = secondWeight / weightSum;
        return new Vec3f(
            (firstValue.Item0 * firstRatio) + (secondValue.Item0 * secondRatio),
            (firstValue.Item1 * firstRatio) + (secondValue.Item1 * secondRatio),
            (firstValue.Item2 * firstRatio) + (secondValue.Item2 * secondRatio));
    }
}
