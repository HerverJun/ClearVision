using System.Reflection;
using System.Text.Json;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Infrastructure.Calibration;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Calibration, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public class CameraCalibrationCoreTests
{
    private static readonly string[] ExpectedDepths = ["CV_8U", "CV_8S", "CV_16U", "CV_16S", "CV_32S", "CV_32F", "CV_64F"];
    private static readonly int[] ExpectedChannels = [1, 2, 3, 4];

    [Fact]
    public void TryParseParameters_Defaults_ShouldBeValid()
    {
        var op = CreateOperator();

        var ok = CameraCalibrationCore.TryParseParameters(op, out var p, out var error);

        ok.Should().BeTrue(error);
        error.Should().BeEmpty();
        p.PatternType.Should().Be("Chessboard");
        p.BoardWidth.Should().Be(9);
        p.BoardHeight.Should().Be(6);
        p.SquareSize.Should().Be(25.0);
        p.Mode.Should().Be("SingleImage");
        p.DetectorMode.Should().Be("Auto");
        p.DistortionProfile.Should().Be("Auto");
        p.OutlierRejectionMode.Should().Be("IterativeMad");
        p.EnableHealthGate.Should().BeFalse();
        p.ImageFolder.Should().BeEmpty();
        p.CalibrationAssetId.Should().BeEmpty();
        p.MinValidImages.Should().Be(12);
    }

    [Theory]
    [InlineData("PatternType", "InvalidBoard")]
    [InlineData("Mode", "UnknownMode")]
    [InlineData("DetectorMode", "UnknownDetector")]
    [InlineData("DistortionProfile", "Fisheye16")]
    [InlineData("OutlierRejectionMode", "RansacMagic")]
    public void TryParseParameters_InvalidEnum_ShouldFailWithParamName(string paramName, string invalidValue)
    {
        var op = CreateOperator();
        op.AddParameter(TestHelpers.CreateParameter(paramName, invalidValue, "string"));

        var ok = CameraCalibrationCore.TryParseParameters(op, out _, out var error);

        ok.Should().BeFalse();
        error.Should().Contain(paramName);
    }

    [Theory]
    [InlineData("BoardWidth", 1)]
    [InlineData("BoardWidth", 0)]
    [InlineData("BoardWidth", -3)]
    [InlineData("BoardWidth", 31)]
    [InlineData("BoardHeight", 1)]
    [InlineData("BoardHeight", 31)]
    public void TryParseParameters_InvalidBoardDimensions_ShouldFail(string paramName, int invalidValue)
    {
        var op = CreateOperator();
        op.AddParameter(TestHelpers.CreateParameter(paramName, invalidValue, "int"));

        var ok = CameraCalibrationCore.TryParseParameters(op, out _, out var error);

        ok.Should().BeFalse();
        error.Should().Contain(paramName);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-12.5")]
    [InlineData("1000.01")]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("-Infinity")]
    [InlineData("1,000")]
    [InlineData("   ")]
    [InlineData("abc")]
    public void TryParseParameters_InvalidSquareSizeText_ShouldFail(string invalidValue)
    {
        var op = CreateOperator();
        op.AddParameter(TestHelpers.CreateParameter("SquareSize", invalidValue, "string"));

        var ok = CameraCalibrationCore.TryParseParameters(op, out _, out var error);

        ok.Should().BeFalse();
        error.Should().Contain("SquareSize");
    }

    [Theory]
    [InlineData("   ")]
    [InlineData("yes")]
    [InlineData("1")]
    public void TryParseParameters_InvalidBool_ShouldFail(string invalidBool)
    {
        var op = CreateOperator();
        op.AddParameter(TestHelpers.CreateParameter("EnableHealthGate", invalidBool, "string"));

        var ok = CameraCalibrationCore.TryParseParameters(op, out _, out var error);

        ok.Should().BeFalse();
        error.Should().Contain("EnableHealthGate");
    }

    [Theory]
    [InlineData(2)]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(1001)]
    public void TryParseParameters_InvalidMinValidImages_ShouldFail(int invalidCount)
    {
        var op = CreateOperator();
        op.AddParameter(TestHelpers.CreateParameter("MinValidImages", invalidCount, "int"));

        var ok = CameraCalibrationCore.TryParseParameters(op, out _, out var error);

        ok.Should().BeFalse();
        error.Should().Contain("MinValidImages");
    }

    [Fact]
    public void TryParseParameters_WithJsonElementValues_ShouldParseCorrectly()
    {
        using var doc = JsonDocument.Parse("""
            {
                "PatternType": "AsymmetricCircleGrid",
                "BoardWidth": 4,
                "BoardHeight": 11,
                "SquareSize": 12.5,
                "Mode": "FolderCalibration",
                "EnableHealthGate": true,
                "MinValidImages": 15
            }
            """);
        var op = CreateOperator();
        foreach (var prop in doc.RootElement.EnumerateObject())
        {
            op.AddParameter(TestHelpers.CreateParameter(prop.Name, prop.Value.Clone(), "object"));
        }

        var ok = CameraCalibrationCore.TryParseParameters(op, out var p, out var error);

        ok.Should().BeTrue(error);
        p.PatternType.Should().Be("AsymmetricCircleGrid");
        p.BoardWidth.Should().Be(4);
        p.BoardHeight.Should().Be(11);
        p.SquareSize.Should().Be(12.5);
        p.Mode.Should().Be("FolderCalibration");
        p.EnableHealthGate.Should().BeTrue();
        p.MinValidImages.Should().Be(15);
    }

    [Fact]
    public void TryNormalizeInputPorts_Null_ShouldSucceed()
    {
        CameraCalibrationCore.TryNormalizeInputPorts(null, out var error).Should().BeTrue();
        error.Should().BeEmpty();
    }

    [Fact]
    public void TryNormalizeInputPorts_CaseInsensitive_ShouldNormalizeInPlaceAndPreserveUnknownKeys()
    {
        var sentinel = new object();
        var injected = new object();
        var inputs = new Dictionary<string, object>
        {
            ["image"] = sentinel,
            ["CustomInjectedParam"] = injected
        };

        var ok = CameraCalibrationCore.TryNormalizeInputPorts(inputs, out var error);

        ok.Should().BeTrue(error);
        inputs.Should().ContainKey("Image");
        inputs["Image"].Should().BeSameAs(sentinel);
        inputs.Should().NotContainKey("image");
        inputs.Should().ContainKey("CustomInjectedParam");
        inputs["CustomInjectedParam"].Should().BeSameAs(injected);
    }

    [Fact]
    public void TryNormalizeInputPorts_DuplicateCaseConflict_ShouldFail()
    {
        var inputs = new Dictionary<string, object>
        {
            ["Image"] = new object(),
            ["image"] = new object()
        };

        var ok = CameraCalibrationCore.TryNormalizeInputPorts(inputs, out var error);

        ok.Should().BeFalse();
        error.Should().Contain("Image");
    }

    [Fact]
    public void CreateObjectPoints_ChessboardAndAsymmetricCircleGrid_ShouldMatchExpectedGeometry()
    {
        var chess = CameraCalibrationCore.CreateObjectPoints("Chessboard", 3, 2, 10.0);
        chess.Should().HaveCount(6);
        chess[0].Should().Be(new CalibrationPoint3D(0f, 0f, 0f));
        chess[2].Should().Be(new CalibrationPoint3D(20f, 0f, 0f));
        chess[3].Should().Be(new CalibrationPoint3D(0f, 10f, 0f));
        chess[5].Should().Be(new CalibrationPoint3D(20f, 10f, 0f));

        var asym = CameraCalibrationCore.CreateObjectPoints("AsymmetricCircleGrid", 3, 2, 5.0);
        asym.Should().HaveCount(6);
        asym[0].Should().Be(new CalibrationPoint3D(0f, 0f, 0f));
        asym[1].Should().Be(new CalibrationPoint3D(10f, 0f, 0f));
        asym[2].Should().Be(new CalibrationPoint3D(20f, 0f, 0f));
        asym[3].Should().Be(new CalibrationPoint3D(5f, 5f, 0f));
        asym[4].Should().Be(new CalibrationPoint3D(15f, 5f, 0f));
        asym[5].Should().Be(new CalibrationPoint3D(25f, 5f, 0f));
    }

    [Fact]
    public void CreateObjectPoints_InvalidArgs_ShouldThrow()
    {
        Action badPattern = () => CameraCalibrationCore.CreateObjectPoints("Unknown", 3, 3, 10.0);
        Action badSize = () => CameraCalibrationCore.CreateObjectPoints("Chessboard", 1, 3, 10.0);
        Action badSquare = () => CameraCalibrationCore.CreateObjectPoints("Chessboard", 3, 3, 0.0);

        badPattern.Should().Throw<ArgumentException>();
        badSize.Should().Throw<ArgumentOutOfRangeException>();
        badSquare.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void ComputeReprojectionErrorStats_ShouldHandleNormalEmptyAndNonFinite()
    {
        var empty = CameraCalibrationCore.ComputeReprojectionErrorStats(Array.Empty<double>());
        empty.TotalCount.Should().Be(0);
        empty.MeanError.Should().Be(0.0);

        var normal = CameraCalibrationCore.ComputeReprojectionErrorStats([0.1, 0.2, 0.3, 0.4]);
        normal.FiniteCount.Should().Be(4);
        normal.MeanError.Should().BeApproximately(0.25, 1e-12);
        normal.MaxError.Should().BeApproximately(0.4, 1e-12);
        normal.RmsError.Should().BeApproximately(Math.Sqrt(0.075), 1e-12);

        var nonFinite = CameraCalibrationCore.ComputeReprojectionErrorStats([0.1, double.NaN, 0.2]);
        double.IsInfinity(nonFinite.MeanError).Should().BeTrue();
        nonFinite.FiniteCount.Should().Be(2);
        nonFinite.TotalCount.Should().Be(3);
    }

    [Fact]
    public void OutlierSelection_MadAndLegacy_ShouldRespectMinKeepCount()
    {
        var errors = new[] { 0.12, 0.14, 0.13, 0.15, 0.11, 0.13, 0.14, 0.12, 0.16, 0.13, 0.12, 0.14, 0.85, 3.20 };
        var madDrops = CameraCalibrationCore.SelectMadOutlierIndices(errors, minKeepCount: 12);
        madDrops.Should().BeEquivalentTo([12, 13]);

        var legacyDrops = CameraCalibrationCore.SelectLegacyOutlierIndices(errors, minKeepCount: 12);
        legacyDrops.Should().Contain(13);
        legacyDrops.Count.Should().BeLessThanOrEqualTo(2);
    }

    [Fact]
    public void BisectLineSegment_LargeSpan_ShouldBoundEverySegment()
    {
        var shortSegs = CameraCalibrationCore.BisectLineSegment(10, 20, 100, 200);
        shortSegs.Should().HaveCount(1);

        var longSegs = CameraCalibrationCore.BisectLineSegment(0, 0, 40000, 35000);
        longSegs.Count.Should().BeGreaterThan(1);
        foreach (var seg in longSegs)
        {
            Math.Abs((long)seg.X2 - seg.X1).Should().BeLessThanOrEqualTo(CameraCalibrationCore.LargeCanvasBisectSpan);
            Math.Abs((long)seg.Y2 - seg.Y1).Should().BeLessThanOrEqualTo(CameraCalibrationCore.LargeCanvasBisectSpan);
        }
    }

    [Fact]
    public void ImageContractProvider_ShouldCover28VariantsWithZeroUnknown()
    {
        var provider = new CameraCalibrationImageContractProvider();
        var contracts = provider.GetContracts(
            OperatorType.CameraCalibration,
            [CameraCalibrationCore.ImagePortName],
            OperatorLifecycle.Stable);

        contracts.Should().HaveCount(1);
        var contract = contracts[0];
        contract.InputPort.Should().Be("Image");
        contract.Variants.Should().HaveCount(28);
        contract.Variants.Should().OnlyContain(v => v.Verification != ImageContractVerification.Unknown);

        foreach (var depth in ExpectedDepths)
        {
            foreach (var ch in ExpectedChannels)
            {
                var matches = contract.Variants.Where(v => v.Depth == depth && v.Channels == ch).ToList();
                matches.Should().HaveCount(1, $"Expected exact variant for {depth} C{ch}");
                var v = matches[0];

                var expectedAdmitted = depth is not ("CV_8S" or "CV_32S") && ch != 2;
                if (expectedAdmitted)
                {
                    v.Admission.Should().Be(ImageContractAdmission.Allowed, $"{depth} C{ch} should be allowed");
                    if (depth is "CV_32F" or "CV_64F")
                    {
                        v.InputValuePolicy.Should().Be(ImageContractInputValuePolicy.RejectNonFinite);
                        v.FailureCode.Should().Be("IMAGE_NONFINITE_INPUT");
                    }
                }
                else
                {
                    v.Admission.Should().Be(ImageContractAdmission.Rejected, $"{depth} C{ch} should be rejected");
                    var expectedCode = depth is "CV_8S" or "CV_32S"
                        ? "IMAGE_DEPTH_UNSUPPORTED"
                        : "IMAGE_CHANNELS_UNSUPPORTED";
                    v.FailureCode.Should().Be(expectedCode);
                }
            }
        }
    }

    [Fact]
    public void OperatorMetadata_VersionAndAttributes_ShouldMatchUpgradedContract()
    {
        var opType = typeof(CameraCalibrationOperator);

        var meta = opType.GetCustomAttribute<OperatorMetaAttribute>();
        meta.Should().NotBeNull();
        meta!.Version.Should().Be("1.3.0");

        var contractAttr = opType.GetCustomAttribute<OperatorImageContractProviderAttribute>();
        contractAttr.Should().NotBeNull();
        contractAttr!.ProviderType.Should().Be(typeof(CameraCalibrationImageContractProvider));

        var paramAttrs = opType.GetCustomAttributes<OperatorParamAttribute>().ToList();
        var imageFolderParam = paramAttrs.Single(p => p.Name == "ImageFolder");
        imageFolderParam.IsRequired.Should().BeFalse();

        var assetIdParam = paramAttrs.Single(p => p.Name == "CalibrationAssetId");
        assetIdParam.IsRequired.Should().BeFalse();

        var rules = opType.GetCustomAttributes<OperatorParameterRuleAttribute>().ToList();
        var imageFolderRule = rules.Single(r => r.Parameter == "ImageFolder");
        imageFolderRule.RequiredPolicy.Should().Be(OperatorParameterRequiredPolicy.Optional);
        imageFolderRule.RequiredWhenAll.Should().Contain("Mode==FolderCalibration");
        imageFolderRule.DisabledWhenAll.Should().Contain("Mode!=FolderCalibration");

        var assetIdRule = rules.Single(r => r.Parameter == "CalibrationAssetId");
        assetIdRule.RequiredPolicy.Should().Be(OperatorParameterRequiredPolicy.Optional);
    }

    private static Operator CreateOperator() =>
        new("Calib", OperatorType.CameraCalibration, 0, 0);
}
