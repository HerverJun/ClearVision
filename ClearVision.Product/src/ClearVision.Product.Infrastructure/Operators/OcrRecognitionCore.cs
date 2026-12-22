// OcrRecognitionCore.cs
// OCR 识别算子纯托管核心逻辑（零 OpenCvSharp / 零 PaddleOCR 原生依赖）

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;

namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// OCR 识别算子的量化缩放参数。
/// </summary>
internal readonly record struct OcrQuantizationTransform(
    bool IsConstant,
    bool UseHalfRangeGuard,
    double Scale,
    double Shift);

/// <summary>
/// OCR 识别纯托管核心逻辑（零 OpenCV / 零 PaddleOCR 原生依赖）：
/// 负责输入端口大小写归一化与冲突拦截、参数与尺寸边界校验、
/// 浮点/高位深防溢出量化参数计算以及识别文本行规范化。
/// </summary>
internal static class OcrRecognitionCore
{
    public const string ImagePortName = "Image";
    public const string ModelPathParamName = "ModelPath";
    public const int MinImageDimension = 1;
    public const int MaxImageDimension = 32768;

    /// <summary>
    /// 仅对声明的输入端口（Image）执行大小写不敏感原位归一化与重复键冲突拦截；
    /// 保留全部未识别的扩展键（兼容 FlowExecutionService 参数注入）。
    /// </summary>
    public static bool TryNormalizeInputPorts(Dictionary<string, object>? inputs, out string error)
    {
        error = string.Empty;
        if (inputs is null)
            return true;

        return TryNormalizeSingleDeclaredPort(inputs, ImagePortName, out error);
    }

    private static bool TryNormalizeSingleDeclaredPort(
        Dictionary<string, object> inputs,
        string canonicalPortName,
        out string error)
    {
        error = string.Empty;
        string? matchedKey = null;
        object? matchedValue = null;

        foreach (var kvp in inputs)
        {
            if (!string.Equals(kvp.Key, canonicalPortName, StringComparison.OrdinalIgnoreCase))
                continue;

            if (matchedKey is not null)
            {
                error = $"输入字典中存在大小写重复冲突的端口键 '{canonicalPortName}'（'{matchedKey}' 与 '{kvp.Key}'）。";
                return false;
            }

            matchedKey = kvp.Key;
            matchedValue = kvp.Value;
        }

        if (matchedKey is not null && !string.Equals(matchedKey, canonicalPortName, StringComparison.Ordinal))
        {
            inputs.Remove(matchedKey);
            inputs[canonicalPortName] = matchedValue!;
        }

        return true;
    }

    /// <summary>
    /// 校验算子参数。若配置了 ModelPath，则验证路径存在性。
    /// </summary>
    public static ValidationResult ValidateParameters(Operator? @operator)
    {
        if (@operator is null)
            return ValidationResult.Invalid("算子对象不能为空。");

        var modelPathParam = @operator.Parameters?.FirstOrDefault(
            p => string.Equals(p.Name, ModelPathParamName, StringComparison.OrdinalIgnoreCase));
        var modelPath = modelPathParam?.Value?.ToString() ?? string.Empty;

        return TryValidateModelPath(modelPath, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);
    }

    /// <summary>
    /// 纯托管校验模型路径（空或空白视为使用默认内置模型）。
    /// </summary>
    public static bool TryValidateModelPath(string? modelPath, out string error)
    {
        error = string.Empty;
        if (!string.IsNullOrWhiteSpace(modelPath) && !Directory.Exists(modelPath) && !File.Exists(modelPath))
        {
            error = $"指定的 OCR 模型路径不存在: {modelPath}";
            return false;
        }

        return true;
    }

    /// <summary>
    /// 校验输入图像宽高是否位于安全边界 [1, 32768] 内。
    /// </summary>
    public static bool TryValidateDimensions(int width, int height, out string error)
    {
        if (width < MinImageDimension || height < MinImageDimension)
        {
            error = $"输入图像尺寸必须为正数（当前: {width}x{height}）。";
            return false;
        }

        if (width > MaxImageDimension || height > MaxImageDimension)
        {
            error = $"输入图像尺寸超出最大支持范围 {MaxImageDimension}x{MaxImageDimension}（当前: {width}x{height}）。";
            return false;
        }

        error = string.Empty;
        return true;
    }

    /// <summary>
    /// 计算将高位深/浮点图像线性映射至 [0, 255] 的防溢出量化参数。
    /// 对于极端 CV_64F 数值范围（max - min 溢出为 Infinity），自动启用半幅防上溢保护。
    /// </summary>
    public static bool TryComputeQuantizationTransform(
        double globalMin,
        double globalMax,
        bool isFloatingPoint,
        out OcrQuantizationTransform transform,
        out string error)
    {
        transform = default;
        if (!double.IsFinite(globalMin) || !double.IsFinite(globalMax))
        {
            error = "图像包含非有限数值（NaN/Infinity），无法安全量化为 8 位 JPEG 编码图像。";
            return false;
        }

        error = string.Empty;

        // 常量图：避免除零，安全映射为 0
        if (globalMax <= globalMin)
        {
            transform = new OcrQuantizationTransform(IsConstant: true, UseHalfRangeGuard: false, Scale: 0.0, Shift: 0.0);
            return true;
        }

        // 常见归一化浮点图像区间 [0.0, 1.0]：直接按 255 倍率映射
        if (isFloatingPoint && globalMin >= 0.0 && globalMax <= 1.0)
        {
            transform = new OcrQuantizationTransform(IsConstant: false, UseHalfRangeGuard: false, Scale: 255.0, Shift: 0.0);
            return true;
        }

        var range = globalMax - globalMin;
        if (!double.IsFinite(range) || range <= 0.0)
        {
            // 极端 CV_64F 范围防上溢保护：先将输入与边界乘以 0.5 缩放到半幅空间
            var halfMin = globalMin * 0.5;
            var halfMax = globalMax * 0.5;
            var halfRange = halfMax - halfMin;
            if (!double.IsFinite(halfRange) || halfRange <= 0.0)
            {
                transform = new OcrQuantizationTransform(IsConstant: true, UseHalfRangeGuard: false, Scale: 0.0, Shift: 0.0);
                return true;
            }

            var halfScale = 255.0 / halfRange;
            var halfShift = -halfMin * halfScale;
            if (!double.IsFinite(halfScale) || !double.IsFinite(halfShift))
            {
                transform = new OcrQuantizationTransform(IsConstant: true, UseHalfRangeGuard: false, Scale: 0.0, Shift: 0.0);
                return true;
            }

            transform = new OcrQuantizationTransform(IsConstant: false, UseHalfRangeGuard: true, Scale: halfScale, Shift: halfShift);
            return true;
        }

        var scale = 255.0 / range;
        var shift = -globalMin * scale;
        if (!double.IsFinite(scale) || !double.IsFinite(shift))
        {
            transform = new OcrQuantizationTransform(IsConstant: true, UseHalfRangeGuard: false, Scale: 0.0, Shift: 0.0);
            return true;
        }

        transform = new OcrQuantizationTransform(IsConstant: false, UseHalfRangeGuard: false, Scale: scale, Shift: shift);
        return true;
    }

    /// <summary>
    /// 规范化 OCR 识别输出文本：统一换行符、去除空白行与行首尾空白，并折叠行内连续空白字符。
    /// </summary>
    public static string NormalizeRecognizedText(string? rawText)
    {
        if (string.IsNullOrWhiteSpace(rawText))
            return string.Empty;

        var lines = rawText.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        return JoinTextLines(lines);
    }

    /// <summary>
    /// 将多行 OCR 文本规范化并拼接为单个以 '\n' 分隔的字符串。
    /// </summary>
    public static string JoinTextLines(IEnumerable<string?>? lines)
    {
        if (lines is null)
            return string.Empty;

        var normalized = new List<string>();
        foreach (var line in lines)
        {
            if (string.IsNullOrWhiteSpace(line))
                continue;

            var collapsed = CollapseHorizontalWhitespace(line.Trim());
            if (collapsed.Length > 0)
                normalized.Add(collapsed);
        }

        return normalized.Count == 0 ? string.Empty : string.Join("\n", normalized);
    }

    private static string CollapseHorizontalWhitespace(string text)
    {
        var buffer = new char[text.Length];
        var writeIndex = 0;
        var previousWasSpace = false;

        foreach (var ch in text)
        {
            if (char.IsWhiteSpace(ch))
            {
                if (!previousWasSpace)
                {
                    buffer[writeIndex++] = ' ';
                    previousWasSpace = true;
                }
            }
            else
            {
                buffer[writeIndex++] = ch;
                previousWasSpace = false;
            }
        }

        return new string(buffer, 0, writeIndex);
    }
}

/// <summary>
/// OCR 识别算子图像输入契约提供器（7 深度 × 4 通道 = 28 变体，0 Unknown）。
/// </summary>
public sealed class OcrRecognitionImageContractProvider : IOperatorImageContractProvider
{
    private static readonly string[] AdmittedDepths = ["CV_8U", "CV_16U", "CV_16S", "CV_32F", "CV_64F"];
    private static readonly string[] RejectedDepths = ["CV_8S", "CV_32S"];
    private static readonly int[] AdmittedChannels = [1, 3, 4];

    public IReadOnlyList<ImageInputContract> GetContracts(
        OperatorType operatorType,
        IReadOnlyList<string> imageInputPorts,
        OperatorLifecycle lifecycle)
    {
        var ports = imageInputPorts is { Count: > 0 } ? imageInputPorts : [OcrRecognitionCore.ImagePortName];
        var variants = new List<ImageContractVariant>(28);

        variants.AddRange(ImageContractVariantFactory.Allowed(
            "Default",
            AdmittedDepths,
            AdmittedChannels,
            "CV_8UC1/CV_8UC3 pass directly into Cv2.ImEncode('.jpg'); 4-channel inputs drop alpha via Cv2.Split+Cv2.Merge; 16U/16S/32F/64F inputs are overflow-safely quantized to 8-bit before JPEG encoding.",
            static (_, _) => ImageContractVerification.VerifiedSupport,
            "PrepareEncodeReady8Bit",
            "Emit recognized OCR Text string and IsSuccess boolean.",
            "Preserve CV_8UC1/CV_8UC3 zero-copy; map floating [0,1] inputs to [0,255] and general dynamic ranges with half-range overflow protection for extreme CV_64F.",
            "E2_EXECUTABLE_PROBE",
            failureCode: "IMAGE_NONFINITE_INPUT",
            inputValuePolicy: static depth => depth is "CV_32F" or "CV_64F"
                ? ImageContractInputValuePolicy.RejectNonFinite
                : ImageContractInputValuePolicy.Any));

        variants.AddRange(ImageContractVariantFactory.Rejected(
            "Default",
            AdmittedDepths,
            [2],
            "Unsupported 2-channel image layout for OCR JPEG encoding.",
            "IMAGE_CHANNELS_UNSUPPORTED",
            "E2_EXECUTABLE_PROBE"));

        variants.AddRange(ImageContractVariantFactory.Rejected(
            "Default",
            RejectedDepths,
            [1, 2, 3, 4],
            "OCR recognition does not admit CV_8S or CV_32S image depths.",
            "IMAGE_DEPTH_UNSUPPORTED",
            "E2_EXECUTABLE_PROBE"));

        return ports.Select(port => new ImageInputContract(
            port,
            AdmittedDepths,
            AdmittedChannels,
            AdmittedDepths,
            "Admits CV_8U, CV_16U, CV_16S, CV_32F, and CV_64F for 1, 3, and 4 channels via safe 8-bit JPEG pre-encoding conversion.",
            "PrepareEncodeReady8Bit",
            "Emit recognized OCR Text string and IsSuccess boolean.",
            "Preserve CV_8UC1/CV_8UC3 zero-copy; drop alpha channel via Cv2.Split+Cv2.Merge; quantize non-8U inputs safely with half-range overflow protection for extreme CV_64F.",
            variants,
            "RejectNaNAndInfinityForFloatingVariants",
            "IMAGE_DEPTH_UNSUPPORTED",
            OperatorImageContractResolver.ContractVersion)).ToArray();
    }
}
