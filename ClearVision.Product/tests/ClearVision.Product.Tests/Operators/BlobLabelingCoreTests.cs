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
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Detection, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public class BlobLabelingCoreTests
{
    [Fact]
    public void DefaultParameters_ShouldMatchOperatorParamMetadataDefaults()
    {
        var metadata = new OperatorMetadataScanner().Scan().Single(item => item.Type == OperatorType.BlobLabeling);
        var byName = metadata.Parameters.ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase);

        var op = new Operator("blob-labeling-defaults", OperatorType.BlobLabeling, 0, 0);
        var ok = BlobLabelingCore.TryResolveParameters(op, hasBlobsInput: false, out var resolved, out var error);

        Assert.True(ok, error);
        Assert.Equal(byName["LabelBy"].DefaultValue?.ToString(), resolved.CanonicalLabelBy);
        Assert.Equal(Convert.ToBoolean(byName["DrawLabels"].DefaultValue, CultureInfo.InvariantCulture), resolved.DrawLabels);
        Assert.Equal(byName["ThresholdMode"].DefaultValue?.ToString(), resolved.CanonicalThresholdMode);
        Assert.Empty(resolved.Thresholds);
    }

    [Fact]
    public void OperatorMetadata_ShouldDeclareVersionGenerationDependenciesSingleParameterRuleAndImageContract()
    {
        var operatorType = typeof(BlobLabelingOperator);
        var meta = operatorType.GetCustomAttribute<OperatorMetaAttribute>(inherit: false);
        Assert.NotNull(meta);
        Assert.Equal("1.1.0", meta!.Version);

        var dependencies = operatorType
            .GetCustomAttributes<OperatorGenerationDependencyAttribute>(inherit: false)
            .Select(attr => attr.DependencyType)
            .ToArray();
        Assert.Contains(typeof(BlobLabelingCore), dependencies);
        Assert.Contains(typeof(OperatorImageDepthHelper), dependencies);
        Assert.Contains(typeof(BlobSegmentation), dependencies);

        var imageContractAttr = operatorType.GetCustomAttribute<OperatorImageContractProviderAttribute>(inherit: false);
        Assert.NotNull(imageContractAttr);
        Assert.Equal(typeof(BlobLabelingImageContractProvider), imageContractAttr!.ProviderType);

        var rules = operatorType
            .GetCustomAttributes<OperatorParameterRuleAttribute>(inherit: false)
            .ToArray();
        Assert.Single(rules);
        Assert.Equal(rules.Length, rules.Select(r => r.Parameter).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal("ThresholdMode", rules[0].Parameter);
        Assert.Equal(new[] { "Blobs" }, rules[0].SatisfiedByInputPorts);
        Assert.Equal("BLOB_LABELING_THRESHOLD_MODE_BYPASSED_WHEN_BLOBS_CONNECTED", rules[0].ReasonCode);

        var scanned = new OperatorMetadataScanner().Scan().Single(item => item.Type == OperatorType.BlobLabeling);
        var constraint = Assert.Single(scanned.ParameterConstraints);
        Assert.True(OperatorParameterConstraintEvaluator.IsSatisfiedByInputPort(
            constraint,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Blobs" }));
        Assert.False(OperatorParameterConstraintEvaluator.IsSatisfiedByInputPort(
            constraint,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Image" }));

        var imageContract = Assert.Single(scanned.ImageInputContracts);
        Assert.Equal("Image", imageContract.InputPort);
        Assert.Equal(new[] { "CV_16U", "CV_32F", "CV_8U" }, imageContract.SupportedDepths.OrderBy(d => d, StringComparer.Ordinal));
        Assert.Equal(new[] { 1, 3, 4 }, imageContract.SupportedChannels.OrderBy(c => c));
        Assert.DoesNotContain("MinMax", imageContract.ImplicitConversionPolicy, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(28, imageContract.Variants.Count);
        Assert.All(
            imageContract.Variants.Where(v => v.Depth == "CV_32F" && v.Admission == ImageContractAdmission.Allowed),
            v => Assert.Equal(ImageContractInputValuePolicy.RejectNonFinite, v.InputValuePolicy));
    }

    [Theory]
    [InlineData("InvalidThresholdMode")]
    [InlineData("Manual")]
    [InlineData("")]
    [InlineData(12345)]
    public void TryResolveParameters_WhenBlobsConnected_ShouldCompletelyBypassThresholdMode(object invalidThresholdMode)
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["LabelBy"] = "  position ",
            ["DrawLabels"] = " false ",
            ["ThresholdMode"] = invalidThresholdMode
        });

        var isolatedOk = BlobLabelingCore.TryResolveParameters(op, hasBlobsInput: true, out var isolatedParams, out var isolatedError);
        Assert.True(isolatedOk, isolatedError);
        Assert.Equal(BlobLabelByKind.Position, isolatedParams.LabelBy);
        Assert.False(isolatedParams.DrawLabels);
        Assert.Equal(BlobLabelingThresholdModeKind.Bypassed, isolatedParams.ThresholdMode);

        var disconnectedOk = BlobLabelingCore.TryResolveParameters(op, hasBlobsInput: false, out _, out _);
        Assert.False(disconnectedOk);

        // Static ValidateParameters lacks connection context and must allow Blobs-wired flows to pass ValidateFlow/export.
        var sut = new BlobLabelingOperator(Substitute.For<ILogger<BlobLabelingOperator>>());
        Assert.True(sut.ValidateParameters(op).IsValid);
    }

    [Theory]
    [InlineData("LabelBy", "UnknownFeature")]
    [InlineData("LabelBy", "")]
    [InlineData("LabelBy", "   ")]
    [InlineData("LabelBy", 42)]
    [InlineData("DrawLabels", "yes")]
    [InlineData("DrawLabels", "1")]
    [InlineData("DrawLabels", 1)]
    public void ValidateParameters_ShouldRejectInvalidUnconditionalEnumOrBooleanValues(string paramName, object invalidValue)
    {
        var sut = new BlobLabelingOperator(Substitute.For<ILogger<BlobLabelingOperator>>());
        var op = CreateOperator(new Dictionary<string, object> { [paramName] = invalidValue });

        Assert.False(sut.ValidateParameters(op).IsValid);
    }

    [Theory]
    [InlineData("Triangle")]
    [InlineData("AdaptiveMean")]
    [InlineData("  ")]
    [InlineData(false)]
    public void TryResolveParameters_WithoutBlobsPort_ShouldRejectInvalidThresholdModeWhileStaticValidatorDefers(object invalidThresholdMode)
    {
        var sut = new BlobLabelingOperator(Substitute.For<ILogger<BlobLabelingOperator>>());
        var op = CreateOperator(new Dictionary<string, object> { ["ThresholdMode"] = invalidThresholdMode });

        Assert.True(sut.ValidateParameters(op).IsValid);
        Assert.False(BlobLabelingCore.TryResolveParameters(op, hasBlobsInput: false, out _, out _));
        Assert.True(BlobLabelingCore.TryResolveParameters(op, hasBlobsInput: true, out _, out _));
    }

    [Theory]
    [InlineData(null, 0)]
    [InlineData("", 0)]
    [InlineData("   ", 0)]
    [InlineData("[]", 0)]
    [InlineData("[{\"Name\":\"Small\",\"Min\":0,\"Max\":199.5}]", 1)]
    [InlineData("[{\"name\":\" Exact \",\"min\":\"10.25\",\"max\":\"10.25\"},{\"NAME\":\"High\",\"MIN\":-5.5,\"MAX\":1e3}]", 2)]
    public void TryParseThresholds_ValidPayloads_ShouldSucceed(string? json, int expectedCount)
    {
        var ok = BlobLabelingCore.TryParseThresholds(json, out var thresholds, out var error);

        Assert.True(ok, error);
        Assert.Equal(expectedCount, thresholds.Count);
        if (expectedCount == 2)
        {
            Assert.Equal("Exact", thresholds[0].Name);
            Assert.Equal(10.25, thresholds[0].Min, 6);
            Assert.Equal(10.25, thresholds[0].Max, 6);
            Assert.Equal("High", thresholds[1].Name);
            Assert.Equal(-5.5, thresholds[1].Min, 6);
            Assert.Equal(1000.0, thresholds[1].Max, 6);
        }
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("123")]
    [InlineData("[null]")]
    [InlineData("[123]")]
    [InlineData("[{\"Name\":\"MissingMinAndMax\"}]")]
    [InlineData("[{\"Name\":\"MissingMax\",\"Min\":10}]")]
    [InlineData("[{\"Name\":\"MissingMin\",\"Max\":10}]")]
    [InlineData("[{\"Min\":1,\"Max\":10}]")]
    [InlineData("[{\"Name\":\"\",\"Min\":1,\"Max\":10}]")]
    [InlineData("[{\"Name\":\"   \",\"Min\":1,\"Max\":10}]")]
    [InlineData("[{\"Name\":123,\"Min\":1,\"Max\":10}]")]
    [InlineData("[{\"Name\":\"DuplicateMin\",\"min\":1,\"Min\":2,\"Max\":10}]")]
    [InlineData("[{\"Name\":\"Reversed\",\"Min\":10.1,\"Max\":10.0}]")]
    [InlineData("[{\"Name\":\"NaNMin\",\"Min\":\"NaN\",\"Max\":10}]")]
    [InlineData("[{\"Name\":\"InfMax\",\"Min\":0,\"Max\":\"Infinity\"}]")]
    [InlineData("[{\"Name\":\"NegInf\",\"Min\":\"-Infinity\",\"Max\":0}]")]
    [InlineData("[{\"Name\":\"UnquotedNaN\",\"Min\":NaN,\"Max\":10}]")]
    [InlineData("[{\"Name\":\"CommaDecimal\",\"Min\":\"1,5\",\"Max\":\"10,5\"}]")]
    [InlineData("[{\"Name\":\"NullMin\",\"Min\":null,\"Max\":10}]")]
    [InlineData("[{\"Name\":\"BoolMax\",\"Min\":0,\"Max\":true}]")]
    public void TryParseThresholds_MissingFieldsNonFiniteReversedOrMalformed_ShouldFailClosed(string invalidJson)
    {
        var ok = BlobLabelingCore.TryParseThresholds(invalidJson, out var thresholds, out var error);

        Assert.False(ok);
        Assert.Empty(thresholds);
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Fact]
    public void TurkishAndGermanCulture_ShouldParseEnumsThresholdsAndBlobDictionariesDeterministically()
    {
        var originalCulture = CultureInfo.CurrentCulture;
        try
        {
            foreach (var cultureName in new[] { "tr-TR", "de-DE" })
            {
                CultureInfo.CurrentCulture = new CultureInfo(cultureName);

                var op = CreateOperator(new Dictionary<string, object>
                {
                    ["LabelBy"] = "CIRCULARITY",
                    ["ThresholdMode"] = "INPUTBINARY",
                    ["DrawLabels"] = "TRUE",
                    ["Thresholds"] = "[{\"name\":\"RoundTarget\",\"min\":\"0.75\",\"max\":\"1.25\"}]"
                });

                Assert.True(BlobLabelingCore.TryResolveParameters(op, hasBlobsInput: false, out var resolved, out var err), err);
                Assert.Equal(BlobLabelByKind.Circularity, resolved.LabelBy);
                Assert.Equal(BlobLabelingThresholdModeKind.InputBinary, resolved.ThresholdMode);
                Assert.Single(resolved.Thresholds);
                Assert.Equal(0.75, resolved.Thresholds[0].Min, 6);
                Assert.Equal(1.25, resolved.Thresholds[0].Max, 6);

                var rawBlobs = new List<Dictionary<string, object>>
                {
                    new()
                    {
                        ["x"] = "12.5",
                        ["y"] = "24.25",
                        ["width"] = "30.0",
                        ["height"] = "15.0",
                        ["area"] = "450.5",
                        ["circularity"] = "0.88",
                        ["aspectratio"] = "2.0",
                        ["centerx"] = "27.5",
                        ["centery"] = "31.75"
                    }
                };

                Assert.True(BlobLabelingCore.TryParseBlobInput(rawBlobs, out var parsedBlobs, out var blobErr), blobErr);
                var single = Assert.Single(parsedBlobs);
                Assert.Equal(450.5, single.Area, 6);
                Assert.Equal(0.88, single.Circularity, 6);
                Assert.Equal(2.0, single.AspectRatio, 6);
                Assert.Equal(27.5, single.Center.X, 6);
                Assert.Equal(31.75, single.Center.Y, 6);
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }
    }

    [Fact]
    public void TryParseBlobInput_ShouldRejectNullMalformedNonFiniteAndNonPositiveGeometry()
    {
        Assert.False(BlobLabelingCore.TryParseBlobInput(null, out _, out _));
        Assert.False(BlobLabelingCore.TryParseBlobInput("[]", out _, out _));
        Assert.False(BlobLabelingCore.TryParseBlobInput(new object?[] { null }, out _, out _));

        // Empty list is valid (0 upstream blobs detected).
        Assert.True(BlobLabelingCore.TryParseBlobInput(new List<Dictionary<string, object>>(), out var emptyBlobs, out _));
        Assert.Empty(emptyBlobs);

        var invalidDictCases = new Dictionary<string, object?>[]
        {
            new() { ["X"] = 10, ["Y"] = 10, ["Width"] = 0, ["Height"] = 20 },
            new() { ["X"] = 10, ["Y"] = 10, ["Width"] = -5, ["Height"] = 20 },
            new() { ["X"] = 10, ["Y"] = 10, ["Width"] = 20, ["Height"] = 0 },
            new() { ["X"] = 10, ["Y"] = 10, ["Width"] = 20, ["Height"] = -1 },
            new() { ["X"] = double.NaN, ["Y"] = 10, ["Width"] = 20, ["Height"] = 20 },
            new() { ["X"] = 10, ["Y"] = double.PositiveInfinity, ["Width"] = 20, ["Height"] = 20 },
            new() { ["X"] = 10, ["Y"] = 10, ["Width"] = float.PositiveInfinity, ["Height"] = 20 },
            new() { ["X"] = 10, ["Y"] = 10, ["Width"] = 20, ["Height"] = 20, ["Area"] = 0.0 },
            new() { ["X"] = 10, ["Y"] = 10, ["Width"] = 20, ["Height"] = 20, ["Area"] = -10.0 },
            new() { ["X"] = 10, ["Y"] = 10, ["Width"] = 20, ["Height"] = 20, ["Area"] = double.PositiveInfinity },
            new() { ["X"] = 10, ["Y"] = 10, ["Width"] = 20, ["Height"] = 20, ["Area"] = "NaN" },
            new() { ["X"] = 10, ["Y"] = 10, ["Width"] = 20, ["Height"] = 20, ["Circularity"] = -0.01 },
            new() { ["X"] = 10, ["Y"] = 10, ["Width"] = 20, ["Height"] = 20, ["Circularity"] = double.NaN },
            new() { ["X"] = 10, ["Y"] = 10, ["Width"] = 20, ["Height"] = 20, ["AspectRatio"] = 0.0 },
            new() { ["X"] = 10, ["Y"] = 10, ["Width"] = 20, ["Height"] = 20, ["AspectRatio"] = double.NegativeInfinity },
            new() { ["X"] = 10, ["Y"] = 10, ["Width"] = 20, ["Height"] = 20, ["CenterX"] = double.NaN, ["CenterY"] = 20.0 },
            new() { ["X"] = 10, ["Y"] = 10, ["Width"] = 20, ["Height"] = 20, ["CenterX"] = 20.0, ["CenterY"] = "Infinity" },
            new() { ["X"] = 10, ["Y"] = 10, ["Width"] = 20 } // Missing Height
        };

        foreach (var invalidDict in invalidDictCases)
        {
            Assert.False(BlobLabelingCore.TryParseBlobDictionary(invalidDict, out _, out _));

            // Mixing a valid item with an invalid item must fail closed rather than silently dropping dirty data.
            var mixedList = new object[]
            {
                new Dictionary<string, object> { ["X"] = 5, ["Y"] = 5, ["Width"] = 10, ["Height"] = 10 },
                invalidDict
            };
            Assert.False(BlobLabelingCore.TryParseBlobInput(mixedList, out _, out _));
        }

        // Non-generic Hashtable with null value must not coerce null to 0.
        var badHashtable = new Hashtable
        {
            ["X"] = null,
            ["Y"] = 10,
            ["Width"] = 20,
            ["Height"] = 20
        };
        Assert.False(BlobLabelingCore.TryParseBlobInput(badHashtable, out _, out _));
    }

    [Fact]
    public void DegenerateContourZeroMomentsAndZeroPerimeter_ShouldFallbackSafelyWithoutNaNOrWrongPositionLabel()
    {
        var box = new BlobBoundingBox(10, 12, 40, 2);
        var vertices = new[]
        {
            new Position(10, 12),
            new Position(50, 12),
            new Position(50, 14),
            new Position(10, 14)
        };

        var ok = BlobLabelingCore.TryCreateContourMeasurement(
            area: 5.0,
            perimeter: 0.0,
            boundingBox: box,
            m00: 0.0,
            m10: 0.0,
            m01: 0.0,
            contourPoints: vertices,
            contourIndex: 0,
            out var candidate);

        Assert.True(ok);
        Assert.Equal(0.0, candidate.Circularity);
        Assert.Equal(20.0, candidate.AspectRatio, 6);
        Assert.Equal(30.0, candidate.Center.X, 6);
        Assert.Equal(13.0, candidate.Center.Y, 6);

        var evaluated = BlobLabelingCore.EvaluateBlobs(
            new[] { candidate },
            BlobLabelByKind.Position,
            imageHeight: 120,
            thresholds: Array.Empty<BlobLabelThreshold>());
        var item = Assert.Single(evaluated);
        Assert.Equal("Top", item.Label);

        var bboxFallbackCentroid = BlobLabelingCore.ComputeSafeCentroid(
            m00: 1e-12,
            m10: 0.0,
            m01: 0.0,
            contourPoints: Array.Empty<Position>(),
            boundingBox: new BlobBoundingBox(20, 50, 30, 10));
        Assert.Equal(35.0, bboxFallbackCentroid.X, 6);
        Assert.Equal(55.0, bboxFallbackCentroid.Y, 6);
    }

    [Fact]
    public void EvaluateBlobs_WhenZeroAreaCandidatePresent_ShouldAssignContiguousOneBasedIndices()
    {
        var candidates = new[]
        {
            new BlobLabelCandidate(new BlobBoundingBox(0, 0, 5, 5), new BlobPoint2D(2.5, 2.5), Area: 0.0, Circularity: 0.5, AspectRatio: 1.0),
            new BlobLabelCandidate(new BlobBoundingBox(10, 10, 10, 10), new BlobPoint2D(15.0, 15.0), Area: 100.0, Circularity: 0.85, AspectRatio: 1.0),
            new BlobLabelCandidate(new BlobBoundingBox(30, 30, 5, 5), new BlobPoint2D(32.5, 32.5), Area: -3.0, Circularity: 0.5, AspectRatio: 1.0),
            new BlobLabelCandidate(new BlobBoundingBox(50, 50, 40, 40), new BlobPoint2D(70.0, 70.0), Area: 1600.0, Circularity: 0.78, AspectRatio: 1.0)
        };

        var evaluated = BlobLabelingCore.EvaluateBlobs(
            candidates,
            BlobLabelByKind.Area,
            imageHeight: 120,
            thresholds: Array.Empty<BlobLabelThreshold>());

        Assert.Equal(2, evaluated.Count);
        var firstDict = BlobLabelingCore.ToLabelDictionary(evaluated[0]);
        var secondDict = BlobLabelingCore.ToLabelDictionary(evaluated[1]);

        Assert.Equal(1, firstDict["Index"]);
        Assert.Equal("Small", firstDict["Label"]);
        Assert.Equal(2, secondDict["Index"]);
        Assert.Equal("Large", secondDict["Label"]);
    }

    [Fact]
    public void ComputeFnv1a32AndLabelColor_ShouldMatchStandardVectorsAndBeProcessDeterministic()
    {
        Assert.Equal(0x811C9DC5u, BlobLabelingCore.ComputeFnv1a32(string.Empty));
        Assert.Equal(0xE40C292Cu, BlobLabelingCore.ComputeFnv1a32("a"));
        Assert.Equal(0xBF9CF968u, BlobLabelingCore.ComputeFnv1a32("foobar"));

        var smallColor1 = BlobLabelingCore.ComputeLabelColor("Small");
        var smallColor2 = BlobLabelingCore.ComputeLabelColor("Small");
        var largeColor = BlobLabelingCore.ComputeLabelColor("Large");

        Assert.Equal(smallColor1, smallColor2);
        Assert.NotEqual(smallColor1, largeColor);
        Assert.InRange(smallColor1.B, (byte)50, (byte)229);
        Assert.InRange(smallColor1.G, (byte)50, (byte)229);
        Assert.InRange(smallColor1.R, (byte)50, (byte)229);
    }

    [Fact]
    public void SafeDrawingHelpers_ShouldClipPartiallyVisibleBoxesAndSkipFarOffScreenBlobs()
    {
        var partial = new BlobBoundingBox(-50_000, -10_000, 50_080, 10_060);
        Assert.True(BlobLabelingCore.TryClipBoxForDrawing(partial, 160, 120, out var clipped));
        Assert.InRange(clipped.X, -BlobLabelingCore.SafeFixedPointDrawLimit, BlobLabelingCore.SafeFixedPointDrawLimit);
        Assert.InRange(clipped.Y, -BlobLabelingCore.SafeFixedPointDrawLimit, BlobLabelingCore.SafeFixedPointDrawLimit);
        Assert.True(clipped.Width > 0 && clipped.Height > 0);

        Assert.True(BlobLabelingCore.TryResolveLabelTextAnchor(partial, 160, 120, out var anchor));
        Assert.InRange(anchor.X, 0, 159);
        Assert.InRange(anchor.Y, 15, 119);

        var farOutside = new BlobBoundingBox(100_000, 100_000, 50, 50);
        Assert.False(BlobLabelingCore.TryClipBoxForDrawing(farOutside, 160, 120, out _));
        Assert.False(BlobLabelingCore.TryResolveLabelTextAnchor(farOutside, 160, 120, out _));
    }

    private static Operator CreateOperator(Dictionary<string, object>? parameters = null)
    {
        var op = new Operator("BlobLabeling", OperatorType.BlobLabeling, 0, 0);
        if (parameters != null)
        {
            foreach (var (key, value) in parameters)
            {
                op.AddParameter(new Parameter(Guid.NewGuid(), key, key, string.Empty, "string", value));
            }
        }

        return op;
    }

    [Fact]
    public void ResolveLabel_WithCustomThresholdsUnmatched_ShouldReturnUnclassifiedInsteadOfDefaultTier()
    {
        var thresholds = new[] { new BlobLabelThreshold("Target", 100.0, 200.0) };
        var label = BlobLabelingCore.ResolveLabel(
            BlobLabelByKind.Area,
            feature: 500.0,
            center: new BlobPoint2D(50.0, 50.0),
            imageHeight: 100,
            thresholds: thresholds);

        Assert.Equal("Unclassified", label);
    }

    [Fact]
    public void TryResolveParameters_WithDuplicateCaseConflictingParameters_ShouldFailClosed()
    {
        var op = new Operator("BlobLabeling_dup", OperatorType.BlobLabeling, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), "LabelBy", "LabelBy", "", "enum", "Area"));
        op.AddParameter(new Parameter(Guid.NewGuid(), "labelby", "labelby", "", "enum", "Position"));

        var ok = BlobLabelingCore.TryResolveParameters(op, hasBlobsInput: false, out _, out var error);

        Assert.False(ok);
        Assert.Contains("Duplicate", error);
    }
}
