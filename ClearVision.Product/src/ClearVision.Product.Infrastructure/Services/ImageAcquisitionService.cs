// ImageAcquisitionService.cs
// 图像采集服务实现
// 负责图像加载、采集缓存与连续采集任务管理
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using ClearVision.Product.Application.DTOs;
using ClearVision.Product.Application.Services;
using ClearVision.Product.Core.Cameras;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Exceptions;
using ClearVision.Product.Core.Streaming;
using ClearVision.Product.Infrastructure.Cameras;
using ClearVision.Product.Infrastructure.Utilities;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Services;

/// <summary>
/// 图像采集服务实现 - 简化版
/// Sprint 4: S4-005 实现
/// </summary>
public class ImageAcquisitionService : IImageAcquisitionService, IDisposable
{
    private static class ErrorMessages
    {
        public const string FileNotExist = "文件不存在";
        public const string InvalidBase64 = "无效的 Base64 字符串";
    }

    private const int MaxCacheSize = 50;
    private readonly ICameraManager _cameraManager;
    private readonly ICameraFrameStreamCoordinator _streamCoordinator;
    private readonly ITriggerInputService _triggerInputService;
    private readonly ISerialPhotoelectricTriggerInputService _serialPhotoelectricTriggerInputService;
    private readonly ILogger<ImageAcquisitionService> _logger;
    private readonly Dictionary<Guid, Mat> _imageCache = new();
    private readonly LinkedList<Guid> _cacheOrder = new();
    private readonly Dictionary<Guid, LinkedListNode<Guid>> _cacheOrderNodes = new();
    private readonly ConcurrentDictionary<string, ContinuousAcquisitionState> _continuousAcquisitions = new();
    private bool _disposed;

    private sealed class ContinuousAcquisitionState : IDisposable
    {
        private readonly CancellationTokenSource _cancellationTokenSource;
        private readonly TaskCompletionSource _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ContinuousAcquisitionState(CancellationTokenSource cancellationTokenSource)
        {
            _cancellationTokenSource = cancellationTokenSource;
        }

        public CancellationToken Token => _cancellationTokenSource.Token;
        public Task Completion => _completion.Task;

        public void Cancel()
        {
            try
            {
                _cancellationTokenSource.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        public void Complete() => _completion.TrySetResult();

        public void Dispose() => _cancellationTokenSource.Dispose();
    }

    public ImageAcquisitionService(ICameraManager cameraManager, ILogger<ImageAcquisitionService> logger)
        : this(cameraManager, NoOpCameraFrameStreamCoordinator.Instance, NoOpTriggerInputService.Instance, NoOpSerialPhotoelectricTriggerInputService.Instance, logger)
    {
    }

    public ImageAcquisitionService(
        ICameraManager cameraManager,
        ICameraFrameStreamCoordinator streamCoordinator,
        ILogger<ImageAcquisitionService> logger)
        : this(cameraManager, streamCoordinator, NoOpTriggerInputService.Instance, NoOpSerialPhotoelectricTriggerInputService.Instance, logger)
    {
    }

    public ImageAcquisitionService(
        ICameraManager cameraManager,
        ICameraFrameStreamCoordinator streamCoordinator,
        ITriggerInputService triggerInputService,
        ISerialPhotoelectricTriggerInputService serialPhotoelectricTriggerInputService,
        ILogger<ImageAcquisitionService> logger)
    {
        _cameraManager = cameraManager;
        _streamCoordinator = streamCoordinator;
        _triggerInputService = triggerInputService;
        _serialPhotoelectricTriggerInputService = serialPhotoelectricTriggerInputService;
        _logger = logger;
    }

    public async Task<ImageDto> LoadFromFileAsync(string filePath, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(filePath))
        {
            throw new FileNotFoundException(ErrorMessages.FileNotExist, filePath);
        }

        var imageData = await File.ReadAllBytesAsync(filePath, cancellationToken);
        var fileName = Path.GetFileName(filePath);

        return await LoadFromBytesAsync(imageData, fileName, cancellationToken);
    }

    public Task<ImageDto> LoadFromBytesAsync(byte[] imageData, string? fileName = null, CancellationToken cancellationToken = default)
    {
        Mat? mat = null;
        try
        {
            mat = Cv2.ImDecode(imageData, ImreadModes.Unchanged);
            if (mat.Empty())
            {
                throw new ArgumentException("无法解码图像数据");
            }

            var imageId = Guid.NewGuid();
            var width = mat.Width;
            var height = mat.Height;
            AddToCache(imageId, mat, takeOwnership: true);
            mat = null;

            var format = GetFormatFromFileName(fileName) ?? "unknown";

            return Task.FromResult(new ImageDto
            {
                Id = imageId,
                Name = fileName ?? $"{imageId}.{format}",
                Format = format,
                Width = width,
                Height = height,
                DataBase64 = Convert.ToBase64String(imageData),
                CreatedAt = DateTime.UtcNow
            });
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"加载图像失败: {ex.Message}", ex);
        }
        finally
        {
            mat?.Dispose();
        }
    }

    public Task<ImageDto> LoadFromBase64Async(string base64String, CancellationToken cancellationToken = default)
    {
        try
        {
            var imageData = Convert.FromBase64String(base64String);
            return LoadFromBytesAsync(imageData, null, cancellationToken);
        }
        catch (FormatException)
        {
            throw new ArgumentException(ErrorMessages.InvalidBase64);
        }
    }

    public async Task<ImageDto> AcquireFromCameraAsync(string cameraId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(cameraId);

        var binding = _cameraManager.RequireEnabledBinding(cameraId);

        if (CameraTriggerModeExtensions.Normalize(binding.TriggerMode).IsFrameDriven())
        {
            var streamFrame = await _streamCoordinator.AcquireFrameAsync(binding.Id, cancellationToken);
            return await CreateCameraImageDtoAsync(
                binding.Id,
                streamFrame.ImageData,
                streamFrame.Width,
                streamFrame.Height,
                cancellationToken);
        }

        await using var cameraLease = await _cameraManager.AcquireByBindingLeaseAsync(
            binding.Id,
            cancellationToken);
        var camera = cameraLease.Camera;

        try
        {
            await ApplyBindingSettingsAsync(camera, binding);
            await WaitForConfiguredSoftwareTriggerAsync(binding, cancellationToken);
            var frameData = await camera.AcquireSingleFrameAsync();
            return await CreateCameraImageDtoAsync(binding.Id, frameData, null, null, cancellationToken);
        }
        catch (Exception ex) when (ex is not CameraException
            and not ImageProcessingException
            and not TimeoutException
            and not OperationCanceledException)
        {
            throw new CameraException($"采集图像失败: {ex.Message}", cameraId);
        }
    }

    public async Task<ImageDto> ConvertEnvelopeToImageAsync(FrameEnvelope envelope, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(envelope);

        if (envelope.PayloadKind != FramePayloadKind.EncodedImage)
        {
            throw new ImageProcessingException("Only encoded image envelopes can be converted to ImageDto at this service layer.");
        }

        return await CreateCameraImageDtoAsync(
            envelope.CameraId,
            GetExactPayloadBytes(envelope.Payload),
            envelope.Width,
            envelope.Height,
            cancellationToken);
    }

    public async Task StartContinuousAcquisitionAsync(string cameraId, int frameRate, Func<ImageDto, Task> onFrameAcquired, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(cameraId);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(frameRate, 0);
        ArgumentNullException.ThrowIfNull(onFrameAcquired);

        var binding = _cameraManager.RequireEnabledBinding(cameraId);
        var acquisitionKey = binding.Id;

        var state = new ContinuousAcquisitionState(
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken));
        if (!_continuousAcquisitions.TryAdd(acquisitionKey, state))
        {
            state.Dispose();
            throw new CameraException($"相机 {cameraId} 已经在连续采集模式中", cameraId);
        }

        CameraStreamLease? streamLease = null;
        ICameraLease? cameraLease = null;
        try
        {
            if (CameraTriggerModeExtensions.Normalize(binding.TriggerMode).IsFrameDriven())
            {
                var acquiredStreamLease = await _streamCoordinator.AcquireStreamLeaseAsync(binding.Id, state.Token);
                streamLease = acquiredStreamLease;
                var ownedStreamLease = acquiredStreamLease;
                _ = Task.Run(async () =>
                {
                    long? lastSequence = null;
                    try
                    {
                        while (!state.Token.IsCancellationRequested)
                        {
                            var frame = await _streamCoordinator.WaitForNextFrameAsync(
                                ownedStreamLease,
                                lastSequence,
                                state.Token);
                            lastSequence = frame.Sequence;
                            var imageDto = await CreateCameraImageDtoAsync(
                                binding.Id,
                                frame.ImageData,
                                frame.Width,
                                frame.Height,
                                state.Token);
                            await onFrameAcquired(imageDto);
                        }
                    }
                    catch (OperationCanceledException)
                    {
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(
                            ex,
                            "Frame-driven continuous acquisition stopped after a worker fault. CameraBindingId={CameraBindingId}",
                            binding.Id);
                    }
                    finally
                    {
                        try
                        {
                            await _streamCoordinator.ReleaseStreamLeaseAsync(ownedStreamLease);
                        }
                        catch (Exception ex)
                        {
                            _logger.LogWarning(
                                ex,
                                "Failed to release frame stream lease. CameraBindingId={CameraBindingId}",
                                binding.Id);
                        }
                        finally
                        {
                            CompleteContinuousAcquisition(acquisitionKey, state);
                        }
                    }
                }, CancellationToken.None);
                streamLease = null;

                return;
            }

            var acquiredCameraLease = await _cameraManager.AcquireByBindingLeaseAsync(binding.Id, state.Token);
            cameraLease = acquiredCameraLease;
            var camera = acquiredCameraLease.Camera;
            await ApplyBindingSettingsAsync(camera, binding);
            var frameInterval = TimeSpan.FromMilliseconds(1000.0 / frameRate);

            var ownedCameraLease = acquiredCameraLease;
            _ = Task.Run(async () =>
            {
                try
                {
                    while (!state.Token.IsCancellationRequested)
                    {
                        try
                        {
                            var startTime = DateTime.UtcNow;
                            await WaitForConfiguredSoftwareTriggerAsync(binding, state.Token);
                            var frameData = await camera.AcquireSingleFrameAsync();
                            var imageDto = await CreateCameraImageDtoAsync(
                                binding.Id,
                                frameData,
                                null,
                                null,
                                state.Token);
                            await onFrameAcquired(imageDto);

                            var elapsed = DateTime.UtcNow - startTime;
                            var delay = frameInterval - elapsed;
                            if (delay > TimeSpan.Zero)
                            {
                                await Task.Delay(delay, state.Token);
                            }
                        }
                        catch (OperationCanceledException)
                        {
                            break;
                        }
                        catch (Exception ex)
                        {
                            _logger.LogWarning(ex, "Continuous acquisition error: {Message}. Retrying after {Interval}ms.", ex.Message, frameInterval.TotalMilliseconds);
                            try
                            {
                                await Task.Delay(frameInterval, state.Token);
                            }
                            catch (OperationCanceledException)
                            {
                                break;
                            }
                        }
                    }
                }
                finally
                {
                    try
                    {
                        await ownedCameraLease.DisposeAsync();
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(
                            ex,
                            "Failed to release continuous acquisition camera lease. CameraBindingId={CameraBindingId}",
                            binding.Id);
                    }
                    finally
                    {
                        CompleteContinuousAcquisition(acquisitionKey, state);
                    }
                }
            }, CancellationToken.None);
            cameraLease = null;
        }
        catch
        {
            try
            {
                if (streamLease != null)
                {
                    await _streamCoordinator.ReleaseStreamLeaseAsync(streamLease);
                }
            }
            finally
            {
                try
                {
                    if (cameraLease != null)
                    {
                        await cameraLease.DisposeAsync();
                    }
                }
                finally
                {
                    CompleteContinuousAcquisition(acquisitionKey, state);
                }
            }
            throw;
        }
    }

    public async Task StopContinuousAcquisitionAsync(string cameraId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(cameraId);

        var binding = _cameraManager.FindBinding(cameraId);
        var acquisitionKey = binding?.Id ?? cameraId;

        if (_continuousAcquisitions.TryGetValue(acquisitionKey, out var state))
        {
            state.Cancel();
            await state.Completion;
        }
    }

    private void CompleteContinuousAcquisition(string acquisitionKey, ContinuousAcquisitionState state)
    {
        var acquisitions = (ICollection<KeyValuePair<string, ContinuousAcquisitionState>>)_continuousAcquisitions;
        try
        {
            if (acquisitions.Remove(new KeyValuePair<string, ContinuousAcquisitionState>(acquisitionKey, state)))
            {
                state.Dispose();
            }
        }
        finally
        {
            state.Complete();
        }
    }

    public Task<IEnumerable<string>> GetSupportedFormatsAsync()
    {
        var formats = new[] { "jpg", "jpeg", "png", "bmp", "tiff", "webp" };
        return Task.FromResult<IEnumerable<string>>(formats);
    }

    public Task<ImageValidationResult> ValidateImageFileAsync(string filePath)
    {
        var result = new ImageValidationResult();

        try
        {
            if (!File.Exists(filePath))
            {
                result.IsValid = false;
                result.Errors.Add(ErrorMessages.FileNotExist);
                return Task.FromResult(result);
            }

            var fileInfo = new FileInfo(filePath);
            result.FileSize = fileInfo.Length;

            if (fileInfo.Length > 100 * 1024 * 1024)
            {
                result.Warnings.Add("文件过大，可能影响处理性能");
            }

            using var mat = Cv2.ImRead(filePath, ImreadModes.Unchanged);
            if (mat.Empty())
            {
                result.IsValid = false;
                result.Errors.Add("无法读取图像文件，格式可能不支持");
                return Task.FromResult(result);
            }

            result.IsValid = true;
            result.Format = Path.GetExtension(filePath).TrimStart('.').ToLower();
            result.Width = mat.Width;
            result.Height = mat.Height;
            result.Channels = mat.Channels();

            if (mat.Width < 10 || mat.Height < 10)
            {
                result.Warnings.Add("图像尺寸过小");
            }

            if (mat.Width > 10000 || mat.Height > 10000)
            {
                result.Warnings.Add("图像尺寸过大，可能影响处理性能");
            }
        }
        catch (Exception ex)
        {
            result.IsValid = false;
            result.Errors.Add($"验证失败: {ex.Message}");
        }

        return Task.FromResult(result);
    }

    public Task<ImageDto> PreprocessAsync(Guid imageId, ImagePreprocessOptions options)
    {
        // 从缓存获取图像
        Mat? sourceMat = null;
        lock (_imageCache)
        {
            if (!_imageCache.TryGetValue(imageId, out sourceMat))
            {
                throw new ImageProcessingException($"Image not found: {imageId}");
            }
        }

        try
        {
            using var processedMat = sourceMat.Clone();
            Mat? resultMat = null;

            try
            {
                // 转换为灰度图
                if (options.ConvertToGrayscale && processedMat.Channels() > 1)
                {
                    using var grayMat = new Mat();
                    Cv2.CvtColor(processedMat, grayMat, ColorConversionCodes.BGR2GRAY);
                    resultMat = grayMat.Clone();
                }
                else
                {
                    resultMat = processedMat.Clone();
                }

                // 调整大小
                if (options.TargetWidth.HasValue || options.TargetHeight.HasValue)
                {
                    var targetWidth = options.TargetWidth ?? resultMat.Width;
                    var targetHeight = options.TargetHeight ?? resultMat.Height;

                    if (options.KeepAspectRatio)
                    {
                        // 保持宽高比
                        var scale = Math.Min(
                            (double)targetWidth / resultMat.Width,
                            (double)targetHeight / resultMat.Height);
                        targetWidth = (int)(resultMat.Width * scale);
                        targetHeight = (int)(resultMat.Height * scale);
                    }

                    using var resizedMat = new Mat();
                    Cv2.Resize(resultMat, resizedMat, new Size(targetWidth, targetHeight), 0, 0, InterpolationFlags.Linear);
                    var nextMat = resizedMat.Clone();
                    resultMat.Dispose();
                    resultMat = nextMat;
                }

                // 应用滤波
                if (options.ApplyFilter)
                {
                    using var filteredMat = new Mat();
                    var kernelSize = options.FilterKernelSize;
                    if (kernelSize % 2 == 0)
                        kernelSize++; // 确保奇数

                    switch (options.FilterType?.ToLower())
                    {
                        case "gaussian":
                            Cv2.GaussianBlur(resultMat, filteredMat, new Size(kernelSize, kernelSize), 0);
                            break;
                        case "median":
                            Cv2.MedianBlur(resultMat, filteredMat, kernelSize);
                            break;
                        case "bilateral":
                            Cv2.BilateralFilter(resultMat, filteredMat, kernelSize, kernelSize * 2, kernelSize / 2);
                            break;
                        default:
                            Cv2.GaussianBlur(resultMat, filteredMat, new Size(kernelSize, kernelSize), 0);
                            break;
                    }
                    var nextMat = filteredMat.Clone();
                    resultMat.Dispose();
                    resultMat = nextMat;
                }

                // 旋转
                if (options.RotationAngle.HasValue && Math.Abs(options.RotationAngle.Value) > 0.001)
                {
                    using var rotatedMat = new Mat();
                    var center = new Point2f(resultMat.Width / 2f, resultMat.Height / 2f);
                    var rotationMatrix = Cv2.GetRotationMatrix2D(center, options.RotationAngle.Value, 1.0);
                    Cv2.WarpAffine(resultMat, rotatedMat, rotationMatrix, resultMat.Size());
                    var nextMat = rotatedMat.Clone();
                    resultMat.Dispose();
                    resultMat = nextMat;
                }

                // 翻转
                if (options.FlipHorizontal || options.FlipVertical)
                {
                    using var flippedMat = new Mat();
                    var flipCode = options.FlipHorizontal && options.FlipVertical ? -1 :
                                   options.FlipHorizontal ? 1 : 0;
                    Cv2.Flip(resultMat, flippedMat, (FlipMode)flipCode);
                    var nextMat = flippedMat.Clone();
                    resultMat.Dispose();
                    resultMat = nextMat;
                }

                // 归一化
                if (options.Normalize)
                {
                    using var normalizedMat = new Mat();
                    Cv2.Normalize(resultMat, normalizedMat, 0, 1, NormTypes.MinMax);
                    var nextMat = normalizedMat.Clone();
                    resultMat.Dispose();
                    resultMat = nextMat;
                }

                var newImageId = Guid.NewGuid();
                var format = processedMat.Channels() == 1 ? ".png" : ".png";
                var encodedData = resultMat.ToBytes(format);
                var width = resultMat.Width;
                var height = resultMat.Height;
                AddToCache(newImageId, resultMat, takeOwnership: true);
                resultMat = null;

                var result = new ImageDto
                {
                    Id = newImageId,
                    Name = $"Preprocessed_{imageId}",
                    Format = "png",
                    Width = width,
                    Height = height,
                    DataBase64 = Convert.ToBase64String(encodedData),
                    CreatedAt = DateTime.UtcNow
                };

                return Task.FromResult(result);
            }
            catch
            {
                resultMat?.Dispose();
                throw;
            }
        }
        catch (Exception ex) when (ex is not ImageProcessingException)
        {
            throw new ImageProcessingException($"Image preprocessing failed: {ex.Message}", ex);
        }
    }

    public Task<string> SaveToFileAsync(Guid imageId, string filePath, string format = "png", int quality = 95)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        // 从缓存获取图像
        Mat? sourceMat = null;
        lock (_imageCache)
        {
            if (!_imageCache.TryGetValue(imageId, out sourceMat))
            {
                throw new ImageProcessingException($"Image not found: {imageId}");
            }
        }

        try
        {
            // 确保目录存在
            var directory = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
            {
                Directory.CreateDirectory(directory);
            }

            // 根据格式设置保存参数
            var saveFormat = format.ToLower() switch
            {
                "jpg" or "jpeg" => ".jpg",
                "png" => ".png",
                "bmp" => ".bmp",
                "tiff" or "tif" => ".tiff",
                "webp" => ".webp",
                _ => ".png"
            };

            // 如果是 JPEG 格式，设置质量参数
            if (saveFormat == ".jpg" || saveFormat == ".jpeg")
            {
                var jpegParams = new int[]
                {
                    (int)ImwriteFlags.JpegQuality,
                    Math.Clamp(quality, 1, 100)
                };
                Cv2.ImWrite(filePath, sourceMat, jpegParams);
            }
            else if (saveFormat == ".png")
            {
                // PNG使用压缩级别
                var pngParams = new int[]
                {
                    (int)ImwriteFlags.PngCompression,
                    Math.Clamp((100 - quality) / 10, 0, 9)
                };
                Cv2.ImWrite(filePath, sourceMat, pngParams);
            }
            else
            {
                Cv2.ImWrite(filePath, sourceMat);
            }

            return Task.FromResult(filePath);
        }
        catch (Exception ex) when (ex is not ImageProcessingException)
        {
            throw new ImageProcessingException($"保存图像失败: {ex.Message}", ex);
        }
    }

    public Task<ImageInfoDto?> GetImageInfoAsync(Guid imageId)
    {
        Mat? sourceMat = null;
        lock (_imageCache)
        {
            if (!_imageCache.TryGetValue(imageId, out sourceMat))
            {
                return Task.FromResult<ImageInfoDto?>(null);
            }
        }

        var info = new ImageInfoDto
        {
            Id = imageId,
            Format = "raw",
            Width = sourceMat.Width,
            Height = sourceMat.Height,
            Channels = sourceMat.Channels(),
            FileSize = sourceMat.Total() * sourceMat.ElemSize(),
            CreatedAt = DateTime.UtcNow,
            IsInMemory = true
        };

        return Task.FromResult<ImageInfoDto?>(info);
    }

    public Task ReleaseImageAsync(Guid imageId)
    {
        RemoveFromCache(imageId);
        return Task.CompletedTask;
    }

    private void AddToCache(Guid imageId, Mat sourceMat, bool takeOwnership = false)
    {
        var matToCache = takeOwnership ? sourceMat : sourceMat.Clone();

        lock (_imageCache)
        {
            if (_imageCache.TryGetValue(imageId, out var existing))
            {
                existing.Dispose();
                _imageCache[imageId] = matToCache;
                RemoveCacheOrderNode(imageId);
            }
            else
            {
                _imageCache.Add(imageId, matToCache);
            }

            var orderNode = _cacheOrder.AddLast(imageId);
            _cacheOrderNodes[imageId] = orderNode;

            while (_imageCache.Count > MaxCacheSize && _cacheOrder.First != null)
            {
                RemoveFromCache(_cacheOrder.First.Value);
            }
        }
    }

    private void RemoveFromCache(Guid imageId)
    {
        lock (_imageCache)
        {
            if (_imageCache.TryGetValue(imageId, out var mat))
            {
                mat.Dispose();
                _imageCache.Remove(imageId);
            }

            RemoveCacheOrderNode(imageId);
        }
    }

    private void RemoveCacheOrderNode(Guid imageId)
    {
        if (_cacheOrderNodes.TryGetValue(imageId, out var node))
        {
            _cacheOrder.Remove(node);
            _cacheOrderNodes.Remove(imageId);
        }
    }

    private string? GetFormatFromFileName(string? fileName)
    {
        if (string.IsNullOrEmpty(fileName))
            return null;
        var ext = Path.GetExtension(fileName).ToLower();
        return ext.TrimStart('.');
    }

    private static async Task ApplyBindingSettingsAsync(ICamera camera, CameraBindingConfig? binding)
    {
        if (binding == null)
        {
            return;
        }

        await camera.SetExposureTimeAsync(binding.ExposureTimeUs);
        await camera.SetGainAsync(binding.GainDb);
        if (camera is IIndustrialCamera industrialCamera)
        {
            await industrialCamera.SetPixelFormatAsync(CameraPixelFormatExtensions.Normalize(binding.PixelFormat));
            await industrialCamera.SetTriggerModeAsync(
                CameraTriggerModeExtensions.Normalize(binding.TriggerMode),
                binding.HardwareTriggerSource);
        }
    }

    private async Task WaitForConfiguredSoftwareTriggerAsync(
        CameraBindingConfig? binding,
        CancellationToken cancellationToken)
    {
        if (binding == null)
        {
            return;
        }

        if (binding.UsesEnterPhotoelectricTrigger())
        {
            await _triggerInputService.WaitForEnterPhotoelectricAsync(
                binding.ToEnterPhotoelectricTriggerOptions(),
                cancellationToken);
        }
        else if (binding.UsesSerialPhotoelectricTrigger())
        {
            await _serialPhotoelectricTriggerInputService.WaitForSerialPhotoelectricAsync(
                binding.ToSerialPhotoelectricTriggerOptions(),
                cancellationToken);
        }
    }

    private async Task<ImageDto> CreateCameraImageDtoAsync(
        string cameraId,
        byte[] frameData,
        int? width,
        int? height,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        Mat? mat = null;
        try
        {
            mat = Cv2.ImDecode(frameData, ImreadModes.Unchanged);
            if (mat.Empty())
            {
                throw new ImageProcessingException("Unable to decode camera image data.");
            }

            width ??= mat.Width;
            height ??= mat.Height;

            var imageId = Guid.NewGuid();
            AddToCache(imageId, mat, takeOwnership: true);
            mat = null;

            return await Task.FromResult(new ImageDto
            {
                Id = imageId,
                Name = $"Camera_{cameraId}_{DateTime.UtcNow:yyyyMMdd_HHmmss_fff}",
                Format = "png",
                Width = width ?? 0,
                Height = height ?? 0,
                DataBase64 = Convert.ToBase64String(frameData),
                CreatedAt = DateTime.UtcNow
            });
        }
        finally
        {
            mat?.Dispose();
        }
    }

    private static byte[] GetExactPayloadBytes(ReadOnlyMemory<byte> payload)
    {
        if (MemoryMarshal.TryGetArray(payload, out var segment) &&
            segment.Offset == 0 &&
            segment.Array != null &&
            segment.Count == segment.Array.Length)
        {
            return segment.Array;
        }

        return payload.ToArray();
    }

    /// <summary>
    /// 释放资源
    /// </summary>
    public void Dispose()
    {
        if (_disposed)
            return;

        // Workers retain their camera/stream leases until their complete lifetime ends. Disposal
        // requests cancellation but lets each worker's finally block release its owned lease once.
        foreach (var state in _continuousAcquisitions.Values)
        {
            state.Cancel();
        }

        // 释放所有缓存的图像
        lock (_imageCache)
        {
            foreach (var mat in _imageCache.Values)
            {
                mat.Dispose();
            }
            _imageCache.Clear();
            _cacheOrder.Clear();
            _cacheOrderNodes.Clear();
        }

        _disposed = true;
    }
}

