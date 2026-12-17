using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using ClearVision.Product.Infrastructure.Services;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;
using OpenCvSharp;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
public class DistanceTransformOperatorTests
{
    private readonly DistanceTransformOperator _operator;

    public DistanceTransformOperatorTests()
    {
        _operator = new DistanceTransformOperator(Substitute.For<ILogger<DistanceTransformOperator>>());
    }

    [Fact]
    public void OperatorType_ShouldBeDistanceTransform()
    {
        _operator.OperatorType.Should().Be(OperatorType.DistanceTransform);
    }

    [Fact]
    public async Task ExecuteAsync_WithNullInputs_ShouldReturnFailure()
    {
        var op = new Operator("DistanceTransform", OperatorType.DistanceTransform, 0, 0);
        var result = await _operator.ExecuteAsync(op, null);
        result.IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_WithBinaryCircle_ShouldReturnSuccess()
    {
        var op = new Operator("DistanceTransform", OperatorType.DistanceTransform, 0, 0);
        op.Parameters.Add(TestHelpers.CreateParameter("DistanceType", "Euclidean"));

        using var image = CreateBinaryCircleImage();
        var inputs = TestHelpers.CreateImageInputs(image);

        var result = await _operator.ExecuteAsync(op, inputs);
        result.IsSuccess.Should().BeTrue();
        result.OutputData.Should().ContainKey("DistanceMap");
        result.OutputData.Should().ContainKey("MaxDistance");
        result.OutputData.Should().ContainKey("MaxLocation");

        var maxLocation = result.OutputData!["MaxLocation"].Should().BeOfType<Position>().Subject;
        PortRuntimeValueValidator.IsRuntimeValueCompatible(PortDataType.Point, maxLocation, out var reason)
            .Should().BeTrue(reason);
    }

    [Fact]
    public async Task ExecuteAsync_WithDifferentDistanceTypes_ShouldWork()
    {
        var distanceTypes = new[] { "Euclidean", "Manhattan", "Chessboard" };

        foreach (var distType in distanceTypes)
        {
            var op = new Operator($"DistanceTransform_{distType}", OperatorType.DistanceTransform, 0, 0);
            op.Parameters.Add(TestHelpers.CreateParameter("DistanceType", distType));

            using var image = CreateBinaryCircleImage();
            var inputs = TestHelpers.CreateImageInputs(image);

            var result = await _operator.ExecuteAsync(op, inputs);
            result.IsSuccess.Should().BeTrue($"Distance type {distType} should work");
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithSignedDistance_ShouldReturnSuccess()
    {
        var op = new Operator("DistanceTransform", OperatorType.DistanceTransform, 0, 0);
        op.Parameters.Add(TestHelpers.CreateParameter("Signed", true));

        using var image = CreateBinaryCircleImage();
        var inputs = TestHelpers.CreateImageInputs(image);

        var result = await _operator.ExecuteAsync(op, inputs);
        result.IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task ExecuteAsync_WithRectangle_ShouldCalculateCorrectMaxDistance()
    {
        var op = new Operator("DistanceTransform", OperatorType.DistanceTransform, 0, 0);
        op.Parameters.Add(TestHelpers.CreateParameter("Threshold", 127.0));

        using var image = CreateBinaryRectangleImage();
        var inputs = TestHelpers.CreateImageInputs(image);

        var result = await _operator.ExecuteAsync(op, inputs);
        result.IsSuccess.Should().BeTrue();

        var maxDistance = result.OutputData!["MaxDistance"];
        maxDistance.Should().NotBeNull();
    }

    [Fact]
    public async Task ExecuteAsync_WithNormalize_ShouldReturnNormalizedImage()
    {
        var op = new Operator("DistanceTransform", OperatorType.DistanceTransform, 0, 0);
        op.Parameters.Add(TestHelpers.CreateParameter("Normalize", true));

        using var image = CreateBinaryCircleImage();
        var inputs = TestHelpers.CreateImageInputs(image);

        var result = await _operator.ExecuteAsync(op, inputs);
        result.IsSuccess.Should().BeTrue();
        result.OutputData.Should().ContainKey("Image");
    }

    [Fact]
    public void ValidateParameters_WithValidMaskSize_ShouldBeValid()
    {
        var op = new Operator("DistanceTransform", OperatorType.DistanceTransform, 0, 0);
        op.Parameters.Add(TestHelpers.CreateParameter("MaskSize", 3));

        _operator.ValidateParameters(op).IsValid.Should().BeTrue();
    }

    [Fact]
    public void ValidateParameters_WithInvalidMaskSize_ShouldBeInvalid()
    {
        var op = new Operator("DistanceTransform", OperatorType.DistanceTransform, 0, 0);
        op.Parameters.Add(TestHelpers.CreateParameter("MaskSize", 7)); // 不在支持的值(3,5)中

        _operator.ValidateParameters(op).IsValid.Should().BeFalse();
    }

    [Fact]
    public void ValidateParameters_WithInvalidThreshold_ShouldBeInvalid()
    {
        var op = new Operator("DistanceTransform", OperatorType.DistanceTransform, 0, 0);
        op.Parameters.Add(TestHelpers.CreateParameter("Threshold", 300.0)); // 超出范围

        _operator.ValidateParameters(op).IsValid.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_With16U32FAndBgraInputs_ShouldThresholdTo8UMaskAndEmitPointCompatiblePosition()
    {
        // 1. CV_16UC1 with nominal [0, 65535] square (radius ~ 20 px)
        using var mat16U = new Mat(100, 100, MatType.CV_16UC1, Scalar.All(0));
        Cv2.Rectangle(mat16U, new Rect(30, 30, 41, 41), Scalar.All(65535), -1);
        using var img16U = new ImageWrapper(mat16U.Clone());

        // 2. CV_32FC1 in standard [0.0, 1.0] unit float domain
        using var mat32FUnit = new Mat(100, 100, MatType.CV_32FC1, Scalar.All(0.0));
        Cv2.Rectangle(mat32FUnit, new Rect(30, 30, 41, 41), Scalar.All(1.0), -1);
        using var img32FUnit = new ImageWrapper(mat32FUnit.Clone());

        // 3. CV_16UC4 BGRA 4-channel high-depth image
        using var mat16UBgra = new Mat(100, 100, MatType.CV_16UC4, new Scalar(0, 0, 0, 65535));
        Cv2.Rectangle(mat16UBgra, new Rect(30, 30, 41, 41), new Scalar(65535, 65535, 65535, 65535), -1);
        using var img16UBgra = new ImageWrapper(mat16UBgra.Clone());

        foreach (var candidate in new[] { img16U, img32FUnit, img16UBgra })
        {
            var op = new Operator("DistanceTransform_HighDepth", OperatorType.DistanceTransform, 0, 0);
            op.Parameters.Add(TestHelpers.CreateParameter("Threshold", 127.0));
            op.Parameters.Add(TestHelpers.CreateParameter("Signed", true));

            var res = await _operator.ExecuteAsync(op, new Dictionary<string, object> { ["Image"] = candidate.AddRef() });
            res.IsSuccess.Should().BeTrue(res.ErrorMessage);

            using var visWrapper = res.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
            using var distWrapper = res.OutputData["DistanceMap"].Should().BeOfType<ImageWrapper>().Subject;

            visWrapper.MatReadOnly.Type().Should().Be(MatType.CV_8UC3);
            distWrapper.MatReadOnly.Type().Should().Be(MatType.CV_32FC1);
            Cv2.CheckRange(distWrapper.MatReadOnly, quiet: true).Should().BeTrue();

            var maxDist = Convert.ToDouble(res.OutputData["MaxDistance"]);
            maxDist.Should().BeInRange(19.5, 22.0);

            var maxLocation = res.OutputData["MaxLocation"].Should().BeOfType<Position>().Subject;
            maxLocation.X.Should().BeInRange(49.0, 51.0);
            maxLocation.Y.Should().BeInRange(49.0, 51.0);
            PortRuntimeValueValidator.IsRuntimeValueCompatible(PortDataType.Point, maxLocation, out var reason)
                .Should().BeTrue(reason);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteAsync_WithConstantAllBlackAndAllWhiteImages_ShouldNeverEmitFltMaxOrNonFiniteValues(bool signed)
    {
        var op = new Operator("DistanceTransform_Extreme", OperatorType.DistanceTransform, 0, 0);
        op.Parameters.Add(TestHelpers.CreateParameter("Signed", signed));
        op.Parameters.Add(TestHelpers.CreateParameter("Threshold", 127.0));

        // 1. Constant all-black CV_8UC1 -> AllBackground (all 0.0f, even when Signed=true!)
        using var allBlack = new Mat(60, 80, MatType.CV_8UC1, Scalar.All(0));
        using var blackWrapper = new ImageWrapper(allBlack.Clone());
        var blackRes = await _operator.ExecuteAsync(op, new Dictionary<string, object> { ["Image"] = blackWrapper.AddRef() });
        blackRes.IsSuccess.Should().BeTrue(blackRes.ErrorMessage);

        using (var visBlack = blackRes.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject)
        using (var mapBlack = blackRes.OutputData["DistanceMap"].Should().BeOfType<ImageWrapper>().Subject)
        {
            Cv2.CheckRange(mapBlack.MatReadOnly, quiet: true).Should().BeTrue();
            Convert.ToDouble(blackRes.OutputData["MaxDistance"]).Should().Be(0.0);
            Convert.ToDouble(blackRes.OutputData["MinDistance"]).Should().Be(0.0);
            blackRes.OutputData["MaskOccupancy"].Should().Be("AllBackground");
        }

        // 2. Constant all-white CV_16UC1 (65535) and CV_32FC1 (1.0f) -> must stay AllForeground (NOT invert to AllBackground!)
        //    and produce bounded finite distance == hypot(80, 60) == 100.0 (never ~3.4e38 FLT_MAX!)
        using var allWhite16U = new Mat(60, 80, MatType.CV_16UC1, Scalar.All(65535));
        using var allWhite32F = new Mat(60, 80, MatType.CV_32FC1, Scalar.All(1.0));
        using var white16Wrapper = new ImageWrapper(allWhite16U.Clone());
        using var white32Wrapper = new ImageWrapper(allWhite32F.Clone());

        foreach (var whiteCandidate in new[] { white16Wrapper, white32Wrapper })
        {
            var whiteRes = await _operator.ExecuteAsync(op, new Dictionary<string, object> { ["Image"] = whiteCandidate.AddRef() });
            whiteRes.IsSuccess.Should().BeTrue(whiteRes.ErrorMessage);

            using var visWhite = whiteRes.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
            using var mapWhite = whiteRes.OutputData["DistanceMap"].Should().BeOfType<ImageWrapper>().Subject;

            Cv2.CheckRange(mapWhite.MatReadOnly, quiet: true).Should().BeTrue();
            whiteRes.OutputData["MaskOccupancy"].Should().Be("AllForeground");
            whiteRes.OutputData["HasZeroReference"].Should().Be(false);

            var maxDist = Convert.ToDouble(whiteRes.OutputData["MaxDistance"]);
            var minDist = Convert.ToDouble(whiteRes.OutputData["MinDistance"]);
            double.IsFinite(maxDist).Should().BeTrue();
            double.IsFinite(minDist).Should().BeTrue();
            maxDist.Should().BeApproximately(100.0, 1e-3);
            minDist.Should().BeApproximately(100.0, 1e-3);
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithNonFiniteFloatInputOrUnsupportedParameters_ShouldFailClosed()
    {
        using var nanMat = new Mat(32, 32, MatType.CV_32FC1, Scalar.All(0.5));
        nanMat.Set(16, 16, float.NaN);
        using var nanWrapper = new ImageWrapper(nanMat.Clone());

        var defaultOp = new Operator("DistanceTransform_NaN", OperatorType.DistanceTransform, 0, 0);
        var nanRes = await _operator.ExecuteAsync(defaultOp, new Dictionary<string, object> { ["Image"] = nanWrapper.AddRef() });
        nanRes.IsSuccess.Should().BeFalse();

        using var validCircle = CreateBinaryCircleImage();

        var badMaskOp = new Operator("DistanceTransform_BadMask", OperatorType.DistanceTransform, 0, 0);
        badMaskOp.Parameters.Add(TestHelpers.CreateParameter("MaskSize", 4));
        var badMaskRes = await _operator.ExecuteAsync(badMaskOp, new Dictionary<string, object> { ["Image"] = validCircle.AddRef() });
        badMaskRes.IsSuccess.Should().BeFalse();

        var badDistOp = new Operator("DistanceTransform_L12", OperatorType.DistanceTransform, 0, 0);
        badDistOp.Parameters.Add(TestHelpers.CreateParameter("DistanceType", "L12"));
        var badDistRes = await _operator.ExecuteAsync(badDistOp, new Dictionary<string, object> { ["Image"] = validCircle.AddRef() });
        badDistRes.IsSuccess.Should().BeFalse();
    }

    private static ImageWrapper CreateBinaryCircleImage()
    {
        var mat = new Mat(400, 400, MatType.CV_8UC3, Scalar.Black);
        Cv2.Circle(mat, new Point(200, 200), 100, Scalar.White, -1);
        return new ImageWrapper(mat);
    }

    private static ImageWrapper CreateBinaryRectangleImage()
    {
        var mat = new Mat(400, 400, MatType.CV_8UC3, Scalar.Black);
        Cv2.Rectangle(mat, new Rect(100, 100, 200, 200), Scalar.White, -1);
        return new ImageWrapper(mat);
    }
}
