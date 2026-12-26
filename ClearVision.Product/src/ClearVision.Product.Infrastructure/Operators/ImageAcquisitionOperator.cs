// ImageAcquisitionOperator.cs
// 图像采集算子 - 支持相机和文件采集

using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Cameras;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.Streaming;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Cameras;
using Microsoft.Extensions.Logging;
using OpenCvSharp;
namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// 图像采集算子 - 支持相机和文件采集
/// </summary>
[OperatorMeta(
    DisplayName = "图像采集",
    Description = "从文件或相机采集图像",
    CategoryId = OperatorCategoryId.Acquisition,
    IconName = "camera",
    Keywords = new[] { "采集", "相机", "拍照", "取图", "摄像头", "图像输入", "Acquire", "Camera", "Capture" },
    Version = "1.1.0"
)]
[AlgorithmInfo(
    Name = "多源图像采集与帧流解码",
    CoreApi = "File.ReadAllBytesAsync / ICameraFrameStreamCoordinator.AcquireFrameAsync / ICamera.AcquireSingleFrameAsync / Cv2.ImDecode",
    ImplementationStrategy = "优先消费运行时注入的 FrameEnvelope 或 Image 输入；否则按 SourceType 从本地文件异步读取并调用 Cv2.ImDecode(Unchanged) 解码，或通过相机绑定租约/共享帧流协调器完成曝光增益下发、可选光电触发等待与单帧采集解码。",
    TimeComplexity = "O(W×H)",
    TypicalLatency = "耗时主要取决于磁盘 I/O、相机曝光/触发等待及图像编解码开销（常规百万像素级文件解码约数毫秒）",
    SpaceComplexity = "O(W×H×C)",
    SuitableUseCases = new[] { "产线工业相机（软件触发、连续帧流、光电/串口光电触发）在线实时取图", "离线算法调优或回归测试时从本地图像文件或运行时注入帧加载原始位深图像" },
    UnsuitableUseCases = new[] { "未经相机绑定管理配置的多相机硬件级严格微秒同步采图", "直接拉取 RTSP/HTTP 网络视频流（需先接入相机流服务）" },
    KnownLimitations = new[] { "运行时权威采集源与文件路径以算子参数为准，FilePath 输入端口不覆盖静态资源快照", "相机源模式下实际曝光、增益与触发模式优先读取已启用 CameraBindingConfig 中的配置值" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[OperatorImageContractProvider(typeof(ImageAcquisitionImageContractProvider))]
[OperatorGenerationDependency(typeof(ImageAcquisitionCore))]
[OperatorGenerationDependency(typeof(ImageAcquisitionImageContractProvider))]
[OperatorGenerationDependency(typeof(ImageContractVariantFactory))]
[OperatorGenerationDependency(typeof(ImageInputRuntimeContractEvaluator))]
[OperatorGenerationDependency("ClearVision.Product/src/ClearVision.Product.Core/Cameras/ICamera.cs")]
[OperatorGenerationDependency("ClearVision.Product/src/ClearVision.Product.Core/Cameras/IIndustrialCamera.cs")]
[OperatorGenerationDependency("ClearVision.Product/src/ClearVision.Product.Core/Cameras/ICameraFrameStreamCoordinator.cs")]
[OperatorGenerationDependency("ClearVision.Product/src/ClearVision.Product.Core/Cameras/ITriggerInputService.cs")]
[OperatorGenerationDependency("ClearVision.Product/src/ClearVision.Product.Core/Cameras/CameraTriggerMode.cs")]
[OperatorParameterRule("SourceType", RequiredPolicy = OperatorParameterRequiredPolicy.Required, ReasonCode = "IMAGE_SOURCE_TYPE_REQUIRED")]
[OperatorParameterRule("FilePath", RequiredPolicy = OperatorParameterRequiredPolicy.Optional,
    RequiredWhenAll = new[] { "SourceType==File" }, DisabledWhenAll = new[] { "SourceType==Camera" },
    HiddenWhenAll = new[] { "SourceType==Camera" }, IgnoredWhenAll = new[] { "SourceType==Camera" },
    ResourceKind = OperatorResourceKind.ImageFile, SatisfiedByInputPorts = new[] { "Image" },
    ReasonCode = "IMAGE_FILE_REQUIRED_FOR_FILE_SOURCE")]
[OperatorParameterRule("CameraId", RequiredPolicy = OperatorParameterRequiredPolicy.Optional,
    RequiredWhenAll = new[] { "SourceType==Camera" }, DisabledWhenAll = new[] { "SourceType==File" },
    HiddenWhenAll = new[] { "SourceType==File" }, IgnoredWhenAll = new[] { "SourceType==File" },
    AtLeastOneGroup = "image-camera-source", ResourceKind = OperatorResourceKind.CameraBinding,
    SatisfiedByInputPorts = new[] { "Image" }, ReasonCode = "IMAGE_CAMERA_REQUIRED_FOR_CAMERA_SOURCE")]
[OperatorParameterRule("CameraBindingId", RequiredPolicy = OperatorParameterRequiredPolicy.Optional, AliasFor = "CameraId", Deprecated = true, ReasonCode = "IMAGE_CAMERA_BINDING_ALIAS")]
[OperatorParameterRule("ExposureTime", DisabledWhenAll = new[] { "SourceType==File" }, HiddenWhenAll = new[] { "SourceType==File" }, IgnoredWhenAll = new[] { "SourceType==File" }, ReasonCode = "IMAGE_CAMERA_SETTING_DISABLED_FOR_FILE_SOURCE")]
[OperatorParameterRule("Gain", DisabledWhenAll = new[] { "SourceType==File" }, HiddenWhenAll = new[] { "SourceType==File" }, IgnoredWhenAll = new[] { "SourceType==File" }, ReasonCode = "IMAGE_CAMERA_SETTING_DISABLED_FOR_FILE_SOURCE")]
[OperatorParameterRule("TriggerMode", DisabledWhenAll = new[] { "SourceType==File" }, HiddenWhenAll = new[] { "SourceType==File" }, IgnoredWhenAll = new[] { "SourceType==File" }, ReasonCode = "IMAGE_CAMERA_SETTING_DISABLED_FOR_FILE_SOURCE")]
[OperatorParameterRule("sourceType", RequiredPolicy = OperatorParameterRequiredPolicy.Optional, AliasFor = "SourceType", Deprecated = true, ReasonCode = "IMAGE_SOURCE_TYPE_LEGACY_ALIAS")]
[OperatorParameterRule("cameraId", RequiredPolicy = OperatorParameterRequiredPolicy.Optional, AliasFor = "CameraId", Deprecated = true, ReasonCode = "IMAGE_CAMERA_ID_LEGACY_ALIAS")]
[InputPort("Image", "运行时输入图像", PortDataType.Image, IsRequired = false, Description = "可选的运行时注入图像（支持 ImageWrapper、编码字节流或 Mat），在相机源或未显式配置本地文件路径时可直接作为采集结果输出。")]
[InputPort("FilePath", "文件路径输入", PortDataType.String, IsRequired = false, Description = "历史兼容保留的文件路径输入端口；当前运行时资源权威以静态参数 FilePath 为准，不动态覆盖已校验的资源路径。")]
[OutputPort("Image", "图像", PortDataType.Image, Description = "采集并解码后的输出图像，文件与相机编码帧均按 ImreadModes.Unchanged 保留原始通道与位深，原始帧信封支持 Mono8/BGR8/RGB8。")]
[OperatorParam("SourceType", "采集源", "enum", Description = "指定图像获取来源，支持 File（本地图像文件）或 Camera（已绑定的工业相机实例）。", DefaultValue = "File", Options = new[] { "File|文件", "Camera|相机" })]
[OperatorParam("FilePath", "文件路径", "file", Description = "采集源为文件时的本地图像完整路径，支持 PNG、BMP、TIFF、JPEG 等 OpenCV 可解码格式。", DefaultValue = "")]
[OperatorParam("CameraId", "相机", "cameraBinding", Description = "采集源为相机时引用的已启用相机绑定 ID，用于获取硬件相机租约或订阅共享帧流。", DefaultValue = "")]
[OperatorParam("ExposureTime", "曝光时间(us)", "double", Description = "相机传感器曝光时间（单位 μs，最小值 1.0）；相机模式下运行时以全局相机绑定配置为准，节点处该值不覆盖全局配置。", DefaultValue = 5000.0, Min = 1.0)]
[OperatorParam("Gain", "增益(dB)", "double", Description = "相机图像信号增益（单位 dB，最小值 0.0）；相机模式下运行时以全局相机绑定配置为准，节点处该值不覆盖全局配置。", DefaultValue = 1.0, Min = 0.0)]
[OperatorParam("TriggerMode", "触发模式", "enum", Description = "相机采集触发方式配置（软件单帧、外部触发或连续采集）；相机模式下运行时以全局相机绑定配置为准，节点处该值不覆盖全局配置。", DefaultValue = "Software", Options = new[] { "Software|软件触发", "External|外部触发", "Continuous|连续采集" })]
public class ImageAcquisitionOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.ImageAcquisition;
    private readonly ICameraManager _cameraManager;
    private readonly ICameraFrameStreamCoordinator _streamCoordinator;
    private readonly ITriggerInputService _triggerInputService;
    private readonly ISerialPhotoelectricTriggerInputService _serialPhotoelectricTriggerInputService;

    public ImageAcquisitionOperator(ILogger<ImageAcquisitionOperator> logger, ICameraManager cameraManager)
        : this(logger, cameraManager, NoOpCameraFrameStreamCoordinator.Instance, NoOpTriggerInputService.Instance, NoOpSerialPhotoelectricTriggerInputService.Instance)
    {
    }

    public ImageAcquisitionOperator(
        ILogger<ImageAcquisitionOperator> logger,
        ICameraManager cameraManager,
        ICameraFrameStreamCoordinator streamCoordinator)
        : this(logger, cameraManager, streamCoordinator, NoOpTriggerInputService.Instance, NoOpSerialPhotoelectricTriggerInputService.Instance)
    {
    }

    public ImageAcquisitionOperator(
        ILogger<ImageAcquisitionOperator> logger,
        ICameraManager cameraManager,
        ICameraFrameStreamCoordinator streamCoordinator,
        ITriggerInputService triggerInputService,
        ISerialPhotoelectricTriggerInputService serialPhotoelectricTriggerInputService) : base(logger)
    {
        _cameraManager = cameraManager;
        _streamCoordinator = streamCoordinator;
        _triggerInputService = triggerInputService;
        _serialPhotoelectricTriggerInputService = serialPhotoelectricTriggerInputService;
    }

    private static readonly ImageInputContract DefaultImageContract =
        new ImageAcquisitionImageContractProvider().GetContracts(
            OperatorType.ImageAcquisition,
            [ImageAcquisitionCore.ImagePortName],
            OperatorLifecycle.Stable)[0];

    protected override async Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        if (!ImageAcquisitionCore.TryNormalizeInputPorts(inputs, out var portError))
        {
            return OperatorExecutionOutput.Failure(portError);
        }

        if (TryGetProvidedFrameEnvelope(inputs, out var envelope) && envelope != null)
        {
            return CreateOutputFromEnvelope(envelope);
        }

        // Resource selection is immutable snapshot authority. Runtime inputs may provide bounded
        // image bytes/envelopes, but must never replace SourceType or FilePath after the capability
        // and resource manifests have been validated.
        if (!ImageAcquisitionCore.TryParseParameters(@operator, out var parameters, out var paramError))
        {
            return OperatorExecutionOutput.Failure(paramError);
        }

        if (!ImageInputRuntimeContractEvaluator.TryValidate(GetType(), OperatorType, @operator, inputs, out var contractError))
        {
            return OperatorExecutionOutput.Failure(contractError);
        }

        var isFileSource = parameters.SourceType.Equals(ImageAcquisitionCore.SourceTypeFile, StringComparison.OrdinalIgnoreCase);
        var isCameraSource = parameters.SourceType.Equals(ImageAcquisitionCore.SourceTypeCamera, StringComparison.OrdinalIgnoreCase);
        if (!isFileSource && !isCameraSource)
        {
            return OperatorExecutionOutput.Failure("SourceType must be File or Camera.");
        }

        var hasExplicitFilePath = !string.IsNullOrWhiteSpace(parameters.FilePath);
        if (TryCreateOutputFromProvidedImage(inputs, out var providedImageOutput) &&
            (isCameraSource || !hasExplicitFilePath))
        {
            return providedImageOutput;
        }

        if (isFileSource)
        {
            if (!hasExplicitFilePath)
            {
                return OperatorExecutionOutput.Failure("FilePath is required when SourceType is File and no runtime Image input was provided.");
            }

            if (!File.Exists(parameters.FilePath))
            {
                return OperatorExecutionOutput.Failure($"图像文件不存在: {parameters.FilePath}");
            }

            return await LoadFileImageAsync(parameters.FilePath, cancellationToken);
        }

        if (isCameraSource)
        {
            if (OperatorParameterValueSemantics.IsMissing(parameters.CameraId))
            {
                throw new InvalidOperationException("未选择相机");
            }

            try
            {
                var bindingConfig = _cameraManager.RequireEnabledBinding(parameters.CameraId);
                var normalizedTriggerMode = CameraTriggerModeExtensions.Normalize(bindingConfig.TriggerMode);

                if (normalizedTriggerMode.IsFrameDriven())
                {
                    var sharedFrame = await _streamCoordinator.AcquireFrameAsync(bindingConfig.Id, cancellationToken);
                    var sharedMat = Cv2.ImDecode(sharedFrame.ImageData, ImreadModes.Unchanged);
                    if (sharedMat.Empty())
                    {
                        sharedMat.Dispose();
                        return OperatorExecutionOutput.Failure("Camera returned invalid image data.");
                    }

                    if (!TryValidateAcquiredMat(sharedMat, out var sharedValidationError))
                    {
                        sharedMat.Dispose();
                        return OperatorExecutionOutput.Failure(sharedValidationError);
                    }

                    return OperatorExecutionOutput.Success(CreateImageOutput(sharedMat, new Dictionary<string, object>
                    {
                        { "Channels", sharedMat.Channels() },
                        { "Source", normalizedTriggerMode.ToConfigValue().ToLowerInvariant() },
                        { "CameraId", bindingConfig.Id }
                    }));
                }

                // Pin the authoritative camera instance for the complete acquisition. A binding
                // replacement may retire this instance concurrently, but disposal must wait until
                // this operation releases its lease.
                await using var cameraLease = await _cameraManager.AcquireByBindingLeaseAsync(
                    bindingConfig.Id,
                    cancellationToken);
                var camera = cameraLease.Camera;

                await camera.SetExposureTimeAsync(bindingConfig.ExposureTimeUs);
                await camera.SetGainAsync(bindingConfig.GainDb);

                if (camera is IIndustrialCamera industrialCamera)
                {
                    await industrialCamera.SetPixelFormatAsync(CameraPixelFormatExtensions.Normalize(bindingConfig.PixelFormat));
                    await industrialCamera.SetTriggerModeAsync(CameraTriggerMode.Software);
                }

                if (bindingConfig.UsesEnterPhotoelectricTrigger())
                {
                    await _triggerInputService.WaitForEnterPhotoelectricAsync(
                        bindingConfig.ToEnterPhotoelectricTriggerOptions(),
                        cancellationToken);
                }
                else if (bindingConfig.UsesSerialPhotoelectricTrigger())
                {
                    await _serialPhotoelectricTriggerInputService.WaitForSerialPhotoelectricAsync(
                        bindingConfig.ToSerialPhotoelectricTriggerOptions(),
                        cancellationToken);
                }

                // 采集图像
                var imageData = await camera.AcquireSingleFrameAsync();

                // 解码图像以保留原始通道与位深信息
                var mat = Cv2.ImDecode(imageData, ImreadModes.Unchanged);
                if (mat.Empty())
                {
                    mat.Dispose();
                    return OperatorExecutionOutput.Failure("相机返回的图像数据无效");
                }

                if (!TryValidateAcquiredMat(mat, out var matValidationError))
                {
                    mat.Dispose();
                    return OperatorExecutionOutput.Failure(matValidationError);
                }

                return OperatorExecutionOutput.Success(CreateImageOutput(mat, new Dictionary<string, object>
                {
                    { "Channels", mat.Channels() },
                    { "Source", ResolveCameraSourceTag(bindingConfig) },
                    { "CameraId", bindingConfig.Id }
                }));
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                return OperatorExecutionOutput.Failure($"相机采集失败: {ex.Message}");
            }
        }

        return OperatorExecutionOutput.Failure("SourceType must be File or Camera.");
    }

    public override ValidationResult ValidateParameters(Operator @operator) =>
        ImageAcquisitionCore.ValidateParameters(@operator);

    private static bool TryValidateAcquiredMat(Mat mat, out string error)
    {
        if (mat == null || mat.Empty())
        {
            error = "Image data is empty.";
            return false;
        }

        if (!ImageAcquisitionCore.TryValidateDimensions(mat.Width, mat.Height, out error))
        {
            return false;
        }

        return ImageInputRuntimeContractEvaluator.TryValidateResolvedMode(
            OperatorType.ImageAcquisition,
            DefaultImageContract,
            mat,
            "Default",
            out error);
    }

    private async Task<OperatorExecutionOutput> LoadFileImageAsync(
        string filePath,
        CancellationToken cancellationToken)
    {
        byte[] encodedImage;
        try
        {
            encodedImage = await File.ReadAllBytesAsync(filePath, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return OperatorExecutionOutput.Failure($"无法读取图像文件: {ex.Message}");
        }

        Mat? mat = null;
        try
        {
            mat = Cv2.ImDecode(encodedImage, ImreadModes.Unchanged);
            if (mat == null || mat.Empty())
            {
                return OperatorExecutionOutput.Failure("无法加载图像文件，格式可能不受支持");
            }

            if (!TryValidateAcquiredMat(mat, out var validationError))
            {
                return OperatorExecutionOutput.Failure(validationError);
            }

            var output = OperatorExecutionOutput.Success(CreateImageOutput(mat, new Dictionary<string, object>
            {
                { "Channels", mat.Channels() },
                { "Source", "file" },
                { "FilePath", filePath }
            }));
            mat = null;
            return output;
        }
        catch (Exception ex)
        {
            return OperatorExecutionOutput.Failure($"无法解码图像文件: {ex.Message}");
        }
        finally
        {
            mat?.Dispose();
        }
    }

    private static bool TryCreateOutputFromProvidedImage(
        Dictionary<string, object>? inputs,
        out OperatorExecutionOutput output)
    {
        output = OperatorExecutionOutput.Failure("Image input was not provided.");
        if (inputs == null)
        {
            return false;
        }

        if (!inputs.TryGetValue(ImageAcquisitionCore.ImagePortName, out var value))
        {
            return false;
        }

        try
        {
            ImageWrapper image;
            switch (value)
            {
                case ImageWrapper wrapper:
                    var wrapperMat = wrapper.GetMat();
                    if (!TryValidateAcquiredMat(wrapperMat, out var wrapperError))
                    {
                        output = OperatorExecutionOutput.Failure(wrapperError);
                        return true;
                    }

                    var width = wrapper.Width;
                    var height = wrapper.Height;
                    var channels = wrapper.Channels;
                    image = wrapper.AddRef();
                    output = OperatorExecutionOutput.Success(new Dictionary<string, object>
                    {
                        ["Image"] = image,
                        ["Width"] = width,
                        ["Height"] = height,
                        ["Channels"] = channels,
                        ["Source"] = "provided-image"
                    });
                    return true;

                case byte[] bytes:
                    var decoded = Cv2.ImDecode(bytes, ImreadModes.Unchanged);
                    if (decoded == null || decoded.Empty())
                    {
                        decoded?.Dispose();
                        output = OperatorExecutionOutput.Failure("Provided Image input cannot be decoded.");
                        return true;
                    }

                    if (!TryValidateAcquiredMat(decoded, out var decodedError))
                    {
                        decoded.Dispose();
                        output = OperatorExecutionOutput.Failure(decodedError);
                        return true;
                    }

                    image = new ImageWrapper(decoded);
                    output = OperatorExecutionOutput.Success(new Dictionary<string, object>
                    {
                        ["Image"] = image,
                        ["Width"] = image.Width,
                        ["Height"] = image.Height,
                        ["Channels"] = image.Channels,
                        ["Source"] = "provided-image"
                    });
                    return true;

                case Mat mat:
                    if (mat.Empty())
                    {
                        output = OperatorExecutionOutput.Failure("Provided Image input is empty.");
                        return true;
                    }

                    if (!TryValidateAcquiredMat(mat, out var matError))
                    {
                        output = OperatorExecutionOutput.Failure(matError);
                        return true;
                    }

                    var cloned = mat.Clone();
                    output = OperatorExecutionOutput.Success(new Dictionary<string, object>
                    {
                        ["Image"] = new ImageWrapper(cloned),
                        ["Width"] = cloned.Width,
                        ["Height"] = cloned.Height,
                        ["Channels"] = cloned.Channels(),
                        ["Source"] = "provided-image"
                    });
                    return true;
            }

            output = OperatorExecutionOutput.Failure($"Provided Image input type is not supported: {value?.GetType().Name ?? "null"}.");
            return true;
        }
        catch (Exception ex)
        {
            output = OperatorExecutionOutput.Failure($"Provided Image input cannot be decoded: {ex.Message}");
            return true;
        }
    }

    private static bool TryGetProvidedFrameEnvelope(Dictionary<string, object>? inputs, out FrameEnvelope? envelope)
    {
        envelope = null;
        if (inputs == null)
        {
            return false;
        }

        if (!inputs.TryGetValue("ProvidedFrameEnvelope", out var value) &&
            !inputs.TryGetValue("providedFrameEnvelope", out value))
        {
            return false;
        }

        envelope = value as FrameEnvelope;
        return envelope != null;
    }

    private OperatorExecutionOutput CreateOutputFromEnvelope(FrameEnvelope envelope)
    {
        try
        {
            var mat = DecodeEnvelope(envelope);
            if (mat.Empty())
            {
                mat.Dispose();
                return OperatorExecutionOutput.Failure("Provided frame envelope cannot be decoded.");
            }

            if (!TryValidateAcquiredMat(mat, out var validationError))
            {
                mat.Dispose();
                return OperatorExecutionOutput.Failure(validationError);
            }

            return OperatorExecutionOutput.Success(CreateImageOutput(mat, new Dictionary<string, object>
            {
                { "Channels", mat.Channels() },
                { "Source", "provided-frame-envelope" },
                { "CameraId", envelope.CameraId },
                { "Sequence", envelope.Sequence },
                { "TimestampSource", envelope.TimestampSource.ToString() },
                { "HostReceiveTimestampUtc", envelope.HostReceiveTimestampUtc.UtcDateTime },
                { "CorrelationId", envelope.EffectiveCorrelationId },
                { "TrackId", envelope.Tags != null && envelope.Tags.TryGetValue("TrackId", out var trackId) ? trackId : string.Empty }
            }));
        }
        catch (Exception ex)
        {
            return OperatorExecutionOutput.Failure($"Provided frame envelope decode failed: {ex.Message}");
        }
    }

    private static string ResolveCameraSourceTag(CameraBindingConfig? binding) =>
        binding?.UsesEnterPhotoelectricTrigger() == true
            ? "enter-photoelectric"
            : binding?.UsesSerialPhotoelectricTrigger() == true
                ? "serial-photoelectric"
                : "camera";

    private static unsafe Mat DecodeEnvelope(FrameEnvelope envelope)
    {
        if (envelope.PayloadKind == FramePayloadKind.EncodedImage)
        {
            return Cv2.ImDecode(envelope.Payload.ToArray(), ImreadModes.Unchanged);
        }

        if (!ImageAcquisitionCore.TryValidateDimensions(envelope.Width, envelope.Height, out var dimError))
        {
            throw new InvalidDataException(dimError);
        }

        var isMono8 = envelope.PixelFormat.Equals("Mono8", StringComparison.OrdinalIgnoreCase);
        var isBgr8 = envelope.PixelFormat.Equals("BGR8", StringComparison.OrdinalIgnoreCase);
        var isRgb8 = envelope.PixelFormat.Equals("RGB8", StringComparison.OrdinalIgnoreCase);
        if (!isMono8 && !isBgr8 && !isRgb8)
        {
            throw new NotSupportedException($"Unsupported raw FrameEnvelope pixel format: '{envelope.PixelFormat}'.");
        }

        var matType = isMono8 ? MatType.CV_8UC1 : MatType.CV_8UC3;
        var bytesPerPixel = isMono8 ? 1 : 3;
        var expectedRowBytesLong = (long)envelope.Width * bytesPerPixel;
        var totalBytesLong = expectedRowBytesLong * envelope.Height;
        if (expectedRowBytesLong > int.MaxValue || totalBytesLong > int.MaxValue)
        {
            throw new InvalidDataException($"FrameEnvelope byte size overflows supported range ({envelope.Width}x{envelope.Height}, format={envelope.PixelFormat}).");
        }

        var span = envelope.Payload.Span;
        var expectedRowBytes = (int)expectedRowBytesLong;
        var totalBytes = (int)totalBytesLong;
        if (span.Length < totalBytes)
        {
            throw new InvalidDataException($"FrameEnvelope payload is truncated: expected at least {totalBytes} bytes, got {span.Length}.");
        }

        var decoded = Memory.MatPool.Shared.Rent(envelope.Width, envelope.Height, matType);
        try
        {
            var dstStep = (int)decoded.Step();
            var dstBase = (byte*)decoded.DataPointer;
            if (dstStep == expectedRowBytes)
            {
                span[..totalBytes].CopyTo(new Span<byte>(dstBase, totalBytes));
            }
            else
            {
                for (var r = 0; r < envelope.Height; r++)
                {
                    span.Slice(r * expectedRowBytes, expectedRowBytes).CopyTo(new Span<byte>(dstBase + ((long)r * dstStep), expectedRowBytes));
                }
            }

            if (isRgb8)
            {
                Cv2.CvtColor(decoded, decoded, ColorConversionCodes.RGB2BGR);
            }

            return decoded;
        }
        catch
        {
            Memory.MatPool.Shared.Return(decoded);
            throw;
        }
    }
}
