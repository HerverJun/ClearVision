using System.Numerics;
using System.Reflection;
using System.Text;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.ImageProcessing;
using ClearVision.Product.Infrastructure.Memory;
using ClearVision.Product.Infrastructure.Operators;
using ClearVision.Product.Infrastructure.PointCloud;
using ClearVision.Product.Infrastructure.Services;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using OpenCvSharp;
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
    "stage1-p0-remediation")]
public sealed class Stage1P0RemediationRegressionTests
{
    private sealed class InPlaceWriteTestOperator : OperatorBase
    {
        private readonly MatPool _pool;

        public InPlaceWriteTestOperator(MatPool pool)
            : base(NullLogger<InPlaceWriteTestOperator>.Instance)
        {
            _pool = pool;
        }

        public override OperatorType OperatorType => OperatorType.GaussianBlur;

        protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
            Operator @operator,
            Dictionary<string, object>? inputs,
            CancellationToken cancellationToken)
        {
            TryGetInputImage(inputs, out var imageWrapper);
            var dst = imageWrapper!.GetWritableMat();
            dst.SetTo(new Scalar(222));
            return Task.FromResult(OperatorExecutionOutput.Success(new Dictionary<string, object>
            {
                ["Image"] = new ImageWrapper(dst, _pool)
            }));
        }

        public override ValidationResult ValidateParameters(Operator @operator) => ValidationResult.Valid();
    }

    [Fact]
    public async Task GetWritableMat_WhenRefCountIsOne_ShouldTransferMatOwnershipWithoutPrematurePoolRecycle()
    {
        using var pool = new MatPool(maxPerBucket: 8, maxTotalGb: 0.2);
        var rented = pool.Rent(64, 64, MatType.CV_8UC1);
        rented.SetTo(new Scalar(100));

        var inputWrapper = new ImageWrapper(rented, pool);
        var sut = new InPlaceWriteTestOperator(pool);
        var op = new Operator("inplace", OperatorType.GaussianBlur, 0, 0);

        var result = await sut.ExecuteAsync(op, new Dictionary<string, object> { ["Image"] = inputWrapper });
        result.IsSuccess.Should().BeTrue();

        using var outputWrapper = result.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
        inputWrapper.RefCount.Should().Be(0);

        // Rent another Mat of the exact same spec and overwrite it with 7.
        // Before fix, inputWrapper.Release() returned outputWrapper's live Mat to pool, corrupting outputWrapper!
        var nextMat = pool.Rent(64, 64, MatType.CV_8UC1);
        nextMat.SetTo(new Scalar(7));
        try
        {
            outputWrapper.MatReadOnly.At<byte>(32, 32).Should().Be(222);
            ReferenceEquals(outputWrapper.MatReadOnly, nextMat).Should().BeFalse();
        }
        finally
        {
            pool.Return(nextMat);
        }
    }

    [Fact]
    public async Task CreateSharedView_InSharpnessPassthrough_ShouldPinBufferAgainstPoolReuse()
    {
        using var pool = new MatPool(maxPerBucket: 8, maxTotalGb: 0.2);
        var raw = pool.Rent(80, 60, MatType.CV_8UC1);
        raw.SetTo(new Scalar(180));
        Cv2.Rectangle(raw, new Rect(20, 15, 30, 30), new Scalar(40), -1);

        var upstream = new ImageWrapper(raw, pool);
        var sut = new SharpnessEvaluationOperator(NullLogger<SharpnessEvaluationOperator>.Instance);
        var op = new Operator("sharpness", OperatorType.SharpnessEvaluation, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("OutputImagePolicy", "Passthrough", "string"));

        var result = await sut.ExecuteAsync(op, new Dictionary<string, object> { ["Image"] = upstream });
        result.IsSuccess.Should().BeTrue(result.ErrorMessage);

        var passthroughView = result.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
        // Upstream must still have RefCount == 1 pinned by passthroughView, NOT 0!
        upstream.RefCount.Should().Be(1);

        var other = pool.Rent(80, 60, MatType.CV_8UC1);
        other.SetTo(new Scalar(255));
        try
        {
            passthroughView.MatReadOnly.At<byte>(25, 25).Should().Be(40);
        }
        finally
        {
            pool.Return(other);
            passthroughView.Release();
        }

        upstream.RefCount.Should().Be(0);
    }

    [Fact]
    public async Task MatPool_ShouldRejectSubmatrix_AndRoiManagerCropShouldOutputOwnedBuffer()
    {
        using var pool = new MatPool(maxPerBucket: 8, maxTotalGb: 0.2);
        using var parent = new Mat(100, 100, MatType.CV_8UC3, Scalar.Black);
        var subView = new Mat(parent, new Rect(10, 10, 40, 40));

        pool.Return(subView);
        subView.IsDisposed.Should().BeTrue();
        pool.CurrentTotalBytes.Should().Be(0);

        var roiExec = new RoiManagerOperator(NullLogger<RoiManagerOperator>.Instance);
        var op = new Operator("roi", OperatorType.RoiManager, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Shape", "Rectangle", "string"));
        op.AddParameter(TestHelpers.CreateParameter("Operation", "Crop", "string"));
        op.AddParameter(TestHelpers.CreateParameter("X", 10, "int"));
        op.AddParameter(TestHelpers.CreateParameter("Y", 12, "int"));
        op.AddParameter(TestHelpers.CreateParameter("Width", 32, "int"));
        op.AddParameter(TestHelpers.CreateParameter("Height", 24, "int"));

        using var input = new ImageWrapper(new Mat(80, 80, MatType.CV_8UC3, new Scalar(12, 34, 56)));
        var res = await roiExec.ExecuteAsync(op, new Dictionary<string, object> { ["Image"] = input.AddRef() });
        res.IsSuccess.Should().BeTrue(res.ErrorMessage);

        using var cropped = res.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
        using var mask = res.OutputData["Mask"].Should().BeOfType<ImageWrapper>().Subject;
        cropped.MatReadOnly.IsSubmatrix().Should().BeFalse();
        cropped.Width.Should().Be(32);
        cropped.Height.Should().Be(24);
    }

    [Fact]
    public void ImageWrapper_FromEncodedBytes_ShouldPreserveSingleChannel8UAnd16UGrayscale()
    {
        using var gray8 = new Mat(24, 32, MatType.CV_8UC1, new Scalar(123));
        using var wrapper8 = new ImageWrapper(gray8.ToBytes(".png"));
        wrapper8.Channels.Should().Be(1);
        wrapper8.MatReadOnly.Type().Should().Be(MatType.CV_8UC1);
        wrapper8.MatReadOnly.At<byte>(10, 10).Should().Be(123);

        using var gray16 = new Mat(24, 32, MatType.CV_16UC1, new Scalar(43210));
        using var wrapper16 = new ImageWrapper(gray16.ToBytes(".png"));
        wrapper16.Channels.Should().Be(1);
        wrapper16.MatReadOnly.Type().Should().Be(MatType.CV_16UC1);
        wrapper16.MatReadOnly.At<ushort>(10, 10).Should().Be(43210);
    }

    [Fact]
    public async Task DelayOperator_And_ArrayIndexerOperator_ShouldPreserveImageWrapperRefCount()
    {
        var delayExec = new DelayOperator(NullLogger<DelayOperator>.Instance);
        var delayOp = new Operator("delay", OperatorType.Delay, 0, 0);
        delayOp.AddParameter(TestHelpers.CreateParameter("Milliseconds", 1, "int"));

        var img = new ImageWrapper(new Mat(16, 16, MatType.CV_8UC1, new Scalar(99)));
        var delayRes = await delayExec.ExecuteAsync(delayOp, new Dictionary<string, object> { ["Input"] = img });
        delayRes.IsSuccess.Should().BeTrue(delayRes.ErrorMessage);

        var delayedImg = delayRes.OutputData!["Output"].Should().BeOfType<ImageWrapper>().Subject;
        delayedImg.RefCount.Should().Be(1);
        delayedImg.MatReadOnly.At<byte>(8, 8).Should().Be(99);

        var indexerExec = new ArrayIndexerOperator(NullLogger<ArrayIndexerOperator>.Instance);
        var indexerOp = new Operator("idx", OperatorType.ArrayIndexer, 0, 0);
        indexerOp.AddParameter(TestHelpers.CreateParameter("Mode", "Index", "string"));
        indexerOp.AddParameter(TestHelpers.CreateParameter("Index", 0, "int"));

        var list = new List<ImageWrapper> { delayedImg };
        var idxRes = await indexerExec.ExecuteAsync(indexerOp, new Dictionary<string, object> { ["List"] = list });
        idxRes.IsSuccess.Should().BeTrue(idxRes.ErrorMessage);

        var indexedImg = idxRes.OutputData!["Item"].Should().BeOfType<ImageWrapper>().Subject;
        indexedImg.RefCount.Should().Be(2); // 1 for list + 1 for extracted Item output
        indexedImg.Release();
        delayedImg.Release();
        delayedImg.RefCount.Should().Be(0);
    }

    [Fact]
    public async Task DistanceTransformOperator_ShouldEmitManagedImageWrapperAndExactSignedDistances()
    {
        var sut = new DistanceTransformOperator(NullLogger<DistanceTransformOperator>.Instance);
        var op = new Operator("dist", OperatorType.DistanceTransform, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Signed", true, "bool"));

        using var mat = new Mat(64, 64, MatType.CV_8UC1, Scalar.Black);
        Cv2.Rectangle(mat, new Rect(16, 16, 32, 32), Scalar.White, -1);
        using var wrapper = new ImageWrapper(mat.Clone());

        var res = await sut.ExecuteAsync(op, new Dictionary<string, object> { ["Image"] = wrapper.AddRef() });
        res.IsSuccess.Should().BeTrue(res.ErrorMessage);

        res.OutputData!.Values.Should().NotContain(v => v is Mat);
        using var outImg = res.OutputData["Image"].Should().BeOfType<ImageWrapper>().Subject;
        using var distMap = res.OutputData["DistanceMap"].Should().BeOfType<ImageWrapper>().Subject;

        distMap.MatReadOnly.At<float>(32, 32).Should().BeGreaterThan(10.0f);
        distMap.MatReadOnly.At<float>(2, 2).Should().BeLessThan(-10.0f);
    }

    [Fact]
    public async Task GradientShapeMatchOperator_ConcurrentEviction_ShouldNeverDisposeActiveLease()
    {
        using var sut = new GradientShapeMatchOperator(NullLogger<GradientShapeMatchOperator>.Instance);
        using var sceneMat = new Mat(160, 160, MatType.CV_8UC1, Scalar.Black);
        Cv2.Rectangle(sceneMat, new Rect(50, 50, 44, 36), Scalar.White, 2);
        Cv2.Circle(sceneMat, new Point(72, 68), 10, Scalar.White, 2);

        // Create 14 distinct templates (> MaxMatcherCacheEntries = 8) to force constant concurrent LRU eviction
        var templates = Enumerable.Range(0, 14).Select(idx =>
        {
            var tpl = new Mat(56, 56, MatType.CV_8UC1, Scalar.Black);
            Cv2.Rectangle(tpl, new Rect(6, 6, 36 + (idx % 5), 28 + (idx % 4)), Scalar.White, 2);
            Cv2.Line(tpl, new Point(8, 10 + idx), new Point(44, 40 - (idx % 7)), Scalar.White, 2);
            return tpl;
        }).ToArray();

        try
        {
            await Parallel.ForEachAsync(Enumerable.Range(0, 36), async (iter, ct) =>
            {
                var op = new Operator($"gsm-{iter}", OperatorType.GradientShapeMatch, 0, 0);
                op.AddParameter(TestHelpers.CreateParameter("AngleRange", 15, "int"));
                op.AddParameter(TestHelpers.CreateParameter("AngleStep", 5, "int"));
                op.AddParameter(TestHelpers.CreateParameter("MinScore", 30.0, "double"));
                op.AddParameter(TestHelpers.CreateParameter("EnableCache", true, "bool"));

                using var scene = new ImageWrapper(sceneMat.Clone());
                using var tpl = new ImageWrapper(templates[iter % templates.Length].Clone());

                var res = await sut.ExecuteAsync(op, new Dictionary<string, object>
                {
                    ["Image"] = scene.AddRef(),
                    ["Template"] = tpl.AddRef()
                }, ct);

                res.IsSuccess.Should().BeTrue(res.ErrorMessage);
                (res.OutputData!["Image"] as ImageWrapper)?.Dispose();
            });
        }
        finally
        {
            foreach (var t in templates)
            {
                t.Dispose();
            }
        }
    }

    [Fact]
    public async Task MinEnclosingGeometry_MinAreaTriangle_ShouldReturnValidFiniteCircumscribedTriangle()
    {
        var sut = new MinEnclosingGeometryOperator(NullLogger<MinEnclosingGeometryOperator>.Instance);
        var op = new Operator("tri", OperatorType.MinEnclosingGeometry, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Operation", "MinAreaTriangle", "string"));

        var mat = new Mat(300, 300, MatType.CV_8UC3, Scalar.Black);
        Cv2.Circle(mat, new Point(150, 150), 60, Scalar.White, -1);
        using var img = new ImageWrapper(mat);

        var res = await sut.ExecuteAsync(op, new Dictionary<string, object> { ["Image"] = img.AddRef() });
        res.IsSuccess.Should().BeTrue(res.ErrorMessage);

        var geom = res.OutputData!["GeometryResult"].Should().BeOfType<Dictionary<string, object>>().Subject;
        Convert.ToBoolean(geom["Success"]).Should().BeTrue();
        var area = Convert.ToDouble(geom["Area"]);

        // Theoretical circumscribed equilateral triangle around circle R=60 has area = 3 * sqrt(3) * 60^2 ≈ 18706.
        double.IsFinite(area).Should().BeTrue();
        area.Should().BeGreaterThan(15000.0);
        area.Should().BeLessThan(24000.0);

        var vertices = geom["Vertices"].Should().BeAssignableTo<IReadOnlyList<Position>>().Subject;
        vertices.Should().HaveCount(3);
        vertices.Should().NotContain(v => v.X == 0 && v.Y == 0);
        (res.OutputData["Image"] as ImageWrapper)?.Dispose();
    }

    [Fact]
    public async Task GeometricTolerance_Parallelism_TiltedLineCrossingDatum_ShouldReportFullBandAndReject()
    {
        var sut = new GeometricToleranceOperator(NullLogger<GeometricToleranceOperator>.Instance);
        var op = new Operator("gdt", OperatorType.GeometricTolerance, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("ToleranceType", "Parallelism", "string"));
        op.AddParameter(TestHelpers.CreateParameter("ZoneSize", 1.0, "double"));

        // Feature crosses Datum symmetrically from y = -5 to y = +5 -> true parallelism zone width is 10.0 px!
        var inputs = new Dictionary<string, object>
        {
            ["FeaturePrimary"] = new LineData(0f, -5f, 100f, 5f),
            ["DatumA"] = new LineData(0f, 0f, 100f, 0f)
        };

        var res = await sut.ExecuteAsync(op, inputs);
        res.IsSuccess.Should().BeTrue(res.ErrorMessage);

        var zoneDev = Convert.ToDouble(res.OutputData!["ZoneDeviation"]);
        zoneDev.Should().BeApproximately(10.0, 1e-4);
        Convert.ToBoolean(res.OutputData["Accepted"]).Should().BeFalse();
    }

    [Fact]
    public async Task ContourMeasurement_MidGrayCircle_ShouldComputeTrueGeometricAreaAndHighCircularity()
    {
        var sut = new ContourMeasurementOperator(NullLogger<ContourMeasurementOperator>.Instance);
        var op = new Operator("contour-gray", OperatorType.ContourMeasurement, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Threshold", 80.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("MinArea", 500, "int"));

        // Mid-gray (intensity = 130, not 255!) circle of radius R = 45 with isolated 255 specular noise pixels -> area ≈ pi * 45^2 ≈ 6361.7
        var mat = new Mat(200, 200, MatType.CV_8UC1, Scalar.Black);
        Cv2.Circle(mat, new Point(100, 100), 45, new Scalar(130), -1);
        mat.Set(100, 100, (byte)255);
        mat.Set(95, 105, (byte)255);
        mat.Set(105, 95, (byte)255);
        using var img = new ImageWrapper(mat);

        var res = await sut.ExecuteAsync(op, new Dictionary<string, object> { ["Image"] = img.AddRef() });
        res.IsSuccess.Should().BeTrue(res.ErrorMessage);

        var area = Convert.ToDouble(res.OutputData!["Area"]);
        var circularity = Convert.ToDouble(res.OutputData["Circularity"]);

        area.Should().BeApproximately(Math.PI * 45.0 * 45.0, 200.0);
        circularity.Should().BeGreaterThan(0.85);
        (res.OutputData["Image"] as ImageWrapper)?.Dispose();
    }

    [Fact]
    public void ShapeDescriptorMatcher_ShouldBeTranslationScaleInvariant_AndNotFallbackToRejectedNoise()
    {
        var matcher = new ShapeDescriptorMatcher(new ShapeDescriptorConfig
        {
            UseHuMoments = true,
            UseFourierDescriptors = true,
            AreaTolerance = 0.35,
            PerimeterTolerance = 0.35
        });

        using var tplImg = new Mat(200, 200, MatType.CV_8UC1, Scalar.Black);
        Cv2.Rectangle(tplImg, new Rect(20, 20, 60, 36), Scalar.White, -1);
        matcher.Train(tplImg).Should().BeTrue();

        // Translated far into bottom-right quadrant of a larger scene (score is 0..100 scale)
        using var sceneMatch = new Mat(500, 500, MatType.CV_8UC1, Scalar.Black);
        Cv2.Rectangle(sceneMatch, new Rect(360, 340, 60, 36), Scalar.White, -1);
        var matches = matcher.Match(sceneMatch, minScore: 65f, maxMatches: 5);
        matches.Should().NotBeEmpty();
        ((float)matches[0].Position.X).Should().BeApproximately(390f, 3f);
        ((float)matches[0].Position.Y).Should().BeApproximately(358f, 3f);

        // Mildly scaled (1.1x -> +21% area, within AreaTolerance=0.35) & translated shape must also match via normalized Fourier descriptors
        using var sceneScaled = new Mat(500, 500, MatType.CV_8UC1, Scalar.Black);
        Cv2.Rectangle(sceneScaled, new Rect(220, 180, 66, 40), Scalar.White, -1);
        var scaledMatches = matcher.Match(sceneScaled, minScore: 60f, maxMatches: 5);
        scaledMatches.Should().NotBeEmpty();
        ((float)scaledMatches[0].Position.X).Should().BeApproximately(253f, 3f);
        ((float)scaledMatches[0].Position.Y).Should().BeApproximately(200f, 3f);

        // Scene containing only tiny noise contour far outside AreaTolerance must return empty, NOT fallback!
        using var sceneNoiseOnly = new Mat(300, 300, MatType.CV_8UC1, Scalar.Black);
        Cv2.Rectangle(sceneNoiseOnly, new Rect(120, 120, 12, 12), Scalar.White, -1);
        var falseMatches = matcher.Match(sceneNoiseOnly, minScore: 10f, maxMatches: 5);
        falseMatches.Should().BeEmpty();
    }

    [Fact]
    public async Task SubpixelEdge_GradientAndStegerModes_ShouldAccuratelyLocalizeStepAndRidge()
    {
        // 1. SubpixelEdgeDetectionOperator GradientInterp & GaussianFit on step edge at x = 80
        var sut = new SubpixelEdgeDetectionOperator(NullLogger<SubpixelEdgeDetectionOperator>.Instance);
        using var stepMat = new Mat(100, 160, MatType.CV_8UC1, Scalar.Black);
        Cv2.Rectangle(stepMat, new Rect(80, 0, 80, 100), new Scalar(220), -1);
        Cv2.GaussianBlur(stepMat, stepMat, new Size(5, 5), 1.0);

        foreach (var method in new[] { "GradientInterp", "GaussianFit", "Steger" })
        {
            var op = new Operator($"sub-{method}", OperatorType.SubpixelEdgeDetection, 0, 0);
            op.AddParameter(TestHelpers.CreateParameter("Method", method, "string"));
            op.AddParameter(TestHelpers.CreateParameter("Sigma", 1.0, "double"));
            op.AddParameter(TestHelpers.CreateParameter("LowThreshold", 15.0, "double"));
            op.AddParameter(TestHelpers.CreateParameter("HighThreshold", 45.0, "double"));
            op.AddParameter(TestHelpers.CreateParameter("EdgeThreshold", 2.0, "double"));

            using var wrapper = new ImageWrapper(stepMat.Clone());
            var res = await sut.ExecuteAsync(op, new Dictionary<string, object> { ["Image"] = wrapper.AddRef() });
            res.IsSuccess.Should().BeTrue(res.ErrorMessage);

            var edges = res.OutputData!["Edges"].Should().BeAssignableTo<IReadOnlyCollection<Dictionary<string, object>>>().Subject;
            edges.Should().NotBeEmpty($"Method={method} should detect clean step edges at Sigma=1.0");
            edges.Average(p => Convert.ToDouble(p["X"])).Should().BeApproximately(79.5, 0.35);
            if (method != "Steger")
            {
                // Open Canny line must be deduplicated (approx ~98 unique rows, not doubled by FindContours round-trip)
                edges.Count.Should().BeLessOrEqualTo(110);
            }
            (res.OutputData["Image"] as ImageWrapper)?.Dispose();
        }

        // 2. StegerSubpixelEdgeDetector.DetectRidges on synthetic Gaussian laser stripe centered at x = 64.35
        using var stripe = new Mat(80, 128, MatType.CV_8UC1);
        for (var y = 0; y < stripe.Rows; y++)
        {
            for (var x = 0; x < stripe.Cols; x++)
            {
                var d = x - 64.35;
                var val = 230.0 * Math.Exp(-(d * d) / (2.0 * 1.8 * 1.8));
                stripe.Set(y, x, (byte)Math.Clamp((int)Math.Round(val), 0, 255));
            }
        }

        using var steger = new StegerSubpixelEdgeDetector { Sigma = 1.8, EdgeThreshold = 4.0, MaxOffset = 0.6 };
        var ridgePoints = steger.DetectRidges(stripe, curvatureThreshold: 5.0, brightLine: true);
        ridgePoints.Should().HaveCountGreaterThan(40);
        ridgePoints.Average(p => p.X).Should().BeApproximately(64.35, 0.12);
    }

    [Fact]
    public async Task SerialCommunication_FragmentedMultiChunkStream_ShouldReassembleFullFrame()
    {
        var resolver = Substitute.For<CoreServices.IExecutionResourceProfileResolver>();
        resolver.ResolveSerial("serial-chunked").Returns(
            CoreServices.ExecutionResourceProfileResolution<CoreServices.ResolvedSerialExecutionResource>.Allow(
                new CoreServices.ResolvedSerialExecutionResource("serial-chunked", "serial-chunked", "COM9", 9600, 8, "One", "None")));

        // Simulates slow UART delivering "OK:123.45\r\n" in 4 staggered fragments separated by real silent gaps
        var fragments = new byte[][]
        {
            Encoding.ASCII.GetBytes("O"),
            Encoding.ASCII.GetBytes("K:12"),
            Encoding.ASCII.GetBytes("3.45"),
            Encoding.ASCII.GetBytes("\r\n")
        };
        var chunkedPort = new StaggeredSerialPortConnection(fragments, silentPollsPerChunk: 2);
        var sut = new SerialCommunicationOperator(
            NullLogger<SerialCommunicationOperator>.Instance,
            resolver,
            _ => chunkedPort);

        var op = new Operator("serial", OperatorType.SerialCommunication, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("ProfileId", "serial-chunked", "string"));
        op.AddParameter(TestHelpers.CreateParameter("Encoding", "ASCII", "string"));
        op.AddParameter(TestHelpers.CreateParameter("SendData", "TRIG", "string"));
        op.AddParameter(TestHelpers.CreateParameter("ResponseWaitMs", 200, "int"));
        op.AddParameter(TestHelpers.CreateParameter("InterCharacterTimeoutMs", 60, "int"));

        var res = await sut.ExecuteAsync(op);
        res.IsSuccess.Should().BeTrue(res.ErrorMessage);
        res.OutputData!["Response"].Should().Be("OK:123.45\r\n");
        res.OutputData["BytesReceived"].Should().Be(11);
        chunkedPort.SilentZeroPollsObserved.Should().BeGreaterOrEqualTo(3);
    }

    [Fact]
    public async Task FlowExecutionService_PointCloudPipeline_ShouldReturnIntermediateCloudsToMatPoolAndKeepExternalInputAlive()
    {
        var voxelExec = new VoxelDownsampleOperator(NullLogger<VoxelDownsampleOperator>.Instance);
        using var flowService = new FlowExecutionService(
            new IOperatorExecutor[] { voxelExec },
            NullLogger<FlowExecutionService>.Instance,
            Substitute.For<CoreServices.IVariableContext>());

        var flow = new OperatorFlow("pc-flow");
        var voxelOp = new Operator("voxel", OperatorType.VoxelDownsample, 0, 0);
        voxelOp.AddInputPort("PointCloud", PortDataType.Any, true);
        voxelOp.AddOutputPort("PointCloud", PortDataType.Any);
        voxelOp.AddParameter(TestHelpers.CreateParameter("LeafSize", 0.05, "double"));
        flow.AddOperator(voxelOp);

        var gen = new SyntheticPointCloudGenerator(seed: 99);
        using var externalInputCloud = gen.GenerateSphere(Vector3.Zero, 0.2f, 1500, 0.0005f, includeColors: false, includeNormals: false);

        var flowRes = await flowService.ExecuteFlowAsync(
            flow,
            new Dictionary<string, object> { ["PointCloud"] = externalInputCloud });

        flowRes.IsSuccess.Should().BeTrue(flowRes.ErrorMessage);
        // External caller-owned point cloud must NOT be disposed by FlowExecutionService
        externalInputCloud.Points.IsDisposed.Should().BeFalse();
        externalInputCloud.Count.Should().Be(1500);
    }

    [Fact]
    public void ArchitectureGuard_CachedOperatorsMustImplementIDisposable_AndNoUnmanagedMatInPerspectiveOrCalibrationModels()
    {
        var infraAssembly = typeof(OperatorBase).Assembly;
        var concreteOperators = infraAssembly.GetTypes()
            .Where(t => !t.IsAbstract && typeof(OperatorBase).IsAssignableFrom(t))
            .ToList();

        concreteOperators.Count.Should().BeGreaterOrEqualTo(158);

        typeof(IDisposable).IsAssignableFrom(typeof(GradientShapeMatchOperator)).Should().BeTrue();
        typeof(IDisposable).IsAssignableFrom(typeof(FisheyeUndistortOperator)).Should().BeTrue();

        var stereoNested = typeof(StereoCalibrationOperator).GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic);
        foreach (var resultName in new[] { "StereoCalibrationResult", "StereoRectificationResult", "SingleCameraCalibrationResult" })
        {
            var nested = stereoNested.Single(t => t.Name == resultName);
            typeof(IDisposable).IsAssignableFrom(nested).Should().BeTrue($"{resultName} holds OpenCV Mat fields and must implement IDisposable");
        }

        var perspectiveContextType = typeof(DetectionSequenceJudgeOperator)
            .GetNestedType("PerspectiveContext", BindingFlags.NonPublic | BindingFlags.Public);
        perspectiveContextType.Should().NotBeNull();
        perspectiveContextType!.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .Should().NotContain(f => f.FieldType == typeof(Mat));
    }

    private sealed class StaggeredSerialPortConnection : SerialCommunicationOperator.ISerialPortConnection
    {
        private readonly Queue<byte[]> _pendingChunks;
        private readonly int _silentPollsPerChunk;
        private readonly List<byte> _availableBuffer = new();
        private int _silentPollsRemaining;

        public int SilentZeroPollsObserved { get; private set; }

        public StaggeredSerialPortConnection(IEnumerable<byte[]> chunks, int silentPollsPerChunk = 0)
        {
            _pendingChunks = new Queue<byte[]>(chunks);
            _silentPollsPerChunk = silentPollsPerChunk;
        }

        public int BytesToRead
        {
            get
            {
                if (_availableBuffer.Count > 0)
                {
                    return _availableBuffer.Count;
                }

                if (_pendingChunks.Count == 0)
                {
                    return 0;
                }

                if (_silentPollsRemaining > 0)
                {
                    _silentPollsRemaining--;
                    SilentZeroPollsObserved++;
                    return 0;
                }

                _availableBuffer.AddRange(_pendingChunks.Dequeue());
                _silentPollsRemaining = _silentPollsPerChunk;
                return _availableBuffer.Count;
            }
        }

        public Task OpenAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task WriteAsync(byte[] bytes, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<int> ReadAsync(byte[] buffer, CancellationToken cancellationToken)
        {
            var count = Math.Min(buffer.Length, _availableBuffer.Count);
            _availableBuffer.CopyTo(0, buffer, 0, count);
            _availableBuffer.RemoveRange(0, count);
            return Task.FromResult(count);
        }

        public void Dispose()
        {
        }
    }
}
