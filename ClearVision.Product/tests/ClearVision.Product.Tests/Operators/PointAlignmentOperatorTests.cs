using System.Globalization;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using Microsoft.Extensions.Logging;
using NSubstitute;
using Xunit;

namespace ClearVision.Product.Tests.Operators;

[Trait("Category", "Sprint5_Phase2")]
[TestClassification(TestDomain.Data, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "data-platform", Suites = "DataProcessingPhase1;DataProcessingPhase2")]
public class PointAlignmentOperatorTests
{
    [Fact]
    public void OperatorType_ShouldBePointAlignment()
    {
        var sut = CreateSut();
        Assert.Equal(OperatorType.PointAlignment, sut.OperatorType);
    }

    [Fact]
    public async Task ExecuteAsync_WithMillimeterOutput_ShouldApplyPixelSize()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "OutputUnit", "mm" },
            { "PixelSize", 0.5 }
        });

        var inputs = new Dictionary<string, object>
        {
            { "CurrentPoint", new Position(14, 9) },
            { "ReferencePoint", new Position(10, 5) }
        };

        var result = await sut.ExecuteAsync(op, inputs);

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.OutputData);
        Assert.Equal(2.0, Convert.ToDouble(result.OutputData!["OffsetX"]), 6);
        Assert.Equal(2.0, Convert.ToDouble(result.OutputData["OffsetY"]), 6);
        Assert.Equal(Math.Sqrt(8), Convert.ToDouble(result.OutputData["Distance"]), 6);
    }

    [Fact]
    public async Task ExecuteAsync_WithMissingPoints_ShouldReturnFailure()
    {
        var sut = CreateSut();
        var op = CreateOperator();

        var result = await sut.ExecuteAsync(op, new Dictionary<string, object>());

        Assert.False(result.IsSuccess);
        Assert.Contains("CurrentPoint", result.ErrorMessage ?? string.Empty);
    }

    [Fact]
    public async Task ExecuteAsync_ShouldPreserveCurrentMinusReferenceSign()
    {
        var sut = CreateSut();
        var op = CreateOperator();

        var result = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            { "CurrentPoint", new Position(8, 2) },
            { "ReferencePoint", new Position(10, 5) }
        });

        Assert.True(result.IsSuccess);
        Assert.Equal(-2.0, Convert.ToDouble(result.OutputData!["OffsetX"]), 6);
        Assert.Equal(-3.0, Convert.ToDouble(result.OutputData["OffsetY"]), 6);
        Assert.Equal(Math.Sqrt(13), Convert.ToDouble(result.OutputData["Distance"]), 6);
    }

    [Fact]
    public async Task ExecuteAsync_WithNonFinitePoint_ShouldReturnFailure()
    {
        var sut = CreateSut();
        var op = CreateOperator();

        var result = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            { "CurrentPoint", new Position(double.NaN, 1) },
            { "ReferencePoint", new Position(0, 0) }
        });

        Assert.False(result.IsSuccess);
        Assert.Contains("CurrentPoint", result.ErrorMessage ?? string.Empty);
    }

    [Fact]
    public void ValidateParameters_WithInvalidUnit_ShouldReturnInvalid()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object> { { "OutputUnit", "cm" } });

        var validation = sut.ValidateParameters(op);

        Assert.False(validation.IsValid);
    }

    [Fact]
    public async Task ExecuteAsync_WithInvalidOutputUnit_ShouldReturnFailure()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object> { { "OutputUnit", "cm" } });

        var result = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            { "CurrentPoint", new Position(1, 1) },
            { "ReferencePoint", new Position(0, 0) }
        });

        Assert.False(result.IsSuccess);
        Assert.Contains("OutputUnit", result.ErrorMessage ?? string.Empty);
    }

    [Fact]
    public async Task ExecuteAsync_WithLowercaseDictionaryKeys_ShouldSucceed()
    {
        var sut = CreateSut();
        var op = CreateOperator();

        var result = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            { "CurrentPoint", new Dictionary<string, object> { ["x"] = 6.0, ["y"] = 7.0 } },
            { "ReferencePoint", new Dictionary<string, object> { ["x"] = 1.0, ["y"] = 2.0 } }
        });

        Assert.True(result.IsSuccess);
        Assert.Equal(5.0, Convert.ToDouble(result.OutputData!["OffsetX"]), 6);
        Assert.Equal(5.0, Convert.ToDouble(result.OutputData["OffsetY"]), 6);
    }

    [Fact]
    public void ValidateParameters_WithNonFinitePixelSize_ShouldReturnInvalid()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object> { { "PixelSize", "Infinity" } });

        var validation = sut.ValidateParameters(op);

        Assert.False(validation.IsValid);
        Assert.Contains(validation.Errors, error => error.Contains("finite", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Metadata_ShouldDescribeCalibrationRequirement()
    {
        var meta = (OperatorMetaAttribute)Attribute.GetCustomAttribute(typeof(PointAlignmentOperator), typeof(OperatorMetaAttribute))!;
        Assert.Contains("像素空间", meta.Description, StringComparison.Ordinal);
        Assert.Contains("标定", meta.Description, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExecuteAsync_WithPointSetRigidAndSimilarity_ShouldOutputFullRegistrationDiagnostics()
    {
        var sut = CreateSut();
        var currentPoints = new List<Position>
        {
            new(0.0, 0.0),
            new(20.0, 0.0),
            new(20.0, 10.0),
            new(0.0, 10.0)
        };

        const double scale = 1.5;
        const double angleDeg = 30.0;
        const double txPx = 40.0;
        const double tyPx = -20.0;
        var rad = angleDeg * Math.PI / 180.0;
        var cos = Math.Cos(rad);
        var sin = Math.Sin(rad);

        var referencePoints = currentPoints
            .Select(p => new Position(
                scale * (cos * p.X - sin * p.Y) + txPx,
                scale * (sin * p.X + cos * p.Y) + tyPx))
            .ToList();

        var similarityOp = CreateOperator(new Dictionary<string, object>
        {
            { "TransformModel", "Similarity" },
            { "OutputUnit", "mm" },
            { "PixelSize", 0.2 }
        });

        var similarityResult = await sut.ExecuteAsync(similarityOp, new Dictionary<string, object>
        {
            { "CurrentPoints", currentPoints },
            { "ReferencePoints", referencePoints }
        });

        Assert.True(similarityResult.IsSuccess, similarityResult.ErrorMessage);
        var data = similarityResult.OutputData!;
        Assert.Equal(4, Convert.ToInt32(data["PointCount"]));
        Assert.Equal(angleDeg, Convert.ToDouble(data["RotationDeg"]), 8);
        Assert.Equal(scale, Convert.ToDouble(data["Scale"]), 8);
        Assert.Equal(txPx * 0.2, Convert.ToDouble(data["TranslationX"]), 8);
        Assert.Equal(tyPx * 0.2, Convert.ToDouble(data["TranslationY"]), 8);
        Assert.Equal(0.0, Convert.ToDouble(data["RmsResidual"]), 8);
        Assert.Equal(0.0, Convert.ToDouble(data["MaxResidual"]), 8);
        Assert.False(Convert.ToBoolean(data["IsCollinear"]));
        Assert.False(Convert.ToBoolean(data["IsReflectionDetected"]));

        var aligned = Assert.IsType<List<Position>>(data["AlignedPoints"]);
        Assert.Equal(4, aligned.Count);
        for (var i = 0; i < aligned.Count; i++)
        {
            Assert.Equal(referencePoints[i].X, aligned[i].X, 8);
            Assert.Equal(referencePoints[i].Y, aligned[i].Y, 8);
        }

        var matrix = Assert.IsType<double[][]>(data["TransformMatrix"]);
        Assert.Equal(2, matrix.Length);
        Assert.Equal(txPx, matrix[0][2], 8);
        Assert.Equal(tyPx, matrix[1][2], 8);

        // Rigid 模式下尺度固定为 1.0，旋转角仍应精确恢复
        var rigidOp = CreateOperator(new Dictionary<string, object>
        {
            { "TransformModel", "Rigid" }
        });
        var rigidResult = await sut.ExecuteAsync(rigidOp, new Dictionary<string, object>
        {
            { "CurrentPoint", currentPoints },
            { "ReferencePoint", referencePoints }
        });

        Assert.True(rigidResult.IsSuccess, rigidResult.ErrorMessage);
        Assert.Equal(1.0, Convert.ToDouble(rigidResult.OutputData!["Scale"]), 10);
        Assert.Equal(angleDeg, Convert.ToDouble(rigidResult.OutputData["RotationDeg"]), 8);
        Assert.True(Convert.ToDouble(rigidResult.OutputData["RmsResidual"]) > 0.0);
    }

    [Fact]
    public async Task ExecuteAsync_WithMirroredPointSet_ShouldKeepPositiveMatrixDeterminant()
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object> { { "TransformModel", "Rigid" } });

        var current = new List<Position>
        {
            new(0, 0),
            new(30, 0),
            new(0, 12)
        };
        var mirroredReference = new List<Position>
        {
            new(0, 0),
            new(30, 0),
            new(0, -12)
        };

        var result = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            { "CurrentPoints", current },
            { "ReferencePoints", mirroredReference }
        });

        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.True(Convert.ToBoolean(result.OutputData!["IsReflectionDetected"]));
        var matrix = Assert.IsType<double[][]>(result.OutputData["TransformMatrix"]);
        var det = matrix[0][0] * matrix[1][1] - matrix[0][1] * matrix[1][0];
        Assert.Equal(1.0, det, 10);
        Assert.True(Convert.ToDouble(result.OutputData["RmsResidual"]) > 1.0);
    }

    [Fact]
    public async Task ExecuteAsync_WithCollinearPointsAndRejectCollinearEnabled_ShouldFailClosed()
    {
        var sut = CreateSut();
        var collinearCurrent = new List<Position>
        {
            new(0, 0),
            new(10, 5),
            new(20, 10)
        };
        var collinearRef = new List<Position>
        {
            new(5, 2),
            new(15, 7),
            new(25, 12)
        };

        var defaultResult = await sut.ExecuteAsync(CreateOperator(), new Dictionary<string, object>
        {
            { "CurrentPoints", collinearCurrent },
            { "ReferencePoints", collinearRef }
        });
        Assert.True(defaultResult.IsSuccess, defaultResult.ErrorMessage);
        Assert.True(Convert.ToBoolean(defaultResult.OutputData!["IsCollinear"]));

        var rejectOp = CreateOperator(new Dictionary<string, object> { { "RejectCollinear", true } });
        var rejectedResult = await sut.ExecuteAsync(rejectOp, new Dictionary<string, object>
        {
            { "CurrentPoints", collinearCurrent },
            { "ReferencePoints", collinearRef }
        });
        Assert.False(rejectedResult.IsSuccess);
        Assert.Contains("Collinear", rejectedResult.ErrorMessage ?? string.Empty, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ValidateParameters_UnderGermanCulture_ShouldRejectCommaDecimalAndBooleanPixelSize()
    {
        var sut = CreateSut();
        var originalCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");

            var commaValidation = sut.ValidateParameters(CreateOperator(new Dictionary<string, object>
            {
                { "PixelSize", "0,5" }
            }));
            Assert.False(commaValidation.IsValid);
            Assert.Contains(commaValidation.Errors, e => e.Contains("finite", StringComparison.OrdinalIgnoreCase));

            var boolValidation = sut.ValidateParameters(CreateOperator(new Dictionary<string, object>
            {
                { "PixelSize", true }
            }));
            Assert.False(boolValidation.IsValid);

            var invalidModelValidation = sut.ValidateParameters(CreateOperator(new Dictionary<string, object>
            {
                { "TransformModel", "Affine6DoF" }
            }));
            Assert.False(invalidModelValidation.IsValid);
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }
    }

    private static PointAlignmentOperator CreateSut()
    {
        return new PointAlignmentOperator(Substitute.For<ILogger<PointAlignmentOperator>>());
    }

    private static Operator CreateOperator(Dictionary<string, object>? parameters = null)
    {
        var op = new Operator("PointAlignment", OperatorType.PointAlignment, 0, 0);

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
