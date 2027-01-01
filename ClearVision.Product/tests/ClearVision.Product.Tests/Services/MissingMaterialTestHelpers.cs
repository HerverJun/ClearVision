using ClearVision.Product.Application.DTOs;
using ClearVision.Product.Application.Services;
using ClearVision.Product.Core.Cameras;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Streaming;
using ClearVision.Product.Infrastructure.Cameras;
using NSubstitute;
using OpenCvSharp;

namespace ClearVision.Product.Tests.Services;

internal sealed class MissingMaterialWindowsOnlyFactAttribute : FactAttribute
{
    public MissingMaterialWindowsOnlyFactAttribute()
    {
        if (!OperatingSystem.IsWindows())
        {
            Skip = "Requires Windows native OpenCvSharp.";
        }
    }
}

internal sealed class StreamDelegatingManagedAcquisition(CameraFrameStreamCoordinator stream) : IImageAcquisitionService
{
    public async Task<ImageDto> AcquireFromCameraAsync(string cameraId, CancellationToken cancellationToken = default)
    {
        var frame = await stream.AcquireFrameAsync(cameraId, cancellationToken);
        return new ImageDto
        {
            Id = Guid.NewGuid(),
            Name = $"cam-{frame.Sequence}.png",
            Format = "png",
            Width = frame.Width,
            Height = frame.Height,
            DataBase64 = Convert.ToBase64String(frame.ImageData),
            CreatedAt = DateTime.UtcNow
        };
    }

    public Task<ImageDto> LoadFromFileAsync(string filePath, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<ImageDto> LoadFromBytesAsync(byte[] imageData, string? fileName = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<ImageDto> LoadFromBase64Async(string base64String, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<ImageDto> ConvertEnvelopeToImageAsync(FrameEnvelope envelope, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task StartContinuousAcquisitionAsync(string cameraId, int frameRate, Func<ImageDto, Task> onFrameAcquired, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task StopContinuousAcquisitionAsync(string cameraId) => Task.CompletedTask;
    public Task<IEnumerable<string>> GetSupportedFormatsAsync() => Task.FromResult<IEnumerable<string>>(["png"]);
    public Task<ImageValidationResult> ValidateImageFileAsync(string filePath) => throw new NotSupportedException();
    public Task<ImageDto> PreprocessAsync(Guid imageId, ImagePreprocessOptions options) => throw new NotSupportedException();
    public Task<string> SaveToFileAsync(Guid imageId, string filePath, string format = "png", int quality = 95) => throw new NotSupportedException();
    public Task<ImageInfoDto?> GetImageInfoAsync(Guid imageId) => Task.FromResult<ImageInfoDto?>(null);
    public Task ReleaseImageAsync(Guid imageId) => Task.CompletedTask;
}

internal sealed class SilentIndustrialCamera : IIndustrialCamera
{
    private volatile bool _isConnected = true;
    private volatile bool _isAcquiring;
    private int _startAcquisitionCount;

    public string CameraId => "silent-sim";
    public string Name => "SilentSimCamera";
    public bool IsConnected => _isConnected;
    public bool IsAcquiring => _isAcquiring;
    public int StartAcquisitionCount => Volatile.Read(ref _startAcquisitionCount);
    public CameraTriggerMode TriggerMode { get; private set; } = CameraTriggerMode.External;
    public CameraPixelFormat PixelFormat { get; private set; } = CameraPixelFormat.Mono8;
    public event EventHandler<CameraFrameReceivedEventArgs>? FrameReceived;

    public Task ConnectAsync() { _isConnected = true; return Task.CompletedTask; }
    public Task DisconnectAsync() { _isConnected = false; _isAcquiring = false; return Task.CompletedTask; }
    public Task<byte[]> AcquireSingleFrameAsync() => Task.FromResult(new byte[] { 1, 2, 3, 4 });
    public Task StartContinuousAcquisitionAsync(Func<byte[], Task> frameCallback) { Interlocked.Increment(ref _startAcquisitionCount); _isAcquiring = true; return Task.CompletedTask; }
    public Task StopContinuousAcquisitionAsync() { _isAcquiring = false; return Task.CompletedTask; }
    public Task SetExposureTimeAsync(double exposureTimeUs) => Task.CompletedTask;
    public Task SetGainAsync(double gainDb) => Task.CompletedTask;
    public Task SetTriggerModeAsync(CameraTriggerMode mode, string? hardwareTriggerSource = null) { TriggerMode = mode; return Task.CompletedTask; }
    public Task SetPixelFormatAsync(CameraPixelFormat pixelFormat) { PixelFormat = pixelFormat; return Task.CompletedTask; }
    public Task ExecuteSoftwareTriggerAsync() => Task.CompletedTask;
    public CameraParameters GetParameters() => new() { Width = 16, Height = 16 };
    public void Dispose() { _isConnected = false; _isAcquiring = false; }

    public void EmitSyntheticFrame()
    {
        FrameReceived?.Invoke(this, new CameraFrameReceivedEventArgs
        {
            ImageData = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A],
            Width = 16,
            Height = 16
        });
    }

    public void EmitPngFrame(byte intensity)
    {
        // FrameDifferenceArrivalDetector 默认 MinChangePixels = 500，因此使用 32x32 (1024 px) 图像确保真实触发到达信号。
        using var mat = new Mat(32, 32, MatType.CV_8UC1, new Scalar(intensity));
        FrameReceived?.Invoke(this, new CameraFrameReceivedEventArgs
        {
            ImageData = mat.ToBytes(".png"),
            Width = 32,
            Height = 32
        });
    }

    public void SimulateDisconnect()
    {
        _isConnected = false;
        _isAcquiring = false;
    }

    public static ICameraManager CreateExternalCameraManager(string bindingId, SilentIndustrialCamera camera)
    {
        var binding = new CameraBindingConfig
        {
            Id = bindingId,
            SerialNumber = $"SN-{bindingId}",
            IsEnabled = true,
            TriggerMode = "External",
            HardwareTriggerSource = "Line0"
        };
        var manager = Substitute.For<ICameraManager>();
        manager.GetBindings().Returns([binding]);
        manager.GetCamera(binding.SerialNumber).Returns(camera);
        manager.GetCamera(bindingId).Returns(camera);
        manager.AcquireByBindingLeaseAsync(bindingId, Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                var lease = Substitute.For<ICameraLease>();
                lease.Camera.Returns(camera);
                return Task.FromResult(lease);
            });
        return manager;
    }
}
