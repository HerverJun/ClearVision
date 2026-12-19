using System.Collections;
using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Calibration;

namespace ClearVision.Product.Infrastructure.Operators;

internal enum TranslationRotationCalibrationSolveMethod
{
    SimilarityLeastSquares = 0,
    RigidSvd = 1
}

internal enum TranslationRotationCalibrationRobustMode
{
    None = 0,
    Ransac = 1,
    Huber = 2
}

internal sealed record TranslationRotationCalibrationPoint(
    int OriginalIndex,
    double ImageX,
    double ImageY,
    double RobotX,
    double RobotY,
    double? AngleDeg);

internal sealed record TranslationRotationCalibrationParseDiagnostics(
    int InputCount,
    IReadOnlyList<string> Issues,
    bool HasMalformedAngle = false);

internal readonly record struct TranslationRotationCalibrationAngleConstraint(
    bool HasConstraint,
    double RotationDeg,
    double MaxDeviationDeg)
{
    public static TranslationRotationCalibrationAngleConstraint None => new(false, 0.0, 0.0);
}

internal sealed record TranslationRotationCalibrationAngleResolution(
    TranslationRotationCalibrationAngleConstraint Constraint,
    IReadOnlyList<int> EligiblePositions,
    IReadOnlyList<int> AngleOutlierOriginalIndices);

internal sealed record TranslationRotationCalibrationConfiguration(
    object? RawPointsPayload,
    bool PointsFromInputPort,
    TranslationRotationCalibrationSolveMethod SolveMethod,
    TranslationRotationCalibrationRobustMode RobustMode,
    double ResidualThreshold,
    int MaxIterations,
    double MinInlierRatio,
    double HuberDelta,
    string CalibrationAssetId);

internal sealed record TranslationRotationCalibrationFitResult(
    double[][] Matrix,
    double Scale,
    IReadOnlyList<double> Residuals,
    IReadOnlyList<int> InlierPositions,
    IReadOnlyList<int> OutlierPositions,
    int Iterations,
    bool Converged,
    string TerminationReason);

internal readonly record struct TranslationRotationCalibrationErrorStats(
    double RmsError,
    double MaxError);

internal sealed record TranslationRotationCalibrationExecutionResult(
    CalibrationBundleV2 Bundle,
    string CalibrationDataJson,
    Dictionary<string, object> OutputData,
    IReadOnlyList<TranslationRotationCalibrationPoint> Points,
    TranslationRotationCalibrationFitResult Fit,
    TranslationRotationCalibrationErrorStats InlierStats,
    TranslationRotationCalibrationErrorStats AllPointStats,
    double RotationDeg,
    bool Accepted);

internal readonly record struct TranslationRotationCalibrationOverlayMarker(
    int CenterX,
    int CenterY,
    int LabelX,
    int LabelY,
    string LabelText,
    bool IsOutlier);

internal readonly record struct TranslationRotationCalibrationOverlaySegment(
    int StartX,
    int StartY,
    int EndX,
    int EndY,
    bool IsOutlier);

internal sealed record TranslationRotationCalibrationOverlayPlan(
    IReadOnlyList<TranslationRotationCalibrationOverlayMarker> Markers,
    IReadOnlyList<TranslationRotationCalibrationOverlaySegment> ResidualSegments);

/// <summary>
/// 平移旋转标定纯托管核心引擎（零 OpenCV P/Invoke 依赖，支持 Linux/Windows 跨平台单测）：
/// 1. 文化无关严格参数解析与条件参数物理隔离（None 隔离全部稳健参数，Ransac 隔离 HuberDelta）；
/// 2. 支持 CalibrationPoints 输入端口与参数双路径（静态 ValidateParameters 不误拦空/默认 "[]" 点集）；
/// 3. 局部锚点偏移质心 + Math.ILogB/Math.ScaleB 二进制指数无损预缩放 2D Umeyama 正交 SVD（严格 det(R)=+1 反射修正）
///    与 4 自由度相似最小二乘求解，消除 1e12 大地偏移灾难性抵消与 1e100~1e150 平方上溢；
/// 4. double.Hypot 残差计算、最大残差预缩放无溢出 RMS 统计、全标量/矩阵 double.IsFinite 后置门禁及 ±16384 安全叠加裁剪。
/// </summary>
internal static class TranslationRotationCalibrationCore
{
    public const string DefaultPointsJson = "[]";
    public const string DefaultMethod = "LeastSquares";
    public const string DefaultRobustMode = "None";
    public const double DefaultRobustResidualThreshold = 0.30;
    public const double MinRobustResidualThreshold = 1e-12;
    public const double MaxRobustResidualThreshold = 1e12;
    public const int DefaultRobustMaxIterations = 256;
    public const int MinRobustMaxIterations = 1;
    public const int MaxRobustMaxIterations = 10_000;
    public const double DefaultRobustMinInlierRatio = 0.5;
    public const double MinRobustMinInlierRatio = 0.1;
    public const double MaxRobustMinInlierRatio = 1.0;
    public const double DefaultHuberDelta = 0.15;
    public const double MinHuberDelta = 1e-12;
    public const double MaxHuberDelta = 1e12;

    public const double AcceptedMaxRmsErrorMm = 0.15;
    public const double AcceptedMaxPointErrorMm = 0.30;

    public const double DegenerateThreshold = 1e-12;
    public const double CollinearityRatioThreshold = 1e-10;
    public const double NormalizedTriangleAspectFloor = 1e-6;
    public const double MaximumSupportedScale = 1e12;
    public const double AngleToleranceDeg = 5.0;
    public const double DoubleUnitRoundoff = 2.2204460492503131e-16; // IEEE-754 binary64 2^-52

    public const int MaxSafeOpenCvDrawCoord = 16_384;
    public const int SafeDrawHeadroom = 64;
    public const int DefaultDrawViewportMargin = 64;
    private const int LabelOffsetX = 5;
    private const int LabelOffsetY = -5;

    public const string DepthCv8U = "CV_8U";
    public const string DepthCv16U = "CV_16U";
    public const string DepthCv32F = "CV_32F";

    public const string FailureCodeDepthUnsupported = "IMAGE_DEPTH_UNSUPPORTED";
    public const string FailureCodeChannelsUnsupported = "IMAGE_CHANNELS_UNSUPPORTED";
    public const string FailureCodeNonFiniteInput = "IMAGE_NONFINITE_INPUT";

    public const string CalibrationPointsPortOrParamReasonCode = "TRANSLATION_ROTATION_POINTS_FROM_PORT_OR_PARAM";
    public const string CalibrationAssetIdOptionalReasonCode = "TRANSLATION_ROTATION_ASSET_ID_OPTIONAL";
    public const string RobustParamsOnlyWhenRobustEnabledReasonCode = "TRANSLATION_ROTATION_ROBUST_PARAMS_ONLY_WHEN_ENABLED";
    public const string HuberDeltaOnlyInHuberModeReasonCode = "TRANSLATION_ROTATION_HUBER_DELTA_ONLY_IN_HUBER_MODE";

    private const int DeterministicRansacSeed = 20260715;

    public static ValidationResult ValidateParameters(Operator @operator)
    {
        ArgumentNullException.ThrowIfNull(@operator);

        if (!TryResolveConfiguration(@operator, inputs: null, out var configuration, out var configurationError))
        {
            return ValidationResult.Invalid(configurationError);
        }

        // CalibrationPoints 声明了 SatisfiedByInputPorts = ["CalibrationPoints"] 且默认值为 "[]"；
        // 静态校验阶段无连线拓扑与运行时 inputs 上下文，当参数未配置、为空白或处于默认空数组 "[]" 时绝不误拦。
        if (IsCalibrationPointsUnconfiguredOrDefaultEmpty(configuration.RawPointsPayload))
        {
            return ValidationResult.Valid();
        }

        if (!TryParseCalibrationPoints(configuration.RawPointsPayload, out var points, out var parseDiagnostics) ||
            points.Count < 3)
        {
            return ValidationResult.Invalid("CalibrationPoints must contain at least 3 valid points.");
        }

        if (parseDiagnostics.HasMalformedAngle)
        {
            return ValidationResult.Invalid("CalibrationPoints contains malformed or non-finite rotation angle values.");
        }

        if (configuration.RobustMode != TranslationRotationCalibrationRobustMode.None &&
            parseDiagnostics.Issues.Count > 0)
        {
            return ValidationResult.Invalid("Robust modes require every calibration sample to be well formed and finite.");
        }

        if (!TryValidatePointGeometry(points, out var geometryError))
        {
            return ValidationResult.Invalid(geometryError);
        }

        if (!TryResolveAngleConstraint(
                points,
                configuration.RobustMode,
                configuration.MinInlierRatio,
                out var angleResolution,
                out var angleError))
        {
            return ValidationResult.Invalid(angleError);
        }

        if (configuration.RobustMode == TranslationRotationCalibrationRobustMode.None)
        {
            if (!TrySolveTransform(
                    points,
                    configuration.SolveMethod,
                    angleResolution.Constraint,
                    out _,
                    out _,
                    out var solveError))
            {
                return ValidationResult.Invalid(solveError);
            }
        }
        else if (!angleResolution.Constraint.HasConstraint && !HasNonCollinearPointCorrespondences(points))
        {
            return ValidationResult.Invalid("Point set is singular or near-collinear.");
        }

        return ValidationResult.Valid();
    }

    public static bool TryResolveConfiguration(
        Operator @operator,
        IReadOnlyDictionary<string, object>? inputs,
        out TranslationRotationCalibrationConfiguration configuration,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        configuration = null!;
        error = string.Empty;

        if (!TryResolveMethod(FindRawParameter(@operator, "Method"), out var solveMethod))
        {
            return Fail("Method must be LeastSquares or SVD.", out error);
        }

        if (!TryResolveRobustMode(FindRawParameter(@operator, "RobustMode"), out var robustMode))
        {
            return Fail("RobustMode must be None, Ransac or Huber.", out error);
        }

        if (!TryReadOptionalStringParam(@operator, "CalibrationAssetId", out var calibrationAssetId))
        {
            return Fail("CalibrationAssetId must be a string value.", out error);
        }

        var residualThreshold = DefaultRobustResidualThreshold;
        var maxIterations = DefaultRobustMaxIterations;
        var minInlierRatio = DefaultRobustMinInlierRatio;
        var huberDelta = DefaultHuberDelta;

        // 物理隔离：RobustMode == None 时彻底不读取/不校验任何稳健子参数；
        // RobustMode == Ransac 时彻底物理隔离 HuberDelta。
        if (robustMode != TranslationRotationCalibrationRobustMode.None)
        {
            if (!TryReadStrictDoubleParam(@operator, "RobustResidualThreshold", DefaultRobustResidualThreshold, out residualThreshold) ||
                residualThreshold is < MinRobustResidualThreshold or > MaxRobustResidualThreshold)
            {
                return Fail(
                    $"RobustResidualThreshold must be a finite number in [{MinRobustResidualThreshold:G}, {MaxRobustResidualThreshold:G}].",
                    out error);
            }

            if (!TryReadStrictIntParam(@operator, "RobustMaxIterations", DefaultRobustMaxIterations, out maxIterations) ||
                maxIterations is < MinRobustMaxIterations or > MaxRobustMaxIterations)
            {
                return Fail(
                    $"RobustMaxIterations must be an integer in [{MinRobustMaxIterations}, {MaxRobustMaxIterations}].",
                    out error);
            }

            if (!TryReadStrictDoubleParam(@operator, "RobustMinInlierRatio", DefaultRobustMinInlierRatio, out minInlierRatio) ||
                minInlierRatio is < MinRobustMinInlierRatio or > MaxRobustMinInlierRatio)
            {
                return Fail(
                    $"RobustMinInlierRatio must be a finite number in [{MinRobustMinInlierRatio:G}, {MaxRobustMinInlierRatio:G}].",
                    out error);
            }

            if (robustMode == TranslationRotationCalibrationRobustMode.Huber)
            {
                if (!TryReadStrictDoubleParam(@operator, "HuberDelta", DefaultHuberDelta, out huberDelta) ||
                    huberDelta is < MinHuberDelta or > MaxHuberDelta)
                {
                    return Fail(
                        $"HuberDelta must be a finite number in [{MinHuberDelta:G}, {MaxHuberDelta:G}].",
                        out error);
                }
            }
        }

        if (!TryGetOptionalInputEntry(
                inputs,
                "CalibrationPoints",
                out var hasPointsPortKey,
                out var hasPointsPortValue,
                out var rawPortPoints,
                out var portKeyError))
        {
            return Fail(portKeyError, out error);
        }

        if (hasPointsPortKey && !hasPointsPortValue)
        {
            return Fail(
                "Input port 'CalibrationPoints' was explicitly provided with a null payload; refusing to fall back to parameter.",
                out error);
        }

        var rawPointsPayload = hasPointsPortKey
            ? rawPortPoints
            : FindRawParameter(@operator, "CalibrationPoints");

        configuration = new TranslationRotationCalibrationConfiguration(
            rawPointsPayload,
            PointsFromInputPort: hasPointsPortKey,
            solveMethod,
            robustMode,
            residualThreshold,
            maxIterations,
            minInlierRatio,
            huberDelta,
            calibrationAssetId);
        return true;
    }

    public static bool TryExecuteCalibration(
        Operator @operator,
        IReadOnlyDictionary<string, object>? inputs,
        CancellationToken cancellationToken,
        out TranslationRotationCalibrationExecutionResult executionResult,
        out string error,
        DateTime? generatedAtUtc = null)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        executionResult = null!;
        error = string.Empty;

        if (!TryResolveConfiguration(@operator, inputs, out var configuration, out error))
        {
            return false;
        }

        if (!TryParseCalibrationPoints(configuration.RawPointsPayload, out var points, out var parseDiagnostics) ||
            points.Count < 3)
        {
            return Fail(
                $"CalibrationPoints must contain at least 3 valid points. input={parseDiagnostics.InputCount}; valid={points.Count}; invalid={parseDiagnostics.Issues.Count}.",
                out error);
        }

        if (parseDiagnostics.HasMalformedAngle)
        {
            return Fail(
                $"CalibrationPoints rejected malformed rotation angle samples: {string.Join(" | ", parseDiagnostics.Issues)}",
                out error);
        }

        if (configuration.RobustMode != TranslationRotationCalibrationRobustMode.None &&
            parseDiagnostics.Issues.Count > 0)
        {
            return Fail(
                $"Robust calibration rejected malformed samples instead of silently discarding them: {string.Join(" | ", parseDiagnostics.Issues)}",
                out error);
        }

        if (!TryValidatePointGeometry(points, out var geometryError))
        {
            return Fail(
                $"Calibration failed: mode={configuration.RobustMode}; reason={geometryError}",
                out error);
        }

        if (!TryResolveAngleConstraint(
                points,
                configuration.RobustMode,
                configuration.MinInlierRatio,
                out var angleResolution,
                out var angleError))
        {
            return Fail(
                $"Calibration failed: mode={configuration.RobustMode}; reason={angleError}",
                out error);
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (!TryFit(points, configuration, angleResolution, cancellationToken, out var fit, out var fitError))
        {
            return Fail(
                $"Calibration failed: mode={configuration.RobustMode}; reason={fitError}",
                out error);
        }

        var inlierStats = ComputeErrorStats(fit.Residuals, fit.InlierPositions);
        var allStats = configuration.RobustMode == TranslationRotationCalibrationRobustMode.None
            ? inlierStats
            : ComputeErrorStats(fit.Residuals, Enumerable.Range(0, points.Count));

        var solvedRotationDeg = Math.Atan2(fit.Matrix[1][0], fit.Matrix[0][0]) * (180.0 / Math.PI);

        // 严格输出后置有限值门禁：矩阵元素、尺度、旋转角、内点与全样本误差以及逐点残差均必须为有限双精度值
        if (!CalibrationBundleV2Helpers.IsFiniteMatrix(fit.Matrix) ||
            !double.IsFinite(fit.Scale) ||
            !double.IsFinite(solvedRotationDeg) ||
            !double.IsFinite(inlierStats.RmsError) ||
            !double.IsFinite(inlierStats.MaxError) ||
            !double.IsFinite(allStats.RmsError) ||
            !double.IsFinite(allStats.MaxError) ||
            !AreAllFinite(fit.Residuals))
        {
            return Fail(
                $"Calibration failed: mode={configuration.RobustMode}; reason=Solved transform or reprojection residuals overflowed finite IEEE-754 bounds.",
                out error);
        }

        var accepted = fit.Converged &&
                       inlierStats.RmsError <= AcceptedMaxRmsErrorMm &&
                       inlierStats.MaxError <= AcceptedMaxPointErrorMm;
        var inlierOriginalIndices = fit.InlierPositions
            .Select(position => points[position].OriginalIndex)
            .OrderBy(index => index)
            .ToArray();
        var outlierOriginalIndices = fit.OutlierPositions
            .Select(position => points[position].OriginalIndex)
            .OrderBy(index => index)
            .ToArray();

        var residualOutput = new Dictionary<int, double>();
        if (configuration.RobustMode != TranslationRotationCalibrationRobustMode.None)
        {
            for (var i = 0; i < points.Count; i++)
            {
                residualOutput[points[i].OriginalIndex] = fit.Residuals[i];
            }
        }

        var diagnostics = BuildDiagnostics(
            configuration,
            parseDiagnostics,
            points.Count,
            fit,
            inlierStats,
            allStats,
            solvedRotationDeg,
            accepted,
            inlierOriginalIndices,
            outlierOriginalIndices,
            residualOutput,
            angleResolution);

        var transformModel = configuration.SolveMethod == TranslationRotationCalibrationSolveMethod.RigidSvd
            ? TransformModelV2.Rigid
            : TransformModelV2.Similarity;

        var bundle = new CalibrationBundleV2
        {
            CalibrationKind = CalibrationKindV2.RigidTransform2D,
            TransformModel = transformModel,
            SourceFrame = "image",
            TargetFrame = "robot",
            Unit = "mm",
            Transform2D = new CalibrationTransform2DV2
            {
                Model = transformModel,
                Matrix = fit.Matrix,
                PixelSizeX = fit.Scale,
                PixelSizeY = fit.Scale
            },
            Quality = new CalibrationQualityV2
            {
                Accepted = accepted,
                MeanError = inlierStats.RmsError,
                MaxError = inlierStats.MaxError,
                InlierCount = fit.InlierPositions.Count,
                TotalSampleCount = parseDiagnostics.InputCount,
                Diagnostics = diagnostics
            },
            GeneratedAtUtc = generatedAtUtc ?? DateTime.UtcNow,
            ProducerOperator = nameof(TranslationRotationCalibrationOperator)
        };

        var calibrationData = CalibrationBundleV2Json.Serialize(bundle);
        var output = new Dictionary<string, object>
        {
            ["CalibrationData"] = calibrationData,
            ["Accepted"] = accepted,
            ["TransformModel"] = transformModel.ToString(),
            ["CalibrationError"] = inlierStats.RmsError,
            ["MaxCalibrationError"] = inlierStats.MaxError,
            ["AllPointCalibrationError"] = allStats.RmsError,
            ["AllPointMaxCalibrationError"] = allStats.MaxError,
            ["RotationDeg"] = solvedRotationDeg,
            ["AngleConstraintApplied"] = angleResolution.Constraint.HasConstraint,
            ["RobustMode"] = configuration.RobustMode.ToString(),
            ["InlierCount"] = fit.InlierPositions.Count,
            ["OutlierCount"] = fit.OutlierPositions.Count,
            ["InlierIndices"] = inlierOriginalIndices,
            ["OutlierIndices"] = outlierOriginalIndices,
            ["Residuals"] = residualOutput,
            ["Diagnostics"] = diagnostics
        };

        CalibrationAssetCandidateOutput.AddTo(
            output,
            configuration.CalibrationAssetId,
            calibrationData);

        executionResult = new TranslationRotationCalibrationExecutionResult(
            bundle,
            calibrationData,
            output,
            points,
            fit,
            inlierStats,
            allStats,
            solvedRotationDeg,
            accepted);
        return true;
    }

    public static bool IsCalibrationPointsUnconfiguredOrDefaultEmpty(object? raw)
    {
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined })
        {
            return true;
        }

        if (raw is string text)
        {
            var trimmed = text.Trim();
            if (trimmed.Length == 0 || OperatorParameterValueSemantics.IsPendingSentinel(trimmed))
            {
                return true;
            }

            if (trimmed.StartsWith('[') && trimmed.EndsWith(']'))
            {
                var inner = trimmed.AsSpan(1, trimmed.Length - 2).Trim();
                if (inner.IsEmpty)
                {
                    return true;
                }
            }

            return false;
        }

        if (raw is JsonElement { ValueKind: JsonValueKind.Array } arrayElement)
        {
            return arrayElement.GetArrayLength() == 0;
        }

        if (raw is JsonElement { ValueKind: JsonValueKind.String } stringElement)
        {
            return IsCalibrationPointsUnconfiguredOrDefaultEmpty(stringElement.GetString());
        }

        if (raw is ICollection { Count: 0 })
        {
            return true;
        }

        if (raw is IEnumerable enumerable and not IDictionary)
        {
            var enumerator = enumerable.GetEnumerator();
            try
            {
                return !enumerator.MoveNext();
            }
            finally
            {
                (enumerator as IDisposable)?.Dispose();
            }
        }

        return false;
    }

    public static bool TryResolveMethod(object? raw, out TranslationRotationCalibrationSolveMethod solveMethod)
    {
        solveMethod = TranslationRotationCalibrationSolveMethod.SimilarityLeastSquares;
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined })
        {
            return true;
        }

        var text = ExtractRawString(raw);
        if (!TryExtractEnumToken(text, out var token))
        {
            return false;
        }

        if (token.Equals("LeastSquares", StringComparison.OrdinalIgnoreCase))
        {
            solveMethod = TranslationRotationCalibrationSolveMethod.SimilarityLeastSquares;
            return true;
        }

        if (token.Equals("SVD", StringComparison.OrdinalIgnoreCase))
        {
            solveMethod = TranslationRotationCalibrationSolveMethod.RigidSvd;
            return true;
        }

        return false;
    }

    public static bool TryResolveRobustMode(object? raw, out TranslationRotationCalibrationRobustMode robustMode)
    {
        robustMode = TranslationRotationCalibrationRobustMode.None;
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined })
        {
            return true;
        }

        var text = ExtractRawString(raw);
        if (!TryExtractEnumToken(text, out var token))
        {
            return false;
        }

        if (token.Equals("None", StringComparison.OrdinalIgnoreCase))
        {
            robustMode = TranslationRotationCalibrationRobustMode.None;
            return true;
        }

        if (token.Equals("Ransac", StringComparison.OrdinalIgnoreCase))
        {
            robustMode = TranslationRotationCalibrationRobustMode.Ransac;
            return true;
        }

        if (token.Equals("Huber", StringComparison.OrdinalIgnoreCase))
        {
            robustMode = TranslationRotationCalibrationRobustMode.Huber;
            return true;
        }

        return false;
    }

    private static bool TryExtractEnumToken(string? raw, out string token)
    {
        token = string.Empty;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var trimmed = raw.Trim();
        var pipeIdx = trimmed.IndexOf('|');
        if (pipeIdx < 0)
        {
            token = trimmed;
            return true;
        }

        if (pipeIdx == 0 || trimmed.IndexOf('|', pipeIdx + 1) >= 0)
        {
            return false;
        }

        var label = trimmed[(pipeIdx + 1)..].Trim();
        var candidate = trimmed[..pipeIdx].Trim();
        if (string.IsNullOrEmpty(label) || string.IsNullOrEmpty(candidate))
        {
            return false;
        }

        token = candidate;
        return true;
    }

    public static bool TryParseCalibrationPoints(
        object? raw,
        out List<TranslationRotationCalibrationPoint> points,
        out TranslationRotationCalibrationParseDiagnostics diagnostics)
    {
        points = new List<TranslationRotationCalibrationPoint>();
        var issues = new List<string>();
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined })
        {
            diagnostics = new TranslationRotationCalibrationParseDiagnostics(0, issues);
            return false;
        }

        if (raw is string json)
        {
            return TryParseCalibrationPointsFromJsonString(json, points, out diagnostics);
        }

        if (raw is JsonElement jsonElement)
        {
            if (jsonElement.ValueKind == JsonValueKind.String)
            {
                return TryParseCalibrationPointsFromJsonString(
                    jsonElement.GetString() ?? string.Empty,
                    points,
                    out diagnostics);
            }

            return TryParseCalibrationPointsFromJsonElement(jsonElement, points, out diagnostics);
        }

        if (raw is IEnumerable enumerable and not IDictionary)
        {
            var inputCount = 0;
            var hasMalformedAngle = false;
            foreach (var item in enumerable)
            {
                var originalIndex = inputCount++;
                if (!TryParseSingleObjectSample(item, originalIndex, out var point, out var issue, out var angleMalformed))
                {
                    issues.Add(issue);
                    if (angleMalformed)
                    {
                        hasMalformedAngle = true;
                    }
                    continue;
                }

                points.Add(point);
            }

            diagnostics = new TranslationRotationCalibrationParseDiagnostics(inputCount, issues, hasMalformedAngle);
            return points.Count > 0;
        }

        diagnostics = new TranslationRotationCalibrationParseDiagnostics(0, ["root:not_array"]);
        return false;
    }

    public static bool TryValidatePointGeometry(
        IReadOnlyList<TranslationRotationCalibrationPoint> points,
        out string error)
    {
        error = string.Empty;
        if (points is null || points.Count < 3)
        {
            return Fail("At least 3 point pairs are required.", out error);
        }

        for (var i = 0; i < points.Count; i++)
        {
            var p = points[i];
            if (!double.IsFinite(p.ImageX) || !double.IsFinite(p.ImageY) ||
                !double.IsFinite(p.RobotX) || !double.IsFinite(p.RobotY))
            {
                return Fail("Point set contains non-finite coordinates.", out error);
            }
        }

        if (points.Select(point => (point.ImageX, point.ImageY)).Distinct().Count() < 2 ||
            points.Select(point => (point.RobotX, point.RobotY)).Distinct().Count() < 2)
        {
            return Fail("Point set is degenerate: at least two unique source and destination points are required.", out error);
        }

        if (!TryComputeBoundingBoxDiagonal(
                points,
                isSource: true,
                out var sourceBaseline,
                out var sourceMagnitude,
                out var srcSpanOverflow))
        {
            return Fail(
                srcSpanOverflow
                    ? "Source coordinate span overflows finite IEEE-754 bounds."
                    : "Source baseline is non-finite.",
                out error);
        }

        if (!TryComputeBoundingBoxDiagonal(
                points,
                isSource: false,
                out var destinationBaseline,
                out var destinationMagnitude,
                out var dstSpanOverflow))
        {
            return Fail(
                dstSpanOverflow
                    ? "Destination coordinate span overflows finite IEEE-754 bounds."
                    : "Destination baseline is non-finite.",
                out error);
        }

        var sourceMinimum = Math.Max(DegenerateThreshold, 4.0 * DoubleUnitRoundoff * sourceMagnitude);
        var destinationMinimum = Math.Max(DegenerateThreshold, 4.0 * DoubleUnitRoundoff * destinationMagnitude);
        if (sourceBaseline <= sourceMinimum)
        {
            return Fail($"Source baseline is too small ({Format(sourceBaseline)} <= {Format(sourceMinimum)}).", out error);
        }

        if (destinationBaseline <= destinationMinimum)
        {
            return Fail($"Destination baseline is too small ({Format(destinationBaseline)} <= {Format(destinationMinimum)}).", out error);
        }

        return true;
    }

    public static bool HasNonCollinearPointCorrespondences(IReadOnlyList<TranslationRotationCalibrationPoint> points)
    {
        if (points is null || points.Count < 3)
        {
            return false;
        }

        return HasNonCollinearTriangle(points, isSource: true) &&
               HasNonCollinearTriangle(points, isSource: false);
    }

    public static bool TryResolveAngleConstraint(
        IReadOnlyList<TranslationRotationCalibrationPoint> points,
        TranslationRotationCalibrationRobustMode robustMode,
        double minInlierRatio,
        out TranslationRotationCalibrationAngleResolution resolution,
        out string error)
    {
        var withAngles = points
            .Select((point, position) => (point, position))
            .Where(item => item.point.AngleDeg.HasValue)
            .ToArray();
        if (withAngles.Length == 0)
        {
            resolution = new TranslationRotationCalibrationAngleResolution(
                TranslationRotationCalibrationAngleConstraint.None,
                Enumerable.Range(0, points.Count).ToArray(),
                Array.Empty<int>());
            error = string.Empty;
            return true;
        }

        if (withAngles.Length != points.Count)
        {
            resolution = null!;
            return Fail("Angle must be supplied for all calibration points or omitted for all calibration points.", out error);
        }

        if (robustMode == TranslationRotationCalibrationRobustMode.None)
        {
            var angles = withAngles.Select(item => item.point.AngleDeg!.Value).ToArray();
            if (!TryCircularMean(angles, out var meanAngle))
            {
                resolution = null!;
                return Fail("Angle inputs are inconsistent and cannot define a stable global rotation.", out error);
            }

            var maxDeviation = angles.Max(angle => AngularDistanceDegrees(angle, meanAngle));
            if (maxDeviation > AngleToleranceDeg)
            {
                resolution = null!;
                return Fail($"Angle inputs are inconsistent for a single transform (max deviation {maxDeviation:F3} deg).", out error);
            }

            resolution = new TranslationRotationCalibrationAngleResolution(
                new TranslationRotationCalibrationAngleConstraint(true, meanAngle, maxDeviation),
                Enumerable.Range(0, points.Count).ToArray(),
                Array.Empty<int>());
            error = string.Empty;
            return true;
        }

        int[]? bestPositions = null;
        var bestDeviation = double.PositiveInfinity;
        foreach (var candidate in withAngles)
        {
            var compatible = withAngles
                .Where(item => AngularDistanceDegrees(item.point.AngleDeg!.Value, candidate.point.AngleDeg!.Value) <= AngleToleranceDeg)
                .Select(item => item.position)
                .ToArray();
            if (!TryCircularMean(compatible.Select(position => points[position].AngleDeg!.Value), out var mean))
            {
                continue;
            }

            var deviation = compatible.Sum(position => AngularDistanceDegrees(points[position].AngleDeg!.Value, mean));
            if (bestPositions is null || compatible.Length > bestPositions.Length ||
                (compatible.Length == bestPositions.Length && deviation < bestDeviation))
            {
                bestPositions = compatible;
                bestDeviation = deviation;
            }
        }

        var minimum = Math.Max(3, (int)Math.Ceiling(points.Count * minInlierRatio));
        if (bestPositions is null || bestPositions.Length < minimum ||
            !TryCircularMean(bestPositions.Select(position => points[position].AngleDeg!.Value), out var robustMean))
        {
            resolution = null!;
            return Fail($"Angle consensus is degenerate; requires at least {minimum} mutually consistent samples.", out error);
        }

        var maxRobustDeviation = bestPositions.Max(position => AngularDistanceDegrees(points[position].AngleDeg!.Value, robustMean));
        var eligibleSet = bestPositions.ToHashSet();
        var angleOutliers = Enumerable.Range(0, points.Count)
            .Where(position => !eligibleSet.Contains(position))
            .Select(position => points[position].OriginalIndex)
            .OrderBy(index => index)
            .ToArray();
        resolution = new TranslationRotationCalibrationAngleResolution(
            new TranslationRotationCalibrationAngleConstraint(true, robustMean, maxRobustDeviation),
            bestPositions,
            angleOutliers);
        error = string.Empty;
        return true;
    }

    public static bool TryFit(
        IReadOnlyList<TranslationRotationCalibrationPoint> points,
        TranslationRotationCalibrationConfiguration configuration,
        TranslationRotationCalibrationAngleResolution angleResolution,
        CancellationToken cancellationToken,
        out TranslationRotationCalibrationFitResult result,
        out string error)
    {
        return configuration.RobustMode switch
        {
            TranslationRotationCalibrationRobustMode.None =>
                TryFitNone(points, configuration.SolveMethod, angleResolution.Constraint, out result, out error),
            TranslationRotationCalibrationRobustMode.Ransac =>
                TryFitRansac(points, configuration, angleResolution, cancellationToken, out result, out error),
            TranslationRotationCalibrationRobustMode.Huber =>
                TryFitHuber(points, configuration, angleResolution, cancellationToken, out result, out error),
            _ => FailFit(out result, out error, "Unsupported robust mode.")
        };
    }

    public static bool TrySolveTransform(
        IReadOnlyList<TranslationRotationCalibrationPoint> points,
        TranslationRotationCalibrationSolveMethod method,
        TranslationRotationCalibrationAngleConstraint angleConstraint,
        out double[][] matrix,
        out double solvedScale,
        out string error) =>
        TrySolveWeightedTransform(points, weights: null, method, angleConstraint, out matrix, out solvedScale, out error);

    public static bool TrySolveWeightedTransform(
        IReadOnlyList<TranslationRotationCalibrationPoint> points,
        IReadOnlyList<double>? weights,
        TranslationRotationCalibrationSolveMethod method,
        TranslationRotationCalibrationAngleConstraint angleConstraint,
        out double[][] matrix,
        out double solvedScale,
        out string error)
    {
        matrix = Array.Empty<double[]>();
        solvedScale = 1.0;
        error = string.Empty;

        if (points is null || points.Count < 3)
        {
            return Fail("At least 3 point pairs are required.", out error);
        }

        // 第一遍：找到首个正权重样本作为局部平移锚点 (anchor)，消除 1e12+ 大地坐标累加时的质心舍入漂移
        var anchorIndex = -1;
        var totalWeight = 0.0;
        for (var i = 0; i < points.Count; i++)
        {
            var weight = weights?[i] ?? 1.0;
            if (!double.IsFinite(weight) || weight <= 0.0)
            {
                continue;
            }

            if (anchorIndex < 0)
            {
                anchorIndex = i;
            }

            totalWeight += weight;
            if (!double.IsFinite(totalWeight))
            {
                return Fail("Effective weight sum overflowed finite IEEE-754 bounds.", out error);
            }
        }

        if (anchorIndex < 0 || totalWeight <= DegenerateThreshold)
        {
            return Fail("Effective weight is zero; robust fit is degenerate.", out error);
        }

        var anchor = points[anchorIndex];
        double meanShiftSrcX = 0.0, meanShiftSrcY = 0.0;
        double meanShiftDstX = 0.0, meanShiftDstY = 0.0;
        for (var i = 0; i < points.Count; i++)
        {
            var weight = weights?[i] ?? 1.0;
            if (!double.IsFinite(weight) || weight <= 0.0)
            {
                continue;
            }

            var normWeight = weight / totalWeight;
            var shiftSrcX = points[i].ImageX - anchor.ImageX;
            var shiftSrcY = points[i].ImageY - anchor.ImageY;
            var shiftDstX = points[i].RobotX - anchor.RobotX;
            var shiftDstY = points[i].RobotY - anchor.RobotY;
            if (!double.IsFinite(shiftSrcX) || !double.IsFinite(shiftSrcY) ||
                !double.IsFinite(shiftDstX) || !double.IsFinite(shiftDstY))
            {
                return Fail("Coordinate span relative to local anchor overflows finite IEEE-754 bounds.", out error);
            }

            meanShiftSrcX += normWeight * shiftSrcX;
            meanShiftSrcY += normWeight * shiftSrcY;
            meanShiftDstX += normWeight * shiftDstX;
            meanShiftDstY += normWeight * shiftDstY;
        }

        var srcCx = anchor.ImageX + meanShiftSrcX;
        var srcCy = anchor.ImageY + meanShiftSrcY;
        var dstCx = anchor.RobotX + meanShiftDstX;
        var dstCy = anchor.RobotY + meanShiftDstY;
        if (!double.IsFinite(srcCx) || !double.IsFinite(srcCy) ||
            !double.IsFinite(dstCx) || !double.IsFinite(dstCy))
        {
            return Fail("Weighted centroid overflowed finite IEEE-754 bounds.", out error);
        }

        // 第二遍：完全在局部偏移域计算中心化位移 (sx_i, sy_i) 与 (dx_i, dy_i)，彻底避免 (x_i - srcCx) 触碰大偏移指数
        var sxArr = new double[points.Count];
        var syArr = new double[points.Count];
        var dxArr = new double[points.Count];
        var dyArr = new double[points.Count];
        var normWeights = new double[points.Count];
        double maxSrcAbs = 0.0, maxDstAbs = 0.0;

        for (var i = 0; i < points.Count; i++)
        {
            var weight = weights?[i] ?? 1.0;
            if (!double.IsFinite(weight) || weight <= 0.0)
            {
                continue;
            }

            normWeights[i] = weight / totalWeight;
            var sx = (points[i].ImageX - anchor.ImageX) - meanShiftSrcX;
            var sy = (points[i].ImageY - anchor.ImageY) - meanShiftSrcY;
            var dx = (points[i].RobotX - anchor.RobotX) - meanShiftDstX;
            var dy = (points[i].RobotY - anchor.RobotY) - meanShiftDstY;
            if (!double.IsFinite(sx) || !double.IsFinite(sy) ||
                !double.IsFinite(dx) || !double.IsFinite(dy))
            {
                return Fail("Centered coordinate displacements overflowed finite IEEE-754 bounds.", out error);
            }

            sxArr[i] = sx;
            syArr[i] = sy;
            dxArr[i] = dx;
            dyArr[i] = dy;

            var srcMag = Math.Max(Math.Abs(sx), Math.Abs(sy));
            var dstMag = Math.Max(Math.Abs(dx), Math.Abs(dy));
            if (srcMag > maxSrcAbs) maxSrcAbs = srcMag;
            if (dstMag > maxDstAbs) maxDstAbs = dstMag;
        }

        if (maxSrcAbs <= 0.0)
        {
            return Fail("Source baseline is too small for a stable transform.", out error);
        }

        if (maxDstAbs <= 0.0)
        {
            return Fail("Destination baseline is too small for a stable transform.", out error);
        }

        // 二进制指数无损预缩放：将最大中心化位移幅值无损缩放至 [1, 2) 区间，零尾数舍入误差且彻底杜绝 1e150^2 上溢
        var expSrc = Math.ILogB(maxSrcAbs);
        var expDst = Math.ILogB(maxDstAbs);

        double tildeH00 = 0.0, tildeH01 = 0.0, tildeH10 = 0.0, tildeH11 = 0.0;
        double tildeSrcVar = 0.0, tildeDstVar = 0.0;

        for (var i = 0; i < points.Count; i++)
        {
            var nw = normWeights[i];
            if (nw <= 0.0)
            {
                continue;
            }

            var tsx = Math.ScaleB(sxArr[i], -expSrc);
            var tsy = Math.ScaleB(syArr[i], -expSrc);
            var tdx = Math.ScaleB(dxArr[i], -expDst);
            var tdy = Math.ScaleB(dyArr[i], -expDst);

            tildeH00 += nw * tsx * tdx;
            tildeH01 += nw * tsx * tdy;
            tildeH10 += nw * tsy * tdx;
            tildeH11 += nw * tsy * tdy;
            tildeSrcVar += nw * ((tsx * tsx) + (tsy * tsy));
            tildeDstVar += nw * ((tdx * tdx) + (tdy * tdy));
        }

        if (!double.IsFinite(tildeSrcVar) || tildeSrcVar <= 0.0 ||
            IsScaledVarianceBelowThreshold(totalWeight, tildeSrcVar, expSrc))
        {
            return Fail("Source baseline is too small for a stable transform.", out error);
        }

        if (!double.IsFinite(tildeDstVar) || tildeDstVar <= 0.0 ||
            IsScaledVarianceBelowThreshold(totalWeight, tildeDstVar, expDst))
        {
            return Fail("Destination baseline is too small for a stable transform.", out error);
        }

        double r00, r01, r10, r11;
        if (angleConstraint.HasConstraint)
        {
            var angleRad = angleConstraint.RotationDeg * (Math.PI / 180.0);
            var cos = Math.Cos(angleRad);
            var sin = Math.Sin(angleRad);
            r00 = cos;
            r01 = -sin;
            r10 = sin;
            r11 = cos;
        }
        else
        {
            // 纯托管 2x2 Kahan 精确奇异值分解 + Umeyama SO(2) 正交 Procrustes 旋转（严格保证 det(R) = +1）
            var cNum = tildeH00 + tildeH11;
            var sNum = tildeH01 - tildeH10;
            var rho = double.Hypot(cNum, sNum);
            var p = 0.5 * rho;
            var q = 0.5 * double.Hypot(tildeH00 - tildeH11, tildeH01 + tildeH10);

            var sigma0 = p + q;
            var detAbs = Math.Abs((tildeH00 * tildeH11) - (tildeH01 * tildeH10));
            var sigma1 = sigma0 > 0.0
                ? (Math.Abs(p - q) >= 0.01 * sigma0 ? Math.Abs(p - q) : detAbs / sigma0)
                : 0.0;

            if (!double.IsFinite(sigma0) ||
                sigma0 <= 1e-15 ||
                IsScaledSingularValueBelowThreshold(totalWeight, sigma0, expSrc, expDst) ||
                (sigma1 / sigma0) <= CollinearityRatioThreshold)
            {
                var ratio = sigma0 <= 0.0 ? 0.0 : sigma1 / sigma0;
                return Fail($"Point set is singular or near-collinear (singular ratio={Format(ratio)}).", out error);
            }

            double cosTheta, sinTheta;
            if (rho > 1e-15 * sigma0)
            {
                cosTheta = cNum / rho;
                sinTheta = sNum / rho;
            }
            else
            {
                // 纯对称镜像反射临界简并态（h00 + h11 == 0 且 h01 == h10，sigma0 == sigma1 == q > 0）：
                // 严格进行反射修正投影至 SO(2)，绝不输出 det(R) = -1 的镜像反射矩阵
                var symNorm = double.Hypot(tildeH00, tildeH01);
                if (symNorm <= 0.0)
                {
                    cosTheta = 1.0;
                    sinTheta = 0.0;
                }
                else
                {
                    cosTheta = tildeH00 / symNorm;
                    sinTheta = tildeH01 / symNorm;
                }
            }

            r00 = cosTheta;
            r01 = -sinTheta;
            r10 = sinTheta;
            r11 = cosTheta;
        }

        if (method == TranslationRotationCalibrationSolveMethod.SimilarityLeastSquares)
        {
            var tildeNumerator = 0.0;
            for (var i = 0; i < points.Count; i++)
            {
                var nw = normWeights[i];
                if (nw <= 0.0)
                {
                    continue;
                }

                var tsx = Math.ScaleB(sxArr[i], -expSrc);
                var tsy = Math.ScaleB(syArr[i], -expSrc);
                var tdx = Math.ScaleB(dxArr[i], -expDst);
                var tdy = Math.ScaleB(dyArr[i], -expDst);
                tildeNumerator += nw * ((tdx * ((r00 * tsx) + (r01 * tsy))) + (tdy * ((r10 * tsx) + (r11 * tsy))));
            }

            var scaledRatio = tildeNumerator / tildeSrcVar;
            var expDiff = Math.Clamp((long)expDst - expSrc, -2048L, 2048L);
            solvedScale = Math.ScaleB(scaledRatio, (int)expDiff);
            if (!double.IsFinite(solvedScale) || solvedScale <= DegenerateThreshold || solvedScale > MaximumSupportedScale)
            {
                return Fail(
                    $"Solved scale {Format(solvedScale)} is outside the supported finite range ({DegenerateThreshold:G}..{MaximumSupportedScale:G}).",
                    out error);
            }
        }

        var a00 = solvedScale * r00;
        var a01 = solvedScale * r01;
        var a10 = solvedScale * r10;
        var a11 = solvedScale * r11;
        if (!double.IsFinite(a00) || !double.IsFinite(a01) ||
            !double.IsFinite(a10) || !double.IsFinite(a11))
        {
            return Fail("Solved linear transform matrix contains non-finite elements.", out error);
        }

        var tx = dstCx - ((a00 * srcCx) + (a01 * srcCy));
        var ty = dstCy - ((a10 * srcCx) + (a11 * srcCy));
        if (!double.IsFinite(tx) || !double.IsFinite(ty))
        {
            return Fail("Solved translation is non-finite.", out error);
        }

        matrix = new[]
        {
            new[] { a00, a01, tx },
            new[] { a10, a11, ty }
        };
        return true;
    }

    public static double[] ComputeResiduals(
        IReadOnlyList<TranslationRotationCalibrationPoint> points,
        IReadOnlyList<double[]> matrix)
    {
        var residuals = new double[points.Count];
        for (var i = 0; i < points.Count; i++)
        {
            var x = (matrix[0][0] * points[i].ImageX) + (matrix[0][1] * points[i].ImageY) + matrix[0][2];
            var y = (matrix[1][0] * points[i].ImageX) + (matrix[1][1] * points[i].ImageY) + matrix[1][2];
            var dx = x - points[i].RobotX;
            var dy = y - points[i].RobotY;
            residuals[i] = double.Hypot(dx, dy);
        }

        return residuals;
    }

    public static TranslationRotationCalibrationErrorStats ComputeErrorStats(
        IReadOnlyList<double> residuals,
        IEnumerable<int> positions)
    {
        var selected = positions.Select(position => residuals[position]).ToArray();
        if (selected.Length == 0)
        {
            return new TranslationRotationCalibrationErrorStats(0.0, 0.0);
        }

        var max = 0.0;
        for (var i = 0; i < selected.Length; i++)
        {
            var value = selected[i];
            if (!double.IsFinite(value))
            {
                return new TranslationRotationCalibrationErrorStats(double.PositiveInfinity, double.PositiveInfinity);
            }

            if (value > max)
            {
                max = value;
            }
        }

        if (max == 0.0)
        {
            return new TranslationRotationCalibrationErrorStats(0.0, 0.0);
        }

        if (max < 1e100)
        {
            var sumSq = 0.0;
            for (var i = 0; i < selected.Length; i++)
            {
                var value = selected[i];
                sumSq += value * value;
            }

            return new TranslationRotationCalibrationErrorStats(
                Math.Sqrt(sumSq / selected.Length),
                max);
        }

        // 极端残差（>= 1e100）采用最大残差无损预缩放求均方根，防止平方和上溢为 +Infinity
        var scaledSumSq = 0.0;
        for (var i = 0; i < selected.Length; i++)
        {
            var ratio = selected[i] / max;
            scaledSumSq += ratio * ratio;
        }

        return new TranslationRotationCalibrationErrorStats(
            max * Math.Sqrt(scaledSumSq / selected.Length),
            max);
    }

    public static bool TryProjectRobotToImage(
        IReadOnlyList<double[]> matrix,
        double robotX,
        double robotY,
        out Position imagePoint)
    {
        imagePoint = new Position(0.0, 0.0);
        if (matrix is null || matrix.Count != 2 ||
            matrix[0] is null || matrix[1] is null ||
            matrix[0].Length != 3 || matrix[1].Length != 3 ||
            !double.IsFinite(robotX) || !double.IsFinite(robotY))
        {
            return false;
        }

        double a = matrix[0][0], b = matrix[0][1], tx = matrix[0][2];
        double c = matrix[1][0], d = matrix[1][1], ty = matrix[1][2];

        var scale = double.Hypot(a, c);
        if (!double.IsFinite(scale) || scale <= DegenerateThreshold)
        {
            return false;
        }

        double dx = robotX - tx, dy = robotY - ty;
        if (!double.IsFinite(dx) || !double.IsFinite(dy))
        {
            return false;
        }

        double r00 = a / scale, r10 = c / scale;
        double r01 = b / scale, r11 = d / scale;
        var ix = ((r00 * dx) + (r10 * dy)) / scale;
        var iy = ((r01 * dx) + (r11 * dy)) / scale;
        if (!double.IsFinite(ix) || !double.IsFinite(iy))
        {
            return false;
        }

        imagePoint = new Position(ix, iy);
        return true;
    }

    public static bool TryGetSafeDrawPoint(
        double x,
        double y,
        int imageWidth,
        int imageHeight,
        int margin,
        out (int X, int Y) point)
    {
        point = default;
        if (!double.IsFinite(x) || !double.IsFinite(y) || imageWidth <= 0 || imageHeight <= 0)
        {
            return false;
        }

        var safeMargin = Math.Max(0, margin);
        double minX = Math.Max(-MaxSafeOpenCvDrawCoord + SafeDrawHeadroom, -safeMargin);
        double maxX = Math.Min(MaxSafeOpenCvDrawCoord - SafeDrawHeadroom, (long)imageWidth - 1 + safeMargin);
        double minY = Math.Max(-MaxSafeOpenCvDrawCoord + SafeDrawHeadroom, -safeMargin);
        double maxY = Math.Min(MaxSafeOpenCvDrawCoord - SafeDrawHeadroom, (long)imageHeight - 1 + safeMargin);
        if (minX > maxX || minY > maxY || x < minX || x > maxX || y < minY || y > maxY)
        {
            return false;
        }

        point = ((int)Math.Round(x), (int)Math.Round(y));
        return true;
    }

    public static bool TryClipSegmentToViewport(
        double x0,
        double y0,
        double x1,
        double y1,
        int imageWidth,
        int imageHeight,
        int margin,
        out (int X, int Y) p0,
        out (int X, int Y) p1)
    {
        p0 = default;
        p1 = default;
        if (!double.IsFinite(x0) || !double.IsFinite(y0) ||
            !double.IsFinite(x1) || !double.IsFinite(y1) ||
            imageWidth <= 0 || imageHeight <= 0)
        {
            return false;
        }

        var safeMargin = Math.Max(0, margin);
        double minX = Math.Max(-MaxSafeOpenCvDrawCoord + SafeDrawHeadroom, -safeMargin);
        double maxX = Math.Min(MaxSafeOpenCvDrawCoord - SafeDrawHeadroom, (long)imageWidth - 1 + safeMargin);
        double minY = Math.Max(-MaxSafeOpenCvDrawCoord + SafeDrawHeadroom, -safeMargin);
        double maxY = Math.Min(MaxSafeOpenCvDrawCoord - SafeDrawHeadroom, (long)imageHeight - 1 + safeMargin);
        if (minX > maxX || minY > maxY)
        {
            return false;
        }

        double dx = x1 - x0, dy = y1 - y0;
        if (!double.IsFinite(dx) || !double.IsFinite(dy))
        {
            return false;
        }

        double t0 = 0.0, t1 = 1.0;
        if (!ClipEdge(-dx, x0 - minX, ref t0, ref t1) ||
            !ClipEdge(dx, maxX - x0, ref t0, ref t1) ||
            !ClipEdge(-dy, y0 - minY, ref t0, ref t1) ||
            !ClipEdge(dy, maxY - y0, ref t0, ref t1))
        {
            return false;
        }

        var cx0 = (int)Math.Round(Math.Clamp(x0 + (t0 * dx), minX, maxX));
        var cy0 = (int)Math.Round(Math.Clamp(y0 + (t0 * dy), minY, maxY));
        var cx1 = (int)Math.Round(Math.Clamp(x0 + (t1 * dx), minX, maxX));
        var cy1 = (int)Math.Round(Math.Clamp(y0 + (t1 * dy), minY, maxY));
        p0 = (cx0, cy0);
        p1 = (cx1, cy1);
        return true;
    }

    public static TranslationRotationCalibrationOverlayPlan BuildOverlayPlan(
        IReadOnlyList<TranslationRotationCalibrationPoint> points,
        IReadOnlyList<int> outlierPositions,
        IReadOnlyList<double[]>? matrix,
        int imageWidth,
        int imageHeight,
        int margin = DefaultDrawViewportMargin)
    {
        if (points is null || points.Count == 0 || imageWidth <= 0 || imageHeight <= 0)
        {
            return new TranslationRotationCalibrationOverlayPlan(
                Array.Empty<TranslationRotationCalibrationOverlayMarker>(),
                Array.Empty<TranslationRotationCalibrationOverlaySegment>());
        }

        var outliers = outlierPositions?.ToHashSet() ?? new HashSet<int>();
        var markers = new List<TranslationRotationCalibrationOverlayMarker>(points.Count);
        var segments = new List<TranslationRotationCalibrationOverlaySegment>(points.Count);

        for (var i = 0; i < points.Count; i++)
        {
            var pt = points[i];
            var isOutlier = outliers.Contains(i);

            if (matrix is not null &&
                TryProjectRobotToImage(matrix, pt.RobotX, pt.RobotY, out var reprojImgPt) &&
                TryClipSegmentToViewport(
                    pt.ImageX,
                    pt.ImageY,
                    reprojImgPt.X,
                    reprojImgPt.Y,
                    imageWidth,
                    imageHeight,
                    margin,
                    out var segStart,
                    out var segEnd) &&
                (segStart.X != segEnd.X || segStart.Y != segEnd.Y))
            {
                segments.Add(new TranslationRotationCalibrationOverlaySegment(
                    segStart.X,
                    segStart.Y,
                    segEnd.X,
                    segEnd.Y,
                    isOutlier));
            }

            if (TryGetSafeDrawPoint(pt.ImageX, pt.ImageY, imageWidth, imageHeight, margin, out var drawPt))
            {
                var labelX = Math.Clamp(drawPt.X + LabelOffsetX, -MaxSafeOpenCvDrawCoord + 8, MaxSafeOpenCvDrawCoord - 8);
                var labelY = Math.Clamp(drawPt.Y + LabelOffsetY, -MaxSafeOpenCvDrawCoord + 8, MaxSafeOpenCvDrawCoord - 8);
                markers.Add(new TranslationRotationCalibrationOverlayMarker(
                    drawPt.X,
                    drawPt.Y,
                    labelX,
                    labelY,
                    (pt.OriginalIndex + 1).ToString(CultureInfo.InvariantCulture),
                    isOutlier));
            }
        }

        return new TranslationRotationCalibrationOverlayPlan(markers, segments);
    }

    internal static bool TryGetOptionalInputEntry(
        IReadOnlyDictionary<string, object>? inputs,
        string portName,
        out bool hasExplicitKey,
        out bool hasNonNullValue,
        out object? value,
        out string error)
    {
        hasExplicitKey = false;
        hasNonNullValue = false;
        value = null;
        error = string.Empty;
        if (inputs is null)
        {
            return true;
        }

        var matchCount = 0;
        object? matchedValue = null;
        foreach (var kvp in inputs)
        {
            if (!kvp.Key.Equals(portName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            matchCount++;
            if (matchCount > 1)
            {
                return Fail($"Ambiguous duplicate input keys matching '{portName}'.", out error);
            }

            matchedValue = kvp.Value;
        }

        if (matchCount == 0)
        {
            return true;
        }

        hasExplicitKey = true;
        if (matchedValue is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined })
        {
            return true;
        }

        hasNonNullValue = true;
        value = matchedValue;
        return true;
    }

    public static bool TryReadStrictDoubleParam(Operator @operator, string paramName, double defaultValue, out double value)
    {
        var raw = FindRawParameter(@operator, paramName);
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined })
        {
            value = defaultValue;
            return true;
        }

        return TryParseStrictDouble(raw, out value);
    }

    public static bool TryReadStrictIntParam(Operator @operator, string paramName, int defaultValue, out int value)
    {
        var raw = FindRawParameter(@operator, paramName);
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined })
        {
            value = defaultValue;
            return true;
        }

        return TryParseStrictInt(raw, out value);
    }

    public static bool TryReadOptionalStringParam(Operator @operator, string paramName, out string value)
    {
        var raw = FindRawParameter(@operator, paramName);
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined })
        {
            value = string.Empty;
            return true;
        }

        if (raw is string text)
        {
            value = text.Trim();
            return true;
        }

        if (raw is JsonElement { ValueKind: JsonValueKind.String } je)
        {
            value = (je.GetString() ?? string.Empty).Trim();
            return true;
        }

        value = string.Empty;
        return false;
    }

    public static bool TryParseStrictDouble(object? raw, out double value)
    {
        value = double.NaN;
        switch (raw)
        {
            case null or bool:
                return false;
            case double d when double.IsFinite(d):
                value = d;
                return true;
            case float f when float.IsFinite(f):
                value = f;
                return true;
            case int i:
                value = i;
                return true;
            case long l:
                value = l;
                return true;
            case short s:
                value = s;
                return true;
            case ushort us:
                value = us;
                return true;
            case byte b:
                value = b;
                return true;
            case sbyte sb:
                value = sb;
                return true;
            case uint ui:
                value = ui;
                return true;
            case ulong ul:
                value = ul;
                return true;
            case decimal dec:
                value = (double)dec;
                return double.IsFinite(value);
            case JsonElement { ValueKind: JsonValueKind.Number } je when je.TryGetDouble(out var jd) && double.IsFinite(jd):
                value = jd;
                return true;
            case JsonElement { ValueKind: JsonValueKind.String } je:
                return TryParseInvariantDoubleString(je.GetString(), out value);
            case string str:
                return TryParseInvariantDoubleString(str, out value);
            default:
                return false;
        }
    }

    public static bool TryParseStrictInt(object? raw, out int value)
    {
        value = 0;
        switch (raw)
        {
            case null or bool:
                return false;
            case int i:
                value = i;
                return true;
            case short s:
                value = s;
                return true;
            case ushort us:
                value = us;
                return true;
            case byte b:
                value = b;
                return true;
            case sbyte sb:
                value = sb;
                return true;
            case uint ui when ui <= int.MaxValue:
                value = (int)ui;
                return true;
            case ulong ul when ul <= int.MaxValue:
                value = (int)ul;
                return true;
            case long l when l is >= int.MinValue and <= int.MaxValue:
                value = (int)l;
                return true;
            case double d when double.IsFinite(d) && d is >= int.MinValue and <= int.MaxValue && d == Math.Truncate(d):
                value = (int)d;
                return true;
            case float f when float.IsFinite(f) && f is >= int.MinValue and <= int.MaxValue && f == MathF.Truncate(f):
                value = (int)f;
                return true;
            case decimal dec when dec is >= int.MinValue and <= int.MaxValue && dec == decimal.Truncate(dec):
                value = (int)dec;
                return true;
            case JsonElement { ValueKind: JsonValueKind.Number } je:
                if (je.TryGetInt32(out value))
                {
                    return true;
                }

                if (je.TryGetDouble(out var jd) && double.IsFinite(jd) &&
                    jd is >= int.MinValue and <= int.MaxValue && jd == Math.Truncate(jd))
                {
                    value = (int)jd;
                    return true;
                }

                return false;
            case JsonElement { ValueKind: JsonValueKind.String } je:
                return TryParseInvariantIntString(je.GetString(), out value);
            case string str:
                return TryParseInvariantIntString(str, out value);
            default:
                return false;
        }
    }

    private static bool HasNonCollinearTriangle(
        IReadOnlyList<TranslationRotationCalibrationPoint> points,
        bool isSource)
    {
        var candidates = SelectWitnessIndices(points, isSource, maxCandidates: 48);
        for (var a = 0; a < candidates.Count - 2; a++)
        {
            var p0 = points[candidates[a]];
            double ax = isSource ? p0.ImageX : p0.RobotX;
            double ay = isSource ? p0.ImageY : p0.RobotY;

            for (var b = a + 1; b < candidates.Count - 1; b++)
            {
                var p1 = points[candidates[b]];
                double bx = isSource ? p1.ImageX : p1.RobotX;
                double by = isSource ? p1.ImageY : p1.RobotY;

                for (var c = b + 1; c < candidates.Count; c++)
                {
                    var p2 = points[candidates[c]];
                    double cx = isSource ? p2.ImageX : p2.RobotX;
                    double cy = isSource ? p2.ImageY : p2.RobotY;

                    if (IsTriangleNonCollinear(ax, ay, bx, by, cx, cy))
                    {
                        return true;
                    }
                }
            }
        }

        return false;
    }

    private static bool IsTriangleNonCollinear(
        double ax, double ay,
        double bx, double by,
        double cx, double cy)
    {
        double ux = bx - ax, uy = by - ay;
        double vx = cx - ax, vy = cy - ay;
        double wx = cx - bx, wy = cy - by;
        if (!double.IsFinite(ux) || !double.IsFinite(uy) ||
            !double.IsFinite(vx) || !double.IsFinite(vy) ||
            !double.IsFinite(wx) || !double.IsFinite(wy))
        {
            return false;
        }

        var ab = double.Hypot(ux, uy);
        var ac = double.Hypot(vx, vy);
        var bc = double.Hypot(wx, wy);
        var maxEdge = Math.Max(ab, Math.Max(ac, bc));
        if (!double.IsFinite(maxEdge) || maxEdge <= DegenerateThreshold)
        {
            return false;
        }

        double tux = ux / maxEdge, tuy = uy / maxEdge;
        double tvx = vx / maxEdge, tvy = vy / maxEdge;
        var normalizedDoubleArea = Math.Abs((tux * tvy) - (tuy * tvx));
        return double.IsFinite(normalizedDoubleArea) && normalizedDoubleArea > NormalizedTriangleAspectFloor;
    }

    private static IReadOnlyList<int> SelectWitnessIndices(
        IReadOnlyList<TranslationRotationCalibrationPoint> points,
        bool isSource,
        int maxCandidates)
    {
        if (points.Count <= maxCandidates)
        {
            return Enumerable.Range(0, points.Count).ToArray();
        }

        var selected = new HashSet<int>();
        AddSubsetExtrema(points, isSource, allowedMask: null, selected);

        if (points.Count > 8)
        {
            var xs = new double[points.Count];
            var ys = new double[points.Count];
            for (var i = 0; i < points.Count; i++)
            {
                xs[i] = isSource ? points[i].ImageX : points[i].RobotX;
                ys[i] = isSource ? points[i].ImageY : points[i].RobotY;
            }

            Array.Sort(xs);
            Array.Sort(ys);
            var mid = points.Count / 2;
            var medX = (points.Count & 1) == 1 ? xs[mid] : SafeMidpoint(xs[mid - 1], xs[mid]);
            var medY = (points.Count & 1) == 1 ? ys[mid] : SafeMidpoint(ys[mid - 1], ys[mid]);

            var radii = new double[points.Count];
            for (var i = 0; i < points.Count; i++)
            {
                var x = isSource ? points[i].ImageX : points[i].RobotX;
                var y = isSource ? points[i].ImageY : points[i].RobotY;
                radii[i] = double.Hypot(x - medX, y - medY);
            }

            var sortedRadii = (double[])radii.Clone();
            Array.Sort(sortedRadii);
            var q75 = sortedRadii[(int)((points.Count - 1) * 0.75)];
            var cutoff = Math.Max(DegenerateThreshold * 100.0, q75 * 16.0);
            var coreMask = new bool[points.Count];
            var coreCount = 0;
            for (var i = 0; i < points.Count; i++)
            {
                if (radii[i] <= cutoff)
                {
                    coreMask[i] = true;
                    coreCount++;
                }
            }

            if (coreCount >= 3 && coreCount < points.Count)
            {
                AddSubsetExtrema(points, isSource, coreMask, selected);
            }
        }

        var stride = Math.Max(1, points.Count / Math.Max(1, maxCandidates - selected.Count));
        for (var i = 0; i < points.Count && selected.Count < maxCandidates; i += stride)
        {
            selected.Add(i);
        }

        return selected.OrderBy(idx => idx).ToArray();
    }

    private static void AddSubsetExtrema(
        IReadOnlyList<TranslationRotationCalibrationPoint> points,
        bool isSource,
        bool[]? allowedMask,
        HashSet<int> selected)
    {
        var first = -1;
        for (var i = 0; i < points.Count; i++)
        {
            if (allowedMask is null || allowedMask[i])
            {
                first = i;
                break;
            }
        }

        if (first < 0)
        {
            return;
        }

        int minX = first, maxX = first, minY = first, maxY = first;
        for (var i = first + 1; i < points.Count; i++)
        {
            if (allowedMask is not null && !allowedMask[i])
            {
                continue;
            }

            var x = isSource ? points[i].ImageX : points[i].RobotX;
            var y = isSource ? points[i].ImageY : points[i].RobotY;
            if (x < (isSource ? points[minX].ImageX : points[minX].RobotX)) minX = i;
            if (x > (isSource ? points[maxX].ImageX : points[maxX].RobotX)) maxX = i;
            if (y < (isSource ? points[minY].ImageY : points[minY].RobotY)) minY = i;
            if (y > (isSource ? points[maxY].ImageY : points[maxY].RobotY)) maxY = i;
        }

        selected.UnionWith([minX, maxX, minY, maxY]);
        double ax = isSource ? points[minX].ImageX : points[minX].RobotX;
        double ay = isSource ? points[minX].ImageY : points[minX].RobotY;
        double bx = isSource ? points[maxX].ImageX : points[maxX].RobotX;
        double by = isSource ? points[maxX].ImageY : points[maxX].RobotY;
        if (Math.Abs(bx - ax) < Math.Abs((isSource ? points[maxY].ImageY : points[maxY].RobotY) - (isSource ? points[minY].ImageY : points[minY].RobotY)))
        {
            ax = isSource ? points[minY].ImageX : points[minY].RobotX;
            ay = isSource ? points[minY].ImageY : points[minY].RobotY;
            bx = isSource ? points[maxY].ImageX : points[maxY].RobotX;
            by = isSource ? points[maxY].ImageY : points[maxY].RobotY;
        }

        var bestC = -1;
        var bestAspect = -1.0;
        var baseLen = double.Hypot(bx - ax, by - ay);
        if (baseLen > DegenerateThreshold)
        {
            double ux = (bx - ax) / baseLen, uy = (by - ay) / baseLen;
            for (var i = 0; i < points.Count; i++)
            {
                if (allowedMask is not null && !allowedMask[i])
                {
                    continue;
                }

                var cx = isSource ? points[i].ImageX : points[i].RobotX;
                var cy = isSource ? points[i].ImageY : points[i].RobotY;
                var vx = (cx - ax) / baseLen;
                var vy = (cy - ay) / baseLen;
                var aspect = Math.Abs((ux * vy) - (uy * vx));
                if (double.IsFinite(aspect) && aspect > bestAspect)
                {
                    bestAspect = aspect;
                    bestC = i;
                }
            }
        }

        if (bestC >= 0)
        {
            selected.Add(bestC);
        }
    }

    private static double SafeMidpoint(double lower, double upper) =>
        (lower < 0.0) != (upper < 0.0)
            ? (lower + upper) * 0.5
            : lower + ((upper - lower) * 0.5);

    private static bool TryFitNone(
        IReadOnlyList<TranslationRotationCalibrationPoint> points,
        TranslationRotationCalibrationSolveMethod method,
        TranslationRotationCalibrationAngleConstraint angleConstraint,
        out TranslationRotationCalibrationFitResult result,
        out string error)
    {
        if (!TrySolveTransform(points, method, angleConstraint, out var matrix, out var scale, out error))
        {
            result = null!;
            return false;
        }

        var residuals = ComputeResiduals(points, matrix);
        var inliers = Enumerable.Range(0, points.Count).ToArray();
        result = new TranslationRotationCalibrationFitResult(
            matrix,
            scale,
            residuals,
            inliers,
            Array.Empty<int>(),
            Iterations: 1,
            Converged: true,
            TerminationReason: "least_squares_complete");
        return true;
    }

    private static bool TryFitRansac(
        IReadOnlyList<TranslationRotationCalibrationPoint> points,
        TranslationRotationCalibrationConfiguration configuration,
        TranslationRotationCalibrationAngleResolution angleResolution,
        CancellationToken cancellationToken,
        out TranslationRotationCalibrationFitResult result,
        out string error)
    {
        var eligible = angleResolution.EligiblePositions;
        var minimumInliers = Math.Max(3, (int)Math.Ceiling(eligible.Count * configuration.MinInlierRatio));
        if (eligible.Count < minimumInliers)
        {
            return FailFit(out result, out error, $"RANSAC has only {eligible.Count} angle-compatible points; requires {minimumInliers}.");
        }

        int[]? bestInliers = null;
        var bestRmsError = double.PositiveInfinity;
        var iterations = 0;

        foreach (var sample in CreateRansacSamples(eligible, configuration.MaxIterations))
        {
            cancellationToken.ThrowIfCancellationRequested();
            iterations++;
            var samplePoints = sample.Select(position => points[position]).ToArray();
            if (!TryValidatePointGeometry(samplePoints, out _) ||
                !TrySolveTransform(samplePoints, configuration.SolveMethod, angleResolution.Constraint, out var candidate, out _, out _))
            {
                continue;
            }

            var residuals = ComputeResiduals(points, candidate);
            var inliers = eligible
                .Where(position => double.IsFinite(residuals[position]) && residuals[position] <= configuration.ResidualThreshold)
                .ToArray();
            if (inliers.Length < minimumInliers)
            {
                continue;
            }

            var candidateStats = ComputeErrorStats(residuals, inliers);
            if (!double.IsFinite(candidateStats.RmsError))
            {
                continue;
            }

            if (bestInliers is null || inliers.Length > bestInliers.Length ||
                (inliers.Length == bestInliers.Length && candidateStats.RmsError < bestRmsError))
            {
                bestInliers = inliers;
                bestRmsError = candidateStats.RmsError;
            }
        }

        if (bestInliers is null)
        {
            return FailFit(
                out result,
                out error,
                $"RANSAC found no stable consensus with threshold {Format(configuration.ResidualThreshold)} and minimum {minimumInliers} inliers.");
        }

        if (!TryRefitConsensus(
                points,
                configuration,
                angleResolution.Constraint,
                angleResolution.EligiblePositions,
                bestInliers,
                minimumInliers,
                out var matrix,
                out var scale,
                out var finalInliers,
                out error))
        {
            result = null!;
            return false;
        }

        var finalResiduals = ComputeResiduals(points, matrix);
        var inlierSet = finalInliers.ToHashSet();
        var outliers = Enumerable.Range(0, points.Count).Where(position => !inlierSet.Contains(position)).ToArray();
        result = new TranslationRotationCalibrationFitResult(
            matrix,
            scale,
            finalResiduals,
            finalInliers,
            outliers,
            iterations,
            Converged: true,
            TerminationReason: "best_consensus_refit");
        return true;
    }

    private static bool TryRefitConsensus(
        IReadOnlyList<TranslationRotationCalibrationPoint> points,
        TranslationRotationCalibrationConfiguration configuration,
        TranslationRotationCalibrationAngleConstraint angleConstraint,
        IReadOnlyList<int> eligiblePositions,
        IReadOnlyList<int> initialInliers,
        int minimumInliers,
        out double[][] matrix,
        out double scale,
        out int[] finalInliers,
        out string error)
    {
        var inliers = initialInliers.ToArray();
        matrix = Array.Empty<double[]>();
        scale = 1.0;

        for (var pass = 0; pass < 2; pass++)
        {
            var inlierPoints = inliers.Select(position => points[position]).ToArray();
            if (!TryValidatePointGeometry(inlierPoints, out var geometryError))
            {
                finalInliers = Array.Empty<int>();
                return Fail($"RANSAC consensus refit is degenerate: {geometryError}", out error);
            }

            if (!TrySolveTransform(inlierPoints, configuration.SolveMethod, angleConstraint, out matrix, out scale, out var solveError))
            {
                finalInliers = Array.Empty<int>();
                return Fail($"RANSAC consensus refit failed: {solveError}", out error);
            }

            var residuals = ComputeResiduals(points, matrix);
            inliers = eligiblePositions
                .Where(position => double.IsFinite(residuals[position]) && residuals[position] <= configuration.ResidualThreshold)
                .ToArray();
            if (inliers.Length < minimumInliers)
            {
                finalInliers = Array.Empty<int>();
                return Fail($"RANSAC consensus collapsed to {inliers.Length} inliers; requires {minimumInliers}.", out error);
            }
        }

        finalInliers = inliers;
        error = string.Empty;
        return true;
    }

    private static bool TryFitHuber(
        IReadOnlyList<TranslationRotationCalibrationPoint> points,
        TranslationRotationCalibrationConfiguration configuration,
        TranslationRotationCalibrationAngleResolution angleResolution,
        CancellationToken cancellationToken,
        out TranslationRotationCalibrationFitResult result,
        out string error)
    {
        var eligibleSet = angleResolution.EligiblePositions.ToHashSet();
        var minimumInliers = Math.Max(3, (int)Math.Ceiling(eligibleSet.Count * configuration.MinInlierRatio));
        var weights = Enumerable.Range(0, points.Count)
            .Select(index => eligibleSet.Contains(index) ? 1.0 : 0.0)
            .ToArray();
        double[][]? previousMatrix = null;
        var matrix = Array.Empty<double[]>();
        var scale = 1.0;
        var converged = false;
        var iterations = 0;

        for (var iteration = 1; iteration <= configuration.MaxIterations; iteration++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            iterations = iteration;
            if (!TrySolveWeightedTransform(
                    points,
                    weights,
                    configuration.SolveMethod,
                    angleResolution.Constraint,
                    out matrix,
                    out scale,
                    out error))
            {
                result = null!;
                return false;
            }

            var residuals = ComputeResiduals(points, matrix);
            var updated = new double[points.Count];
            var maxWeightChange = 0.0;
            for (var i = 0; i < points.Count; i++)
            {
                if (!eligibleSet.Contains(i))
                {
                    updated[i] = 0.0;
                    continue;
                }

                var r = residuals[i];
                if (!double.IsFinite(r))
                {
                    return FailFit(out result, out error, "Huber IRLS encountered non-finite reprojection residual.");
                }

                updated[i] = r <= configuration.HuberDelta
                    ? 1.0
                    : configuration.HuberDelta / Math.Max(r, DegenerateThreshold);
                maxWeightChange = Math.Max(maxWeightChange, Math.Abs(updated[i] - weights[i]));
            }

            var matrixChange = previousMatrix is null ? double.PositiveInfinity : MatrixDistance(previousMatrix, matrix);
            weights = updated;
            previousMatrix = matrix.Select(row => row.ToArray()).ToArray();
            if (matrixChange <= 1e-10 && maxWeightChange <= 1e-6)
            {
                converged = true;
                break;
            }
        }

        if (!converged)
        {
            return FailFit(out result, out error, $"Huber IRLS did not converge within {configuration.MaxIterations} iterations.");
        }

        var finalResiduals = ComputeResiduals(points, matrix);
        var inliers = Enumerable.Range(0, points.Count)
            .Where(position => eligibleSet.Contains(position) &&
                               double.IsFinite(finalResiduals[position]) &&
                               finalResiduals[position] <= configuration.ResidualThreshold)
            .ToArray();
        if (inliers.Length < minimumInliers)
        {
            return FailFit(out result, out error, $"Huber retained {inliers.Length} inliers; requires {minimumInliers}.");
        }

        var inlierSet = inliers.ToHashSet();
        var outliers = Enumerable.Range(0, points.Count).Where(position => !inlierSet.Contains(position)).ToArray();
        result = new TranslationRotationCalibrationFitResult(
            matrix,
            scale,
            finalResiduals,
            inliers,
            outliers,
            iterations,
            Converged: true,
            TerminationReason: "huber_weights_converged");
        error = string.Empty;
        return true;
    }

    private static IEnumerable<int[]> CreateRansacSamples(IReadOnlyList<int> eligible, int maxIterations)
    {
        if (eligible.Count >= 3 && eligible.Count <= 250)
        {
            var combinationCount = (long)eligible.Count * (eligible.Count - 1) * (eligible.Count - 2) / 6;
            if (combinationCount <= maxIterations)
            {
                for (var a = 0; a < eligible.Count - 2; a++)
                for (var b = a + 1; b < eligible.Count - 1; b++)
                for (var c = b + 1; c < eligible.Count; c++)
                {
                    yield return new[] { eligible[a], eligible[b], eligible[c] };
                }

                yield break;
            }
        }
        else if (eligible.Count < 3)
        {
            yield break;
        }

        var random = new Random(DeterministicRansacSeed);
        var seen = new HashSet<(int, int, int)>();
        var maxAttempts = (long)maxIterations * 20L;
        long attempts = 0;
        while (seen.Count < maxIterations && attempts < maxAttempts)
        {
            attempts++;
            var sample = new[]
            {
                eligible[random.Next(eligible.Count)],
                eligible[random.Next(eligible.Count)],
                eligible[random.Next(eligible.Count)]
            };
            Array.Sort(sample);
            if (sample[0] == sample[1] || sample[1] == sample[2] || !seen.Add((sample[0], sample[1], sample[2])))
            {
                continue;
            }

            yield return sample;
        }
    }

    private static List<string> BuildDiagnostics(
        TranslationRotationCalibrationConfiguration configuration,
        TranslationRotationCalibrationParseDiagnostics parseDiagnostics,
        int validPointCount,
        TranslationRotationCalibrationFitResult fit,
        TranslationRotationCalibrationErrorStats inlierStats,
        TranslationRotationCalibrationErrorStats allStats,
        double solvedRotationDeg,
        bool accepted,
        int[] inlierOriginalIndices,
        int[] outlierOriginalIndices,
        Dictionary<int, double> residualOutput,
        TranslationRotationCalibrationAngleResolution angleResolution)
    {
        var diagnostics = new List<string>
        {
            $"method={configuration.SolveMethod}",
            $"robust_mode={configuration.RobustMode}",
            $"estimated_scale={Format(fit.Scale)}",
            $"estimated_rotation_deg={Format(solvedRotationDeg)}",
            $"accepted={accepted}"
        };

        if (configuration.RobustMode != TranslationRotationCalibrationRobustMode.None)
        {
            diagnostics.AddRange([
                $"input_sample_count={parseDiagnostics.InputCount}",
                $"valid_sample_count={validPointCount}",
                $"invalid_sample_count={parseDiagnostics.Issues.Count}",
                $"iterations={fit.Iterations}",
                $"converged={fit.Converged}",
                $"termination_reason={fit.TerminationReason}",
                $"inlier_count={fit.InlierPositions.Count}",
                $"outlier_count={fit.OutlierPositions.Count}",
                $"inlier_indices={JsonSerializer.Serialize(inlierOriginalIndices)}",
                $"outlier_indices={JsonSerializer.Serialize(outlierOriginalIndices)}",
                $"residuals={JsonSerializer.Serialize(residualOutput)}",
                $"inlier_rms_error={Format(inlierStats.RmsError)}",
                $"inlier_max_error={Format(inlierStats.MaxError)}",
                $"all_sample_rms_error={Format(allStats.RmsError)}",
                $"all_sample_max_error={Format(allStats.MaxError)}"
            ]);
        }
        else if (parseDiagnostics.Issues.Count > 0)
        {
            diagnostics.Add($"input_sample_count={parseDiagnostics.InputCount}");
            diagnostics.Add($"valid_sample_count={validPointCount}");
            diagnostics.Add($"invalid_sample_count={parseDiagnostics.Issues.Count}");
        }

        diagnostics.AddRange(parseDiagnostics.Issues.Select(issue => $"invalid_sample={issue}"));
        if (angleResolution.Constraint.HasConstraint)
        {
            diagnostics.Add("input_angle_present=true");
            diagnostics.Add($"angle_constraint_deg={Format(angleResolution.Constraint.RotationDeg)}");
            diagnostics.Add($"angle_spread_deg={Format(angleResolution.Constraint.MaxDeviationDeg)}");
            diagnostics.Add($"angle_outlier_indices={JsonSerializer.Serialize(angleResolution.AngleOutlierOriginalIndices)}");
        }

        return diagnostics;
    }

    private static bool TryParseCalibrationPointsFromJsonString(
        string json,
        List<TranslationRotationCalibrationPoint> points,
        out TranslationRotationCalibrationParseDiagnostics diagnostics)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            diagnostics = new TranslationRotationCalibrationParseDiagnostics(0, Array.Empty<string>());
            return false;
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            return TryParseCalibrationPointsFromJsonElement(doc.RootElement, points, out diagnostics);
        }
        catch (JsonException ex)
        {
            diagnostics = new TranslationRotationCalibrationParseDiagnostics(0, [$"json:{ex.Message}"]);
            return false;
        }
    }

    private static bool TryParseCalibrationPointsFromJsonElement(
        JsonElement root,
        List<TranslationRotationCalibrationPoint> points,
        out TranslationRotationCalibrationParseDiagnostics diagnostics)
    {
        if (root.ValueKind != JsonValueKind.Array)
        {
            diagnostics = new TranslationRotationCalibrationParseDiagnostics(0, ["root:not_array"]);
            return false;
        }

        var issues = new List<string>();
        var inputCount = 0;
        var hasMalformedAngle = false;

        foreach (var item in root.EnumerateArray())
        {
            var originalIndex = inputCount++;
            if (!TryParseSingleJsonSample(item, originalIndex, out var point, out var issue, out var angleMalformed))
            {
                issues.Add(issue);
                if (angleMalformed)
                {
                    hasMalformedAngle = true;
                }
                continue;
            }

            points.Add(point);
        }

        diagnostics = new TranslationRotationCalibrationParseDiagnostics(inputCount, issues, hasMalformedAngle);
        return points.Count > 0;
    }

    private static bool TryParseSingleJsonSample(
        JsonElement item,
        int originalIndex,
        out TranslationRotationCalibrationPoint point,
        out string issue,
        out bool angleMalformed)
    {
        point = null!;
        issue = string.Empty;
        angleMalformed = false;

        if (item.ValueKind != JsonValueKind.Object)
        {
            issue = $"{originalIndex}:not_object";
            return false;
        }

        if (!TryGetJsonCoordinate(item, "imageX", "pixelX", out var imageX) ||
            !TryGetJsonCoordinate(item, "imageY", "pixelY", out var imageY) ||
            !TryGetJsonCoordinate(item, "robotX", "worldX", out var robotX) ||
            !TryGetJsonCoordinate(item, "robotY", "worldY", out var robotY))
        {
            issue = $"{originalIndex}:required_coordinate_missing_or_nonfinite";
            return false;
        }

        double? angle = null;
        if (TryFindJsonProperty(item, "angle", out var angleElement) ||
            TryFindJsonProperty(item, "angleDeg", out angleElement) ||
            TryFindJsonProperty(item, "rotationDeg", out angleElement))
        {
            if (angleElement.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
            {
                if (!TryConvertStrictJsonNumber(angleElement, out var parsedAngle))
                {
                    issue = $"{originalIndex}:angle_invalid";
                    angleMalformed = true;
                    return false;
                }

                angle = NormalizeAngleDegrees(parsedAngle);
            }
        }

        point = new TranslationRotationCalibrationPoint(originalIndex, imageX, imageY, robotX, robotY, angle);
        return true;
    }

    private static bool TryParseSingleObjectSample(
        object? rawItem,
        int originalIndex,
        out TranslationRotationCalibrationPoint point,
        out string issue,
        out bool angleMalformed)
    {
        point = null!;
        issue = string.Empty;
        angleMalformed = false;

        if (rawItem is null)
        {
            issue = $"{originalIndex}:not_object";
            return false;
        }

        if (rawItem is TranslationRotationCalibrationPoint typed)
        {
            if (!double.IsFinite(typed.ImageX) || !double.IsFinite(typed.ImageY) ||
                !double.IsFinite(typed.RobotX) || !double.IsFinite(typed.RobotY))
            {
                issue = $"{originalIndex}:required_coordinate_missing_or_nonfinite";
                return false;
            }

            if (typed.AngleDeg.HasValue && !double.IsFinite(typed.AngleDeg.Value))
            {
                issue = $"{originalIndex}:angle_invalid";
                angleMalformed = true;
                return false;
            }

            var normalizedAngle = typed.AngleDeg.HasValue
                ? NormalizeAngleDegrees(typed.AngleDeg.Value)
                : (double?)null;
            point = new TranslationRotationCalibrationPoint(
                originalIndex,
                typed.ImageX,
                typed.ImageY,
                typed.RobotX,
                typed.RobotY,
                normalizedAngle);
            return true;
        }

        if (rawItem is JsonElement je)
        {
            return TryParseSingleJsonSample(je, originalIndex, out point, out issue, out angleMalformed);
        }

        if (!TryConvertToCaseInsensitiveDictionary(rawItem, out var dict))
        {
            issue = $"{originalIndex}:not_object";
            return false;
        }

        if (!TryGetDictCoordinate(dict, "imageX", "pixelX", out var imageX) ||
            !TryGetDictCoordinate(dict, "imageY", "pixelY", out var imageY) ||
            !TryGetDictCoordinate(dict, "robotX", "worldX", out var robotX) ||
            !TryGetDictCoordinate(dict, "robotY", "worldY", out var robotY))
        {
            issue = $"{originalIndex}:required_coordinate_missing_or_nonfinite";
            return false;
        }

        double? angle = null;
        if (TryFindDictEntry(dict, out var rawAngle, "angle", "angleDeg", "rotationDeg") &&
            rawAngle is not null and not JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined })
        {
            if (!TryParseStrictDouble(rawAngle, out var parsedAngle))
            {
                issue = $"{originalIndex}:angle_invalid";
                angleMalformed = true;
                return false;
            }

            angle = NormalizeAngleDegrees(parsedAngle);
        }

        point = new TranslationRotationCalibrationPoint(originalIndex, imageX, imageY, robotX, robotY, angle);
        return true;
    }

    private static bool TryGetJsonCoordinate(JsonElement obj, string primaryName, string fallbackName, out double value)
    {
        value = double.NaN;
        if (TryFindJsonProperty(obj, primaryName, out var primaryElement))
        {
            return TryConvertStrictJsonNumber(primaryElement, out value);
        }

        if (TryFindJsonProperty(obj, fallbackName, out var fallbackElement))
        {
            return TryConvertStrictJsonNumber(fallbackElement, out value);
        }

        return false;
    }

    private static bool TryFindJsonProperty(JsonElement obj, string name, out JsonElement value)
    {
        foreach (var property in obj.EnumerateObject())
        {
            if (property.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    private static bool TryConvertStrictJsonNumber(JsonElement element, out double value)
    {
        value = double.NaN;
        if (element.ValueKind == JsonValueKind.Number)
        {
            return element.TryGetDouble(out value) && double.IsFinite(value);
        }

        if (element.ValueKind == JsonValueKind.String)
        {
            return TryParseInvariantDoubleString(element.GetString(), out value);
        }

        return false;
    }

    private static bool TryGetDictCoordinate(
        IReadOnlyDictionary<string, object?> dict,
        string primaryKey,
        string fallbackKey,
        out double value)
    {
        value = double.NaN;
        if (dict.TryGetValue(primaryKey, out var primaryRaw))
        {
            return TryParseStrictDouble(primaryRaw, out value);
        }

        if (dict.TryGetValue(fallbackKey, out var fallbackRaw))
        {
            return TryParseStrictDouble(fallbackRaw, out value);
        }

        return false;
    }

    private static bool TryFindDictEntry(
        IReadOnlyDictionary<string, object?> dict,
        out object? value,
        params string[] keys)
    {
        foreach (var key in keys)
        {
            if (dict.TryGetValue(key, out value))
            {
                return true;
            }
        }

        value = null;
        return false;
    }

    private static bool TryConvertToCaseInsensitiveDictionary(object raw, out Dictionary<string, object?> normalized)
    {
        if (raw is IDictionary<string, object> genericObjDict)
        {
            normalized = new Dictionary<string, object?>(genericObjDict.Count, StringComparer.OrdinalIgnoreCase);
            foreach (var (k, v) in genericObjDict) normalized[k] = v;
            return true;
        }

        if (raw is IDictionary<string, object?> nullableObjDict)
        {
            normalized = new Dictionary<string, object?>(nullableObjDict.Count, StringComparer.OrdinalIgnoreCase);
            foreach (var (k, v) in nullableObjDict) normalized[k] = v;
            return true;
        }

        if (raw is IReadOnlyDictionary<string, object> roObjDict)
        {
            normalized = new Dictionary<string, object?>(roObjDict.Count, StringComparer.OrdinalIgnoreCase);
            foreach (var (k, v) in roObjDict) normalized[k] = v;
            return true;
        }

        if (raw is IReadOnlyDictionary<string, object?> roNullableDict)
        {
            normalized = new Dictionary<string, object?>(roNullableDict.Count, StringComparer.OrdinalIgnoreCase);
            foreach (var (k, v) in roNullableDict) normalized[k] = v;
            return true;
        }

        if (raw is IDictionary legacyDict)
        {
            normalized = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            foreach (DictionaryEntry entry in legacyDict)
            {
                if (entry.Key?.ToString() is { Length: > 0 } key)
                {
                    normalized[key] = entry.Value;
                }
            }

            return true;
        }

        normalized = null!;
        return false;
    }

    private static bool TryComputeBoundingBoxDiagonal(
        IReadOnlyList<TranslationRotationCalibrationPoint> points,
        bool isSource,
        out double diagonal,
        out double maxAbsCoordinate,
        out bool spanOverflow)
    {
        diagonal = 0.0;
        maxAbsCoordinate = 0.0;
        spanOverflow = false;

        double minX = double.PositiveInfinity, maxX = double.NegativeInfinity;
        double minY = double.PositiveInfinity, maxY = double.NegativeInfinity;
        for (var i = 0; i < points.Count; i++)
        {
            var x = isSource ? points[i].ImageX : points[i].RobotX;
            var y = isSource ? points[i].ImageY : points[i].RobotY;
            if (x < minX) minX = x;
            if (x > maxX) maxX = x;
            if (y < minY) minY = y;
            if (y > maxY) maxY = y;

            var mag = Math.Max(Math.Abs(x), Math.Abs(y));
            if (mag > maxAbsCoordinate) maxAbsCoordinate = mag;
        }

        double dx = maxX - minX, dy = maxY - minY;
        if (!double.IsFinite(dx) || !double.IsFinite(dy))
        {
            spanOverflow = true;
            return false;
        }

        diagonal = double.Hypot(dx, dy);
        return double.IsFinite(diagonal);
    }

    private static bool IsScaledVarianceBelowThreshold(double totalWeight, double tildeVar, int expCoord)
    {
        var totalExp = 2L * expCoord;
        if (totalExp > 100L)
        {
            return false;
        }

        if (totalExp < -1074L)
        {
            return true;
        }

        var unscaledVar = Math.ScaleB(totalWeight * tildeVar, (int)totalExp);
        return !double.IsFinite(unscaledVar) || unscaledVar <= DegenerateThreshold;
    }

    private static bool IsScaledSingularValueBelowThreshold(double totalWeight, double tildeSigma0, int expSrc, int expDst)
    {
        var totalExp = (long)expSrc + expDst;
        if (totalExp > 100L)
        {
            return false;
        }

        if (totalExp < -1074L)
        {
            return true;
        }

        var unscaledSigma0 = Math.ScaleB(totalWeight * tildeSigma0, (int)totalExp);
        return !double.IsFinite(unscaledSigma0) || unscaledSigma0 <= DegenerateThreshold;
    }

    private static bool TryCircularMean(IEnumerable<double> angles, out double mean)
    {
        var values = angles.ToArray();
        var sumCos = values.Sum(angle => Math.Cos(angle * (Math.PI / 180.0)));
        var sumSin = values.Sum(angle => Math.Sin(angle * (Math.PI / 180.0)));
        if (values.Length == 0 ||
            (Math.Abs(sumCos) <= DegenerateThreshold && Math.Abs(sumSin) <= DegenerateThreshold))
        {
            mean = 0.0;
            return false;
        }

        mean = NormalizeAngleDegrees(Math.Atan2(sumSin, sumCos) * (180.0 / Math.PI));
        return double.IsFinite(mean);
    }

    private static double MatrixDistance(IReadOnlyList<double[]> first, IReadOnlyList<double[]> second)
    {
        var maximum = 0.0;
        for (var row = 0; row < 2; row++)
        for (var column = 0; column < 3; column++)
        {
            var a = first[row][column];
            var b = second[row][column];
            var scale = Math.Max(1.0, Math.Max(Math.Abs(a), Math.Abs(b)));
            var relDiff = Math.Abs((a / scale) - (b / scale));
            if (relDiff > maximum)
            {
                maximum = relDiff;
            }
        }

        return maximum;
    }

    private static bool ClipEdge(double p, double q, ref double t0, ref double t1)
    {
        if (Math.Abs(p) <= 1e-18)
        {
            return q >= 0.0;
        }

        var r = q / p;
        if (!double.IsFinite(r))
        {
            return false;
        }

        if (p < 0.0)
        {
            if (r > t1) return false;
            if (r > t0) t0 = r;
        }
        else
        {
            if (r < t0) return false;
            if (r < t1) t1 = r;
        }

        return true;
    }

    private static bool TryParseInvariantDoubleString(string? text, out double value)
    {
        value = double.NaN;
        return !string.IsNullOrWhiteSpace(text) &&
               double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value) &&
               double.IsFinite(value);
    }

    private static bool TryParseInvariantIntString(string? text, out int value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var trimmed = text.Trim();
        if (int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
        {
            return true;
        }

        if (decimal.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var dec) &&
            dec is >= int.MinValue and <= int.MaxValue && dec == decimal.Truncate(dec))
        {
            value = (int)dec;
            return true;
        }

        return false;
    }

    private static string? ExtractRawString(object? raw) =>
        raw switch
        {
            string s => s,
            JsonElement { ValueKind: JsonValueKind.String } je => je.GetString(),
            _ => null
        };

    private static object? FindRawParameter(Operator @operator, string paramName) =>
        @operator.Parameters.FirstOrDefault(p => p.Name.Equals(paramName, StringComparison.OrdinalIgnoreCase))?.Value;

    private static bool AreAllFinite(IReadOnlyList<double> values)
    {
        for (var i = 0; i < values.Count; i++)
        {
            if (!double.IsFinite(values[i]))
            {
                return false;
            }
        }

        return true;
    }

    private static double NormalizeAngleDegrees(double angle)
    {
        var normalized = angle % 360.0;
        if (normalized <= -180.0) normalized += 360.0;
        else if (normalized > 180.0) normalized -= 360.0;
        return normalized;
    }

    private static double AngularDistanceDegrees(double first, double second) =>
        Math.Abs(NormalizeAngleDegrees(first - second));

    private static string Format(double value) =>
        value.ToString("G17", CultureInfo.InvariantCulture);

    private static bool Fail(string message, out string error)
    {
        error = message;
        return false;
    }

    private static bool FailFit(
        out TranslationRotationCalibrationFitResult result,
        out string error,
        string message)
    {
        result = null!;
        error = message;
        return false;
    }
}

public sealed class TranslationRotationCalibrationImageContractProvider : IOperatorImageContractProvider
{
    private static readonly string[] AllowedDepths =
    [
        TranslationRotationCalibrationCore.DepthCv8U,
        TranslationRotationCalibrationCore.DepthCv16U,
        TranslationRotationCalibrationCore.DepthCv32F
    ];

    private static readonly string[] RejectedDepths = ["CV_8S", "CV_16S", "CV_32S", "CV_64F"];

    public IReadOnlyList<ImageInputContract> GetContracts(
        OperatorType operatorType,
        IReadOnlyList<string> imageInputPorts,
        OperatorLifecycle lifecycle)
    {
        var variants = new List<ImageContractVariant>(28);
        foreach (var depth in AllowedDepths)
        {
            var isFloatDepth = depth == TranslationRotationCalibrationCore.DepthCv32F;
            foreach (var channels in new[] { 1, 3, 4 })
            {
                var isDirectBgr8 = depth == TranslationRotationCalibrationCore.DepthCv8U && channels == 3;
                variants.Add(new ImageContractVariant(
                    "Default",
                    depth,
                    channels,
                    "Optional reference image is normalized via EnsureBgr8VisualizationCanvas to CV_8UC3 for safe viewport-clipped inlier and outlier calibration overlay.",
                    ImageContractAdmission.Allowed,
                    isDirectBgr8
                        ? ImageContractVerification.VerifiedSupport
                        : ImageContractVerification.VerifiedConversion,
                    isDirectBgr8
                        ? "CV_8UC3 clones directly as the 8-bit BGR visualization canvas."
                        : "CV_8U C1/C4 convert via GRAY2BGR/BGRA2BGR; CV_16U and CV_32F convert to single-channel grayscale and apply per-frame affine intensity range scaling to [0, 255] before GRAY2BGR canvas expansion.",
                    "Optional visualization Image output is always CV_8UC3; 2D rigid/similarity calibration math runs in IEEE-754 double precision.",
                    "IEEE-754 double-precision coordinate domain for calibration solver; 8-bit BGR visualization canvas domain for clipped overlay rendering.",
                    isFloatDepth
                        ? ImageContractInputValuePolicy.RejectNonFinite
                        : ImageContractInputValuePolicy.Any,
                    isFloatDepth
                        ? TranslationRotationCalibrationCore.FailureCodeNonFiniteInput
                        : TranslationRotationCalibrationCore.FailureCodeDepthUnsupported,
                    "E2_OPERATOR_AND_PACKAGE_TESTS"));
            }

            variants.Add(CreateRejected(
                depth,
                2,
                "Unsupported 2-channel reference image layout; expected 1-channel grayscale, 3-channel BGR, or 4-channel BGRA.",
                TranslationRotationCalibrationCore.FailureCodeChannelsUnsupported));
        }

        foreach (var depth in RejectedDepths)
        {
            foreach (var channels in new[] { 1, 2, 3, 4 })
            {
                variants.Add(CreateRejected(
                    depth,
                    channels,
                    channels == 2
                        ? "Unsupported 2-channel reference image layout; expected 1-channel grayscale, 3-channel BGR, or 4-channel BGRA."
                        : "Signed integer and 64-bit floating-point bit depths are outside the verified BGR8 calibration visualization canvas contract.",
                    channels == 2
                        ? TranslationRotationCalibrationCore.FailureCodeChannelsUnsupported
                        : TranslationRotationCalibrationCore.FailureCodeDepthUnsupported));
            }
        }

        return imageInputPorts.Select(port => new ImageInputContract(
            port,
            AllowedDepths,
            [1, 3, 4],
            [TranslationRotationCalibrationCore.DepthCv8U],
            "Verified support for optional CV_8U, CV_16U, and finite CV_32F grayscale (C1), BGR (C3), and BGRA (C4) reference images.",
            "CV_8U C1/C4 convert to CV_8UC3 via GRAY2BGR/BGRA2BGR; CV_16U and CV_32F convert to grayscale and apply per-frame affine intensity range scaling to [0, 255] CV_8UC3 visualization canvas via OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas.",
            "Optional visualization Image output is always CV_8UC3.",
            "8-bit BGR visualization canvas domain; solver geometry uses IEEE-754 double-precision coordinates.",
            variants,
            "RejectNaNAndInfinityForFloatingVariants",
            TranslationRotationCalibrationCore.FailureCodeDepthUnsupported,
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
            "No output; rejected before calibration visualization rendering.",
            "Not applicable.",
            ImageContractInputValuePolicy.Any,
            failureCode,
            "E2_OPERATOR_AND_PACKAGE_TESTS");
}
