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
public sealed class EuclideanClusterExtractionCoreTests
{
    [Fact]
    public void TryNormalizeInputPorts_LowercasePort_ShouldNormalizeInPlaceAndPreserveExtensions()
    {
        var payload = new object();
        var extension = new object();
        var inputs = new Dictionary<string, object>
        {
            ["pointcloud"] = payload,
            ["Extra"] = extension
        };

        var ok = EuclideanClusterExtractionCore.TryNormalizeInputPorts(inputs, out var error);

        ok.Should().BeTrue();
        error.Should().BeEmpty();
        inputs.Should().ContainKey("PointCloud");
        inputs["PointCloud"].Should().BeSameAs(payload);
        inputs.Should().NotContainKey("pointcloud");
        inputs.Should().ContainKey("Extra");
        inputs["Extra"].Should().BeSameAs(extension);
    }

    [Fact]
    public void TryNormalizeInputPorts_CaseConflict_ShouldFail()
    {
        var inputs = new Dictionary<string, object>
        {
            ["PointCloud"] = new object(),
            ["POINTCLOUD"] = new object()
        };

        var ok = EuclideanClusterExtractionCore.TryNormalizeInputPorts(inputs, out var error);

        ok.Should().BeFalse();
        error.Should().Contain("冲突");
    }

    [Theory]
    [InlineData(0.0, 1, 10)]
    [InlineData(-0.02, 1, 10)]
    [InlineData(double.NaN, 1, 10)]
    [InlineData(double.PositiveInfinity, 1, 10)]
    [InlineData(1e-8, 1, 10)]
    [InlineData(0.02, 0, 10)]
    [InlineData(0.02, 1, 0)]
    [InlineData(0.02, 20, 10)]
    public void TryValidateParameters_InvalidValues_ShouldFail(double tol, int minSize, int maxSize)
    {
        var ok = EuclideanClusterExtractionCore.TryValidateParameters(tol, minSize, maxSize, out var error);

        ok.Should().BeFalse();
        error.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void TryValidateParameters_ValidValues_ShouldSucceed()
    {
        var ok = EuclideanClusterExtractionCore.TryValidateParameters(0.02, 10, 100, out var error);

        ok.Should().BeTrue();
        error.Should().BeEmpty();
    }

    [Fact]
    public void Extract_EmptyOrAllNonFinite_ShouldReturnEmpty()
    {
        EuclideanClusterExtractionCore.Extract(Array.Empty<Vector3>(), 0.05f, 1, 10).Should().BeEmpty();

        var bad = new[]
        {
            new Vector3(float.NaN, 0f, 0f),
            new Vector3(0f, float.PositiveInfinity, 0f),
            new Vector3(0f, 0f, float.NegativeInfinity)
        };
        EuclideanClusterExtractionCore.Extract(bad, 0.05f, 1, 10).Should().BeEmpty();
    }

    [Fact]
    public void Extract_MultipleClustersWithNoiseAndNaN_ShouldExcludeBadPointsSortDescendingAndPreserveIndices()
    {
        var pts = new[]
        {
            new Vector3(float.NaN, 0f, 0f),         // 0: NaN (excluded)
            new Vector3(10.0f, 0f, 0f),             // 1: small cluster (2 pts)
            new Vector3(10.01f, 0f, 0f),            // 2: small cluster
            new Vector3(0.0f, 0f, 0f),              // 3: cluster A (3 pts)
            new Vector3(0.02f, 0f, 0f),             // 4: cluster A
            new Vector3(0.04f, 0f, 0f),             // 5: cluster A
            new Vector3(float.PositiveInfinity, 1, 2), // 6: Inf (excluded)
            new Vector3(5.0f, 0f, 0f),              // 7: cluster B (4 pts)
            new Vector3(5.02f, 0f, 0f),             // 8: cluster B
            new Vector3(5.04f, 0f, 0f),             // 9: cluster B
            new Vector3(5.06f, 0f, 0f),             // 10: cluster B
            new Vector3(100.0f, 100.0f, 100.0f)     // 11: isolated noise (1 pt)
        };

        var clusters = EuclideanClusterExtractionCore.Extract(pts, clusterTolerance: 0.03f, minClusterSize: 3, maxClusterSize: 10);

        clusters.Should().HaveCount(2);
        // Sorted descending by cluster size: cluster B (4 pts) before cluster A (3 pts).
        clusters[0].Should().BeEquivalentTo(new[] { 7, 8, 9, 10 });
        clusters[1].Should().BeEquivalentTo(new[] { 3, 4, 5 });
    }

    [Fact]
    public void Extract_MaxClusterSizeFilter_ShouldDropOversizedCluster()
    {
        var pts = new[]
        {
            new Vector3(0f, 0f, 0f),
            new Vector3(0.01f, 0f, 0f),
            new Vector3(0.02f, 0f, 0f),
            new Vector3(0.03f, 0f, 0f),
            new Vector3(5f, 0f, 0f),
            new Vector3(5.01f, 0f, 0f)
        };

        var clusters = EuclideanClusterExtractionCore.Extract(pts, clusterTolerance: 0.02f, minClusterSize: 2, maxClusterSize: 3);

        clusters.Should().ContainSingle();
        clusters[0].Should().BeEquivalentTo(new[] { 4, 5 });
    }

    [Fact]
    public void Extract_ExactToleranceBoundary_ShouldConnectInclusive()
    {
        var pts = new[]
        {
            new Vector3(0f, 0f, 0f),
            new Vector3(1f, 0f, 0f),
            new Vector3(2.01f, 0f, 0f)
        };

        var clusters = EuclideanClusterExtractionCore.Extract(pts, clusterTolerance: 1.0f, minClusterSize: 1, maxClusterSize: 10);

        clusters.Should().HaveCount(2);
        clusters[0].Should().BeEquivalentTo(new[] { 0, 1 });
        clusters[1].Should().BeEquivalentTo(new[] { 2 });
    }

    [Fact]
    public void Extract_TinyToleranceHugeCoordinateSpan_ShouldNotOverflowOrMergeDistantClusters()
    {
        // With old (int)MathF.Floor(x / tol), 1e12 / 1e-6 = 1e18 overflows 32-bit int and wraps.
        var pts = new[]
        {
            new Vector3(0f, 0f, 0f),
            new Vector3(5e-7f, 0f, 0f),
            new Vector3(1e12f, 0f, 0f),
            new Vector3(1e12f, 0f, 0f) // coincident second point (exact float)
        };

        var clusters = EuclideanClusterExtractionCore.Extract(pts, clusterTolerance: 1e-6f, minClusterSize: 2, maxClusterSize: 10);

        clusters.Should().HaveCount(2);
        clusters[0].Should().BeEquivalentTo(new[] { 0, 1 });
        clusters[1].Should().BeEquivalentTo(new[] { 2, 3 });
    }

    [Fact]
    public void Extract_LargeOffsetSmallSpan_ShouldUseShiftedGridCorrectly()
    {
        float offset = 10_000f;
        var pts = new[]
        {
            new Vector3(offset, offset, offset),
            new Vector3(offset + 0.005f, offset, offset),
            new Vector3(offset + 10f, offset, offset),
            new Vector3(offset + 10.005f, offset, offset)
        };

        var clusters = EuclideanClusterExtractionCore.Extract(pts, clusterTolerance: 0.02f, minClusterSize: 2, maxClusterSize: 10);

        clusters.Should().HaveCount(2);
        clusters[0].Should().BeEquivalentTo(new[] { 0, 1 });
        clusters[1].Should().BeEquivalentTo(new[] { 2, 3 });
    }

    [Fact]
    public void Extract_FarOutlierCausingLargeSpan_ShouldNotSplitCloseNeighborsDueToGridRounding()
    {
        // Case A: span ~ 3.66e15 (previously inside 4e15 hash bound, rounded 2 cells apart)
        var ptsA = new[]
        {
            new Vector3(-4_398_046_511_104f, 0f, 0f),
            new Vector3(0.00039f, 0f, 0f),
            new Vector3(0.00147f, 0f, 0f)
        };
        var clustersA = EuclideanClusterExtractionCore.Extract(ptsA, clusterTolerance: 0.0012f, minClusterSize: 2, maxClusterSize: 10);
        clustersA.Should().HaveCount(1);
        clustersA[0].Should().BeEquivalentTo(new[] { 1, 2 });

        // Case B: span ~ 1e10 (far outlier at -10000 with tol = 1e-6)
        var ptsB = new[]
        {
            new Vector3(-10_000f, 0f, 0f),
            new Vector3(1.3752426e-5f, 0f, 0f),
            new Vector3(1.4752425e-5f, 0f, 0f)
        };
        var clustersB = EuclideanClusterExtractionCore.Extract(ptsB, clusterTolerance: 1e-6f, minClusterSize: 2, maxClusterSize: 10);
        clustersB.Should().HaveCount(1);
        clustersB[0].Should().BeEquivalentTo(new[] { 1, 2 });

        // Case C: span ~ 5e8 (still inside MaxSafeGridSpan = 1e9, verified by cell margin factor)
        var ptsC = new[]
        {
            new Vector3(-500_000f, 0f, 0f),
            new Vector3(0.0001f, 0f, 0f),
            new Vector3(0.001099f, 0f, 0f)
        };
        var clustersC = EuclideanClusterExtractionCore.Extract(ptsC, clusterTolerance: 0.001f, minClusterSize: 2, maxClusterSize: 10);
        clustersC.Should().HaveCount(1);
        clustersC[0].Should().BeEquivalentTo(new[] { 1, 2 });
    }

    [Fact]
    public void Extract_PreCanceled_ShouldThrow()
    {
        var pts = new[] { Vector3.Zero, Vector3.UnitX };
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Action act = () => EuclideanClusterExtractionCore.Extract(pts, 0.5f, 1, 10, cts.Token);
        act.Should().Throw<OperationCanceledException>();
    }

    [Fact]
    public void Extract_SingleFarOutlierWithLargeNormalCloud_ShouldUseHybridHashAndStayAccurate()
    {
        var pts = new List<Vector3>(2001);
        for (int i = 0; i < 1000; i++)
        {
            pts.Add(new Vector3(i * 0.001f, 0f, 0f));
        }
        for (int i = 0; i < 1000; i++)
        {
            pts.Add(new Vector3(10f + (i * 0.001f), 0f, 0f));
        }
        // 单个极远飞点：不应迫使主体 2000 点退化为 O(N^2) BFS
        pts.Add(new Vector3(1e12f, 0f, 0f));

        var clusters = EuclideanClusterExtractionCore.Extract(pts.ToArray(), clusterTolerance: 0.005f, minClusterSize: 100, maxClusterSize: 5000);

        clusters.Should().HaveCount(2);
        clusters[0].Length.Should().Be(1000);
        clusters[1].Length.Should().Be(1000);
    }

    [Fact]
    public void Extract_LargeOffsetCompactCloudWithTinyTolerance_ShouldStayFastViaShiftedHash()
    {
        // Codex P2 回归：整片 10,000 点紧凑云平移到 X=10000 且容差 1e-6 时，须保留偏移原点空间哈希，绝不退化为 O(N^2)
        const int count = 10_000;
        var pts = new Vector3[count];
        for (int i = 0; i < count; i++)
        {
            pts[i] = new Vector3(10_000f, i * 2e-6f, 0f);
        }

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var clusters = EuclideanClusterExtractionCore.Extract(pts, clusterTolerance: 1e-6f, minClusterSize: 2, maxClusterSize: count);
        sw.Stop();

        clusters.Should().BeEmpty();
        sw.ElapsedMilliseconds.Should().BeLessThan(2000, "shifted spatial hash must stay O(N) for large-offset compact clouds");
    }

    [Theory]
    [InlineData("ClusterTolerance", -0.1)]
    [InlineData("ClusterTolerance", "NaN")]
    [InlineData("ClusterTolerance", "abc")]
    [InlineData("MinClusterSize", 0)]
    [InlineData("MaxClusterSize", -5)]
    [InlineData("MaterializePointClouds", "not_bool")]
    public void OperatorValidateParameters_ShouldRejectOutOfRangeOrMalformedValuesWithoutSilentClamping(string name, object badValue)
    {
        var sut = new EuclideanClusterExtractionOperator(NullLogger<EuclideanClusterExtractionOperator>.Instance);
        var op = new Operator("cluster", OperatorType.EuclideanClusterExtraction, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), name, name, string.Empty, "object", badValue));

        sut.ValidateParameters(op).IsValid.Should().BeFalse();
    }
}
