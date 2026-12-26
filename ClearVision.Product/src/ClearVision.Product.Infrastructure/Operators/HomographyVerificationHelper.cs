using System.Globalization;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

internal static class HomographyVerificationHelper
{
    private const double MinRelativeHomogeneousDenominator = 1e-6;
    private const double MinAbsoluteHomogeneousDenominator = 1e-18;
    private const double MinLocalJacobianDeterminant = 1e-4;
    private const double MaxLocalJacobianDeterminant = 1e4;
    private const double MinProjectedPolygonAreaPx2 = 1e-3;
    private const double MinProjectedEdgeLengthPx = 1e-3;
    private const double MinCornerSine = 1e-6;
    private const double MinAllowedAreaRatio = 0.1;
    private const double MaxAllowedAreaRatio = 8.0;
    private const double CenterOnlyMaxAreaRatio = 1.5;
    private const double CenterOnlyMaxMeanReprojectionErrorPx = 1.2;
    private const double CenterOnlyMinInlierRatio = 0.75;

    internal readonly record struct HomographyVerificationMetrics(
        bool VerificationPassed,
        int MatchCount,
        int InlierCount,
        double InlierRatio,
        double MeanReprojectionError,
        double MaxReprojectionError,
        double AreaRatio,
        bool CornersValid,
        int CornersInsideCount,
        bool ProjectedCenterInside,
        string FailureReason);

    public static bool TryEstimateAndVerify(
        Point2f[] templatePoints,
        Point2f[] searchPoints,
        Size templateSize,
        Size searchImageSize,
        double ransacThreshold,
        int minMatchCount,
        int minInliers,
        double minInlierRatio,
        out Mat? homography,
        out Point2f[] corners,
        out HomographyVerificationMetrics metrics)
    {
        return TryEstimateAndVerify(
            templatePoints,
            searchPoints,
            templateSize,
            searchImageSize,
            ransacThreshold,
            minMatchCount,
            minInliers,
            minInlierRatio,
            allowCenterOnlyProjection: false,
            out homography,
            out corners,
            out metrics);
    }

    public static bool TryEstimateAndVerify(
        Point2f[] templatePoints,
        Point2f[] searchPoints,
        Size templateSize,
        Size searchImageSize,
        double ransacThreshold,
        int minMatchCount,
        int minInliers,
        double minInlierRatio,
        bool allowCenterOnlyProjection,
        out Mat? homography,
        out Point2f[] corners,
        out HomographyVerificationMetrics metrics)
    {
        homography = null;
        corners = Array.Empty<Point2f>();
        metrics = new HomographyVerificationMetrics(
            VerificationPassed: false,
            MatchCount: templatePoints.Length,
            InlierCount: 0,
            InlierRatio: 0,
            MeanReprojectionError: double.PositiveInfinity,
            MaxReprojectionError: double.PositiveInfinity,
            AreaRatio: 0,
            CornersValid: false,
            CornersInsideCount: 0,
            ProjectedCenterInside: false,
            FailureReason: "Homography estimation failed.");

        if (templatePoints.Length != searchPoints.Length || templatePoints.Length < 4)
        {
            metrics = metrics with { FailureReason = "At least four point correspondences are required." };
            return false;
        }

        using var mask = new Mat();
        using var estimated = Cv2.FindHomography(
            InputArray.Create(templatePoints),
            InputArray.Create(searchPoints),
            HomographyMethods.Ransac,
            ransacThreshold,
            mask);

        if (estimated.Empty() || !TryReadHomographyMatrix(estimated, out var homographyMatrix))
        {
            return false;
        }

        var inlierFlags = ReadInlierFlags(mask, templatePoints.Length);
        var inlierCount = inlierFlags.Count(flag => flag);
        var inlierRatio = (double)inlierCount / templatePoints.Length;

        var projected = Cv2.PerspectiveTransform(templatePoints, estimated);
        var (meanReprojectionError, maxReprojectionError) = ComputeReprojectionErrors(projected, searchPoints, inlierFlags);

        var cornersValid = TryValidateHomographyGeometry(
            homographyMatrix,
            templateSize.Width,
            templateSize.Height,
            searchImageSize.Width,
            searchImageSize.Height,
            out var projectedCorners,
            out _,
            out var areaRatio,
            out var cornersInsideCount,
            out var projectedCenterInside,
            out var quadGeometryValid);

        corners = projectedCorners.Length == 4
            ? new[]
            {
                new Point2f((float)projectedCorners[0].X, (float)projectedCorners[0].Y),
                new Point2f((float)projectedCorners[1].X, (float)projectedCorners[1].Y),
                new Point2f((float)projectedCorners[2].X, (float)projectedCorners[2].Y),
                new Point2f((float)projectedCorners[3].X, (float)projectedCorners[3].Y)
            }
            : Array.Empty<Point2f>();

        var centerOnlyAccepted = allowCenterOnlyProjection &&
            quadGeometryValid &&
            projectedCenterInside &&
            IsCenterOnlyProjectionAcceptable(corners, areaRatio, inlierRatio, meanReprojectionError);
        var maxMeanReprojectionError = Math.Max(1.0, ransacThreshold * 1.35);
        var maxPeakReprojectionError = Math.Max(2.0, ransacThreshold * 2.5);

        var failureReason = string.Empty;
        if (templatePoints.Length < minMatchCount)
        {
            failureReason = string.Create(
                CultureInfo.InvariantCulture,
                $"Insufficient feature matches ({templatePoints.Length} < {minMatchCount}).");
        }
        else if (inlierCount < minInliers)
        {
            failureReason = string.Create(
                CultureInfo.InvariantCulture,
                $"Insufficient inliers ({inlierCount} < {minInliers}).");
        }
        else if (inlierRatio < minInlierRatio)
        {
            failureReason = string.Create(
                CultureInfo.InvariantCulture,
                $"Inlier ratio too low ({inlierRatio:F2} < {minInlierRatio:F2}).");
        }
        else if (!double.IsFinite(meanReprojectionError) ||
                 !double.IsFinite(maxReprojectionError) ||
                 meanReprojectionError > maxMeanReprojectionError ||
                 maxReprojectionError > maxPeakReprojectionError)
        {
            failureReason = string.Create(
                CultureInfo.InvariantCulture,
                $"Reprojection error too large (mean={meanReprojectionError:F2}px, max={maxReprojectionError:F2}px).");
        }
        else if (!cornersValid && !centerOnlyAccepted)
        {
            failureReason = "Projected quadrilateral is invalid.";
        }

        var verificationPassed = string.IsNullOrEmpty(failureReason);
        metrics = new HomographyVerificationMetrics(
            VerificationPassed: verificationPassed,
            MatchCount: templatePoints.Length,
            InlierCount: inlierCount,
            InlierRatio: inlierRatio,
            MeanReprojectionError: meanReprojectionError,
            MaxReprojectionError: maxReprojectionError,
            AreaRatio: areaRatio,
            CornersValid: cornersValid || centerOnlyAccepted,
            CornersInsideCount: cornersInsideCount,
            ProjectedCenterInside: projectedCenterInside,
            FailureReason: verificationPassed ? string.Empty : failureReason);

        homography = estimated.Clone();
        return verificationPassed;
    }

    /// <summary>
    /// 纯托管 3x3 单应矩阵几何门禁（零 OpenCV 原生调用）：
    /// 1. 最大范数 + Frobenius 预归一化（对任意非零齐次缩放与取负不变）；
    /// 2. 模板中心与四角齐次分母同号与消隐线裕度检查；
    /// 3. 消除投影中心物理平移后的 2x2 Schur 补局部透视雅可比行列式保向非奇异校验（det(J) &gt; MinLocalJacobianDeterminant），
    ///    严格拒绝镜像翻转（det(J) &lt;= 0）与严重局部退化；
    /// 4. 中心化双精度鞋带保向正面积与四顶点严格正叉积凸性校验。
    /// </summary>
    internal static bool TryValidateHomographyGeometry(
        double[,]? homography,
        int templateWidth,
        int templateHeight,
        int searchWidth,
        int searchHeight,
        out (double X, double Y)[] projectedCorners,
        out (double X, double Y) projectedCenter,
        out double areaRatio,
        out int cornersInsideCount,
        out bool projectedCenterInside,
        out bool quadGeometryValid)
    {
        projectedCorners = Array.Empty<(double X, double Y)>();
        projectedCenter = (double.NaN, double.NaN);
        areaRatio = 0.0;
        cornersInsideCount = 0;
        projectedCenterInside = false;
        quadGeometryValid = false;

        if (templateWidth <= 0 || templateHeight <= 0 || searchWidth <= 0 || searchHeight <= 0)
        {
            return false;
        }

        if (!TryPreNormalizeHomography(
                homography,
                out var h00, out var h01, out var h02,
                out var h10, out var h11, out var h12,
                out var h20, out var h21, out var h22))
        {
            return false;
        }

        var denomScale = Math.Max(
            Math.Max(Math.Abs(h20) * templateWidth, Math.Abs(h21) * templateHeight),
            Math.Abs(h22));
        if (!double.IsFinite(denomScale) || denomScale <= MinAbsoluteHomogeneousDenominator)
        {
            return false;
        }

        var minAllowedAbsW = Math.Max(MinAbsoluteHomogeneousDenominator, denomScale * MinRelativeHomogeneousDenominator);
        var centerX = templateWidth / 2.0;
        var centerY = templateHeight / 2.0;
        if (!TryProjectRaw(h00, h01, h02, h10, h11, h12, h20, h21, h22, centerX, centerY, minAllowedAbsW, out projectedCenter, out var centerW))
        {
            return false;
        }

        var wSign = Math.Sign(centerW);
        projectedCenterInside = IsPointInsideSearchBounds(projectedCenter.X, projectedCenter.Y, searchWidth, searchHeight);

        // 平移消除：令投影输出减去中心坐标，避免大物理平移下的有效位数抵消。
        var sh00 = h00 - (projectedCenter.X * h20);
        var sh01 = h01 - (projectedCenter.X * h21);
        var sh02 = h02 - (projectedCenter.X * h22);
        var sh10 = h10 - (projectedCenter.Y * h20);
        var sh11 = h11 - (projectedCenter.Y * h21);
        var sh12 = h12 - (projectedCenter.Y * h22);

        var jacobianValid = IsLocalSchurJacobianValid(
            sh00, sh01, sh02, sh10, sh11, sh12, h20, h21, h22,
            centerX, centerY, centerW);

        Span<(double X, double Y)> templateCorners =
        [
            (0.0, 0.0),
            (templateWidth, 0.0),
            (templateWidth, templateHeight),
            (0.0, templateHeight)
        ];

        var corners = new (double X, double Y)[4];
        var allCornersSameHalfSpace = true;
        for (var i = 0; i < 4; i++)
        {
            var tc = templateCorners[i];
            if (!TryProjectRaw(h00, h01, h02, h10, h11, h12, h20, h21, h22, tc.X, tc.Y, minAllowedAbsW, out var pc, out var cornerW) ||
                Math.Sign(cornerW) != wSign)
            {
                allCornersSameHalfSpace = false;
                continue;
            }

            corners[i] = pc;
            if (IsPointInsideSearchBounds(pc.X, pc.Y, searchWidth, searchHeight))
            {
                cornersInsideCount++;
            }

            if (jacobianValid &&
                !IsLocalSchurJacobianValid(sh00, sh01, sh02, sh10, sh11, sh12, h20, h21, h22, tc.X, tc.Y, cornerW))
            {
                jacobianValid = false;
            }
        }

        if (!allCornersSameHalfSpace)
        {
            return false;
        }

        projectedCorners = corners;
        if (!jacobianValid)
        {
            return false;
        }

        if (!TryEvaluateOrientationPreservingConvexQuad(corners, templateWidth, templateHeight, out areaRatio))
        {
            return false;
        }

        quadGeometryValid = true;
        if (cornersInsideCount >= 3)
        {
            return true;
        }

        // HPatches viewpoint pairs often crop part of the original plane. When the
        // homography is otherwise stable, a visible projected center is sufficient
        // for localization operators that report a reference point rather than a
        // full in-frame quadrilateral.
        return cornersInsideCount >= 2 && projectedCenterInside;
    }

    public static double ComputeVerificationScore(
        HomographyVerificationMetrics metrics,
        double ransacThreshold)
    {
        if (!metrics.CornersValid || metrics.InlierCount <= 0 || !double.IsFinite(metrics.MeanReprojectionError))
        {
            return 0;
        }

        var inlierScore = Math.Clamp(metrics.InlierRatio, 0, 1);
        var reprojectionPenalty = Math.Clamp(metrics.MeanReprojectionError / Math.Max(1.0, ransacThreshold * 1.35), 0, 1);
        var reprojectionScore = 1.0 - reprojectionPenalty;
        var areaScore = metrics.AreaRatio switch
        {
            < 0.25 => metrics.AreaRatio / 0.25,
            > 4.0 => Math.Max(0, 1.0 - ((metrics.AreaRatio - 4.0) / 4.0)),
            _ => 1.0
        };

        var score = (inlierScore * 0.55) + (reprojectionScore * 0.35) + (areaScore * 0.10);
        return Math.Clamp(score, 0, 1);
    }

    private static bool TryReadHomographyMatrix(Mat estimated, out double[,] matrix)
    {
        matrix = new double[3, 3];
        if (estimated.Empty() || estimated.Rows != 3 || estimated.Cols != 3)
        {
            return false;
        }

        var depth = estimated.Depth();
        if (depth == MatType.CV_64F)
        {
            for (var r = 0; r < 3; r++)
            {
                for (var c = 0; c < 3; c++)
                {
                    var val = estimated.At<double>(r, c);
                    if (!double.IsFinite(val))
                    {
                        return false;
                    }

                    matrix[r, c] = val;
                }
            }

            return true;
        }

        if (depth == MatType.CV_32F)
        {
            for (var r = 0; r < 3; r++)
            {
                for (var c = 0; c < 3; c++)
                {
                    double val = estimated.At<float>(r, c);
                    if (!double.IsFinite(val))
                    {
                        return false;
                    }

                    matrix[r, c] = val;
                }
            }

            return true;
        }

        return false;
    }

    private static bool TryPreNormalizeHomography(
        double[,]? homography,
        out double h00, out double h01, out double h02,
        out double h10, out double h11, out double h12,
        out double h20, out double h21, out double h22)
    {
        h00 = h01 = h02 = h10 = h11 = h12 = h20 = h21 = h22 = 0.0;
        if (homography is null ||
            homography.GetLength(0) != 3 ||
            homography.GetLength(1) != 3)
        {
            return false;
        }

        var r00 = homography[0, 0];
        var r01 = homography[0, 1];
        var r02 = homography[0, 2];
        var r10 = homography[1, 0];
        var r11 = homography[1, 1];
        var r12 = homography[1, 2];
        var r20 = homography[2, 0];
        var r21 = homography[2, 1];
        var r22 = homography[2, 2];

        if (!double.IsFinite(r00) || !double.IsFinite(r01) || !double.IsFinite(r02) ||
            !double.IsFinite(r10) || !double.IsFinite(r11) || !double.IsFinite(r12) ||
            !double.IsFinite(r20) || !double.IsFinite(r21) || !double.IsFinite(r22))
        {
            return false;
        }

        var maxAbs = Math.Max(
            Math.Max(Math.Max(Math.Abs(r00), Math.Abs(r01)), Math.Abs(r02)),
            Math.Max(
                Math.Max(Math.Max(Math.Abs(r10), Math.Abs(r11)), Math.Abs(r12)),
                Math.Max(Math.Max(Math.Abs(r20), Math.Abs(r21)), Math.Abs(r22))));
        if (!double.IsFinite(maxAbs) || maxAbs <= 0.0)
        {
            return false;
        }

        var s00 = r00 / maxAbs;
        var s01 = r01 / maxAbs;
        var s02 = r02 / maxAbs;
        var s10 = r10 / maxAbs;
        var s11 = r11 / maxAbs;
        var s12 = r12 / maxAbs;
        var s20 = r20 / maxAbs;
        var s21 = r21 / maxAbs;
        var s22 = r22 / maxAbs;

        var frobenius = Math.Sqrt(
            (s00 * s00) + (s01 * s01) + (s02 * s02) +
            (s10 * s10) + (s11 * s11) + (s12 * s12) +
            (s20 * s20) + (s21 * s21) + (s22 * s22));
        if (!double.IsFinite(frobenius) || frobenius <= 0.0)
        {
            return false;
        }

        h00 = s00 / frobenius;
        h01 = s01 / frobenius;
        h02 = s02 / frobenius;
        h10 = s10 / frobenius;
        h11 = s11 / frobenius;
        h12 = s12 / frobenius;
        h20 = s20 / frobenius;
        h21 = s21 / frobenius;
        h22 = s22 / frobenius;
        return true;
    }

    private static bool TryProjectRaw(
        double h00, double h01, double h02,
        double h10, double h11, double h12,
        double h20, double h21, double h22,
        double x,
        double y,
        double minAbsW,
        out (double X, double Y) projected,
        out double w)
    {
        projected = (0.0, 0.0);
        w = (h20 * x) + (h21 * y) + h22;
        if (!double.IsFinite(w) || Math.Abs(w) < minAbsW)
        {
            return false;
        }

        var u = (h00 * x) + (h01 * y) + h02;
        var v = (h10 * x) + (h11 * y) + h12;
        var px = u / w;
        var py = v / w;
        if (!double.IsFinite(px) || !double.IsFinite(py))
        {
            return false;
        }

        projected = (px, py);
        return true;
    }

    /// <summary>
    /// 在已消除投影中心物理偏移的局部齐次矩阵上，绕齐次分母 w 计算 2x2 Schur 补局部透视雅可比行列式。
    /// 对像素平移与任意非零齐次缩放完全不变，可精确拒绝镜像反射（detJ &lt;= 0）与奇异坍缩。
    /// </summary>
    private static bool IsLocalSchurJacobianValid(
        double sh00, double sh01, double sh02,
        double sh10, double sh11, double sh12,
        double h20, double h21, double h22,
        double x,
        double y,
        double w)
    {
        _ = h22;
        if (!double.IsFinite(w) || w == 0.0)
        {
            return false;
        }

        var localDx = ((sh00 * x) + (sh01 * y) + sh02) / w;
        var localDy = ((sh10 * x) + (sh11 * y) + sh12) / w;
        if (!double.IsFinite(localDx) || !double.IsFinite(localDy))
        {
            return false;
        }

        var j00 = (sh00 / w) - ((h20 / w) * localDx);
        var j01 = (sh01 / w) - ((h21 / w) * localDx);
        var j10 = (sh10 / w) - ((h20 / w) * localDy);
        var j11 = (sh11 / w) - ((h21 / w) * localDy);
        var detJ = (j00 * j11) - (j01 * j10);

        return double.IsFinite(detJ) &&
               detJ > MinLocalJacobianDeterminant &&
               detJ < MaxLocalJacobianDeterminant;
    }

    private static bool TryEvaluateOrientationPreservingConvexQuad(
        ReadOnlySpan<(double X, double Y)> corners,
        int templateWidth,
        int templateHeight,
        out double areaRatio)
    {
        areaRatio = 0.0;
        if (corners.Length != 4 || templateWidth <= 0 || templateHeight <= 0)
        {
            return false;
        }

        var cx = 0.25 * (corners[0].X + corners[1].X + corners[2].X + corners[3].X);
        var cy = 0.25 * (corners[0].Y + corners[1].Y + corners[2].Y + corners[3].Y);
        if (!double.IsFinite(cx) || !double.IsFinite(cy))
        {
            return false;
        }

        Span<double> qx = stackalloc double[4];
        Span<double> qy = stackalloc double[4];
        for (var i = 0; i < 4; i++)
        {
            qx[i] = corners[i].X - cx;
            qy[i] = corners[i].Y - cy;
            if (!double.IsFinite(qx[i]) || !double.IsFinite(qy[i]))
            {
                return false;
            }
        }

        Span<double> edgeLengths = stackalloc double[4];
        var twiceSignedArea = 0.0;
        for (var i = 0; i < 4; i++)
        {
            var next = (i + 1) & 3;
            var edx = qx[next] - qx[i];
            var edy = qy[next] - qy[i];
            var len = double.Hypot(edx, edy);
            if (!double.IsFinite(len) || len < MinProjectedEdgeLengthPx)
            {
                return false;
            }

            edgeLengths[i] = len;
            twiceSignedArea += (qx[i] * qy[next]) - (qx[next] * qy[i]);
        }

        // 模板四角顺序 (0,0)->(W,0)->(W,H)->(0,H) 在图像坐标系下有向面积严格为正；
        // 若 <= 0 则发生了镜像翻转、共线退化或自交翻转。
        var signedArea = 0.5 * twiceSignedArea;
        if (!double.IsFinite(signedArea) || signedArea < MinProjectedPolygonAreaPx2)
        {
            return false;
        }

        // 每个相邻转向叉积必须严格为正（同时排除镜像翻转、凹四边形、自交与近共线退化）。
        for (var i = 0; i < 4; i++)
        {
            var j = (i + 1) & 3;
            var k = (i + 2) & 3;
            var e1x = qx[j] - qx[i];
            var e1y = qy[j] - qy[i];
            var e2x = qx[k] - qx[j];
            var e2y = qy[k] - qy[j];
            var cross = (e1x * e2y) - (e1y * e2x);
            var minCross = MinCornerSine * edgeLengths[i] * edgeLengths[j];
            if (!double.IsFinite(cross) || cross <= minCross)
            {
                return false;
            }
        }

        if (SegmentsProperlyIntersect(qx[0], qy[0], qx[1], qy[1], qx[2], qy[2], qx[3], qy[3]) ||
            SegmentsProperlyIntersect(qx[1], qy[1], qx[2], qy[2], qx[3], qy[3], qx[0], qy[0]))
        {
            return false;
        }

        var templateArea = (double)templateWidth * templateHeight;
        var ratio = signedArea / templateArea;
        if (!double.IsFinite(ratio) || ratio < MinAllowedAreaRatio || ratio > MaxAllowedAreaRatio)
        {
            return false;
        }

        areaRatio = ratio;
        return true;
    }

    private static bool[] ReadInlierFlags(Mat mask, int expectedCount)
    {
        var flags = new bool[expectedCount];
        if (mask.Empty())
        {
            return flags;
        }

        if (mask.Rows == expectedCount)
        {
            for (var index = 0; index < expectedCount; index++)
            {
                flags[index] = mask.Get<byte>(index, 0) != 0;
            }

            return flags;
        }

        if (mask.Cols == expectedCount)
        {
            for (var index = 0; index < expectedCount; index++)
            {
                flags[index] = mask.Get<byte>(0, index) != 0;
            }
        }

        return flags;
    }

    private static (double Mean, double Max) ComputeReprojectionErrors(
        Point2f[] projected,
        Point2f[] expected,
        IReadOnlyList<bool> inlierFlags)
    {
        double sum = 0;
        double max = 0;
        var count = 0;

        for (var index = 0; index < projected.Length; index++)
        {
            if (!inlierFlags[index])
            {
                continue;
            }

            var dx = projected[index].X - expected[index].X;
            var dy = projected[index].Y - expected[index].Y;
            var error = Math.Sqrt((dx * dx) + (dy * dy));
            if (!double.IsFinite(error))
            {
                return (double.PositiveInfinity, double.PositiveInfinity);
            }

            sum += error;
            max = Math.Max(max, error);
            count++;
        }

        if (count == 0)
        {
            return (double.PositiveInfinity, double.PositiveInfinity);
        }

        return (sum / count, max);
    }

    private static bool IsCenterOnlyProjectionAcceptable(
        Point2f[] corners,
        double areaRatio,
        double inlierRatio,
        double meanReprojectionError)
    {
        return corners.Length == 4 &&
               corners.All(point => float.IsFinite(point.X) && float.IsFinite(point.Y)) &&
               SignedArea(corners) >= MinProjectedPolygonAreaPx2 &&
               inlierRatio >= CenterOnlyMinInlierRatio &&
               double.IsFinite(meanReprojectionError) &&
               areaRatio is >= MinAllowedAreaRatio and <= MaxAllowedAreaRatio &&
               (areaRatio <= CenterOnlyMaxAreaRatio ||
                meanReprojectionError <= CenterOnlyMaxMeanReprojectionErrorPx) &&
               IsOrientationPreservingConvexQuadrilateral(corners) &&
               !HasSelfIntersection(corners);
    }

    private static bool IsPointInsideSearchBounds(double x, double y, int searchWidth, int searchHeight)
    {
        return double.IsFinite(x) &&
               double.IsFinite(y) &&
               x >= -1.0 &&
               y >= -1.0 &&
               x <= searchWidth + 1.0 &&
               y <= searchHeight + 1.0;
    }

    private static double SignedArea(Point2f[] polygon)
    {
        double area = 0;
        for (var index = 0; index < polygon.Length; index++)
        {
            var current = polygon[index];
            var next = polygon[(index + 1) % polygon.Length];
            area += ((double)current.X * next.Y) - ((double)next.X * current.Y);
        }

        return area * 0.5;
    }

    private static bool IsOrientationPreservingConvexQuadrilateral(Point2f[] corners)
    {
        for (var index = 0; index < corners.Length; index++)
        {
            var a = corners[index];
            var b = corners[(index + 1) % corners.Length];
            var c = corners[(index + 2) % corners.Length];
            var cross = Cross(b - a, c - b);
            if (!double.IsFinite(cross) || cross <= 1e-6)
            {
                return false;
            }
        }

        return true;
    }

    private static bool HasSelfIntersection(Point2f[] corners)
    {
        return SegmentsIntersect(corners[0], corners[1], corners[2], corners[3]) ||
               SegmentsIntersect(corners[1], corners[2], corners[3], corners[0]);
    }

    private static bool SegmentsIntersect(Point2f a1, Point2f a2, Point2f b1, Point2f b2)
    {
        var d1 = Cross(a2 - a1, b1 - a1);
        var d2 = Cross(a2 - a1, b2 - a1);
        var d3 = Cross(b2 - b1, a1 - b1);
        var d4 = Cross(b2 - b1, a2 - b1);
        return (d1 * d2) < 0 && (d3 * d4) < 0;
    }

    private static bool SegmentsProperlyIntersect(
        double ax1, double ay1, double ax2, double ay2,
        double bx1, double by1, double bx2, double by2)
    {
        var d1 = Cross2D(ax2 - ax1, ay2 - ay1, bx1 - ax1, by1 - ay1);
        var d2 = Cross2D(ax2 - ax1, ay2 - ay1, bx2 - ax1, by2 - ay1);
        var d3 = Cross2D(bx2 - bx1, by2 - by1, ax1 - bx1, ay1 - by1);
        var d4 = Cross2D(bx2 - bx1, by2 - by1, ax2 - bx1, ay2 - by1);
        return (d1 * d2) < 0.0 && (d3 * d4) < 0.0;
    }

    private static double Cross(Point2f a, Point2f b) => ((double)a.X * b.Y) - ((double)a.Y * b.X);

    private static double Cross2D(double ax, double ay, double bx, double by) => (ax * by) - (ay * bx);
}
