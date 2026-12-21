using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Calibration;
using ClearVision.Product.Infrastructure.Operators;
using ClearVision.Product.Infrastructure.Services;
using FluentAssertions;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(
    TestDomain.Calibration,
    TestPurpose.Regression,
    TestLane.Pr,
    TestEvidenceType.Contract,
    TestOracleType.Contract,
    TestResourceRequirement.None,
    TestExpectedDuration.Fast,
    TestFlakyPolicy.Blocking,
    "operator-quality")]
public sealed class TranslationRotationCalibrationCoreTests
{
    [Fact]
    public void Metadata_ShouldDeclareGenerationDependenciesSingleCnfRulesSatisfiedByInputPortsAnd28VariantImageContract()
    {
        var operatorClrType = typeof(TranslationRotationCalibrationOperator);
        var metaAttr = operatorClrType.GetCustomAttribute<OperatorMetaAttribute>(inherit: false);
        metaAttr.Should().NotBeNull();
        metaAttr!.Version.Should().Be("1.2.0");

        var dependencies = operatorClrType
            .GetCustomAttributes<OperatorGenerationDependencyAttribute>(inherit: false)
            .Select(attr => attr.DependencyType)
            .Where(type => type is not null)
            .ToArray();
        dependencies.Should().Contain(new[]
        {
            typeof(TranslationRotationCalibrationCore),
            typeof(TranslationRotationCalibrationImageContractProvider),
            typeof(CalibrationBundleV2),
            typeof(CalibrationBundleV2Helpers),
            typeof(CalibrationBundleV2Json),
            typeof(CalibrationAssetCandidateOutput),
            typeof(OperatorImageDepthHelper),
            typeof(ImageInputRuntimeContractEvaluator)
        });

        var ruleAttrs = operatorClrType
            .GetCustomAttributes<OperatorParameterRuleAttribute>(inherit: false)
            .ToArray();
        ruleAttrs.Select(r => r.Parameter).Should().OnlyHaveUniqueItems("each parameter may declare at most one CNF rule");
        ruleAttrs.Select(r => r.Parameter).Should().BeEquivalentTo(new[]
        {
            "CalibrationPoints",
            "CalibrationAssetId",
            "RobustResidualThreshold",
            "RobustMaxIterations",
            "RobustMinInlierRatio",
            "HuberDelta"
        });

        var rulesByParam = ruleAttrs.ToDictionary(r => r.Parameter, StringComparer.Ordinal);
        rulesByParam["CalibrationPoints"].SatisfiedByInputPorts.Should().Equal("CalibrationPoints");
        rulesByParam["CalibrationPoints"].RequiredPolicy.Should().Be(OperatorParameterRequiredPolicy.Optional);
        rulesByParam["CalibrationAssetId"].RequiredPolicy.Should().Be(OperatorParameterRequiredPolicy.Optional);

        var metadata = new OperatorFactory().GetMetadata(OperatorType.TranslationRotationCalibration);
        metadata.Should().NotBeNull();
        metadata!.InputPorts.Should().Contain(p => p.Name == "Image" && !p.IsRequired && p.DataType == PortDataType.Image);
        metadata.InputPorts.Should().Contain(p => p.Name == "CalibrationPoints" && !p.IsRequired && p.DataType == PortDataType.Any);

        // None mode: all 4 robust parameters disabled/hidden/ignored
        var noneStates = OperatorParameterConstraintEvaluator
            .ResolveStates(metadata, new Dictionary<string, object?> { ["RobustMode"] = "None" })
            .ToDictionary(s => s.Constraint.Parameter, StringComparer.Ordinal);
        foreach (var param in new[] { "RobustResidualThreshold", "RobustMaxIterations", "RobustMinInlierRatio", "HuberDelta" })
        {
            noneStates[param].EffectiveDisabled.Should().BeTrue(param);
            noneStates[param].EffectiveVisible.Should().BeFalse(param);
            noneStates[param].EffectiveIgnored.Should().BeTrue(param);
        }

        // Ransac mode: shared robust params active; HuberDelta disabled/hidden/ignored
        var ransacStates = OperatorParameterConstraintEvaluator
            .ResolveStates(metadata, new Dictionary<string, object?> { ["RobustMode"] = "Ransac" })
            .ToDictionary(s => s.Constraint.Parameter, StringComparer.Ordinal);
        foreach (var param in new[] { "RobustResidualThreshold", "RobustMaxIterations", "RobustMinInlierRatio" })
        {
            ransacStates[param].EffectiveDisabled.Should().BeFalse(param);
            ransacStates[param].EffectiveVisible.Should().BeTrue(param);
            ransacStates[param].EffectiveIgnored.Should().BeFalse(param);
        }
        ransacStates["HuberDelta"].EffectiveDisabled.Should().BeTrue();
        ransacStates["HuberDelta"].EffectiveVisible.Should().BeFalse();
        ransacStates["HuberDelta"].EffectiveIgnored.Should().BeTrue();

        // Huber mode: all 4 robust parameters active
        var huberStates = OperatorParameterConstraintEvaluator
            .ResolveStates(metadata, new Dictionary<string, object?> { ["RobustMode"] = "Huber" })
            .ToDictionary(s => s.Constraint.Parameter, StringComparer.Ordinal);
        foreach (var param in new[] { "RobustResidualThreshold", "RobustMaxIterations", "RobustMinInlierRatio", "HuberDelta" })
        {
            huberStates[param].EffectiveDisabled.Should().BeFalse(param);
            huberStates[param].EffectiveVisible.Should().BeTrue(param);
            huberStates[param].EffectiveIgnored.Should().BeFalse(param);
        }

        // 28-variant Image contract verification
        metadata.ImageInputContracts.Should().ContainSingle();
        var contract = metadata.ImageInputContracts[0];
        contract.InputPort.Should().Be("Image");
        contract.ImplicitConversionPolicy.Should().NotContainEquivalentOf("MinMax");
        contract.SupportedDepths.Should().BeEquivalentTo(new[] { "CV_8U", "CV_16U", "CV_32F" });
        contract.SupportedChannels.Should().Equal(1, 3, 4);
        contract.Variants.Should().HaveCount(28);
        contract.Variants.Should().NotContain(v => v.Admission == ImageContractAdmission.Unknown);

        contract.Variants.Where(v => v.Admission == ImageContractAdmission.Allowed).Should().HaveCount(9);
        contract.Variants.Single(v => v.Depth == "CV_8U" && v.Channels == 3)
            .Verification.Should().Be(ImageContractVerification.VerifiedSupport);
        contract.Variants.Where(v => v.Admission == ImageContractAdmission.Allowed && !(v.Depth == "CV_8U" && v.Channels == 3))
            .Should().OnlyContain(v => v.Verification == ImageContractVerification.VerifiedConversion);
        contract.Variants.Where(v => v.Depth == "CV_32F" && v.Admission == ImageContractAdmission.Allowed)
            .Should().OnlyContain(v =>
                v.InputValuePolicy == ImageContractInputValuePolicy.RejectNonFinite &&
                v.FailureCode == "IMAGE_NONFINITE_INPUT");

        contract.Variants.Where(v => v.Channels == 2)
            .Should().HaveCount(7)
            .And.OnlyContain(v =>
                v.Admission == ImageContractAdmission.Rejected &&
                v.FailureCode == "IMAGE_CHANNELS_UNSUPPORTED");

        contract.Variants.Where(v => v.Channels != 2 && v.Admission == ImageContractAdmission.Rejected)
            .Should().HaveCount(12)
            .And.OnlyContain(v => v.FailureCode == "IMAGE_DEPTH_UNSUPPORTED");

        ImageContractPresentationBuilder.IsDefaultAiRecommendation(metadata.Lifecycle, metadata.ImageInputContracts)
            .Should().BeTrue();
        ImageContractPresentationBuilder.RequiresAiDisclosure(metadata.Lifecycle, metadata.ImageInputContracts)
            .Should().BeFalse();
    }

    [Fact]
    public void ValidateParameters_ShouldExemptUnconfiguredOrDefaultEmptyPoints_WhileRejectingExplicitInvalidPoints()
    {
        var factory = new OperatorFactory();
        var defaultFactoryOp = factory.CreateOperator(OperatorType.TranslationRotationCalibration, "TRCal", 0, 0);
        TranslationRotationCalibrationCore.ValidateParameters(defaultFactoryOp).IsValid.Should().BeTrue();

        foreach (var emptyPayload in new object?[]
                 {
                     null,
                     string.Empty,
                     "   ",
                     "[]",
                     "[   ]",
                     "<pending>",
                     JsonDocument.Parse("[]").RootElement.Clone(),
                     Array.Empty<object>()
                 })
        {
            var op = CreateOperator(emptyPayload is null
                ? new Dictionary<string, object>()
                : new Dictionary<string, object> { ["CalibrationPoints"] = emptyPayload });
            TranslationRotationCalibrationCore.ValidateParameters(op).IsValid.Should().BeTrue();

            // At execution time without port input, empty/default points must fail closed
            TranslationRotationCalibrationCore.TryExecuteCalibration(
                    op,
                    inputs: null,
                    CancellationToken.None,
                    out _,
                    out var runtimeErr)
                .Should().BeFalse();
            runtimeErr.Should().Contain("at least 3 valid points");
        }

        var metadata = factory.GetMetadata(OperatorType.TranslationRotationCalibration)!;
        OperatorParameterConstraintEvaluator.Validate(
                metadata,
                new Dictionary<string, object?> { ["CalibrationPoints"] = "[]" },
                satisfiedInputPorts: new HashSet<string>(["CalibrationPoints"], StringComparer.OrdinalIgnoreCase))
            .Should().BeEmpty();

        // Explicit malformed or insufficient points must still fail static ValidateParameters
        foreach (var badPoints in new object[]
                 {
                     "{not-json",
                     "{}",
                     "[{\"imageX\":0,\"imageY\":0,\"robotX\":0,\"robotY\":0}]",
                     JsonSerializer.Serialize(new[]
                     {
                         new { imageX = 0.0, imageY = 0.0, robotX = 0.0, robotY = 0.0 },
                         new { imageX = 10.0, imageY = 0.0, robotX = 10.0, robotY = 0.0 },
                         new { imageX = 20.0, imageY = 0.0, robotX = 20.0, robotY = 0.0 }
                     })
                 })
        {
            var invalidOp = CreateOperator(new Dictionary<string, object>
            {
                ["CalibrationPoints"] = badPoints
            });
            TranslationRotationCalibrationCore.ValidateParameters(invalidOp).IsValid.Should().BeFalse();
        }
    }

    [Fact]
    public void PhysicalIsolation_ShouldIgnoreInactiveRobustParameters_AndFailClosedOnActiveInvalidParameters()
    {
        var validPoints = BuildSyntheticPointsJson(count: 8, scale: 0.5, rotationDeg: 25.0, tx: 10.0, ty: -20.0);

        TranslationRotationCalibrationCore.TryParseStrictDouble(double.NaN, out _).Should().BeFalse();
        TranslationRotationCalibrationCore.TryParseStrictDouble(double.PositiveInfinity, out _).Should().BeFalse();
        TranslationRotationCalibrationCore.TryParseStrictInt(double.NaN, out _).Should().BeFalse();
        TranslationRotationCalibrationCore.TryParseStrictInt(double.PositiveInfinity, out _).Should().BeFalse();

        // 1. RobustMode == None physically isolates all 4 robust parameters
        var noneWithDirtyHidden = CreateOperator(new Dictionary<string, object>
        {
            ["CalibrationPoints"] = validPoints,
            ["Method"] = "LeastSquares",
            ["RobustMode"] = "None",
            ["RobustResidualThreshold"] = -999.0,
            ["RobustMaxIterations"] = "corrupted-int",
            ["RobustMinInlierRatio"] = "NaN",
            ["HuberDelta"] = true
        });
        TranslationRotationCalibrationCore.ValidateParameters(noneWithDirtyHidden).IsValid.Should().BeTrue();
        TranslationRotationCalibrationCore.TryExecuteCalibration(
                noneWithDirtyHidden,
                inputs: null,
                CancellationToken.None,
                out var noneRes,
                out var noneErr)
            .Should().BeTrue(noneErr);
        noneRes.Accepted.Should().BeTrue();

        // 2. RobustMode == Ransac physically isolates HuberDelta
        var ransacWithDirtyHuber = CreateOperator(new Dictionary<string, object>
        {
            ["CalibrationPoints"] = validPoints,
            ["Method"] = "SVD",
            ["RobustMode"] = "Ransac",
            ["RobustResidualThreshold"] = 0.30,
            ["RobustMaxIterations"] = 128,
            ["RobustMinInlierRatio"] = 0.5,
            ["HuberDelta"] = "NaN"
        });
        TranslationRotationCalibrationCore.ValidateParameters(ransacWithDirtyHuber).IsValid.Should().BeTrue();

        // 3. Active invalid parameters must fail closed in both ValidateParameters and TryExecuteCalibration
        var activeInvalidCases = new Dictionary<string, object>[]
        {
            new() { ["Method"] = "Affine" },
            new() { ["Method"] = 123 },
            new() { ["RobustMode"] = "Tukey" },
            new() { ["RobustMode"] = "999" },
            new() { ["RobustMode"] = 1 },
            new() { ["CalibrationAssetId"] = 999 },
            new() { ["RobustMode"] = "Ransac", ["RobustResidualThreshold"] = 0.0 },
            new() { ["RobustMode"] = "Ransac", ["RobustResidualThreshold"] = -0.1 },
            new() { ["RobustMode"] = "Ransac", ["RobustResidualThreshold"] = "1,000" },
            new() { ["RobustMode"] = "Ransac", ["RobustMaxIterations"] = 0 },
            new() { ["RobustMode"] = "Ransac", ["RobustMaxIterations"] = 10001 },
            new() { ["RobustMode"] = "Ransac", ["RobustMaxIterations"] = 16.5 },
            new() { ["RobustMode"] = "Ransac", ["RobustMaxIterations"] = true },
            new() { ["RobustMode"] = "Ransac", ["RobustMinInlierRatio"] = 0.05 },
            new() { ["RobustMode"] = "Ransac", ["RobustMinInlierRatio"] = 1.05 },
            new() { ["RobustMode"] = "Huber", ["HuberDelta"] = 0.0 },
            new() { ["RobustMode"] = "Huber", ["HuberDelta"] = "NaN" },
            new() { ["RobustMode"] = "Huber", ["HuberDelta"] = true }
        };

        foreach (var dict in activeInvalidCases)
        {
            dict["CalibrationPoints"] = validPoints;
            var op = CreateOperator(dict);
            TranslationRotationCalibrationCore.ValidateParameters(op).IsValid.Should().BeFalse();
            TranslationRotationCalibrationCore.TryExecuteCalibration(op, null, CancellationToken.None, out _, out _)
                .Should().BeFalse();
        }
    }

    [Fact]
    public void CultureInvariance_AndStrictPointParsing_ShouldRejectBooleansThousandSeparatorsAndMalformedAngles()
    {
        var originalCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");

            var op = CreateOperator(new Dictionary<string, object>
            {
                ["Method"] = " LeastSquares ",
                ["RobustMode"] = " Huber ",
                ["RobustResidualThreshold"] = "0.30",
                ["RobustMaxIterations"] = "256.0",
                ["RobustMinInlierRatio"] = "0.5",
                ["HuberDelta"] = "0.15",
                ["CalibrationPoints"] = """
                                        [
                                          {"imageX":"0.0","imageY":"0.0","robotX":"10.5","robotY":"-20.25","angle":null},
                                          {"imageX":"20.0","imageY":"0.0","robotX":"20.5","robotY":"-20.25","angle":null},
                                          {"imageX":"0.0","imageY":"30.0","robotX":"10.5","robotY":"-5.25","angle":null},
                                          {"imageX":"20.0","imageY":"30.0","robotX":"20.5","robotY":"-5.25","angle":null}
                                        ]
                                        """
            });

            TranslationRotationCalibrationCore.ValidateParameters(op).IsValid.Should().BeTrue();
            TranslationRotationCalibrationCore.TryExecuteCalibration(op, null, CancellationToken.None, out var res, out var err)
                .Should().BeTrue(err);
            res.Accepted.Should().BeTrue();
            res.RotationDeg.Should().BeApproximately(0.0, 1e-12);
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }

        // Thousand separator, boolean, NaN/Infinity, missing robotY, malformed angle must all be rejected
        var invalidSamplesJson = new[]
        {
            """[{"imageX":"1,000","imageY":0,"robotX":0,"robotY":0},{"imageX":10,"imageY":0,"robotX":10,"robotY":0},{"imageX":0,"imageY":10,"robotX":0,"robotY":10}]""",
            """[{"imageX":true,"imageY":0,"robotX":0,"robotY":0},{"imageX":10,"imageY":0,"robotX":10,"robotY":0},{"imageX":0,"imageY":10,"robotX":0,"robotY":10}]""",
            """[{"imageX":"NaN","imageY":0,"robotX":0,"robotY":0},{"imageX":10,"imageY":0,"robotX":10,"robotY":0},{"imageX":0,"imageY":10,"robotX":0,"robotY":10}]""",
            """[{"imageX":0,"imageY":0,"robotX":"Infinity","robotY":0},{"imageX":10,"imageY":0,"robotX":10,"robotY":0},{"imageX":0,"imageY":10,"robotX":0,"robotY":10}]""",
            """[{"imageX":0,"imageY":0,"robotX":0},{"imageX":10,"imageY":0,"robotX":10,"robotY":0},{"imageX":0,"imageY":10,"robotX":0,"robotY":10}]""",
            """[{"imageX":0,"imageY":0,"robotX":0,"robotY":0,"angle":"1,000"},{"imageX":10,"imageY":0,"robotX":10,"robotY":0,"angle":0},{"imageX":0,"imageY":10,"robotX":0,"robotY":10,"angle":0},{"imageX":10,"imageY":10,"robotX":10,"robotY":10,"angle":0}]""",
            """[{"imageX":0,"imageY":0,"robotX":0,"robotY":0,"angle":false},{"imageX":10,"imageY":0,"robotX":10,"robotY":0},{"imageX":0,"imageY":10,"robotX":0,"robotY":10},{"imageX":10,"imageY":10,"robotX":10,"robotY":10}]"""
        };

        foreach (var badJson in invalidSamplesJson)
        {
            var badOp = CreateOperator(new Dictionary<string, object>
            {
                ["CalibrationPoints"] = badJson,
                ["RobustMode"] = "None"
            });
            TranslationRotationCalibrationCore.ValidateParameters(badOp).IsValid.Should().BeFalse(badJson);
            TranslationRotationCalibrationCore.TryExecuteCalibration(badOp, null, CancellationToken.None, out _, out _)
                .Should().BeFalse(badJson);
        }
    }

    [Fact]
    public void InputPortCalibrationPoints_ShouldOverrideParameter_SupportStructuredCollections_AndFailClosedOnNullOrDuplicateKeys()
    {
        var opWithEmptyParam = CreateOperator(new Dictionary<string, object>
        {
            ["Method"] = "SVD",
            ["CalibrationPoints"] = "[]"
        });

        var portList = new ArrayList
        {
            new Hashtable { ["imageX"] = 0.0, ["imageY"] = 0.0, ["robotX"] = 100.0, ["robotY"] = 200.0 },
            new Hashtable { ["imageX"] = 10.0, ["imageY"] = 0.0, ["robotX"] = 100.0, ["robotY"] = 210.0 },
            new Hashtable { ["imageX"] = 0.0, ["imageY"] = 10.0, ["robotX"] = 90.0, ["robotY"] = 200.0 },
            new Hashtable { ["imageX"] = 10.0, ["imageY"] = 10.0, ["robotX"] = 90.0, ["robotY"] = 210.0 }
        };

        TranslationRotationCalibrationCore.TryExecuteCalibration(
                opWithEmptyParam,
                new Dictionary<string, object> { ["calibrationPoints"] = portList },
                CancellationToken.None,
                out var result,
                out var error)
            .Should().BeTrue(error);
        result.RotationDeg.Should().BeApproximately(90.0, 1e-12);
        result.Fit.Scale.Should().BeApproximately(1.0, 1e-12);
        result.Accepted.Should().BeTrue();

        // Explicit null on port must NOT silently fall back to parameter
        var opWithValidFallback = CreateOperator(new Dictionary<string, object>
        {
            ["CalibrationPoints"] = BuildSyntheticPointsJson(6, 1.0, 0.0, 0.0, 0.0)
        });
        TranslationRotationCalibrationCore.TryExecuteCalibration(
                opWithValidFallback,
                new Dictionary<string, object> { ["CalibrationPoints"] = null! },
                CancellationToken.None,
                out _,
                out var nullPortErr)
            .Should().BeFalse();
        nullPortErr.Should().Contain("CalibrationPoints");

        // Duplicate case-variant port keys must fail closed
        TranslationRotationCalibrationCore.TryExecuteCalibration(
                opWithEmptyParam,
                new Dictionary<string, object>
                {
                    ["CalibrationPoints"] = portList,
                    ["calibrationpoints"] = portList
                },
                CancellationToken.None,
                out _,
                out var dupErr)
            .Should().BeFalse();
        dupErr.Should().Contain("Ambiguous duplicate input keys");
    }

    [Theory]
    [InlineData("LeastSquares", 1e12, 0.5, 10.0)]
    [InlineData("SVD", 1e12, 1.0, 1.0)]
    [InlineData("LeastSquares", 1e8, 0.5, 1e-3)]
    [InlineData("SVD", 1e8, 1.0, 1e-3)]
    public void ExtremeGeodeticOffsets_WithMillimeterAndMicronIncrements_ShouldSolveAccuratelyWithoutCatastrophicCancellation(
        string method,
        double geodeticOffset,
        double trueScale,
        double localSpan)
    {
        var srcOffsetX = geodeticOffset;
        var srcOffsetY = -geodeticOffset;
        var dstOffsetX = 2.0 * geodeticOffset;
        var dstOffsetY = 3.0 * geodeticOffset;
        const double trueAngleDeg = 33.0;
        var rad = trueAngleDeg * (Math.PI / 180.0);
        double cos = Math.Cos(rad), sin = Math.Sin(rad);

        var localCoords = new (double U, double V)[]
        {
            (0.0, 0.0),
            (localSpan, 0.0),
            (0.0, localSpan),
            (localSpan, localSpan),
            (2.0 * localSpan, 0.5 * localSpan),
            (0.5 * localSpan, 2.0 * localSpan)
        };

        var samples = localCoords.Select((pt, idx) =>
        {
            var ru = trueScale * ((cos * pt.U) - (sin * pt.V));
            var rv = trueScale * ((sin * pt.U) + (cos * pt.V));
            return new TranslationRotationCalibrationPoint(
                idx,
                srcOffsetX + pt.U,
                srcOffsetY + pt.V,
                dstOffsetX + ru,
                dstOffsetY + rv,
                AngleDeg: null);
        }).ToList();

        var op = CreateOperator(new Dictionary<string, object>
        {
            ["Method"] = method,
            ["RobustMode"] = "None"
        });

        TranslationRotationCalibrationCore.TryExecuteCalibration(
                op,
                new Dictionary<string, object> { ["CalibrationPoints"] = samples },
                CancellationToken.None,
                out var result,
                out var error)
            .Should().BeTrue(error);

        // Input coordinates at 3 * geodeticOffset carry inherent IEEE-754 53-bit ULP quantization
        var inputCoordUlp = Math.BitIncrement(3.0 * geodeticOffset) - (3.0 * geodeticOffset);
        var angleToleranceDeg = Math.Max(1e-3, (inputCoordUlp / localSpan) * (180.0 / Math.PI));
        var scaleTolerance = Math.Max(1e-4, inputCoordUlp / localSpan);

        result.RotationDeg.Should().BeApproximately(trueAngleDeg, angleToleranceDeg);
        result.Fit.Scale.Should().BeApproximately(trueScale, scaleTolerance);
        double.IsFinite(result.InlierStats.RmsError).Should().BeTrue();
        double.IsFinite(result.InlierStats.MaxError).Should().BeTrue();
        result.Accepted.Should().BeTrue();
        CalibrationBundleV2Helpers.IsFiniteMatrix(result.Fit.Matrix).Should().BeTrue();
    }

    [Fact]
    public void ExtremeCoordinateMagnitudes1e150_ShouldNotOverflowSquaring_AndUnsupportedScaleOrOverflowingSpanShouldFailClosed()
    {
        const double coordMagnitude = 1e150;
        const double trueScale = 2.5;
        const double trueAngleDeg = -42.0;
        var rad = trueAngleDeg * (Math.PI / 180.0);
        double cos = Math.Cos(rad), sin = Math.Sin(rad);

        var baseGrid = new (double X, double Y)[]
        {
            (-1.0, -1.0), (1.0, -1.0), (-1.0, 1.0), (1.0, 1.0),
            (2.0, 0.0), (0.0, 2.0), (-2.0, 0.5), (0.5, -2.0)
        };

        // 1. Arbitrary rotation & scale at 1e150 (where dx^2 + dy^2 = 1e300..Infinity without ScaleB pre-scaling)
        var nonAxisPoints = baseGrid.Select((pt, idx) =>
        {
            var ix = pt.X * coordMagnitude;
            var iy = pt.Y * coordMagnitude;
            var rx = trueScale * ((cos * ix) - (sin * iy));
            var ry = trueScale * ((sin * ix) + (cos * iy));
            return new TranslationRotationCalibrationPoint(idx, ix, iy, rx, ry, null);
        }).ToList();

        TranslationRotationCalibrationCore.TryExecuteCalibration(
                CreateOperator(new Dictionary<string, object> { ["Method"] = "LeastSquares", ["RobustMode"] = "None" }),
                new Dictionary<string, object> { ["CalibrationPoints"] = nonAxisPoints },
                CancellationToken.None,
                out var nonAxisResult,
                out var nonAxisError)
            .Should().BeTrue(nonAxisError);
        nonAxisResult.RotationDeg.Should().BeApproximately(trueAngleDeg, 1e-10);
        nonAxisResult.Fit.Scale.Should().BeApproximately(trueScale, 1e-10);
        double.IsFinite(nonAxisResult.InlierStats.RmsError).Should().BeTrue();
        double.IsFinite(nonAxisResult.InlierStats.MaxError).Should().BeTrue();

        // 2. Exact 90-deg rotation + power-of-two scale (2.0) at 1e150 with a 1e150 outlier in RANSAC mode
        // verifies inliers have 0.0 residual (<= 0.30) while AllPointCalibrationError max-prescaled RMS stays finite
        var exactRansacPoints = baseGrid.Select((pt, idx) =>
        {
            var ix = pt.X * coordMagnitude;
            var iy = pt.Y * coordMagnitude;
            return new TranslationRotationCalibrationPoint(idx, ix, iy, -2.0 * iy, 2.0 * ix, null);
        }).ToList();
        exactRansacPoints.Add(new TranslationRotationCalibrationPoint(
            exactRansacPoints.Count,
            0.5 * coordMagnitude,
            0.5 * coordMagnitude,
            -9.0 * coordMagnitude,
            7.0 * coordMagnitude,
            null));

        var ransacOp = CreateOperator(new Dictionary<string, object>
        {
            ["Method"] = "LeastSquares",
            ["RobustMode"] = "Ransac",
            ["RobustResidualThreshold"] = 0.30,
            ["RobustMinInlierRatio"] = 0.5
        });

        TranslationRotationCalibrationCore.TryExecuteCalibration(
                ransacOp,
                new Dictionary<string, object> { ["CalibrationPoints"] = exactRansacPoints },
                CancellationToken.None,
                out var ransacResult,
                out var ransacError)
            .Should().BeTrue(ransacError);

        ransacResult.RotationDeg.Should().BeApproximately(90.0, 1e-12);
        ransacResult.Fit.Scale.Should().BeApproximately(2.0, 1e-12);
        ransacResult.Fit.OutlierPositions.Should().ContainSingle().Which.Should().Be(exactRansacPoints.Count - 1);
        ransacResult.Accepted.Should().BeTrue();
        double.IsFinite(ransacResult.AllPointStats.RmsError).Should().BeTrue();
        double.IsFinite(ransacResult.AllPointStats.MaxError).Should().BeTrue();
        ransacResult.AllPointStats.RmsError.Should().BeGreaterThan(1e149);

        // 3. Scale > MaximumSupportedScale (1e12) must fail closed cleanly
        var excessiveScalePoints = baseGrid.Take(4).Select((pt, idx) =>
            new TranslationRotationCalibrationPoint(idx, pt.X, pt.Y, pt.X * 1e15, pt.Y * 1e15, null)).ToList();
        TranslationRotationCalibrationCore.TryExecuteCalibration(
                CreateOperator(new Dictionary<string, object> { ["Method"] = "LeastSquares" }),
                new Dictionary<string, object> { ["CalibrationPoints"] = excessiveScalePoints },
                CancellationToken.None,
                out _,
                out var scaleErr)
            .Should().BeFalse();
        scaleErr.Should().Contain("outside the supported finite range");

        // 4. Coordinate span overflowing double.MaxValue ([-1e308, +1e308]) must fail closed cleanly
        var spanOverflowPoints = new List<TranslationRotationCalibrationPoint>
        {
            new(0, -1e308, 0.0, -1e308, 0.0, null),
            new(1, 1e308, 0.0, 1e308, 0.0, null),
            new(2, 0.0, 1e308, 0.0, 1e308, null)
        };
        TranslationRotationCalibrationCore.TryExecuteCalibration(
                CreateOperator(new Dictionary<string, object> { ["Method"] = "SVD" }),
                new Dictionary<string, object> { ["CalibrationPoints"] = spanOverflowPoints },
                CancellationToken.None,
                out _,
                out var spanErr)
            .Should().BeFalse();
        spanErr.Should().Contain("overflows finite IEEE-754 bounds");
    }

    [Fact]
    public void RigidSvd_WithMirrorReflectionData_ShouldStrictlyEnforceDeterminantPlusOne()
    {
        // Case 1: Asymmetric right-triangle mirror reflection (x, y) -> (x, -y)
        var asymmetricMirror = new List<TranslationRotationCalibrationPoint>
        {
            new(0, 0.0, 0.0, 0.0, 0.0, null),
            new(1, 20.0, 0.0, 20.0, 0.0, null),
            new(2, 0.0, 10.0, 0.0, -10.0, null)
        };

        TranslationRotationCalibrationCore.TrySolveTransform(
                asymmetricMirror,
                TranslationRotationCalibrationSolveMethod.RigidSvd,
                TranslationRotationCalibrationAngleConstraint.None,
                out var asymMatrix,
                out var asymScale,
                out var asymErr)
            .Should().BeTrue(asymErr);
        asymScale.Should().Be(1.0);
        var asymDet = (asymMatrix[0][0] * asymMatrix[1][1]) - (asymMatrix[0][1] * asymMatrix[1][0]);
        asymDet.Should().BeApproximately(1.0, 1e-12, "SVD rigid mode must enforce det(R) = +1 and never emit a reflection");

        // Case 2: Equilateral triangle mirror reflection where h00 + h11 == 0 and h01 == h10 (rho == 0 tie)
        var h = 10.0 * Math.Sqrt(3.0);
        var symmetricMirror = new List<TranslationRotationCalibrationPoint>
        {
            new(0, -10.0, 0.0, -10.0, 0.0, null),
            new(1, 10.0, 0.0, 10.0, 0.0, null),
            new(2, 0.0, h, 0.0, -h, null)
        };

        TranslationRotationCalibrationCore.TrySolveTransform(
                symmetricMirror,
                TranslationRotationCalibrationSolveMethod.RigidSvd,
                TranslationRotationCalibrationAngleConstraint.None,
                out var symMatrix,
                out var symScale,
                out var symErr)
            .Should().BeTrue(symErr);
        symScale.Should().Be(1.0);
        var symDet = (symMatrix[0][0] * symMatrix[1][1]) - (symMatrix[0][1] * symMatrix[1][0]);
        symDet.Should().BeApproximately(1.0, 1e-12, "even symmetric traceless reflections must project onto SO(2) with det(R) = +1");
    }

    [Fact]
    public void DeterministicExecution_ShouldProduceStableCalibrationBundleAndMatchGovernedPayloadHash()
    {
        var fixedTimestamp = new DateTime(2026, 12, 19, 0, 0, 0, DateTimeKind.Utc);
        var pointsJson = BuildSyntheticPointsJson(
            count: 16,
            scale: 0.4,
            rotationDeg: -18.5,
            tx: 125.0,
            ty: -64.0,
            outlierIndex: 5,
            outlierOffsetX: 30.0,
            outlierOffsetY: -25.0);

        var op = CreateOperator(new Dictionary<string, object>
        {
            ["CalibrationPoints"] = pointsJson,
            ["Method"] = "LeastSquares",
            ["RobustMode"] = "Ransac",
            ["CalibrationAssetId"] = "tr-cal-asset-v2"
        });

        TranslationRotationCalibrationCore.TryExecuteCalibration(
                op,
                null,
                CancellationToken.None,
                out var run1,
                out var err1,
                fixedTimestamp)
            .Should().BeTrue(err1);
        TranslationRotationCalibrationCore.TryExecuteCalibration(
                op,
                null,
                CancellationToken.None,
                out var run2,
                out var err2,
                fixedTimestamp)
            .Should().BeTrue(err2);

        run1.CalibrationDataJson.Should().Be(run2.CalibrationDataJson);
        run1.OutputData["CalibrationContentHash"].Should().Be(run2.OutputData["CalibrationContentHash"]);
        CalibrationAssetCandidateAssertions.ShouldMatchGovernedSavePayload(run1.OutputData, "tr-cal-asset-v2");

        foreach (var scalarKey in new[]
                 {
                     "CalibrationError",
                     "MaxCalibrationError",
                     "AllPointCalibrationError",
                     "AllPointMaxCalibrationError",
                     "RotationDeg"
                 })
        {
            double.IsFinite(Convert.ToDouble(run1.OutputData[scalarKey], CultureInfo.InvariantCulture))
                .Should().BeTrue(scalarKey);
        }
    }

    [Fact]
    public void BuildOverlayPlan_ShouldClipExtremeCoordinatesWithinSafeOpenCv16BitFixedPointBounds()
    {
        var matrix = new[]
        {
            new[] { 1.0, 0.0, 0.0 },
            new[] { 0.0, 1.0, 0.0 }
        };
        var points = new List<TranslationRotationCalibrationPoint>
        {
            new(0, 120.4, 80.6, 125.0, 84.0, null),
            new(1, 1e9, -1e9, 120.0, 80.0, null),
            new(2, 1e150, 1e150, 1e150, 1e150, null),
            new(3, -50000.0, 200.0, 50000.0, 200.0, null)
        };

        var plan = TranslationRotationCalibrationCore.BuildOverlayPlan(
            points,
            outlierPositions: new[] { 1, 2 },
            matrix,
            imageWidth: 640,
            imageHeight: 480);

        plan.Markers.Should().ContainSingle("only point 0 lies within the safe [0..640, 0..480] + margin viewport");
        plan.Markers[0].CenterX.Should().Be(120);
        plan.Markers[0].CenterY.Should().Be(81);
        plan.Markers[0].IsOutlier.Should().BeFalse();

        plan.ResidualSegments.Should().NotBeEmpty();
        foreach (var marker in plan.Markers)
        {
            Math.Abs(marker.CenterX).Should().BeLessThan(TranslationRotationCalibrationCore.MaxSafeOpenCvDrawCoord);
            Math.Abs(marker.CenterY).Should().BeLessThan(TranslationRotationCalibrationCore.MaxSafeOpenCvDrawCoord);
            Math.Abs(marker.LabelX).Should().BeLessThan(TranslationRotationCalibrationCore.MaxSafeOpenCvDrawCoord);
            Math.Abs(marker.LabelY).Should().BeLessThan(TranslationRotationCalibrationCore.MaxSafeOpenCvDrawCoord);
        }

        foreach (var seg in plan.ResidualSegments)
        {
            Math.Abs(seg.StartX).Should().BeLessThan(TranslationRotationCalibrationCore.MaxSafeOpenCvDrawCoord);
            Math.Abs(seg.StartY).Should().BeLessThan(TranslationRotationCalibrationCore.MaxSafeOpenCvDrawCoord);
            Math.Abs(seg.EndX).Should().BeLessThan(TranslationRotationCalibrationCore.MaxSafeOpenCvDrawCoord);
            Math.Abs(seg.EndY).Should().BeLessThan(TranslationRotationCalibrationCore.MaxSafeOpenCvDrawCoord);
        }
    }

    [Fact]
    public void TryResolveMethodAndRobustMode_WithPipeLabelOptions_ShouldNormalizeCorrectly()
    {
        TranslationRotationCalibrationCore.TryResolveMethod("LeastSquares|最小二乘相似变换", out var lsMethod)
            .Should().BeTrue();
        lsMethod.Should().Be(TranslationRotationCalibrationSolveMethod.SimilarityLeastSquares);

        TranslationRotationCalibrationCore.TryResolveMethod("SVD|SVD刚性正交变换", out var svdMethod)
            .Should().BeTrue();
        svdMethod.Should().Be(TranslationRotationCalibrationSolveMethod.RigidSvd);

        TranslationRotationCalibrationCore.TryResolveRobustMode("Ransac|RANSAC随机采样一致性", out var ransacMode)
            .Should().BeTrue();
        ransacMode.Should().Be(TranslationRotationCalibrationRobustMode.Ransac);

        TranslationRotationCalibrationCore.TryResolveRobustMode("Huber|Huber迭代重加权", out var huberMode)
            .Should().BeTrue();
        huberMode.Should().Be(TranslationRotationCalibrationRobustMode.Huber);

        TranslationRotationCalibrationCore.TryResolveMethod("SVD|", out _).Should().BeFalse();
        TranslationRotationCalibrationCore.TryResolveRobustMode("|None", out _).Should().BeFalse();
    }

    private static Operator CreateOperator(Dictionary<string, object> parameters)
    {
        var op = new Operator("TranslationRotationCalibration", OperatorType.TranslationRotationCalibration, 0, 0);
        foreach (var (name, value) in parameters)
        {
            op.AddParameter(new Parameter(Guid.NewGuid(), name, name, string.Empty, "string", value));
        }

        return op;
    }

    private static string BuildSyntheticPointsJson(
        int count,
        double scale,
        double rotationDeg,
        double tx,
        double ty,
        int outlierIndex = -1,
        double outlierOffsetX = 0.0,
        double outlierOffsetY = 0.0)
    {
        var rad = rotationDeg * (Math.PI / 180.0);
        double cos = Math.Cos(rad), sin = Math.Sin(rad);
        var list = new List<object>(count);
        for (var i = 0; i < count; i++)
        {
            var ix = 15.0 + ((i % 5) * 40.0);
            var iy = 25.0 + ((i / 5) * 35.0);
            var rx = (scale * ((cos * ix) - (sin * iy))) + tx;
            var ry = (scale * ((sin * ix) + (cos * iy))) + ty;
            if (i == outlierIndex)
            {
                rx += outlierOffsetX;
                ry += outlierOffsetY;
            }

            list.Add(new
            {
                imageX = ix,
                imageY = iy,
                robotX = rx,
                robotY = ry
            });
        }

        return JsonSerializer.Serialize(list);
    }
}
