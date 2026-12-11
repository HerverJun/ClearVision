// GeometricFittingEngine.cs
// 纯托管工业级几何图元鲁棒拟合引擎公共契约与统一门面（零 OpenCV 依赖）：
// - 公共数学/鲁棒统计/3x3 线性代数：GeometricFittingMath
// - 直线拟合（加权正交 TLS + Huber/Tukey IRLS）：GeometricFittingLineSolver
// - 圆/圆弧拟合（Taubin 归一化代数初值 + 阻尼 Gauss-Newton 几何正交 IRLS）：GeometricFittingCircleSolver
// - 椭圆拟合（Halíř & Flusser 分块正定直接拟合 + Sampson 几何距离 IRLS）：GeometricFittingEllipseSolver

namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// 纯托管二维亚像素点坐标（零 OpenCV 依赖）。
/// </summary>
public readonly record struct GeoPoint2D(double X, double Y);

/// <summary>
/// 几何拟合鲁棒估计器模式。
/// </summary>
public enum GeoRobustEstimator
{
    L2 = 0,
    Huber = 1,
    Tukey = 2,
    Ransac = 3,
    RansacHuber = 4,
    RansacTukey = 5
}

/// <summary>
/// 纯托管直线鲁棒拟合结果。
/// </summary>
public sealed record GeoLineFitResult(
    bool Success,
    double Vx,
    double Vy,
    double X0,
    double Y0,
    double AngleDegrees,
    double SegmentStartX,
    double SegmentStartY,
    double SegmentEndX,
    double SegmentEndY,
    double SegmentLength,
    int InlierCount,
    double InlierRatio,
    double InlierResidualMean,
    double InlierResidualRmse,
    double InlierResidualMax,
    double AllResidualMean,
    double AllResidualMax,
    double RobustScale,
    double UncertaintyPx,
    int Iterations,
    bool Converged,
    IReadOnlyList<double> Weights,
    string FailureReason)
{
    public static GeoLineFitResult Failure(string reason) =>
        new(
            false,
            double.NaN,
            double.NaN,
            double.NaN,
            double.NaN,
            double.NaN,
            double.NaN,
            double.NaN,
            double.NaN,
            double.NaN,
            double.NaN,
            0,
            0.0,
            double.NaN,
            double.NaN,
            double.NaN,
            double.NaN,
            double.NaN,
            double.NaN,
            double.NaN,
            0,
            false,
            Array.Empty<double>(),
            reason);
}

/// <summary>
/// 纯托管圆/圆弧鲁棒拟合结果。
/// </summary>
public sealed record GeoCircleFitResult(
    bool Success,
    double CenterX,
    double CenterY,
    double Radius,
    double AngularSpanDegrees,
    int InlierCount,
    double InlierRatio,
    double InlierResidualMean,
    double InlierResidualRmse,
    double InlierResidualMax,
    double AllResidualMean,
    double AllResidualMax,
    double RobustScale,
    double UncertaintyPx,
    int Iterations,
    bool Converged,
    IReadOnlyList<double> Weights,
    string FailureReason)
{
    public static GeoCircleFitResult Failure(string reason) =>
        new(
            false,
            double.NaN,
            double.NaN,
            double.NaN,
            double.NaN,
            0,
            0.0,
            double.NaN,
            double.NaN,
            double.NaN,
            double.NaN,
            double.NaN,
            double.NaN,
            double.NaN,
            0,
            false,
            Array.Empty<double>(),
            reason);
}

/// <summary>
/// 纯托管椭圆鲁棒拟合结果（MajorAxis >= MinorAxis，AngleDegrees 为长轴方向角 [0, 180)）。
/// </summary>
public sealed record GeoEllipseFitResult(
    bool Success,
    double CenterX,
    double CenterY,
    double MajorAxis,
    double MinorAxis,
    double AngleDegrees,
    int InlierCount,
    double InlierRatio,
    double InlierResidualMean,
    double InlierResidualRmse,
    double InlierResidualMax,
    double AllResidualMean,
    double AllResidualMax,
    double RobustScale,
    double UncertaintyPx,
    int Iterations,
    bool Converged,
    IReadOnlyList<double> Weights,
    string FailureReason)
{
    public static GeoEllipseFitResult Failure(string reason) =>
        new(
            false,
            double.NaN,
            double.NaN,
            double.NaN,
            double.NaN,
            double.NaN,
            0,
            0.0,
            double.NaN,
            double.NaN,
            double.NaN,
            double.NaN,
            double.NaN,
            double.NaN,
            double.NaN,
            0,
            false,
            Array.Empty<double>(),
            reason);
}

/// <summary>
/// 纯托管工业几何拟合引擎（对标 HALCON fit_line_contour_xld / fit_circle_contour_xld / fit_ellipse_contour_xld 的 geohuber/geotukey 模式）。
/// </summary>
public static class GeometricFittingEngine
{
    public static GeoLineFitResult FitLine(
        ReadOnlySpan<GeoPoint2D> rawPoints,
        GeoRobustEstimator estimator = GeoRobustEstimator.Tukey,
        int ransacIterations = 200,
        double ransacInlierThreshold = 2.0,
        int maxIrlsIterations = 25,
        CancellationToken cancellationToken = default) =>
        GeometricFittingLineSolver.FitLine(
            rawPoints,
            estimator,
            ransacIterations,
            ransacInlierThreshold,
            maxIrlsIterations,
            cancellationToken);

    public static GeoCircleFitResult FitCircle(
        ReadOnlySpan<GeoPoint2D> rawPoints,
        GeoRobustEstimator estimator = GeoRobustEstimator.Tukey,
        int ransacIterations = 200,
        double ransacInlierThreshold = 2.0,
        int maxIrlsIterations = 30,
        CancellationToken cancellationToken = default) =>
        GeometricFittingCircleSolver.FitCircle(
            rawPoints,
            estimator,
            ransacIterations,
            ransacInlierThreshold,
            maxIrlsIterations,
            cancellationToken);

    public static GeoEllipseFitResult FitEllipse(
        ReadOnlySpan<GeoPoint2D> rawPoints,
        GeoRobustEstimator estimator = GeoRobustEstimator.Tukey,
        int ransacIterations = 250,
        double ransacInlierThreshold = 2.5,
        int maxIrlsIterations = 20,
        CancellationToken cancellationToken = default) =>
        GeometricFittingEllipseSolver.FitEllipse(
            rawPoints,
            estimator,
            ransacIterations,
            ransacInlierThreshold,
            maxIrlsIterations,
            cancellationToken);

    /// <summary>
    /// 加权 Taubin (1991) 归一化代数圆拟合：消除 Kåsa 代数拟合在短圆弧（&lt;120°）上的严重向心曲率坍缩偏置。
    /// </summary>
    public static bool TryFitWeightedCircleTaubin(
        ReadOnlySpan<GeoPoint2D> points,
        ReadOnlySpan<double> weights,
        double maxAllowedRadius,
        out (double CenterX, double CenterY, double Radius) circle) =>
        GeometricFittingCircleSolver.TryFitWeightedCircleTaubin(
            points,
            weights,
            maxAllowedRadius,
            out circle);

    public static double ComputeSampsonEllipseDistance(
        GeoPoint2D point,
        double centerX,
        double centerY,
        double majorAxis,
        double minorAxis,
        double angleDegrees) =>
        GeometricFittingEllipseSolver.ComputeSampsonEllipseDistance(
            point,
            centerX,
            centerY,
            majorAxis,
            minorAxis,
            angleDegrees);
}
