using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Calibration;

namespace ClearVision.Product.Infrastructure.Operators;

internal readonly record struct FisheyeUndistortParameters(bool UseLut, int LutCacheSize, double Balance, double NewImageSizeFactor);

/// <summary>
/// 鱼眼去畸变纯托管核心逻辑（零 OpenCV 原生依赖）：
/// 负责文化无关严格参数解析、Kannala-Brandt 鱼眼标定契约核验、输出尺寸计算及全精度 LUT 缓存键构建。
/// </summary>
internal static class FisheyeUndistortCore
{
    internal const bool DefaultUseLut = true;
    internal const int DefaultLutCacheSize = 10, MinLutCacheSize = 1, MaxLutCacheSize = 100;
    internal const double DefaultBalance = 0.0, MinBalance = 0.0, MaxBalance = 1.0;
    internal const double DefaultNewImageSizeFactor = 1.0, MinNewImageSizeFactor = 0.1, MaxNewImageSizeFactor = 2.0;
    internal const int KannalaBrandtCoefficientCount = 4;
    internal const int MaxOutputDimension = 32767;
    internal const long MaxOutputPixels = 256L * 1024L * 1024L;
    internal const string ImagePortName = "Image";
    internal const string CalibrationDataPortName = "CalibrationData";

    private static readonly DistortionModelV2[] AllowedDistortionModels = [DistortionModelV2.KannalaBrandt];

    internal static ValidationResult ValidateParameters(Operator @operator) =>
        TryParseParameters(@operator, out _, out var error) ? ValidationResult.Valid() : ValidationResult.Invalid(error);

    public static bool TryNormalizeInputPorts(Dictionary<string, object>? inputs, out string error)
    {
        error = string.Empty;
        if (inputs is null)
            return true;

        return TryNormalizeSingleDeclaredPort(inputs, ImagePortName, out error)
            && TryNormalizeSingleDeclaredPort(inputs, CalibrationDataPortName, out error);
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

    internal static bool TryParseParameters(Operator @operator, out FisheyeUndistortParameters parameters, out string error)
    {
        parameters = default;
        if (!TryReadStrictBoolParam(@operator, "UseLut", DefaultUseLut, out var useLut))
            return Fail("UseLut must be a valid boolean.", out error);
        if (!TryReadStrictDoubleParam(@operator, "Balance", DefaultBalance, out var balance) || balance < MinBalance || balance > MaxBalance)
            return Fail("Balance must be between 0.0 and 1.0.", out error);
        if (!TryReadStrictDoubleParam(@operator, "NewImageSizeFactor", DefaultNewImageSizeFactor, out var sizeFactor) ||
            sizeFactor < MinNewImageSizeFactor || sizeFactor > MaxNewImageSizeFactor)
            return Fail("NewImageSizeFactor must be between 0.1 and 2.0.", out error);

        var lutCacheSize = DefaultLutCacheSize;
        if (useLut && (!TryReadStrictIntParam(@operator, "LutCacheSize", DefaultLutCacheSize, out lutCacheSize) ||
                       lutCacheSize < MinLutCacheSize || lutCacheSize > MaxLutCacheSize))
            return Fail("LutCacheSize must be between 1 and 100.", out error);

        parameters = new FisheyeUndistortParameters(useLut, lutCacheSize, balance, sizeFactor);
        error = string.Empty;
        return true;
    }

    internal static bool TryResolveCalibrationData(Operator @operator, Dictionary<string, object>? inputs, out string? calibrationData, out string error)
    {
        if (inputs != null && inputs.TryGetValue(CalibrationDataPortName, out var portObj) && portObj != null)
        {
            string? portText;
            if (portObj is string s)
            {
                portText = s;
            }
            else if (portObj is JsonElement { ValueKind: JsonValueKind.String } je)
            {
                portText = je.GetString();
            }
            else if (portObj is JsonElement { ValueKind: JsonValueKind.Null })
            {
                portText = null;
            }
            else
            {
                calibrationData = null;
                return Fail("CalibrationData input port must be a JSON string.", out error);
            }

            if (!string.IsNullOrWhiteSpace(portText))
            {
                calibrationData = portText;
                error = string.Empty;
                return true;
            }
        }

        var rawInline = FindParameter(@operator, CalibrationDataPortName)?.Value;
        string? inlineText;
        switch (rawInline)
        {
            case null or JsonElement { ValueKind: JsonValueKind.Null }:
                inlineText = null;
                break;
            case string s:
                inlineText = s;
                break;
            case JsonElement { ValueKind: JsonValueKind.String } je:
                inlineText = je.GetString();
                break;
            default:
                calibrationData = null;
                return Fail("CalibrationData must be a JSON string.", out error);
        }

        if (!string.IsNullOrWhiteSpace(inlineText))
        {
            calibrationData = inlineText;
            error = string.Empty;
            return true;
        }

        calibrationData = null;
        return Fail("Calibration data is required.", out error);
    }

    internal static bool TryValidateFisheyeCalibrationJson(string? calibrationData, out CalibrationBundleV2 bundle, out string error)
    {
        bundle = new CalibrationBundleV2();
        if (!CalibrationBundleV2Json.TryDeserialize(calibrationData ?? string.Empty, out var parsed, out error) ||
            !TryValidateFisheyeBundle(parsed, out error))
            return false;

        bundle = parsed;
        return true;
    }

    internal static bool TryValidateFisheyeBundle(CalibrationBundleV2? bundle, out string error)
    {
        if (bundle == null) return Fail("Calibration bundle is required.", out error);
        if (!CalibrationBundleV2Json.TryValidateBase(bundle, out error)) return false;
        if (bundle.CalibrationKind != CalibrationKindV2.FisheyeIntrinsics)
            return Fail($"CalibrationKind mismatch. Expected {CalibrationKindV2.FisheyeIntrinsics}, actual {bundle.CalibrationKind}.", out error);
        if (!CalibrationBundleV2Json.TryRequireAccepted(bundle, out error)) return false;
        if (!double.IsFinite(bundle.Quality.MeanError) || !double.IsFinite(bundle.Quality.MaxError) ||
            bundle.Quality.MeanError < 0.0 || bundle.Quality.MaxError < 0.0)
            return Fail("Calibration quality metrics MeanError/MaxError must be non-negative finite numbers.", out error);
        if (bundle.ImageSize == null || bundle.ImageSize.Width <= 0 || bundle.ImageSize.Height <= 0)
            return Fail("ImageSize is required and must be positive.", out error);

        return CalibrationBundleV2Json.TryRequireIntrinsics(bundle, AllowedDistortionModels, out var intrinsics, out var distortion, out error)
            && TryValidateCameraMatrix(intrinsics.CameraMatrix, out error)
            && TryValidateKannalaBrandtDistortion(distortion, out error);
    }

    internal static bool TryValidateCameraMatrix(double[][]? cameraMatrix, out string error)
    {
        if (cameraMatrix == null || !CalibrationBundleV2Json.HasMatrix(cameraMatrix, 3, 3))
            return Fail("CameraMatrix must be 3x3.", out error);
        if (!CalibrationBundleV2Helpers.IsFiniteMatrix(cameraMatrix))
            return Fail("CameraMatrix contains non-finite values.", out error);

        var (fx, skew, k10, fy) = (cameraMatrix[0][0], cameraMatrix[0][1], cameraMatrix[1][0], cameraMatrix[1][1]);
        if (fx <= 0.0 || fy <= 0.0 || !double.IsFinite(1.0 / fx) || !double.IsFinite(1.0 / fy))
            return Fail("CameraMatrix focal lengths fx/fy must be positive and invertible.", out error);
        if (Math.Abs(cameraMatrix[2][0]) >= 1e-9 || Math.Abs(cameraMatrix[2][1]) >= 1e-9 || Math.Abs(cameraMatrix[2][2] - 1.0) >= 1e-9)
            return Fail("CameraMatrix last row must be [0, 0, 1].", out error);

        var det2x2 = (fx * fy) - (skew * k10);
        if (Math.Abs(k10) >= 1e-9 || !double.IsFinite(det2x2) || det2x2 <= 1e-12)
            return Fail("CameraMatrix must be upper-triangular and non-singular.", out error);

        error = string.Empty;
        return true;
    }

    internal static bool TryValidateKannalaBrandtDistortion(CalibrationDistortionV2? distortion, out string error)
    {
        if (distortion == null) return Fail("Distortion is required.", out error);
        if (distortion.Model != DistortionModelV2.KannalaBrandt)
            return Fail($"[{CalibrationBundleV2Json.UnsupportedDistortionModelErrorCode}] 不支持的畸变模型：{distortion.Model}。", out error);
        if (distortion.Coefficients == null || distortion.Coefficients.Length != KannalaBrandtCoefficientCount)
            return Fail("KannalaBrandt requires exactly 4 distortion coefficients.", out error);
        if (!CalibrationBundleV2Helpers.IsFiniteVector(distortion.Coefficients))
            return Fail("Distortion coefficients contain non-finite values.", out error);

        error = string.Empty;
        return true;
    }

    internal static bool TryValidateInputImageSize(int calWidth, int calHeight, int srcWidth, int srcHeight, out string error)
    {
        if (srcWidth <= 0 || srcHeight <= 0) return Fail("Input image dimensions must be positive.", out error);
        if (srcWidth != calWidth || srcHeight != calHeight)
            return Fail($"Runtime image size {srcWidth}x{srcHeight} does not match calibration image size {calWidth}x{calHeight}.", out error);

        error = string.Empty;
        return true;
    }

    internal static bool TryComputeOutputSize(int srcWidth, int srcHeight, double newImageSizeFactor, out int outputWidth, out int outputHeight, out string error)
    {
        (outputWidth, outputHeight) = (0, 0);
        if (srcWidth <= 0 || srcHeight <= 0) return Fail("Input image dimensions must be positive.", out error);
        if (!double.IsFinite(newImageSizeFactor) || newImageSizeFactor < MinNewImageSizeFactor || newImageSizeFactor > MaxNewImageSizeFactor)
            return Fail("NewImageSizeFactor must be between 0.1 and 2.0.", out error);

        var roundedW = Math.Round(srcWidth * newImageSizeFactor, MidpointRounding.AwayFromZero);
        var roundedH = Math.Round(srcHeight * newImageSizeFactor, MidpointRounding.AwayFromZero);
        if (!double.IsFinite(roundedW) || !double.IsFinite(roundedH) ||
            roundedW < 1.0 || roundedH < 1.0 || roundedW > int.MaxValue || roundedH > int.MaxValue)
            return Fail($"Computed output image size ({roundedW}x{roundedH}) must be positive.", out error);

        if (roundedW > MaxOutputDimension || roundedH > MaxOutputDimension || (roundedW * roundedH) > MaxOutputPixels)
            return Fail($"Computed output image size ({roundedW}x{roundedH}) exceeds maximum supported dimensions ({MaxOutputDimension}) or pixel count ({MaxOutputPixels}).", out error);

        (outputWidth, outputHeight, error) = ((int)roundedW, (int)roundedH, string.Empty);
        return true;
    }

    internal static string BuildLutCacheKey(
        double[][] cameraMatrix, double[] distCoeffs,
        int inputWidth, int inputHeight, int outputWidth, int outputHeight,
        double balance, double newImageSizeFactor)
    {
        ArgumentNullException.ThrowIfNull(cameraMatrix);
        ArgumentNullException.ThrowIfNull(distCoeffs);
        var kText = string.Join(",", cameraMatrix.SelectMany(static row => row.Select(FormatExact)));
        var dText = string.Join(",", distCoeffs.Select(FormatExact));
        return string.Create(
            CultureInfo.InvariantCulture,
            $"undistort-fisheye-v2|in={inputWidth}x{inputHeight}|out={outputWidth}x{outputHeight}|b={FormatExact(balance)}|s={FormatExact(newImageSizeFactor)}|K={kText}|D={dText}");
    }

    internal static bool TryReadStrictBoolParam(Operator @operator, string paramName, bool defaultValue, out bool value)
    {
        value = defaultValue;
        var raw = FindParameter(@operator, paramName)?.Value;
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null }) return true;
        if (raw is bool b) { value = b; return true; }
        if (raw is JsonElement { ValueKind: JsonValueKind.True or JsonValueKind.False } jb) { value = jb.GetBoolean(); return true; }
        var text = raw is string s ? s : raw is JsonElement { ValueKind: JsonValueKind.String } js ? js.GetString() : null;
        return text != null && bool.TryParse(text.Trim(), out value);
    }

    internal static bool TryReadStrictIntParam(Operator @operator, string paramName, int defaultValue, out int value)
    {
        value = defaultValue;
        var raw = FindParameter(@operator, paramName)?.Value;
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null }) return true;
        if (raw is int i) { value = i; return true; }
        if (raw is long l and >= int.MinValue and <= int.MaxValue) { value = (int)l; return true; }
        if (raw is JsonElement { ValueKind: JsonValueKind.Number } jn && jn.TryGetInt32(out value)) return true;
        var text = raw is string s ? s : raw is JsonElement { ValueKind: JsonValueKind.String } js ? js.GetString() : null;
        return text != null && int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    }

    internal static bool TryReadStrictDoubleParam(Operator @operator, string paramName, double defaultValue, out double value)
    {
        value = defaultValue;
        var raw = FindParameter(@operator, paramName)?.Value;
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null }) return true;

        double candidate;
        switch (raw)
        {
            case double d: candidate = d; break;
            case float f: candidate = f; break;
            case int i: candidate = i; break;
            case long l: candidate = l; break;
            case decimal dec: candidate = (double)dec; break;
            case JsonElement { ValueKind: JsonValueKind.Number } jn when jn.TryGetDouble(out var jd): candidate = jd; break;
            case string s when double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var sd): candidate = sd; break;
            case JsonElement { ValueKind: JsonValueKind.String } js when
                double.TryParse(js.GetString()?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var jsd): candidate = jsd; break;
            default: value = default; return false;
        }

        if (!double.IsFinite(candidate)) { value = default; return false; }
        value = NormalizeZero(candidate);
        return true;
    }

    private static Parameter? FindParameter(Operator @operator, string paramName) =>
        @operator.Parameters.FirstOrDefault(p => p.Name.Equals(paramName, StringComparison.OrdinalIgnoreCase));

    private static bool Fail(string message, out string error) { error = message; return false; }
    private static double NormalizeZero(double value) => value == 0.0 ? 0.0 : value;
    private static string FormatExact(double value) => NormalizeZero(value).ToString("G17", CultureInfo.InvariantCulture);
}

public sealed class FisheyeUndistortImageContractProvider : IOperatorImageContractProvider
{
    private static readonly string[] AdmittedDepths = ["CV_8U", "CV_16U", "CV_16S", "CV_32F", "CV_64F"];
    private static readonly string[] RejectedDepths = ["CV_8S", "CV_32S"];
    private static readonly int[] AdmittedChannels = [1, 3, 4];

    public IReadOnlyList<ImageInputContract> GetContracts(
        OperatorType operatorType,
        IReadOnlyList<string> imageInputPorts,
        OperatorLifecycle lifecycle)
    {
        var ports = imageInputPorts is { Count: > 0 } ? imageInputPorts : [FisheyeUndistortCore.ImagePortName];
        var variants = new List<ImageContractVariant>(28);
        variants.AddRange(ImageContractVariantFactory.Allowed(
            "Default",
            AdmittedDepths,
            AdmittedChannels,
            "Cv2.Remap linear interpolation resamples 1/3/4-channel fisheye images natively while preserving depth and channel count.",
            static (_, _) => ImageContractVerification.VerifiedSupport,
            "None",
            "Preserve admitted input depth and channel count.",
            "Preserve the admitted source numeric domain without implicit depth scaling; out-of-bounds pixels fill with constant zero.",
            "E2_EXECUTABLE_PROBE",
            failureCode: "IMAGE_NONFINITE_INPUT",
            inputValuePolicy: static depth => depth is "CV_32F" or "CV_64F"
                ? ImageContractInputValuePolicy.RejectNonFinite
                : ImageContractInputValuePolicy.Any));
        variants.AddRange(ImageContractVariantFactory.Rejected(
            "Default",
            AdmittedDepths,
            [2],
            "Unsupported 2-channel image layout for fisheye undistort remap.",
            "IMAGE_CHANNELS_UNSUPPORTED",
            "E2_EXECUTABLE_PROBE"));
        variants.AddRange(ImageContractVariantFactory.Rejected(
            "Default",
            RejectedDepths,
            [1, 2, 3, 4],
            "Cv2.Remap linear interpolation does not admit CV_8S or CV_32S depths.",
            "IMAGE_DEPTH_UNSUPPORTED",
            "E2_EXECUTABLE_PROBE"));

        return ports.Select(port => new ImageInputContract(
            port,
            AdmittedDepths,
            AdmittedChannels,
            AdmittedDepths,
            "Admits native OpenCvSharp Remap depths (CV_8U, CV_16U, CV_16S, CV_32F, CV_64F) for 1, 3 and 4 channels.",
            "None",
            "Preserve admitted input depth and channel count.",
            "Preserve the admitted source numeric domain without implicit depth scaling; out-of-bounds pixels fill with constant zero.",
            variants,
            "RejectNaNAndInfinityForFloatingVariants",
            "IMAGE_DEPTH_UNSUPPORTED",
            OperatorImageContractResolver.ContractVersion)).ToArray();
    }
}
