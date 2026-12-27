// CoordinateTransformCore.cs
// 零原生 OpenCV 依赖的二维像素到物理坐标变换纯托管核心与图像契约提供器：
// 1. PixelX / PixelY / Point / Points 严格失败关闭解析（InvariantCulture + NumberStyles.Float，拒绝千分位、bool、NaN/Infinity 与异常静默回退）
// 2. ScaleOffset / Similarity / Affine (2x3) 与 Homography (3x3) 尺度不变奇异性门禁
// 3. 齐次透视射影分母 |w| <= max(1e-12, 1e-12 * (|h20*x| + |h21*y| + |h22|)) 退化无穷远点拦截
// 4. OpenCV XY_SHIFT=16 ([-16384, 16384]) 安全视口叠加绘制规划与 28 变体权威图像输入契约

using System.Collections;
using System.Globalization;
using System.Numerics;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Calibration;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

internal enum CoordinateTransformInputSourceMode
{
    ParametersFallback = 0,
    ScalarInputPorts = 1,
    CompositePointInput = 2,
    BatchPointsInput = 3
}

internal readonly record struct CoordinateTransformPoint2D(double X, double Y)
{
    public Position ToPosition() => new(X, Y);
}

internal readonly record struct CoordinateTransformResolvedInput(
    CoordinateTransformInputSourceMode SourceMode,
    CoordinateTransformPoint2D PrimaryPixelPoint,
    IReadOnlyList<CoordinateTransformPoint2D> PixelPoints)
{
    public bool IsBatch => SourceMode == CoordinateTransformInputSourceMode.BatchPointsInput;
}

internal readonly record struct CoordinateTransformMatrix2D(
    TransformModelV2 Model,
    double M00, double M01, double M02,
    double M10, double M11, double M12,
    double M20, double M21, double M22)
{
    public bool IsHomography => Model == TransformModelV2.Homography;
}

internal readonly record struct CoordinateTransformResult(
    double PixelX,
    double PixelY,
    double PhysicalX,
    double PhysicalY,
    TransformModelV2 TransformModel,
    CalibrationKindV2 CalibrationKind,
    string SourceFrame,
    string TargetFrame,
    string Unit,
    CoordinateTransformInputSourceMode SourceMode,
    IReadOnlyList<CoordinateTransformPoint2D> PixelPoints,
    IReadOnlyList<CoordinateTransformPoint2D> PhysicalPoints)
{
    public bool IsBatch => SourceMode == CoordinateTransformInputSourceMode.BatchPointsInput;
}

internal readonly record struct CoordinateTransformSafePixelPoint(int X, int Y);

internal readonly record struct CoordinateTransformOverlayCircle(
    int CenterX, int CenterY, int Radius, int Thickness, bool IsInnerMarker);

internal readonly record struct CoordinateTransformOverlayTextLine(
    int OriginX, int OriginY, string Text);

internal sealed record CoordinateTransformOverlayPlan(
    bool HasPrimaryMarker,
    IReadOnlyList<CoordinateTransformOverlayCircle> Circles,
    IReadOnlyList<CoordinateTransformOverlayTextLine> TextLines);

public sealed class CoordinateTransformImageContractProvider : IOperatorImageContractProvider
{
    private static readonly string[] AdmittedDepths = ["CV_8U", "CV_16U", "CV_32F"];
    private static readonly string[] RejectedDepths = ["CV_8S", "CV_16S", "CV_32S", "CV_64F"];

    public IReadOnlyList<ImageInputContract> GetContracts(
        OperatorType operatorType,
        IReadOnlyList<string> imageInputPorts,
        OperatorLifecycle lifecycle) =>
        imageInputPorts.Select(port =>
        {
            var variants = new List<ImageContractVariant>(28);
            variants.AddRange(ImageContractVariantFactory.Allowed(
                "Default", AdmittedDepths, [1, 3, 4],
                "Verified optional CV_8U, CV_16U, and CV_32F grayscale, BGR, and BGRA inputs for coordinate transform overlay visualization.",
                (depth, channels) => depth == "CV_8U" && channels == 3
                    ? ImageContractVerification.VerifiedSupport
                    : ImageContractVerification.VerifiedConversion,
                "CV_8UC3 clones directly; CV_8U C1/C4 convert via GRAY2BGR/BGRA2BGR; CV_16U and CV_32F convert to single-channel grayscale and apply per-frame affine range scaling to [0, 255] before GRAY2BGR canvas conversion.",
                "Optional visualization Image output is always CV_8UC3; physical coordinates are computed in double precision.",
                "Coordinate transformation runs in IEEE-754 double precision; visualization canvas maps source intensity range affinely to 8-bit BGR (constant frames map to 0).",
                "E2_OPERATOR_AND_PACKAGE_TESTS",
                failureCode: "IMAGE_NONFINITE_INPUT",
                inputValuePolicy: depth => depth == "CV_32F"
                    ? ImageContractInputValuePolicy.RejectNonFinite
                    : ImageContractInputValuePolicy.Any));
            variants.AddRange(ImageContractVariantFactory.Rejected(
                "Default", AdmittedDepths, [2],
                "Two-channel images have no defined grayscale/BGR visualization conversion.",
                "IMAGE_CHANNELS_UNSUPPORTED", "E2_OPERATOR_AND_PACKAGE_TESTS"));
            variants.AddRange(ImageContractVariantFactory.Rejected(
                "Default", RejectedDepths, [1, 2, 3, 4],
                "Signed integer and 64-bit floating-point depths are outside the verified visualization input contract.",
                "IMAGE_DEPTH_UNSUPPORTED", "E2_OPERATOR_AND_PACKAGE_TESTS"));

            return new ImageInputContract(
                port, AdmittedDepths, [1, 3, 4], ["CV_8U"],
                "Exact support is declared for optional CV_8U, CV_16U, and CV_32F 1/3/4-channel images.",
                "CV_8U C1/C4 convert to CV_8UC3; CV_16U and CV_32F convert to grayscale and apply per-frame affine range scaling to [0, 255] CV_8UC3 visualization canvas via OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas.",
                "Optional visualization Image output is always CV_8UC3.",
                "IEEE-754 double-precision coordinate domain; 8-bit BGR canvas for overlay rendering.",
                variants, "RejectNaNAndInfinityForFloatingVariants", "IMAGE_DEPTH_UNSUPPORTED",
                OperatorImageContractResolver.ContractVersion);
        }).ToArray();
}

internal static class CoordinateTransformCore
{
    public const double DefaultPixelX = 0.0;
    public const double DefaultPixelY = 0.0;

    public const double SingularityTolerance = 1e-12;
    public const double ProjectiveDenominatorTolerance = 1e-12;
    private const double MinNormalMatrixScale = 1e-300;

    public const int SafeFixedPointDrawLimit = 16_384;
    public const int InnerMarkerRadius = 5;
    public const int OuterMarkerRadius = 11;
    public const int OuterMarkerThickness = 2;
    public const int MaxBatchPointCount = 1_000_000;
    public const int MaxOverlayBatchMarkers = 4_096;

    public const string PixelXFallbackRuleReasonCode = "COORDINATE_TRANSFORM_PIXEL_X_SATISFIED_BY_INPUT_PORT";
    public const string PixelYFallbackRuleReasonCode = "COORDINATE_TRANSFORM_PIXEL_Y_SATISFIED_BY_INPUT_PORT";
    public const string CalibrationDataFallbackRuleReasonCode = "COORDINATE_TRANSFORM_CALIBRATION_DATA_SATISFIED_BY_INPUT_PORT";

    private static readonly TransformModelV2[] AllowedTransformModels =
    [
        TransformModelV2.ScaleOffset,
        TransformModelV2.Rigid,
        TransformModelV2.Similarity,
        TransformModelV2.Affine,
        TransformModelV2.Homography
    ];

    public static ValidationResult ValidateParameters(Operator @operator)
    {
        ArgumentNullException.ThrowIfNull(@operator);

        // 静态参数校验无连线拓扑与运行时 inputs 上下文：
        // PixelX 与 PixelY 均声明了 SatisfiedByInputPorts，内联 CalibrationData 亦可在运行期被 CalibrationData 输入端口覆盖
        // （标定连接与静态包验收门禁由具备完整拓扑的 FlowLinter SAFETY_003 / PARAM_001 统一负责）。
        // 因此此处严禁静态拦截回退参数，所有未由输入端口满足的参数均在执行期严格失败关闭。
        return ValidationResult.Valid();
    }

    public static bool TryExecute(
        Operator @operator,
        IReadOnlyDictionary<string, object>? inputs,
        out CoordinateTransformResult result,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        result = default;

        if (!TryResolveCoordinates(@operator, inputs, out var resolvedCoordinates, out error) ||
            !TryResolveCalibrationData(@operator, inputs, out var calibrationJson, out error) ||
            !TryValidateBundleAndCreateMatrix(calibrationJson, out var bundle, out var matrix, out error))
        {
            return false;
        }

        var pixelPoints = resolvedCoordinates.PixelPoints;
        var physicalPoints = new CoordinateTransformPoint2D[pixelPoints.Count];
        for (var i = 0; i < pixelPoints.Count; i++)
        {
            var pt = pixelPoints[i];
            if (!TryApplyForward(in matrix, pt.X, pt.Y, out var physX, out var physY, out var pointError))
            {
                return resolvedCoordinates.IsBatch
                    ? Fail($"Coordinate transform failed at point index {i}: {pointError}", out error)
                    : Fail($"Coordinate transform failed: {pointError}", out error);
            }

            physicalPoints[i] = new CoordinateTransformPoint2D(physX, physY);
        }

        var primaryPixel = pixelPoints[0];
        var primaryPhysical = physicalPoints[0];
        result = new CoordinateTransformResult(
            primaryPixel.X, primaryPixel.Y,
            primaryPhysical.X, primaryPhysical.Y,
            matrix.Model, bundle.CalibrationKind,
            bundle.SourceFrame, bundle.TargetFrame, bundle.Unit,
            resolvedCoordinates.SourceMode, pixelPoints, physicalPoints);
        error = string.Empty;
        return true;
    }

    public static bool TryResolveCoordinates(
        Operator @operator,
        IReadOnlyDictionary<string, object>? inputs,
        out CoordinateTransformResolvedInput resolved,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        resolved = default;

        if (!TryGetOptionalInputEntry(inputs, "PixelX", out var hasPixelXInput, out var rawPixelXInput, out error) ||
            !TryGetOptionalInputEntry(inputs, "PixelY", out var hasPixelYInput, out var rawPixelYInput, out error) ||
            !TryGetOptionalInputEntry(inputs, "Point", out var hasPointInput, out var rawPointInput, out error) ||
            !TryGetOptionalInputEntry(inputs, "Points", out var hasPointsInput, out var rawPointsInput, out error))
        {
            return false;
        }

        var hasAnyScalarPort = hasPixelXInput || hasPixelYInput;
        var activeInputFamilies = (hasAnyScalarPort ? 1 : 0) + (hasPointInput ? 1 : 0) + (hasPointsInput ? 1 : 0);
        if (activeInputFamilies > 1)
        {
            return Fail(
                "Conflicting coordinate input ports: provide only one of scalar 'PixelX'/'PixelY', composite 'Point', or batch 'Points'.",
                out error);
        }

        if (hasPointsInput)
        {
            if (!TryParseBatchPoints(rawPointsInput, "Points", out var batchPoints, out error))
            {
                return false;
            }

            resolved = new CoordinateTransformResolvedInput(
                CoordinateTransformInputSourceMode.BatchPointsInput, batchPoints[0], batchPoints);
            return true;
        }

        if (hasPointInput)
        {
            if (!TryParsePoint(rawPointInput, "Point", out var parsedPoint, out error))
            {
                return false;
            }

            resolved = new CoordinateTransformResolvedInput(
                CoordinateTransformInputSourceMode.CompositePointInput, parsedPoint, [parsedPoint]);
            return true;
        }

        double pixelX;
        if (hasPixelXInput)
        {
            if (!TryParseStrictFiniteDouble(rawPixelXInput, out pixelX))
            {
                return Fail("Input 'PixelX' must be a valid finite InvariantCulture number.", out error);
            }
        }
        else if (!TryReadStrictCoordinateParameter(@operator, "PixelX", DefaultPixelX, out pixelX, out error))
        {
            return false;
        }

        double pixelY;
        if (hasPixelYInput)
        {
            if (!TryParseStrictFiniteDouble(rawPixelYInput, out pixelY))
            {
                return Fail("Input 'PixelY' must be a valid finite InvariantCulture number.", out error);
            }
        }
        else if (!TryReadStrictCoordinateParameter(@operator, "PixelY", DefaultPixelY, out pixelY, out error))
        {
            return false;
        }

        var point = new CoordinateTransformPoint2D(pixelX, pixelY);
        var mode = hasAnyScalarPort
            ? CoordinateTransformInputSourceMode.ScalarInputPorts
            : CoordinateTransformInputSourceMode.ParametersFallback;
        resolved = new CoordinateTransformResolvedInput(mode, point, [point]);
        error = string.Empty;
        return true;
    }

    public static bool TryResolveCalibrationData(
        Operator @operator,
        IReadOnlyDictionary<string, object>? inputs,
        out string calibrationData,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        calibrationData = string.Empty;

        if (!TryGetOptionalInputEntry(inputs, "CalibrationData", out var hasCalibrationPort, out var rawPortValue, out error))
        {
            return false;
        }

        if (hasCalibrationPort)
        {
            if (!TryExtractStringPayload(rawPortValue, out var portText))
            {
                return Fail("Input 'CalibrationData' must be a JSON string.", out error);
            }

            if (string.IsNullOrWhiteSpace(portText))
            {
                return Fail("Input 'CalibrationData' cannot be empty or whitespace.", out error);
            }

            calibrationData = portText;
            error = string.Empty;
            return true;
        }

        if (!TryGetOptionalParameterValue(@operator, "CalibrationData", out var hasInlineParam, out var rawInlineParam, out error))
        {
            return false;
        }

        if (hasInlineParam)
        {
            if (!TryExtractStringPayload(rawInlineParam, out var inlineText))
            {
                return Fail("Parameter 'CalibrationData' must be a JSON string.", out error);
            }

            if (!string.IsNullOrWhiteSpace(inlineText))
            {
                calibrationData = inlineText;
                error = string.Empty;
                return true;
            }
        }

        return Fail(
            "CalibrationBundleV2 data is required. Provide CalibrationData input or inline CalibrationData parameter.",
            out error);
    }

    public static bool TryValidateBundleAndCreateMatrix(
        string calibrationJson,
        out CalibrationBundleV2 bundle,
        out CoordinateTransformMatrix2D matrix,
        out string error)
    {
        bundle = new CalibrationBundleV2();
        matrix = default;

        if (!CalibrationBundleV2Json.TryDeserialize(calibrationJson, out var parsedBundle, out var parseError))
        {
            return Fail($"Invalid CalibrationBundleV2: {parseError}", out error);
        }

        if (!CalibrationBundleV2Json.TryRequireAccepted(parsedBundle, out var acceptedError))
        {
            return Fail(acceptedError, out error);
        }

        if (!double.IsFinite(parsedBundle.Quality.MeanError) ||
            !double.IsFinite(parsedBundle.Quality.MaxError) ||
            parsedBundle.Quality.MeanError < 0.0 ||
            parsedBundle.Quality.MaxError < 0.0)
        {
            return Fail("CalibrationBundleV2 Quality MeanError and MaxError must be non-negative finite numbers.", out error);
        }

        if (string.IsNullOrWhiteSpace(parsedBundle.Unit))
        {
            return Fail("CalibrationBundleV2 Unit is required.", out error);
        }

        if (!IsSupportedCalibrationKind(parsedBundle.CalibrationKind))
        {
            return Fail($"Unsupported CalibrationKind for CoordinateTransform: {parsedBundle.CalibrationKind}.", out error);
        }

        if (!CalibrationBundleV2Json.TryRequireTransform2D(parsedBundle, AllowedTransformModels, out var transform2D, out error))
        {
            return false;
        }

        if (parsedBundle.TransformModel != TransformModelV2.None &&
            parsedBundle.TransformModel != transform2D.Model)
        {
            return Fail(
                $"CalibrationBundleV2 TransformModel ({parsedBundle.TransformModel}) does not match Transform2D.Model ({transform2D.Model}).",
                out error);
        }

        if ((transform2D.PixelSizeX.HasValue && !double.IsFinite(transform2D.PixelSizeX.Value)) ||
            (transform2D.PixelSizeY.HasValue && !double.IsFinite(transform2D.PixelSizeY.Value)))
        {
            return Fail("Transform2D PixelSizeX/PixelSizeY cannot be NaN or Infinity.", out error);
        }

        if (!TryCreateValidatedMatrix(transform2D, out matrix, out error))
        {
            return false;
        }

        bundle = parsedBundle;
        error = string.Empty;
        return true;
    }

    public static bool TryCreateValidatedMatrix(
        CalibrationTransform2DV2? transform,
        out CoordinateTransformMatrix2D matrix,
        out string error)
    {
        matrix = default;
        if (transform is null)
        {
            return Fail("Transform2D is required.", out error);
        }

        var model = transform.Model;
        if (model is not (TransformModelV2.ScaleOffset or TransformModelV2.Rigid or TransformModelV2.Similarity or TransformModelV2.Affine or TransformModelV2.Homography))
        {
            return Fail(
                $"[{CalibrationBundleV2Json.UnsupportedTransform2DModelErrorCode}] Unsupported 2D transform model: {model}.",
                out error);
        }

        var raw = transform.Matrix;
        if (raw is null)
        {
            return Fail("Transform2D matrix is required.", out error);
        }

        if (model == TransformModelV2.Homography)
        {
            if (!CalibrationBundleV2Json.HasMatrix(raw, 3, 3))
            {
                return Fail("Homography requires a 3x3 matrix.", out error);
            }

            var (h00, h01, h02) = (raw[0][0], raw[0][1], raw[0][2]);
            var (h10, h11, h12) = (raw[1][0], raw[1][1], raw[1][2]);
            var (h20, h21, h22) = (raw[2][0], raw[2][1], raw[2][2]);

            if (!double.IsFinite(h00) || !double.IsFinite(h01) || !double.IsFinite(h02) ||
                !double.IsFinite(h10) || !double.IsFinite(h11) || !double.IsFinite(h12) ||
                !double.IsFinite(h20) || !double.IsFinite(h21) || !double.IsFinite(h22))
            {
                return Fail("Transform2D Homography matrix contains NaN or Infinity.", out error);
            }

            var maxAbs = MaxAbs9(h00, h01, h02, h10, h11, h12, h20, h21, h22);
            if (!double.IsFinite(maxAbs) || maxAbs < MinNormalMatrixScale)
            {
                return Fail("Transform2D Homography matrix is zero or underflow-degenerate.", out error);
            }

            // 在预归一化矩阵 N = H / max|H_ij| 上消除目标物理原点偏移（绕齐次分母作 2x2 Schur 补雅可比分解），
            // 并在源原点恰好落于射影消隐线 w ≈ 0 时沿消隐线法向平移源参考点复核，防止大物理原点偏移淹没小像素比例尺导致合法标定包被误拒。
            var (n00, n01, n02) = (h00 / maxAbs, h01 / maxAbs, h02 / maxAbs);
            var (n10, n11, n12) = (h10 / maxAbs, h11 / maxAbs, h12 / maxAbs);
            var (n20, n21, n22) = (h20 / maxAbs, h21 / maxAbs, h22 / maxAbs);

            if (!IsWellConditionedNormalizedHomography(
                    n00, n01, n02,
                    n10, n11, n12,
                    n20, n21, n22))
            {
                return Fail(
                    "Transform2D Homography 3x3 matrix is singular or rank-deficient in normalized source/target coordinate domains.",
                    out error);
            }

            matrix = new CoordinateTransformMatrix2D(
                model,
                CanonicalZero(h00), CanonicalZero(h01), CanonicalZero(h02),
                CanonicalZero(h10), CanonicalZero(h11), CanonicalZero(h12),
                CanonicalZero(h20), CanonicalZero(h21), CanonicalZero(h22));
            error = string.Empty;
            return true;
        }

        if (!CalibrationBundleV2Json.HasMatrix(raw, 2, 3))
        {
            return Fail($"{model} requires a 2x3 matrix.", out error);
        }

        var (a00, a01, a02) = (raw[0][0], raw[0][1], raw[0][2]);
        var (a10, a11, a12) = (raw[1][0], raw[1][1], raw[1][2]);

        if (!double.IsFinite(a00) || !double.IsFinite(a01) || !double.IsFinite(a02) ||
            !double.IsFinite(a10) || !double.IsFinite(a11) || !double.IsFinite(a12))
        {
            return Fail($"Transform2D {model} matrix contains NaN or Infinity.", out error);
        }

        if (model == TransformModelV2.ScaleOffset)
        {
            if (Math.Abs(a00) <= SingularityTolerance || Math.Abs(a11) <= SingularityTolerance)
            {
                return Fail("Transform2D ScaleOffset matrix is singular: |sx| or |sy| is less than or equal to 1e-12.", out error);
            }

            if (Math.Abs(a01) > SingularityTolerance * Math.Max(1.0, Math.Abs(a00)) ||
                Math.Abs(a10) > SingularityTolerance * Math.Max(1.0, Math.Abs(a11)))
            {
                return Fail("Transform2D ScaleOffset matrix cannot contain off-diagonal shear or rotation terms.", out error);
            }
        }

        var maxLinearAbs = Math.Max(Math.Max(Math.Abs(a00), Math.Abs(a01)), Math.Max(Math.Abs(a10), Math.Abs(a11)));
        if (!double.IsFinite(maxLinearAbs) || maxLinearAbs < MinNormalMatrixScale)
        {
            return Fail($"Transform2D {model} 2x2 linear submatrix is zero or degenerate.", out error);
        }

        // 尺度不变 2x2 线性子矩阵行列式门禁：|a00*a11 - a01*a10| <= 1e-12 * maxRowNormSq
        var (s00, s01, s10, s11) = (a00 / maxLinearAbs, a01 / maxLinearAbs, a10 / maxLinearAbs, a11 / maxLinearAbs);
        var maxRowNormSqScaled = Math.Max((s00 * s00) + (s01 * s01), (s10 * s10) + (s11 * s11));
        var det2Scaled = (s00 * s11) - (s01 * s10);

        if (!double.IsFinite(det2Scaled) ||
            !double.IsFinite(maxRowNormSqScaled) ||
            Math.Abs(det2Scaled) <= SingularityTolerance * maxRowNormSqScaled)
        {
            return Fail($"Transform2D {model} 2x3 matrix is singular or rank-deficient (|det(A)| <= 1e-12 * maxRowNormSq).", out error);
        }

        matrix = new CoordinateTransformMatrix2D(
            model,
            CanonicalZero(a00), CanonicalZero(a01), CanonicalZero(a02),
            CanonicalZero(a10), CanonicalZero(a11), CanonicalZero(a12),
            0.0, 0.0, 1.0);
        error = string.Empty;
        return true;
    }

    public static bool TryApplyForward(
        in CoordinateTransformMatrix2D matrix,
        double pixelX,
        double pixelY,
        out double physicalX,
        out double physicalY,
        out string error)
    {
        physicalX = 0.0;
        physicalY = 0.0;

        if (!double.IsFinite(pixelX) || !double.IsFinite(pixelY))
        {
            return Fail("Input pixel coordinate is not finite.", out error);
        }

        var u = (matrix.M00 * pixelX) + (matrix.M01 * pixelY) + matrix.M02;
        var v = (matrix.M10 * pixelX) + (matrix.M11 * pixelY) + matrix.M12;

        if (!matrix.IsHomography)
        {
            if (!double.IsFinite(u) || !double.IsFinite(v))
            {
                return Fail("Transformed physical coordinate overflowed finite double precision.", out error);
            }

            physicalX = CanonicalZero(u);
            physicalY = CanonicalZero(v);
            error = string.Empty;
            return true;
        }

        var term0 = matrix.M20 * pixelX;
        var term1 = matrix.M21 * pixelY;
        var term2 = matrix.M22;
        var w = term0 + term1 + term2;
        var absTermSum = Math.Abs(term0) + Math.Abs(term1) + Math.Abs(term2);

        if (!double.IsFinite(u) || !double.IsFinite(v) || !double.IsFinite(w) || !double.IsFinite(absTermSum))
        {
            return Fail("Homography homogeneous projection overflowed finite double precision.", out error);
        }

        var wThreshold = Math.Max(ProjectiveDenominatorTolerance, ProjectiveDenominatorTolerance * absTermSum);
        if (Math.Abs(w) <= wThreshold)
        {
            return Fail(
                "Projective singularity: homogeneous denominator w is too close to zero (input point maps to or near the projective horizon / infinity).",
                out error);
        }

        var qx = u / w;
        var qy = v / w;
        if (!double.IsFinite(qx) || !double.IsFinite(qy))
        {
            return Fail("Projective division produced non-finite physical coordinates.", out error);
        }

        physicalX = CanonicalZero(qx);
        physicalY = CanonicalZero(qy);
        error = string.Empty;
        return true;
    }

    public static bool IsWithinSafeDrawViewport(
        double pixelX,
        double pixelY,
        out CoordinateTransformSafePixelPoint safePoint)
    {
        safePoint = default;
        if (!double.IsFinite(pixelX) || !double.IsFinite(pixelY))
        {
            return false;
        }

        var roundedX = Math.Round(pixelX);
        var roundedY = Math.Round(pixelY);
        if (!double.IsFinite(roundedX) || !double.IsFinite(roundedY) ||
            roundedX < -SafeFixedPointDrawLimit || roundedX > SafeFixedPointDrawLimit ||
            roundedY < -SafeFixedPointDrawLimit || roundedY > SafeFixedPointDrawLimit)
        {
            return false;
        }

        safePoint = new CoordinateTransformSafePixelPoint((int)roundedX, (int)roundedY);
        return true;
    }

    public static CoordinateTransformOverlayPlan BuildOverlayPlan(in CoordinateTransformResult result)
    {
        var markerLimit = Math.Min(result.PixelPoints.Count, MaxOverlayBatchMarkers);
        var circles = new List<CoordinateTransformOverlayCircle>(markerLimit * 2);
        var hasPrimaryMarker = false;

        for (var i = 0; i < markerLimit; i++)
        {
            var pt = result.PixelPoints[i];
            if (!IsWithinSafeDrawViewport(pt.X, pt.Y, out var safeCenter))
            {
                continue;
            }

            if (i == 0)
            {
                hasPrimaryMarker = true;
            }

            circles.Add(new CoordinateTransformOverlayCircle(safeCenter.X, safeCenter.Y, InnerMarkerRadius, Thickness: -1, IsInnerMarker: true));
            circles.Add(new CoordinateTransformOverlayCircle(safeCenter.X, safeCenter.Y, OuterMarkerRadius, Thickness: OuterMarkerThickness, IsInnerMarker: false));
        }

        var pixelLabel = string.Create(CultureInfo.InvariantCulture, $"Pixel: ({result.PixelX:F2}, {result.PixelY:F2})");
        var physicalLabel = string.Create(CultureInfo.InvariantCulture, $"Physical: ({result.PhysicalX:F4}, {result.PhysicalY:F4}) {result.Unit}");
        var modelLabel = result.IsBatch
            ? string.Create(CultureInfo.InvariantCulture, $"Model: {result.TransformModel} (Count={result.PixelPoints.Count})")
            : $"Model: {result.TransformModel}";

        CoordinateTransformOverlayTextLine[] textLines =
        [
            new(10, 30, pixelLabel),
            new(10, 55, physicalLabel),
            new(10, 80, modelLabel)
        ];

        return new CoordinateTransformOverlayPlan(hasPrimaryMarker, circles, textLines);
    }

    public static bool IsSupportedCalibrationKind(CalibrationKindV2 kind) =>
        kind is CalibrationKindV2.PlanarTransform2D or CalibrationKindV2.RigidTransform2D;

    public static bool TryParseStrictFiniteDouble(object? raw, out double value)
    {
        value = double.NaN;
        if (IsNullPayload(raw))
        {
            return false;
        }

        switch (raw!)
        {
            case bool:
                return false;
            case double d when double.IsFinite(d):
                value = CanonicalZero(d);
                return true;
            case float f when float.IsFinite(f):
                value = CanonicalZero(f);
                return true;
            case int i:
                value = i;
                return true;
            case long l:
                value = l;
                return true;
            case short s16:
                value = s16;
                return true;
            case sbyte s8:
                value = s8;
                return true;
            case byte u8:
                value = u8;
                return true;
            case ushort u16:
                value = u16;
                return true;
            case uint u32:
                value = u32;
                return true;
            case ulong u64:
                value = u64;
                return true;
            case decimal dec:
                var converted = (double)dec;
                if (!double.IsFinite(converted))
                {
                    return false;
                }

                value = CanonicalZero(converted);
                return true;
            case string text:
                return TryParseInvariantDoubleString(text, out value);
            case JsonElement { ValueKind: JsonValueKind.Number } je when je.TryGetDouble(out var jd) && double.IsFinite(jd):
                value = CanonicalZero(jd);
                return true;
            case JsonElement { ValueKind: JsonValueKind.String } je:
                return TryParseInvariantDoubleString(je.GetString(), out value);
            default:
                return false;
        }
    }

    public static bool TryParsePoint(
        object? raw,
        string sourceName,
        out CoordinateTransformPoint2D point,
        out string error)
    {
        point = default;
        error = string.Empty;

        if (IsNullPayload(raw))
        {
            return Fail($"Input '{sourceName}' cannot be null.", out error);
        }

        switch (raw!)
        {
            case bool:
                return Fail($"Input '{sourceName}' cannot be a boolean.", out error);
            case CoordinateTransformPoint2D ctPt:
                return ValidateFinitePoint(ctPt.X, ctPt.Y, sourceName, out point, out error);
            case Position pos:
                return ValidateFinitePoint(pos.X, pos.Y, sourceName, out point, out error);
            case Point cvPoint:
                point = new CoordinateTransformPoint2D(cvPoint.X, cvPoint.Y);
                return true;
            case Point2f cvPoint2F:
                return float.IsFinite(cvPoint2F.X) && float.IsFinite(cvPoint2F.Y)
                    ? ValidateFinitePoint(cvPoint2F.X, cvPoint2F.Y, sourceName, out point, out error)
                    : Fail($"Input '{sourceName}' contains non-finite coordinates.", out error);
            case Point2d cvPoint2D:
                return ValidateFinitePoint(cvPoint2D.X, cvPoint2D.Y, sourceName, out point, out error);
            case Vector2 vec2:
                return float.IsFinite(vec2.X) && float.IsFinite(vec2.Y)
                    ? ValidateFinitePoint(vec2.X, vec2.Y, sourceName, out point, out error)
                    : Fail($"Input '{sourceName}' contains non-finite coordinates.", out error);
            case (double tx, double ty):
                return ValidateFinitePoint(tx, ty, sourceName, out point, out error);
            case (float fx, float fy):
                return float.IsFinite(fx) && float.IsFinite(fy)
                    ? ValidateFinitePoint(fx, fy, sourceName, out point, out error)
                    : Fail($"Input '{sourceName}' contains non-finite coordinates.", out error);
            case (int ix, int iy):
                point = new CoordinateTransformPoint2D(ix, iy);
                return true;
            case JsonElement jsonElement:
                return jsonElement.ValueKind switch
                {
                    JsonValueKind.Object => TryParseKeyValuePointEntries(
                        jsonElement.EnumerateObject().Select(p => ((string?)p.Name, (object?)p.Value)),
                        sourceName, out point, out error),
                    JsonValueKind.Array => TryParsePointJsonArray(jsonElement, sourceName, out point, out error),
                    JsonValueKind.String => TryParsePointString(jsonElement.GetString(), sourceName, out point, out error),
                    _ => Fail($"Input '{sourceName}' has an unsupported JSON point payload.", out error)
                };
            case string text:
                return TryParsePointString(text, sourceName, out point, out error);
        }

        if (TryExtractDictionaryEntries(raw!, out var dictEntries))
        {
            return TryParseKeyValuePointEntries(dictEntries!, sourceName, out point, out error);
        }

        if (raw is IEnumerable sequence and not string)
        {
            var items = new List<object?>(3);
            foreach (var item in sequence)
            {
                if (items.Count >= 2)
                {
                    return Fail($"Input '{sourceName}' sequence must contain exactly 2 coordinates [X, Y].", out error);
                }

                items.Add(item);
            }

            if (items.Count != 2 ||
                !TryParseStrictFiniteDouble(items[0], out var sx) ||
                !TryParseStrictFiniteDouble(items[1], out var sy))
            {
                return Fail($"Input '{sourceName}' sequence must contain exactly 2 finite coordinates [X, Y].", out error);
            }

            point = new CoordinateTransformPoint2D(sx, sy);
            return true;
        }

        return Fail($"Input '{sourceName}' cannot be parsed as a finite 2D point.", out error);
    }

    private static bool TryParseBatchPoints(
        object? raw,
        string sourceName,
        out IReadOnlyList<CoordinateTransformPoint2D> points,
        out string error)
    {
        points = [];
        error = string.Empty;

        if (IsNullPayload(raw))
        {
            return Fail($"Input '{sourceName}' cannot be null.", out error);
        }

        if (raw is string jsonText)
        {
            if (string.IsNullOrWhiteSpace(jsonText))
            {
                return Fail($"Input '{sourceName}' JSON array string cannot be empty.", out error);
            }

            try
            {
                using var doc = JsonDocument.Parse(jsonText);
                return TryParseBatchPointsJsonElement(doc.RootElement, sourceName, out points, out error);
            }
            catch (JsonException ex)
            {
                return Fail($"Input '{sourceName}' is not valid JSON: {ex.Message}", out error);
            }
        }

        if (raw is JsonElement je)
        {
            return TryParseBatchPointsJsonElement(je, sourceName, out points, out error);
        }

        if (raw is IDictionary or bool || raw is not IEnumerable enumerable)
        {
            return Fail($"Input '{sourceName}' must be a non-empty point list or array.", out error);
        }

        var list = new List<CoordinateTransformPoint2D>();
        var index = 0;
        foreach (var item in enumerable)
        {
            if (index >= MaxBatchPointCount)
            {
                return Fail($"Input '{sourceName}' exceeds maximum batch size ({MaxBatchPointCount}).", out error);
            }

            if (!TryParsePoint(item, $"{sourceName}[{index}]", out var parsedPoint, out error))
            {
                return false;
            }

            list.Add(parsedPoint);
            index++;
        }

        if (list.Count == 0)
        {
            return Fail($"Input '{sourceName}' must contain at least one point.", out error);
        }

        points = list;
        return true;
    }

    private static bool TryParseBatchPointsJsonElement(
        JsonElement element,
        string sourceName,
        out IReadOnlyList<CoordinateTransformPoint2D> points,
        out string error)
    {
        points = [];
        if (element.ValueKind != JsonValueKind.Array)
        {
            return Fail($"Input '{sourceName}' JSON payload must be an array of points.", out error);
        }

        var count = element.GetArrayLength();
        if (count == 0)
        {
            return Fail($"Input '{sourceName}' must contain at least one point.", out error);
        }

        if (count > MaxBatchPointCount)
        {
            return Fail($"Input '{sourceName}' exceeds maximum batch size ({MaxBatchPointCount}).", out error);
        }

        var list = new List<CoordinateTransformPoint2D>(count);
        var index = 0;
        foreach (var item in element.EnumerateArray())
        {
            if (!TryParsePoint(item, $"{sourceName}[{index}]", out var parsedPoint, out error))
            {
                return false;
            }

            list.Add(parsedPoint);
            index++;
        }

        points = list;
        error = string.Empty;
        return true;
    }

    private static bool TryParseKeyValuePointEntries(
        IEnumerable<(string? Key, object? Value)> entries,
        string sourceName,
        out CoordinateTransformPoint2D point,
        out string error)
    {
        point = default;
        bool hasX = false, hasY = false, hasPixelX = false, hasPixelY = false;
        object? rawX = null, rawY = null;

        foreach (var (key, val) in entries)
        {
            if (string.IsNullOrEmpty(key))
            {
                continue;
            }

            if (key.Equals("X", StringComparison.OrdinalIgnoreCase))
            {
                if (hasX) return Fail($"Input '{sourceName}' contains duplicate 'X' keys.", out error);
                hasX = true;
                rawX = val;
            }
            else if (key.Equals("Y", StringComparison.OrdinalIgnoreCase))
            {
                if (hasY) return Fail($"Input '{sourceName}' contains duplicate 'Y' keys.", out error);
                hasY = true;
                rawY = val;
            }
            else if (key.Equals("PixelX", StringComparison.OrdinalIgnoreCase))
            {
                if (hasPixelX) return Fail($"Input '{sourceName}' contains duplicate 'PixelX' keys.", out error);
                hasPixelX = true;
                rawX = val;
            }
            else if (key.Equals("PixelY", StringComparison.OrdinalIgnoreCase))
            {
                if (hasPixelY) return Fail($"Input '{sourceName}' contains duplicate 'PixelY' keys.", out error);
                hasPixelY = true;
                rawY = val;
            }
        }

        var hasShortPair = hasX || hasY;
        var hasPixelPair = hasPixelX || hasPixelY;
        if (hasShortPair && hasPixelPair)
        {
            return Fail($"Input '{sourceName}' cannot mix 'X'/'Y' and 'PixelX'/'PixelY' coordinate keys.", out error);
        }

        if (hasShortPair && (!hasX || !hasY))
        {
            return Fail($"Input '{sourceName}' must contain both 'X' and 'Y'.", out error);
        }

        if (hasPixelPair && (!hasPixelX || !hasPixelY))
        {
            return Fail($"Input '{sourceName}' must contain both 'PixelX' and 'PixelY'.", out error);
        }

        if (!hasShortPair && !hasPixelPair)
        {
            return Fail($"Input '{sourceName}' must contain ('X', 'Y') or ('PixelX', 'PixelY').", out error);
        }

        if (!TryParseStrictFiniteDouble(rawX, out var px) || !TryParseStrictFiniteDouble(rawY, out var py))
        {
            return Fail($"Input '{sourceName}' coordinate fields must be non-null finite numbers.", out error);
        }

        point = new CoordinateTransformPoint2D(px, py);
        error = string.Empty;
        return true;
    }

    private static bool TryParsePointJsonArray(
        JsonElement element,
        string sourceName,
        out CoordinateTransformPoint2D point,
        out string error)
    {
        point = default;
        if (element.GetArrayLength() != 2 ||
            !TryParseStrictFiniteDouble(element[0], out var x) ||
            !TryParseStrictFiniteDouble(element[1], out var y))
        {
            return Fail($"Input '{sourceName}' JSON array must contain exactly 2 finite numbers [X, Y].", out error);
        }

        point = new CoordinateTransformPoint2D(x, y);
        error = string.Empty;
        return true;
    }

    private static bool TryParsePointString(
        string? text,
        string sourceName,
        out CoordinateTransformPoint2D point,
        out string error)
    {
        point = default;
        if (string.IsNullOrWhiteSpace(text))
        {
            return Fail($"Input '{sourceName}' point text cannot be empty.", out error);
        }

        var trimmed = text.Trim();
        if (trimmed.StartsWith('{') || trimmed.StartsWith('['))
        {
            try
            {
                using var doc = JsonDocument.Parse(trimmed);
                return TryParsePoint(doc.RootElement, sourceName, out point, out error);
            }
            catch (JsonException ex)
            {
                return Fail($"Input '{sourceName}' JSON point text is invalid: {ex.Message}", out error);
            }
        }

        var parts = trimmed.Split(',', StringSplitOptions.None);
        if (parts.Length != 2 ||
            !TryParseInvariantDoubleString(parts[0], out var x) ||
            !TryParseInvariantDoubleString(parts[1], out var y))
        {
            return Fail($"Input '{sourceName}' text must be formatted as 'X,Y' with finite InvariantCulture numbers.", out error);
        }

        point = new CoordinateTransformPoint2D(x, y);
        error = string.Empty;
        return true;
    }

    private static bool TryExtractDictionaryEntries(
        object raw,
        out List<(string? Key, object? Value)>? entries)
    {
        if (raw is IDictionary nonGenericDict)
        {
            entries = new List<(string? Key, object? Value)>(nonGenericDict.Count);
            foreach (DictionaryEntry entry in nonGenericDict)
            {
                entries.Add((entry.Key as string, entry.Value));
            }

            return true;
        }

        entries = null;
        foreach (var iface in raw.GetType().GetInterfaces())
        {
            if (!iface.IsGenericType)
            {
                continue;
            }

            var def = iface.GetGenericTypeDefinition();
            if ((def != typeof(IReadOnlyDictionary<,>) && def != typeof(IDictionary<,>)) ||
                iface.GetGenericArguments()[0] != typeof(string))
            {
                continue;
            }

            entries = [];
            foreach (var kvp in (IEnumerable)raw)
            {
                var kvpType = kvp.GetType();
                entries.Add((
                    kvpType.GetProperty("Key")?.GetValue(kvp) as string,
                    kvpType.GetProperty("Value")?.GetValue(kvp)));
            }

            return true;
        }

        return false;
    }

    private static bool ValidateFinitePoint(
        double x,
        double y,
        string sourceName,
        out CoordinateTransformPoint2D point,
        out string error)
    {
        if (!double.IsFinite(x) || !double.IsFinite(y))
        {
            point = default;
            return Fail($"Input '{sourceName}' contains non-finite coordinates.", out error);
        }

        point = new CoordinateTransformPoint2D(CanonicalZero(x), CanonicalZero(y));
        error = string.Empty;
        return true;
    }

    private static bool TryReadStrictCoordinateParameter(
        Operator @operator,
        string paramName,
        double defaultValue,
        out double coordinate,
        out string error)
    {
        coordinate = defaultValue;
        if (!TryGetOptionalParameterValue(@operator, paramName, out var hasExplicitValue, out var rawValue, out error))
        {
            return false;
        }

        if (!hasExplicitValue)
        {
            error = string.Empty;
            return true;
        }

        if (!TryParseStrictFiniteDouble(rawValue, out coordinate))
        {
            return Fail($"Parameter '{paramName}' must be a valid finite InvariantCulture number.", out error);
        }

        error = string.Empty;
        return true;
    }

    internal static bool TryGetOptionalInputEntry(
        IReadOnlyDictionary<string, object>? inputs,
        string portName,
        out bool hasNonNullValue,
        out object? value,
        out string error)
    {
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

        if (matchCount == 0 || IsNullPayload(matchedValue))
        {
            return true;
        }

        hasNonNullValue = true;
        value = matchedValue;
        return true;
    }

    private static bool TryGetOptionalParameterValue(
        Operator @operator,
        string paramName,
        out bool hasNonNullValue,
        out object? value,
        out string error)
    {
        hasNonNullValue = false;
        value = null;
        error = string.Empty;

        var matchCount = 0;
        Parameter? matched = null;
        foreach (var param in @operator.Parameters)
        {
            if (!param.Name.Equals(paramName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            matchCount++;
            if (matchCount > 1)
            {
                return Fail($"Duplicate parameter definitions found for '{paramName}'.", out error);
            }

            matched = param;
        }

        if (matched is null || IsNullPayload(matched.Value))
        {
            return true;
        }

        hasNonNullValue = true;
        value = matched.Value;
        return true;
    }

    private static bool TryExtractStringPayload(object? raw, out string text)
    {
        switch (raw)
        {
            case string s:
                text = s;
                return true;
            case JsonElement { ValueKind: JsonValueKind.String } je:
                text = je.GetString() ?? string.Empty;
                return true;
            default:
                text = string.Empty;
                return false;
        }
    }

    private static bool TryParseInvariantDoubleString(string? text, out double value)
    {
        value = double.NaN;
        if (string.IsNullOrWhiteSpace(text) ||
            !double.TryParse(text.AsSpan().Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) ||
            !double.IsFinite(parsed))
        {
            return false;
        }

        value = CanonicalZero(parsed);
        return true;
    }

    private static bool IsWellConditionedNormalizedHomography(
        double n00, double n01, double n02,
        double n10, double n11, double n12,
        double n20, double n21, double n22)
    {
        if (IsWellConditionedHomographySchurAtOrigin(
                n00, n01, n02,
                n10, n11, n12,
                n20, n21, n22))
        {
            return true;
        }

        // 源原点 (0, 0) 恰好位于或紧邻射影消隐线 (n20*x + n21*y + n22 = 0) 时，
        // 沿消隐线法向平移源参考点至 |w'| = 1 + |n22| >= 1（不放大浮点噪声）后复核局部雅可比秩。
        var pNormSq = (n20 * n20) + (n21 * n21);
        if (!double.IsFinite(pNormSq) || pNormSq < MinNormalMatrixScale)
        {
            return false;
        }

        var sign = n22 >= 0.0 ? 1.0 : -1.0;
        var shiftX = sign * n20 / pNormSq;
        var shiftY = sign * n21 / pNormSq;
        if (!double.IsFinite(shiftX) || !double.IsFinite(shiftY))
        {
            return false;
        }

        var shifted02 = (n00 * shiftX) + (n01 * shiftY) + n02;
        var shifted12 = (n10 * shiftX) + (n11 * shiftY) + n12;
        var shifted22 = (n20 * shiftX) + (n21 * shiftY) + n22;

        return IsWellConditionedHomographySchurAtOrigin(
            n00, n01, shifted02,
            n10, n11, shifted12,
            n20, n21, shifted22);
    }

    private static bool IsWellConditionedHomographySchurAtOrigin(
        double m00, double m01, double m02,
        double m10, double m11, double m12,
        double m20, double m21, double m22)
    {
        if (!double.IsFinite(m22) || Math.Abs(m22) < MinNormalMatrixScale)
        {
            return false;
        }

        var targetOriginX = m02 / m22;
        var targetOriginY = m12 / m22;
        if (!double.IsFinite(targetOriginX) || !double.IsFinite(targetOriginY))
        {
            return false;
        }

        var s00 = m00 - (targetOriginX * m20);
        var s01 = m01 - (targetOriginX * m21);
        var s10 = m10 - (targetOriginY * m20);
        var s11 = m11 - (targetOriginY * m21);
        if (!double.IsFinite(s00) || !double.IsFinite(s01) ||
            !double.IsFinite(s10) || !double.IsFinite(s11))
        {
            return false;
        }

        var maxLinearAbs = Math.Max(Math.Max(Math.Abs(s00), Math.Abs(s01)), Math.Max(Math.Abs(s10), Math.Abs(s11)));
        if (!double.IsFinite(maxLinearAbs) || maxLinearAbs < MinNormalMatrixScale)
        {
            return false;
        }

        var u00 = s00 / maxLinearAbs;
        var u01 = s01 / maxLinearAbs;
        var u10 = s10 / maxLinearAbs;
        var u11 = s11 / maxLinearAbs;

        var maxRowNormSq = Math.Max((u00 * u00) + (u01 * u01), (u10 * u10) + (u11 * u11));
        var det2 = (u00 * u11) - (u01 * u10);

        return double.IsFinite(det2) &&
               double.IsFinite(maxRowNormSq) &&
               Math.Abs(det2) > SingularityTolerance * maxRowNormSq;
    }

    private static double MaxAbs9(
        double v0, double v1, double v2,
        double v3, double v4, double v5,
        double v6, double v7, double v8) =>
        Math.Max(
            Math.Max(Math.Abs(v0), Math.Max(Math.Abs(v1), Math.Abs(v2))),
            Math.Max(
                Math.Max(Math.Abs(v3), Math.Max(Math.Abs(v4), Math.Abs(v5))),
                Math.Max(Math.Abs(v6), Math.Max(Math.Abs(v7), Math.Abs(v8)))));

    private static bool IsNullPayload(object? raw) =>
        raw is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined };

    private static double CanonicalZero(double value) => value == 0.0 ? 0.0 : value;

    private static bool Fail(string message, out string error)
    {
        error = message;
        return false;
    }
}
