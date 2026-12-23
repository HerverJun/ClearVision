using System.Numerics;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using ClearVision.Product.Infrastructure.PointCloud.Features;
using FluentAssertions;
using Xunit;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.PointCloud, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public sealed class PPFEstimationCoreTests
{
    [Fact]
    public void TryNormalizeInputPorts_LowercaseKey_NormalizesInPlaceAndPreservesUnknownKeys()
    {
        var payload = new object();
        var extra = new object();
        var inputs = new Dictionary<string, object>
        {
            ["pointcloud"] = payload,
            ["CustomExtensionKey"] = extra
        };

        var ok = PPFEstimationCore.TryNormalizeInputPorts(inputs, out var error);

        ok.Should().BeTrue(error);
        inputs.Should().ContainKey(PPFEstimationCore.PointCloudPortName);
        inputs.Should().NotContainKey("pointcloud");
        inputs[PPFEstimationCore.PointCloudPortName].Should().BeSameAs(payload);
        inputs.Should().ContainKey("CustomExtensionKey");
        inputs["CustomExtensionKey"].Should().BeSameAs(extra);
    }

    [Fact]
    public void TryNormalizeInputPorts_DuplicateCaseInsensitiveKeys_ReturnsError()
    {
        var inputs = new Dictionary<string, object>
        {
            ["PointCloud"] = new object(),
            ["pointcloud"] = new object()
        };

        var ok = PPFEstimationCore.TryNormalizeInputPorts(inputs, out var error);

        ok.Should().BeFalse();
        error.Should().NotBeNullOrWhiteSpace();
    }

    [Theory]
    [InlineData("NormalRadius", 0.0)]
    [InlineData("NormalRadius", -0.01)]
    [InlineData("NormalRadius", "NaN")]
    [InlineData("NormalRadius", "Infinity")]
    [InlineData("NormalRadius", 10000.0)]
    [InlineData("FeatureRadius", 0.0)]
    [InlineData("FeatureRadius", -0.05)]
    [InlineData("FeatureRadius", "NaN")]
    [InlineData("FeatureRadius", "-Infinity")]
    [InlineData("FeatureRadius", 10000.0)]
    public void ValidateParameters_InvalidRadius_ReturnsInvalid(string paramName, object invalidValue)
    {
        var op = CreateOperator();
        op.AddParameter(new Parameter(Guid.NewGuid(), paramName, paramName, string.Empty, "double", invalidValue));

        var result = PPFEstimationCore.ValidateParameters(op);

        result.IsValid.Should().BeFalse();
    }

    [Fact]
    public void ValidateParameters_InvalidBool_ReturnsInvalid()
    {
        var op = CreateOperator();
        op.AddParameter(new Parameter(Guid.NewGuid(), "UseExistingNormals", "UseExistingNormals", string.Empty, "bool", "not-a-bool"));

        var result = PPFEstimationCore.ValidateParameters(op);

        result.IsValid.Should().BeFalse();
    }

    [Fact]
    public void TryQuantizeKey_ExtremeSmallStepAndNonFinite_DoesNotOverflow()
    {
        var f = new PPFFeature(1.0f, 1.0f, 1.0f, 1.0f);
        PPFEstimationCore.TryQuantizeKey(f, 1e-12f, 1e-12f, out var key).Should().BeTrue();
        (key & 1023).Should().Be(1023);
        ((key >> 10) & 63).Should().Be(63);
        ((key >> 16) & 63).Should().Be(63);
        ((key >> 22) & 63).Should().Be(63);

        PPFEstimationCore.TryQuantizeKey(new PPFFeature(float.NaN, 0f, 0f, 0f), 0.01f, 0.05f, out _).Should().BeFalse();
        PPFEstimationCore.TryQuantizeKey(f, 0f, 0.05f, out _).Should().BeFalse();
        PPFEstimationCore.TryQuantizeKey(f, 0.01f, float.PositiveInfinity, out _).Should().BeFalse();
    }

    [Fact]
    public void TryToCellCoord_ExtremeValues_RejectsOverflow()
    {
        PPFEstimationCore.TryToCellCoord(1e9f, 1e6, out _).Should().BeFalse();
        PPFEstimationCore.TryToCellCoord(float.NaN, 10.0, out _).Should().BeFalse();
        PPFEstimationCore.TryToCellCoord(0.25f, 10.0, out var coord).Should().BeTrue();
        coord.Should().Be(2);
    }

    [Fact]
    public void PPFFeature_TryCompute_RejectsCoincidentZeroNormalAndNonFinite()
    {
        // Coincident points
        PPFFeature.TryCompute(Vector3.Zero, Vector3.UnitZ, Vector3.Zero, Vector3.UnitZ, out _).Should().BeFalse();
        PPFFeature.Compute(Vector3.Zero, Vector3.UnitZ, Vector3.Zero, Vector3.UnitZ).Distance.Should().Be(0f);

        // Zero normal
        PPFFeature.TryCompute(Vector3.Zero, Vector3.Zero, Vector3.UnitX, Vector3.UnitX, out _).Should().BeFalse();
        PPFFeature.TryCompute(Vector3.Zero, Vector3.UnitX, Vector3.UnitX, Vector3.Zero, out _).Should().BeFalse();
        PPFFeature.Compute(Vector3.Zero, Vector3.Zero, Vector3.UnitX, Vector3.UnitX).Distance.Should().Be(0f);

        // NaN / Infinity
        var nanVec = new Vector3(float.NaN, 0f, 0f);
        var infVec = new Vector3(0f, float.PositiveInfinity, 0f);
        PPFFeature.TryCompute(nanVec, Vector3.UnitZ, Vector3.UnitX, Vector3.UnitZ, out _).Should().BeFalse();
        PPFFeature.TryCompute(Vector3.Zero, infVec, Vector3.UnitX, Vector3.UnitZ, out _).Should().BeFalse();
    }

    [Fact]
    public void ComputeModel_FiltersNaNAndZeroNormalsAndIsInvariantToRigidTransformAndNormalFlip()
    {
        var points = new[]
        {
            new Vector3(0f, 0f, 0f),
            new Vector3(0.05f, 0f, 0f),
            new Vector3(0f, 0.05f, 0f),
            new Vector3(0f, 0f, 0.05f),
            new Vector3(float.NaN, 0f, 0f),   // NaN point
            new Vector3(0.02f, 0.02f, 0.02f)  // zero normal point
        };
        var normals = new[]
        {
            Vector3.Normalize(new Vector3(0.3f, 0.2f, 1f)),
            Vector3.Normalize(new Vector3(1f, 0.15f, 0.1f)),
            Vector3.Normalize(new Vector3(0.1f, 1f, 0.2f)),
            Vector3.Normalize(new Vector3(1f, 1f, 1f)),
            Vector3.UnitZ,
            Vector3.Zero
        };

        var map = PPFEstimationCore.ComputeModel(points, normals, featureRadius: 0.1f);
        map.Should().HaveCount(points.Length);
        map[4].Should().BeEmpty();
        map[5].Should().BeEmpty();
        map[0].Should().NotBeEmpty();
        map[0].Should().OnlyContain(f =>
            float.IsFinite(f.Distance) &&
            float.IsFinite(f.Angle1) &&
            float.IsFinite(f.Angle2) &&
            float.IsFinite(f.AngleNormals));

        // Joint normal flip + rigid transform invariance
        var transform = Matrix4x4.CreateFromYawPitchRoll(0.6f, -0.3f, 0.4f) * Matrix4x4.CreateTranslation(0.2f, -0.1f, 0.3f);
        var validPts = points.Take(4).Select(p => Vector3.Transform(p, transform)).ToArray();
        var validFlippedNrm = normals.Take(4).Select(n => -Vector3.TransformNormal(n, transform)).ToArray();
        var mapTransformed = PPFEstimationCore.ComputeModel(validPts, validFlippedNrm, featureRadius: 0.1f);

        var expectedFeatures = map[0].OrderBy(f => f.Distance).ThenBy(f => f.Angle1).ThenBy(f => f.Angle2).ThenBy(f => f.AngleNormals).ToList();
        var actualFeatures = mapTransformed[0].OrderBy(f => f.Distance).ThenBy(f => f.Angle1).ThenBy(f => f.Angle2).ThenBy(f => f.AngleNormals).ToList();

        actualFeatures.Count.Should().Be(expectedFeatures.Count);
        for (int i = 0; i < expectedFeatures.Count; i++)
        {
            actualFeatures[i].Distance.Should().BeApproximately(expectedFeatures[i].Distance, 1e-4f);
            actualFeatures[i].Angle1.Should().BeApproximately(expectedFeatures[i].Angle1, 1e-4f);
            actualFeatures[i].Angle2.Should().BeApproximately(expectedFeatures[i].Angle2, 1e-4f);
            actualFeatures[i].AngleNormals.Should().BeApproximately(expectedFeatures[i].AngleNormals, 1e-4f);
        }
    }

    [Fact]
    public void EstimateNormals_PlanarPatchAndCollinearDegeneracy_HandlesCleanly()
    {
        var plane = new List<Vector3>();
        for (int ix = 0; ix < 5; ix++)
        {
            for (int iy = 0; iy < 5; iy++)
            {
                plane.Add(new Vector3(ix * 0.02f, iy * 0.02f, 0f));
            }
        }

        PPFEstimationCore.EstimateNormals(plane.ToArray(), normalRadius: 0.05f, out var planeNormals, out var err).Should().BeTrue(err);
        planeNormals.Should().HaveCount(plane.Count);
        // All normals on XY plane must align with +/- Z.
        planeNormals.Should().OnlyContain(n => MathF.Abs(n.Z) > 0.99f && float.IsFinite(n.X) && float.IsFinite(n.Y));

        // Collinear points should fall back safely without NaN.
        var line = Enumerable.Range(0, 6).Select(i => new Vector3(i * 0.01f, 0f, 0f)).ToArray();
        PPFEstimationCore.EstimateNormals(line, normalRadius: 0.05f, out var lineNormals, out _).Should().BeTrue();
        lineNormals.Should().OnlyContain(n => PPFEstimationCore.IsFinite(n) && n.Length() > 0.99f);
    }

    [Fact]
    public void ComputeModel_EmptyOrSinglePoint_ReturnsEmptyFeatures()
    {
        PPFEstimationCore.ComputeModel(ReadOnlySpan<Vector3>.Empty, ReadOnlySpan<Vector3>.Empty, 0.05f).Should().BeEmpty();
        var one = new[] { Vector3.Zero };
        var oneN = new[] { Vector3.UnitZ };
        PPFEstimationCore.ComputeModel(one, oneN, 0.05f).Should().BeEmpty();
    }

    private static Operator CreateOperator() => new("ppf_est", OperatorType.PPFEstimation, 0, 0);
}
