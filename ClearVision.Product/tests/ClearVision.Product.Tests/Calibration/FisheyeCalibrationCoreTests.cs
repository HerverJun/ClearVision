using System.Globalization;
using System.Reflection;
using System.Text.Json;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Calibration;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;

namespace ClearVision.Product.Tests.Calibration;

[TestClassification(TestDomain.Calibration, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public class FisheyeCalibrationCoreTests
{
    [Fact]
    public void ValidateParameters_DefaultAndNewSupportedOptions_ShouldBeValid()
    {
        var defaultOp = new Operator("Fisheye", OperatorType.FisheyeCalibration, 0, 0);
        FisheyeCalibrationCore.ValidateParameters(defaultOp).IsValid.Should().BeTrue();

        var configuredOp = new Operator("Fisheye", OperatorType.FisheyeCalibration, 0, 0);
        configuredOp.AddParameter(CreateParameter("PatternType", "AsymmetricCircleGrid", "string"));
        configuredOp.AddParameter(CreateParameter("BoardWidth", 4, "int"));
        configuredOp.AddParameter(CreateParameter("BoardHeight", 11, "int"));
        configuredOp.AddParameter(CreateParameter("SquareSize", 20.5, "double"));
        configuredOp.AddParameter(CreateParameter("Mode", "FolderCalibration", "string"));
        configuredOp.AddParameter(CreateParameter("DetectorMode", "SectorBasedSB", "string"));
        configuredOp.AddParameter(CreateParameter("OutlierRejectionMode", "IterativeMad", "string"));
        configuredOp.AddParameter(CreateParameter("EnableHealthGate", true, "bool"));

        FisheyeCalibrationCore.ValidateParameters(configuredOp).IsValid.Should().BeTrue();
    }

    [Theory]
    [InlineData("PatternType", "InvalidPattern")]
    [InlineData("Mode", "UnknownMode")]
    [InlineData("DetectorMode", "UnknownDetector")]
    [InlineData("OutlierRejectionMode", "RansacMagic")]
    public void ValidateParameters_WithInvalidEnumOption_ShouldReturnInvalid(string paramName, string invalidValue)
    {
        var op = new Operator("Fisheye", OperatorType.FisheyeCalibration, 0, 0);
        op.AddParameter(CreateParameter(paramName, invalidValue, "string"));

        var result = FisheyeCalibrationCore.ValidateParameters(op);

        result.IsValid.Should().BeFalse();
        result.Errors.Should().Contain(e => e.Contains(paramName, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("BoardWidth", 1)]
    [InlineData("BoardWidth", 31)]
    [InlineData("BoardHeight", 1)]
    [InlineData("BoardHeight", 31)]
    public void ValidateParameters_WithOutOfRangeBoardDimensions_ShouldReturnInvalid(string paramName, int invalidValue)
    {
        var op = new Operator("Fisheye", OperatorType.FisheyeCalibration, 0, 0);
        op.AddParameter(CreateParameter(paramName, invalidValue, "int"));

        FisheyeCalibrationCore.ValidateParameters(op).IsValid.Should().BeFalse();
    }

    [Theory]
    [InlineData("BoardWidth", "not-an-int")]
    [InlineData("BoardWidth", "9.5")]
    [InlineData("BoardHeight", "abc")]
    public void ValidateParameters_WithNonIntegerBoardDimensionString_ShouldReturnInvalid(string paramName, string invalidText)
    {
        var op = new Operator("Fisheye", OperatorType.FisheyeCalibration, 0, 0);
        op.AddParameter(CreateParameter(paramName, invalidText, "string"));

        FisheyeCalibrationCore.ValidateParameters(op).IsValid.Should().BeFalse();
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(-10.0)]
    [InlineData(1000.1)]
    public void ValidateParameters_WithInvalidNumericSquareSize_ShouldReturnInvalid(double invalidValue)
    {
        var op = new Operator("Fisheye", OperatorType.FisheyeCalibration, 0, 0);
        op.AddParameter(CreateParameter("SquareSize", invalidValue, "double"));

        FisheyeCalibrationCore.ValidateParameters(op).IsValid.Should().BeFalse();
    }

    [Theory]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("-Infinity")]
    [InlineData("not-a-number")]
    public void ValidateParameters_WithStringifiedNonFiniteSquareSize_ShouldReturnInvalid(string invalidText)
    {
        var op = new Operator("Fisheye", OperatorType.FisheyeCalibration, 0, 0);
        op.AddParameter(CreateParameter("SquareSize", invalidText, "string"));

        FisheyeCalibrationCore.ValidateParameters(op).IsValid.Should().BeFalse();
    }

    [Fact]
    public void TryReadParams_UnderCommaDecimalCultureAndJsonElement_ShouldUseInvariantCulture()
    {
        var originalCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");

            var op = new Operator("Fisheye", OperatorType.FisheyeCalibration, 0, 0);
            op.AddParameter(CreateParameter("SquareSize", "25.5", "string"));
            using var jsonDoc = JsonDocument.Parse("{\"w\":\"10\",\"h\":7}");
            op.AddParameter(CreateParameter("BoardWidth", jsonDoc.RootElement.GetProperty("w").Clone(), "int"));
            op.AddParameter(CreateParameter("BoardHeight", jsonDoc.RootElement.GetProperty("h").Clone(), "int"));

            FisheyeCalibrationCore.TryReadFiniteDoubleParam(op, "SquareSize", 25.0, out var squareSize).Should().BeTrue();
            squareSize.Should().BeApproximately(25.5, 1e-9);

            FisheyeCalibrationCore.TryReadIntParam(op, "BoardWidth", 9, out var width).Should().BeTrue();
            width.Should().Be(10);

            FisheyeCalibrationCore.TryReadIntParam(op, "BoardHeight", 6, out var height).Should().BeTrue();
            height.Should().Be(7);

            FisheyeCalibrationCore.ValidateParameters(op).IsValid.Should().BeTrue();
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }
    }

    [Fact]
    public void CreateObjectPointCoordinates_ShouldMatchChessboardAndAsymmetricCircleGridGeometry()
    {
        var chess = FisheyeCalibrationCore.CreateObjectPointCoordinates("Chessboard", 3, 2, 10.0);
        chess.Should().Equal(
            (0f, 0f, 0f), (10f, 0f, 0f), (20f, 0f, 0f),
            (0f, 10f, 0f), (10f, 10f, 0f), (20f, 10f, 0f));

        var asym = FisheyeCalibrationCore.CreateObjectPointCoordinates("AsymmetricCircleGrid", 3, 2, 10.0);
        asym.Should().Equal(
            (0f, 0f, 0f), (20f, 0f, 0f), (40f, 0f, 0f),
            (10f, 10f, 0f), (30f, 10f, 0f), (50f, 10f, 0f));
    }

    [Fact]
    public void IsWellConditionedPlanarView_ShouldAcceptValidGridsAndRejectCollapsedOrNonFiniteCorners()
    {
        var validGrid = new List<(float X, float Y)>();
        for (var r = 0; r < 6; r++)
        {
            for (var c = 0; c < 9; c++)
            {
                validGrid.Add((100f + (c * 24f), 80f + (r * 24f)));
            }
        }

        FisheyeCalibrationCore.IsWellConditionedPlanarView(validGrid, 9, 6).Should().BeTrue();

        // Collapsed collinear points (zero quad area)
        var collapsed = validGrid.Select(p => (p.X, 100f)).ToArray();
        FisheyeCalibrationCore.IsWellConditionedPlanarView(collapsed, 9, 6).Should().BeFalse();

        // Duplicate top and bottom rows (self-folded zero area)
        var folded = validGrid.ToArray();
        for (var c = 0; c < 9; c++)
        {
            folded[(5 * 9) + c] = folded[c];
        }

        FisheyeCalibrationCore.IsWellConditionedPlanarView(folded, 9, 6).Should().BeFalse();

        // Non-finite coordinate
        var nonFinite = validGrid.ToArray();
        nonFinite[10] = (float.NaN, 120f);
        FisheyeCalibrationCore.IsWellConditionedPlanarView(nonFinite, 9, 6).Should().BeFalse();
    }

    [Fact]
    public void TryExtractIllConditionedViewIndex_ShouldExtractValidZeroBasedIndexAndRejectOutOfRange()
    {
        const string openCvError =
            "Fisheye calibration failed without fallback: OpenCV(4.11.0) fisheye.cpp:1460: error: (-3:Internal error) CALIB_CHECK_COND - Ill-conditioned matrix for input array 4 in function 'CalibrateExtrinsics'";

        FisheyeCalibrationCore.TryExtractIllConditionedViewIndex(openCvError, sampleCount: 14, out var idx).Should().BeTrue();
        idx.Should().Be(4);

        FisheyeCalibrationCore.TryExtractIllConditionedViewIndex(openCvError, sampleCount: 4, out _).Should().BeFalse();
        FisheyeCalibrationCore.TryExtractIllConditionedViewIndex("unrelated OpenCV error", sampleCount: 14, out _).Should().BeFalse();
    }

    [Fact]
    public void ValidateSolvedIntrinsics_ShouldEnforceFinite3x3MatrixPositiveFocalAnd4KannalaBrandtCoeffs()
    {
        var validK = new[]
        {
            new[] { 800.0, 0.0, 640.0 },
            new[] { 0.0, 800.0, 480.0 },
            new[] { 0.0, 0.0, 1.0 }
        };
        var validD = new[] { -0.05, 0.01, -0.002, 0.0003 };

        FisheyeCalibrationCore.ValidateSolvedIntrinsics(validK, validD, 0.12, 0.25, out var okErr).Should().BeTrue();
        okErr.Should().BeEmpty();

        // 畸变系数个数不为 4（Kannala-Brandt 严格要求 4 维）
        FisheyeCalibrationCore.ValidateSolvedIntrinsics(validK, new[] { -0.05, 0.01, 0.0 }, 0.12, 0.25, out var lenErr).Should().BeFalse();
        lenErr.Should().Contain("4");

        // 焦距非正
        var zeroFx = new[]
        {
            new[] { 0.0, 0.0, 640.0 },
            new[] { 0.0, 800.0, 480.0 },
            new[] { 0.0, 0.0, 1.0 }
        };
        FisheyeCalibrationCore.ValidateSolvedIntrinsics(zeroFx, validD, 0.12, 0.25, out _).Should().BeFalse();

        // 非有限畸变或重投影误差
        FisheyeCalibrationCore.ValidateSolvedIntrinsics(validK, new[] { double.NaN, 0.0, 0.0, 0.0 }, 0.12, 0.25, out _).Should().BeFalse();
        FisheyeCalibrationCore.ValidateSolvedIntrinsics(validK, validD, double.PositiveInfinity, 0.25, out _).Should().BeFalse();
    }

    [Fact]
    public void RunOutlierRejection_IterativeMad_ShouldRejectMultiTierOutliersAcrossRounds()
    {
        // 12 张干净样本 + 2 张离群样本（其中一张在第一轮后才因内参收敛而凸显）
        var samples = Enumerable.Range(1, 14).Select(i => $"view_{i:00}.png").ToList();
        var initialErrors = new[]
        {
            0.08, 0.09, 0.07, 0.08, 0.09, 0.08,
            0.07, 0.08, 0.09, 0.08, 0.07, 0.08,
            4.20, 0.12
        };

        var solveCount = 0;
        var outcome = FisheyeCalibrationCore.RunOutlierRejection(
            samples,
            initialResult: "initial",
            initialViewErrors: initialErrors,
            initialMeanError: initialErrors.Average(),
            outlierRejectionMode: "IterativeMad",
            getSource: s => s,
            trySolve: remaining =>
            {
                solveCount++;
                if (solveCount == 1)
                {
                    var errs = remaining.Select(s => s == "view_14.png" ? 0.95 : 0.08).ToArray();
                    return new FisheyeSolveAttempt<string>(true, "round1", errs, errs.Average(), string.Empty);
                }

                var cleanErrs = remaining.Select(_ => 0.07).ToArray();
                return new FisheyeSolveAttempt<string>(true, "round2", cleanErrs, cleanErrs.Average(), string.Empty);
            });

        outcome.Result.Should().Be("round2");
        outcome.Samples.Should().HaveCount(12);
        outcome.RejectedSources.Should().Equal("view_13.png", "view_14.png");
    }

    [Theory]
    [InlineData("IterativeMad")]
    [InlineData("SinglePassLegacy")]
    public void RunOutlierRejection_WhenRefinementSolveFails_ShouldRollbackWithoutPollutingRejectedSources(string mode)
    {
        var samples = Enumerable.Range(1, 13).Select(i => $"view_{i:00}.png").ToList();
        var initialErrors = new[]
        {
            0.08, 0.09, 0.08, 0.07, 0.08, 0.09,
            0.08, 0.07, 0.08, 0.09, 0.08, 0.07,
            3.50
        };
        var failedRound = 0;

        var outcome = FisheyeCalibrationCore.RunOutlierRejection(
            samples,
            initialResult: "initial",
            initialViewErrors: initialErrors,
            initialMeanError: initialErrors.Average(),
            outlierRejectionMode: mode,
            getSource: s => s,
            trySolve: _ => new FisheyeSolveAttempt<string>(false, "failed", Array.Empty<double>(), 0, "ill-conditioned"),
            onRefinementFailed: (round, _) => failedRound = round);

        failedRound.Should().Be(1);
        outcome.Result.Should().Be("initial");
        outcome.Samples.Should().HaveCount(13);
        outcome.RejectedSources.Should().BeEmpty();
    }

    [Fact]
    public void RunOutlierRejection_SinglePassLegacy_WhenInliersBelowMinimum_ShouldKeepAllAndReportZeroOutliers()
    {
        var samples = Enumerable.Range(1, 12).Select(i => $"view_{i:00}.png").ToList();
        var initialErrors = new[]
        {
            0.08, 0.08, 0.08, 0.08, 0.08, 0.08,
            0.08, 0.08, 0.08, 0.08, 0.08, 2.50
        };
        var solveInvoked = false;

        var outcome = FisheyeCalibrationCore.RunOutlierRejection(
            samples,
            initialResult: "initial",
            initialViewErrors: initialErrors,
            initialMeanError: initialErrors.Average(),
            outlierRejectionMode: "SinglePassLegacy",
            getSource: s => s,
            trySolve: _ =>
            {
                solveInvoked = true;
                return new FisheyeSolveAttempt<string>(true, "unexpected", Array.Empty<double>(), 0, string.Empty);
            });

        solveInvoked.Should().BeFalse();
        outcome.Samples.Should().HaveCount(12);
        outcome.RejectedSources.Should().BeEmpty();
    }

    [Fact]
    public void EvaluateAcceptance_ShouldRespectHealthGateFlag()
    {
        var poorHealth = new CameraCalibrationHealthReport(
            CoverageRatio: 0.3125,
            CornersCovered: 1,
            MaxTiltDeg: 8.0,
            MeanTiltDeg: 5.0,
            HasSufficientCornerCoverage: false,
            HasSufficientTiltDiversity: false,
            HealthPassed: false,
            Warnings: new[] { "poor coverage" });

        var (reprojOff, acceptedOff) = FisheyeCalibrationCore.EvaluateAcceptance(14, 0.18, 0.42, enableHealthGate: false, poorHealth);
        reprojOff.Should().BeTrue();
        acceptedOff.Should().BeTrue();

        var (reprojOn, acceptedOn) = FisheyeCalibrationCore.EvaluateAcceptance(14, 0.18, 0.42, enableHealthGate: true, poorHealth);
        reprojOn.Should().BeTrue();
        acceptedOn.Should().BeFalse();
    }

    [Fact]
    public void FisheyeCalibrationOperator_MetadataAttributes_ShouldDeclareGenerationDependenciesAndParameterRules()
    {
        var type = typeof(FisheyeCalibrationOperator);

        var deps = type.GetCustomAttributes<OperatorGenerationDependencyAttribute>()
            .Select(a => a.DependencyType)
            .ToArray();
        deps.Should().Contain(typeof(CameraCalibrationHealthEvaluator));
        deps.Should().Contain(typeof(FisheyeCalibrationCore));

        var rules = type.GetCustomAttributes<OperatorParameterRuleAttribute>()
            .ToDictionary(r => r.Parameter, StringComparer.OrdinalIgnoreCase);

        rules.Should().ContainKeys(
            "DetectorMode",
            "OutlierRejectionMode",
            "EnableHealthGate",
            "ImageFolder",
            "RecomputeExtrinsic",
            "CheckConditions");

        rules["DetectorMode"].DisabledWhenAll.Should().Equal("PatternType!=Chessboard");
        rules["OutlierRejectionMode"].DisabledWhenAll.Should().Equal("Mode!=FolderCalibration");
        rules["EnableHealthGate"].DisabledWhenAll.Should().Equal("Mode!=FolderCalibration");
        rules["ImageFolder"].DisabledWhenAll.Should().Equal("Mode!=FolderCalibration");
        rules["RecomputeExtrinsic"].DisabledWhenAll.Should().Equal("Mode!=FolderCalibration");
        rules["CheckConditions"].DisabledWhenAll.Should().Equal("Mode!=FolderCalibration");
    }

    private static Parameter CreateParameter(string name, object value, string dataType)
    {
        return new Parameter(Guid.NewGuid(), name, name, string.Empty, dataType, value);
    }
}
