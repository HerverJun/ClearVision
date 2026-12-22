using ClearVision.Product.Core.Cameras;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.Streaming;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using OpenCvSharp;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
public class ImageAcquisitionOperatorContractTests
{
    private readonly ImageAcquisitionOperator _sut = new(
        NullLogger<ImageAcquisitionOperator>.Instance,
        Substitute.For<ICameraManager>());

    [Fact]
    public void Metadata_ShouldExposeVersion110AndImageContractProvider()
    {
        var meta = typeof(ImageAcquisitionOperator)
            .GetCustomAttributes(typeof(ClearVision.Product.Core.Attributes.OperatorMetaAttribute), false)
            .Cast<ClearVision.Product.Core.Attributes.OperatorMetaAttribute>()
            .Single();
        meta.Version.Should().Be("1.1.0");

        var providerAttr = typeof(ImageAcquisitionOperator)
            .GetCustomAttributes(typeof(ClearVision.Product.Core.Attributes.OperatorImageContractProviderAttribute), false)
            .Cast<ClearVision.Product.Core.Attributes.OperatorImageContractProviderAttribute>()
            .Single();
        providerAttr.ProviderType.Should().Be(typeof(ImageAcquisitionImageContractProvider));
    }

    [Fact]
    public async Task ExecuteAsync_WithInvalidExposureTime_ShouldReturnFailure()
    {
        var op = CreateOperator(("SourceType", "File"), ("ExposureTime", -10.0));

        var result = await _sut.ExecuteAsync(op, new Dictionary<string, object>());

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("ExposureTime");
    }

    [Fact]
    public async Task ExecuteAsync_WithConflictingCameraIdAliases_ShouldReturnFailure()
    {
        var op = CreateOperator(
            ("SourceType", "Camera"),
            ("CameraId", "cam-a"),
            ("CameraBindingId", "cam-b"));

        var result = await _sut.ExecuteAsync(op, new Dictionary<string, object>());

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("Conflicting values");
    }

    [Fact]
    public async Task ExecuteAsync_WithCaseDuplicateInputPorts_ShouldReturnFailure()
    {
        var op = CreateOperator(("SourceType", "File"));
        var inputs = new Dictionary<string, object>
        {
            ["Image"] = new object(),
            ["image"] = new object()
        };

        var result = await _sut.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("Image");
    }

    [Fact]
    public async Task ExecuteAsync_WithRuntimeImageWrapper_ShouldAddRefSoOutputSurvivesInputRelease()
    {
        using var mat = new Mat(6, 10, MatType.CV_8UC3, new Scalar(15, 25, 35));
        var inputWrapper = new ImageWrapper(mat.Clone());
        var op = CreateOperator(("SourceType", "File"));

        var result = await _sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = inputWrapper
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var outputWrapper = result.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;

        // OperatorBase.ExecuteAsync already released the input reference; AddRef kept outputWrapper alive with RefCount == 1.
        outputWrapper.RefCount.Should().Be(1);
        outputWrapper.Width.Should().Be(10);
        outputWrapper.Height.Should().Be(6);
        outputWrapper.Channels.Should().Be(3);
        outputWrapper.Release();
    }

    [Theory]
    [InlineData("CV_8U", 1)]
    [InlineData("CV_16U", 1)]
    [InlineData("CV_16S", 1)]
    [InlineData("CV_32F", 3)]
    [InlineData("CV_64F", 4)]
    public async Task ExecuteAsync_WithAdmittedRuntimeMatDepths_ShouldPreserveDepthAndChannels(
        string depthName,
        int channels)
    {
        var matType = ToMatType(depthName, channels);
        using var src = new Mat(4, 6, matType, Scalar.All(1.0));
        var op = CreateOperator(("SourceType", "File"));

        var result = await _sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = src
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        using var outputWrapper = result.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
        var outMat = outputWrapper.GetMat();
        outMat.Type().Should().Be(matType);
        outMat.Channels().Should().Be(channels);
    }

    [Fact]
    public async Task ExecuteAsync_With16BitPngFile_ShouldPreserveCV16UDepth()
    {
        var filePath = Path.Combine(Path.GetTempPath(), $"cv-16u-{Guid.NewGuid():N}.png");
        try
        {
            using var src = new Mat(5, 7, MatType.CV_16UC1, new Scalar(42000));
            File.WriteAllBytes(filePath, src.ToBytes(".png"));

            var op = CreateOperator(("SourceType", "File"), ("FilePath", filePath));
            var result = await _sut.ExecuteAsync(op, new Dictionary<string, object>());

            result.IsSuccess.Should().BeTrue(result.ErrorMessage);
            using var outputWrapper = result.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
            var outMat = outputWrapper.GetMat();
            outMat.Depth().Should().Be(MatType.CV_16U);
            outMat.Channels().Should().Be(1);
            outMat.At<ushort>(0, 0).Should().Be(42000);
        }
        finally
        {
            if (File.Exists(filePath))
            {
                File.Delete(filePath);
            }
        }
    }

    [Fact]
    public async Task ExecuteAsync_With32FloatTiffFile_ShouldPreserveCV32FDepth()
    {
        var filePath = Path.Combine(Path.GetTempPath(), $"cv-32f-{Guid.NewGuid():N}.tiff");
        try
        {
            using var src = new Mat(4, 5, MatType.CV_32FC1, new Scalar(12.5));
            Cv2.ImWrite(filePath, src);

            var op = CreateOperator(("SourceType", "File"), ("FilePath", filePath));
            var result = await _sut.ExecuteAsync(op, new Dictionary<string, object>());

            result.IsSuccess.Should().BeTrue(result.ErrorMessage);
            using var outputWrapper = result.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
            var outMat = outputWrapper.GetMat();
            outMat.Depth().Should().Be(MatType.CV_32F);
            outMat.Channels().Should().Be(1);
            outMat.At<float>(0, 0).Should().BeApproximately(12.5f, 1e-4f);
        }
        finally
        {
            if (File.Exists(filePath))
            {
                File.Delete(filePath);
            }
        }
    }

    [Theory]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    public async Task ExecuteAsync_WithNonFiniteFloatInput_ShouldRejectWithContractCode(float badValue)
    {
        using var src = new Mat(3, 3, MatType.CV_32FC1, new Scalar(1.0));
        src.Set(1, 1, badValue);
        using var wrapper = new ImageWrapper(src.Clone());
        wrapper.AddRef();
        var op = CreateOperator(("SourceType", "File"));

        var result = await _sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = wrapper
        });

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("IMAGE_NONFINITE_INPUT");
    }

    [Fact]
    public async Task ExecuteAsync_WithUnsupportedCV32SInput_ShouldRejectWithDepthCode()
    {
        using var src = new Mat(3, 3, MatType.CV_32SC1, new Scalar(7));
        using var wrapper = new ImageWrapper(src.Clone());
        wrapper.AddRef();
        var op = CreateOperator(("SourceType", "File"));

        var result = await _sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = wrapper
        });

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("IMAGE_DEPTH_UNSUPPORTED");
    }

    [Fact]
    public async Task ExecuteAsync_WithUnsupported2ChannelInput_ShouldRejectWithChannelsCode()
    {
        using var src = new Mat(3, 3, MatType.CV_8UC2, new Scalar(1, 2));
        using var wrapper = new ImageWrapper(src.Clone());
        wrapper.AddRef();
        var op = CreateOperator(("SourceType", "File"));

        var result = await _sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = wrapper
        });

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("IMAGE_CHANNELS_UNSUPPORTED");
    }

    [Fact]
    public async Task ExecuteAsync_WithOversizedRawFrameEnvelope_ShouldFailBeforeRentingBuffer()
    {
        var envelope = new FrameEnvelope(
            CameraId: "cam-oversized",
            Sequence: 1,
            HostReceiveTimestampUtc: DateTimeOffset.UtcNow,
            Width: 40_000,
            Height: 10,
            PixelFormat: "Mono8",
            PayloadKind: FramePayloadKind.Raw,
            Payload: ReadOnlyMemory<byte>.Empty);
        var op = CreateOperator(("SourceType", "Camera"));

        var result = await _sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["ProvidedFrameEnvelope"] = envelope
        });

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("32768");
    }

    private static MatType ToMatType(string depthName, int channels) => (depthName, channels) switch
    {
        ("CV_8U", 1) => MatType.CV_8UC1,
        ("CV_16U", 1) => MatType.CV_16UC1,
        ("CV_16S", 1) => MatType.CV_16SC1,
        ("CV_32F", 3) => MatType.CV_32FC3,
        ("CV_64F", 4) => MatType.CV_64FC4,
        _ => throw new ArgumentOutOfRangeException(nameof(depthName))
    };

    private static Operator CreateOperator(params (string Name, object Value)[] parameters)
    {
        var op = new Operator("ImageAcquisition", OperatorType.ImageAcquisition, 0, 0);

        foreach (var (name, value) in parameters)
        {
            op.AddParameter(new Parameter(Guid.NewGuid(), name, name, string.Empty, "string", value));
        }

        return op;
    }
}
