using System.Collections;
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
using OpenCvSharp;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Measurement, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public sealed class GeometricToleranceCoreTests
{
    [Fact]
    public void OperatorMetadata_ShouldDeclareVersion110_GenerationDependencies_SingleCnfRules_And28ExactImageVariants()
    {
        var operatorClrType = typeof(GeometricToleranceOperator);

        var meta = operatorClrType.GetCustomAttribute<OperatorMetaAttribute>(inherit: false);
        meta.Should().NotBeNull();
        meta!.DisplayName.Should().Be("二维几何公差判定");
        meta.CategoryId.Should().Be(OperatorCategoryId.Measurement);
        meta.Version.Should().Be("1.1.0");

        var providerAttr = operatorClrType.GetCustomAttribute<OperatorImageContractProviderAttribute>(inherit: false);
        providerAttr.Should().NotBeNull();
        providerAttr!.ProviderType.Should().Be(typeof(GeometricToleranceImageContractProvider));

        var depTypes = operatorClrType
            .GetCustomAttributes<OperatorGenerationDependencyAttribute>(inherit: false)
            .Select(attr => attr.DependencyType)
            .ToArray();
        depTypes.Should().Contain(new[]
        {
            typeof(GeometricToleranceCore),
            typeof(GeometricToleranceImageContractProvider),
            typeof(OperatorImageDepthHelper),
            typeof(ImageInputRuntimeContractEvaluator)
        });

        var inputPorts = operatorClrType.GetCustomAttributes<InputPortAttribute>(inherit: false).ToArray();
        inputPorts.Select(p => (p.Name, p.DataType, p.IsRequired)).Should().Equal(
            ("Image", PortDataType.Image, false),
            ("FeaturePrimary", PortDataType.Any, true),
            ("DatumA", PortDataType.Any, true),
            ("DatumB", PortDataType.Any, false),
            ("DatumC", PortDataType.Any, false));

        var outputPorts = operatorClrType.GetCustomAttributes<OutputPortAttribute>(inherit: false).ToArray();
        outputPorts.Select(p => (p.Name, p.DataType)).Should().Equal(
            ("Image", PortDataType.Image),
            ("Tolerance", PortDataType.Float),
            ("ZoneDeviation", PortDataType.Float),
            ("AngularDeviationDeg", PortDataType.Float),
            ("LinearBand", PortDataType.Float),
            ("MeasurementModel", PortDataType.String),
            ("Accepted", PortDataType.Boolean));

        var rules = operatorClrType.GetCustomAttributes<OperatorParameterRuleAttribute>(inherit: false).ToArray();
        rules.GroupBy(r => r.Parameter, StringComparer.OrdinalIgnoreCase)
            .Should().OnlyContain(g => g.Count() == 1, "each parameter must declare at most one CNF rule");

        var metadata = new OperatorFactory().GetMetadata(OperatorType.GeometricTolerance)!;
        foreach (var nonPositionMode in new[] { "Parallelism", "Perpendicularity", "Concentricity" })
        {
            var states = OperatorParameterConstraintEvaluator.ResolveStates(
                    metadata,
                    new Dictionary<string, object?> { ["ToleranceType"] = nonPositionMode })
                .ToDictionary(s => s.Constraint.Parameter, StringComparer.OrdinalIgnoreCase);

            foreach (var isolatedParam in new[] { "EvaluationMode", "NominalX", "NominalY" })
            {
                states[isolatedParam].EffectiveDisabled.Should().BeTrue($"{isolatedParam} in {nonPositionMode}");
                states[isolatedParam].EffectiveVisible.Should().BeFalse($"{isolatedParam} in {nonPositionMode}");
                states[isolatedParam].EffectiveIgnored.Should().BeTrue($"{isolatedParam} in {nonPositionMode}");
            }
        }

        var positionStates = OperatorParameterConstraintEvaluator.ResolveStates(
                metadata,
                new Dictionary<string, object?> { ["ToleranceType"] = "Position" })
            .ToDictionary(s => s.Constraint.Parameter, StringComparer.OrdinalIgnoreCase);
        foreach (var activeParam in new[] { "ToleranceType", "ZoneSize", "EvaluationMode", "NominalX", "NominalY" })
        {
            positionStates[activeParam].EffectiveDisabled.Should().BeFalse();
            positionStates[activeParam].EffectiveVisible.Should().BeTrue();
            positionStates[activeParam].EffectiveIgnored.Should().BeFalse();
        }

        var contract = metadata.ImageInputContracts.Should().ContainSingle(c => c.InputPort == "Image").Subject;
        contract.Variants.Should().HaveCount(28);
        contract.Variants.Should().NotContain(v =>
            v.Admission == ImageContractAdmission.Unknown ||
            v.Verification == ImageContractVerification.Unknown);
        contract.SupportedDepths.Should().Equal("CV_8U", "CV_16U", "CV_32F");
        contract.SupportedChannels.Should().Equal(1, 3, 4);
        contract.ImplicitConversionPolicy.Should().NotContainEquivalentOf("MinMax");
        contract.Variants.Count(v => v.Admission == ImageContractAdmission.Allowed).Should().Be(9);
        contract.Variants.Count(v => v.Admission == ImageContractAdmission.Rejected).Should().Be(19);
        contract.Variants.Where(v => v.Admission == ImageContractAdmission.Allowed && v.Depth == "CV_32F")
            .Should().OnlyContain(v =>
                v.InputValuePolicy == ImageContractInputValuePolicy.RejectNonFinite &&
                v.FailureCode == GeometricToleranceCore.FailureCodeNonFiniteInput);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(-1e-9)]
    [InlineData(-2.5)]
    public void ValidateParameters_AndTryEvaluate_WithNonPositiveOrNonFiniteZoneSize_ShouldFailClosed(double invalidZoneSize)
    {
        var op = CreateOperator(new Dictionary<string, object?>
        {
            ["ToleranceType"] = "Parallelism",
            ["ZoneSize"] = invalidZoneSize
        });

        GeometricToleranceCore.ValidateParameters(op).IsValid.Should().BeFalse();
        GeometricToleranceCore.TryEvaluate(
            op,
            new Dictionary<string, object>
            {
                ["FeaturePrimary"] = new LineData(0, 10, 100, 10),
                ["DatumA"] = new LineData(0, 0, 100, 0)
            },
            out _,
            out var error).Should().BeFalse();
        error.Should().Contain("ZoneSize");

        foreach (var nonFiniteString in new[] { "NaN", "Infinity", "-Infinity" })
        {
            var nonFiniteOp = CreateOperator(new Dictionary<string, object?>
            {
                ["ToleranceType"] = "Parallelism",
                ["ZoneSize"] = nonFiniteString
            });
            GeometricToleranceCore.ValidateParameters(nonFiniteOp).IsValid.Should().BeFalse();
            GeometricToleranceCore.TryEvaluate(
                nonFiniteOp,
                new Dictionary<string, object>
                {
                    ["FeaturePrimary"] = new LineData(0, 10, 100, 10),
                    ["DatumA"] = new LineData(0, 0, 100, 0)
                },
                out _,
                out var nfError).Should().BeFalse();
            nfError.Should().Contain("ZoneSize");
        }

        GeometricToleranceCore.TryConvertStrictDouble(double.NaN, out _).Should().BeFalse();
        GeometricToleranceCore.TryConvertStrictDouble(double.PositiveInfinity, out _).Should().BeFalse();
        GeometricToleranceCore.TryConvertStrictDouble(double.NegativeInfinity, out _).Should().BeFalse();
        GeometricToleranceCore.TryConvertStrictDouble(float.NaN, out _).Should().BeFalse();
        GeometricToleranceCore.TryConvertStrictDouble(true, out _).Should().BeFalse();
    }

    [Theory]
    [InlineData("de-DE")]
    [InlineData("tr-TR")]
    public void StrictInvariantCultureParsing_ShouldRejectCommaDecimal_ThousandsSeparator_AndBooleans(string cultureName)
    {
        RunWithCulture(cultureName, () =>
        {
            var validOp = CreateOperator(new Dictionary<string, object?>
            {
                ["ToleranceType"] = "POSITION",
                ["ZoneSize"] = "1.25",
                ["EvaluationMode"] = "RECTANGULARZONE",
                ["NominalX"] = "-12.5",
                ["NominalY"] = "8.75"
            });

            GeometricToleranceCore.ValidateParameters(validOp).IsValid.Should().BeTrue();
            GeometricToleranceCore.TryParseParameters(validOp, out var parsed, out var err).Should().BeTrue(err);
            parsed.CanonicalToleranceType.Should().Be("Position");
            parsed.CanonicalEvaluationMode.Should().Be("RectangularZone");
            parsed.ZoneSize.Should().BeApproximately(1.25, 1e-12);
            parsed.NominalX.Should().BeApproximately(-12.5, 1e-12);
            parsed.NominalY.Should().BeApproximately(8.75, 1e-12);

            foreach (var badNumeric in new object[] { "1,25", "1,000.5", true, false, "NaN", "Infinity", -0.0 })
            {
                var badZoneOp = CreateOperator(new Dictionary<string, object?>
                {
                    ["ToleranceType"] = "Parallelism",
                    ["ZoneSize"] = badNumeric
                });
                GeometricToleranceCore.ValidateParameters(badZoneOp).IsValid.Should().BeFalse();

                if (badNumeric is not double)
                {
                    var badNominalOp = CreateOperator(new Dictionary<string, object?>
                    {
                        ["ToleranceType"] = "Position",
                        ["ZoneSize"] = 2.0,
                        ["NominalX"] = badNumeric
                    });
                    GeometricToleranceCore.ValidateParameters(badNominalOp).IsValid.Should().BeFalse();
                }
            }
        });
    }

    [Theory]
    [InlineData("Parallelism")]
    [InlineData("Perpendicularity")]
    [InlineData("Concentricity")]
    public void InactivePositionParameters_ShouldBePhysicallyIsolatedInNonPositionModes(string activeMode)
    {
        var op = CreateOperator(new Dictionary<string, object?>
        {
            ["ToleranceType"] = activeMode,
            ["ZoneSize"] = 1.0,
            ["EvaluationMode"] = "BrokenNonExistentZone",
            ["NominalX"] = "invalid-nominal-x",
            ["NominalY"] = "NaN"
        });

        GeometricToleranceCore.ValidateParameters(op).IsValid.Should().BeTrue();

        var inputs = activeMode == "Concentricity"
            ? new Dictionary<string, object>
            {
                ["FeaturePrimary"] = new CircleData(50.2f, 60.0f, 15.0f),
                ["DatumA"] = new CircleData(50.0f, 60.0f, 30.0f)
            }
            : new Dictionary<string, object>
            {
                ["FeaturePrimary"] = activeMode == "Parallelism"
                    ? new LineData(0, 10, 100, 10.2f)
                    : new LineData(40, 0, 40.2f, 100),
                ["DatumA"] = new LineData(0, 0, 100, 0)
            };

        GeometricToleranceCore.TryEvaluate(op, inputs, out var result, out var error).Should().BeTrue(error);
        result.Accepted.Should().BeTrue();
        result.Parameters.CanonicalEvaluationMode.Should().Be("CircularZone");
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(1e8)]
    [InlineData(-1e8)]
    public void Parallelism_AndPerpendicularity_AtLargeCoordinates_ShouldPreserveSubpixelPrecisionAndUncertainty(double globalOffset)
    {
        var parallelismOp = CreateOperator(new Dictionary<string, object?>
        {
            ["ToleranceType"] = "Parallelism",
            ["ZoneSize"] = 0.10
        });

        var parallelismInputs = new Dictionary<string, object>
        {
            ["FeaturePrimary"] = new Dictionary<string, object>
            {
                ["StartX"] = globalOffset + 10.25,
                ["StartY"] = globalOffset + 30.10,
                ["EndX"] = globalOffset + 180.25,
                ["EndY"] = globalOffset + 30.18,
                ["UncertaintyPx"] = 0.05
            },
            ["DatumA"] = new Dictionary<string, object>
            {
                ["StartX"] = globalOffset + 20.0,
                ["StartY"] = globalOffset - 5000.0,
                ["EndX"] = globalOffset + 170.0,
                ["EndY"] = globalOffset - 5000.0,
                ["UncertaintyPx"] = 0.05
            }
        };

        GeometricToleranceCore.TryEvaluate(parallelismOp, parallelismInputs, out var parResult, out var parError)
            .Should().BeTrue(parError);
        parResult.ZoneDeviation.Should().BeApproximately(0.08, 1e-7);
        parResult.LinearBand.Should().BeApproximately(0.08, 1e-7);
        parResult.ToleranceMargin.Should().BeApproximately(0.02, 1e-7);
        parResult.Accepted.Should().BeTrue();
        parResult.UncertaintyPx.Should().BeApproximately(0.1068747969134, 1e-9);

        var perpOp = CreateOperator(new Dictionary<string, object?>
        {
            ["ToleranceType"] = "Perpendicularity",
            ["ZoneSize"] = 0.25
        });

        var perpInputs = new Dictionary<string, object>
        {
            ["FeaturePrimary"] = new Dictionary<string, object>
            {
                ["X1"] = globalOffset + 50.0,
                ["Y1"] = globalOffset + 10.0,
                ["X2"] = globalOffset + 50.15,
                ["Y2"] = globalOffset + 110.0,
                ["UncertaintyPx"] = 0.05
            },
            ["DatumA"] = new Dictionary<string, object>
            {
                ["X1"] = globalOffset + 0.0,
                ["Y1"] = globalOffset + 0.0,
                ["X2"] = globalOffset + 200.0,
                ["Y2"] = globalOffset + 0.0,
                ["UncertaintyPx"] = 0.05
            }
        };

        GeometricToleranceCore.TryEvaluate(perpOp, perpInputs, out var perpResult, out var perpError)
            .Should().BeTrue(perpError);
        perpResult.ZoneDeviation.Should().BeApproximately(0.15, 1e-7);
        perpResult.ToleranceMargin.Should().BeApproximately(0.10, 1e-7);
        perpResult.Accepted.Should().BeTrue();
        perpResult.AngularDeviationDeg.Should().BeApproximately(Math.Atan2(0.15, 100.0) * (180.0 / Math.PI), 1e-7);
        perpResult.UncertaintyPx.Should().BeGreaterThan(0.05).And.BeLessThan(0.15);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(1e8)]
    [InlineData(-1e8)]
    public void Position_WithSkewedDatumsAtLargeCoordinates_ShouldConstructStableGramSchmidtDrf(double globalOffset)
    {
        // DatumA rotated by 30 deg, DatumB at 75 deg (45 deg skew relative to DatumA -> Gram-Schmidt orthogonal AxisY at 120 deg)
        var thetaA = Math.PI / 6.0;
        var cosA = Math.Cos(thetaA);
        var sinA = Math.Sin(thetaA);
        var axisYX = -sinA;
        var axisYY = cosA;

        var originX = globalOffset + 120.0;
        var originY = globalOffset - 85.0;

        // True coordinates in DRF: (10.0 + 0.003, 5.0 - 0.004) -> radial offset = 0.005 px
        var localX = 10.003;
        var localY = 4.996;
        var featureX = originX + (localX * cosA) + (localY * axisYX);
        var featureY = originY + (localX * sinA) + (localY * axisYY);

        var thetaB = 5.0 * Math.PI / 12.0; // 75 deg
        var cosB = Math.Cos(thetaB);
        var sinB = Math.Sin(thetaB);

        var op = CreateOperator(new Dictionary<string, object?>
        {
            ["ToleranceType"] = "Position",
            ["ZoneSize"] = 0.02,
            ["EvaluationMode"] = "CircularZone",
            ["NominalX"] = 10.0,
            ["NominalY"] = 5.0
        });

        var inputs = new Dictionary<string, object>
        {
            ["FeaturePrimary"] = new Dictionary<string, object>
            {
                ["CenterX"] = featureX,
                ["CenterY"] = featureY,
                ["Radius"] = 12.5,
                ["UncertaintyPx"] = 0.05
            },
            ["DatumA"] = new Dictionary<string, object>
            {
                ["StartX"] = originX - (50.0 * cosA),
                ["StartY"] = originY - (50.0 * sinA),
                ["EndX"] = originX + (150.0 * cosA),
                ["EndY"] = originY + (150.0 * sinA),
                ["UncertaintyPx"] = 0.05
            },
            ["DatumB"] = new Dictionary<string, object>
            {
                ["StartX"] = originX + (20.0 * cosB),
                ["StartY"] = originY + (20.0 * sinB),
                ["EndX"] = originX + (180.0 * cosB),
                ["EndY"] = originY + (180.0 * sinB),
                ["UncertaintyPx"] = 0.05
            }
        };

        GeometricToleranceCore.TryEvaluate(op, inputs, out var result, out var error).Should().BeTrue(error);
        result.ZoneDeviation.Should().BeApproximately(0.005, 1e-6);
        result.ToleranceMargin.Should().BeApproximately(0.005, 1e-6);
        result.Accepted.Should().BeTrue();
        result.UncertaintyPx.Should().BeGreaterThan(0.0).And.BeLessThan(0.25);
    }

    [Theory]
    [InlineData(0.0, "parallel")]
    [InlineData(1e-6, "collinear")]
    [InlineData(5e-4, "collinear")]
    [InlineData(-1e-3, "collinear")]
    public void Position_WithParallelOrNearCollinearDatums_ShouldFailClosed(double slopeB, string expectedReasonHint)
    {
        var op = CreateOperator(new Dictionary<string, object?>
        {
            ["ToleranceType"] = "Position",
            ["ZoneSize"] = 2.0
        });

        var inputs = new Dictionary<string, object>
        {
            ["FeaturePrimary"] = new Position(50.0, 20.0),
            ["DatumA"] = new Dictionary<string, object>
            {
                ["StartX"] = 0.0,
                ["StartY"] = 0.0,
                ["EndX"] = 1000.0,
                ["EndY"] = 0.0
            },
            ["DatumB"] = new Dictionary<string, object>
            {
                ["StartX"] = 0.0,
                ["StartY"] = 10.0,
                ["EndX"] = 1000.0,
                ["EndY"] = 10.0 + (1000.0 * slopeB)
            }
        };

        GeometricToleranceCore.TryEvaluate(op, inputs, out _, out var error).Should().BeFalse(expectedReasonHint);
        error.Should().ContainAny("parallel", "collinear");
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(-5.0)]
    [InlineData(double.NaN)]
    public void Concentricity_AndPositionCircle_WithNonPositiveOrNonFiniteRadius_ShouldFailClosed(double badRadius)
    {
        var concOp = CreateOperator(new Dictionary<string, object?>
        {
            ["ToleranceType"] = "Concentricity",
            ["ZoneSize"] = 2.0
        });

        GeometricToleranceCore.TryEvaluate(
            concOp,
            new Dictionary<string, object>
            {
                ["FeaturePrimary"] = new Dictionary<string, object> { ["CenterX"] = 50.0, ["CenterY"] = 50.0, ["Radius"] = badRadius },
                ["DatumA"] = new CircleData(50, 50, 20)
            },
            out _,
            out var concErr1).Should().BeFalse();
        concErr1.Should().ContainEquivalentOf("radius");

        GeometricToleranceCore.TryEvaluate(
            concOp,
            new Dictionary<string, object>
            {
                ["FeaturePrimary"] = new CircleData(50, 50, 20),
                ["DatumA"] = new CircleData(50, 50, (float)badRadius)
            },
            out _,
            out var concErr2).Should().BeFalse();
        concErr2.Should().ContainEquivalentOf("radius");

        var posOp = CreateOperator(new Dictionary<string, object?>
        {
            ["ToleranceType"] = "Position",
            ["ZoneSize"] = 2.0
        });

        GeometricToleranceCore.TryEvaluate(
            posOp,
            new Dictionary<string, object>
            {
                ["FeaturePrimary"] = new CircleData(10, 5, (float)badRadius),
                ["DatumA"] = new LineData(0, 0, 20, 0),
                ["DatumB"] = new LineData(0, 0, 0, 20)
            },
            out _,
            out var posErr).Should().BeFalse();
        posErr.Should().ContainEquivalentOf("radius");
    }

    [Fact]
    public void Concentricity_AtLargeCoordinates_AndExactZeroOffset_ShouldPreserveSubpixelAccuracyAndPositiveUncertainty()
    {
        var op = CreateOperator(new Dictionary<string, object?>
        {
            ["ToleranceType"] = "Concentricity",
            ["ZoneSize"] = 0.02
        });

        using var doc = JsonDocument.Parse("""{"CenterX":100000050.003,"CenterY":-100000080.004,"Radius":25.0,"UncertaintyPx":0.05}""");
        var datumTable = new Hashtable
        {
            ["centerx"] = 100000050.0,
            ["centery"] = -100000080.0,
            ["radius"] = 40.0,
            ["uncertaintypx"] = 0.05
        };

        GeometricToleranceCore.TryEvaluate(
            op,
            new Dictionary<string, object>
            {
                ["FeaturePrimary"] = doc.RootElement.Clone(),
                ["DatumA"] = datumTable
            },
            out var shifted,
            out var err).Should().BeTrue(err);

        shifted.ZoneDeviation.Should().BeApproximately(0.005, 1e-7);
        shifted.ToleranceMargin.Should().BeApproximately(0.005, 1e-7);
        shifted.Accepted.Should().BeTrue();
        shifted.UncertaintyPx.Should().BeApproximately(Math.Sqrt(2.0) * 0.05, 1e-4);

        // Exact zero deviation cusp should still report positive propagated measurement uncertainty
        GeometricToleranceCore.TryEvaluate(
            op,
            new Dictionary<string, object>
            {
                ["FeaturePrimary"] = new CircleData(100.0f, 80.0f, 15.0f),
                ["DatumA"] = new CircleData(100.0f, 80.0f, 30.0f)
            },
            out var exactZero,
            out var zeroErr).Should().BeTrue(zeroErr);
        exactZero.ZoneDeviation.Should().Be(0.0);
        exactZero.UncertaintyPx.Should().BeGreaterThan(0.0);
    }

    [Fact]
    public void SafeHypot_AndOverlayPlan_WithExtremeCoordinates_ShouldNeverOverflowFixedPointBounds()
    {
        // 3e200 and 4e200 would overflow dx*dx in naive Math.Sqrt(dx*dx + dy*dy), but SafeHypot stays exact 5e200
        GeometricToleranceCore.SafeHypot(3e200, 4e200).Should().BeApproximately(5e200, 1e188);

        var op = CreateOperator(new Dictionary<string, object?>
        {
            ["ToleranceType"] = "Concentricity",
            ["ZoneSize"] = 10.0
        });

        // Giant circle of radius 50,256 centered at (-50,000, 256) passes directly through x=256, y=256 of a 512x512 canvas;
        // DatumA is completely off-screen at (1e8, 1e8)
        GeometricToleranceCore.TryEvaluate(
            op,
            new Dictionary<string, object>
            {
                ["FeaturePrimary"] = new Dictionary<string, object>
                {
                    ["CenterX"] = -50000.0,
                    ["CenterY"] = 256.0,
                    ["Radius"] = 50256.0
                },
                ["DatumA"] = new Dictionary<string, object>
                {
                    ["CenterX"] = 1e8,
                    ["CenterY"] = 1e8,
                    ["Radius"] = 40.0
                }
            },
            out var evalResult,
            out var err).Should().BeTrue(err);

        var hugeLineDatumB = new Dictionary<string, object>
        {
            ["StartX"] = -1e9,
            ["StartY"] = 200.0,
            ["EndX"] = 1e9,
            ["EndY"] = 200.0
        };

        var plan = GeometricToleranceCore.BuildOverlayPlan(evalResult, 512, 512, hugeLineDatumB);
        plan.Segments.Should().NotBeEmpty("visible arc of giant circle and crossing line should be clipped into safe segments");
        plan.Segments.Should().OnlyContain(seg =>
            seg.StartX >= -GeometricToleranceCore.SafeFixedPointDrawLimit &&
            seg.StartX <= GeometricToleranceCore.SafeFixedPointDrawLimit &&
            seg.StartY >= -GeometricToleranceCore.SafeFixedPointDrawLimit &&
            seg.StartY <= GeometricToleranceCore.SafeFixedPointDrawLimit &&
            seg.EndX >= -GeometricToleranceCore.SafeFixedPointDrawLimit &&
            seg.EndX <= GeometricToleranceCore.SafeFixedPointDrawLimit &&
            seg.EndY >= -GeometricToleranceCore.SafeFixedPointDrawLimit &&
            seg.EndY <= GeometricToleranceCore.SafeFixedPointDrawLimit);

        plan.Circles.Should().BeEmpty("off-screen 1e8 circle is culled and giant-radius circle is discretized into clipped segments");
        plan.LabelAnchor.X.Should().BeInRange(0, 511);
        plan.LabelAnchor.Y.Should().BeInRange(0, 511);
    }

    [Fact]
    public void TryEvaluateParallelism_WithOppositeSignExtremeCoordinates_ShouldNotOverflowUncertaintyPropagation()
    {
        var op = CreateOperator(new Dictionary<string, object?>
        {
            ["ToleranceType"] = "Parallelism",
            ["ZoneSize"] = 1.0
        });
        var inputs = new Dictionary<string, object>
        {
            ["FeaturePrimary"] = new Dictionary<string, object>
            {
                ["StartX"] = -1e308,
                ["StartY"] = 0.0,
                ["EndX"] = -1e308 + 1e295,
                ["EndY"] = 0.0
            },
            ["DatumA"] = new Dictionary<string, object>
            {
                ["StartX"] = 1e308,
                ["StartY"] = 0.0,
                ["EndX"] = 1e308 + 1e295,
                ["EndY"] = 0.0
            }
        };

        GeometricToleranceCore.TryEvaluate(op, inputs, out var result, out var error)
            .Should().BeTrue(error);
        result.ZoneDeviation.Should().Be(0.0);
        result.Accepted.Should().BeTrue();
        double.IsFinite(result.UncertaintyPx).Should().BeTrue();
    }

    private static Operator CreateOperator(IReadOnlyDictionary<string, object?> parameters)
    {
        var op = new Operator("gtol-core-test", OperatorType.GeometricTolerance, 0, 0);
        foreach (var (name, value) in parameters)
        {
            op.AddParameter(new Parameter(Guid.NewGuid(), name, name, string.Empty, "any", value!));
        }

        return op;
    }

    [Fact]
    public void ComputeConfidence_AcrossToleranceBoundary_ShouldBeContinuousAndMonotonic()
    {
        var atBoundaryPass = GeometricToleranceCore.ComputeConfidence(acceptanceLimit: 2.0, deviation: 2.0, uncertaintyPx: 0.05);
        var barelyFail = GeometricToleranceCore.ComputeConfidence(acceptanceLimit: 2.0, deviation: 2.0 + 1e-6, uncertaintyPx: 0.05);
        var farFail = GeometricToleranceCore.ComputeConfidence(acceptanceLimit: 2.0, deviation: 10.0, uncertaintyPx: 0.05);

        atBoundaryPass.Should().BeApproximately(0.5, 1e-9);
        barelyFail.Should().BeApproximately(0.5, 1e-4);
        farFail.Should().BeLessThan(barelyFail);
        farFail.Should().BeGreaterThan(0.0);
    }

    [Fact]
    public void EvaluatePosition_NearZeroSubStepDeviation_ShouldNotCollapseUncertainty()
    {
        var op = CreateOperator(new Dictionary<string, object?>
        {
            ["ToleranceType"] = "Position",
            ["ZoneSize"] = 2.0,
            ["NominalX"] = 100.0,
            ["NominalY"] = 100.0
        });

        GeometricToleranceCore.TryEvaluate(
            op,
            new Dictionary<string, object>
            {
                ["FeaturePrimary"] = new Dictionary<string, object> { ["X"] = 100.0 + 1e-7, ["Y"] = 100.0, ["UncertaintyPx"] = 0.05 },
                ["DatumA"] = new Dictionary<string, object> { ["StartX"] = 0.0, ["StartY"] = 0.0, ["EndX"] = 200.0, ["EndY"] = 0.0, ["UncertaintyPx"] = 0.05 },
                ["DatumB"] = new Dictionary<string, object> { ["StartX"] = 0.0, ["StartY"] = 0.0, ["EndX"] = 0.0, ["EndY"] = 200.0, ["UncertaintyPx"] = 0.05 }
            },
            out var eval,
            out var err).Should().BeTrue(err);

        eval.Accepted.Should().BeTrue();
        eval.UncertaintyPx.Should().BeGreaterThan(0.01);
    }

    private static void RunWithCulture(string cultureName, Action assertion)
    {
        var originalCulture = CultureInfo.CurrentCulture;
        var originalUiCulture = CultureInfo.CurrentUICulture;
        try
        {
            var culture = CultureInfo.GetCultureInfo(cultureName);
            CultureInfo.CurrentCulture = culture;
            CultureInfo.CurrentUICulture = culture;
            assertion();
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
            CultureInfo.CurrentUICulture = originalUiCulture;
        }
    }
}
