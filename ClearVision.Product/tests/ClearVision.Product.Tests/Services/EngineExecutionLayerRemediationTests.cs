using System.Buffers.Binary;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.ProjectVariables;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using ClearVision.Product.Infrastructure.Services;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using OpenCvSharp;
using DetectionResult = ClearVision.Product.Core.ValueObjects.DetectionResult;

namespace ClearVision.Product.Tests.Services;

[TestClassification(
    TestDomain.Core,
    TestPurpose.Regression,
    TestLane.Pr,
    TestEvidenceType.Contract,
    TestOracleType.Contract,
    TestResourceRequirement.None,
    TestExpectedDuration.Fast,
    TestFlakyPolicy.Blocking,
    "product",
    Suites = "ServicesRegression")]
public sealed class EngineExecutionLayerRemediationTests
{
    #region 病灶 1 + 病灶 8b：快照像素安全归一化与 DebugOptions.ImageFormat 归一化贯通

    [Theory]
    [InlineData(".png", ".png")]
    [InlineData(".bmp", ".bmp")]
    [InlineData("BMP", ".bmp")]
    [InlineData("  .JPG  ", ".jpg")]
    [InlineData("jpeg", ".jpeg")]
    [InlineData(".webp", ".webp")]
    [InlineData(".tif", ".tif")]
    [InlineData(".tiff", ".tiff")]
    [InlineData("", ".png")]
    [InlineData(null, ".png")]
    [InlineData(".gif", ".png")]
    [InlineData("invalid", ".png")]
    public void DebugOptions_NormalizeImageFormat_ShouldSupportValidFormatsAndFallbackToPng(
        string? input,
        string expected)
    {
        var options = new DebugOptions
        {
            ImageFormat = input ?? string.Empty
        };

        // 属性自身保持原样可读（兼容 PreviewNodeEndpointsTests 断言）
        if (input != null)
        {
            options.ImageFormat.Should().Be(input);
        }

        DebugOptions.NormalizeImageFormat(input).Should().Be(expected);
        ImageWrapper.NormalizeSnapshotExtension(input).Should().Be(expected);
    }

    [Fact]
    public void NormalizeContiguousPixelsTo8Bit_TwoChannelFloatWithNaNAndInf_ShouldComputeMagnitudeAndMapFiniteRange()
    {
        // 4 个 2 通道 CV_32FC2 像素：(0,0)->0, (3,4)->5, (6,8)->10, (NaN,+Inf)->置 0 且不污染 [min,max]
        var complexSamples = new float[]
        {
            0f, 0f,
            3f, 4f,
            6f, 8f,
            float.NaN, float.PositiveInfinity
        };
        var rawBytes = WriteFloatsLittleEndian(complexSamples);

        var normalized = ImageWrapper.NormalizeContiguousPixelsTo8Bit(
            rawBytes,
            width: 2,
            height: 2,
            channels: 2,
            depth: MatType.CV_32F,
            out var outChannels);

        outChannels.Should().Be(1);
        normalized.Should().Equal(0, 128, 255, 0);
    }

    [Fact]
    public void NormalizeContiguousPixelsTo8Bit_NegativeToPositiveZScoreFloat_ShouldSpanFull8BitRange()
    {
        var samples = new float[] { -2.5f, 0.0f, 2.5f, float.NegativeInfinity };
        var rawBytes = WriteFloatsLittleEndian(samples);

        var normalized = ImageWrapper.NormalizeContiguousPixelsTo8Bit(
            rawBytes,
            width: 4,
            height: 1,
            channels: 1,
            depth: MatType.CV_32F,
            out var outChannels);

        outChannels.Should().Be(1);
        normalized.Should().Equal(0, 128, 255, 0);
    }

    [Fact]
    public void NormalizeContiguousPixelsTo8Bit_Signed16BitAndFlatImages_ShouldMapWithoutTruncationOrNaNLeak()
    {
        // CV_16S: [-400, 0, +400] -> [0, 128, 255]
        var signedBytes = new byte[6];
        BinaryPrimitives.WriteInt16LittleEndian(signedBytes.AsSpan(0, 2), -400);
        BinaryPrimitives.WriteInt16LittleEndian(signedBytes.AsSpan(2, 2), 0);
        BinaryPrimitives.WriteInt16LittleEndian(signedBytes.AsSpan(4, 2), 400);

        var normalizedSigned = ImageWrapper.NormalizeContiguousPixelsTo8Bit(
            signedBytes,
            width: 3,
            height: 1,
            channels: 1,
            depth: MatType.CV_16S,
            out var signedOutChannels);

        signedOutChannels.Should().Be(1);
        normalizedSigned.Should().Equal(0, 128, 255);

        // 平坦负值浮点图 -> 全 0
        var flatNegative = WriteFloatsLittleEndian([-3.0f, -3.0f]);
        ImageWrapper.NormalizeContiguousPixelsTo8Bit(flatNegative, 2, 1, 1, MatType.CV_32F, out _)
            .Should().Equal(0, 0);

        // 平坦 [0,1] 浮点概率图 0.5 -> 128
        var flatHalf = WriteFloatsLittleEndian([0.5f, 0.5f]);
        ImageWrapper.NormalizeContiguousPixelsTo8Bit(flatHalf, 2, 1, 1, MatType.CV_32F, out _)
            .Should().Equal(128, 128);

        // 全非有限值 -> 全 0
        var allNonFinite = WriteFloatsLittleEndian([float.NaN, float.PositiveInfinity]);
        ImageWrapper.NormalizeContiguousPixelsTo8Bit(allNonFinite, 2, 1, 1, MatType.CV_32F, out _)
            .Should().Equal(0, 0);
    }

    [Fact]
    public async Task ExecuteFlowDebugAsync_WithMatchingBmpHeaderBytes_ShouldRespectConfiguredBmpImageFormat()
    {
        var bmpStub = new byte[16];
        bmpStub[0] = 0x42; // 'B'
        bmpStub[1] = 0x4D; // 'M'
        bmpStub[2] = 16;

        var executor = Substitute.For<IOperatorExecutor>();
        executor.OperatorType.Returns(OperatorType.Thresholding);
        executor.ValidateParameters(Arg.Any<Operator>()).Returns(ValidationResult.Valid());
        executor.ExecuteAsync(Arg.Any<Operator>(), Arg.Any<Dictionary<string, object>?>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult(OperatorExecutionOutput.Success(new Dictionary<string, object>
            {
                ["Image"] = new ImageWrapper(bmpStub.ToArray())
            })));

        using var sut = new FlowExecutionService(
            [executor],
            NullLogger<FlowExecutionService>.Instance,
            new VariableContext());

        var flow = new OperatorFlow("BmpFormatFlow");
        var op = CreateOperator("Threshold", OperatorType.Thresholding);
        flow.AddOperator(op);

        var debugOptions = new DebugOptions
        {
            DebugSessionId = Guid.NewGuid(),
            ImageFormat = ".bmp",
            EnableIntermediateCache = true
        };

        var result = await sut.ExecuteFlowDebugAsync(flow, debugOptions);

        result.IsSuccess.Should().BeTrue();
        ((byte[])result.IntermediateResults[op.Id]["Image"]).Should().Equal(bmpStub);
        ((byte[])sut.GetDebugIntermediateResult(debugOptions.DebugSessionId, op.Id)!["Image"]).Should().Equal(bmpStub);
    }

    #endregion

    #region 病灶 2：失败算子的真实报错绝不被快照归一化异常覆盖

    [Fact]
    public async Task ExecuteFlowDebugAsync_WhenFailedOperatorContainsDisposedImageWrapper_ShouldPreserveRealOperatorErrorMessage()
    {
        const string expectedError = "STEREO_CALIBRATION_FAILED: insufficient valid chessboard pairs";

        var executor = Substitute.For<IOperatorExecutor>();
        executor.OperatorType.Returns(OperatorType.Thresholding);
        executor.ValidateParameters(Arg.Any<Operator>()).Returns(ValidationResult.Valid());
        executor.ExecuteAsync(Arg.Any<Operator>(), Arg.Any<Dictionary<string, object>?>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                var disposedWrapper = new ImageWrapper(new byte[] { 1, 2, 3 });
                disposedWrapper.Dispose();

                return Task.FromResult(new OperatorExecutionOutput
                {
                    IsSuccess = false,
                    ErrorMessage = expectedError,
                    OutputData = new Dictionary<string, object>
                    {
                        ["BrokenPreview"] = disposedWrapper,
                        ["DiagnosticStage"] = "CornerMatching"
                    }
                });
            });

        using var sut = new FlowExecutionService(
            [executor],
            NullLogger<FlowExecutionService>.Instance,
            new VariableContext());

        var flow = new OperatorFlow("FailurePreservationFlow");
        var op = CreateOperator("FailingOp", OperatorType.Thresholding);
        flow.AddOperator(op);

        var result = await sut.ExecuteFlowDebugAsync(flow, new DebugOptions());

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain(expectedError);
        result.ErrorMessage.Should().NotContain("流程执行异常");
        var debugOp = result.DebugOperatorResults.Should().ContainSingle().Subject;
        debugOp.IsSuccess.Should().BeFalse();
        debugOp.ErrorMessage.Should().Be(expectedError);
        debugOp.OutputSnapshot.Should().ContainKey("DiagnosticStage").WhoseValue.Should().Be("CornerMatching");
    }

    #endregion

    #region 病灶 3：OperatorBase 捕获 OpenCVException 时保留诊断前缀并透传清洗后的 ex.Message

    [Fact]
    public async Task OperatorBase_WhenOpenCVExceptionIsThrown_ShouldIncludeSanitizedMessageAndKeepDiagnosticStructure()
    {
        var executor = new ThrowingOpenCvTestOperator(
            "channels == 1 || channels == 3 || channels == 4\r\n   in function 'cv::imencode'");
        var op = CreateOperator("FreqPreview", OperatorType.Thresholding);

        var output = await executor.ExecuteAsync(op);

        output.IsSuccess.Should().BeFalse();
        output.ErrorMessage.Should().StartWith("IMAGE_RUNTIME_FAILURE: OperatorType=Thresholding; ExceptionType=OpenCVException; Message=");
        output.ErrorMessage.Should().Contain("channels == 1 || channels == 3 || channels == 4 in function 'cv::imencode'");
        output.ErrorMessage.Should().NotContain("\r").And.NotContain("\n");
        output.ErrorMessage.Should().Contain("Diagnostic=OpenCV rejected an input combination that was not admitted by the product contract.");
    }

    #endregion

    #region 病灶 4：调试缓存保留强类型运行时对象与多路扇出 ImageWrapper RefCount 平衡

    [Fact]
    public async Task ExecuteFlowDebugAsync_CacheReplay_ShouldPreserveStrongTypedDetectionListRegionAndTypedArraysForDownstream()
    {
        var upstreamRuns = 0;
        var downstreamRuns = 0;
        var seenTypes = new List<(object Detections, int ReceivedDetectionCount, string FirstLabelBeforeMutation, double FirstScoreBeforeMutation, object Region, object Position, object Scores)>();

        var upstreamExecutor = Substitute.For<IOperatorExecutor>();
        upstreamExecutor.OperatorType.Returns(OperatorType.DeepLearning);
        upstreamExecutor.ValidateParameters(Arg.Any<Operator>()).Returns(ValidationResult.Valid());
        upstreamExecutor.ExecuteAsync(Arg.Any<Operator>(), Arg.Any<Dictionary<string, object>?>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                upstreamRuns++;
                var detections = new DetectionList(
                [
                    new DetectionResult("Pin_A", 0.92f, 10f, 20f, 30f, 40f),
                    new DetectionResult("Pin_B", 0.85f, 50f, 60f, 25f, 35f)
                ]);
                var region = new Region([new RunLength(2, 4, 8), new RunLength(3, 5, 9)]);
                var position = new Position(12.5, -34.25);
                var scores = new double[] { -1.25, 0.0, 3.75 };

                return Task.FromResult(OperatorExecutionOutput.Success(new Dictionary<string, object>
                {
                    ["Detections"] = detections,
                    ["Region"] = region,
                    ["Center"] = position,
                    ["Scores"] = scores
                }));
            });

        var downstreamExecutor = Substitute.For<IOperatorExecutor>();
        downstreamExecutor.OperatorType.Returns(OperatorType.ResultJudgment);
        downstreamExecutor.ValidateParameters(Arg.Any<Operator>()).Returns(ValidationResult.Valid());
        downstreamExecutor.ExecuteAsync(Arg.Any<Operator>(), Arg.Any<Dictionary<string, object>?>(), Arg.Any<CancellationToken>())
            .Returns(callInfo =>
            {
                downstreamRuns++;
                var inputs = callInfo.ArgAt<Dictionary<string, object>>(1);
                var detObj = inputs["Detections"];
                var regObj = inputs["Region"];
                var posObj = inputs["Center"];
                var scoresObj = inputs["Scores"];
                var preCount = (detObj as DetectionList)?.Count ?? -1;
                var preLabel = (detObj as DetectionList)?.Detections.FirstOrDefault()?.Label ?? string.Empty;
                var preScore = (scoresObj as double[])?[0] ?? double.NaN;
                seenTypes.Add((detObj, preCount, preLabel, preScore, regObj, posObj, scoresObj));

                // 故意在下游原地污染收到的集合，验证缓存副本具备深拷贝隔离
                if (detObj is DetectionList dl)
                {
                    dl.Detections[0].Label = "MUTATED_BY_DOWNSTREAM";
                    dl.Add(new DetectionResult("Injected", 0.1f, 0, 0, 1, 1));
                }

                if (scoresObj is double[] arr)
                {
                    arr[0] = 9999.0;
                }

                return Task.FromResult(OperatorExecutionOutput.Success(new Dictionary<string, object>
                {
                    ["Accepted"] = detObj is DetectionList && regObj is Region && posObj is Position && scoresObj is double[]
                }));
            });

        using var sut = new FlowExecutionService(
            [upstreamExecutor, downstreamExecutor],
            NullLogger<FlowExecutionService>.Instance,
            new VariableContext());

        var flow = new OperatorFlow("StrongTypeCacheReplayFlow");
        var upstream = new Operator(Guid.NewGuid(), "Detector", OperatorType.DeepLearning, 0, 0);
        var detOutPort = Guid.NewGuid();
        var regOutPort = Guid.NewGuid();
        var posOutPort = Guid.NewGuid();
        var scoreOutPort = Guid.NewGuid();
        upstream.LoadOutputPort(detOutPort, "Detections", PortDataType.DetectionList);
        upstream.LoadOutputPort(regOutPort, "Region", PortDataType.Region);
        upstream.LoadOutputPort(posOutPort, "Center", PortDataType.Point);
        upstream.LoadOutputPort(scoreOutPort, "Scores", PortDataType.Any);

        var downstream = new Operator(Guid.NewGuid(), "Judge", OperatorType.ResultJudgment, 100, 0);
        var detInPort = Guid.NewGuid();
        var regInPort = Guid.NewGuid();
        var posInPort = Guid.NewGuid();
        var scoreInPort = Guid.NewGuid();
        downstream.LoadInputPort(detInPort, "Detections", PortDataType.DetectionList, true);
        downstream.LoadInputPort(regInPort, "Region", PortDataType.Region, true);
        downstream.LoadInputPort(posInPort, "Center", PortDataType.Point, true);
        downstream.LoadInputPort(scoreInPort, "Scores", PortDataType.Any, true);
        downstream.AddParameter(new Parameter(Guid.NewGuid(), "Revision", "Revision", string.Empty, "int", 1));

        flow.AddOperator(upstream);
        flow.AddOperator(downstream);
        flow.AddConnection(new OperatorConnection(upstream.Id, detOutPort, downstream.Id, detInPort));
        flow.AddConnection(new OperatorConnection(upstream.Id, regOutPort, downstream.Id, regInPort));
        flow.AddConnection(new OperatorConnection(upstream.Id, posOutPort, downstream.Id, posInPort));
        flow.AddConnection(new OperatorConnection(upstream.Id, scoreOutPort, downstream.Id, scoreInPort));

        var debugOptions = new DebugOptions
        {
            DebugSessionId = Guid.NewGuid(),
            EnableIntermediateCache = true
        };

        var firstRun = await sut.ExecuteFlowDebugAsync(flow, debugOptions);
        downstream.UpdateParameter("Revision", 2);
        var secondRun = await sut.ExecuteFlowDebugAsync(flow, debugOptions);
        downstream.UpdateParameter("Revision", 3);
        var thirdRun = await sut.ExecuteFlowDebugAsync(flow, debugOptions);

        firstRun.IsSuccess.Should().BeTrue(firstRun.ErrorMessage);
        secondRun.IsSuccess.Should().BeTrue(secondRun.ErrorMessage);
        thirdRun.IsSuccess.Should().BeTrue(thirdRun.ErrorMessage);
        upstreamRuns.Should().Be(1, "upstream should hit debug cache on second and third runs");
        downstreamRuns.Should().Be(3);

        foreach (var item in seenTypes)
        {
            item.Detections.Should().BeOfType<DetectionList>();
            item.Region.Should().BeOfType<Region>();
            item.Position.Should().BeOfType<Position>();
            item.Scores.Should().BeOfType<double[]>();
        }

        // 第二次和第三次命中回放进入下游前，均应保持原始未污染数据
        seenTypes[2].ReceivedDetectionCount.Should().Be(2);
        seenTypes[2].FirstLabelBeforeMutation.Should().Be("Pin_A");
        seenTypes[2].FirstScoreBeforeMutation.Should().Be(-1.25);
        ((Region)seenTypes[2].Region).Area.Should().Be(10);
        ((Position)seenTypes[2].Position).Y.Should().Be(-34.25);

        // UI 快照侧（IntermediateResults 与 GetDebugIntermediateResult）仍为归一化结构
        secondRun.IntermediateResults[upstream.Id]["Center"].Should().BeAssignableTo<IDictionary<string, object?>>();
        sut.GetDebugIntermediateResult(debugOptions.DebugSessionId, upstream.Id)!["Detections"].Should().BeOfType<JsonElement>();
    }

    [Fact]
    public async Task ExecuteFlowDebugAsync_WhenCachedImageWrapperFansOutToTwoOperatorBaseConsumers_ShouldApplyFanOutRefCounts()
    {
        var upstreamRuns = 0;
        var upstreamExecutor = Substitute.For<IOperatorExecutor>();
        upstreamExecutor.OperatorType.Returns(OperatorType.ImageAcquisition);
        upstreamExecutor.ValidateParameters(Arg.Any<Operator>()).Returns(ValidationResult.Valid());
        upstreamExecutor.ExecuteAsync(Arg.Any<Operator>(), Arg.Any<Dictionary<string, object>?>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                upstreamRuns++;
                return Task.FromResult(OperatorExecutionOutput.Success(new Dictionary<string, object>
                {
                    ["Image"] = new ImageWrapper(new byte[] { 42, 43, 44, 45 })
                }));
            });

        var consumerAExecutor = new UndecodedImageWrapperConsumerOperator(OperatorType.Thresholding);
        var consumerBExecutor = new UndecodedImageWrapperConsumerOperator(OperatorType.ResultJudgment);

        using var sut = new FlowExecutionService(
            [upstreamExecutor, consumerAExecutor, consumerBExecutor],
            NullLogger<FlowExecutionService>.Instance,
            new VariableContext());

        var flow = new OperatorFlow("FanOutCacheReplayFlow");
        var source = new Operator(Guid.NewGuid(), "Source", OperatorType.ImageAcquisition, 0, 0);
        var sourceOutPort = Guid.NewGuid();
        source.LoadOutputPort(sourceOutPort, "Image", PortDataType.Image);

        var consumerA = new Operator(Guid.NewGuid(), "ConsumerA", OperatorType.Thresholding, 100, 0);
        var inPortA = Guid.NewGuid();
        consumerA.LoadInputPort(inPortA, "Image", PortDataType.Image, true);
        consumerA.AddParameter(new Parameter(Guid.NewGuid(), "Step", "Step", string.Empty, "int", 1));

        var consumerB = new Operator(Guid.NewGuid(), "ConsumerB", OperatorType.ResultJudgment, 100, 100);
        var inPortB = Guid.NewGuid();
        consumerB.LoadInputPort(inPortB, "Image", PortDataType.Image, true);
        consumerB.AddParameter(new Parameter(Guid.NewGuid(), "Step", "Step", string.Empty, "int", 1));

        flow.AddOperator(source);
        flow.AddOperator(consumerA);
        flow.AddOperator(consumerB);
        flow.AddConnection(new OperatorConnection(source.Id, sourceOutPort, consumerA.Id, inPortA));
        flow.AddConnection(new OperatorConnection(source.Id, sourceOutPort, consumerB.Id, inPortB));

        var debugOptions = new DebugOptions
        {
            DebugSessionId = Guid.NewGuid(),
            EnableIntermediateCache = true
        };

        var first = await sut.ExecuteFlowDebugAsync(flow, debugOptions);
        consumerA.UpdateParameter("Step", 2);
        consumerB.UpdateParameter("Step", 2);
        var second = await sut.ExecuteFlowDebugAsync(flow, debugOptions);

        first.IsSuccess.Should().BeTrue(first.ErrorMessage);
        second.IsSuccess.Should().BeTrue(second.ErrorMessage);
        upstreamRuns.Should().Be(1, "Source must be replayed from debug cache");
        consumerAExecutor.ExecuteCount.Should().Be(2);
        consumerBExecutor.ExecuteCount.Should().Be(2);
        second.IntermediateResults[consumerA.Id]["ByteLength"].Should().Be(4);
        second.IntermediateResults[consumerB.Id]["ByteLength"].Should().Be(4);
    }

    [Fact]
    public void EstimateDebugCacheSize_ShouldAccuratelyMeasureDetectionListRegionAndPrimitiveArrays()
    {
        var detections = new DetectionList(
            Enumerable.Range(0, 20).Select(i => new DetectionResult($"Defect_{i}", 0.9f, 1, 2, 3, 4)));
        var region = new Region(Enumerable.Range(0, 100).Select(y => new RunLength(y, 0, 50)));
        var floatArray = new float[1024];

        FlowExecutionService.EstimateDebugCacheSize(detections).Should().BeGreaterThan(20 * 64);
        FlowExecutionService.EstimateDebugCacheSize(region).Should().Be(48L + (100L * 12L));
        FlowExecutionService.EstimateDebugCacheSize(floatArray).Should().Be(1024L * sizeof(float));
    }

    #endregion

    #region 病灶 5：Run 与 Project 作用域变量算子一律禁用调试缓存

    [Fact]
    public async Task ExecuteFlowDebugAsync_RunScopeVariablesWithoutProjectContext_ShouldNeverCacheReadWriteOrIncrement()
    {
        var variableContext = new VariableContext();
        var accessor = new ProjectVariableExecutionContextAccessor();
        var writeExecutor = new VariableWriteOperator(NullLogger<VariableWriteOperator>.Instance, variableContext, accessor);
        var incrementExecutor = new VariableIncrementOperator(NullLogger<VariableIncrementOperator>.Instance, variableContext, accessor);
        var readExecutor = new VariableReadOperator(NullLogger<VariableReadOperator>.Instance, variableContext, accessor);

        using var sut = new FlowExecutionService(
            [writeExecutor, incrementExecutor, readExecutor],
            NullLogger<FlowExecutionService>.Instance,
            variableContext,
            accessor);

        var flow = new OperatorFlow("RunScopeVariableNoCacheFlow");
        var incOp = new Operator(Guid.NewGuid(), "IncRunCounter", OperatorType.VariableIncrement, 0, 0);
        incOp.AddParameter(new Parameter(Guid.NewGuid(), "Scope", "Scope", string.Empty, "enum", "Run"));
        incOp.AddParameter(new Parameter(Guid.NewGuid(), "VariableName", "VariableName", string.Empty, "string", "RunHits"));
        incOp.AddParameter(new Parameter(Guid.NewGuid(), "Delta", "Delta", string.Empty, "int", 1));

        var readOp = new Operator(Guid.NewGuid(), "ReadRunCounter", OperatorType.VariableRead, 100, 0);
        readOp.AddParameter(new Parameter(Guid.NewGuid(), "Scope", "Scope", string.Empty, "enum", "Run"));
        readOp.AddParameter(new Parameter(Guid.NewGuid(), "VariableName", "VariableName", string.Empty, "string", "RunHits"));
        readOp.AddParameter(new Parameter(Guid.NewGuid(), "DataType", "DataType", string.Empty, "enum", "Int"));

        flow.AddOperator(incOp);
        flow.AddOperator(readOp);

        var debugOptions = new DebugOptions
        {
            DebugSessionId = Guid.NewGuid(),
            EnableIntermediateCache = true
        };

        var run1 = await sut.ExecuteFlowDebugAsync(flow, debugOptions);
        var run2 = await sut.ExecuteFlowDebugAsync(flow, debugOptions);
        variableContext.SetValue("RunHits", 40L);
        var run3 = await sut.ExecuteFlowDebugAsync(flow, debugOptions);

        run1.IsSuccess.Should().BeTrue(run1.ErrorMessage);
        run2.IsSuccess.Should().BeTrue(run2.ErrorMessage);
        run3.IsSuccess.Should().BeTrue(run3.ErrorMessage);

        Convert.ToInt64(run1.IntermediateResults[readOp.Id]["Value"]).Should().Be(1L);
        Convert.ToInt64(run2.IntermediateResults[readOp.Id]["Value"]).Should().Be(2L);
        Convert.ToInt64(run3.IntermediateResults[readOp.Id]["Value"]).Should().Be(41L);

        sut.GetDebugIntermediateResult(debugOptions.DebugSessionId, incOp.Id).Should().BeNull();
        sut.GetDebugIntermediateResult(debugOptions.DebugSessionId, readOp.Id).Should().BeNull();

        // 同时验证 Run 作用域 VariableWrite 同样不落入调试缓存
        var writeFlow = new OperatorFlow("RunScopeWriteFlow");
        var writeOp = new Operator(Guid.NewGuid(), "WriteRunFlag", OperatorType.VariableWrite, 0, 0);
        writeOp.AddParameter(new Parameter(Guid.NewGuid(), "Scope", "Scope", string.Empty, "enum", "Run"));
        writeOp.AddParameter(new Parameter(Guid.NewGuid(), "VariableName", "VariableName", string.Empty, "string", "Flag"));
        writeOp.AddParameter(new Parameter(Guid.NewGuid(), "Value", "Value", string.Empty, "string", "Ready"));
        writeOp.AddParameter(new Parameter(Guid.NewGuid(), "DataType", "DataType", string.Empty, "enum", "String"));
        writeFlow.AddOperator(writeOp);

        var writeResult = await sut.ExecuteFlowDebugAsync(writeFlow, debugOptions);
        writeResult.IsSuccess.Should().BeTrue(writeResult.ErrorMessage);
        sut.GetDebugIntermediateResult(debugOptions.DebugSessionId, writeOp.Id).Should().BeNull();
    }

    #endregion

    #region 病灶 6：文件源/目录换样张后缓存指纹自动失效

    [Fact]
    public async Task ExecuteFlowDebugAsync_WhenLocalFileSampleIsOverwrittenAtSamePath_ShouldInvalidateCacheImmediately()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"cv-engine-fp-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var samplePath = Path.Combine(tempDir, "sample.bin");

        try
        {
            await File.WriteAllBytesAsync(samplePath, [1, 2, 3, 4]);

            var executeCount = 0;
            var executor = Substitute.For<IOperatorExecutor>();
            executor.OperatorType.Returns(OperatorType.ImageAcquisition);
            executor.ValidateParameters(Arg.Any<Operator>()).Returns(ValidationResult.Valid());
            executor.ExecuteAsync(Arg.Any<Operator>(), Arg.Any<Dictionary<string, object>?>(), Arg.Any<CancellationToken>())
                .Returns(async callInfo =>
                {
                    executeCount++;
                    var op = callInfo.ArgAt<Operator>(0);
                    var path = op.Parameters.Single(p => p.Name == "FilePath").GetValue()!.ToString()!;
                    var content = await File.ReadAllBytesAsync(path);
                    return OperatorExecutionOutput.Success(new Dictionary<string, object>
                    {
                        ["Image"] = content
                    });
                });

            using var sut = new FlowExecutionService(
                [executor],
                NullLogger<FlowExecutionService>.Instance,
                new VariableContext());

            var flow = new OperatorFlow("FileSampleReplacementFlow");
            var acq = new Operator(Guid.NewGuid(), "FileSource", OperatorType.ImageAcquisition, 0, 0);
            acq.AddParameter(new Parameter(Guid.NewGuid(), "FilePath", "FilePath", string.Empty, "file", samplePath));
            flow.AddOperator(acq);

            var debugOptions = new DebugOptions
            {
                DebugSessionId = Guid.NewGuid(),
                EnableIntermediateCache = true
            };

            var first = await sut.ExecuteFlowDebugAsync(flow, debugOptions);
            ((byte[])first.IntermediateResults[acq.Id]["Image"]).Should().Equal(1, 2, 3, 4);
            executeCount.Should().Be(1);

            // 未换样张再次调试：应命中缓存
            var cached = await sut.ExecuteFlowDebugAsync(flow, debugOptions);
            ((byte[])cached.IntermediateResults[acq.Id]["Image"]).Should().Equal(1, 2, 3, 4);
            executeCount.Should().Be(1);

            // 同路径同字节长度原地替换样张：指纹必须变化并重新读取新文件
            await File.WriteAllBytesAsync(samplePath, [9, 8, 7, 6]);
            var afterReplace = await sut.ExecuteFlowDebugAsync(flow, debugOptions);
            ((byte[])afterReplace.IntermediateResults[acq.Id]["Image"]).Should().Equal(9, 8, 7, 6);
            executeCount.Should().Be(2);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void CreateDebugCacheFingerprint_DirectoryChangesAndInvalidPaths_ShouldDetectUpdatesAndNeverThrow()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"cv-engine-dir-fp-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            var op = new Operator(Guid.NewGuid(), "CalibDir", OperatorType.CameraCalibration, 0, 0);
            op.AddParameter(new Parameter(Guid.NewGuid(), "DirectoryPath", "DirectoryPath", string.Empty, "string", tempDir));
            op.AddParameter(new Parameter(Guid.NewGuid(), "BrokenFilePath", "BrokenFilePath", string.Empty, "file", "\0invalid_path"));

            var fpEmpty = FlowExecutionService.CreateDebugCacheFingerprint(op, new Dictionary<string, object>());

            File.WriteAllBytes(Path.Combine(tempDir, "board_01.png"), [10, 20, 30]);
            var fpWithFile = FlowExecutionService.CreateDebugCacheFingerprint(op, new Dictionary<string, object>());

            fpWithFile.Should().NotBe(fpEmpty);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    #endregion

    #region 病灶 7：AnomalyDetection 训练模式落盘标记 FileWrite 并被预览/调试拦截

    [Theory]
    [InlineData("train", "SaveFeatureBankPath", "bank_out.json", true, "SaveFeatureBankPath")]
    [InlineData("train", "FeatureBankPath", "bank_inplace.json", true, "FeatureBankPath")]
    [InlineData("  TRAIN | 训练模式  ", "ModelId", "patchcore_screw_v1", true, "ModelId")]
    [InlineData("inference", "SaveFeatureBankPath", "explicit_save.json", true, "SaveFeatureBankPath")]
    [InlineData("inference", "FeatureBankPath", "readonly_bank.json", false, null)]
    [InlineData("inference", "ModelId", "readonly_model_id", false, null)]
    [InlineData("train", "Threshold", "0.35", false, null)]
    public void ExecutionSideEffectCatalog_AnomalyDetection_ShouldMarkFileWriteWheneverTrainModeResolvesSaveTarget(
        string mode,
        string paramName,
        string paramValue,
        bool expectedFileWrite,
        string? expectedCapabilityParam)
    {
        var op = new Operator(Guid.NewGuid(), "Anomaly", OperatorType.AnomalyDetection, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), "Mode", "Mode", string.Empty, "enum", mode));
        op.AddParameter(new Parameter(Guid.NewGuid(), paramName, paramName, string.Empty, "string", paramValue));

        var capabilities = ExecutionSideEffectCatalog.GetCapabilities(op);

        capabilities.HasFlag(ExecutionSideEffect.FileWrite).Should().Be(expectedFileWrite);
        if (expectedFileWrite)
        {
            ExecutionSideEffectCatalog.GetCapabilityParameterName(op, ExecutionSideEffect.FileWrite)
                .Should().Be(expectedCapabilityParam);

            ExecutionSideEffectPolicy.For(ExecutionRunMode.Preview).Validate(op)
                .Should().ContainSingle(v => v.Capability.HasFlag(ExecutionSideEffect.FileWrite));
            ExecutionSideEffectPolicy.For(ExecutionRunMode.Debug).Validate(op)
                .Should().ContainSingle(v => v.Capability.HasFlag(ExecutionSideEffect.FileWrite));
        }
        else
        {
            ExecutionSideEffectPolicy.For(ExecutionRunMode.Preview).Validate(op).Should().BeEmpty();
            ExecutionSideEffectPolicy.For(ExecutionRunMode.Debug).Validate(op).Should().BeEmpty();
        }
    }

    #endregion

    #region 病灶 8a / 8c / 8d：超大集合归一化截断、建议端点图像载荷提取、ResultOutput 非 JSON 友好值容错

    [Fact]
    public async Task ExecuteFlowDebugAsync_WhenOperatorOutputsHugeCollection_ShouldTruncateSnapshotAtCapWithoutBreakingDownstream()
    {
        var totalItems = FlowExecutionService.MaxNormalizedCollectionItems + 1500;
        var downstreamSeenCount = 0;

        var upstreamExecutor = Substitute.For<IOperatorExecutor>();
        upstreamExecutor.OperatorType.Returns(OperatorType.Thresholding);
        upstreamExecutor.ValidateParameters(Arg.Any<Operator>()).Returns(ValidationResult.Valid());
        upstreamExecutor.ExecuteAsync(Arg.Any<Operator>(), Arg.Any<Dictionary<string, object>?>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult(OperatorExecutionOutput.Success(new Dictionary<string, object>
            {
                ["ContourPoints"] = Enumerable.Range(0, totalItems).ToList()
            })));

        var downstreamExecutor = Substitute.For<IOperatorExecutor>();
        downstreamExecutor.OperatorType.Returns(OperatorType.ResultJudgment);
        downstreamExecutor.ValidateParameters(Arg.Any<Operator>()).Returns(ValidationResult.Valid());
        downstreamExecutor.ExecuteAsync(Arg.Any<Operator>(), Arg.Any<Dictionary<string, object>?>(), Arg.Any<CancellationToken>())
            .Returns(callInfo =>
            {
                var inputs = callInfo.ArgAt<Dictionary<string, object>>(1);
                downstreamSeenCount = ((List<int>)inputs["ContourPoints"]).Count;
                return Task.FromResult(OperatorExecutionOutput.Success(new Dictionary<string, object>
                {
                    ["Count"] = downstreamSeenCount
                }));
            });

        using var sut = new FlowExecutionService(
            [upstreamExecutor, downstreamExecutor],
            NullLogger<FlowExecutionService>.Instance,
            new VariableContext());

        var flow = new OperatorFlow("HugeCollectionCapFlow");
        var upstream = new Operator(Guid.NewGuid(), "Contours", OperatorType.Thresholding, 0, 0);
        var outPort = Guid.NewGuid();
        upstream.LoadOutputPort(outPort, "ContourPoints", PortDataType.Any);

        var downstream = new Operator(Guid.NewGuid(), "Judge", OperatorType.ResultJudgment, 100, 0);
        var inPort = Guid.NewGuid();
        downstream.LoadInputPort(inPort, "ContourPoints", PortDataType.Any, true);

        flow.AddOperator(upstream);
        flow.AddOperator(downstream);
        flow.AddConnection(new OperatorConnection(upstream.Id, outPort, downstream.Id, inPort));

        var result = await sut.ExecuteFlowDebugAsync(flow, new DebugOptions());

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        downstreamSeenCount.Should().Be(totalItems, "runtime downstream port must still receive full collection");
        var snapshotList = result.IntermediateResults[upstream.Id]["ContourPoints"]
            .Should().BeAssignableTo<IReadOnlyCollection<object?>>().Subject;
        snapshotList.Count.Should().Be(FlowExecutionService.MaxNormalizedCollectionItems);
        var outputSnapshotList = result.DebugOperatorResults[0].OutputSnapshot!["ContourPoints"]
            .Should().BeAssignableTo<IReadOnlyCollection<object?>>().Subject;
        outputSnapshotList.Count.Should().Be(FlowExecutionService.MaxNormalizedCollectionItems);
        var publicOperatorOutputList = result.DebugOperatorResults[0].OutputData!["ContourPoints"]
            .Should().BeAssignableTo<IReadOnlyCollection<object?>>().Subject;
        publicOperatorOutputList.Count.Should().Be(totalItems, "public OperatorExecutionResult.OutputData must retain complete collection");
    }

    [Fact]
    public async Task ExecuteFlowAsync_WhenFinalOutputExceedsSnapshotCap_ShouldRetainCompletePublicOutputCollection()
    {
        var totalItems = FlowExecutionService.MaxNormalizedCollectionItems + 1200;

        var contourExec = Substitute.For<IOperatorExecutor>();
        contourExec.OperatorType.Returns(OperatorType.ContourDetection);
        contourExec.ValidateParameters(Arg.Any<Operator>()).Returns(ValidationResult.Valid());
        contourExec.ExecuteAsync(Arg.Any<Operator>(), Arg.Any<Dictionary<string, object>?>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult(OperatorExecutionOutput.Success(new Dictionary<string, object>
            {
                ["Contours"] = Enumerable.Range(0, totalItems).ToList(),
                ["Count"] = totalItems
            })));

        using var sut = new FlowExecutionService(
            [contourExec],
            NullLogger<FlowExecutionService>.Instance,
            new VariableContext());

        var flow = new OperatorFlow("FormalUntruncatedOutputFlow");
        var op = new Operator(Guid.NewGuid(), "FindContours", OperatorType.ContourDetection, 0, 0);
        op.LoadOutputPort(Guid.NewGuid(), "Contours", PortDataType.Any);
        flow.AddOperator(op);

        var formalResult = await sut.ExecuteFlowAsync(flow);
        formalResult.IsSuccess.Should().BeTrue(formalResult.ErrorMessage);
        var formalList = formalResult.OutputData!["Contours"]
            .Should().BeAssignableTo<IReadOnlyCollection<object?>>().Subject;
        formalList.Count.Should().Be(totalItems);

        var debugSessionId = Guid.NewGuid();
        var debugResult = await sut.ExecuteFlowDebugAsync(flow, new DebugOptions { DebugSessionId = debugSessionId });
        debugResult.IsSuccess.Should().BeTrue(debugResult.ErrorMessage);
        var debugPublicList = debugResult.OutputData!["Contours"]
            .Should().BeAssignableTo<IReadOnlyCollection<object?>>().Subject;
        debugPublicList.Count.Should().Be(totalItems);
        var intermediateBounded = sut.GetDebugIntermediateResult(debugSessionId, op.Id)!["Contours"]
            .Should().BeAssignableTo<IReadOnlyCollection<object?>>().Subject;
        intermediateBounded.Count.Should().Be(FlowExecutionService.MaxNormalizedCollectionItems);
    }

    [Fact]
    public async Task ExecuteFlowDebugAsync_WhenOperatorEmitsTypedImageWrapperCollections_ShouldCacheAndReplayTypedCollections()
    {
        var pngBytes1 = new byte[] { 137, 80, 78, 71, 13, 10, 26, 10, 1 };
        var pngBytes2 = new byte[] { 137, 80, 78, 71, 13, 10, 26, 10, 2 };
        var upstreamExecCount = 0;
        var downstreamObservedTileCounts = new List<int>();

        var tilingExec = Substitute.For<IOperatorExecutor>();
        tilingExec.OperatorType.Returns(OperatorType.ImageTiling);
        tilingExec.ValidateParameters(Arg.Any<Operator>()).Returns(ValidationResult.Valid());
        tilingExec.ExecuteAsync(Arg.Any<Operator>(), Arg.Any<Dictionary<string, object>?>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                Interlocked.Increment(ref upstreamExecCount);
                return Task.FromResult(OperatorExecutionOutput.Success(new Dictionary<string, object>
                {
                    ["Tiles"] = new List<ImageWrapper>
                    {
                        new(pngBytes1.ToArray()),
                        new(pngBytes2.ToArray())
                    },
                    ["TileArray"] = new[]
                    {
                        new ImageWrapper(pngBytes1.ToArray())
                    },
                    ["TileMap"] = new Dictionary<string, ImageWrapper>
                    {
                        ["Primary"] = new(pngBytes2.ToArray())
                    }
                }));
            });

        var consumerExec = Substitute.For<IOperatorExecutor>();
        consumerExec.OperatorType.Returns(OperatorType.ResultJudgment);
        consumerExec.ValidateParameters(Arg.Any<Operator>()).Returns(ValidationResult.Valid());
        consumerExec.ExecuteAsync(Arg.Any<Operator>(), Arg.Any<Dictionary<string, object>?>(), Arg.Any<CancellationToken>())
            .Returns(callInfo =>
            {
                var inputs = callInfo.ArgAt<Dictionary<string, object>>(1);
                var tiles = inputs["Tiles"].Should().BeOfType<List<ImageWrapper>>().Subject;
                tiles.Should().HaveCount(2);
                tiles[0].GetBytes().Should().Equal(pngBytes1);
                tiles[1].GetBytes().Should().Equal(pngBytes2);
                downstreamObservedTileCounts.Add(tiles.Count);
                return Task.FromResult(OperatorExecutionOutput.Success(new Dictionary<string, object>
                {
                    ["TileCount"] = tiles.Count
                }));
            });

        using var sut = new FlowExecutionService(
            [tilingExec, consumerExec],
            NullLogger<FlowExecutionService>.Instance,
            new VariableContext());

        var flow = new OperatorFlow("ImageTilingCacheReplayFlow");
        var tilingOp = new Operator(Guid.NewGuid(), "Tiling", OperatorType.ImageTiling, 0, 0);
        var tilesOutPort = Guid.NewGuid();
        tilingOp.LoadOutputPort(tilesOutPort, "Tiles", PortDataType.Any);

        var consumerOp = new Operator(Guid.NewGuid(), "TileConsumer", OperatorType.ResultJudgment, 160, 0);
        var tilesInPort = Guid.NewGuid();
        consumerOp.LoadInputPort(tilesInPort, "Tiles", PortDataType.Any, true);
        consumerOp.AddParameter(new Parameter(Guid.NewGuid(), "RunTag", "RunTag", string.Empty, "string", "pass-1"));

        flow.AddOperator(tilingOp);
        flow.AddOperator(consumerOp);
        flow.AddConnection(new OperatorConnection(tilingOp.Id, tilesOutPort, consumerOp.Id, tilesInPort));

        var sessionId = Guid.NewGuid();
        var firstRun = await sut.ExecuteFlowDebugAsync(flow, new DebugOptions
        {
            DebugSessionId = sessionId,
            EnableIntermediateCache = true
        });
        firstRun.IsSuccess.Should().BeTrue(firstRun.ErrorMessage);
        upstreamExecCount.Should().Be(1);

        // Modify downstream parameter so upstream hits debug cache and replays List<ImageWrapper>
        consumerOp.Parameters[0].SetValue("pass-2");
        var secondRun = await sut.ExecuteFlowDebugAsync(flow, new DebugOptions
        {
            DebugSessionId = sessionId,
            EnableIntermediateCache = true
        });
        secondRun.IsSuccess.Should().BeTrue(secondRun.ErrorMessage);
        upstreamExecCount.Should().Be(1, "cached ImageTiling output should replay without re-executing upstream");
        downstreamObservedTileCounts.Should().Equal(2, 2);

        var cachedSnapshot = sut.GetDebugIntermediateResult(sessionId, tilingOp.Id);
        cachedSnapshot.Should().NotBeNull();
        var snapshotTiles = cachedSnapshot!["Tiles"].Should().BeAssignableTo<IReadOnlyList<object?>>().Subject;
        snapshotTiles.Should().HaveCount(2);
        snapshotTiles[0].Should().BeOfType<byte[]>().Which.Should().Equal(pngBytes1);
    }

    [Fact]
    public async Task ExecuteFlowDebugAsync_WhenLargeCollectionDiffersAfterItem65536_ShouldNotReplayStaleCachedResult()
    {
        const int largeCount = 65537;
        var listRun1 = Enumerable.Range(0, largeCount).ToList();
        var listRun2 = Enumerable.Range(0, largeCount).ToList();
        listRun2[largeCount - 1] = 999_999;

        var resultOp = new Operator(Guid.NewGuid(), "ResultOut", OperatorType.ResultOutput, 0, 0);
        var dataInPort = Guid.NewGuid();
        resultOp.LoadInputPort(dataInPort, "Data", PortDataType.Any, false);
        var dataOutPort = Guid.NewGuid();
        resultOp.LoadOutputPort(dataOutPort, "Data", PortDataType.Any);
        resultOp.AddParameter(new Parameter(Guid.NewGuid(), "Format", "Format", string.Empty, "enum", "JSON"));
        resultOp.AddParameter(new Parameter(Guid.NewGuid(), "SaveToFile", "SaveToFile", string.Empty, "bool", false));

        var fp1 = FlowExecutionService.CreateDebugCacheFingerprint(
            resultOp,
            new Dictionary<string, object> { ["Data"] = listRun1 });
        var fp2 = FlowExecutionService.CreateDebugCacheFingerprint(
            resultOp,
            new Dictionary<string, object> { ["Data"] = listRun2 });
        fp2.Should().NotBe(fp1, "collections differing after item 65,536 must produce distinct cache fingerprints");

        var detRun1 = new DetectionList(Enumerable.Range(0, largeCount)
            .Select(i => new DetectionResult("ok", 0.9f, i, 0, 1, 1)));
        var detRun2 = new DetectionList(Enumerable.Range(0, largeCount)
            .Select(i => new DetectionResult(i == largeCount - 1 ? "defect" : "ok", 0.9f, i, 0, 1, 1)));
        var detFp1 = FlowExecutionService.CreateDebugCacheFingerprint(
            resultOp,
            new Dictionary<string, object> { ["Data"] = detRun1 });
        var detFp2 = FlowExecutionService.CreateDebugCacheFingerprint(
            resultOp,
            new Dictionary<string, object> { ["Data"] = detRun2 });
        detFp2.Should().NotBe(detFp1, "DetectionList differing after item 65,536 must produce distinct cache fingerprints");

        var resultOutputExecutor = new ResultOutputOperator(NullLogger<ResultOutputOperator>.Instance);
        using var sut = new FlowExecutionService(
            [resultOutputExecutor],
            NullLogger<FlowExecutionService>.Instance,
            new VariableContext());

        var flow = new OperatorFlow("LargeCollectionCacheIdentityFlow");
        flow.AddOperator(resultOp);

        var sessionId = Guid.NewGuid();
        var debugOpts = new DebugOptions
        {
            DebugSessionId = sessionId,
            EnableIntermediateCache = true
        };

        var run1 = await sut.ExecuteFlowDebugAsync(
            flow,
            debugOpts,
            new Dictionary<string, object> { ["Data"] = listRun1 });
        run1.IsSuccess.Should().BeTrue(run1.ErrorMessage);
        var run1Data = run1.OutputData!["Data"].Should().BeAssignableTo<IReadOnlyList<object?>>().Subject;
        run1Data.Should().HaveCount(largeCount);
        run1Data[largeCount - 1].Should().Be(largeCount - 1);

        var run2 = await sut.ExecuteFlowDebugAsync(
            flow,
            debugOpts,
            new Dictionary<string, object> { ["Data"] = listRun2 });
        run2.IsSuccess.Should().BeTrue(run2.ErrorMessage);
        var run2Data = run2.OutputData!["Data"].Should().BeAssignableTo<IReadOnlyList<object?>>().Subject;
        run2Data.Should().HaveCount(largeCount);
        run2Data[largeCount - 1].Should().Be(999_999, "second run must not replay stale cached output when suffix beyond 65,536 changed");
    }

    [Fact]
    public void TryExtractEncodedImageBytesFromDictionary_ShouldDecodeByteArrayBase64DataUrlAndJsonElements()
    {
        var expected = new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 };
        var base64 = Convert.ToBase64String(expected);

        // 1. byte[]
        ImageWrapper.TryExtractEncodedImageBytesFromDictionary(
                new Dictionary<string, object> { ["Image"] = expected },
                out var fromBytes)
            .Should().BeTrue();
        fromBytes.Should().Equal(expected);

        // 2. JsonElement (data URL Base64 string)
        using var base64Doc = JsonDocument.Parse(JsonSerializer.Serialize(new { image = $"data:image/png;base64,{base64}" }));
        ImageWrapper.TryExtractEncodedImageBytesFromDictionary(
                new Dictionary<string, object> { ["image"] = base64Doc.RootElement.GetProperty("image") },
                out var fromJsonBase64)
            .Should().BeTrue();
        fromJsonBase64.Should().Equal(expected);

        // 3. JsonElement (numeric byte array)
        using var arrayDoc = JsonDocument.Parse("{\"Image\":[137,80,78,71,13,10,26,10]}");
        ImageWrapper.TryExtractEncodedImageBytesFromDictionary(
                new Dictionary<string, object> { ["Image"] = arrayDoc.RootElement.GetProperty("Image") },
                out var fromJsonArray)
            .Should().BeTrue();
        fromJsonArray.Should().Equal(expected);
    }

    [Theory]
    [InlineData("JSON")]
    [InlineData("CSV")]
    [InlineData("Text")]
    public async Task ResultOutputOperator_WithNonFiniteFloatsRegionsAndUnserializableHandles_ShouldSucceedWithoutThrowing(
        string format)
    {
        var sut = new ResultOutputOperator(NullLogger<ResultOutputOperator>.Instance);
        var op = new Operator(Guid.NewGuid(), "ResultOut", OperatorType.ResultOutput, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), "Format", "Format", string.Empty, "enum", format));
        op.AddParameter(new Parameter(Guid.NewGuid(), "SaveToFile", "SaveToFile", string.Empty, "bool", false));

        var inputs = new Dictionary<string, object>
        {
            ["Result"] = new Dictionary<string, object>
            {
                ["Score"] = double.NaN,
                ["UpperBound"] = double.PositiveInfinity,
                ["LowerBound"] = float.NegativeInfinity,
                ["Profile"] = new double[] { 1.25, double.NaN, double.PositiveInfinity },
                ["SubpixelPeak"] = new Point2f(12.5f, float.NaN),
                ["Region"] = new Region([new RunLength(1, 2, 5)]),
                ["NativeHandle"] = new IntPtr(1234)
            }
        };

        var result = await sut.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var formatted = result.OutputData!["Output"].Should().BeOfType<string>().Subject;
        formatted.Should().NotBeNullOrWhiteSpace();
        formatted.Should().Contain("NaN");
        formatted.Should().Contain("Infinity");

        if (format == "JSON")
        {
            using var doc = JsonDocument.Parse(formatted);
            doc.RootElement.GetProperty("Result").GetProperty("Score").GetString().Should().Be("NaN");
            doc.RootElement.GetProperty("Result").GetProperty("Region").GetProperty("Area").GetInt32().Should().Be(4);
        }
    }

    #endregion

    #region PR #52 严查整改：UNC 指纹、原字节透传、大集合复用编码与引擎缓存韧性

    [Theory]
    [InlineData(@"\\NAS\models\model.onnx", true)]
    [InlineData(@"\\192.168.1.10\share\calib\cam.json", true)]
    [InlineData(@"C:\models\model.onnx", true)]
    [InlineData(@"/opt/models/model.onnx", true)]
    [InlineData(@"\\", false)]
    [InlineData(@"\\NAS", false)]
    [InlineData(@"\\NAS\", false)]
    [InlineData(@"\\\bad\share", false)]
    [InlineData(@"\single-leading-slash.onnx", false)]
    [InlineData(@"//cdn.example.com/model.onnx", false)]
    [InlineData(@"https://example.com/model.onnx", false)]
    [InlineData(@"", false)]
    public void IsSupportedFilesystemFingerprintPath_ShouldAcceptValidUncAndLocalPaths_WhileRejectingUrlsAndMalformedPrefixes(
        string path,
        bool expected)
    {
        FlowExecutionService.IsSupportedFilesystemFingerprintPath(path).Should().Be(expected);
    }

    [Fact]
    public async Task ExecuteFlowAsync_WithUndecodedJpegAcquisitionImage_ShouldPassThroughRawBytesWithoutDecoding()
    {
        var jpegStub = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46, 0x00, 0x01, 0xFF, 0xD9 };
        ImageWrapper? capturedWrapper = null;

        var executor = Substitute.For<IOperatorExecutor>();
        executor.OperatorType.Returns(OperatorType.ImageAcquisition);
        executor.ValidateParameters(Arg.Any<Operator>()).Returns(ValidationResult.Valid());
        executor.ExecuteAsync(Arg.Any<Operator>(), Arg.Any<Dictionary<string, object>?>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                capturedWrapper = new ImageWrapper(jpegStub.ToArray());
                return Task.FromResult(OperatorExecutionOutput.Success(new Dictionary<string, object>
                {
                    ["Image"] = capturedWrapper
                }));
            });

        using var sut = new FlowExecutionService(
            [executor],
            NullLogger<FlowExecutionService>.Instance,
            new VariableContext());

        var flow = new OperatorFlow("JpegPassthroughFlow");
        flow.AddOperator(CreateOperator("Acquire", OperatorType.ImageAcquisition));

        var result = await sut.ExecuteFlowAsync(flow);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.InputImage.Should().Equal(jpegStub);
        result.OutputData.Should().NotBeNull();
        result.OutputData!["Image"].Should().BeOfType<byte[]>().Which.Should().Equal(jpegStub);
        capturedWrapper!.IsDecoded.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteFlowDebugAsync_WithOversizedCollectionAndImage_ShouldReuseEncodedImageAcrossSnapshotAndPublicOutput()
    {
        var pngStub = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x01, 0x02, 0x03, 0x04 };
        var points = Enumerable.Range(0, 5000).Select(i => new Position(i, i * 0.5)).ToList();
        ImageWrapper? createdWrapper = null;

        var executor = Substitute.For<IOperatorExecutor>();
        executor.OperatorType.Returns(OperatorType.Thresholding);
        executor.ValidateParameters(Arg.Any<Operator>()).Returns(ValidationResult.Valid());
        executor.ExecuteAsync(Arg.Any<Operator>(), Arg.Any<Dictionary<string, object>?>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                createdWrapper = new ImageWrapper(pngStub.ToArray());
                return Task.FromResult(OperatorExecutionOutput.Success(new Dictionary<string, object>
                {
                    ["Image"] = createdWrapper,
                    ["Points"] = points
                }));
            });

        using var sut = new FlowExecutionService(
            [executor],
            NullLogger<FlowExecutionService>.Instance,
            new VariableContext());

        var flow = new OperatorFlow("OversizedCollectionImageReuse");
        var op = CreateOperator("Detector", OperatorType.Thresholding);
        flow.AddOperator(op);

        var debugOptions = new DebugOptions
        {
            DebugSessionId = Guid.NewGuid(),
            ImageFormat = ".png",
            EnableIntermediateCache = true
        };

        var result = await sut.ExecuteFlowDebugAsync(flow, debugOptions);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var debugOp = result.DebugOperatorResults.Single();
        debugOp.OutputSnapshot!["Points"].Should().BeAssignableTo<System.Collections.IList>().Which.Count.Should().Be(4096);
        debugOp.OutputData!["Points"].Should().BeAssignableTo<System.Collections.IList>().Which.Count.Should().Be(5000);
        debugOp.OutputSnapshot["Image"].Should().BeOfType<byte[]>().Which.Should().Equal(pngStub);
        debugOp.OutputData["Image"].Should().BeOfType<byte[]>().Which.Should().Equal(pngStub);
        createdWrapper!.IsDecoded.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteFlowDebugAsync_WhenCachedPayloadIsCorrupted_ShouldEvictAndFallbackToFreshExecution()
    {
        var executeCount = 0;
        var executor = Substitute.For<IOperatorExecutor>();
        executor.OperatorType.Returns(OperatorType.Thresholding);
        executor.ValidateParameters(Arg.Any<Operator>()).Returns(ValidationResult.Valid());
        executor.ExecuteAsync(Arg.Any<Operator>(), Arg.Any<Dictionary<string, object>?>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                executeCount++;
                return Task.FromResult(OperatorExecutionOutput.Success(new Dictionary<string, object>
                {
                    ["Value"] = executeCount
                }));
            });

        using var sut = new FlowExecutionService(
            [executor],
            NullLogger<FlowExecutionService>.Instance,
            new VariableContext());

        var flow = new OperatorFlow("CorruptCacheFallback");
        var op = CreateOperator("Threshold", OperatorType.Thresholding);
        flow.AddOperator(op);

        var debugOptions = new DebugOptions
        {
            DebugSessionId = Guid.NewGuid(),
            EnableIntermediateCache = true
        };

        // 1. Prime cache
        var first = await sut.ExecuteFlowDebugAsync(flow, debugOptions);
        first.IsSuccess.Should().BeTrue(first.ErrorMessage);
        executeCount.Should().Be(1);

        // 2. Corrupt cached payload with a malformed CachedRawImagePayload (rows*cols > rawBytes.Length)
        var debugCacheField = typeof(FlowExecutionService).GetField("_debugCache", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        var rawPayloadType = typeof(FlowExecutionService).GetNestedType("CachedRawImagePayload", System.Reflection.BindingFlags.NonPublic)!;
        var corruptPayload = Activator.CreateInstance(rawPayloadType, 16, 16, (int)MatType.CV_8UC3, Array.Empty<byte>(), false)!;
        var cacheDict = (System.Collections.IDictionary)debugCacheField.GetValue(sut)!;
        cacheDict[(debugOptions.DebugSessionId, op.Id)] = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase)
        {
            ["Image"] = corruptPayload
        };

        // 3. Replay must catch the reconstruction failure, evict corrupt entry, and fall back to fresh execution
        var second = await sut.ExecuteFlowDebugAsync(flow, debugOptions);
        second.IsSuccess.Should().BeTrue(second.ErrorMessage);
        executeCount.Should().Be(2);
        second.DebugOperatorResults.Single().OutputData!["Value"].Should().Be(2);
    }

    [Fact]
    public async Task ExecuteFlowDebugAsync_WhenOutputExceedsSafeCloneDepthWithReferencePayload_ShouldSkipCacheInsteadOfSharingReference()
    {
        var executeCount = 0;
        var executor = Substitute.For<IOperatorExecutor>();
        executor.OperatorType.Returns(OperatorType.Thresholding);
        executor.ValidateParameters(Arg.Any<Operator>()).Returns(ValidationResult.Valid());
        executor.ExecuteAsync(Arg.Any<Operator>(), Arg.Any<Dictionary<string, object>?>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                executeCount++;
                object deep = new Dictionary<string, object> { ["Leaf"] = new ImageWrapper(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }) };
                for (var i = 0; i < 10; i++)
                {
                    deep = new Dictionary<string, object> { [$"Level{i}"] = deep };
                }

                return Task.FromResult(OperatorExecutionOutput.Success(new Dictionary<string, object>
                {
                    ["DeepPayload"] = deep,
                    ["Run"] = executeCount
                }));
            });

        using var sut = new FlowExecutionService(
            [executor],
            NullLogger<FlowExecutionService>.Instance,
            new VariableContext());

        var flow = new OperatorFlow("DeepNestingSkipCache");
        var op = CreateOperator("DeepOp", OperatorType.Thresholding);
        flow.AddOperator(op);

        var debugOptions = new DebugOptions
        {
            DebugSessionId = Guid.NewGuid(),
            EnableIntermediateCache = true
        };

        var first = await sut.ExecuteFlowDebugAsync(flow, debugOptions);
        first.IsSuccess.Should().BeTrue(first.ErrorMessage);
        sut.GetDebugIntermediateResult(debugOptions.DebugSessionId, op.Id).Should().BeNull();

        var second = await sut.ExecuteFlowDebugAsync(flow, debugOptions);
        second.IsSuccess.Should().BeTrue(second.ErrorMessage);
        executeCount.Should().Be(2);
    }

    #endregion

    #region Helpers

    private static Operator CreateOperator(string name, OperatorType type)
    {
        return new Operator(Guid.NewGuid(), name, type, 0, 0);
    }

    private static byte[] WriteFloatsLittleEndian(ReadOnlySpan<float> values)
    {
        var bytes = new byte[values.Length * sizeof(float)];
        for (var i = 0; i < values.Length; i++)
        {
            BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(i * sizeof(float), sizeof(float)), values[i]);
        }

        return bytes;
    }

    private sealed class ThrowingOpenCvTestOperator : OperatorBase
    {
        private readonly string _openCvMessage;

        public ThrowingOpenCvTestOperator(string openCvMessage)
            : base(NullLogger.Instance)
        {
            _openCvMessage = openCvMessage;
        }

        public override OperatorType OperatorType => OperatorType.Thresholding;

        public override ValidationResult ValidateParameters(Operator @operator) => ValidationResult.Valid();

        protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
            Operator @operator,
            Dictionary<string, object>? inputs,
            CancellationToken cancellationToken)
        {
            throw new OpenCVException(
                ErrorCode.StsAssert,
                "cv::imencode",
                _openCvMessage,
                "loadsave.cpp",
                912);
        }
    }

    private sealed class UndecodedImageWrapperConsumerOperator : OperatorBase
    {
        public UndecodedImageWrapperConsumerOperator(OperatorType operatorType)
            : base(NullLogger.Instance)
        {
            OperatorType = operatorType;
        }

        public override OperatorType OperatorType { get; }

        public int ExecuteCount { get; private set; }

        public override ValidationResult ValidateParameters(Operator @operator) => ValidationResult.Valid();

        protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
            Operator @operator,
            Dictionary<string, object>? inputs,
            CancellationToken cancellationToken)
        {
            ExecuteCount++;
            inputs.Should().NotBeNull();
            var wrapper = inputs!["Image"].Should().BeOfType<ImageWrapper>().Subject;
            var bytes = wrapper.GetBytes();
            return Task.FromResult(OperatorExecutionOutput.Success(new Dictionary<string, object>
            {
                ["ByteLength"] = bytes.Length
            }));
        }
    }

    #endregion
}
