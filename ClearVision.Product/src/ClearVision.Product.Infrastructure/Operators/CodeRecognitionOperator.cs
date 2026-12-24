// CodeRecognitionOperator.cs
// 跨平台条码/二维码识别（基于纯托管 CodeRecognitionCore + ZXing.Net + ArrayPool 灰度缓冲）
// 作者：蘅芜君

using System.Buffers;
using System.Globalization;
using System.Runtime.InteropServices;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// 条码识别算子 - 一维码/二维码识别 (CodeRecognition = 9)
/// </summary>
[OperatorMeta(
    DisplayName = "条码识别",
    Description = "一维码/二维码识别，支持 QR、Code128、DataMatrix 等多种码制",
    CategoryId = OperatorCategoryId.FeatureExtraction,
    IconName = "barcode",
    Keywords = new[] { "条码", "二维码", "扫码", "识别", "QR", "读取", "Barcode", "Decode", "Read code" }
)]
[AlgorithmInfo(
    Name = "基于 ZXing 多码制灰度缓冲池条码识别",
    CoreApi = "OperatorImageDepthHelper -> ArrayPool<byte>.Shared.Rent -> CodeRecognitionCore.DecodeGray8Buffer (GlobalHistogramBinarizer / HybridBinarizer fallback) -> CodeRecognitionCore.TryClipPolygonSegments",
    ImplementationStrategy = "通过纯托管 CodeRecognitionCore 严格校验 CodeType 与 MaxResults 参数、图像尺寸预算及 28 变体输入契约；将 8U/16U/32F/64F 单/三/四通道输入统一转换为 8 位灰度（非连续 ROI 逐行安全拷贝），优先以 GlobalHistogramBinarizer 解码并自动回退 HybridBinarizer，启用 TRY_HARDER 与反色兼容（ALSO_INVERTED），在 8 位 BGR 可视化画布上按 Liang-Barsky 裁剪后的安全线段绘制绿色定位框。",
    TimeComplexity = "O(W*H + M*D)（W*H 为灰度转换与二值化开销，M 为候选码制数，D 为定位与纠错译码开销）",
    TypicalLatency = "限定单一码制 1080p 图像约 8~25 ms；All 全码制深度搜索模式约 20~80 ms",
    SpaceComplexity = "O(W*H)（亮度缓冲由 ArrayPool 池化复用）",
    SuitableUseCases = new[] { "工业标签、PCB 板、包装盒上的常规印刷 QR 码、Code128、Code39、EAN-13 及白底黑码/黑底白码批量读取。" },
    UnsuitableUseCases = new[] { "严重透视畸变、曲面打标、金属表面激光 DPM 点阵蚀刻或严重局部反光遮挡的疑难工业 DataMatrix 码。" },
    KnownLimitations = new[] { "输入图像受单边 32768 像素与总像素 100000000 预算门禁保护；不支持双通道（C2）及有符号整数位深（CV_8S/CV_16S/CV_32S）。", "顶层 Text 与 CodeType 端口仅输出首个条码信息，多码场景需读取附加字典中的 CodeResults 列表。" },
    Dependencies = new[] { "OpenCvSharp", "ZXing.Net" }
)]
[OperatorImageContractProvider(typeof(CodeRecognitionImageContractProvider))]
[OperatorGenerationDependency(typeof(CodeRecognitionCore))]
[OperatorGenerationDependency(typeof(CodeRecognitionImageContractProvider))]
[OperatorGenerationDependency(typeof(ImageContractVariantFactory))]
[OperatorGenerationDependency(typeof(ImageInputRuntimeContractEvaluator))]
[OperatorGenerationDependency(typeof(OperatorImageDepthHelper))]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = true, Description = "待解码的单通道灰度或 3/4 通道条码/二维码图像（支持 CV_8U/CV_16U/CV_32F/CV_64F，内部统一转换为 8 位灰度缓冲解码）。")]
[OutputPort("Image", "结果图像", PortDataType.Image, Description = "在检测到的条码定位角点之间绘制绿色连线框后的 8 位 BGR 可视化图像。")]
[OutputPort("Text", "识别内容", PortDataType.String, Description = "首个成功解码条码的文本字符串（未识别到任何条码时为空字符串；多码完整结果见附加输出 CodeResults）。")]
[OutputPort("CodeCount", "识别数量", PortDataType.Integer, Description = "当前图像中成功解码且不超过最大结果数上限的条码总数量（未识别到时为 0）。")]
[OutputPort("CodeType", "条码类型", PortDataType.String, Description = "首个成功解码条码的实际码制格式名称（如 QR_CODE、CODE_128、DATA_MATRIX；未识别到时为空字符串）。")]
[OperatorParam("CodeType", "码制类型", "enum", DefaultValue = "All", Options = new[] { "All|全部支持码制", "QR|QR二维码", "Code128|Code128一维码", "DataMatrix|DataMatrix二维码", "EAN13|EAN-13商品条码", "Code39|Code39一维码" }, Description = "限定解码器检索的目标码制：指定单一码制可显著缩短耗时并降低误识率，All 模式扫描全部 12 种常见一维/二维码。")]
[OperatorParam("MaxResults", "最大结果数", "int", DefaultValue = 10, Min = 1, Max = 100, Description = "单帧图像最多返回与标注的条码结果数量上限（1~100 个，超出部分将被截断忽略）。")]
[OperatorParam("TimeoutMs", "解码超时(ms)", "int", DefaultValue = 0, Min = 0, Max = 60000, IsRequired = false, Description = "单帧条码解码超时上限（毫秒，0 表示不限超时，范围 0~60000）。")]
public class CodeRecognitionOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.CodeRecognition;

    public CodeRecognitionOperator(ILogger<CodeRecognitionOperator> logger) : base(logger) { }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!CodeRecognitionCore.TryNormalizeInputImagePort(inputs, out var portError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(portError));
        }

        if (!ImageInputRuntimeContractEvaluator.TryValidate(
                GetType(),
                OperatorType,
                @operator,
                inputs,
                out var contractError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(contractError));
        }

        if (!TryGetInputImage(inputs, CodeRecognitionCore.ImageInputPort, out var imageWrapper) || imageWrapper == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("未提供输入图像"));
        }

        if (!CodeRecognitionCore.TryResolveParameters(@operator, out var parameters, out var validationError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(validationError));
        }

        var src = imageWrapper.GetMat();
        if (src.Empty())
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("无法解码输入图像"));
        }

        if (!CodeRecognitionCore.TryValidateImageDimensions(src.Cols, src.Rows, out var pixelCount, out var dimError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(dimError));
        }

        var depth = src.Depth();
        if ((depth == MatType.CV_32F || depth == MatType.CV_64F) && !Cv2.CheckRange(src, quiet: true))
        {
            var depthName = ImageInputRuntimeContractEvaluator.ToDepthName(depth);
            return Task.FromResult(OperatorExecutionOutput.Failure(
                $"IMAGE_NONFINITE_INPUT: Input {depthName} image contains NaN or Infinity values."));
        }

        byte[]? luminance = null;
        Mat? resultImage = null;
        Mat? convertedGray8 = null;

        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            using var singleGray = EnsureDepthSafeSingleChannelGray(src);
            var width = singleGray.Cols;
            var height = singleGray.Rows;
            luminance = ArrayPool<byte>.Shared.Rent(pixelCount);

            var singleDepth = singleGray.Depth();
            var usedSafeFloatQuantizer = false;
            if (singleDepth == MatType.CV_32F || singleDepth == MatType.CV_64F)
            {
                Cv2.MinMaxLoc(singleGray, out double minVal, out double maxVal);
                var range = maxVal - minVal;
                var scale = range > 0.0 ? 255.0 / range : 0.0;
                if (maxVal > minVal && (!double.IsFinite(range) || !double.IsNormal(scale) || !double.IsFinite(-minVal * scale)))
                {
                    var doubleBuf = ArrayPool<double>.Shared.Rent(pixelCount);
                    try
                    {
                        if (singleDepth == MatType.CV_64F)
                        {
                            var idx64 = singleGray.GetGenericIndexer<double>();
                            for (var r = 0; r < height; r++)
                            {
                                if ((r & 0x3F) == 0)
                                {
                                    cancellationToken.ThrowIfCancellationRequested();
                                }

                                var rowOff = r * width;
                                for (var c = 0; c < width; c++)
                                {
                                    doubleBuf[rowOff + c] = idx64[r, c];
                                }
                            }
                        }
                        else
                        {
                            var idx32 = singleGray.GetGenericIndexer<float>();
                            for (var r = 0; r < height; r++)
                            {
                                if ((r & 0x3F) == 0)
                                {
                                    cancellationToken.ThrowIfCancellationRequested();
                                }

                                var rowOff = r * width;
                                for (var c = 0; c < width; c++)
                                {
                                    doubleBuf[rowOff + c] = idx32[r, c];
                                }
                            }
                        }

                        CodeRecognitionCore.QuantizeFiniteValuesToGray8(
                            doubleBuf.AsSpan(0, pixelCount),
                            luminance.AsSpan(0, pixelCount),
                            minVal,
                            maxVal);
                        usedSafeFloatQuantizer = true;
                    }
                    finally
                    {
                        ArrayPool<double>.Shared.Return(doubleBuf);
                    }
                }
            }

            if (!usedSafeFloatQuantizer)
            {
                Mat gray8;
                if (singleDepth == MatType.CV_8U)
                {
                    gray8 = singleGray;
                }
                else
                {
                    convertedGray8 = OperatorImageDepthHelper.ConvertSingleChannelToByte(singleGray, out _, out _);
                    gray8 = convertedGray8;
                }

                if (gray8.IsContinuous())
                {
                    Marshal.Copy(gray8.Data, luminance, 0, pixelCount);
                }
                else
                {
                    for (var row = 0; row < height; row++)
                    {
                        Marshal.Copy(gray8.Ptr(row), luminance, row * width, width);
                    }
                }
            }

            cancellationToken.ThrowIfCancellationRequested();

            var decodeResult = CodeRecognitionCore.DecodeGray8BufferWithDiagnostics(
                luminance,
                width,
                height,
                parameters,
                cancellationToken,
                parameters.TimeoutMs);
            var decodedItems = decodeResult.Items;

            resultImage = EnsureDepthSafeBgr8Canvas(src);
            var codeResults = new List<Dictionary<string, object>>(decodedItems.Count);

            for (var i = 0; i < decodedItems.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var item = decodedItems[i];
                if (CodeRecognitionCore.TryClipPolygonSegments(
                        item.Points,
                        resultImage.Cols,
                        resultImage.Rows,
                        out var segments))
                {
                    var highlightColor = new Scalar(0, 255, 0);
                    for (var s = 0; s < segments.Count; s++)
                    {
                        var seg = segments[s];
                        DrawFixedPointSafeLine(resultImage, seg.X1, seg.Y1, seg.X2, seg.Y2, highlightColor, thickness: 2, depth: 0);
                    }
                }

                codeResults.Add(new Dictionary<string, object>
                {
                    { "Index", i },
                    { "Text", item.Text },
                    { "Format", item.Format },
                    { "Points", item.Points.Select(p => new { X = p.X, Y = p.Y }).ToArray() }
                });
            }

            var mainText = codeResults.Count > 0 ? codeResults[0]["Text"]?.ToString() ?? "" : "";
            var mainFormat = codeResults.Count > 0 ? codeResults[0]["Format"]?.ToString() ?? "" : "";

            var additionalData = new Dictionary<string, object>
            {
                { "Text", mainText },
                { "CodeType", mainFormat },
                { "CodeResults", codeResults },
                { "ResultCount", codeResults.Count },
                { "Codes", codeResults },
                { "CodeCount", codeResults.Count },
                { "TimedOut", decodeResult.TimedOut },
                { "DecodeElapsedMs", decodeResult.ElapsedMs }
            };
            if (decodeResult.TimedOut)
            {
                additionalData["TimeoutMs"] = parameters.TimeoutMs;
                additionalData["DiagnosticMessage"] = string.Create(
                    CultureInfo.InvariantCulture,
                    $"Code recognition timed out after {decodeResult.ElapsedMs}ms (limit: {parameters.TimeoutMs}ms).");
            }

            cancellationToken.ThrowIfCancellationRequested();

            var output = CreateImageOutput(resultImage, additionalData);
            resultImage = null;
            return Task.FromResult(OperatorExecutionOutput.Success(output));
        }
        finally
        {
            if (luminance is not null)
            {
                ArrayPool<byte>.Shared.Return(luminance);
            }

            convertedGray8?.Dispose();
            resultImage?.Dispose();
        }
    }

    private static void DrawFixedPointSafeLine(
        Mat canvas,
        int x1,
        int y1,
        int x2,
        int y2,
        Scalar color,
        int thickness,
        int depth)
    {
        if (canvas.Empty())
        {
            return;
        }

        var maxCol = canvas.Cols - 1;
        var maxRow = canvas.Rows - 1;
        x1 = Math.Clamp(x1, 0, maxCol);
        y1 = Math.Clamp(y1, 0, maxRow);
        x2 = Math.Clamp(x2, 0, maxCol);
        y2 = Math.Clamp(y2, 0, maxRow);

        const int maxLocalSpan = 8_192;
        if (depth < 8 && (Math.Abs(x2 - x1) > maxLocalSpan || Math.Abs(y2 - y1) > maxLocalSpan))
        {
            var midX = (x1 + x2) / 2;
            var midY = (y1 + y2) / 2;
            DrawFixedPointSafeLine(canvas, x1, y1, midX, midY, color, thickness, depth + 1);
            DrawFixedPointSafeLine(canvas, midX, midY, x2, y2, color, thickness, depth + 1);
            return;
        }

        var pad = Math.Max(2, thickness + 2);
        var roiX = Math.Max(0, Math.Min(x1, x2) - pad);
        var roiY = Math.Max(0, Math.Min(y1, y2) - pad);
        var roiRight = Math.Min(canvas.Cols, Math.Max(x1, x2) + pad + 1);
        var roiBottom = Math.Min(canvas.Rows, Math.Max(y1, y2) + pad + 1);
        if (roiRight <= roiX || roiBottom <= roiY)
        {
            return;
        }

        using var sub = canvas.SubMat(roiY, roiBottom, roiX, roiRight);
        Cv2.Line(sub, new Point(x1 - roiX, y1 - roiY), new Point(x2 - roiX, y2 - roiY), color, thickness);
    }

    public override ValidationResult ValidateParameters(Operator @operator) =>
        CodeRecognitionCore.TryResolveParameters(@operator, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);

    private static Mat EnsureDepthSafeSingleChannelGray(Mat src)
    {
        var depth = src.Depth();
        var channels = src.Channels();
        if (channels == 1 || (depth != MatType.CV_16S && depth != MatType.CV_64F))
        {
            return OperatorImageDepthHelper.EnsureSingleChannelGray(src);
        }

        var targetType = depth == MatType.CV_64F ? MatType.CV_64FC1 : MatType.CV_32FC1;
        Mat[]? ch = null;
        try
        {
            Cv2.Split(src, out ch);
            using var b = new Mat();
            using var g = new Mat();
            using var r = new Mat();
            ch[0].ConvertTo(b, targetType, 0.114);
            ch[1].ConvertTo(g, targetType, 0.587);
            ch[2].ConvertTo(r, targetType, 0.299);
            var luma = new Mat();
            Cv2.Add(b, g, luma);
            Cv2.Add(luma, r, luma);
            return luma;
        }
        finally
        {
            if (ch is not null)
            {
                for (var i = 0; i < ch.Length; i++)
                {
                    ch[i]?.Dispose();
                }
            }
        }
    }

    private static Mat EnsureDepthSafeBgr8Canvas(Mat src)
    {
        if (src.Depth() == MatType.CV_8U)
        {
            return OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas(src);
        }

        using var luma = EnsureDepthSafeSingleChannelGray(src);
        Cv2.MinMaxLoc(luma, out double minVal, out double maxVal);
        using var gray8 = new Mat();
        if (!double.IsFinite(minVal) || !double.IsFinite(maxVal) || maxVal <= minVal)
        {
            luma.ConvertTo(gray8, MatType.CV_8UC1, 0.0, 0.0);
        }
        else
        {
            var range = maxVal - minVal;
            var scale = 255.0 / range;
            if (double.IsFinite(range) && double.IsNormal(scale) && double.IsFinite(-minVal * scale))
            {
                luma.ConvertTo(gray8, MatType.CV_8UC1, scale, -minVal * scale);
            }
            else
            {
                using var half = new Mat();
                luma.ConvertTo(half, MatType.CV_64FC1, 0.5);
                var halfMin = minVal * 0.5;
                var halfRange = (maxVal * 0.5) - halfMin;
                var halfScale = halfRange > 0.0 ? 255.0 / halfRange : 0.0;
                if (double.IsNormal(halfScale) && double.IsFinite(-halfMin * halfScale))
                {
                    half.ConvertTo(gray8, MatType.CV_8UC1, halfScale, -halfMin * halfScale);
                }
                else
                {
                    Cv2.Compare(luma, new Scalar(minVal), gray8, CmpType.GT);
                }
            }
        }

        return OperatorImageDepthHelper.EnsureBgrColor(gray8);
    }
}
