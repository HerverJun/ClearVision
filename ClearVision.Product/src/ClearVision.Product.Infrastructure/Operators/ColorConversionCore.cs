// ColorConversionCore.cs
// 颜色空间转换算子纯托管规范解析、位深通道准入矩阵、参考色彩空间转换算术核心与权威图像契约提供器（零 OpenCV P/Invoke 原生依赖）

using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

internal enum ColorConversionSpaceFamily
{
    Grayscale = 0,
    ChannelRearrange = 1,
    Yuv = 2,
    Xyz = 3,
    Hsv = 4,
    CieLab = 5,
    Hls = 6
}

internal enum ColorConversionMode
{
    Bgr2Gray = 0,
    Bgra2Bgr = 1,
    Rgba2Bgr = 2,
    Bgra2Gray = 3,
    Rgba2Gray = 4,
    Bgr2Bgra = 5,
    Bgr2Rgba = 6,
    Bgr2Hsv = 7,
    Hsv2Bgr = 8,
    Bgr2Lab = 9,
    Lab2Bgr = 10,
    Bgr2Yuv = 11,
    Yuv2Bgr = 12,
    Gray2Bgr = 13,
    Bgr2Rgb = 14,
    Rgb2Bgr = 15,
    Bgr2Xyz = 16,
    Xyz2Bgr = 17,
    Bgr2Hls = 18,
    Hls2Bgr = 19
}

internal readonly record struct ColorConversionSpec(
    ColorConversionMode Mode,
    ColorConversionCodes OpenCvCode,
    string CanonicalCode,
    string DisplayLabel,
    int RequiredSourceChannels,
    int OutputChannels,
    ColorConversionSpaceFamily Family,
    bool SupportsCv16U);

internal readonly record struct ColorConversionParameters(
    ColorConversionSpec Spec,
    int ConfiguredSourceChannels);

internal static class ColorConversionCore
{
    public const string DefaultConversionCode = "BGR2GRAY";
    public const int DefaultSourceChannels = 3;
    public const int MinSourceChannels = 1;
    public const int MaxSourceChannels = 4;

    public const string DepthCv8U = "CV_8U";
    public const string DepthCv16U = "CV_16U";
    public const string DepthCv32F = "CV_32F";

    public const string FailureCodeDepthUnsupported = "IMAGE_DEPTH_UNSUPPORTED";
    public const string FailureCodeModeDepthUnsupported = "IMAGE_MODE_DEPTH_UNSUPPORTED";
    public const string FailureCodeChannelsUnsupported = "IMAGE_CHANNELS_UNSUPPORTED";
    public const string FailureCodeChannelMismatch = "IMAGE_CHANNEL_MISMATCH";
    public const string FailureCodeNonFiniteInput = "IMAGE_NONFINITE_INPUT";
    public const string FailureCodeNonFiniteOutput = "IMAGE_NONFINITE_OUTPUT";

    public const string ConversionCodeRequiredReasonCode = "COLOR_CONV_CODE_REQUIRED";
    public const string SourceChannelsOptionalReasonCode = "COLOR_CONV_SOURCE_CHANNELS_DECLARATIVE_HINT";

    // OpenCV BT.601 15-bit fixed-point luma weights (9798 + 19235 + 3735 = 32768 = 2^15)
    private const int GrayShift = 15;
    private const int GrayHalf = 1 << (GrayShift - 1);
    private const int Ry15 = 9798;
    private const int Gy15 = 19235;
    private const int By15 = 3735;

    // OpenCV CIE D65 white point & f(t) piecewise constants
    private const double D65Xn = 0.950456;
    private const double D65Yn = 1.000000;
    private const double D65Zn = 1.088754;
    private const double LabEpsilon = 0.008856451679035631; // (6/29)^3
    private const double LabCbrtThreshold = 6.0 / 29.0;
    private const double LabLinearScale = 7.787037037037037; // (1/3) * (29/6)^2
    private const double LabLinearOffset = 16.0 / 116.0;

    private static readonly string[] AllLinearSupportedDepths = [DepthCv8U, DepthCv16U, DepthCv32F];
    private static readonly string[] PerceptualSupportedDepths = [DepthCv8U, DepthCv32F];

    private static readonly ColorConversionSpec[] Specs =
    [
        new(ColorConversionMode.Bgr2Gray, ColorConversionCodes.BGR2GRAY, "BGR2GRAY", "BGR转灰度", 3, 1, ColorConversionSpaceFamily.Grayscale, SupportsCv16U: true),
        new(ColorConversionMode.Bgra2Bgr, ColorConversionCodes.BGRA2BGR, "BGRA2BGR", "BGRA转BGR", 4, 3, ColorConversionSpaceFamily.ChannelRearrange, SupportsCv16U: true),
        new(ColorConversionMode.Rgba2Bgr, ColorConversionCodes.RGBA2BGR, "RGBA2BGR", "RGBA转BGR", 4, 3, ColorConversionSpaceFamily.ChannelRearrange, SupportsCv16U: true),
        new(ColorConversionMode.Bgra2Gray, ColorConversionCodes.BGRA2GRAY, "BGRA2GRAY", "BGRA转灰度", 4, 1, ColorConversionSpaceFamily.Grayscale, SupportsCv16U: true),
        new(ColorConversionMode.Rgba2Gray, ColorConversionCodes.RGBA2GRAY, "RGBA2GRAY", "RGBA转灰度", 4, 1, ColorConversionSpaceFamily.Grayscale, SupportsCv16U: true),
        new(ColorConversionMode.Bgr2Bgra, ColorConversionCodes.BGR2BGRA, "BGR2BGRA", "BGR转BGRA", 3, 4, ColorConversionSpaceFamily.ChannelRearrange, SupportsCv16U: true),
        new(ColorConversionMode.Bgr2Rgba, ColorConversionCodes.BGR2RGBA, "BGR2RGBA", "BGR转RGBA", 3, 4, ColorConversionSpaceFamily.ChannelRearrange, SupportsCv16U: true),
        new(ColorConversionMode.Bgr2Hsv, ColorConversionCodes.BGR2HSV, "BGR2HSV", "BGR转HSV", 3, 3, ColorConversionSpaceFamily.Hsv, SupportsCv16U: false),
        new(ColorConversionMode.Hsv2Bgr, ColorConversionCodes.HSV2BGR, "HSV2BGR", "HSV转BGR", 3, 3, ColorConversionSpaceFamily.Hsv, SupportsCv16U: false),
        new(ColorConversionMode.Bgr2Lab, ColorConversionCodes.BGR2Lab, "BGR2Lab", "BGR转Lab", 3, 3, ColorConversionSpaceFamily.CieLab, SupportsCv16U: false),
        new(ColorConversionMode.Lab2Bgr, ColorConversionCodes.Lab2BGR, "Lab2BGR", "Lab转BGR", 3, 3, ColorConversionSpaceFamily.CieLab, SupportsCv16U: false),
        new(ColorConversionMode.Bgr2Yuv, ColorConversionCodes.BGR2YUV, "BGR2YUV", "BGR转YUV", 3, 3, ColorConversionSpaceFamily.Yuv, SupportsCv16U: true),
        new(ColorConversionMode.Yuv2Bgr, ColorConversionCodes.YUV2BGR, "YUV2BGR", "YUV转BGR", 3, 3, ColorConversionSpaceFamily.Yuv, SupportsCv16U: true),
        new(ColorConversionMode.Gray2Bgr, ColorConversionCodes.GRAY2BGR, "GRAY2BGR", "灰度转BGR", 1, 3, ColorConversionSpaceFamily.Grayscale, SupportsCv16U: true),
        new(ColorConversionMode.Bgr2Rgb, ColorConversionCodes.BGR2RGB, "BGR2RGB", "BGR转RGB", 3, 3, ColorConversionSpaceFamily.ChannelRearrange, SupportsCv16U: true),
        new(ColorConversionMode.Rgb2Bgr, ColorConversionCodes.RGB2BGR, "RGB2BGR", "RGB转BGR", 3, 3, ColorConversionSpaceFamily.ChannelRearrange, SupportsCv16U: true),
        new(ColorConversionMode.Bgr2Xyz, ColorConversionCodes.BGR2XYZ, "BGR2XYZ", "BGR转XYZ", 3, 3, ColorConversionSpaceFamily.Xyz, SupportsCv16U: true),
        new(ColorConversionMode.Xyz2Bgr, ColorConversionCodes.XYZ2BGR, "XYZ2BGR", "XYZ转BGR", 3, 3, ColorConversionSpaceFamily.Xyz, SupportsCv16U: true),
        new(ColorConversionMode.Bgr2Hls, ColorConversionCodes.BGR2HLS, "BGR2HLS", "BGR转HLS", 3, 3, ColorConversionSpaceFamily.Hls, SupportsCv16U: false),
        new(ColorConversionMode.Hls2Bgr, ColorConversionCodes.HLS2BGR, "HLS2BGR", "HLS转BGR", 3, 3, ColorConversionSpaceFamily.Hls, SupportsCv16U: false)
    ];

    private static readonly Dictionary<string, ColorConversionSpec> SpecLookup =
        Specs.ToDictionary(spec => spec.CanonicalCode, StringComparer.OrdinalIgnoreCase);

    public static IReadOnlyList<ColorConversionSpec> AllSpecs => Specs;

    public static IReadOnlyList<string> GetSupportedDepths(ColorConversionSpec spec) =>
        spec.SupportsCv16U ? AllLinearSupportedDepths : PerceptualSupportedDepths;

    public static ValidationResult ValidateParameters(Operator @operator) =>
        TryParseParameters(@operator, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);

    public static bool TryParseParameters(
        Operator @operator,
        out ColorConversionParameters parameters,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        parameters = default;

        if (!TryValidateNoDuplicateParameters(@operator, out error))
        {
            return false;
        }

        if (!TryReadStrictConversionCode(@operator, out var rawCodeDisplay, out var spec))
        {
            error = $"不支持的颜色转换代码: {rawCodeDisplay}";
            return false;
        }

        if (!TryReadStrictIntParam(@operator, "SourceChannels", DefaultSourceChannels, out var sourceChannels) ||
            sourceChannels is not (1 or 3 or 4))
        {
            error = "源通道数必须是1、3或4";
            return false;
        }

        parameters = new ColorConversionParameters(spec, sourceChannels);
        error = string.Empty;
        return true;
    }

    public static bool TryResolveConversionCode(
        string? rawCode,
        out ColorConversionCodes code,
        out string canonicalCode) =>
        TryResolveConversionSpec(rawCode, out code, out _, out canonicalCode);

    public static bool TryResolveConversionSpec(
        string? rawCode,
        out ColorConversionCodes conversionCode,
        out int requiredSourceChannels,
        out string canonicalCode)
    {
        if (TryResolveConversionSpec(rawCode, out var spec))
        {
            conversionCode = spec.OpenCvCode;
            requiredSourceChannels = spec.RequiredSourceChannels;
            canonicalCode = spec.CanonicalCode;
            return true;
        }

        conversionCode = default;
        requiredSourceChannels = 0;
        canonicalCode = string.Empty;
        return false;
    }

    public static bool TryResolveConversionSpec(
        string? rawCode,
        out ColorConversionSpec spec)
    {
        spec = default;
        if (string.IsNullOrWhiteSpace(rawCode))
        {
            return false;
        }

        if (!TryExtractConversionToken(rawCode, out var token))
        {
            return false;
        }

        return SpecLookup.TryGetValue(token, out spec);
    }

    public static bool TryValidateImageInput(
        ColorConversionSpec spec,
        string depthName,
        int actualChannels,
        out string failureCode,
        out string error)
    {
        if (string.IsNullOrWhiteSpace(spec.CanonicalCode) || !SpecLookup.ContainsKey(spec.CanonicalCode))
        {
            failureCode = FailureCodeDepthUnsupported;
            error = $"不支持的颜色转换代码: {spec.CanonicalCode}";
            return false;
        }

        if (depthName is not (DepthCv8U or DepthCv16U or DepthCv32F))
        {
            failureCode = FailureCodeDepthUnsupported;
            error = $"{FailureCodeDepthUnsupported}: 颜色转换 '{spec.CanonicalCode}' 不支持输入图像位深 '{depthName}'（仅支持 CV_8U、CV_16U、CV_32F，其中 HSV/Lab/HLS 仅支持 CV_8U 与 CV_32F）。";
            return false;
        }

        if (actualChannels is not (1 or 3 or 4))
        {
            failureCode = FailureCodeChannelsUnsupported;
            error = $"{FailureCodeChannelsUnsupported}: 颜色转换 '{spec.CanonicalCode}' 需要 {spec.RequiredSourceChannels} 通道输入图像，实际输入为不支持的 {actualChannels} 通道（仅支持 1、3 或 4 通道）。";
            return false;
        }

        if (actualChannels != spec.RequiredSourceChannels)
        {
            failureCode = FailureCodeChannelMismatch;
            error = $"{FailureCodeChannelMismatch}: 颜色转换 '{spec.CanonicalCode}' 需要 {spec.RequiredSourceChannels} 通道输入图像，实际输入为 {actualChannels} 通道";
            return false;
        }

        if (depthName == DepthCv16U && !spec.SupportsCv16U)
        {
            failureCode = FailureCodeModeDepthUnsupported;
            error = $"{FailureCodeModeDepthUnsupported} ({FailureCodeDepthUnsupported}): 颜色转换 '{spec.CanonicalCode}' 为非线性感知色彩空间变换，OpenCV CvtColor 仅支持 CV_8U 与 CV_32F 输入位深，不支持 CV_16U。";
            return false;
        }

        failureCode = string.Empty;
        error = string.Empty;
        return true;
    }

    public static bool ContainsNonFinite(ReadOnlySpan<float> samples, out int firstInvalidIndex)
    {
        for (var i = 0; i < samples.Length; i++)
        {
            if (!float.IsFinite(samples[i]))
            {
                firstInvalidIndex = i;
                return true;
            }
        }

        firstInvalidIndex = -1;
        return false;
    }

    /// <summary>
    /// 纯托管 CV_8U 缓冲区颜色空间转换参考实现（与 OpenCV cv::cvtColor 逐像素通道与量程约定对齐）。
    /// </summary>
    public static bool TryConvertBufferByte(
        ReadOnlySpan<byte> src,
        int width,
        int height,
        int sourceChannels,
        ColorConversionSpec spec,
        out byte[] dst,
        out string failureCode,
        out string error)
    {
        dst = [];
        if (!TryValidateImageInput(spec, DepthCv8U, sourceChannels, out failureCode, out error))
        {
            return false;
        }

        if (!TryValidateBufferDimensions(src.Length, width, height, sourceChannels, out error))
        {
            failureCode = FailureCodeChannelMismatch;
            return false;
        }

        var pixelCount = width * height;
        var output = new byte[checked(pixelCount * spec.OutputChannels)];

        for (var i = 0; i < pixelCount; i++)
        {
            var srcOffset = i * sourceChannels;
            var dstOffset = i * spec.OutputChannels;
            ConvertPixelByte(src.Slice(srcOffset, sourceChannels), spec.Mode, output.AsSpan(dstOffset, spec.OutputChannels));
        }

        dst = output;
        failureCode = string.Empty;
        error = string.Empty;
        return true;
    }

    /// <summary>
    /// 纯托管 CV_16U 缓冲区颜色空间转换参考实现（自动拦截不支持 CV_16U 的 HSV / Lab / HLS 转换）。
    /// </summary>
    public static bool TryConvertBufferUInt16(
        ReadOnlySpan<ushort> src,
        int width,
        int height,
        int sourceChannels,
        ColorConversionSpec spec,
        out ushort[] dst,
        out string failureCode,
        out string error)
    {
        dst = [];
        if (!TryValidateImageInput(spec, DepthCv16U, sourceChannels, out failureCode, out error))
        {
            return false;
        }

        if (!TryValidateBufferDimensions(src.Length, width, height, sourceChannels, out error))
        {
            failureCode = FailureCodeChannelMismatch;
            return false;
        }

        var pixelCount = width * height;
        var output = new ushort[checked(pixelCount * spec.OutputChannels)];

        for (var i = 0; i < pixelCount; i++)
        {
            var srcOffset = i * sourceChannels;
            var dstOffset = i * spec.OutputChannels;
            ConvertPixelUInt16(src.Slice(srcOffset, sourceChannels), spec.Mode, output.AsSpan(dstOffset, spec.OutputChannels));
        }

        dst = output;
        failureCode = string.Empty;
        error = string.Empty;
        return true;
    }

    /// <summary>
    /// 纯托管 CV_32F 缓冲区颜色空间转换参考实现（前置拒绝 NaN / ±Infinity 非有限输入并校验输出有限性）。
    /// </summary>
    public static bool TryConvertBufferFloat32(
        ReadOnlySpan<float> src,
        int width,
        int height,
        int sourceChannels,
        ColorConversionSpec spec,
        out float[] dst,
        out string failureCode,
        out string error)
    {
        dst = [];
        if (!TryValidateImageInput(spec, DepthCv32F, sourceChannels, out failureCode, out error))
        {
            return false;
        }

        if (!TryValidateBufferDimensions(src.Length, width, height, sourceChannels, out error))
        {
            failureCode = FailureCodeChannelMismatch;
            return false;
        }

        if (ContainsNonFinite(src, out var badInputIndex))
        {
            failureCode = FailureCodeNonFiniteInput;
            error = $"{FailureCodeNonFiniteInput}: 输入 CV_32F 图像在样本索引 {badInputIndex} 处包含 NaN 或 Infinity 非有限值。";
            return false;
        }

        var pixelCount = width * height;
        var output = new float[checked(pixelCount * spec.OutputChannels)];

        for (var i = 0; i < pixelCount; i++)
        {
            var srcOffset = i * sourceChannels;
            var dstOffset = i * spec.OutputChannels;
            ConvertPixelFloat32(src.Slice(srcOffset, sourceChannels), spec.Mode, output.AsSpan(dstOffset, spec.OutputChannels));
        }

        if (ContainsNonFinite(output, out var badOutputIndex))
        {
            failureCode = FailureCodeNonFiniteOutput;
            error = $"{FailureCodeNonFiniteOutput}: 颜色转换 '{spec.CanonicalCode}' 在样本索引 {badOutputIndex} 处产生非有限输出值。";
            return false;
        }

        dst = output;
        failureCode = string.Empty;
        error = string.Empty;
        return true;
    }

    public static bool TryReadStrictConversionCode(
        Operator @operator,
        out string rawDisplay,
        out ColorConversionSpec spec)
    {
        spec = default;
        var raw = FindRawParameterValue(@operator, "ConversionCode");
        if (IsNullPayload(raw))
        {
            rawDisplay = DefaultConversionCode;
            return SpecLookup.TryGetValue(DefaultConversionCode, out spec);
        }

        string rawString;
        if (raw is string s)
        {
            rawString = s;
        }
        else if (raw is JsonElement { ValueKind: JsonValueKind.String } je)
        {
            rawString = je.GetString() ?? string.Empty;
        }
        else
        {
            rawDisplay = FormatRawValueForDiagnostic(raw);
            return false;
        }

        rawDisplay = rawString;
        return TryResolveConversionSpec(rawString, out spec);
    }

    public static bool TryReadStrictIntParam(
        Operator @operator,
        string paramName,
        int defaultValue,
        out int value)
    {
        var raw = FindRawParameterValue(@operator, paramName);
        if (IsNullPayload(raw))
        {
            value = defaultValue;
            return true;
        }

        switch (raw)
        {
            case int i:
                value = i;
                return true;
            case short s16:
                value = s16;
                return true;
            case ushort u16:
                value = u16;
                return true;
            case byte u8:
                value = u8;
                return true;
            case sbyte s8:
                value = s8;
                return true;
            case long l when l is >= int.MinValue and <= int.MaxValue:
                value = (int)l;
                return true;
            case double d when TryConvertExactIntegralDouble(d, out var di):
                value = di;
                return true;
            case float f when TryConvertExactIntegralDouble(f, out var fi):
                value = fi;
                return true;
            case decimal dec when decimal.Truncate(dec) == dec && dec is >= int.MinValue and <= int.MaxValue:
                value = (int)dec;
                return true;
            case string s when !string.IsNullOrWhiteSpace(s) && TryParseStrictIntegralString(s, out var si):
                value = si;
                return true;
            case JsonElement { ValueKind: JsonValueKind.Number } je:
                if (je.TryGetInt32(out var ji))
                {
                    value = ji;
                    return true;
                }

                if (je.TryGetDouble(out var jd) && TryConvertExactIntegralDouble(jd, out var jdi))
                {
                    value = jdi;
                    return true;
                }

                value = default;
                return false;
            case JsonElement { ValueKind: JsonValueKind.String } je when
                je.GetString() is { } js &&
                !string.IsNullOrWhiteSpace(js) &&
                TryParseStrictIntegralString(js, out var jsi):
                value = jsi;
                return true;
            default:
                value = default;
                return false;
        }
    }

    private static void ConvertPixelByte(
        ReadOnlySpan<byte> src,
        ColorConversionMode mode,
        Span<byte> dst)
    {
        switch (mode)
        {
            case ColorConversionMode.Bgr2Gray:
            case ColorConversionMode.Bgra2Gray:
                dst[0] = ClampToByte(((By15 * src[0]) + (Gy15 * src[1]) + (Ry15 * src[2]) + GrayHalf) >> GrayShift);
                break;

            case ColorConversionMode.Rgba2Gray:
                dst[0] = ClampToByte(((Ry15 * src[0]) + (Gy15 * src[1]) + (By15 * src[2]) + GrayHalf) >> GrayShift);
                break;

            case ColorConversionMode.Gray2Bgr:
                dst[0] = src[0];
                dst[1] = src[0];
                dst[2] = src[0];
                break;

            case ColorConversionMode.Bgra2Bgr:
                dst[0] = src[0];
                dst[1] = src[1];
                dst[2] = src[2];
                break;

            case ColorConversionMode.Rgba2Bgr:
                dst[0] = src[2];
                dst[1] = src[1];
                dst[2] = src[0];
                break;

            case ColorConversionMode.Bgr2Bgra:
                dst[0] = src[0];
                dst[1] = src[1];
                dst[2] = src[2];
                dst[3] = byte.MaxValue;
                break;

            case ColorConversionMode.Bgr2Rgba:
                dst[0] = src[2];
                dst[1] = src[1];
                dst[2] = src[0];
                dst[3] = byte.MaxValue;
                break;

            case ColorConversionMode.Bgr2Rgb:
            case ColorConversionMode.Rgb2Bgr:
                dst[0] = src[2];
                dst[1] = src[1];
                dst[2] = src[0];
                break;

            case ColorConversionMode.Bgr2Yuv:
            {
                var (y, u, v) = BgrToYuvNormalized(src[0] / 255.0, src[1] / 255.0, src[2] / 255.0);
                dst[0] = ClampToByte((int)Math.Round(y * 255.0));
                dst[1] = ClampToByte((int)Math.Round(((u - 0.5) * 255.0) + 128.0));
                dst[2] = ClampToByte((int)Math.Round(((v - 0.5) * 255.0) + 128.0));
                break;
            }

            case ColorConversionMode.Yuv2Bgr:
            {
                var y = src[0] / 255.0;
                var u = ((src[1] - 128.0) / 255.0) + 0.5;
                var v = ((src[2] - 128.0) / 255.0) + 0.5;
                var (b, g, r) = YuvToBgrNormalized(y, u, v);
                dst[0] = ClampToByte((int)Math.Round(b * 255.0));
                dst[1] = ClampToByte((int)Math.Round(g * 255.0));
                dst[2] = ClampToByte((int)Math.Round(r * 255.0));
                break;
            }

            case ColorConversionMode.Bgr2Xyz:
            {
                var (x, y, z) = BgrToXyzLinear(src[0] / 255.0, src[1] / 255.0, src[2] / 255.0);
                dst[0] = ClampToByte((int)Math.Round(x * 255.0));
                dst[1] = ClampToByte((int)Math.Round(y * 255.0));
                dst[2] = ClampToByte((int)Math.Round(z * 255.0));
                break;
            }

            case ColorConversionMode.Xyz2Bgr:
            {
                var (b, g, r) = XyzToBgrLinear(src[0] / 255.0, src[1] / 255.0, src[2] / 255.0);
                dst[0] = ClampToByte((int)Math.Round(b * 255.0));
                dst[1] = ClampToByte((int)Math.Round(g * 255.0));
                dst[2] = ClampToByte((int)Math.Round(r * 255.0));
                break;
            }

            case ColorConversionMode.Bgr2Hsv:
            {
                var (hDeg, s, v) = BgrToHsvNormalized(src[0] / 255.0, src[1] / 255.0, src[2] / 255.0);
                dst[0] = ClampToByte((int)Math.Round(hDeg * 0.5));
                dst[1] = ClampToByte((int)Math.Round(s * 255.0));
                dst[2] = src[0] >= src[1] && src[0] >= src[2]
                    ? src[0]
                    : (src[1] >= src[2] ? src[1] : src[2]);
                _ = v;
                break;
            }

            case ColorConversionMode.Hsv2Bgr:
            {
                var (b, g, r) = HsvToBgrNormalized(src[0] * 2.0, src[1] / 255.0, src[2] / 255.0);
                dst[0] = ClampToByte((int)Math.Round(b * 255.0));
                dst[1] = ClampToByte((int)Math.Round(g * 255.0));
                dst[2] = ClampToByte((int)Math.Round(r * 255.0));
                break;
            }

            case ColorConversionMode.Bgr2Hls:
            {
                var (hDeg, l, s) = BgrToHlsNormalized(src[0] / 255.0, src[1] / 255.0, src[2] / 255.0);
                dst[0] = ClampToByte((int)Math.Round(hDeg * 0.5));
                dst[1] = ClampToByte((int)Math.Round(l * 255.0));
                dst[2] = ClampToByte((int)Math.Round(s * 255.0));
                break;
            }

            case ColorConversionMode.Hls2Bgr:
            {
                var (b, g, r) = HlsToBgrNormalized(src[0] * 2.0, src[1] / 255.0, src[2] / 255.0);
                dst[0] = ClampToByte((int)Math.Round(b * 255.0));
                dst[1] = ClampToByte((int)Math.Round(g * 255.0));
                dst[2] = ClampToByte((int)Math.Round(r * 255.0));
                break;
            }

            case ColorConversionMode.Bgr2Lab:
            {
                var (l, a, bLab) = BgrToCieLab(src[0] / 255.0, src[1] / 255.0, src[2] / 255.0);
                dst[0] = ClampToByte((int)Math.Round(l * 255.0 / 100.0));
                dst[1] = ClampToByte((int)Math.Round(a + 128.0));
                dst[2] = ClampToByte((int)Math.Round(bLab + 128.0));
                break;
            }

            case ColorConversionMode.Lab2Bgr:
            {
                var l = src[0] * (100.0 / 255.0);
                var a = src[1] - 128.0;
                var bLab = src[2] - 128.0;
                var (b, g, r) = CieLabToBgr(l, a, bLab);
                dst[0] = ClampToByte((int)Math.Round(b * 255.0));
                dst[1] = ClampToByte((int)Math.Round(g * 255.0));
                dst[2] = ClampToByte((int)Math.Round(r * 255.0));
                break;
            }

            default:
                throw new ArgumentOutOfRangeException(nameof(mode), $"Unsupported conversion mode '{mode}'.");
        }
    }

    private static void ConvertPixelUInt16(
        ReadOnlySpan<ushort> src,
        ColorConversionMode mode,
        Span<ushort> dst)
    {
        const double invMax = 1.0 / ushort.MaxValue;
        switch (mode)
        {
            case ColorConversionMode.Bgr2Gray:
            case ColorConversionMode.Bgra2Gray:
                dst[0] = ClampToUInt16((((long)By15 * src[0]) + ((long)Gy15 * src[1]) + ((long)Ry15 * src[2]) + GrayHalf) >> GrayShift);
                break;

            case ColorConversionMode.Rgba2Gray:
                dst[0] = ClampToUInt16((((long)Ry15 * src[0]) + ((long)Gy15 * src[1]) + ((long)By15 * src[2]) + GrayHalf) >> GrayShift);
                break;

            case ColorConversionMode.Gray2Bgr:
                dst[0] = src[0];
                dst[1] = src[0];
                dst[2] = src[0];
                break;

            case ColorConversionMode.Bgra2Bgr:
                dst[0] = src[0];
                dst[1] = src[1];
                dst[2] = src[2];
                break;

            case ColorConversionMode.Rgba2Bgr:
                dst[0] = src[2];
                dst[1] = src[1];
                dst[2] = src[0];
                break;

            case ColorConversionMode.Bgr2Bgra:
                dst[0] = src[0];
                dst[1] = src[1];
                dst[2] = src[2];
                dst[3] = ushort.MaxValue;
                break;

            case ColorConversionMode.Bgr2Rgba:
                dst[0] = src[2];
                dst[1] = src[1];
                dst[2] = src[0];
                dst[3] = ushort.MaxValue;
                break;

            case ColorConversionMode.Bgr2Rgb:
            case ColorConversionMode.Rgb2Bgr:
                dst[0] = src[2];
                dst[1] = src[1];
                dst[2] = src[0];
                break;

            case ColorConversionMode.Bgr2Yuv:
            {
                var (y, u, v) = BgrToYuvNormalized(src[0] * invMax, src[1] * invMax, src[2] * invMax);
                dst[0] = ClampToUInt16((long)Math.Round(y * ushort.MaxValue));
                dst[1] = ClampToUInt16((long)Math.Round(((u - 0.5) * ushort.MaxValue) + 32768.0));
                dst[2] = ClampToUInt16((long)Math.Round(((v - 0.5) * ushort.MaxValue) + 32768.0));
                break;
            }

            case ColorConversionMode.Yuv2Bgr:
            {
                var y = src[0] * invMax;
                var u = ((src[1] - 32768.0) * invMax) + 0.5;
                var v = ((src[2] - 32768.0) * invMax) + 0.5;
                var (b, g, r) = YuvToBgrNormalized(y, u, v);
                dst[0] = ClampToUInt16((long)Math.Round(b * ushort.MaxValue));
                dst[1] = ClampToUInt16((long)Math.Round(g * ushort.MaxValue));
                dst[2] = ClampToUInt16((long)Math.Round(r * ushort.MaxValue));
                break;
            }

            case ColorConversionMode.Bgr2Xyz:
            {
                var (x, y, z) = BgrToXyzLinear(src[0] * invMax, src[1] * invMax, src[2] * invMax);
                dst[0] = ClampToUInt16((long)Math.Round(x * ushort.MaxValue));
                dst[1] = ClampToUInt16((long)Math.Round(y * ushort.MaxValue));
                dst[2] = ClampToUInt16((long)Math.Round(z * ushort.MaxValue));
                break;
            }

            case ColorConversionMode.Xyz2Bgr:
            {
                var (b, g, r) = XyzToBgrLinear(src[0] * invMax, src[1] * invMax, src[2] * invMax);
                dst[0] = ClampToUInt16((long)Math.Round(b * ushort.MaxValue));
                dst[1] = ClampToUInt16((long)Math.Round(g * ushort.MaxValue));
                dst[2] = ClampToUInt16((long)Math.Round(r * ushort.MaxValue));
                break;
            }

            default:
                throw new ArgumentOutOfRangeException(nameof(mode), $"Conversion mode '{mode}' does not support CV_16U.");
        }
    }

    private static void ConvertPixelFloat32(
        ReadOnlySpan<float> src,
        ColorConversionMode mode,
        Span<float> dst)
    {
        switch (mode)
        {
            case ColorConversionMode.Bgr2Gray:
            case ColorConversionMode.Bgra2Gray:
                dst[0] = (float)((0.114 * src[0]) + (0.587 * src[1]) + (0.299 * src[2]));
                break;

            case ColorConversionMode.Rgba2Gray:
                dst[0] = (float)((0.299 * src[0]) + (0.587 * src[1]) + (0.114 * src[2]));
                break;

            case ColorConversionMode.Gray2Bgr:
                dst[0] = src[0];
                dst[1] = src[0];
                dst[2] = src[0];
                break;

            case ColorConversionMode.Bgra2Bgr:
                dst[0] = src[0];
                dst[1] = src[1];
                dst[2] = src[2];
                break;

            case ColorConversionMode.Rgba2Bgr:
                dst[0] = src[2];
                dst[1] = src[1];
                dst[2] = src[0];
                break;

            case ColorConversionMode.Bgr2Bgra:
                dst[0] = src[0];
                dst[1] = src[1];
                dst[2] = src[2];
                dst[3] = 1.0f;
                break;

            case ColorConversionMode.Bgr2Rgba:
                dst[0] = src[2];
                dst[1] = src[1];
                dst[2] = src[0];
                dst[3] = 1.0f;
                break;

            case ColorConversionMode.Bgr2Rgb:
            case ColorConversionMode.Rgb2Bgr:
                dst[0] = src[2];
                dst[1] = src[1];
                dst[2] = src[0];
                break;

            case ColorConversionMode.Bgr2Yuv:
            {
                var (y, u, v) = BgrToYuvNormalized(src[0], src[1], src[2]);
                dst[0] = (float)y;
                dst[1] = (float)u;
                dst[2] = (float)v;
                break;
            }

            case ColorConversionMode.Yuv2Bgr:
            {
                var (b, g, r) = YuvToBgrNormalized(src[0], src[1], src[2]);
                dst[0] = (float)b;
                dst[1] = (float)g;
                dst[2] = (float)r;
                break;
            }

            case ColorConversionMode.Bgr2Xyz:
            {
                var (x, y, z) = BgrToXyzLinear(src[0], src[1], src[2]);
                dst[0] = (float)x;
                dst[1] = (float)y;
                dst[2] = (float)z;
                break;
            }

            case ColorConversionMode.Xyz2Bgr:
            {
                var (b, g, r) = XyzToBgrLinear(src[0], src[1], src[2]);
                dst[0] = (float)b;
                dst[1] = (float)g;
                dst[2] = (float)r;
                break;
            }

            case ColorConversionMode.Bgr2Hsv:
            {
                var (hDeg, s, v) = BgrToHsvNormalized(src[0], src[1], src[2]);
                dst[0] = (float)hDeg;
                dst[1] = (float)s;
                dst[2] = (float)v;
                break;
            }

            case ColorConversionMode.Hsv2Bgr:
            {
                var (b, g, r) = HsvToBgrNormalized(src[0], src[1], src[2]);
                dst[0] = (float)b;
                dst[1] = (float)g;
                dst[2] = (float)r;
                break;
            }

            case ColorConversionMode.Bgr2Hls:
            {
                var (hDeg, l, s) = BgrToHlsNormalized(src[0], src[1], src[2]);
                dst[0] = (float)hDeg;
                dst[1] = (float)l;
                dst[2] = (float)s;
                break;
            }

            case ColorConversionMode.Hls2Bgr:
            {
                var (b, g, r) = HlsToBgrNormalized(src[0], src[1], src[2]);
                dst[0] = (float)b;
                dst[1] = (float)g;
                dst[2] = (float)r;
                break;
            }

            case ColorConversionMode.Bgr2Lab:
            {
                var (l, a, bLab) = BgrToCieLab(src[0], src[1], src[2]);
                dst[0] = (float)l;
                dst[1] = (float)a;
                dst[2] = (float)bLab;
                break;
            }

            case ColorConversionMode.Lab2Bgr:
            {
                var (b, g, r) = CieLabToBgr(src[0], src[1], src[2]);
                dst[0] = (float)b;
                dst[1] = (float)g;
                dst[2] = (float)r;
                break;
            }

            default:
                throw new ArgumentOutOfRangeException(nameof(mode), $"Unsupported conversion mode '{mode}'.");
        }
    }

    public static (double Y, double U, double V) BgrToYuvNormalized(double b, double g, double r)
    {
        var y = (0.114 * b) + (0.587 * g) + (0.299 * r);
        var u = ((b - y) * 0.492) + 0.5;
        var v = ((r - y) * 0.877) + 0.5;
        return (y, u, v);
    }

    public static (double B, double G, double R) YuvToBgrNormalized(double y, double u, double v)
    {
        var du = u - 0.5;
        var dv = v - 0.5;
        var r = y + (1.140 * dv);
        var g = y - (0.395 * du) - (0.581 * dv);
        var b = y + (2.032 * du);
        return (b, g, r);
    }

    public static (double X, double Y, double Z) BgrToXyzLinear(double b, double g, double r)
    {
        var x = (0.412453 * r) + (0.357580 * g) + (0.180423 * b);
        var y = (0.212671 * r) + (0.715160 * g) + (0.072169 * b);
        var z = (0.019334 * r) + (0.119193 * g) + (0.950227 * b);
        return (x, y, z);
    }

    public static (double B, double G, double R) XyzToBgrLinear(double x, double y, double z)
    {
        var r = (3.240479 * x) - (1.537150 * y) - (0.498535 * z);
        var g = (-0.969256 * x) + (1.875991 * y) + (0.041556 * z);
        var b = (0.055648 * x) - (0.204043 * y) + (1.057311 * z);
        return (b, g, r);
    }

    public static (double HueDeg, double Saturation, double Value) BgrToHsvNormalized(double b, double g, double r)
    {
        var vmax = Math.Max(r, Math.Max(g, b));
        var vmin = Math.Min(r, Math.Min(g, b));
        var diff = vmax - vmin;
        var s = vmax > 0.0 ? diff / vmax : 0.0;

        if (diff <= 0.0)
        {
            return (0.0, 0.0, vmax);
        }

        double h;
        if (vmax == r)
        {
            h = 60.0 * (g - b) / diff;
        }
        else if (vmax == g)
        {
            h = 120.0 + (60.0 * (b - r) / diff);
        }
        else
        {
            h = 240.0 + (60.0 * (r - g) / diff);
        }

        if (h < 0.0)
        {
            h += 360.0;
        }

        if (h >= 360.0)
        {
            h -= 360.0;
        }

        return (h, s, vmax);
    }

    public static (double B, double G, double R) HsvToBgrNormalized(double hDeg, double s, double v)
    {
        if (s <= 0.0)
        {
            return (v, v, v);
        }

        var h = hDeg % 360.0;
        if (h < 0.0)
        {
            h += 360.0;
        }

        var sector = h / 60.0;
        var idx = (int)Math.Floor(sector);
        var frac = sector - idx;

        var p = v * (1.0 - s);
        var q = v * (1.0 - (s * frac));
        var t = v * (1.0 - (s * (1.0 - frac)));

        return (idx % 6) switch
        {
            0 => (p, t, v),
            1 => (p, v, q),
            2 => (t, v, p),
            3 => (v, q, p),
            4 => (v, p, t),
            _ => (q, p, v)
        };
    }

    public static (double HueDeg, double Lightness, double Saturation) BgrToHlsNormalized(double b, double g, double r)
    {
        var vmax = Math.Max(r, Math.Max(g, b));
        var vmin = Math.Min(r, Math.Min(g, b));
        var diff = vmax - vmin;
        var l = 0.5 * (vmax + vmin);

        if (diff <= 0.0)
        {
            return (0.0, l, 0.0);
        }

        var s = l < 0.5
            ? diff / (vmax + vmin)
            : diff / (2.0 - vmax - vmin);

        double h;
        if (vmax == r)
        {
            h = 60.0 * (g - b) / diff;
        }
        else if (vmax == g)
        {
            h = 120.0 + (60.0 * (b - r) / diff);
        }
        else
        {
            h = 240.0 + (60.0 * (r - g) / diff);
        }

        if (h < 0.0)
        {
            h += 360.0;
        }

        if (h >= 360.0)
        {
            h -= 360.0;
        }

        return (h, l, s);
    }

    public static (double B, double G, double R) HlsToBgrNormalized(double hDeg, double l, double s)
    {
        if (s <= 0.0)
        {
            return (l, l, l);
        }

        var h = hDeg % 360.0;
        if (h < 0.0)
        {
            h += 360.0;
        }

        var p2 = l <= 0.5
            ? l * (1.0 + s)
            : l + s - (l * s);
        var p1 = (2.0 * l) - p2;

        var r = HueToRgbComponent(p1, p2, h + 120.0);
        var g = HueToRgbComponent(p1, p2, h);
        var b = HueToRgbComponent(p1, p2, h - 120.0);
        return (b, g, r);
    }

    public static (double L, double A, double B) BgrToCieLab(double b, double g, double r)
    {
        var rl = SrgbToLinear(Math.Clamp(r, 0.0, 1.0));
        var gl = SrgbToLinear(Math.Clamp(g, 0.0, 1.0));
        var bl = SrgbToLinear(Math.Clamp(b, 0.0, 1.0));

        var (x, y, z) = BgrToXyzLinear(bl, gl, rl);
        var xr = x / D65Xn;
        var yr = y / D65Yn;
        var zr = z / D65Zn;

        var fx = LabForwardF(xr);
        var fy = LabForwardF(yr);
        var fz = LabForwardF(zr);

        var l = yr > LabEpsilon ? (116.0 * Math.Cbrt(yr)) - 16.0 : 903.3 * yr;
        var a = 500.0 * (fx - fy);
        var bLab = 200.0 * (fy - fz);
        return (l, a, bLab);
    }

    public static (double B, double G, double R) CieLabToBgr(double l, double a, double bLab)
    {
        var fy = (l + 16.0) / 116.0;
        var fx = fy + (a / 500.0);
        var fz = fy - (bLab / 200.0);

        var x = D65Xn * LabInverseF(fx);
        var y = D65Yn * LabInverseF(fy);
        var z = D65Zn * LabInverseF(fz);

        var (bl, gl, rl) = XyzToBgrLinear(x, y, z);
        return (LinearToSrgb(bl), LinearToSrgb(gl), LinearToSrgb(rl));
    }

    private static double HueToRgbComponent(double p1, double p2, double hueDeg)
    {
        var h = hueDeg % 360.0;
        if (h < 0.0)
        {
            h += 360.0;
        }

        if (h < 60.0)
        {
            return p1 + ((p2 - p1) * h / 60.0);
        }

        if (h < 180.0)
        {
            return p2;
        }

        if (h < 240.0)
        {
            return p1 + ((p2 - p1) * (240.0 - h) / 60.0);
        }

        return p1;
    }

    private static double SrgbToLinear(double c) =>
        c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);

    private static double LinearToSrgb(double c)
    {
        var clamped = Math.Clamp(c, 0.0, 1.0);
        return clamped <= 0.0031308
            ? 12.92 * clamped
            : (1.055 * Math.Pow(clamped, 1.0 / 2.4)) - 0.055;
    }

    private static double LabForwardF(double t) =>
        t > LabEpsilon ? Math.Cbrt(t) : (LabLinearScale * t) + LabLinearOffset;

    private static double LabInverseF(double f) =>
        f > LabCbrtThreshold ? f * f * f : (f - LabLinearOffset) / LabLinearScale;

    private static byte ClampToByte(int value) =>
        (byte)Math.Clamp(value, byte.MinValue, byte.MaxValue);

    private static ushort ClampToUInt16(long value) =>
        (ushort)Math.Clamp(value, ushort.MinValue, ushort.MaxValue);

    private static bool TryValidateBufferDimensions(
        int bufferLength,
        int width,
        int height,
        int channels,
        out string error)
    {
        if (width <= 0 || height <= 0)
        {
            error = "图像宽度与高度必须大于 0。";
            return false;
        }

        var expected = (long)width * height * channels;
        if (expected > int.MaxValue || bufferLength != (int)expected)
        {
            error = $"像素缓冲区长度 ({bufferLength}) 与 width * height * channels ({width} * {height} * {channels}) 不匹配。";
            return false;
        }

        error = string.Empty;
        return true;
    }

    private static bool TryExtractConversionToken(string rawCode, out string token)
    {
        var trimmed = rawCode.Trim();
        var pipeIdx = trimmed.IndexOf('|');
        if (pipeIdx < 0)
        {
            token = trimmed;
            return token.Length > 0;
        }

        if (pipeIdx == 0)
        {
            token = string.Empty;
            return false;
        }

        var suffix = trimmed[(pipeIdx + 1)..].Trim();
        if (suffix.Length == 0 || suffix.Contains('|'))
        {
            token = string.Empty;
            return false;
        }

        token = trimmed[..pipeIdx].Trim();
        return token.Length > 0;
    }

    private static bool TryConvertExactIntegralDouble(double candidate, out int result)
    {
        if (double.IsFinite(candidate) &&
            candidate == Math.Truncate(candidate) &&
            candidate is >= int.MinValue and <= int.MaxValue)
        {
            result = (int)candidate;
            return true;
        }

        result = default;
        return false;
    }

    private static bool TryParseStrictIntegralString(string raw, out int result)
    {
        var trimmed = raw.Trim();
        if (int.TryParse(trimmed, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out result))
        {
            return true;
        }

        if (double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var asDouble) &&
            TryConvertExactIntegralDouble(asDouble, out result))
        {
            return true;
        }

        result = default;
        return false;
    }

    private static bool IsNullPayload(object? raw) =>
        raw is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined };

    private static string FormatRawValueForDiagnostic(object? raw) =>
        raw switch
        {
            null => "null",
            bool b => b ? "true" : "false",
            IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
            JsonElement je => je.ToString(),
            _ => raw.ToString() ?? string.Empty
        };

    private static bool TryValidateNoDuplicateParameters(Operator @operator, out string error)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var parameter in @operator.Parameters)
        {
            if (string.IsNullOrWhiteSpace(parameter.Name))
            {
                continue;
            }

            if (!seen.Add(parameter.Name))
            {
                error = $"Duplicate or case-conflicting parameter '{parameter.Name}' is not allowed.";
                return false;
            }
        }

        error = string.Empty;
        return true;
    }

    private static object? FindRawParameterValue(Operator @operator, string paramName) =>
        @operator.Parameters.FirstOrDefault(p => p.Name.Equals(paramName, StringComparison.OrdinalIgnoreCase))?.Value;
}

public sealed class ColorConversionImageContractProvider : IOperatorImageContractProvider
{
    private static readonly string[] AllowedDepths =
        [ColorConversionCore.DepthCv8U, ColorConversionCore.DepthCv16U, ColorConversionCore.DepthCv32F];

    private static readonly string[] RejectedDepths =
        ["CV_8S", "CV_16S", "CV_32S", "CV_64F"];

    public IReadOnlyList<ImageInputContract> GetContracts(
        OperatorType operatorType,
        IReadOnlyList<string> imageInputPorts,
        OperatorLifecycle lifecycle)
    {
        var variants = new List<ImageContractVariant>(28);
        foreach (var depth in AllowedDepths)
        {
            foreach (var ch in new[] { 1, 3, 4 })
            {
                var condition = depth == ColorConversionCore.DepthCv16U
                    ? "Admitted when actual source channel count matches ConversionCode (C1 for GRAY2BGR; C4 for BGRA2BGR/RGBA2BGR/BGRA2GRAY/RGBA2GRAY; C3 for remaining modes) and ConversionCode belongs to linear/channel/grayscale/YUV/XYZ spaces; nonlinear perceptual spaces (BGR2HSV/HSV2BGR/BGR2Lab/Lab2BGR/BGR2HLS/HLS2BGR) restrict runtime depth to CV_8U and CV_32F and fail closed with IMAGE_MODE_DEPTH_UNSUPPORTED on CV_16U."
                    : "Admitted when actual source channel count matches ConversionCode (C1 for GRAY2BGR; C4 for BGRA2BGR/RGBA2BGR/BGRA2GRAY/RGBA2GRAY; C3 for remaining modes) with native bit-depth color space transformation.";

                var failureCode = depth switch
                {
                    ColorConversionCore.DepthCv32F => ColorConversionCore.FailureCodeNonFiniteInput,
                    ColorConversionCore.DepthCv16U => ColorConversionCore.FailureCodeModeDepthUnsupported,
                    _ => ColorConversionCore.FailureCodeChannelMismatch
                };

                variants.Add(new ImageContractVariant(
                    "Default",
                    depth,
                    ch,
                    condition,
                    ImageContractAdmission.Allowed,
                    ImageContractVerification.VerifiedSupport,
                    "None; direct native bit-depth color space mapping via OpenCV CvtColor without implicit depth downsampling or dynamic-range stretching.",
                    "Preserves admitted source bit depth (CV_8U, CV_16U for linear/channel/grayscale/YUV/XYZ conversions, or CV_32F) with target space channel count (C1, C3, or C4).",
                    "Native OpenCV CvtColor numeric domain (CV_8U: 0..255 with Hue 0..180 and CIE Lab byte offset; CV_16U: 0..65535 for linear/channel/grayscale/YUV/XYZ modes; CV_32F: nominal 0..1 RGB/BGR domain with Hue 0..360 deg and CIE L* 0..100).",
                    depth == ColorConversionCore.DepthCv32F
                        ? ImageContractInputValuePolicy.RejectNonFinite
                        : ImageContractInputValuePolicy.Any,
                    failureCode,
                    "E2_OPERATOR_AND_PACKAGE_TESTS"));
            }

            variants.Add(CreateRejected(
                depth,
                2,
                "Unsupported 2-channel image layout; ColorConversion requires 1-channel grayscale, 3-channel color, or 4-channel color-with-alpha matching ConversionCode.",
                ColorConversionCore.FailureCodeChannelsUnsupported));
        }

        foreach (var depth in RejectedDepths)
        {
            foreach (var ch in new[] { 1, 2, 3, 4 })
            {
                variants.Add(CreateRejected(
                    depth,
                    ch,
                    "Signed integer (CV_8S/CV_16S/CV_32S) and 64-bit floating-point (CV_64F) depths are unsupported by OpenCV CvtColor and fail closed.",
                    ColorConversionCore.FailureCodeDepthUnsupported));
            }
        }

        return imageInputPorts.Select(port => new ImageInputContract(
            port,
            AllowedDepths,
            [1, 3, 4],
            AllowedDepths,
            "Exact support is declared for CV_8U, CV_16U, and CV_32F 1/3/4-channel images matching the selected ConversionCode; HSV/Lab/HLS conversions enforce CV_8U or CV_32F at runtime.",
            "None; ColorConversion maps pixels directly at native bit depth without implicit bit-depth quantization or dynamic-range normalization.",
            "Preserves admitted input bit depth with output channel count determined by the target color space (1, 3, or 4 channels).",
            "Native OpenCV CvtColor numeric domain per bit depth and color space without implicit intensity stretching.",
            variants,
            "RejectNaNAndInfinityForFloatingVariants",
            ColorConversionCore.FailureCodeDepthUnsupported,
            OperatorImageContractResolver.ContractVersion)).ToArray();
    }

    private static ImageContractVariant CreateRejected(
        string depth,
        int channels,
        string condition,
        string failureCode) =>
        new(
            "Default",
            depth,
            channels,
            condition,
            ImageContractAdmission.Rejected,
            ImageContractVerification.VerifiedRejection,
            "None",
            "No output; rejected before color space conversion.",
            "Not applicable.",
            ImageContractInputValuePolicy.Any,
            failureCode,
            "E2_OPERATOR_AND_PACKAGE_TESTS");
}
