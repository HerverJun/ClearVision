using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Infrastructure.Operators;
using ClearVision.Product.Infrastructure.Services;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
public sealed class RobotPoseFormatOperatorTests
{
    private readonly RobotPoseFormatOperator _sut = new(NullLogger<RobotPoseFormatOperator>.Instance);

    [Fact]
    public void MetadataScan_ShouldExposeRobotPoseFormatPortsAndParameters()
    {
        var metadata = new OperatorMetadataScanner().Scan()
            .Single(item => item.Type == OperatorType.RobotPoseFormat);

        metadata.InputPorts.Select(p => p.Name).Should().Contain(["IsSuccess", "Seq", "RequestRawText", "X", "Y", "Z", "Rx", "Ry", "Rz"]);
        metadata.OutputPorts.Select(p => p.Name).Should().Equal(["FormattedText", "Seq", "IsSuccess"]);
        metadata.Parameters.Select(p => p.Name).Should().Contain(["TemplateMode", "CustomTemplate", "Precision", "FailureReplyTemplate", "SeqDelimiter", "SeqTokenIndex"]);
    }

    [Fact]
    public async Task ExecuteAsync_CsvModeWithExplicitSeq_ShouldFormatWithPrecision()
    {
        var op = CreateOperator(templateMode: "CSV", precision: 3);

        var result = await _sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["IsSuccess"] = true,
            ["Seq"] = 1024,
            ["X"] = 100.1234,
            ["Y"] = 200.5,
            ["Z"] = -12.3456,
            ["Rx"] = 0.0,
            ["Ry"] = 0.0,
            ["Rz"] = 45.25
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["FormattedText"].Should().Be("1024,OK,100.123,200.500,-12.346,0.000,0.000,45.250");
        result.OutputData["Seq"].Should().Be("1024");
        result.OutputData["IsSuccess"].Should().Be(true);
    }

    [Fact]
    public async Task ExecuteAsync_WhenSeqOmitted_ShouldExtractSeqFromRequestRawText()
    {
        var op = CreateOperator(templateMode: "CSV", precision: 2);

        var result = await _sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["IsSuccess"] = true,
            ["RequestRawText"] = "TRIG,2048\r\n",
            ["X"] = 10.5,
            ["Y"] = 20.0,
            ["Z"] = 30.0
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["Seq"].Should().Be("2048");
        result.OutputData["FormattedText"].Should().Be("2048,OK,10.50,20.00,30.00,0.00,0.00,0.00");
    }

    [Fact]
    public async Task ExecuteAsync_WhenIsSuccessFalse_ShouldEmitFailureReplyTemplateWithSeq()
    {
        var op = CreateOperator(templateMode: "CSV", precision: 3);

        var result = await _sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["IsSuccess"] = false,
            ["RequestRawText"] = "TRIG,3099\n",
            ["X"] = double.NaN
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["FormattedText"].Should().Be("3099,NG,0,0,0,0,0,0");
        result.OutputData["Seq"].Should().Be("3099");
        result.OutputData["IsSuccess"].Should().Be(false);
    }

    [Fact]
    public async Task ExecuteAsync_JsonModeAndCustomMode_ShouldFormatSafelyUnderCommaCulture()
    {
        var original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");

            var jsonOp = CreateOperator(templateMode: "JSON", precision: 2);
            var jsonRes = await _sut.ExecuteAsync(jsonOp, new Dictionary<string, object>
            {
                ["IsSuccess"] = true,
                ["Seq"] = "77",
                ["X"] = 1.234,
                ["Y"] = 2.345
            });
            jsonRes.IsSuccess.Should().BeTrue(jsonRes.ErrorMessage);
            using var doc = JsonDocument.Parse((string)jsonRes.OutputData!["FormattedText"]);
            doc.RootElement.GetProperty("seq").GetString().Should().Be("77");
            doc.RootElement.GetProperty("status").GetString().Should().Be("OK");
            doc.RootElement.GetProperty("x").GetDouble().Should().BeApproximately(1.23, 1e-6);

            var customOp = CreateOperator(templateMode: "Custom", precision: 2, customTemplate: "MOVE,{Seq},{X:F1},{Y}");
            var customRes = await _sut.ExecuteAsync(customOp, new Dictionary<string, object>
            {
                ["IsSuccess"] = true,
                ["Seq"] = "{X}",
                ["X"] = 12.34,
                ["Y"] = 5.6
            });
            customRes.IsSuccess.Should().BeTrue(customRes.ErrorMessage);
            customRes.OutputData!["FormattedText"].Should().Be("MOVE,{X},12.3,5.60");
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    private static Operator CreateOperator(
        string templateMode = "CSV",
        int precision = 3,
        string customTemplate = "{Seq},OK,{X},{Y},{Z},{Rx},{Ry},{Rz}")
    {
        var op = new Operator("robot_pose_fmt", OperatorType.RobotPoseFormat, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("TemplateMode", templateMode, "enum"));
        op.AddParameter(TestHelpers.CreateParameter("CustomTemplate", customTemplate, "string"));
        op.AddParameter(TestHelpers.CreateParameter("Precision", precision, "int"));
        op.AddParameter(TestHelpers.CreateParameter("FailureReplyTemplate", RobotPoseFormatCore.DefaultFailureReplyTemplate, "string"));
        op.AddParameter(TestHelpers.CreateParameter("RequestRawText", string.Empty, "string"));
        op.AddParameter(TestHelpers.CreateParameter("SeqDelimiter", ",", "string"));
        op.AddParameter(TestHelpers.CreateParameter("SeqTokenIndex", 1, "int"));
        return op;
    }
}
