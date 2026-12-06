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
    private readonly Dictionary<string, RemapCacheEntry> _mapCache = new(StringComparer.Ordinal);
    private readonly LinkedList<string> _cacheLru = new();
    private readonly List<RemapCacheEntry> _retiredMaps = new();
    private readonly object _cacheLock = new();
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
            try
            {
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
            }
            catch
            {
                dst.Dispose();
                throw;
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
                cached.ActiveLeases++;
                Logger.LogDebug("Fisheye undistort LUT cache hit for key: {CacheKey}", cacheKey);
                return new RemapLease(this, cached);
            }
        }

        var (createdMap1, createdMap2) = CreateFisheyeMaps(runtime, outputSize, balance);
        var createdEntry = new RemapCacheEntry(createdMap1, createdMap2);
        List<RemapCacheEntry>? entriesToDispose = null;
        RemapCacheEntry chosen;

        lock (_cacheLock)
        {
            if (_disposed)
            {
                createdEntry.DisposeMaps();
                throw new ObjectDisposedException(nameof(FisheyeUndistortOperator));
            }

            if (_mapCache.TryGetValue(cacheKey, out var existing))
            {
                // Another thread populated the same key concurrently; reuse it and dispose our duplicate outside lock.
                entriesToDispose = new List<RemapCacheEntry> { createdEntry };
                TouchCacheKeyLocked(cacheKey);
                existing.ActiveLeases++;
                chosen = existing;
            }
            else
            {
                createdEntry.ActiveLeases = 1;
                _mapCache[cacheKey] = createdEntry;
                _cacheLru.AddFirst(cacheKey);
                entriesToDispose = TrimCacheIfNeededLocked(cacheCapacity);
                chosen = createdEntry;
            }
        }

        DisposeEntries(entriesToDispose);
        return new RemapLease(this, chosen);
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

    private List<RemapCacheEntry>? TrimCacheIfNeededLocked(int cacheCapacity)
    {
        List<RemapCacheEntry>? entriesToDispose = null;
        while (_mapCache.Count > cacheCapacity && _cacheLru.Last != null)
        {
            var oldestKey = _cacheLru.Last.Value;
            _cacheLru.RemoveLast();
            if (!_mapCache.Remove(oldestKey, out var evicted))
            {
                continue;
            }

            evicted.IsRetired = true;
            if (evicted.ActiveLeases > 0)
            {
                _retiredMaps.Add(evicted);
            }
            else
            {
                entriesToDispose ??= new List<RemapCacheEntry>();
                entriesToDispose.Add(evicted);
            }
        }

        return entriesToDispose;
    }

    private void ReleaseRemapLease(RemapCacheEntry entry)
    {
        RemapCacheEntry? retiredToDispose = null;
        lock (_cacheLock)
        {
            entry.ActiveLeases--;
            if (entry.ActiveLeases == 0 && entry.IsRetired)
            {
                _retiredMaps.Remove(entry);
                retiredToDispose = entry;
            }
        }

        retiredToDispose?.DisposeMaps();
    }

    public void Dispose()
    {
        List<RemapCacheEntry>? entriesToDispose = null;
        lock (_cacheLock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            foreach (var entry in _mapCache.Values)
            {
                entry.IsRetired = true;
                if (entry.ActiveLeases > 0)
                {
                    _retiredMaps.Add(entry);
                }
                else
                {
                    entriesToDispose ??= new List<RemapCacheEntry>();
                    entriesToDispose.Add(entry);
                }
            }

            _mapCache.Clear();
            _cacheLru.Clear();
        }

        DisposeEntries(entriesToDispose);
        GC.SuppressFinalize(this);
    }

    private static void DisposeEntries(List<RemapCacheEntry>? entries)
    {
        if (entries == null)
        {
            return;
        }

        foreach (var entry in entries)
        {
            entry.DisposeMaps();
        }
    }

    private sealed class RemapCacheEntry
    {
        public RemapCacheEntry(Mat map1, Mat map2)
        {
            Map1 = map1;
            Map2 = map2;
        }

        public Mat Map1 { get; }
        public Mat Map2 { get; }
        public int ActiveLeases { get; set; }
        public bool IsRetired { get; set; }

        public void DisposeMaps()
        {
            Map1.Dispose();
            Map2.Dispose();
        }
    }

    private sealed class RemapLease : IDisposable
    {
        private FisheyeUndistortOperator? _owner;
        private readonly RemapCacheEntry _entry;

        public RemapLease(FisheyeUndistortOperator owner, RemapCacheEntry entry)
        {
            _owner = owner;
            _entry = entry;
        }

        public Mat Map1 => _entry.Map1;
        public Mat Map2 => _entry.Map2;

        public void Dispose()
        {
            Interlocked.Exchange(ref _owner, null)?.ReleaseRemapLease(_entry);
        }
    }
}
