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

    [Fact]
    public async Task ExecuteAsync_ShouldIsolateHiddenDirtyParametersAndFailClosedOnInvalidActiveParameters()
    {
        using var baseMat = new Mat(96, 128, MatType.CV_8UC1, new Scalar(30));
        Cv2.Rectangle(baseMat, new Rect(32, 24, 64, 48), new Scalar(225), -1);

        // 1. Steger 模式携带倒挂/乱码 LowThreshold & HighThreshold 必须成功并走固定安全默认 (50, 150)
        var stegerDirtyOp = new Operator("StegerDirty", OperatorType.SubpixelEdgeDetection, 0, 0);
        stegerDirtyOp.AddParameter(TestHelpers.CreateParameter("Method", "steger|Steger海森特征脊线亚像素", "string"));
        stegerDirtyOp.AddParameter(TestHelpers.CreateParameter("Sigma", 1.2, "double"));
        stegerDirtyOp.AddParameter(TestHelpers.CreateParameter("EdgeThreshold", 2.0, "double"));
        stegerDirtyOp.AddParameter(TestHelpers.CreateParameter("LowThreshold", 240.0, "double"));
        stegerDirtyOp.AddParameter(TestHelpers.CreateParameter("HighThreshold", 10.0, "double"));

        using var stegerImg = new ImageWrapper(baseMat.Clone());
        var stegerResult = await _operator.ExecuteAsync(stegerDirtyOp, TestHelpers.CreateImageInputs(stegerImg));
        stegerResult.IsSuccess.Should().BeTrue(stegerResult.ErrorMessage);
        stegerResult.OutputData!["Method"].Should().Be("Steger");
        ((IReadOnlyCollection<Dictionary<string, object>>)stegerResult.OutputData["Edges"]).Should().NotBeEmpty();
        using (var vis = stegerResult.OutputData["Image"].Should().BeOfType<ImageWrapper>().Subject)
        {
            vis.GetMat().Type().Should().Be(MatType.CV_8UC3);
        }

        // 2. 非 Steger 模式携带非法隐藏态 EdgeThreshold 必须彻底忽略并成功
        foreach (var rawMethod in new[] { "devernay", "gradientinterp", "GaussianFit|GaussianFit法向对数高斯三点拟合" })
        {
            var nonStegerOp = new Operator("NonStegerDirty", OperatorType.SubpixelEdgeDetection, 0, 0);
            nonStegerOp.AddParameter(TestHelpers.CreateParameter("Method", rawMethod, "string"));
            nonStegerOp.AddParameter(TestHelpers.CreateParameter("LowThreshold", 30.0, "double"));
            nonStegerOp.AddParameter(TestHelpers.CreateParameter("HighThreshold", 110.0, "double"));
            nonStegerOp.AddParameter(TestHelpers.CreateParameter("EdgeThreshold", "corrupted-hidden-threshold", "string"));

            using var img = new ImageWrapper(baseMat.Clone());
            var res = await _operator.ExecuteAsync(nonStegerOp, TestHelpers.CreateImageInputs(img));
            res.IsSuccess.Should().BeTrue(res.ErrorMessage);
            ((IReadOnlyCollection<Dictionary<string, object>>)res.OutputData!["Edges"]).Should().NotBeEmpty();
            using var vis = res.OutputData["Image"].Should().BeOfType<ImageWrapper>().Subject;
            vis.GetMat().Type().Should().Be(MatType.CV_8UC3);
        }

        // 3. 非 Steger 模式下 LowThreshold >= HighThreshold 在运行期严格失败关闭
        var invertedOp = new Operator("Inverted", OperatorType.SubpixelEdgeDetection, 0, 0);
        invertedOp.AddParameter(TestHelpers.CreateParameter("Method", "Devernay", "string"));
        invertedOp.AddParameter(TestHelpers.CreateParameter("LowThreshold", 120.0, "double"));
        invertedOp.AddParameter(TestHelpers.CreateParameter("HighThreshold", 120.0, "double"));

        using var invertedImg = new ImageWrapper(baseMat.Clone());
        var invertedRes = await _operator.ExecuteAsync(invertedOp, TestHelpers.CreateImageInputs(invertedImg));
        invertedRes.IsSuccess.Should().BeFalse();

        // 4. 未知 Method 在运行期严格失败关闭
        var badMethodOp = new Operator("BadMethod", OperatorType.SubpixelEdgeDetection, 0, 0);
        badMethodOp.AddParameter(TestHelpers.CreateParameter("Method", "UnknownMethod", "string"));

        using var badMethodImg = new ImageWrapper(baseMat.Clone());
        var badMethodRes = await _operator.ExecuteAsync(badMethodOp, TestHelpers.CreateImageInputs(badMethodImg));
        badMethodRes.IsSuccess.Should().BeFalse();
    }

    [Theory]
    [InlineData("Devernay")]
    [InlineData("Steger")]
    [InlineData("GradientInterp")]
    [InlineData("GaussianFit")]
    public async Task ExecuteAsync_AllFourMethods_ShouldSupportBgraAnd16UAnd32FInputsWithBgr8Canvas(string method)
    {
        var op = new Operator($"Subpixel-{method}", OperatorType.SubpixelEdgeDetection, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Method", method, "string"));
        op.AddParameter(TestHelpers.CreateParameter("Sigma", 1.2, "double"));
        op.AddParameter(TestHelpers.CreateParameter("LowThreshold", 30.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("HighThreshold", 100.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("EdgeThreshold", 2.0, "double"));

        // 1. 4 通道 CV_8UC4 (BGRA)
        using var bgra8u = new Mat(80, 96, MatType.CV_8UC4, new Scalar(30, 30, 30, 255));
        Cv2.Circle(bgra8u, new Point(48, 40), 22, new Scalar(225, 225, 225, 255), -1);
        using (var wrap8u4 = new ImageWrapper(bgra8u.Clone()))
        {
            var res8u4 = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(wrap8u4));
            res8u4.IsSuccess.Should().BeTrue($"{method} CV_8UC4: {res8u4.ErrorMessage}");
            ((IReadOnlyCollection<Dictionary<string, object>>)res8u4.OutputData!["Edges"]).Should().NotBeEmpty();
            using var vis8u4 = res8u4.OutputData["Image"].Should().BeOfType<ImageWrapper>().Subject;
            vis8u4.GetMat().Type().Should().Be(MatType.CV_8UC3);
        }

        // 2. 4 通道 CV_16UC4 (16-bit BGRA)
        using var bgra16u = new Mat();
        bgra8u.ConvertTo(bgra16u, MatType.CV_16UC4, 257.0);
        using (var wrap16u4 = new ImageWrapper(bgra16u))
        {
            var res16u4 = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(wrap16u4));
            res16u4.IsSuccess.Should().BeTrue($"{method} CV_16UC4: {res16u4.ErrorMessage}");
            ((IReadOnlyCollection<Dictionary<string, object>>)res16u4.OutputData!["Edges"]).Should().NotBeEmpty();
            using var vis16u4 = res16u4.OutputData["Image"].Should().BeOfType<ImageWrapper>().Subject;
            vis16u4.GetMat().Type().Should().Be(MatType.CV_8UC3);
        }

        // 3. 单通道 CV_32FC1 ([0, 1] 连续浮点)
        using var gray8u = new Mat();
        Cv2.CvtColor(bgra8u, gray8u, ColorConversionCodes.BGRA2GRAY);
        using var gray32f = new Mat();
        gray8u.ConvertTo(gray32f, MatType.CV_32FC1, 1.0 / 255.0);
        using (var wrap32f1 = new ImageWrapper(gray32f))
        {
            var res32f1 = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(wrap32f1));
            res32f1.IsSuccess.Should().BeTrue($"{method} CV_32FC1: {res32f1.ErrorMessage}");
            ((IReadOnlyCollection<Dictionary<string, object>>)res32f1.OutputData!["Edges"]).Should().NotBeEmpty();
            using var vis32f1 = res32f1.OutputData["Image"].Should().BeOfType<ImageWrapper>().Subject;
            vis32f1.GetMat().Type().Should().Be(MatType.CV_8UC3);
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithNonFiniteFloat32OrUnsupportedLayouts_ShouldFailClosedWithContractCode()
    {
        var op = new Operator("SubpixelContract", OperatorType.SubpixelEdgeDetection, 0, 0);

        using var nanMat = new Mat(32, 32, MatType.CV_32FC1, new Scalar(0.5));
        nanMat.Set(10, 10, float.NaN);
        using (var nanWrap = new ImageWrapper(nanMat.Clone()))
        {
            var nanRes = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(nanWrap));
            nanRes.IsSuccess.Should().BeFalse();
            nanRes.ErrorMessage.Should().Contain("IMAGE_NONFINITE_INPUT");
        }

        using var twoChMat = new Mat(32, 32, MatType.CV_8UC2, new Scalar(40, 200));
        using (var twoChWrap = new ImageWrapper(twoChMat.Clone()))
        {
            var twoChRes = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(twoChWrap));
            twoChRes.IsSuccess.Should().BeFalse();
            twoChRes.ErrorMessage.Should().Contain("IMAGE_CHANNELS_UNSUPPORTED");
        }

        using var float64Mat = new Mat(32, 32, MatType.CV_64FC1, new Scalar(0.5));
        using (var float64Wrap = new ImageWrapper(float64Mat.Clone()))
        {
            var float64Res = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(float64Wrap));
            float64Res.IsSuccess.Should().BeFalse();
            float64Res.ErrorMessage.Should().Contain("IMAGE_DEPTH_UNSUPPORTED");
        }
    }
}
