using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Infrastructure.Calibration;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "畸变校正",
    Description = "使用标定数据校正镜头畸变。",
    CategoryId = OperatorCategoryId.CalibrationAndCoordinates,
    IconName = "undistort",
    Keywords = new[] { "Undistort", "Distortion", "Calibration" }
)]
[AlgorithmInfo(
    Name = "针孔相机径向与切向畸变重映射校正",
    CoreApi = "Cv2.InitUndistortRectifyMap -> Cv2.Remap",
    ImplementationStrategy = "校验 CameraIntrinsics 类型的 CalibrationBundleV2（支持 BrownConrady 与 None 模型）及输入图像分辨率精确匹配后，基于引用计数租约缓存（最多 16 组 float32 重映射表）复用映射矩阵，并通过双线性插值执行镜头畸变校正。",
    TimeComplexity = "首次构建映射表 O(W*H)，缓存命中后每帧重映射 O(W*H)",
    TypicalLatency = "约 1.5~5 ms（200 万像素图像缓存命中后线性插值重映射）",
    SpaceComplexity = "O(C*W*H)，C <= 16 为缓存的 CV_32FC1 双通道重映射表数量",
    SuitableUseCases = new[] { "高精度尺寸测量、定位引导前对常规工业针孔镜头（Brown-Conrady 畸变模型）采集图像的整图去畸变。", "固定分辨率连续采图产线，利用内置重映射表缓存消除重复计算开销。" },
    UnsuitableUseCases = new[] { "大视场角（>140°）鱼眼镜头图像去畸变（请改用 FisheyeUndistort）。", "输入图像经过裁剪或缩放导致尺寸与标定包 ImageSize 不一致的场景。" },
    KnownLimitations = new[] { "严格要求输入图像宽高与标定包记录的标定分辨率完全一致，否则直接拒绝执行。", "采用原相机内参矩阵作为新投影矩阵，图像边缘去畸变拉伸或收缩留白处以常数黑边填充。" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = true, Description = "待去畸变的原始相机图像，其宽高分辨率必须与标定包 ImageSize 严格一致。")]
[InputPort("CalibrationData", "标定数据", PortDataType.String, IsRequired = false, Description = "CameraIntrinsics 类型的 CalibrationBundleV2 JSON 字符串（支持 BrownConrady 或 None 畸变模型）；未连接时回退读取同名内联参数。")]
[OutputPort("Image", "去畸变图像", PortDataType.Image, Description = "经双线性插值重映射校正镜头径向与切向畸变后的输出图像。")]
public class UndistortOperator : OperatorBase, IDisposable
{
    private const int MaxCacheEntries = 16;
    private readonly Dictionary<string, (Mat map1, Mat map2)> _mapCache = new(StringComparer.Ordinal);
    private readonly Queue<string> _cacheOrder = new();
    private readonly List<(Mat map1, Mat map2)> _retiredMaps = new();
    private readonly object _cacheLock = new();
    private int _activeMapLeases;
    private bool _disposed;

    public override OperatorType OperatorType => OperatorType.Undistort;

    public UndistortOperator(ILogger<UndistortOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        if (!TryGetInputImage(inputs, "Image", out var imageWrapper) || imageWrapper == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is required."));
        }

        if (!TryResolveCalibrationData(@operator, inputs, out var calibrationData, out var resolveError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(resolveError));
        }

        var src = imageWrapper.GetMat();
        if (src.Empty())
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is invalid."));
        }

        if (!IntrinsicsCalibrationRuntimeFactory.TryCreate(
                calibrationData!,
                CalibrationKindV2.CameraIntrinsics,
                new[] { DistortionModelV2.BrownConrady, DistortionModelV2.None },
                out var runtime,
                out var parseError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure($"Invalid CalibrationBundleV2 for Undistort: {parseError}"));
        }

        using (runtime)
        {
            if (!IntrinsicsCalibrationRuntimeFactory.TryRequireExactImageSize(runtime, src.Size(), out var sizeError))
            {
                return Task.FromResult(OperatorExecutionOutput.Failure(sizeError));
            }

            var cacheKey = IntrinsicsCalibrationRuntimeFactory.BuildCacheKey(
                runtime,
                profile: "undistort-brown",
                outputSize: src.Size());

            using var remap = GetOrCreateRemap(cacheKey, runtime.CameraMatrix, runtime.DistCoeffs, src.Size());
            var dst = new Mat();
            Cv2.Remap(src, dst, remap.Map1, remap.Map2, InterpolationFlags.Linear, BorderTypes.Constant);

            var diagnostics = runtime.Bundle.Quality.Diagnostics?.Count > 0
                ? string.Join("; ", runtime.Bundle.Quality.Diagnostics)
                : "No diagnostics";
            var runtimeMonitoring = IntrinsicsCalibrationRuntimeFactory.BuildRuntimeMonitoringOutput(runtime);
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

            var output = runtimeMonitoring;
            output["Applied"] = true;
            output["Accepted"] = runtime.Bundle.Quality.Accepted;
            output["CalibrationKind"] = runtime.Bundle.CalibrationKind.ToString();
            output["DistortionModel"] = runtime.Bundle.Distortion?.Model.ToString() ?? DistortionModelV2.None.ToString();
            output["Message"] = "Undistortion applied using CalibrationBundleV2.";
            output["Diagnostics"] = diagnostics;

            return Task.FromResult(OperatorExecutionOutput.Success(CreateImageOutput(dst, output)));
        }
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        return ValidationResult.Valid();
    }

    public void Dispose()
    {
        List<(Mat map1, Mat map2)>? mapsToDispose = null;

        lock (_cacheLock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            RetireMapsLocked(_mapCache.Values);
            _mapCache.Clear();
            _cacheOrder.Clear();

            while (_activeMapLeases > 0)
            {
                Monitor.Wait(_cacheLock);
            }

            mapsToDispose = DrainRetiredMapsLocked();
        }

        DisposeMaps(mapsToDispose);
    }

    private bool TryResolveCalibrationData(
        Operator @operator,
        Dictionary<string, object>? inputs,
        out string? calibrationData,
        out string error)
    {
        calibrationData = null;
        error = "Calibration data is required.";

        if (inputs != null &&
            inputs.TryGetValue("CalibrationData", out var calibrationObj) &&
            calibrationObj is string calibrationText &&
            !string.IsNullOrWhiteSpace(calibrationText))
        {
            calibrationData = calibrationText;
            error = string.Empty;
            return true;
        }

        var inlineParameterData = GetStringParam(@operator, "CalibrationData", "");
        if (string.IsNullOrWhiteSpace(inlineParameterData))
        {
            return false;
        }

        calibrationData = inlineParameterData;
        error = string.Empty;
        return true;
    }

    private RemapLease GetOrCreateRemap(string key, Mat cameraMatrix, Mat distCoeffs, Size imageSize)
    {
        List<(Mat map1, Mat map2)>? mapsToDispose = null;
        Mat map1;
        Mat map2;

        lock (_cacheLock)
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(UndistortOperator));
            }

            if (_mapCache.TryGetValue(key, out var cached))
            {
                map1 = cached.map1;
                map2 = cached.map2;
            }
            else
            {
                map1 = new Mat();
                map2 = new Mat();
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

                _mapCache[key] = (map1, map2);
                _cacheOrder.Enqueue(key);
                mapsToDispose = TrimCacheIfNeededLocked();
            }

            _activeMapLeases++;
        }

        DisposeMaps(mapsToDispose);
        return new RemapLease(this, map1, map2);
    }

    private List<(Mat map1, Mat map2)>? TrimCacheIfNeededLocked()
    {
        List<(Mat map1, Mat map2)>? mapsToDispose = null;

        while (_cacheOrder.Count > MaxCacheEntries)
        {
            var oldestKey = _cacheOrder.Dequeue();
            if (!_mapCache.Remove(oldestKey, out var maps))
            {
                continue;
            }

            if (_activeMapLeases > 0)
            {
                _retiredMaps.Add(maps);
            }
            else
            {
                mapsToDispose ??= new List<(Mat map1, Mat map2)>();
                mapsToDispose.Add(maps);
            }
        }

        return mapsToDispose;
    }

    private void ReleaseRemapLease()
    {
        List<(Mat map1, Mat map2)>? mapsToDispose = null;

        lock (_cacheLock)
        {
            _activeMapLeases--;
            if (_activeMapLeases == 0)
            {
                if (_disposed)
                {
                    Monitor.PulseAll(_cacheLock);
                }
                else
                {
                    mapsToDispose = DrainRetiredMapsLocked();
                }
            }
        }

        DisposeMaps(mapsToDispose);
    }

    private void RetireMapsLocked(IEnumerable<(Mat map1, Mat map2)> maps)
    {
        _retiredMaps.AddRange(maps);
    }

    private List<(Mat map1, Mat map2)>? DrainRetiredMapsLocked()
    {
        if (_retiredMaps.Count == 0)
        {
            return null;
        }

        var mapsToDispose = new List<(Mat map1, Mat map2)>(_retiredMaps);
        _retiredMaps.Clear();
        return mapsToDispose;
    }

    private static void DisposeMaps(List<(Mat map1, Mat map2)>? maps)
    {
        if (maps == null)
        {
            return;
        }

        foreach (var (map1, map2) in maps)
        {
            map1.Dispose();
            map2.Dispose();
        }
    }

    private sealed class RemapLease : IDisposable
    {
        private UndistortOperator? _owner;

        public RemapLease(UndistortOperator owner, Mat map1, Mat map2)
        {
            _owner = owner;
            Map1 = map1;
            Map2 = map2;
        }

        public Mat Map1 { get; }

        public Mat Map2 { get; }

        public void Dispose()
        {
            var owner = Interlocked.Exchange(ref _owner, null);
            owner?.ReleaseRemapLease();
        }
    }
}
