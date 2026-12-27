// BlobLabelingOperator.cs
// Blob 分类标注算子

using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.ValueObjects;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "Blob分类标注",
    Description = "按面积、圆度、宽高比或位置对 Blob/连通区域分类，输出标签列表并可绘制标签。",
    CategoryId = OperatorCategoryId.FeatureExtraction,
    IconName = "blob-label",
    Keywords = new[] { "blob", "label", "classify connected component", "连通域标注" },
    Version = "1.1.0"
)]
[AlgorithmInfo(
    Name = "连通域特征区间分级与标签着色",
    CoreApi = "BlobLabelingCore(TryResolveParameters / TryParseThresholds / TryParseBlobInput / EvaluateBlobs) + DetectBlobsFromImage(ConvertSingleChannelToByte -> ApplyOtsu / Cv2.Compare -> Cv2.FindContours) + EnsureBgr8VisualizationCanvas",
    ImplementationStrategy = "显式连入上游 Blobs 端口时严格隔离 ThresholdMode 参数并校验字典有限性与几何正值（非法输入立即失败关闭）；未连接 Blobs 时将 8U/16U/32F（1/3/4 通道）图像转为单通道并校验有限性，Otsu 模式归一化至 8 位工作域分割、InputBinary 模式直接提取非零前景掩膜，采用零矩/零周长安全回退提取连通域特征后按 JSON 闭区间或内置规则分级，并在标准 CV_8UC3 画布上按确定性 FNV-1a 颜色绘制标注。",
    TimeComplexity = "连接上游 Blobs 时为 O(N*T)；图像自提取时为 O(W*H + N*T)（N 为目标数，T 为自定义阈值档数）",
    TypicalLatency = "连接上游 Blobs 时 < 1 ms；1080p 图像自提取模式约 2~6 ms",
    SpaceComplexity = "O(W*H + N)",
    SuitableUseCases = new[] { "对 BlobAnalysis 输出的缺陷或零件按面积大小、圆度高低、长宽形态或上下工位分区进行自动分级打标。", "需要直观生成不同等级颜色编码标注图与分类统计清单的质检分选环节。" },
    UnsuitableUseCases = new[] { "基于多维非线性特征组合的高维统计分类或复杂纹理缺陷分类（应改用机器学习或深度学习分类算子）。" },
    KnownLimitations = new[] { "Position 分类模式仅依据质心垂直坐标 CenterY（默认按图像高度三等分为 Top/Middle/Bottom），不区分水平 X 坐标。", "连接上游 Blobs 字典时不包含原始轮廓点集，绘制标注将使用轴对齐外接矩形框代替精确轮廓线。" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[OperatorImageContractProvider(typeof(BlobLabelingImageContractProvider))]
[OperatorGenerationDependency(typeof(BlobLabelingCore))]
[OperatorGenerationDependency(typeof(BlobLabelingImageContractProvider))]
[OperatorGenerationDependency(typeof(OperatorImageDepthHelper))]
[OperatorGenerationDependency(typeof(BlobSegmentation))]
[OperatorParameterRule(
    "ThresholdMode",
    SatisfiedByInputPorts = new[] { "Blobs" },
    ReasonCode = "BLOB_LABELING_THRESHOLD_MODE_BYPASSED_WHEN_BLOBS_CONNECTED")]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = true, Description = "用于绘制分类标注框/轮廓的底图（支持 CV_8U / CV_16U / CV_32F 的 1/3/4 通道输入）；当未连接 Blobs 端口时，亦作为自动提取外轮廓连通域的数据源。")]
[InputPort("Blobs", "Blob结果列表", PortDataType.BlobList, IsRequired = false, Description = "BlobAnalysis.Blobs 输出的 Blob 结果列表；不是 Contour 或 Region。")]
[OutputPort("Image", "标注图像", PortDataType.Image, Description = "开启标签绘制时叠加类别颜色轮廓/外接框与类别文本的 8 位 BGR 结果图像（关闭时为 8 位 BGR 底图副本）。")]
[OutputPort("Labels", "分类标签列表", PortDataType.Any, Description = "每个有效 Blob 的分类结果字典列表（List<Dictionary<string, object>>，含 Index、Label、Area、Circularity、AspectRatio、CenterX、CenterY）。")]
[OutputPort("Count", "分类数量", PortDataType.Integer, Description = "参与分类并输出标签的连通区域总数量（面积 > 0 的有效条目数）。")]
[OperatorParam("LabelBy", "Label By", "enum", DefaultValue = "Area", Options = new[] { "Area|面积", "Circularity|圆度", "AspectRatio|宽高比", "Position|垂直位置" }, Description = "用于匹配阈值区间或内置规则的主分类特征（Position 模式按质心垂直坐标 CenterY 分区）。")]
[OperatorParam("Thresholds", "Thresholds", "string", DefaultValue = "[]", Description = "自定义分类区间 JSON 数组（元素含 Name、Min、Max，闭区间匹配）；为空数组时回退内置默认分档（如 Small/Medium/Large）。")]
[OperatorParam("DrawLabels", "Draw Labels", "bool", DefaultValue = true, Description = "是否在输出图像上按类别确定性哈希颜色绘制目标轮廓（或外接矩形框）及类别名称文本。")]
[OperatorParam("ThresholdMode", "图像输入模式", "enum", DefaultValue = "Otsu", Options = new[] { "Otsu|原图自动分割", "InputBinary|前景掩码" }, Description = "仅在未连接 Blobs 时使用。原图按亮目标自动分割；掩码中非零像素为前景。")]
public class BlobLabelingOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.BlobLabeling;

    public BlobLabelingOperator(ILogger<BlobLabelingOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!TryGetInputImage(inputs, out var imageWrapper) || imageWrapper == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is required."));
        }

        var src = imageWrapper.GetMat();
        if (src.Empty())
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is invalid."));
        }

        var depth = src.Depth();
        if (depth != MatType.CV_8U && depth != MatType.CV_16U && depth != MatType.CV_32F)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(
                $"IMAGE_DEPTH_UNSUPPORTED: Unsupported image depth '{depth}'. Expected CV_8U, CV_16U, or CV_32F."));
        }

        var channels = src.Channels();
        if (channels is not (1 or 3 or 4))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(
                $"IMAGE_CHANNELS_UNSUPPORTED: Unsupported channel count '{channels}'. Expected 1, 3, or 4 channels."));
        }

        if (depth == MatType.CV_32F && !Cv2.CheckRange(src, quiet: true))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(
                "IMAGE_NONFINITE_INPUT: Input image contains non-finite values (NaN or Infinity)."));
        }

        var hasBlobsInput = BlobLabelingCore.TryGetBlobsInput(inputs, out var rawBlobsInput);
        if (!BlobLabelingCore.TryResolveParameters(@operator, hasBlobsInput, out var parameters, out var paramError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(paramError));
        }

        var contours = new List<Point[]>();
        List<BlobLabelCandidate> candidates;
        if (hasBlobsInput)
        {
            if (!BlobLabelingCore.TryParseBlobInput(
                    rawBlobsInput,
                    out candidates,
                    out var blobError,
                    item => TryParseOpenCvContourItem(item, contours)))
            {
                return Task.FromResult(OperatorExecutionOutput.Failure(blobError));
            }
        }
        else
        {
            candidates = DetectBlobsFromImage(
                src,
                parameters.ThresholdMode == BlobLabelingThresholdModeKind.InputBinary,
                contours);
        }

        Mat? result = null;
        try
        {
            result = OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas(src);
            var evaluated = BlobLabelingCore.EvaluateBlobs(
                candidates,
                parameters.LabelBy,
                src.Height,
                parameters.Thresholds);

            var labels = new List<Dictionary<string, object>>(evaluated.Count);
            for (var i = 0; i < evaluated.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var item = evaluated[i];
                labels.Add(BlobLabelingCore.ToLabelDictionary(item));

                if (parameters.DrawLabels)
                {
                    var color = new Scalar(item.Color.B, item.Color.G, item.Color.R);
                    var contour = item.Candidate.ContourIndex >= 0 && item.Candidate.ContourIndex < contours.Count
                        ? contours[item.Candidate.ContourIndex]
                        : null;
                    const int safeDrawLimit = 16_384;
                    if (contour is { Length: >= 3 } &&
                        contour.All(pt => pt.X >= -safeDrawLimit && pt.X <= safeDrawLimit &&
                                          pt.Y >= -safeDrawLimit && pt.Y <= safeDrawLimit))
                    {
                        Cv2.DrawContours(result, new[] { contour }, -1, color, 2);
                    }
                    else if (BlobLabelingCore.TryClipBoxForDrawing(
                                 item.Candidate.BoundingBox,
                                 result.Width,
                                 result.Height,
                                 out var safeBox))
                    {
                        Cv2.Rectangle(result, new Rect(safeBox.X, safeBox.Y, safeBox.Width, safeBox.Height), color, 2);
                    }

                    if (BlobLabelingCore.TryResolveLabelTextAnchor(
                            item.Candidate.BoundingBox,
                            result.Width,
                            result.Height,
                            out var textAnchor))
                    {
                        Cv2.PutText(
                            result,
                            item.Label,
                            new Point(textAnchor.X, textAnchor.Y),
                            HersheyFonts.HersheySimplex,
                            0.5,
                            color,
                            2);
                    }
                }
            }

            var output = new Dictionary<string, object>
            {
                { "Labels", labels },
                { "Count", labels.Count }
            };

            var imageOutput = CreateImageOutput(result, output);
            result = null;
            return Task.FromResult(OperatorExecutionOutput.Success(imageOutput));
        }
        finally
        {
            result?.Dispose();
        }
    }

    public override ValidationResult ValidateParameters(Operator @operator) =>
        BlobLabelingCore.ValidateParameters(@operator);

    private static List<BlobLabelCandidate> DetectBlobsFromImage(
        Mat src,
        bool inputBinary,
        List<Point[]> retainedContours)
    {
        using var gray = OperatorImageDepthHelper.EnsureSingleChannelGray(src);
        if ((gray.Depth() == MatType.CV_32F || gray.Depth() == MatType.CV_64F) &&
            !Cv2.CheckRange(gray, quiet: true))
        {
            throw new InvalidOperationException("Input image contains non-finite values.");
        }

        using var binary = new Mat();
        if (inputBinary)
        {
            Cv2.Compare(gray, new Scalar(0), binary, CmpType.NE);
            if (binary.Type() != MatType.CV_8UC1)
            {
                binary.ConvertTo(binary, MatType.CV_8UC1);
            }
        }
        else if (gray.Depth() == MatType.CV_8U)
        {
            BlobSegmentation.ApplyOtsu(gray, binary);
        }
        else
        {
            using var gray8 = OperatorImageDepthHelper.ConvertSingleChannelToByte(gray, out _, out _);
            BlobSegmentation.ApplyOtsu(gray8, binary);
        }

        Cv2.FindContours(
            binary,
            out var foundContours,
            out _,
            RetrievalModes.External,
            ContourApproximationModes.ApproxSimple);

        var candidates = new List<BlobLabelCandidate>(foundContours.Length);
        for (var i = 0; i < foundContours.Length; i++)
        {
            if (TryCreateCandidateFromContour(foundContours[i], retainedContours, out var candidate))
            {
                candidates.Add(candidate);
            }
        }

        return candidates;
    }

    private static (bool Handled, bool IsValid, BlobLabelCandidate? Candidate) TryParseOpenCvContourItem(
        object item,
        List<Point[]> retainedContours)
    {
        if (item is not Point[] contour)
        {
            return (false, false, null);
        }

        var isValid = TryCreateCandidateFromContour(contour, retainedContours, out var candidate);
        return (true, isValid, isValid ? candidate : null);
    }

    private static bool TryCreateCandidateFromContour(
        Point[]? contour,
        List<Point[]> retainedContours,
        out BlobLabelCandidate candidate)
    {
        if (contour is null || contour.Length == 0)
        {
            candidate = null!;
            return false;
        }

        var area = Cv2.ContourArea(contour);
        if (!double.IsFinite(area) || area <= 0.0)
        {
            candidate = null!;
            return false;
        }

        var perimeter = Cv2.ArcLength(contour, true);
        var rect = Cv2.BoundingRect(contour);
        var moments = Cv2.Moments(contour);

        Position[]? fallbackPoints = null;
        if (!double.IsFinite(moments.M00) || Math.Abs(moments.M00) <= 1e-9)
        {
            fallbackPoints = new Position[contour.Length];
            for (var i = 0; i < contour.Length; i++)
            {
                fallbackPoints[i] = new Position(contour[i].X, contour[i].Y);
            }
        }

        var contourIndex = retainedContours.Count;
        if (!BlobLabelingCore.TryCreateContourMeasurement(
                area,
                perimeter,
                new BlobBoundingBox(rect.X, rect.Y, rect.Width, rect.Height),
                moments.M00,
                moments.M10,
                moments.M01,
                fallbackPoints,
                contourIndex,
                out candidate))
        {
            return false;
        }

        retainedContours.Add(contour);
        return true;
    }
}
