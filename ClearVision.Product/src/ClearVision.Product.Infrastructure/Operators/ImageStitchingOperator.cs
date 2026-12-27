// ImageStitchingOperator.cs
// 图像拼接算子 - 特征单应配准与线性羽化/多频段金字塔融合双图全景拼接（核心参数/规则/单应退化校验/画布防OOM规划/契约委托给 ImageStitchingCore）
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Infrastructure.Memory;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "图像拼接",
    Description = "将两张图像拼接成更大的全景式输出。",
    CategoryId = OperatorCategoryId.ImagePreprocessing,
    IconName = "stitch",
    Keywords = new[] { "stitch", "panorama", "merge image" },
    Version = "1.1.0"
)]
[OperatorImageContractProvider(typeof(ImageStitchingImageContractProvider))]
[OperatorGenerationDependency(typeof(ImageStitchingCore))]
[OperatorGenerationDependency(typeof(ImageStitchingImageContractProvider))]
[OperatorGenerationDependency(typeof(OperatorImageDepthHelper))]
[OperatorGenerationDependency(typeof(ImageInputRuntimeContractEvaluator))]
[OperatorGenerationDependency(typeof(MatPool))]
[OperatorParameterRule(
    "OverlapPercent",
    DisabledWhenAll = new[] { "Method!=Manual" },
    HiddenWhenAll = new[] { "Method!=Manual" },
    IgnoredWhenAll = new[] { "Method!=Manual" },
    ReasonCode = ImageStitchingCore.OverlapPercentRuleReasonCode)]
[AlgorithmInfo(
    Name = "基于 ORB 特征单应性配准与距离羽化/多频段金字塔融合的双图拼接",
    CoreApi = "ImageStitchingCore.TryResolveParameters / ImageStitchingCore.PlanFeatureStitchCanvas / ImageStitchingCore.PlanManualHorizontalLayout / ImageStitchingCore.DeterminePyramidLevels / ORB.DetectAndCompute / BFMatcher.KnnMatch / Cv2.FindHomography / Cv2.WarpPerspective / Cv2.DistanceTransform / Cv2.PyrDown / Cv2.PyrUp / Cv2.CheckRange",
    ImplementationStrategy = "将 4 通道输入或单/多通道混拼输入统一规范化为 3 通道 BGR（双单通道输入保持 1 通道）；FeatureBased 模式先将灰度安全量化至 8UC1 提取最多 1200 个 ORB 特征点，经汉明距离 KNN 与 0.75 比率筛选及 RANSAC 单应性矩阵估计（至少 8 对有效匹配），再经纯托管齐次分母同号、局部雅可比保向非奇异、凸四边形与画布面积膨胀防 OOM 校验后透视投影至联合包围盒画布（失败自动回退手动水平重叠拼接）；最后使用欧氏距离变换羽化或自适应层数拉普拉斯金字塔多频段融合消除接缝，并对 32F 输出执行有限值门禁。",
    TimeComplexity = "O(F² + W_out×H_out×C)",
    TypicalLatency = "含 ORB 特征匹配、托管像素级距离权重循环及金字塔构建，百万像素双图拼接通常在数十至上百毫秒量级",
    SpaceComplexity = "O(W_out×H_out×C)",
    SuitableUseCases = new[] { "大尺寸 PCB、长条形铝型材或宽幅卷材的双相机重叠视场全景拼图", "表面具有丰富角点与纹理特征且近似处于同一平面的相邻工位局部图像无缝合成" },
    UnsuitableUseCases = new[] { "大面积纯色、高反光无纹理或高重复规则网格表面在 FeatureBased 模式下的自动配准（特征不足或误匹配将回退或错位）", "存在显著三维景深视差的非平面大角度多视角图像拼接（单一平面单应性矩阵无法消除视差重影）" },
    KnownLimitations = new[] { "特征配准失败时不会直接报错，而是自动降级为按默认或指定 OverlapPercent 计算水平重叠的左右手动平移拼接（ManualHorizontalStitch）", "4 通道 BGRA 输入与 1/3/4 通道混合拼接会自动转为 3 通道 BGR 输出（丢弃 Alpha 通道）；仅支持 CV_8U/CV_16U/CV_32F 且两图位深须一致" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[InputPort("Image1", "输入图像1", PortDataType.Image, IsRequired = true, Description = "作为拼接基准坐标系（手动模式下位于左侧）的第一幅输入图像，支持 1/3/4 通道（CV_8U/CV_16U/CV_32F）。")]
[InputPort("Image2", "输入图像2", PortDataType.Image, IsRequired = true, Description = "待配准投影或向右拼接的第二幅输入图像，位深须与输入图像1一致（4 通道或跨通道输入会自动对齐为 3 通道 BGR）。")]
[OutputPort("Image", "拼接图像", PortDataType.Image, Description = "完成几何配准与重叠区接缝融合后的全景拼接图像（双单通道输入输出 1 通道，其余输出 3 通道 BGR，位深与输入一致）。")]
[OutputPort("OverlapRatio", "重叠比例", PortDataType.Float, Description = "两幅图像有效区域的实际重叠率（0.0~1.0）：特征模式下为有效掩膜交并比，手动模式下为重叠宽度占较窄图宽度的比例。")]
[OperatorParam("Method", "Method", "enum", Description = "配准拼接方式：FeatureBased 使用 ORB 特征与单应性矩阵自动配准（失败时回退手动拼接），Manual 按固定重叠率水平左右拼接。", DefaultValue = "FeatureBased", Options = new[] { "FeatureBased|特征点自动配准", "Manual|手动水平拼接" })]
[OperatorParam("OverlapPercent", "Overlap Percent", "double", Description = "手动模式（Method=Manual）两图水平重叠宽度占较窄图像宽度的百分比（单位 %，范围 0.0~90.0）。", DefaultValue = 20.0, Min = 0.0, Max = 90.0)]
[OperatorParam("BlendMode", "Blend Mode", "enum", Description = "重叠区域接缝融合策略：Linear 采用掩膜距离变换线性羽化过渡，MultiBand 采用拉普拉斯金字塔多频段融合抑制鬼影与曝光差。", DefaultValue = "Linear", Options = new[] { "Linear|距离羽化融合", "MultiBand|多频段金字塔融合" })]
public class ImageStitchingOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.ImageStitching;

    public ImageStitchingOperator(ILogger<ImageStitchingOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!ImageStitchingCore.TryResolveInputEntries(
                inputs,
                out var image1Key,
                out var rawImage1,
                out var image2Key,
                out var rawImage2,
                out var inputEntryError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(inputEntryError));
        }

        // 原位规范化大小写非标准端口键，确保运行时图像契约校验与基类生命周期释放生效，防止 ImageWrapper 泄漏
        var hadNonCanonicalPortKey = false;
        if (inputs is not null)
        {
            if (!string.Equals(image1Key, "Image1", StringComparison.Ordinal))
            {
                inputs.Remove(image1Key);
                inputs["Image1"] = rawImage1!;
                hadNonCanonicalPortKey = true;
            }

            if (!string.Equals(image2Key, "Image2", StringComparison.Ordinal))
            {
                inputs.Remove(image2Key);
                inputs["Image2"] = rawImage2!;
                hadNonCanonicalPortKey = true;
            }
        }

        if (hadNonCanonicalPortKey &&
            !ImageInputRuntimeContractEvaluator.TryValidate(
                GetType(),
                OperatorType,
                @operator,
                inputs,
                out var runtimeContractError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(runtimeContractError));
        }

        if (!TryGetInputImage(inputs, "Image1", out var image1) || image1 is null ||
            !TryGetInputImage(inputs, "Image2", out var image2) || image2 is null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Image1 and Image2 are required"));
        }

        if (!ImageStitchingCore.TryResolveParameters(@operator, out var parameters, out var paramError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(paramError));
        }

        var rawSrc1 = image1.GetMat();
        var rawSrc2 = image2.GetMat();
        if (rawSrc1.Empty() || rawSrc2.Empty() ||
            rawSrc1.Rows <= 0 || rawSrc1.Cols <= 0 ||
            rawSrc2.Rows <= 0 || rawSrc2.Cols <= 0)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input images are invalid"));
        }

        var depth1Name = ImageInputRuntimeContractEvaluator.ToDepthName(rawSrc1.Depth());
        if (!ImageStitchingCore.TryValidateImageLayout(depth1Name, rawSrc1.Channels(), "Image1", out var depth1, out _, out var layoutError1))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(layoutError1));
        }

        var depth2Name = ImageInputRuntimeContractEvaluator.ToDepthName(rawSrc2.Depth());
        if (!ImageStitchingCore.TryValidateImageLayout(depth2Name, rawSrc2.Channels(), "Image2", out var depth2, out _, out var layoutError2))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(layoutError2));
        }

        if (depth1 != depth2)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(
                $"Input images must have matching bit depths (Image1: {rawSrc1.Type()}, Image2: {rawSrc2.Type()})"));
        }

        if (depth1 == ImageStitchingDepth.Cv32F)
        {
            if (!Cv2.CheckRange(rawSrc1, quiet: true))
            {
                return Task.FromResult(OperatorExecutionOutput.Failure(
                    $"{ImageStitchingCore.FailureCodeNonFiniteInput}: Input port Image1 ({rawSrc1.Type()}) contains NaN or Infinity pixel values."));
            }

            if (!Cv2.CheckRange(rawSrc2, quiet: true))
            {
                return Task.FromResult(OperatorExecutionOutput.Failure(
                    $"{ImageStitchingCore.FailureCodeNonFiniteInput}: Input port Image2 ({rawSrc2.Type()}) contains NaN or Infinity pixel values."));
            }
        }

        cancellationToken.ThrowIfCancellationRequested();

        Mat? normalized1 = null;
        Mat? normalized2 = null;
        Mat? stitched = null;
        try
        {
            if (!TryNormalizeInputPair(rawSrc1, rawSrc2, out normalized1, out normalized2, out var channelError))
            {
                return Task.FromResult(OperatorExecutionOutput.Failure(channelError));
            }

            var src1 = normalized1 ?? rawSrc1;
            var src2 = normalized2 ?? rawSrc2;

            var overlapRatio = 0.0;
            var methodApplied = parameters.CanonicalMethod;
            var featureSucceeded = false;

            if (parameters.Method == ImageStitchingMethod.FeatureBased)
            {
                if (TryFeatureBasedStitch(
                        src1,
                        src2,
                        parameters.BlendMode,
                        cancellationToken,
                        out var featureStitched,
                        out overlapRatio,
                        out var featureFailureReason) &&
                    featureStitched is not null)
                {
                    stitched = featureStitched;
                    methodApplied = "FeatureBased";
                    featureSucceeded = true;
                }
                else
                {
                    Logger.LogDebug("FeatureBased stitching fell back to manual horizontal layout: {Reason}", featureFailureReason);
                }
            }

            if (!featureSucceeded)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!TryManualHorizontalStitch(
                        src1,
                        src2,
                        parameters.OverlapPercent,
                        parameters.BlendMode,
                        cancellationToken,
                        out stitched,
                        out overlapRatio,
                        out var manualError) ||
                    stitched is null)
                {
                    return Task.FromResult(OperatorExecutionOutput.Failure(manualError));
                }

                methodApplied = parameters.Method == ImageStitchingMethod.FeatureBased
                    ? "ManualFallback"
                    : parameters.CanonicalMethod;
            }

            if (stitched is null)
            {
                return Task.FromResult(OperatorExecutionOutput.Failure("Image stitching produced an empty result."));
            }

            if (stitched.Depth() == MatType.CV_32F && !Cv2.CheckRange(stitched, quiet: true))
            {
                return Task.FromResult(OperatorExecutionOutput.Failure(
                    $"{ImageStitchingCore.FailureCodeNonFiniteOutput}: Stitched CV_32F output contains NaN or Infinity values."));
            }

            cancellationToken.ThrowIfCancellationRequested();

            var output = new Dictionary<string, object>
            {
                { "OverlapRatio", overlapRatio },
                { "BlendModeApplied", parameters.CanonicalBlendMode },
                { "BlendImplementation", ImageStitchingCore.ResolveBlendImplementation(parameters.BlendMode) },
                { "MethodApplied", methodApplied },
                { "FallbackTriggered", parameters.Method == ImageStitchingMethod.FeatureBased && !featureSucceeded }
            };

            var outputDict = CreateImageOutput(stitched, output);
            stitched = null;

            return Task.FromResult(OperatorExecutionOutput.Success(outputDict));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "ImageStitching execution failed.");
            return Task.FromResult(OperatorExecutionOutput.Failure($"ImageStitching execution failed: {ex.Message}"));
        }
        finally
        {
            ReturnMat(normalized1);
            ReturnMat(normalized2);
            ReturnMat(stitched);
        }
    }

    public override ValidationResult ValidateParameters(Operator @operator) =>
        ImageStitchingCore.ValidateParameters(@operator);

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

        // 双单通道保持 1 通道流水线
        if (ch1 == 1 && ch2 == 1)
        {
            return true;
        }

        // 双 3 通道零额外拷贝
        if (ch1 == 3 && ch2 == 3)
        {
            return true;
        }

        // 4 通道 BGRA 或混合 C1/C3/C4 输入统一对齐为 3 通道 BGR
        try
        {
            if (ch1 != 3)
            {
                owned1 = EnsureBgrColorPooled(src1);
            }

            if (ch2 != 3)
            {
                owned2 = EnsureBgrColorPooled(src2);
            }

            return true;
        }
        catch
        {
            ReturnMat(owned1);
            ReturnMat(owned2);
            owned1 = null;
            owned2 = null;
            throw;
        }
    }

    internal static bool TryFeatureBasedStitch(
        Mat src1,
        Mat src2,
        ImageStitchingBlendMode blendMode,
        CancellationToken cancellationToken,
        out Mat? stitched,
        out double overlapRatio,
        out string failureReason)
    {
        stitched = null;
        overlapRatio = 0.0;
        failureReason = string.Empty;

        cancellationToken.ThrowIfCancellationRequested();

        Mat? gray1 = null;
        Mat? gray2 = null;
        Mat? warped1 = null;
        Mat? warped2 = null;
        Mat? mask1 = null;
        Mat? mask2 = null;
        Mat? overlapMask = null;
        Mat? unionMask = null;
        try
        {
            gray1 = CreateGray8UPooled(src1);
            gray2 = CreateGray8UPooled(src2);

            using var orb = ORB.Create(1200);
            using var desc1 = new Mat();
            using var desc2 = new Mat();
            orb.DetectAndCompute(gray1, null, out var kp1, desc1);
            orb.DetectAndCompute(gray2, null, out var kp2, desc2);

            cancellationToken.ThrowIfCancellationRequested();

            if (desc1.Empty() || desc2.Empty() || kp1.Length < ImageStitchingCore.MinRansacInlierCount || kp2.Length < ImageStitchingCore.MinRansacInlierCount)
            {
                failureReason = "Insufficient ORB keypoints for feature-based stitching.";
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

            if (good.Count < ImageStitchingCore.MinRansacInlierCount)
            {
                failureReason = "Insufficient Lowe-ratio filtered feature matches for homography estimation.";
                return false;
            }

            var srcPts = good.Select(m => kp2[m.QueryIdx].Pt).ToArray();
            var dstPts = good.Select(m => kp1[m.TrainIdx].Pt).ToArray();

            if (!TryEstimateValidatedHomography(srcPts, dstPts, out var validatedHomography, out _, out _, out failureReason) ||
                validatedHomography is null)
            {
                return false;
            }

            using var homography = validatedHomography;

            var hData = new double[9];
            for (var r = 0; r < 3; r++)
            {
                for (var c = 0; c < 3; c++)
                {
                    hData[(r * 3) + c] = homography.At<double>(r, c);
                }
            }

            var canvasPlan = ImageStitchingCore.PlanFeatureStitchCanvas(
                src1.Width,
                src1.Height,
                src2.Width,
                src2.Height,
                hData);
            if (!canvasPlan.IsValid)
            {
                failureReason = canvasPlan.FailureReason;
                return false;
            }

            cancellationToken.ThrowIfCancellationRequested();

            using var translationExpr = Mat.Eye(3, 3, MatType.CV_64FC1);
            using var translation = translationExpr.ToMat();
            translation.Set(0, 2, canvasPlan.OffsetX);
            translation.Set(1, 2, canvasPlan.OffsetY);
            using var translatedHomography = new Mat();
            using var noMatrix = new Mat();
            Cv2.Gemm(translation, homography, 1.0, noMatrix, 0.0, translatedHomography);

            var canvasSize = new Size(canvasPlan.CanvasWidth, canvasPlan.CanvasHeight);
            warped1 = MatPool.Shared.Rent(canvasPlan.CanvasWidth, canvasPlan.CanvasHeight, src1.Type());
            warped2 = MatPool.Shared.Rent(canvasPlan.CanvasWidth, canvasPlan.CanvasHeight, src2.Type());
            Cv2.WarpPerspective(src1, warped1, translation, canvasSize);
            Cv2.WarpPerspective(src2, warped2, translatedHomography, canvasSize);

            cancellationToken.ThrowIfCancellationRequested();

            // 使用全白源掩膜经相同单应变换生成几何有效区掩膜，避免合法纯黑/极暗像素被误判为空洞
            mask1 = CreateWarpedValidMask8U(src1.Size(), translation, canvasSize);
            mask2 = CreateWarpedValidMask8U(src2.Size(), translatedHomography, canvasSize);
            overlapMask = MatPool.Shared.Rent(canvasPlan.CanvasWidth, canvasPlan.CanvasHeight, MatType.CV_8UC1);
            Cv2.BitwiseAnd(mask1, mask2, overlapMask);
            var overlapPixels = Cv2.CountNonZero(overlapMask);
            if (overlapPixels <= 0)
            {
                failureReason = "Warped images have zero geometric overlap after homography alignment.";
                return false;
            }

            unionMask = MatPool.Shared.Rent(canvasPlan.CanvasWidth, canvasPlan.CanvasHeight, MatType.CV_8UC1);
            Cv2.BitwiseOr(mask1, mask2, unionMask);
            var unionPixels = Cv2.CountNonZero(unionMask);

            var estimatedOverlapWidth = Math.Min(canvasPlan.CanvasWidth, Math.Max(0, overlapPixels / Math.Max(1, canvasPlan.CanvasHeight)));
            stitched = BlendWarpedImages(warped1, warped2, mask1, mask2, blendMode, estimatedOverlapWidth, cancellationToken);
            overlapRatio = Math.Clamp(overlapPixels / (double)Math.Max(1, unionPixels), 0.0, 1.0);
            return true;
        }
        finally
        {
            ReturnMat(unionMask);
            ReturnMat(overlapMask);
            ReturnMat(mask2);
            ReturnMat(mask1);
            ReturnMat(warped2);
            ReturnMat(warped1);
            ReturnMat(gray2);
            ReturnMat(gray1);
        }
    }

    internal static bool TryEstimateValidatedHomography(
        Point2f[] srcPts,
        Point2f[] dstPts,
        out Mat? homography,
        out int inlierCount,
        out double inlierRatio,
        out string failureReason)
    {
        homography = null;
        inlierCount = 0;
        inlierRatio = 0.0;
        failureReason = string.Empty;

        if (srcPts.Length < ImageStitchingCore.MinRansacInlierCount || dstPts.Length != srcPts.Length)
        {
            failureReason = "Insufficient matched point pairs for RANSAC homography estimation.";
            return false;
        }

        using var inlierMask = new Mat();
        Mat? candidate = null;
        try
        {
            using var srcInput = InputArray.Create(srcPts);
            using var dstInput = InputArray.Create(dstPts);
            candidate = Cv2.FindHomography(
                srcInput,
                dstInput,
                HomographyMethods.Ransac,
                3,
                inlierMask);

            if (candidate.Empty() || candidate.Rows != 3 || candidate.Cols != 3)
            {
                failureReason = "RANSAC failed to estimate a valid 3x3 homography matrix.";
                return false;
            }

            inlierCount = inlierMask.Empty() ? 0 : Cv2.CountNonZero(inlierMask);
            if (!ImageStitchingCore.EvaluateRansacInliers(inlierCount, srcPts.Length, out inlierRatio, out failureReason))
            {
                return false;
            }

            homography = candidate;
            candidate = null;
            return true;
        }
        finally
        {
            candidate?.Dispose();
        }
    }

    private static bool TryManualHorizontalStitch(
        Mat src1,
        Mat src2,
        double overlapPercent,
        ImageStitchingBlendMode blendMode,
        CancellationToken cancellationToken,
        out Mat? stitched,
        out double overlapRatio,
        out string error)
    {
        stitched = null;
        overlapRatio = 0.0;
        error = string.Empty;

        var layout = ImageStitchingCore.PlanManualHorizontalLayout(
            src1.Width,
            src1.Height,
            src2.Width,
            src2.Height,
            overlapPercent);
        if (!layout.IsValid)
        {
            error = layout.FailureReason;
            return false;
        }

        if (layout.OverlapWidth <= 0)
        {
            Mat? direct = MatPool.Shared.Rent(layout.CanvasWidth, layout.CanvasHeight, src1.Type());
            try
            {
                direct.SetTo(Scalar.All(0));
                using (var roi1 = new Mat(direct, new Rect(0, 0, src1.Width, src1.Height)))
                {
                    src1.CopyTo(roi1);
                }

                using (var roi2 = new Mat(direct, new Rect(layout.Image2StartX, 0, src2.Width, src2.Height)))
                {
                    src2.CopyTo(roi2);
                }

                stitched = direct;
                direct = null;
                overlapRatio = layout.OverlapRatio;
                return true;
            }
            finally
            {
                ReturnMat(direct);
            }
        }

        Mat? warped1 = null;
        Mat? warped2 = null;
        Mat? mask1 = null;
        Mat? mask2 = null;
        try
        {
            warped1 = MatPool.Shared.Rent(layout.CanvasWidth, layout.CanvasHeight, src1.Type());
            warped1.SetTo(Scalar.All(0));
            warped2 = MatPool.Shared.Rent(layout.CanvasWidth, layout.CanvasHeight, src1.Type());
            warped2.SetTo(Scalar.All(0));
            mask1 = MatPool.Shared.Rent(layout.CanvasWidth, layout.CanvasHeight, MatType.CV_8UC1);
            mask1.SetTo(Scalar.Black);
            mask2 = MatPool.Shared.Rent(layout.CanvasWidth, layout.CanvasHeight, MatType.CV_8UC1);
            mask2.SetTo(Scalar.Black);

            using (var roi1 = new Mat(warped1, new Rect(0, 0, src1.Width, src1.Height)))
            using (var maskRoi1 = new Mat(mask1, new Rect(0, 0, src1.Width, src1.Height)))
            {
                src1.CopyTo(roi1);
                maskRoi1.SetTo(Scalar.White);
            }

            using (var roi2 = new Mat(warped2, new Rect(layout.Image2StartX, 0, src2.Width, src2.Height)))
            using (var maskRoi2 = new Mat(mask2, new Rect(layout.Image2StartX, 0, src2.Width, src2.Height)))
            {
                src2.CopyTo(roi2);
                maskRoi2.SetTo(Scalar.White);
            }

            cancellationToken.ThrowIfCancellationRequested();

            stitched = BlendWarpedImages(warped1, warped2, mask1, mask2, blendMode, layout.OverlapWidth, cancellationToken);
            overlapRatio = layout.OverlapRatio;
            return true;
        }
        finally
        {
            ReturnMat(mask2);
            ReturnMat(mask1);
            ReturnMat(warped2);
            ReturnMat(warped1);
        }
    }

    internal static Mat CreateWarpedValidMask8U(Size sourceSize, Mat homography, Size canvasSize)
    {
        Mat? sourceMask = null;
        Mat? warpedMask = null;
        try
        {
            sourceMask = MatPool.Shared.Rent(sourceSize.Width, sourceSize.Height, MatType.CV_8UC1);
            sourceMask.SetTo(Scalar.White);
            warpedMask = MatPool.Shared.Rent(canvasSize.Width, canvasSize.Height, MatType.CV_8UC1);
            Cv2.WarpPerspective(
                sourceMask,
                warpedMask,
                homography,
                canvasSize,
                InterpolationFlags.Nearest,
                BorderTypes.Constant,
                Scalar.Black);
            var output = warpedMask;
            warpedMask = null;
            return output;
        }
        finally
        {
            ReturnMat(warpedMask);
            ReturnMat(sourceMask);
        }
    }

    private static Mat BlendWarpedImages(
        Mat first,
        Mat second,
        Mat firstMask,
        Mat secondMask,
        ImageStitchingBlendMode blendMode,
        int overlapWidth,
        CancellationToken cancellationToken)
    {
        if (blendMode == ImageStitchingBlendMode.MultiBand)
        {
            return MultiBandBlend(first, second, firstMask, secondMask, overlapWidth, cancellationToken);
        }

        return FeatherBlend(first, second, firstMask, secondMask, cancellationToken);
    }

    internal static Mat FeatherBlend(
        Mat first,
        Mat second,
        Mat firstMask,
        Mat secondMask,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        Mat? result = null;
        Mat? overlapMask = null;
        Mat? firstDistance = null;
        Mat? secondDistance = null;
        Mat? firstWeightRoi = null;
        Mat? weightForChannels = null;
        Mat? inverseWeight = null;
        Mat? firstFloatRoi = null;
        Mat? secondFloatRoi = null;
        Mat? weightedFirst = null;
        Mat? weightedSecond = null;
        Mat? blendedFloatRoi = null;
        Mat? blendedRoi = null;
        try
        {
            result = MatPool.Shared.Rent(first.Width, first.Height, first.Type());
            result.SetTo(Scalar.All(0));

            // 非重叠区直接按有效掩膜精确复制源图像素，仅对重叠区 ROI 执行浮点羽化融合
            first.CopyTo(result, firstMask);
            second.CopyTo(result, secondMask);

            overlapMask = MatPool.Shared.Rent(first.Width, first.Height, MatType.CV_8UC1);
            Cv2.BitwiseAnd(firstMask, secondMask, overlapMask);
            var overlapRect = ComputeNonZeroBoundingRect8U(overlapMask);
            if (overlapRect.Width <= 0 || overlapRect.Height <= 0)
            {
                var directOutput = result;
                result = null;
                return directOutput;
            }

            firstDistance = MatPool.Shared.Rent(first.Width, first.Height, MatType.CV_32FC1);
            secondDistance = MatPool.Shared.Rent(first.Width, first.Height, MatType.CV_32FC1);
            Cv2.DistanceTransform(firstMask, firstDistance, DistanceTypes.L2, DistanceTransformMasks.Mask3);
            Cv2.DistanceTransform(secondMask, secondDistance, DistanceTypes.L2, DistanceTransformMasks.Mask3);

            cancellationToken.ThrowIfCancellationRequested();

            var floatType = MatType.MakeType(MatType.CV_32F, first.Channels());
            using var firstDistRoi = new Mat(firstDistance, overlapRect);
            using var secondDistRoi = new Mat(secondDistance, overlapRect);
            using var overlapMaskRoi = new Mat(overlapMask, overlapRect);
            firstWeightRoi = ComputeOverlapWeightRoi(firstDistRoi, secondDistRoi);
            weightForChannels = ExpandWeightChannels(firstWeightRoi, first.Channels());
            inverseWeight = MatPool.Shared.Rent(overlapRect.Width, overlapRect.Height, floatType);
            Cv2.Subtract(Scalar.All(1.0), weightForChannels, inverseWeight);

            using var firstRoi = new Mat(first, overlapRect);
            using var secondRoi = new Mat(second, overlapRect);
            firstFloatRoi = MatPool.Shared.Rent(overlapRect.Width, overlapRect.Height, floatType);
            secondFloatRoi = MatPool.Shared.Rent(overlapRect.Width, overlapRect.Height, floatType);
            firstRoi.ConvertTo(firstFloatRoi, floatType);
            secondRoi.ConvertTo(secondFloatRoi, floatType);

            weightedFirst = MatPool.Shared.Rent(overlapRect.Width, overlapRect.Height, floatType);
            weightedSecond = MatPool.Shared.Rent(overlapRect.Width, overlapRect.Height, floatType);
            Cv2.Multiply(firstFloatRoi, weightForChannels, weightedFirst);
            Cv2.Multiply(secondFloatRoi, inverseWeight, weightedSecond);

            blendedFloatRoi = MatPool.Shared.Rent(overlapRect.Width, overlapRect.Height, floatType);
            Cv2.Add(weightedFirst, weightedSecond, blendedFloatRoi);

            blendedRoi = MatPool.Shared.Rent(overlapRect.Width, overlapRect.Height, first.Type());
            blendedFloatRoi.ConvertTo(blendedRoi, first.Type());

            using var resultRoi = new Mat(result, overlapRect);
            blendedRoi.CopyTo(resultRoi, overlapMaskRoi);

            var output = result;
            result = null;
            return output;
        }
        finally
        {
            ReturnMat(blendedRoi);
            ReturnMat(blendedFloatRoi);
            ReturnMat(weightedSecond);
            ReturnMat(weightedFirst);
            ReturnMat(secondFloatRoi);
            ReturnMat(firstFloatRoi);
            ReturnMat(inverseWeight);
            ReturnMat(weightForChannels);
            ReturnMat(firstWeightRoi);
            ReturnMat(secondDistance);
            ReturnMat(firstDistance);
            ReturnMat(overlapMask);
            ReturnMat(result);
        }
    }

    private static Mat MultiBandBlend(
        Mat first,
        Mat second,
        Mat firstMask,
        Mat secondMask,
        int overlapWidth,
        CancellationToken cancellationToken)
    {
        var floatType = MatType.MakeType(MatType.CV_32F, first.Channels());
        Mat? firstFloat = null;
        Mat? secondFloat = null;
        Mat? firstWeight = null;
        Mat? blendedFloat = null;
        Mat? result = null;
        Mat? onlyFirstMask = null;
        Mat? onlySecondMask = null;
        Mat? unionMask = null;
        Mat? outsideUnionMask = null;
        try
        {
            firstFloat = MatPool.Shared.Rent(first.Width, first.Height, floatType);
            secondFloat = MatPool.Shared.Rent(second.Width, second.Height, floatType);
            first.ConvertTo(firstFloat, floatType);
            second.ConvertTo(secondFloat, floatType);

            // 消除金字塔卷积跨过掩膜有效边界引入黑背景暗晕与振铃：
            // 将另一幅图的独占有效区像素互填到本图无效区，使两路输入在并集有效区内连续平滑，融合后再按并集掩膜清零外部背景。
            onlyFirstMask = MatPool.Shared.Rent(first.Width, first.Height, MatType.CV_8UC1);
            onlySecondMask = MatPool.Shared.Rent(first.Width, first.Height, MatType.CV_8UC1);
            unionMask = MatPool.Shared.Rent(first.Width, first.Height, MatType.CV_8UC1);
            outsideUnionMask = MatPool.Shared.Rent(first.Width, first.Height, MatType.CV_8UC1);
            Cv2.BitwiseNot(secondMask, onlyFirstMask);
            Cv2.BitwiseAnd(firstMask, onlyFirstMask, onlyFirstMask);
            Cv2.BitwiseNot(firstMask, onlySecondMask);
            Cv2.BitwiseAnd(secondMask, onlySecondMask, onlySecondMask);
            Cv2.BitwiseOr(firstMask, secondMask, unionMask);
            Cv2.BitwiseNot(unionMask, outsideUnionMask);

            secondFloat.CopyTo(firstFloat, onlySecondMask);
            firstFloat.CopyTo(secondFloat, onlyFirstMask);

            firstWeight = CreateFeatherWeight(firstMask, secondMask, cancellationToken);
            var levels = ImageStitchingCore.DeterminePyramidLevels(first.Width, first.Height, overlapWidth);
            blendedFloat = BlendPyramid(firstFloat, secondFloat, firstWeight, levels, cancellationToken);
            blendedFloat.SetTo(Scalar.All(0.0), outsideUnionMask);

            result = MatPool.Shared.Rent(first.Width, first.Height, first.Type());
            blendedFloat.ConvertTo(result, first.Type());

            var output = result;
            result = null;
            return output;
        }
        finally
        {
            ReturnMat(outsideUnionMask);
            ReturnMat(unionMask);
            ReturnMat(onlySecondMask);
            ReturnMat(onlyFirstMask);
            ReturnMat(result);
            ReturnMat(blendedFloat);
            ReturnMat(firstWeight);
            ReturnMat(secondFloat);
            ReturnMat(firstFloat);
        }
    }

    internal static Mat CreateFeatherWeight(Mat firstMask, Mat secondMask, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        Mat? weight = null;
        Mat? overlapMask = null;
        Mat? firstDistance = null;
        Mat? secondDistance = null;
        Mat? overlapWeightRoi = null;
        try
        {
            weight = MatPool.Shared.Rent(firstMask.Width, firstMask.Height, MatType.CV_32FC1);
            weight.SetTo(Scalar.All(0.0));

            // 非重叠区：仅属于 firstMask 的像素权重为 1.0，仅属于 secondMask 与背景保持 0.0
            weight.SetTo(Scalar.All(1.0), firstMask);

            overlapMask = MatPool.Shared.Rent(firstMask.Width, firstMask.Height, MatType.CV_8UC1);
            Cv2.BitwiseAnd(firstMask, secondMask, overlapMask);
            var overlapRect = ComputeNonZeroBoundingRect8U(overlapMask);
            if (overlapRect.Width <= 0 || overlapRect.Height <= 0)
            {
                var directOutput = weight;
                weight = null;
                return directOutput;
            }

            firstDistance = MatPool.Shared.Rent(firstMask.Width, firstMask.Height, MatType.CV_32FC1);
            secondDistance = MatPool.Shared.Rent(firstMask.Width, firstMask.Height, MatType.CV_32FC1);
            Cv2.DistanceTransform(firstMask, firstDistance, DistanceTypes.L2, DistanceTransformMasks.Mask3);
            Cv2.DistanceTransform(secondMask, secondDistance, DistanceTypes.L2, DistanceTransformMasks.Mask3);

            cancellationToken.ThrowIfCancellationRequested();

            using var firstDistRoi = new Mat(firstDistance, overlapRect);
            using var secondDistRoi = new Mat(secondDistance, overlapRect);
            using var overlapMaskRoi = new Mat(overlapMask, overlapRect);
            overlapWeightRoi = ComputeOverlapWeightRoi(firstDistRoi, secondDistRoi);
            using var weightRoi = new Mat(weight, overlapRect);
            overlapWeightRoi.CopyTo(weightRoi, overlapMaskRoi);

            var output = weight;
            weight = null;
            return output;
        }
        finally
        {
            ReturnMat(overlapWeightRoi);
            ReturnMat(secondDistance);
            ReturnMat(firstDistance);
            ReturnMat(overlapMask);
            ReturnMat(weight);
        }
    }

    private static Mat ComputeOverlapWeightRoi(Mat firstDistanceRoi, Mat secondDistanceRoi)
    {
        var width = firstDistanceRoi.Width;
        var height = firstDistanceRoi.Height;
        Mat? clampedFirst = null;
        Mat? clampedSecond = null;
        Mat? sum = null;
        Mat? tinySumMask = null;
        Mat? safeSum = null;
        Mat? weight = null;
        try
        {
            clampedFirst = MatPool.Shared.Rent(width, height, MatType.CV_32FC1);
            clampedSecond = MatPool.Shared.Rent(width, height, MatType.CV_32FC1);
            Cv2.Max(firstDistanceRoi, Scalar.All(0.0), clampedFirst);
            Cv2.Max(secondDistanceRoi, Scalar.All(0.0), clampedSecond);

            sum = MatPool.Shared.Rent(width, height, MatType.CV_32FC1);
            Cv2.Add(clampedFirst, clampedSecond, sum);

            tinySumMask = MatPool.Shared.Rent(width, height, MatType.CV_8UC1);
            Cv2.Compare(sum, new Scalar(1e-6), tinySumMask, CmpType.LE);

            safeSum = MatPool.Shared.Rent(width, height, MatType.CV_32FC1);
            Cv2.Max(sum, Scalar.All(1e-6), safeSum);

            weight = MatPool.Shared.Rent(width, height, MatType.CV_32FC1);
            Cv2.Divide(clampedFirst, safeSum, weight);
            weight.SetTo(Scalar.All(0.5), tinySumMask);
            Cv2.Min(weight, Scalar.All(1.0), weight);
            Cv2.Max(weight, Scalar.All(0.0), weight);

            var output = weight;
            weight = null;
            return output;
        }
        finally
        {
            ReturnMat(weight);
            ReturnMat(safeSum);
            ReturnMat(tinySumMask);
            ReturnMat(sum);
            ReturnMat(clampedSecond);
            ReturnMat(clampedFirst);
        }
    }

    private static unsafe Rect ComputeNonZeroBoundingRect8U(Mat mask)
    {
        var rows = mask.Rows;
        var cols = mask.Cols;
        if (rows <= 0 || cols <= 0 || mask.Data == IntPtr.Zero)
        {
            return default;
        }

        var minX = cols;
        var minY = rows;
        var maxX = -1;
        var maxY = -1;

        for (var y = 0; y < rows; y++)
        {
            var row = new ReadOnlySpan<byte>(mask.Ptr(y).ToPointer(), cols);
            var first = row.IndexOfAnyExcept((byte)0);
            if (first < 0)
            {
                continue;
            }

            var last = row.LastIndexOfAnyExcept((byte)0);
            if (y < minY)
            {
                minY = y;
            }

            maxY = y;
            if (first < minX)
            {
                minX = first;
            }

            if (last > maxX)
            {
                maxX = last;
            }
        }

        GC.KeepAlive(mask);
        return maxX < minX || maxY < minY
            ? default
            : new Rect(minX, minY, maxX - minX + 1, maxY - minY + 1);
    }

    private static Mat BlendPyramid(
        Mat first,
        Mat second,
        Mat weight,
        int levels,
        CancellationToken cancellationToken)
    {
        var firstGaussian = new List<Mat>(levels);
        var secondGaussian = new List<Mat>(levels);
        var weightGaussian = new List<Mat>(levels);
        var firstLaplacian = new List<Mat>(levels);
        var secondLaplacian = new List<Mat>(levels);
        var blendedLevels = new List<Mat>(levels);

        try
        {
            BuildGaussianPyramidInto(first, levels, firstGaussian);
            BuildGaussianPyramidInto(second, levels, secondGaussian);
            BuildGaussianPyramidInto(weight, levels, weightGaussian);
            BuildLaplacianPyramidInto(firstGaussian, firstLaplacian);
            BuildLaplacianPyramidInto(secondGaussian, secondLaplacian);

            for (var i = 0; i < levels; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var levelWidth = firstLaplacian[i].Width;
                var levelHeight = firstLaplacian[i].Height;
                var levelType = firstLaplacian[i].Type();
                Mat? weightForChannels = null;
                Mat? inverseWeight = null;
                Mat? weightedFirst = null;
                Mat? weightedSecond = null;
                Mat? blended = null;
                try
                {
                    weightForChannels = ExpandWeightChannels(weightGaussian[i], first.Channels());
                    inverseWeight = MatPool.Shared.Rent(levelWidth, levelHeight, levelType);
                    Cv2.Subtract(Scalar.All(1.0), weightForChannels, inverseWeight);

                    weightedFirst = MatPool.Shared.Rent(levelWidth, levelHeight, levelType);
                    weightedSecond = MatPool.Shared.Rent(levelWidth, levelHeight, levelType);
                    Cv2.Multiply(firstLaplacian[i], weightForChannels, weightedFirst);
                    Cv2.Multiply(secondLaplacian[i], inverseWeight, weightedSecond);

                    blended = MatPool.Shared.Rent(levelWidth, levelHeight, levelType);
                    Cv2.Add(weightedFirst, weightedSecond, blended);
                    blendedLevels.Add(blended);
                    blended = null;
                }
                finally
                {
                    ReturnMat(blended);
                    ReturnMat(weightedSecond);
                    ReturnMat(weightedFirst);
                    ReturnMat(inverseWeight);
                    ReturnMat(weightForChannels);
                }
            }

            Mat? current = null;
            try
            {
                current = RentAndCopy(blendedLevels[^1]);
                for (var i = levels - 2; i >= 0; i--)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    var targetLevel = blendedLevels[i];
                    Mat? up = null;
                    Mat? next = null;
                    try
                    {
                        up = MatPool.Shared.Rent(targetLevel.Width, targetLevel.Height, targetLevel.Type());
                        Cv2.PyrUp(current, up, targetLevel.Size());
                        next = MatPool.Shared.Rent(targetLevel.Width, targetLevel.Height, targetLevel.Type());
                        Cv2.Add(up, targetLevel, next);
                        var previous = current;
                        current = next;
                        next = null;
                        ReturnMat(previous);
                    }
                    finally
                    {
                        ReturnMat(next);
                        ReturnMat(up);
                    }
                }

                var output = current;
                current = null;
                return output;
            }
            finally
            {
                ReturnMat(current);
            }
        }
        finally
        {
            ReturnMatList(firstGaussian);
            ReturnMatList(secondGaussian);
            ReturnMatList(weightGaussian);
            ReturnMatList(firstLaplacian);
            ReturnMatList(secondLaplacian);
            ReturnMatList(blendedLevels);
        }
    }

    private static void BuildGaussianPyramidInto(Mat source, int levels, List<Mat> target)
    {
        target.Add(RentAndCopy(source));
        for (var i = 1; i < levels; i++)
        {
            var prev = target[i - 1];
            var downWidth = (prev.Width + 1) / 2;
            var downHeight = (prev.Height + 1) / 2;
            Mat? down = MatPool.Shared.Rent(downWidth, downHeight, prev.Type());
            try
            {
                Cv2.PyrDown(prev, down);
                target.Add(down);
                down = null;
            }
            finally
            {
                ReturnMat(down);
            }
        }
    }

    private static void BuildLaplacianPyramidInto(IReadOnlyList<Mat> gaussian, List<Mat> target)
    {
        for (var i = 0; i < gaussian.Count - 1; i++)
        {
            var current = gaussian[i];
            Mat? up = null;
            Mat? level = null;
            try
            {
                up = MatPool.Shared.Rent(current.Width, current.Height, current.Type());
                Cv2.PyrUp(gaussian[i + 1], up, current.Size());
                level = MatPool.Shared.Rent(current.Width, current.Height, current.Type());
                Cv2.Subtract(current, up, level);
                target.Add(level);
                level = null;
            }
            finally
            {
                ReturnMat(level);
                ReturnMat(up);
            }
        }

        target.Add(RentAndCopy(gaussian[^1]));
    }

    private static Mat ExpandWeightChannels(Mat weight, int channels)
    {
        if (channels == 1)
        {
            return RentAndCopy(weight);
        }

        var weights = Enumerable.Repeat(weight, channels).ToArray();
        Mat? expanded = MatPool.Shared.Rent(weight.Width, weight.Height, MatType.MakeType(weight.Depth(), channels));
        try
        {
            Cv2.Merge(weights, expanded);
            var output = expanded;
            expanded = null;
            return output;
        }
        finally
        {
            ReturnMat(expanded);
        }
    }

    private static Mat EnsureBgrColorPooled(Mat src)
    {
        var channels = src.Channels();
        Mat? color = MatPool.Shared.Rent(src.Width, src.Height, MatType.MakeType(src.Depth(), 3));
        try
        {
            if (channels == 3)
            {
                src.CopyTo(color);
            }
            else if (channels == 1)
            {
                Cv2.CvtColor(src, color, ColorConversionCodes.GRAY2BGR);
            }
            else if (channels == 4)
            {
                Cv2.CvtColor(src, color, ColorConversionCodes.BGRA2BGR);
            }
            else
            {
                throw new InvalidOperationException($"Unsupported image channel count: {channels}. Expected 1, 3, or 4 channels.");
            }

            var output = color;
            color = null;
            return output;
        }
        finally
        {
            ReturnMat(color);
        }
    }

    private static Mat CreateGray8UPooled(Mat src)
    {
        var channels = src.Channels();
        if (src.Depth() == MatType.CV_8U)
        {
            Mat? gray = MatPool.Shared.Rent(src.Width, src.Height, MatType.CV_8UC1);
            try
            {
                if (channels == 1)
                {
                    src.CopyTo(gray);
                }
                else if (channels == 3)
                {
                    Cv2.CvtColor(src, gray, ColorConversionCodes.BGR2GRAY);
                }
                else if (channels == 4)
                {
                    Cv2.CvtColor(src, gray, ColorConversionCodes.BGRA2GRAY);
                }
                else
                {
                    throw new InvalidOperationException($"Unsupported image channel count: {channels}. Expected 1, 3, or 4 channels.");
                }

                var output = gray;
                gray = null;
                return output;
            }
            finally
            {
                ReturnMat(gray);
            }
        }

        Mat? grayNative = null;
        Mat? gray8 = null;
        try
        {
            Mat singleChannel;
            if (channels == 1)
            {
                singleChannel = src;
            }
            else
            {
                grayNative = MatPool.Shared.Rent(src.Width, src.Height, MatType.MakeType(src.Depth(), 1));
                if (channels == 3)
                {
                    Cv2.CvtColor(src, grayNative, ColorConversionCodes.BGR2GRAY);
                }
                else if (channels == 4)
                {
                    Cv2.CvtColor(src, grayNative, ColorConversionCodes.BGRA2GRAY);
                }
                else
                {
                    throw new InvalidOperationException($"Unsupported image channel count: {channels}. Expected 1, 3, or 4 channels.");
                }

                singleChannel = grayNative;
            }

            Cv2.MinMaxLoc(singleChannel, out double minValue, out double maxValue);
            if (!double.IsFinite(minValue) || !double.IsFinite(maxValue))
            {
                throw new InvalidOperationException("Image contains non-finite values and cannot be normalized to 8-bit.");
            }

            gray8 = MatPool.Shared.Rent(src.Width, src.Height, MatType.CV_8UC1);
            if (maxValue <= minValue)
            {
                singleChannel.ConvertTo(gray8, MatType.CV_8UC1, 0.0, 0.0);
            }
            else
            {
                var scale = 255.0 / (maxValue - minValue);
                var shift = -minValue * scale;
                singleChannel.ConvertTo(gray8, MatType.CV_8UC1, scale, shift);
            }

            var output = gray8;
            gray8 = null;
            return output;
        }
        finally
        {
            ReturnMat(gray8);
            ReturnMat(grayNative);
        }
    }

    private static Mat RentAndCopy(Mat source)
    {
        Mat? copy = MatPool.Shared.Rent(source.Width, source.Height, source.Type());
        try
        {
            source.CopyTo(copy);
            var output = copy;
            copy = null;
            return output;
        }
        finally
        {
            ReturnMat(copy);
        }
    }

    private static void ReturnMat(Mat? mat)
    {
        if (mat is not null)
        {
            MatPool.Shared.Return(mat);
        }
    }

    private static void ReturnMatList(List<Mat> mats)
    {
        foreach (var mat in mats)
        {
            ReturnMat(mat);
        }

        mats.Clear();
    }
}
