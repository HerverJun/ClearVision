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

[TestClassification(TestDomain.Matching, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public sealed class QuadrilateralFindCoreTests
{
    [Fact]
    public void OperatorMetadata_ShouldDeclareVersion110GenerationDependenciesAnd28AuthoritativeImageVariants()
    {
        var operatorClrType = typeof(QuadrilateralFindOperator);

        var meta = operatorClrType.GetCustomAttribute<OperatorMetaAttribute>(inherit: false);
        meta.Should().NotBeNull();
        meta!.Version.Should().Be("1.1.0");

        var providerAttr = operatorClrType.GetCustomAttribute<OperatorImageContractProviderAttribute>(inherit: false);
        providerAttr.Should().NotBeNull();
        providerAttr!.ProviderType.Should().Be(typeof(QuadrilateralFindImageContractProvider));
        typeof(QuadrilateralFindImageContractProvider).IsPublic.Should().BeTrue();
        typeof(QuadrilateralFindImageContractProvider).IsSealed.Should().BeTrue();

        var dependencies = operatorClrType
            .GetCustomAttributes<OperatorGenerationDependencyAttribute>(inherit: false)
            .Select(attr => attr.DependencyType)
            .ToArray();

        dependencies.Should().Contain(typeof(QuadrilateralFindCore));
        dependencies.Should().Contain(typeof(QuadrilateralFindImageContractProvider));
        dependencies.Should().Contain(typeof(OperatorImageDepthHelper));

        var contracts = OperatorImageContractResolver.Resolve(operatorClrType, OperatorType.QuadrilateralFind);
        var imageContract = contracts.Should().ContainSingle(c => c.InputPort == "Image").Subject;
        imageContract.SupportedDepths.Should().Equal("CV_8U", "CV_16U", "CV_32F");
        imageContract.SupportedChannels.Should().Equal(1, 3, 4);
        imageContract.ImplicitConversionPolicy.Should().NotContainEquivalentOf("MinMax");
        imageContract.Variants.Should().HaveCount(28);
        imageContract.Variants.Should().NotContain(v => v.Admission == ImageContractAdmission.Unknown);
        imageContract.Variants.Should().NotContain(v => v.Verification == ImageContractVerification.Unknown);

        foreach (var depth in new[] { "CV_8U", "CV_16U", "CV_32F" })
        {
            foreach (var channels in new[] { 1, 3, 4 })
            {
                var variant = imageContract.Variants.Single(v => v.Depth == depth && v.Channels == channels);
                variant.Admission.Should().Be(ImageContractAdmission.Allowed);
                variant.Verification.Should().Be(
                    depth == "CV_8U" && channels == 1
                        ? ImageContractVerification.VerifiedSupport
                        : ImageContractVerification.VerifiedConversion);
                if (depth == "CV_32F")
                {
                    variant.InputValuePolicy.Should().Be(ImageContractInputValuePolicy.RejectNonFinite);
                    variant.FailureCode.Should().Be("IMAGE_NONFINITE_INPUT");
                }
            }

            var twoChannel = imageContract.Variants.Single(v => v.Depth == depth && v.Channels == 2);
            twoChannel.Admission.Should().Be(ImageContractAdmission.Rejected);
            twoChannel.Verification.Should().Be(ImageContractVerification.VerifiedRejection);
            twoChannel.FailureCode.Should().Be("IMAGE_CHANNELS_UNSUPPORTED");
        }

        foreach (var unsupportedDepth in new[] { "CV_8S", "CV_16S", "CV_32S", "CV_64F" })
        {
            var depthVariants = imageContract.Variants.Where(v => v.Depth == unsupportedDepth).ToArray();
            depthVariants.Should().HaveCount(4);
            depthVariants.Should().OnlyContain(v =>
                v.Admission == ImageContractAdmission.Rejected &&
                v.Verification == ImageContractVerification.VerifiedRejection &&
                v.FailureCode == "IMAGE_DEPTH_UNSUPPORTED");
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

        var resolved = QuadrilateralFindCore.TryResolveParameters(op, out _, out var error);
        var validation = sut.ValidateParameters(op);

        resolved.Should().BeFalse();
        error.Should().NotBeNullOrWhiteSpace();
        validation.IsValid.Should().BeFalse();
    }

    [Fact]
    public void TryResolveParameters_AtValidBoundaries_ShouldSucceed()
    {
        var op = CreateOperator(new Dictionary<string, object?>
        {
            ["MinArea"] = 0,
            ["MaxArea"] = 1,
            ["ApproxEpsilon"] = 0.0001,
            ["ConvexOnly"] = true
        });

        QuadrilateralFindCore.TryResolveParameters(op, out var p1, out var err1).Should().BeTrue(err1);
        p1.MinArea.Should().Be(0);
        p1.MaxArea.Should().Be(1);
        p1.ApproxEpsilon.Should().Be(0.0001);
        p1.ConvexOnly.Should().BeTrue();
        CreateSut().ValidateParameters(op).IsValid.Should().BeTrue();

        var opUpper = CreateOperator(new Dictionary<string, object?>
        {
            ["MinArea"] = 100_000_000,
            ["MaxArea"] = 100_000_000,
            ["ApproxEpsilon"] = 1000.0,
            ["ConvexOnly"] = "false"
        });

        QuadrilateralFindCore.TryResolveParameters(opUpper, out var p2, out var err2).Should().BeTrue(err2);
        p2.MinArea.Should().Be(100_000_000);
        p2.MaxArea.Should().Be(100_000_000);
        p2.ApproxEpsilon.Should().Be(1000.0);
        p2.ConvexOnly.Should().BeFalse();
        CreateSut().ValidateParameters(opUpper).IsValid.Should().BeTrue();
    }

    [Theory]
    [InlineData("ApproxEpsilon", "0.0")]
    [InlineData("ApproxEpsilon", "-0.02")]
    [InlineData("ApproxEpsilon", "0.00009")]
    [InlineData("ApproxEpsilon", "1000.01")]
    [InlineData("ApproxEpsilon", "NaN")]
    [InlineData("ApproxEpsilon", "Infinity")]
    [InlineData("ApproxEpsilon", "-Infinity")]
    [InlineData("ApproxEpsilon", "1e400")]
    [InlineData("ConvexOnly", "not-a-bool")]
    [InlineData("ConvexOnly", "1")]
    [InlineData("ConvexOnly", "0")]
    public void TryResolveParameters_WithInvalidEpsilonOrBoolLiterals_ShouldFailClosed(
        string paramName,
        string invalidLiteral)
    {
        var op = CreateOperator(new Dictionary<string, object?> { [paramName] = invalidLiteral });

        QuadrilateralFindCore.TryResolveParameters(op, out _, out var error).Should().BeFalse();
        error.Should().Contain(paramName);
        CreateSut().ValidateParameters(op).IsValid.Should().BeFalse();

        QuadrilateralFindCore.TryParseStrictDouble(double.NaN, out _).Should().BeFalse();
        QuadrilateralFindCore.TryParseStrictDouble(double.PositiveInfinity, out _).Should().BeFalse();
        QuadrilateralFindCore.TryParseStrictDouble(double.NegativeInfinity, out _).Should().BeFalse();
        QuadrilateralFindCore.TryParseStrictDouble(float.NaN, out _).Should().BeFalse();
        QuadrilateralFindCore.TryParseStrictDouble(float.PositiveInfinity, out _).Should().BeFalse();
        QuadrilateralFindCore.TryParseStrictInt(double.NaN, out _).Should().BeFalse();
        QuadrilateralFindCore.TryParseStrictInt(double.PositiveInfinity, out _).Should().BeFalse();
        QuadrilateralFindCore.TryParseStrictInt(float.NaN, out _).Should().BeFalse();
    }

    [Theory]
    [InlineData("de-DE")]
    [InlineData("tr-TR")]
    public void TryResolveParameters_UnderCommaDecimalCultures_ShouldEnforceInvariantCultureAndStrictTypes(
        string cultureName)
    {
        var previousCulture = CultureInfo.CurrentCulture;
        var previousUiCulture = CultureInfo.CurrentUICulture;
        try
        {
            var culture = CultureInfo.GetCultureInfo(cultureName);
            CultureInfo.CurrentCulture = culture;
            CultureInfo.CurrentUICulture = culture;

            using var jsonDoc = JsonDocument.Parse(
                """{"min": 150.0, "max": "80000.0", "eps": "0.025", "convex": true, "frac": 120.25, "numBool": 1}""");
            var root = jsonDoc.RootElement;

            var validOp = CreateOperator(new Dictionary<string, object?>
            {
                ["MinArea"] = root.GetProperty("min"),
                ["MaxArea"] = root.GetProperty("max"),
                ["ApproxEpsilon"] = root.GetProperty("eps"),
                ["ConvexOnly"] = root.GetProperty("convex")
            });

            QuadrilateralFindCore.TryResolveParameters(validOp, out var parsed, out var validErr).Should().BeTrue(validErr);
            parsed.MinArea.Should().Be(150);
            parsed.MaxArea.Should().Be(80000);
            parsed.ApproxEpsilon.Should().BeApproximately(0.025, 1e-12);
            parsed.ConvexOnly.Should().BeTrue();

            object?[] invalidInts = [120.5, 120.25f, "120.5", "120,0", "abc", "NaN", "Infinity", true, false, root.GetProperty("frac")];
            foreach (var badInt in invalidInts)
            {
                var badOp = CreateOperator(new Dictionary<string, object?> { ["MinArea"] = badInt });
                QuadrilateralFindCore.TryResolveParameters(badOp, out _, out _).Should().BeFalse($"MinArea={badInt} must fail");
            }

            object?[] invalidDoubles = ["0,02", "1,5", "NaN", "Infinity", "-Infinity", "invalid", true];
            foreach (var badDouble in invalidDoubles)
            {
                var badOp = CreateOperator(new Dictionary<string, object?> { ["ApproxEpsilon"] = badDouble });
                QuadrilateralFindCore.TryResolveParameters(badOp, out _, out _).Should().BeFalse($"ApproxEpsilon={badDouble} must fail");
            }

            object?[] invalidBools = [1, 0, 1.0, "yes", "no", "", root.GetProperty("numBool")];
            foreach (var badBool in invalidBools)
            {
                var badOp = CreateOperator(new Dictionary<string, object?> { ["ConvexOnly"] = badBool });
                QuadrilateralFindCore.TryResolveParameters(badOp, out _, out _).Should().BeFalse($"ConvexOnly={badBool} must fail");
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
            CultureInfo.CurrentUICulture = previousUiCulture;
        }
    }

    [Fact]
    public void TryComputeApproxEpsilon_ShouldHandleRelativeAndAbsoluteModesAndRejectDegeneratePerimeter()
    {
        QuadrilateralFindCore.TryComputeApproxEpsilon(400.0, 0.02, out var relEps).Should().BeTrue();
        relEps.Should().BeApproximately(8.0, 1e-12);

        QuadrilateralFindCore.TryComputeApproxEpsilon(400.0, 1.0, out var oneEps).Should().BeTrue();
        oneEps.Should().BeApproximately(400.0, 1e-12);

        QuadrilateralFindCore.TryComputeApproxEpsilon(400.0, 3.5, out var absEps).Should().BeTrue();
        absEps.Should().BeApproximately(3.5, 1e-12);

        QuadrilateralFindCore.TryComputeApproxEpsilon(0.0, 0.02, out _).Should().BeFalse();
        QuadrilateralFindCore.TryComputeApproxEpsilon(-10.0, 2.0, out _).Should().BeFalse();
        QuadrilateralFindCore.TryComputeApproxEpsilon(double.NaN, 0.02, out _).Should().BeFalse();
        QuadrilateralFindCore.TryComputeApproxEpsilon(200.0, 0.0, out _).Should().BeFalse();
    }

    [Fact]
    public void TryValidateAndOrderQuadrilateral_ShouldAcceptValidConcaveChevronWhenConvexOnlyIsFalseAndRejectWhenTrue()
    {
        // Non-star-shaped boomerang/chevron where arithmetic vertex average (100, 107.5) lies OUTSIDE the polygon
        // below the reflex notch (100, 70); centroid-polar sorting would scramble this into a self-intersecting bowtie!
        QuadrilateralVertex2D[] chevronCcw =
        [
            new(100.0, 20.0),   // Top tip
            new(10.0, 170.0),   // Bottom-left wing
            new(100.0, 70.0),   // Inner concave reflex notch
            new(190.0, 170.0)   // Bottom-right wing
        ];

        QuadrilateralFindCore.TryValidateAndOrderQuadrilateral(
                chevronCcw,
                convexOnly: true,
                out _,
                out _,
                out _)
            .Should().BeFalse("concave chevron must be rejected when ConvexOnly=true");

        QuadrilateralFindCore.TryValidateAndOrderQuadrilateral(
                chevronCcw,
                convexOnly: false,
                out var ordered,
                out var area,
                out var centroid)
            .Should().BeTrue("valid simple concave chevron must be accepted when ConvexOnly=false");

        area.Should().BeApproximately(4500.0, 1e-9);
        // Clockwise knot-free traversal starting at top tip (100, 20): Top -> RightWing -> InnerNotch -> LeftWing
        ordered.Should().Equal(
            new QuadrilateralVertex2D(100.0, 20.0),
            new QuadrilateralVertex2D(190.0, 170.0),
            new QuadrilateralVertex2D(100.0, 70.0),
            new QuadrilateralVertex2D(10.0, 170.0));

        // Area centroid of the chevron lies at X = 100, Y = 86.6667 (distinct from vertex average Y = 107.5)
        centroid.X.Should().BeApproximately(100.0, 1e-9);
        centroid.Y.Should().BeApproximately(260.0 / 3.0, 1e-9);
    }

    [Fact]
    public void TryValidateAndOrderQuadrilateral_ShouldAlwaysRejectBowtieCollinearFoldedAndTJunctionDegeneracies()
    {
        // 1) Symmetric figure-8 / bowtie (zero net signed area)
        QuadrilateralVertex2D[] symmetricBowtie =
        [
            new(0.0, 0.0),
            new(100.0, 80.0),
            new(100.0, 0.0),
            new(0.0, 80.0)
        ];

        // 2) Asymmetric figure-8 / bowtie (non-zero net signed area = 2750, opposite edges cross!)
        QuadrilateralVertex2D[] asymmetricBowtie =
        [
            new(0.0, 0.0),
            new(100.0, 100.0),
            new(100.0, 0.0),
            new(0.0, 45.0)
        ];

        // 3) 180° three collinear vertices (triangle with a redundant midpoint on top edge)
        QuadrilateralVertex2D[] collinearTriangle =
        [
            new(0.0, 0.0),
            new(50.0, 0.0),
            new(100.0, 0.0),
            new(50.0, 70.0)
        ];

        // 4) 0° folded-back spike
        QuadrilateralVertex2D[] foldedSpike =
        [
            new(0.0, 0.0),
            new(100.0, 0.0),
            new(40.0, 0.0),
            new(0.0, 80.0)
        ];

        // 5) Pinched dart whose reflex vertex touches the opposite edge (T-junction / self-contact)
        QuadrilateralVertex2D[] pinchedDart =
        [
            new(0.0, 0.0),
            new(100.0, 0.0),
            new(0.002, 50.0),
            new(0.0, 100.0)
        ];

        // 6) Subpixel collapsed short edge (< 1.0 px)
        QuadrilateralVertex2D[] shortEdge =
        [
            new(20.0, 20.0),
            new(20.4, 20.0),
            new(80.0, 90.0),
            new(20.0, 90.0)
        ];

        foreach (var convexOnly in new[] { false, true })
        {
            foreach (var bad in new[]
                     {
                         symmetricBowtie,
                         asymmetricBowtie,
                         collinearTriangle,
                         foldedSpike,
                         pinchedDart,
                         shortEdge
                     })
            {
                QuadrilateralFindCore.TryValidateAndOrderQuadrilateral(
                        bad,
                        convexOnly,
                        out _,
                        out _,
                        out _)
                    .Should().BeFalse($"degenerate polygon must be rejected under ConvexOnly={convexOnly}");
            }
        }
    }

    [Fact]
    public void OrderVertices_With45DegreeDiamondAndHorizontalTopJitter_ShouldStayKnotFreeAndDeterministic()
    {
        // 1) 45° rotated diamond: middle two vertices share exact Y = 100.0.
        // Naive top-2/bottom-2 Y-splitting would knot this into a bowtie; perimeter-preserving clockwise ordering must stay Top -> Right -> Bottom -> Left.
        QuadrilateralVertex2D[] diamond =
        [
            new(100.0, 20.0),   // Top
            new(180.0, 100.0),  // Right
            new(100.0, 180.0),  // Bottom
            new(20.0, 100.0)    // Left
        ];

        for (var shift = 0; shift < 4; shift++)
        {
            var shifted = Enumerable.Range(0, 4).Select(i => diamond[(i + shift) % 4]).ToArray();
            var reversed = shifted.Reverse().ToArray();

            foreach (var perm in new[] { shifted, reversed })
            {
                QuadrilateralFindCore.TryValidateAndOrderQuadrilateral(
                        perm,
                        convexOnly: true,
                        out var orderedDiamond,
                        out var diamondArea,
                        out _)
                    .Should().BeTrue();

                diamondArea.Should().BeApproximately(12800.0, 1e-9);
                orderedDiamond.Should().Equal(diamond);
            }
        }

        // 2) Horizontal-top trapezoid / rectangle under subpixel CornerSubPix / Canny jitter up to ±0.25 px:
        // Start vertex must stably stay at Top-Left (X=45) without jumping 90° to Top-Right (X=165).
        double[] jitters = [-0.20, -0.05, -4e-3, -1e-5, 0.0, 1e-5, 4e-3, 0.05, 0.20];
        foreach (var jitter in jitters)
        {
            QuadrilateralVertex2D[] trapezoid =
            [
                new(45.0, 40.0 + jitter),   // TL
                new(165.0, 40.0 - jitter),  // TR
                new(190.0, 140.0),          // BR
                new(20.0, 140.0)            // BL
            ];

            for (var shift = 0; shift < 4; shift++)
            {
                var shifted = Enumerable.Range(0, 4).Select(i => trapezoid[(i + shift) % 4]).ToArray();
                var reversed = shifted.Reverse().ToArray();

                foreach (var candidate in new[] { shifted, reversed })
                {
                    QuadrilateralFindCore.TryValidateAndOrderQuadrilateral(
                            candidate,
                            convexOnly: true,
                            out var ordered,
                            out _,
                            out _)
                        .Should().BeTrue();

                    ordered[0].X.Should().BeApproximately(45.0, 1e-9);
                    ordered[1].X.Should().BeApproximately(165.0, 1e-9);
                    ordered[2].X.Should().BeApproximately(190.0, 1e-9);
                    ordered[3].X.Should().BeApproximately(20.0, 1e-9);
                }
            }
        }
    }

    [Fact]
    public void SubPixSafetyAndTopologyFallback_ShouldAdaptNearBordersAndFallbackWhenRefinementBreaksTopology()
    {
        QuadrilateralVertex2D[] nearBorderQuad =
        [
            new(1.0, 50.0),     // 1 px from left border -> must skip CornerSubPix (safeHalfWin = 0, false)
            new(100.0, 3.0),    // 3 px from top border -> must shrink safeHalfWin to 2
            new(100.0, 80.0),   // well inside -> full safeHalfWin = 5
            new(20.0, 80.0)     // well inside -> full safeHalfWin = 5
        ];

        QuadrilateralFindCore.TryComputeSafeCornerSubPixHalfWin(nearBorderQuad, 0, 150, 120, out var win0)
            .Should().BeFalse();
        win0.Should().Be(0);

        QuadrilateralFindCore.TryComputeSafeCornerSubPixHalfWin(nearBorderQuad, 1, 150, 120, out var win1)
            .Should().BeTrue();
        win1.Should().Be(2);

        QuadrilateralFindCore.TryComputeSafeCornerSubPixHalfWin(nearBorderQuad, 2, 150, 120, out var win2)
            .Should().BeTrue();
        win2.Should().Be(5);

        // Tiny 4x4 image cannot host even a 1-px halfWin + 1-px gradient border (requires >= 5x5)
        QuadrilateralFindCore.TryComputeSafeCornerSubPixHalfWin(nearBorderQuad, 2, 4, 4, out _)
            .Should().BeFalse();

        // Fallback test 1: CornerSubPix pulls one vertex slightly across convexity under ConvexOnly=true (within drift limit 5.5 px!)
        QuadrilateralVertex2D[] slenderConvexApprox =
        [
            new(20.0, 20.0),
            new(120.0, 20.0),
            new(73.0, 70.0),
            new(20.0, 120.0)
        ];

        QuadrilateralVertex2D[] pulledConcaveRefined =
        [
            new(20.0, 20.0),
            new(120.0, 20.0),
            new(69.5, 68.0), // drifted ~4.0 px (< 5.5 px) inward across diagonal x+y=140 -> became concave!
            new(20.0, 120.0)
        ];

        QuadrilateralFindCore.TryResolveRefinedOrFallbackQuadrilateral(
                slenderConvexApprox,
                pulledConcaveRefined,
                convexOnly: true,
                imageWidth: 200,
                imageHeight: 200,
                maxAllowedHalfWinDrift: 5,
                out var fallbackConvex)
            .Should().BeTrue();
        fallbackConvex.UsedSubpixelRefinement.Should().BeFalse("breaking convexity must fall back to pre-refinement approx corners");
        fallbackConvex.Vertices.Should().Equal(slenderConvexApprox);

        // Fallback test 2: CornerSubPix drifts excessively (> 5.5 px) -> fall back cleanly
        QuadrilateralVertex2D[] overDrifted =
        [
            new(28.0, 20.0), // drifted 8 px > 5.5 px
            new(120.0, 20.0),
            new(73.0, 70.0),
            new(20.0, 120.0)
        ];
        QuadrilateralFindCore.TryResolveRefinedOrFallbackQuadrilateral(
                slenderConvexApprox,
                overDrifted,
                convexOnly: false,
                imageWidth: 200,
                imageHeight: 200,
                maxAllowedHalfWinDrift: 5,
                out var fallbackDrift)
            .Should().BeTrue();
        fallbackDrift.UsedSubpixelRefinement.Should().BeFalse();
        fallbackDrift.Vertices.Should().Equal(slenderConvexApprox);

        // Valid subpixel refinement within drift and preserving topology -> accepted!
        QuadrilateralVertex2D[] cleanRefined =
        [
            new(20.25, 19.85),
            new(119.9, 20.1),
            new(73.2, 70.15),
            new(19.95, 120.2)
        ];
        QuadrilateralFindCore.TryResolveRefinedOrFallbackQuadrilateral(
                slenderConvexApprox,
                cleanRefined,
                convexOnly: true,
                imageWidth: 200,
                imageHeight: 200,
                maxAllowedHalfWinDrift: 5,
                out var acceptedRefined)
            .Should().BeTrue();
        acceptedRefined.UsedSubpixelRefinement.Should().BeTrue();
        acceptedRefined.Vertices.Should().Equal(cleanRefined);
    }

    [Fact]
    public void TryClipSegmentToBounds_ShouldProtectAgainstOpenCvFixedPointOverflow()
    {
        QuadrilateralFindCore.TryClipSegmentToBounds(
                100.0,
                200.0,
                25000.0,
                200.0,
                0,
                0,
                30000,
                20000,
                out var clipped)
            .Should().BeTrue();
        clipped.X0.Should().Be(100);
        clipped.Y0.Should().Be(200);
        clipped.X1.Should().Be(QuadrilateralFindCore.SafeDrawCoordinateLimit);
        clipped.Y1.Should().Be(200);

        // Segment completely outside ±16384 safe range
        QuadrilateralFindCore.TryClipSegmentToBounds(
                18000.0,
                500.0,
                24000.0,
                900.0,
                0,
                0,
                30000,
                20000,
                out _)
            .Should().BeFalse();
    }

    [Theory]
    [InlineData("CV_8U", 1, false, true, "")]
    [InlineData("CV_8U", 3, false, true, "")]
    [InlineData("CV_8U", 4, false, true, "")]
    [InlineData("CV_16U", 1, false, true, "")]
    [InlineData("CV_16U", 3, false, true, "")]
    [InlineData("CV_16U", 4, false, true, "")]
    [InlineData("CV_32F", 1, false, true, "")]
    [InlineData("CV_32F", 3, false, true, "")]
    [InlineData("CV_32F", 4, false, true, "")]
    [InlineData("CV_32F", 1, true, false, "IMAGE_NONFINITE_INPUT")]
    [InlineData("CV_32F", 4, true, false, "IMAGE_NONFINITE_INPUT")]
    [InlineData("CV_8U", 2, false, false, "IMAGE_CHANNELS_UNSUPPORTED")]
    [InlineData("CV_8S", 1, false, false, "IMAGE_DEPTH_UNSUPPORTED")]
    [InlineData("CV_16S", 3, false, false, "IMAGE_DEPTH_UNSUPPORTED")]
    [InlineData("CV_32S", 1, false, false, "IMAGE_DEPTH_UNSUPPORTED")]
    [InlineData("CV_64F", 1, false, false, "IMAGE_DEPTH_UNSUPPORTED")]
    public void TryValidateImageLayout_ShouldEnforceAuthoritativeDepthChannelAndNonFiniteCodes(
        string depthName,
        int channels,
        bool hasNonFiniteFloat,
        bool expectedValid,
        string expectedErrorCode)
    {
        var valid = QuadrilateralFindCore.TryValidateImageLayout(depthName, channels, hasNonFiniteFloat, out var error);

        valid.Should().Be(expectedValid);
        if (!expectedValid)
        {
            error.Should().Contain(expectedErrorCode);
        }
    }

    private static QuadrilateralFindOperator CreateSut() =>
        new(Substitute.For<ILogger<QuadrilateralFindOperator>>());

    private static Operator CreateOperator(Dictionary<string, object?>? parameters = null)
    {
        var op = new Operator("QuadrilateralFind", OperatorType.QuadrilateralFind, 0, 0);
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
