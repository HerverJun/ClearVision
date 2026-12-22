using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Calibration, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public class StereoCalibrationCoreTests
{
    [Fact]
    public void TryParseParameters_WithDefaults_ShouldSucceed()
    {
        var op = new Operator("StereoCalibration", OperatorType.StereoCalibration, 0, 0);

        var ok = StereoCalibrationCore.TryParseParameters(op, out var p, out var error);

        ok.Should().BeTrue();
        error.Should().BeEmpty();
        p.PatternType.Should().Be("Chessboard");
        p.BoardWidth.Should().Be(9);
        p.BoardHeight.Should().Be(6);
        p.SquareSize.Should().Be(25.0);
        p.Mode.Should().Be("SinglePair");
        p.MinValidPairs.Should().Be(12);
        p.ZeroDisparity.Should().BeFalse();
        p.Alpha.Should().Be(0.0);
    }

    [Theory]
    [InlineData("SquareSize", "NaN")]
    [InlineData("SquareSize", "Infinity")]
    [InlineData("SquareSize", "-Infinity")]
    [InlineData("SquareSize", "1,000")]
    [InlineData("SquareSize", "0.05")]
    [InlineData("SquareSize", "1000.1")]
    [InlineData("Alpha", "NaN")]
    [InlineData("Alpha", "1.5")]
    [InlineData("Alpha", "-1.1")]
    [InlineData("Alpha", "0,5")]
    [InlineData("BoardWidth", "1")]
    [InlineData("BoardWidth", "31")]
    [InlineData("BoardWidth", "9.5")]
    [InlineData("BoardWidth", "1,0")]
    [InlineData("BoardHeight", "1")]
    [InlineData("BoardHeight", "31")]
    [InlineData("MinValidPairs", "2")]
    [InlineData("MinValidPairs", "101")]
    [InlineData("ZeroDisparity", "")]
    [InlineData("ZeroDisparity", "   ")]
    [InlineData("ZeroDisparity", "yes")]
    [InlineData("PatternType", "InvalidPattern")]
    [InlineData("Mode", "UnknownMode")]
    public void TryParseParameters_WithInvalidValue_ShouldFail(string name, string rawValue)
    {
        var op = new Operator("StereoCalibration", OperatorType.StereoCalibration, 0, 0);
        op.Parameters.Add(TestHelpers.CreateParameter(name, rawValue, "string"));

        var ok = StereoCalibrationCore.TryParseParameters(op, out _, out var error);

        ok.Should().BeFalse();
        error.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void TryParseParameters_WithDuplicateParameter_ShouldFail()
    {
        var op = new Operator("StereoCalibration", OperatorType.StereoCalibration, 0, 0);
        op.Parameters.Add(TestHelpers.CreateParameter("BoardWidth", 9, "int"));
        op.Parameters.Add(TestHelpers.CreateParameter("boardwidth", 8, "int"));

        var ok = StereoCalibrationCore.TryParseParameters(op, out _, out var error);

        ok.Should().BeFalse();
        error.Should().Contain("Duplicate");
    }

    [Fact]
    public void TryNormalizeInputPorts_WithCaseVariants_ShouldNormalizeAndPreserveExtras()
    {
        var extra = new object();
        var left = new object();
        var right = new object();
        var inputs = new Dictionary<string, object>
        {
            ["leftimage"] = left,
            ["RIGHTIMAGE"] = right,
            ["CustomExtra"] = extra
        };

        var ok = StereoCalibrationCore.TryNormalizeInputPorts(inputs, out var error);

        ok.Should().BeTrue();
        error.Should().BeEmpty();
        inputs.Should().ContainKey("LeftImage");
        inputs["LeftImage"].Should().BeSameAs(left);
        inputs.Should().ContainKey("RightImage");
        inputs["RightImage"].Should().BeSameAs(right);
        inputs.Should().ContainKey("CustomExtra");
        inputs["CustomExtra"].Should().BeSameAs(extra);
        inputs.Should().NotContainKey("leftimage");
        inputs.Should().NotContainKey("RIGHTIMAGE");
    }

    [Theory]
    [InlineData("LeftImage", "leftimage")]
    [InlineData("RightImage", "rightImage")]
    public void TryNormalizeInputPorts_WithDuplicateCaseKeys_ShouldFail(string k1, string k2)
    {
        var inputs = new Dictionary<string, object>
        {
            [k1] = new object(),
            [k2] = new object()
        };

        var ok = StereoCalibrationCore.TryNormalizeInputPorts(inputs, out var error);

        ok.Should().BeFalse();
        error.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void CreateObjectPoints_ShouldGenerateExpectedRowMajorGrid()
    {
        var pts = StereoCalibrationCore.CreateObjectPoints(3, 2, 10.0);

        pts.Should().HaveCount(6);
        pts[0].Should().Be(new StereoPoint3F(0f, 0f, 0f));
        pts[2].Should().Be(new StereoPoint3F(20f, 0f, 0f));
        pts[3].Should().Be(new StereoPoint3F(0f, 10f, 0f));
        pts[5].Should().Be(new StereoPoint3F(20f, 10f, 0f));
    }

    [Fact]
    public void TryCreateStereoFilePairs_WithValidSideTokens_ShouldPairStably()
    {
        var left = new[] { "/l/img_002_left.png", "/l/img_001_cam0.png" };
        var right = new[] { "/r/img_001_cam1.png", "/r/img_002_right.png" };

        var ok = StereoCalibrationCore.TryCreateStereoFilePairs(left, right, out var pairs, out var error);

        ok.Should().BeTrue();
        error.Should().BeEmpty();
        pairs.Should().HaveCount(2);
        pairs[0].StableKey.Should().Be("img_001");
        pairs[1].StableKey.Should().Be("img_002");
    }

    [Fact]
    public void TryCreateStereoFilePairs_WithDuplicateStableKey_ShouldFail()
    {
        var left = new[] { "/l/img_001_left.png", "/l/img_001_cam0.png" };
        var right = new[] { "/r/img_001_right.png" };

        var ok = StereoCalibrationCore.TryCreateStereoFilePairs(left, right, out _, out var error);

        ok.Should().BeFalse();
        error.Should().Contain("duplicate");
    }

    [Theory]
    [InlineData(-1.0, "DefaultScaling")]
    [InlineData(0.0, "CropToValidPixels")]
    [InlineData(0.5, "BalancedCropAndPreserve")]
    [InlineData(1.0, "PreserveAllPixels")]
    public void DescribeAlphaPolicy_ShouldMatchExpectedLabel(double alpha, string expected)
    {
        StereoCalibrationCore.TryValidateAlphaPolicy(alpha, out _).Should().BeTrue();
        StereoCalibrationCore.DescribeAlphaPolicy(alpha).Should().Be(expected);
    }

    [Fact]
    public void EvaluateStereoCalibrationQuality_WhenAllThresholdsPass_ShouldAccept()
    {
        var keys = Enumerable.Range(1, 12).Select(i => $"p_{i:00}").ToArray();
        var errors = Enumerable.Repeat(0.20, 12).ToArray();

        var q = StereoCalibrationCore.EvaluateStereoCalibrationQuality(
            "Chessboard", 9, 6, 25.0, 12, 12, 12,
            0.22, 0.20, 0.20, 0.30, errors, errors, keys, Array.Empty<string>());

        q.Accepted.Should().BeTrue();
        q.Diagnostics.Should().Contain("Quality gate passed.");
    }

    [Fact]
    public void EvaluateStereoCalibrationQuality_WithNonFiniteMetric_ShouldReject()
    {
        var keys = Enumerable.Range(1, 12).Select(i => $"p_{i:00}").ToArray();
        var errors = Enumerable.Repeat(0.20, 12).ToArray();

        var q = StereoCalibrationCore.EvaluateStereoCalibrationQuality(
            "Chessboard", 9, 6, 25.0, 12, 12, 12,
            double.NaN, 0.20, 0.20, 0.30, errors, errors, keys, Array.Empty<string>());

        q.Accepted.Should().BeFalse();
    }

    [Fact]
    public void BisectLineSegment_ForWideStereoCanvas_ShouldSplitWithinMaxSpan()
    {
        var segments = StereoCalibrationCore.BisectLineSegment(0, 100, 40000, 100);

        segments.Count.Should().BeGreaterThan(1);
        segments.First().X1.Should().Be(0);
        segments.Last().X2.Should().Be(40000);
        for (var i = 0; i < segments.Count; i++)
        {
            Math.Abs((long)segments[i].X2 - segments[i].X1).Should().BeLessThanOrEqualTo(StereoCalibrationCore.LargeCanvasBisectSpan);
            Math.Abs((long)segments[i].Y2 - segments[i].Y1).Should().BeLessThanOrEqualTo(StereoCalibrationCore.LargeCanvasBisectSpan);
            if (i > 0)
            {
                segments[i].X1.Should().Be(segments[i - 1].X2);
                segments[i].Y1.Should().Be(segments[i - 1].Y2);
            }
        }
    }

    [Fact]
    public void StereoCalibrationImageContractProvider_ShouldExpose56ExactVariantsAcrossBothPorts()
    {
        var provider = new StereoCalibrationImageContractProvider();
        var contracts = provider.GetContracts(
            OperatorType.StereoCalibration,
            Array.Empty<string>(),
            OperatorLifecycle.Stable);

        contracts.Should().HaveCount(2);
        contracts.Select(c => c.InputPort).Should().Equal("LeftImage", "RightImage");

        var totalVariants = 0;
        foreach (var contract in contracts)
        {
            contract.Variants.Should().HaveCount(28);
            totalVariants += contract.Variants.Count;
            contract.Variants.Should().NotContain(v => v.Verification == ImageContractVerification.Unknown);

            var allowed = contract.Variants.Where(v => v.Admission == ImageContractAdmission.Allowed).ToArray();
            allowed.Should().HaveCount(15);
            allowed.Where(v => v.Depth is "CV_32F" or "CV_64F")
                .Should().OnlyContain(v =>
                    v.InputValuePolicy == ImageContractInputValuePolicy.RejectNonFinite &&
                    v.FailureCode == "IMAGE_NONFINITE_INPUT");

            var rejected2Ch = contract.Variants.Where(v => v.Admission == ImageContractAdmission.Rejected && v.Channels == 2 && v.Depth is not ("CV_8S" or "CV_32S")).ToArray();
            rejected2Ch.Should().HaveCount(5);
            rejected2Ch.Should().OnlyContain(v => v.FailureCode == "IMAGE_CHANNELS_UNSUPPORTED");

            var rejectedDepths = contract.Variants.Where(v => v.Admission == ImageContractAdmission.Rejected && v.Depth is "CV_8S" or "CV_32S").ToArray();
            rejectedDepths.Should().HaveCount(8);
            rejectedDepths.Should().OnlyContain(v => v.FailureCode == "IMAGE_DEPTH_UNSUPPORTED");
        }

        totalVariants.Should().Be(56);
    }

    [Fact]
    public void EvaluateStereoCalibrationQuality_WithMixedNaNPerViewErrors_ShouldRejectAndPrioritizeNonFiniteOutliers()
    {
        var pairKeys = Enumerable.Range(1, 12).Select(i => $"pair_{i:D2}").ToArray();
        var leftErrors = Enumerable.Repeat(1.5, 11).Append(double.NaN).ToArray();
        var rightErrors = Enumerable.Repeat(0.2, 12).ToArray();

        var quality = StereoCalibrationCore.EvaluateStereoCalibrationQuality(
            "Chessboard",
            9,
            6,
            25.0,
            validPairs: 12,
            totalPairs: 12,
            minValidPairs: 12,
            stereoMeanError: 0.25,
            leftMeanError: 0.20,
            rightMeanError: 0.20,
            epipolarError: 0.15,
            leftPerViewErrors: leftErrors,
            rightPerViewErrors: rightErrors,
            pairKeys: pairKeys,
            failedPairKeys: Array.Empty<string>());

        quality.Accepted.Should().BeFalse();
        double.IsPositiveInfinity(quality.MaxError).Should().BeTrue();
        quality.Diagnostics.Should().Contain(d => d.StartsWith("Per-view outliers:", StringComparison.Ordinal) && d.Contains("pair_12=", StringComparison.Ordinal));
    }
}
