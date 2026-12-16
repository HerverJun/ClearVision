using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Memory;
using ClearVision.Product.Infrastructure.Operators;
using ClearVision.Product.Infrastructure.Services;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using OpenCvSharp;
using PointCloudModel = ClearVision.Product.Infrastructure.PointCloud.PointCloud;

namespace ClearVision.Product.Tests.Services;

/// <summary>
/// 依赖 OpenCvSharp 原生运行时的执行引擎端到端回归测试（在 Windows CI 实测执行）。
/// </summary>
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
    Suites = "OpenCvEngineRegression")]
public sealed class EngineExecutionLayerOpenCvRegressionTests
{
    [Fact]
    public void EncodeMatForSnapshot_TwoChannelComplexAndByteMats_ShouldEncodeMagnitudeWithoutCrashing()
    {
        using var complexMat = new Mat(2, 2, MatType.CV_32FC2);
        complexMat.Set(0, 0, new Vec2f(0f, 0f));
        complexMat.Set(0, 1, new Vec2f(3f, 4f));
        complexMat.Set(1, 0, new Vec2f(6f, 8f));
        complexMat.Set(1, 1, new Vec2f(float.NaN, float.PositiveInfinity));

        using var wrapper = new ImageWrapper(complexMat.Clone());
        var pngBytes = wrapper.GetBytes();
        pngBytes.Should().NotBeEmpty();

        using var decoded = Cv2.ImDecode(pngBytes, ImreadModes.Unchanged);
        decoded.Empty().Should().BeFalse();
        decoded.Channels().Should().Be(1);
        decoded.Type().Should().Be(MatType.CV_8UC1);
        decoded.At<byte>(0, 0).Should().Be(0);
        decoded.At<byte>(0, 1).Should().BeInRange(126, 129);
        decoded.At<byte>(1, 0).Should().Be(255);
        decoded.At<byte>(1, 1).Should().Be(0);

        using var byte2Ch = new Mat(2, 2, MatType.CV_8UC2, new Scalar(30, 40));
        var bmpBytes = ImageWrapper.EncodeMatForSnapshot(byte2Ch, ".bmp");
        bmpBytes.Length.Should().BeGreaterThan(14);
        bmpBytes[0].Should().Be(0x42);
        bmpBytes[1].Should().Be(0x4D);
    }

    [Fact]
    public async Task ExecuteFlowDebugAsync_WithFloatZScoreMatAndBmpImageFormat_ShouldProduceBmpSnapshotsAndReplayLosslessFloatMat()
    {
        var upstreamCount = 0;
        var observedDownstreamValues = new List<float>();

        var upstreamExecutor = Substitute.For<IOperatorExecutor>();
        upstreamExecutor.OperatorType.Returns(OperatorType.ImageNormalize);
        upstreamExecutor.ValidateParameters(Arg.Any<Operator>()).Returns(ValidationResult.Valid());
        upstreamExecutor.ExecuteAsync(Arg.Any<Operator>(), Arg.Any<Dictionary<string, object>?>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                upstreamCount++;
                var floatMat = new Mat(1, 3, MatType.CV_32FC1);
                floatMat.Set(0, 0, -3.5f);
                floatMat.Set(0, 1, 0.0f);
                floatMat.Set(0, 2, 3.5f);
                return Task.FromResult(OperatorExecutionOutput.Success(new Dictionary<string, object>
                {
                    ["Image"] = new ImageWrapper(floatMat)
                }));
            });

        var downstreamExecutor = new FloatMatInspectingConsumerOperator(observedDownstreamValues);

        using var sut = new FlowExecutionService(
            [upstreamExecutor, downstreamExecutor],
            NullLogger<FlowExecutionService>.Instance,
            new VariableContext());

        var flow = new OperatorFlow("FloatCacheAndBmpSnapshotFlow");
        var upstream = new Operator(Guid.NewGuid(), "NormalizeZScore", OperatorType.ImageNormalize, 0, 0);
        var outPort = Guid.NewGuid();
        upstream.LoadOutputPort(outPort, "Image", PortDataType.Image);

        var downstream = new Operator(Guid.NewGuid(), "FloatConsumer", OperatorType.ResultJudgment, 100, 0);
        var inPort = Guid.NewGuid();
        downstream.LoadInputPort(inPort, "Image", PortDataType.Image, true);
        downstream.AddParameter(new Parameter(Guid.NewGuid(), "Pass", "Pass", string.Empty, "int", 1));

        flow.AddOperator(upstream);
        flow.AddOperator(downstream);
        flow.AddConnection(new OperatorConnection(upstream.Id, outPort, downstream.Id, inPort));

        var debugOptions = new DebugOptions
        {
            DebugSessionId = Guid.NewGuid(),
            ImageFormat = ".bmp",
            EnableIntermediateCache = true
        };

        var first = await sut.ExecuteFlowDebugAsync(flow, debugOptions);
        downstream.UpdateParameter("Pass", 2);
        var second = await sut.ExecuteFlowDebugAsync(flow, debugOptions);

        first.IsSuccess.Should().BeTrue(first.ErrorMessage);
        second.IsSuccess.Should().BeTrue(second.ErrorMessage);
        upstreamCount.Should().Be(1);

        var snapshotBytes = (byte[])second.IntermediateResults[upstream.Id]["Image"];
        snapshotBytes[0].Should().Be(0x42);
        snapshotBytes[1].Should().Be(0x4D);

        // 二次命中回放喂给下游的必须是无损 CV_32FC1 (-3.5f)，绝不是 PNG 截断后的 0
        observedDownstreamValues.Should().Equal(-3.5f, -3.5f);
    }

    [Fact]
    public async Task ExecuteFlowDebugAsync_WithPointCloudOutput_ShouldReplayClonedPointCloudToDownstreamAndKeepMetadataSnapshot()
    {
        var upstreamRuns = 0;
        var seenPointCounts = new List<int>();

        var upstreamExecutor = Substitute.For<IOperatorExecutor>();
        upstreamExecutor.OperatorType.Returns(OperatorType.Thresholding);
        upstreamExecutor.ValidateParameters(Arg.Any<Operator>()).Returns(ValidationResult.Valid());
        upstreamExecutor.ExecuteAsync(Arg.Any<Operator>(), Arg.Any<Dictionary<string, object>?>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                upstreamRuns++;
                var pts = new Mat(2, 3, MatType.CV_32FC1);
                pts.Set(0, 0, 1.5f);
                pts.Set(0, 1, 2.5f);
                pts.Set(0, 2, 3.5f);
                pts.Set(1, 0, 4.5f);
                pts.Set(1, 1, 5.5f);
                pts.Set(1, 2, 6.5f);
                var cloud = new PointCloudModel(pts);
                return Task.FromResult(OperatorExecutionOutput.Success(new Dictionary<string, object>
                {
                    ["Cloud"] = cloud
                }));
            });

        var downstreamExecutor = Substitute.For<IOperatorExecutor>();
        downstreamExecutor.OperatorType.Returns(OperatorType.ResultJudgment);
        downstreamExecutor.ValidateParameters(Arg.Any<Operator>()).Returns(ValidationResult.Valid());
        downstreamExecutor.ExecuteAsync(Arg.Any<Operator>(), Arg.Any<Dictionary<string, object>?>(), Arg.Any<CancellationToken>())
            .Returns(callInfo =>
            {
                var inputs = callInfo.ArgAt<Dictionary<string, object>>(1);
                var cloud = inputs["Cloud"].Should().BeOfType<PointCloudModel>().Subject;
                cloud.IsDisposed.Should().BeFalse();
                seenPointCounts.Add(cloud.Count);
                return Task.FromResult(OperatorExecutionOutput.Success(new Dictionary<string, object>
                {
                    ["Count"] = cloud.Count
                }));
            });

        using var sut = new FlowExecutionService(
            [upstreamExecutor, downstreamExecutor],
            NullLogger<FlowExecutionService>.Instance,
            new VariableContext());

        var flow = new OperatorFlow("PointCloudCacheReplayFlow");
        var upstream = new Operator(Guid.NewGuid(), "CloudSource", OperatorType.Thresholding, 0, 0);
        var outPort = Guid.NewGuid();
        upstream.LoadOutputPort(outPort, "Cloud", PortDataType.Any);

        var downstream = new Operator(Guid.NewGuid(), "CloudConsumer", OperatorType.ResultJudgment, 100, 0);
        var inPort = Guid.NewGuid();
        downstream.LoadInputPort(inPort, "Cloud", PortDataType.Any, true);
        downstream.AddParameter(new Parameter(Guid.NewGuid(), "Step", "Step", string.Empty, "int", 1));

        flow.AddOperator(upstream);
        flow.AddOperator(downstream);
        flow.AddConnection(new OperatorConnection(upstream.Id, outPort, downstream.Id, inPort));

        var debugOptions = new DebugOptions
        {
            DebugSessionId = Guid.NewGuid(),
            EnableIntermediateCache = true
        };

        var run1 = await sut.ExecuteFlowDebugAsync(flow, debugOptions);
        downstream.UpdateParameter("Step", 2);
        var run2 = await sut.ExecuteFlowDebugAsync(flow, debugOptions);

        run1.IsSuccess.Should().BeTrue(run1.ErrorMessage);
        run2.IsSuccess.Should().BeTrue(run2.ErrorMessage);
        upstreamRuns.Should().Be(1);
        seenPointCounts.Should().Equal(2, 2);
        run2.IntermediateResults[upstream.Id]["Cloud"].Should().BeAssignableTo<IDictionary<string, object>>();
    }

    [Fact]
    public void ImageWrapper_TryGetFromObjectWithExternalBareMat_ShouldNotReturnMatToSharedPoolOrDisposeCallerMat()
    {
        MatPool.Shared.Trim();
        var baselineBytes = MatPool.Shared.CurrentTotalBytes;

        using var callerMat = new Mat(17, 19, MatType.CV_8UC3, new Scalar(12, 34, 56));
        ImageWrapper.TryGetFromObject(callerMat, out var wrapper, out var ownsCreatedWrapper).Should().BeTrue();
        wrapper.Should().NotBeNull();
        ownsCreatedWrapper.Should().BeFalse();
        wrapper!.OwnsMat.Should().BeFalse();

        wrapper.Release();

        callerMat.IsDisposed.Should().BeFalse("non-owning wrapper must never dispose caller-owned bare Mat");
        MatPool.Shared.CurrentTotalBytes.Should().Be(baselineBytes, "non-owning wrapper must never return external Mat into MatPool.Shared");
        callerMat.At<Vec3b>(0, 0).Item0.Should().Be(12);
    }

    [Fact]
    public void ResolveTransientAnalysisMat_ShouldDecodeEncodedPayloadsAndDisposeTemporaryMatOnly()
    {
        using var src = new Mat(12, 16, MatType.CV_8UC1, new Scalar(200));
        var pngBytes = src.ToBytes(".png");
        var base64 = Convert.ToBase64String(pngBytes);

        // JsonElement Base64 -> owns temporary Mat and disposes on exit
        Mat capturedTempMat;
        using (var doc = JsonDocument.Parse(JsonSerializer.Serialize(new { Image = base64 })))
        {
            using var lease = ImageWrapper.ResolveTransientAnalysisMat(new Dictionary<string, object>
            {
                ["Image"] = doc.RootElement.GetProperty("Image")
            });
            lease.OwnsMat.Should().BeTrue();
            lease.Mat.Empty().Should().BeFalse();
            lease.Mat.Width.Should().Be(16);
            capturedTempMat = lease.Mat;
        }
        capturedTempMat.IsDisposed.Should().BeTrue();

        // Direct caller-owned Mat -> does not dispose caller's Mat
        using (var lease = ImageWrapper.ResolveTransientAnalysisMat(new Dictionary<string, object> { ["Image"] = src }))
        {
            lease.OwnsMat.Should().BeFalse();
            lease.Mat.Should().BeSameAs(src);
        }
        src.IsDisposed.Should().BeFalse();
    }

    [Fact]
    public async Task ResultOutputOperator_WithLiveMatAndPointCloud_ShouldNormalizeMetadataInJsonOutput()
    {
        var sut = new ResultOutputOperator(NullLogger<ResultOutputOperator>.Instance);
        var op = new Operator(Guid.NewGuid(), "Out", OperatorType.ResultOutput, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), "Format", "Format", string.Empty, "enum", "JSON"));

        using var spectrumMat = new Mat(8, 10, MatType.CV_32FC2, new Scalar(1.0, 2.0));
        var pts = new Mat(3, 3, MatType.CV_32FC1, new Scalar(1.0));
        using var cloud = new PointCloudModel(pts);

        var result = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Data"] = new Dictionary<string, object>
            {
                ["Spectrum"] = spectrumMat,
                ["PointCloud"] = cloud
            }
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        using var doc = JsonDocument.Parse(result.OutputData!["Output"].Should().BeOfType<string>().Subject);
        var dataElem = doc.RootElement.GetProperty("Data");
        dataElem.GetProperty("Spectrum").GetProperty("Channels").GetInt32().Should().Be(2);
        dataElem.GetProperty("PointCloud").GetProperty("Count").GetInt32().Should().Be(3);
    }

    private sealed class FloatMatInspectingConsumerOperator : OperatorBase
    {
        private readonly List<float> _observed;

        public FloatMatInspectingConsumerOperator(List<float> observed)
            : base(NullLogger.Instance)
        {
            _observed = observed;
        }

        public override OperatorType OperatorType => OperatorType.ResultJudgment;

        public override ValidationResult ValidateParameters(Operator @operator) => ValidationResult.Valid();

        protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
            Operator @operator,
            Dictionary<string, object>? inputs,
            CancellationToken cancellationToken)
        {
            var wrapper = inputs!["Image"].Should().BeOfType<ImageWrapper>().Subject;
            var mat = wrapper.MatReadOnly;
            mat.Type().Should().Be(MatType.CV_32FC1);
            var firstVal = mat.At<float>(0, 0);
            _observed.Add(firstVal);
            return Task.FromResult(OperatorExecutionOutput.Success(new Dictionary<string, object>
            {
                ["FirstPixel"] = firstVal
            }));
        }
    }
}
