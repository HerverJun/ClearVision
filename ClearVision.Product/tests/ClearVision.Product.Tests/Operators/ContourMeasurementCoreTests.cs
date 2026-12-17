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
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Measurement, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public class ContourMeasurementCoreTests
{
    [Fact]
    public void DefaultParameters_ShouldMatchOperatorParamMetadataDefaults()
    {
        var metadata = new OperatorMetadataScanner()
            .Scan()
            .Single(item => item.Type == OperatorType.ContourMeasurement);
        var byName = metadata.Parameters.ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase);

        var op = new Operator("contour-default", OperatorType.ContourMeasurement, 0, 0);
        var ok = ContourMeasurementCore.TryResolveParameters(op, out var resolved, out var error);

        ok.Should().BeTrue(error);
        resolved.Threshold.Should().Be(Convert.ToDouble(byName["Threshold"].DefaultValue, CultureInfo.InvariantCulture));
        resolved.MinArea.Should().Be(Convert.ToInt32(byName["MinArea"].DefaultValue, CultureInfo.InvariantCulture));
        resolved.MaxArea.Should().Be(Convert.ToInt32(byName["MaxArea"].DefaultValue, CultureInfo.InvariantCulture));
        resolved.CanonicalSortBy.Should().Be(byName["SortBy"].DefaultValue?.ToString());
    }

    [Theory]
    [InlineData(-1, 100, false)]
    [InlineData(100, -1, false)]
    [InlineData(500, 100, false)]
    [InlineData(101, 100, false)]
    [InlineData(16.5, 1000, false)]
    [InlineData(10, 99.25, false)]
    [InlineData("16.5", 1000, false)]
    [InlineData("NaN", 1000, false)]
    [InlineData(10, "Infinity", false)]
    [InlineData(0, 0, true)]
    [InlineData(250, 250, true)]
    [InlineData(16.0, 1000.0, true)]
    [InlineData("16.0", "2000.0", true)]
    public void ValidateParameters_MinAndMaxArea_ShouldEnforceOrderedNonNegativeIntegers(
        object minArea,
        object maxArea,
        bool expectedValid)
    {
        var sut = new ContourMeasurementOperator(Substitute.For<ILogger<ContourMeasurementOperator>>());
        var op = new Operator("contour-area-bounds", OperatorType.ContourMeasurement, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), "MinArea", "MinArea", string.Empty, "int", minArea));
        op.AddParameter(new Parameter(Guid.NewGuid(), "MaxArea", "MaxArea", string.Empty, "int", maxArea));

        var result = sut.ValidateParameters(op);

        result.IsValid.Should().Be(expectedValid);
    }

    [Fact]
    public void TryResolveParameters_WithJsonElementIntegralFloats_ShouldAcceptExactIntegersAndRejectFractions()
    {
        using var validDoc = JsonDocument.Parse("""{"min": 16.0, "max": 2048.0, "thresh": 96.5, "sort": "perimeter"}""");
        var validOp = new Operator("contour-json-ok", OperatorType.ContourMeasurement, 0, 0);
        validOp.AddParameter(new Parameter(Guid.NewGuid(), "MinArea", "MinArea", string.Empty, "int", validDoc.RootElement.GetProperty("min")));
        validOp.AddParameter(new Parameter(Guid.NewGuid(), "MaxArea", "MaxArea", string.Empty, "int", validDoc.RootElement.GetProperty("max")));
        validOp.AddParameter(new Parameter(Guid.NewGuid(), "Threshold", "Threshold", string.Empty, "double", validDoc.RootElement.GetProperty("thresh")));
        validOp.AddParameter(new Parameter(Guid.NewGuid(), "SortBy", "SortBy", string.Empty, "enum", validDoc.RootElement.GetProperty("sort")));

        ContourMeasurementCore.TryResolveParameters(validOp, out var resolved, out var error).Should().BeTrue(error);
        resolved.MinArea.Should().Be(16);
        resolved.MaxArea.Should().Be(2048);
        resolved.Threshold.Should().Be(96.5);
        resolved.SortBy.Should().Be(ContourMeasurementSortBy.Perimeter);
        resolved.CanonicalSortBy.Should().Be("Perimeter");

        using var invalidDoc = JsonDocument.Parse("""{"min": 16.25}""");
        var invalidOp = new Operator("contour-json-bad", OperatorType.ContourMeasurement, 0, 0);
        invalidOp.AddParameter(new Parameter(Guid.NewGuid(), "MinArea", "MinArea", string.Empty, "int", invalidDoc.RootElement.GetProperty("min")));

        ContourMeasurementCore.TryResolveParameters(invalidOp, out _, out _).Should().BeFalse();
    }

    [Theory]
    [InlineData("Threshold", -0.1, false)]
    [InlineData("Threshold", 255.1, false)]
    [InlineData("Threshold", "NaN", false)]
    [InlineData("Threshold", "Infinity", false)]
    [InlineData("Threshold", "-Infinity", false)]
    [InlineData("Threshold", "not-a-number", false)]
    [InlineData("Threshold", true, false)]
    [InlineData("Threshold", 0.0, true)]
    [InlineData("Threshold", 255.0, true)]
    [InlineData("SortBy", "area", true)]
    [InlineData("SortBy", "PERIMETER", true)]
    [InlineData("SortBy", "Circularity", false)]
    [InlineData("SortBy", "", false)]
    [InlineData("SortBy", 123, false)]
    public void ValidateParameters_ThresholdAndSortBy_ShouldFailClosedOnInvalidInputs(
        string paramName,
        object rawValue,
        bool expectedValid)
    {
        var op = new Operator("contour-param-check", OperatorType.ContourMeasurement, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), paramName, paramName, string.Empty, "string", rawValue));

        ContourMeasurementCore.ValidateParameters(op).IsValid.Should().Be(expectedValid);

        // Direct non-finite double threshold guard on TryResolveThresholdDomain
        ContourMeasurementCore.TryResolveThresholdDomain(ContourPixelDepthKind.UInt8, double.NaN, 0.0, 255.0, out _, out _).Should().BeFalse();
        ContourMeasurementCore.TryResolveThresholdDomain(ContourPixelDepthKind.UInt8, double.PositiveInfinity, 0.0, 255.0, out _, out _).Should().BeFalse();
    }

    [Fact]
    public void TryResolveParameters_ShouldUseInvariantCultureUnderCommaDecimalLocale()
    {
        var originalCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");

            var validOp = new Operator("contour-de-ok", OperatorType.ContourMeasurement, 0, 0);
            validOp.AddParameter(new Parameter(Guid.NewGuid(), "Threshold", "Threshold", string.Empty, "double", "96.25"));
            validOp.AddParameter(new Parameter(Guid.NewGuid(), "MinArea", "MinArea", string.Empty, "int", "120.0"));
            validOp.AddParameter(new Parameter(Guid.NewGuid(), "MaxArea", "MaxArea", string.Empty, "int", "5000"));

            ContourMeasurementCore.TryResolveParameters(validOp, out var resolved, out var err).Should().BeTrue(err);
            resolved.Threshold.Should().BeApproximately(96.25, 1e-9);
            resolved.MinArea.Should().Be(120);

            var commaDecimalOp = new Operator("contour-de-comma", OperatorType.ContourMeasurement, 0, 0);
            commaDecimalOp.AddParameter(new Parameter(Guid.NewGuid(), "Threshold", "Threshold", string.Empty, "double", "96,25"));
            ContourMeasurementCore.TryResolveParameters(commaDecimalOp, out _, out _).Should().BeFalse();
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }
    }

    [Fact]
    public void DepthInvariance_8U_16U_And_32F_WithMidGrayPlateauAndSpecularSpikes_ShouldYieldIdenticalPx2AreaAndCentroid()
    {
        const int width = 120;
        const int height = 100;
        const double cxTrue = 61.25;
        const double cyTrue = 48.75;
        const double radius = 24.0;
        const double threshold8Bit = 80.0;

        // Build supersampled mid-gray (130/255) circle with anti-aliased boundary + 3 isolated 255 specular spikes
        var buf8U = new double[height, width];
        var buf16U = new double[height, width];
        var buf32FUnit = new double[height, width];
        var buf32FAffine = new double[height, width];

        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var insideSubsamples = 0;
                for (var sy = 0; sy < 8; sy++)
                {
                    var py = y + ((sy + 0.5) / 8.0) - 0.5;
                    for (var sx = 0; sx < 8; sx++)
                    {
                        var px = x + ((sx + 0.5) / 8.0) - 0.5;
                        var dx = px - cxTrue;
                        var dy = py - cyTrue;
                        if ((dx * dx) + (dy * dy) <= radius * radius)
                        {
                            insideSubsamples++;
                        }
                    }
                }

                var coverage = insideSubsamples / 64.0;
                var byteVal = Math.Round(130.0 * coverage);
                buf8U[y, x] = byteVal;
            }
        }

        // Inject 3 off-center specular 255 spikes inside the circle
        buf8U[48, 61] = 255.0;
        buf8U[40, 55] = 255.0;
        buf8U[43, 68] = 255.0;

        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var b = buf8U[y, x];
                buf16U[y, x] = b * 257.0; // 0..65535
                buf32FUnit[y, x] = (float)(b / 255.0); // 0.0..1.0
                buf32FAffine[y, x] = (float)(-25.0 + ((b / 255.0) * 400.0)); // [-25, 375]
            }
        }

        var m8 = MeasureBuffer(buf8U, ContourPixelDepthKind.UInt8, threshold8Bit);
        var m16 = MeasureBuffer(buf16U, ContourPixelDepthKind.UInt16, threshold8Bit);
        var m32Unit = MeasureBuffer(buf32FUnit, ContourPixelDepthKind.Float32, threshold8Bit);
        var m32Affine = MeasureBuffer(buf32FAffine, ContourPixelDepthKind.Float32, threshold8Bit);

        var expectedCircleArea = Math.PI * radius * radius;
        m8.Area.Should().BeApproximately(expectedCircleArea, 35.0);
        m16.Area.Should().BeApproximately(m8.Area, 1e-9);
        m32Unit.Area.Should().BeApproximately(m8.Area, 1e-3);
        m32Affine.Area.Should().BeApproximately(m8.Area, 1e-3);

        m16.WeightedArea.Should().BeApproximately(m8.WeightedArea, 1e-9);
        m32Unit.WeightedArea.Should().BeApproximately(m8.WeightedArea, 1e-3);

        m8.CenterX.Should().BeApproximately(cxTrue, 0.25);
        m8.CenterY.Should().BeApproximately(cyTrue, 0.25);
        m16.CenterX.Should().BeApproximately(m8.CenterX, 1e-9);
        m16.CenterY.Should().BeApproximately(m8.CenterY, 1e-9);
        m32Unit.CenterX.Should().BeApproximately(m8.CenterX, 1e-4);
        m32Unit.CenterY.Should().BeApproximately(m8.CenterY, 1e-4);
        m32Affine.CenterX.Should().BeApproximately(m8.CenterX, 1e-4);
        m32Affine.CenterY.Should().BeApproximately(m8.CenterY, 1e-4);
    }

    [Fact]
    public void FlatConstantForeground_AndZeroContrast_ShouldNeverDivideByZeroOrExplode16UValues()
    {
        var roi = new ContourRoiBounds(10, 20, 30, 20);
        var pixelCount = roi.Width * roi.Height;
        var flat16U = Enumerable.Repeat(65535.0, pixelCount).ToArray();
        var fullMask = Enumerable.Repeat((byte)255, pixelCount).ToArray();
        var rectPolygon = new[]
        {
            new ContourPoint2D(10, 20),
            new ContourPoint2D(39, 20),
            new ContourPoint2D(39, 39),
            new ContourPoint2D(10, 39)
        };
        var (_, m00, m10, m01) = ContourMeasurementCore.ComputePolygonMoments(rectPolygon);

        // Case 1: Flat 16U foreground (65535) with zero background baseline -> weight 1.0/px = 600 px^2 (NOT 65535 * 600!)
        ContourMeasurementCore.TryComputeRobustRoiMetrics(
            flat16U,
            fullMask,
            roi,
            backgroundBaseline: 0.0,
            domainSpan: 65535.0,
            geometricArea: 29.0 * 19.0,
            perimeter: 96.0,
            contourPointCount: 4,
            m00,
            m10,
            m01,
            rectPolygon,
            contourIndex: 0,
            out var itemZeroBg,
            out var err1).Should().BeTrue(err1);

        double.IsFinite(itemZeroBg.Area).Should().BeTrue();
        itemZeroBg.Area.Should().Be(pixelCount);
        itemZeroBg.WeightedArea.Should().Be(pixelCount);
        itemZeroBg.CenterX.Should().BeApproximately(24.5, 1e-6);
        itemZeroBg.CenterY.Should().BeApproximately(29.5, 1e-6);

        // Case 2: Degenerate zero-contrast ROI (p95 == backgroundBaseline == 65535) -> falls back to geometricArea & polygon moment centroid
        ContourMeasurementCore.TryComputeRobustRoiMetrics(
            flat16U,
            fullMask,
            roi,
            backgroundBaseline: 65535.0,
            domainSpan: 0.0,
            geometricArea: 551.0,
            perimeter: 96.0,
            contourPointCount: 4,
            m00,
            m10,
            m01,
            rectPolygon,
            contourIndex: 0,
            out var itemZeroContrast,
            out var err2).Should().BeTrue(err2);

        double.IsFinite(itemZeroContrast.Area).Should().BeTrue();
        itemZeroContrast.Area.Should().Be(551.0);
        double.IsFinite(itemZeroContrast.CenterX).Should().BeTrue();
        double.IsFinite(itemZeroContrast.CenterY).Should().BeTrue();
        itemZeroContrast.CenterX.Should().BeApproximately(24.5, 1e-6);
        itemZeroContrast.CenterY.Should().BeApproximately(29.5, 1e-6);
    }

    [Fact]
    public void CentroidFallback_AndBorderRoiClamping_ShouldHandleMomentsVerticesAndBoxCenterSafely()
    {
        // 1. Out-of-bounds ROI near image edge clamps safely
        var clamped = ContourMeasurementCore.ClampRoiToImage(-12, -5, 30, 25, imageWidth: 40, imageHeight: 30);
        clamped.Should().Be(new ContourRoiBounds(0, 0, 18, 20));

        var roi = new ContourRoiBounds(50, 80, 21, 11);

        // 2. Valid geometric moments (M10/M00, M01/M00)
        var fromMoments = ContourMeasurementCore.ResolveFallbackCentroid(
            geomM00: 100.0,
            geomM10: 5800.0,
            geomM01: 8400.0,
            contourPoints: new[] { new ContourPoint2D(50, 80) },
            roi);
        fromMoments.X.Should().BeApproximately(58.0, 1e-9);
        fromMoments.Y.Should().BeApproximately(84.0, 1e-9);

        // 3. Zero geometric area (collinear line) -> falls back to contour vertex mean
        var collinear = new[]
        {
            new ContourPoint2D(52.0, 85.0),
            new ContourPoint2D(60.0, 85.0),
            new ContourPoint2D(68.0, 85.0)
        };
        var fromVertices = ContourMeasurementCore.ResolveFallbackCentroid(0.0, 0.0, 0.0, collinear, roi);
        fromVertices.X.Should().BeApproximately(60.0, 1e-9);
        fromVertices.Y.Should().BeApproximately(85.0, 1e-9);

        // 4. Zero geometric area and no vertices -> falls back to bounding box center
        var fromBox = ContourMeasurementCore.ResolveFallbackCentroid(0.0, 0.0, 0.0, Array.Empty<ContourPoint2D>(), roi);
        fromBox.X.Should().BeApproximately(60.0, 1e-9);
        fromBox.Y.Should().BeApproximately(85.0, 1e-9);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void NonFinitePixels_ShouldFailClosedInBothThresholdAndRoiMetrics(double nonFiniteValue)
    {
        var buffer = new double[8, 8];
        buffer[3, 4] = nonFiniteValue;

        ContourMeasurementCore.TryThresholdBuffer(
            buffer,
            ContourPixelDepthKind.Float32,
            byteThreshold: 127.0,
            out _,
            out _,
            out var threshErr).Should().BeFalse();
        threshErr.Should().Contain("IMAGE_NONFINITE_INPUT");

        var roiIntensities = new double[16];
        var roiMask = new byte[16];
        roiMask[0] = 255;
        roiIntensities[15] = nonFiniteValue; // Even unmasked pixel inside ROI is checked

        ContourMeasurementCore.TryComputeRobustRoiMetrics(
            roiIntensities,
            roiMask,
            new ContourRoiBounds(0, 0, 4, 4),
            backgroundBaseline: 0.0,
            domainSpan: 1.0,
            geometricArea: 1.0,
            perimeter: 4.0,
            contourPointCount: 4,
            geomM00: 1.0,
            geomM10: 1.0,
            geomM01: 1.0,
            contourPoints: null,
            contourIndex: 0,
            out _,
            out var roiErr).Should().BeFalse();
        roiErr.Should().Contain("IMAGE_NONFINITE_INPUT");
    }

    [Fact]
    public void BuildOutputData_EmptyAndPopulatedPaths_ShouldHaveExactSameKeysAndClrValueTypes()
    {
        var sampleItem = new ContourMeasurementItem(
            Index: 2,
            Area: 1250.5,
            GeometricArea: 1248.0,
            WeightedArea: 1250.5,
            Perimeter: 142.4,
            CenterX: 64.2,
            CenterY: 48.7,
            BoundingRect: new ContourRoiBounds(45, 30, 40, 38),
            Circularity: 0.775,
            Extent: 0.822,
            ContourPointCount: 136,
            EquivalentDiameter: 39.9,
            UncertaintyPx: 0.042);

        var populated = ContourMeasurementCore.BuildOutputData(new[] { sampleItem });
        var empty = ContourMeasurementCore.BuildOutputData(Array.Empty<ContourMeasurementItem>());

        empty.Keys.Should().BeEquivalentTo(populated.Keys);
        foreach (var key in populated.Keys)
        {
            empty[key].Should().NotBeNull($"key '{key}' should not be null when ContourCount == 0");
            empty[key].GetType().Should().Be(populated[key].GetType(), $"key '{key}' must preserve type consistency");
        }

        empty["ContourCount"].Should().Be(0);
        empty["Area"].Should().Be(0.0);
        empty["TotalArea"].Should().Be(0.0);
        empty["Perimeter"].Should().Be(0.0);
        empty["CenterX"].Should().Be(0.0);
        empty["CenterY"].Should().Be(0.0);
        empty["Index"].Should().Be(-1);
        empty["StatusCode"].Should().Be("NoFeature");
        empty["Confidence"].Should().Be(0.0);
        double.IsNaN((double)empty["UncertaintyPx"]).Should().BeTrue();
    }

    [Fact]
    public void FilterAndSortContours_ShouldFilterByInclusiveBoundsAndOrderBySelectedMetric()
    {
        var items = new[]
        {
            new ContourMeasurementItem(0, Area: 50.0, 50.0, 50.0, Perimeter: 40.0, 10, 10, new(0, 0, 10, 5), 0.3, 1.0, 20, 8.0, 0.1),
            new ContourMeasurementItem(1, Area: 400.0, 400.0, 400.0, Perimeter: 180.0, 30, 30, new(10, 10, 80, 5), 0.15, 1.0, 170, 22.5, 0.04),
            new ContourMeasurementItem(2, Area: 900.0, 900.0, 900.0, Perimeter: 120.0, 60, 60, new(45, 45, 30, 30), 0.78, 1.0, 120, 33.8, 0.05),
            new ContourMeasurementItem(3, Area: 5000.0, 5000.0, 5000.0, Perimeter: 300.0, 90, 90, new(50, 50, 80, 70), 0.70, 0.89, 280, 79.8, 0.03)
        };

        var byArea = ContourMeasurementCore.FilterAndSortContours(
            items,
            new ContourMeasurementParameters(127.0, MinArea: 100, MaxArea: 1000, ContourMeasurementSortBy.Area, "Area"));
        byArea.Select(i => i.Index).Should().Equal(2, 1);

        var byPerimeter = ContourMeasurementCore.FilterAndSortContours(
            items,
            new ContourMeasurementParameters(127.0, MinArea: 100, MaxArea: 1000, ContourMeasurementSortBy.Perimeter, "Perimeter"));
        byPerimeter.Select(i => i.Index).Should().Equal(1, 2);
    }

    [Fact]
    public void OperatorMetadata_ShouldDeclareVersion110DependenciesAndImageContracts()
    {
        var opClrType = typeof(ContourMeasurementOperator);
        var meta = opClrType.GetCustomAttribute<OperatorMetaAttribute>(inherit: false);
        meta.Should().NotBeNull();
        meta!.Version.Should().Be("1.1.0");

        var deps = opClrType
            .GetCustomAttributes<OperatorGenerationDependencyAttribute>(inherit: false)
            .Select(attr => attr.DependencyType)
            .ToArray();
        deps.Should().Contain(typeof(ContourMeasurementCore));
        deps.Should().Contain(typeof(OperatorImageDepthHelper));

        var metadata = new OperatorMetadataScanner()
            .Scan()
            .Single(item => item.Type == OperatorType.ContourMeasurement);
        var contract = metadata.ImageInputContracts.Should().ContainSingle(c => c.InputPort == "Image").Subject;
        contract.SupportedDepths.Should().BeEquivalentTo(new[] { "CV_8U", "CV_16U", "CV_32F" });
        contract.SupportedChannels.Should().BeEquivalentTo(new[] { 1, 3, 4 });
        contract.Variants
            .Where(v => v.Admission == ImageContractAdmission.Allowed && v.Depth == "CV_32F")
            .Should()
            .OnlyContain(v => v.InputValuePolicy == ImageContractInputValuePolicy.RejectNonFinite);
    }

    private static ContourMeasurementItem MeasureBuffer(
        double[,] buffer,
        ContourPixelDepthKind depth,
        double threshold8Bit)
    {
        ContourMeasurementCore.TryThresholdBuffer(
            buffer,
            depth,
            threshold8Bit,
            out var mask,
            out var domain,
            out var threshErr).Should().BeTrue(threshErr);

        int rows = mask.GetLength(0), cols = mask.GetLength(1);
        int minX = cols, minY = rows, maxX = -1, maxY = -1, fgCount = 0;
        for (var r = 0; r < rows; r++)
        {
            for (var c = 0; c < cols; c++)
            {
                if (mask[r, c] != 0)
                {
                    if (c < minX) minX = c;
                    if (c > maxX) maxX = c;
                    if (r < minY) minY = r;
                    if (r > maxY) maxY = r;
                    fgCount++;
                }
            }
        }

        fgCount.Should().BeGreaterThan(0);
        var roi = new ContourRoiBounds(minX, minY, maxX - minX + 1, maxY - minY + 1);
        ContourMeasurementCore.TryComputeRobustRoiMetricsFrom2D(
            buffer,
            mask,
            maskIsFullImage: true,
            roi,
            domain.BackgroundBaseline,
            domain.DomainMax - domain.DomainMin,
            geometricArea: fgCount,
            perimeter: 2.0 * Math.PI * 24.0,
            contourPoints: null,
            contourIndex: 0,
            out var item,
            out var metricErr).Should().BeTrue(metricErr);

        return item;
    }
}
