using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using Microsoft.Extensions.Logging;
using NSubstitute;
using Xunit;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Matching, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public class PositionCorrectionOperatorTests
{
    private readonly PositionCorrectionOperator _operator = new(Substitute.For<ILogger<PositionCorrectionOperator>>());

    [Fact]
    public void OperatorType_ShouldBePositionCorrection()
    {
        Assert.Equal(OperatorType.PositionCorrection, _operator.OperatorType);
    }

    [Fact]
    public async Task ExecuteAsync_WithTranslationMode_ShouldExposeCanonicalOutputs()
    {
        var op = CreateOperator(new Dictionary<string, object> { { "CorrectionMode", "Translation" } });
        var inputs = new Dictionary<string, object>
        {
            { "ReferencePoint", new Position(20, 30) },
            { "BasePoint", new Position(10, 10) },
            { "RoiX", 15 },
            { "RoiY", 15 }
        };

        var result = await _operator.ExecuteAsync(op, inputs);

        Assert.True(result.IsSuccess);
        Assert.Equal(25, (int)result.OutputData!["CorrectedX"]);
        Assert.Equal(35, (int)result.OutputData["CorrectedY"]);
        Assert.Equal(10.0, Assert.IsType<double>(result.OutputData["AppliedOffsetX"]), 6);
        Assert.Equal(20.0, Assert.IsType<double>(result.OutputData["AppliedOffsetY"]), 6);
        Assert.Equal("Translation", Assert.IsType<string>(result.OutputData["CompensationMode"]));
        var matrix = Assert.IsType<double[][]>(result.OutputData["TransformMatrix"]);
        Assert.Equal(10.0, matrix[0][2], 6);
        Assert.Equal(20.0, matrix[1][2], 6);
    }

    [Fact]
    public async Task ExecuteAsync_WithTranslationRotationMode_ShouldKeepLegacyOffsetAndExposeAppliedOffset()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "CorrectionMode", "TranslationRotation" },
            { "ReferenceAngle", 90.0 }
        });

        var inputs = new Dictionary<string, object>
        {
            { "ReferencePoint", new Position(10, 10) },
            { "BasePoint", new Position(5, 5) },
            { "RoiX", 8 },
            { "RoiY", 5 },
            { "CurrentAngle", 0.0 }
        };

        var result = await _operator.ExecuteAsync(op, inputs);

        Assert.True(result.IsSuccess);
        Assert.Equal(10, (int)result.OutputData!["CorrectedX"]);
        Assert.Equal(13, (int)result.OutputData["CorrectedY"]);
        Assert.Equal(5.0, Assert.IsType<double>(result.OutputData["OffsetX"]), 6);
        Assert.Equal(5.0, Assert.IsType<double>(result.OutputData["OffsetY"]), 6);
        Assert.Equal(2.0, Assert.IsType<double>(result.OutputData["AppliedOffsetX"]), 6);
        Assert.Equal(8.0, Assert.IsType<double>(result.OutputData["AppliedOffsetY"]), 6);

        var matrix = Assert.IsType<double[][]>(result.OutputData["TransformMatrix"]);
        var transformedX = (matrix[0][0] * 8) + (matrix[0][1] * 5) + matrix[0][2];
        var transformedY = (matrix[1][0] * 8) + (matrix[1][1] * 5) + matrix[1][2];
        Assert.Equal((double)(int)result.OutputData["CorrectedX"], transformedX, 6);
        Assert.Equal((double)(int)result.OutputData["CorrectedY"], transformedY, 6);

        var rotationCenter = Assert.IsType<Position>(result.OutputData["RotationCenter"]);
        Assert.Equal(5.0, rotationCenter.X, 6);
        Assert.Equal(5.0, rotationCenter.Y, 6);
    }

    [Fact]
    public void ValidateParameters_WithInvalidMode_ShouldReturnInvalid()
    {
        var validation = _operator.ValidateParameters(CreateOperator(new Dictionary<string, object> { { "CorrectionMode", "Invalid" } }));
        Assert.False(validation.IsValid);
    }

    [Fact]
    public void Metadata_ShouldDescribePixelSpaceUsage()
    {
        var meta = (OperatorMetaAttribute)Attribute.GetCustomAttribute(typeof(PositionCorrectionOperator), typeof(OperatorMetaAttribute))!;
        Assert.Contains("像素", meta.Description, StringComparison.Ordinal);
        Assert.Contains("标定", meta.Description, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExecuteAsync_WithInvalidModeOrOverflowOrNonFiniteInput_ShouldFailClosed()
    {
        var invalidModeOp = CreateOperator(new Dictionary<string, object> { { "CorrectionMode", "Invalid" } });
        var validInputs = new Dictionary<string, object>
        {
            { "ReferencePoint", new Position(20, 30) },
            { "BasePoint", new Position(10, 10) }
        };

        var invalidModeResult = await _operator.ExecuteAsync(invalidModeOp, validInputs);
        Assert.False(invalidModeResult.IsSuccess);

        var validOp = CreateOperator(new Dictionary<string, object> { { "CorrectionMode", "Translation" } });
        var overflowResult = await _operator.ExecuteAsync(validOp, new Dictionary<string, object>
        {
            { "ReferencePoint", new Position(2_000_000_000.0, 0.0) },
            { "BasePoint", new Position(-500_000_000.0, 0.0) }
        });
        Assert.False(overflowResult.IsSuccess);

        var nonFiniteResult = await _operator.ExecuteAsync(validOp, new Dictionary<string, object>
        {
            { "ReferencePoint", new Position(double.NaN, 10.0) },
            { "BasePoint", new Position(0.0, 0.0) }
        });
        Assert.False(nonFiniteResult.IsSuccess);
    }

    [Fact]
    public async Task ExecuteAsync_UnderGermanCultureWithJsonAndBaseAngle_ShouldNormalize180BoundaryAndIsolateHiddenParams()
    {
        var originalCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");

            var translationOpWithGarbageAngles = CreateOperator(new Dictionary<string, object>
            {
                { "CorrectionMode", "Translation" },
                { "ReferenceAngle", "invalid_in_translation" },
                { "CurrentAngle", "Infinity" }
            });
            var translationResult = await _operator.ExecuteAsync(translationOpWithGarbageAngles, new Dictionary<string, object>
            {
                { "ReferencePoint", JsonDocument.Parse("""{"x": 22.5, "y": 31.5}""").RootElement.Clone() },
                { "BasePoint", "(10.0, 11.5)" },
                { "RoiX", "5.5" },
                { "RoiY", "10.0" },
                { "CurrentAngle", double.PositiveInfinity }
            });

            Assert.True(translationResult.IsSuccess, translationResult.ErrorMessage);
            Assert.Equal(18, (int)translationResult.OutputData!["CorrectedX"]);
            Assert.Equal(30, (int)translationResult.OutputData["CorrectedY"]);
            Assert.Equal(12.5, Assert.IsType<double>(translationResult.OutputData["AppliedOffsetX"]), 6);
            Assert.Equal(20.0, Assert.IsType<double>(translationResult.OutputData["AppliedOffsetY"]), 6);

            var rotationOp = CreateOperator(new Dictionary<string, object>
            {
                { "CorrectionMode", "translationrotation" },
                { "ReferenceAngle", "270.0" },
                { "CurrentAngle", "-90.0" }
            });
            var rotationResult = await _operator.ExecuteAsync(rotationOp, new Dictionary<string, object>
            {
                { "ReferencePoint", new Position(100.0, 200.0) },
                { "BasePoint", new Position(50.0, 60.0) },
                { "RoiX", 60 },
                { "RoiY", 65 },
                { "BaseAngle", -270.0 }
            });

            Assert.True(rotationResult.IsSuccess, rotationResult.ErrorMessage);
            Assert.Equal("TranslationRotation", Assert.IsType<string>(rotationResult.OutputData!["CompensationMode"]));
            Assert.Equal(-180.0, Assert.IsType<double>(rotationResult.OutputData["Angle"]), 9);
            Assert.Equal(90, (int)rotationResult.OutputData["CorrectedX"]);
            Assert.Equal(195, (int)rotationResult.OutputData["CorrectedY"]);
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }
    }

    private static Operator CreateOperator(Dictionary<string, object>? parameters = null)
    {
        var op = new Operator("PositionCorrection", OperatorType.PositionCorrection, 0, 0);
        if (parameters != null)
        {
            foreach (var (name, value) in parameters)
            {
                op.AddParameter(new Parameter(Guid.NewGuid(), name, name, string.Empty, "string", value));
            }
        }

        return op;
    }
}
