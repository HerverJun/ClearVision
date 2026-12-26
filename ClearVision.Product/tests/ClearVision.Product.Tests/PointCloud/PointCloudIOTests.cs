using System.Numerics;
using ClearVision.Product.Infrastructure.PointCloud;
using ClearVision.Product.Infrastructure.PointCloud.Features;
using FluentAssertions;
using OpenCvSharp;
using Xunit;

namespace ClearVision.Product.Tests.PointCloud;

[TestClassification(TestDomain.PointCloud, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public sealed class PointCloudIOTests
{
    [Fact]
    public void SaveLoadPCD_ShouldRoundTripPointCountAndOptionalChannels()
    {
        var gen = new SyntheticPointCloudGenerator(seed: 21);
        using var cloud = gen.GenerateSphere(
            center: new Vector3(0, 0, 0),
            radius: 0.05f,
            numPoints: 1200,
            noise: 0.0001f,
            includeColors: true,
            includeNormals: true);

        var dir = Path.Combine(Path.GetTempPath(), "ClearVision_PointCloudIOTests");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, $"sphere_{Guid.NewGuid():N}.pcd");

        PointCloudIO.SavePCD(path, cloud);
        using var loaded = PointCloudIO.LoadPCD(path);

        loaded.Count.Should().Be(cloud.Count);
        loaded.Colors.Should().NotBeNull();
        loaded.Normals.Should().NotBeNull();
    }

    [Fact]
    public void SaveLoadPLY_ShouldRoundTripPointCountAndOptionalChannels()
    {
        var gen = new SyntheticPointCloudGenerator(seed: 23);
        using var cloud = gen.GenerateCube(
            center: new Vector3(0.02f, -0.03f, 0.01f),
            edgeLength: 0.2f,
            numPoints: 900,
            noise: 0.0001f,
            includeColors: true,
            includeNormals: true);

        var dir = Path.Combine(Path.GetTempPath(), "ClearVision_PointCloudIOTests");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, $"cube_{Guid.NewGuid():N}.ply");

        PointCloudIO.SavePLY(path, cloud);
        using var loaded = PointCloudIO.LoadPLY(path);

        loaded.Count.Should().Be(cloud.Count);
        loaded.Colors.Should().NotBeNull();
        loaded.Normals.Should().NotBeNull();
    }

    [Fact]
    public void Load_ShouldDispatchByExtension()
    {
        var gen = new SyntheticPointCloudGenerator(seed: 25);
        using var cloud = gen.GeneratePlane(
            center: Vector3.Zero,
            normal: Vector3.UnitZ,
            size: (1.0f, 1.0f),
            density: 300,
            noise: 0.0f,
            includeColors: false,
            includeNormals: true);

        var dir = Path.Combine(Path.GetTempPath(), "ClearVision_PointCloudIOTests");
        Directory.CreateDirectory(dir);
        var pcdPath = Path.Combine(dir, $"plane_{Guid.NewGuid():N}.pcd");
        var plyPath = Path.Combine(dir, $"plane_{Guid.NewGuid():N}.ply");

        PointCloudIO.SavePCD(pcdPath, cloud);
        PointCloudIO.SavePLY(plyPath, cloud);

        using var pcd = PointCloudIO.Load(pcdPath);
        using var ply = PointCloudIO.Load(plyPath);

        pcd.Count.Should().Be(cloud.Count);
        ply.Count.Should().Be(cloud.Count);
    }

    [Fact]
    public void LoadPCD_WithTruncatedOrganizedRows_ShouldFallbackToUnorganizedWithoutThrowing()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ClearVision_PointCloudIOTests");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, $"truncated_org_{Guid.NewGuid():N}.pcd");
        File.WriteAllText(path, """
            # .PCD v0.7 - Point Cloud Data file format
            VERSION 0.7
            FIELDS x y z
            SIZE 4 4 4
            TYPE F F F
            COUNT 1 1 1
            WIDTH 4
            HEIGHT 2
            POINTS 8
            DATA ascii
            0 0 0
            1 0 0
            2 0 0
            3 0 0
            0 1 0
            """);

        using var loaded = PointCloudIO.LoadPCD(path);
        loaded.Count.Should().Be(5);
        loaded.IsOrganized.Should().BeFalse();
    }

    [Fact]
    public void PointCloud_FromDepthMapZeroFocalLength_ShouldThrow_AndTransformEmptyCloud_ShouldSucceed()
    {
        using var depth = new Mat(2, 2, MatType.CV_32FC1, Scalar.All(1.0));
        using var badK = new Mat(3, 3, MatType.CV_64FC1, Scalar.All(0.0));
        badK.Set(2, 2, 1.0);

        var act = () => ClearVision.Product.Infrastructure.PointCloud.PointCloud.FromDepthMap(depth, badK);
        act.Should().Throw<ArgumentException>();

        using var emptyCloud = new ClearVision.Product.Infrastructure.PointCloud.PointCloud(new Mat(0, 3, MatType.CV_32FC1));
        using var transformed = emptyCloud.Transform(Matrix4x4.Identity);
        transformed.Count.Should().Be(0);
    }

    [Fact]
    public void NormalEstimation_WithSparseTwoNeighborsAndSingleNaNPoint_ShouldComputePlaneNormalAndKeepValidOrientation()
    {
        // 3 点落在斜平面 x + y + z = 0，每点仅 2 个非自身邻居 -> 纳入自身点应算出 ±(1,1,1)/sqrt(3) 而非退化 (0,0,1)
        var pts = new Mat(4, 3, MatType.CV_32FC1);
        var idx = pts.GetGenericIndexer<float>();
        idx[0, 0] = 0f; idx[0, 1] = 0f; idx[0, 2] = 0f;
        idx[1, 0] = 1f; idx[1, 1] = -1f; idx[1, 2] = 0f;
        idx[2, 0] = 0f; idx[2, 1] = 1f; idx[2, 2] = -1f;
        // 第 4 点为 NaN，验证不污染全局质心
        idx[3, 0] = float.NaN; idx[3, 1] = 0f; idx[3, 2] = 0f;

        using var cloud = new ClearVision.Product.Infrastructure.PointCloud.PointCloud(pts);
        using var normals = new NormalEstimation().Estimate(cloud, radius: 3.0f);
        var nIdx = normals.GetGenericIndexer<float>();
        var n0 = new Vector3(nIdx[0, 0], nIdx[0, 1], nIdx[0, 2]);
        var expected = Vector3.Normalize(new Vector3(1f, 1f, 1f));
        MathF.Abs(Vector3.Dot(n0, expected)).Should().BeGreaterThan(0.99f);
    }
}
