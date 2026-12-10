using System.Collections.Generic;
using System.Reflection;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;
using OpenCvSharp;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Detection, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public class SubpixelEdgeDetectionOperatorTests
{
    private readonly SubpixelEdgeDetectionOperator _operator;

    public SubpixelEdgeDetectionOperatorTests()
    {
        _operator = new SubpixelEdgeDetectionOperator(Substitute.For<ILogger<SubpixelEdgeDetectionOperator>>());
    }

    [Fact]
    public void OperatorType_ShouldBeSubpixelEdgeDetection()
    {
        _operator.OperatorType.Should().Be(OperatorType.SubpixelEdgeDetection);
    }

    [Fact]
    public async Task ExecuteAsync_WithNullInputs_ShouldReturnFailure()
    {
        var op = new Operator("Subpixel", OperatorType.SubpixelEdgeDetection, 0, 0);
        var result = await _operator.ExecuteAsync(op, null);
        result.IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_WithEmptyInputs_ShouldReturnFailure()
    {
        var op = new Operator("Subpixel", OperatorType.SubpixelEdgeDetection, 0, 0);
        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>());
        result.IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_WithGradientInterp_ShouldReturnEdges()
    {
        var op = new Operator("Subpixel", OperatorType.SubpixelEdgeDetection, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Method", "GradientInterp", "string"));

        using var image = TestHelpers.CreateShapeTestImage();
        var inputs = TestHelpers.CreateImageInputs(image);
        var result = await _operator.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeTrue();
        result.OutputData.Should().ContainKey("Edges");
        result.OutputData.Should().ContainKey("Method");
        result.OutputData!["Method"].Should().Be("GradientInterp");
        result.OutputData["CapabilityLevel"].Should().Be("NonIndustrialReference");
        result.OutputData["IndustrialGradeModel"].Should().Be(false);
        result.OutputData["NotIndustrialMetrologyModel"].Should().Be(true);
    }

    [Fact]
    public async Task ExecuteAsync_WithSteger_ShouldReturnEdgesAndExposeSigmaUsed()
    {
        var op = new Operator("Subpixel", OperatorType.SubpixelEdgeDetection, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Method", "Steger", "string"));
        op.AddParameter(TestHelpers.CreateParameter("Sigma", 2.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("EdgeThreshold", 1.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("LowThreshold", 10.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("HighThreshold", 30.0, "double"));

        using var image = TestHelpers.CreateGrayShapeTestImage();
        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeTrue();
        result.OutputData.Should().ContainKey("Method");
        result.OutputData.Should().ContainKey("SigmaUsed");
        result.OutputData.Should().ContainKey("Edges");
        result.OutputData!["Method"].Should().Be("Steger");
        Convert.ToDouble(result.OutputData["SigmaUsed"]).Should().BeApproximately(2.0, 1e-9);
        ((IReadOnlyCollection<Dictionary<string, object>>)result.OutputData["Edges"]).Should().NotBeEmpty();
        result.OutputData["CapabilityLevel"].Should().Be("NonIndustrialReference");
        result.OutputData["IndustrialGradeModel"].Should().Be(false);
        var diagnostics = ((IEnumerable<string>)result.OutputData["Diagnostics"]).ToArray();
        diagnostics.Should().Contain(message => message.Contains("non-industrial reference", StringComparison.OrdinalIgnoreCase));
        diagnostics.Should().Contain(message => message.Contains("must not be presented as a replacement", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void ValidateParameters_WithDevernayMethod_ShouldReturnValid()
    {
        var op = new Operator("Subpixel", OperatorType.SubpixelEdgeDetection, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Method", "Devernay", "string"));
        op.AddParameter(TestHelpers.CreateParameter("Sigma", 1.2, "double"));
        op.AddParameter(TestHelpers.CreateParameter("LowThreshold", 30.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("HighThreshold", 90.0, "double"));

        var validation = _operator.ValidateParameters(op);
        validation.IsValid.Should().BeTrue();
    }

    [Fact]
    public async Task ExecuteAsync_WithDevernay_ShouldReturnSubpixelEdgesAndAccurateCircleContour()
    {
        var op = new Operator("Subpixel", OperatorType.SubpixelEdgeDetection, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Method", "Devernay", "string"));
        op.AddParameter(TestHelpers.CreateParameter("Sigma", 1.2, "double"));
        op.AddParameter(TestHelpers.CreateParameter("LowThreshold", 30.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("HighThreshold", 90.0, "double"));

        const int width = 128;
        const int height = 128;
        const double cx = 64.35;
        const double cy = 64.62;
        const double radius = 32.45;

        using var mat = new Mat(height, width, MatType.CV_8UC1);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                double acc = 0.0;
                for (var sy = 0; sy < 4; sy++)
                {
                    var py = y + ((sy + 0.5) * 0.25) - 0.5;
                    for (var sx = 0; sx < 4; sx++)
                    {
                        var px = x + ((sx + 0.5) * 0.25) - 0.5;
                        var inside = (((px - cx) * (px - cx)) + ((py - cy) * (py - cy))) <= (radius * radius);
                        acc += inside ? 205.0 : 45.0;
                    }
                }

                mat.Set(y, x, (byte)Math.Clamp(Math.Round(acc / 16.0), 0, 255));
            }
        }

        using var image = new ImageWrapper(mat.Clone());
        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeTrue();
        result.OutputData.Should().NotBeNull();
        result.OutputData!["Method"].Should().Be("Devernay");
        result.OutputData["AlgorithmClass"].Should().Be("DevernayGaussianSubpixel");
        Convert.ToDouble(result.OutputData["SigmaUsed"]).Should().BeApproximately(1.2, 1e-9);
        Convert.ToInt32(result.OutputData["ContourCount"]).Should().Be(1);

        var edges = (IReadOnlyCollection<Dictionary<string, object>>)result.OutputData["Edges"];
        edges.Count.Should().BeGreaterThan(150);

        var radialRmse = Math.Sqrt(edges.Average(e =>
        {
            var x = Convert.ToDouble(e["X"]);
            var y = Convert.ToDouble(e["Y"]);
            var err = Math.Sqrt(((x - cx) * (x - cx)) + ((y - cy) * (y - cy))) - radius;
            return err * err;
        }));

        radialRmse.Should().BeLessThan(0.05);
    }

    [Fact]
    public void OperatorMetadata_ShouldDeclareNonIndustrialReferencePositioning()
    {
        var metadata = typeof(SubpixelEdgeDetectionOperator).GetCustomAttribute<OperatorMetaAttribute>();

        metadata.Should().NotBeNull();
        metadata!.Description.Should().Contain("Non-industrial reference");
        metadata.Tags.Should().Contain("non-industrial-reference");
        metadata.Tags.Should().NotContain("industrial-remediation");
    }
}
