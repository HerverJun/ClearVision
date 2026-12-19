using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
public class ImageAddOperatorTests
{
    private readonly ImageAddOperator _operator;

    public ImageAddOperatorTests()
    {
        _operator = new ImageAddOperator(Substitute.For<ILogger<ImageAddOperator>>());
    }

    [Fact]
    public async Task ExecuteAsync_WithSameSizeImages_ShouldReturnSuccess()
    {
        var op = new Operator("测试", OperatorType.ImageAdd, 0, 0);
        using var image1 = TestHelpers.CreateTestImage(100, 80);
        using var image2 = TestHelpers.CreateTestImage(100, 80);

        var inputs = new Dictionary<string, object>
        {
            { "Image1", image1 },
            { "Image2", image2 }
        };

        var result = await _operator.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeTrue();
        result.OutputData.Should().ContainKey("Image");
        result.OutputData.Should().ContainKey("SizeMismatchPolicy");
    }

    [Fact]
    public async Task ExecuteAsync_WithMismatchedSizeAndFailPolicy_ShouldReturnFailure()
    {
        var op = new Operator("测试", OperatorType.ImageAdd, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), "SizeMismatchPolicy", "SizeMismatchPolicy", "", "enum", "Fail"));

        using var image1 = TestHelpers.CreateTestImage(120, 100);
        using var image2 = TestHelpers.CreateTestImage(60, 50);

        var inputs = new Dictionary<string, object>
        {
            { "Image1", image1 },
            { "Image2", image2 }
        };

        var result = await _operator.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("Image size mismatch");
    }

    [Fact]
    public async Task ExecuteAsync_WithAnchorPastePolicy_ShouldReturnSuccess()
    {
        var op = new Operator("测试", OperatorType.ImageAdd, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), "SizeMismatchPolicy", "SizeMismatchPolicy", "", "enum", "AnchorPaste"));
        op.AddParameter(new Parameter(Guid.NewGuid(), "OffsetX", "OffsetX", "", "int", 10));
        op.AddParameter(new Parameter(Guid.NewGuid(), "OffsetY", "OffsetY", "", "int", 5));

        using var image1 = TestHelpers.CreateTestImage(160, 120);
        using var image2 = TestHelpers.CreateTestImage(60, 40);

        var inputs = new Dictionary<string, object>
        {
            { "Image1", image1 },
            { "Image2", image2 }
        };

        var result = await _operator.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeTrue();
        result.OutputData.Should().ContainKey("PolicyMessage");
        result.OutputData!["SizeMismatchPolicy"].Should().Be("AnchorPaste");
    }

    [Theory]
    [InlineData("resize", "Resize")]
    [InlineData("crop", "Crop")]
    [InlineData("anchorpaste", "AnchorPaste")]
    public async Task ExecuteAsync_WithLowercaseSizeMismatchPolicy_ShouldSucceedAndOutputCanonicalPolicy(
        string rawPolicy,
        string expectedCanonical)
    {
        var op = new Operator("测试", OperatorType.ImageAdd, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), "SizeMismatchPolicy", "SizeMismatchPolicy", "", "enum", rawPolicy));

        _operator.ValidateParameters(op).IsValid.Should().BeTrue();

        using var image1 = TestHelpers.CreateTestImage(120, 90);
        using var image2 = TestHelpers.CreateTestImage(60, 45);

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            { "Image1", image1 },
            { "Image2", image2 }
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["SizeMismatchPolicy"].Should().Be(expectedCanonical);
    }

    [Fact]
    public async Task ExecuteAsync_AnchorPasteWithNegativeOffsetPartialOverlap_ShouldClipSafelyAndKeepUnpastedFourChannelBackgroundZero()
    {
        var op = new Operator("负偏移部分重叠", OperatorType.ImageAdd, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), "SizeMismatchPolicy", "SizeMismatchPolicy", "", "enum", "AnchorPaste|锚点偏移粘贴"));
        op.AddParameter(new Parameter(Guid.NewGuid(), "OffsetX", "OffsetX", "", "int", -2));
        op.AddParameter(new Parameter(Guid.NewGuid(), "OffsetY", "OffsetY", "", "int", -1));
        op.AddParameter(new Parameter(Guid.NewGuid(), "Scale1", "Scale1", "", "double", 2.0));
        op.AddParameter(new Parameter(Guid.NewGuid(), "Scale2", "Scale2", "", "double", 1.0));
        op.AddParameter(new Parameter(Guid.NewGuid(), "Offset", "Offset", "", "double", 5.0));

        using var mat1 = new OpenCvSharp.Mat(4, 5, OpenCvSharp.MatType.CV_8UC4, new OpenCvSharp.Scalar(10, 20, 30, 40));
        using var mat2 = new OpenCvSharp.Mat(3, 4, OpenCvSharp.MatType.CV_8UC4, new OpenCvSharp.Scalar(1, 2, 3, 4));
        using var img1 = new ImageWrapper(mat1.Clone());
        using var img2 = new ImageWrapper(mat2.Clone());

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image1"] = img1,
            ["Image2"] = img2
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["SizeMismatchPolicy"].Should().Be("AnchorPaste");

        using var outWrapper = (ImageWrapper)result.OutputData["Image"];
        var dst = outWrapper.GetMat();
        dst.Type().Should().Be(OpenCvSharp.MatType.CV_8UC4);

        // 重叠区 [0..1, 0..1]：10*2+1+5=26, 20*2+2+5=47, 30*2+3+5=68, 40*2+4+5=89
        dst.At<OpenCvSharp.Vec4b>(0, 0).Should().Be(new OpenCvSharp.Vec4b(26, 47, 68, 89));
        dst.At<OpenCvSharp.Vec4b>(1, 1).Should().Be(new OpenCvSharp.Vec4b(26, 47, 68, 89));

        // 未粘贴区 (3, 4)：背景对齐矩阵各通道均为 0（无 Alpha=255 污染） -> 10*2+5=25, 45, 65, 85
        dst.At<OpenCvSharp.Vec4b>(3, 4).Should().Be(new OpenCvSharp.Vec4b(25, 45, 65, 85));
    }

    [Fact]
    public async Task ExecuteAsync_AnchorPasteFullyOutsideCanvas_ShouldSucceedWithImage1ScaledPlusOffset()
    {
        var op = new Operator("完全出界零交集", OperatorType.ImageAdd, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), "SizeMismatchPolicy", "SizeMismatchPolicy", "", "enum", "AnchorPaste"));
        op.AddParameter(new Parameter(Guid.NewGuid(), "OffsetX", "OffsetX", "", "int", -500));
        op.AddParameter(new Parameter(Guid.NewGuid(), "OffsetY", "OffsetY", "", "int", 500));
        op.AddParameter(new Parameter(Guid.NewGuid(), "Scale1", "Scale1", "", "double", 1.5));
        op.AddParameter(new Parameter(Guid.NewGuid(), "Scale2", "Scale2", "", "double", 3.0));
        op.AddParameter(new Parameter(Guid.NewGuid(), "Offset", "Offset", "", "double", 10.0));

        using var mat1 = new OpenCvSharp.Mat(8, 10, OpenCvSharp.MatType.CV_8UC1, OpenCvSharp.Scalar.All(40));
        using var mat2 = new OpenCvSharp.Mat(6, 6, OpenCvSharp.MatType.CV_8UC1, OpenCvSharp.Scalar.All(200));
        using var img1 = new ImageWrapper(mat1.Clone());
        using var img2 = new ImageWrapper(mat2.Clone());

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image1"] = img1,
            ["Image2"] = img2
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["SizeMismatchPolicy"].Should().Be("AnchorPaste");
        result.OutputData["PolicyMessage"].ToString().Should().Contain("zero overlap");

        using var outWrapper = (ImageWrapper)result.OutputData["Image"];
        var dst = outWrapper.GetMat();
        // 40 * 1.5 + 0 * 3.0 + 10 = 70
        dst.At<byte>(0, 0).Should().Be(70);
        dst.At<byte>(7, 9).Should().Be(70);
    }

    [Fact]
    public async Task ExecuteAsync_SameSizeAnchorPasteWithNonZeroOffset_ShouldApplyOffsetInsteadOfIgnoringIt()
    {
        var op = new Operator("同尺寸锚点偏移", OperatorType.ImageAdd, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), "SizeMismatchPolicy", "SizeMismatchPolicy", "", "enum", "AnchorPaste"));
        op.AddParameter(new Parameter(Guid.NewGuid(), "OffsetX", "OffsetX", "", "int", 2));
        op.AddParameter(new Parameter(Guid.NewGuid(), "OffsetY", "OffsetY", "", "int", 1));

        using var mat1 = new OpenCvSharp.Mat(4, 4, OpenCvSharp.MatType.CV_8UC1, OpenCvSharp.Scalar.All(10));
        using var mat2 = new OpenCvSharp.Mat(4, 4, OpenCvSharp.MatType.CV_8UC1, OpenCvSharp.Scalar.All(50));
        using var img1 = new ImageWrapper(mat1.Clone());
        using var img2 = new ImageWrapper(mat2.Clone());

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image1"] = img1,
            ["Image2"] = img2
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["SizeMismatchPolicy"].Should().Be("AnchorPaste");

        using var outWrapper = (ImageWrapper)result.OutputData["Image"];
        var dst = outWrapper.GetMat();
        dst.At<byte>(0, 0).Should().Be(10);
        dst.At<byte>(1, 2).Should().Be(60);
    }

    [Fact]
    public async Task ExecuteAsync_WhenPolicyIsNotAnchorPaste_ShouldPhysicallyIsolateInvalidOffsetParameters()
    {
        var op = new Operator("条件参数物理隔离", OperatorType.ImageAdd, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), "SizeMismatchPolicy", "SizeMismatchPolicy", "", "enum", "Crop|重叠区裁剪"));
        op.AddParameter(new Parameter(Guid.NewGuid(), "OffsetX", "OffsetX", "", "int", "invalid_offset"));
        op.AddParameter(new Parameter(Guid.NewGuid(), "OffsetY", "OffsetY", "", "int", 99999999));

        _operator.ValidateParameters(op).IsValid.Should().BeTrue();

        using var img1 = new ImageWrapper(new OpenCvSharp.Mat(8, 10, OpenCvSharp.MatType.CV_8UC1, OpenCvSharp.Scalar.All(30)));
        using var img2 = new ImageWrapper(new OpenCvSharp.Mat(4, 5, OpenCvSharp.MatType.CV_8UC1, OpenCvSharp.Scalar.All(20)));

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image1"] = img1,
            ["Image2"] = img2
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["OffsetX"].Should().Be(0);
        result.OutputData["OffsetY"].Should().Be(0);
    }

    [Fact]
    public async Task ExecuteAsync_CrossChannelAndCrossDepthIncludingCv64F_ShouldAlignWithoutCvtColor64FCrash()
    {
        // 1. CV_64FC1 (Image1) + CV_64FC3 (Image2): 验证不调用不支持 64F 的 Cv2.CvtColor，按 0.114*B + 0.587*G + 0.299*R 精确转换
        var op1 = new Operator("64FC3转64FC1", OperatorType.ImageAdd, 0, 0);
        using var ref64C1 = new ImageWrapper(new OpenCvSharp.Mat(2, 2, OpenCvSharp.MatType.CV_64FC1, OpenCvSharp.Scalar.All(5.0)));
        using var src64C3 = new ImageWrapper(new OpenCvSharp.Mat(2, 2, OpenCvSharp.MatType.CV_64FC3, new OpenCvSharp.Scalar(10.0, 20.0, 30.0)));

        var res1 = await _operator.ExecuteAsync(op1, new Dictionary<string, object>
        {
            ["Image1"] = ref64C1,
            ["Image2"] = src64C3
        });

        res1.IsSuccess.Should().BeTrue(res1.ErrorMessage);
        using (var out1 = (ImageWrapper)res1.OutputData!["Image"])
        {
            var m1 = out1.GetMat();
            m1.Type().Should().Be(OpenCvSharp.MatType.CV_64FC1);
            m1.At<double>(0, 0).Should().BeApproximately(5.0 + 21.85, 1e-10);
        }

        // 2. CV_64FC4 (Image1) + CV_8UC1 (Image2): 跨位深 8U->64F 与 1->4 通道对齐（浮点不透明 Alpha = 1.0）
        var op2 = new Operator("8UC1转64FC4", OperatorType.ImageAdd, 0, 0);
        using var ref64C4 = new ImageWrapper(new OpenCvSharp.Mat(2, 2, OpenCvSharp.MatType.CV_64FC4, new OpenCvSharp.Scalar(1.0, 2.0, 3.0, 0.25)));
        using var src8C1 = new ImageWrapper(new OpenCvSharp.Mat(2, 2, OpenCvSharp.MatType.CV_8UC1, OpenCvSharp.Scalar.All(40)));

        var res2 = await _operator.ExecuteAsync(op2, new Dictionary<string, object>
        {
            ["Image1"] = ref64C4,
            ["Image2"] = src8C1
        });

        res2.IsSuccess.Should().BeTrue(res2.ErrorMessage);
        using (var out2 = (ImageWrapper)res2.OutputData!["Image"])
        {
            var m2 = out2.GetMat();
            m2.Type().Should().Be(OpenCvSharp.MatType.CV_64FC4);
            var pixel = m2.At<OpenCvSharp.Vec4d>(0, 0);
            pixel.Item0.Should().BeApproximately(41.0, 1e-10);
            pixel.Item1.Should().BeApproximately(42.0, 1e-10);
            pixel.Item2.Should().BeApproximately(43.0, 1e-10);
            pixel.Item3.Should().BeApproximately(1.25, 1e-10);
        }

        // 3. CV_16UC3 (Image1) + CV_32FC4 (Image2): 4->3 通道与 32F->16U 跨位深输出
        var op3 = new Operator("32FC4转16UC3", OperatorType.ImageAdd, 0, 0);
        using var ref16C3 = new ImageWrapper(new OpenCvSharp.Mat(2, 2, OpenCvSharp.MatType.CV_16UC3, new OpenCvSharp.Scalar(1000, 2000, 3000)));
        using var src32C4 = new ImageWrapper(new OpenCvSharp.Mat(2, 2, OpenCvSharp.MatType.CV_32FC4, new OpenCvSharp.Scalar(100.0, 200.0, 300.0, 1.0)));

        var res3 = await _operator.ExecuteAsync(op3, new Dictionary<string, object>
        {
            ["Image1"] = ref16C3,
            ["Image2"] = src32C4
        });

        res3.IsSuccess.Should().BeTrue(res3.ErrorMessage);
        using (var out3 = (ImageWrapper)res3.OutputData!["Image"])
        {
            var m3 = out3.GetMat();
            m3.Type().Should().Be(OpenCvSharp.MatType.CV_16UC3);
            m3.At<OpenCvSharp.Vec3w>(0, 0).Should().Be(new OpenCvSharp.Vec3w(1100, 2200, 3300));
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithNonFiniteInputOrFloatingOverflowOutput_ShouldFailClosed()
    {
        // 1. CV_32F 输入含 NaN 前置拦截
        var nanMat = new OpenCvSharp.Mat(2, 2, OpenCvSharp.MatType.CV_32FC1, OpenCvSharp.Scalar.All(1.0));
        nanMat.Set(0, 1, float.NaN);
        using var nanImg = new ImageWrapper(nanMat);
        using var ok32Img = new ImageWrapper(new OpenCvSharp.Mat(2, 2, OpenCvSharp.MatType.CV_32FC1, OpenCvSharp.Scalar.All(2.0)));

        var preRes = await _operator.ExecuteAsync(new Operator("前置NaN门禁", OperatorType.ImageAdd, 0, 0), new Dictionary<string, object>
        {
            ["Image1"] = nanImg,
            ["Image2"] = ok32Img
        });
        preRes.IsSuccess.Should().BeFalse();
        preRes.ErrorMessage.Should().Contain("IMAGE_NONFINITE_INPUT");

        // 2. CV_64F 合成上溢 +Infinity 后置拦截（1e308 * 2 + 1e308 * 2 -> +Infinity）
        var overflowOp = new Operator("后置上溢门禁", OperatorType.ImageAdd, 0, 0);
        overflowOp.AddParameter(new Parameter(Guid.NewGuid(), "Scale1", "Scale1", "", "double", 2.0));
        overflowOp.AddParameter(new Parameter(Guid.NewGuid(), "Scale2", "Scale2", "", "double", 2.0));

        using var big1 = new ImageWrapper(new OpenCvSharp.Mat(2, 2, OpenCvSharp.MatType.CV_64FC1, OpenCvSharp.Scalar.All(1.0e308)));
        using var big2 = new ImageWrapper(new OpenCvSharp.Mat(2, 2, OpenCvSharp.MatType.CV_64FC1, OpenCvSharp.Scalar.All(1.0e308)));

        var postRes = await _operator.ExecuteAsync(overflowOp, new Dictionary<string, object>
        {
            ["Image1"] = big1,
            ["Image2"] = big2
        });
        postRes.IsSuccess.Should().BeFalse();
        postRes.ErrorMessage.Should().Contain("IMAGE_NONFINITE_OUTPUT");
    }

    [Fact]
    public async Task ExecuteAsync_WithLowercaseInputKeys_ShouldEnforceImageContractsAndRejectDuplicateCaseConflicts()
    {
        var op = new Operator("小写端口契约", OperatorType.ImageAdd, 0, 0);

        // 1. 小写 "image1" / "image2" 传入不受支持的双通道图像 CV_8UC2 必须触发契约拦截 IMAGE_CHANNELS_UNSUPPORTED
        using var badC2 = new ImageWrapper(new OpenCvSharp.Mat(4, 4, OpenCvSharp.MatType.CV_8UC2, OpenCvSharp.Scalar.All(1)));
        using var valid8U = new ImageWrapper(new OpenCvSharp.Mat(4, 4, OpenCvSharp.MatType.CV_8UC1, OpenCvSharp.Scalar.All(2)));

        var c2Res = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["image1"] = valid8U,
            ["image2"] = badC2
        });
        c2Res.IsSuccess.Should().BeFalse();
        c2Res.ErrorMessage.Should().Contain("IMAGE_CHANNELS_UNSUPPORTED");

        // 2. 小写 "image1" 传入有符号位深 CV_8SC1 必须触发契约拦截 IMAGE_DEPTH_UNSUPPORTED
        using var bad8S = new ImageWrapper(new OpenCvSharp.Mat(4, 4, OpenCvSharp.MatType.CV_8SC1, OpenCvSharp.Scalar.All(1)));
        using var valid8U2 = new ImageWrapper(new OpenCvSharp.Mat(4, 4, OpenCvSharp.MatType.CV_8UC1, OpenCvSharp.Scalar.All(2)));

        var s8Res = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["image1"] = bad8S,
            ["image2"] = valid8U2
        });
        s8Res.IsSuccess.Should().BeFalse();
        s8Res.ErrorMessage.Should().Contain("IMAGE_DEPTH_UNSUPPORTED");

        // 3. 同时传入 "Image1" 与 "image1" 大小写冲突键必须失败关闭
        using var dupA = new ImageWrapper(new OpenCvSharp.Mat(4, 4, OpenCvSharp.MatType.CV_8UC1, OpenCvSharp.Scalar.All(1)));
        using var dupB = new ImageWrapper(new OpenCvSharp.Mat(4, 4, OpenCvSharp.MatType.CV_8UC1, OpenCvSharp.Scalar.All(2)));
        using var dupC = new ImageWrapper(new OpenCvSharp.Mat(4, 4, OpenCvSharp.MatType.CV_8UC1, OpenCvSharp.Scalar.All(3)));

        var dupRes = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image1"] = dupA,
            ["image1"] = dupB,
            ["Image2"] = dupC
        });
        dupRes.IsSuccess.Should().BeFalse();
        dupRes.ErrorMessage.Should().Contain("Image1");

        // 4. 合法小写 "image1" / "image2" 正常叠加成功
        using var okA = new ImageWrapper(new OpenCvSharp.Mat(4, 4, OpenCvSharp.MatType.CV_8UC1, OpenCvSharp.Scalar.All(15)));
        using var okB = new ImageWrapper(new OpenCvSharp.Mat(4, 4, OpenCvSharp.MatType.CV_8UC1, OpenCvSharp.Scalar.All(25)));

        var okRes = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["image1"] = okA,
            ["image2"] = okB
        });
        okRes.IsSuccess.Should().BeTrue(okRes.ErrorMessage);
    }
}
