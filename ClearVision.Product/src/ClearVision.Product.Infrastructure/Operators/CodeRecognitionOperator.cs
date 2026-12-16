// CodeRecognitionOperator.cs
// 跨平台条码/二维码识别（基于 ZXing.Net + ArrayPool 灰度缓冲）
// 作者：蘅芜君

using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using Microsoft.Extensions.Logging;
using OpenCvSharp;
using ZXing;
using ZXing.Common;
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
    CoreApi = "Cv2.CvtColor -> ArrayPool<byte>.Shared.Rent -> RGBLuminanceSource(Gray8) -> GlobalHistogramBinarizer -> GenericMultipleBarcodeReader.decodeMultiple",
    ImplementationStrategy = "将输入图像转换为单通道灰度，通过 ArrayPool 共享内存池零 LOH 分配租借亮度数组，经全局直方图二值化后启用 TRY_HARDER 与反色兼容（ALSO_INVERTED）策略调用 ZXing 多码读取器批量解码，并在结果图上勾勒定位框。",
    TimeComplexity = "O(W*H + M*D)（W*H 为直方图二值化开销，M 为候选码制数，D 为定位与纠错译码开销）",
    TypicalLatency = "限定单一码制 1080p 图像约 8~25 ms；All 全码制深度搜索模式约 20~80 ms",
    SpaceComplexity = "O(W*H)（亮度缓冲由 ArrayPool 池化复用）",
    SuitableUseCases = new[] { "工业标签、PCB 板、包装盒上的常规印刷 QR 码、Code128、Code39、EAN-13 及白底黑码/黑底白码批量读取。" },
    UnsuitableUseCases = new[] { "严重透视畸变、曲面打标、金属表面激光 DPM 点阵蚀刻或严重局部反光遮挡的疑难工业 DataMatrix 码（全局直方图二值化易失效）。" },
    KnownLimitations = new[] { "内部直接按宽度×高度字节数拷贝 Mat.Data，要求输入灰度图为 8 位连续内存布局（非 8U 位深或非连续 ROI 子矩阵需先归一化克隆）。", "顶层 Text 与 CodeType 端口仅输出首个条码信息，多码场景需读取附加字典中的 CodeResults 列表。" },
    Dependencies = new[] { "OpenCvSharp", "ZXing.Net" }
)]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = true, Description = "待解码的单通道灰度或 3/4 通道 8 位彩色条码/二维码图像（内部统一转为 8 位灰度缓冲解码）。")]
[OutputPort("Image", "结果图像", PortDataType.Image, Description = "在检测到的条码定位角点之间绘制绿色连线框后的 BGR 可视化图像。")]
[OutputPort("Text", "识别内容", PortDataType.String, Description = "首个成功解码条码的文本字符串（未识别到任何条码时为空字符串；多码完整结果见附加输出 CodeResults）。")]
[OutputPort("CodeCount", "识别数量", PortDataType.Integer, Description = "当前图像中成功解码且不超过最大结果数上限的条码总数量（未识别到时为 0）。")]
[OutputPort("CodeType", "条码类型", PortDataType.String, Description = "首个成功解码条码的实际码制格式名称（如 QR_CODE、CODE_128、DATA_MATRIX；未识别到时为空字符串）。")]
[OperatorParam("CodeType", "码制类型", "enum", DefaultValue = "All", Options = new[] { "All|全部支持码制", "QR|QR二维码", "Code128|Code128一维码", "DataMatrix|DataMatrix二维码", "EAN13|EAN-13商品条码", "Code39|Code39一维码" }, Description = "限定解码器检索的目标码制：指定单一码制可显著缩短耗时并降低误识率，All 模式扫描全部 12 种常见一维/二维码。")]
[OperatorParam("MaxResults", "最大结果数", "int", DefaultValue = 10, Min = 1, Max = 100, Description = "单帧图像最多返回与标注的条码结果数量上限（1~100 个，超出部分将被截断忽略）。")]
public class CodeRecognitionOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.CodeRecognition;

    public CodeRecognitionOperator(ILogger<CodeRecognitionOperator> logger) : base(logger) { }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        if (!TryGetInputImage(inputs, out var imageWrapper) || imageWrapper == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("未提供输入图像"));
        }

        // 获取参数
        var codeType = GetStringParam(@operator, "CodeType", "All");
        var maxResults = GetIntParam(@operator, "MaxResults", 10, 1, 100);

        var src = imageWrapper.GetMat();
        if (src.Empty())
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("无法解码输入图像"));
        }

        // 转换为灰度图以提高识别率
        using var gray = ConvertToGray(src, out var conversionError);
        if (conversionError != null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(conversionError));
        }

        // 创建结果图像副本用于绘制标记
        var resultImage = CreateResultImage(src);

        int width = gray.Width;
        int height = gray.Height;
        int size = width * height;

        var codeResults = new List<Dictionary<string, object>>();

        // 消除 LOH 分配：直接使用内存池租借解码用的亮度缓冲
        byte[] luminance = System.Buffers.ArrayPool<byte>.Shared.Rent(size);
        try
        {
            // 将单通道灰度数据安全拷贝到托管数组
            System.Runtime.InteropServices.Marshal.Copy(gray.Data, luminance, 0, size);

            // 直接构建 LuminanceSource
            var source = new RGBLuminanceSource(luminance, width, height, RGBLuminanceSource.BitmapFormat.Gray8);
            var binarizer = new ZXing.Common.GlobalHistogramBinarizer(source); // 或者 HybridBinarizer
            var binaryBitmap = new BinaryBitmap(binarizer);

            var hints = new Dictionary<DecodeHintType, object>
            {
                { DecodeHintType.TRY_HARDER, true },
                { DecodeHintType.ALSO_INVERTED, true },
                { DecodeHintType.POSSIBLE_FORMATS, GetBarcodeFormats(codeType) }
            };

            var reader = new ZXing.MultiFormatReader();
            var multiReader = new ZXing.Multi.GenericMultipleBarcodeReader(reader);

            // ZXing 的 Java 命名风格保留的小驼峰方法
            var results = multiReader.decodeMultiple(binaryBitmap, hints);

            if (results != null && results.Length > 0)
            {
                for (int i = 0; i < results.Length && i < maxResults; i++)
                {
                    var result = results[i];

                    // 绘制识别区域
                    var points = result.ResultPoints;
                    if (points != null && points.Length >= 2)
                    {
                        for (int j = 0; j < points.Length; j++)
                        {
                            var pt1 = new Point((int)points[j].X, (int)points[j].Y);
                            var pt2 = new Point((int)points[(j + 1) % points.Length].X, (int)points[(j + 1) % points.Length].Y);
                            Cv2.Line(resultImage, pt1, pt2, new Scalar(0, 255, 0), 2);
                        }
                    }

                    codeResults.Add(new Dictionary<string, object>
                    {
                        { "Index", i },
                        { "Text", result.Text },
                        { "Format", result.BarcodeFormat.ToString() },
                        { "Points", result.ResultPoints?.Select(p => new { X = p.X, Y = p.Y }).ToArray() ?? Array.Empty<object>() }
                    });
                }
            }
        }
        catch (ZXing.ReaderException)
        {
            // ZXing 在未找到条码时可能抛出，正常流程忽略
        }
        finally
        {
            // 如果租借到了足够的 buffer 空间，则在解析结束后返还
            System.Buffers.ArrayPool<byte>.Shared.Return(luminance);
        }

        var mainText = codeResults.FirstOrDefault()?.GetValueOrDefault("Text")?.ToString() ?? "";
        var mainFormat = codeResults.FirstOrDefault()?.GetValueOrDefault("Format")?.ToString() ?? "";

        var additionalData = new Dictionary<string, object>
        {
            { "Text", mainText },
            { "CodeType", mainFormat },
            { "CodeResults", codeResults },
            { "ResultCount", codeResults.Count },
            { "Codes", codeResults },
            { "CodeCount", codeResults.Count }
        };
        return Task.FromResult(OperatorExecutionOutput.Success(CreateImageOutput(resultImage, additionalData)));
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var maxResults = GetIntParam(@operator, "MaxResults", 10);
        if (maxResults < 1 || maxResults > 100)
        {
            return ValidationResult.Invalid("最大结果数必须在 1-100 之间");
        }
        return ValidationResult.Valid();
    }

    private static Mat ConvertToGray(Mat src, out string? error)
    {
        error = null;
        var gray = new Mat();
        switch (src.Channels())
        {
            case 1:
                src.CopyTo(gray);
                return gray;
            case 3:
                Cv2.CvtColor(src, gray, ColorConversionCodes.BGR2GRAY);
                return gray;
            case 4:
                Cv2.CvtColor(src, gray, ColorConversionCodes.BGRA2GRAY);
                return gray;
            default:
                gray.Dispose();
                error = $"Unsupported image channel count for barcode recognition: {src.Channels()}.";
                return new Mat();
        }
    }

    private static Mat CreateResultImage(Mat src)
    {
        if (src.Channels() == 1)
        {
            var bgr = new Mat();
            Cv2.CvtColor(src, bgr, ColorConversionCodes.GRAY2BGR);
            return bgr;
        }

        if (src.Channels() == 4)
        {
            var bgr = new Mat();
            Cv2.CvtColor(src, bgr, ColorConversionCodes.BGRA2BGR);
            return bgr;
        }

        return src.Clone();
    }

    private List<BarcodeFormat> GetBarcodeFormats(string codeType)
    {
        return codeType.Trim().ToLowerInvariant() switch
        {
            "qr" => new List<BarcodeFormat> { BarcodeFormat.QR_CODE },
            "code128" => new List<BarcodeFormat> { BarcodeFormat.CODE_128 },
            "datamatrix" => new List<BarcodeFormat> { BarcodeFormat.DATA_MATRIX },
            "ean13" => new List<BarcodeFormat> { BarcodeFormat.EAN_13 },
            "code39" => new List<BarcodeFormat> { BarcodeFormat.CODE_39 },
            _ => new List<BarcodeFormat>
            {
                BarcodeFormat.QR_CODE,
                BarcodeFormat.CODE_128,
                BarcodeFormat.DATA_MATRIX,
                BarcodeFormat.EAN_13,
                BarcodeFormat.CODE_39,
                BarcodeFormat.EAN_8,
                BarcodeFormat.UPC_A,
                BarcodeFormat.UPC_E,
                BarcodeFormat.CODABAR,
                BarcodeFormat.ITF,
                BarcodeFormat.AZTEC,
                BarcodeFormat.PDF_417
            }
        };
    }
}
