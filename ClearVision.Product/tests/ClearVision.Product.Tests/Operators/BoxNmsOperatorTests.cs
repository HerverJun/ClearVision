using System.Collections;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;
using OpenCvSharp;
using Xunit;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Data, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "data-platform", Suites = "DataProcessingPhase1;DataProcessingPhase2")]

public class BoxNmsOperatorTests
{
    private readonly BoxNmsOperator _operator;

    public BoxNmsOperatorTests()
    {
        _operator = new BoxNmsOperator(Substitute.For<ILogger<BoxNmsOperator>>());
    }

    [Fact]
    public void OperatorType_ShouldBeBoxNms()
    {
        Assert.Equal(OperatorType.BoxNms, _operator.OperatorType);
    }

    [Fact]
    public async Task ExecuteAsync_WithOverlappingBoxes_ShouldReduceCount()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "IouThreshold", 0.5 },
            { "ScoreThreshold", 0.1 },
            { "MaxDetections", 10 }
        });

        var detections = new DetectionList(new[]
        {
            new DetectionResult("defect", 0.95f, 10, 10, 40, 40),
            new DetectionResult("defect", 0.85f, 12, 12, 40, 40),
            new DetectionResult("defect", 0.75f, 80, 80, 30, 30)
        });

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object> { { "Detections", detections } });

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.OutputData);
        Assert.Equal(2, (int)result.OutputData!["Count"]);
        result.OutputData["InputCount"].Should().Be(3);
        result.OutputData["SuppressedCount"].Should().Be(1);
        result.OutputData["SuppressedDetections"].Should().BeOfType<DetectionList>();
        result.OutputData["Diagnostics"].Should().BeAssignableTo<Dictionary<string, object>>();
    }

    [Fact]
    public async Task ExecuteAsync_WithCaseVariantLabels_ShouldSuppressAsSameClass()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "IouThreshold", 0.5 },
            { "ScoreThreshold", 0.1 },
            { "MaxDetections", 10 }
        });

        var detections = new DetectionList(new[]
        {
            new DetectionResult("Defect", 0.95f, 10, 10, 40, 40),
            new DetectionResult("defect", 0.85f, 12, 12, 40, 40),
            new DetectionResult("DEFECT", 0.75f, 80, 80, 30, 30)
        });

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object> { { "Detections", detections } });

        result.IsSuccess.Should().BeTrue();
        result.OutputData.Should().NotBeNull();
        result.OutputData!["Count"].Should().Be(2);
        result.OutputData["SuppressedCount"].Should().Be(1);

        var keptDetections = result.OutputData["Detections"].Should().BeOfType<DetectionList>().Subject;
        keptDetections.Detections.Should().ContainSingle(d => d.Confidence == 0.95f);
        keptDetections.Detections.Should().ContainSingle(d => d.Confidence == 0.75f);
        keptDetections.Detections.Should().NotContain(d => d.Confidence == 0.85f);
    }

    [Fact]
    public async Task ExecuteAsync_WhenMaxDetectionsTrimsResults_ShouldCountTrimmedBoxesAsSuppressed()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "IouThreshold", 0.5 },
            { "ScoreThreshold", 0.1 },
            { "MaxDetections", 2 }
        });

        var detections = new DetectionList(new[]
        {
            new DetectionResult("wire", 0.99f, 10, 10, 10, 10),
            new DetectionResult("wire", 0.89f, 40, 10, 10, 10),
            new DetectionResult("wire", 0.79f, 70, 10, 10, 10)
        });

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object> { { "Detections", detections } });

        result.IsSuccess.Should().BeTrue();
        result.OutputData.Should().NotBeNull();
        result.OutputData!["Count"].Should().Be(2);
        result.OutputData["SuppressedCount"].Should().Be(1);
        var suppressedDetections = result.OutputData["SuppressedDetections"].Should().BeOfType<DetectionList>().Subject;
        suppressedDetections.Count.Should().Be(1);
        suppressedDetections.Detections.Single().Confidence.Should().Be(0.79f);

        var diagnostics = result.OutputData["Diagnostics"].Should().BeAssignableTo<Dictionary<string, object>>().Subject;
        diagnostics["SuppressedCount"].Should().Be(1);
    }

    [Fact]
    public async Task ExecuteAsync_WithValueIdenticalSuppressedBoxes_ShouldPreserveSuppressedInstances()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "IouThreshold", 0.5 },
            { "ScoreThreshold", 0.1 },
            { "MaxDetections", 10 }
        });

        var detections = new DetectionList(new[]
        {
            new DetectionResult("defect", 0.9f, 10, 10, 20, 20),
            new DetectionResult("defect", 0.8f, 10, 10, 20, 20),
            new DetectionResult("defect", 0.8f, 10, 10, 20, 20)
        });

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object> { { "Detections", detections } });

        result.IsSuccess.Should().BeTrue();
        result.OutputData.Should().NotBeNull();
        result.OutputData!["Count"].Should().Be(1);
        result.OutputData["SuppressedCount"].Should().Be(2);
        var suppressed = result.OutputData["SuppressedDetections"].Should().BeOfType<DetectionList>().Subject;
        suppressed.Count.Should().Be(2);
    }

    [Fact]
    public async Task ExecuteAsync_WhenScoresTie_ShouldUseStableOrderingForTrim()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "IouThreshold", 0.99 },
            { "ScoreThreshold", 0.1 },
            { "MaxDetections", 2 }
        });

        var detections = new DetectionList(new[]
        {
            new DetectionResult("defect", 0.9f, 30, 10, 10, 10),
            new DetectionResult("defect", 0.9f, 20, 10, 10, 10),
            new DetectionResult("defect", 0.9f, 10, 10, 10, 10)
        });

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object> { { "Detections", detections } });

        result.IsSuccess.Should().BeTrue();
        result.OutputData.Should().NotBeNull();
        var kept = result.OutputData!["Detections"].Should().BeOfType<DetectionList>().Subject;
        kept.Detections.Select(d => d.X).Should().Equal(10f, 20f);
        var suppressed = result.OutputData["SuppressedDetections"].Should().BeOfType<DetectionList>().Subject;
        suppressed.Detections.Single().X.Should().Be(30f);
    }

    [Fact]
    public async Task ExecuteAsync_WithEmptyNonGenericCollection_ShouldReturnSuccessAndEmptyResult()
    {
        var op = CreateOperator(new Dictionary<string, object>());

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            { "Detections", new ArrayList() }
        });

        result.IsSuccess.Should().BeTrue();
        result.OutputData.Should().NotBeNull();
        result.OutputData!["Count"].Should().Be(0);
        result.OutputData["InputCount"].Should().Be(0);
        result.OutputData["SuppressedCount"].Should().Be(0);
    }

    [Fact]
    public void ValidateParameters_WithInvalidIou_ShouldReturnInvalid()
    {
        var op = CreateOperator(new Dictionary<string, object> { { "IouThreshold", 0.01 } });

        var validation = _operator.ValidateParameters(op);

        Assert.False(validation.IsValid);
    }

    [Fact]
    public async Task ExecuteAsync_WithClassAgnosticEnabled_ShouldSuppressOverlappingBoxesAcrossClasses()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "IouThreshold", 0.45 },
            { "ScoreThreshold", 0.2 },
            { "MaxDetections", 10 },
            { "ClassAgnostic", true }
        });

        var detections = new DetectionList(new[]
        {
            new DetectionResult("scratch", 0.96f, 10, 10, 50, 50),
            new DetectionResult("dent", 0.88f, 12, 12, 50, 50),
            new DetectionResult("stain", 0.77f, 120, 120, 40, 40)
        });

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object> { { "Detections", detections } });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["Count"].Should().Be(2);
        result.OutputData["SuppressedCount"].Should().Be(1);
        var suppressed = result.OutputData["SuppressedDetections"].Should().BeOfType<DetectionList>().Subject;
        suppressed.Detections.Single().Label.Should().Be("dent");
    }

    [Fact]
    public async Task ExecuteAsync_WithZeroAreaDegenerateAndLowScoreBoxes_ShouldIsolateAndReportExactDiagnostics()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "IouThreshold", 0.5 },
            { "ScoreThreshold", 0.3 },
            { "MaxDetections", 10 }
        });

        var detections = new DetectionList(new[]
        {
            new DetectionResult("pin", 0.99f, 15, 15, 0, 25),
            new DetectionResult("pin", 0.94f, 15, 15, 30, 30),
            new DetectionResult("pin", 0.82f, 16, 16, 30, 30),
            new DetectionResult("pin", 0.15f, 90, 90, 20, 20)
        });

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object> { { "Detections", detections } });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["InputCount"].Should().Be(4);
        result.OutputData["Count"].Should().Be(1);
        result.OutputData["SuppressedCount"].Should().Be(1);

        var diagnostics = result.OutputData["Diagnostics"].Should().BeAssignableTo<Dictionary<string, object>>().Subject;
        diagnostics["DegenerateFilteredCount"].Should().Be(1);
        diagnostics["BelowScoreFilteredCount"].Should().Be(1);
        diagnostics["CandidateCount"].Should().Be(2);
        diagnostics["IouSuppressedCount"].Should().Be(1);
        diagnostics["MaxDetectionsTrimmedCount"].Should().Be(0);
    }

    [Fact]
    public async Task ExecuteAsync_WithCorruptedDetectionsOrInvalidRuntimeParameters_ShouldFailClosed()
    {
        var validOp = CreateOperator();

        var nanResult = await _operator.ExecuteAsync(validOp, new Dictionary<string, object>
        {
            ["Detections"] = new DetectionList([new DetectionResult("defect", float.NaN, 10, 10, 20, 20)])
        });
        nanResult.IsSuccess.Should().BeFalse();

        var negativeWidthResult = await _operator.ExecuteAsync(validOp, new Dictionary<string, object>
        {
            ["Detections"] = new DetectionList([new DetectionResult("defect", 0.9f, 10, 10, -20, 20)])
        });
        negativeWidthResult.IsSuccess.Should().BeFalse();

        var invalidParamOp = CreateOperator(new Dictionary<string, object> { ["IouThreshold"] = "0,45" });
        var invalidParamResult = await _operator.ExecuteAsync(invalidParamOp, new Dictionary<string, object>
        {
            ["Detections"] = new DetectionList([new DetectionResult("defect", 0.9f, 10, 10, 20, 20)])
        });
        invalidParamResult.IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_WithSourceImagePriorityMultiDepthAnd1e7Coordinates_ShouldRenderSafeBgr8Canvas()
    {
        var detections = new DetectionList(new[]
        {
            new DetectionResult("defect", 0.95f, 20, 24, 50, 40),
            new DetectionResult("defect", 0.85f, 22, 26, 50, 40),
            // 部分在画布内、另一端在 1e7 处的超大框，验证 [-16384, 16384] / 视口线段裁剪不触发 XY_SHIFT=16 定点溢出
            new DetectionResult("edge_span", 0.91f, 30, 80, 1e7f, 30),
            // 完全在视口外的超大框应跳过绘制
            new DetectionResult("far_out", 0.89f, 1e7f, 1e7f, 100, 100)
        });

        // 1. SourceImage (CV_16UC1 洁净黑底) 优先于已污染的 Image (CV_8UC3 全白底)
        using var cleanSource16U = new Mat(140, 160, MatType.CV_16UC1, new Scalar(0));
        using var dirtyFallback8U = new Mat(140, 160, MatType.CV_8UC3, new Scalar(255, 255, 255));
        var opShowSuppressed = CreateOperator(new Dictionary<string, object>
        {
            ["IouThreshold"] = 0.5,
            ["ScoreThreshold"] = 0.2,
            ["ShowSuppressed"] = true
        });

        var sourcePriorityResult = await _operator.ExecuteAsync(opShowSuppressed, new Dictionary<string, object>
        {
            ["Detections"] = detections,
            ["SourceImage"] = new ImageWrapper(cleanSource16U.Clone()),
            ["Image"] = new ImageWrapper(dirtyFallback8U.Clone())
        });

        sourcePriorityResult.IsSuccess.Should().BeTrue(sourcePriorityResult.ErrorMessage);
        var visWrapper1 = sourcePriorityResult.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
        try
        {
            var visMat1 = visWrapper1.GetMat();
            visMat1.Type().Should().Be(MatType.CV_8UC3);
            // 左上角 (2, 2) 未绘制框线处应保持洁净黑底 (0,0,0)，证明选用了 SourceImage 而非全白 Image
            visMat1.At<Vec3b>(2, 2).Should().Be(new Vec3b(0, 0, 0));
            // 保留框上边线 (x=40, y=24) 应被绘制为绿色 (0, 255, 0)
            visMat1.At<Vec3b>(24, 40).Should().Be(new Vec3b(0, 255, 0));
            // 延伸到 1e7 的框上边线在画布右边界附近 (x=155, y=80) 应被安全裁剪绘制为绿色，无回绕伪影
            visMat1.At<Vec3b>(80, 155).Should().Be(new Vec3b(0, 255, 0));
        }
        finally
        {
            visWrapper1.Release();
        }

        // 2. CV_32FC4 备用底图 + ShowSuppressed = false（不绘制红色被抑制框）
        using var floatBgra = new Mat(140, 160, MatType.CV_32FC4, new Scalar(0.2, 0.2, 0.2, 1.0));
        var opHideSuppressed = CreateOperator(new Dictionary<string, object>
        {
            ["IouThreshold"] = 0.5,
            ["ScoreThreshold"] = 0.2,
            ["ShowSuppressed"] = false
        });

        var floatResult = await _operator.ExecuteAsync(opHideSuppressed, new Dictionary<string, object>
        {
            ["Detections"] = detections,
            ["Image"] = new ImageWrapper(floatBgra.Clone())
        });

        floatResult.IsSuccess.Should().BeTrue(floatResult.ErrorMessage);
        var visWrapper2 = floatResult.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
        try
        {
            var visMat2 = visWrapper2.GetMat();
            visMat2.Type().Should().Be(MatType.CV_8UC3);
            // 被抑制框底边 (y = 26 + 40 = 66, x = 45) 在 ShowSuppressed=false 下不应出现红色像素
            visMat2.At<Vec3b>(66, 45).Item2.Should().Be(0);
        }
        finally
        {
            visWrapper2.Release();
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithUnsupportedImageDepthChannelsOrNonFiniteFloat_ShouldFailClosedViaContract()
    {
        var op = CreateOperator();
        var detections = new DetectionList([new DetectionResult("defect", 0.9f, 10, 10, 20, 20)]);

        using var unsupported64F = new Mat(32, 32, MatType.CV_64FC1, new Scalar(0.5));
        var depthRejected = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Detections"] = detections,
            ["Image"] = new ImageWrapper(unsupported64F.Clone())
        });
        depthRejected.IsSuccess.Should().BeFalse();
        depthRejected.ErrorMessage.Should().Contain("IMAGE_DEPTH_UNSUPPORTED");

        using var unsupported2Ch = new Mat(32, 32, MatType.CV_8UC2, new Scalar(10, 20));
        var channelRejected = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Detections"] = detections,
            ["SourceImage"] = new ImageWrapper(unsupported2Ch.Clone())
        });
        channelRejected.IsSuccess.Should().BeFalse();
        channelRejected.ErrorMessage.Should().Contain("IMAGE_CHANNELS_UNSUPPORTED");

        using var nanFloat = new Mat(32, 32, MatType.CV_32FC1, new Scalar(0.5));
        nanFloat.Set(5, 5, float.NaN);
        var nonFiniteRejected = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Detections"] = detections,
            ["SourceImage"] = new ImageWrapper(nanFloat.Clone())
        });
        nonFiniteRejected.IsSuccess.Should().BeFalse();
        nonFiniteRejected.ErrorMessage.Should().Contain("IMAGE_NONFINITE_INPUT");
    }

    private static Operator CreateOperator(Dictionary<string, object>? parameters = null)
    {
        var op = new Operator("BoxNms", OperatorType.BoxNms, 0, 0);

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
