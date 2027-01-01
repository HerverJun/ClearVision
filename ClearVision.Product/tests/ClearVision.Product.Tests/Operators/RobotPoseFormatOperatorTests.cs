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
        metadata.Parameters.Select(p => p.Name).Should().Contain([
            "TemplateMode", "PoseMode", "RequireSeq", "FixedZ", "FixedRx", "FixedRy", "FixedRz",
            "CustomTemplate", "Precision", "FailureReplyTemplate", "SeqDelimiter", "SeqTokenIndex"
        ]);
    }

    [Fact]
    public async Task ExecuteAsync_CsvModeWithExplicitSeq_ShouldFormatFull6DPoseWithPrecision()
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
            ["Z"] = 30.0,
            ["Rx"] = 0.0,
            ["Ry"] = 0.0,
            ["Rz"] = 0.0
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["Seq"].Should().Be("2048");
        result.OutputData["FormattedText"].Should().Be("2048,OK,10.50,20.00,30.00,0.00,0.00,0.00");
    }

    [Fact]
    public async Task ExecuteAsync_WhenIsSuccessTrueButAxesMissing_ShouldFailClosedInsteadOfEmittingZeroOkPose()
    {
        var op6D = CreateOperator(templateMode: "CSV", poseMode: "Pose6D");

        // 1. All XYZ/R missing
        var allMissing = await _sut.ExecuteAsync(op6D, new Dictionary<string, object>
        {
            ["IsSuccess"] = true,
            ["Seq"] = "1001"
        });
        allMissing.IsSuccess.Should().BeFalse();
        allMissing.ErrorMessage.Should().Contain("Pose6D").And.Contain("X").And.Contain("Y");

        // 2. Partial missing (Z/Rx/Ry/Rz omitted in 6D mode)
        var partialMissing = await _sut.ExecuteAsync(op6D, new Dictionary<string, object>
        {
            ["IsSuccess"] = true,
            ["Seq"] = "1002",
            ["X"] = 12.5,
            ["Y"] = 34.5
        });
        partialMissing.IsSuccess.Should().BeFalse();
        partialMissing.ErrorMessage.Should().Contain("Z").And.Contain("Rx");

        // 3. Upstream wiring omission (null / whitespace string)
        var wiredNull = await _sut.ExecuteAsync(op6D, new Dictionary<string, object>
        {
            ["IsSuccess"] = true,
            ["Seq"] = "1003",
            ["X"] = 12.5,
            ["Y"] = "   ",
            ["Z"] = 1.0,
            ["Rx"] = 0.0,
            ["Ry"] = 0.0,
            ["Rz"] = 0.0
        });
        wiredNull.IsSuccess.Should().BeFalse();
        wiredNull.ErrorMessage.Should().Contain("Y");
    }

    [Fact]
    public async Task ExecuteAsync_WhenSeqMissingOrBlank_ShouldRejectWhenRequireSeqEnabledAndAllowOnlyWhenDisabled()
    {
        var strictOp = CreateOperator(templateMode: "CSV", requireSeq: true);

        // Missing both Seq and RequestRawText
        var noSeq = await _sut.ExecuteAsync(strictOp, new Dictionary<string, object>
        {
            ["IsSuccess"] = true,
            ["X"] = 1.0, ["Y"] = 2.0, ["Z"] = 3.0, ["Rx"] = 0.0, ["Ry"] = 0.0, ["Rz"] = 0.0
        });
        noSeq.IsSuccess.Should().BeFalse();
        noSeq.ErrorMessage.Should().Contain("Seq");

        // Blank extracted Seq ("TRIG,")
        var blankExtracted = await _sut.ExecuteAsync(strictOp, new Dictionary<string, object>
        {
            ["IsSuccess"] = true,
            ["RequestRawText"] = "TRIG,   \r\n",
            ["X"] = 1.0, ["Y"] = 2.0, ["Z"] = 3.0, ["Rx"] = 0.0, ["Ry"] = 0.0, ["Rz"] = 0.0
        });
        blankExtracted.IsSuccess.Should().BeFalse();
        blankExtracted.ErrorMessage.Should().Contain("Seq");

        // Explicitly disabling RequireSeq permits legacy stateless protocol
        var statelessOp = CreateOperator(templateMode: "CSV", requireSeq: false);
        var statelessRes = await _sut.ExecuteAsync(statelessOp, new Dictionary<string, object>
        {
            ["IsSuccess"] = true,
            ["X"] = 1.0, ["Y"] = 2.0, ["Z"] = 3.0, ["Rx"] = 0.0, ["Ry"] = 0.0, ["Rz"] = 0.0
        });
        statelessRes.IsSuccess.Should().BeTrue(statelessRes.ErrorMessage);
        statelessRes.OutputData!["Seq"].Should().Be(string.Empty);
    }

    [Fact]
    public async Task ExecuteAsync_Planar2DMode_ShouldRequireExplicitFixedAxesOrCustom2DTemplate()
    {
        // Planar2D CSV with explicit fixed Z/Rx/Ry and wired X/Y/Rz -> succeeds
        var opFixed = CreateOperator(
            templateMode: "CSV",
            precision: 2,
            poseMode: "Planar2D",
            fixedZ: "150.5",
            fixedRx: "180",
            fixedRy: "0");
        var okFixed = await _sut.ExecuteAsync(opFixed, new Dictionary<string, object>
        {
            ["IsSuccess"] = true,
            ["Seq"] = "2001",
            ["X"] = 12.34,
            ["Y"] = 56.78,
            ["Rz"] = 30.0
        });
        okFixed.IsSuccess.Should().BeTrue(okFixed.ErrorMessage);
        okFixed.OutputData!["FormattedText"].Should().Be("2001,OK,12.34,56.78,150.50,180.00,0.00,30.00");

        // Planar2D CSV missing FixedRx (and no Rx port) -> rejected instead of silent 0
        var opIncomplete = CreateOperator(
            templateMode: "CSV",
            poseMode: "Planar2D",
            fixedZ: "150.5");
        var badIncomplete = await _sut.ExecuteAsync(opIncomplete, new Dictionary<string, object>
        {
            ["IsSuccess"] = true,
            ["Seq"] = "2002",
            ["X"] = 12.34,
            ["Y"] = 56.78,
            ["Rz"] = 30.0
        });
        badIncomplete.IsSuccess.Should().BeFalse();
        badIncomplete.ErrorMessage.Should().Contain("FixedRx");

        // Planar2D missing X/Y -> always rejected even when fixed axes are set
        var missingXY = await _sut.ExecuteAsync(opFixed, new Dictionary<string, object>
        {
            ["IsSuccess"] = true,
            ["Seq"] = "2003",
            ["Rz"] = 30.0
        });
        missingXY.IsSuccess.Should().BeFalse();
        missingXY.ErrorMessage.Should().Contain("X").And.Contain("Y");

        // Planar2D Custom template referencing only X, Y, Rz -> succeeds without Z/Rx/Ry
        var opCustom2D = CreateOperator(
            templateMode: "Custom",
            precision: 2,
            customTemplate: "MOVE2D,{Seq},{X},{Y},{Rz}",
            poseMode: "Planar2D");
        var okCustom2D = await _sut.ExecuteAsync(opCustom2D, new Dictionary<string, object>
        {
            ["IsSuccess"] = true,
            ["Seq"] = "2004",
            ["X"] = 10.0,
            ["Y"] = 20.0,
            ["Rz"] = 45.0
        });
        okCustom2D.IsSuccess.Should().BeTrue(okCustom2D.ErrorMessage);
        okCustom2D.OutputData!["FormattedText"].Should().Be("MOVE2D,2004,10.00,20.00,45.00");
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

            var jsonOp = CreateOperator(
                templateMode: "JSON",
                precision: 2,
                poseMode: "Planar2D",
                fixedZ: "0",
                fixedRx: "0",
                fixedRy: "0",
                fixedRz: "0");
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

            var customOp = CreateOperator(
                templateMode: "Custom",
                precision: 2,
                customTemplate: "MOVE,{Seq},{X:F1},{Y}",
                poseMode: "Planar2D");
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
        string customTemplate = "{Seq},OK,{X},{Y},{Z},{Rx},{Ry},{Rz}",
        string poseMode = "Pose6D",
        bool requireSeq = true,
        string fixedZ = "",
        string fixedRx = "",
        string fixedRy = "",
        string fixedRz = "")
    {
        var op = new Operator("robot_pose_fmt", OperatorType.RobotPoseFormat, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("TemplateMode", templateMode, "enum"));
        op.AddParameter(TestHelpers.CreateParameter("PoseMode", poseMode, "enum"));
        op.AddParameter(TestHelpers.CreateParameter("RequireSeq", requireSeq, "bool"));
        op.AddParameter(TestHelpers.CreateParameter("FixedZ", fixedZ, "string"));
        op.AddParameter(TestHelpers.CreateParameter("FixedRx", fixedRx, "string"));
        op.AddParameter(TestHelpers.CreateParameter("FixedRy", fixedRy, "string"));
        op.AddParameter(TestHelpers.CreateParameter("FixedRz", fixedRz, "string"));
        op.AddParameter(TestHelpers.CreateParameter("CustomTemplate", customTemplate, "string"));
        op.AddParameter(TestHelpers.CreateParameter("Precision", precision, "int"));
        op.AddParameter(TestHelpers.CreateParameter("FailureReplyTemplate", RobotPoseFormatCore.DefaultFailureReplyTemplate, "string"));
        op.AddParameter(TestHelpers.CreateParameter("RequestRawText", string.Empty, "string"));
        op.AddParameter(TestHelpers.CreateParameter("SeqDelimiter", ",", "string"));
        op.AddParameter(TestHelpers.CreateParameter("SeqTokenIndex", 1, "int"));
        return op;
    }
}
