using System.Numerics;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using ClearVision.Product.Infrastructure.PointCloud;
using ClearVision.Product.Infrastructure.PointCloud.Matching;
using ClearVision.Product.Tests.TestSupport;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;
using OpenCvSharp;
using Xunit;
using MatPool = ClearVision.Product.Infrastructure.Memory.MatPool;
using PointCloudModel = ClearVision.Product.Infrastructure.PointCloud.PointCloud;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Matching, TestPurpose.Smoke, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality", Suites = "PPFPrSmoke")]
[Collection(PointCloudMatchingTestCollections.PointCloudMatching)]
public sealed class PPFMatchOperatorTests
{
    [Fact]
    public async Task ExecuteAsync_ModelToScene_ShouldReturnMatchedPose()
    {
        var sut = new PPFMatchOperator(Substitute.For<ILogger<PPFMatchOperator>>());

        var op = new Operator("ppf_match", OperatorType.PPFMatch, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), "Seed", "Seed", string.Empty, "int", 123));
        op.AddParameter(new Parameter(Guid.NewGuid(), "NormalRadius", "NormalRadius", string.Empty, "double", 0.06));
        op.AddParameter(new Parameter(Guid.NewGuid(), "FeatureRadius", "FeatureRadius", string.Empty, "double", 0.12));
        op.AddParameter(new Parameter(Guid.NewGuid(), "NumSamples", "NumSamples", string.Empty, "int", 180));
        op.AddParameter(new Parameter(Guid.NewGuid(), "ModelRefStride", "ModelRefStride", string.Empty, "int", 2));
        op.AddParameter(new Parameter(Guid.NewGuid(), "RansacIterations", "RansacIterations", string.Empty, "int", 900));
        op.AddParameter(new Parameter(Guid.NewGuid(), "InlierThreshold", "InlierThreshold", string.Empty, "double", 0.01));
        op.AddParameter(new Parameter(Guid.NewGuid(), "MinInliers", "MinInliers", string.Empty, "int", 100));
        op.AddParameter(new Parameter(Guid.NewGuid(), "DistanceStep", "DistanceStep", string.Empty, "double", 0.01));
        op.AddParameter(new Parameter(Guid.NewGuid(), "AngleStepDeg", "AngleStepDeg", string.Empty, "double", 5.0));

        var gen = new SyntheticPointCloudGenerator(seed: 301);
        using var model = BuildAsymmetricModel(gen);

        var gt = Matrix4x4.CreateFromYawPitchRoll(0.4f, -0.2f, 0.3f) * Matrix4x4.CreateTranslation(0.1f, -0.05f, 0.02f);
        using var scene = model.Transform(gt);

        var inputs = new Dictionary<string, object>
        {
            ["ModelPointCloud"] = model,
            ["ScenePointCloud"] = scene
        };

        var result = await sut.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData.Should().ContainKey("IsMatched");
        result.OutputData.Should().ContainKey("IsMatch");
        result.OutputData.Should().ContainKey("TransformMatrix");
        result.OutputData.Should().ContainKey("InlierCount");
        result.OutputData.Should().ContainKey("AmbiguityDetected");
        result.OutputData.Should().ContainKey("Method");
        result.OutputData.Should().ContainKey("FailureReason");
        result.OutputData.Should().ContainKey("VerificationPassed");
        result.OutputData.Should().ContainKey("StabilityScore");
        result.OutputData.Should().ContainKey("NormalConsistency");

        Convert.ToBoolean(result.OutputData!["IsMatched"]).Should().BeTrue();
        Convert.ToBoolean(result.OutputData["IsMatch"]).Should().BeTrue();
        Convert.ToBoolean(result.OutputData["AmbiguityDetected"]).Should().BeFalse();
        Convert.ToBoolean(result.OutputData["VerificationPassed"]).Should().BeTrue();
        result.OutputData["Method"].Should().Be("PPF-CoarsePose");
        result.OutputData["FailureReason"].Should().Be(string.Empty);
        Convert.ToInt32(result.OutputData["MatchCount"]).Should().Be(1);
        Convert.ToDouble(result.OutputData["Score"]).Should().BeApproximately(Convert.ToDouble(result.OutputData["InlierRatio"]), 1e-9);
        Convert.ToInt32(result.OutputData["CorrespondenceCount"]).Should().BeGreaterThan(0);
        Convert.ToDouble(result.OutputData["RmsError"]).Should().BeGreaterThanOrEqualTo(0.0);
        Convert.ToDouble(result.OutputData["StabilityScore"]).Should().BeGreaterThan(0.15);
        Convert.ToDouble(result.OutputData["NormalConsistency"]).Should().BeGreaterThan(PPFMatcher.MinimumRecommendedNormalConsistency);
        Convert.ToInt32(result.OutputData["InlierCount"]).Should().BeGreaterThan(50);
        result.OutputData["TransformMatrix"].Should().BeOfType<Matrix4x4>();
    }

    [Fact]
    public async Task ExecuteAsync_LowercasePorts_ShouldNormalizeAndRun()
    {
        var sut = new PPFMatchOperator(Substitute.For<ILogger<PPFMatchOperator>>());
        var op = new Operator("ppf_match_lower", OperatorType.PPFMatch, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), "Seed", "Seed", string.Empty, "int", 123));
        op.AddParameter(new Parameter(Guid.NewGuid(), "NormalRadius", "NormalRadius", string.Empty, "double", 0.06));
        op.AddParameter(new Parameter(Guid.NewGuid(), "FeatureRadius", "FeatureRadius", string.Empty, "double", 0.12));
        op.AddParameter(new Parameter(Guid.NewGuid(), "NumSamples", "NumSamples", string.Empty, "int", 120));
        op.AddParameter(new Parameter(Guid.NewGuid(), "ModelRefStride", "ModelRefStride", string.Empty, "int", 3));
        op.AddParameter(new Parameter(Guid.NewGuid(), "RansacIterations", "RansacIterations", string.Empty, "int", 400));
        op.AddParameter(new Parameter(Guid.NewGuid(), "InlierThreshold", "InlierThreshold", string.Empty, "double", 0.01));
        op.AddParameter(new Parameter(Guid.NewGuid(), "MinInliers", "MinInliers", string.Empty, "int", 80));

        var gen = new SyntheticPointCloudGenerator(seed: 302);
        using var model = BuildAsymmetricModel(gen);
        using var scene = model.Transform(Matrix4x4.CreateTranslation(0.05f, -0.02f, 0.01f));

        var result = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["modelpointcloud"] = model,
            ["scenepointcloud"] = scene
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
    }

    [Fact]
    public async Task ExecuteAsync_DuplicateCasePorts_ShouldFail()
    {
        var sut = new PPFMatchOperator(Substitute.For<ILogger<PPFMatchOperator>>());
        var op = new Operator("ppf_match_dup", OperatorType.PPFMatch, 0, 0);
        var gen = new SyntheticPointCloudGenerator(seed: 303);
        using var model = BuildAsymmetricModel(gen);

        var result = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["ModelPointCloud"] = model,
            ["modelpointcloud"] = model,
            ["ScenePointCloud"] = model
        });

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task ExecuteAsync_DisposedModelOrScene_ShouldFail()
    {
        var sut = new PPFMatchOperator(Substitute.For<ILogger<PPFMatchOperator>>());
        var op = new Operator("ppf_match_disposed", OperatorType.PPFMatch, 0, 0);
        var gen = new SyntheticPointCloudGenerator(seed: 304);
        var model = BuildAsymmetricModel(gen);
        using var scene = model.Transform(Matrix4x4.Identity);
        model.Dispose();

        var result = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["ModelPointCloud"] = model,
            ["ScenePointCloud"] = scene
        });

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void ValidateParameters_InvalidAngleStep_ShouldBeInvalid()
    {
        var sut = new PPFMatchOperator(Substitute.For<ILogger<PPFMatchOperator>>());
        var op = new Operator("ppf_match_invalid", OperatorType.PPFMatch, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), "AngleStepDeg", "AngleStepDeg", string.Empty, "double", 0.0));

        sut.ValidateParameters(op).IsValid.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_LargeAbsoluteCoordinateScene_ShouldPreserveExactGridInliers()
    {
        var sut = new PPFMatchOperator(Substitute.For<ILogger<PPFMatchOperator>>());
        var op = new Operator("ppf_match_large_coord", OperatorType.PPFMatch, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), "Seed", "Seed", string.Empty, "int", 123));
        op.AddParameter(new Parameter(Guid.NewGuid(), "NormalRadius", "NormalRadius", string.Empty, "double", 0.06));
        op.AddParameter(new Parameter(Guid.NewGuid(), "FeatureRadius", "FeatureRadius", string.Empty, "double", 0.12));
        op.AddParameter(new Parameter(Guid.NewGuid(), "NumSamples", "NumSamples", string.Empty, "int", 120));
        op.AddParameter(new Parameter(Guid.NewGuid(), "ModelRefStride", "ModelRefStride", string.Empty, "int", 3));
        op.AddParameter(new Parameter(Guid.NewGuid(), "RansacIterations", "RansacIterations", string.Empty, "int", 600));
        op.AddParameter(new Parameter(Guid.NewGuid(), "InlierThreshold", "InlierThreshold", string.Empty, "double", 0.01));
        op.AddParameter(new Parameter(Guid.NewGuid(), "MinInliers", "MinInliers", string.Empty, "int", 80));

        var gen = new SyntheticPointCloudGenerator(seed: 305);
        using var model = BuildAsymmetricModel(gen);
        using var scene = model.Transform(Matrix4x4.CreateTranslation(8_192.03f, -4_096.03f, 2_048.03f));

        var result = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["ModelPointCloud"] = model,
            ["ScenePointCloud"] = scene
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        Convert.ToBoolean(result.OutputData!["IsMatched"]).Should().BeTrue();
        Convert.ToInt32(result.OutputData["InlierCount"]).Should().BeGreaterThanOrEqualTo(80);
    }

    [Fact]
    public async Task Match_CoreMatcherAndOperator_OnSameSyntheticCloud_ShouldReturnConsistentPoseAndScores()
    {
        var (rawModelPts, rawModelNrm) = BuildDeterministicAsymmetricVectors(seed: 515);
        var gt = Matrix4x4.CreateFromYawPitchRoll(0.42f, -0.23f, 0.31f) * Matrix4x4.CreateTranslation(0.14f, -0.09f, 0.06f);
        var rawScenePts = rawModelPts.Select(p => Vector3.Transform(p, gt)).ToArray();
        var rawSceneNrm = rawModelNrm.Select(n => Vector3.Normalize(Vector3.TransformNormal(n, gt))).ToArray();

        using var rawModelCloud = CreatePointCloud(rawModelPts, rawModelNrm);
        using var rawSceneCloud = CreatePointCloud(rawScenePts, rawSceneNrm);

        var ppfEst = new ClearVision.Product.Infrastructure.PointCloud.Features.PPFEstimation();
        using var modelCloud = ppfEst.ComputePointCloudWithNormals(rawModelCloud, normalRadius: 0.05f, useExistingNormals: true);
        using var sceneCloud = ppfEst.ComputePointCloudWithNormals(rawSceneCloud, normalRadius: 0.05f, useExistingNormals: true);

        var modelPts = ExtractVectors(modelCloud.Points);
        var modelNrm = ExtractVectors(modelCloud.Normals!);
        var scenePts = ExtractVectors(sceneCloud.Points);
        var sceneNrm = ExtractVectors(sceneCloud.Normals!);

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

        var coreResult = PPFMatchCore.Match(modelPts, modelNrm, scenePts, sceneNrm, parameters);

        var matcher = new PPFMatcher(seed: parameters.Seed);
        var matcherResult = matcher.Match(
            modelCloud,
            sceneCloud,
            normalRadius: parameters.NormalRadius,
            featureRadius: parameters.FeatureRadius,
            distanceStep: parameters.DistanceStep,
            angleStepRad: parameters.AngleStepRad,
            numSamples: parameters.NumSamples,
            modelRefStride: parameters.ModelRefStride,
            ransacIterations: parameters.RansacIterations,
            inlierThreshold: parameters.InlierThreshold,
            minInliers: parameters.MinInliers);

        var sut = new PPFMatchOperator(Substitute.For<ILogger<PPFMatchOperator>>());
        var op = new Operator("ppf_match_converged", OperatorType.PPFMatch, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), "Seed", "Seed", string.Empty, "int", parameters.Seed));
        op.AddParameter(new Parameter(Guid.NewGuid(), "NormalRadius", "NormalRadius", string.Empty, "double", (double)parameters.NormalRadius));
        op.AddParameter(new Parameter(Guid.NewGuid(), "FeatureRadius", "FeatureRadius", string.Empty, "double", (double)parameters.FeatureRadius));
        op.AddParameter(new Parameter(Guid.NewGuid(), "NumSamples", "NumSamples", string.Empty, "int", parameters.NumSamples));
        op.AddParameter(new Parameter(Guid.NewGuid(), "ModelRefStride", "ModelRefStride", string.Empty, "int", parameters.ModelRefStride));
        op.AddParameter(new Parameter(Guid.NewGuid(), "RansacIterations", "RansacIterations", string.Empty, "int", parameters.RansacIterations));
        op.AddParameter(new Parameter(Guid.NewGuid(), "InlierThreshold", "InlierThreshold", string.Empty, "double", (double)parameters.InlierThreshold));
        op.AddParameter(new Parameter(Guid.NewGuid(), "MinInliers", "MinInliers", string.Empty, "int", parameters.MinInliers));
        op.AddParameter(new Parameter(Guid.NewGuid(), "DistanceStep", "DistanceStep", string.Empty, "double", (double)parameters.DistanceStep));
        op.AddParameter(new Parameter(Guid.NewGuid(), "AngleStepDeg", "AngleStepDeg", string.Empty, "double", (double)parameters.AngleStepDeg));

        var opResult = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["ModelPointCloud"] = modelCloud,
            ["ScenePointCloud"] = sceneCloud
        });

        opResult.IsSuccess.Should().BeTrue(opResult.ErrorMessage);
        var opData = opResult.OutputData!;
        var opTransform = opData["TransformMatrix"].Should().BeOfType<Matrix4x4>().Subject;

        coreResult.IsMatched.Should().BeTrue();
        matcherResult.IsMatched.Should().Be(coreResult.IsMatched);
        Convert.ToBoolean(opData["IsMatched"]).Should().Be(coreResult.IsMatched);
        Convert.ToBoolean(opData["IsMatch"]).Should().Be(coreResult.IsMatched);

        matcherResult.InlierCount.Should().Be(coreResult.InlierCount);
        Convert.ToInt32(opData["InlierCount"]).Should().Be(coreResult.InlierCount);
        matcherResult.CorrespondenceCount.Should().Be(coreResult.CorrespondenceCount);
        Convert.ToInt32(opData["CorrespondenceCount"]).Should().Be(coreResult.CorrespondenceCount);
        matcherResult.RmsError.Should().BeApproximately(coreResult.RmsError, 1e-6);
        Convert.ToDouble(opData["RmsError"]).Should().BeApproximately(coreResult.RmsError, 1e-6);
        matcherResult.NormalConsistency.Should().BeApproximately(coreResult.NormalConsistency, 1e-6);
        Convert.ToDouble(opData["NormalConsistency"]).Should().BeApproximately(coreResult.NormalConsistency, 1e-6);
        matcherResult.AmbiguityScore.Should().BeApproximately(coreResult.AmbiguityScore, 1e-6);
        Convert.ToDouble(opData["AmbiguityScore"]).Should().BeApproximately(coreResult.AmbiguityScore, 1e-6);
        matcherResult.StabilityScore.Should().BeApproximately(coreResult.StabilityScore, 1e-6);
        Convert.ToDouble(opData["StabilityScore"]).Should().BeApproximately(coreResult.StabilityScore, 1e-6);
        matcherResult.IsAmbiguous.Should().Be(coreResult.IsAmbiguous);
        Convert.ToBoolean(opData["AmbiguityDetected"]).Should().Be(coreResult.IsAmbiguous);

        AssertTransformsClose(coreResult.TransformModelToScene, matcherResult.TransformModelToScene);
        AssertTransformsClose(coreResult.TransformModelToScene, opTransform);
    }

    [Fact]
    public async Task ExecuteAsync_WhenCanceled_ShouldThrowOperationCanceledException()
    {
        var sut = new PPFMatchOperator(Substitute.For<ILogger<PPFMatchOperator>>());
        var op = new Operator("ppf_match_cancel", OperatorType.PPFMatch, 0, 0);
        var (modelPts, modelNrm) = BuildDeterministicAsymmetricVectors(seed: 516);
        using var model = CreatePointCloud(modelPts, modelNrm);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var act = async () => await sut.ExecuteAsync(
            op,
            new Dictionary<string, object>
            {
                ["ModelPointCloud"] = model,
                ["ScenePointCloud"] = model
            },
            cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    private static (Vector3[] Points, Vector3[] Normals) BuildDeterministicAsymmetricVectors(int seed)
    {
        var rng = new Random(seed);
        var pts = new List<Vector3>(300);
        var nrm = new List<Vector3>(300);

        for (int i = 0; i < 180; i++)
        {
            var u = rng.NextDouble();
            var v = rng.NextDouble();
            var theta = 2.0 * Math.PI * u;
            var phi = Math.Acos(v);
            var n = Vector3.Normalize(new Vector3(
                (float)(Math.Sin(phi) * Math.Cos(theta)),
                (float)(Math.Sin(phi) * Math.Sin(theta)),
                (float)Math.Cos(phi)));
            pts.Add(n * 0.15f);
            nrm.Add(n);
        }

        for (int i = 0; i < 120; i++)
        {
            var x = 0.16f + (float)(rng.NextDouble() * 0.18);
            var y = -0.04f + (float)(rng.NextDouble() * 0.08);
            pts.Add(new Vector3(x, y, 0.02f));
            nrm.Add(Vector3.UnitZ);
        }

        return (pts.ToArray(), nrm.ToArray());
    }

    private static PointCloudModel CreatePointCloud(Vector3[] points, Vector3[] normals)
    {
        var pool = MatPool.Shared;
        var pMat = pool.Rent(width: 3, height: points.Length, type: MatType.CV_32FC1);
        var nMat = pool.Rent(width: 3, height: normals.Length, type: MatType.CV_32FC1);
        var pIdx = pMat.GetGenericIndexer<float>();
        var nIdx = nMat.GetGenericIndexer<float>();

        for (int i = 0; i < points.Length; i++)
        {
            pIdx[i, 0] = points[i].X;
            pIdx[i, 1] = points[i].Y;
            pIdx[i, 2] = points[i].Z;
            nIdx[i, 0] = normals[i].X;
            nIdx[i, 1] = normals[i].Y;
            nIdx[i, 2] = normals[i].Z;
        }

        return new PointCloudModel(pMat, colors: null, normals: nMat, isOrganized: false, pool: pool);
    }

    private static Vector3[] ExtractVectors(Mat mat)
    {
        var vectors = new Vector3[mat.Rows];
        var idx = mat.GetGenericIndexer<float>();
        for (int i = 0; i < mat.Rows; i++)
        {
            vectors[i] = new Vector3(idx[i, 0], idx[i, 1], idx[i, 2]);
        }

        return vectors;
    }

    private static void AssertTransformsClose(Matrix4x4 expected, Matrix4x4 actual)
    {
        var transDelta = Vector3.Distance(
            new Vector3(expected.M41, expected.M42, expected.M43),
            new Vector3(actual.M41, actual.M42, actual.M43));
        transDelta.Should().BeLessThan(1e-4f);

        Matrix4x4.Decompose(expected, out _, out var qExpected, out _).Should().BeTrue();
        Matrix4x4.Decompose(actual, out _, out var qActual, out _).Should().BeTrue();
        var deltaQ = Quaternion.Normalize(Quaternion.Normalize(qActual) * Quaternion.Conjugate(Quaternion.Normalize(qExpected)));
        var rotDeg = 2.0 * Math.Acos(Math.Clamp(Math.Abs(deltaQ.W), 0.0f, 1.0f)) * 180.0 / Math.PI;
        rotDeg.Should().BeLessThan(0.05);
    }

    private static PointCloudModel BuildAsymmetricModel(SyntheticPointCloudGenerator gen)
    {
        using var sphere = gen.GenerateSphere(
            center: new Vector3(0.0f, 0.0f, 0.0f),
            radius: 0.18f,
            numPoints: 1400,
            noise: 0.0004f,
            includeColors: true,
            includeNormals: false,
            outlierRatio: 0.0f);

        using var cube = gen.GenerateCube(
            center: new Vector3(0.28f, 0.10f, -0.04f),
            edgeLength: 0.20f,
            numPoints: 900,
            noise: 0.0004f,
            includeColors: true,
            includeNormals: false,
            outlierRatio: 0.0f);

        return MergeTwo(sphere, cube);
    }

    private static PointCloudModel MergeTwo(PointCloudModel a, PointCloudModel b)
    {
        var pool = MatPool.Shared;
        var total = a.Count + b.Count;

        var points = pool.Rent(width: 3, height: total, type: MatType.CV_32FC1);
        a.Points.CopyTo(points.RowRange(0, a.Count));
        b.Points.CopyTo(points.RowRange(a.Count, total));

        Mat? colors = null;
        if (a.Colors != null && b.Colors != null)
        {
            colors = pool.Rent(width: 3, height: total, type: MatType.CV_8UC1);
            a.Colors.CopyTo(colors.RowRange(0, a.Count));
            b.Colors.CopyTo(colors.RowRange(a.Count, total));
        }

        return new PointCloudModel(points, colors, normals: null, isOrganized: false, pool: pool);
    }
}
