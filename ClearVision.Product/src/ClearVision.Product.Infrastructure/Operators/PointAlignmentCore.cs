// PointAlignmentCore.cs
// 零原生 OpenCV 依赖的二维单点偏差与多点集刚性/相似配准（Kabsch-Umeyama SO(2)）纯托管核心：
// 1. 严格 InvariantCulture + NumberStyles.Float（禁止千分位、拒绝 bool/NaN/Infinity）参数与点/点集解析
// 2. 单点有向偏差（Offset = CurrentPoint - ReferencePoint）与 2D 多点集刚性（Rigid）/相似（Similarity）配准无缝融合
// 3. 双遍补偿质心局部中心化，彻底消除 1e8 级大坐标平移下的平方和与外积灾难性相消
// 4. 2x2 交叉协方差 Kabsch-Umeyama 极分解/SVD 强制约束 R ∈ SO(2)（det(R) = +1），严禁镜像反射翻转
// 5. 尺度不变重复点坍缩、交叉协方差奇异退化及源点集共线性诊断/可选门禁

using System.Collections;
using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.ValueObjects;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

internal enum PointAlignmentOutputUnit
{
    Pixel = 0,
    Millimeter = 1
}

internal enum PointAlignmentTransformModel
{
    Rigid = 0,
    Similarity = 1
}

internal enum PointAlignmentExecutionMode
{
    SinglePoint = 0,
    PointSet = 1
}

internal readonly record struct PointAlignmentPoint2D(double X, double Y)
{
    public Position ToPosition() => new(X, Y);
}

internal readonly record struct PointAlignmentParameters(
    PointAlignmentOutputUnit OutputUnit,
    string CanonicalOutputUnit,
    double PixelSize,
    PointAlignmentTransformModel TransformModel,
    string CanonicalTransformModel,
    bool RejectCollinear);

internal sealed record PointAlignmentResult(
    PointAlignmentExecutionMode ExecutionMode,
    PointAlignmentTransformModel TransformModel,
    PointAlignmentOutputUnit OutputUnit,
    string CanonicalOutputUnit,
    string CanonicalTransformModel,
    double PixelSize,
    int PointCount,
    double OffsetX,
    double OffsetY,
    double Distance,
    double TranslationX,
    double TranslationY,
    double RotationDeg,
    double Scale,
    double RmsResidual,
    double MaxResidual,
    double[][] TransformMatrix,
    List<Position> AlignedPoints,
    Position CurrentCentroid,
    Position ReferenceCentroid,
    bool IsCollinear,
    bool IsReflectionDetected,
    double RotationDeterminant,
    double SourceEigenvalueRatio);

internal static class PointAlignmentCore
{
    public const string DefaultOutputUnit = "Pixel";
    public const string PixelUnitName = "Pixel";
    public const string MillimeterUnitName = "mm";

    public const string DefaultTransformModel = "Rigid";
    public const string RigidModelName = "Rigid";
    public const string SimilarityModelName = "Similarity";

    public const double DefaultPixelSize = 1.0;
    public const bool DefaultRejectCollinear = false;

    private const double HalfUlpDouble = 1.1102230246251565e-16; // 2^-53
    private const double MinCoordinateTolerance = 1e-11;
    private const double CoordinateRoundingUlpFactor = 64.0;
    private const double CrossCovarianceSingularityRelativeFactor = 1e-12;
    private const double CollinearEigenvalueRatioThreshold = 1e-12;

    public static ValidationResult ValidateParameters(Operator @operator)
    {
        ArgumentNullException.ThrowIfNull(@operator);

        return TryResolveParameters(@operator, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);
    }

    public static bool TryResolveParameters(
        Operator @operator,
        out PointAlignmentParameters parameters,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        parameters = default;

        if (!TryResolveOutputUnit(@operator, out var outputUnit, out var canonicalUnit, out error))
        {
            return false;
        }

        if (!TryReadPixelSize(@operator, out var pixelSize, out error))
        {
            return false;
        }

        if (!TryResolveTransformModel(@operator, out var transformModel, out var canonicalModel, out error))
        {
            return false;
        }

        if (!TryReadRejectCollinear(@operator, out var rejectCollinear, out error))
        {
            return false;
        }

        parameters = new PointAlignmentParameters(
            outputUnit,
            canonicalUnit,
            pixelSize,
            transformModel,
            canonicalModel,
            rejectCollinear);
        error = string.Empty;
        return true;
    }

    public static bool TryExecute(
        Operator @operator,
        IReadOnlyDictionary<string, object>? inputs,
        out PointAlignmentResult result,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        result = null!;

        if (!TryResolveParameters(@operator, out var parameters, out error))
        {
            return false;
        }

        if (inputs is null || inputs.Count == 0)
        {
            error = "Input 'CurrentPoint' and 'ReferencePoint' (or 'CurrentPoints' and 'ReferencePoints') are required.";
            return false;
        }

        var hasCurrentPointKey = TryGetCaseInsensitiveEntry(inputs, "CurrentPoint", out var rawCurrentPoint);
        var hasReferencePointKey = TryGetCaseInsensitiveEntry(inputs, "ReferencePoint", out var rawReferencePoint);
        var hasCurrentPointsKey = TryGetCaseInsensitiveEntry(inputs, "CurrentPoints", out var rawCurrentPoints);
        var hasReferencePointsKey = TryGetCaseInsensitiveEntry(inputs, "ReferencePoints", out var rawReferencePoints);

        var hasSinglePorts = (hasCurrentPointKey && rawCurrentPoint is not null) ||
                             (hasReferencePointKey && rawReferencePoint is not null);
        var hasMultiPorts = (hasCurrentPointsKey && rawCurrentPoints is not null) ||
                            (hasReferencePointsKey && rawReferencePoints is not null);

        if (hasSinglePorts && hasMultiPorts)
        {
            error = "Ambiguous inputs: provide either single-point ports ('CurrentPoint'/'ReferencePoint') or point-list ports ('CurrentPoints'/'ReferencePoints'), not both.";
            return false;
        }

        // 显式使用 CurrentPoints / ReferencePoints 多点端口路径
        if (hasCurrentPointsKey || hasReferencePointsKey)
        {
            if (!hasCurrentPointsKey || rawCurrentPoints is null)
            {
                error = "Input 'CurrentPoints' (CurrentPoint list) is missing or invalid.";
                return false;
            }

            if (!TryParsePointList(rawCurrentPoints, out var currentSet, out var currentListDetail))
            {
                error = $"Input 'CurrentPoints' (CurrentPoint list) is missing or invalid: {currentListDetail}";
                return false;
            }

            if (!hasReferencePointsKey || rawReferencePoints is null)
            {
                error = "Input 'ReferencePoints' (ReferencePoint list) is missing or invalid.";
                return false;
            }

            if (!TryParsePointList(rawReferencePoints, out var referenceSet, out var referenceListDetail))
            {
                error = $"Input 'ReferencePoints' (ReferencePoint list) is missing or invalid: {referenceListDetail}";
                return false;
            }

            return TryRegisterPointSets(currentSet, referenceSet, in parameters, out result, out error);
        }

        // CurrentPoint / ReferencePoint 端口路径（默认单点，同时兼容传入点集序列）
        if (!hasCurrentPointKey || rawCurrentPoint is null)
        {
            error = "Input 'CurrentPoint' is missing or invalid.";
            return false;
        }

        if (IsPointCollectionCandidate(rawCurrentPoint))
        {
            if (!TryParsePointList(rawCurrentPoint, out var currentSet, out var currentDetail))
            {
                error = $"Input 'CurrentPoint' point collection is invalid: {currentDetail}";
                return false;
            }

            if (!hasReferencePointKey || rawReferencePoint is null)
            {
                error = "Input 'ReferencePoint' is missing or invalid.";
                return false;
            }

            if (!IsPointCollectionCandidate(rawReferencePoint))
            {
                error = "Input 'ReferencePoint' must also be a valid point collection when 'CurrentPoint' provides a point list.";
                return false;
            }

            if (!TryParsePointList(rawReferencePoint, out var referenceSet, out var referenceDetail))
            {
                error = $"Input 'ReferencePoint' must also be a valid point collection when 'CurrentPoint' provides a point list: {referenceDetail}";
                return false;
            }

            return TryRegisterPointSets(currentSet, referenceSet, in parameters, out result, out error);
        }

        if (!TryParsePoint(rawCurrentPoint, out var currentPoint))
        {
            error = "Input 'CurrentPoint' is missing or invalid.";
            return false;
        }

        if (!hasReferencePointKey || rawReferencePoint is null)
        {
            error = "Input 'ReferencePoint' is missing or invalid.";
            return false;
        }

        if (IsPointCollectionCandidate(rawReferencePoint))
        {
            error = "Input 'ReferencePoint' cannot be a point collection when 'CurrentPoint' is a single point.";
            return false;
        }

        if (!TryParsePoint(rawReferencePoint, out var referencePoint))
        {
            error = "Input 'ReferencePoint' is missing or invalid.";
            return false;
        }

        return TryComputeSinglePoint(currentPoint, referencePoint, in parameters, out result, out error);
    }

    public static bool TryComputeSinglePoint(
        PointAlignmentPoint2D currentPoint,
        PointAlignmentPoint2D referencePoint,
        in PointAlignmentParameters parameters,
        out PointAlignmentResult result,
        out string error)
    {
        result = null!;

        if (!double.IsFinite(currentPoint.X) || !double.IsFinite(currentPoint.Y))
        {
            error = "Input 'CurrentPoint' contains non-finite coordinates.";
            return false;
        }

        if (!double.IsFinite(referencePoint.X) || !double.IsFinite(referencePoint.Y))
        {
            error = "Input 'ReferencePoint' contains non-finite coordinates.";
            return false;
        }

        if (!double.IsFinite(parameters.PixelSize) || parameters.PixelSize <= 0.0)
        {
            error = "PixelSize must be a positive finite number";
            return false;
        }

        // 单点偏差严格保持历史符号约定：Offset = CurrentPoint - ReferencePoint
        var offsetPxX = currentPoint.X - referencePoint.X;
        var offsetPxY = currentPoint.Y - referencePoint.Y;
        var distancePx = double.Hypot(offsetPxX, offsetPxY);

        // 正向配准映射：Reference = 1.0 * I * Current + t => t = ReferencePoint - CurrentPoint
        var txPx = referencePoint.X - currentPoint.X;
        var tyPx = referencePoint.Y - currentPoint.Y;

        var unitFactor = parameters.OutputUnit == PointAlignmentOutputUnit.Millimeter
            ? parameters.PixelSize
            : 1.0;

        var offsetX = CanonicalizeZero(offsetPxX * unitFactor);
        var offsetY = CanonicalizeZero(offsetPxY * unitFactor);
        var distance = CanonicalizeZero(distancePx * unitFactor);
        var translationX = CanonicalizeZero(txPx * unitFactor);
        var translationY = CanonicalizeZero(tyPx * unitFactor);

        if (!double.IsFinite(offsetX) || !double.IsFinite(offsetY) || !double.IsFinite(distance) ||
            !double.IsFinite(translationX) || !double.IsFinite(translationY) ||
            !double.IsFinite(txPx) || !double.IsFinite(tyPx))
        {
            error = "Point offset computation overflowed double-precision floating-point limits.";
            return false;
        }

        var transformMatrix = new double[2][]
        {
            [1.0, 0.0, CanonicalizeZero(txPx)],
            [0.0, 1.0, CanonicalizeZero(tyPx)]
        };

        var alignedPoints = new List<Position>(1)
        {
            referencePoint.ToPosition()
        };

        result = new PointAlignmentResult(
            PointAlignmentExecutionMode.SinglePoint,
            parameters.TransformModel,
            parameters.OutputUnit,
            parameters.CanonicalOutputUnit,
            parameters.CanonicalTransformModel,
            parameters.PixelSize,
            PointCount: 1,
            OffsetX: offsetX,
            OffsetY: offsetY,
            Distance: distance,
            TranslationX: translationX,
            TranslationY: translationY,
            RotationDeg: 0.0,
            Scale: 1.0,
            RmsResidual: 0.0,
            MaxResidual: 0.0,
            TransformMatrix: transformMatrix,
            AlignedPoints: alignedPoints,
            CurrentCentroid: currentPoint.ToPosition(),
            ReferenceCentroid: referencePoint.ToPosition(),
            IsCollinear: false,
            IsReflectionDetected: false,
            RotationDeterminant: 1.0,
            SourceEigenvalueRatio: 0.0);

        error = string.Empty;
        return true;
    }

    public static bool TryRegisterPointSets(
        IReadOnlyList<PointAlignmentPoint2D> currentPoints,
        IReadOnlyList<PointAlignmentPoint2D> referencePoints,
        in PointAlignmentParameters parameters,
        out PointAlignmentResult result,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(currentPoints);
        ArgumentNullException.ThrowIfNull(referencePoints);
        result = null!;

        if (!double.IsFinite(parameters.PixelSize) || parameters.PixelSize <= 0.0)
        {
            error = "PixelSize must be a positive finite number";
            return false;
        }

        if (currentPoints.Count != referencePoints.Count)
        {
            error = $"Point set count mismatch: CurrentPoints has {currentPoints.Count} points, but ReferencePoints has {referencePoints.Count} points.";
            return false;
        }

        var n = currentPoints.Count;
        if (n < 2)
        {
            error = $"Multi-point 2D registration requires at least 2 point pairs, but received {n}.";
            return false;
        }

        var globalCoordScale = 1.0;
        for (var i = 0; i < n; i++)
        {
            var p = currentPoints[i];
            var q = referencePoints[i];
            if (!double.IsFinite(p.X) || !double.IsFinite(p.Y))
            {
                error = $"CurrentPoints[{i}] contains non-finite coordinates.";
                return false;
            }

            if (!double.IsFinite(q.X) || !double.IsFinite(q.Y))
            {
                error = $"ReferencePoints[{i}] contains non-finite coordinates.";
                return false;
            }

            globalCoordScale = Math.Max(globalCoordScale, Math.Abs(p.X));
            globalCoordScale = Math.Max(globalCoordScale, Math.Abs(p.Y));
            globalCoordScale = Math.Max(globalCoordScale, Math.Abs(q.X));
            globalCoordScale = Math.Max(globalCoordScale, Math.Abs(q.Y));
        }

        var tol = ComputeCoordinateTolerance(globalCoordScale);
        if (!double.IsFinite(tol))
        {
            error = "Input point coordinates exceed safe numerical range.";
            return false;
        }

        // 双遍补偿均值，消除 1e8 级大坐标累加舍入漂移
        if (!TryComputeCompensatedCentroid(currentPoints, out var meanCurrentX, out var meanCurrentY) ||
            !TryComputeCompensatedCentroid(referencePoints, out var meanReferenceX, out var meanReferenceY))
        {
            error = "Failed to compute finite centroid for input point sets.";
            return false;
        }

        var centeredCurrentX = new double[n];
        var centeredCurrentY = new double[n];
        var centeredRefX = new double[n];
        var centeredRefY = new double[n];

        double varSrc = 0.0;
        double varDst = 0.0;
        double covSrcXX = 0.0;
        double covSrcYY = 0.0;
        double covSrcXY = 0.0;

        double h00 = 0.0;
        double h01 = 0.0;
        double h10 = 0.0;
        double h11 = 0.0;

        for (var i = 0; i < n; i++)
        {
            var px = currentPoints[i].X - meanCurrentX;
            var py = currentPoints[i].Y - meanCurrentY;
            var qx = referencePoints[i].X - meanReferenceX;
            var qy = referencePoints[i].Y - meanReferenceY;

            centeredCurrentX[i] = px;
            centeredCurrentY[i] = py;
            centeredRefX[i] = qx;
            centeredRefY[i] = qy;

            var pNormSq = Math.FusedMultiplyAdd(px, px, py * py);
            var qNormSq = Math.FusedMultiplyAdd(qx, qx, qy * qy);
            varSrc += pNormSq;
            varDst += qNormSq;

            covSrcXX = Math.FusedMultiplyAdd(px, px, covSrcXX);
            covSrcYY = Math.FusedMultiplyAdd(py, py, covSrcYY);
            covSrcXY = Math.FusedMultiplyAdd(px, py, covSrcXY);

            h00 = Math.FusedMultiplyAdd(px, qx, h00);
            h01 = Math.FusedMultiplyAdd(px, qy, h01);
            h10 = Math.FusedMultiplyAdd(py, qx, h10);
            h11 = Math.FusedMultiplyAdd(py, qy, h11);
        }

        if (!double.IsFinite(varSrc) || !double.IsFinite(varDst) ||
            !double.IsFinite(h00) || !double.IsFinite(h01) || !double.IsFinite(h10) || !double.IsFinite(h11))
        {
            error = "Centered point covariance overflowed double-precision floating-point limits.";
            return false;
        }

        // 尺度不变重复点坍缩门禁：Σ ||p_i - p̄||^2 <= N * tol^2
        var collapseThreshold = n * (tol * tol);
        if (varSrc <= collapseThreshold)
        {
            error = "Degenerate CurrentPoints: source point set collapsed to duplicate/coincident points within numerical tolerance.";
            return false;
        }

        if (varDst <= collapseThreshold)
        {
            error = "Degenerate ReferencePoints: reference point set collapsed to duplicate/coincident points within numerical tolerance.";
            return false;
        }

        // 源点集 2x2 协方差主轴/次轴无相消特征值与最大垂直离轴距离分析
        AnalyzePlanarCovariance(
            centeredCurrentX,
            centeredCurrentY,
            covSrcXX / n,
            covSrcYY / n,
            covSrcXY / n,
            out var lambdaMax,
            out var lambdaMin,
            out var maxOffAxisDistance);

        var eigenRatio = lambdaMax > 0.0 ? Math.Clamp(lambdaMin / lambdaMax, 0.0, 1.0) : 0.0;
        var isCollinear = lambdaMin <= tol * tol ||
                          maxOffAxisDistance <= tol ||
                          eigenRatio <= CollinearEigenvalueRatioThreshold;

        if (parameters.RejectCollinear && isCollinear)
        {
            error = $"Collinear source point set rejected (RejectCollinear=true): N={n}, lambda_min={lambdaMin:E3}, max_off_axis={maxOffAxisDistance:E3}, tol={tol:E3}.";
            return false;
        }

        // Kabsch-Umeyama 2D SO(2) 极分解 / 2x2 Blinn SVD：
        // H = Σ (p_i - p̄)(q_i - q̄)^T
        // tr(R(θ) * H) = (h00 + h11) cos θ + (h01 - h10) sin θ
        // 令 c = h00 + h11, sRot = h01 - h10, dx = h00 - h11, dy = h01 + h10：
        // alpha = sqrt(c^2 + sRot^2) = σ_1 + det(V U^T) σ_2 >= 0（严格真旋转 SO(2) 迹）
        // beta  = sqrt(dx^2 + dy^2)  = σ_1 - det(V U^T) σ_2 >= 0（镜像反射分量）
        // 当 det(H) < 0 时 beta > alpha，此时 V diag(1, -1) U^T 精确等价于 cos θ = c/alpha, sin θ = sRot/alpha，保证 det(R) = +1！
        var c = h00 + h11;
        var sRot = h01 - h10;
        var dxRefl = h00 - h11;
        var dyRefl = h01 + h10;

        var alpha = double.Hypot(c, sRot);
        var beta = double.Hypot(dxRefl, dyRefl);
        var scaleProductSqrt = Math.Sqrt(varSrc) * Math.Sqrt(varDst);
        var singularityThreshold = CrossCovarianceSingularityRelativeFactor * scaleProductSqrt;

        if (!double.IsFinite(alpha) || alpha <= singularityThreshold)
        {
            error = "Degenerate point correspondence: cross-covariance is singular over SO(2), leaving 2D rotation direction indeterminate.";
            return false;
        }

        var isReflectionDetected = beta > alpha + singularityThreshold;

        var cos = c / alpha;
        var sin = sRot / alpha;
        // 二次单位化抑制末位舍入，严格保证 det(R) = cos^2 + sin^2 = 1.0
        var unitNorm = double.Hypot(cos, sin);
        cos /= unitNorm;
        sin /= unitNorm;
        var rotationDet = Math.FusedMultiplyAdd(cos, cos, sin * sin);

        var rotationDeg = NormalizeAngleDegrees(Math.Atan2(sin, cos) * (180.0 / Math.PI));

        var scale = parameters.TransformModel == PointAlignmentTransformModel.Similarity
            ? alpha / varSrc
            : 1.0;

        if (!double.IsFinite(scale) || scale <= 0.0)
        {
            error = "Estimated similarity scale is non-positive or non-finite.";
            return false;
        }

        var sCos = scale * cos;
        var sSin = scale * sin;

        // t = meanReference - s * R * meanCurrent
        var rotatedMeanCurrentX = Math.FusedMultiplyAdd(sCos, meanCurrentX, -sSin * meanCurrentY);
        var rotatedMeanCurrentY = Math.FusedMultiplyAdd(sSin, meanCurrentX, sCos * meanCurrentY);
        var txPx = meanReferenceX - rotatedMeanCurrentX;
        var tyPx = meanReferenceY - rotatedMeanCurrentY;

        // 质心偏差严格保持 CurrentCentroid - ReferenceCentroid 符号约定（与单点模式 Current - Reference 一致）
        var offsetPxX = meanCurrentX - meanReferenceX;
        var offsetPxY = meanCurrentY - meanReferenceY;
        var distancePx = double.Hypot(offsetPxX, offsetPxY);

        // 在中心化局部坐标系下计算残差 r_i = s * R * (p_i - p̄) - (q_i - q̄) 及对齐点 q̂_i = q̄ + s * R * (p_i - p̄)，
        // 彻底避免 1e8 大坐标先乘 R 再加 t 带来的灾难性有效位数抵消
        var alignedPoints = new List<Position>(n);
        double sumSqResidualPx = 0.0;
        double maxResidualPx = 0.0;

        for (var i = 0; i < n; i++)
        {
            var px = centeredCurrentX[i];
            var py = centeredCurrentY[i];
            var localAlignedX = Math.FusedMultiplyAdd(sCos, px, -sSin * py);
            var localAlignedY = Math.FusedMultiplyAdd(sSin, px, sCos * py);

            var resX = localAlignedX - centeredRefX[i];
            var resY = localAlignedY - centeredRefY[i];
            var resDist = double.Hypot(resX, resY);
            sumSqResidualPx = Math.FusedMultiplyAdd(resDist, resDist, sumSqResidualPx);
            if (resDist > maxResidualPx)
            {
                maxResidualPx = resDist;
            }

            var alignedX = meanReferenceX + localAlignedX;
            var alignedY = meanReferenceY + localAlignedY;
            if (!double.IsFinite(alignedX) || !double.IsFinite(alignedY))
            {
                error = "Aligned point coordinates overflowed double-precision floating-point limits.";
                return false;
            }

            alignedPoints.Add(new Position(alignedX, alignedY));
        }

        var rmsResidualPx = Math.Sqrt(sumSqResidualPx / n);

        var unitFactor = parameters.OutputUnit == PointAlignmentOutputUnit.Millimeter
            ? parameters.PixelSize
            : 1.0;

        var offsetX = CanonicalizeZero(offsetPxX * unitFactor);
        var offsetY = CanonicalizeZero(offsetPxY * unitFactor);
        var distance = CanonicalizeZero(distancePx * unitFactor);
        var translationX = CanonicalizeZero(txPx * unitFactor);
        var translationY = CanonicalizeZero(tyPx * unitFactor);
        var rmsResidual = CanonicalizeZero(rmsResidualPx * unitFactor);
        var maxResidual = CanonicalizeZero(maxResidualPx * unitFactor);

        if (!double.IsFinite(offsetX) || !double.IsFinite(offsetY) || !double.IsFinite(distance) ||
            !double.IsFinite(translationX) || !double.IsFinite(translationY) ||
            !double.IsFinite(rmsResidual) || !double.IsFinite(maxResidual) ||
            !double.IsFinite(txPx) || !double.IsFinite(tyPx) ||
            !double.IsFinite(sCos) || !double.IsFinite(sSin))
        {
            error = "Point alignment output metrics overflowed double-precision floating-point limits.";
            return false;
        }

        var transformMatrix = new double[2][]
        {
            [CanonicalizeZero(sCos), CanonicalizeZero(-sSin), CanonicalizeZero(txPx)],
            [CanonicalizeZero(sSin), CanonicalizeZero(sCos), CanonicalizeZero(tyPx)]
        };

        result = new PointAlignmentResult(
            PointAlignmentExecutionMode.PointSet,
            parameters.TransformModel,
            parameters.OutputUnit,
            parameters.CanonicalOutputUnit,
            parameters.CanonicalTransformModel,
            parameters.PixelSize,
            PointCount: n,
            OffsetX: offsetX,
            OffsetY: offsetY,
            Distance: distance,
            TranslationX: translationX,
            TranslationY: translationY,
            RotationDeg: rotationDeg,
            Scale: scale,
            RmsResidual: rmsResidual,
            MaxResidual: maxResidual,
            TransformMatrix: transformMatrix,
            AlignedPoints: alignedPoints,
            CurrentCentroid: new Position(meanCurrentX, meanCurrentY),
            ReferenceCentroid: new Position(meanReferenceX, meanReferenceY),
            IsCollinear: isCollinear,
            IsReflectionDetected: isReflectionDetected,
            RotationDeterminant: rotationDet,
            SourceEigenvalueRatio: eigenRatio);

        error = string.Empty;
        return true;
    }

    public static double ComputeCoordinateTolerance(double globalCoordScale)
    {
        var scale = Math.Max(1.0, Math.Abs(globalCoordScale));
        return Math.Max(MinCoordinateTolerance, CoordinateRoundingUlpFactor * HalfUlpDouble * scale);
    }

    public static double NormalizeAngleDegrees(double degrees)
    {
        if (!double.IsFinite(degrees))
        {
            return double.NaN;
        }

        var normalized = degrees % 360.0;
        if (normalized >= 180.0)
        {
            normalized -= 360.0;
        }
        else if (normalized < -180.0)
        {
            normalized += 360.0;
        }

        if (normalized >= 180.0)
        {
            normalized = -180.0;
        }

        return CanonicalizeZero(normalized);
    }

    public static bool TryParseFiniteDoubleInvariant(object? raw, out double value)
    {
        value = 0.0;
        if (raw is null or bool)
        {
            return false;
        }

        double candidate;
        switch (raw)
        {
            case double d:
                candidate = d;
                break;
            case float f:
                candidate = f;
                break;
            case decimal dec:
                candidate = (double)dec;
                break;
            case int i:
                candidate = i;
                break;
            case long l:
                candidate = l;
                break;
            case short s:
                candidate = s;
                break;
            case byte b:
                candidate = b;
                break;
            case sbyte sb:
                candidate = sb;
                break;
            case uint ui:
                candidate = ui;
                break;
            case ulong ul:
                candidate = ul;
                break;
            case ushort us:
                candidate = us;
                break;
            case string text:
                if (string.IsNullOrWhiteSpace(text) ||
                    !double.TryParse(text.AsSpan().Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out candidate))
                {
                    return false;
                }
                break;
            case JsonElement jsonElement:
                if (jsonElement.ValueKind == JsonValueKind.Number)
                {
                    if (!jsonElement.TryGetDouble(out candidate))
                    {
                        return false;
                    }
                }
                else if (jsonElement.ValueKind == JsonValueKind.String)
                {
                    var str = jsonElement.GetString();
                    if (string.IsNullOrWhiteSpace(str) ||
                        !double.TryParse(str.AsSpan().Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out candidate))
                    {
                        return false;
                    }
                }
                else
                {
                    return false;
                }
                break;
            default:
                return false;
        }

        if (!double.IsFinite(candidate))
        {
            return false;
        }

        value = candidate;
        return true;
    }

    public static bool TryParseStrictBoolean(object? raw, out bool value)
    {
        value = false;
        if (raw is null)
        {
            return false;
        }

        switch (raw)
        {
            case bool b:
                value = b;
                return true;
            case string s:
                var trimmed = s.Trim();
                if (trimmed.Equals("true", StringComparison.OrdinalIgnoreCase))
                {
                    value = true;
                    return true;
                }

                if (trimmed.Equals("false", StringComparison.OrdinalIgnoreCase))
                {
                    value = false;
                    return true;
                }

                return false;
            case JsonElement je:
                if (je.ValueKind == JsonValueKind.True)
                {
                    value = true;
                    return true;
                }

                if (je.ValueKind == JsonValueKind.False)
                {
                    value = false;
                    return true;
                }

                if (je.ValueKind == JsonValueKind.String)
                {
                    return TryParseStrictBoolean(je.GetString(), out value);
                }

                return false;
            default:
                return false;
        }
    }

    public static bool TryParsePoint(object? raw, out PointAlignmentPoint2D point)
    {
        point = default;
        if (raw is null)
        {
            return false;
        }

        switch (raw)
        {
            case PointAlignmentPoint2D p:
                return TryCreateFinitePoint(p.X, p.Y, out point);
            case Position p:
                return TryCreateFinitePoint(p.X, p.Y, out point);
            case Point p:
                return TryCreateFinitePoint(p.X, p.Y, out point);
            case Point2f p:
                return TryCreateFinitePoint(p.X, p.Y, out point);
            case Point2d p:
                return TryCreateFinitePoint(p.X, p.Y, out point);
            case ValueTuple<double, double> tupleD:
                return TryCreateFinitePoint(tupleD.Item1, tupleD.Item2, out point);
            case ValueTuple<float, float> tupleF:
                return TryCreateFinitePoint(tupleF.Item1, tupleF.Item2, out point);
            case ValueTuple<int, int> tupleI:
                return TryCreateFinitePoint(tupleI.Item1, tupleI.Item2, out point);
            case double[] arrD when arrD.Length == 2:
                return TryCreateFinitePoint(arrD[0], arrD[1], out point);
            case float[] arrF when arrF.Length == 2:
                return TryCreateFinitePoint(arrF[0], arrF[1], out point);
            case int[] arrI when arrI.Length == 2:
                return TryCreateFinitePoint(arrI[0], arrI[1], out point);
            case JsonElement jsonElement:
                return TryParseJsonPoint(jsonElement, out point);
            case string jsonText:
                return TryParseJsonStringPoint(jsonText, out point);
        }

        if (raw is IDictionary<string, object> dict)
        {
            return TryGetDictionaryDouble(dict, "X", out var x) &&
                   TryGetDictionaryDouble(dict, "Y", out var y) &&
                   TryCreateFinitePoint(x, y, out point);
        }

        if (raw is IReadOnlyDictionary<string, object> roDict)
        {
            return TryGetReadOnlyDictionaryDouble(roDict, "X", out var x) &&
                   TryGetReadOnlyDictionaryDouble(roDict, "Y", out var y) &&
                   TryCreateFinitePoint(x, y, out point);
        }

        if (raw is IDictionary legacyDict)
        {
            return TryGetLegacyDictionaryDouble(legacyDict, "X", out var x) &&
                   TryGetLegacyDictionaryDouble(legacyDict, "Y", out var y) &&
                   TryCreateFinitePoint(x, y, out point);
        }

        return false;
    }

    public static bool TryParsePointList(
        object? raw,
        out List<PointAlignmentPoint2D> points,
        out string error)
    {
        points = [];
        if (raw is null)
        {
            error = "Point list is null.";
            return false;
        }

        if (raw is string text)
        {
            var trimmed = text.Trim();
            if (!trimmed.StartsWith('[') || !trimmed.EndsWith(']'))
            {
                error = "Point list string must be a valid JSON array of 2D points.";
                return false;
            }

            try
            {
                using var doc = JsonDocument.Parse(trimmed);
                return TryParseJsonPointArray(doc.RootElement, out points, out error);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                error = $"Invalid JSON point array: {ex.Message}";
                return false;
            }
        }

        if (raw is JsonElement jsonElement)
        {
            if (jsonElement.ValueKind == JsonValueKind.String)
            {
                return TryParsePointList(jsonElement.GetString(), out points, out error);
            }

            return TryParseJsonPointArray(jsonElement, out points, out error);
        }

        if (raw is IDictionary or IReadOnlyDictionary<string, object>)
        {
            error = "Expected a point sequence, not a dictionary.";
            return false;
        }

        if (raw is IEnumerable enumerable)
        {
            var list = new List<PointAlignmentPoint2D>();
            var index = 0;
            foreach (var item in enumerable)
            {
                if (!TryParsePoint(item, out var parsedPoint))
                {
                    error = $"Point at index {index} is invalid or contains non-finite coordinates.";
                    return false;
                }

                list.Add(parsedPoint);
                index++;
            }

            if (list.Count == 0)
            {
                error = "Point list cannot be empty.";
                return false;
            }

            points = list;
            error = string.Empty;
            return true;
        }

        error = $"Unsupported point list type '{raw.GetType().Name}'.";
        return false;
    }

    private static bool IsPointCollectionCandidate(object raw)
    {
        switch (raw)
        {
            case PointAlignmentPoint2D or Position or Point or Point2f or Point2d:
            case ValueTuple<double, double> or ValueTuple<float, float> or ValueTuple<int, int>:
            case double[] { Length: 2 } or float[] { Length: 2 } or int[] { Length: 2 }:
            case IDictionary or IReadOnlyDictionary<string, object>:
                return false;
            case string text:
                var trimmed = text.AsSpan().Trim();
                if (!trimmed.StartsWith("[", StringComparison.Ordinal))
                {
                    return false;
                }

                try
                {
                    using var doc = JsonDocument.Parse(text);
                    return IsJsonPointCollectionElement(doc.RootElement);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    return false;
                }
            case JsonElement jsonElement:
                return IsJsonPointCollectionElement(jsonElement);
            case IEnumerable:
                return true;
            default:
                return false;
        }
    }

    private static bool IsJsonPointCollectionElement(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.String)
        {
            var str = element.GetString();
            if (string.IsNullOrWhiteSpace(str))
            {
                return false;
            }

            return IsPointCollectionCandidate(str);
        }

        if (element.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        var length = element.GetArrayLength();
        if (length == 0)
        {
            return true;
        }

        // 区分单点 [x, y]（2 个标量）与点列表 [[x1,y1], [x2,y2]] / [{"X":...}, ...]
        var first = element[0];
        return first.ValueKind is JsonValueKind.Object or JsonValueKind.Array;
    }

    private static bool TryParseJsonPoint(JsonElement element, out PointAlignmentPoint2D point)
    {
        point = default;
        if (element.ValueKind == JsonValueKind.Object)
        {
            var hasX = false;
            var hasY = false;
            double x = 0.0;
            double y = 0.0;

            foreach (var prop in element.EnumerateObject())
            {
                if (prop.Name.Equals("X", StringComparison.OrdinalIgnoreCase))
                {
                    if (!TryParseFiniteDoubleInvariant(prop.Value, out x))
                    {
                        return false;
                    }
                    hasX = true;
                }
                else if (prop.Name.Equals("Y", StringComparison.OrdinalIgnoreCase))
                {
                    if (!TryParseFiniteDoubleInvariant(prop.Value, out y))
                    {
                        return false;
                    }
                    hasY = true;
                }
            }

            return hasX && hasY && TryCreateFinitePoint(x, y, out point);
        }

        if (element.ValueKind == JsonValueKind.Array && element.GetArrayLength() == 2)
        {
            return TryParseFiniteDoubleInvariant(element[0], out var x) &&
                   TryParseFiniteDoubleInvariant(element[1], out var y) &&
                   TryCreateFinitePoint(x, y, out point);
        }

        return false;
    }

    private static bool TryParseJsonStringPoint(string text, out PointAlignmentPoint2D point)
    {
        point = default;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var trimmed = text.Trim();
        if ((!trimmed.StartsWith('{') || !trimmed.EndsWith('}')) &&
            (!trimmed.StartsWith('[') || !trimmed.EndsWith(']')))
        {
            return false;
        }

        try
        {
            using var doc = JsonDocument.Parse(trimmed);
            return TryParseJsonPoint(doc.RootElement, out point);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return false;
        }
    }

    private static bool TryParseJsonPointArray(
        JsonElement element,
        out List<PointAlignmentPoint2D> points,
        out string error)
    {
        points = [];
        if (element.ValueKind != JsonValueKind.Array)
        {
            error = "JSON value is not an array.";
            return false;
        }

        var count = element.GetArrayLength();
        if (count == 0)
        {
            error = "Point list cannot be empty.";
            return false;
        }

        var list = new List<PointAlignmentPoint2D>(count);
        var index = 0;
        foreach (var item in element.EnumerateArray())
        {
            if (!TryParseJsonPoint(item, out var pt))
            {
                error = $"JSON point at index {index} is invalid or contains non-finite coordinates.";
                return false;
            }

            list.Add(pt);
            index++;
        }

        points = list;
        error = string.Empty;
        return true;
    }

    private static bool TryResolveOutputUnit(
        Operator @operator,
        out PointAlignmentOutputUnit outputUnit,
        out string canonicalUnit,
        out string error)
    {
        outputUnit = PointAlignmentOutputUnit.Pixel;
        canonicalUnit = PixelUnitName;

        if (!TryGetRawParameter(@operator, "OutputUnit", out var raw) || raw is null)
        {
            error = string.Empty;
            return true;
        }

        var text = ExtractStringParameter(raw);
        if (text is null)
        {
            error = "OutputUnit must be Pixel or mm";
            return false;
        }

        var trimmed = text.Trim();
        if (trimmed.Equals(PixelUnitName, StringComparison.OrdinalIgnoreCase))
        {
            outputUnit = PointAlignmentOutputUnit.Pixel;
            canonicalUnit = PixelUnitName;
            error = string.Empty;
            return true;
        }

        if (trimmed.Equals(MillimeterUnitName, StringComparison.OrdinalIgnoreCase))
        {
            outputUnit = PointAlignmentOutputUnit.Millimeter;
            canonicalUnit = MillimeterUnitName;
            error = string.Empty;
            return true;
        }

        error = "OutputUnit must be Pixel or mm";
        return false;
    }

    private static bool TryReadPixelSize(
        Operator @operator,
        out double pixelSize,
        out string error)
    {
        pixelSize = DefaultPixelSize;
        if (!TryGetRawParameter(@operator, "PixelSize", out var raw) || raw is null)
        {
            error = string.Empty;
            return true;
        }

        // 注意：绝不跳过 PixelSize 的有限正数静态校验（兼容 ValidateParameters_WithNonFinitePixelSize_ShouldReturnInvalid）
        if (!TryParseFiniteDoubleInvariant(raw, out pixelSize) || !double.IsFinite(pixelSize) || pixelSize <= 0.0)
        {
            error = "PixelSize must be a positive finite number";
            return false;
        }

        error = string.Empty;
        return true;
    }

    private static bool TryResolveTransformModel(
        Operator @operator,
        out PointAlignmentTransformModel transformModel,
        out string canonicalModel,
        out string error)
    {
        transformModel = PointAlignmentTransformModel.Rigid;
        canonicalModel = RigidModelName;

        if (!TryGetRawParameter(@operator, "TransformModel", out var raw) || raw is null)
        {
            error = string.Empty;
            return true;
        }

        var text = ExtractStringParameter(raw);
        if (text is null)
        {
            error = "TransformModel must be Rigid or Similarity";
            return false;
        }

        var trimmed = text.Trim();
        if (trimmed.Equals(RigidModelName, StringComparison.OrdinalIgnoreCase))
        {
            transformModel = PointAlignmentTransformModel.Rigid;
            canonicalModel = RigidModelName;
            error = string.Empty;
            return true;
        }

        if (trimmed.Equals(SimilarityModelName, StringComparison.OrdinalIgnoreCase))
        {
            transformModel = PointAlignmentTransformModel.Similarity;
            canonicalModel = SimilarityModelName;
            error = string.Empty;
            return true;
        }

        error = "TransformModel must be Rigid or Similarity";
        return false;
    }

    private static bool TryReadRejectCollinear(
        Operator @operator,
        out bool rejectCollinear,
        out string error)
    {
        rejectCollinear = DefaultRejectCollinear;

        if (TryGetRawParameter(@operator, "RejectCollinear", out var rawPrimary) && rawPrimary is not null)
        {
            if (!TryParseStrictBoolean(rawPrimary, out rejectCollinear))
            {
                error = "RejectCollinear must be a valid boolean (true or false)";
                return false;
            }
        }
        else if (TryGetRawParameter(@operator, "RequireNonCollinear", out var rawAlias) && rawAlias is not null)
        {
            if (!TryParseStrictBoolean(rawAlias, out rejectCollinear))
            {
                error = "RequireNonCollinear must be a valid boolean (true or false)";
                return false;
            }
        }

        error = string.Empty;
        return true;
    }

    private static bool TryGetRawParameter(Operator @operator, string name, out object? value)
    {
        foreach (var parameter in @operator.Parameters)
        {
            if (parameter.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                value = parameter.Value;
                return true;
            }
        }

        value = null;
        return false;
    }

    private static string? ExtractStringParameter(object raw)
    {
        return raw switch
        {
            string s => s,
            JsonElement { ValueKind: JsonValueKind.String } je => je.GetString(),
            _ => null
        };
    }

    private static bool TryComputeCompensatedCentroid(
        IReadOnlyList<PointAlignmentPoint2D> points,
        out double meanX,
        out double meanY)
    {
        var n = points.Count;
        double sumX = 0.0;
        double sumY = 0.0;
        for (var i = 0; i < n; i++)
        {
            sumX += points[i].X;
            sumY += points[i].Y;
        }

        var m0X = sumX / n;
        var m0Y = sumY / n;
        if (!double.IsFinite(m0X) || !double.IsFinite(m0Y))
        {
            meanX = 0.0;
            meanY = 0.0;
            return false;
        }

        double corrX = 0.0;
        double corrY = 0.0;
        for (var i = 0; i < n; i++)
        {
            corrX += points[i].X - m0X;
            corrY += points[i].Y - m0Y;
        }

        meanX = m0X + corrX / n;
        meanY = m0Y + corrY / n;
        return double.IsFinite(meanX) && double.IsFinite(meanY);
    }

    private static void AnalyzePlanarCovariance(
        double[] centeredX,
        double[] centeredY,
        double mxx,
        double myy,
        double mxy,
        out double lambdaMax,
        out double lambdaMin,
        out double maxOffAxisDistance)
    {
        var halfTrace = 0.5 * (mxx + myy);
        var halfDiff = 0.5 * (mxx - myy);
        var radius = double.Hypot(halfDiff, mxy);
        lambdaMax = Math.Max(0.0, halfTrace + radius);

        double majorX;
        double majorY;
        if (radius <= 0.0)
        {
            majorX = 1.0;
            majorY = 0.0;
        }
        else if (halfDiff >= 0.0)
        {
            var vx = halfDiff + radius;
            var vy = mxy;
            var norm = double.Hypot(vx, vy);
            majorX = vx / norm;
            majorY = vy / norm;
        }
        else
        {
            var vx = mxy;
            var vy = -halfDiff + radius;
            var norm = double.Hypot(vx, vy);
            majorX = vx / norm;
            majorY = vy / norm;
        }

        // 次特征向量 e2 = (-majorY, majorX)，直接投影求 λ_min 与最大离轴距离，避免 trace/2 - radius 的灾难性相消
        var minorX = -majorY;
        var minorY = majorX;

        var n = centeredX.Length;
        double sumPerpSq = 0.0;
        double maxPerp = 0.0;
        for (var i = 0; i < n; i++)
        {
            var perp = Math.FusedMultiplyAdd(centeredX[i], minorX, centeredY[i] * minorY);
            sumPerpSq = Math.FusedMultiplyAdd(perp, perp, sumPerpSq);
            var absPerp = Math.Abs(perp);
            if (absPerp > maxPerp)
            {
                maxPerp = absPerp;
            }
        }

        lambdaMin = sumPerpSq / n;
        maxOffAxisDistance = maxPerp;
    }

    private static bool TryCreateFinitePoint(double x, double y, out PointAlignmentPoint2D point)
    {
        if (!double.IsFinite(x) || !double.IsFinite(y))
        {
            point = default;
            return false;
        }

        point = new PointAlignmentPoint2D(x, y);
        return true;
    }

    private static bool TryGetCaseInsensitiveEntry(
        IReadOnlyDictionary<string, object> dict,
        string key,
        out object? value)
    {
        if (dict.TryGetValue(key, out value))
        {
            return true;
        }

        foreach (var pair in dict)
        {
            if (pair.Key.Equals(key, StringComparison.OrdinalIgnoreCase))
            {
                value = pair.Value;
                return true;
            }
        }

        value = null;
        return false;
    }

    private static bool TryGetDictionaryDouble(IDictionary<string, object> dict, string key, out double value)
    {
        value = 0.0;
        if (dict.TryGetValue(key, out var raw))
        {
            return TryParseFiniteDoubleInvariant(raw, out value);
        }

        foreach (var pair in dict)
        {
            if (pair.Key.Equals(key, StringComparison.OrdinalIgnoreCase))
            {
                return TryParseFiniteDoubleInvariant(pair.Value, out value);
            }
        }

        return false;
    }

    private static bool TryGetReadOnlyDictionaryDouble(IReadOnlyDictionary<string, object> dict, string key, out double value)
    {
        value = 0.0;
        return TryGetCaseInsensitiveEntry(dict, key, out var raw) &&
               TryParseFiniteDoubleInvariant(raw, out value);
    }

    private static bool TryGetLegacyDictionaryDouble(IDictionary dict, string key, out double value)
    {
        value = 0.0;
        foreach (DictionaryEntry entry in dict)
        {
            if (entry.Key?.ToString() is string k && k.Equals(key, StringComparison.OrdinalIgnoreCase))
            {
                return TryParseFiniteDoubleInvariant(entry.Value, out value);
            }
        }

        return false;
    }

    private static double CanonicalizeZero(double value) => value == 0.0 ? 0.0 : value;
}
