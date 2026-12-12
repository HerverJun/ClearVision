// OcrRecognitionOperator.cs
// OCR识别算子实现
// 作者：蘅芜君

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
    IconName = "text-recognition"
)]
[AlgorithmInfo(
    Name = "基于 PaddleOCR 引擎的光学字符检测与文本识别",
    CoreApi = "Cv2.ImEncode('.jpg') -> OcrEngineProvider.DetectText (PaddleOCRSharp)",
    ImplementationStrategy = "将输入图像只读矩阵编码为内存 JPEG 字节流，委托全局单例 OcrEngineProvider（底层封装 PaddleOCR 文本区域检测、方向分类与字符序列识别管线）提取图像中的文本内容并拼接输出识别字符串。",
    TimeComplexity = "O(W*H + L * C)（图像编码与文本区域检测 O(W*H)，L 为检出文本行数，C 为行字符序列解码长度）",
    TypicalLatency = "约 30~180 ms（取决于图像分辨率、画面中文本行数及 CPU 线程配置）",
    SpaceComplexity = "O(W*H)（JPEG 内存编码缓冲区与 OCR 引擎特征图开销）",
    SuitableUseCases = new[] { "工业铭牌、包装喷码、电子元器件丝印、物流标签等印刷体中英文及数字字符串的自动读取。", "无需训练自定义模型即可快速提取画面全局文本内容的通用 OCR 场景。" },
    UnsuitableUseCases = new[] { "严重环形弯曲排布且未做极坐标展开的字符（需先经 PolarUnwrap 展开后再识别）。", "极低对比度点阵激光刻印或存在严重金属镜面反光截断笔画但未做形态学/滤波增强的原始图像。" },
    KnownLimitations = new[] { "输入图像在送入引擎前会经过内存 JPEG 编码转换，极微小字号（单字高 < 12px）建议先裁剪放大后再识别。", "输出端口仅返回合并后的全文字符串 Text，不单独输出每个文本框的多边形顶点坐标。" },
    Dependencies = new[] { "OpenCvSharp", "PaddleOCRSharp" }
)]
[InputPort("Image", "图像", PortDataType.Image, IsRequired = true, Description = "待识别文字的输入图像（支持单通道灰度或三通道彩色图像，建议字符高度不低于 16 像素）。")]
[OutputPort("Text", "识别文本", PortDataType.String, Description = "OCR 引擎识别并合并出的文本字符串；画面中未检出任何文字时输出空字符串。")]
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
        if (!TryGetInputImage(inputs, out var imageWrapper) || imageWrapper == null)
            return Task.FromResult(OperatorExecutionOutput.Failure("输入图像为空"));

        try
        {
            // 将 Mat 编码为字节数组供 PaddleOCRSharp 使用
            Cv2.ImEncode(".jpg", imageWrapper.MatReadOnly, out byte[] imageBytes);

            // 调用全局单例引擎进行文本识别
            var ocrResult = _ocrEngineProvider.DetectText(imageBytes);

            string resultText = ocrResult?.Text ?? string.Empty;

            var output = new Dictionary<string, object>
            {
                { "Text", resultText },
                { "IsSuccess", true }
            };

            return Task.FromResult(OperatorExecutionOutput.Success(output));
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "OCR 识别失败");
            return Task.FromResult(OperatorExecutionOutput.Failure($"OCR 识别失败: {ex.Message}"));
        }
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var modelPathParam = @operator.Parameters?.FirstOrDefault(p => p.Name == "ModelPath");
        var modelPath = modelPathParam?.Value?.ToString() ?? string.Empty;

        if (!string.IsNullOrWhiteSpace(modelPath) && !System.IO.Directory.Exists(modelPath) && !System.IO.File.Exists(modelPath))
        {
            return ValidationResult.Invalid($"指定的 OCR 模型路径不存在: {modelPath}");
        }

        return ValidationResult.Valid();
    }
}
