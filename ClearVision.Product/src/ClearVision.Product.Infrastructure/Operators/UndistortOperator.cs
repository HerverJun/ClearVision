using System.Collections.Concurrent;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Infrastructure.Calibration;
using ClearVision.Product.Infrastructure.Memory;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "畸变校正",
    Description = "使用标定数据校正镜头畸变。",
    CategoryId = OperatorCategoryId.CalibrationAndCoordinates,
    IconName = "undistort",
    Keywords = new[] { "Undistort", "Distortion", "Calibration", "LUT" },
    Version = "1.1.0"
)]
[AlgorithmInfo(
    Name = "针孔相机径向与切向畸变重映射校正",
    CoreApi = "Cv2.InitUndistortRectifyMap -> Cv2.Remap",
    ImplementationStrategy = "校验 CameraIntrinsics 类型的 CalibrationBundleV2（支持 BrownConrady 与 None 模型）及输入图像分辨率精确匹配后，支持通过引用计数租约缓存（RefCountedResourceCache）复用 CV_32FC1 重映射表或无缓存直跑，并以双线性插值与零值常量边界执行镜头畸变校正，原生保留输入位深与通道数。",
    TimeComplexity = "首次构建映射表 O(W*H)，LUT 命中后每帧重映射 O(W*H*C)",
    TypicalLatency = "约 1.5~5 ms（200 万像素图像缓存命中后线性插值重映射）",
    SpaceComplexity = "O(C*W*H)，C 为 LutCacheSize 指定的缓存容量（默认 16）",
    SuitableUseCases = new[] { "高精度尺寸测量、定位引导前对常规工业针孔镜头（Brown-Conrady 畸变模型）采集图像的整图去畸变。", "固定分辨率连续采图产线，利用内置重映射表缓存消除重复计算开销。" },
    UnsuitableUseCases = new[] { "大视场角（>140°）鱼眼镜头图像去畸变（请改用 FisheyeUndistort）。", "输入图像经过裁剪或缩放导致尺寸与标定包 ImageSize 不一致的场景。" },
    KnownLimitations = new[] { "严格要求输入图像宽高与标定包记录的标定分辨率完全一致，否则直接拒绝执行。", "采用原相机内参矩阵作为新投影矩阵，图像边缘去畸变拉伸或收缩留白处以常数黑边填充。" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[OperatorImageContractProvider(typeof(UndistortImageContractProvider))]
[OperatorGenerationDependency(typeof(UndistortCore))]
[OperatorGenerationDependency(typeof(UndistortImageContractProvider))]
[OperatorGenerationDependency(typeof(ImageContractVariantFactory))]
[OperatorGenerationDependency(typeof(IntrinsicsCalibrationRuntimeFactory))]
[OperatorGenerationDependency(typeof(CalibrationBundleV2Json))]
[OperatorGenerationDependency(typeof(CalibrationBundleV2Helpers))]
[OperatorGenerationDependency("ClearVision.Product/src/ClearVision.Product.Infrastructure/Memory/RefCountedResourceCache.cs")]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = true, Description = "待去畸变的原始相机图像，其宽高分辨率必须与标定包 ImageSize 严格一致。")]
[InputPort("CalibrationData", "标定数据", PortDataType.String, IsRequired = false, Description = "CameraIntrinsics 类型的 CalibrationBundleV2 JSON 字符串（支持 BrownConrady 或 None 畸变模型）；未连接时回退读取同名内联参数。")]
[OutputPort("Image", "去畸变图像", PortDataType.Image, Description = "经双线性插值重映射校正镜头径向与切向畸变后的输出图像。")]
[OperatorParam("CalibrationData", "Calibration Data", "string", DefaultValue = "", IsRequired = false, Description = "内联 CameraIntrinsics 类型 CalibrationBundleV2 JSON 字符串；未连接标定数据输入端口时作为回退标定源。")]
[OperatorParam("UseLut", "Use LUT Acceleration", "bool", DefaultValue = true, Description = "是否启用重映射查找表（LUT）内存缓存；开启后相同相机内参与畸变系数可直接复用映射矩阵以降低单帧耗时。")]
[OperatorParam("LutCacheSize", "LUT Cache Size", "int", DefaultValue = 16, Min = 1, Max = 100, Description = "LUT 重映射表缓存的最大条目数（1~100），多相机或多组标定参数切换时可按需调整。")]
[OperatorParameterRule(
    "CalibrationData",
    RequiredPolicy = OperatorParameterRequiredPolicy.Optional,
    SatisfiedByInputPorts = new[] { "CalibrationData" },
    ReasonCode = "UNDISTORT_CALIBRATION_FROM_PORT_OR_PARAM")]
[OperatorParameterRule(
    "LutCacheSize",
    DisabledWhenAll = new[] { "UseLut==false" },
    HiddenWhenAll = new[] { "UseLut==false" },
    IgnoredWhenAll = new[] { "UseLut==false" },
    ReasonCode = "UNDISTORT_CACHE_SIZE_ONLY_WHEN_LUT_ENABLED")]
public class UndistortOperator : OperatorBase, IDisposable
{
    private static readonly DistortionModelV2[] PinholeDistortionModels =
    [
        DistortionModelV2.BrownConrady,
        DistortionModelV2.None
    ];

    private readonly RefCountedResourceCache<string, (Mat Map1, Mat Map2)> _mapCache = new(
        defaultCapacity: UndistortCore.DefaultLutCacheSize,
        disposeResource: static maps =>
        {
            maps.Map1.Dispose();
            maps.Map2.Dispose();
        },
        comparer: StringComparer.Ordinal);

    private readonly ConcurrentDictionary<string, long> _lutAccessOrder = new(StringComparer.Ordinal);
    private long _lutAccessSequence;
    private int _disposed;

    internal int CachedLutCount => _mapCache.Count;
    internal int RetiredCacheEntryCount => _mapCache.RetiredCount;
    internal int TrackedLutAccessKeyCount => _lutAccessOrder.Count;

    public override OperatorType OperatorType => OperatorType.Undistort;

    public UndistortOperator(ILogger<UndistortOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        cancellationToken.ThrowIfCancellationRequested();

        if (!UndistortCore.TryParseParameters(@operator, out var parameters, out var paramError, validateInlineCalibration: false))
            return Task.FromResult(OperatorExecutionOutput.Failure(paramError));

        if (!TryGetInputImage(inputs, "Image", out var imageWrapper) || imageWrapper == null)
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is required."));

        if (!UndistortCore.TryResolveCalibrationData(@operator, inputs, out var calibrationData, out var resolveError))
            return Task.FromResult(OperatorExecutionOutput.Failure(resolveError));

        var src = imageWrapper.GetMat();
        if (src.Empty())
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is invalid."));

        if (!UndistortCore.TryValidatePinholeCalibrationJson(calibrationData, out var bundle, out var bundleError))
            return Task.FromResult(OperatorExecutionOutput.Failure($"Invalid CalibrationBundleV2 for Undistort: {bundleError}"));

        if (!UndistortCore.TryValidateInputImageSize(bundle.ImageSize!.Width, bundle.ImageSize.Height, src.Width, src.Height, out var sizeError))
            return Task.FromResult(OperatorExecutionOutput.Failure(sizeError));

        var runtimeJson = calibrationData!;
        if (bundle.Distortion!.Model == DistortionModelV2.None && bundle.Distortion.Coefficients.Length > 0)
        {
            bundle.Distortion.Coefficients = Array.Empty<double>();
            runtimeJson = CalibrationBundleV2Json.Serialize(bundle);
        }

        var created = IntrinsicsCalibrationRuntimeFactory.TryCreate(
            runtimeJson,
            CalibrationKindV2.CameraIntrinsics,
            PinholeDistortionModels,
            out var runtime,
            out var parseError);

        using (runtime)
        {
            if (!created)
                return Task.FromResult(OperatorExecutionOutput.Failure($"Invalid CalibrationBundleV2 for Undistort: {parseError}"));

            var imageSize = src.Size();
            var cacheKey = UndistortCore.BuildLutCacheKey(
                bundle.Intrinsics!.CameraMatrix,
                bundle.Distortion.Coefficients,
                src.Width,
                src.Height,
                bundle.Distortion.Model);

            cancellationToken.ThrowIfCancellationRequested();
            var dst = new Mat();
            try
            {
                if (parameters.UseLut)
                {
                    using var lease = _mapCache.GetOrAdd(
                        cacheKey,
                        _ => CreateUndistortMaps(runtime.CameraMatrix, runtime.DistCoeffs, imageSize),
                        capacityOverride: parameters.LutCacheSize);
                    _lutAccessOrder[cacheKey] = Interlocked.Increment(ref _lutAccessSequence);
                    TrimExcessCacheEntries(cacheKey, parameters.LutCacheSize);
                    Cv2.Remap(src, dst, lease.Resource.Map1, lease.Resource.Map2, InterpolationFlags.Linear, BorderTypes.Constant, Scalar.All(0));
                }
                else
                {
                    var (map1, map2) = CreateUndistortMaps(runtime.CameraMatrix, runtime.DistCoeffs, imageSize);
                    try
                    {
                        Cv2.Remap(src, dst, map1, map2, InterpolationFlags.Linear, BorderTypes.Constant, Scalar.All(0));
                    }
                    finally
                    {
                        map1.Dispose();
                        map2.Dispose();
                    }
                }
            }
            catch
            {
                dst.Dispose();
                throw;
            }

            var diagnostics = runtime.Bundle.Quality.Diagnostics?.Count > 0
                ? string.Join("; ", runtime.Bundle.Quality.Diagnostics)
                : "No diagnostics";
            var output = IntrinsicsCalibrationRuntimeFactory.BuildRuntimeMonitoringOutput(runtime);
            var gateStatus = runtime.RuntimeQualityAssessment.Status;

            if (!string.Equals(gateStatus, "pass", StringComparison.Ordinal))
            {
                Logger.LogWarning(
                    "Undistort runtime quality gate status={Status}. Mean={MeanError:F4}px, Max={MaxError:F4}px. {Summary}",
                    gateStatus,
                    runtime.RuntimeQualityAssessment.BaselineMeanError,
                    runtime.RuntimeQualityAssessment.BaselineMaxError,
                    runtime.RuntimeQualityAssessment.Summary);
            }

            output["Applied"] = true;
            output["Accepted"] = runtime.Bundle.Quality.Accepted;
            output["CalibrationKind"] = runtime.Bundle.CalibrationKind.ToString();
            output["DistortionModel"] = runtime.Bundle.Distortion?.Model.ToString() ?? DistortionModelV2.None.ToString();
            output["UseLutAcceleration"] = parameters.UseLut;
            output["Message"] = "Undistortion applied using CalibrationBundleV2.";
            output["Diagnostics"] = diagnostics;

            return Task.FromResult(OperatorExecutionOutput.Success(CreateImageOutput(dst, output)));
        }
    }

    public override ValidationResult ValidateParameters(Operator @operator) =>
        UndistortCore.ValidateParameters(@operator);

    private void TrimExcessCacheEntries(string activeKey, int maxEntries)
    {
        var currentCacheCount = _mapCache.Count;
        if (currentCacheCount <= maxEntries && _lutAccessOrder.Count <= currentCacheCount)
            return;

        if (currentCacheCount > maxEntries)
        {
            var keepSet = _mapCache.Keys
                .Where(key => !string.Equals(key, activeKey, StringComparison.Ordinal))
                .OrderByDescending(key => _lutAccessOrder.TryGetValue(key, out var seq) ? seq : 0L)
                .Take(Math.Max(0, maxEntries - 1))
                .ToHashSet(StringComparer.Ordinal);
            keepSet.Add(activeKey);
            _mapCache.RetireWhere(key => !keepSet.Contains(key));
        }

        var liveKeys = _mapCache.Keys.ToHashSet(StringComparer.Ordinal);
        foreach (var trackedKey in _lutAccessOrder.Keys)
        {
            if (!liveKeys.Contains(trackedKey))
                _lutAccessOrder.TryRemove(trackedKey, out _);
        }
    }

    private static (Mat Map1, Mat Map2) CreateUndistortMaps(
        Mat cameraMatrix,
        Mat distCoeffs,
        Size imageSize)
    {
        var map1 = new Mat();
        var map2 = new Mat();
        try
        {
            using var rectification = new Mat();
            Cv2.InitUndistortRectifyMap(
                cameraMatrix,
                distCoeffs,
                rectification,
                cameraMatrix,
                imageSize,
                MatType.CV_32FC1,
                map1,
                map2);
            return (map1, map2);
        }
        catch
        {
            map1.Dispose();
            map2.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        Interlocked.Exchange(ref _disposed, 1);
        _mapCache.Dispose();
        _lutAccessOrder.Clear();
        GC.SuppressFinalize(this);
    }
}
