using System.Globalization;
using System.Reflection;
using System.Text;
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

[TestClassification(TestDomain.Matching, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public class PlanarMatchingCoreTests
{
    [Fact]
    public void DefaultParameters_ShouldMatchOperatorParamMetadataDefaultsAndBounds()
    {
        var metadata = new OperatorMetadataScanner().Scan().Single(item => item.Type == OperatorType.PlanarMatching);
        var byName = metadata.Parameters.ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase);

        var op = new Operator("planar-default", OperatorType.PlanarMatching, 0, 0);
        var ok = PlanarMatchingCore.TryParseParameters(op, out var parsed, out var error);

        Assert.True(ok, error);
        Assert.Equal(byName["TemplatePath"].DefaultValue?.ToString() ?? string.Empty, parsed.TemplatePath);
        Assert.Equal(byName["DetectorType"].DefaultValue?.ToString(), parsed.DetectorType);
        Assert.Equal(Convert.ToInt32(byName["MaxFeatures"].DefaultValue, CultureInfo.InvariantCulture), parsed.MaxFeatures);
        Assert.Equal(Convert.ToDouble(byName["ScaleFactor"].DefaultValue, CultureInfo.InvariantCulture), parsed.ScaleFactor);
        Assert.Equal(Convert.ToInt32(byName["NLevels"].DefaultValue, CultureInfo.InvariantCulture), parsed.NLevels);
        Assert.Equal(Convert.ToDouble(byName["MatchRatio"].DefaultValue, CultureInfo.InvariantCulture), parsed.MatchRatio);
        Assert.Equal(Convert.ToDouble(byName["RansacThreshold"].DefaultValue, CultureInfo.InvariantCulture), parsed.RansacThreshold);
        Assert.Equal(Convert.ToInt32(byName["MinMatchCount"].DefaultValue, CultureInfo.InvariantCulture), parsed.MinMatchCount);
        Assert.Equal(Convert.ToInt32(byName["MinInliers"].DefaultValue, CultureInfo.InvariantCulture), parsed.MinInliers);
        Assert.Equal(Convert.ToDouble(byName["MinInlierRatio"].DefaultValue, CultureInfo.InvariantCulture), parsed.MinInlierRatio);
        Assert.Equal(Convert.ToDouble(byName["ScoreThreshold"].DefaultValue, CultureInfo.InvariantCulture), parsed.ScoreThreshold);
        Assert.Equal(Convert.ToBoolean(byName["AllowCenterOnlyProjection"].DefaultValue, CultureInfo.InvariantCulture), parsed.AllowCenterOnlyProjection);
        Assert.Equal(Convert.ToBoolean(byName["UseRoi"].DefaultValue, CultureInfo.InvariantCulture), parsed.UseRoi);
        Assert.Equal(Convert.ToInt32(byName["RoiX"].DefaultValue, CultureInfo.InvariantCulture), parsed.RoiX);
        Assert.Equal(Convert.ToInt32(byName["RoiY"].DefaultValue, CultureInfo.InvariantCulture), parsed.RoiY);
        Assert.Equal(Convert.ToInt32(byName["RoiWidth"].DefaultValue, CultureInfo.InvariantCulture), parsed.RoiWidth);
        Assert.Equal(Convert.ToInt32(byName["RoiHeight"].DefaultValue, CultureInfo.InvariantCulture), parsed.RoiHeight);
        Assert.Equal(Convert.ToBoolean(byName["EnableMultiScale"].DefaultValue, CultureInfo.InvariantCulture), parsed.EnableMultiScale);
        Assert.Equal(Convert.ToDouble(byName["ScaleRange"].DefaultValue, CultureInfo.InvariantCulture), parsed.ScaleRange);
        Assert.Equal(Convert.ToBoolean(byName["EnableEarlyExit"].DefaultValue, CultureInfo.InvariantCulture), parsed.EnableEarlyExit);

        Assert.Equal(-100000, Convert.ToInt32(byName["RoiX"].MinValue, CultureInfo.InvariantCulture));
        Assert.Equal(100000, Convert.ToInt32(byName["RoiX"].MaxValue, CultureInfo.InvariantCulture));
        Assert.Equal(-100000, Convert.ToInt32(byName["RoiY"].MinValue, CultureInfo.InvariantCulture));
        Assert.Equal(100000, Convert.ToInt32(byName["RoiY"].MaxValue, CultureInfo.InvariantCulture));
        Assert.Equal(0, Convert.ToInt32(byName["RoiWidth"].MinValue, CultureInfo.InvariantCulture));
        Assert.Equal(100000, Convert.ToInt32(byName["RoiWidth"].MaxValue, CultureInfo.InvariantCulture));
        Assert.Equal(0, Convert.ToInt32(byName["RoiHeight"].MinValue, CultureInfo.InvariantCulture));
        Assert.Equal(100000, Convert.ToInt32(byName["RoiHeight"].MaxValue, CultureInfo.InvariantCulture));
    }

    [Fact]
    public void OperatorMetadata_ShouldDeclareVersionDependenciesAndSingleCnfParameterRules()
    {
        var meta = typeof(PlanarMatchingOperator).GetCustomAttribute<OperatorMetaAttribute>(inherit: false);
        Assert.NotNull(meta);
        Assert.Equal("1.2.0", meta!.Version);

        var contractAttr = typeof(PlanarMatchingOperator).GetCustomAttribute<OperatorImageContractProviderAttribute>(inherit: false);
        Assert.NotNull(contractAttr);
        Assert.Equal(typeof(PlanarMatchingImageContractProvider), contractAttr!.ProviderType);

        var depAttrs = typeof(PlanarMatchingOperator)
            .GetCustomAttributes<OperatorGenerationDependencyAttribute>(inherit: false)
            .ToArray();
        var depTypes = depAttrs.Where(d => d.DependencyType != null).Select(d => d.DependencyType!).ToArray();
        var depPaths = depAttrs.Where(d => d.SourcePath != null).Select(d => d.SourcePath!).ToArray();

        Assert.Contains(typeof(PlanarMatchingCore), depTypes);
        Assert.Contains(typeof(PlanarMatchingImageContractProvider), depTypes);
        Assert.Contains(typeof(HomographyVerificationHelper), depTypes);
        Assert.Contains(typeof(OperatorImageDepthHelper), depTypes);
        Assert.Contains("ClearVision.Product/src/ClearVision.Product.Infrastructure/Memory/RefCountedResourceCache.cs", depPaths);

        var rules = typeof(PlanarMatchingOperator)
            .GetCustomAttributes<OperatorParameterRuleAttribute>(inherit: false)
            .ToArray();
        Assert.Equal(9, rules.Length);
        Assert.Equal(rules.Length, rules.Select(r => r.Parameter).Distinct(StringComparer.OrdinalIgnoreCase).Count());

        var templateRule = rules.Single(r => r.Parameter == "TemplatePath");
        Assert.Equal(OperatorParameterRequiredPolicy.Optional, templateRule.RequiredPolicy);
        Assert.Equal(OperatorResourceKind.TemplateResource, templateRule.ResourceKind);
        Assert.Equal(new[] { "Template" }, templateRule.SatisfiedByInputPorts);
        Assert.Equal("PLANAR_MATCHING_TEMPLATE_FROM_PORT_OR_FILE", templateRule.ReasonCode);

        var metadata = new OperatorMetadataScanner().Scan().Single(item => item.Type == OperatorType.PlanarMatching);

        var orbStates = ResolveStateMap(metadata, new Dictionary<string, object?>
        {
            ["DetectorType"] = "ORB",
            ["UseRoi"] = false,
            ["EnableMultiScale"] = true
        });
        AssertActive(orbStates["ScaleFactor"]);
        AssertActive(orbStates["NLevels"]);
        AssertInactive(orbStates["RoiX"]);
        AssertInactive(orbStates["RoiY"]);
        AssertInactive(orbStates["RoiWidth"]);
        AssertInactive(orbStates["RoiHeight"]);
        AssertActive(orbStates["ScaleRange"]);
        AssertActive(orbStates["EnableEarlyExit"]);

        foreach (var nonOrb in new[] { "AKAZE", "BRISK" })
        {
            var states = ResolveStateMap(metadata, new Dictionary<string, object?>
            {
                ["DetectorType"] = nonOrb,
                ["UseRoi"] = true,
                ["EnableMultiScale"] = false
            });
            AssertInactive(states["ScaleFactor"]);
            AssertInactive(states["NLevels"]);
            AssertActive(states["RoiX"]);
            AssertActive(states["RoiY"]);
            AssertActive(states["RoiWidth"]);
            AssertActive(states["RoiHeight"]);
            Assert.True(states["RoiWidth"].EffectiveRequired);
            Assert.True(states["RoiHeight"].EffectiveRequired);
            AssertInactive(states["ScaleRange"]);
            AssertInactive(states["EnableEarlyExit"]);
        }
    }

    [Fact]
    public void TryParseParameters_UnderCommaDecimalCultureAndJsonElements_ShouldEnforceInvariantParsing()
    {
        var originalCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");

            using var jsonDoc = JsonDocument.Parse("""
                {
                    "scaleFactor": 1.35,
                    "matchRatio": "0.80",
                    "maxFeatures": 1200,
                    "useRoi": true,
                    "roiX": "-25",
                    "roiY": 40,
                    "roiWidth": 320,
                    "roiHeight": "240",
                    "scaleRange": 0.25,
                    "earlyExit": "true"
                }
                """);
            var root = jsonDoc.RootElement;

            Assert.True(PlanarMatchingCore.TryReadStrictDoubleValue(root.GetProperty("scaleFactor"), 1.2, out var sf) && Math.Abs(sf - 1.35) < 1e-9);
            Assert.True(PlanarMatchingCore.TryReadStrictDoubleValue(root.GetProperty("matchRatio"), 0.75, out var mr) && Math.Abs(mr - 0.80) < 1e-9);
            Assert.True(PlanarMatchingCore.TryReadStrictIntValue(root.GetProperty("maxFeatures"), 1000, out var mf) && mf == 1200);
            Assert.True(PlanarMatchingCore.TryReadStrictBoolValue(root.GetProperty("useRoi"), false, out var ur) && ur);
            Assert.True(PlanarMatchingCore.TryReadStrictIntValue(root.GetProperty("roiX"), 0, out var rx) && rx == -25);
            Assert.True(PlanarMatchingCore.TryReadStrictBoolValue(root.GetProperty("earlyExit"), false, out var ee) && ee);

            var op = new Operator("planar-de", OperatorType.PlanarMatching, 0, 0);
            op.AddParameter(TestHelpers.CreateParameter("DetectorType", "orb"));
            op.AddParameter(TestHelpers.CreateParameter("ScaleFactor", "1.45"));
            op.AddParameter(TestHelpers.CreateParameter("MatchRatio", "0.72"));
            op.AddParameter(TestHelpers.CreateParameter("RansacThreshold", "2.75"));
            op.AddParameter(TestHelpers.CreateParameter("MinInlierRatio", "0.35"));
            op.AddParameter(TestHelpers.CreateParameter("ScoreThreshold", "0.65"));
            op.AddParameter(TestHelpers.CreateParameter("ScaleRange", "0.15"));

            Assert.True(PlanarMatchingCore.TryParseParameters(op, out var parsed, out var error), error);
            Assert.Equal("ORB", parsed.DetectorType);
            Assert.Equal(1.45, parsed.ScaleFactor, 6);
            Assert.Equal(0.72, parsed.MatchRatio, 6);
            Assert.Equal(2.75, parsed.RansacThreshold, 6);
            Assert.Equal(0.35, parsed.MinInlierRatio, 6);
            Assert.Equal(0.65, parsed.ScoreThreshold, 6);
            Assert.Equal(0.15, parsed.ScaleRange, 6);

            // Under de-DE, comma decimal strings like "0,75" must still be rejected rather than misinterpreted as thousands.
            var commaOp = new Operator("planar-comma", OperatorType.PlanarMatching, 0, 0);
            commaOp.AddParameter(TestHelpers.CreateParameter("RansacThreshold", "0,75"));
            Assert.False(PlanarMatchingCore.TryParseParameters(commaOp, out _, out _));
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }
    }

    [Theory]
    [InlineData("DetectorType", "SIFT")]
    [InlineData("DetectorType", "")]
    [InlineData("MaxFeatures", 99)]
    [InlineData("MaxFeatures", 5001)]
    [InlineData("MaxFeatures", "100.5")]
    [InlineData("ScaleFactor", 1.0)]
    [InlineData("ScaleFactor", 2.01)]
    [InlineData("ScaleFactor", "NaN")]
    [InlineData("ScaleFactor", "Infinity")]
    [InlineData("ScaleFactor", "∞")]
    [InlineData("NLevels", 0)]
    [InlineData("NLevels", 17)]
    [InlineData("MatchRatio", 0.49)]
    [InlineData("MatchRatio", 0.96)]
    [InlineData("MatchRatio", "NaN")]
    [InlineData("MatchRatio", "-Infinity")]
    [InlineData("RansacThreshold", 0.49)]
    [InlineData("RansacThreshold", 10.01)]
    [InlineData("RansacThreshold", "∞")]
    [InlineData("MinMatchCount", 3)]
    [InlineData("MinMatchCount", 101)]
    [InlineData("MinInliers", 3)]
    [InlineData("MinInliers", 101)]
    [InlineData("MinInlierRatio", 0.09)]
    [InlineData("MinInlierRatio", 1.01)]
    [InlineData("MinInlierRatio", "NaN")]
    [InlineData("ScoreThreshold", -0.01)]
    [InlineData("ScoreThreshold", 1.01)]
    [InlineData("ScoreThreshold", "Infinity")]
    [InlineData("ScaleRange", -0.01)]
    [InlineData("ScaleRange", 1.01)]
    [InlineData("ScaleRange", "NaN")]
    [InlineData("UseRoi", "invalid-bool")]
    [InlineData("AllowCenterOnlyProjection", "yes")]
    public void ValidateParameters_WithOutOfBoundsOrNonFiniteValues_ShouldBeInvalid(string name, object invalidValue)
    {
        using var sut = new PlanarMatchingOperator(Substitute.For<ILogger<PlanarMatchingOperator>>());
        var op = new Operator("planar-invalid", OperatorType.PlanarMatching, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter(name, invalidValue));

        var result = sut.ValidateParameters(op);

        Assert.False(result.IsValid);
    }

    [Fact]
    public void ValidateParameters_ShouldExemptIgnoredConditionalParametersAndEnforceWhenActive()
    {
        using var sut = new PlanarMatchingOperator(Substitute.For<ILogger<PlanarMatchingOperator>>());

        // 1. UseRoi=false -> invalid ROI dimensions/offsets are ignored; UseRoi=true -> strictly enforced.
        var inactiveRoi = new Operator("planar-inactive-roi", OperatorType.PlanarMatching, 0, 0);
        inactiveRoi.AddParameter(TestHelpers.CreateParameter("UseRoi", false));
        inactiveRoi.AddParameter(TestHelpers.CreateParameter("RoiX", "NaN"));
        inactiveRoi.AddParameter(TestHelpers.CreateParameter("RoiY", -999999));
        inactiveRoi.AddParameter(TestHelpers.CreateParameter("RoiWidth", -10));
        inactiveRoi.AddParameter(TestHelpers.CreateParameter("RoiHeight", 0));
        Assert.True(sut.ValidateParameters(inactiveRoi).IsValid);

        var activeInvalidRoi = new Operator("planar-active-invalid-roi", OperatorType.PlanarMatching, 0, 0);
        activeInvalidRoi.AddParameter(TestHelpers.CreateParameter("UseRoi", true));
        activeInvalidRoi.AddParameter(TestHelpers.CreateParameter("RoiX", 0));
        activeInvalidRoi.AddParameter(TestHelpers.CreateParameter("RoiY", 0));
        activeInvalidRoi.AddParameter(TestHelpers.CreateParameter("RoiWidth", 0));
        activeInvalidRoi.AddParameter(TestHelpers.CreateParameter("RoiHeight", 100));
        Assert.False(sut.ValidateParameters(activeInvalidRoi).IsValid);

        var activeOutOfRangeRoiOffset = new Operator("planar-active-offset-oob", OperatorType.PlanarMatching, 0, 0);
        activeOutOfRangeRoiOffset.AddParameter(TestHelpers.CreateParameter("UseRoi", true));
        activeOutOfRangeRoiOffset.AddParameter(TestHelpers.CreateParameter("RoiX", -100001));
        activeOutOfRangeRoiOffset.AddParameter(TestHelpers.CreateParameter("RoiY", 0));
        activeOutOfRangeRoiOffset.AddParameter(TestHelpers.CreateParameter("RoiWidth", 50));
        activeOutOfRangeRoiOffset.AddParameter(TestHelpers.CreateParameter("RoiHeight", 50));
        Assert.False(sut.ValidateParameters(activeOutOfRangeRoiOffset).IsValid);

        // 2. EnableMultiScale=false -> invalid ScaleRange and EnableEarlyExit are ignored.
        var inactiveMultiScale = new Operator("planar-inactive-ms", OperatorType.PlanarMatching, 0, 0);
        inactiveMultiScale.AddParameter(TestHelpers.CreateParameter("EnableMultiScale", false));
        inactiveMultiScale.AddParameter(TestHelpers.CreateParameter("ScaleRange", "Infinity"));
        inactiveMultiScale.AddParameter(TestHelpers.CreateParameter("EnableEarlyExit", "not-bool"));
        Assert.True(sut.ValidateParameters(inactiveMultiScale).IsValid);

        // 3. DetectorType=AKAZE/BRISK -> invalid ScaleFactor and NLevels are ignored.
        foreach (var detector in new[] { "AKAZE", "BRISK" })
        {
            var nonOrbOp = new Operator($"planar-{detector}", OperatorType.PlanarMatching, 0, 0);
            nonOrbOp.AddParameter(TestHelpers.CreateParameter("DetectorType", detector));
            nonOrbOp.AddParameter(TestHelpers.CreateParameter("ScaleFactor", "NaN"));
            nonOrbOp.AddParameter(TestHelpers.CreateParameter("NLevels", -5));
            Assert.True(sut.ValidateParameters(nonOrbOp).IsValid);
        }
    }

    [Fact]
    public void UnscalePointFromResized_AndScaleHelpers_ShouldPreservePixelCenterAlignment()
    {
        // Pixel center of an odd-sized 101x81 ROI is ((101-1)/2, (81-1)/2) = (50.0, 40.0).
        // In a resized 50x40 image, its pixel center is ((50-1)/2, (40-1)/2) = (24.5, 19.5).
        var (ux, uy) = PlanarMatchingCore.UnscalePointFromResized(
            scaledX: 24.5,
            scaledY: 19.5,
            originalWidth: 101,
            originalHeight: 81,
            scaledWidth: 50,
            scaledHeight: 40);

        Assert.Equal(50.0, ux, 9);
        Assert.Equal(40.0, uy, 9);

        // Top-left pixel outer corner (-0.5, -0.5) and bottom-right outer corner (scaledW - 0.5, scaledH - 0.5) map exactly.
        var (minX, minY) = PlanarMatchingCore.UnscalePointFromResized(-0.5, -0.5, 520, 400, 433, 333);
        var (maxX, maxY) = PlanarMatchingCore.UnscalePointFromResized(432.5, 332.5, 520, 400, 433, 333);
        Assert.Equal(-0.5, minX, 9);
        Assert.Equal(-0.5, minY, 9);
        Assert.Equal(519.5, maxX, 9);
        Assert.Equal(399.5, maxY, 9);

        Assert.True(PlanarMatchingCore.TryComputeScaledDimensions(520, 400, 1.2, out var sw, out var sh));
        Assert.Equal(433, sw);
        Assert.Equal(333, sh);

        // Too small after scaling (< 8 px) -> rejected safely before Cv2.Resize.
        Assert.False(PlanarMatchingCore.TryComputeScaledDimensions(10, 10, 1.5, out _, out _));

        Assert.Equal(new[] { 1.0 }, PlanarMatchingCore.BuildScaleCandidates(enableMultiScale: false, scaleRange: 0.2));
        Assert.Equal(new[] { 1.0, 0.9, 1.1, 0.8, 1.2 }, PlanarMatchingCore.BuildScaleCandidates(enableMultiScale: true, scaleRange: 0.2));
    }

    [Fact]
    public void TranslateHomography_AndGlobalProjectionBounds_ShouldHandlePerspectiveMatricesAccurately()
    {
        double[][] roiHomography =
        [
            [1.05, -0.08, 15.0],
            [0.06, 0.96, 22.0],
            [0.0004, -0.0003, 1.0]
        ];

        const double offsetX = 120.0;
        const double offsetY = 85.0;
        var globalHomography = PlanarMatchingCore.TranslateHomography(roiHomography, offsetX, offsetY);

        Assert.True(PlanarMatchingCore.TryProjectPoint(roiHomography, 64.0, 48.0, out var roiPt));
        Assert.True(PlanarMatchingCore.TryProjectPoint(globalHomography, 64.0, 48.0, out var globalPt));
        Assert.Equal(roiPt.X + offsetX, globalPt.X, 9);
        Assert.Equal(roiPt.Y + offsetY, globalPt.Y, 9);

        var corners = new[]
        {
            new Position(135.0, 107.0),
            new Position(260.0, 112.0),
            new Position(255.0, 230.0),
            new Position(510.0, 225.0) // Outside 400x300 global image
        };
        var (insideCount, centerInside) = PlanarMatchingCore.EvaluateGlobalProjectionBounds(
            corners,
            globalPt,
            imageWidth: 400,
            imageHeight: 300);

        Assert.Equal(3, insideCount);
        Assert.True(centerInside);
        Assert.Empty(PlanarMatchingCore.TranslateHomography(null, 10, 10));
    }

    [Fact]
    public void TryResolveSearchRoi_ShouldClipPartialOverlapAndRejectDisjointRoi()
    {
        Assert.True(PlanarMatchingCore.TryResolveSearchRoi(
            useRoi: false, roiX: 900, roiY: 900, roiWidth: 0, roiHeight: 0,
            imageWidth: 640, imageHeight: 480, out var fullRoi, out _));
        Assert.Equal(new PlanarSearchRoi(0, 0, 640, 480), fullRoi);

        Assert.True(PlanarMatchingCore.TryResolveSearchRoi(
            useRoi: true, roiX: -30, roiY: 400, roiWidth: 150, roiHeight: 200,
            imageWidth: 640, imageHeight: 480, out var clippedRoi, out _));
        Assert.Equal(new PlanarSearchRoi(0, 400, 120, 80), clippedRoi);

        Assert.False(PlanarMatchingCore.TryResolveSearchRoi(
            useRoi: true, roiX: 640, roiY: 100, roiWidth: 120, roiHeight: 120,
            imageWidth: 640, imageHeight: 480, out _, out var disjointError));
        Assert.Contains("does not intersect", disjointError, StringComparison.OrdinalIgnoreCase);

        Assert.False(PlanarMatchingCore.TryResolveSearchRoi(
            useRoi: true, roiX: -200, roiY: -200, roiWidth: 100, roiHeight: 100,
            imageWidth: 640, imageHeight: 480, out _, out _));
    }

    [Fact]
    public void CandidateScore_DeterminismOrdering_AndCacheKey_ShouldBehaveConsistently()
    {
        Assert.Equal(256.0, PlanarMatchingCore.GetDescriptorDistanceNormalizer("ORB", 32, 32));
        Assert.Equal(488.0, PlanarMatchingCore.GetDescriptorDistanceNormalizer("AKAZE", 61, 61));
        Assert.Equal(512.0, PlanarMatchingCore.GetDescriptorDistanceNormalizer("BRISK", 64, 64));

        var score = PlanarMatchingCore.CalculateCandidateScore(
            matchCount: 1,
            averageDistance: 256.0,
            detectorType: "BRISK",
            templateFeatureCount: 1,
            searchFeatureCount: 1,
            templateDescriptorWidthBytes: 64,
            searchDescriptorWidthBytes: 64);
        Assert.Equal(0.825, score, 6);
        Assert.Equal(0.0, PlanarMatchingCore.CalculateCandidateScore(0, 0.0, "ORB", 10, 10, 32, 32));

        // Equal keypoint responses must preserve deterministic ascending index tie-break.
        var topIndices = PlanarMatchingCore.SelectTopFeatureIndices(new float[] { 0.5f, 0.9f, 0.9f, 0.9f, 0.7f }, 3);
        Assert.Equal(new[] { 1, 2, 3 }, topIndices);

        // Same metadata key & same byte length with overwritten content or subtly different scaleFactor must produce distinct cache keys.
        var bytesA = Encoding.ASCII.GetBytes("TEMPLATE_CONTENT_A_SAME_LEN");
        var bytesB = Encoding.ASCII.GetBytes("TEMPLATE_CONTENT_B_SAME_LEN");
        var keyA = PlanarMatchingCore.BuildTemplateCacheKey("file:/tmp/t.png|27|100", bytesA, "ORB", 1000, 1.2001, 8);
        var keyB = PlanarMatchingCore.BuildTemplateCacheKey("file:/tmp/t.png|27|100", bytesB, "ORB", 1000, 1.2001, 8);
        var keyC = PlanarMatchingCore.BuildTemplateCacheKey("file:/tmp/t.png|27|100", bytesA, "ORB", 1000, 1.2002, 8);
        Assert.NotEqual(keyA, keyB);
        Assert.NotEqual(keyA, keyC);
    }

    [Fact]
    public void ImageContractProvider_ShouldCoverImageAndTemplatePortsWithoutMinMaxImplicitPolicy()
    {
        var metadata = new OperatorMetadataScanner().Scan().Single(item => item.Type == OperatorType.PlanarMatching);
        Assert.Equal(new[] { "Image", "Template" }, metadata.ImageInputContracts.Select(c => c.InputPort).ToArray());

        foreach (var contract in metadata.ImageInputContracts)
        {
            Assert.Equal(new[] { "CV_8U", "CV_16U", "CV_32F" }, contract.SupportedDepths);
            Assert.Equal(new[] { 1, 3, 4 }, contract.SupportedChannels);
            Assert.DoesNotContain("MinMax", contract.ImplicitConversionPolicy, StringComparison.OrdinalIgnoreCase);

            foreach (var depth in new[] { "CV_8U", "CV_16U", "CV_32F" })
            {
                foreach (var ch in new[] { 1, 3, 4 })
                {
                    var variant = Assert.Single(contract.Variants, v => v.Mode == "Default" && v.Depth == depth && v.Channels == ch);
                    Assert.Equal(ImageContractAdmission.Allowed, variant.Admission);
                    if (depth == "CV_32F")
                    {
                        Assert.Equal(ImageContractInputValuePolicy.RejectNonFinite, variant.InputValuePolicy);
                        Assert.Equal("IMAGE_NONFINITE_INPUT", variant.FailureCode);
                    }
                }

                var twoCh = Assert.Single(contract.Variants, v => v.Mode == "Default" && v.Depth == depth && v.Channels == 2);
                Assert.Equal(ImageContractAdmission.Rejected, twoCh.Admission);
                Assert.Equal("IMAGE_CHANNELS_UNSUPPORTED", twoCh.FailureCode);
            }

            foreach (var rejectedDepth in new[] { "CV_8S", "CV_16S", "CV_32S", "CV_64F" })
            {
                foreach (var ch in new[] { 1, 2, 3, 4 })
                {
                    var rejected = Assert.Single(contract.Variants, v => v.Mode == "Default" && v.Depth == rejectedDepth && v.Channels == ch);
                    Assert.Equal(ImageContractAdmission.Rejected, rejected.Admission);
                    Assert.Equal("IMAGE_DEPTH_UNSUPPORTED", rejected.FailureCode);
                }
            }
        }
    }

    private static void AssertActive(OperatorParameterConstraintState state)
    {
        Assert.False(state.EffectiveDisabled, $"{state.Constraint.Parameter} should be enabled");
        Assert.True(state.EffectiveVisible, $"{state.Constraint.Parameter} should be visible");
        Assert.False(state.EffectiveIgnored, $"{state.Constraint.Parameter} should not be ignored");
    }

    private static void AssertInactive(OperatorParameterConstraintState state)
    {
        Assert.True(state.EffectiveDisabled, $"{state.Constraint.Parameter} should be disabled");
        Assert.False(state.EffectiveVisible, $"{state.Constraint.Parameter} should be hidden");
        Assert.True(state.EffectiveIgnored, $"{state.Constraint.Parameter} should be ignored");
    }

    private static Dictionary<string, OperatorParameterConstraintState> ResolveStateMap(
        OperatorMetadata metadata,
        IReadOnlyDictionary<string, object?> overrides)
    {
        return OperatorParameterConstraintEvaluator
            .ResolveStates(metadata, overrides)
            .ToDictionary(state => state.Constraint.Parameter, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void TryParseParameters_WhenMinMatchCountBelowEightAndMinInliersOmitted_ShouldClampDefaultMinInliersAndFormatLowScoreReason()
    {
        var op = new Operator("planar-low-min-match", OperatorType.PlanarMatching, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("MinMatchCount", 6));

        Assert.True(PlanarMatchingCore.TryParseParameters(op, out var parsed, out var error), error);
        Assert.Equal(6, parsed.MinMatchCount);
        Assert.Equal(6, parsed.MinInliers);

        var lowScoreReason = PlanarMatchingCore.ResolveTopLevelFailureReason(
            verificationPassed: true,
            score: 0.612,
            scoreThreshold: 0.95,
            candidateFailureReason: string.Empty);
        Assert.Contains("below threshold", lowScoreReason, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("0.612", lowScoreReason, StringComparison.Ordinal);
        Assert.Contains("0.950", lowScoreReason, StringComparison.Ordinal);
    }

    [Fact]
    public void HomographyVerificationHelper_WithMirroredDegenerateOrVanishingHomography_ShouldRejectAndAcceptOrientationPreservingTransforms()
    {
        // 1. Horizontal reflection diag(-1, 1, 1) translated into positive quadrant [120..220] x [40..140]:
        //    Unsigned area == template area (100x100) and all 4 corners lie inside 400x400 image,
        //    but local Jacobian det(J) == -1 and winding orientation is reversed -> MUST reject.
        var horizontalMirror = new double[,]
        {
            { -1.0, 0.0, 220.0 },
            {  0.0, 1.0,  40.0 },
            {  0.0, 0.0,   1.0 }
        };
        var horizontalAccepted = HomographyVerificationHelper.TryValidateHomographyGeometry(
            horizontalMirror,
            templateWidth: 100,
            templateHeight: 100,
            searchWidth: 400,
            searchHeight: 400,
            out _,
            out _,
            out _,
            out _,
            out _,
            out var horizontalQuadValid);
        Assert.False(horizontalAccepted);
        Assert.False(horizontalQuadValid);

        // 2. Vertical reflection diag(1, -1, 1) translated into positive quadrant -> MUST reject.
        var verticalMirror = new double[,]
        {
            { 1.0,  0.0,  40.0 },
            { 0.0, -1.0, 220.0 },
            { 0.0,  0.0,   1.0 }
        };
        var verticalAccepted = HomographyVerificationHelper.TryValidateHomographyGeometry(
            verticalMirror,
            templateWidth: 100,
            templateHeight: 100,
            searchWidth: 400,
            searchHeight: 400,
            out _,
            out _,
            out _,
            out _,
            out _,
            out var verticalQuadValid);
        Assert.False(verticalAccepted);
        Assert.False(verticalQuadValid);

        // 3. Severely collapsed local Jacobian det(J) = 1e-8 <= MinLocalJacobianDeterminant -> MUST reject.
        var collapsed = new double[,]
        {
            { 1e-4, 0.0, 100.0 },
            { 0.0, 1e-4, 100.0 },
            { 0.0,  0.0,   1.0 }
        };
        var collapsedAccepted = HomographyVerificationHelper.TryValidateHomographyGeometry(
            collapsed,
            templateWidth: 100,
            templateHeight: 100,
            searchWidth: 400,
            searchHeight: 400,
            out _,
            out _,
            out _,
            out _,
            out _,
            out var collapsedQuadValid);
        Assert.False(collapsedAccepted);
        Assert.False(collapsedQuadValid);

        // 4. Vanishing line crossing template (w changes sign from +1 at x=0 to -1 at x=100) -> MUST reject.
        var vanishingCross = new double[,]
        {
            {  1.0,  0.0, 100.0 },
            {  0.0,  1.0, 100.0 },
            { -0.02, 0.0,   1.0 }
        };
        var vanishingAccepted = HomographyVerificationHelper.TryValidateHomographyGeometry(
            vanishingCross,
            templateWidth: 100,
            templateHeight: 100,
            searchWidth: 400,
            searchHeight: 400,
            out _,
            out _,
            out _,
            out _,
            out _,
            out var vanishingQuadValid);
        Assert.False(vanishingAccepted);
        Assert.False(vanishingQuadValid);

        // 5. Negated homogeneous scale of a valid translation (-H === H in P^2) -> MUST accept (scale & sign invariant).
        var negatedValidTranslation = new double[,]
        {
            { -1.0,  0.0, -40.0 },
            {  0.0, -1.0, -50.0 },
            {  0.0,  0.0,  -1.0 }
        };
        var negatedAccepted = HomographyVerificationHelper.TryValidateHomographyGeometry(
            negatedValidTranslation,
            templateWidth: 100,
            templateHeight: 100,
            searchWidth: 400,
            searchHeight: 400,
            out var negatedCorners,
            out _,
            out var negatedAreaRatio,
            out var negatedInsideCount,
            out var negatedCenterInside,
            out var negatedQuadValid);
        Assert.True(negatedAccepted);
        Assert.True(negatedQuadValid);
        Assert.Equal(4, negatedCorners.Length);
        Assert.Equal(4, negatedInsideCount);
        Assert.True(negatedCenterInside);
        Assert.Equal(1.0, negatedAreaRatio, 6);

        // 6. Orientation-preserving 30-degree rotation at large physical offset (5000, 5000) -> MUST accept without cancellation error.
        var angle = Math.PI / 6.0;
        var cos = Math.Cos(angle);
        var sin = Math.Sin(angle);
        var rotatedLargeOffset = new double[,]
        {
            { cos, -sin, 5000.0 },
            { sin,  cos, 5000.0 },
            { 0.0,  0.0,    1.0 }
        };
        var rotatedAccepted = HomographyVerificationHelper.TryValidateHomographyGeometry(
            rotatedLargeOffset,
            templateWidth: 100,
            templateHeight: 100,
            searchWidth: 10_000,
            searchHeight: 10_000,
            out _,
            out _,
            out var rotatedAreaRatio,
            out var rotatedInsideCount,
            out var rotatedCenterInside,
            out var rotatedQuadValid);
        Assert.True(rotatedAccepted);
        Assert.True(rotatedQuadValid);
        Assert.Equal(4, rotatedInsideCount);
        Assert.True(rotatedCenterInside);
        Assert.Equal(1.0, rotatedAreaRatio, 6);
    }

    [Fact]
    public void HomographyVerificationHelper_CenterOnlyGate_ShouldRejectReversedWindingQuadrilateral()
    {
        var method = typeof(HomographyVerificationHelper).GetMethod(
            "IsCenterOnlyProjectionAcceptable",
            BindingFlags.Static | BindingFlags.NonPublic);
        Assert.NotNull(method);

        var mirroredCorners = new[]
        {
            new OpenCvSharp.Point2f(220f, 40f),
            new OpenCvSharp.Point2f(120f, 40f),
            new OpenCvSharp.Point2f(120f, 140f),
            new OpenCvSharp.Point2f(220f, 140f)
        };
        var mirroredAccepted = (bool)method!.Invoke(null, new object[] { mirroredCorners, 1.0, 0.9, 0.3 })!;
        Assert.False(mirroredAccepted);

        var orientationPreservingCorners = new[]
        {
            new OpenCvSharp.Point2f(120f, 40f),
            new OpenCvSharp.Point2f(220f, 40f),
            new OpenCvSharp.Point2f(220f, 140f),
            new OpenCvSharp.Point2f(120f, 140f)
        };
        var validAccepted = (bool)method.Invoke(null, new object[] { orientationPreservingCorners, 1.0, 0.9, 0.3 })!;
        Assert.True(validAccepted);
    }
}
