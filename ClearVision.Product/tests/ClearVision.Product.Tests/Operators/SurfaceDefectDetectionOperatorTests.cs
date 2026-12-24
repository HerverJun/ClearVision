using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using Microsoft.Extensions.Logging;
using NSubstitute;
using OpenCvSharp;
using Xunit;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Detection, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
[Trait("Category", "Sprint5_Phase2")]
public class SurfaceDefectDetectionOperatorTests
{
    [Fact]
    public void OperatorType_ShouldBeSurfaceDefectDetection()
    {
        var sut = CreateSut();
        Assert.Equal(OperatorType.SurfaceDefectDetection, sut.OperatorType);
    }

    [Fact]
    public async Task ExecuteAsync_ReferenceDiffMode_ShouldDetectDefect()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Method", "ReferenceDiff" },
            { "Threshold", 10.0 },
            { "MinArea", 20 },
            { "MaxArea", 100000 },
            { "MorphCleanSize", 3 },
            { "ThresholdMode", "Auto" },
            { "AlignmentMode", "None" }
        });

        using var source = CreateSourceWithDefect();
        using var reference = CreateReferenceImage();
        var inputs = TestHelpers.CreateImageInputs(source);
        inputs["Reference"] = reference;

        var result = await sut.ExecuteAsync(op, inputs);

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.OutputData);
        Assert.True(Convert.ToInt32(result.OutputData!["DefectCount"]) >= 1);
        Assert.True(result.OutputData.ContainsKey("DefectMask"));
        Assert.True(result.OutputData.ContainsKey("ResponseImage"));
        Assert.True(result.OutputData.ContainsKey("AlignmentScore"));
        Assert.True(result.OutputData.ContainsKey("Diagnostics"));
    }

    [Fact]
    public async Task ExecuteAsync_WithBgraReferenceDiffInputs_ShouldDetectDefect()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Method", "ReferenceDiff" },
            { "Threshold", 10.0 },
            { "MinArea", 20 },
            { "MaxArea", 100000 },
            { "MorphCleanSize", 1 },
            { "ThresholdMode", "Auto" },
            { "AlignmentMode", "None" }
        });

        using var source = CreateBgraSourceWithDefect();
        using var reference = CreateBgraReferenceImage();
        var inputs = TestHelpers.CreateImageInputs(source);
        inputs["Reference"] = reference;

        var result = await sut.ExecuteAsync(op, inputs);

        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.NotNull(result.OutputData);
        Assert.True(Convert.ToInt32(result.OutputData!["DefectCount"]) >= 1);
        var output = Assert.IsType<ImageWrapper>(result.OutputData["Image"]);
        Assert.Equal(3, output.MatReadOnly.Channels());
    }

    [Fact]
    public async Task ExecuteAsync_WithRobustStatsAndCloseOnlyMorph_ShouldExposeMorphDiagnostics()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Method", "GradientMagnitude" },
            { "ThresholdMode", "ReferenceStats" },
            { "RobustReferenceStats", true },
            { "ResponseNormalizeMode", "PercentileClip" },
            { "MorphMode", "CloseOnly" },
            { "MorphCleanSize", 3 },
            { "MinArea", 1 },
            { "MaxArea", 100000 }
        });

        using var source = CreateSourceWithDefect();
        var result = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(source));

        Assert.True(result.IsSuccess, result.ErrorMessage);
        var diagnostics = Assert.IsType<Dictionary<string, object>>(result.OutputData!["Diagnostics"]);
        Assert.Equal("PercentileClip", Convert.ToString(diagnostics["ResponseNormalizeMode"]));
        Assert.Equal("CloseOnly", Convert.ToString(diagnostics["MorphMode"]));
        Assert.True(Convert.ToBoolean(diagnostics["RobustReferenceStats"]));
        Assert.True(Convert.ToInt32(diagnostics["CandidateAreaBeforeMorph"]) >= 0);
        Assert.True(Convert.ToInt32(diagnostics["CandidateAreaAfterMorph"]) >= 0);
    }

    [Fact]
    public async Task ExecuteAsync_WithTaxonomyV2CandidateProfile_ShouldApplyDefaultOffProfile()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "EnableCandidateProfile", true },
            { "CandidateProfile", "taxonomy_v2" },
            { "Threshold", 10.0 }
        });

        using var source = CreateLowContrastLineDefect();
        var result = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(source));

        Assert.True(result.IsSuccess, result.ErrorMessage);
        var diagnostics = Assert.IsType<Dictionary<string, object>>(result.OutputData!["Diagnostics"]);
        Assert.True(Convert.ToBoolean(diagnostics["CandidateProfileEnabled"]));
        Assert.True(Convert.ToBoolean(diagnostics["CandidateProfileApplied"]));
        Assert.Equal("taxonomy_v2", Convert.ToString(diagnostics["CandidateProfile"]));
        Assert.Equal("ShapeAndResponseStats", Convert.ToString(diagnostics["ComponentFilterMode"]));
        Assert.True(Convert.ToDouble(diagnostics["AppliedThreshold"]) >= 15.0);
    }

    [Fact]
    public async Task ExecuteAsync_WithShapeAndResponseStats_ShouldRejectSmallRoundTextureNoise()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Method", "LocalContrast" },
            { "ThresholdMode", "Manual" },
            { "Threshold", 15.0 },
            { "MinArea", 1 },
            { "MaxArea", 100000 },
            { "MorphCleanSize", 1 },
            { "ComponentFilterMode", "ShapeAndResponseStats" },
            { "SmallNoiseAreaMax", 100 },
            { "MinElongationForSmallComponent", 3.0 }
        });

        using var source = CreateSmallRoundTextureNoise();
        var result = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(source));

        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.Equal(0, Convert.ToInt32(result.OutputData!["DefectCount"]));
        var diagnostics = Assert.IsType<Dictionary<string, object>>(result.OutputData["Diagnostics"]);
        Assert.True(Convert.ToInt32(diagnostics["ComponentShapeRejectedCount"]) >= 1);
    }

    [Fact]
    public async Task ExecuteAsync_WithCompactNoiseFeatures_ShouldRejectCircularFilledNoise()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Method", "LocalContrast" },
            { "ThresholdMode", "Manual" },
            { "Threshold", 15.0 },
            { "MinArea", 1 },
            { "MaxArea", 100000 },
            { "MorphCleanSize", 1 },
            { "ComponentFilterMode", "ShapeAndResponseStats" },
            { "SmallNoiseAreaMax", 0 },
            { "MinElongationForSmallComponent", 0.0 },
            { "CompactNoiseAreaMax", 100 },
            { "CompactNoiseCircularityMin", 0.6 },
            { "CompactNoiseFillRatioMin", 0.35 }
        });

        using var source = CreateSmallRoundTextureNoise();
        var result = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(source));

        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.Equal(0, Convert.ToInt32(result.OutputData!["DefectCount"]));
        var diagnostics = Assert.IsType<Dictionary<string, object>>(result.OutputData["Diagnostics"]);
        Assert.True(Convert.ToInt32(diagnostics["ComponentCompactNoiseRejectedCount"]) >= 1);
    }

    [Fact]
    public async Task ExecuteAsync_WithLocalProminenceFeature_ShouldRejectFlatTextureResponse()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Method", "LocalContrast" },
            { "ThresholdMode", "Manual" },
            { "Threshold", 15.0 },
            { "MinArea", 1 },
            { "MaxArea", 100000 },
            { "MorphCleanSize", 1 },
            { "ComponentFilterMode", "ShapeAndResponseStats" },
            { "CompactNoiseAreaMax", 100 },
            { "MinLocalResponseProminence", 255.0 }
        });

        using var source = CreateSmallRoundTextureNoise();
        var result = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(source));

        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.Equal(0, Convert.ToInt32(result.OutputData!["DefectCount"]));
        var diagnostics = Assert.IsType<Dictionary<string, object>>(result.OutputData["Diagnostics"]);
        Assert.True(Convert.ToInt32(diagnostics["ComponentLocalProminenceRejectedCount"]) >= 1);
    }

    [Fact]
    public async Task ExecuteAsync_WithUnsupportedChannelCount_ShouldReturnClearFailure()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Method", "GradientMagnitude" }
        });

        using var image = CreateTwoChannelImage();
        var result = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        Assert.False(result.IsSuccess);
        Assert.StartsWith("IMAGE_CHANNELS_UNSUPPORTED:", result.ErrorMessage, StringComparison.Ordinal);
        Assert.Contains("OperatorType=SurfaceDefectDetection", result.ErrorMessage, StringComparison.Ordinal);
        Assert.Contains("InputMatType=CV_8UC2", result.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExecuteAsync_WithShiftedReference_ShouldExposeAcceptedTranslationDiagnostics()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Method", "ReferenceDiff" },
            { "Threshold", 20.0 },
            { "ThresholdMode", "ReferenceStats" },
            { "AlignmentMode", "PhaseCorrelation" },
            { "NormalizationMode", "LocalMean" },
            { "MinArea", 10 },
            { "MaxArea", 200000 }
        });

        using var reference = CreateStructuredReference();
        using var source = CreateShiftedSourceWithDefect();
        var inputs = TestHelpers.CreateImageInputs(source);
        inputs["Reference"] = reference;

        var result = await sut.ExecuteAsync(op, inputs);

        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.NotNull(result.OutputData);
        Assert.True(result.OutputData!.ContainsKey("Diagnostics"));
        Assert.Equal(string.Empty, Convert.ToString(result.OutputData["RejectedReason"]));

        var diagnostics = Assert.IsType<Dictionary<string, object>>(result.OutputData["Diagnostics"]);
        Assert.True(Convert.ToDouble(result.OutputData["AlignmentScore"]) >= 0.0);
        Assert.True(Math.Abs(Convert.ToDouble(diagnostics["AlignmentShiftX"])) > 0.5);
        Assert.True(Math.Abs(Convert.ToDouble(diagnostics["AlignmentShiftY"])) > 0.5);
        Assert.Equal(string.Empty, Convert.ToString(diagnostics["RejectedReason"]));
    }

    [Fact]
    public async Task ExecuteAsync_WithLowResponseLargeShiftEstimate_ShouldRejectUntrustedTranslation()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Method", "ReferenceDiff" },
            { "Threshold", 20.0 },
            { "ThresholdMode", "ReferenceStats" },
            { "AlignmentMode", "PhaseCorrelation" },
            { "NormalizationMode", "LocalMean" },
            { "MinArea", 10 },
            { "MaxArea", 200000 }
        });

        using var reference = CreateSmoothReference();
        using var source = CreateSmoothSourceWithLocalizedDefect();
        var inputs = TestHelpers.CreateImageInputs(source);
        inputs["Reference"] = reference;

        var result = await sut.ExecuteAsync(op, inputs);

        Assert.False(result.IsSuccess);
        Assert.Contains("response", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ExecuteAsync_WithRotatedReference_ShouldRejectTranslationOnlyAlignment()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Method", "ReferenceDiff" },
            { "Threshold", 20.0 },
            { "ThresholdMode", "ReferenceStats" },
            { "AlignmentMode", "PhaseCorrelation" },
            { "NormalizationMode", "LocalMean" },
            { "MinArea", 10 },
            { "MaxArea", 200000 }
        });

        using var reference = CreateStructuredReference();
        using var source = CreateRotatedSourceWithDefect();
        var inputs = TestHelpers.CreateImageInputs(source);
        inputs["Reference"] = reference;

        var result = await sut.ExecuteAsync(op, inputs);

        Assert.False(result.IsSuccess);
        Assert.Contains("translation", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ValidateParameters_WithInvalidMethod_ShouldReturnInvalid()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object> { { "Method", "PhaseOnly" } });

        var validation = sut.ValidateParameters(op);

        Assert.False(validation.IsValid);
    }

    [Fact]
    public void ValidateParameters_WithInvalidCandidateProfile_ShouldReturnInvalid()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object> { { "CandidateProfile", "taxonomy_v9" } });

        var validation = sut.ValidateParameters(op);

        Assert.False(validation.IsValid);
    }

    [Fact]
    public async Task ExecuteAsync_WithInvalidParameters_ShouldReturnValidationFailure()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Method", "GradientMagnitude" },
            { "MinArea", 500 },
            { "MaxArea", 100 }
        });

        using var source = CreateSourceWithDefect();
        var result = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(source));

        Assert.False(result.IsSuccess);
        Assert.Contains("MinArea", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ExecuteAsync_WithStringInfinityThreshold_ShouldReturnValidationFailure()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Method", "LocalContrast" },
            { "ThresholdMode", "Manual" },
            { "Threshold", "Infinity" }
        });

        using var source = CreateSourceWithDefect();
        var result = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(source));

        Assert.False(result.IsSuccess);
        Assert.Contains("Threshold", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ExecuteAsync_ReferenceDiffMissingReference_ShouldReturnFailure()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Method", "ReferenceDiff" },
            { "AlignmentMode", "None" }
        });

        using var source = CreateSourceWithDefect();
        var result = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(source));

        Assert.False(result.IsSuccess);
        Assert.Contains("Reference", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ExecuteAsync_OtsuOnUniformNonZeroImage_ShouldReturnZeroDefects()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Method", "GradientMagnitude" },
            { "NormalizationMode", "None" },
            { "ThresholdMode", "Otsu" },
            { "MinArea", 1 },
            { "MaxArea", 100000 },
            { "MorphMode", "None" }
        });

        using var uniform = CreateUniformImage(120);
        var result = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(uniform));

        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.Equal(0, Convert.ToInt32(result.OutputData!["DefectCount"]));
    }

    [Fact]
    public async Task ExecuteAsync_LocalContrastWithDiagonalScratch_ShouldRetainElongatedDefect()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Method", "LocalContrast" },
            { "NormalizationMode", "LocalMean" },
            { "ThresholdMode", "Manual" },
            { "Threshold", 15.0 },
            { "MinArea", 10 },
            { "MaxArea", 100000 },
            { "MorphCleanSize", 1 },
            { "MorphMode", "None" },
            { "ComponentFilterMode", "ShapeAndResponseStats" },
            { "SmallNoiseAreaMax", 400 },
            { "MinElongationForSmallComponent", 3.0 }
        });

        using var diagonal = CreateDiagonalScratchImage();
        var result = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(diagonal));

        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.True(Convert.ToInt32(result.OutputData!["DefectCount"]) >= 1);
    }

    [Fact]
    public async Task ExecuteAsync_GradientMagnitudeWithMinMaxAndResponseStats_ShouldDetectDefect()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Method", "GradientMagnitude" },
            { "NormalizationMode", "None" },
            { "ResponseNormalizeMode", "MinMax" },
            { "ThresholdMode", "Manual" },
            { "Threshold", 40.0 },
            { "ComponentFilterMode", "ResponseStats" },
            { "MorphMode", "CloseOnly" },
            { "MorphCleanSize", 3 },
            { "MinArea", 10 },
            { "MaxArea", 100000 }
        });

        using var source = CreateSourceWithDefect();
        var result = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(source));

        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.True(Convert.ToInt32(result.OutputData!["DefectCount"]) >= 1);
        var diagnostics = Assert.IsType<Dictionary<string, object>>(result.OutputData["Diagnostics"]);
        Assert.Equal("MinMax", Convert.ToString(diagnostics["ResponseNormalizeMode"]));
        Assert.Equal("ResponseStats", Convert.ToString(diagnostics["ComponentFilterMode"]));
    }

    [Fact]
    public async Task ExecuteAsync_TaxonomyV2WithSmallMaxArea_ShouldKeepValidAreaBounds()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "EnableCandidateProfile", true },
            { "CandidateProfile", "taxonomy_v2" },
            { "MinArea", 2 },
            { "MaxArea", 4 },
            { "Threshold", 10.0 }
        });

        using var source = CreateLowContrastLineDefect();
        var result = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(source));

        Assert.True(result.IsSuccess, result.ErrorMessage);
        var diagnostics = Assert.IsType<Dictionary<string, object>>(result.OutputData!["Diagnostics"]);
        Assert.True(Convert.ToBoolean(diagnostics["CandidateProfileApplied"]));
    }

    [Fact]
    public void BuildByteHistogram_ShouldMatchExactCountsForContinuousAndNonContinuousRoi()
    {
        using var full = new Mat(16, 20, MatType.CV_8UC1, Scalar.Black);
        var expectedFull = new int[256];
        for (var y = 0; y < full.Rows; y++)
        {
            for (var x = 0; x < full.Cols; x++)
            {
                var value = (byte)(((y * 17) + (x * 13)) % 256);
                if (x == 0 && y == 0)
                {
                    value = 0;
                }
                else if (x == 1 && y == 0)
                {
                    value = 1;
                }
                else if (x == 2 && y == 0)
                {
                    value = 255;
                }

                full.Set(y, x, value);
                expectedFull[value]++;
            }
        }

        Assert.True(full.IsContinuous());
        var actualFull = SurfaceDefectDetectionOperator.BuildByteHistogram(full);
        Assert.Equal(expectedFull, actualFull);

        var roiRect = new Rect(3, 2, 11, 9);
        using var roi = new Mat(full, roiRect);
        Assert.False(roi.IsContinuous());

        var expectedRoi = new int[256];
        for (var y = roiRect.Y; y < roiRect.Y + roiRect.Height; y++)
        {
            for (var x = roiRect.X; x < roiRect.X + roiRect.Width; x++)
            {
                expectedRoi[full.At<byte>(y, x)]++;
            }
        }

        var actualRoi = SurfaceDefectDetectionOperator.BuildByteHistogram(roi);
        Assert.Equal(expectedRoi, actualRoi);
    }

    [Fact]
    public void EstimateFloatPercentiles_ShouldMatchExpectedValuesOnNonContinuousRoiAndIgnoreNonFinite()
    {
        using var full = new Mat(14, 18, MatType.CV_32FC1, Scalar.All(999.0));
        var roiRect = new Rect(2, 2, 10, 10);
        using var roi = new Mat(full, roiRect);
        Assert.False(roi.IsContinuous());

        var index = 0;
        for (var y = 0; y < roi.Rows; y++)
        {
            for (var x = 0; x < roi.Cols; x++)
            {
                float value = index switch
                {
                    0 => float.NaN,
                    1 => float.PositiveInfinity,
                    2 => float.NegativeInfinity,
                    _ => index - 3
                };
                roi.Set(y, x, value);
                index++;
            }
        }

        var (low, high) = SurfaceDefectDetectionOperator.EstimateFloatPercentiles(roi, 0.01, 0.99);

        // 97 finite values: 0..96 -> p01 index = Round(96 * 0.01) = 1, p99 index = Round(96 * 0.99) = 95
        Assert.Equal(1.0, low, 6);
        Assert.Equal(95.0, high, 6);
    }

    [Fact]
    public async Task ExecuteAsync_WithLocalProminenceAndMultipleSmallCandidates_ShouldReuseKernelAndRejectAllFlatNoise()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "Method", "LocalContrast" },
            { "ThresholdMode", "Manual" },
            { "Threshold", 15.0 },
            { "MinArea", 1 },
            { "MaxArea", 100000 },
            { "MorphCleanSize", 1 },
            { "MorphMode", "None" },
            { "ComponentFilterMode", "ShapeAndResponseStats" },
            { "CompactNoiseAreaMax", 100 },
            { "MinLocalResponseProminence", 255.0 }
        });

        using var mat = new Mat(120, 120, MatType.CV_8UC3, new Scalar(90, 90, 90));
        Cv2.Circle(mat, new Point(30, 30), 3, new Scalar(180, 180, 180), -1);
        Cv2.Circle(mat, new Point(60, 60), 3, new Scalar(180, 180, 180), -1);
        Cv2.Circle(mat, new Point(90, 90), 3, new Scalar(180, 180, 180), -1);
        using var source = new ImageWrapper(mat.Clone());

        var result = await sut.ExecuteAsync(op, TestHelpers.CreateImageInputs(source));

        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.Equal(0, Convert.ToInt32(result.OutputData!["DefectCount"]));
        var diagnostics = Assert.IsType<Dictionary<string, object>>(result.OutputData["Diagnostics"]);
        Assert.True(Convert.ToInt32(diagnostics["ComponentLocalProminenceRejectedCount"]) >= 3);
    }

    private static SurfaceDefectDetectionOperator CreateSut()
    {
        return new SurfaceDefectDetectionOperator(Substitute.For<ILogger<SurfaceDefectDetectionOperator>>());
    }

    private static Operator CreateOperator(Dictionary<string, object>? parameters = null)
    {
        var op = new Operator("SurfaceDefectDetection", OperatorType.SurfaceDefectDetection, 0, 0);

        if (parameters == null)
        {
            return op;
        }

        foreach (var (name, value) in parameters)
        {
            op.AddParameter(new Parameter(Guid.NewGuid(), name, name, string.Empty, "string", value));
        }

        return op;
    }

    private static ImageWrapper CreateSourceWithDefect()
    {
        var mat = new Mat(120, 120, MatType.CV_8UC3, Scalar.Black);
        Cv2.Rectangle(mat, new Rect(40, 40, 30, 30), Scalar.White, -1);
        return new ImageWrapper(mat);
    }

    private static ImageWrapper CreateReferenceImage()
    {
        var mat = new Mat(120, 120, MatType.CV_8UC3, Scalar.Black);
        return new ImageWrapper(mat);
    }

    private static ImageWrapper CreateBgraSourceWithDefect()
    {
        var mat = new Mat(120, 120, MatType.CV_8UC4, new Scalar(0, 0, 0, 255));
        Cv2.Rectangle(mat, new Rect(40, 40, 30, 30), new Scalar(255, 255, 255, 255), -1);
        return new ImageWrapper(mat);
    }

    private static ImageWrapper CreateBgraReferenceImage()
    {
        var mat = new Mat(120, 120, MatType.CV_8UC4, new Scalar(0, 0, 0, 255));
        return new ImageWrapper(mat);
    }

    private static ImageWrapper CreateTwoChannelImage()
    {
        var mat = new Mat(32, 32, MatType.CV_8UC2, Scalar.All(128));
        return new ImageWrapper(mat);
    }

    private static ImageWrapper CreateLowContrastLineDefect()
    {
        var mat = new Mat(120, 120, MatType.CV_8UC3, new Scalar(90, 90, 90));
        Cv2.Line(mat, new Point(20, 60), new Point(100, 62), new Scalar(120, 120, 120), 3);
        return new ImageWrapper(mat);
    }

    private static ImageWrapper CreateSmallRoundTextureNoise()
    {
        var mat = new Mat(120, 120, MatType.CV_8UC3, new Scalar(90, 90, 90));
        Cv2.Circle(mat, new Point(60, 60), 3, new Scalar(180, 180, 180), -1);
        return new ImageWrapper(mat);
    }

    private static ImageWrapper CreateStructuredReference()
    {
        var mat = new Mat(160, 160, MatType.CV_8UC3, Scalar.Black);
        Cv2.Rectangle(mat, new Rect(40, 40, 50, 30), Scalar.White, -1);
        Cv2.Circle(mat, new Point(110, 100), 14, new Scalar(180, 180, 180), -1);
        return new ImageWrapper(mat);
    }

    private static ImageWrapper CreateSmoothReference()
    {
        var mat = new Mat(160, 160, MatType.CV_8UC3, Scalar.Black);
        Cv2.Circle(mat, new Point(80, 80), 18, new Scalar(80, 80, 80), -1);
        Cv2.GaussianBlur(mat, mat, new Size(0, 0), 60, 60);
        return new ImageWrapper(mat);
    }

    private static ImageWrapper CreateShiftedSourceWithDefect()
    {
        using var reference = CreateStructuredReference();
        var source = new Mat();
        using var transform = new Mat(2, 3, MatType.CV_64FC1, Scalar.All(0));
        transform.Set(0, 0, 1.0);
        transform.Set(1, 1, 1.0);
        transform.Set(0, 2, 4.0);
        transform.Set(1, 2, -3.0);
        Cv2.WarpAffine(reference.MatReadOnly, source, transform, reference.MatReadOnly.Size(), InterpolationFlags.Linear, BorderTypes.Constant);
        Cv2.Rectangle(source, new Rect(120, 30, 12, 12), Scalar.White, -1);
        return new ImageWrapper(source);
    }

    private static ImageWrapper CreateSmoothSourceWithLocalizedDefect()
    {
        using var reference = CreateSmoothReference();
        var source = reference.MatReadOnly.Clone();
        Cv2.Rectangle(source, new Rect(120, 30, 12, 12), Scalar.White, -1);
        return new ImageWrapper(source);
    }

    private static ImageWrapper CreateUniformImage(byte intensity)
    {
        var mat = new Mat(120, 120, MatType.CV_8UC3, new Scalar(intensity, intensity, intensity));
        return new ImageWrapper(mat);
    }

    private static ImageWrapper CreateDiagonalScratchImage()
    {
        var mat = new Mat(120, 120, MatType.CV_8UC3, new Scalar(90, 90, 90));
        Cv2.Line(mat, new Point(30, 30), new Point(75, 75), new Scalar(180, 180, 180), 2);
        return new ImageWrapper(mat);
    }

    private static ImageWrapper CreateRotatedSourceWithDefect()
    {
        using var reference = CreateStructuredReference();
        var source = new Mat();
        using var rotation = Cv2.GetRotationMatrix2D(new Point2f(80, 80), 11.0, 1.0);
        Cv2.WarpAffine(reference.MatReadOnly, source, rotation, reference.MatReadOnly.Size(), InterpolationFlags.Linear, BorderTypes.Constant);
        Cv2.Rectangle(source, new Rect(120, 30, 12, 12), Scalar.White, -1);
        return new ImageWrapper(source);
    }
}
