using System.Numerics;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;
using Xunit;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.PointCloud, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public sealed class StatisticalOutlierRemovalCoreTests
{
    [Fact]
    public void TryNormalizeInputPorts_LowercasePort_ShouldNormalizeInPlaceAndPreserveExtensions()
    {
        var payload = new object();
        var inputs = new Dictionary<string, object>
        {
            ["pointCloud"] = payload,
            ["Tag"] = "sor-ext"
        };

        var ok = StatisticalOutlierRemovalCore.TryNormalizeInputPorts(inputs, out var error);

        ok.Should().BeTrue(error);
        inputs.Should().ContainKey("PointCloud");
        inputs["PointCloud"].Should().BeSameAs(payload);
        inputs.Should().NotContainKey("pointCloud");
        inputs.Should().ContainKey("Tag").WhoseValue.Should().Be("sor-ext");
    }

    [Fact]
    public void TryNormalizeInputPorts_CaseConflict_ShouldFailWithChineseError()
    {
        var inputs = new Dictionary<string, object>
        {
            ["PointCloud"] = new object(),
            ["POINTCLOUD"] = new object()
        };

        var ok = StatisticalOutlierRemovalCore.TryNormalizeInputPorts(inputs, out var error);

        ok.Should().BeFalse();
        error.Should().Contain("冲突");
    }

    [Theory]
    [InlineData(0, 1.0)]
    [InlineData(-5, 1.0)]
    [InlineData(501, 1.0)]
    [InlineData(10, -0.1)]
    [InlineData(10, 10.1)]
    public void ValidateParameters_OutOfRange_ShouldFail(int meanK, double stddevMul)
    {
        var op = new Operator("sor", OperatorType.StatisticalOutlierRemoval, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), "MeanK", "MeanK", string.Empty, "int", meanK));
        op.AddParameter(new Parameter(Guid.NewGuid(), "StddevMul", "StddevMul", string.Empty, "double", stddevMul));

        var validation = StatisticalOutlierRemovalCore.ValidateParameters(op);

        validation.IsValid.Should().BeFalse();
        validation.Errors.Should().NotBeEmpty();
    }

    [Theory]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("-Infinity")]
    public void ValidateParameters_NonFiniteStddevMulString_ShouldFail(string stddevMul)
    {
        var op = new Operator("sor-nonfinite", OperatorType.StatisticalOutlierRemoval, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), "MeanK", "MeanK", string.Empty, "int", 10));
        op.AddParameter(new Parameter(Guid.NewGuid(), "StddevMul", "StddevMul", string.Empty, "double", stddevMul));

        var validation = StatisticalOutlierRemovalCore.ValidateParameters(op);

        validation.IsValid.Should().BeFalse();
        validation.Errors.Should().NotBeEmpty();
    }

    [Theory]
    [InlineData(0, 1.0)]
    [InlineData(10, -0.1)]
    [InlineData(10, double.NaN)]
    [InlineData(10, double.PositiveInfinity)]
    [InlineData(10, double.NegativeInfinity)]
    public void Filter_InvalidArguments_ShouldThrow(int meanK, double stddevMul)
    {
        var act = () => StatisticalOutlierRemovalCore.Filter(new[] { Vector3.Zero }, meanK, stddevMul);

        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void ValidateParameters_BoundaryValidValues_ShouldPass()
    {
        var op = new Operator("sor-boundary", OperatorType.StatisticalOutlierRemoval, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), "MeanK", "MeanK", string.Empty, "int", 1));
        op.AddParameter(new Parameter(Guid.NewGuid(), "StddevMul", "StddevMul", string.Empty, "double", 0.0));

        StatisticalOutlierRemovalCore.TryParseParameters(op, out var meanK, out var stddevMul, out var error)
            .Should().BeTrue(error);
        meanK.Should().Be(1);
        stddevMul.Should().Be(0.0);
    }

    [Fact]
    public void Filter_EmptySingleAndAllInvalid_ShouldHandleSafely()
    {
        var empty = StatisticalOutlierRemovalCore.Filter(ReadOnlySpan<Vector3>.Empty, meanK: 10, stddevMul: 1.0);
        empty.KeepIndices.Should().BeEmpty();
        empty.RemovedCount.Should().Be(0);
        empty.InvalidCount.Should().Be(0);

        var singleValid = StatisticalOutlierRemovalCore.Filter(new[] { new Vector3(1, 2, 3) }, meanK: 10, stddevMul: 1.0);
        singleValid.KeepIndices.Should().Equal(0);
        singleValid.RemovedCount.Should().Be(0);
        singleValid.InvalidCount.Should().Be(0);

        var singleInvalid = StatisticalOutlierRemovalCore.Filter(new[] { new Vector3(float.NaN, 0, 0) }, meanK: 10, stddevMul: 1.0);
        singleInvalid.KeepIndices.Should().BeEmpty();
        singleInvalid.RemovedCount.Should().Be(1);
        singleInvalid.InvalidCount.Should().Be(1);
    }

    [Fact]
    public void Filter_EquidistantPoints_ZeroStddev_ShouldKeepAllPoints()
    {
        // Regular cube vertices: every vertex has identical distances to its k=3 nearest neighbors.
        var cube = new[]
        {
            new Vector3(0, 0, 0), new Vector3(1, 0, 0),
            new Vector3(0, 1, 0), new Vector3(1, 1, 0),
            new Vector3(0, 0, 1), new Vector3(1, 0, 1),
            new Vector3(0, 1, 1), new Vector3(1, 1, 1)
        };

        var result = StatisticalOutlierRemovalCore.Filter(cube, meanK: 3, stddevMul: 0.0);

        result.StddevDistance.Should().BeLessThan(1e-12);
        result.KeepIndices.Should().HaveCount(cube.Length);
        result.RemovedCount.Should().Be(0);
    }

    [Fact]
    public void Filter_PointCountLessThanOrEqualMeanK_ShouldClampActualK()
    {
        var points = new[]
        {
            new Vector3(0, 0, 0),
            new Vector3(1, 0, 0),
            new Vector3(0, 1, 0),
            new Vector3(1, 1, 0)
        };

        var result = StatisticalOutlierRemovalCore.Filter(points, meanK: 50, stddevMul: 1.0);

        result.ActualK.Should().Be(3);
        result.KeepIndices.Should().HaveCount(4);
    }

    [Fact]
    public void Filter_WithFarOutliersAndNaNPoints_ShouldRemoveOnlyOutliersAndNaN()
    {
        var points = new List<Vector3>();
        for (int ix = 0; ix < 4; ix++)
        {
            for (int iy = 0; iy < 4; iy++)
            {
                points.Add(new Vector3(ix * 0.01f, iy * 0.01f, 0f));
            }
        }

        int outlierIndex = points.Count;
        points.Add(new Vector3(50f, 50f, 50f));
        int nanIndex = points.Count;
        points.Add(new Vector3(float.NaN, 1f, 2f));
        int infIndex = points.Count;
        points.Add(new Vector3(1f, float.PositiveInfinity, 2f));

        var result = StatisticalOutlierRemovalCore.Filter(points.ToArray(), meanK: 4, stddevMul: 1.0);

        result.InvalidCount.Should().Be(2);
        result.KeepIndices.Should().NotContain(outlierIndex);
        result.KeepIndices.Should().NotContain(nanIndex);
        result.KeepIndices.Should().NotContain(infIndex);
        result.KeepIndices.Should().HaveCount(16);
        result.RemovedCount.Should().Be(3);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [InlineData("0,5")]
    public void ValidateParameters_ShouldRejectBooleanAndCommaDecimalStddevMul(object invalidValue)
    {
        var op = new Operator("sor", OperatorType.StatisticalOutlierRemoval, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), "StddevMul", "StddevMul", string.Empty, "double", invalidValue));

        StatisticalOutlierRemovalCore.ValidateParameters(op).IsValid.Should().BeFalse();
    }

    [Fact]
    public void Filter_WhenCanceled_ShouldThrowOperationCanceledException()
    {
        var points = Enumerable.Range(0, 64).Select(i => new Vector3(i * 0.01f, 0f, 0f)).ToArray();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var act = () => StatisticalOutlierRemovalCore.Filter(points, meanK: 5, stddevMul: 1.0, cancellationToken: cts.Token);
        act.Should().Throw<OperationCanceledException>();
    }
}
