using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using OpenCvSharp;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
public sealed class SpatialFilterRuntimeParityTests
{
    [Theory]
    [InlineData("Mean", OperatorType.MeanFilter, "CV_16S", 4)]
    [InlineData("Median", OperatorType.MedianBlur, "CV_16U", 5)]
    [InlineData("Bilateral", OperatorType.BilateralFilter, "CV_32F", 5)]
    public async Task UnifiedAndDedicatedWrappers_ShouldPreserveTypeAndPixels(
        string mode,
        OperatorType dedicatedType,
        string depthName,
        int kernelOrDiameter)
    {
        using var source = CreateMat(depthName, mode == "Bilateral" ? 3 : 1);
        var unified = new GaussianBlurOperator(NullLogger<GaussianBlurOperator>.Instance);
        var unifiedOperator = CreateOperator(
            OperatorType.Filtering,
            ("FilterMode", mode),
            ("KernelSize", kernelOrDiameter),
            ("Diameter", kernelOrDiameter));
        var dedicated = CreateDedicated(dedicatedType);
        var dedicatedOperator = CreateOperator(
            dedicatedType,
            ("KernelSize", kernelOrDiameter),
            ("Diameter", kernelOrDiameter));

        var unifiedResult = await unified.ExecuteAsync(unifiedOperator, CreateImageInputs(source));
        var dedicatedResult = await dedicated.ExecuteAsync(dedicatedOperator, CreateImageInputs(source));

        unifiedResult.IsSuccess.Should().BeTrue(unifiedResult.ErrorMessage);
        dedicatedResult.IsSuccess.Should().BeTrue(dedicatedResult.ErrorMessage);
        using var unifiedImage = unifiedResult.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
        using var dedicatedImage = dedicatedResult.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
        unifiedImage.MatReadOnly.Type().Should().Be(source.Type());
        dedicatedImage.MatReadOnly.Type().Should().Be(source.Type());
        Cv2.Norm(unifiedImage.MatReadOnly, source, NormTypes.L1).Should().BeGreaterThan(0.0);
        Cv2.Norm(unifiedImage.MatReadOnly, dedicatedImage.MatReadOnly, NormTypes.L1).Should().Be(0.0);
    }

    [Fact]
    public async Task BilateralNormalizedFloatStepEdge_WithSmallSigmaColor_ShouldMatchAcrossUnifiedAndDedicatedWrappers()
    {
        const int size = 15;
        using var source = new Mat(size, size, MatType.CV_32FC1);
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                var baseVal = x < 7 ? 0.20f : 0.80f;
                var ripple = ((x + y) % 2 == 0) ? 0.015f : -0.015f;
                source.Set(y, x, baseVal + ripple);
            }
        }

        var unified = new GaussianBlurOperator(NullLogger<GaussianBlurOperator>.Instance);
        var dedicated = new BilateralFilterOperator(NullLogger<BilateralFilterOperator>.Instance);

        var unifiedResult = await unified.ExecuteAsync(
            CreateOperator(
                OperatorType.Filtering,
                ("FilterMode", "Bilateral"),
                ("Diameter", 5),
                ("SigmaColor", 0.05),
                ("SigmaSpace", 3.0)),
            CreateImageInputs(source));
        var dedicatedResult = await dedicated.ExecuteAsync(
            CreateOperator(
                OperatorType.BilateralFilter,
                ("Diameter", 5),
                ("SigmaColor", 0.05),
                ("SigmaSpace", 3.0)),
            CreateImageInputs(source));

        unifiedResult.IsSuccess.Should().BeTrue(unifiedResult.ErrorMessage);
        dedicatedResult.IsSuccess.Should().BeTrue(dedicatedResult.ErrorMessage);
        using var unifiedImage = unifiedResult.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
        using var dedicatedImage = dedicatedResult.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;

        Cv2.Norm(unifiedImage.MatReadOnly, source, NormTypes.L1).Should().BeGreaterThan(0.0);
        Cv2.Norm(unifiedImage.MatReadOnly, dedicatedImage.MatReadOnly, NormTypes.L1).Should().Be(0.0);
    }

    [Fact]
    public async Task UnsupportedCombination_ShouldReturnSameStableFailureAcrossWrappers()
    {
        using var source = CreateMat("CV_16U", 1);
        var unified = new GaussianBlurOperator(NullLogger<GaussianBlurOperator>.Instance);
        var dedicated = new BilateralFilterOperator(NullLogger<BilateralFilterOperator>.Instance);
        var unifiedResult = await unified.ExecuteAsync(
            CreateOperator(OperatorType.Filtering, ("FilterMode", "Bilateral")),
            CreateImageInputs(source));
        var dedicatedResult = await dedicated.ExecuteAsync(
            CreateOperator(OperatorType.BilateralFilter),
            CreateImageInputs(source));

        unifiedResult.IsSuccess.Should().BeFalse();
        dedicatedResult.IsSuccess.Should().BeFalse();
        unifiedResult.ErrorMessage.Should().StartWith("IMAGE_DEPTH_UNSUPPORTED");
        dedicatedResult.ErrorMessage.Should().StartWith("IMAGE_DEPTH_UNSUPPORTED");
        unifiedResult.ErrorMessage.Should().NotContainEquivalentOf("OpenCV");
        dedicatedResult.ErrorMessage.Should().NotContainEquivalentOf("OpenCV");
    }

    [Fact]
    public async Task Median16S_ShouldRejectBeforeOpenCvAndAdvertiseOnlyRealKernelFiveCombinations()
    {
        using var source = CreateMat("CV_16S", 1);
        var unified = new GaussianBlurOperator(NullLogger<GaussianBlurOperator>.Instance);

        var result = await unified.ExecuteAsync(
            CreateOperator(
                OperatorType.Filtering,
                ("FilterMode", "Median"),
                ("KernelSize", 5)),
            CreateImageInputs(source));

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().StartWith("IMAGE_MODE_DEPTH_UNSUPPORTED");
        result.ErrorMessage.Should().Contain("Mode=Median:Kernel3Or5");
        var supported = result.ErrorMessage!.Split("Supported=", 2)[1].Split(';', 2)[0];
        supported.Should().NotContain("CV_16SC1");
        result.ErrorMessage.Should().NotContainEquivalentOf("OpenCV");
        result.ErrorMessage.Should().NotContainEquivalentOf("Assertion");
    }

    private static OperatorBase CreateDedicated(OperatorType type) => type switch
    {
        OperatorType.MeanFilter => new MeanFilterOperator(NullLogger<MeanFilterOperator>.Instance),
        OperatorType.MedianBlur => new MedianBlurOperator(NullLogger<MedianBlurOperator>.Instance),
        OperatorType.BilateralFilter => new BilateralFilterOperator(NullLogger<BilateralFilterOperator>.Instance),
        _ => throw new ArgumentOutOfRangeException(nameof(type))
    };

    private static Dictionary<string, object> CreateImageInputs(Mat source) =>
        new() { ["Image"] = new ImageWrapper(source.Clone()) };

    private static Operator CreateOperator(OperatorType type, params (string Name, object Value)[] parameters)
    {
        var op = new Operator(type.ToString(), type, 0, 0);
        foreach (var (name, value) in parameters)
        {
            op.AddParameter(new Parameter(Guid.NewGuid(), name, name, string.Empty, "object", value, isRequired: false));
        }
        return op;
    }

    private static Mat CreateMat(string depthName, int channels)
    {
        const int size = 15;
        var depth = depthName switch
        {
            "CV_16U" => MatType.CV_16U,
            "CV_16S" => MatType.CV_16S,
            "CV_32F" => MatType.CV_32F,
            _ => MatType.CV_8U
        };

        // 构造非平凡渐变 + 垂直阶跃边 + 棋盘纹理 + 局部脉冲图，确保不同核/边界/滤波实现差异能被真实暴露
        var mat = new Mat(size, size, MatType.MakeType(depth, channels));
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                var step = x >= 7 ? 1 : 0;
                var checker = ((x + y) % 2 == 0) ? 1 : -1;
                var impulse = (y == 7 && x == 3) ? 1 : 0;

                if (depth == MatType.CV_8U)
                {
                    if (channels == 1)
                    {
                        var v = Math.Clamp(20 + (x * 4) + (y * 3) + (step * 90) + (checker * 8) + (impulse * 110), 0, 255);
                        mat.Set(y, x, (byte)v);
                    }
                    else
                    {
                        var c0 = (byte)Math.Clamp(20 + (x * 4) + (step * 85) + (checker * 8) + (impulse * 100), 0, 255);
                        var c1 = (byte)Math.Clamp(30 + (y * 4) + (step * 75) - (checker * 6) + (impulse * 90), 0, 255);
                        var c2 = (byte)Math.Clamp(40 + ((x + y) * 2) + (step * 95) + (checker * 10), 0, 255);
                        mat.Set(y, x, new Vec3b(c0, c1, c2));
                    }
                }
                else if (depth == MatType.CV_16U)
                {
                    var v = (ushort)Math.Clamp(500 + (x * 180) + (y * 140) + (step * 12000) + (checker * 350) + (impulse * 18000), 0, ushort.MaxValue);
                    if (channels == 1)
                    {
                        mat.Set(y, x, v);
                    }
                    else
                    {
                        mat.Set(y, x, new Vec3w(v, (ushort)(v / 2), (ushort)Math.Min(ushort.MaxValue, v + 1000)));
                    }
                }
                else if (depth == MatType.CV_16S)
                {
                    var v = (short)Math.Clamp(-1200 + (x * 95) + (y * 70) + (step * 1800) + (checker * 160) + (impulse * 2500), short.MinValue, short.MaxValue);
                    if (channels == 1)
                    {
                        mat.Set(y, x, v);
                    }
                    else
                    {
                        mat.Set(y, x, new Vec3s(v, (short)(-v / 2), (short)Math.Clamp(v + 300, short.MinValue, short.MaxValue)));
                    }
                }
                else
                {
                    var c0 = 15.0f + (x * 3.5f) + (y * 2.25f) + (step * 120.0f) + (checker * 6.0f) + (impulse * 95.0f);
                    var c1 = 25.0f + (x * 2.0f) + (y * 4.0f) + (step * 110.0f) - (checker * 5.0f) + (impulse * 80.0f);
                    var c2 = 35.0f + ((x + y) * 2.5f) + (step * 130.0f) + (checker * 7.5f);
                    if (channels == 1)
                    {
                        mat.Set(y, x, c0);
                    }
                    else
                    {
                        mat.Set(y, x, new Vec3f(c0, c1, c2));
                    }
                }
            }
        }

        return mat;
    }
}
