using System.Numerics;
using System.Reflection;
using System.Text;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.ImageProcessing;
using ClearVision.Product.Infrastructure.Memory;
using ClearVision.Product.Infrastructure.Operators;
using ClearVision.Product.Infrastructure.PointCloud;
using ClearVision.Product.Infrastructure.Services;
using ClearVision.Product.Tests.TestData;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using OpenCvSharp;
using PointCloudModel = ClearVision.Product.Infrastructure.PointCloud.PointCloud;
using CoreServices = ClearVision.Product.Core.Services;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(
    TestDomain.Core,
    TestPurpose.Regression,
    TestLane.Pr,
    TestEvidenceType.Contract,
    TestOracleType.Contract,
    TestResourceRequirement.None,
    TestExpectedDuration.Fast,
    TestFlakyPolicy.Blocking,
    "stage1-local-review")]
public sealed class Stage1LocalReviewRegressionTests
{
    private sealed class CapturePointCloudOperator : OperatorBase
    {
        public PointCloudModel? Captured { get; private set; }

        public CapturePointCloudOperator()
            : base(NullLogger<CapturePointCloudOperator>.Instance)
        {
        }

        public override OperatorType OperatorType => OperatorType.Delay;

        protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
            Operator @operator,
            Dictionary<string, object>? inputs,
            CancellationToken cancellationToken)
        {
            if (inputs != null && inputs.TryGetValue("Input", out var val) && val is PointCloudModel pc)
            {
                Captured = pc;
            }

            return Task.FromResult(OperatorExecutionOutput.Success(new Dictionary<string, object>
            {
                ["Output"] = Captured?.Count ?? 0
            }));
        }

        public override ValidationResult ValidateParameters(Operator @operator) => ValidationResult.Valid();
    }

    [Fact]
    public async Task FlowExecutionService_PointCloudPipeline_ShouldDisposeIntermediateCloudAndPreserveExternalInDebugMode()
    {
        var voxelExec = new VoxelDownsampleOperator(NullLogger<VoxelDownsampleOperator>.Instance);
        var captureExec = new CapturePointCloudOperator();
        using var flowService = new FlowExecutionService(
            new IOperatorExecutor[] { voxelExec, captureExec },
            NullLogger<FlowExecutionService>.Instance,
            Substitute.For<CoreServices.IVariableContext>());

        var flow = new OperatorFlow("pc-lifecycle");
        var voxelOp = new Operator("voxel", OperatorType.VoxelDownsample, 0, 0);
        voxelOp.AddInputPort("PointCloud", PortDataType.Any, true);
        voxelOp.AddOutputPort("PointCloud", PortDataType.Any);
        voxelOp.AddParameter(TestHelpers.CreateParameter("LeafSize", 0.05, "double"));

        var probeOp = new Operator("probe", OperatorType.Delay, 100, 0);
        probeOp.AddInputPort("Input", PortDataType.Any, true);
        probeOp.AddOutputPort("Output", PortDataType.Any);

        flow.AddOperator(voxelOp);
        flow.AddOperator(probeOp);
        flow.AddConnection(new OperatorConnection(
            voxelOp.Id,
            voxelOp.OutputPorts[0].Id,
            probeOp.Id,
            probeOp.InputPorts[0].Id));

        var gen = new SyntheticPointCloudGenerator(seed: 101);
        using var externalInputCloud = gen.GenerateSphere(Vector3.Zero, 0.2f, 1200, 0.0005f, includeColors: false, includeNormals: false);

        // 1. Standard execution: intermediate cloud MUST be disposed, external input MUST remain alive
        var stdRes = await flowService.ExecuteFlowAsync(
            flow,
            new Dictionary<string, object> { ["PointCloud"] = externalInputCloud });
        stdRes.IsSuccess.Should().BeTrue(stdRes.ErrorMessage);
        captureExec.Captured.Should().NotBeNull();
        captureExec.Captured.Should().NotBeSameAs(externalInputCloud);
        Action accessIntermediate = () => captureExec.Captured!.GetAABB();
        accessIntermediate.Should().Throw<ObjectDisposedException>();
        externalInputCloud.Points.IsDisposed.Should().BeFalse();
        externalInputCloud.Count.Should().Be(1200);

        // 2. Debug execution: external input PointCloud MUST NOT be disposed by ExecuteFlowDebugAsync
        var debugRes = await flowService.ExecuteFlowDebugAsync(
            flow,
            new CoreServices.DebugOptions { DebugSessionId = Guid.NewGuid(), EnableIntermediateCache = false },
            new Dictionary<string, object> { ["PointCloud"] = externalInputCloud });
        debugRes.IsSuccess.Should().BeTrue(debugRes.ErrorMessage);
        externalInputCloud.Points.IsDisposed.Should().BeFalse();
        externalInputCloud.GetAABB().Min.X.Should().BeLessThan(0f);
    }

    [Fact]
    public async Task ImageWrapper_NestedSharedViews_AndFlowCleanup_ShouldReleaseChildrenBeforeParent()
    {
        using var pool = new MatPool(maxPerBucket: 8, maxTotalGb: 0.2);
        var raw = pool.Rent(48, 48, MatType.CV_8UC1);
        raw.SetTo(new Scalar(111));

        var root = new ImageWrapper(raw, pool);
        var view1 = root.CreateSharedView();
        var view2 = view1.CreateSharedView();

        root.RefCount.Should().Be(2);
        view1.RefCount.Should().Be(2);
        view2.RefCount.Should().Be(1);

        // Releasing nested child releases parent outside child lock without double-release or deadlock
        view2.Release();
        view1.RefCount.Should().Be(1);
        root.RefCount.Should().Be(2);

        view1.Release();
        root.RefCount.Should().Be(1);
        pool.CurrentTotalBytes.Should().Be(0);

        root.Release();
        root.RefCount.Should().Be(0);
        pool.CurrentTotalBytes.Should().BeGreaterThan(0);

        // FlowExecutionService cleanup with FisheyeUndistort emitting both Image (root) and UndistortedImage (shared view)
        using var fisheyeExec = new FisheyeUndistortOperator(NullLogger<FisheyeUndistortOperator>.Instance);
        using var flowService = new FlowExecutionService(
            new IOperatorExecutor[] { fisheyeExec },
            NullLogger<FlowExecutionService>.Instance,
            Substitute.For<CoreServices.IVariableContext>());

        var flow = new OperatorFlow("fisheye-shared-view");
        var op = new Operator("fisheye", OperatorType.FisheyeUndistort, 0, 0);
        op.AddInputPort("Image", PortDataType.Image, true);
        op.AddInputPort("CalibrationData", PortDataType.String, false);
        op.AddOutputPort("Image", PortDataType.Image);
        op.AddOutputPort("UndistortedImage", PortDataType.Image);
        flow.AddOperator(op);

        using var inputImg = TestHelpers.CreateTestImage(width: 320, height: 240);
        var res = await flowService.ExecuteFlowAsync(flow, new Dictionary<string, object>
        {
            ["Image"] = inputImg.AddRef(),
            ["CalibrationData"] = CalibrationBundleV2TestData.CreateAcceptedCameraBundleJson(fisheye: true)
        });
        res.IsSuccess.Should().BeTrue(res.ErrorMessage);
    }

    [Fact]
    public void StegerSubpixelEdgeDetector_SmallSigmaEdgeNearBottomRightBorder_ShouldNotOverread()
    {
        using var img = new Mat(24, 24, MatType.CV_8UC1, Scalar.Black);
        // Place sharp step edges right at y = height - 2 (row 22) and x = width - 2 (col 22)
        Cv2.Rectangle(img, new Rect(0, 22, 24, 2), Scalar.White, -1);
        Cv2.Rectangle(img, new Rect(22, 0, 2, 24), Scalar.White, -1);

        using var detector = new StegerSubpixelEdgeDetector
        {
            Sigma = 0.25, // margin = 1 -> scans up to x = width - 2, y = height - 2
            EdgeThreshold = 1.0,
            MaxOffset = 0.5,
            ProfileMode = "Auto"
        };

        var act = () => detector.DetectEdges(img, cannyLow: 20, cannyHigh: 60);
        var points = act.Should().NotThrow().Subject;
        points.Should().NotBeEmpty();
        points.Should().OnlyContain(p => double.IsFinite(p.X) && double.IsFinite(p.Y));
    }

    [Fact]
    public async Task FisheyeUndistortOperator_ConcurrentEviction_ShouldNeverDisposeActiveLeaseAndReclaimRetired()
    {
        using var sut = new FisheyeUndistortOperator(NullLogger<FisheyeUndistortOperator>.Instance);
        var calibJson = CalibrationBundleV2TestData.CreateAcceptedCameraBundleJson(fisheye: true);
        using var baseImg = TestHelpers.CreateTestImage(width: 320, height: 240);

        // 8 distinct (Balance, NewImageSizeFactor) keys > LutCacheSize=2 forces continuous concurrent eviction
        await Parallel.ForEachAsync(Enumerable.Range(0, 24), async (iter, ct) =>
        {
            var op = new Operator($"fish-{iter}", OperatorType.FisheyeUndistort, 0, 0);
            op.AddParameter(TestHelpers.CreateParameter("UseLut", true, "bool"));
            op.AddParameter(TestHelpers.CreateParameter("LutCacheSize", 2, "int"));
            op.AddParameter(TestHelpers.CreateParameter("Balance", (iter % 8) * 0.1, "double"));
            op.AddParameter(TestHelpers.CreateParameter("NewImageSizeFactor", 1.0, "double"));

            using var frame = new ImageWrapper(baseImg.MatReadOnly.Clone());
            var res = await sut.ExecuteAsync(op, new Dictionary<string, object>
            {
                ["Image"] = frame.AddRef(),
                ["CalibrationData"] = calibJson
            }, ct);

            res.IsSuccess.Should().BeTrue(res.ErrorMessage);
            (res.OutputData!["UndistortedImage"] as ImageWrapper)?.Dispose();
            (res.OutputData["Image"] as ImageWrapper)?.Dispose();
        });

        var retiredField = typeof(FisheyeUndistortOperator).GetField("_retiredMaps", BindingFlags.Instance | BindingFlags.NonPublic);
        retiredField.Should().NotBeNull();
        var retiredList = retiredField!.GetValue(sut) as System.Collections.ICollection;
        retiredList!.Count.Should().Be(0, "all retired LUT entries should be reclaimed once their per-entry leases finish");
    }

    [Fact]
    public async Task SerialCommunicationOperator_FrameDelimiterAcrossQuietGap_ShouldWaitUntilDelimiter_AndDeclareParams()
    {
        var paramAttrs = typeof(SerialCommunicationOperator)
            .GetCustomAttributes<OperatorParamAttribute>()
            .Select(a => a.Name)
            .ToHashSet(StringComparer.Ordinal);
        paramAttrs.Should().Contain("FrameDelimiter");
        paramAttrs.Should().Contain("InterCharacterTimeoutMs");

        var resolver = Substitute.For<CoreServices.IExecutionResourceProfileResolver>();
        resolver.ResolveSerial("serial-delim").Returns(
            CoreServices.ExecutionResourceProfileResolution<CoreServices.ResolvedSerialExecutionResource>.Allow(
                new CoreServices.ResolvedSerialExecutionResource("serial-delim", "COM10", 115200, 8, "One", "None")));

        var delayedPort = new DelayedGapSerialPortConnection(
            Encoding.ASCII.GetBytes("PART1:"),
            Encoding.ASCII.GetBytes("PART2\r\n"),
            gapMilliseconds: 45);

        var sut = new SerialCommunicationOperator(
            NullLogger<SerialCommunicationOperator>.Instance,
            resolver,
            _ => delayedPort);

        var op = new Operator("serial-delim", OperatorType.SerialCommunication, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("ProfileId", "serial-delim", "string"));
        op.AddParameter(TestHelpers.CreateParameter("Encoding", "ASCII", "string"));
        op.AddParameter(TestHelpers.CreateParameter("SendData", "GET", "string"));
        op.AddParameter(TestHelpers.CreateParameter("TimeoutMs", 500, "int"));
        op.AddParameter(TestHelpers.CreateParameter("ResponseWaitMs", 200, "int"));
        op.AddParameter(TestHelpers.CreateParameter("InterCharacterTimeoutMs", 10, "int"));
        op.AddParameter(TestHelpers.CreateParameter("FrameDelimiter", "\\r\\n", "string"));

        var res = await sut.ExecuteAsync(op);
        res.IsSuccess.Should().BeTrue(res.ErrorMessage);
        res.OutputData!["Response"].Should().Be("PART1:PART2\r\n");
        res.OutputData["BytesReceived"].Should().Be(13);
    }

    private sealed class DelayedGapSerialPortConnection : SerialCommunicationOperator.ISerialPortConnection
    {
        private readonly byte[] _firstChunk;
        private readonly byte[] _secondChunk;
        private readonly int _gapMilliseconds;
        private readonly List<byte> _buffer = new();
        private bool _firstSent;
        private bool _secondSent;
        private DateTimeOffset _firstReadAt;

        public DelayedGapSerialPortConnection(byte[] firstChunk, byte[] secondChunk, int gapMilliseconds)
        {
            _firstChunk = firstChunk;
            _secondChunk = secondChunk;
            _gapMilliseconds = gapMilliseconds;
        }

        public int BytesToRead
        {
            get
            {
                if (!_firstSent)
                {
                    _firstSent = true;
                    _buffer.AddRange(_firstChunk);
                }
                else if (!_secondSent && _firstReadAt != default && (DateTimeOffset.UtcNow - _firstReadAt).TotalMilliseconds >= _gapMilliseconds)
                {
                    _secondSent = true;
                    _buffer.AddRange(_secondChunk);
                }

                return _buffer.Count;
            }
        }

        public Task OpenAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task WriteAsync(byte[] bytes, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<int> ReadAsync(byte[] buffer, CancellationToken cancellationToken)
        {
            var count = Math.Min(buffer.Length, _buffer.Count);
            _buffer.CopyTo(0, buffer, 0, count);
            _buffer.RemoveRange(0, count);
            if (_firstReadAt == default && count > 0)
            {
                _firstReadAt = DateTimeOffset.UtcNow;
            }

            return Task.FromResult(count);
        }

        public void Dispose()
        {
        }
    }
}
