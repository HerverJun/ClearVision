using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using ClearVision.Product.Infrastructure.Services;
using Microsoft.Extensions.Logging;
using NSubstitute;
using OpenCvSharp;
using Xunit;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
[Trait("Category", "Sprint6_Phase3")]
public class ImageNormalizeOperatorTests
{
    [Fact]
    public void OperatorType_ShouldBeImageNormalize()
    {
        var sut = CreateSut();
        Assert.Equal(OperatorType.ImageNormalize, sut.OperatorType);
    }

    [Fact]
    public async Task ExecuteAsync_MinMax_ShouldReturnImage()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Method", "MinMax" },
            { "Alpha", 0.0 },
            { "Beta", 255.0 }
        });

        using var image = CreateGradientImage();
        var result = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.OutputData);
        Assert.True(result.OutputData!.ContainsKey("Image"));
    }

    [Fact]
    public async Task ExecuteAsync_ColorInput_ShouldPreserveColorSemanticsByDefault()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Method", "MinMax" },
            { "ColorMode", "LumaOnly" }
        });

        using var image = CreateColorGradientImage();
        var result = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        Assert.True(result.IsSuccess);
        using var outputImage = Assert.IsType<ImageWrapper>(result.OutputData!["Image"]);
        var pixel = outputImage.GetMat().At<Vec3b>(20, 20);
        Assert.False(pixel.Item0 == pixel.Item1 && pixel.Item1 == pixel.Item2);
        Assert.Equal("LumaOnly", result.OutputData["ColorMode"]);
    }

    [Fact]
    public async Task ExecuteAsync_PerChannelMode_ShouldReturnThreeChannelImage()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Method", "ZScore" },
            { "ColorMode", "PerChannel" }
        });

        using var image = CreateColorGradientImage();
        var result = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        Assert.True(result.IsSuccess);
        using var outputImage = Assert.IsType<ImageWrapper>(result.OutputData!["Image"]);
        Assert.Equal(3, outputImage.GetMat().Channels());
        Assert.Equal("PerChannel", result.OutputData["ColorMode"]);
    }

    [Fact]
    public async Task ExecuteAsync_ZScoreSingleChannel_ShouldReturnTrueFloatingStandardScores()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Method", "ZScore" },
            { "Alpha", -100.0 },
            { "Beta", 100.0 }
        });

        using var image = CreateSingleChannelProbe("8UC1");
        var result = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        Assert.True(result.IsSuccess, result.ErrorMessage);
        using var outputImage = Assert.IsType<ImageWrapper>(result.OutputData!["Image"]);
        var output = outputImage.GetMat();
        var (mean, sigma, min, max) = GetStatistics(output);
        var contractSatisfied = output.Type() == MatType.CV_32FC1 &&
                                Math.Abs(mean) <= 1e-5 &&
                                Math.Abs(sigma - 1.0) <= 1e-5 &&
                                min < 0.0 &&
                                max > 0.0;

        Assert.True(
            contractSatisfied,
            $"Expected CV_32FC1 z-scores with mean=0, sigma=1 and signed fractional values; " +
            $"actual type={output.Type()}, mean={mean:R}, sigma={sigma:R}, min={min:R}, max={max:R}.");
        Assert.Equal("ZScore", result.OutputData["Method"]);
        Assert.Equal("Gray", result.OutputData["ColorMode"]);
        Assert.Equal("CV_32FC1", result.OutputData["OutputMatType"]);
        Assert.Equal(false, result.OutputData["SigmaDegenerate"]);
    }

    [Fact]
    public async Task ExecuteAsync_ZScoreAndMinMax_ShouldProduceDistinctNumericMappings()
    {
        var sut = CreateSut();
        using var probe = CreateSingleChannelProbe("8UC1");
        using var source = probe.GetMat().Clone();
        using var minMaxInput = new ImageWrapper(source.Clone());
        using var zScoreInput = new ImageWrapper(source.Clone());

        var minMax = await sut.ExecuteAsync(
            CreateOperator(new Dictionary<string, object> { { "Method", "MinMax" } }),
            TestHelpers.CreateImageInputs(minMaxInput));
        var zScore = await sut.ExecuteAsync(
            CreateOperator(new Dictionary<string, object> { { "Method", "ZScore" } }),
            TestHelpers.CreateImageInputs(zScoreInput));

        Assert.True(minMax.IsSuccess, minMax.ErrorMessage);
        Assert.True(zScore.IsSuccess, zScore.ErrorMessage);
        using var minMaxImage = Assert.IsType<ImageWrapper>(minMax.OutputData!["Image"]);
        using var zScoreImage = Assert.IsType<ImageWrapper>(zScore.OutputData!["Image"]);
        using var minMax32 = new Mat();
        using var zScore32 = new Mat();
        minMaxImage.GetMat().ConvertTo(minMax32, MatType.CV_32FC1);
        zScoreImage.GetMat().ConvertTo(zScore32, MatType.CV_32FC1);

        var numericDifference = Cv2.Norm(minMax32, zScore32, NormTypes.L1);
        Assert.True(
            numericDifference > 1e-3,
            $"Expected MinMax and ZScore to be numerically distinct; actual L1 difference={numericDifference:R}.");
    }

    [Theory]
    [InlineData("8UC1")]
    [InlineData("16UC1")]
    [InlineData("32FC1")]
    [InlineData("64FC1")]
    public async Task ExecuteAsync_ZScore_ShouldSupportDeclaredSingleChannelInputDepths(string caseId)
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object> { { "Method", "ZScore" } });
        using var image = CreateSingleChannelProbe(caseId);

        var result = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        Assert.True(result.IsSuccess, result.ErrorMessage);
        using var outputImage = Assert.IsType<ImageWrapper>(result.OutputData!["Image"]);
        var output = outputImage.GetMat();
        var (mean, sigma, min, max) = GetStatistics(output);
        Assert.True(
            output.Type() == MatType.CV_32FC1 && Math.Abs(mean) <= 1e-5 && Math.Abs(sigma - 1.0) <= 1e-5,
            $"Input {caseId}: expected CV_32FC1 mean=0 sigma=1; " +
            $"actual type={output.Type()}, mean={mean:R}, sigma={sigma:R}, min={min:R}, max={max:R}.");
    }

    [Theory]
    [InlineData("8UC1")]
    [InlineData("16UC1")]
    [InlineData("32FC1")]
    [InlineData("64FC1")]
    public async Task ExecuteAsync_ZScoreConstantImage_ShouldReturnFiniteFloatingZeros(string caseId)
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object> { { "Method", "ZScore" } });
        using var image = CreateConstantSingleChannelImage(caseId);

        var result = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        Assert.True(result.IsSuccess, result.ErrorMessage);
        using var outputImage = Assert.IsType<ImageWrapper>(result.OutputData!["Image"]);
        var output = outputImage.GetMat();
        var (_, sigma, min, max) = GetStatistics(output);
        Assert.True(
            output.Type() == MatType.CV_32FC1 && sigma == 0.0 && min == 0.0 && max == 0.0,
            $"Input {caseId}: expected finite CV_32FC1 zeros; " +
            $"actual type={output.Type()}, sigma={sigma:R}, min={min:R}, max={max:R}.");
        Assert.Equal(true, result.OutputData["SigmaDegenerate"]);
    }

    public static IEnumerable<object[]> NonFiniteSingleChannelValues()
    {
        yield return new object[] { "NaN", float.NaN };
        yield return new object[] { "PositiveInfinity", float.PositiveInfinity };
        yield return new object[] { "NegativeInfinity", float.NegativeInfinity };
    }

    [Theory]
    [MemberData(nameof(NonFiniteSingleChannelValues))]
    public async Task ExecuteAsync_ZScoreWithNonFiniteSingleChannelInput_ShouldFailFast(
        string caseId,
        float nonFiniteValue)
    {
        _ = caseId;
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object> { { "Method", "ZScore" } });
        using var image = CreateSingleChannelProbe("32FC1");
        image.GetMat().Set(0, 0, nonFiniteValue);

        var result = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        Assert.False(result.IsSuccess);
        Assert.Null(result.OutputData);
        Assert.StartsWith("IMAGE_NORMALIZE_NONFINITE_INPUT", result.ErrorMessage, StringComparison.Ordinal);
        Assert.Contains("Mode=ZScore:Gray", result.ErrorMessage, StringComparison.Ordinal);
        Assert.Contains("Input contains NaN or Infinity", result.ErrorMessage, StringComparison.Ordinal);
        Assert.DoesNotContain("OpenCV", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ExecuteAsync_ZScorePerChannelWithOneNonFiniteChannel_ShouldFailFastForWholeImage()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Method", "ZScore" },
            { "ColorMode", "PerChannel" }
        });
        using var image = CreateColorZScoreProbe("32FC3");
        var mat = image.GetMat();
        var pixel = mat.At<Vec3f>(1, 2);
        mat.Set(1, 2, new Vec3f(pixel.Item0, float.NaN, pixel.Item2));

        var result = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        Assert.False(result.IsSuccess);
        Assert.Null(result.OutputData);
        Assert.StartsWith("IMAGE_NORMALIZE_NONFINITE_INPUT", result.ErrorMessage, StringComparison.Ordinal);
        Assert.Contains("Mode=ZScore:PerChannel", result.ErrorMessage, StringComparison.Ordinal);
        Assert.Contains("Input contains NaN or Infinity", result.ErrorMessage, StringComparison.Ordinal);
        Assert.DoesNotContain("OpenCV", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("8UC3")]
    [InlineData("16UC3")]
    [InlineData("32FC3")]
    [InlineData("64FC3")]
    public async Task ExecuteAsync_ZScorePerChannel_ShouldStandardizeEachColorChannel(string caseId)
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Method", "ZScore" },
            { "ColorMode", "PerChannel" }
        });
        using var image = CreateColorZScoreProbe(caseId);

        var result = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        Assert.True(result.IsSuccess, result.ErrorMessage);
        using var outputImage = Assert.IsType<ImageWrapper>(result.OutputData!["Image"]);
        var output = outputImage.GetMat();
        Assert.Equal(MatType.CV_32FC3, output.Type());
        Assert.Equal(3, output.Channels());

        Cv2.Split(output, out var channels);
        try
        {
            for (var index = 0; index < channels.Length; index++)
            {
                var (mean, sigma, min, max) = GetStatistics(channels[index]);
                Assert.True(
                    Math.Abs(mean) <= 1e-5 && Math.Abs(sigma - 1.0) <= 1e-5 && min < 0.0 && max > 0.0,
                    $"Input {caseId}, channel {index}: expected mean=0 sigma=1 with signed values; " +
                    $"actual mean={mean:R}, sigma={sigma:R}, min={min:R}, max={max:R}.");
            }
        }
        finally
        {
            foreach (var channel in channels)
            {
                channel.Dispose();
            }
        }
    }

    [Fact]
    public async Task ExecuteAsync_ZScoreLumaOnlyColor_ShouldFailFastWithStableContractMessage()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Method", "ZScore" },
            { "ColorMode", "LumaOnly" }
        });
        using var image = CreateColorGradientImage();

        var result = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        Assert.False(result.IsSuccess);
        Assert.StartsWith("IMAGE_MODE_UNSUPPORTED", result.ErrorMessage, StringComparison.Ordinal);
        Assert.Contains("Mode=ZScore:LumaOnly", result.ErrorMessage, StringComparison.Ordinal);
        Assert.Contains("Verification=VerifiedRejection", result.ErrorMessage, StringComparison.Ordinal);
        Assert.DoesNotContain("OpenCV", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ExecuteAsync_WithSixteenBitColorInputInLumaOnlyMode_ShouldPreserveSixteenBitColorImage()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Method", "MinMax" },
            { "ColorMode", "LumaOnly" }
        });

        using var image = CreateColorGradientImage16U();
        var result = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        Assert.True(result.IsSuccess);
        using var outputImage = Assert.IsType<ImageWrapper>(result.OutputData!["Image"]);
        var outputMat = outputImage.GetMat();
        Assert.Equal(MatType.CV_16UC3, outputMat.Type());
        Assert.Equal(3, outputMat.Channels());

        var pixel = outputMat.At<Vec3w>(30, 40);
        Assert.False(pixel.Item0 == pixel.Item1 && pixel.Item1 == pixel.Item2);
        Assert.Equal("LumaOnly", result.OutputData["ColorMode"]);
    }

    [Theory]
    [InlineData("MinMax")]
    [InlineData("Histogram")]
    public async Task ExecuteAsync_64FColorLumaOnly_ShouldRejectBeforeOpenCv(string method)
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Method", method },
            { "ColorMode", "LumaOnly" }
        });
        using var image = CreateColorZScoreProbe("64FC3");

        var result = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        Assert.False(result.IsSuccess);
        Assert.StartsWith("IMAGE_MODE_DEPTH_UNSUPPORTED", result.ErrorMessage, StringComparison.Ordinal);
        Assert.DoesNotContain("OpenCV", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Assertion", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("MinMax", "CV_64FC1")]
    [InlineData("ZScore", "CV_32FC1")]
    [InlineData("Histogram", "CV_8UC1")]
    public async Task ExecuteAsync_64FGrayMatrix_ShouldMatchDeclaredOutput(string method, string outputType)
    {
        var sut = CreateSut();
        using var image = CreateSingleChannelProbe("64FC1");

        var result = await sut.ExecuteAsync(
            CreateOperator(new Dictionary<string, object> { { "Method", method } }),
            TestHelpers.CreateImageInputs(image));

        Assert.True(result.IsSuccess, result.ErrorMessage);
        using var output = Assert.IsType<ImageWrapper>(result.OutputData!["Image"]);
        Assert.Equal(outputType, output.GetMat().Type().ToString());
    }

    [Theory]
    [InlineData("MinMax", "CV_64FC3")]
    [InlineData("ZScore", "CV_32FC3")]
    [InlineData("Histogram", "CV_8UC3")]
    public async Task ExecuteAsync_64FColorPerChannelMatrix_ShouldMatchDeclaredOutput(string method, string outputType)
    {
        var sut = CreateSut();
        using var image = CreateColorZScoreProbe("64FC3");

        var result = await sut.ExecuteAsync(
            CreateOperator(new Dictionary<string, object>
            {
                { "Method", method },
                { "ColorMode", "PerChannel" }
            }),
            TestHelpers.CreateImageInputs(image));

        Assert.True(result.IsSuccess, result.ErrorMessage);
        using var output = Assert.IsType<ImageWrapper>(result.OutputData!["Image"]);
        Assert.Equal(outputType, output.GetMat().Type().ToString());
    }

    [Fact]
    public async Task ExecuteAsync_ZScore64FOutsideFloatRange_ShouldFailBeforeConversion()
    {
        var sut = CreateSut();
        using var mat = new Mat(2, 2, MatType.CV_64FC1, Scalar.All(double.MaxValue / 2.0));
        using var image = new ImageWrapper(mat.Clone());

        var result = await sut.ExecuteAsync(
            CreateOperator(new Dictionary<string, object> { { "Method", "ZScore" } }),
            TestHelpers.CreateImageInputs(image));

        Assert.False(result.IsSuccess);
        Assert.StartsWith("IMAGE_NORMALIZE_NONFINITE_INPUT", result.ErrorMessage, StringComparison.Ordinal);
        Assert.Contains("outside the representable CV_32F range", result.ErrorMessage, StringComparison.Ordinal);
        Assert.DoesNotContain("OpenCV", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ValidateParameters_WithInvalidMethod_ShouldReturnInvalid()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object> { { "Method", "CLAHE" } });
        Assert.False(sut.ValidateParameters(op).IsValid);
    }

    [Fact]
    public void Metadata_ZScoreShouldDisableRangeParametersAndDeclareDiagnostics()
    {
        var metadata = new OperatorMetadataScanner()
            .Scan()
            .Single(item => item.Type == OperatorType.ImageNormalize);
        var states = OperatorParameterConstraintEvaluator.ResolveStates(
                metadata,
                new Dictionary<string, object?> { ["Method"] = "ZScore" })
            .ToDictionary(item => item.Constraint.Parameter, StringComparer.OrdinalIgnoreCase);

        foreach (var parameter in new[] { "Alpha", "Beta" })
        {
            Assert.True(states[parameter].EffectiveDisabled);
            Assert.True(states[parameter].EffectiveIgnored);
            Assert.False(states[parameter].EffectiveVisible);
        }

        foreach (var output in new[] { "Method", "ColorMode", "Channels", "OutputMatType", "SigmaDegenerate" })
        {
            Assert.Contains(metadata.OutputPorts, port => port.Name == output && port.DataType != PortDataType.Any);
        }
    }

    private static ImageNormalizeOperator CreateSut()
    {
        return new ImageNormalizeOperator(Substitute.For<ILogger<ImageNormalizeOperator>>());
    }

    private static Operator CreateOperator(Dictionary<string, object>? parameters = null)
    {
        var op = new Operator("ImageNormalize", OperatorType.ImageNormalize, 0, 0);
        if (parameters != null)
        {
            foreach (var (k, v) in parameters)
            {
                op.AddParameter(new Parameter(Guid.NewGuid(), k, k, string.Empty, "string", v));
            }
        }

        return op;
    }

    private static ImageWrapper CreateGradientImage()
    {
        var mat = new Mat(80, 100, MatType.CV_8UC3);
        for (var y = 0; y < mat.Rows; y++)
        {
            for (var x = 0; x < mat.Cols; x++)
            {
                var v = (byte)(x * 255 / mat.Cols);
                mat.Set(y, x, new Vec3b(v, v, v));
            }
        }

        return new ImageWrapper(mat);
    }

    private static ImageWrapper CreateSingleChannelProbe(string caseId)
    {
        var values = new[] { 10, 20, 35, 50, 80, 120, 170, 230 };
        var mat = caseId switch
        {
            "8UC1" => new Mat(2, 4, MatType.CV_8UC1),
            "16UC1" => new Mat(2, 4, MatType.CV_16UC1),
            "32FC1" => new Mat(2, 4, MatType.CV_32FC1),
            "64FC1" => new Mat(2, 4, MatType.CV_64FC1),
            _ => throw new ArgumentOutOfRangeException(nameof(caseId), caseId, null)
        };

        for (var index = 0; index < values.Length; index++)
        {
            var y = index / mat.Cols;
            var x = index % mat.Cols;
            switch (caseId)
            {
                case "8UC1":
                    mat.Set(y, x, (byte)values[index]);
                    break;
                case "16UC1":
                    mat.Set(y, x, (ushort)(values[index] * 200));
                    break;
                case "32FC1":
                    mat.Set(y, x, (float)(values[index] / 37.0 - 3.0));
                    break;
                case "64FC1":
                    mat.Set(y, x, values[index] / 37.0 - 3.0);
                    break;
            }
        }

        return new ImageWrapper(mat);
    }

    private static ImageWrapper CreateConstantSingleChannelImage(string caseId)
    {
        var mat = caseId switch
        {
            "8UC1" => new Mat(5, 7, MatType.CV_8UC1, Scalar.All(37)),
            "16UC1" => new Mat(5, 7, MatType.CV_16UC1, Scalar.All(12345)),
            "32FC1" => new Mat(5, 7, MatType.CV_32FC1, Scalar.All(2.5)),
            "64FC1" => new Mat(5, 7, MatType.CV_64FC1, Scalar.All(2.5)),
            _ => throw new ArgumentOutOfRangeException(nameof(caseId), caseId, null)
        };
        return new ImageWrapper(mat);
    }

    private static ImageWrapper CreateColorZScoreProbe(string caseId)
    {
        var mat = caseId switch
        {
            "8UC3" => new Mat(4, 5, MatType.CV_8UC3),
            "16UC3" => new Mat(4, 5, MatType.CV_16UC3),
            "32FC3" => new Mat(4, 5, MatType.CV_32FC3),
            "64FC3" => new Mat(4, 5, MatType.CV_64FC3),
            _ => throw new ArgumentOutOfRangeException(nameof(caseId), caseId, null)
        };

        for (var y = 0; y < mat.Rows; y++)
        {
            for (var x = 0; x < mat.Cols; x++)
            {
                var index = y * mat.Cols + x;
                switch (caseId)
                {
                    case "8UC3":
                        mat.Set(y, x, new Vec3b(
                            (byte)(10 + index * 3),
                            (byte)(30 + index * 5),
                            (byte)(220 - index * 4)));
                        break;
                    case "16UC3":
                        mat.Set(y, x, new Vec3w(
                            (ushort)(1000 + index * 800),
                            (ushort)(5000 + index * 1200),
                            (ushort)(50000 - index * 900)));
                        break;
                    case "32FC3":
                        mat.Set(y, x, new Vec3f(
                            -2.0f + index * 0.25f,
                            1.0f + index * 0.75f,
                            8.0f - index * 0.4f));
                        break;
                    case "64FC3":
                        mat.Set(y, x, new Vec3d(
                            -2.0 + index * 0.25,
                            1.0 + index * 0.75,
                            8.0 - index * 0.4));
                        break;
                }
            }
        }

        return new ImageWrapper(mat);
    }

    private static (double Mean, double Sigma, double Min, double Max) GetStatistics(Mat mat)
    {
        Cv2.MeanStdDev(mat, out var mean, out var stdDev);
        double min;
        double max;
        Cv2.MinMaxLoc(mat, out min, out max);
        return (mean.Val0, stdDev.Val0, min, max);
    }

    private static ImageWrapper CreateColorGradientImage()
    {
        var mat = new Mat(60, 80, MatType.CV_8UC3);
        for (var y = 0; y < mat.Rows; y++)
        {
            for (var x = 0; x < mat.Cols; x++)
            {
                var blue = (byte)Math.Clamp(x * 255 / Math.Max(1, mat.Cols - 1), 0, 255);
                var green = (byte)Math.Clamp(y * 255 / Math.Max(1, mat.Rows - 1), 0, 255);
                var red = (byte)Math.Clamp(255 - ((x + y) * 255 / Math.Max(1, mat.Rows + mat.Cols - 2)), 0, 255);
                mat.Set(y, x, new Vec3b(blue, green, red));
            }
        }

        return new ImageWrapper(mat);
    }

    private static ImageWrapper CreateColorGradientImage16U()
    {
        var mat = new Mat(60, 80, MatType.CV_16UC3);
        for (var y = 0; y < mat.Rows; y++)
        {
            for (var x = 0; x < mat.Cols; x++)
            {
                var blue = (ushort)Math.Clamp(x * ushort.MaxValue / Math.Max(1, mat.Cols - 1), 0, ushort.MaxValue);
                var green = (ushort)Math.Clamp(y * ushort.MaxValue / Math.Max(1, mat.Rows - 1), 0, ushort.MaxValue);
                var red = (ushort)Math.Clamp(ushort.MaxValue - ((x + y) * ushort.MaxValue / Math.Max(1, mat.Rows + mat.Cols - 2)), 0, ushort.MaxValue);
                mat.Set(y, x, new Vec3w(blue, green, red));
            }
        }

        return new ImageWrapper(mat);
    }

    [Theory]
    [InlineData("MinMax", "32FC1", "MinMax:Gray")]
    [InlineData("Histogram", "32FC1", "Histogram:Gray")]
    [InlineData("MinMax", "64FC1", "MinMax:Gray")]
    [InlineData("Histogram", "64FC1", "Histogram:Gray")]
    public async Task ExecuteAsync_MinMaxAndHistogramWithNonFiniteFloatingInput_ShouldFailFast(
        string method,
        string caseId,
        string expectedMode)
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object> { { "Method", method } });
        using var image = CreateSingleChannelProbe(caseId);
        if (caseId == "32FC1")
        {
            image.GetMat().Set(0, 1, float.NaN);
        }
        else
        {
            image.GetMat().Set(0, 1, double.NegativeInfinity);
        }

        var result = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        Assert.False(result.IsSuccess);
        Assert.Null(result.OutputData);
        Assert.StartsWith("IMAGE_NORMALIZE_NONFINITE_INPUT", result.ErrorMessage, StringComparison.Ordinal);
        Assert.Contains($"Mode={expectedMode}", result.ErrorMessage, StringComparison.Ordinal);
        Assert.DoesNotContain("OpenCV", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ExecuteCoreAsync_DirectInvocationWithNonFiniteOrFloat32Overflow_ShouldFailClosedWithNonFiniteCode()
    {
        var probe = new DirectCoreImageNormalizeProbe(Substitute.For<ILogger<ImageNormalizeOperator>>());

        using (var float32Gray = CreateSingleChannelProbe("32FC1"))
        {
            float32Gray.GetMat().Set(1, 0, float.PositiveInfinity);
            var mmResult = await probe.InvokeCoreDirectlyAsync(
                CreateOperator(new Dictionary<string, object> { { "Method", "MinMax" } }),
                TestHelpers.CreateImageInputs(float32Gray));
            Assert.False(mmResult.IsSuccess);
            Assert.StartsWith("IMAGE_NORMALIZE_NONFINITE_INPUT", mmResult.ErrorMessage, StringComparison.Ordinal);
            Assert.Contains("Mode=MinMax:Gray", mmResult.ErrorMessage, StringComparison.Ordinal);
        }

        using (var bgra32 = new Mat(4, 4, MatType.CV_32FC4, new Scalar(0.2, 0.4, 0.6, 1.0)))
        {
            bgra32.Set(2, 2, new Vec4f(0.2f, 0.4f, 0.6f, float.NaN));
            using var bgraWrapper = new ImageWrapper(bgra32.Clone());
            var histResult = await probe.InvokeCoreDirectlyAsync(
                CreateOperator(new Dictionary<string, object>
                {
                    { "Method", "Histogram" },
                    { "ColorMode", "LumaOnly" }
                }),
                TestHelpers.CreateImageInputs(bgraWrapper));
            Assert.False(histResult.IsSuccess);
            Assert.StartsWith("IMAGE_NORMALIZE_NONFINITE_INPUT", histResult.ErrorMessage, StringComparison.Ordinal);
            Assert.Contains("Mode=Histogram:LumaOnly", histResult.ErrorMessage, StringComparison.Ordinal);
        }

        using (var huge64 = new Mat(2, 2, MatType.CV_64FC1, Scalar.All(double.MaxValue / 2.0)))
        using (var hugeWrapper = new ImageWrapper(huge64.Clone()))
        {
            var zResult = await probe.InvokeCoreDirectlyAsync(
                CreateOperator(new Dictionary<string, object> { { "Method", "ZScore" } }),
                TestHelpers.CreateImageInputs(hugeWrapper));
            Assert.False(zResult.IsSuccess);
            Assert.StartsWith("IMAGE_NORMALIZE_NONFINITE_INPUT", zResult.ErrorMessage, StringComparison.Ordinal);
            Assert.Contains("outside the representable CV_32F range", zResult.ErrorMessage, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("zscore", "ZScore")]
    [InlineData("histogram", "Histogram")]
    public async Task ExecuteAsync_NonMinMaxModesWithMalformedHiddenAlphaBeta_ShouldIgnoreHiddenRangeAndSucceed(
        string rawMethod,
        string expectedCanonicalMethod)
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Method", rawMethod },
            { "Alpha", "invalid_hidden_alpha" },
            { "Beta", "NaN" },
            { "ColorMode", "perchannel" }
        });
        using var image = CreateColorGradientImage();

        var result = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        Assert.True(result.IsSuccess, result.ErrorMessage);
        using var outputImage = Assert.IsType<ImageWrapper>(result.OutputData!["Image"]);
        Assert.Equal(expectedCanonicalMethod, result.OutputData["Method"]);
        Assert.Equal("PerChannel", result.OutputData["ColorMode"]);
        Assert.Equal(3, outputImage.GetMat().Channels());
    }

    [Theory]
    [InlineData(100.0, 100.0)]
    [InlineData(255.0, 0.0)]
    [InlineData(-20000.0, 255.0)]
    public async Task ExecuteAsync_MinMaxWithDegenerateInvertedOrOutOfBoundsRange_ShouldFailClosed(
        double alpha,
        double beta)
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Method", "MinMax" },
            { "Alpha", alpha },
            { "Beta", beta }
        });
        using var image = CreateSingleChannelProbe("8UC1");

        var result = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        Assert.False(result.IsSuccess);
    }

    [Fact]
    public async Task ExecuteAsync_FourChannelBgra16UAnd32FLumaOnly_ShouldPreserveAlphaInMinMaxAndScaleDeterministicallyInHistogram()
    {
        var sut = CreateSut();

        using (var bgra16 = CreateBgraGradient16U(alphaValue: 23387))
        {
            var mm16 = await sut.ExecuteAsync(
                CreateOperator(new Dictionary<string, object>
                {
                    { "Method", "MinMax" },
                    { "ColorMode", "LumaOnly" }
                }),
                TestHelpers.CreateImageInputs(bgra16));
            Assert.True(mm16.IsSuccess, mm16.ErrorMessage);
            using var mm16Img = Assert.IsType<ImageWrapper>(mm16.OutputData!["Image"]);
            Assert.Equal(MatType.CV_16UC4, mm16Img.GetMat().Type());
            Assert.Equal((ushort)23387, mm16Img.GetMat().At<Vec4w>(6, 8).Item3);
        }

        using (var bgra16ForHist = CreateBgraGradient16U(alphaValue: 23387))
        {
            var hist16 = await sut.ExecuteAsync(
                CreateOperator(new Dictionary<string, object>
                {
                    { "Method", "Histogram" },
                    { "ColorMode", "LumaOnly" }
                }),
                TestHelpers.CreateImageInputs(bgra16ForHist));
            Assert.True(hist16.IsSuccess, hist16.ErrorMessage);
            using var hist16Img = Assert.IsType<ImageWrapper>(hist16.OutputData!["Image"]);
            Assert.Equal(MatType.CV_8UC4, hist16Img.GetMat().Type());
            Assert.Equal((byte)91, hist16Img.GetMat().At<Vec4b>(6, 8).Item3);
        }

        using (var bgra32 = CreateBgraGradient32F(alphaValue: 0.5f))
        {
            var mm32 = await sut.ExecuteAsync(
                CreateOperator(new Dictionary<string, object>
                {
                    { "Method", "MinMax" },
                    { "ColorMode", "LumaOnly" }
                }),
                TestHelpers.CreateImageInputs(bgra32));
            Assert.True(mm32.IsSuccess, mm32.ErrorMessage);
            using var mm32Img = Assert.IsType<ImageWrapper>(mm32.OutputData!["Image"]);
            Assert.Equal(MatType.CV_32FC4, mm32Img.GetMat().Type());
            Assert.Equal(0.5f, mm32Img.GetMat().At<Vec4f>(6, 8).Item3, 4);
        }

        using (var bgra32ForHist = CreateBgraGradient32F(alphaValue: 0.5f))
        {
            var hist32 = await sut.ExecuteAsync(
                CreateOperator(new Dictionary<string, object>
                {
                    { "Method", "Histogram" },
                    { "ColorMode", "LumaOnly" }
                }),
                TestHelpers.CreateImageInputs(bgra32ForHist));
            Assert.True(hist32.IsSuccess, hist32.ErrorMessage);
            using var hist32Img = Assert.IsType<ImageWrapper>(hist32.OutputData!["Image"]);
            Assert.Equal(MatType.CV_8UC4, hist32Img.GetMat().Type());
            Assert.Equal((byte)128, hist32Img.GetMat().At<Vec4b>(6, 8).Item3);
        }
    }

    [Theory]
    [InlineData("8UC1")]
    [InlineData("16UC1")]
    [InlineData("32FC1")]
    [InlineData("64FC1")]
    public async Task ExecuteAsync_ConstantImageInMinMaxAndHistogram_ShouldReturnFiniteConstantWithoutDivisionByZero(string caseId)
    {
        var sut = CreateSut();

        using (var mmInput = CreateConstantSingleChannelImage(caseId))
        {
            var mmResult = await sut.ExecuteAsync(
                CreateOperator(new Dictionary<string, object> { { "Method", "MinMax" } }),
                TestHelpers.CreateImageInputs(mmInput));
            Assert.True(mmResult.IsSuccess, mmResult.ErrorMessage);
            using var mmOut = Assert.IsType<ImageWrapper>(mmResult.OutputData!["Image"]);
            Assert.True(Cv2.CheckRange(mmOut.GetMat(), quiet: true));
            var (_, sigma, min, max) = GetStatistics(mmOut.GetMat());
            Assert.Equal(0.0, sigma, 6);
            Assert.Equal(0.0, min, 6);
            Assert.Equal(0.0, max, 6);
        }

        using (var histInput = CreateConstantSingleChannelImage(caseId))
        {
            var histResult = await sut.ExecuteAsync(
                CreateOperator(new Dictionary<string, object> { { "Method", "Histogram" } }),
                TestHelpers.CreateImageInputs(histInput));
            Assert.True(histResult.IsSuccess, histResult.ErrorMessage);
            using var histOut = Assert.IsType<ImageWrapper>(histResult.OutputData!["Image"]);
            Assert.Equal(MatType.CV_8UC1, histOut.GetMat().Type());
            var (_, sigma, min, max) = GetStatistics(histOut.GetMat());
            Assert.Equal(0.0, sigma, 6);
            Assert.Equal(min, max);
            Assert.True(min > 0.0);
        }
    }

    [Fact]
    public async Task ExecuteAsync_64FSubnormalSmallRangeInMinMaxAndHistogram_ShouldReturnFiniteExactValuesWithoutNaN()
    {
        var sut = CreateSut();

        using (var grayMat = new Mat(1, 3, MatType.CV_64FC1))
        {
            grayMat.Set(0, 0, 1e-310);
            grayMat.Set(0, 1, 1.5e-310);
            grayMat.Set(0, 2, 2e-310);

            using (var mmGrayInput = new ImageWrapper(grayMat.Clone()))
            {
                var mmGrayResult = await sut.ExecuteAsync(
                    CreateOperator(new Dictionary<string, object> { { "Method", "MinMax" } }),
                    TestHelpers.CreateImageInputs(mmGrayInput));

                Assert.True(mmGrayResult.IsSuccess, mmGrayResult.ErrorMessage);
                using var mmGrayOut = Assert.IsType<ImageWrapper>(mmGrayResult.OutputData!["Image"]);
                var outMat = mmGrayOut.GetMat();
                Assert.Equal(MatType.CV_64FC1, outMat.Type());
                Assert.True(Cv2.CheckRange(outMat, quiet: true));
                Assert.Equal(0.0, outMat.At<double>(0, 0), 12);
                Assert.Equal(0.5, outMat.At<double>(0, 1), 12);
                Assert.Equal(1.0, outMat.At<double>(0, 2), 12);
            }

            using (var histGrayInput = new ImageWrapper(grayMat.Clone()))
            {
                var histGrayResult = await sut.ExecuteAsync(
                    CreateOperator(new Dictionary<string, object> { { "Method", "Histogram" } }),
                    TestHelpers.CreateImageInputs(histGrayInput));

                Assert.True(histGrayResult.IsSuccess, histGrayResult.ErrorMessage);
                using var histGrayOut = Assert.IsType<ImageWrapper>(histGrayResult.OutputData!["Image"]);
                var outMat = histGrayOut.GetMat();
                Assert.Equal(MatType.CV_8UC1, outMat.Type());
                Assert.Equal((byte)0, outMat.At<byte>(0, 0));
                Assert.Equal((byte)128, outMat.At<byte>(0, 1));
                Assert.Equal((byte)255, outMat.At<byte>(0, 2));
            }
        }

        using (var colorMat = new Mat(1, 3, MatType.CV_64FC3))
        {
            colorMat.Set(0, 0, new Vec3d(1e-310, 3.0 * double.Epsilon, -2e-315));
            colorMat.Set(0, 1, new Vec3d(1.5e-310, 2.0 * double.Epsilon, -1.5e-315));
            colorMat.Set(0, 2, new Vec3d(2e-310, double.Epsilon, -1e-315));

            using (var mmColorInput = new ImageWrapper(colorMat.Clone()))
            {
                var mmColorResult = await sut.ExecuteAsync(
                    CreateOperator(new Dictionary<string, object>
                    {
                        { "Method", "MinMax" },
                        { "ColorMode", "PerChannel" },
                        { "Alpha", -10.0 },
                        { "Beta", 10.0 }
                    }),
                    TestHelpers.CreateImageInputs(mmColorInput));

                Assert.True(mmColorResult.IsSuccess, mmColorResult.ErrorMessage);
                using var mmColorOut = Assert.IsType<ImageWrapper>(mmColorResult.OutputData!["Image"]);
                var outMat = mmColorOut.GetMat();
                Assert.Equal(MatType.CV_64FC3, outMat.Type());
                Assert.True(Cv2.CheckRange(outMat, quiet: true));
                var p0 = outMat.At<Vec3d>(0, 0);
                var p1 = outMat.At<Vec3d>(0, 1);
                var p2 = outMat.At<Vec3d>(0, 2);
                Assert.Equal(-10.0, p0.Item0, 9);
                Assert.Equal(10.0, p0.Item1, 9);
                Assert.Equal(-10.0, p0.Item2, 9);
                Assert.Equal(0.0, p1.Item0, 9);
                Assert.Equal(0.0, p1.Item1, 9);
                Assert.Equal(0.0, p1.Item2, 9);
                Assert.Equal(10.0, p2.Item0, 9);
                Assert.Equal(-10.0, p2.Item1, 9);
                Assert.Equal(10.0, p2.Item2, 9);
            }
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithPipeLabeledAndTrimmedEnumParameters_ShouldMatchValidateParameters()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Method", "MinMax|极值范围映射" },
            { "ColorMode", " PerChannel|逐通道独立处理 " },
            { "Alpha", 0.0 },
            { "Beta", 255.0 }
        });

        Assert.True(sut.ValidateParameters(op).IsValid);

        using var mat = new Mat(4, 4, MatType.CV_8UC3, new Scalar(10, 20, 30));
        mat.Set(0, 0, new Vec3b(100, 120, 140));
        using var wrapper = new ImageWrapper(mat.Clone());
        var result = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(wrapper));

        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.Equal("MinMax", result.OutputData!["Method"]);
        Assert.Equal("PerChannel", result.OutputData["ColorMode"]);
        using var outputImage = Assert.IsType<ImageWrapper>(result.OutputData["Image"]);
        Assert.Equal(MatType.CV_8UC3, outputImage.GetMat().Type());
    }

    private static ImageWrapper CreateBgraGradient16U(ushort alphaValue)
    {
        var mat = new Mat(16, 20, MatType.CV_16UC4);
        for (var y = 0; y < mat.Rows; y++)
        {
            for (var x = 0; x < mat.Cols; x++)
            {
                var b = (ushort)(x * 3000);
                var g = (ushort)(y * 3500);
                var r = (ushort)(60000 - (x + y) * 1500);
                mat.Set(y, x, new Vec4w(b, g, r, alphaValue));
            }
        }

        return new ImageWrapper(mat);
    }

    private static ImageWrapper CreateBgraGradient32F(float alphaValue)
    {
        var mat = new Mat(16, 20, MatType.CV_32FC4);
        for (var y = 0; y < mat.Rows; y++)
        {
            for (var x = 0; x < mat.Cols; x++)
            {
                var b = x / 20.0f;
                var g = y / 16.0f;
                var r = 1.0f - ((x + y) / 36.0f);
                mat.Set(y, x, new Vec4f(b, g, r, alphaValue));
            }
        }

        return new ImageWrapper(mat);
    }

    private sealed class DirectCoreImageNormalizeProbe : ImageNormalizeOperator
    {
        public DirectCoreImageNormalizeProbe(ILogger<ImageNormalizeOperator> logger) : base(logger)
        {
        }

        public Task<Core.Operators.OperatorExecutionOutput> InvokeCoreDirectlyAsync(
            Operator @operator,
            Dictionary<string, object>? inputs,
            CancellationToken cancellationToken = default) =>
            ExecuteCoreAsync(@operator, inputs, cancellationToken);
    }
}
