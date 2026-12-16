using System.Buffers;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "轮廓测量",
    Description = "计算轮廓面积、周长和质心，并支持按灰度权重估算面积。",
    CategoryId = OperatorCategoryId.Measurement,
    IconName = "contour-measure",
    Keywords = new[] { "Contour", "Area", "Perimeter", "Shape", "Centroid" },
    Version = "1.1.0"
)]
[AlgorithmInfo(
    Name = "局部包围盒 P95 稳健灰度归一化亚像素轮廓几何计量",
    CoreApi = "EnsureSingleChannelGray -> 原生深度比例阈值二值化 -> Cv2.FindContours (Tree/ApproxNone) -> ContourMeasurementCore(局部包围盒 P95 对比度归一化亚像素面积与加权质心)",
    ImplementationStrategy = "将 1/3/4 通道输入转为原生位深单通道灰度图并校验有限值，按源位深值域比例映射二值化阈值提取无压缩轮廓链（ApproxNone）；在裁剪后的紧凑局部包围盒 ROI 内统计前景第 95 百分位（P95）对比度并对单像素权重钳位于 [0, 1] 积分亚像素面积与灰度加权质心（零对比度/平坦常值前景安全回退至几何面积与几何矩/顶点/包围盒质心），按 [MinArea, MaxArea] 过滤后输出完整对齐的结果字段与 CV_8UC3 可视化画布。",
    TimeComplexity = "O(W*H + sum(W_i * H_i))（全图阈值轮廓提取加各候选轮廓局部包围盒线性阶统计与加权积分）",
    TypicalLatency = "2MP 图像含数十个常规轮廓约 2~8 ms",
    SpaceComplexity = "O(W*H + max(W_i * H_i))（仅分配紧凑局部包围盒掩膜并复用池化缓冲区）",
    SuitableUseCases = new[]
    {
        "背光或均匀明场照明下冲压零件、斑点、孔洞在 8U/16U/32F 图像上的亚像素面积、周长、圆度、等效直径与灰度质心测量。",
        "目标内部偶发孤立高光噪点（极值反光）但仍需稳定估算真实平台亚像素面积与抗偏移质心的工业检测。"
    },
    UnsuitableUseCases = new[]
    {
        "背景光照显著不均、单一全局灰度阈值无法稳定分割前景轮廓的场景（需先经自适应阈值或光照校正）。",
        "多目标边界严重粘连且未经形态学开运算或分水岭分离的独立个体面积计量。"
    },
    KnownLimitations = new[]
    {
        "采用 RetrievalModes.Tree 提取全层级轮廓，若目标内部存在面积落在 [MinArea, MaxArea] 内的嵌套内孔轮廓，也会被独立计入结果。",
        "内部使用正向 Binary 二值化提取亮于阈值的目标，暗色目标需在上游先做灰度反相。"
    },
    Dependencies = new[] { "OpenCvSharp" }
)]
[OperatorImageContractProvider(typeof(ContourMeasurementImageContractProvider))]
[OperatorGenerationDependency(typeof(ContourMeasurementCore))]
[OperatorGenerationDependency(typeof(ContourMeasurementImageContractProvider))]
[OperatorGenerationDependency(typeof(OperatorImageDepthHelper))]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = true, Description = "待执行阈值分割与轮廓几何测量的输入图像（支持 CV_8U / CV_16U / CV_32F 的 1/3/4 通道灰度、BGR 或 BGRA 图像）。")]
[OutputPort("Image", "结果图像", PortDataType.Image, Description = "叠加绘制了有效轮廓绿线、灰度加权质心红点及蓝色外接矩形框的 8 位 BGR 可视化图像。")]
[OutputPort("Area", "Area", PortDataType.Float, Description = "排序首位轮廓经前景 P95 稳健灰度归一化的亚像素覆盖面积（px²）；无有效轮廓时输出 0.0。")]
[OutputPort("Perimeter", "周长", PortDataType.Float, Description = "排序首位闭合轮廓的欧氏像素周长（px）；无有效轮廓时输出 0.0。")]
[OutputPort("ContourCount", "轮廓数量", PortDataType.Integer, Description = "满足 [MinArea, MaxArea] 面积范围约束的有效检出轮廓总数量。")]
[OperatorParam("Threshold", "Threshold", "double", DefaultValue = 127.0, Min = 0.0, Max = 255.0, Description = "前景二值化固定灰度阈值（8 位基准范围 0~255，对 16U/32F 按源值域比例映射），大于映射阈值的像素被分割为前景。")]
[OperatorParam("MinArea", "Min Area", "int", DefaultValue = 100, Min = 0, Description = "允许保留的最小轮廓有效像素面积下界（px²，设为 0 表示不限制最小面积）。")]
[OperatorParam("MaxArea", "Max Area", "int", DefaultValue = 100000, Min = 0, Description = "允许保留的最大轮廓有效像素面积上界（px²，须大于或等于 MinArea）。")]
[OperatorParam("SortBy", "Sort By", "enum", DefaultValue = "Area", Options = new[] { "Area|按面积降序", "Perimeter|按周长降序" }, Description = "多个有效轮廓检出时的降序排列依据，首位轮廓将作为主 Area/Perimeter 端口输出。")]
public class ContourMeasurementOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.ContourMeasurement;

    public ContourMeasurementOperator(ILogger<ContourMeasurementOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!TryGetInputImage(inputs, "Image", out var imageWrapper) || imageWrapper == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is required."));
        }

        if (!ContourMeasurementCore.TryResolveParameters(@operator, out var parameters, out var paramError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure($"[InvalidParameter] {paramError}"));
        }

        var src = imageWrapper.MatReadOnly;
        if (src.Empty())
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is invalid."));
        }

        var srcDepth = src.Depth();
        if (srcDepth != MatType.CV_8U && srcDepth != MatType.CV_16U && srcDepth != MatType.CV_32F)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(
                $"IMAGE_DEPTH_UNSUPPORTED: Unsupported image depth '{srcDepth}'. Expected CV_8U, CV_16U, or CV_32F."));
        }

        var srcChannels = src.Channels();
        if (srcChannels is not (1 or 3 or 4))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(
                $"IMAGE_CHANNELS_UNSUPPORTED: Unsupported image channel count '{srcChannels}'. Expected 1, 3, or 4 channels."));
        }

        if (srcDepth == MatType.CV_32F && !Cv2.CheckRange(src, quiet: true))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(
                "IMAGE_NONFINITE_INPUT: Input image contains non-finite values (NaN or Infinity)."));
        }

        using var gray = OperatorImageDepthHelper.EnsureSingleChannelGray(src);
        using var binary = new Mat();
        if (!TryBuildBinaryMaskAndResolveDomain(
                gray,
                parameters.Threshold,
                binary,
                out var depthKind,
                out var thresholdDomain,
                out var maskError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(maskError));
        }

        cancellationToken.ThrowIfCancellationRequested();
        Cv2.FindContours(binary, out var contours, out _, RetrievalModes.Tree, ContourApproximationModes.ApproxNone);

        var domainSpan = Math.Max(0.0, thresholdDomain.DomainMax - thresholdDomain.DomainMin);
        var candidates = new List<ContourMeasurementItem>(contours.Length);
        double[]? pooledIntensities = null;
        byte[]? pooledMask = null;

        try
        {
            for (var i = 0; i < contours.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var contour = contours[i];
                if (contour.Length == 0)
                {
                    continue;
                }

                var rawRect = Cv2.BoundingRect(contour);
                var roi = ContourMeasurementCore.ClampRoiToImage(
                    rawRect.X,
                    rawRect.Y,
                    rawRect.Width,
                    rawRect.Height,
                    gray.Cols,
                    gray.Rows);
                if (roi.Width <= 0 || roi.Height <= 0)
                {
                    continue;
                }

                var rectArea = (double)roi.Width * roi.Height;
                if (parameters.MinArea > 0 && rectArea + 1e-6 < parameters.MinArea)
                {
                    continue;
                }

                using var contourMask = new Mat(roi.Height, roi.Width, MatType.CV_8UC1, Scalar.Black);
                Cv2.DrawContours(
                    contourMask,
                    contours,
                    i,
                    Scalar.White,
                    -1,
                    LineTypes.Link8,
                    hierarchy: null,
                    maxLevel: int.MaxValue,
                    offset: new Point(-roi.X, -roi.Y));

                var roiPixels = roi.Width * roi.Height;
                if (pooledIntensities is null || pooledIntensities.Length < roiPixels)
                {
                    if (pooledIntensities is not null)
                    {
                        ArrayPool<double>.Shared.Return(pooledIntensities);
                    }

                    pooledIntensities = ArrayPool<double>.Shared.Rent(roiPixels);
                }

                if (pooledMask is null || pooledMask.Length < roiPixels)
                {
                    if (pooledMask is not null)
                    {
                        ArrayPool<byte>.Shared.Return(pooledMask);
                    }

                    pooledMask = ArrayPool<byte>.Shared.Rent(roiPixels);
                }

                ExtractRoiBuffers(gray, depthKind, contourMask, roi, pooledIntensities.AsSpan(0, roiPixels), pooledMask.AsSpan(0, roiPixels));

                var geometricArea = Cv2.ContourArea(contour);
                var perimeter = Cv2.ArcLength(contour, true);
                var geomMoments = Cv2.Moments(contour);
                var pointView = new OpenCvContourPointList(contour);

                if (!ContourMeasurementCore.TryComputeRobustRoiMetrics(
                        pooledIntensities.AsSpan(0, roiPixels),
                        pooledMask.AsSpan(0, roiPixels),
                        roi,
                        thresholdDomain.BackgroundBaseline,
                        domainSpan,
                        geometricArea,
                        perimeter,
                        contour.Length,
                        geomMoments.M00,
                        geomMoments.M10,
                        geomMoments.M01,
                        pointView,
                        i,
                        out var item,
                        out var metricError))
                {
                    return Task.FromResult(OperatorExecutionOutput.Failure(metricError));
                }

                if (item.Area >= parameters.MinArea && item.Area <= parameters.MaxArea)
                {
                    candidates.Add(item);
                }
            }
        }
        finally
        {
            if (pooledIntensities is not null)
            {
                ArrayPool<double>.Shared.Return(pooledIntensities);
            }

            if (pooledMask is not null)
            {
                ArrayPool<byte>.Shared.Return(pooledMask);
            }
        }

        var sortedContours = ContourMeasurementCore.FilterAndSortContours(candidates, parameters);

        Mat? resultImage = null;
        try
        {
            resultImage = OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas(src);
            for (var k = 0; k < sortedContours.Count; k++)
            {
                var item = sortedContours[k];
                if (item.Index >= 0 && item.Index < contours.Length)
                {
                    Cv2.DrawContours(resultImage, contours, item.Index, new Scalar(0, 255, 0), 2);
                }

                var drawX = (int)Math.Round(Math.Clamp(item.CenterX, 0.0, Math.Max(0, resultImage.Cols - 1)));
                var drawY = (int)Math.Round(Math.Clamp(item.CenterY, 0.0, Math.Max(0, resultImage.Rows - 1)));
                Cv2.Circle(resultImage, new Point(drawX, drawY), 3, new Scalar(0, 0, 255), -1);
                Cv2.Rectangle(
                    resultImage,
                    new Rect(item.BoundingRect.X, item.BoundingRect.Y, item.BoundingRect.Width, item.BoundingRect.Height),
                    new Scalar(255, 0, 0),
                    1);
            }

            var additionalData = ContourMeasurementCore.BuildOutputData(sortedContours);
            var output = CreateImageOutput(resultImage, additionalData);
            resultImage = null;
            return Task.FromResult(OperatorExecutionOutput.Success(output));
        }
        finally
        {
            resultImage?.Dispose();
        }
    }

    public override ValidationResult ValidateParameters(Operator @operator) =>
        ContourMeasurementCore.ValidateParameters(@operator);

    private static unsafe bool TryBuildBinaryMaskAndResolveDomain(
        Mat gray,
        double byteThreshold,
        Mat binary,
        out ContourPixelDepthKind depthKind,
        out ContourThresholdDomain domain,
        out string error)
    {
        domain = default;
        var matType = gray.Type();
        var rows = gray.Rows;
        var cols = gray.Cols;

        if (matType == MatType.CV_8UC1)
        {
            depthKind = ContourPixelDepthKind.UInt8;
            if (!ContourMeasurementCore.TryResolveThresholdDomain(depthKind, byteThreshold, 0.0, 255.0, out domain, out error))
            {
                return false;
            }

            Cv2.Threshold(gray, binary, domain.NativeThreshold, 255, ThresholdTypes.Binary);
            return true;
        }

        if (matType == MatType.CV_16UC1)
        {
            depthKind = ContourPixelDepthKind.UInt16;
            if (!ContourMeasurementCore.TryResolveThresholdDomain(depthKind, byteThreshold, 0.0, ushort.MaxValue, out domain, out error))
            {
                return false;
            }

            binary.Create(rows, cols, MatType.CV_8UC1);
            var srcBase = (byte*)gray.DataPointer;
            var dstBase = (byte*)binary.DataPointer;
            var srcStep = (long)gray.Step();
            var dstStep = (long)binary.Step();
            var thresh = domain.NativeThreshold;

            for (var r = 0; r < rows; r++)
            {
                var srcRow = (ushort*)(srcBase + (r * srcStep));
                var dstRow = dstBase + (r * dstStep);
                for (var c = 0; c < cols; c++)
                {
                    dstRow[c] = srcRow[c] > thresh ? (byte)255 : (byte)0;
                }
            }

            return true;
        }

        if (matType == MatType.CV_32FC1)
        {
            depthKind = ContourPixelDepthKind.Float32;
            var srcBase = (byte*)gray.DataPointer;
            var srcStep = (long)gray.Step();
            var minVal = double.PositiveInfinity;
            var maxVal = double.NegativeInfinity;

            for (var r = 0; r < rows; r++)
            {
                var srcRow = (float*)(srcBase + (r * srcStep));
                for (var c = 0; c < cols; c++)
                {
                    var v = srcRow[c];
                    if (!float.IsFinite(v))
                    {
                        error = "IMAGE_NONFINITE_INPUT: Input image contains NaN or Infinity.";
                        return false;
                    }

                    if (v < minVal) minVal = v;
                    if (v > maxVal) maxVal = v;
                }
            }

            if (!ContourMeasurementCore.TryResolveThresholdDomain(depthKind, byteThreshold, minVal, maxVal, out domain, out error))
            {
                return false;
            }

            binary.Create(rows, cols, MatType.CV_8UC1);
            var dstBase = (byte*)binary.DataPointer;
            var dstStep = (long)binary.Step();
            var threshFloat = (float)domain.NativeThreshold;

            for (var r = 0; r < rows; r++)
            {
                var srcRow = (float*)(srcBase + (r * srcStep));
                var dstRow = dstBase + (r * dstStep);
                for (var c = 0; c < cols; c++)
                {
                    dstRow[c] = srcRow[c] > threshFloat ? (byte)255 : (byte)0;
                }
            }

            return true;
        }

        depthKind = default;
        error = $"IMAGE_DEPTH_UNSUPPORTED: Unsupported grayscale MatType '{matType}'.";
        return false;
    }

    private static unsafe void ExtractRoiBuffers(
        Mat gray,
        ContourPixelDepthKind depthKind,
        Mat contourMask,
        ContourRoiBounds roi,
        Span<double> roiIntensities,
        Span<byte> roiMask)
    {
        var grayBase = (byte*)gray.DataPointer;
        var maskBase = (byte*)contourMask.DataPointer;
        var grayStep = (long)gray.Step();
        var maskStep = (long)contourMask.Step();
        var k = 0;

        switch (depthKind)
        {
            case ContourPixelDepthKind.UInt8:
                for (var r = 0; r < roi.Height; r++)
                {
                    var gRow = grayBase + ((roi.Y + r) * grayStep) + roi.X;
                    var mRow = maskBase + (r * maskStep);
                    for (var c = 0; c < roi.Width; c++)
                    {
                        roiIntensities[k] = gRow[c];
                        roiMask[k] = mRow[c];
                        k++;
                    }
                }
                break;

            case ContourPixelDepthKind.UInt16:
                for (var r = 0; r < roi.Height; r++)
                {
                    var gRow = (ushort*)(grayBase + ((roi.Y + r) * grayStep)) + roi.X;
                    var mRow = maskBase + (r * maskStep);
                    for (var c = 0; c < roi.Width; c++)
                    {
                        roiIntensities[k] = gRow[c];
                        roiMask[k] = mRow[c];
                        k++;
                    }
                }
                break;

            default:
                for (var r = 0; r < roi.Height; r++)
                {
                    var gRow = (float*)(grayBase + ((roi.Y + r) * grayStep)) + roi.X;
                    var mRow = maskBase + (r * maskStep);
                    for (var c = 0; c < roi.Width; c++)
                    {
                        roiIntensities[k] = gRow[c];
                        roiMask[k] = mRow[c];
                        k++;
                    }
                }
                break;
        }
    }

    private readonly struct OpenCvContourPointList(Point[] points) : IReadOnlyList<ContourPoint2D>
    {
        public int Count => points.Length;

        public ContourPoint2D this[int index] => new(points[index].X, points[index].Y);

        public IEnumerator<ContourPoint2D> GetEnumerator()
        {
            for (var i = 0; i < points.Length; i++)
            {
                yield return new ContourPoint2D(points[i].X, points[i].Y);
            }
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
