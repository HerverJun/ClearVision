using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Infrastructure.Calibration;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "鱼眼去畸变",
    Description = "使用标定数据校正鱼眼镜头畸变，并支持 LUT 加速。",
    CategoryId = OperatorCategoryId.CalibrationAndCoordinates,
    IconName = "fisheye-undistort",
    Keywords = new[] { "Fisheye", "Undistort", "Distortion", "LUT", "Kannala-Brandt" }
)]
[InputPort("Image", "Input Image", PortDataType.Image, IsRequired = true)]
[InputPort("CalibrationData", "Calibration Data", PortDataType.String, IsRequired = false)]
[OutputPort("Image", "Undistorted Image", PortDataType.Image)]
[OutputPort("UndistortedImage", "Undistorted Image", PortDataType.Image)]
[OperatorParam("UseLut", "Use LUT Acceleration", "bool", DefaultValue = true)]
[OperatorParam("LutCacheSize", "LUT Cache Size", "int", DefaultValue = 10, Min = 1, Max = 100)]
[OperatorParam("Balance", "Balance", "double", DefaultValue = 0.0, Min = 0.0, Max = 1.0)]
[OperatorParam("NewImageSizeFactor", "New Image Size Factor", "double", DefaultValue = 1.0, Min = 0.1, Max = 2.0)]
public class FisheyeUndistortOperator : OperatorBase, IDisposable
{
    private readonly Dictionary<string, (Mat map1, Mat map2)> _mapCache = new(StringComparer.Ordinal);
    private readonly LinkedList<string> _cacheLru = new();
    private readonly List<(Mat map1, Mat map2)> _retiredMaps = new();
    private readonly object _cacheLock = new();
    private int _activeMapLeases;
    private bool _disposed;

    public override OperatorType OperatorType => OperatorType.FisheyeUndistort;

    public FisheyeUndistortOperator(ILogger<FisheyeUndistortOperator> logger) : base(logger)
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
                CalibrationKindV2.FisheyeIntrinsics,
                new[] { DistortionModelV2.KannalaBrandt },
                out var runtime,
                out var parseError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure($"Invalid fisheye CalibrationBundleV2: {parseError}"));
        }

        using (runtime)
        {
            if (!IntrinsicsCalibrationRuntimeFactory.TryRequireExactImageSize(runtime, src.Size(), out var sizeError))
            {
                return Task.FromResult(OperatorExecutionOutput.Failure(sizeError));
            }

            var useLut = GetBoolParam(@operator, "UseLut", true);
            var lutCacheSize = GetIntParam(@operator, "LutCacheSize", 10, 1, 100);
            var balance = GetDoubleParam(@operator, "Balance", 0.0, 0.0, 1.0);
            var newImageSizeFactor = GetDoubleParam(@operator, "NewImageSizeFactor", 1.0, 0.1, 2.0);
            var outputSize = new Size(
                Math.Max(1, (int)Math.Round(src.Width * newImageSizeFactor)),
                Math.Max(1, (int)Math.Round(src.Height * newImageSizeFactor)));

            var cacheKey = IntrinsicsCalibrationRuntimeFactory.BuildCacheKey(
                runtime,
                profile: "undistort-fisheye",
                outputSize: outputSize,
                balance: balance,
                sizeFactor: newImageSizeFactor);

            var dst = new Mat();
            if (useLut)
            {
                using var lease = AcquireOrCreateRemapLease(cacheKey, runtime, outputSize, balance, lutCacheSize);
                Cv2.Remap(src, dst, lease.Map1, lease.Map2, InterpolationFlags.Linear, BorderTypes.Constant, Scalar.Black);
            }
            else
            {
                var (map1, map2) = CreateFisheyeMaps(runtime, outputSize, balance);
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

            var diagnostics = runtime.Bundle.Quality.Diagnostics?.Count > 0
                ? string.Join("; ", runtime.Bundle.Quality.Diagnostics)
                : "No diagnostics";
            var runtimeMonitoring = IntrinsicsCalibrationRuntimeFactory.BuildRuntimeMonitoringOutput(runtime);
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

            var output = runtimeMonitoring;
            output["Applied"] = true;
            output["Accepted"] = runtime.Bundle.Quality.Accepted;
            output["CalibrationKind"] = runtime.Bundle.CalibrationKind.ToString();
            output["DistortionModel"] = runtime.Bundle.Distortion?.Model.ToString() ?? DistortionModelV2.None.ToString();
            output["UseLutAcceleration"] = useLut;
            output["OriginalSize"] = new { Width = src.Width, Height = src.Height };
            output["OutputSize"] = new { Width = outputSize.Width, Height = outputSize.Height };
            output["Balance"] = balance;
            output["Diagnostics"] = diagnostics;
            output["Message"] = "Fisheye undistortion applied using CalibrationBundleV2.";

            var resultData = CreateImageOutput(dst, output);
            if (resultData.TryGetValue("Image", out var imgObj) && imgObj is ImageWrapper primaryWrapper)
            {
                resultData["UndistortedImage"] = primaryWrapper.CreateSharedView();
            }

            return Task.FromResult(OperatorExecutionOutput.Success(resultData));
        }
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var balance = GetDoubleParam(@operator, "Balance", 0.0);
        if (balance < 0.0 || balance > 1.0)
        {
            return ValidationResult.Invalid("Balance must be between 0.0 and 1.0.");
        }

        var newImageSizeFactor = GetDoubleParam(@operator, "NewImageSizeFactor", 1.0);
        if (newImageSizeFactor < 0.1 || newImageSizeFactor > 2.0)
        {
            return ValidationResult.Invalid("NewImageSizeFactor must be between 0.1 and 2.0.");
        }

        var lutCacheSize = GetIntParam(@operator, "LutCacheSize", 10);
        if (lutCacheSize < 1 || lutCacheSize > 100)
        {
            return ValidationResult.Invalid("LutCacheSize must be between 1 and 100.");
        }

        return ValidationResult.Valid();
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

    private static (Mat map1, Mat map2) CreateFisheyeMaps(
        IntrinsicsCalibrationRuntime runtime,
        Size outputSize,
        double balance)
    {
        using var rotation = Mat.Eye(3, 3, MatType.CV_64FC1);
        using var newCameraMatrix = new Mat();
        Cv2.FishEye.EstimateNewCameraMatrixForUndistortRectify(
            runtime.CameraMatrix,
            runtime.DistCoeffs,
            runtime.CalibrationImageSize,
            rotation,
            newCameraMatrix,
            balance,
            outputSize,
            1.0);

        var map1 = new Mat();
        var map2 = new Mat();
        Cv2.FishEye.InitUndistortRectifyMap(
            runtime.CameraMatrix,
            runtime.DistCoeffs,
            rotation,
            newCameraMatrix,
            outputSize,
            MatType.CV_32FC1,
            map1,
            map2);

        return (map1, map2);
    }

    private RemapLease AcquireOrCreateRemapLease(
        string cacheKey,
        IntrinsicsCalibrationRuntime runtime,
        Size outputSize,
        double balance,
        int cacheCapacity)
    {
        lock (_cacheLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_mapCache.TryGetValue(cacheKey, out var cached))
            {
                TouchCacheKeyLocked(cacheKey);
                _activeMapLeases++;
                Logger.LogDebug("Fisheye undistort LUT cache hit for key: {CacheKey}", cacheKey);
                return new RemapLease(this, cached.map1, cached.map2);
            }
        }

        var created = CreateFisheyeMaps(runtime, outputSize, balance);
        List<(Mat map1, Mat map2)>? mapsToDispose = null;
        Mat leaseMap1;
        Mat leaseMap2;

        lock (_cacheLock)
        {
            if (_disposed)
            {
                created.map1.Dispose();
                created.map2.Dispose();
                throw new ObjectDisposedException(nameof(FisheyeUndistortOperator));
            }

            if (_mapCache.TryGetValue(cacheKey, out var existing))
            {
                // Another thread populated the same key concurrently; reuse it and dispose our duplicate outside lock.
                mapsToDispose = new List<(Mat map1, Mat map2)> { created };
                TouchCacheKeyLocked(cacheKey);
                leaseMap1 = existing.map1;
                leaseMap2 = existing.map2;
            }
            else
            {
                _mapCache[cacheKey] = created;
                _cacheLru.AddFirst(cacheKey);
                mapsToDispose = TrimCacheIfNeededLocked(cacheCapacity);
                leaseMap1 = created.map1;
                leaseMap2 = created.map2;
            }

            _activeMapLeases++;
        }

        DisposeMaps(mapsToDispose);
        return new RemapLease(this, leaseMap1, leaseMap2);
    }

    private void TouchCacheKeyLocked(string cacheKey)
    {
        var node = _cacheLru.Find(cacheKey);
        if (node == null)
        {
            _cacheLru.AddFirst(cacheKey);
        }
        else if (node != _cacheLru.First)
        {
            _cacheLru.Remove(node);
            _cacheLru.AddFirst(node);
        }
    }

    private List<(Mat map1, Mat map2)>? TrimCacheIfNeededLocked(int cacheCapacity)
    {
        List<(Mat map1, Mat map2)>? mapsToDispose = null;
        while (_mapCache.Count > cacheCapacity && _cacheLru.Last != null)
        {
            var oldestKey = _cacheLru.Last.Value;
            _cacheLru.RemoveLast();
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
            if (_activeMapLeases == 0 && _retiredMaps.Count > 0)
            {
                mapsToDispose = new List<(Mat map1, Mat map2)>(_retiredMaps);
                _retiredMaps.Clear();
            }
        }

        DisposeMaps(mapsToDispose);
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
            if (_activeMapLeases > 0)
            {
                _retiredMaps.AddRange(_mapCache.Values);
            }
            else
            {
                mapsToDispose = new List<(Mat map1, Mat map2)>(_mapCache.Count + _retiredMaps.Count);
                mapsToDispose.AddRange(_mapCache.Values);
                mapsToDispose.AddRange(_retiredMaps);
                _retiredMaps.Clear();
            }

            _mapCache.Clear();
            _cacheLru.Clear();
        }

        DisposeMaps(mapsToDispose);
        GC.SuppressFinalize(this);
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
        private FisheyeUndistortOperator? _owner;

        public RemapLease(FisheyeUndistortOperator owner, Mat map1, Mat map2)
        {
            _owner = owner;
            Map1 = map1;
            Map2 = map2;
        }

        public Mat Map1 { get; }
        public Mat Map2 { get; }

        public void Dispose()
        {
            Interlocked.Exchange(ref _owner, null)?.ReleaseRemapLease();
        }
    }
}
