using System.Numerics;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using Microsoft.Extensions.Logging.Abstractions;
using FluentAssertions;
using Xunit;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.PointCloud, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public sealed class RansacPlaneSegmentationCoreTests
{
    [Fact]
    public void TryNormalizeInputPorts_LowercasePort_ShouldNormalizeInPlaceAndPreserveExtensions()
    {
        var payload = new object();
        var extension = new object();
        var inputs = new Dictionary<string, object>
        {
            ["pointcloud"] = payload,
            ["CustomTag"] = extension
        };

        var ok = RansacPlaneSegmentationCore.TryNormalizeInputPorts(inputs, out var error);

        ok.Should().BeTrue();
        error.Should().BeEmpty();
        inputs.Should().ContainKey("PointCloud");
        inputs["PointCloud"].Should().BeSameAs(payload);
        inputs.Should().NotContainKey("pointcloud");
        inputs.Should().ContainKey("CustomTag");
        inputs["CustomTag"].Should().BeSameAs(extension);
    }

    [Fact]
    public void TryNormalizeInputPorts_CaseConflict_ShouldFail()
    {
        var inputs = new Dictionary<string, object>
        {
            ["PointCloud"] = new object(),
            ["pointcloud"] = new object()
        };

        var ok = RansacPlaneSegmentationCore.TryNormalizeInputPorts(inputs, out var error);

        ok.Should().BeFalse();
        error.Should().Contain("冲突");
    }

    [Fact]
    public void TryNormalizeInputPorts_NullOrMissing_ShouldSucceed()
    {
        RansacPlaneSegmentationCore.TryNormalizeInputPorts(null, out var errNull).Should().BeTrue();
        errNull.Should().BeEmpty();

        var inputs = new Dictionary<string, object> { ["Other"] = 1 };
        RansacPlaneSegmentationCore.TryNormalizeInputPorts(inputs, out var errMissing).Should().BeTrue();
        errMissing.Should().BeEmpty();
        inputs.Should().ContainKey("Other");
    }

    [Theory]
    [InlineData(0.0, 100, 10, 0)]
    [InlineData(-0.01, 100, 10, 0)]
    [InlineData(double.NaN, 100, 10, 0)]
    [InlineData(double.PositiveInfinity, 100, 10, 0)]
    [InlineData(1e-8, 100, 10, 0)]
    [InlineData(0.01, 0, 10, 0)]
    [InlineData(0.01, 200_001, 10, 0)]
    [InlineData(0.01, 100, 0, 0)]
    [InlineData(0.01, 100, 10, -1)]
    public void TryValidateParameters_InvalidValues_ShouldFail(double threshold, int maxIter, int minInliers, int seed)
    {
        var ok = RansacPlaneSegmentationCore.TryValidateParameters(threshold, maxIter, minInliers, seed, out var error);

        ok.Should().BeFalse();
        error.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void TryValidateParameters_ValidValues_ShouldSucceed()
    {
        var ok = RansacPlaneSegmentationCore.TryValidateParameters(0.01, 1000, 100, 0, out var error);

        ok.Should().BeTrue();
        error.Should().BeEmpty();
    }

    [Fact]
    public void Segment_InvalidArguments_ShouldThrow()
    {
        var pts = new[] { Vector3.Zero, Vector3.UnitX, Vector3.UnitY };

        Action badZero = () => RansacPlaneSegmentationCore.Segment(pts, distanceThreshold: 0f);
        Action badNaN = () => RansacPlaneSegmentationCore.Segment(pts, distanceThreshold: float.NaN);
        Action badIter = () => RansacPlaneSegmentationCore.Segment(pts, distanceThreshold: 0.01f, maxIterations: 0);
        Action badMin = () => RansacPlaneSegmentationCore.Segment(pts, distanceThreshold: 0.01f, maxIterations: 10, minInliers: 0);

        badZero.Should().Throw<ArgumentOutOfRangeException>();
        badNaN.Should().Throw<ArgumentOutOfRangeException>();
        badIter.Should().Throw<ArgumentOutOfRangeException>();
        badMin.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void Segment_EmptyOrFewerThanThreePoints_ShouldReturnEmptyWithoutNaN()
    {
        var empty = RansacPlaneSegmentationCore.Segment(Array.Empty<Vector3>(), 0.01f, 50, 1);
        empty.InlierCount.Should().Be(0);
        empty.Normal.Should().Be(Vector3.Zero);
        empty.D.Should().Be(0f);

        var two = RansacPlaneSegmentationCore.Segment(new[] { Vector3.Zero, Vector3.UnitX }, 0.01f, 50, 1);
        two.InlierCount.Should().Be(0);
        two.Normal.Should().Be(Vector3.Zero);
        two.D.Should().Be(0f);
    }

    [Fact]
    public void Segment_CollinearPoints_ShouldReturnEmptyWithoutNaN()
    {
        var pts = Enumerable.Range(0, 40)
            .Select(i => new Vector3(i * 0.1f, i * 0.2f, i * 0.3f))
            .ToArray();

        var result = RansacPlaneSegmentationCore.Segment(pts, distanceThreshold: 0.01f, maxIterations: 200, minInliers: 3, seed: 7);

        result.InlierCount.Should().Be(0);
        float.IsFinite(result.Normal.X).Should().BeTrue();
        float.IsFinite(result.Normal.Y).Should().BeTrue();
        float.IsFinite(result.Normal.Z).Should().BeTrue();
        float.IsFinite(result.D).Should().BeTrue();
    }

    [Fact]
    public void Segment_PlaneWithOutliersAndNaNPoints_ShouldIgnoreNonFiniteAndPreserveOriginalIndices()
    {
        var rng = new Random(42);
        var pts = new List<Vector3>();
        var planeOriginalIndices = new HashSet<int>();

        // Insert a leading NaN point to ensure index mapping shifts properly.
        pts.Add(new Vector3(float.NaN, 0f, 0f));

        for (int i = 0; i < 300; i++)
        {
            float x = (float)(rng.NextDouble() * 2.0 - 1.0);
            float y = (float)(rng.NextDouble() * 2.0 - 1.0);
            float z = 0.5f + (float)((rng.NextDouble() - 0.5) * 0.0005);
            planeOriginalIndices.Add(pts.Count);
            pts.Add(new Vector3(x, y, z));

            if (i == 50)
            {
                pts.Add(new Vector3(1f, float.PositiveInfinity, 0f));
            }
            if (i == 150)
            {
                pts.Add(new Vector3(float.NegativeInfinity, 2f, 3f));
            }
        }

        // Add far outliers.
        for (int i = 0; i < 60; i++)
        {
            pts.Add(new Vector3(
                (float)(rng.NextDouble() * 10.0 - 5.0),
                (float)(rng.NextDouble() * 10.0 - 5.0),
                (float)(rng.NextDouble() * 8.0 + 2.0)));
        }

        var result = RansacPlaneSegmentationCore.Segment(pts.ToArray(), distanceThreshold: 0.005f, maxIterations: 300, minInliers: 200, seed: 123);

        result.InlierCount.Should().BeGreaterThanOrEqualTo(295);
        result.Normal.Length().Should().BeApproximately(1.0f, 1e-4f);
        result.Normal.Z.Should().BeGreaterThan(0.999f);
        result.D.Should().BeApproximately(-0.5f, 1e-2f);
        result.Inliers.Should().OnlyContain(idx => planeOriginalIndices.Contains(idx));
        result.Inliers.Should().NotContain(0);
    }

    [Fact]
    public void Segment_LargeCoordinateOffsetPlane_ShouldRefineAccurately()
    {
        var rng = new Random(99);
        var center = new Vector3(10_000f, -5_000f, 2_500f);
        var expectedNormal = Vector3.Normalize(new Vector3(0.2f, -0.3f, 0.93f));
        var u = Vector3.Normalize(Vector3.Cross(expectedNormal, Vector3.UnitX));
        var v = Vector3.Cross(expectedNormal, u);

        var pts = new Vector3[400];
        for (int i = 0; i < pts.Length; i++)
        {
            float su = (float)(rng.NextDouble() * 4.0 - 2.0);
            float sv = (float)(rng.NextDouble() * 4.0 - 2.0);
            float noise = (float)((rng.NextDouble() - 0.5) * 0.001);
            pts[i] = center + u * su + v * sv + expectedNormal * noise;
        }

        var result = RansacPlaneSegmentationCore.Segment(pts, distanceThreshold: 0.01f, maxIterations: 200, minInliers: 300, seed: 7);

        result.InlierCount.Should().BeGreaterThanOrEqualTo(380);
        result.Normal.Length().Should().BeApproximately(1.0f, 1e-4f);
        Math.Abs(Vector3.Dot(result.Normal, expectedNormal)).Should().BeGreaterThan(0.999f);
        float.IsFinite(result.D).Should().BeTrue();
    }

    [Fact]
    public void Segment_DefaultSeed_ShouldBeDeterministic()
    {
        var pts = new[]
        {
            new Vector3(0, 0, 0),
            new Vector3(1, 0, 0),
            new Vector3(0, 1, 0),
            new Vector3(1, 1, 0),
            new Vector3(0.5f, 0.5f, 0.0001f),
            new Vector3(0.2f, 0.8f, -0.0001f),
            new Vector3(0.3f, 0.3f, 2.0f)
        };

        var r1 = RansacPlaneSegmentationCore.Segment(pts, 0.01f, 100, 4, seed: null);
        var r2 = RansacPlaneSegmentationCore.Segment(pts, 0.01f, 100, 4, seed: null);

        r1.Normal.Should().Be(r2.Normal);
        r1.D.Should().Be(r2.D);
        r1.Inliers.Should().Equal(r2.Inliers);
    }

    [Fact]
    public void Segment_PreCanceled_ShouldThrow()
    {
        var pts = new[] { Vector3.Zero, Vector3.UnitX, Vector3.UnitY };
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Action act = () => RansacPlaneSegmentationCore.Segment(pts, 0.01f, 100, 3, seed: 1, cts.Token);
        act.Should().Throw<OperationCanceledException>();
    }

    [Theory]
    [InlineData("DistanceThreshold", -0.05)]
    [InlineData("DistanceThreshold", "NaN")]
    [InlineData("DistanceThreshold", "invalid")]
    [InlineData("MaxIterations", 0)]
    [InlineData("MinInliers", -10)]
    [InlineData("RandomSeed", -1)]
    public void OperatorValidateParameters_ShouldRejectOutOfRangeOrMalformedValuesWithoutSilentClamping(string name, object badValue)
    {
        var sut = new RansacPlaneSegmentationOperator(NullLogger<RansacPlaneSegmentationOperator>.Instance);
        var op = new Operator("ransac", OperatorType.RansacPlaneSegmentation, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), name, name, string.Empty, "object", badValue));

        sut.ValidateParameters(op).IsValid.Should().BeFalse();
    }

    [Fact]
    public void Segment_ExactlyThreePointsWithSingleIteration_ShouldAlwaysSampleWithoutCollision()
    {
        var pts = new[]
        {
            new Vector3(0f, 0f, 0f),
            new Vector3(1f, 0f, 0f),
            new Vector3(0f, 1f, 0f)
        };

        for (int seed = 1; seed <= 100; seed++)
        {
            var result = RansacPlaneSegmentationCore.Segment(pts, distanceThreshold: 0.01f, maxIterations: 1, minInliers: 3, seed: seed);
            result.InlierCount.Should().Be(3, $"seed {seed} should deterministically sample all 3 distinct points");
            MathF.Abs(result.Normal.Z).Should().BeGreaterThan(0.999f);
        }
    }

    [Fact]
    public void Segment_LargeCloudWithHighMinInliers_ShouldNotEarlyStopOnCoarseSampleBelowTarget()
    {
        const int total = 200_000;
        var pts = new Vector3[total];
        for (int i = 0; i < 196_000; i++)
        {
            pts[i] = new Vector3((i % 1000) * 0.01f, (i / 1000) * 0.01f, 0f);
        }

        for (int i = 196_000; i < total; i++)
        {
            pts[i] = new Vector3((i % 1000) * 0.01f, (i / 1000) * 0.01f, 0.009f);
        }

        var result = RansacPlaneSegmentationCore.Segment(pts, distanceThreshold: 0.01f, maxIterations: 40, minInliers: 196_000, seed: 42);

        result.InlierCount.Should().BeGreaterThanOrEqualTo(196_000);
        MathF.Abs(result.Normal.Z).Should().BeGreaterThan(0.999f);
    }
}
