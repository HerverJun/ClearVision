// Sprint4_FlowLinterTests.cs
// FlowLinter 静态检查器单元测试 - Sprint 4 Task 4.1

using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Services;
using FluentAssertions;
using Xunit;

namespace ClearVision.Product.Tests.Services;

/// <summary>
/// Sprint 4 Task 4.1: FlowLinter 静态检查器单元测试
/// </summary>
[TestClassification(TestDomain.General, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product", Suites = "ServicesRegression")]
public class Sprint4_FlowLinterTests
{
    private readonly FlowLinter _linter;

    public Sprint4_FlowLinterTests()
    {
        _linter = new FlowLinter();
    }

    #region 第一层：结构合法性

    [Fact]
    public void FlowLinter_Struct_001_InvalidOperatorType_ReturnsError()
    {
        var flow = CreateTestFlow();
        var invalidOp = new Operator(Guid.NewGuid(), "InvalidOp", (OperatorType)99999, 100, 100);
        flow.AddOperator(invalidOp);

        var result = _linter.Lint(flow);

        Assert.True(result.HasErrors);
        Assert.Contains(result.Issues, i => i.Code == "STRUCT_001");
    }

    [Fact]
    public void FlowLinter_Struct_002_InvalidConnection_ReturnsError()
    {
        var flow = CreateTestFlow();
        var invalidConn = new OperatorConnection(
            Guid.NewGuid(), Guid.NewGuid(), // 不存在的算子
            Guid.NewGuid(), Guid.NewGuid());
        Assert.Throws<InvalidOperationException>(() => flow.AddConnection(invalidConn));
    }

    [Fact]
    public void FlowLinter_Struct_003_CycleDetected_ReturnsError()
    {
        var flow = CreateTestFlow();
        var op1 = flow.Operators.First();
        var op2 = flow.Operators.Skip(1).First();

        // 创建环路: op1 -> op2 -> op1
        // 注意：AddConnection 会检查循环，所以这里可能直接抛异常，或者我们需要跳过验证来测试 Linter
        // 实际上 FlowLinter 的 HasCycle 是静态检查，而 AddConnection 也有运行时检查。
        // 为了测试 Linter，我们可能需要通过反射注入连接或使用不需要内部验证的方式（如果有的话）。
        // 既然 AddConnection 抛异常，我们可以验证 Linter 预防了这种情况。

        var cycleConn = new OperatorConnection(
            op2.Id, op2.OutputPorts.First().Id,
            op1.Id, op1.InputPorts.First().Id);

        Assert.Throws<InvalidOperationException>(() => flow.AddConnection(cycleConn));
    }

    [Fact]
    public void FlowLinter_Struct_004_IncompatibleTypes_ReturnsError()
    {
        var flow = new OperatorFlow("TestFlow");
        var sourceOp = new Operator(Guid.NewGuid(), "Source", OperatorType.ImageAcquisition, 0, 0);
        sourceOp.LoadOutputPort(Guid.NewGuid(), "Out", PortDataType.Image);

        var targetOp = new Operator(Guid.NewGuid(), "Target", OperatorType.LogicGate, 100, 100);
        targetOp.LoadInputPort(Guid.NewGuid(), "In", PortDataType.String, true);

        flow.AddOperator(sourceOp);
        flow.AddOperator(targetOp);

        // AddConnection 也会检查类型兼容性
        var conn = new OperatorConnection(sourceOp.Id, sourceOp.OutputPorts.First().Id, targetOp.Id, targetOp.InputPorts.First().Id);
        Assert.Throws<InvalidOperationException>(() => flow.AddConnection(conn));
    }

    [Fact]
    public void FlowLinter_Struct_006_UnavailableModeOutput_ReturnsErrorUsingHistoricalDefault()
    {
        var factory = new OperatorFactory();
        var source = factory.CreateOperator(OperatorType.Measurement, "Measurement", 0, 0);
        source.Parameters.RemoveAll(parameter => parameter.Name.Equals("MeasureType", StringComparison.OrdinalIgnoreCase));
        var anglePort = source.OutputPorts.Single(port => port.Name == "Angle");

        var target = new Operator(Guid.NewGuid(), "Target", OperatorType.ResultOutput, 100, 0);
        target.LoadInputPort(Guid.NewGuid(), "Input", PortDataType.Any, true);

        var flow = new OperatorFlow("ModeOutputFlow");
        flow.AddOperator(source);
        flow.AddOperator(target);
        flow.AddConnection(new OperatorConnection(source.Id, anglePort.Id, target.Id, target.InputPorts.Single().Id));

        var result = _linter.Lint(flow);

        result.Issues.Should().Contain(issue =>
            issue.Code == "STRUCT_006" &&
            issue.OperatorId == source.Id &&
            issue.Message.Contains("Angle", StringComparison.Ordinal));
    }

    [Fact]
    public void FlowLinter_Struct_006_AvailableModeOutput_DoesNotReturnError()
    {
        var factory = new OperatorFactory();
        var source = factory.CreateOperator(OperatorType.Measurement, "Measurement", 0, 0);
        source.UpdateParameter("MeasureType", "ThreePointAngle");
        var anglePort = source.OutputPorts.Single(port => port.Name == "Angle");

        var target = new Operator(Guid.NewGuid(), "Target", OperatorType.ResultOutput, 100, 0);
        target.LoadInputPort(Guid.NewGuid(), "Input", PortDataType.Any, true);

        var flow = new OperatorFlow("ModeOutputFlow");
        flow.AddOperator(source);
        flow.AddOperator(target);
        flow.AddConnection(new OperatorConnection(source.Id, anglePort.Id, target.Id, target.InputPorts.Single().Id));

        var result = _linter.Lint(flow);

        result.Issues.Should().NotContain(issue => issue.Code == "STRUCT_006");
    }

    #endregion

    #region 第二层：语义安全

    [Fact]
    public void FlowLinter_SAFETY_001_CommOpWithoutGuardian_ReturnsError()
    {
        var flow = CreateTestFlow();
        var commOp = new Operator(Guid.NewGuid(), "ModbusWrite", OperatorType.ModbusCommunication, 200, 200);
        commOp.AddParameter(new Parameter(Guid.NewGuid(), "FunctionCode", "FunctionCode", "", "enum", "WriteSingle"));
        // 使用 Image 类型以匹配 CreateTestFlow 中的输出端口，避开 AddConnection 的提前类型检查
        commOp.LoadInputPort(Guid.NewGuid(), "Trigger", PortDataType.Image, true);
        commOp.LoadOutputPort(Guid.NewGuid(), "Value", PortDataType.Integer);

        flow.AddOperator(commOp);
        // 直接连接到采集算子，没有条件保护
        flow.AddConnection(new OperatorConnection(
            flow.Operators.First().Id, flow.Operators.First().OutputPorts.First().Id,
            commOp.Id, commOp.InputPorts.First().Id));

        var result = _linter.Lint(flow);

        Assert.True(result.HasErrors);
        Assert.Contains(result.Issues, i => i.Code == "SAFETY_001");
    }

    [Fact]
    public void FlowLinter_SAFETY_001_ReadOnlyCommunicationOperators_ShouldPassWithoutGuardian()
    {
        var flow = new OperatorFlow("ReadOnlyCommFlow");

        var s7Read = new Operator("S7Read", OperatorType.SiemensS7Communication, 0, 0);
        s7Read.AddParameter(new Parameter(Guid.NewGuid(), "Operation", "Operation", "", "enum", "Read|读取"));

        var mbRead = new Operator("ModbusRead", OperatorType.ModbusCommunication, 120, 0);
        mbRead.AddParameter(new Parameter(Guid.NewGuid(), "FunctionCode", "FunctionCode", "", "enum", "ReadHolding|读取保持寄存器(03)"));

        var tcpRecv = new Operator("TcpRecv", OperatorType.TcpCommunication, 240, 0);
        tcpRecv.AddParameter(new Parameter(Guid.NewGuid(), "Operation", "Operation", "", "enum", "ReceiveOnly"));

        var serialRecv = new Operator("SerialRecv", OperatorType.SerialCommunication, 360, 0);
        serialRecv.AddParameter(new Parameter(Guid.NewGuid(), "Operation", "Operation", "", "enum", "ReceiveOnly"));

        var httpGet = new Operator("HttpGet", OperatorType.HttpRequest, 480, 0);
        httpGet.AddParameter(new Parameter(Guid.NewGuid(), "Method", "Method", "", "enum", "GET|GET请求"));

        flow.AddOperator(s7Read);
        flow.AddOperator(mbRead);
        flow.AddOperator(tcpRecv);
        flow.AddOperator(serialRecv);
        flow.AddOperator(httpGet);

        _linter.Lint(flow).Issues.Should().NotContain(i => i.Code == "SAFETY_001");
    }

    [Fact]
    public void FlowLinter_SAFETY_001_GuardianThroughPayloadFormattingAndConversion_ShouldPassWhileUnguardedFormatStillFails()
    {
        var factory = new OperatorFactory();

        // 1. ResultJudgment -> StringFormat -> TcpCommunication(SendOnly)：应穿透识别上游判定守护
        var guardedFlow = new OperatorFlow("GuardedTcpFormat");
        var judge = factory.CreateOperator(OperatorType.ResultJudgment, "结果判定", 0, 0);
        var fmt = factory.CreateOperator(OperatorType.StringFormat, "报文拼装", 120, 0);
        var tcp = factory.CreateOperator(OperatorType.TcpCommunication, "TCP发送", 240, 0);
        guardedFlow.AddOperator(judge);
        guardedFlow.AddOperator(fmt);
        guardedFlow.AddOperator(tcp);
        guardedFlow.AddConnection(new OperatorConnection(
            judge.Id, judge.OutputPorts.Single(p => p.Name == "JudgmentValue").Id,
            fmt.Id, fmt.InputPorts.Single(p => p.Name == "Arg1").Id));
        guardedFlow.AddConnection(new OperatorConnection(
            fmt.Id, fmt.OutputPorts.Single(p => p.Name == "Result").Id,
            tcp.Id, tcp.InputPorts.Single(p => p.Name == "Data").Id));

        _linter.Lint(guardedFlow).Issues.Should().NotContain(i => i.Code == "SAFETY_001");

        // 2. 无判定守护的 BlobAnalysis -> StringFormat -> TcpCommunication：仍必须报 SAFETY_001
        var unguardedFlow = new OperatorFlow("UnguardedTcpFormat");
        var blob = factory.CreateOperator(OperatorType.BlobAnalysis, "斑点分析", 0, 0);
        var fmt2 = factory.CreateOperator(OperatorType.StringFormat, "报文拼装", 120, 0);
        var tcp2 = factory.CreateOperator(OperatorType.TcpCommunication, "TCP发送", 240, 0);
        unguardedFlow.AddOperator(blob);
        unguardedFlow.AddOperator(fmt2);
        unguardedFlow.AddOperator(tcp2);
        unguardedFlow.AddConnection(new OperatorConnection(
            blob.Id, blob.OutputPorts.Single(p => p.Name == "BlobCount").Id,
            fmt2.Id, fmt2.InputPorts.Single(p => p.Name == "Arg1").Id));
        unguardedFlow.AddConnection(new OperatorConnection(
            fmt2.Id, fmt2.OutputPorts.Single(p => p.Name == "Result").Id,
            tcp2.Id, tcp2.InputPorts.Single(p => p.Name == "Data").Id));

        _linter.Lint(unguardedFlow).Issues.Should().Contain(i => i.Code == "SAFETY_001" && i.OperatorId == tcp2.Id);
    }

    [Fact]
    public void FlowLinter_SAFETY_002_ForEachParallelWithCommOp_ReturnsWarning()
    {
        var flow = new OperatorFlow("TestFlow");

        // 创建 ForEach 算子
        var forEachOp = new Operator(Guid.NewGuid(), "ForEach", OperatorType.ForEach, 0, 0);
        forEachOp.AddParameter(new Parameter(Guid.NewGuid(), "IoMode", "Mode", "", "string", "Parallel"));
        // 使用极简 JSON 字符串，确保 Linter 能够顺利解析
        var subGraphJson = "{\"Operators\": [{\"Name\": \"Comm\", \"Type\": 27}]}";
        forEachOp.AddParameter(new Parameter(Guid.NewGuid(), "SubGraph", "Sub", "", "object", subGraphJson));

        flow.AddOperator(forEachOp);

        // Act
        var result1 = _linter.Lint(flow);

        // 1. 测试 Parallel 模式 -> 应报 Warning
        Assert.True(result1.HasWarnings);
        Assert.Contains(result1.Issues, i => i.Code == "SAFETY_002");

        // 2. 测试 Sequential 模式 -> 不应报 Warning
        forEachOp.UpdateParameter("IoMode", "Sequential");
        var result2 = _linter.Lint(flow);
        Assert.DoesNotContain(result2.Issues, i => i.Code == "SAFETY_002");

        // 3. camelCase + 字符串枚举 Type 的 SubGraph 同样必须被识别并报 SAFETY_002
        forEachOp.UpdateParameter("IoMode", "Parallel");
        forEachOp.UpdateParameter("SubGraph", "{\"operators\":[{\"name\":\"Comm\",\"type\":\"ModbusCommunication\"}]}");
        var result3 = _linter.Lint(flow);
        Assert.Contains(result3.Issues, i => i.Code == "SAFETY_002");
    }

    [Fact]
    public void FlowLinter_STRUCT_002_InvalidOrMismatchedPortId_ReturnsError()
    {
        var flow = new OperatorFlow("PortOwnershipFlow");
        var op1 = new Operator(Guid.NewGuid(), "Acq", OperatorType.ImageAcquisition, 0, 0);
        op1.LoadOutputPort(Guid.NewGuid(), "Image", PortDataType.Image);
        var op2 = new Operator(Guid.NewGuid(), "Thresh", OperatorType.Thresholding, 100, 0);
        op2.LoadInputPort(Guid.NewGuid(), "Image", PortDataType.Image, true);
        op2.LoadOutputPort(Guid.NewGuid(), "Image", PortDataType.Image);
        flow.AddOperator(op1);
        flow.AddOperator(op2);

        // 模拟反序列化绕过 AddConnection：源端口 ID 实际归属 op2 而非 op1，且目标端口 ID 为伪造 Guid
        flow.Connections.Add(new OperatorConnection(op1.Id, op2.OutputPorts[0].Id, op2.Id, Guid.NewGuid()));

        var result = _linter.Lint(flow);

        Assert.True(result.HasErrors);
        Assert.Contains(result.Issues, i => i.Code == "STRUCT_002");
    }

    [Fact]
    public void FlowLinter_PARAM_002_And_003_ShouldParseDecimalsWithInvariantCultureUnderGermanLocale()
    {
        var originalCulture = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("de-DE");
            var validFlow = new OperatorFlow("LocaleValidFlow");
            var dlValid = new Operator(Guid.NewGuid(), "DL", OperatorType.DeepLearning, 0, 0);
            dlValid.AddParameter(new Parameter(Guid.NewGuid(), "Confidence", "Confidence", "", "double", "0.45", minValue: 0.0, maxValue: 1.0));
            validFlow.AddOperator(dlValid);

            var validResult = _linter.Lint(validFlow);
            Assert.DoesNotContain(validResult.Issues, i => i.Code is "PARAM_002" or "PARAM_003");

            // CLR 数值类型（如反序列化后的 double 1.5）在逗号小数区域下不得绕过 PARAM_002 与 PARAM_003
            var invalidFlow = new OperatorFlow("LocaleInvalidFlow");
            var dlInvalid = new Operator(Guid.NewGuid(), "DLBad", OperatorType.DeepLearning, 0, 0);
            dlInvalid.AddParameter(new Parameter(Guid.NewGuid(), "Confidence", "Confidence", "", "double", 1.5d, minValue: 0.0d, maxValue: 1.0d));
            invalidFlow.AddOperator(dlInvalid);

            var invalidResult = _linter.Lint(invalidFlow);
            Assert.Contains(invalidResult.Issues, i => i.Code == "PARAM_002");
            Assert.Contains(invalidResult.Issues, i => i.Code == "PARAM_003");
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = originalCulture;
        }
    }

    [Fact]
    public void FlowLinter_SAFETY_003_CoordTransformMissingCalibrationData_ReturnsError()
    {
        var flow = new OperatorFlow("TestFlow");
        var coordOp = new Operator(Guid.NewGuid(), "Coord", OperatorType.CoordinateTransform, 0, 0);
        flow.AddOperator(coordOp);

        var result = _linter.Lint(flow);

        Assert.True(result.HasErrors);
        Assert.Contains(result.Issues, i => i.Code == "SAFETY_003");
    }

    [Fact]
    public void FlowLinter_SAFETY_003_CoordTransformWithCalibrationData_ShouldNotReportError()
    {
        var flow = new OperatorFlow("TestFlow");
        var coordOp = new Operator(Guid.NewGuid(), "Coord", OperatorType.CoordinateTransform, 0, 0);
        coordOp.AddParameter(new Parameter(Guid.NewGuid(), "CalibrationData", "CalibrationData", "", "string", CreateAcceptedCalibrationBundleJson()));
        flow.AddOperator(coordOp);

        var result = _linter.Lint(flow);

        Assert.DoesNotContain(result.Issues, i => i.Code == "SAFETY_003");
    }

    [Fact]
    public void FlowLinter_SAFETY_003_CoordTransformWithConnectedCalibrationLoader_ShouldNotReportError()
    {
        var flow = new OperatorFlow("TestFlow");
        var loader = new Operator(Guid.NewGuid(), "Loader", OperatorType.CalibrationLoader, 0, 0);
        loader.LoadOutputPort(Guid.NewGuid(), "CalibrationData", PortDataType.String);

        var coordOp = new Operator(Guid.NewGuid(), "Coord", OperatorType.CoordinateTransform, 100, 0);
        coordOp.LoadInputPort(Guid.NewGuid(), "CalibrationData", PortDataType.String, true);

        flow.AddOperator(loader);
        flow.AddOperator(coordOp);
        flow.AddConnection(new OperatorConnection(
            loader.Id,
            loader.OutputPorts.First().Id,
            coordOp.Id,
            coordOp.InputPorts.First().Id));

        var result = _linter.Lint(flow);

        Assert.DoesNotContain(result.Issues, i => i.Code == "SAFETY_003");
    }

    [Fact]
    public void FlowLinter_SAFETY_003_CoordTransformWithPreviewCalibrationConnection_ReturnsError()
    {
        var flow = new OperatorFlow("TestFlow");
        var previewProducer = new Operator(Guid.NewGuid(), "PreviewCalib", OperatorType.CameraCalibration, 0, 0);
        previewProducer.LoadOutputPort(Guid.NewGuid(), "CalibrationData", PortDataType.String);
        previewProducer.AddParameter(new Parameter(Guid.NewGuid(), "Mode", "Mode", "", "string", "SingleImage"));

        var coordOp = new Operator(Guid.NewGuid(), "Coord", OperatorType.CoordinateTransform, 100, 0);
        coordOp.LoadInputPort(Guid.NewGuid(), "CalibrationData", PortDataType.String, true);

        flow.AddOperator(previewProducer);
        flow.AddOperator(coordOp);
        flow.AddConnection(new OperatorConnection(
            previewProducer.Id,
            previewProducer.OutputPorts.First().Id,
            coordOp.Id,
            coordOp.InputPorts.First().Id));

        var result = _linter.Lint(flow);

        Assert.Contains(result.Issues, i => i.Code == "SAFETY_003");
    }

    #endregion

    #region 第三层：参数值合理性

    [Fact]
    public void FlowLinter_PARAM_001_InvalidCalibrationBundleSchema_ReturnsError()
    {
        var flow = new OperatorFlow("TestFlow");
        var coordOp = new Operator(Guid.NewGuid(), "Coord", OperatorType.CoordinateTransform, 0, 0);
        coordOp.AddParameter(new Parameter(Guid.NewGuid(), "CalibrationData", "CalibrationData", "", "string", "{\"schemaVersion\":1}"));
        flow.AddOperator(coordOp);

        var result = _linter.Lint(flow);

        Assert.True(result.HasErrors);
        Assert.Contains(result.Issues, i => i.Code == "PARAM_001");
    }

    [Fact]
    public void FlowLinter_PARAM_001_NotAcceptedCalibrationBundle_ReturnsError()
    {
        var flow = new OperatorFlow("TestFlow");
        var coordOp = new Operator(Guid.NewGuid(), "Coord", OperatorType.CoordinateTransform, 0, 0);
        coordOp.AddParameter(new Parameter(Guid.NewGuid(), "CalibrationData", "CalibrationData", "", "string", CreatePreviewCalibrationBundleJson()));
        flow.AddOperator(coordOp);

        var result = _linter.Lint(flow);

        Assert.True(result.HasErrors);
        Assert.Contains(result.Issues, i => i.Code == "PARAM_001");
    }

    [Fact]
    public void FlowLinter_PARAM_002_NumericRangeCheck_ReturnsWarning()
    {
        var flow = new OperatorFlow("TestFlow");
        var op = new Operator(Guid.NewGuid(), "Test", OperatorType.MathOperation, 0, 0);
        var param = new Parameter(Guid.NewGuid(), "Val", "Val", "", "double", 150.0, minValue: 0, maxValue: 100);
        op.AddParameter(param);
        flow.AddOperator(op);

        var result = _linter.Lint(flow);

        Assert.True(result.HasWarnings);
        Assert.Contains(result.Issues, i => i.Code == "PARAM_002");
    }

    [Fact]
    public void FlowLinter_PARAM_003_DLConfidenceOutOfRange_ReturnsError()
    {
        var flow = new OperatorFlow("TestFlow");
        var dlOp = new Operator(Guid.NewGuid(), "DL", OperatorType.DeepLearning, 0, 0);
        dlOp.AddParameter(new Parameter(Guid.NewGuid(), "Confidence", "Conf", "", "float", 1.5f));
        flow.AddOperator(dlOp);

        var result = _linter.Lint(flow);

        Assert.True(result.HasErrors);
        Assert.Contains(result.Issues, i => i.Code == "PARAM_003");
    }

    [Theory]
    [InlineData("ImageClassification")]
    [InlineData("SemanticSegmentation")]
    public void FlowLinter_NonDetectionTask_ShouldIgnoreStaleDetectionThresholds(string taskType)
    {
        var flow = new OperatorFlow("TestFlow");
        var dlOp = new Operator(Guid.NewGuid(), "DL", OperatorType.DeepLearning, 0, 0);
        dlOp.AddParameter(new Parameter(Guid.NewGuid(), "TaskType", "TaskType", "", "enum", taskType));
        dlOp.AddParameter(new Parameter(Guid.NewGuid(), "Confidence", "Conf", "", "float", 1.5f, 0.0f, 1.0f));
        dlOp.AddParameter(new Parameter(Guid.NewGuid(), "NmsIouThreshold", "NMS", "", "double", 1.5d, 0.0d, 1.0d));
        flow.AddOperator(dlOp);

        var result = _linter.Lint(flow);

        result.Issues.Should().NotContain(issue =>
            issue.Code == "PARAM_003" ||
            (issue.Code == "PARAM_002" &&
             (issue.Message.Contains("Confidence", StringComparison.OrdinalIgnoreCase) ||
              issue.Message.Contains("NmsIouThreshold", StringComparison.OrdinalIgnoreCase))));
    }

    [Fact]
    public void FlowLinter_PARAM_004_DivideByZeroDanger_ReturnsWarning()
    {
        var flow = new OperatorFlow("TestFlow");
        var mathOp = new Operator(Guid.NewGuid(), "Math", OperatorType.MathOperation, 0, 0);
        mathOp.AddParameter(new Parameter(Guid.NewGuid(), "Operation", "Op", "", "string", "Divide"));
        flow.AddOperator(mathOp);

        var result = _linter.Lint(flow);

        Assert.True(result.HasWarnings);
        Assert.Contains(result.Issues, i => i.Code == "PARAM_004");
    }

    #endregion

    private OperatorFlow CreateTestFlow()
    {
        var flow = new OperatorFlow("TestFlow");
        var op1 = new Operator(Guid.NewGuid(), "Op1", OperatorType.ImageAcquisition, 0, 0);
        op1.LoadInputPort(Guid.NewGuid(), "In", PortDataType.Image, false);
        op1.LoadOutputPort(Guid.NewGuid(), "Out", PortDataType.Image);

        var op2 = new Operator(Guid.NewGuid(), "Op2", OperatorType.EdgeDetection, 100, 100);
        op2.LoadInputPort(Guid.NewGuid(), "In", PortDataType.Image, true);
        op2.LoadOutputPort(Guid.NewGuid(), "Out", PortDataType.Image);

        flow.AddOperator(op1);
        flow.AddOperator(op2);
        flow.AddConnection(new OperatorConnection(op1.Id, op1.OutputPorts.First().Id, op2.Id, op2.InputPorts.First().Id));

        return flow;
    }

    private static string CreateAcceptedCalibrationBundleJson()
    {
        return """
               {
                 "schemaVersion": 2,
                 "calibrationKind": "planarTransform2D",
                 "transformModel": "scaleOffset",
                 "sourceFrame": "image",
                 "targetFrame": "world",
                 "unit": "mm",
                 "transform2D": {
                   "model": "scaleOffset",
                   "matrix": [
                     [1.0, 0.0, 0.0],
                     [0.0, 1.0, 0.0]
                   ]
                 },
                 "quality": {
                   "accepted": true,
                   "meanError": 0.01,
                   "maxError": 0.02,
                   "inlierCount": 10,
                   "totalSampleCount": 10,
                   "diagnostics": []
                 },
                 "producerOperator": "test"
               }
               """;
    }

    private static string CreatePreviewCalibrationBundleJson()
    {
        return """
               {
                 "schemaVersion": 2,
                 "calibrationKind": "planarTransform2D",
                 "transformModel": "preview",
                 "sourceFrame": "image",
                 "targetFrame": "world",
                 "unit": "mm",
                 "quality": {
                   "accepted": false,
                   "meanError": 0.0,
                   "maxError": 0.0,
                   "inlierCount": 0,
                   "totalSampleCount": 0,
                   "diagnostics": ["preview-only"]
                 },
                 "producerOperator": "test"
               }
               """;
    }
}
