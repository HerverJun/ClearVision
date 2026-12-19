// RoiManagerOperatorTests.cs
// RoiManagerOperatorTests测试
// 作者：蘅芜君

using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Infrastructure.Calibration;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
public class RoiManagerOperatorTests
{
    private readonly RoiManagerOperator _operator;
    private readonly Guid _imagePortId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private readonly Guid _maskPortId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private readonly Guid _spatialContextPortId = Guid.Parse("33333333-3333-3333-3333-333333333333");

    public RoiManagerOperatorTests()
    {
        var logger = Substitute.For<ILogger<RoiManagerOperator>>();
        _operator = new RoiManagerOperator(logger);
    }

    [Fact]
    public void OperatorType_ShouldBeRoiManager()
    {
        _operator.OperatorType.Should().Be(OperatorType.RoiManager);
    }

    [Fact]
    public async Task ExecuteAsync_WithNullInputs_ShouldReturnFailure()
    {
        var op = new Operator("测试", OperatorType.RoiManager, 0, 0);
        var result = await _operator.ExecuteAsync(op, null);
        result.IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_WithEmptyInputs_ShouldReturnFailure()
    {
        var op = new Operator("测试", OperatorType.RoiManager, 0, 0);
        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>());
        result.IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_RectangleCrop_ShouldEmitLocalToFullSpatialContext()
    {
        using var image = TestHelpers.CreateTestImage(width: 10, height: 8);
        var op = CreateOperator("Rectangle", "Crop");
        AddParameter(op, "X", 3);
        AddParameter(op, "Y", 2);
        AddParameter(op, "Width", 4);
        AddParameter(op, "Height", 3);

        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        try
        {
            result.IsSuccess.Should().BeTrue(result.ErrorMessage);
            var output = Assert.IsType<ImageWrapper>(result.OutputData!["Image"]);
            output.Width.Should().Be(4);
            output.Height.Should().Be(3);

            var context = Assert.IsType<SpatialContextV1>(result.OutputData[RoiManagerOperator.SpatialContextOutputKey]);
            context.Binding.SourceOperatorId.Should().Be(op.Id);
            context.Binding.OutputPortId.Should().Be(_imagePortId);
            context.Binding.OutputName.Should().Be("Image");
            context.CurrentFrame.Kind.Should().Be(SpatialFrameKindV1.RoiLocal);
            context.CurrentFrame.ParentFrameId.Should().Be("image.full");

            context.TryResolveTransform(context.CurrentFrame, FrameRefV1.ImageFull(), out var localToFull, out var error)
                .Should().BeTrue(error);
            localToFull.TryApply(0, 0, out var x0, out var y0, out error).Should().BeTrue(error);
            localToFull.TryApply(4, 3, out var x1, out var y1, out error).Should().BeTrue(error);
            x0.Should().BeApproximately(3, 1e-12);
            y0.Should().BeApproximately(2, 1e-12);
            x1.Should().BeApproximately(7, 1e-12);
            y1.Should().BeApproximately(5, 1e-12);

            var mask = Assert.IsType<ImageWrapper>(result.OutputData["Mask"]);
            mask.Width.Should().Be(10);
            mask.Height.Should().Be(8);

            var maskContext = Assert.IsType<SpatialContextV1>(result.OutputData[RoiManagerOperator.MaskSpatialContextOutputKey]);
            maskContext.CurrentFrame.Should().Be(FrameRefV1.ImageFull());
            maskContext.Binding.OutputPortId.Should().Be(_maskPortId);
        }
        finally
        {
            DisposeOutputImages(result.OutputData);
        }
    }

    [Fact]
    public async Task ExecuteAsync_CircleCrop_ShouldUseClampedBoundingRectangleOffset()
    {
        using var image = TestHelpers.CreateTestImage(width: 10, height: 10);
        var op = CreateOperator("Circle", "Crop");
        AddParameter(op, "CenterX", 8);
        AddParameter(op, "CenterY", 8);
        AddParameter(op, "Radius", 3);

        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        try
        {
            result.IsSuccess.Should().BeTrue(result.ErrorMessage);
            var output = Assert.IsType<ImageWrapper>(result.OutputData!["Image"]);
            output.Width.Should().Be(5);
            output.Height.Should().Be(5);

            var context = Assert.IsType<SpatialContextV1>(result.OutputData[RoiManagerOperator.SpatialContextOutputKey]);
            context.TryResolveTransform(context.CurrentFrame, FrameRefV1.ImageFull(), out var localToFull, out var error)
                .Should().BeTrue(error);
            localToFull.TryApply(0, 0, out var x, out var y, out error).Should().BeTrue(error);
            x.Should().BeApproximately(5, 1e-12);
            y.Should().BeApproximately(5, 1e-12);
        }
        finally
        {
            DisposeOutputImages(result.OutputData);
        }
    }

    [Fact]
    public async Task ExecuteAsync_CircleCrop_ShouldIgnoreRectangleParamsAndClampIntersectingCircle()
    {
        using var image = TestHelpers.CreateTestImage(width: 10, height: 10);
        var op = CreateOperator("Circle", "Crop");
        AddParameter(op, "X", 1000);
        AddParameter(op, "Y", 1000);
        AddParameter(op, "Width", 5);
        AddParameter(op, "Height", 5);
        AddParameter(op, "CenterX", -2);
        AddParameter(op, "CenterY", 5);
        AddParameter(op, "Radius", 5);

        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        try
        {
            result.IsSuccess.Should().BeTrue(result.ErrorMessage);
            var output = Assert.IsType<ImageWrapper>(result.OutputData!["Image"]);
            output.Width.Should().Be(3);
            output.Height.Should().Be(10);

            var context = Assert.IsType<SpatialContextV1>(result.OutputData[RoiManagerOperator.SpatialContextOutputKey]);
            context.TryResolveTransform(context.CurrentFrame, FrameRefV1.ImageFull(), out var localToFull, out var error)
                .Should().BeTrue(error);
            localToFull.TryApply(0, 0, out var x, out var y, out error).Should().BeTrue(error);
            x.Should().BeApproximately(0, 1e-12);
            y.Should().BeApproximately(0, 1e-12);
        }
        finally
        {
            DisposeOutputImages(result.OutputData);
        }
    }

    [Fact]
    public async Task ExecuteAsync_PolygonCrop_ShouldUseClampedBoundingRectangleOffset()
    {
        using var image = TestHelpers.CreateTestImage(width: 12, height: 10);
        var op = CreateOperator("Polygon", "Crop");
        AddParameter(op, "PolygonPoints", "[[2,3],[7,3],[7,8],[2,8]]", "string");

        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        try
        {
            result.IsSuccess.Should().BeTrue(result.ErrorMessage);
            var output = Assert.IsType<ImageWrapper>(result.OutputData!["Image"]);
            output.Width.Should().Be(5);
            output.Height.Should().Be(5);

            var context = Assert.IsType<SpatialContextV1>(result.OutputData[RoiManagerOperator.SpatialContextOutputKey]);
            context.TryResolveTransform(context.CurrentFrame, FrameRefV1.ImageFull(), out var localToFull, out var error)
                .Should().BeTrue(error);
            localToFull.TryApply(0, 0, out var x, out var y, out error).Should().BeTrue(error);
            x.Should().BeApproximately(2, 1e-12);
            y.Should().BeApproximately(3, 1e-12);
        }
        finally
        {
            DisposeOutputImages(result.OutputData);
        }
    }

    [Fact]
    public async Task ExecuteAsync_PolygonCrop_WithInvalidPoints_ShouldFallbackToImageBounds()
    {
        using var image = TestHelpers.CreateTestImage(width: 10, height: 8);
        var op = CreateOperator("Polygon", "Crop");
        AddParameter(op, "X", 1000);
        AddParameter(op, "Y", 1000);
        AddParameter(op, "Width", 5);
        AddParameter(op, "Height", 5);
        AddParameter(op, "PolygonPoints", "[]", "string");

        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        try
        {
            result.IsSuccess.Should().BeTrue(result.ErrorMessage);
            var output = Assert.IsType<ImageWrapper>(result.OutputData!["Image"]);
            output.Width.Should().Be(10);
            output.Height.Should().Be(8);

            var context = Assert.IsType<SpatialContextV1>(result.OutputData[RoiManagerOperator.SpatialContextOutputKey]);
            context.TryResolveTransform(context.CurrentFrame, FrameRefV1.ImageFull(), out var localToFull, out var error)
                .Should().BeTrue(error);
            localToFull.TryApply(0, 0, out var x, out var y, out error).Should().BeTrue(error);
            x.Should().BeApproximately(0, 1e-12);
            y.Should().BeApproximately(0, 1e-12);
        }
        finally
        {
            DisposeOutputImages(result.OutputData);
        }
    }

    [Fact]
    public async Task ExecuteAsync_MaskOperation_ShouldKeepInputFrameWithoutCropTranslation()
    {
        using var image = TestHelpers.CreateTestImage(width: 10, height: 8);
        var op = CreateOperator("Rectangle", "Mask");
        AddParameter(op, "X", 3);
        AddParameter(op, "Y", 2);
        AddParameter(op, "Width", 4);
        AddParameter(op, "Height", 3);

        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        try
        {
            result.IsSuccess.Should().BeTrue(result.ErrorMessage);
            var output = Assert.IsType<ImageWrapper>(result.OutputData!["Image"]);
            output.Width.Should().Be(10);
            output.Height.Should().Be(8);

            var context = Assert.IsType<SpatialContextV1>(result.OutputData[RoiManagerOperator.SpatialContextOutputKey]);
            context.CurrentFrame.Should().Be(FrameRefV1.ImageFull());
            context.TryResolveTransform(context.CurrentFrame, FrameRefV1.ImageFull(), out var identity, out var error)
                .Should().BeTrue(error);
            identity.TryApply(0, 0, out var x, out var y, out error).Should().BeTrue(error);
            x.Should().BeApproximately(0, 1e-12);
            y.Should().BeApproximately(0, 1e-12);

            var maskContext = Assert.IsType<SpatialContextV1>(result.OutputData[RoiManagerOperator.MaskSpatialContextOutputKey]);
            maskContext.CurrentFrame.Should().Be(FrameRefV1.ImageFull());
        }
        finally
        {
            DisposeOutputImages(result.OutputData);
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithUpstreamJsonSpatialContext_ShouldComposeMultiLevelCropToFullImage()
    {
        var firstContext = new SpatialContextV1(
            new FrameRefV1("roi.local.upstream.image", SpatialFrameKindV1.RoiLocal, SpatialUnitV1.Pixel, "image.full"),
            [
                SpatialTransform2DV1.Identity(FrameRefV1.ImageFull()),
                new SpatialTransform2DV1(
                    new FrameRefV1("roi.local.upstream.image", SpatialFrameKindV1.RoiLocal, SpatialUnitV1.Pixel, "image.full"),
                    FrameRefV1.ImageFull(),
                    [
                        [1, 0, 2],
                        [0, 1, 1],
                        [0, 0, 1]
                    ])
            ]);
        var serializedContext = JsonSerializer.SerializeToElement(firstContext, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        using var image = TestHelpers.CreateTestImage(width: 6, height: 6);
        var op = CreateOperator("Rectangle", "Crop");
        AddParameter(op, "X", 3);
        AddParameter(op, "Y", 2);
        AddParameter(op, "Width", 2);
        AddParameter(op, "Height", 2);
        var inputs = TestHelpers.CreateImageInputs(image);
        inputs[RoiManagerOperator.SpatialContextOutputKey] = serializedContext;

        var result = await _operator.ExecuteAsync(op, inputs);

        try
        {
            result.IsSuccess.Should().BeTrue(result.ErrorMessage);
            var context = Assert.IsType<SpatialContextV1>(result.OutputData![RoiManagerOperator.SpatialContextOutputKey]);
            context.TryResolveTransform(context.CurrentFrame, FrameRefV1.ImageFull(), out var localToFull, out var error)
                .Should().BeTrue(error);

            localToFull.TryApply(0, 0, out var x0, out var y0, out error).Should().BeTrue(error);
            localToFull.TryApply(2, 2, out var x1, out var y1, out error).Should().BeTrue(error);
            x0.Should().BeApproximately(5, 1e-12);
            y0.Should().BeApproximately(3, 1e-12);
            x1.Should().BeApproximately(7, 1e-12);
            y1.Should().BeApproximately(5, 1e-12);
        }
        finally
        {
            DisposeOutputImages(result.OutputData);
        }
    }

    private Operator CreateOperator(string shape, string operation)
    {
        var op = new Operator("ROI", OperatorType.RoiManager, 0, 0);
        op.LoadOutputPort(_imagePortId, "Image", PortDataType.Image);
        op.LoadOutputPort(_maskPortId, "Mask", PortDataType.Image);
        op.LoadOutputPort(_spatialContextPortId, "SpatialContext", PortDataType.Any);
        AddParameter(op, "Shape", shape, "string");
        AddParameter(op, "Operation", operation, "string");
        return op;
    }

    private static void AddParameter(Operator op, string name, object value, string dataType = "int")
    {
        op.AddParameter(TestHelpers.CreateParameter(name, value, dataType));
    }

    private static void DisposeOutputImages(Dictionary<string, object>? outputData)
    {
        if (outputData == null)
        {
            return;
        }

        foreach (var wrapper in outputData.Values.OfType<ImageWrapper>())
        {
            wrapper.Dispose();
        }
    }

    [Theory]
    [InlineData("CV_8U", 1, "Crop")]
    [InlineData("CV_8U", 3, "Mask")]
    [InlineData("CV_8U", 4, "Crop")]
    [InlineData("CV_16U", 1, "Crop")]
    [InlineData("CV_16U", 3, "Crop")]
    [InlineData("CV_16U", 4, "Mask")]
    [InlineData("CV_32F", 1, "Crop")]
    [InlineData("CV_32F", 3, "Mask")]
    [InlineData("CV_32F", 4, "Crop")]
    public async Task ExecuteAsync_AllAdmittedBitDepthsAndChannels_ShouldPreserveDepthChannelsExactValuesAndOwnedBuffer(
        string depthName,
        int channels,
        string operation)
    {
        var depth = depthName switch
        {
            "CV_8U" => OpenCvSharp.MatType.CV_8U,
            "CV_16U" => OpenCvSharp.MatType.CV_16U,
            _ => OpenCvSharp.MatType.CV_32F
        };
        var matType = OpenCvSharp.MatType.MakeType(depth, channels);
        var fillScalar = depthName switch
        {
            "CV_8U" => new OpenCvSharp.Scalar(42, 128, 210, 255),
            "CV_16U" => new OpenCvSharp.Scalar(12345, 34567, 54321, 65000),
            _ => new OpenCvSharp.Scalar(-12.75, 0.625, 48.25, 1.0)
        };

        using var inputWrapper = new ImageWrapper(new OpenCvSharp.Mat(16, 20, matType, fillScalar));
        var op = CreateOperator("Circle", operation);
        AddParameter(op, "CenterX", 10);
        AddParameter(op, "CenterY", 8);
        AddParameter(op, "Radius", 4);
        // 污染非激活形状参数以验证执行期物理隔离
        AddParameter(op, "Width", -50);
        AddParameter(op, "PolygonPoints", "{broken", "string");

        var result = await _operator.ExecuteAsync(
            op,
            new Dictionary<string, object> { ["Image"] = inputWrapper.AddRef() });

        try
        {
            result.IsSuccess.Should().BeTrue(result.ErrorMessage);
            var outImage = Assert.IsType<ImageWrapper>(result.OutputData!["Image"]);
            var outMask = Assert.IsType<ImageWrapper>(result.OutputData["Mask"]);

            outImage.MatReadOnly.Type().Should().Be(matType);
            outImage.MatReadOnly.IsSubmatrix().Should().BeFalse();
            outMask.MatReadOnly.Type().Should().Be(OpenCvSharp.MatType.CV_8UC1);
            outMask.Width.Should().Be(20);
            outMask.Height.Should().Be(16);

            if (operation == "Crop")
            {
                outImage.Width.Should().Be(8);
                outImage.Height.Should().Be(8);
            }
            else
            {
                outImage.Width.Should().Be(20);
                outImage.Height.Should().Be(16);
            }

            // 验证圆心处保留精确源像素，圆外角点置零
            var insideRow = operation == "Crop" ? 4 : 8;
            var insideCol = operation == "Crop" ? 4 : 10;
            if (depthName == "CV_16U" && channels == 1)
            {
                outImage.MatReadOnly.At<ushort>(insideRow, insideCol).Should().Be(12345);
                outImage.MatReadOnly.At<ushort>(0, 0).Should().Be(0);
            }
            else if (depthName == "CV_32F" && channels == 1)
            {
                outImage.MatReadOnly.At<float>(insideRow, insideCol).Should().BeApproximately(-12.75f, 1e-6f);
                outImage.MatReadOnly.At<float>(0, 0).Should().Be(0.0f);
            }
        }
        finally
        {
            DisposeOutputImages(result.OutputData);
        }
    }

    [Theory]
    [InlineData("Image", float.NaN)]
    [InlineData("image", float.PositiveInfinity)]
    public async Task ExecuteAsync_Cv32FWithNonFiniteValues_ShouldFailClosedAcrossCanonicalAndLowercaseImageKey(
        string inputKey,
        float nonFiniteValue)
    {
        var mat = new OpenCvSharp.Mat(12, 12, OpenCvSharp.MatType.CV_32FC1, OpenCvSharp.Scalar.All(1.0));
        mat.Set(5, 5, nonFiniteValue);
        using var wrapper = new ImageWrapper(mat);

        var op = CreateOperator("Rectangle", "Crop");
        AddParameter(op, "X", 0);
        AddParameter(op, "Y", 0);
        AddParameter(op, "Width", 8);
        AddParameter(op, "Height", 8);

        var inputs = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            [inputKey] = wrapper.AddRef()
        };

        var result = await _operator.ExecuteAsync(op, inputs);
        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain(RoiManagerCore.FailureCodeNonFiniteInput);
    }

    [Fact]
    public async Task ExecuteAsync_LowercaseImageKey_WithUnsupportedDepthOrTwoChannels_ShouldBeRejectedByContractGate()
    {
        using var mat64Wrapper = new ImageWrapper(
            new OpenCvSharp.Mat(10, 10, OpenCvSharp.MatType.CV_64FC1, OpenCvSharp.Scalar.All(0.5)));
        var op = CreateOperator("Rectangle", "Crop");
        AddParameter(op, "X", 1);
        AddParameter(op, "Y", 1);
        AddParameter(op, "Width", 4);
        AddParameter(op, "Height", 4);

        var depthResult = await _operator.ExecuteAsync(
            op,
            new Dictionary<string, object>(StringComparer.Ordinal) { ["image"] = mat64Wrapper.AddRef() });
        depthResult.IsSuccess.Should().BeFalse();
        depthResult.ErrorMessage.Should().Contain(RoiManagerCore.FailureCodeDepthUnsupported);

        using var matC2Wrapper = new ImageWrapper(
            new OpenCvSharp.Mat(10, 10, OpenCvSharp.MatType.CV_16UC2, OpenCvSharp.Scalar.All(100)));
        var chResult = await _operator.ExecuteAsync(
            op,
            new Dictionary<string, object>(StringComparer.Ordinal) { ["image"] = matC2Wrapper.AddRef() });
        chResult.IsSuccess.Should().BeFalse();
        chResult.ErrorMessage.Should().Contain(RoiManagerCore.FailureCodeChannelsUnsupported);
    }

    [Theory]
    [InlineData("{invalid-json")]
    [InlineData("[[1,1],[8,8]]")]
    [InlineData("[[1,1],[5,5],[9,9]]")]
    [InlineData("[[1,1],[\"NaN\",5],[9,2]]")]
    [InlineData("[[40,40],[80,40],[80,80]]")]
    public async Task ExecuteAsync_PolygonWithMalformedDegenerateOrDisjointVertices_ShouldFailClosedWithoutFullImageFallback(
        string invalidOrDisjointPolygon)
    {
        using var image = TestHelpers.CreateTestImage(width: 20, height: 20);
        var op = CreateOperator("Polygon", "Crop");
        AddParameter(op, "PolygonPoints", invalidOrDisjointPolygon, "string");

        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));
        result.IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_LargeRadiusCircleAndHugeCoordinatePolygon_ShouldRasterizeSafelyWithoutFixedPointOverflow()
    {
        // 1. 超大半径圆（CenterX=-50000, CenterY=50, Radius=50050）弧线穿过 200×100 CV_16UC1 图像
        using var circleSrc = new ImageWrapper(
            new OpenCvSharp.Mat(100, 200, OpenCvSharp.MatType.CV_16UC1, new OpenCvSharp.Scalar(40000)));
        var circleOp = CreateOperator("Circle", "Crop");
        AddParameter(circleOp, "CenterX", -50000);
        AddParameter(circleOp, "CenterY", 50);
        AddParameter(circleOp, "Radius", 50050);

        var circleRes = await _operator.ExecuteAsync(
            circleOp,
            new Dictionary<string, object> { ["Image"] = circleSrc.AddRef() });
        try
        {
            circleRes.IsSuccess.Should().BeTrue(circleRes.ErrorMessage);
            var outCircleImg = Assert.IsType<ImageWrapper>(circleRes.OutputData!["Image"]);
            outCircleImg.Width.Should().Be(50);
            outCircleImg.Height.Should().Be(100);
            outCircleImg.MatReadOnly.Type().Should().Be(OpenCvSharp.MatType.CV_16UC1);
            outCircleImg.MatReadOnly.At<ushort>(50, 49).Should().Be(40000);
            outCircleImg.MatReadOnly.At<ushort>(0, 0).Should().Be(40000);
        }
        finally
        {
            DisposeOutputImages(circleRes.OutputData);
        }

        // 2. 大坐标多边形（±50000）穿过 200×100 CV_32FC1 图像
        using var polySrc = new ImageWrapper(
            new OpenCvSharp.Mat(100, 200, OpenCvSharp.MatType.CV_32FC1, new OpenCvSharp.Scalar(3.25)));
        var polyOp = CreateOperator("Polygon", "Crop");
        AddParameter(polyOp, "PolygonPoints", "[[-50000,20],[50000,20],[50000,80],[-50000,80]]", "string");

        var polyRes = await _operator.ExecuteAsync(
            polyOp,
            new Dictionary<string, object> { ["Image"] = polySrc.AddRef() });
        try
        {
            polyRes.IsSuccess.Should().BeTrue(polyRes.ErrorMessage);
            var outPolyImg = Assert.IsType<ImageWrapper>(polyRes.OutputData!["Image"]);
            outPolyImg.Width.Should().Be(200);
            outPolyImg.Height.Should().Be(60);
            outPolyImg.MatReadOnly.Type().Should().Be(OpenCvSharp.MatType.CV_32FC1);
            outPolyImg.MatReadOnly.At<float>(30, 100).Should().BeApproximately(3.25f, 1e-6f);

            var context = Assert.IsType<SpatialContextV1>(polyRes.OutputData[RoiManagerOperator.SpatialContextOutputKey]);
            context.TryResolveTransform(context.CurrentFrame, FrameRefV1.ImageFull(), out var localToFull, out var err)
                .Should().BeTrue(err);
            localToFull.TryApply(0, 0, out var fx, out var fy, out err).Should().BeTrue(err);
            fx.Should().BeApproximately(0, 1e-12);
            fy.Should().BeApproximately(20, 1e-12);
        }
        finally
        {
            DisposeOutputImages(polyRes.OutputData);
        }
    }

    [Fact]
    public async Task ExecuteAsync_PolygonMask_ManagedLargeCanvasFallback_ShouldMatchNativeFillPolyInclusively()
    {
        // 1. 跨路径像素级等价校验：正方形、45 度斜边三角形、菱形与凹 L 形多边形下纯托管光栅化须与 Cv2.FillPoly 完全一致
        var testPolygons = new[]
        {
            new[] { new RoiManagerIntPoint(10, 10), new RoiManagerIntPoint(20, 10), new RoiManagerIntPoint(20, 20), new RoiManagerIntPoint(10, 20) },
            new[] { new RoiManagerIntPoint(6, 6), new RoiManagerIntPoint(22, 6), new RoiManagerIntPoint(22, 22) },
            new[] { new RoiManagerIntPoint(15, 5), new RoiManagerIntPoint(25, 15), new RoiManagerIntPoint(15, 25), new RoiManagerIntPoint(5, 15) },
            new[] { new RoiManagerIntPoint(4, 4), new RoiManagerIntPoint(20, 4), new RoiManagerIntPoint(20, 11), new RoiManagerIntPoint(11, 11), new RoiManagerIntPoint(11, 20), new RoiManagerIntPoint(4, 20) }
        };

        foreach (var poly in testPolygons)
        {
            using var nativeMask = new OpenCvSharp.Mat(32, 32, OpenCvSharp.MatType.CV_8UC1, OpenCvSharp.Scalar.All(0));
            var cvPts = poly.Select(p => new OpenCvSharp.Point(p.X, p.Y)).ToArray();
            OpenCvSharp.Cv2.FillPoly(nativeMask, [cvPts], OpenCvSharp.Scalar.All(255));

            var managedMask = new byte[32 * 32];
            RoiManagerCore.RasterizePolygonMask(managedMask, 32, 32, 32, poly);

            for (var y = 0; y < 32; y++)
            {
                for (var x = 0; x < 32; x++)
                {
                    managedMask[(y * 32) + x].Should().Be(
                        nativeMask.At<byte>(y, x),
                        $"managed fallback pixel ({x},{y}) must match Cv2.FillPoly");
                }
            }
        }

        // 2. 端到端对比 64×32（走原生 Cv2.FillPoly）与 16400×32（走纯托管回退路径）下的 Polygon Mask 输出：第 20 行与第 20 列必须保留
        const string squareJson = "[[10,10],[20,10],[20,20],[10,20]]";
        var maskOp = CreateOperator("Polygon", "Mask");
        AddParameter(maskOp, "PolygonPoints", squareJson, "string");

        using var smallSrc = new ImageWrapper(
            new OpenCvSharp.Mat(32, 64, OpenCvSharp.MatType.CV_8UC1, new OpenCvSharp.Scalar(180)));
        using var largeSrc = new ImageWrapper(
            new OpenCvSharp.Mat(32, 16400, OpenCvSharp.MatType.CV_8UC1, new OpenCvSharp.Scalar(180)));

        var smallRes = await _operator.ExecuteAsync(maskOp, new Dictionary<string, object> { ["Image"] = smallSrc.AddRef() });
        var largeRes = await _operator.ExecuteAsync(maskOp, new Dictionary<string, object> { ["Image"] = largeSrc.AddRef() });
        try
        {
            smallRes.IsSuccess.Should().BeTrue(smallRes.ErrorMessage);
            largeRes.IsSuccess.Should().BeTrue(largeRes.ErrorMessage);

            var smallOutImg = Assert.IsType<ImageWrapper>(smallRes.OutputData!["Image"]).MatReadOnly;
            var smallOutMask = Assert.IsType<ImageWrapper>(smallRes.OutputData["Mask"]).MatReadOnly;
            var largeOutImg = Assert.IsType<ImageWrapper>(largeRes.OutputData!["Image"]).MatReadOnly;
            var largeOutMask = Assert.IsType<ImageWrapper>(largeRes.OutputData["Mask"]).MatReadOnly;

            largeOutMask.At<byte>(20, 20).Should().Be(255);
            largeOutImg.At<byte>(20, 20).Should().Be(180);

            for (var y = 0; y < 32; y++)
            {
                for (var x = 0; x < 32; x++)
                {
                    largeOutMask.At<byte>(y, x).Should().Be(smallOutMask.At<byte>(y, x));
                    largeOutImg.At<byte>(y, x).Should().Be(smallOutImg.At<byte>(y, x));
                }
            }
        }
        finally
        {
            DisposeOutputImages(smallRes.OutputData);
            DisposeOutputImages(largeRes.OutputData);
        }

        // 3. Codex P2 #4986290032 回归：Circle Mask 在 64×32（原生 Cv2.Circle）与 16001×32（纯托管回退）下像素级一致，保留底边极点 (10,15)
        foreach (var r in new[] { 1, 3, 5, 8, 12 })
        {
            using var nativeCircleMask = new OpenCvSharp.Mat(32, 32, OpenCvSharp.MatType.CV_8UC1, OpenCvSharp.Scalar.All(0));
            OpenCvSharp.Cv2.Circle(nativeCircleMask, new OpenCvSharp.Point(15, 15), r, OpenCvSharp.Scalar.All(255), -1);

            var managedCircleMask = new byte[32 * 32];
            RoiManagerCore.RasterizeCircleMask(managedCircleMask, 32, 32, 32, 15, 15, r);

            for (var y = 0; y < 32; y++)
            {
                for (var x = 0; x < 32; x++)
                {
                    managedCircleMask[(y * 32) + x].Should().Be(
                        nativeCircleMask.At<byte>(y, x),
                        $"circle r={r} pixel ({x},{y}) must match Cv2.Circle");
                }
            }
        }

        var circleMaskOp = CreateOperator("Circle", "Mask");
        AddParameter(circleMaskOp, "CenterX", 10);
        AddParameter(circleMaskOp, "CenterY", 10);
        AddParameter(circleMaskOp, "Radius", 5);

        using var smallCircleSrc = new ImageWrapper(
            new OpenCvSharp.Mat(32, 64, OpenCvSharp.MatType.CV_8UC1, new OpenCvSharp.Scalar(210)));
        using var wideCircleSrc = new ImageWrapper(
            new OpenCvSharp.Mat(32, 16001, OpenCvSharp.MatType.CV_8UC1, new OpenCvSharp.Scalar(210)));

        var smallCircleRes = await _operator.ExecuteAsync(circleMaskOp, new Dictionary<string, object> { ["Image"] = smallCircleSrc.AddRef() });
        var wideCircleRes = await _operator.ExecuteAsync(circleMaskOp, new Dictionary<string, object> { ["Image"] = wideCircleSrc.AddRef() });
        try
        {
            smallCircleRes.IsSuccess.Should().BeTrue(smallCircleRes.ErrorMessage);
            wideCircleRes.IsSuccess.Should().BeTrue(wideCircleRes.ErrorMessage);

            var smallCircleImg = Assert.IsType<ImageWrapper>(smallCircleRes.OutputData!["Image"]).MatReadOnly;
            var smallCircleOutMask = Assert.IsType<ImageWrapper>(smallCircleRes.OutputData["Mask"]).MatReadOnly;
            var wideCircleImg = Assert.IsType<ImageWrapper>(wideCircleRes.OutputData!["Image"]).MatReadOnly;
            var wideCircleOutMask = Assert.IsType<ImageWrapper>(wideCircleRes.OutputData["Mask"]).MatReadOnly;

            wideCircleOutMask.At<byte>(15, 10).Should().Be(255);
            wideCircleImg.At<byte>(15, 10).Should().Be(210);

            for (var y = 0; y < 32; y++)
            {
                for (var x = 0; x < 32; x++)
                {
                    wideCircleOutMask.At<byte>(y, x).Should().Be(smallCircleOutMask.At<byte>(y, x));
                    wideCircleImg.At<byte>(y, x).Should().Be(smallCircleImg.At<byte>(y, x));
                }
            }
        }
        finally
        {
            DisposeOutputImages(smallCircleRes.OutputData);
            DisposeOutputImages(wideCircleRes.OutputData);
        }

        // 4. Codex P2 #4986817154 回归：非 45° 从右向左斜边 [[12,11],[10,10],[10,14]] 与逆序顶点在原生 Cv2.FillPoly 及 >16384 托管路径下逐像素等价
        foreach (var polyJson in new[] { "[[12,11],[10,10],[10,14]]", "[[10,14],[10,10],[12,11]]" })
        {
            var diagOp = CreateOperator("Polygon", "Mask");
            AddParameter(diagOp, "PolygonPoints", polyJson, "string");

            using var smallDiagSrc = new ImageWrapper(
                new OpenCvSharp.Mat(32, 64, OpenCvSharp.MatType.CV_8UC1, new OpenCvSharp.Scalar(195)));
            using var wideDiagSrc = new ImageWrapper(
                new OpenCvSharp.Mat(32, 16400, OpenCvSharp.MatType.CV_8UC1, new OpenCvSharp.Scalar(195)));

            var smallDiagRes = await _operator.ExecuteAsync(diagOp, new Dictionary<string, object> { ["Image"] = smallDiagSrc.AddRef() });
            var wideDiagRes = await _operator.ExecuteAsync(diagOp, new Dictionary<string, object> { ["Image"] = wideDiagSrc.AddRef() });
            try
            {
                smallDiagRes.IsSuccess.Should().BeTrue(smallDiagRes.ErrorMessage);
                wideDiagRes.IsSuccess.Should().BeTrue(wideDiagRes.ErrorMessage);

                var smallDiagMask = Assert.IsType<ImageWrapper>(smallDiagRes.OutputData!["Mask"]).MatReadOnly;
                var wideDiagMask = Assert.IsType<ImageWrapper>(wideDiagRes.OutputData!["Mask"]).MatReadOnly;
                var smallDiagImg = Assert.IsType<ImageWrapper>(smallDiagRes.OutputData["Image"]).MatReadOnly;
                var wideDiagImg = Assert.IsType<ImageWrapper>(wideDiagRes.OutputData["Image"]).MatReadOnly;

                wideDiagMask.At<byte>(10, 11).Should().Be(255);
                for (var y = 0; y < 32; y++)
                {
                    for (var x = 0; x < 32; x++)
                    {
                        wideDiagMask.At<byte>(y, x).Should().Be(smallDiagMask.At<byte>(y, x), $"poly={polyJson} ({x},{y})");
                        wideDiagImg.At<byte>(y, x).Should().Be(smallDiagImg.At<byte>(y, x), $"poly={polyJson} ({x},{y})");
                    }
                }
            }
            finally
            {
                DisposeOutputImages(smallDiagRes.OutputData);
                DisposeOutputImages(wideDiagRes.OutputData);
            }
        }
    }
}
