// OcrRecognitionOperator.cs
// OCR识别算子实现

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Services;
using Microsoft.Extensions.Logging;
using OpenCvSharp;
namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// OCR识别算子 - 文字识别
/// </summary>
[OperatorMeta(
    DisplayName = "OCR 识别",
    Description = "识别图像中的文本内容",
    CategoryId = OperatorCategoryId.AiInference,
    IconName = "text-recognition",
    Version = "1.1.0"
)]
[AlgorithmInfo(
    Name = "基于 PaddleOCR 引擎的光学字符检测与文本识别",
    CoreApi = "PrepareEncodeReady8Bit -> Cv2.ImEncode('.jpg') -> OcrEngineProvider.DetectText (PaddleOCRSharp)",
    ImplementationStrategy = "校验输入端口、图像契约与尺寸边界后，对 CV_8UC1/CV_8UC3 零拷贝直通编码；对 4 通道输入通过 Cv2.Split+Cv2.Merge 丢弃 Alpha 通道；对 CV_16U/CV_16S/CV_32F/CV_64F 执行防溢出 8 位量化（含极端 CV_64F 半幅防上溢保护），随后编码为内存 JPEG 字节流并委托全局单例 OcrEngineProvider 提取并规范化文本内容。",
    TimeComplexity = "O(W*H + L * C)（图像预处理/编码与文本区域检测 O(W*H)，L 为检出文本行数，C 为行字符序列解码长度）",
    TypicalLatency = "约 30~180 ms（取决于图像分辨率、画面中文本行数及 CPU 线程配置）",
    SpaceComplexity = "O(W*H)（JPEG 内存编码缓冲区、必要时的临时 8 位转换缓冲与 OCR 引擎特征图开销）",
    SuitableUseCases = new[] { "工业铭牌、包装喷码、电子元器件丝印、物流标签等印刷体中英文及数字字符串的自动读取。", "无需训练自定义模型即可快速提取画面全局文本内容的通用 OCR 场景。" },
    UnsuitableUseCases = new[] { "严重环形弯曲排布且未做极坐标展开的字符（需先经 PolarUnwrap 展开后再识别）。", "极低对比度点阵激光刻印或存在严重金属镜面反光截断笔画但未做形态学/滤波增强的原始图像。" },
    KnownLimitations = new[] { "输入图像在送入引擎前会经过内存 JPEG 编码转换，极微小字号（单字高 < 12px）建议先裁剪放大后再识别。", "输出端口仅返回合并后的全文字符串 Text，不单独输出每个文本框的多边形顶点坐标。" },
    Dependencies = new[] { "OpenCvSharp", "PaddleOCRSharp" }
)]
[OperatorImageContractProvider(typeof(OcrRecognitionImageContractProvider))]
[OperatorGenerationDependency(typeof(OcrRecognitionCore))]
[OperatorGenerationDependency(typeof(OcrRecognitionImageContractProvider))]
[OperatorGenerationDependency(typeof(OcrEngineProvider))]
[OperatorGenerationDependency(typeof(ImageContractVariantFactory))]
[OperatorGenerationDependency(typeof(ImageInputRuntimeContractEvaluator))]
[InputPort("Image", "图像", PortDataType.Image, IsRequired = true, Description = "待识别文字的输入图像（支持 1/3/4 通道及 CV_8U/CV_16U/CV_16S/CV_32F/CV_64F 位深，建议字符高度不低于 16 像素；非 8 位或 4 通道输入将在 JPEG 编码前自动安全转换）。")]
[OutputPort("Text", "识别文本", PortDataType.String, Description = "OCR 引擎识别并合并规范化后的文本字符串；画面中未检出任何文字时输出空字符串。")]
[OutputPort("IsSuccess", "成功", PortDataType.Boolean, Description = "OCR 推理流程是否无异常执行完成（正常执行完成时输出 true）。")]
public class OcrRecognitionOperator : OperatorBase
{
    private readonly OcrEngineProvider _ocrEngineProvider;

    public override OperatorType OperatorType => OperatorType.OcrRecognition;

    public OcrRecognitionOperator(
        ILogger<OcrRecognitionOperator> logger,
        OcrEngineProvider ocrEngineProvider) : base(logger)
    {
        _ocrEngineProvider = ocrEngineProvider;
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!OcrRecognitionCore.TryNormalizeInputPorts(inputs, out var portError))
            return Task.FromResult(OperatorExecutionOutput.Failure(portError));

        if (!TryGetInputImage(inputs, OcrRecognitionCore.ImagePortName, out var imageWrapper) || imageWrapper == null)
            return Task.FromResult(OperatorExecutionOutput.Failure("输入图像为空"));

        if (!ImageInputRuntimeContractEvaluator.TryValidate(GetType(), OperatorType, @operator, inputs, out var contractError))
            return Task.FromResult(OperatorExecutionOutput.Failure(contractError));

        var src = imageWrapper.MatReadOnly;
        if (src.Empty())
            return Task.FromResult(OperatorExecutionOutput.Failure("输入图像为空"));

        if (!OcrRecognitionCore.TryValidateDimensions(src.Width, src.Height, out var dimError))
            return Task.FromResult(OperatorExecutionOutput.Failure(dimError));

        Mat? ownedEncodeMat = null;
        try
        {
            Mat encodeReadyMat;
            if (src.Depth() == MatType.CV_8U && (src.Channels() == 1 || src.Channels() == 3))
            {
                // CV_8UC1 / CV_8UC3 零拷贝直通编码，保持既有性能与输出
                encodeReadyMat = src;
            }
            else
            {
                ownedEncodeMat = PrepareEncodeReadyMat(src);
                encodeReadyMat = ownedEncodeMat;
            }

            if (!Cv2.ImEncode(".jpg", encodeReadyMat, out byte[] imageBytes) || imageBytes.Length == 0)
            {
                return Task.FromResult(OperatorExecutionOutput.Failure("OCR 识别失败: JPEG 编码返回空字节流。"));
            }

            cancellationToken.ThrowIfCancellationRequested();

            // 调用全局单例引擎进行文本识别
            var rawText = _ocrEngineProvider.DetectTextRaw(imageBytes);

            cancellationToken.ThrowIfCancellationRequested();

            string resultText = OcrRecognitionCore.NormalizeRecognizedText(rawText);

            var output = new Dictionary<string, object>
            {
                { "Text", resultText },
                { "IsSuccess", true }
            };

            return Task.FromResult(OperatorExecutionOutput.Success(output));
        }
        catch (PlatformNotSupportedException ex)
        {
            Logger.LogWarning(ex, "OCR 平台不受支持");
            return Task.FromResult(OperatorExecutionOutput.Failure($"OCR_PLATFORM_UNSUPPORTED: {ex.Message}"));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Logger.LogError(ex, "OCR 识别失败");
            return Task.FromResult(OperatorExecutionOutput.Failure($"OCR 识别失败: {ex.Message}"));
        }
        finally
        {
            ownedEncodeMat?.Dispose();
        }
    }

    public override ValidationResult ValidateParameters(Operator @operator) =>
        OcrRecognitionCore.ValidateParameters(@operator);

    /// <summary>
    /// 将 4 通道或高位深/浮点输入安全转换为可被 Cv2.ImEncode(".jpg") 编码的 CV_8UC1 / CV_8UC3 矩阵。
    /// 调用方负责释放返回的 Mat。
    /// </summary>
    internal static Mat PrepareEncodeReadyMat(Mat src)
    {
        var depth = src.Depth();
        var srcChannels = src.Channels();
        if (srcChannels is not (1 or 3 or 4))
        {
            throw new InvalidOperationException($"不支持的图像通道数: {srcChannels}（仅支持 1、3 或 4 通道）。");
        }

        if (depth != MatType.CV_8U &&
            depth != MatType.CV_16U &&
            depth != MatType.CV_16S &&
            depth != MatType.CV_32F &&
            depth != MatType.CV_64F)
        {
            throw new InvalidOperationException($"不支持的图像位深: {depth}（仅支持 CV_8U/16U/16S/32F/64F）。");
        }

        Mat? droppedAlpha = null;
        try
        {
            Mat working;
            int targetChannels;

            if (srcChannels == 4)
            {
                // 统一使用 Cv2.Split + Cv2.Merge 丢弃 Alpha 通道，避免 Cv2.CvtColor 在 16S/64F 上的原生异常
                droppedAlpha = DropAlphaChannel(src);
                working = droppedAlpha;
                targetChannels = 3;
            }
            else
            {
                working = src;
                targetChannels = srcChannels;
            }

            if (depth == MatType.CV_8U)
            {
                if (droppedAlpha is not null)
                {
                    // 若原图为 CV_8UC4，直接转移 droppedAlpha 所有权给调用方
                    var result8u = droppedAlpha;
                    droppedAlpha = null;
                    return result8u;
                }

                return src.Clone();
            }

            ComputeGlobalMinMax(working, out var globalMin, out var globalMax);
            var isFloatingPoint = depth == MatType.CV_32F || depth == MatType.CV_64F;

            if (!OcrRecognitionCore.TryComputeQuantizationTransform(
                    globalMin,
                    globalMax,
                    isFloatingPoint,
                    out var transform,
                    out var quantError))
            {
                throw new InvalidOperationException(quantError);
            }

            var targetType = targetChannels == 1 ? MatType.CV_8UC1 : MatType.CV_8UC3;
            var quantized = new Mat();
            try
            {
                if (transform.IsConstant)
                {
                    working.ConvertTo(quantized, targetType, 0.0, 0.0);
                    return quantized;
                }

                if (transform.UseHalfRangeGuard)
                {
                    using var halfScaled = new Mat();
                    var halfType = MatType.MakeType(MatType.CV_64F, targetChannels);
                    working.ConvertTo(halfScaled, halfType, 0.5, 0.0);
                    halfScaled.ConvertTo(quantized, targetType, transform.Scale, transform.Shift);
                    return quantized;
                }

                working.ConvertTo(quantized, targetType, transform.Scale, transform.Shift);
                return quantized;
            }
            catch
            {
                quantized.Dispose();
                throw;
            }
        }
        finally
        {
            droppedAlpha?.Dispose();
        }
    }

    private static Mat DropAlphaChannel(Mat bgra)
    {
        Cv2.Split(bgra, out var channels);
        try
        {
            var bgr = new Mat();
            Cv2.Merge([channels[0], channels[1], channels[2]], bgr);
            return bgr;
        }
        finally
        {
            foreach (var ch in channels)
            {
                ch.Dispose();
            }
        }
    }

    private static void ComputeGlobalMinMax(Mat mat, out double globalMin, out double globalMax)
    {
        if (mat.Channels() == 1)
        {
            Cv2.MinMaxLoc(mat, out globalMin, out globalMax);
            return;
        }

        Cv2.Split(mat, out var channels);
        try
        {
            globalMin = double.PositiveInfinity;
            globalMax = double.NegativeInfinity;

            foreach (var ch in channels)
            {
                Cv2.MinMaxLoc(ch, out double chMin, out double chMax);
                if (!double.IsFinite(chMin) || !double.IsFinite(chMax))
                {
                    globalMin = double.NaN;
                    globalMax = double.NaN;
                    return;
                }

                if (chMin < globalMin)
                    globalMin = chMin;
                if (chMax > globalMax)
                    globalMax = chMax;
            }
        }
        finally
        {
            foreach (var ch in channels)
            {
                ch.Dispose();
            }
        }
    }
}
