using System.Numerics;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using ClearVision.Product.Infrastructure.PointCloud;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;
using Xunit;
using PointCloudModel = ClearVision.Product.Infrastructure.PointCloud.PointCloud;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.PointCloud, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public sealed class StatisticalOutlierRemovalOperatorTests
{
    [Fact]
    public async Task ExecuteAsync_WithOutliers_ShouldReducePointCount()
    {
        var sut = new StatisticalOutlierRemovalOperator(Substitute.For<ILogger<StatisticalOutlierRemovalOperator>>());
        var op = new Operator("sor", OperatorType.StatisticalOutlierRemoval, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), "MeanK", "MeanK", string.Empty, "int", 30));
        op.AddParameter(new Parameter(Guid.NewGuid(), "StddevMul", "StddevMul", string.Empty, "double", 1.0));

        var gen = new SyntheticPointCloudGenerator(seed: 81);
        var baseCloud = gen.GenerateCube(
            center: Vector3.Zero,
            edgeLength: 0.4f,
            numPoints: 10_000,
            noise: 0.0004f,
            includeColors: true,
            includeNormals: false,
            outlierRatio: 0.0f);

        var farBounds = new AxisAlignedBoundingBox
        {
            Min = new Vector3(-40, -40, -40),
            Max = new Vector3(40, 40, 40)
        };

        using var cloud = gen.AddOutliers(baseCloud, outlierRatio: 0.15f, bounds: farBounds);

        var inputs = new Dictionary<string, object> { ["PointCloud"] = cloud };
        var result = await sut.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData.Should().ContainKey("PointCloud");
        result.OutputData.Should().ContainKey("PointCount");
        result.OutputData.Should().ContainKey("RemovedCount");

        var outCloud = result.OutputData!["PointCloud"].Should().BeOfType<PointCloudModel>().Subject;
        Convert.ToInt32(result.OutputData["PointCount"]).Should().Be(outCloud.Count);
        Convert.ToInt32(result.OutputData["RemovedCount"]).Should().BeGreaterThan(0);
        outCloud.Count.Should().BeLessThan(cloud.Count);
    }

    [Fact]
    public async Task ExecuteAsync_WithLowercasePortKey_ShouldSucceed()
    {
        var sut = new StatisticalOutlierRemovalOperator(Substitute.For<ILogger<StatisticalOutlierRemovalOperator>>());
        var op = new Operator("sor-lower", OperatorType.StatisticalOutlierRemoval, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), "MeanK", "MeanK", string.Empty, "int", 2));
        op.AddParameter(new Parameter(Guid.NewGuid(), "StddevMul", "StddevMul", string.Empty, "double", 1.0));

        using var points = new OpenCvSharp.Mat(4, 3, OpenCvSharp.MatType.CV_32FC1);
        var idx = points.GetGenericIndexer<float>();
        idx[0, 0] = 0f; idx[0, 1] = 0f; idx[0, 2] = 0f;
        idx[1, 0] = 1f; idx[1, 1] = 0f; idx[1, 2] = 0f;
        idx[2, 0] = 0f; idx[2, 1] = 1f; idx[2, 2] = 0f;
        idx[3, 0] = 1f; idx[3, 1] = 1f; idx[3, 2] = 0f;

        using var cloud = new PointCloudModel(points.Clone());
        var result = await sut.ExecuteAsync(op, new Dictionary<string, object> { ["pointcloud"] = cloud });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        using var outCloud = result.OutputData!["PointCloud"].Should().BeOfType<PointCloudModel>().Subject;
        outCloud.Count.Should().Be(4);
    }

    [Fact]
    public async Task ExecuteAsync_WithCaseConflictKeys_ShouldFail()
    {
        var sut = new StatisticalOutlierRemovalOperator(Substitute.For<ILogger<StatisticalOutlierRemovalOperator>>());
        var op = new Operator("sor-conflict", OperatorType.StatisticalOutlierRemoval, 0, 0);

        using var points = new OpenCvSharp.Mat(1, 3, OpenCvSharp.MatType.CV_32FC1);
        using var cloud = new PointCloudModel(points.Clone());
        var inputs = new Dictionary<string, object>
        {
            ["PointCloud"] = cloud,
            ["pointcloud"] = cloud
        };

        var result = await sut.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("冲突");
    }

    [Fact]
    public async Task ExecuteAsync_WithDisposedPointCloud_ShouldFail()
    {
        var sut = new StatisticalOutlierRemovalOperator(Substitute.For<ILogger<StatisticalOutlierRemovalOperator>>());
        var op = new Operator("sor-disposed", OperatorType.StatisticalOutlierRemoval, 0, 0);

        var points = new OpenCvSharp.Mat(1, 3, OpenCvSharp.MatType.CV_32FC1);
        var cloud = new PointCloudModel(points);
        cloud.Dispose();

        var result = await sut.ExecuteAsync(op, new Dictionary<string, object> { ["PointCloud"] = cloud });

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("释放");
    }

    [Fact]
    public async Task ExecuteAsync_WithInvalidParameters_ShouldFail()
    {
        var sut = new StatisticalOutlierRemovalOperator(Substitute.For<ILogger<StatisticalOutlierRemovalOperator>>());
        var op = new Operator("sor-invalid", OperatorType.StatisticalOutlierRemoval, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), "MeanK", "MeanK", string.Empty, "int", 0));
        op.AddParameter(new Parameter(Guid.NewGuid(), "StddevMul", "StddevMul", string.Empty, "double", "NaN"));

        using var points = new OpenCvSharp.Mat(1, 3, OpenCvSharp.MatType.CV_32FC1);
        using var cloud = new PointCloudModel(points.Clone());
        var result = await sut.ExecuteAsync(op, new Dictionary<string, object> { ["PointCloud"] = cloud });

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().NotBeNullOrWhiteSpace();
    }
}
