using System.Numerics;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using ClearVision.Product.Infrastructure.PointCloud.Features;
using FluentAssertions;
using Xunit;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Matching, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public sealed class PPFMatchCoreTests
{
    [Fact]
    public void TryNormalizeInputPorts_BothLowercase_NormalizesInPlaceAndPreservesUnknownKeys()
    {
        var model = new object();
        var scene = new object();
        var extra = new object();
        var inputs = new Dictionary<string, object>
        {
            ["modelpointcloud"] = model,
            ["scenepointcloud"] = scene,
            ["ExtraParam"] = extra
        };

        var ok = PPFMatchCore.TryNormalizeInputPorts(inputs, out var error);

        ok.Should().BeTrue(error);
        inputs.Should().ContainKey(PPFMatchCore.ModelPointCloudPortName);
        inputs.Should().ContainKey(PPFMatchCore.ScenePointCloudPortName);
        inputs.Should().NotContainKey("modelpointcloud");
        inputs.Should().NotContainKey("scenepointcloud");
        inputs[PPFMatchCore.ModelPointCloudPortName].Should().BeSameAs(model);
        inputs[PPFMatchCore.ScenePointCloudPortName].Should().BeSameAs(scene);
        inputs["ExtraParam"].Should().BeSameAs(extra);
    }

    [Theory]
    [InlineData("ModelPointCloud", "modelpointcloud")]
    [InlineData("ScenePointCloud", "scenepointcloud")]
    public void TryNormalizeInputPorts_DuplicateCaseConflict_ReturnsError(string canonical, string duplicate)
    {
        var inputs = new Dictionary<string, object>
        {
            [canonical] = new object(),
            [duplicate] = new object(),
            [canonical == "ModelPointCloud" ? "ScenePointCloud" : "ModelPointCloud"] = new object()
        };

        var ok = PPFMatchCore.TryNormalizeInputPorts(inputs, out var error);

        ok.Should().BeFalse();
        error.Should().NotBeNullOrWhiteSpace();
    }

    [Theory]
    [InlineData("NormalRadius", "double", 0.0)]
    [InlineData("NormalRadius", "double", "NaN")]
    [InlineData("FeatureRadius", "double", -0.1)]
    [InlineData("InlierThreshold", "double", "Infinity")]
    [InlineData("DistanceStep", "double", 0.0)]
    [InlineData("AngleStepDeg", "double", 0.05)]
    [InlineData("AngleStepDeg", "double", 95.0)]
    [InlineData("AngleStepDeg", "double", "NaN")]
    [InlineData("NumSamples", "int", 5)]
    [InlineData("ModelRefStride", "int", 0)]
    [InlineData("RansacIterations", "int", 10)]
    [InlineData("MinInliers", "int", 2)]
    [InlineData("Seed", "int", -2)]
    public void ValidateParameters_OutOfRangeOrNonFinite_ReturnsInvalid(string name, string type, object value)
    {
        var op = new Operator("ppf_match", OperatorType.PPFMatch, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), name, name, string.Empty, type, value));

        var result = PPFMatchCore.ValidateParameters(op);

        result.IsValid.Should().BeFalse();
    }

    [Fact]
    public void QuantizeKey_ExtremeSmallDistanceStep_ClampsWithoutOverflow()
    {
        var key = PPFMatchCore.QuantizeKey(new PPFFeature(100f, 3.1f, 3.1f, 3.1f), 1e-12f, 1e-12f);
        (key & 1023).Should().Be(1023);
        ((key >> 10) & 63).Should().Be(63);
        ((key >> 16) & 63).Should().Be(63);
        ((key >> 22) & 63).Should().Be(63);
    }

    [Theory]
    [InlineData(1f, 0f, 0f)]
    [InlineData(-1f, 0f, 0f)]
    [InlineData(0f, 1f, 0f)]
    [InlineData(0f, -1f, 0f)]
    [InlineData(0f, 0f, 1f)]
    [InlineData(0f, 0f, -1f)]
    public void TryBuildLocalFrame_And_RotationFromTo_AntiParallelAndAxisAligned_StayRightHandedOrthonormal(
        float nx, float ny, float nz)
    {
        var normal = new Vector3(nx, ny, nz);

        PPFMatchCore.TryBuildLocalFrame(normal, out var frame).Should().BeTrue();
        PPFMatchCore.IsFiniteMatrix(frame).Should().BeTrue();
        var det = frame.GetDeterminant();
        det.Should().BeApproximately(1.0f, 1e-5f);

        var x = new Vector3(frame.M11, frame.M12, frame.M13);
        var y = new Vector3(frame.M21, frame.M22, frame.M23);
        var z = new Vector3(frame.M31, frame.M32, frame.M33);
        Vector3.Dot(x, normal).Should().BeApproximately(1f, 1e-5f);
        Vector3.Dot(x, y).Should().BeApproximately(0f, 1e-5f);
        Vector3.Dot(y, z).Should().BeApproximately(0f, 1e-5f);
        Vector3.Dot(z, x).Should().BeApproximately(0f, 1e-5f);

        var rot = PPFMatchCore.RotationFromTo(normal, Vector3.UnitX);
        PPFMatchCore.IsFiniteMatrix(rot).Should().BeTrue();
        rot.GetDeterminant().Should().BeApproximately(1.0f, 1e-5f);
        var rotated = Vector3.TransformNormal(normal, rot);
        Vector3.Distance(rotated, Vector3.UnitX).Should().BeLessThan(1e-4f);
    }

    [Fact]
    public void TryBuildLocalFrame_ZeroOrNaN_ReturnsFalse()
    {
        PPFMatchCore.TryBuildLocalFrame(Vector3.Zero, out _).Should().BeFalse();
        PPFMatchCore.TryBuildLocalFrame(new Vector3(float.NaN, 0f, 0f), out _).Should().BeFalse();
    }

    [Fact]
    public void TryEstimateRigidTransform_RecoversKnownRotationAndTranslation()
    {
        var model = new[]
        {
            new Vector3(0.0f, 0.0f, 0.0f),
            new Vector3(0.2f, 0.0f, 0.0f),
            new Vector3(0.0f, 0.3f, 0.0f),
            new Vector3(0.0f, 0.0f, 0.25f),
            new Vector3(0.15f, 0.18f, 0.12f)
        };
        var gt = Matrix4x4.CreateFromYawPitchRoll(0.55f, -0.35f, 0.25f) * Matrix4x4.CreateTranslation(0.4f, -0.2f, 0.15f);
        var scene = model.Select(p => Vector3.Transform(p, gt)).ToArray();

        var ok = PPFMatchCore.TryEstimateRigidTransform(model, scene, out var estimated);

        ok.Should().BeTrue();
        estimated.GetDeterminant().Should().BeApproximately(1.0f, 1e-4f);
        for (int i = 0; i < model.Length; i++)
        {
            var err = Vector3.Distance(Vector3.Transform(model[i], estimated), scene[i]);
            err.Should().BeLessThan(1e-4f);
        }
    }

    [Fact]
    public void Match_AsymmetricSyntheticCloud_RecoversKnownRigidPose()
    {
        var (modelPts, modelNrm) = BuildAsymmetricHemispherePlusArm(seed: 42);
        var gt = Matrix4x4.CreateFromYawPitchRoll(0.45f, -0.25f, 0.35f) * Matrix4x4.CreateTranslation(0.18f, -0.11f, 0.09f);
        var scenePts = modelPts.Select(p => Vector3.Transform(p, gt)).ToArray();
        var sceneNrm = modelNrm.Select(n => Vector3.TransformNormal(n, gt)).ToArray();

        var parameters = new PPFMatchParameters(
            NormalRadius: 0.05f,
            FeatureRadius: 0.12f,
            NumSamples: 120,
            ModelRefStride: 2,
            Seed: 123,
            RansacIterations: 600,
            InlierThreshold: 0.01f,
            MinInliers: 60,
            DistanceStep: 0.01f,
            AngleStepDeg: 5.0f);

        var result = PPFMatchCore.Match(modelPts, modelNrm, scenePts, sceneNrm, parameters);

        result.IsMatched.Should().BeTrue();
        result.InlierCount.Should().BeGreaterThanOrEqualTo(parameters.MinInliers);
        result.RmsError.Should().BeLessThan(0.01);
        result.NormalConsistency.Should().BeGreaterThan(0.95);

        var tErr = Vector3.Distance(
            new Vector3(result.TransformModelToScene.M41, result.TransformModelToScene.M42, result.TransformModelToScene.M43),
            new Vector3(gt.M41, gt.M42, gt.M43));
        tErr.Should().BeLessThan(0.01f);
    }

    [Fact]
    public void Match_TooFewPointsOrAllNaN_ReturnsUnmatchedGracefully()
    {
        var parameters = new PPFMatchParameters(0.03f, 0.08f, 20, 1, 123, 100, 0.01f, 3, 0.01f, 5.0f);

        var few = new[] { Vector3.Zero, Vector3.UnitX };
        var fewN = new[] { Vector3.UnitZ, Vector3.UnitZ };
        var resFew = PPFMatchCore.Match(few, fewN, few, fewN, parameters);
        resFew.IsMatched.Should().BeFalse();

        var nanPts = Enumerable.Repeat(new Vector3(float.NaN, 0f, 0f), 10).ToArray();
        var nanNrm = Enumerable.Repeat(Vector3.UnitZ, 10).ToArray();
        var resNan = PPFMatchCore.Match(nanPts, nanNrm, nanPts, nanNrm, parameters);
        resNan.IsMatched.Should().BeFalse();
        double.IsPositiveInfinity(resNan.RmsError).Should().BeTrue();
    }

    [Fact]
    public void SpatialHashGrid_TryQuantizeCell_AtLargeCoordinate_ShouldMatchExactDoubleFloorAndAvoidFloatDrift()
    {
        const float cellSize = 0.01f;
        const float x = 1_000_000.125f;
        var grid = new SpatialHashGridIndex(cellSize, new Dictionary<SpatialCellKey, List<int>>());

        SpatialHashGrid.TryQuantizeCell(x, -x, 0.25f, grid.InvCellSizeDouble, out var key).Should().BeTrue();
        PPFEstimationCore.TryBuildSpatialGrid(new[] { new Vector3(x, -x, 0.25f) }, cellSize, out var managedGrid).Should().BeTrue();
        var managedKey = managedGrid.Cells.Keys.Single();
        key.X.Should().Be(managedKey.X).And.Be((int)Math.Floor((double)x / (double)cellSize));
        key.Y.Should().Be(managedKey.Y).And.Be((int)Math.Floor((double)(-x) / (double)cellSize));
        key.Z.Should().Be(managedKey.Z).And.Be(25);

        var (modelPts, modelNrm) = BuildAsymmetricHemispherePlusArm(seed: 77);
        var largeTranslation = Matrix4x4.CreateTranslation(8_192.03f, -4_096.03f, 2_048.03f);
        var scenePts = modelPts.Select(p => Vector3.Transform(p, largeTranslation)).ToArray();
        var parameters = new PPFMatchParameters(
            NormalRadius: 0.05f,
            FeatureRadius: 0.12f,
            NumSamples: 120,
            ModelRefStride: 2,
            Seed: 123,
            RansacIterations: 600,
            InlierThreshold: 0.005f,
            MinInliers: 60,
            DistanceStep: 0.01f,
            AngleStepDeg: 5.0f);

        var match = PPFMatchCore.Match(modelPts, modelNrm, scenePts, modelNrm, parameters);
        match.IsMatched.Should().BeTrue();
        match.InlierCount.Should().Be(modelPts.Length);
    }

    [Fact]
    public void Match_LargeModelCloudWithMinInliersAboveSubsampleCap_ShouldEvaluateFullCloudBeforeRejecting()
    {
        var (modelPts, modelNrm) = BuildAsymmetricHemispherePlusArm(seed: 99, hemisphereCount: 1800, armCount: 1200);
        modelPts.Length.Should().Be(3000); // evalStep == 3 (subsample cap = 1000 < MinInliers = 2000)

        var gt = Matrix4x4.CreateFromYawPitchRoll(0.30f, -0.20f, 0.25f) * Matrix4x4.CreateTranslation(0.12f, -0.07f, 0.05f);
        var scenePts = modelPts.Select(p => Vector3.Transform(p, gt)).ToArray();
        var sceneNrm = modelNrm.Select(n => Vector3.TransformNormal(n, gt)).ToArray();

        var parameters = new PPFMatchParameters(
            NormalRadius: 0.05f,
            FeatureRadius: 0.12f,
            NumSamples: 120,
            ModelRefStride: 8,
            Seed: 123,
            RansacIterations: 600,
            InlierThreshold: 0.01f,
            MinInliers: 2000,
            DistanceStep: 0.01f,
            AngleStepDeg: 5.0f);

        var result = PPFMatchCore.Match(modelPts, modelNrm, scenePts, sceneNrm, parameters);

        result.IsMatched.Should().BeTrue();
        result.InlierCount.Should().BeGreaterThanOrEqualTo(2000);
        result.RmsError.Should().BeLessThan(0.01);
    }

    private static (Vector3[] Points, Vector3[] Normals) BuildAsymmetricHemispherePlusArm(int seed, int hemisphereCount = 180, int armCount = 120)
    {
        var rng = new Random(seed);
        var pts = new List<Vector3>(hemisphereCount + armCount);
        var nrm = new List<Vector3>(hemisphereCount + armCount);

        // Hemisphere centered at origin
        for (int i = 0; i < hemisphereCount; i++)
        {
            var u = rng.NextDouble();
            var v = rng.NextDouble();
            var theta = 2.0 * Math.PI * u;
            var phi = Math.Acos(v); // upper hemisphere
            var n = new Vector3(
                (float)(Math.Sin(phi) * Math.Cos(theta)),
                (float)(Math.Sin(phi) * Math.Sin(theta)),
                (float)Math.Cos(phi));
            pts.Add(n * 0.15f);
            nrm.Add(n);
        }

        // Asymmetric flat plate arm along +X
        for (int i = 0; i < armCount; i++)
        {
            var x = 0.16f + (float)(rng.NextDouble() * 0.18);
            var y = -0.04f + (float)(rng.NextDouble() * 0.08);
            pts.Add(new Vector3(x, y, 0.02f));
            nrm.Add(Vector3.UnitZ);
        }

        return (pts.ToArray(), nrm.ToArray());
    }
}
