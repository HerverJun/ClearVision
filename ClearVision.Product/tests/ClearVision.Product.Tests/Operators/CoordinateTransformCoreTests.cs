using System.Collections;
using System.Globalization;
using System.Numerics;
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
using ClearVision.Product.Tests.TestData;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using OpenCvSharp;
using Xunit;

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
public sealed class CoordinateTransformCoreTests
{
    [Fact]
    public void OperatorMetadata_ShouldDeclareVersion110GenerationDependenciesParameterRulesAndImageContractProvider()
    {
        var operatorType = typeof(CoordinateTransformOperator);

        var meta = operatorType.GetCustomAttribute<OperatorMetaAttribute>(inherit: false);
        meta.Should().NotBeNull();
        meta!.Version.Should().Be("1.1.0");

        var contractAttr = operatorType.GetCustomAttribute<OperatorImageContractProviderAttribute>(inherit: false);
        contractAttr.Should().NotBeNull();
        contractAttr!.ProviderType.Should().Be(typeof(CoordinateTransformImageContractProvider));

        var dependencyTypes = operatorType
            .GetCustomAttributes<OperatorGenerationDependencyAttribute>(inherit: false)
            .Where(attr => attr.DependencyType != null)
            .Select(attr => attr.DependencyType!)
            .ToArray();
        dependencyTypes.Should().Contain(
        [
            typeof(CoordinateTransformCore),
            typeof(CoordinateTransformImageContractProvider),
            typeof(ImageContractVariantFactory),
            typeof(OperatorImageDepthHelper),
            typeof(CalibrationBundleV2Json),
            typeof(CalibrationPlanarTransformRuntime)
        ]);

        var rules = operatorType
            .GetCustomAttributes<OperatorParameterRuleAttribute>(inherit: false)
            .ToArray();
        rules.Should().HaveCount(3);
        rules.Select(r => r.Parameter.ToLowerInvariant()).Should().OnlyHaveUniqueItems();

        var pixelXRule = rules.Single(r => r.Parameter == "PixelX");
        pixelXRule.RequiredPolicy.Should().Be(OperatorParameterRequiredPolicy.Optional);
        pixelXRule.SatisfiedByInputPorts.Should().Equal("PixelX");
        pixelXRule.ReasonCode.Should().Be(CoordinateTransformCore.PixelXFallbackRuleReasonCode);

        var pixelYRule = rules.Single(r => r.Parameter == "PixelY");
        pixelYRule.RequiredPolicy.Should().Be(OperatorParameterRequiredPolicy.Optional);
        pixelYRule.SatisfiedByInputPorts.Should().Equal("PixelY");
        pixelYRule.ReasonCode.Should().Be(CoordinateTransformCore.PixelYFallbackRuleReasonCode);

        var calibrationDataRule = rules.Single(r => r.Parameter == "CalibrationData");
        calibrationDataRule.RequiredPolicy.Should().Be(OperatorParameterRequiredPolicy.Optional);
        calibrationDataRule.SatisfiedByInputPorts.Should().Equal("CalibrationData");
        calibrationDataRule.ReasonCode.Should().Be(CoordinateTransformCore.CalibrationDataFallbackRuleReasonCode);
    }

    [Fact]
    public void ImageContractProvider_ShouldCoverAll28StandardVariantsWithZeroUnknownAndNoMinMaxSubstring()
    {
        var metadata = new OperatorFactory().GetMetadata(OperatorType.CoordinateTransform)!;
        var contract = metadata.ImageInputContracts.Should().ContainSingle().Subject;

        contract.InputPort.Should().Be("Image");
        contract.SupportedDepths.Should().Equal("CV_8U", "CV_16U", "CV_32F");
        contract.SupportedChannels.Should().Equal(1, 3, 4);
        contract.NonFinitePolicy.Should().Be("RejectNaNAndInfinityForFloatingVariants");
        contract.ImplicitConversionPolicy.Should().NotContainEquivalentOf("MinMax");
        contract.Variants.Should().HaveCount(28);
        contract.Variants.Should().NotContain(v =>
            v.Admission == ImageContractAdmission.Unknown ||
            v.Verification == ImageContractVerification.Unknown);

        var allowed = contract.Variants.Where(v => v.Admission == ImageContractAdmission.Allowed).ToArray();
        allowed.Should().HaveCount(9);
        allowed.Single(v => v.Depth == "CV_8U" && v.Channels == 3)
            .Verification.Should().Be(ImageContractVerification.VerifiedSupport);
        allowed.Where(v => !(v.Depth == "CV_8U" && v.Channels == 3))
            .Should().OnlyContain(v => v.Verification == ImageContractVerification.VerifiedConversion);
        allowed.Where(v => v.Depth == "CV_32F")
            .Should().OnlyContain(v =>
                v.InputValuePolicy == ImageContractInputValuePolicy.RejectNonFinite &&
                v.FailureCode == "IMAGE_NONFINITE_INPUT");

        contract.Variants.Where(v => v.Channels == 2 && v.Depth is "CV_8U" or "CV_16U" or "CV_32F")
            .Should().HaveCount(3)
            .And.OnlyContain(v =>
                v.Admission == ImageContractAdmission.Rejected &&
                v.Verification == ImageContractVerification.VerifiedRejection &&
                v.FailureCode == "IMAGE_CHANNELS_UNSUPPORTED");

        contract.Variants.Where(v => v.Depth is "CV_8S" or "CV_16S" or "CV_32S" or "CV_64F")
            .Should().HaveCount(16)
            .And.OnlyContain(v =>
                v.Admission == ImageContractAdmission.Rejected &&
                v.Verification == ImageContractVerification.VerifiedRejection &&
                v.FailureCode == "IMAGE_DEPTH_UNSUPPORTED");
    }

    [Fact]
    public void ValidateParameters_ShouldNeverBlockSatisfiedByInputPortsFallbackParameters()
    {
        var sut = new CoordinateTransformOperator(NullLogger<CoordinateTransformOperator>.Instance);
        using var doc = JsonDocument.Parse("""{"obj":{"bad":1}}""");

        foreach (var dirtyValue in new object[]
                 {
                     "abc",
                     "1,000",
                     "12,5",
                     "NaN",
                     "Infinity",
                     "-Infinity",
                     "1e309",
                     true,
                     doc.RootElement.GetProperty("obj").Clone()
                 })
        {
            var op = CreateOperator(
                ("PixelX", dirtyValue),
                ("PixelY", dirtyValue),
                ("CalibrationData", CalibrationBundleV2TestData.CreatePreviewBundleJson()));

            sut.ValidateParameters(op).IsValid.Should().BeTrue(
                "ValidateParameters runs without connection topology and must not block SatisfiedByInputPorts fallback parameters");
        }

        var metadata = new OperatorFactory().GetMetadata(OperatorType.CoordinateTransform)!;
        var satisfiedPorts = new HashSet<string>(["PixelX", "PixelY"], StringComparer.OrdinalIgnoreCase);
        var violations = OperatorParameterConstraintEvaluator.Validate(
            metadata,
            new Dictionary<string, object?>
            {
                ["PixelX"] = "<pending>",
                ["PixelY"] = "<pending>"
            },
            requireExplicitResourceConfiguration: true,
            satisfiedInputPorts: satisfiedPorts);
        violations.Should().BeEmpty();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [InlineData("abc")]
    [InlineData("1,000")]
    [InlineData("12,5")]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("-Infinity")]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    [InlineData(float.NaN)]
    public async Task ExecuteAsync_WhenExplicitPixelInputPortIsMalformed_ShouldFailClosedWithoutFallingBackToParameter(object badPortValue)
    {
        var sut = new CoordinateTransformOperator(NullLogger<CoordinateTransformOperator>.Instance);
        var validBundle = CalibrationBundleV2TestData.CreateAcceptedScaleOffsetBundleJson();

        foreach (var targetPort in new[] { "PixelX", "PixelY" })
        {
            var op = CreateOperator(
                ("PixelX", 100.0),
                ("PixelY", 50.0),
                ("CalibrationData", validBundle));

            var inputs = new Dictionary<string, object>
            {
                ["CalibrationData"] = validBundle,
                ["PixelX"] = 100.0,
                ["PixelY"] = 50.0,
                [targetPort] = badPortValue
            };

            var result = await sut.ExecuteAsync(op, inputs);
            result.IsSuccess.Should().BeFalse($"explicit malformed '{targetPort}' input port must never silently fall back to parameter 0.0 or 100.0");
            result.ErrorMessage.Should().Contain(targetPort);
        }
    }

    [Fact]
    public async Task ExecuteAsync_UnderCommaDecimalCulture_ShouldParseInvariantDotAndRejectCommaOrThousands()
    {
        var sut = new CoordinateTransformOperator(NullLogger<CoordinateTransformOperator>.Instance);
        var validBundle = CalibrationBundleV2TestData.CreateAcceptedScaleOffsetBundleJson();
        var previousCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");

            var validOp = CreateOperator(
                ("PixelX", "125.5"),
                ("PixelY", "-40.25"),
                ("CalibrationData", validBundle));
            var okResult = await sut.ExecuteAsync(validOp, null);
            okResult.IsSuccess.Should().BeTrue(okResult.ErrorMessage);
            var okOutput = okResult.OutputData.Should().NotBeNull().And.Subject!;
            ((double)okOutput["PixelX"]).Should().BeApproximately(125.5, 1e-12);
            ((double)okOutput["PixelY"]).Should().BeApproximately(-40.25, 1e-12);
            ((double)okOutput["PhysicalX"]).Should().BeApproximately(125.5 * 0.02, 1e-12);
            ((double)okOutput["PhysicalY"]).Should().BeApproximately(-40.25 * 0.02, 1e-12);

            var thousandsParamOp = CreateOperator(
                ("PixelX", "1,000"),
                ("PixelY", 10.0),
                ("CalibrationData", validBundle));
            (await sut.ExecuteAsync(thousandsParamOp, null)).IsSuccess.Should().BeFalse();

            var commaDecimalParamOp = CreateOperator(
                ("PixelX", 10.0),
                ("PixelY", "12,5"),
                ("CalibrationData", validBundle));
            (await sut.ExecuteAsync(commaDecimalParamOp, null)).IsSuccess.Should().BeFalse();
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
        }
    }

    [Fact]
    public async Task ExecuteAsync_WhenInputPortsSatisfyDirtyFallbackParameters_ShouldIsolateFallbackAndSucceed()
    {
        var sut = new CoordinateTransformOperator(NullLogger<CoordinateTransformOperator>.Instance);
        var validBundle = CalibrationBundleV2TestData.CreateAcceptedScaleOffsetBundleJson();

        var op = CreateOperator(
            ("PixelX", "<pending_x>"),
            ("PixelY", "NaN"),
            ("CalibrationData", "{corrupt_inline_json"));

        var result = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["PixelX"] = "200.5",
            ["PixelY"] = 80,
            ["CalibrationData"] = validBundle
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var output = result.OutputData.Should().NotBeNull().And.Subject!;
        output.Should().ContainKeys(
            "PixelX", "PixelY", "PhysicalX", "PhysicalY",
            "TransformModel", "CalibrationKind", "SourceFrame", "TargetFrame", "Unit");
        ((double)output["PixelX"]).Should().BeApproximately(200.5, 1e-12);
        ((double)output["PixelY"]).Should().BeApproximately(80.0, 1e-12);
        ((double)output["PhysicalX"]).Should().BeApproximately(4.01, 1e-12);
        ((double)output["PhysicalY"]).Should().BeApproximately(1.6, 1e-12);
        output["TransformModel"].Should().Be("ScaleOffset");
        output["CalibrationKind"].Should().Be("RigidTransform2D");
        output["SourceFrame"].Should().Be("image");
        output["TargetFrame"].Should().Be("world");
        output["Unit"].Should().Be("mm");
    }

    [Fact]
    public void TryCreateValidatedMatrix_ShouldRejectNonFiniteAndSingularScaleOffsetSimilarityAffineAndHomography()
    {
        // 1. NaN / Infinity in 2x3 and 3x3
        CoordinateTransformCore.TryCreateValidatedMatrix(
                new CalibrationTransform2DV2
                {
                    Model = TransformModelV2.Affine,
                    Matrix = [[1.0, double.NaN, 0.0], [0.0, 1.0, 0.0]]
                },
                out _,
                out var nanErr)
            .Should().BeFalse();
        nanErr.Should().Contain("NaN or Infinity");

        CoordinateTransformCore.TryCreateValidatedMatrix(
                new CalibrationTransform2DV2
                {
                    Model = TransformModelV2.Homography,
                    Matrix = [[1.0, 0.0, 0.0], [0.0, double.PositiveInfinity, 0.0], [0.0, 0.0, 1.0]]
                },
                out _,
                out var infErr)
            .Should().BeFalse();
        infErr.Should().Contain("NaN or Infinity");

        // 2. ScaleOffset with |sy| <= 1e-12 even when |sx * sy| > 1e-12, or off-diagonal shear
        CoordinateTransformCore.TryCreateValidatedMatrix(
                new CalibrationTransform2DV2
                {
                    Model = TransformModelV2.ScaleOffset,
                    Matrix = [[1e6, 0.0, 10.0], [0.0, 1e-13, 20.0]]
                },
                out _,
                out var scaleSingularErr)
            .Should().BeFalse();
        scaleSingularErr.Should().Contain("ScaleOffset");

        CoordinateTransformCore.TryCreateValidatedMatrix(
                new CalibrationTransform2DV2
                {
                    Model = TransformModelV2.ScaleOffset,
                    Matrix = [[1.0, 0.05, 0.0], [0.0, 1.0, 0.0]]
                },
                out _,
                out var scaleShearErr)
            .Should().BeFalse();
        scaleShearErr.Should().Contain("off-diagonal");

        // 3. Affine / Similarity scale-invariant determinant: huge-scale rank-1 matrix where raw |det| = 1.0 > 1e-12
        CoordinateTransformCore.TryCreateValidatedMatrix(
                new CalibrationTransform2DV2
                {
                    Model = TransformModelV2.Affine,
                    Matrix = [[1e8, 2e8, 5.0], [2e8, 4e8 + 1e-8, 10.0]]
                },
                out _,
                out var affineSingularErr)
            .Should().BeFalse();
        affineSingularErr.Should().Contain("singular");

        CoordinateTransformCore.TryCreateValidatedMatrix(
                new CalibrationTransform2DV2
                {
                    Model = TransformModelV2.Similarity,
                    Matrix = [[0.0, 0.0, 12.0], [0.0, 0.0, -5.0]]
                },
                out _,
                out var zeroLinearErr)
            .Should().BeFalse();
        zeroLinearErr.Should().Contain("zero");

        // 4. Homography scale-invariant determinant: scaled singular 3x3 where raw |det(H)| >> 1e-12
        CoordinateTransformCore.TryCreateValidatedMatrix(
                new CalibrationTransform2DV2
                {
                    Model = TransformModelV2.Homography,
                    Matrix =
                    [
                        [1e6, 2e6, 3e6],
                        [2e6, 4e6, 6e6 + 1e-8],
                        [0.0, 0.0, 1e6]
                    ]
                },
                out _,
                out var homographySingularErr)
            .Should().BeFalse();
        homographySingularErr.Should().Contain("singular");
    }

    [Fact]
    public void TryCreateValidatedMatrix_WithValidMicroAndLargeScaleMatrices_ShouldNotOverflowOrFalseReject()
    {
        // Valid 0.01 um/px expressed in meters (1e-8 m/px, raw det = 1e-16 < 1e-12, but condition number = 1!)
        CoordinateTransformCore.TryCreateValidatedMatrix(
                new CalibrationTransform2DV2
                {
                    Model = TransformModelV2.Affine,
                    Matrix = [[1e-8, 0.0, 0.5], [0.0, 1e-8, -0.25]]
                },
                out var microAffine,
                out var microErr)
            .Should().BeTrue(microErr);
        CoordinateTransformCore.TryApplyForward(in microAffine, 1e6, 2e6, out var mx, out var my, out var applyErr)
            .Should().BeTrue(applyErr);
        mx.Should().BeApproximately(0.51, 1e-12);
        my.Should().BeApproximately(-0.23, 1e-12);

        // Projective scale invariance: H and 1e120 * H represent the exact same homography without frobNorm^3 overflow
        var baseH = new CalibrationTransform2DV2
        {
            Model = TransformModelV2.Homography,
            Matrix =
            [
                [0.05, 0.002, 10.0],
                [-0.001, 0.04, 20.0],
                [1e-5, -2e-5, 1.0]
            ]
        };
        const double lambda = 1e120;
        var scaledH = new CalibrationTransform2DV2
        {
            Model = TransformModelV2.Homography,
            Matrix =
            [
                [0.05 * lambda, 0.002 * lambda, 10.0 * lambda],
                [-0.001 * lambda, 0.04 * lambda, 20.0 * lambda],
                [1e-5 * lambda, -2e-5 * lambda, 1.0 * lambda]
            ]
        };

        CoordinateTransformCore.TryCreateValidatedMatrix(baseH, out var matBase, out var err1).Should().BeTrue(err1);
        CoordinateTransformCore.TryCreateValidatedMatrix(scaledH, out var matScaled, out var err2).Should().BeTrue(err2);

        CoordinateTransformCore.TryApplyForward(in matBase, 320.0, 240.0, out var bx, out var by, out _).Should().BeTrue();
        CoordinateTransformCore.TryApplyForward(in matScaled, 320.0, 240.0, out var sx, out var sy, out _).Should().BeTrue();
        sx.Should().BeApproximately(bx, 1e-12);
        sy.Should().BeApproximately(by, 1e-12);
    }

    [Fact]
    public void TryApplyForward_HomographyProjectiveHorizon_ShouldRejectExactAndScaledNearZeroDenominator()
    {
        // Projectively scaled well-conditioned homography: lambda * [[1, 0, 0], [0, 1, 0], [0.001, 0, -1]] with lambda = 1e9
        CoordinateTransformCore.TryCreateValidatedMatrix(
                new CalibrationTransform2DV2
                {
                    Model = TransformModelV2.Homography,
                    Matrix =
                    [
                        [1e9, 0.0, 0.0],
                        [0.0, 1e9, 0.0],
                        [1e6, 0.0, -1e9]
                    ]
                },
                out var matrix,
                out var createErr)
            .Should().BeTrue(createErr);

        // Exact horizon x = 1000 => w = 0
        CoordinateTransformCore.TryApplyForward(in matrix, 1000.0, 50.0, out _, out _, out var exactZeroErr)
            .Should().BeFalse();
        exactZeroErr.Should().Contain("Projective singularity");

        // Perturbed horizon x = 1000 + 1e-13 => |w| = 1e-7 > 1e-12 absolute,
        // but |w| <= 1e-12 * (|h20*x| + |h21*y| + |h22|) = 2e-3 => must still reject!
        CoordinateTransformCore.TryApplyForward(in matrix, 1000.0 + 1e-13, 50.0, out _, out _, out var relZeroErr)
            .Should().BeFalse();
        relZeroErr.Should().Contain("Projective singularity");

        // Safe away from horizon x = 500 => w = -5e8, u = 5e11, v = 5e10 => (-1000, -100)
        CoordinateTransformCore.TryApplyForward(in matrix, 500.0, 50.0, out var px, out var py, out var okErr)
            .Should().BeTrue(okErr);
        px.Should().BeApproximately(-1000.0, 1e-12);
        py.Should().BeApproximately(-100.0, 1e-12);
    }

    [Fact]
    public async Task ExecuteAsync_CompositePointAndBatchPoints_ShouldPreserveCanonicalFieldsAndEmitPhysicalPoints()
    {
        var sut = new CoordinateTransformOperator(NullLogger<CoordinateTransformOperator>.Instance);
        var affineJson = CreateBundleJson(
            CalibrationKindV2.PlanarTransform2D,
            TransformModelV2.Affine,
            [
                [0.1, -0.05, 10.0],
                [0.05, 0.1, -5.0]
            ]);
        var op = CreateOperator(("CalibrationData", affineJson));

        // 1. Composite Point payloads (Position, Point2d, Vector2, Dictionary, JSON)
        foreach (var pointPayload in new object[]
                 {
                     new Position(200.0, 100.0),
                     new Point2d(200.0, 100.0),
                     new Point2f(200.0f, 100.0f),
                     new Vector2(200.0f, 100.0f),
                     new Dictionary<string, object> { ["X"] = 200.0, ["Y"] = 100.0 },
                     "{\"PixelX\":200.0,\"PixelY\":100.0}"
                 })
        {
            var singleRes = await sut.ExecuteAsync(op, new Dictionary<string, object>
            {
                ["Point"] = pointPayload
            });
            singleRes.IsSuccess.Should().BeTrue(singleRes.ErrorMessage);
            var singleOut = singleRes.OutputData.Should().NotBeNull().And.Subject!;
            ((double)singleOut["PhysicalX"]).Should().BeApproximately(25.0, 1e-9);
            ((double)singleOut["PhysicalY"]).Should().BeApproximately(15.0, 1e-9);
        }

        // 2. Hashtable with null value must fail closed
        var corruptHashtable = new Hashtable { ["X"] = null, ["Y"] = 100.0 };
        (await sut.ExecuteAsync(op, new Dictionary<string, object> { ["Point"] = corruptHashtable }))
            .IsSuccess.Should().BeFalse();

        // 3. Batch Points -> PhysicalPoints + PointCount + primary scalar fields
        var batchRes = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Points"] = new[]
            {
                new Position(0.0, 0.0),
                new Position(200.0, 100.0)
            }
        });
        batchRes.IsSuccess.Should().BeTrue(batchRes.ErrorMessage);
        var batchOut = batchRes.OutputData.Should().NotBeNull().And.Subject!;
        ((double)batchOut["PixelX"]).Should().Be(0.0);
        ((double)batchOut["PixelY"]).Should().Be(0.0);
        ((double)batchOut["PhysicalX"]).Should().BeApproximately(10.0, 1e-12);
        ((double)batchOut["PhysicalY"]).Should().BeApproximately(-5.0, 1e-12);
        batchOut["PointCount"].Should().Be(2);
        var physicalPoints = batchOut["PhysicalPoints"].Should().BeAssignableTo<IReadOnlyList<Position>>().Subject;
        physicalPoints.Should().HaveCount(2);
        physicalPoints[1].X.Should().BeApproximately(25.0, 1e-12);
        physicalPoints[1].Y.Should().BeApproximately(15.0, 1e-12);

        // 4. Conflicting PixelX + Point must fail closed
        var conflictRes = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["PixelX"] = 10.0,
            ["Point"] = new Position(20.0, 30.0)
        });
        conflictRes.IsSuccess.Should().BeFalse();
    }

    [Fact]
    public void BuildOverlayPlan_ShouldGuardSafeViewportLimit16384AndFormatLabelsWithInvariantCulture()
    {
        var previousCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");

            // Boundary ±16384 is inside safe fixed-point drawing envelope
            var boundaryResult = new CoordinateTransformResult(
                16_384.0,
                -16_384.0,
                327.68,
                -327.68,
                TransformModelV2.ScaleOffset,
                CalibrationKindV2.PlanarTransform2D,
                "image",
                "world",
                "mm",
                CoordinateTransformInputSourceMode.ScalarInputPorts,
                [new CoordinateTransformPoint2D(16_384.0, -16_384.0)],
                [new CoordinateTransformPoint2D(327.68, -327.68)]);

            var boundaryPlan = CoordinateTransformCore.BuildOverlayPlan(in boundaryResult);
            boundaryPlan.HasPrimaryMarker.Should().BeTrue();
            boundaryPlan.Circles.Should().HaveCount(2);
            boundaryPlan.TextLines[0].Text.Should().Be("Pixel: (16384.00, -16384.00)");
            boundaryPlan.TextLines[1].Text.Should().Be("Physical: (327.6800, -327.6800) mm");
            boundaryPlan.TextLines[2].Text.Should().Be("Model: ScaleOffset");

            // Huge coordinates (1e8 and -1e12 > Int32.MaxValue) skip Cv2.Circle without Int32 overflow, keeping text labels
            var hugeResult = new CoordinateTransformResult(
                1e8,
                -1e12,
                2e6,
                -2e10,
                TransformModelV2.Affine,
                CalibrationKindV2.PlanarTransform2D,
                "image",
                "world",
                "mm",
                CoordinateTransformInputSourceMode.ScalarInputPorts,
                [new CoordinateTransformPoint2D(1e8, -1e12)],
                [new CoordinateTransformPoint2D(2e6, -2e10)]);

            var hugePlan = CoordinateTransformCore.BuildOverlayPlan(in hugeResult);
            hugePlan.HasPrimaryMarker.Should().BeFalse();
            hugePlan.Circles.Should().BeEmpty();
            hugePlan.TextLines.Should().HaveCount(3);
            hugePlan.TextLines[0].Text.Should().Contain("100000000.00");
            hugePlan.TextLines[2].Text.Should().Be("Model: Affine");
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithRejectedOrMismatchedCalibrationBundles_ShouldFailClosed()
    {
        var sut = new CoordinateTransformOperator(NullLogger<CoordinateTransformOperator>.Instance);

        // Preview / unaccepted bundle
        var previewRes = await sut.ExecuteAsync(
            CreateOperator(),
            new Dictionary<string, object> { ["CalibrationData"] = CalibrationBundleV2TestData.CreatePreviewBundleJson() });
        previewRes.IsSuccess.Should().BeFalse();

        // CameraIntrinsics kind is unsupported for 2D planar CoordinateTransform
        var cameraRes = await sut.ExecuteAsync(
            CreateOperator(),
            new Dictionary<string, object> { ["CalibrationData"] = CalibrationBundleV2TestData.CreateAcceptedCameraBundleJson() });
        cameraRes.IsSuccess.Should().BeFalse();
        cameraRes.ErrorMessage.Should().Contain("Unsupported CalibrationKind");

        // Non-string CalibrationData input port must fail closed without falling back to inline parameter
        var opWithValidInline = CreateOperator(("CalibrationData", CalibrationBundleV2TestData.CreateAcceptedScaleOffsetBundleJson()));
        var nonStringPortRes = await sut.ExecuteAsync(
            opWithValidInline,
            new Dictionary<string, object> { ["CalibrationData"] = 12345 });
        nonStringPortRes.IsSuccess.Should().BeFalse();
        nonStringPortRes.ErrorMessage.Should().Contain("CalibrationData");
    }

    [Fact]
    public async Task Homography_WithSmallPixelScaleAndLargeRobotOriginOffset_ShouldSucceedWhileRejectingCollapsedAxes()
    {
        // Codex P2 回归测试：小像素到物理比例尺 + 大机械手原点偏移 H = [[0.01, 0, 1000], [0, 0.01, 0], [0, 0, 1]]
        // 原始 |det(H)| / ||H||_F^3 ≈ 1e-13，但在归一化源/目标坐标域下局部雅可比条件数为 1，绝不可误判为奇异。
        var offsetHomography = new CalibrationTransform2DV2
        {
            Model = TransformModelV2.Homography,
            Matrix =
            [
                [0.01, 0.0, 1000.0],
                [0.0, 0.01, 0.0],
                [0.0, 0.0, 1.0]
            ]
        };
        CoordinateTransformCore.TryCreateValidatedMatrix(offsetHomography, out var offsetMatrix, out var offsetErr)
            .Should().BeTrue(offsetErr);
        CoordinateTransformCore.TryApplyForward(in offsetMatrix, 100.0, 200.0, out var px, out var py, out var applyErr)
            .Should().BeTrue(applyErr);
        px.Should().BeApproximately(1001.0, 1e-12);
        py.Should().BeApproximately(2.0, 1e-12);

        // 微米级比例尺（1e-8 m/px）+ 千米级原点偏移 + 透视倾角，同样必须通过
        var tiltedOffsetBundle = CreateBundleJson(
            CalibrationKindV2.PlanarTransform2D,
            TransformModelV2.Homography,
            [
                [-0.19, 0.0, 1000.0],
                [-0.10, 0.01, 500.0],
                [-2e-4, 0.0, 1.0]
            ]);
        var sut = new CoordinateTransformOperator(NullLogger<CoordinateTransformOperator>.Instance);
        var execRes = await sut.ExecuteAsync(
            CreateOperator(("PixelX", 100.0), ("PixelY", 200.0)),
            new Dictionary<string, object> { ["CalibrationData"] = tiltedOffsetBundle });
        execRes.IsSuccess.Should().BeTrue(execRes.ErrorMessage);
        ((double)execRes.OutputData!["PhysicalX"]).Should().BeApproximately((-19.0 + 1000.0) / 0.98, 1e-10);
        ((double)execRes.OutputData["PhysicalY"]).Should().BeApproximately((-10.0 + 2.0 + 500.0) / 0.98, 1e-10);

        // 源原点 (0, 0) 恰好位于消隐线 w = 0 上但非退化的合法射影单应矩阵，同样通过
        var horizonAtOrigin = new CalibrationTransform2DV2
        {
            Model = TransformModelV2.Homography,
            Matrix =
            [
                [0.01, 0.0, 1000.0],
                [0.0, 0.01, 500.0],
                [1e-3, 0.0, 0.0]
            ]
        };
        CoordinateTransformCore.TryCreateValidatedMatrix(horizonAtOrigin, out var horizonMat, out var horizonErr)
            .Should().BeTrue(horizonErr);
        CoordinateTransformCore.TryApplyForward(in horizonMat, 1000.0, 200.0, out var hx, out var hy, out var hApplyErr)
            .Should().BeTrue(hApplyErr);
        hx.Should().BeApproximately(1010.0, 1e-12);
        hy.Should().BeApproximately(502.0, 1e-12);

        // 真实秩亏单应矩阵（例如 Y 轴坍缩为常数 Y=20 或 X 轴恒等于 1000）依然严格失败关闭
        CoordinateTransformCore.TryCreateValidatedMatrix(
                new CalibrationTransform2DV2
                {
                    Model = TransformModelV2.Homography,
                    Matrix =
                    [
                        [0.01, 0.0, 1000.0],
                        [1e-18, 1e-18, 20.0],
                        [0.0, 0.0, 1.0]
                    ]
                },
                out _,
                out var collapsedYErr)
            .Should().BeFalse();
        collapsedYErr.Should().Contain("singular");

        CoordinateTransformCore.TryCreateValidatedMatrix(
                new CalibrationTransform2DV2
                {
                    Model = TransformModelV2.Homography,
                    Matrix =
                    [
                        [0.01, 0.0, 1000.0],
                        [0.0, 0.01, 0.0],
                        [1e-5, 0.0, 1.0]
                    ]
                },
                out _,
                out var constantXErr)
            .Should().BeFalse();
        constantXErr.Should().Contain("singular");
    }

    private static Operator CreateOperator(params (string Name, object Value)[] parameters)
    {
        var op = new Operator("CoordinateTransform", OperatorType.CoordinateTransform, 0, 0);
        foreach (var (name, value) in parameters)
        {
            op.AddParameter(new Parameter(Guid.NewGuid(), name, name, string.Empty, "string", value));
        }

        return op;
    }

    private static string CreateBundleJson(
        CalibrationKindV2 kind,
        TransformModelV2 model,
        double[][] matrix)
    {
        var bundle = new CalibrationBundleV2
        {
            SchemaVersion = 2,
            CalibrationKind = kind,
            TransformModel = model,
            SourceFrame = "image",
            TargetFrame = "robot",
            Unit = "mm",
            Transform2D = new CalibrationTransform2DV2
            {
                Model = model,
                Matrix = matrix
            },
            Quality = new CalibrationQualityV2
            {
                Accepted = true,
                MeanError = 0.01,
                MaxError = 0.02,
                InlierCount = 6,
                TotalSampleCount = 6
            },
            ProducerOperator = nameof(CoordinateTransformCoreTests)
        };

        return CalibrationBundleV2Json.Serialize(bundle);
    }
}
