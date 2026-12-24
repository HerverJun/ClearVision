using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using Microsoft.Extensions.Logging;
using NSubstitute;
using OpenCvSharp;
using Xunit;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Matching, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public class RoiTransformOperatorTests
{
    private readonly RoiTransformOperator _roiOperator;
    private readonly CaliperToolOperator _caliper;

    public RoiTransformOperatorTests()
    {
        _roiOperator = new RoiTransformOperator(Substitute.For<ILogger<RoiTransformOperator>>());
        _caliper = new CaliperToolOperator(Substitute.For<ILogger<CaliperToolOperator>>());
    }

    [Fact]
    public void OperatorType_ShouldBeRoiTransform()
    {
        Assert.Equal(OperatorType.RoiTransform, _roiOperator.OperatorType);
    }

    [Fact]
    public async Task ExecuteAsync_ShouldTrackRoi_And_EnableCaliperPairs_WithSubpixelAccuracy()
    {
        // Base "reference" block at integer coordinates.
        var baseBlock = new Rect(90, 60, 40, 100);
        var baseRoi = new Rect(60, 80, 100, 60); // Center = (110,110), crosses the block's vertical edges.

        const int width = 300;
        const int height = 220;

        using var baseImage = new Mat(height, width, MatType.CV_8UC1, Scalar.Black);
        Cv2.Rectangle(baseImage, baseBlock, Scalar.White, -1);

        // Apply subpixel translation to simulate the "current frame" where the part moved.
        const double dx = 55.25;
        const double dy = -18.75;
        var matchCenterX = (baseRoi.X + baseRoi.Width / 2.0) + dx;
        var matchCenterY = (baseRoi.Y + baseRoi.Height / 2.0) + dy;

        using var moved = new Mat();
        using (var m = new Mat(2, 3, MatType.CV_64FC1))
        {
            m.Set(0, 0, 1.0);
            m.Set(0, 1, 0.0);
            m.Set(0, 2, dx);
            m.Set(1, 0, 0.0);
            m.Set(1, 1, 1.0);
            m.Set(1, 2, dy);
            Cv2.WarpAffine(baseImage, moved, m, new Size(width, height), InterpolationFlags.Linear, BorderTypes.Constant, Scalar.Black);
        }

        var roiOp = CreateRoiOperator(new Dictionary<string, object>
        {
            { "MatchIndex", 0 }
        });

        var roiInputs = new Dictionary<string, object>
        {
            ["BaseRoi"] = new Dictionary<string, object>
            {
                ["X"] = baseRoi.X,
                ["Y"] = baseRoi.Y,
                ["Width"] = baseRoi.Width,
                ["Height"] = baseRoi.Height
            },
            ["Matches"] = new[]
            {
                new Dictionary<string, object>
                {
                    ["CenterX"] = matchCenterX,
                    ["CenterY"] = matchCenterY,
                    ["Angle"] = 0.0,
                    ["Scale"] = 1.0,
                    ["Score"] = 0.99
                }
            }
        };

        var roiResult = await _roiOperator.ExecuteAsync(roiOp, roiInputs);
        Assert.True(roiResult.IsSuccess);
        Assert.NotNull(roiResult.OutputData);
        Assert.True(roiResult.OutputData!.ContainsKey("SearchRegion"));

        var searchRegion = Assert.IsType<Dictionary<string, object>>(roiResult.OutputData["SearchRegion"]);

        var trackedX = Convert.ToInt32(searchRegion["X"]);
        var trackedY = Convert.ToInt32(searchRegion["Y"]);
        var trackedW = Convert.ToInt32(searchRegion["Width"]);
        var trackedH = Convert.ToInt32(searchRegion["Height"]);

        var trackedCenterX = trackedX + trackedW / 2.0;
        var trackedCenterY = trackedY + trackedH / 2.0;

        // "ROI跟随无延迟": tracked ROI center should follow match center (within rounding tolerance).
        Assert.InRange(trackedCenterX, matchCenterX - 1.0, matchCenterX + 1.0);
        Assert.InRange(trackedCenterY, matchCenterY - 1.0, matchCenterY + 1.0);

        var caliperOp = CreateCaliperOperator(new Dictionary<string, object>
        {
            { "Direction", "Horizontal" },
            { "Polarity", "Both" },
            { "EdgeThreshold", 10.0 },
            { "ExpectedCount", 1 },
            { "MeasureMode", "edge_pairs" },
            { "PairDirection", "any" },
            { "SubpixelAccuracy", true },
            { "SubPixelMode", "gradient_centroid" }
        });

        var caliperInputs = new Dictionary<string, object>
        {
            ["Image"] = new ImageWrapper(moved.Clone()),
            ["SearchRegion"] = searchRegion
        };

        var caliperResult = await _caliper.ExecuteAsync(caliperOp, caliperInputs);
        Assert.True(caliperResult.IsSuccess);
        Assert.NotNull(caliperResult.OutputData);

        // "标准量块 宽度误差<0.1px": true width is 40px. Assert subpixel result within 0.1px.
        var measured = Convert.ToDouble(caliperResult.OutputData!["Width"]);
        Assert.InRange(measured, 39.9, 40.1);

        var pairCount = Convert.ToInt32(caliperResult.OutputData["PairCount"]);
        Assert.Equal(1, pairCount);
    }

    [Fact]
    public void MetadataScan_ShouldResolve_UniqueRoiTransformOperator()
    {
        var assembly = typeof(OperatorBase).Assembly;
        var candidates = assembly
            .GetTypes()
            .Where(t => t is { IsClass: true, IsAbstract: false })
            .Where(t => typeof(OperatorBase).IsAssignableFrom(t))
            .Where(t => t.GetCustomAttribute<OperatorMetaAttribute>(inherit: false) != null)
            .ToList();

        var resolved = new List<Type>();
        foreach (var t in candidates)
        {
            var type = ResolveOperatorTypeForScan(t);
            if (type == OperatorType.RoiTransform)
            {
                resolved.Add(t);
            }
        }

        Assert.Single(resolved);
        Assert.Equal(typeof(RoiTransformOperator), resolved[0]);
    }

    [Fact]
    public void ValidateParameters_ShouldEnforceBounds_AndRejectBooleansOrDecimals()
    {
        Assert.True(_roiOperator.ValidateParameters(CreateRoiOperator(new Dictionary<string, object> { ["MatchIndex"] = 0 })).IsValid);
        Assert.True(_roiOperator.ValidateParameters(CreateRoiOperator(new Dictionary<string, object> { ["MatchIndex"] = 100.0 })).IsValid);

        Assert.False(_roiOperator.ValidateParameters(CreateRoiOperator(new Dictionary<string, object> { ["MatchIndex"] = -1 })).IsValid);
        Assert.False(_roiOperator.ValidateParameters(CreateRoiOperator(new Dictionary<string, object> { ["MatchIndex"] = 101 })).IsValid);
        Assert.False(_roiOperator.ValidateParameters(CreateRoiOperator(new Dictionary<string, object> { ["MatchIndex"] = 1.5 })).IsValid);
        Assert.False(_roiOperator.ValidateParameters(CreateRoiOperator(new Dictionary<string, object> { ["MatchIndex"] = true })).IsValid);
        Assert.False(_roiOperator.ValidateParameters(CreateRoiOperator(new Dictionary<string, object> { ["MatchIndex"] = "NaN" })).IsValid);

        Assert.True(_roiOperator.ValidateParameters(CreateRoiOperator(new Dictionary<string, object> { ["AngleConvention"] = "ImageClockwise" })).IsValid);
        Assert.True(_roiOperator.ValidateParameters(CreateRoiOperator(new Dictionary<string, object> { ["AngleConvention"] = "OpenCvCounterClockwise" })).IsValid);
        Assert.False(_roiOperator.ValidateParameters(CreateRoiOperator(new Dictionary<string, object> { ["AngleConvention"] = "InvalidConvention" })).IsValid);
        Assert.False(_roiOperator.ValidateParameters(CreateRoiOperator(new Dictionary<string, object> { ["AngleConvention"] = 123 })).IsValid);
    }

    [Fact]
    public async Task ExecuteAsync_WithExplicitAngleConvention_ShouldSucceedForValidAndFailClosedForInvalid()
    {
        var baseRoi = new Rect(10, 20, 40, 20);
        var match = new Dictionary<string, object>
        {
            ["CenterX"] = 30.0,
            ["CenterY"] = 30.0,
            ["RotationDeg"] = 20.0,
            ["Scale"] = 1.0
        };

        var cwResult = await _roiOperator.ExecuteAsync(
            CreateRoiOperator(new Dictionary<string, object> { ["AngleConvention"] = "ImageClockwise" }),
            new Dictionary<string, object> { ["BaseRoi"] = baseRoi, ["Matches"] = match });
        Assert.True(cwResult.IsSuccess, cwResult.ErrorMessage);

        var ccwResult = await _roiOperator.ExecuteAsync(
            CreateRoiOperator(new Dictionary<string, object> { ["AngleConvention"] = "OpenCvCounterClockwise" }),
            new Dictionary<string, object> { ["BaseRoi"] = baseRoi, ["Matches"] = match });
        Assert.True(ccwResult.IsSuccess, ccwResult.ErrorMessage);

        var invalidResult = await _roiOperator.ExecuteAsync(
            CreateRoiOperator(new Dictionary<string, object> { ["AngleConvention"] = "InvalidMode" }),
            new Dictionary<string, object> { ["BaseRoi"] = baseRoi, ["Matches"] = match });
        Assert.False(invalidResult.IsSuccess);
        Assert.Contains("AngleConvention", invalidResult.ErrorMessage);
    }

    [Theory]
    [InlineData("de-DE")]
    [InlineData("tr-TR")]
    public async Task ExecuteAsync_UnderDeDeAndTrTrCultures_ShouldTrackJsonElementAndRotateWithoutBias(string cultureName)
    {
        var prevCulture = CultureInfo.CurrentCulture;
        var prevUiCulture = CultureInfo.CurrentUICulture;
        try
        {
            var culture = CultureInfo.GetCultureInfo(cultureName);
            CultureInfo.CurrentCulture = culture;
            CultureInfo.CurrentUICulture = culture;

            var roiOp = CreateRoiOperator(new Dictionary<string, object>
            {
                ["matchindex"] = "1.0"
            });

            using var baseDoc = JsonDocument.Parse("""{"x":10,"y":20,"width":31,"height":21}""");
            using var matchesDoc = JsonDocument.Parse("""
                [
                  {"centerX":0,"centerY":0,"angle":0,"scale":1},
                  {"center":{"x":"25.5","y":"30.5"},"angle":"90.0","scale":"1.0"}
                ]
                """);

            var result = await _roiOperator.ExecuteAsync(roiOp, new Dictionary<string, object>
            {
                ["BaseRoi"] = baseDoc.RootElement,
                ["Matches"] = matchesDoc.RootElement
            });

            Assert.True(result.IsSuccess, result.ErrorMessage);
            var region = Assert.IsType<Dictionary<string, object>>(result.OutputData!["SearchRegion"]);
            Assert.Equal(15, region["X"]);
            Assert.Equal(15, region["Y"]);
            Assert.Equal(21, region["Width"]);
            Assert.Equal(31, region["Height"]);
        }
        finally
        {
            CultureInfo.CurrentCulture = prevCulture;
            CultureInfo.CurrentUICulture = prevUiCulture;
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithInvalidMatchIndex_EmptyMatches_DegenerateBaseRoi_OrNonFinitePose_ShouldFailClosed()
    {
        var validBase = new Rect(10, 20, 40, 30);
        var singleMatch = new Dictionary<string, object> { ["CenterX"] = 50.0, ["CenterY"] = 60.0 };

        // 单目标时 MatchIndex > 0 不得静默回退第 0 项
        var singleNonZero = await _roiOperator.ExecuteAsync(
            CreateRoiOperator(new Dictionary<string, object> { ["MatchIndex"] = 1 }),
            new Dictionary<string, object> { ["BaseRoi"] = validBase, ["Matches"] = singleMatch });
        Assert.False(singleNonZero.IsSuccess);

        // 负数 MatchIndex 直接调用 ExecuteAsync 不得静默钳位为 0
        var negativeIdx = await _roiOperator.ExecuteAsync(
            CreateRoiOperator(new Dictionary<string, object> { ["MatchIndex"] = -2 }),
            new Dictionary<string, object> { ["BaseRoi"] = validBase, ["Matches"] = new[] { singleMatch } });
        Assert.False(negativeIdx.IsSuccess);

        // 空匹配列表失败关闭
        var emptyMatches = await _roiOperator.ExecuteAsync(
            CreateRoiOperator(),
            new Dictionary<string, object> { ["BaseRoi"] = validBase, ["Matches"] = Array.Empty<object>() });
        Assert.False(emptyMatches.IsSuccess);

        // 畸形 BaseRoi (Width <= 0) 失败关闭，不得原样透传非法矩形
        var degenerateBase = await _roiOperator.ExecuteAsync(
            CreateRoiOperator(),
            new Dictionary<string, object> { ["BaseRoi"] = new Rect(10, 20, 0, 30), ["Matches"] = singleMatch });
        Assert.False(degenerateBase.IsSuccess);

        // 非有限位姿与超大溢出坐标失败关闭
        var nanPose = await _roiOperator.ExecuteAsync(
            CreateRoiOperator(),
            new Dictionary<string, object>
            {
                ["BaseRoi"] = validBase,
                ["Matches"] = new Dictionary<string, object> { ["CenterX"] = double.NaN, ["CenterY"] = 60.0 }
            });
        Assert.False(nanPose.IsSuccess);

        var overflowPose = await _roiOperator.ExecuteAsync(
            CreateRoiOperator(),
            new Dictionary<string, object>
            {
                ["BaseRoi"] = validBase,
                ["Matches"] = new Dictionary<string, object> { ["CenterX"] = 1e20, ["CenterY"] = 60.0 }
            });
        Assert.False(overflowPose.IsSuccess);
    }

    private static OperatorType ResolveOperatorTypeForScan(Type operatorClrType)
    {
        var property = operatorClrType.GetProperty(nameof(OperatorBase.OperatorType), BindingFlags.Public | BindingFlags.Instance);
        if (property?.PropertyType == typeof(OperatorType) && property.GetMethod != null)
        {
            try
            {
                var uninitialized = RuntimeHelpers.GetUninitializedObject(operatorClrType);
                var value = property.GetValue(uninitialized);
                if (value is OperatorType resolvedType)
                {
                    return resolvedType;
                }
            }
            catch
            {
                // Fall back to class-name parsing.
            }
        }

        const string suffix = "Operator";
        var className = operatorClrType.Name;
        if (className.EndsWith(suffix, StringComparison.Ordinal))
        {
            className = className[..^suffix.Length];
        }

        return Enum.TryParse(className, out OperatorType parsed) ? parsed : default;
    }

    private static Operator CreateRoiOperator(Dictionary<string, object>? parameters = null)
    {
        var op = new Operator("roi", OperatorType.RoiTransform, 0, 0);

        if (parameters != null)
        {
            foreach (var (name, value) in parameters)
            {
                op.AddParameter(new Parameter(Guid.NewGuid(), name, name, string.Empty, "string", value));
            }
        }

        return op;
    }

    private static Operator CreateCaliperOperator(Dictionary<string, object>? parameters = null)
    {
        var op = new Operator("caliper", OperatorType.CaliperTool, 0, 0);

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
