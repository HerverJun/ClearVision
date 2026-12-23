using System.Numerics;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;
using Xunit;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.PointCloud, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public sealed class VoxelDownsampleCoreTests
{
    [Fact]
    public void TryNormalizeInputPorts_LowercasePort_ShouldNormalizeInPlaceAndPreserveExtensions()
    {
        var payload = new object();
        var inputs = new Dictionary<string, object>
        {
            ["pointcloud"] = payload,
            ["CustomExtra"] = 42
        };

        var ok = VoxelDownsampleCore.TryNormalizeInputPorts(inputs, out var error);

        ok.Should().BeTrue(error);
        inputs.Should().ContainKey("PointCloud");
        inputs["PointCloud"].Should().BeSameAs(payload);
        inputs.Should().NotContainKey("pointcloud");
        inputs.Should().ContainKey("CustomExtra").WhoseValue.Should().Be(42);
    }

    [Fact]
    public void TryNormalizeInputPorts_CaseConflict_ShouldFailWithChineseError()
    {
        var inputs = new Dictionary<string, object>
        {
            ["PointCloud"] = new object(),
            ["pointcloud"] = new object()
        };

        var ok = VoxelDownsampleCore.TryNormalizeInputPorts(inputs, out var error);

        ok.Should().BeFalse();
        error.Should().Contain("冲突");
    }

    [Fact]
    public void TryNormalizeInputPorts_NullDictionary_ShouldSucceed()
    {
        VoxelDownsampleCore.TryNormalizeInputPorts(null, out var error).Should().BeTrue();
        error.Should().BeEmpty();
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(-0.01)]
    [InlineData(1e-8)]
    [InlineData(20_000.0)]
    public void ValidateParameters_InvalidLeafSize_ShouldFail(double leafSize)
    {
        var op = new Operator("voxel", OperatorType.VoxelDownsample, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), "LeafSize", "LeafSize", string.Empty, "double", leafSize));

        var validation = VoxelDownsampleCore.ValidateParameters(op);

        validation.IsValid.Should().BeFalse();
        validation.Errors.Should().NotBeEmpty();
    }

    [Theory]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("-Infinity")]
    public void ValidateParameters_NonFiniteLeafSizeString_ShouldFail(string leafSize)
    {
        var op = new Operator("voxel-nonfinite", OperatorType.VoxelDownsample, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), "LeafSize", "LeafSize", string.Empty, "double", leafSize));

        var validation = VoxelDownsampleCore.ValidateParameters(op);

        validation.IsValid.Should().BeFalse();
        validation.Errors.Should().NotBeEmpty();
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(-0.1f)]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    [InlineData(float.NegativeInfinity)]
    public void Downsample_InvalidLeafSize_ShouldThrow(float leafSize)
    {
        var act = () => VoxelDownsampleCore.Downsample(new[] { Vector3.Zero }, leafSize);

        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void ValidateParameters_DefaultAndValidLeafSize_ShouldPass()
    {
        var defaultOp = new Operator("voxel-default", OperatorType.VoxelDownsample, 0, 0);
        VoxelDownsampleCore.ValidateParameters(defaultOp).IsValid.Should().BeTrue();

        var validOp = new Operator("voxel-valid", OperatorType.VoxelDownsample, 0, 0);
        validOp.AddParameter(new Parameter(Guid.NewGuid(), "LeafSize", "LeafSize", string.Empty, "double", 0.05));
        VoxelDownsampleCore.TryParseParameters(validOp, out var leaf, out var error).Should().BeTrue(error);
        leaf.Should().BeApproximately(0.05f, 1e-6f);
    }

    [Fact]
    public void Downsample_EmptyCloud_ShouldReturnEmpty()
    {
        var result = VoxelDownsampleCore.Downsample(
            ReadOnlySpan<Vector3>.Empty,
            leafSize: 0.1f);

        result.Points.Should().BeEmpty();
        result.Colors.Should().BeNull();
        result.Normals.Should().BeNull();
        result.SkippedInvalidCount.Should().Be(0);
    }

    [Fact]
    public void Downsample_ExtremeSpanWithTinyLeafSize_ShouldThrowInsteadOfIntegerOverflowWrap()
    {
        var points = new[]
        {
            new Vector3(0f, 0f, 0f),
            new Vector3(5000f, 0f, 0f)
        };

        var act = () => VoxelDownsampleCore.Downsample(points, leafSize: 1e-6f);

        act.Should().Throw<ArgumentOutOfRangeException>()
            .WithMessage("*超出安全范围*");
    }

    [Fact]
    public void Downsample_LargeCoordinates_ShouldPreserveFractionalCentroidPrecision()
    {
        var points = new[]
        {
            new Vector3(1_000_000.000f, 2_000_000.000f, 3_000_000.000f),
            new Vector3(1_000_000.125f, 2_000_000.125f, 3_000_000.125f),
            new Vector3(1_000_000.250f, 2_000_000.250f, 3_000_000.250f),
            new Vector3(1_000_000.375f, 2_000_000.375f, 3_000_000.375f)
        };

        var result = VoxelDownsampleCore.Downsample(points, leafSize: 1.0f);

        result.Points.Should().HaveCount(1);
        result.Points[0].X.Should().BeApproximately(1_000_000.1875f, 0.01f);
        result.Points[0].Y.Should().BeApproximately(2_000_000.1875f, 0.01f);
        result.Points[0].Z.Should().BeApproximately(3_000_000.1875f, 0.01f);
    }

    [Fact]
    public void Downsample_OppositeNormals_ShouldFallbackToZeroWithoutNaN()
    {
        var points = new[]
        {
            new Vector3(0.0f, 0.0f, 0.0f),
            new Vector3(0.01f, 0.01f, 0.01f)
        };
        var normals = new[]
        {
            new Vector3(0f, 0f, 1f),
            new Vector3(0f, 0f, -1f)
        };
        var colors = new (byte R, byte G, byte B)[]
        {
            (100, 150, 200),
            (101, 152, 203)
        };

        var result = VoxelDownsampleCore.Downsample(points, leafSize: 0.1f, colors, normals);

        result.Points.Should().HaveCount(1);
        result.Normals.Should().NotBeNull().And.HaveCount(1);
        var n = result.Normals![0];
        float.IsFinite(n.X).Should().BeTrue();
        float.IsFinite(n.Y).Should().BeTrue();
        float.IsFinite(n.Z).Should().BeTrue();
        n.Should().Be(Vector3.Zero);

        result.Colors.Should().NotBeNull().And.HaveCount(1);
        result.Colors![0].Should().Be((100, 151, 202));
    }

    [Fact]
    public void Downsample_WithNaNAndInfinityPoints_ShouldSkipInvalidPointsCleanly()
    {
        var points = new[]
        {
            new Vector3(0.1f, 0.1f, 0.1f),
            new Vector3(float.NaN, 0f, 0f),
            new Vector3(0f, float.PositiveInfinity, 0f),
            new Vector3(0.2f, 0.2f, 0.2f)
        };
        var normals = new[]
        {
            new Vector3(0f, 0f, 2f),
            new Vector3(float.NaN, 0f, 0f),
            new Vector3(0f, 1f, 0f),
            new Vector3(0f, 0f, 2f)
        };

        var result = VoxelDownsampleCore.Downsample(points, leafSize: 1.0f, normals: normals);

        result.SkippedInvalidCount.Should().Be(2);
        result.Points.Should().HaveCount(1);
        result.Points[0].X.Should().BeApproximately(0.15f, 1e-5f);
        result.Normals![0].X.Should().BeApproximately(0f, 1e-5f);
        result.Normals[0].Y.Should().BeApproximately(0f, 1e-5f);
        result.Normals[0].Z.Should().BeApproximately(1f, 1e-5f);
    }

    [Fact]
    public void Downsample_AllInvalidPoints_ShouldReturnEmpty()
    {
        var points = new[]
        {
            new Vector3(float.NaN, 0f, 0f),
            new Vector3(0f, float.NegativeInfinity, 0f)
        };

        var result = VoxelDownsampleCore.Downsample(points, leafSize: 0.1f);

        result.Points.Should().BeEmpty();
        result.SkippedInvalidCount.Should().Be(2);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [InlineData("0,05")]
    public void ValidateParameters_ShouldRejectBooleanAndCommaDecimalLeafSize(object invalidValue)
    {
        var op = new Operator("voxel", OperatorType.VoxelDownsample, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), "LeafSize", "LeafSize", string.Empty, "double", invalidValue));

        VoxelDownsampleCore.ValidateParameters(op).IsValid.Should().BeFalse();
    }
}
