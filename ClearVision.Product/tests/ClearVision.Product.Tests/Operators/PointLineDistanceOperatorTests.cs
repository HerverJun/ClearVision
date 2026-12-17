using System.Collections;
using System.Globalization;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Measurement, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public class PointLineDistanceOperatorTests
{
    private readonly PointLineDistanceOperator _operator;

    public PointLineDistanceOperatorTests()
    {
        _operator = new PointLineDistanceOperator(Substitute.For<ILogger<PointLineDistanceOperator>>());
    }

    [Fact]
    public void OperatorType_ShouldBePointLineDistance()
    {
        _operator.OperatorType.Should().Be(OperatorType.PointLineDistance);
    }

    [Fact]
    public async Task ExecuteAsync_SegmentModel_ShouldClampFootPointToSegment()
    {
        var op = new Operator("p2l", OperatorType.PointLineDistance, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("DistanceModel", "Segment", "string"));

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Point"] = new Position(20, 10),
            ["Line"] = new LineData(0, 0, 10, 0)
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        Convert.ToDouble(result.OutputData!["Distance"]).Should().BeApproximately(Math.Sqrt(200), 1e-6);
        var foot = result.OutputData["FootPoint"].Should().BeOfType<Position>().Subject;
        foot.X.Should().BeApproximately(10.0, 1e-6);
        foot.Y.Should().BeApproximately(0.0, 1e-6);
    }

    [Fact]
    public async Task ExecuteAsync_InfiniteLineModel_ShouldUseInfiniteProjection()
    {
        var op = new Operator("p2l", OperatorType.PointLineDistance, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("DistanceModel", "InfiniteLine", "string"));

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Point"] = new Position(20, 10),
            ["Line"] = new LineData(0, 0, 10, 0)
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        Convert.ToDouble(result.OutputData!["Distance"]).Should().BeApproximately(10.0, 1e-6);
        var foot = result.OutputData["FootPoint"].Should().BeOfType<Position>().Subject;
        foot.X.Should().BeApproximately(20.0, 1e-6);
        foot.Y.Should().BeApproximately(0.0, 1e-6);
    }

    [Fact]
    public async Task ExecuteAsync_SubpixelInputs_ShouldPropagateMeasurementUncertainty()
    {
        var op = new Operator("p2l", OperatorType.PointLineDistance, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("DistanceModel", "InfiniteLine", "string"));

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Point"] = new Position(20.25, 10.50),
            ["Line"] = new LineData(0.25f, 0.25f, 40.25f, 0.25f)
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        Convert.ToDouble(result.OutputData!["Distance"]).Should().BeApproximately(10.25, 1e-6);
        var uncertaintyPx = Convert.ToDouble(result.OutputData["UncertaintyPx"]);
        uncertaintyPx.Should().BeGreaterThan(0.01);
        uncertaintyPx.Should().BeLessThan(0.20);
        Convert.ToDouble(result.OutputData["Confidence"]).Should().BeGreaterThan(0.8);
    }

    [Fact]
    public async Task ExecuteAsync_LargeOffsetDoubleDictionaryInputs_ShouldPreserveCenteredPrecisionAndEmitExtendedKeys()
    {
        const double offset = 1e8;
        var op = new Operator("p2l-large-offset", OperatorType.PointLineDistance, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("DistanceModel", "Segment", "enum"));
        op.AddParameter(TestHelpers.CreateParameter("Unit", "Pixel", "enum"));

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Point"] = new Position(offset + 25.5, offset - 12.25),
            ["Line"] = new Dictionary<string, object>
            {
                ["StartX"] = offset + 10.5,
                ["StartY"] = offset + 0.25,
                ["EndX"] = offset + 50.5,
                ["EndY"] = offset + 0.25
            }
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var data = result.OutputData!;
        Convert.ToDouble(data["Distance"]).Should().BeApproximately(12.5, 1e-7);
        Convert.ToDouble(data["SignedDistance"]).Should().BeApproximately(-12.5, 1e-7);
        Convert.ToDouble(data["SignedPerpendicularDistance"]).Should().BeApproximately(-12.5, 1e-7);
        Convert.ToDouble(data["ProjectionFactor"]).Should().BeApproximately(0.375, 1e-9);
        Convert.ToDouble(data["ClampedProjectionFactor"]).Should().BeApproximately(0.375, 1e-9);
        data["IsClamped"].Should().Be(false);
        Convert.ToDouble(data["DeltaX"]).Should().BeApproximately(0.0, 1e-9);
        Convert.ToDouble(data["DeltaY"]).Should().BeApproximately(12.5, 1e-7);
        var foot = data["FootPoint"].Should().BeOfType<Position>().Subject;
        foot.X.Should().BeApproximately(offset + 25.5, 1e-7);
        foot.Y.Should().BeApproximately(offset + 0.25, 1e-7);
        data["DistanceModel"].Should().Be("Segment");
        data["Unit"].Should().Be("Pixel");
        data["StatusCode"].Should().Be("OK");
        data["StatusMessage"].Should().Be("Success");
    }

    [Fact]
    public async Task ExecuteAsync_UnderGermanAndTurkishCultures_ShouldRemainDeterministic()
    {
        var originalCulture = CultureInfo.CurrentCulture;
        var originalUiCulture = CultureInfo.CurrentUICulture;
        try
        {
            foreach (var cultureName in new[] { "de-DE", "tr-TR" })
            {
                var culture = CultureInfo.GetCultureInfo(cultureName);
                CultureInfo.CurrentCulture = culture;
                CultureInfo.CurrentUICulture = culture;

                var op = new Operator("p2l-culture", OperatorType.PointLineDistance, 0, 0);
                op.AddParameter(TestHelpers.CreateParameter("DistanceModel", "infiniteline", "enum"));
                op.AddParameter(TestHelpers.CreateParameter("Unit", "pixel", "enum"));

                _operator.ValidateParameters(op).IsValid.Should().BeTrue();

                var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
                {
                    ["Point"] = "(12.500, 7.250)",
                    ["Line"] = new Dictionary<string, object>
                    {
                        ["X1"] = "2.500",
                        ["Y1"] = "3.250",
                        ["X2"] = "22.500",
                        ["Y2"] = "3.250"
                    }
                });

                result.IsSuccess.Should().BeTrue(result.ErrorMessage);
                Convert.ToDouble(result.OutputData!["Distance"]).Should().BeApproximately(4.0, 1e-12);
                result.OutputData["DistanceModel"].Should().Be("InfiniteLine");
                result.OutputData["Unit"].Should().Be("Pixel");
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
            CultureInfo.CurrentUICulture = originalUiCulture;
        }
    }

    [Fact]
    public async Task ExecuteAsync_And_ValidateParameters_ShouldFailClosedOnInvalidInputsAndParameters()
    {
        var validOp = new Operator("p2l-valid", OperatorType.PointLineDistance, 0, 0);

        (await _operator.ExecuteAsync(validOp, null)).IsSuccess.Should().BeFalse();

        // 零长与 <= 1e-6 退化参考线段
        var degenResult = await _operator.ExecuteAsync(validOp, new Dictionary<string, object>
        {
            ["Point"] = new Position(5.0, 5.0),
            ["Line"] = (0.0, 0.0, 1e-6, 0.0)
        });
        degenResult.IsSuccess.Should().BeFalse();
        degenResult.ErrorMessage.Should().Contain("[DegenerateGeometry]");

        // Hashtable 空值不得伪造 0
        var nullHashResult = await _operator.ExecuteAsync(validOp, new Dictionary<string, object>
        {
            ["Point"] = new Hashtable { ["X"] = 10.0, ["Y"] = null },
            ["Line"] = new LineData(0, 0, 10, 0)
        });
        nullHashResult.IsSuccess.Should().BeFalse();

        // 跨族冲突字典键不得静默择一
        var conflictLineResult = await _operator.ExecuteAsync(validOp, new Dictionary<string, object>
        {
            ["Point"] = new Position(5.0, 5.0),
            ["Line"] = new Dictionary<string, object>
            {
                ["StartX"] = 0.0, ["StartY"] = 0.0, ["EndX"] = 10.0, ["EndY"] = 0.0,
                ["X1"] = 0.0, ["Y1"] = 20.0, ["X2"] = 10.0, ["Y2"] = 20.0
            }
        });
        conflictLineResult.IsSuccess.Should().BeFalse();

        // 非字符串对象参数不得通过 Convert.ChangeType 异常吞没静默回退默认值
        var badParamOp = new Operator("p2l-bad-param", OperatorType.PointLineDistance, 0, 0);
        badParamOp.AddParameter(TestHelpers.CreateParameter("DistanceModel", new Dictionary<string, object>(), "enum"));
        _operator.ValidateParameters(badParamOp).IsValid.Should().BeFalse();
        (await _operator.ExecuteAsync(badParamOp, new Dictionary<string, object>
        {
            ["Point"] = new Position(5.0, 5.0),
            ["Line"] = new LineData(0, 0, 10, 0)
        })).IsSuccess.Should().BeFalse();
    }
}
