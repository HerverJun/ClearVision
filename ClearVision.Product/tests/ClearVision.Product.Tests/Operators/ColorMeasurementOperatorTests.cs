using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.ImageProcessing;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;
using OpenCvSharp;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Measurement, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
[Trait("Category", "Sprint5_Phase2")]
public class ColorMeasurementOperatorTests
{
    [Fact]
    public void OperatorType_ShouldBeColorMeasurement()
    {
        CreateSut().OperatorType.Should().Be(OperatorType.ColorMeasurement);
    }

    [Fact]
    public async Task ExecuteAsync_LabDeltaEMode_ShouldReturnDeltaEAndLabMean()
    {
        var sut = CreateSut();
        var referenceLab = CieLabConverter.BgrToLab(20, 40, 180);
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["MeasurementMode"] = "LabDeltaE",
            ["DeltaEMethod"] = "CIEDE2000",
            ["RoiW"] = 40,
            ["RoiH"] = 40
        });

        using var image = CreateSolidColorImage(new Scalar(30, 30, 200));
        var inputs = TestHelpers.CreateImageInputs(image);
        inputs["ReferenceColor"] = new Dictionary<string, object>
        {
            ["L"] = referenceLab.L,
            ["A"] = referenceLab.A,
            ["B"] = referenceLab.B
        };

        var result = await sut.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData.Should().ContainKey("LabMean");
        var expectedLab = CieLabConverter.BgrToLab(30, 30, 200);
        var expectedDeltaE = ColorDifference.DeltaE00(expectedLab, referenceLab);
        var labMean = result.OutputData!["LabMean"].Should().BeOfType<Dictionary<string, object>>().Subject;
        Convert.ToDouble(labMean["L"]).Should().BeApproximately(expectedLab.L, 1e-6);
        Convert.ToDouble(labMean["A"]).Should().BeApproximately(expectedLab.A, 1e-6);
        Convert.ToDouble(labMean["B"]).Should().BeApproximately(expectedLab.B, 1e-6);
        Convert.ToDouble(result.OutputData["DeltaE"]).Should().BeApproximately(expectedDeltaE, 1e-6);
        Convert.ToDouble(result.OutputData["DeltaEStdDev"]).Should().BeApproximately(0.0, 1e-9);
        Convert.ToDouble(result.OutputData["DeltaEStdError"]).Should().BeApproximately(0.0, 1e-9);
        result.OutputData["MeasurementMode"].Should().Be("LabDeltaE");
    }

    [Fact]
    public async Task ExecuteAsync_HsvStatsMode_ShouldUseCircularHueMean()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["MeasurementMode"] = "HsvStats"
        });

        using var image = CreateHueWrapImage();
        var result = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["MeasurementMode"].Should().Be("HsvStats");
        result.OutputData["HueValid"].Should().Be(true);
        var hueMean = Convert.ToDouble(result.OutputData["HueMean"]);
        (hueMean < 20.0 || hueMean > 340.0).Should().BeTrue();
        Convert.ToDouble(result.OutputData["HueCircularStdDeg"]).Should().BeLessThan(5.0);
        Convert.ToDouble(result.OutputData["UncertaintyPx"]).Should().BeLessThan(1.0);
        double.IsNaN(Convert.ToDouble(result.OutputData["DeltaE"])).Should().BeTrue();
    }

    [Fact]
    public void ValidateParameters_WithInvalidMeasurementMode_ShouldReturnInvalid()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object> { ["MeasurementMode"] = "RGB" });
        sut.ValidateParameters(op).IsValid.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_LabDeltaEMode_ShouldKeepBgra16BitAndFloat32ColorimetricallyConsistent()
    {
        var sut = CreateSut();
        const byte b8 = 30, g8 = 110, r8 = 210;
        var referenceLab = CieLabConverter.BgrToLab(20, 90, 180);
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["MeasurementMode"] = "LabDeltaE",
            ["DeltaEMethod"] = "CIEDE2000",
            ["RefL"] = referenceLab.L,
            ["RefA"] = referenceLab.A,
            ["RefB"] = referenceLab.B
        });

        using var bgr8 = new ImageWrapper(new Mat(32, 32, MatType.CV_8UC3, new Scalar(b8, g8, r8)));
        using var bgra8 = new ImageWrapper(new Mat(32, 32, MatType.CV_8UC4, new Scalar(b8, g8, r8, 128)));
        using var bgr16 = new ImageWrapper(new Mat(32, 32, MatType.CV_16UC3, new Scalar(b8 * 257, g8 * 257, r8 * 257)));
        using var bgr32F = new ImageWrapper(new Mat(32, 32, MatType.CV_32FC3, new Scalar(b8 / 255.0, g8 / 255.0, r8 / 255.0)));

        var res8 = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(bgr8));
        var resBgra = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(bgra8));
        var res16 = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(bgr16));
        var res32F = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(bgr32F));

        try
        {
            res8.IsSuccess.Should().BeTrue(res8.ErrorMessage);
            resBgra.IsSuccess.Should().BeTrue(resBgra.ErrorMessage);
            res16.IsSuccess.Should().BeTrue(res16.ErrorMessage);
            res32F.IsSuccess.Should().BeTrue(res32F.ErrorMessage);

            var deltaE8 = Convert.ToDouble(res8.OutputData!["DeltaE"]);
            Convert.ToDouble(resBgra.OutputData!["DeltaE"]).Should().BeApproximately(deltaE8, 1e-9);
            Convert.ToDouble(res16.OutputData!["DeltaE"]).Should().BeApproximately(deltaE8, 1e-9);
            Convert.ToDouble(res32F.OutputData!["DeltaE"]).Should().BeApproximately(deltaE8, 1e-4);
        }
        finally
        {
            DisposeOutputImage(res8);
            DisposeOutputImage(resBgra);
            DisposeOutputImage(res16);
            DisposeOutputImage(res32F);
        }
    }

    [Fact]
    public async Task ExecuteAsync_HsvStatsMode_With16BitFloat32AndAchromaticGray_ShouldScaleConsistentlyAndIgnoreInvalidLabParams()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["MeasurementMode"] = "HsvStats",
            ["DeltaEMethod"] = "UNSUPPORTED_METHOD",
            ["RefL"] = "NaN",
            ["RefA"] = "Infinity"
        });

        // Pure orange-red (B=30, G=120, R=210) -> Hue = 30 deg, S = 180/210 * 100, V = 210/255 * 100
        using var bgr16 = new ImageWrapper(new Mat(24, 24, MatType.CV_16UC3, new Scalar(30 * 257, 120 * 257, 210 * 257)));
        using var bgr32F = new ImageWrapper(new Mat(24, 24, MatType.CV_32FC3, new Scalar(30 / 255.0, 120 / 255.0, 210 / 255.0)));
        using var gray16 = new ImageWrapper(new Mat(24, 24, MatType.CV_16UC1, new Scalar(128 * 257)));

        var res16 = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(bgr16));
        var res32F = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(bgr32F));
        var resGray16 = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(gray16));

        try
        {
            res16.IsSuccess.Should().BeTrue(res16.ErrorMessage);
            res32F.IsSuccess.Should().BeTrue(res32F.ErrorMessage);
            resGray16.IsSuccess.Should().BeTrue(resGray16.ErrorMessage);

            res16.OutputData!["HueValid"].Should().Be(true);
            Convert.ToDouble(res16.OutputData["HueMean"]).Should().BeApproximately(30.0, 1e-4);
            Convert.ToDouble(res32F.OutputData!["HueMean"]).Should().BeApproximately(30.0, 1e-4);
            Convert.ToDouble(res16.OutputData["SaturationMean"]).Should().BeApproximately((180.0 / 210.0) * 100.0, 1e-4);
            Convert.ToDouble(res32F.OutputData["SaturationMean"]).Should().BeApproximately((180.0 / 210.0) * 100.0, 1e-3);
            Convert.ToDouble(res16.OutputData["ValueMean"]).Should().BeApproximately((210.0 / 255.0) * 100.0, 1e-4);

            resGray16.OutputData!["HueValid"].Should().Be(false);
            double.IsNaN(Convert.ToDouble(resGray16.OutputData["HueMean"])).Should().BeTrue();
            Convert.ToDouble(resGray16.OutputData["SaturationMean"]).Should().BeApproximately(0.0, 1e-9);
        }
        finally
        {
            DisposeOutputImage(res16);
            DisposeOutputImage(res32F);
            DisposeOutputImage(resGray16);
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithoutReferenceColorOrExplicitRefParams_ShouldDefaultReferenceToZeroLab()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["MeasurementMode"] = "LabDeltaE",
            ["DeltaEMethod"] = "CIE76"
        });

        using var white = CreateSolidColorImage(new Scalar(255, 255, 255));
        var result = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(white));

        try
        {
            result.IsSuccess.Should().BeTrue(result.ErrorMessage);
            var refLab = result.OutputData!["ReferenceLab"].Should().BeOfType<Dictionary<string, object>>().Subject;
            Convert.ToDouble(refLab["L"]).Should().Be(0.0);
            Convert.ToDouble(refLab["A"]).Should().Be(0.0);
            Convert.ToDouble(refLab["B"]).Should().Be(0.0);
            Convert.ToDouble(result.OutputData["DeltaE"]).Should().BeApproximately(100.0, 0.05);
        }
        finally
        {
            DisposeOutputImage(result);
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithOutOfBoundsOrNegativeRoiOrNonFiniteRef_ShouldReturnFailure()
    {
        var sut = CreateSut();

        using var img1 = CreateSolidColorImage(new Scalar(50, 100, 150));
        var outOfBoundsOp = CreateOperator(new Dictionary<string, object>
        {
            ["RoiX"] = 80,
            ["RoiY"] = 80,
            ["RoiW"] = 20,
            ["RoiH"] = 20
        });
        var outOfBoundsResult = await sut.ExecuteAsync(outOfBoundsOp, TestHelpers.CreateImageInputs(img1));
        outOfBoundsResult.IsSuccess.Should().BeFalse();

        using var img2 = CreateSolidColorImage(new Scalar(50, 100, 150));
        var negativeRoiOp = CreateOperator(new Dictionary<string, object>
        {
            ["RoiW"] = -10
        });
        var negativeRoiResult = await sut.ExecuteAsync(negativeRoiOp, TestHelpers.CreateImageInputs(img2));
        negativeRoiResult.IsSuccess.Should().BeFalse();

        using var img3 = CreateSolidColorImage(new Scalar(50, 100, 150));
        var nonFiniteRefOp = CreateOperator(new Dictionary<string, object>
        {
            ["MeasurementMode"] = "LabDeltaE",
            ["RefL"] = "Infinity"
        });
        var nonFiniteResult = await sut.ExecuteAsync(nonFiniteRefOp, TestHelpers.CreateImageInputs(img3));
        nonFiniteResult.IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_WithCancelledToken_ShouldThrowOperationCanceledException()
    {
        var sut = CreateSut();
        var op = CreateOperator();
        using var image = CreateSolidColorImage(new Scalar(30, 30, 200));
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var act = async () => await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(image), cts.Token);
        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    private static void DisposeOutputImage(OperatorExecutionOutput result)
    {
        if (result.OutputData != null &&
            result.OutputData.TryGetValue("Image", out var outImg) &&
            outImg is ImageWrapper wrapper)
        {
            wrapper.Dispose();
        }
    }

    private static ColorMeasurementOperator CreateSut()
    {
        return new ColorMeasurementOperator(Substitute.For<ILogger<ColorMeasurementOperator>>());
    }

    private static Operator CreateOperator(Dictionary<string, object>? parameters = null)
    {
        var op = new Operator("ColorMeasurement", OperatorType.ColorMeasurement, 0, 0);
        if (parameters != null)
        {
            foreach (var (name, value) in parameters)
            {
                op.AddParameter(new Parameter(Guid.NewGuid(), name, name, string.Empty, "string", value));
            }
        }

        return op;
    }

    private static ImageWrapper CreateSolidColorImage(Scalar bgr)
    {
        return new ImageWrapper(new Mat(60, 60, MatType.CV_8UC3, bgr));
    }

    private static ImageWrapper CreateHueWrapImage()
    {
        using var hsv = new Mat(60, 60, MatType.CV_8UC3);
        for (var y = 0; y < hsv.Rows; y++)
        {
            for (var x = 0; x < hsv.Cols; x++)
            {
                hsv.Set(y, x, x < 30 ? new Vec3b(1, 255, 255) : new Vec3b(179, 255, 255));
            }
        }

        var mat = new Mat();
        Cv2.CvtColor(hsv, mat, ColorConversionCodes.HSV2BGR);
        return new ImageWrapper(mat);
    }
}
