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
    DisplayName = "鱼眼去畸变",
    Description = "使用标定数据校正鱼眼镜头畸变，并支持 LUT 加速。",
    CategoryId = OperatorCategoryId.CalibrationAndCoordinates,
    IconName = "fisheye-undistort",
    Keywords = new[] { "Fisheye", "Undistort", "Distortion", "LUT", "Kannala-Brandt" },
    Version = "1.2.0"
)]
[AlgorithmInfo(
    Name = "Kannala-Brandt 鱼眼镜头去畸变与 LUT 缓存重映射",
    CoreApi = "Cv2.FishEye.EstimateNewCameraMatrixForUndistortRectify -> Cv2.FishEye.InitUndistortRectifyMap -> Cv2.Remap",
    ImplementationStrategy = "校验 FisheyeIntrinsics 类型（Kannala-Brandt 四阶等距投影畸变模型）的 CalibrationBundleV2 与图像尺寸一致性，按 Balance 与缩放倍率估计新相机内参矩阵，支持通过引用计数缓存（RefCountedResourceCache）复用 LUT 映射表并以双线性插值输出透视校正图像。",
    TimeComplexity = "构建鱼眼映射表 O(W_out*H_out)，LUT 命中后每帧重映射 O(W_out*H_out)",
    TypicalLatency = "约 2~6 ms（1080p 输出开启 LUT 缓存命中）；关闭 LUT 时约 8~20 ms",
    SpaceComplexity = "O(C*W_out*H_out)，C 为 LutCacheSize 指定的缓存容量",
    SuitableUseCases = new[] { "广角及鱼眼工业相机（Kannala-Brandt 模型）的透视平面展开与桶形畸变校正。", "需要在裁剪黑边（Balance=0）与保留完整大视场（Balance=1）之间灵活权衡的检测场景。" },
    UnsuitableUseCases = new[] { "普通针孔镜头（Brown-Conrady 畸变模型）的标定结果（请改用 Undistort）。", "输入图像分辨率与鱼眼标定包 ImageSize 不匹配的子区域 ROI 图像。" },
    KnownLimitations = new[] { "严格要求输入图像分辨率与标定包 ImageSize 一致。", "当视场角接近或超过 180° 且 Balance 较大时，透视投影边缘会出现剧烈拉伸伪影与黑边区域。" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[OperatorImageContractProvider(typeof(FisheyeUndistortImageContractProvider))]
[OperatorGenerationDependency(typeof(FisheyeUndistortCore))]
[OperatorGenerationDependency(typeof(FisheyeUndistortImageContractProvider))]
[OperatorGenerationDependency(typeof(ImageContractVariantFactory))]
[OperatorGenerationDependency(typeof(ImageInputRuntimeContractEvaluator))]
[OperatorGenerationDependency(typeof(IntrinsicsCalibrationRuntimeFactory))]
[OperatorGenerationDependency(typeof(CalibrationBundleV2Json))]
[OperatorGenerationDependency(typeof(CalibrationBundleV2Helpers))]
[OperatorGenerationDependency("ClearVision.Product/src/ClearVision.Product.Infrastructure/Memory/RefCountedResourceCache.cs")]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = true, Description = "待校正的原始鱼眼相机图像，其宽高必须与鱼眼标定包中的 ImageSize 完全一致。")]
[InputPort("CalibrationData", "标定数据", PortDataType.String, IsRequired = false, Description = "FisheyeIntrinsics 类型（Kannala-Brandt 模型）的 CalibrationBundleV2 JSON 字符串；未连接时回退读取同名内联参数。")]
[OutputPort("Image", "结果图像", PortDataType.Image, Description = "鱼眼去畸变后的主输出图像，供下游标准图像算子直接连接。")]
[OutputPort("UndistortedImage", "去畸变图像", PortDataType.Image, Description = "与主输出共享底层图像视图的鱼眼去畸变图像端口，便于显式语义连线。")]
[OperatorParam("CalibrationData", "Calibration Data", "string", DefaultValue = "", IsRequired = false, Description = "内联 FisheyeIntrinsics 类型（Kannala-Brandt 模型）CalibrationBundleV2 JSON 字符串；未连接标定数据输入端口时作为回退标定源。")]
[OperatorParam("UseLut", "Use LUT Acceleration", "bool", DefaultValue = true, Description = "是否启用重映射查找表（LUT）内存缓存；开启后相同标定包与尺寸参数可直接复用映射矩阵以显著降低单帧耗时。")]
[OperatorParam("LutCacheSize", "LUT Cache Size", "int", DefaultValue = 10, Min = 1, Max = 100, Description = "LUT 重映射表缓存的最大条目数（1~100），多相机或多组 Balance 参数切换时可适当调大。")]
[OperatorParam("Balance", "Balance", "double", DefaultValue = 0.0, Min = 0.0, Max = 1.0, Description = "视场保留与黑边裁剪平衡系数（0.0~1.0）：0.0 裁剪全部无效黑边像素，1.0 保留全部原始鱼眼视场像素。")]
[OperatorParam("NewImageSizeFactor", "New Image Size Factor", "double", DefaultValue = 1.0, Min = 0.1, Max = 2.0, Description = "输出去畸变图像相对于输入图像宽高的缩放倍率（0.1~2.0），1.0 表示保持原分辨率输出。")]
[OperatorParameterRule(
    "CalibrationData",
    RequiredPolicy = OperatorParameterRequiredPolicy.Optional,
    SatisfiedByInputPorts = new[] { "CalibrationData" },
    ReasonCode = "FISHEYE_UNDISTORT_CALIBRATION_FROM_PORT_OR_PARAM")]
[OperatorParameterRule(
    "LutCacheSize",
    DisabledWhenAll = new[] { "UseLut==false" },
    HiddenWhenAll = new[] { "UseLut==false" },
    IgnoredWhenAll = new[] { "UseLut==false" },
    ReasonCode = "FISHEYE_UNDISTORT_CACHE_SIZE_ONLY_WHEN_LUT_ENABLED")]
public class FisheyeUndistortOperator : OperatorBase, IDisposable
{
    private static readonly DistortionModelV2[] FisheyeDistortionModels = [DistortionModelV2.KannalaBrandt];

    private readonly RefCountedResourceCache<string, (Mat Map1, Mat Map2)> _mapCache = new(
        defaultCapacity: FisheyeUndistortCore.DefaultLutCacheSize,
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

    public override OperatorType OperatorType => OperatorType.FisheyeUndistort;

    public FisheyeUndistortOperator(ILogger<FisheyeUndistortOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        cancellationToken.ThrowIfCancellationRequested();

        if (!FisheyeUndistortCore.TryParseParameters(@operator, out var parameters, out var paramError))
            return Task.FromResult(OperatorExecutionOutput.Failure(paramError));

        if (!FisheyeUndistortCore.TryNormalizeInputPorts(inputs, out var portError))
            return Task.FromResult(OperatorExecutionOutput.Failure(portError));

        if (!TryGetInputImage(inputs, FisheyeUndistortCore.ImagePortName, out var imageWrapper) || imageWrapper == null)
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is required."));

        if (!ImageInputRuntimeContractEvaluator.TryValidate(GetType(), OperatorType, @operator, inputs, out var contractError))
            return Task.FromResult(OperatorExecutionOutput.Failure(contractError));

        if (!FisheyeUndistortCore.TryResolveCalibrationData(@operator, inputs, out var calibrationData, out var resolveError))
            return Task.FromResult(OperatorExecutionOutput.Failure(resolveError));

        var src = imageWrapper.GetMat();
        if (src.Empty())
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is invalid."));

        if (!FisheyeUndistortCore.TryValidateFisheyeCalibrationJson(calibrationData, out var bundle, out var bundleError))
            return Task.FromResult(OperatorExecutionOutput.Failure($"Invalid fisheye CalibrationBundleV2: {bundleError}"));

        if (!FisheyeUndistortCore.TryValidateInputImageSize(bundle.ImageSize!.Width, bundle.ImageSize.Height, src.Width, src.Height, out var sizeError))
            return Task.FromResult(OperatorExecutionOutput.Failure(sizeError));

        if (!FisheyeUndistortCore.TryComputeOutputSize(src.Width, src.Height, parameters.NewImageSizeFactor, out var outWidth, out var outHeight, out var outSizeError))
            return Task.FromResult(OperatorExecutionOutput.Failure(outSizeError));

        var created = IntrinsicsCalibrationRuntimeFactory.TryCreate(
            calibrationData!,
            CalibrationKindV2.FisheyeIntrinsics,
            FisheyeDistortionModels,
            out var runtime,
            out var parseError);

        using (runtime)
        {
            if (!created)
                return Task.FromResult(OperatorExecutionOutput.Failure($"Invalid fisheye CalibrationBundleV2: {parseError}"));

            var outputSize = new Size(outWidth, outHeight);
            var cacheKey = FisheyeUndistortCore.BuildLutCacheKey(
                bundle.Intrinsics!.CameraMatrix,
                bundle.Distortion!.Coefficients,
                src.Width,
                src.Height,
                outputSize.Width,
                outputSize.Height,
                parameters.Balance,
                parameters.NewImageSizeFactor);

            cancellationToken.ThrowIfCancellationRequested();
            var dst = new Mat();
            try
            {
                if (parameters.UseLut)
                {
                    using var lease = _mapCache.GetOrAdd(
                        cacheKey,
                        _ => CreateFisheyeMaps(runtime, outputSize, parameters.Balance),
                        capacityOverride: parameters.LutCacheSize);
                    _lutAccessOrder[cacheKey] = Interlocked.Increment(ref _lutAccessSequence);
                    TrimExcessCacheEntries(cacheKey, parameters.LutCacheSize);
                    Cv2.Remap(src, dst, lease.Resource.Map1, lease.Resource.Map2, InterpolationFlags.Linear, BorderTypes.Constant, Scalar.Black);
                }
                else
                {
                    var (map1, map2) = CreateFisheyeMaps(runtime, outputSize, parameters.Balance);
                    try
                    {
                        Cv2.Remap(src, dst, map1, map2, InterpolationFlags.Linear, BorderTypes.Constant, Scalar.Black);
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
                    "Fisheye undistort runtime quality gate status={Status}. Mean={MeanError:F4}px, Max={MaxError:F4}px. {Summary}",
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
            output["OriginalSize"] = new { Width = src.Width, Height = src.Height };
            output["OutputSize"] = new { Width = outputSize.Width, Height = outputSize.Height };
            output["Balance"] = parameters.Balance;
            output["Diagnostics"] = diagnostics;
            output["Message"] = "Fisheye undistortion applied using CalibrationBundleV2.";

            var resultData = CreateImageOutput(dst, output);
            if (resultData.TryGetValue("Image", out var imgObj) && imgObj is ImageWrapper rootOwner)
            {
                var primaryView = rootOwner.CreateSharedView();
                ImageWrapper? secondaryView = null;
                try
                {
                    secondaryView = rootOwner.CreateSharedView();
                    resultData["Image"] = primaryView;
                    resultData["UndistortedImage"] = secondaryView;
                }
                catch
                {
                    secondaryView?.Dispose();
                    primaryView.Dispose();
                    throw;
                }
                finally
                {
                    rootOwner.Release();
                }
            }

            return Task.FromResult(OperatorExecutionOutput.Success(resultData));
        }
    }

    public override ValidationResult ValidateParameters(Operator @operator) =>
        FisheyeUndistortCore.ValidateParameters(@operator);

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

    private static (Mat Map1, Mat Map2) CreateFisheyeMaps(
        IntrinsicsCalibrationRuntime runtime,
        Size outputSize,
        double balance)
    {
        using var rotation = Mat.Eye(3, 3, MatType.CV_64FC1);
        using var newCameraMatrix = new Mat();
        Cv2.FishEye.EstimateNewCameraMatrixForUndistortRectify(
            runtime.CameraMatrix, runtime.DistCoeffs, runtime.CalibrationImageSize,
            rotation, newCameraMatrix, balance, outputSize, 1.0);

        if (!IsValidEstimatedCameraMatrix(newCameraMatrix))
            throw new InvalidOperationException("Estimated fisheye projection matrix is singular or non-finite.");

        var map1 = new Mat();
        var map2 = new Mat();
        try
        {
            Cv2.FishEye.InitUndistortRectifyMap(
                runtime.CameraMatrix, runtime.DistCoeffs, rotation, newCameraMatrix,
                outputSize, MatType.CV_32FC1, map1, map2);
            return (map1, map2);
        }
        catch
        {
            map1.Dispose();
            map2.Dispose();
            throw;
        }
    }

    private static bool IsValidEstimatedCameraMatrix(Mat matrix)
    {
        if (matrix.Empty() || matrix.Rows != 3 || matrix.Cols != 3) return false;
        for (var r = 0; r < 3; r++)
            for (var c = 0; c < 3; c++)
                if (!double.IsFinite(matrix.At<double>(r, c))) return false;

        var fx = matrix.At<double>(0, 0);
        var fy = matrix.At<double>(1, 1);
        return fx > 0.0 && fy > 0.0 && double.IsFinite(1.0 / fx) && double.IsFinite(1.0 / fy);
    }

    public void Dispose()
    {
        Interlocked.Exchange(ref _disposed, 1);
        _mapCache.Dispose();
        _lutAccessOrder.Clear();
        GC.SuppressFinalize(this);
    }
}
