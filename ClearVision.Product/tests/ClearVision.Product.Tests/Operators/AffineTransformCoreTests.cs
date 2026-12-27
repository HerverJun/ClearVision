using System.Globalization;
using System.Reflection;
using System.Text.Json;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using ClearVision.Product.Infrastructure.Services;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;
using Xunit;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Preprocessing, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public class AffineTransformCoreTests
{
    [Theory]
    [InlineData(null, "RotateScaleTranslate")]
    [InlineData("RotateScaleTranslate", "RotateScaleTranslate")]
    [InlineData("  rotatescaletranslate  ", "RotateScaleTranslate")]
    [InlineData("ThreePoint", "ThreePoint")]
    [InlineData("threepoint", "ThreePoint")]
    [InlineData("", null)]
    [InlineData("   ", null)]
    [InlineData("Projective", null)]
    public void ResolveMode_ShouldNormalizeSupportedModesAndRejectInvalidOnes(string? raw, string? expected)
    {
        AffineTransformCore.ResolveMode(raw)?.ToString().Should().Be(expected);
    }

    [Fact]
    public void TryParsePoints_ShouldSupportJsonCoordinateArraysJsonObjectArraysAndManagedCollections()
    {
        AffineTransformCore.TryParsePoints("[[0, 0], [100.5, -20.25], [\"12.75\", \"88.125\"]]", out var fromArrays, out var err1)
            .Should().BeTrue(err1);
        fromArrays.Should().Equal(
            new AffinePoint2D(0.0, 0.0),
            new AffinePoint2D(100.5, -20.25),
            new AffinePoint2D(12.75, 88.125));

        AffineTransformCore.TryParsePoints("[{\"x\":1.5,\"y\":2.5},{\"X\":101.5,\"Y\":2.5},{\"x\":1.5,\"Y\":\"52.5\"}]", out var fromObjects, out var err2)
            .Should().BeTrue(err2);
        fromObjects.Should().Equal(
            new AffinePoint2D(1.5, 2.5),
            new AffinePoint2D(101.5, 2.5),
            new AffinePoint2D(1.5, 52.5));

        var managedObjects = new object[]
        {
            new Position(10.0, 20.0),
            new { X = 110.0, Y = 20.0 },
            new Dictionary<string, object> { ["x"] = 10.0, ["y"] = 120.0 }
        };
        AffineTransformCore.TryParsePoints(managedObjects, out var fromManaged, out var err3)
            .Should().BeTrue(err3);
        fromManaged.Should().Equal(
            new AffinePoint2D(10.0, 20.0),
            new AffinePoint2D(110.0, 20.0),
            new AffinePoint2D(10.0, 120.0));

        using var doc = JsonDocument.Parse("[[5,6],[15,6],[5,16]]");
        AffineTransformCore.TryParsePoints(doc.RootElement, out var fromJsonElement, out var err4)
            .Should().BeTrue(err4);
        fromJsonElement.Should().HaveCount(3);
    }

    [Fact]
    public void TryParsePoints_AndStrictNumericParsing_ShouldBeCultureInvariant()
    {
        var previousCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("fr-FR");

            AffineTransformCore.TryParseStrictDouble("12.375", out var parsedDouble).Should().BeTrue();
            parsedDouble.Should().Be(12.375);

            AffineTransformCore.TryParsePoints("[[\"0.25\",\"1.75\"],[\"100.5\",\"1.75\"],[\"0.25\",\"51.25\"]]", out var points, out var error)
                .Should().BeTrue(error);
            points[0].Should().Be(new AffinePoint2D(0.25, 1.75));
            points[1].Should().Be(new AffinePoint2D(100.5, 1.75));
            points[2].Should().Be(new AffinePoint2D(0.25, 51.25));
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("not-json")]
    [InlineData("[[0,0],[10,\"NaN\"],[0,10]]")]
    [InlineData("[[0,0],[10,\"Infinity\"],[0,10]]")]
    [InlineData("[[0,0],[10,\"-Infinity\"],[0,10]]")]
    [InlineData("[{\"x\":0},{\"x\":10,\"y\":0},{\"x\":0,\"y\":10}]")]
    [InlineData("[[1e400,0],[10,0],[0,10]]")]
    public void TryParsePoints_WithMalformedOrNonFiniteInput_ShouldReturnFalse(string invalidJson)
    {
        AffineTransformCore.TryParsePoints(invalidJson, out _, out var error).Should().BeFalse();
        error.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void TryEnsureNonCollinear_ShouldRejectDuplicateCollinearAndLargeBaselineNearCollinearTriplets()
    {
        // Duplicate / coincident points
        var duplicate = new[] { new AffinePoint2D(10, 20), new AffinePoint2D(10, 20), new AffinePoint2D(50, 80) };
        AffineTransformCore.TryEnsureNonCollinear(duplicate, "SrcPoints", out var dupError).Should().BeFalse();
        dupError.Should().Contain("duplicate");

        // Exact diagonal collinear points
        var collinear = new[] { new AffinePoint2D(5, 10), new AffinePoint2D(25, 50), new AffinePoint2D(45, 90) };
        AffineTransformCore.TryEnsureNonCollinear(collinear, "SrcPoints", out var colError).Should().BeFalse();
        colError.Should().Contain("collinear");

        // Large-baseline near-collinear points (twiceArea = 1e-3 > 1e-6, but altitude = 1e-7 px <= 1e-6 px)
        var largeBaselineNearCollinear = new[]
        {
            new AffinePoint2D(0.0, 0.0),
            new AffinePoint2D(10000.0, 0.0),
            new AffinePoint2D(5000.0, 1e-7)
        };
        AffineTransformCore.TryEnsureNonCollinear(largeBaselineNearCollinear, "DstPoints", out var nearError).Should().BeFalse();
        nearError.Should().Contain("collinear");

        // Non-finite coordinate
        var nonFinite = new[] { new AffinePoint2D(0, 0), new AffinePoint2D(double.NaN, 0), new AffinePoint2D(0, 10) };
        AffineTransformCore.TryEnsureNonCollinear(nonFinite, "SrcPoints", out _).Should().BeFalse();
    }

    [Fact]
    public void TryBuildThreePointMatrix_ShouldReconstructExactAffineMappingInDoublePrecision()
    {
        // True affine matrix:
        // u = 1.25 * x - 0.35 * y + 1024.123456
        // v = 0.40 * x + 0.85 * y - 512.654321
        const double a00 = 1.25, a01 = -0.35, a02 = 1024.123456;
        const double a10 = 0.40, a11 = 0.85, a12 = -512.654321;

        var src = new[]
        {
            new AffinePoint2D(12.5, 18.25),
            new AffinePoint2D(212.75, 33.5),
            new AffinePoint2D(45.125, 198.875)
        };
        var dst = src
            .Select(p => new AffinePoint2D(
                (a00 * p.X) + (a01 * p.Y) + a02,
                (a10 * p.X) + (a11 * p.Y) + a12))
            .ToArray();

        var ok = AffineTransformCore.TryBuildThreePointMatrix(src, dst, out var matrix, out var error);

        ok.Should().BeTrue(error);
        matrix[0][0].Should().BeApproximately(a00, 1e-11);
        matrix[0][1].Should().BeApproximately(a01, 1e-11);
        matrix[0][2].Should().BeApproximately(a02, 1e-9);
        matrix[1][0].Should().BeApproximately(a10, 1e-11);
        matrix[1][1].Should().BeApproximately(a11, 1e-11);
        matrix[1][2].Should().BeApproximately(a12, 1e-9);
    }

    [Fact]
    public void TryBuildRotateScaleTranslateMatrix_ShouldMatchOpenCvCenterRotationScaleTranslateAlgebra()
    {
        // width=160, height=120 => center=(80, 60), angle=90 deg CCW, scale=2.0, tx=10, ty=-5
        // alpha = cos(90)*2 = 0, beta = sin(90)*2 = 2
        // m02 = (1 - 0)*80 - 2*60 + 10 = -30
        // m12 = 2*80 + (1 - 0)*60 - 5 = 215
        var ok = AffineTransformCore.TryBuildRotateScaleTranslateMatrix(
            sourceWidth: 160,
            sourceHeight: 120,
            angleDegrees: 90.0,
            scale: 2.0,
            translateX: 10.0,
            translateY: -5.0,
            out var matrix,
            out var error);

        ok.Should().BeTrue(error);
        matrix[0][0].Should().BeApproximately(0.0, 1e-12);
        matrix[0][1].Should().BeApproximately(2.0, 1e-12);
        matrix[0][2].Should().BeApproximately(-30.0, 1e-12);
        matrix[1][0].Should().BeApproximately(-2.0, 1e-12);
        matrix[1][1].Should().BeApproximately(0.0, 1e-12);
        matrix[1][2].Should().BeApproximately(215.0, 1e-12);

        // Center (80, 60) maps to (80 + tx, 60 + ty) = (90, 55)
        var mappedCenterX = (matrix[0][0] * 80.0) + (matrix[0][1] * 60.0) + matrix[0][2];
        var mappedCenterY = (matrix[1][0] * 80.0) + (matrix[1][1] * 60.0) + matrix[1][2];
        mappedCenterX.Should().BeApproximately(90.0, 1e-12);
        mappedCenterY.Should().BeApproximately(55.0, 1e-12);
    }

    [Fact]
    public void ValidateParameters_ShouldIgnoreInactiveParametersAndHonorMetadataDefaults()
    {
        var sut = new AffineTransformOperator(Substitute.For<ILogger<AffineTransformOperator>>());

        // RotateScaleTranslate mode ignores invalid/empty SrcPoints and DstPoints
        var rstWithInvalidPoints = CreateOperator(
            ("Mode", "RotateScaleTranslate"),
            ("Angle", 15.0),
            ("Scale", 1.25),
            ("SrcPoints", ""),
            ("DstPoints", "[[0,0],[0,0],[0,0]]"));
        sut.ValidateParameters(rstWithInvalidPoints).IsValid.Should().BeTrue();

        // ThreePoint mode ignores invalid Angle, Scale, TranslateX, TranslateY
        var threePointWithInvalidRst = CreateOperator(
            ("Mode", "ThreePoint"),
            ("SrcPoints", "[[0,0],[100,0],[0,100]]"),
            ("DstPoints", "[[10,20],[110,20],[10,120]]"),
            ("Scale", -5.0),
            ("Angle", "NaN"),
            ("TranslateX", "Infinity"),
            ("TranslateY", 999999.0));
        sut.ValidateParameters(threePointWithInvalidRst).IsValid.Should().BeTrue();

        // ThreePoint mode with omitted SrcPoints/DstPoints falls back to [OperatorParam] DefaultValue ("[[0,0],[100,0],[0,100]]")
        var threePointUsingDefaults = CreateOperator(("Mode", "ThreePoint"));
        sut.ValidateParameters(threePointUsingDefaults).IsValid.Should().BeTrue();

        // ThreePoint mode with Parameter-serialized object array
        var threePointObjectArray = CreateOperator(
            ("Mode", "ThreePoint"),
            ("SrcPoints", new object[]
            {
                new { x = 0.0, y = 0.0 },
                new { x = 80.0, y = 0.0 },
                new { x = 0.0, y = 60.0 }
            }),
            ("DstPoints", new object[]
            {
                new { X = 5.0, Y = 10.0 },
                new { X = 85.0, Y = 10.0 },
                new { X = 5.0, Y = 70.0 }
            }));
        sut.ValidateParameters(threePointObjectArray).IsValid.Should().BeTrue();
    }

    [Theory]
    [InlineData("Mode", "UnknownMode")]
    [InlineData("Angle", "NaN")]
    [InlineData("Angle", "Infinity")]
    [InlineData("Angle", "-Infinity")]
    [InlineData("Angle", 4000.0)]
    [InlineData("Scale", "NaN")]
    [InlineData("Scale", "Infinity")]
    [InlineData("Scale", 0.0)]
    [InlineData("Scale", -1.0)]
    [InlineData("Scale", 2000.0)]
    [InlineData("TranslateX", "NaN")]
    [InlineData("TranslateX", "Infinity")]
    [InlineData("TranslateY", "-Infinity")]
    [InlineData("OutputWidth", -1)]
    [InlineData("OutputWidth", 20000)]
    [InlineData("OutputWidth", "12.5")]
    [InlineData("OutputHeight", -10)]
    [InlineData("OutputHeight", "NaN")]
    public void ValidateParameters_WithNonFiniteOrOutOfRangeActiveParameters_ShouldReturnInvalid(string paramName, object invalidValue)
    {
        var sut = new AffineTransformOperator(Substitute.For<ILogger<AffineTransformOperator>>());
        var op = CreateOperator((paramName, invalidValue));

        var result = sut.ValidateParameters(op);

        result.IsValid.Should().BeFalse();
        result.Errors.Should().NotBeEmpty();
    }

    [Fact]
    public void AffineTransformOperator_ShouldDeclareVersionGenerationDependenciesParameterRulesAndImageContracts()
    {
        var type = typeof(AffineTransformOperator);

        var meta = type.GetCustomAttribute<OperatorMetaAttribute>(inherit: false);
        meta.Should().NotBeNull();
        meta!.Version.Should().Be("1.1.0");

        var dependencies = type.GetCustomAttributes<OperatorGenerationDependencyAttribute>(inherit: false)
            .Select(static attr => attr.DependencyType)
            .ToArray();
        dependencies.Should().Contain(typeof(AffineTransformCore));
        dependencies.Should().Contain(typeof(AffineTransformImageContractProvider));
        dependencies.Should().Contain(typeof(ImageContractVariantFactory));

        var ruleList = type.GetCustomAttributes<OperatorParameterRuleAttribute>(inherit: false).ToList();
        ruleList.GroupBy(r => r.Parameter, StringComparer.OrdinalIgnoreCase)
            .Should().OnlyContain(g => g.Count() == 1);

        var rules = ruleList.ToDictionary(static attr => attr.Parameter, StringComparer.OrdinalIgnoreCase);
        foreach (var pointParam in new[] { "SrcPoints", "DstPoints" })
        {
            rules.Should().ContainKey(pointParam);
            rules[pointParam].DisabledWhenAll.Should().Equal("Mode!=ThreePoint");
            rules[pointParam].HiddenWhenAll.Should().Equal("Mode!=ThreePoint");
            rules[pointParam].IgnoredWhenAll.Should().Equal("Mode!=ThreePoint");
        }

        foreach (var rstParam in new[] { "Angle", "Scale", "TranslateX", "TranslateY" })
        {
            rules.Should().ContainKey(rstParam);
            rules[rstParam].DisabledWhenAll.Should().Equal("Mode!=RotateScaleTranslate");
            rules[rstParam].HiddenWhenAll.Should().Equal("Mode!=RotateScaleTranslate");
            rules[rstParam].IgnoredWhenAll.Should().Equal("Mode!=RotateScaleTranslate");
        }

        var metadata = new OperatorFactory().GetMetadata(OperatorType.AffineTransform)!;
        var rstStates = OperatorParameterConstraintEvaluator.ResolveStates(
                metadata,
                new Dictionary<string, object?> { ["Mode"] = "RotateScaleTranslate" })
            .ToDictionary(s => s.Constraint.Parameter, StringComparer.OrdinalIgnoreCase);
        rstStates["SrcPoints"].EffectiveIgnored.Should().BeTrue();
        rstStates["SrcPoints"].EffectiveDisabled.Should().BeTrue();
        rstStates["SrcPoints"].EffectiveVisible.Should().BeFalse();
        rstStates["Scale"].EffectiveIgnored.Should().BeFalse();
        rstStates["Scale"].EffectiveDisabled.Should().BeFalse();
        rstStates["Scale"].EffectiveVisible.Should().BeTrue();

        var threePointStates = OperatorParameterConstraintEvaluator.ResolveStates(
                metadata,
                new Dictionary<string, object?> { ["Mode"] = "ThreePoint" })
            .ToDictionary(s => s.Constraint.Parameter, StringComparer.OrdinalIgnoreCase);
        threePointStates["SrcPoints"].EffectiveIgnored.Should().BeFalse();
        threePointStates["SrcPoints"].EffectiveDisabled.Should().BeFalse();
        threePointStates["SrcPoints"].EffectiveVisible.Should().BeTrue();
        threePointStates["Scale"].EffectiveIgnored.Should().BeTrue();
        threePointStates["Scale"].EffectiveDisabled.Should().BeTrue();
        threePointStates["Scale"].EffectiveVisible.Should().BeFalse();

        var imageContract = metadata.ImageInputContracts.Should().ContainSingle().Subject;
        imageContract.SupportedDepths.Should().Contain(["CV_8U", "CV_16U", "CV_16S", "CV_32F", "CV_64F"]);
        imageContract.SupportedChannels.Should().Equal(1, 3, 4);

        var floatingVariants = imageContract.Variants
            .Where(v => v.Admission == ImageContractAdmission.Allowed && v.Depth is "CV_32F" or "CV_64F")
            .ToArray();
        floatingVariants.Should().HaveCount(6);
        floatingVariants.Should().OnlyContain(v =>
            v.InputValuePolicy == ImageContractInputValuePolicy.RejectNonFinite &&
            v.FailureCode == "IMAGE_NONFINITE_INPUT");
    }

    private static Operator CreateOperator(params (string Name, object Value)[] parameters)
    {
        var op = new Operator("AffineTransform", OperatorType.AffineTransform, 0, 0);
        foreach (var (name, value) in parameters)
        {
            op.AddParameter(new Parameter(Guid.NewGuid(), name, name, string.Empty, "string", value));
        }

        return op;
    }

    [Fact]
    public void TryResolveSettings_WithJsonNullPipeLabelModeAndDuplicateCaseParams_ShouldHandleCleanly()
    {
        using var nullDoc = System.Text.Json.JsonDocument.Parse("null");
        var nullParamOp = CreateOperator(
            ("Mode", "RotateScaleTranslate|旋转缩放平移"),
            ("Angle", nullDoc.RootElement.Clone()),
            ("OutputWidth", nullDoc.RootElement.Clone()));
        AffineTransformCore.TryResolveSettings(nullParamOp, out var settings, out var err).Should().BeTrue(err);
        settings.Mode.Should().Be(AffineTransformMode.RotateScaleTranslate);
        settings.AngleDegrees.Should().Be(0.0);
        settings.OutputWidth.Should().Be(0);

        var dupCaseOp = CreateOperator(("Angle", 15.0), ("angle", 30.0));
        AffineTransformCore.TryResolveSettings(dupCaseOp, out _, out var dupErr).Should().BeFalse();
        dupErr.Should().Contain("Duplicate");
    }
}
