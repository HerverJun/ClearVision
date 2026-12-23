using System.Numerics;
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
    double NormalConsistency);

/// <summary>
/// 纯托管（零 OpenCvSharp / 零 PointCloud 实例依赖）PPF 三维点云粗匹配核心逻辑：
/// 负责多输入端口大小写原位归一化、参数严格边界校验、溢出安全特征量化、
/// 局部坐标系与反平行向量稳健旋转构建、Kabsch 刚体变换估计及纯托管配准验证。
/// </summary>
public static class PPFMatchCore
{
    public const string ModelPointCloudPortName = "ModelPointCloud";
    public const string ScenePointCloudPortName = "ScenePointCloud";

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

    /// <summary>
    /// 纯托管 PPF 粗匹配与 ICP 精修（零 OpenCvSharp 依赖，供 CoreTests 验证几何与位姿恢复精度）。
    /// </summary>
    public static PPFMatchCoreResult Match(
        ReadOnlySpan<Vector3> modelPoints,
        ReadOnlySpan<Vector3> modelNormals,
        ReadOnlySpan<Vector3> scenePoints,
        ReadOnlySpan<Vector3> sceneNormals,
        PPFMatchParameters parameters)
    {
        if (modelPoints.Length < 3 || scenePoints.Length < 3 ||
            modelNormals.Length != modelPoints.Length ||
            sceneNormals.Length != scenePoints.Length)
        {
            return new PPFMatchCoreResult(false, Matrix4x4.Identity, 0, 0, double.PositiveInfinity, 0.0);
        }

        var featureRadius = parameters.FeatureRadius;
        var distStep = parameters.DistanceStep;
        var angleStepRad = parameters.AngleStepRad;
        var stride = Math.Max(1, parameters.ModelRefStride);
        var r2 = (double)featureRadius * featureRadius;

        if (!PPFEstimationCore.TryBuildSpatialGrid(modelPoints, featureRadius, out var modelGrid) ||
            !PPFEstimationCore.TryBuildSpatialGrid(scenePoints, featureRadius, out var sceneGrid) ||
            !PPFEstimationCore.TryBuildSpatialGrid(scenePoints, parameters.InlierThreshold, out var nnGrid))
        {
            return new PPFMatchCoreResult(false, Matrix4x4.Identity, 0, 0, double.PositiveInfinity, 0.0);
        }

        var table = new Dictionary<int, List<(int Ref, int Nbr)>>(capacity: Math.Min(modelPoints.Length * 2, 100_000));
        var neighbors = new List<int>(capacity: 64);

        for (int i = 0; i < modelPoints.Length; i += stride)
        {
            var p1 = modelPoints[i];
            var n1 = modelNormals[i];
            if (!PPFEstimationCore.IsFinite(p1) || !PPFEstimationCore.IsFinite(n1) || n1.LengthSquared() <= MinLengthSquared)
            {
                continue;
            }

            neighbors.Clear();
            PPFEstimationCore.CollectRadiusNeighbors(modelPoints, i, modelGrid, r2, neighbors);
            for (int t = 0; t < neighbors.Count; t++)
            {
                var j = neighbors[t];
                var p2 = modelPoints[j];
                var n2 = modelNormals[j];
                if (!PPFEstimationCore.TryComputeCanonicalFeature(p1, n1, p2, n2, out var f))
                {
                    continue;
                }

                if (PPFEstimationCore.TryQuantizeKey(f, distStep, angleStepRad, out var key))
                {
                    AddPair(table, key, (i, j), maxPerKey: 64);
                }

                if (PPFEstimationCore.TryComputeCanonicalFeature(p2, n2, p1, n1, out var fr) &&
                    PPFEstimationCore.TryQuantizeKey(fr, distStep, angleStepRad, out var kr))
                {
                    AddPair(table, kr, (j, i), maxPerKey: 64);
                }
            }
        }

        if (table.Count == 0)
        {
            return new PPFMatchCoreResult(false, Matrix4x4.Identity, 0, 0, double.PositiveInfinity, 0.0);
        }

        var rng = parameters.Seed >= 0 ? new Random(parameters.Seed) : new Random();
        var sampleCount = Math.Min(parameters.NumSamples, scenePoints.Length);
        var sampleIndices = BuildSampleIndices(scenePoints.Length, sampleCount, rng);

        var pairCorrs = new List<(int Mr, int Mn, int Sr, int Sn)>(capacity: Math.Min(5000, sampleCount * 16));
        for (int s = 0; s < sampleIndices.Length && pairCorrs.Count < 5000; s++)
        {
            var i = sampleIndices[s];
            var p1 = scenePoints[i];
            var n1 = sceneNormals[i];
            if (!PPFEstimationCore.IsFinite(p1) || !PPFEstimationCore.IsFinite(n1) || n1.LengthSquared() <= MinLengthSquared)
            {
                continue;
            }

            neighbors.Clear();
            PPFEstimationCore.CollectRadiusNeighbors(scenePoints, i, sceneGrid, r2, neighbors);
            var takeNeighbors = Math.Min(neighbors.Count, 24);
            for (int t = 0; t < takeNeighbors && pairCorrs.Count < 5000; t++)
            {
                var j = neighbors[t];
                var p2 = scenePoints[j];
                var n2 = sceneNormals[j];
                if (!PPFEstimationCore.TryComputeCanonicalFeature(p1, n1, p2, n2, out var f) ||
                    !PPFEstimationCore.TryQuantizeKey(f, distStep, angleStepRad, out var key) ||
                    !table.TryGetValue(key, out var candidates))
                {
                    continue;
                }

                var take = Math.Min(candidates.Count, 10);
                for (int c = 0; c < take && pairCorrs.Count < 5000; c++)
                {
                    var pair = candidates[c];
                    pairCorrs.Add((pair.Ref, pair.Nbr, i, j));
                }
            }
        }

        if (pairCorrs.Count == 0)
        {
            return new PPFMatchCoreResult(false, Matrix4x4.Identity, 0, 0, double.PositiveInfinity, 0.0);
        }

        var threshold2 = (double)parameters.InlierThreshold * parameters.InlierThreshold;
        var bestT = Matrix4x4.Identity;
        var bestCount = 0;
        var bestRms = double.PositiveInfinity;

        var evalStep = Math.Max(1, modelPoints.Length / 1000);
        var iterations = Math.Min(parameters.RansacIterations, Math.Max(200, pairCorrs.Count));
        for (int it = 0; it < iterations; it++)
        {
            var pc = pairCorrs[rng.Next(pairCorrs.Count)];
            if (!TryEstimateTransformFromPair(
                    modelPoints[pc.Mr], modelNormals[pc.Mr], modelPoints[pc.Mn],
                    scenePoints[pc.Sr], sceneNormals[pc.Sr], scenePoints[pc.Sn],
                    out var candidateT))
            {
                continue;
            }

            var (count, rms) = EvaluateTransform(modelPoints, scenePoints, nnGrid, candidateT, threshold2, evalStep);
            if (count > bestCount || (count == bestCount && rms < bestRms))
            {
                bestCount = count;
                bestRms = rms;
                bestT = candidateT;
            }
        }

        if (bestCount == 0)
        {
            return new PPFMatchCoreResult(false, Matrix4x4.Identity, 0, pairCorrs.Count, double.PositiveInfinity, 0.0);
        }

        if (evalStep > 1)
        {
            (bestCount, bestRms) = EvaluateTransform(modelPoints, scenePoints, nnGrid, bestT, threshold2, step: 1);
        }

        if (bestCount < parameters.MinInliers)
        {
            return new PPFMatchCoreResult(false, Matrix4x4.Identity, bestCount, pairCorrs.Count, bestRms, 0.0);
        }

        // 简短 ICP 精修（纯托管 Horn 四元数刚体对齐）。
        var matchedModel = new List<Vector3>(capacity: modelPoints.Length);
        var matchedScene = new List<Vector3>(capacity: modelPoints.Length);
        double normalConsistency = 0.0;

        for (int iter = 0; iter < 5; iter++)
        {
            matchedModel.Clear();
            matchedScene.Clear();
            for (int mi = 0; mi < modelPoints.Length; mi++)
            {
                var mp = modelPoints[mi];
                if (!PPFEstimationCore.IsFinite(mp))
                {
                    continue;
                }

                var tp = Vector3.Transform(mp, bestT);
                if (TryFindNearest(scenePoints, nnGrid, tp, threshold2, out var sj, out _))
                {
                    matchedModel.Add(mp);
                    matchedScene.Add(scenePoints[sj]);
                }
            }

            if (matchedModel.Count < parameters.MinInliers)
            {
                break;
            }

            if (!TryEstimateRigidTransform(
                    System.Runtime.InteropServices.CollectionsMarshal.AsSpan(matchedModel),
                    System.Runtime.InteropServices.CollectionsMarshal.AsSpan(matchedScene),
                    out var nextT))
            {
                break;
            }

            bestT = nextT;
        }

        // 最终评估 RMS 与法线一致性。
        int finalCount = 0;
        double sum2 = 0.0;
        double normalSum = 0.0;
        int normalCount = 0;
        for (int mi = 0; mi < modelPoints.Length; mi++)
        {
            var mp = modelPoints[mi];
            if (!PPFEstimationCore.IsFinite(mp))
            {
                continue;
            }

            var tp = Vector3.Transform(mp, bestT);
            if (!TryFindNearest(scenePoints, nnGrid, tp, threshold2, out var sj, out var d2))
            {
                continue;
            }

            finalCount++;
            sum2 += d2;

            var mn = Vector3.TransformNormal(modelNormals[mi], bestT);
            if (PPFEstimationCore.TryNormalize(mn, out mn) &&
                PPFEstimationCore.TryNormalize(sceneNormals[sj], out var sn))
            {
                normalSum += Math.Abs(Vector3.Dot(mn, sn));
                normalCount++;
            }
        }

        var finalRms = finalCount > 0 ? Math.Sqrt(sum2 / finalCount) : double.PositiveInfinity;
        normalConsistency = normalCount > 0 ? Math.Clamp(normalSum / normalCount, 0.0, 1.0) : 0.0;
        var isMatched = finalCount >= parameters.MinInliers && double.IsFinite(finalRms);

        return new PPFMatchCoreResult(
            isMatched,
            isMatched ? bestT : Matrix4x4.Identity,
            finalCount,
            pairCorrs.Count,
            finalRms,
            normalConsistency);
    }

    private static (int Count, double Rms) EvaluateTransform(
        ReadOnlySpan<Vector3> modelPoints,
        ReadOnlySpan<Vector3> scenePoints,
        PPFEstimationCore.ManagedSpatialGrid sceneGrid,
        Matrix4x4 transform,
        double threshold2,
        int step)
    {
        int count = 0;
        double sum2 = 0.0;
        for (int i = 0; i < modelPoints.Length; i += step)
        {
            var mp = modelPoints[i];
            if (!PPFEstimationCore.IsFinite(mp))
            {
                continue;
            }

            var tp = Vector3.Transform(mp, transform);
            if (TryFindNearest(scenePoints, sceneGrid, tp, threshold2, out _, out var d2))
            {
                count++;
                sum2 += d2;
            }
        }

        return (count, count > 0 ? Math.Sqrt(sum2 / count) : double.PositiveInfinity);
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

    private static void AddPair(
        Dictionary<int, List<(int Ref, int Nbr)>> table,
        int key,
        (int Ref, int Nbr) pair,
        int maxPerKey)
    {
        if (!table.TryGetValue(key, out var list))
        {
            list = new List<(int Ref, int Nbr)>(capacity: 8);
            table[key] = list;
        }

        if (list.Count < maxPerKey)
        {
            list.Add(pair);
        }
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
