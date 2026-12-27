using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Calibration;

namespace ClearVision.Product.Infrastructure.Operators;

internal readonly record struct UndistortParameters(bool UseLut, int LutCacheSize, string? InlineCalibrationData);

/// <summary>
/// 针孔相机去畸变纯托管核心逻辑（零 OpenCV 原生依赖）：
/// 负责文化无关严格参数解析、针孔标定包契约核验、尺寸一致性校验、运行时质量监控字典生成及全精度 round-trip LUT 缓存键构建。
/// </summary>
internal static class UndistortCore
{
    internal const string DefaultCalibrationData = "";
    internal const bool DefaultUseLut = true;
    internal const int DefaultLutCacheSize = 16, MinLutCacheSize = 1, MaxLutCacheSize = 100;
    private const double NearZeroTolerance = 1e-9;
    private const double MinMatrixDeterminant = 1e-12;

    private static readonly DistortionModelV2[] AllowedDistortionModels =
    [
        DistortionModelV2.BrownConrady,
        DistortionModelV2.None
    ];

    private static readonly HashSet<int> AllowedBrownConradyLengths = [0, 4, 5, 8, 12, 14];

    internal static ValidationResult ValidateParameters(Operator @operator)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        return TryParseParameters(@operator, out _, out var error, validateInlineCalibration: true)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);
    }

    internal static bool TryParseParameters(
        Operator @operator,
        out UndistortParameters parameters,
        out string error,
        bool validateInlineCalibration = true)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        parameters = default;

        if (!TryReadStrictBoolParam(@operator, "UseLut", DefaultUseLut, out var useLut))
            return Fail("UseLut must be a valid boolean.", out error);

        var lutCacheSize = DefaultLutCacheSize;
        if (useLut && (!TryReadStrictIntParam(@operator, "LutCacheSize", DefaultLutCacheSize, out lutCacheSize) ||
                       lutCacheSize < MinLutCacheSize || lutCacheSize > MaxLutCacheSize))
            return Fail($"LutCacheSize must be an integer between {MinLutCacheSize} and {MaxLutCacheSize}.", out error);

        if (!TryReadOptionalStringParam(@operator, "CalibrationData", out var inlineCalibration, out error))
            return false;

        var normalizedInline = string.IsNullOrWhiteSpace(inlineCalibration) ? null : inlineCalibration;
        if (validateInlineCalibration && normalizedInline != null &&
            !TryValidatePinholeCalibrationJson(normalizedInline, out _, out var calError))
            return Fail($"Invalid CalibrationBundleV2 for Undistort: {calError}", out error);

        parameters = new UndistortParameters(useLut, lutCacheSize, normalizedInline);
        error = string.Empty;
        return true;
    }

    internal static bool TryResolveCalibrationData(
        Operator @operator,
        Dictionary<string, object>? inputs,
        out string? calibrationData,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);

        if (inputs != null && inputs.TryGetValue("CalibrationData", out var portObj) && portObj != null)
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

        if (!TryReadOptionalStringParam(@operator, "CalibrationData", out var inlineText, out error))
        {
            calibrationData = null;
            return false;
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

    internal static bool TryValidatePinholeCalibrationJson(
        string? calibrationData,
        out CalibrationBundleV2 bundle,
        out string error)
    {
        bundle = new CalibrationBundleV2();
        if (!CalibrationBundleV2Json.TryDeserialize(calibrationData ?? string.Empty, out var parsed, out error) ||
            !TryValidatePinholeBundle(parsed, out error))
            return false;

        bundle = parsed;
        return true;
    }

    internal static bool TryValidatePinholeBundle(CalibrationBundleV2? bundle, out string error)
    {
        if (bundle == null) return Fail("Calibration bundle is required.", out error);
        if (!CalibrationBundleV2Json.TryValidateBase(bundle, out error)) return false;
        if (bundle.CalibrationKind != CalibrationKindV2.CameraIntrinsics)
            return Fail($"CalibrationKind mismatch. Expected {CalibrationKindV2.CameraIntrinsics}, actual {bundle.CalibrationKind}.", out error);
        if (!CalibrationBundleV2Json.TryRequireAccepted(bundle, out error)) return false;
        if (!double.IsFinite(bundle.Quality.MeanError) || !double.IsFinite(bundle.Quality.MaxError) ||
            bundle.Quality.MeanError < 0.0 || bundle.Quality.MaxError < 0.0)
            return Fail("Calibration quality metrics MeanError/MaxError must be non-negative finite numbers.", out error);
        if (bundle.ImageSize == null || bundle.ImageSize.Width <= 0 || bundle.ImageSize.Height <= 0)
            return Fail("ImageSize is required and must be positive.", out error);

        return CalibrationBundleV2Json.TryRequireIntrinsics(bundle, AllowedDistortionModels, out var intrinsics, out var distortion, out error)
            && TryValidateCameraMatrix(intrinsics.CameraMatrix, out error)
            && TryValidatePinholeDistortion(distortion, out error);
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
        if (Math.Abs(cameraMatrix[2][0]) >= NearZeroTolerance ||
            Math.Abs(cameraMatrix[2][1]) >= NearZeroTolerance ||
            Math.Abs(cameraMatrix[2][2] - 1.0) >= NearZeroTolerance)
            return Fail("CameraMatrix last row must be [0, 0, 1].", out error);

        var det2x2 = (fx * fy) - (skew * k10);
        if (Math.Abs(k10) >= NearZeroTolerance || !double.IsFinite(det2x2) || det2x2 <= MinMatrixDeterminant)
            return Fail("CameraMatrix must be upper-triangular and non-singular.", out error);

        error = string.Empty;
        return true;
    }

    internal static bool TryValidatePinholeDistortion(CalibrationDistortionV2? distortion, out string error)
    {
        if (distortion == null) return Fail("Distortion is required.", out error);
        if (distortion.Coefficients == null) return Fail("Distortion coefficients are required.", out error);
        if (!CalibrationBundleV2Helpers.IsFiniteVector(distortion.Coefficients))
            return Fail("Distortion coefficients contain non-finite values.", out error);

        switch (distortion.Model)
        {
            case DistortionModelV2.BrownConrady:
                if (!AllowedBrownConradyLengths.Contains(distortion.Coefficients.Length))
                    return Fail("BrownConrady supports distortion coefficient lengths: 0, 4, 5, 8, 12, 14.", out error);
                break;
            case DistortionModelV2.None:
                if (distortion.Coefficients.Any(static c => Math.Abs(c) >= NearZeroTolerance))
                    return Fail("Distortion model None requires empty or near-zero coefficients.", out error);
                break;
            default:
                return Fail($"[{CalibrationBundleV2Json.UnsupportedDistortionModelErrorCode}] 不支持的畸变模型：{distortion.Model}。", out error);
        }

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

    internal static string BuildLutCacheKey(
        double[][] cameraMatrix,
        double[] distCoeffs,
        int imageWidth,
        int imageHeight,
        DistortionModelV2 distortionModel = DistortionModelV2.BrownConrady)
    {
        ArgumentNullException.ThrowIfNull(cameraMatrix);
        ArgumentNullException.ThrowIfNull(distCoeffs);
        var effectiveCoeffs = distortionModel == DistortionModelV2.None ? Array.Empty<double>() : distCoeffs;
        var kText = string.Join(",", cameraMatrix.SelectMany(static row => row.Select(FormatRoundTrip)));
        var dText = string.Join(",", effectiveCoeffs.Select(FormatRoundTrip));
        return string.Create(
            CultureInfo.InvariantCulture,
            $"undistort-pinhole-v2|size={imageWidth}x{imageHeight}|m={distortionModel}|K={kText}|D={dText}");
    }

    internal static Dictionary<string, object> BuildRuntimeMonitoringOutput(IntrinsicsRuntimeQualityAssessment assessment)
    {
        ArgumentNullException.ThrowIfNull(assessment);
        return new Dictionary<string, object>
        {
            ["CalibrationMeanError"] = assessment.BaselineMeanError,
            ["CalibrationMaxError"] = assessment.BaselineMaxError,
            ["RuntimeQualityGatePassed"] = assessment.GatePassed,
            ["RuntimeQualityGateStatus"] = assessment.Status,
            ["RuntimeDriftRisk"] = assessment.DriftRisk,
            ["RuntimeQualityGateSummary"] = assessment.Summary,
            ["RuntimeQualitySignals"] = assessment.Signals.ToArray(),
            ["RuntimeQualityMeanThresholdUsage"] = assessment.MeanThresholdUsage,
            ["RuntimeQualityMaxThresholdUsage"] = assessment.MaxThresholdUsage,
            ["RuntimeQualityWorstThresholdUsage"] = assessment.WorstThresholdUsage,
            ["RuntimeQualityGateThresholds"] = new Dictionary<string, double>
            {
                ["MeanWarning"] = assessment.MeanWarningThreshold,
                ["MeanFailure"] = assessment.MeanFailureThreshold,
                ["MaxWarning"] = assessment.MaxWarningThreshold,
                ["MaxFailure"] = assessment.MaxFailureThreshold
            },
            ["RuntimeQualityMonitoringMode"] = "heuristic-baseline-only"
        };
    }

    internal static bool TryReadStrictBoolParam(Operator @operator, string paramName, bool defaultValue, out bool value)
    {
        value = defaultValue;
        var raw = FindParameter(@operator, paramName)?.Value;
        return raw is null or JsonElement { ValueKind: JsonValueKind.Null } || TryParseStrictBool(raw, out value);
    }

    internal static bool TryReadStrictIntParam(Operator @operator, string paramName, int defaultValue, out int value)
    {
        value = defaultValue;
        var raw = FindParameter(@operator, paramName)?.Value;
        return raw is null or JsonElement { ValueKind: JsonValueKind.Null } || TryParseStrictInt(raw, out value);
    }

    internal static bool TryParseStrictBool(object? raw, out bool value)
    {
        value = false;
        if (raw is bool b) { value = b; return true; }
        if (raw is JsonElement { ValueKind: JsonValueKind.True or JsonValueKind.False } jb) { value = jb.GetBoolean(); return true; }
        var text = raw is string s ? s : raw is JsonElement { ValueKind: JsonValueKind.String } js ? js.GetString() : null;
        return text != null && bool.TryParse(text.Trim(), out value);
    }

    internal static bool TryParseStrictInt(object? raw, out int value)
    {
        value = 0;
        switch (raw)
        {
            case int i: value = i; return true;
            case short s: value = s; return true;
            case ushort us: value = us; return true;
            case byte b: value = b; return true;
            case sbyte sb: value = sb; return true;
            case long l and >= int.MinValue and <= int.MaxValue: value = (int)l; return true;
            case uint ui and <= int.MaxValue: value = (int)ui; return true;
            case ulong ul and <= int.MaxValue: value = (int)ul; return true;
            case double d when double.IsFinite(d) && d is >= int.MinValue and <= int.MaxValue && d == Math.Truncate(d): value = (int)d; return true;
            case float f when float.IsFinite(f) && f is >= int.MinValue and <= int.MaxValue && f == MathF.Truncate(f): value = (int)f; return true;
            case decimal dec when dec is >= int.MinValue and <= int.MaxValue && dec == decimal.Truncate(dec): value = (int)dec; return true;
            case JsonElement { ValueKind: JsonValueKind.Number } jn:
                if (jn.TryGetInt32(out value)) return true;
                if (jn.TryGetDouble(out var jd) && double.IsFinite(jd) && jd is >= int.MinValue and <= int.MaxValue && jd == Math.Truncate(jd))
                {
                    value = (int)jd;
                    return true;
                }
                return false;
            case string str: return TryParseStrictIntString(str, out value);
            case JsonElement { ValueKind: JsonValueKind.String } js: return TryParseStrictIntString(js.GetString(), out value);
            default: return false;
        }
    }

    private static bool TryParseStrictIntString(string? text, out int value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var trimmed = text.Trim();
        return (!double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedDouble) || double.IsFinite(parsedDouble))
            && int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    }

    private static bool TryReadOptionalStringParam(Operator @operator, string paramName, out string? value, out string error)
    {
        error = string.Empty;
        var raw = FindParameter(@operator, paramName)?.Value;
        switch (raw)
        {
            case null or JsonElement { ValueKind: JsonValueKind.Null }:
                value = null;
                return true;
            case string s:
                value = s;
                return true;
            case JsonElement { ValueKind: JsonValueKind.String } js:
                value = js.GetString();
                return true;
            default:
                value = null;
                return Fail($"{paramName} must be a JSON string.", out error);
        }
    }

    private static Parameter? FindParameter(Operator @operator, string paramName) =>
        @operator.Parameters.FirstOrDefault(p => p.Name.Equals(paramName, StringComparison.OrdinalIgnoreCase));

    private static bool Fail(string message, out string error) { error = message; return false; }
    private static double NormalizeZero(double value) => value == 0.0 ? 0.0 : value;
    private static string FormatRoundTrip(double value) => NormalizeZero(value).ToString("R", CultureInfo.InvariantCulture);
}

public sealed class UndistortImageContractProvider : IOperatorImageContractProvider
{
    private static readonly string[] AdmittedDepths = ["CV_8U", "CV_16U", "CV_16S", "CV_32F", "CV_64F"];
    private static readonly string[] RejectedDepths = ["CV_8S", "CV_32S"];
    private static readonly int[] AdmittedChannels = [1, 3, 4];

    public IReadOnlyList<ImageInputContract> GetContracts(
        OperatorType operatorType,
        IReadOnlyList<string> imageInputPorts,
        OperatorLifecycle lifecycle)
    {
        var variants = new List<ImageContractVariant>(28);
        variants.AddRange(ImageContractVariantFactory.Allowed(
            "Default",
            AdmittedDepths,
            AdmittedChannels,
            "Cv2.Remap linear interpolation resamples 1/3/4-channel pinhole images natively while preserving depth and channel count.",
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
            "Unsupported 2-channel image layout for pinhole undistort remap.",
            "IMAGE_CHANNELS_UNSUPPORTED",
            "E2_EXECUTABLE_PROBE"));
        variants.AddRange(ImageContractVariantFactory.Rejected(
            "Default",
            RejectedDepths,
            [1, 2, 3, 4],
            "Cv2.Remap linear interpolation does not admit CV_8S or CV_32S depths.",
            "IMAGE_DEPTH_UNSUPPORTED",
            "E2_EXECUTABLE_PROBE"));

        return imageInputPorts.Select(port => new ImageInputContract(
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
