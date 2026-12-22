using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Calibration, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public class FisheyeCalibrationOperatorCoreTests
{
    [Fact]
    public void TryParseParameters_WithDefaults_ShouldSucceed()
    {
        var op = new Operator("FisheyeCalibration", OperatorType.FisheyeCalibration, 0, 0);

        var ok = FisheyeCalibrationOperatorCore.TryParseParameters(op, out var p, out var error);

        ok.Should().BeTrue(error);
        p.PatternType.Should().Be("Chessboard");
        p.BoardWidth.Should().Be(9);
        p.BoardHeight.Should().Be(6);
        p.SquareSize.Should().Be(25.0);
        p.Mode.Should().Be("SingleImage");
        p.DetectorMode.Should().Be("Auto");
        p.OutlierRejectionMode.Should().Be("IterativeMad");
        p.EnableHealthGate.Should().BeFalse();
        p.ImageFolder.Should().BeEmpty();
        p.CalibrationAssetId.Should().BeEmpty();
        p.RecomputeExtrinsic.Should().BeTrue();
        p.CheckConditions.Should().BeTrue();
    }

    [Fact]
    public void TryParseParameters_UnderCommaDecimalCulture_ShouldUseInvariantCulture()
    {
        var originalCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");
            var op = new Operator("FisheyeCalibration", OperatorType.FisheyeCalibration, 0, 0);
            op.AddParameter(TestHelpers.CreateParameter("SquareSize", "12.5", "string"));
            op.AddParameter(TestHelpers.CreateParameter("BoardWidth", "8", "string"));
            op.AddParameter(TestHelpers.CreateParameter("BoardHeight", "5", "string"));
            op.AddParameter(TestHelpers.CreateParameter("EnableHealthGate", "true", "string"));
            op.AddParameter(TestHelpers.CreateParameter("RecomputeExtrinsic", "false", "string"));
            op.AddParameter(TestHelpers.CreateParameter("CheckConditions", "false", "string"));

            var ok = FisheyeCalibrationOperatorCore.TryParseParameters(op, out var p, out var error);

            ok.Should().BeTrue(error);
            p.SquareSize.Should().Be(12.5);
            p.BoardWidth.Should().Be(8);
            p.BoardHeight.Should().Be(5);
            p.EnableHealthGate.Should().BeTrue();
            p.RecomputeExtrinsic.Should().BeFalse();
            p.CheckConditions.Should().BeFalse();
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }
    }

    [Theory]
    [InlineData("PatternType", "InvalidBoard")]
    [InlineData("PatternType", "")]
    [InlineData("Mode", "UnknownMode")]
    [InlineData("DetectorMode", "UnknownDetector")]
    [InlineData("OutlierRejectionMode", "RansacMagic")]
    [InlineData("SquareSize", "NaN")]
    [InlineData("SquareSize", "Infinity")]
    [InlineData("SquareSize", "-Infinity")]
    [InlineData("SquareSize", "1,000")]
    [InlineData("SquareSize", "0")]
    [InlineData("SquareSize", "1000.1")]
    [InlineData("SquareSize", "   ")]
    [InlineData("BoardWidth", "1")]
    [InlineData("BoardWidth", "31")]
    [InlineData("BoardWidth", "")]
    [InlineData("BoardHeight", "1")]
    [InlineData("BoardHeight", "31")]
    [InlineData("EnableHealthGate", "   ")]
    [InlineData("EnableHealthGate", "maybe")]
    [InlineData("RecomputeExtrinsic", "")]
    [InlineData("CheckConditions", "invalid")]
    public void TryParseParameters_WithInvalidValue_ShouldFailWithParamName(string paramName, string invalidValue)
    {
        var op = new Operator("FisheyeCalibration", OperatorType.FisheyeCalibration, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter(paramName, invalidValue, "string"));

        var ok = FisheyeCalibrationOperatorCore.TryParseParameters(op, out _, out var error);

        ok.Should().BeFalse();
        error.Should().Contain(paramName);
    }

    [Fact]
    public void TryParseParameters_WithJsonElements_ShouldParseCorrectly()
    {
        using var doc = JsonDocument.Parse("""
        {
            "PatternType": "AsymmetricCircleGrid",
            "BoardWidth": 4,
            "BoardHeight": 11,
            "SquareSize": 20.5,
            "Mode": "FolderCalibration",
            "DetectorMode": "Classic",
            "OutlierRejectionMode": "SinglePassLegacy",
            "EnableHealthGate": true,
            "ImageFolder": "/tmp/calib",
            "CalibrationAssetId": "asset-01",
            "RecomputeExtrinsic": false,
            "CheckConditions": false
        }
        """);

        var op = new Operator("FisheyeCalibration", OperatorType.FisheyeCalibration, 0, 0);
        foreach (var prop in doc.RootElement.EnumerateObject())
        {
            op.AddParameter(TestHelpers.CreateParameter(prop.Name, prop.Value.Clone()));
        }

        var ok = FisheyeCalibrationOperatorCore.TryParseParameters(op, out var p, out var error);

        ok.Should().BeTrue(error);
        p.PatternType.Should().Be("AsymmetricCircleGrid");
        p.BoardWidth.Should().Be(4);
        p.BoardHeight.Should().Be(11);
        p.SquareSize.Should().Be(20.5);
        p.Mode.Should().Be("FolderCalibration");
        p.DetectorMode.Should().Be("Classic");
        p.OutlierRejectionMode.Should().Be("SinglePassLegacy");
        p.EnableHealthGate.Should().BeTrue();
        p.ImageFolder.Should().Be("/tmp/calib");
        p.CalibrationAssetId.Should().Be("asset-01");
        p.RecomputeExtrinsic.Should().BeFalse();
        p.CheckConditions.Should().BeFalse();
    }

    [Fact]
    public void TryNormalizeInputPorts_ShouldNormalizeCaseVariantAndPreserveUnknownKeys()
    {
        var imgToken = new object();
        var unknownToken = new object();
        var inputs = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["image"] = imgToken,
            ["CustomExtra"] = unknownToken
        };

        var ok = FisheyeCalibrationOperatorCore.TryNormalizeInputPorts(inputs, out var error);

        ok.Should().BeTrue(error);
        inputs.Should().ContainKey("Image");
        inputs["Image"].Should().BeSameAs(imgToken);
        inputs.Should().NotContainKey("image");
        inputs.Should().ContainKey("CustomExtra");
        inputs["CustomExtra"].Should().BeSameAs(unknownToken);
    }

    [Fact]
    public void TryNormalizeInputPorts_WithDuplicateCaseKeys_ShouldFail()
    {
        var inputs = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["Image"] = new object(),
            ["image"] = new object()
        };

        var ok = FisheyeCalibrationOperatorCore.TryNormalizeInputPorts(inputs, out var error);

        ok.Should().BeFalse();
        error.Should().Contain("Image");
    }

    [Fact]
    public void TryNormalizeInputPorts_WithNullInputs_ShouldSucceed()
    {
        FisheyeCalibrationOperatorCore.TryNormalizeInputPorts(null, out var error).Should().BeTrue();
        error.Should().BeEmpty();
    }

    [Fact]
    public void CreateObjectPointCoordinates_ShouldSupportChessboardAndAsymmetricCircleGrid()
    {
        var chess = FisheyeCalibrationOperatorCore.CreateObjectPointCoordinates("Chessboard", 3, 2, 10.0);
        chess.Should().HaveCount(6);
        chess[0].Should().Be((0f, 0f, 0f));
        chess[2].Should().Be((20f, 0f, 0f));
        chess[3].Should().Be((0f, 10f, 0f));

        var asym = FisheyeCalibrationOperatorCore.CreateObjectPointCoordinates("AsymmetricCircleGrid", 3, 2, 10.0);
        asym.Should().HaveCount(6);
        asym[0].Should().Be((0f, 0f, 0f));
        asym[1].Should().Be((20f, 0f, 0f));
        asym[3].Should().Be((10f, 10f, 0f));
    }

    [Fact]
    public void ComputeCalibrationFlags_ShouldComposeExpectedBitmask()
    {
        var flags = FisheyeCalibrationOperatorCore.ComputeCalibrationFlags(
            useIntrinsicGuess: true,
            recomputeExtrinsic: true,
            checkConditions: false,
            fixSkew: true);

        flags.HasFlag(FisheyeCalibrationFlagMask.FixSkew).Should().BeTrue();
        flags.HasFlag(FisheyeCalibrationFlagMask.UseIntrinsicGuess).Should().BeTrue();
        flags.HasFlag(FisheyeCalibrationFlagMask.RecomputeExtrinsic).Should().BeTrue();
        flags.HasFlag(FisheyeCalibrationFlagMask.CheckCond).Should().BeFalse();
    }

    [Fact]
    public void FilterByReprojectionError_ShouldSeparateInliersOutliersAndNonFinite()
    {
        var errors = new[] { 0.10, 0.15, 0.20, 1.50, double.NaN, double.PositiveInfinity };

        var (inliers, outliers, threshold) = FisheyeCalibrationOperatorCore.FilterByReprojectionError(
            errors,
            meanError: 0.20,
            maxErrorThreshold: 0.60,
            thresholdScale: 1.8);

        threshold.Should().Be(0.60);
        inliers.Should().Equal(0, 1, 2);
        outliers.Should().Equal(3, 4, 5);
    }

    [Fact]
    public void BisectLineSegment_ForLargeSpan_ShouldKeepEverySegmentWithinLimit()
    {
        var segments = FisheyeCalibrationOperatorCore.BisectLineSegment(0, 0, 70000, 35000);

        segments.Count.Should().BeGreaterThan(1);
        segments.Should().OnlyContain(s =>
            Math.Abs((long)s.X2 - s.X1) <= FisheyeCalibrationOperatorCore.MaxSafeDrawSpan &&
            Math.Abs((long)s.Y2 - s.Y1) <= FisheyeCalibrationOperatorCore.MaxSafeDrawSpan);
        segments[0].X1.Should().Be(0);
        segments[0].Y1.Should().Be(0);
        segments[^1].X2.Should().Be(70000);
        segments[^1].Y2.Should().Be(35000);
    }

    [Fact]
    public void ImageContractProvider_ShouldDeclareExact28VariantsWithZeroUnknown()
    {
        var provider = new FisheyeCalibrationImageContractProvider();
        var contracts = provider.GetContracts(
            OperatorType.FisheyeCalibration,
            ["Image"],
            OperatorLifecycle.Stable);

        contracts.Should().HaveCount(1);
        var contract = contracts[0];
        contract.InputPort.Should().Be("Image");
        contract.Variants.Should().HaveCount(28);
        contract.Variants.Should().NotContain(v => v.Admission == ImageContractAdmission.Unknown);

        var allowed = contract.Variants.Where(v => v.Admission == ImageContractAdmission.Allowed).ToArray();
        allowed.Should().HaveCount(15);
        allowed.Where(v => v.Depth is "CV_32F" or "CV_64F")
            .Should().OnlyContain(v =>
                v.InputValuePolicy == ImageContractInputValuePolicy.RejectNonFinite &&
                v.FailureCode == "IMAGE_NONFINITE_INPUT");

        var rejected2Ch = contract.Variants.Where(v => v.Admission == ImageContractAdmission.Rejected && v.Channels == 2 && v.Depth is not ("CV_8S" or "CV_32S")).ToArray();
        rejected2Ch.Should().HaveCount(5);
        rejected2Ch.Should().OnlyContain(v => v.FailureCode == "IMAGE_CHANNELS_UNSUPPORTED");

        var rejectedDepth = contract.Variants.Where(v => v.Admission == ImageContractAdmission.Rejected && v.Depth is "CV_8S" or "CV_32S").ToArray();
        rejectedDepth.Should().HaveCount(8);
        rejectedDepth.Should().OnlyContain(v => v.FailureCode == "IMAGE_DEPTH_UNSUPPORTED");
    }
}
