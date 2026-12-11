using ClearVision.Product.Infrastructure.Calibration;
using FluentAssertions;

namespace ClearVision.Product.Tests.Calibration;

[TestClassification(TestDomain.Calibration, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public class CameraCalibrationHealthEvaluatorTests
{
    [Fact]
    public void SelectOutlierIndicesByMad_WithMultiTierOutliers_ShouldRejectAllOutliersWithoutMasking()
    {
        // 15 张正常视图 (~0.06-0.09 px) + 3 级脏图 (5.2 px, 1.1 px, 0.85 px)
        var errors = new[]
        {
            0.06, 0.07, 5.20, 0.08, 0.07,
            0.06, 0.09, 1.10, 0.07, 0.08,
            0.06, 0.07, 0.08, 0.85, 0.07,
            0.08, 0.06, 0.09
        };

        var rejected = CameraCalibrationHealthEvaluator.SelectOutlierIndicesByMad(errors, minKeepCount: 12);

        rejected.Should().BeEquivalentTo(new[] { 2, 7, 13 });
    }

    [Fact]
    public void SelectOutlierIndicesByMad_WhenOutliersExceedDropQuota_ShouldDropWorstFirstAndRespectMinKeep()
    {
        var errors = new[]
        {
            0.05, 0.05, 0.06, 0.05, 0.06, 0.05,
            0.06, 0.05, 0.06, 0.05, 0.06, 0.05,
            0.80, 2.50, 1.40
        };

        // 总数 15，minKeepCount = 13 => 最多只能剔除 2 张，应优先剔除 2.50(13) 和 1.40(14)
        var rejected = CameraCalibrationHealthEvaluator.SelectOutlierIndicesByMad(errors, minKeepCount: 13);

        rejected.Should().BeEquivalentTo(new[] { 13, 14 });
    }

    [Fact]
    public void SelectOutlierIndicesByMad_WhenMadIsZero_ShouldNotFalseRejectCleanViewsAndStillDropNonFinite()
    {
        var errors = new[]
        {
            0.08, 0.08, 0.08, 0.08, 0.08, 0.08,
            0.08, 0.08, 0.08, 0.08, 0.08, 0.08,
            double.NaN, 0.95
        };

        var rejected = CameraCalibrationHealthEvaluator.SelectOutlierIndicesByMad(errors, minKeepCount: 12);

        rejected.Should().BeEquivalentTo(new[] { 12, 13 });
    }

    [Fact]
    public void SelectOutlierIndicesByMad_AllCleanViews_ShouldReturnEmpty()
    {
        var errors = Enumerable.Range(0, 14).Select(i => 0.05 + (i % 3) * 0.01).ToArray();

        var rejected = CameraCalibrationHealthEvaluator.SelectOutlierIndicesByMad(errors, minKeepCount: 12);

        rejected.Should().BeEmpty();
    }

    [Theory]
    [InlineData(0.0, 0.0, 0.0, 0.0)]
    [InlineData(0.0, 0.0, 0.75, 0.0)] // 纯绕光轴 Z 旋转不应产生倾角
    [InlineData(Math.PI / 6.0, 0.0, 0.0, 30.0)] // 绕 X 轴倾斜 30 度
    [InlineData(0.0, -Math.PI / 9.0, 0.0, 20.0)] // 绕 Y 轴倾斜 20 度
    public void ComputeTiltAngleDegreesFromRodrigues_ShouldMatchAnalyticalAngle(
        double rx,
        double ry,
        double rz,
        double expectedDeg)
    {
        var angle = CameraCalibrationHealthEvaluator.ComputeTiltAngleDegreesFromRodrigues(rx, ry, rz);

        angle.Should().BeApproximately(expectedDeg, 1e-6);
    }

    [Fact]
    public void EvaluateHealth_FullFovAndTiltedPoses_ShouldPassHealthGateAndIgnoreNonFinitePoses()
    {
        // 构造覆盖全部 16 个 4x4 网格的角点
        var allCellCenters = new List<(float X, float Y)>();
        for (var r = 0; r < 4; r++)
        {
            for (var c = 0; c < 4; c++)
            {
                allCellCenters.Add(((c + 0.5f) * 320f, (r + 0.5f) * 240f));
            }
        }

        var views = new List<IReadOnlyList<(float X, float Y)>> { allCellCenters };
        var rvecs = new[]
        {
            (Math.PI / 6.0, 0.0, 0.0), // 30 deg
            (Math.PI / 9.0, 0.0, 0.0), // 20 deg
            (double.NaN, 0.0, 0.0)     // 非有限向量应跳过，不稀释平均倾角
        };

        var report = CameraCalibrationHealthEvaluator.EvaluateHealth(views, rvecs, 1280, 960);

        report.CoverageRatio.Should().BeApproximately(1.0, 1e-6);
        report.CornersCovered.Should().Be(4);
        report.MaxTiltDeg.Should().BeApproximately(30.0, 1e-6);
        report.MeanTiltDeg.Should().BeApproximately(25.0, 1e-6);
        report.HealthPassed.Should().BeTrue();
        report.Warnings.Should().BeEmpty();
    }

    [Fact]
    public void EvaluateHealth_CenteredLowTiltViews_ShouldFailAndEmitActionableWarnings()
    {
        // 仅覆盖画面中央区域（4x4 中间的 4 格）且倾角 < 6 度
        var centeredPts = new (float X, float Y)[]
        {
            (500f, 380f), (760f, 380f),
            (500f, 580f), (760f, 580f)
        };
        var views = new List<IReadOnlyList<(float X, float Y)>> { centeredPts };
        var rvecs = new[] { (0.08, -0.04, 0.02), (-0.05, 0.06, 0.01) };

        var report = CameraCalibrationHealthEvaluator.EvaluateHealth(views, rvecs, 1280, 960);

        report.CoverageRatio.Should().BeApproximately(0.25, 1e-6);
        report.CornersCovered.Should().Be(0);
        report.MaxTiltDeg.Should().BeLessThan(10.0);
        report.HasSufficientCornerCoverage.Should().BeFalse();
        report.HasSufficientTiltDiversity.Should().BeFalse();
        report.HealthPassed.Should().BeFalse();
        report.Warnings.Should().HaveCount(3);
    }

    [Fact]
    public void ResolveEffectiveDistortionProfile_AutoMode_ShouldDowngradeToFixK3WhenCoverageIsPoor()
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
        var goodHealth = new CameraCalibrationHealthReport(
            CoverageRatio: 0.9375,
            CornersCovered: 4,
            MaxTiltDeg: 28.0,
            MeanTiltDeg: 18.0,
            HasSufficientCornerCoverage: true,
            HasSufficientTiltDiversity: true,
            HealthPassed: true,
            Warnings: Array.Empty<string>());

        CameraCalibrationHealthEvaluator.ResolveEffectiveDistortionProfile("Auto", poorHealth)
            .Should().Be("Standard4_FixK3");
        CameraCalibrationHealthEvaluator.ResolveEffectiveDistortionProfile("Auto", goodHealth)
            .Should().Be("Standard5");
        CameraCalibrationHealthEvaluator.ResolveEffectiveDistortionProfile("Rational8", poorHealth)
            .Should().Be("Rational8");
        CameraCalibrationHealthEvaluator.ResolveEffectiveDistortionProfile("Standard5", poorHealth)
            .Should().Be("Standard5");
    }

    [Fact]
    public void NormalizeDistortionCoefficients_ShouldTrimOpenCvPaddedVectorsToContractLengths()
    {
        // OpenCV CALIB_RATIONAL_MODEL 默认返回 14 维向量（后 6 维为未启用薄棱镜与倾斜传感器零填充）
        var raw14 = new[] { -0.21, 0.08, 0.001, -0.002, -0.03, 0.11, 0.04, -0.01, 0, 0, 0, 0, 0, 0 };
        var rational8 = CameraCalibrationHealthEvaluator.NormalizeDistortionCoefficients(raw14, "Rational8");
        rational8.Should().Equal(-0.21, 0.08, 0.001, -0.002, -0.03, 0.11, 0.04, -0.01);

        var raw5 = new[] { -0.15, 0.05, 0.001, -0.001, 0.09 };
        var fixK3 = CameraCalibrationHealthEvaluator.NormalizeDistortionCoefficients(raw5, "Standard4_FixK3");
        fixK3.Should().Equal(-0.15, 0.05, 0.001, -0.001, 0.0);

        var std5 = CameraCalibrationHealthEvaluator.NormalizeDistortionCoefficients(raw5, "Standard5");
        std5.Should().Equal(-0.15, 0.05, 0.001, -0.001, 0.09);

        CameraCalibrationHealthEvaluator.NormalizeDistortionCoefficients(null, "Standard5")
            .Should().BeEmpty();
    }

    [Theory]
    [InlineData(12.0f, 3)]  // 小格距：clamp 到下限 3，避免跨格拉偏
    [InlineData(40.0f, 9)]  // 中等格距：40 * 0.22 = 8.8 -> 9
    [InlineData(120.0f, 15)] // 大格距：clamp 到上限 15
    public void ComputeAdaptiveSubPixWindowRadius_ShouldScaleWithBoardSpacing(float spacingPx, int expectedRadius)
    {
        const int bw = 5;
        const int bh = 4;
        var corners = new (float X, float Y)[bw * bh];
        for (var y = 0; y < bh; y++)
        {
            for (var x = 0; x < bw; x++)
            {
                corners[y * bw + x] = (100f + x * spacingPx, 100f + y * spacingPx);
            }
        }

        var radius = CameraCalibrationHealthEvaluator.ComputeAdaptiveSubPixWindowRadius(corners, bw, bh);

        radius.Should().Be(expectedRadius);
    }

    [Fact]
    public void ComputeAdaptiveSubPixWindowRadius_WithInvalidCount_ShouldReturnDefault()
    {
        var radius = CameraCalibrationHealthEvaluator.ComputeAdaptiveSubPixWindowRadius(
            new[] { (0f, 0f), (10f, 0f) },
            boardWidth: 9,
            boardHeight: 6);

        radius.Should().Be(CameraCalibrationHealthEvaluator.DefaultSubPixWindowRadius);
    }
}
