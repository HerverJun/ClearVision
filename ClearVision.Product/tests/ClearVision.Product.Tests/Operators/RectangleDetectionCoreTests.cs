using System.Globalization;
using System.Reflection;
using System.Text.Json;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;
using Xunit;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Detection, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public class RectangleDetectionCoreTests
{
    [Fact]
    public void OperatorMetadata_ShouldDeclareVersion110GenerationDependenciesAndImageContracts()
    {
        var operatorClrType = typeof(RectangleDetectionOperator);

        var meta = operatorClrType.GetCustomAttribute<OperatorMetaAttribute>(inherit: false);
        meta.Should().NotBeNull();
        meta!.Version.Should().Be("1.1.0");

        var dependencies = operatorClrType
            .GetCustomAttributes<OperatorGenerationDependencyAttribute>(inherit: false)
            .Select(attr => attr.DependencyType)
            .ToArray();

        dependencies.Should().Contain(typeof(RectangleDetectionCore));
        dependencies.Should().Contain(typeof(RectangleDetectionImageContractProvider));
        dependencies.Should().Contain(typeof(OperatorImageDepthHelper));

        var contracts = OperatorImageContractResolver.Resolve(operatorClrType, OperatorType.RectangleDetection);
        var imageContract = contracts.Should().ContainSingle(c => c.InputPort == "Image").Subject;
        imageContract.SupportedDepths.Should().Equal("CV_8U", "CV_16U", "CV_32F");
        imageContract.SupportedChannels.Should().Equal(1, 3, 4);

        foreach (var depth in new[] { "CV_8U", "CV_16U", "CV_32F" })
        {
            foreach (var channels in new[] { 1, 3, 4 })
            {
                var variant = imageContract.Variants.Single(v => v.Depth == depth && v.Channels == channels);
                variant.Admission.Should().Be(ImageContractAdmission.Allowed);
                if (depth == "CV_32F")
                {
                    variant.InputValuePolicy.Should().Be(ImageContractInputValuePolicy.RejectNonFinite);
                }
            }

            imageContract.Variants.Single(v => v.Depth == depth && v.Channels == 2)
                .Admission.Should().Be(ImageContractAdmission.Rejected);
        }

        foreach (var unsupportedDepth in new[] { "CV_8S", "CV_16S", "CV_32S", "CV_64F" })
        {
            imageContract.Variants
                .Where(v => v.Depth == unsupportedDepth)
                .Should().OnlyContain(v => v.Admission == ImageContractAdmission.Rejected);
        }
    }

    [Theory]
    [InlineData(1000, 100)]
    [InlineData(0, 0)]
    [InlineData(-1, 500)]
    [InlineData(100, -5)]
    [InlineData(100_000_001, 100_000_001)]
    [InlineData(100, 100_000_001)]
    public void TryResolveParameters_AndValidateParameters_WithInvalidAreaBounds_ShouldRejectConsistently(
        int minArea,
        int maxArea)
    {
        var sut = CreateSut();
        var op = CreateOperator(new Dictionary<string, object?>
        {
            ["MinArea"] = minArea,
            ["MaxArea"] = maxArea
        });

        var resolved = RectangleDetectionCore.TryResolveParameters(op, out _, out var error);
        var validation = sut.ValidateParameters(op);

        resolved.Should().BeFalse();
        error.Should().NotBeNullOrWhiteSpace();
        validation.IsValid.Should().BeFalse();
    }

    [Fact]
    public void TryResolveParameters_WhenMinAreaEqualsPositiveMaxArea_ShouldSucceed()
    {
        var op = CreateOperator(new Dictionary<string, object?>
        {
            ["MinArea"] = 500,
            ["MaxArea"] = 500,
            ["AngleTolerance"] = 0.0,
            ["ApproxEpsilon"] = 0.0001
        });

        var ok = RectangleDetectionCore.TryResolveParameters(op, out var parameters, out var error);

        ok.Should().BeTrue(error);
        parameters.MinArea.Should().Be(500);
        parameters.MaxArea.Should().Be(500);
        parameters.AngleTolerance.Should().Be(0.0);
        parameters.ApproxEpsilon.Should().Be(0.0001);
        CreateSut().ValidateParameters(op).IsValid.Should().BeTrue();
    }

    [Theory]
    [InlineData("AngleTolerance", "-0.001")]
    [InlineData("AngleTolerance", "90.001")]
    [InlineData("AngleTolerance", "NaN")]
    [InlineData("AngleTolerance", "Infinity")]
    [InlineData("AngleTolerance", "1e400")]
    [InlineData("ApproxEpsilon", "0.0")]
    [InlineData("ApproxEpsilon", "0.00009")]
    [InlineData("ApproxEpsilon", "1000.01")]
    [InlineData("ApproxEpsilon", "NaN")]
    [InlineData("ApproxEpsilon", "-Infinity")]
    public void TryResolveParameters_WithOutOfRangeOrNonFiniteFloatParams_ShouldFailClosed(
        string paramName,
        string invalidLiteral)
    {
        var op = CreateOperator(new Dictionary<string, object?> { [paramName] = invalidLiteral });

        RectangleDetectionCore.TryResolveParameters(op, out _, out var error).Should().BeFalse();
        error.Should().Contain(paramName);
        CreateSut().ValidateParameters(op).IsValid.Should().BeFalse();

        RectangleDetectionCore.TryParseStrictDouble(double.NaN, out _).Should().BeFalse();
        RectangleDetectionCore.TryParseStrictDouble(double.PositiveInfinity, out _).Should().BeFalse();
        RectangleDetectionCore.TryParseStrictDouble(double.NegativeInfinity, out _).Should().BeFalse();
        RectangleDetectionCore.TryParseStrictDouble(float.NaN, out _).Should().BeFalse();
        RectangleDetectionCore.TryParseStrictDouble(float.PositiveInfinity, out _).Should().BeFalse();
        RectangleDetectionCore.TryParseStrictInt(double.NaN, out _).Should().BeFalse();
        RectangleDetectionCore.TryParseStrictInt(double.PositiveInfinity, out _).Should().BeFalse();
        RectangleDetectionCore.TryParseStrictInt(float.NaN, out _).Should().BeFalse();
    }

    [Fact]
    public void TryResolveParameters_UnderTurkishCulture_ShouldAcceptIntegralFloatsAndRejectFractionalOrCommaStrings()
    {
        var previousCulture = CultureInfo.CurrentCulture;
        var previousUiCulture = CultureInfo.CurrentUICulture;
        try
        {
            var turkish = CultureInfo.GetCultureInfo("tr-TR");
            CultureInfo.CurrentCulture = turkish;
            CultureInfo.CurrentUICulture = turkish;

            using var jsonDoc = JsonDocument.Parse("""{"min": 250.0, "max": "50000.0", "tol": "12.5", "eps": 0.025, "frac": 120.5}""");
            var root = jsonDoc.RootElement;

            var validOp = CreateOperator(new Dictionary<string, object?>
            {
                ["MinArea"] = root.GetProperty("min"),
                ["MaxArea"] = root.GetProperty("max"),
                ["AngleTolerance"] = root.GetProperty("tol"),
                ["ApproxEpsilon"] = root.GetProperty("eps")
            });

            RectangleDetectionCore.TryResolveParameters(validOp, out var parsed, out var validErr).Should().BeTrue(validErr);
            parsed.MinArea.Should().Be(250);
            parsed.MaxArea.Should().Be(50000);
            parsed.AngleTolerance.Should().BeApproximately(12.5, 1e-12);
            parsed.ApproxEpsilon.Should().BeApproximately(0.025, 1e-12);

            object?[] invalidInts = [120.5, 120.25f, "120.5", "120,0", "abc", "NaN", true, root.GetProperty("frac")];
            foreach (var badInt in invalidInts)
            {
                var badOp = CreateOperator(new Dictionary<string, object?> { ["MinArea"] = badInt });
                RectangleDetectionCore.TryResolveParameters(badOp, out _, out _).Should().BeFalse($"MinArea={badInt} must fail");
            }

            object?[] invalidDoubles = ["15,5", "0,02", "NaN", "Infinity", "-Infinity", "invalid", false];
            foreach (var badDouble in invalidDoubles)
            {
                var badOp = CreateOperator(new Dictionary<string, object?> { ["AngleTolerance"] = badDouble });
                RectangleDetectionCore.TryResolveParameters(badOp, out _, out _).Should().BeFalse($"AngleTolerance={badDouble} must fail");
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
            CultureInfo.CurrentUICulture = previousUiCulture;
        }
    }

    [Fact]
    public void TryValidateAndOrderQuadrilateral_ShouldRejectConcaveBowtieCollinearTrapezoidAndShortEdges()
    {
        // 1) Concave dart quadrilateral (even with permissive 90° angle tolerance)
        RectangleVertex2D[] concaveDart =
        [
            new(0.0, 0.0),
            new(100.0, 0.0),
            new(32.0, 32.0),
            new(0.0, 100.0)
        ];
        RectangleDetectionCore.TryValidateAndOrderQuadrilateral(concaveDart, 90.0, out _, out _)
            .Should().BeFalse("concave dart has opposite cross-product turn at reflex vertex");

        // 2) Self-intersecting hourglass / bowtie whose 4 vertices happen to be rectangle corners
        RectangleVertex2D[] symmetricBowtie =
        [
            new(0.0, 0.0),
            new(100.0, 80.0),
            new(100.0, 0.0),
            new(0.0, 80.0)
        ];
        RectangleDetectionCore.TryValidateAndOrderQuadrilateral(symmetricBowtie, 90.0, out _, out _)
            .Should().BeFalse("hourglass self-intersecting quadrilateral must not be unscrambled into a rectangle");

        // 3) Asymmetric self-intersecting bowtie with non-zero signed area
        RectangleVertex2D[] asymmetricBowtie =
        [
            new(0.0, 0.0),
            new(100.0, 100.0),
            new(100.0, 0.0),
            new(0.0, 45.0)
        ];
        RectangleDetectionCore.TryValidateAndOrderQuadrilateral(asymmetricBowtie, 90.0, out _, out _)
            .Should().BeFalse("asymmetric bowtie has mixed edge cross-product signs");

        // 4) Three collinear vertices (triangle masquerading as 4-gon)
        RectangleVertex2D[] collinear =
        [
            new(0.0, 0.0),
            new(50.0, 0.0),
            new(100.0, 0.0),
            new(50.0, 60.0)
        ];
        RectangleDetectionCore.TryValidateAndOrderQuadrilateral(collinear, 90.0, out _, out _)
            .Should().BeFalse("three collinear vertices violate strict 4-vertex convexity");

        // 5) Non-right-angle isosceles trapezoid (~71.57° and ~108.43°, 18.43° deviation > 15°)
        RectangleVertex2D[] trapezoid =
        [
            new(20.0, 0.0),
            new(80.0, 0.0),
            new(100.0, 60.0),
            new(0.0, 60.0)
        ];
        RectangleDetectionCore.TryValidateAndOrderQuadrilateral(trapezoid, 15.0, out _, out _)
            .Should().BeFalse("trapezoid interior angles deviate from 90° by 18.43° > 15°");
        RectangleDetectionCore.TryValidateAndOrderQuadrilateral(trapezoid, 20.0, out _, out var trapArea)
            .Should().BeTrue();
        trapArea.Should().BeApproximately(4800.0, 1e-9);

        // 6) Subpixel collapsed edge (< 1.0 px) or non-finite vertex after CornerSubPix drift
        RectangleVertex2D[] collapsedEdge =
        [
            new(10.0, 10.0),
            new(10.4, 10.0),
            new(10.4, 50.0),
            new(10.0, 50.0)
        ];
        RectangleDetectionCore.TryValidateAndOrderQuadrilateral(collapsedEdge, 15.0, out _, out _)
            .Should().BeFalse("adjacent edge shorter than 1.0 px must be rejected");

        RectangleVertex2D[] nonFinite =
        [
            new(10.0, 10.0),
            new(double.NaN, 10.0),
            new(60.0, 50.0),
            new(10.0, 50.0)
        ];
        RectangleDetectionCore.TryValidateAndOrderQuadrilateral(nonFinite, 15.0, out _, out _)
            .Should().BeFalse();
    }

    [Fact]
    public void OrderVertices_WithNearHorizontalTopEdgeJitter_ShouldKeepDeterministicTopLeftStartVertex()
    {
        double[] jitters = [-4e-3, -5e-4, -1e-4, -1e-6, 0.0, 1e-6, 1e-4, 5e-4, 4e-3];

        foreach (var jitter in jitters)
        {
            RectangleVertex2D[] baseVertices =
            [
                new(50.0, 60.0 + jitter),   // TL
                new(150.0, 60.0 - jitter),  // TR
                new(150.0, 130.0),          // BR
                new(50.0, 130.0)            // BL
            ];

            for (var shift = 0; shift < 4; shift++)
            {
                var shifted = Enumerable.Range(0, 4).Select(i => baseVertices[(i + shift) % 4]).ToArray();
                var reversed = shifted.Reverse().ToArray();

                foreach (var candidate in new[] { shifted, reversed })
                {
                    var ok = RectangleDetectionCore.TryValidateAndOrderQuadrilateral(
                        candidate,
                        angleToleranceDeg: 5.0,
                        out var ordered,
                        out var area);

                    ok.Should().BeTrue();
                    area.Should().BeApproximately(7000.0, 1.0);
                    ordered[0].X.Should().BeApproximately(50.0, 1e-6, "first vertex must stably stay at Top-Left without jumping to Top-Right");
                    ordered[1].X.Should().BeApproximately(150.0, 1e-6);
                    ordered[2].X.Should().BeApproximately(150.0, 1e-6);
                    ordered[2].Y.Should().BeApproximately(130.0, 1e-6);
                    ordered[3].X.Should().BeApproximately(50.0, 1e-6);
                    ordered[3].Y.Should().BeApproximately(130.0, 1e-6);
                }
            }
        }
    }

    [Theory]
    [InlineData(120.0, 60.0, -90.0, -90.0)]
    [InlineData(120.0, 60.0, 90.0, -90.0)]
    [InlineData(120.0, 60.0, 89.99999999999999, -90.0)]
    [InlineData(120.0, 60.0, 89.9999999995, -90.0)]
    [InlineData(120.0, 60.0, -90.0000000005, -90.0)]
    [InlineData(60.0, 120.0, 0.0, -90.0)]
    [InlineData(60.0, 120.0, -1e-13, -90.0)]
    [InlineData(120.0, 60.0, 0.0, 0.0)]
    [InlineData(120.0, 60.0, -1e-14, 0.0)]
    [InlineData(120.0, 60.0, 180.0, 0.0)]
    [InlineData(60.0, 120.0, -30.0, 60.0)]
    public void NormalizeRotatedRectangle_ForOblongRectangles_ShouldFoldDeterministicallyIntoMinus90To90AndEliminateNegativeZero(
        double width,
        double height,
        double rawAngle,
        double expectedAngle)
    {
        var result = RectangleDetectionCore.NormalizeRotatedRectangle(width, height, rawAngle);

        result.IsNearSquare.Should().BeFalse();
        result.LongSide.Should().Be(120.0);
        result.ShortSide.Should().Be(60.0);
        result.NormalizedAngle.Should().BeGreaterThanOrEqualTo(-90.0);
        result.NormalizedAngle.Should().BeLessThan(90.0);
        result.NormalizedAngle.Should().BeApproximately(expectedAngle, 1e-9);

        if (expectedAngle == 0.0)
        {
            BitConverter.DoubleToInt64Bits(result.NormalizedAngle).Should().Be(0L, "-0.0 must be canonicalized to +0.0");
        }
    }

    [Fact]
    public void NormalizeRotatedRectangle_WithExplicitIeeeNegativeZero_ShouldCanonicalizeToPositiveZero()
    {
        var negativeZero = BitConverter.Int64BitsToDouble(unchecked((long)0x8000000000000000UL));
        var oblong = RectangleDetectionCore.NormalizeRotatedRectangle(120.0, 60.0, negativeZero);
        var square = RectangleDetectionCore.NormalizeRotatedRectangle(80.0, 80.0, negativeZero);

        BitConverter.DoubleToInt64Bits(oblong.NormalizedAngle).Should().Be(0L);
        BitConverter.DoubleToInt64Bits(square.NormalizedAngle).Should().Be(0L);
    }

    [Fact]
    public void NormalizeRotatedRectangle_ForSquaresUnderAspectFlipPerturbations_ShouldRemainContinuousInMinus45To45Without90DegreeJump()
    {
        // Axis-aligned square with tiny width/height flip perturbations that previously caused 0° <-> -90° 90° jumps
        var s1 = RectangleDetectionCore.NormalizeRotatedRectangle(80.0002, 79.9998, 0.02);
        var s2 = RectangleDetectionCore.NormalizeRotatedRectangle(79.9998, 80.0002, 0.02);
        var s3 = RectangleDetectionCore.NormalizeRotatedRectangle(80.0002, 79.9998, -89.98);
        var s4 = RectangleDetectionCore.NormalizeRotatedRectangle(80.0, 80.0, 90.0);
        var s5 = RectangleDetectionCore.NormalizeRotatedRectangle(80.0, 80.0, -90.0);

        foreach (var item in new[] { s1, s2, s3, s4, s5 })
        {
            item.IsNearSquare.Should().BeTrue();
            item.NormalizedAngle.Should().BeGreaterThanOrEqualTo(-45.0);
            item.NormalizedAngle.Should().BeLessThan(45.0);
        }

        s1.NormalizedAngle.Should().BeApproximately(0.02, 1e-9);
        s2.NormalizedAngle.Should().BeApproximately(0.02, 1e-9);
        s3.NormalizedAngle.Should().BeApproximately(0.02, 1e-9);
        s4.NormalizedAngle.Should().Be(0.0);
        s5.NormalizedAngle.Should().Be(0.0);
        BitConverter.DoubleToInt64Bits(s5.NormalizedAngle).Should().Be(0L);

        // Near -44.99° rotated square with width/height swap must NOT jump to +45.01°
        var r1 = RectangleDetectionCore.NormalizeRotatedRectangle(80.0001, 79.9999, -44.99);
        var r2 = RectangleDetectionCore.NormalizeRotatedRectangle(79.9999, 80.0001, -44.99);
        r1.NormalizedAngle.Should().BeApproximately(-44.99, 1e-9);
        r2.NormalizedAngle.Should().BeApproximately(-44.99, 1e-9);

        // Critical ±45° boundaries fold deterministically to -45.0°
        foreach (var boundaryAngle in new[] { 45.0, -45.0, 44.9999999995, -45.0000000005, 135.0, -135.0 })
        {
            var boundary = RectangleDetectionCore.NormalizeRotatedRectangle(80.0, 80.0, boundaryAngle);
            boundary.NormalizedAngle.Should().Be(-45.0);
        }

        // Slightly oblong rectangle (100 x 99, 1% difference > 1e-4) keeps full [-90°, 90°) long-side orientation
        var oblong = RectangleDetectionCore.NormalizeRotatedRectangle(99.0, 100.0, 0.0);
        oblong.IsNearSquare.Should().BeFalse();
        oblong.NormalizedAngle.Should().Be(-90.0);
    }

    [Theory]
    [InlineData("CV_8U", 1, false, true)]
    [InlineData("CV_8U", 3, false, true)]
    [InlineData("CV_8U", 4, false, true)]
    [InlineData("CV_16U", 1, false, true)]
    [InlineData("CV_16U", 3, false, true)]
    [InlineData("CV_16U", 4, false, true)]
    [InlineData("CV_32F", 1, false, true)]
    [InlineData("CV_32F", 3, false, true)]
    [InlineData("CV_32F", 4, false, true)]
    [InlineData("CV_32F", 1, true, false)]
    [InlineData("CV_32F", 3, true, false)]
    [InlineData("CV_8U", 2, false, false)]
    [InlineData("CV_8S", 1, false, false)]
    [InlineData("CV_16S", 1, false, false)]
    [InlineData("CV_32S", 1, false, false)]
    [InlineData("CV_64F", 1, false, false)]
    public void TryValidateImageLayout_ShouldEnforceDepthChannelAndFiniteFloatRules(
        string depthName,
        int channels,
        bool hasNonFiniteFloat,
        bool expectedValid)
    {
        var valid = RectangleDetectionCore.TryValidateImageLayout(depthName, channels, hasNonFiniteFloat, out var error);

        valid.Should().Be(expectedValid);
        if (!expectedValid)
        {
            error.Should().NotBeNullOrWhiteSpace();
        }
    }

    private static RectangleDetectionOperator CreateSut() =>
        new(Substitute.For<ILogger<RectangleDetectionOperator>>());

    private static Operator CreateOperator(Dictionary<string, object?>? parameters = null)
    {
        var op = new Operator("RectangleDetection", OperatorType.RectangleDetection, 0, 0);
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
