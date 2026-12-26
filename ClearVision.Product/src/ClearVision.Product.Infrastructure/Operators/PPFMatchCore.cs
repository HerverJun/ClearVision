using System.Numerics;
using System.Runtime.InteropServices;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Infrastructure.PointCloud.Features;

namespace ClearVision.Product.Infrastructure.Operators;

public readonly record struct PPFMatchParameters(
    float NormalRadius,
    float FeatureRadius,
    int NumSamples,
    int ModelRefStride,
    int Seed,
    int RansacIterations,
    float InlierThreshold,
    int MinInliers,
    float DistanceStep,
    float AngleStepDeg)
{
    public float AngleStepRad => AngleStepDeg * (MathF.PI / 180f);
}

public readonly record struct PPFMatchCoreResult(
    bool IsMatched,
    Matrix4x4 TransformModelToScene,
    int InlierCount,
    int CorrespondenceCount,
    double RmsError,
    double NormalConsistency,
    bool IsAmbiguous = false,
    double AmbiguityScore = 0.0,
    double StabilityScore = 0.0);

/// <summary>
/// 纯托管（零 OpenCvSharp / 零 PointCloud 实例依赖）PPF 三维点云粗匹配统一核心：
/// 同时服务于纯托管单测（PPFMatchCore.Match）与运行态匹配器（PPFMatcher.Match / PPFMatchOperator），
/// 涵盖多输入端口大小写归一化、参数校验、量化 4D PPF 哈希检索、场景参考点投票与点对 RANSAC、
/// 多假设聚类、Coarse-to-Fine Horn 四元数 ICP 精修，以及对称歧义度/稳定性/法线一致度后验门禁。
/// </summary>
public static class PPFMatchCore
{
    public const string ModelPointCloudPortName = "ModelPointCloud";
    public const string ScenePointCloudPortName = "ScenePointCloud";

    public const double MinimumRecommendedNormalConsistency = 0.70;
    public const double MinimumRecommendedStabilityScore = 0.12;
    public const int DefaultMaxPairsPerKey = 64;
    public const int DefaultMaxCorrespondences = 5000;

    public const double DefaultNormalRadius = 0.03;
    public const double DefaultFeatureRadius = 0.08;
    public const int DefaultNumSamples = 120;
    public const int DefaultModelRefStride = 3;
    public const int DefaultSeed = 123;
    public const int DefaultRansacIterations = 800;
    public const double DefaultInlierThreshold = 0.005;
    public const int DefaultMinInliers = 80;
    public const double DefaultDistanceStep = 0.01;
    public const double DefaultAngleStepDeg = 5.0;

    public const double MinRadius = 1e-6;
    public const double MaxRadius = 1000.0;
    public const int MinNumSamples = 10;
    public const int MaxNumSamples = 5000;
    public const int MinModelRefStride = 1;
    public const int MaxModelRefStride = 50;
    public const int MinRansacIterations = 50;
    public const int MaxRansacIterations = 100000;
    public const int MinInliersFloor = 3;
    public const int MaxInliersCap = 1_000_000;
    public const double MinAngleStepDeg = 0.1;
    public const double MaxAngleStepDeg = 90.0;

    private const float MinLengthSquared = 1e-20f;
    private const int MaxQuantizedDistance = 1023;
    private const int MaxQuantizedAngle = 63;

    public static bool TryNormalizeInputPorts(Dictionary<string, object>? inputs, out string error)
    {
        error = string.Empty;
        if (inputs is null)
        {
            return true;
        }

        if (!PPFEstimationCore.TryNormalizeSingleDeclaredPort(inputs, ModelPointCloudPortName, out error))
        {
            return false;
        }

        return PPFEstimationCore.TryNormalizeSingleDeclaredPort(inputs, ScenePointCloudPortName, out error);
    }

    public static ValidationResult ValidateParameters(Operator @operator) =>
        TryParseParameters(@operator, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);

    public static bool TryParseParameters(
        Operator @operator,
        out PPFMatchParameters parameters,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        parameters = default;

        if (!PPFEstimationCore.TryReadStrictDoubleParam(@operator, "NormalRadius", DefaultNormalRadius, out var normalRadius) ||
            !double.IsFinite(normalRadius) || normalRadius < MinRadius || normalRadius > MaxRadius)
        {
            error = $"NormalRadius 必须为 [{MinRadius}, {MaxRadius}] 范围内的有限正数。";
            return false;
        }

        if (!PPFEstimationCore.TryReadStrictDoubleParam(@operator, "FeatureRadius", DefaultFeatureRadius, out var featureRadius) ||
            !double.IsFinite(featureRadius) || featureRadius < MinRadius || featureRadius > MaxRadius)
        {
            error = $"FeatureRadius 必须为 [{MinRadius}, {MaxRadius}] 范围内的有限正数。";
            return false;
        }

        if (!PPFEstimationCore.TryReadStrictIntParam(@operator, "NumSamples", DefaultNumSamples, out var numSamples) ||
            numSamples < MinNumSamples || numSamples > MaxNumSamples)
        {
            error = $"NumSamples 必须为 [{MinNumSamples}, {MaxNumSamples}] 范围内的整数。";
            return false;
        }

        if (!PPFEstimationCore.TryReadStrictIntParam(@operator, "ModelRefStride", DefaultModelRefStride, out var modelRefStride) ||
            modelRefStride < MinModelRefStride || modelRefStride > MaxModelRefStride)
        {
            error = $"ModelRefStride 必须为 [{MinModelRefStride}, {MaxModelRefStride}] 范围内的整数。";
            return false;
        }

        if (!PPFEstimationCore.TryReadStrictIntParam(@operator, "Seed", DefaultSeed, out var seed) ||
            seed < -1)
        {
            error = "Seed 必须为 -1 或非负整数。";
            return false;
        }

        if (!PPFEstimationCore.TryReadStrictIntParam(@operator, "RansacIterations", DefaultRansacIterations, out var ransacIterations) ||
            ransacIterations < MinRansacIterations || ransacIterations > MaxRansacIterations)
        {
            error = $"RansacIterations 必须为 [{MinRansacIterations}, {MaxRansacIterations}] 范围内的整数。";
            return false;
        }

        if (!PPFEstimationCore.TryReadStrictDoubleParam(@operator, "InlierThreshold", DefaultInlierThreshold, out var inlierThreshold) ||
            !double.IsFinite(inlierThreshold) || inlierThreshold < MinRadius || inlierThreshold > MaxRadius)
        {
            error = $"InlierThreshold 必须为 [{MinRadius}, {MaxRadius}] 范围内的有限正数。";
            return false;
        }

        if (!PPFEstimationCore.TryReadStrictIntParam(@operator, "MinInliers", DefaultMinInliers, out var minInliers) ||
            minInliers < MinInliersFloor || minInliers > MaxInliersCap)
        {
            error = $"MinInliers 必须为 [{MinInliersFloor}, {MaxInliersCap}] 范围内的整数。";
            return false;
        }

        if (!PPFEstimationCore.TryReadStrictDoubleParam(@operator, "DistanceStep", DefaultDistanceStep, out var distanceStep) ||
            !double.IsFinite(distanceStep) || distanceStep < MinRadius || distanceStep > MaxRadius)
        {
            error = $"DistanceStep 必须为 [{MinRadius}, {MaxRadius}] 范围内的有限正数。";
            return false;
        }

        if (!PPFEstimationCore.TryReadStrictDoubleParam(@operator, "AngleStepDeg", DefaultAngleStepDeg, out var angleStepDeg) ||
            !double.IsFinite(angleStepDeg) || angleStepDeg < MinAngleStepDeg || angleStepDeg > MaxAngleStepDeg)
        {
            error = $"AngleStepDeg 必须为 [{MinAngleStepDeg}, {MaxAngleStepDeg}] 范围内的有限正数。";
            return false;
        }

        parameters = new PPFMatchParameters(
            (float)normalRadius,
            (float)featureRadius,
            numSamples,
            modelRefStride,
            seed,
            ransacIterations,
            (float)inlierThreshold,
            minInliers,
            (float)distanceStep,
            (float)angleStepDeg);
        error = string.Empty;
        return true;
    }

    public static bool TryQuantizeKey(PPFFeature f, float distanceStep, float angleStepRad, out int key)
    {
        return PPFEstimationCore.TryQuantizeKey(f, distanceStep, angleStepRad, out key);
    }

    public static bool TryQuantizeKey64(PPFFeature f, float distanceStep, float angleStepRad, out long key)
    {
        return PPFEstimationCore.TryQuantizeKey64(f, distanceStep, angleStepRad, out key);
    }

    public static int QuantizeKey(PPFFeature f, float distanceStep, float angleStepRad)
    {
        if (!TryQuantizeKey(f, distanceStep, angleStepRad, out var key))
        {
            var qd = double.IsFinite(f.Distance) && distanceStep > 0f && float.IsFinite(distanceStep)
                ? (int)Math.Clamp(Math.Round((double)f.Distance / distanceStep), 0.0, MaxQuantizedDistance)
                : 0;
            var qa1 = double.IsFinite(f.Angle1) && angleStepRad > 0f && float.IsFinite(angleStepRad)
                ? (int)Math.Clamp(Math.Round((double)f.Angle1 / angleStepRad), 0.0, MaxQuantizedAngle)
                : 0;
            var qa2 = double.IsFinite(f.Angle2) && angleStepRad > 0f && float.IsFinite(angleStepRad)
                ? (int)Math.Clamp(Math.Round((double)f.Angle2 / angleStepRad), 0.0, MaxQuantizedAngle)
                : 0;
            var qan = double.IsFinite(f.AngleNormals) && angleStepRad > 0f && float.IsFinite(angleStepRad)
                ? (int)Math.Clamp(Math.Round((double)f.AngleNormals / angleStepRad), 0.0, MaxQuantizedAngle)
                : 0;
            return qd | (qa1 << 10) | (qa2 << 16) | (qan << 22);
        }

        return key;
    }

    public static bool TryToCellCoord(float value, double invCellSize, out int cellCoord) =>
        PPFEstimationCore.TryToCellCoord(value, invCellSize, out cellCoord);

    public static bool IsFiniteMatrix(Matrix4x4 m) =>
        float.IsFinite(m.M11) && float.IsFinite(m.M12) && float.IsFinite(m.M13) && float.IsFinite(m.M14) &&
        float.IsFinite(m.M21) && float.IsFinite(m.M22) && float.IsFinite(m.M23) && float.IsFinite(m.M24) &&
        float.IsFinite(m.M31) && float.IsFinite(m.M32) && float.IsFinite(m.M33) && float.IsFinite(m.M34) &&
        float.IsFinite(m.M41) && float.IsFinite(m.M42) && float.IsFinite(m.M43) && float.IsFinite(m.M44);

    /// <summary>
    /// 计算将单位向量 from 旋转到单位向量 to 的右手正交旋转矩阵（det = +1）。
    /// 对平行与反平行（如 from = (-1,0,0), to = (1,0,0)）均无奇异退化。
    /// </summary>
    public static Matrix4x4 RotationFromTo(Vector3 from, Vector3 to)
    {
        if (!PPFEstimationCore.TryNormalize(from, out from) ||
            !PPFEstimationCore.TryNormalize(to, out to))
        {
            return Matrix4x4.Identity;
        }

        var v = Vector3.Cross(from, to);
        var c = Math.Clamp(Vector3.Dot(from, to), -1f, 1f);

        if (v.LengthSquared() <= 1e-12f)
        {
            if (c >= 0f)
            {
                return Matrix4x4.Identity;
            }

            // 180° 旋转：选择与 from 非平行的参考轴构建正交旋转轴，避免叉积为零。
            var reference = MathF.Abs(from.X) < 0.9f ? Vector3.UnitX : Vector3.UnitY;
            var axis = Vector3.Cross(from, reference);
            if (!PPFEstimationCore.TryNormalize(axis, out axis))
            {
                axis = Vector3.UnitZ;
            }

            return Matrix4x4.CreateFromAxisAngle(axis, MathF.PI);
        }

        var s = MathF.Sqrt(v.LengthSquared());
        var axisN = v / s;
        var angle = MathF.Atan2(s, c);
        return Matrix4x4.CreateFromAxisAngle(axisN, angle);
    }

    /// <summary>
    /// 构建以给定法线为 +X 轴的右手正交局部标架（det = +1），安全处理 n = (+1,0,0) 与 (-1,0,0)。
    /// </summary>
    public static bool TryBuildLocalFrame(Vector3 normal, out Matrix4x4 frame)
    {
        frame = Matrix4x4.Identity;
        if (!PPFEstimationCore.TryNormalize(normal, out var xAxis))
        {
            return false;
        }

        var reference = MathF.Abs(xAxis.X) < 0.9f ? Vector3.UnitX : Vector3.UnitY;
        var zAxis = Vector3.Cross(xAxis, reference);
        if (!PPFEstimationCore.TryNormalize(zAxis, out zAxis))
        {
            return false;
        }

        var yAxis = Vector3.Cross(zAxis, xAxis);
        if (!PPFEstimationCore.TryNormalize(yAxis, out yAxis))
        {
            return false;
        }

        // System.Numerics.Matrix4x4 采用行向量约定：行 0/1/2 为局部基轴 X/Y/Z。
        frame = new Matrix4x4(
            xAxis.X, xAxis.Y, xAxis.Z, 0f,
            yAxis.X, yAxis.Y, yAxis.Z, 0f,
            zAxis.X, zAxis.Y, zAxis.Z, 0f,
            0f, 0f, 0f, 1f);
        return IsFiniteMatrix(frame);
    }

    public static bool TryEstimateTransformFromPair(
        Vector3 pm,
        Vector3 nm,
        Vector3 qm,
        Vector3 ps,
        Vector3 ns,
        Vector3 qs,
        out Matrix4x4 transformModelToScene)
    {
        transformModelToScene = Matrix4x4.Identity;
        if (!PPFEstimationCore.IsFinite(pm) || !PPFEstimationCore.IsFinite(qm) ||
            !PPFEstimationCore.IsFinite(ps) || !PPFEstimationCore.IsFinite(qs))
        {
            return false;
        }

        if (!PPFEstimationCore.TryNormalize(nm, out nm) || !PPFEstimationCore.TryNormalize(ns, out ns))
        {
            return false;
        }

        var dm = qm - pm;
        var ds = qs - ps;
        if (!PPFEstimationCore.TryNormalize(dm, out dm) || !PPFEstimationCore.TryNormalize(ds, out ds))
        {
            return false;
        }

        var dotModel = Vector3.Dot(nm, dm);
        var dotScene = Vector3.Dot(ns, ds);
        if (MathF.Abs(dotModel) > 1e-4f && MathF.Abs(dotScene) > 1e-4f && (dotModel * dotScene) < 0f)
        {
            ns = -ns;
        }

        var r1 = RotationFromTo(nm, ns);
        var dm1 = Vector3.TransformNormal(dm, r1);
        var u = dm1 - (ns * Vector3.Dot(dm1, ns));
        var v = ds - (ns * Vector3.Dot(ds, ns));

        if (!PPFEstimationCore.TryNormalize(u, out u) || !PPFEstimationCore.TryNormalize(v, out v))
        {
            return false;
        }

        var sin = Vector3.Dot(ns, Vector3.Cross(u, v));
        var cos = Vector3.Dot(u, v);
        var angle = MathF.Atan2(sin, cos);
        var r2 = Matrix4x4.CreateFromAxisAngle(ns, angle);

        var r = r1 * r2;
        var t = ps - Vector3.Transform(pm, r);
        r.M41 = t.X;
        r.M42 = t.Y;
        r.M43 = t.Z;

        if (!IsFiniteMatrix(r))
        {
            return false;
        }

        transformModelToScene = r;
        return true;
    }

    /// <summary>
    /// 基于 Horn 四元数法的纯托管三维刚体配准（保证 det(R) = +1 无反射退化）。
    /// 使用行向量约定：p_scene ≈ Vector3.Transform(p_model, transform)。
    /// </summary>
    public static bool TryEstimateRigidTransform(
        ReadOnlySpan<Vector3> modelPoints,
        ReadOnlySpan<Vector3> scenePoints,
        out Matrix4x4 transformModelToScene)
    {
        transformModelToScene = Matrix4x4.Identity;
        if (modelPoints.Length < 3 || modelPoints.Length != scenePoints.Length)
        {
            return false;
        }

        double mx = 0, my = 0, mz = 0;
        double sx = 0, sy = 0, sz = 0;
        int valid = 0;
        for (int i = 0; i < modelPoints.Length; i++)
        {
            var mp = modelPoints[i];
            var sp = scenePoints[i];
            if (!PPFEstimationCore.IsFinite(mp) || !PPFEstimationCore.IsFinite(sp))
            {
                continue;
            }

            mx += mp.X; my += mp.Y; mz += mp.Z;
            sx += sp.X; sy += sp.Y; sz += sp.Z;
            valid++;
        }

        if (valid < 3)
        {
            return false;
        }

        var inv = 1.0 / valid;
        mx *= inv; my *= inv; mz *= inv;
        sx *= inv; sy *= inv; sz *= inv;

        // 协方差矩阵 S = sum( p_m * p_s^T )
        double sxx = 0, sxy = 0, sxz = 0;
        double syx = 0, syy = 0, syz = 0;
        double szx = 0, szy = 0, szz = 0;
        for (int i = 0; i < modelPoints.Length; i++)
        {
            var mp = modelPoints[i];
            var sp = scenePoints[i];
            if (!PPFEstimationCore.IsFinite(mp) || !PPFEstimationCore.IsFinite(sp))
            {
                continue;
            }

            double px = mp.X - mx, py = mp.Y - my, pz = mp.Z - mz;
            double qx = sp.X - sx, qy = sp.Y - sy, qz = sp.Z - sz;

            sxx += px * qx; sxy += px * qy; sxz += px * qz;
            syx += py * qx; syy += py * qy; syz += py * qz;
            szx += pz * qx; szy += pz * qy; szz += pz * qz;
        }

        return TryEstimateRigidTransformFromCovariance(
            mx, my, mz,
            sx, sy, sz,
            sxx, sxy, sxz,
            syx, syy, syz,
            szx, szy, szz,
            out transformModelToScene);
    }

    private static bool TryEstimateRigidTransformFromCovariance(
        double mx, double my, double mz,
        double sx, double sy, double sz,
        double sxx, double sxy, double sxz,
        double syx, double syy, double syz,
        double szx, double szy, double szz,
        out Matrix4x4 transformModelToScene)
    {
        transformModelToScene = Matrix4x4.Identity;

        // Horn 4x4 对称关键矩阵 N（最大特征值对应的特征向量即最优单位四元数）。
        double[,] n =
        {
            { sxx + syy + szz, syz - szy,       szx - sxz,       sxy - syx },
            { syz - szy,       sxx - syy - szz, sxy + syx,       szx + sxz },
            { szx - sxz,       sxy + syx,      -sxx + syy - szz, syz + szy },
            { sxy - syx,       szx + sxz,       syz + szy,      -sxx - syy + szz }
        };

        if (!TryLargestEigenvector4x4(n, out var qw, out var qxOut, out var qyOut, out var qzOut))
        {
            return false;
        }

        var q = Quaternion.Normalize(new Quaternion((float)qxOut, (float)qyOut, (float)qzOut, (float)qw));
        var rot = Matrix4x4.CreateFromQuaternion(q);

        var mCentroid = new Vector3((float)mx, (float)my, (float)mz);
        var sCentroid = new Vector3((float)sx, (float)sy, (float)sz);
        var t = sCentroid - Vector3.Transform(mCentroid, rot);
        rot.M41 = t.X;
        rot.M42 = t.Y;
        rot.M43 = t.Z;

        if (!IsFiniteMatrix(rot))
        {
            return false;
        }

        transformModelToScene = rot;
        return true;
    }

    internal sealed class ManagedModelHash
    {
        public Dictionary<long, List<ModelPair>> Table { get; }
        public float DistanceStep { get; }
        public float AngleStepRad { get; }

        public ManagedModelHash(Dictionary<long, List<ModelPair>> table, float distanceStep, float angleStepRad)
        {
            Table = table;
            DistanceStep = distanceStep;
            AngleStepRad = angleStepRad;
        }
    }

    internal readonly record struct ModelPair(int RefIndex, int NeighborIndex);
    internal readonly record struct SymmetryDescriptor(double SphericalScore, double AxialScore, double ExtentScore);
    internal readonly record struct HypothesisLandscape(
        double DominantVoteRatio,
        double CompetitiveSupportRatio,
        double CompetitiveVoteRatio,
        int CompetitiveClusterCount,
        double PoseSpreadScore);

    private readonly record struct PairCorrespondence(int ModelRefIndex, int ModelNeighborIndex, int SceneRefIndex, int SceneNeighborIndex);
    private readonly record struct Correspondence(int ModelIndex, int SceneIndex);
    private readonly record struct CorrespondenceDistance(Correspondence Correspondence, double DistanceSquared);
    private readonly record struct RansacSample(Correspondence First, Correspondence Second, Correspondence Third, bool IsValid);
    private readonly record struct PairRansacSample(PairCorrespondence Correspondence, bool IsValid);
    private readonly record struct RansacEvaluation(bool IsValid, Hypothesis Hypothesis);
    private readonly record struct PairRansacEvaluation(bool IsValid, Matrix4x4 Transform, int Support, double Rms);
    private readonly record struct WorkRange(int Start, int EndExclusive);
    private readonly record struct Hypothesis(Matrix4x4 Transform, int Support, double Rms, int VoteCount, double SupportSum);
    private readonly record struct PoseCandidate(Matrix4x4 Transform, Correspondence[] Inliers, double Rms, double NormalConsistency);

    /// <summary>
    /// 纯托管统一 PPF 粗匹配与 Coarse-to-Fine ICP 精修（与运行态 PPFMatcher 共享同一核心路径）。
    /// </summary>
    public static PPFMatchCoreResult Match(
        ReadOnlySpan<Vector3> modelPoints,
        ReadOnlySpan<Vector3> modelNormals,
        ReadOnlySpan<Vector3> scenePoints,
        ReadOnlySpan<Vector3> sceneNormals,
        PPFMatchParameters parameters,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (modelPoints.Length < 3 || scenePoints.Length < 3 ||
            modelNormals.Length != modelPoints.Length ||
            sceneNormals.Length != scenePoints.Length)
        {
            return new PPFMatchCoreResult(false, Matrix4x4.Identity, 0, 0, double.PositiveInfinity, 0.0);
        }

        var rng = parameters.Seed >= 0 ? new Random(parameters.Seed) : new Random();
        return MatchPrepared(
            modelPoints.ToArray(),
            modelNormals.ToArray(),
            scenePoints.ToArray(),
            sceneNormals.ToArray(),
            cachedModelHash: null,
            featureRadius: parameters.FeatureRadius,
            distanceStep: parameters.DistanceStep,
            angleStepRad: parameters.AngleStepRad,
            numSamples: parameters.NumSamples,
            modelRefStride: parameters.ModelRefStride,
            maxPairsPerKey: DefaultMaxPairsPerKey,
            maxCorrespondences: DefaultMaxCorrespondences,
            ransacIterations: parameters.RansacIterations,
            inlierThreshold: parameters.InlierThreshold,
            minInliers: parameters.MinInliers,
            rng: rng,
            cancellationToken: cancellationToken);
    }

    internal static ManagedModelHash BuildModelHash(
        Vector3[] modelPoints,
        Vector3[] modelNormals,
        float featureRadius,
        float distanceStep,
        float angleStepRad,
        int refStride,
        int maxPairsPerKey,
        CancellationToken cancellationToken = default)
    {
        var n = modelPoints.Length;
        var table = new Dictionary<long, List<ModelPair>>(capacity: Math.Min(n * 2, 2_000_000));
        if (n < 2 || !PPFEstimationCore.TryBuildSpatialGrid(modelPoints, featureRadius, out var grid))
        {
            return new ManagedModelHash(table, distanceStep, angleStepRad);
        }

        var stride = Math.Max(1, refStride);
        var r2 = (double)featureRadius * featureRadius;
        var neighbors = new List<int>(capacity: 64);

        for (int i = 0; i < n; i += stride)
        {
            if ((i & 31) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            var p1 = modelPoints[i];
            var n1 = modelNormals[i];
            if (!PPFEstimationCore.IsFinite(p1) || !PPFEstimationCore.IsFinite(n1) || n1.LengthSquared() <= MinLengthSquared)
            {
                continue;
            }

            neighbors.Clear();
            PPFEstimationCore.CollectRadiusNeighbors(modelPoints, i, grid, r2, neighbors);
            if (neighbors.Count == 0)
            {
                continue;
            }

            for (int t = 0; t < neighbors.Count; t++)
            {
                var j = neighbors[t];
                var p2 = modelPoints[j];
                var n2 = modelNormals[j];

                if (PPFEstimationCore.TryComputeCanonicalFeature(p1, n1, p2, n2, out var f) &&
                    f.Distance > 0f &&
                    TryQuantizeKey64(f, distanceStep, angleStepRad, out var key))
                {
                    AddModelPair(table, key, new ModelPair(i, j), maxPairsPerKey);
                }

                // 同步写入反向有序点对，避免参考点跳采丢弃反向配对
                if (PPFEstimationCore.TryComputeCanonicalFeature(p2, n2, p1, n1, out var fr) &&
                    fr.Distance > 0f &&
                    TryQuantizeKey64(fr, distanceStep, angleStepRad, out var kr))
                {
                    AddModelPair(table, kr, new ModelPair(j, i), maxPairsPerKey);
                }
            }
        }

        return new ManagedModelHash(table, distanceStep, angleStepRad);
    }

    internal static PPFMatchCoreResult MatchPrepared(
        Vector3[] modelPoints,
        Vector3[] modelNormals,
        Vector3[] scenePoints,
        Vector3[] sceneNormals,
        ManagedModelHash? cachedModelHash,
        float featureRadius,
        float distanceStep,
        float angleStepRad,
        int numSamples,
        int modelRefStride,
        int maxPairsPerKey,
        int maxCorrespondences,
        int ransacIterations,
        float inlierThreshold,
        int minInliers,
        Random rng,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (modelPoints.Length < 3 || scenePoints.Length < 3 ||
            modelNormals.Length != modelPoints.Length ||
            sceneNormals.Length != scenePoints.Length)
        {
            return new PPFMatchCoreResult(false, Matrix4x4.Identity, 0, 0, double.PositiveInfinity, 0.0);
        }

        var symmetry = ComputeSymmetryDescriptor(modelPoints, cancellationToken);
        var modelHash = cachedModelHash ?? BuildModelHash(
            modelPoints,
            modelNormals,
            featureRadius,
            distanceStep,
            angleStepRad,
            modelRefStride,
            maxPairsPerKey,
            cancellationToken);

        if (modelHash.Table.Count == 0 ||
            !PPFEstimationCore.TryBuildSpatialGrid(scenePoints, featureRadius, out var sceneFeatureGrid))
        {
            return new PPFMatchCoreResult(false, Matrix4x4.Identity, 0, 0, double.PositiveInfinity, 0.0);
        }

        var correspondences = BuildSceneCorrespondences(
            modelHash,
            scenePoints,
            sceneNormals,
            sceneFeatureGrid,
            featureRadius,
            distanceStep,
            angleStepRad,
            numSamples,
            maxCorrespondences,
            rng,
            cancellationToken);

        var pairCorrespondences = BuildScenePairCorrespondences(
            modelHash,
            scenePoints,
            sceneNormals,
            sceneFeatureGrid,
            featureRadius,
            distanceStep,
            angleStepRad,
            numSamples,
            maxCorrespondences,
            rng,
            cancellationToken);

        var correspondenceSaturated =
            correspondences.Count >= (int)(maxCorrespondences * 0.95) ||
            pairCorrespondences.Count >= (int)(maxCorrespondences * 0.95);
        var effectiveRansacIterations = correspondenceSaturated
            ? Math.Min(ransacIterations * 3, 5000)
            : ransacIterations;

        if (correspondences.Count < 3 && pairCorrespondences.Count == 0)
        {
            return new PPFMatchCoreResult(
                false,
                Matrix4x4.Identity,
                0,
                Math.Max(correspondences.Count, pairCorrespondences.Count),
                double.PositiveInfinity,
                0.0);
        }

        if (!PPFEstimationCore.TryBuildSpatialGrid(scenePoints, inlierThreshold, out var nnGrid))
        {
            return new PPFMatchCoreResult(
                false,
                Matrix4x4.Identity,
                0,
                Math.Max(correspondences.Count, pairCorrespondences.Count),
                double.PositiveInfinity,
                0.0);
        }

        var evalIndices = BuildEvaluationIndices(modelPoints.Length, targetCount: 1500);
        var refineIndices = BuildEvaluationIndices(modelPoints.Length, targetCount: Math.Max(7000, Math.Min(modelPoints.Length, minInliers)));
        var threshold2 = (double)inlierThreshold * inlierThreshold;

        var (bestT, bestInliers, bestRms, bestSupport, secondaryT, secondarySupport, secondaryRms, hypothesisLandscape) =
            correspondences.Count >= 3
                ? RansacRigidTransform(
                    correspondences,
                    modelPoints,
                    scenePoints,
                    nnGrid,
                    evalIndices,
                    effectiveRansacIterations,
                    inlierThreshold,
                    minInliers,
                    rng,
                    cancellationToken)
                : (Matrix4x4.Identity, Array.Empty<Correspondence>(), double.PositiveInfinity, 0, Matrix4x4.Identity, 0, double.PositiveInfinity, new HypothesisLandscape(0.0, 0.0, 0.0, 0, 0.0));

        var (pairBestT, pairBestInliers, pairBestRms, pairBestSupport) =
            pairCorrespondences.Count > 0
                ? RansacRigidTransformFromPairs(
                    pairCorrespondences,
                    modelPoints,
                    modelNormals,
                    scenePoints,
                    sceneNormals,
                    nnGrid,
                    evalIndices,
                    effectiveRansacIterations,
                    inlierThreshold,
                    minInliers,
                    rng,
                    cancellationToken)
                : (Matrix4x4.Identity, Array.Empty<Correspondence>(), double.PositiveInfinity, 0);

        // 当 RANSAC 使用子采样评估集（evalIndices < refineIndices）时，对按比例有望达标或 minInliers 高于子采样上限的候选先用完整评估集复核，避免子采样上限误拒
        if (refineIndices.Length > evalIndices.Length)
        {
            var needsFullEvalCheck = minInliers > evalIndices.Length;

            if (bestInliers.Length < minInliers &&
                bestSupport > 0 &&
                (needsFullEvalCheck || (long)bestSupport * refineIndices.Length >= (long)minInliers * evalIndices.Length))
            {
                var fullBestInliers = CollectInliers(modelPoints, scenePoints, nnGrid, refineIndices, bestT, threshold2, cancellationToken);
                if (fullBestInliers.Length >= minInliers)
                {
                    bestInliers = fullBestInliers;
                    bestSupport = fullBestInliers.Length;
                    bestRms = ComputeRms(modelPoints, scenePoints, fullBestInliers, bestT);
                }
            }

            if (secondarySupport > 0 &&
                secondarySupport < minInliers &&
                (needsFullEvalCheck || (long)secondarySupport * refineIndices.Length >= (long)minInliers * evalIndices.Length))
            {
                var fullSecondaryInliers = CollectInliers(modelPoints, scenePoints, nnGrid, refineIndices, secondaryT, threshold2, cancellationToken);
                if (fullSecondaryInliers.Length >= minInliers)
                {
                    secondarySupport = fullSecondaryInliers.Length;
                    secondaryRms = ComputeRms(modelPoints, scenePoints, fullSecondaryInliers, secondaryT);
                }
            }

            if (pairBestInliers.Length < minInliers &&
                pairBestSupport > 0 &&
                (needsFullEvalCheck || (long)pairBestSupport * refineIndices.Length >= (long)minInliers * evalIndices.Length))
            {
                var fullPairInliers = CollectInliers(modelPoints, scenePoints, nnGrid, refineIndices, pairBestT, threshold2, cancellationToken);
                if (fullPairInliers.Length >= minInliers)
                {
                    pairBestInliers = fullPairInliers;
                    pairBestRms = ComputeRms(modelPoints, scenePoints, fullPairInliers, pairBestT);
                }
            }
        }

        if (bestInliers.Length < minInliers && pairBestInliers.Length < minInliers)
        {
            var correspondenceCount = Math.Max(correspondences.Count, pairCorrespondences.Count);
            var rms = double.IsFinite(bestRms) ? bestRms : pairBestRms;
            return new PPFMatchCoreResult(
                false,
                Matrix4x4.Identity,
                Math.Max(bestInliers.Length, pairBestInliers.Length),
                correspondenceCount,
                rms,
                0.0);
        }

        var coarseThreshold = inlierThreshold * 4f;
        if (!PPFEstimationCore.TryBuildSpatialGrid(scenePoints, coarseThreshold, out var coarseGrid))
        {
            coarseGrid = nnGrid;
        }

        Matrix4x4 refined = Matrix4x4.Identity;
        Correspondence[] refinedInliers = Array.Empty<Correspondence>();
        var refinedRms = double.PositiveInfinity;
        var normalConsistency = 0.0;
        if (bestInliers.Length >= minInliers)
        {
            (refined, refinedInliers, refinedRms, normalConsistency) = RefineHypothesis(
                modelPoints,
                modelNormals,
                scenePoints,
                sceneNormals,
                coarseGrid,
                nnGrid,
                refineIndices,
                bestT,
                coarseThreshold,
                inlierThreshold,
                minInliers,
                cancellationToken);
        }

        if (refinedInliers.Length < minInliers && pairBestInliers.Length < minInliers)
        {
            return new PPFMatchCoreResult(
                false,
                Matrix4x4.Identity,
                refinedInliers.Length,
                correspondences.Count,
                refinedRms,
                0.0);
        }

        Matrix4x4 refinedSecondary = Matrix4x4.Identity;
        Correspondence[] refinedSecondaryInliers = Array.Empty<Correspondence>();
        var refinedSecondaryRms = double.PositiveInfinity;
        var secondaryNormalConsistency = 0.0;

        if (secondarySupport >= minInliers)
        {
            (refinedSecondary, refinedSecondaryInliers, refinedSecondaryRms, secondaryNormalConsistency) = RefineHypothesis(
                modelPoints,
                modelNormals,
                scenePoints,
                sceneNormals,
                coarseGrid,
                nnGrid,
                refineIndices,
                secondaryT,
                coarseThreshold,
                inlierThreshold,
                minInliers,
                cancellationToken);
        }

        var pointAmbiguityScore = ComputeAmbiguityScore(
            refinedInliers.Length,
            refinedRms,
            normalConsistency,
            refinedSecondaryInliers.Length,
            refinedSecondaryRms,
            secondaryNormalConsistency,
            symmetry,
            hypothesisLandscape);
        var pointAmbiguous = IsAmbiguousPose(
            refinedInliers.Length,
            refinedSecondaryInliers.Length,
            refined,
            refinedSecondary,
            inlierThreshold,
            pointAmbiguityScore,
            symmetry,
            refinedRms,
            refinedSecondaryRms,
            normalConsistency,
            secondaryNormalConsistency,
            hypothesisLandscape);
        var pointPoseSeparation = TranslationDistance(refined, refinedSecondary);

        Matrix4x4 refinedPair = Matrix4x4.Identity;
        Correspondence[] refinedPairInliers = Array.Empty<Correspondence>();
        var refinedPairRms = double.PositiveInfinity;
        var pairNormalConsistency = 0.0;
        if (pairBestInliers.Length >= minInliers)
        {
            (refinedPair, refinedPairInliers, refinedPairRms, pairNormalConsistency) = RefineHypothesis(
                modelPoints,
                modelNormals,
                scenePoints,
                sceneNormals,
                coarseGrid,
                nnGrid,
                refineIndices,
                pairBestT,
                coarseThreshold,
                inlierThreshold,
                minInliers,
                cancellationToken);
        }

        var candidateTranslationTolerance = Math.Max(inlierThreshold * 6.0, 1e-6);
        const double candidateRotationToleranceDeg = 8.0;
        var candidates = new List<PoseCandidate>(capacity: 3);
        if (refinedInliers.Length >= minInliers)
        {
            candidates.Add(new PoseCandidate(refined, refinedInliers, refinedRms, normalConsistency));
        }

        if (refinedSecondaryInliers.Length >= minInliers)
        {
            candidates.Add(new PoseCandidate(refinedSecondary, refinedSecondaryInliers, refinedSecondaryRms, secondaryNormalConsistency));
        }

        if (refinedPairInliers.Length >= minInliers)
        {
            candidates.Add(new PoseCandidate(refinedPair, refinedPairInliers, refinedPairRms, pairNormalConsistency));
        }

        if (candidates.Count == 0)
        {
            var fallbackInliers = Math.Max(refinedInliers.Length, refinedPairInliers.Length);
            var fallbackCorrespondences = Math.Max(correspondences.Count, pairCorrespondences.Count);
            var fallbackRms = double.IsFinite(refinedRms) ? refinedRms : refinedPairRms;
            return new PPFMatchCoreResult(false, Matrix4x4.Identity, fallbackInliers, fallbackCorrespondences, fallbackRms, 0.0);
        }

        candidates.Sort(ComparePoseCandidates);
        var distinctCandidates = new List<PoseCandidate>(capacity: 2);
        var samePlacementTranslationTolerance = Math.Max(inlierThreshold * 12.0, 1e-6);
        var decisiveRmsMargin = Math.Max(inlierThreshold * 0.1, 1e-6);
        foreach (var candidate in candidates)
        {
            var merged = false;
            for (var index = 0; index < distinctCandidates.Count; index++)
            {
                var existing = distinctCandidates[index];
                if (AreTransformsSimilar(existing.Transform, candidate.Transform, candidateTranslationTolerance, candidateRotationToleranceDeg))
                {
                    merged = true;
                    break;
                }

                if (TranslationDistance(existing.Transform, candidate.Transform) > samePlacementTranslationTolerance)
                {
                    continue;
                }

                var requiredSupportGain = Math.Max(200, (int)Math.Round(existing.Inliers.Length * 0.20));
                var candidateIsDecisivelyBetter =
                    candidate.Inliers.Length >= existing.Inliers.Length + requiredSupportGain &&
                    candidate.Rms <= existing.Rms + decisiveRmsMargin &&
                    candidate.NormalConsistency >= existing.NormalConsistency - 0.03;
                var existingIsDecisivelyBetter =
                    existing.Inliers.Length >= candidate.Inliers.Length + requiredSupportGain &&
                    existing.Rms <= candidate.Rms + decisiveRmsMargin &&
                    existing.NormalConsistency >= candidate.NormalConsistency - 0.03;

                if (candidateIsDecisivelyBetter)
                {
                    distinctCandidates[index] = candidate;
                    merged = true;
                    break;
                }

                if (existingIsDecisivelyBetter)
                {
                    merged = true;
                    break;
                }
            }

            if (merged)
            {
                continue;
            }

            distinctCandidates.Add(candidate);
            if (distinctCandidates.Count == 2)
            {
                break;
            }
        }

        if (distinctCandidates.Count == 0)
        {
            return new PPFMatchCoreResult(
                false,
                Matrix4x4.Identity,
                0,
                Math.Max(correspondences.Count, pairCorrespondences.Count),
                double.PositiveInfinity,
                0.0);
        }

        refined = distinctCandidates[0].Transform;
        refinedInliers = distinctCandidates[0].Inliers;
        refinedRms = distinctCandidates[0].Rms;
        normalConsistency = distinctCandidates[0].NormalConsistency;

        if (distinctCandidates.Count > 1)
        {
            refinedSecondary = distinctCandidates[1].Transform;
            refinedSecondaryInliers = distinctCandidates[1].Inliers;
            refinedSecondaryRms = distinctCandidates[1].Rms;
            secondaryNormalConsistency = distinctCandidates[1].NormalConsistency;
        }
        else
        {
            refinedSecondary = Matrix4x4.Identity;
            refinedSecondaryInliers = Array.Empty<Correspondence>();
            refinedSecondaryRms = double.PositiveInfinity;
            secondaryNormalConsistency = 0.0;
        }

        var ambiguityScore = ComputeAmbiguityScore(
            refinedInliers.Length,
            refinedRms,
            normalConsistency,
            refinedSecondaryInliers.Length,
            refinedSecondaryRms,
            secondaryNormalConsistency,
            symmetry,
            hypothesisLandscape);
        var stabilityScore = ComputeStabilityScore(
            refinedInliers.Length,
            refinedRms,
            normalConsistency,
            refinedSecondaryInliers.Length,
            refinedSecondaryRms,
            secondaryNormalConsistency,
            symmetry,
            hypothesisLandscape);
        var ambiguous = IsAmbiguousPose(
            refinedInliers.Length,
            refinedSecondaryInliers.Length,
            refined,
            refinedSecondary,
            inlierThreshold,
            ambiguityScore,
            symmetry,
            refinedRms,
            refinedSecondaryRms,
            normalConsistency,
            secondaryNormalConsistency,
            hypothesisLandscape);
        var poseSeparationThreshold = Math.Max(inlierThreshold * 20.0, 1e-6);
        if (pointAmbiguityScore >= 0.95 ||
            (pointAmbiguous && pointPoseSeparation >= poseSeparationThreshold) ||
            (pointPoseSeparation >= poseSeparationThreshold && pointAmbiguityScore >= 0.80))
        {
            ambiguous = true;
            ambiguityScore = Math.Max(ambiguityScore, pointAmbiguityScore);
        }

        if (!ambiguous && ShouldForceSphericalAmbiguity(
                refinedInliers.Length,
                refinedSecondaryInliers.Length,
                normalConsistency,
                symmetry,
                hypothesisLandscape))
        {
            ambiguous = true;
            ambiguityScore = Math.Max(ambiguityScore, symmetry.SphericalScore);
            stabilityScore = Math.Min(stabilityScore, 1.0 - symmetry.SphericalScore);
        }

        var passedNormalConsistency = normalConsistency >= MinimumRecommendedNormalConsistency;
        var passedStability = stabilityScore >= MinimumRecommendedStabilityScore;
        var isMatched = !ambiguous && passedNormalConsistency && passedStability;
        return new PPFMatchCoreResult(
            isMatched,
            refined,
            refinedInliers.Length,
            Math.Max(correspondences.Count, pairCorrespondences.Count),
            refinedRms,
            normalConsistency,
            ambiguous,
            ambiguityScore,
            stabilityScore);
    }

    private static void AddModelPair(Dictionary<long, List<ModelPair>> table, long key, ModelPair pair, int maxPairsPerKey)
    {
        ref var list = ref CollectionsMarshal.GetValueRefOrAddDefault(table, key, out var exists);
        if (!exists || list is null)
        {
            list = new List<ModelPair>(capacity: 8);
        }

        if (list.Count < maxPairsPerKey)
        {
            list.Add(pair);
        }
    }

    private static List<Correspondence> BuildSceneCorrespondences(
        ManagedModelHash modelHash,
        Vector3[] scenePoints,
        Vector3[] sceneNormals,
        PPFEstimationCore.ManagedSpatialGrid sceneGrid,
        float featureRadius,
        float distanceStep,
        float angleStepRad,
        int numSamples,
        int maxCorrespondences,
        Random rng,
        CancellationToken cancellationToken)
    {
        var r2 = (double)featureRadius * featureRadius;
        var neighbors = new List<int>(capacity: 64);
        var correspondences = new List<Correspondence>(capacity: Math.Min(maxCorrespondences, 8192));

        var sampleCount = Math.Min(numSamples, scenePoints.Length);
        var sampleIndices = BuildSampleIndices(scenePoints.Length, sampleCount, rng);
        for (int s = 0; s < sampleCount; s++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var i = sampleIndices[s];
            var p1 = scenePoints[i];
            var n1 = sceneNormals[i];
            if (!PPFEstimationCore.IsFinite(p1) || !PPFEstimationCore.IsFinite(n1) || n1.LengthSquared() <= MinLengthSquared)
            {
                continue;
            }

            neighbors.Clear();
            PPFEstimationCore.CollectRadiusNeighbors(scenePoints, i, sceneGrid, r2, neighbors);
            if (neighbors.Count == 0)
            {
                continue;
            }

            var votes = new Dictionary<int, int>(capacity: 64);
            for (int t = 0; t < neighbors.Count; t++)
            {
                var j = neighbors[t];
                var p2 = scenePoints[j];
                var n2 = sceneNormals[j];
                if (!PPFEstimationCore.TryComputeCanonicalFeature(p1, n1, p2, n2, out var f) ||
                    f.Distance <= 0f ||
                    !TryQuantizeKey64(f, distanceStep, angleStepRad, out var key) ||
                    !modelHash.Table.TryGetValue(key, out var candidates))
                {
                    continue;
                }

                var take = Math.Min(candidates.Count, 8);
                for (int c = 0; c < take; c++)
                {
                    var pair = candidates[c];
                    votes.TryGetValue(pair.RefIndex, out var count);
                    votes[pair.RefIndex] = count + 1;
                }
            }

            if (votes.Count == 0)
            {
                continue;
            }

            var top = votes
                .OrderByDescending(kv => kv.Value)
                .Take(5)
                .Select(kv => kv.Key);

            foreach (var modelRef in top)
            {
                correspondences.Add(new Correspondence(modelRef, i));
                if (correspondences.Count >= maxCorrespondences)
                {
                    return correspondences;
                }
            }
        }

        return correspondences;
    }

    private static List<PairCorrespondence> BuildScenePairCorrespondences(
        ManagedModelHash modelHash,
        Vector3[] scenePoints,
        Vector3[] sceneNormals,
        PPFEstimationCore.ManagedSpatialGrid sceneGrid,
        float featureRadius,
        float distanceStep,
        float angleStepRad,
        int numSamples,
        int maxCorrespondences,
        Random rng,
        CancellationToken cancellationToken)
    {
        var r2 = (double)featureRadius * featureRadius;
        var neighbors = new List<int>(capacity: 64);
        var correspondences = new List<PairCorrespondence>(capacity: Math.Min(maxCorrespondences, 8192));

        var sampleCount = Math.Min(numSamples, scenePoints.Length);
        var sampleIndices = BuildSampleIndices(scenePoints.Length, sampleCount, rng);
        for (int s = 0; s < sampleCount; s++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var i = sampleIndices[s];
            var p1 = scenePoints[i];
            var n1 = sceneNormals[i];
            if (!PPFEstimationCore.IsFinite(p1) || !PPFEstimationCore.IsFinite(n1) || n1.LengthSquared() <= MinLengthSquared)
            {
                continue;
            }

            neighbors.Clear();
            PPFEstimationCore.CollectRadiusNeighbors(scenePoints, i, sceneGrid, r2, neighbors);
            if (neighbors.Count == 0)
            {
                continue;
            }

            var takeNeighbors = Math.Min(neighbors.Count, 24);
            for (int t = 0; t < takeNeighbors; t++)
            {
                var j = neighbors[t];
                var p2 = scenePoints[j];
                var n2 = sceneNormals[j];
                if (!PPFEstimationCore.TryComputeCanonicalFeature(p1, n1, p2, n2, out var f) ||
                    f.Distance <= 0f ||
                    !TryQuantizeKey64(f, distanceStep, angleStepRad, out var key) ||
                    !modelHash.Table.TryGetValue(key, out var candidates))
                {
                    continue;
                }

                var take = Math.Min(candidates.Count, 10);
                for (int c = 0; c < take; c++)
                {
                    var pair = candidates[c];
                    correspondences.Add(new PairCorrespondence(pair.RefIndex, pair.NeighborIndex, i, j));
                    if (correspondences.Count >= maxCorrespondences)
                    {
                        return correspondences;
                    }
                }
            }
        }

        return correspondences;
    }

    private static (Matrix4x4 Transform, Correspondence[] Inliers, double BestRms, int BestSupport) RansacRigidTransformFromPairs(
        List<PairCorrespondence> pool,
        Vector3[] modelPoints,
        Vector3[] modelNormals,
        Vector3[] scenePoints,
        Vector3[] sceneNormals,
        PPFEstimationCore.ManagedSpatialGrid sceneGrid,
        int[] evalModelIndices,
        int iterations,
        float inlierThreshold,
        int minInliers,
        Random rng,
        CancellationToken cancellationToken)
    {
        var threshold2 = (double)inlierThreshold * inlierThreshold;
        var samples = BuildPairRansacSamples(pool, iterations, rng);
        var evaluations = EvaluatePairRansacSamples(
            samples,
            modelPoints,
            modelNormals,
            scenePoints,
            sceneNormals,
            sceneGrid,
            evalModelIndices,
            threshold2,
            cancellationToken);

        Matrix4x4 bestT = Matrix4x4.Identity;
        int bestCount = 0;
        double bestRms = double.PositiveInfinity;

        for (int it = 0; it < evaluations.Length; it++)
        {
            if ((it & 127) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            var evaluation = evaluations[it];
            if (!evaluation.IsValid)
            {
                continue;
            }

            if (evaluation.Support > bestCount || (evaluation.Support == bestCount && evaluation.Rms < bestRms))
            {
                bestCount = evaluation.Support;
                bestRms = evaluation.Rms;
                bestT = evaluation.Transform;
            }
        }

        if (bestCount < minInliers)
        {
            return (bestT, Array.Empty<Correspondence>(), bestRms, bestCount);
        }

        var inliers = CollectInliers(modelPoints, scenePoints, sceneGrid, evalModelIndices, bestT, threshold2, cancellationToken);
        return (bestT, inliers, bestRms, bestCount);
    }

    private static (Matrix4x4 Transform, Correspondence[] Inliers, double BestRms, int BestSupport, Matrix4x4 SecondaryTransform, int SecondarySupport, double SecondaryRms, HypothesisLandscape Landscape) RansacRigidTransform(
        List<Correspondence> pool,
        Vector3[] modelPoints,
        Vector3[] scenePoints,
        PPFEstimationCore.ManagedSpatialGrid sceneGrid,
        int[] evalModelIndices,
        int iterations,
        float inlierThreshold,
        int minInliers,
        Random rng,
        CancellationToken cancellationToken)
    {
        var threshold2 = (double)inlierThreshold * inlierThreshold;
        var translationMergeTolerance = Math.Max(inlierThreshold * 4.0, 1e-6);
        const double rotationMergeToleranceDeg = 4.0;
        var hypotheses = new List<Hypothesis>(capacity: 6);

        var samples = BuildRansacSamples(pool, iterations, rng);
        var evaluations = EvaluateRansacSamples(
            samples,
            modelPoints,
            scenePoints,
            sceneGrid,
            evalModelIndices,
            threshold2,
            cancellationToken);

        for (int it = 0; it < evaluations.Length; it++)
        {
            if ((it & 63) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            var evaluation = evaluations[it];
            if (!evaluation.IsValid)
            {
                continue;
            }

            UpsertHypothesis(hypotheses, evaluation.Hypothesis, translationMergeTolerance, rotationMergeToleranceDeg);
        }

        hypotheses.Sort(CompareHypotheses);
        if (hypotheses.Count == 0)
        {
            return (Matrix4x4.Identity, Array.Empty<Correspondence>(), double.PositiveInfinity, 0, Matrix4x4.Identity, 0, double.PositiveInfinity, new HypothesisLandscape(0.0, 0.0, 0.0, 0, 0.0));
        }

        var best = hypotheses[0];
        var landscape = AnalyzeHypothesisLandscape(hypotheses, best, inlierThreshold);
        var secondary = hypotheses.Count > 1
            ? hypotheses[1]
            : new Hypothesis(Matrix4x4.Identity, 0, double.PositiveInfinity, 0, 0.0);

        if (best.Support < minInliers)
        {
            return (best.Transform, Array.Empty<Correspondence>(), best.Rms, best.Support, secondary.Transform, secondary.Support, secondary.Rms, landscape);
        }

        var inliers = CollectInliers(modelPoints, scenePoints, sceneGrid, evalModelIndices, best.Transform, threshold2, cancellationToken);
        return (best.Transform, inliers, best.Rms, best.Support, secondary.Transform, secondary.Support, secondary.Rms, landscape);
    }

    private static PairRansacSample[] BuildPairRansacSamples(List<PairCorrespondence> pool, int iterations, Random rng)
    {
        var samples = new PairRansacSample[iterations];
        for (int it = 0; it < iterations; it++)
        {
            samples[it] = new PairRansacSample(pool[rng.Next(pool.Count)], true);
        }

        return samples;
    }

    private static PairRansacEvaluation[] EvaluatePairRansacSamples(
        PairRansacSample[] samples,
        Vector3[] modelPoints,
        Vector3[] modelNormals,
        Vector3[] scenePoints,
        Vector3[] sceneNormals,
        PPFEstimationCore.ManagedSpatialGrid sceneGrid,
        int[] evalModelIndices,
        double threshold2,
        CancellationToken cancellationToken)
    {
        var evaluations = new PairRansacEvaluation[samples.Length];
        var ranges = BuildWorkRanges(samples.Length);
        var parallelOptions = new ParallelOptions { CancellationToken = cancellationToken };

        Parallel.ForEach(ranges, parallelOptions, range =>
        {
            for (int it = range.Start; it < range.EndExclusive; it++)
            {
                if ((it & 15) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                var sample = samples[it];
                if (!sample.IsValid)
                {
                    continue;
                }

                var pc = sample.Correspondence;
                if (!TryEstimateTransformFromPair(
                        modelPoints[pc.ModelRefIndex],
                        modelNormals[pc.ModelRefIndex],
                        modelPoints[pc.ModelNeighborIndex],
                        scenePoints[pc.SceneRefIndex],
                        sceneNormals[pc.SceneRefIndex],
                        scenePoints[pc.SceneNeighborIndex],
                        out var transform))
                {
                    continue;
                }

                var (count, sum2) = ScoreTransform(modelPoints, scenePoints, sceneGrid, evalModelIndices, transform, threshold2);

                // 共面点对（n·d ≈ 0）存在 180° 法线反号二义性，补充评估反向法线候选取更优解
                if (PPFEstimationCore.TryNormalize(modelNormals[pc.ModelRefIndex], out var nmUnit) &&
                    PPFEstimationCore.TryNormalize(sceneNormals[pc.SceneRefIndex], out var nsUnit) &&
                    PPFEstimationCore.TryNormalize(modelPoints[pc.ModelNeighborIndex] - modelPoints[pc.ModelRefIndex], out var dmUnit) &&
                    PPFEstimationCore.TryNormalize(scenePoints[pc.SceneNeighborIndex] - scenePoints[pc.SceneRefIndex], out var dsUnit) &&
                    (MathF.Abs(Vector3.Dot(nmUnit, dmUnit)) <= 1e-4f || MathF.Abs(Vector3.Dot(nsUnit, dsUnit)) <= 1e-4f) &&
                    TryEstimateTransformFromPair(
                        modelPoints[pc.ModelRefIndex],
                        modelNormals[pc.ModelRefIndex],
                        modelPoints[pc.ModelNeighborIndex],
                        scenePoints[pc.SceneRefIndex],
                        -sceneNormals[pc.SceneRefIndex],
                        scenePoints[pc.SceneNeighborIndex],
                        out var flippedTransform))
                {
                    var (flippedCount, flippedSum2) = ScoreTransform(modelPoints, scenePoints, sceneGrid, evalModelIndices, flippedTransform, threshold2);
                    if (flippedCount > count || (flippedCount == count && flippedCount > 0 && flippedSum2 < sum2))
                    {
                        transform = flippedTransform;
                        count = flippedCount;
                        sum2 = flippedSum2;
                    }
                }

                if (count == 0)
                {
                    continue;
                }

                evaluations[it] = new PairRansacEvaluation(true, transform, count, Math.Sqrt(sum2 / count));
            }
        });

        return evaluations;
    }

    private static RansacSample[] BuildRansacSamples(List<Correspondence> pool, int iterations, Random rng)
    {
        var samples = new RansacSample[iterations];
        for (int it = 0; it < iterations; it++)
        {
            samples[it] = TrySample3(pool, rng, out var c1, out var c2, out var c3)
                ? new RansacSample(c1, c2, c3, true)
                : default;
        }

        return samples;
    }

    private static RansacEvaluation[] EvaluateRansacSamples(
        RansacSample[] samples,
        Vector3[] modelPoints,
        Vector3[] scenePoints,
        PPFEstimationCore.ManagedSpatialGrid sceneGrid,
        int[] evalModelIndices,
        double threshold2,
        CancellationToken cancellationToken)
    {
        var evaluations = new RansacEvaluation[samples.Length];
        var ranges = BuildWorkRanges(samples.Length);
        var parallelOptions = new ParallelOptions { CancellationToken = cancellationToken };

        Parallel.ForEach(ranges, parallelOptions, range =>
        {
            Span<Vector3> sampleModel = stackalloc Vector3[3];
            Span<Vector3> sampleScene = stackalloc Vector3[3];

            for (int it = range.Start; it < range.EndExclusive; it++)
            {
                if ((it & 15) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                var sample = samples[it];
                if (!sample.IsValid ||
                    !IsNonDegenerateTriangle(modelPoints, sample.First.ModelIndex, sample.Second.ModelIndex, sample.Third.ModelIndex) ||
                    !IsNonDegenerateTriangle(scenePoints, sample.First.SceneIndex, sample.Second.SceneIndex, sample.Third.SceneIndex))
                {
                    continue;
                }

                sampleModel[0] = modelPoints[sample.First.ModelIndex];
                sampleModel[1] = modelPoints[sample.Second.ModelIndex];
                sampleModel[2] = modelPoints[sample.Third.ModelIndex];
                sampleScene[0] = scenePoints[sample.First.SceneIndex];
                sampleScene[1] = scenePoints[sample.Second.SceneIndex];
                sampleScene[2] = scenePoints[sample.Third.SceneIndex];

                if (!TryEstimateRigidTransform(sampleModel, sampleScene, out var transform))
                {
                    continue;
                }

                var (count, sum2) = ScoreTransform(modelPoints, scenePoints, sceneGrid, evalModelIndices, transform, threshold2);
                if (count == 0)
                {
                    continue;
                }

                var rms = Math.Sqrt(sum2 / count);
                evaluations[it] = new RansacEvaluation(true, new Hypothesis(transform, count, rms, 1, count));
            }
        });

        return evaluations;
    }

    private static WorkRange[] BuildWorkRanges(int count)
    {
        if (count <= 0)
        {
            return Array.Empty<WorkRange>();
        }

        var desiredPartitions = Math.Min(count, Math.Max(1, Environment.ProcessorCount * 4));
        var partitionSize = Math.Max(1, (count + desiredPartitions - 1) / desiredPartitions);
        var ranges = new List<WorkRange>(capacity: desiredPartitions);
        for (int start = 0; start < count; start += partitionSize)
        {
            ranges.Add(new WorkRange(start, Math.Min(count, start + partitionSize)));
        }

        return ranges.ToArray();
    }

    private static void UpsertHypothesis(List<Hypothesis> hypotheses, Hypothesis candidate, double translationTolerance, double rotationToleranceDeg)
    {
        for (int i = 0; i < hypotheses.Count; i++)
        {
            if (!AreTransformsSimilar(hypotheses[i].Transform, candidate.Transform, translationTolerance, rotationToleranceDeg))
            {
                continue;
            }

            var existing = hypotheses[i];
            var representative = CompareHypothesisRepresentative(candidate, existing) < 0 ? candidate : existing;
            hypotheses[i] = representative with
            {
                VoteCount = existing.VoteCount + candidate.VoteCount,
                SupportSum = existing.SupportSum + candidate.SupportSum
            };

            hypotheses.Sort(CompareHypotheses);
            return;
        }

        hypotheses.Add(candidate);
        hypotheses.Sort(CompareHypotheses);
        if (hypotheses.Count > 6)
        {
            hypotheses.RemoveAt(hypotheses.Count - 1);
        }
    }

    private static int CompareHypotheses(Hypothesis x, Hypothesis y)
    {
        var supportCompare = y.Support.CompareTo(x.Support);
        if (supportCompare != 0)
        {
            return supportCompare;
        }

        var voteCompare = y.VoteCount.CompareTo(x.VoteCount);
        return voteCompare != 0 ? voteCompare : x.Rms.CompareTo(y.Rms);
    }

    private static int CompareHypothesisRepresentative(Hypothesis x, Hypothesis y)
    {
        var supportCompare = y.Support.CompareTo(x.Support);
        if (supportCompare != 0)
        {
            return supportCompare;
        }

        return x.Rms.CompareTo(y.Rms);
    }

    private static int ComparePoseCandidates(PoseCandidate x, PoseCandidate y)
    {
        var supportCompare = y.Inliers.Length.CompareTo(x.Inliers.Length);
        if (supportCompare != 0)
        {
            return supportCompare;
        }

        var rmsCompare = x.Rms.CompareTo(y.Rms);
        if (rmsCompare != 0)
        {
            return rmsCompare;
        }

        return y.NormalConsistency.CompareTo(x.NormalConsistency);
    }

    private static HypothesisLandscape AnalyzeHypothesisLandscape(IReadOnlyList<Hypothesis> hypotheses, Hypothesis best, float inlierThreshold)
    {
        if (hypotheses.Count == 0 || best.Support <= 0)
        {
            return new HypothesisLandscape(0.0, 0.0, 0.0, 0, 0.0);
        }

        var totalVotes = Math.Max(1, hypotheses.Sum(h => h.VoteCount));
        var bestVotes = Math.Max(1, best.VoteCount);
        var bestSupport = Math.Max(1, best.Support);
        var poseTranslationScale = Math.Max(inlierThreshold * 6.0, 1e-6);
        const double poseRotationScaleDeg = 15.0;

        double maxSupportRatio = 0.0;
        double maxVoteRatio = 0.0;
        double maxPoseSpread = 0.0;
        var competitiveClusters = 0;

        for (int i = 1; i < hypotheses.Count; i++)
        {
            var alt = hypotheses[i];
            var supportRatio = Math.Clamp(alt.Support / (double)bestSupport, 0.0, 1.0);
            var voteRatio = Math.Clamp(alt.VoteCount / (double)bestVotes, 0.0, 1.0);
            if (supportRatio < 0.70 && voteRatio < 0.45)
            {
                continue;
            }

            competitiveClusters++;
            maxSupportRatio = Math.Max(maxSupportRatio, supportRatio);
            maxVoteRatio = Math.Max(maxVoteRatio, voteRatio);

            var translationSpread = TranslationDistance(best.Transform, alt.Transform) / poseTranslationScale;
            var rotationSpread = RotationDifferenceDegrees(best.Transform, alt.Transform) / poseRotationScaleDeg;
            maxPoseSpread = Math.Max(maxPoseSpread, Math.Clamp(Math.Max(translationSpread, rotationSpread), 0.0, 1.0));
        }

        return new HypothesisLandscape(
            DominantVoteRatio: Math.Clamp(bestVotes / (double)totalVotes, 0.0, 1.0),
            CompetitiveSupportRatio: maxSupportRatio,
            CompetitiveVoteRatio: maxVoteRatio,
            CompetitiveClusterCount: competitiveClusters,
            PoseSpreadScore: maxPoseSpread);
    }

    private static double ComputeDominantEvidenceScore(
        int bestSupport,
        int secondarySupport,
        double bestNormalConsistency,
        HypothesisLandscape landscape)
    {
        if (bestSupport <= 0)
        {
            return 0;
        }

        var directSupportMargin = secondarySupport <= 0
            ? 1.0
            : Math.Clamp(1.0 - (secondarySupport / (double)bestSupport), 0.0, 1.0);
        var voteDominance = Math.Clamp((landscape.DominantVoteRatio - 0.45) / 0.30, 0.0, 1.0);
        var voteSeparation = 1.0 - Math.Clamp(landscape.CompetitiveVoteRatio, 0.0, 1.0);
        var supportSeparation = 1.0 - Math.Clamp(landscape.CompetitiveSupportRatio, 0.0, 1.0);
        var clusterIsolation = 1.0 - Math.Clamp(landscape.CompetitiveClusterCount / 2.0, 0.0, 1.0);
        var poseConcentration = 1.0 - Math.Clamp(landscape.PoseSpreadScore, 0.0, 1.0);
        var normalConfidence = Math.Clamp(
            (bestNormalConsistency - MinimumRecommendedNormalConsistency) / 0.18,
            0.0,
            1.0);

        return Math.Clamp(
            (voteDominance * 0.28) +
            (voteSeparation * 0.20) +
            (supportSeparation * 0.16) +
            (directSupportMargin * 0.14) +
            (clusterIsolation * 0.10) +
            (poseConcentration * 0.06) +
            (normalConfidence * 0.06),
            0.0,
            1.0);
    }

    internal static double ComputeIsotropicSymmetryPrior(SymmetryDescriptor symmetry, double dominantEvidenceScore)
    {
        return Math.Clamp(symmetry.SphericalScore * (1.0 - (dominantEvidenceScore * 0.90)), 0.0, 1.0);
    }

    internal static bool ShouldForceSphericalAmbiguity(
        int bestSupport,
        int secondarySupport,
        double bestNormalConsistency,
        SymmetryDescriptor symmetry,
        HypothesisLandscape landscape)
    {
        if (symmetry.SphericalScore < 0.985)
        {
            return false;
        }

        var dominantEvidence = ComputeDominantEvidenceScore(bestSupport, secondarySupport, bestNormalConsistency, landscape);
        var hasClearDominantMode =
            landscape.DominantVoteRatio >= 0.50 &&
            landscape.CompetitiveVoteRatio <= 0.50 &&
            landscape.CompetitiveSupportRatio <= 0.88 &&
            landscape.CompetitiveClusterCount <= 2;
        var highConfidenceDominantMode =
            bestNormalConsistency >= 0.90 &&
            landscape.DominantVoteRatio >= 0.48 &&
            landscape.CompetitiveVoteRatio <= 0.58 &&
            landscape.CompetitiveSupportRatio <= 0.90 &&
            landscape.PoseSpreadScore <= 0.40;
        if (dominantEvidence >= 0.50 || hasClearDominantMode || highConfidenceDominantMode)
        {
            return false;
        }

        return (landscape.CompetitiveClusterCount >= 1 && landscape.CompetitiveVoteRatio >= 0.45) ||
               (landscape.CompetitiveClusterCount >= 1 && landscape.CompetitiveSupportRatio >= 0.80 && landscape.PoseSpreadScore >= 0.25) ||
               landscape.CompetitiveClusterCount >= 2;
    }

    internal static double ComputeAmbiguityScore(
        int bestSupport,
        double bestRms,
        double bestNormalConsistency,
        int secondarySupport,
        double secondaryRms,
        double secondaryNormalConsistency,
        SymmetryDescriptor symmetry,
        HypothesisLandscape landscape)
    {
        if (bestSupport <= 0)
        {
            return 0;
        }

        var supportCompetition = secondarySupport <= 0
            ? 0.0
            : Math.Clamp(secondarySupport / (double)bestSupport, 0.0, 1.0);
        supportCompetition = Math.Max(supportCompetition, landscape.CompetitiveSupportRatio);
        var rmsCompetition = (!double.IsFinite(bestRms) || !double.IsFinite(secondaryRms) || secondarySupport <= 0)
            ? 0.0
            : Math.Clamp(1.0 - ((secondaryRms - bestRms) / Math.Max(bestRms, 1e-6)), 0.0, 1.0);
        var normalCompetition = secondarySupport <= 0
            ? 0.0
            : Math.Clamp(1.0 - Math.Max(0.0, bestNormalConsistency - secondaryNormalConsistency), 0.0, 1.0);
        var clusterCompetition = Math.Clamp(landscape.CompetitiveClusterCount / 3.0, 0.0, 1.0);
        var dominantEvidence = ComputeDominantEvidenceScore(bestSupport, secondarySupport, bestNormalConsistency, landscape);
        var hasStrongGeometricSymmetry = symmetry.SphericalScore >= 0.82 || symmetry.AxialScore >= 0.86;
        var symmetryPrior = hasStrongGeometricSymmetry
            ? Math.Max(
                ComputeIsotropicSymmetryPrior(symmetry, dominantEvidence),
                symmetry.AxialScore * 0.95)
            : 0.0;
        var competitionStrength = Math.Max(landscape.CompetitiveSupportRatio, landscape.CompetitiveVoteRatio);
        var geometricAmbiguityBias = hasStrongGeometricSymmetry
            ? Math.Max(symmetry.SphericalScore, symmetry.AxialScore) *
              competitionStrength *
              (1.0 - dominantEvidence) *
              0.10
            : 0.0;
        var cylindricalAmbiguityBias =
            symmetry.SphericalScore >= 0.35 && symmetry.AxialScore >= 0.50
                ? ((symmetry.SphericalScore * 0.35) + (symmetry.AxialScore * 0.25))
                : 0.0;

        return Math.Clamp(
            (supportCompetition * 0.28) +
            (rmsCompetition * 0.16) +
            (normalCompetition * 0.10) +
            (landscape.CompetitiveVoteRatio * 0.14) +
            (clusterCompetition * 0.10) +
            (landscape.PoseSpreadScore * 0.07) +
            (symmetryPrior * 0.15) -
            (dominantEvidence * 0.22) +
            geometricAmbiguityBias +
            cylindricalAmbiguityBias,
            0.0,
            1.0);
    }

    internal static double ComputeStabilityScore(
        int bestSupport,
        double bestRms,
        double bestNormalConsistency,
        int secondarySupport,
        double secondaryRms,
        double secondaryNormalConsistency,
        SymmetryDescriptor symmetry,
        HypothesisLandscape landscape)
    {
        if (bestSupport <= 0)
        {
            return 0;
        }

        var ambiguityScore = ComputeAmbiguityScore(
            bestSupport,
            bestRms,
            bestNormalConsistency,
            secondarySupport,
            secondaryRms,
            secondaryNormalConsistency,
            symmetry,
            landscape);
        var supportMargin = secondarySupport <= 0
            ? 1.0
            : Math.Clamp(1.0 - (secondarySupport / (double)bestSupport), 0.0, 1.0);
        supportMargin = Math.Min(supportMargin, 1.0 - landscape.CompetitiveSupportRatio);
        var clusterPenalty = Math.Clamp(landscape.CompetitiveClusterCount / 3.0, 0.0, 1.0);
        var dominantEvidence = ComputeDominantEvidenceScore(bestSupport, secondarySupport, bestNormalConsistency, landscape);
        var symmetryPenalty = Math.Max(
            ComputeIsotropicSymmetryPrior(symmetry, dominantEvidence),
            symmetry.AxialScore * 0.60);

        return Math.Clamp(
            ((1.0 - ambiguityScore) * 0.42) +
            (Math.Clamp(bestNormalConsistency, 0.0, 1.0) * 0.20) +
            (Math.Clamp(landscape.DominantVoteRatio, 0.0, 1.0) * 0.18) +
            (supportMargin * 0.15) -
            (symmetryPenalty * 0.08) -
            (clusterPenalty * 0.05) +
            (dominantEvidence * 0.12),
            0.0,
            1.0);
    }

    internal static bool IsAmbiguousPose(
        int bestSupport,
        int secondarySupport,
        Matrix4x4 bestTransform,
        Matrix4x4 secondaryTransform,
        float inlierThreshold,
        double ambiguityScore,
        SymmetryDescriptor symmetry,
        double bestRms,
        double secondaryRms,
        double bestNormalConsistency,
        double secondaryNormalConsistency,
        HypothesisLandscape landscape)
    {
        var dominantEvidence = ComputeDominantEvidenceScore(bestSupport, secondarySupport, bestNormalConsistency, landscape);

        if (bestSupport <= 0 || secondarySupport <= 0)
        {
            return ShouldForceSphericalAmbiguity(bestSupport, secondarySupport, bestNormalConsistency, symmetry, landscape) ||
                   (symmetry.AxialScore >= 0.90 &&
                    landscape.CompetitiveClusterCount >= 1 &&
                    landscape.CompetitiveVoteRatio >= 0.60 &&
                    landscape.PoseSpreadScore >= 0.45) ||
                   (symmetry.SphericalScore < 0.30 &&
                    symmetry.AxialScore >= 0.75 &&
                    ambiguityScore >= 0.80 &&
                    landscape.CompetitiveClusterCount >= 1 &&
                    landscape.CompetitiveSupportRatio >= 0.55 &&
                    landscape.PoseSpreadScore >= 0.25);
        }

        var translationDelta = TranslationDistance(bestTransform, secondaryTransform);
        var rotationDeltaDeg = RotationDifferenceDegrees(bestTransform, secondaryTransform);
        var translationTolerance = Math.Max(inlierThreshold * 6.0, 1e-6);
        var supportRatio = secondarySupport / (double)bestSupport;
        var hasStrongGeometricSymmetry = symmetry.SphericalScore >= 0.82 || symmetry.AxialScore >= 0.86;
        var rmsComparable = double.IsFinite(bestRms) &&
                            double.IsFinite(secondaryRms) &&
                            secondaryRms <= (bestRms + Math.Max(inlierThreshold * 1.5f, bestRms * 0.25));
        var normalComparable = secondaryNormalConsistency >= Math.Max(0.55, bestNormalConsistency - 0.12);
        var distinctPose = translationDelta >= translationTolerance || rotationDeltaDeg >= 8.0;
        var symmetrySensitiveSupportThreshold = symmetry.AxialScore >= 0.75 ? 0.90 : 0.93;
        var symmetryPoseAmbiguity =
            hasStrongGeometricSymmetry &&
            ambiguityScore >= 0.86 &&
            supportRatio >= symmetrySensitiveSupportThreshold &&
            rmsComparable &&
            normalComparable &&
            distinctPose;
        var asymmetricCompetitiveLandscape =
            (landscape.CompetitiveClusterCount >= 2 &&
             landscape.CompetitiveSupportRatio >= 0.88 &&
             landscape.CompetitiveVoteRatio >= 0.52) ||
            (landscape.DominantVoteRatio <= 0.38 &&
             landscape.CompetitiveSupportRatio >= 0.94 &&
             landscape.PoseSpreadScore >= 0.70);
        var asymmetricCompetitionAmbiguity =
            !hasStrongGeometricSymmetry &&
            ambiguityScore >= 0.75 &&
            supportRatio >= 0.94 &&
            rmsComparable &&
            normalComparable &&
            distinctPose &&
            dominantEvidence < 0.40 &&
            asymmetricCompetitiveLandscape;
        var genericCompetitiveAmbiguity =
            ambiguityScore >= 0.82 &&
            supportRatio >= 0.70 &&
            rmsComparable &&
            normalComparable &&
            distinctPose &&
            landscape.CompetitiveClusterCount >= 1 &&
            landscape.CompetitiveSupportRatio >= 0.70 &&
            landscape.PoseSpreadScore >= 0.20;
        var cylindricalCompetitionAmbiguity =
            symmetry.SphericalScore >= 0.35 &&
            symmetry.AxialScore >= 0.50 &&
            ambiguityScore >= 0.60 &&
            normalComparable &&
            ((supportRatio >= 0.70 && distinctPose) ||
             (landscape.CompetitiveClusterCount >= 1 && landscape.CompetitiveSupportRatio >= 0.65));
        var asymmetricPlacementCompetitionAmbiguity =
            symmetry.SphericalScore < 0.30 &&
            symmetry.AxialScore >= 0.75 &&
            ambiguityScore >= 0.80 &&
            normalComparable;
        var symmetryDominatedAmbiguity =
            symmetry.SphericalScore >= 0.97 &&
            dominantEvidence < 0.45 &&
            landscape.CompetitiveClusterCount >= 2 &&
            landscape.CompetitiveVoteRatio >= 0.50 &&
            landscape.PoseSpreadScore >= 0.30;
        var axialCompetitionAmbiguity =
            hasStrongGeometricSymmetry &&
            symmetry.AxialScore >= 0.85 &&
            dominantEvidence < 0.48 &&
            landscape.CompetitiveClusterCount >= 1 &&
            landscape.CompetitiveSupportRatio >= 0.74 &&
            landscape.CompetitiveVoteRatio >= 0.32 &&
            landscape.PoseSpreadScore >= 0.28;
        var axialSingleClusterAmbiguity =
            hasStrongGeometricSymmetry &&
            symmetry.AxialScore >= 0.94 &&
            ambiguityScore >= 0.80 &&
            dominantEvidence < 0.65 &&
            landscape.CompetitiveClusterCount >= 1 &&
            landscape.CompetitiveSupportRatio >= 0.60 &&
            landscape.CompetitiveVoteRatio >= 0.20 &&
            landscape.PoseSpreadScore >= 0.20;

        return symmetryPoseAmbiguity || asymmetricCompetitionAmbiguity || genericCompetitiveAmbiguity || cylindricalCompetitionAmbiguity || asymmetricPlacementCompetitionAmbiguity || symmetryDominatedAmbiguity || axialCompetitionAmbiguity || axialSingleClusterAmbiguity;
    }

    private static SymmetryDescriptor ComputeSymmetryDescriptor(Vector3[] points, CancellationToken cancellationToken)
    {
        if (points.Length < 3)
        {
            return new SymmetryDescriptor(0.0, 0.0, 0.0);
        }

        double cx = 0, cy = 0, cz = 0;
        var min = new Vector3(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity);
        var max = new Vector3(float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity);
        var validCount = 0;

        for (int i = 0; i < points.Length; i++)
        {
            if ((i & 1023) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            var p = points[i];
            if (!PPFEstimationCore.IsFinite(p))
            {
                continue;
            }

            cx += p.X;
            cy += p.Y;
            cz += p.Z;
            if (p.X < min.X) min.X = p.X;
            if (p.Y < min.Y) min.Y = p.Y;
            if (p.Z < min.Z) min.Z = p.Z;
            if (p.X > max.X) max.X = p.X;
            if (p.Y > max.Y) max.Y = p.Y;
            if (p.Z > max.Z) max.Z = p.Z;
            validCount++;
        }

        if (validCount < 3)
        {
            return new SymmetryDescriptor(0.0, 0.0, 0.0);
        }

        var extentScore = ComputeExtentSymmetryScore(max - min);
        var inv = 1.0 / validCount;
        cx *= inv;
        cy *= inv;
        cz *= inv;

        double c00 = 0, c01 = 0, c02 = 0;
        double c11 = 0, c12 = 0, c22 = 0;
        for (int i = 0; i < points.Length; i++)
        {
            var p = points[i];
            if (!PPFEstimationCore.IsFinite(p))
            {
                continue;
            }

            var x = p.X - cx;
            var y = p.Y - cy;
            var z = p.Z - cz;
            c00 += x * x;
            c01 += x * y;
            c02 += x * z;
            c11 += y * y;
            c12 += y * z;
            c22 += z * z;
        }

        if (!TryComputeEigenvaluesDescending3x3(
                c00 * inv, c01 * inv, c02 * inv,
                c11 * inv, c12 * inv, c22 * inv,
                out var e0, out var e1, out var e2))
        {
            return new SymmetryDescriptor(0.0, 0.0, extentScore);
        }

        var lambda0 = Math.Max(e0, 1e-12);
        var lambda1 = Math.Max(e1, 1e-12);
        var lambda2 = Math.Max(e2, 1e-12);

        var spherical = Math.Clamp(lambda2 / lambda0, 0.0, 1.0);
        var radialPair = Math.Clamp(lambda2 / lambda1, 0.0, 1.0);
        var axisAnisotropy = 1.0 - Math.Clamp(lambda1 / lambda0, 0.0, 1.0);
        var axial = Math.Clamp(radialPair * axisAnisotropy, 0.0, 1.0);
        return new SymmetryDescriptor(spherical, axial, extentScore);
    }

    private static double ComputeExtentSymmetryScore(Vector3 extent)
    {
        Span<float> values = stackalloc float[3];
        var count = 0;
        var ax = MathF.Abs(extent.X);
        var ay = MathF.Abs(extent.Y);
        var az = MathF.Abs(extent.Z);
        if (float.IsFinite(ax) && ax > 1e-6f) values[count++] = ax;
        if (float.IsFinite(ay) && ay > 1e-6f) values[count++] = ay;
        if (float.IsFinite(az) && az > 1e-6f) values[count++] = az;

        if (count < 2)
        {
            return 0.0;
        }

        var minVal = values[0];
        var maxVal = values[0];
        for (int i = 1; i < count; i++)
        {
            if (values[i] < minVal) minVal = values[i];
            if (values[i] > maxVal) maxVal = values[i];
        }

        return maxVal <= 1e-6f ? 0.0 : Math.Clamp((double)minVal / maxVal, 0.0, 1.0);
    }

    private static bool TryComputeEigenvaluesDescending3x3(
        double a00, double a01, double a02,
        double a11, double a12, double a22,
        out double lambda0, out double lambda1, out double lambda2)
    {
        lambda0 = lambda1 = lambda2 = 0.0;
        if (!double.IsFinite(a00) || !double.IsFinite(a01) || !double.IsFinite(a02) ||
            !double.IsFinite(a11) || !double.IsFinite(a12) || !double.IsFinite(a22))
        {
            return false;
        }

        double[,] a =
        {
            { a00, a01, a02 },
            { a01, a11, a12 },
            { a02, a12, a22 }
        };

        for (int iter = 0; iter < 50; iter++)
        {
            int p = 0, q = 1;
            double maxOff = Math.Abs(a[0, 1]);
            if (Math.Abs(a[0, 2]) > maxOff)
            {
                maxOff = Math.Abs(a[0, 2]);
                p = 0;
                q = 2;
            }

            if (Math.Abs(a[1, 2]) > maxOff)
            {
                maxOff = Math.Abs(a[1, 2]);
                p = 1;
                q = 2;
            }

            if (maxOff <= 1e-15)
            {
                break;
            }

            double app = a[p, p];
            double aqq = a[q, q];
            double apq = a[p, q];
            double phi = 0.5 * Math.Atan2(2.0 * apq, aqq - app);
            double c = Math.Cos(phi);
            double s = Math.Sin(phi);

            for (int i = 0; i < 3; i++)
            {
                if (i == p || i == q)
                {
                    continue;
                }

                double aip = a[i, p];
                double aiq = a[i, q];
                a[i, p] = a[p, i] = (c * aip) - (s * aiq);
                a[i, q] = a[q, i] = (s * aip) + (c * aiq);
            }

            a[p, p] = (c * c * app) - (2.0 * s * c * apq) + (s * s * aqq);
            a[q, q] = (s * s * app) + (2.0 * s * c * apq) + (c * c * aqq);
            a[p, q] = a[q, p] = 0.0;
        }

        lambda0 = a[0, 0];
        lambda1 = a[1, 1];
        lambda2 = a[2, 2];
        if (lambda0 < lambda1) (lambda0, lambda1) = (lambda1, lambda0);
        if (lambda1 < lambda2) (lambda1, lambda2) = (lambda2, lambda1);
        if (lambda0 < lambda1) (lambda0, lambda1) = (lambda1, lambda0);
        return double.IsFinite(lambda0) && double.IsFinite(lambda1) && double.IsFinite(lambda2);
    }

    private static double TranslationDistance(Matrix4x4 a, Matrix4x4 b)
    {
        var dx = (double)a.M41 - b.M41;
        var dy = (double)a.M42 - b.M42;
        var dz = (double)a.M43 - b.M43;
        return Math.Sqrt((dx * dx) + (dy * dy) + (dz * dz));
    }

    private static double RotationDifferenceDegrees(Matrix4x4 a, Matrix4x4 b)
    {
        if (!Matrix4x4.Decompose(a, out _, out var rotA, out _) ||
            !Matrix4x4.Decompose(b, out _, out var rotB, out _))
        {
            return 180.0;
        }

        rotA = Quaternion.Normalize(rotA);
        rotB = Quaternion.Normalize(rotB);
        var delta = Quaternion.Normalize(rotB * Quaternion.Conjugate(rotA));
        var clampedW = Math.Clamp(Math.Abs(delta.W), -1.0f, 1.0f);
        return 2.0 * Math.Acos(clampedW) * 180.0 / Math.PI;
    }

    private static bool AreTransformsSimilar(Matrix4x4 a, Matrix4x4 b, double translationTolerance, double rotationToleranceDeg) =>
        TranslationDistance(a, b) <= translationTolerance &&
        RotationDifferenceDegrees(a, b) <= rotationToleranceDeg;

    private static (Matrix4x4 Transform, Correspondence[] Inliers, double Rms, double NormalConsistency) RefineHypothesis(
        Vector3[] modelPoints,
        Vector3[] modelNormals,
        Vector3[] scenePoints,
        Vector3[] sceneNormals,
        PPFEstimationCore.ManagedSpatialGrid coarseGrid,
        PPFEstimationCore.ManagedSpatialGrid fineGrid,
        int[] refineIndices,
        Matrix4x4 initialTransform,
        float coarseThreshold,
        float fineThreshold,
        int minInliers,
        CancellationToken cancellationToken)
    {
        var (coarseTransform, coarseInliers, coarseRms) = RefineTransform(
            modelPoints,
            scenePoints,
            coarseGrid,
            refineIndices,
            initialTransform,
            threshold2: (double)coarseThreshold * coarseThreshold,
            iterations: 6,
            minInliers: minInliers,
            cancellationToken: cancellationToken);

        var (refinedTransform, refinedInliers, refinedRms) = RefineTransform(
            modelPoints,
            scenePoints,
            fineGrid,
            refineIndices,
            coarseTransform,
            threshold2: (double)fineThreshold * fineThreshold,
            iterations: 4,
            minInliers: minInliers,
            cancellationToken: cancellationToken);

        if (refinedInliers.Length >= minInliers)
        {
            return (refinedTransform, refinedInliers, refinedRms, ComputeNormalConsistency(modelNormals, sceneNormals, refinedInliers, refinedTransform));
        }

        if (coarseInliers.Length >= minInliers)
        {
            return (coarseTransform, coarseInliers, coarseRms, ComputeNormalConsistency(modelNormals, sceneNormals, coarseInliers, coarseTransform));
        }

        return (Matrix4x4.Identity, Array.Empty<Correspondence>(), double.IsFinite(refinedRms) ? refinedRms : coarseRms, 0.0);
    }

    private static (Matrix4x4 Transform, Correspondence[] Inliers, double Rms) RefineTransform(
        Vector3[] modelPoints,
        Vector3[] scenePoints,
        PPFEstimationCore.ManagedSpatialGrid sceneGrid,
        int[] modelIndices,
        Matrix4x4 initial,
        double threshold2,
        int iterations,
        int minInliers,
        CancellationToken cancellationToken)
    {
        var t = initial;
        Correspondence[] inliers = Array.Empty<Correspondence>();
        double rms = double.PositiveInfinity;

        for (int it = 0; it < iterations; it++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var inliers0 = CollectInliers(modelPoints, scenePoints, sceneGrid, modelIndices, t, threshold2, cancellationToken);
            if (inliers0.Length < minInliers)
            {
                break;
            }

            if (inliers.Length == 0)
            {
                var rms0 = ComputeRms(modelPoints, scenePoints, inliers0, t);
                if (double.IsFinite(rms0))
                {
                    inliers = inliers0;
                    rms = rms0;
                }
            }

            if (!TryEstimateRigidTransformFromCorrespondences(modelPoints, scenePoints, inliers0, out var tNew))
            {
                break;
            }

            var inliers1 = CollectInliers(modelPoints, scenePoints, sceneGrid, modelIndices, tNew, threshold2, cancellationToken);
            if (inliers1.Length < minInliers)
            {
                break;
            }

            var rms1 = ComputeRms(modelPoints, scenePoints, inliers1, tNew);
            if (!double.IsFinite(rms1))
            {
                break;
            }

            t = tNew;
            inliers = inliers1;
            rms = rms1;
        }

        return (t, inliers, rms);
    }

    private static bool TryEstimateRigidTransformFromCorrespondences(
        Vector3[] modelPoints,
        Vector3[] scenePoints,
        ReadOnlySpan<Correspondence> correspondences,
        out Matrix4x4 transformModelToScene)
    {
        transformModelToScene = Matrix4x4.Identity;
        if (correspondences.Length < 3)
        {
            return false;
        }

        double mx = 0, my = 0, mz = 0;
        double sx = 0, sy = 0, sz = 0;
        int valid = 0;
        for (int i = 0; i < correspondences.Length; i++)
        {
            var c = correspondences[i];
            var mp = modelPoints[c.ModelIndex];
            var sp = scenePoints[c.SceneIndex];
            if (!PPFEstimationCore.IsFinite(mp) || !PPFEstimationCore.IsFinite(sp))
            {
                continue;
            }

            mx += mp.X; my += mp.Y; mz += mp.Z;
            sx += sp.X; sy += sp.Y; sz += sp.Z;
            valid++;
        }

        if (valid < 3)
        {
            return false;
        }

        var inv = 1.0 / valid;
        mx *= inv; my *= inv; mz *= inv;
        sx *= inv; sy *= inv; sz *= inv;

        double sxx = 0, sxy = 0, sxz = 0;
        double syx = 0, syy = 0, syz = 0;
        double szx = 0, szy = 0, szz = 0;
        for (int i = 0; i < correspondences.Length; i++)
        {
            var c = correspondences[i];
            var mp = modelPoints[c.ModelIndex];
            var sp = scenePoints[c.SceneIndex];
            if (!PPFEstimationCore.IsFinite(mp) || !PPFEstimationCore.IsFinite(sp))
            {
                continue;
            }

            double px = mp.X - mx, py = mp.Y - my, pz = mp.Z - mz;
            double qx = sp.X - sx, qy = sp.Y - sy, qz = sp.Z - sz;

            sxx += px * qx; sxy += px * qy; sxz += px * qz;
            syx += py * qx; syy += py * qy; syz += py * qz;
            szx += pz * qx; szy += pz * qy; szz += pz * qz;
        }

        return TryEstimateRigidTransformFromCovariance(
            mx, my, mz,
            sx, sy, sz,
            sxx, sxy, sxz,
            syx, syy, syz,
            szx, szy, szz,
            out transformModelToScene);
    }

    private static double ComputeNormalConsistency(
        Vector3[] modelNormals,
        Vector3[] sceneNormals,
        Correspondence[] inliers,
        Matrix4x4 transform)
    {
        if (inliers.Length == 0)
        {
            return 0.0;
        }

        double sum = 0.0;
        var counted = 0;
        for (int i = 0; i < inliers.Length; i++)
        {
            var c = inliers[i];
            var modelNormal = Vector3.TransformNormal(modelNormals[c.ModelIndex], transform);
            var sceneNormal = sceneNormals[c.SceneIndex];

            if (!PPFEstimationCore.TryNormalize(modelNormal, out modelNormal) ||
                !PPFEstimationCore.TryNormalize(sceneNormal, out sceneNormal))
            {
                continue;
            }

            sum += Math.Abs(Vector3.Dot(modelNormal, sceneNormal));
            counted++;
        }

        return counted == 0 ? 0.0 : Math.Clamp(sum / counted, 0.0, 1.0);
    }

    private static double ComputeRms(Vector3[] modelPoints, Vector3[] scenePoints, Correspondence[] inliers, Matrix4x4 t)
    {
        if (inliers.Length == 0)
        {
            return double.PositiveInfinity;
        }

        double sum2 = 0.0;
        for (int i = 0; i < inliers.Length; i++)
        {
            var c = inliers[i];
            var tp = Vector3.Transform(modelPoints[c.ModelIndex], t);
            var sp = scenePoints[c.SceneIndex];
            var dx = (double)tp.X - sp.X;
            var dy = (double)tp.Y - sp.Y;
            var dz = (double)tp.Z - sp.Z;
            sum2 += (dx * dx) + (dy * dy) + (dz * dz);
        }

        return Math.Sqrt(sum2 / inliers.Length);
    }

    private static (int Count, double SumSquared) ScoreTransform(
        Vector3[] modelPoints,
        Vector3[] scenePoints,
        PPFEstimationCore.ManagedSpatialGrid sceneGrid,
        int[] evalModelIndices,
        Matrix4x4 transform,
        double threshold2)
    {
        var bestByScene = new Dictionary<int, CorrespondenceDistance>(capacity: evalModelIndices.Length);

        for (int i = 0; i < evalModelIndices.Length; i++)
        {
            var mi = evalModelIndices[i];
            var mp = modelPoints[mi];
            if (!PPFEstimationCore.IsFinite(mp))
            {
                continue;
            }

            var tp = Vector3.Transform(mp, transform);
            if (!TryFindNearest(scenePoints, sceneGrid, tp, threshold2, out var sj, out var d2))
            {
                continue;
            }

            if (!bestByScene.TryGetValue(sj, out var existing) || d2 < existing.DistanceSquared)
            {
                bestByScene[sj] = new CorrespondenceDistance(new Correspondence(mi, sj), d2);
            }
        }

        double sum2 = 0.0;
        foreach (var match in bestByScene.Values)
        {
            sum2 += match.DistanceSquared;
        }

        return (bestByScene.Count, sum2);
    }

    private static Correspondence[] CollectInliers(
        Vector3[] modelPoints,
        Vector3[] scenePoints,
        PPFEstimationCore.ManagedSpatialGrid sceneGrid,
        int[] modelIndices,
        Matrix4x4 transform,
        double threshold2,
        CancellationToken cancellationToken)
    {
        var list = new List<Correspondence>(capacity: modelIndices.Length);
        for (int i = 0; i < modelIndices.Length; i++)
        {
            if ((i & 511) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            var mi = modelIndices[i];
            var mp = modelPoints[mi];
            if (!PPFEstimationCore.IsFinite(mp))
            {
                continue;
            }

            var tp = Vector3.Transform(mp, transform);
            if (TryFindNearest(scenePoints, sceneGrid, tp, threshold2, out var sj, out _))
            {
                list.Add(new Correspondence(mi, sj));
            }
        }

        return list.ToArray();
    }

    private static int[] BuildEvaluationIndices(int count, int targetCount)
    {
        if (count <= 0)
        {
            return Array.Empty<int>();
        }

        var stride = Math.Max(1, count / Math.Max(1, targetCount));
        var indices = new List<int>(capacity: Math.Min(count, targetCount + 16));
        for (int i = 0; i < count; i += stride)
        {
            indices.Add(i);
        }

        return indices.ToArray();
    }

    private static bool TrySample3(List<Correspondence> pool, Random rng, out Correspondence c1, out Correspondence c2, out Correspondence c3)
    {
        if (pool.Count < 3)
        {
            c1 = c2 = c3 = default;
            return false;
        }

        for (int attempt = 0; attempt < 16; attempt++)
        {
            var i1 = rng.Next(pool.Count);
            var i2 = rng.Next(pool.Count);
            var i3 = rng.Next(pool.Count);
            if (i1 == i2 || i1 == i3 || i2 == i3)
            {
                continue;
            }

            c1 = pool[i1];
            c2 = pool[i2];
            c3 = pool[i3];

            if (c1.ModelIndex == c2.ModelIndex || c1.ModelIndex == c3.ModelIndex || c2.ModelIndex == c3.ModelIndex)
            {
                continue;
            }

            if (c1.SceneIndex == c2.SceneIndex || c1.SceneIndex == c3.SceneIndex || c2.SceneIndex == c3.SceneIndex)
            {
                continue;
            }

            return true;
        }

        c1 = c2 = c3 = default;
        return false;
    }

    private static bool IsNonDegenerateTriangle(Vector3[] points, int a, int b, int c)
    {
        var p0 = points[a];
        var p1 = points[b];
        var p2 = points[c];
        if (!PPFEstimationCore.IsFinite(p0) || !PPFEstimationCore.IsFinite(p1) || !PPFEstimationCore.IsFinite(p2))
        {
            return false;
        }

        var v1 = p1 - p0;
        var v2 = p2 - p0;
        var len1Sq = (double)v1.LengthSquared();
        var len2Sq = (double)v2.LengthSquared();
        var areaScale = len1Sq * len2Sq;
        if (areaScale <= 1e-24 || !double.IsFinite(areaScale))
        {
            return false;
        }

        var cross = Vector3.Cross(v1, v2);
        var minCrossSq = Math.Min(1e-10, Math.Max(1e-24, areaScale * 1e-4));
        return (double)cross.LengthSquared() > minCrossSq;
    }

    private static bool TryFindNearest(
        ReadOnlySpan<Vector3> scenePoints,
        PPFEstimationCore.ManagedSpatialGrid grid,
        Vector3 query,
        double threshold2,
        out int nearestIndex,
        out double nearestDist2)
    {
        nearestIndex = -1;
        nearestDist2 = threshold2;

        if (!PPFEstimationCore.TryToCellCoord(query.X, grid.InvCellSize, out var cx) ||
            !PPFEstimationCore.TryToCellCoord(query.Y, grid.InvCellSize, out var cy) ||
            !PPFEstimationCore.TryToCellCoord(query.Z, grid.InvCellSize, out var cz))
        {
            return false;
        }

        for (int dz = -1; dz <= 1; dz++)
        {
            for (int dy = -1; dy <= 1; dy++)
            {
                for (int dx = -1; dx <= 1; dx++)
                {
                    var key = new PPFEstimationCore.CellKey(cx + dx, cy + dy, cz + dz);
                    if (!grid.Cells.TryGetValue(key, out var candidates))
                    {
                        continue;
                    }

                    for (int c = 0; c < candidates.Count; c++)
                    {
                        var j = candidates[c];
                        var sp = scenePoints[j];
                        var ddx = (double)sp.X - query.X;
                        var ddy = (double)sp.Y - query.Y;
                        var ddz = (double)sp.Z - query.Z;
                        var d2 = (ddx * ddx) + (ddy * ddy) + (ddz * ddz);
                        if (double.IsFinite(d2) && d2 <= nearestDist2)
                        {
                            nearestDist2 = d2;
                            nearestIndex = j;
                        }
                    }
                }
            }
        }

        return nearestIndex >= 0;
    }

    private static int[] BuildSampleIndices(int count, int sampleCount, Random rng)
    {
        var indices = new int[count];
        for (int i = 0; i < count; i++)
        {
            indices[i] = i;
        }

        if (sampleCount >= count)
        {
            return indices;
        }

        for (int i = 0; i < sampleCount; i++)
        {
            var swap = rng.Next(i, count);
            (indices[i], indices[swap]) = (indices[swap], indices[i]);
        }

        Array.Resize(ref indices, sampleCount);
        return indices;
    }

    /// <summary>
    /// 4x4 实对称矩阵 Jacobi 特征分解，返回最大特征值对应的单位特征向量。
    /// </summary>
    private static bool TryLargestEigenvector4x4(
        double[,] matrix,
        out double w,
        out double x,
        out double y,
        out double z)
    {
        w = x = y = z = 0.0;
        double[,] a = (double[,])matrix.Clone();
        double[,] v =
        {
            { 1.0, 0.0, 0.0, 0.0 },
            { 0.0, 1.0, 0.0, 0.0 },
            { 0.0, 0.0, 1.0, 0.0 },
            { 0.0, 0.0, 0.0, 1.0 }
        };

        for (int iter = 0; iter < 60; iter++)
        {
            int p = 0, q = 1;
            double maxOff = 0.0;
            for (int r = 0; r < 4; r++)
            {
                for (int c = r + 1; c < 4; c++)
                {
                    var val = Math.Abs(a[r, c]);
                    if (val > maxOff)
                    {
                        maxOff = val;
                        p = r;
                        q = c;
                    }
                }
            }

            if (maxOff <= 1e-15)
            {
                break;
            }

            double app = a[p, p];
            double aqq = a[q, q];
            double apq = a[p, q];
            double phi = 0.5 * Math.Atan2(2.0 * apq, aqq - app);
            double cs = Math.Cos(phi);
            double sn = Math.Sin(phi);

            for (int i = 0; i < 4; i++)
            {
                if (i == p || i == q)
                {
                    continue;
                }

                double aip = a[i, p];
                double aiq = a[i, q];
                a[i, p] = a[p, i] = (cs * aip) - (sn * aiq);
                a[i, q] = a[q, i] = (sn * aip) + (cs * aiq);
            }

            a[p, p] = (cs * cs * app) - (2.0 * sn * cs * apq) + (sn * sn * aqq);
            a[q, q] = (sn * sn * app) + (2.0 * sn * cs * apq) + (cs * cs * aqq);
            a[p, q] = a[q, p] = 0.0;

            for (int i = 0; i < 4; i++)
            {
                double vip = v[i, p];
                double viq = v[i, q];
                v[i, p] = (cs * vip) - (sn * viq);
                v[i, q] = (sn * vip) + (cs * viq);
            }
        }

        int bestIdx = 0;
        for (int i = 1; i < 4; i++)
        {
            if (a[i, i] > a[bestIdx, bestIdx])
            {
                bestIdx = i;
            }
        }

        w = v[0, bestIdx];
        x = v[1, bestIdx];
        y = v[2, bestIdx];
        z = v[3, bestIdx];
        var norm2 = (w * w) + (x * x) + (y * y) + (z * z);
        if (!double.IsFinite(norm2) || norm2 <= 1e-18)
        {
            return false;
        }

        var inv = 1.0 / Math.Sqrt(norm2);
        w *= inv; x *= inv; y *= inv; z *= inv;
        return true;
    }
}
